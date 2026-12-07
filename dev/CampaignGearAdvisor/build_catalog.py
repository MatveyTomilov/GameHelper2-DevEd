"""Build the offline catalogue from four RePoE PoE2 0.5.5.10 tables (release inputs)."""
import argparse
import gzip
import hashlib
import json
from pathlib import Path

HASHES = {
    "base_items": "e86a1919950682e4041cb96e599b7f217cc0ea584cd9a817acc9825d0789eed6",
    "mods": "a8c1b9049bad2f9d67b467d5379505e297214fd49623200b230392550a23ecf2",
    "skill_gems": "dd8cadab68eabc4d4b5bb9c7450fb3131d2d9ffe5ea17e795daf770ac62ec57d",
    "skills": "907cf036d82cb23825a4f8d6ceb630528a1126cb9f9a2011f776c8b0595ba3df",
}
CLASSES = set("Body Armour|Helmet|Gloves|Boots|Shield|Buckler|Focus|Quiver|Ring|Amulet|Belt|Bow|Crossbow|Spear|Staff|Warstaff|Talisman|Wand|Sceptre|Flail|Dagger|Claw|One Hand Mace|Two Hand Mace|One Hand Sword|Two Hand Sword|One Hand Axe|Two Hand Axe".split("|"))


def load(directory, name):
    data = (directory / (name + ".json")).read_bytes()
    if hashlib.sha256(data).hexdigest() != HASHES[name]:
        raise ValueError(f"{name}: source revision differs")
    return json.loads(data)


def gear(row):
    props = row.get("properties", {})
    req = row.get("requirements", {})

    def number(key):
        value = props.get(key, 0)
        return sum(value.values()) / len(value) if isinstance(value, dict) else value

    return dict(Name=row["name"], Class=row["item_class"], Level=req.get("level", 0),
                Str=req.get("strength", 0), Dex=req.get("dexterity", 0), Int=req.get("intelligence", 0),
                Armour=number("armour"), Evasion=number("evasion"), Shield=number("energy_shield"),
                Block=number("block"), Min=number("physical_damage_min"), Max=number("physical_damage_max"),
                Time=number("attack_time"), Crit=number("critical_strike_chance")/100, Penalty=number("movement_speed")/100)


def skill(gem, effect):
    active = effect.get("active_skill") or {}
    sets = effect.get("stat_sets") or [{}]
    first = sets[0]
    static = first.get("static") or {}
    indexes = [i for i, stat in enumerate(static.get("stats") or []) if stat["id"].startswith(("spell_minimum_base_", "spell_maximum_base_")) and stat["id"].endswith("_damage")]
    hits = []
    for level in range(1, 41):
        values = first.get("per_level", {}).get(str(level), {}).get("stats") or []
        hits.append(sum((values[i] or {}).get("value", 0) for i in indexes if i < len(values))/2)
    tags = sorted(set(gem.get("tags", [])) | {t.lower() for t in active.get("types", [])})
    return dict(Name=(gem.get("base_item") or {}).get("display_name") or active.get("display_name", ""),
                Tags=tags, Hits=hits if any(hits) else [], Crit=(static.get("crit_chance") or 0)/100)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tables", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    bases = {k: gear(v) for k,v in load(args.tables, "base_items").items() if v["item_class"] in CLASSES}
    mod_rows = load(args.tables, "mods")
    mods = {k: [s["id"] for s in v["stats"]] for k,v in mod_rows.items()
            if v["domain"] in ("item","desecrated","crafted","veiled")}
    levels = {k: int(v["required_level"] * 0.8) for k,v in mod_rows.items() if k in mods
              and v["generation_type"] in ("prefix", "suffix") and v.get("required_level", 0) > 0}
    effects = load(args.tables, "skills")
    skills, gems = {}, {}
    for path, gem in load(args.tables, "skill_gems").items():
        if gem.get("gem_type") == "support":
            continue
        granted = gem.get("grants_skills") or []
        if granted:
            gems[path] = granted[0]
        for name in granted:
            skills[name] = skill(gem, effects.get(name, {}))
    data = json.dumps(dict(Bases=bases, Mods=mods, Skills=skills, Gems=gems, AffixLevels=levels), ensure_ascii=False,
                      sort_keys=True, separators=(",", ":")).encode()
    args.output.write_bytes(gzip.compress(data, mtime=0))


if __name__ == "__main__":
    main()
