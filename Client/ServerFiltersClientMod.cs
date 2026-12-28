using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;
using LocalExile.Client.Sdk.Protocol;

namespace LocalExile.Mods.ServerFilters.Client;

/// <summary>
/// LECE client half of <c>serverfilters</c>: receives the catalog and subscriptions from the server half over
/// ServerBridge, downloads subscribed filters into ordinary local <c>.filter</c> files in
/// <c>Documents\My Games\Path of Exile</c>, and reloads the active filter when it changes.
/// User rules are kept separately in <c>customizations.json</c> and re-applied after every server update.
/// An ImGui overlay panel (Alt+Shift+F) lists filters and lets the player subscribe and edit custom rules.
/// It never writes into <c>OnlineFilters</c>, so GGG's online-filter machinery and retail do not touch these files.
/// </summary>
public sealed class ServerFiltersClientMod : IClientMod
{
    const string Title = "Server Filters";
    const string FilePrefix = ServerFiltersProtocol.FilterFilePrefix;
    const string BaseFolderName = "base";
    const int MaxFileNameLength = 96;
    const string ToggleKeybindId = "serverfilters.toggle_panel";

    IClientContext? _ctx;
    LocalFilterStateStore? _store;
    CustomizationStore? _customizations;
    string _dataDirectory = "";
    readonly Dictionary<string, FilterSummary> _catalog = new(StringComparer.OrdinalIgnoreCase);
    readonly List<FilterSummary> _orderedCatalog = [];
    readonly HashSet<string> _subscribed = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _requested = new(StringComparer.OrdinalIgnoreCase);
    bool _unloading;

    // Overlay panel state (game-thread only)
    bool _panelOpen;
    string? _customizingFilterId;
    string _ruleDraft = "";
    int _editingRuleIndex = -1;
    bool _ruleDraftNeedsSync;

    // If the game rejects a customized or server-updated render, restore the previous file.
    sealed record PendingRollback(
        string FilterId,
        string Path,
        string Previous,
        bool Existed,
        string Written,
        bool RestoreMetadata = false,
        string BasePath = "",
        string PreviousBase = "",
        bool BaseExisted = false,
        LocalFilterState? PreviousState = null,
        bool HadPreviousState = false);

    PendingRollback? _pendingRollback;

    public void Load(IClientContext context)
    {
        _ctx = context;
        _unloading = false;
        _dataDirectory = context.ModDataDirectory;
        if (string.IsNullOrWhiteSpace(_dataDirectory))
            _dataDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LocalExile",
                "ServerFilters");
        _store = new LocalFilterStateStore(_dataDirectory);
        _customizations = new CustomizationStore(_dataDirectory);
        try { _store.Load(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or NotSupportedException)
        {
            context.Logger.Warn($"reading local filter manifest failed: {e.Message}");
        }
        try { _customizations.Load(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or NotSupportedException)
        {
            context.Logger.Warn($"reading local filter customizations failed: {e.Message}");
        }

        context.TrackDisposable(
            context.Net.OnGameThread<CatalogSnapshot>(OnCatalog, ServerFiltersProtocol.MsgCatalog));
        context.TrackDisposable(
            context.Net.OnGameThread<SubscriptionState>(OnSubscriptions, ServerFiltersProtocol.MsgSubscriptions));
        context.TrackDisposable(
            context.Net.OnGameThread<FilterContent>(OnFilterContent, ServerFiltersProtocol.MsgFilterContent));
        context.TrackDisposable(
            context.Net.OnGameThread<SyncStatus>(OnSyncStatus, ServerFiltersProtocol.MsgSyncStatus));
        context.TrackDisposable(
            context.Net.OnGameThread<OpenPanel>(_ => OpenPanelFromServer(), ServerFiltersProtocol.MsgOpenPanel));

        context.Net.HandshakeCompleted += OnHandshakeCompleted;
        context.Game.ItemFilter.FilterReloaded += OnFilterReloaded;
        context.TrackDisposable(context.Game.Input.Keybinds.Register(
            ToggleKeybindId,
            "Server Filters: toggle panel",
            KeyChord.FromKey('F', KeyModifiers.Alt | KeyModifiers.Shift),
            () => OnGameThread(TogglePanel),
            allowWhenTextInputFocused: false,
            suppressGameInput: true));
        context.TrackDisposable(
            context.Game.Overlay.RegisterRenderer(
                "serverfilters.panel", DrawPanel, priority: 20, drawWhenHidden: true));
        if (context.Net.IsHandshakeComplete) RequestSync();

        context.Logger.Info("Server Filters client loaded.");
    }

    public void Unload()
    {
        _unloading = true;
        if (_ctx is not null)
        {
            _ctx.Net.HandshakeCompleted -= OnHandshakeCompleted;
            _ctx.Game.ItemFilter.FilterReloaded -= OnFilterReloaded;
        }
        _ctx = null;
        _catalog.Clear();
        _orderedCatalog.Clear();
        _subscribed.Clear();
        _requested.Clear();
        _panelOpen = false;
        _customizingFilterId = null;
        _ruleDraft = "";
        _editingRuleIndex = -1;
        _pendingRollback = null;
    }

    void OnGameThread(Action action)
    {
        if (_unloading || _ctx is not { } ctx) return;
        if (ctx.Scheduler.IsOnGameThread) action();
        else ctx.Scheduler.RunOnGameThread(() => { if (!_unloading) action(); });
    }

    // ---- Server messages ------------------------------------------------------------------------------------------

    void OnHandshakeCompleted(ServerHandshake _) => RequestSync();

    void RequestSync()
    {
        try
        {
            if (_ctx?.Net.IsHandshakeComplete == true)
                _ctx.Net.Send(new RequestSync(), ServerFiltersProtocol.MsgRequestSync);
        }
        catch (Exception e)
        {
            _ctx?.Logger.Warn($"RequestSync failed: {e.Message}");
        }
    }

    void OnCatalog(CatalogSnapshot snapshot)
    {
        if (_unloading) return;
        _catalog.Clear();
        _orderedCatalog.Clear();
        foreach (FilterSummary? entry in snapshot?.Filters ?? [])
        {
            if (entry is null || !ServerFiltersProtocol.IsValidId(entry.Id)) continue;
            _catalog[entry.Id] = entry;
        }
        _orderedCatalog.AddRange(_catalog.Values.OrderBy(e => e.Id, StringComparer.OrdinalIgnoreCase));
        if (_subscribed.Count > 0) RequestMissing();
    }

    void OnSubscriptions(SubscriptionState state)
    {
        if (_unloading) return;
        _subscribed.Clear();
        foreach (string? id in state?.FilterIds ?? [])
            if (ServerFiltersProtocol.IsValidId(id)) _subscribed.Add(id!);
        _requested.Clear();
        CleanupUnsubscribed();
        RequestMissing();
        if (_customizingFilterId is string cid && !_subscribed.Contains(cid)) _customizingFilterId = null;
    }

    void OnSyncStatus(SyncStatus status)
    {
        if (_unloading) return;
        _requested.Clear();
        if (!status.Ok) Toast(status.Message, ToastSeverity.Warning);
        else if (!string.IsNullOrWhiteSpace(status.Message)) Toast(status.Message, ToastSeverity.Info);
    }

    void OnFilterContent(FilterContent content)
    {
        if (_unloading || _ctx is null || _store is null) return;
        if (content is null || !ServerFiltersProtocol.IsValidId(content.Id)) return;
        _requested.Remove(content.Id);
        if (!_subscribed.Contains(content.Id)) return;

        string text = content.Content ?? "";
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length > ServerFiltersProtocol.MaxFilterBytes)
        {
            Fail($"Filter '{content.Name}' is too large ({bytes.Length} bytes).");
            return;
        }
        string sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!string.Equals(sha, content.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            Fail($"Filter '{content.Name}' failed its checksum check.");
            return;
        }
        if (_catalog.TryGetValue(content.Id, out FilterSummary? summary)
            && !string.Equals(sha, summary.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            // The server file changed between its catalog snapshot and this content response.
            _catalog[content.Id] = summary with
            {
                Name = content.Name ?? summary.Name,
                Version = content.Version ?? summary.Version,
                Sha256 = sha,
                Size = bytes.Length,
            };
            _orderedCatalog.Clear();
            _orderedCatalog.AddRange(_catalog.Values.OrderBy(e => e.Id, StringComparer.OrdinalIgnoreCase));
            _ctx.Logger.Info($"filter '{content.Id}' content is newer than the last catalog snapshot.");
        }

        string basePath = BasePath(content.Id);
        string previousBase = "";
        bool previousBaseExisted = false;
        try
        {
            Directory.CreateDirectory(GetBaseFolder());
            previousBaseExisted = File.Exists(basePath);
            if (previousBaseExisted) previousBase = File.ReadAllText(basePath, Encoding.UTF8);
            AtomicWrite(basePath, text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Fail($"Could not cache filter '{content.Name}': {e.Message}");
            return;
        }

        string folder = GetFilterFolder();
        string fileName = EnsureFileName(content.Id, content.Name ?? content.Id, folder);
        string path = Path.Combine(folder, fileName);
        bool existed = _store.Items.TryGetValue(content.Id, out LocalFilterState? old);
        bool changed = !existed
            || !string.Equals(old!.Sha256, sha, StringComparison.OrdinalIgnoreCase)
            || old.FileName != fileName;
        string rendered = Render(content.Id, text);
        string previous = "";
        bool previousExisted = false;

        try
        {
            Directory.CreateDirectory(folder);
            previousExisted = File.Exists(path);
            if (previousExisted) previous = File.ReadAllText(path, Encoding.UTF8);
            AtomicWrite(path, rendered);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Fail($"Could not write filter '{content.Name}': {e.Message}");
            return;
        }

        if (existed && old!.FileName != fileName)
            TryDeleteInactive(Path.Combine(folder, old.FileName));

        _store.Items[content.Id] = new LocalFilterState
        {
            Id = content.Id,
            Name = content.Name ?? content.Id,
            Version = content.Version ?? "",
            Sha256 = sha,
            FileName = fileName,
            UpdatedUtc = DateTime.UtcNow.ToString("O"),
        };
        SaveStore();

        if (changed)
        {
            bool active = IsActiveFilter(path);
            if (active)
            {
                _pendingRollback = new PendingRollback(
                    content.Id,
                    path,
                    previous,
                    previousExisted,
                    rendered,
                    RestoreMetadata: true,
                    BasePath: basePath,
                    PreviousBase: previousBase,
                    BaseExisted: previousBaseExisted,
                    PreviousState: old,
                    HadPreviousState: existed);
                if (!_ctx.Game.ItemFilter.Reload())
                {
                    _pendingRollback = null;
                    _ctx.Logger.Warn($"could not dispatch item filter reload for '{content.Id}'.");
                    Toast(
                        $"Filter '{content.Name}' {(existed ? "updated" : "installed")}, "
                        + "but the reload was not dispatched.",
                        ToastSeverity.Warning);
                    return;
                }
            }
            string suffix = active ? "" : " Open Options or the Server Filters panel to select it.";
            Toast(
                $"Filter '{content.Name}' {(existed ? "updated" : "installed")}.{suffix}",
                ToastSeverity.Success);
            _ctx.Logger.Info(
                $"filter '{content.Id}' saved to {fileName} "
                + $"({(existed ? "updated" : "installed")}{(active ? ", active" : "")}).");
        }
    }

    /// <summary>Applies the locally stored user rules on top of a server filter.</summary>
    string Render(string filterId, string content) =>
        _customizations is not null ? _customizations.Render(filterId, content) : content;

    // ---- File management ------------------------------------------------------------------------------------------

    void CleanupUnsubscribed()
    {
        if (_store is null) return;
        string folder = GetFilterFolder();
        bool changed = false;
        foreach (string id in _store.Items.Keys.ToList())
        {
            if (_subscribed.Contains(id)) continue;
            LocalFilterState item = _store.Items[id];
            string path = Path.Combine(folder, item.FileName);
            if (IsActiveFilter(path)) continue; // keep while it is the active filter
            try
            {
                if (File.Exists(path)) File.Delete(path);
                if (File.Exists(BasePath(id))) File.Delete(BasePath(id));
                _store.Items.Remove(id);
                changed = true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _ctx?.Logger.Warn($"could not remove unsubscribed filter '{id}': {e.Message}");
            }
        }
        if (changed) SaveStore();
    }

    bool BaseMatches(string id, LocalFilterState local)
    {
        string basePath = BasePath(id);
        if (local.Sha256.Length == 0 || !File.Exists(basePath)) return false;
        try
        {
            string baseText = File.ReadAllText(basePath, Encoding.UTF8);
            string baseSha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(baseText)));
            return string.Equals(baseSha, local.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    void RequestMissing()
    {
        if (_ctx?.Net.IsHandshakeComplete != true || _store is null) return;
        string folder = GetFilterFolder();
        foreach (string id in _subscribed)
        {
            if (!_catalog.TryGetValue(id, out FilterSummary? summary)) continue;
            bool need = !_store.Items.TryGetValue(id, out LocalFilterState? local)
                || !string.Equals(local.Sha256, summary.Sha256, StringComparison.OrdinalIgnoreCase)
                || local.FileName.Length == 0
                || !File.Exists(Path.Combine(folder, local.FileName))
                || !BaseMatches(id, local);
            if (!need || !_requested.Add(id)) continue;
            try
            {
                _ctx.Net.Send(new FilterRequest(id), ServerFiltersProtocol.MsgRequestFilter);
            }
            catch (Exception e)
            {
                _requested.Remove(id);
                _ctx.Logger.Warn($"could not request filter '{id}': {e.Message}");
            }
        }
    }

    /// <summary>Re-renders a subscribed filter's output file after its customizations changed.</summary>
    void RerenderFilter(string id)
    {
        if (_store is null || _ctx is null || !_store.Items.TryGetValue(id, out LocalFilterState? state)) return;
        string basePath = BasePath(id);
        if (!File.Exists(basePath))
        {
            // Base content not cached yet: ask the server for the filter again.
            _requested.Remove(id);
            RequestMissing();
            return;
        }
        try
        {
            string baseText = File.ReadAllText(basePath, Encoding.UTF8);
            string baseSha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(baseText)));
            if (!string.Equals(baseSha, state.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                // Base cache is stale/corrupt: force a fresh download from the server.
                File.Delete(basePath);
                _requested.Remove(id);
                RequestMissing();
                return;
            }
            string folder = GetFilterFolder();
            string path = Path.Combine(folder, state.FileName);
            bool existed = File.Exists(path);
            string previous = existed ? File.ReadAllText(path, Encoding.UTF8) : "";
            string rendered = Render(id, baseText);
            AtomicWrite(path, rendered);
            if (IsActiveFilter(path))
            {
                _pendingRollback = new PendingRollback(id, path, previous, existed, rendered);
                if (!_ctx.Game.ItemFilter.Reload())
                {
                    _pendingRollback = null;
                    _ctx.Logger.Warn($"could not dispatch item filter reload for '{id}'.");
                    Toast(
                        $"Customization saved for '{state.Name}', but the reload was not dispatched. "
                        + "Reload the filter manually.",
                        ToastSeverity.Warning);
                    return;
                }
            }
            Toast($"Customization applied to '{state.Name}'.", ToastSeverity.Success);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Fail($"Could not apply customization: {e.Message}");
        }
    }

    string GetFilterFolder()
    {
        string folder = _ctx?.Game.ItemFilter.GetState().FilterFolder ?? "";
        if (!string.IsNullOrWhiteSpace(folder)) return folder;
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "My Games",
            "Path of Exile");
    }

    string GetBaseFolder() => Path.Combine(_dataDirectory, BaseFolderName);

    string BasePath(string id) => Path.Combine(GetBaseFolder(), id + ".filter");

    string EnsureFileName(string id, string name, string folder)
    {
        string clean = Sanitize(name);
        if (clean.Length == 0) clean = Sanitize(id);
        for (int n = 0; n < 1000; n++)
        {
            string candidate = n == 0
                ? $"{FilePrefix}{clean}.filter"
                : $"{FilePrefix}{clean} ({id}{(n > 1 ? " " + n : "")}).filter";
            bool usedByOther = _store is not null
                && _store.Items.Any(kv => !string.Equals(kv.Key, id, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(kv.Value.FileName, candidate, StringComparison.OrdinalIgnoreCase));
            if (usedByOther) continue;
            bool owned = _store is not null
                && _store.Items.TryGetValue(id, out LocalFilterState? current)
                && string.Equals(current!.FileName, candidate, StringComparison.OrdinalIgnoreCase);
            if (owned || !File.Exists(Path.Combine(folder, candidate)))
                return candidate;
        }
        return $"{FilePrefix}{clean} ({id} {Guid.NewGuid():N}).filter";
    }

    static string Sanitize(string name)
    {
        var sb = new StringBuilder(name.Length);
        char[] invalid = Path.GetInvalidFileNameChars();
        foreach (char c in name.Normalize().Trim())
        {
            if (char.IsControl(c) || Array.IndexOf(invalid, c) >= 0
                || c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
                sb.Append(' ');
            else
                sb.Append(c);
        }
        string clean = string.Join(
                ' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Trim()
            .TrimEnd('.');
        if (clean.Length > MaxFileNameLength) clean = clean[..MaxFileNameLength].TrimEnd('.', ' ');
        return clean;
    }

    bool IsActiveFilter(string path)
    {
        if (_ctx is null) return false;
        ItemFilterState state = _ctx.Game.ItemFilter.GetState();
        string fileName = Path.GetFileName(path);
        if (!string.IsNullOrEmpty(state.FilterPath))
        {
            if (string.Equals(state.FilterPath, path, StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(
                    Path.GetFileName(state.FilterPath), fileName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return !string.IsNullOrEmpty(state.FilterName)
            && string.Equals(state.FilterName, fileName, StringComparison.OrdinalIgnoreCase);
    }

    void TryDeleteInactive(string path)
    {
        try
        {
            if (File.Exists(path) && !IsActiveFilter(path)) File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _ctx?.Logger.Warn($"could not delete old filter file: {e.Message}");
        }
    }

    void OnFilterReloaded(ItemFilterReloadedEventArgs evt)
    {
        if (_unloading) return;
        if (!evt.Succeeded)
        {
            string message = string.IsNullOrWhiteSpace(evt.StatusMessage)
                ? "The game rejected the item filter."
                : evt.StatusMessage;
            _ctx?.Logger.Warn($"item filter reload failed: {message}");
            if (_pendingRollback is { } pending)
            {
                _pendingRollback = null;
                bool currentMatches = false;
                try
                {
                    currentMatches = File.Exists(pending.Path)
                        && string.Equals(
                            File.ReadAllText(pending.Path, Encoding.UTF8),
                            pending.Written,
                            StringComparison.Ordinal);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    _ctx?.Logger.Warn($"could not verify rejected filter file: {e.Message}");
                }
                if (!currentMatches)
                {
                    _ctx?.Logger.Warn("skipping rollback because the filter file changed after the rejected reload.");
                }
                else
                {
                    try
                    {
                        if (pending.Existed) AtomicWrite(pending.Path, pending.Previous);
                        else if (File.Exists(pending.Path)) File.Delete(pending.Path);
                        _ctx?.Logger.Warn(
                            "previous filter file restored after the game rejected the filter update.");
                        message += " Previous file restored.";
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        _ctx?.Logger.Warn($"could not restore previous filter file: {e.Message}");
                    }
                    if (pending.RestoreMetadata) RestoreMetadata(pending);
                }
            }
            Toast("Filter failed to load: " + message, ToastSeverity.Error);
        }
        else
        {
            _pendingRollback = null;
        }
    }

    void RestoreMetadata(PendingRollback pending)
    {
        try
        {
            if (pending.BaseExisted) AtomicWrite(pending.BasePath, pending.PreviousBase);
            else if (File.Exists(pending.BasePath)) File.Delete(pending.BasePath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _ctx?.Logger.Warn($"could not restore previous cached filter content: {e.Message}");
        }
        if (_store is null) return;
        if (pending.HadPreviousState) _store.Items[pending.FilterId] = pending.PreviousState!;
        else _store.Items.Remove(pending.FilterId);
        SaveStore();
    }

    static void AtomicWrite(string path, string text)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }

    void SaveStore()
    {
        try { _store?.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _ctx?.Logger.Warn($"saving local filter manifest failed: {e.Message}");
        }
    }

    void SaveCustomizations()
    {
        try { _customizations?.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            _ctx?.Logger.Warn($"saving filter customizations failed: {e.Message}");
        }
    }

    void Fail(string message)
    {
        _ctx?.Logger.Warn(message);
        Toast(message, ToastSeverity.Error);
    }

    void Toast(string message, ToastSeverity severity)
    {
        try { _ctx?.Game.Toasts.Show(Title, message, severity, TimeSpan.FromSeconds(4)); }
        catch { }
    }

    // ---- ImGui overlay panel --------------------------------------------------------------------------------------

    void TogglePanel()
    {
        if (_ctx is not { } ctx || _unloading) return;
        if (!ctx.Game.Overlay.IsAvailable)
        {
            Toast(
                "Overlay panel is unavailable on this renderer. "
                + "Use chat commands: /filters, /filter follow <id>.",
                ToastSeverity.Warning);
            return;
        }
        _panelOpen = !_panelOpen;
        if (_panelOpen) RequestSync();
    }

    void OpenPanelFromServer()
    {
        if (_ctx is not { } ctx || _unloading) return;
        if (!ctx.Game.Overlay.IsAvailable)
        {
            Toast(
                "Overlay panel is unavailable on this renderer. "
                + "Use chat commands: /filters, /filter follow <id>.",
                ToastSeverity.Warning);
            return;
        }
        _panelOpen = true;
        RequestSync();
    }

    void DrawPanel(IOverlayDraw ui)
    {
        if (_unloading || _ctx is not { } ctx || !_panelOpen) return;
        if (!ctx.Game.Overlay.IsAvailable) return;
        bool open = true;
        ui.SetNextWindowSize(600f, 680f, OverlayCond.FirstUseEver);
        bool visible = ui.BeginWindow("Server Filters###serverfilters_window", ref open, OverlayWindowFlags.None);
        if (visible)
        {
            ui.TextWrapped(
                "Server-hosted filters. Subscribe to receive automatic updates. "
                + "Your custom rules are saved locally and re-applied after every server update.");
            if (ui.Button("Refresh / Sync", 140f))
                RequestSync();
            ui.SameLine();
            ui.TextDisabled(ctx.Net.IsHandshakeComplete ? "Server bridge: connected" : "Server bridge: connecting...");
            ui.Separator();

            if (_catalog.Count == 0)
            {
                ui.TextDisabled("No filters received yet. Connect to the server and click Refresh / Sync.");
            }
            else
            {
                string filterFolder = GetFilterFolder();
                ui.BeginChild("##serverfilters_list", 0f, 270f);
                foreach (FilterSummary entry in _orderedCatalog)
                {
                    ui.PushId(entry.Id);
                    DrawFilterRow(ui, ctx, entry, filterFolder);
                    ui.PopId();
                }
                ui.EndChild();
            }

            if (_customizingFilterId is string cid && _catalog.TryGetValue(cid, out FilterSummary? customEntry))
            {
                ui.SeparatorText($"Customize: {customEntry.Name} [{customEntry.Id}]");
                DrawCustomization(ui, customEntry);
            }
            else
            {
                ui.Separator();
                ui.TextDisabled("Click Customize on a subscribed filter to add rules that survive server updates.");
            }

            ui.Separator();
            ui.TextDisabled(
                "Chat: /filters, /filter follow <id>, /filter unfollow <id>, /filter sync, /filter ui.  "
                + "Toggle panel: Alt+Shift+F");
        }
        ui.EndWindow();
        if (!open) _panelOpen = false;
    }

    void DrawFilterRow(IOverlayDraw ui, IClientContext ctx, FilterSummary entry, string filterFolder)
    {
        bool subscribed = _subscribed.Contains(entry.Id);
        ui.TextColored(OverlayColors.Gold, $"{entry.Name}  [{entry.Id}]  v{entry.Version}");
        if (!string.IsNullOrWhiteSpace(entry.Description))
            ui.TextDisabled(entry.Description);

        if (ui.Button(subscribed ? "Unsubscribe" : "Subscribe", 130f))
        {
            if (subscribed) SendToServer(ctx, new UnfollowRequest(entry.Id), ServerFiltersProtocol.MsgUnfollow);
            else SendToServer(ctx, new FollowRequest(entry.Id), ServerFiltersProtocol.MsgFollow);
        }
        ui.SameLine();
        if (ui.Button("Customize", 110f))
        {
            _customizingFilterId = entry.Id;
            _ruleDraft = "";
            _editingRuleIndex = -1;
            _ruleDraftNeedsSync = true;
        }
        ui.SameLine();

        string status;
        if (!subscribed)
        {
            status = "Not subscribed";
        }
        else if (_store is not null && _store.Items.TryGetValue(entry.Id, out LocalFilterState? local))
        {
            bool upToDate = string.Equals(local.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(filterFolder, local.FileName));
            int ruleCount = _customizations?.Get(entry.Id)?.Rules.Count ?? 0;
            status = upToDate
                ? $"Subscribed, up to date{(ruleCount > 0 ? $", {ruleCount} rule(s)" : "")}"
                : "Subscribed, syncing...";
        }
        else
        {
            status = "Subscribed, downloading...";
        }
        ui.TextDisabled(status);
    }

    void DrawCustomization(IOverlayDraw ui, FilterSummary entry)
    {
        FilterCustomization? custom = _customizations?.Get(entry.Id);
        int count = custom?.Rules.Count ?? 0;
        if (count == 0)
        {
            ui.TextDisabled("No custom rules yet.");
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                if (custom is null || i >= custom.Rules.Count) break;
                UserFilterRule rule = custom.Rules[i];
                ui.PushId(i);
                bool enabled = rule.Enabled;
                if (ui.Checkbox("Enabled", ref enabled))
                {
                    rule.Enabled = enabled;
                    SaveCustomizations();
                    RerenderFilter(entry.Id);
                }
                ui.SameLine();
                if (ui.SmallButton("Edit"))
                {
                    _editingRuleIndex = i;
                    _ruleDraft = rule.Text;
                    _ruleDraftNeedsSync = true;
                }
                ui.SameLine();
                if (ui.SmallButton("Delete"))
                {
                    custom.Rules.RemoveAt(i);
                    SaveCustomizations();
                    if (_editingRuleIndex == i) { _editingRuleIndex = -1; _ruleDraft = ""; _ruleDraftNeedsSync = true; }
                    else if (_editingRuleIndex > i) _editingRuleIndex--;
                    RerenderFilter(entry.Id);
                    ui.PopId();
                    break;
                }
                ui.PopId();
                string firstLine = rule.Text.Split('\n')[0].TrimEnd('\r');
                if (firstLine.Length > 70) firstLine = firstLine[..67] + "...";
                ui.TextDisabled("  " + firstLine);
            }
        }

        ui.TextDisabled("New rule in PoE filter syntax (first matching rule wins):");
        ui.InputTextMultiline("##serverfilters_rule_text", ref _ruleDraft, 560f, 110f, 4096,
            OverlayInputTextFlags.None, forceSetBuffer: _ruleDraftNeedsSync);
        _ruleDraftNeedsSync = false;

        if (ui.Button(_editingRuleIndex >= 0 ? "Save rule" : "Add rule", 120f))
        {
            string text = _ruleDraft.Trim();
            if (text.Length == 0)
            {
                Toast("Rule text is empty.", ToastSeverity.Warning);
            }
            else
            {
                FilterCustomization target = _customizations!.GetOrCreate(entry.Id);
                if (_editingRuleIndex >= 0 && _editingRuleIndex < target.Rules.Count)
                    target.Rules[_editingRuleIndex].Text = text;
                else
                    target.Rules.Add(new UserFilterRule { Text = text, Enabled = true });
                SaveCustomizations();
                _ruleDraft = "";
                _editingRuleIndex = -1;
                _ruleDraftNeedsSync = true;
                RerenderFilter(entry.Id);
            }
        }
        ui.SameLine();
        if (ui.Button("Clear rule text", 130f))
        {
            _ruleDraft = "";
            _editingRuleIndex = -1;
            _ruleDraftNeedsSync = true;
        }
        ui.SameLine();
        if (ui.Button("Reset filter", 120f))
        {
            _customizations?.Items.Remove(entry.Id);
            SaveCustomizations();
            _ruleDraft = "";
            _editingRuleIndex = -1;
            _ruleDraftNeedsSync = true;
            RerenderFilter(entry.Id);
        }
        ui.SameLine();
        if (ui.Button("Close", 80f))
        {
            _customizingFilterId = null;
            _ruleDraft = "";
            _editingRuleIndex = -1;
            _ruleDraftNeedsSync = true;
        }
    }

    void SendToServer<T>(IClientContext ctx, T message, string messageType)
    {
        try
        {
            if (ctx.Net.IsHandshakeComplete)
                ctx.Net.Send(message, messageType);
            else
                Toast("Waiting for the server bridge handshake; try again in a moment.", ToastSeverity.Info);
        }
        catch (Exception e)
        {
            _ctx?.Logger.Warn($"sending {messageType} failed: {e.Message}");
        }
    }
}
