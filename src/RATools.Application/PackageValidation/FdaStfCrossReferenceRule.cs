using RATools.Domain.PackageValidation;

namespace RATools.Application.PackageValidation;

internal static class FdaStfCrossReferenceRule
{
    internal const string RuleId = "FDA47-1799";
    internal static RuleCheckResult? Inspect(PackageInputSet packages, PackageLifecycleInspection lifecycle,
        PackageStandardsContext context, int remaining, CancellationToken cancellationToken, Action<RuleCheckResult>? retainProgress = null)
    {
        var rule = context.Catalog.ForProfile(lifecycle.ProfileSnapshotId).SingleOrDefault(item => item.InternalRuleId == RuleId);
        if (rule is null) return null;
        retainProgress?.Invoke(Unknown("The STF cross-reference inspection did not complete."));
        cancellationToken.ThrowIfCancellationRequested();
        if (rule.AuthorityRuleId != "1799" || rule.RuleVersion != "4.7.1" || rule.SourceId != "fda-validation-criteria-4.7" ||
            !context.Catalog.Sources.TryGetValue(rule.SourceId, out var source) || source.Kind != RuleSourceKind.RegulatorySpecification ||
            source.Version != "4.7" || source.VerificationStatus != "Verified" || source.Sha256 != "2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c" ||
            !context.HasArchivedOfficialSource(source) || context.SelectionDate is null)
            return Unknown("FDA 1799 requires the archived criteria and an explicit selection date.");
        if (context.SelectionDate < new DateOnly(2008, 3, 10))
            return new(RuleId, CheckStatus.NotApplicable, "The selected date precedes the effective date of FDA 1799.");

        var bindings = PackageStfBindingReader.Read(packages, lifecycle, context, cancellationToken);
        var incomplete = !bindings.TargetScopeComplete;
        var applicable = false;
        var findings = new List<ValidationFinding>();
        var work = packages.Target.Limits.MaxXmlNodes;
        try
        {
            var observations = new Dictionary<(string Digest, string Path), int>();
            var xmlByDigest = new Dictionary<string, List<PackageXmlInspection>>(StringComparer.Ordinal);
            foreach (var xml in lifecycle.XmlInspections)
            {
                Tick();
                if (!xmlByDigest.TryGetValue(xml.InputDigest, out var matches)) xmlByDigest.Add(xml.InputDigest, matches = []);
                matches.Add(xml);
                foreach (var document in xml.StudyTaggingFiles.Documents)
                {
                    Tick();
                    var key = (xml.InputDigest, document.LogicalPath);
                    observations[key] = observations.GetValueOrDefault(key) + 1;
                }
                foreach (var document in xml.StudyTaggingFiles.RegionalMisclassificationCandidates)
                {
                    Tick();
                    var key = (xml.InputDigest, document.LogicalPath);
                    observations[key] = observations.GetValueOrDefault(key) + 1;
                }
            }
            var stfs = new Dictionary<string, List<BoundStudyTaggingFile>>(StringComparer.Ordinal);
            foreach (var document in bindings.Documents)
            {
                Tick();
                if (!stfs.TryGetValue(document.Document.LogicalPath, out var matches)) stfs.Add(document.Document.LogicalPath, matches = []);
                matches.Add(document);
            }
            // Recovered target identity does not itself qualify source references;
            // the separate source reader below requires complete original structure.
            var recoveredTargets = new Dictionary<string, string>(StringComparer.Ordinal);
            var recoveryDocuments = new List<ParsedStudyTaggingFile>();
            if (xmlByDigest.TryGetValue(packages.Target.InputDigest, out var targetXml) && targetXml.Count == 1)
            {
                var xml = targetXml[0];
                if (xml.StudyTaggingFiles.RegionalMisclassificationCandidates.Count > 0)
                {
                    incomplete = true;
                    var files = new Dictionary<string, PackageInputFile>(StringComparer.Ordinal);
                    foreach (var file in packages.Target.Manifest.Files)
                    {
                        Tick();
                        if (!files.TryAdd(file.LogicalPath, file)) return Unknown("Captured file identities are ambiguous.");
                    }
                    foreach (var document in xml.StudyTaggingFiles.RegionalMisclassificationCandidates)
                    {
                        Tick();
                        if (xml.ProfileSnapshotId != lifecycle.ProfileSnapshotId || xml.RulesDigest != context.Catalog.Digest ||
                            xml.AssetManifestDigest != context.Assets.Digest || xml.LimitsDigest != packages.Target.Limits.Digest() ||
                            observations.GetValueOrDefault((xml.InputDigest, document.LogicalPath)) != 1 ||
                            !document.LogicalPath.StartsWith(packages.Target.Manifest.SequenceNumber + "/", StringComparison.Ordinal) ||
                            !files.TryGetValue(document.LogicalPath, out var file) || file.Sha256 != document.CapturedSha256 ||
                            !QualifiedRecovery(xml, document)) continue;
                        recoveredTargets.TryAdd(document.LogicalPath, packages.Target.SourceId);
                        recoveryDocuments.Add(document);
                    }
                }
            }
            foreach (var bound in bindings.Documents)
            {
                Tick();
                var selected = bound.IsTarget;
                foreach (var owner in bound.Owners)
                {
                    Tick();
                    if (owner.Leaf.Address?.SequenceNumber != packages.Target.Manifest.SequenceNumber) continue;
                    if (owner.Qualified) selected = true;
                    else incomplete = true;
                }
                if (!selected) continue;
                applicable = true;
                if (!ActualStf(bound)) { incomplete = true; continue; }
                incomplete |= !bound.StructureComplete || !bound.Document.ReadComplete || bound.Document.DtdStatus != CheckStatus.Pass;
                foreach (var reference in bound.References)
                {
                    Tick();
                    if (reference.Status != StfReferenceStatus.Resolved || reference.Leaf?.Address is not { } address)
                    { incomplete = true; continue; }
                    var href = QualifiedContentHref(reference.Leaf);
                    if (href is null) { incomplete = true; continue; }
                    PackageReference content;
                    try { content = PackageLogicalPath.ResolveReference(address.SequenceNumber + "/" + address.BackboneRelativePath, href); }
                    catch (ArgumentException) { incomplete = true; continue; }
                    if (content.LogicalPath is not { } path || content.Query is not null || content.Fragment is not null ||
                        string.CompareOrdinal(path.Split('/')[0], address.SequenceNumber) > 0)
                    { incomplete = true; continue; }
                    if (!packages.Sequences.TryGetValue(path.Split('/')[0], out var capture)) { incomplete = true; continue; }
                    var files = 0;
                    foreach (var file in capture.Manifest.Files) { Tick(); if (file.LogicalPath == path) files++; }
                    if (files != 1) { incomplete = true; continue; }
                    string targetSource;
                    if (stfs.TryGetValue(path, out var targets))
                    {
                        if (targets.Count != 1 || !ActualStf(targets[0])) { incomplete = true; continue; }
                        targetSource = targets[0].SourceId;
                    }
                    else if (recoveredTargets.TryGetValue(path, out var recoveredSource)) targetSource = recoveredSource;
                    else
                    {
                        // Absence from the STF list proves a negative role only for a file
                        // actually included in a complete, correctly bound XML discovery scope.
                        if (!ProvenNonStf(capture, path)) incomplete = true;
                        continue;
                    }
                    if (path == bound.Document.LogicalPath)
                    { incomplete = true; continue; } // The archived "another STF" wording does not settle self-reference.
                    if (remaining <= 0) { incomplete = true; continue; }
                    remaining--;
                    findings.Add(new(RuleId, CheckStatus.Fail, rule.Severity, RuleId,
                        "This STF doc-content resolves through a backbone leaf to another actual STF file.",
                        reference.Element.Location with { FieldPath = "doc-content/@xlink:href", Files =
                            [new(bound.SourceId, bound.Document.LogicalPath), new(targetSource, path)] },
                        Expected: "A referenced content file that is not another STF", Actual: path));
                    retainProgress?.Invoke(new(RuleId, CheckStatus.Fail, "A reference to another STF is established; other references may remain unqualified.", findings.ToArray()));
                }
            }

            if (lifecycle.InputDigest == packages.Target.InputDigest && lifecycle.HistoryManifestDigest == packages.Baseline.Digest &&
                lifecycle.RulesDigest == context.Catalog.Digest && lifecycle.AssetManifestDigest == context.Assets.Digest &&
                lifecycle.LimitsDigest == packages.Target.Limits.Digest() && recoveryDocuments.Count > 0)
            {
                foreach (var document in recoveryDocuments)
                {
                    Tick();
                    var references = FdaRecoveredStfReferenceReader.Read(packages.Target, targetXml![0], document,
                        context, lifecycle.ProfileSnapshotId, Tick);
                    foreach (var reference in references)
                    {
                        Tick();
                        if (reference.Leaf is not { } leaf || QualifiedContentHref(leaf) is not { } href) continue;
                        PackageReference content;
                        try { content = PackageLogicalPath.ResolveReference(packages.Target.Manifest.SequenceNumber + "/index.xml", href); }
                        catch (ArgumentException) { continue; }
                        if (content.LogicalPath is not { } path || content.Query is not null || content.Fragment is not null ||
                            !path.StartsWith(packages.Target.Manifest.SequenceNumber + "/", StringComparison.Ordinal) || path == document.LogicalPath) continue;
                        var count = 0;
                        foreach (var file in packages.Target.Manifest.Files) { Tick(); if (file.LogicalPath == path) count++; }
                        if (count != 1) continue;
                        string targetSource;
                        if (stfs.TryGetValue(path, out var targets))
                        {
                            if (targets.Count != 1 || !ActualStf(targets[0])) continue;
                            targetSource = targets[0].SourceId;
                        }
                        else if (recoveredTargets.TryGetValue(path, out var recoveredSource)) targetSource = recoveredSource;
                        else continue;
                        if (remaining <= 0) continue;
                        remaining--;
                        findings.Add(new(RuleId, CheckStatus.Fail, rule.Severity, RuleId,
                            "This independently qualified recovered STF doc-content resolves through a current backbone leaf to another actual STF file.",
                            reference.Element.Location with { FieldPath = "doc-content/@xlink:href", Files =
                                [new(packages.Target.SourceId, document.LogicalPath), new(targetSource, path)] },
                            Expected: "A referenced content file that is not another STF", Actual: path));
                        retainProgress?.Invoke(new(RuleId, CheckStatus.Fail, "A recovered STF source references another STF; remaining recovery scope is unqualified.", findings.ToArray()));
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                }
            }

            bool QualifiedRecovery(PackageXmlInspection xml, ParsedStudyTaggingFile document)
            {
                if (!context.Assets.Assets.TryGetValue("stf-dtd", out var asset) ||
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
                    root.Location.NodePath == root.NodePath;
            }

            string? QualifiedContentHref(ParsedPackageLeaf leaf)
            {
                Tick();
                if (leaf.Address is not { } address || !packages.Sequences.TryGetValue(address.SequenceNumber, out var capture) ||
                    !xmlByDigest.TryGetValue(capture.InputDigest, out var matches) || matches.Count != 1) return null;
                if (address.ApplicationId != packages.Target.Manifest.ApplicationId || address.LeafId != leaf.Id) return null;
                var selected = context.ForSequence(address.SequenceNumber);
                var profile = address.SequenceNumber == packages.Target.Manifest.SequenceNumber ? lifecycle.ProfileSnapshotId :
                    packages.Baseline.Entries.Single(entry => entry.SequenceNumber == address.SequenceNumber).ProfileSnapshotId;
                var xml = matches[0];
                if (xml.ProfileSnapshotId != profile || xml.RulesDigest != selected.Catalog.Digest || xml.AssetManifestDigest != selected.Assets.Digest ||
                    xml.LimitsDigest != capture.Limits.Digest()) return null;
                var backbonePath = address.SequenceNumber + "/" + address.BackboneRelativePath;
                var documents = new List<ParsedBackbone>();
                foreach (var document in matches[0].Backbones) { Tick(); if (document.LogicalPath == backbonePath) documents.Add(document); }
                if (documents.Count != 1 || documents[0].ProfileSnapshotId != profile ||
                    documents[0].Kind is not (BackboneKind.Ich or BackboneKind.UsRegional)) return null;
                var elements = new List<ParsedXmlElement>();
                foreach (var element in documents[0].Elements) { Tick(); if (element.NodePath == leaf.NodePath) elements.Add(element); }
                if (elements.Count != 1 || elements[0] is not { Name: "leaf", LocalName: "leaf", NamespaceUri.Length: 0 }) return null;
                var original = elements[0];
                if (original.Location.LogicalPath != backbonePath || original.Location.NodePath != leaf.NodePath ||
                    leaf.Location.LogicalPath != backbonePath || leaf.Location.NodePath != leaf.NodePath ||
                    Explicit(original, "ID", "") != leaf.Id || Explicit(original, "operation", "") != leaf.Operation ||
                    leaf.Operation is not ("new" or "append" or "replace")) return null;
                var href = Explicit(original, "href", "http://www.w3c.org/1999/xlink");
                return href is not null && href == leaf.Href ? href : null;
            }

            string? Explicit(ParsedXmlElement element, string name, string ns)
            {
                var count = 0; string? value = null;
                foreach (var attribute in element.Attributes.Values)
                {
                    Tick();
                    if (attribute.LocalName != name || attribute.NamespaceUri != ns) continue;
                    count++;
                    if (!attribute.IsDefault && attribute.ExplicitValue == attribute.Value) value = attribute.ExplicitValue;
                }
                return count == 1 ? value : null;
            }

            bool ActualStf(BoundStudyTaggingFile bound)
            {
                if (observations.GetValueOrDefault((bound.InputDigest, bound.Document.LogicalPath)) != 1) return false;
                var roots = new List<ParsedXmlElement>();
                foreach (var element in bound.Document.Elements) { Tick(); if (element.ParentPath is null) roots.Add(element); }
                return roots.Count == 1 && roots[0] is { LocalName: "study", NamespaceUri: "http://www.ich.org/ectd" };
            }

            bool ProvenNonStf(ICapturedPackageInput capture, string path)
            {
                Tick();
                var number = capture.Manifest.SequenceNumber;
                var selected = context.ForSequence(number);
                var profile = number == packages.Target.Manifest.SequenceNumber ? lifecycle.ProfileSnapshotId :
                    packages.Baseline.Entries.Single(entry => entry.SequenceNumber == number).ProfileSnapshotId;
                if (!path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || path.StartsWith(number + "/util/", StringComparison.Ordinal) ||
                    !xmlByDigest.TryGetValue(capture.InputDigest, out var matches) || matches.Count != 1) return false;
                var xml = matches[0];
                if (xml.ProfileSnapshotId != profile || xml.RulesDigest != selected.Catalog.Digest || xml.AssetManifestDigest != selected.Assets.Digest ||
                    xml.LimitsDigest != capture.Limits.Digest() || !xml.StudyTaggingFiles.InventoryComplete) return false;
                foreach (var document in xml.Backbones) { Tick(); if (document.LogicalPath == path) return false; }
                foreach (var document in xml.StudyTaggingFiles.Documents) { Tick(); if (document.LogicalPath == path) return false; }
                foreach (var document in xml.StudyTaggingFiles.RegionalMisclassificationCandidates) { Tick(); if (document.LogicalPath == path) return false; }
                return true;
            }
        }
        catch (CrossReferenceWorkLimitException) { incomplete = true; }
        cancellationToken.ThrowIfCancellationRequested();
        return new(RuleId, findings.Count > 0 ? CheckStatus.Fail : incomplete ? CheckStatus.NotEvaluated : applicable ? CheckStatus.Pass : CheckStatus.NotApplicable,
            "Checked actual target STFs and qualified current-owner historical sources through exact leaf/content references, including separately qualified current regional-misclassification content targets. Complete DTD-valid recovered sources have independent connected-tree and original-reference qualification through current ICH leaves; they are not added to ordinary bindings or inventory. Ordinary retained root/reference facts can establish another STF despite later tail damage. Recovered source tail damage, historical reference expansion, self-reference interpretation and other unqualified content identities remain unknown; local passes do not establish full FDA 1799 coverage.", findings);

        void Tick() { cancellationToken.ThrowIfCancellationRequested(); if (work-- <= 0) throw new CrossReferenceWorkLimitException(); }
    }
    private static RuleCheckResult Unknown(string reason) => new(RuleId, CheckStatus.NotEvaluated, reason);
    private sealed class CrossReferenceWorkLimitException : Exception;
}
