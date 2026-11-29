using System.Text;
using System.IO.Compression;
using AutoBuild;

var checks = 0;
GemLinksChecks.Run(Check);
var character = new CharacterStats(50, 100, 100, 100);
var ordinary = new GemDefinition("earthquake", "Earthquake", GemKind.Skill, 1, true);
var support = new GemDefinition("support", "Support", GemKind.Support, 2, true);
var spirit = new GemDefinition("spirit", "Spirit", GemKind.Spirit, 4, true);

GemNeed Need(string id, int grade, NeedStage stage = NeedStage.Current, GemDefinition? gem = null, string? skillKey = null)
    => new(id, gem ?? ordinary, grade, stage, 10, skillKey);
GemStock Blank(string id, int grade, GemKind kind = GemKind.Skill, int quantity = 1,
    StockConfidence confidence = StockConfidence.Confirmed)
    => new(id, kind, null, "Blank", grade, quantity, GemLocation.Inventory, "Backpack", confidence);
GemStock Ready(string id, GemLocation location, int? grade, GemDefinition? gem = null, string? installedFor = null)
    => new(id, (gem ?? ordinary).Kind, (gem ?? ordinary).Id, (gem ?? ordinary).Name, grade, 1, location, "Gem box",
        StockConfidence.Confirmed, installedFor);
IReadOnlyList<GemAssignment> Assign(GemNeed[] needs, GemStock[] stock, CharacterStats? stats = null, bool reserve = true)
    => GemPlanner.Assign(needs, stock, stats ?? character, reserve, true);
void Check(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException(name);
    checks++;
}
void Invalid(string json)
{
    try { BuildFile.Parse(json); }
    catch (FormatException) { checks++; return; }
    throw new InvalidOperationException("Malformed build was accepted");
}

GemNeed[] example = [Need("A", 8), Need("B", 5), Need("C", 3), Need("D", 3)];
var exampleResult = Assign(example, [Blank("8", 8), Blank("6", 6), Blank("3", 3)]);
Check(exampleResult.Where(x => x.Stock == null).Select(x => x.Need.Minimum).SequenceEqual([3]), "global grading example");
Check(Assign(example, [Blank("8", 8)])[0].Stock?.Identity == "8", "scarce high gem assigned to high need");
Check(Assign([Need("1", 1)], [Blank("large", 10), Blank("small", 1)])[0].Stock?.Identity == "small", "economy mode");
Check(Assign([Need("1", 1)], [Blank("b", 1), Ready("s", GemLocation.Stash, 1), Ready("i", GemLocation.Inventory, 1),
    Ready("e", GemLocation.Equipped, 1)])[0].Stock?.Identity == "e", "equipped before all other sources");
Check(Assign([Need("1", 1)], [Blank("b", 1), Ready("s", GemLocation.Stash, 1), Ready("i", GemLocation.Inventory, 2)])
    [0].Stock?.Identity == "i", "inventory before stash and blanks");
Check(Assign([Need("1", 1)], [Blank("b", 1), Ready("s", GemLocation.Stash, 1)])[0].Stock?.Identity == "s", "stash before blank");
Check(Assign([Need("1", 1), Need("2", 1)], [Blank("same", 1), Blank("same", 1)]).Count(x => x.Stock != null) == 1,
    "duplicate physical item counted once");
Check(Assign([Need("1", 1), Need("2", 1)], [Blank("stack", 1, quantity: 2)]).All(x => x.Stock != null),
    "two confirmed gems on the same stack count twice");
Check(Assign([Need("1", 1)], [Blank("conflict", 1), Blank("conflict", 2)])[0].Stock == null, "conflicting snapshot discarded");
Check(Assign([Need("1", 1)], [Blank("stale", 1, confidence: StockConfidence.Stale)])[0].Stock == null, "stale stock not used");
Check(Assign([Need("1", 1)], [Blank("partial", 1, confidence: StockConfidence.Partial)])[0].Stock != null,
    "positive item observation from incomplete tab remains available");
var backpackWitness = Ready("backpack-a", GemLocation.Inventory, 1);
var stashWitness = Ready("stash-a", GemLocation.Stash, 1);
var snapshot = new GemStashSnapshot([stashWitness], DateTimeOffset.UtcNow, complete: true, [backpackWitness]);
Check(snapshot.WasComplete && snapshot.ClosedConfidence([backpackWitness], true) == StockConfidence.LastKnown,
    "closing the tab preserves a last-known snapshot");
Check(Assign([Need("1", 1)], [stashWitness with { Confidence = StockConfidence.LastKnown }]).Single().Stock?.Identity == "stash-a",
    "stable last-known stash can participate in the estimate");
Check(Assign([Need("1", 1)], [Blank("previous-blank", 1, confidence: StockConfidence.LastKnown)]).Single().Stock != null,
    "stable last-known blank is usable in the forecast");
var arrived = stashWitness with { Location = GemLocation.Inventory, Identity = "new-item-address" };
Check(snapshot.ClosedConfidence([backpackWitness, arrived], true) == StockConfidence.Stale &&
    Assign([Need("1", 1), Need("2", 1)], [arrived, stashWitness with { Confidence = StockConfidence.Stale }])
        .Count(a => a.Stock != null) == 1, "stash withdrawal cannot count the original and relinked gem");
Check(snapshot.ClosedConfidence([backpackWitness], true) == StockConfidence.Stale,
    "returning to old backpack fingerprint does not revalidate stale stash");
Check(Assign([Need("1", 1)], [Blank("previous-blank", 1, confidence: StockConfidence.LastKnown), Blank("current-blank", 2)])
    .Single().Stock?.Identity == "current-blank", "confirmed blank precedes the stale-side estimate");
Check(CharacterStats.FromAttributeRows(4, [["Strength:", "11"], ["Dexterity: 8"], ["Intelligence", "12"]]) ==
    new CharacterStats(4, 11, 8, 12), "character-sheet rows parse labels and displayed numbers");
Check(CharacterStats.FromAttributeRows(3, [["Strength: 11"], ["Strength: 9"], ["Dexterity: 8"], ["Intelligence: 12"]]) ==
    new CharacterStats(3), "conflicting character sheets never attest an attribute");
Check(CharacterStats.FromAttributeRows(3, [["Strength: 11"], ["Dexterity: 8"]]) == new CharacterStats(3),
    "partial attribute display is not mixed with another source");
Check(Assign([Need("skill", 1), Need("spirit", 4, gem: spirit), Need("support", 2, gem: support)],
    [Blank("only-skill", 9)]).Count(x => x.Stock != null) == 1, "types of uncut gems cannot substitute one another");
Check(Assign([Need("support", 2, gem: support)], [Blank("too-low", 1, GemKind.Support)])[0].Stock == null,
    "support uses engraving rank");
Check(Assign([Need("support", 2, gem: support, skillKey: "target")],
    [Ready("already", GemLocation.Equipped, 2, support, "other")])[0].Stock == null, "installed support has an owner");

var restricted = ordinary with { Requirements = new Dictionary<int, GemRequirements> {
    [1] = new(1, 0, 0, 0), [3] = new(5, 30, 0, 0), [8] = new(22, 70, 0, 0)
} };
Check(Assign([Need("restricted", 3, gem: restricted)], [Blank("candidate", 3)], new(7, 24)).Single().Reason != null,
    "attribute deficit distinguishes unusable from missing");
Check(Assign([Need("restricted", 1, gem: restricted)], [Blank("overlevel", 8)], new(15, 60)).Single().Stock == null,
    "high level blank cannot produce usable exact-level result");
Check(Assign([Need("minimum", 1)], [Ready("unknown-level", GemLocation.Equipped, null)]).Single().Stock != null,
    "known base matches minimum while exact gem level stays unknown");
Check(Assign([Need("upgrade", 3, NeedStage.Upgrade)], [Ready("unknown-level", GemLocation.Equipped, null)]).Single().Stock == null,
    "unknown gem level does not approve upgrade");
GemNeed[] staged = [Need("now", 1), Need("future", 4, NeedStage.Future), Need("upgrade", 4, NeedStage.Upgrade)];
GemStock[] two = [Blank("low", 1), Blank("high", 4)];
Check(Assign(staged, two).Single(a => a.Need.Stage == NeedStage.Future).Stock?.Identity == "high", "future before optional upgrade");
Check(Assign(staged, two, reserve: false).Single(a => a.Need.Stage == NeedStage.Upgrade).Stock?.Identity == "high",
    "future reserve can be lowered but never preempts current needs");

var supportOne = support with { Id = "rank-one", Minimum = 1 };
var nonEngravable = support with { Id = "no-blank", Name = "Drop-only Support", CanEngrave = false };
var counters = GemPlanner.CountBuildGems(
    [
        [Need("one", 1, gem: supportOne), Need("skill", 7), Need("second-skill", 7), Need("spirit", 7, gem: spirit)],
        [Need("three", 3, gem: support), Need("second-build-skill", 7), Need("drop-only", 2, gem: nonEngravable)]
    ],
    [Blank("one-support", 3, GemKind.Support), Ready("finished", GemLocation.Equipped, 7)], economy: true);
Check(counters[0].SequenceEqual([
    new GemCounter(GemKind.Support, 1, 1, 1), new GemCounter(GemKind.Skill, 7, 1, 2), new GemCounter(GemKind.Spirit, 7, 0, 1)
]), "first build receives applicable stock before higher ranks in later builds");
Check(counters[1].SequenceEqual([
    new GemCounter(GemKind.Support, 3, 0, 1), new GemCounter(GemKind.Support, 2, 0, 1, "Drop-only Support"),
    new GemCounter(GemKind.Skill, 7, 0, 1)
]), "second build counts the full demand without reusing stock assigned to the first");
var withExtra = GemPlanner.CountBuildGems(
    [[Need("one", 1, gem: supportOne)], [Need("three", 3, gem: support)]],
    [Blank("rank-three", 3, GemKind.Support), Blank("rank-one", 1, GemKind.Support)], economy: true);
Check(withExtra.All(build => build.Single().Available == 1), "spare gems fill later builds after the first is covered");

GemNeed[][] trackerStages = [[Need("first", 7, NeedStage.Future)], [Need("next", 7, NeedStage.Future)]];
var collectedGem = Ready("ready-once", GemLocation.Equipped, 7);
GemCounter[][] Missing(params GemStock[] stock) => GemPlanner.CountMissingStageGems(trackerStages, stock, economy: true);
Check(Missing(collectedGem).All(stage => stage.Length == 0),
    "an exact finished gem hides its row across successive stages");
Check(Missing().All(stage => stage is [{ Available: 0, Required: 1 }]) &&
    Missing(Blank("uncut", 7), Ready("wrong", GemLocation.Inventory, 8, ordinary with { Id = "wrong-gem" }),
        Ready("underlevel", GemLocation.Inventory, 6)).All(stage => stage is [{ Available: 0, Required: 1 }]),
    "a lost, uncut, different or below-level gem leaves the missing row visible");
Check(Missing(collectedGem with { Confidence = StockConfidence.LastKnown }).All(stage => stage.Length == 1) &&
    Missing(collectedGem with { Location = GemLocation.Stash }).All(stage => stage.Length == 0),
    "only confirmed finished stock can hide the row");
Check(GemPlanner.CountMissingStageGems([[Need("first", 7, NeedStage.Future), Need("second", 7, NeedStage.Future)]],
    [collectedGem, collectedGem], economy: true)[0] is [{ Available: 1, Required: 2 }],
    "a group stays visible when only one physical copy covers two links in the same stage");

var futureSkill = ordinary with { Id = "future-skill", Minimum = 8 };
var offPlan = ordinary with { Id = "off-plan" };
var marked = GemPlanner.UnusedEquippedGems(
    [Need("current", 1, NeedStage.Future), Need("next", 8, NeedStage.Future, futureSkill),
        Need("support", 1, NeedStage.Future, supportOne, "future-skill/1"),
        Need("unknown-host", 2, NeedStage.Future, support, "pob/supports/2/1")],
    [Ready("current", GemLocation.Equipped, 4), Ready("future", GemLocation.Equipped, 5, futureSkill),
        Ready("unrelated", GemLocation.Equipped, 3, offPlan),
        Ready("valid-link", GemLocation.Equipped, 1, supportOne, "future-skill/2"),
        Ready("wrong-link", GemLocation.Equipped, 1, supportOne, "earthquake/1"),
        Ready("unclear-link", GemLocation.Equipped, 2, support, "earthquake/1"),
        Ready("unconfirmed", GemLocation.Equipped, 3, offPlan) with { Confidence = StockConfidence.Partial },
        Ready("carried", GemLocation.Inventory, 3, offPlan), Ready("stash", GemLocation.Stash, 3, offPlan)]);
Check(marked.SetEquals(["unrelated", "wrong-link"]),
    "mark unused equipped gems and wrong links while preserving future gems and uncertain hosts");
Check(GemPlanner.UnusedEquippedGems([], [Ready("unrelated", GemLocation.Equipped, 3, offPlan)]).Count == 0,
    "no marks without a resolved gem plan");

var imported = BuildFile.Parse("""
    {
      "name":"Example","author":"Example Author","ascendancy":"Warrior1",
      "passives":["nodeA",{"id":"nodeB","level_interval":[9,30],"weapon_set":2}],
      "skills":[{"id":"Metadata/Items/Gem/SkillGemEarthquake","level_interval":5,
        "support_skills":[{"id":"Metadata/Items/Gems/SupportGemExample","level_interval":[8,18]}]}],
      "inventory_slots":[{"inventory_id":"Weapon1","slot_x":1,"slot_y":2,"unique_name":"Example"}]
    }
    """);
Check(imported.Passives[0].Levels.Contains(1) && imported.Passives[1].WeaponSet == 2, "parse string and object passives");
Check(imported.Skills[0].Levels.Contains(90) && !imported.Skills[0].Levels.Contains(4), "parse scalar start level");
Check(imported.ChangeLevels().SequenceEqual([5u, 8u, 9u, 19u, 31u]), "recalculate current and future stage boundaries");
Check(imported.Inventory[0].X == 1 && imported.Inventory[0].Y == 2 && imported.Ascendancy == "Warrior1", "parse official metadata");
Invalid("""{ "name": "X", "passives": [{"id":"p","weapon_set":3}] }""");
Invalid("""{ "name": "X", "skills": [{"id":"s","level_interval":[10,1]}] }""");
Invalid("""{ "name": "X", "skills": [{"id":"s","level_interval":-1}] }""");
Invalid("""{"skills":["s"]}""");

byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
var catalog = GemCatalog.Parse(Utf8("""
    {
      "Metadata/Items/Gems/SkillGemEarthquake":{"gem_type":"active","crafting_level":1,"crafting_types":["Mace"],"base_item":{"display_name":"Earthquake"},"grants_skills":["EarthquakePlayer"],"requirement_weights":{"dexterity":0,"intelligence":0}},
      "Metadata/Items/Gems/SkillGemOther":{"gem_type":"active","crafting_level":3,"crafting_types":["Mace"],"base_item":{"display_name":"Other"}},
      "Metadata/Items/Gems/SupportGemExample":{"gem_type":"support","crafting_level":2,"crafting_types":["Mace"],"base_item":{"display_name":"Example Support"}}
    }
    """), Utf8("""{"uncut8":{"name":"Uncut Skill Gem (Level 8)","item_class":"UncutSkillGemStackable"}}"""),
    Utf8("""
    {"nodes":{
        "101":{"id":"nodeA","skill":101},
        "102":{"id":"nodeB","skill":102},
        "103":{"id":"attributesA","skill":103,"isGenericAttribute":true},
        "104":{"id":"attributesB","skill":104,"isGenericAttribute":true},
        "105":{"id":"attributesC","skill":105,"isGenericAttribute":true},
        "106":{"id":"attributesD","skill":106,"isGenericAttribute":true},
        "107":{"id":"attributesE","skill":107,"isGenericAttribute":true},
        "108":{"id":"classStart","skill":108,"classStartIndex":0},
        "109":{"id":"ascendStart","skill":109,"isAscendancyStart":true},
        "110":{"id":"ascendPassive","skill":110,"ascendancyId":"Druid1","grantedPassivePoints":1},
        "111":{"id":"freePassive","skill":111,"isFree":true},
        "112":{"id":"sharedId","skill":112},
        "113":{"id":"sharedId","skill":113},
        "114":{"id":"otherDruidPassive","skill":114,"ascendancyId":"Druid1"},
        "115":{"id":"otherAscendancyPassive","skill":115,"ascendancyId":"Other"}
    }}
    """),
    ["skills[\"EarthquakePlayer\"] = {\n\tlevels = {\n\t\t[1] = { levelRequirement = 0 },\n\t\t[3] = { levelRequirement = 12 },\n\t},\n}"]);
Check(catalog.Blanks["uncut8"].Grade == 8 && catalog.Gems.Values.First().Requirements![3].Level == 12,
    "catalog consumes numeric bases and per-level data");
var before = BuildAnalyzer.Evaluate(imported, catalog, 4, [], true);
Check(before.Needs.All(n => n.Stage == NeedStage.Future) && before.NextStage == 5, "future forecast before first stage");
var during = BuildAnalyzer.Evaluate(imported, catalog, 10, [], true);
Check(during.Needs.Count(n => n.Stage == NeedStage.Current) == 2 && during.Passives.Length == 2, "skill and support parent interval intersection");
Check(BuildAnalyzer.Evaluate(imported, catalog, 20, [], true).Needs.Count(n => n.Stage == NeedStage.Current) == 1,
    "expired support no longer demanded");
var sharedId = new BuildPassive("sharedId", LevelInterval.All, 0, null);
var sharedGraph = imported with { Passives = [sharedId with { GraphId = 112 }, sharedId with { GraphId = 113 }] };
var sharedNodes = BuildAnalyzer.Evaluate(sharedGraph, catalog, 1, [], false).Passives;
Check(sharedNodes.Select(node => node.GraphId).SequenceEqual([112, 113]),
    "distinct PoB graph IDs survive the forecast when an internal name is shared");

var nextBuild = BuildFile.Parse("""
    {
      "name":"Next build","ascendancy":"Other",
      "passives":[{"id":"unavailablePassive","level_interval":[6,10]}],
      "skills":[
        {"id":"Metadata/Items/Gems/SkillGemEarthquake","level_interval":[15,100],
          "support_skills":["Metadata/Items/Gems/SupportGemExample"]},
        {"id":"Metadata/Items/Gems/SkillGemOther","level_interval":[15,100],
          "support_skills":["Metadata/Items/Gems/SupportGemExample"]}
      ]
    }
    """);
var combined = BuildAnalyzer.Evaluate(imported, catalog, 10, [], false, [nextBuild, nextBuild with { Name = "Third build" }]);
Check(combined.Passives.SequenceEqual(during.Passives) && combined.NextStage == during.NextStage && combined.Unresolved.Length == 0,
    "later builds contribute neither passives nor main stage boundaries");
Check(combined.Needs.Where(n => n.Stage == NeedStage.Current).SequenceEqual(during.Needs.Where(n => n.Stage == NeedStage.Current)),
    "later builds cannot change current needs");
Check(combined.Needs.Count(n => n.Gem.Name == "Earthquake") == 1, "reuse one active gem across builds");
Check(combined.Needs.Count(n => n.Gem.Name == "Example Support") == 2, "use peak simultaneous copies across builds");
Check(combined.Needs.Single(n => n.Gem.Name == "Other") is { Stage: NeedStage.Future, AtLevel: 15, FutureBuild: "Next build" },
    "future needs report the first build that adds them");
var allMain = BuildAnalyzer.AllGemNeeds(imported, catalog);
var allNext = BuildAnalyzer.AllGemNeeds(nextBuild, catalog);
Check(allMain.Count(n => n.Gem.Name == "Earthquake") == 1 && allNext.Count(n => n.Gem.Name == "Earthquake") == 1 &&
    allMain.Count(n => n.Gem.Name == "Example Support") == 1 && allNext.Count(n => n.Gem.Name == "Example Support") == 2,
    "full build totals preserve each build's peak over all its stages");
var actPreparation = BuildAnalyzer.AllGemNeeds([imported, nextBuild], catalog);
Check(actPreparation.Count(n => n.Gem.Name == "Earthquake") == 1 &&
    actPreparation.Count(n => n.Gem.Name == "Example Support") == 2 && actPreparation.Any(n => n.Gem.Name == "Other"),
    "act preparation keeps unique gems and the peak simultaneous number of shared copies");
Check(PobImport.DownloadUri("https://maxroll.gg/poe2/pob/pgct800y").AbsolutePath == "/poe2/api/pob/pgct800y" &&
    PobImport.DownloadUri("https://pobb.in/Ab_cd-9").AbsolutePath == "/pob/Ab_cd-9",
    "PoB links resolve to the provider's public export endpoint");
try
{
    PobImport.DownloadUri("https://maxroll.gg.example/poe2/pob/pgct800y");
    throw new InvalidOperationException("Unrecognized provider was accepted.");
}
catch (FormatException) { checks++; }

string EncodePob(string xml)
{
    using var buffer = new MemoryStream();
    using (var compressor = new ZLibStream(buffer, CompressionMode.Compress, leaveOpen: true))
        compressor.Write(Utf8(xml));
    return Convert.ToBase64String(buffer.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

var samplePob = PobImport.Parse(new(EncodePob("""
    <PathOfBuilding2>
      <Build className="Druid" ascendClassName="Oracle" />
      <Tree activeSpec="1">
        <Spec title="Act 1" nodes="101" ascendancyInternalId="Druid1" />
        <Spec title="Act4 Cold Respec" nodes="101,102" ascendancyInternalId="Druid1"><WeaponSet2 nodes="102" /></Spec>
      </Tree>
      <Skills activeSkillSet="2">
        <SkillSet title="Act1" id="1">
          <Skill><Gem gemId="Metadata/Items/Gems/SkillGemEarthquake" /><Gem enabled="false" gemId="Metadata/Items/Gems/SupportGemExample" /></Skill>
        </SkillSet>
        <SkillSet title="Act4 Cold Respec" id="2">
          <Skill>
            <Gem gemId="Metadata/Items/Gem/SkillGemEarthquake" />
            <Gem gemId="Metadata/Items/Gems/SkillGemOther" />
            <Gem gemId="Metadata/Items/Gems/SupportGemExample" />
          </Skill>
          <Skill source="Item:1:Test Sceptre"><Gem gemId="Metadata/Items/Gems/SkillGemEarthquake" /><Gem gemId="Metadata/Items/Gems/SupportGemExample" /></Skill>
        </SkillSet>
      </Skills>
    </PathOfBuilding2>
    """)), catalog);
Check(samplePob.SelectStage(1, null)?.Plan.Passives.Single().GraphId == 101 &&
    samplePob.SelectStage(3, null)?.Plan.Passives.Any(node => node is { GraphId: 102, WeaponSet: 2 }) == true,
    "matching PoB stage and tree titles preserve weapon allocations as the character levels");
Check(samplePob.SelectStage(2, "2") == samplePob.DefaultStage && samplePob.SelectStage(null, "2") == samplePob.DefaultStage &&
    samplePob.SelectStage(20, "missing") == null, "manual stage selection is honored independently of character level");
Check(samplePob.SelectStage(null, null) == null && samplePob.SelectStage(0, null) == null && samplePob.SelectStage(101, null) == null,
    "automatic progression waits for a valid character level");

const string checkpoints = """
    <Tree activeSpec="2">
      <Spec title="Endgame" nodes="101,102,103,104,105,106" />
      <Spec title="Starter" nodes="101,108,109,111" />
      <Spec title="Alternate starter" nodes="102,108" />
      <Spec title="Act 4 – optional setup" nodes="101,102,103,104,105,108,109,110,111">
        <WeaponSet1 nodes="102,103,103"/><WeaponSet2 nodes="104,105,102"/>
      </Spec>
      <Spec title="Unknown nodes" nodes="101,9999" />
    </Tree>
    """;
var treeOnly = PobImport.Parse(new(EncodePob($"<PathOfBuilding2><Build level=\"99\"/>{checkpoints}</PathOfBuilding2>")), catalog);
Check(GemCatalog.EstimateTreeLevel(11, 0) == 12 && GemCatalog.EstimateTreeLevel(15, 0) == 12 &&
    GemCatalog.EstimateTreeLevel(16, 0) == 13 && GemCatalog.EstimateTreeLevel(36, 0) == 29 &&
    GemCatalog.EstimateTreeLevel(39, 3) == 29, "PoB campaign quest-point brackets and node grants affect level estimates");
Check(treeOnly.Stages.Select(stage => stage.TargetLevel).SequenceEqual(new int?[] { 7, 2, 2, 4, null }),
    "tree budgets count common points and the larger weapon set once, omit class/ascendancy starts and free allocations, and deduct bonus points");
Check(treeOnly.Stages[4].Notes.Any(note => note.Contains("9999")) && treeOnly.Stages[4].TargetLevel == null,
    "unresolved graph IDs cannot silently understate a tree's budget");
Check(treeOnly.SelectStage(1, null) == treeOnly.Stages[1] && treeOnly.SelectStage(2, null) == treeOnly.Stages[1] &&
    treeOnly.SelectStage(3, null) == treeOnly.Stages[3] && treeOnly.SelectStage(4, null) == treeOnly.Stages[3] &&
    treeOnly.SelectStage(5, null) == treeOnly.Stages[0] && treeOnly.SelectStage(100, null) == treeOnly.Stages[0],
    "arbitrary titles and reversed source order use ascending point targets, including exact boundaries and the final level");
Check(treeOnly.SelectStage(1, treeOnly.Stages[2].Id) == treeOnly.Stages[2] &&
    treeOnly.SelectStage(1, treeOnly.Stages[4].Id) == treeOnly.Stages[4],
    "equal-budget alternatives and unmeasurable trees remain manually selectable");
Check(PobBuild.StagesFrom([treeOnly], treeOnly.Stages[1]).SequenceEqual([treeOnly.Stages[1], treeOnly.Stages[2], treeOnly.Stages[3], treeOnly.Stages[0], treeOnly.Stages[4]]),
    "gem preparation follows point targets while preserving equal-budget alternatives and later unresolved stages");
var unresolvedOnly = PobImport.Parse(new(EncodePob("""
    <PathOfBuilding2><Tree><Spec title="Unresolved" nodes="101,9999"/></Tree></PathOfBuilding2>
    """)), catalog);
Check(unresolvedOnly.SelectStage(30, null) == null && unresolvedOnly.SelectStage(30, unresolvedOnly.DefaultStage.Id) == unresolvedOnly.DefaultStage,
    "automatic progression does not fall back to a partially resolved tree when all budgets are unknown");
var sharedSets = PobImport.Parse(new(EncodePob($"""
    <PathOfBuilding2>{checkpoints}<Skills activeSkillSet="6"><SkillSet id="6" title="Single set">
      <Skill><Gem gemId="Metadata/Items/Gems/SkillGemEarthquake"/></Skill>
    </SkillSet></Skills></PathOfBuilding2>
    """)), catalog);
Check(sharedSets.Stages.Length == treeOnly.Stages.Length && sharedSets.Stages.All(stage => stage.Plan.Skills.Length == 1) &&
    sharedSets.SelectStage(10, "6") == sharedSets.DefaultStage && sharedSets.DefaultStage.Plan.Name == "Starter" &&
    sharedSets.SelectStage(4, null)?.Plan.Name == "Act 4 – optional setup",
    "one shared skill set follows every tree with stable manual selection for older profiles");
var noTrees = PobImport.Parse(new(EncodePob("""
    <PathOfBuilding2><Skills activeSkillSet="2"><SkillSet id="1" title="Act1"/><SkillSet id="2" title="Level 30"/></Skills></PathOfBuilding2>
    """)), catalog);
Check(noTrees.Stages.All(stage => stage.TargetLevel == null) && noTrees.SelectStage(1, null) == noTrees.DefaultStage &&
    noTrees.SelectStage(100, null) == noTrees.DefaultStage, "a skills-only PoB keeps its saved default independently of titles or level");
var attributePob = PobImport.Parse(new(EncodePob("""
    <PathOfBuilding2>
      <Tree>
        <Spec title="Act1" nodes="101,103,104,105,106,107">
          <Overrides><AttributeOverride strNodes="101,103,106" dexNodes="104,106" intNodes="105" /></Overrides>
        </Spec>
        <Spec title="Act2" nodes="103"><Overrides><AttributeOverride intNodes="103" /></Overrides></Spec>
      </Tree>
      <Skills><SkillSet title="Act1" id="1" /><SkillSet title="Act2" id="2" /></Skills>
    </PathOfBuilding2>
    """)), catalog);
var firstAttributes = attributePob.Stages[0].Plan.Passives.ToDictionary(passive => passive.GraphId!.Value, passive => passive.Attribute);
Check(firstAttributes[103] == PassiveAttribute.Strength && firstAttributes[104] == PassiveAttribute.Dexterity &&
    firstAttributes[105] == PassiveAttribute.Intelligence, "PoB imports all three per-node attributes");
Check(firstAttributes[101] == null && firstAttributes[106] == null && firstAttributes[107] == null,
    "only generic nodes with one explicit attribute retain their planned attribute");
Check(attributePob.Stages[1].Plan.Passives.Single().Attribute == PassiveAttribute.Intelligence,
    "PoB can change a node's planned attribute between stages");
string unmatchedTreeTitles = """
    <PathOfBuilding2>
      <Build className="Druid" ascendClassName="Oracle" />
      <Tree activeSpec="2">
        <Spec title="Left branch" nodes="101" />
        <Spec title="Right branch" nodes="101,102" />
      </Tree>
      <Skills activeSkillSet="7">
        <SkillSet title="Earthquake" id="7"><Skill><Gem gemId="Metadata/Items/Gems/SkillGemEarthquake"/></Skill></SkillSet>
        <SkillSet title="Alternate skill" id="42"><Skill><Gem gemId="Metadata/Items/Gems/SkillGemOther"/></Skill></SkillSet>
      </Skills>
    </PathOfBuilding2>
    """;
var activeSpec = PobImport.Parse(new(EncodePob(unmatchedTreeTitles)), catalog);
Check(activeSpec.DefaultStage.Plan.Passives.Select(node => node.GraphId).Order().SequenceEqual([101, 102]) &&
    activeSpec.Stages[1].Plan.Passives.Length == 0,
    "PoB uses the saved active tree for the selected skill set when titles cannot pair the stages");
var independentTree = activeSpec.SelectStage(2, null);
Check(activeSpec.Stages.Length == 3 && independentTree?.Plan is { Name: "Left branch", Skills.Length: 0 } &&
    activeSpec.SelectStage(3, null) == activeSpec.DefaultStage && activeSpec.DefaultStage.Plan.Skills.Length == 1 &&
    activeSpec.SelectStage(1, "42")?.Plan.Skills.Length == 1 && activeSpec.SelectStage(90, independentTree.Id) == independentTree,
    "an unpaired tree remains a level checkpoint without claiming another set's gems or changing saved set IDs");
var invalidSpec = PobImport.Parse(new(EncodePob(unmatchedTreeTitles.Replace("activeSpec=\"2\"", "activeSpec=\"3\""))), catalog);
Check(invalidSpec.DefaultStage.Plan.Passives.Length == 0,
    "An invalid PoB tree index leaves an unmatched stage unresolved");
var ambiguousXml = unmatchedTreeTitles.Replace("Left branch", "Same").Replace("Right branch", "Same")
    .Replace("title=\"Earthquake\"", "title=\"Same\"").Replace("activeSpec=\"2\"", "activeSpec=\"99\"")
    .Replace("id=\"42\"", "id=\"/tree-1\"");
var ambiguous = PobImport.Parse(new(EncodePob(ambiguousXml)), catalog);
Check(ambiguous.Stages.Length == 4 && ambiguous.Stages.Select(stage => stage.Id).Distinct().Count() == 4 &&
    ambiguous.SelectStage(1, "/tree-1")?.Plan.Name == "Alternate skill" &&
    ambiguous.SelectStage(2, null)?.Plan.Passives.Length == 1 && ambiguous.SelectStage(3, null)?.Plan.Passives.Length == 2 &&
    ambiguous.Stages.Select(stage => stage.Id).SequenceEqual(PobImport.Parse(ambiguous.Source, catalog).Stages.Select(stage => stage.Id)),
    "duplicate tree titles keep each tree and synthetic IDs are stable and disjoint from existing skill-set IDs");
var arbitraryStage = samplePob.Stages[1] with { Id = "4", TargetLevel = 65, Plan = samplePob.Stages[1].Plan with { Name = "Frost Setup" } };
var sequential = samplePob with { Stages = [.. samplePob.Stages, arbitraryStage] };
Check(PobBuild.StagesFrom([sequential], sequential.Stages[0]).Take(2).Select(stage => stage.Id).SequenceEqual(["1", "2"]) &&
    PobBuild.StagesFrom([sequential], sequential.Stages[1]).Take(2).Select(stage => stage.Id).SequenceEqual(["2", "4"]),
    "tracker moves from current plus next to the next pair by target level");
Check(PobBuild.StagesFrom([sequential], sequential.Stages[0]).Take(3).Last() == arbitraryStage &&
    PobBuild.StagesFrom([sequential], arbitraryStage).Take(3).Single() == arbitraryStage,
    "tracker supports a wider window and does not wrap past the end");
Check(PobBuild.StagesFrom([sequential, samplePob], arbitraryStage).Take(2)
    .SequenceEqual([arbitraryStage, samplePob.Stages[0]]),
    "tracker continues with the next imported PoB in queue order");
var sampleRespec = BuildAnalyzer.AllGemNeeds(samplePob.DefaultStage.Plan, catalog);
var damagedSource = new PobSource("invalid!", Name: "Primary");
var savedQueue = new PobQueue();
savedQueue.Restore([damagedSource, samplePob.Source], catalog);
Check(savedQueue.Main == null && savedQueue.Entries[0].Error != null && savedQueue.Loaded.Count == 1,
    "an unreadable main PoB never promotes the next plan to automatic progression");
savedQueue.Append(treeOnly);
var persistedQueue = savedQueue.Entries.Select(entry => entry.Source).ToArray();
savedQueue.Restore(persistedQueue, catalog);
Check(savedQueue.Entries[0].Source == damagedSource && savedQueue.Main == null && savedQueue.Entries.Count == 3,
    "adding and restoring another PoB preserves the unreadable entry and its position");
savedQueue.Swap(0, 1);
Check(savedQueue.Main?.Source == samplePob.Source && savedQueue.Entries[1].Source == damagedSource,
    "an explicit reorder can select the new main plan without losing the damaged source");
savedQueue.RemoveAt(0);
Check(savedQueue.Main == null && savedQueue.Entries.Count == 2, "an unreadable entry remains in place after removing the first plan");
Check(sampleRespec.Count(need => need.Gem.Name == "Example Support") == 2 &&
    sampleRespec.Any(need => need.Gem.Name == "Other") &&
    sampleRespec.Count(need => need.Gem.Name == "Earthquake") == 1 &&
    BuildAnalyzer.AllGemNeeds(samplePob.Stages[0].Plan, catalog).Length == 1,
    "PoB counts secondary active gems and support-only groups and skips disabled gems");
try
{
    PobImport.Parse(new(EncodePob("""<!DOCTYPE PathOfBuilding2 [<!ENTITY test "invalid">]><PathOfBuilding2 />""")), catalog);
    throw new InvalidOperationException("PoB XML with a DTD was accepted.");
}
catch (System.Xml.XmlException) { checks++; }
var nextFirst = Need("next", 3, NeedStage.Future) with { AtLevel = 52, FutureBuildOrder = 1 };
var nextSecond = Need("later", 3, NeedStage.Future) with { AtLevel = 10, FutureBuildOrder = 2 };
Check(Assign([nextSecond, nextFirst], [Blank("only-blank", 3)]).Single(a => a.Stock != null).Need == nextFirst,
    "equivalent future needs reserve stock in build order");
var movedSupport = Ready("support-currently-installed", GemLocation.Equipped, 2,
    catalog.Gems["Metadata/Items/Gems/SupportGemExample"], "old-skill");
Check(Assign(combined.Needs, [movedSupport]).Any(n => n.Need.Stage == NeedStage.Future && n.Stock == movedSupport),
    "a support installed on another skill can be prepared for a later respec");

var queueDirectory = Directory.CreateTempSubdirectory("autobuild-queue-");
string primaryFile = Path.Combine(queueDirectory.FullName, "primary.build");
string nextFile = Path.Combine(queueDirectory.FullName, "next.build");
string missingFile = Path.Combine(queueDirectory.FullName, "missing.build");
try
{
    File.WriteAllText(primaryFile, """{"name":"Primary"}""");
    File.WriteAllText(nextFile, """{"name":"Next"}""");
    var queue = new BuildQueue();
    queue.Restore([], primaryFile);
    Check(queue.Main?.Name == "Primary", "migrate single saved build to the main slot");
    queue.Import(nextFile);
    queue.Import($"\"{nextFile}\"");
    Check(queue.Entries.Count == 2 && queue.Main?.Name == "Primary" && queue.LaterPlans.Single().Name == "Next",
        "import appends after the main build and reloads an existing file in place");
    Check(queue.Import(missingFile).Error != null && queue.Entries.Count == 2, "failed import does not change the queue");
    queue.Move(1, 0);
    var saved = queue.Entries.Select(entry => entry.Path).ToArray();
    queue.Restore(saved, primaryFile);
    Check(queue.Main?.Name == "Next" && queue.LaterPlans.Single().Name == "Primary", "restore the selected order");
    queue.RemoveAt(0);
    Check(queue.Main?.Name == "Primary" && File.Exists(nextFile), "advance moves to the next entry without deleting files");
    queue.Restore([missingFile, primaryFile], null);
    Check(queue.Main == null && queue.LaterPlans.Single().Name == "Primary", "missing main is never silently replaced by a later build");
}
finally
{
    File.Delete(primaryFile);
    File.Delete(nextFile);
    Directory.Delete(queueDirectory.FullName);
}

if (args is ["--catalog", var directory, ..])
{
    var actual = await GemCatalog.Load(directory, CancellationToken.None);
    var gem = actual.Gems["Metadata/Items/Gems/SkillGemEarthquake"];
    Check(gem.Kind == GemKind.Skill && gem.Minimum == 1 && gem.Requirements?.Count > 10, "real Earthquake data and character requirements");
    Check(actual.Gems["Metadata/Items/Gems/SkillGemHeraldOfAsh"].Kind == GemKind.Spirit, "real Spirit identification");
    var totem = actual.Gems["Metadata/Items/Gems/SkillGemSpellTotem"];
    Check(totem.Kind == GemKind.Skill && totem.Minimum == 7, "non-persistent meta gem uses a Skill blank");
    Check(actual.Gems["Metadata/Items/Gems/SkillGemBlasphemy"].Kind == GemKind.Spirit, "persistent meta gem uses a Spirit blank");
    Check(actual.Gems["Metadata/Items/Gems/SupportGemFastForwardTwo"].Minimum == 3, "real confirmed support engraving rank");
    Check(actual.SupportRulesRead, "load pinned GrantedEffects compatibility rules");
    const string entangle = "Metadata/Items/Gem/SkillGemEntangle";
    const string earthquake = "Metadata/Items/Gems/SkillGemEarthquake";
    const string rapidCasting = "Metadata/Items/Gems/SupportGemArcaneTempoTwo";
    const string fistOfWar = "Metadata/Items/Gems/SupportGemFistOfWar";
    Check(actual.CanSupport(entangle, rapidCasting, []) == true, "casting support accepts spell");
    Check(actual.CanSupport(earthquake, rapidCasting, []) == false, "casting support rejects attack");
    Check(actual.CanSupport(earthquake, fistOfWar, []) == true, "slam support accepts earthquake");
    Check(actual.CanSupport(entangle, fistOfWar, []) == false, "slam support rejects entangle");
    Check(actual.CanSupport(entangle, rapidCasting, ["unresolved-support"]) == null,
        "unresolved interaction is not positive compatibility evidence");
    var leagueStart = BuildFile.Parse("""
        {"name":"League start","skills":[
          {"id":"Metadata/Items/Gem/SkillGemEntangle","level_interval":[1,3]},
          {"id":"Metadata/Items/Gems/SkillGemEarthquake","level_interval":[4,100],
           "support_skills":["Metadata/Items/Gems/SupportGemArcaneTempoTwo"]}
        ]}
        """);
    var levelOne = BuildAnalyzer.Evaluate(leagueStart, actual, 1, [], false);
    Check(levelOne.NextStage == 4 && levelOne.Needs.Single(n => n.Stage == NeedStage.Current).Gem.Id == entangle,
        "league start selects the first stage at level one");
    Check(Assign(levelOne.Needs, [Blank("quest-gem", 1), Blank("stashed-gem", 8,
            confidence: StockConfidence.LastKnown)], new(1, 7, 7, 7))
        .Single(a => a.Need.Stage == NeedStage.Current).Stock?.Identity == "quest-gem",
        "level-one plan uses level-one uncut gem");
    var levelFour = BuildAnalyzer.Evaluate(leagueStart, actual, 4, [], false);
    Check(levelFour.Needs.Where(n => n.Stage == NeedStage.Current).Select(n => n.Gem.Id).SequenceEqual([earthquake]) &&
        levelFour.Unresolved.Any(message => message.Contains("несовместим с Earthquake", StringComparison.Ordinal)),
        "advance the stage and skip definitively incompatible support demand");
    Check(actual.Blanks["Metadata/Items/Gems/SkillGemUncut8"].Grade == 8, "real stackable blank level");
    var grimPillars = actual.Gems["Metadata/Items/Gems/SkillGemGrimPillars"];
    Check(grimPillars.Runic && !grimPillars.CanEngrave &&
        GemPlanner.CountBuildGems([[Need("runic", 1, gem: grimPillars)]], [Blank("plain", 20)], true)
            [0].Single() is { Runic: true, Available: 0, ItemName: "Grim Pillars" },
        "runeforged base metadata isolates Grim Pillars from standard blanks");
    Check(actual.Passives["strength89"].Any(p => p.GraphId == 35426), "official node identifier and graph ID");
    Check(actual.PassivesByGraphId[50084].Name == "Spell and Attack Damage",
        "the PoB graph ID resolves to the displayed passive name");
    if (args.Length > 2)
    {
        var uploads = new BuildQueue();
        uploads.Restore(args[2..], null);
        var main = uploads.Main ?? throw new InvalidOperationException("Could not load the first supplied .build file.");
        Check(uploads.LaterPlans.Length == args.Length - 3, "load all supplied .build files in their specified order");
        var onlyMain = BuildAnalyzer.Evaluate(main, actual, 10, [], false);
        var multiBuild = BuildAnalyzer.Evaluate(main, actual, 10, [], false, uploads.LaterPlans);
        Check(multiBuild.Passives.SequenceEqual(onlyMain.Passives) &&
            multiBuild.Needs.Where(n => n.Stage == NeedStage.Current).SequenceEqual(onlyMain.Needs.Where(n => n.Stage == NeedStage.Current)),
            "supplied files preserve the main build at level 10");
        if (main.Name.EndsWith("Plants Leveling", StringComparison.Ordinal) &&
            uploads.LaterPlans.FirstOrDefault() is { } respec && respec.Name.EndsWith("Totem Respec", StringComparison.Ordinal))
        {
            Check(multiBuild.Needs.Count(n => n.Gem.Id == entangle) == 1, "the two supplied builds share one Entangle");
            Check(multiBuild.Needs.Any(n => n.Gem.Id == totem.Id && n.Stage == NeedStage.Future && n.AtLevel == 52),
                "Spell Totem is forecast from level 52");
            var fullMain = BuildAnalyzer.AllGemNeeds(main, actual);
            var fullRespec = BuildAnalyzer.AllGemNeeds(respec, actual);
            Check(fullMain.Any(n => n.Gem.Id == entangle) && fullRespec.Any(n => n.Gem.Id == totem.Id),
                "the full panels include the leveling gem and the later respec gem");
            const string purityOfFire = "Metadata/Items/Gems/SkillGemPurityOfFire";
            Check(actual.Gems[purityOfFire].GrantedByEquipment && fullRespec.All(n => n.Gem.Id != purityOfFire) &&
                fullRespec.Any(n => n.IsSupport && n.SkillName == "Purity of Fire"),
                "equipment skill is omitted from the gem tracker while its support gems remain");
            var preparation = GemPlanner.CountBuildGems([fullMain, fullRespec], [], economy: true);
            Check(preparation.All(panel => panel.Length > 0 && panel.All(counter => counter.Available == 0)),
                "both supplied builds have separate complete demand totals at empty stock");
            var at52 = BuildAnalyzer.Evaluate(main, actual, 52, [], false, uploads.LaterPlans);
            Check(at52.Needs.Any(n => n.Gem.Id == totem.Id && n.Stage == NeedStage.Future),
                "level 52 keeps the respec build in the forecast until selected");
            uploads.RemoveAt(0);
            var advanced = BuildAnalyzer.Evaluate(uploads.Main!, actual, 52, [], false, uploads.LaterPlans);
            Check(advanced.Needs.Any(n => n.Gem.Id == totem.Id && n.Stage == NeedStage.Current),
                "the totem is needed now after explicitly advancing");
        }
        Console.WriteLine($"Supplied build files: {args.Length - 2}.");
    }
    Console.WriteLine($"Catalog: {actual.Gems.Count} gems, {actual.Blanks.Count} blank bases, {actual.Passives.Count} passive IDs.");
}

Console.WriteLine($"AutoBuild: all {checks} checks passed.");
