using RATools.Domain.PackageValidation;

namespace RATools.Application.PackageValidation;

internal static class FdaPdfNonRelativeHyperlinkRule
{
    internal const string RuleId = "FDA47-5215";
    internal sealed class Inspection
    {
        private readonly PackageDeliveryInput _input;
        private readonly CancellationToken _token;
        private readonly Action<RuleCheckResult>? _progress;
        private readonly Dictionary<string, PackageInputFile> _expected = new(StringComparer.Ordinal);
        private readonly HashSet<string> _observed = new(StringComparer.Ordinal);
        private readonly List<ValidationFinding> _findings = [];
        private readonly ValidationRuleDescriptor? _rule;
        private RuleCheckResult? _terminal;
        private int _work;
        public int FindingCount => _findings.Count;

        internal Inspection(PackageDeliveryInput input, PackageFileInspection files, PackageStandardsContext context,
            CancellationToken token, Action<RuleCheckResult>? progress = null)
        {
            _input = input; _token = token; _progress = progress; _work = input.Packages.Target.Limits.MaxPdfObjects;
            _rule = context.Catalog.ForProfile(files.ProfileSnapshotId).SingleOrDefault(item => item.InternalRuleId == RuleId);
            if (_rule is null) return;
            _terminal = Unknown("Qualified non-relative hyperlink evidence is incomplete.");
            progress?.Invoke(_terminal); token.ThrowIfCancellationRequested();
            if (_rule.AuthorityRuleId != "5215" || _rule.RuleVersion != "4.7.1" || _rule.SourceId != "fda-validation-criteria-4.7" ||
                !context.Catalog.Sources.TryGetValue(_rule.SourceId, out var source) || source.Kind != RuleSourceKind.RegulatorySpecification ||
                source.Version != "4.7" || source.VerificationStatus != "Verified" || source.Sha256 != "2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c" ||
                !context.HasArchivedOfficialSource(source) || context.SelectionDate is null) return;
            if (context.SelectionDate < new DateOnly(2013, 4, 30))
            { _terminal = new(RuleId, CheckStatus.NotApplicable, "The selection precedes FDA 5215."); return; }
            if (files.InputDigest != input.InputDigest || files.HistoryManifestDigest != input.Packages.Baseline.Digest || files.RulesDigest != context.Catalog.Digest ||
                files.AssetManifestDigest != context.Assets.Digest || files.LimitsDigest != input.Packages.Target.Limits.Digest()) return;
            foreach (var file in input.Packages.Target.Manifest.Files)
            {
                token.ThrowIfCancellationRequested(); if (_work-- <= 0) return;
                if (file.LogicalPath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && !_expected.TryAdd(file.LogicalPath, file)) return;
            }
            _terminal = null;
        }

        internal void Observe(PackagePdfDocument document, int remaining)
        {
            if (_rule is null || _terminal is not null) return;
            _token.ThrowIfCancellationRequested(); if (_work-- <= 0) return;
            if (!_expected.TryGetValue(document.LogicalPath, out var captured) || !_observed.Add(document.LogicalPath) ||
                document.CapturedSha256 != captured.Sha256 || document.Facts is not { } facts ||
                facts.ContentProcessing != PdfContentProcessingStatus.Processed || facts.Basics.ParseError is not null ||
                facts.Basics.PageCount is null or < 1 || facts.Basics.IsEncrypted || facts.QualifiedPageCount != facts.Basics.PageCount) return;
            var paths = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var link in facts.HyperlinkFiles)
            {
                _token.ThrowIfCancellationRequested(); if (_work-- <= 0) return;
                if (string.IsNullOrWhiteSpace(link.ObjectPath)) continue;
                paths[link.ObjectPath] = paths.GetValueOrDefault(link.ObjectPath) + 1;
            }
            foreach (var link in facts.HyperlinkFiles)
            {
                _token.ThrowIfCancellationRequested(); if (_work-- <= 0 || remaining <= 0) return;
                var file = link.FileSpecification;
                // PDF file specifications are literal: do not URI-decode, trim, or use OS path rules.
                if (string.IsNullOrWhiteSpace(link.ObjectPath) || paths[link.ObjectPath] != 1 || link.PageNumber < 1 || link.PageNumber > facts.QualifiedPageCount ||
                    !IsQualifiedAbsolute(file)) continue;
                _findings.Add(new(RuleId, CheckStatus.Fail, _rule.Severity, RuleId,
                    "A qualified page hyperlink uses a slash-rooted absolute PDF file specification.",
                    new(_input.Packages.Target.Manifest.SequenceNumber, document.LogicalPath, FieldPath: link.ObjectPath,
                        Files: [new(_input.Packages.Target.SourceId, document.LogicalPath)]), "Relative hyperlink file specification", "AbsoluteFileSpecification",
                    "Corrective action may be necessary and you will be contacted if it is necessary. Ensure that documents in future submissions do not have non-relative hyperlinks."));
                remaining--;
                _progress?.Invoke(new(RuleId, CheckStatus.Fail, "A non-relative hyperlink is established; other links may remain unknown.", _findings.ToArray()));
                _token.ThrowIfCancellationRequested();
            }
        }

        internal RuleCheckResult? Finish(bool interrupted)
        {
            if (_rule is null) return null;
            if (_terminal is not null) return _terminal;
            return new(RuleId, _findings.Count > 0 ? CheckStatus.Fail : !interrupted && _expected.Count == 0 ? CheckStatus.NotApplicable : CheckStatus.NotEvaluated,
                "Only qualified current page-Link GoToR actions with slash-rooted absolute file specifications are covered. URI actions, platform/drive variants, other file/action encodings, annotation variants, historical sources and complete referenced-guidance qualification remain incomplete; no Pass is emitted.", _findings.ToArray());
        }
    }
    private static bool IsQualifiedAbsolute(string? file)
    {
        if (string.IsNullOrEmpty(file) || file[0] != '/') return false;
        bool hasFileName = false;
        for (int i = 1; i < file.Length; i++)
        {
            char c = file[i];
            if (c is < ' ' or > '~' or ':') return false;
            if (c == '\\')
            {
                // PDF Reference 1.7 §3.10.1: after string decoding, \/ is data in a component.
                if (++i >= file.Length || file[i] != '/') return false;
                hasFileName = true;
            }
            else hasFileName = c != '/';
        }
        return hasFileName;
    }

    private static RuleCheckResult Unknown(string reason) => new(RuleId, CheckStatus.NotEvaluated, reason);
}
