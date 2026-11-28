using RATools.Domain.PackageValidation;

namespace RATools.Application.PackageValidation;

internal static class FdaAttributeWhitespaceRule
{
    internal const string RuleId = "FDA47-1344";

    internal static IEnumerable<RuleCheckResult> Inspect(ICapturedPackageInput target, PackageLifecycleInspection lifecycle,
        PackageStandardsContext context, int remaining, CancellationToken cancellationToken)
    {
        var rule = context.Catalog.ForProfile(lifecycle.ProfileSnapshotId).SingleOrDefault(item => item.InternalRuleId == RuleId);
        if (rule is null) yield break;
        cancellationToken.ThrowIfCancellationRequested();
        if (rule.AuthorityRuleId != "1344" || rule.RuleVersion != "4.7.1" || rule.SourceId != "fda-validation-criteria-4.7" ||
            !context.Catalog.Sources.TryGetValue(rule.SourceId, out var source) || source.Kind != RuleSourceKind.RegulatorySpecification ||
            source.Version != "4.7" || source.VerificationStatus != "Verified" || source.Sha256 != "2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c" ||
            !context.HasArchivedOfficialSource(source) || context.SelectionDate is null)
        {
            yield return new(RuleId, CheckStatus.NotEvaluated, "FDA 1344 requires the archived criteria and an explicit selection date.");
            yield break;
        }
        if (context.SelectionDate < new DateOnly(2008, 3, 10))
        {
            yield return new(RuleId, CheckStatus.NotApplicable, "The selection precedes the effective date of FDA 1344.");
            yield break;
        }
        var limits = target.Limits;
        var observations = lifecycle.XmlInspections.Where(item => item.InputDigest == target.InputDigest && item.ProfileSnapshotId == lifecycle.ProfileSnapshotId).Take(2).ToArray();
        if (lifecycle.InputDigest != target.InputDigest || lifecycle.RulesDigest != context.Catalog.Digest ||
            lifecycle.AssetManifestDigest != context.Assets.Digest || lifecycle.LimitsDigest != limits.Digest() || observations.Length != 1 ||
            observations[0].RulesDigest != context.Catalog.Digest || observations[0].AssetManifestDigest != context.Assets.Digest ||
            observations[0].LimitsDigest != limits.Digest())
        {
            yield return new(RuleId, CheckStatus.NotEvaluated, "FDA 1344 requires one exact target XML observation bound to rules, assets and limits.");
            yield break;
        }
        var xml = observations[0];
        var incomplete = xml.Backbones.Count == 0 ||
            !xml.StudyTaggingFiles.InventoryComplete ||
            xml.StudyTaggingFiles.RegionalMisclassificationCandidates.Count > 0 ||
            !xml.Checks.Any(check => check.RuleId == "XML-OFFLINE" && check.Status == CheckStatus.Pass) ||
            !xml.Checks.Any(check => check.RuleId == "XML-LIMITS" && check.Status == CheckStatus.Pass) ||
            xml.Checks.SelectMany(check => check.Findings).Any(finding => finding.Code == "INVALID_REGIONAL_BACKBONE_REFERENCE");
        var findings = new List<ValidationFinding>();
        var work = limits.MaxXmlNodes;
        var documents = xml.Backbones.Select(document => (document.LogicalPath, ReadComplete: document.ReadComplete && document.ProfileSnapshotId == lifecycle.ProfileSnapshotId,
                document.Elements, Leaves: (IEnumerable<ParsedPackageLeaf>)document.Leaves, Recovered: (ParsedStudyTaggingFile?)null))
            .Concat(xml.StudyTaggingFiles.Documents.Select(document => (document.LogicalPath, document.ReadComplete,
                document.Elements, Leaves: Enumerable.Empty<ParsedPackageLeaf>(), Recovered: (ParsedStudyTaggingFile?)null)))
            .Concat(xml.StudyTaggingFiles.RegionalMisclassificationCandidates.Select(document => (document.LogicalPath, document.ReadComplete,
                document.Elements, Leaves: Enumerable.Empty<ParsedPackageLeaf>(), Recovered: (ParsedStudyTaggingFile?)document))).ToArray();
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var duplicatePaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (work-- <= 0) { incomplete = true; break; }
            if (!paths.Add(document.LogicalPath)) duplicatePaths.Add(document.LogicalPath);
        }
        foreach (var document in documents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (work-- <= 0) { incomplete = true; break; }
            if (!document.ReadComplete || !document.LogicalPath.StartsWith(target.Manifest.SequenceNumber + "/", StringComparison.Ordinal) ||
                (document.Recovered is null ? duplicatePaths.Contains(document.LogicalPath) : !QualifiedRecovery(document.Recovered)))
            { incomplete = true; continue; }
            var nodes = new HashSet<string>(StringComparer.Ordinal);
            var unique = true;
            foreach (var element in document.Elements)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (work-- <= 0) { unique = false; break; }
                if (!nodes.Add(element.NodePath) || element.Location.LogicalPath != document.LogicalPath || element.Location.NodePath != element.NodePath) unique = false;
            }
            var leaves = new Dictionary<string, ParsedPackageLeaf>(StringComparer.Ordinal);
            foreach (var leaf in document.Leaves)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (work-- <= 0) { unique = false; break; }
                if (!leaves.TryAdd(leaf.NodePath, leaf) || !nodes.Contains(leaf.NodePath) ||
                    leaf.Location.LogicalPath != document.LogicalPath || leaf.Location.NodePath != leaf.NodePath) unique = false;
            }
            if (!unique) { incomplete = true; continue; }
            foreach (var element in document.Elements)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (work-- <= 0) { incomplete = true; break; }
                foreach (var attribute in element.Attributes.Values)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (work-- <= 0) { incomplete = true; break; }
                    if (attribute.IsDefault) continue;
                    if (attribute.ExplicitValue is not { } value) { incomplete = true; continue; }
                    if (!value.StartsWith(' ') && !value.EndsWith(' ')) continue;
                    if (remaining <= 0) { incomplete = true; continue; }
                    remaining--;
                    findings.Add(new(RuleId, CheckStatus.Fail, rule.Severity, RuleId,
                        "The explicitly supplied attribute value starts or ends with a space before DTD type normalization.",
                        element.Location with { FieldPath = "@" + attribute.Name, Line = attribute.Line, Column = attribute.Column,
                            LeafId = leaves.GetValueOrDefault(element.NodePath)?.Id, Files = [new(target.SourceId, document.LogicalPath)] },
                        Actual: value, RecommendedAction: "Review the source attribute value and the submission procedure for leading or trailing spaces."));
                }
            }
        }
        yield return new(RuleId, findings.Count > 0 ? CheckStatus.Fail : incomplete ? CheckStatus.NotEvaluated : CheckStatus.Pass,
            "Checked explicit target backbone and discovered STF attributes, including separately qualified regional-misclassification observations, before DTD type normalization. Default attributes are excluded; other XML scopes remain unqualified.", findings);

        bool QualifiedRecovery(ParsedStudyTaggingFile document)
        {
            if (!context.Assets.Assets.TryGetValue("stf-dtd", out var asset) ||
                asset.Sha256 != "e6d47695501e263534a89a2b7bf7018c92e12a11c3dd82fc1d0c462bfa52c81f" ||
                asset.LogicalPath != "util/dtd/ich-stf-v2-2.dtd") return false;
            var candidateCount = 0;
            foreach (var candidate in xml.StudyTaggingFiles.RegionalMisclassificationCandidates)
            {
                cancellationToken.ThrowIfCancellationRequested(); if (work-- <= 0) return false;
                if (candidate.LogicalPath == document.LogicalPath) candidateCount++;
            }
            if (candidateCount != 1) return false;
            foreach (var ordinary in xml.StudyTaggingFiles.Documents)
            {
                cancellationToken.ThrowIfCancellationRequested(); if (work-- <= 0) return false;
                if (ordinary.LogicalPath == document.LogicalPath) return false;
            }
            ParsedBackbone? regional = null;
            foreach (var backbone in xml.Backbones)
            {
                cancellationToken.ThrowIfCancellationRequested(); if (work-- <= 0) return false;
                if (backbone.LogicalPath != document.LogicalPath) continue;
                if (regional is not null) return false;
                regional = backbone;
            }
            if (regional is null || regional.Kind != BackboneKind.UsRegional || regional.ProfileSnapshotId != lifecycle.ProfileSnapshotId ||
                regional.ReadComplete || regional.DtdStatus == CheckStatus.Pass || regional.Elements.Count != 0) return false;
            PackageInputFile? captured = null;
            foreach (var file in target.Manifest.Files)
            {
                cancellationToken.ThrowIfCancellationRequested(); if (work-- <= 0) return false;
                if (file.LogicalPath != document.LogicalPath) continue;
                if (captured is not null) return false;
                captured = file;
            }
            if (captured is null || captured.Sha256 != document.CapturedSha256) return false;
            var pinned = false;
            foreach (var resolved in document.ResolvedAssets)
            {
                cancellationToken.ThrowIfCancellationRequested(); if (work-- <= 0) return false;
                if (resolved == "stf-dtd") pinned = true;
            }
            ParsedXmlElement? root = null;
            foreach (var element in document.Elements)
            {
                cancellationToken.ThrowIfCancellationRequested(); if (work-- <= 0) return false;
                if (element.ParentPath is not null) continue;
                if (root is not null) return false;
                root = element;
            }
            return pinned && root is { Name: "ectd:study", LocalName: "study", NamespaceUri: "http://www.ich.org/ectd" } &&
                root.Location.LogicalPath == document.LogicalPath && root.Location.NodePath == root.NodePath &&
                root.Location.SequenceNumber == target.Manifest.SequenceNumber;
        }
    }
}
