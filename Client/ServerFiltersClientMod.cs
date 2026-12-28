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
/// It never writes into <c>OnlineFilters</c>, so GGG's online-filter machinery and retail do not touch these files.
/// </summary>
public sealed class ServerFiltersClientMod : IClientMod
{
    const string Title = "Server Filters";
    const string FilePrefix = "LocalExile Server - ";
    const int MaxFileNameLength = 96;

    IClientContext? _ctx;
    LocalFilterStateStore? _store;
    readonly Dictionary<string, FilterSummary> _catalog = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _subscribed = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _requested = new(StringComparer.OrdinalIgnoreCase);
    bool _unloading;

    public void Load(IClientContext context)
    {
        _ctx = context;
        _unloading = false;
        string dataDir = context.ModDataDirectory;
        if (string.IsNullOrWhiteSpace(dataDir))
            dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LocalExile", "ServerFilters");
        _store = new LocalFilterStateStore(dataDir);
        try { _store.Load(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            context.Logger.Warn($"reading local filter manifest failed: {e.Message}");
        }

        context.TrackDisposable(context.Net.OnGameThread<CatalogSnapshot>(OnCatalog, ServerFiltersProtocol.MsgCatalog));
        context.TrackDisposable(context.Net.OnGameThread<SubscriptionState>(OnSubscriptions, ServerFiltersProtocol.MsgSubscriptions));
        context.TrackDisposable(context.Net.OnGameThread<FilterContent>(OnFilterContent, ServerFiltersProtocol.MsgFilterContent));
        context.TrackDisposable(context.Net.OnGameThread<SyncStatus>(OnSyncStatus, ServerFiltersProtocol.MsgSyncStatus));

        context.Net.HandshakeCompleted += OnHandshakeCompleted;
        context.Game.ItemFilter.FilterReloaded += OnFilterReloaded;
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
        _subscribed.Clear();
        _requested.Clear();
    }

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
        foreach (FilterSummary? entry in snapshot?.Filters ?? [])
        {
            if (entry is null || !ServerFiltersProtocol.IsValidId(entry.Id)) continue;
            _catalog[entry.Id] = entry;
        }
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
        if (!string.Equals(sha, content.Sha256, StringComparison.OrdinalIgnoreCase)
            || (_catalog.TryGetValue(content.Id, out FilterSummary? summary)
                && !string.Equals(sha, summary.Sha256, StringComparison.OrdinalIgnoreCase)))
        {
            Fail($"Filter '{content.Name}' failed its checksum check.");
            return;
        }

        string folder = GetFilterFolder();
        string fileName = EnsureFileName(content.Id, content.Name ?? content.Id, folder);
        string path = Path.Combine(folder, fileName);
        bool existed = _store.Items.TryGetValue(content.Id, out LocalFilterState? old);
        bool changed = !existed || old!.Sha256 != sha || old.FileName != fileName;
        string rendered = Render(content.Id, text);

        try
        {
            Directory.CreateDirectory(folder);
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
            if (active) _ctx.Game.ItemFilter.Reload();
            string suffix = active ? "" : " Open Options to select it.";
            Toast($"Filter '{content.Name}' {(existed ? "updated" : "installed")}.{suffix}",
                ToastSeverity.Success);
            _ctx.Logger.Info($"filter '{content.Id}' saved to {fileName} ({(existed ? "updated" : "installed")}{(active ? ", active" : "")}).");
        }
    }

    /// <summary>Applies user customizations to a server filter. Overlay rendering is added in the next phase.</summary>
    static string Render(string filterId, string content) => content;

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
                || !File.Exists(Path.Combine(folder, local.FileName));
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

    string GetFilterFolder()
    {
        string folder = _ctx?.Game.ItemFilter.GetState().FilterFolder ?? "";
        if (!string.IsNullOrWhiteSpace(folder)) return folder;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "Path of Exile");
    }

    string EnsureFileName(string id, string name, string folder)
    {
        string clean = Sanitize(name);
        if (clean.Length == 0) clean = Sanitize(id);
        string candidate = FilePrefix + clean + ".filter";
        if (_store is not null)
        {
            foreach (var kv in _store.Items)
            {
                if (string.Equals(kv.Key, id, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(kv.Value.FileName, candidate, StringComparison.OrdinalIgnoreCase))
                {
                    candidate = $"{FilePrefix}{clean} ({id}).filter";
                    break;
                }
            }
            bool owned = _store.Items.TryGetValue(id, out LocalFilterState? current)
                && string.Equals(current!.FileName, candidate, StringComparison.OrdinalIgnoreCase);
            if (!owned && File.Exists(Path.Combine(folder, candidate)))
                candidate = $"{FilePrefix}{clean} ({id}).filter";
        }
        return candidate;
    }

    static string Sanitize(string name)
    {
        var sb = new StringBuilder(name.Length);
        char[] invalid = Path.GetInvalidFileNameChars();
        foreach (char c in name.Normalize().Trim())
        {
            if (char.IsControl(c) || Array.IndexOf(invalid, c) >= 0 || c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
                sb.Append(' ');
            else
                sb.Append(c);
        }
        string clean = string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim().TrimEnd('.');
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
            if (string.Equals(Path.GetFileName(state.FilterPath), fileName, StringComparison.OrdinalIgnoreCase)) return true;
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
            string message = string.IsNullOrWhiteSpace(evt.StatusMessage) ? "The game rejected the item filter." : evt.StatusMessage;
            _ctx?.Logger.Warn($"item filter reload failed: {message}");
            Toast("Filter failed to load: " + message, ToastSeverity.Error);
        }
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
}
