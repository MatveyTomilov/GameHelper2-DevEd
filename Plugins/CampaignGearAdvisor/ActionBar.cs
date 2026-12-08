using System.Runtime.CompilerServices;
using GameOffsets.Natives;

namespace CampaignGearAdvisor;

internal static class ActionBar
{
    // Keyboard/mouse HUD. Children 0, 1, 2 are the three slots in the top row.
    private const int SkillDetailsOffset = 0x2d8;

    internal static string ThirdSkill(nint ui, Catalog catalog)
    {
        var row = DevEdReader.At(ui, 97, 9, 11);
        var slots = DevEdReader.Children(row);
        if (slots.Length < 3 || !DevEdReader.TryNode(slots[0], out var first) ||
            !DevEdReader.TryNode(slots[1], out var middle) || !DevEdReader.TryNode(slots[2], out var third) ||
            first.Vtable != third.Vtable || middle.Vtable != third.Vtable || third.ParentPtr != row ||
            !DevEdReader.Visible(slots[2]) || !DevEdReader.TryRead<nint>(slots[2] + SkillDetailsOffset, out var details) || details == 0)
            return "";

        // The granted effect identifies the actual skill even when skills share an action type.
        var level = TableRow(details + 0x58, "Data/Balance/GrantedEffectsPerLevel.dat");
        var effect = level == 0 ? 0 : TableRow(level, "Data/Balance/GrantedEffects.dat");
        if (effect == 0 || !DevEdReader.TryRead<nint>(effect, out var id) || id == 0) return "";
        string key = ReadString(id);
        return catalog.Skills.ContainsKey(key) ? key : "";
    }

    private static nint TableRow(nint key, string expectedTable)
    {
        if (!DevEdReader.TryRead<nint>(key + IntPtr.Size, out var file) || file == 0 ||
            !DevEdReader.TryRead<StdWString>(file + 8, out var name) || name.Length != expectedTable.Length ||
            name.Capacity < name.Length || name.Buffer == 0 ||
            !string.Equals(ReadString(name.Buffer), expectedTable, StringComparison.OrdinalIgnoreCase)) return 0;
        return DevEdReader.TryRead<nint>(key, out var row) ? row : 0;
    }

    [InlineArray(128)]
    private struct Utf16Buffer { private char first; }

    private static string ReadString(nint address)
    {
        if (!DevEdReader.TryRead<Utf16Buffer>(address, out var buffer)) return "";
        ReadOnlySpan<char> chars = buffer;
        int end = chars.IndexOf('\0');
        return end > 0 ? new string(chars[..end]) : "";
    }

    internal static string Select(string manual, string thirdSlot, string[] known) =>
        manual.Length == 0 ? thirdSlot : known.Contains(manual, StringComparer.Ordinal) ? manual : "";
}
