using System.Text.Json;

namespace LocalExile.Mods.ServerFilters.Client;

/// <summary>Per-player client UI preferences stored in <c>client-settings.json</c>.</summary>
public sealed class ClientSettingsStore
{
    public const string FileName = "client-settings.json";

    readonly string _path;

    public ClientSettingsStore(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        _path = Path.Combine(dataDirectory, FileName);
    }

    /// <summary>UI language preference: <c>auto</c>, <c>en</c>, <c>ru</c> or <c>zh</c>.</summary>
    public string Language { get; set; } = "auto";

    public void Load()
    {
        Language = "auto";
        if (!File.Exists(_path)) return;
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(_path));
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
        if (doc.RootElement.TryGetProperty("language", out JsonElement language)
            && language.ValueKind == JsonValueKind.String)
            Language = ServerFiltersLoc.NormalizePreferenceTag(language.GetString());
    }

    public void Save()
    {
        string tmp = _path + ".tmp";
        using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("language", ServerFiltersLoc.NormalizePreferenceTag(Language));
            writer.WriteEndObject();
        }
        File.Move(tmp, _path, overwrite: true);
    }
}
