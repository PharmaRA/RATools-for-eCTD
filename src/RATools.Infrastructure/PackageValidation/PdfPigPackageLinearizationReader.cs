using RATools.Application.PackageValidation;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;

namespace RATools.Infrastructure.PackageValidation;

internal static class PdfPigPackageLinearizationReader
{
    // Adobe PDF Reference 1.7 F.2.2: the first body object must be the
    // linearization dictionary, entirely within the first 1024 bytes.
    // This is a necessary-condition check, never a linearization validator.
    internal static PdfLinearizationStatus Read(Stream stream, PackageReadLimits limits, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (!stream.CanSeek) return PdfLinearizationStatus.Unknown;
            var saved = stream.Position;
            var terminalReadFailure = false;
            try
            {
                stream.Position = 0;
                var fileLength = stream.Length;
                var bytes = new byte[(int)Math.Min(1024, fileLength)];
                var used = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
                token.ThrowIfCancellationRequested();
                if (used < 9 || !bytes.AsSpan(0, 5).SequenceEqual("%PDF-"u8) || bytes[5] is < (byte)'0' or > (byte)'9' || bytes[6] != '.' ||
                    bytes[7] is < (byte)'0' or > (byte)'9' || bytes[8] is not ((byte)'\r' or (byte)'\n')) return PdfLinearizationStatus.Unknown;
                var input = new MemoryInputBytes(bytes.AsMemory(0, used));
                var scanner = new CoreTokenScanner(input, false, new StackDepthGuard(limits.MaxPdfDepth), useLenientParsing: false);
                var work = Math.Min(limits.MaxPdfObjects, 64);
                if (Next() is not NumericToken number || number.HasDecimalPlaces || number.Long <= 0 ||
                    Next() is not NumericToken generation || generation.HasDecimalPlaces || generation.Long is < 0 or > 65535 ||
                    Next() is not OperatorToken { Data: "obj" }) return PdfLinearizationStatus.Unknown;
                var first = Next();
                var firstStart = scanner.CurrentTokenStart;
                var firstEnd = scanner.CurrentPosition;
                if (first is not (DictionaryToken or NumericToken or StringToken or HexToken or ArrayToken or BooleanToken or NameToken or NullToken) ||
                    Next() is not OperatorToken { Data: "endobj" }) return PdfLinearizationStatus.Unknown;
                // A token cut at the window boundary must not look complete merely
                // because the scanner reached EOF. Require its real delimiter.
                var end = scanner.CurrentTokenStart + 6;
                if (end >= used || !bytes.AsSpan((int)scanner.CurrentTokenStart, 6).SequenceEqual("endobj"u8) ||
                    bytes[(int)end] is not (0 or 9 or 10 or 12 or 13 or 32 or (byte)'%')) return PdfLinearizationStatus.Unknown;
                token.ThrowIfCancellationRequested();
                if (first is not DictionaryToken dictionary) return PdfLinearizationStatus.NonDictionaryFirstObject;
                if (!dictionary.TryGet(NameToken.Create("Linearized"), out var declaration))
                    return PdfLinearizationStatus.MissingFirstObjectDeclaration;
                // Table F.1 requires a direct number and six other mandatory keys.
                // Only the original 1/1.0 format spelling qualifies the new absence
                // check. Other versions and actual parameter values remain unverified.
                var numeric = declaration is NumericToken;
                if (declaration is not (NumericToken or StringToken or HexToken or ArrayToken or BooleanToken or NameToken or NullToken or DictionaryToken))
                    return PdfLinearizationStatus.DeclaredUnverified;
                var unqualified = numeric ? PdfLinearizationStatus.DeclaredUnverified : PdfLinearizationStatus.Unknown;
                // DictionaryToken collapses duplicate keys. Re-read direct entries
                // before trusting the new failure; never choose a conflicting last value.
                if (firstStart < 0 || firstEnd - firstStart < 4 || firstEnd > used ||
                    !bytes.AsSpan((int)firstStart, 2).SequenceEqual("<<"u8) ||
                    !bytes.AsSpan((int)firstEnd - 2, 2).SequenceEqual(">>"u8)) return unqualified;
                var entries = new CoreTokenScanner(new MemoryInputBytes(bytes.AsMemory((int)firstStart + 2,
                    (int)(firstEnd - firstStart) - 4)), false, new StackDepthGuard(limits.MaxPdfDepth), useLenientParsing: false);
                var keys = new HashSet<string>(StringComparer.Ordinal);
                var expectingKey = true;
                string? currentKey = null;
                var knownVersion = false;
                var nullRequiredParameter = false;
                long? declaredLength = null;
                while (work-- > 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (!entries.MoveNext())
                    {
                        if (!expectingKey || !keys.Contains("Linearized")) return unqualified;
                        if (!numeric) return PdfLinearizationStatus.NonNumericDeclaration;
                        return knownVersion && (nullRequiredParameter || !keys.Contains("L") || !keys.Contains("H") || !keys.Contains("O") ||
                            !keys.Contains("E") || !keys.Contains("N") || !keys.Contains("T"))
                            ? PdfLinearizationStatus.MissingRequiredParameter : knownVersion && declaredLength > fileLength
                                ? PdfLinearizationStatus.DeclaredLengthExceedsFile : PdfLinearizationStatus.DeclaredUnverified;
                    }
                    if (entries.CurrentToken is CommentToken) continue;
                    if (expectingKey)
                    {
                        if (entries.CurrentToken is not NameToken key || !keys.Add(key.Data)) return unqualified;
                        currentKey = key.Data;
                    }
                    else if (entries.CurrentToken is not (DictionaryToken or NumericToken or StringToken or HexToken or ArrayToken or BooleanToken or NameToken or NullToken))
                        return unqualified;
                    else if (entries.CurrentToken is NullToken && currentKey is "L" or "H" or "O" or "E" or "N" or "T")
                        nullRequiredParameter = true;
                    else if (numeric && currentKey == "Linearized" && entries.CurrentToken is NumericToken)
                    {
                        var start = firstStart + 2 + entries.CurrentTokenStart;
                        if (start < firstStart + 2 || start >= firstEnd - 2) return unqualified;
                        var stop = start;
                        while (stop < firstEnd - 2 && bytes[(int)stop] is >= (byte)'0' and <= (byte)'9' or (byte)'+' or (byte)'-' or (byte)'.') stop++;
                        var spelling = bytes.AsSpan((int)start, (int)(stop - start));
                        knownVersion = spelling.SequenceEqual("1"u8) || spelling.SequenceEqual("1.0"u8);
                    }
                    else if (numeric && currentKey == "L" && entries.CurrentToken is NumericToken { HasDecimalPlaces: false })
                    {
                        var start = firstStart + 2 + entries.CurrentTokenStart;
                        if (start < firstStart + 2 || start >= firstEnd - 2) return unqualified;
                        var stop = start;
                        while (stop < firstEnd - 2 && bytes[(int)stop] is >= (byte)'0' and <= (byte)'9' or (byte)'+' or (byte)'-') stop++;
                        if (stop < firstEnd - 2 && bytes[(int)stop] is (0 or 9 or 10 or 12 or 13 or 32 or (byte)'/' or (byte)'%' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'(' or (byte)')') &&
                            long.TryParse(System.Text.Encoding.ASCII.GetString(bytes.AsSpan((int)start, (int)(stop - start))),
                            System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var length) && length >= 0)
                            declaredLength = length;
                    }
                    expectingKey = !expectingKey;
                }
                return unqualified;

                IToken? Next()
                {
                    while (work-- > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!scanner.MoveNext()) return null;
                        if (scanner.CurrentToken is not CommentToken) return scanner.CurrentToken;
                    }
                    return null;
                }
            }
            catch (Exception exception) when (exception is OperationCanceledException or PackageInputChangedException)
            {
                terminalReadFailure = true;
                throw;
            }
            finally
            {
                try { stream.Position = saved; }
                catch (Exception) when (terminalReadFailure)
                {
                    // Restoring a cursor must not replace an already established
                    // cancellation or captured-input integrity failure.
                }
            }
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or PackageInputChangedException))
        {
            // Failure of this bounded supplementary inspection is unknown evidence,
            // not a new content corruption classification for FDA 3102.
            token.ThrowIfCancellationRequested();
            return PdfLinearizationStatus.Unknown;
        }
    }
}
