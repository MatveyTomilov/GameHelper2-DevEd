namespace AutoBuild;

internal enum GemKind { Skill, Spirit, Support }
internal enum GemLocation { Equipped, Inventory, Stash }
internal enum NeedStage { Current, Future, Upgrade }
internal enum StockConfidence { Confirmed, Partial, LastKnown, Stale }

internal readonly record struct CharacterStats(int Level, int? Strength = null, int? Dexterity = null, int? Intelligence = null)
{
    private static readonly string[] Names = ["Strength", "Dexterity", "Intelligence"];

    internal static CharacterStats FromAttributeRows(int level, IEnumerable<string[]> rows)
    {
        var values = Names.ToDictionary(name => name, _ => new HashSet<int>(), StringComparer.Ordinal);
        foreach (var row in rows)
            foreach (string name in Names)
            {
                foreach (var label in row.Where(text => text.StartsWith(name + ":", StringComparison.Ordinal)))
                    if (ParseValue(label[(name.Length + 1)..]) is int value) values[name].Add(value);
                if (row.Length == 2 && (row[0] == name || row[0] == name + ":") && ParseValue(row[1]) is int adjacent)
                    values[name].Add(adjacent);
            }
        return values.Values.All(set => set.Count == 1)
            ? new(level, values["Strength"].Single(), values["Dexterity"].Single(), values["Intelligence"].Single())
            : new(level);
    }

    private static int? ParseValue(string value) => int.TryParse(value.Trim(),
        System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int result) &&
        result is >= 0 and <= 100_000 ? result : null;
}
internal readonly record struct GemRequirements(int Level, int Strength, int Dexterity, int Intelligence)
{
    internal bool? CanUse(CharacterStats character)
    {
        if (character.Level < Level || character.Strength < Strength || character.Dexterity < Dexterity ||
            character.Intelligence < Intelligence) return false;
        return (Strength == 0 || character.Strength.HasValue) && (Dexterity == 0 || character.Dexterity.HasValue) &&
            (Intelligence == 0 || character.Intelligence.HasValue) ? true : null;
    }
}

internal sealed record GemDefinition(string Id, string Name, GemKind Kind, int Minimum, bool CanEngrave,
    IReadOnlyDictionary<int, GemRequirements>? Requirements = null, IReadOnlySet<string>? RecommendedSupports = null,
    bool GrantedByEquipment = false, bool Runic = false);
internal sealed record GemNeed(string Key, GemDefinition Gem, int Minimum, NeedStage Stage, uint AtLevel,
    string? SkillKey = null, string? SkillName = null, string? FutureBuild = null, int FutureBuildOrder = 0)
{
    internal bool IsSupport => SkillKey != null;
}

internal sealed record GemStock(string Identity, GemKind Kind, string? Id, string Name, int? Grade, int Quantity,
    GemLocation Location, string Container, StockConfidence Confidence, string? InstalledFor = null)
{
    internal bool IsBlank => Id == null;
}

internal sealed record GemAssignment(GemNeed Need, GemStock? Stock, string? Reason);

internal readonly record struct GemCounter(GemKind Kind, int Minimum, int Available, int Required, string? ItemName = null,
    bool Runic = false);

internal sealed class GemStashSnapshot(GemStock[] items, DateTimeOffset observedAt, bool complete, IEnumerable<GemStock> live)
{
    private readonly GemStock[] witness = Fingerprint(live);
    private bool detachedWithoutProof;

    internal GemStock[] Items { get; } = items;
    internal DateTimeOffset ObservedAt { get; } = observedAt;
    internal bool WasComplete { get; } = complete;

    internal StockConfidence ClosedConfidence(IEnumerable<GemStock> current, bool liveConfirmed)
    {
        // An inventory move can recreate an item's entity address or merge
        // stacks. Invalidate on any discrepant observation while detached.
        detachedWithoutProof |= !liveConfirmed || !witness.SequenceEqual(Fingerprint(current));
        return detachedWithoutProof ? StockConfidence.Stale : StockConfidence.LastKnown;
    }

    private static GemStock[] Fingerprint(IEnumerable<GemStock> stock) => stock
        .Where(item => item.Location != GemLocation.Stash)
        .OrderBy(item => item.Identity, StringComparer.Ordinal).ToArray();
}

internal static class GemPlanner
{
    internal static HashSet<string> UnusedEquippedGems(GemNeed[] remaining, IEnumerable<GemStock> stock)
    {
        if (remaining.Length == 0) return [];
        var equipped = stock.Where(item => item.Location == GemLocation.Equipped &&
            item.Confidence == StockConfidence.Confirmed && !item.IsBlank).ToArray();
        var wantedSkills = remaining.Where(need => !need.IsSupport).Select(need => need.Gem.Id)
            .ToHashSet(StringComparer.Ordinal);
        var wantedSupports = remaining.Where(need => need.IsSupport).ToLookup(need => need.Gem.Id, StringComparer.Ordinal);
        return equipped.Where(item => item.Kind != GemKind.Support
                ? !wantedSkills.Contains(item.Id!)
                : item.InstalledFor is { } owner && !wantedSupports[item.Id!].Any(need =>
                    SameSkill(need.SkillKey!, owner) || need.SkillKey!.StartsWith("pob/supports/", StringComparison.Ordinal)))
            .Select(item => item.Identity).ToHashSet(StringComparer.Ordinal);
    }

    // PoB link keys and installed owner keys append a copy number to the base ID.
    private static bool SameSkill(string first, string second)
    {
        int firstCopy = first.LastIndexOf('/');
        int secondCopy = second.LastIndexOf('/');
        return firstCopy > 0 && secondCopy > 0 &&
            first.AsSpan(0, firstCopy).SequenceEqual(second.AsSpan(0, secondCopy));
    }

    internal static GemCounter[][] CountBuildGems(IReadOnlyList<GemNeed[]> builds, IEnumerable<GemStock> stock, bool economy)
    {
        var ordered = builds.SelectMany((needs, index) => needs.Select(need => need with
            { Stage = NeedStage.Future, FutureBuildOrder = index }))
            .OrderBy(need => need.FutureBuildOrder).ThenByDescending(need => need.Minimum)
            .ThenBy(need => need.AtLevel).ThenBy(need => need.Key, StringComparer.Ordinal).ToArray();
        var assigned = AssignOrdered(ordered, stock, default, economy).ToLookup(assignment => assignment.Need.FutureBuildOrder);
        return builds.Select((_, index) => CountGems(assigned[index])).ToArray();
    }

    internal static GemCounter[][] CountMissingStageGems(IReadOnlyList<GemNeed[]> stages, IEnumerable<GemStock> stock, bool economy)
    {
        var collected = stock.Where(item => !item.IsBlank && item.Confidence == StockConfidence.Confirmed).ToArray();
        // Stages describe successive setups. A gem can cover several stages, while two
        // links in the same stage still require separate physical copies.
        return stages.Select(needs => CountGems(Assign(needs, collected, default, reserveFuture: true, economy))
            .Where(counter => counter.Available < counter.Required).ToArray()).ToArray();
    }

    private static GemCounter[] CountGems(IEnumerable<GemAssignment> assignments) => assignments
        .GroupBy(assignment => (assignment.Need.Gem.Kind, assignment.Need.Minimum,
            ItemId: assignment.Need.Gem.CanEngrave ? null : assignment.Need.Gem.Id, assignment.Need.Gem.Runic))
        .OrderBy(group => group.Key.Runic)
        .ThenBy(group => group.Key.Kind != GemKind.Support)
        .ThenBy(group => group.Key.Kind)
        .ThenBy(group => group.Key.ItemId != null)
        .ThenBy(group => group.Key.Minimum)
        .Select(group => new GemCounter(group.Key.Kind, group.Key.Minimum,
            group.Count(assignment => assignment.Stock != null), group.Count(),
            group.Key.ItemId == null ? null : group.First().Need.Gem.Name, group.Key.Runic))
        .ToArray();

    internal static IReadOnlyList<GemAssignment> Assign(IEnumerable<GemNeed> needs, IEnumerable<GemStock> items,
        CharacterStats character, bool reserveFuture, bool economy)
    {
        var ordered = needs.OrderBy(n => Priority(n.Stage, reserveFuture)).ThenByDescending(n => n.Minimum)
            .ThenBy(n => n.FutureBuildOrder).ThenBy(n => n.AtLevel).ThenBy(n => n.Key, StringComparer.Ordinal).ToArray();
        return AssignOrdered(ordered, items, character, economy);
    }

    private static IReadOnlyList<GemAssignment> AssignOrdered(GemNeed[] ordered, IEnumerable<GemStock> items,
        CharacterStats character, bool economy)
    {
        if (ordered.Length > 2048) throw new FormatException("В билде больше 2048 одновременных требований.");
        if (ordered.Length == 0) return [];

        // A physical identity is usable at most once, even if several containers exposed it.
        // Keep the strongest observation. Conflicting equally fresh reads are not actionable.
        var relevant = ordered.Select(n => n.Gem.Id).ToHashSet(StringComparer.Ordinal);
        var kinds = ordered.Select(n => n.Gem.Kind).ToHashSet();
        var stock = items.Where(i => i.Confidence != StockConfidence.Stale && i.Quantity > 0 &&
                (i.Id == null ? kinds.Contains(i.Kind) : relevant.Contains(i.Id)))
            .GroupBy(i => i.Identity, StringComparer.Ordinal)
            .SelectMany(group =>
            {
                var freshest = group.Min(i => i.Confidence);
                var observations = group.Where(i => i.Confidence == freshest).Distinct().ToArray();
                return observations.Length == 1 ? observations : [];
            })
            .OrderBy(StockPriority)
            .ThenBy(i => i.Confidence)
            .ThenBy(i => i.Grade == null)
            .ThenBy(i => economy ? i.Grade : -i.Grade)
            .ThenBy(i => i.Identity, StringComparer.Ordinal)
            .SelectMany(i => Enumerable.Repeat(i, Math.Min(i.Quantity, ordered.Length))).ToArray();
        var tiers = stock.Select(StockPriority).ToArray();
        var candidates = ordered.Select(n => Enumerable.Range(0, stock.Length)
            .Where(i => Compatible(n, stock[i], character)).ToArray()).ToArray();
        var owners = Enumerable.Repeat(-1, stock.Length).ToArray();
        var supplies = Enumerable.Repeat(-1, ordered.Length).ToArray();
        for (int i = 0; i < ordered.Length; i++)
            for (int tier = 0; tier <= 4; tier++)
                if (TryAssign(i, new bool[stock.Length], candidates, owners, supplies, tiers, tier)) break;

        return ordered.Select((need, index) =>
        {
            if (supplies[index] >= 0) return new GemAssignment(need, stock[supplies[index]], null);
            string? reason = null;
            if (need.Stage == NeedStage.Current && need.Gem.Requirements?.TryGetValue(need.Minimum, out var minimum) == true &&
                minimum.CanUse(character) == false) reason = "Не хватает уровня или характеристик персонажа.";
            else if (!need.Gem.CanEngrave) reason = "Этот камень нельзя получить огранкой.";
            else if (stock.Any(s => s.Kind == need.Gem.Kind && s.Grade == null && (s.IsBlank || s.Id == need.Gem.Id)))
                reason = "В запасе есть камни с неподтверждённым уровнем или рангом.";
            return new GemAssignment(need, null, reason);
        }).ToArray();
    }

    private static int Priority(NeedStage stage, bool reserveFuture) => stage == NeedStage.Current ? 0 :
        (stage == NeedStage.Future) == reserveFuture ? 1 : 2;

    private static int StockPriority(GemStock item) => item.IsBlank ? (item.Confidence == StockConfidence.LastKnown ? 4 : 3) :
        (int)item.Location;

    private static bool Compatible(GemNeed need, GemStock item, CharacterStats character)
    {
        if (need.Gem.Kind != item.Kind) return false;
        if (need.Stage == NeedStage.Upgrade && !item.IsBlank) return false;
        // A matching finished base type covers the basic build need. Its exact
        // level is still unknown and cannot be used to approve an upgrade.
        int? grade = item.Grade ?? (!item.IsBlank && need.Minimum == need.Gem.Minimum ? need.Minimum : null);
        if (grade == null || grade < need.Minimum) return false;
        if (item.IsBlank && !need.Gem.CanEngrave) return false;
        if (!item.IsBlank && item.Id != need.Gem.Id) return false;
        if (need.Stage == NeedStage.Current && item.Location == GemLocation.Equipped &&
            need.IsSupport && item.InstalledFor != need.SkillKey) return false;
        if (need.Stage is NeedStage.Current or NeedStage.Upgrade &&
            need.Gem.Requirements?.TryGetValue(item.IsBlank && need.Gem.Kind == GemKind.Support ? need.Minimum : grade.Value,
                out var requirements) == true && requirements.CanUse(character) == false) return false;
        return true;
    }

    private static bool TryAssign(int demand, bool[] visited, int[][] candidates, int[] owners, int[] supplies,
        int[] tiers, int maxTier)
    {
        // Keep an already satisfactory assignment when a free alternative exists.
        foreach (int i in candidates[demand])
        {
            if (tiers[i] > maxTier || visited[i] || owners[i] >= 0) continue;
            owners[i] = demand;
            supplies[demand] = i;
            return true;
        }
        foreach (int i in candidates[demand])
        {
            if (tiers[i] > maxTier || visited[i]) continue;
            visited[i] = true;
            if (!TryAssign(owners[i], visited, candidates, owners, supplies, tiers, maxTier)) continue;
            owners[i] = demand;
            supplies[demand] = i;
            return true;
        }
        return false;
    }
}
