using System.Globalization;
using System.Reflection;

namespace LocalExile.Mods.ServerFilters.Client;

/// <summary>Base item names and their QuickClasses masks, generated from client.db for the base picker.</summary>
sealed class ExplicitBaseTable
{
    const string Resource = "ServerFiltersClientDefaults.explicit_bases.tsv";

    public static ExplicitBaseTable Instance { get; } = Load();

    readonly (string Name, ulong ClassMask)[] _entries;

    ExplicitBaseTable((string Name, ulong ClassMask)[] entries)
    {
        _entries = entries;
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

    public ulong ClassMaskFor(string name)
    {
        foreach ((string entryName, ulong mask) in _entries)
            if (string.Equals(entryName, name, StringComparison.OrdinalIgnoreCase))
                return mask;
        return 0;
    }

    static string[] QueryTokens(string query)
    {
        var tokens = new List<string>();
        foreach (string raw in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            string token = raw.Replace("armor", "armour", StringComparison.OrdinalIgnoreCase);
            tokens.Add(token);
        }
        return [.. tokens];
    }

    static bool Matches(string name, string[] tokens)
    {
        foreach (string token in tokens)
            if (!name.Contains(token, StringComparison.OrdinalIgnoreCase))
                return false;
        return true;
    }

    /// <summary>Bases matching the selected classes (0 = any) and every search token; capped at maxResults.</summary>
    public string[] Search(ulong classMask, string query, int maxResults, out int total)
    {
        string[] tokens = QueryTokens(query ?? "");
        var names = new List<string>();
        total = 0;
        foreach ((string name, ulong baseMask) in _entries)
        {
            if (classMask != 0 && (baseMask & classMask) == 0) continue;
            if (!Matches(name, tokens)) continue;
            total++;
            if (maxResults > 0 && names.Count >= maxResults) continue;
            names.Add(name);
        }
        return [.. names];
    }
}
