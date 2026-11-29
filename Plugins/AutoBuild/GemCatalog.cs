using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AutoBuild;

internal sealed record PassiveDefinition(string Id, string Name, int GraphId, string? Ascendancy,
    bool IsStart, bool IsGenericAttribute, int GrantedPassivePoints, bool IsFree);

internal sealed class GemCatalog
{
    private sealed record ActiveTypes(HashSet<string> Skill, HashSet<string> Minion);
    private sealed record SupportTypes(string[] Allowed, string[] Excluded, string[] Added, string[] AddedToMinion);

    internal const string ClientHash = "DFC10EF7E4E4411DF7418779C5467D804DEF225E80814BE6EE88F96CBD10DCCA";
    internal const string Version = "RePoE 0.5.5.10 / GGG 0.5.5";

    // Campaign rewards from PoB2 601768b, src/Data/QuestRewards.lua, grouped as in Build.lua.
    // PoB considers the interludes (64) before the epilogue (62) in this estimate.
    private static readonly (int Level, int QuestPoints)[] QuestPointMilestones =
        [(1, 0), (12, 4), (28, 8), (44, 12), (51, 16), (64, 22), (62, 24)];

    internal static int EstimateTreeLevel(int paidPoints, int extraPoints)
    {
        int level = 1 + paidPoints - extraPoints;
        foreach (var milestone in QuestPointMilestones)
        {
            if (level <= milestone.Level) break;
            level = Math.Clamp(1 + paidPoints - extraPoints - milestone.QuestPoints, milestone.Level, 100);
        }
        return Math.Clamp(level, 1, 100);
    }

    private const string GameData = "https://repoe-fork.github.io/poe2/";
    private const string PobData = "https://raw.githubusercontent.com/PathOfBuildingCommunity/PathOfBuilding-PoE2/601768bd105869618c3d6581b883e5d7aeec91b2/src/Data/Skills/";
    private const string PassiveData = "https://raw.githubusercontent.com/grindinggear/poe2-skilltree-export/bd87e6512c92b868542eddfb1ba4ea8b6dc2da36/data.json";

    internal IReadOnlyDictionary<string, GemDefinition> Gems { get; }
    internal IReadOnlyDictionary<string, (GemKind Kind, int? Grade, string Name)> Blanks { get; }
    internal IReadOnlyDictionary<string, PassiveDefinition[]> Passives { get; }
    internal IReadOnlyDictionary<int, PassiveDefinition> PassivesByGraphId { get; }
    internal bool SupportRulesRead => supportTypes.Count > 0 && activeTypes.Count > 0;
    private readonly Dictionary<string, ActiveTypes> activeTypes;
    private readonly Dictionary<string, SupportTypes> supportTypes;

    private GemCatalog(Dictionary<string, GemDefinition> gems,
        Dictionary<string, (GemKind, int?, string)> blanks, Dictionary<string, PassiveDefinition[]> passives,
        Dictionary<string, ActiveTypes> activeTypes, Dictionary<string, SupportTypes> supportTypes)
    {
        Gems = gems;
        Blanks = blanks;
        Passives = passives;
        PassivesByGraphId = passives.Values.SelectMany(matches => matches).Where(node => node.GraphId > 0)
            .GroupBy(node => node.GraphId).Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());
        this.activeTypes = activeTypes;
        this.supportTypes = supportTypes;
    }

    internal static async Task<GemCatalog> Load(string cache, CancellationToken token)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = 16 * 1024 * 1024 };
        Task<byte[]> gems = Get("skill_gems.json", GameData + "skill_gems.min.json", "DD8CADAB68EABC4D4B5BB9C7450FB3131D2D9FFE5EA17E795DAF770AC62EC57D");
        Task<byte[]> bases = Get("base_items.json", GameData + "base_items.min.json", "E86A1919950682E4041CB96E599B7F217CC0EA584CD9A817ACC9825D0789EED6");
        Task<byte[]> tree = Get("tree.json", PassiveData, "B52BE9C4F17E4114064255EF1B8C58292E9DB0E395D95AF235A8D3FEF0D44642");
        Task<byte[]?> effects = LoadEffects();
        Task<byte[]>[] tables =
        [
            SkillTable("act_str", "2860CAE594D0C41CC9B77035011677C2BA02C8109ACAE230C516A2B74FA1E674"),
            SkillTable("act_dex", "4DA51913BF22066AF7BE1A7A0CE5D3763ADAE18B5C5E0FF23EF1630DA67762B6"),
            SkillTable("act_int", "DA6CFD70E6E1335E48653B8A2D6574FE45DA98909660CD7582B28DD37B7AE716")
        ];
        await Task.WhenAll(tables.Cast<Task>().Append(gems).Append(bases).Append(tree).Append(effects)).ConfigureAwait(false);
        return Parse(await gems, await bases, await tree, tables.Select(t => System.Text.Encoding.UTF8.GetString(t.Result)), await effects);

        Task<byte[]> SkillTable(string name, string hash) => Get(name + ".lua", PobData + name + ".lua", hash);

        async Task<byte[]?> LoadEffects()
        {
            try
            {
                return await Get("skills.json", GameData + "skills.min.json",
                    "907CF036D82CB23825A4F8D6CEB630528A1126CB9F9A2011F776C8B0595BA3DF").ConfigureAwait(false);
            }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                ex is HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[AutoBuild] Support catalog unavailable: {ex.Message}");
                return null;
            }
        }

        async Task<byte[]> Get(string file, string url, string expectedHash)
        {
            string path = Path.Combine(cache, file);
            if (File.Exists(path) && new FileInfo(path).Length <= 16 * 1024 * 1024)
            {
                byte[] cached = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
                if (Matches(cached, expectedHash)) return cached;
            }
            byte[] data = await client.GetByteArrayAsync(url, token).ConfigureAwait(false);
            if (!Matches(data, expectedHash))
                throw new InvalidDataException($"Source {file} changed. Verify the catalog version.");
            Directory.CreateDirectory(cache);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(temporary, data, token).ConfigureAwait(false);
                File.Move(temporary, path, true);
            }
            finally { File.Delete(temporary); }
            return data;
        }
    }

    private static bool Matches(byte[] data, string hash) => data.Length > 0 && Convert.ToHexString(SHA256.HashData(data)) == hash;

    internal static GemCatalog Parse(byte[] gemData, byte[] baseData, byte[] treeData, IEnumerable<string> skillTables,
        byte[]? effectData = null)
    {
        using var gems = JsonDocument.Parse(gemData);
        using var bases = JsonDocument.Parse(baseData);
        using var tree = JsonDocument.Parse(treeData);
        using var effects = effectData == null ? null : JsonDocument.Parse(effectData);
        Dictionary<string, ActiveTypes> activeTypes = new(StringComparer.Ordinal);
        Dictionary<string, SupportTypes> supportTypes = new(StringComparer.Ordinal);
        Dictionary<string, Dictionary<int, int>> levels = new(StringComparer.Ordinal);
        foreach (var table in skillTables)
        {
            string? skill = null;
            bool insideLevels = false;
            using var lines = new StringReader(table);
            while (lines.ReadLine() is { } line)
            {
                if (line.StartsWith("skills[\"", StringComparison.Ordinal))
                {
                    var end = line.IndexOf("\"]", 8, StringComparison.Ordinal);
                    skill = end >= 0 ? line[8..end] : null;
                    insideLevels = false;
                }
                if (skill == null) continue;
                if (line.StartsWith("\tlevels = {", StringComparison.Ordinal)) insideLevels = true;
                if (line.StartsWith("\t},", StringComparison.Ordinal)) insideLevels = false;
                if (!insideLevels || !line.Contains("levelRequirement", StringComparison.Ordinal)) continue;
                var match = Regex.Match(line, @"^\s*\[(\d+)\]\s*=\s*\{[^{}]*?\blevelRequirement\s*=\s*(\d+)");
                if (!match.Success) continue;
                if (!levels.TryGetValue(skill, out var indexed)) levels.Add(skill, indexed = []);
                indexed[int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)] =
                    int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            }
        }

        var equipmentSkills = bases.RootElement.EnumerateObject()
            .SelectMany(row => Strings(row.Value, "skills_granted"))
            .ToHashSet(StringComparer.Ordinal);
        Dictionary<string, GemDefinition> definitions = new(StringComparer.Ordinal);
        foreach (var row in gems.RootElement.EnumerateObject())
        {
            var value = row.Value;
            var type = Text(value, "gem_type");
            if (type is not ("active" or "spirit" or "support")) continue;
            var id = row.Name;
            var name = value.TryGetProperty("base_item", out var info) ? Text(info, "display_name") ?? id : id;
            var tags = Strings(value, "tags").ToHashSet(StringComparer.Ordinal);
            // RePoE uses "spirit" for Meta Skill Gems, including non-persistent
            // skills such as Spell Totem. Persistence determines the blank kind.
            var kind = type == "support" ? GemKind.Support : tags.Contains("persistent") ? GemKind.Spirit : GemKind.Skill;
            var minimum = Int(value, "crafting_level");
            bool runic = bases.RootElement.TryGetProperty(id, out var baseItem) &&
                Strings(baseItem, "tags").Contains("runeforged", StringComparer.Ordinal);
            var canEngrave = !runic && minimum > 0 && Strings(value, "crafting_types").Any() &&
                !(value.TryGetProperty("is_lineage", out var lineage) && lineage.ValueKind == JsonValueKind.True);
            var grantedByEquipment = kind != GemKind.Support && !canEngrave && equipmentSkills.Contains(id);
            Dictionary<int, GemRequirements>? requirements = null;
            var granted = Strings(value, "grants_skills").ToArray();
            string? effect = granted.FirstOrDefault();
            if (granted is [var singleEffect] && effects != null && effects.RootElement.TryGetProperty(singleEffect, out var effectRow))
            {
                if (kind == GemKind.Support && effectRow.TryGetProperty("support_gem", out var support))
                    supportTypes[id] = new(Strings(support, "allowed_types").ToArray(), Strings(support, "excluded_types").ToArray(),
                        Strings(support, "added_types").ToArray(), Strings(support, "added_minion_types").ToArray());
                else if (effectRow.TryGetProperty("active_skill", out var active) && active.TryGetProperty("types", out _))
                    activeTypes[id] = new(Strings(active, "types").ToHashSet(StringComparer.Ordinal),
                        Strings(active, "minion_types").ToHashSet(StringComparer.Ordinal));
            }
            if (kind != GemKind.Support && effect != null && levels.TryGetValue(effect, out var rows) &&
                value.TryGetProperty("requirement_weights", out var weights))
            {
                int dex = Int(weights, "dexterity");
                int intel = Int(weights, "intelligence");
                int str = weights.TryGetProperty("strength", out _) ? Int(weights, "strength") : 100 - dex - intel;
                requirements = rows.ToDictionary(level => level.Key, level =>
                    new GemRequirements(level.Value, AttributeRequirement(level.Value, str),
                        AttributeRequirement(level.Value, dex), AttributeRequirement(level.Value, intel)));
            }
            definitions.Add(id, new(id, name, kind, Math.Max(minimum, 1), canEngrave, requirements,
                Strings(value, "recommended_supports").ToHashSet(StringComparer.Ordinal), grantedByEquipment, runic));
        }

        Dictionary<string, (GemKind, int?, string)> blanks = new(StringComparer.Ordinal);
        foreach (var row in bases.RootElement.EnumerateObject())
        {
            var kind = Text(row.Value, "item_class") switch
            {
                "UncutSkillGemStackable" or "UncutSkillGem_OLD" => (GemKind?)GemKind.Skill,
                "UncutReservationGemStackable" or "UncutReservationGem_OLD" => GemKind.Spirit,
                "UncutSupportGemStackable" or "UncutSupportGem_OLD" => GemKind.Support,
                _ => null
            };
            if (kind == null) continue;
            string name = Text(row.Value, "name") ?? row.Name;
            var suffix = Regex.Match(name, @"\(Level (\d+)\)$");
            int? grade = suffix.Success ? int.Parse(suffix.Groups[1].Value, CultureInfo.InvariantCulture) : null;
            blanks.Add(row.Name, (kind.Value, grade, name));
        }

        var passives = tree.RootElement.GetProperty("nodes").EnumerateObject()
            .Where(n => n.Value.ValueKind == JsonValueKind.Object && Text(n.Value, "id") != null)
            .Select(n => new PassiveDefinition(Text(n.Value, "id")!, Text(n.Value, "name") ?? n.Name,
                Int(n.Value, "skill"), Text(n.Value, "ascendancyId"),
                n.Value.TryGetProperty("isAscendancyStart", out var ascendancyStart) && ascendancyStart.ValueKind == JsonValueKind.True ||
                n.Value.TryGetProperty("isClassStartIndex", out _) || n.Value.TryGetProperty("classStartIndex", out _),
                n.Value.TryGetProperty("isGenericAttribute", out var attribute) && attribute.ValueKind == JsonValueKind.True,
                Int(n.Value, "grantedPassivePoints"),
                n.Value.TryGetProperty("isFree", out var free) && free.ValueKind == JsonValueKind.True))
            .GroupBy(n => n.Id, StringComparer.Ordinal)
            .ToDictionary(n => n.Key, n => n.ToArray(), StringComparer.Ordinal);
        return new(definitions, blanks, passives, activeTypes, supportTypes);
    }

    // Base compatibility from GrantedEffects. Socket count, colour capacity and
    // other game-context constraints still need independent live evidence.
    internal bool? CanSupport(string skill, string support, IEnumerable<string> otherSupports)
    {
        if (!activeTypes.TryGetValue(skill, out var active) || !supportTypes.TryGetValue(support, out var rule))
            return null;
        var skillTypes = new HashSet<string>(active.Skill, StringComparer.Ordinal);
        var minionTypes = new HashSet<string>(active.Minion, StringComparer.Ordinal);
        foreach (var id in otherSupports)
        {
            if (!supportTypes.TryGetValue(id, out var modifier)) return null;
            // A type-changing support can be conditional or depend on another
            // support. Its effective types must come from the runtime.
            if (modifier.Added.Length != 0 || modifier.AddedToMinion.Length != 0) return null;
        }
        bool? excluded = MatchTypes(rule.Excluded, skillTypes, null);
        bool? allowed = rule.Allowed.Length == 0 ? true : MatchTypes(rule.Allowed, skillTypes, minionTypes);
        return excluded == true ? false : excluded == false ? allowed : null;
    }

    // GrantedEffects use postfix operators. Uncombined terms are alternatives.
    private static bool? MatchTypes(string[] expression, HashSet<string> skill, HashSet<string>? minion)
    {
        var stack = new Stack<bool>();
        foreach (var token in expression)
        {
            if (token == "NOT")
            {
                if (!stack.TryPop(out bool input)) return null;
                stack.Push(!input);
            }
            else if (token is "AND" or "OR")
            {
                if (!stack.TryPop(out bool right) || !stack.TryPop(out bool left)) return null;
                stack.Push(token == "AND" ? left && right : left || right);
            }
            else
            {
                stack.Push(skill.Contains(token) || minion?.Contains(token) == true);
            }
        }
        return stack.Contains(true);
    }

    private static string? Text(JsonElement value, string key) => value.TryGetProperty(key, out var node) &&
        node.ValueKind == JsonValueKind.String ? node.GetString() : null;

    private static int Int(JsonElement value, string key) => value.TryGetProperty(key, out var node) &&
        node.ValueKind == JsonValueKind.Number && node.TryGetInt32(out int n) ? n : 0;

    private static IEnumerable<string> Strings(JsonElement value, string key) => value.TryGetProperty(key, out var node) &&
        node.ValueKind == JsonValueKind.Array ? node.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.String)
            .Select(n => n.GetString()!) : [];

    // Path of Building PoE2 CalcTools.lua, getGemStatRequirement, pinned above.
    private static int AttributeRequirement(int level, int weight)
    {
        if (weight <= 0) return 0;
        int required = (int)Math.Floor((5 + (level - 3) * 1.7) * Math.Pow(weight / 100.0, 0.9) + 0.5) + 4;
        return required < 8 ? 0 : required;
    }
}
