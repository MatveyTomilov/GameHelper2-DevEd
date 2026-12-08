using System.Numerics;
using System.Runtime.InteropServices;
using ExchangeTrader;
using GameHelper;
using GameHelper.Plugin;
using GameHelper.Settings;
using GameHelper.Utils;
using ImGuiNET;

namespace HighlightedItems;

public sealed class HighlightSettings : IPSettings
{
    public HashSet<int> ProtectedCells = [];
}

public sealed class HighlightedItemsCore : PCore<HighlightSettings>, IGameInputActivity, IPluginSmokeProbe
{
    private SlotLayout layout, transferLayout;
    private Vector2? stashAnchor, bagAnchor;
    private readonly Queue<SlotPoint> pending = new();
    private readonly RightClickCancellation rightClick = new();
    private long nextRead, nextClick, focusDeadline, lastFrame;
    private bool withdraw, withdrawHeld, depositHeld;
    private int clicked, total;
    private bool Running => pending.Count > 0;
    bool IGameInputActivity.IsGameInputActive => Running;
    private FileInfo SettingsFile => new(Path.Combine(DllDirectory, "config", "settings.json"));

    public override string DisplayName => "Stash Mover";
    public override string GetDescription() => PluginText.T("plugin.description", "Ctrl-click the slots of the backpack or open stash tab.");
    public override void OnEnable(bool isGameOpened)
    {
        Settings = JsonHelper.CreateOrLoadJsonFile<HighlightSettings>(SettingsFile);
        Settings.ProtectedCells ??= [];
        withdrawHeld = Down(0x75);
        depositHeld = Down(0x76);
    }

    public override void SaveSettings() => JsonHelper.SafeToFile(Settings, SettingsFile);
    public override void OnDisable()
    {
        StopTransfer();
        layout = default;
        stashAnchor = bagAnchor = null;
        total = 0;
        nextRead = 0;
    }

    public override void DrawSettings()
    {
        ImGui.TextUnformatted(PluginText.T("protected", "Protected backpack cells"));
        for (int y = 0; y < 5; y++)
            for (int x = 0; x < 12; x++)
            {
                if (x != 0) ImGui.SameLine();
                int index = y * 12 + x;
                bool selected = Settings.ProtectedCells.Contains(index);
                if (!ImGui.Checkbox($"##hiCell{index}", ref selected)) continue;
                if (selected) Settings.ProtectedCells.Add(index);
                else Settings.ProtectedCells.Remove(index);
            }
    }

    public override void DrawUI()
    {
        long now = Environment.TickCount64;
        bool take = Pressed(0x75, ref withdrawHeld), put = Pressed(0x76, ref depositHeld);
        bool cancel = rightClick.Requested || Down(0x02) || Down(0x1B);
        if (Running && (now - lastFrame > 1500 || cancel || Core.IsSettingsMenuOpen ||
            !Core.Process.IsGameOrOverlayForeground)) StopTransfer();
        lastFrame = now;
        if (now >= nextRead || take || put || Running && now >= nextClick)
        {
            RefreshLayout();
            nextRead = now + 250;
        }
        if (Running && layout != transferLayout) StopTransfer();
        if (!Running && !cancel && take != put && GameInput.IsGameForeground && !Core.IsSettingsMenuOpen && !ImGui.GetIO().WantTextInput)
            StartTransfer(take, false);
        if (Running && now >= nextClick) Advance(now);
        if (stashAnchor is { } left) DrawPanelButton(true, left);
        if (bagAnchor is { } right) DrawPanelButton(false, right);
    }

    private void RefreshLayout()
    {
        layout = SlotLayout.Read();
        stashAnchor = bagAnchor = null;
        if (layout.Panel != 0)
        {
            var panel = Core.States.InGameStateObject.GameUi.LeftPanel;
            if (panel.IsVisible)
            {
                var views = StashInventoryReader.StashViews(layout.Panel);
                if (!PluginUiElementReflection.TryGetAbsoluteRect(views, out var pos, out var size))
                {
                    size = new Vector2(panel.Size.X * .956f);
                    pos = panel.Position + new Vector2((panel.Size.X - size.X) / 2, panel.Size.Y * .72f - size.Y);
                }
                // Align the outer edge to the grid and the centre to the Upgrade row below it.
                stashAnchor = pos + new Vector2(size.X, size.Y + size.X / 12 * .875f);
            }
        }
        if (layout.BagGrid != 0 && PluginUiElementReflection.TryGetAbsoluteRect(layout.BagGrid, out var grid, out var extent))
        {
            var cell = extent / new Vector2(12, 5);
            // Align with the grid's left edge and the centre of the charm slots above it.
            bagAnchor = new(grid.X, grid.Y - cell.Y * 1.45f);
        }
    }

    private void StartTransfer(bool stash, bool fromButton)
    {
        if (Running || !layout.Ready || SlotLayout.Read() != layout || Down(0x02) || Down(0x1B)) return;
        withdraw = stash;
        clicked = 0;
        if (!rightClick.Start()) return;
        try
        {
            var points = layout.Points(stash, Settings.ProtectedCells);
            total = points.Count;
            foreach (var point in points) pending.Enqueue(point);
        }
        catch
        {
            StopTransfer();
            throw;
        }
        if (!Running || rightClick.Requested || Down(0x02))
        {
            StopTransfer();
            return;
        }
        transferLayout = layout;
        if (fromButton && Core.IsSettingsMenuOpen) SettingsWindow.HideSettingsWindow();
        long now = Environment.TickCount64;
        nextClick = now + (fromButton ? 150 : 0);
        focusDeadline = now + (fromButton ? 750 : 0);
    }

    private void StopTransfer()
    {
        pending.Clear();
        rightClick.Stop();
        focusDeadline = 0;
    }

    private void Advance(long now)
    {
        if (!GameInput.IsGameForeground && now < focusDeadline)
        {
            GameInput.ReturnFocusFromOverlay();
            nextClick = now + 40;
            return;
        }
        focusDeadline = 0;
        if (!GameInput.IsGameForeground || Down(0x01) || Down(0x10) || Down(0x11) || Down(0x12) ||
            PManager.Plugins.Any(p => p.Metadata.Enable && p.Plugin != this && p.Plugin is IGameInputActivity { IsGameInputActive: true }))
        {
            StopTransfer();
            return;
        }
        var point = pending.Peek();
        var source = withdraw ? layout.Tab : layout.BagGrid;
        if (!point.TryGetCenter(out var center) || !PluginUiElementReflection.TryGetAbsoluteRect(source, out var pos, out var size) ||
            !SlotLayout.Contains(pos, size, center) || rightClick.Requested || Down(0x02))
        {
            StopTransfer();
            return;
        }
        try
        {
            GameInput.ClickAndHold(center, GameInput.Control);
            pending.Dequeue();
            clicked++;
            if (!Running || rightClick.Requested) StopTransfer();
            nextClick = Environment.TickCount64 + 40;
        }
        catch (InvalidOperationException) { StopTransfer(); }
    }

    private void DrawPanelButton(bool stash, Vector2 anchor)
    {
        var label = PluginText.T(stash ? "withdraw" : "deposit", stash ? "To backpack" : "To stash");
        var text = Running && withdraw == stash ? $"{clicked}/{total}" : label;
        var size = Vector2.Max(ImGui.CalcTextSize(label) + ImGui.GetStyle().FramePadding * 2,
            new Vector2(ImGui.GetFontSize() * 9, ImGui.GetFrameHeight() * 1.35f));
        var viewport = ImGui.GetMainViewport();
        var pos = anchor - new Vector2(stash ? size.X : 0f, size.Y / 2);
        pos = Vector2.Clamp(pos, Vector2.Zero, Vector2.Max(Vector2.Zero, viewport.Size - size));
        ImGui.SetNextWindowPos(viewport.Pos + pos);
        ImGui.SetNextWindowSize(size);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        var flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoBackground |
            ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav;
        if (Running) flags |= ImGuiWindowFlags.NoInputs;
        if (ImGui.Begin(stash ? "##hiStashButton" : "##hiBagButton", flags))
        {
            Core.Overlay?.KeepGameFocusWhileHovered();
            ImGui.PushStyleVar(ImGuiStyleVar.DisabledAlpha, .9f);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(.17f, .13f, .08f, .98f));
            ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(.83f, .67f, .38f, 1f));
            ImGui.BeginDisabled(Running || !layout.Ready);
            if (ImGui.Button(text + "###transfer", size)) StartTransfer(stash, true);
            ImGui.EndDisabled();
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar(2);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.BeginTooltip();
                ImGui.TextUnformatted(layout.Ready ? PluginText.T("cancel", "Esc / right click to stop") :
                    PluginText.T("openStash", "Open your stash and wait for the tab to load."));
                if (total > 0 && withdraw == stash) ImGui.TextUnformatted($"{clicked}/{total}");
                ImGui.EndTooltip();
            }
        }
        ImGui.End();
        ImGui.PopStyleVar(3);
    }

    public object CollectSmokeData() => new
    {
        ready = layout.Ready, active = Running, clicked,
        bagSlots = layout.Points(false, Settings.ProtectedCells).Count,
        stashSlots = layout.Points(true, Settings.ProtectedCells).Count
    };

    private static bool Pressed(int key, ref bool held)
    {
        bool down = Down(key), pressed = down && !held;
        held = down;
        return pressed;
    }
    private static bool Down(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
}
