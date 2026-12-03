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

public sealed class FdaPdfLinearizationRuleTests
{
    private const string RuleId = "FDA47-5040";

    [Theory]
    [InlineData("999999")]
    [InlineData("+999999")]
    [InlineData("000999999")]
    public async Task DeclaredLengthBeyondActualCapturedBytesFails(string length)
    {
        var result = await Run(await Fixture(PhysicalPdf("<< /Linearized 1 /L " + length + " /H [1 1] /O 4 /E 1 /N 1 /T 1 >>", "")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        Assert.Equal(PdfLinearizationStatus.DeclaredLengthExceedsFile, facts.Linearization);
        Assert.Equal("Declared linearization length exceeds file", Assert.Single(Assert.Single(result.Checks,
            item => item.RuleId == RuleId).Findings).Actual);
    }

    [Theory]
    [InlineData(-1, PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData(0, PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData(1, PdfLinearizationStatus.DeclaredLengthExceedsFile)]
    public async Task ExactCapturedLengthBoundaryNeverProvesCompleteLinearization(int difference, PdfLinearizationStatus expected)
    {
        var bytes = LengthPdf(difference);
        var fixture = await Fixture(bytes);
        var result = await Run(fixture);
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
        Assert.Equal(expected, Assert.Single(result.Documents).Facts!.Linearization);
        var status = difference > 0 ? CheckStatus.Fail : CheckStatus.NotEvaluated;
        Assert.Equal(status, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        var report = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(status, Assert.Single(report.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("999999.0")]
    [InlineData("999999.00000000001")]
    [InlineData("9223372036854775808")]
    [InlineData("9999999999999999999999999999999999999")]
    [InlineData("-999999")]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("(999999)")]
    [InlineData("[999999]")]
    [InlineData("/999999")]
    [InlineData("2 0 R")]
    public void UnqualifiedLengthSpellingsDoNotAuthorizeLengthMismatch(string length)
    {
        using var stream = new MemoryStream(PhysicalPdf("<< /Linearized 1 /L " + length + " /H [1 1] /O 4 /E 1 /N 1 /T 1 >>", ""));
        Assert.Equal(PdfLinearizationStatus.DeclaredUnverified, PdfPigPackageLinearizationReader.Read(stream, new(), CancellationToken.None));
    }

    [Theory]
    [InlineData("/L 999999 /L 1")]
    [InlineData("/L 1 /L 999999")]
    [InlineData("/L 999999 /#4c 999999")]
    [InlineData("/L 999999 /Private")]
    public void LengthMismatchRequiresUniqueCompleteDirectEntries(string length)
    {
        using var stream = new MemoryStream(PhysicalPdf("<< /Linearized 1 /H [1 1] /O 4 /E 1 /N 1 /T 1 " + length + " >>", ""));
        Assert.Equal(PdfLinearizationStatus.DeclaredUnverified, PdfPigPackageLinearizationReader.Read(stream, new(), CancellationToken.None));
    }

    [Theory]
    [InlineData("1", PdfLinearizationStatus.DeclaredLengthExceedsFile)]
    [InlineData("1.0", PdfLinearizationStatus.DeclaredLengthExceedsFile)]
    [InlineData("1.00", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("1.1", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("2", PdfLinearizationStatus.DeclaredUnverified)]
    public void LengthMismatchRequiresQualifiedLinearizationVersion(string version, PdfLinearizationStatus expected)
    {
        using var stream = new MemoryStream(PhysicalPdf("<< /Linearized " + version + " /L 999999 /H [1 1] /O 4 /E 1 /N 1 /T 1 >>", ""));
        Assert.Equal(expected, PdfPigPackageLinearizationReader.Read(stream, new(), CancellationToken.None));
    }

    [Theory]
    [InlineData(1023, PdfLinearizationStatus.DeclaredLengthExceedsFile)]
    [InlineData(1024, PdfLinearizationStatus.Unknown)]
    public void LengthMismatchRequiresCompleteWindow(int delimiterOffset, PdfLinearizationStatus expected)
    {
        const string first = "<< /Linearized 1 /L 999999 /H [1 1] /O 4 /E 1 /N 1 /T 1 >>";
        var end = Encoding.ASCII.GetString(PhysicalPdf(first, "")).IndexOf("endobj", StringComparison.Ordinal) + 6;
        using var stream = new MemoryStream(PhysicalPdf(first, "%" + new string('x', delimiterOffset - end - 2) + "\n"));
        stream.Position = 7;
        Assert.Equal(expected, PdfPigPackageLinearizationReader.Read(stream, new(), CancellationToken.None));
        Assert.Equal(7, stream.Position);
    }

    [Theory]
    [InlineData(20, PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData(21, PdfLinearizationStatus.DeclaredLengthExceedsFile)]
    public void LengthMismatchRetainsExactWorkBudget(int work, PdfLinearizationStatus expected)
    {
        using var stream = new MemoryStream(LengthPdf(1));
        Assert.Equal(expected, PdfPigPackageLinearizationReader.Read(stream, new() { MaxPdfObjects = work }, CancellationToken.None));
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("legacy")]
    [InlineData("parse")]
    [InlineData("encrypted")]
    [InlineData("no-pages")]
    public async Task LengthMismatchStillRequiresBoundProcessedCapture(string scenario)
    {
        var fixture = await Fixture(LengthPdf(1));
        var file = Assert.Single(fixture.Input.Packages.Target.Manifest.Files, item => item.LogicalPath == "0001/report.pdf");
        var basics = new PdfInspectionResult("1.4", scenario == "encrypted", false, true, true, [], false, [],
            PageCount: scenario == "no-pages" ? 0 : 1, ParseError: scenario == "parse" ? "opaque" : null);
        var facts = new PackagePdfFacts(basics, [], [], true, true,
            contentProcessing: scenario == "legacy" ? PdfContentProcessingStatus.Unknown : PdfContentProcessingStatus.Processed,
            linearization: PdfLinearizationStatus.DeclaredLengthExceedsFile);
        var run = new FdaPdfLinearizationRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(file.LogicalPath, facts, scenario == "hash" ? new string('0', 64) : file.Sha256), 1);
        Assert.Equal(CheckStatus.NotEvaluated, run.Finish(false)!.Status);
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task LengthMismatchRetainsFindingAllowanceAndInterruptedFailure(int allowance, CheckStatus expected)
    {
        var fixture = await Fixture(LengthPdf(1));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfLinearizationRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, allowance);
        Assert.Equal(expected, run.Finish(true)!.Status);
        Assert.Equal(allowance, run.FindingCount);
    }

    private static byte[] LengthPdf(int difference)
    {
        const string first = "<< /Linearized 1 /L 0000000000 /H [1 1] /O 4 /E 1 /N 1 /T 1 >>";
        var initial = PhysicalPdf(first, "");
        return PhysicalPdf(first.Replace("0000000000", (initial.Length + difference).ToString("D10", CultureInfo.InvariantCulture), StringComparison.Ordinal), "");
    }

    [Theory]
    [InlineData("L")]
    [InlineData("H")]
    [InlineData("O")]
    [InlineData("E")]
    [InlineData("N")]
    [InlineData("T")]
    public async Task NullRequiredParameterIsEquivalentToMissingEntry(string parameter)
    {
        var entries = new[] { "L 1", "H [1 1]", "O 4", "E 1", "N 1", "T 1" };
        var first = "<< /Linearized 1 " + string.Join(" ", entries.Select(item => "/" +
            (item.StartsWith(parameter + " ", StringComparison.Ordinal) ? parameter + " null" : item))) + " >>";
        var result = await Run(await Fixture(PhysicalPdf(first, "")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal("Missing required linearization parameter", Assert.Single(check.Findings).Actual);
        Assert.Equal(PdfLinearizationStatus.MissingRequiredParameter, facts.Linearization);
    }

    [Theory]
    [InlineData("<< /Linearized 1 /L 1 /H [1 1] /O 4 /E 1 /N 1 /T null >>", PdfLinearizationStatus.MissingRequiredParameter)]
    [InlineData("<< /Linearized 1.0 /L 1 /H [1 1] /O 4 /E 1 /N 1 /#54 null >>", PdfLinearizationStatus.MissingRequiredParameter)]
    [InlineData("<< /Linearized 1 /L 1 /H [1 1] /O 4 /E 1 /N 1 /T null /T 1 >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized 1 /L 1 /H [1 1] /O 4 /E 1 /N 1 /T 1 /T null >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized 1 /L 1 /H [1 1] /O 4 /E 1 /N 1 /T null /#54 1 >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized 1 /L 1 /H [1 1] /O 4 /E 1 /N 1 /T [null] >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized 1 /L 1 /H [1 1] /O 4 /E 1 /N 1 /T << /Value null >> >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized 1 /L 1 /H [1 1] /O 4 /E 1 /N 1 /T (null) >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized 1 /L 1 /H [1 1] /O 4 /E 1 /N 1 /T /null >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized 1 /L 1 /H [1 1] /O 4 /E 1 /N 1 /T 1 /P null >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized 2 /L 1 /H [1 1] /O 4 /E 1 /N 1 /T null >>", PdfLinearizationStatus.DeclaredUnverified)]
    public void NullRequiredParameterNeedsUniqueDirectEvidence(string first, PdfLinearizationStatus expected)
    {
        using var stream = new MemoryStream(PhysicalPdf(first, ""));
        stream.Position = 7;
        Assert.Equal(expected, PdfPigPackageLinearizationReader.Read(stream, new(), CancellationToken.None));
        Assert.Equal(7, stream.Position);
    }

    [Theory]
    [InlineData(1023, PdfLinearizationStatus.MissingRequiredParameter)]
    [InlineData(1024, PdfLinearizationStatus.Unknown)]
    [InlineData(1025, PdfLinearizationStatus.Unknown)]
    public void NullRequiredParameterNeedsCompleteWindow(int delimiterOffset, PdfLinearizationStatus expected)
    {
        const string first = "<< /Linearized 1 /L 1 /H [1 1] /O 4 /E 1 /N 1 /T null >>";
        var end = Encoding.ASCII.GetString(PhysicalPdf(first, "")).IndexOf("endobj", StringComparison.Ordinal) + 6;
        using var stream = new MemoryStream(PhysicalPdf(first, "%" + new string('x', delimiterOffset - end - 2) + "\n"));
        Assert.Equal(expected, PdfPigPackageLinearizationReader.Read(stream, new(), CancellationToken.None));
    }

    [Theory]
    [InlineData("L")]
    [InlineData("H")]
    [InlineData("O")]
    [InlineData("E")]
    [InlineData("N")]
    [InlineData("T")]
    public async Task RequiredParameterMissingFromVersionOneDictionaryFails(string missing)
    {
        var entries = new[] { "L 1", "H [1 1]", "O 4", "E 1", "N 1", "T 1" };
        var first = "<< /Linearized 1 " + string.Join(" ", entries.Where(item => !item.StartsWith(missing + " ", StringComparison.Ordinal)).Select(item => "/" + item)) + " >>";
        var result = await Run(await Fixture(PhysicalPdf(first, "")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal("Missing required linearization parameter", Assert.Single(check.Findings).Actual);
        Assert.Equal(PdfLinearizationStatus.MissingRequiredParameter, facts.Linearization);
    }

    [Theory]
    [InlineData("<< /Linearized 1 >>", PdfLinearizationStatus.MissingRequiredParameter)]
    [InlineData("<< /Linearized 1.0 >>", PdfLinearizationStatus.MissingRequiredParameter)]
    [InlineData("<< /Linear#69zed 1 % format\n /P 0 >>", PdfLinearizationStatus.MissingRequiredParameter)]
    [InlineData("<< /Linearized 1 /Other << /L 1 /H [1 1] /O 4 /E 1 /N 1 /T 1 >> >>", PdfLinearizationStatus.MissingRequiredParameter)]
    [InlineData("<< /Linearized 1 /L 1 /H [1 1] /O 4 /E 1 /N 1 /T 1 >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized 1 /L null /H null /O null /E null /N null /T null >>", PdfLinearizationStatus.MissingRequiredParameter)]
    [InlineData("<< /Linearized 1.1 >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized 2 >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized 0 >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized -1 >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized +1 >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized 01 >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized 1.00 >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized 1.00000000000000001 >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized 0.99999999999999999 >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized 1 /Linearized 1 >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized 2 /Linearized 1 >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized false /Linearized 1 >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized 1 /Linear#69zed 1 >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized 1 /L 1 /L 2 >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized 1 /Other 2 0 R >>", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("<< /Linearized 1 /Other >>", PdfLinearizationStatus.DeclaredUnverified)]
    public void RequiredParameterKeysNeedCompleteUniqueOriginalDictionary(string first, PdfLinearizationStatus expected)
    {
        using var stream = new MemoryStream(PhysicalPdf(first, "% /L /H /O /E /N /T\n")); stream.Position = 7;
        Assert.Equal(expected, PdfPigPackageLinearizationReader.Read(stream, new(), CancellationToken.None));
        Assert.Equal(7, stream.Position);
    }

    [Theory]
    [InlineData(1023, PdfLinearizationStatus.MissingRequiredParameter)]
    [InlineData(1024, PdfLinearizationStatus.Unknown)]
    [InlineData(1025, PdfLinearizationStatus.Unknown)]
    public void RequiredParameterAbsenceNeedsCompleteWindow(int delimiterOffset, PdfLinearizationStatus expected)
    {
        const string first = "<< /Linearized 1 >>";
        var end = Encoding.ASCII.GetString(PhysicalPdf(first, "")).IndexOf("endobj", StringComparison.Ordinal) + 6;
        using var stream = new MemoryStream(PhysicalPdf(first, "%" + new string('x', delimiterOffset - end - 2) + "\n"));
        Assert.Equal(expected, PdfPigPackageLinearizationReader.Read(stream, new(), CancellationToken.None));
    }

    [Theory]
    [InlineData(8, PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData(9, PdfLinearizationStatus.MissingRequiredParameter)]
    public void RequiredParameterAbsenceHonorsWorkAndCancellation(int work, PdfLinearizationStatus expected)
    {
        using var stream = new MemoryStream(PhysicalPdf("<< /Linearized 1 >>", "")); stream.Position = 7;
        Assert.Equal(expected, PdfPigPackageLinearizationReader.Read(stream, new() { MaxPdfObjects = work }, CancellationToken.None));
        Assert.Equal(7, stream.Position);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => PdfPigPackageLinearizationReader.Read(stream, new(), cancellation.Token));
    }

    [Theory]
    [InlineData("2013-04-29", false, CheckStatus.NotApplicable)]
    [InlineData("2013-04-30", false, CheckStatus.Fail)]
    [InlineData(null, false, CheckStatus.NotEvaluated)]
    [InlineData("2026-11-29", true, CheckStatus.NotEvaluated)]
    public async Task RequiredParameterFailureKeepsSourceAndDate(string? date, bool missing, CheckStatus expected)
    {
        var fixture = await Fixture(PhysicalPdf("<< /Linearized 1 >>", ""), date, missing);
        Assert.Equal(expected, Assert.Single((await Run(fixture)).Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("legacy")]
    [InlineData("parse")]
    [InlineData("encrypted")]
    [InlineData("no-pages")]
    [InlineData("unknown-path")]
    public async Task RequiredParameterFailureKeepsCaptureAndProcessing(string scenario)
    {
        var fixture = await Fixture(Build("plain"));
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.pdf");
        var basics = new PdfInspectionResult("1.4", scenario == "encrypted", false, true, true, [], false, [],
            PageCount: scenario == "no-pages" ? 0 : 1, ParseError: scenario == "parse" ? "opaque" : null);
        var facts = new PackagePdfFacts(basics, [], [], true, true,
            contentProcessing: scenario == "legacy" ? PdfContentProcessingStatus.Unknown : PdfContentProcessingStatus.Processed,
            linearization: PdfLinearizationStatus.MissingRequiredParameter);
        var run = new FdaPdfLinearizationRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(scenario == "unknown-path" ? "0001/other.pdf" : file.LogicalPath, facts,
            scenario == "hash" ? new string('0', 64) : file.Sha256), 1);
        Assert.Equal(CheckStatus.NotEvaluated, run.Finish(false)!.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequiredParameterFailureRetainsIndependentFindingAndAllowance(bool knownFirst)
    {
        var fixture = await Fixture(PhysicalPdf("<< /Linearized 1 >>", ""), secondPdf: true);
        var documents = (await Run(fixture)).Documents.OrderBy(item => item.LogicalPath, StringComparer.Ordinal).ToArray();
        var known = documents[0]; var old = documents[1];
        var unknown = old with { Facts = new PackagePdfFacts(old.Facts!.Basics, [], [], true, true,
            contentProcessing: PdfContentProcessingStatus.Processed, linearization: PdfLinearizationStatus.DeclaredUnverified) };
        foreach (var remaining in new[] { 0, 1 })
        {
            var run = new FdaPdfLinearizationRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            foreach (var document in knownFirst ? new[] { known, unknown } : new[] { unknown, known }) run.Observe(document, remaining - run.FindingCount);
            var check = run.Finish(true)!;
            Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, check.Status);
            Assert.Equal(remaining, check.Findings.Count);
            if (remaining == 1) Assert.Equal(known.LogicalPath, Assert.Single(check.Findings).Location.LogicalPath);
        }
    }

    [Fact]
    public async Task RequiredParameterFailureSurvivesCancellationAndRemainsPartial()
    {
        var fixture = await Fixture(PhysicalPdf("<< /Linearized 1 >>", ""));
        var document = Assert.Single((await Run(fixture)).Documents);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var run = new FdaPdfLinearizationRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => run.Observe(document, 1));
        Assert.Equal("Missing required linearization parameter", Assert.Single(retained!.Findings).Actual);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("(1)")]
    [InlineData("<31>")]
    [InlineData("[1]")]
    [InlineData("/One")]
    [InlineData("<< /Value 1 >>")]
    public async Task NonNumericLinearizedDeclarationFailsNecessaryCondition(string value)
    {
        var result = await Run(await Fixture(PhysicalPdf("<< /Linearized " + value + " >>", "")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal(PdfLinearizationStatus.NonNumericDeclaration, facts.Linearization);
        var finding = Assert.Single(check.Findings);
        Assert.Equal("Non-numeric Linearized declaration", finding.Actual);
        Assert.Equal("pdf-first-object/Linearized", finding.Location.FieldPath);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("1.0")]
    [InlineData("1.1")]
    [InlineData("2")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("3 0 R")]
    [InlineData("1 /L 1")]
    public async Task NumericVersionsReferencesAndFileLengthsRemainUnqualified(string value)
    {
        var rest = " /H [1 1] /O 4 /E 1 /N 1 /T 1" + (value.Contains("/L", StringComparison.Ordinal) ? "" : " /L 1");
        var result = await Run(await Fixture(PhysicalPdf("<< /Linearized " + value + rest + " >>", "")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.Equal(PdfLinearizationStatus.DeclaredUnverified, facts.Linearization);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("<< /Linear#69zed false >>", PdfLinearizationStatus.NonNumericDeclaration)]
    [InlineData("<< /Linearized [1 2] >>", PdfLinearizationStatus.NonNumericDeclaration)]
    [InlineData("<< /Linearized << /Linearized 1 >> >>", PdfLinearizationStatus.NonNumericDeclaration)]
    [InlineData("<< /Linearized false /L 100 /Other /Name >>", PdfLinearizationStatus.NonNumericDeclaration)]
    [InlineData("<< /Other << /Linearized 1 >> /Linearized false >>", PdfLinearizationStatus.NonNumericDeclaration)]
    [InlineData("<< /Linearized % declaration\n false >>", PdfLinearizationStatus.NonNumericDeclaration)]
    [InlineData("<< /Linearized 1 /Other null >>", PdfLinearizationStatus.MissingRequiredParameter)]
    [InlineData("<< /Linearized 1 /Other (false) >>", PdfLinearizationStatus.MissingRequiredParameter)]
    [InlineData("<< /Other << /Linearized false >> >>", PdfLinearizationStatus.MissingFirstObjectDeclaration)]
    [InlineData("<< /Note (/Linearized false) >>", PdfLinearizationStatus.MissingFirstObjectDeclaration)]
    public void DeclarationTypeUsesParsedDirectDictionaryValue(string first, PdfLinearizationStatus expected)
    {
        using var stream = new MemoryStream(PhysicalPdf(first, "% /Linearized false\n")); stream.Position = 7;
        Assert.Equal(expected, PdfPigPackageLinearizationReader.Read(stream, new(), CancellationToken.None));
        Assert.Equal(7, stream.Position);
    }

    [Theory]
    [InlineData(1023, PdfLinearizationStatus.NonNumericDeclaration)]
    [InlineData(1024, PdfLinearizationStatus.Unknown)]
    [InlineData(1025, PdfLinearizationStatus.Unknown)]
    public void NonNumericDeclarationRequiresCompleteFirstObjectWindow(int delimiterOffset, PdfLinearizationStatus expected)
    {
        const string first = "<< /Linearized false >>";
        var end = Encoding.ASCII.GetString(PhysicalPdf(first, "")).IndexOf("endobj", StringComparison.Ordinal) + 6;
        using var stream = new MemoryStream(PhysicalPdf(first, "%" + new string('x', delimiterOffset - end - 2) + "\n"));
        Assert.Equal(expected, PdfPigPackageLinearizationReader.Read(stream, new(), CancellationToken.None));
    }

    [Theory]
    [InlineData(8, PdfLinearizationStatus.Unknown)]
    [InlineData(9, PdfLinearizationStatus.NonNumericDeclaration)]
    public void NonNumericDeclarationKeepsWorkLimitAndCancellation(int work, PdfLinearizationStatus expected)
    {
        using var stream = new MemoryStream(PhysicalPdf("<< /Linearized false >>", "")); stream.Position = 7;
        Assert.Equal(expected, PdfPigPackageLinearizationReader.Read(stream, new() { MaxPdfObjects = work }, CancellationToken.None));
        Assert.Equal(7, stream.Position);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => PdfPigPackageLinearizationReader.Read(stream, new(), cancellation.Token));
    }

    [Theory]
    [InlineData("%PDF-1.4\n1 0 obj << /Linearized [false endobj\n")]
    [InlineData("%PDF-1.4\n1 0 obj << /Linearized false >> endobj")]
    [InlineData("%PDF-1.4\n1 0 obj << /Linearized false >> endobject\n")]
    [InlineData("%PDF-1.4\n1 0 obj << /Linearized false >> stream\nendstream endobj\n")]
    public void IncompleteNonNumericDeclarationsCannotAuthorizeFacts(string bytes)
    {
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes(bytes));
        Assert.Equal(PdfLinearizationStatus.Unknown, PdfPigPackageLinearizationReader.Read(stream, new(), CancellationToken.None));
    }

    [Theory]
    [InlineData("<< /Linearized 1 /Linearized false >>")]
    [InlineData("<< /Linearized false /Linearized 1 >>")]
    [InlineData("<< /Linearized false /Linear#69zed null >>")]
    [InlineData("<< /Linearized null /Linearized null >>")]
    [InlineData("<< /Other 1 /Other 2 /Linearized false >>")]
    [InlineData("<< /Other 2 0 R /Linearized false >>")]
    [InlineData("<< /Linearized false /Other >>")]
    public void ConflictingDeclarationsDoNotAuthorizeNonNumericFailure(string first)
    {
        using var stream = new MemoryStream(PhysicalPdf(first, ""));
        Assert.DoesNotContain(PdfPigPackageLinearizationReader.Read(stream, new(), CancellationToken.None),
            new[] { PdfLinearizationStatus.NonNumericDeclaration, PdfLinearizationStatus.MissingFirstObjectDeclaration,
                PdfLinearizationStatus.NonDictionaryFirstObject });
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("legacy")]
    [InlineData("parse")]
    [InlineData("encrypted")]
    [InlineData("no-pages")]
    [InlineData("unknown-path")]
    public async Task NonNumericDeclarationKeepsCaptureAndProcessingPrerequisites(string scenario)
    {
        var fixture = await Fixture(Build("plain"));
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.pdf");
        var basics = new PdfInspectionResult("1.4", scenario == "encrypted", false, true, true, [], false, [],
            PageCount: scenario == "no-pages" ? 0 : 1, ParseError: scenario == "parse" ? "opaque" : null);
        var facts = new PackagePdfFacts(basics, [], [], true, true,
            contentProcessing: scenario == "legacy" ? PdfContentProcessingStatus.Unknown : PdfContentProcessingStatus.Processed,
            linearization: PdfLinearizationStatus.NonNumericDeclaration);
        var run = new FdaPdfLinearizationRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(scenario == "unknown-path" ? "0001/other.pdf" : file.LogicalPath, facts,
            scenario == "hash" ? new string('0', 64) : file.Sha256), 1);
        var check = run.Finish(false)!;
        Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("2013-04-29", false, CheckStatus.NotApplicable)]
    [InlineData("2013-04-30", false, CheckStatus.Fail)]
    [InlineData(null, false, CheckStatus.NotEvaluated)]
    [InlineData("2026-11-29", true, CheckStatus.NotEvaluated)]
    public async Task NonNumericDeclarationKeepsSourceAndDate(string? date, bool missing, CheckStatus expected)
    {
        var fixture = await Fixture(PhysicalPdf("<< /Linearized false >>", ""), date, missing);
        var check = Assert.Single((await Run(fixture)).Checks, item => item.RuleId == RuleId);
        Assert.Equal(expected, check.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnknownDeclarationDoesNotHideIndependentNonNumericFailure(bool knownFirst)
    {
        var fixture = await Fixture(PhysicalPdf("<< /Linearized false >>", ""), secondPdf: true);
        var documents = (await Run(fixture)).Documents.OrderBy(item => item.LogicalPath, StringComparer.Ordinal).ToArray();
        var known = documents[0];
        var old = documents[1];
        var unknown = old with { Facts = new PackagePdfFacts(old.Facts!.Basics, [], [], true, true,
            contentProcessing: PdfContentProcessingStatus.Processed, linearization: PdfLinearizationStatus.DeclaredUnverified) };
        foreach (var remaining in new[] { 0, 1 })
        {
            var run = new FdaPdfLinearizationRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            foreach (var document in knownFirst ? new[] { known, unknown } : new[] { unknown, known })
                run.Observe(document, remaining - run.FindingCount);
            var check = run.Finish(true)!;
            Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, check.Status);
            Assert.Equal(remaining, check.Findings.Count);
            if (remaining == 1) Assert.Equal(known.LogicalPath, Assert.Single(check.Findings).Location.LogicalPath);
        }
    }

    [Fact]
    public async Task NonNumericFailureSurvivesProgressCancellationAndReportStaysPartial()
    {
        var fixture = await Fixture(PhysicalPdf("<< /Linearized false >>", ""));
        var document = Assert.Single((await Run(fixture)).Documents);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var run = new FdaPdfLinearizationRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => run.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status);
        Assert.Equal("Non-numeric Linearized declaration", Assert.Single(retained.Findings).Actual);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("42")]
    [InlineData("(ordinary)")]
    [InlineData("[1 2 3]")]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("null")]
    [InlineData("/Linearized")]
    [InlineData("<4C696E656172697A6564>")]
    [InlineData("[]")]
    [InlineData("[<< /Linearized 1 >>]")]
    [InlineData("1.25")]
    [InlineData("-42")]
    public async Task CompleteNonDictionaryFirstObjectCannotBeLinearized(string first)
    {
        var result = await Run(await Fixture(PhysicalPdf(first, "")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.Equal(PdfLinearizationStatus.NonDictionaryFirstObject, facts.Linearization);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal("Non-dictionary first object", Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData(1023, PdfLinearizationStatus.NonDictionaryFirstObject)]
    [InlineData(1024, PdfLinearizationStatus.Unknown)]
    [InlineData(1025, PdfLinearizationStatus.Unknown)]
    public void NonDictionaryEndRequiresDelimiterWithinWindow(int delimiterOffset, PdfLinearizationStatus expected)
    {
        var plain = PhysicalPdf("42", "");
        var end = Encoding.ASCII.GetString(plain).IndexOf("endobj", StringComparison.Ordinal) + 6;
        var bytes = PhysicalPdf("42", "%" + new string('x', delimiterOffset - end - 2) + "\n");
        Assert.Equal(delimiterOffset, Encoding.ASCII.GetString(bytes).IndexOf("endobj", StringComparison.Ordinal) + 6);
        using var stream = new MemoryStream(bytes); stream.Position = 7;
        Assert.Equal(expected, PdfPigPackageLinearizationReader.Read(stream, new(), CancellationToken.None));
        Assert.Equal(7, stream.Position);
    }

    [Theory]
    [InlineData("%PDF-1.4\n1 0 obj [1 2 endobj\n")]
    [InlineData("%PDF-1.4\n1 0 obj (unfinished endobj\n")]
    [InlineData("%PDF-1.4\n1 0 obj 42 endobj")]
    [InlineData("%PDF-1.4\n1 0 obj 42 endobject\n")]
    [InlineData("%PDF-1.4\n1 0 obj 42 43 endobj\n")]
    [InlineData("%PDF-1.4\n1 0 obj 2 0 R endobj\n")]
    [InlineData("%PDF-1.4\n1 0 obj unknown endobj\n")]
    [InlineData("%PDF-1.4\n1 0 obj << /Length 0 >> stream\nendstream endobj\n")]
    public void IncompleteOrUnsupportedFirstObjectsRemainUnknown(string source)
    {
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes(source));
        Assert.Equal(PdfLinearizationStatus.Unknown, PdfPigPackageLinearizationReader.Read(stream, new(), CancellationToken.None));
    }

    [Fact]
    public void NonDictionaryReadHonorsWorkLimitAndCancellation()
    {
        using var stream = new MemoryStream(PhysicalPdf("42", ""));
        Assert.Equal(PdfLinearizationStatus.Unknown, PdfPigPackageLinearizationReader.Read(stream, new() { MaxPdfObjects = 1 }, CancellationToken.None));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => PdfPigPackageLinearizationReader.Read(stream, new(), cancellation.Token));
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task NonDictionaryFailureUsesSharedAllowance(int remaining, CheckStatus expected)
    {
        var fixture = await Fixture(PhysicalPdf("42", ""));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfLinearizationRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(expected, run.Finish(true)!.Status);
    }

    [Theory]
    [InlineData("plain", CheckStatus.Fail)]
    [InlineData("declared", CheckStatus.NotEvaluated)]
    [InlineData("null", CheckStatus.NotEvaluated)] // Catalog fixture contains an indirect Pages entry.
    [InlineData("escaped", CheckStatus.NotEvaluated)]
    [InlineData("string", CheckStatus.Fail)]
    [InlineData("nested", CheckStatus.Fail)]
    [InlineData("late-object", CheckStatus.Fail)]
    [InlineData("large-first", CheckStatus.NotEvaluated)]
    public async Task PhysicalFirstObjectIsNotAStringSearch(string scenario, CheckStatus expected)
    {
        var fixture = await Fixture(Build(scenario));
        var result = await Run(fixture);
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(expected, check.Status);
        if (expected == CheckStatus.Fail)
        {
            var finding = Assert.Single(check.Findings);
            Assert.Equal(ValidationSeverity.Warning, finding.Severity);
            Assert.Equal("0001/report.pdf", finding.Location.LogicalPath);
            Assert.Contains("future submissions", finding.RecommendedAction);
        }
        else Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("2013-04-29", CheckStatus.NotApplicable)]
    [InlineData("2013-04-30", CheckStatus.Fail)]
    [InlineData(null, CheckStatus.NotEvaluated)]
    public async Task EffectiveDateIsExplicit(string? date, CheckStatus expected)
    {
        var fixture = await Fixture(Build("plain"), date);
        Assert.Equal(expected, Assert.Single((await Run(fixture)).Checks, item => item.RuleId == RuleId).Status);
    }

    [Fact]
    public async Task MissingArchivedCriteriaCannotAuthorizeFailure()
    {
        var fixture = await Fixture(Build("plain"), missingSource: true);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single((await Run(fixture)).Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(false, CheckStatus.NotApplicable)]
    [InlineData(true, CheckStatus.NotEvaluated)]
    public async Task NoPdfAndUnreadablePdfAreDifferent(bool broken, CheckStatus expected)
    {
        var fixture = await Fixture(broken ? "not a pdf"u8.ToArray() : null);
        Assert.Equal(expected, Assert.Single((await Run(fixture)).Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("plain", PdfLinearizationStatus.MissingFirstObjectDeclaration)]
    [InlineData("declared", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("null", PdfLinearizationStatus.Unknown)] // Direct-entry qualification rejects the Catalog's Pages reference.
    [InlineData("escaped", PdfLinearizationStatus.DeclaredUnverified)]
    [InlineData("string", PdfLinearizationStatus.MissingFirstObjectDeclaration)]
    [InlineData("nested", PdfLinearizationStatus.MissingFirstObjectDeclaration)]
    [InlineData("large-first", PdfLinearizationStatus.Unknown)]
    public void AdapterRetainsMissingDeclaredAndUnknownStates(string scenario, PdfLinearizationStatus expected)
    {
        using var stream = new MemoryStream(Build(scenario));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.Equal(expected, facts.Linearization);
    }

    [Theory]
    [InlineData("<< /Linearized 1 >>", "% comment\n", PdfLinearizationStatus.MissingRequiredParameter)]
    [InlineData("<< /Note (ordinary) >>", "% /Linearized 1\n", PdfLinearizationStatus.MissingFirstObjectDeclaration)]
    [InlineData("<< /Other << /Linearized 1 >> >>", "", PdfLinearizationStatus.MissingFirstObjectDeclaration)]
    [InlineData("42", "", PdfLinearizationStatus.NonDictionaryFirstObject)]
    [InlineData("<< /Length 0 >>\nstream\n\nendstream", "", PdfLinearizationStatus.Unknown)]
    public void PhysicalFirstObjectIsIndependentOfCatalogAndComments(string first, string comments, PdfLinearizationStatus expected)
    {
        using var stream = new MemoryStream(PhysicalPdf(first, comments));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(expected, facts.Linearization);
    }

    [Theory]
    [InlineData(1023, PdfLinearizationStatus.MissingFirstObjectDeclaration)]
    [InlineData(1024, PdfLinearizationStatus.Unknown)]
    [InlineData(1025, PdfLinearizationStatus.Unknown)]
    public void EndObjectRequiresRealDelimiterInsideReadWindow(int delimiterOffset, PdfLinearizationStatus expected)
    {
        const string first = "<< /Ordinary true >>";
        var plain = PhysicalPdf(first, "");
        var end = Encoding.ASCII.GetString(plain).IndexOf("endobj", StringComparison.Ordinal) + 6;
        var comments = "%" + new string('x', delimiterOffset - end - 2) + "\n";
        var bytes = PhysicalPdf(first, comments);
        Assert.Equal(delimiterOffset, Encoding.ASCII.GetString(bytes).IndexOf("endobj", StringComparison.Ordinal) + 6);
        using var stream = new MemoryStream(bytes);
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(expected, facts.Linearization);
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("legacy")]
    [InlineData("parse")]
    [InlineData("encrypted")]
    [InlineData("declared")]
    [InlineData("unknown")]
    [InlineData("missing-facts")]
    public async Task UnqualifiedFactsCannotAuthorizeMissingDeclaration(string scenario)
    {
        var fixture = await Fixture(Build("plain"));
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.pdf");
        var basics = new PdfInspectionResult("1.4", scenario == "encrypted", false, true, true, [], false, [], PageCount: 1, ParseError: scenario == "parse" ? "opaque" : null);
        var facts = new PackagePdfFacts(basics, [], [], true, true, contentProcessing: scenario == "legacy" ? PdfContentProcessingStatus.Unknown : PdfContentProcessingStatus.Processed,
            linearization: scenario == "declared" ? PdfLinearizationStatus.DeclaredUnverified : scenario == "unknown" ? PdfLinearizationStatus.Unknown : PdfLinearizationStatus.MissingFirstObjectDeclaration);
        var run = new FdaPdfLinearizationRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(file.LogicalPath, scenario == "missing-facts" ? null : facts, scenario == "hash" ? new string('0', 64) : file.Sha256), 10);
        var check = run.Finish(false)!;
        Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task ExactFindingAllowanceAndInterruptedFinish(int remaining, CheckStatus expected)
    {
        var fixture = await Fixture(Build("plain")); var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfLinearizationRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(expected, run.Finish(true)!.Status); Assert.Equal(remaining, run.FindingCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationPreservesUnknownOrKnownFailure(bool afterFailure)
    {
        var fixture = await Fixture(Build("plain")); var document = Assert.Single((await Run(fixture)).Documents);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            var run = new FdaPdfLinearizationRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
                result => { retained = result; if (!afterFailure || result.Status == CheckStatus.Fail) cancellation.Cancel(); });
            run.Observe(document, 10);
        });
        Assert.Equal(afterFailure ? CheckStatus.Fail : CheckStatus.NotEvaluated, retained!.Status);
    }

    [Theory]
    [InlineData("plain", CheckStatus.Fail)]
    [InlineData("declared", CheckStatus.NotEvaluated)]
    public async Task ReportPreservesPartialBoundary(string scenario, CheckStatus expected)
    {
        var fixture = await Fixture(Build(scenario));
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(expected, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public async Task SharedBudgetRetainsLinearizationFailure(int limit)
    {
        var fixture = await Fixture(Build("plain"), limits: new() { MaxXmlFindings = limit });
        var result = await Run(fixture);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        Assert.True(result.Checks.Sum(item => item.Findings.Count) <= limit);
        Assert.Contains(result.Checks.SelectMany(item => item.Findings), item => item.Code == "PDF_INSPECTION_LIMIT");
    }

    [Fact]
    public async Task KnownFailureSurvivesLaterInspectorLimit()
    {
        var fixture = await Fixture(Build("plain"), secondPdf: true);
        var result = await new PackagePdfValidator(new LaterLimitInspector(), standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        Assert.Contains(result.Checks.SelectMany(item => item.Findings), item => item.Code == "PDF_INSPECTION_LIMIT");
    }

    private sealed class LaterLimitInspector : IPackagePdfInspector
    {
        private int _count;
        public string EngineVersion => "later-limit-linearization-fixture";
        public PackagePdfFacts Inspect(Stream stream, string logicalPath, PackageReadLimits limits, CancellationToken cancellationToken)
        {
            if (_count++ > 0) throw new PdfInspectionLimitException("Later document resource limit.");
            return new PdfPigPackageInspector().Inspect(stream, logicalPath, limits, cancellationToken);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TerminalReadFailureSurvivesPositionRestoreFailure(bool inputChanged)
    {
        Exception primary = inputChanged ? new PackageInputChangedException("linearization-fixture") : new OperationCanceledException("Injected cancellation.");
        using var stream = new ReadFailureStream(PhysicalPdf("42", ""), primary, failRestore: true);
        var actual = Record.Exception(() => PdfPigPackageLinearizationReader.Read(stream, new(), CancellationToken.None));
        Assert.Same(primary, actual);
        Assert.True(stream.RestoreAttempted);
    }

    [Fact]
    public void AdapterDoesNotReclassifyChangedInputAsUnavailablePdf()
    {
        var primary = new PackageInputChangedException("linearization-fixture");
        using var stream = new ReadFailureStream(PhysicalPdf("42", ""), primary, failRestore: false);
        Assert.Same(primary, Record.Exception(() => new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AdapterRetainsInputChangeFromPositionOrSeek(bool seek)
    {
        var primary = new PackageInputChangedException("linearization-position-fixture");
        using var stream = new PositionFailureStream(PhysicalPdf("42", ""), primary, seek);
        Assert.Same(primary, Record.Exception(() => new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None)));
        Assert.True(stream.FailureObserved);
    }

    private sealed class PositionFailureStream(byte[] bytes, PackageInputChangedException failure, bool seek) : MemoryStream(bytes, false)
    {
        public bool FailureObserved { get; private set; }
        public override long Position
        {
            get => base.Position;
            set { if (!seek) { FailureObserved = true; throw failure; } base.Position = value; }
        }
        public override long Seek(long offset, SeekOrigin origin)
        {
            if (seek) { FailureObserved = true; throw failure; }
            return base.Seek(offset, origin);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OrdinaryReadFailureRemainsUnknownEvenWhenRestoreFails(bool failRestore)
    {
        using var stream = new ReadFailureStream(PhysicalPdf("42", ""), new IOException("Injected unavailable input."), failRestore);
        Assert.Equal(PdfLinearizationStatus.Unknown, PdfPigPackageLinearizationReader.Read(stream, new(), CancellationToken.None));
        Assert.True(stream.RestoreAttempted);
        if (!failRestore) Assert.Equal(7, stream.Position);
    }

    [Fact]
    public void SuccessfulReadWithFailedRestoreDoesNotAuthorizeFinding()
    {
        using var stream = new ReadFailureStream(PhysicalPdf("42", ""), null, failRestore: true);
        Assert.Equal(PdfLinearizationStatus.Unknown, PdfPigPackageLinearizationReader.Read(stream, new(), CancellationToken.None));
        Assert.True(stream.RestoreAttempted);
    }

    [Fact]
    public void CancellationAccompanyingIoFailureStillPropagates()
    {
        using var cancellation = new CancellationTokenSource();
        using var stream = new ReadFailureStream(PhysicalPdf("42", ""), new IOException("Injected unavailable input."), failRestore: true)
        { BeforeRead = cancellation.Cancel };
        Assert.ThrowsAny<OperationCanceledException>(() => PdfPigPackageLinearizationReader.Read(stream, new(), cancellation.Token));
        Assert.True(stream.RestoreAttempted);
    }

    private sealed class ReadFailureStream : MemoryStream
    {
        private readonly Exception? _primary;
        private readonly bool _failRestore;
        private bool _readAttempted;
        public ReadFailureStream(byte[] bytes, Exception? primary, bool failRestore) : base(bytes, false)
        {
            _primary = primary; _failRestore = failRestore; base.Position = 7;
        }
        public bool RestoreAttempted { get; private set; }
        public Action? BeforeRead { get; init; }
        public override long Position
        {
            get => base.Position;
            set
            {
                if (_readAttempted && value == 7)
                {
                    RestoreAttempted = true;
                    if (_failRestore) throw new IOException("Injected position restore failure.");
                }
                base.Position = value;
            }
        }
        private void CheckRead()
        {
            _readAttempted = true;
            BeforeRead?.Invoke();
            if (_primary is not null) throw _primary;
        }
        public override int Read(Span<byte> buffer) { CheckRead(); return base.Read(buffer); }
        public override int Read(byte[] buffer, int offset, int count) { CheckRead(); return base.Read(buffer, offset, count); }
        public override int ReadByte() { CheckRead(); return base.ReadByte(); }
    }

    // The unreferenced physical first object is deliberately not the catalog.
    private static byte[] PhysicalPdf(string first, string comments)
    {
        var objects = new[] { first, "<< /Type /Catalog /Pages 3 0 R >>", "<< /Type /Pages /Kids [4 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 3 0 R /MediaBox [0 0 612 792] /Resources << >> >>" };
        var text = new StringBuilder("%PDF-1.4\n" + comments); var offsets = new List<int>();
        for (var index = 0; index < objects.Length; index++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(text.ToString()));
            text.Append(index + 1).Append(" 0 obj\n").Append(objects[index]).Append("\nendobj\n");
        }
        var xref = Encoding.ASCII.GetByteCount(text.ToString());
        text.Append("xref\n0 ").Append(objects.Length + 1).Append("\n0000000000 65535 f \n");
        foreach (var offset in offsets) text.Append(offset.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        text.Append("trailer\n<< /Size ").Append(objects.Length + 1).Append(" /Root 2 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    private static byte[] Build(string scenario)
    {
        var catalog = scenario switch
        {
            "declared" => "/Linearized 1", "null" => "/Linearized null", "escaped" => "/Linear#69zed 1",
            "string" => "/Note (Contains /Linearized 1 text)", "nested" => "/Other << /Linearized 1 >>",
            "large-first" => "/Note (" + new string('x', 1300) + ")", _ => ""
        };
        return PdfPigPackageInspectorTests.Build("/Dest [3 0 R /Fit]", catalog,
            scenario == "late-object" ? "<< /Linearized 1 >>" : "<< /Unused true >>");
    }
    private static Task<PackagePdfInspection> Run(FixtureData fixture) => new PackagePdfValidator(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files);
    private sealed record FixtureData(PackageDeliveryInput Input, PackageFileInspection Files, PackageStandardsContext Context);
    private static async Task<FixtureData> Fixture(byte[]? pdf, string? date = "2026-11-25", bool missingSource = false, PackageReadLimits? limits = null, bool secondPdf = false)
    {
        var snapshot = await new StandardsSnapshotService(new InMemoryStandardsSnapshotStore(), new FdaEctd322StandardsProfileProvider()).CaptureAsync("us-fda-ectd-3.2.2");
        if (missingSource)
        {
            const string hash = "2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c";
            snapshot = StandardsProfileSnapshot.Create(snapshot.Descriptor with { Provenance = snapshot.Descriptor.Provenance.Where(item => item.Sha256 != hash).ToArray() }, snapshot.Resources.Where(item => item.Sha256 != hash), snapshot.AcquiredUtc);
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
        public string SourceId => "fda5040";
        public PackageSourceKind SourceKind => PackageSourceKind.Directory;
        public PackageInputManifest Manifest { get; }
        public string? ArchiveSha256 => null;
        public string InputDigest => Manifest.Digest;
        public PackageReadLimits Limits { get; }
        public Stream OpenRead(string path) => new MemoryStream(_files[path], false);
        public Task VerifyUnchangedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
