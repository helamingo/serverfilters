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
    "necropolis_boots": [24], "necropolis_gloves": [23],
    "necropolis_body_armour": [25], "necropolis_helmet": [26],
    "str_shield": [27], "str_dex_shield": [27], "str_int_shield": [27],
    "dex_shield": [27], "dex_int_shield": [27], "focus": [27],
    "deepwater_sword": [10], "deepwater_hazard_belt": [22],
    "attack_staff": [15, 58], "ranged": [9, 14, 21],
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
WARD_GROUP = 61
MINION_AILMENTS_GROUP = 62
SPELL_GEM_LEVELS_GROUP = 63
SOCKETED_GEM_LEVELS_GROUP = 64
ELEMENTAL_GEM_LEVELS_GROUP = 65
CHAOS_GEM_LEVELS_GROUP = 66
PHYSICAL_GEM_LEVELS_GROUP = 67
ATTACK_GEM_LEVELS_GROUP = 68
SUPPORT_AURA_GEM_LEVELS_GROUP = 69
MINION_POISON_GROUP = 70
MINION_IGNITE_GROUP = 71
MINION_BLEED_GROUP = 72
GOOD_EXPLICIT_GROUP = 83
GOOD_EXPLICIT_SOURCES = {0, 2, 3, 4, 8, 9, 11, 12, 13, 14, 15, 16, 17, 18}
RING_MINION_GROUP = 73
WAND_MINION_GROUP = 74
FOCUS_MINION_GROUP = 75
CLUSTER_MINION_GROUP = 76
INFLUENCE_GROUPS = {0: 77, 1: 78, 2: 79, 3: 80, 4: 81, 5: 82}
CLUSTER_BASES_CLASS = 42  # ItemClasses: Jewels (cluster jewel bases are classed as Jewels)
# New 3.29 ward mods are absent from Mod Finder; classify their stats explicitly.
WARD_STATS = {"local_ward", "local_ward_+%", "ward_delay_recovery_+%"}
# Extra stat -> group overrides for new stats with unambiguous meaning.
STAT_GROUP_OVERRIDES = {"resist_all_%": {10}}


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
        if "minions_chance_to_poison_on_hit" in stat:
            groups.add(MINION_AILMENTS_GROUP)
            groups.add(MINION_POISON_GROUP)
        if "minion_chance_to_ignite" in stat:
            groups.add(MINION_AILMENTS_GROUP)
            groups.add(MINION_IGNITE_GROUP)
        if "minion_bleed_on_hit" in stat:
            groups.add(MINION_AILMENTS_GROUP)
            groups.add(MINION_BLEED_GROUP)
    if not groups:
        groups.add(MINION_MISC_GROUP)
    return groups


def gem_level_groups(stat_ids: list[str]) -> set[int]:
    """Split gem-level mods into concrete gem types (Minion Gem Levels stays group 53)."""
    groups = set()
    for stat in stat_ids:
        if "gem_level" not in stat:
            continue
        if "local_socketed_" in stat:
            groups.add(SOCKETED_GEM_LEVELS_GROUP)
        if "spell" in stat:
            groups.add(SPELL_GEM_LEVELS_GROUP)
        if "fire" in stat or "cold" in stat or "lightning" in stat:
            groups.add(ELEMENTAL_GEM_LEVELS_GROUP)
        if "chaos" in stat:
            groups.add(CHAOS_GEM_LEVELS_GROUP)
        if "physical" in stat:
            groups.add(PHYSICAL_GEM_LEVELS_GROUP)
        if any(part in stat for part in ("melee", "bow", "trap", "mine", "attack")):
            groups.add(ATTACK_GEM_LEVELS_GROUP)
        if any(part in stat for part in ("support_gem_level", "aura_gem_level",
                                         "curse_gem_level", "active_skill_gem_level")):
            groups.add(SUPPORT_AURA_GEM_LEVELS_GROUP)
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


def parse_existing_table(path: Path) -> dict[str, set[int]]:
    """Reads name -> groups from an existing generated table as a stat-group seed."""
    names = defaultdict(set)
    if not path.is_file():
        return names
    for line in path.read_text(encoding="utf-8").splitlines():
        if not line or line.startswith("#"):
            continue
        parts = line.split("\t")
        if len(parts) < 2 or not parts[1].isdigit():
            continue
        names[parts[0]].add(int(parts[1]))
    return names


def parse_existing_entries(path: Path) -> dict[tuple[str, int], dict[int, int]]:
    """Reads full existing entries (name, group) -> {class: tier} for standalone regeneration."""
    entries: dict[tuple[str, int], dict[int, int]] = defaultdict(dict)
    if not path.is_file():
        return entries
    for line in path.read_text(encoding="utf-8").splitlines():
        if not line or line.startswith("#"):
            continue
        parts = line.split("\t")
        if len(parts) != 3 or not parts[1].isdigit():
            continue
        name, group = parts[0], int(parts[1])
        for tier_part in parts[2].split(";"):
            if ":" not in tier_part:
                continue
            tier_text, class_text = tier_part.split(":", 1)
            if not tier_text.isdigit():
                continue
            tier = int(tier_text)
            for cls_text in class_text.split(","):
                if cls_text.isdigit():
                    entries[(name, group)][int(cls_text)] = tier
    return entries


def add_scoped_entries(name, row, positive_tags, class_tier, scoped_entries):
    def add(group: int, allowed_classes: set[int]):
        for cls, tier in class_tier.items():
            if cls not in allowed_classes:
                continue
            slot = scoped_entries[(name, group)]
            slot[cls] = min(slot.get(cls, 99), tier)

    if "ring_can_roll_minion_modifiers" in positive_tags:
        add(RING_MINION_GROUP, {6})
    if "weapon_can_roll_minion_modifiers" in positive_tags:
        add(WAND_MINION_GROUP, {9})
    if "focus_can_roll_minion_modifiers" in positive_tags:
        add(FOCUS_MINION_GROUP, {27})
    influence = row[16]
    if row[3] == 1 and influence in INFLUENCE_GROUPS:
        group = INFLUENCE_GROUPS[influence]
        for cls, tier in class_tier.items():
            slot = scoped_entries[(name, group)]
            slot[cls] = min(slot.get(cls, 99), tier)


def stat_group_map_from_names(mods, stats, names: dict[str, set[int]]) -> dict[str, set[int]]:
    """Conservative stat -> group seed for standalone mode.

    Only mod names that belong to exactly one ordinary stat group (0..44) vote;
    multi-stat hybrids, influenced/scoped groups and derived groups are skipped so
    a shared stat (e.g. flask effect) cannot leak unrelated groups onto other mods.
    A stat with conflicting single-group names is left unmapped.
    """
    candidates = defaultdict(set)
    for row in mods.values():
        if row[2] not in (1, 2) or row[3] != 1:
            continue
        name = (row[1] or "").strip()
        groups = names.get(name)
        if not groups or len(groups) != 1:
            continue
        group = next(iter(groups))
        if not 0 <= group <= 44:
            continue
        stat_ids = [stats[key] for key in row[4:12] if key and key in stats]
        for stat in stat_ids:
            candidates[stat].add(group)
    return {stat: {group} for stat, groups in candidates.items()
            if len(groups) == 1 for group in groups}





def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--client-db", type=Path, required=True)
    parser.add_argument("--mods-tsv", type=Path,
                        help="optional Mod Finder mods.tsv; without it stat groups are seeded from --out and heuristics")
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()

    con = sqlite3.connect(f"file:{args.client_db.as_posix()}?mode=ro", uri=True)
    stock_mod_rows = con.execute("select count(*) from Mods").fetchone()[0]
    tags = {row[0]: row[1] for row in con.execute("select _row, Id from Tags")}
    stats = {row[0]: row[1] for row in con.execute("select _row, Id from Stats")}
    mods = {row[0]: row for row in con.execute(
        "select Id, Name, GenerationType, Domain, StatsKey1, StatsKey2, StatsKey3, StatsKey4, "
        "StatsKey5, StatsKey6, StatsKey7, StatsKey8, SpawnWeight_TagsKeys, SpawnWeight_Values, "
        "Level, ModTypeKey, InfluenceTypes, IsEssenceOnlyModifier from Mods")}
    tsv = parse_mods_tsv(args.mods_tsv) if args.mods_tsv else {}

    # (name, groups, {class: tier}) for each explicit prefix/suffix with a positive spawn weight.
    records = []
    tsv_mod_names = set()
    standalone = args.mods_tsv is None
    scoped_entries = defaultdict(dict)  # (name, group) -> {class: tier}
    seed_path = args.out
    if standalone and not seed_path.is_file():
        # A fresh --out path still seeds stat groups from the committed table.
        seed_path = Path(__file__).resolve().parents[1] / "Client" / "Defaults" / "explicit_mods.tsv"
    baseline_entries = parse_existing_entries(seed_path) if standalone else {}
    for mid, fields in tsv.items():
        tsv_row = mods.get(mid)
        if tsv_row and tsv_row[2] in (1, 2):
            tsv_name = (tsv_row[1] or "").strip()
            if tsv_name:
                tsv_mod_names.add(tsv_name)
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
        groups.update(gem_level_groups(stat_ids))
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
        add_scoped_entries(name, row, positive_tags, class_tier, scoped_entries)
        records.append((mid, name, frozenset(groups), class_tier))

    # Fallback coverage for explicit mods missing from Mod Finder's mods.tsv:
    # learn stat -> group sets from the Mod Finder rows, classify missing mods from
    # their Stats.Id / SpawnWeight tags and rank tiers by Level within ModTypeKey.
    stat_group_sets = defaultdict(Counter)
    for mid, fields in tsv.items():
        row = mods.get(mid)
        if not row or row[2] not in (1, 2):
            continue
        groups = frozenset(int(part) for part in fields[2].split(",")
                           if part.strip().isdigit() and 0 <= int(part) <= 44)
        if not groups:
            continue
        for key in row[4:12]:
            if key in stats:
                stat_group_sets[stats[key]][groups] += 1
    confident_stats = {}
    for stat, counts in stat_group_sets.items():
        total = sum(counts.values())
        groups, count = counts.most_common(1)[0]
        if count >= 3 and count / total >= 0.9:
            confident_stats[stat] = set(groups)
    for stat in WARD_STATS:
        confident_stats[stat] = {WARD_GROUP}
    for stat, groups in STAT_GROUP_OVERRIDES.items():
        confident_stats[stat] = set(groups)
    # Standalone generation (no Mod Finder): seed stat -> group from the committed table
    # being regenerated, so client.db is the source for mods/tiers/classes while the
    # existing table supplies stat grouping. Unknown stats fall back to token heuristics.
    existing_names = parse_existing_table(seed_path) if standalone else {}
    if existing_names:
        for stat, groups in stat_group_map_from_names(mods, stats, existing_names).items():
            if stat not in confident_stats:
                confident_stats[stat] = set(groups)
            else:
                confident_stats[stat].update(groups)

    family_levels = defaultdict(set)
    for row in mods.values():
        if row[2] not in (1, 2):
            continue
        if row[15] is None or row[14] is None:
            continue
        family_levels[row[15]].add(row[14])
    fallback_tier = {}
    for family, levels in family_levels.items():
        for index, level in enumerate(sorted(levels, reverse=True)):
            fallback_tier[(family, level)] = min(index + 1, MAX_TIER)

    fallback_used = 0
    for mid, row in mods.items():
        if row[2] not in (1, 2) or row[3] != 1:
            continue
        name = (row[1] or "").strip()
        if not name or name in tsv_mod_names:
            continue
        if standalone and name in existing_names:
            continue
        if standalone and (name, 0) in baseline_entries:
            continue
        weight_keys = json.loads(row[12] or "[]")
        weight_values = json.loads(row[13] or "[]")
        positive_tags = [tags.get(key, str(key)) for key, value in zip(weight_keys, weight_values)
                         if value > 0 and key]
        if not positive_tags:
            continue
        classes = set()
        for tag in positive_tags:
            classes.update(resolve_tag(tag))
            if tag in TAG_CLASSES:
                classes.update(TAG_CLASSES[tag])
        if not classes:
            continue
        stat_ids = [stats[key] for key in row[4:12] if key and key in stats]
        if not stat_ids:
            continue
        groups = set()
        for stat in stat_ids:
            groups.update(confident_stats.get(stat, set()))
        groups.discard(MINION_GROUP)
        if any("minion" in stat or stat.startswith(("raise_", "summon_", "spectres_"))
               for stat in stat_ids):
            groups.add(MINION_GROUP)
            groups.update(minion_subgroups(stat_ids))
        groups.update(gem_level_groups(stat_ids))
        if not groups:
            continue
        tier = fallback_tier.get((row[15], row[14]), MAX_TIER)
        class_tier = {cls: tier for cls in classes}
        add_scoped_entries(name, row, positive_tags, class_tier, scoped_entries)
        records.append((mid, name, frozenset(groups), class_tier))
        fallback_used += 1

    # Cluster jewel explicit modifiers (domain 21) are outside Mod Finder's item domains.
    cluster_used = 0
    for mid, row in mods.items():
        if row[2] not in (1, 2) or row[3] != 21:
            continue
        name = (row[1] or "").strip()
        if not name or row[15] is None or row[14] is None:
            continue
        weight_keys = json.loads(row[12] or "[]")
        weight_values = json.loads(row[13] or "[]")
        if not any(v > 0 for v in weight_values):
            continue
        stat_ids = [stats[key] for key in row[4:12] if key and key in stats]
        if not stat_ids or not any("minion" in stat for stat in stat_ids):
            continue
        tier = fallback_tier.get((row[15], row[14]), MAX_TIER)
        groups = {MINION_GROUP} | minion_subgroups(stat_ids)
        records.append((mid, name, frozenset(groups), {CLUSTER_BASES_CLASS: tier}))
        slot = scoped_entries[(name, CLUSTER_MINION_GROUP)]
        slot[CLUSTER_BASES_CLASS] = min(slot.get(CLUSTER_BASES_CLASS, 99), tier)
        cluster_used += 1

    by_class_name = defaultdict(lambda: defaultdict(list))
    for _, name, groups, class_tier in records:
        for cls, tier in class_tier.items():
            if tier <= MAX_TIER:
                by_class_name[cls][name].append((groups, tier))

    entries = defaultdict(dict)  # (name, group) -> {class: effective tier}
    for key, class_tiers in baseline_entries.items():
        entries[key] = dict(class_tiers)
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

    # Combined "good explicit" group for "2+ good explicits" rules (Life/ES/defences/
    # attributes/movement/resistances/speed/crit/accuracy mod names across classes).
    for (name, group), class_tiers in list(entries.items()):
        if group not in GOOD_EXPLICIT_SOURCES:
            continue
        target = entries[(name, GOOD_EXPLICIT_GROUP)]
        for cls, tier in class_tiers.items():
            target[cls] = min(target.get(cls, 99), tier)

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
    print(f"records={len(records)} fallback_mods={fallback_used} cluster_mods={cluster_used} "
          f"entries={len(lines) - 1} names={len({name for name, _ in entries})} "
          f"dropped={sum(dropped.values())}")


if __name__ == "__main__":
    main()
