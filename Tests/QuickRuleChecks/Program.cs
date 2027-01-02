using System.Reflection;
using LocalExile.Client.Sdk.Engine;
using LocalExile.Mods.ServerFilters;
using LocalExile.Mods.ServerFilters.Client;

static void Assert(bool cond, string msg)
{
    if (!cond) throw new Exception("ASSERT FAILED: " + msg);
    Console.WriteLine("ok: " + msg);
}

Type t = typeof(ServerFiltersClientMod);
object mod = Activator.CreateInstance(t)!;
const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

void Set(string name, object? value) => t.GetField(name, Instance)!.SetValue(mod, value);
object? Get(string name) => t.GetField(name, Instance)!.GetValue(mod);

string Build(string? rarity = null) =>
    (string)t.GetMethod("BuildQuickRuleText", Instance)!.Invoke(mod,
        [rarity ?? (string)t.GetMethod("CurrentQuickRarityCondition", Instance)!.Invoke(mod, null)!])!;

void ResetQuick()
{
    Set("_quickHide", true);
    Set("_quickClassMask", 1UL << 19);
    Set("_quickRarityIndex", 0);
    Set("_quickBase", "");
    Set("_quickItemLevelMin", 0);
    Set("_quickItemLevelMax", 0);
    Set("_quickQualityMin", 0);
    Set("_quickQualityMax", 0);
    Set("_quickSocketsMin", 0);
    Set("_quickSocketsMax", 0);
    Set("_quickLinksMin", 0);
    Set("_quickLinksMax", 0);
    Set("_quickStackMin", 0);
    Set("_quickStackMax", 0);
    Set("_quickCorrupted", false);
    Set("_quickIdentified", 0);
    Set("_quickMirrored", false);
    Set("_quickFractured", false);
    Set("_quickSynthesised", false);
    Set("_quickEnchanted", false);
    Set("_quickInfluenceMask", 0);
    Set("_quickSocketGroup", "");
    Set("_quickSocketColors", "");
    Set("_quickSpecialMask", 0);
    var extraMinReset = (int[])Get("_quickExtraMin")!;
    var extraMaxReset = (int[])Get("_quickExtraMax")!;
    Array.Clear(extraMinReset, 0, extraMinReset.Length);
    Array.Clear(extraMaxReset, 0, extraMaxReset.Length);
    Set("_quickMapTierMin", 0);
    Set("_quickMapTierMax", 0);
    Set("_quickGemLevelMin", 0);
    Set("_quickGemLevelMax", 0);
    Set("_quickGemType", "");
    Set("_quickAreaLevelMin", 0);
    Set("_quickAreaLevelMax", 0);
    Set("_quickDropLevelMin", 0);
    Set("_quickDropLevelMax", 0);
    Set("_quickWidthMin", 0);
    Set("_quickWidthMax", 0);
    Set("_quickHeightMin", 0);
    Set("_quickHeightMax", 0);
    ((System.Collections.IList)Get("_quickMods")!).Clear();
}

(bool ok, PropertyInfo[] fields, object? box, string text) Parse(string input)
{
    object?[] args = [input, null];
    bool ok = (bool)t.GetMethod("TryParseQuickRule", Instance)!.Invoke(mod, args)!;
    object? fields = args[1];
    PropertyInfo[] fi = fields is null
        ? []
        : fields.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
    return (ok, fi, fields, input);
}

object? FieldVal((bool ok, PropertyInfo[] fields, object? box, string text) p, string name) =>
    p.box is null ? null : p.fields.First(f => f.Name == name).GetValue(p.box);

// Class table sanity.
var classes = (string[])t.GetField("QuickClasses", Static)!.GetValue(null)!;
Console.WriteLine("classes[19]=" + classes[19]);
Assert(classes[19] == "Body Armours", "QuickClasses[19] is Body Armours");

// Influence: multi + None, round-trip.
ResetQuick();
int bit(int i) => 1 << i;
Set("_quickInfluenceMask", bit(0) | bit(1));
string txt = Build();
Console.WriteLine(txt.Replace("\n", " | "));
Assert(txt.Contains("    HasInfluence Shaper Elder"), "build multi influence condition");
(bool ok, PropertyInfo[] fields, object? box, string text) p = Parse(txt);
Assert(p.ok, "parse multi influence quick rule");
Assert((int)FieldVal(p, "InfluenceMask")! == (bit(0) | bit(1)), "parsed influence mask matches");
ResetQuick();
t.GetMethod("ApplyQuickRuleFields", Instance)!.Invoke(mod, [p.box]);
Assert(Build() == txt, "round-trip multi influence text");
Assert((int)Get("_quickInfluenceMask")! == (bit(0) | bit(1)), "ApplyQuickRuleFields sets influence mask");

ResetQuick();
Set("_quickInfluenceMask", 1 << 6);
txt = Build();
Assert(txt.Contains("    HasInfluence None"), "build HasInfluence None");
p = Parse(txt);
Assert(p.ok && (int)FieldVal(p, "InfluenceMask")! == (1 << 6), "parse HasInfluence None");

// SocketGroup, MapTier, GemLevel round-trip.
ResetQuick();
Set("_quickSocketGroup", "rgb");
Set("_quickMapTierMin", 15);
Set("_quickGemLevelMin", 20);
txt = Build();
Console.WriteLine(txt.Replace("\n", " | "));
Assert(txt.Contains("    SocketGroup \"RGB\""), "build SocketGroup RGB normalized");
Assert(txt.Contains("    MapTier >= 15"), "build MapTier >= 15");
Assert(txt.Contains("    GemLevel >= 20"), "build GemLevel >= 20");
p = Parse(txt);
Assert(p.ok, "parse socket/map/gem quick rule");
Assert((string)FieldVal(p, "SocketGroup")! == "RGB", "parsed SocketGroup RGB");
Assert((int)FieldVal(p, "MapTierMin")! == 15, "parsed MapTierMin 15");
Assert((int)FieldVal(p, "GemLevelMin")! == 20, "parsed GemLevelMin 20");
ResetQuick();
t.GetMethod("ApplyQuickRuleFields", Instance)!.Invoke(mod, [p.box]);
Assert(Build() == txt, "round-trip socket/map/gem text");
Assert((string)Get("_quickSocketGroup")! == "RGB", "ApplyQuickRuleFields sets SocketGroup");

// State fields: Identified tri-state and toggles, round-trip + preview.
ResetQuick();
Set("_quickIdentified", 2);
Set("_quickCorrupted", true);
Set("_quickMirrored", true);
Set("_quickFractured", true);
Set("_quickSynthesised", true);
Set("_quickEnchanted", true);
txt = Build();
Console.WriteLine(txt.Replace("\n", " | "));
Assert(txt.Contains("    Corrupted True"), "build Corrupted True");
Assert(txt.Contains("    Identified False"), "build Identified False");
Assert(txt.Contains("    Mirrored True"), "build Mirrored True");
Assert(txt.Contains("    FracturedItem True"), "build FracturedItem True");
Assert(txt.Contains("    SynthesisedItem True"), "build SynthesisedItem True");
Assert(txt.Contains("    AnyEnchantment True"), "build AnyEnchantment True");
p = Parse(txt);
Assert(p.ok, "parse state quick rule");
Assert((int)FieldVal(p, "Identified")! == 2, "parsed Identified False");
Assert((bool)FieldVal(p, "Mirrored")!, "parsed Mirrored");
Assert((bool)FieldVal(p, "Fractured")!, "parsed Fractured");
Assert((bool)FieldVal(p, "Synthesised")!, "parsed Synthesised");
Assert((bool)FieldVal(p, "Enchanted")!, "parsed Enchanted");
Assert((bool)FieldVal(p, "Corrupted")!, "parsed Corrupted");
ResetQuick();
t.GetMethod("ApplyQuickRuleFields", Instance)!.Invoke(mod, [p.box]);
Assert(Build() == txt, "round-trip state text");
Assert((int)Get("_quickIdentified")! == 2, "ApplyQuickRuleFields sets Identified");
Assert((bool)Get("_quickMirrored")! && (bool)Get("_quickFractured")!
    && (bool)Get("_quickSynthesised")! && (bool)Get("_quickEnchanted")!,
    "ApplyQuickRuleFields sets state toggles");
string preview = (string)t.GetMethod("QuickRulePreviewText", Instance)!.Invoke(mod, [""])!;
Console.WriteLine("preview: " + preview);
Assert(preview.Contains("Unidentified") && preview.Contains("Mirrored") && preview.Contains("Fractured")
    && preview.Contains("Synthesised") && preview.Contains("Enchanted"),
    "preview shows state labels");

ResetQuick();
Set("_quickIdentified", 1);
txt = Build();
Assert(txt.Contains("    Identified True"), "build Identified True");
Assert(!txt.Contains("Identified False"), "Identified True emits no False line");
p = Parse(txt);
Assert(p.ok && (int)FieldVal(p, "Identified")! == 1, "parse Identified True");

// AreaLevel, DropLevel, Width, Height round-trip + preview.
ResetQuick();
Set("_quickAreaLevelMin", 13);
Set("_quickDropLevelMin", 62);
Set("_quickWidthMin", 2);
Set("_quickHeightMin", 3);
txt = Build();
Console.WriteLine(txt.Replace("\n", " | "));
Assert(txt.Contains("    AreaLevel >= 13"), "build AreaLevel >= 13");
Assert(txt.Contains("    DropLevel >= 62"), "build DropLevel >= 62");
Assert(txt.Contains("    Width >= 2"), "build Width >= 2");
Assert(txt.Contains("    Height >= 3"), "build Height >= 3");
p = Parse(txt);
Assert(p.ok, "parse item-shape quick rule");
Assert((int)FieldVal(p, "AreaLevelMin")! == 13, "parsed AreaLevelMin 13");
Assert((int)FieldVal(p, "DropLevelMin")! == 62, "parsed DropLevelMin 62");
Assert((int)FieldVal(p, "WidthMin")! == 2, "parsed WidthMin 2");
Assert((int)FieldVal(p, "HeightMin")! == 3, "parsed HeightMin 3");
ResetQuick();
t.GetMethod("ApplyQuickRuleFields", Instance)!.Invoke(mod, [p.box]);
Assert(Build() == txt, "round-trip item-shape text");
Assert((int)Get("_quickAreaLevelMin")! == 13 && (int)Get("_quickDropLevelMin")! == 62
    && (int)Get("_quickWidthMin")! == 2 && (int)Get("_quickHeightMin")! == 3,
    "ApplyQuickRuleFields sets shape fields");
preview = (string)t.GetMethod("QuickRulePreviewText", Instance)!.Invoke(mod, [""])!;
Console.WriteLine("preview: " + preview);
Assert(preview.Contains("AreaLevel >= 13") && preview.Contains("DropLevel >= 62")
    && preview.Contains("Width >= 2") && preview.Contains("Height >= 3"),
    "preview shows shape labels");
ResetQuick();
txt = Build();
Assert(!txt.Contains("AreaLevel") && !txt.Contains("DropLevel") && !txt.Contains("Width") && !txt.Contains("Height"),
    "zero shape fields emit no conditions");

// Ranges and comparison operators (min/max bounds).
ResetQuick();
Set("_quickItemLevelMin", 84);
Set("_quickItemLevelMax", 86);
Set("_quickQualityMin", 15);
Set("_quickQualityMax", 25);
Set("_quickSocketsMin", 2);
Set("_quickSocketsMax", 6);
Set("_quickLinksMin", 3);
Set("_quickLinksMax", 5);
Set("_quickStackMin", 2);
Set("_quickStackMax", 20);
Set("_quickMapTierMin", 14);
Set("_quickMapTierMax", 16);
Set("_quickGemLevelMin", 15);
Set("_quickGemLevelMax", 21);
Set("_quickAreaLevelMin", 60);
Set("_quickAreaLevelMax", 70);
Set("_quickDropLevelMin", 50);
Set("_quickDropLevelMax", 62);
Set("_quickWidthMin", 2);
Set("_quickWidthMax", 2);
Set("_quickHeightMin", 3);
Set("_quickHeightMax", 4);
txt = Build();
Console.WriteLine(txt.Replace("\n", " | "));
Assert(txt.Contains("    ItemLevel >= 84\n    ItemLevel <= 86"), "build ItemLevel range");
Assert(txt.Contains("    Quality >= 15\n    Quality <= 25"), "build Quality range");
Assert(txt.Contains("    Sockets >= 2\n    Sockets <= 6"), "build Sockets range");
Assert(txt.Contains("    LinkedSockets >= 3\n    LinkedSockets <= 5"), "build LinkedSockets range");
Assert(txt.Contains("    StackSize >= 2\n    StackSize <= 20"), "build StackSize range");
Assert(txt.Contains("    MapTier >= 14\n    MapTier <= 16"), "build MapTier range");
Assert(txt.Contains("    GemLevel >= 15\n    GemLevel <= 21"), "build GemLevel range");
Assert(txt.Contains("    AreaLevel >= 60\n    AreaLevel <= 70"), "build AreaLevel range");
Assert(txt.Contains("    DropLevel >= 50\n    DropLevel <= 62"), "build DropLevel range");
Assert(txt.Contains("    Width >= 2\n    Width <= 2"), "build Width exact range");
Assert(txt.Contains("    Height >= 3\n    Height <= 4"), "build Height range");
p = Parse(txt);
Assert(p.ok, "parse all ranges quick rule");
Assert((int)FieldVal(p, "ItemLevelMin")! == 84 && (int)FieldVal(p, "ItemLevelMax")! == 86, "parsed ItemLevel range");
Assert((int)FieldVal(p, "MapTierMin")! == 14 && (int)FieldVal(p, "MapTierMax")! == 16, "parsed MapTier range");
Assert((int)FieldVal(p, "WidthMin")! == 2 && (int)FieldVal(p, "WidthMax")! == 2, "parsed Width range");
Assert((int)FieldVal(p, "HeightMin")! == 3 && (int)FieldVal(p, "HeightMax")! == 4, "parsed Height range");
ResetQuick();
t.GetMethod("ApplyQuickRuleFields", Instance)!.Invoke(mod, [p.box]);
Assert(Build() == txt, "ranges round-trip");
preview = (string)t.GetMethod("QuickRulePreviewText", Instance)!.Invoke(mod, [""])!;
Assert(preview.Contains("ItemLevel 84-86") && preview.Contains("Width = 2")
    && preview.Contains("MapTier 14-16"), "preview formats ranges and equality");
Assert(t.GetMethod("QuickRuleInputError", Instance)!.Invoke(mod, null) is null,
    "valid ranges pass QuickRuleInputError");

// Max-only and equality forms parse from text.
ResetQuick();
txt = "Hide\n    Class \"Body Armours\"\n    MapTier <= 10\n    ItemLevel = 85\n    Quality <= 20";
p = Parse(txt);
Assert(p.ok, "parse max-only and equality quick rule");
Assert((int)FieldVal(p, "MapTierMin")! == 0 && (int)FieldVal(p, "MapTierMax")! == 10, "parsed MapTier max only");
Assert((int)FieldVal(p, "ItemLevelMin")! == 85 && (int)FieldVal(p, "ItemLevelMax")! == 85, "parsed ItemLevel equality");
Assert((int)FieldVal(p, "QualityMin")! == 0 && (int)FieldVal(p, "QualityMax")! == 20, "parsed Quality max only");
ResetQuick();
t.GetMethod("ApplyQuickRuleFields", Instance)!.Invoke(mod, [p.box]);
txt = Build();
Assert(txt.Contains("    MapTier <= 10") && !txt.Contains("MapTier >="), "max-only builds <= only");
Assert(txt.Contains("    ItemLevel >= 85\n    ItemLevel <= 85"), "equality builds both bounds");
Assert(txt.Contains("    Quality <= 20") && !txt.Contains("Quality >="), "Quality max-only builds <=");

// Min > max validation.
ResetQuick();
Set("_quickMapTierMin", 16);
Set("_quickMapTierMax", 14);
string? rangeError = (string?)t.GetMethod("QuickRuleInputError", Instance)!.Invoke(mod, null);
Assert(rangeError is not null && rangeError.Contains("Map tier"), "QuickRuleInputError rejects inverted range");
ResetQuick();
Set("_quickDropLevelMin", 70);
Set("_quickDropLevelMax", 60);
rangeError = (string?)t.GetMethod("QuickRuleInputError", Instance)!.Invoke(mod, null);
Assert(rangeError is not null && rangeError.Contains("Drop level"), "QuickRuleInputError rejects Drop level range");

// Multiple classes and base types round-trip.
ResetQuick();
Set("_quickClassMask", (1UL << 19) | (1UL << 18));
txt = Build();
Console.WriteLine(txt.Replace("\n", " | "));
Assert(txt.Contains("    Class \"Helmets\" \"Body Armours\""), "build multi-class condition in QuickClasses order");
p = Parse(txt);
Assert(p.ok, "parse multi-class quick rule");
Assert((ulong)FieldVal(p, "ClassMask")! == ((1UL << 19) | (1UL << 18)), "parsed ClassMask");
ResetQuick();
t.GetMethod("ApplyQuickRuleFields", Instance)!.Invoke(mod, [p.box]);
Assert(Build() == txt, "round-trip multi-class text");
Assert((ulong)Get("_quickClassMask")! == ((1UL << 19) | (1UL << 18)), "ApplyQuickRuleFields sets ClassMask");
preview = (string)t.GetMethod("QuickRulePreviewText", Instance)!.Invoke(mod, [""])!;
Assert(preview.Contains("Class \"Helmets\" \"Body Armours\""), "preview shows multi-class condition");

ResetQuick();
Set("_quickBase", "Astral Plate, Hubris Circlet");
txt = Build();
Console.WriteLine(txt.Replace("\n", " | "));
Assert(txt.Contains("    BaseType \"Astral Plate\" \"Hubris Circlet\""), "build multi-base condition");
Assert(!txt.Contains("Class "), "base list replaces class condition");
p = Parse(txt);
Assert(p.ok, "parse multi-base quick rule");
Assert((string)FieldVal(p, "Base")! == "Astral Plate, Hubris Circlet", "parsed base list");
ResetQuick();
t.GetMethod("ApplyQuickRuleFields", Instance)!.Invoke(mod, [p.box]);
Assert(Build() == txt, "round-trip multi-base text");
Assert((string)Get("_quickBase")! == "Astral Plate, Hubris Circlet", "ApplyQuickRuleFields sets base list");

// Multi-class explicit mod condition: union names build and parse back.
Type emt = t.Assembly.GetType("LocalExile.Mods.ServerFilters.Client.ExplicitModTable")!;
object emtInstance = emt.GetProperty("Instance", Static)!.GetValue(null)!;
ulong twoBodies = (1UL << 19) | (1UL << 18);
string lifeCond = (string)emt.GetMethod("BuildCondition", [typeof(ulong), typeof(int), typeof(int)])!
    .Invoke(emtInstance, [twoBodies, 0, 1])!;
Assert(lifeCond.StartsWith("HasExplicitMod \""), "multi-class explicit mod condition built");
Console.WriteLine("lifeCond=" + lifeCond);
string ruleWithMod = "Hide\n    Class \"Helmets\" \"Body Armours\"\n    " + lifeCond;
p = Parse(ruleWithMod);
Assert(p.ok, "parse multi-class explicit mod quick rule");
object? modsArr = FieldVal(p, "Mods");
Assert(modsArr is not null && ((Array)modsArr!).Length == 1, "parsed one explicit mod condition");

// Parser rejects invalid influence and empty color group.
ResetQuick();
Assert(!Parse("Hide\n    Class \"Body Armours\"\n    HasInfluence Foo").ok, "parse rejects unknown influence");
Assert(!Parse("Hide\n    Class \"Body Armours\"\n    SocketGroup \"\"").ok, "parse rejects empty socket group");
Assert(!Parse("Hide\n    Class \"Body Armours\"\n    SocketGroup \"XYZ\"").ok, "parse rejects invalid colors");
Assert(!Parse("Hide\n    Class \"Body Armours\"\n    Split True").ok, "parse leaves unsupported Split condition raw");

// Normalization only keeps allowed socket colors and caps length.
MethodInfo norm = t.GetMethod("NormalizeSocketGroup", Static)!;
Console.WriteLine("norm(RGBWA12gxyz)=" + norm.Invoke(null, ["RGBWA12gxyz"]));
Assert((string)norm.Invoke(null, ["rgbw"])! == "RGBW", "NormalizeSocketGroup uppercase RGBW");
Assert(((string)norm.Invoke(null, ["RRGGBBWW"])!).Length == 6, "NormalizeSocketGroup caps 6 colors");
Assert((string)norm.Invoke(null, ["xyz123"])! == "", "NormalizeSocketGroup drops invalid chars");

// Rule list tools: duplicate + enable/disable all + persistence.
var custom = new FilterCustomization();
custom.Rules.Add(new UserFilterRule { Text = "Hide\n    BaseType \"A\"", Enabled = true });
custom.Rules.Add(new UserFilterRule { Text = "Show\n    BaseType \"B\"", Enabled = false });
custom.Rules.Add(new UserFilterRule { Text = "Hide\n    BaseType \"C\"", Enabled = true });
MethodInfo dupAt = t.GetMethod("DuplicateRuleAt", Static)!;
int dupIndex = (int)dupAt.Invoke(null, [custom, 1])!;
Assert(dupIndex == 2 && custom.Rules.Count == 4, "DuplicateRuleAt inserts copy right after source");
Assert(custom.Rules[2].Text == "Show\n    BaseType \"B\"" && !custom.Rules[2].Enabled,
    "duplicate copies rule text and enabled flag");
Assert(!ReferenceEquals(custom.Rules[1], custom.Rules[2]), "duplicate is a separate rule instance");
Assert((int)dupAt.Invoke(null, [custom, -1])! == -1 && (int)dupAt.Invoke(null, [custom, 99])! == -1
    && custom.Rules.Count == 4, "DuplicateRuleAt ignores out-of-range index");
custom.Rules[2].Text = "changed";
Assert(custom.Rules[1].Text.StartsWith("Show"), "editing duplicate leaves original unchanged");
MethodInfo setAll = t.GetMethod("SetAllRulesEnabledIn", Static)!;
Assert((bool)setAll.Invoke(null, [custom, false])!, "SetAllRulesEnabledIn reports mixed rules changed");
Assert(custom.Rules.All(r => !r.Enabled), "all rules disabled");
Assert(!(bool)setAll.Invoke(null, [custom, false])!, "repeated disable reports no change");
Assert((bool)setAll.Invoke(null, [custom, true])!, "enable all reports disabled rules changed");
Assert(custom.Rules.All(r => r.Enabled), "all rules enabled");
custom.Rules[2].Enabled = false;
string rulesDir = Path.Combine(Path.GetTempPath(), "opencode", "sf-rules-test");
if (Directory.Exists(rulesDir)) Directory.Delete(rulesDir, true);
var store = new CustomizationStore(rulesDir);
store.Items["sample"] = custom;
store.Save();
var reloaded = new CustomizationStore(rulesDir);
reloaded.Load();
Assert(reloaded.Items.TryGetValue("sample", out FilterCustomization? left)
    && left!.Rules.Count == 4 && left.Rules[2].Text == "changed" && !left.Rules[2].Enabled
    && left.Rules[1].Enabled, "duplicated/disabled rules persist through customizations.json");

// Quick rule templates: every preset builds expected text and round-trips through the parser.
string[] tplLabels = (string[])t.GetField("QuickTemplateLabels", Static)!.GetValue(null)!;
Assert(tplLabels.Length == 21, "twenty-one quick rule templates registered");
MethodInfo applyTpl = t.GetMethod("ApplyQuickTemplate", Instance)!;
string[] tplExpected =
[
    "Show\n    Class \"Body Armours\"\n    LinkedSockets >= 6",
    "Show\n    Class \"Body Armours\"\n    SocketGroup \"RGB\"",
    "Show\n    Class \"Body Armours\"\n    HasExplicitMod ",
    "Show\n    Class \"Body Armours\"\n    Rarity Rare\n    ItemLevel >= 84",
    "Show\n    Class \"Body Armours\"\n    HasInfluence Shaper Elder Crusader Redeemer Hunter Warlord",
    "Show\n    Class \"Maps\"\n    MapTier >= 14",
    "Show\n    Class \"Amulets\" \"Rings\"\n    Rarity Rare\n    Identified False",
    "Show\n    Class \"Helmets\"\n    AnyEnchantment True",
    "Hide\n    Class \"Body Armours\"\n    Rarity Normal",
    "Show\n    Class \"Body Armours\"\n    HasExplicitMod ",
    "Show\n    Class \"Maps\"\n    MapTier >= 16",
    "Show\n    Class \"Skill Gems\" \"Support Gems\"\n    Quality >= 20\n    GemLevel >= 20",
    "Show\n    Class \"Stackable Currency\"",
    "Show\n    Class \"Jewels\"\n    Rarity Rare\n    ItemLevel >= 84",
    "Show\n    Class \"Body Armours\"\n    Sockets >= 4\n    Sockets <= 4\n    Sockets >= WWWW",
    "Show\n    Class \"Body Armours\"\n    HasExplicitMod ",
    "Show\n    Class \"Body Armours\"\n    BaseDefencePercentile >= 90",
    "Show\n    Class \"Body Armours\"\n    LinkedSockets >= 4",
    "Show\n    Class \"Boots\"\n    HasExplicitMod ",
    "Show\n    Class \"Helmets\" \"Gloves\" \"Boots\"\n    Rarity Rare\n    ItemLevel >= 60",
    "Show\n    Class \"Body Armours\"\n    Rarity Rare\n    HasExplicitMod >=2 ",
];
for (int ti = 0; ti < tplExpected.Length; ti++)
{
    ResetQuick();
    applyTpl.Invoke(mod, [ti]);
    string tplText = Build();
    Assert(tplText.StartsWith(tplExpected[ti]), $"template {ti} text ({tplLabels[ti]})");
    if (ti == 9)
        Assert(tplText.Split('\n').Count(line => line.TrimStart().StartsWith("HasExplicitMod ")) == 3,
            "life + two resists template has three mod conditions");
    if (ti == 15)
        Assert(tplText.Split('\n').Count(line => line.TrimStart().StartsWith("HasExplicitMod ")) == 2
            && tplText.Contains("HasExplicitMod >=2"), "2+ resists template has counted mod condition");
    (bool ok, PropertyInfo[] fields, object? box, string text) tp = Parse(tplText);
    Assert(tp.ok, $"template {ti} parses as quick rule");
    ResetQuick();
    t.GetMethod("ApplyQuickRuleFields", Instance)!.Invoke(mod, [tp.box]);
    Assert(Build() == tplText, $"template {ti} round-trips");
}
// Applying a second template fully resets the first one's fields.
applyTpl.Invoke(mod, [0]);
applyTpl.Invoke(mod, [5]);
string second = Build();
Assert(!second.Contains("LinkedSockets") && second.Contains("MapTier >= 14"),
    "applying a template resets previous quick builder state");

// Hover rule splitting (Test on hovered item helper).
MethodInfo splitTest = t.GetMethod("TrySplitRuleForTest", Static)!;
string splitRule = "Show # action comment\n    Class \"Body Armours\"\n    SetFontSize 36\n"
    + "    LinkedSockets >= 6 # inline\n    HasExplicitMod \"A # B\"\n";
object?[] splitArgs = [splitRule, null];
bool splitOk = (bool)splitTest.Invoke(null, splitArgs)!;
var splitList = (List<string>)splitArgs[1]!;
Assert(splitOk && splitList.Count == 3, "TrySplitRuleForTest keeps 3 conditions and ignores action/style/comments");
Assert(splitList[0] == "Class \"Body Armours\"", "split keeps Class condition");
Assert(splitList[1] == "LinkedSockets >= 6", "split trims inline comment");
Assert(splitList[2] == "HasExplicitMod \"A # B\"", "split keeps # inside quotes");
object?[] badSplit = ["Class \"Body Armours\"\n    ItemLevel >= 80", null];
Assert(!(bool)splitTest.Invoke(null, badSplit)! && ((List<string>)badSplit[1]!).Count == 0,
    "TrySplitRuleForTest rejects text without action");
object?[] multiSplit = ["Show\n    Class \"Body Armours\"\nHide\n    Rarity Normal", null];
Assert(!(bool)splitTest.Invoke(null, multiSplit)! && ((List<string>)multiSplit[1]!).Count == 0,
    "TrySplitRuleForTest rejects multiple rule blocks");

// Base picker table.
Type ebt = t.Assembly.GetType("LocalExile.Mods.ServerFilters.Client.ExplicitBaseTable")!;
object ebtInst = ebt.GetProperty("Instance", Static)!.GetValue(null)!;
MethodInfo baseSearch = ebt.GetMethod("Search")!;
MethodInfo baseMaskFor = ebt.GetMethod("ClassMaskFor")!;
ulong bodyMask = 1UL << 19;
(string[], int) SearchBases(ulong mask, string query, int max, string[]? labels = null)
{
    object?[] a = [mask, query, max, 0, labels];
    var arr = (string[])baseSearch.Invoke(ebtInst, a)!;
    return (arr, (int)a[3]!);
}
var (astralBases, astralTotal) = SearchBases(bodyMask, "astral", 50);
Assert(astralTotal == 2 && astralBases.Contains("Astral Plate") && astralBases.Contains("Astral Leather"),
    "base picker finds body bases matching astral");
var (helmAstral, helmAstralTotal) = SearchBases(1UL << 18, "astral", 50);
Assert(helmAstralTotal == 0 && helmAstral.Length == 0, "base picker scopes to selected class");
var (multiBases, multiTotal) = SearchBases(bodyMask, "astral plate", 50);
Assert(multiTotal == 1 && multiBases[0] == "Astral Plate", "base picker matches multi-word query");
var (bareBases, bareTotal) = SearchBases(bodyMask, "", 5);
Assert(bareBases.Length == 5 && bareTotal > 5, "base picker caps results and reports total");
Assert((ulong)baseMaskFor.Invoke(ebtInst, ["Astral Plate"])! == bodyMask, "base ClassMaskFor Astral Plate");
Assert((ulong)baseMaskFor.Invoke(ebtInst, ["Ghastly Eye Jewel"])! == (1UL << 26),
    "base ClassMaskFor Ghastly Eye Jewel");
string[] baseClassLabels = (string[])t.GetField("QuickClasses", Static)!.GetValue(null)!;
var (typoBases, _) = SearchBases(bodyMask, "astrla plate", 50);
Assert(typoBases.Contains("Astral Plate"), "base search tolerates adjacent transposition typo");
var (hubrisTypo, _) = SearchBases(0, "hubrs", 500, baseClassLabels);
Assert(hubrisTypo.Contains("Hubris Circlet"), "base search tolerates single missing letter");
var (ammyBases, _) = SearchBases(0, "ammy", 500, baseClassLabels);
Assert(ammyBases.Contains("Agate Amulet"), "base search expands ammy alias");
var (chestBases, _) = SearchBases(0, "chest", 500, baseClassLabels);
Assert(chestBases.Contains("Astral Plate"), "base search expands chest alias");
var (scepterBases, _) = SearchBases(0, "scepter", 500, baseClassLabels);
Assert(scepterBases.Contains("Abyssal Sceptre"), "base search normalizes sceptre spelling");
var (gibberishBases, gibberishTotal) = SearchBases(0, "xyzzyq", 50, baseClassLabels);
Assert(gibberishTotal == 0 && gibberishBases.Length == 0, "base search rejects gibberish");

// Picker QoL: multi-word/alias search for classes and mod groups.
MethodInfo matchesClass = t.GetMethod("MatchesClass", Static)!;
bool MC(int idx, string q) => (bool)matchesClass.Invoke(null, [idx, q])!;
MethodInfo ruleMatches = t.GetMethod("RuleMatchesSearch", Static)!;
bool RuleSearch(UserFilterRule rule, string q) => (bool)ruleMatches.Invoke(null, [rule, q])!;
Assert(MC(19, "body armour"), "class search multi-word body armour");
Assert(MC(19, "body armor"), "class search armor/armour alias");
Assert(MC(1, "1h sword"), "class search 1h alias");
Assert(!MC(1, "two hand"), "class search rejects wrong tokens");
Assert(MC(18, "helmet"), "class search singular helmet");
Type emtT = t.Assembly.GetType("LocalExile.Mods.ServerFilters.Client.ExplicitModTable")!;
MethodInfo matchesGroup = emtT.GetMethod("MatchesGroup", Static)!;
bool MG(int g, string q) => (bool)matchesGroup.Invoke(null, [g, q])!;
Assert(MG(0, "hp") && MG(2, "es"), "group search hp/es aliases");
Assert(MG(1, "life recovery") && !MG(0, "life recovery"), "group search multi-word AND");
Assert(MG(10, "res") && MG(45, "elemental resistance any"), "group search res/word tokens");
Assert(MG(9, "ms") && MG(9, "movespeed") && !MG(0, "ms"), "group aliases ms/movespeed");
Assert(MG(15, "ias") && !MG(16, "ias"), "group alias ias");
Assert(MG(16, "fcr") && !MG(15, "fcr"), "group alias fcr");
Assert(MG(27, "dot"), "group alias dot");
Assert(MG(10, "allres") && MG(45, "allres") && !MG(0, "allres"), "group alias allres");
Assert(FilterCatalog.CountRules("# comment Show\nShow # one\n  Hide\nMinimal\n\nShow\nRarity Rare") == 4,
    "FilterCatalog.CountRules counts Show/Hide/Minimal actions");
Assert(FilterCatalog.CountRules("") == 0 && FilterCatalog.CountRules("# only comment") == 0,
    "FilterCatalog.CountRules ignores empty/comment content");
var catalogEntry = new FilterSummary("neversink-1", "NeverSink 1 Regular", "Standard soft filter",
    "8.20.2", "sha", 123);
MethodInfo filterSearch = t.GetMethod("FilterMatchesSearch", Static)!;
bool FS(FilterSummary entry, string query) => (bool)filterSearch.Invoke(null, [entry, query])!;
Assert(FS(catalogEntry, ""), "empty filter search matches");
Assert(FS(catalogEntry, "regular") && FS(catalogEntry, "neversink soft")
    && FS(catalogEntry, "neversink-1"), "filter search matches id/name/description tokens");
Assert(!FS(catalogEntry, "strict"), "filter search rejects absent tokens");
var taggedEntry = new FilterSummary("tagged", "Tagged Filter", "desc", "1", "sha", 10,
    ["maps", "strict"]);
Assert(FS(taggedEntry, "maps") && FS(taggedEntry, "STRICT") && FS(taggedEntry, "tagged maps"),
    "filter search matches catalog tags");
Assert(!FS(taggedEntry, "cards"), "filter search rejects absent tags");
List<string> normalizedTags = FilterCatalog.NormalizeTags(
    [" maps ", "maps", "", "strict", "verylongtagname_verylongtagname_x", "fast"]);
Assert(normalizedTags.SequenceEqual(["maps", "strict", "fast"]),
    "FilterCatalog.NormalizeTags trims, dedupes and drops invalid tags");
var manyTags = Enumerable.Range(0, 20).Select(i => "tag" + i).ToList();
Assert(FilterCatalog.NormalizeTags(manyTags).Count == 12, "FilterCatalog.NormalizeTags caps at 12");
MethodInfo filterVisible = t.GetMethod("FilterVisibleInList", Static)!;
bool FV(FilterSummary entry, bool subscribed, string query, bool onlySubscribed) =>
    (bool)filterVisible.Invoke(null, [entry, subscribed, query, onlySubscribed])!;
Assert(FV(catalogEntry, true, "", true) && !FV(catalogEntry, false, "", true),
    "filter list respects subscribed-only toggle");
Assert(FV(catalogEntry, false, "regular", false) && !FV(catalogEntry, false, "regular", true),
    "filter list combines subscribed toggle and search");
Assert(FV(catalogEntry, true, "regular", true) && !FV(catalogEntry, true, "strict", true),
    "filter list keeps subscribed matching entry");
MethodInfo showPickerGroup = t.GetMethod("ShowPickerGroup", Static)!;
bool ShowGroup(bool only, int count) => (bool)showPickerGroup.Invoke(null, [only, count])!;
Assert(ShowGroup(false, 0) && ShowGroup(true, 0) == false && ShowGroup(true, 3) && ShowGroup(false, 3),
    "ShowPickerGroup filters unavailable groups when enabled");
Assert(ExplicitModTable.Instance.NamesFor(1UL << 19, 0, 1).Length > 0
    && ExplicitModTable.Instance.NamesFor(1UL << 19, 45, 3).Length > 0,
    "picker counts resolve names for body armour groups");

// Rule search and sort helpers.
var searchRule = new UserFilterRule { Text = "Hide\n    Rarity Normal" };
Assert(RuleSearch(searchRule, ""), "empty rule search matches");
Assert(RuleSearch(searchRule, "rarity normal"), "rule search is case-insensitive substring");
Assert(!RuleSearch(searchRule, "chaos"), "rule search rejects non-matching query");
MethodInfo listFilter = t.GetMethod("RuleMatchesListFilter", Static)!;
bool RLF(UserFilterRule rule, bool onlyEnabled, bool onlyMatching, bool hasHover, bool matched) =>
    (bool)listFilter.Invoke(null, [rule, onlyEnabled, onlyMatching, hasHover, matched])!;
var enabledRule = new UserFilterRule { Text = "E", Enabled = true };
var disabledRule = new UserFilterRule { Text = "D", Enabled = false };
Assert(RLF(enabledRule, false, false, false, false) && RLF(disabledRule, false, false, false, false),
    "no list filter keeps all rules");
Assert(!RLF(disabledRule, true, false, false, false) && RLF(enabledRule, true, false, false, false),
    "enabled filter removes disabled rules");
Assert(!RLF(enabledRule, false, true, false, false), "matching filter needs hovered item");
Assert(!RLF(enabledRule, false, true, true, false) && RLF(enabledRule, false, true, true, true),
    "matching filter keeps only matched rules");
Assert(!RLF(disabledRule, true, true, true, true), "combined filters remove disabled even if matched");
Assert(RLF(enabledRule, true, true, true, true), "combined filters keep enabled matched rule");
MethodInfo ruleTypeFilter = t.GetMethod("RuleMatchesTypeFilter", Static)!;
bool RTF(bool quick, int mode) => (bool)ruleTypeFilter.Invoke(null, [quick, mode])!;
Assert(RTF(true, 0) && RTF(false, 0), "type filter all keeps quick and raw rules");
Assert(RTF(true, 1) && !RTF(false, 1), "type filter quick keeps only quick rules");
Assert(!RTF(true, 2) && RTF(false, 2), "type filter raw keeps only raw rules");
MethodInfo activeFilters = t.GetMethod("HasActiveRuleListFilters", Static)!;
bool AF(string query, bool enabled, bool matching, int type) =>
    (bool)activeFilters.Invoke(null, [query, enabled, matching, type])!;
Assert(!AF("", false, false, 0) && !AF("   ", false, false, 0),
    "no active rule list filters when defaults");
Assert(AF("maps", false, false, 0) && AF("", true, false, 0)
    && AF("", false, true, 0) && AF("", false, false, 2),
    "active rule list filter detects each dimension");
var sortable = new FilterCustomization();
sortable.Rules.Add(new UserFilterRule { Text = "Zeta", Enabled = false });
sortable.Rules.Add(new UserFilterRule { Text = "alpha", Enabled = true });
sortable.Rules.Add(new UserFilterRule { Text = "Beta", Enabled = true });
MethodInfo sortInPlace = t.GetMethod("SortRulesInPlace", Static, null,
    [typeof(FilterCustomization)], null)!;
sortInPlace.Invoke(null, [sortable]);
Assert(sortable.Rules.Select(r => r.Text).SequenceEqual(["alpha", "Beta", "Zeta"]),
    "SortRulesInPlace sorts case-insensitively by rule text");
Assert(!sortable.Rules[2].Enabled && sortable.Rules[0].Enabled, "sort keeps enabled states");
MethodInfo sortModeMethod = t.GetMethods(Static).Single(m =>
    m.Name == "SortRulesInPlace" && m.GetParameters().Length == 2);
Type sortModeType = sortModeMethod.GetParameters()[1].ParameterType;
var modeSorted = new FilterCustomization();
modeSorted.Rules.Add(new UserFilterRule { Text = "B", Enabled = false });
modeSorted.Rules.Add(new UserFilterRule { Text = "A", Enabled = true });
modeSorted.Rules.Add(new UserFilterRule { Text = "C", Enabled = false });
modeSorted.Rules.Add(new UserFilterRule { Text = "D", Enabled = true });
sortModeMethod.Invoke(null, [modeSorted, Enum.Parse(sortModeType, "NameDescending")]);
Assert(modeSorted.Rules.Select(r => r.Text).SequenceEqual(["D", "C", "B", "A"]),
    "SortRulesInPlace NameDescending reverses name order");
sortModeMethod.Invoke(null, [modeSorted, Enum.Parse(sortModeType, "EnabledFirst")]);
Assert(modeSorted.Rules.Select(r => r.Text).SequenceEqual(["A", "D", "B", "C"]),
    "SortRulesInPlace EnabledFirst sorts enabled first then name");

// Export/import customizations JSON.
string exportDir = Path.Combine(Path.GetTempPath(), "opencode", "sf-export-test");
if (Directory.Exists(exportDir)) Directory.Delete(exportDir, true);
var storeA = new CustomizationStore(exportDir);
storeA.GetOrCreate("alpha").Rules.Add(new UserFilterRule { Text = "Hide\n    Rarity Normal", Enabled = true });
storeA.GetOrCreate("alpha").Rules.Add(new UserFilterRule { Text = "Show\n    Rarity Rare", Enabled = false });
storeA.GetOrCreate("beta").Rules.Add(new UserFilterRule { Text = "Show\n    Rarity Unique", Enabled = true });
string exportPath = Path.Combine(exportDir, "customizations.export.json");
storeA.ExportTo(exportPath);
Assert(File.Exists(exportPath), "ExportTo writes customizations.export.json");
string importDir = Path.Combine(Path.GetTempPath(), "opencode", "sf-import-test");
if (Directory.Exists(importDir)) Directory.Delete(importDir, true);
var storeB = new CustomizationStore(importDir);
storeB.GetOrCreate("gamma").Rules.Add(new UserFilterRule { Text = "Hide\n    Rarity Magic", Enabled = true });
int importedRules = storeB.ImportFrom(exportPath);
Assert(importedRules == 3, "ImportFrom returns count of imported rules");
Assert(storeB.Get("alpha")!.Rules.Count == 2 && !storeB.Get("alpha")!.Rules[1].Enabled,
    "ImportFrom restores rules and enabled state");
Assert(storeB.Get("beta")!.Rules.Count == 1, "ImportFrom imports other filters");
Assert(storeB.Get("gamma")!.Rules.Count == 1, "ImportFrom keeps unrelated local filters");
storeB.Save();
var storeBR = new CustomizationStore(importDir);
storeBR.Load();
Assert(storeBR.Get("alpha")!.Rules.Count == 2 && storeBR.Get("beta")!.Rules.Count == 1,
    "Imported rules persist after Save/Load");
string badJsonPath = Path.Combine(exportDir, "bad.json");
File.WriteAllText(badJsonPath, "{bad json");
bool badImportThrew = false;
try { storeB.ImportFrom(badJsonPath); }
catch (System.Text.Json.JsonException) { badImportThrew = true; }
Assert(badImportThrew && storeB.Get("alpha")!.Rules.Count == 2, "ImportFrom rejects bad JSON without changes");
string exportedJson = storeA.ExportJson();
Assert(exportedJson.Contains("\"filters\"") && exportedJson.Contains("\"rules\""),
    "ExportJson serializes filters and rules");
string jsonDir = Path.Combine(Path.GetTempPath(), "opencode", "sf-json-import-test");
if (Directory.Exists(jsonDir)) Directory.Delete(jsonDir, true);
var jsonStore = new CustomizationStore(jsonDir);
int jsonRules = jsonStore.ImportJson(exportedJson);
Assert(jsonRules == 3 && jsonStore.Get("alpha")!.Rules.Count == 2 && jsonStore.Get("beta")!.Rules.Count == 1,
    "ImportJson restores filters and rule counts");
bool badJsonTextThrew = false;
try { jsonStore.ImportJson("{bad json"); }
catch (System.Text.Json.JsonException) { badJsonTextThrew = true; }
Assert(badJsonTextThrew && jsonStore.Get("alpha")!.Rules.Count == 2,
    "ImportJson rejects bad JSON without changes");
string emptyJson = new CustomizationStore(Path.Combine(jsonDir, "empty")).ExportJson();
Assert(emptyJson.Contains("\"filters\": {}"), "ExportJson handles empty store");

// Raw rule draft validation.
MethodInfo rawWarn = t.GetMethod("RawRuleDraftWarning", Static)!;
string? RawWarn(string text, out int count)
{
    object?[] a = [text, 0];
    string? warn = (string?)rawWarn.Invoke(null, a);
    count = (int)a[1]!;
    return warn;
}
Assert(RawWarn("", out int rawCount) == "Rule is empty.", "raw validation rejects empty rule");
Assert(RawWarn("Show\n    Class \"Body Armours\"", out rawCount) is null && rawCount == 1,
    "raw validation accepts single condition rule");
Assert(RawWarn("Show # \" quoted comment\n    Class \"Body Armours\" # \" x\n    Rarity Rare",
    out rawCount) is null && rawCount == 2, "raw validation ignores quotes in comments");
Assert(RawWarn("Show\n    Class \"Body Armours", out rawCount)?.Contains("quote") == true,
    "raw validation flags unbalanced quote");
Assert(RawWarn("Show\n    Class \"Body Armours\"\nHide\n    Rarity Normal", out rawCount)?
    .Contains("multi-block") == true, "raw validation warns on multiple blocks");
string? unknownWarn = RawWarn("Show\n    Class \"Body Armours\"\n    DangerZone 1", out rawCount);
Assert(unknownWarn is not null && unknownWarn.Contains("Unknown condition")
    && unknownWarn.Contains("DangerZone"), "raw validation warns on unknown condition keyword");
Assert(RawWarn("Show\n    Class \"Body Armours\"\n    HasImplicitMod True\n    BaseArmour >= 500\n"
    + "    HasExplicitMod >=2 \"Prime\"\n    Scourged True", out rawCount) is null && rawCount == 5,
    "raw validation accepts known conditions including counted mods and new states");
Assert(RawWarn("Show\n    Class \"Body Armours\"\n    DisableDropSoundIfAlertSound",
    out rawCount) is null && rawCount == 1, "raw validation ignores sound style lines");

// Rule undo/redo history.
string histDir = Path.Combine(Path.GetTempPath(), "opencode", "sf-history-test");
if (Directory.Exists(histDir)) Directory.Delete(histDir, true);
var histStore = new CustomizationStore(histDir);
Set("_customizations", histStore);
var hist = histStore.GetOrCreate("hist");
hist.Rules.Add(new UserFilterRule { Text = "A", Enabled = true });
hist.Rules.Add(new UserFilterRule { Text = "B", Enabled = false });
hist.Rules.Add(new UserFilterRule { Text = "C", Enabled = true });
void InvokeInst(string name, params object?[] args) =>
    t.GetMethod(name, Instance)!.Invoke(mod, args);
bool CanUndo(string id) => (bool)t.GetMethod("CanUndoRules", Instance)!.Invoke(mod, [id])!;
bool CanRedo(string id) => (bool)t.GetMethod("CanRedoRules", Instance)!.Invoke(mod, [id])!;
InvokeInst("DuplicateRule", hist, "hist", 0);
Assert(hist.Rules.Select(r => r.Text).SequenceEqual(["A", "A", "B", "C"]), "DuplicateRule pushes undo and duplicates");
Assert(CanUndo("hist") && !CanRedo("hist"), "duplicate enables undo only");
InvokeInst("UndoRules", "hist");
Assert(hist.Rules.Select(r => r.Text).SequenceEqual(["A", "B", "C"]) && !hist.Rules[1].Enabled,
    "UndoRules restores duplicate");
Assert(!CanUndo("hist") && CanRedo("hist"), "undo moves state to redo");
InvokeInst("RedoRules", "hist");
Assert(hist.Rules.Select(r => r.Text).SequenceEqual(["A", "A", "B", "C"]), "RedoRules re-applies duplicate");
InvokeInst("MoveRule", hist, "hist", 1, 1);
Assert(hist.Rules.Select(r => r.Text).SequenceEqual(["A", "B", "A", "C"]), "MoveRule changes order");
InvokeInst("UndoRules", "hist");
Assert(hist.Rules.Select(r => r.Text).SequenceEqual(["A", "A", "B", "C"]), "UndoRules restores move");
InvokeInst("SetAllRulesEnabled", hist, "hist", true);
Assert(hist.Rules.All(r => r.Enabled), "SetAllRulesEnabled enables all");
Assert(!CanRedo("hist"), "new mutation clears redo stack");
InvokeInst("UndoRules", "hist");
Assert(!hist.Rules[2].Enabled && hist.Rules[0].Enabled && hist.Rules[1].Enabled,
    "undo enable-all restores mixed enabled flags");
Assert(hist.Rules.Select(r => r.Text).SequenceEqual(["A", "A", "B", "C"]), "undo enable-all restores order");
InvokeInst("AddRule", hist, "hist", hist.Rules.Count, new UserFilterRule { Text = "D", Enabled = true });
Assert(hist.Rules.Select(r => r.Text).SequenceEqual(["A", "A", "B", "C", "D"]), "AddRule adds rule");
InvokeInst("UndoRules", "hist");
Assert(hist.Rules.Select(r => r.Text).SequenceEqual(["A", "A", "B", "C"]), "UndoRules removes added rule");
InvokeInst("RedoRules", "hist");
Assert(hist.Rules.Select(r => r.Text).SequenceEqual(["A", "A", "B", "C", "D"]), "RedoRules re-adds rule");
var sortCustom = histStore.GetOrCreate("sort");
sortCustom.Rules.Add(new UserFilterRule { Text = "Zeta", Enabled = false });
sortCustom.Rules.Add(new UserFilterRule { Text = "alpha", Enabled = true });
sortCustom.Rules.Add(new UserFilterRule { Text = "Beta", Enabled = true });
InvokeInst("SortRules", sortCustom, "sort");
Assert(sortCustom.Rules.Select(r => r.Text).SequenceEqual(["alpha", "Beta", "Zeta"]), "SortRules sorts");
InvokeInst("UndoRules", "sort");
Assert(sortCustom.Rules.Select(r => r.Text).SequenceEqual(["Zeta", "alpha", "Beta"])
    && !sortCustom.Rules[0].Enabled, "UndoRules restores unsorted order and flags");
var resetCustom = histStore.GetOrCreate("reset");
resetCustom.Rules.Add(new UserFilterRule { Text = "Keep", Enabled = true });
t.GetMethod("PushRuleUndo", Instance)!.Invoke(mod, ["reset", resetCustom]);
histStore.Items.Remove("reset");
InvokeInst("UndoRules", "reset");
Assert(histStore.Get("reset") is { Rules: [{ Text: "Keep", Enabled: true }] },
    "UndoRules restores a reset/removed filter");
// History depth cap: 55 mutations, only last 50 undoable.
var capCustom = histStore.GetOrCreate("cap");
for (int i = 0; i < 55; i++)
    InvokeInst("AddRule", capCustom, "cap", capCustom.Rules.Count,
        new UserFilterRule { Text = "R" + i, Enabled = true });
int undoCount = 0;
while (true)
{
    int before = capCustom.Rules.Count;
    InvokeInst("UndoRules", "cap");
    if (capCustom.Rules.Count == before) break;
    undoCount++;
}
Assert(undoCount == 50 && capCustom.Rules.Count == 5, "rule history is capped at 50 states");
string? histSaved = File.Exists(Path.Combine(histDir, "customizations.json")) ? "ok" : null;
Assert(histSaved is not null, "history mutations persist customizations.json");

// Raw rule snippets.
var snippets = ((string Label, string Text)[])t.GetField("RawRuleSnippets", Static)!.GetValue(null)!;
Assert(snippets.Length == 16, "sixteen raw rule snippets registered");
Assert(snippets.Select(x => x.Label).Distinct().Count() == snippets.Length, "raw snippet labels unique");
foreach (var snippet in snippets)
{
    Assert(RawWarn(snippet.Text, out int snippetConditions) is null && snippetConditions > 0,
        $"raw snippet valid ({snippet.Label})");
}
MethodInfo applySnippet = t.GetMethod("ApplyRawSnippet", Instance)!;
Set("_ruleDraft", "");
Set("_ruleDraftNeedsSync", false);
Set("_rawRuleOpen", false);
applySnippet.Invoke(mod, [2]);
Assert((string)Get("_ruleDraft")! == snippets[2].Text && (bool)Get("_ruleDraftNeedsSync")!
    && (bool)Get("_rawRuleOpen")!, "ApplyRawSnippet loads snippet and opens raw section");
applySnippet.Invoke(mod, [99]);
Assert((string)Get("_ruleDraft")! == snippets[2].Text, "ApplyRawSnippet ignores invalid index");

// User quick templates (saved builder fields persisted as quick_templates.json).
string templateDir = Path.Combine(Path.GetTempPath(), "opencode", "sf-quick-templates-test");
if (Directory.Exists(templateDir)) Directory.Delete(templateDir, true);
var templateStore = new QuickTemplateStore(templateDir);
ResetQuick();
applyTpl.Invoke(mod, [10]);
string t16Text = Build();
templateStore.Save("  My T16 maps  ", t16Text);
Assert(templateStore.Names.SequenceEqual(["My T16 maps"]), "quick template name trims and lists sorted");
Assert(templateStore.Get("my t16 maps") == t16Text, "quick template lookup is case-insensitive");
var templateReloaded = new QuickTemplateStore(templateDir);
templateReloaded.Load();
Assert(templateReloaded.Names.SequenceEqual(["My T16 maps"]) && templateReloaded.Get("My T16 maps") == t16Text,
    "quick templates persist through file reload");
Assert(templateReloaded.Delete("my t16 maps") && !templateReloaded.Delete("my t16 maps"),
    "quick template delete reports whether it existed");
var templateAfterDelete = new QuickTemplateStore(templateDir);
templateAfterDelete.Load();
Assert(templateAfterDelete.Names.Count == 0, "deleted quick template stays deleted after reload");
bool emptyTemplateNameThrew = false;
try { templateAfterDelete.Save("   ", t16Text); } catch (ArgumentException) { emptyTemplateNameThrew = true; }
Assert(emptyTemplateNameThrew, "quick template rejects empty name");
bool emptyTemplateTextThrew = false;
try { templateAfterDelete.Save("Empty", "  "); } catch (ArgumentException) { emptyTemplateTextThrew = true; }
Assert(emptyTemplateTextThrew, "quick template rejects empty text");
templateStore.Save("T16 maps", t16Text);
templateStore.Save("second", "Show\n    Class \"Maps\"\n    MapTier >= 14");
Assert(templateStore.Names.SequenceEqual(["My T16 maps", "second", "T16 maps"]),
    "quick templates order is case-insensitive");
ResetQuick();
applyTpl.Invoke(mod, [0]);
MethodInfo applyTemplateText = t.GetMethod("ApplyQuickTemplateText", Instance)!;
applyTemplateText.Invoke(mod, [t16Text]);
Assert(Build() == t16Text, "ApplyQuickTemplateText restores builder fields");
int tplTab = (int)Get("_quickTab")!;
Assert(tplTab == 0, "ApplyQuickTemplateText selects Type tab for simple template");
ResetQuick();
applyTpl.Invoke(mod, [5]);
string beforeInvalidTemplate = Build();
applyTemplateText.Invoke(mod, ["not a valid quick rule"]);
Assert(Build() == beforeInvalidTemplate, "ApplyQuickTemplateText rejects invalid saved text");
Set("_quickTemplates", templateAfterDelete);
ResetQuick();
applyTpl.Invoke(mod, [10]);
MethodInfo saveTemplate = t.GetMethod("SaveQuickTemplate", Instance)!;
saveTemplate.Invoke(mod, ["Saved via builder"]);
string savedViaBuilder = Build();
Assert(templateAfterDelete.Get("Saved via builder") == savedViaBuilder,
    "SaveQuickTemplate stores the current builder rule text");
string tplOpsDir = Path.Combine(Path.GetTempPath(), "opencode", "sf-quick-templates-ops");
if (Directory.Exists(tplOpsDir)) Directory.Delete(tplOpsDir, true);
var tplOps = new QuickTemplateStore(tplOpsDir);
tplOps.Save("One", "Show\n    Class \"Maps\"");
string tplCopyOne = tplOps.Duplicate("One");
string tplCopyTwo = tplOps.Duplicate("One");
Assert(tplCopyOne == "One (copy)" && tplCopyTwo == "One (copy 2)"
    && tplOps.Get(tplCopyOne) == tplOps.Get("One"),
    "QuickTemplateStore duplicate creates independent unique names");
tplOps.Rename("One", "Maps");
Assert(tplOps.Names.Contains("Maps") && !tplOps.Names.Contains("One"), "QuickTemplateStore renames template");
var tplOpsReload = new QuickTemplateStore(tplOpsDir);
tplOpsReload.Load();
Assert(tplOpsReload.Get("Maps") == tplOps.Get("Maps") && tplOpsReload.Names.Count == 3,
    "renamed/duplicated quick templates persist");
bool tplRenameExistsThrew = false;
try { tplOps.Rename("Maps", "One (copy)"); } catch (InvalidOperationException) { tplRenameExistsThrew = true; }
Assert(tplRenameExistsThrew, "QuickTemplateStore rename rejects existing target");
bool tplRenameMissingThrew = false;
try { tplOps.Rename("missing", "Other"); } catch (KeyNotFoundException) { tplRenameMissingThrew = true; }
Assert(tplRenameMissingThrew, "QuickTemplateStore rename rejects missing source");
bool tplRenameEmptyThrew = false;
try { tplOps.Rename("Maps", "   "); } catch (ArgumentException) { tplRenameEmptyThrew = true; }
Assert(tplRenameEmptyThrew, "QuickTemplateStore rename rejects empty target");

// Hover evaluation logic with a fake filter service (per-condition + all-rules helper).
var fakeFilter = new FakeFilterService();
MethodInfo evalRule = t.GetMethod("EvaluateRuleTextForEntity", Static)!;
object?[] evalArgs = [fakeFilter, (uint)7u,
    "Show\n    PASS condition\n    SetFontSize 36\n    FAILME condition", null, false];
bool evalSupported = (bool)evalRule.Invoke(null, evalArgs)!;
var evalResults = (System.Collections.IList)evalArgs[3]!;
bool evalOverall = (bool)evalArgs[4]!;
Assert(evalSupported && !evalOverall && evalResults.Count == 2,
    "EvaluateRuleTextForEntity evaluates conditions and overall");
var firstCond = evalResults[0]!;
var secondCond = evalResults[1]!;
Assert((bool)firstCond.GetType().GetProperty("Pass")!.GetValue(firstCond)!, "first hover condition passes");
Assert(!(bool)secondCond.GetType().GetProperty("Pass")!.GetValue(secondCond)!, "second hover condition fails");
MethodInfo tryRuleMatches = t.GetMethod("TryRuleMatchesEntity", Static)!;
object?[] rmArgs = [fakeFilter, (uint)7u, "Show\n    PASS condition", false];
bool rmSupported = (bool)tryRuleMatches.Invoke(null, rmArgs)!;
Assert(rmSupported && (bool)rmArgs[3]!, "TryRuleMatchesEntity returns true for matching rule");
object?[] rmFail = [fakeFilter, (uint)7u, "Show\n    FAILME condition", true];
rmSupported = (bool)tryRuleMatches.Invoke(null, rmFail)!;
Assert(rmSupported && !(bool)rmFail[3]!, "TryRuleMatchesEntity returns false for failing rule");
object?[] rmMulti = [fakeFilter, (uint)7u, "Show\n    PASS\nHide\n    PASS", true];
rmSupported = (bool)tryRuleMatches.Invoke(null, rmMulti)!;
Assert(!rmSupported && !(bool)rmMulti[3]!, "TryRuleMatchesEntity marks multi-block rule unsupported");

// Rule profiles (named snapshots of all customizations).
string profileDir = Path.Combine(Path.GetTempPath(), "opencode", "sf-profiles-test");
if (Directory.Exists(profileDir)) Directory.Delete(profileDir, true);
var profiles = new RuleProfileStore(profileDir);
var sourceStore = new CustomizationStore(profileDir);
var srcAlpha = sourceStore.GetOrCreate("alpha");
srcAlpha.Rules.Add(new UserFilterRule { Text = "A1", Enabled = true });
srcAlpha.Rules.Add(new UserFilterRule { Text = "A2", Enabled = false });
sourceStore.GetOrCreate("beta").Rules.Add(new UserFilterRule { Text = "B1", Enabled = true });
profiles.SaveProfile("Endgame", sourceStore.Items);
profiles.SaveProfile("  League Start  ", sourceStore.Items);
Assert(profiles.Names.SequenceEqual(["Endgame", "League Start"]),
    "SaveProfile trims/new profile names and lists them sorted");
srcAlpha.Rules.Add(new UserFilterRule { Text = "A3", Enabled = true });
profiles.SaveProfile("Endgame", sourceStore.Items);
var profilesReloaded = new RuleProfileStore(profileDir);
profilesReloaded.Load();
Assert(profilesReloaded.Names.SequenceEqual(["Endgame", "League Start"]),
    "profiles persist through file reload");
var profileTarget = new CustomizationStore(Path.Combine(profileDir, "target"));
profileTarget.GetOrCreate("gamma").Rules.Add(new UserFilterRule { Text = "G1", Enabled = true });
profilesReloaded.ApplyTo("endgame", profileTarget);
Assert(profileTarget.Get("gamma") is null, "ApplyTo replaces existing customizations");
Assert(profileTarget.Get("alpha") is { Rules.Count: 3 }
    && !profileTarget.Get("alpha")!.Rules[1].Enabled
    && profileTarget.Get("alpha")!.Rules[2].Text == "A3",
    "ApplyTo restores all rules/enabled flags case-insensitively");
Assert(profileTarget.Get("beta") is { Rules: [{ Text: "B1", Enabled: true }] },
    "ApplyTo restores other filters");
sourceStore.Get("alpha")!.Rules[0].Text = "MUTATED";
var profileTarget2 = new CustomizationStore(Path.Combine(profileDir, "target2"));
profilesReloaded.ApplyTo("Endgame", profileTarget2);
Assert(profileTarget2.Get("alpha")!.Rules[0].Text == "A1",
    "profiles keep independent copies of rules");
profileTarget.Save();
var profileTargetReloaded = new CustomizationStore(Path.Combine(profileDir, "target"));
profileTargetReloaded.Load();
Assert(profileTargetReloaded.Get("alpha")!.Rules.Count == 3,
    "loaded profile rules persist in customizations.json");
Assert(profilesReloaded.Delete("League Start") && !profilesReloaded.Delete("League Start"),
    "Delete removes profile and reports whether it existed");
var profilesAfterDelete = new RuleProfileStore(profileDir);
profilesAfterDelete.Load();
Assert(profilesAfterDelete.Names.SequenceEqual(["Endgame"]),
    "deleted profile stays deleted after reload");
bool emptyProfileThrew = false;
try { profilesAfterDelete.SaveProfile("   ", sourceStore.Items); }
catch (ArgumentException) { emptyProfileThrew = true; }
Assert(emptyProfileThrew, "SaveProfile rejects empty name");
bool missingProfileThrew = false;
try { profilesAfterDelete.ApplyTo("missing", profileTarget); }
catch (KeyNotFoundException) { missingProfileThrew = true; }
Assert(missingProfileThrew, "ApplyTo rejects unknown profile");
string copyOne = profilesAfterDelete.Duplicate("Endgame");
string copyTwo = profilesAfterDelete.Duplicate("Endgame");
Assert(copyOne == "Endgame (copy)" && copyTwo == "Endgame (copy 2)",
    "DuplicateProfile generates unique copy names");
profilesAfterDelete.Rename("Endgame", "Maps");
Assert(profilesAfterDelete.Names.SequenceEqual(["Endgame (copy 2)", "Endgame (copy)", "Maps"]),
    "RenameProfile renames and keeps sorted list");
var profileRenamedReload = new RuleProfileStore(profileDir);
profileRenamedReload.Load();
var profileRenamedTarget = new CustomizationStore(Path.Combine(profileDir, "target3"));
profileRenamedReload.ApplyTo("Maps", profileRenamedTarget);
Assert(profileRenamedTarget.Get("alpha")!.Rules.Count == 3
    && profileRenamedTarget.Get("alpha")!.Rules[0].Text == "A1",
    "renamed profile persists and applies");
bool renameExistsThrew = false;
try { profilesAfterDelete.Rename("Maps", "Endgame (copy)"); }
catch (InvalidOperationException) { renameExistsThrew = true; }
Assert(renameExistsThrew, "RenameProfile rejects existing target name");
bool renameMissingThrew = false;
try { profilesAfterDelete.Rename("missing", "Other"); }
catch (KeyNotFoundException) { renameMissingThrew = true; }
Assert(renameMissingThrew, "RenameProfile rejects unknown source");
bool renameEmptyThrew = false;
try { profilesAfterDelete.Rename("Maps", "   "); }
catch (ArgumentException) { renameEmptyThrew = true; }
Assert(renameEmptyThrew, "RenameProfile rejects empty target name");

// Per-rule hover results for the rule list.
MethodInfo computeHoverRules = t.GetMethod("ComputeHoverRuleResults", Static)!;
var hoverRuleList = new List<UserFilterRule>
{
    new() { Text = "Show\n    PASS A", Enabled = true },
    new() { Text = "Show\n    FAILME B", Enabled = true },
    new() { Text = "Show\n    PASS C", Enabled = false },
    new() { Text = "Show\n    PASS\nHide\n    PASS", Enabled = true },
};
var hoverComputed = (System.Collections.IList)computeHoverRules.Invoke(null,
    [fakeFilter, (uint)9u, hoverRuleList])!;
Assert(hoverComputed.Count == 4, "ComputeHoverRuleResults returns one result per rule");
var hr0 = ((bool Supported, bool Matched))hoverComputed[0]!;
var hr1 = ((bool Supported, bool Matched))hoverComputed[1]!;
var hr2 = ((bool Supported, bool Matched))hoverComputed[2]!;
var hr3 = ((bool Supported, bool Matched))hoverComputed[3]!;
Assert(hr0.Supported && hr0.Matched, "hover result matched rule");
Assert(hr1.Supported && !hr1.Matched, "hover result unmatched rule");
Assert(hr2.Supported && hr2.Matched, "hover result computes disabled rule too");
Assert(!hr3.Supported && !hr3.Matched, "hover result marks multi-block rule unsupported");

// Picker recent/favourite groups preferences.
string pickerDir = Path.Combine(Path.GetTempPath(), "opencode", "sf-picker-prefs-test");
if (Directory.Exists(pickerDir)) Directory.Delete(pickerDir, true);
var pickerPrefs = new PickerPrefsStore(pickerDir);
pickerPrefs.Load();
Assert(pickerPrefs.RecentGroups.Count == 0 && pickerPrefs.FavoriteGroups.Count == 0,
    "missing picker_prefs.json starts empty");
pickerPrefs.RecordRecent(5);
pickerPrefs.RecordRecent(9);
pickerPrefs.RecordRecent(5);
Assert(pickerPrefs.RecentGroups.SequenceEqual([5, 9]), "recent groups are MRU and deduplicated");
for (int i = 0; i < 10; i++) pickerPrefs.RecordRecent(i);
Assert(pickerPrefs.RecentGroups.Count == PickerPrefsStore.MaxRecent
    && pickerPrefs.RecentGroups[0] == 9 && pickerPrefs.RecentGroups[^1] == 2,
    "recent groups are capped at 8");
pickerPrefs.RecordRecent(-1);
pickerPrefs.RecordRecent(ExplicitModTable.MaxGroup + 1);
Assert(pickerPrefs.RecentGroups.Count == 8, "invalid recent groups are ignored");
Assert(pickerPrefs.ToggleFavorite(7) && pickerPrefs.IsFavorite(7), "favourite added");
Assert(pickerPrefs.ToggleFavorite(12), "second favourite added");
Assert(!pickerPrefs.ToggleFavorite(7) && !pickerPrefs.IsFavorite(7), "favourite removed");
Assert(pickerPrefs.ToggleFavorite(7) && !pickerPrefs.ToggleFavorite(-5), "invalid favourite ignored");
var pickerReloaded = new PickerPrefsStore(pickerDir);
pickerReloaded.Load();
Assert(pickerReloaded.RecentGroups.SequenceEqual(pickerPrefs.RecentGroups)
    && pickerReloaded.FavoriteGroups.SequenceEqual([12, 7]),
    "picker preferences persist through file reload");
File.WriteAllText(Path.Combine(pickerDir, "picker_prefs.json"),
    """{"version":1,"recent":[-1,999,3,3,4],"favorites":[5,"x",-2,5,7]}""");
var pickerFiltered = new PickerPrefsStore(pickerDir);
pickerFiltered.Load();
Assert(pickerFiltered.RecentGroups.SequenceEqual([3, 4])
    && pickerFiltered.FavoriteGroups.SequenceEqual([5, 7])
    && pickerFiltered.RecentBases.Count == 0,
    "picker prefs load filters invalid/duplicate entries");
pickerPrefs.RecordRecentBase("Astral Plate");
pickerPrefs.RecordRecentBase("  Hubris Circlet  ");
pickerPrefs.RecordRecentBase("astral plate");
Assert(pickerPrefs.RecentBases.SequenceEqual(["astral plate", "Hubris Circlet"]),
    "recent bases are MRU and case-insensitively deduplicated");
for (int i = 0; i < 10; i++) pickerPrefs.RecordRecentBase("Base " + i);
Assert(pickerPrefs.RecentBases.Count == PickerPrefsStore.MaxRecentBases
    && pickerPrefs.RecentBases[0] == "Base 9" && pickerPrefs.RecentBases[^1] == "Base 2",
    "recent bases are capped at 8");
pickerPrefs.RecordRecentBase("   ");
Assert(pickerPrefs.RecentBases.Count == 8, "empty recent base ignored");
var pickerBasesReloaded = new PickerPrefsStore(pickerDir);
pickerBasesReloaded.Load();
Assert(pickerBasesReloaded.RecentBases.SequenceEqual(pickerPrefs.RecentBases),
    "recent bases persist through file reload");
File.WriteAllText(Path.Combine(pickerDir, "picker_prefs.json"),
    """{"version":1,"recentBases":["",7,"Astral Plate","astral plate","  Hubris Circlet  ",null,"   "]}""");
var pickerBasesFiltered = new PickerPrefsStore(pickerDir);
pickerBasesFiltered.Load();
Assert(pickerBasesFiltered.RecentBases.SequenceEqual(["Astral Plate", "Hubris Circlet"]),
    "recent bases load filters invalid/duplicate entries");

// Explicit mod coverage: new Ward group, fallback table entries and dynamic Ward classification.
Assert(ExplicitModTable.MaxGroup == 83 && ExplicitModTable.GroupLabels.Length == 84
    && ExplicitModTable.GroupLabels[61] == "Ward" && ExplicitModTable.WardGroup == 61,
    "Ward group registered at 61");
string[] wardHelm = ExplicitModTable.Instance.NamesFor(1UL << 18, ExplicitModTable.WardGroup, 1);
Assert(wardHelm.Contains("Artificer's") && wardHelm.Contains("Calligraphic")
    && wardHelm.Contains("of Runes"),
    "fallback generator indexes ward mods for helmets");
string[] fallbackFire = ExplicitModTable.Instance.NamesFor(1UL << 1, 21, 1);
Assert(fallbackFire.Contains("Ravaging"), "fallback generator indexes deepwater fire mods");
MethodInfo classifyNormal = typeof(ExplicitModTable).GetMethod("ClassifyDynamicNormalStat",
    Static | BindingFlags.NonPublic)!;
var wardGroups = new HashSet<int>();
classifyNormal.Invoke(null, ["local_ward_+%", wardGroups]);
Assert(wardGroups.Contains(ExplicitModTable.WardGroup), "dynamic classifier maps ward stats to Ward");
var chargeGroups = new HashSet<int>();
classifyNormal.Invoke(null, ["maximum_mana_+%", chargeGroups]);
Assert(chargeGroups.Contains(7), "dynamic classifier still maps mana stats");

// Menu search and first matching hover rule helpers.
MethodInfo menuMatches = t.GetMethod("MenuTextMatches", Static)!;
bool MenuMatch(string label, string query) => (bool)menuMatches.Invoke(null, [label, query])!;
Assert(MenuMatch("Show T14+ maps", ""), "empty menu search matches");
Assert(MenuMatch("Show T14+ maps", "maps") && MenuMatch("Show T14+ maps", "T14 maps")
    && MenuMatch("Show T14+ maps", "SHOW") && !MenuMatch("Show T14+ maps", "chaos"),
    "menu search is multi-word AND case-insensitive");
MethodInfo firstMatch = t.GetMethod("FirstMatchingEnabledRuleIndex", Static)!;
var fmRules = new List<UserFilterRule>
{
    new() { Text = "disabled match", Enabled = false },
    new() { Text = "unsupported", Enabled = true },
    new() { Text = "enabled match", Enabled = true },
    new() { Text = "second match", Enabled = true },
};
var fmResults = new List<(bool Supported, bool Matched)>
{
    (true, true), (false, false), (true, true), (true, true),
};
Assert((int)firstMatch.Invoke(null, [fmRules, fmResults])! == 2,
    "first matching enabled rule skips disabled/unsupported rules");
var fmNone = new List<(bool Supported, bool Matched)> { (true, false), (true, false), (true, false), (true, false) };
Assert((int)firstMatch.Invoke(null, [fmRules, fmNone])! == -1,
    "first matching enabled rule returns -1 when nothing matches");
var fmShort = new List<(bool Supported, bool Matched)> { (true, true) };
Assert((int)firstMatch.Invoke(null, [fmRules, fmShort])! == -1,
    "first matching enabled rule ignores missing result rows");

// Drag reorder helper and edit-index adjustment.
var dragCustom = new FilterCustomization();
foreach (string text in new[] { "A", "B", "C", "D" })
    dragCustom.Rules.Add(new UserFilterRule { Text = text, Enabled = true });
MethodInfo moveRuleTo = t.GetMethod("MoveRuleTo", Static)!;
Assert((bool)moveRuleTo.Invoke(null, [dragCustom, 0, 3])!, "MoveRuleTo moves rule downward");
Assert(dragCustom.Rules.Select(r => r.Text).SequenceEqual(["B", "C", "D", "A"]), "MoveRuleTo downward order");
Assert((bool)moveRuleTo.Invoke(null, [dragCustom, 3, 1])!, "MoveRuleTo moves rule upward");
Assert(dragCustom.Rules.Select(r => r.Text).SequenceEqual(["B", "A", "C", "D"]), "MoveRuleTo upward order");
Assert(!(bool)moveRuleTo.Invoke(null, [dragCustom, 1, 1])!, "MoveRuleTo rejects same index");
Assert(!(bool)moveRuleTo.Invoke(null, [dragCustom, -1, 2])!, "MoveRuleTo rejects invalid source");
Assert(!(bool)moveRuleTo.Invoke(null, [dragCustom, 2, 99])!, "MoveRuleTo rejects invalid target");
Assert(dragCustom.Rules.Select(r => r.Text).SequenceEqual(["B", "A", "C", "D"]), "rejected moves keep order");
MethodInfo toggleInspect = t.GetMethod("ToggleRuleInspectIndex", Static)!;
Assert((int)toggleInspect.Invoke(null, [-1, 2])! == 2, "inspect opens selected rule");
Assert((int)toggleInspect.Invoke(null, [2, 2])! == -1, "inspect toggles closed on active rule");
Assert((int)toggleInspect.Invoke(null, [2, 3])! == 3, "inspect switches to another rule");
MethodInfo adjustEdit = t.GetMethod("AdjustEditingIndexForRuleMove", Instance)!;
Set("_editingRuleIndex", 0);
adjustEdit.Invoke(mod, [0, 3]);
Assert((int)Get("_editingRuleIndex")! == 3, "edit index follows dragged rule");
Set("_editingRuleIndex", 2);
adjustEdit.Invoke(mod, [0, 3]);
Assert((int)Get("_editingRuleIndex")! == 1, "edit index shifts when rule above moves down");
Set("_editingRuleIndex", 1);
adjustEdit.Invoke(mod, [3, 1]);
Assert((int)Get("_editingRuleIndex")! == 2, "edit index shifts when rule below moves up");

// Raw syntax highlighting line classifier.
MethodInfo classifyRaw = t.GetMethod("ClassifyRawLine", Static)!;
string Classify(string line) => classifyRaw.Invoke(null, [line])!.ToString()!;
Assert(Classify("Show") == "Action" && Classify("Hide # red") == "Action"
    && Classify("  Continue") == "Action", "classify actions");
Assert(Classify("# comment") == "Comment" && Classify("   ") == "Empty"
    && Classify("  # indented") == "Comment", "classify comments/empty");
Assert(Classify("SetFontSize 36") == "Style" && Classify("PlayAlertSound 1 200") == "Style"
    && Classify("MinimapIcon 1 Red Star") == "Style", "classify style lines");
Assert(Classify("Class \"Body Armours\"") == "Condition"
    && Classify("HasExplicitMod \"Prime\"") == "Condition"
    && Classify("MapTier <= 16") == "Condition", "classify condition lines");

// Base picker class-label tokens and socket color helpers.
string[] quickClassLabels = (string[])t.GetField("QuickClasses", Static)!.GetValue(null)!;
var (bodyBases, bodyBaseTotal) = SearchBases(0, "body", 500, quickClassLabels);
Assert(bodyBaseTotal >= 2 && bodyBases.Contains("Astral Plate") && bodyBases.Contains("Vaal Regalia")
    && !bodyBases.Contains("Iron Ring"), "base search matches class label body");
var (helmBases, _) = SearchBases(0, "helm", 500, quickClassLabels);
Assert(helmBases.Contains("Hubris Circlet"), "base search matches class label helm");
var (combinedBases, _) = SearchBases(0, "body plate", 500, quickClassLabels);
Assert(combinedBases.Contains("Astral Plate"), "base search combines class token and name token");
var (plainBases, _) = SearchBases(0, "body", 500);
Assert(!plainBases.Contains("Astral Plate"), "base search without class labels does not use class names");
MethodInfo appendSocket = t.GetMethod("AppendSocketColor", Static)!;
MethodInfo removeSocket = t.GetMethod("RemoveLastSocketColor", Static)!;
Assert((string)appendSocket.Invoke(null, ["rg", 'b'])! == "RGB", "AppendSocketColor normalizes and appends");
Assert((string)appendSocket.Invoke(null, ["RRGGBB", 'W'])! == "RRGGBB", "AppendSocketColor caps at 6");
Assert((string)appendSocket.Invoke(null, ["RGB", 'X'])! == "RGB", "AppendSocketColor ignores invalid color");
Assert((string)removeSocket.Invoke(null, ["RGB"])! == "RG" && (string)removeSocket.Invoke(null, [""])! == "",
    "RemoveLastSocketColor removes one color");

// Dynamic explicit mod catalog: appended Mods rows merge into groups/tiers/custom.
const int stockModCount = 40355;
var dynamicLog = new List<string>();
var dynamicService = new FakeDatTableService(
    new FakeDatTable("Mods", stockModCount,
    [
        new FakeDatRow("Mods", stockModCount + 0, new Dictionary<string, object?>
        {
            ["Name"] = "Zz Dynamic Life T1", ["GenerationType"] = 1, ["Level"] = 90,
            ["ModTypeKey"] = 700UL, ["StatsKey1"] = 0UL,
            ["SpawnWeight_TagsKeys"] = new ulong[] { 0 }, ["SpawnWeight_Values"] = new[] { 100 },
        }),
        new FakeDatRow("Mods", stockModCount + 1, new Dictionary<string, object?>
        {
            ["Name"] = "Zz Dynamic Life T2", ["GenerationType"] = 1, ["Level"] = 80,
            ["ModTypeKey"] = 700UL, ["StatsKey1"] = 0UL,
            ["SpawnWeight_TagsKeys"] = new ulong[] { 0 }, ["SpawnWeight_Values"] = new[] { 100 },
        }),
        new FakeDatRow("Mods", stockModCount + 2, new Dictionary<string, object?>
        {
            ["Name"] = "Zz Dynamic Weird Ring", ["GenerationType"] = 1, ["Level"] = 100,
            ["ModTypeKey"] = 701UL, ["StatsKey1"] = 3UL,
            ["SpawnWeight_TagsKeys"] = new ulong[] { 1 }, ["SpawnWeight_Values"] = new[] { 100 },
        }),
        new FakeDatRow("Mods", stockModCount + 3, new Dictionary<string, object?>
        {
            ["Name"] = "Zz Dynamic Minion Fire", ["GenerationType"] = 1, ["Level"] = 85,
            ["ModTypeKey"] = 702UL, ["StatsKey1"] = 1UL, ["StatsKey2"] = 2UL,
            ["SpawnWeight_TagsKeys"] = new ulong[] { 3 }, ["SpawnWeight_Values"] = new[] { 100 },
        }),
        new FakeDatRow("Mods", stockModCount + 4, new Dictionary<string, object?>
        {
            ["Name"] = "Zz Dynamic Mana", ["GenerationType"] = 1, ["Level"] = 70,
            ["ModTypeKey"] = 703UL, ["StatsKey1"] = 4UL,
            ["SpawnWeight_TagsKeys"] = new ulong[] { 2 }, ["SpawnWeight_Values"] = new[] { 100 },
        }),
        new FakeDatRow("Mods", stockModCount + 5, new Dictionary<string, object?>
        {
            ["Name"] = "Zz Duplicate Mod", ["GenerationType"] = 1, ["Level"] = 99,
            ["ModTypeKey"] = 704UL, ["StatsKey1"] = 4UL,
            ["SpawnWeight_TagsKeys"] = new ulong[] { 2 }, ["SpawnWeight_Values"] = new[] { 100 },
        }),
        new FakeDatRow("Mods", stockModCount + 6, new Dictionary<string, object?>
        {
            ["Name"] = "Zz Duplicate Mod", ["GenerationType"] = 1, ["Level"] = 99,
            ["ModTypeKey"] = 705UL, ["StatsKey1"] = 0UL,
            ["SpawnWeight_TagsKeys"] = new ulong[] { 0 }, ["SpawnWeight_Values"] = new[] { 100 },
        }),
    ]),
    new FakeDatTable("Tags", 0,
    [
        new FakeDatRow("Tags", 0, new Dictionary<string, object?> { ["Id"] = "body_armour" }),
        new FakeDatRow("Tags", 1, new Dictionary<string, object?> { ["Id"] = "ring" }),
        new FakeDatRow("Tags", 2, new Dictionary<string, object?> { ["Id"] = "helmet_elder" }),
        new FakeDatRow("Tags", 3, new Dictionary<string, object?> { ["Id"] = "abyss_jewel_summoner" }),
    ]),
    new FakeDatTable("Stats", 0,
    [
        new FakeDatRow("Stats", 0, new Dictionary<string, object?> { ["Id"] = "maximum_life_+%" }),
        new FakeDatRow("Stats", 1, new Dictionary<string, object?>
        {
            ["Id"] = "minion_global_minimum_added_fire_damage",
        }),
        new FakeDatRow("Stats", 2, new Dictionary<string, object?> { ["Id"] = "minion_maximum_life_+%" }),
        new FakeDatRow("Stats", 3, new Dictionary<string, object?> { ["Id"] = "super_custom_unknown_stat_%" }),
        new FakeDatRow("Stats", 4, new Dictionary<string, object?> { ["Id"] = "maximum_mana_+%" }),
    ]));
int dynamicEntries = ExplicitModTable.Instance.RefreshDynamic(dynamicService, dynamicLog.Add);
Assert(dynamicEntries == 11, $"RefreshDynamic adds grouped entries ({dynamicEntries})");
Assert(dynamicLog.Any(line => line.Contains("7 mod(s), 11 entries")), "RefreshDynamic logs summary");
ulong dynBodyMask = 1UL << 19;
ulong dynRingMask = 1UL << 24;
ulong dynHelmMask = 1UL << 18;
ulong dynAbyssMask = 1UL << 26;
var dynLifeT1 = ExplicitModTable.Instance.NamesFor(dynBodyMask, 0, 1);
var dynLifeT2 = ExplicitModTable.Instance.NamesFor(dynBodyMask, 0, 2);
Assert(dynLifeT1.Contains("Zz Dynamic Life T1") && !dynLifeT1.Contains("Zz Dynamic Life T2"),
    "dynamic life T1 tier picks best level only");
Assert(dynLifeT2.Contains("Zz Dynamic Life T1") && dynLifeT2.Contains("Zz Dynamic Life T2"),
    "dynamic life T2 includes both tiers");
Assert(ExplicitModTable.Instance.NamesFor(dynRingMask, 60, 1).Contains("Zz Dynamic Weird Ring"),
    "unknown dynamic stat lands in Custom / Other");
var dynHelmMana = ExplicitModTable.Instance.NamesFor(dynHelmMask, 7, 1);
var dynHelmCustom = ExplicitModTable.Instance.NamesFor(dynHelmMask, 60, 1);
Assert(dynHelmMana.Contains("Zz Dynamic Mana") && dynHelmCustom.Contains("Zz Dynamic Mana"),
    "dynamic mana maps to Mana and Custom / Other");
Assert(!dynHelmMana.Contains("Zz Duplicate Mod") && !dynHelmCustom.Contains("Zz Duplicate Mod")
    && !ExplicitModTable.Instance.NamesFor(dynBodyMask, 0, 1).Contains("Zz Duplicate Mod"),
    "duplicate dynamic mod names are skipped");
var dynAbyssFire = ExplicitModTable.Instance.NamesFor(dynAbyssMask, 56, 1);
var dynAbyssMinion = ExplicitModTable.Instance.NamesFor(dynAbyssMask, 28, 1);
var dynAbyssLife = ExplicitModTable.Instance.NamesFor(dynAbyssMask, 48, 1);
Assert(dynAbyssFire.Contains("Zz Dynamic Minion Fire") && dynAbyssMinion.Contains("Zz Dynamic Minion Fire")
    && dynAbyssLife.Contains("Zz Dynamic Minion Fire"),
    "dynamic minion fire summoner mod maps to added fire / minions / minion life");
Assert(ExplicitModTable.Instance.RefreshDynamic(dynamicService, dynamicLog.Add) == 11,
    "RefreshDynamic is idempotent after first load");

// Quick Rule socket color specs (any sockets), D socket color, special states, extra numeric predicates.
MethodInfo normalizeGroup = t.GetMethod("NormalizeSocketGroup", Static)!;
Assert((string)normalizeGroup.Invoke(null, ["rgbwad"])! == "RGBWAD",
    "NormalizeSocketGroup accepts RGBWAD");
Assert((string)appendSocket.Invoke(null, ["RGBWA", 'D'])! == "RGBWAD",
    "AppendSocketColor appends D (delve) color");
Assert((string)appendSocket.Invoke(null, ["RGBWAD", 'R'])! == "RGBWAD",
    "AppendSocketColor ignores extra color after 6");
ResetQuick();
Set("_quickSocketsMin", 4);
Set("_quickSocketsMax", 4);
Set("_quickSocketColors", "wwww");
string socketSpecText = Build();
Assert(socketSpecText.Contains("Sockets >= 4") && socketSpecText.Contains("Sockets <= 4")
    && socketSpecText.Contains("Sockets >= WWWW"), "socket color spec builds with exact count");
var sockParse = Parse(socketSpecText);
Assert(sockParse.ok, "socket color spec parses as quick rule");
ResetQuick();
t.GetMethod("ApplyQuickRuleFields", Instance)!.Invoke(mod, [sockParse.box]);
Assert(Build() == socketSpecText && (string)Get("_quickSocketColors")! == "WWWW",
    "socket color spec round-trips");
string socketSpecPreview = (string)t.GetMethod("QuickRulePreviewText", Instance)!
    .Invoke(mod, [""])!;
Assert(socketSpecPreview.Contains("Sockets contain WWWW"), "socket color spec appears in preview");
var rawSockParse = Parse("Show\n    Class \"Body Armours\"\n    Sockets >= AAAA");
Assert(rawSockParse.ok, "raw Sockets >= AAAA parses as quick socket colors");
ResetQuick();
t.GetMethod("ApplyQuickRuleFields", Instance)!.Invoke(mod, [rawSockParse.box]);
Assert(Build().Contains("Sockets >= AAAA"), "Sockets >= AAAA preserves abyss socket colors");

string specialText = "Show\n    Class \"Helmets\"\n    Replica True\n    HasImplicitMod True\n    BlightedMap True";
var specialParse = Parse(specialText);
Assert(specialParse.ok, "special states parse as quick rule");
ResetQuick();
t.GetMethod("ApplyQuickRuleFields", Instance)!.Invoke(mod, [specialParse.box]);
Assert(Build() == specialText, "special states round-trip in canonical order");
Assert(((int)Get("_quickSpecialMask")! & 1) != 0, "Replica bit set on parsed special states");
ResetQuick();
Set("_quickSpecialMask", (1 << 0) | (1 << 11) | (1 << 13));
string specialBuilt = Build();
Assert(specialBuilt.Contains("Replica True") && specialBuilt.Contains("HasImplicitMod True")
    && specialBuilt.Contains("BlightedMap True"), "special states build lines");

string extraText = "Show\n    Class \"Body Armours\"\n    ItemLevel >= 80\n    CorruptedMods >= 1\n"
    + "    BaseArmour >= 500\n    BaseArmour <= 1200\n    MemoryStrands >= 60\n"
    + "    EnchantmentPassiveNum <= 12\n    HasSearingExarchImplicit >= 1\n"
    + "    HasEaterOfWorldsImplicit >= 1";
var extraParse = Parse(extraText);
Assert(extraParse.ok, "extra numeric predicates parse as quick rule");
ResetQuick();
t.GetMethod("ApplyQuickRuleFields", Instance)!.Invoke(mod, [extraParse.box]);
Assert(Build() == extraText, "extra numeric predicates round-trip in canonical order");
string extraPreview = (string)t.GetMethod("QuickRulePreviewText", Instance)!.Invoke(mod, [""])!;
Assert(extraPreview.Contains("Base armour 500-1200") && extraPreview.Contains("Memory strands >= 60")
    && extraPreview.Contains("Searing Exarch implicits >= 1"), "extra numeric predicates appear in preview");
((int[])Get("_quickExtraMin")!)[1] = 100;
((int[])Get("_quickExtraMax")!)[1] = 50;
string? extraError = (string?)t.GetMethod("QuickRuleInputError", Instance)!.Invoke(mod, null);
Assert(extraError is not null && extraError.Contains("Base armour"),
    "extra numeric fields validate min <= max");

// Cross-field quick rule validation: sockets and counted mod names.
ResetQuick();
Set("_quickSocketsMax", 4);
Set("_quickLinksMin", 6);
string? crossError = (string?)t.GetMethod("QuickRuleInputError", Instance)!.Invoke(mod, null);
Assert(crossError is not null && crossError.Contains("Linked sockets minimum"),
    "validation rejects links minimum above sockets maximum");
ResetQuick();
Set("_quickLinksMax", 2);
Set("_quickSocketGroup", "RGB");
crossError = (string?)t.GetMethod("QuickRuleInputError", Instance)!.Invoke(mod, null);
Assert(crossError is not null && crossError.Contains("SocketGroup needs 3 linked"),
    "validation rejects SocketGroup longer than LinkedSockets maximum");
ResetQuick();
Set("_quickSocketsMax", 4);
Set("_quickSocketGroup", "RGBWA");
crossError = (string?)t.GetMethod("QuickRuleInputError", Instance)!.Invoke(mod, null);
Assert(crossError is not null && crossError.Contains("SocketGroup needs 5 sockets"),
    "validation rejects SocketGroup longer than Sockets maximum");
ResetQuick();
Set("_quickSocketsMax", 4);
Set("_quickSocketColors", "WWWWW");
crossError = (string?)t.GetMethod("QuickRuleInputError", Instance)!.Invoke(mod, null);
Assert(crossError is not null && crossError.Contains("Socket colors need 5"),
    "validation rejects socket colors above Sockets maximum");
ResetQuick();
Set("_quickSocketsMax", 4);
Set("_quickSocketColors", "WWWW");
Assert((string?)t.GetMethod("QuickRuleInputError", Instance)!.Invoke(mod, null) is null,
    "validation accepts colors fitting Sockets maximum");
ResetQuick();
Type qmcType = t.GetNestedType("QuickModCondition", BindingFlags.NonPublic)!;
object qmc = Activator.CreateInstance(qmcType,
    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
    new object?[] { 8, 1, 4 }, null)!;
((System.Collections.IList)Get("_quickMods")!).Add(qmc);
crossError = (string?)t.GetMethod("QuickRuleInputError", Instance)!.Invoke(mod, null);
Assert(crossError is not null && crossError.Contains("Not enough mod names")
    && crossError.Contains("Attributes"),
    "validation rejects mod count exceeding available names");
ResetQuick();

// Counted HasExplicitMod >= N over a group's name list.
string countedCond = ExplicitModTable.Instance.BuildCondition(1UL << 19, 45, 2, 2);
Assert(countedCond.StartsWith("HasExplicitMod >=2 \"", StringComparison.Ordinal),
    "BuildCondition counted prefix");
string countedText = "Show\n    Class \"Body Armours\"\n    " + countedCond;
var countedParse = Parse(countedText);
Assert(countedParse.ok, "counted HasExplicitMod parses as quick rule");
ResetQuick();
t.GetMethod("ApplyQuickRuleFields", Instance)!.Invoke(mod, [countedParse.box]);
Assert(Build() == countedText, "counted HasExplicitMod round-trips");
string countedPreview = (string)t.GetMethod("QuickRulePreviewText", Instance)!.Invoke(mod, [""])!;
Assert(countedPreview.Contains("need 2+"), "counted HasExplicitMod appears in preview");
var countedFields = (System.Collections.IList)Get("_quickMods")!;
object firstMod = countedFields[0]!;
object? minCountValue = firstMod.GetType().GetProperty("MinCount")!.GetValue(firstMod);
Assert((int)minCountValue! == 2, "parsed mod condition stores MinCount");
var spacedCount = Parse("Show\n    Class \"Body Armours\"\n    HasExplicitMod >= 2 "
    + countedCond["HasExplicitMod >=2".Length..]);
Assert(spacedCount.ok, "counted HasExplicitMod accepts space after >=");
var badCount = Parse("Show\n    Class \"Body Armours\"\n    HasExplicitMod >=9 \"Prime\"");
Assert(!badCount.ok, "counted HasExplicitMod rejects count above UI max");

// Server per-account customizations store.
string serverStoreDir = Path.Combine(Path.GetTempPath(), "opencode", "sf-server-store-test");
if (Directory.Exists(serverStoreDir)) Directory.Delete(serverStoreDir, true);
var serverStore = new CustomizationsStore(_ => { }, serverStoreDir);
Assert(serverStore.IsHealthy, "server customizations store starts healthy");
Assert(CustomizationsStore.IsValidPayload(exportedJson), "server store accepts exported customizations JSON");
Assert(!CustomizationsStore.IsValidPayload("") && !CustomizationsStore.IsValidPayload("{bad")
    && !CustomizationsStore.IsValidPayload("{\"version\":1}"),
    "server store rejects empty/bad/missing-filters payloads");
Assert(serverStore.Set("Account1", exportedJson), "server store saves valid payload");
Assert(serverStore.Get("account1") == exportedJson, "server store lookup is case-insensitive");
Assert(!serverStore.Set("Account1", "{\"filters\":1}") && serverStore.Get("Account1") == exportedJson,
    "server store rejects invalid update without changes");
var serverReloaded = new CustomizationsStore(_ => { }, serverStoreDir);
Assert(serverReloaded.Get("account1") == exportedJson, "server store persists through reload");
Assert(serverReloaded.Get("unknown") is null, "server store missing account returns null");
string serverStoreFile = Path.Combine(serverStoreDir, "customizations.json");
Assert(File.Exists(serverStoreFile), "server store writes customizations.json");
File.WriteAllText(serverStoreFile, "{bad");
var serverCorrupt = new CustomizationsStore(_ => { }, serverStoreDir);
Assert(!serverCorrupt.IsHealthy && serverCorrupt.Get("account1") is null
    && !serverCorrupt.Set("a", exportedJson),
    "server store reports corrupt file and refuses writes");
Assert(Directory.GetFiles(serverStoreDir, "customizations.json.corrupt-*").Length == 1,
    "server store backs up corrupt file");
string removeStoreDir = Path.Combine(Path.GetTempPath(), "opencode", "sf-server-remove-test");
if (Directory.Exists(removeStoreDir)) Directory.Delete(removeStoreDir, true);
var removeStore = new CustomizationsStore(_ => { }, removeStoreDir);
Assert(removeStore.Set("acc", exportedJson), "server store saves before remove test");
Assert(removeStore.Remove("acc") == CustomizationsStore.RemoveResult.Removed && removeStore.Get("acc") is null,
    "server store Remove deletes account payload");
Assert(removeStore.Remove("acc") == CustomizationsStore.RemoveResult.Missing,
    "server store Remove reports missing account");
var removeReload = new CustomizationsStore(_ => { }, removeStoreDir);
Assert(removeReload.Get("acc") is null, "server store removal persists through reload");
File.WriteAllText(Path.Combine(removeStoreDir, "customizations.json"), "{bad");
var removeCorrupt = new CustomizationsStore(_ => { }, removeStoreDir);
Assert(removeCorrupt.Remove("acc") == CustomizationsStore.RemoveResult.Failed,
    "server store Remove fails on corrupt file");

// Server shared quick presets catalog.
string presetDir = Path.Combine(Path.GetTempPath(), "opencode", "sf-preset-catalog-test");
if (Directory.Exists(presetDir)) Directory.Delete(presetDir, true);
Directory.CreateDirectory(presetDir);
File.WriteAllText(Path.Combine(presetDir, "presets.json"), """
    {"presets":[
      {"name":"  T16 maps  ","rule":"Show\\n    Class \\\"Maps\\\"\\n    MapTier >= 16"},
      {"name":"invalid empty rule","rule":"   "},
      {"name":"","rule":"Hide"},
      {"name":"t16 MAPS","rule":"Hide"},
      {"name":7,"rule":"Hide"},
      {"name":"second","rule":"Show\\n    Rarity Unique"}
    ]}
    """);

var presetCatalog = new PresetCatalog(_ => { }, presetDir);
List<QuickPreset> loadedPresets = presetCatalog.LoadAll();
Assert(loadedPresets.Count == 2 && loadedPresets[0].Name == "T16 maps"
    && loadedPresets[0].Rule.Contains("MapTier >= 16") && loadedPresets[1].Name == "second",
    "PresetCatalog trims names and skips invalid/duplicate entries");
Assert(loadedPresets[0].Rule.StartsWith("Show"), "PresetCatalog keeps quick rule text");
string presetMissingDir = Path.Combine(presetDir, "missing");
Directory.CreateDirectory(presetMissingDir);
Assert(new PresetCatalog(_ => { }, presetMissingDir).LoadAll().Count == 0,
    "PresetCatalog returns empty list without presets.json");
Directory.CreateDirectory(presetMissingDir);
File.WriteAllText(Path.Combine(presetMissingDir, "presets.json"), "{bad");
Assert(new PresetCatalog(_ => { }, presetMissingDir).LoadAll().Count == 0,
    "PresetCatalog ignores corrupt JSON");

// Client backup before destructive customization imports/profile loads.
string backupDir = Path.Combine(Path.GetTempPath(), "opencode", "sf-backup-test");
if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
var backupStore = new CustomizationStore(backupDir);
backupStore.GetOrCreate("alpha").Rules.Add(new UserFilterRule { Text = "Hide\n    Rarity Normal", Enabled = true });
Set("_customizations", backupStore);
Set("_dataDirectory", backupDir);
t.GetMethod("BackupCustomizations", Instance)!.Invoke(mod, ["test"]);
string backupPath = Path.Combine(backupDir, "customizations.backup.json");
Assert(File.Exists(backupPath), "BackupCustomizations writes customizations.backup.json");
var backupReload = new CustomizationStore(Path.Combine(backupDir, "reload"));
Assert(backupReload.ImportFrom(backupPath) == 1
    && backupReload.Get("alpha")!.Rules[0].Text == "Hide\n    Rarity Normal",
    "customizations backup restores rules");
Set("_customizations", null);
Set("_dataDirectory", "");

// Quick builder Clear fields resets every field including new socket/state/extra ranges.
ResetQuick();
Set("_quickSocketColors", "WWWW");
Set("_quickSpecialMask", 3);
Set("_quickSocketGroup", "RGB");
((int[])Get("_quickExtraMin")!)[5] = 90;
((System.Collections.IList)Get("_quickMods")!).Add(Activator.CreateInstance(
    t.GetNestedType("QuickModCondition", BindingFlags.NonPublic)!,
    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
    new object?[] { 0, 1, 2 }, null)!);
t.GetMethod("ResetQuickBuilder", Instance)!.Invoke(mod, null);
Assert((string)Get("_quickSocketColors")! == "" && (string)Get("_quickSocketGroup")! == ""
    && (int)Get("_quickSpecialMask")! == 0 && (ulong)Get("_quickClassMask")! == 0
    && ((int[])Get("_quickExtraMin")!).All(v => v == 0)
    && ((System.Collections.IList)Get("_quickMods")!).Count == 0,
    "ResetQuickBuilder clears sockets, states, extra ranges and mods");

// Localization: detection, table completeness, display labels and canonical rule syntax.
static string PlaceholderSignature(string text)
{
    var ids = new List<int>();
    for (int i = 0; i < text.Length; i++)
    {
        if (text[i] != '{') continue;
        int start = i + 1;
        int end = start;
        while (end < text.Length && char.IsAsciiDigit(text[end])) end++;
        if (end > start && end < text.Length && text[end] == '}')
        {
            ids.Add(int.Parse(text[start..end], System.Globalization.CultureInfo.InvariantCulture));
            i = end;
        }
    }
    ids.Sort();
    return string.Join(",", ids);
}

Assert(ServerFiltersLoc.Detect("English") == ServerFiltersLanguage.English
    && ServerFiltersLoc.Detect("") == ServerFiltersLanguage.English
    && ServerFiltersLoc.Detect("en-US") == ServerFiltersLanguage.English
    && ServerFiltersLoc.Detect("fr-FR") == ServerFiltersLanguage.English
    && ServerFiltersLoc.Detect("zh-Hant") == ServerFiltersLanguage.English
    && ServerFiltersLoc.Detect("Traditional Chinese") == ServerFiltersLanguage.English
    && ServerFiltersLoc.Detect("zh-Hans-") == ServerFiltersLanguage.English
    && ServerFiltersLoc.Detect("zh-Hans--x") == ServerFiltersLanguage.English,
    "language detection falls back to English");
Assert(ServerFiltersLoc.Detect("Russian") == ServerFiltersLanguage.Russian
    && ServerFiltersLoc.Detect("ru") == ServerFiltersLanguage.Russian
    && ServerFiltersLoc.Detect("ru-RU") == ServerFiltersLanguage.Russian
    && ServerFiltersLoc.Detect("ru_RU") == ServerFiltersLanguage.Russian,
    "language detection recognizes Russian");
Assert(ServerFiltersLoc.Detect("Simplified Chinese") == ServerFiltersLanguage.Chinese
    && ServerFiltersLoc.Detect("zh-Hans") == ServerFiltersLanguage.Chinese
    && ServerFiltersLoc.Detect("zh-CN") == ServerFiltersLanguage.Chinese
    && ServerFiltersLoc.Detect("zh_SG") == ServerFiltersLanguage.Chinese
    && ServerFiltersLoc.Detect("zh-Hans-CN") == ServerFiltersLanguage.Chinese,
    "language detection recognizes Simplified Chinese");
Assert(ServerFiltersLoc.ParsePreference("ru-RU", ServerFiltersLanguagePreference.Auto)
        == ServerFiltersLanguagePreference.Russian
    && ServerFiltersLoc.ParsePreference("zh_CN", ServerFiltersLanguagePreference.Auto)
        == ServerFiltersLanguagePreference.Chinese
    && ServerFiltersLoc.ParsePreference("", ServerFiltersLanguagePreference.Auto)
        == ServerFiltersLanguagePreference.Auto
    && ServerFiltersLoc.ParsePreference("fr-FR", ServerFiltersLanguagePreference.Auto)
        == ServerFiltersLanguagePreference.Auto
    && ServerFiltersLoc.ParsePreference("fr-FR", ServerFiltersLanguagePreference.English)
        == ServerFiltersLanguagePreference.English
    && ServerFiltersLoc.NormalizePreferenceTag("Russian") == "ru"
    && ServerFiltersLoc.NormalizePreferenceTag("zh-Hans") == "zh"
    && ServerFiltersLoc.NormalizePreferenceTag("unsupported") == "auto"
    && ServerFiltersLoc.ResolveLanguage(ServerFiltersLanguagePreference.Auto, "Russian")
        == ServerFiltersLanguage.Russian
    && ServerFiltersLoc.ResolveLanguage(ServerFiltersLanguagePreference.Auto, "English")
        == ServerFiltersLanguage.English
    && ServerFiltersLoc.ResolveLanguage(ServerFiltersLanguagePreference.Chinese, "English")
        == ServerFiltersLanguage.Chinese
    && ServerFiltersLoc.ResolveLanguage(ServerFiltersLanguagePreference.English, "Russian")
        == ServerFiltersLanguage.English,
    "manual language preferences normalize and resolve");

int translationTableIssues = 0;
int translationEntries = 0;
foreach (KeyValuePair<string, (string Ru, string Zh)> pair in ServerFiltersLoc.All)
{
    translationEntries++;
    if (string.IsNullOrWhiteSpace(pair.Value.Ru) || string.IsNullOrWhiteSpace(pair.Value.Zh))
    {
        translationTableIssues++;
        continue;
    }
    string signature = PlaceholderSignature(pair.Key);
    if (PlaceholderSignature(pair.Value.Ru) != signature
        || PlaceholderSignature(pair.Value.Zh) != signature)
        translationTableIssues++;
}
Assert(translationEntries >= 500 && translationTableIssues == 0,
    "localization table has complete, placeholder-safe RU/ZH entries");

var missingLabelTranslations = new List<string>();
foreach (string label in ExplicitModTable.GroupLabels)
    if (!ServerFiltersLoc.All.ContainsKey(label)) missingLabelTranslations.Add("group:" + label);
string[] localizedArrayFields =
[
    "QuickClasses", "QuickRarityLabels", "QuickInfluenceLabels", "QuickIdentifiedLabels",
    "StyleColors", "StyleShapes", "MinimapSizes", "QuickModCountLabels",
    "RuleSortLabels", "RuleTypeFilterLabels", "QuickExtraNumericLabels", "QuickTemplateLabels",
];
foreach (string fieldName in localizedArrayFields)
{
    string[] labels = (string[])t.GetField(fieldName, Static)!.GetValue(null)!;
    foreach (string label in labels)
        if (!ServerFiltersLoc.All.ContainsKey(label)) missingLabelTranslations.Add(fieldName + ":" + label);
}
foreach ((string Label, string _) in ((string Label, string Text)[])t.GetField("RawRuleSnippets", Static)!
             .GetValue(null)!)
    if (!ServerFiltersLoc.All.ContainsKey(Label)) missingLabelTranslations.Add("snippet:" + Label);
foreach ((string _, string Label) in ((string Keyword, string Label)[])t.GetField("QuickSpecialStates", Static)!
             .GetValue(null)!)
    if (!ServerFiltersLoc.All.ContainsKey(Label)) missingLabelTranslations.Add("state:" + Label);
for (int tier = 0; tier <= ExplicitModTable.MaxTier; tier++)
{
    string placeholder = tier == 0 ? "Any tier"
        : (tier == 1 ? "T1 only" : "T{0} or better");
    if (!ServerFiltersLoc.All.ContainsKey(placeholder)) missingLabelTranslations.Add("tier:" + placeholder);
}
Assert(missingLabelTranslations.Count == 0,
    "all UI label arrays and group labels have translations"
    + (missingLabelTranslations.Count > 0 ? " (missing " + string.Join(", ", missingLabelTranslations) + ")" : ""));

try
{
    ServerFiltersLoc.SetLanguageForTests(ServerFiltersLanguage.Russian);
    Assert(ServerFiltersLoc.T("CUSTOMIZE") == "НАСТРОИТЬ"
        && ServerFiltersLoc.T("showing {0}/{1}", 2, 5) == "показано 2/5"
        && ServerFiltersLoc.T("Unknown condition '{0}'; the client refuses filters with unknown conditions.",
            "Foo").Contains("Foo"),
        "Russian translations format placeholders");
    Assert(ServerFiltersLoc.GroupLabel(0) == "Жизнь"
        && ExplicitModTable.MatchesGroup(0, "Жизнь")
        && ExplicitModTable.MatchesGroup(0, "Life"),
        "Russian group labels are searchable alongside English labels");
    Set("_quickClassMask", 1UL << 19);
    string ruClass = (string)t.GetMethod("CurrentQuickClassLabel", Instance)!.Invoke(mod, null)!;
    Assert(ruClass == ServerFiltersLoc.T("Body Armours") && ruClass != "Body Armours"
        && (bool)t.GetMethod("MatchesClass", Static)!.Invoke(null, [19, "Нательная"])!,
        "Russian class display name is localized and searchable");
    Assert(ServerFiltersLoc.TierLabelsDisplay.Length == ExplicitModTable.MaxTier + 1
        && ServerFiltersLoc.TierLabelsDisplay[0] == ServerFiltersLoc.T("Any tier")
        && ServerFiltersLoc.TierLabelsDisplay[2].Contains('2'),
        "tier dropdown labels are localized");
    Assert(ServerFiltersLoc.Preference == ServerFiltersLanguagePreference.Russian
        && ServerFiltersLoc.PreferenceTag == "ru"
        && ServerFiltersLoc.PreferenceLabel == "Язык: Русский",
        "Russian manual preference exposes localized selector label");

    ResetQuick();
    Set("_quickHide", false);
    Set("_quickClassMask", 1UL << 19);
    Set("_quickItemLevelMin", 84);
    Set("_quickCorrupted", true);
    Set("_quickSpecialMask", 1);
    Set("_quickSocketGroup", "RGB");
    ((System.Collections.IList)Get("_quickMods")!).Add(Activator.CreateInstance(
        t.GetNestedType("QuickModCondition", BindingFlags.NonPublic)!,
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
        new object?[] { 0, 1, 2 }, null)!);
    ServerFiltersLoc.SetLanguageForTests(ServerFiltersLanguage.English);
    string baselineRule = Build();
    string expectedMods = ExplicitModTable.Instance.BuildCondition(1UL << 19, 0, 1, 2);
    ServerFiltersLoc.SetLanguageForTests(ServerFiltersLanguage.Russian);
    string ruRule = Build();
    ServerFiltersLoc.SetLanguageForTests(ServerFiltersLanguage.Chinese);
    string zhRule = Build();
    Assert(ruRule == baselineRule && zhRule == baselineRule
        && ruRule.Contains("Class \"Body Armours\"")
        && ruRule.Contains(expectedMods) && expectedMods.StartsWith("HasExplicitMod >=2 \"", StringComparison.Ordinal),
        "localized UI still emits canonical English rule syntax and mod names");
    Assert((string)t.GetMethod("QuickClassCondition", Static)!.Invoke(null, [1UL << 19])!
            == "Class \"Body Armours\"",
        "quick class condition uses canonical class names");
    ResetQuick();
    Set("_quickHide", false);
    Set("_quickClassMask", 0UL);
    Set("_quickBase", "Astral Plate");
    Assert(Build() == "Show\n    BaseType \"Astral Plate\"",
        "base type emitted from the Chinese UI stays canonical English");
    Assert(ServerFiltersLoc.T("CUSTOMIZE") == "自定义"
        && ServerFiltersLoc.T("showing {0}/{1}", 2, 5) == "显示 2/5"
        && ServerFiltersLoc.GroupLabel(0) == "生命"
        && ExplicitModTable.MatchesGroup(0, "生命")
        && ExplicitModTable.MatchesGroup(0, "Life"),
        "Chinese translations and group search work");
    Set("_quickClassMask", 1UL << 19);
    string zhClass = (string)t.GetMethod("CurrentQuickClassLabel", Instance)!.Invoke(mod, null)!;
    Assert(zhClass == ServerFiltersLoc.T("Body Armours") && zhClass != "Body Armours"
        && (bool)t.GetMethod("MatchesClass", Static)!.Invoke(null, [19, "胸甲"])!,
        "Chinese class display name is localized and searchable");
    Assert(ServerFiltersLoc.Preference == ServerFiltersLanguagePreference.Chinese
        && ServerFiltersLoc.PreferenceTag == "zh"
        && ServerFiltersLoc.PreferenceLabel == "语言：中文",
        "Chinese manual preference exposes localized selector label");

    string locDir = Path.Combine(Path.GetTempPath(), "opencode", "sf-loc-test");
    if (Directory.Exists(locDir)) Directory.Delete(locDir, true);
    var settingsStore = new ClientSettingsStore(locDir);
    Assert(settingsStore.Language == "auto", "client settings default language is auto");
    settingsStore.Language = "ru";
    settingsStore.Save();
    var reloadedSettings = new ClientSettingsStore(locDir);
    reloadedSettings.Load();
    Assert(reloadedSettings.Language == "ru", "client settings persist language preference");
    reloadedSettings.Language = "zh";
    reloadedSettings.Save();
    var reloadedSettings2 = new ClientSettingsStore(locDir);
    reloadedSettings2.Load();
    Assert(reloadedSettings2.Language == "zh", "client settings reload manual language");
    reloadedSettings2.Language = "fr-FR";
    reloadedSettings2.Save();
    var reloadedSettings3 = new ClientSettingsStore(locDir);
    reloadedSettings3.Load();
    Assert(reloadedSettings3.Language == "auto", "client settings normalize unsupported language to auto");

    var locTemplates = new QuickTemplateStore(locDir);
    var locProfiles = new RuleProfileStore(locDir);
    string? templateError = null;
    string? profileError = null;
    try { locTemplates.Save("", "Show"); }
    catch (ArgumentException ex) { templateError = ex.Message; }
    try { locProfiles.Rename("missing", "x"); }
    catch (KeyNotFoundException ex) { profileError = ex.Message; }
    Assert(templateError is not null
        && templateError.StartsWith(ServerFiltersLoc.T("Template name is empty."), StringComparison.Ordinal)
        && templateError.Contains("模板名称为空。", StringComparison.Ordinal)
        && profileError == ServerFiltersLoc.T("Profile '{0}' was not found.", "missing")
        && profileError == "未找到配置“missing”。",
        "store validation errors follow the UI language");
    if (Directory.Exists(locDir)) Directory.Delete(locDir, true);
}
finally
{
    ServerFiltersLoc.ResetForTests();
}
Assert(ServerFiltersLoc.Preference == ServerFiltersLanguagePreference.Auto
    && ServerFiltersLoc.PreferenceTag == "auto"
    && ServerFiltersLoc.PreferenceLabel == "Language: Auto",
    "auto preference falls back to the game language and shows the English selector label");

// Minion ailments group includes the Ghastly Eye Jewel poison chance affix.
ulong abyss = 1UL << 26;
string[] minionAilments = ExplicitModTable.Instance.NamesFor(abyss, ExplicitModTable.MinionAilmentsGroup, 1);
Assert(minionAilments.Contains("of Venom") && minionAilments.Contains("of Combustion")
    && minionAilments.Contains("of Bloodletting"),
    "Minion Ailments group covers poison/ignite/bleed Ghastly Eye Jewel mods");
Assert(ExplicitModTable.Instance.NamesFor(abyss, ExplicitModTable.MinionPoisonGroup, 1).Contains("of Venom")
    && !ExplicitModTable.Instance.NamesFor(abyss, ExplicitModTable.MinionPoisonGroup, 1).Contains("of Combustion")
    && ExplicitModTable.Instance.NamesFor(abyss, ExplicitModTable.MinionIgniteGroup, 1).Contains("of Combustion")
    && ExplicitModTable.Instance.NamesFor(abyss, ExplicitModTable.MinionBleedGroup, 1).Contains("of Bloodletting"),
    "concrete Minion Poison/Ignite/Bleed groups separate individual ailments");
Assert(ExplicitModTable.Instance.NamesFor(abyss, 28, 1).Contains("of Venom")
    && !ExplicitModTable.Instance.NamesFor(abyss, 54, 1).Contains("of Venom"),
    "of Venom remains in Minions and moved out of Minion Misc");

// Gem level groups are split by concrete gem types.
ulong wands = 1UL << 12;
ulong bows = 1UL << 15;
Assert(ExplicitModTable.Instance.NamesFor(wands, ExplicitModTable.SpellGemLevelsGroup, 3)
        .Contains("Magister's"),
    "Spell Gem Levels group includes spell skill gem wand prefix");
Assert(ExplicitModTable.Instance.NamesFor(wands, ExplicitModTable.ElementalGemLevelsGroup, 3)
        .Contains("Flame Shaper's") && ExplicitModTable.Instance.NamesFor(wands,
        ExplicitModTable.ChaosGemLevelsGroup, 3).Contains("Mad Lord's"),
    "Elemental and Chaos Gem Level groups split elemental/chaos spell affixes");
Assert(ExplicitModTable.Instance.NamesFor(bows, ExplicitModTable.SocketedGemLevelsGroup, 2)
        .Contains("Sharpshooter's") && ExplicitModTable.Instance.NamesFor(bows,
        ExplicitModTable.AttackGemLevelsGroup, 2).Contains("Sharpshooter's"),
    "Socketed and Attack Gem Level groups include bow socketed gem affix");
Assert(ExplicitModTable.Instance.NamesFor(wands, 29, 3).Contains("Magister's"),
    "Gem Levels master group still contains all gem-level mods");

// OR / AND quick mod clauses: one HasExplicitMod line holds the OR union, round-trips to conditions.
ResetQuick();
Set("_quickHide", false);
Set("_quickClassMask", 1UL << 19);
ulong body = 1UL << 19;
string[] lifeNames = ExplicitModTable.Instance.NamesFor(body, 0, 1);
string[] coldNames = ExplicitModTable.Instance.NamesFor(body, 12, 1);
string union = ExplicitModTable.BuildNamesCondition(lifeNames.Concat(coldNames));
string orText = "Show\n    Class \"Body Armours\"\n    " + union;
var orParse = Parse(orText);
Assert(orParse.ok, "OR union HasExplicitMod parses back as quick rule");
ResetQuick();
t.GetMethod("ApplyQuickRuleFields", Instance)!.Invoke(mod, [orParse.box]);
var orMods = (System.Collections.IList)Get("_quickMods")!;
Assert(orMods.Count == 2
    && !(bool)orMods[0]!.GetType().GetProperty("OrPrevious")!.GetValue(orMods[0])!
    && (bool)orMods[1]!.GetType().GetProperty("OrPrevious")!.GetValue(orMods[1])!,
    "OR union decomposes into two linked mod conditions");
Assert(Build() == orText, "OR mod clause builds back to the same union line");
string orPreview = (string)t.GetMethod("QuickRulePreviewText", Instance)!.Invoke(mod, [""])!;
Assert(orPreview.Contains(" OR ") && orPreview.Contains("ExplicitMod:"),
    "OR mod clause appears in preview");

ResetQuick();
Set("_quickHide", false);
Set("_quickClassMask", 1UL << 19);
object orFirst = Activator.CreateInstance(qmcType,
    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
    new object?[] { 0, 1, 1, false }, null)!;
object orSecond = Activator.CreateInstance(qmcType,
    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
    new object?[] { 12, 1, 1, true }, null)!;
object andThird = Activator.CreateInstance(qmcType,
    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
    new object?[] { 11, 1, 1, false }, null)!;
orMods.Add(orFirst);
orMods.Add(orSecond);
orMods.Add(andThird);
string orAndText = Build();
int modLineCount = orAndText.Split('\n').Count(line => line.TrimStart().StartsWith("HasExplicitMod ", StringComparison.Ordinal));
Assert(modLineCount == 2, "OR clause emits one line and following AND condition emits another");
var orAndParse = Parse(orAndText);
Assert(orAndParse.ok, "OR + AND quick mod rule round-trips");
ResetQuick();
t.GetMethod("ApplyQuickRuleFields", Instance)!.Invoke(mod, [orAndParse.box]);
Assert(Build() == orAndText, "OR + AND rule builds identically after parse");

ResetQuick();
Set("_quickClassMask", 1UL << 19);
orMods.Add(Activator.CreateInstance(qmcType,
    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
    new object?[] { 0, 1, 1, false }, null)!);
orMods.Add(Activator.CreateInstance(qmcType,
    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
    new object?[] { 12, 1, 2, true }, null)!);
string? orCountError = (string?)t.GetMethod("QuickRuleInputError", Instance)!.Invoke(mod, null);
Assert(orCountError is not null && orCountError.Contains("OR requires count 1"),
    "OR rejects counted mod conditions");

// Gem type selector: BaseType gem list + GemLevel round-trip.
ResetQuick();
Set("_quickHide", false);
Set("_quickClassMask", 0UL);
Set("_quickGemType", "minion");
Set("_quickGemLevelMin", 20);
string gemRule = Build();
Assert(gemRule.Contains("    BaseType \"") && gemRule.Contains("\"Raise Zombie\"")
    && gemRule.Contains("\"Summon Skeletons\"") && gemRule.Contains("    GemLevel >= 20"),
    "Gem type minion emits BaseType gem list and GemLevel range");
var gemParse = Parse(gemRule);
Assert(gemParse.ok && (string)FieldVal(gemParse, "GemType")! == "minion"
    && (string)FieldVal(gemParse, "Base")! == ""
    && (int)FieldVal(gemParse, "GemLevelMin")! == 20,
    "Gem type round-trips from quick rule text");
ResetQuick();
t.GetMethod("ApplyQuickRuleFields", Instance)!.Invoke(mod, [gemParse.box]);
Assert((string)Get("_quickGemType")! == "minion" && Build() == gemRule,
    "Gem type builder round-trips minion gems");
string gemPreview = (string)t.GetMethod("QuickRulePreviewText", Instance)!.Invoke(mod, [""])!;
Assert(gemPreview.Contains("Gem type: Minion"),
    "Gem type appears in quick rule preview");

ResetQuick();
Set("_quickHide", false);
Set("_quickClassMask", 0UL);
Set("_quickBase", "Astral Plate");
Set("_quickGemType", "minion");
string gemAndBaseRule = Build();
Assert(gemAndBaseRule.Contains("\"Astral Plate\"") && gemAndBaseRule.Contains("\"Raise Zombie\""),
    "Gem type combines with explicit base names");
var gemAndBaseParse = Parse(gemAndBaseRule);
Assert(gemAndBaseParse.ok && (string)FieldVal(gemAndBaseParse, "GemType")! == "minion"
    && (string)FieldVal(gemAndBaseParse, "Base")! == "Astral Plate",
    "Gem type + explicit base splits back correctly");
ResetQuick();
t.GetMethod("ApplyQuickRuleFields", Instance)!.Invoke(mod, [gemAndBaseParse.box]);
Assert(Build() == gemAndBaseRule, "Gem type + explicit base round-trips");

// Base name localization keeps canonical English in filter syntax while displaying Russian.
var baseTableInstance = ExplicitBaseTable.Instance;
var ruBaseMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
{
    ["Astral Plate"] = "Астральная пластина",
    ["Ghastly Eye Jewel"] = "Призрачный глазной самоцвет",
};
Assert(baseTableInstance.ApplyLocalizationLookupForTests(ruBaseMap) == 2
    && baseTableInstance.DisplayName("Astral Plate") == "Астральная пластина"
    && baseTableInstance.CanonicalName("Призрачный глазной самоцвет") == "Ghastly Eye Jewel"
    && baseTableInstance.DisplayList("Astral Plate, Ghastly Eye Jewel")
        == "Астральная пластина, Призрачный глазной самоцвет"
    && baseTableInstance.CanonicalList("Астральная пластина, Призрачный глазной самоцвет")
        == "Astral Plate, Ghastly Eye Jewel",
    "base localization maps canonical and localized names both ways");
var (ruSearch, _) = SearchBases(1UL << 26, "Призрачный", 50);
Assert(ruSearch.Contains("Ghastly Eye Jewel"), "base search matches localized Russian name");
ResetQuick();
Set("_quickHide", false);
Set("_quickClassMask", 0UL);
Set("_quickBase", "Астральная пластина");
Assert(Build() == "Show\n    BaseType \"Astral Plate\"",
    "localized base input still emits canonical BaseType");
baseTableInstance.ClearLocalization();
Assert(baseTableInstance.DisplayName("Astral Plate") == "Astral Plate",
    "base localization clears back to canonical English");


// Base-scoped minion groups and influence-aware groups.
Assert(ExplicitModTable.RequiredBasesFor(ExplicitModTable.RingMinionGroup) is
    ["Bone Ring", "Gloam Ring"], "ring minion group requires Bone/Gloam Ring");
Assert(ExplicitModTable.RequiredBasesFor(ExplicitModTable.WandMinionGroup) is
    ["Convoking Wand", "Calling Wand", "Convening Wand"], "wand minion group requires minion wands");
Assert(ExplicitModTable.RequiredBasesFor(ExplicitModTable.FocusMinionGroup) is
    ["Bone Spirit Shield", "Fossilised Spirit Shield", "Ivory Spirit Shield"], "focus minion group bases");
Assert(ExplicitModTable.RequiredBasesFor(ExplicitModTable.ClusterMinionGroup) is
    ["Large Cluster Jewel", "Medium Cluster Jewel", "Small Cluster Jewel"], "cluster minion group bases");
Assert(ExplicitModTable.RequiredInfluenceMaskFor(ExplicitModTable.FirstInfluenceGroup) == 1
    && ExplicitModTable.RequiredInfluenceMaskFor(ExplicitModTable.FirstInfluenceGroup + 1) == 2,
    "influence group masks map to Shaper/Elder bits");
ulong ringQuickMask = 1UL << 24;
ulong jewelQuickMask = 1UL << 25;
Assert(ExplicitModTable.Instance.NamesFor(ringQuickMask, ExplicitModTable.RingMinionGroup, 1)
        .Contains("Duchess's")
    && ExplicitModTable.Instance.NamesFor(jewelQuickMask, ExplicitModTable.ClusterMinionGroup, 1)
        .Contains("of Razing"),
    "base-scoped groups contain ring and cluster minion names");

ResetQuick();
Set("_quickHide", false);
Set("_quickClassMask", 0UL);
((System.Collections.IList)Get("_quickMods")!).Add(Activator.CreateInstance(qmcType,
    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
    new object?[] { ExplicitModTable.RingMinionGroup, 1, 1, false }, null)!);
string ringRule = Build();
Console.WriteLine(ringRule.Replace("\n", " | "));
Assert(ringRule.Contains("    BaseType \"Bone Ring\" \"Gloam Ring\"")
    && ringRule.Contains("    HasExplicitMod \""),
    "ring minion group auto-adds BaseType and resolves rings class names");
var ringParse = Parse(ringRule);
Assert(ringParse.ok, "base-scoped quick rule parses back");
ResetQuick();
t.GetMethod("ApplyQuickRuleFields", Instance)!.Invoke(mod, [ringParse.box]);
Assert(Build() == ringRule, "base-scoped quick rule round-trips");

ResetQuick();
Set("_quickHide", false);
Set("_quickClassMask", 1UL << 19);
((System.Collections.IList)Get("_quickMods")!).Add(Activator.CreateInstance(qmcType,
    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
    new object?[] { ExplicitModTable.FirstInfluenceGroup + 1, 1, 1, false }, null)!);
string elderRule = Build();
Console.WriteLine(elderRule.Replace("\n", " | "));
Assert(elderRule.Contains("    HasInfluence Elder")
    && elderRule.Contains("    HasExplicitMod \"The Elder's\"")
    && elderRule.Contains("\"of the Elder\""),
    "Elder affix group adds HasInfluence and influenced names");
var elderParse = Parse(elderRule);
Assert(elderParse.ok, "influence-scoped quick rule parses back");
ResetQuick();
t.GetMethod("ApplyQuickRuleFields", Instance)!.Invoke(mod, [elderParse.box]);
Assert(Build() == elderRule, "influence-scoped quick rule round-trips");
ResetQuick();
Set("_quickClassMask", 1UL << 19);
Set("_quickInfluenceMask", 1 << 0);
((System.Collections.IList)Get("_quickMods")!).Add(Activator.CreateInstance(qmcType,
    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
    new object?[] { ExplicitModTable.FirstInfluenceGroup + 1, 1, 1, false }, null)!);
string? inflError = (string?)t.GetMethod("QuickRuleInputError", Instance)!.Invoke(mod, null);
Assert(inflError is not null && inflError.Contains("require influence"),
    "influence-scoped group rejects incompatible selected influence");

// Inventory/stash hover evaluation of quick rule conditions.
var invItem = new ItemDetails
{
    BaseName = "Astral Plate",
    Rarity = ItemRarity.Rare,
    ItemLevel = 86,
    Quality = 20,
    IsIdentified = true,
    ExplicitMods =
    [
        new ItemModInfo(ItemModKind.Explicit, "IncreasedLife8", "Prime", 1, 1, 0, 0, false, false, []),
    ],
    Sockets = new ItemSocketsInfo(4, [2, 2],
    [
        new ItemSocketInfo(0, 0, ItemSocketColor.Red),
        new ItemSocketInfo(1, 0, ItemSocketColor.Green),
        new ItemSocketInfo(2, 1, ItemSocketColor.Blue),
        new ItemSocketInfo(3, 1, ItemSocketColor.Red),
    ]),
};
MethodInfo evalInv = t.GetMethod("EvaluateRuleTextForInventoryItem", Static)!;
string invRule = "Show\n    Class \"Body Armours\"\n    Rarity Rare\n    ItemLevel >= 80\n"
    + "    Sockets >= 4\n    SocketGroup \"RG\"\n    HasExplicitMod \"Prime\"\n    Identified True";
object?[] invArgs = [invItem, invRule, null, false];
bool invSupported = (bool)evalInv.Invoke(null, invArgs)!;
var invResults = (System.Collections.IList)invArgs[2]!;
Assert(invSupported && (bool)invArgs[3]! && invResults.Count == 7,
    "inventory hover evaluates quick rule conditions");
object?[] invFailArgs = [invItem, "Show\n    Rarity Unique\n    HasExplicitMod \"NotThere\"", null, false];
bool invFailSupported = (bool)evalInv.Invoke(null, invFailArgs)!;
Assert(invFailSupported && !(bool)invFailArgs[3]!,
    "inventory hover marks non-matching rule as no match");

// Catalog administration: preview/import/metadata/move/remove and pinned defaults.
string adminRoot = Path.Combine(Path.GetTempPath(), "opencode", "sf-catalog-admin-test");
if (Directory.Exists(adminRoot)) Directory.Delete(adminRoot, true);
Directory.CreateDirectory(Path.Combine(adminRoot, "imports"));
File.WriteAllText(Path.Combine(adminRoot, "imports", "my-filter.filter"),
    "Show\n    BaseType \"Chaos Orb\"\n    SetFontSize 45\nHide\n    Rarity Normal\n");
var admin = new CatalogAdmin(_ => { }, adminRoot);
var adminPreview = admin.Preview("my-filter.filter");
Assert(adminPreview.Valid && adminPreview.SuggestedId == "my-filter" && adminPreview.RuleCount == 2
    && adminPreview.ShowCount == 1 && adminPreview.HideCount == 1 && adminPreview.Sha256.Length == 64,
    "catalog preview summarizes dropped import file");
var dryRun = admin.Import("my-filter.filter", "my-filter", "My Filter", "2", "desc", ["tag1"], confirm: false);
Assert(dryRun.Ok && dryRun.Message.Contains("Not published yet")
    && !File.Exists(Path.Combine(adminRoot, "catalog", "catalog.json")),
    "catalog import without confirm only previews");
var imported = admin.Import("my-filter.filter", "my-filter", "My Filter", "2", "desc", ["tag1"], confirm: true);
Assert(imported.Ok && admin.ReadItems().Count == 1
    && admin.ReadItems()[0].Id == "my-filter" && admin.ReadItems()[0].Version == "2"
    && admin.ReadItems()[0].Tags.SequenceEqual(["tag1"])
    && File.Exists(Path.Combine(adminRoot, "catalog", "my-filter.filter")),
    "catalog import writes catalog entry and filter file");
string importedJson = File.ReadAllText(Path.Combine(adminRoot, "catalog", "catalog.json"));
Assert(importedJson.Contains("\"filters\"") && !importedJson.Contains("\"Filters\"")
    && importedJson.Contains("\"id\": \"my-filter\"") && !importedJson.Contains("\"Id\""),
    "catalog.json keeps the documented camelCase shape");
Assert(File.ReadAllText(Path.Combine(adminRoot, "catalog", "catalog.json")).Contains("\"description\": \"desc\""),
    "catalog.json metadata fields use camelCase");
// Existing camelCase catalog files written by hand/older versions are accepted and rewritten.
File.WriteAllText(Path.Combine(adminRoot, "catalog", "catalog.json"), """
{
  "filters": [
    { "id": "my-filter", "name": "My Filter", "description": "desc", "version": "2", "file": "my-filter.filter", "tags": [ "tag1" ] }
  ]
}
""");
Assert(admin.ReadItems().Count == 1 && admin.ReadItems()[0].Name == "My Filter",
    "catalog reads hand-written camelCase catalog.json");
Assert(admin.SetField("my-filter", "name", "My Filter 2").Ok
    && admin.ReadItems()[0].Name == "My Filter 2"
    && File.ReadAllText(Path.Combine(adminRoot, "catalog", "catalog.json")).Contains("\"filters\""),
    "catalog rewrite preserves camelCase keys");
Assert(admin.SetField("my-filter", "version", "2.1").Ok
    && admin.ReadItems()[0].Version == "2.1"
    && admin.SetField("my-filter", "tags", "maps, strict").Ok
    && admin.ReadItems()[0].Tags.SequenceEqual(["maps", "strict"]),
    "catalog metadata edits update catalog.json");
Assert(!admin.Import("my-filter.filter", "neversink-0-soft", confirm: true).Ok
    && !admin.Remove("sample").Ok && !admin.SetField("sample", "name", "x").Ok,
    "catalog protects bundled default filters");
Assert(CatalogAdmin.IsCatalogAdmin("admin", ["admin"]) && CatalogAdmin.IsCatalogAdmin("Admin", ["  ADMIN  "])
    && !CatalogAdmin.IsCatalogAdmin("guest", ["admin"]) && !CatalogAdmin.IsCatalogAdmin("", ["admin"])
    && !CatalogAdmin.IsCatalogAdmin(null, ["admin"]) && !CatalogAdmin.IsCatalogAdmin("admin", [])
    && !CatalogAdmin.IsCatalogAdmin("admin", null) && !CatalogAdmin.IsCatalogAdmin("admin", ["  ", ""]),
    "catalog admin allow-list matches account names and denies empty/default list");
Assert(admin.Move("my-filter", "bottom").Ok, "catalog move accepts direction");
Assert(admin.Remove("my-filter").Ok && admin.ReadItems().Count == 0
    && !File.Exists(Path.Combine(adminRoot, "catalog", "my-filter.filter")),
    "catalog remove deletes custom entry and its filter file");
File.WriteAllText(Path.Combine(adminRoot, "imports", "bad.filter"), "Show\n    BaseType \"Unclosed\n");
var badPreview = admin.Preview("bad.filter");
Assert(badPreview.Valid && badPreview.Warnings.Any(w => w.Contains("unbalanced")),
    "catalog preview warns on unbalanced quotes");
File.WriteAllText(Path.Combine(adminRoot, "imports", "empty.filter"), "   \n");
Assert(!admin.Preview("empty.filter").Valid, "catalog preview rejects empty filter");
Assert(!admin.Preview("missing.filter").Valid, "catalog preview rejects missing import file");
Assert(!admin.Preview("../imports/my-filter.filter").Valid, "catalog preview rejects traversal names");

Console.WriteLine("ALL QUICK RULE TESTS PASSED");








sealed class FakeFilterService : IItemFilterService
{
    public ItemFilterState GetState() => ItemFilterState.Empty;
    public bool Reload() => false;
    public bool IsWorldItemVisible(uint entityId) => false;
    public ItemFilterResult GetWorldItemResult(uint entityId) => ItemFilterResult.Unevaluated;
    public IReadOnlyList<WorldEntitySnapshot> GetVisibleGroundItems(float? maxDistance = null) => [];
    public ItemFilterResult EvaluateItem(uint entityId) => ItemFilterResult.Unevaluated;
    public event Action<ItemFilterReloadedEventArgs>? FilterReloaded { add { } remove { } }
    public ItemFilterResult ParseAndEvaluate(string filterText, uint entityId, out string? customSound)
    {
        customSound = null;
        bool visible = !filterText.Contains("FAILME", StringComparison.Ordinal);
        return new ItemFilterResult(true, visible, 0, 0, 0, 0, -1, -1, -1, -1, -1, false);
    }
}

sealed class FakeDatRow : IDatRow
{
    readonly Dictionary<string, object?> _values;
    public FakeDatRow(string tableName, int rowIndex, Dictionary<string, object?> values)
    {
        TableName = tableName;
        RowIndex = rowIndex;
        _values = values;
    }
    public int RowIndex { get; }
    public string TableName { get; }
    public bool TryGetValue(string columnName, out object? value) => _values.TryGetValue(columnName, out value);
    public object? GetValue(string columnName) => _values.TryGetValue(columnName, out object? value) ? value : null;
    public string GetString(string columnName, string defaultValue = "") =>
        _values.TryGetValue(columnName, out object? value) && value is string text ? text : defaultValue;
    public int GetInt32(string columnName, int defaultValue = 0) =>
        _values.TryGetValue(columnName, out object? value) && value is int number ? number : defaultValue;
    public uint GetUInt32(string columnName, uint defaultValue = 0) =>
        _values.TryGetValue(columnName, out object? value) && value is uint number ? number : defaultValue;
    public long GetInt64(string columnName, long defaultValue = 0) =>
        _values.TryGetValue(columnName, out object? value) && value is long number ? number : defaultValue;
    public float GetSingle(string columnName, float defaultValue = 0f) =>
        _values.TryGetValue(columnName, out object? value) && value is float number ? number : defaultValue;
    public bool GetBool(string columnName, bool defaultValue = false) =>
        _values.TryGetValue(columnName, out object? value) && value is bool flag ? flag : defaultValue;
    public ulong? GetForeignRow(string columnName) =>
        _values.TryGetValue(columnName, out object? value) && value is ulong row ? row : null;
    public IReadOnlyList<string> GetStringArray(string columnName) =>
        _values.TryGetValue(columnName, out object? value) && value is IReadOnlyList<string> list ? list : [];
    public IReadOnlyList<int> GetInt32Array(string columnName) =>
        _values.TryGetValue(columnName, out object? value) && value is IReadOnlyList<int> list ? list : [];
    public IReadOnlyList<ulong> GetForeignRowArray(string columnName) =>
        _values.TryGetValue(columnName, out object? value) && value is IReadOnlyList<ulong> list ? list : [];
    public (int Min, int Max) GetInt32Interval(string columnName) => default;
}

sealed class FakeDatTable : IDatTable
{
    readonly int _stockRows;
    readonly IReadOnlyList<IDatRow> _rows;
    public FakeDatTable(string name, int stockRows, IReadOnlyList<IDatRow> rows)
    {
        Name = name;
        Language = "English";
        _stockRows = stockRows;
        _rows = rows;
    }
    public string Name { get; }
    public string Language { get; }
    public int RowCount => _stockRows + _rows.Count;
    public int RowStride => 0;
    public DatTableSchemaInfo? Schema => null;
    public IReadOnlyList<IDatRow> Rows => _rows;
    public IDatRow GetRow(int rowIndex)
    {
        int index = rowIndex - _stockRows;
        if (index < 0 || index >= _rows.Count) throw new ArgumentOutOfRangeException(nameof(rowIndex));
        return _rows[index];
    }
    public IDatRow? FindById(string id) => null;
    public IDatRow? FindFirst(string columnName, string value,
        StringComparison comparison = StringComparison.OrdinalIgnoreCase) => null;
}

sealed class FakeDatTableService : IDatTableService
{
    readonly Dictionary<string, IDatTable> _tables = new(StringComparer.OrdinalIgnoreCase);
    public FakeDatTableService(params FakeDatTable[] tables)
    {
        foreach (FakeDatTable table in tables) _tables[table.Name] = table;
    }
    public string ActiveLanguage => "English";
    public void SetLanguageOverride(string? language) { }
    public IDatTable? GetTable(string tableName, string? language = null) =>
        _tables.GetValueOrDefault(tableName.Replace(".datc64", "", StringComparison.OrdinalIgnoreCase));
    public IDatRow? GetRow(string tableName, int rowIndex, string? language = null) =>
        GetTable(tableName)?.GetRow(rowIndex);
    public IDatRow? FindRowById(string tableName, string id, string? language = null) => null;
    public string? GetClientString(string id, string? language = null) => null;
    public DatTableSchemaInfo? GetSchema(string tableName) => null;
    public IReadOnlyCollection<string> KnownSchemaTables => [.. _tables.Keys];
    public void InvalidateCache(string? tableName = null) { }
}
