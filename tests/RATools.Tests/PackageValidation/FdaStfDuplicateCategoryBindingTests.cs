using RATools.Application.PackageValidation;
using RATools.Application.Standards;
using RATools.Domain.PackageValidation;
using RATools.Infrastructure.Persistence.InMemory;

namespace RATools.Tests.PackageValidation;

public sealed class FdaStfDuplicateCategoryBindingTests
{
    private static readonly Lazy<Task<PackageStandardsContext>> Context = new(async () =>
        PackageStandardsContext.FromSnapshot(await new StandardsSnapshotService(new InMemoryStandardsSnapshotStore(),
            new FdaEctd322StandardsProfileProvider()).CaptureAsync("us-fda-ectd-3.2.2"), selectionDate: new(2026, 11, 26)));

    [Theory]
    [InlineData("valid", CheckStatus.Fail)]
    [InlineData("duplicate-xml", CheckStatus.NotEvaluated)]
    [InlineData("wrong-rules", CheckStatus.NotEvaluated)]
    [InlineData("wrong-assets", CheckStatus.NotEvaluated)]
    [InlineData("wrong-limits", CheckStatus.NotEvaluated)]
    [InlineData("duplicate-document", CheckStatus.NotEvaluated)]
    [InlineData("duplicate-element", CheckStatus.NotEvaluated)]
    [InlineData("historical-document", CheckStatus.NotEvaluated)]
    [InlineData("element-location", CheckStatus.NotEvaluated)]
    [InlineData("budget", CheckStatus.NotEvaluated)]
    [InlineData("budget-short", CheckStatus.NotEvaluated)]
    [InlineData("budget-exact", CheckStatus.Fail)]
    [InlineData("missing-xml", CheckStatus.NotEvaluated)]
    [InlineData("wrong-lifecycle-rules", CheckStatus.NotEvaluated)]
    [InlineData("wrong-lifecycle-assets", CheckStatus.NotEvaluated)]
    [InlineData("wrong-root", CheckStatus.NotEvaluated)]
    [InlineData("wrong-root-namespace", CheckStatus.NotEvaluated)]
    [InlineData("multiple-roots", CheckStatus.NotEvaluated)]
    [InlineData("duplicate-identifier", CheckStatus.NotEvaluated)]
    [InlineData("missing-identifier", CheckStatus.NotEvaluated)]
    [InlineData("element-node-location", CheckStatus.NotEvaluated)]
    [InlineData("unread", CheckStatus.NotEvaluated)]
    [InlineData("dtd-failed", CheckStatus.NotEvaluated)]
    [InlineData("missing-name", CheckStatus.NotEvaluated)]
    [InlineData("name-namespace", CheckStatus.NotEvaluated)]
    [InlineData("realm-namespace", CheckStatus.NotEvaluated)]
    [InlineData("unknown-realm", CheckStatus.NotEvaluated)]
    [InlineData("unknown-after-fail", CheckStatus.Fail)]
    [InlineData("unread-after-fail", CheckStatus.Fail)]
    [InlineData("single", CheckStatus.Pass)]
    [InlineData("species-distinct", CheckStatus.Pass)]
    [InlineData("species-empty", CheckStatus.NotEvaluated)]
    [InlineData("species-space", CheckStatus.NotEvaluated)]
    [InlineData("species-leading", CheckStatus.NotEvaluated)]
    [InlineData("species-trailing", CheckStatus.NotEvaluated)]
    [InlineData("species-child", CheckStatus.NotEvaluated)]
    [InlineData("species-unknown-before-duplicate", CheckStatus.Fail)]
    [InlineData("species-unknown-after-duplicate", CheckStatus.Fail)]
    [InlineData("species-limited-text", CheckStatus.NotEvaluated)]
    public async Task DuplicateCategoriesRequireUniqueCurrentBoundFacts(string scenario, CheckStatus expected)
    {
        var fixture = await Fixture(scenario);
        var check = Assert.Single(FdaStfDuplicateCategoryRule.Inspect(fixture.Input, fixture.Lifecycle, fixture.Context, 10, CancellationToken.None));
        Assert.Equal(expected, check.Status);
        if (expected == CheckStatus.Fail) Assert.Single(check.Findings);
        else Assert.Empty(check.Findings);
    }

    [Theory]
    [InlineData(0, CheckStatus.NotEvaluated)]
    [InlineData(1, CheckStatus.Fail)]
    public async Task FindingAllowanceRemainsShared(int remaining, CheckStatus expected)
    {
        var fixture = await Fixture("valid");
        var check = Assert.Single(FdaStfDuplicateCategoryRule.Inspect(fixture.Input, fixture.Lifecycle, fixture.Context, remaining, CancellationToken.None));
        Assert.Equal(expected, check.Status);
        Assert.True(check.Findings.Count <= remaining);
    }

    [Fact]
    public async Task CancellationPropagates()
    {
        var fixture = await Fixture("valid");
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => FdaStfDuplicateCategoryRule.Inspect(fixture.Input, fixture.Lifecycle, fixture.Context, 10, cancellation.Token).ToArray());
    }

    [Theory]
    [InlineData("valid", CheckStatus.Fail)]
    [InlineData("single", CheckStatus.NotEvaluated)]
    [InlineData("unread", CheckStatus.NotEvaluated)]
    [InlineData("dtd-failed", CheckStatus.NotEvaluated)]
    [InlineData("hash", CheckStatus.NotEvaluated)]
    [InlineData("missing-capture", CheckStatus.NotEvaluated)]
    [InlineData("missing-root", CheckStatus.NotEvaluated)]
    [InlineData("wrong-root", CheckStatus.NotEvaluated)]
    [InlineData("wrong-name", CheckStatus.NotEvaluated)]
    [InlineData("wrong-namespace", CheckStatus.NotEvaluated)]
    [InlineData("root-path", CheckStatus.NotEvaluated)]
    [InlineData("root-node", CheckStatus.NotEvaluated)]
    [InlineData("root-sequence", CheckStatus.NotEvaluated)]
    [InlineData("duplicate-root", CheckStatus.NotEvaluated)]
    [InlineData("duplicate-candidate", CheckStatus.NotEvaluated)]
    [InlineData("ordinary-conflict", CheckStatus.NotEvaluated)]
    [InlineData("missing-dtd", CheckStatus.NotEvaluated)]
    [InlineData("missing-regional", CheckStatus.NotEvaluated)]
    [InlineData("duplicate-regional", CheckStatus.NotEvaluated)]
    [InlineData("regional-kind", CheckStatus.NotEvaluated)]
    [InlineData("regional-profile", CheckStatus.NotEvaluated)]
    [InlineData("regional-complete", CheckStatus.NotEvaluated)]
    [InlineData("regional-pass", CheckStatus.NotEvaluated)]
    [InlineData("regional-root", CheckStatus.NotEvaluated)]
    public async Task RecoveredCategoryFactsRequireIndependentQualifiedIdentity(string scenario, CheckStatus expected)
    {
        var fixture = await RecoveryFixture(scenario);
        var check = Assert.Single(FdaStfDuplicateCategoryRule.Inspect(fixture.Input, fixture.Lifecycle, fixture.Context, 10, CancellationToken.None));
        Assert.Equal(expected, check.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, check.Findings.Count);
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("duplicate-candidate")]
    [InlineData("ordinary-conflict")]
    [InlineData("unread")]
    public async Task UnknownRecoveryKeepsIndependentOrdinaryDuplicate(string scenario)
    {
        var fixture = await RecoveryFixture(scenario, independent: true);
        foreach (var remaining in new[] { 0, 1 })
        {
            var check = Assert.Single(FdaStfDuplicateCategoryRule.Inspect(fixture.Input, fixture.Lifecycle, fixture.Context, remaining, CancellationToken.None));
            Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, check.Status);
            Assert.Equal(remaining, check.Findings.Count);
            if (remaining == 1) Assert.Equal("0001/m4/study/independent.xml", Assert.Single(check.Findings).Location.LogicalPath);
        }
    }

    [Theory]
    [InlineData(21, CheckStatus.NotEvaluated)]
    [InlineData(22, CheckStatus.Fail)]
    public async Task RecoveryQualificationSharesCategoryWorkBudget(int maximumNodes, CheckStatus expected)
    {
        var fixture = await RecoveryFixture("valid", maximumNodes: maximumNodes);
        var check = Assert.Single(FdaStfDuplicateCategoryRule.Inspect(fixture.Input, fixture.Lifecycle, fixture.Context, 1, CancellationToken.None));
        Assert.Equal(expected, check.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, check.Findings.Count);
    }

    [Fact]
    public async Task RecoveredDuplicateRespectsAllowanceAndCancellation()
    {
        var fixture = await RecoveryFixture("valid");
        foreach (var remaining in new[] { 0, 1 })
        {
            var check = Assert.Single(FdaStfDuplicateCategoryRule.Inspect(fixture.Input, fixture.Lifecycle, fixture.Context, remaining, CancellationToken.None));
            Assert.Equal(remaining == 0 ? CheckStatus.NotEvaluated : CheckStatus.Fail, check.Status);
            Assert.Equal(remaining, check.Findings.Count);
        }
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => FdaStfDuplicateCategoryRule.Inspect(fixture.Input, fixture.Lifecycle, fixture.Context, 1, cancel.Token).ToArray());
    }

    private static async Task<FixtureData> RecoveryFixture(string scenario, bool independent = false, int maximumNodes = 500000)
    {
        var baseline = await Fixture(scenario == "single" ? "single" : "valid");
        var context = baseline.Context;
        var original = Assert.Single(Assert.Single(baseline.Lifecycle.XmlInspections).StudyTaggingFiles.Documents);
        var path = original.LogicalPath;
        var input = new Input(new() { MaxXmlNodes = maximumNodes }, scenario == "missing-capture" ? [] :
            [new(path, 1, new string('a', 64), new string('b', 32))]);
        var elements = original.Elements.Select(e => e.ParentPath is not null ? e : new ParsedXmlElement(e.NodePath, null,
            scenario == "wrong-name" ? "other:study" : "ectd:study", scenario == "wrong-root" ? "other" : e.LocalName,
            scenario == "wrong-namespace" ? "urn:other" : e.NamespaceUri, e.Attributes.Values, e.Children, e.Text, e.Location with
            {
                LogicalPath = scenario == "root-path" ? "0001/wrong.xml" : path,
                NodePath = scenario == "root-node" ? "/wrong" : e.NodePath,
                SequenceNumber = scenario == "root-sequence" ? "0000" : "0001"
            })).ToList();
        if (scenario == "missing-root") elements.RemoveAt(0);
        if (scenario == "duplicate-root") elements.Add(elements[0]);
        var recovered = new ParsedStudyTaggingFile(path, new string(scenario == "hash" ? 'c' : 'a', 64), scenario != "unread",
            scenario == "dtd-failed" ? CheckStatus.Fail : CheckStatus.Pass, "../../util/dtd/ich-stf-v2-2.dtd", elements, [],
            scenario == "missing-dtd" ? [] : ["stf-dtd"]);
        var regional = new ParsedBackbone(path, scenario == "regional-profile" ? PackageValidationCatalog.EuProfile : PackageValidationCatalog.UsProfile,
            scenario == "regional-kind" ? BackboneKind.Ich : BackboneKind.UsRegional, scenario == "regional-complete",
            scenario == "regional-pass" ? CheckStatus.Pass : CheckStatus.Fail, null, null, null,
            scenario == "regional-root" ? [original.Elements[0]] : [], [], [], [], []);
        var ordinary = new List<ParsedStudyTaggingFile>();
        if (scenario == "ordinary-conflict") ordinary.Add(original);
        if (independent)
        {
            const string independentPath = "0001/m4/study/independent.xml";
            ordinary.Insert(0, new(independentPath, null, true, CheckStatus.Pass, original.SystemIdentifier,
                original.Elements.Select(e => new ParsedXmlElement(e.NodePath, e.ParentPath, e.Name, e.LocalName, e.NamespaceUri,
                    e.Attributes.Values, e.Children, e.Text, e.Location with { LogicalPath = independentPath })), [], []));
        }
        var xml = new PackageXmlInspection(input.InputDigest, PackageValidationCatalog.UsProfile, context.Assets.Digest, input.Limits.Digest(),
            scenario == "missing-regional" ? [] : scenario == "duplicate-regional" ? [regional, regional] : [regional], [], context.Catalog.Digest,
            new(true, ordinary, [], scenario == "duplicate-candidate" ? [recovered, recovered] : [recovered]));
        var packages = new PackageInputSet(input, new(input.Manifest.ApplicationId, "0001", []), []);
        return new(input, new(packages, xml.ProfileSnapshotId, [xml], [], [], [], context.Catalog.Digest, context.Assets.Digest), context);
    }

    private sealed record FixtureData(Input Input, PackageLifecycleInspection Lifecycle, PackageStandardsContext Context);
    private static async Task<FixtureData> Fixture(string scenario)
    {
        var context = await Context.Value;
        var input = new Input(new() { MaxXmlNodes = scenario switch { "budget" => 1, "budget-short" => 18, "budget-exact" => 19, "species-limited-text" => 30, _ => 500000 } });
        const string path = "0001/m4/study/stf.xml";
        var elements = new List<ParsedXmlElement>
        {
            Element("/study", null, scenario == "wrong-root" ? "other" : "study", scenario == "wrong-root-namespace" ? "urn:other" : "http://www.ich.org/ectd"),
            Element("/study/id", "/study", "study-identifier"),
            Element("/study/id/category1", "/study/id", "category", attributes: [new("name", "name", "", "species", false, 3, 1, "species"), new("info-type", "info-type", "", "ich", false, 3, 10, "ich")]),
            Element("/study/id/category2", "/study/id", "category", attributes: [new("name", "name", "", "species", false, 4, 1, "species"), new("info-type", "info-type", "", "ich", false, 4, 10, "ich")])
        };
        if (scenario == "duplicate-element") elements[3] = elements[2];
        if (scenario.StartsWith("species-", StringComparison.Ordinal))
        {
            var value = scenario switch
            {
                "species-distinct" => "mouse",
                "species-empty" => "",
                "species-space" => " ",
                "species-leading" => " rat",
                "species-trailing" => "rat ",
                "species-limited-text" => new string('a', 100),
                _ => "rat"
            };
            var category = elements[3];
            elements[3] = new(category.NodePath, category.ParentPath, category.Name, category.LocalName, category.NamespaceUri,
                category.Attributes.Values, scenario == "species-child" ? [category.NodePath + "/nested"] : [], value, category.Location);
            if (scenario is "species-unknown-before-duplicate" or "species-unknown-after-duplicate")
            {
                var unknown = new ParsedXmlElement("/study/id/unknown", category.ParentPath, category.Name, category.LocalName,
                    category.NamespaceUri, category.Attributes.Values, [], "", category.Location with { NodePath = "/study/id/unknown" });
                if (scenario == "species-unknown-before-duplicate") elements.Insert(2, unknown);
                else elements.Add(unknown);
            }
        }
        if (scenario == "single") elements.RemoveAt(3);
        if (scenario == "missing-identifier") elements.RemoveAt(1);
        if (scenario == "duplicate-identifier") elements.Add(Element("/study/id2", "/study", "study-identifier"));
        if (scenario == "multiple-roots") elements.Add(Element("/other", null, "study", "http://www.ich.org/ectd"));
        if (scenario is "missing-name" or "name-namespace" or "realm-namespace" or "unknown-realm")
        {
            var attributes = elements[3].Attributes.Values.Select(attribute => attribute.Name switch
            {
                "name" when scenario == "name-namespace" => attribute with { NamespaceUri = "urn:other" },
                "info-type" when scenario == "realm-namespace" => attribute with { NamespaceUri = "urn:other" },
                "info-type" when scenario == "unknown-realm" => attribute with { Value = "eu" },
                _ => attribute
            }).Where(attribute => scenario != "missing-name" || attribute.Name != "name").ToArray();
            elements[3] = Element("/study/id/category2", "/study/id", "category", attributes: attributes);
        }
        if (scenario == "unknown-after-fail") elements.Add(Element("/study/id/category3", "/study/id", "category",
            attributes: [new("name", "name", "", "custom", false, 5, 1, "custom"), new("info-type", "info-type", "", "us", false, 5, 10, "us")]));
        var stf = new ParsedStudyTaggingFile(scenario == "historical-document" ? "0000/m4/study/stf.xml" : path, null, scenario != "unread",
            scenario == "dtd-failed" ? CheckStatus.Fail : CheckStatus.Pass, null, elements, [], []);
        var documents = new List<ParsedStudyTaggingFile> { stf };
        if (scenario == "duplicate-document") documents.Add(stf);
        if (scenario == "unread-after-fail") documents.Add(new("0001/m4/study/unread.xml", null, false, CheckStatus.NotEvaluated, null, [], [], []));
        var xml = new PackageXmlInspection(input.InputDigest, PackageValidationCatalog.UsProfile, scenario == "wrong-assets" ? "different" : context.Assets.Digest,
            scenario == "wrong-limits" ? "different" : input.Limits.Digest(), [], [], scenario == "wrong-rules" ? "different" : context.Catalog.Digest,
            new(true, documents));
        var packages = new PackageInputSet(input, new(input.Manifest.ApplicationId, "0001", []), []);
        var lifecycle = new PackageLifecycleInspection(packages, PackageValidationCatalog.UsProfile, scenario == "missing-xml" ? [] : scenario == "duplicate-xml" ? [xml, xml] : [xml], [], [], [],
            scenario == "wrong-lifecycle-rules" ? "different" : context.Catalog.Digest, scenario == "wrong-lifecycle-assets" ? "different" : context.Assets.Digest);
        return new(input, lifecycle, context);

        ParsedXmlElement Element(string node, string? parent, string name, string ns = "", ParsedXmlAttributeValue[]? attributes = null) =>
            new(node, parent, name, name, ns, attributes ?? [], [], "rat", new("0001", scenario == "element-location" ? "0000/m4/study/stf.xml" : path,
                NodePath: scenario == "element-node-location" ? "/different" : node));
    }

    private sealed class Input(PackageReadLimits limits, IEnumerable<PackageInputFile>? files = null) : ICapturedPackageInput
    {
        public string SourceId => "fda1362-binding";
        public PackageSourceKind SourceKind => PackageSourceKind.Directory;
        public PackageInputManifest Manifest { get; } = new(Guid.NewGuid(), "0001", files ?? [], [], [], []);
        public string? ArchiveSha256 => null;
        public string InputDigest => Manifest.Digest;
        public PackageReadLimits Limits { get; } = limits;
        public Stream OpenRead(string path) => throw new InvalidOperationException("Duplicate-category inspection must not reopen files.");
        public Task VerifyUnchangedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
