#!/usr/bin/env python3
"""Generate Client/Defaults/explicit_mods.tsv from client.db and Mod Finder's mods.tsv.

Usage:
    python tools/gen_explicit_mods.py --client-db ../WinClient/data/client.db \
        --mods-tsv modfinder/Client/mods.tsv --out Client/Defaults/explicit_mods.tsv

The table maps each explicit mod name to a stat group and its per-class tier (1 = best).
Classes are encoded as ItemClasses._row + 1, matching explicit_classes.tsv.

Mod Finder's mods.tsv carries stat groups and per-class tiers, but leaves the class as 0
("any") for influenced mods and has no entries for jewel/abyss-jewel domains in its class
tier lists. Those classes are resolved here from each mod's positive spawn-weight tags
(stripping the _elder/_shaper/_adjudicator/_eyrie/_basilisk/_crusader influence suffix).

HasExplicitMod matches by mod name, not by stat. A name shared by mods from different stat
groups on the same item class (influenced "The Elder's"/"Redeemer's", abyss "Heated", ...)
cannot identify the selected stat, so such names are left out instead of matching unrelated
items. Names are also omitted for minion-agnostic "you and your minions" reflect mods.
"""
import argparse
import json
import sqlite3
from collections import Counter, defaultdict
from pathlib import Path

# Encoded item class (ItemClasses._row + 1) -> classes for a spawn-weight tag.
TAG_CLASSES = {
    "helmet": [26], "body_armour": [25], "gloves": [23], "boots": [24],
    "ring": [6], "amulet": [5], "belt": [22], "quiver": [21], "shield": [27],
    "wand": [9], "sceptre": [33], "staff": [15], "warstaff": [58],
    "claw": [7], "dagger": [8], "rune_dagger": [57], "sword": [10, 11],
    "axe": [12], "mace": [13], "2h_sword": [16], "2h_axe": [17],
    "2h_mace": [18], "bow": [14],
    "weapon": [7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 33, 38, 57, 58],
    "one_hand_weapon": [7, 8, 9, 10, 11, 12, 13, 33, 57],
    "two_hand_weapon": [14, 15, 16, 17, 18, 58],
    "armour": [23, 24, 25, 26, 27],
    "str_armour": [23, 24, 25, 26, 27], "dex_armour": [23, 24, 25, 26, 27],
    "int_armour": [23, 24, 25, 26, 27], "str_dex_armour": [23, 24, 25, 26, 27],
    "str_int_armour": [23, 24, 25, 26, 27], "dex_int_armour": [23, 24, 25, 26, 27],
    "str_dex_int_armour": [25], "ward_armour": [23, 24, 26],
    "weapon_can_roll_minion_modifiers": [9],
    "focus_can_roll_minion_modifiers": [27],
    "ring_can_roll_minion_modifiers": [6],
    "unset_ring": [6], "fishing_rod": [38],
    "jewel": [42], "abyss_jewel": [51], "abyss_jewel_summoner": [51],
}
INFLUENCE_SUFFIXES = ("_elder", "_shaper", "_adjudicator", "_eyrie", "_basilisk", "_crusader")
# "you and your minions" damage reflection/immunity stats, not minion-build modifiers.
MINION_REFLECT_STATS = {11072, 11073, 22669, 22672}
MAX_TIER = 13

# Mod Finder group 28 contains every minion stat; these subgroups narrow it by Stats.Id.
MINION_GROUP = 28
MINION_DAMAGE_GROUP = 46
MINION_SPEED_GROUP = 47
MINION_LIFE_GROUP = 48
MINION_RESIST_GROUP = 49
MINION_CRIT_GROUP = 50
MINION_MOVE_GROUP = 51
MINION_DEFENCE_GROUP = 52
MINION_GEM_GROUP = 53
MINION_MISC_GROUP = 54
# Base-scoped: roll only on Ghastly Eye Jewel (abyss_jewel_summoner); their names also
# belong to non-minion abyss-jewel mods, so rules using them must require that base.
MINION_ADDED_PHYSICAL_GROUP = 55
MINION_ADDED_FIRE_GROUP = 56
MINION_ADDED_COLD_GROUP = 57
MINION_ADDED_LIGHTNING_GROUP = 58
MINION_ADDED_CHAOS_GROUP = 59


def minion_added_groups(stat_ids: list[str]) -> set[int]:
    groups = set()
    for stat in stat_ids:
        if "minion_global_minimum_added_physical" in stat or "minion_global_maximum_added_physical" in stat:
            groups.add(MINION_ADDED_PHYSICAL_GROUP)
        elif "minion_global_minimum_added_fire" in stat or "minion_global_maximum_added_fire" in stat:
            groups.add(MINION_ADDED_FIRE_GROUP)
        elif "minion_global_minimum_added_cold" in stat or "minion_global_maximum_added_cold" in stat:
            groups.add(MINION_ADDED_COLD_GROUP)
        elif "minion_global_minimum_added_lightning" in stat or "minion_global_maximum_added_lightning" in stat:
            groups.add(MINION_ADDED_LIGHTNING_GROUP)
        elif "minion_global_minimum_added_chaos" in stat or "minion_global_maximum_added_chaos" in stat:
            groups.add(MINION_ADDED_CHAOS_GROUP)
    return groups


def minion_subgroups(stat_ids: list[str]) -> set[int]:
    """Narrow the Mod Finder Minions group using the mod's Stats.dat Ids."""
    groups = set()
    for stat in stat_ids:
        if ("minion_damage" in stat or "minion_chance_to_deal_double_damage" in stat
                or "minion_global_minimum_added" in stat
                or "minion_global_maximum_added" in stat):
            groups.add(MINION_DAMAGE_GROUP)
        if ("minion_attack_speed" in stat or "minion_cast_speed" in stat
                or "minion_attack_and_cast_speed" in stat
                or "cast_speed_for_minion_skills" in stat):
            groups.add(MINION_SPEED_GROUP)
        if ("minion_maximum_life" in stat or "minion_life" in stat
                or "minions_recover" in stat):
            groups.add(MINION_LIFE_GROUP)
        if ("minion_elemental_resistance" in stat or "minion_chaos_resistance" in stat
                or "minion_maximum_all_elemental_resistances" in stat
                or "spectres_base_maximum_all_resistances" in stat):
            groups.add(MINION_RESIST_GROUP)
        if "minion_critical" in stat or "spectres_additional_base_critical" in stat:
            groups.add(MINION_CRIT_GROUP)
        if "minion_movement_speed" in stat:
            groups.add(MINION_MOVE_GROUP)
        if ("minion_additional_physical_damage_reduction" in stat
                or "minion_block" in stat or "minion_evasion" in stat):
            groups.add(MINION_DEFENCE_GROUP)
        if "minion_skill_gem_level" in stat or "socketed_minion_gem_level" in stat:
            groups.add(MINION_GEM_GROUP)
    if not groups:
        groups.add(MINION_MISC_GROUP)
    return groups


def resolve_tag(tag: str) -> list[int]:
    for suffix in INFLUENCE_SUFFIXES:
        if tag.endswith(suffix):
            tag = tag[:-len(suffix)]
            break
    return TAG_CLASSES.get(tag, [])


def parse_mods_tsv(path: Path) -> dict[str, list[str]]:
    tsv = {}
    for line in path.read_text(encoding="utf-8").splitlines():
        if line.startswith("M\t"):
            fields = line.split("\t")
            if len(fields) >= 4:
                tsv[fields[1]] = fields
    return tsv


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--client-db", type=Path, required=True)
    parser.add_argument("--mods-tsv", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()

    con = sqlite3.connect(f"file:{args.client_db.as_posix()}?mode=ro", uri=True)
    stock_mod_rows = con.execute("select count(*) from Mods").fetchone()[0]
    tags = {row[0]: row[1] for row in con.execute("select _row, Id from Tags")}
    stats = {row[0]: row[1] for row in con.execute("select _row, Id from Stats")}
    mods = {row[0]: row for row in con.execute(
        "select Id, Name, GenerationType, Domain, StatsKey1, StatsKey2, StatsKey3, StatsKey4, "
        "StatsKey5, StatsKey6, StatsKey7, StatsKey8, SpawnWeight_TagsKeys, SpawnWeight_Values "
        "from Mods")}
    tsv = parse_mods_tsv(args.mods_tsv)

    # (name, groups, {class: tier}) for each explicit prefix/suffix with a positive spawn weight.
    records = []
    scoped_entries = defaultdict(dict)  # (name, group) -> {class: tier} on Ghastly Eye Jewel only
    for mid, fields in tsv.items():
        row = mods.get(mid)
        if not row or row[2] not in (1, 2):
            continue
        name = (row[1] or "").strip()
        if not name:
            continue
        groups = {int(part) for part in fields[2].split(",")
                  if part.strip().isdigit() and 0 <= int(part) <= 44}
        stat_ids = [stats[key] for key in row[4:12] if key and key in stats]
        if MINION_GROUP in groups and set(row[4:12]) & MINION_REFLECT_STATS:
            groups.discard(MINION_GROUP)
        if MINION_GROUP in groups:
            groups.update(minion_subgroups(stat_ids))
        if not groups:
            continue
        explicit, wildcard = [], []
        for part in fields[3].split(";"):
            if ":" not in part:
                continue
            tier_text, class_text = part.split(":", 1)
            if not tier_text.isdigit():
                continue
            classes = [int(x) for x in class_text.split(",") if x.isdigit()]
            if not classes:
                continue
            if classes[0] == 0:
                wildcard.append(int(tier_text))
            else:
                explicit.append((int(tier_text), classes))
        if not explicit and not wildcard:
            continue
        weight_keys = json.loads(row[12] or "[]")
        weight_values = json.loads(row[13] or "[]")
        if not any(v > 0 for v in weight_values):
            continue
        positive_tags = [tags.get(k, str(k)) for k, v in zip(weight_keys, weight_values)
                         if v > 0 and k]
        class_tier = {}
        if wildcard:
            mapped = set()
            for tag in positive_tags:
                mapped.update(resolve_tag(tag))
            for cls in mapped:
                class_tier[cls] = min(wildcard)
        for tier, classes in explicit:
            for cls in classes:
                class_tier[cls] = min(class_tier.get(cls, 99), tier)
        if not class_tier:
            continue
        if "abyss_jewel_summoner" in positive_tags:
            for added_group in minion_added_groups(stat_ids):
                for cls, tier in class_tier.items():
                    scoped_entries[(name, added_group)][cls] = min(
                        scoped_entries[(name, added_group)].get(cls, 99), tier)
        records.append((mid, name, frozenset(groups), class_tier))

    by_class_name = defaultdict(lambda: defaultdict(list))
    for _, name, groups, class_tier in records:
        for cls, tier in class_tier.items():
            if tier <= MAX_TIER:
                by_class_name[cls][name].append((groups, tier))

    entries = defaultdict(dict)  # (name, group) -> {class: effective tier}
    dropped = Counter()
    for cls, names in by_class_name.items():
        for name, recs in names.items():
            all_groups = [groups for groups, _ in recs]
            tiers_by_group = defaultdict(list)
            for groups, tier in recs:
                for group in groups:
                    tiers_by_group[group].append(tier)
            for group, tiers in tiers_by_group.items():
                if not all(group in groups for groups in all_groups):
                    dropped[group] += 1
                    continue
                entries[(name, group)][cls] = max(tiers)

    for key, class_tiers in scoped_entries.items():
        for cls, tier in class_tiers.items():
            entries[key][cls] = min(entries[key].get(cls, 99), tier)

    lines = [f"# stock_mod_rows={stock_mod_rows}"]
    for name, group in sorted(entries, key=lambda key: (key[1], key[0].lower(), key[0])):
        by_tier = defaultdict(list)
        for cls, tier in entries[(name, group)].items():
            by_tier[tier].append(cls)
        tier_text = ";".join(f"{tier}:{','.join(str(c) for c in sorted(classes))}"
                             for tier, classes in sorted(by_tier.items()))
        clean = name.replace("\t", " ").replace("\n", " ").replace("\r", " ")
        lines.append(f"{clean}\t{group}\t{tier_text}")
    args.out.write_text("\n".join(lines) + "\n", encoding="utf-8")
    print(f"records={len(records)} entries={len(lines) - 1} "
          f"names={len({name for name, _ in entries})} dropped={sum(dropped.values())}")


if __name__ == "__main__":
    main()
