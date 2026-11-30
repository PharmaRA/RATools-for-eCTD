using RATools.Domain.PackageValidation;

namespace RATools.Tests.PackageValidation;

public sealed class FdaInvalidLeafPathRuleTests
{
    [Theory]
    [InlineData("m2/%41bad\\name.pdf", CheckStatus.Fail)]
    [InlineData("m2/%7ebad:name.pdf", CheckStatus.Fail)]
    [InlineData("m2/bad<name%5F.pdf", CheckStatus.Fail)]
    [InlineData("m2/bad>name%2d.pdf", CheckStatus.Fail)]
    [InlineData("%41bad name.pdf#%ZZ", CheckStatus.Fail)]
    [InlineData("m2/%30%39%5A%61%7A%2Ebad name.pdf?bad%2F", CheckStatus.Fail)]
    [InlineData("m2/bad%41 name%2F.pdf", CheckStatus.NotEvaluated)]
    [InlineData("m2/bad%3A name.pdf", CheckStatus.NotEvaluated)]
    [InlineData("m2/bad%3F name.pdf", CheckStatus.NotEvaluated)]
    [InlineData("m2/bad%23 name.pdf", CheckStatus.NotEvaluated)]
    [InlineData("m2/bad%20 name.pdf", CheckStatus.NotEvaluated)]
    [InlineData("m2/bad%5C name.pdf", CheckStatus.NotEvaluated)]
    [InlineData("m2/bad%2A name.pdf", CheckStatus.NotEvaluated)]
    [InlineData("m2/bad%00 name.pdf", CheckStatus.NotEvaluated)]
    [InlineData("m2/bad%E4%B8%AD name.pdf", CheckStatus.NotEvaluated)]
    [InlineData("m2/bad%2520 name.pdf", CheckStatus.NotEvaluated)]
    [InlineData("m2/bad name%", CheckStatus.NotEvaluated)]
    [InlineData("m2/bad name%4", CheckStatus.NotEvaluated)]
    [InlineData("m2/bad name%4G", CheckStatus.NotEvaluated)]
    [InlineData("m2/bad name%G4", CheckStatus.NotEvaluated)]
    [InlineData("https://example.invalid/%41bad name.pdf", CheckStatus.NotEvaluated)]
    [InlineData("C:/%41bad name.pdf", CheckStatus.NotEvaluated)]
    [InlineData("/%41bad name.pdf", CheckStatus.NotEvaluated)]
    [InlineData("m2/%41good.pdf#bad name", CheckStatus.NotEvaluated)]
    [InlineData("m2/%41good.pdf?bad|name", CheckStatus.NotEvaluated)]
    [InlineData("m2/%41good.pdf", CheckStatus.NotEvaluated)]
    public async Task UnreservedQualificationDoesNotDecodeOtherEscapesOrSuffix(string href, CheckStatus expected)
    {
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", href, null,
            contentModule: "m2-common-technical-document-summaries");
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1102");
        Assert.Equal(expected, check.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, check.Findings.Count);
        if (expected == CheckStatus.Fail) Assert.Equal(href, Assert.Single(check.Findings).Actual);
    }

    [Fact]
    public async Task UnreservedRegionalDefectRetainsRawValueAndPartialReport()
    {
        const string href = "%41bad name.pdf#page=1";
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null, regionalContentHref: href);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1102");
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal(href, finding.Actual); Assert.Equal("form-leaf", finding.Location.LeafId);
        Assert.Equal("0001/m1/us/us-regional.xml", finding.Location.LogicalPath);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == "FDA47-1102").CheckStatus);
    }

    [Theory]
    [InlineData("valid", "2008-03-09", CheckStatus.NotApplicable)]
    [InlineData("valid", "2008-03-10", CheckStatus.Fail)]
    [InlineData("valid", null, CheckStatus.NotEvaluated)]
    [InlineData("missing-source", "2026-12-01", CheckStatus.NotEvaluated)]
    [InlineData("alias", "2026-12-01", CheckStatus.Fail)]
    public async Task UnreservedPathStillRequiresSourceDateAndLocatedAttribute(string variant, string? date, CheckStatus expected)
    {
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m2/%41bad name.pdf", null, variant, date,
            contentModule: "m2-common-technical-document-summaries");
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1102");
        Assert.Equal(expected, check.Status);
        if (variant == "alias") Assert.Equal("@link:href", Assert.Single(check.Findings).Location.FieldPath);
    }

    [Theory]
    [InlineData("m2/%41bad name.pdf")]
    [InlineData("m2/bad|name%2Epdf#page=1")]
    [InlineData("m2/%7ebad*name.pdf?view=1")]
    public async Task UnreservedEscapesDoNotHideOriginalLocalPathDefects(string href)
    {
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", href, null,
            contentModule: "m2-common-technical-document-summaries");
        var backbone = Assert.Single(result.Lifecycle.XmlInspections.SelectMany(item => item.Backbones),
            item => item.LogicalPath == "0001/index.xml");
        Assert.True(backbone.ReadComplete);
        Assert.Equal(href, Assert.Single(backbone.Leaves).Href);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1102");
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal(href, Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData("m2/bad name.pdf#page=1")]
    [InlineData("m2/bad|name.pdf?view=1")]
    [InlineData("m2/bad:name.pdf?view=1#page=1")]
    public async Task UriSuffixDoesNotHideExplicitLocalPathDefect(string href)
    {
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", href, null,
            contentModule: "m2-common-technical-document-summaries");
        var backbone = Assert.Single(result.Lifecycle.XmlInspections.SelectMany(item => item.Backbones),
            item => item.LogicalPath == "0001/index.xml");
        Assert.True(backbone.ReadComplete);
        Assert.Equal(href, Assert.Single(backbone.Leaves).Href);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1102");
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal(href, Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData("m2/bad\\name.pdf#page=1", CheckStatus.Fail)]
    [InlineData("m2/bad*name.pdf?view=1", CheckStatus.Fail)]
    [InlineData("m2/bad<name.pdf#page=1", CheckStatus.Fail)]
    [InlineData("m2/bad>name.pdf?view=1", CheckStatus.Fail)]
    [InlineData("m2/bad name.pdf#", CheckStatus.Fail)]
    [InlineData("m2/bad name.pdf?", CheckStatus.Fail)]
    [InlineData("m2/bad name.pdf#x?https://example.invalid/a", CheckStatus.Fail)]
    [InlineData("m2/bad name.pdf?q=%ZZ#part", CheckStatus.Fail)]
    [InlineData("bad name.pdf#page=1", CheckStatus.Fail)]
    [InlineData("../0000/m2/bad name.pdf?view=1", CheckStatus.Fail)]
    [InlineData("m2/good.pdf?q=bad\\name|file:other", CheckStatus.NotEvaluated)]
    [InlineData("m2/good.pdf#bad name?other|name", CheckStatus.NotEvaluated)]
    [InlineData("good.pdf?q=scheme:value/part", CheckStatus.NotEvaluated)]
    [InlineData("#bad name.pdf", CheckStatus.NotEvaluated)]
    [InlineData("?bad name.pdf", CheckStatus.NotEvaluated)]
    [InlineData("https://example.invalid/bad name.pdf#part", CheckStatus.NotEvaluated)]
    [InlineData("mailto:bad name@example.invalid?subject=x", CheckStatus.NotEvaluated)]
    [InlineData("C:/bad name.pdf#part", CheckStatus.NotEvaluated)]
    [InlineData("/bad name.pdf#part", CheckStatus.NotEvaluated)]
    [InlineData("//example.invalid/bad name.pdf?view=1", CheckStatus.NotEvaluated)]
    [InlineData("m2/bad%20name.pdf#part", CheckStatus.NotEvaluated)]
    [InlineData("m2/bad%ZZ name.pdf?view=1", CheckStatus.NotEvaluated)]
    public async Task PathAndSuffixDefectsAreNotInterchanged(string href, CheckStatus expected)
    {
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", href, null,
            contentModule: "m2-common-technical-document-summaries");
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1102");
        Assert.Equal(expected, check.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, check.Findings.Count);
        if (expected == CheckStatus.Fail) Assert.Equal(href, check.Findings[0].Actual);
    }

    [Fact]
    public async Task RegionalPathDefectWithFragmentRetainsPartialReportAndLocation()
    {
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null,
            regionalContentHref: "bad name.pdf#page=1");
        var finding = Assert.Single(Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1102").Findings);
        Assert.Equal("0001/m1/us/us-regional.xml", finding.Location.LogicalPath);
        Assert.Equal("form-leaf", finding.Location.LeafId);
        Assert.Equal("bad name.pdf#page=1", finding.Actual);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == "FDA47-1102").CheckStatus);
    }

    [Theory]
    [InlineData("valid", "2008-03-09", CheckStatus.NotApplicable)]
    [InlineData("valid", "2008-03-10", CheckStatus.Fail)]
    [InlineData("valid", null, CheckStatus.NotEvaluated)]
    [InlineData("missing-source", "2026-11-26", CheckStatus.NotEvaluated)]
    [InlineData("budget", "2026-11-26", CheckStatus.NotEvaluated)]
    [InlineData("truncated", "2026-11-26", CheckStatus.NotEvaluated)]
    [InlineData("alias", "2026-11-26", CheckStatus.Fail)]
    public async Task EffectiveSourceDateAndBudgetAreRequired(string variant, string? date, CheckStatus expected)
    {
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m2/bad name.pdf", null, variant, date,
            contentModule: "m2-common-technical-document-summaries");
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1102");
        Assert.Equal(expected, check.Status);
        if (variant == "alias") Assert.Equal("@link:href", Assert.Single(check.Findings).Location.FieldPath);
        if (variant == "budget") Assert.True(result.Files.Checks.Sum(item => item.Findings.Count) <= 2);
    }

    [Fact]
    public async Task XmlCharacterReferenceIsDecodedButNotUriDecoded()
    {
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m2/bad name.pdf", null,
            contentModule: "m2-common-technical-document-summaries", editIndexText: text => text.Replace("m2/bad name.pdf", "m2/bad&#x20;name.pdf", StringComparison.Ordinal));
        Assert.Equal("m2/bad name.pdf", Assert.Single(Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1102").Findings).Actual);
    }

    [Fact]
    public async Task RegionalContentHasItsOwnLocatedDefect()
    {
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null, regionalContentHref: "bad name.pdf");
        var finding = Assert.Single(Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1102").Findings);
        Assert.Equal("0001/m1/us/us-regional.xml", finding.Location.LogicalPath);
        Assert.Equal("form-leaf", finding.Location.LeafId);
    }

    [Theory]
    [InlineData("m2/bad name.pdf", CheckStatus.Fail)]
    [InlineData("m2/bad\\name.pdf", CheckStatus.Fail)]
    [InlineData("m2/bad:name.pdf", CheckStatus.Fail)]
    [InlineData("m2/bad*name.pdf", CheckStatus.Fail)]
    [InlineData("m2/bad<name.pdf", CheckStatus.Fail)]
    [InlineData("m2/bad>name.pdf", CheckStatus.Fail)]
    [InlineData("m2/bad|name.pdf", CheckStatus.Fail)]
    [InlineData("m2/good.pdf", CheckStatus.NotEvaluated)]
    [InlineData("m2/bad%20name.pdf", CheckStatus.NotEvaluated)]
    [InlineData("m2/good.pdf#bad name", CheckStatus.NotEvaluated)]
    [InlineData("m2/good.pdf?bad name", CheckStatus.NotEvaluated)]
    [InlineData("https://example.invalid/bad name.pdf", CheckStatus.NotEvaluated)]
    [InlineData("mailto:bad name@example.invalid", CheckStatus.NotEvaluated)]
    [InlineData("C:/bad name.pdf", CheckStatus.NotEvaluated)]
    [InlineData("/bad name.pdf", CheckStatus.NotEvaluated)]
    [InlineData("//example.invalid/bad name.pdf", CheckStatus.NotEvaluated)]
    [InlineData("m2/bad%2520name.pdf", CheckStatus.NotEvaluated)]
    [InlineData("m2/bad%ZZ name.pdf", CheckStatus.NotEvaluated)]
    [InlineData("m2/good.pdf#bad|name", CheckStatus.NotEvaluated)]
    [InlineData("../0000/m2/bad name.pdf", CheckStatus.Fail)]
    public async Task ExplicitLocalPathDefectsAreDistinctFromUnqualifiedUriSemantics(string href, CheckStatus expected)
    {
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", href, null, contentModule: "m2-common-technical-document-summaries");
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1102");
        Assert.Equal(expected, check.Status);
        if (expected == CheckStatus.Fail)
        {
            var finding = Assert.Single(check.Findings);
            Assert.Equal(href, finding.Actual);
            Assert.Equal(ValidationSeverity.Warning, finding.Severity);
            Assert.Equal("@xlink:href", finding.Location.FieldPath);
            Assert.Equal("0001/index.xml", finding.Location.LogicalPath);
            Assert.Equal("regional", finding.Location.LeafId);
        }
        else Assert.Empty(check.Findings);
    }
}
