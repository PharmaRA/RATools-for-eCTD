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

public sealed class FdaStfFileNameRuleTests
{
    private const string RuleId = "FDA47-1884";

    [Theory]
    [InlineData("wrong.xml", "recovered", CheckStatus.Fail)]
    [InlineData("wrong.xml", "recovered-tail", CheckStatus.Fail)]
    [InlineData("stf-B.xml", "recovered", CheckStatus.Fail)]
    [InlineData("stf-A.xml", "recovered", CheckStatus.NotEvaluated)]
    [InlineData("stf-B.xml", "recovered-tail", CheckStatus.NotEvaluated)]
    public async Task RecoveredActualStfKeepsPrefixAndCompleteStudyIdBoundaries(string name, string scenario, CheckStatus expected)
    {
        var fixture = await Fixture(name, "A", scenario);
        var xml = Assert.Single(fixture.Lifecycle.XmlInspections);
        Assert.Empty(xml.StudyTaggingFiles.Documents);
        var recovered = Assert.Single(xml.StudyTaggingFiles.RegionalMisclassificationCandidates);
        Assert.Equal(scenario != "recovered-tail", recovered.ReadComplete);
        Assert.Contains("stf-dtd", recovered.ResolvedAssets);
        Assert.Equal("study", Assert.Single(recovered.Elements, e => e.ParentPath is null).LocalName);
        var check = Inspect(fixture)!;
        Assert.Equal(expected, check.Status);
        if (expected == CheckStatus.Fail)
        {
            var finding = Assert.Single(check.Findings);
            Assert.Equal(name, finding.Actual);
            Assert.Equal("0001/m4/study/" + name, finding.Location.LogicalPath);
            Assert.Equal(name.StartsWith("stf-", StringComparison.Ordinal) ? "stf-A.xml" : "stf-<study-id>.xml", finding.Expected);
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
    public async Task RecoveryNameRequiresUniqueCaptureBoundIdentity(string scenario)
    {
        var check = Inspect(AlterRecovery(await Fixture("wrong.xml", "A", "recovered"), scenario))!;
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("capture", 0)]
    [InlineData("capture", 1)]
    [InlineData("cross-collection", 1)]
    [InlineData("duplicate-candidate", 1)]
    public async Task UnknownRecoveryDoesNotHideIndependentOrdinaryNameFailure(string scenario, int budget)
    {
        var check = Inspect(AlterRecovery(await Fixture("wrong.xml", "A", "recovered-independent"), scenario), budget)!;
        Assert.Equal(budget == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, check.Status);
        if (budget == 0) Assert.Empty(check.Findings);
        else Assert.Equal("ordinary-wrong.xml", Assert.Single(check.Findings).Actual);
    }

    [Theory]
    [InlineData("stf-A.xml", " A ", CheckStatus.Fail)]
    [InlineData("stf-A.xml", "", CheckStatus.NotEvaluated)]
    [InlineData("wrong.xml", "", CheckStatus.Fail)]
    [InlineData("stf-a.xml", "A", CheckStatus.Fail)]
    [InlineData("stf-A.B.xml", "A.B", CheckStatus.NotEvaluated)]
    public async Task RecoveryKeepsDecodedStudyIdComparisonPolicy(string name, string id, CheckStatus expected)
        => Assert.Equal(expected, Inspect(await Fixture(name, id, "recovered"))!.Status);

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task RecoveryNameHonorsFindingBudget(int budget, CheckStatus expected)
    {
        var check = Inspect(await Fixture("wrong.xml", "A", "recovered"), budget)!;
        Assert.Equal(expected, check.Status);
        Assert.Equal(budget, check.Findings.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveryNameCancellationRetainsPendingOrKnownFailure(bool afterFailure)
    {
        var fixture = await Fixture("wrong.xml", "A", "recovered");
        using var cancellation = new CancellationTokenSource();
        RuleCheckResult? retained = null;
        Assert.ThrowsAny<OperationCanceledException>(() => Inspect(fixture, progress: result =>
        { retained = result; if (!afterFailure || result.Status == CheckStatus.Fail) cancellation.Cancel(); }, token: cancellation.Token));
        Assert.Equal(afterFailure ? CheckStatus.Fail : CheckStatus.NotEvaluated, retained!.Status);
    }

    [Fact]
    public async Task RecoveryNameStopsAtTheExactWorkBoundaryWithoutReopeningCapture()
    {
        var fixture = await Fixture("stf-B.xml", "A", "recovered");
        var xml = Assert.Single(fixture.Lifecycle.XmlInspections);
        var capture = (Capture)fixture.Packages.Target;
        RuleCheckResult WithBudget(int work)
        {
            capture.Limits = new() { MaxXmlNodes = work };
            var changed = new PackageXmlInspection(xml.InputDigest, xml.ProfileSnapshotId, xml.AssetManifestDigest, capture.Limits.Digest(),
                xml.Backbones, xml.Checks, xml.RulesDigest, xml.StudyTaggingFiles);
            return Inspect(ReplaceXml(fixture, changed), 1)!;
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
        Assert.Equal("stf-A.xml", Assert.Single(WithBudget(upper).Findings).Expected);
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
        var alteredStf = new ParsedStudyTaggingFile(scenario == "history-path" ? "0000/m4/study/wrong.xml" : recovered.LogicalPath,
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
    [InlineData("stf-A.xml", "A", "valid", CheckStatus.Pass)]
    [InlineData("stf-a.xml", "A", "valid", CheckStatus.Fail)]
    [InlineData("STF-A.xml", "A", "valid", CheckStatus.Fail)]
    [InlineData("study.xml", "A", "valid", CheckStatus.Fail)]
    [InlineData("stf-B.xml", "A", "valid", CheckStatus.Fail)]
    [InlineData("stf-A.txt", "A", "valid", CheckStatus.Fail)]
    [InlineData("stf-A.XML", "A", "valid", CheckStatus.Fail)]
    [InlineData("stf-A", "A", "valid", CheckStatus.Fail)]
    [InlineData("stf-A.xml.bak", "A", "valid", CheckStatus.Fail)]
    [InlineData("stf-A.B.xml", "A.B", "valid", CheckStatus.Pass)]
    [InlineData("stf-A.xml", " A ", "valid", CheckStatus.Fail)]
    [InlineData("stf-A.xml", "A", "char-reference", CheckStatus.Pass)]
    [InlineData("stf-A.xml", "A", "unreferenced", CheckStatus.Pass)]
    [InlineData("wrong.xml", "A", "unreferenced", CheckStatus.Fail)]
    [InlineData("stf-A.xml", "", "valid", CheckStatus.NotEvaluated)]
    [InlineData("wrong.xml", "", "valid", CheckStatus.Fail)]
    [InlineData("stf-A.xml", "A", "tail", CheckStatus.NotEvaluated)]
    [InlineData("wrong.xml", "A", "tail", CheckStatus.Fail)]
    [InlineData("stf-A.xml", "A", "missing-id", CheckStatus.NotEvaluated)]
    [InlineData("wrong.xml", "A", "wrong-root", CheckStatus.NotEvaluated)]
    [InlineData("wrong.xml", "A", "missing-root", CheckStatus.NotEvaluated)]
    [InlineData("stf-A.pdf", "A", "ordinary", CheckStatus.NotApplicable)]
    [InlineData("stf-A.xml", "A", "history", CheckStatus.Pass)]
    [InlineData("wrong.xml", "A", "history", CheckStatus.Fail)]
    [InlineData("wrong.xml", "A", "history-only", CheckStatus.NotApplicable)]
    [InlineData("stf-A.xml", "A", "history-missing", CheckStatus.NotEvaluated)]
    [InlineData("stf-A.xml", "A", "history-fragment", CheckStatus.NotEvaluated)]
    [InlineData("wrong.xml", "A", "history-tail", CheckStatus.Fail)]
    public async Task CompleteFileNameAndUnavailableStudyIdRemainDistinct(string name, string id, string scenario, CheckStatus expected)
    {
        var fixture = await Fixture(name, id, scenario);
        var result = Inspect(fixture)!;
        Assert.Equal(expected, result.Status);
        if (expected == CheckStatus.Fail)
        {
            var finding = Assert.Single(result.Findings);
            Assert.Equal(ValidationSeverity.Warning, finding.Severity);
            Assert.Equal((scenario is "history" or "history-tail" ? "0000" : "0001") + "/m4/study/" + name, finding.Location.LogicalPath);
            Assert.Equal(finding.Location.LogicalPath, Assert.Single(finding.Location.Files!).LogicalPath);
        }
        else Assert.Empty(result.Findings);
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("context")]
    [InlineData("duplicate")]
    [InlineData("reverse-id")]
    public async Task ContradictoryFrozenIdentityDoesNotProduceANameFinding(string variant)
    {
        var fixture = await Fixture("stf-A.xml", "A");
        var xml = Assert.Single(fixture.Lifecycle.XmlInspections);
        var stf = Assert.Single(xml.StudyTaggingFiles.Documents);
        var elements = stf.Elements.ToList();
        if (variant == "reverse-id")
        {
            var id = Assert.Single(elements, element => element.LocalName == "study-id");
            elements.Add(new(id.NodePath + "-extra", id.ParentPath, id.Name, id.LocalName, id.NamespaceUri, [], [], "B", id.Location));
        }
        var document = new ParsedStudyTaggingFile(stf.LogicalPath, variant == "hash" ? new string('f', 64) : stf.CapturedSha256,
            stf.ReadComplete, stf.DtdStatus, stf.SystemIdentifier, elements, stf.ProcessingInstructions, stf.ResolvedAssets);
        var altered = new PackageXmlInspection(xml.InputDigest, xml.ProfileSnapshotId, xml.AssetManifestDigest, xml.LimitsDigest, xml.Backbones, xml.Checks,
            variant == "context" ? new string('f', 64) : xml.RulesDigest, new(true, variant == "duplicate" ? [document, document] : [document]));
        fixture = ReplaceXml(fixture, altered);
        var result = Inspect(fixture)!;
        Assert.Equal(CheckStatus.NotEvaluated, result.Status);
        Assert.Empty(result.Findings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HistoricalIdentityAndIndependentCurrentScopeRemainBound(bool historical)
    {
        var fixture = await Fixture("stf-A.xml", "A", historical ? "history" : "valid");
        var xml = Assert.Single(fixture.Lifecycle.XmlInspections, item => item.InputDigest == fixture.Packages.Target.InputDigest);
        var index = Assert.Single(xml.Backbones, item => item.Kind == BackboneKind.Ich);
        var changedIndex = new ParsedBackbone(index.LogicalPath, index.ProfileSnapshotId, index.Kind, index.ReadComplete, index.DtdStatus,
            index.DocumentTypeName, index.SystemIdentifier, index.PublicIdentifier, index.Elements, index.Nodes,
            index.Leaves.Select(leaf => leaf.Id == "owner" ? leaf with { Operation = "delete" } : leaf),
            index.IdIndex.Values.SelectMany(ids => ids), index.ResolvedAssets, index.ProcessingInstructions);
        fixture = ReplaceXml(fixture, new(xml.InputDigest, xml.ProfileSnapshotId, xml.AssetManifestDigest, xml.LimitsDigest,
            xml.Backbones.Where(backbone => backbone.Kind != BackboneKind.Ich).Append(changedIndex), xml.Checks, xml.RulesDigest, xml.StudyTaggingFiles));
        Assert.Equal(historical ? CheckStatus.NotEvaluated : CheckStatus.Pass, Inspect(fixture)!.Status);
    }

    [Theory]
    [InlineData("valid", CheckStatus.Fail)]
    [InlineData("missing-raw-href", CheckStatus.NotEvaluated)]
    [InlineData("operation-conflict", CheckStatus.NotEvaluated)]
    [InlineData("wrong-location", CheckStatus.NotEvaluated)]
    [InlineData("wrong-profile", CheckStatus.NotEvaluated)]
    [InlineData("default-href", CheckStatus.NotEvaluated)]
    [InlineData("href-conflict", CheckStatus.NotEvaluated)]
    [InlineData("missing-raw-id", CheckStatus.NotEvaluated)]
    [InlineData("missing-raw-operation", CheckStatus.NotEvaluated)]
    [InlineData("element-location", CheckStatus.NotEvaluated)]
    [InlineData("element-node", CheckStatus.NotEvaluated)]
    [InlineData("leaf-node", CheckStatus.NotEvaluated)]
    [InlineData("address-application", CheckStatus.NotEvaluated)]
    [InlineData("address-backbone", CheckStatus.NotEvaluated)]
    [InlineData("address-id", CheckStatus.NotEvaluated)]
    [InlineData("reordered", CheckStatus.Fail)]
    public async Task HistoricalNameRequiresQualifiedCurrentOwnerEvidence(string scenario, CheckStatus expected)
    {
        var fixture = await Fixture("wrong.xml", "A", "history");
        var xml = Assert.Single(fixture.Lifecycle.XmlInspections, item => item.InputDigest == fixture.Packages.Target.InputDigest);
        var index = Assert.Single(xml.Backbones, item => item.Kind == BackboneKind.Ich);
        var owner = Assert.Single(index.Leaves, leaf => leaf.Id == "owner");
        var elements = index.Elements.Select(e => new ParsedXmlElement(e.NodePath, e.ParentPath, e.Name, e.LocalName, e.NamespaceUri,
            e.Attributes.Values.Select(a => e.NodePath != owner.NodePath ? a : (scenario, a.LocalName) switch
            {
                ("missing-raw-href", "href") => a with { ExplicitValue = null },
                ("operation-conflict", "operation") => a with { ExplicitValue = "delete" },
                ("default-href", "href") => a with { IsDefault = true },
                ("href-conflict", "href") => a with { ExplicitValue = "../0000/m4/study/other.xml" },
                ("missing-raw-id", "ID") => a with { ExplicitValue = null },
                ("missing-raw-operation", "operation") => a with { ExplicitValue = null }, _ => a
            }), e.Children, e.Text, e.NodePath != owner.NodePath ? e.Location : scenario switch
            {
                "element-location" => e.Location with { LogicalPath = "0000/index.xml" },
                "element-node" => e.Location with { NodePath = "wrong-node" }, _ => e.Location
            }));
        if (scenario == "reordered") elements = elements.Reverse();
        var changedIndex = new ParsedBackbone(index.LogicalPath, scenario == "wrong-profile" ? PackageValidationCatalog.EuProfile : index.ProfileSnapshotId,
            index.Kind, index.ReadComplete, index.DtdStatus, index.DocumentTypeName, index.SystemIdentifier, index.PublicIdentifier,
            elements, index.Nodes, index.Leaves.Select(leaf => leaf.Id != "owner" ? leaf : scenario switch
            {
                "wrong-location" => leaf with { Location = leaf.Location with { LogicalPath = "0000/index.xml" } },
                "leaf-node" => leaf with { Location = leaf.Location with { NodePath = "wrong-node" } },
                "address-application" => leaf with { Address = new(Guid.NewGuid(), leaf.Address!.SequenceNumber, leaf.Address.BackboneRelativePath, leaf.Address.LeafId) },
                "address-backbone" => leaf with { Address = new(leaf.Address!.ApplicationId, leaf.Address.SequenceNumber, "other.xml", leaf.Address.LeafId) },
                "address-id" => leaf with { Address = new(leaf.Address!.ApplicationId, leaf.Address.SequenceNumber, leaf.Address.BackboneRelativePath, "other") }, _ => leaf
            }),
            index.IdIndex.Values.SelectMany(ids => ids), index.ResolvedAssets, index.ProcessingInstructions);
        fixture = ReplaceXml(fixture, new(xml.InputDigest, xml.ProfileSnapshotId, xml.AssetManifestDigest, xml.LimitsDigest,
            xml.Backbones.Where(backbone => backbone.Kind != BackboneKind.Ich).Append(changedIndex), xml.Checks, xml.RulesDigest, xml.StudyTaggingFiles));
        var graph = PackageStfBindingReader.Read(fixture.Packages, fixture.Lifecycle, fixture.Context, default);
        Assert.True(graph.TargetScopeComplete);
        Assert.Equal("0000/m4/study/wrong.xml", Assert.Single(graph.Documents).Document.LogicalPath);
        var result = Inspect(fixture)!;
        Assert.Equal(expected, result.Status);
        if (expected == CheckStatus.NotEvaluated) Assert.Empty(result.Findings);
        else Assert.Single(result.Findings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnknownHistoricalOwnerCannotHideAnIndependentCurrentNameFailure(bool reversed)
    {
        var fixture = await Fixture("wrong.xml", "A", "history-and-current");
        var xml = Assert.Single(fixture.Lifecycle.XmlInspections, item => item.InputDigest == fixture.Packages.Target.InputDigest);
        var index = Assert.Single(xml.Backbones, item => item.Kind == BackboneKind.Ich);
        var changed = new ParsedBackbone(index.LogicalPath, index.ProfileSnapshotId, index.Kind, index.ReadComplete, index.DtdStatus,
            index.DocumentTypeName, index.SystemIdentifier, index.PublicIdentifier,
            index.Elements.Select(e => new ParsedXmlElement(e.NodePath, e.ParentPath, e.Name, e.LocalName, e.NamespaceUri,
                e.Attributes.Values.Select(a => e.Attribute("ID") == "owner" && a.LocalName == "href" ? a with { ExplicitValue = null } : a),
                e.Children, e.Text, e.Location)), index.Nodes, index.Leaves, index.IdIndex.Values.SelectMany(ids => ids), index.ResolvedAssets);
        fixture = ReplaceXml(fixture, new(xml.InputDigest, xml.ProfileSnapshotId, xml.AssetManifestDigest, xml.LimitsDigest,
            xml.Backbones.Where(b => b.Kind != BackboneKind.Ich).Append(changed), xml.Checks, xml.RulesDigest, xml.StudyTaggingFiles));
        if (reversed) fixture = fixture with { Lifecycle = new(fixture.Packages, fixture.Lifecycle.ProfileSnapshotId,
            fixture.Lifecycle.XmlInspections.Reverse(), fixture.Lifecycle.Events, fixture.Lifecycle.States, fixture.Lifecycle.Checks,
            fixture.Context.Catalog.Digest, fixture.Context.Assets.Digest) };
        var result = Inspect(fixture, 1)!;
        Assert.Equal(CheckStatus.Fail, result.Status);
        Assert.Equal("0001/m4/study/current-wrong.xml", Assert.Single(result.Findings).Location.LogicalPath);
    }

    [Theory]
    [InlineData("valid", "2008-03-09", CheckStatus.NotApplicable)]
    [InlineData("valid", "2008-03-10", CheckStatus.Fail)]
    [InlineData("valid", null, CheckStatus.NotEvaluated)]
    [InlineData("missing-source", "2026-11-21", CheckStatus.NotEvaluated)]
    [InlineData("missing-spec", "2026-11-21", CheckStatus.NotEvaluated)]
    public async Task SourcesAndDateRemainFrozen(string variant, string? date, CheckStatus expected)
        => Assert.Equal(expected, Inspect(await Fixture("wrong.xml", "A", variant: variant, date: date))!.Status);

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    [InlineData(2, CheckStatus.Fail)]
    public async Task FindingBudgetAndProgressStayImmutable(int budget, CheckStatus expected)
    {
        var fixture = await Fixture("wrong.xml", "A", "two");
        var snapshots = new List<RuleCheckResult>();
        var result = Inspect(fixture, budget, check => { if (check.Status == CheckStatus.Fail) snapshots.Add(check); })!;
        Assert.Equal(expected, result.Status);
        Assert.Equal(budget, result.Findings.Count);
        if (budget > 0) Assert.Single(snapshots[0].Findings);
        if (budget == 2) Assert.Equal(2, snapshots[1].Findings.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationRetainsPendingOrKnownFailure(bool afterFailure)
    {
        var fixture = await Fixture("wrong.xml", "A");
        using var cancel = new CancellationTokenSource();
        RuleCheckResult? retained = null;
        Assert.ThrowsAny<OperationCanceledException>(() => Inspect(fixture, progress: result =>
        { retained = result; if (!afterFailure || result.Status == CheckStatus.Fail) cancel.Cancel(); }, token: cancel.Token));
        Assert.Equal(afterFailure ? CheckStatus.Fail : CheckStatus.NotEvaluated, retained!.Status);
    }

    [Theory]
    [InlineData("stf-A.xml", "valid", CheckStatus.Pass, CheckStatus.NotEvaluated)]
    [InlineData("wrong.xml", "valid", CheckStatus.Fail, CheckStatus.Fail)]
    [InlineData("ordinary.pdf", "ordinary", CheckStatus.NotApplicable, CheckStatus.NotApplicable)]
    public async Task DeliveryAndReportDoNotOverclaimUnqualifiedCharacterPolicy(string name, string scenario, CheckStatus raw, CheckStatus coverage)
    {
        var fixture = await Fixture(name, "A", scenario);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        foreach (var capture in fixture.Packages.Sequences.Values.Cast<Capture>()) capture.Armed = false;
        var result = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(new(fixture.Packages), PackageValidationCatalog.UsProfile);
        Assert.Equal(raw, Assert.Single(result.Files.Checks, check => check.RuleId == RuleId).Status);
        Assert.Equal(coverage, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage, check => check.RuleId == RuleId).CheckStatus);
    }

    [Fact]
    public async Task OldCatalogDoesNotBorrowNewRule()
    {
        var fixture = await Fixture("wrong.xml", "A");
        var context = fixture.Context;
        var catalog = new ValidationRuleCatalog(context.Catalog.Version, new string('a', 64), context.Catalog.Sources.Values,
            context.Catalog.Profiles.Values, context.Catalog.Rules.Values.Where(rule => rule.InternalRuleId != RuleId));
        Assert.Null(Inspect(fixture with { Context = new(catalog, context.Assets, context.NodeSchema) }));
    }

    private static RuleCheckResult? Inspect(FixtureData fixture, int budget = 20, Action<RuleCheckResult>? progress = null, CancellationToken token = default)
        => FdaStfFileNameRule.Inspect(fixture.Packages, fixture.Lifecycle, fixture.Context, budget, token, progress);

    private sealed record FixtureData(PackageInputSet Packages, PackageLifecycleInspection Lifecycle, PackageStandardsContext Context);
    private static FixtureData ReplaceXml(FixtureData fixture, PackageXmlInspection changed) => fixture with
    {
        Lifecycle = new(fixture.Packages, fixture.Lifecycle.ProfileSnapshotId, fixture.Lifecycle.XmlInspections.Where(xml => xml.InputDigest != changed.InputDigest).Append(changed),
            fixture.Lifecycle.Events, fixture.Lifecycle.States, fixture.Lifecycle.Checks, fixture.Context.Catalog.Digest, fixture.Context.Assets.Digest)
    };

    private static async Task<FixtureData> Fixture(string name, string id, string scenario = "valid", string variant = "valid", string? date = "2026-11-21")
    {
        var snapshot = await new StandardsSnapshotService(new InMemoryStandardsSnapshotStore(), new FdaEctd322StandardsProfileProvider()).CaptureAsync("us-fda-ectd-3.2.2");
        if (variant is "missing-source" or "missing-spec")
        {
            var hash = variant == "missing-source" ? "2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c" : "63132c3751682193f6f13db125ee03583b740680851c0f0e6412561438b482da";
            snapshot = StandardsProfileSnapshot.Create(snapshot.Descriptor with { Provenance = snapshot.Descriptor.Provenance.Where(item => item.Sha256 != hash).ToArray() }, snapshot.Resources.Where(item => item.Sha256 != hash), snapshot.AcquiredUtc);
        }
        var context = PackageStandardsContext.FromSnapshot(snapshot, selectionDate: date is null ? null : DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture));
        var app = Guid.NewGuid();
        var target = new Capture(app, "0001", name, id, scenario);
        var history = scenario is "history" or "history-only" or "history-fragment" or "history-tail" or "history-and-current" ? new Capture(app, "0000", name, id, scenario == "history-tail" ? "tail" : "valid") : null;
        var packages = new PackageInputSet(target, new(app, "0001", history is null ? [] : [new("0000", HistorySourceKind.ImportedExternal, history.SourceId, history.InputDigest, PackageValidationCatalog.UsProfile, HistoryTrustStatus.Unverified)]), history is null ? [] : [history]);
        var lifecycle = await new PackageLifecycleInspector(standards: context).InspectAsync(packages, PackageValidationCatalog.UsProfile);
        var targetXml = Assert.Single(lifecycle.XmlInspections, xml => xml.InputDigest == target.InputDigest);
        var targetIndex = Assert.Single(targetXml.Backbones, document => document.Kind == BackboneKind.Ich);
        if (scenario.StartsWith("history", StringComparison.Ordinal))
        {
            if (scenario == "history-and-current") Assert.Equal("0001/m4/study/current-wrong.xml", Assert.Single(targetXml.StudyTaggingFiles.Documents).LogicalPath);
            else Assert.Empty(targetXml.StudyTaggingFiles.Documents);
            if (scenario == "history-only") Assert.DoesNotContain(targetIndex.Elements, element => element.Attribute("ID") == "owner");
            else Assert.Equal("../0000/m4/study/" + name + (scenario == "history-fragment" ? "#bad" : ""),
                Assert.Single(targetIndex.Elements, element => element.Attribute("ID") == "owner").Attribute("href", "http://www.w3c.org/1999/xlink"));
            if (history is not null)
            {
                var historicalXml = Assert.Single(lifecycle.XmlInspections, xml => xml.InputDigest == history.InputDigest);
                Assert.Equal("0000/m4/study/" + name, Assert.Single(historicalXml.StudyTaggingFiles.Documents).LogicalPath);
            }
        }
        else if (scenario == "recovered-independent") Assert.Equal("0001/m4/study/ordinary-wrong.xml", Assert.Single(targetXml.StudyTaggingFiles.Documents).LogicalPath);
        else if (scenario == "ordinary" || scenario.StartsWith("recovered", StringComparison.Ordinal)) Assert.Empty(targetXml.StudyTaggingFiles.Documents);
        else
        {
            Assert.Equal(scenario == "two" ? 2 : 1, targetXml.StudyTaggingFiles.Documents.Count);
            var document = Assert.Single(targetXml.StudyTaggingFiles.Documents, item => item.LogicalPath == "0001/m4/study/" + name);
            if (scenario == "missing-id") Assert.DoesNotContain(document.Elements, element => element.LocalName == "study-id");
            if (scenario is "valid" or "unreferenced" or "two" or "char-reference")
            {
                Assert.True(document.ReadComplete);
                Assert.Equal(id, Assert.Single(document.Elements, element => element.LocalName == "study-id").Text);
            }
        }
        foreach (var xml in lifecycle.XmlInspections)
        {
            Assert.Equal(CheckStatus.Pass, Assert.Single(xml.Backbones, document => document.Kind == BackboneKind.Ich).DtdStatus);
            foreach (var document in xml.StudyTaggingFiles.Documents)
            {
                if (scenario is "tail" or "history-tail")
                { Assert.False(document.ReadComplete); Assert.Equal("study", Assert.Single(document.Elements, element => element.ParentPath is null).LocalName); }
                else if (scenario is "wrong-root" or "missing-root")
                    Assert.DoesNotContain(document.Elements, element => element.ParentPath is null && element.LocalName == "study");
                else if (scenario != "missing-id") Assert.Equal(CheckStatus.Pass, document.DtdStatus);
            }
        }
        if (scenario is "valid" or "unreferenced" or "two" or "char-reference")
            Assert.NotEmpty(Assert.Single(lifecycle.XmlInspections).StudyTaggingFiles.Documents);
        foreach (var capture in packages.Sequences.Values.Cast<Capture>()) capture.Armed = true;
        return new(packages, lifecycle, context);
    }

    private sealed class Capture : ICapturedPackageInput
    {
        private readonly Dictionary<string, byte[]> _files;
        public Capture(Guid app, string sequence, string name, string id, string scenario)
        {
            var regional = XDocument.Parse(Fda47AttributeRulesTests.Valid());
            regional.Descendants("sequence-number").Single().Value = sequence;
            var original = new PackageRegionalInspectionTests.MemoryInput(app, sequence, regional.ToString(), PackageValidationCatalog.UsProfile);
            _files = original.Manifest.Files.ToDictionary(file => file.LogicalPath, file => { using var stream = original.OpenRead(file.LogicalPath); using var output = new MemoryStream(); stream.CopyTo(output); return output.ToArray(); }, StringComparer.Ordinal);
            var section = new XElement("m4-3-literature-references");
            if (scenario is not ("unreferenced" or "history-only")) section.Add(Leaf("owner", (scenario.StartsWith("history", StringComparison.Ordinal) ? "../0000/" : "") + "m4/study/" + name + (scenario == "history-fragment" ? "#bad" : "")));
            section.Add(Leaf("report", "m4/study/report.pdf"));
            var root = new XElement(XName.Get("ectd", "http://www.ich.org/ectd"), new XAttribute(XNamespace.Xmlns + "ectd", "http://www.ich.org/ectd"), new XAttribute(XNamespace.Xmlns + "xlink", "http://www.w3c.org/1999/xlink"), new XAttribute("dtd-version", "3.2"),
                new XElement("m1-administrative-information-and-prescribing-information", Leaf("regional", "m1/us/us-regional.xml")), new XElement("m4-nonclinical-study-reports", section));
            if (scenario.StartsWith("recovered", StringComparison.Ordinal))
            {
                var owner = section.Elements("leaf").Single(element => (string?)element.Attribute("ID") == "owner");
                owner.Remove();
                root.Element("m1-administrative-information-and-prescribing-information")!.Add(owner);
            }
            _files[sequence + "/index.xml"] = Encoding.UTF8.GetBytes(new XDocument(new XDocumentType("ectd:ectd", null, "util/dtd/ich-ectd-3-2.dtd", null), root).ToString());
            const string declaration = "<!DOCTYPE ectd:study SYSTEM '../../util/dtd/ich-stf-v2-2.dtd'>";
            var studyId = scenario == "missing-id" ? "" : scenario == "char-reference" ? "<study-id>&#65;</study-id>" : new XElement("study-id", id).ToString(SaveOptions.DisableFormatting);
            var stf = declaration + "<ectd:study xmlns:ectd='http://www.ich.org/ectd' xmlns:xlink='http://www.w3.org/1999/xlink' dtd-version='2.2'><study-identifier><title>A</title>" + studyId + "</study-identifier><study-document/></ectd:study>";
            if (scenario is "tail" or "recovered-tail") stf = stf[..^8];
            if (scenario == "wrong-root") stf = declaration + "<other/>";
            if (scenario == "missing-root") stf = declaration;
            if (scenario == "ordinary") stf = "%PDF-1.4 ordinary";
            if (!scenario.StartsWith("history", StringComparison.Ordinal)) _files[sequence + "/m4/study/" + name] = Encoding.UTF8.GetBytes(stf);
            if (scenario == "history-and-current") _files[sequence + "/m4/study/current-wrong.xml"] = Encoding.UTF8.GetBytes(stf);
            if (scenario == "two") _files[sequence + "/m4/study/also-wrong.xml"] = Encoding.UTF8.GetBytes(stf);
            if (scenario == "recovered-independent") _files[sequence + "/m4/study/ordinary-wrong.xml"] = Encoding.UTF8.GetBytes(stf);
            _files[sequence + "/m4/study/report.pdf"] = "%PDF-1.4 fixture"u8.ToArray();
            Manifest = new(app, sequence, _files.Select(file => new PackageInputFile(file.Key, file.Value.Length, Convert.ToHexString(SHA256.HashData(file.Value)).ToLowerInvariant(), Convert.ToHexString(MD5.HashData(file.Value)).ToLowerInvariant())), [], [], []);
        }
        private static XElement Leaf(string id, string href) => new("leaf", new XAttribute("ID", id), new XAttribute("operation", "new"), new XAttribute("checksum", new string('0', 32)), new XAttribute("checksum-type", "md5"), new XAttribute(XName.Get("href", "http://www.w3c.org/1999/xlink"), href), new XElement("title", id));
        public bool Armed { get; set; }
        public string SourceId => "fda1884-" + Manifest.SequenceNumber;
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
