using RATools.Domain.PackageValidation;

namespace RATools.Application.PackageValidation;

internal static class FdaPdfLinearizationRule
{
    internal const string RuleId = "FDA47-5040";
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
            _terminal = Unknown("The linearization inspection is not qualified or did not complete.");
            progress?.Invoke(_terminal); token.ThrowIfCancellationRequested();
            if (_rule.AuthorityRuleId != "5040" || _rule.RuleVersion != "4.7.1" || _rule.SourceId != "fda-validation-criteria-4.7" ||
                !context.Catalog.Sources.TryGetValue(_rule.SourceId, out var source) || source.Kind != RuleSourceKind.RegulatorySpecification ||
                source.Version != "4.7" || source.VerificationStatus != "Verified" || source.Sha256 != "2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c" ||
                !context.HasArchivedOfficialSource(source) || context.SelectionDate is null) return;
            if (context.SelectionDate < new DateOnly(2013, 4, 30))
            { _terminal = new(RuleId, CheckStatus.NotApplicable, "The selection precedes FDA 5040."); return; }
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
                facts.Basics.PageCount is null or < 1 || facts.Basics.IsEncrypted ||
                facts.Linearization is not (PdfLinearizationStatus.MissingFirstObjectDeclaration or PdfLinearizationStatus.NonDictionaryFirstObject or PdfLinearizationStatus.NonNumericDeclaration or PdfLinearizationStatus.MissingRequiredParameter or PdfLinearizationStatus.DeclaredLengthExceedsFile) || remaining <= 0) return;
            var notDictionary = facts.Linearization == PdfLinearizationStatus.NonDictionaryFirstObject;
            var nonNumeric = facts.Linearization == PdfLinearizationStatus.NonNumericDeclaration;
            var missingParameter = facts.Linearization == PdfLinearizationStatus.MissingRequiredParameter;
            var lengthExceedsFile = facts.Linearization == PdfLinearizationStatus.DeclaredLengthExceedsFile;
            _findings.Add(new(RuleId, CheckStatus.Fail, _rule.Severity, RuleId,
                notDictionary ? "The complete physical first PDF object is not the required linearization dictionary." :
                nonNumeric ? "The complete physical first PDF dictionary has a non-numeric Linearized declaration; a direct number is required." :
                missingParameter ? "The complete physical first PDF dictionary declares linearization format 1.0 but lacks at least one required L, H, O, E, N or T parameter." :
                lengthExceedsFile ? "The complete physical first PDF dictionary declares linearization format 1.0 with an exact integer L greater than the actual captured file length." :
                "The complete physical first PDF object lacks the required linearization declaration.",
                new(_input.Packages.Target.Manifest.SequenceNumber, document.LogicalPath, FieldPath: "pdf-first-object/Linearized", Files: [new(_input.Packages.Target.SourceId, document.LogicalPath)]),
                "Fast Web Access enabled", notDictionary ? "Non-dictionary first object" : nonNumeric ? "Non-numeric Linearized declaration" : missingParameter ? "Missing required linearization parameter" : lengthExceedsFile ? "Declared linearization length exceeds file" : "Missing first-object Linearized declaration",
                "Ensure documents in future submissions are created with the Fast Web Access option."));
            _progress?.Invoke(new(RuleId, CheckStatus.Fail, "A linearization necessary-condition failure is established; other PDF evidence may remain unknown.", _findings.ToArray()));
            _token.ThrowIfCancellationRequested();
        }

        internal RuleCheckResult? Finish(bool interrupted)
        {
            if (_rule is null) return null;
            if (_terminal is not null) return _terminal;
            return new(RuleId, _findings.Count > 0 ? CheckStatus.Fail : !interrupted && _expected.Count == 0 ? CheckStatus.NotApplicable : CheckStatus.NotEvaluated,
                "A complete physical first object within 1024 bytes establishes a necessary-condition failure when its dictionary lacks Linearized, its declaration has a recognized non-numeric type, its original 1/1.0 declaration omits a required L/H/O/E/N/T entry or assigns it a direct null, its exact integer L exceeds the actual file length, or the first object is a qualified non-dictionary type. Equal or shorter declared lengths do not validate linearization. Other format spellings, streams, references, hint streams, offsets, other parameter validity, incremental updates, interrupted reads, historical references and non-PDF-named contents remain unqualified; no Pass is emitted.", _findings.ToArray());
        }
    }
    private static RuleCheckResult Unknown(string reason) => new(RuleId, CheckStatus.NotEvaluated, reason);
}
