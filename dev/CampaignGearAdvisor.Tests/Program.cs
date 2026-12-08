using CampaignGearAdvisor;

var catalog = Catalog.Load();
var settings = new AdvisorSettings();
var grim = catalog.Skills["GrimPillarsPlayer"];
var caster = new Character(40, 1000, 30, 30, 60, [85, 75, 74, 0], [75, 75, 75, 75], 20, grim, true, 0, 10);
var worn = Enum.GetValues<Slot>().ToDictionary(s => s, _ => (Gear?)null);
int passed = 0;
Gear Base(string kind, params (string Key, double Value)[] mods)
{
    var b = catalog.Bases.Values.First(v => v.Class == kind && v.Level <= 1);
    var rolls = new SortedDictionary<string, double>(mods.ToDictionary(m => m.Key, m => m.Value));
    return new(b, rolls, 0, kind);
}
Change Compare(Gear g, Character? c = null) => GearModel.Compare(g, worn, c ?? caster, settings);
void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine("PASS " + name);
    passed++;
}
worn[Slot.Ring] = Base("Ring", ("base_maximum_life", 100));
worn[Slot.Ring2] = Base("Ring", ("base_maximum_life", 10));
var ring = Base("Ring", ("base_maximum_life", 30));
Check(Math.Abs(Compare(ring).Ehp!.Value - 2) < 1e-8, "replace the weaker ring using one whole swap");
Check(Compare(Base("Ring", ("totem_damage_+%", 15))).Dps > 0, "Grim Pillars delivered by a totem");
Check(Compare(Base("Ring", ("minion_damage_+%", 50))).Dps == 0, "minion damage does not scale Grim Pillars");
Check(Compare(Base("Ring", ("attack_speed_+%", 50))).Dps == 0, "attack speed does not scale Grim Pillars");
Check(Compare(Base("Ring", ("fire_damage_+%", 50))).Dps == 0, "unrelated element does not scale cold spell");
Check(Compare(Base("Ring", ("totem_damage_+%", 50)), caster with { Totem = false }).Dps == 0, "self cast excludes totem modifiers");
Check(Compare(Base("Ring", ("cold_spell_skill_gem_level_+", 1))).Dps > 0, "cold spell gem level uses level table");
worn[Slot.Ring] = worn[Slot.Ring2] = null;
Check(Compare(Base("Ring", ("base_fire_damage_resistance_%", 10))).Ehp == 0, "overcapped resistance");
Check(Compare(Base("Ring", ("base_lightning_damage_resistance_%", 10))).Ehp > 0, "resistance close to cap");
Check(Compare(Base("Ring", ("base_chaos_damage_resistance_%", 10)), caster with { Res = [85, 75, 74, null] }).Ehp == null, "missing resistance is unknown");
Check(Compare(Base("Boots", ("base_movement_velocity_+%", 12))).Ms == 10, "relative movement change from baseline");
Check(Compare(ring with { Base = ring.Base with { Level = 60 } }).Restricted, "level gate");
Check(Compare(ring with { Base = ring.Base with { Int = 80 } }).Restricted, "attribute gate");
Check(Compare(ring with { Base = ring.Base with { Int = 80 }, Rolls = new() { ["local_attribute_requirements_+%"] = -50 } }).Restricted == false, "reduced requirements");
Check(Compare(Base("Ring", ("?*missingMod", 1))).Dps == null && Compare(Base("Ring", ("?*missingMod", 1))).Ms == null, "unknown modifier");
Check(Compare(ring, caster with { Skill = null }).Dps == null, "missing skill");
var summon = caster with { Skill = new Skill("Minion", ["minion", "spell"], [], 0), Totem = false };
Check(Compare(Base("Ring", ("spell_damage_+%", 50)), summon).Dps == 0 && Compare(Base("Ring", ("minion_damage_+%", 50)), summon).Dps > 0, "minion modifier scope");
var weapon = Base("One Hand Mace");
worn[Slot.Main] = weapon;
var attack = caster with { Skill = new Skill("Attack", ["attack"], [], 0), Totem = false };
Check(Compare(weapon with { Base = weapon.Base with { Max = weapon.Base.Max + 10 } }, attack).Dps > 0, "attack weapon damage");
worn[Slot.Off] = Base("Shield", ("base_maximum_life", 100));
Check(Compare(Base("Two Hand Mace")).Ehp < 0, "two-hander removes shield");
worn[Slot.Main] = Base("Bow");
Check(!Compare(Base("Quiver")).Restricted && Compare(Base("Shield")).Restricted, "bow offhand compatibility");
Check(Compare(Base("Wand"), caster with { WeaponSet = -1 }).Dps == null, "unknown active weapon set");
Check(Observer.PanelType("Inventory") == Surface.Bag && Observer.PanelType("Buy or Sell") == Surface.Vendor && Observer.PanelType("Stash") == null && Observer.PanelType("Quest Reward") == null, "only merchant and backpack panels");
Check(Observer.BagRect(new(100, 200), new(40, 40), 10, 2, 12, 5, out var pos, out var size) &&
    pos == new System.Numerics.Vector2(500, 280) && size == new System.Numerics.Vector2(80, 120), "backpack multi-cell equipment position");
Check(!Observer.BagRect(default, new(40, 40), 11, 2, 13, 5, out _, out _), "reject out-of-bounds backpack slot");
SkillSockets.Entry[] socketed = [new("UnearthPlayer", 1, false)];
Check(SkillSockets.Canonical("BoneCone", socketed) == "UnearthPlayer" && SkillSockets.Canonical("BoneCone", []) == "BoneCone", "resolve BoneCone only with equipped Unearth");
var unearth = caster with { Skill = catalog.Skills["UnearthPlayer"], GemLevel = 1, Totem = false };
Check(Compare(Base("Ring", ("spell_damage_+%", 20)), unearth).Dps > 0, "spell damage scales the Unearth hit");
Check(Compare(Base("Ring", ("minion_damage_+%", 20)), unearth).Dps == 0, "construct damage does not scale the Unearth hit");
Check(Compare(Base("Ring", ("minion_skill_gem_level_+", 1)), unearth).Dps > 0, "minion gem level increases the Unearth gem level");
string[] known = ["GrimPillarsPlayer", "UnearthPlayer"];
Check(ActionBar.Select("", "UnearthPlayer", known) == "UnearthPlayer", "auto follows HUD slot three even with Grim Pillars available");
Check(ActionBar.Select("", "", known) == "", "empty or unsupported binding keeps DPS unknown");
Check(ActionBar.Select("GrimPillarsPlayer", "UnearthPlayer", known) == "GrimPillarsPlayer", "manual selection overrides slot three");
var early = caster with { Pool = 54, Res = [null, null, null, null] };
var circlet = Base("Helmet", ("base_lightning_damage_resistance_%", 7)) with
    { Base = catalog.Bases.Values.First(b => b.Name == "Twig Circlet") };
var gain = Compare(circlet, early);
Check(gain.Ehp > 0 && gain.EhpDirectionOnly, "Twig Circlet adds EHP with unknown lightning resistance and empty helmet slot");
var esBelt = Base("Belt", ("base_maximum_energy_shield", 15), ("base_fire_damage_resistance_%", 8));
Check(Compare(esBelt, early).Ehp > 0, "belt global flat energy shield with unknown fire resistance");
var capped = early with { Res = [90, 75, 75, 0] };
Check(Math.Abs(Compare(esBelt, capped).Ehp!.Value - 1500d / 54) < 1e-8 && !Compare(esBelt, capped).EhpDirectionOnly, "overcapped belt grants only energy shield");
worn[Slot.Belt] = esBelt;
Check(Compare(Base("Belt", ("base_maximum_energy_shield", 3)), early) is { Ehp: < 0, EhpDirectionOnly: true }, "removing shield and unknown resistance guarantees a loss");
Check(Compare(Base("Belt", ("base_maximum_energy_shield", 20)), early).Ehp == null, "shield gain and unknown resistance loss may offset");
Check(Compare(esBelt, early).Ehp == 0, "equivalent belts are neutral");
worn[Slot.Belt] = null;
Check(Compare(circlet, early with { Pool = 10000 }).Ehp == null, "unknown resistance may cross the significance threshold");
System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(DevEdReader).TypeHandle);
Check(DevEdReader.ItemOffset > 0, "installed DevEd inventory and UI reader bindings");
Console.WriteLine($"{passed} checks passed.");
