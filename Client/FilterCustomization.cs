using System.Text;
using System.Text.Json;

namespace LocalExile.Mods.ServerFilters.Client;

/// <summary>One user-authored filter rule or snippet applied on top of a server filter.</summary>
public sealed class UserFilterRule
{
    public string Text { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

/// <summary>Per-filter user customization kept locally; re-applied after every server update.</summary>
public sealed class FilterCustomization
{
    public List<UserFilterRule> Rules { get; } = [];
}

/// <summary>
/// Local customizations in <c>customizations.json</c> inside the mod data directory. Kept separately from the
/// downloaded server filter content so updates never overwrite the player's rules.
/// </summary>
public sealed class CustomizationStore
{
    readonly string _path;

    public Dictionary<string, FilterCustomization> Items { get; } = new(StringComparer.OrdinalIgnoreCase);

    public CustomizationStore(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        _path = Path.Combine(dataDirectory, "customizations.json");
    }

    public void Load()
    {
        if (!File.Exists(_path))
        {
            Items.Clear();
            return;
        }
        Dictionary<string, FilterCustomization> loaded;
        try
        {
            loaded = ParseJson(File.ReadAllText(_path));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException)
        {
            PreserveCorruptFile();
            throw;
        }
        Items.Clear();
        foreach (var pair in loaded) Items[pair.Key] = pair.Value;
    }

    internal static Dictionary<string, FilterCustomization> ParseJson(string json)
    {
        var loaded = new Dictionary<string, FilterCustomization>(StringComparer.OrdinalIgnoreCase);
        using JsonDocument doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind == JsonValueKind.Object
            && doc.RootElement.TryGetProperty("filters", out JsonElement filters)
            && filters.ValueKind == JsonValueKind.Object)
            return ParseFilters(filters);
        return loaded;
    }

    internal static Dictionary<string, FilterCustomization> ParseFilters(JsonElement filters)
    {
        var loaded = new Dictionary<string, FilterCustomization>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty prop in filters.EnumerateObject())
        {
            if (!ServerFiltersProtocol.IsValidId(prop.Name)
                || prop.Value.ValueKind != JsonValueKind.Object)
                continue;
            if (!prop.Value.TryGetProperty("rules", out JsonElement rules)
                || rules.ValueKind != JsonValueKind.Array)
                continue;
            var custom = new FilterCustomization();
            foreach (JsonElement item in rules.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                string text = item.TryGetProperty("text", out JsonElement t)
                    && t.ValueKind == JsonValueKind.String
                    ? t.GetString() ?? ""
                    : "";
                bool enabled = !item.TryGetProperty("enabled", out JsonElement e)
                    || e.ValueKind != JsonValueKind.False;
                if (text.Length > 0)
                    custom.Rules.Add(new UserFilterRule { Text = text, Enabled = enabled });
            }
            if (custom.Rules.Count > 0) loaded[prop.Name] = custom;
        }
        return loaded;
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
            // Best-effort backup; the caller logs the original parse error.
        }
    }

    public void Save() => WriteFile(_path);

    /// <summary>Serializes all customizations as pretty JSON (file/clipboard/server sync).</summary>
    public string ExportJson()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            WriteFilters(writer, Items);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Writes the current rules to an arbitrary JSON file (backup/share).</summary>
    public void ExportTo(string path) => WriteFile(path);

    /// <summary>Merges filters from JSON text: imported filter ids replace their local rules.</summary>
    public int ImportJson(string json)
    {
        Dictionary<string, FilterCustomization> loaded = ParseJson(json);
        int rules = 0;
        foreach (var pair in loaded)
        {
            Items[pair.Key] = pair.Value;
            rules += pair.Value.Rules.Count;
        }
        return rules;
    }

    /// <summary>Merges filters from a JSON export: imported filter ids replace their local rules.</summary>
    public int ImportFrom(string path) => ImportJson(File.ReadAllText(path));

    void WriteFile(string path)
    {
        string json = ExportJson();
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, json, new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }

    internal static void WriteFilters(Utf8JsonWriter writer,
        IEnumerable<KeyValuePair<string, FilterCustomization>> items)
    {
        writer.WriteStartObject("filters");
        foreach (var pair in items.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (pair.Value.Rules.Count == 0) continue;
            writer.WriteStartObject(pair.Key);
            writer.WriteStartArray("rules");
            foreach (UserFilterRule rule in pair.Value.Rules)
            {
                writer.WriteStartObject();
                writer.WriteString("text", rule.Text);
                writer.WriteBoolean("enabled", rule.Enabled);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        writer.WriteEndObject();
    }

    public FilterCustomization? Get(string filterId) =>
        Items.TryGetValue(filterId, out FilterCustomization? value) ? value : null;

    public FilterCustomization GetOrCreate(string filterId)
    {
        if (!Items.TryGetValue(filterId, out FilterCustomization? value))
            Items[filterId] = value = new FilterCustomization();
        return value;
    }

    /// <summary>
    /// Applies enabled user rules before the server filter's content (first match wins in PoE filters).
    /// </summary>
    public string Render(string filterId, string serverContent)
    {
        FilterCustomization? custom = Get(filterId);
        if (custom is null) return serverContent;
        List<UserFilterRule> active = custom.Rules.Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.Text)).ToList();
        if (active.Count == 0) return serverContent;
        var sb = new StringBuilder();
        sb.AppendLine("# >>> LocalExile Server Filters: user rules >>>");
        foreach (UserFilterRule rule in active)
        {
            sb.AppendLine(rule.Text.TrimEnd());
            sb.AppendLine();
        }
        sb.AppendLine("# <<< LocalExile Server Filters: user rules <<<");
        sb.AppendLine();
        sb.Append(serverContent);
        return sb.ToString();
    }
}
