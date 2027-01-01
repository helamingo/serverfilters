using System.Text;
using System.Text.Json;

namespace LocalExile.Mods.ServerFilters;

/// <summary>
/// Per-account customization payloads stored in <c>data/mods/serverfilters/customizations.json</c>:
/// <c>{ "account": "{ ...customizations export JSON... }" }</c>.
/// </summary>
public sealed class CustomizationsStore
{
    public const string FilePath = FilterCatalog.Root + "/customizations.json";

    readonly Action<string> _log;
    readonly string _root;
    readonly string _path;
    readonly Lock _gate = new();
    Dictionary<string, string>? _accounts;
    bool _loadFailed;

    public CustomizationsStore(Action<string> log, string? root = null)
    {
        _log = log;
        _root = string.IsNullOrWhiteSpace(root) ? FilterCatalog.Root : root;
        _path = _root + "/customizations.json";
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

    public static bool IsValidPayload(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        if (Encoding.UTF8.GetByteCount(json) > ServerFiltersProtocol.MaxCustomizationsBytes) return false;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("filters", out JsonElement filters)
                && filters.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    Dictionary<string, string> LoadLocked()
    {
        if (_accounts is not null) return _accounts;
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _loadFailed = false;
        try
        {
            if (File.Exists(_path))
            {
                string text = File.ReadAllText(_path);
                Dictionary<string, string>? raw;
                try
                {
                    raw = JsonSerializer.Deserialize<Dictionary<string, string>>(text);
                }
                catch (JsonException e)
                {
                    PreserveCorruptFile();
                    _log($"reading {_path} failed: {e.Message}");
                    _loadFailed = true;
                    raw = null;
                }
                if (raw is not null)
                {
                    foreach (var (account, json) in raw)
                    {
                        if (string.IsNullOrWhiteSpace(account) || !IsValidPayload(json)) continue;
                        result[account] = json;
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"reading {_path} failed: {e.Message}");
            _loadFailed = true;
        }
        _accounts = result;
        return _accounts;
    }

    void PreserveCorruptFile()
    {
        try
        {
            string backup = $"{_path}.corrupt-{DateTime.UtcNow.Ticks}";
            File.Copy(_path, backup, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"backing up unreadable {_path} failed: {e.Message}");
        }
    }

    bool SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(_root);
            string json = JsonSerializer.Serialize(_accounts ?? [],
                new JsonSerializerOptions { WriteIndented = true });
            string tmp = _path + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, _path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"writing {_path} failed: {e.Message}");
            return false;
        }
    }

    public string? Get(string account)
    {
        lock (_gate)
        {
            var accounts = LoadLocked();
            return accounts.TryGetValue(account, out string? json) ? json : null;
        }
    }

    public enum RemoveResult { Removed, Missing, Failed }

    public RemoveResult Remove(string account)
    {
        lock (_gate)
        {
            var accounts = LoadLocked();
            if (_loadFailed) return RemoveResult.Failed;
            if (!accounts.TryGetValue(account, out string? previous)) return RemoveResult.Missing;
            accounts.Remove(account);
            if (SaveLocked()) return RemoveResult.Removed;
            accounts[account] = previous;
            return RemoveResult.Failed;
        }
    }

    public bool Set(string account, string json)
    {
        if (string.IsNullOrWhiteSpace(account) || !IsValidPayload(json)) return false;
        lock (_gate)
        {
            var accounts = LoadLocked();
            if (_loadFailed) return false;
            accounts.TryGetValue(account, out string? previous);
            accounts[account] = json;
            if (SaveLocked()) return true;
            if (previous is null) accounts.Remove(account);
            else accounts[account] = previous;
            return false;
        }
    }
}
