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
        const string path = "0001/index.xml";
        var location = new ValidationLocation("0001", path, LeafId: "content", NodePath: "/root/leaf");
        var element = new ParsedXmlElement("/root/leaf", "/root", "leaf", "leaf", "",
            [new("operation", "operation", "", "new", false, 1, 1, "new")], [], "", location);
        var leaf = new ParsedPackageLeaf(element.NodePath, element.ParentPath, "content", null, "Content", "new", null,
            "content.pdf", null, null, null, null, true, false, location);
        var backbone = new ParsedBackbone(path, PackageValidationCatalog.UsProfile, BackboneKind.Ich, true, CheckStatus.Pass,
            null, null, null, [element], [], [leaf], [], []);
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
