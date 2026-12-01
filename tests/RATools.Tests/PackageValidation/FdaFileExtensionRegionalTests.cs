using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using RATools.Application.PackageValidation;
using RATools.Application.Standards;
using RATools.Domain.PackageValidation;
using RATools.Domain.Standards;
using RATools.Infrastructure.Persistence.InMemory;

namespace RATools.Tests.PackageValidation;

public sealed class FdaFileExtensionRegionalTests
{
    private const string RuleId = "FDA47-1255";

    [Theory]
    [InlineData("same.csv", false)]
    [InlineData("same.zip", false)]
    [InlineData("m5/same.CSV", true)]
    [InlineData("m5/same.ZIP", true)]
    public async Task ModuleFiveOnlyDataFormatsAreExcludedFromRegionalLeaves(string name, bool nodeExtension)
    {
        var fixture = await Fixture(name, extension: nodeExtension);
        var regional = Assert.Single(Assert.Single(fixture.Lifecycle.XmlInspections).Backbones, item => item.Kind == BackboneKind.UsRegional);
        Assert.True(regional.ReadComplete);
        Assert.Equal(CheckStatus.Pass, regional.DtdStatus);
        Assert.Single(regional.Leaves);
        var check = Direct(fixture);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal(name, finding.Actual);
        Assert.Equal("0001/m1/us/us-regional.xml", finding.Location.LogicalPath);
        Assert.Contains("m1-regional", finding.Location.NodePath);
    }

    [Theory]
    [InlineData("txt")]
    [InlineData("xlsx")]
    [InlineData("xpt")]
    [InlineData("svg")]
    public async Task RegionalExcludedFormatProducesLocatedFailure(string extension)
    {
        var fixture = await Fixture("same." + extension);
        var regional = Assert.Single(Assert.Single(fixture.Lifecycle.XmlInspections).Backbones, item => item.Kind == BackboneKind.UsRegional);
        Assert.True(regional.ReadComplete); Assert.Equal(CheckStatus.Pass, regional.DtdStatus);
        Assert.Single(regional.Leaves);
        var files = await new PackageFileInspector(standards: fixture.Context).InspectAsync(fixture.Input, fixture.Lifecycle);
        var check = Assert.Single(files.Checks, item => item.RuleId == RuleId);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal("0001/m1/us/us-regional.xml", finding.Location.LogicalPath);
        Assert.Contains("m1-2-cover-letters", finding.Location.NodePath);
        Assert.Equal(ValidationSeverity.Warning, finding.Severity);
    }

    [Theory]
    [InlineData("txt", false)]
    [InlineData("xls", false)]
    [InlineData("xlsx", false)]
    [InlineData("xpt", false)]
    [InlineData("svg", false)]
    [InlineData("txt", true)]
    [InlineData("xls", true)]
    [InlineData("xlsx", true)]
    [InlineData("xpt", true)]
    [InlineData("svg", true)]
    public async Task RegionalFiveExclusionsKeepActualModuleAndNodeExtensions(string extension, bool nodeExtension)
    {
        var fixture = await Fixture("m3/same." + extension, extension: nodeExtension);
        var regional = Assert.Single(Assert.Single(fixture.Lifecycle.XmlInspections).Backbones, item => item.Kind == BackboneKind.UsRegional);
        Assert.Equal(CheckStatus.Pass, regional.DtdStatus);
        var check = Direct(fixture);
        Assert.Equal(CheckStatus.Fail, check.Status);
        var finding = Assert.Single(check.Findings);
        Assert.Equal("m3/same." + extension, finding.Actual);
        Assert.Contains("m1-regional", finding.Location.NodePath);
    }

    [Theory]
    [InlineData("same.TXT", "same.TXT", true, CheckStatus.Fail)]
    [InlineData("same.txt", "same.%74xt", true, CheckStatus.Fail)]
    [InlineData("same.txt", "same.txt#section", true, CheckStatus.Fail)]
    [InlineData("same.txt", "same.txt?query", true, CheckStatus.Pass)]
    [InlineData("same.txt", "../../../0000/same.txt", true, CheckStatus.Pass)]
    [InlineData("same.txt", "https://example.invalid/same.txt", true, CheckStatus.Pass)]
    [InlineData("same.txt", "same.txt", false, CheckStatus.Pass)]
    public async Task RegionalExclusionsKeepCaptureAndReferenceSemantics(string name, string href, bool captured, CheckStatus expected)
    {
        var fixture = await Fixture(name, href: href, captured: captured);
        var check = Direct(fixture);
        // Pass here is the unchanged ICH-only local result, not regional permission.
        Assert.Equal(expected, check.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, check.Findings.Count);
    }

    [Theory]
    [InlineData("same.pdf")]
    [InlineData("same.docx")]
    [InlineData("same.xml")]
    [InlineData("same.html")]
    [InlineData("same.unknown")]
    public async Task OtherRegionalRowsAreNotGrantedPermission(string name)
    {
        var fixture = await Fixture(name);
        var delivery = await new PackageDeliveryInspector(new NoPdfInspection(), standards: fixture.Context)
            .InspectAsync(fixture.Input, PackageValidationCatalog.UsProfile);
        Assert.Empty(Assert.Single(delivery.Checks, item => item.RuleId == RuleId).Findings);
        Assert.Equal(ImplementationStatus.Partial, fixture.Context.Catalog.Rules[RuleId].ImplementationStatus);
        Assert.Equal(CheckStatus.NotEvaluated, Assert.Single(delivery.CreateReport(PackageValidationMode.Development).Coverage,
            item => item.RuleId == RuleId).CheckStatus);
    }

    [Theory]
    [InlineData("new", 1)]
    [InlineData("replace", 1)]
    [InlineData("append", 1)]
    [InlineData("delete", 0)]
    public async Task RegionalExclusionsOnlyUseActiveLeaves(string operation, int count)
    {
        var fixture = await Fixture("same.txt", operation: operation);
        Assert.Equal(count, Direct(fixture).Findings.Count);
    }

    [Theory]
    [InlineData("2025-08-20", null, CheckStatus.Fail)]
    [InlineData("2025-08-19", null, CheckStatus.NotEvaluated)]
    [InlineData(null, null, CheckStatus.NotEvaluated)]
    [InlineData("2008-03-09", null, CheckStatus.NotApplicable)]
    [InlineData("2025-08-20", "2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c", CheckStatus.NotEvaluated)]
    [InlineData("2025-08-20", "8d5b4f2ef220c16324d83e44cc50595e087ccd44d1db42ebcca4084976abae6b", CheckStatus.NotEvaluated)]
    public async Task RegionalExclusionsKeepBothSourcesAndRevisionDate(string? date, string? missing, CheckStatus expected)
    {
        var fixture = await Fixture("same.txt", date, missing);
        Assert.Equal(expected, Direct(fixture).Status);
    }

    [Theory]
    [InlineData("unread")]
    [InlineData("dtd")]
    [InlineData("pin")]
    [InlineData("profile")]
    [InlineData("doctype")]
    [InlineData("root")]
    [InlineData("namespace")]
    [InlineData("version")]
    [InlineData("element-location")]
    [InlineData("duplicate-element")]
    [InlineData("duplicate-child")]
    [InlineData("disconnected")]
    [InlineData("module-namespace")]
    [InlineData("duplicate-regional")]
    [InlineData("duplicate-xml")]
    [InlineData("wrong-rules")]
    [InlineData("wrong-assets")]
    [InlineData("wrong-limits")]
    [InlineData("stf-conflict")]
    [InlineData("recovered-conflict")]
    [InlineData("duplicate-leaf")]
    [InlineData("leaf-location")]
    [InlineData("leaf-parent")]
    [InlineData("default-id")]
    [InlineData("default-operation")]
    [InlineData("default-href")]
    [InlineData("raw-href")]
    [InlineData("duplicate-href")]
    public async Task RegionalExclusionsRequireBoundCompleteUniqueOriginalFacts(string scenario)
    {
        var fixture = await Fixture("same.txt");
        Assert.Empty(Direct(fixture with { Lifecycle = Mutate(fixture, scenario) }).Findings);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task RegionalExclusionsHonorAllowanceAndCancellation(int remaining)
    {
        var fixture = await Fixture("same.txt");
        Assert.Equal(remaining, Direct(fixture, remaining).Findings.Count);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => FdaFileExtensionRule.Inspect(fixture.Input.Packages.Target,
            fixture.Lifecycle, fixture.Context, 10, cancellation.Token).ToArray());
    }

    [Fact]
    public async Task RegionalBudgetExhaustionCannotCreateFailure()
    {
        var fixture = await Fixture("same.txt", limits: new() { MaxXmlNodes = 1 });
        Assert.Empty(Direct(fixture).Findings);
    }

    [Fact]
    public async Task QualifiedRegionalFailureDoesNotRequireUnrelatedIchReadSuccess()
    {
        var fixture = await Fixture("same.txt"); var xml = Assert.Single(fixture.Lifecycle.XmlInspections);
        var ich = Assert.Single(xml.Backbones, item => item.Kind == BackboneKind.Ich);
        var changed = new ParsedBackbone(ich.LogicalPath, ich.ProfileSnapshotId, ich.Kind, false, CheckStatus.NotEvaluated,
            ich.DocumentTypeName, ich.SystemIdentifier, ich.PublicIdentifier, ich.Elements, ich.Nodes, ich.Leaves,
            ich.IdIndex.Values.SelectMany(value => value), ich.ResolvedAssets);
        var modified = new PackageXmlInspection(xml.InputDigest, xml.ProfileSnapshotId, xml.AssetManifestDigest, xml.LimitsDigest,
            xml.Backbones.Select(item => item == ich ? changed : item), xml.Checks, xml.RulesDigest, xml.StudyTaggingFiles);
        var lifecycle = new PackageLifecycleInspection(fixture.Input.Packages, fixture.Lifecycle.ProfileSnapshotId, [modified], [], [], [],
            fixture.Context.Catalog.Digest, fixture.Context.Assets.Digest);
        Assert.Equal(CheckStatus.Fail, Direct(fixture with { Lifecycle = lifecycle }).Status);
    }

    private static RuleCheckResult Direct(FixtureData fixture, int remaining = 10) => Assert.Single(FdaFileExtensionRule.Inspect(
        fixture.Input.Packages.Target, fixture.Lifecycle, fixture.Context, remaining, CancellationToken.None));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task RegionalAndIchFailuresShareOneFindingAllowance(int remaining)
    {
        var fixture = await Fixture("same.txt", ichFailure: true);
        var xml = Assert.Single(fixture.Lifecycle.XmlInspections);
        Assert.All(xml.Backbones, item => Assert.Equal(CheckStatus.Pass, item.DtdStatus));
        var check = Direct(fixture, remaining);
        Assert.Equal(remaining, check.Findings.Count);
        if (remaining > 0) Assert.Equal("0001/index.xml", check.Findings[0].Location.LogicalPath);
        if (remaining == 2) Assert.Equal("0001/m1/us/us-regional.xml", check.Findings[1].Location.LogicalPath);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnknownRegionalLeafDoesNotHideIndependentFailure(bool independentFirst)
    {
        var fixture = await Fixture("same.txt", secondLeaf: true, independentFirst: independentFirst);
        var changed = fixture with { Lifecycle = Mutate(fixture, "first-raw-href") };
        Assert.Equal("independent", Assert.Single(Direct(changed, 1).Findings).Location.LeafId);
    }

    private static PackageLifecycleInspection Mutate(FixtureData fixture, string scenario)
    {
        var xml = Assert.Single(fixture.Lifecycle.XmlInspections);
        var regional = Assert.Single(xml.Backbones, item => item.Kind == BackboneKind.UsRegional);
        var elements = regional.Elements.Select(element =>
        {
            var attributes = element.Attributes.Values.Select(attribute => attribute with
            {
                IsDefault = attribute.IsDefault || element.LocalName == "leaf" && scenario == "default-" + (attribute.LocalName == "ID" ? "id" : attribute.LocalName),
                ExplicitValue = element.LocalName == "leaf" && attribute.LocalName == "href" &&
                    (scenario == "raw-href" || scenario == "first-raw-href" && element.Attribute("ID") == "format-leaf") ? "different.txt" : attribute.ExplicitValue,
                Value = element.ParentPath is null && attribute.LocalName == "dtd-version" && scenario == "version" ? "3.2" : attribute.Value
            }).ToList();
            if (element.LocalName == "leaf" && scenario == "duplicate-href") attributes.Add(attributes.Single(attribute => attribute.LocalName == "href") with { Name = "alias:href" });
            return new ParsedXmlElement(element.NodePath, scenario == "disconnected" && element.LocalName == "leaf" ? "/missing" : element.ParentPath,
                scenario == "root" && element.ParentPath is null ? "other" : element.Name,
                scenario == "root" && element.ParentPath is null ? "other" : element.LocalName,
                scenario == "namespace" && element.ParentPath is null || scenario == "module-namespace" && element.LocalName == "m1-regional" ? "urn:other" : element.NamespaceUri,
                attributes, scenario == "duplicate-child" && element.Children.Count > 0 ? element.Children.Concat([element.Children[0]]) : element.Children,
                element.Text, scenario == "element-location" && element.LocalName == "leaf" ? element.Location with { LogicalPath = "0000/other.xml" } : element.Location);
        }).ToList();
        if (scenario == "duplicate-element") elements.Add(elements[0]);
        var leaves = regional.Leaves.Select(leaf => leaf with
        {
            ParentNodePath = scenario == "leaf-parent" ? "/missing" : leaf.ParentNodePath,
            Location = scenario == "leaf-location" ? leaf.Location with { LeafId = "other" } : leaf.Location
        }).ToList();
        if (scenario == "duplicate-leaf") leaves.Add(leaves[0]);
        var changed = new ParsedBackbone(regional.LogicalPath, scenario == "profile" ? PackageValidationCatalog.IchProfile : regional.ProfileSnapshotId,
            regional.Kind, scenario != "unread", scenario == "dtd" ? CheckStatus.Fail : regional.DtdStatus,
            scenario == "doctype" ? "other" : regional.DocumentTypeName, regional.SystemIdentifier, regional.PublicIdentifier,
            elements, regional.Nodes, leaves, regional.IdIndex.Values.SelectMany(value => value), scenario == "pin" ? [] : regional.ResolvedAssets);
        var backbones = xml.Backbones.Select(item => item == regional ? changed : item).ToList();
        if (scenario == "duplicate-regional") backbones.Add(changed);
        var conflicting = new ParsedStudyTaggingFile(regional.LogicalPath, null, false, CheckStatus.NotEvaluated, null, [], [], []);
        var stf = scenario == "stf-conflict" ? new PackageStfInspection(true, [conflicting]) : scenario == "recovered-conflict"
            ? new PackageStfInspection(true, [], regionalMisclassificationCandidates: [conflicting]) : xml.StudyTaggingFiles;
        var modified = new PackageXmlInspection(xml.InputDigest, xml.ProfileSnapshotId,
            scenario == "wrong-assets" ? "other" : xml.AssetManifestDigest, scenario == "wrong-limits" ? "other" : xml.LimitsDigest,
            backbones, xml.Checks, scenario == "wrong-rules" ? "other" : xml.RulesDigest, stf);
        return new(fixture.Input.Packages, fixture.Lifecycle.ProfileSnapshotId, scenario == "duplicate-xml" ? [modified, modified] : [modified],
            [], [], [], fixture.Context.Catalog.Digest, fixture.Context.Assets.Digest);
    }

    private sealed class NoPdfInspection : IPackagePdfInspector
    {
        public string EngineVersion => "regional-format-no-pdf";
        public PackagePdfFacts Inspect(Stream stream, string path, PackageReadLimits limits, CancellationToken token) =>
            new(new("1.4", false, false, true, true, [], false, [], PageCount: 1), [], [], false, false, []);
    }

    private sealed record FixtureData(PackageDeliveryInput Input, PackageLifecycleInspection Lifecycle, PackageStandardsContext Context);

    private static async Task<FixtureData> Fixture(string name, string? date = "2025-08-20", string? missingHash = null,
        string? href = null, string operation = "new", bool captured = true, bool extension = false, PackageReadLimits? limits = null,
        bool ichFailure = false, bool secondLeaf = false, bool independentFirst = false)
    {
        var snapshot = await new StandardsSnapshotService(new InMemoryStandardsSnapshotStore(), new FdaEctd322StandardsProfileProvider()).CaptureAsync("us-fda-ectd-3.2.2");
        if (missingHash is not null)
        {
            Assert.Contains(snapshot.Resources, item => item.Sha256 == missingHash);
            snapshot = StandardsProfileSnapshot.Create(snapshot.Descriptor with { Provenance = snapshot.Descriptor.Provenance.Where(item => item.Sha256 != missingHash).ToArray() },
                snapshot.Resources.Where(item => item.Sha256 != missingHash), snapshot.AcquiredUtc);
        }
        var context = PackageStandardsContext.FromSnapshot(snapshot, selectionDate: date is null ? null : DateOnly.Parse(date, CultureInfo.InvariantCulture));
        var capture = new Capture(name, href ?? name, operation, captured, extension, limits ?? new(), ichFailure, secondLeaf, independentFirst);
        var packages = new PackageInputSet(capture, new(capture.Manifest.ApplicationId, "0001", []), []);
        var lifecycle = await new PackageLifecycleInspector(standards: context).InspectAsync(packages, PackageValidationCatalog.UsProfile);
        return new(new(packages), lifecycle, context);
    }

    private sealed class Capture : ICapturedPackageInput
    {
        private readonly Dictionary<string, byte[]> _files;
        public Capture(string name, string href, string operation, bool captured, bool extension, PackageReadLimits limits,
            bool ichFailure, bool secondLeaf, bool independentFirst)
        {
            Limits = limits; var app = Guid.NewGuid(); var bytes = Encoding.ASCII.GetBytes("synthetic format fixture");
            var regional = XDocument.Parse(Fda47AttributeRulesTests.Valid());
            var leaf = new XElement("leaf", new XAttribute("ID", "format-leaf"), new XAttribute("operation", operation),
                new XAttribute("checksum-type", "md5"), new XAttribute("checksum", Hash(bytes, true)),
                new XAttribute(XName.Get("href", "http://www.w3c.org/1999/xlink"), href), new XElement("title", "Format"));
            var cover = new XElement("m1-2-cover-letters", extension
                ? new XElement("node-extension", new XAttribute("ID", "format-extension"), new XElement("title", "Custom"), leaf) : leaf);
            if (secondLeaf)
            {
                var independent = new XElement(leaf); independent.SetAttributeValue("ID", "independent");
                if (independentFirst) cover.AddFirst(independent); else cover.Add(independent);
            }
            regional.Descendants("m1-regional").Single().Add(cover);
            var text = regional.ToString(SaveOptions.DisableFormatting);
            var original = new PackageRegionalInspectionTests.MemoryInput(app, "0001", text, PackageValidationCatalog.UsProfile);
            _files = original.Manifest.Files.ToDictionary(file => file.LogicalPath, file =>
            { using var stream = original.OpenRead(file.LogicalPath); using var output = new MemoryStream(); stream.CopyTo(output); return output.ToArray(); }, StringComparer.Ordinal);
            var index = XDocument.Parse(Encoding.UTF8.GetString(_files["0001/index.xml"]));
            var regionalReference = index.Descendants("leaf").Single();
            regionalReference.SetAttributeValue("checksum", Hash(_files["0001/m1/us/us-regional.xml"], true));
            regionalReference.SetAttributeValue("checksum-type", "md5");
            if (ichFailure)
            {
                var content = new XElement(leaf); content.SetAttributeValue("ID", "ich-failure");
                content.SetAttributeValue(XName.Get("href", "http://www.w3c.org/1999/xlink"), "m1/us/" + name);
                index.Root!.Add(new XElement("m2-common-technical-document-summaries", new XElement("m2-5-clinical-overview", content)));
            }
            _files["0001/index.xml"] = Encoding.UTF8.GetBytes(index.ToString(SaveOptions.DisableFormatting));
            if (captured) _files["0001/m1/us/" + name] = bytes;
            Manifest = new(app, "0001", _files.Select(file => new PackageInputFile(file.Key, file.Value.Length, Hash(file.Value, false), Hash(file.Value, true))), [], [], []);
        }
        private static string Hash(byte[] value, bool md5) => Convert.ToHexString(md5 ? MD5.HashData(value) : SHA256.HashData(value)).ToLowerInvariant();
        public string SourceId => "regional-format-fixture";
        public PackageSourceKind SourceKind => PackageSourceKind.Directory;
        public PackageInputManifest Manifest { get; }
        public string? ArchiveSha256 => null;
        public string InputDigest => Manifest.Digest;
        public PackageReadLimits Limits { get; }
        public Stream OpenRead(string path) => new MemoryStream(_files[path], false);
        public Task VerifyUnchangedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
