# Roadmap

## Next up (recommended priority order)

Done since this list was written: Test on hovered item, Base picker with search, picker multi-word search/
aliases and base-scoped tooltip, rule list search and A-Z sort, import/export `customizations.export.json`,
raw editor inline validation, numeric min/max ranges and `>=`/`<=`/`=` operators for all numeric quick fields,
rule undo/redo (50 states per filter), raw rule snippets, hover all-rules match count and per-rule
`[MATCH]`/`[no]` markers, permanent `Tests/QuickRuleChecks` harness in the repository, per-task rule profiles
(`customizations.profiles.json`), picker recent/favourite groups (`picker_prefs.json`), drag reorder of rule
previews, colored raw syntax preview, richer picker tooltips, quick-builder socket color buttons (R/G/B/W/A,
Back, Clear), base picker class-label search tokens, hardened default-table invariants and CI check,
expanded template/snippet library (T1 life + two resists, T16+ maps, 20/20 gems, currency, jewels; influenced
rares, fractured items, enchanted helmets, ilvl 86+ rares), base picker typo tolerance and aliases, rule-row
Test inspector with per-condition PASS/FAIL breakdown, user-defined quick templates
(`quick_templates.json`), CI Quick Rule harness job and dynamic explicit mod catalog end-to-end tests,
unlinked socket color counts (`Sockets >= <colors>`), D/delve socket color, 19 additional special item states,
10 additional numeric range predicates (`CorruptedMods`, base defences, memory strands, enchant passives,
Exarch/Eater implicits), counted `HasExplicitMod >=N` per mod condition, raw unknown-condition validation,
Enabled only / Matched only rule list filters, clipboard customizations JSON sharing and per-account server
customization sync (upload/download via the SHARE popup, stored in `data/mods/serverfilters/customizations.json`),
recent base picks, mod-picker per-class name counts and class-availability toggle, new counted/socket/state
templates and snippets, clipboard rule text COPY/PASTE, searchable template/snippet menus, first matching
enabled rule in the hover summary, rule profile Copy/Rename, available-filter search, cross-field Quick
Rule socket/count validation, shared server quick presets (`presets.json` + SERVER PRESETS section), rule
sort modes (A-Z / Z-A / Enabled first) and per-row Copy to clipboard, quick template Copy/Rename, mod picker
abbreviation aliases (`ms`/`movespeed`, `ias`, `fcr`, `dot`, `allres`), server `/filter info` and `/filter presets`
chat commands, fallback explicit-mod generator coverage from `client.db` for mods missing in Mod Finder
(new 3.29 ward/necropolis/deepwater/shield mods) and a new `Ward` group (61), automatic fresh-client server
customization restore, pre-import `customizations.backup.json`, base picker Clear selected, delete server
customization copy, Subscribed-only filter list toggle, Quick/Raw rule list type filter, catalog filter tags
(normalization + search/display), Reset filters and quick builder CLEAR FIELDS, Minion Ailments master plus
concrete Minion Poison/Ignite/Bleed and split Gem Levels groups, per-condition AND/OR mod clauses, gem type
selector for GemLevel, localized base names from client `BaseItemTypes` data while keeping canonical filter
syntax, base-scoped minion groups for rings/wands/focus/cluster jewels, influence-scoped Shaper/Elder/Crusader/
Redeemer/Hunter/Warlord groups, combined Good Explicit Mods group, standalone `gen_explicit_mods.py` mode
without Mod Finder, cluster jewel explicit minion mods, chat `/filter catalog` management with import preview
and pinned defaults, inventory/stash hover quick-rule evaluation, and league-start/2+ good explicit templates.

1. **Explicit mod data** ? influence-aware groups for ambiguous influenced names, full generator from
   `client.db`, more categories (essence, veiled, delve, temple/incursion, corruption implicits).
2. **Localization** ? RU/CN panel strings following the game language.
3. **Server catalog and sync** ? Web/chat catalog management, per-account customization sync, shared presets,
   manual filter import/update with preview.
4. **Tests and CI** ? stable live item fixtures, more UI/robot coverage.
5. **Engine (long-term)** ? stat/value/tier filter predicates and client-known runtime mod rows.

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

## Explicit mod data coverage

- Base-scoped minion groups done: `Ghastly Eye Jewel` added damage plus `Ring Minion Mods`
  (`Bone Ring`/`Gloam Ring`), `Wand Minion Mods` (`Convoking/Calling/Convening Wand`), `Focus Minion Mods`
  (Focus shields) and `Cluster Jewel Minion Mods` (Large/Medium/Small Cluster Jewel); quick rules add the
  required `BaseType` automatically and resolve the item class from those bases.
- Influence-scoped groups done: `Shaper`/`Elder`/`Crusader`/`Redeemer`/`Hunter`/`Warlord Affixes` derive their
  names from `Mods.InfluenceTypes` (prefix+suffix pairs such as `The Shaper's`/`of Shaping`) and automatically
  emit `HasInfluence`; incompatible selected influence is rejected in validation.
- Generator done: `tools/gen_explicit_mods.py --mods-tsv ...` is deterministic from `client.db` + Mod Finder
  (no in-place seed drift); positive weight domain-1 mods (including essence/veiled/delve/temple/corruption
  content) and domain-21 cluster jewel explicit minion mods are included when names are unambiguous. Standalone
  mode (`--mods-tsv` omitted) keeps the existing/committed table and only adds conservative fallbacks from
  single-group stats. Added fallback group coverage and `Ward` (61).
  Still open: resolving names that collide across multiple stats on the same class remains impossible with
  `HasExplicitMod` alone; that needs engine predicates.

## Quick Rule conditions

- Cross-field Quick Rule validation done: linked-socket minimum vs sockets maximum, SocketGroup/Socket colors
  vs Sockets/LinkedSockets maximum, counted mod MinCount vs available group names for class/tier. Still open:
  validating arbitrary raw condition semantics beyond known keywords/operand shape.
- `HasInfluence` selector done for the six LocalExile item influences (Shaper, Elder, Crusader, Redeemer, Hunter,
  Warlord; multi-select matches any, plus `None`). Searing Exarch / Eater of Worlds are implicit generation types,
  not item influence bits in 0.10.0-beta, so they have no `HasInfluence` value to select.
- `HasExplicitMod >= N` counted-list form done: each quick mod condition has a count selector (`1 (any)`,
  `2+`, `3+`, `4+`) which emits `HasExplicitMod >=N "Name1" "Name2"`; a lone count is parsed back into the
  condition's `MinCount`. Uncounded conditions keep the all-names-must-exist AND semantics across condition
  lines. Useful for multi-mod groups such as `Elemental Resistance (any)` or `Attributes`.
- Socket conditions done: linked colors via `SocketGroup "..."` (R/G/B/W/A/D), any-socket color counts via
  `Sockets >= <colors>` (matches linked or unlinked sockets; combine with an exact `Sockets` count for
  white-only, e.g. 4 sockets + `WWWW`), quick-builder color buttons/Back/Clear (max 6, duplicates allowed) for
  both rows. `D` = delve color. Still open: full exact unlinked layout per link group beyond count+colors.
- Numeric filters done: min/max ranges (`0 = any`) for `ItemLevel`, `Quality` (including gem quality),
  `Sockets`, `LinkedSockets`, `StackSize`, `MapTier`, `GemLevel`, `AreaLevel`, `DropLevel`, `Width`,
  `Height`, `CorruptedMods`, `BaseArmour`, `BaseEvasion`, `BaseEnergyShield`, `BaseWard`,
  `BaseDefencePercentile`, `MemoryStrands`, `EnchantmentPassiveNum`, `HasSearingExarchImplicit`,
  `HasEaterOfWorldsImplicit`, e.g. `MapTier 14-16`, exact dimensions via equal min/max, or max-only bounds.
  Parser accepts `>=`, `<=` and `=` and canonical build emits `Keyword >= N` / `Keyword <= N` (engine ANDs
  repeated keywords, verified live). States done: `Identified True/False`, `Mirrored True`,
  `FracturedItem True`, `SynthesisedItem True`, `AnyEnchantment True`, `Corrupted True`, plus special states
  `Replica`, `TwiceCorrupted`, `Scourged`, `Foulborn`, `Vestigial`, `Imbued`, `Exceptional`,
  `TransfiguredGem`, `IsVaalUnique`, `HasVaalUniqueMod`, `HasCruciblePassiveTree`, `HasImplicitMod`,
  `AlternateQuality`, `BlightedMap`, `UberBlightedMap`, `ShapedMap`, `ElderMap`, `MirageMap`, `ZanaMemory`.
  `Split True` is intentionally not exposed: it is absent from the client's 59-condition list, so it cannot
  be matched reliably.
- Multiple classes and multiple base types in one quick rule done (Class picker toggles several classes;
  Base field takes comma-separated names). Base picker with search done: the **Pick base** popup lists bases
  from `Client/Defaults/explicit_bases.tsv` (generated by `tools/gen_explicit_bases.py`) scoped by the selected
  classes and toggles multiple bases; search tokens also match class labels such as `body`, `helm`,
  `1h`/`2h`, `armor`/`armour`, aliases `ammy`/`chest`/`scepter`/`jewellery`, and small typos via bounded
  Damerau-Levenshtein matching.
- Built-in rule templates/presets done: Templates menu in the Quick Rule builder fills 6-link / RGB / T1 life /
  T1 life + two resists / ilvl 84+ rare / influenced body armour, T14+/T16+ maps, unid rare rings/amulets,
  enchanted helmets, hide normal body armour, 20/20 gems, currency, rare ilvl 84+ jewels, 4-white-socket
  body armour, T1 life + 2+ resists body armour, 90%+ defence body armour, 4+ link body armour, movement
  speed boots, rare helmets/gloves/boots ilvl 60+ and 2+ good explicit body armour (via `Good Explicit Mods`);
  searchable list. User-defined templates in the same menu save the current builder fields into
  `quick_templates.json` (Load/Copy/Rename/Delete, case-insensitive names).

## Rule management and UI

- "Test on hovered item" done: remembers the last hovered ground item while the panel is open and evaluates
  the quick builder / raw editor rule via `ItemFilter.ParseAndEvaluate`, showing overall MATCH/no match and
  PASS/FAIL per condition (style lines/comments ignored; multiple rule blocks are marked unsupported), plus a
  cached summary of enabled rules matching the hovered item (`matched/enabled`), the first matching enabled
  rule (`first match: #N`) and `[MATCH]` / `[no]` preview markers on rule rows. Each row has a **Test**
  toggle (highlighted row) that expands the same per-condition breakdown for that stored rule without
  editing it. Hovered inventory/stash items are also evaluated from `ItemDetails` (locations, base/class,
  rarity, item level, quality, sockets/links/colors, explicit/ crafted/fractured mod names, states,
  influences and gem level); raw rules work for the same supported conditions.
- Rule list tools done: duplicate rule (`Dup`, copies enabled state), Enable all / Disable all, rule search
  with Clear and Sort A-Z, EXPORT JSON / IMPORT JSON (`customizations.export.json` in the mod data folder;
  import merges by filter id), Undo/Redo (50 snapshots per filter for add/delete/edit/move/duplicate/enable/
  sort/reset/import), **Enabled only** and **Matched only** list filters (matched uses the cached hovered
  ground item; combined with search and shown as `showing N/M`), PROFILES for named snapshots of all custom
  rules (save/load/delete/copy/rename task profiles in `customizations.profiles.json`), sort modes A-Z / Z-A /
  Enabled first, per-row Copy to clipboard, drag reorder of rule rows by
  dragging their preview vertically (gold highlight while dragging, drop moves the rule and updates edit
  index).
- Raw rule editor quality of life done: inline validation (empty rule, balanced quotes, single action block,
  condition count; comment quotes ignored; unknown condition keywords rejected against the client's 59
  supported conditions), colored syntax-highlighted preview (actions/comments/styles/conditions), SNIPPETS
  menu in the new-rule section (6-links, RGB sockets, uniques, currency, T14+/T16+ maps, hide normal items,
  influenced rares, 20/20 gems, fractured items, enchanted helmets, ilvl 86+ rares, replica uniques,
  blighted maps, 60+ memory strands, 2 corrupted mods; searchable list), plus COPY TEXT / PASTE TEXT in raw
  editors and COPY RULE in the quick builder/editor (clipboard).
- Picker improvements done: multi-word search and aliases for classes (`1h`, `2h`, `armor`/`armour`) and mod
  groups (`hp`, `es`, `ms`/`movespeed`, `ias`, `fcr`, `dot`, `allres`, multi-word AND), multi-word base search,
  hover tooltips explaining base-scoped groups
  and omitted shared names, Favorites and Recent group sections (right-click toggles favourite, MRU list
  capped at 8, persisted in `picker_prefs.json`), per-class/tier `(N)` name counts and Available for class
  filter; Pick base also keeps recent base picks in `picker_prefs.json`.
- Panel localization done: Russian and Simplified Chinese UI following the game language (English fallback),
  including toasts, pickers, templates/snippets, state/style labels and store validation errors. The header has a
  per-player language selector (Auto / English / Русский / 中文) that switches live and persists in
  `client-settings.json`; `SERVERFILTERS_LANGUAGE` can override the starting language for visual checks. Canonical
  filter syntax and class/base/`HasExplicitMod` names stay English; group/class display names are localized
  searchable labels. Chinese uses the game `hkyt.ttf`, Russian uses an installed desktop Cyrillic font (Fontin lacks
  Cyrillic); localization detection/table/canonical-syntax and settings checks are in `Tests/QuickRuleChecks`.
- Per-account customization sync done: SHARE popup Copy JSON / Paste JSON uses the clipboard;
  Upload to server / Download from server exchanges the full export JSON through ServerBridge; the server
  stores one payload per account in
  `data/mods/serverfilters/customizations.json` (max 256 KiB, validated JSON, atomic writes, corrupt files backed up).

## Server catalog and sharing

- Chat catalog management done: `/filter catalog list|preview|import|set|move|remove` manages custom filters,
  metadata (name/description/version/tags) and order; bundled NeverSink/sample defaults are pinned. Access is
  restricted to the `catalogAdminAccounts` mod setting (edited in Waypoint's Mods page / `settings.json`);
  default empty list denies catalog commands to everyone, and changes hot-reload the mod.
- Manual filter import/update with preview done: drop `.filter` into `data/mods/serverfilters/imports/`;
  `/filter catalog preview <file>` shows size, sha256, Show/Hide/Minimal counts and syntax warnings/errors;
  `/filter catalog import <file> [id=.. name=.. version=.. desc=.. tags=a,b] confirm` publishes it (replacing
  a custom id keeps local customizations). No automatic fetching of NeverSink releases from GitHub.
- Per-account customization sync done (see above).
- Shared quick presets done: `data/mods/serverfilters/presets.json` is pushed with catalog/sync and shown in
  the Templates menu as SERVER PRESETS. Still open: subscriptions to other players' rule sets and an equivalent
  catalog management page in the Waypoint Web panel (chat already covers all operations).

## Infrastructure and tests

- Offline default-table invariant check done (`tools/check_defaults.py`: stock header, group/tier/class ranges,
  strictly ascending tiers, sorted unique classes, minion subgroups subset of group 28, base-scoped classes,
  base table masks/duplicates) and wired into `.github/workflows/checks.yml` on push/PR. Still open: run the
  generators in CI (needs client data fixtures).
- Quick Rule round-trip/invariant tests moved into the repository: `Tests/QuickRuleChecks` covers
  `BuildQuickRuleText` -> `TryParseQuickRule`, templates, ranges/operators, hover evaluation with a fake
  filter service, history/undo, export/import, snippets, picker search, class-label base tokens and socket
  color helpers, user quick-template store/apply, localization detection/table completeness/canonical filter syntax,
  and a fake-datatable dynamic catalog test covering appended rows, tiers, minion subgroups, duplicate-name skipping
  and `Custom / Other`. `.github/workflows/checks.yml`
  runs the harness against the pinned Client SDK on push/PR. Still open: stable live item fixtures.
- Unit coverage expanded for base-/influence-scoped groups, inventory-hover rule evaluation, catalog
  preview/import/metadata/move/remove and template round-trips. Still open: stable live item fixtures and
  broader UI/robot coverage; temporary test-only helpers live outside this repository and are not included in
  release artifacts.
- Regenerate defaults after each game data patch and record the client version/source in the table header.

## LocalExile engine (long-term)

- Request/extend filter language predicates over explicit stats and roll ranges (for example
  `HasExplicitStat "minion_attack_cast_speed_+%" >= 20` or tier predicates). This would remove name-collision
  limitations and enable exact stat/value/tier filtering instead of name lists.
- Server-side custom mod definitions (`ModCatalog.RegisterOverlay`) need matching client `Mods`/`Stats` rows to
  be filterable; if the engine gains a stat-based filter, server mods could expose new properties more directly.
