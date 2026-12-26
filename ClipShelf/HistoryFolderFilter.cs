using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ClipShelf;

/// <summary>
/// Classification and multi-select filtering for watched folders ("按文件夹分类"):
/// resolves each history item to its most-specific watched folder (or clipboard-only),
/// generates concise unambiguous labels when multiple folders share a leaf name,
/// and composes cleanly with type &amp; keyword filters.
/// </summary>
internal static class HistoryFolderFilter
{
    /// <summary>Special key matching records that do not belong to any configured watched folder.</summary>
    internal const string ClipboardOnly = "::clipboard";

    internal sealed record FolderOption(string Key, string Label, string FullPath, bool IncludeSubfolders);

    /// <summary>Builds deduplicated folder options with concise, unambiguous display labels.</summary>
    internal static IReadOnlyList<FolderOption> BuildOptions(IReadOnlyList<WatchedFolder> folders)
    {
        var unique = new List<(string Key, WatchedFolder Rule)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < folders.Count; i++)
        {
            if (WatchedFolder.NormalizePath(folders[i].Path) is not { } normalized) continue;
            if (!seen.Add(normalized)) continue;
            unique.Add((normalized, folders[i]));
        }
        if (unique.Count == 0) return Array.Empty<FolderOption>();

        bool HasName(int i) => !string.IsNullOrWhiteSpace(unique[i].Rule.Name);
        var leafNames = new string[unique.Count];
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < unique.Count; i++)
        {
            string leaf = LeafName(unique[i].Key);
            leafNames[i] = leaf;
            if (HasName(i)) continue;
            counts[leaf] = counts.TryGetValue(leaf, out int c) ? c + 1 : 1;
        }

        // Disambiguate colliding leaf names (e.g. "Screenshots" on E:\Pictures vs CrossDevice\Phone A (1)\storage\Pictures).
        var labels = new string[unique.Count];
        var usedLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < unique.Count; i++)
        {
            string leaf = leafNames[i];
            if (!HasName(i) && counts[leaf] == 1)
            {
                labels[i] = leaf;
                usedLabels.Add(leaf);
            }
        }

        var groups = Enumerable.Range(0, unique.Count)
            .Where(i => !HasName(i) && counts[leafNames[i]] > 1)
            .GroupBy(i => leafNames[i], StringComparer.OrdinalIgnoreCase);

        foreach (var group in groups)
        {
            var indices = group.ToArray();
            var segmentsByIndex = indices.ToDictionary(idx => idx, idx => AncestorSegments(unique[idx].Key));
            var qualifiers = new Dictionary<int, string>();
            foreach (int idx in indices)
            {
                if (TryExtractCrossDeviceName(unique[idx].Key) is { } deviceName)
                {
                    qualifiers[idx] = deviceName;
                    continue;
                }
                var mySegments = segmentsByIndex[idx];
                string? chosen = null;
                foreach (string seg in mySegments)
                {
                    if (string.Equals(seg, "storage", StringComparison.OrdinalIgnoreCase)) continue;
                    bool sharedByAll = indices.All(other => segmentsByIndex[other].Any(s => string.Equals(s, seg, StringComparison.OrdinalIgnoreCase)));
                    if (!sharedByAll) { chosen = seg; break; }
                }
                qualifiers[idx] = chosen ?? mySegments.FirstOrDefault() ?? unique[idx].Key;
            }

            var qualifierCounts = qualifiers.Values
                .GroupBy(q => q, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

            foreach (int idx in indices)
            {
                string q = qualifiers[idx];
                if (qualifierCounts.TryGetValue(q, out int qc) && qc > 1)
                {
                    var segs = segmentsByIndex[idx];
                    string? root = segs.LastOrDefault();
                    if (!string.IsNullOrEmpty(root) && !string.Equals(root, q, StringComparison.OrdinalIgnoreCase))
                        q = root + "/" + q;
                }
                string candidate = $"{leafNames[idx]} ({q})";
                int suffix = 2;
                while (!usedLabels.Add(candidate))
                    candidate = $"{leafNames[idx]} ({q} #{suffix++})";
                labels[idx] = candidate;
            }
        }

        for (int i = 0; i < unique.Count; i++)
        {
            if (!HasName(i)) continue;
            string name = unique[i].Rule.Name!.Trim(), candidate = name;
            for (int suffix = 2; !usedLabels.Add(candidate); suffix++) candidate = $"{name} #{suffix}";
            labels[i] = candidate;
        }

        var result = new FolderOption[unique.Count];
        for (int i = 0; i < unique.Count; i++)
            result[i] = new FolderOption(unique[i].Key, labels[i], unique[i].Key, unique[i].Rule.IncludeSubfolders);
        return result;
    }

    /// <summary>Keeps only valid keys (ClipboardOnly or current watched folders), deduplicated; empty list means All.</summary>
    internal static List<string> NormalizeSelection(IEnumerable<string>? requested, IReadOnlyList<FolderOption> options)
    {
        var result = new List<string>();
        if (requested is null) return result;
        var validFolders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < options.Count; i++) validFolders[options[i].Key] = options[i].Key;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in requested)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string trimmed = raw.Trim();
            string? canonical = null;
            if (string.Equals(trimmed, ClipboardOnly, StringComparison.OrdinalIgnoreCase))
                canonical = ClipboardOnly;
            else if (WatchedFolder.NormalizePath(trimmed) is { } normalized && validFolders.TryGetValue(normalized, out var key))
                canonical = key;
            if (canonical is null || !seen.Add(canonical)) continue;
            result.Add(canonical);
        }
        return result;
    }

    /// <summary>Normalizes persisted folder keys without pruning against current folders (used during settings load/save).</summary>
    internal static List<string> SanitizePersistedSelection(IEnumerable<string>? requested)
    {
        var result = new List<string>();
        if (requested is null) return result;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in requested)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string trimmed = raw.Trim();
            string? canonical = string.Equals(trimmed, ClipboardOnly, StringComparison.OrdinalIgnoreCase)
                ? ClipboardOnly
                : WatchedFolder.NormalizePath(trimmed);
            if (canonical is null || !seen.Add(canonical)) continue;
            result.Add(canonical);
        }
        return result;
    }

    /// <summary>Returns the most-specific watched folder owning <paramref name="item"/>, or null for ordinary clipboard records.</summary>
    internal static FolderOption? ResolveOwner(ClipItem item, IReadOnlyList<FolderOption> options)
    {
        if (options.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(item.SourcePath))
            return ResolveOwnerForPath(item.SourcePath, options);
        if (item.Kind == ClipKind.File && item.FilePaths.Count > 0)
            return ResolveOwnerForPath(item.FilePaths[0], options);
        return null;
    }

    internal static FolderOption? ResolveOwnerForPath(string? path, IReadOnlyList<FolderOption> options)
    {
        if (options.Count == 0 || WatchedFolder.NormalizePath(path) is not { } normalized) return null;
        string? parent = WatchedFolder.NormalizePath(Path.GetDirectoryName(normalized));
        FolderOption? best = null;
        for (int i = 0; i < options.Count; i++)
        {
            var candidate = options[i];
            if (!IsStrictlyUnderRoot(normalized, candidate.Key)) continue;
            if (!candidate.IncludeSubfolders && !string.Equals(parent, candidate.Key, StringComparison.OrdinalIgnoreCase)) continue;
            if (best is null || candidate.Key.Length > best.Key.Length) best = candidate;
        }
        return best;
    }

    internal static bool Matches(ClipItem item, IReadOnlyList<string> selectedKeys, IReadOnlyList<FolderOption> options)
    {
        if (selectedKeys.Count == 0) return true;
        if (!string.IsNullOrWhiteSpace(item.SourcePath))
        {
            var owner = ResolveOwnerForPath(item.SourcePath, options);
            return MatchesKey(owner?.Key ?? ClipboardOnly, selectedKeys);
        }
        if (item.Kind == ClipKind.File && item.FilePaths.Count > 0)
        {
            bool anyInWatched = false;
            for (int i = 0; i < item.FilePaths.Count; i++)
            {
                var owner = ResolveOwnerForPath(item.FilePaths[i], options);
                if (owner is null) continue;
                anyInWatched = true;
                if (MatchesKey(owner.Key, selectedKeys)) return true;
            }
            return !anyInWatched && MatchesKey(ClipboardOnly, selectedKeys);
        }
        return MatchesKey(ClipboardOnly, selectedKeys);
    }

    /// <summary>Updates runtime <see cref="ClipItem.SourceFolderLabel"/> on every record without touching disk.</summary>
    internal static void ApplySourceFolderLabels(IReadOnlyList<ClipItem> items, IReadOnlyList<FolderOption> options)
    {
        for (int i = 0; i < items.Count; i++)
            items[i].SourceFolderLabel = ResolveOwner(items[i], options)?.Label;
    }

    /// <summary>Concise button text for the compact dropdown capsule.</summary>
    internal static string SummaryLabel(IReadOnlyList<string> selectedKeys, IReadOnlyList<FolderOption> options)
    {
        if (selectedKeys.Count == 0) return "全部来源";
        if (selectedKeys.Count > 1) return $"已选 {selectedKeys.Count} 项";
        string only = selectedKeys[0];
        if (string.Equals(only, ClipboardOnly, StringComparison.OrdinalIgnoreCase)) return "仅剪贴板";
        for (int i = 0; i < options.Count; i++)
            if (string.Equals(options[i].Key, only, StringComparison.OrdinalIgnoreCase)) return options[i].Label;
        return LeafName(only);
    }

    private static bool MatchesKey(string key, IReadOnlyList<string> selectedKeys)
    {
        for (int i = 0; i < selectedKeys.Count; i++)
            if (string.Equals(selectedKeys[i], key, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool IsStrictlyUnderRoot(string normalizedPath, string root) =>
        normalizedPath.Length > root.Length
        && normalizedPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)
        && (normalizedPath[root.Length] == Path.DirectorySeparatorChar || normalizedPath[root.Length] == Path.AltDirectorySeparatorChar);

    private static string LeafName(string normalizedPath)
    {
        string trimmed = Path.TrimEndingDirectorySeparator(normalizedPath);
        string name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? trimmed : name;
    }

    /// <summary>Parent segments from nearest parent outward to drive root (e.g. ["Pictures", "Administrator", "E:"]).</summary>
    private static List<string> AncestorSegments(string normalizedPath)
    {
        var segments = new List<string>();
        string? cur = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(normalizedPath));
        while (!string.IsNullOrEmpty(cur))
        {
            string trimmed = Path.TrimEndingDirectorySeparator(cur);
            string name = Path.GetFileName(trimmed);
            if (!string.IsNullOrEmpty(name)) segments.Add(name);
            else
            {
                string root = trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!string.IsNullOrEmpty(root)) segments.Add(root);
                break;
            }
            string? next = Path.GetDirectoryName(trimmed);
            if (string.Equals(next, cur, StringComparison.OrdinalIgnoreCase)) break;
            cur = next;
        }
        return segments;
    }

    private static string? TryExtractCrossDeviceName(string normalizedPath)
    {
        var parts = normalizedPath.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length - 2; i++)
            if (string.Equals(parts[i], "CrossDevice", StringComparison.OrdinalIgnoreCase))
                return parts[i + 1];
        return null;
    }
}
