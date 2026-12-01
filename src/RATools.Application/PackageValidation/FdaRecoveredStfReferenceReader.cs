using RATools.Domain.PackageValidation;

namespace RATools.Application.PackageValidation;

// Caller first qualifies exact recovered identity. This reader supplies only
// independently observed current references, never synthetic owner bindings.
internal static class FdaRecoveredStfReferenceReader
{
    internal static IEnumerable<StfDocumentReference> Read(ICapturedPackageInput capture, PackageXmlInspection xml,
        ParsedStudyTaggingFile source, PackageStandardsContext context, string profile, Action tick)
    {
        if (!source.ReadComplete || source.DtdStatus != CheckStatus.Pass) yield break;
        var sequence = capture.Manifest.SequenceNumber;
        var sourceElements = Connected(source.Elements, source.LogicalPath, out var sourceRoot);
        if (sourceElements is null || sourceRoot is not { Name: "ectd:study", LocalName: "study", NamespaceUri: "http://www.ich.org/ectd" }) yield break;
        var indexPath = sequence + "/index.xml";
        ParsedBackbone? index = null;
        foreach (var document in xml.Backbones)
        {
            tick(); if (document.LogicalPath != indexPath) continue;
            if (index is not null) yield break;
            index = document;
        }
        if (index is null || index.Kind != BackboneKind.Ich || index.ProfileSnapshotId != profile || !index.ReadComplete ||
            index.DtdStatus != CheckStatus.Pass || index.DocumentTypeName != "ectd:ectd" ||
            !context.Assets.Assets.TryGetValue("ich-dtd", out var dtd) ||
            dtd.Sha256 != "c094aa2bded99564ade8ac78ae1540f95e518461b8eebe9a3063f67a165c2731") yield break;
        var pinned = false;
        foreach (var asset in index.ResolvedAssets) { tick(); pinned |= asset == "ich-dtd"; }
        if (!pinned) yield break;
        var captured = 0;
        foreach (var file in capture.Manifest.Files) { tick(); if (file.LogicalPath == indexPath) captured++; }
        if (captured != 1) yield break;
        foreach (var document in xml.StudyTaggingFiles.Documents) { tick(); if (document.LogicalPath == indexPath) yield break; }
        foreach (var document in xml.StudyTaggingFiles.RegionalMisclassificationCandidates) { tick(); if (document.LogicalPath == indexPath) yield break; }
        var indexElements = Connected(index.Elements, indexPath, out var indexRoot);
        if (indexElements is null || indexRoot is not { Name: "ectd:ectd", LocalName: "ectd", NamespaceUri: "http://www.ich.org/ectd" }) yield break;
        var leafPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var leaf in index.Leaves) { tick(); if (!leafPaths.Add(leaf.NodePath)) yield break; }
        foreach (var element in source.Elements)
        {
            tick(); if (!Plain(element, "doc-content") || !WithinStudyDocument(element) || Explicit(element, "href", "http://www.w3.org/1999/xlink") is not { } href) continue;
            PackageReference reference;
            try { reference = PackageLogicalPath.ResolveReference(source.LogicalPath, href); }
            catch (ArgumentException) { continue; }
            if (reference.ExternalUri is not null || reference.LogicalPath != indexPath || reference.Query is not null || string.IsNullOrEmpty(reference.Fragment) ||
                !index.IdIndex.TryGetValue(reference.Fragment, out var ids) || ids.Count != 1 || !ids[0].IsLeaf) continue;
            var id = ids[0];
            if (id.Id != reference.Fragment || id.Location.LogicalPath != indexPath || id.Location.NodePath != id.NodePath) continue;
            ParsedPackageLeaf? selected = null;
            foreach (var leaf in index.Leaves)
            {
                tick(); if (leaf.NodePath != id.NodePath) continue;
                selected = leaf;
            }
            if (selected is null || selected.Id != reference.Fragment || selected.Address is not { } address ||
                address.ApplicationId != capture.Manifest.ApplicationId || address.SequenceNumber != sequence ||
                address.BackboneRelativePath != "index.xml" || address.LeafId != selected.Id ||
                selected.Location.SequenceNumber != sequence || selected.Location.LogicalPath != indexPath ||
                selected.Location.NodePath != selected.NodePath || selected.Location.LeafId != selected.Id ||
                selected.Operation is not ("new" or "replace" or "append") || selected.Href is null ||
                !indexElements.TryGetValue(selected.NodePath, out var leafElement) || !Plain(leafElement, "leaf") ||
                leafElement.ParentPath != selected.ParentNodePath || Explicit(leafElement, "ID", "") != selected.Id ||
                Explicit(leafElement, "operation", "") != selected.Operation || Explicit(leafElement, "href", "http://www.w3c.org/1999/xlink") != selected.Href) continue;
            // Complete identities are checked before the first yield. Later
            // reference work must not discard an already published violation.
            yield return new(element, href, StfReferenceStatus.Resolved, address, selected);
        }

        Dictionary<string, ParsedXmlElement>? Connected(IReadOnlyList<ParsedXmlElement> elements, string path, out ParsedXmlElement? root)
        {
            root = null; var map = new Dictionary<string, ParsedXmlElement>(StringComparer.Ordinal);
            foreach (var element in elements)
            {
                tick();
                if (!map.TryAdd(element.NodePath, element) || element.Location.SequenceNumber != sequence ||
                    element.Location.LogicalPath != path || element.Location.NodePath != element.NodePath) return null;
                if (element.ParentPath is null) { if (root is not null) return null; root = element; }
            }
            if (root is null) return null;
            foreach (var element in elements)
            {
                tick();
                if (element.ParentPath is { } parent && (!map.TryGetValue(parent, out var owner) || !Contains(owner.Children, element.NodePath))) return null;
                var members = new HashSet<string>(StringComparer.Ordinal);
                foreach (var child in element.Children)
                { tick(); if (!members.Add(child) || !map.TryGetValue(child, out var member) || member.ParentPath != element.NodePath) return null; }
            }
            var visited = new HashSet<string>(StringComparer.Ordinal); var pending = new Stack<(string Path, int Depth)>(); pending.Push((root.NodePath, 0));
            while (pending.TryPop(out var item))
            {
                tick(); if (item.Depth > capture.Limits.MaxXmlDepth || !visited.Add(item.Path)) return null;
                foreach (var child in map[item.Path].Children) { tick(); pending.Push((child, item.Depth + 1)); }
            }
            return visited.Count == map.Count ? map : null;
        }

        bool WithinStudyDocument(ParsedXmlElement element)
        {
            var depth = 0;
            while (element.ParentPath is { } path)
            {
                tick(); if (++depth > capture.Limits.MaxXmlDepth) return false;
                var parent = sourceElements[path];
                if (Plain(parent, "content-block")) { element = parent; continue; }
                return Plain(parent, "study-document") && parent.ParentPath == sourceRoot.NodePath;
            }
            return false;
        }
        bool Contains(IEnumerable<string> values, string expected) { foreach (var value in values) { tick(); if (value == expected) return true; } return false; }
        string? Explicit(ParsedXmlElement element, string name, string ns)
        {
            ParsedXmlAttributeValue? selected = null;
            foreach (var attribute in element.Attributes.Values)
            {
                tick(); if (attribute.LocalName != name || attribute.NamespaceUri != ns) continue;
                if (selected is not null) return null;
                selected = attribute;
            }
            return selected is { IsDefault: false, ExplicitValue: not null } && selected.ExplicitValue == selected.Value ? selected.Value : null;
        }
    }
    private static bool Plain(ParsedXmlElement element, string name) => element.Name == name && element.LocalName == name && element.NamespaceUri.Length == 0;
}
