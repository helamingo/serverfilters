using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LocalExile.Mods.ServerFilters;

/// <summary>Result of inspecting a filter file dropped into the imports folder.</summary>
public sealed record FilterImportPreview(
    string FileName,
    string SuggestedId,
    int Size,
    string Sha256,
    int ShowCount,
    int HideCount,
    int MinimalCount,
    List<string> Warnings,
    List<string> Errors,
    string Content)
{
    public bool Valid => Errors.Count == 0;
    public int RuleCount => ShowCount + HideCount + MinimalCount;
}

public sealed record CatalogOperationResult(bool Ok, string Message, FilterEntry? Entry = null,
    FilterImportPreview? Preview = null);

/// <summary>
/// Catalog management for server owners: preview/import a filter file from
/// <c>data/mods/serverfilters/imports/</c>, update metadata, reorder or remove custom filters.
/// Bundled NeverSink defaults stay pinned and cannot be overwritten or removed.
/// </summary>
public sealed class CatalogAdmin
{
    static readonly HashSet<string> BundledDefaultIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "neversink-0-soft", "neversink-1-regular", "neversink-2-semi-strict",
        "neversink-3-strict", "neversink-4-very-strict", "neversink-5-uber-strict",
        "neversink-6-uber-plus-strict", "sample",
    };

    public static readonly string[] KnownConditions =
    [
        "AreaLevel", "ItemLevel", "DropLevel", "Quality", "Rarity", "Class", "BaseType", "LinkedSockets",
        "SocketGroup", "Sockets", "Height", "Width", "HasExplicitMod", "HasImplicitMod", "AnyEnchantment",
        "HasEnchantment", "EnchantmentPassiveNode", "EnchantmentPassiveNum", "StackSize", "GemLevel",
        "AlternateQuality", "Replica", "Identified", "Corrupted", "CorruptedMods", "Mirrored", "ElderItem",
        "ShaperItem", "HasInfluence", "FracturedItem", "SynthesisedItem", "ShapedMap", "ElderMap",
        "BlightedMap", "UberBlightedMap", "MapTier", "HasSearingExarchImplicit", "HasEaterOfWorldsImplicit",
        "ArchnemesisMod", "Scourged", "TransfiguredGem", "HasCruciblePassiveTree", "BaseDefencePercentile",
        "BaseArmour", "BaseEnergyShield", "BaseEvasion", "BaseWard", "ZanaMemory", "MemoryStrands", "Imbued",
        "Foulborn", "Vestigial", "UnidentifiedItemTier", "Exceptional", "MirageMap", "TwiceCorrupted",
        "IsVaalUnique", "HasVaalUniqueMod", "AlwaysShow",
    ];

    static readonly HashSet<string> StyleKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SetFontSize", "SetTextColor", "SetBorderColor", "SetBackgroundColor", "MinimapIcon",
        "PlayEffect", "PlayAlertSound", "PlayAlertSoundPositional", "DisableDropSound",
        "EnableDropSound", "DisableDropSoundIfAlertSound", "EnableDropSoundIfAlertSound",
        "CustomAlertSound", "CustomAlertSoundOptional",
    };

    static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    readonly Action<string> _log;
    readonly string _root;
    readonly string _catalogDir;
    readonly string _catalogFile;
    readonly string _importsDir;
    readonly object _gate = new();

    public CatalogAdmin(Action<string> log, string? root = null)
    {
        _log = log;
        _root = string.IsNullOrWhiteSpace(root) ? FilterCatalog.Root : root.TrimEnd('/', '\\');
        _catalogDir = _root + "/catalog";
        _catalogFile = _catalogDir + "/catalog.json";
        _importsDir = _root + "/imports";
    }

    public string ImportsFolder => _importsDir;

    public static bool IsBundledDefault(string id) => BundledDefaultIds.Contains(id);

    /// <summary>
    /// Whether an account may use the catalog management commands. The allow-list comes from the mod setting
    /// <c>catalogAdminAccounts</c>; an empty list denies everyone (the safe default).
    /// </summary>
    public static bool IsCatalogAdmin(string? account, IEnumerable<string>? allowedAccounts)
    {
        if (string.IsNullOrWhiteSpace(account) || allowedAccounts is null) return false;
        string name = account.Trim();
        foreach (string candidate in allowedAccounts)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            if (string.Equals(candidate.Trim(), name, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public static string SanitizeId(string fileName)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName).Trim().ToLowerInvariant();
        var sb = new StringBuilder();
        bool separate = false;
        foreach (char c in stem)
        {
            if (char.IsAsciiLetterOrDigit(c) || c is '_' or '-')
            {
                if (separate && sb.Length > 0) sb.Append('-');
                separate = false;
                sb.Append(c);
            }
            else
            {
                separate = true;
            }
        }
        string id = sb.ToString().Trim('-', '.');
        if (id.Length > 64) id = id[..64].Trim('-', '.');
        if (id.Length == 0 || !ServerFiltersProtocol.IsValidId(id)) return "imported-filter";
        return id;
    }

    public static string? ValidateFileName(string? fileName)
    {
        string name = (fileName ?? "").Trim();
        if (name.Length == 0) return "Filter file name is empty.";
        if (name != Path.GetFileName(name) || name.Contains("..", StringComparison.Ordinal)
            || name.IndexOfAny(['/', '\\']) >= 0 || name.Any(char.IsControl))
            return "Use a plain file name placed in the imports folder.";
        if (!name.EndsWith(".filter", StringComparison.OrdinalIgnoreCase))
            return "Filter file must have the .filter extension.";
        return null;
    }

    public FilterImportPreview Preview(string fileName, string? contentOverride = null)
    {
        string? nameError = ValidateFileName(fileName);
        var warnings = new List<string>();
        var errors = new List<string>();
        string content = contentOverride ?? "";
        if (nameError is not null)
        {
            errors.Add(nameError);
            return new FilterImportPreview(fileName ?? "", SanitizeId(fileName ?? ""), 0, "", 0, 0, 0,
                warnings, errors, "");
        }
        if (contentOverride is null)
        {
            string path = Path.Combine(_importsDir, fileName);
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                {
                    errors.Add($"File '{fileName}' was not found in {_importsDir}.");
                    return new FilterImportPreview(fileName, SanitizeId(fileName), 0, "", 0, 0, 0,
                        warnings, errors, "");
                }
                if (info.Length > ServerFiltersProtocol.MaxFilterBytes + 4L)
                {
                    errors.Add($"Filter is too large ({info.Length} bytes; maximum {ServerFiltersProtocol.MaxFilterBytes}).");
                    return new FilterImportPreview(fileName, SanitizeId(fileName), (int)Math.Min(info.Length, int.MaxValue),
                        "", 0, 0, 0, warnings, errors, "");
                }
                content = File.ReadAllText(path, Encoding.UTF8).TrimStart('\uFEFF');
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                errors.Add($"Could not read '{fileName}': {e.Message}");
                return new FilterImportPreview(fileName, SanitizeId(fileName), 0, "", 0, 0, 0,
                    warnings, errors, "");
            }
        }
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        string sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (bytes.Length > ServerFiltersProtocol.MaxFilterBytes)
            errors.Add($"Filter is too large ({bytes.Length} bytes; maximum {ServerFiltersProtocol.MaxFilterBytes}).");
        if (string.IsNullOrWhiteSpace(content)) errors.Add("Filter is empty.");

        int show = 0, hide = 0, minimal = 0;
        bool sawAction = false;
        int lineNumber = 0;
        foreach (string raw in content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            lineNumber++;
            string line = reflow(raw);
            if (line.Length == 0 || line[0] == '#') continue;
            string stripped = StripInlineComment(line).Trim();
            if (stripped.Length == 0) continue;
            if (!HasBalancedQuotes(stripped) && warnings.Count < 20)
                warnings.Add($"line {lineNumber}: unbalanced quote");
            int end = 0;
            while (end < stripped.Length && !char.IsWhiteSpace(stripped[end])) end++;
            string word = stripped[..end];
            if (word.Equals("Show", StringComparison.OrdinalIgnoreCase)) { show++; sawAction = true; continue; }
            if (word.Equals("Hide", StringComparison.OrdinalIgnoreCase)) { hide++; sawAction = true; continue; }
            if (word.Equals("Minimal", StringComparison.OrdinalIgnoreCase)) { minimal++; sawAction = true; continue; }
            if (word.Equals("Continue", StringComparison.OrdinalIgnoreCase)) continue;
            if (!sawAction && warnings.Count < 20)
                warnings.Add($"line {lineNumber}: condition before first Show/Hide");
            if (KnownConditions.Contains(word) || StyleKeywords.Contains(word)) continue;
            if (warnings.Count < 20) warnings.Add($"line {lineNumber}: unknown condition '{word}'");
        }
        if (show + hide + minimal == 0) errors.Add("Filter has no Show/Hide/Minimal rules.");
        string suggested = SanitizeId(fileName);
        return new FilterImportPreview(fileName, suggested, bytes.Length, sha, show, hide, minimal,
            warnings, errors, content);
    }

    static string reflow(string raw)
    {
        int start = 0;
        while (start < raw.Length && char.IsWhiteSpace(raw[start])) start++;
        return raw[start..].TrimEnd();
    }

    static string StripInlineComment(string line)
    {
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') quoted = !quoted;
            else if (line[i] == '#' && !quoted) return line[..i];
        }
        return line;
    }

    static bool HasBalancedQuotes(string line)
    {
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
            if (line[i] == '"') quoted = !quoted;
        return !quoted;
    }

    public CatalogOperationResult Import(string fileName, string? id = null, string? name = null,
        string? version = null, string? description = null, IEnumerable<string>? tags = null,
        bool confirm = false)
    {
        FilterImportPreview preview = Preview(fileName);
        if (!preview.Valid)
            return new CatalogOperationResult(false, string.Join(" ", preview.Errors), Preview: preview);
        string resolvedId = string.IsNullOrWhiteSpace(id) ? preview.SuggestedId : id.Trim();
        if (!ServerFiltersProtocol.IsValidId(resolvedId))
            return new CatalogOperationResult(false, $"Invalid filter id '{resolvedId}'.", Preview: preview);
        if (IsBundledDefault(resolvedId))
            return new CatalogOperationResult(false,
                $"'{resolvedId}' is a pinned bundled default and cannot be replaced; choose another id.",
                Preview: preview);
        if (!confirm)
        {
            string summary = DescribePreview(preview, resolvedId, name, version, tags);
            return new CatalogOperationResult(true,
                summary + " Not published yet; repeat with confirm to publish.", Preview: preview);
        }
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(_catalogDir);
                CatalogDoc doc = ReadCatalog();
                CatalogItem? existing = doc.Filters.FirstOrDefault(
                    i => string.Equals(i.Id, resolvedId, StringComparison.OrdinalIgnoreCase));
                string fileNameInCatalog = existing?.File is { Length: > 0 } oldFile
                    && ValidateCatalogFile(oldFile) is null
                    ? oldFile
                    : resolvedId + ".filter";
                string targetPath = Path.Combine(_catalogDir, fileNameInCatalog);
                byte[] bytes = Encoding.UTF8.GetBytes(preview.Content);
                string tmp = targetPath + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllBytes(tmp, bytes);
                File.Move(tmp, targetPath, overwrite: true);
                bool isNew = existing is null;
                if (existing is null)
                {
                    existing = new CatalogItem
                    {
                        Id = resolvedId,
                        Name = string.IsNullOrWhiteSpace(name) ? resolvedId : name.Trim(),
                        Description = (description ?? "").Trim(),
                        Version = string.IsNullOrWhiteSpace(version) ? "1" : version.Trim(),
                        File = fileNameInCatalog,
                        Tags = FilterCatalog.NormalizeTags(tags),
                    };
                    doc.Filters.Add(existing);
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(name)) existing.Name = name.Trim();
                    if (description is not null) existing.Description = description.Trim();
                    if (!string.IsNullOrWhiteSpace(version)) existing.Version = version.Trim();
                    if (tags is not null) existing.Tags = FilterCatalog.NormalizeTags(tags);
                    existing.File = fileNameInCatalog;
                }
                WriteCatalog(doc);
                if (isNew)
                {
                    _log($"catalog import: added '{resolvedId}' from '{fileName}' ({preview.Size} bytes)");
                    return new CatalogOperationResult(true,
                        $"Imported filter '{resolvedId}' ({resolvedId}.filter, {preview.RuleCount} rules).",
                        Preview: preview);
                }
                _log($"catalog import: updated '{resolvedId}' from '{fileName}' ({preview.Size} bytes)");
                return new CatalogOperationResult(true,
                    $"Updated filter '{resolvedId}' ({preview.RuleCount} rules); existing customizations are kept.",
                    Preview: preview);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                _log($"catalog import failed: {e.Message}");
                return new CatalogOperationResult(false, $"Catalog import failed: {e.Message}", Preview: preview);
            }
        }
    }

    public static string DescribePreview(FilterImportPreview preview, string? id = null, string? name = null,
        string? version = null, IEnumerable<string>? tags = null)
    {
        string resolvedId = string.IsNullOrWhiteSpace(id) ? preview.SuggestedId : id.Trim();
        string sha = preview.Sha256.Length > 12 ? preview.Sha256[..12] : preview.Sha256;
        string metadata = $"id={resolvedId}"
            + (string.IsNullOrWhiteSpace(name) ? "" : $", name={name.Trim()}")
            + (string.IsNullOrWhiteSpace(version) ? "" : $", version={version.Trim()}")
            + (tags is null ? "" : $", tags={string.Join(",", FilterCatalog.NormalizeTags(tags))}");
        string text = $"Preview '{preview.FileName}': {preview.Size} bytes, sha256 {sha}, "
            + $"{preview.RuleCount} rules ({preview.ShowCount} Show / {preview.HideCount} Hide / {preview.MinimalCount} Minimal); "
            + metadata;
        if (preview.Warnings.Count > 0)
            text += $"; warnings: {string.Join("; ", preview.Warnings.Take(5))}"
                + (preview.Warnings.Count > 5 ? $" (+{preview.Warnings.Count - 5} more)" : "");
        if (preview.Errors.Count > 0)
            text += $"; errors: {string.Join("; ", preview.Errors)}";
        return text;
    }

    public CatalogOperationResult SetField(string id, string field, string value)
    {
        if (!ServerFiltersProtocol.IsValidId(id))
            return new CatalogOperationResult(false, $"Invalid filter id '{id}'.");
        if (IsBundledDefault(id))
            return new CatalogOperationResult(false, $"'{id}' is a pinned bundled default and cannot be edited.");
        lock (_gate)
        {
            try
            {
                CatalogDoc doc = ReadCatalog();
                CatalogItem? item = doc.Filters.FirstOrDefault(
                    i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
                if (item is null) return new CatalogOperationResult(false, $"No catalog filter '{id}'.");
                switch (field.Trim().ToLowerInvariant())
                {
                    case "name":
                        if (string.IsNullOrWhiteSpace(value))
                            return new CatalogOperationResult(false, "Name cannot be empty.");
                        item.Name = value.Trim();
                        break;
                    case "description":
                    case "desc":
                        item.Description = value.Trim();
                        break;
                    case "version":
                        if (string.IsNullOrWhiteSpace(value))
                            return new CatalogOperationResult(false, "Version cannot be empty.");
                        item.Version = value.Trim();
                        break;
                    case "tags":
                        item.Tags = FilterCatalog.NormalizeTags(value.Split(',',
                            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                        break;
                    default:
                        return new CatalogOperationResult(false,
                            "Field must be name, description, version or tags.");
                }
                WriteCatalog(doc);
                return new CatalogOperationResult(true, $"Updated {field} for '{item.Id}'.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                return new CatalogOperationResult(false, $"Catalog update failed: {e.Message}");
            }
        }
    }

    public CatalogOperationResult Move(string id, string direction)
    {
        if (!ServerFiltersProtocol.IsValidId(id))
            return new CatalogOperationResult(false, $"Invalid filter id '{id}'.");
        int delta = direction.Trim().ToLowerInvariant() switch
        {
            "up" => -1,
            "down" => 1,
            _ => 0,
        };
        if (delta == 0 && direction.Trim().ToLowerInvariant() is not ("top" or "bottom"))
            return new CatalogOperationResult(false, "Direction must be up, down, top or bottom.");
        lock (_gate)
        {
            try
            {
                CatalogDoc doc = ReadCatalog();
                int index = doc.Filters.FindIndex(
                    i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
                if (index < 0) return new CatalogOperationResult(false, $"No catalog filter '{id}'.");
                string dir = direction.Trim().ToLowerInvariant();
                int target = dir switch
                {
                    "top" => 0,
                    "bottom" => doc.Filters.Count - 1,
                    _ => Math.Clamp(index + delta, 0, doc.Filters.Count - 1),
                };
                if (target != index)
                {
                    CatalogItem item = doc.Filters[index];
                    doc.Filters.RemoveAt(index);
                    doc.Filters.Insert(target, item);
                    WriteCatalog(doc);
                }
                return new CatalogOperationResult(true,
                    $"Moved '{id}' to position {target + 1} of {doc.Filters.Count}.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                return new CatalogOperationResult(false, $"Catalog move failed: {e.Message}");
            }
        }
    }

    public CatalogOperationResult Remove(string id)
    {
        if (!ServerFiltersProtocol.IsValidId(id))
            return new CatalogOperationResult(false, $"Invalid filter id '{id}'.");
        if (IsBundledDefault(id))
            return new CatalogOperationResult(false, $"'{id}' is a pinned bundled default and cannot be removed.");
        lock (_gate)
        {
            try
            {
                CatalogDoc doc = ReadCatalog();
                int index = doc.Filters.FindIndex(
                    i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
                if (index < 0) return new CatalogOperationResult(false, $"No catalog filter '{id}'.");
                CatalogItem removed = doc.Filters[index];
                doc.Filters.RemoveAt(index);
                WriteCatalog(doc);
                if (ValidateCatalogFile(removed.File) is null
                    && !doc.Filters.Any(i => string.Equals(i.File, removed.File, StringComparison.OrdinalIgnoreCase)))
                {
                    string path = Path.Combine(_catalogDir, removed.File);
                    if (File.Exists(path)) File.Delete(path);
                }
                _log($"catalog remove: removed '{removed.Id}'");
                return new CatalogOperationResult(true, $"Removed filter '{removed.Id}' from the catalog.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                return new CatalogOperationResult(false, $"Catalog remove failed: {e.Message}");
            }
        }
    }

    public IReadOnlyList<CatalogItem> ReadItems()
    {
        lock (_gate)
        {
            try
            {
                return ReadCatalog().Filters;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                return [];
            }
        }
    }

    CatalogDoc ReadCatalog()
    {
        if (!File.Exists(_catalogFile)) return new CatalogDoc();
        CatalogDoc? doc = JsonSerializer.Deserialize<CatalogDoc>(File.ReadAllText(_catalogFile), JsonOptions);
        doc ??= new CatalogDoc();
        doc.Filters ??= [];
        foreach (CatalogItem item in doc.Filters)
        {
            item.Id ??= "";
            item.Name ??= "";
            item.Description ??= "";
            item.Version ??= "1";
            item.File ??= "";
            item.Tags ??= [];
        }
        return doc;
    }

    void WriteCatalog(CatalogDoc doc)
    {
        Directory.CreateDirectory(_catalogDir);
        string json = JsonSerializer.Serialize(doc, JsonOptions);
        string tmp = _catalogFile + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp, json, new UTF8Encoding(false));
        File.Move(tmp, _catalogFile, overwrite: true);
    }

    static string? ValidateCatalogFile(string? file)
    {
        if (string.IsNullOrWhiteSpace(file)) return "empty file";
        if (file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || file.Contains("..", StringComparison.Ordinal)
            || file.IndexOfAny(['/', '\\']) >= 0 || file.Any(char.IsControl)
            || Path.IsPathRooted(file) || file != Path.GetFileName(file))
            return "invalid file name";
        return null;
    }

    public sealed class CatalogDoc
    {
        public List<CatalogItem> Filters { get; set; } = [];
    }

    public sealed class CatalogItem
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string Version { get; set; } = "1";
        public string File { get; set; } = "";
        public List<string> Tags { get; set; } = [];
    }
}
