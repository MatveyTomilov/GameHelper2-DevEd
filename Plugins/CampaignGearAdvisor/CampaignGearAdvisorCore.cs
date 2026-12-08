using System.Diagnostics;
using System.Numerics;
using GameHelper;
using GameHelper.Plugin;
using GameHelper.RemoteEnums;
using GameHelper.Utils;
using ImGuiNET;

namespace CampaignGearAdvisor;

public sealed class CampaignGearAdvisorCore : PCore<AdvisorSettings>, IPluginSmokeProbe
{
    private Catalog? catalog;
    private Observer? observer;
    private IEnumerator<int>? scan;
    private (uint Pid, nint Player, nint Area, nint Left, nint Right) scene;
    private long next, frames, failures;
    private readonly double[] times = new double[600];
    private int drawn;
    private FileInfo Config => new(Path.Combine(DllDirectory, "config", "settings.json"));

    public override string GetDescription() => PluginText.T("description", "Compare campaign gear");
    public override void OnEnable(bool isGameOpened)
    {
        Settings = DevEdReader.LoadSettings(Config);
        catalog ??= Catalog.Load();
        observer = new(catalog, Settings);
        Reset();
    }
    public override void OnDisable() { Reset(); observer = null; }
    public override void SaveSettings() { Config.Directory?.Create(); DevEdReader.SaveSettings(Settings, Config); }
    private void Reset() { scan?.Dispose(); scan = null; observer?.Clear(); next = 0; drawn = 0; }
    public override void DrawSettings()
    {
        bool changed = false;
        void Flag(string key, ref bool flag) => changed |= ImGui.Checkbox(PluginText.Title(key, key, "CGA" + key), ref flag);
        void Slider(string key, ref float value, float min, float max) => changed |= ImGui.SliderFloat(PluginText.Title(key, key, "CGA" + key), ref value, min, max, max < 1 ? "%.3f" : "%.1f");
        string Display(string id) => observer?.Resolve(id)?.Name ?? id;
        string auto = PluginText.T("Auto", "Auto") + " (3)";
        string autoPreview = observer?.Selected is { Length: > 0 } selected ? auto + " · " + Display(selected) : auto + " · ?";
        if (ImGui.BeginCombo(PluginText.Title("Skill", "Skill", "CGASkill"), Settings.MainSkill == "" ? autoPreview : Display(Settings.MainSkill)))
        {
            if (ImGui.Selectable(auto, Settings.MainSkill == "")) { Settings.MainSkill = ""; changed = true; }
            foreach (var id in observer?.SkillIds ?? [])
                if (ImGui.Selectable(Display(id) + "###" + id, id == Settings.MainSkill)) { Settings.MainSkill = id; changed = true; }
            ImGui.EndCombo();
        }
        Flag("Via totem", ref Settings.ViaTotem);
        Flag("DPS", ref Settings.Dps); ImGui.SameLine(); Flag("EHP", ref Settings.Ehp); ImGui.SameLine(); Flag("MS", ref Settings.Ms);
        Flag("Percent", ref Settings.Percent); Flag("Upgrades only", ref Settings.OnlyUpgrades);
        Slider("Threshold", ref Settings.Threshold, 0, 20); Slider("Size", ref Settings.Size, 6, 30);
        Slider("Horizontal offset", ref Settings.X, -60, 60); Slider("Vertical offset", ref Settings.Y, -60, 60);
        Flag("Vendor", ref Settings.Vendor); Flag("Inventory", ref Settings.Bag);
        Slider("Life", ref Settings.LifeWeight, 0, 3); Slider("Energy shield", ref Settings.ShieldWeight, 0, 3);
        Slider("Armour", ref Settings.ArmourWeight, 0, .5f); Slider("Evasion", ref Settings.EvasionWeight, 0, .5f);
        Slider("Gem level", ref Settings.GemWeight, 0, 25);
        Slider("Damage weight", ref Settings.DamageWeight, 0, 3);
        Slider("Skill speed weight", ref Settings.SkillSpeedWeight, 0, 3);
        Slider("Resistance weight", ref Settings.ResistWeight, 0, 3);
        if (changed) { SaveSettings(); Reset(); }
    }

    public override void DrawUI()
    {
        long start = Stopwatch.GetTimestamp();
        try
        {
            if (observer == null || Core.States.GameCurrentState != GameStateTypes.InGameState ||
                !Core.Process.IsGameOrOverlayForeground && !PluginSmokeReport.IsEnabled)
            { if (scan != null || observer?.Markers.Count > 0) Reset(); return; }
            var state = Core.States.InGameStateObject; var ui = state.GameUi; var area = state.CurrentAreaInstance;
            var current = (Core.Process.Pid, area.Player.Address, area.Address,
                ui.LeftPanel.IsVisible ? ui.LeftPanel.Address : 0, ui.RightPanel.IsVisible ? ui.RightPanel.Address : 0);
            if (scene != current) { Reset(); scene = current; }
            if (scan == null && Environment.TickCount64 >= next) scan = observer.Scan().GetEnumerator();
            while (scan != null && Stopwatch.GetElapsedTime(start).TotalMilliseconds < 0.55)
            {
                if (scan.MoveNext()) continue;
                scan.Dispose(); scan = null; next = Environment.TickCount64 + 250;
            }
            drawn = 0;
            bool vendorVisible = observer.VendorRoot != 0 && DevEdReader.TryNode(observer.VendorRoot, out var vendor) &&
                GameOffsets.Objects.UiElement.UiElementBaseFuncs.IsVisibleChecker(vendor.Flags);
            var draw = ImGui.GetBackgroundDrawList();
            foreach (var marker in observer.Markers.Values)
            {
                var change = marker.Change;
                if (marker.Surface == Surface.Vendor && !vendorVisible) continue;
                if (Settings.OnlyUpgrades && (change.Restricted || !(Settings.Dps && Up(change.Dps) || Settings.Ehp && Up(change.Ehp) || Settings.Ms && Up(change.Ms)))) continue;
                var pos = marker.Position + new Vector2(Settings.X, Settings.Y);
                MarkerRenderer.Draw(draw, pos, marker.Size - new Vector2(Math.Max(0, Settings.X), Math.Max(0, Settings.Y)), change, Settings);
                drawn++;
            }
        }
        catch (Exception ex)
        {
            if (failures++ % 100 == 0) Console.WriteLine($"[CampaignGearAdvisor] {ex.GetType().Name}: {ex.Message}");
            Reset(); next = Environment.TickCount64 + 1000;
        }
        finally { times[frames++ % times.Length] = Stopwatch.GetElapsedTime(start).TotalMilliseconds; }
        bool Up(double? d) => d > 0 && d >= Settings.Threshold;
    }

    public object CollectSmokeData()
    {
        var samples = times.Take((int)Math.Min(frames, times.Length)).Order().ToArray();
        return new
        {
            frames,
            failures,
            drawn,
            observer?.Cycles,
            observer?.Equipped,
            observer?.Titles,
            observer?.VendorCount,
            observer?.VisibleCount,
            observer?.Reads,
            observer?.Evaluations,
            observer?.Selected,
            observer?.KnownSkillCount,
            observer?.SkillIds,
            observer?.Baseline,
            observer?.Examples,
            markers = observer?.Markers.Values.GroupBy(m => m.Surface).ToDictionary(g => g.Key.ToString(), g => g.Count()),
            signs = observer?.Markers.Values.GroupBy(m => new { d = Math.Sign(m.Change.Dps ?? 0), e = Math.Sign(m.Change.Ehp ?? 0), m = Math.Sign(m.Change.Ms ?? 0), m.Change.Restricted }).Select(g => new { g.Key, count = g.Count() }),
            meanMs = samples.DefaultIfEmpty().Average(),
            p95Ms = samples.Length == 0 ? 0 : samples[(samples.Length - 1) * 95 / 100],
            p99Ms = samples.Length == 0 ? 0 : samples[(samples.Length - 1) * 99 / 100],
            maxMs = samples.LastOrDefault()
        };
    }
}
