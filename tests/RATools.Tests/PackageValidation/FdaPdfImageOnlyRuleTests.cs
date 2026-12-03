using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using RATools.Application.PackageValidation;
using RATools.Application.Publishing.Validation.Pdf;
using RATools.Application.Standards;
using RATools.Domain.PackageValidation;
using RATools.Domain.Standards;
using RATools.Infrastructure.PackageValidation;
using RATools.Infrastructure.Persistence.InMemory;

namespace RATools.Tests.PackageValidation;

public sealed class FdaPdfImageOnlyRuleTests
{
    private const string RuleId = "FDA47-5057";

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public async Task CompleteAsciiHexPageContentCanEstablishImageOnly(int filteredPart)
    {
        var bytes = filteredPart < 0 ? Build("filtered") : Build("image", contentParts: ["q\n", "/Im1 Do Q\n"], filteredPart: filteredPart);
        var result = await Run(await Fixture(bytes));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.False(facts.Basics.HasSearchableText);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("71202f496d3120446f205120>")]
    [InlineData("71 20 2F 49 6D 31 20 44 6F 20 51 20>\n")]
    [InlineData("71202f496d3120446f20512>")]
    [InlineData("\0\t\n\f\r 71202f496d3120446f205120>\0\t\n\f\r ")]
    public void AsciiHexAcceptsWhitespaceCaseAndOddFinalNibble(string encoded)
    {
        using var stream = new MemoryStream(Build("filtered", encodedContent: encoded));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfImageOnlyStatus.QualifiedImageOnly, facts.ImageOnly);
    }

    [Theory]
    [InlineData("71202f496d3120446f205120")]
    [InlineData("71202f496d3120446f205120>00")]
    [InlineData("71202f496d3120446f205120>>")]
    [InlineData("71202f496d3120446f205120G>")]
    [InlineData("71202f496d3120446f205120%>")]
    [InlineData(">")]
    public void AsciiHexIncompleteOrExtraDataCannotProveImageOnly(string encoded)
    {
        using var stream = new MemoryStream(Build("filtered", encodedContent: encoded));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Equal(PdfImageOnlyStatus.Unknown, facts.ImageOnly);
    }

    [Theory]
    [InlineData("/Filter /ASCIIHexDecode")]
    [InlineData("/Filt#65r /ASCIIHexDecode")]
    [InlineData("/Filter /FlateDecode")]
    [InlineData("/DecodeParms null")]
    [InlineData("/DecodeParms << >>")]
    [InlineData("/F (other.dat)")]
    [InlineData("/FFilter /ASCIIHexDecode")]
    [InlineData("/FDecodeParms null")]
    public void AsciiHexRequiresUniqueLocalStreamDictionary(string entries)
    {
        using var stream = new MemoryStream(Build("filtered", contentEntries: entries));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Equal(PdfImageOnlyStatus.Unknown, facts.ImageOnly);
    }

    [Theory]
    [InlineData("q /Im1 Do Q BT /F1 12 Tf (OCR) Tj ET")]
    [InlineData("q /Im1 Do Q BT /F1 12 Tf () Tj ET")]
    [InlineData("q /Im1 Do Q BX /Unknown unknown EX")]
    [InlineData("q /Im1 Do Q 12")]
    [InlineData("q /Im1 Do")]
    [InlineData("% /Im1 Do\n")]
    public void AsciiHexStillRequiresCompleteNegativeTextGrammar(string content)
    {
        using var stream = new MemoryStream(Build("filtered", content));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Equal(PdfImageOnlyStatus.Unknown, facts.ImageOnly);
    }

    [Theory]
    [InlineData(-1, PdfImageOnlyStatus.Unknown)]
    [InlineData(0, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(1, PdfImageOnlyStatus.QualifiedImageOnly)]
    public void AsciiHexChargesEncodedAndDecodedContentBytes(int difference, PdfImageOnlyStatus expected)
    {
        const string content = "q /Im1 Do Q ";
        var encoded = Convert.ToHexString(Encoding.ASCII.GetBytes(content)) + ">";
        using var stream = new MemoryStream(Build("filtered", content));
        using var document = UglyToad.PdfPig.PdfDocument.Open(stream);
        var reader = new PdfPigPackageImageOnlyReader(document, value => value is UglyToad.PdfPig.Tokens.IndirectReferenceToken reference
            ? document.Structure.GetObject(reference.Data)?.Data : value, new() { MaxFileBytes = encoded.Length + content.Length + difference },
            CancellationToken.None, (_, _) => true);
        Assert.Equal(expected, reader.Read());
    }

    [Theory]
    [InlineData("default")]
    [InlineData("false")]
    [InlineData("io")]
    [InlineData("limit")]
    [InlineData("changed")]
    [InlineData("cancelled")]
    [InlineData("cancel-after")]
    [InlineData("cancel-after-false")]
    public void AsciiHexOriginalStreamQualificationIsDefaultClosedAndPropagatesFailures(string scenario)
    {
        using var stream = new MemoryStream(Build("filtered"));
        using var document = UglyToad.PdfPig.PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        var reader = new PdfPigPackageImageOnlyReader(document, value => value is UglyToad.PdfPig.Tokens.IndirectReferenceToken reference
            ? document.Structure.GetObject(reference.Data)?.Data : value, new(), cancellation.Token, scenario == "default" ? null : (_, _) =>
            {
                if (scenario == "io") throw new IOException("Original stream unavailable.");
                if (scenario == "limit") throw new PdfInspectionLimitException("Original stream budget.");
                if (scenario == "changed") throw new PackageInputChangedException("asciihex-fixture");
                if (scenario == "cancelled") throw new OperationCanceledException();
                if (scenario == "cancel-after") { cancellation.Cancel(); return true; }
                if (scenario == "cancel-after-false") { cancellation.Cancel(); return false; }
                return false;
            });
        if (scenario == "changed") Assert.Throws<PackageInputChangedException>(() => reader.Read());
        else if (scenario is "cancelled" or "cancel-after" or "cancel-after-false") Assert.ThrowsAny<OperationCanceledException>(() => reader.Read());
        else Assert.Equal(PdfImageOnlyStatus.Unknown, reader.Read());
    }

    [Fact]
    public async Task AsciiHexFindingPreservesPartialCoverage()
    {
        var fixture = await Fixture(Build("filtered"));
        var result = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(1, "/DeviceRGB", 4)]
    [InlineData(2, "/DeviceRGB", 6)]
    [InlineData(4, "/DeviceRGB", 10)]
    [InlineData(1, "/DeviceCMYK", 4)]
    [InlineData(2, "/DeviceCMYK", 6)]
    [InlineData(4, "/DeviceCMYK", 12)]
    public async Task PackedColorCompleteRowsEstablishImageOnly(int bits, string colorSpace, int length)
    {
        var result = await Run(await Fixture(Build("image", imageData: new string('x', length),
            colorSpace: colorSpace, width: 3, height: 2, bits: bits)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.False(facts.Basics.HasSearchableText);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal(PdfImageOnlyStatus.QualifiedImageOnly, facts.ImageOnly);
        Assert.Single(check.Findings);
    }

    [Theory]
    [InlineData(1, "/DeviceRGB", 3, 2, 4, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(2, "/DeviceRGB", 3, 2, 6, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(4, "/DeviceRGB", 3, 2, 10, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(1, "/DeviceCMYK", 3, 2, 4, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(2, "/DeviceCMYK", 3, 2, 6, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(4, "/DeviceCMYK", 3, 2, 12, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(1, "/DeviceRGB", 8, 2, 6, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(1, "/DeviceCMYK", 2, 2, 2, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(1, "/DeviceRGB", 3, 2, 3, PdfImageOnlyStatus.Unknown)]
    [InlineData(2, "/DeviceRGB", 3, 2, 5, PdfImageOnlyStatus.Unknown)]
    [InlineData(4, "/DeviceRGB", 3, 2, 9, PdfImageOnlyStatus.Unknown)]
    [InlineData(1, "/DeviceCMYK", 3, 2, 3, PdfImageOnlyStatus.Unknown)]
    [InlineData(2, "/DeviceCMYK", 3, 2, 5, PdfImageOnlyStatus.Unknown)]
    [InlineData(4, "/DeviceCMYK", 3, 2, 11, PdfImageOnlyStatus.Unknown)]
    [InlineData(1, "/DeviceRGB", 1, 2, 6, PdfImageOnlyStatus.Unknown)]
    [InlineData(1, "/DeviceCMYK", 1, 2, 8, PdfImageOnlyStatus.Unknown)]
    [InlineData(1, "/DeviceRGB", 3, 2, 5, PdfImageOnlyStatus.Unknown)]
    [InlineData(4, "/DeviceCMYK", 3, 2, 13, PdfImageOnlyStatus.Unknown)]
    [InlineData(16, "/DeviceRGB", 1, 1, 6, PdfImageOnlyStatus.Unknown)]
    [InlineData(16, "/DeviceCMYK", 1, 1, 8, PdfImageOnlyStatus.Unknown)]
    public void PackedColorRequiresExactInterleavedRowLength(int bits, string colorSpace, int width, int height, int length, PdfImageOnlyStatus expected)
    {
        using var stream = new MemoryStream(Build("image", imageData: new string('x', length), colorSpace: colorSpace, width: width, height: height, bits: bits));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError); Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.Equal(expected, facts.ImageOnly);
    }

    [Theory]
    [InlineData("image")]
    [InlineData("two-images")]
    [InlineData("two-pages")]
    [InlineData("array")]
    public async Task PackedColorCompletePagesAndArraysRemainQualified(string scenario)
    {
        foreach (var color in new[] { "/DeviceRGB", "/DeviceCMYK" })
        {
            var result = await Run(await Fixture(Build(scenario, bits: 1, colorSpace: color,
                contentParts: scenario == "array" ? ["q\n", "/Im1 Do\n", "Q\n"] : null)));
            Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
            Assert.Equal(CheckStatus.Fail, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        }
    }

    [Theory]
    [InlineData("ocr")]
    [InlineData("empty-text")]
    [InlineData("blank")]
    [InlineData("vector")]
    [InlineData("filtered")]
    [InlineData("nested")]
    [InlineData("annotation")]
    [InlineData("form")]
    [InlineData("structure")]
    [InlineData("unknown-op")]
    [InlineData("image-and-blank")]
    [InlineData("image-and-text")]
    public void PackedColorKeepsCompleteContentQualification(string scenario)
    {
        foreach (var color in new[] { "/DeviceRGB", "/DeviceCMYK" })
        {
            using var stream = new MemoryStream(Build(scenario, bits: 1, colorSpace: color));
            var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
            Assert.Null(facts.Basics.ParseError); Assert.Equal(scenario == "filtered" ? PdfImageOnlyStatus.QualifiedImageOnly : PdfImageOnlyStatus.Unknown, facts.ImageOnly);
        }
    }

    [Theory]
    [InlineData("/ColorSpace << >>", "")]
    [InlineData("/ColorSpace << /DefaultRGB /DeviceRGB >>", "")]
    [InlineData("/ColorSpace << /DefaultCMYK /DeviceCMYK >>", "")]
    [InlineData("/ColorSpace null", "")]
    [InlineData("", "/Decode [0 1 0 1 0 1]")]
    [InlineData("", "/ImageMask false")]
    [InlineData("", "/Mask [0 0]")]
    [InlineData("", "/Metadata null")]
    public void PackedColorRemappingAndModifiersRemainUnknown(string resources, string image)
    {
        foreach (var color in new[] { "/DeviceRGB", "/DeviceCMYK" })
        {
            using var stream = new MemoryStream(Build("image", bits: 1, colorSpace: color, resourceEntries: resources, imageEntries: image));
            var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
            Assert.Equal(PdfImageOnlyStatus.Unknown, facts.ImageOnly);
        }
    }

    [Theory]
    [InlineData("text")]
    [InlineData("boundary")]
    [InlineData("filtered")]
    public void PackedColorContentArraysKeepEveryMemberAndBoundary(string variant)
    {
        string[] parts = variant == "text" ? ["q /Im1 Do Q\n", "BT /F1 12 Tf (OCR) Tj ET\n"] :
            variant == "boundary" ? ["q /Im1 Do Q ", "q /Im1 Do Q\n"] : ["q /Im1 Do Q\n", "q /Im1 Do Q\n"];
        foreach (var color in new[] { "/DeviceRGB", "/DeviceCMYK" })
        {
            using var stream = new MemoryStream(Build("image", bits: 1, colorSpace: color, contentParts: parts, filteredPart: variant == "filtered" ? 1 : -1));
            var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
            Assert.Null(facts.Basics.ParseError); Assert.Equal(variant == "filtered" ? PdfImageOnlyStatus.QualifiedImageOnly : PdfImageOnlyStatus.Unknown, facts.ImageOnly);
        }
    }

    [Theory]
    [InlineData("2016-09-20", null, CheckStatus.NotEvaluated)]
    [InlineData("2016-09-21", null, CheckStatus.Fail)]
    [InlineData(null, null, CheckStatus.NotEvaluated)]
    [InlineData("2026-11-25", "2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c", CheckStatus.NotEvaluated)]
    [InlineData("2026-11-25", "113faa128d34ca5c2b99184da2cf4da2e4359403204289892720c1f73afcae2a", CheckStatus.NotEvaluated)]
    public async Task PackedColorKeepsSourcesDateAndPartialReport(string? date, string? missingHash, CheckStatus expected)
    {
        var fixture = await Fixture(Build("image", bits: 2, colorSpace: "/DeviceCMYK"), date, missingHash);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(expected, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task PackedColorKeepsCaptureAllowanceAndCancelledProgress(int remaining)
    {
        var fixture = await Fixture(Build("image", bits: 2, colorSpace: "/DeviceRGB"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfImageOnlyRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status);
        Assert.Equal(remaining, run.FindingCount);
        var unbound = new FdaPdfImageOnlyRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        unbound.Observe(document with { CapturedSha256 = new string('0', 64) }, 1);
        Assert.Equal(CheckStatus.NotEvaluated, unbound.Finish(false)!.Status);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfImageOnlyRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PackedColorKeepsReaderWorkAndCancellation(bool cancel)
    {
        using var stream = new MemoryStream(Build("image", bits: 2, colorSpace: "/DeviceCMYK"));
        using var document = UglyToad.PdfPig.PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        var reader = new PdfPigPackageImageOnlyReader(document, value =>
        {
            if (cancel) cancellation.Cancel();
            return value is UglyToad.PdfPig.Tokens.IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data).Data : value;
        }, new() { MaxPdfObjects = cancel ? 500000 : 1 }, cancellation.Token);
        if (cancel) Assert.ThrowsAny<OperationCanceledException>(() => reader.Read());
        else Assert.Equal(PdfImageOnlyStatus.Unknown, reader.Read());
    }

    [Theory]
    [InlineData(1048576, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(1048577, PdfImageOnlyStatus.Unknown)]
    public void PackedColorContentByteAllowanceRemainsExact(int length, PdfImageOnlyStatus expected)
    {
        const string operations = "q /Im1 Do Q";
        using var stream = new MemoryStream(Build("image", operations + new string(' ', length - operations.Length), bits: 2, colorSpace: "/DeviceRGB"));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError); Assert.Equal(expected, facts.ImageOnly);
    }

    [Theory]
    [InlineData(1, 9, 2, 4, false)]
    [InlineData(2, 5, 2, 4, false)]
    [InlineData(4, 3, 2, 4, false)]
    [InlineData(1, 1, 2, 2, true)]
    public async Task PackedGrayCompleteImagesEstablishImageOnly(int bits, int width, int height, int length, bool array)
    {
        var bytes = Build("image", imageData: new string('x', length), width: width, height: height, bits: bits,
            contentParts: array ? ["q\n", "/Im1 Do\n", "Q\n"] : null);
        var result = await Run(await Fixture(bytes));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.False(facts.Basics.HasSearchableText);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal(PdfImageOnlyStatus.QualifiedImageOnly, facts.ImageOnly);
        Assert.Single(check.Findings);
    }

    [Theory]
    [InlineData(1, 1, 2, 2, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(1, 8, 2, 2, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(1, 9, 2, 4, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(2, 4, 2, 2, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(2, 5, 2, 4, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(4, 2, 2, 2, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(4, 3, 2, 4, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(1, 1, 2, 1, PdfImageOnlyStatus.Unknown)]
    [InlineData(2, 1, 2, 1, PdfImageOnlyStatus.Unknown)]
    [InlineData(4, 1, 2, 1, PdfImageOnlyStatus.Unknown)]
    [InlineData(1, 9, 2, 3, PdfImageOnlyStatus.Unknown)]
    [InlineData(2, 5, 2, 3, PdfImageOnlyStatus.Unknown)]
    [InlineData(4, 3, 2, 3, PdfImageOnlyStatus.Unknown)]
    [InlineData(1, 9, 2, 5, PdfImageOnlyStatus.Unknown)]
    [InlineData(2, 5, 2, 5, PdfImageOnlyStatus.Unknown)]
    [InlineData(4, 3, 2, 5, PdfImageOnlyStatus.Unknown)]
    [InlineData(16, 1, 1, 2, PdfImageOnlyStatus.Unknown)]
    public void PackedGrayRequiresExactPerRowLength(int bits, int width, int height, int length, PdfImageOnlyStatus expected)
    {
        using var stream = new MemoryStream(Build("image", imageData: new string('x', length), width: width, height: height, bits: bits));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.Equal(expected, facts.ImageOnly);
    }

    [Theory]
    [InlineData(1, "/DeviceRGB")]
    [InlineData(2, "/DeviceRGB")]
    [InlineData(4, "/DeviceRGB")]
    [InlineData(1, "/DeviceCMYK")]
    [InlineData(2, "/DeviceCMYK")]
    [InlineData(4, "/DeviceCMYK")]
    public void PackedGrayAndColorUseTheirOwnComponentCounts(int bits, string colorSpace)
    {
        var components = colorSpace == "/DeviceRGB" ? 3 : 4;
        using var stream = new MemoryStream(Build("image", imageData: new string('x', (bits * components + 7) / 8), colorSpace: colorSpace, bits: bits));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfImageOnlyStatus.QualifiedImageOnly, facts.ImageOnly);
    }

    [Theory]
    [InlineData("ocr")]
    [InlineData("empty-text")]
    [InlineData("blank")]
    [InlineData("vector")]
    [InlineData("filtered")]
    [InlineData("nested")]
    [InlineData("annotation")]
    [InlineData("form")]
    [InlineData("structure")]
    [InlineData("unknown-op")]
    [InlineData("image-and-blank")]
    [InlineData("image-and-text")]
    public async Task PackedGrayRetainsCompleteContentQualification(string scenario)
    {
        var result = await Run(await Fixture(Build(scenario, bits: 1)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(scenario == "filtered" ? PdfImageOnlyStatus.QualifiedImageOnly : PdfImageOnlyStatus.Unknown, facts.ImageOnly);
        Assert.Equal(scenario == "filtered" ? CheckStatus.Fail : CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("/ColorSpace << >>")]
    [InlineData("/ColorSpace << /DefaultGray /DeviceGray >>")]
    [InlineData("/ColorSpace null")]
    public void PackedGrayResourceRemappingRemainsUnknown(string entries)
    {
        using var stream = new MemoryStream(Build("image", bits: 1, resourceEntries: entries));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Equal(PdfImageOnlyStatus.Unknown, facts.ImageOnly);
    }

    [Theory]
    [InlineData("/Decode [0 1]")]
    [InlineData("/ImageMask false")]
    [InlineData("/Mask [0 0]")]
    [InlineData("/Metadata null")]
    public void PackedGrayImageModifiersRemainUnknown(string entries)
    {
        using var stream = new MemoryStream(Build("image", bits: 1, imageEntries: entries));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Equal(PdfImageOnlyStatus.Unknown, facts.ImageOnly);
    }

    [Theory]
    [InlineData("2016-09-20", CheckStatus.NotEvaluated)]
    [InlineData("2016-09-21", CheckStatus.Fail)]
    [InlineData(null, CheckStatus.NotEvaluated)]
    public async Task PackedGrayKeepsPolicyDateAndPartialReport(string? date, CheckStatus expected)
    {
        var fixture = await Fixture(Build("image", bits: 2), date);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(expected, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c")]
    [InlineData("113faa128d34ca5c2b99184da2cf4da2e4359403204289892720c1f73afcae2a")]
    public async Task PackedGrayRequiresBothArchivedSources(string hash)
    {
        var fixture = await Fixture(Build("image", bits: 4), missingHash: hash);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single((await Run(fixture)).Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task PackedGrayKeepsCaptureAllowanceAndCancelledProgress(int remaining)
    {
        var fixture = await Fixture(Build("image", bits: 1));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfImageOnlyRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status);
        Assert.Equal(remaining, run.FindingCount);
        var wrongHash = new FdaPdfImageOnlyRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        wrongHash.Observe(document with { CapturedSha256 = new string('0', 64) }, 1);
        Assert.Equal(CheckStatus.NotEvaluated, wrongHash.Finish(false)!.Status);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfImageOnlyRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PackedGrayKeepsReaderWorkAndCancellation(bool cancel)
    {
        using var stream = new MemoryStream(Build("image", bits: 1));
        using var document = UglyToad.PdfPig.PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        var reader = new PdfPigPackageImageOnlyReader(document, value =>
        {
            if (cancel) cancellation.Cancel();
            return value is UglyToad.PdfPig.Tokens.IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data).Data : value;
        }, new() { MaxPdfObjects = cancel ? 500000 : 1 }, cancellation.Token);
        if (cancel) Assert.ThrowsAny<OperationCanceledException>(() => reader.Read());
        else Assert.Equal(PdfImageOnlyStatus.Unknown, reader.Read());
    }

    [Theory]
    [InlineData("text")]
    [InlineData("boundary")]
    [InlineData("filtered")]
    public async Task PackedGrayContentArraysKeepEveryMemberAndBoundary(string variant)
    {
        string[] parts = variant == "text" ? ["q /Im1 Do Q\n", "BT /F1 12 Tf (OCR) Tj ET\n"] :
            variant == "boundary" ? ["q /Im1 Do Q ", "q /Im1 Do Q\n"] : ["q /Im1 Do Q\n", "q /Im1 Do Q\n"];
        var result = await Run(await Fixture(Build("image", bits: 1, contentParts: parts, filteredPart: variant == "filtered" ? 1 : -1)));
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
        Assert.Equal(variant == "filtered" ? CheckStatus.Fail : CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(1048576, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(1048577, PdfImageOnlyStatus.Unknown)]
    public void PackedGrayContentByteAllowanceRemainsExact(int length, PdfImageOnlyStatus expected)
    {
        const string operations = "q /Im1 Do Q";
        using var stream = new MemoryStream(Build("image", operations + new string(' ', length - operations.Length), bits: 1));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(expected, facts.ImageOnly);
    }

    [Theory]
    [InlineData("image")]
    [InlineData("two-images")]
    [InlineData("two-pages")]
    [InlineData("array")]
    public async Task CompleteUnfilteredCmykImagesCanEstablishImageOnly(string scenario)
    {
        var bytes = Build(scenario, imageData: "abcd", colorSpace: "/DeviceCMYK",
            contentParts: scenario == "array" ? ["q\n", "/Im1 Do\n", "Q\n"] : null);
        var result = await Run(await Fixture(bytes));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.False(facts.Basics.HasSearchableText);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal(PdfImageOnlyStatus.QualifiedImageOnly, facts.ImageOnly);
        Assert.Single(check.Findings);
    }

    [Theory]
    [InlineData(1, 1, 4, 8, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(2, 1, 8, 8, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(1, 2, 8, 8, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(2, 2, 16, 8, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(1, 1, 3, 8, PdfImageOnlyStatus.Unknown)]
    [InlineData(1, 1, 5, 8, PdfImageOnlyStatus.Unknown)]
    [InlineData(2, 2, 15, 8, PdfImageOnlyStatus.Unknown)]
    [InlineData(2, 2, 17, 8, PdfImageOnlyStatus.Unknown)]
    [InlineData(1, 1, 2, 4, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(1, 1, 8, 16, PdfImageOnlyStatus.Unknown)]
    public void CmykSamplesRequireExactFourComponentLayout(int width, int height, int length, int bits, PdfImageOnlyStatus expected)
    {
        using var stream = new MemoryStream(Build("image", imageData: new string('x', length), colorSpace: "/DeviceCMYK",
            width: width, height: height, bits: bits));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(expected, facts.ImageOnly);
    }

    [Theory]
    [InlineData("ocr")]
    [InlineData("empty-text")]
    [InlineData("blank")]
    [InlineData("vector")]
    [InlineData("filtered")]
    [InlineData("nested")]
    [InlineData("annotation")]
    [InlineData("form")]
    [InlineData("structure")]
    [InlineData("unknown-op")]
    [InlineData("image-and-blank")]
    [InlineData("image-and-text")]
    public async Task CmykDoesNotBypassCompleteContentQualification(string scenario)
    {
        var result = await Run(await Fixture(Build(scenario, imageData: "abcd", colorSpace: "/DeviceCMYK")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(scenario == "filtered" ? PdfImageOnlyStatus.QualifiedImageOnly : PdfImageOnlyStatus.Unknown, facts.ImageOnly);
        Assert.Equal(scenario == "filtered" ? CheckStatus.Fail : CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("/ColorSpace << >>")]
    [InlineData("/ColorSpace << /DefaultCMYK /DeviceCMYK >>")]
    [InlineData("/ColorSpace null")]
    public void CmykResourceColorSpacesRemainUnqualified(string resourceEntries)
    {
        using var stream = new MemoryStream(Build("image", imageData: "abcd", colorSpace: "/DeviceCMYK", resourceEntries: resourceEntries));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Equal(PdfImageOnlyStatus.Unknown, facts.ImageOnly);
    }

    [Theory]
    [InlineData("/Decode [0 1 0 1 0 1 0 1]")]
    [InlineData("/ImageMask false")]
    [InlineData("/Mask [0 0 0 0 0 0 0 0]")]
    [InlineData("/Metadata null")]
    public void CmykImageModifiersRemainUnqualified(string imageEntries)
    {
        using var stream = new MemoryStream(Build("image", imageData: "abcd", colorSpace: "/DeviceCMYK", imageEntries: imageEntries));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Equal(PdfImageOnlyStatus.Unknown, facts.ImageOnly);
    }

    [Theory]
    [InlineData("2016-09-20", CheckStatus.NotEvaluated)]
    [InlineData("2016-09-21", CheckStatus.Fail)]
    [InlineData(null, CheckStatus.NotEvaluated)]
    public async Task CmykKeepsPolicyDateAndPartialReport(string? date, CheckStatus expected)
    {
        var fixture = await Fixture(Build("image", imageData: "abcd", colorSpace: "/DeviceCMYK"), date);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(expected, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c")]
    [InlineData("113faa128d34ca5c2b99184da2cf4da2e4359403204289892720c1f73afcae2a")]
    public async Task CmykRequiresBothArchivedSources(string hash)
    {
        var fixture = await Fixture(Build("image", imageData: "abcd", colorSpace: "/DeviceCMYK"), missingHash: hash);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single((await Run(fixture)).Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task CmykKeepsFindingAllowanceAndCancelledProgress(int remaining)
    {
        var fixture = await Fixture(Build("image", imageData: "abcd", colorSpace: "/DeviceCMYK"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfImageOnlyRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status);
        Assert.Equal(remaining, run.FindingCount);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfImageOnlyRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status);
        var wrongHash = new FdaPdfImageOnlyRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        wrongHash.Observe(document with { CapturedSha256 = new string('0', 64) }, 1);
        Assert.Equal(CheckStatus.NotEvaluated, wrongHash.Finish(false)!.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CmykReaderRetainsWorkAndCancellationBoundaries(bool cancel)
    {
        using var stream = new MemoryStream(Build("image", imageData: "abcd", colorSpace: "/DeviceCMYK"));
        using var document = UglyToad.PdfPig.PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        var reader = new PdfPigPackageImageOnlyReader(document, value =>
        {
            if (cancel) cancellation.Cancel();
            return value is UglyToad.PdfPig.Tokens.IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data).Data : value;
        }, new() { MaxPdfObjects = cancel ? 500000 : 1 }, cancellation.Token);
        if (cancel) Assert.ThrowsAny<OperationCanceledException>(() => reader.Read());
        else Assert.Equal(PdfImageOnlyStatus.Unknown, reader.Read());
    }

    [Theory]
    [InlineData("text")]
    [InlineData("boundary")]
    [InlineData("filtered")]
    public async Task CmykContentArraysKeepEveryMemberAndBoundary(string variant)
    {
        string[] parts = variant == "text" ? ["q /Im1 Do Q\n", "BT /F1 12 Tf (OCR) Tj ET\n"] :
            variant == "boundary" ? ["q /Im1 Do Q ", "q /Im1 Do Q\n"] : ["q /Im1 Do Q\n", "q /Im1 Do Q\n"];
        var result = await Run(await Fixture(Build("image", imageData: "abcd", colorSpace: "/DeviceCMYK",
            contentParts: parts, filteredPart: variant == "filtered" ? 1 : -1)));
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
        Assert.Equal(variant == "filtered" ? CheckStatus.Fail : CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(1048576, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(1048577, PdfImageOnlyStatus.Unknown)]
    public void CmykContentByteAllowanceRemainsExact(int length, PdfImageOnlyStatus expected)
    {
        const string operations = "q /Im1 Do Q";
        using var stream = new MemoryStream(Build("image", operations + new string(' ', length - operations.Length),
            imageData: "abcd", colorSpace: "/DeviceCMYK"));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(expected, facts.ImageOnly);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolverReturningAfterCancellationCannotBecomeUnknown(bool wrongType)
    {
        using var stream = new MemoryStream(Build("image"));
        using var document = UglyToad.PdfPig.PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        var reader = new PdfPigPackageImageOnlyReader(document, _ =>
        {
            calls++; cancellation.Cancel();
            return wrongType ? UglyToad.PdfPig.Tokens.NameToken.Create("Unknown") : null;
        }, new(), cancellation.Token);
        Assert.ThrowsAny<OperationCanceledException>(() => reader.Read());
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UncancelledUnresolvedResolverStillProducesUnknown(bool wrongType)
    {
        using var stream = new MemoryStream(Build("image"));
        using var document = UglyToad.PdfPig.PdfDocument.Open(stream);
        var calls = 0;
        var reader = new PdfPigPackageImageOnlyReader(document, _ =>
        {
            calls++;
            return wrongType ? UglyToad.PdfPig.Tokens.NameToken.Create("Unknown") : null;
        }, new(), CancellationToken.None);
        Assert.Equal(PdfImageOnlyStatus.Unknown, reader.Read());
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationDuringSupplementalFailurePropagates(bool io)
    {
        using var stream = new MemoryStream(Build("image"));
        using var document = UglyToad.PdfPig.PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        var called = false;
        var reader = new PdfPigPackageImageOnlyReader(document, _ =>
        {
            called = true;
            cancellation.Cancel();
            throw io ? new IOException("Injected image evidence failure.") : new InvalidOperationException("Injected image evidence failure.");
        }, new(), cancellation.Token);
        Assert.ThrowsAny<OperationCanceledException>(() => reader.Read());
        Assert.True(called);
    }

    [Theory]
    [InlineData("io")]
    [InlineData("ordinary")]
    [InlineData("limit")]
    [InlineData("changed")]
    [InlineData("cancelled")]
    public void SupplementalFailureCategoriesRemainDistinct(string category)
    {
        using var stream = new MemoryStream(Build("image"));
        using var document = UglyToad.PdfPig.PdfDocument.Open(stream);
        Exception failure = category switch
        {
            "io" => new IOException("Injected unavailable image evidence."),
            "limit" => new PdfInspectionLimitException("Injected supplemental work limit."),
            "changed" => new PackageInputChangedException("image-only-fixture"),
            "cancelled" => new OperationCanceledException("Injected cancellation."),
            _ => new InvalidOperationException("Injected unavailable image evidence.")
        };
        var calls = 0;
        var reader = new PdfPigPackageImageOnlyReader(document, _ => { calls++; throw failure; }, new(), CancellationToken.None);
        if (category is "changed" or "cancelled") Assert.Same(failure, Record.Exception(() => reader.Read()));
        else Assert.Equal(PdfImageOnlyStatus.Unknown, reader.Read());
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("single")]
    [InlineData("multiple")]
    [InlineData("state")]
    [InlineData("operands")]
    public async Task CompleteContentArraysCanEstablishImageOnly(string scenario)
    {
        string[] parts = scenario switch
        {
            "single" => ["q /Im1 Do Q"],
            "multiple" => ["q /Im1 Do Q\n", "q /Im1 Do Q"],
            "state" => ["q\n", "/Im1 Do\n", "Q"],
            _ => ["q 100 0 0\n", "100 20 20 cm /Im1\n", "Do Q"]
        };
        var result = await Run(await Fixture(Build("image", contentParts: parts)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.False(facts.Basics.HasSearchableText);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("empty-members", CheckStatus.Fail)]
    [InlineData("empty-only", CheckStatus.NotEvaluated)]
    [InlineData("repeated-stream", CheckStatus.Fail)]
    [InlineData("later-text", CheckStatus.NotEvaluated)]
    [InlineData("earlier-text", CheckStatus.NotEvaluated)]
    [InlineData("empty-text", CheckStatus.NotEvaluated)]
    [InlineData("filtered-first", CheckStatus.Fail)]
    [InlineData("filtered-last", CheckStatus.Fail)]
    [InlineData("no-line-boundary", CheckStatus.NotEvaluated)]
    [InlineData("comment-boundary", CheckStatus.NotEvaluated)]
    [InlineData("comment-newline", CheckStatus.Fail)]
    [InlineData("trailing-operand", CheckStatus.NotEvaluated)]
    [InlineData("unclosed-state", CheckStatus.NotEvaluated)]
    [InlineData("blank-then-image", CheckStatus.Fail)]
    public async Task EveryContentArrayMemberParticipatesInQualification(string scenario, CheckStatus expected)
    {
        const string image = "q /Im1 Do Q\n";
        const string text = "BT /F1 12 Tf 3 Tr (OCR) Tj ET\n";
        string[] parts = scenario switch
        {
            "empty-members" => ["", image, ""], "empty-only" => ["", ""],
            "later-text" => [image, text], "earlier-text" => [text, image],
            "empty-text" => [image, "BT /F1 12 Tf () Tj ET"],
            "no-line-boundary" => ["q /Im1 Do Q ", image],
            "comment-boundary" => [image + "% unfinished comment", image],
            "comment-newline" => [image + "% complete comment\n", image],
            "trailing-operand" => [image, "12"], "unclosed-state" => ["q\n", "/Im1 Do\n"],
            "blank-then-image" => [" \n", image], _ => [image, image]
        };
        var filtered = scenario == "filtered-first" ? 0 : scenario == "filtered-last" ? 1 : -1;
        var result = await Run(await Fixture(Build("image", contentParts: parts, filteredPart: filtered,
            contentsOverride: scenario == "repeated-stream" ? "[11 0 R 11 0 R]" : null)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(expected == CheckStatus.Fail ? PdfImageOnlyStatus.QualifiedImageOnly : PdfImageOnlyStatus.Unknown, facts.ImageOnly);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(expected, check.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, check.Findings.Count);
    }

    [Theory]
    [InlineData(1048576, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(1048577, PdfImageOnlyStatus.Unknown)]
    public void ArrayByteAllowanceIsAggregatedBeforeConcatenation(int length, PdfImageOnlyStatus expected)
    {
        const string image = "q /Im1 Do Q\n";
        var part = image + new string(' ', 524288 - image.Length - 1) + "\n";
        var tail = image + new string(' ', length - part.Length - image.Length);
        using var stream = new MemoryStream(Build("image", contentParts: [part, tail]));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(expected, facts.ImageOnly);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[4 0 R 99 0 R]")]
    [InlineData("[4 0 R 6 0 R]")]
    [InlineData("[4 0 R null]")]
    [InlineData("[4 0 R [4 0 R]]")]
    public async Task UnavailableOrNonStreamArrayMembersCannotProveImageOnly(string contents)
    {
        var result = await Run(await Fixture(Build("image", contentsOverride: contents)));
        // Base-parser rejection and supplemental uncertainty both remain unknown
        // for this rule; neither permits ignoring an unqualified array member.
        Assert.Equal(PdfImageOnlyStatus.Unknown, Assert.Single(result.Documents).Facts!.ImageOnly);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task ArrayImageFailureUsesSharedAllowanceAndRetainsCancelledProgress(int remaining, CheckStatus expected)
    {
        var fixture = await Fixture(Build("image", contentParts: ["q\n", "/Im1 Do\n", "Q"]));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfImageOnlyRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining); Assert.Equal(expected, run.Finish(true)!.Status);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfImageOnlyRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            result => { retained = result; if (result.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status); Assert.Single(retained.Findings);
    }

    [Fact]
    public async Task ArrayImageFailureRemainsPartialInReport()
    {
        var fixture = await Fixture(Build("image", contentParts: ["q\n", "/Im1 Do\n", "Q"]));
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("image", CheckStatus.Fail)]
    [InlineData("two-images", CheckStatus.Fail)]
    [InlineData("comment", CheckStatus.Fail)]
    [InlineData("blank", CheckStatus.NotEvaluated)]
    [InlineData("vector", CheckStatus.NotEvaluated)]
    [InlineData("ocr", CheckStatus.NotEvaluated)]
    [InlineData("empty-text", CheckStatus.NotEvaluated)]
    [InlineData("nested", CheckStatus.NotEvaluated)]
    [InlineData("filtered", CheckStatus.Fail)]
    [InlineData("annotation", CheckStatus.NotEvaluated)]
    [InlineData("form", CheckStatus.NotEvaluated)]
    [InlineData("structure", CheckStatus.NotEvaluated)]
    [InlineData("unknown-op", CheckStatus.NotEvaluated)]
    [InlineData("two-pages", CheckStatus.Fail)]
    [InlineData("image-and-blank", CheckStatus.NotEvaluated)]
    [InlineData("image-and-text", CheckStatus.NotEvaluated)]
    public async Task ImageOnlyRequiresCompletePositiveImageAndNegativeTextEvidence(string scenario, CheckStatus expected)
    {
        var fixture = await Fixture(Build(scenario));
        var result = await Run(fixture);
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(scenario is "ocr" or "image-and-text", facts.Basics.HasSearchableText);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(expected, check.Status);
        if (expected == CheckStatus.Fail)
        {
            var finding = Assert.Single(check.Findings);
            Assert.Equal(ValidationSeverity.Warning, finding.Severity);
            Assert.Equal("0001/report.pdf", finding.Location.LogicalPath);
            Assert.Contains("whenever possible", finding.RecommendedAction);
            Assert.DoesNotContain("Replace", finding.RecommendedAction);
        }
        else Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("2013-04-29", CheckStatus.NotApplicable)]
    [InlineData("2013-04-30", CheckStatus.NotEvaluated)]
    [InlineData("2016-09-20", CheckStatus.NotEvaluated)]
    [InlineData("2016-09-21", CheckStatus.Fail)]
    [InlineData(null, CheckStatus.NotEvaluated)]
    public async Task PolicyIsDateQualified(string? date, CheckStatus expected)
    {
        var result = await Run(await Fixture(Build("image"), date));
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c")]
    [InlineData("113faa128d34ca5c2b99184da2cf4da2e4359403204289892720c1f73afcae2a")]
    public async Task BothArchivedSourcesAreRequired(string hash)
    {
        var result = await Run(await Fixture(Build("image"), missingHash: hash));
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(false, CheckStatus.NotApplicable)]
    [InlineData(true, CheckStatus.NotEvaluated)]
    public async Task NoPdfAndUnreadablePdfDiffer(bool broken, CheckStatus expected)
    {
        var result = await Run(await Fixture(broken ? "not a pdf"u8.ToArray() : null));
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("q 100 0 0 100 20 20 cm /Im1 Do Q", PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData("q /Im1 Do Q % text-like comment", PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData("q /Im1 Do Q 12", PdfImageOnlyStatus.Unknown)]
    [InlineData("q /Im1 Do", PdfImageOnlyStatus.Unknown)]
    [InlineData("q 0 0 0 0 20 20 cm /Im1 Do Q", PdfImageOnlyStatus.Unknown)]
    [InlineData("q /Im1 Do Q BT /F1 12 Tf () Tj ET", PdfImageOnlyStatus.Unknown)]
    public void CompleteContentGrammarIsRequired(string content, PdfImageOnlyStatus expected)
    {
        using var stream = new MemoryStream(Build("image", content));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError);
        Assert.False(facts.Basics.HasSearchableText);
        Assert.Equal(expected, facts.ImageOnly);
    }

    [Fact]
    public async Task BaseParserRejectedGraphicsStateCannotProveImageOnly()
    {
        var result = await Run(await Fixture(Build("image", "/Im1 Do Q")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.NotNull(facts.Basics.ParseError);
        Assert.Equal(PdfImageOnlyStatus.Unknown, facts.ImageOnly);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(1048576, PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData(1048577, PdfImageOnlyStatus.Unknown)]
    public void FullStreamByteAllowanceIsExact(int length, PdfImageOnlyStatus expected)
    {
        const string operations = "q /Im1 Do Q";
        using var stream = new MemoryStream(Build("image", operations + new string(' ', length - operations.Length)));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.Equal(expected, facts.ImageOnly);
    }

    [Theory]
    [InlineData(" ", "/DeviceGray", PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData("   ", "/DeviceRGB", PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData("  ", "/DeviceGray", PdfImageOnlyStatus.Unknown)]
    [InlineData("  ", "/DeviceRGB", PdfImageOnlyStatus.Unknown)]
    public void ImageBytesMustAgreeWithDimensionsAndColorSpace(string data, string colorSpace, PdfImageOnlyStatus expected)
    {
        using var stream = new MemoryStream(Build("image", imageData: data, colorSpace: colorSpace));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(expected, facts.ImageOnly);
    }

    [Theory]
    [InlineData("image", PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData("two-pages", PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData("blank", PdfImageOnlyStatus.Unknown)]
    [InlineData("ocr", PdfImageOnlyStatus.Unknown)]
    [InlineData("nested", PdfImageOnlyStatus.Unknown)]
    [InlineData("filtered", PdfImageOnlyStatus.QualifiedImageOnly)]
    [InlineData("annotation", PdfImageOnlyStatus.Unknown)]
    [InlineData("image-and-text", PdfImageOnlyStatus.Unknown)]
    public void AdapterKeepsQualificationSeparateFromTextExtraction(string scenario, PdfImageOnlyStatus expected)
    {
        using var stream = new MemoryStream(Build(scenario));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(expected, facts.ImageOnly);
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("legacy")]
    [InlineData("missing-facts")]
    [InlineData("unknown")]
    [InlineData("searchable")]
    [InlineData("parse")]
    [InlineData("encrypted")]
    [InlineData("no-pages")]
    public async Task UnqualifiedOrContradictoryFactsCannotProveImageOnly(string scenario)
    {
        var fixture = await Fixture(Build("image"));
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.pdf");
        var basics = new PdfInspectionResult("1.4", scenario == "encrypted", false, scenario == "searchable", true, [], false, [],
            PageCount: scenario == "no-pages" ? null : 1, ParseError: scenario == "parse" ? "opaque" : null);
        var facts = new PackagePdfFacts(basics, [], [], true, true, contentProcessing: scenario == "legacy" ? PdfContentProcessingStatus.Unknown : PdfContentProcessingStatus.Processed,
            imageOnly: scenario == "unknown" ? PdfImageOnlyStatus.Unknown : PdfImageOnlyStatus.QualifiedImageOnly);
        var run = new FdaPdfImageOnlyRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(file.LogicalPath, scenario == "missing-facts" ? null : facts, scenario == "hash" ? new string('0', 64) : file.Sha256), 10);
        Assert.Equal(CheckStatus.NotEvaluated, run.Finish(false)!.Status); Assert.Equal(0, run.FindingCount);
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task ExactFindingAllowanceAndInterruptedFinish(int remaining, CheckStatus expected)
    {
        var fixture = await Fixture(Build("image")); var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfImageOnlyRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(expected, run.Finish(true)!.Status); Assert.Equal(remaining, run.FindingCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationRetainsUnknownOrKnownFailure(bool afterFailure)
    {
        var fixture = await Fixture(Build("image")); var document = Assert.Single((await Run(fixture)).Documents);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            var run = new FdaPdfImageOnlyRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
                result => { retained = result; if (!afterFailure || result.Status == CheckStatus.Fail) cancellation.Cancel(); });
            run.Observe(document, 10);
        });
        Assert.Equal(afterFailure ? CheckStatus.Fail : CheckStatus.NotEvaluated, retained!.Status);
    }

    [Theory]
    [InlineData("image", CheckStatus.Fail)]
    [InlineData("ocr", CheckStatus.NotEvaluated)]
    public async Task PartialReportNeverClaimsFullSearchabilityQualification(string scenario, CheckStatus expected)
    {
        var fixture = await Fixture(Build(scenario));
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(expected, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public async Task SharedBudgetIncludesImageOnlyFinding(int limit)
    {
        var fixture = await Fixture(Build("image"), limits: new() { MaxXmlFindings = limit });
        var result = await Run(fixture);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        Assert.True(result.Checks.Sum(item => item.Findings.Count) <= limit);
        Assert.Contains(result.Checks.SelectMany(item => item.Findings), item => item.Code == "PDF_INSPECTION_LIMIT");
    }

    [Fact]
    public async Task KnownFailureSurvivesLaterDocumentLimit()
    {
        var fixture = await Fixture(Build("image"), secondPdf: true);
        var result = await new PackagePdfValidator(new LaterLimitInspector(), standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        Assert.Contains(result.Checks.SelectMany(item => item.Findings), item => item.Code == "PDF_INSPECTION_LIMIT");
    }

    [Fact]
    public async Task PreCancelledCallPropagates()
    {
        var fixture = await Fixture(Build("image")); using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => new FdaPdfImageOnlyRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token));
    }

    private sealed class LaterLimitInspector : IPackagePdfInspector
    {
        private int _count;
        public string EngineVersion => "later-limit-image-only-fixture";
        public PackagePdfFacts Inspect(Stream stream, string logicalPath, PackageReadLimits limits, CancellationToken cancellationToken)
        {
            if (_count++ > 0) throw new PdfInspectionLimitException("Later document limit.");
            return new PdfPigPackageInspector().Inspect(stream, logicalPath, limits, cancellationToken);
        }
    }

    private static Task<PackagePdfInspection> Run(FixtureData fixture) => new PackagePdfValidator(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files);
    private sealed record FixtureData(PackageDeliveryInput Input, PackageFileInspection Files, PackageStandardsContext Context);
    private static async Task<FixtureData> Fixture(byte[]? pdf, string? date = "2026-11-25", string? missingHash = null, PackageReadLimits? limits = null, bool secondPdf = false)
    {
        var snapshot = await new StandardsSnapshotService(new InMemoryStandardsSnapshotStore(), new FdaEctd322StandardsProfileProvider()).CaptureAsync("us-fda-ectd-3.2.2");
        if (missingHash is not null)
        {
            Assert.Contains(snapshot.Resources, item => item.Sha256 == missingHash);
            snapshot = StandardsProfileSnapshot.Create(snapshot.Descriptor with { Provenance = snapshot.Descriptor.Provenance.Where(item => item.Sha256 != missingHash).ToArray() }, snapshot.Resources.Where(item => item.Sha256 != missingHash), snapshot.AcquiredUtc);
        }
        var context = PackageStandardsContext.FromSnapshot(snapshot, selectionDate: date is null ? null : DateOnly.Parse(date, CultureInfo.InvariantCulture));
        var capture = new Capture(pdf, limits ?? new(), secondPdf);
        var packages = new PackageInputSet(capture, new(capture.Manifest.ApplicationId, "0001", []), []);
        var lifecycle = await new PackageLifecycleInspector(standards: context).InspectAsync(packages, PackageValidationCatalog.UsProfile);
        var input = new PackageDeliveryInput(packages);
        return new(input, await new PackageFileInspector(standards: context).InspectAsync(input, lifecycle), context);
    }
    private sealed class Capture : ICapturedPackageInput
    {
        private readonly Dictionary<string, byte[]> _files;
        public Capture(byte[]? pdf, PackageReadLimits limits, bool secondPdf)
        {
            Limits = limits; var app = Guid.NewGuid();
            var original = new PackageRegionalInspectionTests.MemoryInput(app, "0001", Fda47AttributeRulesTests.Valid(), PackageValidationCatalog.UsProfile);
            _files = original.Manifest.Files.ToDictionary(file => file.LogicalPath, file => { using var stream = original.OpenRead(file.LogicalPath); using var output = new MemoryStream(); stream.CopyTo(output); return output.ToArray(); }, StringComparer.Ordinal);
            if (pdf is not null) _files["0001/report.pdf"] = pdf;
            if (pdf is not null && secondPdf) _files["0001/z-other.pdf"] = pdf;
            Manifest = new(app, "0001", _files.Select(file => new PackageInputFile(file.Key, file.Value.Length, Convert.ToHexString(SHA256.HashData(file.Value)).ToLowerInvariant(), Convert.ToHexString(MD5.HashData(file.Value)).ToLowerInvariant())), [], [], []);
        }
        public string SourceId => "fda5057";
        public PackageSourceKind SourceKind => PackageSourceKind.Directory;
        public PackageInputManifest Manifest { get; }
        public string? ArchiveSha256 => null;
        public string InputDigest => Manifest.Digest;
        public PackageReadLimits Limits { get; }
        public Stream OpenRead(string path) => new MemoryStream(_files[path], false);
        public Task VerifyUnchangedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static byte[] Build(string scenario, string? rawContent = null, string imageData = " ", string colorSpace = "/DeviceGray",
        string[]? contentParts = null, int filteredPart = -1, string? contentsOverride = null,
        int width = 1, int height = 1, int bits = 8, string imageEntries = "", string resourceEntries = "",
        string? encodedContent = null, string contentEntries = "")
    {
        const string image = "q 100 0 0 100 20 20 cm /Im1 Do Q";
        const string text = "BT /F1 12 Tf 3 Tr (OCR text) Tj ET";
        var content = rawContent ?? (scenario switch
        {
            "blank" => "", "vector" => "0 0 100 100 re f", "ocr" => image + " " + text,
            "empty-text" => image + " BT /F1 12 Tf () Tj ET", "nested" => "/Fm1 Do",
            "two-images" => image + " " + image, "comment" => "% BT fake text\n" + image,
            "unknown-op" => image + " BX /UnknownThing unknown EX", _ => image
        });
        var secondPage = scenario is "two-pages" or "image-and-blank" or "image-and-text";
        var catalog = scenario switch { "form" => "/AcroForm << /Fields [] >>", "structure" => "/StructTreeRoot << /Type /StructTreeRoot >>", _ => "" };
        var resources = "/Resources << /XObject << /Im1 5 0 R /Fm1 7 0 R >> /Font << /F1 6 0 R >> " + resourceEntries + " >>";
        var contents = contentsOverride ?? (contentParts is null ? "4 0 R" : "[" + string.Join(" ", contentParts.Select((_, index) => (index + 11).ToString(CultureInfo.InvariantCulture) + " 0 R")) + "]");
        var objects = new[] {
            "<< /Type /Catalog /Pages 2 0 R " + catalog + " >>",
            "<< /Type /Pages /Kids [3 0 R " + (secondPage ? "9 0 R" : "") + "] /Count " + (secondPage ? "2" : "1") + " >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] " + resources + " /Contents " + contents + " " + (scenario == "annotation" ? "/Annots [8 0 R]" : "") + " >>",
            Stream(scenario == "filtered" ? encodedContent ?? Convert.ToHexString(Encoding.ASCII.GetBytes(content)) + ">" : content,
                (scenario == "filtered" ? "/Filter /ASCIIHexDecode " : "") + contentEntries),
            Stream(imageData, "/Type /XObject /Subtype /Image /Width " + width.ToString(CultureInfo.InvariantCulture) +
                " /Height " + height.ToString(CultureInfo.InvariantCulture) + " /ColorSpace " + colorSpace +
                " /BitsPerComponent " + bits.ToString(CultureInfo.InvariantCulture) + " " + imageEntries),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            Stream(image, "/Type /XObject /Subtype /Form /BBox [0 0 612 792] /Resources << /XObject << /Im1 5 0 R >> >>"),
            "<< /Type /Annot /Subtype /Text /Rect [0 0 100 100] /Contents (Annotation text) >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] " + resources + " /Contents 10 0 R >>",
            Stream(scenario == "image-and-blank" ? "" : scenario == "image-and-text" ? text : image)
        };
        if (contentParts is not null) objects = objects.Concat(contentParts.Select((part, index) =>
            Stream(index == filteredPart ? Convert.ToHexString(Encoding.ASCII.GetBytes(part)) + ">" : part,
                index == filteredPart ? "/Filter /ASCIIHexDecode" : ""))).ToArray();
        var output = new StringBuilder("%PDF-1.4\n"); var offsets = new List<int>();
        for (var index = 0; index < objects.Length; index++) { offsets.Add(Encoding.ASCII.GetByteCount(output.ToString())); output.Append(index + 1).Append(" 0 obj\n").Append(objects[index]).Append("\nendobj\n"); }
        var xref = Encoding.ASCII.GetByteCount(output.ToString()); output.Append("xref\n0 ").Append(objects.Length + 1).Append("\n0000000000 65535 f \n");
        foreach (var offset in offsets) output.Append(offset.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        output.Append("trailer\n<< /Size ").Append(objects.Length + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return Encoding.ASCII.GetBytes(output.ToString());
    }
    private static string Stream(string content, string entries = "") => "<< /Length " + Encoding.ASCII.GetByteCount(content).ToString(CultureInfo.InvariantCulture) + " " + entries + " >>\nstream\n" + content + "\nendstream";
}
