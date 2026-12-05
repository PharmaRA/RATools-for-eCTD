using RATools.Application.PackageValidation;
using UglyToad.PdfPig.Tokens;

namespace RATools.Infrastructure.PackageValidation;

internal static class PdfPigNamedDestinationKeyReader
{
    internal static PdfNamedDestinationKey? Read(IToken? value, long maxBytes, Action tick)
    {
        maxBytes = Math.Min(maxBytes, 1024 * 1024);
        if (value is NameToken name)
        {
            if (name.Data.Length == 0 || name.Data.Length > maxBytes) return null;
            foreach (var character in name.Data)
            {
                tick();
                if (character is < '!' or > '~') return null;
            }
            return new(name.Data);
        }
        ReadOnlyMemory<byte> bytes;
        if (value is HexToken hex) bytes = hex.Memory;
        else if (value is StringToken text)
        {
            if (text.Memory.Length == 0 || text.Memory.Length > maxBytes) return null;
            foreach (var character in text.Memory.Span)
            {
                tick();
                // These bytes decode to non-ASCII diacritics in PdfDocEncoding.
                // Keep the pre-upgrade literal-name qualification boundary.
                if (character is >= 24 and <= 31 or > 127) return null;
            }
            bytes = text.Memory;
        }
        else return null;
        if (bytes.Length == 0 || bytes.Length > maxBytes) return null;
        foreach (var unused in bytes.Span) tick();
        return new(Convert.ToHexString(bytes.Span), true);
    }
}
