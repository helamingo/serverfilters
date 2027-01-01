using System.Text.Json;

namespace LocalExile.Mods.ServerFilters;

/// <summary>
/// Shared quick-rule presets read from <c>data/mods/serverfilters/presets.json</c>:
/// <c>{ "presets": [ { "name": "...", "rule": "Show\n ..." } ] }</c>.
/// </summary>
public sealed class PresetCatalog
{
    public const int MaxPresets = 100;
    public const int MaxNameLength = 80;
    public const int MaxRuleLength = 8192;

    static readonly JsonDocumentOptions JsonOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    readonly Action<string> _log;
    readonly string _path;

    public PresetCatalog(Action<string> log, string? root = null)
    {
        _log = log;
        string directory = string.IsNullOrWhiteSpace(root) ? FilterCatalog.Root : root;
        _path = directory + "/presets.json";
    }

    public List<QuickPreset> LoadAll()
    {
        var result = new List<QuickPreset>();
        if (!File.Exists(_path)) return result;
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(File.ReadAllText(_path), JsonOptions);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            _log($"reading {_path} failed: {e.Message}");
            return result;
        }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("presets", out JsonElement presets)
                || presets.ValueKind != JsonValueKind.Array)
                return result;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonElement item in presets.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                string name = StringProperty(item, "name").Trim();
                string rule = StringProperty(item, "rule").Trim();
                if (name.Length == 0 || name.Length > MaxNameLength) continue;
                if (rule.Length == 0 || rule.Length > MaxRuleLength) continue;
                if (!seen.Add(name)) continue;
                result.Add(new QuickPreset(name, rule));
                if (result.Count >= MaxPresets) break;
            }
        }
        return result;
    }

    static string StringProperty(JsonElement item, string name) =>
        item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
}
