using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using LocalExile.Client.ServerBridge.Lite;

namespace LocalExile.Mods.ServerFilters;

/// <summary>
/// Server half of the Server Filters mod: publishes the catalog in
/// <c>data/mods/serverfilters/catalog/</c>, stores per-account subscriptions in
/// <c>data/mods/serverfilters/subscriptions.json</c>, and serves them to the LECE client mod over ServerBridge.
/// </summary>
public sealed class ServerFiltersMod : IMod
{
    const string FilterUsage =
        "/filter follow <id|name> | unfollow <id|name> | list | info <id|name> | presets | sync | ui"
        + " | catalog ...  (server-hosted filters)";
    const string CatalogUsage =
        "/filter catalog [list] | preview <file.filter> [id=.. name=.. version=.. desc=.. tags=a,b]"
        + " | import <file.filter> [options] confirm | set <id> <name|description|version|tags> <value>"
        + " | move <id> up|down|top|bottom | remove <id>  (drop import files in the imports folder)";
    const string FiltersUsage = "/filters  (list server filters and your subscriptions)";

    sealed record Settings(IReadOnlyList<string> CatalogAdminAccounts);

    IModContext _mod = null!;
    IReadOnlyList<string> _catalogAdminAccounts = [];
    FilterCatalog _catalog = null!;
    SubscriptionsStore _subscriptions = null!;
    CustomizationsStore _customizations = null!;
    PresetCatalog _presets = null!;
    CatalogAdmin _admin = null!;
    ServerBridgeLite<Player> _bridge = null!;

    public void Load(IModContext mod)
    {
        _mod = mod;
        string id = mod.Manifest.Id;
        _catalog = new FilterCatalog(mod.Log);
        _catalog.EnsureDefaults();
        _subscriptions = new SubscriptionsStore(mod.Log);
        _customizations = new CustomizationsStore(mod.Log);
        _presets = new PresetCatalog(mod.Log);
        _admin = new CatalogAdmin(mod.Log);
        _catalogAdminAccounts = mod.Settings<Settings>().CatalogAdminAccounts ?? [];

        _bridge = new ServerBridgeLite<Player>(
            new LiteBridgeOptions
            {
                Channel = ServerFiltersProtocol.Channel,
                ClientModId = ServerFiltersProtocol.ModId,
                MaxReassembledBytes = ServerFiltersProtocol.MaxBridgeMessageBytes,
            },
            sendFullPacketAsync: (player, packet, log) => global::Program.Send(player, packet, log),
            isClientClosed: p => p.Closed || p.LeavingArea,
            getConnectionKey: p => global::Client.For(p).ConnectionId,
            sendChatReplyAsync: (p, text) => global::Program.PlayerOf(p).Tell(text),
            onError: (ctx, ex) => mod.Log($"[bridge] {ctx}: {ex.Message}"));

        mod.Lifetime.Own(_bridge);
        mod.Lifetime.Own(_bridge.OnPluginReady(async (player, _) => await PushStateAsync(player)));
        mod.Lifetime.Own(_bridge.On<RequestSync>(
            async (player, _) => await PushStateAsync(player),
            ServerFiltersProtocol.MsgRequestSync));
        mod.Lifetime.Own(_bridge.On<FilterRequest>(
            async (player, req) => await SendFilterAsync(player, req),
            ServerFiltersProtocol.MsgRequestFilter));
        mod.Lifetime.Own(_bridge.On<FollowRequest>(
            async (player, req) => await FollowAsync(player, req.FilterId, viaBridge: true),
            ServerFiltersProtocol.MsgFollow));
        mod.Lifetime.Own(_bridge.On<UnfollowRequest>(
            async (player, req) => await UnfollowAsync(player, req.FilterId, viaBridge: true),
            ServerFiltersProtocol.MsgUnfollow));
        mod.Lifetime.Own(_bridge.On<RequestCustomizations>(
            async (player, _) => await SendCustomizationsAsync(player),
            ServerFiltersProtocol.MsgRequestCustomizations));
        mod.Lifetime.Own(_bridge.On<SaveCustomizationsRequest>(
            async (player, req) => await SaveCustomizationsAsync(player, req),
            ServerFiltersProtocol.MsgSaveCustomizations));
        mod.Lifetime.Own(_bridge.On<DeleteCustomizationsRequest>(
            async (player, _) => await DeleteCustomizationsAsync(player),
            ServerFiltersProtocol.MsgDeleteCustomizations));

        mod.Lifetime.Own(GameEvents.RulesetAction(global::Client.DefaultRulesetId).Add(
            id,
            (player, bytes) => _bridge.TryHandleRulesetActionAsync(player, bytes)));
        mod.Lifetime.Own(GameEvents.PlayerLeaving.Add(id, (player, _) =>
        {
            _bridge.Remove(player);
            return Task.CompletedTask;
        }));
        mod.Lifetime.Own(GameEvents.ClientReady.Add(id, async player =>
        {
            if (_bridge.IsPluginReady(player)) await PushStateAsync(player);
        }));
        mod.Lifetime.Own(GameEvents.CosmeticChanged.Add(id, async change =>
        {
            if (change.Slot != CursorCosmeticSlot || _bridge.IsPluginReady(change.Player) != true) return;
            await _bridge.TrySendAsync(
                change.Player,
                new CursorState(ActiveCursorArt(change.Player)),
                ServerFiltersProtocol.MsgCursor);
        }));
        mod.Lifetime.Own(GameEvents.Command(id, "filters", FiltersUsage, (player, _) => ListFiltersAsync(player)));
        mod.Lifetime.Own(GameEvents.Command(id, "filter", FilterUsage, HandleFilterCommandAsync));

        string catalogAccess = _catalogAdminAccounts.Any(a => !string.IsNullOrWhiteSpace(a))
            ? $"catalog commands: {_catalogAdminAccounts.Count(a => !string.IsNullOrWhiteSpace(a))} admin account(s)"
            : "catalog commands disabled (catalogAdminAccounts is empty)";
        mod.Log($"Loaded; catalog has {_catalog.LoadAll().Count} filter(s), "
            + $"{_presets.LoadAll().Count} shared preset(s); {catalogAccess}.");
        if (!_subscriptions.IsHealthy)
            mod.Log($"{SubscriptionsStore.FilePath} is unreadable; subscriptions are disabled until it is fixed.");
        if (!_customizations.IsHealthy)
            mod.Log($"{CustomizationsStore.FilePath} is unreadable; customization sync is disabled until it is fixed.");
    }

    const byte CursorCosmeticSlot = 23;

    static string AccountOf(Player player) =>
        !string.IsNullOrWhiteSpace(player.Character.Account)
            ? player.Character.Account!
            : global::Program.CharacterName(player);

    static string ActiveCursorArt(Player player)
    {
        try
        {
            var worn = CharacterSaves.Cosmetics(global::Program.CharacterName(player));
            if (!worn.TryGetValue(CursorCosmeticSlot, out var saved) || saved.Record == 0) return "";
            var variations = ClientTables.TableOrNull("MicrotransactionCursorVariations");
            var gameSpecific = ClientTables.TableOrNull("MtxTypeGameSpecific");
            var cursors = ClientTables.TableOrNull("WindowCursors");
            if (variations is null || gameSpecific is null || cursors is null) return "";
            uint? hash = saved.Hash;
            if (hash is null or 0 && ClientTables.TableOrNull("MtxTypes") is { } mtxTypes
                && saved.Record > 0 && saved.Record <= (uint)mtxTypes.Count)
                hash = (uint?)mtxTypes[(int)(saved.Record - 1)].LongOrNull("HASH32");
            if (hash is null or 0) return "";
            int gsRow = -1;
            for (int i = 0; i < gameSpecific.Count; i++)
            {
                if (gameSpecific[i].LongOrNull("HASH32") is long h && (uint)h == hash.Value)
                {
                    gsRow = i;
                    break;
                }
            }
            if (gsRow < 0) return "";
            int cursorRow = -1;
            for (int i = 0; i < variations.Count; i++)
            {
                var row = variations[i];
                if (row.LongOrNull("MtxTypeGameSpecific") is long gs && gs == gsRow
                    && row.IntOrNull("CursorType") is int type)
                {
                    cursorRow = type;
                    break;
                }
            }
            if (cursorRow < 0 || cursorRow >= cursors.Count) return "";
            string path = cursors[cursorRow].TextOrNull("CursorDefault") ?? "";
            int slash = path.LastIndexOf('/');
            string file = slash >= 0 ? path[(slash + 1)..] : path;
            int dot = file.LastIndexOf('.');
            return dot > 0 ? file[..dot] : file;
        }
        catch
        {
            return "";
        }
    }

    async Task Tell(Player player, string text)
    {
        try { await global::Program.PlayerOf(player).Tell(text); }
        catch (Exception e) { _mod.Log($"tell failed: {e.Message}"); }
    }

    async Task PushStateAsync(Player player)
    {
        if (_bridge.IsPluginReady(player) != true) return;
        try
        {
            List<FilterSummary> summaries = _catalog.LoadAll()
                .Select(e => new FilterSummary(e.Id, e.Name, e.Description, e.Version, e.Sha256, e.Size, e.Tags))
                .ToList();
            await _bridge.SendAsync(player, new CatalogSnapshot(summaries), ServerFiltersProtocol.MsgCatalog);
            await _bridge.SendAsync(
                player,
                new PresetSnapshot(_presets.LoadAll()),
                ServerFiltersProtocol.MsgPresets);
            await _bridge.SendAsync(
                player,
                new CursorState(ActiveCursorArt(player)),
                ServerFiltersProtocol.MsgCursor);
            if (_subscriptions.IsHealthy)
            {
                List<string> subscribed = _subscriptions.Get(AccountOf(player));
                await _bridge.SendAsync(
                    player,
                    new SubscriptionState(subscribed),
                    ServerFiltersProtocol.MsgSubscriptions);
            }
            else
            {
                await _bridge.SendAsync(
                    player,
                    new SyncStatus("Server subscription data is unreadable; subscriptions were not synced.", false),
                    ServerFiltersProtocol.MsgSyncStatus);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _mod.Log($"push state failed: {e.Message}");
        }
    }

    async Task SendFilterAsync(Player player, FilterRequest request)
    {
        if (request is null || !ServerFiltersProtocol.IsValidId(request.Id))
        {
            await Tell(player, "Invalid filter id.");
            return;
        }
        string account = AccountOf(player);
        if (!_subscriptions.IsHealthy)
        {
            if (_bridge.IsPluginReady(player))
                await _bridge.TrySendAsync(
                    player,
                    new SyncStatus("Server subscription data is unreadable.", false),
                    ServerFiltersProtocol.MsgSyncStatus);
            return;
        }
        List<string> subscribed = _subscriptions.Get(account);
        if (!subscribed.Contains(request.Id, StringComparer.OrdinalIgnoreCase))
        {
            if (_bridge.IsPluginReady(player))
                await _bridge.TrySendAsync(
                    player,
                    new SyncStatus("You are not subscribed to that filter.", false),
                    ServerFiltersProtocol.MsgSyncStatus);
            return;
        }
        FilterEntry? entry = _catalog.LoadAll().FirstOrDefault(
            e => string.Equals(e.Id, request.Id, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            if (_bridge.IsPluginReady(player))
                await _bridge.TrySendAsync(
                    player,
                    new SyncStatus("That filter is no longer on the server.", false),
                    ServerFiltersProtocol.MsgSyncStatus);
            return;
        }
        try
        {
            await _bridge.SendAsync(player,
                new FilterContent(entry.Id, entry.Name, entry.Version, entry.Sha256, entry.Content),
                ServerFiltersProtocol.MsgFilterContent);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _mod.Log($"sending filter '{entry.Id}' failed: {e.Message}");
        }
    }

    async Task SendCustomizationsAsync(Player player)
    {
        if (_bridge.IsPluginReady(player) != true) return;
        try
        {
            if (!_customizations.IsHealthy)
            {
                await _bridge.TrySendAsync(
                    player,
                    new CustomizationsSnapshot(null, "Server customization data is unreadable."),
                    ServerFiltersProtocol.MsgCustomizations);
                return;
            }
            string? json = _customizations.Get(AccountOf(player));
            await _bridge.SendAsync(
                player,
                new CustomizationsSnapshot(json),
                ServerFiltersProtocol.MsgCustomizations);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _mod.Log($"sending customizations failed: {e.Message}");
        }
    }

    async Task SaveCustomizationsAsync(Player player, SaveCustomizationsRequest request)
    {
        if (_bridge.IsPluginReady(player) != true) return;
        try
        {
            if (!_customizations.IsHealthy)
            {
                await _bridge.TrySendAsync(
                    player,
                    new SyncStatus("Server customization data is unreadable; upload failed.", false),
                    ServerFiltersProtocol.MsgSyncStatus);
                return;
            }
            string json = request?.Json ?? "";
            if (!CustomizationsStore.IsValidPayload(json))
            {
                await _bridge.TrySendAsync(
                    player,
                    new SyncStatus("Uploaded customizations are invalid or too large.", false),
                    ServerFiltersProtocol.MsgSyncStatus);
                return;
            }
            bool saved = _customizations.Set(AccountOf(player), json);
            await _bridge.TrySendAsync(
                player,
                new SyncStatus(
                    saved ? "Saved customizations on the server." : "Could not save customizations on the server.",
                    saved),
                ServerFiltersProtocol.MsgSyncStatus);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _mod.Log($"saving customizations failed: {e.Message}");
        }
    }

    async Task DeleteCustomizationsAsync(Player player)
    {
        if (_bridge.IsPluginReady(player) != true) return;
        try
        {
            if (!_customizations.IsHealthy)
            {
                await _bridge.TrySendAsync(
                    player,
                    new SyncStatus("Server customization data is unreadable; delete failed.", false),
                    ServerFiltersProtocol.MsgSyncStatus);
                return;
            }
            CustomizationsStore.RemoveResult result = _customizations.Remove(AccountOf(player));
            (string message, bool ok) = result switch
            {
                CustomizationsStore.RemoveResult.Removed => ("Deleted customizations from the server.", true),
                CustomizationsStore.RemoveResult.Missing => ("No customizations saved on the server.", true),
                _ => ("Could not delete customizations from the server.", false),
            };
            await _bridge.TrySendAsync(player, new SyncStatus(message, ok),
                ServerFiltersProtocol.MsgSyncStatus);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _mod.Log($"deleting customizations failed: {e.Message}");
        }
    }

    async Task ListFiltersAsync(Player player)
    {
        List<FilterEntry> entries = _catalog.LoadAll();
        if (!_subscriptions.IsHealthy)
            await Tell(
                player,
                $"{SubscriptionsStore.FilePath} is unreadable; subscription state is unavailable until it is fixed.");
        var subscribed = new HashSet<string>(
            _subscriptions.Get(AccountOf(player)),
            StringComparer.OrdinalIgnoreCase);
        if (entries.Count == 0)
        {
            await Tell(player, "No server filters are published.");
            return;
        }
        await Tell(player, $"Server filters ({entries.Count}), subscribed: {subscribed.Count}");
        foreach (FilterEntry e in entries)
        {
            string mark = subscribed.Contains(e.Id) ? "[x]" : "[ ]";
            string version = string.IsNullOrEmpty(e.Version) ? "" : $" v{e.Version}";
            string description = e.Description.Length > 0 ? " :: " + e.Description : "";
            await Tell(player, $"{mark} {e.Id} - {e.Name}{version}{description}");
        }
        await Tell(player, "Use /filter follow <id|name> or /filter unfollow <id|name>.");
    }

    async Task ShowFilterInfoAsync(Player player, string query)
    {
        FilterEntry? entry = _catalog.Find(query);
        if (entry is null)
        {
            await Tell(player, $"No server filter matches '{query}'. Use /filters to list them.");
            return;
        }
        await Tell(player, $"{entry.Id} - {entry.Name} v{entry.Version}");
        if (entry.Description.Length > 0) await Tell(player, entry.Description);
        int rules = FilterCatalog.CountRules(entry.Content);
        string sha = entry.Sha256.Length > 12 ? entry.Sha256[..12] : entry.Sha256;
        await Tell(player, $"file: {entry.FileName}; size: {entry.Size} bytes; rules: {rules}; sha256: {sha}");
    }

    async Task ListPresetsAsync(Player player)
    {
        List<QuickPreset> presets = _presets.LoadAll();
        if (presets.Count == 0)
        {
            await Tell(player, "No shared quick presets are published.");
            return;
        }
        await Tell(player, $"Shared quick presets ({presets.Count}):");
        foreach (QuickPreset preset in presets)
            await Tell(player, $"- {preset.Name}");
        await Tell(player, "Open the client panel Templates menu to apply a preset.");
    }

    async Task FollowAsync(Player player, string? query, bool viaBridge)
    {
        FilterEntry? entry = _catalog.Find(query);
        if (entry is null)
        {
            await Tell(player, $"No server filter matches '{query}'. Use /filters to list them.");
            if (viaBridge && _bridge.IsPluginReady(player))
                await _bridge.TrySendAsync(
                    player,
                    new SyncStatus($"No server filter matches '{query}'.", false),
                    ServerFiltersProtocol.MsgSyncStatus);
            return;
        }
        SubscriptionChange change = _subscriptions.Add(AccountOf(player), entry.Id);
        if (change == SubscriptionChange.Failed)
        {
            await Tell(player, $"Could not save subscription to {entry.Name} ({entry.Id}).");
            if (viaBridge && _bridge.IsPluginReady(player))
                await _bridge.TrySendAsync(
                    player,
                    new SyncStatus("Could not save the subscription on the server.", false),
                    ServerFiltersProtocol.MsgSyncStatus);
            return;
        }
        string text = change == SubscriptionChange.Changed
            ? $"Subscribed to {entry.Name} ({entry.Id})."
            : $"Already subscribed to {entry.Name} ({entry.Id}).";
        await Tell(player, text);
        if (_bridge.IsPluginReady(player)) await PushStateAsync(player);
    }

    async Task UnfollowAsync(Player player, string? query, bool viaBridge)
    {
        FilterEntry? entry = _catalog.Find(query);
        string id = entry?.Id ?? (query ?? "").Trim();
        if (!ServerFiltersProtocol.IsValidId(id))
        {
            await Tell(player, $"No server filter matches '{query}'. Use /filters to list them.");
            if (viaBridge && _bridge.IsPluginReady(player))
                await _bridge.TrySendAsync(
                    player,
                    new SyncStatus($"No server filter matches '{query}'.", false),
                    ServerFiltersProtocol.MsgSyncStatus);
            return;
        }
        SubscriptionChange change = _subscriptions.Remove(AccountOf(player), id);
        if (change == SubscriptionChange.Failed)
        {
            string failedName = entry?.Name ?? id;
            await Tell(player, $"Could not save unsubscription from {failedName} ({id}).");
            if (viaBridge && _bridge.IsPluginReady(player))
                await _bridge.TrySendAsync(
                    player,
                    new SyncStatus("Could not save the unsubscription on the server.", false),
                    ServerFiltersProtocol.MsgSyncStatus);
            return;
        }
        string name = entry?.Name ?? id;
        string text = change == SubscriptionChange.Changed
            ? $"Unsubscribed from {name} ({id})."
            : $"Not subscribed to {name} ({id}).";
        await Tell(player, text);
        if (_bridge.IsPluginReady(player)) await PushStateAsync(player);
    }

    async Task HandleFilterCommandAsync(Player player, string[] args)
    {
        if (args.Length == 0)
        {
            await Tell(player, FilterUsage);
            await Tell(player, FiltersUsage);
            return;
        }
        string action = args[0].ToLowerInvariant();
        if (action == "catalog")
        {
            string? account = string.IsNullOrWhiteSpace(player.Character.Account)
                ? null : player.Character.Account!.Trim();
            if (!CatalogAdmin.IsCatalogAdmin(account, _catalogAdminAccounts))
            {
                await Tell(player,
                    "Catalog management is restricted to administrator accounts configured in the mod settings "
                    + "(Catalog administrator accounts, editable in Waypoint).");
                return;
            }
            await HandleCatalogCommandAsync(player, args.Skip(1).ToArray());
            return;
        }
        string query = string.Join(' ', args.Skip(1)).Trim();
        switch (action)
        {
            case "follow":
            case "subscribe":
                if (query.Length == 0) { await Tell(player, "Usage: /filter follow <id|name>"); return; }
                await FollowAsync(player, query, viaBridge: false);
                break;
            case "unfollow":
            case "unsubscribe":
                if (query.Length == 0) { await Tell(player, "Usage: /filter unfollow <id|name>"); return; }
                await UnfollowAsync(player, query, viaBridge: false);
                break;
            case "list":
            case "ls":
                await ListFiltersAsync(player);
                break;
            case "info":
            case "show":
                if (query.Length == 0) { await Tell(player, "Usage: /filter info <id|name>"); return; }
                await ShowFilterInfoAsync(player, query);
                break;
            case "presets":
                await ListPresetsAsync(player);
                break;
            case "sync":
            case "update":
                await Tell(player, "Syncing server filters...");
                await PushStateAsync(player);
                break;
            case "ui":
            case "panel":
                if (_bridge.IsPluginReady(player))
                {
                    try
                    {
                        await _bridge.SendAsync(player, new OpenPanel(), ServerFiltersProtocol.MsgOpenPanel);
                    }
                    catch (Exception e)
                        when (e is IOException or ObjectDisposedException or InvalidOperationException)
                    {
                        _mod.Log($"open panel failed: {e.Message}");
                    }
                }
                else
                {
                    await Tell(
                        player,
                        "The Server Filters client plugin is not loaded (install the mod with both halves).");
                }
                break;
            default:
                await Tell(player, FilterUsage);
                break;
        }
    }

    async Task HandleCatalogCommandAsync(Player player, string[] args)
    {
        if (args.Length == 0 || args[0].Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            IReadOnlyList<CatalogAdmin.CatalogItem> items = _admin.ReadItems();
            if (items.Count == 0)
            {
                await Tell(player, "Catalog is empty.");
                return;
            }
            await Tell(player, $"Catalog ({items.Count}):");
            for (int i = 0; i < items.Count; i++)
            {
                CatalogAdmin.CatalogItem item = items[i];
                string tags = item.Tags.Count > 0 ? $" tags: {string.Join(",", item.Tags)}" : "";
                string pinned = CatalogAdmin.IsBundledDefault(item.Id) ? " [default]" : "";
                await Tell(player, $"{i + 1}. {item.Id} - {item.Name} v{item.Version}{pinned}{tags}");
            }
            await Tell(player, $"Import files folder: {_admin.ImportsFolder}");
            await Tell(player, CatalogUsage);
            return;
        }
        string sub = args[0].ToLowerInvariant();
        switch (sub)
        {
            case "help":
                await Tell(player, CatalogUsage);
                break;
            case "preview":
            {
                if (args.Length < 2) { await Tell(player, CatalogUsage); return; }
                if (!TryParseCatalogOptions(args, 2, out var options, out bool _, out string? optionError))
                {
                    await Tell(player, optionError ?? CatalogUsage);
                    return;
                }
                FilterImportPreview preview = _admin.Preview(args[1]);
                await Tell(player, CatalogAdmin.DescribePreview(preview,
                    options.GetValueOrDefault("id"), options.GetValueOrDefault("name"),
                    options.GetValueOrDefault("version"), SplitTags(options.GetValueOrDefault("tags"))));
                if (preview.Valid)
                    await Tell(player, "Use /filter catalog import <file> ... confirm to publish.");
                break;
            }
            case "import":
            {
                if (args.Length < 2) { await Tell(player, CatalogUsage); return; }
                if (!TryParseCatalogOptions(args, 2, out var options, out bool confirm, out string? optionError))
                {
                    await Tell(player, optionError ?? CatalogUsage);
                    return;
                }
                CatalogOperationResult result = _admin.Import(
                    args[1],
                    options.GetValueOrDefault("id"),
                    options.GetValueOrDefault("name"),
                    options.GetValueOrDefault("version"),
                    options.GetValueOrDefault("description") ?? options.GetValueOrDefault("desc"),
                    SplitTags(options.GetValueOrDefault("tags")),
                    confirm);
                await Tell(player, result.Message);
                if (result.Ok && confirm && _bridge.IsPluginReady(player)) await PushStateAsync(player);
                break;
            }
            case "set":
            {
                if (args.Length < 4) { await Tell(player, CatalogUsage); return; }
                string value = string.Join(' ', args.Skip(3));
                CatalogOperationResult result = _admin.SetField(args[1], args[2], value);
                await Tell(player, result.Message);
                if (result.Ok && _bridge.IsPluginReady(player)) await PushStateAsync(player);
                break;
            }
            case "move":
            {
                if (args.Length < 3) { await Tell(player, CatalogUsage); return; }
                CatalogOperationResult result = _admin.Move(args[1], args[2]);
                await Tell(player, result.Message);
                if (result.Ok && _bridge.IsPluginReady(player)) await PushStateAsync(player);
                break;
            }
            case "remove":
            {
                if (args.Length < 2) { await Tell(player, CatalogUsage); return; }
                CatalogOperationResult result = _admin.Remove(args[1]);
                await Tell(player, result.Message);
                if (result.Ok && _bridge.IsPluginReady(player)) await PushStateAsync(player);
                break;
            }
            default:
                await Tell(player, CatalogUsage);
                break;
        }
    }

    static string[]? SplitTags(string? value) =>
        value is null ? null : value.Split(',',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    static bool TryParseCatalogOptions(string[] args, int start, out Dictionary<string, string> options,
        out bool confirm, out string? error)
    {
        var parsed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        options = parsed;
        confirm = false;
        error = null;
        string? currentKey = null;
        var current = new System.Text.StringBuilder();
        void Flush()
        {
            if (currentKey is not null) parsed[currentKey] = current.ToString().Trim();
            currentKey = null;
            current.Clear();
        }
        for (int i = start; i < args.Length; i++)
        {
            string token = args[i];
            if (token.Equals("confirm", StringComparison.OrdinalIgnoreCase))
            {
                Flush();
                confirm = true;
                continue;
            }
            int eq = token.IndexOf('=');
            if (eq > 0)
            {
                Flush();
                string key = token[..eq].Trim().ToLowerInvariant();
                if (key is not ("id" or "name" or "version" or "desc" or "description" or "tags"))
                {
                    error = $"Unknown option '{key}'. Valid options: id, name, version, desc, tags.";
                    return false;
                }
                currentKey = key;
                current.Append(token[(eq + 1)..]);
            }
            else if (currentKey is not null)
            {
                current.Append(' ').Append(token);
            }
            else
            {
                error = $"Unexpected argument '{token}'.";
                return false;
            }
        }
        Flush();
        return true;
    }

}
