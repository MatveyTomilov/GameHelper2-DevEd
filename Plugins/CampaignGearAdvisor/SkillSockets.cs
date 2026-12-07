using GameHelper.Plugin;
using GameOffsets.Objects.Components;
using GameOffsets.Objects.States.InGameState;

namespace CampaignGearAdvisor;

internal static class SkillSockets
{
    internal static (int Level, bool Totem) Selected(InventoryArrayStruct[] table, Catalog catalog, string selected)
    {
        if (selected.Length == 0) return default;
        var rows = table.Where(r => r.InventoryId == 47).ToArray();
        if (rows.Length != 1 || !DevEdReader.TryReadSlots(rows[0].InventoryPtr0, out var header, out var slots) ||
            header.TotalBoxes.X != 15 || header.TotalBoxes.Y != 1) return default;
        var matches = new List<(int Level, bool Totem)>();
        foreach (var slot in slots) Visit(slot.Item, false, 0);
        return matches.Distinct().Count() == 1 ? matches[0] : default;

        void Visit(nint ptr, bool totem, int depth)
        {
            if (depth > 1 || !PluginUiElementReflection.TryValidateItemAddress(ptr, out var path, out _) ||
                !catalog.Gems.TryGetValue(path, out var effect)) return;
            bool matched = effect == selected || effect == selected + "Player";
            bool meta = path.EndsWith("/SkillGemSpellTotem", StringComparison.Ordinal);
            if (!matched && !meta) return;
            var item = DevEdReader.OpenItem(ptr);
            if (item.Path != path) return;
            foreach (var (name, component) in DevEdReader.Components(item))
            {
                if (!DevEdReader.TryRead<ComponentHeader>(component, out var owner) || owner.EntityPtr != ptr) continue;
                if (name == "SkillGem" && matched && DevEdReader.TryRead<int>(component + 0x24, out var level) && level is >= 1 and <= 40)
                    matches.Add((level, totem));
                if (name != "Sockets" || !meta) continue;
                for (int i = 0; i < 6; i++)
                    if (DevEdReader.TryRead<nint>(component + 0x30 + i * 8, out var child) && child != 0) Visit(child, true, depth + 1);
            }
        }
    }
}
