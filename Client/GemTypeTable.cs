using System.Reflection;
using System.Text;

namespace LocalExile.Mods.ServerFilters.Client;

/// <summary>
/// Skill gem base names grouped by GemTags (generated from client.db). Used by the Quick Rule
/// Gem type selector to emit a BaseType list together with the GemLevel range condition.
/// </summary>
sealed class GemTypeTable
{
    const string Resource = "ServerFiltersClientDefaults.gem_types.tsv";

    static readonly Dictionary<string, string> Labels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["area"] = "Area of Effect",
        ["attack"] = "Attack",
        ["aura"] = "Aura",
        ["banner"] = "Banner",
        ["blink"] = "Blink",
        ["bow"] = "Bow",
        ["brand"] = "Brand",
        ["chaos"] = "Chaos",
        ["channelling"] = "Channelling",
        ["cold"] = "Cold",
        ["curse"] = "Curse",
        ["duration"] = "Duration",
        ["elemental"] = "Elemental",
        ["fire"] = "Fire",
        ["golem"] = "Golem",
        ["guard"] = "Guard",
        ["herald"] = "Herald",
        ["hex"] = "Hex",
        ["lightning"] = "Lightning",
        ["link"] = "Link",
        ["mark"] = "Mark",
        ["melee"] = "Melee",
        ["mine"] = "Mine",
        ["minion"] = "Minion",
        ["movement"] = "Movement",
        ["nova"] = "Nova",
        ["orb"] = "Orb",
        ["physical"] = "Physical",
        ["projectile"] = "Projectile",
        ["retaliation"] = "Retaliation",
        ["slam"] = "Slam",
        ["spell"] = "Spell",
        ["strike"] = "Strike",
        ["support"] = "Support",
        ["totem"] = "Totem",
        ["trap"] = "Trap",
        ["travel"] = "Travel",
        ["vaal"] = "Vaal",
        ["warcry"] = "Warcry",
    };

    public static GemTypeTable Instance { get; } = Load();

    readonly List<string> _keys = [];
    readonly Dictionary<string, string[]> _names = new(StringComparer.OrdinalIgnoreCase);

    GemTypeTable()
    {
    }

    static GemTypeTable Load()
    {
        var table = new GemTypeTable();
        using Stream? stream = typeof(GemTypeTable).Assembly.GetManifestResourceStream(Resource);
        if (stream is null) return table;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            string[] parts = line.Split('\t');
            if (parts.Length < 2) continue;
            string key = parts[0].Trim().ToLowerInvariant();
            if (key.Length == 0 || table._names.ContainsKey(key)) continue;
            var names = new List<string>();
            for (int i = 1; i < parts.Length; i++)
            {
                string name = parts[i].Trim();
                if (name.Length > 0) names.Add(name);
            }
            if (names.Count == 0) continue;
            table._keys.Add(key);
            table._names[key] = [.. names];
        }
        return table;
    }

    public IReadOnlyList<string> Keys => _keys;

    public string[] NamesFor(string key) =>
        _names.TryGetValue(key ?? "", out string[]? names) ? names : [];

    public string Label(string key)
    {
        string normalized = (key ?? "").Trim().ToLowerInvariant();
        if (Labels.TryGetValue(normalized, out string? label)) return label;
        if (normalized.Length == 0) return "";
        return char.ToUpperInvariant(normalized[0]) + normalized[1..];
    }

    public string NormalizeKey(string? key)
    {
        string normalized = (key ?? "").Trim().ToLowerInvariant();
        return _names.ContainsKey(normalized) ? normalized : "";
    }

    /// <summary>
    /// Removes one full gem category (the largest matching GemTags group) from baseNames and
    /// returns its key, so quick rule text can round-trip the Gem type selector.
    /// </summary>
    public bool TryDetect(ref List<string> baseNames, out string key)
    {
        key = "";
        if (baseNames.Count == 0) return false;
        var available = new HashSet<string>(baseNames, StringComparer.OrdinalIgnoreCase);
        string bestKey = "";
        string[]? bestNames = null;
        foreach (string candidateKey in _keys)
        {
            string[] names = _names[candidateKey];
            if (names.Length == 0 || names.Length > available.Count) continue;
            bool all = true;
            foreach (string name in names)
            {
                if (!available.Contains(name)) { all = false; break; }
            }
            if (!all) continue;
            if (bestNames is null || names.Length > bestNames.Length)
            {
                bestKey = candidateKey;
                bestNames = names;
            }
        }
        if (bestNames is null) return false;
        foreach (string name in bestNames)
        {
            int index = baseNames.FindIndex(n =>
                string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
            if (index >= 0) baseNames.RemoveAt(index);
        }
        key = bestKey;
        return true;
    }
}
