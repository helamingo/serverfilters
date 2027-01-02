using System.Globalization;
using System.Reflection;
using System.Text;

namespace LocalExile.Mods.ServerFilters.Client;

/// <summary>
/// Compact table of explicit item mods (names, stat groups and tier per item class) generated from
/// the 3.29.3 client data. Used by the quick rule builder to turn "stat + best tier" into a
/// <c>HasExplicitMod "Name" ...</c> condition.
/// </summary>
sealed partial class ExplicitModTable
{
    public const int MaxDataGroup = 83;
    public const int MaxGroup = 83;
    public const int MaxTier = 13;
    public const int ElementalResistanceGroup = 45;
    public const int FirstBaseScopedGroup = 55;
    public const int MaxBaseScopedGroup = 59;
    public const int CustomGroup = 60;
    public const int WardGroup = 61;
    public const int MinionAilmentsGroup = 62;
    public const int SpellGemLevelsGroup = 63;
    public const int SocketedGemLevelsGroup = 64;
    public const int ElementalGemLevelsGroup = 65;
    public const int ChaosGemLevelsGroup = 66;
    public const int PhysicalGemLevelsGroup = 67;
    public const int AttackGemLevelsGroup = 68;
    public const int SupportAuraGemLevelsGroup = 69;
    public const int MinionPoisonGroup = 70;
    public const int MinionIgniteGroup = 71;
    public const int MinionBleedGroup = 72;
    public const int RingMinionGroup = 73;
    public const int WandMinionGroup = 74;
    public const int FocusMinionGroup = 75;
    public const int ClusterMinionGroup = 76;
    public const int FirstInfluenceGroup = 77;
    public const int MaxInfluenceGroup = 82;
    public const int GoodExplicitGroup = 83;
    public const string BaseScopedBase = "Ghastly Eye Jewel";
    static readonly string[] GhastlyBases = [BaseScopedBase];
    static readonly string[] RingMinionBases = ["Bone Ring", "Gloam Ring"];
    static readonly string[] WandMinionBases = ["Convoking Wand", "Calling Wand", "Convening Wand"];
    static readonly string[] FocusMinionBases =
        ["Bone Spirit Shield", "Fossilised Spirit Shield", "Ivory Spirit Shield"];
    static readonly string[] ClusterJewelBases =
        ["Large Cluster Jewel", "Medium Cluster Jewel", "Small Cluster Jewel"];
    static readonly int[] ElementalResistanceSources = [11, 12, 13];

    const string ModsResource = "ServerFiltersClientDefaults.explicit_mods.tsv";
    const string ClassesResource = "ServerFiltersClientDefaults.explicit_classes.tsv";

    public static readonly string[] GroupLabels =
    [
        "Life", "Life Recovery", "Energy Shield", "Armour", "Evasion", "Block", "Spell Suppression",
        "Mana", "Attributes", "Movement Speed", "Any Resistance", "Fire Resistance", "Cold Resistance",
        "Lightning Resistance", "Chaos Resistance", "Attack Speed", "Cast Speed", "Critical", "Accuracy",
        "Item Rarity", "Physical Damage", "Fire Damage", "Cold Damage", "Lightning Damage",
        "Elemental Damage", "Chaos Damage", "Spell Damage", "Damage over Time", "Minions", "Gem Levels",
        "Added Spell Damage", "Increased Physical Damage", "Added Physical Damage", "Increased Fire Damage",
        "Added Fire Damage", "Increased Cold Damage", "Added Cold Damage", "Increased Lightning Damage",
        "Added Lightning Damage", "Increased Chaos Damage", "Added Chaos Damage",
        "Increased Elemental Damage", "Added Elemental Damage", "Critical Chance", "Critical Multiplier",
        "Elemental Resistance (any)",
        "Minion Damage", "Minion Attack/Cast Speed", "Minion Life", "Minion Resistances",
        "Minion Critical", "Minion Movement Speed", "Minion Defences", "Minion Gem Levels",
        "Minion Misc", "Minion Added Physical", "Minion Added Fire", "Minion Added Cold",
        "Minion Added Lightning", "Minion Added Chaos", "Custom / Other", "Ward",
        "Minion Ailments", "Spell Gem Levels", "Socketed Gem Levels", "Elemental Gem Levels",
        "Chaos Gem Levels", "Physical Gem Levels", "Attack Gem Levels", "Support & Aura Gem Levels",
        "Minion Poison", "Minion Ignite", "Minion Bleed",
        "Ring Minion Mods", "Wand Minion Mods", "Focus Minion Mods", "Cluster Jewel Minion Mods",
        "Shaper Affixes", "Elder Affixes", "Crusader Affixes", "Redeemer Affixes",
        "Hunter Affixes", "Warlord Affixes", "Good Explicit Mods",
    ];

    public static string[]? RequiredBasesFor(int group) => group switch
    {
        >= FirstBaseScopedGroup and <= MaxBaseScopedGroup => GhastlyBases,
        RingMinionGroup => RingMinionBases,
        WandMinionGroup => WandMinionBases,
        FocusMinionGroup => FocusMinionBases,
        ClusterMinionGroup => ClusterJewelBases,
        _ => null,
    };

    public static int RequiredInfluenceMaskFor(int group) =>
        group >= FirstInfluenceGroup && group <= MaxInfluenceGroup ? 1 << (group - FirstInfluenceGroup) : 0;

    public static bool RequiresBase(int group) => RequiredBasesFor(group) is not null;

    public static bool RequiresInfluence(int group) => RequiredInfluenceMaskFor(group) != 0;

    public static bool RequiresScopedCondition(int group) =>
        RequiresBase(group) || RequiresInfluence(group);

    public static readonly int[] SortedGroupIds =
        [.. Enumerable.Range(0, GroupLabels.Length).OrderBy(i => GroupLabels[i], StringComparer.OrdinalIgnoreCase)];

    public static readonly string[] TierLabels = BuildTierLabels();

    public static bool MatchesGroup(int group, string query)
    {
        string[] tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return true;
        int index = Math.Clamp(group, 0, MaxGroup);
        string englishLabel = GroupLabels[index];
        string localizedLabel = ServerFiltersLoc.GroupLabel(index);
        foreach (string raw in tokens)
        {
            string token = raw.Replace("armor", "armour", StringComparison.OrdinalIgnoreCase);
            if (token.Equals("hp", StringComparison.OrdinalIgnoreCase))
            {
                if (group != 0) return false;
                continue;
            }
            if (token.Equals("es", StringComparison.OrdinalIgnoreCase))
            {
                if (group != 2) return false;
                continue;
            }
            int aliasGroup = token.ToLowerInvariant() switch
            {
                "ms" or "movespeed" => 9,
                "ias" => 15,
                "fcr" => 16,
                "dot" => 27,
                _ => -1,
            };
            if (aliasGroup >= 0)
            {
                if (group != aliasGroup) return false;
                continue;
            }
            if (token.Equals("allres", StringComparison.OrdinalIgnoreCase))
            {
                if (group != 10 && group != ElementalResistanceGroup) return false;
                continue;
            }
            if (!englishLabel.Contains(token, StringComparison.OrdinalIgnoreCase)
                && !localizedLabel.Contains(token, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    static string[] BuildTierLabels()
    {
        var labels = new List<string> { "Any tier" };
        for (int tier = 1; tier <= MaxTier; tier++)
            labels.Add(tier == 1 ? "T1 only" : $"T{tier} or better");
        return [.. labels];
    }

    sealed record Entry(string Name, byte[] Groups, (int Tier, int[] Classes)[] Tiers);

    static readonly Lazy<ExplicitModTable> Lazy = new(Load);

    public static ExplicitModTable Instance => Lazy.Value;

    readonly List<Entry> _entries = [];
    readonly List<Entry> _dynamicEntries = [];
    readonly HashSet<string> _stockNames = new(StringComparer.Ordinal);
    readonly Dictionary<int, List<int>> _classes = [];
    readonly Dictionary<(ulong ClassMask, int Group, int MaxTier), string[]> _cache = [];
    int _stockModRows = -1;
    bool _dynamicLoaded;

    ExplicitModTable()
    {
    }

    static ExplicitModTable Load()
    {
        var table = new ExplicitModTable();
        Assembly assembly = typeof(ExplicitModTable).Assembly;
        using (Stream? stream = assembly.GetManifestResourceStream(ClassesResource))
        {
            if (stream is not null)
            {
                using var reader = new StreamReader(stream, Encoding.UTF8);
                while (reader.ReadLine() is { } line)
                {
                    if (line.Length == 0 || line[0] == '#') continue;
                    string[] f = line.Split('\t');
                    if (f.Length < 2 || !int.TryParse(f[0], out int quick)
                        || !int.TryParse(f[1], out int row))
                        continue;
                    if (!table._classes.TryGetValue(quick, out List<int>? list))
                        table._classes[quick] = list = [];
                    list.Add(row);
                }
            }
        }
        using (Stream? stream = assembly.GetManifestResourceStream(ModsResource))
        {
            if (stream is not null)
            {
                using var reader = new StreamReader(stream, Encoding.UTF8);
                while (reader.ReadLine() is { } line)
                {
                    if (line.StartsWith("# stock_mod_rows=", StringComparison.Ordinal))
                    {
                        if (int.TryParse(line["# stock_mod_rows=".Length..], NumberStyles.Integer,
                                CultureInfo.InvariantCulture, out int rows))
                            table._stockModRows = rows;
                        continue;
                    }
                    if (line.Length == 0 || line[0] == '#') continue;
                    string[] f = line.Split('\t');
                    if (f.Length < 3 || f[0].Length == 0) continue;
                    byte[] groups = ParseGroups(f[1]);
                    if (groups.Length == 0) continue;
                    (int Tier, int[] Classes)[] tiers = ParseTiers(f[2]);
                    if (tiers.Length == 0) continue;
                    table._entries.Add(new Entry(f[0], groups, tiers));
                    table._stockNames.Add(f[0]);
                }
            }
        }
        return table;
    }

    static byte[] ParseGroups(string text)
    {
        var groups = new List<byte>();
        foreach (string part in text.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (byte.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte g)
                && g <= MaxDataGroup)
                groups.Add(g);
        }
        return [.. groups];
    }

    static (int Tier, int[] Classes)[] ParseTiers(string text)
    {
        var tiers = new List<(int, int[])>();
        foreach (string part in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = part.IndexOf(':');
            if (colon <= 0) continue;
            if (!int.TryParse(part[..colon], NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out int tier))
                continue;
            var classes = new List<int>();
            foreach (string raw in part[(colon + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int row))
                    classes.Add(row);
            }
            if (classes.Count > 0) tiers.Add((tier, [.. classes]));
        }
        return [.. tiers];
    }

    static int TierFor(Entry entry, List<int> classRows)
    {
        foreach ((int tier, int[] classes) in entry.Tiers)
        {
            if (classes.Length == 0) continue;
            if (classes[0] == 0) return tier;
            foreach (int row in classRows)
                if (Array.IndexOf(classes, row) >= 0) return tier;
        }
        return int.MaxValue;
    }

    static int[] GroupSources(int group) => group == ElementalResistanceGroup
        ? ElementalResistanceSources
        : [group];

    /// <summary>Names of mods in <paramref name="group"/> at tier <paramref name="maxTier"/> or better.</summary>
    public string[] NamesFor(int quickClass, int group, int maxTier) =>
        quickClass <= 0 ? [] : NamesFor(1UL << quickClass, group, maxTier);

    /// <summary>Union of names for all selected classes in <paramref name="classMask"/> at the group/tier.</summary>
    public string[] NamesFor(ulong classMask, int group, int maxTier)
    {
        if (classMask == 0 || group < 0 || group > MaxGroup) return [];
        maxTier = Math.Clamp(maxTier, 1, MaxTier);
        var key = (classMask, group, maxTier);
        if (_cache.TryGetValue(key, out string[]? cached)) return cached;
        int[] sources = GroupSources(group);
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (int listIndex = 0; listIndex < 2; listIndex++)
        {
            List<Entry> sourceEntries = listIndex == 0 ? _entries : _dynamicEntries;
            foreach (Entry entry in sourceEntries)
            {
                if (entry.Groups.Length == 0) continue;
                bool inGroup = false;
                foreach (int source in sources)
                    if (Array.IndexOf(entry.Groups, (byte)source) >= 0) { inGroup = true; break; }
                if (!inGroup) continue;
                int best = int.MaxValue;
                for (int idx = 1; idx < 64 && best > 1; idx++)
                {
                    if ((classMask & (1UL << idx)) == 0) continue;
                    if (!_classes.TryGetValue(idx, out List<int>? rows)) continue;
                    int tier = TierFor(entry, rows);
                    if (tier < best) best = tier;
                }
                if (best <= maxTier) names.Add(entry.Name);
            }
        }
        string[] result = [.. names.OrderBy(n => n, StringComparer.Ordinal)];
        _cache[key] = result;
        return result;
    }

    public string BuildCondition(int quickClass, int group, int maxTier) =>
        BuildCondition(quickClass <= 0 ? 0UL : 1UL << quickClass, group, maxTier);

    public string BuildCondition(ulong classMask, int group, int maxTier) =>
        BuildCondition(classMask, group, maxTier, 1);

    public string BuildCondition(ulong classMask, int group, int maxTier, int minCount)
    {
        string[] names = NamesFor(classMask, group, maxTier);
        if (names.Length == 0) return "";
        return BuildNamesCondition(names, minCount);
    }

    public static string BuildNamesCondition(IEnumerable<string> names, int minCount = 1)
    {
        string[] ordered = [.. names.Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)];
        if (ordered.Length == 0) return "";
        var sb = new StringBuilder("HasExplicitMod");
        if (minCount > 1)
            sb.Append(" >=").Append(Math.Min(minCount, 20).ToString(CultureInfo.InvariantCulture));
        foreach (string name in ordered)
            sb.Append(" \"").Append(name.Replace("\"", "'")).Append('"');
        return sb.ToString();
    }

    /// <summary>
    /// Matches a HasExplicitMod name list from one OR clause back to one or more group/tier
    /// conditions whose name sets form the list (or a single condition matching the whole list).
    /// </summary>
    public bool TryMatchClause(ulong classMask, IReadOnlyList<string> names,
        out List<(int Group, int Tier)> conditions)
    {
        conditions = [];
        if (classMask == 0 || names.Count == 0) return false;
        if (TryMatch(classMask, names, out int group, out int tier))
        {
            conditions.Add((group, tier));
            return true;
        }
        var remaining = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        while (remaining.Count > 0 && conditions.Count < 8)
        {
            int bestGroup = -1, bestTier = 0, bestCount = 0;
            string[]? bestNames = null;
            for (int g = 0; g <= MaxGroup; g++)
            {
                for (int t = 1; t <= MaxTier; t++)
                {
                    string[] candidate = NamesFor(classMask, g, t);
                    if (candidate.Length == 0 || candidate.Length > remaining.Count) continue;
                    bool subset = true;
                    foreach (string name in candidate)
                    {
                        if (!remaining.Contains(name)) { subset = false; break; }
                    }
                    if (!subset) continue;
                    if (candidate.Length <= bestCount) continue;
                    bestGroup = g;
                    bestTier = t;
                    bestCount = candidate.Length;
                    bestNames = candidate;
                }
            }
            if (bestNames is null) return false;
            conditions.Add((bestGroup, bestTier));
            foreach (string name in bestNames) remaining.Remove(name);
        }
        return remaining.Count == 0 && conditions.Count > 0;
    }

    /// <summary>Matches a parsed HasExplicitMod name list back to a stat group and tier.</summary>
    public bool TryMatch(int quickClass, IReadOnlyList<string> names, out int group, out int maxTier) =>
        TryMatch(quickClass <= 0 ? 0UL : 1UL << quickClass, names, out group, out maxTier);

    public bool TryMatch(ulong classMask, IReadOnlyList<string> names, out int group, out int maxTier)
    {
        group = -1;
        maxTier = 0;
        if (classMask == 0 || names.Count == 0) return false;
        var target = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        for (int g = 0; g <= MaxGroup; g++)
        {
            for (int tier = 1; tier <= MaxTier; tier++)
            {
                string[] candidate = NamesFor(classMask, g, tier);
                if (candidate.Length != target.Count) continue;
                if (!candidate.All(target.Contains)) continue;
                group = g;
                maxTier = tier;
                return true;
            }
        }
        return false;
    }
}
