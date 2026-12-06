using System.Globalization;
using System.Security.Cryptography;
using RATools.Application.PackageValidation;
using RATools.Application.Publishing.Validation.Pdf;
using RATools.Application.Standards;
using RATools.Domain.PackageValidation;
using RATools.Domain.Standards;
using RATools.Infrastructure.PackageValidation;
using RATools.Infrastructure.Persistence.InMemory;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace RATools.Tests.PackageValidation;

public sealed class FdaPdfBookmarkPageRuleTests
{
    private const string RuleId = "FDA47-5102";

    [Theory]
    [InlineData("Fit", "", false, false, false)]
    [InlineData("FitB", "", true, true, false)]
    [InlineData("FitH", "null", false, false, true)]
    [InlineData("FitV", "-10", true, true, true)]
    [InlineData("FitBH", "10", false, true, false)]
    [InlineData("FitBV", "null", true, false, true)]
    [InlineData("FitR", "0 0 100 100", false, true, true)]
    [InlineData("XYZ", "null null 0", true, false, false)]
    public async Task NamedIndirectViewModeMissingPageFails(string mode, string parameters, bool byteString, bool targetFirst, bool history)
    {
        var modeObject = byteString ? 9 : 8;
        var array = "[99 0 R " + modeObject + " 0 R " + parameters + "]";
        var fixture = await Fixture(byteString ? "(Missing)" : "/Missing", "valid", targetFirst, history, separateAction: true,
            targetCatalog: byteString ? "/Names 7 0 R" : "/Dests 7 0 R",
            targetObjects: byteString ? ["<< /Dests 8 0 R >>", "<< /Names [(Missing) " + array + "] >>", "/" + mode] : ["<< /Missing " + array + " >>", "/" + mode]);
        var result = await Run(fixture);
        Assert.All(result.Documents, document => Assert.Null(document.Facts!.Basics.ParseError));
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Contains("named-destination-page", Assert.Single(check.Findings).Location!.FieldPath, StringComparison.Ordinal);
    }
    [Theory]
    [InlineData("FitH", false, false, false)]
    [InlineData("FitV", true, true, false)]
    [InlineData("FitBH", false, false, true)]
    [InlineData("FitBV", true, true, true)]
    [InlineData("FitR", false, true, false)]
    [InlineData("XYZ", true, false, true)]
    public async Task NamedIndirectViewParameterMissingPageFails(string mode, bool byteString, bool targetFirst, bool history)
    {
        var parameter = byteString ? 9 : 8;
        var view = mode switch { "FitR" => "FitR 0 0 " + parameter + " 0 R 100", "XYZ" => "XYZ null null " + parameter + " 0 R", _ => mode + " " + parameter + " 0 R" };
        var array = "[99 0 R /" + view + "]";
        var fixture = await Fixture(byteString ? "(Missing)" : "/Missing", "valid", targetFirst, history, separateAction: true,
            targetCatalog: byteString ? "/Names 7 0 R" : "/Dests 7 0 R",
            targetObjects: byteString ? ["<< /Dests 8 0 R >>", "<< /Names [(Missing) " + array + "] >>", "100"] : ["<< /Missing " + array + " >>", "100"]);
        var result = await Run(fixture);
        Assert.All(result.Documents, document => Assert.Null(document.Facts!.Basics.ParseError));
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Contains("named-destination-page", Assert.Single(check.Findings).Location!.FieldPath, StringComparison.Ordinal);
    }
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task NamedSNullMissingPageFails(bool inline, bool byteString, bool indirectS)
    {
        var nullNumber = (byteString ? 9 : 8) + (inline ? 0 : 1);
        var dictionary = "<< /D [99 0 R /Fit] /S " + (indirectS ? nullNumber + " 0 R" : "null") + " >>";
        var value = inline ? dictionary : byteString ? "9 0 R" : "8 0 R";
        var objects = new List<string>();
        if (byteString) { objects.Add("<< /Dests 8 0 R >>"); objects.Add("<< /Names [(Missing) " + value + "] >>"); }
        else objects.Add("<< /Missing " + value + " >>");
        if (!inline) objects.Add(dictionary);
        if (indirectS) objects.Add("null");
        var fixture = await Fixture(byteString ? "(Missing)" : "/Missing", "valid", inline, byteString, separateAction: true,
            targetCatalog: byteString ? "/Names 7 0 R" : "/Dests 7 0 R", targetObjects: objects.ToArray());
        var result = await Run(fixture);
        Assert.All(result.Documents, document => Assert.Null(document.Facts!.Basics.ParseError));
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Contains("named-destination-page", Assert.Single(check.Findings).Location!.FieldPath, StringComparison.Ordinal);
    }
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task NamedOptionalIndirectNullMissingPageFails(bool inline, bool byteString, bool targetFirst)
    {
        var nullNumber = (byteString ? 9 : 8) + (inline ? 0 : 1);
        var dictionary = "<< /S /GoTo /D [99 0 R /Fit] /Type " + nullNumber + " 0 R /Next " + nullNumber + " 0 R >>";
        var value = inline ? dictionary : byteString ? "9 0 R" : "8 0 R";
        var objects = new List<string>();
        if (byteString) { objects.Add("<< /Dests 8 0 R >>"); objects.Add("<< /Names [(Missing) " + value + "] >>"); }
        else objects.Add("<< /Missing " + value + " >>");
        if (!inline) objects.Add(dictionary);
        objects.Add("null");
        var fixture = await Fixture(byteString ? "(Missing)" : "/Missing", "valid", targetFirst, true, separateAction: true,
            targetCatalog: byteString ? "/Names 7 0 R" : "/Dests 7 0 R", targetObjects: objects.ToArray());
        var result = await Run(fixture);
        Assert.All(result.Documents, document => Assert.Null(document.Facts!.Basics.ParseError));
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Contains("named-destination-page", Assert.Single(check.Findings).Location!.FieldPath, StringComparison.Ordinal);
    }
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task NamedDestinationNullOptionalsMissingPageFails(bool inline, bool byteString, bool targetFirst)
    {
        const string dictionary = "<< /S /GoTo /D [99 0 R /Fit] /Type null /Next null >>";
        var value = inline ? dictionary : byteString ? "9 0 R" : "8 0 R";
        var objects = new List<string>();
        if (byteString) { objects.Add("<< /Dests 8 0 R >>"); objects.Add("<< /Names [(Missing) " + value + "] >>"); }
        else objects.Add("<< /Missing " + value + " >>");
        if (!inline) objects.Add(dictionary);
        var fixture = await Fixture(byteString ? "(Missing)" : "/Missing", "valid", targetFirst, true, separateAction: true,
            targetCatalog: byteString ? "/Names 7 0 R" : "/Dests 7 0 R", targetObjects: objects.ToArray());
        var result = await Run(fixture);
        Assert.All(result.Documents, document => Assert.Null(document.Facts!.Basics.ParseError));
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Contains("named-destination-page", Assert.Single(check.Findings).Location!.FieldPath, StringComparison.Ordinal);
    }
    [Theory]
    [InlineData(false, false, false, false, false)]
    [InlineData(false, true, true, false, true)]
    [InlineData(false, false, true, true, true)]
    [InlineData(false, true, false, true, false)]
    [InlineData(true, false, false, false, true)]
    [InlineData(true, true, true, false, false)]
    [InlineData(true, false, true, true, false)]
    [InlineData(true, true, false, true, true)]
    public async Task NamedGoToDictionaryMissingPageFails(bool inline, bool byteString, bool targetFirst, bool history, bool typed)
    {
        var dictionary = "<< /S /GoTo " + (typed ? "/Type /Action " : "") + "/D [99 0 R /Fit] >>";
        var value = inline ? dictionary : byteString ? "9 0 R" : "8 0 R";
        var objects = new List<string>();
        if (byteString) { objects.Add("<< /Dests 8 0 R >>"); objects.Add("<< /Names [(Missing) " + value + "] >>"); }
        else objects.Add("<< /Missing " + value + " >>");
        if (!inline) objects.Add(dictionary);
        var fixture = await Fixture(byteString ? "(Missing)" : "/Missing", "valid", targetFirst, history, separateAction: true,
            targetCatalog: byteString ? "/Names 7 0 R" : "/Dests 7 0 R", targetObjects: objects.ToArray());
        var result = await Run(fixture);
        Assert.All(result.Documents, document => Assert.Null(document.Facts!.Basics.ParseError));
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Contains("named-destination-page", finding.Location!.FieldPath, StringComparison.Ordinal);
        Assert.Equal(2, finding.Location.Files!.Count);
    }
    [Theory]
    [InlineData("FitB", false, false, false)]
    [InlineData("FitH null", true, true, false)]
    [InlineData("FitV -10", false, false, true)]
    [InlineData("FitBH 20", true, true, true)]
    [InlineData("FitBV null", false, true, false)]
    [InlineData("FitR -10 -20 100 200", true, false, true)]
    [InlineData("XYZ null 10 0", true, false, false)]
    public async Task NamedStandardViewMissingPageFails(string view, bool byteString, bool targetFirst, bool history)
    {
        var array = "[99 0 R /" + view + "]";
        var fixture = await Fixture(byteString ? "(Missing)" : "/Missing", "valid", targetFirst, history, separateAction: true,
            targetCatalog: byteString ? "/Names 7 0 R" : "/Dests 7 0 R",
            targetObjects: byteString ? ["<< /Dests 8 0 R >>", "<< /Names [(Missing) " + array + "] >>"] : ["<< /Missing " + array + " >>"]);
        var result = await Run(fixture);
        Assert.All(result.Documents, document => Assert.Null(document.Facts!.Basics.ParseError));
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Contains("named-destination-page", finding.Location!.FieldPath, StringComparison.Ordinal);
        Assert.Equal(2, finding.Location.Files!.Count);
    }
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task NamedIndirectArrayFitWithMissingPageFails(bool byteString, bool targetFirst, bool history)
    {
        var fixture = await Fixture(byteString ? "(Missing)" : "/Missing", "valid", targetFirst, history, separateAction: true,
            targetCatalog: byteString ? "/Names 7 0 R" : "/Dests 7 0 R",
            targetObjects: byteString ? ["<< /Dests 8 0 R >>", "<< /Names [(Missing) 9 0 R] >>", "[99 0 R /Fit]"] : ["<< /Missing 8 0 R >>", "[99 0 R /Fit]"]);
        var result = await Run(fixture);
        Assert.All(result.Documents, document => Assert.Null(document.Facts!.Basics.ParseError));
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Contains("named-destination-page", finding.Location!.FieldPath, StringComparison.Ordinal);
        Assert.Equal(2, finding.Location.Files!.Count);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task NamedDictionaryIndirectArrayFitWithMissingPageFails(bool byteString, bool targetFirst, bool history)
    {
        var fixture = await Fixture(byteString ? "(Missing)" : "/Missing", "valid", targetFirst, history, separateAction: true,
            targetCatalog: byteString ? "/Names 7 0 R" : "/Dests 7 0 R",
            targetObjects: byteString ? ["<< /Dests 8 0 R >>", "<< /Names [(Missing) 9 0 R] >>", "<< /D 10 0 R >>", "[99 0 R /Fit]"] : ["<< /Missing 8 0 R >>", "<< /D 9 0 R >>", "[99 0 R /Fit]"]);
        var result = await Run(fixture);
        Assert.All(result.Documents, document => Assert.Null(document.Facts!.Basics.ParseError));
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Contains("named-destination-page", finding.Location!.FieldPath, StringComparison.Ordinal);
        Assert.Equal(2, finding.Location.Files!.Count);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task NamedInlineIndirectDFitWithMissingPageFails(bool byteString, bool targetFirst, bool history)
    {
        var fixture = await Fixture(byteString ? "(Missing)" : "/Missing", "valid", targetFirst, history, separateAction: true,
            targetCatalog: byteString ? "/Names 7 0 R" : "/Dests 7 0 R",
            targetObjects: byteString ? ["<< /Dests 8 0 R >>", "<< /Names [(Missing) << /D 9 0 R >>] >>", "[99 0 R /Fit]"] : ["<< /Missing << /D 8 0 R >> >>", "[99 0 R /Fit]"]);
        var result = await Run(fixture);
        Assert.All(result.Documents, document => Assert.Null(document.Facts!.Basics.ParseError));
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Contains("named-destination-page", finding.Location!.FieldPath, StringComparison.Ordinal);
        Assert.Equal(2, finding.Location.Files!.Count);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task NamedInlineDictionaryFitWithMissingPageFails(bool byteString, bool targetFirst, bool history)
    {
        var fixture = await Fixture(byteString ? "(Missing)" : "/Missing", "valid", targetFirst, history, separateAction: true,
            targetCatalog: byteString ? "/Names 7 0 R" : "/Dests 7 0 R",
            targetObjects: byteString ? ["<< /Dests 8 0 R >>", "<< /Names [(Missing) << /D [99 0 R /Fit] >>] >>"] : ["<< /Missing << /D [99 0 R /Fit] >> >>"]);
        var result = await Run(fixture);
        Assert.All(result.Documents, document => Assert.Null(document.Facts!.Basics.ParseError));
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Contains("named-destination-page", finding.Location!.FieldPath, StringComparison.Ordinal);
        Assert.Equal(2, finding.Location.Files!.Count);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task NamedDictionaryFitWithMissingPageFails(bool byteString, bool targetFirst, bool history)
    {
        var fixture = await Fixture(byteString ? "(Missing)" : "/Missing", "valid", targetFirst, history, separateAction: true,
            targetCatalog: byteString ? "/Names 7 0 R" : "/Dests 7 0 R",
            targetObjects: byteString ? ["<< /Dests 8 0 R >>", "<< /Names [(Missing) 9 0 R] >>", "<< /D [99 0 R /Fit] >>"] : ["<< /Missing 8 0 R >>", "<< /D [99 0 R /Fit] >>"]);
        var result = await Run(fixture);
        Assert.All(result.Documents, document => Assert.Null(document.Facts!.Basics.ParseError));
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Contains("named-destination-page", finding.Location!.FieldPath, StringComparison.Ordinal);
        Assert.Equal(2, finding.Location.Files!.Count);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task ExistingNamedFitWithMissingPageFails(bool byteString, bool targetFirst, bool history)
    {
        var fixture = await Fixture(byteString ? "(Missing)" : "/Missing", "valid", targetFirst, history, separateAction: true,
            targetCatalog: byteString ? "/Names 7 0 R" : "/Dests 7 0 R",
            targetObjects: byteString ? ["<< /Dests 8 0 R >>", "<< /Names [(Missing) [99 0 R /Fit]] >>"] : ["<< /Missing [99 0 R /Fit] >>"]);
        var result = await Run(fixture);
        Assert.All(result.Documents, document => Assert.Null(document.Facts!.Basics.ParseError));
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Contains("named-destination-page", finding.Location!.FieldPath, StringComparison.Ordinal);
        Assert.Equal(2, finding.Location.Files!.Count);
    }

    [Theory]
    [InlineData("[3 0 R /Fit]", CheckStatus.NotEvaluated)]
    [InlineData("[3 1 R /Fit]", CheckStatus.Fail)]
    [InlineData("[99 0 R /XYZ null null -1]", CheckStatus.NotEvaluated)]
    [InlineData("<< /D [99 0 R /Fit] >>", CheckStatus.Fail)]
    [InlineData("[0 /Fit]", CheckStatus.NotEvaluated)]
    public async Task NamedPageKeepsUnsupportedValuesUnknown(string destination, CheckStatus expected)
    {
        var fixture = await Fixture("/Missing", "valid", separateAction: true,
            targetCatalog: "/Dests 7 0 R", targetObjects: ["<< /Missing " + destination + " >>"]);
        var result = await Run(fixture);
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("incomplete")]
    [InlineData("duplicate-key")]
    [InlineData("duplicate-missing")]
    [InlineData("other-missing")]
    [InlineData("wrong-namespace")]
    [InlineData("missing-page-count")]
    [InlineData("page-count-mismatch")]
    [InlineData("target-hash")]
    public async Task NamedPageRejectsInconsistentFrozenEvidence(string scenario)
    {
        var fixture = await Fixture("/Missing", "valid", separateAction: true,
            targetCatalog: "/Dests 7 0 R", targetObjects: ["<< /Missing [99 0 R /Fit] >>"]);
        var documents = (await Run(fixture)).Documents;
        var source = Assert.Single(documents, item => item.LogicalPath == fixture.Source);
        var target = Assert.Single(documents, item => item.LogicalPath == fixture.Target);
        var keys = scenario == "duplicate-key" ? new[] { "Missing", "Missing" } : new[] { "Missing" };
        var missing = scenario == "duplicate-missing" ? new[] { "Missing", "Missing" } : new[] { scenario == "other-missing" ? "Other" : "Missing" };
        target = target with { Facts = new PackagePdfFacts(target.Facts!.Basics, [], [], true, true,
            contentProcessing: PdfContentProcessingStatus.Processed,
            qualifiedPageCount: scenario == "missing-page-count" ? null : scenario == "page-count-mismatch" ? 2 : 1,
            namedDestinationIndex: new(scenario != "incomplete", keys, true, [],
                scenario == "wrong-namespace" ? [] : missing, scenario == "wrong-namespace" ? missing : [])) };
        if (scenario == "target-hash") target = target with { CapturedSha256 = new string('0', 64) };
        var inspection = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        inspection.Observe(source, 10); inspection.Observe(target, 10);
        var check = inspection.Finish(false)!;
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("<< /D [3 0 R /Fit] >>")]
    [InlineData("<< /D [99 0 R /Fit] /D [3 0 R /Fit] >>")]
    [InlineData("<< /D [3 0 R /Fit] /#44 [99 0 R /Fit] >>")]
    [InlineData("<< /D [99 0 R /Fit] /S /GoToR >>")]
    [InlineData("<< /D 10 0 R /D null >>")]
    [InlineData("<< /D [99 0 R /XYZ null null -1] >>")]
    [InlineData("10 0 R")]
    public async Task NamedDictionaryUnqualifiedTargetRemainsUnknown(string dictionary)
    {
        var fixture = await Fixture("(Missing)", "valid", separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) 9 0 R] >>", dictionary, "[99 0 R /Fit]"]);
        var result = await Run(fixture);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }
    [Theory]
    [InlineData("[3 0 R /Fit]")]
    [InlineData("[99 0 R /Fit null]")]
    [InlineData("[99 0 R /XYZ null null -1]")]
    [InlineData("[0 /Fit]")]
    [InlineData("10 0 R")]
    [InlineData("<< /D 10 0 R /D null >>")]
    public async Task NamedIndirectArrayUnqualifiedTargetRemainsUnknown(string value)
    {
        var fixture = await Fixture("(Missing)", "valid", separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) 9 0 R] >>", value, "[99 0 R /Fit]"]);
        var result = await Run(fixture);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamedIndirectArrayRetainsAllowanceCancellationAndPartialReport(bool targetFirst)
    {
        var fixture = await Fixture("(Missing)", "valid", targetFirst, separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) 9 0 R] >>", "[99 0 R /Fit]"]);
        var documents = (await Run(fixture)).Documents.OrderBy(item => item.LogicalPath, StringComparer.Ordinal).ToArray();
        foreach (var allowance in new[] { 0, 1 })
        {
            var inspection = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            foreach (var document in documents) inspection.Observe(document, allowance - inspection.FindingCount);
            Assert.Equal(allowance == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, inspection.Finish(true)!.Status);
            Assert.Equal(allowance, inspection.FindingCount);
        }
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => { foreach (var document in documents) cancelled.Observe(document, 1); });
        Assert.Equal(CheckStatus.Fail, retained!.Status);
        var result = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("<< /D 10 0 R >>", "[3 0 R /Fit]")]
    [InlineData("<< /D 10 0 R >>", "[99 0 R /XYZ null null -1]")]
    [InlineData("<< /D 10 0 R >>", "11 0 R")]
    [InlineData("<< /D 10 0 R >>", "<< /D 11 0 R >>")]
    [InlineData("<< /D 10 0 R /D [3 0 R /Fit] >>", "[99 0 R /Fit]")]
    [InlineData("<< /D [3 0 R /Fit] /#44 10 0 R >>", "[99 0 R /Fit]")]
    [InlineData("<< /D 10 0 R /S /GoToR >>", "[99 0 R /Fit]")]
    public async Task NamedDictionaryIndirectArrayUnqualifiedTargetRemainsUnknown(string dictionary, string array)
    {
        var fixture = await Fixture("(Missing)", "valid", separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) 9 0 R] >>", dictionary, array, "[99 0 R /Fit]"]);
        var result = await Run(fixture);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamedDictionaryIndirectArrayRetainsAllowanceCancellationAndPartialReport(bool targetFirst)
    {
        var fixture = await Fixture("(Missing)", "valid", targetFirst, separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) 9 0 R] >>", "<< /D 10 0 R >>", "[99 0 R /Fit]"]);
        var documents = (await Run(fixture)).Documents.OrderBy(item => item.LogicalPath, StringComparer.Ordinal).ToArray();
        foreach (var allowance in new[] { 0, 1 })
        {
            var inspection = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            foreach (var document in documents) inspection.Observe(document, allowance - inspection.FindingCount);
            Assert.Equal(allowance == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, inspection.Finish(true)!.Status);
            Assert.Equal(allowance, inspection.FindingCount);
        }
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => { foreach (var document in documents) cancelled.Observe(document, 1); });
        Assert.Equal(CheckStatus.Fail, retained!.Status);
        var result = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("<< /D [3 0 R /Fit] >>")]
    [InlineData("<< /D [99 0 R /Fit] /D [3 0 R /Fit] >>")]
    [InlineData("<< /D [3 0 R /Fit] /#44 [99 0 R /Fit] >>")]
    [InlineData("<< /D [99 0 R /Fit] /S /GoToR >>")]
    [InlineData("<< /D [99 0 R /XYZ null null -1] >>")]
    [InlineData("<< /D 9 0 R /D null >>")]
    public async Task NamedInlineDictionaryUnqualifiedTargetRemainsUnknown(string dictionary)
    {
        var fixture = await Fixture("(Missing)", "valid", separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) " + dictionary + "] >>", "[99 0 R /Fit]"]);
        var result = await Run(fixture);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }
    [Theory]
    [InlineData("<< /D 9 0 R >>", "[3 0 R /Fit]")]
    [InlineData("<< /D 9 0 R >>", "[99 0 R /XYZ null null -1]")]
    [InlineData("<< /D 9 0 R >>", "10 0 R")]
    [InlineData("<< /D 9 0 R >>", "<< /D 10 0 R >>")]
    [InlineData("<< /D 9 0 R /D [3 0 R /Fit] >>", "[99 0 R /Fit]")]
    [InlineData("<< /D [3 0 R /Fit] /#44 9 0 R >>", "[99 0 R /Fit]")]
    [InlineData("<< /D 9 0 R /S /GoToR >>", "[99 0 R /Fit]")]
    public async Task NamedInlineIndirectDUnqualifiedTargetRemainsUnknown(string dictionary, string array)
    {
        var fixture = await Fixture("(Missing)", "valid", separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) " + dictionary + "] >>", array, "[99 0 R /Fit]"]);
        var result = await Run(fixture);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }
    [Theory]
    [InlineData(0, "FitB", false, false)]
    [InlineData(1, "FitH null", true, false)]
    [InlineData(2, "FitV -10", false, true)]
    [InlineData(3, "FitR 0 0 100 100", true, true)]
    [InlineData(4, "FitBH null", false, false)]
    [InlineData(5, "XYZ null null 1.25", true, false)]
    public async Task NamedStandardViewAcrossWrappersFails(int wrapper, string view, bool targetFirst, bool history)
    {
        var array = "[99 0 R /" + view + "]";
        var value = wrapper switch { 0 => array, 1 or 2 or 3 => "9 0 R", 4 => "<< /D " + array + " >>", _ => "<< /D 9 0 R >>" };
        var objects = new List<string> { "<< /Dests 8 0 R >>", "<< /Names [(Missing) " + value + "] >>" };
        if (wrapper is 1 or 5) objects.Add(array);
        if (wrapper == 2) objects.Add("<< /D " + array + " >>");
        if (wrapper == 3) { objects.Add("<< /D 10 0 R >>"); objects.Add(array); }
        var fixture = await Fixture("(Missing)", "valid", targetFirst, history, separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: objects.ToArray());
        var result = await Run(fixture);
        Assert.All(result.Documents, item => Assert.Null(item.Facts!.Basics.ParseError));
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("[3 0 R /XYZ null null 0]")]
    [InlineData("[99 0 R /FitB null]")]
    [InlineData("[99 0 R /FitH (0)]")]
    [InlineData("[99 0 R /FitR null 0 100 100]")]
    [InlineData("[99 0 R /FitR 100 0 0 100]")]
    [InlineData("[99 0 R /XYZ null null -1]")]
    [InlineData("[99 0 R /XYZ null null (1)]")]
    public async Task NamedStandardViewUnqualifiedTargetRemainsUnknown(string array)
    {
        var fixture = await Fixture("(Missing)", "valid", separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) << /D 9 0 R >>] >>", array]);
        var result = await Run(fixture);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task NamedGoToDictionaryIndirectDStillBindsTarget(bool inline, bool targetFirst)
    {
        var arrayNumber = inline ? 9 : 10;
        var dictionary = "<< /Type /Action /D " + arrayNumber + " 0 R /S /GoTo >>";
        var objects = new List<string> { "<< /Dests 8 0 R >>", "<< /Names [(Missing) " + (inline ? dictionary : "9 0 R") + "] >>" };
        if (!inline) objects.Add(dictionary);
        objects.Add("[99 0 R /XYZ null null 0]");
        var fixture = await Fixture("(Missing)", "valid", targetFirst, true, separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: objects.ToArray());
        var result = await Run(fixture);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("/S /GoToR")]
    [InlineData("/S /URI")]
    [InlineData("/S (GoTo)")]
    [InlineData("/Type /Action")]
    [InlineData("/S /GoTo /Type /Other")]
    [InlineData("/S /GoTo /Next false")]
    [InlineData("/S /GoTo /S /GoTo")]
    [InlineData("/S /GoTo /Type /Action /Ty#70e /Action")]
    public async Task NamedGoToDictionaryUnknownAttributesDoNotAuthorizeFailure(string attributes)
    {
        var fixture = await Fixture("(Missing)", "valid", separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) << /D [99 0 R /Fit] " + attributes + " >>] >>"]);
        var check = Assert.Single((await Run(fixture)).Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }
    [Theory]
    [InlineData("/Type null", false)]
    [InlineData("/Next null", true)]
    [InlineData("/Ty#70e null /Ne#78t null", false)]
    [InlineData("/S /GoTo /Type null", true)]
    [InlineData("/S /GoTo /Type /Action /Next null", false)]
    public async Task NamedNullOptionalDirectAndIndirectDestinationsRemainQualified(string fields, bool inline)
    {
        var dictionary = "<< /D " + (inline ? "9 0 R" : "10 0 R") + " " + fields + " >>";
        var objects = new List<string> { "<< /Dests 8 0 R >>", "<< /Names [(Missing) " + (inline ? dictionary : "9 0 R") + "] >>" };
        if (!inline) objects.Add(dictionary);
        objects.Add("[99 0 R /XYZ null null 0]");
        var fixture = await Fixture("(Missing)", "valid", true, true, separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: objects.ToArray());
        Assert.Equal(CheckStatus.Fail, Assert.Single((await Run(fixture)).Checks, check => check.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("/Type null /Type null")]
    [InlineData("/Type /Other /Ty#70e null")]
    [InlineData("/Next null /Ne#78t null")]
    [InlineData("/Next << /S /GoTo /D [3 0 R /Fit] >> /Next null")]
    [InlineData("/Type 9 1 R")]
    [InlineData("/Next 9 1 R")]
    [InlineData("/Type false")]
    [InlineData("/Next false")]
    [InlineData("/Custom null")]
    public async Task NamedNullOptionalAmbiguityDoesNotAuthorizeFailure(string fields)
    {
        var fixture = await Fixture("(Missing)", "valid", separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) << /D [99 0 R /Fit] /S /GoTo " + fields + " >>] >>", "null"]);
        var check = Assert.Single((await Run(fixture)).Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }
    [Theory]
    [InlineData("9 1 R", "null")]
    [InlineData("99 0 R", "null")]
    [InlineData("9 0 R", "false")]
    [InlineData("9 0 R", "10 0 R")]
    [InlineData("9 0 R", "9 0 R")]
    [InlineData("9 0 R", "<< /S /GoTo /D [3 0 R /Fit] >>")]
    public async Task NamedOptionalIndirectNullUnqualifiedReferenceRemainsUnknown(string reference, string value)
    {
        var fixture = await Fixture("(Missing)", "valid", separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) << /S /GoTo /D [99 0 R /Fit] /Next " + reference + " >>] >>", value, "null"]);
        var check = Assert.Single((await Run(fixture)).Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("/Type 9 0 R /Type 9 0 R")]
    [InlineData("/Type /Other /Ty#70e 9 0 R")]
    [InlineData("/Next 9 0 R /Ne#78t 9 0 R")]
    [InlineData("/Next << /S /GoTo /D [3 0 R /Fit] >> /Next 9 0 R")]
    public async Task NamedOptionalIndirectNullStillRejectsOriginalDuplicateKeys(string fields)
    {
        var fixture = await Fixture("(Missing)", "valid", separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) << /D [99 0 R /Fit] /S /GoTo " + fields + " >>] >>", "null"]);
        var check = Assert.Single((await Run(fixture)).Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }
    [Theory]
    [InlineData("/S null /Type /Action")]
    [InlineData("/S 9 0 R /Type /Action")]
    [InlineData("/S null /S null")]
    [InlineData("/S /URI /#53 null")]
    [InlineData("/S 9 1 R")]
    [InlineData("/S 99 0 R")]
    [InlineData("/S false")]
    [InlineData("/S null /Next []")]
    public async Task NamedSNullIdentityConflictRemainsUnknown(string fields)
    {
        var fixture = await Fixture("(Missing)", "valid", separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) << /D [99 0 R /Fit] " + fields + " >>] >>", "null"]);
        var check = Assert.Single((await Run(fixture)).Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamedSNullRetainsAllowanceCancellationAndPartialReport(bool targetFirst)
    {
        var fixture = await Fixture("(Missing)", "valid", targetFirst, separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) << /S 10 0 R /D 9 0 R /Type null /Next null >>] >>", "[99 0 R /XYZ null null 0]", "null"]);
        var documents = (await Run(fixture)).Documents.OrderBy(item => item.LogicalPath, StringComparer.Ordinal).ToArray();
        foreach (var allowance in new[] { 0, 1 })
        {
            var inspection = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            foreach (var document in documents) inspection.Observe(document, allowance - inspection.FindingCount);
            Assert.Equal(allowance == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, inspection.Finish(true)!.Status);
            Assert.Equal(allowance, inspection.FindingCount);
        }
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => { foreach (var document in documents) cancelled.Observe(document, 1); });
        Assert.Equal(CheckStatus.Fail, retained!.Status);
        var result = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamedOptionalIndirectNullRetainsAllowanceCancellationAndPartialReport(bool targetFirst)
    {
        var fixture = await Fixture("(Missing)", "valid", targetFirst, separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) << /S /GoTo /D 9 0 R /Type 10 0 R /Next 10 0 R >>] >>", "[99 0 R /XYZ null null 0]", "null"]);
        var documents = (await Run(fixture)).Documents.OrderBy(item => item.LogicalPath, StringComparer.Ordinal).ToArray();
        foreach (var allowance in new[] { 0, 1 })
        {
            var inspection = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            foreach (var document in documents) inspection.Observe(document, allowance - inspection.FindingCount);
            Assert.Equal(allowance == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, inspection.Finish(true)!.Status);
            Assert.Equal(allowance, inspection.FindingCount);
        }
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => { foreach (var document in documents) cancelled.Observe(document, 1); });
        Assert.Equal(CheckStatus.Fail, retained!.Status);
        var result = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamedNullOptionalRetainsAllowanceCancellationAndPartialReport(bool targetFirst)
    {
        var fixture = await Fixture("(Missing)", "valid", targetFirst, separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) << /S /GoTo /D 9 0 R /Type null /Next null >>] >>", "[99 0 R /XYZ null null 0]"]);
        var documents = (await Run(fixture)).Documents.OrderBy(item => item.LogicalPath, StringComparer.Ordinal).ToArray();
        foreach (var allowance in new[] { 0, 1 })
        {
            var inspection = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            foreach (var document in documents) inspection.Observe(document, allowance - inspection.FindingCount);
            Assert.Equal(allowance == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, inspection.Finish(true)!.Status);
            Assert.Equal(allowance, inspection.FindingCount);
        }
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => { foreach (var document in documents) cancelled.Observe(document, 1); });
        Assert.Equal(CheckStatus.Fail, retained!.Status);
        var result = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamedGoToDictionaryRetainsAllowanceCancellationAndPartialReport(bool targetFirst)
    {
        var fixture = await Fixture("(Missing)", "valid", targetFirst, separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) << /S /GoTo /D 9 0 R /Type /Action >>] >>", "[99 0 R /XYZ null null 0]"]);
        var documents = (await Run(fixture)).Documents.OrderBy(item => item.LogicalPath, StringComparer.Ordinal).ToArray();
        foreach (var allowance in new[] { 0, 1 })
        {
            var inspection = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            foreach (var document in documents) inspection.Observe(document, allowance - inspection.FindingCount);
            Assert.Equal(allowance == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, inspection.Finish(true)!.Status);
            Assert.Equal(allowance, inspection.FindingCount);
        }
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => { foreach (var document in documents) cancelled.Observe(document, 1); });
        Assert.Equal(CheckStatus.Fail, retained!.Status);
        var result = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, true, false)]
    [InlineData(2, false, true)]
    [InlineData(3, true, true)]
    [InlineData(4, false, true)]
    [InlineData(5, true, false)]
    public async Task NamedIndirectParameterAcrossWrappersKeepsTargetBinding(int wrapper, bool targetFirst, bool history)
    {
        var parameter = 9 + (wrapper is 0 or 4 ? 0 : wrapper == 3 ? 2 : 1);
        var array = "[99 0 R /XYZ null null " + parameter + " 0 R]";
        var value = wrapper switch { 0 => array, 1 or 2 or 3 => "9 0 R", 4 => "<< /D " + array + " >>", _ => "<< /D 9 0 R >>" };
        var objects = new List<string> { "<< /Dests 8 0 R >>", "<< /Names [(Missing) " + value + "] >>" };
        if (wrapper is 1 or 5) objects.Add(array);
        if (wrapper == 2) objects.Add("<< /D " + array + " >>");
        if (wrapper == 3) { objects.Add("<< /D 10 0 R >>"); objects.Add(array); }
        objects.Add("1.25");
        var fixture = await Fixture("(Missing)", "valid", targetFirst, history, separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: objects.ToArray());
        Assert.Equal(CheckStatus.Fail, Assert.Single((await Run(fixture)).Checks, check => check.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("XYZ null null 9 0 R", "-1")]
    [InlineData("FitR 0 0 9 0 R 100", "null")]
    [InlineData("FitR 0 0 9 0 R 100", "0")]
    [InlineData("FitH 9 0 R", "false")]
    [InlineData("FitH 9 0 R", "10 0 R")]
    [InlineData("FitH 9 1 R", "100")]
    [InlineData("FitH 99 0 R", "100")]
    public async Task NamedIndirectParameterUnqualifiedValuesRemainUnknown(string view, string value)
    {
        var fixture = await Fixture("(Missing)", "valid", separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) [99 0 R /" + view + "]] >>", value, "100"]);
        var check = Assert.Single((await Run(fixture)).Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings);
    }
    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, true, false)]
    [InlineData(2, false, true)]
    [InlineData(3, true, true)]
    [InlineData(4, false, true)]
    [InlineData(5, true, false)]
    public async Task NamedIndirectModeAcrossWrappersKeepsTargetBinding(int wrapper, bool targetFirst, bool history)
    {
        var modeObject = 9 + (wrapper is 0 or 4 ? 0 : wrapper == 3 ? 2 : 1);
        var array = "[99 0 R " + modeObject + " 0 R null null " + (modeObject + 1) + " 0 R]";
        var value = wrapper switch { 0 => array, 1 or 2 or 3 => "9 0 R", 4 => "<< /D " + array + " >>", _ => "<< /D 9 0 R >>" };
        var objects = new List<string> { "<< /Dests 8 0 R >>", "<< /Names [(Missing) " + value + "] >>" };
        if (wrapper is 1 or 5) objects.Add(array);
        if (wrapper == 2) objects.Add("<< /D " + array + " >>");
        if (wrapper == 3) { objects.Add("<< /D 10 0 R >>"); objects.Add(array); }
        objects.Add("/X#59Z"); objects.Add("1.25");
        var fixture = await Fixture("(Missing)", "valid", targetFirst, history, separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: objects.ToArray());
        var result = await Run(fixture);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.Checks, check => check.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("9 0 R", "", "/Other")]
    [InlineData("9 0 R", "", "(Fit)")]
    [InlineData("9 0 R", "", "null")]
    [InlineData("9 0 R", "", "10 0 R")]
    [InlineData("9 1 R", "", "/Fit")]
    [InlineData("99 0 R", "", "/Fit")]
    [InlineData("9 0 R", "null", "/Fit")]
    [InlineData("9 0 R", "null null -1", "/XYZ")]
    public async Task NamedIndirectModeUnqualifiedObjectOrGrammarRemainsUnknown(string mode, string parameters, string value)
    {
        var fixture = await Fixture("(Missing)", "valid", separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) [99 0 R " + mode + " " + parameters + "]] >>", value, "/Fit"]);
        var check = Assert.Single((await Run(fixture)).Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamedIndirectModeRetainsAllowanceCancellationAndPartialReport(bool targetFirst)
    {
        var fixture = await Fixture("(Missing)", "valid", targetFirst, separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) << /D 9 0 R >>] >>", "[99 0 R 10 0 R null null 11 0 R]", "/XYZ", "0"]);
        var documents = (await Run(fixture)).Documents.OrderBy(item => item.LogicalPath, StringComparer.Ordinal).ToArray();
        foreach (var allowance in new[] { 0, 1 })
        {
            var inspection = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            foreach (var document in documents) inspection.Observe(document, allowance - inspection.FindingCount);
            Assert.Equal(allowance == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, inspection.Finish(true)!.Status);
            Assert.Equal(allowance, inspection.FindingCount);
        }
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => { foreach (var document in documents) cancelled.Observe(document, 1); });
        Assert.Equal(CheckStatus.Fail, retained!.Status);
        var result = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamedIndirectParameterRetainsAllowanceCancellationAndPartialReport(bool targetFirst)
    {
        var fixture = await Fixture("(Missing)", "valid", targetFirst, separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) << /D 9 0 R >>] >>", "[99 0 R /XYZ null null 10 0 R]", "0"]);
        var documents = (await Run(fixture)).Documents.OrderBy(item => item.LogicalPath, StringComparer.Ordinal).ToArray();
        foreach (var allowance in new[] { 0, 1 })
        {
            var inspection = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            foreach (var document in documents) inspection.Observe(document, allowance - inspection.FindingCount);
            Assert.Equal(allowance == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, inspection.Finish(true)!.Status);
            Assert.Equal(allowance, inspection.FindingCount);
        }
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => { foreach (var document in documents) cancelled.Observe(document, 1); });
        Assert.Equal(CheckStatus.Fail, retained!.Status);
        var result = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamedStandardViewRetainsAllowanceCancellationAndPartialReport(bool targetFirst)
    {
        var fixture = await Fixture("(Missing)", "valid", targetFirst, separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) << /D 9 0 R >>] >>", "[99 0 R /XYZ null null 0]"]);
        var documents = (await Run(fixture)).Documents.OrderBy(item => item.LogicalPath, StringComparer.Ordinal).ToArray();
        foreach (var allowance in new[] { 0, 1 })
        {
            var inspection = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            foreach (var document in documents) inspection.Observe(document, allowance - inspection.FindingCount);
            Assert.Equal(allowance == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, inspection.Finish(true)!.Status);
            Assert.Equal(allowance, inspection.FindingCount);
        }
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => { foreach (var document in documents) cancelled.Observe(document, 1); });
        Assert.Equal(CheckStatus.Fail, retained!.Status);
        var result = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamedInlineIndirectDRetainsAllowanceCancellationAndPartialReport(bool targetFirst)
    {
        var fixture = await Fixture("(Missing)", "valid", targetFirst, separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) << /D 9 0 R >>] >>", "[99 0 R /Fit]"]);
        var documents = (await Run(fixture)).Documents.OrderBy(item => item.LogicalPath, StringComparer.Ordinal).ToArray();
        foreach (var allowance in new[] { 0, 1 })
        {
            var inspection = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            foreach (var document in documents) inspection.Observe(document, allowance - inspection.FindingCount);
            Assert.Equal(allowance == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, inspection.Finish(true)!.Status);
            Assert.Equal(allowance, inspection.FindingCount);
        }
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => { foreach (var document in documents) cancelled.Observe(document, 1); });
        Assert.Equal(CheckStatus.Fail, retained!.Status);
        var result = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamedInlineDictionaryRetainsAllowanceCancellationAndPartialReport(bool targetFirst)
    {
        var fixture = await Fixture("(Missing)", "valid", targetFirst, separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) << /D [99 0 R /Fit] >>] >>"]);
        var documents = (await Run(fixture)).Documents.OrderBy(item => item.LogicalPath, StringComparer.Ordinal).ToArray();
        foreach (var allowance in new[] { 0, 1 })
        {
            var inspection = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            foreach (var document in documents) inspection.Observe(document, allowance - inspection.FindingCount);
            Assert.Equal(allowance == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, inspection.Finish(true)!.Status);
            Assert.Equal(allowance, inspection.FindingCount);
        }
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => { foreach (var document in documents) cancelled.Observe(document, 1); });
        Assert.Equal(CheckStatus.Fail, retained!.Status);
        var result = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamedDictionaryRetainsAllowanceCancellationAndPartialReport(bool targetFirst)
    {
        var fixture = await Fixture("(Missing)", "valid", targetFirst, separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) 9 0 R] >>", "<< /D [99 0 R /Fit] >>"]);
        var documents = (await Run(fixture)).Documents.OrderBy(item => item.LogicalPath, StringComparer.Ordinal).ToArray();
        foreach (var allowance in new[] { 0, 1 })
        {
            var inspection = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            foreach (var document in documents) inspection.Observe(document, allowance - inspection.FindingCount);
            Assert.Equal(allowance == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, inspection.Finish(true)!.Status);
            Assert.Equal(allowance, inspection.FindingCount);
        }
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => { foreach (var document in documents) cancelled.Observe(document, 1); });
        Assert.Equal(CheckStatus.Fail, retained!.Status);
        var result = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamedPageRetainsAllowanceCancellationAndPartialReport(bool targetFirst)
    {
        var fixture = await Fixture("(Missing)", "valid", targetFirst, separateAction: true,
            targetCatalog: "/Names 7 0 R", targetObjects: ["<< /Dests 8 0 R >>", "<< /Names [(Missing) [99 0 R /Fit]] >>"]);
        var documents = (await Run(fixture)).Documents.OrderBy(item => item.LogicalPath, StringComparer.Ordinal).ToArray();
        foreach (var allowance in new[] { 0, 1 })
        {
            var inspection = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            foreach (var document in documents) inspection.Observe(document, allowance - inspection.FindingCount);
            Assert.Equal(allowance == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, inspection.Finish(true)!.Status);
            Assert.Equal(allowance, inspection.FindingCount);
        }
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => { foreach (var document in documents) cancelled.Observe(document, 1); });
        Assert.Equal(CheckStatus.Fail, retained!.Status);
        var result = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("/Missing", false, false, false)]
    [InlineData("/Missing", true, false, false)]
    [InlineData("/Missing", false, true, false)]
    [InlineData("/Missing", true, true, false)]
    [InlineData("(Missing)", false, false, true)]
    [InlineData("(Missing)", true, false, true)]
    [InlineData("<4d697373696e67>", false, true, true)]
    [InlineData("<4d697373696e67>", true, true, true)]
    public async Task CompleteNamedIndexEstablishesMissingBookmark(string destination, bool targetFirst, bool history, bool byteString)
    {
        var fixture = await Fixture(destination, "valid", targetFirst, history, separateAction: true,
            targetCatalog: byteString ? "/Names 7 0 R" : "/Dests 7 0 R",
            targetObjects: byteString ? ["<< /Dests 8 0 R >>", "<< /Names [(Present) [3 0 R /Fit]] >>"] : ["<< /Present [3 0 R /Fit] >>"]);
        var result = await Run(fixture);
        var target = Assert.Single(result.Documents, item => item.LogicalPath == fixture.Target).Facts!;
        Assert.Null(target.Basics.ParseError);
        Assert.False(target.HasNoNamedDestinations);
        var index = Assert.IsType<PdfNamedDestinationIndex>(target.NamedDestinationIndex);
        Assert.True(byteString ? index.ByteStringsComplete : index.NamesComplete);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Contains("named-destination", finding.Location!.FieldPath, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/Present", false, CheckStatus.NotEvaluated)]
    [InlineData("/Pre#73ent", false, CheckStatus.NotEvaluated)]
    [InlineData("/present", false, CheckStatus.Fail)]
    [InlineData("(Present)", true, CheckStatus.NotEvaluated)]
    [InlineData("(Pre\\163ent)", true, CheckStatus.NotEvaluated)]
    [InlineData("<50726573656E74>", true, CheckStatus.NotEvaluated)]
    [InlineData("(present)", true, CheckStatus.Fail)]
    [InlineData("/Present", true, CheckStatus.Fail)]
    [InlineData("(Present)", false, CheckStatus.Fail)]
    [InlineData("<00>", true, CheckStatus.Fail)]
    [InlineData("<ff>", true, CheckStatus.Fail)]
    [InlineData("(\\200)", true, CheckStatus.NotEvaluated)]
    [InlineData("/Pre#80sent", false, CheckStatus.NotEvaluated)]
    public async Task NamedIndexUsesExactTypedKeysWithoutQualifyingPresentValues(string destination, bool byteString, CheckStatus expected)
    {
        var fixture = await Fixture(destination, "valid", separateAction: true,
            targetCatalog: byteString ? "/Names 7 0 R" : "/Dests 7 0 R",
            targetObjects: byteString ? ["<< /Dests 8 0 R >>", "<< /Names [(Present) [3 0 R /Fit]] >>"] : ["<< /Present [3 0 R /Fit] >>"]);
        var result = await Run(fixture);
        Assert.All(result.Documents, item => Assert.Null(item.Facts!.Basics.ParseError));
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("/Missing", "<< >>", CheckStatus.Fail)]
    [InlineData("/Missing", "<< /Missing null >>", CheckStatus.Fail)]
    [InlineData("/Missing", "<< /Missing [99 0 R /Fit] >>", CheckStatus.Fail)]
    [InlineData("/Missing", "<< /Present [3 0 R /Fit] /Present [3 0 R /Fit] >>", CheckStatus.NotEvaluated)]
    public async Task NamedDictionaryAbsenceRequiresCompleteOriginalKeys(string destination, string dictionary, CheckStatus expected)
    {
        var fixture = await Fixture(destination, "valid", separateAction: true,
            targetCatalog: "/Dests 7 0 R", targetObjects: [dictionary]);
        var result = await Run(fixture);
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task IncompleteNamedIndexCannotProveAbsence(bool byteString, bool targetFirst)
    {
        var fixture = await Fixture(byteString ? "(Missing)" : "/Missing", "valid", targetFirst, separateAction: true);
        var result = await Run(fixture);
        var source = Assert.Single(result.Documents, item => item.LogicalPath == fixture.Source);
        var target = Assert.Single(result.Documents, item => item.LogicalPath == fixture.Target);
        // Only the other namespace is complete; this destination must stay unknown.
        target = target with { Facts = new PackagePdfFacts(target.Facts!.Basics, [], [], true, true,
            contentProcessing: PdfContentProcessingStatus.Processed,
            namedDestinationIndex: new(byteString, [], !byteString, [])) };
        var inspection = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        inspection.Observe(targetFirst ? target : source, 10);
        inspection.Observe(targetFirst ? source : target, 10);
        Assert.Equal(CheckStatus.NotEvaluated, inspection.Finish(false)!.Status);
    }

    [Theory]
    [InlineData("/Missing", false, false)]
    [InlineData("(Missing)", true, false)]
    [InlineData("<4d697373696e67>", false, true)]
    [InlineData("/Missing", true, true)]
    public async Task NamedBookmarkFailsWhenTargetHasNoDestinationContainers(string destination, bool targetFirst, bool history)
    {
        var fixture = await Fixture(destination, "valid", targetFirst, history, separateAction: true);
        var result = await Run(fixture);
        Assert.Null(Assert.Single(result.Documents, item => item.LogicalPath == fixture.Source).Facts!.Basics.ParseError);
        Assert.Null(Assert.Single(result.Documents, item => item.LogicalPath == fixture.Target).Facts!.Basics.ParseError);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
        Assert.True(Assert.Single(result.Documents, item => item.LogicalPath == fixture.Target).Facts!.HasNoNamedDestinations);
        Assert.True(Assert.Single(Assert.Single(result.Documents, item => item.LogicalPath == fixture.Source).Facts!.BookmarkFiles).HasQualifiedNamedDestination);
    }

    [Theory]
    [InlineData("/Dests << >>")]
    [InlineData("/Dests null")]
    [InlineData("/Dests 99 0 R")]
    [InlineData("/Names << >>")]
    [InlineData("/Names null")]
    [InlineData("/Names 99 0 R")]
    [InlineData("/Dests << /Missing [3 0 R /Fit] >>")]
    [InlineData("/Names << /Dests << /Names [(Missing) [3 0 R /Fit]] >> >>")]
    [InlineData("/Pages 2 0 R")]
    public async Task ExistingOrAmbiguousTargetContainersRemainUnknown(string catalog)
    {
        var fixture = await Fixture(catalog.StartsWith("/Dests", StringComparison.Ordinal) ? "/Missing" : "(Missing)", "valid",
            separateAction: true, targetCatalog: catalog);
        var result = await Run(fixture);
        Assert.False(Assert.Single(result.Documents, item => item.LogicalPath == fixture.Target).Facts!.HasNoNamedDestinations);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("/D (Other)", "")]
    [InlineData("/F (other.pdf)", "")]
    [InlineData("/S /GoToR", "")]
    [InlineData("/Next null", "")]
    [InlineData("", "/A 9 0 R")]
    [InlineData("", "/AA null")]
    [InlineData("", "/Dest /Missing")]
    [InlineData("", "/Parent 7 0 R")]
    public async Task NamedSourceRequiresUniqueOriginalItemAndAction(string actionExtra, string itemExtra)
    {
        var fixture = await Fixture("(Missing)", "valid", separateAction: true, actionExtra: actionExtra, itemExtra: itemExtra);
        var result = await Run(fixture);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("/Outlines 7 0 R", "")]
    [InlineData("", "/First 8 0 R")]
    public async Task NamedSourceRequiresUniqueOriginalCatalogAndOutlineRoot(string sourceCatalog, string outlineExtra)
    {
        var fixture = await Fixture("(Missing)", "valid", separateAction: true, sourceCatalog: sourceCatalog, outlineExtra: outlineExtra);
        var result = await Run(fixture);
        Assert.Null(Assert.Single(result.Documents, item => item.LogicalPath == fixture.Source).Facts!.Basics.ParseError);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("", CheckStatus.Fail)]
    [InlineData("/Prev 8 0 R", CheckStatus.NotEvaluated)]
    [InlineData("/Parent 7 0 R", CheckStatus.NotEvaluated)]
    public async Task LaterOriginalOutlineConflictRevokesAllNamedFacts(string secondItemExtra, CheckStatus expected)
    {
        var fixture = await Fixture("(Missing)", "valid", separateAction: true, secondItemExtra: secondItemExtra);
        var result = await Run(fixture);
        Assert.Null(Assert.Single(result.Documents, item => item.LogicalPath == fixture.Source).Facts!.Basics.ParseError);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(expected, check.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 2 : 0, check.Findings.Count);
    }

    [Theory]
    [InlineData("default-catalog")]
    [InlineData("false-catalog")]
    [InlineData("false-root")]
    [InlineData("cancel-catalog")]
    [InlineData("cancel-root")]
    [InlineData("changed-root")]
    [InlineData("io-root")]
    public async Task NamedTreeQualificationIsDefaultClosedAndPreservesTerminalFailures(string scenario)
    {
        var fixture = await Fixture("(Missing)", "valid", separateAction: true);
        using var stream = fixture.Input.Packages.Target.OpenRead(fixture.Source);
        using var document = UglyToad.PdfPig.PdfDocument.Open(stream);
        using var cancellation = new CancellationTokenSource();
        var reader = new PdfPigPackageBookmarkReader(value => value is IndirectReferenceToken reference
            ? document.Structure.GetObject(reference.Data)?.Data : value, new(), cancellation.Token,
            qualifyNamedDictionary: (reference, _) =>
            {
                if (reference.Data.ObjectNumber != 7) return true;
                if (scenario == "changed-root") throw new PackageInputChangedException("named-root-fixture");
                if (scenario == "io-root") throw new IOException("Original root unavailable.");
                if (scenario == "cancel-root") cancellation.Cancel();
                return scenario is not ("false-root" or "cancel-root");
            }, qualifyNamedCatalog: scenario == "default-catalog" ? null : () =>
            {
                if (scenario == "cancel-catalog") cancellation.Cancel();
                return scenario is not ("false-catalog" or "cancel-catalog");
            });
        if (scenario == "changed-root") Assert.Throws<PackageInputChangedException>(() => reader.Read(document.Structure.Catalog.CatalogDictionary));
        else if (scenario is "cancel-root" or "cancel-catalog") Assert.ThrowsAny<OperationCanceledException>(() => reader.Read(document.Structure.Catalog.CatalogDictionary));
        else Assert.DoesNotContain(reader.Read(document.Structure.Catalog.CatalogDictionary), item => item.HasQualifiedNamedDestination);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("broken")]
    [InlineData("unselected-history")]
    [InlineData("wrong-literal")]
    public async Task NamedBookmarkDoesNotInferAbsentDestinationFromMissingTargetEvidence(string scenario)
    {
        var result = await Run(await Fixture("(Missing)", scenario, separateAction: true));
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("()")]
    [InlineData("<>")]
    [InlineData("null")]
    [InlineData("9 0 R")]
    [InlineData("[]")]
    public async Task NamedBookmarkRequiresNonemptyDirectNameOrString(string destination)
    {
        var result = await Run(await Fixture(destination, "valid", separateAction: true));
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task NamedDestinationRetainsBudgetAndCancellation(bool targetFirst, bool indexed)
    {
        var fixture = await Fixture("(Missing)", "valid", targetFirst, separateAction: true,
            targetCatalog: indexed ? "/Names 7 0 R" : "",
            targetObjects: indexed ? ["<< /Dests 8 0 R >>", "<< /Names [(Present) [3 0 R /Fit]] >>"] : null);
        var documents = (await Run(fixture)).Documents.OrderBy(item => item.LogicalPath, StringComparer.Ordinal).ToArray();
        foreach (var allowance in new[] { 0, 1 })
        {
            var run = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            foreach (var document in documents) run.Observe(document, allowance - run.FindingCount);
            Assert.Equal(allowance == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, run.Finish(true)!.Status);
            Assert.Equal(allowance, run.FindingCount);
        }
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            check => { retained = check; if (check.Status == CheckStatus.Fail) cancellation.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => { foreach (var document in documents) cancelled.Observe(document, 1); });
        Assert.Equal(CheckStatus.Fail, retained!.Status);
    }

    [Fact]
    public async Task NamedDestinationReportRetainsPartialCoverage()
    {
        var fixture = await Fixture("(Missing)", "valid", separateAction: true);
        var result = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("source-hash")]
    [InlineData("target-hash")]
    [InlineData("target-legacy")]
    [InlineData("target-conflicting-destinations")]
    [InlineData("source-conflicting-index")]
    public async Task NamedDestinationRequiresConsistentCapturedFacts(string scenario)
    {
        var fixture = await Fixture("(Missing)", "valid", separateAction: true);
        var documents = (await Run(fixture)).Documents;
        var source = Assert.Single(documents, item => item.LogicalPath == fixture.Source);
        var target = Assert.Single(documents, item => item.LogicalPath == fixture.Target);
        if (scenario == "source-hash") source = source with { CapturedSha256 = new string('0', 64) };
        if (scenario == "target-hash") target = target with { CapturedSha256 = new string('0', 64) };
        if (scenario is "target-legacy" or "target-conflicting-destinations")
            target = target with { Facts = new PackagePdfFacts(target.Facts!.Basics, [],
                scenario == "target-conflicting-destinations" ? [new("Present", 1)] : [], true, true,
                contentProcessing: scenario == "target-legacy" ? PdfContentProcessingStatus.Unknown : PdfContentProcessingStatus.Processed,
                hasNoNamedDestinations: true) };
        if (scenario == "source-conflicting-index")
            source = source with { Facts = new PackagePdfFacts(source.Facts!.Basics, [], [], true, true,
                contentProcessing: PdfContentProcessingStatus.Processed,
                bookmarkFiles: [Assert.Single(source.Facts.BookmarkFiles) with { ZeroBasedPageIndex = 1 }]) };
        var run = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(source, 10); run.Observe(target, 10);
        Assert.Equal(CheckStatus.NotEvaluated, run.Finish(false)!.Status);
    }

    [Theory]
    [InlineData("valid", false, false, CheckStatus.Fail)]
    [InlineData("valid", true, false, CheckStatus.Fail)]
    [InlineData("valid", false, true, CheckStatus.Fail)]
    [InlineData("valid", true, true, CheckStatus.Fail)]
    [InlineData("missing", false, false, CheckStatus.NotEvaluated)]
    [InlineData("broken", false, false, CheckStatus.NotEvaluated)]
    [InlineData("count-mismatch", false, false, CheckStatus.NotEvaluated)]
    [InlineData("wrong-parent", false, false, CheckStatus.NotEvaluated)]
    public async Task NonvolatileFilespecStillNeedsSeparatelyQualifiedTargetPages(string scenario, bool targetFirst, bool history, CheckStatus expected)
    {
        var fixture = await Fixture("[1 /Fit]", scenario, targetFirst, history, nonvolatile: true);
        var result = await Run(fixture);
        var source = Assert.Single(result.Documents, item => item.LogicalPath == fixture.Source).Facts!;
        Assert.Null(source.Basics.ParseError);
        Assert.Equal(1L, Assert.Single(source.BookmarkFiles).ZeroBasedPageIndex);
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("[1 /FitR 0 0 100 100]", false, false)]
    [InlineData("[1 /FitB]", true, false)]
    [InlineData("[1 /FitBH null]", false, true)]
    [InlineData("[1 /FitBV -10]", true, true)]
    public async Task BoxFitPageIndexUsesSeparatelyQualifiedTarget(string destination, bool targetFirst, bool history)
    {
        var fixture = await Fixture(destination, "valid", targetFirst, history);
        var result = await Run(fixture);
        var source = Assert.Single(result.Documents, item => item.LogicalPath == fixture.Source).Facts!;
        var target = Assert.Single(result.Documents, item => item.LogicalPath == fixture.Target).Facts!;
        Assert.Null(source.Basics.ParseError); Assert.Null(target.Basics.ParseError);
        Assert.Equal(1, target.QualifiedPageCount);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Contains("zero-based-index=1", Assert.Single(check.Findings).Actual);
        Assert.Equal(1L, Assert.Single(source.BookmarkFiles).ZeroBasedPageIndex);
    }

    [Theory]
    [InlineData("[0 /FitB]", "valid")]
    [InlineData("[1 /FitR 0 0 100 100]", "missing")]
    [InlineData("[1 /FitBH null]", "unselected-history")]
    [InlineData("[1 /FitBV null]", "broken")]
    [InlineData("[1 /FitB]", "count-mismatch")]
    [InlineData("[1 /FitR 0 0 100 100]", "wrong-parent")]
    [InlineData("[-1 /FitB]", "valid")]
    [InlineData("[1.5 /FitBH null]", "valid")]
    [InlineData("[1 /FitR null 0 100 100]", "valid")]
    [InlineData("[1 /FitBV null]", "page-link")]
    public async Task BoxFitDoesNotInferMissingPagesFromUnknownIdentity(string destination, string scenario)
    {
        var result = await Run(await Fixture(destination, scenario));
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("[1 /FitH null]", false, false)]
    [InlineData("[1 /FitV 0]", true, false)]
    [InlineData("[1 /FitV null]", false, true)]
    [InlineData("[1 /FitH -10]", true, true)]
    public async Task AxisFitPageIndexUsesSeparatelyQualifiedTarget(string destination, bool targetFirst, bool history)
    {
        var fixture = await Fixture(destination, "valid", targetFirst, history);
        var result = await Run(fixture);
        var source = Assert.Single(result.Documents, item => item.LogicalPath == fixture.Source).Facts!;
        var target = Assert.Single(result.Documents, item => item.LogicalPath == fixture.Target).Facts!;
        Assert.Null(source.Basics.ParseError); Assert.Null(target.Basics.ParseError);
        Assert.Equal(1L, Assert.Single(source.BookmarkFiles).ZeroBasedPageIndex);
        Assert.Equal(1, target.QualifiedPageCount);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Contains("zero-based-index=1", Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData("[0 /FitH null]", "valid", CheckStatus.NotEvaluated)]
    [InlineData("[1 /FitV 0]", "missing", CheckStatus.NotEvaluated)]
    [InlineData("[1 /FitH null]", "unselected-history", CheckStatus.NotEvaluated)]
    [InlineData("[1 /FitV null]", "broken", CheckStatus.NotEvaluated)]
    [InlineData("[1 /FitH 0]", "count-mismatch", CheckStatus.NotEvaluated)]
    [InlineData("[1 /FitV 0]", "wrong-parent", CheckStatus.NotEvaluated)]
    [InlineData("[-1 /FitH null]", "valid", CheckStatus.NotEvaluated)]
    [InlineData("[1.5 /FitV 0]", "valid", CheckStatus.NotEvaluated)]
    public async Task AxisFitDoesNotInferAbsentPagesFromUnknownTarget(string destination, string scenario, CheckStatus expected)
    {
        var result = await Run(await Fixture(destination, scenario));
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(expected, check.Status); Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("[1 /XYZ null null null]", false, false)]
    [InlineData("[1 /XYZ null null 0]", true, false)]
    [InlineData("[1 /XYZ null null null]", false, true)]
    [InlineData("[1 /XYZ 0 100 1.25]", false, false)]
    public async Task RemoteXyzIndexRequiresItsOwnPageExistenceQualification(string destination, bool targetFirst, bool history)
    {
        var fixture = await Fixture(destination, "valid", targetFirst, history);
        var result = await Run(fixture);
        var source = Assert.Single(result.Documents, item => item.LogicalPath == fixture.Source).Facts!;
        var target = Assert.Single(result.Documents, item => item.LogicalPath == fixture.Target).Facts!;
        Assert.Null(source.Basics.ParseError); Assert.Null(target.Basics.ParseError);
        Assert.Single(source.BookmarkFiles); Assert.Equal(1, target.QualifiedPageCount);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Contains("zero-based-index=1", Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData("[0 /XYZ null null null]", "valid", CheckStatus.NotEvaluated)]
    [InlineData("[1 /XYZ null null null]", "valid", CheckStatus.Fail)]
    [InlineData("[2147483647 /XYZ null null 0]", "valid", CheckStatus.Fail)]
    [InlineData("[1 /XYZ null null null]", "missing", CheckStatus.NotEvaluated)]
    [InlineData("[1 /XYZ null null null]", "unselected-history", CheckStatus.NotEvaluated)]
    [InlineData("[1 /XYZ null null null]", "broken", CheckStatus.NotEvaluated)]
    [InlineData("[1 /XYZ null null null]", "count-mismatch", CheckStatus.NotEvaluated)]
    [InlineData("[1 /XYZ null null null]", "wrong-parent", CheckStatus.NotEvaluated)]
    [InlineData("[1 /XYZ null null null]", "wrong-literal", CheckStatus.NotEvaluated)]
    [InlineData("[1 /XYZ null null null]", "page-link", CheckStatus.NotEvaluated)]
    [InlineData("[-1 /XYZ null null null]", "valid", CheckStatus.NotEvaluated)]
    [InlineData("[1.5 /XYZ null null null]", "valid", CheckStatus.NotEvaluated)]
    [InlineData("[1 /XYZ null null -1]", "valid", CheckStatus.NotEvaluated)]
    [InlineData("[1 /XYZ (left) null 1]", "valid", CheckStatus.NotEvaluated)]
    [InlineData("[1 /XYZ null null 1 0]", "valid", CheckStatus.NotEvaluated)]
    public async Task XyzPageFailureNeedsQualifiedIndexAndTarget(string destination, string scenario, CheckStatus expected)
    {
        var fixture = await Fixture(destination, scenario);
        var result = await Run(fixture);
        Assert.Null(Assert.Single(result.Documents, item => item.LogicalPath == fixture.Source).Facts!.Basics.ParseError);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(expected, check.Status); Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, check.Findings.Count);
    }

    [Theory]
    [InlineData(false, 0, CheckStatus.NotEvaluated)]
    [InlineData(false, 1, CheckStatus.Fail)]
    [InlineData(true, 0, CheckStatus.NotEvaluated)]
    [InlineData(true, 1, CheckStatus.Fail)]
    public async Task XyzBothObservationOrdersHonorAllowanceAndCancellation(bool targetFirst, int remaining, CheckStatus expected)
    {
        var fixture = await Fixture("[1 /XYZ null null null]", "valid");
        var documents = (await Run(fixture)).Documents;
        var source = Assert.Single(documents, item => item.LogicalPath == fixture.Source);
        var target = Assert.Single(documents, item => item.LogicalPath == fixture.Target);
        var run = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(targetFirst ? target : source, remaining); run.Observe(targetFirst ? source : target, remaining);
        run.Observe(source, 10); run.Observe(target, 10);
        Assert.Equal(expected, run.Finish(true)!.Status); Assert.Equal(remaining, run.FindingCount);
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        var cancelled = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
            result => { retained = result; if (result.Status == CheckStatus.Fail) cancellation.Cancel(); });
        cancelled.Observe(targetFirst ? target : source, 1);
        Assert.ThrowsAny<OperationCanceledException>(() => cancelled.Observe(targetFirst ? source : target, 1));
        Assert.Equal(CheckStatus.Fail, retained!.Status); Assert.Single(retained.Findings);
    }

    [Theory]
    [InlineData("source-hash")]
    [InlineData("target-hash")]
    [InlineData("legacy-pages")]
    [InlineData("count-conflict")]
    public async Task XyzPageEvidenceCannotBorrowUnboundOrLegacyFacts(string variant)
    {
        var fixture = await Fixture("[1 /XYZ null null null]", "valid");
        var documents = (await Run(fixture)).Documents;
        var source = Assert.Single(documents, item => item.LogicalPath == fixture.Source);
        var target = Assert.Single(documents, item => item.LogicalPath == fixture.Target);
        if (variant == "source-hash") source = source with { CapturedSha256 = new string('0', 64) };
        if (variant == "target-hash") target = target with { CapturedSha256 = new string('0', 64) };
        if (variant is "legacy-pages" or "count-conflict") target = target with
        {
            Facts = new(target.Facts!.Basics, [], [], true, true, contentProcessing: PdfContentProcessingStatus.Processed,
                qualifiedPageCount: variant == "legacy-pages" ? null : 2)
        };
        var run = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(source, 10); run.Observe(target, 10);
        Assert.Equal(CheckStatus.NotEvaluated, run.Finish(false)!.Status); Assert.Equal(0, run.FindingCount);
    }

    [Fact]
    public async Task XyzPageFailureRetainsPartialReportCoverage()
    {
        var fixture = await Fixture("[1 /XYZ null null null]", "valid");
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.Fail, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("[0 /Fit]", "valid", false, false, CheckStatus.NotEvaluated)]
    [InlineData("[1 /Fit]", "valid", false, false, CheckStatus.Fail)]
    [InlineData("[1 /Fit]", "valid", true, false, CheckStatus.Fail)]
    [InlineData("[1 /Fit]", "valid", false, true, CheckStatus.Fail)]
    [InlineData("[2147483647 /Fit]", "valid", false, false, CheckStatus.Fail)]
    [InlineData("[-1 /Fit]", "valid", false, false, CheckStatus.NotEvaluated)]
    [InlineData("[1.5 /Fit]", "valid", false, false, CheckStatus.NotEvaluated)]
    [InlineData("[1 /XYZ null null null]", "valid", false, false, CheckStatus.Fail)]
    [InlineData("(absent)", "valid", false, false, CheckStatus.NotEvaluated)]
    [InlineData("/absent", "valid", false, false, CheckStatus.NotEvaluated)]
    [InlineData("[1 /Fit]", "missing", false, false, CheckStatus.NotEvaluated)]
    [InlineData("[1 /Fit]", "unselected-history", false, false, CheckStatus.NotEvaluated)]
    [InlineData("[1 /Fit]", "broken", false, false, CheckStatus.NotEvaluated)]
    [InlineData("[1 /Fit]", "page-link", false, false, CheckStatus.NotEvaluated)]
    [InlineData("[1 /Fit]", "wrong-literal", false, false, CheckStatus.NotEvaluated)]
    [InlineData("[1 /Fit]", "count-mismatch", false, false, CheckStatus.NotEvaluated)]
    [InlineData("[1 /Fit]", "wrong-parent", false, false, CheckStatus.NotEvaluated)]
    public async Task RemotePageIndexRequiresCompleteBoundTargetPages(string destination, string scenario, bool targetFirst, bool history, CheckStatus expected)
    {
        var fixture = await Fixture(destination, scenario, targetFirst, history);
        var result = await Run(fixture);
        Assert.Null(Assert.Single(result.Documents, item => item.LogicalPath == fixture.Source).Facts!.Basics.ParseError);
        if (expected == CheckStatus.Fail)
            Assert.Null(Assert.Single(result.Documents, item => item.LogicalPath == fixture.Target).Facts!.Basics.ParseError);
        var check = Assert.Single(result.Checks, item => item.RuleId == RuleId);
        Assert.Equal(expected, check.Status);
        if (expected == CheckStatus.Fail)
        {
            var finding = Assert.Single(check.Findings);
            Assert.Equal(ValidationSeverity.Warning, finding.Severity);
            Assert.Equal(fixture.Source, finding.Location.LogicalPath);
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
        var result = await Run(await Fixture("[1 /Fit]", "valid", date: date));
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    [Theory]
    [InlineData("valid", 1)]
    [InlineData("count", null)]
    [InlineData("parent", null)]
    [InlineData("duplicate", null)]
    [InlineData("cycle", null)]
    [InlineData("missing", null)]
    [InlineData("parsed", null)]
    [InlineData("budget", null)]
    [InlineData("io", null)]
    public void CompletePageTreeQualificationIsIndependent(string scenario, int? expected)
    {
        var root = new IndirectReferenceToken(new IndirectReference(2, 0));
        var leaf = new IndirectReferenceToken(new IndirectReference(3, 0));
        static DictionaryToken Dictionary(params (string Key, IToken Value)[] pairs) => new(pairs.ToDictionary(pair => NameToken.Create(pair.Key), pair => pair.Value));
        var catalog = Dictionary(("Pages", root));
        var parent = Dictionary(("Type", NameToken.Create("Pages")), ("Count", new NumericToken(scenario is "count" or "duplicate" ? 2 : 1)),
            ("Kids", new ArrayToken(scenario == "duplicate" ? [leaf, leaf] : scenario == "cycle" ? [root] : [leaf])));
        var page = Dictionary(("Type", NameToken.Create("Page")), ("Parent", scenario == "parent" ? leaf : root));
        IToken? Resolve(IToken? value) => value is not IndirectReferenceToken reference ? value : scenario == "io" ? throw new IOException("opaque") :
            reference.Data == root.Data ? parent : scenario == "missing" ? null : page;
        var reader = new PdfPigPackagePageTreeReader(Resolve, new() { MaxPdfObjects = scenario == "budget" ? 1 : 200 }, CancellationToken.None);
        Assert.Equal(expected, reader.Read(catalog, scenario == "parsed" ? 2 : 1));
    }

    [Theory]
    [InlineData("source-hash")]
    [InlineData("target-hash")]
    [InlineData("legacy-pages")]
    [InlineData("count-conflict")]
    [InlineData("zero-count")]
    [InlineData("target-parse")]
    [InlineData("source-no-bookmarks")]
    [InlineData("source-legacy")]
    [InlineData("no-index")]
    [InlineData("negative-index")]
    public async Task LegacyOrContradictoryFactsDoNotProvePageAbsence(string scenario)
    {
        var fixture = await Fixture("[1 /Fit]", "valid"); var documents = (await Run(fixture)).Documents;
        var source = documents.Single(item => item.LogicalPath == fixture.Source); var target = documents.Single(item => item.LogicalPath == fixture.Target);
        if (scenario == "source-hash") source = source with { CapturedSha256 = new string('0', 64) };
        if (scenario == "target-hash") target = target with { CapturedSha256 = new string('0', 64) };
        if (scenario is "legacy-pages" or "count-conflict" or "zero-count" or "target-parse")
        {
            var facts = target.Facts!;
            target = target with { Facts = new(facts.Basics with { ParseError = scenario == "target-parse" ? "opaque" : null }, [], [], true, true,
                contentProcessing: PdfContentProcessingStatus.Processed, qualifiedPageCount: scenario switch { "legacy-pages" => null, "count-conflict" => 2, "zero-count" => 0, _ => 1 }) };
        }
        if (scenario is "source-no-bookmarks" or "source-legacy" or "no-index" or "negative-index")
        {
            var facts = source.Facts!;
            source = source with { Facts = new(facts.Basics with { HasBookmarks = scenario != "source-no-bookmarks" }, facts.Links, [], true, true,
                contentProcessing: scenario == "source-legacy" ? PdfContentProcessingStatus.Unknown : PdfContentProcessingStatus.Processed,
                bookmarkFiles: [new("outline[1]/A/F", "b-target.pdf", scenario == "no-index" ? null : scenario == "negative-index" ? -1 : 1)]) };
        }
        var run = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(source, 10); run.Observe(target, 10);
        Assert.Equal(CheckStatus.NotEvaluated, run.Finish(false)!.Status); Assert.Equal(0, run.FindingCount);
    }

    [Theory]
    [InlineData(false, 0, CheckStatus.NotEvaluated)]
    [InlineData(false, 1, CheckStatus.Fail)]
    [InlineData(true, 0, CheckStatus.NotEvaluated)]
    [InlineData(true, 1, CheckStatus.Fail)]
    public async Task EitherOrderHonorsAllowanceAndDoesNotRepeat(bool targetFirst, int remaining, CheckStatus expected)
    {
        var fixture = await Fixture("[1 /Fit]", "valid"); var documents = (await Run(fixture)).Documents;
        var source = documents.Single(item => item.LogicalPath == fixture.Source); var target = documents.Single(item => item.LogicalPath == fixture.Target);
        var run = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(targetFirst ? target : source, remaining); run.Observe(targetFirst ? source : target, remaining);
        run.Observe(source, 10); run.Observe(target, 10);
        Assert.Equal(expected, run.Finish(true)!.Status); Assert.Equal(remaining, run.FindingCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationRetainsInitialOrKnownResult(bool afterFailure)
    {
        var fixture = await Fixture("[1 /Fit]", "valid"); var documents = (await Run(fixture)).Documents;
        using var cancellation = new CancellationTokenSource(); RuleCheckResult? retained = null;
        Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            var run = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, cancellation.Token,
                result => { retained = result; if (!afterFailure || result.Status == CheckStatus.Fail) cancellation.Cancel(); });
            foreach (var document in documents) run.Observe(document, 10);
        });
        Assert.Equal(afterFailure ? CheckStatus.Fail : CheckStatus.NotEvaluated, retained!.Status);
    }

    [Theory]
    [InlineData(8, CheckStatus.NotEvaluated)]
    [InlineData(9, CheckStatus.NotEvaluated)]
    [InlineData(10, CheckStatus.Fail)]
    public async Task SharedBudgetPreservesOnlyAllocatedFindings(int limit, CheckStatus expected)
    {
        var result = await Run(await Fixture("[1 /Fit]", "valid", limits: new() { MaxXmlFindings = limit }, neutralPageLink: true));
        Assert.True(expected == Assert.Single(result.Checks, item => item.RuleId == RuleId).Status,
            "Expected " + expected + "; findings: " + string.Join(", ", result.Checks.Select(item => item.RuleId + "=" + item.Status + "/" + item.Findings.Count)));
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.Checks, item => item.RuleId == "FDA47-5117").Status);
        Assert.True(result.Checks.Sum(item => item.Findings.Count) <= limit);
        Assert.Contains(result.Checks.SelectMany(item => item.Findings), item => item.Code == "PDF_INSPECTION_LIMIT");
    }

    [Fact]
    public async Task PartialReportRetainsPageFailureButDoesNotQualifyNamedDestinations()
    {
        var fixture = await Fixture("[1 /Fit]", "valid");
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        var delivery = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Equal(CheckStatus.Fail, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == RuleId).CheckStatus);
    }

    [Fact]
    public async Task MissingArchivedSourceRemainsUnknown()
    {
        var result = await Run(await Fixture("[1 /Fit]", "valid", missingSource: true));
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Checks, item => item.RuleId == RuleId).Status);
    }

    private static Task<PackagePdfInspection> Run(FixtureData fixture) => new PackagePdfValidator(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(fixture.Input, fixture.Files);

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task ConflictingSourcePageCannotAuthorizeOutOfRangeFinding(bool targetFirst, bool independent, bool history)
    {
        var fixture = await Fixture("[1 /Fit]", "valid", history: history);
        var documents = (await Run(fixture)).Documents;
        var source = documents.Single(item => item.LogicalPath == fixture.Source);
        var target = documents.Single(item => item.LogicalPath == fixture.Target);
        Assert.Equal(1, target.Facts!.QualifiedPageCount);
        var original = Assert.Single(source.Facts!.BookmarkFiles);
        Assert.Equal(1L, original.ZeroBasedPageIndex);
        var bookmarks = new List<PdfBookmarkFileTarget> { original, original with { ZeroBasedPageIndex = 0 } };
        if (independent) bookmarks.Add(original with { ObjectPath = "outline[independent]/A/F" });
        source = source with { Facts = new(source.Facts.Basics, [], [], true, true,
            contentProcessing: PdfContentProcessingStatus.Processed, bookmarkFiles: bookmarks) };
        var run = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(targetFirst ? target : source, 10);
        run.Observe(targetFirst ? source : target, 10);
        var check = run.Finish(false)!;
        Assert.Equal(independent ? CheckStatus.Fail : CheckStatus.NotEvaluated, check.Status);
        Assert.Equal(independent ? 1 : 0, check.Findings.Count);
        if (independent) Assert.Equal("outline[independent]/A/F; destination-page", Assert.Single(check.Findings).Location.FieldPath);
        foreach (var remaining in new[] { 0, 1 })
        {
            var bounded = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            bounded.Observe(targetFirst ? target : source, remaining);
            bounded.Observe(targetFirst ? source : target, remaining);
            Assert.Equal(independent ? remaining : 0, bounded.FindingCount);
        }
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("", 1)]
    [InlineData(" ", 1)]
    [InlineData("duplicate", 0)]
    [InlineData("independent", 2)]
    public async Task DuplicateOrUnlocatedPageDestinationsRemainUnknown(string? variant, int expected)
    {
        var fixture = await Fixture("[1 /Fit]", "valid");
        var documents = (await Run(fixture)).Documents;
        var source = documents.Single(item => item.LogicalPath == fixture.Source);
        var target = documents.Single(item => item.LogicalPath == fixture.Target);
        var original = Assert.Single(source.Facts!.BookmarkFiles);
        source = source with { Facts = new(source.Facts.Basics, [], [], true, true,
            contentProcessing: PdfContentProcessingStatus.Processed,
            bookmarkFiles: [original, original with { ObjectPath = variant == "duplicate" ? original.ObjectPath : variant! }]) };
        foreach (var targetFirst in new[] { false, true })
        {
            var run = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
            run.Observe(targetFirst ? target : source, 10);
            run.Observe(targetFirst ? source : target, 10);
            Assert.Equal(expected, run.FindingCount);
            Assert.Equal(expected > 0 ? CheckStatus.Fail : CheckStatus.NotEvaluated, run.Finish(false)!.Status);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IncompletePageDestinationScanCannotQueueOrPublish(bool targetFirst)
    {
        var baseline = await Fixture("[1 /Fit]", "valid");
        var documents = (await Run(baseline)).Documents;
        var source = documents.Single(item => item.LogicalPath == baseline.Source);
        var target = documents.Single(item => item.LogicalPath == baseline.Target);
        var original = Assert.Single(source.Facts!.BookmarkFiles);
        source = source with { Facts = new(source.Facts.Basics, [], [], true, true,
            contentProcessing: PdfContentProcessingStatus.Processed,
            bookmarkFiles: [original, original with { ObjectPath = "outline[2]/A/F" }, original with { ZeroBasedPageIndex = 0 }]) };
        var fixture = await Fixture("[1 /Fit]", "valid", limits: new PackageReadLimits { MaxPdfObjects = baseline.Input.Packages.Target.Manifest.Files.Count + 3 });
        Assert.Equal(source.CapturedSha256, fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == source.LogicalPath).Sha256);
        Assert.Equal(target.CapturedSha256, fixture.Input.Packages.Target.Manifest.Files.Single(item => item.LogicalPath == target.LogicalPath).Sha256);
        var run = new FdaPdfBookmarkPageRule.Inspection(fixture.Input, fixture.Files, fixture.Context, CancellationToken.None);
        run.Observe(targetFirst ? target : source, 10);
        run.Observe(targetFirst ? source : target, 10);
        Assert.Equal(CheckStatus.NotEvaluated, run.Finish(false)!.Status);
        Assert.Equal(0, run.FindingCount);
    }
    private sealed record FixtureData(PackageDeliveryInput Input, PackageFileInspection Files, PackageStandardsContext Context, string Source, string Target);
    private static async Task<FixtureData> Fixture(string destination, string scenario, bool targetFirst = false, bool history = false, string? date = "2026-11-25", PackageReadLimits? limits = null, bool missingSource = false,
        bool nonvolatile = false, bool separateAction = false, string targetCatalog = "", string actionExtra = "", string itemExtra = "",
        string sourceCatalog = "", string outlineExtra = "", string? secondItemExtra = null, string[]? targetObjects = null, bool neutralPageLink = false)
    {
        var snapshot = await new StandardsSnapshotService(new InMemoryStandardsSnapshotStore(), new FdaEctd322StandardsProfileProvider()).CaptureAsync("us-fda-ectd-3.2.2");
        if (missingSource)
        {
            const string hash = "2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c";
            Assert.Contains(snapshot.Resources, item => item.Sha256 == hash);
            snapshot = StandardsProfileSnapshot.Create(snapshot.Descriptor with { Provenance = snapshot.Descriptor.Provenance.Where(item => item.Sha256 != hash).ToArray() }, snapshot.Resources.Where(item => item.Sha256 != hash), snapshot.AcquiredUtc);
        }
        var context = PackageStandardsContext.FromSnapshot(snapshot, selectionDate: date is null ? null : DateOnly.Parse(date, CultureInfo.InvariantCulture));
        var app = Guid.NewGuid(); var readLimits = limits ?? new();
        var source = targetFirst ? "0001/z-source.pdf" : "0001/a-source.pdf";
        var target = (history || scenario == "unselected-history" ? "0000/" : "0001/") + "b-target.pdf";
        var file = (history || scenario == "unselected-history" ? "../0000/" : "") + (scenario == "wrong-literal" ? "b%2Dtarget.pdf" : "b-target.pdf");
        var specification = nonvolatile ? "<< /F (" + file + ") /V false >>" : "(" + file + ")";
        var action = "/A << /S /GoToR /F " + specification + " /D " + destination + " " + actionExtra + " >>";
        var outlineObjects = new List<string>
        {
            "<< /Type /Outlines /First 8 0 R /Last " + (secondItemExtra is null ? "8" : "10") + " 0 R /Count " +
                (secondItemExtra is null ? "1" : "2") + " " + outlineExtra + " >>",
            "<< /Title (target) /Parent 7 0 R /A 9 0 R " + (secondItemExtra is null ? "" : "/Next 10 0 R ") + itemExtra + " >>",
            action[3..]
        };
        if (secondItemExtra is not null) outlineObjects.Add("<< /Title (later target) /Parent 7 0 R /Prev 8 0 R /A 9 0 R " + secondItemExtra + " >>");
        var pageLink = neutralPageLink ? "/Dest [3 0 R /XYZ null null null]" : "/Dest [3 0 R /Fit]";
        var sourceBytes = separateAction ? PdfPigPackageInspectorTests.Build(pageLink, "/Outlines 7 0 R " + sourceCatalog, outlineObjects.ToArray()) :
            scenario == "page-link" ? PdfPigPackageInspectorTests.Build(action) :
            PdfPigPackageInspectorTests.Build(pageLink, "/Outlines 7 0 R", "<< /Type /Outlines /First 8 0 R /Last 8 0 R /Count 1 >>", "<< /Title (target) /Parent 7 0 R " + action + " >>");
        var targetBytes = scenario == "broken" ? "not a PDF"u8.ToArray() : targetCatalog.Length > 0 ?
            PdfPigPackageInspectorTests.Build(pageLink, targetCatalog, targetObjects ?? []) : Target(scenario, pageLink);
        var additions = new Dictionary<string, byte[]>(StringComparer.Ordinal) { [source] = sourceBytes };
        if (!history && scenario is not ("missing" or "unselected-history")) additions[target] = targetBytes;
        var current = new Capture(app, "0001", additions, readLimits);
        var old = history ? new Capture(app, "0000", new(StringComparer.Ordinal) { [target] = targetBytes }, readLimits) : null;
        var baseline = new HistoryBaselineManifest(app, "0001", old is null ? [] : [new("0000", HistorySourceKind.ImportedExternal, old.SourceId, old.InputDigest, PackageValidationCatalog.UsProfile, HistoryTrustStatus.Unverified)]);
        var packages = new PackageInputSet(current, baseline, old is null ? [] : [old]);
        var lifecycle = await new PackageLifecycleInspector(standards: context).InspectAsync(packages, PackageValidationCatalog.UsProfile);
        var input = new PackageDeliveryInput(packages);
        return new(input, await new PackageFileInspector(standards: context).InspectAsync(input, lifecycle), context, source, target);
    }

    private static byte[] Target(string scenario, string pageLink)
    {
        // Same byte lengths preserve xref offsets while changing exact structural facts.
        var text = System.Text.Encoding.ASCII.GetString(PdfPigPackageInspectorTests.Build(pageLink));
        if (scenario == "count-mismatch") text = text.Replace("/Count 1", "/Count 2", StringComparison.Ordinal);
        if (scenario == "wrong-parent") text = text.Replace("/Parent 2 0 R", "/Parent 1 0 R", StringComparison.Ordinal);
        return System.Text.Encoding.ASCII.GetBytes(text);
    }

    private sealed class Capture : ICapturedPackageInput
    {
        private readonly Dictionary<string, byte[]> _files;
        public Capture(Guid app, string sequence, Dictionary<string, byte[]> additions, PackageReadLimits limits)
        {
            Limits = limits;
            var original = new PackageRegionalInspectionTests.MemoryInput(app, sequence, Fda47AttributeRulesTests.Valid(), PackageValidationCatalog.UsProfile);
            _files = original.Manifest.Files.ToDictionary(file => file.LogicalPath, file => { using var stream = original.OpenRead(file.LogicalPath); using var output = new MemoryStream(); stream.CopyTo(output); return output.ToArray(); }, StringComparer.Ordinal);
            foreach (var file in additions) _files.Add(file.Key, file.Value);
            Manifest = new(app, sequence, _files.Select(file => new PackageInputFile(file.Key, file.Value.Length, Convert.ToHexString(SHA256.HashData(file.Value)).ToLowerInvariant(), Convert.ToHexString(MD5.HashData(file.Value)).ToLowerInvariant())), [], [], []);
        }
        public string SourceId => "fda5102-" + Manifest.SequenceNumber;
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
