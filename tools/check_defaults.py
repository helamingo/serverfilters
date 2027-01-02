#!/usr/bin/env python3
"""Validate the committed Client/Defaults tables without needing client.db.

Usage: python tools/check_defaults.py
"""
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
CLIENT_SOURCE = ROOT / "Client" / "ServerFiltersClientMod.cs"
MODS_TSV = ROOT / "Client" / "Defaults" / "explicit_mods.tsv"
CLASSES_TSV = ROOT / "Client" / "Defaults" / "explicit_classes.tsv"
BASES_TSV = ROOT / "Client" / "Defaults" / "explicit_bases.tsv"
GEM_TYPES_TSV = ROOT / "Client" / "Defaults" / "gem_types.tsv"
SETTINGS_JSON = ROOT / "settings.json"


def fail(message: str) -> None:
    raise SystemExit(f"FAIL: {message}")


def main() -> None:
    source = CLIENT_SOURCE.read_text(encoding="utf-8")
    match = re.search(r"static readonly string\[\] QuickClasses\s*=\s*\[(.*?)\];", source, re.S)
    if not match:
        fail("QuickClasses not found")
    quick_labels = re.findall(r'"([^"]*)"', match.group(1))
    if len(quick_labels) < 40:
        fail(f"unexpected QuickClasses count {len(quick_labels)}")
    quick_count = len(quick_labels)

    valid_classes = set()
    for line in CLASSES_TSV.read_text(encoding="utf-8").splitlines():
        if not line or line.startswith("#"):
            continue
        parts = line.split("\t")
        if len(parts) < 2 or not parts[0].isdigit() or not parts[1].isdigit():
            fail(f"bad explicit_classes row {line!r}")
        if not 1 <= int(parts[0]) < quick_count:
            fail(f"class quick index out of range: {parts[0]}")
        valid_classes.add(int(parts[1]))
    if not valid_classes:
        fail("explicit_classes.tsv has no rows")

    lines = MODS_TSV.read_text(encoding="utf-8").splitlines()
    if not lines or not lines[0].startswith("# stock_mod_rows="):
        fail("explicit_mods.tsv is missing the stock_mod_rows header")
    try:
        stock_rows = int(lines[0].split("=", 1)[1])
    except ValueError:
        fail("stock_mod_rows is not an integer")
    if stock_rows < 1000:
        fail(f"stock_mod_rows too small: {stock_rows}")

    influence_expected = {
        77: {"The Shaper's", "of Shaping", "Elevated Shaper's", "of Elevated Shaping"},
        78: {"The Elder's", "of the Elder", "Elevated Elder's", "of the Elevated Elder"},
        79: {"Crusader's", "of the Crusade", "Elevated Crusader's", "of the Elevated Crusade"},
        80: {"Redeemer's", "of Redemption", "Elevated Redeemer's", "of Elevated Redemption"},
        81: {"Hunter's", "of the Hunt", "Elevated Hunter's", "of the Elevated Hunt"},
        82: {"Warlord's", "of the Conquest", "Elevated Warlord's", "of the Elevated Conquest"},
    }
    influence_core = {77: {"The Shaper's", "of Shaping"}, 78: {"The Elder's", "of the Elder"},
                      79: {"Crusader's", "of the Crusade"}, 80: {"Redeemer's", "of Redemption"},
                      81: {"Hunter's", "of the Hunt"}, 82: {"Warlord's", "of the Conquest"}}
    influence_names = {}
    seen_name_group = set()
    group_classes = {}
    names = set()
    groups = set()
    entry_count = 0
    for number, line in enumerate(lines[1:], 2):
        if not line or line.startswith("#"):
            continue
        parts = line.split("\t")
        if len(parts) != 3:
            fail(f"line {number}: expected 3 tab-separated columns")
        name, group_text, tiers_text = parts
        if not name.strip() or name != name.strip():
            fail(f"line {number}: bad name {name!r}")
        if not group_text.isdigit():
            fail(f"line {number}: bad group {group_text!r}")
        group = int(group_text)
        if not 0 <= group <= 83:
            fail(f"line {number}: group out of range {group}")
        if group in influence_expected:
            if name not in influence_expected[group]:
                fail(f"line {number}: non-influence name {name!r} in influence group {group}")
            influence_names.setdefault(group, set()).add(name)
        if (name, group) in seen_name_group:
            fail(f"line {number}: duplicate name/group {name!r}/{group}")
        seen_name_group.add((name, group))
        entry_count += 1
        names.add(name)
        groups.add(group)
        previous_tier = 0
        classes = set()
        for tier_part in tiers_text.split(";"):
            if ":" not in tier_part:
                fail(f"line {number}: bad tier part {tier_part!r}")
            tier_text, class_text = tier_part.split(":", 1)
            if not tier_text.isdigit() or not 1 <= int(tier_text) <= 13:
                fail(f"line {number}: bad tier {tier_text!r}")
            tier = int(tier_text)
            if tier <= previous_tier:
                fail(f"line {number}: tiers are not strictly ascending")
            previous_tier = tier
            class_ids = class_text.split(",")
            if not class_ids:
                fail(f"line {number}: empty class list")
            parsed_ids = []
            for cid in class_ids:
                if not cid.isdigit() or not 1 <= int(cid) <= 103:
                    fail(f"line {number}: unknown class id {cid!r}")
                parsed_ids.append(int(cid))
                if group >= 55 and group <= 59 and int(cid) != 51:
                    fail(f"line {number}: base-scoped group {group} has non-abyss class {cid}")
                expected_classes = {73: {6}, 74: {9}, 75: {27}, 76: {42}}.get(group)
                if expected_classes is not None and int(cid) not in expected_classes:
                    fail(f"line {number}: scoped group {group} has class {cid}")
            if parsed_ids != sorted(set(parsed_ids)):
                fail(f"line {number}: class ids are not sorted/unique")
            classes.update(parsed_ids)
        group_classes[(name, group)] = classes
    for (name, group), classes in group_classes.items():
        if 46 <= group <= 54:
            minion_classes = group_classes.get((name, 28))
            if minion_classes is None or not classes <= minion_classes:
                fail(f"minion subgroup {group} {name!r} is not a subset of group 28")
        if 70 <= group <= 72:
            ailment_classes = group_classes.get((name, 62))
            if ailment_classes is None or not classes <= ailment_classes:
                fail(f"minion ailment subgroup {group} {name!r} is not a subset of group 62")
    for group, required in influence_core.items():
        if not required <= influence_names.get(group, set()):
            fail(f"influence group {group} is missing core names {sorted(required - influence_names.get(group, set()))}")
    if entry_count < 500:
        fail(f"too few explicit mod entries: {entry_count}")

    base_lines = BASES_TSV.read_text(encoding="utf-8").splitlines()
    if not base_lines or not base_lines[0].startswith("# generated from client.db"):
        fail("explicit_bases.tsv has no generated header")
    seen_bases = set()
    for number, line in enumerate(base_lines[1:], 2):
        if not line or line.startswith("#"):
            continue
        parts = line.split("\t")
        if len(parts) != 2:
            fail(f"bases line {number}: expected 2 columns")
        name, mask_text = parts
        if not name or name in seen_bases:
            fail(f"bases line {number}: bad or duplicate name {name!r}")
        seen_bases.add(name)
        if not mask_text.isdigit() or int(mask_text) <= 0:
            fail(f"bases line {number}: bad mask {mask_text!r}")
        mask = int(mask_text)
        if mask >> quick_count:
            fail(f"bases line {number}: mask has class bit outside QuickClasses")
    if len(seen_bases) < 1000:
        fail(f"too few bases: {len(seen_bases)}")
    astral = dict(line.split("\t") for line in base_lines[1:] if "\t" in line).get("Astral Plate")
    if astral is None or not (int(astral) & (1 << quick_labels.index("Body Armours"))):
        fail("Astral Plate is missing its Body Armours class bit")

    gem_lines = GEM_TYPES_TSV.read_text(encoding="utf-8").splitlines()
    if not gem_lines or not gem_lines[0].startswith("# generated from client.db"):
        fail("gem_types.tsv has no generated header")
    gem_keys = set()
    gem_names = set()
    for number, line in enumerate(gem_lines[1:], 2):
        if not line or line.startswith("#"):
            continue
        parts = line.split("\t")
        key = parts[0]
        if not key or key in gem_keys:
            fail(f"gem_types line {number}: bad or duplicate key {key!r}")
        gem_keys.add(key)
        if len(parts) < 2:
            fail(f"gem_types line {number}: no gem names")
        gem_names.update(parts[1:])
    for required in ("minion", "elemental", "spell", "support"):
        if required not in gem_keys:
            fail(f"gem_types.tsv missing {required!r}")
    for required in ("Raise Zombie", "Summon Skeletons"):
        if required not in gem_names:
            fail(f"gem_types.tsv missing gem {required!r}")

    if not SETTINGS_JSON.is_file():
        fail("settings.json is missing")
    try:
        settings_doc = json.loads(SETTINGS_JSON.read_text(encoding="utf-8"))
    except json.JSONDecodeError as error:
        fail(f"settings.json is not valid JSON: {error}")
    declarations = settings_doc.get("settings") if isinstance(settings_doc, dict) else None
    admins = declarations.get("catalogAdminAccounts") if isinstance(declarations, dict) else None
    if not isinstance(admins, dict) or admins.get("type") != "list" or admins.get("default") != []:
        fail("settings.json must declare catalogAdminAccounts as a list defaulting to []")
    item = admins.get("item")
    if not isinstance(item, dict) or item.get("type") != "text" or not isinstance(item.get("minLength"), int) \
            or item["minLength"] < 1 or not isinstance(item.get("maxLength"), int) or item["maxLength"] < 1:
        fail("settings.json catalogAdminAccounts needs a non-empty text item declaration")

    print(f"ok: explicit_mods entries={entry_count} names={len(names)} groups={len(groups)} "
          f"stock_rows={stock_rows}; explicit_bases={len(seen_bases)}; "
          f"gem_types={len(gem_keys)}; classes={quick_count}")


if __name__ == "__main__":
    main()
