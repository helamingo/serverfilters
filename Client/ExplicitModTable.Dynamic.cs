using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.ServerFilters.Client;

/// <summary>
/// Runtime merge of Mods rows appended to the client's dat tables by other LECE mods (content
/// registry / .merged-cache). Stock rows come from the compressed explicit_mods.tsv; appended rows
/// (Mods table row index >= stock count) are grouped by Stats.Id and get a tier by Level within
/// their ModType family. Unknown stats still land in Custom / Other.
/// </summary>
sealed partial class ExplicitModTable
{
    sealed record DynamicMod(string Name, List<string> Stats, bool Summoner,
        HashSet<int> Classes, int Level, string Family);

    /// <summary>
    /// Merges appended Mods rows into the live table. Call once after the client tables are ready;
    /// returns the number of dynamic group entries added.
    /// </summary>
    public int RefreshDynamic(IDatTableService? datTables, Action<string>? log = null)
    {
        if (_dynamicLoaded || datTables is null) return _dynamicEntries.Count;
        try
        {
            if (_stockModRows < 0) return 0;
            IDatTable? mods = datTables.GetTable("Mods", "English") ?? datTables.GetTable("Mods");
            if (mods is null) return 0;
            if (mods.RowCount <= _stockModRows)
            {
                _dynamicLoaded = true;
                log?.Invoke($"dynamic explicit mods: stock rows {_stockModRows}, none appended");
                return 0;
            }
            IDatTable? tags = datTables.GetTable("Tags");
            IDatTable? stats = datTables.GetTable("Stats");
            if (tags is null || stats is null) return 0;
            string[] tagNames = new string[tags.RowCount];
            for (int i = 0; i < tagNames.Length; i++)
                tagNames[i] = tags.GetRow(i).GetString("Id");
            var statNames = new Dictionary<int, string>();
            string StatName(ulong row)
            {
                if (row >= (ulong)stats.RowCount) return "";
                int key = (int)row;
                if (!statNames.TryGetValue(key, out string? value))
                    statNames[key] = value = stats.GetRow(key).GetString("Id");
                return value;
            }

            var raw = new List<DynamicMod>();
            for (int r = _stockModRows; r < mods.RowCount; r++)
            {
                IDatRow row = mods.GetRow(r);
                int generation = row.GetInt32("GenerationType");
                if (generation is not (1 or 2)) continue;
                string name = (row.GetString("Name") ?? "").Trim();
                if (name.Length == 0 || _stockNames.Contains(name)) continue;
                IReadOnlyList<ulong> tagRows = row.GetForeignRowArray("SpawnWeight_TagsKeys");
                IReadOnlyList<int> weights = row.GetInt32Array("SpawnWeight_Values");
                var positiveTags = new List<string>();
                for (int i = 0; i < tagRows.Count && i < weights.Count; i++)
                {
                    if (weights[i] <= 0 || tagRows[i] >= (ulong)tagNames.Length) continue;
                    string tag = tagNames[(int)tagRows[i]];
                    if (tag.Length > 0) positiveTags.Add(tag);
                }
                if (positiveTags.Count == 0) continue;
                var classes = new HashSet<int>();
                foreach (string tag in positiveTags)
                    foreach (int cls in ResolveDynamicTag(tag)) classes.Add(cls);
                if (classes.Count == 0) continue;
                var statIds = new List<string>();
                for (int k = 1; k <= 8; k++)
                {
                    if (row.GetForeignRow("StatsKey" + k) is not ulong statRow) continue;
                    string id = StatName(statRow);
                    if (id.Length > 0) statIds.Add(id);
                }
                if (statIds.Count == 0) continue;
                int level = row.GetInt32("Level");
                ulong? modType = row.GetForeignRow("ModTypeKey");
                string family = modType is ulong mt && mt != ulong.MaxValue
                    ? "mt:" + mt
                    : "st:" + string.Join("|", statIds.OrderBy(s => s, StringComparer.Ordinal));
                raw.Add(new DynamicMod(name, statIds, positiveTags.Contains("abyss_jewel_summoner"),
                    classes, level, family));
            }
            if (raw.Count == 0)
            {
                _dynamicLoaded = true;
                log?.Invoke($"dynamic explicit mods: appended rows {mods.RowCount - _stockModRows}, usable 0");
                return 0;
            }
            var tiersByFamily = raw.GroupBy(m => m.Family, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Select(m => m.Level).Distinct()
                    .OrderByDescending(l => l)
                    .Select((level, index) => (level, tier: Math.Min(index + 1, MaxTier)))
                    .ToDictionary(p => p.level, p => p.tier), StringComparer.Ordinal);
            int added = 0;
            foreach (var nameGroup in raw.GroupBy(m => m.Name, StringComparer.Ordinal))
            {
                if (nameGroup.Count() > 1) continue;
                DynamicMod mod = nameGroup.First();
                int tier = tiersByFamily[mod.Family][mod.Level];
                var groups = ClassifyDynamicStats(mod.Stats, mod.Summoner);
                groups.Add(CustomGroup);
                int[] classes = [.. mod.Classes.OrderBy(c => c)];
                foreach (int group in groups)
                {
                    _dynamicEntries.Add(new Entry(mod.Name, [(byte)group], [(tier, classes)]));
                    added++;
                }
            }
            _dynamicLoaded = true;
            _cache.Clear();
            log?.Invoke($"dynamic explicit mods: {raw.Count} mod(s), {added} entries");
            return added;
        }
        catch (Exception e)
        {
            log?.Invoke($"dynamic explicit mods failed: {e.Message}");
            return 0;
        }
    }

    static int[] ResolveDynamicTag(string tag)
    {
        tag = StripInfluenceSuffix(tag);
        return tag switch
        {
            "helmet" => [26], "body_armour" => [25], "gloves" => [23], "boots" => [24],
            "ring" => [6], "amulet" => [5], "belt" => [22], "quiver" => [21],
            "shield" => [27], "wand" => [9], "sceptre" => [33], "staff" => [15],
            "warstaff" => [58], "claw" => [7], "dagger" => [8], "rune_dagger" => [57],
            "sword" => [10, 11], "axe" => [12], "mace" => [13], "2h_sword" => [16],
            "2h_axe" => [17], "2h_mace" => [18], "bow" => [14],
            "weapon" => [7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 33, 38, 57, 58],
            "one_hand_weapon" => [7, 8, 9, 10, 11, 12, 13, 33, 57],
            "two_hand_weapon" => [14, 15, 16, 17, 18, 58],
            "armour" or "str_armour" or "dex_armour" or "int_armour"
                or "str_dex_armour" or "str_int_armour" or "dex_int_armour" => [23, 24, 25, 26, 27],
            "str_dex_int_armour" => [25], "ward_armour" => [23, 24, 26],
            "weapon_can_roll_minion_modifiers" => [9],
            "focus_can_roll_minion_modifiers" => [27],
            "ring_can_roll_minion_modifiers" or "unset_ring" => [6],
            "fishing_rod" => [38], "jewel" => [42],
            "abyss_jewel" or "abyss_jewel_summoner" => [51],
            _ => [],
        };
    }

    static string StripInfluenceSuffix(string tag)
    {
        if (tag.EndsWith("_elder", StringComparison.Ordinal)) return tag[..^6];
        if (tag.EndsWith("_shaper", StringComparison.Ordinal)) return tag[..^7];
        if (tag.EndsWith("_adjudicator", StringComparison.Ordinal)) return tag[..^12];
        if (tag.EndsWith("_eyrie", StringComparison.Ordinal)) return tag[..^6];
        if (tag.EndsWith("_basilisk", StringComparison.Ordinal)) return tag[..^9];
        if (tag.EndsWith("_crusader", StringComparison.Ordinal)) return tag[..^9];
        return tag;
    }

    static HashSet<int> ClassifyDynamicStats(List<string> stats, bool summoner)
    {
        var groups = new HashSet<int>();
        foreach (string stat in stats)
        {
            if (stat.Contains("minion", StringComparison.Ordinal)
                || stat.StartsWith("spectres_", StringComparison.Ordinal))
            {
                ClassifyDynamicMinionStat(stat, summoner, groups);
                continue;
            }
            ClassifyDynamicNormalStat(stat, groups);
        }
        return groups;
    }

    static void ClassifyDynamicMinionStat(string stat, bool summoner, HashSet<int> groups)
    {
        groups.Add(28);
        bool matched = false;
        int? added = stat switch
        {
            _ when stat.Contains("minion_global_minimum_added_physical", StringComparison.Ordinal)
                || stat.Contains("minion_global_maximum_added_physical", StringComparison.Ordinal)
                => 55,
            _ when stat.Contains("minion_global_minimum_added_fire", StringComparison.Ordinal)
                || stat.Contains("minion_global_maximum_added_fire", StringComparison.Ordinal)
                => 56,
            _ when stat.Contains("minion_global_minimum_added_cold", StringComparison.Ordinal)
                || stat.Contains("minion_global_maximum_added_cold", StringComparison.Ordinal)
                => 57,
            _ when stat.Contains("minion_global_minimum_added_lightning", StringComparison.Ordinal)
                || stat.Contains("minion_global_maximum_added_lightning", StringComparison.Ordinal)
                => 58,
            _ when stat.Contains("minion_global_minimum_added_chaos", StringComparison.Ordinal)
                || stat.Contains("minion_global_maximum_added_chaos", StringComparison.Ordinal)
                => 59,
            _ => null,
        };
        if (added is int addedGroup)
        {
            groups.Add(summoner ? addedGroup : 46);
            matched = true;
        }
        if (stat.Contains("minion_damage", StringComparison.Ordinal)
            || stat.Contains("minion_chance_to_deal_double_damage", StringComparison.Ordinal))
        {
            groups.Add(46);
            matched = true;
        }
        if (stat.Contains("minion_attack_speed", StringComparison.Ordinal)
            || stat.Contains("minion_cast_speed", StringComparison.Ordinal)
            || stat.Contains("minion_attack_and_cast_speed", StringComparison.Ordinal)
            || stat.Contains("cast_speed_for_minion_skills", StringComparison.Ordinal))
        {
            groups.Add(47);
            matched = true;
        }
        if (stat.Contains("minion_maximum_life", StringComparison.Ordinal)
            || stat.Contains("minion_life", StringComparison.Ordinal)
            || stat.Contains("minions_recover", StringComparison.Ordinal))
        {
            groups.Add(48);
            matched = true;
        }
        if (stat.Contains("minion_elemental_resistance", StringComparison.Ordinal)
            || stat.Contains("minion_chaos_resistance", StringComparison.Ordinal)
            || stat.Contains("minion_maximum_all_elemental_resistances", StringComparison.Ordinal)
            || stat.Contains("spectres_base_maximum_all_resistances", StringComparison.Ordinal))
        {
            groups.Add(49);
            matched = true;
        }
        if (stat.Contains("minion_critical", StringComparison.Ordinal)
            || stat.Contains("spectres_additional_base_critical", StringComparison.Ordinal))
        {
            groups.Add(50);
            matched = true;
        }
        if (stat.Contains("minion_movement_speed", StringComparison.Ordinal))
        {
            groups.Add(51);
            matched = true;
        }
        if (stat.Contains("minion_additional_physical_damage_reduction", StringComparison.Ordinal)
            || stat.Contains("minion_block", StringComparison.Ordinal)
            || stat.Contains("minion_evasion", StringComparison.Ordinal))
        {
            groups.Add(52);
            matched = true;
        }
        if (stat.Contains("minion_skill_gem_level", StringComparison.Ordinal)
            || stat.Contains("socketed_minion_gem_level", StringComparison.Ordinal))
        {
            groups.Add(53);
            matched = true;
        }
        if (stat.Contains("minions_chance_to_poison_on_hit", StringComparison.Ordinal))
        {
            groups.Add(MinionAilmentsGroup);
            groups.Add(MinionPoisonGroup);
            matched = true;
        }
        if (stat.Contains("minion_chance_to_ignite", StringComparison.Ordinal))
        {
            groups.Add(MinionAilmentsGroup);
            groups.Add(MinionIgniteGroup);
            matched = true;
        }
        if (stat.Contains("minion_bleed_on_hit", StringComparison.Ordinal))
        {
            groups.Add(MinionAilmentsGroup);
            groups.Add(MinionBleedGroup);
            matched = true;
        }
        if (!matched) groups.Add(54);
    }

    static void ClassifyDynamicNormalStat(string stat, HashSet<int> groups)
    {
        if (stat.Contains("resistance", StringComparison.Ordinal))
        {
            bool any = false;
            if (stat.Contains("chaos", StringComparison.Ordinal)) { groups.Add(14); any = true; }
            if (stat.Contains("fire", StringComparison.Ordinal)) { groups.Add(11); any = true; }
            if (stat.Contains("cold", StringComparison.Ordinal)) { groups.Add(12); any = true; }
            if (stat.Contains("lightning", StringComparison.Ordinal)) { groups.Add(13); any = true; }
            if (stat.Contains("all_", StringComparison.Ordinal)
                || stat.Contains("elemental", StringComparison.Ordinal))
            {
                groups.Add(11); groups.Add(12); groups.Add(13); any = true;
            }
            if (!any) any = true;
            groups.Add(10);
            return;
        }
        if (stat.Contains("life", StringComparison.Ordinal))
        {
            bool recovery = stat.Contains("regen", StringComparison.Ordinal)
                || stat.Contains("leech", StringComparison.Ordinal)
                || stat.Contains("recovery", StringComparison.Ordinal);
            groups.Add(recovery ? 1 : 0);
        }
        if (stat.Contains("mana", StringComparison.Ordinal)) groups.Add(7);
        if (stat.Contains("energy_shield", StringComparison.Ordinal)) groups.Add(2);
        if (stat.Contains("_ward", StringComparison.Ordinal)
            || stat.StartsWith("ward_", StringComparison.Ordinal)) groups.Add(WardGroup);
        if (stat.Contains("armour", StringComparison.Ordinal)
            || stat.Contains("armor", StringComparison.Ordinal)) groups.Add(3);
        if (stat.Contains("evasion", StringComparison.Ordinal)) groups.Add(4);
        if (stat.Contains("block", StringComparison.Ordinal)) groups.Add(5);
        if (stat.Contains("suppress", StringComparison.Ordinal)) groups.Add(6);
        if (stat.Contains("strength", StringComparison.Ordinal)
            || stat.Contains("dexterity", StringComparison.Ordinal)
            || stat.Contains("intelligence", StringComparison.Ordinal)
            || stat.Contains("all_attributes", StringComparison.Ordinal)) groups.Add(8);
        if (stat.Contains("movement_speed", StringComparison.Ordinal)
            || stat.Contains("movement_velocity", StringComparison.Ordinal)) groups.Add(9);
        if (stat.Contains("attack_speed", StringComparison.Ordinal)) groups.Add(15);
        if (stat.Contains("cast_speed", StringComparison.Ordinal)) groups.Add(16);
        if (stat.Contains("critical_strike_chance", StringComparison.Ordinal))
        {
            groups.Add(17);
            groups.Add(43);
        }
        if (stat.Contains("critical_strike_multiplier", StringComparison.Ordinal))
        {
            groups.Add(17);
            groups.Add(44);
        }
        if (stat.Contains("critical", StringComparison.Ordinal)) groups.Add(17);
        if (stat.Contains("accuracy", StringComparison.Ordinal)) groups.Add(18);
        if (stat.Contains("rarity", StringComparison.Ordinal)) groups.Add(19);
        if (stat.Contains("physical_damage", StringComparison.Ordinal))
        {
            groups.Add(20);
            groups.Add(stat.Contains("local", StringComparison.Ordinal) ? 31 : 20);
            if (stat.Contains("added", StringComparison.Ordinal)
                || stat.Contains("minimum", StringComparison.Ordinal)) groups.Add(32);
        }
        if (stat.Contains("fire_damage", StringComparison.Ordinal))
        {
            groups.Add(21);
            groups.Add(stat.Contains("added", StringComparison.Ordinal) ? 34
                : stat.Contains("fire_damage_+%", StringComparison.Ordinal) ? 33 : -1);
        }
        if (stat.Contains("cold_damage", StringComparison.Ordinal))
        {
            groups.Add(22);
            groups.Add(stat.Contains("added", StringComparison.Ordinal) ? 36
                : stat.Contains("cold_damage_+%", StringComparison.Ordinal) ? 35 : -1);
        }
        if (stat.Contains("lightning_damage", StringComparison.Ordinal))
        {
            groups.Add(23);
            groups.Add(stat.Contains("added", StringComparison.Ordinal) ? 38
                : stat.Contains("lightning_damage_+%", StringComparison.Ordinal) ? 37 : -1);
        }
        if (stat.Contains("elemental_damage", StringComparison.Ordinal))
        {
            groups.Add(24);
            if (stat.Contains("added", StringComparison.Ordinal)) groups.Add(42);
            if (stat.Contains("increased", StringComparison.Ordinal)
                || stat.Contains("elemental_damage_+%", StringComparison.Ordinal)) groups.Add(41);
        }
        if (stat.Contains("chaos_damage", StringComparison.Ordinal))
        {
            groups.Add(25);
            groups.Add(stat.Contains("added", StringComparison.Ordinal) ? 40
                : stat.Contains("chaos_damage_+%", StringComparison.Ordinal) ? 39 : -1);
        }
        if (stat.Contains("spell_damage", StringComparison.Ordinal)) groups.Add(26);
        if (stat.Contains("damage_over_time", StringComparison.Ordinal)) groups.Add(27);
        if (stat.Contains("gem_level", StringComparison.Ordinal))
        {
            groups.Add(29);
            if (stat.Contains("local_socketed_", StringComparison.Ordinal))
                groups.Add(SocketedGemLevelsGroup);
            if (stat.Contains("spell", StringComparison.Ordinal))
                groups.Add(SpellGemLevelsGroup);
            if (stat.Contains("fire", StringComparison.Ordinal)
                || stat.Contains("cold", StringComparison.Ordinal)
                || stat.Contains("lightning", StringComparison.Ordinal))
                groups.Add(ElementalGemLevelsGroup);
            if (stat.Contains("chaos", StringComparison.Ordinal))
                groups.Add(ChaosGemLevelsGroup);
            if (stat.Contains("physical", StringComparison.Ordinal))
                groups.Add(PhysicalGemLevelsGroup);
            if (stat.Contains("melee", StringComparison.Ordinal)
                || stat.Contains("bow", StringComparison.Ordinal)
                || stat.Contains("trap", StringComparison.Ordinal)
                || stat.Contains("mine", StringComparison.Ordinal)
                || stat.Contains("attack", StringComparison.Ordinal))
                groups.Add(AttackGemLevelsGroup);
            if (stat.Contains("support_gem_level", StringComparison.Ordinal)
                || stat.Contains("aura_gem_level", StringComparison.Ordinal)
                || stat.Contains("curse_gem_level", StringComparison.Ordinal)
                || stat.Contains("active_skill_gem_level", StringComparison.Ordinal))
                groups.Add(SupportAuraGemLevelsGroup);
        }
        groups.Remove(-1);
    }
}
