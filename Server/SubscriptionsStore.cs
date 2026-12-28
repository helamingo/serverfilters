using System.Text;
using System.Text.Json;

namespace LocalExile.Mods.ServerFilters;

/// <summary>
/// Per-account filter subscriptions stored in <c>data/mods/serverfilters/subscriptions.json</c>:
/// <c>{ "account": [ "filter-id", ... ] }</c>.
/// </summary>
public enum SubscriptionChange
{
    Changed,
    Unchanged,
    Failed,
}

public sealed class SubscriptionsStore
{
    public const string Folder = "data/mods/serverfilters";
    public const string FilePath = Folder + "/subscriptions.json";

    readonly Action<string> _log;
    readonly Lock _gate = new();
    Dictionary<string, List<string>>? _accounts;
    bool _loadFailed;

    public SubscriptionsStore(Action<string> log)
    {
        _log = log;
    }

    public bool IsHealthy
    {
        get
        {
            lock (_gate)
            {
                _ = LoadLocked();
                return !_loadFailed;
            }
        }
    }

    Dictionary<string, List<string>> LoadLocked()
    {
        if (_accounts is not null) return _accounts;
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        _loadFailed = false;
        try
        {
            if (File.Exists(FilePath))
            {
                string text = File.ReadAllText(FilePath);
                Dictionary<string, List<string>>? raw;
                try
                {
                    raw = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(text);
                }
                catch (JsonException e)
                {
                    PreserveCorruptFile();
                    _log($"reading {FilePath} failed: {e.Message}");
                    _loadFailed = true;
                    raw = null;
                }
                if (raw is not null)
                {
                    foreach (var (account, ids) in raw)
                    {
                        if (string.IsNullOrWhiteSpace(account) || ids is null) continue;
                        var clean = new List<string>();
                        foreach (string id in ids)
                            if (ServerFiltersProtocol.IsValidId(id)
                                && !clean.Contains(id, StringComparer.OrdinalIgnoreCase))
                                clean.Add(id);
                        result[account] = clean;
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"reading {FilePath} failed: {e.Message}");
            _loadFailed = true;
        }
        _accounts = result;
        return _accounts;
    }

    void PreserveCorruptFile()
    {
        try
        {
            string backup = $"{FilePath}.corrupt-{DateTime.UtcNow.Ticks}";
            File.Copy(FilePath, backup, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"backing up unreadable {FilePath} failed: {e.Message}");
        }
    }

    bool SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string json = JsonSerializer.Serialize(_accounts ?? [], new JsonSerializerOptions { WriteIndented = true });
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, FilePath, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"writing {FilePath} failed: {e.Message}");
            return false;
        }
    }

    public List<string> Get(string account)
    {
        lock (_gate)
        {
            var accounts = LoadLocked();
            return accounts.TryGetValue(account, out var ids) ? [.. ids] : [];
        }
    }

    public SubscriptionChange Add(string account, string id)
    {
        lock (_gate)
        {
            var accounts = LoadLocked();
            if (_loadFailed) return SubscriptionChange.Failed;
            accounts.TryGetValue(account, out var existing);
            if (existing is not null && existing.Contains(id, StringComparer.OrdinalIgnoreCase))
                return SubscriptionChange.Unchanged;
            List<string>? previous = existing is null ? null : [.. existing];
            if (!accounts.TryGetValue(account, out var ids))
                accounts[account] = ids = [];
            ids.Add(id);
            if (SaveLocked()) return SubscriptionChange.Changed;
            if (previous is null) accounts.Remove(account);
            else accounts[account] = previous;
            return SubscriptionChange.Failed;
        }
    }

    public SubscriptionChange Remove(string account, string id)
    {
        lock (_gate)
        {
            var accounts = LoadLocked();
            if (_loadFailed) return SubscriptionChange.Failed;
            if (!accounts.TryGetValue(account, out var ids)) return SubscriptionChange.Unchanged;
            List<string> previous = [.. ids];
            bool removed = ids.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase)) > 0;
            if (!removed) return SubscriptionChange.Unchanged;
            if (SaveLocked()) return SubscriptionChange.Changed;
            accounts[account] = previous;
            return SubscriptionChange.Failed;
        }
    }
}
