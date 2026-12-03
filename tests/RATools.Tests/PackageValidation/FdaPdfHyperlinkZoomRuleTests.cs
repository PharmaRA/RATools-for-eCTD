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
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace RATools.Tests.PackageValidation;

public sealed class FdaPdfHyperlinkZoomRuleTests
{
    private const string RuleId = "FDA47-5217";

    [Theory]
    [InlineData("[3 0 R /Fit]", "FitPage")]
    [InlineData("[3 0 R /FitH null]", "FitWidth")]
    [InlineData("[3 0 R /FitV 10]", "FitHeight")]
    [InlineData("[3 0 R /FitB]", "FitBoundingBox")]
    [InlineData("[3 0 R /FitBH null]", "FitBoundingWidth")]
    [InlineData("[3 0 R /FitBV 10]", "FitBoundingHeight")]
    [InlineData("[3 0 R /FitR 0 0 10 20]", "FitRectangle")]
    [InlineData("[3 0 R /XYZ null null 1.25]", "FixedFactor")]
    public async Task OriginalDirectDestinationZoomReportsNoninheritance(string destination, string expected)
    {
        var result = await Run(await Fixture(PdfPigPackageInspectorTests.Build("/Dest " + destination)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(1, facts.QualifiedPageCount);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal(expected, finding.Actual);
        Assert.Equal("page[1]/annotation[1]/Dest", finding.Location.FieldPath);
    }

    [Theory]
    [InlineData("[3 0 R /XYZ null null 0]")]
    [InlineData("[3 0 R /XYZ null null null]")]
    [InlineData("[3 0 R /XYZ null null -1]")]
    [InlineData("[3 0 R /FitR 10 0 0 20]")]
    [InlineData("[3 0 R /FitR null 0 10 20]")]
    [InlineData("[2 0 R /Fit]")]
    [InlineData("[3 1 R /Fit]")]
    [InlineData("[7 0 R /Fit]")]
    [InlineData("[0 /Fit]")]
    [InlineData("[3 0 R /FitH 7 0 R]")]
    [InlineData("[3 0 R /Fit /Unknown]")]
    [InlineData("(Named)")]
    [InlineData("7 0 R")]
    public async Task DirectDestinationKeepsInheritedUnknownAndWrongPageTargetsUnqualified(string destination)
    {
        var pdf = PdfPigPackageInspectorTests.Build("/Dest " + destination, "",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>");
        var result = await Run(await Fixture(pdf));
        Assert.Empty(Assert.Single(result.Documents).Facts!.NonInheritingHyperlinkZooms);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("/A null", "")]
    [InlineData("/AA null", "")]
    [InlineData("/A << /S /GoTo /D [3 0 R /Fit] >>", "")]
    [InlineData("/Dest [3 0 R /Fit]", "")]
    [InlineData("/D#65st [3 0 R /Fit]", "")]
    [InlineData("/Subtype /Link", "")]
    [InlineData("/P 2 0 R", "")]
    [InlineData("/F 2", "")]
    [InlineData("", "/Pages 2 0 R")]
    public async Task DirectDestinationRequiresUnambiguousOriginalAnnotation(string extra, string catalog)
    {
        var result = await Run(await Fixture(PdfPigPackageInspectorTests.Build("/Dest [3 0 R /Fit] " + extra, catalog)));
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
        Assert.Empty(Assert.Single(result.Documents).Facts!.NonInheritingHyperlinkZooms);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("default")]
    [InlineData("false-annotation")]
    [InlineData("cancel-annotation")]
    [InlineData("false-pages")]
    [InlineData("cancel-pages")]
    [InlineData("changed")]
    public void DirectDestinationCallbacksStayDefaultClosedAndPreserveFailures(string scenario)
    {
        using var stream = new MemoryStream(PdfPigPackageInspectorTests.Build("/Dest [3 0 R /Fit]"));
        using var document = PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        IToken? Resolve(IToken? value) => value is IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data)?.Data : value;
        var page = Assert.IsType<DictionaryToken>(document.Structure.GetObject(new(3, 0))!.Data);
        var reader = new PdfPigPackageHyperlinkReader(Resolve, new(), cancellation.Token,
            qualifyNamedDictionary: (_, _) =>
            {
                if (scenario == "cancel-annotation") cancellation.Cancel();
                if (scenario == "changed") throw new PackageInputChangedException("direct-dest-fixture");
                return scenario is not ("false-annotation" or "cancel-annotation");
            }, qualifyNamedPages: scenario == "default" ? null : () =>
            {
                if (scenario == "cancel-pages") cancellation.Cancel();
                return scenario is not ("false-pages" or "cancel-pages");
            });
        void Read() => reader.Read([page], new Dictionary<IndirectReference, int> { [new(3, 0)] = 1 }, 1, document.Structure.Catalog.CatalogDictionary);
        if (scenario == "changed") Assert.Throws<PackageInputChangedException>(Read);
        else if (scenario is "cancel-annotation" or "cancel-pages") Assert.ThrowsAny<OperationCanceledException>(Read);
        else { Read(); Assert.Empty(reader.NonInheritingZooms); }
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task DirectDestinationRetainsAllowanceCancellationAndPartialReport(int allowance, CheckStatus expected)
    {
        var fixture = await Fixture(PdfPigPackageInspectorTests.Build("/Dest [3 0 R /Fit]"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfHyperlinkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, allowance); Assert.Equal(expected, run.Finish(true)!.Status);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfHyperlinkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("[3 0 R /Fit]", "", "FitPage")]
    [InlineData("[3 0 R /FitH null]", "", "FitWidth")]
    [InlineData("[3 0 R /FitV 10]", "", "FitHeight")]
    [InlineData("[3 0 R /FitB]", "", "FitBoundingBox")]
    [InlineData("[3 0 R /FitBH 0]", "", "FitBoundingWidth")]
    [InlineData("[3 0 R /FitBV null]", "", "FitBoundingHeight")]
    [InlineData("[3 0 R /FitR 0 0 10 20]", "", "FitRectangle")]
    [InlineData("[3 0 R /XYZ null 0 1.25]", "/Type /Action", "FixedFactor")]
    [InlineData("[3 0 R /XYZ null null null]", "", null)]
    [InlineData("[3 0 R /XYZ null null 0]", "", null)]
    [InlineData("[3 0 R /FitR 10 0 0 20]", "", null)]
    [InlineData("[2 0 R /Fit]", "", null)]
    [InlineData("[3 1 R /Fit]", "", null)]
    [InlineData("[7 0 R /Fit]", "", null)]
    [InlineData("[0 /Fit]", "", null)]
    [InlineData("(Named)", "", null)]
    [InlineData("[3 0 R /Fit]", "/F (other.pdf)", null)]
    [InlineData("[3 0 R /Fit]", "/NewWindow true", null)]
    [InlineData("[3 0 R /Fit]", "/Next << /S /GoTo /D [3 0 R /Fit] >>", null)]
    [InlineData("[3 0 R /Fit]", "/Type /Bogus", null)]
    public async Task LocalGoToZoomRequiresQualifiedDestinationPage(string destination, string extra, string? actual)
    {
        // Object 7 looks like a page but is not a child of the catalog's Pages node.
        var pdf = PdfPigPackageInspectorTests.Build("/P 3 0 R /A << /S /GoTo /D " + destination + " " + extra + " >>",
            "", "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>");
        var result = await Run(await Fixture(pdf));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.Equal(1, facts.QualifiedPageCount);
        Assert.Empty(facts.HyperlinkFiles);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(actual is null ? CheckStatus.NotEvaluated : CheckStatus.Fail, check.Status);
        if (actual is null) { Assert.Empty(facts.NonInheritingHyperlinkZooms); Assert.Empty(check.Findings); }
        else
        {
            Assert.Equal(1, Assert.Single(facts.NonInheritingHyperlinkZooms).PageNumber);
            var finding = Assert.Single(check.Findings);
            Assert.Equal("page[1]/annotation[1]/A/D", finding.Location.FieldPath);
            Assert.Equal(actual, finding.Actual);
        }
    }

    [Theory]
    [InlineData("[0 /Fit]", "FitPage")]
    [InlineData("[0 /XYZ null null 1.25]", "FixedFactor")]
    [InlineData("[0 /FitBH null]", "FitBoundingWidth")]
    [InlineData("[0 /FitR 0 0 100 100]", "FitRectangle")]
    [InlineData("[0 /FitH null]", "FitWidth")]
    [InlineData("[0 /FitV 10]", "FitHeight")]
    [InlineData("[0 /FitB]", "FitBoundingBox")]
    [InlineData("[0 /FitBV null]", "FitBoundingHeight")]
    public async Task NonvolatileFilespecKeepsExplicitPageZoom(string destination, string actual)
    {
        var result = await Run(await Fixture(Build(destination,
            specification: "<< /Type /Filespec /F (target.pdf) /UF (target.pdf) /V false >>")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        Assert.Equal(1, facts.QualifiedPageCount);
        Assert.Equal("target.pdf", Assert.Single(facts.HyperlinkFiles).FileSpecification);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal("page[1]/annotation[1]/A/D", finding.Location.FieldPath);
        Assert.Equal(actual, finding.Actual);
        Assert.Equal(ValidationSeverity.Warning, finding.Severity);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("0")]
    [InlineData("(false)")]
    [InlineData("/false")]
    [InlineData("[]")]
    [InlineData("6 0 R")]
    public async Task NonvolatilePageZoomDoesNotInferFalseFromOtherValues(string value)
    {
        var result = await Run(await Fixture(Build("[0 /Fit]", specification: "<< /F (target.pdf) /V " + value + " >>")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Empty(facts.NonInheritingHyperlinkZooms);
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
    public async Task NonvolatilePageZoomKeepsOtherFileVariantsUnknown(string entries)
    {
        var result = await Run(await Fixture(Build("[0 /Fit]", specification: "<< /F (target.pdf) /V false " + entries + " >>")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Empty(facts.NonInheritingHyperlinkZooms);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("[0 /XYZ null null 0]", "link")]
    [InlineData("[0 /XYZ null null null]", "link")]
    [InlineData("[0 /XYZ null null -1]", "link")]
    [InlineData("[0 /Fit 1]", "link")]
    [InlineData("[0 /FitR null 0 100 100]", "link")]
    [InlineData("[0 /FitR 0 0 0 100]", "link")]
    [InlineData("[0 /FitBH]", "link")]
    [InlineData("[0 /FitBV false]", "link")]
    [InlineData("[-1 /Fit]", "link")]
    [InlineData("[0.5 /Fit]", "link")]
    [InlineData("(named)", "link")]
    [InlineData("[3 0 R /Fit]", "internal")]
    [InlineData("[0 /Fit]", "bookmark")]
    [InlineData("[0 /Fit]", "open-action")]
    [InlineData("[0 /Fit]", "next-action")]
    [InlineData("[0 /Fit]", "conflict")]
    [InlineData("[0 /Fit]", "wrong-page")]
    [InlineData("[0 /Fit]", "wrong-type")]
    [InlineData("[0 /Fit]", "hidden")]
    public async Task NonvolatilePageZoomKeepsDestinationAndScopeQualification(string destination, string scenario)
    {
        var result = await Run(await Fixture(Build(destination, scenario, "<< /F (target.pdf) /V false >>")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Empty(facts.NonInheritingHyperlinkZooms);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("2013-04-29", CheckStatus.NotApplicable)]
    [InlineData("2016-09-20", CheckStatus.NotEvaluated)]
    [InlineData("2016-09-21", CheckStatus.Fail)]
    [InlineData(null, CheckStatus.NotEvaluated)]
    public async Task NonvolatilePageZoomKeepsDateQualifiedPartialReport(string? date, CheckStatus expected)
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
    public async Task NonvolatilePageZoomStillRequiresBothArchivedSources(string missingHash)
    {
        var result = await Run(await Fixture(Build("[0 /Fit]", specification: "<< /F (target.pdf) /V false >>"), missingHash: missingHash));
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task NonvolatilePageZoomKeepsCaptureAllowanceAndCancelledFailure(int remaining)
    {
        var fixture = await Fixture(Build("[0 /Fit]", specification: "<< /F (target.pdf) /V false >>"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfHyperlinkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status);
        Assert.Equal(remaining, run.FindingCount);
        var unbound = new FdaPdfHyperlinkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        unbound.Observe(document with { CapturedSha256 = new string('0', 64) }, 1);
        Assert.Equal(CheckStatus.NotEvaluated, unbound.Finish(false)!.Status);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfHyperlinkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            result => { retained = result; if (result.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status); Assert.Single(retained.Findings);
    }

    [Theory]
    [InlineData("qualified", 1)]
    [InlineData("indirect-false", 0)]
    [InlineData("duplicate", 0)]
    [InlineData("budget", 0)]
    [InlineData("cancel", 0)]
    public void NonvolatilePageZoomKeepsReaderIdentityBudgetAndCancellation(string scenario, int expected)
    {
        static DictionaryToken Dictionary(params (string Key, IToken Value)[] pairs) => new(pairs.ToDictionary(pair => NameToken.Create(pair.Key), pair => pair.Value));
        var annotationRef = new IndirectReferenceToken(new(6, 0));
        var volatileRef = new IndirectReferenceToken(new(7, 0));
        var specification = Dictionary(("F", new StringToken("target.pdf")),
            ("V", scenario == "indirect-false" ? volatileRef : BooleanToken.False));
        var action = Dictionary(("S", NameToken.Create("GoToR")), ("F", specification),
            ("D", new ArrayToken([new NumericToken(0), NameToken.Create("Fit")])));
        var annotation = Dictionary(("Subtype", NameToken.Create("Link")), ("A", action),
            ("Rect", new ArrayToken([new NumericToken(0), new NumericToken(0), new NumericToken(10), new NumericToken(10)])));
        var page = Dictionary(("Annots", new ArrayToken(scenario == "duplicate" ? [annotationRef, annotationRef] : [annotationRef])));
        using var cancellation = new CancellationTokenSource();
        IToken? Resolve(IToken? value)
        {
            if (scenario == "cancel") cancellation.Cancel();
            return value is not IndirectReferenceToken reference ? value : reference.Data == volatileRef.Data ? BooleanToken.False : annotation;
        }
        var reader = new PdfPigPackageHyperlinkReader(Resolve, new() { MaxPdfObjects = scenario == "budget" ? 1 : 200 }, cancellation.Token);
        var pages = new Dictionary<IndirectReference, int> { [new(3, 0)] = 1 };
        if (scenario == "cancel") Assert.ThrowsAny<OperationCanceledException>(() => reader.Read([page], pages, 1));
        else { reader.Read([page], pages, 1); Assert.Equal(expected, reader.NonInheritingZooms.Count); }
    }

    [Theory]
    [InlineData("[0 /FitR -10 -20 100 200]", "link", "FitRectangle")]
    [InlineData("[0 /FitB]", "link", "FitBoundingBox")]
    [InlineData("[0 /FitBH null]", "link", "FitBoundingWidth")]
    [InlineData("[0 /FitBV 100]", "link", "FitBoundingHeight")]
    [InlineData("[0 /FitR 0 0 100 100]", "file-dictionary", "FitRectangle")]
    [InlineData("[0 /FitBV null]", "file-dictionary", "FitBoundingHeight")]
    public async Task BoxFitPageLinkDoesNotInheritMagnification(string destination, string scenario, string actual)
    {
        var result = await Run(await Fixture(Build(destination, scenario)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(1, facts.QualifiedPageCount);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal("page[1]/annotation[1]/A/D", finding.Location.FieldPath);
        Assert.Equal(actual, finding.Actual);
        Assert.Equal(ValidationSeverity.Warning, finding.Severity);
    }

    [Theory]
    [InlineData("[0 /FitR null 0 100 100]", "link")]
    [InlineData("[0 /FitR 0 null 100 100]", "link")]
    [InlineData("[0 /FitR 0 0 null 100]", "link")]
    [InlineData("[0 /FitR 0 0 100 null]", "link")]
    [InlineData("[0 /FitR 0 0 100]", "link")]
    [InlineData("[0 /FitR 0 0 100 100 1]", "link")]
    [InlineData("[0 /FitR 0 0 0 100]", "link")]
    [InlineData("[0 /FitR 100 0 0 100]", "link")]
    [InlineData("[0 /FitR 0 100 100 0]", "link")]
    [InlineData("[0 /FitR (0) 0 100 100]", "link")]
    [InlineData("[0 /FitB 0]", "link")]
    [InlineData("[0 /FitBH]", "link")]
    [InlineData("[0 /FitBV null 1]", "link")]
    [InlineData("[0 /FitBH (0)]", "link")]
    [InlineData("[0 /FitBV false]", "link")]
    [InlineData("[-1 /FitB]", "link")]
    [InlineData("[0.5 /FitBH null]", "link")]
    [InlineData("[3 0 R /FitB]", "internal")]
    [InlineData("[0 /FitB]", "next-action")]
    [InlineData("[0 /FitR 0 0 100 100]", "conflict")]
    [InlineData("[0 /FitBH null]", "wrong-page")]
    [InlineData("[0 /FitBV 0]", "wrong-type")]
    [InlineData("[0 /FitB]", "no-file")]
    [InlineData("[0 /FitBH null]", "bookmark")]
    [InlineData("[0 /FitBV null]", "open-action")]
    [InlineData("[0 /FitB]", "hidden")]
    public async Task BoxFitKeepsParametersAndPageLinkScope(string destination, string scenario)
    {
        var result = await Run(await Fixture(Build(destination, scenario)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Empty(facts.NonInheritingHyperlinkZooms);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("<< /F (target.pdf) /UF (other.pdf) >>")]
    [InlineData("<< /F (target.pdf) /FS /URL >>")]
    [InlineData("<< /F (target.pdf) /EF << >> >>")]
    [InlineData("<< /F (target.pdf) /DOS (target.pdf) >>")]
    public async Task BoxFitKeepsFileSpecificationIdentity(string specification)
    {
        var result = await Run(await Fixture(Build("[0 /FitB]", specification: specification)));
        Assert.Empty(Assert.Single(result.Documents).Facts!.NonInheritingHyperlinkZooms);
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
            var run = new FdaPdfHyperlinkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            run.Observe(document, remaining);
            Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status);
            Assert.Equal(remaining, run.FindingCount);
        }
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfHyperlinkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            result => { retained = result; if (result.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status); Assert.Single(retained.Findings);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ConflictingBoxKindOrPageKeepsIndependentLink(bool pageConflict, bool independent)
    {
        var fixture = await Fixture(Build("[0 /FitB]"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var box = new PdfHyperlinkZoom("page[1]/annotation[1]/A/D", 1, PdfHyperlinkZoomKind.FitBoundingBox);
        var other = pageConflict ? box with { PageNumber = 2 } : box with { Kind = PdfHyperlinkZoomKind.FitRectangle };
        var zooms = new List<PdfHyperlinkZoom> { box, other };
        if (independent) zooms.Add(new("page[1]/annotation[2]/A/D", 1, PdfHyperlinkZoomKind.FitBoundingHeight));
        foreach (var reverse in new[] { false, true })
        {
            var facts = new PackagePdfFacts(document.Facts!.Basics, [], [], true, true, contentProcessing: PdfContentProcessingStatus.Processed,
                qualifiedPageCount: 1, nonInheritingHyperlinkZooms: reverse ? zooms.AsEnumerable().Reverse() : zooms);
            var run = new FdaPdfHyperlinkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            run.Observe(document with { Facts = facts }, 1);
            Assert.Equal(independent ? CheckStatus.Fail : CheckStatus.NotEvaluated, run.Finish(false)!.Status);
            Assert.Equal(independent ? 1 : 0, run.FindingCount);
            if (independent) Assert.Equal("page[1]/annotation[2]/A/D", Assert.Single(run.Finish(false)!.Findings).Location.FieldPath);
        }
    }

    [Theory]
    [InlineData(PdfHyperlinkZoomKind.FitRectangle)]
    [InlineData(PdfHyperlinkZoomKind.FitBoundingBox)]
    [InlineData(PdfHyperlinkZoomKind.FitBoundingWidth)]
    [InlineData(PdfHyperlinkZoomKind.FitBoundingHeight)]
    public async Task BoxFitFrozenFactsRequireCaptureAndQualifiedPageIdentity(PdfHyperlinkZoomKind kind)
    {
        var fixture = await Fixture(Build("[0 /FitB]"));
        var document = Assert.Single((await Run(fixture)).Documents);
        foreach (var variant in new[] { "hash", "pages", "owner" })
        {
            var facts = new PackagePdfFacts(document.Facts!.Basics, [], [], true, true, contentProcessing: PdfContentProcessingStatus.Processed,
                qualifiedPageCount: variant == "pages" ? null : 1,
                nonInheritingHyperlinkZooms: [new("page[1]/annotation[1]/A/D", variant == "owner" ? 2 : 1, kind)]);
            var run = new FdaPdfHyperlinkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            run.Observe(document with { Facts = facts, CapturedSha256 = variant == "hash" ? new string('0', 64) : document.CapturedSha256 }, 1);
            Assert.Equal(CheckStatus.NotEvaluated, run.Finish(false)!.Status);
            Assert.Equal(0, run.FindingCount);
        }
    }

    [Theory]
    [InlineData("[0 /FitH 0]", "link", "FitWidth")]
    [InlineData("[0 /FitH null]", "link", "FitWidth")]
    [InlineData("[0 /FitV -10]", "link", "FitHeight")]
    [InlineData("[0 /FitV null]", "link", "FitHeight")]
    [InlineData("[0 /FitH null]", "file-dictionary", "FitWidth")]
    [InlineData("[0 /FitV 100]", "file-dictionary", "FitHeight")]
    public async Task AxisFitPageLinkDoesNotInheritMagnification(string destination, string scenario, string actual)
    {
        var result = await Run(await Fixture(Build(destination, scenario)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(1, facts.QualifiedPageCount);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal("page[1]/annotation[1]/A/D", finding.Location.FieldPath);
        Assert.Equal(actual, finding.Actual);
        Assert.Equal(ValidationSeverity.Warning, finding.Severity);
    }

    [Theory]
    [InlineData("[0 /FitH]", "link")]
    [InlineData("[0 /FitV]", "link")]
    [InlineData("[0 /FitH 0 1]", "link")]
    [InlineData("[0 /FitV null 1]", "link")]
    [InlineData("[0 /FitH (0)]", "link")]
    [InlineData("[0 /FitV false]", "link")]
    [InlineData("[0 /FitH /zero]", "link")]
    [InlineData("[0 /FitV []]", "link")]
    [InlineData("[-1 /FitH null]", "link")]
    [InlineData("[0.5 /FitV 0]", "link")]
    [InlineData("[3 0 R /FitH null]", "internal")]
    [InlineData("[0 /FitV null]", "next-action")]
    [InlineData("[0 /FitH 0]", "conflict")]
    [InlineData("[0 /FitV 0]", "wrong-page")]
    [InlineData("[0 /FitH null]", "wrong-type")]
    [InlineData("[0 /FitV null]", "no-file")]
    [InlineData("[0 /FitH 0]", "bookmark")]
    [InlineData("[0 /FitV 0]", "open-action")]
    [InlineData("[0 /FitH null]", "hidden")]
    [InlineData("[0 /FitBH]", "link")]
    [InlineData("[0 /FitBV]", "link")]
    public async Task AxisFitKeepsParametersAndPageLinkScope(string destination, string scenario)
    {
        var result = await Run(await Fixture(Build(destination, scenario)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Empty(facts.NonInheritingHyperlinkZooms);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("[0 /FitH null]", "<< /F (target.pdf) /UF (other.pdf) >>")]
    [InlineData("[0 /FitV 0]", "<< /F (target.pdf) /FS /URL >>")]
    [InlineData("[0 /FitH 0]", "<< /F (target.pdf) /EF << >> >>")]
    [InlineData("[0 /FitV null]", "<< /F (target.pdf) /DOS (target.pdf) >>")]
    public async Task AxisFitCannotBypassFileSpecificationIdentity(string destination, string specification)
    {
        var result = await Run(await Fixture(Build(destination, specification: specification)));
        Assert.Empty(Assert.Single(result.Documents).Facts!.NonInheritingHyperlinkZooms);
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
        var run = new FdaPdfHyperlinkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status);
        Assert.Equal(remaining, run.FindingCount);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfHyperlinkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            result => { retained = result; if (result.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status); Assert.Single(retained.Findings);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ConflictingAxisKindOrPageDoesNotAuthorizeFinding(bool pageConflict, bool independent)
    {
        var fixture = await Fixture(Build("[0 /FitH null]"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var width = new PdfHyperlinkZoom("page[1]/annotation[1]/A/D", 1, PdfHyperlinkZoomKind.FitWidth);
        var other = pageConflict ? width with { PageNumber = 2 } : width with { Kind = PdfHyperlinkZoomKind.FitHeight };
        var zooms = new List<PdfHyperlinkZoom> { width, other };
        if (independent) zooms.Add(new("page[1]/annotation[2]/A/D", 1, PdfHyperlinkZoomKind.FitHeight));
        foreach (var reverse in new[] { false, true })
        {
            var facts = new PackagePdfFacts(document.Facts!.Basics, [], [], true, true, contentProcessing: PdfContentProcessingStatus.Processed,
                qualifiedPageCount: 1, nonInheritingHyperlinkZooms: reverse ? zooms.AsEnumerable().Reverse() : zooms);
            var run = new FdaPdfHyperlinkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            run.Observe(document with { Facts = facts }, 1);
            Assert.Equal(independent ? CheckStatus.Fail : CheckStatus.NotEvaluated, run.Finish(false)!.Status);
            Assert.Equal(independent ? 1 : 0, run.FindingCount);
            if (independent) Assert.Equal("page[1]/annotation[2]/A/D", Assert.Single(run.Finish(false)!.Findings).Location.FieldPath);
        }
    }

    [Theory]
    [InlineData(PdfHyperlinkZoomKind.FitWidth, "hash")]
    [InlineData(PdfHyperlinkZoomKind.FitHeight, "hash")]
    [InlineData(PdfHyperlinkZoomKind.FitWidth, "pages")]
    [InlineData(PdfHyperlinkZoomKind.FitHeight, "pages")]
    [InlineData(PdfHyperlinkZoomKind.FitWidth, "owner")]
    [InlineData(PdfHyperlinkZoomKind.FitHeight, "owner")]
    public async Task AxisFitFrozenFactsRequireCaptureAndQualifiedPageIdentity(PdfHyperlinkZoomKind kind, string variant)
    {
        var fixture = await Fixture(Build("[0 /FitH null]"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var facts = new PackagePdfFacts(document.Facts!.Basics, [], [], true, true, contentProcessing: PdfContentProcessingStatus.Processed,
            qualifiedPageCount: variant == "pages" ? null : 1,
            nonInheritingHyperlinkZooms: [new("page[1]/annotation[1]/A/D", variant == "owner" ? 2 : 1, kind)]);
        var run = new FdaPdfHyperlinkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document with { Facts = facts, CapturedSha256 = variant == "hash" ? new string('0', 64) : document.CapturedSha256 }, 1);
        Assert.Equal(CheckStatus.NotEvaluated, run.Finish(false)!.Status);
        Assert.Equal(0, run.FindingCount);
    }

    [Theory]
    [InlineData("[0 /Fit]")]
    [InlineData("[0 /XYZ null null 1.25]")]
    public async Task QualifiedFileDictionaryKeepsExplicitHyperlinkZoom(string destination)
    {
        var result = await Run(await Fixture(Build(destination, "file-dictionary")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(1, facts.QualifiedPageCount);
        Assert.Single(facts.HyperlinkFiles);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal("page[1]/annotation[1]/A/D", Assert.Single(check.Findings).Location.FieldPath);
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
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, facts.NonInheritingHyperlinkZooms.Count);
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("<< /F (target.pdf) >>", 1)]
    [InlineData("<< /F (target.pdf) /UF 99 0 R >>", 0)]
    [InlineData("<< /F 99 0 R >>", 0)]
    public void SupplementalReaderDoesNotQualifyUnresolvedFileIdentity(string specification, int count)
    {
        using var stream = new MemoryStream(Build("[0 /XYZ null null 1]", specification: specification));
        using var document = PdfDocument.Open(stream, new ParsingOptions { UseLenientParsing = false });
        IToken? Resolve(IToken? value) => value is not IndirectReferenceToken reference ? value :
            reference.Data == new IndirectReference(99, 0) ? null : document.Structure.GetObject(reference.Data)?.Data;
        var page = Assert.IsType<DictionaryToken>(document.Structure.GetObject(new(3, 0))!.Data);
        var reader = new PdfPigPackageHyperlinkReader(Resolve, new(), CancellationToken.None);
        reader.Read([page], new Dictionary<IndirectReference, int> { [new(3, 0)] = 1 }, 1);
        Assert.Equal(count, reader.NonInheritingZooms.Count);
    }

    [Theory]
    [InlineData("[0 /XYZ null null 0]", "link")]
    [InlineData("[0 /XYZ null null null]", "link")]
    [InlineData("[0 /XYZ null null -1]", "link")]
    [InlineData("[0 /XYZ /bad null 1]", "link")]
    [InlineData("[0 /Fit 1]", "link")]
    [InlineData("[0 /Fit]", "internal")]
    [InlineData("[0 /Fit]", "bookmark")]
    [InlineData("[0 /Fit]", "open-action")]
    [InlineData("[0 /Fit]", "next-action")]
    [InlineData("[0 /Fit]", "conflict")]
    [InlineData("[0 /Fit]", "wrong-page")]
    [InlineData("[0 /Fit]", "hidden")]
    public async Task FileDictionaryDoesNotBypassDestinationOrPageLinkQualification(string destination, string scenario)
    {
        var result = await Run(await Fixture(Build(destination, scenario, "<< /F (target.pdf) >>")));
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
        Assert.Empty(Assert.Single(result.Documents).Facts!.NonInheritingHyperlinkZooms);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("[0 /Fit]", "link", CheckStatus.Fail)]
    [InlineData("[0 /XYZ null null 1]", "link", CheckStatus.Fail)]
    [InlineData("[0 /XYZ 0 10 1.5]", "link", CheckStatus.Fail)]
    [InlineData("[0 /XYZ null null 0]", "link", CheckStatus.NotEvaluated)]
    [InlineData("[0 /XYZ null null null]", "link", CheckStatus.NotEvaluated)]
    [InlineData("[0 /XYZ null null -1]", "link", CheckStatus.NotEvaluated)]
    [InlineData("[0 /XYZ null null]", "link", CheckStatus.NotEvaluated)]
    [InlineData("[0 /XYZ null null (1)]", "link", CheckStatus.NotEvaluated)]
    [InlineData("[0 /XYZ /bad null 1]", "link", CheckStatus.NotEvaluated)]
    [InlineData("[0 /Fit 1]", "link", CheckStatus.NotEvaluated)]
    [InlineData("[0 /FitH]", "link", CheckStatus.NotEvaluated)]
    [InlineData("(named)", "link", CheckStatus.NotEvaluated)]
    [InlineData("[-1 /Fit]", "link", CheckStatus.NotEvaluated)]
    [InlineData("[0.5 /Fit]", "link", CheckStatus.NotEvaluated)]
    [InlineData("[0 /Fit]", "bookmark", CheckStatus.NotEvaluated)]
    [InlineData("[0 /Fit]", "open-action", CheckStatus.NotEvaluated)]
    [InlineData("[3 0 R /Fit]", "internal", CheckStatus.NotEvaluated)]
    [InlineData("[0 /Fit]", "next-action", CheckStatus.NotEvaluated)]
    [InlineData("[0 /Fit]", "conflict", CheckStatus.NotEvaluated)]
    [InlineData("[0 /Fit]", "wrong-page", CheckStatus.NotEvaluated)]
    [InlineData("[0 /Fit]", "hidden", CheckStatus.NotEvaluated)]
    [InlineData("[0 /Fit]", "wrong-type", CheckStatus.NotEvaluated)]
    [InlineData("[0 /Fit]", "no-file", CheckStatus.NotEvaluated)]
    [InlineData("[0 /Fit]", "file-dictionary", CheckStatus.Fail)]
    public async Task ExplicitZoomIsDistinctFromInheritedOrUnknownSetting(string destination, string scenario, CheckStatus expected)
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
            Assert.Contains("page[1]", finding.Location.FieldPath);
            Assert.Equal("Ensure that all links in future submissions are set to 'Inherit Zoom'.", finding.RecommendedAction);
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
    [InlineData("[0 /Fit]", PdfHyperlinkZoomKind.FitPage)]
    [InlineData("[0 /XYZ null null 2]", PdfHyperlinkZoomKind.FixedFactor)]
    [InlineData("[0 /XYZ null null 0]", PdfHyperlinkZoomKind.Unknown)]
    [InlineData("[0 /XYZ null null null]", PdfHyperlinkZoomKind.Unknown)]
    [InlineData("[0 /XYZ /bad null 2]", PdfHyperlinkZoomKind.Unknown)]
    public void AdapterRetainsOnlyQualifiedNonInheritingSettings(string destination, PdfHyperlinkZoomKind expected)
    {
        using var stream = new MemoryStream(Build(destination));
        var facts = new PdfPigPackageInspector().Inspect(stream, "0001/report.pdf", new(), CancellationToken.None);
        Assert.Null(facts.Basics.ParseError);
        if (expected == PdfHyperlinkZoomKind.Unknown) Assert.Empty(facts.NonInheritingHyperlinkZooms);
        else Assert.Equal(expected, Assert.Single(facts.NonInheritingHyperlinkZooms).Kind);
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("legacy")]
    [InlineData("parse")]
    [InlineData("encrypted")]
    [InlineData("no-pages")]
    [InlineData("unqualified-pages")]
    [InlineData("page-conflict")]
    [InlineData("wrong-page")]
    [InlineData("unknown-kind")]
    [InlineData("invalid-kind")]
    [InlineData("no-independent-fact")]
    public async Task UnboundOrContradictoryFactsCannotProveNonInheritedZoom(string scenario)
    {
        var fixture = await Fixture(Build("[0 /Fit]"));
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.pdf");
        var basics = new PdfInspectionResult("1.4", scenario == "encrypted", false, true, true, [], false, [],
            PageCount: scenario == "no-pages" ? null : 1, ParseError: scenario == "parse" ? "opaque" : null);
        var facts = new PackagePdfFacts(basics, [], [], true, true,
            contentProcessing: scenario == "legacy" ? PdfContentProcessingStatus.Unknown : PdfContentProcessingStatus.Processed,
            qualifiedPageCount: scenario == "unqualified-pages" ? null : scenario == "page-conflict" ? 2 : 1,
            nonInheritingHyperlinkZooms: scenario == "no-independent-fact" ? [] : [new("page[1]/annotation[1]/A/D", scenario == "wrong-page" ? 2 : 1,
                scenario == "unknown-kind" ? PdfHyperlinkZoomKind.Unknown : scenario == "invalid-kind" ? (PdfHyperlinkZoomKind)99 : PdfHyperlinkZoomKind.FitPage)]);
        var run = new FdaPdfHyperlinkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(file.LogicalPath, facts, scenario == "hash" ? new string('0', 64) : file.Sha256), 10);
        Assert.Equal(CheckStatus.NotEvaluated, run.Finish(false)!.Status); Assert.Equal(0, run.FindingCount);
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated, false)]
    [InlineData(1, CheckStatus.Fail, false)]
    [InlineData(0, CheckStatus.NotEvaluated, true)]
    [InlineData(1, CheckStatus.Fail, true)]
    public async Task FindingAllowanceAndRepeatedObservationAreBounded(int remaining, CheckStatus expected, bool dictionary)
    {
        var fixture = await Fixture(Build("[0 /XYZ null null 1]", dictionary ? "file-dictionary" : "link")); var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfHyperlinkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining); run.Observe(document, 10);
        Assert.Equal(expected, run.Finish(true)!.Status); Assert.Equal(remaining, run.FindingCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task CancellationRetainsInitialUnknownOrKnownFailure(bool afterFailure, bool dictionary)
    {
        var fixture = await Fixture(Build("[0 /XYZ null null 1]", dictionary ? "file-dictionary" : "link")); var document = Assert.Single((await Run(fixture)).Documents);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            var run = new FdaPdfHyperlinkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
                result => { retained = result; if (!afterFailure || result.Status == CheckStatus.Fail) cancellation.Cancel(); });
            run.Observe(document, 10);
        });
        Assert.Equal(afterFailure ? CheckStatus.Fail : CheckStatus.NotEvaluated, retained!.Status);
    }

    [Theory]
    [InlineData(3, CheckStatus.NotEvaluated)]
    [InlineData(4, CheckStatus.NotEvaluated)]
    [InlineData(5, CheckStatus.Fail)]
    public async Task SharedBudgetOnlyRetainsAllocatedFindings(int limit, CheckStatus expected)
    {
        var result = await Run(await Fixture(Build("[0 /XYZ null null 1]"), limits: new() { MaxXmlFindings = limit }));
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        if (limit >= 4)
        {
            var missing = Assert.Single(result.Checks, item => item.RuleId == "FDA47-5200");
            Assert.Equal(CheckStatus.Fail, missing.Status); Assert.Single(missing.Findings);
        }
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PartialReportRetainsLocatedFailure(bool dictionary)
    {
        var fixture = await Fixture(Build("[0 /Fit]", dictionary ? "file-dictionary" : "link"));
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(CheckStatus.Fail, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ConflictingHyperlinkZoomIdentityCannotAuthorizeFinding(bool pageConflict, bool independent)
    {
        var fixture = await Fixture(Build("[0 /Fit]"));
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.pdf");
        var original = new PdfHyperlinkZoom("page[1]/annotation[1]/A/D", 1, PdfHyperlinkZoomKind.FitPage);
        var other = pageConflict ? original with { PageNumber = 2 } : original with { Kind = PdfHyperlinkZoomKind.Unknown };
        var zooms = new List<PdfHyperlinkZoom> { original, other };
        if (independent) zooms.Add(new("page[1]/annotation[2]/A/D", 1, PdfHyperlinkZoomKind.FixedFactor));
        var basics = new PdfInspectionResult("1.4", false, false, true, true, [], false, [], PageCount: 1);
        var facts = new PackagePdfFacts(basics, [], [], true, true, contentProcessing: PdfContentProcessingStatus.Processed,
            qualifiedPageCount: 1, nonInheritingHyperlinkZooms: zooms);
        var run = new FdaPdfHyperlinkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(file.LogicalPath, facts, file.Sha256), 10);
        var check = run.Finish(false)!;
        Assert.Equal(independent ? CheckStatus.Fail : CheckStatus.NotEvaluated, check.Status);
        Assert.Equal(independent ? 1 : 0, check.Findings.Count);
        if (independent) Assert.Equal("page[1]/annotation[2]/A/D", Assert.Single(check.Findings).Location.FieldPath);
        zooms.Reverse();
        foreach (var remaining in new[] { 0, 1 })
        {
            var reversed = new PackagePdfFacts(basics, [], [], true, true, contentProcessing: PdfContentProcessingStatus.Processed,
                qualifiedPageCount: 1, nonInheritingHyperlinkZooms: zooms);
            var bounded = new FdaPdfHyperlinkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            bounded.Observe(new(file.LogicalPath, reversed, file.Sha256), remaining);
            Assert.Equal(independent ? remaining : 0, bounded.FindingCount);
        }
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("", 1)]
    [InlineData(" ", 1)]
    [InlineData("page[1]/annotation[1]/A/D", 0)]
    [InlineData("page[1]/annotation[2]/A/D", 2)]
    public async Task DuplicateOrUnlocatedHyperlinkZoomsDoNotAuthorizeExtraFindings(string? otherPath, int expected)
    {
        var fixture = await Fixture(Build("[0 /Fit]"));
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.pdf");
        var basics = new PdfInspectionResult("1.4", false, false, true, true, [], false, [], PageCount: 1);
        var facts = new PackagePdfFacts(basics, [], [], true, true, contentProcessing: PdfContentProcessingStatus.Processed,
            qualifiedPageCount: 1, nonInheritingHyperlinkZooms: [new(otherPath!, 1, PdfHyperlinkZoomKind.FitPage),
                new("page[1]/annotation[1]/A/D", 1, PdfHyperlinkZoomKind.FitPage)]);
        var run = new FdaPdfHyperlinkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(file.LogicalPath, facts, file.Sha256), 10);
        Assert.Equal(expected, run.FindingCount);
        Assert.Equal(expected > 0 ? CheckStatus.Fail : CheckStatus.NotEvaluated, run.Finish(false)!.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IncompleteHyperlinkZoomIdentityScanCannotPublish(bool conflictLast)
    {
        var baseline = await Fixture(Build("[0 /Fit]"));
        var fixture = await Fixture(Build("[0 /Fit]"), limits: new PackageReadLimits { MaxPdfObjects = baseline.Input.Packages.Target.Manifest.Files.Count + 3 });
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.pdf");
        var basics = new PdfInspectionResult("1.4", false, false, true, true, [], false, [], PageCount: 1);
        var facts = new PackagePdfFacts(basics, [], [], true, true, contentProcessing: PdfContentProcessingStatus.Processed,
            qualifiedPageCount: 1, nonInheritingHyperlinkZooms: [new("page[1]/annotation[1]/A/D", 1, PdfHyperlinkZoomKind.FitPage),
                new("page[1]/annotation[2]/A/D", 1, PdfHyperlinkZoomKind.FixedFactor),
                new(conflictLast ? "page[1]/annotation[1]/A/D" : "page[1]/annotation[3]/A/D", 2, PdfHyperlinkZoomKind.Unknown)]);
        var run = new FdaPdfHyperlinkZoomRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(file.LogicalPath, facts, file.Sha256), 10);
        Assert.Equal(CheckStatus.NotEvaluated, run.Finish(false)!.Status);
        Assert.Equal(0, run.FindingCount);
    }

    private static Task<PackagePdfInspection> Run(FixtureData fixture) => new PackagePdfValidator(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files);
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
        public string SourceId => "fda5217";
        public PackageSourceKind SourceKind => PackageSourceKind.Directory;
        public PackageInputManifest Manifest { get; }
        public string? ArchiveSha256 => null;
        public string InputDigest => Manifest.Digest;
        public PackageReadLimits Limits { get; }
        public Stream OpenRead(string path) => new MemoryStream(_files[path], false);
        public Task VerifyUnchangedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static byte[] Build(string destination, string scenario = "link", string? specification = null)
    {
        var file = specification is not null ? " /F " + specification : scenario == "no-file" ? "" : scenario == "file-dictionary" ? " /F << /F (target.pdf) >>" : " /F (target.pdf)";
        var action = "<< /S /" + (scenario == "internal" ? "GoTo" : "GoToR") + file + " /D " + destination +
            (scenario == "next-action" ? " /Next << /S /GoToR /F (target.pdf) /D [0 /Fit] >>" : "") + (scenario == "wrong-type" ? " /Type /Bogus" : "") + " >>";
        if (scenario == "bookmark") return PdfPigPackageInspectorTests.Build("/Dest [3 0 R /XYZ null null null]", "/Outlines 7 0 R",
            "<< /Type /Outlines /First 8 0 R /Last 8 0 R /Count 1 >>", "<< /Title (bookmark) /Parent 7 0 R /A " + action + " >>");
        if (scenario == "open-action") return PdfPigPackageInspectorTests.Build("/Dest [3 0 R /XYZ null null null]", "/OpenAction " + action);
        return PdfPigPackageInspectorTests.Build("/A " + action + (scenario == "conflict" ? " /Dest [3 0 R /Fit]" : "") +
            (scenario == "wrong-page" ? " /P 2 0 R" : "") + (scenario == "hidden" ? " /F 2" : ""));
    }
}
