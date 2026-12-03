using RATools.Application.PackageValidation;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokenization.Scanner;
using UglyToad.PdfPig.Tokens;

namespace RATools.Infrastructure.PackageValidation;

// Narrow negative-text evidence, not OCR or proof of scanning provenance.
// Only complete unfiltered or qualified ASCIIHex page streams in a known grammar can qualify.
internal sealed class PdfPigPackageImageOnlyReader(PdfDocument document, Func<IToken?, IToken?> resolve,
    PackageReadLimits limits, CancellationToken token, Func<IndirectReferenceToken, StreamToken, bool>? qualifyContentStream = null)
{
    private int _work = limits.MaxPdfObjects;
    private long _bytes = Math.Min(limits.MaxFileBytes, 1024 * 1024);

    internal PdfImageOnlyStatus Read()
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var catalog = document.Structure.Catalog.CatalogDictionary;
            if (HasAny(catalog, "AcroForm", "StructTreeRoot", "OCProperties", "OpenAction", "AA", "Collection")) return PdfImageOnlyStatus.Unknown;
            var pages = 0;
            foreach (var page in document.GetPages())
            {
                Tick();
                if (++pages > limits.MaxPdfPages || page.Letters.Count != 0 || !string.IsNullOrWhiteSpace(page.Text) ||
                    HasAny(page.Dictionary, "Annots", "AA", "Metadata", "PieceInfo", "PresSteps") ||
                    Resolve(Get(page.Dictionary, "Resources")) is not DictionaryToken resources || HasAny(resources, "Properties", "ExtGState") ||
                    Resolve(Get(resources, "XObject")) is not DictionaryToken objects ||
                    ReadContent(Get(page.Dictionary, "Contents")) is not { } content) return PdfImageOnlyStatus.Unknown;
                var scanner = new CoreTokenScanner(new MemoryInputBytes(content), false,
                    new StackDepthGuard(limits.MaxPdfDepth), useLenientParsing: false);
                var operands = new List<IToken>(); var depth = 0; var images = 0;
                while (scanner.MoveNext())
                {
                    Tick();
                    var current = scanner.CurrentToken;
                    if (current is CommentToken) continue;
                    if (current is NumericToken or NameToken)
                    {
                        if (operands.Count >= 6) return PdfImageOnlyStatus.Unknown;
                        operands.Add(current); continue;
                    }
                    if (current is not OperatorToken operation) return PdfImageOnlyStatus.Unknown;
                    switch (operation.Data)
                    {
                        case "q":
                            if (operands.Count != 0 || ++depth > limits.MaxPdfDepth) return PdfImageOnlyStatus.Unknown;
                            break;
                        case "Q":
                            if (operands.Count != 0 || --depth < 0) return PdfImageOnlyStatus.Unknown;
                            break;
                        case "cm":
                            if (operands.Count != 6 || operands.Any(value => value is not NumericToken n || !double.IsFinite(n.Double))) return PdfImageOnlyStatus.Unknown;
                            var matrix = operands.Cast<NumericToken>().Select(value => value.Double).ToArray();
                            var determinant = matrix[0] * matrix[3] - matrix[1] * matrix[2];
                            if (!double.IsFinite(determinant) || determinant == 0) return PdfImageOnlyStatus.Unknown;
                            break;
                        case "Do":
                            if (operands.Count != 1 || operands[0] is not NameToken name ||
                                Resolve(Get(objects, name.Data)) is not StreamToken image || !Image(image, resources)) return PdfImageOnlyStatus.Unknown;
                            images++;
                            break;
                        default: return PdfImageOnlyStatus.Unknown;
                    }
                    operands.Clear();
                }
                if (operands.Count != 0 || depth != 0 || images == 0 || page.NumberOfImages != images) return PdfImageOnlyStatus.Unknown;
            }
            token.ThrowIfCancellationRequested();
            return pages > 0 && pages == document.NumberOfPages ? PdfImageOnlyStatus.QualifiedImageOnly : PdfImageOnlyStatus.Unknown;
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or PackageInputChangedException))
        {
            // Bounded supplementary failures are unknown, never text absence or 3102 corruption.
            token.ThrowIfCancellationRequested();
            return PdfImageOnlyStatus.Unknown;
        }
    }

    private ReadOnlyMemory<byte>? ReadContent(IToken? value)
    {
        var resolved = Resolve(value);
        if (resolved is StreamToken single)
        {
            return ReadPart(value, single);
        }
        if (resolved is not ArrayToken array || array.Length == 0) return null;
        var parts = new List<ReadOnlyMemory<byte>>();
        var total = 0;
        foreach (var member in array.Data)
        {
            Tick();
            if (Resolve(member) is not StreamToken stream || ReadPart(member, stream) is not { } content) return null;
            if (content.Length == 0) continue;
            // PDF Reference Table 3.27 concatenates Contents in order. Qualify
            // only explicit line boundaries, so a token or comment cannot be
            // joined differently from the parser's stream-boundary handling.
            if (parts.Count > 0 && parts[^1].Span[^1] is not (10 or 13)) return null;
            total += content.Length;
            parts.Add(content);
        }
        if (parts.Count == 0) return null;
        var joined = new byte[total]; var offset = 0;
        foreach (var part in parts)
        {
            Tick(); part.Span.CopyTo(joined.AsSpan(offset)); offset += part.Length;
        }
        return joined;
    }

    private ReadOnlyMemory<byte>? ReadPart(IToken? original, StreamToken stream)
    {
        if (stream.Data.Length > _bytes) return null;
        if (PlainStream(stream))
        {
            _bytes -= stream.Data.Length;
            return stream.Data;
        }
        var dictionary = stream.StreamDictionary;
        if (Get(dictionary, "Filter") is not NameToken { Data: "ASCIIHexDecode" } ||
            HasAny(dictionary, "DecodeParms", "F", "FFilter", "FDecodeParms") ||
            Resolve(Get(dictionary, "Length")) is not NumericToken { HasDecimalPlaces: false } length || length.Long != stream.Data.Length ||
            original is not IndirectReferenceToken reference || qualifyContentStream is null) return null;
        var qualified = qualifyContentStream(reference, stream);
        token.ThrowIfCancellationRequested();
        if (!qualified) return null;
        _bytes -= stream.Data.Length;
        var output = new byte[(int)Math.Min(_bytes, (stream.Data.Length + 1L) / 2)];
        var written = 0;
        var high = -1;
        var ended = false;
        foreach (var current in stream.Data.Span)
        {
            Tick();
            if (current is 0 or 9 or 10 or 12 or 13 or 32) continue;
            if (ended) return null;
            if (current == '>')
            {
                if (high >= 0)
                {
                    if (written >= output.Length) return null;
                    output[written++] = (byte)(high << 4);
                }
                ended = true;
                continue;
            }
            var nibble = current switch
            {
                >= (byte)'0' and <= (byte)'9' => current - '0',
                >= (byte)'a' and <= (byte)'f' => current - 'a' + 10,
                >= (byte)'A' and <= (byte)'F' => current - 'A' + 10,
                _ => -1
            };
            if (nibble < 0) return null;
            if (high < 0) high = nibble;
            else
            {
                if (written >= output.Length) return null;
                output[written++] = (byte)((high << 4) | nibble);
                high = -1;
            }
        }
        if (!ended) return null;
        _bytes -= written;
        return output.AsMemory(0, written);
    }

    private bool Image(StreamToken stream, DictionaryToken resources)
    {
        Tick(); var dictionary = stream.StreamDictionary;
        if (!PlainStream(stream) || HasAny(dictionary, "SMask", "Mask", "ImageMask", "Alternates", "OPI", "OC", "Metadata", "Decode") ||
            (Resolve(Get(dictionary, "Type")) as NameToken)?.Data != "XObject" ||
            (Resolve(Get(dictionary, "Subtype")) as NameToken)?.Data != "Image" ||
            Resolve(Get(dictionary, "Width")) is not NumericToken { HasDecimalPlaces: false } width || width.Long is < 1 or > 65535 ||
            Resolve(Get(dictionary, "Height")) is not NumericToken { HasDecimalPlaces: false } height || height.Long is < 1 or > 65535 ||
            Resolve(Get(dictionary, "BitsPerComponent")) is not NumericToken { HasDecimalPlaces: false } bits || bits.Long is not (1 or 2 or 4 or 8)) return false;
        var colorSpace = (Resolve(Get(dictionary, "ColorSpace")) as NameToken)?.Data;
        if (bits.Long != 8)
        {
            // PDF Reference 1.7 pp. 336-337/340: components are interleaved per
            // sample; each packed row, not each component or image, is byte-aligned.
            var packedComponents = colorSpace switch { "DeviceGray" => 1, "DeviceRGB" => 3, "DeviceCMYK" => 4, _ => 0 };
            return packedComponents > 0 && !HasAny(resources, "ColorSpace") &&
                ((width.Long * packedComponents * bits.Long + 7) / 8) * height.Long == stream.Data.Length;
        }
        // PDF Reference 1.7 pp. 243, 336-337: eight-bit CMYK samples have
        // four interleaved bytes. Resource color-space remapping remains unqualified.
        var components = colorSpace switch
        { "DeviceGray" => 1, "DeviceRGB" => 3, "DeviceCMYK" when !HasAny(resources, "ColorSpace") => 4, _ => 0 };
        return components > 0 && width.Long * height.Long * components == stream.Data.Length;
    }

    private bool PlainStream(StreamToken stream) => !HasAny(stream.StreamDictionary, "Filter", "DecodeParms", "F", "FFilter", "FDecodeParms") &&
        Resolve(Get(stream.StreamDictionary, "Length")) is NumericToken { HasDecimalPlaces: false } length && length.Long == stream.Data.Length;
    private IToken? Resolve(IToken? value) { Tick(); var resolved = resolve(value); token.ThrowIfCancellationRequested(); return resolved; }
    private bool HasAny(DictionaryToken dictionary, params string[] names)
    {
        foreach (var name in names) { Tick(); if (dictionary.ContainsKey(NameToken.Create(name))) return true; }
        return false;
    }
    private void Tick() { token.ThrowIfCancellationRequested(); if (_work-- <= 0) throw new PdfInspectionLimitException("Image-only observation budget exceeded."); }
    private static IToken? Get(DictionaryToken dictionary, string name) => dictionary.TryGet(NameToken.Create(name), out var value) ? value : null;
}
