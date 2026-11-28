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

public sealed class FdaStfSupportedLeafVersionRuleTests
{
    [Theory]
    [InlineData("wrong", "recovered", CheckStatus.Fail)]
    [InlineData("wrong", "recovered-tail", CheckStatus.Fail)]
    [InlineData("STF Version 2.2", "recovered", CheckStatus.NotEvaluated)]
    [InlineData(null, "recovered", CheckStatus.NotEvaluated)]
    public async Task RecoveredActual22RequiresTheKnownOwnerMarker(string? version, string scenario, CheckStatus expected)
    {
        var fixture = await Fixture(version, scenario);
        var xml = Assert.Single(fixture.Lifecycle.XmlInspections);
        Assert.Empty(xml.StudyTaggingFiles.Documents);
        var recovered = Assert.Single(xml.StudyTaggingFiles.RegionalMisclassificationCandidates);
        Assert.Equal(scenario != "recovered-tail", recovered.ReadComplete);
        Assert.Contains("stf-dtd", recovered.ResolvedAssets);
        Assert.Equal("2.2", Assert.Single(recovered.Elements, e => e.ParentPath is null).Attribute("dtd-version"));
        var index = Assert.Single(xml.Backbones, b => b.Kind == BackboneKind.Ich);
        Assert.True(Assert.Single(index.Leaves, l => l.Id == "owner").IsRegionalReference);
        var check = Inspect(fixture);
        Assert.Equal(expected, check.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, check.Findings.Count);
        if (expected == CheckStatus.Fail) AssertFailure(Assert.Single(check.Findings));
    }

    [Theory]
    [InlineData("capture")]
    [InlineData("history-path")]
    [InlineData("no-root")]
    [InlineData("root-name")]
    [InlineData("root-sequence")]
    [InlineData("root-path")]
    [InlineData("root-node")]
    [InlineData("root-version")]
    [InlineData("duplicate-version")]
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
    [InlineData("owner-regional")]
    [InlineData("owner-href")]
    [InlineData("owner-operation")]
    [InlineData("owner-address")]
    [InlineData("owner-parent")]
    [InlineData("owner-duplicate")]
    [InlineData("owner-location")]
    [InlineData("owner-duplicate-id")]
    [InlineData("owner-duplicate-version")]
    [InlineData("xml-rules")]
    [InlineData("xml-assets")]
    [InlineData("xml-limits")]
    [InlineData("xml-duplicate")]
    [InlineData("lifecycle-rules")]
    [InlineData("lifecycle-assets")]
    public async Task RecoveryRequiresUniqueCaptureAndOwnerIdentity(string scenario)
    {
        var fixture = AlterRecovery(await Fixture("wrong", "recovered"), scenario);
        var check = Inspect(fixture);
        Assert.Equal(CheckStatus.NotEvaluated, check.Status);
        Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("capture", 0)]
    [InlineData("capture", 1)]
    [InlineData("cross-collection", 1)]
    [InlineData("duplicate-candidate", 1)]
    public async Task UnqualifiedRecoveryDoesNotHideIndependentOrdinaryFailure(string scenario, int budget)
    {
        var fixture = AlterRecovery(await Fixture("wrong", "recovered-independent"), scenario);
        var check = FdaStfSupportedLeafVersionRule.Inspect(fixture.Packages, fixture.Lifecycle, fixture.Context, budget, default)!;
        Assert.Equal(budget == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, check.Status);
        if (budget == 0) Assert.Empty(check.Findings);
        else Assert.Equal("owner-second", Assert.Single(check.Findings).Location.LeafId);
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task RecoveryHonorsFindingBudget(int budget, CheckStatus expected)
    {
        var fixture = await Fixture("wrong", "recovered");
        var check = FdaStfSupportedLeafVersionRule.Inspect(fixture.Packages, fixture.Lifecycle, fixture.Context, budget, default)!;
        Assert.Equal(expected, check.Status);
        Assert.Equal(budget, check.Findings.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveryCancellationRetainsPendingOrKnownFailure(bool afterFailure)
    {
        var fixture = await Fixture("wrong", "recovered");
        using var cancellation = new CancellationTokenSource();
        RuleCheckResult? retained = null;
        Assert.ThrowsAny<OperationCanceledException>(() => FdaStfSupportedLeafVersionRule.Inspect(fixture.Packages, fixture.Lifecycle,
            fixture.Context, 20, cancellation.Token, result => { retained = result; if (!afterFailure || result.Status == CheckStatus.Fail) cancellation.Cancel(); }));
        Assert.Equal(afterFailure ? CheckStatus.Fail : CheckStatus.NotEvaluated, retained!.Status);
    }

    [Fact]
    public async Task RecoveryStopsAtTheExactWorkBoundaryWithoutReopeningCapture()
    {
        var fixture = await Fixture("wrong", "recovered");
        var xml = Assert.Single(fixture.Lifecycle.XmlInspections);
        var capture = (Capture)fixture.Packages.Target;
        RuleCheckResult WithBudget(int work)
        {
            capture.Limits = new() { MaxXmlNodes = work };
            var changed = new PackageXmlInspection(xml.InputDigest, xml.ProfileSnapshotId, xml.AssetManifestDigest, capture.Limits.Digest(),
                xml.Backbones, xml.Checks, xml.RulesDigest, xml.StudyTaggingFiles);
            var lifecycle = new PackageLifecycleInspection(fixture.Packages, fixture.Lifecycle.ProfileSnapshotId, [changed],
                fixture.Lifecycle.Events, fixture.Lifecycle.States, fixture.Lifecycle.Checks, fixture.Context.Catalog.Digest, fixture.Context.Assets.Digest);
            return FdaStfSupportedLeafVersionRule.Inspect(fixture.Packages, lifecycle, fixture.Context, 1, default)!;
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
        AssertFailure(Assert.Single(WithBudget(upper).Findings));
    }

    private static FixtureData AlterRecovery(FixtureData fixture, string scenario)
    {
        var xml = Assert.Single(fixture.Lifecycle.XmlInspections);
        var recovered = Assert.Single(xml.StudyTaggingFiles.RegionalMisclassificationCandidates);
        var roots = recovered.Elements.Select(element => new ParsedXmlElement(element.NodePath, element.ParentPath,
            scenario == "root-name" && element.ParentPath is null ? "foreign:study" : element.Name, element.LocalName, element.NamespaceUri,
            element.Attributes.Values.Select(attribute => scenario == "root-version" && attribute.Name == "dtd-version" ? attribute with { Value = "2.3" } : attribute)
                .Concat(scenario == "duplicate-version" && element.ParentPath is null ?
                    [element.Attributes["dtd-version"] with { Name = "duplicate-version" }] : []),
            element.Children, element.Text, element.Location with
            {
                SequenceNumber = scenario == "root-sequence" ? "0000" : element.Location.SequenceNumber,
                LogicalPath = scenario == "root-path" ? "0001/foreign.xml" : element.Location.LogicalPath,
                NodePath = scenario == "root-node" ? "/foreign" : element.Location.NodePath
            })).ToArray();
        var alteredStf = new ParsedStudyTaggingFile(scenario == "history-path" ? "0000/m4/study/stf.xml" : recovered.LogicalPath,
            scenario == "capture" ? new string('f', 64) : recovered.CapturedSha256, recovered.ReadComplete, recovered.DtdStatus,
            recovered.SystemIdentifier, scenario == "no-root" ? [] : scenario == "duplicate-element" ? roots.Concat(roots) : roots,
            recovered.ProcessingInstructions, scenario == "no-dtd" ? [] : recovered.ResolvedAssets);
        var regional = Assert.Single(xml.Backbones, b => b.LogicalPath == recovered.LogicalPath);
        var alteredRegional = new ParsedBackbone(regional.LogicalPath, scenario == "regional-profile" ? "foreign" : regional.ProfileSnapshotId,
            scenario == "regional-kind" ? BackboneKind.Ich : regional.Kind, scenario == "regional-complete", scenario == "regional-pass" ? CheckStatus.Pass : regional.DtdStatus,
            regional.DocumentTypeName, regional.SystemIdentifier, regional.PublicIdentifier, scenario == "regional-elements" ? roots : regional.Elements,
            regional.Nodes, regional.Leaves, regional.IdIndex.Values.SelectMany(ids => ids), regional.ResolvedAssets);
        var index = Assert.Single(xml.Backbones, b => b.Kind == BackboneKind.Ich);
        var owner = Assert.Single(index.Leaves, leaf => leaf.Id == "owner");
        var leaves = index.Leaves.Select(leaf => leaf.Id != "owner" ? leaf : leaf with
        {
            IsRegionalReference = scenario != "owner-regional",
            Href = scenario == "owner-href" ? "wrong.xml" : leaf.Href,
            Operation = scenario == "owner-operation" ? "delete" : leaf.Operation,
            Address = scenario == "owner-address" ? null : leaf.Address,
            ParentNodePath = scenario == "owner-parent" ? "/foreign" : leaf.ParentNodePath
        }).Concat(scenario == "owner-duplicate" ? [owner] : []);
        var indexElements = index.Elements.Select(element => new ParsedXmlElement(element.NodePath, element.ParentPath, element.Name,
            element.LocalName, element.NamespaceUri, element.Attributes.Values.Concat(scenario == "owner-duplicate-id" && element.Attribute("ID") == "owner" ?
                [element.Attributes["ID"] with { Name = "duplicate-ID" }] : scenario == "owner-duplicate-version" && element.Attribute("ID") == "owner" ?
                [element.Attributes["version"] with { Name = "duplicate-version" }] : []), element.Children, element.Text,
            scenario == "owner-location" && element.Attribute("ID") == "owner" ? element.Location with { LogicalPath = "0001/wrong.xml" } : element.Location));
        var alteredIndex = new ParsedBackbone(index.LogicalPath, index.ProfileSnapshotId, index.Kind, index.ReadComplete, index.DtdStatus,
            index.DocumentTypeName, index.SystemIdentifier, index.PublicIdentifier, indexElements, index.Nodes, leaves,
            index.IdIndex.Values.SelectMany(ids => ids), index.ResolvedAssets);
        var backbones = xml.Backbones.Where(b => b != regional && b != index).Append(alteredIndex)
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
    [InlineData("STF Version 2.2", CheckStatus.Pass)]
    [InlineData("STF version 2.2", CheckStatus.Fail)]
    [InlineData("stf version 2.2", CheckStatus.Fail)]
    [InlineData("STF Version 2.1", CheckStatus.Fail)]
    [InlineData("2.2", CheckStatus.Fail)]
    [InlineData("present", CheckStatus.Fail)]
    [InlineData(" STF Version 2.2 ", CheckStatus.Fail)]
    [InlineData("STF  Version 2.2", CheckStatus.Fail)]
    [InlineData("STF Version 02.2", CheckStatus.Fail)]
    [InlineData(null, CheckStatus.NotApplicable)]
    [InlineData("", CheckStatus.NotApplicable)]
    [InlineData("   ", CheckStatus.NotApplicable)]
    public async Task Known22ReferenceUsesExactDecodedMarker(string? version, CheckStatus expected)
    {
        var check = Inspect(await Fixture(version));
        Assert.Equal(expected, check.Status);
        if (expected == CheckStatus.Fail) AssertFailure(Assert.Single(check.Findings));
        else Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("default-root", "stf version 2.2", CheckStatus.Fail)]
    [InlineData("default-root", "STF Version 2.2", CheckStatus.Pass)]
    [InlineData("index-tail", "stf version 2.2", CheckStatus.Fail)]
    [InlineData("index-tail", "STF Version 2.2", CheckStatus.NotEvaluated)]
    [InlineData("stf-tail", "stf version 2.2", CheckStatus.Fail)]
    [InlineData("stf-tail", "STF Version 2.2", CheckStatus.NotEvaluated)]
    [InlineData("partial-root", "stf version 2.2", CheckStatus.NotEvaluated)]
    [InlineData("other-root-version", "STF Version 2.3", CheckStatus.NotEvaluated)]
    [InlineData("missing-stf", "stf version 2.2", CheckStatus.NotEvaluated)]
    [InlineData("unknown-second", "stf version 2.2", CheckStatus.Fail)]
    [InlineData("unknown-second", "STF Version 2.2", CheckStatus.NotEvaluated)]
    [InlineData("unreferenced", "stf version 2.2", CheckStatus.NotApplicable)]
    [InlineData("historical-only", "stf version 2.2", CheckStatus.NotApplicable)]
    [InlineData("history-stf", "stf version 2.2", CheckStatus.Fail)]
    [InlineData("history-stf", "STF Version 2.2", CheckStatus.Pass)]
    [InlineData("history-fragment", "stf version 2.2", CheckStatus.NotEvaluated)]
    [InlineData("append", "stf version 2.2", CheckStatus.Fail)]
    [InlineData("replace", "stf version 2.2", CheckStatus.Fail)]
    [InlineData("char-reference", "STF Version 2.2", CheckStatus.Pass)]
    public async Task VersionEvidenceAndOwnerScopeRemainBound(string scenario, string version, CheckStatus expected)
    {
        var fixture = await Fixture(version, scenario);
        var check = Inspect(fixture);
        Assert.Equal(expected, check.Status);
        if (expected == CheckStatus.Fail)
        {
            var finding = Assert.Single(check.Findings);
            AssertFailure(finding);
            var sequence = scenario == "history-stf" ? "0000" : "0001";
            Assert.Contains(finding.Location.Files!, file => file.LogicalPath == sequence + "/m4/study/stf.xml" && file.SourceId == fixture.Packages.Sequences[sequence].SourceId);
        }
        else Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("default-owner", CheckStatus.NotEvaluated)]
    [InlineData("no-raw", CheckStatus.Fail)]
    [InlineData("foreign-owner", CheckStatus.NotApplicable)]
    [InlineData("no-root-version", CheckStatus.NotEvaluated)]
    [InlineData("no-dtd-evidence", CheckStatus.NotEvaluated)]
    [InlineData("duplicate-stf", CheckStatus.NotEvaluated)]
    [InlineData("stf-hash", CheckStatus.NotEvaluated)]
    [InlineData("broken-parent", CheckStatus.NotEvaluated)]
    public async Task UnknownOrContradictoryFactsDoNotBecomeUnsupportedVersionFindings(string scenario, CheckStatus expected)
    {
        var fixture = await Fixture("wrong");
        var xml = Assert.Single(fixture.Lifecycle.XmlInspections);
        var index = Assert.Single(xml.Backbones, document => document.Kind == BackboneKind.Ich);
        var owner = Assert.Single(index.Elements, element => element.Attribute("ID") == "owner");
        var elements = index.Elements.Select(element => new ParsedXmlElement(element.NodePath, element.ParentPath, element.Name,
            element.LocalName, element.NamespaceUri, element.Attributes.Values.Select(attribute => attribute.Name == "version" ?
                attribute with { IsDefault = scenario == "default-owner", ExplicitValue = null,
                    Name = scenario == "foreign-owner" ? "f:version" : "version", NamespaceUri = scenario == "foreign-owner" ? "urn:foreign" : "" } : attribute),
            scenario == "broken-parent" && element.NodePath == owner.ParentPath ? element.Children.Where(child => child != owner.NodePath) : element.Children,
            element.Text, element.Location));
        var changed = new ParsedBackbone(index.LogicalPath, index.ProfileSnapshotId, index.Kind, index.ReadComplete, index.DtdStatus,
            index.DocumentTypeName, index.SystemIdentifier, index.PublicIdentifier, elements, index.Nodes, index.Leaves,
            index.IdIndex.Values.SelectMany(ids => ids), index.ResolvedAssets);
        var stf = Assert.Single(xml.StudyTaggingFiles.Documents);
        var stfElements = stf.Elements.Select(element => new ParsedXmlElement(element.NodePath, element.ParentPath, element.Name,
            element.LocalName, element.NamespaceUri, element.Attributes.Values.Where(attribute => scenario != "no-root-version" || attribute.Name != "dtd-version"),
            element.Children, element.Text, element.Location));
        var alteredStf = new ParsedStudyTaggingFile(stf.LogicalPath, scenario == "stf-hash" ? new string('f', 64) : stf.CapturedSha256,
            stf.ReadComplete, stf.DtdStatus, stf.SystemIdentifier, stfElements, stf.ProcessingInstructions,
            scenario == "no-dtd-evidence" ? [] : stf.ResolvedAssets);
        var altered = new PackageXmlInspection(xml.InputDigest, xml.ProfileSnapshotId, xml.AssetManifestDigest, xml.LimitsDigest,
            xml.Backbones.Where(document => document.Kind != BackboneKind.Ich).Append(changed), xml.Checks, xml.RulesDigest,
            new(xml.StudyTaggingFiles.InventoryComplete, scenario == "duplicate-stf" ? [stf, alteredStf] : [alteredStf]));
        var lifecycle = new PackageLifecycleInspection(fixture.Packages, fixture.Lifecycle.ProfileSnapshotId, [altered],
            fixture.Lifecycle.Events, fixture.Lifecycle.States, fixture.Lifecycle.Checks, fixture.Context.Catalog.Digest, fixture.Context.Assets.Digest);
        var check = FdaStfSupportedLeafVersionRule.Inspect(fixture.Packages, lifecycle, fixture.Context, 20, default)!;
        Assert.Equal(expected, check.Status);
        if (expected != CheckStatus.Fail) Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    [InlineData(2, CheckStatus.Fail)]
    public async Task MultipleOwnersShareBudgetAndImmutableSnapshots(int budget, CheckStatus expected)
    {
        var fixture = await Fixture("wrong", "two-owners");
        var snapshots = new List<RuleCheckResult>();
        var result = FdaStfSupportedLeafVersionRule.Inspect(fixture.Packages, fixture.Lifecycle, fixture.Context, budget, default,
            check => { if (check.Status == CheckStatus.Fail) snapshots.Add(check); });
        Assert.Equal(expected, result!.Status);
        Assert.Equal(budget, result.Findings.Count);
        if (budget > 0) Assert.Single(snapshots[0].Findings);
        if (budget == 2) Assert.Equal(2, snapshots[1].Findings.Count);
    }

    [Fact]
    public async Task CorrectFirstOwnerDoesNotHideSecondWrongMarker()
    {
        var result = Inspect(await Fixture("STF Version 2.2", "two-owners"));
        Assert.Equal(CheckStatus.Fail, result.Status);
        Assert.Equal("owner-second", Assert.Single(result.Findings).Location.LeafId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationKeepsPendingOrKnownFailure(bool afterFailure)
    {
        var fixture = await Fixture("wrong");
        using var cancellation = new CancellationTokenSource();
        RuleCheckResult? retained = null;
        Assert.ThrowsAny<OperationCanceledException>(() => FdaStfSupportedLeafVersionRule.Inspect(fixture.Packages, fixture.Lifecycle,
            fixture.Context, 20, cancellation.Token, result => { retained = result; if (!afterFailure || result.Status == CheckStatus.Fail) cancellation.Cancel(); }));
        Assert.Equal(afterFailure ? CheckStatus.Fail : CheckStatus.NotEvaluated, retained!.Status);
    }

    [Theory]
    [InlineData("valid", "2008-03-09", CheckStatus.NotApplicable)]
    [InlineData("valid", "2008-03-10", CheckStatus.Fail)]
    [InlineData("valid", null, CheckStatus.NotEvaluated)]
    [InlineData("missing-source", "2026-11-20", CheckStatus.NotEvaluated)]
    [InlineData("missing-spec", "2026-11-20", CheckStatus.NotEvaluated)]
    public async Task SourceAndSelectionDateAreRequired(string variant, string? date, CheckStatus expected)
        => Assert.Equal(expected, Inspect(await Fixture("wrong", variant: variant, date: date)).Status);

    [Theory]
    [InlineData("STF Version 2.2", CheckStatus.Pass, CheckStatus.NotEvaluated)]
    [InlineData("stf version 2.2", CheckStatus.Fail, CheckStatus.Fail)]
    public async Task PartialCoverageAndVersionComparisonRemainSeparate(string version, CheckStatus component, CheckStatus coverage)
    {
        var fixture = await Fixture(version, "default-root");
        foreach (var capture in fixture.Packages.Sequences.Values.Cast<Capture>()) capture.Armed = false;
        var result = await new PackageDeliveryInspector(new PdfPigPackageInspector(), standards: fixture.Context).InspectAsync(new(fixture.Packages), PackageValidationCatalog.UsProfile);
        Assert.Equal(component, Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1782").Status);
        Assert.Equal(coverage, Assert.Single(result.CreateReport(PackageValidationMode.Development).Coverage, item => item.RuleId == "FDA47-1782").CheckStatus);
        Assert.Equal(CheckStatus.Pass, Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1765").Status);
        Assert.Equal(CheckStatus.Fail, Assert.Single(result.Files.Checks, item => item.RuleId == "FDA47-1752").Status);
    }

    [Fact]
    public async Task OldCatalogCannotBorrowCurrentRule()
    {
        var fixture = await Fixture("wrong");
        var context = fixture.Context;
        var catalog = new ValidationRuleCatalog(context.Catalog.Version, new string('a', 64), context.Catalog.Sources.Values,
            context.Catalog.Profiles.Values, context.Catalog.Rules.Values.Where(rule => rule.InternalRuleId != "FDA47-1782"));
        Assert.Null(FdaStfSupportedLeafVersionRule.Inspect(fixture.Packages, fixture.Lifecycle, new(catalog, context.Assets, context.NodeSchema), 20, default));
    }

    private static void AssertFailure(ValidationFinding finding)
    {
        Assert.Equal("0001/index.xml", finding.Location.LogicalPath);
        Assert.Equal("owner", finding.Location.LeafId);
        Assert.Equal("@version", finding.Location.FieldPath);
        Assert.Equal(ValidationSeverity.Error, finding.Severity);
        Assert.Equal("STF Version 2.2", finding.Expected);
    }
    private static RuleCheckResult Inspect(FixtureData fixture) => FdaStfSupportedLeafVersionRule.Inspect(fixture.Packages, fixture.Lifecycle, fixture.Context, 20, default)!;
    private sealed record FixtureData(PackageInputSet Packages, PackageLifecycleInspection Lifecycle, PackageStandardsContext Context);
    private static async Task<FixtureData> Fixture(string? version, string scenario = "valid", string variant = "valid", string? date = "2026-11-20")
    {
        var snapshot = await new StandardsSnapshotService(new InMemoryStandardsSnapshotStore(), new FdaEctd322StandardsProfileProvider()).CaptureAsync("us-fda-ectd-3.2.2");
        if (variant is "missing-source" or "missing-spec")
        {
            var hash = variant == "missing-source" ? "2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c" : "63132c3751682193f6f13db125ee03583b740680851c0f0e6412561438b482da";
            snapshot = StandardsProfileSnapshot.Create(snapshot.Descriptor with
            { Provenance = snapshot.Descriptor.Provenance.Where(item => item.Sha256 != hash).ToArray() }, snapshot.Resources.Where(item => item.Sha256 != hash), snapshot.AcquiredUtc);
        }
        var context = PackageStandardsContext.FromSnapshot(snapshot, selectionDate: date is null ? null : DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture));
        var app = Guid.NewGuid();
        var target = new Capture(app, "0001", version, scenario);
        var history = scenario is "historical-only" or "history-stf" or "history-fragment" ? new Capture(app, "0000", "wrong", "valid") : null;
        var packages = new PackageInputSet(target, new(app, "0001", history is null ? [] :
            [new("0000", HistorySourceKind.ImportedExternal, history.SourceId, history.InputDigest, PackageValidationCatalog.UsProfile, HistoryTrustStatus.Unverified)]), history is null ? [] : [history]);
        var lifecycle = await new PackageLifecycleInspector(standards: context).InspectAsync(packages, PackageValidationCatalog.UsProfile);
        var xml = Assert.Single(lifecycle.XmlInspections, item => item.InputDigest == target.InputDigest);
        var index = Assert.Single(xml.Backbones, document => document.Kind == BackboneKind.Ich);
        if (scenario != "index-tail") Assert.Equal(CheckStatus.Pass, index.DtdStatus);
        if (scenario == "index-tail") { Assert.False(index.ReadComplete); Assert.Empty(index.Leaves); Assert.Contains(index.Elements, element => element.Attribute("ID") == "owner"); }
        if (scenario is "partial-root" or "other-root-version") Assert.Empty(Assert.Single(xml.StudyTaggingFiles.Documents).Elements);
        if (scenario == "default-root") Assert.True(Assert.Single(Assert.Single(xml.StudyTaggingFiles.Documents).Elements, element => element.ParentPath is null).Attributes["dtd-version"].IsDefault);
        if (scenario == "stf-tail") { var stf = Assert.Single(xml.StudyTaggingFiles.Documents); Assert.False(stf.ReadComplete); Assert.Equal("2.2", Assert.Single(stf.Elements, element => element.ParentPath is null).Attribute("dtd-version")); }
        if (scenario == "char-reference") Assert.Equal("STF Version 2.2", Assert.Single(index.Elements, element => element.Attribute("ID") == "owner").Attribute("version"));
        if (scenario is not ("partial-root" or "other-root-version" or "missing-stf"))
            foreach (var document in lifecycle.XmlInspections.SelectMany(observation => observation.StudyTaggingFiles.Documents))
            {
                Assert.Contains("stf-dtd", document.ResolvedAssets);
                Assert.Equal("2.2", Assert.Single(document.Elements, element => element.ParentPath is null).Attribute("dtd-version"));
            }
        foreach (var capture in packages.Sequences.Values.Cast<Capture>()) capture.Armed = true;
        return new(packages, lifecycle, context);
    }

    private sealed class Capture : ICapturedPackageInput
    {
        private readonly Dictionary<string, byte[]> _files;
        public Capture(Guid app, string sequence, string? version, string scenario)
        {
            var regional = XDocument.Parse(Fda47AttributeRulesTests.Valid());
            regional.Descendants("sequence-number").Single().Value = sequence;
            var original = new PackageRegionalInspectionTests.MemoryInput(app, sequence, regional.ToString(), PackageValidationCatalog.UsProfile);
            _files = original.Manifest.Files.ToDictionary(file => file.LogicalPath, file =>
            { using var source = original.OpenRead(file.LogicalPath); using var output = new MemoryStream(); source.CopyTo(output); return output.ToArray(); }, StringComparer.Ordinal);
            var section = new XElement("m4-3-literature-references");
            var href = scenario == "history-stf" ? "../0000/m4/study/stf.xml" : scenario == "history-fragment" ? "../0000/m4/study/stf.xml#unexpected" : "m4/study/stf.xml";
            if (scenario is not ("historical-only" or "unreferenced"))
            {
                var owner = Leaf("owner", href, scenario is "append" or "replace" ? scenario : "new");
                if (version is not null) owner.SetAttributeValue("version", version);
                section.Add(owner);
            }
            if (scenario == "two-owners") { var second = Leaf("owner-second", href); second.SetAttributeValue("version", "stf version 2.2"); section.Add(second); }
            if (scenario == "unknown-second") section.Add(Leaf("unknown", "m4/study/stf-missing.xml"));
            section.Add(Leaf("report", "m4/study/report.pdf"));
            var root = new XElement(XName.Get("ectd", "http://www.ich.org/ectd"), new XAttribute(XNamespace.Xmlns + "ectd", "http://www.ich.org/ectd"),
                new XAttribute(XNamespace.Xmlns + "xlink", "http://www.w3c.org/1999/xlink"), new XAttribute("dtd-version", "3.2"),
                new XElement("m1-administrative-information-and-prescribing-information", Leaf("regional", "m1/us/us-regional.xml")),
                new XElement("m4-nonclinical-study-reports", section));
            if (scenario is "recovered" or "recovered-tail" or "recovered-independent")
            {
                var owner = section.Elements("leaf").Single(e => (string?)e.Attribute("ID") == "owner");
                owner.Remove();
                root.Element("m1-administrative-information-and-prescribing-information")!.Add(owner);
            }
            if (scenario == "recovered-independent")
            {
                var second = Leaf("owner-second", "m4/study/ordinary.xml");
                second.SetAttributeValue("version", "wrong");
                section.Add(second);
            }
            var index = new XDocument(new XDocumentType("ectd:ectd", null, "util/dtd/ich-ectd-3-2.dtd", null), root).ToString();
            if (scenario == "index-tail") index = index[..^8];
            if (scenario == "char-reference") index = index.Replace("version=\"STF Version 2.2\"", "version=\"STF Version 2.&#50;\"", StringComparison.Ordinal);
            _files[sequence + "/index.xml"] = Encoding.UTF8.GetBytes(index);
            const string declaration = "<!DOCTYPE ectd:study SYSTEM '../../util/dtd/ich-stf-v2-2.dtd'>";
            var stf = declaration + "<ectd:study xmlns:ectd='http://www.ich.org/ectd' xmlns:xlink='http://www.w3.org/1999/xlink'" +
                (scenario == "default-root" ? "" : scenario == "other-root-version" ? " dtd-version='2.3'" : " dtd-version='2.2'") + ">" +
                "<study-identifier><title>A</title><study-id>A</study-id></study-identifier><study-document/></ectd:study>";
            if (scenario is "stf-tail" or "recovered-tail") stf = stf[..^8];
            if (scenario == "partial-root") stf = declaration + "<ectd:study dtd-version='";
            if (scenario is not ("historical-only" or "history-stf" or "history-fragment" or "missing-stf")) _files[sequence + "/m4/study/stf.xml"] = Encoding.UTF8.GetBytes(stf);
            if (scenario == "recovered-independent") _files[sequence + "/m4/study/ordinary.xml"] = Encoding.UTF8.GetBytes(stf);
            _files[sequence + "/m4/study/report.pdf"] = "%PDF-1.4 fixture"u8.ToArray();
            Manifest = new(app, sequence, _files.Select(file => new PackageInputFile(file.Key, file.Value.Length,
                Convert.ToHexString(SHA256.HashData(file.Value)).ToLowerInvariant(), Convert.ToHexString(MD5.HashData(file.Value)).ToLowerInvariant())), [], [], []);
        }
        private static XElement Leaf(string id, string href, string operation = "new")
        {
            var leaf = new XElement("leaf", new XAttribute("ID", id), new XAttribute("operation", operation), new XAttribute("checksum", new string('0', 32)),
                new XAttribute("checksum-type", "md5"), new XAttribute(XName.Get("href", "http://www.w3c.org/1999/xlink"), href), new XElement("title", id));
            if (operation != "new") leaf.SetAttributeValue("modified-file", "../0000/index.xml#old");
            return leaf;
        }
        public bool Armed { get; set; }
        public string SourceId => "fda1782-" + Manifest.SequenceNumber;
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
