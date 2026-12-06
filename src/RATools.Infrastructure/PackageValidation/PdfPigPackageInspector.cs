using System.Runtime.ExceptionServices;
using RATools.Application.PackageValidation;
using RATools.Infrastructure.Publishing.Validation.Pdf;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Exceptions;
using UglyToad.PdfPig.Tokens;

namespace RATools.Infrastructure.PackageValidation;

public sealed class PdfPigPackageInspector : IPackagePdfInspector
{
    public string EngineVersion => "pdfpig-0.1.17-alpha-202610070034-bdbc5/package-navigation-forms-xfa-content-fonts-version-linearization-view-annotations-image-bookmarks-pages-actions-external-inactive-zoom-hyperlinks-pages-actions-external-inactive-zoom-v115";
    public PackagePdfFacts Inspect(Stream stream, string logicalPath, PackageReadLimits limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        limits.Validate();
        cancellationToken.ThrowIfCancellationRequested();
        if (stream.Length > limits.MaxFileBytes) throw new PdfInspectionLimitException("PDF file byte limit exceeded.");
        using var guarded = new CancellationStream(stream, cancellationToken);
        try
        {
            using var document = PdfDocument.Open(guarded, new ParsingOptions { UseLenientParsing = false, MaxStackDepth = limits.MaxPdfDepth });
            if (document.NumberOfPages > limits.MaxPdfPages) throw new PdfInspectionLimitException("PDF page limit exceeded.");
            var navigation = new Navigation(document, limits, cancellationToken);
            navigation.Read();
            var form = navigation.ReadForm();
            cancellationToken.ThrowIfCancellationRequested();
            var basics = PdfPigPdfInspector.InspectDocument(document, cancellationToken, inspectBookmarks: false) with
            {
                HasBookmarks = navigation.BookmarkCount > 0,
                BookmarkMaxDepth = navigation.NavigationComplete ? navigation.BookmarkDepth : null
            };
            cancellationToken.ThrowIfCancellationRequested();
            var facts = new PackagePdfFacts(basics, navigation.Links, navigation.Destinations, navigation.NavigationComplete,
                navigation.DestinationsComplete, navigation.Reasons, form,
                basics.ParseError is null && basics.PageCount is > 0 ? PdfContentProcessingStatus.Processed : PdfContentProcessingStatus.Unknown,
                navigation.ReadFonts(), ReadVersionDeclaration(guarded, document, navigation, cancellationToken),
                PdfPigPackageLinearizationReader.Read(guarded, limits, cancellationToken), navigation.ReadOpeningView(), navigation.MarkupAnnotations,
                navigation.ReadImageOnly(guarded), navigation.ReadBookmarkFiles(guarded), navigation.ReadQualifiedPageCount(), navigation.MultipleBookmarkActions, navigation.ExternalBookmarks, navigation.InactiveBookmarks, navigation.NonInheritingBookmarkZooms, navigation.ReadHyperlinkFiles(guarded), navigation.MultipleHyperlinkActions, navigation.ExternalHyperlinks, navigation.InactiveHyperlinks, navigation.NonInheritingHyperlinkZooms,
                hasNoNamedDestinations: navigation.ReadNoNamedDestinations(guarded), namedDestinationIndex: navigation.ReadNamedDestinationIndex(guarded));
            guarded.ThrowIfInputChanged();
            return facts;
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or PdfInspectionLimitException or PackageInputChangedException))
        {
            guarded.ThrowIfInputChanged();
            // Preserve the original generic parse facts. The separate category does not
            // infer malformed content from an environmental or unsupported failure.
            var category = exception switch
            {
                PdfDocumentEncryptedException => PdfContentProcessingStatus.Encrypted,
                PdfDocumentStackDepthException => PdfContentProcessingStatus.ResourceLimited,
                IOException => PdfContentProcessingStatus.InputUnavailable,
                PdfDocumentFormatException when exception.InnerException is null => PdfContentProcessingStatus.InvalidContent,
                _ => PdfContentProcessingStatus.Unknown
            };
            return new(PdfPigPdfInspector.ParseFailure(exception.Message), [], [], false, false, ["PDF parsing did not complete."], contentProcessing: category);
        }
    }

    private static PdfVersionDeclaration? ReadVersionDeclaration(Stream stream, PdfDocument document, Navigation navigation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (!stream.CanSeek) return null;
            var saved = stream.Position;
            var terminalFailure = false;
            try
            {
                stream.Position = 0;
                Span<byte> header = stackalloc byte[9];
                if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) != header.Length ||
                    !header[..5].SequenceEqual("%PDF-"u8) || header[5] is < (byte)'0' or > (byte)'9' || header[6] != '.' ||
                    header[7] is < (byte)'0' or > (byte)'9' || header[8] is not ((byte)'\r' or (byte)'\n')) return null;
                var catalog = document.Structure.Catalog.CatalogDictionary;
                token.ThrowIfCancellationRequested();
                if (!navigation.QualifyVersionCatalog(stream)) return null;
                return new(System.Text.Encoding.ASCII.GetString(header[5..8]), catalog.ContainsKey(NameToken.Create("Version")),
                    catalog.ContainsKey(NameToken.Create("Extensions")), catalog.ContainsKey(NameToken.Create("Metadata")),
                    catalog.TryGet(NameToken.Create("Version"), out var declared) ? navigation.ReadVersionName(declared) : null,
                    declared is NullToken,
                    catalog.TryGet(NameToken.Create("Extensions"), out var extensions) && extensions is NullToken,
                    catalog.TryGet(NameToken.Create("Metadata"), out var metadata) && metadata is NullToken);
            }
            catch (Exception exception) when (exception is OperationCanceledException or PackageInputChangedException)
            {
                terminalFailure = true;
                throw;
            }
            finally
            {
                try { stream.Position = saved; }
                catch (Exception) when (terminalFailure) { }
            }
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or PdfInspectionLimitException or PackageInputChangedException))
        {
            // Supplementary version inspection must not reclassify parsed PDF content as corrupt.
            return null;
        }
    }

    // Read original destinations/actions: GetHyperlinks().Uri alone silently loses GoTo/GoToR,
    // invalid destinations, named targets and bookmark actions.
    private sealed class Navigation(PdfDocument document, PackageReadLimits limits, CancellationToken cancellationToken)
    {
        public List<PdfNavigationLink> Links { get; } = [];
        public List<PdfNamedDestination> Destinations { get; } = [];
        public List<string> Reasons { get; } = [];
        public List<PdfMarkupAnnotation> MarkupAnnotations { get; } = [];
        public IReadOnlyList<PdfBookmarkActionCount> MultipleBookmarkActions { get; private set; } = [];
        public IReadOnlyList<PdfExternalBookmark> ExternalBookmarks { get; private set; } = [];
        public IReadOnlyList<PdfInactiveBookmark> InactiveBookmarks { get; private set; } = [];
        public IReadOnlyList<PdfBookmarkZoom> NonInheritingBookmarkZooms { get; private set; } = [];
        public bool NavigationComplete { get; private set; } = true;
        public bool DestinationsComplete { get; private set; } = true;
        public int BookmarkCount { get; private set; }
        public int BookmarkDepth { get; private set; }
        private readonly Dictionary<IndirectReference, int> _pageNumbers = [];
        private readonly List<DictionaryToken> _pages = [];
        private readonly HashSet<DictionaryToken> _pageTree = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<DictionaryToken> _nameTree = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<DictionaryToken> _outlines = new(ReferenceEqualityComparer.Instance);
        private int _objects;
        private bool _uriBase;

        public PackagePdfFormFacts ReadForm() => new PdfPigPackageFormReader(Resolve, Count, limits).Read(document.Structure.Catalog.CatalogDictionary);
        public bool QualifyVersionCatalog(Stream stream)
        {
            Count(0);
            var reference = document.Structure.Trailer.Root;
            var source = document.Structure.GetObject(reference);
            cancellationToken.ThrowIfCancellationRequested();
            return new PdfPigNullActivationReader(stream, limits, () => Count(0), cancellationToken)
                .CheckDictionary(reference, source, document.Structure.Catalog.CatalogDictionary);
        }
        public string? ReadVersionName(IToken value)
        {
            if (value is NameToken name) return name.Data;
            if (value is not IndirectReferenceToken reference) return null;
            Count(0);
            try
            {
                // Qualify a single name object, not the chain-walking Resolve path.
                var resolved = document.Structure.GetObject(reference.Data)?.Data;
                cancellationToken.ThrowIfCancellationRequested();
                return (resolved as NameToken)?.Data;
            }
            catch (Exception exception) when (exception is not (OperationCanceledException or PdfInspectionLimitException or PackageInputChangedException))
            {
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }
        }
        public PdfImageOnlyStatus ReadImageOnly(Stream stream)
        {
            var original = new PdfPigNullActivationReader(stream, limits, () => Count(0), cancellationToken);
            return new PdfPigPackageImageOnlyReader(document, Resolve, limits, cancellationToken, (reference, content) =>
            {
                Count(0);
                var source = document.Structure.GetObject(reference.Data);
                cancellationToken.ThrowIfCancellationRequested();
                return original.CheckStreamDictionary(reference.Data, source, content);
            }).Read();
        }
        public bool ReadNoNamedDestinations(Stream stream)
        {
            var catalog = document.Structure.Catalog.CatalogDictionary;
            if (catalog.ContainsKey(NameToken.Create("Dests")) || catalog.ContainsKey(NameToken.Create("Names"))) return false;
            try { return QualifyVersionCatalog(stream); }
            catch (Exception exception) when (exception is not (OperationCanceledException or PdfInspectionLimitException or PackageInputChangedException))
            {
                cancellationToken.ThrowIfCancellationRequested();
                return false;
            }
        }
        public PdfNamedDestinationIndex ReadNamedDestinationIndex(Stream stream)
        {
            var original = new PdfPigNullActivationReader(stream, limits, () => Count(0), cancellationToken);
            bool? pagesQualified = null;
            return new PdfPigNamedDestinationIndexReader(reference =>
            {
                Count(0);
                var source = document.Structure.GetObject(reference);
                cancellationToken.ThrowIfCancellationRequested();
                return source;
            }, (reference, expected) =>
            {
                Count(0);
                var source = document.Structure.GetObject(reference);
                cancellationToken.ThrowIfCancellationRequested();
                return original.CheckDictionary(reference, source, expected);
            }, limits, cancellationToken, page =>
            {
                Count(0);
                if (pagesQualified is null)
                {
                    pagesQualified = _pageNumbers.Count == document.NumberOfPages && _pages.Count == document.NumberOfPages &&
                        new PdfPigPackagePageTreeReader(Resolve, limits, cancellationToken, (reference, expected) =>
                        {
                            Count(0);
                            var source = document.Structure.GetObject(reference.Data);
                            cancellationToken.ThrowIfCancellationRequested();
                            return original.CheckDictionary(reference.Data, source, expected);
                        }).Read(document.Structure.Catalog.CatalogDictionary, document.NumberOfPages) == document.NumberOfPages;
                }
                cancellationToken.ThrowIfCancellationRequested();
                return pagesQualified.Value ? _pageNumbers.ContainsKey(page) : null;
            }, (reference, expected) =>
            {
                Count(0);
                var source = document.Structure.GetObject(reference);
                cancellationToken.ThrowIfCancellationRequested();
                return original.CheckArray(reference, source, expected);
            }, (reference, entryKey, arrayIndex, expected) =>
            {
                Count(0);
                var source = document.Structure.GetObject(reference);
                cancellationToken.ThrowIfCancellationRequested();
                return original.CheckInlineDictionary(reference, source, entryKey, arrayIndex, expected);
            }, reference =>
            {
                Count(0);
                var source = document.Structure.GetObject(reference);
                cancellationToken.ThrowIfCancellationRequested();
                return original.CheckNullObject(reference, source);
            }, (reference, expected) =>
            {
                Count(0);
                var source = document.Structure.GetObject(reference);
                cancellationToken.ThrowIfCancellationRequested();
                return expected switch
                {
                    NullToken => original.CheckNullObject(reference, source),
                    NumericToken number => original.CheckNumberObject(reference, source, number),
                    _ => false
                };
            }, (reference, expected) =>
            {
                Count(0);
                var source = document.Structure.GetObject(reference);
                cancellationToken.ThrowIfCancellationRequested();
                return original.CheckNameObject(reference, source, expected);
            }).Read(document.Structure.Trailer.Root, document.Structure.Catalog.CatalogDictionary);
        }
        public IReadOnlyList<PdfBookmarkFileTarget> ReadBookmarkFiles(Stream stream)
        {
            bool? localPagesQualified = null;
            bool? directPagesQualified = null;
            var original = new PdfPigNullActivationReader(stream, limits, () => Count(0), cancellationToken);
            var reader = new PdfPigPackageBookmarkReader(Resolve, limits, cancellationToken, reference =>
            {
                // The ordinary Resolve walks chains. This separate callback
                // qualifies exactly one Filespec F lookup, never a chain.
                Count(0);
                var value = document.Structure.GetObject(reference.Data)?.Data;
                cancellationToken.ThrowIfCancellationRequested();
                return value;
            }, resolveFileType: reference =>
            {
                // Independently qualify one Filespec Type name for bookmark actions.
                Count(0);
                var value = document.Structure.GetObject(reference.Data)?.Data;
                cancellationToken.ThrowIfCancellationRequested();
                return value;
            }, qualifyLocalPage: reference =>
            {
                Count(0);
                if (!_pageNumbers.ContainsKey(reference.Data) || _pages.Count != document.NumberOfPages) return false;
                localPagesQualified ??= ReadQualifiedPageCount() is not null;
                cancellationToken.ThrowIfCancellationRequested();
                return localPagesQualified.Value;
            }, qualifyNamedDictionary: (reference, expected) =>
            {
                Count(0);
                var source = document.Structure.GetObject(reference.Data);
                cancellationToken.ThrowIfCancellationRequested();
                return original.CheckDictionary(reference.Data, source, expected);
            }, qualifyNamedCatalog: () => QualifyVersionCatalog(stream), qualifyDirectPage: reference =>
            {
                Count(0);
                if (!_pageNumbers.ContainsKey(reference.Data) || _pages.Count != document.NumberOfPages) return false;
                if (directPagesQualified is null)
                {
                    directPagesQualified = QualifyVersionCatalog(stream) &&
                        new PdfPigPackagePageTreeReader(Resolve, limits, cancellationToken, (nodeReference, expected) =>
                        {
                            Count(0);
                            var source = document.Structure.GetObject(nodeReference.Data);
                            cancellationToken.ThrowIfCancellationRequested();
                            return original.CheckDictionary(nodeReference.Data, source, expected);
                        }).Read(document.Structure.Catalog.CatalogDictionary, document.NumberOfPages) == document.NumberOfPages;
                }
                cancellationToken.ThrowIfCancellationRequested();
                return directPagesQualified.Value;
            });
            var files = reader.Read(document.Structure.Catalog.CatalogDictionary);
            MultipleBookmarkActions = reader.MultipleActions;
            ExternalBookmarks = reader.ExternalBookmarks;
            InactiveBookmarks = reader.InactiveBookmarks;
            NonInheritingBookmarkZooms = reader.NonInheritingZooms;
            return files;
        }
        private int? _qualifiedPageCount;
        public int? ReadQualifiedPageCount() => _qualifiedPageCount = new PdfPigPackagePageTreeReader(Resolve, limits, cancellationToken).Read(document.Structure.Catalog.CatalogDictionary, document.NumberOfPages);
        public IReadOnlyList<PdfHyperlinkActionCount> MultipleHyperlinkActions { get; private set; } = [];
        public IReadOnlyList<PdfExternalHyperlink> ExternalHyperlinks { get; private set; } = [];
        public IReadOnlyList<PdfInactiveHyperlink> InactiveHyperlinks { get; private set; } = [];
        public IReadOnlyList<PdfHyperlinkZoom> NonInheritingHyperlinkZooms { get; private set; } = [];
        public IReadOnlyList<PdfHyperlinkFileTarget> ReadHyperlinkFiles(Stream stream)
        {
            var nullActivation = new PdfPigNullActivationReader(stream, limits, () => Count(0), cancellationToken);
            var reader = new PdfPigPackageHyperlinkReader(Resolve, limits, cancellationToken, reference =>
            {
                // Independently enabled after page-Link identity qualification;
                // do not substitute the ordinary chain-resolving callback.
                Count(0);
                var value = document.Structure.GetObject(reference.Data)?.Data;
                cancellationToken.ThrowIfCancellationRequested();
                return value;
            }, resolveStructureIndex: reference =>
            {
                // Structure metadata has separate one-hop qualification, not
                // file-string evidence or proof of structure-tree validity.
                Count(0);
                var value = document.Structure.GetObject(reference.Data)?.Data;
                cancellationToken.ThrowIfCancellationRequested();
                return value;
            }, resolveFileType: reference =>
            {
                // Independent page-Link Filespec Type qualification, one lookup only.
                Count(0);
                var value = document.Structure.GetObject(reference.Data)?.Data;
                cancellationToken.ThrowIfCancellationRequested();
                return value;
            }, confirmNullActivation: reference =>
            {
                Count(0);
                return nullActivation.Check(reference.Data, document.Structure.GetObject(reference.Data));
            }, qualifyNamedDictionary: (reference, expected) =>
            {
                Count(0);
                var source = document.Structure.GetObject(reference.Data);
                cancellationToken.ThrowIfCancellationRequested();
                return nullActivation.CheckDictionary(reference.Data, source, expected);
            }, qualifyNamedPages: () =>
            {
                if (_qualifiedPageCount is null or < 1 || !QualifyVersionCatalog(stream)) return false;
                var catalog = document.Structure.Catalog.CatalogDictionary;
                return new PdfPigPackagePageTreeReader(Resolve, limits, cancellationToken, (reference, expected) =>
                {
                    Count(0);
                    var source = document.Structure.GetObject(reference.Data);
                    cancellationToken.ThrowIfCancellationRequested();
                    return nullActivation.CheckDictionary(reference.Data, source, expected);
                }).Read(catalog, document.NumberOfPages) == _qualifiedPageCount;
            });
            var files = reader.Read(_pages, _pageNumbers, _qualifiedPageCount, document.Structure.Catalog.CatalogDictionary);
            MultipleHyperlinkActions = reader.MultipleActions;
            ExternalHyperlinks = reader.ExternalHyperlinks;
            InactiveHyperlinks = reader.InactiveHyperlinks;
            NonInheritingHyperlinkZooms = reader.NonInheritingZooms;
            return files;
        }
        public PdfOpeningViewFacts? ReadOpeningView()
        {
            try
            {
                Count(0);
                var catalog = document.Structure.Catalog.CatalogDictionary;
                // PDF Reference Table 3.25: absent PageMode defaults to UseNone.
                // A present but unresolvable/wrongly typed entry is not absence.
                var mode = catalog.ContainsKey(NameToken.PageMode) ? Name(Get(catalog, "PageMode")) : "UseNone";
                var actions = catalog.ContainsKey(NameToken.Create("OpenAction")) || catalog.ContainsKey(NameToken.Create("AA"));
                bool? bookmarks = null;
                if (!catalog.ContainsKey(NameToken.Create("Outlines"))) bookmarks = false;
                else if (Get(catalog, "Outlines") is IndirectReferenceToken rootReference &&
                    Dictionary(rootReference) is { } root && Name(Get(root, "Type")) == "Outlines")
                {
                    if (!root.ContainsKey(NameToken.Create("First")) && !root.ContainsKey(NameToken.Create("Last")))
                    {
                        if (!root.ContainsKey(NameToken.Create("Count")) || Resolve(Get(root, "Count")) is NumericToken { HasDecimalPlaces: false, Long: 0 }) bookmarks = false;
                    }
                    else if (Get(root, "First") is IndirectReferenceToken firstReference &&
                        Get(root, "Last") is IndirectReferenceToken lastReference &&
                        ValidItem(firstReference, rootReference) && ValidItem(lastReference, rootReference)) bookmarks = true;
                }
                return new(mode, bookmarks, actions, ReadOpeningZoom(catalog));
            }
            catch (Exception exception) when (exception is not (OperationCanceledException or PdfInspectionLimitException or PackageInputChangedException))
            {
                // Supplemental view evidence cannot turn a read failure into a
                // content-corruption classification or proven bookmark absence.
                return null;
            }

            bool ValidItem(IndirectReferenceToken reference, IndirectReferenceToken parent)
            {
                Count(0);
                return reference.Data != parent.Data && Dictionary(reference) is { } item &&
                    Get(item, "Parent") is IndirectReferenceToken owner && owner.Data == parent.Data &&
                    Text(Resolve(Get(item, "Title"))) is not null;
            }

            PdfOpeningZoomKind ReadOpeningZoom(DictionaryToken catalog)
            {
                Count(0);
                if (catalog.ContainsKey(NameToken.Create("AA")) || catalog.ContainsKey(NameToken.Create("Names")) ||
                    catalog.ContainsKey(NameToken.Create("AcroForm"))) return PdfOpeningZoomKind.Unknown;
                var opening = Get(catalog, "OpenAction");
                if (opening is IndirectReferenceToken openingReference)
                {
                    // PDF Reference 3.2.9/Table 3.25: an indirect array or action
                    // has the same meaning. Qualify one hop only, not reference chains.
                    Count(0);
                    opening = document.Structure.GetObject(openingReference.Data)?.Data;
                    cancellationToken.ThrowIfCancellationRequested();
                }
                if (opening is DictionaryToken action)
                {
                    // PDF Reference Tables 3.25/8.43/8.49: a single GoTo action
                    // uses its D destination. Next (even null) is not qualified here.
                    foreach (var key in action.Data.Keys)
                    {
                        Count(0);
                        if (key is not ("Type" or "S" or "D")) return PdfOpeningZoomKind.Unknown;
                    }
                    if (ActionName(Get(action, "S")) != "GoTo" ||
                        action.ContainsKey(NameToken.Type) && ActionName(Get(action, "Type")) != "Action")
                        return PdfOpeningZoomKind.Unknown;
                    opening = Get(action, "D");
                    if (opening is IndirectReferenceToken destinationReference)
                    {
                        // Section 3.2.9 and Table 8.49 permit an indirect D array.
                        // Resolve one object only; a returned reference is not an array.
                        Count(0);
                        opening = document.Structure.GetObject(destinationReference.Data)?.Data;
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                }
                if (opening is not ArrayToken destination || destination.Length < 2 || destination.Data[0] is not IndirectReferenceToken target ||
                    !_pageNumbers.ContainsKey(target.Data) || _pages.Count != document.NumberOfPages || ReadQualifiedPageCount() is null)
                    return PdfOpeningZoomKind.Unknown;
                foreach (var page in _pages)
                {
                    Count(0);
                    if (page.ContainsKey(NameToken.Create("AA"))) return PdfOpeningZoomKind.Unknown;
                }
                // PDF Reference Table 8.2: direct XYZ zero/null retains zoom;
                // Fit modes and a positive finite XYZ factor explicitly select it.
                // Null in FitH/FitV/FitBH/FitBV retains position, not magnification;
                // null FitR coordinates have unpredictable behavior (p. 583).
                var kind = destination.Data[1] as NameToken;
                if (kind?.Data == "Fit" && destination.Length == 2) return PdfOpeningZoomKind.FitPage;
                if (kind?.Data == "FitB" && destination.Length == 2) return PdfOpeningZoomKind.FitBoundingBox;
                if (destination.Length == 3 && Coordinate(destination.Data[2]))
                {
                    if (kind?.Data == "FitH") return PdfOpeningZoomKind.FitWidth;
                    if (kind?.Data == "FitV") return PdfOpeningZoomKind.FitHeight;
                    if (kind?.Data == "FitBH") return PdfOpeningZoomKind.FitBoundingWidth;
                    if (kind?.Data == "FitBV") return PdfOpeningZoomKind.FitBoundingHeight;
                }
                if (kind?.Data == "FitR" && destination.Length == 6 &&
                    destination.Data[2] is NumericToken left && double.IsFinite(left.Double) &&
                    destination.Data[3] is NumericToken bottom && double.IsFinite(bottom.Double) &&
                    destination.Data[4] is NumericToken right && double.IsFinite(right.Double) &&
                    destination.Data[5] is NumericToken top && double.IsFinite(top.Double) &&
                    right.Double > left.Double && top.Double > bottom.Double) return PdfOpeningZoomKind.FitRectangle;
                if (kind?.Data == "XYZ" && destination.Length == 5 && Coordinate(destination.Data[2]) && Coordinate(destination.Data[3]) &&
                    destination.Data[4] is NumericToken zoom && double.IsFinite(zoom.Double) && zoom.Double > 0)
                    return PdfOpeningZoomKind.FixedFactor;
                return PdfOpeningZoomKind.Unknown;
            }

            static bool Coordinate(IToken value) => value is NullToken || value is NumericToken number && double.IsFinite(number.Double);

            string? ActionName(IToken? value)
            {
                if (value is NameToken name) return name.Data;
                if (value is not IndirectReferenceToken reference) return null;
                Count(0);
                try
                {
                    // Tables 8.43/8.49 allow name objects; section 3.2.9 permits
                    // indirect representation. Qualify one lookup, never a chain.
                    var resolved = document.Structure.GetObject(reference.Data)?.Data;
                    cancellationToken.ThrowIfCancellationRequested();
                    return (resolved as NameToken)?.Data;
                }
                catch (Exception exception) when (exception is not (OperationCanceledException or PdfInspectionLimitException or PackageInputChangedException))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    throw;
                }
            }
        }
        public IReadOnlyList<PdfFontObservation> ReadFonts()
        {
            try { return new PdfPigPackageFontReader(document, Resolve, Count, () => ReadQualifiedPageCount() is not null).Read(); }
            catch (Exception exception) when (exception is not (OperationCanceledException or PdfInspectionLimitException))
            {
                // Optional font traversal cannot reclassify already parsed contents
                // as corrupt (3102), or turn absent font evidence into a Pass (5005).
                return [];
            }
        }

        public void Read()
        {
            var catalog = document.Structure.Catalog.CatalogDictionary;
            _uriBase = Dictionary(Get(catalog, "URI")) is { } uri && Get(uri, "Base") is not null;
            ReadPages(Get(catalog, "Pages"), 0);
            if (_pages.Count != document.NumberOfPages) Unknown("Page tree count differs from parsed page count.", destinations: true);
            if (Get(catalog, "Dests") is { } oldDestinations)
            {
                if (Dictionary(oldDestinations) is not { } old) Unknown("Invalid catalog Dests dictionary.", destinations: true);
                else foreach (var (name, target) in old.Data) AddDestination(name, target);
            }
            if (Get(catalog, "Names") is { } namesToken)
            {
                if (Dictionary(namesToken) is not { } names) Unknown("Invalid catalog Names dictionary.", destinations: true);
                else if (Get(names, "Dests") is { } tree) ReadNames(tree, 0);
            }
            for (var index = 0; index < _pages.Count; index++)
            {
                Count(0);
                var page = _pages[index];
                if (Get(page, "Annots") is { } annots)
                {
                    if (Resolve(annots) is not ArrayToken array) Unknown("Invalid annotation array.");
                    else for (var annotationIndex = 0; annotationIndex < array.Length; annotationIndex++)
                    {
                        var annotationToken = array.Data[annotationIndex];
                        if (Dictionary(annotationToken) is not { } annotation) { Unknown("Unresolved annotation dictionary."); continue; }
                        ReadMarkup(annotation, index + 1, annotationIndex + 1);
                        var link = Name(Get(annotation, "Subtype")) == "Link";
                        if (link || Get(annotation, "A") is not null || Get(annotation, "Dest") is not null)
                            ReadAction(annotation, $"page[{index + 1}]/annotation[{annotationIndex + 1}]", index + 1, required: link);
                        if (Get(annotation, "AA") is not null) Unknown("Annotation additional actions require further inspection.");
                    }
                }
                if (Get(page, "AA") is not null) Unknown("Page additional actions require further inspection.");
            }
            if (Get(catalog, "Outlines") is { } outlineToken)
            {
                if (Dictionary(outlineToken) is not { } outlines) Unknown("Invalid outline dictionary.");
                else if (Get(outlines, "First") is { } first) ReadOutlines(first, 0);
            }
            if (Get(catalog, "OpenAction") is { } open)
            {
                var value = Resolve(open);
                if (value is DictionaryToken action) ReadAction(new DictionaryToken(new Dictionary<NameToken, IToken> { [NameToken.Create("A")] = action }), "catalog/OpenAction", null, true);
                else AddLink("catalog/OpenAction", null, Destination(value, remote: false));
            }
            if (Get(catalog, "AA") is not null) Unknown("Catalog additional actions require further inspection.");
        }

        private void ReadMarkup(DictionaryToken annotation, int page, int index)
        {
            try
            {
                Count(0);
                if (Get(annotation, "Type") is { } type && Name(type) != "Annot") return;
                var subtype = Name(Get(annotation, "Subtype"));
                // PDF Reference 1.7 Table 8.20: file attachments and sounds are
                // markup too. This identifies the annotation, not payload validity.
                if (subtype is not ("Text" or "FreeText" or "Highlight" or "Underline" or "StrikeOut" or "Squiggly" or
                    "Stamp" or "Ink" or "Line" or "Square" or "Circle" or "Polygon" or "PolyLine" or "Caret" or "FileAttachment" or "Sound")) return;
                if (Resolve(Get(annotation, "Rect")) is not ArrayToken { Length: 4 } rectangle) return;
                foreach (var coordinate in rectangle.Data)
                {
                    Count(0);
                    if (Resolve(coordinate) is not NumericToken number || !double.IsFinite(number.Double)) return;
                }
                if (Get(annotation, "P") is { } owner &&
                    (owner is not IndirectReferenceToken reference || !_pageNumbers.TryGetValue(reference.Data, out var actualPage) || actualPage != page)) return;
                MarkupAnnotations.Add(new($"page[{page}]/annotation[{index}]", page, subtype));
            }
            catch (Exception exception) when (exception is not (OperationCanceledException or PdfInspectionLimitException or PackageInputChangedException))
            {
                // A supplemental annotation observation is not content corruption.
                // Do not erase previously established annotations on another object.
            }
        }

        private void ReadPages(IToken? token, int depth)
        {
            Count(depth);
            var raw = token;
            if (Dictionary(token) is not { } node || !_pageTree.Add(node)) { Unknown("Invalid or repeated page tree node.", destinations: true); return; }
            if (Name(Get(node, "Type")) == "Page")
            {
                if (_pages.Count >= limits.MaxPdfPages) throw new PdfInspectionLimitException("PDF page tree limit exceeded.");
                _pages.Add(node);
                if (raw is IndirectReferenceToken reference) _pageNumbers.TryAdd(reference.Data, _pages.Count);
                return;
            }
            if (Name(Get(node, "Type")) != "Pages" || Resolve(Get(node, "Kids")) is not ArrayToken children)
            { Unknown("Invalid page tree branch.", destinations: true); return; }
            foreach (var child in children.Data) ReadPages(child, depth + 1);
        }

        private void ReadNames(IToken token, int depth)
        {
            Count(depth);
            if (Dictionary(token) is not { } node || !_nameTree.Add(node)) { Unknown("Invalid or repeated destination name-tree node.", destinations: true); return; }
            if (Get(node, "Names") is { } entries)
            {
                if (Resolve(entries) is not ArrayToken array || array.Length % 2 != 0) Unknown("Malformed destination name pairs.", destinations: true);
                else for (var index = 0; index < array.Length; index += 2)
                {
                    var name = Text(Resolve(array.Data[index]));
                    if (name is null) Unknown("Invalid destination name.", destinations: true);
                    else AddDestination(name, array.Data[index + 1]);
                }
            }
            if (Get(node, "Kids") is { } kids)
            {
                if (Resolve(kids) is not ArrayToken array) Unknown("Invalid destination name-tree children.", destinations: true);
                else foreach (var child in array.Data) ReadNames(child, depth + 1);
            }
            if (Get(node, "Names") is null && Get(node, "Kids") is null) Unknown("Empty destination name-tree node.", destinations: true);
        }

        private void AddDestination(string name, IToken token)
        {
            Count(0);
            var resolved = Resolve(token);
            if (resolved is DictionaryToken dictionary) resolved = Resolve(Get(dictionary, "D"));
            var target = Destination(resolved, remote: false);
            if (target.NamedDestination is not null || target.UnsupportedReason is not null)
                Unknown("Named destination does not identify a supported explicit destination.", destinations: true);
            Destinations.Add(new(name, target.PageNumber, target.Invalid));
        }

        private void ReadOutlines(IToken first, int depth)
        {
            IToken? token = first;
            while (token is not null)
            {
                Count(depth);
                if (Dictionary(token) is not { } node || !_outlines.Add(node)) { Unknown("Invalid or repeated outline node."); return; }
                BookmarkCount++;
                BookmarkDepth = Math.Max(BookmarkDepth, depth + 1);
                ReadAction(node, $"outline[{BookmarkCount}]", null, false);
                if (Get(node, "First") is { } child) ReadOutlines(child, depth + 1);
                token = Get(node, "Next");
            }
        }

        private void ReadAction(DictionaryToken node, string path, int? sourcePage, bool required)
        {
            Count(0);
            var destination = Get(node, "Dest");
            var actionToken = Get(node, "A");
            if (destination is not null && actionToken is not null) Unknown("An object has both a Dest and an action.");
            if (destination is not null) AddLink(path, sourcePage, Destination(destination, remote: false));
            if (actionToken is null)
            {
                if (required && destination is null) AddLink(path, sourcePage, new(Invalid: true));
                return;
            }
            if (Dictionary(actionToken) is not { } action) { AddLink(path, sourcePage, new(Invalid: true)); return; }
            var kind = Name(Get(action, "S"));
            PdfDestinationTarget target;
            switch (kind)
            {
                case "URI":
                    var uri = Text(Resolve(Get(action, "URI")));
                    target = new(Uri: uri, Invalid: string.IsNullOrEmpty(uri), UnsupportedReason: _uriBase ? "Catalog URI Base changes relative URI semantics." : null);
                    break;
                case "GoTo": target = Destination(Get(action, "D"), remote: false); break;
                case "GoToR":
                    var fileToken = Resolve(Get(action, "F"));
                    var file = fileToken is DictionaryToken specification ? Text(Resolve(Get(specification, "UF") ?? Get(specification, "F"))) : Text(fileToken);
                    target = Destination(Get(action, "D"), remote: true) with { FileSpecification = file };
                    if (string.IsNullOrEmpty(file)) target = target with { Invalid = true };
                    break;
                default: target = new(UnsupportedReason: "Unsupported PDF action: " + (kind ?? "missing action type")); break;
            }
            AddLink(path + "/" + kind, sourcePage, target);
            if (Get(action, "Next") is not null) Unknown("Chained PDF actions require further inspection.");
        }

        private PdfDestinationTarget Destination(IToken? token, bool remote)
        {
            var resolved = Resolve(token);
            if (resolved is NameToken name) return new(NamedDestination: name.Data);
            if (Text(resolved) is { } text) return new(NamedDestination: text);
            if (resolved is not ArrayToken array || array.Length < 2) return new(Invalid: true);
            var type = Name(array.Data[1]);
            if (type is not ("XYZ" or "Fit" or "FitH" or "FitV" or "FitR" or "FitB" or "FitBH" or "FitBV"))
                return new(UnsupportedReason: "Unknown explicit destination type.");
            if (remote)
            {
                if (Resolve(array.Data[0]) is NumericToken number && !number.HasDecimalPlaces && number.Long is >= 0 and < int.MaxValue)
                    return new(PageNumber: (int)number.Long + 1); // GoToR uses a zero-based page index.
                return new(Invalid: true);
            }
            return array.Data[0] is IndirectReferenceToken reference && _pageNumbers.TryGetValue(reference.Data, out var page)
                ? new(PageNumber: page) : new(Invalid: true);
        }

        private void AddLink(string path, int? page, PdfDestinationTarget target)
        {
            if (Links.Count >= limits.MaxPdfLinks) throw new PdfInspectionLimitException("PDF link limit exceeded.");
            if (target.UnsupportedReason is not null) Unknown(target.UnsupportedReason);
            Links.Add(new(path, page, target));
        }

        private void Unknown(string reason, bool destinations = false)
        {
            NavigationComplete = false;
            if (destinations) DestinationsComplete = false;
            if (!Reasons.Contains(reason, StringComparer.Ordinal)) Reasons.Add(reason);
        }

        private void Count(int depth)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++_objects > limits.MaxPdfObjects || depth > limits.MaxPdfDepth)
                throw new PdfInspectionLimitException("PDF navigation/form object/depth limit exceeded.");
        }

        private IToken? Resolve(IToken? token)
        {
            var visited = new HashSet<IndirectReference>();
            while (token is IndirectReferenceToken reference)
            {
                Count(visited.Count);
                if (!visited.Add(reference.Data)) return null;
                token = document.Structure.GetObject(reference.Data)?.Data;
            }
            return token;
        }
        private DictionaryToken? Dictionary(IToken? token) => Resolve(token) as DictionaryToken;
        private string? Name(IToken? token) => (Resolve(token) as NameToken)?.Data;
        private static string? Text(IToken? token) => token switch { StringToken value => value.Data, HexToken value => value.Data, _ => null };
        private static IToken? Get(DictionaryToken dictionary, string name) => dictionary.TryGet(NameToken.Create(name), out var token) ? token : null;
    }

    private sealed class CancellationStream(Stream inner, CancellationToken cancellationToken) : Stream
    {
        private ExceptionDispatchInfo? _inputChange;
        public void ThrowIfInputChanged() => _inputChange?.Throw();
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => Observe(() => inner.Length);
        public override long Position { get => Observe(() => inner.Position); set => Observe(() => { inner.Position = value; return value; }); }
        public override int Read(byte[] buffer, int offset, int count) => Observe(() => inner.Read(buffer, offset, count));
        public override int Read(Span<byte> buffer)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return inner.Read(buffer); }
            catch (PackageInputChangedException exception) { _inputChange ??= ExceptionDispatchInfo.Capture(exception); throw; }
        }
        public override int ReadByte() => Observe(inner.ReadByte);
        public override long Seek(long offset, SeekOrigin origin) => Observe(() => inner.Seek(offset, origin));
        private T Observe<T>(Func<T> action)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return action(); }
            catch (PackageInputChangedException exception) { _inputChange ??= ExceptionDispatchInfo.Capture(exception); throw; }
        }
        public override void Flush() => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        // The caller owns the captured stream.
    }
}
