using System.Numerics;
using GameHelper;
using GameHelper.RemoteEnums;
using ImGuiNET;

namespace AutoBuild;

public sealed partial class AutoBuildCore
{
    private PobBuild? linksBuild;
    private PobStage? linksCurrentStage;
    private PobStage[] linksStages = [];
    private string? copiedGemName;
    private long copiedGemUntil;

    private static bool IsGemCuttingOpen()
    {
        if (Core.States.GameCurrentState != GameStateTypes.InGameState) return false;
        var ui = Core.States.InGameStateObject.GameUi;
        return ui.GemcuttingPanel.IsVisible || ui.SupportGemcuttingPanel.IsVisible;
    }

    private void DrawGemLinksWindow()
    {
        if (!Core.Process.IsGameOrOverlayForeground) return;
        var main = pobQueue.Main;
        var current = activeStage ?? main?.DefaultStage;
        bool changed = !ReferenceEquals(main, linksBuild) || !ReferenceEquals(current, linksCurrentStage);
        if (changed)
        {
            linksBuild = main;
            linksCurrentStage = current;
            // A single skill set can be shared by many passive tree snapshots.
            linksStages = main == null || current == null ? [] : main.Stages.OrderByDescending(stage => ReferenceEquals(stage, current))
                .Where(stage => stage.GemLinks.Length > 0).DistinctBy(stage => stage.GemLinks).ToArray();
        }

        var display = ImGui.GetIO().DisplaySize;
        if (display.X <= 0 || display.Y <= 0) return;
        float em = ImGui.GetFontSize();
        var size = new Vector2(Math.Min(25 * em, display.X * 0.50f), Math.Min(32 * em, display.Y * 0.76f));
        ImGui.SetNextWindowSize(size, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowPos(new Vector2(display.X - size.X - em, (display.Y - size.Y) / 2), ImGuiCond.FirstUseEver);
        bool visible = ImGui.Begin(PluginText.Title("gem_links_window", "Gem links", "AutoBuildGemLinks"),
            ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoCollapse);
        Core.Overlay.KeepGameFocusWhileHovered();
        if (visible)
        {
            if (linksStages.Length == 0)
                ImGui.TextWrapped(main == null
                    ? PluginText.T("gem_links_import", "Import a PoB build in AutoBuild to see its gem links.")
                    : PluginText.T("gem_links_empty", "This PoB build has no gem links."));
            else
            {
                bool opening = ImGui.IsWindowAppearing() || changed;
                if (opening)
                {
                    ImGui.SetScrollY(0);
                    copiedGemName = null;
                }
                string prompt = copiedGemName != null && Environment.TickCount64 < copiedGemUntil
                    ? PluginText.F("gem_links_copied", "Copied {0}", copiedGemName)
                    : PluginText.T("gem_links_copy", "Click a gem to copy its name.");
                ImGui.PushTextWrapPos();
                ImGui.TextUnformatted(prompt);
                ImGui.PopTextWrapPos();
                for (int i = 0; i < linksStages.Length; i++)
                {
                    var stage = linksStages[i];
                    ImGui.PushID(stage.Id);
                    if (linksStages.Length > 1 && opening && i == 0) ImGui.SetNextItemOpen(true);
                    if (linksStages.Length == 1 || ImGui.CollapsingHeader(stage.Plan.Name))
                        DrawLinkGroups(stage.GemLinks);
                    ImGui.PopID();
                }
            }
        }
        ImGui.End();
    }

    private void DrawLinkGroups(GemLinkGroup[] groups)
    {
        for (int groupIndex = 0; groupIndex < groups.Length; groupIndex++)
        {
            var group = groups[groupIndex];
            ImGui.PushID(groupIndex);
            ImGui.Separator();
            if (group.Title.Length > 0 && !group.Gems.Any(gem => !gem.IsSupport && gem.CopyName == group.Title))
                ImGui.TextUnformatted(group.Title);
            if (ImGui.BeginTable("gems", 2, ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("##name", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("##tier", ImGuiTableColumnFlags.WidthFixed, 2.5f * ImGui.GetFontSize());
                for (int i = 0; i < group.Gems.Length; i++)
                {
                    var gem = group.Gems[i];
                    ImGui.PushID(i);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    if (gem.IsSupport) ImGui.Indent(ImGui.GetFontSize());
                    bool muted = !group.Enabled || !gem.Enabled;
                    if (muted) ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
                    if (ImGui.Selectable(gem.CopyName, false, ImGuiSelectableFlags.SpanAllColumns))
                    {
                        ImGui.SetClipboardText(gem.CopyName);
                        copiedGemName = gem.CopyName;
                        copiedGemUntil = Environment.TickCount64 + 1800;
                    }
                    if (gem.IsSupport) ImGui.Unindent(ImGui.GetFontSize());
                    ImGui.TableNextColumn();
                    if (gem.Tier != null) ImGui.TextDisabled(gem.Tier);
                    if (muted) ImGui.PopStyleColor();
                    ImGui.PopID();
                }
                ImGui.EndTable();
            }
            ImGui.PopID();
        }
    }
}
