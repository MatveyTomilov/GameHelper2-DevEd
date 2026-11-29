using System.Globalization;
using System.Numerics;
using GameHelper;
using GameHelper.Localization;
using GameHelper.Plugin;
using GameHelper.RemoteEnums;
using GameHelper.RemoteObjects.Components;
using ImGuiNET;

namespace ExperienceTracker;

public sealed class ExperienceTrackerSettings : IPSettings { }

public sealed class ExperienceTrackerCore : PCore<ExperienceTrackerSettings>
{
    private static CultureInfo DisplayCulture => CultureInfo.GetCultureInfo(
        OverlayLocalization.LanguageCode(OverlayLocalization.CurrentLanguage));

    public override string GetDescription() => PluginText.T("plugin.description", "Show level and progress on the experience bar.");

    public override void OnEnable(bool isGameOpened) { }
    public override void OnDisable() { }
    public override void SaveSettings() { }
    public override void DrawSettings() { }

    public override void DrawUI()
    {
        if (Core.States.GameCurrentState != GameStateTypes.InGameState ||
            !Core.Process.IsGameOrOverlayForeground) return;

        var entity = Core.States.InGameStateObject.CurrentAreaInstance.Player;
        if (entity.Address == IntPtr.Zero || !entity.TryGetComponent<Player>(out var player)) return;

        int level = player.Level;
        // The existing Player API exposes the experience bits as a signed int.
        // Character XP exceeds Int32.MaxValue in the last levels.
        int? progress = ExperienceCurve.GetProgressTenths(level, unchecked((uint)player.Xp));
        if (progress is null && level != ExperienceCurve.MaxLevel) return;

        string percentage = progress is int tenths
            ? (tenths / 10m).ToString("0.0", DisplayCulture) + "%"
            : "100%";
        string label = PluginText.F("xp", "Lv. {0} · {1}", level, percentage);
        var viewport = ImGui.GetMainViewport();
        float fontSize = Math.Clamp(viewport.Size.Y / 120f, 10f, 13f) * 1.2f;
        float textWidth = ImGui.CalcTextSize(label).X * fontSize / ImGui.GetFontSize();
        var position = viewport.Pos + new Vector2((viewport.Size.X - textWidth) / 2f,
            viewport.Size.Y - fontSize - Math.Max(2f, viewport.Size.Y * 0.0035f));
        var draw = ImGui.GetForegroundDrawList();
        var font = ImGui.GetFont();
        draw.AddText(font, fontSize, position + Vector2.One, 0xFF000000, label);
        draw.AddText(font, fontSize, position, 0xFFF6F4E9, label);
    }
}
