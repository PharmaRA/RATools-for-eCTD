using RATools.Domain.PackageValidation;

namespace RATools.Tests.PackageValidation;

public sealed class FdaFileExtensionAdditionalRowsTests
{
    [Theory]
    [InlineData("docx", 3)]
    [InlineData("mp4", 4)]
    [InlineData("html", 2)]
    [InlineData("csv", 4)]
    [InlineData("py", 3)]
    [InlineData("xml", 3)]
    public async Task ExplicitlyExcludedModulesFailWithoutGuessingPermissibleUse(string extension, int module)
    {
        var name = "same." + extension;
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", name, null,
            date: "2025-08-20", contentModule: Heading(module), capturedName: name);
        var index = Assert.Single(Assert.Single(result.Lifecycle.XmlInspections).Backbones, item => item.LogicalPath == "0001/index.xml");
        Assert.True(index.ReadComplete); Assert.Equal(CheckStatus.Pass, index.DtdStatus);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1255");
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal(name, finding.Actual);
        Assert.Contains(Heading(module), finding.Location.NodePath);
        Assert.Equal(ValidationSeverity.Warning, finding.Severity);
    }

    [Theory]
    [InlineData("same.doc", 2)]
    [InlineData("same.docx", 2)]
    [InlineData("same.xml", 4)]
    [InlineData("same.xsl", 5)]
    [InlineData("same.html", 5)]
    [InlineData("same.csv", 5)]
    [InlineData("same.zip", 5)]
    [InlineData("same.py", 5)]
    [InlineData("same.rds", 5)]
    public async Task ListedModuleDoesNotQualifyUseCenterOrSubsection(string name, int module)
    {
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", name, null,
            date: "2025-08-20", contentModule: Heading(module), capturedName: name);
        var index = Assert.Single(Assert.Single(result.Lifecycle.XmlInspections).Backbones, item => item.LogicalPath == "0001/index.xml");
        Assert.True(index.ReadComplete); Assert.Equal(CheckStatus.Pass, index.DtdStatus);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1255");
        Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == "FDA47-1255").CheckStatus);
    }

    [Theory]
    [InlineData("same.MP4", "same.MP4", "valid", "2025-08-20", 5, CheckStatus.Fail)]
    [InlineData("same.%70y", "same.py", "valid", "2025-08-20", 2, CheckStatus.Fail)]
    [InlineData("same.csv#part", "same.csv", "valid", "2025-08-20", 3, CheckStatus.Fail)]
    [InlineData("same.csv?query", "same.csv", "valid", "2025-08-20", 3, CheckStatus.NotEvaluated)]
    [InlineData("same.py", null, "valid", "2025-08-20", 2, CheckStatus.NotEvaluated)]
    [InlineData("same.py", "same.py", "missing-format-source", "2025-08-20", 2, CheckStatus.NotEvaluated)]
    [InlineData("same.py", "same.py", "missing-source", "2025-08-20", 2, CheckStatus.NotEvaluated)]
    [InlineData("same.py", "same.py", "truncated", "2025-08-20", 2, CheckStatus.NotEvaluated)]
    [InlineData("same.py", "same.py", "budget", "2025-08-20", 2, CheckStatus.NotEvaluated)]
    [InlineData("same.py", "same.py", "valid", "2025-08-19", 2, CheckStatus.NotEvaluated)]
    [InlineData("same.py", "same.py", "valid", null, 2, CheckStatus.NotEvaluated)]
    [InlineData("m5/same.py", "m5/same.py", "valid", "2025-08-20", 2, CheckStatus.Fail)]
    [InlineData("m2/same.py", "m2/same.py", "valid", "2025-08-20", 5, CheckStatus.NotEvaluated)]
    [InlineData("same.unknown", "same.unknown", "valid", "2025-08-20", 2, CheckStatus.NotEvaluated)]
    public async Task ModuleExclusionsKeepCaptureDateAndActualXmlModule(string href, string? captured, string variant,
        string? date, int module, CheckStatus expected)
    {
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", href, null, variant, date, Heading(module), captured);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1255");
        Assert.Equal(expected, check.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, check.Findings.Count);
        Assert.Equal(expected, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == "FDA47-1255").CheckStatus);
    }

    [Theory]
    [InlineData("css", 2, CheckStatus.Fail)]
    [InlineData("css", 3, CheckStatus.Fail)]
    [InlineData("css", 4, CheckStatus.Pass)]
    [InlineData("css", 5, CheckStatus.Pass)]
    [InlineData("xsd", 2, CheckStatus.Fail)]
    [InlineData("xsd", 3, CheckStatus.Fail)]
    [InlineData("xsd", 4, CheckStatus.Pass)]
    [InlineData("xsd", 5, CheckStatus.Pass)]
    public async Task CssAndXsdFollowTheirExplicitModuleLocations(string extension, int module, CheckStatus expected)
    {
        var heading = Heading(module); var name = "same." + extension;
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", name, null, date: "2025-08-20", contentModule: heading, capturedName: name);
        var index = Assert.Single(Assert.Single(result.Lifecycle.XmlInspections).Backbones, item => item.LogicalPath == "0001/index.xml");
        Assert.True(index.ReadComplete);
        Assert.Equal(CheckStatus.Pass, index.DtdStatus);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1255");
        Assert.Equal(expected, check.Status);
        if (expected == CheckStatus.Fail)
        {
            var finding = Assert.Single(check.Findings);
            Assert.Equal(ValidationSeverity.Warning, finding.Severity);
            Assert.Contains(heading, finding.Location.NodePath);
            Assert.Equal(name, finding.Actual);
        }
        else Assert.Empty(check.Findings);
        Assert.Equal(expected == CheckStatus.Pass ? CheckStatus.NotEvaluated : expected,
            Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == "FDA47-1255").CheckStatus);
    }

    public static IEnumerable<object[]> Rows()
    {
        foreach (var extension in new[] { "svg", "rmd", "json", "cas", "dat" })
        foreach (var module in new[] { 2, 3, 4, 5 })
            yield return [extension, module, (extension == "svg" ? module >= 3 : module == 5) ? CheckStatus.Pass : CheckStatus.Fail];
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public async Task AdditionalUnconditionalFormatRowsFollowTheActualModule(string extension, int module, CheckStatus expected)
    {
        var heading = Heading(module); var name = "same." + extension;
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", name, null, date: "2025-08-20", contentModule: heading, capturedName: name);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1255");
        Assert.Equal(expected, check.Status);
        if (expected == CheckStatus.Fail)
        {
            var finding = Assert.Single(check.Findings);
            Assert.Equal(ValidationSeverity.Warning, finding.Severity);
            Assert.Contains(heading, finding.Location.NodePath);
            Assert.Equal(name, finding.Actual);
            Assert.Contains(finding.Location.Files!, file => file.LogicalPath == "0001/" + name);
        }
        else Assert.Empty(check.Findings);
        var coverage = Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == "FDA47-1255");
        Assert.Equal(expected == CheckStatus.Pass ? CheckStatus.NotEvaluated : expected, coverage.CheckStatus);
    }

    [Theory]
    [InlineData("same.CSS", "same.CSS", "valid", "2025-08-20", 2, CheckStatus.Fail)]
    [InlineData("same.XSD", "same.XSD", "valid", "2025-08-20", 5, CheckStatus.Pass)]
    [InlineData("same.%63ss", "same.css", "valid", "2025-08-20", 3, CheckStatus.Fail)]
    [InlineData("same.xsd#part", "same.xsd", "valid", "2025-08-20", 3, CheckStatus.Fail)]
    [InlineData("same.css?query", "same.css", "valid", "2025-08-20", 3, CheckStatus.NotEvaluated)]
    [InlineData("same.xsd", null, "valid", "2025-08-20", 3, CheckStatus.NotEvaluated)]
    [InlineData("same.css", "same.css", "missing-format-source", "2025-08-20", 3, CheckStatus.NotEvaluated)]
    [InlineData("same.xsd", "same.xsd", "missing-source", "2025-08-20", 3, CheckStatus.NotEvaluated)]
    [InlineData("same.css", "same.css", "truncated", "2025-08-20", 3, CheckStatus.NotEvaluated)]
    [InlineData("same.xsd", "same.xsd", "budget", "2025-08-20", 3, CheckStatus.NotEvaluated)]
    [InlineData("same.css", "same.css", "valid", "2025-08-19", 3, CheckStatus.NotEvaluated)]
    [InlineData("same.xsd", "same.xsd", "valid", null, 3, CheckStatus.NotEvaluated)]
    [InlineData("m4/same.css", "m4/same.css", "valid", "2025-08-20", 3, CheckStatus.Fail)]
    [InlineData("m3/same.xsd", "m3/same.xsd", "valid", "2025-08-20", 4, CheckStatus.Pass)]
    [InlineData("same.xsl", "same.xsl", "valid", "2025-08-20", 4, CheckStatus.NotEvaluated)]
    [InlineData("same.xml", "same.xml", "valid", "2025-08-20", 4, CheckStatus.NotEvaluated)]
    [InlineData("same.htm", "same.htm", "valid", "2025-08-20", 5, CheckStatus.NotEvaluated)]
    [InlineData("same.gif", "same.gif", "valid", "2025-08-20", 2, CheckStatus.NotEvaluated)]
    [InlineData("same.JSON", "same.JSON", "valid", "2025-08-20", 3, CheckStatus.Fail)]
    [InlineData("same.%6ason", "same.json", "valid", "2025-08-20", 3, CheckStatus.Fail)]
    [InlineData("same.json#part", "same.json", "valid", "2025-08-20", 3, CheckStatus.Fail)]
    [InlineData("same.json?query", "same.json", "valid", "2025-08-20", 3, CheckStatus.NotEvaluated)]
    [InlineData("same.json", null, "valid", "2025-08-20", 3, CheckStatus.NotEvaluated)]
    [InlineData("same.json", "same.json", "missing-format-source", "2025-08-20", 3, CheckStatus.NotEvaluated)]
    [InlineData("same.json", "same.json", "missing-source", "2025-08-20", 3, CheckStatus.NotEvaluated)]
    [InlineData("same.json", "same.json", "truncated", "2025-08-20", 3, CheckStatus.NotEvaluated)]
    [InlineData("same.json", "same.json", "budget", "2025-08-20", 3, CheckStatus.NotEvaluated)]
    [InlineData("same.json", "same.json", "valid", "2025-08-19", 3, CheckStatus.NotEvaluated)]
    [InlineData("same.json", "same.json", "valid", null, 3, CheckStatus.NotEvaluated)]
    [InlineData("m5/same.json", "m5/same.json", "valid", "2025-08-20", 3, CheckStatus.Fail)]
    [InlineData("m2/same.json", "m2/same.json", "valid", "2025-08-20", 5, CheckStatus.Pass)]
    [InlineData("same.docx", "same.docx", "valid", "2025-08-20", 2, CheckStatus.NotEvaluated)]
    [InlineData("same.csv", "same.csv", "valid", "2025-08-20", 5, CheckStatus.NotEvaluated)]
    [InlineData("same.zip", "same.zip", "valid", "2025-08-20", 5, CheckStatus.NotEvaluated)]
    [InlineData("same.svg", "same.svg", "valid", "2025-08-20", 3, CheckStatus.Pass)]
    public async Task NewRowsRetainBindingAndUnqualifiedPolicyBoundaries(string href, string? captured, string variant, string? date, int module, CheckStatus expected)
    {
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", href, null, variant, date, Heading(module), captured);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1255");
        Assert.Equal(expected, check.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, check.Findings.Count);
        if (variant == "budget") Assert.True(result.Files.Checks.Sum(item => item.Findings.Count) <= 2);
        // A permitted row is not proof of full regulatory coverage or of an SVG archive copy.
        Assert.Equal(expected == CheckStatus.Pass ? CheckStatus.NotEvaluated : expected,
            Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == "FDA47-1255").CheckStatus);
    }

    private static string Heading(int module) => module switch
    {
        2 => "m2-common-technical-document-summaries", 3 => "m3-quality",
        4 => "m4-nonclinical-study-reports", 5 => "m5-clinical-study-reports", _ => throw new ArgumentOutOfRangeException(nameof(module))
    };
}
