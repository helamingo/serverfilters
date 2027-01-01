using System.Text.Json;
using Loc = LocalExile.Mods.ServerFilters.Client.ServerFiltersLoc;

namespace LocalExile.Mods.ServerFilters.Client;

/// <summary>Named snapshots of all local customizations, stored in <c>customizations.profiles.json</c>.</summary>
public sealed class RuleProfileStore
{
    readonly string _path;
    readonly Dictionary<string, Dictionary<string, FilterCustomization>> _profiles =
        new(StringComparer.OrdinalIgnoreCase);

    public RuleProfileStore(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        _path = Path.Combine(dataDirectory, "customizations.profiles.json");
    }

    public IReadOnlyList<string> Names =>
        [.. _profiles.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase)];

    public void Load()
    {
        _profiles.Clear();
        if (!File.Exists(_path)) return;
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(_path));
        if (doc.RootElement.ValueKind != JsonValueKind.Object
            || !doc.RootElement.TryGetProperty("profiles", out JsonElement profiles)
            || profiles.ValueKind != JsonValueKind.Object)
            return;
        foreach (JsonProperty prop in profiles.EnumerateObject())
        {
            string name = prop.Name.Trim();
            if (name.Length == 0 || prop.Value.ValueKind != JsonValueKind.Object) continue;
            if (!prop.Value.TryGetProperty("filters", out JsonElement filters)
                || filters.ValueKind != JsonValueKind.Object)
                continue;
            _profiles[name] = CustomizationStore.ParseFilters(filters);
        }
    }

    public void SaveProfile(string name, IEnumerable<KeyValuePair<string, FilterCustomization>> items)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException(Loc.T("Profile name is empty."), nameof(name));
        _profiles[name] = CloneItems(items);
        Save();
    }

    public bool Delete(string name)
    {
        if (!_profiles.Remove(name.Trim())) return false;
        Save();
        return true;
    }

    public void Rename(string oldName, string newName)
    {
        oldName = oldName.Trim();
        newName = newName.Trim();
        if (newName.Length == 0) throw new ArgumentException(Loc.T("Profile name is empty."), nameof(newName));
        if (!_profiles.TryGetValue(oldName, out Dictionary<string, FilterCustomization>? items))
            throw new KeyNotFoundException(Loc.T("Profile '{0}' was not found.", oldName));
        if (!string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase)
            && _profiles.ContainsKey(newName))
            throw new InvalidOperationException(Loc.T("Profile '{0}' already exists.", newName));
        _profiles.Remove(oldName);
        _profiles[newName] = items;
        Save();
    }

    public string Duplicate(string name)
    {
        name = name.Trim();
        if (!_profiles.TryGetValue(name, out Dictionary<string, FilterCustomization>? items))
            throw new KeyNotFoundException(Loc.T("Profile '{0}' was not found.", name));
        string candidate = name + " (copy)";
        int counter = 2;
        while (_profiles.ContainsKey(candidate))
            candidate = $"{name} (copy {counter++})";
        _profiles[candidate] = CloneItems(items);
        Save();
        return candidate;
    }

    public void ApplyTo(string name, CustomizationStore target)
    {
        string key = name.Trim();
        if (!_profiles.TryGetValue(key, out Dictionary<string, FilterCustomization>? items))
            throw new KeyNotFoundException(Loc.T("Profile '{0}' was not found.", key));
        target.Items.Clear();
        foreach (var pair in CloneItems(items)) target.Items[pair.Key] = pair.Value;
    }

    static Dictionary<string, FilterCustomization> CloneItems(
        IEnumerable<KeyValuePair<string, FilterCustomization>> items)
    {
        var clone = new Dictionary<string, FilterCustomization>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in items)
        {
            if (!ServerFiltersProtocol.IsValidId(pair.Key)) continue;
            var copy = new FilterCustomization();
            foreach (UserFilterRule rule in pair.Value.Rules)
            {
                if (rule.Text.Length == 0) continue;
                copy.Rules.Add(new UserFilterRule { Text = rule.Text, Enabled = rule.Enabled });
            }
            if (copy.Rules.Count > 0) clone[pair.Key] = copy;
        }
        return clone;
    }

    void Save()
    {
        string tmp = _path + ".tmp";
        using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteStartObject("profiles");
            foreach (var pair in _profiles.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                writer.WriteStartObject(pair.Key);
                CustomizationStore.WriteFilters(writer, pair.Value);
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        File.Move(tmp, _path, overwrite: true);
    }
}
