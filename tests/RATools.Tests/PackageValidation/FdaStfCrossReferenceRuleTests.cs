using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using RATools.Application.PackageValidation;
using RATools.Application.Standards;
using RATools.Domain.PackageValidation;
using RATools.Domain.Standards;
using RATools.Infrastructure.PackageValidation;
using RATools.Infrastructure.Persistence.InMemory;

namespace RATools.Tests.PackageValidation;

public sealed class FdaStfCrossReferenceRuleTests
{
    [Theory]
    [InlineData("source-recovered")]
    [InlineData("source-recovered-alias")]
    [InlineData("source-recovered-unknown")]
    [InlineData("source-recovered-target")]
    public async Task RecoveredSourceCannotReferenceAnotherActualStf(string scenario)
    {
        var fixture = await Fixture(scenario); var xml = Assert.Single(fixture.Lifecycle.XmlInspections);
        var recovered = Assert.Single(xml.StudyTaggingFiles.RegionalMisclassificationCandidates,
            document => document.LogicalPath == "0001/m4/study/stf-a.xml");
        Assert.True(recovered.ReadComplete); Assert.Equal(CheckStatus.Pass, recovered.DtdStatus);
        Assert.Contains("stf-dtd", recovered.ResolvedAssets);
        Assert.Contains(recovered.Elements, element => element.LocalName == "doc-content");
        Assert.DoesNotContain(PackageStfBindingReader.Read(fixture.Packages, fixture.Lifecycle, fixture.Context, default).Documents,
            document => document.Document.LogicalPath == recovered.LogicalPath);
        var check = Inspect(fixture);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal(recovered.LogicalPath, finding.Location.LogicalPath);
        Assert.Equal("0001/m4/study/b.xml", finding.Actual);
    }

    [Theory]
    [InlineData("source-recovered-unknown-first", CheckStatus.Fail)]
    [InlineData("source-recovered-nested", CheckStatus.Fail)]
    [InlineData("source-recovered-target-tail", CheckStatus.Fail)]
    [InlineData("source-recovered-tail", CheckStatus.NotEvaluated)]
    [InlineData("source-recovered-self", CheckStatus.NotEvaluated)]
    [InlineData("source-recovered-missing-leaf", CheckStatus.NotEvaluated)]
    [InlineData("source-recovered-query", CheckStatus.NotEvaluated)]
    [InlineData("source-recovered-direct", CheckStatus.NotEvaluated)]
    [InlineData("source-recovered-history", CheckStatus.NotEvaluated)]
    [InlineData("source-recovered-ordinary", CheckStatus.NotEvaluated)]
    public async Task RecoveredSourceKeepsExplicitCurrentReferenceScope(string scenario, CheckStatus expected)
    {
        var fixture = await Fixture(scenario);
        var recovered = Assert.Single(Assert.Single(fixture.Lifecycle.XmlInspections).StudyTaggingFiles.RegionalMisclassificationCandidates,
            document => document.LogicalPath.EndsWith("stf-a.xml", StringComparison.Ordinal));
        Assert.Equal(scenario != "source-recovered-tail", recovered.ReadComplete);
        var check = Inspect(fixture);
        Assert.Equal(expected, check.Status); Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, check.Findings.Count);
        if (expected == CheckStatus.Fail) Assert.Equal("0001/m4/study/b.xml", Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData("capture")]
    [InlineData("root-name")]
    [InlineData("root-namespace")]
    [InlineData("root-path")]
    [InlineData("root-node")]
    [InlineData("no-dtd")]
    [InlineData("duplicate-element")]
    [InlineData("regional-complete")]
    [InlineData("regional-pass")]
    [InlineData("regional-kind")]
    [InlineData("regional-profile")]
    [InlineData("no-regional")]
    [InlineData("duplicate-regional")]
    [InlineData("duplicate-candidate")]
    [InlineData("cross-collection")]
    [InlineData("xml-rules")]
    [InlineData("xml-assets")]
    [InlineData("xml-limits")]
    [InlineData("xml-duplicate")]
    [InlineData("lifecycle-rules")]
    [InlineData("lifecycle-assets")]
    public async Task RecoveredSourceStillRequiresIndependentRecoveryIdentity(string scenario)
    {
        var fixture = AlterRecovery(await Fixture("source-recovered"), scenario);
        var check = Inspect(fixture);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("source-unread")]
    [InlineData("source-dtd")]
    [InlineData("source-location")]
    [InlineData("source-disconnected")]
    [InlineData("source-duplicate-child")]
    [InlineData("source-default-href")]
    [InlineData("source-raw-href")]
    [InlineData("source-duplicate-href")]
    [InlineData("index-unread")]
    [InlineData("index-dtd")]
    [InlineData("index-pin")]
    [InlineData("index-doctype")]
    [InlineData("index-root")]
    [InlineData("index-disconnected")]
    [InlineData("leaf-location")]
    [InlineData("leaf-parent")]
    [InlineData("leaf-default-href")]
    [InlineData("leaf-raw-href")]
    public async Task RecoveredSourceRequiresCompleteOriginalStructureAndLeaf(string scenario)
    {
        var fixture = AlterRecoveredSource(await Fixture("source-recovered"), scenario);
        var check = Inspect(fixture);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("source-recovered-unknown", "source-raw-unknown-href")]
    [InlineData("source-recovered-unknown-first", "source-raw-unknown-href")]
    public async Task RecoveredSourceUnknownReferenceDoesNotHideQualifiedReference(string scenario, string mutation)
    {
        var fixture = AlterRecoveredSource(await Fixture(scenario), mutation);
        var check = Inspect(fixture);
        Assert.Equal(CheckStatus.Fail, check.Status); Assert.Equal("0001/m4/study/b.xml", Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task RecoveredSourceKeepsFindingAllowance(int remaining, CheckStatus expected)
    {
        var fixture = await Fixture("source-recovered");
        var check = FdaStfCrossReferenceRule.Inspect(fixture.Packages, fixture.Lifecycle, fixture.Context, remaining, default)!;
        Assert.Equal(expected, check.Status); Assert.Equal(remaining, check.Findings.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveredSourceCancellationRetainsPendingOrKnownFailure(bool afterFailure)
    {
        var fixture = await Fixture("source-recovered"); using var cancellation = new CancellationTokenSource();
        RuleCheckResult? retained = null;
        Assert.ThrowsAny<OperationCanceledException>(() => FdaStfCrossReferenceRule.Inspect(fixture.Packages, fixture.Lifecycle,
            fixture.Context, 1, cancellation.Token, result => { retained = result; if (!afterFailure || result.Status == CheckStatus.Fail) cancellation.Cancel(); }));
        Assert.Equal(afterFailure ? CheckStatus.Fail : CheckStatus.NotEvaluated, retained!.Status);
    }

    [Theory]
    [InlineData("valid", "2008-03-09", CheckStatus.NotApplicable)]
    [InlineData("valid", "2008-03-10", CheckStatus.Fail)]
    [InlineData("valid", null, CheckStatus.NotEvaluated)]
    [InlineData("missing-source", "2026-12-01", CheckStatus.NotEvaluated)]
    public async Task RecoveredSourceKeepsArchivedSourceAndDate(string variant, string? date, CheckStatus expected)
    {
        var fixture = await Fixture("source-recovered", variant, date);
        Assert.Equal(expected, Inspect(fixture).Status);
    }

    [Fact]
    public async Task RecoveredSourceUsesOneBoundedFrozenWorkAllowance()
    {
        var fixture = await Fixture("source-recovered"); var xml = Assert.Single(fixture.Lifecycle.XmlInspections);
        var capture = (Capture)fixture.Packages.Target;
        RuleCheckResult WithBudget(int work)
        {
            capture.Limits = new() { MaxXmlNodes = work };
            var changed = new PackageXmlInspection(xml.InputDigest, xml.ProfileSnapshotId, xml.AssetManifestDigest, capture.Limits.Digest(),
                xml.Backbones, xml.Checks, xml.RulesDigest, xml.StudyTaggingFiles);
            var lifecycle = new PackageLifecycleInspection(fixture.Packages, fixture.Lifecycle.ProfileSnapshotId, [changed],
                fixture.Lifecycle.Events, fixture.Lifecycle.States, fixture.Lifecycle.Checks, fixture.Context.Catalog.Digest, fixture.Context.Assets.Digest);
            return FdaStfCrossReferenceRule.Inspect(fixture.Packages, lifecycle, fixture.Context, 1, default)!;
        }
        var lower = 1; var upper = 16384;
        Assert.Equal(CheckStatus.NotEvaluated, WithBudget(lower).Status); Assert.Equal(CheckStatus.Fail, WithBudget(upper).Status);
        while (upper - lower > 1) { var middle = (lower + upper) / 2; if (WithBudget(middle).Status == CheckStatus.Fail) upper = middle; else lower = middle; }
        Assert.Empty(WithBudget(lower).Findings); Assert.Single(WithBudget(upper).Findings);
    }

    private static FixtureData AlterRecoveredSource(FixtureData fixture, string scenario)
    {
        var xml = Assert.Single(fixture.Lifecycle.XmlInspections);
        var recovered = Assert.Single(xml.StudyTaggingFiles.RegionalMisclassificationCandidates);
        var sourceElements = recovered.Elements.Select(element => new ParsedXmlElement(element.NodePath,
            scenario == "source-disconnected" && element.LocalName == "doc-content" ? "/missing" : element.ParentPath,
            element.Name, element.LocalName, element.NamespaceUri,
            ChangedAttributes(element, "source"), scenario == "source-duplicate-child" && element.Children.Count > 0
                ? element.Children.Concat([element.Children[0]]) : element.Children, element.Text,
            scenario == "source-location" && element.LocalName == "doc-content" ? element.Location with { NodePath = "/other" } : element.Location)).ToArray();
        var changedSource = new ParsedStudyTaggingFile(recovered.LogicalPath, recovered.CapturedSha256, scenario != "source-unread",
            scenario == "source-dtd" ? CheckStatus.Fail : recovered.DtdStatus, recovered.SystemIdentifier, sourceElements,
            recovered.ProcessingInstructions, recovered.ResolvedAssets);
        var index = Assert.Single(xml.Backbones, document => document.Kind == BackboneKind.Ich);
        var indexElements = index.Elements.Select(element => new ParsedXmlElement(element.NodePath,
            scenario == "index-disconnected" && element.Attribute("ID") == "b" ? "/missing" : element.ParentPath,
            scenario == "index-root" && element.ParentPath is null ? "other" : element.Name, element.LocalName, element.NamespaceUri,
            ChangedAttributes(element, element.Attribute("ID") == "b" ? "leaf" : "none"), element.Children, element.Text, element.Location)).ToArray();
        var changedIndex = new ParsedBackbone(index.LogicalPath, index.ProfileSnapshotId, index.Kind, scenario != "index-unread",
            scenario == "index-dtd" ? CheckStatus.Fail : index.DtdStatus, scenario == "index-doctype" ? "other" : index.DocumentTypeName,
            index.SystemIdentifier, index.PublicIdentifier, indexElements, index.Nodes, index.Leaves.Select(leaf => leaf.Id != "b" ? leaf : leaf with
            { ParentNodePath = scenario == "leaf-parent" ? "/missing" : leaf.ParentNodePath,
                Location = scenario == "leaf-location" ? leaf.Location with { LeafId = "other" } : leaf.Location }),
            index.IdIndex.Values.SelectMany(value => value), scenario == "index-pin" ? [] : index.ResolvedAssets);
        var changed = new PackageXmlInspection(xml.InputDigest, xml.ProfileSnapshotId, xml.AssetManifestDigest, xml.LimitsDigest,
            xml.Backbones.Select(document => document == index ? changedIndex : document), xml.Checks, xml.RulesDigest,
            new(xml.StudyTaggingFiles.InventoryComplete, xml.StudyTaggingFiles.Documents, xml.StudyTaggingFiles.Findings, [changedSource]));
        return fixture with { Lifecycle = new(fixture.Packages, fixture.Lifecycle.ProfileSnapshotId, [changed], fixture.Lifecycle.Events,
            fixture.Lifecycle.States, fixture.Lifecycle.Checks, fixture.Context.Catalog.Digest, fixture.Context.Assets.Digest) };

        IEnumerable<ParsedXmlAttributeValue> ChangedAttributes(ParsedXmlElement element, string prefix)
        {
            var values = element.Attributes.Values.Select(attribute => attribute.LocalName != "href" ? attribute : attribute with
            {
                IsDefault = attribute.IsDefault || scenario == prefix + "-default-href",
                ExplicitValue = scenario == prefix + "-raw-href" || scenario == "source-raw-unknown-href" && attribute.Value.Contains("missing", StringComparison.Ordinal)
                    ? "different" : attribute.ExplicitValue
            }).ToList();
            if (scenario == prefix + "-duplicate-href" && values.FirstOrDefault(attribute => attribute.LocalName == "href") is { } href)
                values.Add(href with { Name = "alias:href" });
            return values;
        }
    }

    [Fact]
    public async Task RecoveredSourceReferenceStreamRetainsFirstBeforeLaterWorkFailure()
    {
        var fixture = await Fixture("source-recovered-two");
        var xml = Assert.Single(fixture.Lifecycle.XmlInspections);
        var source = Assert.Single(xml.StudyTaggingFiles.RegionalMisclassificationCandidates);
        Assert.Equal(2, source.Elements.Count(element => element.LocalName == "doc-content"));
        var failLaterWork = false;
        using var references = FdaRecoveredStfReferenceReader.Read(fixture.Packages.Target, xml, source,
            fixture.Context, fixture.Lifecycle.ProfileSnapshotId, () =>
            { if (failLaterWork) throw new IOException("Synthetic later reference work failure"); }).GetEnumerator();
        Assert.True(references.MoveNext());
        var retained = references.Current;
        Assert.Equal(StfReferenceStatus.Resolved, retained.Status);
        Assert.Equal("b", retained.Leaf!.Id);
        failLaterWork = true;
        Assert.Throws<IOException>(() => references.MoveNext());
        Assert.Equal("b", retained.Leaf.Id);
    }

    [Theory]
    [InlineData("recovered-target", CheckStatus.Fail)]
    [InlineData("recovered-target-tail", CheckStatus.Fail)]
    [InlineData("recovered-unknown", CheckStatus.NotEvaluated)]
    [InlineData("recovered-ordinary", CheckStatus.NotEvaluated)]
    public async Task OrdinaryStfCannotReferenceAnotherRecoveredActualStf(string scenario, CheckStatus expected)
    {
        var fixture = await Fixture(scenario);
        var xml = Assert.Single(fixture.Lifecycle.XmlInspections);
        Assert.Equal("0001/m4/study/stf-a.xml", Assert.Single(xml.StudyTaggingFiles.Documents).LogicalPath);
        var index = Assert.Single(xml.Backbones, b => b.Kind == BackboneKind.Ich);
        Assert.True(Assert.Single(index.Leaves, leaf => leaf.Id == "b").IsRegionalReference);
        var bindings = PackageStfBindingReader.Read(fixture.Packages, fixture.Lifecycle, fixture.Context, default);
        var reference = Assert.Single(Assert.Single(bindings.Documents).References);
        Assert.Equal(StfReferenceStatus.Resolved, reference.Status);
        Assert.Equal("b", reference.Target!.LeafId);
        if (expected == CheckStatus.Fail)
        {
            var recovered = Assert.Single(xml.StudyTaggingFiles.RegionalMisclassificationCandidates);
            Assert.Equal(scenario != "recovered-target-tail", recovered.ReadComplete);
            Assert.Contains("stf-dtd", recovered.ResolvedAssets);
            Assert.Equal("2.2", Assert.Single(recovered.Elements, e => e.ParentPath is null).Attribute("dtd-version"));
        }
        var check = Inspect(fixture);
        Assert.Equal(expected, check.Status);
        if (expected == CheckStatus.Fail)
        {
            var finding = Assert.Single(check.Findings);
            Assert.Equal("0001/m4/study/stf-a.xml", finding.Location.LogicalPath);
            Assert.Equal("0001/m4/study/b.xml", finding.Actual);
            Assert.Contains(finding.Location.Files!, file => file.SourceId == fixture.Packages.Target.SourceId && file.LogicalPath == finding.Actual);
        }
        else Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("capture")]
    [InlineData("history-path")]
    [InlineData("no-root")]
    [InlineData("root-name")]
    [InlineData("root-namespace")]
    [InlineData("root-sequence")]
    [InlineData("root-path")]
    [InlineData("root-node")]
    [InlineData("duplicate-element")]
    [InlineData("no-dtd")]
    [InlineData("duplicate-candidate")]
    [InlineData("cross-collection")]
    [InlineData("no-regional")]
    [InlineData("duplicate-regional")]
    [InlineData("regional-complete")]
    [InlineData("regional-pass")]
    [InlineData("regional-elements")]
    [InlineData("regional-profile")]
    [InlineData("regional-kind")]
    [InlineData("xml-rules")]
    [InlineData("xml-assets")]
    [InlineData("xml-limits")]
    [InlineData("xml-duplicate")]
    [InlineData("lifecycle-rules")]
    [InlineData("lifecycle-assets")]
    public async Task UnqualifiedRecoveryCannotEstablishAnotherStf(string scenario)
    {
        var check = Inspect(AlterRecovery(await Fixture("recovered-target"), scenario));
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("capture", 0)]
    [InlineData("capture", 1)]
    [InlineData("cross-collection", 1)]
    [InlineData("duplicate-candidate", 1)]
    public async Task UnknownRecoveredTargetPreservesIndependentOrdinaryViolation(string scenario, int budget)
    {
        var fixture = AlterRecovery(await Fixture("recovered-independent"), scenario);
        var check = FdaStfCrossReferenceRule.Inspect(fixture.Packages, fixture.Lifecycle, fixture.Context, budget, default)!;
        Assert.Equal(budget == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, check.Status);
        if (budget == 0) Assert.Empty(check.Findings);
        else Assert.Equal("0001/m4/study/c.xml", Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task RecoveredTargetHonorsFindingBudget(int budget, CheckStatus expected)
    {
        var fixture = await Fixture("recovered-target");
        var check = FdaStfCrossReferenceRule.Inspect(fixture.Packages, fixture.Lifecycle, fixture.Context, budget, default)!;
        Assert.Equal(expected, check.Status);
        Assert.Equal(budget, check.Findings.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveredTargetCancellationRetainsPendingOrKnownFailure(bool afterFailure)
    {
        var fixture = await Fixture("recovered-target");
        using var cancellation = new CancellationTokenSource();
        RuleCheckResult? retained = null;
        Assert.ThrowsAny<OperationCanceledException>(() => FdaStfCrossReferenceRule.Inspect(fixture.Packages, fixture.Lifecycle,
            fixture.Context, 20, cancellation.Token, result => { retained = result; if (!afterFailure || result.Status == CheckStatus.Fail) cancellation.Cancel(); }));
        Assert.Equal(afterFailure ? CheckStatus.Fail : CheckStatus.NotEvaluated, retained!.Status);
    }

    [Fact]
    public async Task RecoveredTargetUsesABoundedFrozenIdentityScan()
    {
        var fixture = await Fixture("recovered-target");
        var xml = Assert.Single(fixture.Lifecycle.XmlInspections);
        var capture = (Capture)fixture.Packages.Target;
        RuleCheckResult WithBudget(int work)
        {
            capture.Limits = new() { MaxXmlNodes = work };
            var changed = new PackageXmlInspection(xml.InputDigest, xml.ProfileSnapshotId, xml.AssetManifestDigest, capture.Limits.Digest(),
                xml.Backbones, xml.Checks, xml.RulesDigest, xml.StudyTaggingFiles);
            var lifecycle = new PackageLifecycleInspection(fixture.Packages, fixture.Lifecycle.ProfileSnapshotId, [changed],
                fixture.Lifecycle.Events, fixture.Lifecycle.States, fixture.Lifecycle.Checks, fixture.Context.Catalog.Digest, fixture.Context.Assets.Digest);
            return FdaStfCrossReferenceRule.Inspect(fixture.Packages, lifecycle, fixture.Context, 1, default)!;
        }
        var lower = 1;
        var upper = 16384;
        Assert.Equal(CheckStatus.NotEvaluated, WithBudget(lower).Status);
        Assert.Equal(CheckStatus.Fail, WithBudget(upper).Status);
        while (upper - lower > 1)
        {
            var middle = (upper + lower) / 2;
            if (WithBudget(middle).Status == CheckStatus.Fail) upper = middle;
            else lower = middle;
        }
        Assert.Empty(WithBudget(lower).Findings);
        Assert.Equal("0001/m4/study/b.xml", Assert.Single(WithBudget(upper).Findings).Actual);
    }

    private static FixtureData AlterRecovery(FixtureData fixture, string scenario)
    {
        var xml = Assert.Single(fixture.Lifecycle.XmlInspections);
        var recovered = Assert.Single(xml.StudyTaggingFiles.RegionalMisclassificationCandidates);
        var roots = recovered.Elements.Select(element => new ParsedXmlElement(element.NodePath, element.ParentPath,
            scenario == "root-name" && element.ParentPath is null ? "foreign:study" : element.Name, element.LocalName,
            scenario == "root-namespace" && element.ParentPath is null ? "urn:foreign" : element.NamespaceUri,
            element.Attributes.Values, element.Children, element.Text, element.Location with
            {
                SequenceNumber = scenario == "root-sequence" ? "0000" : element.Location.SequenceNumber,
                LogicalPath = scenario == "root-path" ? "0001/foreign.xml" : element.Location.LogicalPath,
                NodePath = scenario == "root-node" ? "/foreign" : element.Location.NodePath
            })).ToArray();
        var alteredStf = new ParsedStudyTaggingFile(scenario == "history-path" ? "0000/m4/study/b.xml" : recovered.LogicalPath,
            scenario == "capture" ? new string('f', 64) : recovered.CapturedSha256, recovered.ReadComplete, recovered.DtdStatus,
            recovered.SystemIdentifier, scenario == "no-root" ? [] : scenario == "duplicate-element" ? roots.Concat(roots) : roots,
            recovered.ProcessingInstructions, scenario == "no-dtd" ? [] : recovered.ResolvedAssets);
        var regional = Assert.Single(xml.Backbones, b => b.LogicalPath == recovered.LogicalPath);
        var alteredRegional = new ParsedBackbone(regional.LogicalPath, scenario == "regional-profile" ? "foreign" : regional.ProfileSnapshotId,
            scenario == "regional-kind" ? BackboneKind.Ich : regional.Kind, scenario == "regional-complete", scenario == "regional-pass" ? CheckStatus.Pass : regional.DtdStatus,
            regional.DocumentTypeName, regional.SystemIdentifier, regional.PublicIdentifier, scenario == "regional-elements" ? roots : regional.Elements,
            regional.Nodes, regional.Leaves, regional.IdIndex.Values.SelectMany(ids => ids), regional.ResolvedAssets);
        var backbones = xml.Backbones.Where(b => b != regional)
            .Concat(scenario == "no-regional" ? [] : scenario == "duplicate-regional" ? [regional, alteredRegional] : [alteredRegional]);
        var changed = new PackageXmlInspection(xml.InputDigest, xml.ProfileSnapshotId, scenario == "xml-assets" ? new string('f', 64) : xml.AssetManifestDigest,
            scenario == "xml-limits" ? new string('f', 64) : xml.LimitsDigest, backbones, xml.Checks,
            scenario == "xml-rules" ? new string('f', 64) : xml.RulesDigest,
            new(xml.StudyTaggingFiles.InventoryComplete, xml.StudyTaggingFiles.Documents.Concat(scenario == "cross-collection" ? [recovered] : []),
                xml.StudyTaggingFiles.Findings, scenario == "duplicate-candidate" ? [recovered, alteredStf] : [alteredStf]));
        var lifecycle = new PackageLifecycleInspection(fixture.Packages, fixture.Lifecycle.ProfileSnapshotId,
            scenario == "xml-duplicate" ? [xml, changed] : [changed], fixture.Lifecycle.Events, fixture.Lifecycle.States, fixture.Lifecycle.Checks,
            scenario == "lifecycle-rules" ? new string('f', 64) : fixture.Lifecycle.RulesDigest,
            scenario == "lifecycle-assets" ? new string('f', 64) : fixture.Lifecycle.AssetManifestDigest);
        return fixture with { Lifecycle = lifecycle };
    }

    [Theory]
    [InlineData("another-stf", CheckStatus.Fail, 1)]
    [InlineData("orphan-source", CheckStatus.Fail, 1)]
    [InlineData("same-study", CheckStatus.Fail, 1)]
    [InlineData("ordinary-xml", CheckStatus.Pass, 0)]
    [InlineData("nonxml-unprobed", CheckStatus.NotEvaluated, 0)]
    [InlineData("no-references", CheckStatus.Pass, 0)]
    [InlineData("no-stf", CheckStatus.NotApplicable, 0)]
    [InlineData("direct-file", CheckStatus.NotEvaluated, 0)]
    [InlineData("missing-file", CheckStatus.NotEvaluated, 0)]
    [InlineData("missing-leaf", CheckStatus.NotEvaluated, 0)]
    [InlineData("unknown-target", CheckStatus.NotEvaluated, 0)]
    [InlineData("wrong-target-root", CheckStatus.NotEvaluated, 0)]
    [InlineData("source-tail", CheckStatus.Fail, 1)]
    [InlineData("target-tail", CheckStatus.Fail, 1)]
    [InlineData("index-tail", CheckStatus.NotEvaluated, 0)]
    [InlineData("unknown-second", CheckStatus.Fail, 1)]
    [InlineData("two-references", CheckStatus.Fail, 2)]
    [InlineData("self", CheckStatus.NotEvaluated, 0)]
    [InlineData("alias-self", CheckStatus.NotEvaluated, 0)]
    [InlineData("historical-target", CheckStatus.Fail, 1)]
    [InlineData("historical-leaf", CheckStatus.Fail, 1)]
    [InlineData("historical-source", CheckStatus.Fail, 1)]
    [InlineData("historical-only", CheckStatus.NotApplicable, 0)]
    [InlineData("missing-history", CheckStatus.NotEvaluated, 0)]
    [InlineData("historical-owner-fragment", CheckStatus.NotEvaluated, 0)]
    public async Task RequiresExactLeafToActualStfIdentity(string scenario, CheckStatus expected, int count)
    {
        var fixture = await Fixture(scenario);
        var check = Inspect(fixture);
        Assert.Equal(expected, check.Status);
        Assert.Equal(count, check.Findings.Count);
        foreach (var finding in check.Findings)
        {
            Assert.Equal(ValidationSeverity.Error, finding.Severity);
            Assert.Equal("doc-content/@xlink:href", finding.Location.FieldPath);
            var sourceSequence = scenario == "historical-source" ? "0000" : "0001";
            var targetSequence = scenario is "historical-source" or "historical-target" or "historical-leaf" ? "0000" : "0001";
            Assert.Equal(sourceSequence + "/m4/study/stf-a.xml", finding.Location.LogicalPath);
            Assert.Contains(finding.Location.Files!, file => file.LogicalPath == targetSequence + "/m4/study/b.xml" && file.SourceId == fixture.Packages.Sequences[targetSequence].SourceId);
            Assert.Contains(finding.Location.Files!, file => file.LogicalPath == finding.Location.LogicalPath && file.SourceId == fixture.Packages.Sequences[sourceSequence].SourceId);
        }
    }

    [Theory]
    [InlineData("duplicate-source")]
    [InlineData("duplicate-target")]
    [InlineData("target-hash")]
    [InlineData("source-hash")]
    [InlineData("context")]
    public async Task AmbiguousOrMismatchedFrozenFactsCannotEstablishForbiddenReference(string scenario)
    {
        var fixture = await Fixture("another-stf");
        var xml = Assert.Single(fixture.Lifecycle.XmlInspections);
        var documents = new List<ParsedStudyTaggingFile>();
        foreach (var stf in xml.StudyTaggingFiles.Documents)
        {
            var source = stf.LogicalPath.EndsWith("stf-a.xml", StringComparison.Ordinal);
            var changed = new ParsedStudyTaggingFile(stf.LogicalPath,
                scenario == "source-hash" && source || scenario == "target-hash" && !source ? new string('f', 64) : stf.CapturedSha256,
                stf.ReadComplete, stf.DtdStatus, stf.SystemIdentifier, stf.Elements, stf.ProcessingInstructions, stf.ResolvedAssets);
            documents.Add(changed);
            if (scenario == "duplicate-source" && source || scenario == "duplicate-target" && !source) documents.Add(changed);
        }
        var altered = new PackageXmlInspection(xml.InputDigest, xml.ProfileSnapshotId, xml.AssetManifestDigest, xml.LimitsDigest,
            xml.Backbones, xml.Checks, scenario == "context" ? new string('f', 64) : xml.RulesDigest, new(xml.StudyTaggingFiles.InventoryComplete, documents));
        var lifecycle = new PackageLifecycleInspection(fixture.Packages, fixture.Lifecycle.ProfileSnapshotId, [altered],
            fixture.Lifecycle.Events, fixture.Lifecycle.States, fixture.Lifecycle.Checks, fixture.Context.Catalog.Digest, fixture.Context.Assets.Digest);
        var check = FdaStfCrossReferenceRule.Inspect(fixture.Packages, lifecycle, fixture.Context, 20, default)!;
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    [InlineData(2, CheckStatus.Fail)]
    public async Task FindingBudgetAndSnapshotsArePreserved(int budget, CheckStatus expected)
    {
        var fixture = await Fixture("two-references");
        var snapshots = new List<RuleCheckResult>();
        var check = FdaStfCrossReferenceRule.Inspect(fixture.Packages, fixture.Lifecycle, fixture.Context, budget, default,
            result => { if (result.Status == CheckStatus.Fail) snapshots.Add(result); });
        Assert.Equal(expected, check!.Status);
        Assert.Equal(budget, check.Findings.Count);
        if (budget > 0) Assert.Single(snapshots[0].Findings);
        if (budget == 2) Assert.Equal(2, snapshots[1].Findings.Count);
    }

    [Theory]
    [InlineData("leaf-href-conflict", CheckStatus.NotEvaluated)]
    [InlineData("broken-reference-chain", CheckStatus.NotEvaluated)]
    [InlineData("broken-and-valid", CheckStatus.Fail)]
    public async Task ContradictoryReferenceFactsDoNotBecomeDefiniteResults(string scenario, CheckStatus expected)
    {
        var fixture = await Fixture(scenario == "leaf-href-conflict" ? "self" : scenario == "broken-and-valid" ? "two-references" : "another-stf");
        var xml = Assert.Single(fixture.Lifecycle.XmlInspections);
        var index = Assert.Single(xml.Backbones, document => document.Kind == BackboneKind.Ich);
        var changedIndex = new ParsedBackbone(index.LogicalPath, index.ProfileSnapshotId, index.Kind, index.ReadComplete, index.DtdStatus,
            index.DocumentTypeName, index.SystemIdentifier, index.PublicIdentifier, index.Elements, index.Nodes,
            index.Leaves.Select(leaf => scenario == "leaf-href-conflict" && leaf.Id == "a" ? leaf with { Href = "m4/study/b.xml" } : leaf),
            index.IdIndex.Values.SelectMany(ids => ids), index.ResolvedAssets);
        var source = Assert.Single(xml.StudyTaggingFiles.Documents, document => document.LogicalPath.EndsWith("stf-a.xml", StringComparison.Ordinal));
        var firstReference = source.Elements.First(element => element.LocalName == "doc-content");
        var sourceElements = source.Elements.Select(element => new ParsedXmlElement(element.NodePath, element.ParentPath, element.Name,
            element.LocalName, element.NamespaceUri, element.Attributes.Values,
            scenario != "leaf-href-conflict" && element.NodePath == firstReference.ParentPath ? element.Children.Where(path => path != firstReference.NodePath) : element.Children,
            element.Text, element.Location));
        var changedSource = new ParsedStudyTaggingFile(source.LogicalPath, source.CapturedSha256, source.ReadComplete, source.DtdStatus,
            source.SystemIdentifier, sourceElements, source.ProcessingInstructions, source.ResolvedAssets);
        var altered = new PackageXmlInspection(xml.InputDigest, xml.ProfileSnapshotId, xml.AssetManifestDigest, xml.LimitsDigest,
            xml.Backbones.Where(document => document.Kind != BackboneKind.Ich).Append(changedIndex), xml.Checks, xml.RulesDigest,
            new(xml.StudyTaggingFiles.InventoryComplete, xml.StudyTaggingFiles.Documents.Where(document => document.LogicalPath != source.LogicalPath).Append(changedSource)));
        var lifecycle = new PackageLifecycleInspection(fixture.Packages, fixture.Lifecycle.ProfileSnapshotId, [altered],
            fixture.Lifecycle.Events, fixture.Lifecycle.States, fixture.Lifecycle.Checks, fixture.Context.Catalog.Digest, fixture.Context.Assets.Digest);
        var binding = PackageStfBindingReader.Read(fixture.Packages, lifecycle, fixture.Context, default);
        Assert.True(binding.TargetScopeComplete);
        var boundSource = Assert.Single(binding.Documents, document => document.Document.LogicalPath == source.LogicalPath);
        if (scenario == "leaf-href-conflict")
        {
            Assert.Equal(StfReferenceStatus.Resolved, Assert.Single(boundSource.References).Status);
            Assert.Equal("m4/study/stf-a.xml", Assert.Single(index.Elements, element => element.Attribute("ID") == "a").Attribute("href", "http://www.w3c.org/1999/xlink"));
            Assert.Equal("m4/study/b.xml", Assert.Single(boundSource.References).Leaf!.Href);
        }
        else
        {
            Assert.False(boundSource.StructureComplete);
            Assert.Equal(scenario == "broken-and-valid" ? 1 : 0, boundSource.References.Count);
        }
        var check = FdaStfCrossReferenceRule.Inspect(fixture.Packages, lifecycle, fixture.Context, 20, default)!;
        Assert.Equal(expected, check.Status);
        if (expected == CheckStatus.Fail) Assert.Single(check.Findings);
        else Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationRetainsPendingOrKnownFailure(bool afterFailure)
    {
        var fixture = await Fixture("another-stf");
        using var cancellation = new CancellationTokenSource();
        RuleCheckResult? retained = null;
        Assert.ThrowsAny<OperationCanceledException>(() => FdaStfCrossReferenceRule.Inspect(fixture.Packages, fixture.Lifecycle,
            fixture.Context, 20, cancellation.Token, result => { retained = result; if (!afterFailure || result.Status == CheckStatus.Fail) cancellation.Cancel(); }));
        Assert.Equal(afterFailure ? CheckStatus.Fail : CheckStatus.NotEvaluated, retained!.Status);
    }

    [Theory]
    [InlineData("valid", "2008-03-09", CheckStatus.NotApplicable)]
    [InlineData("valid", "2008-03-10", CheckStatus.Fail)]
    [InlineData("valid", null, CheckStatus.NotEvaluated)]
    [InlineData("missing-source", "2026-11-20", CheckStatus.NotEvaluated)]
    public async Task SourceAndDateStayBound(string variant, string? date, CheckStatus expected)
        => Assert.Equal(expected, Inspect(await Fixture("another-stf", variant, date)).Status);

    [Theory]
    [InlineData("another-stf", CheckStatus.Fail, CheckStatus.Fail)]
    [InlineData("ordinary-xml", CheckStatus.Pass, CheckStatus.NotEvaluated)]
    public async Task ReportRetainsPartialInterpretationBoundary(string scenario, CheckStatus component, CheckStatus coverage)
    {
        var fixture = await Fixture(scenario);
        foreach (var capture in fixture.Packages.Sequences.Values.Cast<Capture>()) capture.Armed = false;
        var result = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(new(fixture.Packages), PackageValidationCatalog.UsProfile);
        Assert.Equal(component, Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1799").Status);
        Assert.Equal(coverage, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == "FDA47-1799").CheckStatus);
    }

    [Fact]
    public async Task OldCatalogCannotBorrowCurrentRule()
    {
        var fixture = await Fixture("another-stf");
        var context = fixture.Context;
        var catalog = new ValidationRuleCatalog(context.Catalog.Version, new string('a', 64), context.Catalog.Sources.Values,
            context.Catalog.Profiles.Values, context.Catalog.Rules.Values.Where(rule => rule.InternalRuleId != "FDA47-1799"));
        Assert.Null(FdaStfCrossReferenceRule.Inspect(fixture.Packages, fixture.Lifecycle, new(catalog, context.Assets, context.NodeSchema), 20, default));
    }

    private static RuleCheckResult Inspect(FixtureData fixture) => FdaStfCrossReferenceRule.Inspect(fixture.Packages, fixture.Lifecycle, fixture.Context, 20, default)!;
    internal sealed record FixtureData(PackageInputSet Packages, PackageLifecycleInspection Lifecycle, PackageStandardsContext Context);
    internal static async Task<FixtureData> Fixture(string scenario, string variant = "valid", string? date = "2026-11-20")
    {
        var snapshot = await new StandardsSnapshotService(new InMemoryStandardsSnapshotStore(), new FdaEctd322StandardsProfileProvider()).CaptureAsync("us-fda-ectd-3.2.2");
        if (variant == "missing-source")
        {
            const string hash = "2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c";
            snapshot = StandardsProfileSnapshot.Create(snapshot.Descriptor with
            { Provenance = snapshot.Descriptor.Provenance.Where(item => item.Sha256 != hash).ToArray() }, snapshot.Resources.Where(item => item.Sha256 != hash), snapshot.AcquiredUtc);
        }
        var context = PackageStandardsContext.FromSnapshot(snapshot, selectionDate: date is null ? null : DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture));
        var app = Guid.NewGuid();
        var target = new Capture(app, "0001", scenario);
        var history = scenario is "historical-source" or "historical-target" or "historical-leaf" or "historical-only" or "historical-owner-fragment" ? new Capture(app, "0000", "another-stf") : null;
        var packages = new PackageInputSet(target, new(app, "0001", history is null ? [] :
            [new("0000", HistorySourceKind.ImportedExternal, history.SourceId, history.InputDigest, PackageValidationCatalog.UsProfile, HistoryTrustStatus.Unverified)]), history is null ? [] : [history]);
        var lifecycle = await new PackageLifecycleInspector(standards: context).InspectAsync(packages, PackageValidationCatalog.UsProfile);
        foreach (var xml in lifecycle.XmlInspections)
        {
            var index = Assert.Single(xml.Backbones, document => document.Kind == BackboneKind.Ich);
            if (scenario == "index-tail" && xml.InputDigest == target.InputDigest) Assert.False(index.ReadComplete);
            else Assert.Equal(CheckStatus.Pass, index.DtdStatus);
            foreach (var document in xml.StudyTaggingFiles.Documents)
            {
                if (document.LogicalPath.EndsWith("b.xml", StringComparison.Ordinal) && scenario is "unknown-target" or "wrong-target-root") continue;
                Assert.Contains("stf-dtd", document.ResolvedAssets);
                Assert.Single(document.Elements, element => element.ParentPath is null && element.LocalName == "study");
                if (scenario is not ("source-tail" or "target-tail")) Assert.Equal(CheckStatus.Pass, document.DtdStatus);
            }
        }
        var bindings = PackageStfBindingReader.Read(packages, lifecycle, context, default);
        var targetXml = Assert.Single(lifecycle.XmlInspections, xml => xml.InputDigest == target.InputDigest);
        if (scenario == "ordinary-xml")
        {
            Assert.True(targetXml.StudyTaggingFiles.InventoryComplete);
            Assert.Contains(target.Manifest.Files, file => file.LogicalPath == "0001/m4/study/b.xml");
            Assert.DoesNotContain(targetXml.StudyTaggingFiles.Documents, document => document.LogicalPath == "0001/m4/study/b.xml");
        }
        if (scenario is "source-tail" or "target-tail") Assert.False(Assert.Single(targetXml.StudyTaggingFiles.Documents,
            document => document.LogicalPath.EndsWith(scenario == "source-tail" ? "stf-a.xml" : "b.xml", StringComparison.Ordinal)).ReadComplete);
        if (scenario == "historical-leaf")
        {
            var reference = Assert.Single(Assert.Single(bindings.Documents, document => document.Document.LogicalPath == "0001/m4/study/stf-a.xml").References);
            Assert.Equal(StfReferenceStatus.Resolved, reference.Status);
            Assert.Equal("0000", reference.Target!.SequenceNumber);
        }
        if (scenario is "another-stf" or "orphan-source" or "same-study" or "source-tail" or "target-tail")
        {
            var source = Assert.Single(bindings.Documents, document => document.Document.LogicalPath.EndsWith("stf-a.xml", StringComparison.Ordinal));
            Assert.Equal(StfReferenceStatus.Resolved, Assert.Single(source.References).Status);
            if (scenario == "orphan-source") Assert.Empty(source.Owners);
        }
        if (scenario == "historical-source") Assert.Contains(Assert.Single(bindings.Documents, document => document.Document.LogicalPath == "0000/m4/study/stf-a.xml").Owners,
            owner => owner.Qualified && owner.Leaf.Address!.SequenceNumber == "0001");
        foreach (var capture in packages.Sequences.Values.Cast<Capture>()) capture.Armed = true;
        return new(packages, lifecycle, context);
    }

    private sealed class Capture : ICapturedPackageInput
    {
        private readonly Dictionary<string, byte[]> _files;
        public Capture(Guid app, string sequence, string scenario)
        {
            var regional = XDocument.Parse(Fda47AttributeRulesTests.Valid());
            regional.Descendants("sequence-number").Single().Value = sequence;
            var original = new PackageRegionalInspectionTests.MemoryInput(app, sequence, regional.ToString(), PackageValidationCatalog.UsProfile);
            _files = original.Manifest.Files.ToDictionary(file => file.LogicalPath, file =>
            { using var source = original.OpenRead(file.LogicalPath); using var output = new MemoryStream(); source.CopyTo(output); return output.ToArray(); }, StringComparer.Ordinal);
            var section = new XElement("m4-3-literature-references");
            var oldSource = scenario is "historical-source" or "historical-owner-fragment";
            if (scenario is not ("orphan-source" or "historical-only" or "no-stf")) section.Add(Leaf("a", oldSource ?
                "../0000/m4/study/stf-a.xml" + (scenario == "historical-owner-fragment" ? "#invalid" : "") : "m4/study/stf-a.xml"));
            var bPath = scenario is "historical-target" or "historical-leaf" or "historical-source" or "historical-owner-fragment" or "missing-history" ? "../0000/m4/study/b.xml" :
                scenario == "alias-self" ? "m4/study/stf-a.xml" : scenario == "nonxml-unprobed" ? "m4/study/b.pdf" : "m4/study/b.xml";
            if (scenario != "historical-only" && scenario != "missing-leaf") section.Add(Leaf("b", bPath));
            if (scenario is "two-references" or "source-recovered-alias") section.Add(Leaf("b-alias", bPath));
            if (scenario == "recovered-independent") section.Add(Leaf("c", "m4/study/c.xml"));
            var root = new XElement(XName.Get("ectd", "http://www.ich.org/ectd"), new XAttribute(XNamespace.Xmlns + "ectd", "http://www.ich.org/ectd"),
                new XAttribute(XNamespace.Xmlns + "xlink", "http://www.w3c.org/1999/xlink"), new XAttribute("dtd-version", "3.2"),
                new XElement("m1-administrative-information-and-prescribing-information", Leaf("regional", "m1/us/us-regional.xml")),
                new XElement("m4-nonclinical-study-reports", section));
            if (scenario.StartsWith("recovered-", StringComparison.Ordinal) || scenario is "source-recovered-target" or "source-recovered-target-tail")
            {
                var target = section.Elements("leaf").Single(element => (string?)element.Attribute("ID") == "b");
                target.Remove();
                root.Element("m1-administrative-information-and-prescribing-information")!.Add(target);
            }
            if (scenario.StartsWith("source-recovered", StringComparison.Ordinal))
            {
                var sourceLeaf = section.Elements("leaf").Single(element => (string?)element.Attribute("ID") == "a");
                sourceLeaf.Remove();
                root.Element("m1-administrative-information-and-prescribing-information")!.Add(sourceLeaf);
            }
            var index = new XDocument(new XDocumentType("ectd:ectd", null, "util/dtd/ich-ectd-3-2.dtd", null), root).ToString();
            if (scenario == "index-tail") index = index[..^8];
            _files[sequence + "/index.xml"] = Encoding.UTF8.GetBytes(index);
            var reference = scenario == "self" ? "../../index.xml#a" : scenario == "direct-file" ? "b.xml" :
                scenario is "historical-leaf" or "source-recovered-history" ? "../../../0000/index.xml#b" : scenario == "source-recovered-alias" ? "../../index.xml#b-alias" :
                scenario == "source-recovered-self" ? "../../index.xml#a" : scenario == "source-recovered-missing-leaf" ? "../../index.xml#missing" :
                scenario == "source-recovered-query" ? "../../index.xml?query#b" : scenario == "source-recovered-direct" ? "b.xml" : "../../index.xml#b";
            var content = scenario == "no-references" ? "" : "<doc-content xlink:href='" + reference + "'/>";
            if (scenario is "unknown-second" or "source-recovered-unknown") content += "<doc-content xlink:href='../../../0000/index.xml#missing'/>";
            if (scenario == "source-recovered-two") content += "<doc-content xlink:href='../../index.xml#b'/>";
            if (scenario == "source-recovered-unknown-first") content = "<doc-content xlink:href='../../../0000/index.xml#missing'/>" + content;
            if (scenario == "source-recovered-nested") content = "<content-block><block-title>Content</block-title>" + content + "</content-block>";
            if (scenario == "two-references") content += "<doc-content xlink:href='../../index.xml#b-alias'/>";
            if (scenario == "recovered-independent") content += "<doc-content xlink:href='../../index.xml#c'/>";
            var source = Stf("A", content);
            var targetStf = Stf(scenario == "same-study" ? "A" : "B", "");
            if (scenario is "source-tail" or "source-recovered-tail") source = source[..^8];
            if (scenario is "target-tail" or "recovered-target-tail" or "source-recovered-target-tail") targetStf = targetStf[..^8];
            if (scenario == "recovered-unknown") targetStf = "<!DOCTYPE ectd:study SYSTEM '../../util/dtd/ich-stf-v2-2.dtd'><ectd:study dtd-version='";
            if (scenario == "recovered-ordinary") targetStf = "<other/>";
            if (scenario is "ordinary-xml" or "no-stf" or "source-recovered-ordinary") targetStf = "<other/>";
            if (scenario == "unknown-target") targetStf = "<unknown";
            if (scenario == "wrong-target-root") targetStf = "<!DOCTYPE ectd:study SYSTEM '../../util/dtd/ich-stf-v2-2.dtd'><other/>";
            if (!oldSource && scenario is not ("historical-only" or "no-stf")) _files[sequence + "/m4/study/stf-a.xml"] = Encoding.UTF8.GetBytes(source);
            if (scenario is not ("historical-target" or "historical-leaf" or "historical-source" or "historical-owner-fragment" or "historical-only" or "missing-history" or "missing-file" or "alias-self" or "nonxml-unprobed"))
                _files[sequence + "/m4/study/b.xml"] = Encoding.UTF8.GetBytes(targetStf);
            if (scenario == "nonxml-unprobed") _files[sequence + "/m4/study/b.pdf"] = "%PDF-1.4 example"u8.ToArray();
            if (scenario == "recovered-independent") _files[sequence + "/m4/study/c.xml"] = Encoding.UTF8.GetBytes(Stf("C", ""));
            Manifest = new(app, sequence, _files.Select(file => new PackageInputFile(file.Key, file.Value.Length,
                Convert.ToHexString(SHA256.HashData(file.Value)).ToLowerInvariant(), Convert.ToHexString(MD5.HashData(file.Value)).ToLowerInvariant())), [], [], []);
        }
        private static string Stf(string id, string content) => "<!DOCTYPE ectd:study SYSTEM '../../util/dtd/ich-stf-v2-2.dtd'><ectd:study xmlns:ectd='http://www.ich.org/ectd' xmlns:xlink='http://www.w3.org/1999/xlink' dtd-version='2.2'>" +
            "<study-identifier><title>Study</title><study-id>" + id + "</study-id></study-identifier><study-document>" + content + "</study-document></ectd:study>";
        private static XElement Leaf(string id, string href) => new("leaf", new XAttribute("ID", id), new XAttribute("operation", "new"), new XAttribute("checksum", new string('0', 32)),
            new XAttribute("checksum-type", "md5"), new XAttribute("version", "STF Version 2.2"), new XAttribute(XName.Get("href", "http://www.w3c.org/1999/xlink"), href), new XElement("title", id));
        public bool Armed { get; set; }
        public string SourceId => "fda1799-" + Manifest.SequenceNumber;
        public PackageSourceKind SourceKind => PackageSourceKind.Directory;
        public PackageInputManifest Manifest { get; }
        public string? ArchiveSha256 => null;
        public string InputDigest => Manifest.Digest;
        public PackageReadLimits Limits { get; set; } = new();
        public Stream OpenRead(string path) => Armed ? throw new InvalidOperationException("Use frozen XML only.") : new MemoryStream(_files[path], false);
        public Task VerifyUnchangedAsync(CancellationToken cancellationToken = default) => Armed ? throw new InvalidOperationException("Use frozen identity only.") : Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
