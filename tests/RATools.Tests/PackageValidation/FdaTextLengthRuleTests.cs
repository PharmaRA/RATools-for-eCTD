using System.Xml.Linq;
using RATools.Domain.PackageValidation;

namespace RATools.Tests.PackageValidation;

public sealed class FdaTextLengthRuleTests
{
    [Theory]
    [InlineData("title", "é")]
    [InlineData("keywords", "é")]
    [InlineData("title", "ÿ")]
    [InlineData("keywords", "ÿ")]
    [InlineData("title", "\u00c0")]
    [InlineData("keywords", "\u00d6")]
    [InlineData("title", "\u00d8")]
    [InlineData("keywords", "\u00f6")]
    [InlineData("title", "\u00f8")]
    [InlineData("keywords", "Æßø")]
    [InlineData("title", "A文가あアé")]
    [InlineData("keywords", "A文가あアé")]
    public async Task Latin1LettersOverlengthUsesEqualCharacterCounts(string field, string pattern)
    {
        var value = string.Concat(Enumerable.Repeat(pattern, 513))[..513];
        Assert.Equal(513, value.Length);
        Assert.Equal(513, value.EnumerateRunes().Count());
        Assert.Equal(513, new System.Globalization.StringInfo(value).LengthInTextElements);
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null, editIndex: xml =>
        {
            var leaf = xml.Descendants("leaf").Single();
            if (field == "title") leaf.Element("title")!.Value = value;
            else leaf.SetAttributeValue("keywords", value);
        });
        var index = Assert.Single(Assert.Single(result.Lifecycle.XmlInspections).Backbones, item => item.LogicalPath == "0001/index.xml");
        Assert.True(index.ReadComplete);
        Assert.Equal(value, field == "title" ? Assert.Single(index.Elements, item => item.LocalName == "title").Text :
            Assert.Single(index.Elements, item => item.LocalName == "leaf").Attributes["keywords"].ExplicitValue);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500");
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal(field == "title" ? "title" : "@keywords", Assert.Single(check.Findings).Location.FieldPath);
    }

    [Theory]
    [InlineData("title", 512, false, CheckStatus.NotEvaluated)]
    [InlineData("title", 513, false, CheckStatus.Fail)]
    [InlineData("keywords", 512, false, CheckStatus.NotEvaluated)]
    [InlineData("keywords", 513, false, CheckStatus.Fail)]
    [InlineData("title", 512, true, CheckStatus.NotEvaluated)]
    [InlineData("title", 513, true, CheckStatus.Fail)]
    [InlineData("keywords", 512, true, CheckStatus.NotEvaluated)]
    [InlineData("keywords", 513, true, CheckStatus.Fail)]
    public async Task Latin1BoundaryKeepsRegionalLocationAndEntityValue(string field, int length, bool regional, CheckStatus expected)
    {
        var value = new string('\u00e9', length);
        Assert.Equal(length * 2, System.Text.Encoding.UTF8.GetByteCount(value));
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null,
            editIndex: regional ? null : xml =>
            {
                var leaf = xml.Descendants("leaf").Single();
                if (field == "title") leaf.Element("title")!.Value = value; else leaf.SetAttributeValue("keywords", value);
            },
            editIndexText: regional ? null : xml => xml.Replace(value, string.Concat(Enumerable.Repeat("&#xE9;", length)), StringComparison.Ordinal),
            editRegional: regional ? xml => xml.Descendants("form").First().Add(new XElement("leaf", new XAttribute("ID", "latin1-content"),
                new XAttribute("operation", "new"), field == "keywords" ? new XAttribute("keywords", value) : null,
                new XElement("title", field == "title" ? value : "Short"))) : null);
        var path = regional ? "0001/m1/us/us-regional.xml" : "0001/index.xml";
        var document = Assert.Single(Assert.Single(result.Lifecycle.XmlInspections).Backbones, item => item.LogicalPath == path);
        Assert.True(document.ReadComplete);
        Assert.Equal(value, field == "title" ? Assert.Single(document.Elements, item => item.LocalName == "title").Text :
            Assert.Single(document.Elements, item => item.LocalName == "leaf").Attributes["keywords"].ExplicitValue);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500");
        Assert.Equal(expected, check.Status); Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, check.Findings.Count);
        if (check.Findings.Count > 0)
        {
            var finding = Assert.Single(check.Findings);
            Assert.Equal(path, finding.Location.LogicalPath); Assert.Equal(ValidationSeverity.Info, finding.Severity);
            Assert.Equal(field == "title" ? "title" : "@keywords", finding.Location.FieldPath);
        }
        Assert.NotEqual(CheckStatus.Pass, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == "FDA47-1500").CheckStatus);
    }

    [Theory]
    [InlineData("\u00bf")]
    [InlineData("\u00d7")]
    [InlineData("\u00f7")]
    [InlineData("\u0100")]
    [InlineData("\u0301")]
    [InlineData("\u00a0")]
    [InlineData("\u00ad")]
    [InlineData("\u200d")]
    public async Task Latin1DoesNotNormalizeOrBorrowUnsupportedSuffixCounts(string suffix)
    {
        var value = new string('\u00e9', 513) + suffix;
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null, editIndex: xml =>
        {
            var leaf = xml.Descendants("leaf").Single(); leaf.Element("title")!.Value = value; leaf.SetAttributeValue("keywords", value);
        });
        var index = Assert.Single(Assert.Single(result.Lifecycle.XmlInspections).Backbones, item => item.LogicalPath == "0001/index.xml");
        Assert.True(index.ReadComplete);
        Assert.Equal(value, Assert.Single(index.Elements, item => item.LocalName == "title").Text);
        Assert.Equal(value, Assert.Single(index.Elements, item => item.LocalName == "leaf").Attributes["keywords"].ExplicitValue);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500").Status);
    }

    [Theory]
    [InlineData(512, CheckStatus.NotEvaluated)]
    [InlineData(513, CheckStatus.Fail)]
    public async Task Latin1TruncatedTitleUsesOnlyRetainedText(int length, CheckStatus expected)
    {
        var value = new string('\u00ff', length);
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null,
            editIndex: xml => xml.Descendants("leaf").Single().Element("title")!.Value = value,
            editIndexText: xml => xml[..(xml.IndexOf(value, StringComparison.Ordinal) + value.Length)] + "<");
        var index = Assert.Single(Assert.Single(result.Lifecycle.XmlInspections).Backbones, item => item.LogicalPath == "0001/index.xml");
        Assert.False(index.ReadComplete); Assert.Equal(value, Assert.Single(index.Elements, item => item.LocalName == "title").Text);
        Assert.Equal(expected, Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500").Status);
    }

    [Theory]
    [InlineData("valid", "2013-04-29", CheckStatus.NotApplicable)]
    [InlineData("valid", "2013-04-30", CheckStatus.Fail)]
    [InlineData("valid", null, CheckStatus.NotEvaluated)]
    [InlineData("missing-source", "2026-12-01", CheckStatus.NotEvaluated)]
    [InlineData("missing-ich-spec", "2026-12-01", CheckStatus.NotEvaluated)]
    public async Task Latin1StillRequiresArchivedSourcesAndExplicitDate(string variant, string? date, CheckStatus expected)
    {
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null, variant, date,
            editIndex: xml => xml.Descendants("leaf").Single().Element("title")!.Value = new string('\u00c0', 513));
        Assert.Equal(expected, Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500").Status);
    }

    [Theory]
    [InlineData("title", "あ")]
    [InlineData("keywords", "あ")]
    [InlineData("title", "ア")]
    [InlineData("keywords", "ア")]
    [InlineData("title", "\u3041")]
    [InlineData("keywords", "\u3096")]
    [InlineData("title", "\u30a1")]
    [InlineData("keywords", "\u30fa")]
    [InlineData("title", "A文가あがァヴ")]
    [InlineData("keywords", "A文가あがァヴ")]
    public async Task KanaLettersOverlengthUsesEqualCharacterCounts(string field, string pattern)
    {
        var value = string.Concat(Enumerable.Repeat(pattern, 513))[..513];
        Assert.Equal(513, value.Length);
        Assert.Equal(513, value.EnumerateRunes().Count());
        Assert.Equal(513, new System.Globalization.StringInfo(value).LengthInTextElements);
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null, editIndex: xml =>
        {
            var leaf = xml.Descendants("leaf").Single();
            if (field == "title") leaf.Element("title")!.Value = value;
            else leaf.SetAttributeValue("keywords", value);
        });
        var index = Assert.Single(Assert.Single(result.Lifecycle.XmlInspections).Backbones, item => item.LogicalPath == "0001/index.xml");
        Assert.True(index.ReadComplete);
        Assert.Equal(value, field == "title" ? Assert.Single(index.Elements, item => item.LocalName == "title").Text :
            Assert.Single(index.Elements, item => item.LocalName == "leaf").Attributes["keywords"].ExplicitValue);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500");
        Assert.Equal(CheckStatus.Fail, check.Status);
        Assert.Equal(field == "title" ? "title" : "@keywords", Assert.Single(check.Findings).Location.FieldPath);
    }

    [Theory]
    [InlineData("title", 512, false, CheckStatus.NotEvaluated)]
    [InlineData("title", 513, false, CheckStatus.Fail)]
    [InlineData("keywords", 512, false, CheckStatus.NotEvaluated)]
    [InlineData("keywords", 513, false, CheckStatus.Fail)]
    [InlineData("title", 512, true, CheckStatus.NotEvaluated)]
    [InlineData("title", 513, true, CheckStatus.Fail)]
    [InlineData("keywords", 512, true, CheckStatus.NotEvaluated)]
    [InlineData("keywords", 513, true, CheckStatus.Fail)]
    public async Task KanaBoundaryKeepsRegionalLocationAndEntityValue(string field, int length, bool regional, CheckStatus expected)
    {
        var value = new string('\u30f4', length);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(value) > 1024);
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null,
            editIndex: regional ? null : xml =>
            {
                var leaf = xml.Descendants("leaf").Single();
                if (field == "title") leaf.Element("title")!.Value = value;
                else leaf.SetAttributeValue("keywords", value);
            },
            editIndexText: regional ? null : xml => xml.Replace(value, string.Concat(Enumerable.Repeat("&#x30F4;", length)), StringComparison.Ordinal),
            editRegional: regional ? xml => xml.Descendants("form").First().Add(new XElement("leaf", new XAttribute("ID", "kana-content"),
                new XAttribute("operation", "new"), field == "keywords" ? new XAttribute("keywords", value) : null,
                new XElement("title", field == "title" ? value : "Short"))) : null);
        var path = regional ? "0001/m1/us/us-regional.xml" : "0001/index.xml";
        var document = Assert.Single(Assert.Single(result.Lifecycle.XmlInspections).Backbones, item => item.LogicalPath == path);
        Assert.True(document.ReadComplete);
        Assert.Equal(value, field == "title" ? Assert.Single(document.Elements, item => item.LocalName == "title").Text :
            Assert.Single(document.Elements, item => item.LocalName == "leaf").Attributes["keywords"].ExplicitValue);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500");
        Assert.Equal(expected, check.Status); Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, check.Findings.Count);
        if (check.Findings.Count > 0)
        {
            var finding = Assert.Single(check.Findings);
            Assert.Equal(path, finding.Location.LogicalPath);
            Assert.Equal(field == "title" ? "title" : "@keywords", finding.Location.FieldPath);
            Assert.Equal(ValidationSeverity.Info, finding.Severity);
        }
        Assert.NotEqual(CheckStatus.Pass, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == "FDA47-1500").CheckStatus);
    }

    [Theory]
    [InlineData("\u3040")]
    [InlineData("\u3097")]
    [InlineData("\u3099")]
    [InlineData("\u309a")]
    [InlineData("\u309b")]
    [InlineData("\u309d")]
    [InlineData("\u30a0")]
    [InlineData("\u30fb")]
    [InlineData("\u30fc")]
    [InlineData("\uff71")]
    [InlineData("\u200d")]
    [InlineData("\U0001b000")]
    public async Task KanaDoesNotNormalizeOrBorrowUnsupportedSuffixCounts(string suffix)
    {
        var value = new string('\u304b', 513) + suffix;
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null, editIndex: xml =>
        {
            var leaf = xml.Descendants("leaf").Single();
            leaf.Element("title")!.Value = value; leaf.SetAttributeValue("keywords", value);
        });
        var index = Assert.Single(Assert.Single(result.Lifecycle.XmlInspections).Backbones, item => item.LogicalPath == "0001/index.xml");
        Assert.True(index.ReadComplete);
        Assert.Equal(value, Assert.Single(index.Elements, item => item.LocalName == "title").Text);
        Assert.Equal(value, Assert.Single(index.Elements, item => item.LocalName == "leaf").Attributes["keywords"].ExplicitValue);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500");
        Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData(512, CheckStatus.NotEvaluated)]
    [InlineData(513, CheckStatus.Fail)]
    public async Task KanaTruncatedTitleUsesOnlyRetainedText(int length, CheckStatus expected)
    {
        var value = new string('\u304c', length);
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null,
            editIndex: xml => xml.Descendants("leaf").Single().Element("title")!.Value = value,
            editIndexText: xml => xml[..(xml.IndexOf(value, StringComparison.Ordinal) + value.Length)] + "<");
        var index = Assert.Single(Assert.Single(result.Lifecycle.XmlInspections).Backbones, item => item.LogicalPath == "0001/index.xml");
        Assert.False(index.ReadComplete);
        Assert.Equal(value, Assert.Single(index.Elements, item => item.LocalName == "title").Text);
        Assert.Equal(expected, Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500").Status);
    }

    [Theory]
    [InlineData("valid", "2013-04-29", CheckStatus.NotApplicable)]
    [InlineData("valid", "2013-04-30", CheckStatus.Fail)]
    [InlineData("valid", null, CheckStatus.NotEvaluated)]
    [InlineData("missing-source", "2026-12-01", CheckStatus.NotEvaluated)]
    [InlineData("missing-ich-spec", "2026-12-01", CheckStatus.NotEvaluated)]
    public async Task KanaStillRequiresArchivedSourcesAndExplicitDate(string variant, string? date, CheckStatus expected)
    {
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null, variant, date,
            editIndex: xml => xml.Descendants("leaf").Single().Element("title")!.Value = new string('\u30a2', 513));
        Assert.Equal(expected, Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500").Status);
    }

    [Theory]
    [InlineData("title", "\uac00")]
    [InlineData("keywords", "\uac00")]
    [InlineData("title", "\ud7a3")]
    [InlineData("keywords", "\ud7a3")]
    [InlineData("title", "A文\uac00\uac01\ud7a3")]
    [InlineData("keywords", "A文\uac00\uac01\ud7a3")]
    public async Task PrecomposedHangulOverlengthUsesEqualCharacterCounts(string field, string pattern)
    {
        var value = string.Concat(Enumerable.Repeat(pattern, 513))[..513];
        Assert.Equal(513, value.Length);
        Assert.Equal(513, value.EnumerateRunes().Count());
        Assert.Equal(513, new System.Globalization.StringInfo(value).LengthInTextElements);
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null, editIndex: xml =>
        {
            var leaf = xml.Descendants("leaf").Single();
            if (field == "title") leaf.Element("title")!.Value = value;
            else leaf.SetAttributeValue("keywords", value);
        });
        var index = Assert.Single(Assert.Single(result.Lifecycle.XmlInspections).Backbones, item => item.LogicalPath == "0001/index.xml");
        Assert.True(index.ReadComplete);
        Assert.Equal(value, field == "title" ? Assert.Single(index.Elements, item => item.LocalName == "title").Text :
            Assert.Single(index.Elements, item => item.LocalName == "leaf").Attributes["keywords"].ExplicitValue);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500");
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal(field == "title" ? "title" : "@keywords", finding.Location.FieldPath);
        Assert.Equal("0001/index.xml", finding.Location.LogicalPath);
        Assert.Equal(ValidationSeverity.Info, finding.Severity);
    }

    [Theory]
    [InlineData("title", 512, false, CheckStatus.NotEvaluated)]
    [InlineData("title", 513, false, CheckStatus.Fail)]
    [InlineData("keywords", 512, false, CheckStatus.NotEvaluated)]
    [InlineData("keywords", 513, false, CheckStatus.Fail)]
    [InlineData("title", 512, true, CheckStatus.NotEvaluated)]
    [InlineData("title", 513, true, CheckStatus.Fail)]
    [InlineData("keywords", 512, true, CheckStatus.NotEvaluated)]
    [InlineData("keywords", 513, true, CheckStatus.Fail)]
    public async Task HangulBoundaryKeepsRegionalLocationAndEntityValue(string field, int length, bool regional, CheckStatus expected)
    {
        var value = new string('\uac01', length);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(value) > 1024);
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null,
            editIndex: regional ? null : xml =>
            {
                var leaf = xml.Descendants("leaf").Single();
                if (field == "title") leaf.Element("title")!.Value = value;
                else leaf.SetAttributeValue("keywords", value);
            },
            editIndexText: regional ? null : xml => xml.Replace(value, string.Concat(Enumerable.Repeat("&#xAC01;", length)), StringComparison.Ordinal),
            editRegional: regional ? xml => xml.Descendants("form").First().Add(new XElement("leaf", new XAttribute("ID", "hangul-content"),
                new XAttribute("operation", "new"), field == "keywords" ? new XAttribute("keywords", value) : null,
                new XElement("title", field == "title" ? value : "Short"))) : null);
        var path = regional ? "0001/m1/us/us-regional.xml" : "0001/index.xml";
        var document = Assert.Single(Assert.Single(result.Lifecycle.XmlInspections).Backbones, item => item.LogicalPath == path);
        Assert.True(document.ReadComplete);
        Assert.Equal(value, field == "title" ? Assert.Single(document.Elements, item => item.LocalName == "title").Text :
            Assert.Single(document.Elements, item => item.LocalName == "leaf").Attributes["keywords"].ExplicitValue);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500");
        Assert.Equal(expected, check.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, check.Findings.Count);
        if (check.Findings.Count > 0)
        {
            var finding = Assert.Single(check.Findings);
            Assert.Equal(path, finding.Location.LogicalPath);
            Assert.Equal(field == "title" ? "title" : "@keywords", finding.Location.FieldPath);
            Assert.Equal("513 characters (printable ASCII, qualified Latin-1 letters, basic CJK, precomposed Hangul or qualified Kana letters)", finding.Actual);
        }
        Assert.NotEqual(CheckStatus.Pass, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == "FDA47-1500").CheckStatus);
    }

    [Theory]
    [InlineData("\uabff")]
    [InlineData("\ud7a4")]
    [InlineData("\u1100\u1161")]
    [InlineData("\u11a8")]
    [InlineData("\ua960")]
    [InlineData("\ud7b0")]
    [InlineData("\u0301")]
    [InlineData("\ufe0f")]
    [InlineData("\u200d")]
    [InlineData("\U00020000")]
    public async Task HangulDoesNotNormalizeOrBorrowUnsupportedSuffixCounts(string suffix)
    {
        var value = new string('\uac00', 513) + suffix;
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null, editIndex: xml =>
        {
            var leaf = xml.Descendants("leaf").Single();
            leaf.Element("title")!.Value = value;
            leaf.SetAttributeValue("keywords", value);
        });
        var index = Assert.Single(Assert.Single(result.Lifecycle.XmlInspections).Backbones, item => item.LogicalPath == "0001/index.xml");
        Assert.True(index.ReadComplete);
        Assert.Equal(value, Assert.Single(index.Elements, item => item.LocalName == "title").Text);
        Assert.Equal(value, Assert.Single(index.Elements, item => item.LocalName == "leaf").Attributes["keywords"].ExplicitValue);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500");
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData(512, CheckStatus.NotEvaluated)]
    [InlineData(513, CheckStatus.Fail)]
    public async Task HangulTruncatedTitleUsesOnlyRetainedText(int length, CheckStatus expected)
    {
        var value = new string('\ud7a3', length);
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null,
            editIndex: xml => xml.Descendants("leaf").Single().Element("title")!.Value = value,
            editIndexText: xml => xml[..(xml.IndexOf(value, StringComparison.Ordinal) + value.Length)] + "<");
        var index = Assert.Single(Assert.Single(result.Lifecycle.XmlInspections).Backbones, item => item.LogicalPath == "0001/index.xml");
        Assert.False(index.ReadComplete);
        Assert.Equal(value, Assert.Single(index.Elements, item => item.LocalName == "title").Text);
        Assert.Equal(expected, Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500").Status);
    }

    [Theory]
    [InlineData("\u4dff", CheckStatus.NotEvaluated)]
    [InlineData("\u4e00", CheckStatus.Fail)]
    [InlineData("\u9fff", CheckStatus.Fail)]
    [InlineData("\ua000", CheckStatus.NotEvaluated)]
    [InlineData("\u0301", CheckStatus.NotEvaluated)]
    [InlineData("\U00020000", CheckStatus.NotEvaluated)]
    [InlineData("\U0001f600", CheckStatus.NotEvaluated)]
    [InlineData("\u200d", CheckStatus.NotEvaluated)]
    [InlineData("\ufe0f", CheckStatus.NotEvaluated)]
    [InlineData("\U000e0100", CheckStatus.NotEvaluated)]
    [InlineData("\t", CheckStatus.NotEvaluated)]
    public async Task UnsupportedCharactersDoNotBorrowTheBasicCjkCount(string suffix, CheckStatus expected)
    {
        var value = new string('文', 512) + suffix;
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null, editIndex: xml =>
        {
            var leaf = xml.Descendants("leaf").Single();
            leaf.Element("title")!.Value = value;
            leaf.SetAttributeValue("keywords", value);
        });
        var index = Assert.Single(Assert.Single(result.Lifecycle.XmlInspections).Backbones, item => item.LogicalPath == "0001/index.xml");
        Assert.True(index.ReadComplete);
        Assert.Equal(value, Assert.Single(index.Elements, item => item.LocalName == "title").Text);
        Assert.Equal(value, Assert.Single(index.Elements, item => item.LocalName == "leaf").Attributes["keywords"].ExplicitValue);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500");
        Assert.Equal(expected, check.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 2 : 0, check.Findings.Count);
    }

    [Theory]
    [InlineData(512, false, CheckStatus.NotEvaluated)]
    [InlineData(513, false, CheckStatus.Fail)]
    [InlineData(512, true, CheckStatus.NotEvaluated)]
    [InlineData(513, true, CheckStatus.Fail)]
    public async Task BasicCjkRetainedTextIsIndependentOfTruncationAndXmlEncoding(int length, bool entities, CheckStatus expected)
    {
        var value = new string('文', length);
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null,
            editIndex: xml => xml.Descendants("leaf").Single().Element("title")!.Value = value,
            editIndexText: xml => entities ? xml.Replace(value, string.Concat(Enumerable.Repeat("&#x6587;", length)), StringComparison.Ordinal) :
                xml[..(xml.IndexOf(value, StringComparison.Ordinal) + value.Length)] + "<");
        var index = Assert.Single(Assert.Single(result.Lifecycle.XmlInspections).Backbones, item => item.LogicalPath == "0001/index.xml");
        Assert.Equal(entities, index.ReadComplete);
        Assert.Equal(value, Assert.Single(index.Elements, item => item.LocalName == "title").Text);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500");
        Assert.Equal(expected, check.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, check.Findings.Count);
    }

    [Theory]
    [InlineData("title", 512, CheckStatus.NotEvaluated)]
    [InlineData("title", 513, CheckStatus.Fail)]
    [InlineData("keywords", 512, CheckStatus.NotEvaluated)]
    [InlineData("keywords", 513, CheckStatus.Fail)]
    public async Task RegionalBasicCjkValuesRetainTheirOwnLocation(string field, int length, CheckStatus expected)
    {
        var value = new string('文', length);
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null,
            editRegional: xml => xml.Descendants("form").First().Add(new XElement("leaf", new XAttribute("ID", "regional-content"),
                new XAttribute("operation", "new"), field == "keywords" ? new XAttribute("keywords", value) : null,
                new XElement("title", field == "title" ? value : "Short"))));
        var regional = Assert.Single(Assert.Single(result.Lifecycle.XmlInspections).Backbones, item => item.LogicalPath == "0001/m1/us/us-regional.xml");
        Assert.Equal(value, field == "title" ? Assert.Single(regional.Elements, item => item.LocalName == "title").Text :
            Assert.Single(regional.Elements, item => item.LocalName == "leaf").Attributes["keywords"].ExplicitValue);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500");
        Assert.Equal(expected, check.Status);
        if (expected == CheckStatus.Fail)
        {
            var finding = Assert.Single(check.Findings);
            Assert.Equal("0001/m1/us/us-regional.xml", finding.Location.LogicalPath);
            Assert.Equal("regional-content", finding.Location.LeafId);
            Assert.Equal(field == "title" ? "title" : "@keywords", finding.Location.FieldPath);
        }
        else Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("title", 512, false, CheckStatus.NotEvaluated)]
    [InlineData("title", 513, false, CheckStatus.Fail)]
    [InlineData("keywords", 512, false, CheckStatus.NotEvaluated)]
    [InlineData("keywords", 513, false, CheckStatus.Fail)]
    [InlineData("title", 512, true, CheckStatus.NotEvaluated)]
    [InlineData("title", 513, true, CheckStatus.Fail)]
    [InlineData("keywords", 512, true, CheckStatus.NotEvaluated)]
    [InlineData("keywords", 513, true, CheckStatus.Fail)]
    public async Task BasicCjkAndAsciiUseTheCharacterBoundaryNotUtf8Bytes(string field, int length, bool mixed, CheckStatus expected)
    {
        var value = mixed ? new string('文', length - 1) + "A" : new string('文', length);
        Assert.Equal(length, value.EnumerateRunes().Count());
        Assert.Equal(length, new System.Globalization.StringInfo(value).LengthInTextElements);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(value) > 1024);
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null, editIndex: xml =>
        {
            var leaf = xml.Descendants("leaf").Single();
            if (field == "title") leaf.Element("title")!.Value = value;
            else leaf.SetAttributeValue("keywords", value);
        });
        var index = Assert.Single(Assert.Single(result.Lifecycle.XmlInspections).Backbones, item => item.LogicalPath == "0001/index.xml");
        Assert.True(index.ReadComplete);
        Assert.Equal(value, field == "title" ? Assert.Single(index.Elements, item => item.LocalName == "title").Text :
            Assert.Single(index.Elements, item => item.LocalName == "leaf").Attributes["keywords"].ExplicitValue);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500");
        Assert.Equal(expected, check.Status);
        if (expected == CheckStatus.Fail)
        {
            var finding = Assert.Single(check.Findings);
            Assert.Equal(field == "title" ? "title" : "@keywords", finding.Location.FieldPath);
            Assert.Equal("513 characters (printable ASCII, qualified Latin-1 letters, basic CJK, precomposed Hangul or qualified Kana letters)", finding.Actual);
        }
        else Assert.Empty(check.Findings);
        Assert.NotEqual(CheckStatus.Pass, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == "FDA47-1500").CheckStatus);
    }

    [Theory]
    [InlineData(512, CheckStatus.NotEvaluated)]
    [InlineData(513, CheckStatus.Fail)]
    public async Task UnclosedTitleUsesOnlyTheActuallyRetainedText(int length, CheckStatus expected)
    {
        var value = new string('A', length);
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null,
            editIndex: xml => xml.Descendants("leaf").Single().Element("title")!.Value = value,
            editIndexText: xml => xml[..(xml.IndexOf(value, StringComparison.Ordinal) + value.Length)] + "<");
        var index = Assert.Single(Assert.Single(result.Lifecycle.XmlInspections).Backbones, item => item.LogicalPath == "0001/index.xml");
        Assert.False(index.ReadComplete);
        Assert.Equal(value, Assert.Single(index.Elements, item => item.LocalName == "title").Text);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500");
        Assert.Equal(expected, check.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, check.Findings.Count);
    }

    [Theory]
    [InlineData("basic-cjk", CheckStatus.Fail)]
    [InlineData("combining", CheckStatus.NotEvaluated)]
    [InlineData("tab", CheckStatus.NotEvaluated)]
    [InlineData("ascii-space", CheckStatus.Fail)]
    [InlineData("xml-entity", CheckStatus.Fail)]
    [InlineData("nested-title", CheckStatus.NotEvaluated)]
    [InlineData("duplicate-title", CheckStatus.NotEvaluated)]
    [InlineData("foreign-title", CheckStatus.NotEvaluated)]
    [InlineData("extension-title", CheckStatus.NotEvaluated)]
    [InlineData("keywords-unsplit", CheckStatus.Fail)]
    [InlineData("foreign-keywords", CheckStatus.NotEvaluated)]
    [InlineData("after-root-truncation", CheckStatus.Fail)]
    [InlineData("after-root-short", CheckStatus.NotEvaluated)]
    public async Task ExactTextBoundariesAreNotTrimmedOrGuessed(string scenario, CheckStatus expected)
    {
        var text = scenario switch
        {
            "basic-cjk" => new string('文', 513), "combining" => string.Concat(Enumerable.Repeat("e\u0301", 300)),
            "tab" => new string('A', 512) + "\t", "ascii-space" => new string('A', 512) + " ",
            "after-root-short" => new string('A', 512), _ => new string('A', 513)
        };
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null, editIndex: xml =>
        {
            var leaf = xml.Descendants("leaf").Single(); var title = leaf.Element("title")!;
            if (scenario == "keywords-unsplit") leaf.SetAttributeValue("keywords", string.Join(' ', Enumerable.Repeat("word", 110)));
            else if (scenario == "foreign-keywords") leaf.SetAttributeValue(XName.Get("keywords", "urn:other"), text);
            else if (scenario == "extension-title") xml.Root!.Add(new XElement("m2-common-technical-document-summaries",
                new XElement("m2-5-clinical-overview", new XElement("node-extension", new XElement("title", text)))));
            else
            {
                title.Value = text;
                if (scenario == "nested-title") title.Add(new XElement("span", "nested"));
                if (scenario == "duplicate-title") leaf.Add(new XElement("title", text));
                if (scenario == "foreign-title") title.Name = XName.Get("title", "urn:other");
            }
        }, editIndexText: scenario == "xml-entity" ? xml => xml.Replace(new string('A', 513), string.Concat(Enumerable.Repeat("&#65;", 513)), StringComparison.Ordinal) :
            scenario.StartsWith("after-root", StringComparison.Ordinal) ? xml => xml + "<broken" : null);
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500");
        Assert.Equal(expected, check.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, check.Findings.Count);
        Assert.NotEqual(CheckStatus.Pass, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == "FDA47-1500").CheckStatus);
    }

    [Theory]
    [InlineData("valid", "2013-04-29", CheckStatus.NotApplicable)]
    [InlineData("valid", "2013-04-30", CheckStatus.Fail)]
    [InlineData("valid", null, CheckStatus.NotEvaluated)]
    [InlineData("missing-source", "2026-11-26", CheckStatus.NotEvaluated)]
    [InlineData("missing-ich-spec", "2026-11-26", CheckStatus.NotEvaluated)]
    [InlineData("budget", "2026-11-26", CheckStatus.NotEvaluated)]
    [InlineData("unread", "2026-11-26", CheckStatus.Fail)]
    public async Task SourceDateAndSharedFindingBudgetRemainRequired(string variant, string? date, CheckStatus expected)
    {
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null, variant, date,
            editIndex: xml => xml.Descendants("leaf").Single().Element("title")!.Value = new string('A', 513));
        Assert.Equal(expected, Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500").Status);
        if (variant == "budget") Assert.True(result.Files.Checks.Sum(item => item.Findings.Count) <= 2);
    }

    [Fact]
    public async Task RegionalLeafTitleIsLocatedWithoutBorrowingTheIndexTitle()
    {
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null,
            editRegional: xml => xml.Descendants("form").First().Add(new XElement("leaf", new XAttribute("ID", "regional-content"),
                new XAttribute("operation", "new"), new XElement("title", new string('A', 513)))));
        var finding = Assert.Single(Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500").Findings);
        Assert.Equal("0001/m1/us/us-regional.xml", finding.Location.LogicalPath);
        Assert.Equal("regional-content", finding.Location.LeafId);
    }

    [Theory]
    [InlineData("title", 512, CheckStatus.NotEvaluated)]
    [InlineData("title", 513, CheckStatus.Fail)]
    [InlineData("keywords", 512, CheckStatus.NotEvaluated)]
    [InlineData("keywords", 513, CheckStatus.Fail)]
    public async Task PrintableAsciiLengthIsNotAByteLimitOrAWholeRulePass(string field, int length, CheckStatus expected)
    {
        var value = new string('A', length);
        var result = await FdaExtraneousLeafPathRulesTests.Inspect("new", "m1/us/us-regional.xml", null, editIndex: xml =>
        {
            var leaf = xml.Descendants("leaf").Single();
            if (field == "title") leaf.Element("title")!.Value = value;
            else leaf.SetAttributeValue("keywords", value);
        });
        var check = Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1500");
        Assert.Equal(expected, check.Status);
        if (expected == CheckStatus.Fail)
        {
            var finding = Assert.Single(check.Findings);
            Assert.Equal(ValidationSeverity.Info, finding.Severity);
            Assert.Equal(field == "title" ? "title" : "@keywords", finding.Location.FieldPath);
            Assert.Equal("0001/index.xml", finding.Location.LogicalPath);
            Assert.Equal("regional", finding.Location.LeafId);
            Assert.Equal("513 characters (printable ASCII, qualified Latin-1 letters, basic CJK, precomposed Hangul or qualified Kana letters)", finding.Actual);
        }
        else Assert.Empty(check.Findings);
    }
}
