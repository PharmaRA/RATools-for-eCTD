using System.Security.Cryptography;
using System.Text;
using RATools.Application.PackageValidation;
using RATools.Application.Publishing.Validation.Pdf;
using RATools.Application.Standards;
using RATools.Domain.PackageValidation;
using RATools.Domain.Standards;
using RATools.Infrastructure.PackageValidation;
using RATools.Infrastructure.Persistence.InMemory;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Exceptions;

namespace RATools.Tests.PackageValidation;

public sealed class FdaPdfContentProcessingRuleTests
{
    private const string RuleId = "FDA47-3102";

    [Theory]
    [InlineData("renamed-valid", CheckStatus.Pass)]
    [InlineData("renamed-broken", CheckStatus.Fail)]
    [InlineData("renamed-text", CheckStatus.NotApplicable)]
    public async Task PdfContentIsDiscoveredWithoutPdfExtension(string scenario, CheckStatus expected)
    {
        var fixture = await Fixture(scenario);
        var result = await new PackagePdfValidator(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(expected, check.Status);
        if (scenario == "renamed-text") Assert.Empty(result.Documents);
        else
        {
            var document = Assert.Single(result.Documents);
            Assert.Equal("0001/report.bin", document.LogicalPath);
            Assert.Equal(fixture.Input.Packages.Target.Manifest.Files.Single(file => file.LogicalPath == document.LogicalPath).Sha256,
                document.CapturedSha256);
            Assert.Equal(expected == CheckStatus.Fail ? PdfContentProcessingStatus.InvalidContent : PdfContentProcessingStatus.Processed,
                document.Facts!.ContentProcessing);
        }
    }

    [Theory]
    [InlineData("%PDF-1.0\n", true)]
    [InlineData("%PDF-1.7\r", true)]
    [InlineData("%PDF-1.4\r\n", true)]
    [InlineData("%PDF-1.4", false)]
    [InlineData("%PDF-1.4x", false)]
    [InlineData("%PDF-1.8\n", false)]
    [InlineData("%PDF-2.0\n", false)]
    [InlineData(" %PDF-1.4\n", false)]
    [InlineData("%pdf-1.4\n", false)]
    public async Task HeaderDiscoveryRequiresAnExactBoundedFirstLine(string header, bool expected)
    {
        var fixture = await Fixture("renamed-broken", renamedBytes: Encoding.ASCII.GetBytes(header));
        var inspector = new CountingInspector();
        var result = await new PackagePdfValidator(inspector, standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files);
        Assert.Equal(expected ? 1 : 0, inspector.Calls);
        Assert.Equal(expected ? CheckStatus.Fail : CheckStatus.NotApplicable, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        if (expected) Assert.True(Assert.Single(result.Documents).HasPdfHeader);
    }

    [Theory]
    [InlineData(true, true, CheckStatus.Fail)]
    [InlineData(false, true, CheckStatus.NotEvaluated)]
    [InlineData(true, false, CheckStatus.NotEvaluated)]
    public async Task RenamedContentRequiresIndependentHeaderAndCaptureFacts(bool header, bool hash, CheckStatus expected)
    {
        var fixture = await Fixture("renamed-broken");
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.bin");
        var document = new PackagePdfDocument(file.LogicalPath, FailureFacts(PdfContentProcessingStatus.InvalidContent),
            hash ? file.Sha256 : new string('f', 64), header);
        var result = Direct(fixture, [document])!;
        Assert.Equal(expected, result.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, result.Findings.Count);
    }

    [Theory]
    [InlineData("short-read", CheckStatus.NotEvaluated)]
    [InlineData("io", CheckStatus.NotEvaluated)]
    [InlineData("unseekable", CheckStatus.NotEvaluated)]
    [InlineData("input-change", CheckStatus.NotEvaluated)]
    [InlineData("cancel-return", CheckStatus.NotEvaluated)]
    [InlineData("cancel-io", CheckStatus.NotEvaluated)]
    public async Task HeaderDiscoveryPreservesReadAndTerminalBoundaries(string scenario, CheckStatus expected)
    {
        var fixture = await Fixture("renamed-valid");
        var capture = (Capture)fixture.Input.Packages.Target;
        using var cancellation = new CancellationTokenSource();
        capture.ProbeStream = bytes => new ProbeStream(bytes, scenario, cancellation);
        var validator = new PackagePdfValidator(new PdfPigPackageInspector(), standards: fixture.Context);
        if (scenario == "input-change")
            await Assert.ThrowsAsync<PackageInputChangedException>(() => validator.InspectAsync(fixture.Input, fixture.Files));
        else if (scenario.StartsWith("cancel-", StringComparison.Ordinal))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => validator.InspectAsync(fixture.Input, fixture.Files, cancellation.Token));
        else
        {
            var result = await validator.InspectAsync(fixture.Input, fixture.Files);
            var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
            Assert.True(expected == check.Status, string.Join("; ", result.Documents.Select(document =>
                $"header={document.HasPdfHeader}, processing={document.Facts?.ContentProcessing}, error={document.Facts?.Basics.ParseError}")));
            Assert.Empty(Assert.Single(result.Checks, item => item.RuleId == RuleId).Findings);
            if (scenario == "short-read")
            {
                var document = Assert.Single(result.Documents);
                Assert.True(document.HasPdfHeader);
                Assert.Equal(PdfContentProcessingStatus.Unknown, document.Facts!.ContentProcessing);
                Assert.NotNull(document.Facts.Basics.ParseError);
            }
        }
    }

    [Fact]
    public async Task HeaderDiscoveryAccumulatesShortReadsBeforeRewindingForInspector()
    {
        var fixture = await Fixture("renamed-valid");
        var capture = (Capture)fixture.Input.Packages.Target;
        using var cancellation = new CancellationTokenSource();
        ProbeStream? stream = null;
        capture.ProbeStream = bytes => stream = new ProbeStream(bytes, "short-read", cancellation);
        var inspector = new CountingInspector();
        var result = await new PackagePdfValidator(inspector, standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files);
        Assert.Equal(9, stream!.Reads);
        Assert.Equal(1, inspector.Calls);
        Assert.True(Assert.Single(result.Documents).HasPdfHeader);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("renamed-valid", CheckStatus.NotEvaluated)]
    [InlineData("renamed-broken", CheckStatus.Fail)]
    public async Task RenamedPdfReportPreservesFailuresAndPartialCoverage(string scenario, CheckStatus expected)
    {
        var fixture = await Fixture(scenario);
        var result = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.True(Assert.Single(result.Pdf.Documents).HasPdfHeader);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(expected, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Fact]
    public async Task HeaderDiscoveryFailureDoesNotHideAnAlreadyKnownPdfFailure()
    {
        var fixture = await Fixture("renamed-mixed");
        var capture = (Capture)fixture.Input.Packages.Target;
        capture.ProbeStream = _ => throw new IOException("Unavailable candidate.");
        var result = await new PackagePdfValidator(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        Assert.Equal("0001/known.pdf", Assert.Single(Assert.Single(result.Checks, item => item.RuleId == RuleId).Findings).Location.LogicalPath);
    }

    [Fact]
    public async Task HeaderDiscoveryStillVerifiesCapturedInputAfterInspection()
    {
        var fixture = await Fixture("renamed-valid");
        var capture = (Capture)fixture.Input.Packages.Target;
        var verifications = 0;
        capture.Verify = () => { if (++verifications == 2) throw new PackageInputChangedException("Changed captured bytes."); };
        await Assert.ThrowsAsync<PackageInputChangedException>(() => new PackagePdfValidator(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, fixture.Files));
        Assert.Equal(2, verifications);
    }

    [Fact]
    public async Task HeaderDiscoveryReadBudgetCannotPublishIncompleteEvidence()
    {
        var fixture = await Fixture("renamed-valid");
        var capture = (Capture)fixture.Input.Packages.Target;
        using var cancellation = new CancellationTokenSource();
        capture.ProbeStream = bytes => new ProbeStream(bytes, "limit", cancellation);
        var result = await new PackagePdfValidator(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        Assert.Contains(result.Checks.SelectMany(item => item.Findings), finding => finding.Code == "PDF_INSPECTION_LIMIT");
        Assert.DoesNotContain(result.Documents, document => document.HasPdfHeader);
    }

    [Fact]
    public async Task HeaderDiscoveryExhaustionDoesNotClaimNoPdfExists()
    {
        var baseline = await Fixture("renamed-text");
        var limit = baseline.Input.Packages.Target.Manifest.Files.Count + baseline.Files.References.Count * 2 + 1;
        var fixture = await Fixture("renamed-text", limits: new() { MaxPdfObjects = limit });
        var inspector = new CountingInspector();
        var result = await new PackagePdfValidator(inspector, standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files);
        Assert.Equal(0, inspector.Calls);
        Assert.Contains(result.Checks.SelectMany(item => item.Findings), finding => finding.Code == "PDF_INSPECTION_LIMIT");
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    private sealed class CountingInspector : IPackagePdfInspector
    {
        public string EngineVersion => "header-discovery-fixture";
        public int Calls { get; private set; }
        public PackagePdfFacts Inspect(Stream stream, string logicalPath, PackageReadLimits limits, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal("0001/report.bin", logicalPath);
            Assert.Equal(0, stream.Position);
            Calls++;
            return FailureFacts(PdfContentProcessingStatus.InvalidContent);
        }
    }

    private sealed class ProbeStream(byte[] bytes, string scenario, CancellationTokenSource cancellation) : MemoryStream(bytes, false)
    {
        public int Reads { get; private set; }
        public override bool CanSeek => scenario != "unseekable";
        public override int Read(byte[] buffer, int offset, int count)
        {
            Reads++;
            if (scenario == "limit") throw new PdfInspectionLimitException("Header discovery work allowance.");
            if (scenario == "input-change") throw new PackageInputChangedException("Changed during header read.");
            if (scenario is "cancel-return" or "cancel-io") cancellation.Cancel();
            if (scenario is "io" or "cancel-io") throw new IOException("Unavailable header bytes.");
            return base.Read(buffer, offset, scenario == "short-read" ? Math.Min(1, count) : count);
        }
    }

    [Theory]
    [InlineData("valid", PdfContentProcessingStatus.Processed)]
    [InlineData("broken", PdfContentProcessingStatus.InvalidContent)]
    [InlineData("io", PdfContentProcessingStatus.InputUnavailable)]
    [InlineData("encrypted", PdfContentProcessingStatus.Encrypted)]
    [InlineData("depth", PdfContentProcessingStatus.ResourceLimited)]
    [InlineData("unknown", PdfContentProcessingStatus.Unknown)]
    [InlineData("wrapped-format", PdfContentProcessingStatus.Unknown)]
    public void AdapterPreservesFailureCategoryWithoutGuessingFromMessage(string scenario, PdfContentProcessingStatus expected)
    {
        using Stream stream = scenario is "valid" or "broken" ? new MemoryStream(scenario == "valid" ? PdfPigPackageInspectorTests.Build("/Dest [3 0 R /Fit]") : "not a pdf"u8.ToArray()) : new FailingStream(scenario);
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        if (scenario == "valid") { Assert.Null(facts.Basics.ParseError); Assert.Equal(1, facts.Basics.PageCount); }
        else Assert.NotNull(facts.Basics.ParseError);
        Assert.Equal(expected, facts.ContentProcessing);
    }

    [Theory]
    [InlineData("valid", CheckStatus.Pass)]
    [InlineData("broken", CheckStatus.Fail)]
    [InlineData("io", CheckStatus.NotEvaluated)]
    [InlineData("encrypted", CheckStatus.NotEvaluated)]
    [InlineData("depth", CheckStatus.NotEvaluated)]
    [InlineData("unknown", CheckStatus.NotEvaluated)]
    [InlineData("legacy-error", CheckStatus.NotEvaluated)]
    [InlineData("no-pdf", CheckStatus.NotApplicable)]
    public async Task CurrentPdfClassificationReachesTheIndependentRule(string scenario, CheckStatus expected)
    {
        var fixture = await Fixture(scenario);
        IPackagePdfInspector inspector = scenario == "legacy-error" ? new FixedInspector("legacy") : new PdfPigPackageInspector();
        var result = await new PackagePdfValidator(inspector, standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(expected, check.Status);
        if (expected == CheckStatus.Fail)
        {
            var finding = Assert.Single(check.Findings);
            Assert.Equal(ValidationSeverity.Warning, finding.Severity);
            Assert.Equal("0001/report.pdf", finding.Location.LogicalPath);
        }
        else Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData(PdfContentProcessingStatus.InvalidContent, true, CheckStatus.Fail)]
    [InlineData(PdfContentProcessingStatus.InvalidContent, false, CheckStatus.NotEvaluated)]
    [InlineData(PdfContentProcessingStatus.Unknown, true, CheckStatus.NotEvaluated)]
    [InlineData(PdfContentProcessingStatus.Encrypted, true, CheckStatus.NotEvaluated)]
    public async Task FrozenCategoriesRequireExactCaptureBinding(PdfContentProcessingStatus status, bool matchingHash, CheckStatus expected)
    {
        var fixture = await Fixture("broken");
        var file = Assert.Single(fixture.Input.Packages.Target.Manifest.Files, item => item.LogicalPath.EndsWith("report.pdf", StringComparison.Ordinal));
        var facts = FailureFacts(status);
        var result = Direct(fixture, [new(file.LogicalPath, facts, matchingHash ? file.Sha256 : new string('0', 64))])!;
        Assert.Equal(expected, result.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, result.Findings.Count);
    }

    [Theory]
    [InlineData("2013-04-29", CheckStatus.NotApplicable)]
    [InlineData("2013-04-30", CheckStatus.Fail)]
    [InlineData(null, CheckStatus.NotEvaluated)]
    public async Task EffectiveDateIsExplicit(string? date, CheckStatus expected)
    {
        var fixture = await Fixture("broken", date);
        Assert.Equal(expected, Direct(fixture, Evidence(fixture))!.Status);
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task FindingBudgetIsExact(int remaining, CheckStatus expected)
    {
        var fixture = await Fixture("broken"); Assert.Equal(expected, Direct(fixture, Evidence(fixture), remaining)!.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationPreservesProgress(bool afterFailure)
    {
        var fixture = await Fixture("broken"); using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        Assert.ThrowsAny<OperationCanceledException>(() => Direct(fixture, Evidence(fixture), progress: check => { retained = check; if (!afterFailure || check.Status == CheckStatus.Fail) cancellation.Cancel(); }, token: cancellation.Token));
        Assert.Equal(afterFailure ? CheckStatus.Fail : CheckStatus.NotEvaluated, retained!.Status);
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("legacy")]
    [InlineData("missing")]
    [InlineData("contradictory")]
    [InlineData("missing-source")]
    public async Task UnqualifiedOrContradictoryFactsRemainUnknown(string scenario)
    {
        var fixture = await Fixture("broken", missingSource: scenario == "missing-source");
        var file = Assert.Single(fixture.Input.Packages.Target.Manifest.Files, item => item.LogicalPath.EndsWith("report.pdf", StringComparison.Ordinal));
        var facts = scenario == "legacy" ? new PackagePdfFacts(FailureFacts(PdfContentProcessingStatus.Unknown).Basics, [], [], false, false)
            : scenario == "contradictory" ? new PackagePdfFacts(new PdfInspectionResult("1.4", false, false, true, true, [], false, [], PageCount: 1), [], [], true, true, contentProcessing: PdfContentProcessingStatus.InvalidContent)
            : FailureFacts(PdfContentProcessingStatus.InvalidContent);
        var document = new PackagePdfDocument(file.LogicalPath, facts, file.Sha256);
        var check = Direct(fixture, scenario == "missing" ? [] : scenario == "duplicate" ? [document, document] : [document])!;
        Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings);
    }

    [Fact]
    public async Task KnownFailureSurvivesLaterResourceLimit()
    {
        var fixture = await Fixture("two-pdf");
        var result = await new PackagePdfValidator(new FixedInspector("then-limit"), standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files);
        Assert.Contains(result.Checks.SelectMany(check => check.Findings), finding => finding.Code == "PDF_INSPECTION_LIMIT");
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal("0001/report.pdf", Assert.Single(check.Findings).Location.LogicalPath);
    }

    [Theory]
    [InlineData("valid", CheckStatus.Pass, CheckStatus.NotEvaluated)]
    [InlineData("broken", CheckStatus.Fail, CheckStatus.Fail)]
    [InlineData("no-pdf", CheckStatus.NotApplicable, CheckStatus.NotApplicable)]
    public async Task PartialReportPreservesContentProcessingBoundary(string scenario, CheckStatus raw, CheckStatus coverage)
    {
        var fixture = await Fixture(scenario);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        var result = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(raw, Assert.Single(result.Pdf.Checks, check => check.RuleId == RuleId).Status);
        Assert.Equal(coverage, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage, check => check.RuleId == RuleId).CheckStatus);
    }

    [Fact]
    public async Task PreCancelledCallPropagates()
    {
        var fixture = await Fixture("broken"); using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => Direct(fixture, Evidence(fixture), token: cancellation.Token));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task OpenFailureDoesNotHideOtherInvalidPdf(bool unavailableFirst, bool accessDenied)
    {
        var fixture = await Fixture("two-pdf");
        var capture = (Capture)fixture.Input.Packages.Target;
        var unavailable = unavailableFirst ? "0001/report.pdf" : "0001/z-other.pdf";
        var invalid = unavailableFirst ? "0001/z-other.pdf" : "0001/report.pdf";
        capture.OpenError = path => path == unavailable ? OpenFailure(accessDenied) : null;
        var result = await new PackagePdfValidator(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files);
        Assert.Collection(capture.OpenedPdfPaths, path => Assert.Equal("0001/report.pdf", path), path => Assert.Equal("0001/z-other.pdf", path));
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal(invalid, Assert.Single(check.Findings).Location.LogicalPath);
        Assert.Contains(result.Checks.SelectMany(item => item.Findings), finding => finding.Code == "PDF_INSPECTOR_FAILED" && finding.Location.LogicalPath == unavailable);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyUnavailablePdfRemainsUnknown(bool accessDenied)
    {
        var fixture = await Fixture("broken");
        var capture = (Capture)fixture.Input.Packages.Target;
        capture.OpenError = _ => OpenFailure(accessDenied);
        var result = await new PackagePdfValidator(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files);
        Assert.Equal("0001/report.pdf", Assert.Single(capture.OpenedPdfPaths));
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }

    private static Exception OpenFailure(bool accessDenied) => accessDenied
        ? new UnauthorizedAccessException("Injected unavailable PDF.") : new IOException("Injected unavailable PDF.");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpenInputChangeAlwaysPropagates(bool afterKnownFailure)
    {
        var fixture = await Fixture("two-pdf");
        var capture = (Capture)fixture.Input.Packages.Target;
        var changed = afterKnownFailure ? "0001/z-other.pdf" : "0001/report.pdf";
        capture.OpenError = path => path == changed ? new PackageInputChangedException(capture.SourceId) : null;
        await Assert.ThrowsAsync<PackageInputChangedException>(() => new PackagePdfValidator(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files));
        Assert.Equal(afterKnownFailure ? 2 : 1, capture.OpenedPdfPaths.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExternalCancellationAtOpenIsNotConvertedToUnknown(bool throwsIo)
    {
        var fixture = await Fixture("two-pdf");
        var capture = (Capture)fixture.Input.Packages.Target;
        using var cancellation = new CancellationTokenSource();
        capture.OpenError = _ => { cancellation.Cancel(); return throwsIo ? OpenFailure(false) : new OperationCanceledException(cancellation.Token); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new PackagePdfValidator(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files, cancellation.Token));
        Assert.Single(capture.OpenedPdfPaths);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task OpenTerminalFailureRetainsOnlyPreviouslyKnownContent(bool afterKnownFailure, bool timeout)
    {
        var fixture = await Fixture("two-pdf");
        var capture = (Capture)fixture.Input.Packages.Target;
        var failed = afterKnownFailure ? "0001/z-other.pdf" : "0001/report.pdf";
        capture.OpenError = path => path != failed ? null : timeout ? new OperationCanceledException("Injected local timeout.") : new PdfInspectionLimitException("Injected limit.");
        var result = await new PackagePdfValidator(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files);
        Assert.Equal(afterKnownFailure ? 2 : 1, capture.OpenedPdfPaths.Count);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(afterKnownFailure ? CheckStatus.Fail : CheckStatus.NotEvaluated, check.Status);
        Assert.Equal(afterKnownFailure ? 1 : 0, check.Findings.Count);
        Assert.Contains(result.Checks.SelectMany(item => item.Findings), finding => finding.Code == (timeout ? "PDF_INSPECTION_TIMEOUT" : "PDF_INSPECTION_LIMIT"));
    }

    [Fact]
    public async Task UnavailableOpenStillRequiresFinalCaptureVerification()
    {
        var fixture = await Fixture("two-pdf");
        var capture = (Capture)fixture.Input.Packages.Target;
        var verifications = 0;
        capture.OpenError = path => path == "0001/report.pdf" ? OpenFailure(false) : null;
        capture.Verify = () => { if (++verifications == 2) throw new PackageInputChangedException(capture.SourceId); };
        await Assert.ThrowsAsync<PackageInputChangedException>(() => new PackagePdfValidator(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files));
        Assert.Equal(2, verifications);
        Assert.Equal(2, capture.OpenedPdfPaths.Count);
    }

    [Fact]
    public async Task UnavailableOpenDoesNotPublishPartialCoverageAsPass()
    {
        var fixture = await Fixture("valid");
        var capture = (Capture)fixture.Input.Packages.Target;
        capture.OpenError = _ => OpenFailure(false);
        var result = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Pdf.Checks, item => item.RuleId == RuleId).Status);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    private sealed class FixedInspector(string scenario) : IPackagePdfInspector
    {
        private int _count;
        public string EngineVersion => "typed-boundary-fixture";
        public PackagePdfFacts Inspect(Stream stream, string logicalPath, PackageReadLimits limits, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (scenario == "then-limit" && _count++ > 0) throw new PdfInspectionLimitException("Injected resource limit after known failure.");
            return scenario == "legacy" ? new(FailureFacts(PdfContentProcessingStatus.Unknown).Basics, [], [], false, false) : FailureFacts(PdfContentProcessingStatus.InvalidContent);
        }
    }

    private static PackagePdfFacts FailureFacts(PdfContentProcessingStatus status) => new(new PdfInspectionResult(null, false, null, false, null, [], false, [], ParseError: "opaque failure"), [], [], false, false, contentProcessing: status);
    private static PackagePdfDocument[] Evidence(FixtureData fixture) => fixture.Input.Packages.Target.Manifest.Files.Where(file => file.LogicalPath.EndsWith(".pdf", StringComparison.Ordinal)).Select(file => new PackagePdfDocument(file.LogicalPath, FailureFacts(PdfContentProcessingStatus.InvalidContent), file.Sha256)).ToArray();
    private static RuleCheckResult? Direct(FixtureData fixture, IReadOnlyList<PackagePdfDocument> documents, int remaining = 20, Action<RuleCheckResult>? progress = null, CancellationToken token = default)
        => FdaPdfContentProcessingRule.Inspect(fixture.Input, fixture.Files, documents, fixture.Context, remaining, token, progress);
    private sealed record FixtureData(PackageDeliveryInput Input, PackageFileInspection Files, PackageStandardsContext Context);

    private static async Task<FixtureData> Fixture(string scenario, string? date = "2026-11-25", bool missingSource = false,
        byte[]? renamedBytes = null, PackageReadLimits? limits = null)
    {
        var snapshot = await new StandardsSnapshotService(new InMemoryStandardsSnapshotStore(), new FdaEctd322StandardsProfileProvider()).CaptureAsync("us-fda-ectd-3.2.2");
        if (missingSource)
        {
            const string hash = "2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c";
            Assert.Contains(snapshot.Resources, item => item.Sha256 == hash);
            snapshot = StandardsProfileSnapshot.Create(snapshot.Descriptor with { Provenance = snapshot.Descriptor.Provenance.Where(item => item.Sha256 != hash).ToArray() }, snapshot.Resources.Where(item => item.Sha256 != hash), snapshot.AcquiredUtc);
        }
        var context = PackageStandardsContext.FromSnapshot(snapshot, selectionDate: date is null ? null : DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture));
        var target = new Capture(scenario, renamedBytes, limits); var packages = new PackageInputSet(target, new(target.Manifest.ApplicationId, "0001", []), []);
        var lifecycle = await new PackageLifecycleInspector(standards: context).InspectAsync(packages, PackageValidationCatalog.UsProfile);
        var input = new PackageDeliveryInput(packages);
        var files = await new PackageFileInspector(standards: context).InspectAsync(input, lifecycle);
        target.InjectFailures = true;
        return new(input, files, context);
    }

    private sealed class Capture : ICapturedPackageInput
    {
        private readonly Dictionary<string, byte[]> _files;
        private readonly string _scenario;
        public Capture(string scenario, byte[]? renamedBytes = null, PackageReadLimits? limits = null)
        {
            _scenario = scenario;
            Limits = limits ?? new();
            var app = Guid.NewGuid();
            var original = new PackageRegionalInspectionTests.MemoryInput(app, "0001", Fda47AttributeRulesTests.Valid(), PackageValidationCatalog.UsProfile);
            _files = original.Manifest.Files.Where(file => !file.LogicalPath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)).ToDictionary(file => file.LogicalPath, file => { using var stream = original.OpenRead(file.LogicalPath); using var output = new MemoryStream(); stream.CopyTo(output); return output.ToArray(); }, StringComparer.Ordinal);
            if (scenario.StartsWith("renamed-", StringComparison.Ordinal))
                _files["0001/report.bin"] = renamedBytes ?? (scenario == "renamed-valid" ? PdfPigPackageInspectorTests.Build("/Dest [3 0 R /Fit]") :
                    Encoding.ASCII.GetBytes(scenario == "renamed-broken" ? "%PDF-1.4\ninvalid object structure" : "ordinary text"));
            else if (scenario != "no-pdf") _files["0001/report.pdf"] = scenario == "valid" ? PdfPigPackageInspectorTests.Build("/Dest [3 0 R /Fit]") : Encoding.ASCII.GetBytes("not a pdf");
            if (scenario == "two-pdf") _files["0001/z-other.pdf"] = Encoding.ASCII.GetBytes("not a pdf");
            if (scenario == "renamed-mixed") _files["0001/known.pdf"] = "not a pdf"u8.ToArray();
            Manifest = new(app, "0001", _files.Select(file => new PackageInputFile(file.Key, file.Value.Length, Convert.ToHexString(SHA256.HashData(file.Value)).ToLowerInvariant(), Convert.ToHexString(MD5.HashData(file.Value)).ToLowerInvariant())), [], [], []);
        }
        public bool InjectFailures { get; set; }
        public Func<string, Exception?>? OpenError { get; set; }
        public Action? Verify { get; set; }
        public Func<byte[], Stream>? ProbeStream { get; set; }
        public List<string> OpenedPdfPaths { get; } = [];
        public string SourceId => "fda3102";
        public PackageSourceKind SourceKind => PackageSourceKind.Directory;
        public PackageInputManifest Manifest { get; }
        public string? ArchiveSha256 => null;
        public string InputDigest => Manifest.Digest;
        public PackageReadLimits Limits { get; }
        public Stream OpenRead(string path)
        {
            if (InjectFailures && path == "0001/report.bin" && ProbeStream is not null) return ProbeStream(_files[path]);
            if (InjectFailures && path.EndsWith(".pdf", StringComparison.Ordinal))
            {
                OpenedPdfPaths.Add(path);
                if (OpenError?.Invoke(path) is { } error) throw error;
            }
            return InjectFailures && path.EndsWith("report.pdf", StringComparison.Ordinal) && _scenario is "io" or "encrypted" or "depth" or "unknown" or "legacy-error" ? new FailingStream(_scenario) : new MemoryStream(_files[path], false);
        }
        public Task VerifyUnchangedAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Verify?.Invoke();
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    // Injected reader failures verify the adapter boundary, not real encrypted or deep PDF qualification.
    private sealed class FailingStream(string scenario) : MemoryStream(new byte[64], false)
    {
        private Exception Error() => scenario switch
        {
            "io" => new IOException("opaque failure"), "encrypted" => new PdfDocumentEncryptedException("opaque failure"),
            "depth" => (Exception)Activator.CreateInstance(typeof(PdfDocumentStackDepthException), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, [1], System.Globalization.CultureInfo.InvariantCulture)!,
            "wrapped-format" => new PdfDocumentFormatException("opaque failure", new IOException("opaque failure")),
            _ => new InvalidOperationException("opaque failure")
        };
        public override int Read(byte[] buffer, int offset, int count) => throw Error();
        public override int Read(Span<byte> buffer) => throw Error();
        public override int ReadByte() => throw Error();
    }
}
