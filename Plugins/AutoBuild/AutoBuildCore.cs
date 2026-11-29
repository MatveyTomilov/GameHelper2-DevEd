using System.Numerics;
using System.Net.Http;
using System.Security.Cryptography;
using GameHelper;
using GameHelper.Plugin;
using GameHelper.Utils;
using ImGuiNET;

namespace AutoBuild;

public sealed partial class AutoBuildCore : PCore<AutoBuildSettings>, IPluginSmokeProbe
{
    private readonly GameObserver observer = new();
    private readonly SocketedGemMarkers socketedGemMarkers = new();
    private PobQueue pobQueue = new();
    private IReadOnlyList<PobBuild> builds => pobQueue.Loaded;
    private Task<PobBuild>? importing;
    private CancellationTokenSource? cancellation;
    private Task<GemCatalog>? loading;
    private Task<bool>? clientVerification;
    private GemCatalog? catalog;
    private PobStage? activeStage;
    private BuildPlan? plan => activeStage?.Plan;
    private GameObservation? game;
    private (BuildProgress Progress, int Level)? forecast;
    private BuildProgress? progress;
    private IReadOnlyList<GemAssignment> assignments = [];
    private GemNeed[][]? preparationNeeds;
    private GemNeed[]? remainingGemNeeds;
    private bool allGemNamesResolved;
    private string[] preparationNames = [];
    private GemCounter[][] gemCounters = [];
    private string pobInput = "";
    private FormattableString status = $"Вставьте ссылку или код PoB.";
    private string? clientStatus;
    private string lastDecision = "";
    private string lastGemPlan = "";
    private long refreshAt;
    private bool cuttingOpen;
    private bool scan;
    private uint pid;

    private FileInfo Config => new(Path.Combine(DllDirectory, "config", "settings.json"));

    public override string GetDescription() => PluginText.T("plugin.description", "Import PoE 2 builds and track gems.");

    public override void OnEnable(bool isGameOpened)
    {
        Settings = JsonHelper.CreateOrLoadJsonFile<AutoBuildSettings>(Config);
        Settings.TrackerStageCount = Math.Clamp(Settings.TrackerStageCount, 1, AutoBuildSettings.MaxTrackerStages);
        Settings.ExcludedStashTabs ??= [];
        Settings.PobSources ??= [];
        clientStatus = null;
        pobQueue = new();
        activeStage = null;
        preparationNeeds = null;
        pobInput = "";
        cancellation = new();
        loading = GemCatalog.Load(Path.Combine(DllDirectory, "config", "data"), cancellation.Token);
        status = $"Загружаются данные камней и пассивок.";
        scan = true;
    }

    public override void OnDisable()
    {
        cancellation?.Cancel();
        cancellation?.Dispose();
        cancellation = null;
        loading = null;
        importing = null;
        clientVerification = null;
        catalog = null;
        scan = false;
        ClearObservation();
        observer.Reset();
        pid = 0;
    }

    public override void SaveSettings()
    {
        Config.Directory?.Create();
        JsonHelper.SafeToFile(Settings, Config);
    }

    private string StatusText() => PluginText.F(status.Format, status.Format, status.GetArguments());

    public override void DrawSettings()
    {
        bool changed = DrawBuildQueue();
        ImGui.Separator();
        changed |= Toggle(PluginText.Title("tracker", "Show gem tracker", "Показывать трекер камней"), Settings.EnableGemTracker, value => Settings.EnableGemTracker = value);
        changed |= Toggle(PluginText.Title("unused", "Mark unused gems in the Skills window", "Отмечать ненужные камни в окне Skills"), Settings.ShowUnusedSocketedGems,
            value => Settings.ShowUnusedSocketedGems = value);
        changed |= Toggle(PluginText.Title("lock", "Lock gem tracker", "Закрепить трекер камней"), Settings.LockGemTracker, value => Settings.LockGemTracker = value);
        int stageCount = Settings.TrackerStageCount;
        ImGui.SetNextItemWidth(120);
        if (ImGui.InputInt(PluginText.Title("stages", "Stages on overlay", "Этапов в оверлее"), ref stageCount))
        {
            Settings.TrackerStageCount = Math.Clamp(stageCount, 1, AutoBuildSettings.MaxTrackerStages);
            preparationNeeds = null;
            changed = true;
        }
        changed |= Toggle(PluginText.Title("economy", "Conserve uncut gems", "Экономить заготовки"), Settings.EconomyMode, value => Settings.EconomyMode = value);
        changed |= Toggle(PluginText.Title("reserve", "Reserve gems for later stages", "Резервировать камни для следующих этапов"), Settings.ReserveFutureGems, value => Settings.ReserveFutureGems = value);
        changed |= Toggle(PluginText.Title("future", "Show future requirements", "Показывать будущие потребности"), Settings.ShowFutureRequirements, value => Settings.ShowFutureRequirements = value);

        ImGui.Separator();
        if (ImGui.Button(PluginText.Title("scan", "Scan stash", "Сканировать сундук"))) SetScanning(true);
        ImGui.SameLine();
        if (ImGui.Button(PluginText.Title("stop", "Stop scanning", "Остановить"))) SetScanning(false);
        if (scan) ImGui.TextWrapped(PluginText.T("open_stash", "Open the gem stash tab to refresh gem data."));
        ImGui.PushTextWrapPos();
        ImGui.TextUnformatted(StatusText());
        ImGui.PopTextWrapPos();
        if (clientStatus != null) ImGui.TextWrapped(PluginText.T(clientStatus, clientStatus));

        if (ImGui.TreeNode(PluginText.Title("excluded", "Excluded stash tabs", "Исключённые вкладки сундука")))
        {
            foreach (var tab in (game?.Tabs ?? []).Concat(Settings.ExcludedStashTabs).Distinct(StringComparer.Ordinal).ToArray())
            {
                bool value = Settings.ExcludedStashTabs.Contains(tab, StringComparer.Ordinal);
                if (!ImGui.Checkbox(tab, ref value)) continue;
                if (value) Settings.ExcludedStashTabs.Add(tab);
                else Settings.ExcludedStashTabs.Remove(tab);
                changed = true;
            }
            ImGui.TreePop();
        }
        if (game != null && ImGui.TreeNode(PluginText.Title("details", "Build details", "Подробности билда")))
        {
            DrawBuildDetails();
            ImGui.TreePop();
        }
        if (changed)
        {
            SaveSettings();
            refreshAt = 0;
        }
    }

    public override void DrawUI()
    {
        bool open = IsGemCuttingOpen();
        bool opened = open && !cuttingOpen;
        cuttingOpen = open;
        Tick(opened);
        if (open) DrawGemLinksWindow();
        if (Settings.ShowUnusedSocketedGems && pid == Core.Process.Pid) socketedGemMarkers.Draw();
        else socketedGemMarkers.Clear();
        if (!Settings.EnableGemTracker || !Core.Process.IsGameOrOverlayForeground ||
            !gemCounters.Any(counters => counters.Length != 0)) return;
        ImGui.SetNextWindowPos(new Vector2(460, 72), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowBgAlpha(0.76f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(7, 5));
        var flags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoCollapse;
        if (Settings.LockGemTracker) flags |= ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove;
        bool visible = ImGui.Begin(PluginText.Title("window", "Gem tracker", "Gem Tracker"), flags);
        Core.Overlay.KeepGameFocusWhileHovered();
        if (visible)
        {
            bool hasPreviousBuild = false;
            for (int index = 0; index < gemCounters.Length; index++)
            {
                var counters = gemCounters[index];
                if (counters.Length == 0) continue;
                if (hasPreviousBuild) ImGui.Separator();
                DrawGemCounters(counters, preparationNames[index]);
                hasPreviousBuild = true;
            }
        }
        ImGui.End();
        ImGui.PopStyleVar();
    }

    private void DrawGemCounters(GemCounter[] counters, string buildName)
    {
        int column = 0;
        GemKind lastKind = counters[0].Kind;
        bool lastRunic = counters[0].Runic;
        foreach (var counter in counters)
        {
            if (counter.Kind != lastKind || counter.Runic != lastRunic || column == 3) column = 0;
            if (column > 0) ImGui.SameLine(0, ImGui.GetFontSize() * 0.9f);
            DrawGemCounter(counter, buildName);
            lastKind = counter.Kind;
            lastRunic = counter.Runic;
            column++;
        }
    }

    private void DrawGemCounter(GemCounter counter, string buildName)
    {
        var (shade, light) = (counter.Runic, counter.ItemName, counter.Kind) switch
        {
            (true, _, _) => (ImGuiHelper.Color(119, 76, 153, 255), ImGuiHelper.Color(216, 155, 243, 255)),
            (_, not null, _) => (ImGuiHelper.Color(110, 89, 82, 255), ImGuiHelper.Color(221, 181, 157, 255)),
            (_, _, GemKind.Support) => (ImGuiHelper.Color(54, 106, 182, 255), ImGuiHelper.Color(139, 193, 253, 255)),
            (_, _, GemKind.Spirit) => (ImGuiHelper.Color(151, 105, 42, 255), ImGuiHelper.Color(242, 190, 94, 255)),
            _ => (ImGuiHelper.Color(39, 126, 94, 255), ImGuiHelper.Color(125, 218, 162, 255))
        };
        string grade = counter.Kind == GemKind.Support ? counter.Minimum switch
        {
            1 => "I",
            2 => "II",
            3 => "III",
            4 => "IV",
            5 => "V",
            _ => counter.Minimum.ToString()
        } : $"{PluginText.T("level", "lv.")} {counter.Minimum}";

        ImGui.BeginGroup();
        float size = ImGui.GetTextLineHeight();
        var center = ImGui.GetCursorScreenPos() + new Vector2(size / 2);
        float radius = size * 0.43f;
        var top = center - new Vector2(0, radius);
        var right = center + new Vector2(radius * 0.75f, 0);
        var bottom = center + new Vector2(0, radius);
        var left = center - new Vector2(radius * 0.75f, 0);
        var draw = ImGui.GetWindowDrawList();
        draw.AddQuadFilled(top, right, bottom, left, shade);
        draw.AddTriangleFilled(top, center, left, light);
        draw.AddQuad(top, right, bottom, left, light);
        ImGui.Dummy(new Vector2(size));
        ImGui.SameLine(0, 3);
        ImGui.TextUnformatted(counter.Runic ? $"{PluginText.T("runic", "Runic")}  {counter.Available}/{counter.Required}" : counter.ItemName == null
            ? $"{grade}  {counter.Available}/{counter.Required}"
            : $"{counter.Available}/{counter.Required}");
        ImGui.EndGroup();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{buildName}\n{counter.ItemName ?? UncutName(counter.Kind)}");
    }

    private string UncutName(GemKind kind) => PluginText.T($"uncut.{kind}", $"Uncut {kind} Gem");

    private static bool Toggle(string label, bool current, Action<bool> set)
    {
        if (!ImGui.Checkbox(label, ref current)) return false;
        set(current);
        return true;
    }

    private bool DrawBuildQueue()
    {
        ImGui.TextUnformatted(PluginText.T("input", "PoB link or code"));
        ImGui.InputTextMultiline("##PobInput", ref pobInput, PobImport.MaxCodeLength + 1,
            new Vector2(-1, ImGui.GetTextLineHeight() * 3));
        ImGui.BeginDisabled(catalog == null || importing != null || string.IsNullOrWhiteSpace(pobInput));
        if (ImGui.Button(PluginText.Title("import", "Import PoB", "Импортировать PoB")) && catalog is { } loaded && cancellation is { } tokenSource)
        {
            string source = pobInput;
            var token = tokenSource.Token;
            importing = Task.Run(async () => PobImport.Parse(await PobImport.ReadSource(source, token), loaded), token);
            status = $"Загружается PoB.";
        }
        ImGui.EndDisabled();

        for (int index = 0; index < pobQueue.Entries.Count; index++)
        {
            var entry = pobQueue.Entries[index];
            ImGui.PushID(index);
            string name = entry.Build?.Name ?? entry.Source.Name ?? "PoB";
            ImGui.TextUnformatted($"{(index == 0 ? PluginText.T("main", "Main") : PluginText.T("gems_only", "Gem tracking only"))} · {name}");
            if (ImGui.IsItemHovered() && ImGui.BeginTooltip())
            {
                ImGui.TextUnformatted(entry.Source.Link ?? PluginText.T("code", "PoB code"));
                ImGui.EndTooltip();
            }
            if (entry.Error != null)
                ImGui.TextWrapped(PluginText.F("Не удалось восстановить PoB. {0}", "Could not restore PoB. {0}", entry.Error));
            ImGui.BeginDisabled(index == 0);
            bool up = ImGui.Button(PluginText.Title("up", "Move up", "Выше"));
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled(index == pobQueue.Entries.Count - 1);
            bool down = ImGui.Button(PluginText.Title("down", "Move down", "Ниже"));
            ImGui.EndDisabled();
            ImGui.SameLine();
            bool remove = ImGui.Button(PluginText.Title("remove", "Remove", "Удалить"));
            ImGui.PopID();
            if (!up && !down && !remove) continue;
            if (remove) pobQueue.RemoveAt(index);
            else pobQueue.Swap(index, index + (up ? -1 : 1));
            UpdateBuildQueue(resetStage: index == 0 || (up && index == 1));
            return true;
        }
        if (pobQueue.Entries.Count > 1 && ImGui.Button(PluginText.Title("next", "Switch to next build", "Перейти к следующему билду")))
        {
            pobQueue.RemoveAt(0);
            UpdateBuildQueue(resetStage: true);
            return true;
        }
        if (pobQueue.Main is not { } main) return false;
        string preview = activeStage != null ? StageLabel(activeStage) : game == null
            ? PluginText.T("stage_unread", "Waiting for character level")
            : PluginText.T("stage_wait", "Select a stage manually");
        bool opened = ImGui.BeginCombo(PluginText.Title("stage", "PoB stage", "Этап PoB"), preview);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(PluginText.T("stage_auto_help",
            "Each tree is used through its target character level, calculated from its allocated points. You can also select a stage manually."));
        if (opened)
        {
            bool changed = ImGui.Selectable(PluginText.Title("auto_stage", "Automatically by character level", "Автоматически по уровню персонажа"), string.IsNullOrEmpty(Settings.PobStageId));
            if (changed) Settings.PobStageId = "";
            foreach (var stage in main.Stages)
            {
                ImGui.PushID(stage.Id);
                if (ImGui.Selectable(StageLabel(stage), stage.Id == Settings.PobStageId))
                {
                    Settings.PobStageId = stage.Id;
                    changed = true;
                }
                ImGui.PopID();
            }
            ImGui.EndCombo();
            return changed;
        }
        return false;
    }

    private string StageLabel(PobStage stage) => stage.TargetLevel is int level
        ? PluginText.F("stage_target", "{0} · target level {1}", stage.Plan.Name, level)
        : stage.Plan.Name;

    private void UpdateBuildQueue(bool resetStage)
    {
        Settings.PobSources = pobQueue.Entries.Select(entry => entry.Source).ToList();
        if (resetStage)
        {
            Settings.PobStageId = "";
            activeStage = null;
        }
        InvalidateBuildProgress();
        refreshAt = 0;
    }

    private void SetScanning(bool enabled)
    {
        scan = enabled;
        refreshAt = 0;
    }

    private void Tick(bool cuttingOpened)
    {
        if (loading is { IsCompleted: true } completed)
        {
            loading = null;
            if (completed.IsCompletedSuccessfully)
            {
                catalog = completed.Result;
                status = $"Вставьте ссылку или код PoB.";
                pobQueue.Restore(Settings.PobSources, catalog);
                if (pobQueue.Entries.FirstOrDefault(entry => entry.Error != null)?.Error is string restoreError)
                {
                    status = $"Не удалось восстановить PoB. {restoreError}";
                    Log(status.ToString());
                }
                else if (builds.Count != 0) status = $"В очереди PoB: {builds.Count}.";
            }
            else if (completed.Exception?.GetBaseException() is { } error)
            {
                status = $"Не удалось загрузить каталог. {error.Message}";
                Log(status.ToString());
            }
        }
        if (importing is { IsCompleted: true } finishedImport)
        {
            importing = null;
            if (finishedImport.IsCompletedSuccessfully)
            {
                var imported = finishedImport.Result;
                if (pobQueue.Entries.Any(entry => entry.Source.Code == imported.Source.Code))
                {
                    status = $"Этот PoB уже в очереди.";
                }
                else
                {
                    pobQueue.Append(imported);
                    UpdateBuildQueue(resetStage: pobQueue.Entries.Count == 1);
                    SaveSettings();
                    status = $"Импортирован PoB: {imported.Name}. Наборов: {imported.Stages.Length}.";
                }
                pobInput = "";
            }
            else status = $"Ошибка импорта PoB. {finishedImport.Exception?.GetBaseException().Message ?? "Загрузка прервана."}";
        }
        if (catalog == null || (!Settings.EnableGemTracker && !scan && !cuttingOpen &&
            !Settings.ShowUnusedSocketedGems)) return;
        long now = Environment.TickCount64;
        try
        {
            var gamePid = Core.Process.Pid;
            if (now < refreshAt && gamePid == pid && !cuttingOpened) return;
            refreshAt = now + 500;

            if (gamePid != pid)
            {
                pid = gamePid;
                observer.Reset();
                ClearObservation();
                string? file = gamePid == 0 ? null : Core.Process.Information?.MainModule?.FileName;
                clientVerification = file == null ? null : Task.Run(() => VerifyClient(file));
            }
            if (clientVerification?.IsCompletedSuccessfully != true || !clientVerification.Result)
            {
                clientStatus = gamePid == 0 ? "Ожидание запуска игры." :
                    clientVerification?.IsCompleted == true ? "Чтение данных отключено для этой версии игры." :
                    "Проверяется версия игры.";
                return;
            }

            clientStatus = null;
            game = observer.Read(catalog, scan, Settings.ExcludedStashTabs.ToHashSet(StringComparer.Ordinal));
            var selected = pobQueue.Main?.SelectStage(game?.Character.Level, Settings.PobStageId);
            if (selected != activeStage)
            {
                activeStage = selected;
                InvalidateBuildProgress();
            }
            if (game != null && plan is { } main)
            {
                int level = game.Character.Level;
                if (forecast is not { } cached || cached.Level != level)
                    forecast = (BuildAnalyzer.Evaluate(main, catalog, level, [], includeUpgrades: false,
                        laterBuilds: FuturePlans()), level);
                progress = BuildAnalyzer.AddUpgrades(forecast.Value.Progress, game.Stock, level);
                assignments = GemPlanner.Assign(progress.Needs, game.Stock, game.Character,
                    Settings.ReserveFutureGems, Settings.EconomyMode);
                LogGemPlan();
            }
            else
            {
                progress = null;
                assignments = [];
            }
            if (game != null && Settings.EnableGemTracker)
            {
                if (preparationNeeds == null)
                {
                    var stages = PobBuild.StagesFrom(builds, activeStage).Take(Settings.TrackerStageCount).ToArray();
                    preparationNames = stages.Select(stage => stage.Plan.Name).ToArray();
                    preparationNeeds = stages.Select(stage => BuildAnalyzer.AllGemNeeds(stage.Plan, catalog)).ToArray();
                }
                gemCounters = GemPlanner.CountMissingStageGems(preparationNeeds, game.Stock, Settings.EconomyMode);
            }
            else gemCounters = [];
            UpdateSocketedGemMarkers(catalog);
        }
        catch (Exception ex)
        {
            ClearObservation();
            status = $"Не удалось проверить снимок игровых данных. {ex.Message}";
            Log(status.ToString());
        }
    }

    private void UpdateSocketedGemMarkers(GemCatalog loaded)
    {
        if (!Settings.ShowUnusedSocketedGems || game is not { EquipmentRead: true } ||
            activeStage == null || activeStage.Plan.Skills.Length == 0 ||
            builds.Count != Settings.PobSources.Count || !socketedGemMarkers.IsSkillsOpen)
        {
            socketedGemMarkers.Clear();
            return;
        }

        if (remainingGemNeeds == null)
        {
            var remaining = PobBuild.StagesFrom(builds, activeStage).ToArray();
            remainingGemNeeds = remaining.SelectMany(stage => BuildAnalyzer.AllGemNeeds(stage.Plan, loaded)).ToArray();
            allGemNamesResolved = remaining.All(stage => stage.Notes.All(note =>
                !note.StartsWith("Камень PoB не найден:", StringComparison.Ordinal)));
        }
        if (allGemNamesResolved)
            socketedGemMarkers.Update(GemPlanner.UnusedEquippedGems(remainingGemNeeds, game.Stock));
        else socketedGemMarkers.Clear();
    }

    private BuildPlan[] FuturePlans() =>
        PobBuild.StagesFrom(builds, activeStage).Skip(1).Select(stage => stage.Plan).ToArray();

    private static bool VerifyClient(string path)
    {
        try
        {
            if (!Path.GetFileName(path).Equals("PathOfExileSteam.exe", StringComparison.OrdinalIgnoreCase)) return false;
            using var input = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(input)) == GemCatalog.ClientHash;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private void ClearObservation()
    {
        game = null;
        activeStage = null;
        InvalidateBuildProgress();
        lastGemPlan = "";
    }

    private void InvalidateBuildProgress()
    {
        forecast = null;
        progress = null;
        assignments = [];
        preparationNeeds = null;
        remainingGemNeeds = null;
        socketedGemMarkers.Clear();
        preparationNames = [];
        gemCounters = [];
    }

    private void Log(string decision)
    {
        if (decision == lastDecision) return;
        Console.WriteLine($"[AutoBuild] {decision}");
        lastDecision = decision;
    }

    private void LogGemPlan()
    {
        string lines = string.Join(Environment.NewLine, assignments.Where(a => a.Need.Stage == NeedStage.Current)
            .Select(a =>
            {
                var stock = a.Stock;
                string decision = stock == null ? a.Reason ?? "No compatible stock observed." :
                    $"{stock.Name} ({stock.Grade?.ToString() ?? "unverified grade"}, {stock.Location}, {stock.Confidence})";
                return $"[AutoBuild] {a.Need.Key}, minimum {a.Need.Minimum}: {decision}";
            }));
        if (lines == lastGemPlan) return;
        lastGemPlan = lines;
        if (lines.Length > 0) Console.WriteLine(lines);
    }

    private void DrawBuildDetails()
    {
        ImGui.TextUnformatted(plan == null ? StatusText() : PluginText.F("build_level", "{0} · Level {1}", plan.Name, game!.Character.Level));
        if (progress == null || game == null) return;
        if (Settings.ShowFutureRequirements && builds.Count > 1 && ImGui.TreeNode(PluginText.Title("next_builds", "Upcoming builds", "Следующие билды")))
        {
            foreach (var entry in builds.Skip(1))
            {
                ImGui.TextUnformatted(entry.Name);
            }
            ImGui.TreePop();
        }
        if (!game.StockComplete) ImGui.TextWrapped(PluginText.T("partial_stock", "Stock is based on partial or previously read data."));
        if (catalog?.SupportRulesRead != true) ImGui.TextWrapped(PluginText.T("no_support", "Support gem compatibility data is unavailable."));
        if (game.Character is { Strength: null } or { Dexterity: null } or { Intelligence: null })
            ImGui.TextWrapped(PluginText.T("no_attributes", "Character attributes have not been confirmed."));
        ImGui.TextUnformatted(PluginText.F("planned", "Planned passives: {0}. Allocations are unconfirmed.", progress.Passives.Length));
        if (catalog != null && ImGui.TreeNode(PluginText.Title("stage_passives", "Stage passives", "Пассивки этапа")))
        {
            foreach (var passive in progress.Passives)
            {
                if (passive.GraphId is { } id && catalog.PassivesByGraphId.TryGetValue(id, out var node))
                    ImGui.TextUnformatted(passive.WeaponSet == 0
                        ? $"{node.Name} · {id}"
                        : PluginText.F("set", "{0} · {1} · set {2}", node.Name, id, passive.WeaponSet));
            }
            ImGui.TreePop();
        }
        if (game.Points is { } points)
            ImGui.TextUnformatted(PluginText.F("points", "Free points: {0} · Weapons {1}/{2} · Ascendancy {3}", points.General, points.WeaponSetOne, points.WeaponSetTwo, points.Ascendancy));
        if (!string.IsNullOrWhiteSpace(plan!.Ascendancy)) ImGui.TextUnformatted(PluginText.F("ascendancy", "Planned ascendancy: {0}", plan.Ascendancy));
        int skills = assignments.Count(a => a.Need.Stage == NeedStage.Current && !a.Need.IsSupport);
        int equipped = assignments.Count(a => a.Need.Stage == NeedStage.Current && !a.Need.IsSupport && a.Stock?.Location == GemLocation.Equipped);
        int supports = assignments.Count(a => a.Need.Stage == NeedStage.Current && a.Need.IsSupport);
        int equippedSupports = assignments.Count(a => a.Need.Stage == NeedStage.Current && a.Need.IsSupport && a.Stock?.Location == GemLocation.Equipped);
        ImGui.TextUnformatted(PluginText.F("sockets", "Socketed: skills {0}/{1} · supports {2}/{3}", equipped, skills, equippedSupports, supports));
        DrawNeeds(PluginText.T("need_now", "Needed now"), NeedStage.Current);
        if (Settings.ShowFutureRequirements) DrawNeeds(PluginText.T("need_later", "Needed later"), NeedStage.Future);
        DrawNeeds(PluginText.T("optional", "Optional upgrades"), NeedStage.Upgrade);
        if (ImGui.TreeNode(PluginText.Title("owned", "Already owned", "Уже есть")))
        {
            foreach (var assignment in assignments.Where(a => a.Stock != null).Take(35))
            {
                var stock = assignment.Stock!;
                var location = stock.Location switch
                {
                    GemLocation.Equipped => PluginText.T("equipped", "socketed"),
                    GemLocation.Inventory => PluginText.T("inventory", "inventory"),
                    _ => stock.Container
                };
                ImGui.TextUnformatted($"{stock.Name} · {stock.Grade?.ToString() ?? PluginText.T("unknown_level", "unknown level")} · {location}");
                ImGui.BulletText($"{assignment.Need.Gem.Name}{(assignment.Need.SkillName is { } target ? $" → {target}" : "")}");
            }
            ImGui.TreePop();
        }
        if (ImGui.TreeNode(PluginText.Title("gem_tabs", "Gem stash tabs", "Вкладки Gem Stash Tab")))
        {
            foreach (var tab in game.Stash)
            {
                var label = tab.Confidence switch
                {
                    StockConfidence.Confirmed => PluginText.T("confirmed", "confirmed"),
                    StockConfidence.LastKnown => tab.WasComplete ? PluginText.T("last", "last snapshot") : PluginText.T("last_partial", "last snapshot incomplete"),
                    StockConfidence.Stale => PluginText.T("stale", "outdated"),
                    _ => PluginText.T("partial", "partial data")
                };
                var age = (int)Math.Max(0, (DateTimeOffset.UtcNow - tab.ObservedAt).TotalSeconds);
                ImGui.TextUnformatted(PluginText.F("snapshot", "{0} · {1} · {2} entries · {3}s ago", tab.Name, label, tab.Gems, age));
            }
            ImGui.TreePop();
        }
        var unresolved = (activeStage?.Notes ?? []).Concat(progress.Unresolved).Distinct().ToArray();
        if (unresolved.Length > 0 && ImGui.TreeNode(PluginText.Title("unmatched", "Unmatched entries", "Не удалось сопоставить")))
        {
            ImGui.PushTextWrapPos();
            foreach (var item in unresolved.Take(30)) ImGui.TextUnformatted(item);
            ImGui.PopTextWrapPos();
            ImGui.TreePop();
        }
    }

    private void DrawNeeds(string title, NeedStage stage)
    {
        var missing = assignments.Where(a => a.Need.Stage == stage && a.Stock == null).ToArray();
        if (missing.Length == 0 || !ImGui.TreeNode($"{title} · {missing.Length}###{stage}")) return;
        foreach (var group in missing.Where(a => a.Reason == null).GroupBy(a => (a.Need.Gem.Kind, a.Need.Minimum)))
        {
            var kind = group.Key.Kind;
            string level = kind == GemKind.Support ? PluginText.T("tier", "tier") : PluginText.T("level", "lv.");
            ImGui.BulletText($"{UncutName(kind)} {level} {group.Key.Minimum}+ ×{group.Count()}");
            if (stage == NeedStage.Future && ImGui.IsItemHovered() && ImGui.BeginTooltip())
            {
                foreach (var item in group.Select(item =>
                    $"{item.Need.Gem.Name} · {item.Need.FutureBuild ?? PluginText.T("main_build", "main build")}, {PluginText.T("level", "lv.")} {item.Need.AtLevel}").Distinct())
                    ImGui.TextUnformatted(item);
                ImGui.EndTooltip();
            }
        }
        foreach (var item in missing.Where(a => a.Reason != null).Take(16))
            ImGui.TextWrapped($"{item.Need.Gem.Name} · {PluginText.T(item.Reason!, item.Reason!)}");
        ImGui.TreePop();
    }

    public object CollectSmokeData() => new
    {
        catalog = catalog != null ? GemCatalog.Version : null,
        resolvedGems = catalog?.Gems.Count,
        supportRulesRead = catalog?.SupportRulesRead,
        buildLoaded = plan != null,
        buildCount = builds.Count,
        pobStages = pobQueue.Main?.Stages.Select(stage => new {
            stage.Plan.Name, stage.TargetLevel, passives = stage.Plan.Passives.Length, stage.Notes
        }).ToArray(),
        pobActiveStage = activeStage?.Plan.Name,
        gemPreparation = game == null || preparationNeeds == null ? null : preparationNames.Zip(
            GemPlanner.CountBuildGems(preparationNeeds, game.Stock, Settings.EconomyMode), (name, counters) => new { name, counters }).ToArray(),
        gemTracker = preparationNames.Zip(gemCounters, (name, counters) => new { name, counters }).ToArray(),
        clientVerified = clientVerification?.IsCompletedSuccessfully == true && clientVerification.Result,
        characterLevel = game?.Character.Level,
        characterAttributes = game?.Character,
        inventoryConfirmed = game?.InventoryConfirmed,
        unusedSocketedGemsMarked = socketedGemMarkers.VisibleCount,
        equipmentRead = game?.EquipmentRead,
        equippedSample = game?.Stock.Where(s => s.Location == GemLocation.Equipped).Take(25)
            .Select(s => new { s.Name, s.Grade, s.InstalledFor }).ToArray(),
        stocks = game?.Stock.GroupBy(s => new { s.Location, s.IsBlank, s.Confidence })
            .Select(group => new { group.Key.Location, group.Key.IsBlank, group.Key.Confidence, count = group.Count() }).ToArray(),
        tabListRead = game?.TabListRead,
        capturedTabs = game?.Stash.Count(t => t.Confidence == StockConfidence.Confirmed),
        partialTabs = game?.Stash.Count(t => t.Confidence == StockConfidence.Partial),
        lastKnownTabs = game?.Stash.Count(t => t.Confidence == StockConfidence.LastKnown),
        staleTabs = game?.Stash.Count(t => t.Confidence == StockConfidence.Stale),
        passiveTreeOpen = game?.PassiveTreeOpen,
        passivePoints = game?.Points,
        identifiedTreeNodes = game?.IdentifiedTreeNodes,
        gemcuttingOpen = game?.GemcuttingOpen,
        supportCuttingOpen = game?.SupportCuttingOpen,
        currentNeeds = assignments.Count(a => a.Need.Stage == NeedStage.Current),
        futureNeeds = assignments.Count(a => a.Need.Stage == NeedStage.Future),
        status = status.ToString()
    };
}
