# Server Filters

Server-hosted loot filters for LocalExile: the server publishes filters, players subscribe in chat or in the client
UI, and the LECE client component keeps the local filter files in sync. User rule customizations are kept locally and
re-applied whenever the server filter is updated.

- `mod.json` — manifest (server mod + LECE `nativeClient` component once the client half is added).
- `Server/` — server script/project: catalog, per-account subscriptions, chat commands, ServerBridge messages.
- `Client/` — LECE client component: syncs filter files and renders user customizations (to be added).
- `Catalog/` — default server filter catalog.

## Build and check

From this folder, against a disposable LocalExile checkout (do not write into the read-only checkout):

```sh
python package.py --server ../LocalExile --archives ../Archives
```

Release archives use the standalone local-exile-mod layout from LocalExile/Archives: `mod.json` and the built server
DLL (and `serverfilters.Client.dll` once the client half exists) at the ZIP root.

## Chat commands (planned)

- `/filters` — list server filters and subscription state.
- `/filter follow <id|name>` / `/filter unfollow <id>` — subscribe or unsubscribe.
- `/filter sync` — refresh the catalog and subscribed filters.
