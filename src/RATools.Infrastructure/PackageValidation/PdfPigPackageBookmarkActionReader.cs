using RATools.Application.PackageValidation;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace RATools.Infrastructure.PackageValidation;

// Counts complete supported action executions, never outline sibling links.
internal sealed class PdfPigPackageBookmarkActionReader(Func<IToken?, IToken?> resolve, PackageReadLimits limits, CancellationToken token,
    bool allowXyz = false, bool allowAxisFit = false, bool allowBoxFit = false, bool allowFileSpecification = false,
    Func<IndirectReferenceToken, IToken?>? resolveFileString = null,
    Func<IndirectReferenceToken, IToken?>? resolveFileType = null,
    Func<IndirectReferenceToken, DictionaryToken, bool>? qualifyUriAction = null)
{
    private readonly HashSet<IndirectReference> _activeReferences = [];
    private readonly HashSet<DictionaryToken> _activeDictionaries = new(ReferenceEqualityComparer.Instance);
    private int _work = limits.MaxPdfObjects;
    private int _count;
    private readonly List<(IndirectReferenceToken? Reference, DictionaryToken Dictionary)> _originalActions = [];
    internal bool HasUriActions { get; private set; }

    internal int? Read(DictionaryToken item)
    {
        try
        {
            if (Has(item, "Dest") || Has(item, "AA") || Get(item, "A") is not { } action || !Walk(action, 0)) return null;
            if (HasUriActions)
                foreach (var original in _originalActions)
                {
                    Tick();
                    if (original.Reference is null || qualifyUriAction is null) return null;
                    var qualified = qualifyUriAction(original.Reference, original.Dictionary);
                    token.ThrowIfCancellationRequested();
                    if (!qualified) return null;
                }
            return _count;
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or PackageInputChangedException))
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private bool Walk(IToken raw, int depth)
    {
        Tick(); if (depth > limits.MaxPdfDepth) return false;
        var reference = raw as IndirectReferenceToken;
        if (reference is not null && !_activeReferences.Add(reference.Data)) return false;
        DictionaryToken? action = null;
        try
        {
            if (Resolve(raw) is not DictionaryToken dictionary || !_activeDictionaries.Add(dictionary)) return false;
            action = dictionary;
            if (++_count > limits.MaxPdfLinks ||
                Has(action, "Type") && Name(Get(action, "Type")) != "Action") return false;
            if (qualifyUriAction is not null) _originalActions.Add((reference, action));
            var subtype = Name(Get(action, "S"));
            if (subtype == "URI")
            {
                if (qualifyUriAction is null || Get(action, "S") is not NameToken { Data: "URI" } ||
                    Has(action, "Type") && Get(action, "Type") is not NameToken { Data: "Action" } ||
                    Has(action, "IsMap") && Get(action, "IsMap") is not BooleanToken) return false;
                foreach (var key in action.Data.Keys)
                {
                    Tick();
                    if (key is not ("Type" or "S" or "URI" or "IsMap" or "Next")) return false;
                }
                var uri = Text(Get(action, "URI"));
                if (string.IsNullOrEmpty(uri) || uri.Any(character => character is <= ' ' or > '~') ||
                    !Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || !parsed.IsWellFormedOriginalString() || parsed.Scheme is not ("http" or "https") ||
                    string.IsNullOrEmpty(parsed.Host)) return false;
                HasUriActions = true;
            }
            else
            {
            if (subtype != "GoToR") return false;
            var fileToken = Resolve(Get(action, "F"));
            string? file;
            if (fileToken is DictionaryToken specification)
            {
                // Tables 3.41/8.50: qualify only the simple dictionary form,
                // separately enabled by each identity-qualified caller.
                if (!allowFileSpecification) return false;
                foreach (var key in specification.Data.Keys)
                {
                    Tick();
                    if (key is not ("Type" or "F" or "UF" or "V")) return false;
                }
                if (Has(specification, "Type"))
                {
                    var type = Get(specification, "Type");
                    if (type is IndirectReferenceToken typeReference)
                    {
                        // The file-string callback does not qualify a different field.
                        if (resolveFileType is null) return false;
                        Tick();
                        try { type = resolveFileType(typeReference); }
                        catch (Exception exception) when (exception is not (OperationCanceledException or PackageInputChangedException))
                        { token.ThrowIfCancellationRequested(); throw; }
                        token.ThrowIfCancellationRequested();
                    }
                    if (type is not NameToken { Data: "Filespec" }) return false;
                }
                if (Has(specification, "V") && Get(specification, "V") is not BooleanToken { Data: false }) return false;
                var fileValue = Get(specification, "F");
                if (fileValue is IndirectReferenceToken fileReference)
                {
                    if (resolveFileString is null) return false;
                    Tick();
                    try { fileValue = resolveFileString(fileReference); }
                    catch (Exception exception) when (exception is not (OperationCanceledException or PackageInputChangedException))
                    { token.ThrowIfCancellationRequested(); throw; }
                    token.ThrowIfCancellationRequested();
                }
                file = Text(fileValue);
                if (Has(specification, "UF") && Text(Get(specification, "UF")) != file) return false;
            }
            else file = Text(fileToken);
            if (string.IsNullOrWhiteSpace(file) || file.Any(character => character is < ' ' or > '~')) return false;
            var destination = Resolve(Get(action, "D"));
            if (destination is ArrayToken array)
            {
                if (array.Length < 2 || Resolve(array.Data[0]) is not NumericToken { HasDecimalPlaces: false } page || page.Long < 0) return false;
                var mode = Name(array.Data[1]);
                if (mode == "Fit" && array.Length == 2) { }
                else if (allowAxisFit && mode is "FitH" or "FitV" && array.Length == 3 && Coordinate(array.Data[2])) { }
                else if (allowBoxFit && mode == "FitB" && array.Length == 2) { }
                else if (allowBoxFit && mode is "FitBH" or "FitBV" && array.Length == 3 && Coordinate(array.Data[2])) { }
                else if (allowBoxFit && mode == "FitR" && array.Length == 6 && Rectangle(array)) { }
                else if (allowXyz && mode == "XYZ" && array.Length == 5 && Coordinate(array.Data[2]) && Coordinate(array.Data[3]))
                {
                    var zoom = Resolve(array.Data[4]);
                    if (zoom is not NullToken && (zoom is not NumericToken factor || !double.IsFinite(factor.Double) || factor.Double < 0)) return false;
                }
                else return false;
            }
            else if (string.IsNullOrEmpty(Text(destination)) && destination is not NameToken { Data.Length: > 0 }) return false;
            }
            if (Get(action, "Next") is not { } next) return true;
            if (Resolve(next) is ArrayToken actions)
            {
                foreach (var child in actions.Data) { Tick(); if (!Walk(child, depth + 1)) return false; }
                return true;
            }
            return Walk(next, depth + 1);
        }
        finally
        {
            if (action is not null) _activeDictionaries.Remove(action);
            if (reference is not null) _activeReferences.Remove(reference.Data);
        }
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
    private void Tick() { token.ThrowIfCancellationRequested(); if (_work-- <= 0) throw new PdfInspectionLimitException("Bookmark action evidence budget exceeded."); }
    private IToken? Resolve(IToken? value) { Tick(); return resolve(value); }
    private string? Name(IToken? value) => (Resolve(value) as NameToken)?.Data;
    private static string? Text(IToken? value) => value switch { StringToken text => text.Data, HexToken text => text.Data, _ => null };
    private static bool Has(DictionaryToken dictionary, string name) => dictionary.ContainsKey(NameToken.Create(name));
    private static IToken? Get(DictionaryToken dictionary, string name) => dictionary.TryGet(NameToken.Create(name), out var value) ? value : null;
}
