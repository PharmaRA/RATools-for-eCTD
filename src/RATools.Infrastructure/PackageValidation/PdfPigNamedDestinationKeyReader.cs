using System.Text;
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
        else if (value is StringToken text && text.EncodedWith is StringToken.Encoding.PdfDocEncoding or StringToken.Encoding.Iso88591)
        {
            if (text.Data.Length == 0 || text.Data.Length > maxBytes) return null;
            foreach (var character in text.Data)
            {
                tick();
                if (character > 127) return null;
            }
            bytes = Encoding.ASCII.GetBytes(text.Data);
        }
        else return null;
        if (bytes.Length == 0 || bytes.Length > maxBytes) return null;
        foreach (var unused in bytes.Span) tick();
        return new(Convert.ToHexString(bytes.Span), true);
    }
}
