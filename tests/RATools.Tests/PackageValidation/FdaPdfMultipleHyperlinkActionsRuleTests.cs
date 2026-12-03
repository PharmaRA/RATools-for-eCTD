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

public sealed class FdaPdfMultipleHyperlinkActionsRuleTests
{
    private const string RuleId = "FDA47-5203";

    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "")]
    [InlineData(false, "/IsMap true")]
    public async Task CompleteOriginalUriLinkChainReportsMultipleActions(bool array, string extra)
    {
        var result = await Run(await Fixture(UriChain(array, extra)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(1, facts.QualifiedPageCount);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal("2", Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData("<< /S /GoToR /F (target.pdf) /D [0 /Fit] >>", "")]
    [InlineData("<< /Type /Action /S /URI /URI (http://example.test/second) /IsMap false >>", "")]
    [InlineData("<< /S /URI /URI <68747470733a2f2f6578616d706c652e746573742f> >>", "")]
    [InlineData("<< /S /URI /URI (https://example.test/second) >>", "<< /S /GoToR /F (target.pdf) /D [0 /Fit] /Next 8 0 R >>")]
    public async Task UriLinkChainsComposeWithOriginalRemoteActions(string tail, string first)
    {
        var result = await Run(await Fixture(UriChain(tail: tail, first: first.Length == 0 ? null : first)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(2, Assert.Single(facts.MultipleHyperlinkActions).Count);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("<< /S /URI >>")]
    [InlineData("<< /S /URI /URI () >>")]
    [InlineData("<< /S /URI /URI /Name >>")]
    [InlineData("<< /S /URI /URI (relative/path) >>")]
    [InlineData("<< /S /URI /URI (https://example.test/has space) >>")]
    [InlineData("<< /S /URI /URI (https://example.test/) /IsMap null >>")]
    [InlineData("<< /S /URI /URI (https://example.test/) /Next 7 0 R >>")]
    [InlineData("<< /S /URI /URI (https://example.test/) /Next null >>")]
    [InlineData("<< /S /URI /URI (https://example.test/) /Next << /S /Unknown >> >>")]
    [InlineData("<< /S /URI /URI (https://example.test/) /Next << /S /GoToR /F (target.pdf) /D [0 /Fit] >> >>")]
    [InlineData("<< /S /URI /URI (https://example.test/) /URI (https://other.test/) >>")]
    [InlineData("<< /S /URI /URI (https://example.test/) /Unknown true >>")]
    public async Task UriLinkCannotPublishUnknownOrAmbiguousTailCount(string tail)
    {
        var result = await Run(await Fixture(UriChain(tail: tail)));
        Assert.Empty(Assert.Single(result.Documents).Facts!.MultipleHyperlinkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("/Next [8 0 R]", "", "")]
    [InlineData("/S /URI", "", "")]
    [InlineData("", "/A 7 0 R", "")]
    [InlineData("", "/Subtype /Link", "")]
    [InlineData("", "/Rect [0 0 100 100]", "")]
    [InlineData("", "/Dest [3 0 R /Fit]", "")]
    [InlineData("", "/AA null", "")]
    [InlineData("", "", "/Pages 2 0 R")]
    public async Task UriLinkRequiresOriginalAnnotationAndPageIdentity(string extra, string annotation, string catalog)
    {
        var result = await Run(await Fixture(UriChain(extra: extra, annotation: annotation, catalog: catalog)));
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
        Assert.Empty(Assert.Single(result.Documents).Facts!.MultipleHyperlinkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("default")]
    [InlineData("false-pages")]
    [InlineData("cancel-pages")]
    [InlineData("false-annotation")]
    [InlineData("cancel-annotation")]
    [InlineData("changed")]
    [InlineData("io")]
    public void UriLinkCallbacksRemainDefaultClosedAndPreserveFailures(string scenario)
    {
        using var stream = new MemoryStream(UriChain());
        using var document = PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        IToken? Resolve(IToken? value) => value is IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data)?.Data : value;
        var page = Assert.IsType<DictionaryToken>(document.Structure.GetObject(new(3, 0))!.Data);
        var reader = new PdfPigPackageHyperlinkReader(Resolve, new(), cancellation.Token,
            qualifyNamedDictionary: (reference, _) =>
            {
                if (reference.Data.ObjectNumber != 6) return true;
                if (scenario == "cancel-annotation") cancellation.Cancel();
                if (scenario == "changed") throw new PackageInputChangedException("uri-link-fixture");
                if (scenario == "io") throw new IOException("Original URI link unavailable.");
                return scenario is not ("false-annotation" or "cancel-annotation");
            }, qualifyNamedPages: scenario == "default" ? null : () =>
            {
                if (scenario == "cancel-pages") cancellation.Cancel();
                return scenario is not ("false-pages" or "cancel-pages");
            });
        void Read() => reader.Read([page], new Dictionary<IndirectReference, int> { [new(3, 0)] = 1 }, 1, document.Structure.Catalog.CatalogDictionary);
        if (scenario == "changed") Assert.Throws<PackageInputChangedException>(Read);
        else if (scenario is "cancel-pages" or "cancel-annotation") Assert.ThrowsAny<OperationCanceledException>(Read);
        else { Read(); Assert.Empty(reader.MultipleActions); }
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task UriLinkRetainsAllowanceCancellationAndPartialReport(int allowance, CheckStatus expected)
    {
        var fixture = await Fixture(UriChain());
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, allowance); Assert.Equal(expected, run.Finish(true)!.Status);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    private static byte[] UriChain(bool array = false, string extra = "", string? tail = null,
        string annotation = "", string catalog = "", string? first = null) => PdfPigPackageInspectorTests.Build(
        "/A 7 0 R " + annotation, catalog,
        first ?? "<< /S /URI /URI (https://example.test/first) /Next " + (array ? "[8 0 R]" : "8 0 R") + " " + extra + " >>",
        tail ?? "<< /S /URI /URI (https://example.test/second) >>");

    [Theory]
    [InlineData("dictionary", true, false)]
    [InlineData("dictionary", false, true)]
    [InlineData("array", true, true)]
    [InlineData("indirect", true, true)]
    public async Task IndirectPageTypeRetainsEveryQualifiedAction(string scenario, bool firstIndirect, bool nextIndirect)
    {
        const string file = "<< /Type 9 0 R /F (target.pdf) >>";
        var result = await Run(await Fixture(Build(scenario, firstFile: firstIndirect ? file : null,
            followingFile: nextIndirect ? file : null, referencedFileObject: "/Filespec")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(1, facts.QualifiedPageCount);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal("2", finding.Actual); Assert.Equal("page[1]/annotation[1]/A", finding.Location.FieldPath);
    }

    [Theory]
    [InlineData("<< /Type 9 0 R /F (target.pdf) >>", "/Filespec", "null")]
    [InlineData("<< /Type 9 0 R /F <7461726765742e706466> /UF (target.pdf) /V false >>", "/Filespec", "null")]
    [InlineData("<< /Type 10 0 R /F 9 0 R >>", "(target.pdf)", "/Filespec")]
    [InlineData("<< /Type 10 0 R /F 9 0 R /UF (target.pdf) >>", "<7461726765742e706466>", "/Filespec")]
    public async Task IndirectPageTypeComposesWithIndependentFileString(string file, string value, string tail)
    {
        var result = await Run(await Fixture(Build("three", "[0 /XYZ null null 0]", "[0 /FitB]", file, file, value, tail)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(1, facts.QualifiedPageCount);
        Assert.Equal("3", Assert.Single(Assert.Single(result.Checks, item => item.RuleId == RuleId).Findings).Actual);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("false")]
    [InlineData("42")]
    [InlineData("(Filespec)")]
    [InlineData("<46696c6573706563>")]
    [InlineData("/Other")]
    [InlineData("[/Filespec]")]
    [InlineData("<< /Type /Filespec >>")]
    [InlineData("9 0 R")]
    [InlineData("10 0 R")]
    public async Task IndirectPageTypeRejectsWrongNamesTypesAndChains(string value)
    {
        var result = await Run(await Fixture(Build("dictionary", followingFile: "<< /Type 9 0 R /F (target.pdf) >>",
            referencedFileObject: value, referencedFileTail: "/Filespec")));
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
        Assert.Empty(Assert.Single(result.Documents).Facts!.MultipleHyperlinkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("<< /Type 99 0 R /F (target.pdf) >>")]
    [InlineData("<< /Type 9 1 R /F (target.pdf) >>")]
    [InlineData("<< /Type 9 0 R /F (target.pdf) /UF (other.pdf) >>")]
    [InlineData("<< /Type 9 0 R /F (target.pdf) /V 10 0 R >>")]
    [InlineData("<< /Type 9 0 R /F (target.pdf) /V true >>")]
    [InlineData("<< /Type 9 0 R /F (target.pdf) /FS /URL >>")]
    [InlineData("<< /Type 9 0 R /F (target.pdf) /EF << >> >>")]
    [InlineData("<< /Type 9 0 R /F (target.pdf) /Unknown true >>")]
    public async Task IndirectPageTypeKeepsOtherFieldAndReferenceGates(string file)
    {
        var result = await Run(await Fixture(Build("dictionary", followingFile: file, referencedFileObject: "/Filespec", referencedFileTail: "false")));
        Assert.Empty(Assert.Single(result.Documents).Facts!.MultipleHyperlinkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("single")]
    [InlineData("empty-array")]
    [InlineData("null")]
    [InlineData("invalid")]
    [InlineData("unknown-action")]
    [InlineData("wrong-type")]
    [InlineData("bad-file")]
    [InlineData("cycle")]
    [InlineData("conflict")]
    [InlineData("hidden")]
    [InlineData("bookmark")]
    [InlineData("open-action")]
    [InlineData("wrong-owner")]
    [InlineData("zero-rect")]
    [InlineData("text-annotation")]
    public async Task IndirectPageTypeKeepsCompleteChainAndCallerIdentity(string scenario)
    {
        const string file = "<< /Type 9 0 R /F (target.pdf) >>";
        var result = await Run(await Fixture(Build(scenario, firstFile: file, followingFile: file, referencedFileObject: "/Filespec")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Empty(facts.MultipleHyperlinkActions);
        if (scenario == "bookmark") Assert.Equal(2, Assert.Single(facts.MultipleBookmarkActions).Count);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("complete", 2)]
    [InlineData("disabled", null)]
    [InlineData("duplicate", null)]
    [InlineData("unknown-pages", null)]
    [InlineData("budget", null)]
    [InlineData("wrong-owner", null)]
    [InlineData("io", null)]
    public void IndirectPageTypeNeedsIndependentCallbackAndPageInventory(string scenario, int? expected)
    {
        var (reader, pages, numbers, otherCalls) = IndirectPageTypeReader(scenario, CancellationToken.None);
        _ = reader.Read(pages, numbers, scenario == "unknown-pages" ? null : 1);
        if (expected is null) Assert.Empty(reader.MultipleActions);
        else Assert.Equal(expected, Assert.Single(reader.MultipleActions).Count);
        Assert.Equal(0, otherCalls());
    }

    [Theory]
    [InlineData("cancel-name")]
    [InlineData("cancel-null")]
    [InlineData("cancel-wrong")]
    [InlineData("cancel-io")]
    [InlineData("changed")]
    public void IndirectPageTypePreservesCallbackInterruption(string scenario)
    {
        using var cancellation = new CancellationTokenSource();
        var (reader, pages, numbers, otherCalls) = IndirectPageTypeReader(scenario, cancellation.Token, cancellation);
        if (scenario == "changed") Assert.Throws<PackageInputChangedException>(() => reader.Read(pages, numbers, 1));
        else Assert.ThrowsAny<OperationCanceledException>(() => reader.Read(pages, numbers, 1));
        Assert.Empty(reader.MultipleActions); Assert.Equal(0, otherCalls());
    }

    private static (PdfPigPackageHyperlinkReader Reader, DictionaryToken[] Pages, Dictionary<IndirectReference, int> Numbers, Func<int> OtherCalls)
        IndirectPageTypeReader(string scenario, CancellationToken token, CancellationTokenSource? cancellation = null)
    {
        static DictionaryToken Dictionary(params (string Key, IToken Value)[] pairs) => new(pairs.ToDictionary(pair => NameToken.Create(pair.Key), pair => pair.Value));
        var pageReference = new IndirectReference(3, 0); var annotationReference = new IndirectReferenceToken(new(6, 0));
        var typeReference = new IndirectReferenceToken(new(9, 0));
        var file = Dictionary(("Type", typeReference), ("F", new StringToken("target.pdf")));
        var destination = new ArrayToken([new NumericToken(0), NameToken.Create("Fit")]);
        var simple = Dictionary(("S", NameToken.Create("GoToR")), ("F", file), ("D", destination));
        var multiple = Dictionary(("S", NameToken.Create("GoToR")), ("F", file), ("D", destination), ("Next", simple));
        var annotation = Dictionary(("Subtype", NameToken.Create("Link")), ("A", multiple),
            ("Rect", new ArrayToken([new NumericToken(0), new NumericToken(0), new NumericToken(100), new NumericToken(100)])),
            ("P", new IndirectReferenceToken(scenario == "wrong-owner" ? new(2, 0) : pageReference)));
        var page = Dictionary(("Annots", new ArrayToken(scenario == "duplicate" ? [annotationReference, annotationReference] : [annotationReference])));
        IToken? Resolve(IToken? value) => value is not IndirectReferenceToken reference ? value : reference.Data == annotationReference.Data ? annotation : NameToken.Create("Filespec");
        var otherCalls = 0;
        IToken? Other(IndirectReferenceToken _) { otherCalls++; return NameToken.Create("Filespec"); }
        IToken? Once(IndirectReferenceToken reference)
        {
            Assert.Equal(typeReference.Data, reference.Data);
            if (scenario.StartsWith("cancel-", StringComparison.Ordinal)) cancellation!.Cancel();
            return scenario switch { "io" or "cancel-io" => throw new IOException("Synthetic read failure"),
                "changed" => throw new PackageInputChangedException("Synthetic input change"), "cancel-null" => null,
                "cancel-wrong" => new StringToken("Filespec"), _ => NameToken.Create("Filespec") };
        }
        return (new PdfPigPackageHyperlinkReader(Resolve, new() { MaxPdfObjects = scenario == "budget" ? 1 : 500 }, token,
            resolveFileString: Other, resolveStructureIndex: Other, resolveFileType: scenario == "disabled" ? null : Once),
            [page], new() { [pageReference] = 1 }, () => otherCalls);
    }

    [Theory]
    [InlineData("2013-04-29", false, CheckStatus.NotApplicable)]
    [InlineData("2013-04-30", false, CheckStatus.Fail)]
    [InlineData(null, false, CheckStatus.NotEvaluated)]
    [InlineData("2026-12-01", true, CheckStatus.NotEvaluated)]
    public async Task IndirectPageTypeKeepsSourceDateAndPartialReport(string? date, bool missingSource, CheckStatus expected)
    {
        var fixture = await Fixture(Build("dictionary", firstFile: "<< /Type 9 0 R /F (target.pdf) >>", referencedFileObject: "/Filespec"), date, missingSource: missingSource);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(expected, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task IndirectPageTypeKeepsCaptureAllowanceAndCancelledProgress(int remaining)
    {
        var fixture = await Fixture(Build("dictionary", firstFile: "<< /Type 9 0 R /F (target.pdf) >>", referencedFileObject: "/Filespec"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status); Assert.Equal(remaining, run.FindingCount);
        var unbound = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        unbound.Observe(document with { CapturedSha256 = new string('0', 64) }, 1); Assert.Equal(CheckStatus.NotEvaluated, unbound.Finish(false)!.Status);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1)); Assert.Equal(CheckStatus.Fail, retained!.Status);
    }

    [Theory]
    [InlineData("dictionary", true, false)]
    [InlineData("dictionary", false, true)]
    [InlineData("array", true, true)]
    [InlineData("indirect", true, true)]
    public async Task IndirectPageFileRetainsEveryAction(string scenario, bool firstIndirect, bool nextIndirect)
    {
        const string file = "<< /Type /Filespec /F 9 0 R >>";
        var result = await Run(await Fixture(Build(scenario, firstFile: firstIndirect ? file : null,
            followingFile: nextIndirect ? file : null, referencedFileObject: "(target.pdf)")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(1, facts.QualifiedPageCount);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal("2", finding.Actual);
        Assert.Equal("page[1]/annotation[1]/A", finding.Location.FieldPath);
    }

    [Theory]
    [InlineData("<< /F 9 0 R >>", "(target.pdf)")]
    [InlineData("<< /Type /Filespec /F 9 0 R /UF (target.pdf) >>", "(target.pdf)")]
    [InlineData("<< /F 9 0 R /V false >>", "(target.pdf)")]
    [InlineData("<< /F 9 0 R /UF (target.pdf) >>", "<7461726765742e706466>")]
    public async Task IndirectPageFileRetainsEquivalentStrings(string file, string value)
    {
        var result = await Run(await Fixture(Build("three", "[0 /XYZ null null 0]", "[0 /FitB]", file, file, value)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(1, facts.QualifiedPageCount);
        Assert.Equal("3", Assert.Single(Assert.Single(result.Checks, item => item.RuleId == RuleId).Findings).Actual);
        Assert.Empty(facts.NonInheritingHyperlinkZooms);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("false")]
    [InlineData("42")]
    [InlineData("/target")]
    [InlineData("()")]
    [InlineData("[]")]
    [InlineData("10 0 R")]
    [InlineData("9 0 R")]
    public async Task IndirectPageFileRejectsNonstringsAndReferenceChains(string value)
    {
        var result = await Run(await Fixture(Build("dictionary", followingFile: "<< /F 9 0 R >>",
            referencedFileObject: value, referencedFileTail: "(target.pdf)")));
        Assert.Empty(Assert.Single(result.Documents).Facts!.MultipleHyperlinkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("<< /F 9 0 R /UF (other.pdf) >>")]
    [InlineData("<< /F 9 0 R /UF 9 0 R >>")]
    [InlineData("<< /F 9 0 R /Type 10 0 R >>")]
    [InlineData("<< /F 9 0 R /V 10 0 R >>")]
    [InlineData("<< /F 9 0 R /V true >>")]
    [InlineData("<< /F 9 0 R /FS /URL >>")]
    [InlineData("<< /F 9 0 R /EF << >> >>")]
    [InlineData("<< /F 9 0 R /Unknown true >>")]
    public async Task IndirectPageFileKeepsOtherFieldGates(string file)
    {
        var result = await Run(await Fixture(Build("dictionary", followingFile: file,
            referencedFileObject: "(target.pdf)", referencedFileTail: file.Contains("/Type", StringComparison.Ordinal) ? "/Filespec" : "false")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        var qualifiedType = file.Contains("/Type", StringComparison.Ordinal);
        if (qualifiedType) Assert.Equal(2, Assert.Single(facts.MultipleHyperlinkActions).Count);
        else Assert.Empty(facts.MultipleHyperlinkActions);
        Assert.Equal(qualifiedType ? CheckStatus.Fail : CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("single")]
    [InlineData("empty-array")]
    [InlineData("null")]
    [InlineData("invalid")]
    [InlineData("unknown-action")]
    [InlineData("wrong-type")]
    [InlineData("bad-file")]
    [InlineData("cycle")]
    [InlineData("conflict")]
    [InlineData("hidden")]
    [InlineData("bookmark")]
    [InlineData("open-action")]
    [InlineData("wrong-owner")]
    [InlineData("zero-rect")]
    [InlineData("text-annotation")]
    public async Task IndirectPageFileKeepsCompleteChainAndPageScope(string scenario)
    {
        const string file = "<< /F 9 0 R >>";
        var bytes = Build(scenario, firstFile: file, followingFile: file, referencedFileObject: "(target.pdf)");
        if (scenario is "bookmark" or "open-action")
        {
            using var stream = new MemoryStream(bytes); using var document = PdfDocument.Open(stream);
            Assert.Equal("target.pdf", Assert.IsType<StringToken>(document.Structure.GetObject(new(9, 0))!.Data).Data);
        }
        var result = await Run(await Fixture(bytes)); var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Empty(facts.MultipleHyperlinkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("qualified", 2)]
    [InlineData("disabled", null)]
    [InlineData("duplicate", null)]
    [InlineData("unknown-pages", null)]
    [InlineData("budget", null)]
    [InlineData("wrong-owner", null)]
    [InlineData("io", null)]
    public void IndirectPageFileReaderRequiresIndependentIdentityAndCallback(string scenario, int? expected)
    {
        var (reader, pages, numbers) = IndirectPageReader(scenario, CancellationToken.None);
        _ = reader.Read(pages, numbers, scenario == "unknown-pages" ? null : 1);
        if (expected is null) Assert.Empty(reader.MultipleActions);
        else Assert.Equal(expected, Assert.Single(reader.MultipleActions).Count);
    }

    [Theory]
    [InlineData("cancel-string")]
    [InlineData("cancel-null")]
    [InlineData("cancel-io")]
    [InlineData("changed")]
    public void IndirectPageFileReaderPreservesCallbackInterruption(string scenario)
    {
        using var cancellation = new CancellationTokenSource();
        var (reader, pages, numbers) = IndirectPageReader(scenario, cancellation.Token, cancellation);
        if (scenario == "changed") Assert.Throws<PackageInputChangedException>(() => reader.Read(pages, numbers, 1));
        else Assert.ThrowsAny<OperationCanceledException>(() => reader.Read(pages, numbers, 1));
        Assert.Empty(reader.MultipleActions);
    }

    private static (PdfPigPackageHyperlinkReader Reader, DictionaryToken[] Pages, Dictionary<IndirectReference, int> Numbers)
        IndirectPageReader(string scenario, CancellationToken token, CancellationTokenSource? cancellation = null)
    {
        static DictionaryToken Dictionary(params (string Key, IToken Value)[] pairs) => new(pairs.ToDictionary(pair => NameToken.Create(pair.Key), pair => pair.Value));
        var pageReference = new IndirectReference(3, 0); var annotationReference = new IndirectReferenceToken(new(6, 0));
        var fileReference = new IndirectReferenceToken(new(9, 0));
        var file = Dictionary(("F", fileReference));
        var destination = new ArrayToken([new NumericToken(0), NameToken.Create("Fit")]);
        var simple = Dictionary(("S", NameToken.Create("GoToR")), ("F", file), ("D", destination));
        var multiple = Dictionary(("S", NameToken.Create("GoToR")), ("F", file), ("D", destination), ("Next", simple));
        var annotation = Dictionary(("Subtype", NameToken.Create("Link")), ("A", multiple),
            ("Rect", new ArrayToken([new NumericToken(0), new NumericToken(0), new NumericToken(100), new NumericToken(100)])),
            ("P", new IndirectReferenceToken(scenario == "wrong-owner" ? new(2, 0) : pageReference)));
        var page = Dictionary(("Annots", new ArrayToken(scenario == "duplicate" ? [annotationReference, annotationReference] : [annotationReference])));
        IToken? Resolve(IToken? value) => value is not IndirectReferenceToken reference ? value : reference.Data == annotationReference.Data ? annotation : new StringToken("target.pdf");
        IToken? Once(IndirectReferenceToken reference)
        {
            Assert.Equal(fileReference.Data, reference.Data);
            if (scenario.StartsWith("cancel-", StringComparison.Ordinal)) cancellation!.Cancel();
            return scenario switch { "io" or "cancel-io" => throw new IOException("Synthetic read failure"),
                "changed" => throw new PackageInputChangedException("Synthetic input change"), "cancel-null" => null, _ => new StringToken("target.pdf") };
        }
        return (new PdfPigPackageHyperlinkReader(Resolve, new() { MaxPdfObjects = scenario == "budget" ? 1 : 500 }, token,
            scenario == "disabled" ? null : Once), [page], new() { [pageReference] = 1 });
    }

    [Theory]
    [InlineData("2013-04-29", false, CheckStatus.NotApplicable)]
    [InlineData("2013-04-30", false, CheckStatus.Fail)]
    [InlineData(null, false, CheckStatus.NotEvaluated)]
    [InlineData("2026-12-01", true, CheckStatus.NotEvaluated)]
    public async Task IndirectPageFileKeepsSourceDateAndPartialReport(string? date, bool missingSource, CheckStatus expected)
    {
        var fixture = await Fixture(Build("dictionary", firstFile: "<< /F 9 0 R >>", referencedFileObject: "(target.pdf)"), date, missingSource: missingSource);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(expected, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task IndirectPageFileKeepsCaptureAllowanceAndCancelledProgress(int remaining)
    {
        var fixture = await Fixture(Build("dictionary", firstFile: "<< /F 9 0 R >>", referencedFileObject: "(target.pdf)"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status); Assert.Equal(remaining, run.FindingCount);
        var unbound = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        unbound.Observe(document with { CapturedSha256 = new string('0', 64) }, 1);
        Assert.Equal(CheckStatus.NotEvaluated, unbound.Finish(false)!.Status);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1)); Assert.Equal(CheckStatus.Fail, retained!.Status);
    }

    [Theory]
    [InlineData("dictionary", true, false)]
    [InlineData("dictionary", false, true)]
    [InlineData("array", true, true)]
    [InlineData("indirect", true, true)]
    public async Task FilespecPageChainsRetainEveryAction(string scenario, bool firstDictionary, bool nextDictionary)
    {
        const string specification = "<< /Type /Filespec /F (target.pdf) >>";
        var result = await Run(await Fixture(Build(scenario, firstFile: firstDictionary ? specification : null,
            followingFile: nextDictionary ? specification : null)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(1, facts.QualifiedPageCount);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal("2", finding.Actual);
        Assert.Equal("page[1]/annotation[1]/A", finding.Location.FieldPath);
    }

    [Theory]
    [InlineData("<< /F (target.pdf) >>")]
    [InlineData("<< /Type /Filespec /F (target.pdf) /UF (target.pdf) >>")]
    [InlineData("<< /F (target.pdf) /V false >>")]
    [InlineData("<< /F <7461726765742e706466> /UF (target.pdf) >>")]
    public async Task FilespecPageChainsKeepSimpleEquivalentForms(string file)
    {
        var result = await Run(await Fixture(Build("three", "[0 /XYZ null null 0]", "[0 /FitB]", file, file)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(1, facts.QualifiedPageCount);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status); Assert.Equal("3", Assert.Single(check.Findings).Actual);
        Assert.Empty(facts.NonInheritingHyperlinkZooms);
    }

    [Theory]
    [InlineData("nested", "<< /F (target.pdf) >>", 3)]
    [InlineData("three", "8 0 R", 3)]
    [InlineData("indirect", "8 0 R", 2)]
    public async Task FilespecPageChainsKeepNestedAndIndirectIdentity(string scenario, string file, int expected)
    {
        var result = await Run(await Fixture(Build(scenario, "[0 /FitBH null]", "[0 /FitR 0 0 100 100]", file, file)));
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
        Assert.Equal(expected.ToString(CultureInfo.InvariantCulture), Assert.Single(
            Assert.Single(result.Checks, item => item.RuleId == RuleId).Findings).Actual);
    }

    [Theory]
    [InlineData("<< /F (target.pdf) /UF (other.pdf) >>")]
    [InlineData("<< /F (target.pdf) /UF null >>")]
    [InlineData("<< /F (target.pdf) /Type /Other >>")]
    [InlineData("<< /F (target.pdf) /Type null >>")]
    [InlineData("<< /F (target.pdf) /V true >>")]
    [InlineData("<< /F (target.pdf) /V null >>")]
    [InlineData("<< /F (target.pdf) /V (false) >>")]
    [InlineData("<< /F (target.pdf) /V 7 0 R >>")]
    [InlineData("<< /F 7 0 R >>")]
    [InlineData("<< /F null >>")]
    [InlineData("<< /F () >>")]
    [InlineData("<< /F /target >>")]
    [InlineData("<< /F (target.pdf) /FS /URL >>")]
    [InlineData("<< /F (target.pdf) /EF << >> >>")]
    [InlineData("<< /F (target.pdf) /RF << >> >>")]
    [InlineData("<< /F (target.pdf) /DOS (target.pdf) >>")]
    [InlineData("<< /F (target.pdf) /Mac (target.pdf) >>")]
    [InlineData("<< /F (target.pdf) /Unix (target.pdf) >>")]
    [InlineData("<< /F (target.pdf) /ID [(a) (b)] >>")]
    [InlineData("<< /F (target.pdf) /Unknown true >>")]
    public async Task FilespecPageUnknownTailCannotPublishPartialCount(string file)
    {
        var result = await Run(await Fixture(Build("dictionary", firstFile: "<< /F (target.pdf) >>", followingFile: file)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Empty(facts.MultipleHyperlinkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("single")]
    [InlineData("empty-array")]
    [InlineData("null")]
    [InlineData("invalid")]
    [InlineData("unknown-action")]
    [InlineData("wrong-type")]
    [InlineData("bad-file")]
    [InlineData("cycle")]
    [InlineData("conflict")]
    [InlineData("hidden")]
    [InlineData("bookmark")]
    [InlineData("open-action")]
    [InlineData("wrong-owner")]
    [InlineData("zero-rect")]
    [InlineData("text-annotation")]
    public async Task FilespecPageChainsKeepCallerAndCompletePageScope(string scenario)
    {
        const string file = "<< /F (target.pdf) >>";
        var result = await Run(await Fixture(Build(scenario, firstFile: file, followingFile: file)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Empty(facts.MultipleHyperlinkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task FilespecPageChainsKeepCaptureAllowanceAndCancelledProgress(int remaining)
    {
        var fixture = await Fixture(Build("dictionary", firstFile: "<< /F (target.pdf) >>"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status);
        var unbound = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        unbound.Observe(document with { CapturedSha256 = new string('0', 64) }, 1);
        Assert.Equal(CheckStatus.NotEvaluated, unbound.Finish(false)!.Status);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            result => { retained = result; if (result.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status); Assert.Single(retained.Findings);
    }

    [Theory]
    [InlineData("2013-04-29", false, CheckStatus.NotApplicable)]
    [InlineData("2013-04-30", false, CheckStatus.Fail)]
    [InlineData(null, false, CheckStatus.NotEvaluated)]
    [InlineData("2026-12-01", true, CheckStatus.NotEvaluated)]
    public async Task FilespecPageChainsKeepSourceDateAndPartialReport(string? date, bool missingSource, CheckStatus expected)
    {
        var fixture = await Fixture(Build("dictionary", firstFile: "<< /F (target.pdf) >>"), date, missingSource: missingSource);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(expected, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(false, 500, 64, 100, null)]
    [InlineData(true, 500, 64, 100, 3)]
    [InlineData(true, 1, 64, 100, null)]
    [InlineData(true, 500, 0, 100, null)]
    [InlineData(true, 500, 64, 2, null)]
    public void FilespecPageChainsNeedExplicitSwitchAndFullBudgets(bool enabled, int work, int depth, int links, int? expected)
    {
        const string file = "<< /Type /Filespec /F (target.pdf) /UF (target.pdf) /V false >>";
        using var stream = new MemoryStream(Build("three", firstFile: file, followingFile: file));
        using var document = PdfDocument.Open(stream, new ParsingOptions { UseLenientParsing = false });
        IToken? Resolve(IToken? value) => value is IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data)?.Data : value;
        var annotation = Assert.IsType<DictionaryToken>(document.Structure.GetObject(new(6, 0))!.Data);
        var limits = new PackageReadLimits { MaxPdfObjects = work, MaxPdfDepth = depth, MaxPdfLinks = links };
        Assert.Equal(expected, new PdfPigPackageBookmarkActionReader(Resolve, limits, CancellationToken.None,
            allowFileSpecification: enabled).Read(annotation));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => new PdfPigPackageBookmarkActionReader(Resolve, limits, cancellation.Token,
            allowFileSpecification: enabled).Read(annotation));
    }

    [Theory]
    [InlineData("dictionary", "[0 /FitR 0 0 100 100]", "[0 /Fit]", "2")]
    [InlineData("array", "[0 /Fit]", "[0 /FitB]", "2")]
    [InlineData("nested", "[0 /FitBH null]", "[1 /FitBV 0]", "3")]
    [InlineData("indirect", "[0 /FitBV null]", "[0 /FitR -10 -20 100 200]", "2")]
    [InlineData("three", "[0 /FitB]", "[0 /FitBH 100]", "3")]
    public async Task CompleteBoxFitPageLinkChainRetainsEveryAction(string scenario, string destination, string nextDestination, string count)
    {
        var result = await Run(await Fixture(Build(scenario, destination, nextDestination)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(1, facts.QualifiedPageCount);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal(count, Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData("[0 /FitB 0]")]
    [InlineData("[0 /FitBH]")]
    [InlineData("[0 /FitBV null 1]")]
    [InlineData("[0 /FitBH (0)]")]
    [InlineData("[0 /FitBV false]")]
    [InlineData("[0 /FitR null 0 100 100]")]
    [InlineData("[0 /FitR 0 null 100 100]")]
    [InlineData("[0 /FitR 0 0 null 100]")]
    [InlineData("[0 /FitR 0 0 100 null]")]
    [InlineData("[0 /FitR 0 0 100]")]
    [InlineData("[0 /FitR 0 0 100 100 1]")]
    [InlineData("[0 /FitR 0 0 0 100]")]
    [InlineData("[0 /FitR 100 0 0 100]")]
    [InlineData("[0 /FitR 0 100 100 0]")]
    [InlineData("[-1 /FitB]")]
    [InlineData("[0.5 /FitBH null]")]
    [InlineData("[3 0 R /FitBV 0]")]
    public async Task InvalidBoxFitTailCannotPublishPartialPageLinkCount(string following)
    {
        var result = await Run(await Fixture(Build("dictionary", "[0 /FitB]", following)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(1, facts.QualifiedPageCount);
        Assert.Empty(facts.MultipleHyperlinkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("single")]
    [InlineData("empty-array")]
    [InlineData("null")]
    [InlineData("invalid")]
    [InlineData("unknown-action")]
    [InlineData("wrong-type")]
    [InlineData("bad-file")]
    [InlineData("cycle")]
    [InlineData("conflict")]
    [InlineData("hidden")]
    [InlineData("bookmark")]
    [InlineData("open-action")]
    public async Task BoxFitDoesNotBypassPageIdentityOrCompleteChain(string scenario)
    {
        var result = await Run(await Fixture(Build(scenario, "[0 /FitBH null]", "[0 /FitR 0 0 100 100]")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(1, facts.QualifiedPageCount);
        Assert.Empty(facts.MultipleHyperlinkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task BoxFitPageLinkChainHonorsAllowanceAndCancelledProgress(int remaining)
    {
        var fixture = await Fixture(Build("dictionary", "[0 /FitB]", "[0 /FitR 0 0 100 100]"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status);
        Assert.Equal(remaining, run.FindingCount);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            result => { retained = result; if (result.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status); Assert.Single(retained.Findings);
    }

    [Fact]
    public async Task BoxFitPageLinkChainRemainsPartialInReport()
    {
        var fixture = await Fixture(Build("dictionary", "[0 /FitBH null]", "[0 /FitBV 0]"));
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("dictionary", "[0 /FitH null]", "[0 /Fit]", "2")]
    [InlineData("array", "[0 /Fit]", "[0 /FitV 0]", "2")]
    [InlineData("nested", "[0 /FitH 100]", "[1 /FitV null]", "3")]
    [InlineData("indirect", "[0 /FitV null]", "[0 /FitH -10]", "2")]
    [InlineData("three", "[0 /FitH null]", "[0 /FitV 0]", "3")]
    public async Task CompleteAxisFitPageLinkChainRetainsEveryAction(string scenario, string destination, string nextDestination, string count)
    {
        var result = await Run(await Fixture(Build(scenario, destination, nextDestination)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(1, facts.QualifiedPageCount);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal(count, Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData("[0 /FitH]")]
    [InlineData("[0 /FitV]")]
    [InlineData("[0 /FitH 0 1]")]
    [InlineData("[0 /FitV null 1]")]
    [InlineData("[0 /FitH (0)]")]
    [InlineData("[0 /FitV false]")]
    [InlineData("[0 /FitH /zero]")]
    [InlineData("[0 /FitV []]")]
    [InlineData("[-1 /FitH null]")]
    [InlineData("[0.5 /FitV 0]")]
    [InlineData("[3 0 R /FitH null]")]
    public async Task InvalidAxisFitTailCannotPublishPartialPageLinkCount(string following)
    {
        var result = await Run(await Fixture(Build("dictionary", "[0 /FitH null]", following)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(1, facts.QualifiedPageCount);
        Assert.Empty(facts.MultipleHyperlinkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("single")]
    [InlineData("empty-array")]
    [InlineData("null")]
    [InlineData("invalid")]
    [InlineData("unknown-action")]
    [InlineData("wrong-type")]
    [InlineData("bad-file")]
    [InlineData("cycle")]
    [InlineData("conflict")]
    [InlineData("hidden")]
    [InlineData("bookmark")]
    [InlineData("open-action")]
    public async Task AxisFitDoesNotBypassPageIdentityOrCompleteChain(string scenario)
    {
        var result = await Run(await Fixture(Build(scenario, "[0 /FitH null]", "[0 /FitV 0]")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(1, facts.QualifiedPageCount);
        Assert.Empty(facts.MultipleHyperlinkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task AxisFitPageLinkChainHonorsAllowanceAndCancelledProgress(int remaining, CheckStatus expected)
    {
        var fixture = await Fixture(Build("dictionary", "[0 /FitH null]", "[0 /FitV 0]"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(expected, run.Finish(true)!.Status); Assert.Equal(remaining, run.FindingCount);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            result => { retained = result; if (result.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status); Assert.Single(retained.Findings);
    }

    [Fact]
    public async Task AxisFitPageLinkChainRemainsPartialInReport()
    {
        var fixture = await Fixture(Build("dictionary", "[0 /FitH null]", "[0 /FitV 0]"));
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("dictionary", "[0 /XYZ null null null]", "[0 /Fit]", "2")]
    [InlineData("array", "[0 /Fit]", "[0 /XYZ 0 100 0]", "2")]
    [InlineData("nested", "[0 /XYZ null null 1.25]", "[0 /XYZ null null null]", "3")]
    [InlineData("indirect", "[0 /XYZ null null null]", "[0 /XYZ null null null]", "2")]
    [InlineData("three", "[0 /XYZ null null null]", "[0 /XYZ null null 1.25]", "3")]
    public async Task QualifiedXyzHyperlinkChainRetainsAllActions(string scenario, string destination, string nextDestination, string count)
    {
        var result = await Run(await Fixture(Build(scenario, destination, nextDestination)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(1, facts.QualifiedPageCount);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal(count, Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData("[-1 /XYZ null null null]")]
    [InlineData("[0.5 /XYZ null null null]")]
    [InlineData("[3 0 R /XYZ null null null]")]
    [InlineData("[0 /XYZ (0) null null]")]
    [InlineData("[0 /XYZ null /Top null]")]
    [InlineData("[0 /XYZ null null -1]")]
    [InlineData("[0 /XYZ null null (1)]")]
    [InlineData("[0 /XYZ null null]")]
    [InlineData("[0 /XYZ null null null 0]")]
    public async Task InvalidXyzTailDoesNotPublishPartialHyperlinkChain(string destination)
    {
        var result = await Run(await Fixture(Build("dictionary", "[0 /XYZ null null null]", destination)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(1, facts.QualifiedPageCount);
        Assert.Empty(facts.MultipleHyperlinkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("single")]
    [InlineData("empty-array")]
    [InlineData("null")]
    [InlineData("invalid")]
    [InlineData("unknown-action")]
    [InlineData("wrong-type")]
    [InlineData("bad-file")]
    [InlineData("cycle")]
    [InlineData("conflict")]
    [InlineData("hidden")]
    [InlineData("bookmark")]
    [InlineData("open-action")]
    public async Task XyzDoesNotBypassPageIdentityOrCompleteChain(string scenario)
    {
        var result = await Run(await Fixture(Build(scenario, "[0 /XYZ null null null]", "[0 /XYZ null null null]")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Equal(1, facts.QualifiedPageCount);
        Assert.Empty(facts.MultipleHyperlinkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("dictionary", CheckStatus.Fail)]
    [InlineData("array", CheckStatus.Fail)]
    [InlineData("three", CheckStatus.Fail)]
    [InlineData("indirect", CheckStatus.Fail)]
    [InlineData("nested", CheckStatus.Fail)]
    [InlineData("single", CheckStatus.NotEvaluated)]
    [InlineData("empty-array", CheckStatus.NotEvaluated)]
    [InlineData("null", CheckStatus.NotEvaluated)]
    [InlineData("invalid", CheckStatus.NotEvaluated)]
    [InlineData("unknown-action", CheckStatus.NotEvaluated)]
    [InlineData("wrong-type", CheckStatus.NotEvaluated)]
    [InlineData("bad-file", CheckStatus.NotEvaluated)]
    [InlineData("cycle", CheckStatus.NotEvaluated)]
    [InlineData("conflict", CheckStatus.NotEvaluated)]
    [InlineData("hidden", CheckStatus.NotEvaluated)]
    [InlineData("bookmark", CheckStatus.NotEvaluated)]
    [InlineData("open-action", CheckStatus.NotEvaluated)]
    public async Task MultipleActionsRequireQualifiedHyperlinkAndCompleteChain(string scenario, CheckStatus expected)
    {
        var result = await Run(await Fixture(Build(scenario)));
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(expected, check.Status);
        if (expected == CheckStatus.Fail)
        {
            var finding = Assert.Single(check.Findings);
            Assert.Equal(ValidationSeverity.Warning, finding.Severity);
            Assert.Equal("0001/report.pdf", finding.Location.LogicalPath);
            Assert.Contains("page[1]", finding.Location.FieldPath);
            Assert.Equal(scenario is "three" or "nested" ? "3" : "2", finding.Actual);
            Assert.Contains("future submissions", finding.RecommendedAction);
            Assert.DoesNotContain("Replace", finding.RecommendedAction);
        }
        else Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("2013-04-29", CheckStatus.NotApplicable)]
    [InlineData("2013-04-30", CheckStatus.Fail)]
    [InlineData(null, CheckStatus.NotEvaluated)]
    public async Task EffectiveDateIsExplicit(string? date, CheckStatus expected)
    {
        var result = await Run(await Fixture(Build("dictionary"), date));
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("multiple", 2, false)]
    [InlineData("separate", null, false)]
    [InlineData("duplicate", null, false)]
    [InlineData("unknown-pages", null, false)]
    [InlineData("budget", null, false)]
    [InlineData("io", null, false)]
    [InlineData("cycle", null, false)]
    [InlineData("multiple", 2, true)]
    [InlineData("separate", null, true)]
    [InlineData("duplicate", null, true)]
    [InlineData("unknown-pages", null, true)]
    [InlineData("budget", null, true)]
    [InlineData("io", null, true)]
    [InlineData("cycle", null, true)]
    public void ReaderRequiresUniqueLinkAndCompleteInventory(string scenario, int? expected, bool xyz)
    {
        static DictionaryToken Dictionary(params (string Key, IToken Value)[] pairs) => new(pairs.ToDictionary(pair => NameToken.Create(pair.Key), pair => pair.Value));
        var pageReference = new IndirectReference(3, 0); var annotationReference = new IndirectReferenceToken(new(6, 0));
        var otherReference = new IndirectReferenceToken(new(7, 0)); var actionReference = new IndirectReferenceToken(new(8, 0));
        var destination = xyz ? new ArrayToken([new NumericToken(0), NameToken.Create("XYZ"), NullToken.Instance, NullToken.Instance, NullToken.Instance]) :
            new ArrayToken([new NumericToken(0), NameToken.Create("Fit")]);
        var simple = Dictionary(("S", NameToken.Create("GoToR")), ("F", new StringToken("target.pdf")), ("D", destination));
        var multiple = Dictionary(("S", NameToken.Create("GoToR")), ("F", new StringToken("target.pdf")), ("D", destination), ("Next", scenario == "cycle" ? actionReference : simple));
        var annotation = Dictionary(("Subtype", NameToken.Create("Link")), ("Rect", new ArrayToken([new NumericToken(0), new NumericToken(0), new NumericToken(100), new NumericToken(100)])), ("A", scenario == "separate" ? simple : multiple));
        var page = Dictionary(("Annots", new ArrayToken(scenario == "duplicate" ? [annotationReference, annotationReference] : scenario == "separate" ? [annotationReference, otherReference] : [annotationReference])));
        IToken? Resolve(IToken? value) => value is not IndirectReferenceToken reference ? value : scenario == "io" ? throw new IOException("opaque") : reference.Data == actionReference.Data ? multiple : annotation;
        var reader = new PdfPigPackageHyperlinkReader(Resolve, new() { MaxPdfObjects = scenario == "budget" ? 1 : 500 }, CancellationToken.None);
        _ = reader.Read([page], new Dictionary<IndirectReference, int> { [pageReference] = 1 }, scenario == "unknown-pages" ? null : 1);
        if (expected is null) Assert.Empty(reader.MultipleActions);
        else Assert.Equal(expected, Assert.Single(reader.MultipleActions).Count);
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
    [InlineData("single-count")]
    [InlineData("excess-count")]
    [InlineData("label-only")]
    public async Task LegacyOrContradictoryFactsCannotProveMultipleActions(string scenario)
    {
        var fixture = await Fixture(Build("dictionary"));
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.pdf");
        var basics = new PdfInspectionResult("1.4", scenario == "encrypted", false, true, true, [], false, [],
            PageCount: scenario == "no-pages" ? null : 1, ParseError: scenario == "parse" ? "opaque" : null);
        var facts = new PackagePdfFacts(basics, [new("page[1]/A/Next", 1, new(FileSpecification: "target.pdf"))], [], false, false,
            contentProcessing: scenario == "legacy" ? PdfContentProcessingStatus.Unknown : PdfContentProcessingStatus.Processed,
            qualifiedPageCount: scenario == "unqualified-pages" ? null : scenario == "page-conflict" ? 2 : 1,
            multipleHyperlinkActions: scenario == "label-only" ? [] : [new("page[1]/annotation[1]/A", scenario == "wrong-page" ? 2 : 1, scenario == "single-count" ? 1 : scenario == "excess-count" ? int.MaxValue : 2)]);
        var run = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(file.LogicalPath, facts, scenario == "hash" ? new string('0', 64) : file.Sha256), 10);
        Assert.Equal(CheckStatus.NotEvaluated, run.Finish(false)!.Status); Assert.Equal(0, run.FindingCount);
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated, false)]
    [InlineData(1, CheckStatus.Fail, false)]
    [InlineData(0, CheckStatus.NotEvaluated, true)]
    [InlineData(1, CheckStatus.Fail, true)]
    public async Task FindingBudgetAndRepeatedObservationAreBounded(int remaining, CheckStatus expected, bool xyz)
    {
        var fixture = await Fixture(Build("dictionary", xyz ? "[0 /XYZ null null null]" : "[0 /Fit]")); var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining); run.Observe(document, 10);
        Assert.Equal(expected, run.Finish(true)!.Status); Assert.Equal(remaining, run.FindingCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task CancellationRetainsInitialUnknownOrKnownFailure(bool afterFailure, bool xyz)
    {
        var fixture = await Fixture(Build("dictionary", xyz ? "[0 /XYZ null null null]" : "[0 /Fit]")); var document = Assert.Single((await Run(fixture)).Documents);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            var run = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
                result => { retained = result; if (!afterFailure || result.Status == CheckStatus.Fail) cancellation.Cancel(); });
            run.Observe(document, 10);
        });
        Assert.Equal(afterFailure ? CheckStatus.Fail : CheckStatus.NotEvaluated, retained!.Status);
    }

    [Theory]
    [InlineData(3, CheckStatus.NotEvaluated)]
    [InlineData(4, CheckStatus.Fail)]
    public async Task SharedBudgetOnlyRetainsAllocatedFindings(int limit, CheckStatus expected)
    {
        var result = await Run(await Fixture(Build("dictionary"), limits: new() { MaxXmlFindings = limit }));
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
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

    [Fact]
    public async Task MissingArchivedSourceRemainsUnknown()
    {
        var result = await Run(await Fixture(Build("dictionary"), missingSource: true));
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PartialCoverageRetainsLocatedFailure(bool xyz)
    {
        var fixture = await Fixture(Build("dictionary", xyz ? "[0 /XYZ null null null]" : "[0 /Fit]"));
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
    public async Task ConflictingActionIdentityCannotAuthorizeFinding(bool pageConflict, bool independent)
    {
        var fixture = await Fixture(Build("dictionary"));
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.pdf");
        var original = new PdfHyperlinkActionCount("page[1]/annotation[1]/A", 1, 2);
        var other = pageConflict ? original with { PageNumber = 2 } : original with { Count = 1 };
        var actions = new List<PdfHyperlinkActionCount> { original, other };
        if (independent) actions.Add(new("page[1]/annotation[2]/A", 1, 3));
        var basics = new PdfInspectionResult("1.4", false, false, true, true, [], false, [], PageCount: 1);
        var facts = new PackagePdfFacts(basics, [], [], true, true, contentProcessing: PdfContentProcessingStatus.Processed,
            qualifiedPageCount: 1, multipleHyperlinkActions: actions);
        var run = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(file.LogicalPath, facts, file.Sha256), 10);
        var check = run.Finish(false)!;
        Assert.Equal(independent ? CheckStatus.Fail : CheckStatus.NotEvaluated, check.Status);
        Assert.Equal(independent ? 1 : 0, check.Findings.Count);
        if (independent) Assert.Equal("page[1]/annotation[2]/A", Assert.Single(check.Findings).Location.FieldPath);
        actions.Reverse();
        foreach (var remaining in new[] { 0, 1 })
        {
            var reversed = new PackagePdfFacts(basics, [], [], true, true, contentProcessing: PdfContentProcessingStatus.Processed,
                qualifiedPageCount: 1, multipleHyperlinkActions: actions);
            var bounded = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            bounded.Observe(new(file.LogicalPath, reversed, file.Sha256), remaining);
            Assert.Equal(independent ? remaining : 0, bounded.FindingCount);
        }
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("", 1)]
    [InlineData(" ", 1)]
    [InlineData("page[1]/annotation[1]/A", 0)]
    [InlineData("page[1]/annotation[2]/A", 2)]
    public async Task DuplicateOrUnlocatedActionCountsDoNotAuthorizeExtraFindings(string? otherPath, int expected)
    {
        var fixture = await Fixture(Build("dictionary"));
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.pdf");
        var basics = new PdfInspectionResult("1.4", false, false, true, true, [], false, [], PageCount: 1);
        var facts = new PackagePdfFacts(basics, [], [], true, true, contentProcessing: PdfContentProcessingStatus.Processed,
            qualifiedPageCount: 1, multipleHyperlinkActions: [new(otherPath!, 1, 2), new("page[1]/annotation[1]/A", 1, 2)]);
        var run = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(file.LogicalPath, facts, file.Sha256), 10);
        Assert.Equal(expected, run.FindingCount);
        Assert.Equal(expected > 0 ? CheckStatus.Fail : CheckStatus.NotEvaluated, run.Finish(false)!.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IncompleteActionIdentityScanCannotPublish(bool conflictLast)
    {
        var baseline = await Fixture(Build("dictionary"));
        var fixture = await Fixture(Build("dictionary"), limits: new PackageReadLimits { MaxPdfObjects = baseline.Input.Packages.Target.Manifest.Files.Count + 3 });
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.pdf");
        var basics = new PdfInspectionResult("1.4", false, false, true, true, [], false, [], PageCount: 1);
        var facts = new PackagePdfFacts(basics, [], [], true, true, contentProcessing: PdfContentProcessingStatus.Processed,
            qualifiedPageCount: 1, multipleHyperlinkActions: [new("page[1]/annotation[1]/A", 1, 2), new("page[1]/annotation[2]/A", 1, 3),
                new(conflictLast ? "page[1]/annotation[1]/A" : "page[1]/annotation[3]/A", 2, 1)]);
        var run = new FdaPdfMultipleHyperlinkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(file.LogicalPath, facts, file.Sha256), 10);
        Assert.Equal(CheckStatus.NotEvaluated, run.Finish(false)!.Status);
        Assert.Equal(0, run.FindingCount);
    }
    private sealed record FixtureData(PackageDeliveryInput Input, PackageFileInspection Files, PackageStandardsContext Context);
    private static async Task<FixtureData> Fixture(byte[]? pdf, string? date = "2026-11-26", PackageReadLimits? limits = null, bool missingSource = false)
    {
        var snapshot = await new StandardsSnapshotService(new InMemoryStandardsSnapshotStore(), new FdaEctd322StandardsProfileProvider()).CaptureAsync("us-fda-ectd-3.2.2");
        if (missingSource)
        {
            const string hash = "2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c";
            Assert.Contains(snapshot.Resources, item => item.Sha256 == hash);
            snapshot = StandardsProfileSnapshot.Create(snapshot.Descriptor with { Provenance = snapshot.Descriptor.Provenance.Where(item => item.Sha256 != hash).ToArray() }, snapshot.Resources.Where(item => item.Sha256 != hash), snapshot.AcquiredUtc);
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
        public string SourceId => "fda5203";
        public PackageSourceKind SourceKind => PackageSourceKind.Directory;
        public PackageInputManifest Manifest { get; }
        public string? ArchiveSha256 => null;
        public string InputDigest => Manifest.Digest;
        public PackageReadLimits Limits { get; }
        public Stream OpenRead(string path) => new MemoryStream(_files[path], false);
        public Task VerifyUnchangedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static byte[] Build(string scenario, string destination = "[0 /Fit]", string nextDestination = "[0 /Fit]",
        string? firstFile = null, string? followingFile = null, string? referencedFileObject = null, string? referencedFileTail = null)
    {
        var simple = "<< /S /GoToR /F " + (followingFile ?? "(target.pdf)") + " /D " + nextDestination + " >>";
        var next = scenario switch {
            "single" => "", "array" => " /Next [" + simple + "]", "three" => " /Next [" + simple + " " + simple + "]",
            "nested" => " /Next << /S /GoToR /F " + (followingFile ?? "(target.pdf)") + " /D " + nextDestination + " /Next " + simple + " >>",
            "empty-array" => " /Next []", "null" => " /Next null", "invalid" => " /Next 12", "indirect" or "cycle" => " /Next 7 0 R",
            "unknown-action" => " /Next << /S /Unknown >>", "wrong-type" => " /Next << /Type /Bogus /S /GoToR /F (target.pdf) /D [0 /Fit] >>",
            "bad-file" => " /Next << /S /GoToR /D [0 /Fit] >>", _ => " /Next " + simple };
        var action = "<< /S /GoToR /F " + (firstFile ?? "(target.pdf)") + " /D " + destination + next + " >>";
        if (scenario is "bookmark" or "open-action")
        {
            var references = scenario == "bookmark" ? new List<string> {
                "<< /Type /Outlines /First 8 0 R /Last 8 0 R /Count 1 >>", "<< /Title (bookmark) /Parent 7 0 R /A " + action + " >>" } : [];
            if (referencedFileObject is not null)
            {
                if (scenario == "open-action") references.AddRange(["null", "null"]);
                references.Add(referencedFileObject);
            }
            return PdfPigPackageInspectorTests.Build("/Dest [3 0 R /Fit]", scenario == "bookmark" ? "/Outlines 7 0 R" : "/OpenAction " + action, references.ToArray());
        }
        var extra = new List<string> {
            scenario == "cycle" ? "<< /S /GoToR /F (target.pdf) /D " + nextDestination + " /Next 7 0 R >>" : simple,
            "<< /Type /Filespec /F (target.pdf) /V false >>" };
        if (referencedFileObject is not null) extra.Add(referencedFileObject);
        if (referencedFileTail is not null) extra.Add(referencedFileTail);
        var pdf = PdfPigPackageInspectorTests.Build("/A " + action + (scenario == "conflict" ? " /Dest [3 0 R /Fit]" : "") +
            (scenario == "hidden" ? " /F 2" : "") + (scenario == "wrong-owner" ? " /P 2 0 R" : ""), "", extra.ToArray());
        // Equal-length changes retain the synthetic xref offsets.
        var text = System.Text.Encoding.ASCII.GetString(pdf);
        if (scenario == "zero-rect") text = text.Replace("/Rect [0 0 100 100]", "/Rect [0 0 000 100]", StringComparison.Ordinal);
        if (scenario == "text-annotation") text = text.Replace("/Subtype /Link", "/Subtype /Text", StringComparison.Ordinal);
        return System.Text.Encoding.ASCII.GetBytes(text);
    }
}
