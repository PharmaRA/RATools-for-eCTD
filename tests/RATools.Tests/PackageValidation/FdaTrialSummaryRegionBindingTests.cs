using RATools.Application.PackageValidation;
using RATools.Domain.PackageValidation;

namespace RATools.Tests.PackageValidation;

public sealed class FdaTrialSummaryRegionBindingTests
{
    [Theory]
    [InlineData("application-type", "explicit", CheckStatus.Fail)]
    [InlineData("application-type", "missing-raw", CheckStatus.NotEvaluated)]
    [InlineData("application-type", "normalized", CheckStatus.NotEvaluated)]
    [InlineData("application-type", "duplicate", CheckStatus.NotEvaluated)]
    [InlineData("application-containing-files", "missing-raw", CheckStatus.NotEvaluated)]
    [InlineData("application-containing-files", "normalized", CheckStatus.NotEvaluated)]
    [InlineData("application-containing-files", "duplicate", CheckStatus.NotEvaluated)]
    [InlineData("application-type", "default", CheckStatus.NotEvaluated)]
    [InlineData("application-type", "duplicate-conflict", CheckStatus.NotEvaluated)]
    [InlineData("application-type", "wrong-name", CheckStatus.NotEvaluated)]
    [InlineData("application-type", "wrong-namespace", CheckStatus.NotEvaluated)]
    [InlineData("application-type", "other-namespace", CheckStatus.Fail)]
    [InlineData("application-containing-files", "explicit", CheckStatus.Fail)]
    [InlineData("application-containing-files", "default", CheckStatus.NotEvaluated)]
    [InlineData("application-containing-files", "duplicate-conflict", CheckStatus.NotEvaluated)]
    [InlineData("application-containing-files", "wrong-name", CheckStatus.NotEvaluated)]
    [InlineData("application-containing-files", "wrong-namespace", CheckStatus.NotEvaluated)]
    [InlineData("application-containing-files", "other-namespace", CheckStatus.Fail)]
    public async Task ApplicationQualificationRequiresUniqueRawAttributes(string field, string variant, CheckStatus expected)
    {
        var fixture = await RawFixture(field, variant);
        var data = await PackageStudyDataInspector.InspectAsync(fixture.Packages, fixture.Lifecycle, fixture.Context);
        Assert.True(data.ScopeComplete); Assert.Single(data.Documents);
        var result = await FdaTrialSummaryRequirementRule.InspectAsync(fixture.Packages, fixture.Lifecycle, fixture.Context, 20, default);
        Assert.Equal(expected, result!.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, result.Findings.Count);
    }

    [Theory]
    [InlineData("explicit", CheckStatus.Fail)]
    [InlineData("missing-raw", CheckStatus.NotEvaluated)]
    [InlineData("normalized", CheckStatus.NotEvaluated)]
    [InlineData("duplicate", CheckStatus.NotEvaluated)]
    [InlineData("default", CheckStatus.NotEvaluated)]
    public async Task NonOwnerDeclarationAlsoRequiresExplicitEvidence(string variant, CheckStatus expected)
    {
        var fixture = await RawFixture("application-containing-files", variant, nonOwner: true);
        var result = await FdaTrialSummaryRequirementRule.InspectAsync(fixture.Packages, fixture.Lifecycle, fixture.Context, 1, default);
        Assert.Equal(expected, result!.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, result.Findings.Count);
    }

    [Theory]
    [InlineData("missing-raw")]
    [InlineData("default")]
    [InlineData("duplicate-conflict")]
    public async Task NonOwnerTypeDoesNotReplaceQualifiedPrimaryApplication(string variant)
    {
        var fixture = await RawFixture("application-type", variant, nonOwner: true);
        var result = await FdaTrialSummaryRequirementRule.InspectAsync(fixture.Packages, fixture.Lifecycle, fixture.Context, 1, default);
        Assert.Equal(CheckStatus.Fail, result!.Status); Assert.Single(result.Findings);
    }

    [Theory]
    [InlineData("explicit", 0, CheckStatus.NotEvaluated)]
    [InlineData("explicit", 1, CheckStatus.Fail)]
    [InlineData("duplicate", 1, CheckStatus.NotEvaluated)]
    public async Task RawApplicationQualificationKeepsAllowanceAndCancellation(string variant, int remaining, CheckStatus expected)
    {
        var fixture = await RawFixture("application-type", variant);
        var result = await FdaTrialSummaryRequirementRule.InspectAsync(fixture.Packages, fixture.Lifecycle, fixture.Context, remaining, default);
        Assert.Equal(expected, result!.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, result.Findings.Count);
        using var cancel = new CancellationTokenSource();
        RuleCheckResult? retained = null;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FdaTrialSummaryRequirementRule.InspectAsync(fixture.Packages,
            fixture.Lifecycle, fixture.Context, remaining, cancel.Token, pending => { retained = pending; cancel.Cancel(); }));
        Assert.Equal(CheckStatus.NotEvaluated, retained!.Status); Assert.Empty(retained.Findings);
    }

    private static async Task<(PackageInputSet Packages, PackageLifecycleInspection Lifecycle, PackageStandardsContext Context)> RawFixture(
        string field, string variant, bool nonOwner = false)
    {
        var fixture = await FdaTrialSummaryRequirementRuleTests.Fixture(nonOwner ? "owner-nda" : "missing", "m4.2.3.1");
        var xml = Assert.Single(fixture.Lifecycle.XmlInspections);
        var regional = Assert.Single(xml.Backbones, b => b.Kind == BackboneKind.UsRegional);
        var selectedApplication = nonOwner ? Assert.Single(regional.Elements,
            e => e.LocalName == "application" && e.Attribute("application-containing-files") == "false") : null;
        var selectedInformation = selectedApplication is null ? null : Assert.Single(regional.Elements,
            e => e.ParentPath == selectedApplication.NodePath && e.LocalName == "application-information");
        var altered = 0;
        var elements = regional.Elements.Select(element =>
        {
            var attributes = element.Attributes.Values.ToList();
            var index = attributes.FindIndex(a => a.LocalName == field && a.NamespaceUri.Length == 0);
            if (index >= 0 && (!nonOwner || (field == "application-containing-files"
                ? element.NodePath == selectedApplication!.NodePath : element.ParentPath == selectedInformation!.NodePath)))
            {
                altered++;
                var attribute = attributes[index];
                if (variant == "missing-raw") attributes[index] = attribute with { ExplicitValue = null };
                if (variant == "normalized") attributes[index] = attribute with { ExplicitValue = " " + attribute.Value + " " };
                if (variant == "duplicate") attributes.Add(attribute with { Name = "alias-" + field });
                if (variant == "default") attributes[index] = attribute with { IsDefault = true, ExplicitValue = null };
                if (variant == "wrong-name") attributes[index] = attribute with { Name = "alias-" + field };
                if (variant == "wrong-namespace") attributes[index] = attribute with { NamespaceUri = "urn:other" };
                if (variant is "duplicate-conflict" or "other-namespace")
                {
                    var otherValue = field == "application-type" ? "fdaat4" : attribute.Value == "true" ? "false" : "true";
                    attributes.Add(attribute with { Name = "other:" + field, NamespaceUri = variant == "other-namespace" ? "urn:other" : "",
                        Value = otherValue, ExplicitValue = otherValue });
                }
            }
            return new ParsedXmlElement(element.NodePath, element.ParentPath, element.Name, element.LocalName, element.NamespaceUri,
                attributes, element.Children, element.Text, element.Location);
        }).ToArray();
        Assert.Equal(1, altered);
        var replacement = new ParsedBackbone(regional.LogicalPath, regional.ProfileSnapshotId, regional.Kind, regional.ReadComplete,
            regional.DtdStatus, regional.DocumentTypeName, regional.SystemIdentifier, regional.PublicIdentifier, elements,
            regional.Nodes, regional.Leaves, regional.IdIndex.Values.SelectMany(ids => ids), regional.ResolvedAssets);
        var changed = new PackageXmlInspection(xml.InputDigest, xml.ProfileSnapshotId, xml.AssetManifestDigest, xml.LimitsDigest,
            xml.Backbones.Select(b => b == regional ? replacement : b), xml.Checks, xml.RulesDigest, xml.StudyTaggingFiles);
        var lifecycle = new PackageLifecycleInspection(fixture.Packages, fixture.Lifecycle.ProfileSnapshotId, [changed],
            fixture.Lifecycle.Events, fixture.Lifecycle.States, fixture.Lifecycle.Checks,
            fixture.Lifecycle.RulesDigest, fixture.Lifecycle.AssetManifestDigest);
        return (fixture.Packages, lifecycle, fixture.Context);
    }

    [Theory]
    [InlineData("valid", CheckStatus.Fail)]
    [InlineData("historical-path", CheckStatus.NotEvaluated)]
    [InlineData("uncaptured-path", CheckStatus.NotEvaluated)]
    [InlineData("wrong-profile", CheckStatus.NotEvaluated)]
    [InlineData("wrong-location", CheckStatus.NotEvaluated)]
    [InlineData("wrong-node-location", CheckStatus.NotEvaluated)]
    [InlineData("extra-root", CheckStatus.NotEvaluated)]
    [InlineData("wrong-root", CheckStatus.NotEvaluated)]
    [InlineData("wrong-root-namespace", CheckStatus.NotEvaluated)]
    [InlineData("duplicate-element", CheckStatus.NotEvaluated)]
    [InlineData("duplicate-region", CheckStatus.NotEvaluated)]
    [InlineData("unread-region", CheckStatus.NotEvaluated)]
    [InlineData("invalid-dtd", CheckStatus.NotEvaluated)]
    [InlineData("reordered", CheckStatus.Fail)]
    public async Task ApplicationTypeRequiresTheCurrentCapturedRegionalObservation(string scenario, CheckStatus expected)
    {
        var fixture = await FdaTrialSummaryRequirementRuleTests.Fixture("missing", "m4.2.3.1");
        var original = Assert.Single(fixture.Lifecycle.XmlInspections);
        var regional = Assert.Single(original.Backbones, document => document.Kind == BackboneKind.UsRegional);
        var elements = regional.Elements.Select(element => new ParsedXmlElement(element.NodePath, element.ParentPath,
            element.Name, scenario == "wrong-root" && element.ParentPath is null ? "other" : element.LocalName,
            scenario == "wrong-root-namespace" && element.ParentPath is null ? "urn:other" : element.NamespaceUri,
            element.Attributes.Values, element.Children, element.Text,
            element.Location with { LogicalPath = scenario == "wrong-location" ? "0000/m1/us/us-regional.xml" : element.Location.LogicalPath,
                NodePath = scenario == "wrong-node-location" ? "/other" : element.Location.NodePath })).ToList();
        if (scenario == "duplicate-element") elements.Add(elements[0]);
        if (scenario == "extra-root") elements.Add(new("/other", null, "other", "other", "", [], [], "",
            new("0001", regional.LogicalPath, NodePath: "/other")));
        if (scenario == "reordered") elements.Reverse();
        var replacement = new ParsedBackbone(scenario == "historical-path" ? "0000/m1/us/us-regional.xml" :
            scenario == "uncaptured-path" ? "0001/m1/us/absent.xml" : regional.LogicalPath,
            scenario == "wrong-profile" ? PackageValidationCatalog.EuProfile : regional.ProfileSnapshotId,
            regional.Kind, scenario != "unread-region" && regional.ReadComplete,
            scenario == "invalid-dtd" ? CheckStatus.Fail : regional.DtdStatus, "fda-regional:fda-regional", null, null,
            elements, [], [], [], []);
        var backbones = original.Backbones.Select(document => document == regional ? replacement : document).ToList();
        if (scenario == "duplicate-region") backbones.Add(replacement);
        var xml = new PackageXmlInspection(original.InputDigest, original.ProfileSnapshotId, original.AssetManifestDigest,
            original.LimitsDigest, backbones,
            original.Checks, original.RulesDigest, original.StudyTaggingFiles);
        var lifecycle = new PackageLifecycleInspection(fixture.Packages, fixture.Lifecycle.ProfileSnapshotId, [xml],
            fixture.Lifecycle.Events, fixture.Lifecycle.States, fixture.Lifecycle.Checks,
            fixture.Lifecycle.RulesDigest, fixture.Lifecycle.AssetManifestDigest);
        var data = await PackageStudyDataInspector.InspectAsync(fixture.Packages, lifecycle, fixture.Context);
        Assert.True(data.ScopeComplete);
        Assert.Single(data.Documents);
        var result = await FdaTrialSummaryRequirementRule.InspectAsync(fixture.Packages, lifecycle, fixture.Context, 20, default);
        Assert.Equal(expected, result!.Status);
        Assert.Equal(expected == CheckStatus.Fail ? 1 : 0, result.Findings.Count);
    }
}
