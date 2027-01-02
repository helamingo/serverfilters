#!/usr/bin/env python3
"""Generate Client/Defaults/gem_types.tsv from client.db for the Quick Rule Gem type selector.

Usage:
    python tools/gen_gem_types.py --client-db ../WinClient/data/client.db \
        --out Client/Defaults/gem_types.tsv

Each row is `key<TAB>gem base name<TAB>...`: the Skill Gems whose GemEffects rows carry
the corresponding GemTags tag. `elemental` is the union of fire/cold/lightning.
"""
import argparse
import json
import sqlite3
from collections import defaultdict
from pathlib import Path

# Keys offered by the client (order is sorted alphabetically by key in the file).
CATEGORY_TAGS = {
    "area": "area",
    "attack": "attack",
    "aura": "aura",
    "banner": "banner",
    "blink": "blink",
    "bow": "bow",
    "brand": "brand",
    "chaos": "chaos",
    "channelling": "channelling",
    "cold": "cold",
    "curse": "curse",
    "duration": "duration",
    "fire": "fire",
    "golem": "golem",
    "guard": "guard",
    "herald": "herald",
    "hex": "hex",
    "lightning": "lightning",
    "link": "link",
    "mark": "mark",
    "melee": "melee",
    "mine": "mine",
    "minion": "minion",
    "movement": "movement",
    "nova": "nova",
    "orb": "orb",
    "physical": "physical",
    "projectile": "projectile",
    "retaliation": "retaliation",
    "slam": "slam",
    "spell": "spell",
    "strike": "strike",
    "support": "support",
    "totem": "totem",
    "trap": "trap",
    "travel": "travel",
    "vaal": "vaal",
    "warcry": "warcry",
}


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--client-db", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()

    con = sqlite3.connect(f"file:{args.client_db.as_posix()}?mode=ro", uri=True)
    base_names = {row[0]: row[1] for row in con.execute("select _row, Name from BaseItemTypes")}
    effect_tags = {row[0]: row[1] for row in con.execute("select _row, GemTags from GemEffects")}
    tags = {row[0]: row[1] for row in con.execute("select _row, Id from GemTags")}
    by_tag = defaultdict(set)
    for base_key, variants in con.execute("select BaseItemTypesKey, GemVariants from SkillGems"):
        name = (base_names.get(base_key) or "").strip()
        if not name or not name[0].isalnum() or name.startswith("[DNT"):
            continue
        for effect in json.loads(variants or "[]"):
            for tag_key in json.loads(effect_tags.get(effect) or "[]"):
                tag = tags.get(tag_key)
                if tag:
                    by_tag[tag].add(name)

    rows = []
    for key, tag in CATEGORY_TAGS.items():
        names = sorted(by_tag.get(tag, ()))
        if names:
            rows.append((key, names))
    if by_tag.get("fire") or by_tag.get("cold") or by_tag.get("lightning"):
        elemental = sorted(by_tag.get("fire", set()) | by_tag.get("cold", set())
                           | by_tag.get("lightning", set()))
        rows.append(("elemental", elemental))
    rows.sort(key=lambda row: row[0])

    lines = ["# generated from client.db"]
    for key, names in rows:
        clean = [name.replace("\t", " ").replace("\r", " ").replace("\n", " ") for name in names]
        lines.append(key + "\t" + "\t".join(clean))
    args.out.write_text("\n".join(lines) + "\n", encoding="utf-8")
    print(f"gem_types={len(rows)} names={sum(len(names) for _, names in rows)}")


if __name__ == "__main__":
    main()
