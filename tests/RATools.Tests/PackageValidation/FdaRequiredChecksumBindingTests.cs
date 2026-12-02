using System.Text;
using System.Text.Json.Nodes;
using RATools.Application.PackageValidation;
using RATools.Application.Standards;
using RATools.Domain.PackageValidation;
using RATools.Domain.Standards;
using RATools.Infrastructure.Persistence.InMemory;

namespace RATools.Tests.PackageValidation;

public sealed class FdaRequiredChecksumBindingTests
{
    private static readonly Lazy<Task<PackageStandardsContext>> FullContext = new(async () =>
        PackageStandardsContext.FromSnapshot(await new StandardsSnapshotService(new InMemoryStandardsSnapshotStore(),
            new FdaEctd322StandardsProfileProvider()).CaptureAsync("us-fda-ectd-3.2.2"), selectionDate: new(2026, 11, 28)));
    private static readonly Lazy<Task<PackageStandardsContext>> Context = new(async () =>
    {
        var snapshot = await new StandardsSnapshotService(new InMemoryStandardsSnapshotStore(),
            new FdaEctd322StandardsProfileProvider()).CaptureAsync("us-fda-ectd-3.2.2");
        var original = snapshot.Resources.Single(resource => resource.Key == "rules");
        var catalog = JsonNode.Parse(original.ReadBytes())!;
        var rules = catalog["rules"]!.AsArray();
        foreach (var rule in rules.Where(rule => rule!["internalRuleId"]!.GetValue<string>() is "FDA47-1408" or "FDA47-1426").ToArray()) rules.Remove(rule);
        var resources = snapshot.Resources.Where(resource => resource.Key != "rules").Append(StandardsSnapshotResource.Create(
            "rules", original.Category, original.RelativePath, original.MediaType, Encoding.UTF8.GetBytes(catalog.ToJsonString())));
        return PackageStandardsContext.FromSnapshot(StandardsProfileSnapshot.Create(snapshot.Descriptor, resources, snapshot.AcquiredUtc),
            selectionDate: new(2026, 11, 28));
    });

    [Theory]
    [InlineData("owner-duplicate-element", false)]
    [InlineData("owner-missing-element", false)]
    [InlineData("owner-duplicate-leaf", false)]
    [InlineData("owner-nonleaf", false)]
    [InlineData("owner-namespace", false)]
    [InlineData("owner-parent", false)]
    [InlineData("owner-budget-short", false)]
    [InlineData("independent-owner-conflict", true)]
    public async Task ChecksumLeavesNeedOneMatchingOwner(string scenario, bool independent)
    {
        var fixture = await Fixture(scenario, fullCatalog: true);
        var checks = FdaLeafChecksumAttributeRules.Inspect(fixture.Input, fixture.Lifecycle, fixture.Context, 10, CancellationToken.None).ToArray();
        Assert.Equal(3, checks.Length);
        var check = Assert.Single(checks, item => item.RuleId == "FDA47-1425");
        Assert.Equal(independent ? CheckStatus.Fail : CheckStatus.NotEvaluated, check.Status);
        if (independent) Assert.Equal("independent", Assert.Single(check.Findings).Location.LeafId);
        else Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData("valid", CheckStatus.Fail)]
    [InlineData("operation-no-raw", CheckStatus.NotEvaluated)]
    [InlineData("operation-normalized", CheckStatus.NotEvaluated)]
    [InlineData("operation-duplicate", CheckStatus.NotEvaluated)]
    [InlineData("operation-derived", CheckStatus.NotEvaluated)]
    [InlineData("operation-default", CheckStatus.NotEvaluated)]
    [InlineData("operation-duplicate-default", CheckStatus.NotEvaluated)]
    [InlineData("operation-duplicate-conflict", CheckStatus.NotEvaluated)]
    [InlineData("operation-wrong-namespace", CheckStatus.NotEvaluated)]
    [InlineData("operation-other-namespace", CheckStatus.Fail)]
    [InlineData("operation-empty-raw", CheckStatus.NotEvaluated)]
    [InlineData("delete-no-raw", CheckStatus.NotEvaluated)]
    [InlineData("delete-normalized", CheckStatus.NotEvaluated)]
    [InlineData("delete-valid", CheckStatus.Pass)]
    [InlineData("work-short", CheckStatus.NotEvaluated)]
    [InlineData("work-exact", CheckStatus.Fail)]
    public async Task RequiredChecksumNeedsOriginalOperation(string scenario, CheckStatus expected)
    {
        var fixture = await Fixture(scenario);
        var check = Assert.Single(FdaLeafChecksumAttributeRules.Inspect(fixture.Input, fixture.Lifecycle, fixture.Context, 10, CancellationToken.None));
        Assert.Equal(expected, check.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, check.Findings.Count);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    public async Task UnknownOperationDoesNotHideAnotherMissingChecksum(bool knownFirst, int remaining)
    {
        var fixture = await Fixture(knownFirst ? "independent-first" : "independent-last");
        var check = Assert.Single(FdaLeafChecksumAttributeRules.Inspect(fixture.Input, fixture.Lifecycle, fixture.Context, remaining, CancellationToken.None));
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, check.Status);
        Assert.Equal(remaining, check.Findings.Count);
        if (remaining > 0) Assert.Equal("independent", Assert.Single(check.Findings).Location.LeafId);
    }

    [Theory]
    [InlineData("operation-no-raw")]
    [InlineData("operation-normalized")]
    [InlineData("operation-duplicate")]
    [InlineData("operation-derived")]
    public async Task OriginalOperationGateOnlyChangesRequiredChecksum(string scenario)
    {
        var fixture = await Fixture(scenario, fullCatalog: true);
        var checks = FdaLeafChecksumAttributeRules.Inspect(fixture.Input, fixture.Lifecycle, fixture.Context, 10, CancellationToken.None).ToArray();
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(checks, item => item.RuleId == "FDA47-1408").Status);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(checks, item => item.RuleId == "FDA47-1425").Status);
        Assert.Equal(CheckStatus.Pass, Assert.Single(checks, item => item.RuleId == "FDA47-1426").Status);
    }

    [Theory]
    [InlineData("valid", CheckStatus.Fail)]
    [InlineData("duplicate-xml", CheckStatus.NotEvaluated)]
    [InlineData("xml-rules", CheckStatus.NotEvaluated)]
    [InlineData("xml-assets", CheckStatus.NotEvaluated)]
    [InlineData("xml-limits", CheckStatus.NotEvaluated)]
    [InlineData("missing-xml", CheckStatus.NotEvaluated)]
    [InlineData("xml-input", CheckStatus.NotEvaluated)]
    [InlineData("xml-profile", CheckStatus.NotEvaluated)]
    [InlineData("lifecycle-rules", CheckStatus.NotEvaluated)]
    [InlineData("lifecycle-assets", CheckStatus.NotEvaluated)]
    [InlineData("lifecycle-limits", CheckStatus.NotEvaluated)]
    [InlineData("unrelated-xml", CheckStatus.Fail)]
    public async Task RequiredChecksumRequiresOneExactXmlObservation(string scenario, CheckStatus expected)
    {
        var fixture = await Fixture(scenario);
        var check = Assert.Single(FdaLeafChecksumAttributeRules.Inspect(fixture.Input, fixture.Lifecycle, fixture.Context, 10, CancellationToken.None));
        Assert.Equal(expected, check.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, check.Findings.Count);
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("duplicate-xml")]
    [InlineData("xml-rules")]
    [InlineData("xml-assets")]
    [InlineData("xml-limits")]
    [InlineData("missing-xml")]
    [InlineData("lifecycle-rules")]
    [InlineData("lifecycle-assets")]
    [InlineData("lifecycle-limits")]
    public async Task SharedEntryCannotThrowBeforeRequiredChecksumIsReached(string scenario)
    {
        var fixture = await Fixture(scenario, fullCatalog: true);
        var checks = FdaLeafChecksumAttributeRules.Inspect(fixture.Input, fixture.Lifecycle, fixture.Context, 10, CancellationToken.None).ToArray();
        Assert.Equal(3, checks.Length);
        Assert.Equal(["FDA47-1408", "FDA47-1425", "FDA47-1426"], checks.Select(c => c.RuleId).ToArray());
        if (scenario == "valid")
        {
            Assert.Equal(CheckStatus.NotEvaluated, checks[0].Status);
            Assert.Equal(CheckStatus.Fail, checks[1].Status); Assert.Single(checks[1].Findings);
            Assert.Equal(CheckStatus.Pass, checks[2].Status);
        }
        else Assert.All(checks, check => { Assert.Equal(CheckStatus.NotEvaluated, check.Status); Assert.Empty(check.Findings); });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task BindingKeepsFindingAllowanceAndInitialCancellation(int remaining)
    {
        var fixture = await Fixture("valid");
        var check = Assert.Single(FdaLeafChecksumAttributeRules.Inspect(fixture.Input, fixture.Lifecycle, fixture.Context, remaining, CancellationToken.None));
        Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, check.Status);
        Assert.Equal(remaining, check.Findings.Count);
        using var cancel = new CancellationTokenSource();
        RuleCheckResult? retained = null;
        Assert.ThrowsAny<OperationCanceledException>(() => FdaLeafChecksumAttributeRules.Inspect(fixture.Input, fixture.Lifecycle, fixture.Context,
            remaining, cancel.Token, pending => { retained = pending; cancel.Cancel(); }).ToArray());
        Assert.Equal("FDA47-1425", retained!.RuleId);
        Assert.Equal(CheckStatus.NotEvaluated, retained.Status); Assert.Empty(retained.Findings);
    }

    private sealed record FixtureData(Input Input, PackageLifecycleInspection Lifecycle, PackageStandardsContext Context);
    private static async Task<FixtureData> Fixture(string scenario, bool fullCatalog = false)
    {
        var context = await (fullCatalog ? FullContext.Value : Context.Value);
        var input = new Input();
        if (scenario is "work-short" or "work-exact") input.Limits = new() { MaxXmlNodes = scenario == "work-short" ? 1 : 2 };
        if (scenario == "owner-budget-short") input.Limits = new() { MaxXmlNodes = 1 };
        const string path = "0001/index.xml";
        var location = new ValidationLocation("0001", path, LeafId: "content", NodePath: "/root/leaf");
        var independent = scenario.StartsWith("independent-", StringComparison.Ordinal);
        var value = scenario.StartsWith("delete-", StringComparison.Ordinal) ? "delete" : "new";
        var operation = new ParsedXmlAttributeValue("operation", "operation", scenario == "operation-wrong-namespace" ? "urn:other" : "", value,
            scenario == "operation-default", 1, 1,
            independent || scenario.EndsWith("-no-raw", StringComparison.Ordinal) ? null :
            scenario.EndsWith("-normalized", StringComparison.Ordinal) ? " " + value + " " : scenario == "operation-empty-raw" ? "" : value);
        var attributes = new List<ParsedXmlAttributeValue> { operation };
        if (scenario.StartsWith("operation-duplicate", StringComparison.Ordinal)) attributes.Add(operation with { Name = "alias-operation",
            IsDefault = scenario == "operation-duplicate-default", Value = scenario == "operation-duplicate-conflict" ? "delete" : value });
        if (scenario is "operation-other-namespace" or "work-short" or "work-exact")
            attributes.Add(operation with { Name = "other:operation", NamespaceUri = "urn:other" });
        var element = new ParsedXmlElement("/root/leaf", "/root", "leaf", scenario == "owner-nonleaf" ? "other" : "leaf", scenario == "owner-namespace" ? "urn:other" : "",
            attributes, [], "", location);
        var leaf = new ParsedPackageLeaf(element.NodePath, element.ParentPath, "content", null, "Content", scenario == "operation-derived" ? "delete" : value, null,
            "content.pdf", null, null, null, null, true, false, location);
        var elements = new List<ParsedXmlElement> { element };
        var leaves = new List<ParsedPackageLeaf> { leaf };
        if (scenario == "owner-parent") leaves[0] = leaf with { ParentNodePath = "/different" };
        if (scenario is "owner-duplicate-element" or "independent-owner-conflict") elements.Add(element);
        if (scenario == "owner-missing-element") elements.Clear();
        if (scenario == "owner-duplicate-leaf") leaves.Add(leaf);
        if (independent)
        {
            var knownLocation = location with { NodePath = "/root/known", LeafId = "independent" };
            elements.Add(new("/root/known", "/root", "leaf", "leaf", "", [operation with { ExplicitValue = "new" }], [], "", knownLocation));
            var known = leaf with { NodePath = "/root/known", Id = "independent", Location = knownLocation };
            if (scenario == "independent-first") leaves.Insert(0, known); else leaves.Add(known);
        }
        var backbone = new ParsedBackbone(path, PackageValidationCatalog.UsProfile, BackboneKind.Ich, true, CheckStatus.Pass,
            null, null, null, elements, [], leaves, [], []);
        var xml = new PackageXmlInspection(scenario == "xml-input" ? new string('f', 64) : input.InputDigest,
            scenario == "xml-profile" ? PackageValidationCatalog.EuProfile : PackageValidationCatalog.UsProfile,
            scenario == "xml-assets" ? "different" : context.Assets.Digest, scenario == "xml-limits" ? "different" : input.Limits.Digest(),
            [backbone], [new("XML-OFFLINE", CheckStatus.Pass, "Complete"), new("XML-LIMITS", CheckStatus.Pass, "Complete")],
            scenario == "xml-rules" ? "different" : context.Catalog.Digest);
        var packages = new PackageInputSet(input, new(input.Manifest.ApplicationId, "0001", []), []);
        var unrelated = new PackageXmlInspection(new string('e', 64), PackageValidationCatalog.UsProfile, context.Assets.Digest,
            input.Limits.Digest(), [], [], context.Catalog.Digest);
        var lifecycle = new PackageLifecycleInspection(packages, PackageValidationCatalog.UsProfile,
            scenario == "missing-xml" ? [] : scenario == "duplicate-xml" ? [xml, xml] : scenario == "unrelated-xml" ? [unrelated, xml] : [xml], [], [], [],
            scenario == "lifecycle-rules" ? "different" : context.Catalog.Digest, scenario == "lifecycle-assets" ? "different" : context.Assets.Digest);
        if (scenario == "lifecycle-limits") input.Limits = new() { MaxXmlNodes = 1 };
        return new(input, lifecycle, context);
    }

    private sealed class Input : ICapturedPackageInput
    {
        public string SourceId => "fda1425-binding";
        public PackageSourceKind SourceKind => PackageSourceKind.Directory;
        public PackageInputManifest Manifest { get; } = new(Guid.NewGuid(), "0001", [], [], [], []);
        public string? ArchiveSha256 => null;
        public string InputDigest => Manifest.Digest;
        public PackageReadLimits Limits { get; set; } = new();
        public Stream OpenRead(string path) => throw new InvalidOperationException("Bound checksum inspection must not reopen files.");
        public Task VerifyUnchangedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
