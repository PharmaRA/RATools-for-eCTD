using RATools.Application.PackageValidation;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace RATools.Infrastructure.PackageValidation;

// Qualified outline identity is independent of generic navigation-link labels.
// All structural links must agree before any candidate is published.
internal sealed class PdfPigPackageBookmarkReader(Func<IToken?, IToken?> resolve, PackageReadLimits limits, CancellationToken token,
    Func<IndirectReferenceToken, IToken?>? resolveFileString = null,
    Func<IndirectReferenceToken, IToken?>? resolveFileType = null,
    Func<IndirectReferenceToken, bool>? qualifyLocalPage = null,
    Func<IndirectReferenceToken, DictionaryToken, bool>? qualifyNamedDictionary = null,
    Func<bool>? qualifyNamedCatalog = null,
    Func<IndirectReferenceToken, bool>? qualifyDirectPage = null)
{
    private readonly HashSet<IndirectReference> _seen = [];
    private readonly List<PdfBookmarkFileTarget> _targets = [];
    private readonly List<PdfBookmarkActionCount> _actions = [];
    private readonly List<PdfBookmarkActionCount> _uriActions = [];
    private readonly List<PdfExternalBookmark> _external = [];
    private readonly List<PdfInactiveBookmark> _inactive = [];
    private readonly List<PdfInactiveBookmark> _nullInactive = [];
    private readonly List<PdfBookmarkZoom> _zooms = [];
    private readonly List<PdfBookmarkZoom> _directZooms = [];
    private readonly List<(IndirectReferenceToken Reference, DictionaryToken Dictionary)> _namedTree = [];
    private bool _complete;
    private DictionaryToken? _catalog;
    private bool _baseChecked;
    private Uri? _webBase;
    internal IReadOnlyList<PdfBookmarkActionCount> MultipleActions => _complete ? _actions.ToArray() : [];
    internal IReadOnlyList<PdfExternalBookmark> ExternalBookmarks => _complete ? _external.ToArray() : [];
    internal IReadOnlyList<PdfInactiveBookmark> InactiveBookmarks => _complete ? _inactive.ToArray() : [];
    internal IReadOnlyList<PdfBookmarkZoom> NonInheritingZooms => _complete ? _zooms.ToArray() : [];
    private int _work = limits.MaxPdfObjects;
    private int _items;

    internal IReadOnlyList<PdfBookmarkFileTarget> Read(DictionaryToken catalog)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            _catalog = catalog;
            if (Get(catalog, "Outlines") is not IndirectReferenceToken rootReference ||
                Resolve(rootReference) is not DictionaryToken root || Name(Get(root, "Type")) != "Outlines") return [];
            _seen.Add(rootReference.Data);
            if (qualifyNamedDictionary is not null) _namedTree.Add((rootReference, root));
            _complete = Children(root, rootReference, 0);
            if (_complete && (_uriActions.Count > 0 || _nullInactive.Count > 0 || _directZooms.Count > 0 || _targets.Any(target => target.HasQualifiedNamedDestination)))
            {
                if (QualifyNamedTree())
                {
                    _actions.AddRange(_uriActions);
                    _inactive.AddRange(_nullInactive);
                    _zooms.AddRange(_directZooms);
                }
                else
                for (var index = 0; index < _targets.Count; index++)
                {
                    Tick();
                    _targets[index] = _targets[index] with { HasQualifiedNamedDestination = false, NamedDestinationKey = null };
                }
            }
            return _complete ? _targets.ToArray() : [];
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or PackageInputChangedException))
        {
            // Supplementary evidence failure is not document corruption or proof of absence.
            token.ThrowIfCancellationRequested();
            return [];
        }
    }

    private bool QualifyNamedTree()
    {
        if (qualifyNamedDictionary is null || qualifyNamedCatalog is null) return false;
        Tick();
        var catalogQualified = qualifyNamedCatalog();
        token.ThrowIfCancellationRequested();
        if (!catalogQualified) return false;
        foreach (var entry in _namedTree)
        {
            Tick();
            var qualified = qualifyNamedDictionary(entry.Reference, entry.Dictionary);
            token.ThrowIfCancellationRequested();
            if (!qualified) return false;
        }
        return true;
    }

    private bool Children(DictionaryToken parent, IndirectReferenceToken parentReference, int depth)
    {
        Tick(); if (depth > limits.MaxPdfDepth) return false;
        var first = Get(parent, "First"); var last = Get(parent, "Last");
        if (first is null && last is null) return true;
        if (first is not IndirectReferenceToken current || last is not IndirectReferenceToken end) return false;
        IndirectReferenceToken? previous = null;
        while (true)
        {
            Tick();
            if (!_seen.Add(current.Data) || ++_items > limits.MaxPdfLinks || Resolve(current) is not DictionaryToken item ||
                Get(item, "Parent") is not IndirectReferenceToken owner || owner.Data != parentReference.Data ||
                Text(Resolve(Get(item, "Title"))) is null) return false;
            var prev = Get(item, "Prev");
            if (previous is null ? prev is not null : prev is not IndirectReferenceToken back || back.Data != previous.Data) return false;
            if (qualifyNamedDictionary is not null) _namedTree.Add((current, item));
            ReadAction(item, _items);
            ReadExternal(item, _items);
            ReadZoom(item, _items);
            // Key absence is not a failed resolution or an explicit null value.
            // Parent outline items may act as expand/collapse headings; leave them unknown.
            if (!HasAny(item, "A", "Dest", "AA", "SE", "First", "Last") &&
                (!HasAny(item, "Count") || Get(item, "Count") is NumericToken { HasDecimalPlaces: false, Long: 0 }))
                _inactive.Add(new($"outline[{_items}]"));
            else if (qualifyNamedDictionary is not null && qualifyNamedCatalog is not null &&
                !HasAny(item, "SE", "First", "Last") &&
                (!HasAny(item, "Count") || Get(item, "Count") is NumericToken { HasDecimalPlaces: false, Long: 0 }) &&
                Get(item, "A") is null or NullToken && Get(item, "Dest") is null or NullToken && Get(item, "AA") is null or NullToken &&
                (Get(item, "A") is NullToken || Get(item, "Dest") is NullToken || Get(item, "AA") is NullToken))
                _nullInactive.Add(new($"outline[{_items}]"));
            var actionReader = new PdfPigPackageBookmarkActionReader(Resolve, limits, token, allowXyz: true, allowAxisFit: true, allowBoxFit: true,
                allowFileSpecification: true, resolveFileString: resolveFileString is null ? null : ResolveFileString,
                resolveFileType: resolveFileType is null ? null : ResolveFileType,
                qualifyUriAction: qualifyNamedCatalog is null ? null : qualifyNamedDictionary);
            if (actionReader.Read(item) is int count && count > 1)
                (actionReader.HasUriActions ? _uriActions : _actions).Add(new($"outline[{_items}]/A", count));
            if (!Children(item, current, depth + 1)) return false;
            var next = Get(item, "Next");
            if (next is null) return current.Data == end.Data;
            if (current.Data == end.Data || next is not IndirectReferenceToken forward) return false;
            previous = current; current = forward;
        }
    }

    private void ReadAction(DictionaryToken item, int number)
    {
        if (HasAny(item, "Dest", "AA") || Resolve(Get(item, "A")) is not DictionaryToken action ||
            Name(Get(action, "S")) != "GoToR" || HasAny(action, "Next") ||
            Get(action, "Type") is not null && Name(Get(action, "Type")) != "Action") return;
        var destination = Resolve(Get(action, "D"));
        long? pageIndex = null;
        // Only an explicit simple destination or nonempty named destination is qualified.
        if (destination is ArrayToken array)
        {
            if (array.Data.Count < 2 || Resolve(array.Data[0]) is not NumericToken { HasDecimalPlaces: false } page || page.Long < 0) return;
            var mode = Name(array.Data[1]);
            if (mode is "Fit" or "FitB" && array.Length == 2) pageIndex = page.Long;
            else if (mode is "FitH" or "FitV" or "FitBH" or "FitBV" && array.Length == 3 && Coordinate(array.Data[2])) pageIndex = page.Long;
            else if (mode == "FitR" && array.Length == 6 && Rectangle(array)) pageIndex = page.Long;
            else if (mode == "XYZ" && array.Length == 5 && Coordinate(array.Data[2]) && Coordinate(array.Data[3]))
            {
                var zoom = Resolve(array.Data[4]);
                if (zoom is not NullToken && (zoom is not NumericToken factor || !double.IsFinite(factor.Double) || factor.Double < 0)) return;
                // GoToR XYZ uses the same nonnegative zero-based page index as
                // Fit; the consumer separately qualifies the target page tree.
                pageIndex = page.Long;
            }
            else return;
        }
        else if (destination is not HexToken { Memory.Length: > 0 } &&
            string.IsNullOrEmpty(Text(destination)) && destination is not NameToken { Data.Length: > 0 }) return;
        var file = Resolve(Get(action, "F"));
        string? value;
        if (file is DictionaryToken specification)
        {
            // Table 3.41: V=false is the ordinary nonvolatile default. Only a
            // direct Boolean false is qualified; other values are not absence.
            if (HasAny(specification, "FS", "EF", "RF", "DOS", "Mac", "Unix", "ID") ||
                HasAny(specification, "V") && Get(specification, "V") is not BooleanToken { Data: false } ||
                Get(specification, "Type") is not null && Name(Get(specification, "Type")) != "Filespec") return;
            value = Text(Resolve(Get(specification, "F")));
            if (Get(specification, "UF") is { } unicode && Text(Resolve(unicode)) != value) return;
        }
        else value = Text(file);
        // Encoding/platform variants require separate qualification, not guessed conversion.
        if (string.IsNullOrWhiteSpace(value) || value.Any(character => character is < ' ' or > '~')) return;
        var named = false;
        if (pageIndex is null && qualifyNamedDictionary is not null && qualifyNamedCatalog is not null && Get(item, "A") is IndirectReferenceToken actionReference &&
            Get(action, "D") is NameToken or StringToken or HexToken && Get(action, "F") is StringToken or HexToken &&
            Get(action, "S") is NameToken { Data: "GoToR" } &&
            (!HasAny(action, "Type") || Get(action, "Type") is NameToken { Data: "Action" }))
        {
            Tick();
            named = qualifyNamedDictionary(actionReference, action);
            token.ThrowIfCancellationRequested();
        }
        var key = named ? PdfPigNamedDestinationKeyReader.Read(Get(action, "D"), limits.MaxFileBytes, Tick) : null;
        _targets.Add(new($"outline[{number}]/A/F", value, pageIndex, named, key));
    }

    private void ReadZoom(DictionaryToken item, int number)
    {
        if (Get(item, "Dest") is ArrayToken direct)
        {
            if (qualifyDirectPage is null || qualifyNamedDictionary is null || qualifyNamedCatalog is null ||
                HasAny(item, "A", "AA", "SE") || direct.Length is < 2 or > 6 ||
                direct.Data[0] is not IndirectReferenceToken page || direct.Data[1] is not NameToken ||
                direct.Data.Skip(2).Any(value => value is not (NumericToken or NullToken))) return;
            Tick();
            var qualified = qualifyDirectPage(page);
            token.ThrowIfCancellationRequested();
            if (!qualified) return;
            var directKind = ReadExplicitZoom(direct);
            if (directKind != PdfBookmarkZoomKind.Unknown) _directZooms.Add(new($"outline[{number}]/Dest", directKind));
            return;
        }
        if (HasAny(item, "Dest", "AA") || Resolve(Get(item, "A")) is not DictionaryToken action) return;
        var subtype = Name(Get(action, "S"));
        if (subtype is not ("GoToR" or "GoTo") || HasAny(action, "Next") ||
            Get(action, "Type") is not null && Name(Get(action, "Type")) != "Action") return;
        ArrayToken destination;
        if (subtype == "GoTo")
        {
            if (qualifyLocalPage is null || action.Data.Count != (HasAny(action, "Type") ? 3 : 2) ||
                Resolve(Get(action, "D")) is not ArrayToken { Length: >= 2 } local ||
                local.Data[0] is not IndirectReferenceToken target) return;
            Tick();
            var qualified = qualifyLocalPage(target);
            token.ThrowIfCancellationRequested();
            if (!qualified) return;
            destination = local;
        }
        else
        {
            if (subtype != "GoToR") return;
            var rawFile = Resolve(Get(action, "F"));
            string? file;
            if (rawFile is DictionaryToken specification)
            {
                if (HasAny(specification, "FS", "EF", "RF", "DOS", "Mac", "Unix", "ID") ||
                    HasAny(specification, "V") && Get(specification, "V") is not BooleanToken { Data: false } ||
                    Get(specification, "Type") is not null && Name(Get(specification, "Type")) != "Filespec") return;
                file = Text(Resolve(Get(specification, "F")));
                if (Get(specification, "UF") is { } unicode && Text(Resolve(unicode)) != file) return;
            }
            else file = Text(rawFile);
            if (string.IsNullOrWhiteSpace(file) || file.Any(character => character is < ' ' or > '~') ||
                Resolve(Get(action, "D")) is not ArrayToken remote || remote.Length < 2 ||
                Resolve(remote.Data[0]) is not NumericToken { HasDecimalPlaces: false } page || page.Long < 0) return;
            destination = remote;
        }
        var kind = ReadExplicitZoom(destination);
        if (kind != PdfBookmarkZoomKind.Unknown) _zooms.Add(new($"outline[{number}]/A/D", kind));
    }

    private PdfBookmarkZoomKind ReadExplicitZoom(ArrayToken destination)
    {
        var mode = Name(destination.Data[1]);
        var kind = PdfBookmarkZoomKind.Unknown;
        if (mode == "Fit" && destination.Length == 2) kind = PdfBookmarkZoomKind.FitPage;
        else if (mode == "FitB" && destination.Length == 2) kind = PdfBookmarkZoomKind.FitBoundingBox;
        else if (mode == "FitR" && destination.Length == 6 && Rectangle(destination)) kind = PdfBookmarkZoomKind.FitRectangle;
        else if (mode is "FitBH" or "FitBV" && destination.Length == 3 && Coordinate(destination.Data[2]))
            kind = mode == "FitBH" ? PdfBookmarkZoomKind.FitBoundingWidth : PdfBookmarkZoomKind.FitBoundingHeight;
        else if (mode is "FitH" or "FitV" && destination.Length == 3 && Coordinate(destination.Data[2]))
            kind = mode == "FitH" ? PdfBookmarkZoomKind.FitWidth : PdfBookmarkZoomKind.FitHeight;
        else if (mode == "XYZ" && destination.Length == 5 && Coordinate(destination.Data[2]) && Coordinate(destination.Data[3]) &&
            Resolve(destination.Data[4]) is NumericToken zoom && double.IsFinite(zoom.Double) && zoom.Double > 0)
            kind = PdfBookmarkZoomKind.FixedFactor;
        // PDF Reference 1.7 Table 8.2: XYZ zoom 0/null retains the current factor;
        // FitH/FitV/FitBH/FitBV null coordinates retain position, not magnification.
        return kind;
    }

    private bool Coordinate(IToken value) => Resolve(value) switch
    {
        NullToken => true,
        NumericToken number => double.IsFinite(number.Double),
        _ => false
    };

    private bool Rectangle(ArrayToken destination)
    {
        // Table 8.2 leaves null FitR coordinates unpredictable. Qualify only
        // finite positive-area rectangles; no normalization or coordinate repair.
        return Resolve(destination.Data[2]) is NumericToken left && double.IsFinite(left.Double) &&
            Resolve(destination.Data[3]) is NumericToken bottom && double.IsFinite(bottom.Double) &&
            Resolve(destination.Data[4]) is NumericToken right && double.IsFinite(right.Double) &&
            Resolve(destination.Data[5]) is NumericToken top && double.IsFinite(top.Double) &&
            right.Double > left.Double && top.Double > bottom.Double;
    }

    private void ReadExternal(DictionaryToken item, int number)
    {
        if (HasAny(item, "Dest", "AA") || Resolve(Get(item, "A")) is not DictionaryToken action ||
            Name(Get(action, "S")) != "URI" || HasAny(action, "Next", "IsMap") ||
            Get(action, "Type") is not null && Name(Get(action, "Type")) != "Action") return;
        var text = Text(Resolve(Get(action, "URI")));
        if (string.IsNullOrEmpty(text) || text.Any(character => character is <= ' ' or > '~')) return;
        Uri? uri;
        if (Uri.TryCreate(text, UriKind.Absolute, out var absolute))
        {
            if (!absolute.IsWellFormedOriginalString()) return;
            uri = absolute;
        }
        else
        {
            // PDF Reference Table 8.57 supplies the base for relative URI actions.
            // Only unambiguous ASCII path characters are qualified here; do not
            // decode percent escapes or infer a base from the document location.
            if (text.StartsWith('/') || text.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '-' or '~' or '/')) ||
                WebBase() is not { } basis || !Uri.TryCreate(text, UriKind.Relative, out var relative) || !relative.IsWellFormedOriginalString() ||
                !Uri.TryCreate(basis, relative, out uri)) return;
        }
        var kind = uri.Scheme switch
        {
            "http" or "https" when uri.Host.Length > 0 => PdfExternalBookmarkKind.Web,
            "mailto" when uri.Host.Length > 0 => PdfExternalBookmarkKind.Email,
            _ => PdfExternalBookmarkKind.Unknown
        };
        // Do not retain the address or query in the new regulatory evidence.
        if (kind != PdfExternalBookmarkKind.Unknown) _external.Add(new($"outline[{number}]/A/URI", kind));
    }

    private Uri? WebBase()
    {
        if (_baseChecked) return _webBase;
        _baseChecked = true;
        if (_catalog is null || Resolve(Get(_catalog, "URI")) is not DictionaryToken dictionary ||
            Text(Resolve(Get(dictionary, "Base"))) is not { Length: > 0 } text ||
            text.Any(character => character is <= ' ' or > '~' or '\\' or '%' or '?' or '#') ||
            !Uri.TryCreate(text, UriKind.Absolute, out var value) || !value.IsWellFormedOriginalString() ||
            value.Scheme is not ("http" or "https") || value.Host.Length == 0 || value.UserInfo.Length != 0) return null;
        return _webBase = value;
    }

    private void Tick() { token.ThrowIfCancellationRequested(); if (_work-- <= 0) throw new PdfInspectionLimitException("Bookmark evidence budget exceeded."); }
    private IToken? ResolveFileString(IndirectReferenceToken value) { Tick(); var resolved = resolveFileString!(value); token.ThrowIfCancellationRequested(); return resolved; }
    private IToken? ResolveFileType(IndirectReferenceToken value) { Tick(); var resolved = resolveFileType!(value); token.ThrowIfCancellationRequested(); return resolved; }
    private IToken? Resolve(IToken? value) { Tick(); var resolved = resolve(value); token.ThrowIfCancellationRequested(); return resolved; }
    private string? Name(IToken? value) => (Resolve(value) as NameToken)?.Data;
    private static string? Text(IToken? value) => value switch { StringToken text => text.Data, HexToken text => text.Data, _ => null };
    private static bool HasAny(DictionaryToken dictionary, params string[] names) => names.Any(name => dictionary.ContainsKey(NameToken.Create(name)));
    private static IToken? Get(DictionaryToken dictionary, string name) => dictionary.TryGet(NameToken.Create(name), out var value) ? value : null;
}
