using System;
using System.Collections.Generic;
using System.Linq;

namespace ClipShelf;

public static class MultiSelectOrder
{
    public const string Selection = "Selection";
    public const string NewestFirst = "NewestFirst";
    public const string OldestFirst = "OldestFirst";

    public static string Normalize(string? value)
    {
        if (string.Equals(value, NewestFirst, StringComparison.OrdinalIgnoreCase)) return NewestFirst;
        if (string.Equals(value, OldestFirst, StringComparison.OrdinalIgnoreCase)) return OldestFirst;
        return Selection;
    }

    public static List<ClipItem> OrderSelected(
        IReadOnlyList<ClipItem> visible,
        IReadOnlyCollection<Guid> selectedIds,
        IReadOnlyList<Guid> selectionOrder,
        string? mode)
    {
        if (visible.Count == 0 || selectedIds.Count == 0) return new List<ClipItem>();
        var selectedSet = selectedIds as ISet<Guid> ?? selectedIds.ToHashSet();
        string normalized = Normalize(mode);

        if (normalized == NewestFirst)
            return visible.Where(item => selectedSet.Contains(item.Id)).OrderByDescending(item => item.CreatedAt).ToList(); // By time, not by place: a pinned record stands at the top but is not the newest.

        if (normalized == OldestFirst)
        {
            var indexed = new List<(ClipItem Item, int Index)>(Math.Min(visible.Count, selectedSet.Count));
            for (int i = 0; i < visible.Count; i++)
                if (selectedSet.Contains(visible[i].Id)) indexed.Add((visible[i], i));
            indexed.Sort((left, right) =>
            {
                int time = left.Item.CreatedAt.CompareTo(right.Item.CreatedAt);
                return time != 0 ? time : right.Index.CompareTo(left.Index);
            });
            var ordered = new List<ClipItem>(indexed.Count);
            for (int i = 0; i < indexed.Count; i++) ordered.Add(indexed[i].Item);
            return ordered;
        }

        var byId = new Dictionary<Guid, ClipItem>(Math.Min(visible.Count, selectedSet.Count));
        for (int i = 0; i < visible.Count; i++)
            if (selectedSet.Contains(visible[i].Id)) byId[visible[i].Id] = visible[i];

        var result = new List<ClipItem>(byId.Count);
        var emitted = new HashSet<Guid>(byId.Count);
        for (int i = 0; i < selectionOrder.Count; i++)
        {
            Guid id = selectionOrder[i];
            if (byId.TryGetValue(id, out var item) && emitted.Add(id))
                result.Add(item);
        }
        if (result.Count < byId.Count)
        {
            for (int i = 0; i < visible.Count; i++)
            {
                var item = visible[i];
                if (byId.ContainsKey(item.Id) && emitted.Add(item.Id))
                    result.Add(item);
            }
        }
        return result;
    }

    public static List<Guid> BuildRangeOrder(
        IReadOnlyList<ClipItem> visible,
        int start,
        int end,
        IReadOnlyList<Guid>? baseOrder)
    {
        var result = new List<Guid>();
        var seen = new HashSet<Guid>();
        if (baseOrder is not null)
        {
            for (int i = 0; i < baseOrder.Count; i++)
                if (seen.Add(baseOrder[i])) result.Add(baseOrder[i]);
        }
        if (visible.Count == 0) return result;
        start = Math.Clamp(start, 0, visible.Count - 1);
        end = Math.Clamp(end, 0, visible.Count - 1);
        int step = start <= end ? 1 : -1;
        for (int i = start; ; i += step)
        {
            Guid id = visible[i].Id;
            if (seen.Add(id)) result.Add(id);
            if (i == end) break;
        }
        return result;
    }
}
