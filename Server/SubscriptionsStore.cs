using System.Text;
using System.Text.Json;

namespace LocalExile.Mods.ServerFilters;

/// <summary>
/// Per-account filter subscriptions stored in <c>data/mods/serverfilters/subscriptions.json</c>:
/// <c>{ "account": [ "filter-id", ... ] }</c>.
/// </summary>
public sealed class SubscriptionsStore
{
    public const string Folder = "data/mods/serverfilters";
    public const string FilePath = Folder + "/subscriptions.json";

    readonly Action<string> _log;
    readonly Lock _gate = new();
    Dictionary<string, List<string>>? _accounts;

    public SubscriptionsStore(Action<string> log)
    {
        _log = log;
    }

    Dictionary<string, List<string>> LoadLocked()
    {
        if (_accounts is not null) return _accounts;
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(FilePath))
            {
                var raw = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(FilePath));
                if (raw is not null)
                {
                    foreach (var (account, ids) in raw)
                    {
                        if (string.IsNullOrWhiteSpace(account) || ids is null) continue;
                        var clean = new List<string>();
                        foreach (string id in ids)
                            if (ServerFiltersProtocol.IsValidId(id) && !clean.Contains(id, StringComparer.OrdinalIgnoreCase))
                                clean.Add(id);
                        result[account] = clean;
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            _log($"reading {FilePath} failed: {e.Message}");
        }
        _accounts = result;
        return _accounts;
    }

    void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string json = JsonSerializer.Serialize(_accounts ?? [], new JsonSerializerOptions { WriteIndented = true });
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"writing {FilePath} failed: {e.Message}");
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

    public bool Add(string account, string id)
    {
        lock (_gate)
        {
            var accounts = LoadLocked();
            if (!accounts.TryGetValue(account, out var ids))
                accounts[account] = ids = [];
            if (ids.Contains(id, StringComparer.OrdinalIgnoreCase)) return false;
            ids.Add(id);
            SaveLocked();
            return true;
        }
    }

    public bool Remove(string account, string id)
    {
        lock (_gate)
        {
            var accounts = LoadLocked();
            if (!accounts.TryGetValue(account, out var ids)) return false;
            bool removed = ids.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed) SaveLocked();
            return removed;
        }
    }
}
