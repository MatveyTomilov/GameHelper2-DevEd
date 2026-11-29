using GameHelper.Plugin;

namespace AutoBuild;

internal static class CharacterAttributes
{
    internal static CharacterStats Read(int level, params IntPtr[] panels)
    {
        foreach (var panel in panels)
        {
            if (!StashInventoryReader.Visible(panel)) continue;
            var title = StashInventoryReader.Text(StashInventoryReader.At(panel, 1));
            if (title is not ("Character" or "Character Sheet")) continue;
            var rows = new List<string[]>();
            var pending = new Queue<(IntPtr Address, int Depth)>();
            var seen = new HashSet<IntPtr>();
            pending.Enqueue((panel, 0));
            while (pending.TryDequeue(out var entry) && seen.Count < 256)
            {
                if (!seen.Add(entry.Address) || !StashInventoryReader.Visible(entry.Address)) continue;
                var children = StashInventoryReader.Children(entry.Address);
                var ownText = StashInventoryReader.Text(entry.Address);
                var row = children.Select(StashInventoryReader.Text).Prepend(ownText).Where(text => text.Length > 0).ToArray();
                if (row.Length != 0) rows.Add(row);
                if (entry.Depth < 7)
                    foreach (var child in children) pending.Enqueue((child, entry.Depth + 1));
            }
            var result = CharacterStats.FromAttributeRows(level, rows);
            if (result.Strength.HasValue) return result;
        }
        return new(level);
    }

}
