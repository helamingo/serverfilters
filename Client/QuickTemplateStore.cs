using System.Text.Json;
using Loc = LocalExile.Mods.ServerFilters.Client.ServerFiltersLoc;

namespace LocalExile.Mods.ServerFilters.Client;

/// <summary>User-defined quick-rule presets stored in <c>quick_templates.json</c>.</summary>
public sealed class QuickTemplateStore
{
    public const int MaxNameLength = 40;
    public const int MaxTextLength = 4096;

    readonly string _path;
    readonly Dictionary<string, string> _templates = new(StringComparer.OrdinalIgnoreCase);

    public QuickTemplateStore(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        _path = Path.Combine(dataDirectory, "quick_templates.json");
    }

    public IReadOnlyList<string> Names =>
        [.. _templates.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase)];

    public void Load()
    {
        _templates.Clear();
        if (!File.Exists(_path)) return;
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(_path));
        if (doc.RootElement.ValueKind != JsonValueKind.Object
            || !doc.RootElement.TryGetProperty("templates", out JsonElement templates)
            || templates.ValueKind != JsonValueKind.Object)
            return;
        foreach (JsonProperty prop in templates.EnumerateObject())
        {
            string name = prop.Name.Trim();
            if (name.Length == 0 || name.Length > MaxNameLength) continue;
            if (prop.Value.ValueKind != JsonValueKind.String) continue;
            string text = (prop.Value.GetString() ?? "").Trim();
            if (text.Length == 0 || text.Length > MaxTextLength) continue;
            _templates[name] = text;
        }
    }

    public string? Get(string name) =>
        _templates.TryGetValue(name.Trim(), out string? text) ? text : null;

    public void Save(string name, string text)
    {
        name = name.Trim();
        text = text.Trim();
        if (name.Length == 0) throw new ArgumentException(Loc.T("Template name is empty."), nameof(name));
        if (name.Length > MaxNameLength)
            throw new ArgumentException(
                Loc.T("Template name is longer than {0} characters.", MaxNameLength), nameof(name));
        if (text.Length == 0) throw new ArgumentException(Loc.T("Template text is empty."), nameof(text));
        if (text.Length > MaxTextLength)
            throw new ArgumentException(
                Loc.T("Template text is longer than {0} characters.", MaxTextLength), nameof(text));
        _templates[name] = text;
        SaveFile();
    }

    public bool Delete(string name)
    {
        if (!_templates.Remove(name.Trim())) return false;
        SaveFile();
        return true;
    }

    public void Rename(string oldName, string newName)
    {
        oldName = oldName.Trim();
        newName = newName.Trim();
        if (newName.Length == 0) throw new ArgumentException(Loc.T("Template name is empty."), nameof(newName));
        if (newName.Length > MaxNameLength)
            throw new ArgumentException(
                Loc.T("Template name is longer than {0} characters.", MaxNameLength), nameof(newName));
        if (!_templates.TryGetValue(oldName, out string? text))
            throw new KeyNotFoundException(Loc.T("Template '{0}' was not found.", oldName));
        if (!string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase)
            && _templates.ContainsKey(newName))
            throw new InvalidOperationException(Loc.T("Template '{0}' already exists.", newName));
        _templates.Remove(oldName);
        _templates[newName] = text;
        SaveFile();
    }

    public string Duplicate(string name)
    {
        name = name.Trim();
        if (!_templates.TryGetValue(name, out string? text))
            throw new KeyNotFoundException(Loc.T("Template '{0}' was not found.", name));
        string candidate = name + " (copy)";
        int counter = 2;
        while (_templates.ContainsKey(candidate))
            candidate = $"{name} (copy {counter++})";
        _templates[candidate] = text;
        SaveFile();
        return candidate;
    }

    void SaveFile()
    {
        string tmp = _path + ".tmp";
        using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteStartObject("templates");
            foreach (var pair in _templates.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                writer.WriteString(pair.Key, pair.Value);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        File.Move(tmp, _path, overwrite: true);
    }
}
