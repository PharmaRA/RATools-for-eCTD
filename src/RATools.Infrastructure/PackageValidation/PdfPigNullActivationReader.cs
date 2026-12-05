using RATools.Application.PackageValidation;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;

namespace RATools.Infrastructure.PackageValidation;

// PDF Reference 1.7 sections 3.2.6/3.2.8. A dictionary value of null
// denotes absence, but a repeated key has undefined value. DictionaryToken
// alone cannot distinguish the two cases.
internal sealed class PdfPigNullActivationReader(Stream stream, PackageReadLimits limits, Action tick, CancellationToken token)
{
    private long _remainingBytes = Math.Min(limits.MaxFileBytes, 1024 * 1024);

    internal bool Check(IndirectReference reference, ObjectToken? source)
        => Check(reference, source, true);

    internal bool CheckDictionary(IndirectReference reference, ObjectToken? source, DictionaryToken expected)
        => source?.Data is DictionaryToken dictionary && dictionary.Equals(expected) && Check(reference, source, false);

    internal bool CheckStreamDictionary(IndirectReference reference, ObjectToken? source, StreamToken expected)
        => source?.Data is StreamToken actual && actual.StreamDictionary.Equals(expected.StreamDictionary) &&
            actual.Data.Span.SequenceEqual(expected.Data.Span) && Check(reference, source, false, true);

    internal bool CheckArray(IndirectReference reference, ObjectToken? source, ArrayToken expected)
        => source?.Data is ArrayToken array && array.Equals(expected) && Check(reference, source, false, expectedArray: expected);

    private bool Check(IndirectReference reference, ObjectToken? source, bool requireNullActivation, bool streamObject = false,
        ArrayToken? expectedArray = null)
    {
        var dictionary = streamObject ? (source?.Data as StreamToken)?.StreamDictionary : source?.Data as DictionaryToken;
        if (source is null || source.Number != reference || dictionary is null && expectedArray is null ||
            source.Position.Type != XrefEntryType.File || !stream.CanSeek) return false;
        var offset = source.Position.Value1;
        if (offset < 0 || offset >= stream.Length) return false;
        var size = (int)Math.Min(Math.Min(4096L, stream.Length - offset), _remainingBytes);
        if (size == 0) return false;
        _remainingBytes -= size;
        var saved = stream.Position;
        var terminalFailure = false;
        try
        {
            stream.Position = offset;
            var bytes = new byte[size];
            if (stream.ReadAtLeast(bytes, size, throwOnEndOfStream: false) != size) return false;
            token.ThrowIfCancellationRequested();
            return expectedArray is not null ? InspectArray(bytes, reference, expectedArray) :
                Inspect(bytes, reference, dictionary!, requireNullActivation, streamObject);
        }
        catch (Exception ex) when (ex is OperationCanceledException or PackageInputChangedException)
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

    private bool InspectArray(byte[] bytes, IndirectReference reference, ArrayToken expected)
    {
        var scanner = Scanner(bytes);
        if (!Integer(Next(scanner), reference.ObjectNumber) || scanner.CurrentTokenStart != 0 ||
            !Integer(Next(scanner), reference.Generation) || Next(scanner) is not OperatorToken { Data: "obj" } ||
            Next(scanner) is not ArrayToken array || !array.Equals(expected)) return false;
        var start = scanner.CurrentTokenStart;
        var end = scanner.CurrentPosition;
        if (start < 0 || end <= start || end > bytes.Length || bytes[(int)start] != '[' || bytes[(int)end - 1] != ']' ||
            Next(scanner) is not OperatorToken { Data: "endobj" }) return false;
        var delimiter = scanner.CurrentTokenStart + 6;
        return delimiter < bytes.Length && bytes.AsSpan((int)scanner.CurrentTokenStart, 6).SequenceEqual("endobj"u8) &&
            bytes[(int)delimiter] is 0 or 9 or 10 or 12 or 13 or 32 or (byte)'%';
    }

    private bool Inspect(byte[] bytes, IndirectReference reference, DictionaryToken dictionary, bool requireNullActivation, bool streamObject)
    {
        var scanner = Scanner(bytes);
        if (!Integer(Next(scanner), reference.ObjectNumber) || scanner.CurrentTokenStart != 0 ||
            !Integer(Next(scanner), reference.Generation) || Next(scanner) is not OperatorToken { Data: "obj" } ||
            Next(scanner) is not DictionaryToken) return false;
        var start = (int)scanner.CurrentTokenStart;
        var end = (int)scanner.CurrentPosition;
        if (end - start < 4 || !bytes.AsSpan(start, 2).SequenceEqual("<<"u8) ||
            !bytes.AsSpan(end - 2, 2).SequenceEqual(">>"u8) || Next(scanner) is not OperatorToken ending ||
            ending.Data != (streamObject ? "stream" : "endobj")) return false;
        var delimiter = scanner.CurrentTokenStart + 6;
        if (delimiter >= bytes.Length || bytes[(int)delimiter] is not (0 or 9 or 10 or 12 or 13 or 32 or (byte)'%')) return false;
        if (streamObject && bytes[(int)delimiter] is not (10 or 13)) return false;

        var entries = Scanner(bytes.AsMemory(start + 2, end - start - 4));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var sawNull = false;
        while (Next(entries) is { } keyToken)
        {
            if (keyToken is not NameToken key || !seen.Add(key.Data) || !dictionary.TryGet(key, out var expected)) return false;
            var value = Next(entries);
            if (requireNullActivation && key.Data is ("A" or "Dest" or "AA"))
            {
                if (value is not NullToken || expected is not NullToken) return false;
                sawNull = true;
            }
            else if (expected is IndirectReferenceToken indirect)
            {
                if (!Integer(value, indirect.Data.ObjectNumber) || !Integer(Next(entries), indirect.Data.Generation) ||
                    Next(entries) is not OperatorToken { Data: "R" }) return false;
            }
            else if (value is null or OperatorToken || !value.Equals(expected)) return false;
        }
        return (!requireNullActivation || sawNull) && seen.Count == dictionary.Data.Count;
    }

    private CoreTokenScanner Scanner(ReadOnlyMemory<byte> bytes) => new(new MemoryInputBytes(bytes),
        new StackDepthGuard(limits.MaxPdfDepth), useLenientParsing: false);

    private IToken? Next(CoreTokenScanner scanner)
    {
        do
        {
            tick();
            if (!scanner.MoveNext()) return null;
        } while (scanner.CurrentToken is CommentToken);
        return scanner.CurrentToken;
    }

    private static bool Integer(IToken? token, long expected) => token is NumericToken { HasDecimalPlaces: false } n && n.Long == expected;
}
