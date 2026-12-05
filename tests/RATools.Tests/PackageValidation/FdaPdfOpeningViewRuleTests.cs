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

public sealed class FdaPdfOpeningViewRuleTests
{
    private const string RuleId = "FDA47-5045";

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task IndirectActionNamesSelectQualifiedOpeningZoom(bool indirectAction, bool indirectSubtype, bool indirectType)
    {
        var action = "<< /Type " + (indirectType ? "9 0 R" : "/Action") + " /S " +
            (indirectSubtype ? "8 0 R" : "/GoTo") + " /D [3 0 R /Fit] >>";
        var pdf = PdfPigPackageInspectorTests.Build("/Dest [3 0 R /Fit]", "/OpenAction " + (indirectAction ? "7 0 R" : action), action, "/GoTo", "/Action");
        var result = await Run(await Fixture(pdf));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.Equal(1, facts.QualifiedPageCount);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal("FitPage", Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData("[3 0 R /Fit]", "FitPage")]
    [InlineData("[3 0 R /XYZ null null 1.25]", "FixedFactor")]
    [InlineData("[3 0 R /FitH null]", "FitWidth")]
    [InlineData("[3 0 R /FitV 10]", "FitHeight")]
    [InlineData("[3 0 R /FitR 0 0 100 100]", "FitRectangle")]
    [InlineData("[3 0 R /FitB]", "FitBoundingBox")]
    [InlineData("[3 0 R /FitBH null]", "FitBoundingWidth")]
    [InlineData("[3 0 R /FitBV 10]", "FitBoundingHeight")]
    public async Task IndirectActionNamesComposeWithQualifiedIndirectDestination(string destination, string expected)
    {
        var pdf = IndirectActionNamesPdf("<< /Type 9 0 R /S 8 0 R /D 10 0 R >>", destination: destination, indirectAction: true);
        var result = await Run(await Fixture(pdf));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.Equal(1, facts.QualifiedPageCount);
        Assert.Equal(expected, Assert.Single(Assert.Single(result.Checks, item => item.RuleId == RuleId).Findings).Actual);
    }

    [Theory]
    [InlineData(false, "null")]
    [InlineData(false, "true")]
    [InlineData(false, "1")]
    [InlineData(false, "(GoTo)")]
    [InlineData(false, "[/GoTo]")]
    [InlineData(false, "<< /S /GoTo >>")]
    [InlineData(false, "/GoToR")]
    [InlineData(false, "10 0 R")]
    [InlineData(false, "8 0 R")]
    [InlineData(true, "null")]
    [InlineData(true, "true")]
    [InlineData(true, "1")]
    [InlineData(true, "(Action)")]
    [InlineData(true, "[/Action]")]
    [InlineData(true, "<< /Type /Action >>")]
    [InlineData(true, "/Other")]
    [InlineData(true, "10 0 R")]
    [InlineData(true, "9 0 R")]
    public async Task IndirectActionNamesRejectWrongTypesNamesAndChains(bool type, string value)
    {
        var pdf = IndirectActionNamesPdf("<< /Type 9 0 R /S 8 0 R /D [3 0 R /Fit] >>",
            subtype: type ? "/GoTo" : value, type: type ? value : "/Action", destination: type ? "/Action" : "/GoTo");
        var result = await Run(await Fixture(pdf));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.Equal(PdfOpeningZoomKind.Unknown, facts.OpeningView!.OpeningZoom);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("/S 99 0 R /Type /Action")]
    [InlineData("/S 8 1 R /Type /Action")]
    [InlineData("/S /GoTo /Type 99 0 R")]
    [InlineData("/S /GoTo /Type 9 1 R")]
    public async Task IndirectActionNamesMissingOrWrongGenerationCannotAuthorizeFinding(string names)
    {
        var result = await Run(await Fixture(IndirectActionNamesPdf("<< " + names + " /D [3 0 R /Fit] >>")));
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("/Next null", "")]
    [InlineData("/Unknown true", "")]
    [InlineData("/F (other.pdf)", "")]
    [InlineData("", "/AA << >>")]
    [InlineData("", "/Names << >>")]
    [InlineData("", "/AcroForm << /Fields [] >>")]
    public async Task IndirectActionNamesKeepActionAndCatalogExclusions(string extraAction, string extraCatalog)
    {
        var result = await Run(await Fixture(IndirectActionNamesPdf("<< /S 8 0 R /Type 9 0 R /D [3 0 R /Fit] " + extraAction + " >>", extraCatalog: extraCatalog)));
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IndirectActionNamesKeepPageQualification(bool pageAction)
    {
        var text = Encoding.ASCII.GetString(IndirectActionNamesPdf("<< /S 8 0 R /Type 9 0 R /D [3 0 R /Fit] >>"));
        text = pageAction ? text.Replace("/Annots [6 0 R]", "/AA << >>".PadRight("/Annots [6 0 R]".Length), StringComparison.Ordinal) :
            text.Replace("/Count 1", "/Count 2", StringComparison.Ordinal);
        var result = await Run(await Fixture(Encoding.ASCII.GetBytes(text)));
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("2016-09-20", null, CheckStatus.NotEvaluated)]
    [InlineData("2016-09-21", null, CheckStatus.Fail)]
    [InlineData(null, null, CheckStatus.NotEvaluated)]
    [InlineData("2026-11-25", "2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c", CheckStatus.NotEvaluated)]
    [InlineData("2026-11-25", "113faa128d34ca5c2b99184da2cf4da2e4359403204289892720c1f73afcae2a", CheckStatus.NotEvaluated)]
    public async Task IndirectActionNamesKeepDateSourcesAndPartialReport(string? date, string? missingHash, CheckStatus expected)
    {
        var fixture = await Fixture(IndirectActionNamesPdf("<< /S 8 0 R /Type 9 0 R /D [3 0 R /Fit] >>"), date, missingHash);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(expected, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task IndirectActionNamesKeepCaptureAllowanceAndCancellation(int remaining)
    {
        var fixture = await Fixture(IndirectActionNamesPdf("<< /S 8 0 R /Type 9 0 R /D [3 0 R /Fit] >>"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status);
        Assert.Equal(remaining, run.FindingCount);
        var unbound = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        unbound.Observe(document with { CapturedSha256 = new string('0', 64) }, 1);
        Assert.Equal(CheckStatus.NotEvaluated, unbound.Finish(false)!.Status);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IndirectActionNamesConsumeSharedBudget(bool type)
    {
        var inspector = new PdfPigPackageInspector();
        // The pinned alpha parser requires 131 operations for this direct fixture.
        // Search for that boundary; retain the exact indirect-operation deltas below.
        for (var budget = 1; budget <= 256; budget++)
        {
            var limits = new PackageReadLimits { MaxPdfObjects = budget };
            using var direct = new MemoryStream(IndirectActionNamesPdf("<< /S /GoTo /Type /Action /D [3 0 R /Fit] >>"));
            try
            {
                var facts = inspector.Inspect(direct, "0001/report.pdf", limits, CancellationToken.None);
                if (facts.OpeningView?.OpeningZoom != PdfOpeningZoomKind.FitPage || facts.QualifiedPageCount != 1) continue;
                Assert.Null(facts.Basics.ParseError);
            }
            catch (PdfInspectionLimitException) { continue; }
            var bytes = IndirectActionNamesPdf(type ? "<< /S /GoTo /Type 9 0 R /D [3 0 R /Fit] >>" : "<< /S 8 0 R /Type /Action /D [3 0 R /Fit] >>");
            using var indirect = new MemoryStream(bytes);
            try
            {
                var facts = inspector.Inspect(indirect, "0001/report.pdf", limits, CancellationToken.None);
                Assert.False(facts.OpeningView?.OpeningZoom == PdfOpeningZoomKind.FitPage && facts.QualifiedPageCount == 1);
            }
            catch (PdfInspectionLimitException) { }
            using var restored = new MemoryStream(bytes);
            // Ordinary navigation also resolves S; optional Type is only read by
            // the independently qualified opening-view path.
            var complete = inspector.Inspect(restored, "0001/report.pdf", new() { MaxPdfObjects = budget + (type ? 1 : 2) }, CancellationToken.None);
            Assert.Null(complete.Basics.ParseError);
            Assert.Equal(PdfOpeningZoomKind.FitPage, complete.OpeningView!.OpeningZoom);
            Assert.Equal(1, complete.QualifiedPageCount);
            return;
        }
        Assert.Fail("Direct action must fit within the bounded fixture budget.");
    }

    private static byte[] IndirectActionNamesPdf(string action, string subtype = "/GoTo", string type = "/Action",
        string destination = "[3 0 R /Fit]", bool indirectAction = false, string extraCatalog = "") =>
        PdfPigPackageInspectorTests.Build("/Dest [3 0 R /Fit]", "/OpenAction " + (indirectAction ? "7 0 R" : action) + " " + extraCatalog,
            action, subtype, type, destination);

    [Theory]
    [InlineData(false, "[3 0 R /Fit]", "FitPage")]
    [InlineData(true, "[3 0 R /XYZ null null 1.25]", "FixedFactor")]
    [InlineData(false, "[3 0 R /FitR 0 0 100 100]", "FitRectangle")]
    [InlineData(true, "[3 0 R /FitBH null]", "FitBoundingWidth")]
    [InlineData(false, "[3 0 R /FitH null]", "FitWidth")]
    [InlineData(true, "[3 0 R /FitV 10]", "FitHeight")]
    [InlineData(false, "[3 0 R /FitB]", "FitBoundingBox")]
    [InlineData(true, "[3 0 R /FitBV null]", "FitBoundingHeight")]
    public async Task IndirectDestinationArrayRetainsQualifiedOpeningZoom(bool indirectAction, string destination, string expected)
    {
        const string action = "<< /Type /Action /S /GoTo /D 8 0 R >>";
        var result = await Run(await Fixture(Build("/OpenAction " + (indirectAction ? "7 0 R" : action), false,
            root: action, item: destination)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.Equal(1, facts.QualifiedPageCount);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal(expected, Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("1")]
    [InlineData("(named)")]
    [InlineData("/named")]
    [InlineData("<< /D [3 0 R /Fit] >>")]
    [InlineData("8 0 R")]
    [InlineData("9 0 R")]
    [InlineData("[3 0 R /XYZ null null 0]")]
    [InlineData("[3 0 R /XYZ null null null]")]
    [InlineData("[3 0 R /XYZ null null -1]")]
    [InlineData("[3 0 R /Fit 1]")]
    [InlineData("[3 0 R /FitR null 0 100 100]")]
    [InlineData("[3 0 R /FitR 100 0 0 100]")]
    [InlineData("[3 0 R /FitBH 9 0 R]")]
    [InlineData("[3 0 R 9 0 R]")]
    [InlineData("[4 0 R /Fit]")]
    [InlineData("[0 /Fit]")]
    public async Task IndirectDestinationKeepsTypesChainsAndArrayParametersUnknown(string destination)
    {
        foreach (var indirectAction in new[] { false, true })
        {
            const string action = "<< /S /GoTo /D 8 0 R >>";
            var result = await Run(await Fixture(Build("/OpenAction " + (indirectAction ? "7 0 R" : action), false,
                root: action, item: destination)));
            var facts = Assert.Single(result.Documents).Facts!;
            Assert.Null(facts.Basics.ParseError);
            Assert.Equal(PdfOpeningZoomKind.Unknown, facts.OpeningView!.OpeningZoom);
            Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        }
    }

    [Theory]
    [InlineData("<< /S /GoTo /D 8 0 R /Next null >>", "")]
    [InlineData("<< /S /GoTo /D 8 0 R /Unknown true >>", "")]
    [InlineData("<< /S /GoToR /F (other.pdf) /D 8 0 R >>", "")]
    [InlineData("<< /Type /Other /S /GoTo /D 8 0 R >>", "")]
    [InlineData("<< /S 9 0 R /D 8 0 R >>", "")]
    [InlineData("<< /S /GoTo /D 8 0 R >>", "/AA << >>")]
    [InlineData("<< /S /GoTo /D 8 0 R >>", "/Names << >>")]
    [InlineData("<< /S /GoTo /D 8 0 R >>", "/AcroForm << /Fields [] >>")]
    public async Task IndirectDestinationCannotBypassActionOrOverrideGates(string action, string extra)
    {
        var result = await Run(await Fixture(Build("/OpenAction 7 0 R " + extra, false, root: action, item: "[3 0 R /Fit]")));
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IndirectDestinationKeepsPageTreeAndPageActionQualification(bool pageAction)
    {
        const string action = "<< /S /GoTo /D 8 0 R >>";
        var bytes = Build("/OpenAction 7 0 R", false, root: action, item: "[3 0 R /Fit]");
        var text = Encoding.ASCII.GetString(bytes);
        // Equal-length replacements preserve xref offsets and target the page dictionary.
        text = pageAction ? text.Replace("/Annots [6 0 R]", "/AA << >>".PadRight("/Annots [6 0 R]".Length), StringComparison.Ordinal) :
            text.Replace("/Count 1", "/Count 2", StringComparison.Ordinal);
        var result = await Run(await Fixture(Encoding.ASCII.GetBytes(text)));
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("99 0 R")]
    [InlineData("8 1 R")]
    public async Task IndirectDestinationMissingObjectOrGenerationCannotAuthorizeFinding(string reference)
    {
        var result = await Run(await Fixture(Build("/OpenAction << /S /GoTo /D " + reference + " >>", false, item: "[3 0 R /Fit]")));
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("2016-09-20", CheckStatus.NotEvaluated)]
    [InlineData("2016-09-21", CheckStatus.Fail)]
    [InlineData(null, CheckStatus.NotEvaluated)]
    public async Task IndirectDestinationKeepsDateAndPartialReport(string? date, CheckStatus expected)
    {
        var fixture = await Fixture(Build("/OpenAction << /S /GoTo /D 8 0 R >>", false, item: "[3 0 R /Fit]"), date);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(expected, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c")]
    [InlineData("113faa128d34ca5c2b99184da2cf4da2e4359403204289892720c1f73afcae2a")]
    public async Task IndirectDestinationRequiresBothArchivedSources(string hash)
    {
        var fixture = await Fixture(Build("/OpenAction << /S /GoTo /D 8 0 R >>", false, item: "[3 0 R /Fit]"), missingHash: hash);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single((await Run(fixture)).Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task IndirectDestinationKeepsCaptureAllowanceAndCancelledProgress(int remaining)
    {
        var fixture = await Fixture(Build("/OpenAction << /S /GoTo /D 8 0 R >>", false, item: "[3 0 R /Fit]"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status);
        Assert.Equal(remaining, run.FindingCount);
        var unbound = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        unbound.Observe(document with { CapturedSha256 = new string('0', 64) }, 1);
        Assert.Equal(CheckStatus.NotEvaluated, unbound.Finish(false)!.Status);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status);
    }

    [Fact]
    public void IndirectDestinationHonorsObjectBudgetAndPreCancellation()
    {
        var bytes = Build("/OpenAction << /S /GoTo /D 8 0 R >>", false, item: "[3 0 R /Fit]");
        using var stream = new MemoryStream(bytes);
        Assert.Throws<PdfInspectionLimitException>(() => new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf",
            new() { MaxPdfObjects = 1 }, CancellationToken.None));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        using var cancelled = new MemoryStream(bytes);
        Assert.ThrowsAny<OperationCanceledException>(() => new PdfPigPackageInspector().Inspect(cancelled, "0001/report.pdf", new(), cancellation.Token));
    }

    [Theory]
    [InlineData("[3 0 R /Fit]", "FitPage")]
    [InlineData("<< /S /GoTo /D [3 0 R /Fit] >>", "FitPage")]
    [InlineData("[3 0 R /XYZ null null 1]", "FixedFactor")]
    [InlineData("<< /Type /Action /S /GoTo /D [3 0 R /FitR 0 0 100 100] >>", "FitRectangle")]
    [InlineData("[3 0 R /FitB]", "FitBoundingBox")]
    [InlineData("<< /S /GoTo /D [3 0 R /FitBH null] >>", "FitBoundingWidth")]
    public async Task OneHopIndirectOpenActionSelectsQualifiedMagnification(string opening, string expected)
    {
        var result = await Run(await Fixture(Build("/OpenAction 7 0 R", false, root: opening)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.Equal(1, facts.QualifiedPageCount);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal(expected, Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("1")]
    [InlineData("(named)")]
    [InlineData("/named")]
    [InlineData("99 0 R")]
    [InlineData("7 0 R")]
    [InlineData("8 0 R")]
    [InlineData("[3 0 R /XYZ null null 0]")]
    [InlineData("[3 0 R /XYZ null null null]")]
    [InlineData("[99 0 R /Fit]")]
    [InlineData("[4 0 R /Fit]")]
    [InlineData("[0 /Fit]")]
    [InlineData("[3 0 R /FitR null 0 100 100]")]
    [InlineData("[3 0 R /FitR 100 0 0 100]")]
    [InlineData("<< /S /GoTo /D 9 0 R >>")]
    [InlineData("<< /S /GoTo /D (named) >>")]
    [InlineData("<< /S /GoTo /D [3 0 R /Fit] /Next null >>")]
    [InlineData("<< /S /GoTo /D [3 0 R /Fit] /Unknown true >>")]
    [InlineData("<< /Type /Other /S /GoTo /D [3 0 R /Fit] >>")]
    [InlineData("<< /S /GoToR /F (other.pdf) /D [0 /Fit] >>")]
    [InlineData("<< /S 8 0 R /D [3 0 R /Fit] >>")]
    public async Task IndirectOpenActionDoesNotQualifyChainsTypesOrDestinations(string opening)
    {
        var result = await Run(await Fixture(Build("/OpenAction 7 0 R", false, root: opening, item: "[3 0 R /Fit]")));
        var facts = Assert.Single(result.Documents).Facts!;
        if (opening == "99 0 R")
        {
            // Existing Navigation.Read resolves this missing chain before opening-view inspection.
            Assert.NotNull(facts.Basics.ParseError);
            Assert.NotEqual(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
            Assert.Null(facts.OpeningView);
        }
        else
        {
            Assert.Null(facts.Basics.ParseError);
            Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
            Assert.Equal(PdfOpeningZoomKind.Unknown, facts.OpeningView!.OpeningZoom);
        }
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("/OpenAction 99 0 R")]
    [InlineData("/OpenAction 7 1 R")]
    [InlineData("/OpenAction 7 0 R /AA << >>")]
    [InlineData("/OpenAction 7 0 R /Names << >>")]
    [InlineData("/OpenAction 7 0 R /AcroForm << /Fields [] >>")]
    public async Task IndirectOpenActionKeepsMissingGenerationAndOverrideGates(string catalog)
    {
        var result = await Run(await Fixture(Build(catalog, false, root: "[3 0 R /Fit]")));
        var facts = Assert.Single(result.Documents).Facts!;
        if (catalog is "/OpenAction 99 0 R" or "/OpenAction 7 1 R")
        {
            Assert.NotNull(facts.Basics.ParseError);
            Assert.NotEqual(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
            Assert.Null(facts.OpeningView);
        }
        else Assert.Null(facts.Basics.ParseError);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("FitH null")]
    [InlineData("FitV 0")]
    [InlineData("FitBV null")]
    public async Task IndirectOpenActionKeepsSupportedAxisModes(string parameters)
    {
        foreach (var action in new[] { false, true })
        {
            var destination = "[3 0 R /" + parameters + "]";
            var opening = action ? "<< /S /GoTo /D " + destination + " >>" : destination;
            Assert.Equal(CheckStatus.Fail, Assert.Single((await Run(await Fixture(Build("/OpenAction 7 0 R", false, root: opening))))
                .Checks, item => item.RuleId == RuleId).Status);
        }
    }

    [Theory]
    [InlineData("2016-09-20", CheckStatus.NotEvaluated)]
    [InlineData("2016-09-21", CheckStatus.Fail)]
    [InlineData(null, CheckStatus.NotEvaluated)]
    public async Task IndirectOpenActionKeepsDateAndPartialReport(string? date, CheckStatus expected)
    {
        var fixture = await Fixture(Build("/OpenAction 7 0 R", false, root: "[3 0 R /Fit]"), date);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(expected, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task IndirectOpenActionKeepsAllowanceAndCancelledProgress(int remaining)
    {
        var fixture = await Fixture(Build("/OpenAction 7 0 R", false, root: "<< /S /GoTo /D [3 0 R /Fit] >>"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status);
        Assert.Equal(remaining, run.FindingCount);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status);
    }

    [Fact]
    public async Task IndirectOpenActionKeepsFrozenCaptureAndPageEvidence()
    {
        var fixture = await Fixture(Build("/OpenAction 7 0 R", false, root: "[3 0 R /Fit]"));
        var document = Assert.Single((await Run(fixture)).Documents);
        foreach (var variant in new[] { "hash", "pages", "no-action", "legacy" })
        {
            var facts = new PackagePdfFacts(document.Facts!.Basics, [], [], true, true,
                contentProcessing: variant == "legacy" ? PdfContentProcessingStatus.Unknown : PdfContentProcessingStatus.Processed,
                openingView: document.Facts.OpeningView! with { HasViewActions = variant != "no-action" },
                qualifiedPageCount: variant == "pages" ? null : 1);
            var run = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            run.Observe(document with { Facts = facts, CapturedSha256 = variant == "hash" ? new string('0', 64) : document.CapturedSha256 }, 1);
            Assert.Equal(CheckStatus.NotEvaluated, run.Finish(false)!.Status);
        }
    }

    [Fact]
    public void IndirectOpenActionHonorsObjectBudgetAndPreCancellation()
    {
        var bytes = Build("/OpenAction 7 0 R", false, root: "[3 0 R /Fit]");
        using var stream = new MemoryStream(bytes);
        Assert.Throws<PdfInspectionLimitException>(() => new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf",
            new() { MaxPdfObjects = 1 }, CancellationToken.None));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        using var cancelled = new MemoryStream(bytes);
        Assert.ThrowsAny<OperationCanceledException>(() => new PdfPigPackageInspector().Inspect(cancelled, "0001/report.pdf", new(), cancellation.Token));
    }

    [Theory]
    [InlineData("2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c")]
    [InlineData("113faa128d34ca5c2b99184da2cf4da2e4359403204289892720c1f73afcae2a")]
    public async Task IndirectOpenActionRequiresBothArchivedSources(string hash)
    {
        var fixture = await Fixture(Build("/OpenAction 7 0 R", false, root: "[3 0 R /Fit]"), missingHash: hash);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single((await Run(fixture)).Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("FitR -10 -20 100 200", "FitRectangle", false)]
    [InlineData("FitR 0 0 100 100", "FitRectangle", true)]
    [InlineData("FitB", "FitBoundingBox", false)]
    [InlineData("FitB", "FitBoundingBox", true)]
    [InlineData("FitBH null", "FitBoundingWidth", false)]
    [InlineData("FitBH 10", "FitBoundingWidth", true)]
    [InlineData("FitBV -10", "FitBoundingHeight", false)]
    [InlineData("FitBV null", "FitBoundingHeight", true)]
    public async Task BoxFitOpeningSelectsMagnification(string parameters, string expectedKind, bool action)
    {
        var destination = "[3 0 R /" + parameters + "]";
        var opening = action ? "<< /Type /Action /S /GoTo /D " + destination + " >>" : destination;
        var result = await Run(await Fixture(Build("/OpenAction " + opening, false)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.Equal(1, facts.QualifiedPageCount);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal("catalog/OpenAction", finding.Location.FieldPath);
        Assert.Equal(expectedKind, finding.Actual);
    }

    [Theory]
    [InlineData("FitR 0 0 100")]
    [InlineData("FitR 0 0 100 100 1")]
    [InlineData("FitR null 0 100 100")]
    [InlineData("FitR 0 null 100 100")]
    [InlineData("FitR 0 0 null 100")]
    [InlineData("FitR 0 0 100 null")]
    [InlineData("FitR 0 0 0 100")]
    [InlineData("FitR 0 0 100 0")]
    [InlineData("FitR 100 0 0 100")]
    [InlineData("FitR 0 100 100 0")]
    [InlineData("FitR (0) 0 100 100")]
    [InlineData("FitR 0 false 100 100")]
    [InlineData("FitR 0 0 99 0 R 100")]
    [InlineData("FitB 0")]
    [InlineData("FitBH")]
    [InlineData("FitBV")]
    [InlineData("FitBH 0 1")]
    [InlineData("FitBV null 1")]
    [InlineData("FitBH (0)")]
    [InlineData("FitBV false")]
    [InlineData("FitBH 99 0 R")]
    public async Task BoxFitRejectsUnqualifiedParameters(string parameters)
    {
        foreach (var action in new[] { false, true })
        {
            var destination = "[3 0 R /" + parameters + "]";
            var opening = action ? "<< /S /GoTo /D " + destination + " >>" : destination;
            var result = await Run(await Fixture(Build("/OpenAction " + opening, false)));
            var facts = Assert.Single(result.Documents).Facts!;
            Assert.Null(facts.Basics.ParseError);
            Assert.Equal(PdfOpeningZoomKind.Unknown, facts.OpeningView!.OpeningZoom);
            Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        }
    }

    [Theory]
    [InlineData("[99 0 R /FitB]")]
    [InlineData("[4 0 R /FitR 0 0 100 100]")]
    [InlineData("[0 /FitBH null]")]
    [InlineData("[3 0 R /FitBV null] /AA << >>")]
    [InlineData("[3 0 R /FitR 0 0 100 100] /Names << >>")]
    [InlineData("[3 0 R /FitB] /AcroForm << /Fields [] >>")]
    [InlineData("<< /S /GoTo /D [3 0 R /FitBH null] /Next null >>")]
    [InlineData("<< /S /GoTo /D [3 0 R /FitBV 0] /Unknown true >>")]
    [InlineData("<< /S /GoToR /F (other.pdf) /D [0 /FitB] >>")]
    [InlineData("<< /Type /Other /S /GoTo /D [3 0 R /FitB] >>")]
    public async Task BoxFitKeepsTargetAndActionIdentityGates(string opening)
    {
        var result = await Run(await Fixture(Build("/OpenAction " + opening, false)));
        Assert.Equal(PdfOpeningZoomKind.Unknown, Assert.Single(result.Documents).Facts!.OpeningView!.OpeningZoom);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("FitR 0 0 100 100", 0)]
    [InlineData("FitR 0 0 100 100", 1)]
    [InlineData("FitB", 0)]
    [InlineData("FitB", 1)]
    [InlineData("FitBH null", 0)]
    [InlineData("FitBH null", 1)]
    [InlineData("FitBV null", 0)]
    [InlineData("FitBV null", 1)]
    public async Task BoxFitKeepsAllowanceAndCancelledProgress(string parameters, int remaining)
    {
        var fixture = await Fixture(Build("/OpenAction [3 0 R /" + parameters + "]", false));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status);
        Assert.Equal(remaining, run.FindingCount);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            result => { retained = result; if (result.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status);
        Assert.Single(retained.Findings);
    }

    [Theory]
    [InlineData("FitR 0 0 100 100", "2016-09-20", CheckStatus.NotEvaluated)]
    [InlineData("FitB", "2016-09-21", CheckStatus.Fail)]
    [InlineData("FitBH null", null, CheckStatus.NotEvaluated)]
    [InlineData("FitBV null", "2016-09-21", CheckStatus.Fail)]
    public async Task BoxFitKeepsDateAndPartialReport(string parameters, string? date, CheckStatus expected)
    {
        var fixture = await Fixture(Build("/OpenAction [3 0 R /" + parameters + "]", false), date);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(expected, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(PdfOpeningZoomKind.FitRectangle)]
    [InlineData(PdfOpeningZoomKind.FitBoundingBox)]
    [InlineData(PdfOpeningZoomKind.FitBoundingWidth)]
    [InlineData(PdfOpeningZoomKind.FitBoundingHeight)]
    public async Task BoxFitFrozenEvidenceCannotBypassCapturePagesOrAction(PdfOpeningZoomKind kind)
    {
        var fixture = await Fixture(Build("/OpenAction [3 0 R /FitB]", false));
        var document = Assert.Single((await Run(fixture)).Documents);
        foreach (var variant in new[] { "hash", "pages", "no-action" })
        {
            var facts = new PackagePdfFacts(document.Facts!.Basics, [], [], true, true, contentProcessing: PdfContentProcessingStatus.Processed,
                openingView: document.Facts.OpeningView! with { OpeningZoom = kind, HasViewActions = variant != "no-action" },
                qualifiedPageCount: variant == "pages" ? null : 1);
            var run = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            run.Observe(document with { Facts = facts, CapturedSha256 = variant == "hash" ? new string('0', 64) : document.CapturedSha256 }, 1);
            Assert.Equal(CheckStatus.NotEvaluated, run.Finish(false)!.Status);
        }
    }

    [Theory]
    [InlineData("FitH", "0", false)]
    [InlineData("FitH", "null", false)]
    [InlineData("FitV", "0", false)]
    [InlineData("FitV", "null", false)]
    [InlineData("FitH", "100", true)]
    [InlineData("FitH", "null", true)]
    [InlineData("FitV", "100", true)]
    [InlineData("FitV", "null", true)]
    public async Task AxisFitOpeningSelectsMagnificationEvenWhenPositionIsRetained(string mode, string coordinate, bool action)
    {
        var destination = "[3 0 R /" + mode + " " + coordinate + "]";
        var opening = action ? "<< /S /GoTo /D " + destination + " >>" : destination;
        var result = await Run(await Fixture(Build("/OpenAction " + opening, false)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.Equal(1, facts.QualifiedPageCount);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal("catalog/OpenAction", finding.Location.FieldPath);
        Assert.Equal(mode == "FitH" ? "FitWidth" : "FitHeight", finding.Actual);
    }

    public static IEnumerable<object[]> UnqualifiedAxisDestinations()
    {
        foreach (var mode in new[] { "FitH", "FitV" })
        foreach (var action in new[] { false, true })
        foreach (var parameters in new[] { "", " (0)", " /zero", " true", " []", " 0 1", " 99 0 R" })
            yield return ["[3 0 R /" + mode + parameters + "]", action];
    }

    [Theory]
    [MemberData(nameof(UnqualifiedAxisDestinations))]
    public async Task AxisFitRequiresOneDirectNumericOrNullCoordinate(string destination, bool action)
    {
        var opening = action ? "<< /S /GoTo /D " + destination + " >>" : destination;
        var result = await Run(await Fixture(Build("/OpenAction " + opening, false)));
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("[99 0 R /FitH 0]")]
    [InlineData("[4 0 R /FitV 0]")]
    [InlineData("[0 /FitH 0]")]
    [InlineData("[3 0 R /FitH 0] /AA << >>")]
    [InlineData("[3 0 R /FitV null] /Names << >>")]
    [InlineData("[3 0 R /FitH 0] /AcroForm << /Fields [] >>")]
    [InlineData("<< /S /GoTo /D [3 0 R /FitV 0] /Next null >>")]
    [InlineData("<< /S /GoTo /D [3 0 R /FitH null] /Unknown true >>")]
    [InlineData("[3 0 R /FitB 0]")]
    [InlineData("[3 0 R /FitBH]")]
    [InlineData("[3 0 R /FitBV]")]
    [InlineData("[3 0 R /FitR null 0 100 100]")]
    public async Task AxisFitDoesNotQualifyOtherModesTargetsOrOverridingActions(string opening)
    {
        var result = await Run(await Fixture(Build("/OpenAction " + opening, false)));
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("FitH", 0)]
    [InlineData("FitH", 1)]
    [InlineData("FitV", 0)]
    [InlineData("FitV", 1)]
    public async Task AxisFitHonorsAllowanceAndCancelledProgress(string mode, int remaining)
    {
        var fixture = await Fixture(Build("/OpenAction [3 0 R /" + mode + " null]", false));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status);
        Assert.Equal(remaining, run.FindingCount);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            result => { retained = result; if (result.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(mode == "FitH" ? "FitWidth" : "FitHeight", Assert.Single(retained!.Findings).Actual);
    }

    [Theory]
    [InlineData("2016-09-20", CheckStatus.NotEvaluated)]
    [InlineData("2016-09-21", CheckStatus.Fail)]
    [InlineData(null, CheckStatus.NotEvaluated)]
    public async Task AxisFitRetainsDateQualifiedPartialReport(string? date, CheckStatus expected)
    {
        var fixture = await Fixture(Build("/OpenAction << /S /GoTo /D [3 0 R /FitV -10] >>", false), date);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(expected, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(PdfOpeningZoomKind.FitWidth, "hash")]
    [InlineData(PdfOpeningZoomKind.FitHeight, "hash")]
    [InlineData(PdfOpeningZoomKind.FitWidth, "pages")]
    [InlineData(PdfOpeningZoomKind.FitHeight, "pages")]
    [InlineData(PdfOpeningZoomKind.FitWidth, "no-action")]
    [InlineData(PdfOpeningZoomKind.FitHeight, "no-action")]
    public async Task AxisFitFrozenEvidenceRequiresCapturePagesAndAction(PdfOpeningZoomKind kind, string variant)
    {
        var fixture = await Fixture(Build("/OpenAction [3 0 R /FitH 0]", false));
        var document = Assert.Single((await Run(fixture)).Documents);
        var facts = new PackagePdfFacts(document.Facts!.Basics, [], [], true, true, contentProcessing: PdfContentProcessingStatus.Processed,
            openingView: document.Facts.OpeningView! with { OpeningZoom = kind, HasViewActions = variant != "no-action" },
            qualifiedPageCount: variant == "pages" ? null : 1);
        var run = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document with { Facts = facts, CapturedSha256 = variant == "hash" ? new string('0', 64) : document.CapturedSha256 }, 1);
        Assert.Equal(CheckStatus.NotEvaluated, run.Finish(false)!.Status);
    }

    [Theory]
    [InlineData("<< /S /GoTo /D [3 0 R /Fit] >>", PdfOpeningZoomKind.FitPage, CheckStatus.Fail)]
    [InlineData("<< /Type /Action /S /GoTo /D [3 0 R /Fit] >>", PdfOpeningZoomKind.FitPage, CheckStatus.Fail)]
    [InlineData("<< /S /GoTo /D [3 0 R /XYZ null null 1] >>", PdfOpeningZoomKind.FixedFactor, CheckStatus.Fail)]
    [InlineData("<< /S /GoTo /D [3 0 R /XYZ 0 100 1.25] >>", PdfOpeningZoomKind.FixedFactor, CheckStatus.Fail)]
    [InlineData("<< /S /GoTo /D [3 0 R /XYZ null null 0] >>", PdfOpeningZoomKind.Unknown, CheckStatus.NotEvaluated)]
    [InlineData("<< /S /GoTo /D [3 0 R /Fit] /Next null >>", PdfOpeningZoomKind.Unknown, CheckStatus.NotEvaluated)]
    public async Task SingleDirectGoToOpeningActionUsesExplicitDestinationZoom(string action, PdfOpeningZoomKind zoom, CheckStatus expected)
    {
        var result = await Run(await Fixture(Build("/OpenAction " + action, false)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.Equal(1, facts.QualifiedPageCount);
        Assert.True(facts.OpeningView!.HasViewActions);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(expected, check.Status);
        Assert.Equal(zoom, facts.OpeningView.OpeningZoom);
        if (expected == CheckStatus.Fail)
        {
            var finding = Assert.Single(check.Findings);
            Assert.Equal("catalog/OpenAction", finding.Location.FieldPath);
            Assert.Equal(ValidationSeverity.Warning, finding.Severity);
        }
        else Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("[3 0 R /Fit]")]
    [InlineData("[3 0 R /XYZ null null 1]")]
    [InlineData("[3 0 R /XYZ 0 100 1.25]")]
    [InlineData("[3 0 R /XYZ null null 0.5]")]
    public async Task ExplicitOpeningMagnificationIsNotDefault(string destination)
    {
        var result = await Run(await Fixture(Build("/OpenAction " + destination, false)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal("catalog/OpenAction", Assert.Single(check.Findings).Location.FieldPath);
    }

    [Theory]
    [InlineData("[3 0 R /XYZ null null 0]")]
    [InlineData("[3 0 R /XYZ null null null]")]
    [InlineData("[3 0 R /XYZ null null -1]")]
    [InlineData("[3 0 R /XYZ null null (1)]")]
    [InlineData("[3 0 R /XYZ (0) null 1]")]
    [InlineData("[3 0 R /XYZ null null 1 0]")]
    [InlineData("[3 0 R /Fit 0]")]
    [InlineData("[3 0 R /FitH]")]
    [InlineData("[3 0 R /Unknown]")]
    [InlineData("[99 0 R /Fit]")]
    [InlineData("[4 0 R /Fit]")]
    [InlineData("[0 /Fit]")]
    [InlineData("(named)")]
    [InlineData("null")]
    [InlineData("<< /S /GoTo /D [3 0 R /Fit] /Next null >>")]
    [InlineData("[3 0 R /Fit] /AA << >>")]
    [InlineData("[3 0 R /Fit] /Names << >>")]
    [InlineData("[3 0 R /Fit] /AcroForm << /Fields [] >>")]
    public async Task UnsupportedOrOverriddenOpeningViewsDoNotProveFixedZoom(string destination)
    {
        var result = await Run(await Fixture(Build("/OpenAction " + destination, false)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfOpeningZoomKind.Unknown, facts.OpeningView!.OpeningZoom);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("<< /Type /Other /S /GoTo /D [3 0 R /Fit] >>")]
    [InlineData("<< /Type null /S /GoTo /D [3 0 R /Fit] >>")]
    [InlineData("<< /Type (Action) /S /GoTo /D [3 0 R /Fit] >>")]
    [InlineData("<< /S /GoTo /D [3 0 R /Fit] /Next << /S /GoTo /D [3 0 R /XYZ null null 0] >> >>")]
    [InlineData("<< /S /GoTo /D [3 0 R /Fit] /Next [] >>")]
    [InlineData("<< /S /GoTo /D [3 0 R /Fit] /Unknown true >>")]
    [InlineData("<< /S /GoTo /D [3 0 R /Fit] /F (other.pdf) >>")]
    [InlineData("<< /S /GoTo /D [3 0 R /Fit] /NewWindow true >>")]
    [InlineData("<< /S /GoTo /D (named) >>")]
    [InlineData("<< /S /GoTo /D /named >>")]
    [InlineData("<< /S /GoTo /D null >>")]
    [InlineData("<< /S /GoTo >>")]
    [InlineData("<< /D [3 0 R /Fit] >>")]
    [InlineData("<< /S (GoTo) /D [3 0 R /Fit] >>")]
    [InlineData("<< /S null /D [3 0 R /Fit] >>")]
    [InlineData("<< /S /GoToR /F (other.pdf) /D [0 /Fit] >>")]
    [InlineData("<< /S /GoTo /D [3 0 R /XYZ null null null] >>")]
    [InlineData("<< /S /GoTo /D [3 0 R /XYZ null null -1] >>")]
    [InlineData("<< /S /GoTo /D [3 0 R /XYZ null null (1)] >>")]
    [InlineData("<< /S /GoTo /D [3 0 R /XYZ (0) null 1] >>")]
    [InlineData("<< /S /GoTo /D [3 0 R /Fit 0] >>")]
    [InlineData("<< /S /GoTo /D [99 0 R /Fit] >>")]
    [InlineData("<< /S /GoTo /D [4 0 R /Fit] >>")]
    [InlineData("<< /S /GoTo /D [0 /Fit] >>")]
    [InlineData("<< /S /GoTo /D [3 0 R /FitH] >>")]
    [InlineData("<< /S /GoTo /D [3 0 R /Fit] >> /AA << >>")]
    [InlineData("<< /S /GoTo /D [3 0 R /Fit] >> /Names << >>")]
    [InlineData("<< /S /GoTo /D [3 0 R /Fit] >> /AcroForm << /Fields [] >>")]
    public async Task UnqualifiedGoToOpeningActionsDoNotAuthorizeFixedZoom(string action)
    {
        var result = await Run(await Fixture(Build("/OpenAction " + action, false)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.Equal(PdfOpeningZoomKind.Unknown, facts.OpeningView!.OpeningZoom);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("2016-09-20", CheckStatus.NotEvaluated)]
    [InlineData("2016-09-21", CheckStatus.Fail)]
    [InlineData(null, CheckStatus.NotEvaluated)]
    public async Task GoToOpeningActionRetainsTheQualifiedPolicyDate(string? date, CheckStatus expected)
    {
        var result = await Run(await Fixture(Build("/OpenAction << /S /GoTo /D [3 0 R /Fit] >>", false), date));
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task GoToOpeningActionHonorsAllowanceAndCancellation(int remaining, CheckStatus expected)
    {
        var fixture = await Fixture(Build("/OpenAction << /S /GoTo /D [3 0 R /Fit] >>", false));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(expected, run.Finish(true)!.Status);
        Assert.Equal(remaining, run.FindingCount);
        using var cancellation = new CancellationTokenSource();
        RuleCheckResult? retained = null;
        var cancelled = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            result => { retained = result; if (result.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Single(retained!.Findings);
        Assert.Equal(CheckStatus.Fail, retained.Status);
    }

    [Fact]
    public async Task GoToOpeningActionRemainsPartialInDeliveryReport()
    {
        var fixture = await Fixture(Build("/OpenAction << /Type /Action /S /GoTo /D [3 0 R /XYZ null null 1.25] >>", false));
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
        Assert.Equal("FixedFactor", Assert.Single(Assert.Single(delivery.Pdf.Checks, item => item.RuleId == RuleId).Findings).Actual);
    }

    [Theory]
    [InlineData("2016-09-20", CheckStatus.NotEvaluated)]
    [InlineData("2016-09-21", CheckStatus.Fail)]
    [InlineData(null, CheckStatus.NotEvaluated)]
    public async Task OpeningZoomUsesCapturedPolicyDate(string? date, CheckStatus expected)
    {
        var result = await Run(await Fixture(Build("/OpenAction [3 0 R /Fit]", false), date));
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("legacy")]
    [InlineData("page-count")]
    [InlineData("missing-pages")]
    [InlineData("no-action")]
    [InlineData("unknown-kind")]
    public async Task OpeningZoomRequiresConsistentBoundFacts(string variant)
    {
        var fixture = await Fixture(Build("/OpenAction [3 0 R /Fit]", false));
        var document = Assert.Single((await Run(fixture)).Documents);
        var original = document.Facts!;
        var facts = new PackagePdfFacts(original.Basics, [], [], true, true,
            contentProcessing: variant == "legacy" ? PdfContentProcessingStatus.Unknown : PdfContentProcessingStatus.Processed,
            openingView: original.OpeningView! with { HasViewActions = variant != "no-action", OpeningZoom = variant == "unknown-kind" ? (PdfOpeningZoomKind)99 : PdfOpeningZoomKind.FitPage },
            qualifiedPageCount: variant == "missing-pages" ? null : variant == "page-count" ? 2 : 1);
        var run = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document with { Facts = facts, CapturedSha256 = variant == "hash" ? new string('0', 64) : document.CapturedSha256 }, 10);
        var check = run.Finish(false)!;
        Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task OpeningZoomHonorsAllowanceAndRetainsFailureOnCancellation(int remaining, CheckStatus expected)
    {
        var fixture = await Fixture(Build("/OpenAction [3 0 R /Fit]", false));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining); Assert.Equal(expected, run.Finish(true)!.Status);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            result => { retained = result; if (result.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status); Assert.Single(retained.Findings);
    }

    [Fact]
    public async Task OpeningZoomFailureRemainsPartialInReport()
    {
        var fixture = await Fixture(Build("/OpenAction [3 0 R /Fit]", false));
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("direct", CheckStatus.Fail)]
    [InlineData("page-aa", CheckStatus.NotEvaluated)]
    [InlineData("indirect", CheckStatus.Fail)]
    [InlineData("goto-direct", CheckStatus.Fail)]
    [InlineData("goto-page-aa", CheckStatus.NotEvaluated)]
    [InlineData("goto-indirect-action", CheckStatus.Fail)]
    [InlineData("goto-indirect-destination", CheckStatus.Fail)]
    [InlineData("goto-wrong-count", CheckStatus.NotEvaluated)]
    [InlineData("indirect-page-aa", CheckStatus.NotEvaluated)]
    [InlineData("indirect-wrong-count", CheckStatus.NotEvaluated)]
    public async Task PageActionsAndIndirectOpeningDestinationsRemainUnqualified(string scenario, CheckStatus expected)
    {
        var opening = scenario switch
        {
            "indirect" or "goto-indirect-action" or "indirect-page-aa" or "indirect-wrong-count" => "4 0 R",
            "goto-indirect-destination" => "<< /S /GoTo /D 4 0 R >>",
            _ when scenario.StartsWith("goto-", StringComparison.Ordinal) => "<< /S /GoTo /D [3 0 R /Fit] >>",
            _ => "[3 0 R /Fit]"
        };
        var objects = new[] {
            "<< /Type /Catalog /Pages 2 0 R /OpenAction " + opening + " >>",
            "<< /Type /Pages /Kids [3 0 R] /Count " + (scenario is "goto-wrong-count" or "indirect-wrong-count" ? "2" : "1") + " >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << >> " + (scenario is "page-aa" or "goto-page-aa" or "indirect-page-aa" ? "/AA << >>" : "") + " >>",
            scenario == "goto-indirect-action" ? "<< /S /GoTo /D [3 0 R /Fit] >>" : "[3 0 R /Fit]"
        };
        var text = new StringBuilder("%PDF-1.4\n"); var offsets = new List<int>();
        for (var index = 0; index < objects.Length; index++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(text.ToString()));
            text.Append(index + 1).Append(" 0 obj\n").Append(objects[index]).Append("\nendobj\n");
        }
        var xref = Encoding.ASCII.GetByteCount(text.ToString());
        text.Append("xref\n0 ").Append(objects.Length + 1).Append("\n0000000000 65535 f \n");
        foreach (var offset in offsets) text.Append(offset.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        text.Append("trailer\n<< /Size ").Append(objects.Length + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        var result = await Run(await Fixture(Encoding.ASCII.GetBytes(text.ToString())));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(expected == CheckStatus.Fail ? PdfOpeningZoomKind.FitPage : PdfOpeningZoomKind.Unknown, facts.OpeningView!.OpeningZoom);
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }


    [Theory]
    [InlineData("", false, CheckStatus.NotEvaluated)]
    [InlineData("", true, CheckStatus.Fail)]
    [InlineData("/PageMode /UseNone", false, CheckStatus.NotEvaluated)]
    [InlineData("/PageMode /UseNone", true, CheckStatus.Fail)]
    [InlineData("/PageMode /UseOutlines", true, CheckStatus.NotEvaluated)]
    [InlineData("/PageMode /UseOutlines", false, CheckStatus.Fail)]
    [InlineData("/PageMode /UseThumbs", true, CheckStatus.Fail)]
    [InlineData("/PageMode /FullScreen", false, CheckStatus.Fail)]
    [InlineData("/PageMode /UseOC", false, CheckStatus.Fail)]
    [InlineData("/PageMode /UseAttachments", true, CheckStatus.Fail)]
    [InlineData("/PageMode (UseOutlines)", true, CheckStatus.NotEvaluated)]
    [InlineData("/PageMode null", true, CheckStatus.NotEvaluated)]
    [InlineData("/PageMode /Unknown", false, CheckStatus.NotEvaluated)]
    [InlineData("/PageMode 9 0 R", true, CheckStatus.Fail)]
    [InlineData("/PageMode /UseThumbs /OpenAction [3 0 R /Fit]", true, CheckStatus.Fail)]
    [InlineData("/PageMode /UseThumbs /AA << >>", true, CheckStatus.NotEvaluated)]
    public async Task OriginalModeAndBookmarkEvidenceReachIndependentRule(string catalog, bool bookmarks, CheckStatus expected)
    {
        var fixture = await Fixture(Build(catalog, bookmarks));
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
    [InlineData("/PageMode /UseOutlines /Outlines null")]
    [InlineData("/PageMode /UseOutlines /Outlines << /Count 1 >>")]
    [InlineData("/PageMode /UseOutlines /Outlines << /Last 8 0 R >>")]
    [InlineData("/PageMode /UseOutlines /Outlines << /First 8 0 R >>")]
    public async Task UnknownOutlineStructureIsNotProvenAbsence(string catalog)
    {
        var result = await Run(await Fixture(Build(catalog, false)));
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("2013-04-29", CheckStatus.NotApplicable)]
    [InlineData("2013-04-30", CheckStatus.NotEvaluated)]
    [InlineData("2016-09-20", CheckStatus.NotEvaluated)]
    [InlineData("2016-09-21", CheckStatus.Fail)]
    [InlineData(null, CheckStatus.NotEvaluated)]
    public async Task ArchivedViewPolicyIsDateBound(string? date, CheckStatus expected)
    {
        var result = await Run(await Fixture(Build("/PageMode /UseThumbs", false), date));
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c")]
    [InlineData("113faa128d34ca5c2b99184da2cf4da2e4359403204289892720c1f73afcae2a")]
    public async Task BothArchivedSourcesAreRequired(string hash)
    {
        var result = await Run(await Fixture(Build("/PageMode /UseThumbs", false), missingHash: hash));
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
    [InlineData("", false, "UseNone", false, false)]
    [InlineData("", true, "UseNone", true, false)]
    [InlineData("/PageMode /UseOutlines", true, "UseOutlines", true, false)]
    [InlineData("/PageMode (UseNone)", false, null, false, false)]
    [InlineData("/PageMode null", false, null, false, false)]
    [InlineData("/PageMode /UseNone /Outlines null", false, "UseNone", null, false)]
    [InlineData("/OpenAction [3 0 R /Fit]", false, "UseNone", false, true)]
    public void AdapterSeparatesDefaultModeAndUnknownOutlineFacts(string catalog, bool bookmarks, string? mode, bool? presence, bool actions)
    {
        using var stream = new MemoryStream(Build(catalog, bookmarks));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(new PdfOpeningViewFacts(mode, presence, actions, actions ? PdfOpeningZoomKind.FitPage : PdfOpeningZoomKind.Unknown), facts.OpeningView);
    }

    [Theory]
    [InlineData("<< /Type /Outlines >>", false, CheckStatus.Fail)]
    [InlineData("<< /Type /Outlines /Count 0 >>", false, CheckStatus.Fail)]
    [InlineData("<< /Type /Outlines /Count 1 >>", null, CheckStatus.NotEvaluated)]
    [InlineData("<< /Type /Outlines /First 8 0 R >>", null, CheckStatus.NotEvaluated)]
    [InlineData("<< /Type /Outlines /Last 8 0 R >>", null, CheckStatus.NotEvaluated)]
    public async Task EmptyOutlineNeedsConsistentOriginalDictionary(string root, bool? presence, CheckStatus expected)
    {
        var fixture = await Fixture(Build("/PageMode /UseOutlines", true, root));
        var result = await Run(fixture);
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(presence, facts.OpeningView!.HasBookmarks);
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("<< /Title (Section) /Parent 6 0 R /Dest [3 0 R /Fit] >>")]
    [InlineData("<< /Title 42 /Parent 7 0 R /Dest [3 0 R /Fit] >>")]
    public async Task UnqualifiedOutlineItemCannotSupplyPresence(string item)
    {
        var result = await Run(await Fixture(Build("/PageMode /UseNone", true, item: item)));
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
        Assert.Null(Assert.Single(result.Documents).Facts!.OpeningView!.HasBookmarks);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, check => check.RuleId == RuleId).Status);
    }

    [Fact]
    public async Task UnresolvedModeDoesNotReclassifyParsedContentAsCorrupt()
    {
        var result = await Run(await Fixture(Build("/PageMode 99 0 R", true)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.Null(facts.OpeningView);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, check => check.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("legacy")]
    [InlineData("missing-view")]
    [InlineData("missing-facts")]
    [InlineData("parse")]
    [InlineData("encrypted")]
    [InlineData("unknown-bookmarks")]
    [InlineData("contradictory-bookmarks")]
    [InlineData("contradictory-mode")]
    [InlineData("actions")]
    [InlineData("unknown-mode")]
    public async Task UnqualifiedFrozenFactsCannotAuthorizePanelFailure(string scenario)
    {
        var fixture = await Fixture(Build("/PageMode /UseThumbs", true));
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.pdf");
        var basics = new PdfInspectionResult("1.4", scenario == "encrypted", false, true, true, [], scenario != "contradictory-bookmarks", [],
            PageCount: 1, PageMode: scenario == "contradictory-mode" ? "UseOutlines" : "UseThumbs", ParseError: scenario == "parse" ? "opaque" : null);
        var view = new PdfOpeningViewFacts(scenario == "unknown-mode" ? "Other" : "UseThumbs", scenario == "unknown-bookmarks" ? null : true, scenario == "actions");
        var facts = new PackagePdfFacts(basics, [], [], true, true, contentProcessing: scenario == "legacy" ? PdfContentProcessingStatus.Unknown : PdfContentProcessingStatus.Processed,
            openingView: scenario == "missing-view" ? null : view);
        var run = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(file.LogicalPath, scenario == "missing-facts" ? null : facts, scenario == "hash" ? new string('0', 64) : file.Sha256), 10);
        var check = run.Finish(false)!;
        Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task ExactFindingAllowanceRetainsFailureOnInterruption(int remaining, CheckStatus expected)
    {
        var fixture = await Fixture(Build("/PageMode /UseThumbs", true)); var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(expected, run.Finish(true)!.Status); Assert.Equal(remaining, run.FindingCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationRetainsUnknownOrKnownFailure(bool afterFailure)
    {
        var fixture = await Fixture(Build("/PageMode /UseThumbs", true)); var document = Assert.Single((await Run(fixture)).Documents);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            var run = new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
                result => { retained = result; if (!afterFailure || result.Status == CheckStatus.Fail) cancellation.Cancel(); });
            run.Observe(document, 10);
        });
        Assert.Equal(afterFailure ? CheckStatus.Fail : CheckStatus.NotEvaluated, retained!.Status);
    }

    [Theory]
    [InlineData("/PageMode /UseThumbs", CheckStatus.Fail)]
    [InlineData("/PageMode /UseOutlines", CheckStatus.NotEvaluated)]
    public async Task ReportPreservesPartialBoundary(string mode, CheckStatus expected)
    {
        var fixture = await Fixture(Build(mode, true));
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(expected, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public async Task SharedFindingBudgetIncludesOpeningView(int limit)
    {
        var fixture = await Fixture(Build("/PageMode /UseThumbs", true), limits: new() { MaxXmlFindings = limit });
        var result = await Run(fixture);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.Checks, check => check.RuleId == RuleId).Status);
        Assert.True(result.Checks.Sum(item => item.Findings.Count) <= limit);
        Assert.Contains(result.Checks.SelectMany(item => item.Findings), item => item.Code == "PDF_INSPECTION_LIMIT");
    }

    [Fact]
    public async Task KnownMismatchSurvivesLaterDocumentLimit()
    {
        var fixture = await Fixture(Build("/PageMode /UseThumbs", true), secondPdf: true);
        var result = await new PackagePdfValidator(new LaterLimitInspector(), standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.Checks, check => check.RuleId == RuleId).Status);
        Assert.Contains(result.Checks.SelectMany(item => item.Findings), item => item.Code == "PDF_INSPECTION_LIMIT");
    }

    [Fact]
    public async Task PreCancelledCallPropagates()
    {
        var fixture = await Fixture(Build("/PageMode /UseThumbs", true)); using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => new FdaPdfOpeningViewRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token));
    }

    private sealed class LaterLimitInspector : IPackagePdfInspector
    {
        private int _count;
        public string EngineVersion => "later-limit-opening-view-fixture";
        public PackagePdfFacts Inspect(Stream stream, string logicalPath, PackageReadLimits limits, CancellationToken cancellationToken)
        {
            if (_count++ > 0) throw new PdfInspectionLimitException("Later document limit.");
            return new PdfPigPackageInspector().Inspect(stream, logicalPath, limits, cancellationToken);
        }
    }

    private static byte[] Build(string catalog, bool bookmarks, string? root = null, string? item = null) => PdfPigPackageInspectorTests.Build("/Dest [3 0 R /Fit]",
        catalog + (bookmarks ? " /Outlines 7 0 R" : ""),
        root ?? "<< /Type /Outlines /First 8 0 R /Last 8 0 R /Count 1 >>",
        item ?? "<< /Title (Section) /Parent 7 0 R /Dest [3 0 R /Fit] >>", "/UseNone");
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
        public string SourceId => "fda5045";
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
