using System.Numerics;
using GameHelper;
using GameHelper.Plugin;
using GameHelper.RemoteEnums;
using GameOffsets.Objects.States.InGameState;
using GameOffsets.Objects.UiElement;
using static GameHelper.Plugin.StashInventoryReader;

namespace HighlightedItems;

internal readonly record struct SlotPoint(nint Element, Vector2 Fraction)
{
    internal bool TryGetCenter(out Vector2 center)
    {
        bool ok = PluginUiElementReflection.TryGetAbsoluteRect(Element, out var pos, out var size);
        center = pos + Fraction * size;
        return ok;
    }
}

internal readonly record struct SlotLayout(nint Panel, nint Tab, nint BagGrid)
{
    internal bool Ready => Tab != 0 && BagGrid != 0;

    internal static SlotLayout Read()
    {
        if (Core.States.GameCurrentState != GameStateTypes.InGameState || Core.GHSettings.EnableControllerMode) return default;
        var ui = Core.States.InGameStateObject.GameUi;
        var panel = ui.LeftPanel.IsVisible ? StashInventoryReader.Panel() : 0;
        var bag = ui.RightPanel.IsVisible ? At(ui.RightPanel.Address, 5, 36) : 0;
        var tabs = panel == 0 ? [] : Children(StashViews(panel)).Where(Visible).Take(2).ToArray();
        return new(panel, tabs is [var tab] ? tab : 0, Visible(bag) ? bag : 0);
    }

    internal List<SlotPoint> Points(bool stash, IReadOnlySet<int> protectedCells)
    {
        if (!Ready) return [];
        if (!stash) return GridPoints(BagGrid, 12, 5, BackpackExclusions(protectedCells));
        var grid = At(Tab, 0, 0);
        if (IsNormalGrid(grid))
        {
            // Only the dimensions distinguish a regular tab from a quad tab.
            if (!Core.Process.Handle.TryReadMemory<StashGridInventory>(grid, out var link) || link.Inventory == 0 ||
                link.Owner != link.Inventory - 0x10 ||
                !Core.Process.Handle.TryReadMemory<InventoryStruct>(link.Inventory, out var header) ||
                header.TotalBoxes.X is not (12 or 24) || header.TotalBoxes.Y != header.TotalBoxes.X) return [];
            return GridPoints(grid, header.TotalBoxes.X, header.TotalBoxes.Y, null);
        }
        return SpecialSlots();
    }

    internal static List<SlotPoint> GridPoints(nint grid, int width, int height, IReadOnlySet<int>? skip)
    {
        var points = new List<SlotPoint>(width * height);
        for (int x = 0; x < width; x++)
            for (int y = 0; y < height; y++)
                if (skip?.Contains(y * width + x) != true)
                    points.Add(new(grid, new((x + .5f) / width, (y + .5f) / height)));
        return points;
    }

    private IReadOnlySet<int> BackpackExclusions(IReadOnlySet<int> protectedCells)
    {
        var skip = new HashSet<int>(protectedCells);
        if (skip.Count == 0 || !PluginUiElementReflection.TryGetAbsoluteRect(BagGrid, out var pos, out var size)) return skip;
        // A multi-cell tile can be clicked through any of its cells. Protect its whole rectangle.
        var cell = size / new Vector2(12, 5);
        foreach (var child in Children(BagGrid))
        {
            if (!TryNode(child, out var node) || !IsSlotControl(node) ||
                !PluginUiElementReflection.TryGetAbsoluteRect(child, out var start, out var extent)) continue;
            var a = (start - pos) / cell;
            var b = (start + extent - pos) / cell;
            int x0 = Math.Clamp((int)MathF.Round(a.X), 0, 12), x1 = Math.Clamp((int)MathF.Round(b.X), 0, 12);
            int y0 = Math.Clamp((int)MathF.Round(a.Y), 0, 5), y1 = Math.Clamp((int)MathF.Round(b.Y), 0, 5);
            if (!protectedCells.Any(i => i % 12 >= x0 && i % 12 < x1 && i / 12 >= y0 && i / 12 < y1)) continue;
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++) skip.Add(y * 12 + x);
        }
        return skip;
    }

    private static bool IsSlotControl(UiElementBaseOffset node) =>
        (node.Flags & 0x00ff0000) == 0x00440000 && UiElementBaseFuncs.IsVisibleChecker(node.Flags);

    private List<SlotPoint> SpecialSlots()
    {
        if (!PluginUiElementReflection.TryGetAbsoluteRect(Tab, out var pos, out var size)) return [];
        var targets = new List<(Vector2 Center, SlotPoint Point)>();
        var centers = new HashSet<(int X, int Y)>();
        var queue = new Queue<nint>();
        var seen = new HashSet<nint>();
        queue.Enqueue(Tab);
        while (queue.TryDequeue(out var address))
        {
            if (!seen.Add(address) || !TryNode(address, out var node) || !UiElementBaseFuncs.IsVisibleChecker(node.Flags)) continue;
            if (seen.Count > 8500) return [];
            // Specialized tabs contain individual slot widgets and decorative children.
            // Keep the outer slot once, even when it is empty.
            if (IsSlotControl(node) && node.UnscaledSize.X is >= 30 and <= 240 && node.UnscaledSize.Y is >= 30 and <= 320)
            {
                var target = new SlotPoint(address, new(.5f, .5f));
                if (target.TryGetCenter(out var c) && Contains(pos, size, c) &&
                    centers.Add(((int)MathF.Round(c.X), (int)MathF.Round(c.Y)))) targets.Add((c, target));
                continue;
            }
            foreach (var child in Children(address)) queue.Enqueue(child);
        }
        return targets.OrderBy(t => MathF.Round(t.Center.X)).ThenBy(t => t.Center.Y).Select(t => t.Point).ToList();
    }

    internal static bool Contains(Vector2 pos, Vector2 size, Vector2 point) =>
        point.X >= pos.X && point.Y >= pos.Y && point.X < pos.X + size.X && point.Y < pos.Y + size.Y;
}
