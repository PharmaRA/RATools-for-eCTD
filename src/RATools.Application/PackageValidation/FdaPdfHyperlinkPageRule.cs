using System.Globalization;
using RATools.Domain.PackageValidation;

namespace RATools.Application.PackageValidation;

internal static class FdaPdfHyperlinkPageRule
{
    internal const string RuleId = "FDA47-5202";
    internal sealed class Inspection
    {
        private sealed record Hyperlink(string Source, string ObjectPath, string Target, long Index, bool Named = false,
            PdfNamedDestinationKey? Key = null);
        private readonly PackageDeliveryInput _input;
        private readonly CancellationToken _token;
        private readonly Action<RuleCheckResult>? _progress;
        private readonly Dictionary<string, PackageInputFile> _expected = new(StringComparer.Ordinal);
        private readonly HashSet<string> _current = new(StringComparer.Ordinal);
        private readonly HashSet<string> _observed = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _pageCounts = new(StringComparer.Ordinal);
        private readonly HashSet<string> _noNamedDestinations = new(StringComparer.Ordinal);
        private readonly Dictionary<string, PdfNamedDestinationIndex> _namedIndexes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Hyperlink>> _pending = new(StringComparer.Ordinal);
        private readonly List<ValidationFinding> _findings = [];
        private readonly ValidationRuleDescriptor? _rule;
        private RuleCheckResult? _terminal;
        private int _work;
        private int _links;
        public int FindingCount => _findings.Count;

        internal Inspection(PackageDeliveryInput input, PackageFileInspection files, PackageStandardsContext context,
            CancellationToken token, Action<RuleCheckResult>? progress = null)
        {
            _input = input; _token = token; _progress = progress; _work = input.Packages.Target.Limits.MaxPdfObjects;
            _rule = context.Catalog.ForProfile(files.ProfileSnapshotId).SingleOrDefault(item => item.InternalRuleId == RuleId);
            if (_rule is null) return;
            _terminal = Unknown("Qualified hyperlink destination or complete target page evidence is unavailable.");
            progress?.Invoke(_terminal); token.ThrowIfCancellationRequested();
            if (_rule.AuthorityRuleId != "5202" || _rule.RuleVersion != "4.7.1" || _rule.SourceId != "fda-validation-criteria-4.7" ||
                !context.Catalog.Sources.TryGetValue(_rule.SourceId, out var source) || source.Kind != RuleSourceKind.RegulatorySpecification ||
                source.Version != "4.7" || source.VerificationStatus != "Verified" || source.Sha256 != "2b390199bebb1b7cde65926d027120ae576ca304f2628950cc51d2c9e4a3ab8c" ||
                !context.HasArchivedOfficialSource(source) || context.SelectionDate is null) return;
            if (context.SelectionDate < new DateOnly(2013, 4, 30))
            { _terminal = new(RuleId, CheckStatus.NotApplicable, "The selection precedes FDA 5202."); return; }
            if (files.InputDigest != input.InputDigest || files.HistoryManifestDigest != input.Packages.Baseline.Digest || files.RulesDigest != context.Catalog.Digest ||
                files.AssetManifestDigest != context.Assets.Digest || files.LimitsDigest != input.Packages.Target.Limits.Digest()) return;
            foreach (var capture in input.Packages.Sequences.Values)
                foreach (var file in capture.Manifest.Files)
                {
                    token.ThrowIfCancellationRequested(); if (_work-- <= 0) return;
                    if (!file.LogicalPath.StartsWith(capture.Manifest.SequenceNumber + "/", StringComparison.Ordinal)) return;
                    if (!file.LogicalPath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!_expected.TryAdd(file.LogicalPath, file)) return;
                    if (capture == input.Packages.Target) _current.Add(file.LogicalPath);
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
                facts.Basics.IsEncrypted || facts.Basics.PageCount is null or < 1) return;
            if (facts.QualifiedPageCount is > 0 && facts.QualifiedPageCount == facts.Basics.PageCount)
            {
                var count = facts.QualifiedPageCount.Value;
                _pageCounts.Add(document.LogicalPath, count);
                if (_pending.TryGetValue(document.LogicalPath, out var waiting))
                    foreach (var link in waiting)
                    {
                        _token.ThrowIfCancellationRequested(); if (_work-- <= 0) return;
                        if (link.Named || link.Index < count) continue;
                        if (remaining <= 0) return;
                        Publish(link, count); remaining--;
                    }
            }
            if (facts.NamedDestinationIndex is { } namedIndex) _namedIndexes.Add(document.LogicalPath, namedIndex);
            if (facts.HasNoNamedDestinations && facts.Destinations.Count == 0)
                _noNamedDestinations.Add(document.LogicalPath);
            if (_noNamedDestinations.Contains(document.LogicalPath) || _namedIndexes.ContainsKey(document.LogicalPath))
            {
                if (_pending.TryGetValue(document.LogicalPath, out var waiting))
                    foreach (var link in waiting)
                    {
                        _token.ThrowIfCancellationRequested(); if (_work-- <= 0) return;
                        if (!link.Named) continue;
                        var missingName = MissingName(link);
                        if (!missingName && !MissingNamedPage(link)) continue;
                        if (remaining <= 0) return;
                        if (missingName) PublishMissingName(link); else PublishMissingNamedPage(link);
                        remaining--;
                    }
            }
            if (!_current.Contains(document.LogicalPath) || facts.QualifiedPageCount != facts.Basics.PageCount) return;
            var paths = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var link in facts.HyperlinkFiles)
            {
                _token.ThrowIfCancellationRequested(); if (_work-- <= 0) return;
                if (string.IsNullOrWhiteSpace(link.ObjectPath)) continue;
                paths[link.ObjectPath] = paths.GetValueOrDefault(link.ObjectPath) + 1;
            }
            foreach (var link in facts.HyperlinkFiles)
            {
                _token.ThrowIfCancellationRequested();
                if (_work-- <= 0 || ++_links > _input.Packages.Target.Limits.MaxPdfLinks) return;
                var named = link.HasQualifiedNamedDestination;
                if ((named ? link.ZeroBasedPageIndex is not null : link.ZeroBasedPageIndex is null or < 0 || link.NamedDestinationKey is not null) || string.IsNullOrWhiteSpace(link.ObjectPath) ||
                    paths[link.ObjectPath] != 1 || string.IsNullOrWhiteSpace(link.FileSpecification) || link.PageNumber < 1 || link.PageNumber > facts.QualifiedPageCount) continue;
                var file = link.FileSpecification;
                if (file.Contains('\\') || file.StartsWith('/') || file.Contains(':')) continue;
                string? target;
                try
                {
                    var value = string.Join('/', file.Split('/').Select(part => part is "." or ".." ? part : Uri.EscapeDataString(part)));
                    target = PackageLogicalPath.ResolveReference(document.LogicalPath, value).LogicalPath;
                }
                catch (ArgumentException) { continue; }
                if (target is null || !_expected.ContainsKey(target) || string.CompareOrdinal(target.Split('/')[0], _input.Packages.Target.Manifest.SequenceNumber) > 0) continue;
                var index = link.ZeroBasedPageIndex ?? 0;
                var pending = new Hyperlink(document.LogicalPath, link.ObjectPath, target, index, named, link.NamedDestinationKey);
                if (named && MissingName(pending))
                {
                    if (remaining <= 0) return;
                    PublishMissingName(pending); remaining--;
                }
                else if (named && MissingNamedPage(pending))
                {
                    if (remaining <= 0) return;
                    PublishMissingNamedPage(pending); remaining--;
                }
                else if (!named && _pageCounts.TryGetValue(target, out var count))
                {
                    if (index < count) continue;
                    if (remaining <= 0) return;
                    Publish(pending, count); remaining--;
                }
                else
                {
                    if (!_pending.TryGetValue(target, out var waiting)) _pending.Add(target, waiting = []);
                    waiting.Add(pending);
                }
            }
        }

        private bool MissingName(Hyperlink link)
        {
            if (_noNamedDestinations.Contains(link.Target)) return true;
            if (link.Key is not { Value.Length: > 0 } key || !_namedIndexes.TryGetValue(link.Target, out var index) ||
                !(key.IsByteString ? index.ByteStringsComplete : index.NamesComplete)) return false;
            foreach (var candidate in key.IsByteString ? index.ByteStrings : index.Names)
            {
                _token.ThrowIfCancellationRequested(); if (_work-- <= 0) return false;
                if (string.Equals(candidate, key.Value, StringComparison.Ordinal)) return false;
            }
            return true;
        }

        private void PublishMissingName(Hyperlink link)
        {
            var targetCapture = _input.Packages.Sequences[link.Target.Split('/')[0]];
            _findings.Add(new(RuleId, CheckStatus.Fail, _rule!.Severity, RuleId,
                "A qualified named remote hyperlink has no matching key in its independently captured target's complete corresponding destination index, or the target has no named-destination containers.",
                new(_input.Packages.Target.Manifest.SequenceNumber, link.Source, FieldPath: link.ObjectPath + "; named-destination",
                    Files: [new(_input.Packages.Target.SourceId, link.Source), new(targetCapture.SourceId, link.Target)]),
                "A matching target named destination", link.Target + "; named destination absent",
                "Corrective action may be necessary and you will be contacted if it is necessary. Ensure that documents in future submissions do not have links pointing to non-existent pages or named destinations."));
            _progress?.Invoke(new(RuleId, CheckStatus.Fail, "A missing named hyperlink destination is established; other destinations may remain unknown.", _findings.ToArray()));
            _token.ThrowIfCancellationRequested();
        }

        private bool MissingNamedPage(Hyperlink link)
        {
            if (link.Key is not { Value.Length: > 0 } key || !_pageCounts.ContainsKey(link.Target) ||
                !_namedIndexes.TryGetValue(link.Target, out var index) ||
                !(key.IsByteString ? index.ByteStringsComplete : index.NamesComplete)) return false;
            var present = 0; var missing = 0;
            foreach (var candidate in key.IsByteString ? index.ByteStrings : index.Names)
            {
                _token.ThrowIfCancellationRequested(); if (_work-- <= 0) return false;
                if (string.Equals(candidate, key.Value, StringComparison.Ordinal)) present++;
            }
            if (present != 1) return false;
            foreach (var candidate in key.IsByteString ? index.MissingPageByteStrings : index.MissingPageNames)
            {
                _token.ThrowIfCancellationRequested(); if (_work-- <= 0) return false;
                if (string.Equals(candidate, key.Value, StringComparison.Ordinal)) missing++;
            }
            return missing == 1;
        }

        private void PublishMissingNamedPage(Hyperlink link)
        {
            var targetCapture = _input.Packages.Sequences[link.Target.Split('/')[0]];
            _findings.Add(new(RuleId, CheckStatus.Fail, _rule!.Severity, RuleId,
                "A qualified named remote hyperlink resolves to a qualified standard-view destination whose page reference is absent from the target's complete original page tree.",
                new(_input.Packages.Target.Manifest.SequenceNumber, link.Source, FieldPath: link.ObjectPath + "; named-destination-page",
                    Files: [new(_input.Packages.Target.SourceId, link.Source), new(targetCapture.SourceId, link.Target)]),
                "A named destination referencing a page in the target document", link.Target + "; named destination page absent",
                "Corrective action may be necessary and you will be contacted if it is necessary. Ensure that documents in future submissions do not have links pointing to non-existent pages or named destinations."));
            _progress?.Invoke(new(RuleId, CheckStatus.Fail, "A missing named hyperlink target page is established; other destinations may remain unknown.", _findings.ToArray()));
            _token.ThrowIfCancellationRequested();
        }

        private void Publish(Hyperlink link, int count)
        {
            var targetCapture = _input.Packages.Sequences[link.Target.Split('/')[0]];
            _findings.Add(new(RuleId, CheckStatus.Fail, _rule!.Severity, RuleId,
                "A qualified remote hyperlink page index is outside the complete target PDF page tree.",
                new(_input.Packages.Target.Manifest.SequenceNumber, link.Source, FieldPath: link.ObjectPath + "; destination-page",
                    Files: [new(_input.Packages.Target.SourceId, link.Source), new(targetCapture.SourceId, link.Target)]),
                "Zero-based page index below " + count.ToString(CultureInfo.InvariantCulture),
                link.Target + "; zero-based-index=" + link.Index.ToString(CultureInfo.InvariantCulture),
                "Corrective action may be necessary and you will be contacted if it is necessary. Ensure that documents in future submissions do not have links pointing to non-existent pages or named destinations."));
            _progress?.Invoke(new(RuleId, CheckStatus.Fail, "An out-of-range hyperlink page is established; other destinations may remain unknown.", _findings.ToArray()));
            _token.ThrowIfCancellationRequested();
        }

        internal RuleCheckResult? Finish(bool interrupted)
        {
            if (_rule is null) return null;
            if (_terminal is not null) return _terminal;
            return new(RuleId, _findings.Count > 0 ? CheckStatus.Fail : !interrupted && _current.Count == 0 ? CheckStatus.NotApplicable : CheckStatus.NotEvaluated,
                "Qualified current page-Link GoToR indexes use complete independently capture-bound target page trees. Original-qualified named links use complete corresponding name-object or byte-string indexes, or qualified absence of both containers. A unique matching key can additionally fail when frozen direct-array or original-qualified standalone array, independent D-dictionary with direct/indirect standard-view array, or exact-owner-path-qualified inline D-dictionary with direct or separately original-qualified indirect standard-view array evidence proves its page reference absent from the complete original target page tree. Original-qualified destination dictionaries may additionally contain direct S/GoTo and optional Type/Action; all original keys must be unique. Original direct null or one-hop identity-bound original null objects for S/Type/Next mean omission; null S does not establish GoTo action identity or authorize Type/Action; absent objects, further references, non-null Next and unknown attributes remain unqualified. Standard view coordinate/zoom parameters may use one-hop identity-bound original finite numbers or null objects; mode names may be direct or one-hop original-qualified standard names, and all resolved parameters must satisfy the view grammar. Other destination values remain unqualified. Source Catalog, page tree, annotation and action need original identity and unique keys. Incomplete indexes, unsupported key encodings, internal hyperlinks, other actions, annotation variants, missing/unreadable targets, unselected history and historical source PDFs remain unqualified; no Pass is emitted.", _findings.ToArray());
        }
    }
    private static RuleCheckResult Unknown(string reason) => new(RuleId, CheckStatus.NotEvaluated, reason);
}
