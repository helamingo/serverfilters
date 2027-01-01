#!/usr/bin/env python3
"""Generate Client/Defaults/explicit_bases.tsv from client.db for the base picker.

Usage:
    python tools/gen_explicit_bases.py --client-db ../WinClient/data/client.db \
        --out Client/Defaults/explicit_bases.tsv

Each row is `base name<TAB>class mask`: a 64-bit mask of QuickClasses indices (from
Client/ServerFiltersClientMod.cs) whose ItemClasses name matches the base's ItemClassesKey.
"""
import argparse
import re
import sqlite3
from collections import defaultdict
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
QUICK_CLASSES_SOURCE = ROOT / "Client" / "ServerFiltersClientMod.cs"


def quick_classes() -> dict[str, int]:
    source = QUICK_CLASSES_SOURCE.read_text(encoding="utf-8")
    match = re.search(r"static readonly string\[\] QuickClasses\s*=\s*\[(.*?)\];", source, re.S)
    if not match:
        raise SystemExit(f"QuickClasses not found in {QUICK_CLASSES_SOURCE}")
    labels = re.findall(r'"([^"]*)"', match.group(1))
    return {label: index for index, label in enumerate(labels) if index > 0}


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--client-db", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()

    labels = quick_classes()
    con = sqlite3.connect(f"file:{args.client_db.as_posix()}?mode=ro", uri=True)
    classes = {row[0]: row[1] for row in con.execute("select _row, Name from ItemClasses")}
    masks: dict[str, int] = defaultdict(int)
    for name, class_key in con.execute("select Name, ItemClassesKey from BaseItemTypes"):
        name = (name or "").strip()
        if not name or not name[0].isalnum() or name.startswith("[DNT"):
            continue
        quick = labels.get(classes.get(class_key, ""), 0)
        if quick > 0:
            masks[name] |= 1 << quick
    lines = ["# generated from client.db"]
    for name in sorted(masks, key=lambda n: (n.lower(), n)):
        clean = name.replace("\t", " ").replace("\r", " ").replace("\n", " ")
        lines.append(f"{clean}\t{masks[name]}")
    args.out.write_text("\n".join(lines) + "\n", encoding="utf-8")
    print(f"bases={len(masks)}")


if __name__ == "__main__":
    main()
