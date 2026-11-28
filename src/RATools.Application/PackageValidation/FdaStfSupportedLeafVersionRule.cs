using RATools.Application.Standards;
using RATools.Domain.Ctd;
using RATools.Domain.PackageValidation;

namespace RATools.Application.PackageValidation;

internal static class FdaStfSupportedLeafVersionRule
{
    internal const string RuleId = "FDA47-1782";
    internal static RuleCheckResult? Inspect(PackageInputSet packages, PackageLifecycleInspection lifecycle,
        PackageStandardsContext context, int remaining, CancellationToken cancellationToken, Action<RuleCheckResult>? retainProgress = null)
    {
        var rule = context.Catalog.ForProfile(lifecycle.ProfileSnapshotId).SingleOrDefault(item => item.InternalRuleId == RuleId);
        if (rule is null) return null;
        retainProgress?.Invoke(Unknown("The known STF 2.2 declaration inspection did not complete."));
        cancellationToken.ThrowIfCancellationRequested();
        if (rule.AuthorityRuleId != "1782" || rule.RuleVersion != "4.7.1" || rule.SourceId != "fda-validation-criteria-4.7" ||
            !context.Catalog.Sources.TryGetValue(rule.SourceId, out var source) || source.Kind != RuleSourceKind.RegulatorySpecification ||
            source.Version != "4.7" || source.VerificationStatus != "Verified" || source.Sha256 != "2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c" ||
            !context.HasArchivedOfficialSource(source) || context.SelectionDate is null)
            return Unknown("FDA 1782 requires the archived criteria and an explicit selection date.");
        if (context.SelectionDate < new DateOnly(2008, 3, 10))
            return new(RuleId, CheckStatus.NotApplicable, "The selected date precedes the effective date of FDA 1782.");
        if (!context.HasArchivedOfficialSource(BundledOfficialSources.StfSpecification))
            return Unknown("The captured STF specification is required.");
        if (lifecycle.InputDigest != packages.Target.InputDigest || lifecycle.HistoryManifestDigest != packages.Baseline.Digest ||
            lifecycle.LimitsDigest != packages.Target.Limits.Digest() || lifecycle.RulesDigest != context.Catalog.Digest ||
            lifecycle.AssetManifestDigest != context.Assets.Digest)
            return Unknown("Lifecycle facts must be bound to the selected capture, history, rules, assets and limits.");

        var bindings = PackageStfBindingReader.Read(packages, lifecycle, context, cancellationToken);
        var incomplete = !bindings.TargetScopeComplete;
        var applicable = false;
        var findings = new List<ValidationFinding>();
        var seen = new HashSet<LeafAddress>();
        var work = packages.Target.Limits.MaxXmlNodes;
        try
        {
            var indices = new List<ParsedBackbone>();
            PackageXmlInspection? targetXml = null;
            var observations = new Dictionary<(string Digest, string Path), int>();
            foreach (var xml in lifecycle.XmlInspections)
            {
                Tick();
                foreach (var stf in xml.StudyTaggingFiles.Documents)
                {
                    Tick();
                    var key = (xml.InputDigest, stf.LogicalPath);
                    observations[key] = observations.GetValueOrDefault(key) + 1;
                }
                foreach (var stf in xml.StudyTaggingFiles.RegionalMisclassificationCandidates)
                {
                    Tick();
                    var key = (xml.InputDigest, stf.LogicalPath);
                    observations[key] = observations.GetValueOrDefault(key) + 1;
                }
                if (xml.InputDigest != packages.Target.InputDigest || xml.ProfileSnapshotId != lifecycle.ProfileSnapshotId) continue;
                if (targetXml is not null || xml.RulesDigest != context.Catalog.Digest || xml.AssetManifestDigest != context.Assets.Digest ||
                    xml.LimitsDigest != packages.Target.Limits.Digest()) return Unknown("A unique bound target XML observation is required.");
                targetXml = xml;
                foreach (var document in xml.Backbones)
                {
                    Tick();
                    if (document.Kind == BackboneKind.Ich && document.LogicalPath == packages.Target.Manifest.SequenceNumber + "/index.xml") indices.Add(document);
                }
            }
            if (targetXml is null || indices.Count != 1 || indices[0].ProfileSnapshotId != lifecycle.ProfileSnapshotId)
                return Unknown("A unique frozen target ICH backbone is required.");
            var index = indices[0];
            var elements = new Dictionary<string, ParsedXmlElement>(StringComparer.Ordinal);
            var ids = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var element in index.Elements)
            {
                Tick();
                if (!elements.TryAdd(element.NodePath, element)) return Unknown("Target element identities are ambiguous.");
                foreach (var attribute in element.Attributes.Values)
                {
                    Tick();
                    if (attribute.Name is "ID" or "xml:id") ids[attribute.Value] = ids.GetValueOrDefault(attribute.Value) + 1;
                }
            }
            var stfs = new Dictionary<string, VersionTarget>(StringComparer.Ordinal);
            foreach (var document in bindings.Documents)
            {
                Tick();
                if (!stfs.TryAdd(document.Document.LogicalPath, new(document.Document, document.InputDigest, document.SourceId, false)))
                    return Unknown("STF identities are ambiguous.");
            }
            if (targetXml.StudyTaggingFiles.RegionalMisclassificationCandidates.Count > 0)
            {
                incomplete = true; // Recovery never qualifies the ordinary STF inventory or the regional backbone.
                var files = new Dictionary<string, PackageInputFile>(StringComparer.Ordinal);
                foreach (var file in packages.Target.Manifest.Files)
                {
                    Tick();
                    if (!files.TryAdd(file.LogicalPath, file)) return Unknown("Captured file identities are ambiguous.");
                }
                foreach (var document in targetXml.StudyTaggingFiles.RegionalMisclassificationCandidates)
                {
                    Tick();
                    if (observations.GetValueOrDefault((packages.Target.InputDigest, document.LogicalPath)) != 1 ||
                        !document.LogicalPath.StartsWith(packages.Target.Manifest.SequenceNumber + "/", StringComparison.Ordinal) ||
                        !files.TryGetValue(document.LogicalPath, out var captured) || captured.Sha256 != document.CapturedSha256 ||
                        !QualifiedRecovery(document)) continue;
                    stfs.TryAdd(document.LogicalPath, new(document, packages.Target.InputDigest, packages.Target.SourceId, true));
                }
            }
            foreach (var element in elements.Values)
            {
                Tick();
                if (!Plain(element, "leaf") || Explicit(element, "operation", "") == "delete") continue;
                var href = Explicit(element, "href", "http://www.w3c.org/1999/xlink");
                PackageReference reference;
                try { reference = PackageLogicalPath.ResolveReference(index.LogicalPath, href!); }
                catch (ArgumentException) { incomplete = true; continue; }
                if (reference.LogicalPath is not { } path || !stfs.TryGetValue(path, out var bound)) continue;
                var document = bound.Document;
                var roots = new List<ParsedXmlElement>();
                foreach (var observed in document.Elements) { Tick(); if (observed.ParentPath is null) roots.Add(observed); }
                var id = Explicit(element, "ID", "");
                LeafAddress address;
                try { address = new(packages.Target.Manifest.ApplicationId, packages.Target.Manifest.SequenceNumber, "index.xml", id!); }
                catch (Exception error) when (error is ArgumentException or System.Xml.XmlException) { incomplete = true; continue; }
                if (roots.Count != 1 || roots[0] is not { Name: "ectd:study", LocalName: "study", NamespaceUri: "http://www.ich.org/ectd" } ||
                    ids.GetValueOrDefault(id!) != 1 || !QualifiedHeading(element, bound.Recovered) ||
                    Explicit(element, "operation", "") is not ("new" or "append" or "replace") ||
                    reference.Query is not null || reference.Fragment is not null || observations.GetValueOrDefault((bound.InputDigest, path)) != 1 ||
                    bound.Recovered && !QualifiedRecoveredOwner(element, address, href))
                { incomplete = true; continue; }
                incomplete |= !document.ReadComplete || document.DtdStatus != CheckStatus.Pass;
                if (!seen.Add(address)) continue;
                var selected = context.ForSequence(path.Split('/')[0]);
                if (!selected.Assets.Assets.TryGetValue("stf-dtd", out var asset) || asset.Sha256 != "e6d47695501e263534a89a2b7bf7018c92e12a11c3dd82fc1d0c462bfa52c81f" ||
                    !document.ResolvedAssets.Contains("stf-dtd") || roots[0].Attributes.GetValueOrDefault("dtd-version") is not
                        { LocalName: "dtd-version", NamespaceUri.Length: 0, Value: "2.2" })
                { incomplete = true; continue; }
                var version = element.Attributes.GetValueOrDefault("version");
                if (version is not null && (version is not { LocalName: "version", NamespaceUri.Length: 0, IsDefault: false } ||
                    Attribute(element, "version", "") != version))
                { incomplete = true; continue; }
                // Missing/blank declarations belong to 1748. For an established actual 2.2 STF,
                // any other nonblank value is known to violate the exact FDA marker, not merely
                // unknown syntax. This does not establish support status for other STF versions.
                if (string.IsNullOrWhiteSpace(version?.Value)) continue;
                applicable = true;
                if (version.Value == "STF Version 2.2") continue;
                if (remaining <= 0) { incomplete = true; continue; }
                remaining--;
                findings.Add(new(RuleId, CheckStatus.Fail, rule.Severity, RuleId,
                    "A reference to this established STF 2.2 file does not use the exact FDA-required version marker.",
                    element.Location with { LeafId = id, FieldPath = "@version", Files = [new(packages.Target.SourceId, index.LogicalPath), new(bound.SourceId, path)] },
                    Expected: "STF Version 2.2", Actual: version.Value));
                retainProgress?.Invoke(new(RuleId, CheckStatus.Fail, "An incorrect marker for an established STF 2.2 reference is known; other support branches remain unqualified.", findings.ToArray()));
            }

            bool QualifiedRecovery(ParsedStudyTaggingFile document)
            {
                if (!context.Assets.Assets.TryGetValue("stf-dtd", out var asset) ||
                    asset.Sha256 != "e6d47695501e263534a89a2b7bf7018c92e12a11c3dd82fc1d0c462bfa52c81f" ||
                    asset.LogicalPath != "util/dtd/ich-stf-v2-2.dtd") return false;
                ParsedBackbone? regional = null;
                foreach (var backbone in targetXml.Backbones)
                {
                    Tick();
                    if (backbone.LogicalPath != document.LogicalPath) continue;
                    if (regional is not null) return false;
                    regional = backbone;
                }
                if (regional is null || regional.Kind != BackboneKind.UsRegional || regional.ProfileSnapshotId != lifecycle.ProfileSnapshotId ||
                    regional.ReadComplete || regional.DtdStatus == CheckStatus.Pass || regional.Elements.Count != 0) return false;
                var pinned = false;
                foreach (var resolved in document.ResolvedAssets) { Tick(); if (resolved == "stf-dtd") pinned = true; }
                ParsedXmlElement? root = null;
                var paths = new HashSet<string>(StringComparer.Ordinal);
                foreach (var element in document.Elements)
                {
                    Tick();
                    if (!paths.Add(element.NodePath)) return false;
                    if (element.ParentPath is not null) continue;
                    if (root is not null) return false;
                    root = element;
                }
                return pinned && root is { Name: "ectd:study", LocalName: "study", NamespaceUri: "http://www.ich.org/ectd" } &&
                    root.Location.SequenceNumber == packages.Target.Manifest.SequenceNumber && root.Location.LogicalPath == document.LogicalPath &&
                    root.Location.NodePath == root.NodePath && Attribute(root, "dtd-version", "") is { Name: "dtd-version", Value: "2.2" };
            }

            bool QualifiedRecoveredOwner(ParsedXmlElement element, LeafAddress address, string? href)
            {
                if (!index.ReadComplete || index.DtdStatus != CheckStatus.Pass ||
                    element.Location.SequenceNumber != address.SequenceNumber || element.Location.LogicalPath != index.LogicalPath ||
                    element.Location.NodePath != element.NodePath || !index.IdIndex.TryGetValue(address.LeafId, out var identities) ||
                    identities.Count != 1 || !identities[0].IsLeaf || identities[0].NodePath != element.NodePath) return false;
                ParsedPackageLeaf? owner = null;
                foreach (var leaf in index.Leaves)
                {
                    Tick();
                    if (leaf.NodePath != element.NodePath) continue;
                    if (owner is not null) return false;
                    owner = leaf;
                }
                return owner is { IsRegionalReference: true } && owner.Address == address && owner.Id == address.LeafId &&
                    owner.ParentNodePath == element.ParentPath && owner.Href == href && owner.Operation == Explicit(element, "operation", "");
            }

            bool QualifiedHeading(ParsedXmlElement current, bool recovered)
            {
                var visited = new HashSet<string>(StringComparer.Ordinal);
                ParsedXmlElement? Parent()
                {
                    Tick();
                    if (!visited.Add(current.NodePath) || current.ParentPath is not { } parentPath || !elements.TryGetValue(parentPath, out var parent)) return null;
                    var contains = false;
                    foreach (var child in parent.Children) { Tick(); if (child == current.NodePath) contains = true; }
                    if (!contains) return null;
                    current = parent;
                    return parent;
                }
                var heading = Parent();
                while (heading is not null && Plain(heading, "node-extension")) heading = Parent();
                if (heading is null || heading.NamespaceUri.Length != 0 || !context.NodeSchema.Definitions.TryGetValue(heading.Name, out var definition)) return false;
                if (recovered && !Plain(heading, "m1-administrative-information-and-prescribing-information")) return false;
                while (definition.ParentDefinitionKey is { } parentKey)
                {
                    var parent = Parent();
                    if (parent is null || !Plain(parent, parentKey)) return false;
                    definition = context.NodeSchema.Get(parentKey);
                }
                return Parent() is { ParentPath: null, LocalName: "ectd", NamespaceUri: "http://www.ich.org/ectd" };
            }
        }
        catch (SupportedVersionWorkLimitException) { incomplete = true; }
        cancellationToken.ThrowIfCancellationRequested();
        return new(RuleId, findings.Count > 0 ? CheckStatus.Fail : incomplete ? CheckStatus.NotEvaluated : applicable ? CheckStatus.Pass : CheckStatus.NotApplicable,
            "Checked the exact marker on actual STF 2.2 references, including separately qualified current regional-misclassification observations. Recovery does not qualify the ordinary STF scope. Missing values belong to 1748; other actual STF versions and their date-specific support policy remain unqualified. Component passes do not establish full FDA 1782 coverage.", findings);

        void Tick() { cancellationToken.ThrowIfCancellationRequested(); if (work-- <= 0) throw new SupportedVersionWorkLimitException(); }
        ParsedXmlAttributeValue? Attribute(ParsedXmlElement element, string name, string ns)
        {
            ParsedXmlAttributeValue? match = null;
            foreach (var attribute in element.Attributes.Values)
            {
                Tick();
                if (attribute.LocalName != name || attribute.NamespaceUri != ns) continue;
                if (match is not null) return null;
                match = attribute;
            }
            return match;
        }
        string? Explicit(ParsedXmlElement element, string name, string ns) => Attribute(element, name, ns) is { IsDefault: false } attribute ? attribute.Value : null;
    }
    private sealed record VersionTarget(ParsedStudyTaggingFile Document, string InputDigest, string SourceId, bool Recovered);
    private static bool Plain(ParsedXmlElement element, string name) => element.Name == name && element.LocalName == name && element.NamespaceUri.Length == 0;
    private static RuleCheckResult Unknown(string reason) => new(RuleId, CheckStatus.NotEvaluated, reason);
    private sealed class SupportedVersionWorkLimitException : Exception;
}
