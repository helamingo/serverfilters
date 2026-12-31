# Roadmap

## Later: dynamic explicit mod catalog

Today the explicit-mod quick rule uses the static `Client/Defaults/explicit_mods.tsv` generated from the 3.29.3
client data by `tools/gen_explicit_mods.py` (plus `explicit_classes.tsv`). Mods/properties added by other mods or
by later game data are not seen until the table is regenerated and `serverfilters` is rebuilt.

Goal: let `serverfilters` pick up new explicit mods at runtime, including affixes registered by another server
mod, without shipping a new build.

Planned approach:

- **Client tables merge:** read `Game.DatTables` (`Mods`, `Stats`, `Tags`, `BaseItemTypes`, `ItemClasses`) at
  startup/refresh and merge new `Mods` rows with the embedded table. Patched `.merged-cache` tables are included,
  so client halves that append `Mods` rows (like the Sentinel affix pattern) show up automatically.
- **Server catalog sync:** optionally export `Program.Items.Mods.All` from the server half (including runtime
  `ModCatalog.RegisterOverlay` rows from other mods: `Id`, `Name`, `Domain`, `GenerationType`, `Level`, `Stats`,
  spawn weights, `ModType`) through the existing server bridge / catalog sync; refresh on
  `ModCatalog.OverlayRevision` or `/filter sync`.
- **Learn from items:** add a lightweight learned-mod cache from
  `Game.Inventory.GetItemMods(entityHandle, ItemModKindMask.Explicit)` / `GetItemDetails` (`Id`, `Name`,
  `Domain`, `GenerationType`, `Hash`, `Values`), and an "add mod from hovered item" action in the quick rule
  picker. This works even without a full catalog.
- **Groups and tiers for unknown stats:** map known stat ids to existing groups; for new stats infer a group from
  the stat id/description or put them in a `Custom / Other` group. Compute tiers from `Level`/roll ladders when
  available, otherwise fall back to `Any tier`.
- **Keep the current safety rule:** `HasExplicitMod` matches by name, so shared/ambiguous names must stay omitted
  or be shown with a warning; preserve conservative tiers so `T1 only` never matches a worse tier.

Limits to keep in mind:

- A server-only runtime mod row works only if the client also knows the `Mods` row (name/hash); otherwise the
  client cannot display or match it. Truly new stats also need client `Stats`/`StatDescriptions` rows and server
  calculation support.
- The filter language supports only `HasExplicitMod "Name"` (no stat-id/value/custom predicates). Properties that
  are not real explicit mods cannot be matched without engine/server filter support.

Status: idea, not started. Current basics are finished; implement when dynamic mods/data updates become needed.
