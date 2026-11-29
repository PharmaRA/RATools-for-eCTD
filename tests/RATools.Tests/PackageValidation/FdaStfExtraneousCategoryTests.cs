using System.Xml.Linq;
using RATools.Application.PackageValidation;
using RATools.Application.Standards;
using RATools.Domain.PackageValidation;
using RATools.Infrastructure.Persistence.InMemory;

namespace RATools.Tests.PackageValidation;

public sealed class FdaStfExtraneousCategoryTests
{
    [Theory]
    [InlineData("valid", CheckStatus.Fail)]
    [InlineData("ID-no-raw", CheckStatus.NotEvaluated)]
    [InlineData("operation-no-raw", CheckStatus.NotEvaluated)]
    [InlineData("href-no-raw", CheckStatus.NotEvaluated)]
    [InlineData("href-normalized", CheckStatus.NotEvaluated)]
    [InlineData("leaf-location", CheckStatus.NotEvaluated)]
    [InlineData("ID-normalized", CheckStatus.NotEvaluated)]
    [InlineData("operation-normalized", CheckStatus.NotEvaluated)]
    [InlineData("ID-default", CheckStatus.NotEvaluated)]
    [InlineData("operation-default", CheckStatus.NotEvaluated)]
    [InlineData("href-default", CheckStatus.NotEvaluated)]
    [InlineData("ID-duplicate", CheckStatus.NotEvaluated)]
    [InlineData("operation-duplicate", CheckStatus.NotEvaluated)]
    [InlineData("href-duplicate", CheckStatus.NotEvaluated)]
    [InlineData("ID-duplicate-default", CheckStatus.NotEvaluated)]
    [InlineData("operation-duplicate-default", CheckStatus.NotEvaluated)]
    [InlineData("href-duplicate-default", CheckStatus.NotEvaluated)]
    [InlineData("ID-other-namespace", CheckStatus.Fail)]
    [InlineData("operation-other-namespace", CheckStatus.Fail)]
    [InlineData("href-other-namespace", CheckStatus.Fail)]
    [InlineData("href-prefix", CheckStatus.Fail)]
    [InlineData("leaf-path", CheckStatus.NotEvaluated)]
    [InlineData("leaf-parent", CheckStatus.NotEvaluated)]
    [InlineData("leaf-id", CheckStatus.NotEvaluated)]
    [InlineData("element-path", CheckStatus.NotEvaluated)]
    [InlineData("duplicate-leaf", CheckStatus.NotEvaluated)]
    [InlineData("duplicate-element", CheckStatus.NotEvaluated)]
    public async Task CompletePlacementSetNeedsOriginalOwnerEvidence(string scenario, CheckStatus expected)
    {
        var check = await InspectOwnerEvidence(scenario);
        Assert.Equal(expected, check.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, check.Findings.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KnownOwnerCannotReplaceCompletenessOfOtherOwners(bool knownFirst)
    {
        var check = await InspectOwnerEvidence(knownFirst ? "independent-first" : "independent-last");
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData(-1, CheckStatus.NotEvaluated)]
    [InlineData(0, CheckStatus.Fail)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task CompleteOwnerSetHonorsExactWorkBudget(int offset, CheckStatus expected)
    {
        var check = await InspectOwnerEvidence("valid", workOffset: offset);
        Assert.Equal(expected, check.Status);
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task QualifiedOriginalOwnerHonorsFindingAllowance(int remaining, CheckStatus expected)
    {
        var check = await InspectOwnerEvidence("valid", remaining);
        Assert.Equal(expected, check.Status);
        Assert.Equal(remaining, check.Findings.Count);
    }

    [Theory]
    [InlineData("controlled", "species")]
    [InlineData("controlled", "route-of-admin")]
    [InlineData("single", "type-of-control")]
    [InlineData("long-term", "route-of-admin")]
    [InlineData("other", "species")]
    public async Task KnownExtraneousCategoryUsesActualSectionNotPhysicalDirectory(string section, string name)
    {
        var result = await Inspect(section, Category(name));
        var check = Check(result);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal("0001/m4/study/stf-a.xml", finding.Location.LogicalPath);
        Assert.Equal("@name", finding.Location.FieldPath);
        Assert.Equal(name, finding.Actual);
        Assert.Equal(ValidationSeverity.Info, finding.Severity);
        Assert.Null(finding.Location.LeafId);
        Assert.True(finding.Location.Line > 0);
    }

    [Theory]
    [InlineData("single", "species", "ich", CheckStatus.Pass)]
    [InlineData("repeat", "route-of-admin", "ich", CheckStatus.Pass)]
    [InlineData("long-term", "species", "ich", CheckStatus.Pass)]
    [InlineData("controlled", "type-of-control", "ich", CheckStatus.Pass)]
    [InlineData("repeat", "duration", "us", CheckStatus.Pass)]
    [InlineData("long-term", "duration", "us", CheckStatus.Pass)]
    [InlineData("controlled", "duration", "us", CheckStatus.NotEvaluated)]
    [InlineData("controlled", "species", "us", CheckStatus.NotEvaluated)]
    [InlineData("controlled", "custom", "ich", CheckStatus.NotEvaluated)]
    public async Task AllowedAndUnqualifiedCategoriesRemainDistinct(string section, string name, string realm, CheckStatus expected)
    {
        var result = await Inspect(section, Category(name, realm));
        Assert.Equal(expected, Check(result).Status);
        Assert.Empty(Check(result).Findings);
    }

    [Fact]
    public async Task SharedStfUsesUnionOfAllQualifiedSectionsIncludingExtensions()
    {
        var result = await Inspect("controlled", Category("species") + Category("route-of-admin") + Category("type-of-control"),
            afterIndex: index =>
            {
                var leaf = new XElement(index.Descendants("leaf").Single(item => (string?)item.Attribute("ID") == "stf"));
                leaf.SetAttributeValue("ID", "nonclinical");
                index.Root!.Element("m5-clinical-study-reports")!.AddBeforeSelf(new XElement("m4-nonclinical-study-reports",
                    new XElement("m4-2-study-reports", new XElement("m4-2-3-toxicology", new XElement("m4-2-3-1-single-dose-toxicity",
                        new XElement("node-extension", new XAttribute("ID", "ext"), new XElement("title", "Study"), leaf))))));
            });
        var target = Assert.Single(result.Lifecycle.XmlInspections);
        Assert.Equal(CheckStatus.Pass, Assert.Single(target.Backbones, document => document.Kind == BackboneKind.Ich).DtdStatus);
        Assert.Equal(CheckStatus.Pass, Check(result).Status);
        Assert.Empty(Check(result).Findings);
    }

    [Theory]
    [InlineData("unreferenced")]
    [InlineData("wrong-position")]
    [InlineData("missing-stf")]
    [InlineData("truncated-stf")]
    [InlineData("missing-spec")]
    public async Task IncompletePlacementOrEvidenceCannotProveExtraneousCategory(string variant)
    {
        var result = await Inspect("controlled", Category("species"), variant);
        Assert.Equal(CheckStatus.NotEvaluated, Check(result).Status);
        Assert.Empty(Check(result).Findings);
    }

    [Theory]
    [InlineData("?unknown")]
    [InlineData("#unknown")]
    public async Task UnresolvedAdditionalReferenceCannotEstablishCompleteAllowedSet(string suffix)
    {
        var result = await Inspect("controlled", Category("species"), afterIndex: index =>
        {
            var original = index.Descendants("leaf").Single(item => (string?)item.Attribute("ID") == "stf");
            var unresolved = new XElement(original);
            unresolved.SetAttributeValue("ID", "query");
            unresolved.SetAttributeValue(XName.Get("href", "http://www.w3c.org/1999/xlink"), "m4/study/stf-a.xml" + suffix);
            original.AddAfterSelf(unresolved);
        });
        AssertIndexValid(result);
        Assert.Equal(CheckStatus.NotEvaluated, Check(result).Status);
        Assert.Empty(Check(result).Findings);
    }

    [Fact]
    public async Task UncertainPathDoesNotSuppressAnotherStfsKnownFailure()
    {
        var result = await Inspect("controlled", Category("species"), afterIndex: index =>
        {
            var original = index.Descendants("leaf").Single(item => (string?)item.Attribute("ID") == "stf");
            var uncertain = new XElement(original);
            uncertain.SetAttributeValue("ID", "uncertain-a");
            uncertain.SetAttributeValue(XName.Get("href", "http://www.w3c.org/1999/xlink"), "m4/study/stf-a.xml?unknown");
            var other = new XElement(original);
            other.SetAttributeValue("ID", "certain-b");
            other.SetAttributeValue(XName.Get("href", "http://www.w3c.org/1999/xlink"), "m4/study/stf-b.xml");
            original.AddAfterSelf(uncertain, other);
        }, afterSource: root => File.Copy(Path.Combine(root, "0001/m4/study/stf-a.xml"), Path.Combine(root, "0001/m4/study/stf-b.xml")));
        AssertIndexValid(result);
        Assert.Equal(CheckStatus.Fail, Check(result).Status);
        Assert.Equal("0001/m4/study/stf-b.xml", Assert.Single(Check(result).Findings).Location.LogicalPath);
    }

    [Fact]
    public async Task UnresolvableContentReferenceMakesThePlacementSetUnknown()
    {
        var result = await Inspect("controlled", Category("species"), afterIndex: index =>
        {
            var original = index.Descendants("leaf").Single(item => (string?)item.Attribute("ID") == "stf");
            var other = new XElement(original);
            other.SetAttributeValue("ID", "unresolved");
            other.SetAttributeValue(XName.Get("href", "http://www.w3c.org/1999/xlink"), "m4/%ZZ.xml");
            original.AddAfterSelf(other);
        });
        AssertIndexValid(result);
        Assert.Equal(CheckStatus.NotEvaluated, Check(result).Status);
        Assert.Empty(Check(result).Findings);
    }

    [Fact]
    public async Task HeadingFailureSurvivesUnresolvedStfPlacements()
    {
        var result = await Inspect("controlled", Category("species"), afterIndex: index =>
        {
            index.Root!.Element("m5-clinical-study-reports")!.SetAttributeValue("manufacturer", "Acme");
            index.Descendants("leaf").Single(item => (string?)item.Attribute("ID") == "stf")
                .SetAttributeValue(XName.Get("href", "http://www.w3c.org/1999/xlink"), "m4/study/stf-a.xml?unknown");
        });
        Assert.Equal(CheckStatus.Fail, Check(result).Status);
        var finding = Assert.Single(Check(result).Findings);
        Assert.Equal("0001/index.xml", finding.Location.LogicalPath);
        Assert.Equal("@manufacturer", finding.Location.FieldPath);
    }

    [Fact]
    public async Task HistoricalNonclinicalPlacementDoesNotExpandTargetAllowedSet()
    {
        var result = await Inspect("controlled", Category("species"), "history-extraneous", afterSource: root =>
        {
            var path = Path.Combine(root, "0000/index.xml");
            var index = XDocument.Load(path);
            foreach (var leaf in index.Descendants("leaf"))
            { leaf.SetAttributeValue("checksum", new string('0', 32)); leaf.SetAttributeValue("checksum-type", "md5"); }
            var stf = new XElement("leaf", new XAttribute("ID", "historical-stf"), new XAttribute("operation", "new"),
                new XAttribute("checksum", new string('0', 32)), new XAttribute("checksum-type", "md5"),
                new XAttribute(XName.Get("href", "http://www.w3c.org/1999/xlink"), "m4/study/stf-a.xml"), new XElement("title", "Study"));
            index.Root!.Add(new XElement("m4-nonclinical-study-reports", new XElement("m4-2-study-reports",
                new XElement("m4-2-3-toxicology", new XElement("m4-2-3-1-single-dose-toxicity", stf)))));
            index.Save(path);
            var oldStf = Path.Combine(root, "0000/m4/study/stf-a.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(oldStf)!);
            File.Copy(Path.Combine(root, "0001/m4/study/stf-a.xml"), oldStf);
        });
        var historical = Assert.Single(result.Lifecycle.XmlInspections, xml => xml.InputDigest != result.Lifecycle.InputDigest);
        Assert.Equal(CheckStatus.Pass, Assert.Single(historical.Backbones, document => document.Kind == BackboneKind.Ich).DtdStatus);
        var old = Assert.Single(historical.StudyTaggingFiles.Documents);
        Assert.True(old.ReadComplete);
        Assert.Equal(CheckStatus.Pass, old.DtdStatus);
        AssertIndexValid(result);
        Assert.Equal(CheckStatus.Fail, Check(result).Status);
        Assert.Equal("0001/m4/study/stf-a.xml", Assert.Single(Check(result).Findings).Location.LogicalPath);
    }

    [Theory]
    [InlineData(1, CheckStatus.Fail)]
    [InlineData(0, CheckStatus.NotEvaluated)]
    public async Task RemainingBudgetIsAppliedByThisRule(int remaining, CheckStatus expected)
    {
        var result = await Inspect("controlled", Category("species") + Category("route-of-admin"));
        Assert.Equal(2, Check(result).Findings.Count);
        var snapshot = await new StandardsSnapshotService(new InMemoryStandardsSnapshotStore(), new FdaEctd322StandardsProfileProvider()).CaptureAsync("us-fda-ectd-3.2.2");
        var context = PackageStandardsContext.FromSnapshot(snapshot, selectionDate: new(2026, 11, 20));
        var check = FdaStfExtraneousCategoryRule.Inspect(new ObservationInput(result.Lifecycle.InputDigest),
            Assert.Single(result.Lifecycle.XmlInspections), context, context.Catalog.Rules["FDA47-1368"], remaining, default);
        Assert.Equal(expected, check.Status);
        Assert.Equal(remaining, check.Findings.Count);
        if (remaining > 0) Assert.Equal("species", Assert.Single(check.Findings).Actual);
    }

    [Fact]
    public async Task KnownFailureSurvivesUnrelatedUnreadStfAndUnknownRealm()
    {
        var result = await Inspect("controlled", Category("species") + Category("custom", "us"), afterSource: root =>
            File.WriteAllText(Path.Combine(root, "0001/m4/study/stf-z.xml"), "<!DOCTYPE ectd:study SYSTEM '../../util/dtd/ich-stf-v2-2.dtd'><ectd:study"));
        Assert.Equal(CheckStatus.Fail, Check(result).Status);
        Assert.Equal("species", Assert.Single(Check(result).Findings).Actual);
    }

    [Fact]
    public async Task DtdDefaultNamespaceSupportsTheSameCategoryDecision()
    {
        var result = await Inspect("controlled", Category("species"), "default-namespace");
        Assert.True(Assert.Single(Assert.Single(result.Lifecycle.XmlInspections).StudyTaggingFiles.Documents).Elements[0].Attributes["xmlns:ectd"].IsDefault);
        Assert.Equal(CheckStatus.Fail, Check(result).Status);
    }

    [Theory]
    [InlineData("missing-source", "2026-11-20", CheckStatus.NotEvaluated)]
    [InlineData("valid", null, CheckStatus.NotEvaluated)]
    [InlineData("valid", "2008-03-09", CheckStatus.NotApplicable)]
    [InlineData("budget", "2026-11-20", CheckStatus.NotEvaluated)]
    public async Task SourceDateAndBudgetRemainBound(string variant, string? date, CheckStatus expected)
    {
        var result = await Inspect("controlled", Category("species"), variant, date);
        Assert.Equal(expected, Check(result).Status);
        if (variant == "budget") Assert.True(result.Files.Checks.Sum(check => check.Findings.Count) <= 2);
    }

    private static string Category(string name, string realm = "ich") => "<category name='" + name + "' info-type='" + realm + "'>value</category>";
    private static async Task<RuleCheckResult> InspectOwnerEvidence(string scenario, int remaining = 10, int? workOffset = null)
    {
        var result = await Inspect("controlled", Category("species"));
        var original = Assert.Single(result.Lifecycle.XmlInspections);
        var index = Assert.Single(original.Backbones, item => item.Kind == BackboneKind.Ich);
        var owner = Assert.Single(index.Leaves, item => item.Id == "stf");
        var element = Assert.Single(index.Elements, item => item.NodePath == owner.NodePath);
        var independent = scenario.StartsWith("independent-", StringComparison.Ordinal);
        var key = independent ? "operation" : scenario.Split('-')[0];
        var attributes = element.Attributes.Values.Select(attribute => attribute.LocalName != key ? attribute :
            independent ? attribute with { ExplicitValue = null } :
            scenario.EndsWith("-no-raw", StringComparison.Ordinal) ? attribute with { ExplicitValue = null } :
            scenario.EndsWith("-normalized", StringComparison.Ordinal) ? attribute with { ExplicitValue = " " + attribute.Value + " " } :
            scenario == "href-prefix" ? attribute with { Name = "alias:href" } :
            scenario.EndsWith("-default", StringComparison.Ordinal) && !scenario.Contains("duplicate", StringComparison.Ordinal)
                ? attribute with { IsDefault = true } : attribute).ToList();
        if (scenario.Contains("-duplicate", StringComparison.Ordinal) || scenario.EndsWith("-other-namespace", StringComparison.Ordinal))
        {
            var source = attributes.Single(attribute => attribute.LocalName == key);
            attributes.Add(source with { Name = "other:" + key,
                NamespaceUri = scenario.EndsWith("-other-namespace", StringComparison.Ordinal) ? "urn:other" : source.NamespaceUri,
                IsDefault = scenario.EndsWith("-default", StringComparison.Ordinal) });
        }
        var changed = new ParsedXmlElement(element.NodePath, element.ParentPath, element.Name, element.LocalName, element.NamespaceUri,
            attributes, element.Children, element.Text, scenario == "element-path" ? element.Location with { NodePath = "/different" } : element.Location);
        var leaves = index.Leaves.Select(leaf => leaf != owner ? leaf : scenario switch
        {
            "leaf-location" => leaf with { Location = leaf.Location with { LeafId = "different" } },
            "leaf-path" => leaf with { Location = leaf.Location with { NodePath = "/different" } },
            "leaf-parent" => leaf with { ParentNodePath = "/different" },
            "leaf-id" => leaf with { Id = "different", Location = leaf.Location with { LeafId = "different" } },
            _ => leaf
        }).ToList();
        var elements = index.Elements.Select(item => item == element ? changed : item).ToList();
        if (scenario == "duplicate-leaf") leaves.Add(owner);
        if (scenario == "duplicate-element") elements.Add(changed);
        if (independent)
        {
            var node = owner.NodePath + "-independent";
            var known = owner with { NodePath = node, Id = "independent", Location = owner.Location with { NodePath = node, LeafId = "independent" } };
            if (scenario == "independent-first") leaves.Insert(0, known); else leaves.Add(known);
            elements.Add(new(node, element.ParentPath, element.Name, element.LocalName, element.NamespaceUri,
                element.Attributes.Values.Select(attribute => attribute.LocalName == "ID" && attribute.NamespaceUri.Length == 0
                    ? attribute with { Value = "independent", ExplicitValue = "independent" } : attribute), [], element.Text, element.Location with { NodePath = node }));
            var parent = elements.Single(item => item.NodePath == element.ParentPath);
            elements[elements.IndexOf(parent)] = new(parent.NodePath, parent.ParentPath, parent.Name, parent.LocalName, parent.NamespaceUri,
                parent.Attributes.Values, [.. parent.Children, node], parent.Text, parent.Location);
        }
        var boundIndex = new ParsedBackbone(index.LogicalPath, index.ProfileSnapshotId, index.Kind, index.ReadComplete, index.DtdStatus,
            index.DocumentTypeName, index.SystemIdentifier, index.PublicIdentifier,
            elements, index.Nodes, leaves,
            index.IdIndex.Values.SelectMany(items => items), index.ResolvedAssets, index.ProcessingInstructions, index.PartialProcessingInstructions);
        var xml = new PackageXmlInspection(original.InputDigest, original.ProfileSnapshotId, original.AssetManifestDigest, original.LimitsDigest,
            original.Backbones.Select(item => item == index ? boundIndex : item), original.Checks, original.RulesDigest, original.StudyTaggingFiles);
        var snapshot = await new StandardsSnapshotService(new InMemoryStandardsSnapshotStore(), new FdaEctd322StandardsProfileProvider()).CaptureAsync("us-fda-ectd-3.2.2");
        var context = PackageStandardsContext.FromSnapshot(snapshot, selectionDate: new(2026, 11, 20));
        var limits = workOffset is null ? new PackageReadLimits() : new PackageReadLimits
            { MaxXmlNodes = elements.Count + leaves.Count * 2 + attributes.Count + workOffset.Value };
        return FdaStfExtraneousCategoryRule.Inspect(new ObservationInput(xml.InputDigest, limits), xml, context, context.Catalog.Rules["FDA47-1368"], remaining, default);
    }

    private static RuleCheckResult Check(PackageDeliveryInspection result) => Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1368");
    private static void AssertIndexValid(PackageDeliveryInspection result) => Assert.Equal(CheckStatus.Pass,
        Assert.Single(Assert.Single(result.Lifecycle.XmlInspections, xml => xml.InputDigest == result.Lifecycle.InputDigest).Backbones,
            document => document.Kind == BackboneKind.Ich).DtdStatus);
    private static Task<PackageDeliveryInspection> Inspect(string section, string categories, string variant = "valid", string? date = "2026-11-20",
        Action<XDocument>? afterIndex = null, Action<string>? afterSource = null) =>
        FdaStfRequiredCategoryTests.Inspect(section, categories, variant, date, afterIndex, afterSource);

    private sealed class ObservationInput(string digest, PackageReadLimits? limits = null) : ICapturedPackageInput
    {
        public string SourceId => "extraneous-category-observations";
        public PackageSourceKind SourceKind => PackageSourceKind.Directory;
        public PackageInputManifest Manifest { get; } = new(Guid.NewGuid(), "0001", [], [], [], []);
        public string? ArchiveSha256 => null;
        public string InputDigest => digest;
        public PackageReadLimits Limits { get; } = limits ?? new();
        public Stream OpenRead(string logicalPath) => throw new InvalidOperationException("No content reread expected.");
        public Task VerifyUnchangedAsync(CancellationToken cancellationToken = default) => throw new InvalidOperationException("Rule uses bound facts only.");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
