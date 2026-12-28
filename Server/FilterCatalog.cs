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
    string Content);

/// <summary>
/// Reads the server's filter catalog from <c>data/mods/serverfilters/catalog/</c> (catalog.json + *.filter).
/// The folder is under data/ so it survives mod updates; servers can drop new or changed filters there without a restart.
/// </summary>
public sealed class FilterCatalog
{
    public const string Root = "data/mods/serverfilters";
    public const string CatalogDir = Root + "/catalog";
    public const string CatalogFile = CatalogDir + "/catalog.json";
    const string SampleFile = "sample.filter";

    static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    readonly Action<string> _log;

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
    }

    /// <summary>Creates the catalog folder and a small valid sample filter if it does not exist yet.</summary>
    public void EnsureDefaults()
    {
        try
        {
            Directory.CreateDirectory(CatalogDir);
            if (!File.Exists(CatalogFile))
                File.WriteAllText(CatalogFile, DefaultCatalogJson, new UTF8Encoding(false));
            string sample = Path.Combine(CatalogDir, SampleFile);
            if (!File.Exists(sample))
                File.WriteAllText(sample, DefaultFilterText, new UTF8Encoding(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"creating default catalog failed: {e.Message}");
        }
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
                || Path.IsPathRooted(file) || file != Path.GetFileName(file))
            {
                _log($"catalog: invalid file name '{file}' for '{id}'");
                continue;
            }

            string path = Path.Combine(CatalogDir, file);
            try
            {
                if (!File.Exists(path))
                {
                    _log($"catalog: filter file missing for '{id}': {path}");
                    continue;
                }
                string content = File.ReadAllText(path, Encoding.UTF8).TrimStart('\uFEFF');
                byte[] bytes = Encoding.UTF8.GetBytes(content);
                if (bytes.Length > ServerFiltersProtocol.MaxFilterBytes)
                {
                    _log($"catalog: filter '{id}' is too large ({bytes.Length} bytes)");
                    continue;
                }
                if (string.IsNullOrWhiteSpace(content))
                {
                    _log($"catalog: filter '{id}' is empty");
                    continue;
                }
                string sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
                string name = string.IsNullOrWhiteSpace(item.Name) ? id : item.Name!.Trim();
                string version = string.IsNullOrWhiteSpace(item.Version) ? "1" : item.Version!.Trim();
                result.Add(new FilterEntry(id, name, item.Description?.Trim() ?? "", version, file, sha, bytes.Length, content));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _log($"catalog: reading filter '{id}' failed: {e.Message}");
            }
        }
        return result;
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
