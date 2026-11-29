using System.Numerics;
using GameHelper;
using GameHelper.Plugin;
using GameHelper.RemoteEnums;
using GameHelper.Utils;
using ImGuiNET;

namespace AutoBuild;

internal sealed class SocketedGemMarkers
{
    private static readonly uint Red = ImGuiHelper.Color(255, 70, 75, 255);
    private static readonly uint Shadow = ImGuiHelper.Color(20, 9, 12, 230);
    private (IntPtr Item, IntPtr Node, IntPtr Socket)[] sockets = [];
    private IntPtr viewport;

    internal int VisibleCount { get; private set; }

    internal void Clear()
    {
        sockets = [];
        viewport = IntPtr.Zero;
        VisibleCount = 0;
    }

    internal bool IsSkillsOpen
    {
        get
        {
            var panel = Core.States.InGameStateObject.GameUi.LeftPanel;
            return panel.IsVisible && StashInventoryReader.Text(StashInventoryReader.At(panel.Address, 1)) is "Skills" or "Умения";
        }
    }

    internal void Update(HashSet<string> unused)
    {
        Clear();
        if (unused.Count == 0) return;
        // The Skills viewport contains a scrolling list. Each row has a header,
        // the main socket and five support sockets. Only known equipped item
        // pointers can match; innate skills and empty sockets have no such item.
        var panel = Core.States.InGameStateObject.GameUi.LeftPanel.Address;
        viewport = StashInventoryReader.At(panel, 2, 0, 1);
        if (!StashInventoryReader.Visible(viewport))
            return;
        var list = StashInventoryReader.At(viewport, 1, 0);
        List<(IntPtr Item, IntPtr Node, IntPtr Socket)> marked = [];
        foreach (var row in StashInventoryReader.Children(list))
        {
            if (!StashInventoryReader.Visible(row)) continue;
            var children = StashInventoryReader.Children(row);
            if (children.Length != 7) continue;
            foreach (var socket in children.Skip(1))
            {
                if (StashInventoryReader.VisibleItemElements(socket, out _) is not { } items) continue;
                foreach (var item in items)
                    if (unused.Contains(GameObserver.PhysicalId(item.Key)))
                        marked.Add((item.Key, item.Value, socket));
            }
        }
        sockets = marked.ToArray();
    }

    internal void Draw()
    {
        VisibleCount = 0;
        if (sockets.Length == 0 || !Core.Process.IsGameOrOverlayForeground ||
            Core.States.GameCurrentState != GameStateTypes.InGameState ||
            !Core.States.InGameStateObject.GameUi.LeftPanel.IsVisible ||
            !PluginUiElementReflection.TryGetAbsoluteRect(viewport, out var origin, out var viewportSize))
            return;

        var draw = ImGui.GetBackgroundDrawList();
        draw.PushClipRect(origin, origin + viewportSize, true);
        foreach (var (item, node, socket) in sockets)
        {
            if (!Core.Process.Handle.TryReadMemory<IntPtr>(node + StashInventoryReader.ItemOffset, out var current) ||
                current != item || !PluginUiElementReflection.TryGetAbsoluteRect(socket, out var position, out var size) ||
                position.Y + size.Y <= origin.Y || position.Y >= origin.Y + viewportSize.Y)
                continue;

            var min = position + new Vector2(2);
            var max = position + size - new Vector2(2);
            draw.AddRect(min, max, Shadow, 2f, ImDrawFlags.None, 4f);
            draw.AddRect(min, max, Red, 2f, ImDrawFlags.None, 2f);

            float width = Math.Clamp(size.X * 0.22f, 8f, 16f);
            var cross = new Vector2(max.X - width - 5f, min.Y + 5f);
            draw.AddRectFilled(cross - new Vector2(3), cross + new Vector2(width + 3), Shadow, 2f);
            draw.AddLine(cross, cross + new Vector2(width), Red, 2.5f);
            draw.AddLine(cross + new Vector2(width, 0), cross + new Vector2(0, width), Red, 2.5f);
            VisibleCount++;
        }
        draw.PopClipRect();
    }

}
