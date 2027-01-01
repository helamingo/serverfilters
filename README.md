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
    An existing catalog is never overwritten.
  - `subscriptions.json` — account -> subscribed filter ids.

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
- `/filter sync` — ask the server to push the catalog and subscription state again.
- `/filter ui` — open the in-game overlay panel (also **Alt+Shift+F**). The panel lists server filters,
  subscribe/unsubscribe buttons, and a Customize section for local user rules that are re-applied after
  every server update. The Customize section includes a Quick Rule builder (Hide/Show; one or more classes
  or comma-separated exact base types; rarity; `HasInfluence` any of Shaper/Elder/Crusader/Redeemer/Hunter/Warlord
  or `None`; item level
  comparison; quality/sockets/links/stack minimums; `SocketGroup "RGB"` linked socket colors; `MapTier >=`,
  `GemLevel >=`, `AreaLevel >=`, `DropLevel >=`, `Width >=` and `Height >=` minimums; item states
  Identified/Unidentified, Corrupted, Mirrored, Fractured,
  Synthesised and Enchanted; explicit stat mod at a chosen minimum tier for the selected item class) as
  well as a raw PoE-syntax editor. Quick Rule fields are split into the tabs **Type**, **Mods**, **Item**,
  **Sockets**, **State** and **Style** (active Item/Sockets/State/Style values are marked with `*`), and the
  Edit/Up/Down/Dup/Delete row actions use the same game button art as the rest of the panel; the rules
  header has Enable all / Disable all buttons and Dup copies a rule (including its enabled state) right below it. The
  Style tab controls `SetFontSize`, `SetTextColor`, `SetBorderColor`, `SetBackgroundColor`,
  `MinimapIcon` (size/color/shape), `PlayEffect` (color and Temp) and `PlayAlertSound`
  (id/volume) for Show rules. The explicit mod selector supports
  several conditions in one rule (`+ Add mod`): each one emits its own `HasExplicitMod "Name" ...`
  line, so they are ANDed (for example Life + Armour + Elemental Resistance (any)), with up to 8
  conditions per rule. The Class selector is a searchable popup where clicking rows toggles one or more
  classes (`Class "Helmets" "Body Armours"`; `Any class` clears), and the Base field accepts several
  comma-separated bases (`BaseType "Astral Plate" "Hubris Circlet"`). Each mod condition opens a searchable,
  alphabetically sorted picker (type
  `res`, `life`, `armour`, `es`, ... to filter) and offers, besides every Mod Finder stat group,
  `Any Resistance` (all resistance types) and `Elemental Resistance (any)` (fire/cold/lightning
  only, no chaos). The `Minions` group is also split into `Minion Damage`,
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
  resolved from spawn tags for influenced/jewel mods). Because `HasExplicitMod` matches by name,
  names shared by mods of different stats on the same item class (generic influenced names like
  `The Elder's`, abyss-jewel names like `Heated`, ...) are omitted instead of matching unrelated
  items; tiers are conservative so a T1-only rule never matches a worse tier. **Tab**/Shift+Tab
  cycle through the panel buttons, **Enter**/Space activates the focused
  control, and **Esc** closes the panel. Rules are compact aligned rows (enabled checkbox, index, QUICK/RAW
  badge, preview, Edit/Up/Down/Delete); pressing **Edit** expands the matching editor (button builder for
  quick rules, PoE-syntax text box for raw rules) directly under that rule, and **Close** collapses it;
  the editor is scrolled into view. The AVAILABLE FILTERS list can be collapsed with Show/Hide and folds
  automatically when CUSTOMIZE opens the local rules.
  Adding a new rule is a collapsible section (quick builder plus an optional raw syntax section). The
  quick builder's Templates menu fills ready-made presets (6-link / RGB / T1 life / ilvl 84+ rare / influenced
  body armour, T14+ maps, unid rare rings/amulets, enchanted helmets, hide normal body armour); edit the
  filled fields and press Add Quick Rule.
  Buttons, the rule checkbox, chips, the panel frame/title bar, the active game cursor art and Fontin fonts are
  loaded from the player's client at runtime (nothing is shipped with the mod; 4K sprite sheets are used on
  high-resolution displays when available). The cursor follows the Cursor microtransaction equipped in the
  Cosmetics tab when the server half is loaded (sent over the bridge as its `WindowCursors` art and refreshed on
  cosmetic changes); otherwise it uses `default_mouse_cursor` from `production_Config.ini`, with
  `Art/2DArt/Cursors/*.bmp`, the hover/click options and `mouse_cursor_size`, and a `FakeCursor` fallback. The rest
  of the panel uses custom overlay styling, and if those sheets are unavailable the panel draws its own bronze
  chamfered canvas buttons.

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

The release ZIP has `mod.json`, `serverfilters.dll` and `serverfilters.Client.dll` at its root, as required by
LocalExile/Archives discovery.
