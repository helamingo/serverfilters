# Roadmap

## Dynamic explicit mod catalog

The explicit-mod quick rule starts with the static `Client/Defaults/explicit_mods.tsv` generated from the 3.29.3
client data by `tools/gen_explicit_mods.py` (plus `explicit_classes.tsv`). Mods rows appended to the client's
dat tables by other LECE mods (`.merged-cache` / content registry) are merged at client load from
`Game.DatTables`: known stat ids map to existing groups, unknown stats go to `Custom / Other`, and tiers follow
`Level` within the mod's `ModType` family. The generator records the stock `Mods` row count so stock rows are
never re-added as dynamic.

Still open:

- **Server catalog sync:** export runtime `ModCatalog.RegisterOverlay` rows through the server bridge if a
  server-only row can be matched by the client filter; a row unknown to the client's own `Mods` table cannot be
  displayed or matched, so this is only useful when the client half has the matching row/enriched metadata.
- **Learn from items:** optional cache from `Game.Inventory.GetItemMods` / `GetItemDetails` and an "add mod from
  hovered item" action; mostly redundant when the client dat table already contains the row.
- **Richer custom stat grouping:** infer more groups from new `Stats.Id` names/ladders instead of falling back
  to `Custom / Other`, and compute roll-based tiers where a new family has value ladders.

Limits to keep in mind:

- A server-only runtime mod row works only if the client also knows the `Mods` row (name/hash); otherwise the
  client cannot display or match it. Truly new stats also need client `Stats`/`StatDescriptions` rows and server
  calculation support.
- The filter language supports only `HasExplicitMod "Name"` (no stat-id/value/custom predicates). Properties that
  are not real explicit mods cannot be matched without engine/server filter support.
