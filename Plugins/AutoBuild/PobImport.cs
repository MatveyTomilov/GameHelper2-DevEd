using System.Globalization;
using System.IO.Compression;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace AutoBuild;

public sealed record PobSource(string Code, string? Link = null, string? Name = null);

internal sealed record PobStage(string Id, BuildPlan Plan, int? TargetLevel, string[] Notes, bool HasUnresolvedTree)
{
    internal GemLinkGroup[] GemLinks { get; init; } = [];
}

internal sealed record PobBuild(PobSource Source, string Name, PobStage[] Stages, PobStage DefaultStage,
    string? SharedSkillSetId = null)
{
    internal PobStage? SelectStage(int? characterLevel, string? selectedId)
    {
        if (!string.IsNullOrEmpty(selectedId)) return selectedId == SharedSkillSetId ? DefaultStage :
            Stages.FirstOrDefault(stage => stage.Id == selectedId);
        if (characterLevel is not (>= 1 and <= 100)) return null;

        // A snapshot is the tree to work toward until its point budget has been reached.
        PobStage? next = null;
        PobStage? last = null;
        foreach (var stage in Stages)
        {
            if (stage.TargetLevel is not int target) continue;
            if (last == null || target > last.TargetLevel) last = stage;
            if (target >= characterLevel && (next == null || target < next.TargetLevel)) next = stage;
        }
        return next ?? last ?? (Stages.Any(stage => stage.HasUnresolvedTree) ? null : DefaultStage);
    }

    internal static IEnumerable<PobStage> StagesFrom(IReadOnlyList<PobBuild> queue, PobStage? current)
    {
        if (current == null || queue.Count == 0) return [];
        var main = queue[0];
        int index = Array.IndexOf(main.Stages, current);
        if (index < 0) return [];
        // Future manual variants still need their gems reserved, including variants with the same budget.
        var remaining = current.TargetLevel is int target
            ? main.Stages.Where(stage => stage != current && stage.TargetLevel >= target).OrderBy(stage => stage.TargetLevel)
                .Concat(main.Stages.Skip(index + 1).Where(stage => stage.TargetLevel == null)).Prepend(current)
            : main.Stages.Skip(index);
        return remaining.Concat(queue.Skip(1).SelectMany(build => build.Stages));
    }
}

internal static class PobImport
{
    internal const int MaxCodeLength = 2 * 1024 * 1024;
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(20),
        MaxResponseContentBufferSize = MaxCodeLength
    };

    internal static async Task<PobSource> ReadSource(string input, CancellationToken token)
    {
        string value = input.Trim().TrimStart('\ufeff').Trim();
        if (!value.Contains("://", StringComparison.Ordinal)) return new(value);
        var endpoint = DownloadUri(value);
        string code = (await Client.GetStringAsync(endpoint, token).ConfigureAwait(false)).Trim();
        return new(code, value);
    }

    internal static Uri DownloadUri(string input)
    {
        if (!Uri.TryCreate(input, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
            !url.IsDefaultPort || url.UserInfo.Length != 0)
            throw new FormatException("Нужна HTTPS-ссылка на экспорт PoB.");
        var parts = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !Regex.IsMatch(parts[^1], @"\A[A-Za-z0-9_-]{1,128}\z"))
            throw new FormatException("Некорректный идентификатор ссылки PoB.");
        string id = parts[^1];
        string? address = (url.Host.ToLowerInvariant(), parts) switch
        {
            ("maxroll.gg" or "www.maxroll.gg", ["poe2", "pob", _]) => $"https://maxroll.gg/poe2/api/pob/{id}",
            ("pobb.in" or "www.pobb.in", [_]) => $"https://pobb.in/pob/{id}",
            ("poe.ninja" or "poe2.ninja", ["poe2", "pob", _] or ["pob", _]) => $"https://poe.ninja/poe2/pob/raw/{id}",
            ("poe2db.tw", ["pob", _]) => $"https://poe2db.tw/pob/{id}/raw",
            ("pastebin.com" or "www.pastebin.com", [_] or ["raw", _]) => $"https://pastebin.com/raw/{id}",
            _ => null
        };
        return address == null
            ? throw new FormatException("Поддерживаются ссылки Maxroll, pobb.in, poe.ninja, PoE2DB и Pastebin.")
            : new Uri(address);
    }

    internal static PobBuild Parse(PobSource source, GemCatalog catalog)
    {
        string code = source.Code?.Trim().TrimStart('\ufeff').Trim() ?? "";
        if (code.Length == 0 || code.Length > MaxCodeLength)
            throw new FormatException("Код PoB пуст или превышает 2 МБ.");
        string base64 = code.Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight((base64.Length + 3) / 4 * 4, '=');
        using var input = new MemoryStream(Convert.FromBase64String(base64), writable: false);
        using var zip = new ZLibStream(input, CompressionMode.Decompress);
        using var reader = XmlReader.Create(zip, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 8 * 1024 * 1024
        });
        var root = XDocument.Load(reader).Root;
        if (root?.Name != "PathOfBuilding2") throw new FormatException("Ожидался экспорт Path of Building 2.");
        var build = root.Element("Build");
        var skills = root.Element("Skills");
        var treeTab = root.Element("Tree");
        var trees = treeTab?.Elements("Spec").ToArray() ?? [];
        var sets = skills?.Elements("SkillSet").ToArray() ?? [];
        if (sets.Length == 0 && skills?.Elements("Skill").Any() == true) sets = [skills];
        if ((sets.Length == 0 && trees.Length == 0) || sets.Length > 100 || trees.Length > 100)
            throw new FormatException("Код PoB должен содержать дерево или набор умений, до 100 каждого вида.");
        var name = source.Name ?? (string?)build?.Attribute("ascendClassName") ?? (string?)build?.Attribute("className");
        if (string.IsNullOrWhiteSpace(name) || name == "None") name = (string?)build?.Attribute("className") ?? "PoB";
        var activeTree = int.TryParse((string?)treeTab?.Attribute("activeSpec"), NumberStyles.None,
            CultureInfo.InvariantCulture, out var treeIndex) && treeIndex > 0 && treeIndex <= trees.Length
            ? trees[treeIndex - 1] : null;
        if (sets.Length == 0 || sets.Length == 1 && trees.Length > 1)
        {
            var set = sets.FirstOrDefault() ?? new XElement("SkillSet");
            string? sharedId = sets.Length == 1 ? StageId(set, 0) : null;
            var links = GemLinks.Read(set, catalog);
            var treeStages = trees.Select((tree, index) => ReadStage(set, tree, $"{sharedId}/tree-{index + 1}",
                Title(tree, $"Дерево {index + 1}"), catalog, links)).ToArray();
            return new(source with { Code = code }, name, treeStages, treeStages[activeTree == null ? 0 : treeIndex - 1], sharedId);
        }

        var activeId = (string?)skills?.Attribute("activeSkillSet");
        int activeIndex = Array.FindIndex(sets.Select(StageId).ToArray(), id => id == activeId);
        if (activeIndex < 0) activeIndex = 0;
        List<PobStage> stages = [];
        HashSet<XElement> pairedTrees = [];
        HashSet<string> stageIds = new(StringComparer.Ordinal);
        for (int index = 0; index < sets.Length; index++)
        {
            var set = sets[index];
            string id = StageId(set, index);
            if (!stageIds.Add(id)) throw new FormatException("В PoB повторяются идентификаторы наборов умений.");
            var tree = FindTree(set, trees, index == activeIndex ? activeTree : null);
            if (tree != null) pairedTrees.Add(tree);
            stages.Add(ReadStage(set, tree, id, Title(set, $"Набор {index + 1}"), catalog));
        }
        for (int index = 0; index < trees.Length; index++)
        {
            var tree = trees[index];
            if (pairedTrees.Contains(tree)) continue;
            string id = $"/tree-{index + 1}";
            while (!stageIds.Add(id)) id += "/";
            stages.Add(ReadStage(null, tree, id, Title(tree, $"Дерево {index + 1}"), catalog));
        }
        return new(source with { Code = code }, name, stages.ToArray(), stages[activeIndex]);
    }

    private static XElement? FindTree(XElement set, XElement[] trees, XElement? activeTree)
    {
        string title = Title(set);
        var act = Act(title);
        var namedTrees = trees.Where(tree => title.Length != 0 && string.Equals(Title(tree).Replace(" ", ""), title.Replace(" ", ""),
            StringComparison.OrdinalIgnoreCase)).ToArray();
        var actTrees = act != null ? trees.Where(tree => Act(Title(tree)) == act).ToArray() : [];
        return namedTrees.Length == 1 ? namedTrees[0] :
            actTrees.Length == 1 ? actTrees[0] : trees.Length == 1 ? trees[0] : activeTree;
    }

    private static PobStage ReadStage(XElement? set, XElement? tree, string id, string title, GemCatalog catalog,
        GemLinkGroup[]? sharedLinks = null)
    {
        List<string> notes = [];
        if (tree == null) notes.Add("В PoB для набора не найден однозначный вариант дерева.");
        int? targetLevel = null;
        var passives = tree == null ? [] : ReadPassives(tree, catalog, notes, out targetLevel);
        var groups = set?.Elements("Skill").Where(Enabled).ToArray() ?? [];
        if (groups.Length > 256) throw new FormatException("В наборе PoB больше 256 связок.");
        List<BuildSkill> skills = [];
        for (int i = 0; i < groups.Length; i++) ReadGroup(groups[i], i, catalog, skills, notes);
        var plan = new BuildPlan(title, null, null, null, (string?)tree?.Attribute("ascendancyInternalId"),
            passives, skills.ToArray(), []);
        return new(id, plan, targetLevel, notes.ToArray(), tree != null && targetLevel == null)
        {
            GemLinks = sharedLinks ?? GemLinks.Read(set, catalog)
        };
    }

    private static void ReadGroup(XElement group, int index, GemCatalog catalog, List<BuildSkill> skills, List<string> notes)
    {
        bool itemGroup = ((string?)group.Attribute("source"))?.StartsWith("Item:", StringComparison.Ordinal) == true;
        string? itemSkill = null;
        List<GemDefinition> active = [];
        List<BuildSupport> supports = [];
        foreach (var gem in group.Elements("Gem").Where(Enabled))
        {
            string? id = (string?)gem.Attribute("gemId");
            if (string.IsNullOrWhiteSpace(id)) continue; // Item-granted or synthetic skill records can have no gem ID.
            var definition = BuildAnalyzer.Resolve(id, catalog);
            if (definition == null)
            {
                notes.Add($"Камень PoB не найден: {(string?)gem.Attribute("nameSpec") ?? id}.");
                continue;
            }
            if (definition.Kind == GemKind.Support) supports.Add(new(definition.Id, LevelInterval.All, null));
            else if (itemGroup) itemSkill ??= definition.Name;
            else active.Add(definition);
        }

        if (active.Count == 0 && supports.Count > 0)
        {
            string? label = (string?)group.Attribute("label");
            skills.Add(new($"pob/supports/{index}", LevelInterval.All,
                string.IsNullOrWhiteSpace(label) ? itemSkill ?? $"Связка {index + 1}" : label.Trim(),
                supports.ToArray(), SupportOnly: true, CheckSupportCompatibility: false));
        }
        for (int i = 0; i < active.Count; i++)
            skills.Add(new(active[i].Id, LevelInterval.All, null, i == 0 ? supports.ToArray() : [],
                CheckSupportCompatibility: false));
    }

    private static BuildPassive[] ReadPassives(XElement tree, GemCatalog catalog, List<string> notes, out int? targetLevel)
    {
        var first = Nodes((string?)tree.Element("WeaponSet1")?.Attribute("nodes"));
        var second = Nodes((string?)tree.Element("WeaponSet2")?.Attribute("nodes"));
        var nodes = Nodes((string?)tree.Attribute("nodes"));
        var all = nodes.Concat(first).Concat(second).Distinct();
        var attributes = tree.Elements("Overrides").SelectMany(element => element.Elements("AttributeOverride")).ToArray();
        var strength = ReadAttribute("strNodes");
        var dexterity = ReadAttribute("dexNodes");
        var intelligence = ReadAttribute("intNodes");
        bool complete = tree.Attribute("nodes") != null;
        int commonCost = 0, firstCost = 0, secondCost = 0, grantedPoints = 0;
        List<BuildPassive> result = [];
        foreach (int graphId in all)
        {
            if (!catalog.PassivesByGraphId.TryGetValue(graphId, out var node))
            {
                notes.Add($"Узел PoB {graphId} отсутствует в текущем дереве игры.");
                complete = false;
                continue;
            }
            grantedPoints += node.GrantedPassivePoints;
            if (node.IsStart) continue;
            bool inFirst = first.Contains(graphId);
            bool inSecond = second.Contains(graphId);
            if (!node.IsFree && string.IsNullOrEmpty(node.Ascendancy))
            {
                if (inFirst) firstCost++;
                if (inSecond) secondCost++;
                if (!inFirst && !inSecond) commonCost++;
            }
            var attribute = node.IsGenericAttribute ? ReadChoice(graphId) : null;
            if (inFirst) result.Add(new(node.Id, LevelInterval.All, 1, null, graphId, attribute));
            if (inSecond) result.Add(new(node.Id, LevelInterval.All, 2, null, graphId, attribute));
            if (!inFirst && !inSecond) result.Add(new(node.Id, LevelInterval.All, 0, null, graphId, attribute));
        }
        targetLevel = complete ? GemCatalog.EstimateTreeLevel(commonCost + Math.Max(firstCost, secondCost), grantedPoints) : null;
        return result.ToArray();

        HashSet<int> ReadAttribute(string name) => attributes.SelectMany(element => Nodes((string?)element.Attribute(name))).ToHashSet();

        PassiveAttribute? ReadChoice(int graphId) =>
            (strength.Contains(graphId), dexterity.Contains(graphId), intelligence.Contains(graphId)) switch
            {
                (true, false, false) => PassiveAttribute.Strength,
                (false, true, false) => PassiveAttribute.Dexterity,
                (false, false, true) => PassiveAttribute.Intelligence,
                _ => null
            };
    }

    private static HashSet<int> Nodes(string? value)
    {
        HashSet<int> nodes = [];
        foreach (var field in (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out int node) || node < 1)
                throw new FormatException("Неверный идентификатор узла дерева PoB.");
            nodes.Add(node);
        }
        return nodes;
    }

    private static string Title(XElement node, string fallback = "") =>
        ((string?)node.Attribute("title"))?.Trim() is { Length: > 0 } title ? title : fallback;
    private static string StageId(XElement set, int index) => (string?)set.Attribute("id") ?? $"set-{index}";

    private static bool Enabled(XElement node) => (string?)node.Attribute("enabled") != "false";

    private static int? Act(string title) => Regex.Match(title, @"^Act\s*([1-9])\b", RegexOptions.IgnoreCase) is
        { Success: true } match ? match.Groups[1].Value[0] - '0' : null;
}
