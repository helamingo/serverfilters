using System.Globalization;
using System.Reflection;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.ServerFilters.Client;

/// <summary>Base item names and their QuickClasses masks, generated from client.db for the base picker.</summary>
sealed class ExplicitBaseTable
{
    const string Resource = "ServerFiltersClientDefaults.explicit_bases.tsv";

    public static ExplicitBaseTable Instance { get; } = Load();

    readonly (string Name, ulong ClassMask)[] _entries;
    readonly Dictionary<string, string> _canonicalNames = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _localized = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _canonicalByLocalized = new(StringComparer.OrdinalIgnoreCase);

    ExplicitBaseTable((string Name, ulong ClassMask)[] entries)
    {
        _entries = entries;
        foreach ((string name, _) in entries)
            _canonicalNames.TryAdd(name, name);
    }

    static ExplicitBaseTable Load()
    {
        var entries = new List<(string Name, ulong ClassMask)>();
        using Stream? stream = typeof(ExplicitBaseTable).Assembly.GetManifestResourceStream(Resource);
        if (stream is not null)
        {
            using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0 || line[0] == '#') continue;
                int tab = line.IndexOf('\t');
                if (tab <= 0 || tab >= line.Length - 1) continue;
                if (!ulong.TryParse(line[(tab + 1)..], NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out ulong mask) || mask == 0)
                    continue;
                entries.Add((line[..tab], mask));
            }
        }
        return new ExplicitBaseTable([.. entries]);
    }

    static string[] DataLanguageCandidates(ServerFiltersLanguage language) => language switch
    {
        ServerFiltersLanguage.Russian => ["Russian"],
        ServerFiltersLanguage.Chinese =>
            ["Simplified Chinese", "Traditional Chinese", "Chinese", "zh-CN"],
        _ => [],
    };

    /// <summary>
    /// Loads localized BaseItemTypes names from the client's dat tables for the selected UI language.
    /// Canonical English names remain the internal keys used in filter syntax and picker prefs.
    /// </summary>
    public int ApplyLocalization(IDatTableService? datTables, ServerFiltersLanguage language,
        Action<string>? log = null)
    {
        ClearLocalization();
        if (datTables is null || language == ServerFiltersLanguage.English) return 0;
        try
        {
            IDatTable? english = datTables.GetTable("BaseItemTypes", "English")
                ?? datTables.GetTable("BaseItemTypes");
            if (english is null || english.RowCount == 0)
            {
                log?.Invoke($"base localization: no {language} BaseItemTypes table");
                return 0;
            }
            var englishById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < english.RowCount; i++)
            {
                IDatRow row = english.GetRow(i);
                string id = (row.GetString("Id") ?? "").Trim();
                string name = (row.GetString("Name") ?? "").Trim();
                if (id.Length > 0 && name.Length > 0) englishById[id] = name;
            }
            foreach (string candidate in DataLanguageCandidates(language))
            {
                IDatTable? localized = datTables.GetTable("BaseItemTypes", candidate);
                if (localized is null || localized.RowCount == 0) continue;
                var pairs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < localized.RowCount; i++)
                {
                    IDatRow row = localized.GetRow(i);
                    string id = (row.GetString("Id") ?? "").Trim();
                    string display = (row.GetString("Name") ?? "").Trim();
                    if (id.Length == 0 || display.Length == 0) continue;
                    if (!englishById.TryGetValue(id, out string? englishName)) continue;
                    if (!_canonicalNames.TryGetValue(englishName, out string? canonical)) continue;
                    if (string.Equals(canonical, display, StringComparison.OrdinalIgnoreCase)) continue;
                    pairs[canonical] = display;
                }
                if (pairs.Count == 0) continue;
                ApplyLocalizationMap(pairs);
                log?.Invoke($"base localization: {_localized.Count} base name(s) via {candidate}");
                return _localized.Count;
            }
            log?.Invoke($"base localization: no {language} BaseItemTypes names found");
            return 0;
        }
        catch (Exception e)
        {
            ClearLocalization();
            log?.Invoke($"base localization failed: {e.Message}");
            return 0;
        }
    }

    void ApplyLocalizationMap(IReadOnlyDictionary<string, string> pairs)
    {
        ClearLocalization();
        foreach ((string canonicalKey, string display) in pairs)
        {
            if (display.Trim().Length == 0) continue;
            if (!_canonicalNames.TryGetValue(canonicalKey, out string? canonical)) continue;
            if (string.Equals(canonical, display, StringComparison.OrdinalIgnoreCase)) continue;
            _localized[canonical] = display;
            _canonicalByLocalized.TryAdd(display, canonical);
        }
    }

    internal int ApplyLocalizationLookupForTests(IReadOnlyDictionary<string, string> pairs)
    {
        ApplyLocalizationMap(pairs);
        return _localized.Count;
    }

    internal void ClearLocalization()
    {
        _localized.Clear();
        _canonicalByLocalized.Clear();
    }

    public string CanonicalName(string name)
    {
        string trimmed = name.Trim();
        if (_canonicalNames.TryGetValue(trimmed, out string? canonical)) return canonical;
        if (_canonicalByLocalized.TryGetValue(trimmed, out canonical)) return canonical;
        return trimmed;
    }

    public string DisplayName(string canonical)
    {
        string key = CanonicalName(canonical);
        return _localized.TryGetValue(key, out string? display) ? display : key;
    }

    public string DisplayNameFor(string nameOrDisplay)
    {
        string key = CanonicalName(nameOrDisplay);
        return _localized.TryGetValue(key, out string? display) ? display : key;
    }

    public string CanonicalList(string commaSeparated)
    {
        var names = new List<string>();
        foreach (string raw in commaSeparated.Split(','))
        {
            string trimmed = raw.Trim().Replace("\"", "'");
            if (trimmed.Length == 0) continue;
            names.Add(CanonicalName(trimmed));
        }
        return string.Join(", ", names);
    }

    public string DisplayList(string commaSeparated)
    {
        var names = new List<string>();
        foreach (string raw in commaSeparated.Split(','))
        {
            string trimmed = raw.Trim().Replace("\"", "'");
            if (trimmed.Length == 0) continue;
            names.Add(DisplayName(trimmed));
        }
        return string.Join(", ", names);
    }

    public ulong ClassMaskFor(string name)
    {
        string canonical = CanonicalName(name);
        foreach ((string entryName, ulong mask) in _entries)
            if (string.Equals(entryName, canonical, StringComparison.OrdinalIgnoreCase))
                return mask;
        return 0;
    }

    static string NormalizeToken(string raw)
    {
        string token = raw.Replace("armor", "armour", StringComparison.OrdinalIgnoreCase)
            .Replace("scepter", "sceptre", StringComparison.OrdinalIgnoreCase);
        if (token.Equals("1h", StringComparison.OrdinalIgnoreCase)) token = "one hand";
        else if (token.Equals("2h", StringComparison.OrdinalIgnoreCase)) token = "two hand";
        else if (token.Equals("ammy", StringComparison.OrdinalIgnoreCase)) token = "amulet";
        else if (token.Equals("chest", StringComparison.OrdinalIgnoreCase)) token = "body";
        else if (token.Equals("jewellery", StringComparison.OrdinalIgnoreCase)
            || token.Equals("jewelry", StringComparison.OrdinalIgnoreCase)) token = "jewel";
        return token;
    }

    static string[] QueryTokens(string query)
    {
        var tokens = new List<string>();
        foreach (string raw in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            tokens.Add(NormalizeToken(raw));
        return [.. tokens];
    }

    static bool ClassLabelMatches(ulong baseMask, string token, string[] classLabels)
    {
        int count = Math.Min(64, classLabels.Length);
        for (int i = 1; i < count; i++)
        {
            if ((baseMask & (1UL << i)) == 0) continue;
            if (classLabels[i].Contains(token, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    static int MaxTypoDistance(string token) => token.Length >= 8 ? 2 : token.Length >= 4 ? 1 : 0;

    static bool WithinEditDistance(string a, string b, int maxDistance)
    {
        if (Math.Abs(a.Length - b.Length) > maxDistance) return false;
        if (a.Length == 0 || b.Length == 0) return Math.Max(a.Length, b.Length) <= maxDistance;
        if (a.Length > 48 || b.Length > 48) return false;
        Span<int> prev2 = stackalloc int[b.Length + 1];
        Span<int> prev = stackalloc int[b.Length + 1];
        Span<int> curr = stackalloc int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            int rowMin = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                int value = Math.Min(Math.Min(prev[j] + 1, curr[j - 1] + 1), prev[j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    value = Math.Min(value, prev2[j - 2] + 1);
                curr[j] = value;
                if (value < rowMin) rowMin = value;
            }
            if (rowMin > maxDistance) return false;
            Span<int> scratch = prev2;
            prev2 = prev;
            prev = curr;
            curr = scratch;
        }
        return prev[b.Length] <= maxDistance;
    }

    static bool WordsFuzzyMatch(string text, string tokenLower, int maxDistance)
    {
        foreach (string word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            if (WithinEditDistance(tokenLower, word.ToLowerInvariant(), maxDistance)) return true;
        return false;
    }

    static bool ClassLabelFuzzyMatches(ulong baseMask, string tokenLower, string[] classLabels,
        int maxDistance)
    {
        int count = Math.Min(64, classLabels.Length);
        for (int i = 1; i < count; i++)
        {
            if ((baseMask & (1UL << i)) == 0) continue;
            if (WordsFuzzyMatch(classLabels[i], tokenLower, maxDistance)) return true;
        }
        return false;
    }

    static bool TokenMatches(string name, string display, ulong baseMask, string token, string[]? classLabels)
    {
        if (name.Contains(token, StringComparison.OrdinalIgnoreCase)) return true;
        if (!string.Equals(name, display, StringComparison.Ordinal)
            && display.Contains(token, StringComparison.OrdinalIgnoreCase))
            return true;
        if (classLabels is not null && ClassLabelMatches(baseMask, token, classLabels)) return true;
        int maxDistance = MaxTypoDistance(token);
        if (maxDistance == 0) return false;
        string lower = token.ToLowerInvariant();
        if (WordsFuzzyMatch(name, lower, maxDistance)) return true;
        if (!string.Equals(name, display, StringComparison.Ordinal)
            && WordsFuzzyMatch(display, lower, maxDistance))
            return true;
        return classLabels is not null
            && ClassLabelFuzzyMatches(baseMask, lower, classLabels, maxDistance);
    }

    static bool Matches(string name, string display, ulong baseMask, string[] tokens,
        string[]? classLabels)
    {
        foreach (string token in tokens)
            if (!TokenMatches(name, display, baseMask, token, classLabels)) return false;
        return true;
    }

    /// <summary>Bases matching the selected classes (0 = any) and every search token; capped at maxResults.</summary>
    public string[] Search(ulong classMask, string query, int maxResults, out int total,
        string[]? classLabels = null)
    {
        string[] tokens = QueryTokens(query ?? "");
        var names = new List<string>();
        total = 0;
        foreach ((string name, ulong baseMask) in _entries)
        {
            if (classMask != 0 && (baseMask & classMask) == 0) continue;
            string display = DisplayName(name);
            if (!Matches(name, display, baseMask, tokens, classLabels)) continue;
            total++;
            if (maxResults > 0 && names.Count >= maxResults) continue;
            names.Add(name);
        }
        return [.. names];
    }
}
