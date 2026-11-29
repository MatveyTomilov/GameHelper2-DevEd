namespace AutoBuild;

internal sealed record BuildProgress(uint StageStart, uint? NextStage, GemNeed[] Needs,
    BuildPassive[] Passives, string[] Unresolved);

internal static class BuildAnalyzer
{
    internal static BuildProgress Evaluate(BuildPlan plan, GemCatalog catalog, int characterLevel, IReadOnlyList<GemStock> stock,
        bool includeUpgrades, IReadOnlyList<BuildPlan>? laterBuilds = null)
    {
        uint level = (uint)Math.Clamp(characterLevel, 1, 100);
        var changes = plan.ChangeLevels();
        List<string> unresolved = [];
        var current = NeedsAt(plan, catalog, level, NeedStage.Current, unresolved);
        var future = new Dictionary<(string Id, int Copy), GemNeed>();
        var currentQuantity = current.GroupBy(n => n.Gem.Id).ToDictionary(g => g.Key, g => g.Count());
        foreach (uint checkpoint in changes.Where(l => l > level))
            AddFuture(plan, checkpoint, 0, unresolved);
        if (laterBuilds != null)
            for (int i = 0; i < laterBuilds.Count; i++)
            {
                var later = laterBuilds[i];
                List<string> notes = [];
                foreach (uint checkpoint in later.GemChangeLevels().Where(l => l > level).Prepend(level))
                    AddFuture(later, checkpoint, i + 1, notes);
                unresolved.AddRange(notes.Distinct().Select(note => $"{later.Name}: {note}"));
            }
        var passives = plan.Passives.Where(p => p.Levels.Contains(level)).DistinctBy(p => (p.Id, p.GraphId, p.WeaponSet)).ToArray();
        foreach (var passive in passives)
            if (!catalog.Passives.ContainsKey(passive.Id)) unresolved.Add($"Пассивка {passive.Id} отсутствует в данных дерева.");
        uint next = changes.FirstOrDefault(l => l > level);
        var forecast = new BuildProgress(changes.LastOrDefault(l => l <= level, 1u), next == 0 ? null : next,
            current.Concat(future.Values).ToArray(), passives, unresolved.Distinct().ToArray());
        return includeUpgrades ? AddUpgrades(forecast, stock, characterLevel) : forecast;

        void AddFuture(BuildPlan source, uint checkpoint, int order, List<string> notes)
        {
            foreach (var group in NeedsAt(source, catalog, checkpoint, NeedStage.Future, notes).GroupBy(n => n.Gem.Id))
            {
                // A finished gem can be reused at a later stage. Reserve the maximum
                // additional copies ever needed together, without reserving it twice.
                int copy = currentQuantity.GetValueOrDefault(group.Key);
                foreach (var need in group.Skip(copy))
                {
                    int index = ++copy;
                    future.TryAdd((group.Key, index), need with
                    {
                        Key = $"future/{group.Key}/{index}",
                        FutureBuild = order == 0 ? null : source.Name,
                        FutureBuildOrder = order
                    });
                }
            }
        }
    }
    internal static BuildProgress AddUpgrades(BuildProgress forecast, IReadOnlyList<GemStock> stock, int level)
    {
        var upgrades = ProposeUpgrades(forecast.Needs.Where(n => n.Stage == NeedStage.Current), stock,
            (uint)Math.Clamp(level, 1, 100));
        return upgrades.Length == 0 ? forecast : forecast with { Needs = [.. forecast.Needs, .. upgrades] };
    }

    internal static GemNeed[] AllGemNeeds(BuildPlan plan, GemCatalog catalog) => AllGemNeeds([plan], catalog);

    internal static GemNeed[] AllGemNeeds(IEnumerable<BuildPlan> stages, GemCatalog catalog)
    {
        var needs = new Dictionary<(string Id, int Copy), GemNeed>();
        List<string> unresolved = [];
        foreach (var stage in stages)
        foreach (uint level in stage.GemChangeLevels().Prepend(1u).Distinct())
        {
            foreach (var group in NeedsAt(stage, catalog, level, NeedStage.Future, unresolved).GroupBy(n => n.Gem.Id))
            {
                // Only overlapping stages require separate copies of the same gem.
                int copy = 0;
                foreach (var need in group)
                {
                    ++copy;
                    needs.TryAdd((group.Key, copy), need with { Key = $"prepare/{group.Key}/{copy}" });
                }
            }
        }
        return needs.Values.ToArray();
    }

    private static List<GemNeed> NeedsAt(BuildPlan plan, GemCatalog catalog, uint level, NeedStage stage, List<string> unresolved)
    {
        var result = new List<GemNeed>();
        var copies = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var skill in plan.Skills.Where(s => s.Levels.Contains(level)))
        {
            var gem = skill.SupportOnly ? null : Resolve(skill.Id, catalog);
            if (!skill.SupportOnly && (gem == null || gem.Kind == GemKind.Support))
            {
                unresolved.Add($"Умение {skill.Id} не найдено в игровом каталоге.");
                continue;
            }
            var id = gem?.Id ?? skill.Id;
            var skillName = gem?.Name ?? skill.Text ?? skill.Id;
            int index = copies.GetValueOrDefault(id) + 1;
            copies[id] = index;
            string key = $"{id}/{index}";
            if (gem is { GrantedByEquipment: false })
                result.Add(new(key, gem, gem.Minimum, stage, level));
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var supports = skill.Supports.Where(s => s.Levels.Contains(level))
                .Select(s => (s.Id, Definition: Resolve(s.Id, catalog))).ToArray();
            foreach (var support in supports)
            {
                var definition = support.Definition;
                if (definition?.Kind != GemKind.Support)
                {
                    unresolved.Add($"Камень поддержки {support.Id} для {skillName} не найден.");
                    continue;
                }
                if (!seen.Add(definition.Id))
                {
                    unresolved.Add($"Камень {definition.Name} указан несколько раз для {skillName}.");
                    continue;
                }
                var otherSupports = supports.Where(s => s.Definition?.Kind == GemKind.Support && s.Definition.Id != definition.Id)
                    .Select(s => s.Definition!.Id).Distinct(StringComparer.Ordinal);
                if (skill.CheckSupportCompatibility && gem != null &&
                    catalog.CanSupport(gem.Id, definition.Id, otherSupports) == false)
                {
                    unresolved.Add($"По данным каталога {definition.Name} несовместим с {gem.Name}.");
                    continue;
                }
                result.Add(new($"{key}/{definition.Id}", definition, definition.Minimum, stage, level, key, skillName));
            }
        }
        return result;
    }

    internal static GemDefinition? Resolve(string id, GemCatalog catalog)
    {
        if (catalog.Gems.TryGetValue(id, out var match)) return match;
        // GGG's planner example and extracted tables use both Gem and Gems.
        // Fall back only if the alternate path exists in the same catalog.
        const string singular = "Metadata/Items/Gem/";
        const string plural = "Metadata/Items/Gems/";
        string? alternate = id.StartsWith(singular, StringComparison.Ordinal) ? plural + id[singular.Length..] :
            id.StartsWith(plural, StringComparison.Ordinal) ? singular + id[plural.Length..] : null;
        return alternate != null && catalog.Gems.TryGetValue(alternate, out match) ? match : null;
    }

    private static GemNeed[] ProposeUpgrades(IEnumerable<GemNeed> current, IReadOnlyList<GemStock> stock, uint level)
    {
        var installed = stock.Where(s => !s.IsBlank && s.Location == GemLocation.Equipped &&
            s.Confidence == StockConfidence.Confirmed && s.Grade.HasValue).ToLookup(s => s.Id);
        List<GemNeed> upgrades = [];
        foreach (var group in current.Where(n => !n.IsSupport && n.Gem.CanEngrave).GroupBy(n => n.Gem.Id))
        {
            var pairs = group.Zip(installed[group.Key].DistinctBy(item => item.Identity).OrderBy(item => item.Identity));
            foreach (var (need, item) in pairs)
                if (item.Grade is int grade && need.Gem.Requirements?.ContainsKey(grade + 1) == true)
                    upgrades.Add(need with { Key = need.Key + "/upgrade", Minimum = grade + 1, Stage = NeedStage.Upgrade, AtLevel = level });
        }
        return upgrades.ToArray();
    }
}
