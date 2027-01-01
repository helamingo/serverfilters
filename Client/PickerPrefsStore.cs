using System.Text.Json;

namespace LocalExile.Mods.ServerFilters.Client;

/// <summary>Recent/favourite explicit-mod picker groups stored in <c>picker_prefs.json</c>.</summary>
public sealed class PickerPrefsStore
{
    public const int MaxRecent = 8;
    public const int MaxRecentBases = 8;

    readonly string _path;

    public PickerPrefsStore(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        _path = Path.Combine(dataDirectory, "picker_prefs.json");
    }

    public List<int> RecentGroups { get; } = [];
    public List<int> FavoriteGroups { get; } = [];
    public List<string> RecentBases { get; } = [];

    static bool ValidGroup(int group) => group >= 0 && group <= ExplicitModTable.MaxGroup;

    public void Load()
    {
        RecentGroups.Clear();
        FavoriteGroups.Clear();
        RecentBases.Clear();
        if (!File.Exists(_path)) return;
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(_path));
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
        ReadGroups(doc.RootElement, "recent", RecentGroups, MaxRecent);
        ReadGroups(doc.RootElement, "favorites", FavoriteGroups, int.MaxValue);
        ReadBases(doc.RootElement, "recentBases", RecentBases, MaxRecentBases);
    }

    void ReadBases(JsonElement root, string property, List<string> target, int limit)
    {
        if (!root.TryGetProperty(property, out JsonElement array) || array.ValueKind != JsonValueKind.Array)
            return;
        foreach (JsonElement item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) continue;
            string name = (item.GetString() ?? "").Trim();
            if (name.Length == 0 || name.Length > 80
                || target.Contains(name, StringComparer.OrdinalIgnoreCase))
                continue;
            target.Add(name);
            if (target.Count >= limit) break;
        }
    }

    void ReadGroups(JsonElement root, string property, List<int> target, int limit)
    {
        if (!root.TryGetProperty(property, out JsonElement array) || array.ValueKind != JsonValueKind.Array)
            return;
        foreach (JsonElement item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out int group)
                || !ValidGroup(group) || target.Contains(group))
                continue;
            target.Add(group);
            if (target.Count >= limit) break;
        }
    }

    public void RecordRecent(int group)
    {
        if (!ValidGroup(group)) return;
        RecentGroups.Remove(group);
        RecentGroups.Insert(0, group);
        if (RecentGroups.Count > MaxRecent) RecentGroups.RemoveRange(MaxRecent, RecentGroups.Count - MaxRecent);
        Save();
    }

    public void RecordRecentBase(string? name)
    {
        string trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0 || trimmed.Length > 80) return;
        RecentBases.RemoveAll(b => string.Equals(b, trimmed, StringComparison.OrdinalIgnoreCase));
        RecentBases.Insert(0, trimmed);
        if (RecentBases.Count > MaxRecentBases)
            RecentBases.RemoveRange(MaxRecentBases, RecentBases.Count - MaxRecentBases);
        Save();
    }

    public bool ToggleFavorite(int group)
    {
        if (!ValidGroup(group)) return false;
        if (FavoriteGroups.Remove(group))
        {
            Save();
            return false;
        }
        FavoriteGroups.Add(group);
        Save();
        return true;
    }

    public bool IsFavorite(int group) => FavoriteGroups.Contains(group);

    void Save()
    {
        string tmp = _path + ".tmp";
        using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteStartArray("recent");
            foreach (int group in RecentGroups) writer.WriteNumberValue(group);
            writer.WriteEndArray();
            writer.WriteStartArray("favorites");
            foreach (int group in FavoriteGroups) writer.WriteNumberValue(group);
            writer.WriteEndArray();
            writer.WriteStartArray("recentBases");
            foreach (string name in RecentBases) writer.WriteStringValue(name);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        File.Move(tmp, _path, overwrite: true);
    }
}
