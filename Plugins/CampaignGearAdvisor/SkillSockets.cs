using GameHelper.Plugin;
using GameOffsets.Objects.Components;
using GameOffsets.Objects.States.InGameState;

namespace CampaignGearAdvisor;

internal static class SkillSockets
{
    internal readonly record struct Entry(string Effect, int Level, bool Totem);

    internal static string Canonical(string id, IReadOnlyList<Entry> sockets)
    {
        if (id == "BoneCone" && sockets.Any(s => s.Effect == "UnearthPlayer")) return "UnearthPlayer";
        return id;
    }

    internal static Entry[] Read(InventoryArrayStruct row, Catalog catalog)
    {
        if (!DevEdReader.TryReadSlots(row.InventoryPtr0, out var header, out var slots) ||
            header.TotalBoxes.X != 15 || header.TotalBoxes.Y != 1) return [];
        var entries = new List<Entry>();
        foreach (var slot in slots) Visit(slot.Item, false, 0);
        return entries.Distinct().ToArray();

        void Visit(nint ptr, bool totem, int depth)
        {
            if (depth > 1 || !PluginUiElementReflection.TryValidateItemAddress(ptr, out var path, out _) ||
                !catalog.Gems.TryGetValue(path, out var effect)) return;
            bool meta = path.EndsWith("/SkillGemSpellTotem", StringComparison.Ordinal);
            var item = DevEdReader.OpenItem(ptr);
            if (item.Path != path) return;
            foreach (var (name, component) in DevEdReader.Components(item))
            {
                if (!DevEdReader.TryRead<ComponentHeader>(component, out var owner) || owner.EntityPtr != ptr) continue;
                if (name == "SkillGem" && DevEdReader.TryRead<int>(component + 0x24, out var level) && level is >= 1 and <= 40)
                    entries.Add(new(effect, level, totem));
                if (name != "Sockets" || !meta) continue;
                for (int i = 0; i < 6; i++)
                    if (DevEdReader.TryRead<nint>(component + 0x30 + i * 8, out var child) && child != 0) Visit(child, true, depth + 1);
            }
        }
    }
}
