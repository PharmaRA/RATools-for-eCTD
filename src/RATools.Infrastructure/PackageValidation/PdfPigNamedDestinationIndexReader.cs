using System.Text;
using RATools.Application.PackageValidation;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace RATools.Infrastructure.PackageValidation;

internal sealed class PdfPigNamedDestinationIndexReader(Func<IndirectReference, ObjectToken?> readObject,
    Func<IndirectReference, DictionaryToken, bool> qualifyDictionary, PackageReadLimits limits, CancellationToken token,
    Func<IndirectReference, bool?>? containsQualifiedPage = null,
    Func<IndirectReference, ArrayToken, bool>? qualifyArray = null,
    Func<IndirectReference, string, int?, DictionaryToken, bool>? qualifyInlineDictionary = null,
    Func<IndirectReference, bool>? qualifyNullObject = null,
    Func<IndirectReference, IToken, bool>? qualifyViewParameter = null,
    Func<IndirectReference, NameToken, bool>? qualifyViewMode = null)
{
    private sealed record PageCandidate(string Key, IToken Value, IndirectReference Owner, string EntryKey, int? ArrayIndex);
    private int _work = limits.MaxPdfObjects;
    private int _keys;
    private long _bytes = Math.Min(limits.MaxFileBytes, 1024 * 1024);
    private readonly HashSet<IndirectReference> _seen = [];
    private readonly List<PageCandidate> _namePages = [];
    private readonly List<PageCandidate> _stringPages = [];

    internal PdfNamedDestinationIndex Read(IndirectReference root, DictionaryToken catalog)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (Dictionary(root) is not { } original || !original.Equals(catalog)) return new(false, [], false, []);
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or PackageInputChangedException))
        {
            token.ThrowIfCancellationRequested();
            return new(false, [], false, []);
        }
        var names = new List<string>();
        var strings = new List<string>();
        var namesComplete = Attempt(() => ReadNames(catalog, names));
        var stringsComplete = Attempt(() => ReadStrings(catalog, strings));
        var missingNames = namesComplete ? MissingPages(_namePages) : [];
        var missingStrings = stringsComplete ? MissingPages(_stringPages) : [];
        return new(namesComplete, namesComplete ? names : [], stringsComplete, stringsComplete ? strings : [],
            missingNames, missingStrings);
    }

    private bool Attempt(Func<bool> read)
    {
        try { return read(); }
        catch (Exception exception) when (exception is not (OperationCanceledException or PackageInputChangedException))
        {
            token.ThrowIfCancellationRequested();
            return false;
        }
    }

    private bool ReadNames(DictionaryToken catalog, List<string> names)
    {
        Tick();
        if (!catalog.TryGet(NameToken.Create("Dests"), out var value)) return true;
        if (value is not IndirectReferenceToken reference || Dictionary(reference.Data) is not { } dictionary) return false;
        foreach (var entry in dictionary.Data)
        {
            Tick();
            if (++_keys > limits.MaxPdfLinks || entry.Key.Length == 0 || entry.Key.Length > _bytes) return false;
            _bytes -= entry.Key.Length;
            foreach (var character in entry.Key)
            {
                Tick();
                if (character is < '!' or > '~') return false;
            }
            if (entry.Value is NullToken) continue;
            if (entry.Value is not (ArrayToken or DictionaryToken or IndirectReferenceToken)) return false;
            names.Add(entry.Key);
            RetainPage(entry.Key, entry.Value, _namePages, reference.Data, entry.Key, null);
        }
        names.Sort(StringComparer.Ordinal);
        return true;
    }

    private bool ReadStrings(DictionaryToken catalog, List<string> strings)
    {
        Tick();
        if (!catalog.TryGet(NameToken.Create("Names"), out var value)) return true;
        if (value is not IndirectReferenceToken reference || Dictionary(reference.Data) is not { } names) return false;
        if (!names.TryGet(NameToken.Create("Dests"), out var tree)) return true;
        if (tree is not IndirectReferenceToken root) return false;
        return Walk(root.Data, true, 0, strings, out _, out _);
    }

    private bool Walk(IndirectReference reference, bool root, int depth, List<string> strings, out string? first, out string? last)
    {
        first = null; last = null;
        Tick();
        if (depth > limits.MaxPdfDepth || !_seen.Add(reference) || Dictionary(reference) is not { } node) return false;
        var hasNames = node.TryGet(NameToken.Create("Names"), out var names);
        var hasKids = node.TryGet(NameToken.Create("Kids"), out var kids);
        if (hasNames == hasKids || node.Data.Count != (root ? 1 : 2)) return false;
        string? lower = null; string? upper = null;
        if (!root)
        {
            if (!node.TryGet(NameToken.Create("Limits"), out var bounds) || bounds is not ArrayToken { Length: 2 } limitsArray ||
                Key(limitsArray.Data[0]) is not { } minimum || Key(limitsArray.Data[1]) is not { } maximum ||
                string.CompareOrdinal(minimum, maximum) > 0) return false;
            lower = minimum; upper = maximum;
        }
        if (hasNames)
        {
            if (names is not ArrayToken pairs || pairs.Length % 2 != 0 || !root && pairs.Length == 0) return false;
            for (var index = 0; index < pairs.Length; index += 2)
            {
                Tick();
                if (++_keys > limits.MaxPdfLinks || Key(pairs.Data[index]) is not { } key ||
                    last is not null && string.CompareOrdinal(last, key) >= 0 ||
                    pairs.Data[index + 1] is not (ArrayToken or DictionaryToken or IndirectReferenceToken)) return false;
                first ??= key; last = key;
                strings.Add(key);
                RetainPage(key, pairs.Data[index + 1], _stringPages, reference, "Names", index + 1);
            }
        }
        else
        {
            if (kids is not ArrayToken { Length: > 0 } children) return false;
            foreach (var child in children.Data)
            {
                Tick();
                if (child is not IndirectReferenceToken childReference ||
                    !Walk(childReference.Data, false, depth + 1, strings, out var childFirst, out var childLast) ||
                    childFirst is null || childLast is null || last is not null && string.CompareOrdinal(last, childFirst) >= 0) return false;
                first ??= childFirst; last = childLast;
            }
        }
        return root || first == lower && last == upper;
    }

    private string? Key(IToken value)
    {
        Tick();
        ReadOnlyMemory<byte> bytes;
        if (value is HexToken hex) bytes = hex.Memory;
        else if (value is StringToken text)
        {
            if (text.Memory.Length > _bytes) return null;
            foreach (var character in text.Memory.Span)
            {
                Tick();
                // Preserve the pre-upgrade PdfDocEncoding qualification boundary.
                if (character is >= 24 and <= 31 or > 127) return null;
            }
            bytes = text.Memory;
        }
        else return null;
        if (bytes.Length == 0 || bytes.Length > _bytes) return null;
        _bytes -= bytes.Length;
        foreach (var unused in bytes.Span) Tick();
        return Convert.ToHexString(bytes.Span);
    }

    private void RetainPage(string key, IToken value, List<PageCandidate> pages,
        IndirectReference owner, string entryKey, int? arrayIndex)
    {
        // PDF Reference 1.7 pp. 582/584: a named explicit destination uses a
        // page-object reference within the document that owns the name index.
        if (containsQualifiedPage is not null && (value is IndirectReferenceToken ||
            value is DictionaryToken && qualifyInlineDictionary is not null ||
            QualifiedViewPage(value) is not null || HasIndirectViewParameter(value) || HasIndirectViewMode(value)))
            pages.Add(new(key, value, owner, entryKey, arrayIndex));
    }

    private List<string> MissingPages(List<PageCandidate> pages)
    {
        var missing = new List<string>();
        if (containsQualifiedPage is null) return missing;
        var complete = Attempt(() =>
        {
            foreach (var page in pages)
            {
                Tick();
                IToken? value = page.Value;
                // PDF Reference p. 584 also permits a destination dictionary.
                // Resolve one original-qualified dictionary or array. A dictionary
                // may reference one separately qualified D array, never another chain.
                if (value is IndirectReferenceToken reference)
                {
                    value = Destination(reference.Data);
                }
                else if (value is DictionaryToken inline && SupportedDestinationDictionary(inline, allowIndirectNull: true) && qualifyInlineDictionary is not null)
                {
                    Tick();
                    var qualified = qualifyInlineDictionary(page.Owner, page.EntryKey, page.ArrayIndex, inline);
                    token.ThrowIfCancellationRequested();
                    if (!qualified || !OptionalNullsQualified(inline, page.Owner) || !inline.TryGet(NameToken.Create("D"), out value)) continue;
                    if (value is IndirectReferenceToken arrayReference)
                    {
                        if (arrayReference.Data == page.Owner || qualifyArray is null) continue;
                        Tick();
                        var arraySource = readObject(arrayReference.Data);
                        token.ThrowIfCancellationRequested();
                        if (arraySource?.Number != arrayReference.Data || arraySource.Data is not ArrayToken indirectArray) continue;
                        Tick();
                        var arrayQualified = qualifyArray(arrayReference.Data, indirectArray);
                        token.ThrowIfCancellationRequested();
                        if (!arrayQualified) continue;
                        value = indirectArray;
                    }
                }
                if (HasIndirectViewMode(value)) value = ResolveViewMode((ArrayToken)value!);
                if (HasIndirectViewParameter(value)) value = ResolveViewParameters((ArrayToken)value!);
                if (QualifiedViewPage(value) is not { } target) continue;
                var present = containsQualifiedPage(target);
                token.ThrowIfCancellationRequested();
                if (present == false) missing.Add(page.Key);
            }
            return true;
        });
        // A failed supplementary value scan must not revoke the key inventory.
        return complete ? missing : [];
    }

    private bool HasIndirectViewMode(IToken? value) => qualifyViewMode is not null &&
        value is ArrayToken { Length: 2 or 3 or 5 or 6 } array &&
        array.Data[0] is IndirectReferenceToken && array.Data[1] is IndirectReferenceToken;

    private ArrayToken? ResolveViewMode(ArrayToken array)
    {
        var reference = (IndirectReferenceToken)array.Data[1];
        Tick();
        var source = readObject(reference.Data);
        token.ThrowIfCancellationRequested();
        if (source?.Number != reference.Data || source.Data is not NameToken mode ||
            ViewLength(mode.Data) != array.Length) return null;
        Tick();
        var qualified = qualifyViewMode!(reference.Data, mode);
        token.ThrowIfCancellationRequested();
        if (!qualified) return null;
        var values = array.Data.ToArray();
        values[1] = mode;
        return new ArrayToken(values);
    }

    private static int ViewLength(string mode) => mode switch
    {
        "Fit" or "FitB" => 2,
        "FitH" or "FitV" or "FitBH" or "FitBV" => 3,
        "XYZ" => 5,
        "FitR" => 6,
        _ => 0
    };

    private bool HasIndirectViewParameter(IToken? value)
    {
        if (qualifyViewParameter is null || value is not ArrayToken array || array.Length < 2 ||
            array.Data[0] is not IndirectReferenceToken || array.Data[1] is not NameToken mode) return false;
        var expected = ViewLength(mode.Data);
        if (array.Length != expected) return false;
        for (var i = 2; i < expected; i++) if (array.Data[i] is IndirectReferenceToken) return true;
        return false;
    }

    private ArrayToken? ResolveViewParameters(ArrayToken array)
    {
        // Only parameter slots are dereferenced, once each; page and mode retain
        // their original meaning. Do not mutate the parser's array or use chains.
        var values = array.Data.ToArray();
        for (var i = 2; i < values.Length; i++)
        {
            if (values[i] is not IndirectReferenceToken reference) continue;
            Tick();
            var source = readObject(reference.Data);
            token.ThrowIfCancellationRequested();
            if (source?.Number != reference.Data || source.Data is not (NumericToken or NullToken) ||
                source.Data is NumericToken number && !double.IsFinite(number.Double)) return null;
            Tick();
            var qualified = qualifyViewParameter!(reference.Data, source.Data);
            token.ThrowIfCancellationRequested();
            if (!qualified) return null;
            values[i] = source.Data;
        }
        return new ArrayToken(values);
    }

    private static IndirectReference? QualifiedViewPage(IToken? value)
    {
        // PDF Reference 1.7 Table 8.2: exact direct parameter grammar only.
        // This qualifies a page reference, not feature conformance or rendering.
        if (value is not ArrayToken array || array.Length < 2 ||
            array.Data[0] is not IndirectReferenceToken page || array.Data[1] is not NameToken mode) return null;
        var valid = mode.Data switch
        {
            "Fit" or "FitB" => array.Length == 2,
            "FitH" or "FitV" or "FitBH" or "FitBV" => array.Length == 3 && Coordinate(array.Data[2]),
            "FitR" => array.Length == 6 &&
                array.Data[2] is NumericToken left && double.IsFinite(left.Double) &&
                array.Data[3] is NumericToken bottom && double.IsFinite(bottom.Double) &&
                array.Data[4] is NumericToken right && double.IsFinite(right.Double) &&
                array.Data[5] is NumericToken top && double.IsFinite(top.Double) &&
                right.Double > left.Double && top.Double > bottom.Double,
            "XYZ" => array.Length == 5 && Coordinate(array.Data[2]) && Coordinate(array.Data[3]) &&
                (array.Data[4] is NullToken || array.Data[4] is NumericToken zoom && double.IsFinite(zoom.Double) && zoom.Double >= 0),
            _ => false
        };
        return valid ? page.Data : null;
    }

    private static bool Coordinate(IToken value) => value is NullToken || value is NumericToken number && double.IsFinite(number.Double);

    internal static bool SupportedDestinationDictionary(DictionaryToken dictionary, bool allowIndirectNull = false)
    {
        if (!dictionary.TryGet(NameToken.Create("D"), out var destination) ||
            destination is not (ArrayToken or IndirectReferenceToken)) return false;
        if (dictionary.Data.Count == 1) return true;
        // PDF Reference pp. 63, 584, 648 and 654: original direct null optional
        // entries mean omission. All raw keys still require unique qualification.
        var hasAction = dictionary.TryGet(NameToken.Create("S"), out var action);
        var isGoTo = action is NameToken { Data: "GoTo" };
        if (hasAction && !isGoTo && action is not NullToken && !(allowIndirectNull && action is IndirectReferenceToken)) return false;
        var hasType = dictionary.TryGet(NameToken.Create("Type"), out var type);
        if (hasType && type is not NullToken && !(isGoTo && type is NameToken { Data: "Action" }) &&
            !(allowIndirectNull && type is IndirectReferenceToken)) return false;
        var hasNext = dictionary.TryGet(NameToken.Create("Next"), out var next);
        if (hasNext && next is not NullToken && !(allowIndirectNull && next is IndirectReferenceToken)) return false;
        return dictionary.Data.Count == 1 + (hasAction ? 1 : 0) + (hasType ? 1 : 0) + (hasNext ? 1 : 0);
    }

    private bool OptionalNullsQualified(DictionaryToken dictionary, IndirectReference owner)
        => (!dictionary.TryGet(NameToken.Create("S"), out var action) || OriginalNullIfIndirect(action, owner)) &&
           (!dictionary.TryGet(NameToken.Create("Type"), out var type) || OriginalNullIfIndirect(type, owner)) &&
           (!dictionary.TryGet(NameToken.Create("Next"), out var next) || OriginalNullIfIndirect(next, owner));

    private bool OriginalNullIfIndirect(IToken value, IndirectReference owner)
    {
        if (value is not IndirectReferenceToken reference) return true;
        if (reference.Data == owner || qualifyNullObject is null) return false;
        Tick();
        var source = readObject(reference.Data);
        token.ThrowIfCancellationRequested();
        // Missing objects or an additional reference are not positive null evidence.
        if (source?.Number != reference.Data || source.Data is not NullToken) return false;
        Tick();
        var qualified = qualifyNullObject(reference.Data);
        token.ThrowIfCancellationRequested();
        return qualified;
    }

    private IToken? Destination(IndirectReference reference)
    {
        Tick();
        var source = readObject(reference);
        token.ThrowIfCancellationRequested();
        if (source?.Number != reference) return null;
        if (source.Data is DictionaryToken dictionary && SupportedDestinationDictionary(dictionary, allowIndirectNull: true))
        {
            Tick();
            var qualified = qualifyDictionary(reference, dictionary);
            token.ThrowIfCancellationRequested();
            if (!qualified || !OptionalNullsQualified(dictionary, reference) || !dictionary.TryGet(NameToken.Create("D"), out var value)) return null;
            if (value is not IndirectReferenceToken arrayReference) return value;
            if (arrayReference.Data == reference || qualifyArray is null) return null;
            Tick();
            var arraySource = readObject(arrayReference.Data);
            token.ThrowIfCancellationRequested();
            if (arraySource?.Number != arrayReference.Data || arraySource.Data is not ArrayToken indirectArray) return null;
            Tick();
            var arrayQualified = qualifyArray(arrayReference.Data, indirectArray);
            token.ThrowIfCancellationRequested();
            return arrayQualified ? indirectArray : null;
        }
        if (source.Data is ArrayToken array && qualifyArray is not null)
        {
            Tick();
            var qualified = qualifyArray(reference, array);
            token.ThrowIfCancellationRequested();
            return qualified ? array : null;
        }
        return null;
    }

    private DictionaryToken? Dictionary(IndirectReference reference)
    {
        Tick();
        var source = readObject(reference);
        token.ThrowIfCancellationRequested();
        if (source?.Number != reference || source.Data is not DictionaryToken dictionary) return null;
        Tick();
        var qualified = qualifyDictionary(reference, dictionary);
        token.ThrowIfCancellationRequested();
        return qualified ? dictionary : null;
    }

    private void Tick()
    {
        token.ThrowIfCancellationRequested();
        if (_work-- <= 0) throw new PdfInspectionLimitException("Named destination index work exhausted.");
    }
}
