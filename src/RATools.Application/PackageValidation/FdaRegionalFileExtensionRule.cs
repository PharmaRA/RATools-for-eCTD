using RATools.Domain.PackageValidation;

namespace RATools.Application.PackageValidation;

// Additional definite failures only. This does not qualify regional permissions
// or change the existing ICH module branch's local coverage and work budget.
internal static class FdaRegionalFileExtensionRule
{
    internal static IReadOnlyList<ValidationFinding> FindFailures(ICapturedPackageInput target, PackageLifecycleInspection lifecycle,
        PackageStandardsContext context, ValidationRuleSource formatSource, int remaining, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var findings = new List<ValidationFinding>();
        if (remaining <= 0) return findings;
        var rule = context.Catalog.ForProfile(lifecycle.ProfileSnapshotId).SingleOrDefault(item => item.InternalRuleId == FdaFileExtensionRule.RuleId);
        if (rule is null || rule.AuthorityRuleId != "1255" || rule.RuleVersion != "4.7.1" || rule.SourceId != "fda-validation-criteria-4.7" ||
            !context.Catalog.Sources.TryGetValue(rule.SourceId, out var source) || source.Kind != RuleSourceKind.RegulatorySpecification ||
            source.VerificationStatus != "Verified" || source.Version != "4.7" || source.Sha256 != "2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c" ||
            !context.HasArchivedOfficialSource(source) || context.SelectionDate is null || context.SelectionDate < new DateOnly(2025, 8, 20) ||
            !context.HasArchivedOfficialSource(formatSource)) return findings;
        var limits = target.Limits; var work = limits.MaxXmlNodes; var sequence = target.Manifest.SequenceNumber;
        if (lifecycle.InputDigest != target.InputDigest || lifecycle.RulesDigest != context.Catalog.Digest ||
            lifecycle.AssetManifestDigest != context.Assets.Digest || lifecycle.LimitsDigest != limits.Digest()) return findings;
        try
        {
            PackageXmlInspection? xml = null;
            foreach (var observation in lifecycle.XmlInspections)
            {
                Tick();
                if (observation.InputDigest != target.InputDigest) continue;
                if (xml is not null) return findings;
                xml = observation;
            }
            if (xml is null || xml.ProfileSnapshotId != lifecycle.ProfileSnapshotId || xml.RulesDigest != context.Catalog.Digest ||
                xml.AssetManifestDigest != context.Assets.Digest || xml.LimitsDigest != limits.Digest()) return findings;
            ParsedBackbone? regional = null;
            foreach (var document in xml.Backbones)
            {
                Tick(); if (document.Kind != BackboneKind.UsRegional) continue;
                if (regional is not null) return findings;
                regional = document;
            }
            if (regional is null || !regional.ReadComplete || regional.DtdStatus != CheckStatus.Pass ||
                regional.ProfileSnapshotId != lifecycle.ProfileSnapshotId || regional.DocumentTypeName != "fda-regional:fda-regional" ||
                !regional.LogicalPath.StartsWith(sequence + "/", StringComparison.Ordinal) ||
                !context.Assets.Assets.TryGetValue("us-dtd", out var dtd) || dtd.Sha256 != "d45139785dd6aa7eb3a60a23854ec2ea7d5d17c7c87b9ca12ab268baafc1dbec") return findings;
            var pinned = false;
            foreach (var asset in regional.ResolvedAssets) { Tick(); pinned |= asset == "us-dtd"; }
            if (!pinned) return findings;
            var matches = 0;
            foreach (var document in xml.Backbones) { Tick(); if (document.LogicalPath == regional.LogicalPath) matches++; }
            foreach (var document in xml.StudyTaggingFiles.Documents) { Tick(); if (document.LogicalPath == regional.LogicalPath) matches++; }
            foreach (var document in xml.StudyTaggingFiles.RegionalMisclassificationCandidates) { Tick(); if (document.LogicalPath == regional.LogicalPath) matches++; }
            if (matches != 1) return findings;
            var captured = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in target.Manifest.Files) { Tick(); if (!captured.Add(file.LogicalPath)) return findings; }
            if (!captured.Contains(regional.LogicalPath)) return findings;
            var elements = new Dictionary<string, ParsedXmlElement>(StringComparer.Ordinal);
            foreach (var element in regional.Elements)
            {
                Tick();
                if (!elements.TryAdd(element.NodePath, element) || element.Location.LogicalPath != regional.LogicalPath ||
                    element.Location.NodePath != element.NodePath || element.Location.SequenceNumber != sequence) return findings;
            }
            ParsedXmlElement? root = null;
            foreach (var element in elements.Values)
            {
                Tick();
                if (element.ParentPath is null) { if (root is not null) return findings; root = element; }
                else if (!elements.TryGetValue(element.ParentPath, out var parent) || !Contains(parent.Children, element.NodePath)) return findings;
                var children = new HashSet<string>(StringComparer.Ordinal);
                foreach (var child in element.Children)
                { Tick(); if (!children.Add(child) || !elements.TryGetValue(child, out var value) || value.ParentPath != element.NodePath) return findings; }
            }
            if (root is not { Name: "fda-regional:fda-regional", LocalName: "fda-regional", NamespaceUri: "http://www.ich.org/fda" } ||
                root.Attribute("dtd-version") != "3.3") return findings;
            var visited = new HashSet<string>(StringComparer.Ordinal); var pending = new Stack<(string Path, int Depth)>();
            pending.Push((root.NodePath, 0));
            while (pending.TryPop(out var item))
            {
                Tick(); if (item.Depth > limits.MaxXmlDepth || !visited.Add(item.Path)) return findings;
                foreach (var child in elements[item.Path].Children) { Tick(); pending.Push((child, item.Depth + 1)); }
            }
            if (visited.Count != elements.Count) return findings;
            var leafPaths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var leaf in regional.Leaves) { Tick(); if (!leafPaths.Add(leaf.NodePath)) return findings; }
            foreach (var leaf in regional.Leaves)
            {
                Tick(); if (remaining <= 0) break;
                if (leaf.Operation is not ("new" or "replace" or "append") || leaf.IsRegionalReference || leaf.Id is null || leaf.Href is null ||
                    leaf.Location.LogicalPath != regional.LogicalPath || leaf.Location.SequenceNumber != sequence ||
                    leaf.Location.NodePath != leaf.NodePath || leaf.Location.LeafId != leaf.Id ||
                    !elements.TryGetValue(leaf.NodePath, out var element) || element is not { Name: "leaf", LocalName: "leaf", NamespaceUri: "" } ||
                    element.ParentPath != leaf.ParentNodePath || !Explicit(element, "ID", "", leaf.Id) ||
                    !Explicit(element, "operation", "", leaf.Operation) || !Explicit(element, "href", "http://www.w3c.org/1999/xlink", leaf.Href)) continue;
                var module = false; var qualified = true; var depth = 0;
                for (var parent = element.ParentPath; parent is not null; parent = elements[parent].ParentPath)
                {
                    Tick(); if (++depth > limits.MaxXmlDepth) { qualified = false; break; }
                    var ancestor = elements[parent];
                    if (ancestor == root) break;
                    if (ancestor.NamespaceUri.Length != 0 || ancestor.Name != ancestor.LocalName) { qualified = false; break; }
                    if (ancestor.ParentPath == root.NodePath && ancestor.Name == "m1-regional") module = true;
                }
                if (!qualified || !module) continue;
                PackageReference reference;
                try { reference = PackageLogicalPath.ResolveReference(regional.LogicalPath, leaf.Href); }
                catch (ArgumentException) { continue; }
                if (reference.ExternalUri is not null || reference.Query is not null || reference.LogicalPath is not { } path || !captured.Contains(path)) continue;
                if (Path.GetExtension(path).ToLowerInvariant() is not (".txt" or ".xls" or ".xlsx" or ".xpt" or ".svg" or ".csv" or ".zip")) continue;
                remaining--;
                findings.Add(new(FdaFileExtensionRule.RuleId, CheckStatus.Fail, rule.Severity, FdaFileExtensionRule.RuleId,
                    "FDA format revision 9.3 lists this extension only outside module 1, but this captured leaf is in regional M1.",
                    leaf.Location with { FieldPath = "@xlink:href", Files = [new(target.SourceId, regional.LogicalPath), new(target.SourceId, path)] },
                    Actual: leaf.Href, RecommendedAction: "Review the referenced file and its placement in the eCTD backbone."));
            }
        }
        catch (RegionalLimitException) { }
        return findings;

        void Tick() { token.ThrowIfCancellationRequested(); if (work-- <= 0) throw new RegionalLimitException(); }
        bool Contains(IEnumerable<string> values, string expected) { foreach (var value in values) { Tick(); if (value == expected) return true; } return false; }
        bool Explicit(ParsedXmlElement element, string name, string ns, string expected)
        {
            ParsedXmlAttributeValue? found = null;
            foreach (var attribute in element.Attributes.Values)
            {
                Tick(); if (attribute.LocalName != name || attribute.NamespaceUri != ns) continue;
                if (found is not null) return false;
                found = attribute;
            }
            return found is { IsDefault: false, ExplicitValue: not null } && found.Value == expected && found.ExplicitValue == expected;
        }
    }
    private sealed class RegionalLimitException : Exception;
}
