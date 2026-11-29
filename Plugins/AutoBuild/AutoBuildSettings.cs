using GameHelper.Plugin;

namespace AutoBuild;

public sealed class AutoBuildSettings : IPSettings
{
    internal const int MaxTrackerStages = 100;

    public bool EnableGemTracker { get; set; } = true;
    public bool ShowUnusedSocketedGems { get; set; } = true;
    public bool LockGemTracker { get; set; } = true;
    public int TrackerStageCount { get; set; } = 2;
    public bool EconomyMode { get; set; } = true;
    public bool ReserveFutureGems { get; set; } = true;
    public bool ShowFutureRequirements { get; set; } = true;
    public List<PobSource> PobSources { get; set; } = [];
    public string PobStageId { get; set; } = "";
    public List<string> ExcludedStashTabs { get; set; } = [];
}
