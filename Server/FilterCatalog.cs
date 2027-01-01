using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LocalExile.Mods.ServerFilters;

/// <summary>One loaded filter from the server's catalog folder.</summary>
public sealed record FilterEntry(
    string Id,
    string Name,
    string Description,
    string Version,
    string FileName,
    string Sha256,
    int Size,
    string Content,
    List<string> Tags);

/// <summary>
/// Reads the server's filter catalog from <c>data/mods/serverfilters/catalog/</c> (catalog.json + *.filter).
/// The folder is under data/ so it survives mod updates; servers can drop new or changed filters there
/// without a restart.
/// </summary>
public sealed class FilterCatalog
{
    public const string Root = "data/mods/serverfilters";
    public const string CatalogDir = Root + "/catalog";
    public const string CatalogFile = CatalogDir + "/catalog.json";
    const string DefaultsPrefix = "ServerFiltersDefaults.";
    const string SampleFile = "sample.filter";

    static readonly string[] DefaultFilterFiles =
    [
        "neversink-0-soft.filter",
        "neversink-1-regular.filter",
        "neversink-2-semi-strict.filter",
        "neversink-3-strict.filter",
        "neversink-4-very-strict.filter",
        "neversink-5-uber-strict.filter",
        "neversink-6-uber-plus-strict.filter",
    ];

    static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    readonly Action<string> _log;
    readonly ConcurrentDictionary<string, CachedFile> _cache = new(StringComparer.OrdinalIgnoreCase);

    sealed record CachedFile(long Ticks, long Length, string Content, string Sha256, int Size);

    public FilterCatalog(Action<string> log)
    {
        _log = log;
    }

    sealed class CatalogShape
    {
        public List<CatalogItem>? Filters { get; set; }
    }

    sealed class CatalogItem
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Description { get; set; }
        public string? Version { get; set; }
        public string? File { get; set; }
        public List<string>? Tags { get; set; }
    }

    public static List<string> NormalizeTags(IEnumerable<string?>? tags)
    {
        var result = new List<string>();
        if (tags is null) return result;
        foreach (string? raw in tags)
        {
            string tag = (raw ?? "").Trim();
            if (tag.Length == 0 || tag.Length > 32) continue;
            if (result.Contains(tag, StringComparer.OrdinalIgnoreCase)) continue;
            result.Add(tag);
            if (result.Count >= 12) break;
        }
        return result;
    }

    /// <summary>
    /// Creates the catalog folder and seeds the bundled default filters (NeverSink 8.20.2 presets)
    /// when the server has no catalog.json yet. Existing catalogs are never overwritten.
    /// </summary>
    public void EnsureDefaults()
    {
        try
        {
            Directory.CreateDirectory(CatalogDir);
            if (File.Exists(CatalogFile)) return;

            byte[]? catalog = ReadDefault("catalog.json");
            if (catalog is null || catalog.Length == 0)
            {
                File.WriteAllText(CatalogFile, DefaultCatalogJson, new UTF8Encoding(false));
                string sample = Path.Combine(CatalogDir, SampleFile);
                if (!File.Exists(sample))
                    File.WriteAllText(sample, DefaultFilterText, new UTF8Encoding(false));
                return;
            }

            foreach (string file in DefaultFilterFiles)
            {
                byte[]? content = ReadDefault(file);
                if (content is null || content.Length == 0) continue;
                File.WriteAllBytes(Path.Combine(CatalogDir, file), content);
            }
            File.WriteAllBytes(CatalogFile, catalog);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"creating default catalog failed: {e.Message}");
        }
    }

    static byte[]? ReadDefault(string fileName)
    {
        using Stream? stream = typeof(FilterCatalog).Assembly
            .GetManifestResourceStream(DefaultsPrefix + fileName);
        if (stream is null) return null;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    /// <summary>Loads all valid catalog entries; invalid entries and missing files are logged and skipped.</summary>
    public List<FilterEntry> LoadAll()
    {
        var result = new List<FilterEntry>();
        CatalogShape? shape;
        try
        {
            if (!File.Exists(CatalogFile)) return result;
            shape = JsonSerializer.Deserialize<CatalogShape>(File.ReadAllText(CatalogFile), JsonOptions);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            _log($"reading {CatalogFile} failed: {e.Message}");
            return result;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (CatalogItem? item in shape?.Filters ?? [])
        {
            if (item is null) continue;
            string id = (item.Id ?? "").Trim();
            if (!ServerFiltersProtocol.IsValidId(id))
            {
                _log($"catalog: invalid filter id '{id}'");
                continue;
            }
            if (!seen.Add(id))
            {
                _log($"catalog: duplicate filter id '{id}'");
                continue;
            }

            string file = string.IsNullOrWhiteSpace(item.File) ? id + ".filter" : item.File.Trim();
            if (file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || file.Contains("..", StringComparison.Ordinal)
                || file.IndexOfAny(['/', '\\']) >= 0 || file.Any(char.IsControl)
                || Path.IsPathRooted(file) || file != Path.GetFileName(file))
            {
                _log($"catalog: invalid file name '{file}' for '{id}'");
                continue;
            }

            string path = Path.Combine(CatalogDir, file);
            seenPaths.Add(path);
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                {
                    _cache.TryRemove(path, out _);
                    _log($"catalog: filter file missing for '{id}': {path}");
                    continue;
                }
                if (info.Length > ServerFiltersProtocol.MaxFilterBytes + 4L)
                {
                    _cache.TryRemove(path, out _);
                    _log($"catalog: filter '{id}' is too large ({info.Length} bytes)");
                    continue;
                }
                long ticks = info.LastWriteTimeUtc.Ticks;
                long length = info.Length;
                if (!_cache.TryGetValue(path, out CachedFile? cached)
                    || cached.Ticks != ticks
                    || cached.Length != length)
                {
                    string content = File.ReadAllText(path, Encoding.UTF8).TrimStart('\uFEFF');
                    byte[] bytes = Encoding.UTF8.GetBytes(content);
                    if (bytes.Length > ServerFiltersProtocol.MaxFilterBytes)
                    {
                        _cache.TryRemove(path, out _);
                        _log($"catalog: filter '{id}' is too large ({bytes.Length} bytes)");
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(content))
                    {
                        _cache.TryRemove(path, out _);
                        _log($"catalog: filter '{id}' is empty");
                        continue;
                    }
                    cached = new CachedFile(
                        ticks,
                        length,
                        content,
                        Convert.ToHexStringLower(SHA256.HashData(bytes)),
                        bytes.Length);
                    _cache[path] = cached;
                }
                string name = string.IsNullOrWhiteSpace(item.Name) ? id : item.Name!.Trim();
                string version = string.IsNullOrWhiteSpace(item.Version) ? "1" : item.Version!.Trim();
                result.Add(new FilterEntry(
                    id, name, item.Description?.Trim() ?? "", version, file,
                    cached.Sha256, cached.Size, cached.Content, NormalizeTags(item.Tags)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _cache.TryRemove(path, out _);
                _log($"catalog: reading filter '{id}' failed: {e.Message}");
            }
        }
        foreach (string cachedPath in _cache.Keys)
            if (!seenPaths.Contains(cachedPath)) _cache.TryRemove(cachedPath, out _);
        return result;
    }

    /// <summary>Counts top-level Show/Hide/Minimal rule actions (comments ignored).</summary>
    public static int CountRules(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return 0;
        int count = 0;
        foreach (string raw in content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = raw.TrimStart();
            if (line.Length == 0 || line[0] == '#') continue;
            int end = 0;
            while (end < line.Length && !char.IsWhiteSpace(line[end])) end++;
            string word = line[..end];
            if (word.Equals("Show", StringComparison.OrdinalIgnoreCase)
                || word.Equals("Hide", StringComparison.OrdinalIgnoreCase)
                || word.Equals("Minimal", StringComparison.OrdinalIgnoreCase))
                count++;
        }
        return count;
    }

    /// <summary>Finds a filter by id or display name (case-insensitive).</summary>
    public FilterEntry? Find(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        string q = query.Trim();
        List<FilterEntry> entries = LoadAll();
        return entries.FirstOrDefault(e => string.Equals(e.Id, q, StringComparison.OrdinalIgnoreCase))
            ?? entries.FirstOrDefault(e => string.Equals(e.Name, q, StringComparison.OrdinalIgnoreCase));
    }

    const string DefaultCatalogJson = """
{
  "filters": [
    {
      "id": "sample",
      "name": "Sample Server Filter",
      "description": "Sample filter created automatically. Replace it with your server's filters.",
      "version": "1",
      "file": "sample.filter"
    }
  ]
}
""";

    const string DefaultFilterText = """
# LocalExile Server Filters sample filter.
# Server owners: edit or add filters in data/mods/serverfilters/catalog/ (catalog.json + .filter files).
Show
    SetFontSize 36
    SetTextColor 255 255 255 255
    SetBorderColor 120 120 120 255
    SetBackgroundColor 0 0 0 210
""";
}
