# Server Filters

Server-hosted loot filters for LocalExile. The server publishes a catalog of filters; players subscribe per account
with chat commands (`/filters`, `/filter follow`, `/filter unfollow`, `/filter sync`), and the LECE client component
downloads subscribed filters into ordinary local `Documents\My Games\Path of Exile\LocalExile Server - <name>.filter`
files. Server updates are picked up on the next sync and the active filter is reloaded.

- `mod.json` — manifest (server half + LECE `nativeClient` half).
- `Server/` — server mod: catalog, per-account subscriptions, chat commands, ServerBridge transport.
- `Client/` — LECE client component: sync, local manifest, `.filter` writing, reload.
- Server data lives in `data/mods/serverfilters/`:
  - `catalog/catalog.json` and `catalog/*.filter` — published filters; on first load (when `catalog.json` is
    missing) the server seeds the bundled NeverSink 8.20.2 presets (0-SOFT … 6-UBER-PLUS-STRICT, DEFAULT style).
    Optional `tags` arrays per filter are normalized (up to 12 tags, 32 chars) and shown/searched in the
    client filter list. An existing catalog is never overwritten.
  - `subscriptions.json` — account -> subscribed filter ids.
  - `customizations.json` - per-account uploaded customizations JSON payloads (for server sync).
  - `presets.json` - optional shared quick-rule templates: `{ "presets": [ { "name": "...",
    "rule": "Show\\n    Class \\\"Maps\\\"\\n    MapTier >= 16" } ] }` (max 100, 80-char names,
    8 KiB rules; invalid/duplicate entries are skipped; pushed with catalog/sync).

Bundled NeverSink's Indepth Loot Filter 8.20.2 is MIT licensed — see `LICENSE-NeverSink.txt`.

## Install

Download `serverfilters-<version>.zip` from the GitHub release and install it with Waypoint's mod browser, or by hand:

- server half: put `mod.json` and `serverfilters.dll` into the LocalExile `Mods/Binaries/serverfilters/` folder;
- LECE client half (optional, for the in-game panel): put `mod.json` and `serverfilters.Client.dll` into the client's
  `Mods/serverfilters/` folder.

## Chat commands

- `/filters` — list server filters and your subscriptions.
- `/filter follow <id|name>` — subscribe to a filter.
- `/filter unfollow <id|name>` — unsubscribe.
- `/filter info <id|name>` - show filter metadata, size, sha256 prefix and rule count.
- `/filter presets` - list shared quick presets published in `presets.json`.
- `/filter sync` — ask the server to push the catalog and subscription state again.
- `/filter ui` — open the in-game overlay panel (also **Alt+Shift+F**). The panel lists server filters,
  subscribe/unsubscribe buttons, and a Customize section for local user rules that are re-applied after
  every server update. The Customize section includes a Quick Rule builder (Hide/Show; one or more classes
  or comma-separated exact base types; rarity; `HasInfluence` any of Shaper/Elder/Crusader/Redeemer/Hunter/Warlord
  or `None`; numeric min/max ranges (0 = any) for item level (`ItemLevel`), quality, sockets, linked sockets,
  stack size, map tier, gem level, area level, drop level, width and height, plus `CorruptedMods`,
  `BaseArmour`, `BaseEvasion`, `BaseEnergyShield`, `BaseWard`, `BaseDefencePercentile`, `MemoryStrands`,
  `EnchantmentPassiveNum`, `HasSearingExarchImplicit` and `HasEaterOfWorldsImplicit` (e.g. `MapTier 14-16`,
  exact `Width 2`, or open bounds like `MapTier <= 10`); `SocketGroup "RGB"` linked socket colors
  (R/G/B/W/A/D, quick-builder color buttons and Back/Clear) and `Sockets >= WWWW` any-socket color counts
  (linked or unlinked, also R/G/B/W/A/D); item states Identified/Unidentified, Corrupted, Mirrored, Fractured,
  Synthesised, Enchanted plus special states Replica, Twice Corrupted, Scourged, Foulborn, Vestigial, Imbued,
  Exceptional, Transfigured Gem, Vaal Unique / Vaal Unique Mod, Crucible Tree, Has Implicit Mod,
  Alternate Quality, Blighted / Uber Blighted / Shaped / Elder / Mirage Map and Zana Memory; explicit stat mod
  at a chosen minimum tier for the selected item class) as
  well as a raw PoE-syntax editor with inline validation (single action block, balanced quotes, condition
  count, unknown condition keywords), a colored syntax-highlighted preview and a SNIPPETS menu in the
  new-rule section (6-links, RGB sockets, uniques, currency, T14+/T16+ maps, hide normal items, influenced
  rares, 20/20 gems, fractured items, replica uniques, blighted maps, 60+ memory strands, 2 corrupted mods,
  enchanted helmets, ilvl 86+ rares; searchable list). Raw editors have COPY TEXT / PASTE TEXT and the
  quick builder/editor has COPY RULE through the clipboard. Quick Rule validation also catches impossible
  combinations: linked-socket minimum above sockets maximum, SocketGroup/Socket colors needing more
  sockets/links than the configured maximum, and a counted mod
  condition needing more names than the class/tier provides. Quick Rule fields are split into the tabs
  **Type**, **Mods**, **Item**,
  **Sockets**, **State** and **Style** (active Item/Sockets/State/Style values are marked with `*`), and the
  Edit/Test/Up/Down/Dup/Copy/Delete row actions use the same game button art as the rest of the panel; dragging a
  rule preview vertically reorders it; the rules
  header has Enable all / Disable all buttons, a rule search with Clear and Sort (A-Z / Z-A / Enabled
  first), Type: All / Quick / Raw filter, Reset filters, Undo/Redo (up to 50 rule
  states per filter, covering add/delete/edit/move/duplicate/enable/sort/reset/import), **Enabled only /
  Matched only** list filters (the latter uses the cached hovered ground item), Dup copies a rule
  (including its enabled state) right below it, and Copy puts its text on the clipboard. PROFILES opens named
  snapshots of all custom rules
  (`customizations.profiles.json` in the mod data folder; save/load/delete, Copy duplicates under a free name
  and Rename uses the name field above); EXPORT JSON /
  IMPORT JSON write and read `customizations.export.json` (import merges by filter id). The SHARE popup
  copies/pastes the same JSON through the clipboard, uploads/downloads/deletes per-account customizations
  on/from the server (merges by filter id); on a fresh client with an empty local store the server copy is
  requested automatically, and destructive imports/profile loads first write `customizations.backup.json`.
  While the panel is open
  it remembers the last hovered ground item and shows a live rule test under the quick builder / raw editor:
  overall MATCH or no match plus
  PASS/FAIL per condition (evaluated with `ItemFilter.ParseAndEvaluate`), counts enabled rules matching
  the hovered item (`N/M`) and names the first matching enabled rule (`first match: #N`); rule rows also
  show `[MATCH]` / `[no]` preview markers when a hovered item is cached, and each row's **Test** button
  expands the per-condition PASS/FAIL breakdown for that stored rule
  (the active row is highlighted). The
  Style tab controls `SetFontSize`, `SetTextColor`, `SetBorderColor`, `SetBackgroundColor`,
  `MinimapIcon` (size/color/shape), `PlayEffect` (color and Temp) and `PlayAlertSound`
  (id/volume) for Show rules. The explicit mod selector supports
  several conditions in one rule (`+ Add mod`): each one emits its own `HasExplicitMod "Name" ...`
  line, so they are ANDed (for example Life + Armour + Elemental Resistance (any)), with up to 8
  conditions per rule. The count selector per condition (`1 (any)`, `2+`, `3+`, `4+`) switches that line
  to `HasExplicitMod >=N "Name"...`, matching an item that has at least N of the listed names (useful for
  multi-mod groups such as `Elemental Resistance (any)` or `Attributes`). The Class selector is a searchable
  popup where clicking rows toggles one or more classes (`Class "Helmets" "Body Armours"`; `Any class`
  clears), and the Base field accepts several
  comma-separated bases (`BaseType "Astral Plate" "Hubris Circlet"`) or the **Pick base** searchable popup
  scoped by the selected classes (table generated by `tools/gen_explicit_bases.py`; search also matches class
  labels such as `body`, `helm`, `1h`/`2h` and `armor`/`armour`; aliases `ammy`/`chest`/`scepter`/`jewellery`
  and small typos such as `astrla` or `hubrs` match too; a Recent section shows the last 8 picked bases,
  persisted in `picker_prefs.json`; a Clear selected (N) button empties the current base selection). Each
  mod condition opens
  a searchable, alphabetically sorted picker; queries match all typed words and aliases (`hp`, `es`, `1h`,
  `2h`, `armor`/`armour`, `ms`/`movespeed`, `ias`, `fcr`, `dot`, `allres`), rows show `(N)` mod-name counts for the
  selected class/tier and an **Available for
  class** toggle hides empty groups; right-click a group to add/remove a favourite, Favorites and Recent sections sit
  above the list and are persisted in `picker_prefs.json`; hover tooltips explain base-scoped groups and
  omitted shared names; it offers, besides every Mod Finder stat group,
  `Any Resistance` (all resistance types), `Elemental Resistance (any)` (fire/cold/lightning
  only, no chaos) and `Ward` (new 3.29 ward defence mods). The `Minions` group is also split into `Minion Damage`,
  `Minion Attack/Cast Speed`, `Minion Life`, `Minion Resistances`, `Minion Critical`,
  `Minion Movement Speed`, `Minion Defences`, `Minion Gem Levels` and `Minion Misc`, while
  `Minions` keeps all minion mod names. `Minion Added Physical/Fire/Cold/Lightning/Chaos`
  are base-scoped to `Ghastly Eye Jewel` and emit `BaseType "Ghastly Eye Jewel"` automatically,
  because their affix names are shared with non-minion abyss-jewel mods. Mods rows appended to
  the client's dat tables by other LECE mods (merged-cache / content registry) are merged at
  client load: known stat ids map to existing groups, unknown stats go to `Custom / Other`, and
  tiers follow `Level` within the mod's `ModType` family. Each condition expands
  to every mod name of that group at the chosen tier or
  better for the item class (table generated from the 3.29.3 client data by
  `tools/gen_explicit_mods.py`, using Mod Finder's stat groups and per-class tiers, with classes
  resolved from spawn tags for influenced/jewel mods; explicit mods missing from Mod Finder (new 3.29
  ward/necropolis/deepwater/shield content) are filled in from `client.db` using consistent stat->group
  mappings learned from Mod Finder rows and Level tiers within each `ModTypeKey` family). Because
  `HasExplicitMod` matches by name,
  names shared by mods of different stats on the same item class (generic influenced names like
  `The Elder's`, abyss-jewel names like `Heated`, ...) are omitted instead of matching unrelated
  items; tiers are conservative so a T1-only rule never matches a worse tier. **Tab**/Shift+Tab
  cycle through the panel buttons, **Enter**/Space activates the focused
  control, and **Esc** closes the panel. Rules are compact aligned rows (enabled checkbox, index, QUICK/RAW
  badge, preview, Edit/Test/Up/Down/Dup/Copy/Delete); pressing **Edit** expands the matching editor (button builder for
  quick rules, PoE-syntax text box for raw rules) directly under that rule, and **Close** collapses it;
  the editor is scrolled into view. The AVAILABLE FILTERS list has a search box (id/name/description,
  multi-word AND), a **Subscribed only** toggle, can be collapsed with Show/Hide and folds automatically when
  CUSTOMIZE opens the local rules.
  Adding a new rule is a collapsible section (quick builder plus an optional raw syntax section). The
  quick builder's Templates menu fills ready-made presets (6-link / RGB / T1 life / T1 life + two resists /
  ilvl 84+ rare / influenced body armour, T14+/T16+ maps, unid rare rings/amulets, enchanted helmets, hide
  normal body armour, 20/20 gems, currency, rare ilvl 84+ jewels, 4-white-socket body armour, T1 life + 2+
  resists body armour, 90%+ defence body armour; searchable list); edit the filled fields and press Add
  Quick Rule (CLEAR FIELDS resets the builder).
  **SERVER PRESETS** in the same menu lists shared quick rules pushed by the server (`presets.json`);
  **MY TEMPLATES** saves the current quick builder fields under a name (`quick_templates.json` in
  the mod data folder), with Load, Copy, Rename (uses the name field) and Delete actions.
  Buttons, the rule checkbox, chips, the panel frame/title bar, the active game cursor art and Fontin fonts are
  loaded from the player's client at runtime (nothing is shipped with the mod; 4K sprite sheets are used on
  high-resolution displays when available). The cursor follows the Cursor microtransaction equipped in the
  Cosmetics tab when the server half is loaded (sent over the bridge as its `WindowCursors` art and refreshed on
  cosmetic changes); otherwise it uses `default_mouse_cursor` from `production_Config.ini`, with
  `Art/2DArt/Cursors/*.bmp`, the hover/click options and `mouse_cursor_size`, and a `FakeCursor` fallback. The rest
  of the panel uses custom overlay styling, and if those sheets are unavailable the panel draws its own bronze
  chamfered canvas buttons.
  The panel UI follows the game language: English is the fallback, and Russian and Simplified Chinese
  translations cover panel chrome, toasts, pickers, templates and help text. Filter syntax, class/base names and
  `HasExplicitMod` mod names stay canonical English; only UI labels are localized (Chinese uses the game's
  `hkyt.ttf`, Russian uses an installed desktop Cyrillic font because Fontin has no Cyrillic glyphs). The
  header's language selector (Auto / English / Русский / 中文) changes the UI immediately per player and saves
  the choice in `client-settings.json` in the mod data folder; Auto follows the game language.
  `SERVERFILTERS_LANGUAGE=ru` / `zh` / `en` / `auto` overrides the starting choice for that client process
  (useful for visual checks).

## Build and check

Targets LocalExile `0.10.0-beta` (see `compatibleClientVersions` in `mod.json`). Build from this folder against
a disposable LocalExile checkout (do not write into a read-only checkout) and a LocalExile-ClientExtender source
checkout or a prebuilt `LocalExile.Client.Sdk.dll`:

```sh
python package.py --server ../LocalExile --archives ../Archives \
  --native-mods-root ../LocalExile-ClientExtender
# or use an existing SDK DLL:
python package.py --server ../LocalExile --archives ../Archives \
  --client-sdk-dll path/to/LocalExile.Client.Sdk.dll
```

Default tables can be regenerated from `client.db` and validated offline:

```sh
python tools/gen_explicit_mods.py --client-db ../WinClient/data/client.db \
  --mods-tsv path/to/modfinder/Client/mods.tsv --out Client/Defaults/explicit_mods.tsv
python tools/gen_explicit_bases.py --client-db ../WinClient/data/client.db \
  --out Client/Defaults/explicit_bases.tsv
python tools/check_defaults.py   # also run by .github/workflows/checks.yml on push/PR
dotnet run --project Tests/QuickRuleChecks/QuickRuleChecks.csproj -c Release \
  -p:ClientSdkDll=path/to/LocalExile.Client.Sdk.dll
```

`.github/workflows/checks.yml` runs both `check_defaults.py` and `Tests/QuickRuleChecks` (building the pinned
`LocalExile.Client.Sdk`) on push and pull request.

The release ZIP has `mod.json`, `serverfilters.dll` and `serverfilters.Client.dll` at its root, as required by
LocalExile/Archives discovery.
