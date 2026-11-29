namespace GameHelper.Plugin;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using GameHelper.RemoteObjects.States.InGameStateObjects;
using GameOffsets.Natives;
using GameOffsets.Objects.States.InGameState;
using GameOffsets.Objects.UiElement;

internal static class StashInventoryReader
{
    internal const int TabDescriptorsOffset = 0x340;
    internal const int TabDescriptorSize = 0x90;
    private const int TextOffset = 0x360;
    internal const int ItemOffset = 0x4e0;

    internal sealed record Tab(int Index, string Name, uint Color, IntPtr View);

    internal static IntPtr StashController(IntPtr panel) => At(panel, 2, 0, 0, 0, 1);
    internal static IntPtr StashList(IntPtr panel) => At(StashController(panel), 4, 2);
    internal static IntPtr StashViews(IntPtr panel) => At(StashController(panel), 1);

    internal static IntPtr Panel()
    {
        var panel = Core.States.InGameStateObject.GameUi.LeftPanel.Address;
        string title = Text(At(panel, 1));
        return Visible(panel) && (title.Equals("Stash", StringComparison.OrdinalIgnoreCase) ||
            title.Equals("Тайник", StringComparison.OrdinalIgnoreCase)) ? panel : IntPtr.Zero;
    }

    internal static Tab[]? ReadTabs(IntPtr panel)
    {
        if (panel == IntPtr.Zero) return null;
        var controller = StashController(panel);
        var rows = Children(StashList(panel));
        var views = Children(StashViews(panel));
        var reader = Core.Process.Handle;
        if (rows.Length == 0 || rows.Length != views.Length ||
            !reader.TryReadMemory<StdVector>(controller + TabDescriptorsOffset, out var vector) ||
            vector.Last.ToInt64() - vector.First.ToInt64() != (long)rows.Length * TabDescriptorSize ||
            vector.End.ToInt64() < vector.Last.ToInt64()) return null;
        var descriptors = reader.ReadStdVector<StashTabDescriptor>(vector);
        if (descriptors.Length != rows.Length) return null;
        var tabs = new List<Tab>();
        for (int index = 0; index < descriptors.Length; index++)
        {
            var entry = descriptors[index];
            string name = reader.ReadStdWString(entry.Name);
            if (entry.View != views[index] || name != Text(At(rows[index], 0, 1)) || !TryNode(rows[index], out var row))
                return null;
            if (!UiElementBaseFuncs.IsVisibleChecker(row.Flags) || name.Length == 0 ||
                name.EndsWith("(Unavailable)", StringComparison.OrdinalIgnoreCase)) continue;
            tabs.Add(new(index + 1, name, entry.Color, entry.View));
        }
        return tabs.ToArray();
    }

    internal static bool ReadGrid(IntPtr grid, IReadOnlyList<InventoryArrayStruct> table,
        out IntPtr inventory, out InventoryItemStruct[] slots)
    {
        inventory = IntPtr.Zero;
        slots = [];
        if (!Core.Process.Handle.TryReadMemory<StashGridInventory>(grid, out var link) || link.Inventory == IntPtr.Zero ||
            link.Owner != link.Inventory - 0x10 ||
            table.Count(row => row.InventoryId >= 128 && row.InventoryPtr0 == link.Inventory && row.InventoryPtr1 == link.Owner) != 1 ||
            !Inventory.TryReadSlots(link.Inventory, out var header, out slots) || header.ServerRequestCounter <= 0 ||
            header.TotalBoxes.X is not (12 or 24) || header.TotalBoxes.Y != header.TotalBoxes.X)
            return false;
        inventory = link.Inventory;
        return true;
    }

    internal static bool IsNormalGrid(IntPtr grid) => TryNode(grid, out var node) &&
        (node.Flags & 0x00f00000) == 0x00400000 && node.UnscaledSize.X > 600 && node.UnscaledSize.X == node.UnscaledSize.Y;

    internal static bool TryNode(IntPtr address, out UiElementBaseOffset node)
    {
        node = default;
        return address != IntPtr.Zero && Core.Process.Handle.TryReadMemory(address, out node) && node.Self == address;
    }

    internal static IntPtr[] Children(IntPtr address)
    {
        if (!TryNode(address, out var node)) return [];
        var vector = node.ChildrensPtr;
        long bytes = vector.Last.ToInt64() - vector.First.ToInt64();
        if (bytes <= 0 || bytes % IntPtr.Size != 0 || bytes / IntPtr.Size > 4096 || vector.End.ToInt64() < vector.Last.ToInt64())
            return [];
        var children = Core.Process.Handle.ReadStdVector<IntPtr>(vector);
        return children.Length == bytes / IntPtr.Size ? children : [];
    }

    internal static IntPtr At(IntPtr address, params int[] indices)
    {
        foreach (int index in indices)
        {
            var children = Children(address);
            if ((uint)index >= (uint)children.Length) return IntPtr.Zero;
            address = children[index];
        }
        return address;
    }

    internal static bool Visible(IntPtr address)
    {
        for (int i = 0; i < 40; i++)
        {
            if (!TryNode(address, out var node) || !UiElementBaseFuncs.IsVisibleChecker(node.Flags)) return false;
            if (node.ParentPtr == IntPtr.Zero) return true;
            address = node.ParentPtr;
        }
        return false;
    }

    internal static string Text(IntPtr address)
    {
        if (address == IntPtr.Zero || !Core.Process.Handle.TryReadMemory<StdWString>(address + TextOffset, out var text) ||
            text.Length is <= 0 or > 512 || text.Capacity < text.Length || text.Capacity > 65536) return string.Empty;
        string result = Core.Process.Handle.ReadStdWString(text);
        return result.Contains('\0') ? string.Empty : result.Trim();
    }

    internal static Dictionary<IntPtr, IntPtr>? VisibleItemElements(IntPtr view, out int tiles)
    {
        tiles = 0;
        var reader = Core.Process.Handle;
        var items = new Dictionary<IntPtr, IntPtr>();
        var queue = new Queue<(IntPtr Address, int Depth)>();
        var seen = new HashSet<IntPtr>();
        queue.Enqueue((view, 0));
        while (queue.TryDequeue(out var entry))
        {
            if (!seen.Add(entry.Address) || !TryNode(entry.Address, out var node) || !UiElementBaseFuncs.IsVisibleChecker(node.Flags)) continue;
            if (seen.Count > 8500) return null;
            if (entry.Depth < 12)
                foreach (var child in Children(entry.Address))
                    if (child != IntPtr.Zero) queue.Enqueue((child, entry.Depth + 1));
            if (node.UnscaledSize.X is < 15 or > 460 || node.UnscaledSize.Y is < 15 or > 460) continue;
            bool isTile = (node.Flags & 0x00f00000) == 0x00400000;
            if (isTile) tiles++;
            if (!reader.TryReadMemory<IntPtr>(entry.Address + ItemOffset, out var item) || item == IntPtr.Zero ||
                items.ContainsKey(item) || !PluginUiElementReflection.TryValidateItemAddress(item, out _, out _)) continue;
            items.Add(item, entry.Address);
            if (!isTile) tiles++;
        }
        return items;
    }

    [StructLayout(LayoutKind.Explicit, Size = TabDescriptorSize)]
    internal struct StashTabDescriptor
    {
        [FieldOffset(0x00)] internal StdWString Name;
        [FieldOffset(0x20)] internal uint Color;
        [FieldOffset(0x80)] internal IntPtr View;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct StashGridInventory
    {
        [FieldOffset(0x6f8)] internal IntPtr Inventory;
        [FieldOffset(0x700)] internal IntPtr Owner;
    }
}
