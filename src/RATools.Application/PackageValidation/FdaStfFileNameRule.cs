using RATools.Application.Standards;
using RATools.Domain.PackageValidation;

namespace RATools.Application.PackageValidation;

internal static class FdaStfFileNameRule
{
    internal const string RuleId = "FDA47-1884";
    internal static RuleCheckResult? Inspect(PackageInputSet packages, PackageLifecycleInspection lifecycle,
        PackageStandardsContext context, int remaining, CancellationToken cancellationToken, Action<RuleCheckResult>? retainProgress = null)
    {
        var rule = context.Catalog.ForProfile(lifecycle.ProfileSnapshotId).SingleOrDefault(item => item.InternalRuleId == RuleId);
        if (rule is null) return null;
        retainProgress?.Invoke(Unknown("The STF name inspection did not complete."));
        cancellationToken.ThrowIfCancellationRequested();
        if (rule.AuthorityRuleId != "1884" || rule.RuleVersion != "4.7.1" || rule.SourceId != "fda-validation-criteria-4.7" ||
            !context.Catalog.Sources.TryGetValue(rule.SourceId, out var source) || source.Kind != RuleSourceKind.RegulatorySpecification ||
            source.Version != "4.7" || source.VerificationStatus != "Verified" || source.Sha256 != "2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c" ||
            !context.HasArchivedOfficialSource(source) || context.SelectionDate is null)
            return Unknown("FDA 1884 requires the archived criteria and an explicit selection date.");
        if (context.SelectionDate < new DateOnly(2008, 3, 10))
            return new(RuleId, CheckStatus.NotApplicable, "The selected date precedes the effective date of FDA 1884.");
        if (!context.HasArchivedOfficialSource(BundledOfficialSources.StfSpecification))
            return Unknown("The captured STF specification is required.");
        if (lifecycle.InputDigest != packages.Target.InputDigest || lifecycle.HistoryManifestDigest != packages.Baseline.Digest ||
            lifecycle.RulesDigest != context.Catalog.Digest || lifecycle.AssetManifestDigest != context.Assets.Digest ||
            lifecycle.LimitsDigest != packages.Target.Limits.Digest())
            return Unknown("Lifecycle facts must match the selected capture, history, rules, assets and limits.");

        var bindings = PackageStfBindingReader.Read(packages, lifecycle, context, cancellationToken);
        var incomplete = !bindings.TargetScopeComplete;
        var applicable = false;
        var findings = new List<ValidationFinding>();
        var knownCurrentPaths = new HashSet<string>(StringComparer.Ordinal);
        var work = packages.Target.Limits.MaxXmlNodes;
        var targetNumber = packages.Target.Manifest.SequenceNumber;
        try
        {
            foreach (var bound in bindings.Documents)
            {
                Tick();
                var selected = bound.IsTarget;
                foreach (var owner in bound.Owners)
                {
                    Tick();
                    if (owner.Leaf.Address?.SequenceNumber != targetNumber) continue;
                    if (!owner.Qualified || !bound.IsTarget && !QualifiedCurrentOwner(owner))
                    { if (!bound.IsTarget) incomplete = true; continue; }
                    selected = true;
                }
                if (!selected) continue;
                var document = bound.Document;
                var observations = 0;
                foreach (var xml in lifecycle.XmlInspections)
                {
                    Tick();
                    if (xml.InputDigest != bound.InputDigest) continue;
                    foreach (var observed in xml.StudyTaggingFiles.Documents)
                    { Tick(); if (observed.LogicalPath == document.LogicalPath) observations++; }
                    foreach (var observed in xml.StudyTaggingFiles.RegionalMisclassificationCandidates)
                    { Tick(); if (observed.LogicalPath == document.LogicalPath) observations++; }
                }
                if (observations != 1) { incomplete = true; continue; }
                var roots = new List<ParsedXmlElement>();
                foreach (var element in document.Elements) { Tick(); if (element.ParentPath is null) roots.Add(element); }
                if (roots.Count != 1 || roots[0] is not { Name: "ectd:study", LocalName: "study", NamespaceUri: "http://www.ich.org/ectd" })
                { incomplete = true; continue; }
                if (bound.IsTarget) knownCurrentPaths.Add(document.LogicalPath);
                CheckName(document, roots[0], bound.SourceId);
            }
            var targetXml = new List<PackageXmlInspection>();
            foreach (var xml in lifecycle.XmlInspections)
            {
                Tick();
                if (xml.InputDigest == packages.Target.InputDigest && xml.ProfileSnapshotId == lifecycle.ProfileSnapshotId) targetXml.Add(xml);
            }
            if (targetXml.Count == 1 && targetXml[0].RulesDigest == context.Catalog.Digest &&
                targetXml[0].AssetManifestDigest == context.Assets.Digest && targetXml[0].LimitsDigest == packages.Target.Limits.Digest())
            {
                var xml = targetXml[0];
                if (xml.StudyTaggingFiles.RegionalMisclassificationCandidates.Count > 0)
                {
                    incomplete = true; // Recovery does not qualify ordinary discovery or the failed regional backbone.
                    var files = new Dictionary<string, PackageInputFile>(StringComparer.Ordinal);
                    foreach (var file in packages.Target.Manifest.Files)
                    {
                        Tick();
                        if (!files.TryAdd(file.LogicalPath, file)) return Unknown("Captured file identities are ambiguous.");
                    }
                    var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                    foreach (var observation in lifecycle.XmlInspections)
                    {
                        Tick();
                        if (observation.InputDigest != packages.Target.InputDigest) continue;
                        foreach (var document in observation.StudyTaggingFiles.Documents)
                        { Tick(); counts[document.LogicalPath] = counts.GetValueOrDefault(document.LogicalPath) + 1; }
                        foreach (var document in observation.StudyTaggingFiles.RegionalMisclassificationCandidates)
                        { Tick(); counts[document.LogicalPath] = counts.GetValueOrDefault(document.LogicalPath) + 1; }
                    }
                    foreach (var document in xml.StudyTaggingFiles.RegionalMisclassificationCandidates)
                    {
                        Tick();
                        if (counts.GetValueOrDefault(document.LogicalPath) != 1 ||
                            !document.LogicalPath.StartsWith(targetNumber + "/", StringComparison.Ordinal) ||
                            !files.TryGetValue(document.LogicalPath, out var captured) || captured.Sha256 != document.CapturedSha256 ||
                            QualifiedRecovery(xml, document) is not { } root) continue;
                        knownCurrentPaths.Add(document.LogicalPath);
                        CheckName(document, root, packages.Target.SourceId);
                    }
                }
            }
            else incomplete = true;
            // Only a qualified current owner selects historical content. Current
            // confirmed STF identity is independent of owner operation evidence.
            foreach (var xml in lifecycle.XmlInspections)
            {
                Tick();
                if (xml.InputDigest != packages.Target.InputDigest || xml.ProfileSnapshotId != lifecycle.ProfileSnapshotId ||
                    xml.RulesDigest != context.Catalog.Digest || xml.AssetManifestDigest != context.Assets.Digest || xml.LimitsDigest != packages.Target.Limits.Digest()) continue;
                foreach (var backbone in xml.Backbones)
                {
                    Tick();
                    if (backbone.Kind != BackboneKind.Ich || backbone.LogicalPath != targetNumber + "/index.xml") continue;
                    foreach (var element in backbone.Elements)
                    {
                        Tick();
                        if (element.Name != "leaf" || element.LocalName != "leaf" || element.NamespaceUri.Length != 0) continue;
                        var operation = Explicit(element, "operation", "");
                        if (operation == "delete") continue;
                        PackageReference reference;
                        try { reference = PackageLogicalPath.ResolveReference(backbone.LogicalPath, Explicit(element, "href", "http://www.w3c.org/1999/xlink")!); }
                        catch (ArgumentException) { incomplete = true; continue; }
                        if (reference.LogicalPath is not { } path || reference.Query is not null || reference.Fragment is not null)
                        { incomplete = true; continue; }
                        if (knownCurrentPaths.Contains(path)) continue;
                        if (operation is not ("new" or "append" or "replace")) { incomplete = true; continue; }
                        var sequence = path.Split('/')[0];
                        if (!packages.Sequences.TryGetValue(sequence, out var capture)) { incomplete = true; continue; }
                        var files = new List<PackageInputFile>();
                        foreach (var file in capture.Manifest.Files) { Tick(); if (file.LogicalPath == path) files.Add(file); }
                        if (files.Count != 1) { incomplete = true; continue; }
                        if (sequence == targetNumber) continue;
                        var selectedContext = context.ForSequence(sequence);
                        string? profile = null;
                        foreach (var entry in packages.Baseline.Entries) { Tick(); if (entry.SequenceNumber == sequence) profile = entry.ProfileSnapshotId; }
                        var observations = new List<PackageXmlInspection>();
                        foreach (var historical in lifecycle.XmlInspections)
                        {
                            Tick();
                            if (historical.InputDigest == capture.InputDigest && historical.ProfileSnapshotId == profile &&
                                historical.RulesDigest == selectedContext.Catalog.Digest && historical.AssetManifestDigest == selectedContext.Assets.Digest &&
                                historical.LimitsDigest == capture.Limits.Digest()) observations.Add(historical);
                        }
                        if (observations.Count != 1) { incomplete = true; continue; }
                        var observed = new List<ParsedStudyTaggingFile>();
                        foreach (var document in observations[0].StudyTaggingFiles.Documents)
                        { Tick(); if (document.LogicalPath == path) observed.Add(document); }
                        if (observed.Count == 0)
                        { incomplete |= !observations[0].StudyTaggingFiles.InventoryComplete; continue; }
                        if (observed.Count != 1 || observed[0].CapturedSha256 != files[0].Sha256) { incomplete = true; continue; }
                        var qualified = false;
                        foreach (var bound in bindings.Documents)
                        {
                            Tick();
                            if (bound.InputDigest != capture.InputDigest || bound.Document.LogicalPath != path) continue;
                            foreach (var owner in bound.Owners)
                            {
                                Tick();
                                if (owner.BackboneLogicalPath == backbone.LogicalPath && owner.Leaf.NodePath == element.NodePath &&
                                    owner.Qualified && QualifiedCurrentOwner(owner)) qualified = true;
                            }
                        }
                        if (!qualified) incomplete = true;
                    }
                }
            }
        }
        catch (NameWorkLimitException) { incomplete = true; }
        cancellationToken.ThrowIfCancellationRequested();
        return new(RuleId, findings.Count > 0 ? CheckStatus.Fail : incomplete ? CheckStatus.NotEvaluated : applicable ? CheckStatus.Pass : CheckStatus.NotApplicable,
            "Compared full filenames with stf- plus complete decoded study-id plus .xml, including separately qualified current regional-misclassification observations. Recovery does not qualify ordinary inventory. Study-id character admissibility is not qualified; matching names do not establish complete FDA 1884 coverage.", findings);

        void CheckName(ParsedStudyTaggingFile document, ParsedXmlElement root, string sourceId)
        {
            applicable = true;
            incomplete |= !document.ReadComplete || document.DtdStatus != CheckStatus.Pass;
            var name = document.LogicalPath[(document.LogicalPath.LastIndexOf('/') + 1)..];
            var expected = "stf-<study-id>.xml";
            if (name.StartsWith("stf-", StringComparison.Ordinal))
            {
                var id = StudyId(document);
                if (id is null) { incomplete = true; return; }
                expected = "stf-" + id + ".xml";
                if (string.Equals(name, expected, StringComparison.Ordinal)) return;
            }
            if (remaining <= 0) { incomplete = true; return; }
            remaining--;
            findings.Add(new(RuleId, CheckStatus.Fail, rule.Severity, RuleId,
                "An identified STF filename does not match stf- followed by its study-id and .xml.",
                root.Location with { FieldPath = "file-name/study-id", Files = [new(sourceId, document.LogicalPath)] },
                Expected: expected, Actual: name));
            retainProgress?.Invoke(new(RuleId, CheckStatus.Fail, "An STF naming violation is established; other identities may remain unknown.", findings.ToArray()));
        }

        ParsedXmlElement? QualifiedRecovery(PackageXmlInspection xml, ParsedStudyTaggingFile document)
        {
            if (!context.Assets.Assets.TryGetValue("stf-dtd", out var asset) ||
                asset.Sha256 != "e6d47695501e263534a89a2b7bf7018c92e12a11c3dd82fc1d0c462bfa52c81f" ||
                asset.LogicalPath != "util/dtd/ich-stf-v2-2.dtd") return null;
            ParsedBackbone? regional = null;
            foreach (var backbone in xml.Backbones)
            {
                Tick();
                if (backbone.LogicalPath != document.LogicalPath) continue;
                if (regional is not null) return null;
                regional = backbone;
            }
            if (regional is null || regional.Kind != BackboneKind.UsRegional || regional.ProfileSnapshotId != lifecycle.ProfileSnapshotId ||
                regional.ReadComplete || regional.DtdStatus == CheckStatus.Pass || regional.Elements.Count != 0) return null;
            var pinned = false;
            foreach (var resolved in document.ResolvedAssets) { Tick(); if (resolved == "stf-dtd") pinned = true; }
            ParsedXmlElement? root = null;
            var paths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in document.Elements)
            {
                Tick();
                if (!paths.Add(element.NodePath)) return null;
                if (element.ParentPath is not null) continue;
                if (root is not null) return null;
                root = element;
            }
            return pinned && root is { Name: "ectd:study", LocalName: "study", NamespaceUri: "http://www.ich.org/ectd" } &&
                root.Location.SequenceNumber == targetNumber && root.Location.LogicalPath == document.LogicalPath &&
                root.Location.NodePath == root.NodePath ? root : null;
        }

        bool QualifiedCurrentOwner(StfOwnerBinding owner)
        {
            Tick();
            var leaf = owner.Leaf;
            if (!owner.Qualified || !leaf.ContextComplete || leaf.Address is not { } address ||
                address.ApplicationId != packages.Target.Manifest.ApplicationId || address.SequenceNumber != targetNumber ||
                address.BackboneRelativePath != "index.xml" || address.LeafId != leaf.Id || owner.BackboneLogicalPath != targetNumber + "/index.xml" ||
                leaf.Location.LogicalPath != owner.BackboneLogicalPath || leaf.Location.NodePath != leaf.NodePath) return false;
            var xmls = new List<PackageXmlInspection>();
            foreach (var xml in lifecycle.XmlInspections)
            { Tick(); if (xml.InputDigest == packages.Target.InputDigest && xml.ProfileSnapshotId == lifecycle.ProfileSnapshotId) xmls.Add(xml); }
            if (xmls.Count != 1 || xmls[0].RulesDigest != context.Catalog.Digest || xmls[0].AssetManifestDigest != context.Assets.Digest ||
                xmls[0].LimitsDigest != packages.Target.Limits.Digest()) return false;
            var backbones = new List<ParsedBackbone>();
            foreach (var backbone in xmls[0].Backbones)
            { Tick(); if (backbone.LogicalPath == owner.BackboneLogicalPath) backbones.Add(backbone); }
            if (backbones.Count != 1 || backbones[0].ProfileSnapshotId != lifecycle.ProfileSnapshotId || backbones[0].Kind != BackboneKind.Ich ||
                !backbones[0].ReadComplete || backbones[0].DtdStatus != CheckStatus.Pass) return false;
            var elements = new List<ParsedXmlElement>();
            foreach (var element in backbones[0].Elements)
            { Tick(); if (element.NodePath == leaf.NodePath) elements.Add(element); }
            if (elements.Count != 1 || elements[0] is not { LocalName: "leaf", NamespaceUri.Length: 0 } ||
                elements[0].Location.LogicalPath != owner.BackboneLogicalPath || elements[0].Location.NodePath != leaf.NodePath) return false;
            var original = elements[0];
            return Raw("ID", "") == leaf.Id && Raw("operation", "") is { } operation && operation == leaf.Operation &&
                operation is "new" or "append" or "replace" && Raw("href", "http://www.w3c.org/1999/xlink") is { } href && href == leaf.Href;

            string? Raw(string name, string ns)
            {
                var count = 0; string? value = null;
                foreach (var attribute in original.Attributes.Values)
                {
                    Tick();
                    if (attribute.LocalName != name || attribute.NamespaceUri != ns) continue;
                    count++;
                    if (!attribute.IsDefault && attribute.ExplicitValue == attribute.Value) value = attribute.ExplicitValue;
                }
                return count == 1 ? value : null;
            }
        }

        string? StudyId(ParsedStudyTaggingFile document)
        {
            Tick();
            if (!document.ReadComplete || document.DtdStatus != CheckStatus.Pass) return null;
            var elements = new Dictionary<string, ParsedXmlElement>(StringComparer.Ordinal);
            var reverseChildren = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var roots = new List<ParsedXmlElement>();
            foreach (var element in document.Elements)
            {
                Tick();
                if (!elements.TryAdd(element.NodePath, element)) return null;
                if (element.ParentPath is null) roots.Add(element);
                else
                {
                    if (!reverseChildren.TryGetValue(element.ParentPath, out var children)) reverseChildren.Add(element.ParentPath, children = new(StringComparer.Ordinal));
                    children.Add(element.NodePath);
                }
            }
            if (roots.Count != 1) return null;
            var identifiers = Children(roots[0], "study-identifier");
            var ids = identifiers.Count == 1 ? Children(identifiers[0], "study-id") : [];
            return ids.Count == 1 && ids[0].Children.Count == 0 && !reverseChildren.ContainsKey(ids[0].NodePath) &&
                !string.IsNullOrWhiteSpace(ids[0].Text) ? ids[0].Text : null;

            List<ParsedXmlElement> Children(ParsedXmlElement parent, string name)
            {
                var result = new List<ParsedXmlElement>();
                var listed = new HashSet<string>(StringComparer.Ordinal);
                foreach (var path in parent.Children)
                {
                    Tick();
                    if (!listed.Add(path) || !elements.TryGetValue(path, out var child) || child.ParentPath != parent.NodePath) return [];
                    if (child.Name == name && child.LocalName == name && child.NamespaceUri.Length == 0) result.Add(child);
                }
                if (reverseChildren.TryGetValue(parent.NodePath, out var actual))
                    foreach (var path in actual) { Tick(); if (!listed.Contains(path)) return []; }
                return result;
            }
        }
        void Tick() { cancellationToken.ThrowIfCancellationRequested(); if (work-- <= 0) throw new NameWorkLimitException(); }
        string? Explicit(ParsedXmlElement element, string name, string ns)
        {
            string? value = null;
            var count = 0;
            foreach (var attribute in element.Attributes.Values)
            {
                Tick();
                if (attribute.LocalName != name || attribute.NamespaceUri != ns || attribute.IsDefault) continue;
                count++; value = attribute.Value;
            }
            return count == 1 ? value : null;
        }
    }
    private static RuleCheckResult Unknown(string reason) => new(RuleId, CheckStatus.NotEvaluated, reason);
    private sealed class NameWorkLimitException : Exception;
}
