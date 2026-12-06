using RATools.Application.PackageValidation;
using System.Globalization;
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

    internal bool CheckNullObject(IndirectReference reference, ObjectToken? source)
        => source?.Data is NullToken && Check(reference, source, false, nullObject: true);

    internal bool CheckNumberObject(IndirectReference reference, ObjectToken? source, NumericToken expected)
        => double.IsFinite(expected.Double) && source?.Data is NumericToken number && number.Equals(expected) &&
            Check(reference, source, false, expectedNumber: expected);

    internal bool CheckNameObject(IndirectReference reference, ObjectToken? source, NameToken expected)
        => source?.Data is NameToken name && name.Equals(expected) && Check(reference, source, false, expectedName: expected);

    internal bool CheckInlineDictionary(IndirectReference reference, ObjectToken? source, string entryKey,
        int? arrayIndex, DictionaryToken expected)
        => Check(reference, source, false, inline: (entryKey, arrayIndex, expected));

    private bool Check(IndirectReference reference, ObjectToken? source, bool requireNullActivation, bool streamObject = false,
        ArrayToken? expectedArray = null, (string Key, int? Index, DictionaryToken Expected)? inline = null, bool nullObject = false,
        NumericToken? expectedNumber = null, NameToken? expectedName = null)
    {
        var dictionary = streamObject ? (source?.Data as StreamToken)?.StreamDictionary : source?.Data as DictionaryToken;
        if (source is null || source.Number != reference || dictionary is null && expectedArray is null && !nullObject && expectedNumber is null && expectedName is null ||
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
            if (nullObject) return InspectNullObject(bytes, reference);
            if (expectedNumber is not null) return InspectNumberObject(bytes, reference, expectedNumber);
            if (expectedName is not null) return InspectNameObject(bytes, reference, expectedName);
            if (expectedArray is not null) return InspectArray(bytes, reference, expectedArray);
            if (!Inspect(bytes, reference, dictionary!, requireNullActivation, streamObject)) return false;
            return inline is null || InspectInlineDictionary(bytes, dictionary!, inline.Value.Key, inline.Value.Index, inline.Value.Expected);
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

    private bool InspectNameObject(byte[] bytes, IndirectReference reference, NameToken expected)
    {
        var scanner = Scanner(bytes);
        if (!Integer(Next(scanner), reference.ObjectNumber) || scanner.CurrentTokenStart != 0 ||
            !Integer(Next(scanner), reference.Generation) || Next(scanner) is not OperatorToken { Data: "obj" } ||
            Next(scanner) is not NameToken name || !name.Equals(expected)) return false;
        var start = (int)scanner.CurrentTokenStart;
        if (start < 0 || start >= bytes.Length || bytes[start] != '/') return false;
        var at = start + 1; var matched = 0;
        while (at < bytes.Length && bytes[at] is not (0 or 9 or 10 or 12 or 13 or 32 or
            (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'/' or (byte)'%'))
        {
            tick(); token.ThrowIfCancellationRequested();
            var value = (int)bytes[at++];
            if (value == '#')
            {
                if (at + 1 >= bytes.Length || HexDigit(bytes[at]) is not { } high || HexDigit(bytes[at + 1]) is not { } low) return false;
                value = high * 16 + low; at += 2;
            }
            // View modes are ASCII names; do not normalize or repair raw bytes.
            if (value is < 33 or > 126 || matched >= expected.Data.Length || expected.Data[matched++] != value) return false;
        }
        if (matched == 0 || matched != expected.Data.Length || at >= bytes.Length ||
            Next(scanner) is not OperatorToken { Data: "endobj" }) return false;
        var delimiter = scanner.CurrentTokenStart + 6;
        return delimiter < bytes.Length && bytes.AsSpan((int)scanner.CurrentTokenStart, 6).SequenceEqual("endobj"u8) &&
            bytes[(int)delimiter] is 0 or 9 or 10 or 12 or 13 or 32 or (byte)'%';
    }

    private static int? HexDigit(byte value) => value switch
    {
        >= (byte)'0' and <= (byte)'9' => value - '0',
        >= (byte)'A' and <= (byte)'F' => value - 'A' + 10,
        >= (byte)'a' and <= (byte)'f' => value - 'a' + 10,
        _ => null
    };

    private bool InspectNumberObject(byte[] bytes, IndirectReference reference, NumericToken expected)
    {
        var scanner = Scanner(bytes);
        if (!Integer(Next(scanner), reference.ObjectNumber) || scanner.CurrentTokenStart != 0 ||
            !Integer(Next(scanner), reference.Generation) || Next(scanner) is not OperatorToken { Data: "obj" } ||
            Next(scanner) is not NumericToken number || !number.Equals(expected)) return false;
        var start = (int)scanner.CurrentTokenStart;
        if (start < 0 || start >= bytes.Length) return false;
        var end = start;
        if (bytes[end] is (byte)'+' or (byte)'-') end++;
        var digits = 0; var dots = 0;
        while (end < bytes.Length && (bytes[end] is >= (byte)'0' and <= (byte)'9' or (byte)'.'))
        {
            tick(); token.ThrowIfCancellationRequested();
            if (bytes[end++] == '.') dots++; else digits++;
        }
        if (digits == 0 || dots > 1 || end >= bytes.Length ||
            bytes[end] is not (0 or 9 or 10 or 12 or 13 or 32 or (byte)'%') ||
            !double.TryParse(System.Text.Encoding.ASCII.GetString(bytes, start, end - start),
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed) ||
            !double.IsFinite(parsed) || parsed != expected.Double || Next(scanner) is not OperatorToken { Data: "endobj" }) return false;
        var delimiter = scanner.CurrentTokenStart + 6;
        return delimiter < bytes.Length && bytes.AsSpan((int)scanner.CurrentTokenStart, 6).SequenceEqual("endobj"u8) &&
            bytes[(int)delimiter] is 0 or 9 or 10 or 12 or 13 or 32 or (byte)'%';
    }

    private bool InspectNullObject(byte[] bytes, IndirectReference reference)
    {
        var scanner = Scanner(bytes);
        if (!Integer(Next(scanner), reference.ObjectNumber) || scanner.CurrentTokenStart != 0 ||
            !Integer(Next(scanner), reference.Generation) || Next(scanner) is not OperatorToken { Data: "obj" } ||
            Next(scanner) is not NullToken) return false;
        var start = scanner.CurrentTokenStart;
        // Scalar token positions include the separator already consumed by the
        // scanner; bind the original keyword and its own delimiter explicitly.
        var nullEnd = start + 4;
        if (start < 0 || nullEnd >= bytes.Length || !bytes.AsSpan((int)start, 4).SequenceEqual("null"u8) ||
            bytes[(int)nullEnd] is not (0 or 9 or 10 or 12 or 13 or 32 or (byte)'%') ||
            Next(scanner) is not OperatorToken { Data: "endobj" }) return false;
        var delimiter = scanner.CurrentTokenStart + 6;
        return delimiter < bytes.Length && bytes.AsSpan((int)scanner.CurrentTokenStart, 6).SequenceEqual("endobj"u8) &&
            bytes[(int)delimiter] is 0 or 9 or 10 or 12 or 13 or 32 or (byte)'%';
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

    private bool InspectInlineDictionary(byte[] bytes, DictionaryToken owner, string entryKey, int? arrayIndex, DictionaryToken expected)
    {
        var scanner = Scanner(bytes);
        // The complete enclosing object was already qualified above.
        Next(scanner); Next(scanner); Next(scanner);
        if (Next(scanner) is not DictionaryToken) return false;
        var ownerStart = (int)scanner.CurrentTokenStart;
        var ownerEnd = (int)scanner.CurrentPosition;
        var entriesBytes = bytes.AsMemory(ownerStart + 2, ownerEnd - ownerStart - 4);
        var entries = Scanner(entriesBytes);
        while (Next(entries) is { } keyToken)
        {
            if (keyToken is not NameToken key || !owner.TryGet(key, out var parsed) ||
                !ReadOriginalValue(entries, parsed, out var start, out var end)) return false;
            if (key.Data != entryKey) continue;
            var selected = entriesBytes.Slice(start, end - start);
            if (arrayIndex is { } index)
            {
                if (index < 0 || parsed is not ArrayToken array || index >= array.Length ||
                    selected.Length < 2 || selected.Span[0] != '[' || selected.Span[^1] != ']') return false;
                var contents = selected.Slice(1, selected.Length - 2);
                var items = Scanner(contents);
                for (var position = 0; position <= index; position++)
                {
                    if (!ReadOriginalValue(items, array.Data[position], out start, out end)) return false;
                }
                parsed = array.Data[index];
                selected = contents.Slice(start, end - start);
            }
            if (parsed is not DictionaryToken dictionary || !dictionary.Equals(expected) ||
                !PdfPigNamedDestinationIndexReader.SupportedDestinationDictionary(expected, allowIndirectNull: true) ||
                !expected.TryGet(NameToken.Create("D"), out var destination) || destination is not (ArrayToken or IndirectReferenceToken) ||
                selected.Length < 4 || !selected.Span[..2].SequenceEqual("<<"u8) || !selected.Span[^2..].SequenceEqual(">>"u8)) return false;
            var fields = Scanner(selected.Slice(2, selected.Length - 4));
            // Parsed equality cannot distinguish repeated or escaped duplicate keys.
            // Qualify every original field, including the optional action identity.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (Next(fields) is { } fieldToken)
            {
                if (fieldToken is not NameToken field || !seen.Add(field.Data) ||
                    !expected.TryGet(field, out var fieldValue) || !ReadOriginalValue(fields, fieldValue, out _, out _)) return false;
            }
            return seen.Count == expected.Data.Count;
        }
        return false;
    }

    private bool ReadOriginalValue(CoreTokenScanner scanner, IToken expected, out int start, out int end)
    {
        var value = Next(scanner);
        start = (int)scanner.CurrentTokenStart;
        var matches = expected is IndirectReferenceToken reference
            ? Integer(value, reference.Data.ObjectNumber) && Integer(Next(scanner), reference.Data.Generation) &&
                Next(scanner) is OperatorToken { Data: "R" }
            : value is not null && value.Equals(expected);
        end = (int)scanner.CurrentPosition;
        return matches && start >= 0 && end > start;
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
