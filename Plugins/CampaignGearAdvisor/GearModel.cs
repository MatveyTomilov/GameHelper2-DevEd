namespace CampaignGearAdvisor;

internal enum Slot { Body = 2, Main, Off, Helm, Amulet, Ring, Ring2, Gloves, Boots, Belt }
internal record Gear(GearBase Base, SortedDictionary<string, double> Rolls, int Rarity, string Signature)
{
    internal Slot Slot => Base.Class switch
    {
        "Body Armour" => Slot.Body,
        "Helmet" => Slot.Helm,
        "Ring" => Slot.Ring,
        "Amulet" => Slot.Amulet,
        "Boots" => Slot.Boots,
        "Gloves" => Slot.Gloves,
        "Belt" => Slot.Belt,
        "Quiver" or "Focus" or "Shield" or "Buckler" => Slot.Off,
        _ => Slot.Main
    };
    internal bool TwoHand => Base.Class.StartsWith("Two Hand") || Base.Class is "Staff" or "Warstaff" or "Bow" or "Crossbow" or "Talisman";
    internal double V(string key) => Rolls.GetValueOrDefault(key);
}

internal record Character(int Level, double Pool, int? Str, int? Dex, int? Int, int?[] Res, int?[] Caps,
    double? Movement, Skill? Skill, bool Totem, int WeaponSet, int GemLevel = 0, int? TotalDamage = null, int? TotalSpeed = null);
internal readonly record struct Change(double? Dps, double? Ehp, double? Ms, bool Restricted, bool EhpDirectionOnly = false)
{
    internal static Change Unknown => new(null, null, null, false);
}

internal static class GearModel
{
    private static readonly string[] Elements = ["fire", "cold", "lightning", "chaos"];
    private static readonly string[] DamageTypes = ["physical", "fire", "cold", "lightning", "chaos"];
    internal static Change Compare(Gear item, IReadOnlyDictionary<Slot, Gear?> worn, Character c, AdvisorSettings settings)
    {
        double requirement = Math.Max(0, 1 + item.V("local_attribute_requirements_+%") / 100);
        bool blocked = c.Level < item.Base.Level || c.Str < Math.Floor(item.Base.Str * requirement) ||
            c.Dex < Math.Floor(item.Base.Dex * requirement) || c.Int < Math.Floor(item.Base.Int * requirement);
        var slot = item.Slot;
        if (slot is Slot.Main or Slot.Off && c.WeaponSet is not (0 or 1)) return Change.Unknown with { Restricted = blocked };
        if (slot == Slot.Ring)
        {
            // Prefer a free slot. For two occupied rings choose one complete swap, prioritising the selected skill.
            var choices = new[] { Slot.Ring, Slot.Ring2 };
            if (choices.Any(s => !worn.ContainsKey(s))) return Change.Unknown with { Restricted = blocked };
            var empty = choices.Where(s => worn[s] == null).ToArray();
            return (empty.Length > 0 ? empty : choices).Select(s => Evaluate(s))
                .OrderByDescending(v => v.Dps ?? 0).ThenByDescending(v => v.Ehp ?? 0).ThenByDescending(v => v.Ms ?? 0).First();
        }
        if (slot == Slot.Main && !item.TwoHand && worn.GetValueOrDefault(Slot.Main) is { TwoHand: false } main &&
            (item.Base.Class == "Sceptre" || worn.GetValueOrDefault(Slot.Off)?.Base.Class == item.Base.Class) &&
            main.Base.Class != "Bow")
        {
            var hands = new[] { Evaluate(Slot.Main), Evaluate(Slot.Off) };
            return hands.OrderByDescending(v => v.Dps ?? double.NegativeInfinity).ThenByDescending(v => v.Ehp ?? 0).First();
        }
        return Evaluate(slot);

        Change Evaluate(Slot target)
        {
            if (!worn.TryGetValue(target, out var old)) return Change.Unknown with { Restricted = blocked };
            List<Gear> removed = old == null ? [] : [old];
            if (slot is Slot.Main or Slot.Off)
            {
                if (!worn.TryGetValue(Slot.Main, out var main) || !worn.TryGetValue(Slot.Off, out var off))
                    return Change.Unknown with { Restricted = blocked };
                if (target == Slot.Off && item.Base.Class == "Quiver" && main?.Base.Class != "Bow")
                    return Change.Unknown with { Restricted = true };
                if (target == Slot.Off && main?.TwoHand == true && !(main.Base.Class == "Bow" && item.Base.Class == "Quiver"))
                    return Change.Unknown with { Restricted = true };
                if (target == Slot.Main && off != null && (item.TwoHand || off.Base.Class == "Quiver") &&
                    !(item.Base.Class == "Bow" && off.Base.Class == "Quiver")) removed.Add(off);
            }
            double Delta(Func<Gear, double> f) => f(item) - removed.Sum(f);
            double pool = Delta(g => g.V("base_maximum_life") * settings.LifeWeight +
                (LocalDefence(g, "shield") + g.V("base_maximum_energy_shield")) * settings.ShieldWeight + LocalDefence(g, "armour") * settings.ArmourWeight +
                LocalDefence(g, "evasion") * settings.EvasionWeight);
            double? ehp = c.Pool > 0 ? 1 + pool / c.Pool : null;
            double mitigationDelta = 0;
            bool mayRaiseEhp = false, mayLowerEhp = false;
            for (int i = 0; i < Elements.Length; i++)
            {
                var e = Elements[i];
                double res = Delta(g => g.V($"base_{e}_damage_resistance_%") + (i < 3 ? g.V("base_resist_all_elements_%") : 0));
                double cap = Delta(g => g.V($"base_maximum_{e}_damage_resistance_%"));
                if (settings.ResistWeight == 0 || (res == 0 && cap == 0)) continue;
                if (c.Res[i] is not int current)
                {
                    // Capping can erase a gain or loss. Changes of the same sign cannot reverse it.
                    mayRaiseEhp |= res > 0 || cap > 0;
                    mayLowerEhp |= res < 0 || cap < 0;
                    continue;
                }
                int limit = c.Caps[i] ?? 75;
                double before = Math.Min(current, limit), after = Math.Min(current + res, Math.Min(90, limit + cap));
                mitigationDelta += settings.ResistWeight * .16 * ((100 - after) / (100 - before) - 1);
            }
            double block = Delta(g => g.Base.Block * (1 + g.V("local_block_chance_+%") / 100) + g.V("local_additional_block_chance_%"));
            ehp = (ehp / Math.Max(.15, 1 + mitigationDelta - .004 * block) - 1) * 100;
            double ms = Delta(g => g.V("base_movement_velocity_+%") + g.Base.Penalty);
            double? dps = c.Skill == null ? null : Damage(item, target, removed, worn, c, settings);
            bool Unknown(Func<string, bool> affects) => item.Rolls.Keys.Concat(removed.SelectMany(g => g.Rolls.Keys))
                .Where(k => k.StartsWith('?') && affects(k)).Any(k => Delta(g => g.V(k)) != 0);
            if (Unknown(k => k.StartsWith("?*") || k.Contains("life") || k.Contains("shield") || k.Contains("armour") || k.Contains("resist") || k.Contains("block") || k.Contains("evasion"))) ehp = null;
            if (Unknown(k => k.StartsWith("?*") || k.Contains("damage") || k.Contains("critical") || k.Contains("speed") || k.Contains("skill"))) dps = null;
            foreach (var key in item.Rolls.Keys.Concat(removed.SelectMany(g => g.Rolls.Keys)).Distinct())
            {
                if (Delta(g => g.V(key)) == 0) continue;
                if (key.Contains("movement_") && key != "base_movement_velocity_+%" && !key.Contains("minion")) ms = double.NaN;
                if (key is "maximum_life_+%" or "maximum_energy_shield_+%" || key.Contains("damage_taken") ||
                    key.Contains("damage_shifted_to") || key.Contains("cannot_block")) ehp = null;
                if (c.Skill is { } skill && MightChangeUnmodelledDamage(key, skill, c.Totem)) dps = null;
            }
            double? movement = Unknown(k => k.StartsWith("?*") || k.Contains("movement")) ? null :
                !double.IsFinite(ms) ? null : ms == 0 ? 0 : ms * 100 / Math.Max(1, 100 + (c.Movement ?? worn.Values.OfType<Gear>().Sum(g => g.Base.Penalty + g.V("base_movement_velocity_+%"))));
            bool directionOnly = mayRaiseEhp || mayLowerEhp;
            if (directionOnly)
            {
                double threshold = Math.Max(0.000001, settings.Threshold);
                bool definiteGain = !mayLowerEhp && ehp >= threshold;
                bool definiteLoss = !mayRaiseEhp && ehp <= -threshold;
                if (!definiteGain && !definiteLoss) ehp = null;
            }
            return new(dps, ehp, movement, blocked, directionOnly && ehp.HasValue);
        }
    }

    private static bool MightChangeUnmodelledDamage(string key, Skill skill, bool totem)
    {
        bool minion = skill.UsesMinionDamage;
        if (key.Contains("minion") != minion && (minion || key.Contains("minion"))) return false;
        if (key.Contains("totem") && !totem && !skill.Tags.Contains("totem")) return false;
        if (key.Contains("attack") && !skill.Tags.Contains("attack") && !minion && !key.Contains("spell_and_attack")) return false;
        if (key.Contains("spell") && !skill.Tags.Contains("spell") && !key.Contains("spell_and_attack")) return false;
        return (key.Contains("damage") || key.Contains("critical") || key.Contains("cast_speed") || key.Contains("attack_speed")) &&
            (key.Contains("_while_") || key.Contains("_per_") || key.Contains("_if_") || key.Contains("_with_hits") || key.Contains("convert") ||
             key.Contains("_as_extra") || key.Contains("_final")) || minion && key.Contains("spirit");
    }

    private static double LocalDefence(Gear g, string type)
    {
        var (basis, flat, pct) = type switch
        {
            "armour" => (g.Base.Armour, "local_base_physical_damage_reduction_rating", "local_physical_damage_reduction_rating_+%"),
            "evasion" => (g.Base.Evasion, "local_base_evasion_rating", "local_evasion_rating_+%"),
            _ => (g.Base.Shield, "local_energy_shield", "local_energy_shield_+%")
        };
        double increased = g.V(pct) + g.V("local_armour_and_evasion_and_energy_shield_+%");
        if (type != "shield") increased += g.V("local_armour_and_evasion_+%");
        if (type != "armour") increased += g.V("local_evasion_and_energy_shield_+%");
        if (type != "evasion") increased += g.V("local_armour_and_energy_shield_+%");
        return (basis + g.V(flat)) * (1 + increased / 100);
    }

    private static double? Damage(Gear item, Slot target, List<Gear> removed, IReadOnlyDictionary<Slot, Gear?> worn, Character c, AdvisorSettings settings)
    {
        var tags = c.Skill!.Tags;
        bool minion = c.Skill.UsesMinionDamage, attack = tags.Contains("attack") && !minion, spell = tags.Contains("spell") && !minion;
        if (!attack && !spell && !minion) return null;
        var before = worn.Values.OfType<Gear>().ToArray();
        var after = before.ToList();
        foreach (var old in removed) after.Remove(old);
        after.Add(item);
        var main = worn.GetValueOrDefault(Slot.Main);
        if (attack && (!worn.ContainsKey(Slot.Main) || worn.GetValueOrDefault(Slot.Off) is { Slot: Slot.Main, Base.Time: > 0 })) return null;
        if (attack && target == Slot.Main && main?.Base.Class != item.Base.Class &&
            !(tags.Contains("bow") && item.Base.Class == "Bow") && !(tags.Contains("crossbow") && item.Base.Class == "Crossbow")) return null;
        double? Value(IEnumerable<Gear> all, Gear? weapon)
        {
            double Sum(string k) => all.Sum(g => g.V(k));
            bool totem = c.Totem || tags.Contains("totem");
            string category = minion ? "minion_damage_+%" : attack ? "attack_damage_+%" : "spell_damage_+%";
            double inc = minion ? Sum(category) : Sum("damage_+%") + Sum(category) +
                (totem ? Sum("totem_damage_+%") : 0);
            if (c.TotalDamage is int damage) inc += damage - before.Sum(g => g.V(category));
            double speed = minion ? Sum("minion_attack_and_cast_speed_+%") : Sum(attack ? "attack_speed_+%" : "base_cast_speed_+%");
            if (!minion && c.TotalSpeed is int rate) speed += rate - before.Sum(g => g.V(attack ? "attack_speed_+%" : "base_cast_speed_+%"));
            double level = Sum("all_skill_gem_level_+") + Sum(minion ? "minion_skill_gem_level_+" : attack ? "attack_skill_gem_level_+" : "spell_skill_gem_level_+");
            if (!minion && tags.Contains("minion")) level += Sum("minion_skill_gem_level_+");
            double crit = minion ? 0 : Sum("critical_strike_chance_+%") + (spell ? Sum("spell_critical_strike_chance_+%") : 0);
            double critChance = minion ? 0 : attack ? weapon?.Base.Crit ?? 0 : c.Skill.Crit;
            double baseHit = 1;
            if (attack && totem)
            {
                if (target is Slot.Main or Slot.Off || item.Rolls.Keys.Concat(removed.SelectMany(g => g.Rolls.Keys))
                    .Any(k => k.Contains("_added_") && k.Contains("damage"))) return null;
                critChance = 0;
            }
            else if (attack)
            {
                if (weapon == null || weapon.Base.Time <= 0) return null;
                if (tags.Contains("bow") && weapon.Base.Class != "Bow" || tags.Contains("crossbow") && weapon.Base.Class != "Crossbow") return null;
                baseHit = 0;
                foreach (var e in DamageTypes)
                {
                    double local = (weapon.V($"local_minimum_added_{e}_damage") + weapon.V($"local_maximum_added_{e}_damage")) / 2;
                    if (e == "physical") local = (local + (weapon.Base.Min + weapon.Base.Max) / 2) * (1 + weapon.V("local_physical_damage_+%") / 100);
                    double hit = local + (Sum($"attack_minimum_added_{e}_damage") + Sum($"attack_maximum_added_{e}_damage")) / 2;
                    baseHit += hit * (1 + settings.DamageWeight * (inc + Sum($"{e}_damage_+%") + ((e is "fire" or "cold" or "lightning") ? Sum("elemental_damage_+%") : 0)) / 100);
                }
                inc = 0;
                baseHit *= 1000 / weapon.Base.Time * (1 + weapon.V("local_attack_speed_+%") / 100);
                critChance *= 1 + weapon.V("local_critical_strike_chance_+%") / 100;
            }
            else if (spell)
            {
                var elements = DamageTypes.Where(tags.Contains).ToArray();
                if (elements.Length == 1) inc += Sum(elements[0] + "_damage_+%");
                if (elements.Length > 0 && elements.All(e => e is "fire" or "cold" or "lightning")) inc += Sum("elemental_damage_+%");
                foreach (var e in elements) level += Sum(e + "_spell_skill_gem_level_+") + Sum(e + "_skill_gem_level_+");
                double flat = DamageTypes.Sum(e => (Sum($"spell_minimum_added_{e}_damage") + Sum($"spell_maximum_added_{e}_damage")
                    + Sum($"spell_and_attack_minimum_added_{e}_damage") + Sum($"spell_and_attack_maximum_added_{e}_damage")) / 2);
                int grade = c.GemLevel + (int)level;
                if (c.GemLevel > 0 && grade >= 1 && grade <= c.Skill.Hits.Length && c.Skill.Hits[grade - 1] > 0)
                {
                    baseHit = c.Skill.Hits[grade - 1] + flat;
                    level = 0;
                }
                else if (flat != 0) return null;
            }
            double gained = minion ? 0 : DamageTypes.Sum(e => Sum("non_skill_base_all_damage_%_to_gain_as_" + e));
            return baseHit * (1 + gained / 100) * (1 + settings.DamageWeight * inc / 100) * (1 + settings.SkillSpeedWeight * speed / 100) * Math.Pow(1 + settings.GemWeight / 100, level) *
                (1 + Math.Clamp(critChance * (1 + crit / 100), 0, 100) / 100 * (1 + (Sum("base_critical_strike_multiplier_+") +
                    (spell ? Sum("base_spell_critical_strike_multiplier_+") : 0)) / 100));
        }
        var a = Value(before, main); var b = Value(after, target == Slot.Main ? item : main);
        return a > 0 && b >= 0 ? (b / a - 1) * 100 : null;
    }
}
