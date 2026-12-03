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

public sealed class FdaPdfMultipleBookmarkActionsRuleTests
{
    private const string RuleId = "FDA47-5103";

    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "")]
    [InlineData(false, "/IsMap true")]
    public async Task CompleteOriginalUriBookmarkChainReportsMultipleActions(bool array, string extra)
    {
        var result = await Run(await Fixture(UriChain(array, extra)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.True(facts.Basics.HasBookmarks);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal("2", Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData("<< /S /GoToR /F (target.pdf) /D [0 /Fit] >>", "", 2)]
    [InlineData("<< /Type /Action /S /URI /URI (http://example.test/second) /IsMap false >>", "", 2)]
    [InlineData("<< /S /URI /URI (https://example.test/second) /Next [] >>", "", 2)]
    [InlineData("<< /S /URI /URI <68747470733a2f2f6578616d706c652e746573742f> >>", "", 2)]
    [InlineData("<< /S /URI /URI (https://example.test/second) >>", "<< /S /GoToR /F (target.pdf) /D [0 /Fit] /Next 10 0 R >>", 2)]
    public async Task UriChainsComposeWithQualifiedOriginalRemoteActions(string tail, string first, int count)
    {
        var result = await Run(await Fixture(UriChain(tail: tail, first: first.Length == 0 ? null : first)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Equal(count, Assert.Single(facts.MultipleBookmarkActions).Count);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("<< /S /URI >>")]
    [InlineData("<< /S /URI /URI () >>")]
    [InlineData("<< /S /URI /URI /Name >>")]
    [InlineData("<< /S /URI /URI (relative/path) >>")]
    [InlineData("<< /S /URI /URI (mailto:test@example.test) >>")]
    [InlineData("<< /S /URI /URI (https://example.test/has space) >>")]
    [InlineData("<< /S /URI /URI (https://example.test/%GG) >>")]
    [InlineData("<< /S /URI /URI (https://example.test/) /IsMap null >>")]
    [InlineData("<< /S /URI /URI (https://example.test/) /Next null >>")]
    [InlineData("<< /S /URI /URI (https://example.test/) /Next 9 0 R >>")]
    [InlineData("<< /S /URI /URI (https://example.test/) /Next << /S /Unknown >> >>")]
    [InlineData("<< /S /URI /URI (https://example.test/) /Next << /S /GoToR /F (target.pdf) /D [0 /Fit] >> >>")]
    [InlineData("<< /S /URI /URI (https://example.test/) /Unknown true >>")]
    [InlineData("<< /S /URI /URI (https://example.test/) /URI (https://other.test/) >>")]
    [InlineData("<< /S /URI /URI (https://example.test/) /#55RI (https://other.test/) >>")]
    public async Task UriUnknownOrAmbiguousChainTailCannotPublishPrefixCount(string tail)
    {
        var result = await Run(await Fixture(UriChain(tail: tail)));
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("/Next [10 0 R]", "", "", "")]
    [InlineData("/S /URI", "", "", "")]
    [InlineData("", "/A 9 0 R", "", "")]
    [InlineData("", "/Dest [3 0 R /Fit]", "", "")]
    [InlineData("", "", "/Outlines 7 0 R", "")]
    [InlineData("", "", "", "/First 8 0 R")]
    public async Task UriActionsRequireOriginalCompleteBookmarkIdentity(string extra, string item, string catalog, string root)
    {
        var result = await Run(await Fixture(UriChain(extra: extra, itemExtra: item, catalogExtra: catalog, rootExtra: root)));
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("default")]
    [InlineData("false")]
    [InlineData("cancel-false")]
    [InlineData("io")]
    [InlineData("changed")]
    [InlineData("limit")]
    public void UriOriginalActionCallbackIsDefaultClosedAndPreservesFailures(string scenario)
    {
        using var stream = new MemoryStream(UriChain());
        using var document = PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        IToken? Resolve(IToken? value) => value is IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data)?.Data : value;
        var item = Assert.IsType<DictionaryToken>(document.Structure.GetObject(new(8, 0))!.Data);
        var reader = new PdfPigPackageBookmarkActionReader(Resolve, new(), cancellation.Token, qualifyUriAction: scenario == "default" ? null : (_, _) =>
        {
            if (scenario == "cancel-false") cancellation.Cancel();
            if (scenario == "io") throw new IOException("Original URI unavailable.");
            if (scenario == "changed") throw new PackageInputChangedException("uri-fixture");
            if (scenario == "limit") throw new PdfInspectionLimitException("Original URI budget.");
            return false;
        });
        if (scenario == "cancel-false") Assert.ThrowsAny<OperationCanceledException>(() => reader.Read(item));
        else if (scenario == "changed") Assert.Throws<PackageInputChangedException>(() => reader.Read(item));
        else Assert.Null(reader.Read(item));
    }

    [Theory]
    [InlineData(1, 64, 100)]
    [InlineData(200, 0, 100)]
    [InlineData(200, 64, 1)]
    public void UriActionChainRemainsBounded(int work, int depth, int links)
    {
        using var stream = new MemoryStream(UriChain());
        using var document = PdfDocument.Open(stream);
        var item = Assert.IsType<DictionaryToken>(document.Structure.GetObject(new(8, 0))!.Data);
        var reader = new PdfPigPackageBookmarkActionReader(value => value is IndirectReferenceToken reference
            ? document.Structure.GetObject(reference.Data)?.Data : value,
            new() { MaxPdfObjects = work, MaxPdfDepth = depth, MaxPdfLinks = links }, CancellationToken.None,
            qualifyUriAction: (_, _) => true);
        Assert.Null(reader.Read(item));
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task UriFindingBudgetCancellationAndPartialCoverageRemainQualified(int allowance, CheckStatus expected)
    {
        var fixture = await Fixture(UriChain());
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, allowance); Assert.Equal(expected, run.Finish(true)!.Status);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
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
        string itemExtra = "", string catalogExtra = "", string rootExtra = "", string? first = null) => PdfPigPackageInspectorTests.Build(
        "/Dest [3 0 R /Fit]", "/Outlines 7 0 R " + catalogExtra,
        "<< /Type /Outlines /First 8 0 R /Last 8 0 R /Count 1 " + rootExtra + " >>",
        "<< /Title (web actions) /Parent 7 0 R /A 9 0 R " + itemExtra + " >>",
        first ?? "<< /S /URI /URI (https://example.test/first) /Next " + (array ? "[10 0 R]" : "10 0 R") + " " + extra + " >>",
        tail ?? "<< /S /URI /URI (https://example.test/second) >>");

    [Theory]
    [InlineData("dictionary", true, false)]
    [InlineData("dictionary", false, true)]
    [InlineData("array", true, true)]
    [InlineData("indirect", true, true)]
    public async Task IndirectFilespecTypeRetainsCompleteBookmarkActionCount(string scenario, bool firstIndirect, bool nextIndirect)
    {
        const string file = "<< /Type 11 0 R /F (target.pdf) >>";
        var result = await Run(await Fixture(Build(scenario, firstFile: firstIndirect ? file : null,
            followingFile: nextIndirect ? file : null, referencedFileObject: "/Filespec")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.True(facts.Basics.HasBookmarks);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal("2", Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData("<< /Type 11 0 R /F (target.pdf) >>", "/Filespec", "null")]
    [InlineData("<< /Type 11 0 R /F <7461726765742e706466> /UF (target.pdf) /V false >>", "/Filespec", "null")]
    [InlineData("<< /Type 12 0 R /F 11 0 R >>", "(target.pdf)", "/Filespec")]
    [InlineData("<< /Type 12 0 R /F 11 0 R /UF (target.pdf) >>", "<7461726765742e706466>", "/Filespec")]
    public async Task IndirectFilespecTypeComposesWithIndependentFileString(string file, string value, string tail)
    {
        var result = await Run(await Fixture(Build("three", "[0 /XYZ null null 0]", "[0 /FitB]", file, file, value, tail)));
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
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
    [InlineData("11 0 R")]
    [InlineData("12 0 R")]
    public async Task IndirectFilespecTypeRejectsWrongTypesNamesAndChains(string value)
    {
        var result = await Run(await Fixture(Build("dictionary", followingFile: "<< /Type 11 0 R /F (target.pdf) >>",
            referencedFileObject: value, referencedFileTail: "/Filespec")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Empty(facts.MultipleBookmarkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("<< /Type 99 0 R /F (target.pdf) >>")]
    [InlineData("<< /Type 11 1 R /F (target.pdf) >>")]
    [InlineData("<< /Type 11 0 R /F (target.pdf) /UF (other.pdf) >>")]
    [InlineData("<< /Type 11 0 R /F (target.pdf) /V 12 0 R >>")]
    [InlineData("<< /Type 11 0 R /F (target.pdf) /V true >>")]
    [InlineData("<< /Type 11 0 R /F (target.pdf) /FS /URL >>")]
    [InlineData("<< /Type 11 0 R /F (target.pdf) /EF << >> >>")]
    [InlineData("<< /Type 11 0 R /F (target.pdf) /Unknown true >>")]
    public async Task IndirectFilespecTypeKeepsOtherFieldsAndUnresolvedReferencesUnknown(string file)
    {
        var result = await Run(await Fixture(Build("dictionary", followingFile: file, referencedFileObject: "/Filespec", referencedFileTail: "false")));
        Assert.Empty(Assert.Single(result.Documents).Facts!.MultipleBookmarkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("page-link")]
    [InlineData("open-action")]
    [InlineData("bad-parent")]
    [InlineData("no-title")]
    [InlineData("conflict")]
    [InlineData("single")]
    [InlineData("siblings")]
    [InlineData("cycle")]
    public async Task IndirectFilespecTypeKeepsIndependentCallerAndOutlineIdentity(string scenario)
    {
        const string file = "<< /Type 11 0 R /F (target.pdf) >>";
        var result = await Run(await Fixture(Build(scenario, firstFile: file, followingFile: file, referencedFileObject: "/Filespec")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Empty(facts.MultipleBookmarkActions);
        if (scenario == "page-link") Assert.Equal(2, Assert.Single(facts.MultipleHyperlinkActions).Count);
        else Assert.Empty(facts.MultipleHyperlinkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        Assert.Equal(scenario == "page-link" ? CheckStatus.Fail : CheckStatus.NotEvaluated,
            Assert.Single(result.Checks, item => item.RuleId == "FDA47-5203").Status);
    }

    [Theory]
    [InlineData(false, true, true, 300, 64, 100, null)]
    [InlineData(true, false, true, 300, 64, 100, 3)]
    [InlineData(true, true, false, 300, 64, 100, null)]
    [InlineData(true, true, true, 300, 64, 100, 3)]
    [InlineData(true, true, true, 1, 64, 100, null)]
    [InlineData(true, true, true, 300, 0, 100, null)]
    [InlineData(true, true, true, 300, 64, 2, null)]
    public void IndirectFilespecTypeRequiresOwnCallbackAndBudgets(bool enabled, bool fileCallback, bool filespec, int work, int depth, int links, int? expected)
    {
        const string file = "<< /Type 11 0 R /F (target.pdf) >>";
        using var stream = new MemoryStream(Build("three", firstFile: file, followingFile: file, referencedFileObject: "/Filespec"));
        using var document = PdfDocument.Open(stream);
        IToken? Resolve(IToken? value) => value is IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data)?.Data : value;
        var calls = 0;
        IToken? Once(IndirectReferenceToken reference) { calls++; return document.Structure.GetObject(reference.Data)?.Data; }
        var fileCalls = 0;
        IToken? WrongCallback(IndirectReferenceToken reference) { fileCalls++; return document.Structure.GetObject(reference.Data)?.Data; }
        var item = Assert.IsType<DictionaryToken>(document.Structure.GetObject(new(8, 0))!.Data);
        var limits = new PackageReadLimits { MaxPdfObjects = work, MaxPdfDepth = depth, MaxPdfLinks = links };
        Assert.Equal(expected, new PdfPigPackageBookmarkActionReader(Resolve, limits, CancellationToken.None,
            allowFileSpecification: filespec, resolveFileString: fileCallback ? WrongCallback : null, resolveFileType: enabled ? Once : null).Read(item));
        if (expected == 3) Assert.Equal(3, calls);
        if (!enabled || !filespec) Assert.Equal(0, calls);
        Assert.Equal(0, fileCalls);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("null")]
    [InlineData("wrong")]
    [InlineData("io")]
    public void IndirectFilespecTypeCancellationCannotBecomeCountOrUnknown(string result)
    {
        using var stream = new MemoryStream(Build("dictionary", followingFile: "<< /Type 11 0 R /F (target.pdf) >>", referencedFileObject: "/Filespec"));
        using var document = PdfDocument.Open(stream); using var cancellation = new CancellationTokenSource();
        IToken? Resolve(IToken? value) => value is IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data)?.Data : value;
        var item = Assert.IsType<DictionaryToken>(document.Structure.GetObject(new(8, 0))!.Data); var calls = 0;
        IToken? Once(IndirectReferenceToken reference)
        {
            calls++; cancellation.Cancel();
            return result switch { "null" => null, "wrong" => new StringToken("Filespec"), "io" => throw new IOException("Synthetic read failure"), _ => document.Structure.GetObject(reference.Data)?.Data };
        }
        Assert.ThrowsAny<OperationCanceledException>(() => new PdfPigPackageBookmarkActionReader(Resolve, new(), cancellation.Token,
            allowFileSpecification: true, resolveFileType: Once).Read(item));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IndirectFilespecTypeKeepsIoSeparateFromInputChange(bool inputChanged)
    {
        using var stream = new MemoryStream(Build("dictionary", followingFile: "<< /Type 11 0 R /F (target.pdf) >>", referencedFileObject: "/Filespec"));
        using var document = PdfDocument.Open(stream);
        IToken? Resolve(IToken? value) => value is IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data)?.Data : value;
        var item = Assert.IsType<DictionaryToken>(document.Structure.GetObject(new(8, 0))!.Data);
        IToken? Once(IndirectReferenceToken _) => inputChanged ? throw new PackageInputChangedException("Synthetic input change") : throw new IOException("Synthetic read failure");
        var reader = new PdfPigPackageBookmarkActionReader(Resolve, new(), CancellationToken.None, allowFileSpecification: true, resolveFileType: Once);
        if (inputChanged) Assert.Throws<PackageInputChangedException>(() => reader.Read(item));
        else Assert.Null(reader.Read(item));
    }

    [Theory]
    [InlineData("2013-04-29", false, CheckStatus.NotApplicable)]
    [InlineData("2013-04-30", false, CheckStatus.Fail)]
    [InlineData(null, false, CheckStatus.NotEvaluated)]
    [InlineData("2026-11-29", true, CheckStatus.NotEvaluated)]
    public async Task IndirectFilespecTypeKeepsSourceDateAndPartialReport(string? date, bool missingSource, CheckStatus expected)
    {
        const string file = "<< /Type 11 0 R /F (target.pdf) >>";
        var fixture = await Fixture(Build("dictionary", firstFile: file, followingFile: file, referencedFileObject: "/Filespec"), date, missingSource: missingSource);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(expected, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task IndirectFilespecTypeKeepsCaptureAllowanceAndCancelledProgress(int remaining)
    {
        const string file = "<< /Type 11 0 R /F (target.pdf) >>";
        var fixture = await Fixture(Build("dictionary", firstFile: file, followingFile: file, referencedFileObject: "/Filespec"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status); Assert.Equal(remaining, run.FindingCount);
        var unbound = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        unbound.Observe(document with { CapturedSha256 = new string('0', 64) }, 1); Assert.Equal(CheckStatus.NotEvaluated, unbound.Finish(false)!.Status);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1)); Assert.Equal(CheckStatus.Fail, retained!.Status);
    }

    [Theory]
    [InlineData("dictionary", true, false)]
    [InlineData("dictionary", false, true)]
    [InlineData("array", true, true)]
    [InlineData("indirect", true, true)]
    public async Task IndirectFileFieldRetainsEveryBookmarkAction(string scenario, bool firstIndirect, bool nextIndirect)
    {
        const string file = "<< /Type /Filespec /F 11 0 R >>";
        var result = await Run(await Fixture(Build(scenario, firstFile: firstIndirect ? file : null,
            followingFile: nextIndirect ? file : null, referencedFileObject: "(target.pdf)")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.True(facts.Basics.HasBookmarks);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal("2", Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData("<< /F 11 0 R >>", "(target.pdf)")]
    [InlineData("<< /Type /Filespec /F 11 0 R /UF (target.pdf) >>", "(target.pdf)")]
    [InlineData("<< /F 11 0 R /V false >>", "(target.pdf)")]
    [InlineData("<< /F 11 0 R /UF (target.pdf) >>", "<7461726765742e706466>")]
    public async Task IndirectFileFieldRetainsEquivalentStrings(string file, string value)
    {
        var result = await Run(await Fixture(Build("three", "[0 /XYZ null null 0]", "[0 /FitB]", file, file, value)));
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
        Assert.Equal("3", Assert.Single(Assert.Single(result.Checks, item => item.RuleId == RuleId).Findings).Actual);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("false")]
    [InlineData("42")]
    [InlineData("/target")]
    [InlineData("()")]
    [InlineData("( )")]
    [InlineData("[]")]
    [InlineData("<< /F (target.pdf) >>")]
    [InlineData("12 0 R")]
    [InlineData("11 0 R")]
    public async Task IndirectFileFieldRejectsNonstringsAndReferenceChains(string value)
    {
        var result = await Run(await Fixture(Build("dictionary", followingFile: "<< /F 11 0 R >>",
            referencedFileObject: value, referencedFileTail: "(target.pdf)")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Empty(facts.MultipleBookmarkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("<< /F 11 0 R /UF (other.pdf) >>")]
    [InlineData("<< /F 11 0 R /UF 11 0 R >>")]
    [InlineData("<< /F 11 0 R /UF null >>")]
    [InlineData("<< /F 11 0 R /Type 12 0 R >>")]
    [InlineData("<< /F 11 0 R /V 12 0 R >>")]
    [InlineData("<< /F 11 0 R /V true >>")]
    [InlineData("<< /F 11 0 R /FS /URL >>")]
    [InlineData("<< /F 11 0 R /EF << >> >>")]
    [InlineData("<< /F 11 0 R /DOS (target.pdf) >>")]
    [InlineData("<< /F 11 0 R /Unknown true >>")]
    public async Task IndirectFileFieldRetainsOtherFieldGates(string file)
    {
        var result = await Run(await Fixture(Build("dictionary", followingFile: file,
            referencedFileObject: "(target.pdf)", referencedFileTail: file.Contains("/Type", StringComparison.Ordinal) ? "/Filespec" : "false")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        var qualifiedType = file.Contains("/Type", StringComparison.Ordinal);
        if (qualifiedType) Assert.Equal(2, Assert.Single(facts.MultipleBookmarkActions).Count);
        else Assert.Empty(facts.MultipleBookmarkActions);
        Assert.Equal(qualifiedType ? CheckStatus.Fail : CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("page-link")]
    [InlineData("open-action")]
    [InlineData("bad-parent")]
    [InlineData("no-title")]
    [InlineData("conflict")]
    [InlineData("single")]
    [InlineData("siblings")]
    [InlineData("cycle")]
    public async Task IndirectFileFieldKeepsIndependentCallerAndOutlineScope(string scenario)
    {
        const string file = "<< /F 11 0 R >>";
        var bytes = Build(scenario, firstFile: file, followingFile: file, referencedFileObject: "(target.pdf)");
        if (scenario is "page-link" or "open-action")
        {
            using var stream = new MemoryStream(bytes); using var parsed = PdfDocument.Open(stream);
            Assert.Equal("target.pdf", Assert.IsType<StringToken>(parsed.Structure.GetObject(new(11, 0))!.Data).Data);
        }
        var result = await Run(await Fixture(bytes));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Empty(facts.MultipleBookmarkActions);
        if (scenario == "page-link") Assert.Equal(2, Assert.Single(facts.MultipleHyperlinkActions).Count);
        else Assert.Empty(facts.MultipleHyperlinkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        Assert.Equal(scenario == "page-link" ? CheckStatus.Fail : CheckStatus.NotEvaluated,
            Assert.Single(result.Checks, item => item.RuleId == "FDA47-5203").Status);
    }

    [Theory]
    [InlineData(false, true, 300, 64, 100, null)]
    [InlineData(true, false, 300, 64, 100, null)]
    [InlineData(true, true, 300, 64, 100, 3)]
    [InlineData(true, true, 1, 64, 100, null)]
    [InlineData(true, true, 300, 0, 100, null)]
    [InlineData(true, true, 300, 64, 2, null)]
    public void IndirectFileFieldRequiresIndependentCallbackAndBudgets(bool enabled, bool filespec, int work, int depth, int links, int? expected)
    {
        const string file = "<< /F 11 0 R >>";
        using var stream = new MemoryStream(Build("three", firstFile: file, followingFile: file, referencedFileObject: "(target.pdf)"));
        using var document = PdfDocument.Open(stream);
        IToken? Resolve(IToken? value) => value is IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data)?.Data : value;
        IToken? Once(IndirectReferenceToken reference) => document.Structure.GetObject(reference.Data)?.Data;
        var item = Assert.IsType<DictionaryToken>(document.Structure.GetObject(new(8, 0))!.Data);
        var limits = new PackageReadLimits { MaxPdfObjects = work, MaxPdfDepth = depth, MaxPdfLinks = links };
        Assert.Equal(expected, new PdfPigPackageBookmarkActionReader(Resolve, limits, CancellationToken.None,
            allowFileSpecification: filespec, resolveFileString: enabled ? Once : null).Read(item));
    }

    [Theory]
    [InlineData("string")]
    [InlineData("null")]
    [InlineData("wrong")]
    [InlineData("io")]
    public void IndirectFileFieldCallbackCancellationCannotBecomeCountOrUnknown(string result)
    {
        using var stream = new MemoryStream(Build("dictionary", followingFile: "<< /F 11 0 R >>", referencedFileObject: "(target.pdf)"));
        using var document = PdfDocument.Open(stream); using var cancellation = new CancellationTokenSource();
        IToken? Resolve(IToken? value) => value is IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data)?.Data : value;
        var item = Assert.IsType<DictionaryToken>(document.Structure.GetObject(new(8, 0))!.Data);
        var calls = 0;
        IToken? Once(IndirectReferenceToken reference)
        {
            calls++; cancellation.Cancel();
            return result switch { "null" => null, "wrong" => NameToken.Create("wrong"), "io" => throw new IOException("Synthetic read failure"), _ => document.Structure.GetObject(reference.Data)?.Data };
        }
        Assert.ThrowsAny<OperationCanceledException>(() => new PdfPigPackageBookmarkActionReader(Resolve, new(), cancellation.Token,
            allowFileSpecification: true, resolveFileString: Once).Read(item));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IndirectFileFieldKeepsOrdinaryFailureSeparateFromInputChange(bool inputChanged)
    {
        using var stream = new MemoryStream(Build("dictionary", followingFile: "<< /F 11 0 R >>", referencedFileObject: "(target.pdf)"));
        using var document = PdfDocument.Open(stream);
        IToken? Resolve(IToken? value) => value is IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data)?.Data : value;
        var item = Assert.IsType<DictionaryToken>(document.Structure.GetObject(new(8, 0))!.Data);
        IToken? Once(IndirectReferenceToken _) => inputChanged ? throw new PackageInputChangedException("Synthetic input change") : throw new IOException("Synthetic read failure");
        var reader = new PdfPigPackageBookmarkActionReader(Resolve, new(), CancellationToken.None,
            allowFileSpecification: true, resolveFileString: Once);
        if (inputChanged) Assert.Throws<PackageInputChangedException>(() => reader.Read(item));
        else Assert.Null(reader.Read(item));
    }

    [Theory]
    [InlineData("2013-04-29", false, CheckStatus.NotApplicable)]
    [InlineData("2013-04-30", false, CheckStatus.Fail)]
    [InlineData(null, false, CheckStatus.NotEvaluated)]
    [InlineData("2026-12-01", true, CheckStatus.NotEvaluated)]
    public async Task IndirectFileFieldKeepsSourceDateAndPartialReport(string? date, bool missingSource, CheckStatus expected)
    {
        var fixture = await Fixture(Build("dictionary", firstFile: "<< /F 11 0 R >>", referencedFileObject: "(target.pdf)"), date, missingSource: missingSource);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(expected, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task IndirectFileFieldKeepsCaptureAllowanceAndCancelledProgress(int remaining)
    {
        var fixture = await Fixture(Build("dictionary", firstFile: "<< /F 11 0 R >>", referencedFileObject: "(target.pdf)"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status);
        Assert.Equal(remaining, run.FindingCount);
        var unbound = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        unbound.Observe(document with { CapturedSha256 = new string('0', 64) }, 1);
        Assert.Equal(CheckStatus.NotEvaluated, unbound.Finish(false)!.Status);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status);
    }

    [Theory]
    [InlineData("dictionary", true, false)]
    [InlineData("dictionary", false, true)]
    [InlineData("array", true, true)]
    [InlineData("indirect", true, true)]
    public async Task SimpleFilespecDictionaryChainsRetainEveryAction(string scenario, bool firstDictionary, bool nextDictionary)
    {
        const string specification = "<< /Type /Filespec /F (target.pdf) >>";
        var result = await Run(await Fixture(Build(scenario, firstFile: firstDictionary ? specification : null,
            followingFile: nextDictionary ? specification : null)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.True(facts.Basics.HasBookmarks);
        Assert.Equal(PdfContentProcessingStatus.Processed, facts.ContentProcessing);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal("2", Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData("<< /F (target.pdf) >>")]
    [InlineData("<< /Type /Filespec /F (target.pdf) /UF (target.pdf) >>")]
    [InlineData("<< /F (target.pdf) /V false >>")]
    [InlineData("<< /F <7461726765742e706466> /UF (target.pdf) >>")]
    public async Task FilespecChainsKeepSimpleEquivalentForms(string file)
    {
        var result = await Run(await Fixture(Build("three", "[0 /XYZ null null 0]", "[0 /FitB]", file, file)));
        Assert.Null(Assert.Single(result.Documents).Facts!.Basics.ParseError);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status); Assert.Equal("3", Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData("nested", "<< /F (target.pdf) >>", 3)]
    [InlineData("three", "10 0 R", 3)]
    [InlineData("indirect", "10 0 R", 2)]
    public async Task FilespecChainsRetainNestedAndIndirectDictionaryIdentity(string scenario, string file, int expected)
    {
        var result = await Run(await Fixture(Build(scenario, firstFile: file, followingFile: file)));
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
    [InlineData("<< /F (target.pdf) /V 9 0 R >>")]
    [InlineData("<< /F 9 0 R >>")]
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
    public async Task FilespecUnknownTailCannotPublishPartialActionCount(string file)
    {
        var result = await Run(await Fixture(Build("dictionary", firstFile: "<< /F (target.pdf) >>", followingFile: file)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Empty(facts.MultipleBookmarkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("page-link")]
    [InlineData("open-action")]
    [InlineData("bad-parent")]
    [InlineData("no-title")]
    [InlineData("conflict")]
    [InlineData("single")]
    [InlineData("siblings")]
    [InlineData("cycle")]
    [InlineData("null")]
    [InlineData("invalid")]
    [InlineData("unknown-action")]
    public async Task FilespecChainsKeepCallerAndCompleteOutlineScope(string scenario)
    {
        const string file = "<< /F (target.pdf) >>";
        var result = await Run(await Fixture(Build(scenario, firstFile: file, followingFile: file)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Empty(facts.MultipleBookmarkActions);
        if (scenario == "page-link") Assert.Equal(2, Assert.Single(facts.MultipleHyperlinkActions).Count);
        else Assert.Empty(facts.MultipleHyperlinkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        Assert.Equal(scenario == "page-link" ? CheckStatus.Fail : CheckStatus.NotEvaluated,
            Assert.Single(result.Checks, item => item.RuleId == "FDA47-5203").Status);
    }

    [Theory]
    [InlineData(false, 300, 64, 100, null)]
    [InlineData(true, 300, 64, 100, 3)]
    [InlineData(true, 1, 64, 100, null)]
    [InlineData(true, 300, 0, 100, null)]
    [InlineData(true, 300, 64, 2, null)]
    public void FilespecNeedsIndependentEnablementAndFullBudgets(bool enabled, int work, int depth, int links, int? expected)
    {
        const string file = "<< /Type /Filespec /F (target.pdf) /UF (target.pdf) /V false >>";
        using var stream = new MemoryStream(Build("three", firstFile: file, followingFile: file));
        using var document = PdfDocument.Open(stream, new ParsingOptions { UseLenientParsing = false });
        IToken? Resolve(IToken? value) => value is IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data)?.Data : value;
        var item = Assert.IsType<DictionaryToken>(document.Structure.GetObject(new(8, 0))!.Data);
        var limits = new PackageReadLimits { MaxPdfObjects = work, MaxPdfDepth = depth, MaxPdfLinks = links };
        Assert.Equal(expected, new PdfPigPackageBookmarkActionReader(Resolve, limits, CancellationToken.None,
            allowFileSpecification: enabled).Read(item));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => new PdfPigPackageBookmarkActionReader(Resolve, limits, cancellation.Token,
            allowFileSpecification: enabled).Read(item));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task FilespecChainsKeepCaptureAllowanceAndCancelledProgress(int remaining)
    {
        var fixture = await Fixture(Build("dictionary", firstFile: "<< /F (target.pdf) >>"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status);
        var unbound = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        unbound.Observe(document with { CapturedSha256 = new string('0', 64) }, 1);
        Assert.Equal(CheckStatus.NotEvaluated, unbound.Finish(false)!.Status);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status);
    }

    [Theory]
    [InlineData("2013-04-29", false, CheckStatus.NotApplicable)]
    [InlineData("2013-04-30", false, CheckStatus.Fail)]
    [InlineData(null, false, CheckStatus.NotEvaluated)]
    [InlineData("2026-12-01", true, CheckStatus.NotEvaluated)]
    public async Task FilespecChainsKeepSourceDateAndPartialReport(string? date, bool missingSource, CheckStatus expected)
    {
        var fixture = await Fixture(Build("dictionary", firstFile: "<< /F (target.pdf) >>"), date, missingSource: missingSource);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(expected, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("dictionary", "[0 /FitR 0 0 100 100]", "[0 /Fit]", 2)]
    [InlineData("array", "[0 /Fit]", "[0 /FitB]", 2)]
    [InlineData("three", "[0 /FitBH null]", "[1 /FitBV 0]", 3)]
    [InlineData("indirect", "[0 /FitBV null]", "[0 /FitR -10 -20 100 200]", 2)]
    [InlineData("nested", "[0 /FitB]", "[0 /FitBH 100]", 3)]
    public async Task CompleteBoxFitChainsRetainEveryBookmarkAction(string scenario, string first, string following, int count)
    {
        var result = await Run(await Fixture(Build(scenario, first, following)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.True(facts.Basics.HasBookmarks);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal(count.ToString(CultureInfo.InvariantCulture), Assert.Single(check.Findings).Actual);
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
    public async Task InvalidBoxFitTailCannotPublishPartialCount(string following)
    {
        var result = await Run(await Fixture(Build("dictionary", "[0 /FitB]", following)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Empty(facts.MultipleBookmarkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("single")]
    [InlineData("siblings")]
    [InlineData("empty-array")]
    [InlineData("null")]
    [InlineData("invalid")]
    [InlineData("unknown-action")]
    [InlineData("wrong-type")]
    [InlineData("bad-file")]
    [InlineData("cycle")]
    [InlineData("conflict")]
    [InlineData("bad-parent")]
    [InlineData("no-title")]
    [InlineData("page-link")]
    [InlineData("open-action")]
    public async Task BoxFitChainsKeepCompleteOutlineAndCallerScope(string scenario)
    {
        var result = await Run(await Fixture(Build(scenario, "[0 /FitB]", "[0 /FitR 0 0 100 100]")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Empty(facts.MultipleBookmarkActions);
        if (scenario == "page-link") Assert.Equal(2, Assert.Single(facts.MultipleHyperlinkActions).Count);
        else Assert.Empty(facts.MultipleHyperlinkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        Assert.Equal(scenario == "page-link" ? CheckStatus.Fail : CheckStatus.NotEvaluated,
            Assert.Single(result.Checks, item => item.RuleId == "FDA47-5203").Status);
    }

    [Theory]
    [InlineData(false, 200, 64, 100, null)]
    [InlineData(true, 200, 64, 100, 3)]
    [InlineData(true, 1, 64, 100, null)]
    [InlineData(true, 200, 0, 100, null)]
    [InlineData(true, 200, 64, 2, null)]
    public void BoxFitNeedsItsOwnEnablementAndCompleteBudgets(bool enabled, int work, int depth, int links, int? expected)
    {
        using var stream = new MemoryStream(Build("three", "[0 /FitB]", "[0 /FitR 0 0 100 100]"));
        using var document = PdfDocument.Open(stream, new ParsingOptions { UseLenientParsing = false });
        IToken? Resolve(IToken? value) => value is IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data)?.Data : value;
        var item = Assert.IsType<DictionaryToken>(document.Structure.GetObject(new(8, 0))!.Data);
        var limits = new PackageReadLimits { MaxPdfObjects = work, MaxPdfDepth = depth, MaxPdfLinks = links };
        Assert.Equal(expected, new PdfPigPackageBookmarkActionReader(Resolve, limits, CancellationToken.None,
            allowXyz: true, allowAxisFit: true, allowBoxFit: enabled).Read(item));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => new PdfPigPackageBookmarkActionReader(Resolve, limits, cancellation.Token,
            allowBoxFit: enabled).Read(item));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task BoxFitChainRetainsAllowanceAndCancelledFailure(int remaining)
    {
        var fixture = await Fixture(Build("dictionary", "[0 /FitBH null]", "[0 /FitBV 0]"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status);
        Assert.Equal(remaining, run.FindingCount);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            result => { retained = result; if (result.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status); Assert.Single(retained.Findings);
    }

    [Fact]
    public async Task BoxFitActionChainRemainsPartialInReport()
    {
        var fixture = await Fixture(Build("dictionary", "[0 /FitB]", "[0 /FitR 0 0 100 100]"));
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("dictionary", "[0 /FitH null]", "[0 /Fit]", 2)]
    [InlineData("dictionary", "[0 /Fit]", "[0 /FitV 0]", 2)]
    [InlineData("three", "[0 /FitH 100]", "[1 /FitV null]", 3)]
    [InlineData("indirect", "[0 /FitV null]", "[0 /FitH -10]", 2)]
    public async Task CompleteAxisFitChainsRetainEveryBookmarkAction(string scenario, string first, string following, int count)
    {
        var result = await Run(await Fixture(Build(scenario, first, following)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.True(facts.Basics.HasBookmarks);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal(count.ToString(CultureInfo.InvariantCulture), Assert.Single(check.Findings).Actual);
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
    public async Task InvalidAxisFitTailCannotPublishPartialCount(string following)
    {
        var result = await Run(await Fixture(Build("dictionary", "[0 /FitH null]", following)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Empty(facts.MultipleBookmarkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("single")]
    [InlineData("siblings")]
    [InlineData("empty-array")]
    [InlineData("null")]
    [InlineData("invalid")]
    [InlineData("unknown-action")]
    [InlineData("cycle")]
    [InlineData("conflict")]
    [InlineData("bad-parent")]
    [InlineData("no-title")]
    [InlineData("page-link")]
    [InlineData("open-action")]
    public async Task AxisFitChainsKeepOutlineAndHyperlinkScopeSeparate(string scenario)
    {
        var result = await Run(await Fixture(Build(scenario, "[0 /FitH null]", "[0 /FitV 0]")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError);
        Assert.Empty(facts.MultipleBookmarkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        if (scenario == "page-link") Assert.Equal(2, Assert.Single(facts.MultipleHyperlinkActions).Count);
        else Assert.Empty(facts.MultipleHyperlinkActions);
        Assert.Equal(scenario == "page-link" ? CheckStatus.Fail : CheckStatus.NotEvaluated,
            Assert.Single(result.Checks, item => item.RuleId == "FDA47-5203").Status);
    }

    [Theory]
    [InlineData(false, 200, 64, 100, null)]
    [InlineData(true, 200, 64, 100, 3)]
    [InlineData(true, 1, 64, 100, null)]
    [InlineData(true, 200, 0, 100, null)]
    [InlineData(true, 200, 64, 2, null)]
    public void AxisFitNeedsIndependentEnablementAndCompleteBudget(bool enabled, int work, int depth, int links, int? expected)
    {
        using var stream = new MemoryStream(Build("three", "[0 /FitH null]", "[0 /FitV 0]"));
        using var document = PdfDocument.Open(stream, new ParsingOptions { UseLenientParsing = false });
        IToken? Resolve(IToken? value) => value is IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data)?.Data : value;
        var item = Assert.IsType<DictionaryToken>(document.Structure.GetObject(new(8, 0))!.Data);
        var reader = new PdfPigPackageBookmarkActionReader(Resolve, new() { MaxPdfObjects = work, MaxPdfDepth = depth, MaxPdfLinks = links },
            CancellationToken.None, allowAxisFit: enabled);
        Assert.Equal(expected, reader.Read(item));
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task AxisFitChainRetainsAllowanceAndCancelledFailure(int remaining, CheckStatus expected)
    {
        var fixture = await Fixture(Build("dictionary", "[0 /FitH null]", "[0 /FitV 0]"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining);
        Assert.Equal(expected, run.Finish(true)!.Status); Assert.Equal(remaining, run.FindingCount);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            result => { retained = result; if (result.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status); Assert.Single(retained.Findings);
    }

    [Fact]
    public async Task AxisFitActionChainRemainsPartialInReport()
    {
        var fixture = await Fixture(Build("dictionary", "[0 /FitH null]", "[0 /FitV 0]"));
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("dictionary", "[0 /XYZ null null null]", "[0 /Fit]", 2)]
    [InlineData("dictionary", "[0 /Fit]", "[0 /XYZ null null 0]", 2)]
    [InlineData("three", "[0 /XYZ null null 1]", "[1 /XYZ 0 100 1.25]", 3)]
    [InlineData("indirect", "[0 /XYZ null null null]", "[0 /XYZ null null null]", 2)]
    public async Task CompleteXyzChainsRetainAllBookmarkActionExecutions(string scenario, string first, string following, int count)
    {
        var result = await Run(await Fixture(Build(scenario, first, following)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.True(facts.Basics.HasBookmarks);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal(count.ToString(CultureInfo.InvariantCulture), Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData("[0 /XYZ null null -1]")]
    [InlineData("[0 /XYZ null null (1)]")]
    [InlineData("[0 /XYZ false null 1]")]
    [InlineData("[0 /XYZ null null]")]
    [InlineData("[0 /XYZ null null 1 0]")]
    [InlineData("[-1 /XYZ null null null]")]
    [InlineData("[0.5 /XYZ null null null]")]
    [InlineData("[3 0 R /XYZ null null null]")]
    public async Task InvalidXyzTailDoesNotPublishPartialActionCount(string following)
    {
        var result = await Run(await Fixture(Build("dictionary", "[0 /XYZ null null null]", following)));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Empty(facts.MultipleBookmarkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("single")]
    [InlineData("siblings")]
    [InlineData("empty-array")]
    [InlineData("null")]
    [InlineData("invalid")]
    [InlineData("unknown-action")]
    [InlineData("cycle")]
    [InlineData("conflict")]
    [InlineData("bad-parent")]
    [InlineData("no-title")]
    [InlineData("page-link")]
    [InlineData("open-action")]
    public async Task XyzChainKeepsBookmarkIdentityAndCompleteTailRequirements(string scenario)
    {
        var result = await Run(await Fixture(Build(scenario, "[0 /XYZ null null null]", "[0 /XYZ null null null]")));
        var facts = Assert.Single(result.Documents).Facts!;
        Assert.Null(facts.Basics.ParseError); Assert.Empty(facts.MultipleBookmarkActions);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        if (scenario == "page-link")
        {
            Assert.Equal(2, Assert.Single(facts.MultipleHyperlinkActions).Count);
            Assert.Equal(CheckStatus.Fail, Assert.Single(result.Checks, item => item.RuleId == "FDA47-5203").Status);
        }
    }

    [Theory]
    [InlineData(false, 200, 64, 100, null)]
    [InlineData(true, 200, 64, 100, 3)]
    [InlineData(true, 1, 64, 100, null)]
    [InlineData(true, 200, 0, 100, null)]
    [InlineData(true, 200, 64, 2, null)]
    public void XyzActionReaderRequiresExplicitEnablementAndFullBudget(bool enabled, int work, int depth, int links, int? expected)
    {
        using var stream = new MemoryStream(Build("three", "[0 /XYZ null null null]", "[0 /XYZ null null null]"));
        using var document = PdfDocument.Open(stream, new ParsingOptions { UseLenientParsing = false });
        IToken? Resolve(IToken? value) => value is IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data)?.Data : value;
        var item = Assert.IsType<DictionaryToken>(document.Structure.GetObject(new(8, 0))!.Data);
        var reader = new PdfPigPackageBookmarkActionReader(Resolve, new() { MaxPdfObjects = work, MaxPdfDepth = depth, MaxPdfLinks = links }, CancellationToken.None, enabled);
        Assert.Equal(expected, reader.Read(item));
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task XyzActionChainHonorsFindingAllowanceAndCancellation(int remaining, CheckStatus expected)
    {
        var fixture = await Fixture(Build("dictionary", "[0 /XYZ null null null]", "[0 /XYZ null null null]"));
        var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining); Assert.Equal(expected, run.Finish(true)!.Status);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            result => { retained = result; if (result.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(document, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status); Assert.Single(retained.Findings);
    }

    [Fact]
    public async Task XyzActionChainReportRemainsPartial()
    {
        var fixture = await Fixture(Build("dictionary", "[0 /XYZ null null null]", "[0 /XYZ null null null]"));
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("dictionary", CheckStatus.Fail)]
    [InlineData("array", CheckStatus.Fail)]
    [InlineData("three", CheckStatus.Fail)]
    [InlineData("indirect", CheckStatus.Fail)]
    [InlineData("single", CheckStatus.NotEvaluated)]
    [InlineData("empty-array", CheckStatus.NotEvaluated)]
    [InlineData("null", CheckStatus.NotEvaluated)]
    [InlineData("invalid", CheckStatus.NotEvaluated)]
    [InlineData("unknown-action", CheckStatus.NotEvaluated)]
    [InlineData("wrong-type", CheckStatus.NotEvaluated)]
    [InlineData("bad-file", CheckStatus.NotEvaluated)]
    [InlineData("cycle", CheckStatus.NotEvaluated)]
    [InlineData("conflict", CheckStatus.NotEvaluated)]
    [InlineData("bad-parent", CheckStatus.NotEvaluated)]
    [InlineData("no-title", CheckStatus.NotEvaluated)]
    [InlineData("siblings", CheckStatus.NotEvaluated)]
    [InlineData("page-link", CheckStatus.NotEvaluated)]
    [InlineData("open-action", CheckStatus.NotEvaluated)]
    public async Task MultipleActionsRequireQualifiedBookmarkAndActionChain(string scenario, CheckStatus expected)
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
            Assert.Equal(scenario == "three" ? "3" : "2", finding.Actual);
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
    [InlineData("dictionary", 200, 64, 2)]
    [InlineData("three", 200, 64, 3)]
    [InlineData("cycle", 200, 64, null)]
    [InlineData("three", 1, 64, null)]
    [InlineData("nested", 200, 1, null)]
    [InlineData("nested", 200, 2, 3)]
    public void ActionReaderRequiresCompleteBoundedChain(string scenario, int budget, int depth, int? expected)
    {
        using var stream = new MemoryStream(Build(scenario));
        using var document = PdfDocument.Open(stream, new ParsingOptions { UseLenientParsing = false });
        IToken? Resolve(IToken? value) => value is IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data)?.Data : value;
        var item = Assert.IsType<DictionaryToken>(document.Structure.GetObject(new(8, 0))!.Data);
        var reader = new PdfPigPackageBookmarkActionReader(Resolve, new() { MaxPdfObjects = budget, MaxPdfDepth = depth }, CancellationToken.None);
        Assert.Equal(expected, reader.Read(item));
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("legacy")]
    [InlineData("no-bookmarks")]
    [InlineData("parse")]
    [InlineData("encrypted")]
    [InlineData("no-pages")]
    [InlineData("single-count")]
    [InlineData("excess-count")]
    [InlineData("label-only")]
    public async Task LegacyOrContradictoryFactsCannotProveMultipleActions(string scenario)
    {
        var fixture = await Fixture(Build("dictionary"));
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.pdf");
        var basics = new PdfInspectionResult("1.4", scenario == "encrypted", false, true, true, [], scenario != "no-bookmarks", [],
            PageCount: scenario == "no-pages" ? null : 1, ParseError: scenario == "parse" ? "opaque" : null);
        var facts = new PackagePdfFacts(basics, [new("outline[1]/A/Next", null, new(FileSpecification: "target.pdf"))], [], false, false,
            contentProcessing: scenario == "legacy" ? PdfContentProcessingStatus.Unknown : PdfContentProcessingStatus.Processed,
            multipleBookmarkActions: scenario == "label-only" ? [] : [new("outline[1]/A", scenario == "single-count" ? 1 : scenario == "excess-count" ? int.MaxValue : 2)]);
        var run = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(file.LogicalPath, facts, scenario == "hash" ? new string('0', 64) : file.Sha256), 10);
        Assert.Equal(CheckStatus.NotEvaluated, run.Finish(false)!.Status); Assert.Equal(0, run.FindingCount);
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task FindingBudgetAndRepeatedObservationAreBounded(int remaining, CheckStatus expected)
    {
        var fixture = await Fixture(Build("dictionary")); var document = Assert.Single((await Run(fixture)).Documents);
        var run = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(document, remaining); run.Observe(document, 10);
        Assert.Equal(expected, run.Finish(true)!.Status); Assert.Equal(remaining, run.FindingCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationRetainsInitialUnknownOrKnownFailure(bool afterFailure)
    {
        var fixture = await Fixture(Build("dictionary")); var document = Assert.Single((await Run(fixture)).Documents);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            var run = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
                result => { retained = result; if (!afterFailure || result.Status == CheckStatus.Fail) cancellation.Cancel(); });
            run.Observe(document, 10);
        });
        Assert.Equal(afterFailure ? CheckStatus.Fail : CheckStatus.NotEvaluated, retained!.Status);
    }

    [Theory]
    [InlineData(4, CheckStatus.NotEvaluated)]
    [InlineData(5, CheckStatus.Fail)]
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

    [Fact]
    public async Task PartialCoverageRetainsLocatedFailure()
    {
        var fixture = await Fixture(Build("dictionary"));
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
    public async Task ConflictingActionCountsCannotAuthorizeMultipleActions(bool multipleFirst, bool independent)
    {
        var fixture = await Fixture(Build("dictionary"));
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.pdf");
        var multiple = new PdfBookmarkActionCount("outline[1]/A", 2);
        var single = multiple with { Count = 1 };
        var actions = multipleFirst ? new List<PdfBookmarkActionCount> { multiple, single } : [single, multiple];
        if (independent) actions.Add(new("outline[2]/A", 3));
        var basics = new PdfInspectionResult("1.4", false, false, true, true, [], true, [], PageCount: 1);
        var facts = new PackagePdfFacts(basics, [], [], true, true, contentProcessing: PdfContentProcessingStatus.Processed,
            multipleBookmarkActions: actions);
        var run = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(file.LogicalPath, facts, file.Sha256), 10);
        var check = run.Finish(false)!;
        Assert.Equal(independent ? CheckStatus.Fail : CheckStatus.NotEvaluated, check.Status);
        Assert.Equal(independent ? 1 : 0, check.Findings.Count);
        if (independent)
        {
            var finding = Assert.Single(check.Findings);
            Assert.Equal("outline[2]/A", finding.Location.FieldPath);
            Assert.Equal("3", finding.Actual);
        }
        foreach (var remaining in new[] { 0, 1 })
        {
            var bounded = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            bounded.Observe(new(file.LogicalPath, facts, file.Sha256), remaining);
            Assert.Equal(independent ? remaining : 0, bounded.FindingCount);
        }
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("", 1)]
    [InlineData(" ", 1)]
    [InlineData("outline[1]/A", 0)]
    [InlineData("outline[2]/A", 2)]
    public async Task DuplicateOrUnlocatedActionCountsDoNotAuthorizeExtraFindings(string? otherPath, int expected)
    {
        var fixture = await Fixture(Build("dictionary"));
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.pdf");
        var basics = new PdfInspectionResult("1.4", false, false, true, true, [], true, [], PageCount: 1);
        var facts = new PackagePdfFacts(basics, [], [], true, true, contentProcessing: PdfContentProcessingStatus.Processed,
            multipleBookmarkActions: [new(otherPath!, 2), new("outline[1]/A", 2)]);
        var run = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(file.LogicalPath, facts, file.Sha256), 10);
        Assert.Equal(expected, run.FindingCount);
        Assert.Equal(expected > 0 ? CheckStatus.Fail : CheckStatus.NotEvaluated, run.Finish(false)!.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IncompleteActionUniquenessScanCannotPublish(bool conflictLast)
    {
        var baseline = await Fixture(Build("dictionary"));
        var fixture = await Fixture(Build("dictionary"), limits: new PackageReadLimits { MaxPdfObjects = baseline.Input.Packages.Target.Manifest.Files.Count + 3 });
        var file = fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == "0001/report.pdf");
        var basics = new PdfInspectionResult("1.4", false, false, true, true, [], true, [], PageCount: 1);
        var facts = new PackagePdfFacts(basics, [], [], true, true, contentProcessing: PdfContentProcessingStatus.Processed,
            multipleBookmarkActions: [new("outline[1]/A", 2), new("outline[2]/A", 3), new(conflictLast ? "outline[1]/A" : "outline[3]/A", 1)]);
        var run = new FdaPdfMultipleBookmarkActionsRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(new(file.LogicalPath, facts, file.Sha256), 10);
        Assert.Equal(CheckStatus.NotEvaluated, run.Finish(false)!.Status);
        Assert.Equal(0, run.FindingCount);
    }
    private sealed record FixtureData(PackageDeliveryInput Input, PackageFileInspection Files, PackageStandardsContext Context);
    private static async Task<FixtureData> Fixture(byte[]? pdf, string? date = "2026-11-25", PackageReadLimits? limits = null, bool missingSource = false)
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
        public string SourceId => "fda5103";
        public PackageSourceKind SourceKind => PackageSourceKind.Directory;
        public PackageInputManifest Manifest { get; }
        public string? ArchiveSha256 => null;
        public string InputDigest => Manifest.Digest;
        public PackageReadLimits Limits { get; }
        public Stream OpenRead(string path) => new MemoryStream(_files[path], false);
        public Task VerifyUnchangedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static byte[] Build(string scenario, string first = "[0 /Fit]", string following = "[0 /Fit]",
        string? firstFile = null, string? followingFile = null, string? referencedFileObject = null, string? referencedFileTail = null)
    {
        var simple = "<< /S /GoToR /F " + (followingFile ?? "(target.pdf)") + " /D " + following + " >>";
        var next = scenario switch {
            "single" or "siblings" => "", "array" => " /Next [" + simple + "]", "three" => " /Next [" + simple + " " + simple + "]",
            "nested" => " /Next << /S /GoToR /F (target.pdf) /D [0 /Fit] /Next " + simple + " >>",
            "empty-array" => " /Next []", "null" => " /Next null", "invalid" => " /Next 12", "indirect" => " /Next 9 0 R",
            "cycle" => " /Next 9 0 R", "unknown-action" => " /Next << /S /Unknown >>", "wrong-type" => " /Next << /Type /Bogus /S /GoToR /F (target.pdf) /D [0 /Fit] >>",
            "bad-file" => " /Next << /S /GoToR /D [0 /Fit] >>", _ => " /Next " + simple };
        var action = "<< /S /GoToR /F " + (firstFile ?? "(target.pdf)") + " /D " + first + next + " >>";
        if (scenario is "page-link" or "open-action")
        {
            var referenceObjects = referencedFileObject is null ? Array.Empty<string>() : new[] { "null", "null", "null", "null", referencedFileObject };
            return PdfPigPackageInspectorTests.Build(scenario == "page-link" ? "/A " + action : "/Dest [3 0 R /Fit]",
                scenario == "open-action" ? "/OpenAction " + action : "", referenceObjects);
        }
        var extra = new List<string> {
            "<< /Type /Outlines /First 8 0 R /Last " + (scenario == "siblings" ? "9" : "8") + " 0 R /Count " + (scenario == "siblings" ? "2" : "1") + " >>",
            "<< " + (scenario == "no-title" ? "" : "/Title (bookmark)") + " /Parent " + (scenario == "bad-parent" ? "1" : "7") + " 0 R /A " + action + (scenario == "conflict" ? " /Dest [3 0 R /Fit]" : "") + (scenario == "siblings" ? " /Next 9 0 R" : "") + " >>",
            scenario == "siblings" ? "<< /Title (second) /Parent 7 0 R /Prev 8 0 R /A " + simple + " >>" : scenario == "cycle" ? "<< /S /GoToR /F (target.pdf) /D [0 /Fit] /Next 9 0 R >>" : simple,
            "<< /Type /Filespec /F (target.pdf) >>" };
        if (referencedFileObject is not null) extra.Add(referencedFileObject);
        if (referencedFileTail is not null) extra.Add(referencedFileTail);
        return PdfPigPackageInspectorTests.Build("/Dest [3 0 R /Fit]", "/Outlines 7 0 R", extra.ToArray());
    }
}
