using System.Text;
using System.Text.Json;

namespace LocalExile.Mods.ServerFilters.Client;

/// <summary>One filter file installed/managed by the client half.</summary>
public sealed class LocalFilterState
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string FileName { get; set; } = "";
    public string UpdatedUtc { get; set; } = "";
}

/// <summary>Local manifest <c>filters.json</c> in the mod's LECE data directory.</summary>
public sealed class LocalFilterStateStore
{
    readonly string _path;

    public Dictionary<string, LocalFilterState> Items { get; } = new(StringComparer.OrdinalIgnoreCase);

    public LocalFilterStateStore(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        _path = Path.Combine(dataDirectory, "filters.json");
    }

    public void Load()
    {
        if (!File.Exists(_path))
        {
            Items.Clear();
            return;
        }
        var loaded = new Dictionary<string, LocalFilterState>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(_path));
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("filters", out JsonElement filters)
                && filters.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty prop in filters.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                    string id = prop.Name;
                    if (!ServerFiltersProtocol.IsValidId(id)) continue;
                    JsonElement v = prop.Value;
                    var item = new LocalFilterState
                    {
                        Id = id,
                        Name = Str(v, "name"),
                        Version = Str(v, "version"),
                        Sha256 = Str(v, "sha256"),
                        FileName = Str(v, "file"),
                        UpdatedUtc = Str(v, "updatedUtc"),
                    };
                    if (!IsValidFileName(item.FileName)) continue;
                    loaded[id] = item;
                }
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException)
        {
            PreserveCorruptFile();
            throw;
        }
        Items.Clear();
        foreach (var pair in loaded) Items[pair.Key] = pair.Value;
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

    public void Save()
    {
        string tmp = _path + ".tmp";
        using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteStartObject("filters");
            foreach (var item in Items.Values.OrderBy(i => i.Id, StringComparer.OrdinalIgnoreCase))
            {
                writer.WriteStartObject(item.Id);
                writer.WriteString("name", item.Name);
                writer.WriteString("version", item.Version);
                writer.WriteString("sha256", item.Sha256);
                writer.WriteString("file", item.FileName);
                writer.WriteString("updatedUtc", item.UpdatedUtc);
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        File.Move(tmp, _path, overwrite: true);
    }

    static bool IsValidFileName(string name)
    {
        if (name.Length == 0 || name.Length > 255) return false;
        if (!name.StartsWith(ServerFiltersProtocol.FilterFilePrefix, StringComparison.OrdinalIgnoreCase)
            || !name.EndsWith(".filter", StringComparison.OrdinalIgnoreCase))
            return false;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        if (name.IndexOfAny(['/', '\\', ':']) >= 0 || name.Any(char.IsControl)) return false;
        return string.Equals(name, Path.GetFileName(name), StringComparison.Ordinal);
    }

    static string Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
}
