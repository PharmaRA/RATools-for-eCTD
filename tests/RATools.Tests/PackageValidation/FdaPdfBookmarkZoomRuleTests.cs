using System.Globalization;
using System.Security.Cryptography;
using RATools.Application.PackageValidation;
using RATools.Application.Publishing.Validation.Pdf;
using RATools.Application.Standards;
using RATools.Domain.PackageValidation;
using RATools.Domain.Standards;
using RATools.Infrastructure.PackageValidation;
using RATools.Infrastructure.Persistence.InMemory;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace RATools.Tests.PackageValidation;

public sealed class FdaPdfBookmarkZoomRuleTests
{
    private const string RuleId = "FDA47-5117";

    [Theory]
    [InlineData("[3 0 R /Fit]", "FitPage")]
    [InlineData("[3 0 R /FitH null]", "FitWidth")]
    [InlineData("[3 0 R /FitV 10]", "FitHeight")]
    [InlineData("[3 0 R /FitB]", "FitBoundingBox")]
    [InlineData("[3 0 R /FitBH null]", "FitBoundingWidth")]
    [InlineData("[3 0 R /FitBV 10]", "FitBoundingHeight")]
    [InlineData("[3 0 R /FitR 0 0 10 20]", "FitRectangle")]
    [InlineData("[3 0 R /XYZ null null 1.25]", "FixedFactor")]
    public async Task OriginalDirectBookmarkDestinationReportsNoninheritance(string destination, string expected)
    {
        var result = await Run(await Fixture(DirectBookmark(destination)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.True(facts.Basics.HasBookmarks);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal(expected, Assert.Single(check.Findings).Actual);
        Assert.Equal("outline[1]/Dest", Assert.Single(check.Findings).Location.FieldPath);
    }

    [Theory]
    [InlineData("[3 0 R /XYZ null null 0]")]
    [InlineData("[3 0 R /XYZ null null null]")]
    [InlineData("[3 0 R /XYZ null null -1]")]
    [InlineData("[3 0 R /FitR 0 0 0 20]")]
    [InlineData("[3 0 R /FitR null 0 10 20]")]
    [InlineData("[2 0 R /Fit]")]
    [InlineData("[3 1 R /Fit]")]
    [InlineData("[99 0 R /Fit]")]
    [InlineData("[0 /Fit]")]
    [InlineData("[3 0 R /FitH 9 0 R]")]
    [InlineData("[3 0 R /Fit /Unknown]")]
    [InlineData("(Named)")]
    [InlineData("9 0 R")]
    public async Task DirectBookmarkKeepsInheritedAndUnknownDestinationsUnqualified(string destination)
    {
        var result = await Run(await Fixture(DirectBookmark(destination)));
        Assert.Empty(Assert.Single(result.Documents).Facts!.NonInheritingBookmarkZooms);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("/A null", "", "")]
    [InlineData("/AA null", "", "")]
    [InlineData("/SE null", "", "")]
    [InlineData("/A << /S /GoTo /D [3 0 R /Fit] >>", "", "")]
    [InlineData("/Dest [3 0 R /Fit]", "", "")]
    [InlineData("/D#65st [3 0 R /Fit]", "", "")]
    [InlineData("/Parent 7 0 R", "", "")]
    [InlineData("", "/Outlines 7 0 R", "")]
    [InlineData("", "/Pages 2 0 R", "")]
    [InlineData("", "", "/First 8 0 R")]
    public async Task DirectBookmarkRequiresUniqueOriginalTrees(string extra, string catalog, string root)
    {
        var result = await Run(await Fixture(DirectBookmark("[3 0 R /Fit]", extra, catalog, root)));
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
        Assert.Empty(Assert.Single(result.Documents).Facts!.NonInheritingBookmarkZooms);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("default-page")]
    [InlineData("default-tree")]
    [InlineData("false-page")]
    [InlineData("cancel-page")]
    [InlineData("false-tree")]
    [InlineData("cancel-tree")]
    [InlineData("changed")]
    [InlineData("io")]
    public void DirectBookmarkCallbacksRequireIndependentPageAndTreeQualification(string scenario)
    {
        using var stream = new MemoryStream(DirectBookmark("[3 0 R /Fit]"));
        using var document = PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        var reader = new PdfPigPackageBookmarkReader(value => value is IndirectReferenceToken reference
            ? document.Structure.GetObject(reference.Data)?.Data : value, new(), cancellation.Token,
            qualifyNamedDictionary: (_, _) => true,
            qualifyNamedCatalog: scenario == "default-tree" ? null : () =>
            {
                if (scenario == "cancel-tree") cancellation.Cancel();
                return scenario is not ("false-tree" or "cancel-tree");
            }, qualifyDirectPage: scenario == "default-page" ? null : _ =>
            {
                if (scenario == "cancel-page") cancellation.Cancel();
                if (scenario == "changed") throw new PackageInputChangedException("direct-bookmark-fixture");
                if (scenario == "io") throw new IOException("Original page unavailable.");
                return scenario is not ("false-page" or "cancel-page");
            });
        if (scenario == "changed") Assert.Throws<PackageInputChangedException>(() => reader.Read(document.Structure.Catalog.CatalogDictionary));
        else if (scenario is "cancel-page" or "cancel-tree") Assert.ThrowsAny<OperationCanceledException>(() => reader.Read(document.Structure.Catalog.CatalogDictionary));
        else { reader.Read(document.Structure.Catalog.CatalogDictionary); Assert.Empty(reader.NonInheritingZooms); }
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task DirectBookmarkRetainsAllowanceCancellationAndPartialReport(int allowance, CheckStatus expected)
    {
        var fixture = await Fixture(DirectBookmark("[3 0 R /Fit]"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, allowance); Assert.Equal(expected, run.Finish(true)!.Status);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    private static byte[] DirectBookmark(string destination, string extra = "", string catalog = "", string root = "") =>
        PdfPigPackageInspectorTests.Build("/Dest [3 0 R /XYZ null null null]", "/Outlines 7 0 R " + catalog,
            "<< /Type /Outlines /First 8 0 R /Last 8 0 R /Count 1 " + root + " >>",
            "<< /Title (direct bookmark) /Parent 7 0 R /Dest " + destination + " " + extra + " >>");

    [Theory]
    [InlineData("[3 0 R /Fit]", CheckStatus.Fail)]
    [InlineData("[3 0 R /FitH null]", CheckStatus.Fail)]
    [InlineData("[3 0 R /FitV 10]", CheckStatus.Fail)]
    [InlineData("[3 0 R /FitR 0 0 100 100]", CheckStatus.Fail)]
    [InlineData("[3 0 R /FitB]", CheckStatus.Fail)]
    [InlineData("[3 0 R /FitBH null]", CheckStatus.Fail)]
    [InlineData("[3 0 R /FitBV 10]", CheckStatus.Fail)]
    [InlineData("[3 0 R /XYZ null null 1]", CheckStatus.Fail)]
    [InlineData("[3 0 R /XYZ null null 0]", CheckStatus.NotEvaluated)]
    [InlineData("[3 0 R /XYZ null null null]", CheckStatus.NotEvaluated)]
    [InlineData("[3 0 R /FitR 0 0 0 100]", CheckStatus.NotEvaluated)]
    [InlineData("[3 0 R /FitR null 0 100 100]", CheckStatus.NotEvaluated)]
    [InlineData("[0 /Fit]", CheckStatus.NotEvaluated)]
    [InlineData("[2 0 R /Fit]", CheckStatus.NotEvaluated)]
    [InlineData("[3 1 R /Fit]", CheckStatus.NotEvaluated)]
    [InlineData("[99 0 R /Fit]", CheckStatus.NotEvaluated)]
    [InlineData("(named)", CheckStatus.NotEvaluated)]
    public async Task SameDocumentZoomRequiresQualifiedPage(string destination, CheckStatus expected)
    {
        var result = await Run(await Fixture(LocalBookmark(destination)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.True(facts.Basics.HasBookmarks);
        Assert.Equal(1, facts.QualifiedPageCount);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(expected, check.Status);
        Assert.Empty(facts.BookmarkFiles);
        if (expected == CheckStatus.Fail)
        {
            Assert.Single(facts.NonInheritingBookmarkZooms);
            Assert.Equal("outline[1]/A/D", Assert.Single(check.Findings).Location.FieldPath);
        }
        else
        {
            Assert.Empty(facts.NonInheritingBookmarkZooms);
            Assert.Empty(check.Findings);
        }
    }

    [Theory]
    [InlineData(" /F (target.pdf)")]
    [InlineData(" /Next << /S /GoTo /D [3 0 R /Fit] >>")]
    [InlineData(" /Type /Bogus")]
    [InlineData(" /Unknown true")]
    public async Task SameDocumentZoomDoesNotIgnoreAdditionalActionSemantics(string extra)
    {
        var result = await Run(await Fixture(LocalBookmark("[3 0 R /Fit]", extra)));
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("reject")]
    [InlineData("accept")]
    [InlineData("cancel-return")]
    [InlineData("cancel-throw")]
    [InlineData("input-change")]
    [InlineData("io")]
    [InlineData("limit")]
    public void SameDocumentZoomCallbackPreservesQualificationAndTerminalFailures(string scenario)
    {
        using var stream = new MemoryStream(LocalBookmark("[3 0 R /Fit]"));
        using var document = PdfDocument.Open(stream, new ParsingOptions { UseLenientParsing = false });
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        IToken? Resolve(IToken? value) => value is IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data)?.Data : value;
        bool Qualify(IndirectReferenceToken reference)
        {
            calls++;
            Assert.Equal(new UglyToad.PdfPig.Core.IndirectReference(3, 0), reference.Data);
            if (scenario is "cancel-return" or "cancel-throw") cancellation.Cancel();
            if (scenario is "io" or "cancel-throw") throw new IOException("Unavailable page evidence.");
            if (scenario == "input-change") throw new PackageInputChangedException("Captured input changed.");
            if (scenario == "limit") throw new PdfInspectionLimitException("Page qualification limit.");
            return scenario != "reject";
        }
        var reader = new PdfPigPackageBookmarkReader(Resolve, new(), cancellation.Token,
            qualifyLocalPage: scenario == "disabled" ? null : Qualify);
        if (scenario is "cancel-return" or "cancel-throw")
            Assert.ThrowsAny<OperationCanceledException>(() => reader.Read(document.Structure.Catalog.CatalogDictionary));
        else if (scenario == "input-change")
            Assert.Throws<PackageInputChangedException>(() => reader.Read(document.Structure.Catalog.CatalogDictionary));
        else
            Assert.Empty(reader.Read(document.Structure.Catalog.CatalogDictionary));
        Assert.Equal(scenario == "disabled" ? 0 : 1, calls);
        Assert.Equal(scenario == "accept" ? 1 : 0, reader.NonInheritingZooms.Count);
    }

    [Theory]
    [InlineData("page-parent")]
    [InlineData("page-count")]
    [InlineData("bookmark-parent")]
    [InlineData("bookmark-last")]
    public async Task SameDocumentZoomRequiresCompletePageAndOutlineIdentity(string variant)
    {
        var text = System.Text.Encoding.ASCII.GetString(LocalBookmark("[3 0 R /Fit]"));
        text = variant switch
        {
            "page-parent" => text.Replace("/Parent 2 0 R", "/Parent 9 0 R", StringComparison.Ordinal),
            "page-count" => text.Replace("/Kids [3 0 R] /Count 1", "/Kids [3 0 R] /Count 2", StringComparison.Ordinal),
            "bookmark-parent" => text.Replace("/Parent 7 0 R", "/Parent 1 0 R", StringComparison.Ordinal),
            _ => text.Replace("/Last 8 0 R", "/Last 9 0 R", StringComparison.Ordinal)
        };
        var result = await Run(await Fixture(System.Text.Encoding.ASCII.GetBytes(text)));
        var facts = Assert.Single(result.Documents).Facts!;
        if (variant == "page-parent") Assert.NotNull(facts.Basics.ParseError);
        else if (variant.StartsWith("bookmark", StringComparison.Ordinal)) Assert.Null(facts.Basics.ParseError);
        Assert.Empty(facts.NonInheritingBookmarkZooms);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(null, CheckStatus.NotEvaluated)]
    [InlineData("2013-04-29", CheckStatus.NotApplicable)]
    [InlineData("2016-09-20", CheckStatus.NotEvaluated)]
    [InlineData("2016-09-21", CheckStatus.Fail)]
    public async Task SameDocumentZoomRetainsSourceDate(string? date, CheckStatus expected)
    {
        var result = await Run(await Fixture(LocalBookmark("[3 0 R /Fit]"), date));
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Fact]
    public async Task SameDocumentZoomRetainsCaptureAllowanceCancellationAndPartialReport()
    {
        var fixture = await Fixture(LocalBookmark("[3 0 R /Fit]", " /Type /Action"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var unbound = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        unbound.Observe(document with { CapturedSha256 = new string('0', 64) }, 1);
        Assert.Equal(CheckStatus.NotEvaluated, unbound.Finish(false)!.Status);
        var exhausted = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        exhausted.Observe(document, 0);
        Assert.Equal(CheckStatus.NotEvaluated, exhausted.Finish(false)!.Status);
        using var cancellation = new CancellationTokenSource();
        RuleCheckResult? retained = null;
        var cancelled = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            result => { retained = result; if (result.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Single(retained!.Findings);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    private static byte[] LocalBookmark(string destination, string extra = "")
        => PdfPigPackageInspectorTests.Build("/Dest [3 0 R /XYZ null null null]", "/Outlines 7 0 R",
            "<< /Type /Outlines /First 8 0 R /Last 8 0 R /Count 1 >>",
            "<< /Title (bookmark) /Parent 7 0 R /A << /S /GoTo /D " + destination + extra + " >> >>");

    [Theory]
    [InlineData("[0 /Fit]", "FitPage")]
    [InlineData("[0 /XYZ null null 1.25]", "FixedFactor")]
    [InlineData("[0 /FitBH null]", "FitBoundingWidth")]
    [InlineData("[0 /FitR 0 0 100 100]", "FitRectangle")]
    [InlineData("[0 /FitH null]", "FitWidth")]
    [InlineData("[0 /FitV 10]", "FitHeight")]
    [InlineData("[0 /FitB]", "FitBoundingBox")]
    [InlineData("[0 /FitBV null]", "FitBoundingHeight")]
    public async Task NonvolatileFilespecKeepsExplicitBookmarkZoom(string destination, string actual)
    {
        var result = await Run(await Fixture(Build(destination,
            specification: "<< /Type /Filespec /F (target.pdf) /UF (target.pdf) /V false >>")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.True(facts.Basics.HasBookmarks);
        Assert.Equal("target.pdf", Assert.Single(facts.BookmarkFiles).FileSpecification);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal("outline[1]/A/D", finding.Location.FieldPath);
        Assert.Equal(actual, finding.Actual);
        Assert.Equal(ValidationSeverity.Warning, finding.Severity);
    }

    [Theory]
    [InlineData("false", 1)]
    [InlineData("9 0 R", 0)]
    public void NonvolatileZoomDoesNotPromoteIndirectFalse(string value, int expected)
    {
        var pdf = PdfPigPackageInspectorTests.Build("/Dest [3 0 R /XYZ null null null]", "/Outlines 7 0 R",
            "<< /Type /Outlines /First 8 0 R /Last 8 0 R /Count 1 >>",
            "<< /Title (bookmark) /Parent 7 0 R /A << /S /GoToR /F << /F (target.pdf) /V " + value + " >> /D [0 /Fit] >> >>",
            "false");
        using var stream = new MemoryStream(pdf);
        using var document = PdfDocument.Open(stream, new ParsingOptions { UseLenientParsing = false });
        IToken? Resolve(IToken? token) => token is IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data).Data : token;
        Assert.IsType<BooleanToken>(Resolve(new IndirectReferenceToken(new UglyToad.PdfPig.Core.IndirectReference(9, 0))));
        var reader = new PdfPigPackageBookmarkReader(Resolve, new(), CancellationToken.None);
        reader.Read(document.Structure.Catalog.CatalogDictionary);
        Assert.Equal(expected, reader.NonInheritingZooms.Count);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("0")]
    [InlineData("(false)")]
    [InlineData("/false")]
    [InlineData("[]")]
    [InlineData("6 0 R")]
    public async Task NonvolatileZoomDoesNotInferFalseFromOtherValues(string value)
    {
        var result = await Run(await Fixture(Build("[0 /Fit]", specification: "<< /F (target.pdf) /V " + value + " >>")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Empty(facts.NonInheritingBookmarkZooms);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("/FS /URL")]
    [InlineData("/EF << >>")]
    [InlineData("/RF << >>")]
    [InlineData("/DOS (target.pdf)")]
    [InlineData("/Mac (target.pdf)")]
    [InlineData("/Unix (target.pdf)")]
    [InlineData("/ID [(one) (two)]")]
    [InlineData("/Type /Other")]
    [InlineData("/UF (other.pdf)")]
    [InlineData("/UF null")]
    public async Task NonvolatileZoomKeepsOtherFileVariantsUnknown(string entries)
    {
        var result = await Run(await Fixture(Build("[0 /Fit]", specification: "<< /F (target.pdf) /V false " + entries + " >>")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Empty(facts.NonInheritingBookmarkZooms);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("[0 /XYZ null null 0]", "bookmark")]
    [InlineData("[0 /XYZ null null null]", "bookmark")]
    [InlineData("[0 /XYZ null null -1]", "bookmark")]
    [InlineData("[0 /Fit 1]", "bookmark")]
    [InlineData("[0 /FitR null 0 100 100]", "bookmark")]
    [InlineData("[0 /FitR 0 0 0 100]", "bookmark")]
    [InlineData("[0 /FitBH]", "bookmark")]
    [InlineData("[0 /FitBV false]", "bookmark")]
    [InlineData("[-1 /Fit]", "bookmark")]
    [InlineData("[0.5 /Fit]", "bookmark")]
    [InlineData("(named)", "bookmark")]
    [InlineData("[3 0 R /Fit]", "internal")]
    [InlineData("[0 /Fit]", "page-link")]
    [InlineData("[0 /Fit]", "open-action")]
    [InlineData("[0 /Fit]", "next-action")]
    [InlineData("[0 /Fit]", "conflict")]
    [InlineData("[0 /Fit]", "bad-parent")]
    [InlineData("[0 /Fit]", "wrong-type")]
    public async Task NonvolatileZoomKeepsDestinationAndScopeQualification(string destination, string scenario)
    {
        var result = await Run(await Fixture(Build(destination, scenario, "<< /F (target.pdf) /V false >>")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Empty(facts.NonInheritingBookmarkZooms);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        Assert.Equal(scenario == "page-link" ? CheckStatus.Fail : CheckStatus.NotEvaluated,
            Assert.Single(result.Checks, item => item.RuleId == "FDA47-5217").Status);
    }

    [Theory]
    [InlineData("2013-04-29", CheckStatus.NotApplicable)]
    [InlineData("2016-09-20", CheckStatus.NotEvaluated)]
    [InlineData("2016-09-21", CheckStatus.Fail)]
    [InlineData(null, CheckStatus.NotEvaluated)]
    public async Task NonvolatileZoomKeepsDateQualifiedPartialReport(string? date, CheckStatus expected)
    {
        var fixture = await Fixture(Build("[0 /Fit]", specification: "<< /F (target.pdf) /V false >>"), date);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(expected, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c")]
    [InlineData("113faa128d34ca5c2b99184da2cf4da2e4359403204289892720c1f73afcae2a")]
    public async Task NonvolatileZoomStillRequiresBothArchivedSources(string missingHash)
    {
        var result = await Run(await Fixture(Build("[0 /Fit]", specification: "<< /F (target.pdf) /V false >>"), missingHash: missingHash));
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task NonvolatileZoomKeepsCaptureAllowanceAndCancelledFailure(int remaining)
    {
        var fixture = await Fixture(Build("[0 /Fit]", specification: "<< /F (target.pdf) /V false >>"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status);
        Assert.Equal(remaining, run.FindingCount);
        var unbound = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        unbound.Observe(document with { CapturedSha256 = new string('0', 64) }, 1);
        Assert.Equal(CheckStatus.NotEvaluated, unbound.Finish(false)!.Status);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            result => { retained = result; if (result.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status); Assert.Single(retained.Findings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NonvolatileZoomKeepsReaderBudgetAndResolverCancellation(bool cancel)
    {
        using var stream = new MemoryStream(Build("[0 /Fit]", specification: "<< /F (target.pdf) /V false >>"));
        using var document = PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        var reader = new PdfPigPackageBookmarkReader(value =>
        {
            if (cancel) cancellation.Cancel();
            return value is IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data).Data : value;
        }, new() { MaxPdfObjects = cancel ? 500000 : 1 }, cancellation.Token);
        if (cancel) Assert.ThrowsAny<OperationCanceledException>(() => reader.Read(document.Structure.Catalog.CatalogDictionary));
        else { reader.Read(document.Structure.Catalog.CatalogDictionary); Assert.Empty(reader.NonInheritingZooms); }
    }

    [Theory]
    [InlineData("[0 /FitR -10 -20 100 200]", "bookmark", "FitRectangle")]
    [InlineData("[0 /FitB]", "bookmark", "FitBoundingBox")]
    [InlineData("[0 /FitBH null]", "bookmark", "FitBoundingWidth")]
    [InlineData("[0 /FitBV 100]", "bookmark", "FitBoundingHeight")]
    [InlineData("[0 /FitR 0 0 100 100]", "file-dictionary", "FitRectangle")]
    [InlineData("[0 /FitBV null]", "file-dictionary", "FitBoundingHeight")]
    public async Task BoxFitBookmarkDoesNotInheritMagnification(string destination, string scenario, string actual)
    {
        var result = await Run(await Fixture(Build(destination, scenario)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.True(facts.Basics.HasBookmarks);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal("outline[1]/A/D", finding.Location.FieldPath);
        Assert.Equal(actual, finding.Actual);
        Assert.Equal(ValidationSeverity.Warning, finding.Severity);
    }

    [Theory]
    [InlineData("[0 /FitR null 0 100 100]", "bookmark")]
    [InlineData("[0 /FitR 0 null 100 100]", "bookmark")]
    [InlineData("[0 /FitR 0 0 null 100]", "bookmark")]
    [InlineData("[0 /FitR 0 0 100 null]", "bookmark")]
    [InlineData("[0 /FitR 0 0 100]", "bookmark")]
    [InlineData("[0 /FitR 0 0 100 100 1]", "bookmark")]
    [InlineData("[0 /FitR 0 0 0 100]", "bookmark")]
    [InlineData("[0 /FitR 100 0 0 100]", "bookmark")]
    [InlineData("[0 /FitR 0 100 100 0]", "bookmark")]
    [InlineData("[0 /FitR (0) 0 100 100]", "bookmark")]
    [InlineData("[0 /FitB 0]", "bookmark")]
    [InlineData("[0 /FitBH]", "bookmark")]
    [InlineData("[0 /FitBV null 1]", "bookmark")]
    [InlineData("[0 /FitBH (0)]", "bookmark")]
    [InlineData("[0 /FitBV false]", "bookmark")]
    [InlineData("[-1 /FitB]", "bookmark")]
    [InlineData("[0.5 /FitBH null]", "bookmark")]
    [InlineData("[3 0 R /FitB]", "internal")]
    [InlineData("[0 /FitB]", "next-action")]
    [InlineData("[0 /FitR 0 0 100 100]", "conflict")]
    [InlineData("[0 /FitBH null]", "bad-parent")]
    [InlineData("[0 /FitBV 0]", "wrong-type")]
    [InlineData("[0 /FitB]", "no-file")]
    [InlineData("[0 /FitBH null]", "page-link")]
    [InlineData("[0 /FitBV null]", "open-action")]
    public async Task BoxFitKeepsParametersAndBookmarkIdentity(string destination, string scenario)
    {
        var result = await Run(await Fixture(Build(destination, scenario)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Empty(facts.NonInheritingBookmarkZooms);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        Assert.Equal(scenario == "page-link" ? CheckStatus.Fail : CheckStatus.NotEvaluated,
            Assert.Single(result.Checks, item => item.RuleId == "FDA47-5217").Status);
    }

    [Theory]
    [InlineData("<< /F (target.pdf) /UF (other.pdf) >>")]
    [InlineData("<< /F (target.pdf) /FS /URL >>")]
    [InlineData("<< /F (target.pdf) /EF << >> >>")]
    [InlineData("<< /F (target.pdf) /DOS (target.pdf) >>")]
    public async Task BoxFitKeepsFileSpecificationQualification(string specification)
    {
        var result = await Run(await Fixture(Build("[0 /FitB]", specification: specification)));
        Assert.Empty(Assert.Single(result.Documents).Facts!.NonInheritingBookmarkZooms);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("2016-09-20", CheckStatus.NotEvaluated)]
    [InlineData("2016-09-21", CheckStatus.Fail)]
    [InlineData(null, CheckStatus.NotEvaluated)]
    public async Task BoxFitKeepsDateQualifiedPartialReport(string? date, CheckStatus expected)
    {
        var fixture = await Fixture(Build("[0 /FitR 0 0 100 100]"), date);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(expected, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("[0 /FitR 0 0 100 100]")]
    [InlineData("[0 /FitB]")]
    [InlineData("[0 /FitBH null]")]
    [InlineData("[0 /FitBV null]")]
    public async Task BoxFitKeepsAllowanceAndCancelledFailure(string destination)
    {
        var fixture = await Fixture(Build(destination));
        var document = Assert.Single((await Run(fixture)).Documents);
        foreach (var remaining in new[] { 0, 1 })
        {
            var run = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            run.Observe(document, remaining);
            Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status);
            Assert.Equal(remaining, run.FindingCount);
        }
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            result => { retained = result; if (result.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status); Assert.Single(retained.Findings);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ConflictingBoxKindsKeepAnIndependentBookmark(bool reverse, bool independent)
    {
        var fixture = await Fixture(Build("[0 /FitB]"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var zooms = new List<PdfBookmarkZoom> { new("outline[1]/A/D", PdfBookmarkZoomKind.FitBoundingBox),
            new("outline[1]/A/D", PdfBookmarkZoomKind.FitRectangle) };
        if (independent) zooms.Add(new("outline[2]/A/D", PdfBookmarkZoomKind.FitBoundingHeight));
        if (reverse) zooms.Reverse();
        var facts = new PackagePdfFacts(document.Facts!.Basics, [], [], true, true,
            contentProcessing: PdfContentProcessingStatus.Processed, nonInheritingBookmarkZooms: zooms);
        var run = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document with { Facts = facts }, 1);
        Assert.Equal(independent ? CheckStatus.Fail : CheckStatus.NotEvaluated, run.Finish(false)!.Status);
        Assert.Equal(independent ? 1 : 0, run.FindingCount);
        if (independent) Assert.Equal("outline[2]/A/D", Assert.Single(run.Finish(false)!.Findings).Location.FieldPath);
    }

    [Theory]
    [InlineData("[0 /FitH 0]", "bookmark", "FitWidth")]
    [InlineData("[0 /FitH null]", "bookmark", "FitWidth")]
    [InlineData("[0 /FitV -10]", "bookmark", "FitHeight")]
    [InlineData("[0 /FitV null]", "bookmark", "FitHeight")]
    [InlineData("[0 /FitH null]", "file-dictionary", "FitWidth")]
    [InlineData("[0 /FitV 100]", "file-dictionary", "FitHeight")]
    public async Task AxisFitBookmarkDoesNotInheritMagnification(string destination, string scenario, string actual)
    {
        var result = await Run(await Fixture(Build(destination, scenario)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.True(facts.Basics.HasBookmarks);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal("outline[1]/A/D", finding.Location.FieldPath);
        Assert.Equal(actual, finding.Actual);
        Assert.Equal(ValidationSeverity.Warning, finding.Severity);
    }

    [Theory]
    [InlineData("[0 /FitH]", "bookmark")]
    [InlineData("[0 /FitV]", "bookmark")]
    [InlineData("[0 /FitH 0 1]", "bookmark")]
    [InlineData("[0 /FitV null 1]", "bookmark")]
    [InlineData("[0 /FitH (0)]", "bookmark")]
    [InlineData("[0 /FitV false]", "bookmark")]
    [InlineData("[0 /FitH /zero]", "bookmark")]
    [InlineData("[0 /FitV []]", "bookmark")]
    [InlineData("[-1 /FitH null]", "bookmark")]
    [InlineData("[0.5 /FitV 0]", "bookmark")]
    [InlineData("[3 0 R /FitH null]", "internal")]
    [InlineData("[0 /FitV null]", "next-action")]
    [InlineData("[0 /FitH 0]", "conflict")]
    [InlineData("[0 /FitV 0]", "bad-parent")]
    [InlineData("[0 /FitH null]", "wrong-type")]
    [InlineData("[0 /FitV null]", "no-file")]
    [InlineData("[0 /FitH 0]", "page-link")]
    [InlineData("[0 /FitV 0]", "open-action")]
    [InlineData("[0 /FitBH]", "bookmark")]
    [InlineData("[0 /FitBV]", "bookmark")]
    public async Task AxisFitKeepsParameterIdentityAndScopeBoundaries(string destination, string scenario)
    {
        var result = await Run(await Fixture(Build(destination, scenario)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Empty(facts.NonInheritingBookmarkZooms);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        Assert.Equal(scenario == "page-link" ? CheckStatus.Fail : CheckStatus.NotEvaluated,
            Assert.Single(result.Checks, item => item.RuleId == "FDA47-5217").Status);
    }

    [Theory]
    [InlineData("[0 /FitH null]", "<< /F (target.pdf) /UF (other.pdf) >>")]
    [InlineData("[0 /FitV 0]", "<< /F (target.pdf) /FS /URL >>")]
    [InlineData("[0 /FitH 0]", "<< /F (target.pdf) /EF << >> >>")]
    [InlineData("[0 /FitV null]", "<< /F (target.pdf) /DOS (target.pdf) >>")]
    public async Task AxisFitCannotBypassFileSpecificationQualification(string destination, string specification)
    {
        var result = await Run(await Fixture(Build(destination, specification: specification)));
        Assert.Empty(Assert.Single(result.Documents).Facts!.NonInheritingBookmarkZooms);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("[0 /FitH null]", "2016-09-20", CheckStatus.NotEvaluated)]
    [InlineData("[0 /FitV 0]", "2016-09-21", CheckStatus.Fail)]
    [InlineData("[0 /FitH 0]", null, CheckStatus.NotEvaluated)]
    public async Task AxisFitKeepsDateQualifiedPartialReport(string destination, string? date, CheckStatus expected)
    {
        var fixture = await Fixture(Build(destination), date);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(expected, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("[0 /FitH null]", 0)]
    [InlineData("[0 /FitH null]", 1)]
    [InlineData("[0 /FitV 0]", 0)]
    [InlineData("[0 /FitV 0]", 1)]
    public async Task AxisFitKeepsAllowanceAndCancelledFailure(string destination, int remaining)
    {
        var fixture = await Fixture(Build(destination));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status);
        Assert.Equal(remaining, run.FindingCount);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            result => { retained = result; if (result.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status); Assert.Single(retained.Findings);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ConflictingAxisKindsDoNotAuthorizeFinding(bool heightFirst, bool independent)
    {
        var fixture = await Fixture(Build("[0 /FitH null]"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var width = new PdfBookmarkZoom("outline[1]/A/D", PdfBookmarkZoomKind.FitWidth);
        var height = width with { Kind = PdfBookmarkZoomKind.FitHeight };
        var zooms = heightFirst ? new List<PdfBookmarkZoom> { height, width } : [width, height];
        if (independent) zooms.Add(new("outline[2]/A/D", PdfBookmarkZoomKind.FitHeight));
        var facts = new PackagePdfFacts(document.Facts!.Basics, [], [], true, true,
            contentProcessing: PdfContentProcessingStatus.Processed, nonInheritingBookmarkZooms: zooms);
        var run = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document with { Facts = facts }, 1);
        Assert.Equal(independent ? CheckStatus.Fail : CheckStatus.NotEvaluated, run.Finish(false)!.Status);
        Assert.Equal(independent ? 1 : 0, run.FindingCount);
        if (independent) Assert.Equal("outline[2]/A/D", Assert.Single(run.Finish(false)!.Findings).Location.FieldPath);
    }

    [Theory]
    [InlineData("[0 /Fit]")]
    [InlineData("[0 /XYZ null null 1.25]")]
    public async Task QualifiedFileDictionaryKeepsExplicitBookmarkZoom(string destination)
    {
        var result = await Run(await Fixture(Build(destination, "file-dictionary")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Single(facts.BookmarkFiles);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal("outline[1]/A/D", Assert.Single(check.Findings).Location.FieldPath);
    }

    [Theory]
    [InlineData("<< /Type /Filespec /F (target.pdf) >>", CheckStatus.Fail)]
    [InlineData("<< /F (target.pdf) /UF (target.pdf) >>", CheckStatus.Fail)]
    [InlineData("<< /F <7461726765742E706466> >>", CheckStatus.Fail)]
    [InlineData("<< /F (target.pdf) /UF (other.pdf) >>", CheckStatus.NotEvaluated)]
    [InlineData("<< /F (target.pdf) /UF null >>", CheckStatus.NotEvaluated)]
    [InlineData("<< /F (target.pdf) /UF 99 0 R >>", CheckStatus.NotEvaluated)]
    [InlineData("<< /F (target.pdf) /Type /Other >>", CheckStatus.NotEvaluated)]
    [InlineData("<< /F null >>", CheckStatus.NotEvaluated)]
    [InlineData("<< /F 99 0 R >>", CheckStatus.NotEvaluated)]
    [InlineData("<< /UF (target.pdf) >>", CheckStatus.NotEvaluated)]
    [InlineData("<< /F (target.pdf) /FS /URL >>", CheckStatus.NotEvaluated)]
    [InlineData("<< /F (target.pdf) /EF << >> >>", CheckStatus.NotEvaluated)]
    [InlineData("<< /F (target.pdf) /DOS (target.pdf) >>", CheckStatus.NotEvaluated)]
    [InlineData("<< /F (target.pdf) /V false >>", CheckStatus.Fail)]
    public async Task FileDictionaryMustHaveUnambiguousQualifiedIdentity(string specification, CheckStatus expected)
    {
        var result = await Run(await Fixture(Build("[0 /XYZ null null 1]", specification: specification)));
        var facts = Assert.Single(result.Documents).Facts!;
        if (specification.Contains("99 0 R", StringComparison.Ordinal)) Assert.NotNull(facts.Basics.ParseError);
        else Assert.Null(facts.Basics.ParseError);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, facts.NonInheritingBookmarkZooms.Count);
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("<< /F (target.pdf) >>", 1)]
    [InlineData("<< /F (target.pdf) /UF 99 0 R >>", 0)]
    [InlineData("<< /F 99 0 R >>", 0)]
    public void SupplementalReaderDoesNotTreatUnresolvedFileIdentityAsQualified(string specification, int count)
    {
        using var stream = new MemoryStream(Build("[0 /XYZ null null 1]", specification: specification));
        using var document = PdfDocument.Open(stream, new ParsingOptions { UseLenientParsing = false });
        IToken? Resolve(IToken? value) => value is not IndirectReferenceToken reference ? value :
            reference.Data == new UglyToad.PdfPig.Core.IndirectReference(99, 0) ? null : document.Structure.GetObject(reference.Data)?.Data;
        var reader = new PdfPigPackageBookmarkReader(Resolve, new(), CancellationToken.None);
        reader.Read(document.Structure.Catalog.CatalogDictionary);
        Assert.Equal(count, reader.NonInheritingZooms.Count);
    }

    [Theory]
    [InlineData("[0 /XYZ null null 0]", "bookmark")]
    [InlineData("[0 /XYZ null null null]", "bookmark")]
    [InlineData("[0 /XYZ null null -1]", "bookmark")]
    [InlineData("[0 /XYZ /bad null 1]", "bookmark")]
    [InlineData("[0 /Fit 1]", "bookmark")]
    [InlineData("[0 /Fit]", "internal")]
    [InlineData("[0 /Fit]", "page-link")]
    [InlineData("[0 /Fit]", "open-action")]
    [InlineData("[0 /Fit]", "next-action")]
    [InlineData("[0 /Fit]", "conflict")]
    [InlineData("[0 /Fit]", "bad-parent")]
    public async Task FileDictionaryDoesNotBypassDestinationAndBookmarkQualification(string destination, string scenario)
    {
        var result = await Run(await Fixture(Build(destination, scenario, "<< /F (target.pdf) >>")));
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
        Assert.Empty(Assert.Single(result.Documents).Facts!.NonInheritingBookmarkZooms);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task DictionaryZoomHonorsAllowanceAndCancellation(int remaining, CheckStatus expected)
    {
        var fixture = await Fixture(Build("[0 /Fit]", "file-dictionary")); var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining); Assert.Equal(expected, run.Finish(true)!.Status);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            result => { retained = result; if (result.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status); Assert.Single(retained.Findings);
    }

    [Fact]
    public async Task DictionaryZoomFailureRemainsPartialInReport()
    {
        var fixture = await Fixture(Build("[0 /Fit]", "file-dictionary"));
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("[0 /Fit]", "bookmark", CheckStatus.Fail)]
    [InlineData("[0 /XYZ null null 1]", "bookmark", CheckStatus.Fail)]
    [InlineData("[0 /XYZ 0 10 1.5]", "bookmark", CheckStatus.Fail)]
    [InlineData("[0 /XYZ null null 0]", "bookmark", CheckStatus.NotEvaluated)]
    [InlineData("[0 /XYZ null null null]", "bookmark", CheckStatus.NotEvaluated)]
    [InlineData("[0 /XYZ null null -1]", "bookmark", CheckStatus.NotEvaluated)]
    [InlineData("[0 /XYZ null null]", "bookmark", CheckStatus.NotEvaluated)]
    [InlineData("[0 /XYZ null null (1)]", "bookmark", CheckStatus.NotEvaluated)]
    [InlineData("[0 /XYZ /bad null 1]", "bookmark", CheckStatus.NotEvaluated)]
    [InlineData("[0 /Fit 1]", "bookmark", CheckStatus.NotEvaluated)]
    [InlineData("[0 /FitH]", "bookmark", CheckStatus.NotEvaluated)]
    [InlineData("(named)", "bookmark", CheckStatus.NotEvaluated)]
    [InlineData("[-1 /Fit]", "bookmark", CheckStatus.NotEvaluated)]
    [InlineData("[0.5 /Fit]", "bookmark", CheckStatus.NotEvaluated)]
    [InlineData("[0 /Fit]", "page-link", CheckStatus.NotEvaluated)]
    [InlineData("[0 /Fit]", "open-action", CheckStatus.NotEvaluated)]
    [InlineData("[3 0 R /Fit]", "internal", CheckStatus.NotEvaluated)]
    [InlineData("[0 /Fit]", "next-action", CheckStatus.NotEvaluated)]
    [InlineData("[0 /Fit]", "conflict", CheckStatus.NotEvaluated)]
    [InlineData("[0 /Fit]", "bad-parent", CheckStatus.NotEvaluated)]
    [InlineData("[0 /Fit]", "wrong-type", CheckStatus.NotEvaluated)]
    [InlineData("[0 /Fit]", "no-file", CheckStatus.NotEvaluated)]
    [InlineData("[0 /Fit]", "file-dictionary", CheckStatus.Fail)]
    public async Task ExplicitZoomSettingIsDistinctFromInheritedOrUnknownSetting(string destination, string scenario, CheckStatus expected)
    {
        var result = await Run(await Fixture(Build(destination, scenario)));
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(expected, check.Status);
        if (expected == CheckStatus.Fail)
        {
            var finding = Assert.Single(check.Findings);
            Assert.Equal(ValidationSeverity.Warning, finding.Severity);
            Assert.Equal("0001/report.pdf", finding.Location.LogicalPath);
            Assert.Equal("Ensure that all bookmarks are set to 'Inherit Zoom'.", finding.RecommendedAction);
        }
        else Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("2013-04-29", CheckStatus.NotApplicable)]
    [InlineData("2013-04-30", CheckStatus.NotEvaluated)]
    [InlineData("2016-09-20", CheckStatus.NotEvaluated)]
    [InlineData("2016-09-21", CheckStatus.Fail)]
    [InlineData(null, CheckStatus.NotEvaluated)]
    public async Task PolicyQualificationIsDateBound(string? date, CheckStatus expected)
    {
        var result = await Run(await Fixture(Build("[0 /Fit]"), date));
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("[0 /Fit]", PdfBookmarkZoomKind.FitPage)]
    [InlineData("[0 /XYZ null null 2]", PdfBookmarkZoomKind.FixedFactor)]
    [InlineData("[0 /XYZ null null 0]", PdfBookmarkZoomKind.Unknown)]
    [InlineData("[0 /XYZ null null null]", PdfBookmarkZoomKind.Unknown)]
    [InlineData("[0 /XYZ /bad null 2]", PdfBookmarkZoomKind.Unknown)]
    public void AdapterRetainsOnlyQualifiedNonInheritingSettings(string destination, PdfBookmarkZoomKind expected)
    {
        using var stream = new MemoryStream(Build(destination));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError);
        if (expected == PdfBookmarkZoomKind.Unknown) Assert.Empty(facts.NonInheritingBookmarkZooms);
        else Assert.Equal(expected, Assert.Single(facts.NonInheritingBookmarkZooms).Kind);
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("legacy")]
    [InlineData("no-bookmarks")]
    [InlineData("parse")]
    [InlineData("encrypted")]
    [InlineData("no-pages")]
    [InlineData("unknown-kind")]
    [InlineData("invalid-kind")]
    [InlineData("no-independent-fact")]
    public async Task UnboundOrContradictoryFactsCannotProveNonInheritedZoom(string scenario)
    {
        var fixture = await Fixture(Build("[0 /Fit]"));
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.pdf");
        var basics = new PdfInspectionResult("1.4", scenario == "encrypted", false, true, true, [], scenario != "no-bookmarks", [],
            PageCount: scenario == "no-pages" ? null : 1, ParseError: scenario == "parse" ? "opaque" : null);
        var facts = new PackagePdfFacts(basics, [], [], true, true,
            contentProcessing: scenario == "legacy" ? PdfContentProcessingStatus.Unknown : PdfContentProcessingStatus.Processed,
            nonInheritingBookmarkZooms: scenario == "no-independent-fact" ? [] : [new("outline[1]/A/D", scenario == "unknown-kind" ? PdfBookmarkZoomKind.Unknown : scenario == "invalid-kind" ? (PdfBookmarkZoomKind)99 : PdfBookmarkZoomKind.FitPage)]);
        var run = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(file.LogicalPath, facts, scenario == "hash" ? new string('0', 64) : file.Sha256), 10);
        Assert.Equal(CheckStatus.NotEvaluated, run.Finish(false)!.Status); Assert.Equal(0, run.FindingCount);
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task FindingAllowanceAndRepeatedObservationAreBounded(int remaining, CheckStatus expected)
    {
        var fixture = await Fixture(Build("[0 /XYZ null null 1]")); var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining); run.Observe(document, 10);
        Assert.Equal(expected, run.Finish(true)!.Status); Assert.Equal(remaining, run.FindingCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationRetainsInitialUnknownOrKnownFailure(bool afterFailure)
    {
        var fixture = await Fixture(Build("[0 /XYZ null null 1]")); var document = Assert.Single((await Run(fixture)).Documents);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            var run = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
                result => { retained = result; if (!afterFailure || result.Status == CheckStatus.Fail) cancellation.Cancel(); });
            run.Observe(document, 10);
        });
        Assert.Equal(afterFailure ? CheckStatus.Fail : CheckStatus.NotEvaluated, retained!.Status);
    }

    [Theory]
    [InlineData(4, CheckStatus.NotEvaluated)]
    [InlineData(5, CheckStatus.NotEvaluated)]
    [InlineData(6, CheckStatus.Fail)]
    public async Task SharedBudgetOnlyRetainsAllocatedFindings(int limit, CheckStatus expected)
    {
        var result = await Run(await Fixture(Build("[0 /XYZ null null 1]"), limits: new() { MaxXmlFindings = limit }));
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        Assert.Equal(limit >= 5 ? CheckStatus.Fail : CheckStatus.NotEvaluated,
            Assert.Single(result.Checks, item => item.RuleId == "FDA47-5100").Status);
        Assert.True(result.Checks.Sum(item => item.Findings.Count) <= limit);
        Assert.Contains(result.Checks.SelectMany(item => item.Findings), item => item.Code == "PDF_INSPECTION_LIMIT");
    }

    [Theory]
    [InlineData(false, CheckStatus.NotApplicable)]
    [InlineData(true, CheckStatus.NotEvaluated)]
    public async Task NoPdfAndUnreadableSourceAreDifferent(bool broken, CheckStatus expected)
    {
        var result = await Run(await Fixture(broken ? "broken"u8.ToArray() : null));
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c")]
    [InlineData("113faa128d34ca5c2b99184da2cf4da2e4359403204289892720c1f73afcae2a")]
    public async Task BothArchivedSourcesAreRequired(string missingHash)
    {
        var result = await Run(await Fixture(Build("[0 /Fit]"), missingHash: missingHash));
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Fact]
    public async Task PartialReportRetainsLocatedFailure()
    {
        var fixture = await Fixture(Build("[0 /Fit]"));
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(CheckStatus.Fail, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    private static Task<PackagePdfInspection> Run(FixtureData fixture) => new PackagePdfValidator(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ConflictingZoomKindsCannotAuthorizeFinding(bool fitFirst, bool independent)
    {
        var fixture = await Fixture(Build("[0 /Fit]"));
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.pdf");
        var fit = new PdfBookmarkZoom("outline[1]/A/D", PdfBookmarkZoomKind.FitPage);
        var unknown = fit with { Kind = PdfBookmarkZoomKind.Unknown };
        var zooms = fitFirst ? new List<PdfBookmarkZoom> { fit, unknown } : [unknown, fit];
        if (independent) zooms.Add(new("outline[2]/A/D", PdfBookmarkZoomKind.FixedFactor));
        var basics = new PdfInspectionResult("1.4", false, false, true, true, [], true, [], PageCount: 1);
        var facts = new PackagePdfFacts(basics, [], [], true, true, contentProcessing: PdfContentProcessingStatus.Processed, nonInheritingBookmarkZooms: zooms);
        var run = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(file.LogicalPath, facts, file.Sha256), 10);
        var check = run.Finish(false)!;
        Assert.Equal(independent ? CheckStatus.Fail : CheckStatus.NotEvaluated, check.Status);
        Assert.Equal(independent ? 1 : 0, check.Findings.Count);
        if (independent)
        {
            var finding = Assert.Single(check.Findings);
            Assert.Equal("outline[2]/A/D", finding.Location.FieldPath);
            Assert.Equal("FixedFactor", finding.Actual);
        }
        foreach (var remaining in new[] { 0, 1 })
        {
            var bounded = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            bounded.Observe(new(file.LogicalPath, facts, file.Sha256), remaining);
            Assert.Equal(independent ? remaining : 0, bounded.FindingCount);
        }
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("", 1)]
    [InlineData(" ", 1)]
    [InlineData("outline[1]/A/D", 0)]
    [InlineData("outline[2]/A/D", 2)]
    public async Task DuplicateOrUnlocatedZoomsDoNotAuthorizeExtraFindings(string? otherPath, int expected)
    {
        var fixture = await Fixture(Build("[0 /Fit]"));
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.pdf");
        var basics = new PdfInspectionResult("1.4", false, false, true, true, [], true, [], PageCount: 1);
        var facts = new PackagePdfFacts(basics, [], [], true, true, contentProcessing: PdfContentProcessingStatus.Processed,
            nonInheritingBookmarkZooms: [new(otherPath!, PdfBookmarkZoomKind.FitPage), new("outline[1]/A/D", PdfBookmarkZoomKind.FitPage)]);
        var run = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(file.LogicalPath, facts, file.Sha256), 10);
        Assert.Equal(expected, run.FindingCount);
        Assert.Equal(expected > 0 ? CheckStatus.Fail : CheckStatus.NotEvaluated, run.Finish(false)!.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IncompleteZoomUniquenessScanCannotPublish(bool conflictLast)
    {
        var baseline = await Fixture(Build("[0 /Fit]"));
        var fixture = await Fixture(Build("[0 /Fit]"), limits: new PackageReadLimits { MaxPdfObjects = baseline.Input.Packages.Target.Manifest.Files.Count + 3 });
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.pdf");
        var basics = new PdfInspectionResult("1.4", false, false, true, true, [], true, [], PageCount: 1);
        var facts = new PackagePdfFacts(basics, [], [], true, true, contentProcessing: PdfContentProcessingStatus.Processed,
            nonInheritingBookmarkZooms: [new("outline[1]/A/D", PdfBookmarkZoomKind.FitPage), new("outline[2]/A/D", PdfBookmarkZoomKind.FixedFactor),
                new(conflictLast ? "outline[1]/A/D" : "outline[3]/A/D", PdfBookmarkZoomKind.Unknown)]);
        var run = new FdaPdfBookmarkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(file.LogicalPath, facts, file.Sha256), 10);
        Assert.Equal(CheckStatus.NotEvaluated, run.Finish(false)!.Status);
        Assert.Equal(0, run.FindingCount);
    }
    private sealed record FixtureData(PackageDeliveryInput Input, PackageFileInspection Files, PackageStandardsContext Context);
    private static async Task<FixtureData> Fixture(byte[]? pdf, string? date = "2026-11-26", PackageReadLimits? limits = null, string? missingHash = null)
    {
        var snapshot = await new StandardsSnapshotService(new InMemoryStandardsSnapshotStore(), new FdaEctd322StandardsProfileProvider()).CaptureAsync("us-fda-ectd-3.2.2");
        if (missingHash is not null)
        {
            Assert.Contains(snapshot.Resources, item => item.Sha256 == missingHash);
            snapshot = StandardsProfileSnapshot.Create(snapshot.Descriptor with { Provenance = snapshot.Descriptor.Provenance.Where(item => item.Sha256 != missingHash).ToArray() }, snapshot.Resources.Where(item => item.Sha256 != missingHash), snapshot.AcquiredUtc);
        }
        var context = PackageStandardsContext.FromSnapshot(snapshot, selectionDate: date is null ? null : DateOnly.Parse(date, CultureInfo.InvariantCulture));
        var capture = new Capture(pdf, limits ?? new());
        var packages = new PackageInputSet(capture, new(capture.Manifest.ApplicationId, "0001", []), []);
        var lifecycle = await new PackageLifecycleInspector(standards: context).InspectAsync(packages, PackageValidationCatalog.UsProfile);
        var input = new PackageDeliveryInput(packages);
        return new(input, await new PackageFileInspector(standards: context).InspectAsync(input, lifecycle), context);
    }
    private sealed class Capture : ICapturedPackageInput
    {
        private readonly Dictionary<string, byte[]> _files;
        public Capture(byte[]? pdf, PackageReadLimits limits)
        {
            Limits = limits; var app = Guid.NewGuid();
            var original = new PackageRegionalInspectionTests.MemoryInput(app, "0001", Fda47AttributeRulesTests.Valid(), PackageValidationCatalog.UsProfile);
            _files = original.Manifest.Files.ToDictionary(file => file.LogicalPath, file => { using var stream = original.OpenRead(file.LogicalPath); using var output = new MemoryStream(); stream.CopyTo(output); return output.ToArray(); }, StringComparer.Ordinal);
            if (pdf is not null) _files["0001/report.pdf"] = pdf;
            Manifest = new(app, "0001", _files.Select(file => new PackageInputFile(file.Key, file.Value.Length, Convert.ToHexString(SHA256.HashData(file.Value)).ToLowerInvariant(), Convert.ToHexString(MD5.HashData(file.Value)).ToLowerInvariant())), [], [], []);
        }
        public string SourceId => "fda5117";
        public PackageSourceKind SourceKind => PackageSourceKind.Directory;
        public PackageInputManifest Manifest { get; }
        public string? ArchiveSha256 => null;
        public string InputDigest => Manifest.Digest;
        public PackageReadLimits Limits { get; }
        public Stream OpenRead(string path) => new MemoryStream(_files[path], false);
        public Task VerifyUnchangedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static byte[] Build(string destination, string scenario = "bookmark", string? specification = null)
    {
        var file = scenario == "no-file" ? "" : scenario == "file-dictionary" ? " /F << /F (target.pdf) >>" : " /F (target.pdf)";
        if (specification is not null) file = " /F " + specification;
        var action = "<< /S /" + (scenario == "internal" ? "GoTo" : "GoToR") + file + " /D " + destination +
            (scenario == "next-action" ? " /Next << /S /GoToR /F (target.pdf) /D [0 /Fit] >>" : "") + (scenario == "wrong-type" ? " /Type /Bogus" : "") + " >>";
        if (scenario == "page-link") return PdfPigPackageInspectorTests.Build("/A " + action);
        if (scenario == "open-action") return PdfPigPackageInspectorTests.Build("/Dest [3 0 R /XYZ null null null]", "/OpenAction " + action);
        return PdfPigPackageInspectorTests.Build("/Dest [3 0 R /XYZ null null null]", "/Outlines 7 0 R",
            "<< /Type /Outlines /First 8 0 R /Last 8 0 R /Count 1 >>",
            "<< /Title (bookmark) /Parent " + (scenario == "bad-parent" ? "1" : "7") + " 0 R /A " + action + (scenario == "conflict" ? " /Dest [3 0 R /Fit]" : "") + " >>");
    }
}
