using RATools.Application.Standards;
using RATools.Domain.PackageValidation;

namespace RATools.Application.PackageValidation;

internal static class FdaStfStudyTitlePresenceRule
{
    internal const string RuleId = "FDA47-1985";
    internal static RuleCheckResult? Inspect(PackageInputSet packages, PackageLifecycleInspection lifecycle,
        PackageStandardsContext context, int remaining, CancellationToken cancellationToken, Action<RuleCheckResult>? retainProgress = null)
    {
        var rule = context.Catalog.ForProfile(lifecycle.ProfileSnapshotId).SingleOrDefault(item => item.InternalRuleId == RuleId);
        if (rule is null) return null;
        retainProgress?.Invoke(Unknown("The STF study title presence inspection did not complete."));
        cancellationToken.ThrowIfCancellationRequested();
        if (rule.AuthorityRuleId != "1985" || rule.RuleVersion != "4.7.1" || rule.SourceId != "fda-validation-criteria-4.7" ||
            !context.Catalog.Sources.TryGetValue(rule.SourceId, out var source) || source.Kind != RuleSourceKind.RegulatorySpecification ||
            source.Version != "4.7" || source.VerificationStatus != "Verified" || source.Sha256 != "2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c" ||
            !context.HasArchivedOfficialSource(source) || context.SelectionDate is null)
            return Unknown("FDA 1985 requires the archived criteria and an explicit selection date.");
        if (context.SelectionDate < new DateOnly(2013, 4, 30))
            return new(RuleId, CheckStatus.NotApplicable, "The selected date precedes the effective date of FDA 1985.");
        if (!context.HasArchivedOfficialSource(BundledOfficialSources.StfSpecification)) return Unknown("The captured STF specification is required.");
        if (lifecycle.InputDigest != packages.Target.InputDigest || lifecycle.HistoryManifestDigest != packages.Baseline.Digest ||
            lifecycle.RulesDigest != context.Catalog.Digest || lifecycle.AssetManifestDigest != context.Assets.Digest ||
            lifecycle.LimitsDigest != packages.Target.Limits.Digest())
            return Unknown("Lifecycle facts must match the selected capture, history, rules, assets and limits.");
        var bindings = PackageStfBindingReader.Read(packages, lifecycle, context, cancellationToken);
        var incomplete = !bindings.TargetScopeComplete;
        var applicable = false;
        var findings = new List<ValidationFinding>();
        var knownCurrent = new HashSet<string>(StringComparer.Ordinal);
        var target = packages.Target.Manifest.SequenceNumber;
        var work = packages.Target.Limits.MaxXmlNodes;
        try
        {
            var candidates = new List<(ParsedStudyTaggingFile Document, string InputDigest, string SourceId, bool IsTarget)>();
            foreach (var bound in bindings.Documents)
            {
                Tick();
                var selected = bound.IsTarget;
                foreach (var owner in bound.Owners)
                {
                    Tick();
                    if (owner.BackboneLogicalPath != target + "/index.xml") continue;
                    if (!CurrentOwner(owner)) { if (!bound.IsTarget) incomplete = true; continue; }
                    selected = true;
                }
                if (!selected) continue;
                candidates.Add((bound.Document, bound.InputDigest, bound.SourceId, bound.IsTarget));
            }
            var currentXml = new List<PackageXmlInspection>();
            foreach (var xml in lifecycle.XmlInspections)
            {
                Tick();
                if (xml.InputDigest == packages.Target.InputDigest) currentXml.Add(xml);
            }
            if (currentXml.Count == 1 && currentXml[0].ProfileSnapshotId == lifecycle.ProfileSnapshotId &&
                currentXml[0].RulesDigest == context.Catalog.Digest && currentXml[0].AssetManifestDigest == context.Assets.Digest &&
                currentXml[0].LimitsDigest == packages.Target.Limits.Digest())
            {
                var xml = currentXml[0];
                if (xml.StudyTaggingFiles.RegionalMisclassificationCandidates.Count > 0)
                {
                    incomplete = true; // Recovery cannot qualify ordinary inventory or the failed regional backbone.
                    var files = new Dictionary<string, PackageInputFile>(StringComparer.Ordinal);
                    foreach (var file in packages.Target.Manifest.Files)
                    {
                        Tick();
                        if (!files.TryAdd(file.LogicalPath, file)) return Unknown("Captured file identities are ambiguous.");
                    }
                    foreach (var document in xml.StudyTaggingFiles.RegionalMisclassificationCandidates)
                    {
                        Tick();
                        if (!document.LogicalPath.StartsWith(target + "/", StringComparison.Ordinal) ||
                            !files.TryGetValue(document.LogicalPath, out var captured) || captured.Sha256 != document.CapturedSha256 ||
                            !QualifiedRecovery(xml, document)) continue;
                        candidates.Add((document, packages.Target.InputDigest, packages.Target.SourceId, true));
                    }
                }
            }
            else incomplete = true;
            foreach (var bound in candidates)
            {
                Tick();
                var document = bound.Document;
                var observations = 0;
                foreach (var xml in lifecycle.XmlInspections)
                {
                    Tick();
                    if (xml.InputDigest != bound.InputDigest) continue;
                    foreach (var observed in xml.StudyTaggingFiles.Documents) { Tick(); if (observed.LogicalPath == document.LogicalPath) observations++; }
                    foreach (var observed in xml.StudyTaggingFiles.RegionalMisclassificationCandidates) { Tick(); if (observed.LogicalPath == document.LogicalPath) observations++; }
                }
                if (observations != 1 || !document.ReadComplete) { incomplete = true; continue; }
                var elements = Tree(document.Elements);
                if (elements is null) { incomplete = true; continue; }
                var roots = new List<ParsedXmlElement>();
                foreach (var element in document.Elements) { Tick(); if (element.ParentPath is null) roots.Add(element); }
                if (roots.Count != 1 || roots[0] is not { Name: "ectd:study", LocalName: "study", NamespaceUri: "http://www.ich.org/ectd" })
                { incomplete = true; continue; }
                if (bound.IsTarget) knownCurrent.Add(document.LogicalPath);
                applicable = true;
                var identifiers = Children(roots[0], "study-identifier", elements);
                if (identifiers.Count > 1) { incomplete = true; continue; }
                var titles = identifiers.Count == 1 ? Children(identifiers[0], "title", elements) : [];
                if (titles.Count > 1 || titles.Count == 1 && titles[0].Children.Count != 0)
                { incomplete = true; continue; }
                if (titles.Count > 0)
                {
                    var text = titles[0].Text;
                    if (text.AsSpan().IndexOfAnyExcept(" \t\r\n") >= 0)
                    {
                        incomplete |= string.IsNullOrWhiteSpace(text) || document.DtdStatus != CheckStatus.Pass;
                        continue;
                    }
                }
                // A missing required title itself makes DTD validation fail. Only
                // complete, coherent structure proves absence; generic DTD errors do not.
                if (remaining <= 0) { incomplete = true; continue; }
                remaining--;
                findings.Add(new(RuleId, CheckStatus.Fail, rule.Severity, RuleId,
                    titles.Count == 0 ? "A completely read STF omits its required research title element." :
                        "The research title in a completely read STF contains no text other than XML whitespace.",
                    (titles.Count == 1 ? titles[0] : identifiers.Count == 1 ? identifiers[0] : roots[0]).Location with
                    { FieldPath = "study-identifier/title", Files = [new(bound.SourceId, document.LogicalPath)] },
                    Expected: "A research title in study-identifier", Actual: titles.Count == 0 ? "Absent" : "Empty research title"));
                retainProgress?.Invoke(new(RuleId, CheckStatus.Fail, "A study title omission is established; other documents may remain unqualified.", findings.ToArray()));
            }
            var targetXml = Xml(target);
            if (targetXml is null) incomplete = true;
            else foreach (var backbone in targetXml.Backbones)
            {
                Tick();
                if (backbone.Kind != BackboneKind.Ich || backbone.LogicalPath != target + "/index.xml") continue;
                foreach (var element in backbone.Elements)
                {
                    Tick();
                    if (!Plain(element, "leaf")) continue;
                    var operation = Explicit(element, "operation", "");
                    if (operation == "delete") continue;
                    PackageReference reference;
                    try { reference = PackageLogicalPath.ResolveReference(backbone.LogicalPath, Explicit(element, "href", "http://www.w3c.org/1999/xlink")!); }
                    catch (ArgumentException) { incomplete = true; continue; }
                    if (reference.LogicalPath is not { } path || reference.Query is not null || reference.Fragment is not null) { incomplete = true; continue; }
                    if (knownCurrent.Contains(path)) continue;
                    if (operation is not ("new" or "append" or "replace")) { incomplete = true; continue; }
                    var sequence = path.Split('/')[0];
                    if (!packages.Sequences.TryGetValue(sequence, out var capture)) { incomplete = true; continue; }
                    var files = new List<PackageInputFile>();
                    foreach (var file in capture.Manifest.Files) { Tick(); if (file.LogicalPath == path) files.Add(file); }
                    if (files.Count != 1) { incomplete = true; continue; }
                    if (sequence == target) continue;
                    var historical = Xml(sequence);
                    if (historical is null) { incomplete = true; continue; }
                    var documents = new List<ParsedStudyTaggingFile>();
                    foreach (var document in historical.StudyTaggingFiles.Documents) { Tick(); if (document.LogicalPath == path) documents.Add(document); }
                    if (documents.Count == 0) { incomplete |= !historical.StudyTaggingFiles.InventoryComplete; continue; }
                    if (documents.Count != 1 || documents[0].CapturedSha256 != files[0].Sha256) { incomplete = true; continue; }
                    var qualified = false;
                    foreach (var bound in bindings.Documents)
                    {
                        Tick();
                        if (bound.InputDigest != capture.InputDigest || bound.Document.LogicalPath != path) continue;
                        foreach (var owner in bound.Owners) { Tick(); if (owner.Leaf.NodePath == element.NodePath && CurrentOwner(owner)) qualified = true; }
                    }
                    if (!qualified) incomplete = true;
                }
            }
        }
        catch (TitlePresenceWorkLimitException) { incomplete = true; }
        cancellationToken.ThrowIfCancellationRequested();
        return new(RuleId, findings.Count > 0 ? CheckStatus.Fail : incomplete ? CheckStatus.NotEvaluated : applicable ? CheckStatus.Pass : CheckStatus.NotApplicable,
            "Checked for an absent research title or a title containing only XML whitespace, without borrowing doc-content titles. Unread content, ambiguous identities and other whitespace-only text remain unqualified. Recovery does not qualify ordinary inventory.", findings);

        bool QualifiedRecovery(PackageXmlInspection xml, ParsedStudyTaggingFile document)
        {
            if (!document.ReadComplete || !context.Assets.Assets.TryGetValue("stf-dtd", out var asset) ||
                asset.Sha256 != "e6d47695501e263534a89a2b7bf7018c92e12a11c3dd82fc1d0c462bfa52c81f" ||
                asset.LogicalPath != "util/dtd/ich-stf-v2-2.dtd") return false;
            ParsedBackbone? regional = null;
            foreach (var backbone in xml.Backbones)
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
            foreach (var element in document.Elements)
            {
                Tick();
                if (element.ParentPath is not null) continue;
                if (root is not null) return false;
                root = element;
            }
            return pinned && root is { Name: "ectd:study", LocalName: "study", NamespaceUri: "http://www.ich.org/ectd" } &&
                root.Location.SequenceNumber == target && root.Location.LogicalPath == document.LogicalPath &&
                root.Location.NodePath == root.NodePath;
        }

        PackageXmlInspection? Xml(string sequence)
        {
            Tick();
            if (!packages.Sequences.TryGetValue(sequence, out var capture)) return null;
            var selected = context.ForSequence(sequence);
            string? profile = sequence == target ? lifecycle.ProfileSnapshotId : null;
            if (profile is null) foreach (var entry in packages.Baseline.Entries) { Tick(); if (entry.SequenceNumber == sequence) profile = entry.ProfileSnapshotId; }
            var matches = new List<PackageXmlInspection>();
            foreach (var xml in lifecycle.XmlInspections)
            { Tick(); if (xml.InputDigest == capture.InputDigest && xml.ProfileSnapshotId == profile && xml.RulesDigest == selected.Catalog.Digest && xml.AssetManifestDigest == selected.Assets.Digest && xml.LimitsDigest == capture.Limits.Digest()) matches.Add(xml); }
            return matches.Count == 1 ? matches[0] : null;
        }
        bool CurrentOwner(StfOwnerBinding owner)
        {
            Tick();
            if (!owner.Qualified || owner.BackboneLogicalPath != target + "/index.xml" || owner.Leaf.Address is not { } address ||
                address.ApplicationId != packages.Target.Manifest.ApplicationId || address.SequenceNumber != target || address.BackboneRelativePath != "index.xml" || address.LeafId != owner.Leaf.Id) return false;
            var xml = Xml(target);
            if (xml is null) return false;
            var indices = new List<ParsedBackbone>();
            foreach (var backbone in xml.Backbones) { Tick(); if (backbone.Kind == BackboneKind.Ich && backbone.LogicalPath == owner.BackboneLogicalPath) indices.Add(backbone); }
            return indices.Count == 1 && indices[0].ProfileSnapshotId == xml.ProfileSnapshotId && indices[0].ReadComplete && indices[0].DtdStatus == CheckStatus.Pass;
        }
        Dictionary<string, ParsedXmlElement>? Tree(IReadOnlyList<ParsedXmlElement> observations)
        {
            var elements = new Dictionary<string, ParsedXmlElement>(StringComparer.Ordinal);
            var reverse = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var roots = new List<ParsedXmlElement>();
            foreach (var element in observations)
            {
                Tick();
                if (!elements.TryAdd(element.NodePath, element)) return null;
                if (element.ParentPath is not { } parent) { roots.Add(element); continue; }
                if (!reverse.TryGetValue(parent, out var children)) reverse.Add(parent, children = new(StringComparer.Ordinal));
                children.Add(element.NodePath);
            }
            if (roots.Count != 1) return null;
            foreach (var element in observations)
            {
                Tick();
                if (element.ParentPath is { } parent && !elements.ContainsKey(parent)) return null;
                var listed = new HashSet<string>(StringComparer.Ordinal);
                foreach (var child in element.Children) { Tick(); if (!listed.Add(child) || !elements.TryGetValue(child, out var value) || value.ParentPath != element.NodePath) return null; }
                if (reverse.TryGetValue(element.NodePath, out var actual)) foreach (var child in actual) { Tick(); if (!listed.Contains(child)) return null; }
            }
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<string>();
            pending.Push(roots[0].NodePath);
            while (pending.Count > 0)
            {
                Tick();
                var path = pending.Pop();
                if (!visited.Add(path)) return null;
                foreach (var child in elements[path].Children) { Tick(); pending.Push(child); }
            }
            return visited.Count == elements.Count ? elements : null;
        }
        List<ParsedXmlElement> Children(ParsedXmlElement parent, string name, IReadOnlyDictionary<string, ParsedXmlElement> elements)
        {
            var result = new List<ParsedXmlElement>();
            foreach (var path in parent.Children) { Tick(); if (Plain(elements[path], name)) result.Add(elements[path]); }
            return result;
        }
        string? Explicit(ParsedXmlElement element, string name, string ns)
        {
            string? value = null; var count = 0;
            foreach (var attribute in element.Attributes.Values) { Tick(); if (attribute.LocalName == name && attribute.NamespaceUri == ns && !attribute.IsDefault) { count++; value = attribute.Value; } }
            return count == 1 ? value : null;
        }
        void Tick() { cancellationToken.ThrowIfCancellationRequested(); if (work-- <= 0) throw new TitlePresenceWorkLimitException(); }
    }
    private static bool Plain(ParsedXmlElement element, string name) => element.Name == name && element.LocalName == name && element.NamespaceUri.Length == 0;
    private static RuleCheckResult Unknown(string message) => new(RuleId, CheckStatus.NotEvaluated, message);
    private sealed class TitlePresenceWorkLimitException : Exception;
}
