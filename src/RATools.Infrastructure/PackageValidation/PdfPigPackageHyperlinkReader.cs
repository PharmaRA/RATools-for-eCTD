using RATools.Application.PackageValidation;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace RATools.Infrastructure.PackageValidation;

// Independent page-Link identity, not a classification inferred from a generic link label.
internal sealed class PdfPigPackageHyperlinkReader(Func<IToken?, IToken?> resolve, PackageReadLimits limits, CancellationToken token,
    Func<IndirectReferenceToken, IToken?>? resolveFileString = null,
    Func<IndirectReferenceToken, IToken?>? resolveStructureIndex = null,
    Func<IndirectReferenceToken, IToken?>? resolveFileType = null,
    Func<IndirectReferenceToken, bool>? confirmNullActivation = null,
    Func<IndirectReferenceToken, DictionaryToken, bool>? qualifyNamedDictionary = null,
    Func<bool>? qualifyNamedPages = null)
{
    private int _work = limits.MaxPdfObjects;
    internal IReadOnlyList<PdfHyperlinkActionCount> MultipleActions { get; private set; } = [];
    internal IReadOnlyList<PdfExternalHyperlink> ExternalHyperlinks { get; private set; } = [];
    internal IReadOnlyList<PdfInactiveHyperlink> InactiveHyperlinks { get; private set; } = [];
    internal IReadOnlyList<PdfHyperlinkZoom> NonInheritingZooms { get; private set; } = [];

    internal IReadOnlyList<PdfHyperlinkFileTarget> Read(IReadOnlyList<DictionaryToken> pages,
        IReadOnlyDictionary<IndirectReference, int> pageNumbers, int? qualifiedPageCount, DictionaryToken? catalog = null)
    {
        var candidates = new List<(IndirectReference Reference, PdfHyperlinkFileTarget Target)>();
        var actions = new List<(IndirectReference Reference, PdfHyperlinkActionCount Count)>();
        var uriActions = new List<(IndirectReference Reference, PdfHyperlinkActionCount Count)>();
        var external = new List<(IndirectReference Reference, PdfExternalHyperlink Link)>();
        var inactive = new List<(IndirectReference Reference, PdfInactiveHyperlink Link)>();
        var zooms = new List<(IndirectReference Reference, PdfHyperlinkZoom Zoom)>();
        var directZooms = new List<(IndirectReference Reference, PdfHyperlinkZoom Zoom)>();
        var references = new Dictionary<IndirectReference, int>();
        MultipleActions = [];
        ExternalHyperlinks = [];
        InactiveHyperlinks = [];
        NonInheritingZooms = [];
        try
        {
            token.ThrowIfCancellationRequested();
            if (qualifiedPageCount is null or < 1 || qualifiedPageCount != pages.Count || pageNumbers.Count != pages.Count) return [];
            var entries = 0;
            for (var pageIndex = 0; pageIndex < pages.Count; pageIndex++)
            {
                Tick(); var page = pages[pageIndex];
                if (Get(page, "Annots") is not { } rawAnnotations) continue;
                if (Resolve(rawAnnotations) is not ArrayToken annotations) return [];
                for (var index = 0; index < annotations.Length; index++)
                {
                    Tick(); if (++entries > limits.MaxPdfLinks) return [];
                    if (annotations.Data[index] is not IndirectReferenceToken reference) continue;
                    references[reference.Data] = references.GetValueOrDefault(reference.Data) + 1;
                    try
                    {
                        if (Resolve(reference) is not DictionaryToken annotation || Name(Get(annotation, "Subtype")) != "Link" ||
                            Has(annotation, "Type") && Name(Get(annotation, "Type")) != "Annot" ||
                            HasAny(annotation, "QuadPoints", "OC", "AP")) continue;
                        var hasDestinationOrAdditionalAction = HasAny(annotation, "Dest", "AA");
                        var canCheckNull = confirmNullActivation is not null && Get(annotation, "A") is null or NullToken &&
                            Get(annotation, "Dest") is null or NullToken && Get(annotation, "AA") is null or NullToken;
                        var canCheckDirectZoom = qualifyNamedDictionary is not null && qualifyNamedPages is not null &&
                            !HasAny(annotation, "A", "AA") && Get(annotation, "Dest") is ArrayToken;
                        if (hasDestinationOrAdditionalAction && !canCheckNull && !canCheckDirectZoom) continue;
                        if (Get(annotation, "F") is { } flags && Resolve(flags) is not NumericToken { HasDecimalPlaces: false, Long: 0 }) continue;
                        if (Get(annotation, "P") is { } owner &&
                            (owner is not IndirectReferenceToken ownerReference || !pageNumbers.TryGetValue(ownerReference.Data, out var number) || number != pageIndex + 1)) continue;
                        if (Resolve(Get(annotation, "Rect")) is not ArrayToken { Length: 4 } rectangle) continue;
                        var coordinates = new double[4]; var valid = true;
                        for (var coordinate = 0; coordinate < 4; coordinate++)
                        {
                            if (Resolve(rectangle.Data[coordinate]) is not NumericToken value || !double.IsFinite(value.Double)) { valid = false; break; }
                            coordinates[coordinate] = value.Double;
                        }
                        if (!valid || coordinates[2] <= coordinates[0] || coordinates[3] <= coordinates[1]) continue;
                        var absent = !hasDestinationOrAdditionalAction && !Has(annotation, "A");
                        if ((absent || canCheckNull && confirmNullActivation!(reference)) && QualifiedStructureIndex(annotation))
                            inactive.Add((reference.Data, new($"page[{pageIndex + 1}]/annotation[{index + 1}]", pageIndex + 1)));
                        if (canCheckDirectZoom && Get(annotation, "Subtype") is NameToken { Data: "Link" } &&
                            (!Has(annotation, "Type") || Get(annotation, "Type") is NameToken { Data: "Annot" }) &&
                            Get(annotation, "Dest") is ArrayToken { Length: >= 2 and <= 6 } direct && direct.Data[0] is IndirectReferenceToken directPage &&
                            pageNumbers.ContainsKey(directPage.Data) && direct.Data[1] is NameToken &&
                            direct.Data.Skip(2).All(value => value is NumericToken or NullToken))
                        {
                            var directZoom = ExplicitZoom(direct);
                            if (directZoom != PdfHyperlinkZoomKind.Unknown)
                            {
                                Tick();
                                var qualified = qualifyNamedDictionary!(reference, annotation);
                                token.ThrowIfCancellationRequested();
                                if (qualified) directZooms.Add((reference.Data,
                                    new($"page[{pageIndex + 1}]/annotation[{index + 1}]/Dest", pageIndex + 1, directZoom)));
                            }
                        }
                        if (hasDestinationOrAdditionalAction) continue;
                        var actionReader = new PdfPigPackageBookmarkActionReader(Resolve, limits, token, allowXyz: true, allowAxisFit: true, allowBoxFit: true,
                            allowFileSpecification: true, resolveFileString: resolveFileString is null ? null : ResolveFileString,
                            resolveFileType: resolveFileType is null ? null : ResolveFileType,
                            qualifyUriAction: qualifyNamedPages is null ? null : qualifyNamedDictionary);
                        if (actionReader.Read(annotation) is int count && count > 1)
                        {
                            var observation = new PdfHyperlinkActionCount($"page[{pageIndex + 1}]/annotation[{index + 1}]/A", pageIndex + 1, count);
                            if (!actionReader.HasUriActions) actions.Add((reference.Data, observation));
                            else if (Get(annotation, "Subtype") is NameToken { Data: "Link" } &&
                                (!Has(annotation, "Type") || Get(annotation, "Type") is NameToken { Data: "Annot" }))
                            {
                                Tick();
                                var qualified = qualifyNamedDictionary!(reference, annotation);
                                token.ThrowIfCancellationRequested();
                                if (qualified) uriActions.Add((reference.Data, observation));
                            }
                        }
                        var kind = ReadExternal(annotation, catalog);
                        if (kind is PdfExternalHyperlinkKind.Web or PdfExternalHyperlinkKind.Email)
                            external.Add((reference.Data, new($"page[{pageIndex + 1}]/annotation[{index + 1}]/A/URI", pageIndex + 1, kind)));
                        var zoom = ReadZoom(annotation, pageNumbers);
                        if (zoom is PdfHyperlinkZoomKind.FitPage or PdfHyperlinkZoomKind.FixedFactor or PdfHyperlinkZoomKind.FitWidth or PdfHyperlinkZoomKind.FitHeight or
                            PdfHyperlinkZoomKind.FitRectangle or PdfHyperlinkZoomKind.FitBoundingBox or PdfHyperlinkZoomKind.FitBoundingWidth or PdfHyperlinkZoomKind.FitBoundingHeight)
                            zooms.Add((reference.Data, new($"page[{pageIndex + 1}]/annotation[{index + 1}]/A/D", pageIndex + 1, zoom)));
                        if (Resolve(Get(annotation, "A")) is not DictionaryToken action || Name(Get(action, "S")) != "GoToR" ||
                            Has(action, "Next") || Has(action, "Type") && Name(Get(action, "Type")) != "Action") continue;
                        var destination = Resolve(Get(action, "D"));
                        long? pageTarget = null;
                        if (destination is ArrayToken array)
                        {
                            if (array.Length < 2 || Resolve(array.Data[0]) is not NumericToken { HasDecimalPlaces: false } targetPage || targetPage.Long < 0) continue;
                            var mode = Name(array.Data[1]);
                            if (mode is "Fit" or "FitB" && array.Length == 2) pageTarget = targetPage.Long;
                            else if (mode is "FitH" or "FitV" or "FitBH" or "FitBV" && array.Length == 3 && Coordinate(array.Data[2])) pageTarget = targetPage.Long;
                            else if (mode == "FitR" && array.Length == 6 && Rectangle(array)) pageTarget = targetPage.Long;
                            else if (mode != "XYZ" || array.Length != 5 || !Coordinate(array.Data[2]) || !Coordinate(array.Data[3]) ||
                                Resolve(array.Data[4]) is not NullToken &&
                                (Resolve(array.Data[4]) is not NumericToken factor || !double.IsFinite(factor.Double) || factor.Double < 0)) continue;
                            pageTarget = targetPage.Long;
                        }
                        else if (destination is not HexToken { Memory.Length: > 0 } &&
                            string.IsNullOrEmpty(Text(destination)) && destination is not NameToken { Data.Length: > 0 }) continue;
                        var file = Resolve(Get(action, "F")); string? specification;
                        if (file is DictionaryToken dictionary)
                        {
                            // Table 3.41: only direct nonvolatile false extends this
                            // file-target branch; action chains and zoom stay independent.
                            if (HasAny(dictionary, "FS", "EF", "RF", "DOS", "Mac", "Unix", "ID") ||
                                Has(dictionary, "V") && Get(dictionary, "V") is not BooleanToken { Data: false } ||
                                Has(dictionary, "Type") && Name(Get(dictionary, "Type")) != "Filespec") continue;
                            specification = Text(Resolve(Get(dictionary, "F")));
                            if (Get(dictionary, "UF") is { } unicode && Text(Resolve(unicode)) != specification) continue;
                        }
                        else specification = Text(file);
                        if (string.IsNullOrWhiteSpace(specification) || specification.Any(character => character is < ' ' or > '~')) continue;
                        var named = false;
                        if (pageTarget is null && qualifyNamedDictionary is not null && qualifyNamedPages is not null &&
                            Get(annotation, "A") is IndirectReferenceToken actionReference &&
                            Get(annotation, "Subtype") is NameToken { Data: "Link" } &&
                            (!Has(annotation, "Type") || Get(annotation, "Type") is NameToken { Data: "Annot" }) &&
                            Get(action, "D") is NameToken or StringToken or HexToken && Get(action, "F") is StringToken or HexToken &&
                            Get(action, "S") is NameToken { Data: "GoToR" } &&
                            (!Has(action, "Type") || Get(action, "Type") is NameToken { Data: "Action" }))
                        {
                            Tick();
                            var annotationQualified = qualifyNamedDictionary(reference, annotation);
                            token.ThrowIfCancellationRequested();
                            if (annotationQualified)
                            {
                                Tick();
                                named = qualifyNamedDictionary(actionReference, action);
                                token.ThrowIfCancellationRequested();
                            }
                        }
                        var key = named ? PdfPigNamedDestinationKeyReader.Read(Get(action, "D"), limits.MaxFileBytes, Tick) : null;
                        candidates.Add((reference.Data, new($"page[{pageIndex + 1}]/annotation[{index + 1}]/A/F", pageIndex + 1, specification, pageTarget, named, key)));
                    }
                    catch (Exception exception) when (exception is not (OperationCanceledException or PdfInspectionLimitException or PackageInputChangedException))
                    {
                        token.ThrowIfCancellationRequested();
                        // One unresolved annotation cannot establish a target, or erase another known annotation.
                    }
                }
            }
            token.ThrowIfCancellationRequested();
            if (uriActions.Count > 0 || directZooms.Count > 0 || candidates.Any(candidate => candidate.Target.HasQualifiedNamedDestination))
            {
                Tick();
                var qualified = qualifyNamedPages is not null && qualifyNamedPages();
                token.ThrowIfCancellationRequested();
                if (qualified)
                {
                    actions.AddRange(uriActions);
                    zooms.AddRange(directZooms);
                }
                else
                    for (var index = 0; index < candidates.Count; index++)
                    {
                        Tick();
                        candidates[index] = (candidates[index].Reference, candidates[index].Target with { HasQualifiedNamedDestination = false, NamedDestinationKey = null });
                    }
            }
            var files = candidates.Where(candidate => references[candidate.Reference] == 1).Select(candidate => candidate.Target).ToArray();
            MultipleActions = actions.Where(action => references[action.Reference] == 1).Select(action => action.Count).ToArray();
            ExternalHyperlinks = external.Where(link => references[link.Reference] == 1).Select(link => link.Link).ToArray();
            InactiveHyperlinks = inactive.Where(link => references[link.Reference] == 1).Select(link => link.Link).ToArray();
            NonInheritingZooms = zooms.Where(zoom => references[zoom.Reference] == 1).Select(zoom => zoom.Zoom).ToArray();
            return files;
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or PackageInputChangedException))
        {
            token.ThrowIfCancellationRequested();
            // Incomplete inventory cannot establish unique annotation ownership.
            return [];
        }
    }

    private PdfHyperlinkZoomKind ReadZoom(DictionaryToken annotation, IReadOnlyDictionary<IndirectReference, int> pageNumbers)
    {
        if (Resolve(Get(annotation, "A")) is not DictionaryToken action) return PdfHyperlinkZoomKind.Unknown;
        var subtype = Name(Get(action, "S"));
        if (subtype is not ("GoToR" or "GoTo") || Has(action, "Next") ||
            Has(action, "Type") && Name(Get(action, "Type")) != "Action") return PdfHyperlinkZoomKind.Unknown;
        if (subtype == "GoTo")
        {
            // Tables 8.2 and 8.49: the first operand identifies a leaf in this document's page tree.
            if (action.Data.Count != (Has(action, "Type") ? 3 : 2) ||
                Resolve(Get(action, "D")) is not ArrayToken { Length: >= 2 } local ||
                local.Data[0] is not IndirectReferenceToken target || !pageNumbers.ContainsKey(target.Data))
                return PdfHyperlinkZoomKind.Unknown;
            return ExplicitZoom(local);
        }
        var rawFile = Resolve(Get(action, "F"));
        string? file;
        if (rawFile is DictionaryToken specification)
        {
            // Table 3.41: direct false retains the ordinary nonvolatile identity.
            // Other values and indirect false remain outside this zoom qualification.
            if (HasAny(specification, "FS", "EF", "RF", "DOS", "Mac", "Unix", "ID") ||
                Has(specification, "V") && Get(specification, "V") is not BooleanToken { Data: false } ||
                Has(specification, "Type") && Name(Get(specification, "Type")) != "Filespec") return PdfHyperlinkZoomKind.Unknown;
            file = Text(Resolve(Get(specification, "F")));
            if (Get(specification, "UF") is { } unicode && Text(Resolve(unicode)) != file) return PdfHyperlinkZoomKind.Unknown;
        }
        else file = Text(rawFile);
        if (string.IsNullOrWhiteSpace(file) || file.Any(character => character is < ' ' or > '~') ||
            Resolve(Get(action, "D")) is not ArrayToken destination || destination.Length < 2 ||
            Resolve(destination.Data[0]) is not NumericToken { HasDecimalPlaces: false } page || page.Long < 0) return PdfHyperlinkZoomKind.Unknown;
        return ExplicitZoom(destination);
    }

    private PdfHyperlinkZoomKind ExplicitZoom(ArrayToken destination)
    {
        var mode = Name(destination.Data[1]);
        if (mode == "Fit" && destination.Length == 2) return PdfHyperlinkZoomKind.FitPage;
        if (mode == "FitB" && destination.Length == 2) return PdfHyperlinkZoomKind.FitBoundingBox;
        if (mode == "FitR" && destination.Length == 6 && Rectangle(destination)) return PdfHyperlinkZoomKind.FitRectangle;
        if (mode is "FitBH" or "FitBV" && destination.Length == 3 && Coordinate(destination.Data[2]))
            return mode == "FitBH" ? PdfHyperlinkZoomKind.FitBoundingWidth : PdfHyperlinkZoomKind.FitBoundingHeight;
        if (mode is "FitH" or "FitV" && destination.Length == 3 && Coordinate(destination.Data[2]))
            return mode == "FitH" ? PdfHyperlinkZoomKind.FitWidth : PdfHyperlinkZoomKind.FitHeight;
        if (mode == "XYZ" && destination.Length == 5 && Coordinate(destination.Data[2]) && Coordinate(destination.Data[3]) &&
            Resolve(destination.Data[4]) is NumericToken zoom && double.IsFinite(zoom.Double) && zoom.Double > 0) return PdfHyperlinkZoomKind.FixedFactor;
        // PDF Reference 1.7 Table 8.2: XYZ zoom 0/null retains the current factor;
        // FitH/FitV/FitBH/FitBV null coordinates retain position, not magnification.
        return PdfHyperlinkZoomKind.Unknown;
    }

    private bool Coordinate(IToken value) => Resolve(value) switch
    {
        NullToken => true,
        NumericToken number => double.IsFinite(number.Double),
        _ => false
    };

    private bool Rectangle(ArrayToken destination) =>
        Resolve(destination.Data[2]) is NumericToken left && double.IsFinite(left.Double) &&
        Resolve(destination.Data[3]) is NumericToken bottom && double.IsFinite(bottom.Double) &&
        Resolve(destination.Data[4]) is NumericToken right && double.IsFinite(right.Double) &&
        Resolve(destination.Data[5]) is NumericToken top && double.IsFinite(top.Double) &&
        right.Double > left.Double && top.Double > bottom.Double;

    private PdfExternalHyperlinkKind ReadExternal(DictionaryToken annotation, DictionaryToken? catalog)
    {
        if (Resolve(Get(annotation, "A")) is not DictionaryToken action || Name(Get(action, "S")) != "URI" ||
            HasAny(action, "Next", "IsMap") || Has(action, "Type") && Name(Get(action, "Type")) != "Action") return PdfExternalHyperlinkKind.Unknown;
        var text = Text(Resolve(Get(action, "URI")));
        if (string.IsNullOrEmpty(text) || text.Any(character => character is <= ' ' or > '~')) return PdfExternalHyperlinkKind.Unknown;
        Uri? uri;
        // A leading slash in a PDF URI action refers to the root of its Base
        // (PDF Reference Table 8.57, RFC 2396 Appendix C.1). On some hosts
        // System.Uri also accepts this spelling as an absolute file URI.
        if (!text.StartsWith('/') && Uri.TryCreate(text, UriKind.Absolute, out var absolute))
        {
            if (!absolute.IsWellFormedOriginalString()) return PdfExternalHyperlinkKind.Unknown;
            uri = absolute;
        }
        else
        {
            // PDF Reference Table 8.57 supplies the explicit base for relative URI actions.
            // Restrict this increment to simple ASCII paths; never infer a document-location base.
            if (text.StartsWith("//", StringComparison.Ordinal) || text.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '-' or '~' or '/')) ||
                WebBase(catalog) is not { } basis || !Uri.TryCreate(text, UriKind.Relative, out var relative) || !relative.IsWellFormedOriginalString() ||
                !Uri.TryCreate(basis, relative, out uri)) return PdfExternalHyperlinkKind.Unknown;
        }
        // Classification only: no network access or address retained in regulatory evidence.
        return uri.Scheme switch
        {
            "http" or "https" when uri.Host.Length > 0 => PdfExternalHyperlinkKind.Web,
            "mailto" when uri.Host.Length > 0 => PdfExternalHyperlinkKind.Email,
            _ => PdfExternalHyperlinkKind.Unknown
        };
    }

    private Uri? WebBase(DictionaryToken? catalog)
    {
        if (catalog is null || Resolve(Get(catalog, "URI")) is not DictionaryToken dictionary ||
            Text(Resolve(Get(dictionary, "Base"))) is not { Length: > 0 } text ||
            text.Any(character => character is <= ' ' or > '~' or '\\' or '%' or '?' or '#') ||
            !Uri.TryCreate(text, UriKind.Absolute, out var value) || !value.IsWellFormedOriginalString() ||
            value.Scheme is not ("http" or "https") || value.Host.Length == 0 || value.UserInfo.Length != 0) return null;
        return value;
    }

    private bool QualifiedStructureIndex(DictionaryToken annotation)
    {
        if (!Has(annotation, "StructParent")) return true;
        var value = Get(annotation, "StructParent");
        if (value is IndirectReferenceToken reference)
        {
            if (resolveStructureIndex is null) return false;
            Tick(); value = resolveStructureIndex(reference); token.ThrowIfCancellationRequested();
        }
        return value is NumericToken { HasDecimalPlaces: false, Long: >= 0 };
    }

    private void Tick() { token.ThrowIfCancellationRequested(); if (_work-- <= 0) throw new PdfInspectionLimitException("Hyperlink identity budget exceeded."); }
    private IToken? ResolveFileString(IndirectReferenceToken value) { Tick(); var result = resolveFileString!(value); token.ThrowIfCancellationRequested(); return result; }
    private IToken? ResolveFileType(IndirectReferenceToken value) { Tick(); var result = resolveFileType!(value); token.ThrowIfCancellationRequested(); return result; }
    private IToken? Resolve(IToken? value) { Tick(); var result = resolve(value); token.ThrowIfCancellationRequested(); return result; }
    private string? Name(IToken? value) => (Resolve(value) as NameToken)?.Data;
    private static string? Text(IToken? value) => value switch { StringToken text => text.Data, HexToken text => text.Data, _ => null };
    private static bool Has(DictionaryToken dictionary, string name) => dictionary.ContainsKey(NameToken.Create(name));
    private static bool HasAny(DictionaryToken dictionary, params string[] names) => names.Any(name => Has(dictionary, name));
    private static IToken? Get(DictionaryToken dictionary, string name) => dictionary.TryGet(NameToken.Create(name), out var value) ? value : null;
}
