using System.Text;
using RATools.Application.PackageValidation;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace RATools.Infrastructure.PackageValidation;

internal sealed class PdfPigNamedDestinationIndexReader(Func<IndirectReference, ObjectToken?> readObject,
    Func<IndirectReference, DictionaryToken, bool> qualifyDictionary, PackageReadLimits limits, CancellationToken token)
{
    private int _work = limits.MaxPdfObjects;
    private int _keys;
    private long _bytes = Math.Min(limits.MaxFileBytes, 1024 * 1024);
    private readonly HashSet<IndirectReference> _seen = [];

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
        return new(namesComplete, namesComplete ? names : [], stringsComplete, stringsComplete ? strings : []);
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
        else if (value is StringToken text && text.EncodedWith is StringToken.Encoding.PdfDocEncoding or StringToken.Encoding.Iso88591)
        {
            if (text.Data.Length > _bytes) return null;
            foreach (var character in text.Data)
            {
                Tick();
                if (character > 127) return null;
            }
            bytes = Encoding.ASCII.GetBytes(text.Data);
        }
        else return null;
        if (bytes.Length == 0 || bytes.Length > _bytes) return null;
        _bytes -= bytes.Length;
        foreach (var unused in bytes.Span) Tick();
        return Convert.ToHexString(bytes.Span);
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
