using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;
using LocalExile.Client.Sdk.Protocol;
using Loc = LocalExile.Mods.ServerFilters.Client.ServerFiltersLoc;

namespace LocalExile.Mods.ServerFilters.Client;

/// <summary>
/// LECE client half of <c>serverfilters</c>: receives the catalog and subscriptions from the server half over
/// ServerBridge, downloads subscribed filters into ordinary local <c>.filter</c> files in
/// <c>Documents\My Games\Path of Exile</c>, and reloads the active filter when it changes.
/// User rules are kept separately in <c>customizations.json</c> and re-applied after every server update.
/// An ImGui overlay panel (Alt+Shift+F) lists filters and lets the player subscribe and edit custom rules.
/// It never writes into <c>OnlineFilters</c>, so GGG's online-filter machinery and retail do not touch these files.
/// </summary>
public sealed class ServerFiltersClientMod : IClientMod
{
    const string Title = "Server Filters";
    const string FilePrefix = ServerFiltersProtocol.FilterFilePrefix;
    const string BaseFolderName = "base";
    const int MaxFileNameLength = 96;
    const string ToggleKeybindId = "serverfilters.toggle_panel";
    const string BodyFontPath = "Art/2DArt/Fonts/Fontin-Regular.ttf";
    const string TitleFontPath = "Art/2DArt/Fonts/Fontin-SmallCaps.ttf";
    const string ChineseFontPath = "Art/2DArt/Fonts/hkyt.ttf";

    enum PoeButtonKind { Neutral, Primary, Danger }

    readonly record struct QuickModCondition(int Group, int Tier, int MinCount, bool OrPrevious)
    {
        public QuickModCondition(int group, int tier) : this(group, tier, 1, false) { }
        public QuickModCondition(int group, int tier, int minCount) : this(group, tier, minCount, false) { }
    }
    const int MaxQuickModMinCount = 4;
    static readonly string[] QuickModCountLabels = ["1 (any)", "2+", "3+", "4+"];
    static readonly string[] RuleSortLabels = ["Sort A-Z", "Sort Z-A", "Enabled first"];
    static readonly string[] RuleTypeFilterLabels = ["Type: All", "Type: Quick", "Type: Raw"];
    internal enum RuleSortMode { NameAscending = 0, NameDescending = 1, EnabledFirst = 2 }

    struct QuickStyle
    {
        public bool FontSizeOn;
        public int FontSize;
        public bool TextColorOn;
        public int TextR, TextG, TextB, TextA;
        public bool BorderColorOn;
        public int BorderR, BorderG, BorderB, BorderA;
        public bool BackgroundColorOn;
        public int BackgroundR, BackgroundG, BackgroundB, BackgroundA;
        public bool MinimapOn;
        public int MinimapSize, MinimapShape, MinimapColor;
        public bool EffectOn;
        public int EffectColor;
        public bool EffectTemp;
        public bool SoundOn;
        public int SoundId, SoundVolume;

        public static QuickStyle Default => new()
        {
            FontSize = 36,
            TextR = 255, TextG = 255, TextB = 255, TextA = 255,
            BorderR = 200, BorderG = 160, BorderB = 70, BorderA = 255,
            BackgroundR = 30, BackgroundG = 24, BackgroundB = 12, BackgroundA = 230,
            MinimapSize = 1, MinimapShape = 2, MinimapColor = 5,
            EffectColor = 10,
            SoundId = 3, SoundVolume = 300,
        };

        public readonly bool HasAny => FontSizeOn || TextColorOn || BorderColorOn
            || BackgroundColorOn || MinimapOn || EffectOn || SoundOn;
    }

    static readonly string[] StyleColors =
        ["Red", "Green", "Blue", "Brown", "White", "Yellow", "Cyan", "Grey", "Orange", "Pink", "Purple"];
    static readonly string[] StyleShapes =
    [
        "Circle", "Cross", "Diamond", "Hexagon", "Kite", "Moon", "Pentagon", "Raindrop",
        "Square", "Star", "Triangle", "UpsideDownHouse",
    ];
    static readonly string[] MinimapSizes = ["Small", "Medium", "Large"];

    internal readonly record struct HoverConditionResult(string Text, bool Pass, bool Evaluated);

    readonly record struct QuickRuleFields(
        bool Hide, ulong ClassMask, int RarityIndex, string Base, string GemType,
        int ItemLevelMin, int ItemLevelMax, int QualityMin, int QualityMax,
        int SocketsMin, int SocketsMax, int LinksMin, int LinksMax, int StackMin, int StackMax,
        bool Corrupted, int Identified, bool Mirrored, bool Fractured, bool Synthesised, bool Enchanted,
        int InfluenceMask, string SocketGroup, string SocketColors, int SpecialMask,
        int MapTierMin, int MapTierMax, int GemLevelMin, int GemLevelMax,
        int AreaLevelMin, int AreaLevelMax, int DropLevelMin, int DropLevelMax,
        int WidthMin, int WidthMax, int HeightMin, int HeightMax,
        int[]? ExtraMin, int[]? ExtraMax,
        QuickModCondition[]? Mods, QuickStyle Style);

    static readonly string[] QuickInfluenceLabels =
        ["Shaper", "Elder", "Crusader", "Redeemer", "Hunter", "Warlord", "None"];
    static readonly string[] QuickIdentifiedLabels = ["Any", "Identified", "Unidentified"];
    const int QuickInfluenceNoneBit = 1 << 6;

    // PoE-inspired stone, bronze and parchment palette for the overlay panel.
    static readonly uint PoeWindowBg = OverlayColors.Rgba(10, 7, 6, 252);
    static readonly uint PoeChildBg = OverlayColors.Rgba(17, 10, 8, 242);
    static readonly uint PoePopupBg = OverlayColors.Rgba(15, 9, 7, 252);
    static readonly uint PoeBorder = OverlayColors.Rgba(128, 86, 42, 235);
    static readonly uint PoeTitleBg = OverlayColors.Rgba(23, 13, 9, 255);
    static readonly uint PoeTitleActive = OverlayColors.Rgba(38, 22, 14, 255);
    static readonly uint PoeFrameBg = OverlayColors.Rgba(24, 15, 12, 255);
    static readonly uint PoeFrameHover = OverlayColors.Rgba(42, 26, 18, 255);
    static readonly uint PoeFrameActive = OverlayColors.Rgba(62, 38, 23, 255);
    static readonly uint PoeButtonBg = OverlayColors.Rgba(42, 27, 19, 250);
    static readonly uint PoeButtonHover = OverlayColors.Rgba(75, 47, 27, 255);
    static readonly uint PoeButtonActive = OverlayColors.Rgba(100, 64, 34, 255);
    static readonly uint PoePrimary = OverlayColors.Rgba(202, 126, 46, 255);
    static readonly uint PoeHeader = OverlayColors.Rgba(50, 29, 18, 240);
    static readonly uint PoeHeaderHover = OverlayColors.Rgba(82, 50, 27, 250);
    static readonly uint PoeHeaderActive = OverlayColors.Rgba(110, 68, 34, 255);
    static readonly uint PoeSeparator = OverlayColors.Rgba(108, 70, 34, 205);
    static readonly uint PoeScrollBg = OverlayColors.Rgba(12, 8, 7, 235);
    static readonly uint PoeScrollGrab = OverlayColors.Rgba(92, 60, 30, 235);
    static readonly uint PoeScrollGrabHover = OverlayColors.Rgba(138, 92, 44, 255);
    static readonly uint PoeScrollGrabActive = OverlayColors.Rgba(172, 118, 56, 255);
    static readonly uint PoeGold = OverlayColors.Rgba(244, 192, 118, 255);
    static readonly uint PoeWhite = OverlayColors.Rgba(255, 246, 228, 255);
    static readonly uint PoeGoldDim = OverlayColors.Rgba(182, 140, 82, 255);
    static readonly uint PoeOrange = OverlayColors.Rgba(236, 148, 58, 255);
    static readonly uint PoeOrangeSoft = OverlayColors.Rgba(172, 102, 42, 230);
    static readonly uint PoeText = OverlayColors.Rgba(232, 214, 188, 255);
    static readonly uint PoeMuted = OverlayColors.Rgba(158, 134, 106, 255);
    static readonly uint PoeOk = OverlayColors.Rgba(146, 190, 120, 255);
    static readonly uint PoeWarn = OverlayColors.Rgba(238, 184, 92, 255);
    static readonly uint PoeChipBg = OverlayColors.Rgba(32, 20, 16, 245);
    static readonly uint PoeCardBg = OverlayColors.Rgba(21, 12, 9, 248);
    static readonly uint PoeCardSelectedBg = OverlayColors.Rgba(34, 19, 12, 250);
    static readonly uint PoeCardBorder = OverlayColors.Rgba(88, 58, 30, 215);

    static readonly string[] QuickClasses =
    [
        "Any class",
        "One Hand Swords", "Thrusting One Hand Swords", "Two Hand Swords",
        "One Hand Axes", "Two Hand Axes",
        "One Hand Maces", "Two Hand Maces", "Sceptres",
        "Rune Daggers", "Daggers", "Claws", "Wands", "Staves", "Warstaves", "Bows",
        "Quivers", "Shields",
        "Helmets", "Body Armours", "Gloves", "Boots",
        "Belts", "Amulets", "Rings", "Jewels", "Abyss Jewels",
        "Life Flasks", "Mana Flasks", "Hybrid Flasks", "Utility Flasks",
        "Critical Utility Flasks", "Tinctures",
        "Skill Gems", "Support Gems",
        "Divination Cards", "Stackable Currency", "Maps", "Map Fragments", "Shards",
        "Relics", "Sanctified Relics", "Contracts", "Blueprints", "Expedition Logbooks",
    ];

    static readonly string[] QuickNumericKeywords =
    [
        "ItemLevel", "Quality", "Sockets", "LinkedSockets", "StackSize", "MapTier",
        "GemLevel", "AreaLevel", "DropLevel", "Width", "Height",
        "CorruptedMods", "BaseArmour", "BaseEvasion", "BaseEnergyShield", "BaseWard",
        "BaseDefencePercentile", "MemoryStrands", "EnchantmentPassiveNum",
        "HasSearingExarchImplicit", "HasEaterOfWorldsImplicit",
    ];
    const int FirstExtraNumeric = 11;
    static readonly string[] QuickExtraNumericLabels =
    [
        "Corrupted mods", "Base armour", "Base evasion", "Base energy shield", "Base ward",
        "Base defence %", "Memory strands", "Enchant passives",
        "Searing Exarch implicits", "Eater of Worlds implicits",
    ];
    static readonly int[] QuickNumericLimits =
    [
        100, 100, 6, 6, 999, 60, 99, 100, 100, 10, 10,
        10, 100000, 100000, 100000, 10000, 100, 255, 30, 6, 6,
    ];
    static readonly (string Keyword, string Label)[] QuickSpecialStates =
    [
        ("Replica", "Replica"),
        ("TwiceCorrupted", "Twice corrupted"),
        ("Scourged", "Scourged"),
        ("Foulborn", "Foulborn"),
        ("Vestigial", "Vestigial"),
        ("Imbued", "Imbued"),
        ("Exceptional", "Exceptional"),
        ("TransfiguredGem", "Transfigured gem"),
        ("IsVaalUnique", "Vaal unique"),
        ("HasVaalUniqueMod", "Vaal unique mod"),
        ("HasCruciblePassiveTree", "Crucible tree"),
        ("HasImplicitMod", "Has implicit mod"),
        ("AlternateQuality", "Alt quality"),
        ("BlightedMap", "Blighted map"),
        ("UberBlightedMap", "Uber blighted"),
        ("ShapedMap", "Shaped map"),
        ("ElderMap", "Elder map"),
        ("MirageMap", "Mirage map"),
        ("ZanaMemory", "Zana memory"),
    ];

    static readonly string[] QuickTemplateLabels =
    [
        "Show 6-link body armour",
        "Show RGB body armour",
        "Show T1 life body armour",
        "Show ilvl 84+ rare body armour",
        "Show influenced body armour",
        "Show T14+ maps",
        "Show unid rare rings/amulets",
        "Show enchanted helmets",
        "Hide normal body armour",
        "Show T1 life + two resists body armour",
        "Show T16+ maps",
        "Show 20/20 gems",
        "Show currency",
        "Show rare ilvl 84+ jewels",
        "Show 4-white-socket body armour",
        "Show T1 life + 2+ resists body armour",
        "Show 90%+ defence body armour",
        "Show 4+ link body armour",
        "Show movement speed boots",
        "Show rare helmets/gloves/boots ilvl 60+",
        "Show 2+ good explicit body armour",
    ];

    static readonly (string Label, string Text)[] RawRuleSnippets =
    [
        ("Show 6-links", "Show\n    LinkedSockets >= 6\n    SetFontSize 45\n    SetBorderColor 0 255 255 255"),
        ("Show RGB sockets", "Show\n    SocketGroup \"RGB\"\n    SetFontSize 40\n    SetBorderColor 0 255 0 255"),
        ("Show uniques", "Show\n    Rarity Unique\n    SetFontSize 42\n    SetBorderColor 255 178 0 255"),
        ("Show currency", "Show\n    Class \"Stackable Currency\"\n    SetFontSize 40\n"
            + "    SetBorderColor 255 200 100 255"),
        ("Show T14+ maps", "Show\n    Class \"Maps\"\n    MapTier >= 14\n    SetFontSize 40"),
        ("Hide normal items", "Hide\n    Rarity Normal"),
        ("Show influenced rares", "Show\n    Rarity Rare\n"
            + "    HasInfluence Shaper Elder Crusader Redeemer Hunter Warlord\n"
            + "    SetBorderColor 255 120 255 255"),
        ("Show T16+ maps", "Show\n    Class \"Maps\"\n    MapTier >= 16\n    SetFontSize 45"),
        ("Show 20/20 gems", "Show\n    Class \"Skill Gems\" \"Support Gems\"\n    GemLevel >= 20\n"
            + "    Quality >= 20\n    SetFontSize 45"),
        ("Show fractured items", "Show\n    FracturedItem True\n    SetBorderColor 220 180 60 255"),
        ("Show enchanted helmets", "Show\n    Class \"Helmets\"\n    AnyEnchantment True\n"
            + "    SetBackgroundColor 30 60 90 255"),
        ("Show ilvl 86+ rares", "Show\n    Rarity Rare\n    ItemLevel >= 86\n    SetFontSize 38"),
        ("Show replica uniques", "Show\n    Rarity Unique\n    Replica True\n    SetFontSize 45\n"
            + "    SetBorderColor 0 200 255 255"),
        ("Show blighted maps", "Show\n    Class \"Maps\"\n    BlightedMap True\n    SetFontSize 45"),
        ("Show 60+ memory strands", "Show\n    MemoryStrands >= 60\n    SetBorderColor 160 80 255 255"),
        ("Show 2 corrupted mods", "Show\n    Corrupted True\n    CorruptedMods >= 2\n"
            + "    SetBorderColor 255 60 60 255"),
    ];

    static readonly string[] HoverStyleKeywords =
    [
        "SetFontSize", "SetTextColor", "SetBorderColor", "SetBackgroundColor", "MinimapIcon",
        "PlayEffect", "PlayAlertSound", "PlayAlertSoundPositional", "DisableDropSound",
        "EnableDropSound", "DisableDropSoundIfAlertSound", "EnableDropSoundIfAlertSound",
        "CustomAlertSound", "CustomAlertSoundOptional",
    ];

    internal static readonly HashSet<string> KnownFilterConditions = new(StringComparer.OrdinalIgnoreCase)
    {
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
    };

    static readonly string[] QuickRarityLabels =
    [
        "Any rarity", "Normal only", "Magic only", "Rare only", "Unique only",
        "Normal or Magic", "Rare or Unique",
    ];

    static readonly string[] QuickRarityConditions =
    [
        "", "Rarity Normal", "Rarity Magic", "Rarity Rare", "Rarity Unique",
        "Rarity <= Magic", "Rarity >= Rare",
    ];

    IClientContext? _ctx;
    PoeGameArt? _art;
    readonly GameCursor _gameCursor = new();
    OverlayFontHandle _bodyFont;
    OverlayFontHandle _titleFont;
    readonly List<OverlayFontHandle> _retiredFonts = [];
    ClientSettingsStore? _clientSettings;
    LocalFilterStateStore? _store;
    CustomizationStore? _customizations;
    RuleProfileStore? _profiles;
    PickerPrefsStore? _pickerPrefs;
    QuickTemplateStore? _quickTemplates;
    string _profileName = "";
    string _quickTemplateName = "";
    readonly Dictionary<string, List<List<UserFilterRule>>> _undoHistory =
        new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, List<List<UserFilterRule>>> _redoHistory =
        new(StringComparer.OrdinalIgnoreCase);
    const int MaxRuleHistory = 50;
    string _dataDirectory = "";
    readonly Dictionary<string, FilterSummary> _catalog = new(StringComparer.OrdinalIgnoreCase);
    readonly List<FilterSummary> _orderedCatalog = [];
    readonly List<QuickPreset> _serverPresets = [];
    readonly HashSet<string> _subscribed = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _requested = new(StringComparer.OrdinalIgnoreCase);
    bool _unloading;

    // Overlay panel state (game-thread only)
    bool _panelOpen;
    string? _customizingFilterId;
    string _ruleDraft = "";
    int _editingRuleIndex = -1;
    int _inspectRuleIndex = -1;
    bool _ruleDraftNeedsSync;
    string? _armedButtonKey;
    readonly HashSet<string> _buttonsSeenThisFrame = new(StringComparer.Ordinal);
    readonly List<string> _focusablesThisFrame = [];
    string? _focusedKey;
    bool _activateThisFrame;
    int _pendingFocus;
    volatile bool _pendingActivate;
    volatile bool _pendingClose;
    volatile bool _keyboardCaptured;
    float _panelX = float.NaN;
    float _panelY = float.NaN;
    float _panelH = 660f;
    uint _panelDispW;
    uint _panelDispH;
    bool _quickHide = true;
    bool _quickEditing;
    bool _addRuleOpen = true;
    bool _rawRuleOpen;
    bool _filtersCollapsed;
    bool _scrollToEditor;
    bool _scrollToCustomization;
    bool _pointerOverControl;
    ulong _quickClassMask = 1UL << 1;
    int _quickRarityIndex;
    string _quickBase = "";
    int _quickItemLevelMin;
    int _quickItemLevelMax;
    int _quickQualityMin;
    int _quickQualityMax;
    int _quickSocketsMin;
    int _quickSocketsMax;
    int _quickLinksMin;
    int _quickLinksMax;
    int _quickStackMin;
    int _quickStackMax;
    bool _quickCorrupted;
    int _quickIdentified;
    bool _quickMirrored;
    bool _quickFractured;
    bool _quickSynthesised;
    bool _quickEnchanted;
    int _quickInfluenceMask;
    string _quickSocketGroup = "";
    string _quickSocketColors = "";
    int _quickSpecialMask;
    readonly int[] _quickExtraMin = new int[QuickExtraNumericLabels.Length];
    readonly int[] _quickExtraMax = new int[QuickExtraNumericLabels.Length];
    int _quickMapTierMin;
    int _quickMapTierMax;
    int _quickGemLevelMin;
    int _quickGemLevelMax;
    string _quickGemType = "";
    int _quickAreaLevelMin;
    int _quickAreaLevelMax;
    int _quickDropLevelMin;
    int _quickDropLevelMax;
    int _quickWidthMin;
    int _quickWidthMax;
    int _quickHeightMin;
    int _quickHeightMax;
    const int MaxQuickMods = 8;
    readonly List<QuickModCondition> _quickMods = [];
    int _quickTab;
    string _modSearch = "";
    bool _modSearchFocus;
    bool _pickerAvailableOnly;
    string _classSearch = "";
    bool _classSearchFocus;
    string _baseSearch = "";
    bool _baseSearchFocus;
    string _templateSearch = "";
    string _snippetSearch = "";
    string _catalogSearch = "";
    bool _onlySubscribedFilters;
    int _ruleTypeFilter;
    int _ruleSortMode;
    bool _autoCustomizationsRequest;
    string _ruleSearch = "";
    bool _onlyEnabledRules;
    bool _onlyMatchingRules;
    int _dragRuleIndex = -1;
    float _dragRuleOffset;
    QuickStyle _quickStyle = QuickStyle.Default;
    uint _hoverTestEntityId;
    string _hoverTestLabel = "";
    int _hoverTestItemLevel;
    string _hoverTestRuleKey = "";
    bool _hoverTestOverall;
    bool _hoverTestSupported;
    readonly List<HoverConditionResult> _hoverTestConditions = [];
    string _hoverRulesKey = "";
    readonly List<(bool Supported, bool Matched)> _hoverRulesResults = [];
    HoveredItemInfo? _hoverTestInventoryItem;
    ItemDetails? _hoverTestInventoryDetails;
    string _hoverTestInventoryKey = "";

    // If the game rejects a customized or server-updated render, restore the previous file.
    sealed record PendingRollback(
        string FilterId,
        string Path,
        string Previous,
        bool Existed,
        string Written,
        bool RestoreMetadata = false,
        string BasePath = "",
        string PreviousBase = "",
        bool BaseExisted = false,
        LocalFilterState? PreviousState = null,
        bool HadPreviousState = false);

    PendingRollback? _pendingRollback;

    public void Load(IClientContext context)
    {
        _ctx = context;
        _unloading = false;
        _art = new PoeGameArt(context.Game.Overlay, message => context.Logger.Warn(message));
        _dataDirectory = context.ModDataDirectory;
        if (string.IsNullOrWhiteSpace(_dataDirectory))
            _dataDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LocalExile",
                "ServerFilters");
        _clientSettings = new ClientSettingsStore(_dataDirectory);
        try { _clientSettings.Load(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or NotSupportedException)
        {
            context.Logger.Warn($"reading client settings failed: {e.Message}");
        }
        Loc.Init(context, _clientSettings.Language);
        RefreshBaseLocalization(context);
        LoadPoeFonts(context);
        _store = new LocalFilterStateStore(_dataDirectory);
        _customizations = new CustomizationStore(_dataDirectory);
        try { _store.Load(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or NotSupportedException)
        {
            context.Logger.Warn($"reading local filter manifest failed: {e.Message}");
        }
        try { _customizations.Load(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or NotSupportedException)
        {
            context.Logger.Warn($"reading local filter customizations failed: {e.Message}");
        }
        _profiles = new RuleProfileStore(_dataDirectory);
        try { _profiles.Load(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or NotSupportedException)
        {
            context.Logger.Warn($"reading rule profiles failed: {e.Message}");
        }
        _pickerPrefs = new PickerPrefsStore(_dataDirectory);
        try { _pickerPrefs.Load(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or NotSupportedException)
        {
            context.Logger.Warn($"reading picker preferences failed: {e.Message}");
        }
        _quickTemplates = new QuickTemplateStore(_dataDirectory);
        try { _quickTemplates.Load(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or NotSupportedException)
        {
            context.Logger.Warn($"reading quick templates failed: {e.Message}");
        }

        try
        {
            ExplicitModTable.Instance.RefreshDynamic(
                context.Game.DatTables,
                message => context.Logger.Info(message));
        }
        catch (Exception e)
        {
            context.Logger.Warn($"loading dynamic explicit mods failed: {e.Message}");
        }

        context.TrackDisposable(
            context.Net.OnGameThread<CatalogSnapshot>(OnCatalog, ServerFiltersProtocol.MsgCatalog));
        context.TrackDisposable(
            context.Net.OnGameThread<SubscriptionState>(OnSubscriptions, ServerFiltersProtocol.MsgSubscriptions));
        context.TrackDisposable(
            context.Net.OnGameThread<FilterContent>(OnFilterContent, ServerFiltersProtocol.MsgFilterContent));
        context.TrackDisposable(
            context.Net.OnGameThread<SyncStatus>(OnSyncStatus, ServerFiltersProtocol.MsgSyncStatus));
        context.TrackDisposable(
            context.Net.OnGameThread<CustomizationsSnapshot>(OnCustomizations,
                ServerFiltersProtocol.MsgCustomizations));
        context.TrackDisposable(
            context.Net.OnGameThread<PresetSnapshot>(OnPresets, ServerFiltersProtocol.MsgPresets));
        context.TrackDisposable(
            context.Net.OnGameThread<OpenPanel>(_ => OpenPanelFromServer(), ServerFiltersProtocol.MsgOpenPanel));
        context.TrackDisposable(
            context.Net.OnGameThread<CursorState>(OnCursor, ServerFiltersProtocol.MsgCursor));

        context.Net.HandshakeCompleted += OnHandshakeCompleted;
        context.Game.ItemFilter.FilterReloaded += OnFilterReloaded;
        context.TrackDisposable(context.Game.Input.Keybinds.Register(
            ToggleKeybindId,
            Loc.T("Server Filters: toggle panel"),
            KeyChord.FromKey('F', KeyModifiers.Alt | KeyModifiers.Shift),
            () => OnGameThread(TogglePanel),
            allowWhenTextInputFocused: false,
            suppressGameInput: true));
        context.TrackDisposable(context.Game.Input.OnKey(
            OnPanelKey, priority: 0, allowWhenTextInputFocused: false));
        context.TrackDisposable(
            context.Game.Overlay.RegisterRenderer(
                "serverfilters.panel", DrawPanel, priority: 20, drawWhenHidden: true));
        if (context.Net.IsHandshakeComplete) RequestInitialServerState();

        context.Logger.Info("Server Filters client loaded.");
    }

    static string? FindCyrillicFont(bool bold)
    {
        var candidates = new List<string>();
        string fontsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (!string.IsNullOrWhiteSpace(fontsFolder))
        {
            string[] names = bold
                ? ["segoeuib.ttf", "arialbd.ttf", "tahomabd.ttf"]
                : ["segoeui.ttf", "arial.ttf", "tahoma.ttf"];
            foreach (string name in names) candidates.Add(Path.Combine(fontsFolder, name));
        }
        if (bold)
        {
            candidates.AddRange(
            [
                "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf",
                "/usr/share/fonts/truetype/noto/NotoSans-Bold.ttf",
                "/usr/share/fonts/TTF/DejaVuSans-Bold.ttf",
            ]);
        }
        else
        {
            candidates.AddRange(
            [
                "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
                "/usr/share/fonts/truetype/noto/NotoSans-Regular.ttf",
                "/usr/share/fonts/TTF/DejaVuSans.ttf",
                "/System/Library/Fonts/Supplemental/Arial.ttf",
            ]);
        }
        foreach (string candidate in candidates)
            if (File.Exists(candidate)) return candidate;
        return null;
    }

    void LoadPoeFonts(IClientContext context)
    {
        // Latin clients use the game's Fontin faces. Chinese needs the game's CJK face (hkyt.ttf);
        // Fontin has no Cyrillic glyphs, so Russian uses an installed desktop Cyrillic face.
        string bodyPath = BodyFontPath;
        string titlePath = TitleFontPath;
        OverlayFontGlyphRange bodyRange = OverlayFontGlyphRange.Default;
        OverlayFontGlyphRange titleRange = OverlayFontGlyphRange.Default;
        if (Loc.IsChinese)
        {
            bodyPath = ChineseFontPath;
            titlePath = ChineseFontPath;
            bodyRange = OverlayFontGlyphRange.ChineseSimplified;
            titleRange = OverlayFontGlyphRange.ChineseSimplified;
        }
        else if (Loc.IsRussian)
        {
            bodyRange = OverlayFontGlyphRange.Cyrillic;
            titleRange = OverlayFontGlyphRange.Cyrillic;
            if (FindCyrillicFont(bold: false) is { } cyrillicBody)
                bodyPath = cyrillicBody;
            titlePath = FindCyrillicFont(bold: true) ?? bodyPath;
        }
        try
        {
            _bodyFont = context.Game.Overlay.LoadFontFromFile(bodyPath, 32f, bodyRange);
        }
        catch (Exception e)
        {
            context.Logger.Warn($"loading game font {bodyPath} failed: {e.Message}");
        }
        try
        {
            _titleFont = context.Game.Overlay.LoadFontFromFile(titlePath, 32f, titleRange);
        }
        catch (Exception e)
        {
            context.Logger.Warn($"loading game font {titlePath} failed: {e.Message}");
        }
    }

    OverlayFontHandle BodyFont => _bodyFont.IsValid ? _bodyFont : OverlayFontHandle.Default;
    OverlayFontHandle TitleFont => _titleFont.IsValid ? _titleFont : BodyFont;

    void ReloadPoeFonts(IClientContext context)
    {
        // Fonts may still be on the current frame's font stack; retire the old handles until unload.
        if (_bodyFont.IsValid) _retiredFonts.Add(_bodyFont);
        if (_titleFont.IsValid) _retiredFonts.Add(_titleFont);
        _bodyFont = default;
        _titleFont = default;
        LoadPoeFonts(context);
    }

    void RefreshBaseLocalization(IClientContext ctx)
    {
        ExplicitBaseTable.Instance.ApplyLocalization(ctx.Game.DatTables, Loc.Language,
            message => ctx.Logger.Info(message));
    }

    void ApplyLanguagePreference(ServerFiltersLanguagePreference preference)
    {
        if (_ctx is not { } ctx) return;
        string canonicalBase = ExplicitBaseTable.Instance.CanonicalList(_quickBase);
        Loc.SetPreference(preference);
        RefreshBaseLocalization(ctx);
        if (_quickBase.Length > 0)
            _quickBase = ExplicitBaseTable.Instance.DisplayList(canonicalBase);
        if (_clientSettings is not null)
        {
            _clientSettings.Language = Loc.PreferenceTag;
            try { _clientSettings.Save(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ctx.Logger.Warn($"saving client settings failed: {e.Message}");
            }
        }
        ReloadPoeFonts(ctx);
    }

    public void Unload()
    {
        _unloading = true;
        if (_ctx is not null)
        {
            _ctx.Net.HandshakeCompleted -= OnHandshakeCompleted;
            _ctx.Game.ItemFilter.FilterReloaded -= OnFilterReloaded;
            if (_bodyFont.IsValid) _ctx.Game.Overlay.DestroyFont(_bodyFont);
            if (_titleFont.IsValid) _ctx.Game.Overlay.DestroyFont(_titleFont);
            foreach (OverlayFontHandle font in _retiredFonts)
                if (font.IsValid) _ctx.Game.Overlay.DestroyFont(font);
        }
        _retiredFonts.Clear();
        _bodyFont = default;
        _titleFont = default;
        _clientSettings = null;
        _ctx = null;
        _art = null;
        _catalog.Clear();
        _orderedCatalog.Clear();
        _serverPresets.Clear();
        _subscribed.Clear();
        _requested.Clear();
        ClosePanel();
        _customizingFilterId = null;
        _ruleDraft = "";
        _editingRuleIndex = -1;
        _inspectRuleIndex = -1;
        _pendingRollback = null;
        _buttonsSeenThisFrame.Clear();
        _focusablesThisFrame.Clear();
        _keyboardCaptured = false;
        _gameCursor.Dispose(_ctx);
        _gameCursor.Restore();
        _panelX = float.NaN;
        _panelY = float.NaN;
    }

    void OnGameThread(Action action)
    {
        if (_unloading || _ctx is not { } ctx) return;
        if (ctx.Scheduler.IsOnGameThread) action();
        else ctx.Scheduler.RunOnGameThread(() => { if (!_unloading) action(); });
    }

    // ---- Server messages ------------------------------------------------------------------------------------------

    void OnHandshakeCompleted(ServerHandshake _) => RequestInitialServerState();

    void RequestInitialServerState()
    {
        RequestSync();
        if (_customizations is { Items.Count: 0 })
            RequestCustomizationsFromServer(automatic: true);
    }

    void RequestSync()
    {
        try
        {
            if (_ctx?.Net.IsHandshakeComplete == true)
                _ctx.Net.Send(new RequestSync(), ServerFiltersProtocol.MsgRequestSync);
        }
        catch (Exception e)
        {
            _ctx?.Logger.Warn($"RequestSync failed: {e.Message}");
        }
    }

    void OnCatalog(CatalogSnapshot snapshot)
    {
        if (_unloading) return;
        _catalog.Clear();
        _orderedCatalog.Clear();
        foreach (FilterSummary? entry in snapshot?.Filters ?? [])
        {
            if (entry is null || !ServerFiltersProtocol.IsValidId(entry.Id)) continue;
            _catalog[entry.Id] = entry;
        }
        _orderedCatalog.AddRange(_catalog.Values.OrderBy(e => e.Id, StringComparer.OrdinalIgnoreCase));
        if (_subscribed.Count > 0) RequestMissing();
    }

    void OnSubscriptions(SubscriptionState state)
    {
        if (_unloading) return;
        _subscribed.Clear();
        foreach (string? id in state?.FilterIds ?? [])
            if (ServerFiltersProtocol.IsValidId(id)) _subscribed.Add(id!);
        _requested.Clear();
        CleanupUnsubscribed();
        RequestMissing();
        if (_customizingFilterId is string cid && !_subscribed.Contains(cid)) _customizingFilterId = null;
    }

    void OnSyncStatus(SyncStatus status)
    {
        if (_unloading) return;
        _requested.Clear();
        if (!status.Ok) Toast(status.Message, ToastSeverity.Warning);
        else if (!string.IsNullOrWhiteSpace(status.Message)) Toast(status.Message, ToastSeverity.Info);
    }

    void OnPresets(PresetSnapshot snapshot)
    {
        if (_unloading) return;
        _serverPresets.Clear();
        foreach (QuickPreset? preset in snapshot?.Presets ?? [])
        {
            if (preset is null) continue;
            string name = (preset.Name ?? "").Trim();
            string rule = (preset.Rule ?? "").Trim();
            if (name.Length == 0 || name.Length > 80) continue;
            if (rule.Length == 0 || rule.Length > 8192) continue;
            _serverPresets.Add(new QuickPreset(name, rule));
            if (_serverPresets.Count >= 100) break;
        }
    }

    void OnCustomizations(CustomizationsSnapshot snapshot)
    {
        if (_unloading) return;
        bool automatic = _autoCustomizationsRequest;
        _autoCustomizationsRequest = false;
        if (!string.IsNullOrWhiteSpace(snapshot?.Error))
        {
            Toast(Loc.T("Server customizations: {0}", snapshot.Error), ToastSeverity.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(snapshot?.Json))
        {
            if (!automatic)
                Toast(Loc.T("No customizations saved on the server for this account."), ToastSeverity.Info);
            return;
        }
        try
        {
            ApplyImportedCustomizations(snapshot.Json!, Loc.T("the server"));
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException
            or NotSupportedException)
        {
            Toast(Loc.T("Server download failed: {0}", e.Message), ToastSeverity.Warning);
        }
    }

    void OnCursor(CursorState state)
    {
        if (_unloading) return;
        _gameCursor.SetMtxCursor(state?.Art ?? "");
    }

    void OnFilterContent(FilterContent content)
    {
        if (_unloading || _ctx is null || _store is null) return;
        if (content is null || !ServerFiltersProtocol.IsValidId(content.Id)) return;
        _requested.Remove(content.Id);
        if (!_subscribed.Contains(content.Id)) return;

        string text = content.Content ?? "";
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length > ServerFiltersProtocol.MaxFilterBytes)
        {
            Fail(Loc.T("Filter '{0}' is too large ({1} bytes).", content.Name, bytes.Length));
            return;
        }
        string sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!string.Equals(sha, content.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            Fail(Loc.T("Filter '{0}' failed its checksum check.", content.Name));
            return;
        }
        if (_catalog.TryGetValue(content.Id, out FilterSummary? summary)
            && !string.Equals(sha, summary.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            // The server file changed between its catalog snapshot and this content response.
            _catalog[content.Id] = summary with
            {
                Name = content.Name ?? summary.Name,
                Version = content.Version ?? summary.Version,
                Sha256 = sha,
                Size = bytes.Length,
            };
            _orderedCatalog.Clear();
            _orderedCatalog.AddRange(_catalog.Values.OrderBy(e => e.Id, StringComparer.OrdinalIgnoreCase));
            _ctx.Logger.Info($"filter '{content.Id}' content is newer than the last catalog snapshot.");
        }

        string basePath = BasePath(content.Id);
        string previousBase = "";
        bool previousBaseExisted = false;
        try
        {
            Directory.CreateDirectory(GetBaseFolder());
            previousBaseExisted = File.Exists(basePath);
            if (previousBaseExisted) previousBase = File.ReadAllText(basePath, Encoding.UTF8);
            AtomicWrite(basePath, text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Fail(Loc.T("Could not cache filter '{0}': {1}", content.Name, e.Message));
            return;
        }

        string folder = GetFilterFolder();
        string fileName = EnsureFileName(content.Id, content.Name ?? content.Id, folder);
        string path = Path.Combine(folder, fileName);
        bool existed = _store.Items.TryGetValue(content.Id, out LocalFilterState? old);
        bool changed = !existed
            || !string.Equals(old!.Sha256, sha, StringComparison.OrdinalIgnoreCase)
            || old.FileName != fileName;
        string rendered = Render(content.Id, text);
        string previous = "";
        bool previousExisted = false;

        try
        {
            Directory.CreateDirectory(folder);
            previousExisted = File.Exists(path);
            if (previousExisted) previous = File.ReadAllText(path, Encoding.UTF8);
            AtomicWrite(path, rendered);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Fail(Loc.T("Could not write filter '{0}': {1}", content.Name, e.Message));
            return;
        }

        if (existed && old!.FileName != fileName)
            TryDeleteInactive(Path.Combine(folder, old.FileName));

        _store.Items[content.Id] = new LocalFilterState
        {
            Id = content.Id,
            Name = content.Name ?? content.Id,
            Version = content.Version ?? "",
            Sha256 = sha,
            FileName = fileName,
            UpdatedUtc = DateTime.UtcNow.ToString("O"),
        };
        SaveStore();

        if (changed)
        {
            bool active = IsActiveFilter(path);
            if (active)
            {
                _pendingRollback = new PendingRollback(
                    content.Id,
                    path,
                    previous,
                    previousExisted,
                    rendered,
                    RestoreMetadata: true,
                    BasePath: basePath,
                    PreviousBase: previousBase,
                    BaseExisted: previousBaseExisted,
                    PreviousState: old,
                    HadPreviousState: existed);
                if (!_ctx.Game.ItemFilter.Reload())
                {
                    _pendingRollback = null;
                    _ctx.Logger.Warn($"could not dispatch item filter reload for '{content.Id}'.");
                    Toast(
                        Loc.T(existed
                                ? "Filter '{0}' updated, but the reload was not dispatched."
                                : "Filter '{0}' installed, but the reload was not dispatched.",
                            content.Name),
                        ToastSeverity.Warning);
                    return;
                }
            }
            string suffix = active ? "" : Loc.T(" Open Options or the Server Filters panel to select it.");
            Toast(
                Loc.T(existed ? "Filter '{0}' updated.{1}" : "Filter '{0}' installed.{1}",
                    content.Name, suffix),
                ToastSeverity.Success);
            _ctx.Logger.Info(
                $"filter '{content.Id}' saved to {fileName} "
                + $"({(existed ? "updated" : "installed")}{(active ? ", active" : "")}).");
        }
    }

    /// <summary>Applies the locally stored user rules on top of a server filter.</summary>
    string Render(string filterId, string content) =>
        _customizations is not null ? _customizations.Render(filterId, content) : content;

    // ---- File management ------------------------------------------------------------------------------------------

    void CleanupUnsubscribed()
    {
        if (_store is null) return;
        string folder = GetFilterFolder();
        bool changed = false;
        foreach (string id in _store.Items.Keys.ToList())
        {
            if (_subscribed.Contains(id)) continue;
            LocalFilterState item = _store.Items[id];
            string path = Path.Combine(folder, item.FileName);
            if (IsActiveFilter(path)) continue; // keep while it is the active filter
            try
            {
                if (File.Exists(path)) File.Delete(path);
                if (File.Exists(BasePath(id))) File.Delete(BasePath(id));
                _store.Items.Remove(id);
                changed = true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _ctx?.Logger.Warn($"could not remove unsubscribed filter '{id}': {e.Message}");
            }
        }
        if (changed) SaveStore();
    }

    bool BaseMatches(string id, LocalFilterState local)
    {
        string basePath = BasePath(id);
        if (local.Sha256.Length == 0 || !File.Exists(basePath)) return false;
        try
        {
            string baseText = File.ReadAllText(basePath, Encoding.UTF8);
            string baseSha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(baseText)));
            return string.Equals(baseSha, local.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    void RequestMissing()
    {
        if (_ctx?.Net.IsHandshakeComplete != true || _store is null) return;
        string folder = GetFilterFolder();
        foreach (string id in _subscribed)
        {
            if (!_catalog.TryGetValue(id, out FilterSummary? summary)) continue;
            bool need = !_store.Items.TryGetValue(id, out LocalFilterState? local)
                || !string.Equals(local.Sha256, summary.Sha256, StringComparison.OrdinalIgnoreCase)
                || local.FileName.Length == 0
                || !File.Exists(Path.Combine(folder, local.FileName))
                || !BaseMatches(id, local);
            if (!need || !_requested.Add(id)) continue;
            try
            {
                _ctx.Net.Send(new FilterRequest(id), ServerFiltersProtocol.MsgRequestFilter);
            }
            catch (Exception e)
            {
                _requested.Remove(id);
                _ctx.Logger.Warn($"could not request filter '{id}': {e.Message}");
            }
        }
    }

    /// <summary>Re-renders a subscribed filter's output file after its customizations changed.</summary>
    void RerenderFilter(string id)
    {
        if (_store is null || _ctx is null || !_store.Items.TryGetValue(id, out LocalFilterState? state)) return;
        string basePath = BasePath(id);
        if (!File.Exists(basePath))
        {
            // Base content not cached yet: ask the server for the filter again.
            _requested.Remove(id);
            RequestMissing();
            return;
        }
        try
        {
            string baseText = File.ReadAllText(basePath, Encoding.UTF8);
            string baseSha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(baseText)));
            if (!string.Equals(baseSha, state.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                // Base cache is stale/corrupt: force a fresh download from the server.
                File.Delete(basePath);
                _requested.Remove(id);
                RequestMissing();
                return;
            }
            string folder = GetFilterFolder();
            string path = Path.Combine(folder, state.FileName);
            bool existed = File.Exists(path);
            string previous = existed ? File.ReadAllText(path, Encoding.UTF8) : "";
            string rendered = Render(id, baseText);
            AtomicWrite(path, rendered);
            if (IsActiveFilter(path))
            {
                _pendingRollback = new PendingRollback(id, path, previous, existed, rendered);
                if (!_ctx.Game.ItemFilter.Reload())
                {
                    _pendingRollback = null;
                    _ctx.Logger.Warn($"could not dispatch item filter reload for '{id}'.");
                    Toast(
                        Loc.T("Customization saved for '{0}', but the reload was not dispatched. "
                            + "Reload the filter manually.", state.Name),
                        ToastSeverity.Warning);
                    return;
                }
            }
            Toast(Loc.T("Customization applied to '{0}'.", state.Name), ToastSeverity.Success);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Fail(Loc.T("Could not apply customization: {0}", e.Message));
        }
    }

    string GetFilterFolder()
    {
        string folder = _ctx?.Game.ItemFilter.GetState().FilterFolder ?? "";
        if (!string.IsNullOrWhiteSpace(folder)) return folder;
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "My Games",
            "Path of Exile");
    }

    string GetBaseFolder() => Path.Combine(_dataDirectory, BaseFolderName);

    string BasePath(string id) => Path.Combine(GetBaseFolder(), id + ".filter");

    string EnsureFileName(string id, string name, string folder)
    {
        string clean = Sanitize(name);
        if (clean.Length == 0) clean = Sanitize(id);
        for (int n = 0; n < 1000; n++)
        {
            string candidate = n == 0
                ? $"{FilePrefix}{clean}.filter"
                : $"{FilePrefix}{clean} ({id}{(n > 1 ? " " + n : "")}).filter";
            bool usedByOther = _store is not null
                && _store.Items.Any(kv => !string.Equals(kv.Key, id, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(kv.Value.FileName, candidate, StringComparison.OrdinalIgnoreCase));
            if (usedByOther) continue;
            bool owned = _store is not null
                && _store.Items.TryGetValue(id, out LocalFilterState? current)
                && string.Equals(current!.FileName, candidate, StringComparison.OrdinalIgnoreCase);
            if (owned || !File.Exists(Path.Combine(folder, candidate)))
                return candidate;
        }
        return $"{FilePrefix}{clean} ({id} {Guid.NewGuid():N}).filter";
    }

    static string Sanitize(string name)
    {
        var sb = new StringBuilder(name.Length);
        char[] invalid = Path.GetInvalidFileNameChars();
        foreach (char c in name.Normalize().Trim())
        {
            if (char.IsControl(c) || Array.IndexOf(invalid, c) >= 0
                || c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
                sb.Append(' ');
            else
                sb.Append(c);
        }
        string clean = string.Join(
                ' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Trim()
            .TrimEnd('.');
        if (clean.Length > MaxFileNameLength) clean = clean[..MaxFileNameLength].TrimEnd('.', ' ');
        return clean;
    }

    bool IsActiveFilter(string path)
    {
        if (_ctx is null) return false;
        ItemFilterState state = _ctx.Game.ItemFilter.GetState();
        string fileName = Path.GetFileName(path);
        if (!string.IsNullOrEmpty(state.FilterPath))
        {
            if (string.Equals(state.FilterPath, path, StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(
                    Path.GetFileName(state.FilterPath), fileName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return !string.IsNullOrEmpty(state.FilterName)
            && string.Equals(state.FilterName, fileName, StringComparison.OrdinalIgnoreCase);
    }

    void TryDeleteInactive(string path)
    {
        try
        {
            if (File.Exists(path) && !IsActiveFilter(path)) File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _ctx?.Logger.Warn($"could not delete old filter file: {e.Message}");
        }
    }

    void OnFilterReloaded(ItemFilterReloadedEventArgs evt)
    {
        if (_unloading) return;
        if (!evt.Succeeded)
        {
            string message = string.IsNullOrWhiteSpace(evt.StatusMessage)
                ? Loc.T("The game rejected the item filter.")
                : evt.StatusMessage;
            _ctx?.Logger.Warn($"item filter reload failed: {message}");
            if (_pendingRollback is { } pending)
            {
                _pendingRollback = null;
                bool currentMatches = false;
                try
                {
                    currentMatches = File.Exists(pending.Path)
                        && string.Equals(
                            File.ReadAllText(pending.Path, Encoding.UTF8),
                            pending.Written,
                            StringComparison.Ordinal);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    _ctx?.Logger.Warn($"could not verify rejected filter file: {e.Message}");
                }
                if (!currentMatches)
                {
                    _ctx?.Logger.Warn("skipping rollback because the filter file changed after the rejected reload.");
                }
                else
                {
                    try
                    {
                        if (pending.Existed) AtomicWrite(pending.Path, pending.Previous);
                        else if (File.Exists(pending.Path)) File.Delete(pending.Path);
                        _ctx?.Logger.Warn(
                            "previous filter file restored after the game rejected the filter update.");
                        message += Loc.T(" Previous file restored.");
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        _ctx?.Logger.Warn($"could not restore previous filter file: {e.Message}");
                    }
                    if (pending.RestoreMetadata) RestoreMetadata(pending);
                }
            }
            Toast(Loc.T("Filter failed to load: {0}", message), ToastSeverity.Error);
        }
        else
        {
            _pendingRollback = null;
        }
    }

    void RestoreMetadata(PendingRollback pending)
    {
        try
        {
            if (pending.BaseExisted) AtomicWrite(pending.BasePath, pending.PreviousBase);
            else if (File.Exists(pending.BasePath)) File.Delete(pending.BasePath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _ctx?.Logger.Warn($"could not restore previous cached filter content: {e.Message}");
        }
        if (_store is null) return;
        if (pending.HadPreviousState) _store.Items[pending.FilterId] = pending.PreviousState!;
        else _store.Items.Remove(pending.FilterId);
        SaveStore();
    }

    static void AtomicWrite(string path, string text)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }

    void SaveStore()
    {
        try { _store?.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _ctx?.Logger.Warn($"saving local filter manifest failed: {e.Message}");
        }
    }

    void SaveCustomizations()
    {
        try { _customizations?.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            _ctx?.Logger.Warn($"saving filter customizations failed: {e.Message}");
        }
    }

    void Fail(string message)
    {
        _ctx?.Logger.Warn(message);
        Toast(message, ToastSeverity.Error);
    }

    void Toast(string message, ToastSeverity severity)
    {
        try { _ctx?.Game.Toasts.Show(Loc.T(Title), message, severity, TimeSpan.FromSeconds(4)); }
        catch { }
    }

    // ---- ImGui overlay panel --------------------------------------------------------------------------------------

    void ClosePanel()
    {
        _panelOpen = false;
        _gameCursor.Restore();
        _armedButtonKey = null;
        _focusedKey = null;
        _pendingActivate = false;
        _pendingFocus = 0;
        _pendingClose = false;
    }

    void OnPanelKey(KeyEventArgs e)
    {
        if (_unloading || !_panelOpen || _keyboardCaptured) return;
        switch (e.VirtualKey)
        {
            case 0x09: // Tab
                if (e.IsDown && !e.IsRepeat)
                    _pendingFocus += (e.Modifiers & KeyModifiers.Shift) != 0 ? -1 : 1;
                e.Handled = true;
                break;
            case 0x0D: // Enter
            case 0x20: // Space
                if (e.IsDown && !e.IsRepeat) _pendingActivate = true;
                e.Handled = true;
                break;
            case 0x1B: // Escape
                if (e.IsDown && !e.IsRepeat) _pendingClose = true;
                e.Handled = true;
                break;
        }
    }

    void MoveKeyboardFocus()
    {
        int delta = _pendingFocus;
        _pendingFocus = 0;
        if (_focusablesThisFrame.Count == 0)
        {
            _focusedKey = null;
            return;
        }
        int n = _focusablesThisFrame.Count;
        if (_focusedKey is null || !_focusablesThisFrame.Contains(_focusedKey))
        {
            _focusedKey = _focusablesThisFrame[delta > 0 ? 0 : n - 1];
            return;
        }
        int index = _focusablesThisFrame.IndexOf(_focusedKey);
        _focusedKey = _focusablesThisFrame[((index + delta) % n + n) % n];
    }

    void TogglePanel()
    {
        if (_ctx is not { } ctx || _unloading) return;
        if (!ctx.Game.Overlay.IsAvailable)
        {
            Toast(
                Loc.T("Overlay panel is unavailable on this renderer. "
                    + "Use chat commands: /filters, /filter follow <id>."),
                ToastSeverity.Warning);
            return;
        }
        if (_panelOpen)
        {
            ClosePanel();
            return;
        }
        _panelOpen = true;
        _armedButtonKey = null;
        _focusedKey = null;
        RequestSync();
    }

    void OpenPanelFromServer()
    {
        if (_ctx is not { } ctx || _unloading) return;
        if (!ctx.Game.Overlay.IsAvailable)
        {
            Toast(
                Loc.T("Overlay panel is unavailable on this renderer. "
                    + "Use chat commands: /filters, /filter follow <id>."),
                ToastSeverity.Warning);
            return;
        }
        _panelOpen = true;
        _armedButtonKey = null;
        _focusedKey = null;
        RequestSync();
    }

    static (int Colors, int Vars) PushPoeTheme(IOverlayDraw ui, float s)
    {
        int colors = 0;
        int vars = 0;
        void C(OverlayStyleColor color, uint value)
        {
            ui.PushStyleColor(color, value);
            colors++;
        }
        void V1(OverlayStyleVar styleVar, float value)
        {
            ui.PushStyleVar(styleVar, value);
            vars++;
        }
        void V2(OverlayStyleVar styleVar, float x, float y)
        {
            ui.PushStyleVar(styleVar, x, y);
            vars++;
        }

        C(OverlayStyleColor.WindowBg, PoeWindowBg);
        C(OverlayStyleColor.ChildBg, PoeChildBg);
        C(OverlayStyleColor.PopupBg, PoePopupBg);
        C(OverlayStyleColor.Border, PoeBorder);
        C(OverlayStyleColor.TitleBg, PoeTitleBg);
        C(OverlayStyleColor.TitleBgActive, PoeTitleActive);
        C(OverlayStyleColor.TitleBgCollapsed, PoeTitleBg);
        C(OverlayStyleColor.FrameBg, PoeFrameBg);
        C(OverlayStyleColor.FrameBgHovered, PoeFrameHover);
        C(OverlayStyleColor.FrameBgActive, PoeFrameActive);
        C(OverlayStyleColor.Button, PoeButtonBg);
        C(OverlayStyleColor.ButtonHovered, PoeButtonHover);
        C(OverlayStyleColor.ButtonActive, PoeButtonActive);
        C(OverlayStyleColor.Header, PoeHeader);
        C(OverlayStyleColor.HeaderHovered, PoeHeaderHover);
        C(OverlayStyleColor.HeaderActive, PoeHeaderActive);
        C(OverlayStyleColor.Separator, PoeSeparator);
        C(OverlayStyleColor.SeparatorHovered, PoeGoldDim);
        C(OverlayStyleColor.SeparatorActive, PoeGold);
        C(OverlayStyleColor.ScrollbarBg, PoeScrollBg);
        C(OverlayStyleColor.ScrollbarGrab, PoeScrollGrab);
        C(OverlayStyleColor.ScrollbarGrabHovered, PoeScrollGrabHover);
        C(OverlayStyleColor.ScrollbarGrabActive, PoeScrollGrabActive);
        C(OverlayStyleColor.CheckMark, PoeGold);
        C(OverlayStyleColor.CheckboxSelectedBg, PoePrimary);
        C(OverlayStyleColor.Text, PoeText);
        C(OverlayStyleColor.TextDisabled, PoeMuted);
        C(OverlayStyleColor.InputTextCursor, PoeGold);
        C(OverlayStyleColor.TextSelectedBg, OverlayColors.Rgba(92, 68, 36, 180));

        V1(OverlayStyleVar.WindowRounding, 3f);
        V1(OverlayStyleVar.WindowBorderSize, 1.5f);
        V2(OverlayStyleVar.WindowPadding, 16f * s, 12f * s);
        V2(OverlayStyleVar.WindowTitleAlign, 0f, 0.5f);
        V1(OverlayStyleVar.ChildRounding, 2f);
        V1(OverlayStyleVar.ChildBorderSize, 1f);
        V1(OverlayStyleVar.FrameRounding, 2f);
        V1(OverlayStyleVar.FrameBorderSize, 1f);
        V2(OverlayStyleVar.FramePadding, 10f * s, 6f * s);
        V2(OverlayStyleVar.ItemSpacing, 8f * s, 6f * s);
        V2(OverlayStyleVar.ItemInnerSpacing, 6f * s, 4f * s);
        V1(OverlayStyleVar.ScrollbarSize, 10f * s);
        V1(OverlayStyleVar.ScrollbarRounding, 4f);
        V1(OverlayStyleVar.GrabRounding, 3f);
        V1(OverlayStyleVar.PopupRounding, 3f);
        V1(OverlayStyleVar.SeparatorSize, 1f);
        return (colors, vars);
    }

    bool PoeButton(IOverlayDraw ui, string label, string key, float width, float height,
        PoeButtonKind kind = PoeButtonKind.Neutral) =>
        PoeCanvasButton(ui, label, key, width, height, kind);

    bool PoeSmallButton(IOverlayDraw ui, string label, string key,
        PoeButtonKind kind = PoeButtonKind.Neutral)
    {
        float scale = Math.Max(0.75f, ui.Scale);
        OverlayVec2 text = ui.CalcTextSize(label);
        float width = text.X + (24f * scale);
        float height = Math.Max(24f * scale, text.Y + (10f * scale));
        return PoeCanvasButton(ui, label, key, width, height, kind);
    }

    /// <summary>Arms on mouse-down and fires only on release while still hovered, so dragging off cancels.</summary>
    bool TrackPoePress(OverlayCanvasInput input, string key, bool active)
    {
        _buttonsSeenThisFrame.Add(key);
        if (_armedButtonKey == key)
        {
            if (active) return false;
            _armedButtonKey = null;
            return input.IsHovered;
        }
        if (_armedButtonKey is null && input.LeftClicked)
            _armedButtonKey = key;
        return false;
    }

    bool PoeCanvasButton(IOverlayDraw ui, string label, string key, float width, float height,
        PoeButtonKind kind)
    {
        float scale = Math.Max(0.75f, ui.Scale);
        OverlayVec2 textSize = ui.CalcTextSize(label);
        OverlayCanvasInput input = ui.BeginCanvas("poe_btn_" + label, width, height, 0u);
        _focusablesThisFrame.Add(key);
        bool active = ui.IsItemActive();
        bool held = _armedButtonKey == key || (_armedButtonKey is null && input.LeftClicked);
        bool clicked = TrackPoePress(input, key, active);
        held = held && active;
        bool focused = _focusedKey == key;
        bool hot = input.IsHovered || focused;
        if (input.IsHovered) _pointerOverControl = true;
        bool art = _art is { Ready: true };
        uint textColor;
        if (art)
        {
            string bar = held ? "ButtonGenericPressed"
                : hot && _art!.CanHover ? "ButtonGenericHover"
                : "ButtonGenericNormal";
            uint tint = kind switch
            {
                PoeButtonKind.Primary => OverlayColors.Rgba(255, 234, 190, 255),
                PoeButtonKind.Danger => OverlayColors.Rgba(255, 188, 168, 255),
                _ => 0xFFFFFFFFu,
            };
            _art!.Bar(ui, bar, 0f, 0f, width, height, tint);
            textColor = hot || held ? PoeWhite
                : (kind == PoeButtonKind.Danger ? OverlayColors.Rgba(250, 202, 164, 255) : PoeGold);
        }
        else
        {
            DrawPoeButtonFrame(ui, width, height, scale, kind, hot || held);
            textColor = kind switch
            {
                PoeButtonKind.Primary => OverlayColors.Rgba(26, 13, 6, 255),
                PoeButtonKind.Danger => OverlayColors.Rgba(244, 206, 176, 255),
                _ => OverlayColors.Rgba(242, 224, 188, 255),
            };
        }
        float textX = Math.Max(4f * scale, (width - textSize.X) * 0.5f);
        float textY = Math.Max(1f * scale, (height - textSize.Y) * 0.5f);
        ui.CanvasText(textX + 1f, textY + 1f, OverlayColors.Rgba(0, 0, 0, 170), label);
        ui.CanvasText(textX, textY, textColor, label);
        if (focused) ui.CanvasRect(1f, 1f, width - 1f, height - 1f, PoeGold, filled: false, 1.5f);
        ui.EndCanvas();
        if (focused && _activateThisFrame) clicked = true;
        return clicked;
    }

    bool PoeToggle(IOverlayDraw ui, string key, string label, bool value)
    {
        float scale = Math.Max(0.75f, ui.Scale);
        OverlayVec2 textSize = ui.CalcTextSize(label);
        float box = MathF.Round(20f * scale);
        float gap = 8f * scale;
        float width = box + gap + textSize.X + (4f * scale);
        float height = Math.Max(box + (4f * scale), textSize.Y + (8f * scale));
        OverlayCanvasInput input = ui.BeginCanvas("poe_chk_" + label, width, height, 0u);
        _focusablesThisFrame.Add(key);
        bool active = ui.IsItemActive();
        bool held = _armedButtonKey == key || (_armedButtonKey is null && input.LeftClicked);
        bool clicked = TrackPoePress(input, key, active);
        held = held && active;
        bool focused = _focusedKey == key;
        bool hot = input.IsHovered || focused;
        if (input.IsHovered) _pointerOverControl = true;
        float boxY = (height - box) * 0.5f;
        if (_art is { Ready: true })
        {
            string sprite = value ? "CheckBoxChecked" : "CheckBoxUnchecked";
            uint tint = value || hot || held
                ? 0xFFFFFFFFu : OverlayColors.Rgba(205, 195, 180, 255);
            _art.Draw(ui, sprite, 0f, boxY, box, boxY + box, tint);
        }
        else
        {
            uint fill = value ? OverlayColors.Rgba(180, 108, 36, 255) : OverlayColors.Rgba(28, 19, 15, 255);
            if (hot || held)
                fill = value ? OverlayColors.Rgba(216, 146, 58, 255) : OverlayColors.Rgba(48, 32, 22, 255);
            ui.CanvasRect(0f, boxY, box, boxY + box, fill, filled: true);
            ui.CanvasRect(0f, boxY, box, boxY + box, value ? PoeGold : PoeBorder, filled: false, 1.4f);
        }
        uint textColor = value ? PoeWhite : (hot || held ? PoeGold : PoeMuted);
        float textX = box + gap;
        float textY = Math.Max(1f * scale, (height - textSize.Y) * 0.5f);
        ui.CanvasText(textX + 1f, textY + 1f, OverlayColors.Rgba(0, 0, 0, 170), label);
        ui.CanvasText(textX, textY, textColor, label);
        if (focused) ui.CanvasRect(1f, 1f, width - 1f, height - 1f, PoeGold, filled: false, 1.5f);
        ui.EndCanvas();
        if (focused && _activateThisFrame) clicked = true;
        return clicked;
    }

    void PoeChip(IOverlayDraw ui, string key, string label, uint textColor)
    {
        float scale = Math.Max(0.75f, ui.Scale);
        OverlayVec2 textSize = ui.CalcTextSize(label);
        float width = textSize.X + (16f * scale);
        float height = Math.Max(20f * scale, textSize.Y + (6f * scale));
        ui.BeginCanvas("poe_chip_" + key, width, height, 0u);
        if (_art is { Ready: true })
        {
            _art.Chip(ui, 0f, 0f, width, height);
        }
        else
        {
            ui.CanvasRect(0f, 0f, width, height, PoeChipBg, filled: true);
            ui.CanvasRect(0f, 0f, width, height, PoeBorder, filled: false, 1f);
        }
        float textX = Math.Max(2f * scale, (width - textSize.X) * 0.5f);
        float textY = Math.Max(1f * scale, (height - textSize.Y) * 0.5f);
        ui.CanvasText(textX + 1f, textY + 1f, OverlayColors.Rgba(0, 0, 0, 170), label);
        ui.CanvasText(textX, textY, textColor, label);
        ui.EndCanvas();
    }

    static void DrawPoeButtonFrame(IOverlayDraw ui, float w, float h, float scale,
        PoeButtonKind kind, bool hovered)
    {
        uint fill, fillHover, topTint, bottomTint, border, inner;
        switch (kind)
        {
            case PoeButtonKind.Primary:
                fill = OverlayColors.Rgba(180, 108, 36, 255);
                fillHover = OverlayColors.Rgba(216, 146, 58, 255);
                topTint = OverlayColors.Rgba(255, 226, 158, 66);
                bottomTint = OverlayColors.Rgba(62, 24, 6, 88);
                border = OverlayColors.Rgba(250, 214, 146, 255);
                inner = OverlayColors.Rgba(78, 38, 14, 235);
                break;
            case PoeButtonKind.Danger:
                fill = OverlayColors.Rgba(60, 24, 18, 255);
                fillHover = OverlayColors.Rgba(88, 34, 25, 255);
                topTint = OverlayColors.Rgba(255, 178, 146, 22);
                bottomTint = OverlayColors.Rgba(0, 0, 0, 80);
                border = OverlayColors.Rgba(170, 96, 62, 255);
                inner = OverlayColors.Rgba(82, 36, 25, 225);
                break;
            default:
                fill = OverlayColors.Rgba(28, 19, 15, 255);
                fillHover = OverlayColors.Rgba(48, 32, 22, 255);
                topTint = OverlayColors.Rgba(238, 198, 132, 22);
                bottomTint = OverlayColors.Rgba(0, 0, 0, 80);
                border = OverlayColors.Rgba(176, 126, 64, 255);
                inner = OverlayColors.Rgba(78, 52, 28, 230);
                break;
        }
        if (hovered) fill = fillHover;
        float c = Math.Min(h * 0.30f, 5f * scale);
        // Chamfered body: PoE-style clipped corners instead of plain rectangles.
        ui.CanvasRect(c, 0f, w - c, h, fill, filled: true);
        ui.CanvasRect(0f, c, w, h - c, fill, filled: true);
        if (h > 8f * scale)
        {
            ui.CanvasRect(c + 2f * scale, 2f * scale, w - c - 2f * scale, h * 0.48f,
                topTint, filled: true);
            ui.CanvasRect(c + 2f * scale, h * 0.62f, w - c - 2f * scale, h - 2f * scale,
                bottomTint, filled: true);
        }
        DrawPoeChamfer(ui, w, h, c, border, 1.6f);
        DrawPoeChamferInset(ui, w, h, c, 2.6f * scale, inner, 1f);
        // Small bronze studs at the chamfered corners.
        float stud = Math.Min(2.2f * scale, c * 0.55f);
        uint studColor = border;
        ui.CanvasRect(c * 0.35f, c * 0.35f, c * 0.35f + stud, c * 0.35f + stud, studColor, true);
        ui.CanvasRect(w - c * 0.35f - stud, c * 0.35f, w - c * 0.35f, c * 0.35f + stud,
            studColor, true);
        ui.CanvasRect(c * 0.35f, h - c * 0.35f - stud, c * 0.35f + stud, h - c * 0.35f,
            studColor, true);
        ui.CanvasRect(w - c * 0.35f - stud, h - c * 0.35f - stud, w - c * 0.35f, h - c * 0.35f,
            studColor, true);
    }

    static void DrawPoeChamfer(IOverlayDraw ui, float w, float h, float c, uint color, float thickness)
    {
        float b = (thickness * 0.5f) + 0.5f;
        ui.CanvasLine(c, b, w - c, b, color, thickness);
        ui.CanvasLine(w - c, b, w - b, c, color, thickness);
        ui.CanvasLine(w - b, c, w - b, h - c, color, thickness);
        ui.CanvasLine(w - b, h - c, w - c, h - b, color, thickness);
        ui.CanvasLine(w - c, h - b, c, h - b, color, thickness);
        ui.CanvasLine(c, h - b, b, h - c, color, thickness);
        ui.CanvasLine(b, h - c, b, c, color, thickness);
        ui.CanvasLine(b, c, c, b, color, thickness);
    }

    static void DrawPoeChamferInset(IOverlayDraw ui, float w, float h, float c, float pad,
        uint color, float thickness)
    {
        float x0 = pad, y0 = pad, x1 = w - pad, y1 = h - pad;
        float cc = Math.Max(1f, Math.Min(c - (pad * 0.5f), Math.Min(x1 - x0, y1 - y0) * 0.4f));
        ui.CanvasLine(x0 + cc, y0, x1 - cc, y0, color, thickness);
        ui.CanvasLine(x1 - cc, y0, x1, y0 + cc, color, thickness);
        ui.CanvasLine(x1, y0 + cc, x1, y1 - cc, color, thickness);
        ui.CanvasLine(x1, y1 - cc, x1 - cc, y1, color, thickness);
        ui.CanvasLine(x1 - cc, y1, x0 + cc, y1, color, thickness);
        ui.CanvasLine(x0 + cc, y1, x0, y1 - cc, color, thickness);
        ui.CanvasLine(x0, y1 - cc, x0, y0 + cc, color, thickness);
        ui.CanvasLine(x0, y0 + cc, x0 + cc, y0, color, thickness);
    }

    static void BeginPoeCard(IOverlayDraw ui, string id, float height, float s,
        bool highlight = false, bool subscribed = false)
    {
        ui.PushStyleColor(OverlayStyleColor.ChildBg, highlight ? PoeCardSelectedBg : PoeCardBg);
        ui.PushStyleColor(OverlayStyleColor.Border,
            highlight ? PoeOrange : (subscribed ? PoeGoldDim : PoeCardBorder));
        ui.PushStyleVar(OverlayStyleVar.WindowPadding, 13f * s, 9f * s);
        ui.BeginChild(id, 0f, height,
            OverlayChildFlags.Borders | OverlayChildFlags.AlwaysUseWindowPadding,
            OverlayWindowFlags.NoNavInputs | OverlayWindowFlags.NoNavFocus);
    }

    static void BeginPoeAutoCard(IOverlayDraw ui, string id, float s,
        bool highlight = false, bool subscribed = false)
    {
        ui.PushStyleColor(OverlayStyleColor.ChildBg, highlight ? PoeCardSelectedBg : PoeCardBg);
        ui.PushStyleColor(OverlayStyleColor.Border,
            highlight ? PoeOrange : (subscribed ? PoeGoldDim : PoeCardBorder));
        ui.PushStyleVar(OverlayStyleVar.WindowPadding, 7f * s, 6f * s);
        ui.BeginChild(id, 0f, 0f,
            OverlayChildFlags.Borders | OverlayChildFlags.AlwaysUseWindowPadding
            | OverlayChildFlags.AutoResizeY,
            OverlayWindowFlags.NoNavInputs | OverlayWindowFlags.NoNavFocus);
    }

    static void EndPoeCard(IOverlayDraw ui)
    {
        ui.EndChild();
        ui.PopStyleVar();
        ui.PopStyleColor(2);
    }

    static string TruncateDisplay(string? text, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        string flat = string.Join(' ',
            text.Replace('\r', ' ').Replace('\n', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= maxLength ? flat : flat[..(maxLength - 3)].TrimEnd() + "...";
    }

    static string FirstRuleLinePreview(UserFilterRule rule, int maxLength)
    {
        string[] lines = rule.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        string[] meaningful = lines.Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
        string preview = meaningful.Length == 0 ? Loc.T("(empty)") : string.Join(" / ", meaningful);
        if (preview.Length > maxLength) preview = preview[..(maxLength - 3)].TrimEnd() + "...";
        return preview;
    }

    void DrawPanel(IOverlayDraw ui)
    {
        if (_unloading || _ctx is not { } ctx) return;
        if (!ctx.Game.Overlay.IsAvailable) return;
        float s = Math.Max(0.75f, ui.Scale);
        float dispW = ui.State.DisplayWidth > 100f ? ui.State.DisplayWidth : 1600f;
        float dispH = ui.State.DisplayHeight > 100f ? ui.State.DisplayHeight : 900f;
        _keyboardCaptured = ui.State.WantTextInput;
        _art?.LoadNext(dispH >= 1440f || dispW >= 2560f);
        if (!_panelOpen)
        {
            _gameCursor.Restore();
            _focusablesThisFrame.Clear();
            _activateThisFrame = false;
            _pendingActivate = false;
            return;
        }
        UpdateHoveredItemTest(ctx);
        if (_art is { Ready: true })
        {
            _gameCursor.Ensure(ctx);
            _gameCursor.Hide(ui.State.WindowHandle);
        }
        else
        {
            _gameCursor.Restore();
        }

        float maxWinW = Math.Max(240f, dispW - 16f);
        float maxWinH = Math.Max(240f, dispH - 16f);
        float panelW = Math.Clamp(dispW * 0.36f, 740f * s, 920f * s);
        float panelH = Math.Clamp(dispH * 0.88f, 660f * s, 920f * s);
        panelW = Math.Min(panelW, Math.Max(240f, dispW - 24f));
        panelH = Math.Min(panelH, Math.Max(240f, dispH - 24f));
        if (float.IsNaN(_panelX) || float.IsNaN(_panelY)
            || _panelDispW != (uint)dispW || _panelDispH != (uint)dispH)
        {
            _panelDispW = (uint)dispW;
            _panelDispH = (uint)dispH;
            _panelX = (dispW - panelW) * 0.5f;
            _panelY = (dispH - panelH) * 0.5f;
        }
        _panelX = Math.Clamp(_panelX, 0f, MathF.Max(0f, dispW - 180f * s));
        _panelY = Math.Clamp(_panelY, 0f, MathF.Max(0f, dispH - 48f * s));

        ui.SetNextWindowPos(_panelX, _panelY, OverlayCond.Always);
        ui.SetNextWindowSize(panelW, panelH, OverlayCond.FirstUseEver);
        ui.SetNextWindowSizeConstraints(
            Math.Min(620f * s, maxWinW), Math.Min(520f * s, maxWinH), maxWinW, maxWinH);

        bool customFrame = _art is { Ready: true };
        var theme = PushPoeTheme(ui, s);
        ui.PushFont(BodyFont, 14f);
        if (customFrame)
        {
            ui.PushStyleColor(OverlayStyleColor.WindowBg, OverlayColors.Rgba(10, 7, 6, 0));
            ui.PushStyleVar(OverlayStyleVar.WindowBorderSize, 0f);
            ui.PushStyleVar(OverlayStyleVar.WindowRounding, 0f);
            ui.PushStyleVar(OverlayStyleVar.WindowPadding, 14f * s, 10f * s);
        }
        bool focusPending = _pendingFocus != 0;
        _activateThisFrame = _pendingActivate && !focusPending;
        if (_activateThisFrame) _pendingActivate = false;
        float frameX = _panelX, frameY = _panelY, frameW = panelW, frameH = panelH;
        bool frameDrawn = false;
        try
        {
            bool open = true;
            bool visible = ui.BeginWindow("Server Filters###serverfilters_panel", ref open,
                OverlayWindowFlags.NoTitleBar | OverlayWindowFlags.NoCollapse
                | OverlayWindowFlags.NoNavInputs | OverlayWindowFlags.NoNavFocus);
            if (visible)
            {
                _buttonsSeenThisFrame.Clear();
                _focusablesThisFrame.Clear();
                _pointerOverControl = false;
                OverlayVec2 winPos = ui.GetWindowPos();
                OverlayVec2 winSize = ui.GetWindowSize();
                if (winSize.X > 1f && winSize.Y > 1f)
                {
                    frameX = winPos.X;
                    frameY = winPos.Y;
                    frameW = winSize.X;
                    frameH = winSize.Y;
                }
                _panelH = frameH;
                float winW = frameW > 1f ? frameW : panelW;
                ui.SetCursorPosX(0f);
                ui.SetCursorPosY(0f);
                if (DrawPanelTitleBar(ui, s, winW, dispW, dispH, out float titleH)) ClosePanel();
                if (_panelOpen)
                {
                    ui.SetCursorPosX(14f * s);
                    ui.SetCursorPosY(titleH + (6f * s));
                    float contentW = ui.GetContentRegionAvail().X;
                    DrawPanelHeader(ui, ctx, s, contentW);
                    float footerH = 28f * s;
                    ui.BeginChild("##serverfilters_body", 0f, -footerH, OverlayChildFlags.None,
                        OverlayWindowFlags.NoNavInputs | OverlayWindowFlags.NoNavFocus);
                    if (_scrollToCustomization)
                    {
                        _scrollToCustomization = false;
                        ui.SetScrollHereY(0.0f);
                    }
                    DrawFiltersSection(ui, ctx, s);
                    ui.Separator();
                    if (_customizingFilterId is string cid
                        && _catalog.TryGetValue(cid, out FilterSummary? customEntry))
                        DrawCustomization(ui, customEntry, s);
                    else
                        DrawCustomizationHint(ui, s);
                    ui.EndChild();
                    ui.Separator();
                    ui.TextDisabled(Loc.T("Alt+Shift+F  toggle   |   /filters   /filter follow <id>"
                        + "   |   Tab / Enter   |   /filter sync"));
                }
                frameDrawn = customFrame;
            }
            else
            {
                _focusablesThisFrame.Clear();
                _activateThisFrame = false;
            }
            ui.EndWindow();
            if (!open) ClosePanel();
            if (frameDrawn)
            {
                ui.BeginScreenDraw(OverlayDrawLayer.Background);
                try { _art!.Frame(ui, frameX, frameY, frameW, frameH, s); }
                finally { ui.EndScreenDraw(); }
            }
            if (_pendingClose) ClosePanel();
            else if (_pendingFocus != 0) MoveKeyboardFocus();
            else if (_focusedKey is not null && !_focusablesThisFrame.Contains(_focusedKey))
                _focusedKey = null;
            if (_armedButtonKey is not null && !_buttonsSeenThisFrame.Contains(_armedButtonKey))
                _armedButtonKey = null;
            if (!_panelOpen)
            {
                _armedButtonKey = null;
                _focusedKey = null;
            }
        }
        finally
        {
            ui.PopFont();
            if (customFrame)
            {
                ui.PopStyleVar(3);
                ui.PopStyleColor(1);
            }
            ui.PopStyleVar(theme.Vars);
            ui.PopStyleColor(theme.Colors);
        }
        if (_panelOpen && _art is { Ready: true }) DrawCustomCursor(ui, ctx, s);
    }

    void DrawCustomCursor(IOverlayDraw ui, IClientContext ctx, float s)
    {
        try
        {
            if (_gameCursor.Draw(ui, ctx, _pointerOverControl)) return;
            (int X, int Y) mouse = ctx.Game.Input.MousePosition;
            CameraState cam = ctx.Game.Camera.GetState();
            float vw = cam.ViewportWidth > 1f ? cam.ViewportWidth : ui.State.DisplayWidth;
            float vh = cam.ViewportHeight > 1f ? cam.ViewportHeight : ui.State.DisplayHeight;
            float scaleX = ui.State.DisplayWidth / MathF.Max(1f, vw);
            float scaleY = ui.State.DisplayHeight / MathF.Max(1f, vh);
            float mx = mouse.X * scaleX;
            float my = mouse.Y * scaleY;
            float side = MathF.Max(24f, 32f * s);
            ui.BeginScreenDraw(OverlayDrawLayer.Foreground);
            try { _art!.Draw(ui, "FakeCursor", mx, my, mx + side, my + side); }
            finally { ui.EndScreenDraw(); }
        }
        catch
        {
            _gameCursor.Restore();
        }
    }

    bool DrawPanelTitleBar(IOverlayDraw ui, float s, float winW, float dispW, float dispH,
        out float titleH)
    {
        titleH = MathF.Min(84f * s, MathF.Max(56f * s, winW / 8.2f));
        string title = Loc.T("Server Filters");
        bool art = _art is { Ready: true };
        float closeSide = titleH * 0.42f;
        float closeX = winW - closeSide - (10f * s);
        float closeY = (titleH - closeSide) * 0.48f;
        ui.PushFont(TitleFont, 22f);
        OverlayVec2 textSize = ui.CalcTextSize(title);
        OverlayCanvasInput input = ui.BeginCanvas("serverfilters_titlebar", winW, titleH, 0u);
        if (art)
        {
            _art!.Draw(ui, "PanelTitleBar", 0f, 0f, winW, titleH);
        }
        else
        {
            ui.CanvasRect(0f, 0f, winW, titleH, PoeTitleActive, filled: true);
            DrawPoeChamfer(ui, winW, titleH, Math.Min(5f * s, titleH * 0.3f), PoeBorder, 1.4f);
        }
        float tx = MathF.Max(10f * s, (winW - textSize.X) * 0.5f);
        float centerY = art ? titleH * 0.77f : titleH * 0.5f;
        float ty = MathF.Max(1f, centerY - textSize.Y * 0.5f);
        if (art)
        {
            ui.CanvasText(tx + 1f, ty + 1f, OverlayColors.Rgba(255, 226, 160, 120), title);
            ui.CanvasText(tx, ty, OverlayColors.Rgba(38, 20, 8, 255), title);
        }
        else
        {
            ui.CanvasText(tx + 1f, ty + 1f, OverlayColors.Rgba(0, 0, 0, 170), title);
            ui.CanvasText(tx, ty, PoeGold, title);
        }
        bool closeHover = input.IsHovered
            && input.MouseX >= closeX && input.MouseX < closeX + closeSide
            && input.MouseY >= closeY && input.MouseY < closeY + closeSide;
        if (closeHover) _pointerOverControl = true;
        bool active = ui.IsItemActive();
        OverlayCanvasInput closeInput = input with
        {
            IsHovered = closeHover,
            LeftClicked = closeHover && input.LeftClicked,
            RightClicked = false,
            MiddleClicked = false,
            DoubleClicked = false,
        };
        bool closeHeld = _armedButtonKey == "panel/close"
            || (_armedButtonKey is null && closeInput.LeftClicked);
        bool closeClicked = TrackPoePress(closeInput, "panel/close", active);
        closeHeld = closeHeld && active;
        _focusablesThisFrame.Add("panel/close");
        bool closeFocused = _focusedKey == "panel/close";
        bool hot = closeHover || closeHeld || closeFocused;
        if (art)
        {
            _art!.Draw(ui, hot ? "ButtonCloseHover" : "ButtonCloseNormal",
                closeX, closeY, closeX + closeSide, closeY + closeSide);
        }
        else
        {
            ui.CanvasRect(closeX, closeY, closeX + closeSide, closeY + closeSide,
                hot ? OverlayColors.Rgba(100, 35, 26, 255) : OverlayColors.Rgba(40, 22, 16, 250),
                filled: true);
            float pad = closeSide * 0.28f;
            uint ink = hot ? PoeWhite : PoeGold;
            ui.CanvasLine(closeX + pad, closeY + pad, closeX + closeSide - pad, closeY + closeSide - pad,
                ink, 1.6f);
            ui.CanvasLine(closeX + closeSide - pad, closeY + pad, closeX + pad, closeY + closeSide - pad,
                ink, 1.6f);
        }
        if (closeFocused)
        {
            ui.CanvasRect(closeX - 2f, closeY - 2f, closeX + closeSide + 2f, closeY + closeSide + 2f,
                PoeGold, filled: false, 1.5f);
        }
        ui.EndCanvas();
        ui.PopFont();
        if (closeFocused && _activateThisFrame) closeClicked = true;
        if (input.IsDragging && _armedButtonKey != "panel/close" && !closeHover)
        {
            _panelX = Math.Clamp(_panelX + input.DragDeltaX, 0f, MathF.Max(0f, dispW - 180f * s));
            _panelY = Math.Clamp(_panelY + input.DragDeltaY, 0f, MathF.Max(0f, dispH - 48f * s));
        }
        return closeClicked;
    }

    void DrawPanelHeader(IOverlayDraw ui, IClientContext ctx, float s, float contentW)
    {
        bool connected = ctx.Net.IsHandshakeComplete;
        ui.PushFont(TitleFont, 20f);
        ui.TextColored(PoeGold, Loc.T("SERVER FILTERS"));
        ui.PopFont();
        ui.SameLine(0f, 10f * s);
        PoeChip(ui, "header/bridge", connected ? Loc.T("BRIDGE ONLINE") : Loc.T("BRIDGE CONNECTING"),
            connected ? PoeOk : PoeWarn);
        ui.SameLine(0f, 5f * s);
        PoeChip(ui, "header/subs", Loc.T("{0} SUBSCRIBED", _subscribed.Count),
            _subscribed.Count > 0 ? PoeOk : PoeMuted);
        ui.SameLine(0f, 8f * s);
        if (PoeSmallButton(ui, Loc.PreferenceLabel, "header/language"))
            ui.OpenPopup("language_picker");
        ui.BeginPopup("language_picker");
        DrawLanguageOption(ui, ServerFiltersLanguagePreference.Auto, Loc.T("Auto (game language)"));
        DrawLanguageOption(ui, ServerFiltersLanguagePreference.English, Loc.T("English"));
        DrawLanguageOption(ui, ServerFiltersLanguagePreference.Russian, Loc.T("Russian"));
        DrawLanguageOption(ui, ServerFiltersLanguagePreference.Chinese, Loc.T("Chinese"));
        ui.EndPopup();

        ui.TextDisabled(Loc.T("Automatic filter updates from the server. Local rules always survive."));
        if (PoeButton(ui, Loc.T("SYNC CATALOG"), "header/sync", 138f * s, 28f * s, PoeButtonKind.Primary))
            RequestSync();
        ui.SameLine(0f, 10f * s);
        ui.TextDisabled(connected ? Loc.T("Bridge connected.") : Loc.T("Waiting for the server bridge..."));
    }

    void DrawLanguageOption(IOverlayDraw ui, ServerFiltersLanguagePreference preference, string label)
    {
        if (!ui.Selectable(label, Loc.Preference == preference)) return;
        ApplyLanguagePreference(preference);
        ui.CloseCurrentPopup();
    }

    void DrawFiltersSection(IOverlayDraw ui, IClientContext ctx, float s)
    {
        ui.PushFont(TitleFont, 15f);
        ui.TextColored(PoeOrange, Loc.T("AVAILABLE FILTERS"));
        ui.PopFont();
        ui.SameLine(0f, 8f * s);
        ui.TextDisabled($"({_orderedCatalog.Count})");
        ui.SameLine(0f, 8f * s);
        if (PoeSmallButton(ui, _filtersCollapsed ? Loc.T("Show") : Loc.T("Hide"), "filters/toggle"))
            _filtersCollapsed = !_filtersCollapsed;
        ui.Separator();
        if (_filtersCollapsed) return;
        string folder = GetFilterFolder();
        if (_orderedCatalog.Count == 0)
        {
            BeginPoeCard(ui, "##empty_filters", 88f * s, s);
            ui.TextColored(PoeText, Loc.T("No filters received yet"));
            ui.TextWrapped(Loc.T("Connect to the server and press SYNC CATALOG to load the current collection."),
                PoeMuted);
            EndPoeCard(ui);
            return;
        }
        ui.SetNextItemWidth(220f * s);
        ui.InputText("##catalog_search", ref _catalogSearch, Loc.T("search filters..."), 60);
        if (_catalogSearch.Length > 0)
        {
            ui.SameLine(0f, 4f * s);
            if (PoeSmallButton(ui, Loc.T("Clear"), "filters/search_clear")) _catalogSearch = "";
        }
        ui.SameLine(0f, 6f * s);
        if (PoeSmallButton(ui, _onlySubscribedFilters ? Loc.T("Subscribed only *") : Loc.T("Subscribed only"),
                "filters/search_subscribed",
                _onlySubscribedFilters ? PoeButtonKind.Primary : PoeButtonKind.Neutral))
            _onlySubscribedFilters = !_onlySubscribedFilters;
        int shownFilters = 0;
        foreach (FilterSummary entry in _orderedCatalog)
        {
            if (!FilterVisibleInList(entry, _subscribed.Contains(entry.Id), _catalogSearch,
                    _onlySubscribedFilters))
                continue;
            shownFilters++;
            ui.PushId(entry.Id);
            DrawFilterCard(ui, ctx, entry, folder, s);
            ui.PopId();
            ui.Spacing();
        }
        if (shownFilters == 0)
        {
            BeginPoeCard(ui, "##no_filter_matches", 62f * s, s);
            ui.TextColored(PoeText, Loc.T("No filters match the search."));
            EndPoeCard(ui);
        }
        else if (_catalogSearch.Trim().Length > 0)
        {
            ui.TextDisabled(Loc.T("showing {0}/{1}", shownFilters, _orderedCatalog.Count));
        }
    }

    internal static bool FilterMatchesSearch(FilterSummary entry, string query)
    {
        string tags = entry.Tags is { Count: > 0 } ? string.Join(" ", entry.Tags) : "";
        return MenuTextMatches(entry.Id + " " + entry.Name + " " + entry.Description + " " + tags, query);
    }

    internal static bool FilterVisibleInList(FilterSummary entry, bool subscribed, string query,
        bool onlySubscribed) =>
        (!onlySubscribed || subscribed) && FilterMatchesSearch(entry, query);

    void DrawFilterCard(IOverlayDraw ui, IClientContext ctx, FilterSummary entry,
        string filterFolder, float s)
    {
        bool subscribed = _subscribed.Contains(entry.Id);
        bool upToDate = false;
        int ruleCount = _customizations?.Get(entry.Id)?.Rules.Count ?? 0;
        string stateText;
        uint stateFg;
        if (!subscribed)
        {
            stateText = Loc.T("NOT SUBSCRIBED");
            stateFg = PoeMuted;
        }
        else if (_store is not null && _store.Items.TryGetValue(entry.Id, out LocalFilterState? local))
        {
            upToDate = string.Equals(local.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(filterFolder, local.FileName));
            stateText = upToDate ? Loc.T("UP TO DATE") : Loc.T("SYNCING...");
            stateFg = upToDate ? PoeOk : PoeWarn;
        }
        else
        {
            stateText = Loc.T("DOWNLOADING...");
            stateFg = PoeWarn;
        }

        string description = TruncateDisplay(entry.Description, 110);
        bool selected = _customizingFilterId == entry.Id;
        BeginPoeAutoCard(ui, $"##filter_card_{entry.Id}", s,
            highlight: selected, subscribed: subscribed);

        ui.PushFont(TitleFont, 15f);
        ui.TextColored(selected ? PoeOrange : (subscribed ? PoeGold : PoeText),
            TruncateDisplay(entry.Name, 40));
        ui.PopFont();
        ui.SameLine(0f, 8f * s);
        PoeChip(ui, entry.Id + "/version", $"v{TruncateDisplay(entry.Version, 10)}", PoeGoldDim);
        ui.SameLine(0f, 8f * s);
        PoeChip(ui, entry.Id + "/state", stateText, stateFg);
        if (upToDate && ruleCount > 0)
        {
            ui.SameLine(0f, 5f * s);
            PoeChip(ui, entry.Id + "/rules",
                Loc.T(ruleCount == 1 ? "{0} RULE" : "{0} RULES", ruleCount), PoeGoldDim);
        }
        if (description.Length > 0)
            ui.TextDisabled(description);
        if (entry.Tags is { Count: > 0 } tags)
            ui.TextColored(PoeGoldDim, Loc.T("Tags: {0}", TruncateDisplay(string.Join(", ", tags), 100)));

        string filterKey = entry.Id + "/";
        if (PoeButton(ui, subscribed ? Loc.T("UNSUBSCRIBE") : Loc.T("SUBSCRIBE"), filterKey + "follow",
                132f * s, 28f * s,
                subscribed ? PoeButtonKind.Danger : PoeButtonKind.Primary))
        {
            if (subscribed) SendToServer(ctx, new UnfollowRequest(entry.Id), ServerFiltersProtocol.MsgUnfollow);
            else SendToServer(ctx, new FollowRequest(entry.Id), ServerFiltersProtocol.MsgFollow);
        }
        ui.SameLine(0f, 8f * s);
        if (PoeButton(ui, Loc.T("CUSTOMIZE"), filterKey + "customize", 116f * s, 28f * s,
                _customizingFilterId == entry.Id ? PoeButtonKind.Primary : PoeButtonKind.Neutral))
        {
            _customizingFilterId = entry.Id;
            _ruleDraft = "";
            _ruleSearch = "";
            _onlyEnabledRules = false;
            _onlyMatchingRules = false;
            _ruleTypeFilter = 0;
            _editingRuleIndex = -1;
            _inspectRuleIndex = -1;
            _quickEditing = false;
            _ruleDraftNeedsSync = true;
            _filtersCollapsed = true;
            _scrollToCustomization = true;
        }
        EndPoeCard(ui);
    }

    void DrawCustomizationHint(IOverlayDraw ui, float s)
    {
        ui.PushFont(TitleFont, 15f);
        ui.TextColored(PoeOrange, Loc.T("LOCAL CUSTOM RULES"));
        ui.PopFont();
        ui.Separator();
        BeginPoeCard(ui, "##custom_hint", 96f * s, s);
        ui.TextColored(PoeText, Loc.T("Make the filter yours."));
        ui.TextWrapped(Loc.T("Select CUSTOMIZE on a filter to add quick rules (hide swords, show currency, ...) "
            + "or raw PoE syntax. They stay in your local mod data and are re-applied after every server update."),
            PoeMuted);
        EndPoeCard(ui);
    }

    static readonly uint PoeRuleRowA = OverlayColors.Rgba(24, 14, 10, 250);
    static readonly uint PoeRuleRowB = OverlayColors.Rgba(18, 11, 8, 250);
    static readonly uint PoeRuleRowEdit = OverlayColors.Rgba(38, 22, 13, 252);
    static readonly uint PoeRuleRowBorder = OverlayColors.Rgba(76, 49, 27, 210);
    static readonly uint PoeRuleCell = OverlayColors.Rgba(35, 22, 15, 240);
    static readonly uint PoeRuleCellHover = OverlayColors.Rgba(78, 48, 27, 255);

    void DrawCustomization(IOverlayDraw ui, FilterSummary entry, float s)
    {
        FilterCustomization? custom = _customizations?.Get(entry.Id);
        int count = custom?.Rules.Count ?? 0;

        ui.PushFont(TitleFont, 15f);
        ui.TextColored(PoeOrange, Loc.T("LOCAL CUSTOM RULES"));
        ui.PopFont();
        ui.SameLine(0f, 10f * s);
        if (PoeButton(ui, Loc.T("CLOSE"), entry.Id + "/close", 76f * s, 26f * s))
        {
            _customizingFilterId = null;
            CancelRuleEdit();
        }
        PoeChip(ui, entry.Id + "/custom-id", TruncateDisplay(entry.Id, 28), PoeGoldDim);
        ui.SameLine(0f, 6f * s);
        ui.TextColored(PoeGold, TruncateDisplay(entry.Name, 42));
        ui.TextWrapped(Loc.T("Your rules are prepended to server content. First matching rule wins; "
            + "they survive every server update."), PoeMuted);

        ui.PushFont(TitleFont, 14f);
        ui.TextColored(PoeOrange, Loc.T("YOUR RULES ({0})", count));
        ui.PopFont();
        if (count > 0 && custom is not null)
        {
            ui.SameLine(0f, 12f * s);
            if (PoeSmallButton(ui, Loc.T("Enable all"), entry.Id + "/enable_all"))
                SetAllRulesEnabled(custom, entry.Id, true);
            ui.SameLine(0f, 4f * s);
            if (PoeSmallButton(ui, Loc.T("Disable all"), entry.Id + "/disable_all"))
                SetAllRulesEnabled(custom, entry.Id, false);
        }
        ui.SameLine(0f, 8f * s);
        ui.TextDisabled(Loc.T("First match wins | drag preview to reorder"));
        if (count == 0 || custom is null)
        {
            ui.TextDisabled(Loc.T("No custom rules yet. Add your first rule below."));
        }
        else
        {
            ui.SetNextItemWidth(220f * s);
            ui.InputText("##rule_search", ref _ruleSearch, Loc.T("search rules..."), 80);
            if (_ruleSearch.Length > 0)
            {
                ui.SameLine(0f, 4f * s);
                if (PoeSmallButton(ui, Loc.T("Clear"), entry.Id + "/search_clear")) _ruleSearch = "";
            }
            ui.SameLine(0f, 8f * s);
            if (PoeSmallButton(ui, Loc.T(RuleSortLabels[Math.Clamp(_ruleSortMode, 0, RuleSortLabels.Length - 1)]),
                    entry.Id + "/sort_rules"))
            {
                RuleSortMode mode = (RuleSortMode)Math.Clamp(_ruleSortMode, 0, RuleSortLabels.Length - 1);
                _ruleSortMode = (_ruleSortMode + 1) % RuleSortLabels.Length;
                SortRulesByMode(custom, entry.Id, mode);
            }
            ui.SameLine(0f, 8f * s);
            if (CanUndoRules(entry.Id))
            {
                if (PoeSmallButton(ui, Loc.T("Undo"), entry.Id + "/undo"))
                {
                    UndoRules(entry.Id);
                    return;
                }
            }
            else ui.TextDisabled(Loc.T("Undo"));
            ui.SameLine(0f, 4f * s);
            if (CanRedoRules(entry.Id))
            {
                if (PoeSmallButton(ui, Loc.T("Redo"), entry.Id + "/redo"))
                {
                    RedoRules(entry.Id);
                    return;
                }
            }
            else ui.TextDisabled(Loc.T("Redo"));
            List<(bool Supported, bool Matched)>? hoverResults = null;
            if (_ctx is { } hoverCtx && _hoverTestEntityId != 0)
                hoverResults = GetHoverRuleResults(hoverCtx, entry.Id, custom);
            bool onlyMatchedActive = _onlyMatchingRules && hoverResults is not null;
            ui.SameLine(0f, 8f * s);
            if (PoeSmallButton(ui, _onlyEnabledRules ? Loc.T("Enabled only *") : Loc.T("Enabled only"),
                    entry.Id + "/filter_enabled",
                    _onlyEnabledRules ? PoeButtonKind.Primary : PoeButtonKind.Neutral))
                _onlyEnabledRules = !_onlyEnabledRules;
            ui.SameLine(0f, 4f * s);
            if (hoverResults is not null)
            {
                if (PoeSmallButton(ui, _onlyMatchingRules ? Loc.T("Matched only *") : Loc.T("Matched only"),
                        entry.Id + "/filter_matched",
                        _onlyMatchingRules ? PoeButtonKind.Primary : PoeButtonKind.Neutral))
                    _onlyMatchingRules = !_onlyMatchingRules;
            }
            else ui.TextDisabled(Loc.T("Matched only"));
            ui.SameLine(0f, 4f * s);
            if (PoeSmallButton(ui, Loc.T(RuleTypeFilterLabels[Math.Clamp(_ruleTypeFilter, 0, 2)]),
                    entry.Id + "/filter_type",
                    _ruleTypeFilter == 0 ? PoeButtonKind.Neutral : PoeButtonKind.Primary))
                _ruleTypeFilter = (_ruleTypeFilter + 1) % RuleTypeFilterLabels.Length;
            bool hasListFilter = HasActiveRuleListFilters(_ruleSearch, _onlyEnabledRules,
                onlyMatchedActive, _ruleTypeFilter);
            if (hasListFilter)
            {
                ui.SameLine(0f, 4f * s);
                if (PoeSmallButton(ui, Loc.T("Reset filters"), entry.Id + "/filters_reset"))
                {
                    _ruleSearch = "";
                    _onlyEnabledRules = false;
                    _onlyMatchingRules = false;
                    _ruleTypeFilter = 0;
                    return;
                }
            }
            if (hasListFilter)
            {
                int matched = 0;
                for (int i = 0; i < custom.Rules.Count; i++)
                {
                    UserFilterRule rule = custom.Rules[i];
                    bool ruleMatched = hoverResults is not null && i < hoverResults.Count
                        && hoverResults[i].Supported && hoverResults[i].Matched;
                    bool ruleQuick = TryParseQuickRule(rule.Text, out _);
                    if (RuleMatchesListFilter(rule, _onlyEnabledRules, onlyMatchedActive,
                        hoverResults is not null, ruleMatched)
                        && RuleMatchesTypeFilter(ruleQuick, _ruleTypeFilter)
                        && RuleMatchesSearch(rule, _ruleSearch))
                        matched++;
                }
                ui.SameLine(0f, 8f * s);
                ui.TextDisabled(Loc.T("showing {0}/{1}", matched, count));
            }
            BeginPoeAutoCard(ui, "##custom_rules", s);
            int shown = 0;
            for (int i = 0; i < custom.Rules.Count; i++)
            {
                UserFilterRule rule = custom.Rules[i];
                bool? hoverMatch = null;
                if (hoverResults is not null && i < hoverResults.Count && hoverResults[i].Supported)
                    hoverMatch = hoverResults[i].Matched;
                bool matchedForFilter = hoverMatch == true;
                bool quickRule = TryParseQuickRule(rule.Text, out _);
                if (!RuleMatchesListFilter(rule, _onlyEnabledRules, onlyMatchedActive,
                        hoverResults is not null, matchedForFilter)
                    || !RuleMatchesTypeFilter(quickRule, _ruleTypeFilter)
                    || !RuleMatchesSearch(rule, _ruleSearch))
                    continue;
                shown++;
                ui.PushId(i);
                string ruleKey = entry.Id + "/rule/"
                    + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/";
                bool changed = DrawRuleRow(ui, entry, custom, rule, i, count, ruleKey, s, hoverMatch);
                if (!changed && _editingRuleIndex == i)
                    DrawRuleEditor(ui, entry, rule, i, s);
                else if (!changed && _inspectRuleIndex == i)
                    DrawInspectedRuleDetails(ui, i, rule, s);
                ui.PopId();
                if (changed) break;
            }
            if (shown == 0) ui.TextDisabled(Loc.T("No rules match the search."));
            EndPoeCard(ui);
        }

        if (_editingRuleIndex < 0)
        {
            ui.Spacing();
            DrawNewRuleSection(ui, entry, s);
        }
        ui.Spacing();
        if (PoeButton(ui, Loc.T("PROFILES  v"), entry.Id + "/profiles", 110f * s, 28f * s))
            ui.OpenPopup("custom_profiles");
        ui.SameLine(0f, 6f * s);
        if (PoeButton(ui, Loc.T("EXPORT JSON"), entry.Id + "/export_json", 124f * s, 28f * s))
            ExportCustomizations();
        ui.SameLine(0f, 6f * s);
        if (PoeButton(ui, Loc.T("IMPORT JSON"), entry.Id + "/import_json", 124f * s, 28f * s))
            ImportCustomizations();
        ui.SameLine(0f, 6f * s);
        if (PoeButton(ui, Loc.T("SHARE  v"), entry.Id + "/share", 88f * s, 28f * s))
            ui.OpenPopup("custom_share");
        ui.SameLine(0f, 6f * s);
        if (PoeButton(ui, Loc.T("RESET FILTER"), entry.Id + "/reset", 128f * s, 28f * s, PoeButtonKind.Danger))
        {
            if (_customizations?.Get(entry.Id) is { } resetCustom)
                PushRuleUndo(entry.Id, resetCustom);
            _customizations?.Items.Remove(entry.Id);
            SaveCustomizations();
            CancelRuleEdit();
            RerenderFilter(entry.Id);
        }
        // Open upward from the panel's lower edge so profiles stay on screen instead of running past the viewport.
        ui.SetNextWindowPos(_panelX + 70f * s, _panelY + _panelH - 54f * s, OverlayCond.Always, 0f, 1f);
        ui.BeginPopup("custom_profiles");
        ui.TextColored(PoeGold, Loc.T("RULE PROFILES"));
        ui.TextDisabled(Loc.T("Type a name above to Save/Rename; Copy duplicates automatically."));
        ui.SetNextItemWidth(220f * s);
        ui.InputText("##profile_name", ref _profileName, Loc.T("profile name"), 40);
        ui.SameLine(0f, 6f * s);
        if (PoeSmallButton(ui, Loc.T("Save"), entry.Id + "/profile_save"))
            SaveProfile(_profileName);
        if (_profiles is null || _profiles.Names.Count == 0)
        {
            ui.TextDisabled(Loc.T("No saved profiles."));
        }
        else
        {
            ui.Separator();
            float listH = MathF.Min(200f * s, MathF.Max(28f * s, _profiles.Names.Count * 26f * s + 8f * s));
            ui.BeginChild("##profile_list", 500f * s, listH, OverlayChildFlags.None,
                OverlayWindowFlags.NoNavInputs | OverlayWindowFlags.NoNavFocus);
            int profileIndex = 0;
            foreach (string profileName in _profiles.Names)
            {
                ui.PushId(profileIndex);
                ui.TextColored(PoeGold, TruncateDisplay(profileName, 24));
                ui.SameLine(0f, 8f * s);
                bool acted = false;
                if (PoeSmallButton(ui, Loc.T("Load"), entry.Id + "/profile_load/" + profileIndex))
                {
                    LoadProfile(profileName);
                    ui.CloseCurrentPopup();
                    acted = true;
                }
                else
                {
                    ui.SameLine(0f, 4f * s);
                    if (PoeSmallButton(ui, Loc.T("Copy"), entry.Id + "/profile_copy/" + profileIndex))
                    {
                        DuplicateProfile(profileName);
                        acted = true;
                    }
                    ui.SameLine(0f, 4f * s);
                    if (PoeSmallButton(ui, Loc.T("Rename"), entry.Id + "/profile_rename/" + profileIndex))
                    {
                        RenameProfile(profileName, _profileName);
                        acted = true;
                    }
                    ui.SameLine(0f, 4f * s);
                    if (PoeSmallButton(ui, Loc.T("Delete"), entry.Id + "/profile_delete/" + profileIndex, PoeButtonKind.Danger))
                    {
                        DeleteProfile(profileName);
                        ui.CloseCurrentPopup();
                        acted = true;
                    }
                }
                ui.PopId();
                profileIndex++;
                if (acted) break;
            }
            ui.EndChild();
        }
        ui.EndPopup();
        ui.BeginPopup("custom_share");
        ui.TextColored(PoeGold, Loc.T("SHARE & SERVER SYNC"));
        ui.TextDisabled(Loc.T("Clipboard JSON or per-account server copy (merges by filter id)."));
        if (PoeSmallButton(ui, Loc.T("Copy JSON"), entry.Id + "/copy_json"))
        {
            CopyCustomizationsJson();
            ui.CloseCurrentPopup();
        }
        ui.SameLine(0f, 6f * s);
        if (PoeSmallButton(ui, Loc.T("Paste JSON"), entry.Id + "/paste_json"))
        {
            PasteCustomizationsJson();
            ui.CloseCurrentPopup();
        }
        ui.Separator();
        ui.TextDisabled(Loc.T("Upload/download your local rules for this account."));
        if (PoeSmallButton(ui, Loc.T("Upload to server"), entry.Id + "/sync_up"))
        {
            UploadCustomizationsToServer();
            ui.CloseCurrentPopup();
        }
        ui.SameLine(0f, 6f * s);
        if (PoeSmallButton(ui, Loc.T("Download from server"), entry.Id + "/sync_down"))
        {
            RequestCustomizationsFromServer();
            ui.CloseCurrentPopup();
        }
        ui.SameLine(0f, 6f * s);
        if (PoeSmallButton(ui, Loc.T("Delete server copy"), entry.Id + "/sync_delete", PoeButtonKind.Danger))
        {
            DeleteServerCustomizations();
            ui.CloseCurrentPopup();
        }
        ui.EndPopup();
    }

    static OverlayCanvasInput HitSlice(OverlayCanvasInput input, float x0, float x1, float height)
    {
        bool inside = input.IsHovered && input.MouseX >= x0 && input.MouseX < x1
            && input.MouseY >= 0f && input.MouseY < height;
        return input with { IsHovered = inside, LeftClicked = inside && input.LeftClicked };
    }

    static string TrimTextToWidth(IOverlayDraw ui, string text, float maxWidth)
    {
        if (text.Length == 0 || maxWidth <= 1f) return "";
        if (ui.CalcTextSize(text).X <= maxWidth) return text;
        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            string candidate = text[..mid].TrimEnd() + "...";
            if (ui.CalcTextSize(candidate).X <= maxWidth) lo = mid;
            else hi = mid - 1;
        }
        return lo <= 0 ? "" : text[..lo].TrimEnd() + "...";
    }

    bool RuleRowButton(IOverlayDraw ui, OverlayCanvasInput input, float rowH,
        string key, float x0, float x1, string label, float s, bool available, bool danger)
    {
        OverlayCanvasInput hit = HitSlice(input, x0, x1, rowH);
        if (hit.IsHovered && available) _pointerOverControl = true;
        bool focused = available && _focusedKey == key;
        if (available) _focusablesThisFrame.Add(key);
        bool active = ui.IsItemActive();
        bool held = available && active
            && (_armedButtonKey == key || (_armedButtonKey is null && hit.LeftClicked));
        bool clicked = available && TrackPoePress(hit, key, active);
        if (focused && _activateThisFrame) clicked = true;
        bool hot = available && (hit.IsHovered || focused);
        float pad = 2f * s;
        float bx0 = x0 + pad, bx1 = x1 - pad;
        float by0 = 3f * s, by1 = rowH - (3f * s);
        OverlayVec2 ts = ui.CalcTextSize(label);
        float tx = x0 + ((x1 - x0) - ts.X) * 0.5f;
        float ty = MathF.Max(1f * s, (rowH - ts.Y) * 0.5f);
        uint textColor;
        if (_art is { Ready: true })
        {
            string bar = held ? "ButtonGenericPressed"
                : hot && _art!.CanHover ? "ButtonGenericHover" : "ButtonGenericNormal";
            uint tint = !available ? OverlayColors.Rgba(120, 105, 92, 255)
                : danger ? OverlayColors.Rgba(255, 198, 172, 255) : 0xFFFFFFFFu;
            _art!.Bar(ui, bar, bx0, by0, bx1 - bx0, by1 - by0, tint);
            textColor = !available ? OverlayColors.Rgba(112, 92, 74, 200)
                : hot || held ? PoeWhite
                : danger ? OverlayColors.Rgba(250, 202, 164, 255) : PoeGold;
        }
        else
        {
            uint fill = hot ? PoeRuleCellHover
                : (available ? PoeRuleCell : OverlayColors.Rgba(20, 13, 10, 200));
            ui.CanvasRect(bx0, by0, bx1, by1, fill, filled: true);
            uint border = hot
                ? (danger ? OverlayColors.Rgba(218, 112, 82, 255) : PoeGold)
                : available
                    ? (danger ? OverlayColors.Rgba(150, 84, 58, 220) : PoeBorder)
                    : OverlayColors.Rgba(64, 44, 28, 150);
            ui.CanvasRect(bx0, by0, bx1, by1, border, filled: false, 1f);
            textColor = !available ? OverlayColors.Rgba(118, 96, 76, 200)
                : hot ? (danger ? OverlayColors.Rgba(255, 222, 198, 255) : PoeWhite)
                : danger ? OverlayColors.Rgba(224, 158, 122, 255) : PoeGold;
        }
        ui.CanvasText(tx + 1f, ty + 1f, OverlayColors.Rgba(0, 0, 0, 170), label);
        ui.CanvasText(tx, ty, textColor, label);
        if (focused) ui.CanvasRect(bx0, by0, bx1, by1, PoeGold, filled: false, 1.5f);
        return clicked;
    }

    bool DrawRuleRow(IOverlayDraw ui, FilterSummary entry, FilterCustomization custom,
        UserFilterRule rule, int index, int count, string ruleKey, float s, bool? hoverMatch)
    {
        bool enabled = rule.Enabled;
        bool expanded = _editingRuleIndex == index;
        bool inspected = _inspectRuleIndex == index;
        bool quick = TryParseQuickRule(rule.Text, out _);
        float rowW = MathF.Max(260f, ui.GetContentRegionAvail().X);
        float rowH = 32f * s;
        float padX = 5f * s;
        float checkW = 28f * s;
        float idxW = 36f * s;
        float typeW = 52f * s;
        float editW = 56f * s;
        float testW = 44f * s;
        float upW = 36f * s;
        float downW = 46f * s;
        float dupW = 44f * s;
        float copyW = 44f * s;
        float delW = 60f * s;
        float gap = 3f * s;
        float actionsW = editW + testW + upW + downW + dupW + copyW + delW + (gap * 6f);
        float xCheck = padX;
        float xIdx = xCheck + checkW;
        float xType = xIdx + idxW;
        float xPreview0 = xType + typeW;
        float xActions0 = rowW - padX - actionsW;
        float xPreview1 = xActions0 - (5f * s);

        OverlayCanvasInput input = ui.BeginCanvas("rule_row", rowW, rowH, 0u);
        OverlayCanvasInput dragHit = HitSlice(input, xPreview0, xPreview1, rowH);
        if (_dragRuleIndex < 0 && input.IsDragging && dragHit.IsHovered && count > 1)
        {
            _dragRuleIndex = index;
            _dragRuleOffset = 0f;
        }
        bool draggingThis = _dragRuleIndex == index && input.IsDragging;
        if (draggingThis) _dragRuleOffset += input.DragDeltaY;
        uint bg = expanded || inspected ? PoeRuleRowEdit : ((index & 1) == 0 ? PoeRuleRowA : PoeRuleRowB);
        ui.CanvasRect(0f, 0f, rowW, rowH, bg, filled: true);
        ui.CanvasRect(0f, 0f, rowW, rowH, expanded ? PoeOrange : inspected ? PoeGold : PoeRuleRowBorder,
            filled: false, 1f);
        if (draggingThis)
            ui.CanvasRect(2f * s, 2f * s, rowW - (2f * s), rowH - (2f * s), PoeGold, filled: false, 2f);
        float sepPad = 4f * s;
        ui.CanvasLine(xIdx, sepPad, xIdx, rowH - sepPad, PoeRuleRowBorder, 1f);
        ui.CanvasLine(xType, sepPad, xType, rowH - sepPad, PoeRuleRowBorder, 1f);
        ui.CanvasLine(xActions0 - (3f * s), sepPad, xActions0 - (3f * s), rowH - sepPad,
            PoeRuleRowBorder, 1f);

        // Enabled checkbox.
        OverlayCanvasInput chkHit = HitSlice(input, xCheck, xIdx, rowH);
        string chkKey = ruleKey + "enabled";
        _focusablesThisFrame.Add(chkKey);
        bool active = ui.IsItemActive();
        bool chkClicked = TrackPoePress(chkHit, chkKey, active);
        bool chkFocused = _focusedKey == chkKey;
        if (chkFocused && _activateThisFrame) chkClicked = true;
        bool chkHovered = chkHit.IsHovered;
        if (chkHovered) _pointerOverControl = true;
        float box = 17f * s;
        float bx = xCheck + ((checkW - box) * 0.5f);
        float by = (rowH - box) * 0.5f;
        if (_art is { Ready: true })
        {
            string sprite = enabled ? "CheckBoxChecked" : "CheckBoxUnchecked";
            uint tint = enabled || chkHovered || chkFocused
                ? 0xFFFFFFFFu : OverlayColors.Rgba(205, 195, 180, 255);
            _art.Draw(ui, sprite, bx, by, bx + box, by + box, tint);
        }
        else
        {
            uint fill = enabled ? OverlayColors.Rgba(180, 108, 36, 255)
                : OverlayColors.Rgba(28, 19, 15, 255);
            if (chkHovered || chkFocused)
                fill = enabled ? OverlayColors.Rgba(216, 146, 58, 255)
                    : OverlayColors.Rgba(48, 32, 22, 255);
            ui.CanvasRect(bx, by, bx + box, by + box, fill, filled: true);
            ui.CanvasRect(bx, by, bx + box, by + box, enabled ? PoeGold : PoeBorder,
                filled: false, 1.4f);
        }
        if (chkFocused)
            ui.CanvasRect(bx - (2f * s), by - (2f * s), bx + box + (2f * s),
                by + box + (2f * s), PoeGold, filled: false, 1.5f);

        // Index and kind columns.
        string idxLabel = "#" + (index + 1).ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        OverlayVec2 idxSize = ui.CalcTextSize(idxLabel);
        ui.CanvasText(xIdx + ((idxW - idxSize.X) * 0.5f),
            MathF.Max(1f * s, (rowH - idxSize.Y) * 0.5f),
            expanded ? PoeGold : PoeMuted, idxLabel);
        string kindLabel = quick ? Loc.T("QUICK") : Loc.T("RAW");
        OverlayVec2 kindSize = ui.CalcTextSize(kindLabel);
        ui.CanvasText(xType + ((typeW - kindSize.X) * 0.5f),
            MathF.Max(1f * s, (rowH - kindSize.Y) * 0.5f),
            quick ? PoeOrangeSoft : PoeMuted, kindLabel);

        // Expand/collapse arrow + preview.
        float arrowX = xPreview0 + (9f * s);
        float arrowY = rowH * 0.5f;
        float ar = 4f * s;
        if (expanded)
        {
            ui.CanvasTriangle(arrowX - ar, arrowY - (ar * 0.7f), arrowX + ar,
                arrowY - (ar * 0.7f), arrowX, arrowY + (ar * 0.9f), PoeGold, true);
        }
        else
        {
            ui.CanvasTriangle(arrowX - (ar * 0.7f), arrowY - ar, arrowX - (ar * 0.7f),
                arrowY + ar, arrowX + (ar * 0.9f), arrowY, PoeGoldDim, true);
        }
        string preview = FirstRuleLinePreview(rule, 140);
        if (hoverMatch is bool matchedRule) preview = (matchedRule ? Loc.T("[MATCH] ") : Loc.T("[no] ")) + preview;
        float previewX = xPreview0 + (18f * s);
        float previewW = MathF.Max(0f, xPreview1 - previewX);
        OverlayVec2 previewSize = ui.CalcTextSize(TrimTextToWidth(ui, preview, previewW));
        uint previewColor = !enabled ? PoeMuted
            : hoverMatch is bool hm ? (hm ? PoeOk : PoeWarn)
            : (expanded ? PoeWhite : PoeText);
        ui.CanvasText(previewX, MathF.Max(1f * s, (rowH - previewSize.Y) * 0.5f),
            previewColor, TrimTextToWidth(ui, preview, previewW));

        // Row action buttons, in fixed columns.
        float ax = xActions0;
        bool editClicked = RuleRowButton(ui, input, rowH, ruleKey + "edit",
            ax, ax + editW, expanded ? Loc.T("Close") : Loc.T("Edit"), s, true, false);
        ax += editW + gap;
        bool testClicked = RuleRowButton(ui, input, rowH, ruleKey + "test",
            ax, ax + testW, Loc.T("Test"), s, true, false);
        ax += testW + gap;
        bool upClicked = RuleRowButton(ui, input, rowH, ruleKey + "up",
            ax, ax + upW, Loc.T("Up"), s, index > 0, false);
        ax += upW + gap;
        bool downClicked = RuleRowButton(ui, input, rowH, ruleKey + "down",
            ax, ax + downW, Loc.T("Down"), s, index < count - 1, false);
        ax += downW + gap;
        bool dupClicked = RuleRowButton(ui, input, rowH, ruleKey + "duplicate",
            ax, ax + dupW, Loc.T("Dup"), s, true, false);
        ax += dupW + gap;
        bool copyClicked = RuleRowButton(ui, input, rowH, ruleKey + "copy",
            ax, ax + copyW, Loc.T("Copy"), s, true, false);
        ax += copyW + gap;
        bool deleteClicked = RuleRowButton(ui, input, rowH, ruleKey + "delete",
            ax, ax + delW, Loc.T("Delete"), s, true, true);
        ui.EndCanvas();

        if (_dragRuleIndex == index && !input.IsDragging)
        {
            int target = Math.Clamp(index + (int)MathF.Round(_dragRuleOffset / rowH), 0, count - 1);
            _dragRuleIndex = -1;
            _dragRuleOffset = 0f;
            if (target != index)
            {
                PushRuleUndo(entry.Id, custom);
                if (MoveRuleTo(custom, index, target))
                {
                    AdjustEditingIndexForRuleMove(index, target);
                    _inspectRuleIndex = -1;
                    SaveCustomizations();
                    RerenderFilter(entry.Id);
                    return true;
                }
            }
        }
        if (chkClicked)
        {
            PushRuleUndo(entry.Id, custom);
            rule.Enabled = !enabled;
            SaveCustomizations();
            RerenderFilter(entry.Id);
            return false;
        }
        if (copyClicked)
        {
            CopyTextToClipboard(rule.Text, Loc.T("rule #{0}", index + 1));
            return false;
        }
        if (dupClicked)
        {
            _inspectRuleIndex = -1;
            DuplicateRule(custom, entry.Id, index);
            return true;
        }
        if (deleteClicked)
        {
            PushRuleUndo(entry.Id, custom);
            custom.Rules.RemoveAt(index);
            SaveCustomizations();
            if (_editingRuleIndex == index) CancelRuleEdit();
            else if (_editingRuleIndex > index) _editingRuleIndex--;
            _inspectRuleIndex = -1;
            RerenderFilter(entry.Id);
            return true;
        }
        if (upClicked)
        {
            MoveRule(custom, entry.Id, index, -1);
            return true;
        }
        if (downClicked)
        {
            MoveRule(custom, entry.Id, index, 1);
            return true;
        }
        if (testClicked)
        {
            _inspectRuleIndex = ToggleRuleInspectIndex(_inspectRuleIndex, index);
            return false;
        }
        if (editClicked)
        {
            if (expanded) CancelRuleEdit();
            else BeginRuleEdit(rule, index);
        }
        return false;
    }

    void BeginRuleEdit(UserFilterRule rule, int index)
    {
        _editingRuleIndex = index;
        _inspectRuleIndex = -1;
        _ruleDraft = rule.Text;
        _ruleDraftNeedsSync = true;
        _scrollToEditor = true;
        _quickEditing = TryParseQuickRule(rule.Text, out QuickRuleFields fields);
        if (_quickEditing)
        {
            ApplyQuickRuleFields(fields);
            _quickTab = fields.Mods is { Length: > 0 } ? 1
                : (fields.Style.HasAny ? 5
                : (fields.Corrupted || fields.Identified != 0 || fields.Mirrored
                    || fields.Fractured || fields.Synthesised || fields.Enchanted
                    || fields.SpecialMask != 0 ? 4 : 0));
        }
    }

    void CancelRuleEdit()
    {
        _editingRuleIndex = -1;
        _inspectRuleIndex = -1;
        _quickEditing = false;
        _ruleDraft = "";
        _ruleDraftNeedsSync = true;
    }

    void CommitRuleEdit(string filterId)
    {
        SaveCustomizations();
        _editingRuleIndex = -1;
        _inspectRuleIndex = -1;
        _quickEditing = false;
        _ruleDraft = "";
        _ruleDraftNeedsSync = true;
        RerenderFilter(filterId);
    }

    static IEnumerable<int> SelectedQuickClasses(ulong mask)
    {
        for (int i = 1; i < QuickClasses.Length; i++)
            if ((mask & (1UL << i)) != 0) yield return i;
    }

    string CurrentQuickClassLabel()
    {
        var names = new List<string>();
        foreach (int i in SelectedQuickClasses(_quickClassMask)) names.Add(Loc.T(QuickClasses[i]));
        if (names.Count == 0) return Loc.T(QuickClasses[0]);
        return names.Count == 1 ? names[0] : names[0] + " +" + (names.Count - 1);
    }

    static string QuickClassCondition(ulong mask)
    {
        var names = new List<string>();
        foreach (int i in SelectedQuickClasses(mask)) names.Add(QuickClasses[i]);
        if (names.Count == 0) return "";
        return "Class " + string.Join(" ", names.Select(n => "\"" + n + "\""));
    }

    List<string> QuickBaseNames()
    {
        var names = new List<string>();
        foreach (string raw in _quickBase.Split(','))
        {
            string name = raw.Trim().Replace("\"", "'");
            if (name.Length > 0) names.Add(ExplicitBaseTable.Instance.CanonicalName(name));
        }
        return names;
    }

    void ToggleQuickBase(List<string> chosenBases, string baseName)
    {
        int chosen = chosenBases.FindIndex(n =>
            string.Equals(n, baseName, StringComparison.OrdinalIgnoreCase));
        if (chosen >= 0)
        {
            chosenBases.RemoveAt(chosen);
        }
        else
        {
            chosenBases.Add(baseName);
            if (_quickClassMask == 0)
            {
                ulong baseMask = ExplicitBaseTable.Instance.ClassMaskFor(baseName);
                if (baseMask != 0) _quickClassMask = baseMask;
            }
            RecordRecentBase(baseName);
        }
        _quickBase = string.Join(", ", chosenBases.Select(ExplicitBaseTable.Instance.DisplayName));
    }

    void RecordRecentBase(string baseName)
    {
        if (_pickerPrefs is null) return;
        try { _pickerPrefs.RecordRecentBase(baseName); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _ctx?.Logger.Warn($"saving recent base failed: {e.Message}");
        }
    }

    static bool MatchesClass(int index, string query)
    {
        if (index < 0 || index >= QuickClasses.Length) return false;
        string[] tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return true;
        string label = QuickClasses[index] + " " + Loc.T(QuickClasses[index]);
        foreach (string raw in tokens)
        {
            string token = raw.Replace("armor", "armour", StringComparison.OrdinalIgnoreCase);
            if (token.Equals("1h", StringComparison.OrdinalIgnoreCase)) token = "one hand";
            else if (token.Equals("2h", StringComparison.OrdinalIgnoreCase)) token = "two hand";
            if (!label.Contains(token, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    string CurrentQuickRarityCondition()
    {
        int idx = Math.Clamp(_quickRarityIndex, 0, QuickRarityConditions.Length - 1);
        return QuickRarityConditions[idx];
    }

    static string NormalizeSocketGroup(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var sb = new StringBuilder(6);
        foreach (char raw in value.ToUpperInvariant())
        {
            if (sb.Length >= 6) break;
            if ("RGBWAD".Contains(raw)) sb.Append(raw);
        }
        return sb.ToString();
    }

    internal static string AppendSocketColor(string? current, char color)
    {
        string normalized = NormalizeSocketGroup(current);
        char upper = char.ToUpperInvariant(color);
        if (!"RGBWAD".Contains(upper) || normalized.Length >= 6) return normalized;
        return normalized + upper;
    }

    internal static string RemoveLastSocketColor(string? current)
    {
        string normalized = NormalizeSocketGroup(current);
        return normalized.Length == 0 ? "" : normalized[..^1];
    }

    static string QuickInfluenceCondition(int mask)
    {
        if (mask == 0) return "";
        if ((mask & QuickInfluenceNoneBit) != 0) return "HasInfluence None";
        var names = new List<string>();
        for (int i = 0; i < 6; i++)
            if ((mask & (1 << i)) != 0) names.Add(QuickInfluenceLabels[i]);
        return names.Count == 0 ? "" : "HasInfluence " + string.Join(" ", names);
    }

    static bool TryParseInfluence(string value, out int mask)
    {
        mask = 0;
        foreach (string token in value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            string name = token.Trim('"');
            int idx = Array.FindIndex(QuickInfluenceLabels,
                l => string.Equals(l, name, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;
            if (idx == 6) { mask = QuickInfluenceNoneBit; return true; }
            mask |= 1 << idx;
        }
        return mask != 0;
    }

    void DrawRuleEditor(IOverlayDraw ui, FilterSummary entry, UserFilterRule rule, int index, float s)
    {
        ui.Spacing();
        if (_scrollToEditor)
        {
            _scrollToEditor = false;
            ui.SetScrollHereY(0.15f);
        }
        ui.Indent(14f * s);
        ui.PushStyleColor(OverlayStyleColor.ChildBg, OverlayColors.Rgba(13, 8, 6, 250));
        ui.PushStyleColor(OverlayStyleColor.Border, PoeOrangeSoft);
        ui.PushStyleVar(OverlayStyleVar.WindowPadding, 12f * s, 8f * s);
        ui.BeginChild("##rule_editor", 0f, 0f,
            OverlayChildFlags.Borders | OverlayChildFlags.AlwaysUseWindowPadding
            | OverlayChildFlags.AutoResizeY,
            OverlayWindowFlags.NoNavInputs | OverlayWindowFlags.NoNavFocus);
        ui.PushId("edit");
        if (_quickEditing) DrawQuickRuleEditor(ui, entry, index, s);
        else DrawRawRuleEditor(ui, entry, index, s);
        ui.PopId();
        ui.EndChild();
        ui.PopStyleVar();
        ui.PopStyleColor(2);
        ui.Unindent(14f * s);
        ui.Spacing();
    }

    void DrawQuickRuleEditor(IOverlayDraw ui, FilterSummary entry, int index, float s)
    {
        ui.PushFont(TitleFont, 14f);
        ui.TextColored(PoeOrange, Loc.T("EDIT QUICK RULE #{0}", index + 1));
        ui.PopFont();
        ui.SameLine(0f, 8f * s);
        ui.TextDisabled(Loc.T("Change the fields, then press Update."));
        string key = entry.Id + "/quick/";
        DrawQuickRuleFields(ui, key + "edit/", s);
        if (PoeButton(ui, Loc.T("UPDATE QUICK RULE"), key + "update", 184f * s, 28f * s,
                PoeButtonKind.Primary))
        {
            string rarityCondition = CurrentQuickRarityCondition();
            string? inputError = QuickRuleInputError();
            if (inputError is not null)
            {
                Toast(inputError, ToastSeverity.Warning);
            }
            else if (_customizations?.Get(entry.Id) is { } target
                && index >= 0 && index < target.Rules.Count)
            {
                PushRuleUndo(entry.Id, target);
                target.Rules[index].Text = BuildQuickRuleText(rarityCondition);
                CommitRuleEdit(entry.Id);
            }
        }
        ui.SameLine(0f, 8f * s);
        if (PoeButton(ui, Loc.T("CANCEL EDIT"), key + "cancel", 116f * s, 28f * s))
            CancelRuleEdit();
        ui.SameLine(0f, 8f * s);
        if (PoeButton(ui, Loc.T("COPY RULE"), key + "copy_rule", 92f * s, 28f * s))
            CopyQuickRuleText();
        ui.SameLine(0f, 8f * s);
        if (PoeButton(ui, Loc.T("CLEAR FIELDS"), key + "clear_fields", 108f * s, 28f * s))
        {
            ResetQuickBuilder();
            Toast(Loc.T("Cleared quick rule fields."), ToastSeverity.Info);
        }
    }

    void DrawRawRuleEditor(IOverlayDraw ui, FilterSummary entry, int index, float s)
    {
        ui.PushFont(TitleFont, 14f);
        ui.TextColored(PoeOrange,
            Loc.T("EDIT RULE #{0} - RAW SYNTAX", index + 1));
        ui.PopFont();
        ui.TextDisabled(Loc.T("PoE filter syntax. Example: Show / BaseType \"Chaos Orb\" / SetFontSize 50."));
        float inputW = Math.Max(220f, ui.GetContentRegionAvail().X);
        ui.PushStyleColor(OverlayStyleColor.FrameBg, OverlayColors.Rgba(11, 7, 6, 252));
        ui.PushStyleColor(OverlayStyleColor.Border, PoeOrangeSoft);
        ui.PushStyleVar(OverlayStyleVar.FrameBorderSize, 1.4f);
        ui.InputTextMultiline("##serverfilters_rule_text", ref _ruleDraft, inputW, 84f * s, 4096,
            OverlayInputTextFlags.None, forceSetBuffer: _ruleDraftNeedsSync);
        ui.PopStyleVar();
        ui.PopStyleColor(2);
        _ruleDraftNeedsSync = false;
        DrawRawRuleValidation(ui, _ruleDraft);
        DrawRawSyntaxHighlight(ui, _ruleDraft);
        DrawHoverRuleTest(ui, _ruleDraft);
        if (PoeButton(ui, Loc.T("SAVE RULE"), entry.Id + "/save", 126f * s, 30f * s,
                PoeButtonKind.Primary))
        {
            string text = _ruleDraft.Trim();
            if (text.Length == 0)
            {
                Toast(Loc.T("Rule text is empty."), ToastSeverity.Warning);
            }
            else if (_customizations?.Get(entry.Id) is { } target
                && index >= 0 && index < target.Rules.Count)
            {
                PushRuleUndo(entry.Id, target);
                target.Rules[index].Text = text;
                CommitRuleEdit(entry.Id);
            }
        }
        ui.SameLine(0f, 8f * s);
        if (PoeButton(ui, Loc.T("CANCEL EDIT"), entry.Id + "/cancel", 116f * s, 30f * s))
            CancelRuleEdit();
        ui.SameLine(0f, 8f * s);
        if (PoeButton(ui, Loc.T("COPY TEXT"), entry.Id + "/copy_text", 92f * s, 30f * s))
            CopyTextToClipboard(_ruleDraft, Loc.T("rule text"));
        ui.SameLine(0f, 8f * s);
        if (PoeButton(ui, Loc.T("PASTE TEXT"), entry.Id + "/paste_text", 92f * s, 30f * s))
            PasteDraftText();
    }

    void DrawNewRuleSection(IOverlayDraw ui, FilterSummary entry, float s)
    {
        string key = entry.Id + "/new/";
        if (PoeButton(ui, _addRuleOpen ? Loc.T("ADD NEW RULE  -") : Loc.T("ADD NEW RULE  +"),
                key + "toggle", 160f * s, 28f * s, PoeButtonKind.Primary))
            _addRuleOpen = !_addRuleOpen;
        if (!_addRuleOpen) return;
        ui.Spacing();
        ui.PushId("new_rule");
        DrawQuickRuleBuilder(ui, entry, s);
        ui.Spacing();
        if (PoeButton(ui, _rawRuleOpen ? Loc.T("ADVANCED RULE (RAW)  -") : Loc.T("ADVANCED RULE (RAW)  +"),
                key + "rawtoggle", 200f * s, 26f * s))
            _rawRuleOpen = !_rawRuleOpen;
        if (_rawRuleOpen)
        {
            ui.TextDisabled(Loc.T("PoE filter syntax. Example: Show / BaseType \"Chaos Orb\" / SetFontSize 50."));
            float inputW = Math.Max(220f, ui.GetContentRegionAvail().X);
            ui.PushStyleColor(OverlayStyleColor.FrameBg, OverlayColors.Rgba(11, 7, 6, 252));
            ui.PushStyleColor(OverlayStyleColor.Border, PoeOrangeSoft);
            ui.PushStyleVar(OverlayStyleVar.FrameBorderSize, 1.4f);
            ui.InputTextMultiline("##serverfilters_rule_text", ref _ruleDraft, inputW, 84f * s, 4096,
                OverlayInputTextFlags.None, forceSetBuffer: _ruleDraftNeedsSync);
            ui.PopStyleVar();
            ui.PopStyleColor(2);
            _ruleDraftNeedsSync = false;
            DrawRawRuleValidation(ui, _ruleDraft);
            DrawRawSyntaxHighlight(ui, _ruleDraft);
            DrawHoverRuleTest(ui, _ruleDraft);
            if (PoeButton(ui, Loc.T("ADD RULE"), key + "save", 126f * s, 30f * s, PoeButtonKind.Primary))
            {
                string text = _ruleDraft.Trim();
                if (text.Length == 0)
                {
                    Toast(Loc.T("Rule text is empty."), ToastSeverity.Warning);
                }
                else
                {
                    FilterCustomization target = _customizations!.GetOrCreate(entry.Id);
                    AddRule(target, entry.Id, target.Rules.Count,
                        new UserFilterRule { Text = text, Enabled = true });
                    _ruleDraft = "";
                    _ruleDraftNeedsSync = true;
                }
            }
            ui.SameLine(0f, 8f * s);
            if (PoeButton(ui, Loc.T("CLEAR TEXT"), key + "clear", 112f * s, 30f * s))
            {
                _ruleDraft = "";
                _ruleDraftNeedsSync = true;
            }
            ui.SameLine(0f, 8f * s);
            if (PoeButton(ui, Loc.T("SNIPPETS  v"), key + "snippets", 104f * s, 30f * s))
            {
                _snippetSearch = "";
                ui.OpenPopup("raw_snippets");
            }
            ui.SameLine(0f, 8f * s);
            if (PoeButton(ui, Loc.T("COPY TEXT"), key + "copy_text", 92f * s, 30f * s))
                CopyTextToClipboard(_ruleDraft, Loc.T("rule text"));
            ui.SameLine(0f, 8f * s);
            if (PoeButton(ui, Loc.T("PASTE TEXT"), key + "paste_text", 92f * s, 30f * s))
                PasteDraftText();
            ui.SetNextWindowPos(_panelX + 70f * s, _panelY + _panelH - 24f * s, OverlayCond.Always, 0f, 1f);
            ui.BeginPopup("raw_snippets");
            ui.TextDisabled(Loc.T("Load a ready-made raw rule into the editor."));
            ui.SetNextItemWidth(240f * s);
            ui.InputText("##snippet_search", ref _snippetSearch, Loc.T("search snippets..."), 40);
            ui.Separator();
            ui.BeginChild("##snippet_list", 300f * s, 220f * s, OverlayChildFlags.None,
                OverlayWindowFlags.NoNavInputs | OverlayWindowFlags.NoNavFocus);
            int snippetShown = 0;
            for (int i = 0; i < RawRuleSnippets.Length; i++)
            {
                if (!MenuTextMatches(RawRuleSnippets[i].Label + " " + Loc.T(RawRuleSnippets[i].Label), _snippetSearch)) continue;
                snippetShown++;
                if (!ui.Selectable(Loc.T(RawRuleSnippets[i].Label))) continue;
                ApplyRawSnippet(i);
                ui.CloseCurrentPopup();
            }
            if (snippetShown == 0) ui.TextDisabled(Loc.T("no matching snippets"));
            ui.EndChild();
            ui.EndPopup();
        }
        ui.PopId();
    }

    static List<UserFilterRule> CloneRules(FilterCustomization custom) =>
        [.. custom.Rules.Select(r => new UserFilterRule { Text = r.Text, Enabled = r.Enabled })];

    static void RestoreRules(FilterCustomization custom, List<UserFilterRule> snapshot)
    {
        custom.Rules.Clear();
        foreach (UserFilterRule rule in snapshot)
            custom.Rules.Add(new UserFilterRule { Text = rule.Text, Enabled = rule.Enabled });
    }

    static void PushRuleHistory(Dictionary<string, List<List<UserFilterRule>>> history, string filterId,
        List<UserFilterRule> snapshot)
    {
        if (!history.TryGetValue(filterId, out List<List<UserFilterRule>>? stack))
            history[filterId] = stack = [];
        stack.Add(snapshot);
        if (stack.Count > MaxRuleHistory) stack.RemoveAt(0);
    }

    static bool PopRuleHistory(Dictionary<string, List<List<UserFilterRule>>> history, string filterId,
        out List<UserFilterRule> snapshot)
    {
        if (history.TryGetValue(filterId, out List<List<UserFilterRule>>? stack) && stack.Count > 0)
        {
            snapshot = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            return true;
        }
        snapshot = [];
        return false;
    }

    void PushRuleUndo(string filterId, FilterCustomization custom)
    {
        PushRuleHistory(_undoHistory, filterId, CloneRules(custom));
        _redoHistory.Remove(filterId);
    }

    bool CanUndoRules(string filterId) =>
        _undoHistory.TryGetValue(filterId, out List<List<UserFilterRule>>? stack) && stack.Count > 0;

    bool CanRedoRules(string filterId) =>
        _redoHistory.TryGetValue(filterId, out List<List<UserFilterRule>>? stack) && stack.Count > 0;

    void UndoRules(string filterId)
    {
        if (_customizations is null) return;
        if (!PopRuleHistory(_undoHistory, filterId, out List<UserFilterRule> snapshot)) return;
        FilterCustomization custom = _customizations.GetOrCreate(filterId);
        PushRuleHistory(_redoHistory, filterId, CloneRules(custom));
        RestoreRules(custom, snapshot);
        CancelRuleEdit();
        SaveCustomizations();
        RerenderFilter(filterId);
    }

    void RedoRules(string filterId)
    {
        if (_customizations is null) return;
        if (!PopRuleHistory(_redoHistory, filterId, out List<UserFilterRule> snapshot)) return;
        FilterCustomization custom = _customizations.GetOrCreate(filterId);
        PushRuleHistory(_undoHistory, filterId, CloneRules(custom));
        RestoreRules(custom, snapshot);
        CancelRuleEdit();
        SaveCustomizations();
        RerenderFilter(filterId);
    }

    void AddRule(FilterCustomization custom, string filterId, int index, UserFilterRule rule)
    {
        PushRuleUndo(filterId, custom);
        custom.Rules.Insert(Math.Clamp(index, 0, custom.Rules.Count), rule);
        SaveCustomizations();
        RerenderFilter(filterId);
    }

    void MoveRule(FilterCustomization custom, string filterId, int index, int delta)
    {
        int target = index + delta;
        if (target < 0 || target >= custom.Rules.Count) return;
        _inspectRuleIndex = -1;
        PushRuleUndo(filterId, custom);
        (custom.Rules[index], custom.Rules[target]) = (custom.Rules[target], custom.Rules[index]);
        if (_editingRuleIndex == index) _editingRuleIndex = target;
        else if (_editingRuleIndex == target) _editingRuleIndex = index;
        SaveCustomizations();
        RerenderFilter(filterId);
    }

    static bool MoveRuleTo(FilterCustomization custom, int index, int target)
    {
        if (index < 0 || index >= custom.Rules.Count || target < 0 || target >= custom.Rules.Count
            || index == target)
            return false;
        UserFilterRule rule = custom.Rules[index];
        custom.Rules.RemoveAt(index);
        custom.Rules.Insert(target, rule);
        return true;
    }

    internal static int ToggleRuleInspectIndex(int current, int index) =>
        current == index ? -1 : index;

    void AdjustEditingIndexForRuleMove(int index, int target)
    {
        if (_editingRuleIndex == index)
        {
            _editingRuleIndex = target;
            return;
        }
        if (index < target && _editingRuleIndex > index && _editingRuleIndex <= target)
            _editingRuleIndex--;
        else if (target < index && _editingRuleIndex >= target && _editingRuleIndex < index)
            _editingRuleIndex++;
    }

    static int DuplicateRuleAt(FilterCustomization custom, int index)
    {
        if (index < 0 || index >= custom.Rules.Count) return -1;
        UserFilterRule source = custom.Rules[index];
        custom.Rules.Insert(index + 1, new UserFilterRule { Text = source.Text, Enabled = source.Enabled });
        return index + 1;
    }

    void DuplicateRule(FilterCustomization custom, string filterId, int index)
    {
        if (index < 0 || index >= custom.Rules.Count) return;
        PushRuleUndo(filterId, custom);
        if (DuplicateRuleAt(custom, index) < 0) return;
        if (_editingRuleIndex > index) _editingRuleIndex++;
        SaveCustomizations();
        RerenderFilter(filterId);
    }

    static bool SetAllRulesEnabledIn(FilterCustomization custom, bool enabled)
    {
        bool changed = false;
        foreach (UserFilterRule rule in custom.Rules)
        {
            if (rule.Enabled == enabled) continue;
            rule.Enabled = enabled;
            changed = true;
        }
        return changed;
    }

    void SetAllRulesEnabled(FilterCustomization custom, string filterId, bool enabled)
    {
        if (custom.Rules.Count == 0 || custom.Rules.All(r => r.Enabled == enabled)) return;
        PushRuleUndo(filterId, custom);
        SetAllRulesEnabledIn(custom, enabled);
        SaveCustomizations();
        RerenderFilter(filterId);
    }

    internal static bool MenuTextMatches(string label, string query)
    {
        string q = query.Trim();
        if (q.Length == 0) return true;
        foreach (string token in q.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            if (!label.Contains(token, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    static bool RuleMatchesSearch(UserFilterRule rule, string query)
    {
        string q = query.Trim();
        return q.Length == 0 || rule.Text.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool RuleMatchesListFilter(UserFilterRule rule, bool onlyEnabled,
        bool onlyMatching, bool hasHoveredItem, bool matchedHoveredItem)
    {
        if (onlyEnabled && !rule.Enabled) return false;
        if (onlyMatching && (!hasHoveredItem || !matchedHoveredItem)) return false;
        return true;
    }

    internal static bool RuleMatchesTypeFilter(bool isQuick, int mode) =>
        mode == 0 || (mode == 1 && isQuick) || (mode == 2 && !isQuick);

    internal static bool HasActiveRuleListFilters(string query, bool onlyEnabled, bool onlyMatching,
        int typeFilter) =>
        query.Trim().Length > 0 || onlyEnabled || onlyMatching || typeFilter != 0;

    static void SortRulesInPlace(FilterCustomization custom) =>
        SortRulesInPlace(custom, RuleSortMode.NameAscending);

    internal static void SortRulesInPlace(FilterCustomization custom, RuleSortMode mode)
    {
        Comparison<UserFilterRule> compare = mode switch
        {
            RuleSortMode.NameDescending => (a, b) =>
                string.Compare(b.Text, a.Text, StringComparison.OrdinalIgnoreCase),
            RuleSortMode.EnabledFirst => (a, b) =>
            {
                int enabled = b.Enabled.CompareTo(a.Enabled);
                return enabled != 0 ? enabled
                    : string.Compare(a.Text, b.Text, StringComparison.OrdinalIgnoreCase);
            },
            _ => (a, b) => string.Compare(a.Text, b.Text, StringComparison.OrdinalIgnoreCase),
        };
        custom.Rules.Sort(compare);
    }

    void SortRules(FilterCustomization custom, string filterId) =>
        SortRulesByMode(custom, filterId, RuleSortMode.NameAscending);

    void SortRulesByMode(FilterCustomization custom, string filterId, RuleSortMode mode)
    {
        if (custom.Rules.Count < 2) return;
        PushRuleUndo(filterId, custom);
        SortRulesInPlace(custom, mode);
        CancelRuleEdit();
        SaveCustomizations();
        RerenderFilter(filterId);
    }

    string CustomizationsExportPath => Path.Combine(_dataDirectory, "customizations.export.json");
    string CustomizationsBackupPath => Path.Combine(_dataDirectory, "customizations.backup.json");

    void BackupCustomizations(string reason)
    {
        if (_customizations is null || string.IsNullOrWhiteSpace(_dataDirectory)) return;
        try
        {
            _customizations.ExportTo(CustomizationsBackupPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _ctx?.Logger.Warn($"backup before {reason} failed: {e.Message}");
        }
    }

    void ExportCustomizations()
    {
        if (_customizations is null) return;
        try
        {
            _customizations.ExportTo(CustomizationsExportPath);
            Toast(Loc.T("Exported rules to customizations.export.json"), ToastSeverity.Info);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Toast(Loc.T("Export failed: {0}", e.Message), ToastSeverity.Warning);
        }
    }

    void CopyCustomizationsJson()
    {
        if (_customizations is null || _ctx is null) return;
        try
        {
            _ctx.Game.Clipboard.SetText(_customizations.ExportJson());
            Toast(Loc.T("Copied customizations JSON to clipboard."), ToastSeverity.Info);
        }
        catch (Exception e)
        {
            Toast(Loc.T("Clipboard copy failed: {0}", e.Message), ToastSeverity.Warning);
        }
    }

    void PasteCustomizationsJson()
    {
        if (_customizations is null || _ctx is null) return;
        try
        {
            string? text = _ctx.Game.Clipboard.GetText();
            if (string.IsNullOrWhiteSpace(text))
            {
                Toast(Loc.T("Clipboard has no JSON text."), ToastSeverity.Warning);
                return;
            }
            ApplyImportedCustomizations(text, Loc.T("clipboard"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
            or System.Text.Json.JsonException or InvalidOperationException or NotSupportedException)
        {
            Toast(Loc.T("Paste failed: {0}", e.Message), ToastSeverity.Warning);
        }
        catch (Exception e)
        {
            Toast(Loc.T("Clipboard read failed: {0}", e.Message), ToastSeverity.Warning);
        }
    }

    void UploadCustomizationsToServer()
    {
        if (_customizations is null || _ctx is not { } ctx) return;
        SendToServer(ctx, new SaveCustomizationsRequest(_customizations.ExportJson()),
            ServerFiltersProtocol.MsgSaveCustomizations);
    }

    void DeleteServerCustomizations()
    {
        if (_ctx is not { } ctx) return;
        SendToServer(ctx, new DeleteCustomizationsRequest(),
            ServerFiltersProtocol.MsgDeleteCustomizations);
    }

    void RequestCustomizationsFromServer(bool automatic = false)
    {
        if (_ctx is not { } ctx) return;
        _autoCustomizationsRequest = automatic;
        SendToServer(ctx, new RequestCustomizations(), ServerFiltersProtocol.MsgRequestCustomizations);
    }

    void ImportCustomizations()
    {
        if (_customizations is null) return;
        try
        {
            string path = CustomizationsExportPath;
            if (!File.Exists(path))
            {
                Toast(Loc.T("No customizations.export.json found in mod data."), ToastSeverity.Warning);
                return;
            }
            ApplyImportedCustomizations(File.ReadAllText(path), "customizations.export.json");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
            or System.Text.Json.JsonException or InvalidOperationException or NotSupportedException)
        {
            Toast(Loc.T("Import failed: {0}", e.Message), ToastSeverity.Warning);
        }
    }

    void CopyTextToClipboard(string text, string label)
    {
        if (_ctx is null)
        {
            Toast(Loc.T("Clipboard is unavailable."), ToastSeverity.Warning);
            return;
        }
        try
        {
            _ctx.Game.Clipboard.SetText(text);
            Toast(Loc.T("Copied {0} to clipboard.", label), ToastSeverity.Info);
        }
        catch (Exception e)
        {
            Toast(Loc.T("Clipboard copy failed: {0}", e.Message), ToastSeverity.Warning);
        }
    }

    bool TryPasteClipboard(out string text)
    {
        text = "";
        if (_ctx is null)
        {
            Toast(Loc.T("Clipboard is unavailable."), ToastSeverity.Warning);
            return false;
        }
        try
        {
            string? clip = _ctx.Game.Clipboard.GetText();
            if (string.IsNullOrWhiteSpace(clip))
            {
                Toast(Loc.T("Clipboard is empty."), ToastSeverity.Warning);
                return false;
            }
            text = clip;
            return true;
        }
        catch (Exception e)
        {
            Toast(Loc.T("Clipboard read failed: {0}", e.Message), ToastSeverity.Warning);
            return false;
        }
    }

    void PasteDraftText()
    {
        if (!TryPasteClipboard(out string text)) return;
        _ruleDraft = text.Trim();
        _ruleDraftNeedsSync = true;
        _rawRuleOpen = true;
    }

    void CopyQuickRuleText()
    {
        string? inputError = QuickRuleInputError();
        if (inputError is not null)
        {
            Toast(inputError, ToastSeverity.Warning);
            return;
        }
        CopyTextToClipboard(BuildQuickRuleText(CurrentQuickRarityCondition()), Loc.T("quick rule"));
    }

    void ApplyImportedCustomizations(string json, string source)
    {
        if (_customizations is null) return;
        BackupCustomizations(source);
        string? currentId = _customizingFilterId;
        if (currentId is not null)
            PushRuleUndo(currentId, _customizations.GetOrCreate(currentId));
        int rules = _customizations.ImportJson(json);
        SaveCustomizations();
        CancelRuleEdit();
        if (currentId is not null) RerenderFilter(currentId);
        Toast(Loc.T("Imported {0} rule(s) from {1}.", rules, source), ToastSeverity.Info);
    }

    void SaveProfile(string name)
    {
        if (_customizations is null || _profiles is null) return;
        string trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            Toast(Loc.T("Profile name is empty."), ToastSeverity.Warning);
            return;
        }
        try
        {
            _profiles.SaveProfile(trimmed, _customizations.Items);
            _profileName = "";
            Toast(Loc.T("Saved profile '{0}'.", trimmed), ToastSeverity.Info);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Toast(Loc.T("Profile save failed: {0}", e.Message), ToastSeverity.Warning);
        }
    }

    void LoadProfile(string name)
    {
        if (_customizations is null || _profiles is null) return;
        try
        {
            BackupCustomizations($"loading profile '{name}'");
            _profiles.ApplyTo(name, _customizations);
            _undoHistory.Clear();
            _redoHistory.Clear();
            CancelRuleEdit();
            SaveCustomizations();
            if (_customizingFilterId is { } id) RerenderFilter(id);
            Toast(Loc.T("Loaded profile '{0}'.", name), ToastSeverity.Info);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
            or KeyNotFoundException or System.Text.Json.JsonException)
        {
            Toast(Loc.T("Profile load failed: {0}", e.Message), ToastSeverity.Warning);
        }
    }

    void DeleteProfile(string name)
    {
        if (_profiles is null) return;
        try
        {
            if (_profiles.Delete(name)) Toast(Loc.T("Deleted profile '{0}'.", name), ToastSeverity.Info);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Toast(Loc.T("Profile delete failed: {0}", e.Message), ToastSeverity.Warning);
        }
    }

    void DuplicateProfile(string name)
    {
        if (_profiles is null) return;
        try
        {
            string copy = _profiles.Duplicate(name);
            _profileName = "";
            Toast(Loc.T("Copied profile '{0}' to '{1}'.", name, copy), ToastSeverity.Info);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
            or KeyNotFoundException or InvalidOperationException)
        {
            Toast(Loc.T("Profile copy failed: {0}", e.Message), ToastSeverity.Warning);
        }
    }

    void RenameProfile(string oldName, string newName)
    {
        if (_profiles is null) return;
        try
        {
            _profiles.Rename(oldName, newName);
            _profileName = "";
            Toast(Loc.T("Renamed profile '{0}' to '{1}'.", oldName, newName.Trim()), ToastSeverity.Info);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
            or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            Toast(Loc.T("Profile rename failed: {0}", e.Message), ToastSeverity.Warning);
        }
    }

    static ulong QuickClassBit(string name)
    {
        int index = Array.IndexOf(QuickClasses, name);
        return index > 0 ? 1UL << index : 0;
    }

    void ResetQuickBuilder()
    {
        _quickHide = true;
        _quickClassMask = 0;
        _quickRarityIndex = 0;
        _quickBase = "";
        _quickItemLevelMin = 0;
        _quickItemLevelMax = 0;
        _quickQualityMin = 0;
        _quickQualityMax = 0;
        _quickSocketsMin = 0;
        _quickSocketsMax = 0;
        _quickLinksMin = 0;
        _quickLinksMax = 0;
        _quickStackMin = 0;
        _quickStackMax = 0;
        _quickCorrupted = false;
        _quickIdentified = 0;
        _quickMirrored = false;
        _quickFractured = false;
        _quickSynthesised = false;
        _quickEnchanted = false;
        _quickInfluenceMask = 0;
        _quickSocketGroup = "";
        _quickSocketColors = "";
        _quickSpecialMask = 0;
        Array.Clear(_quickExtraMin);
        Array.Clear(_quickExtraMax);
        _quickMapTierMin = 0;
        _quickMapTierMax = 0;
        _quickGemLevelMin = 0;
        _quickGemLevelMax = 0;
        _quickGemType = "";
        _quickAreaLevelMin = 0;
        _quickAreaLevelMax = 0;
        _quickDropLevelMin = 0;
        _quickDropLevelMax = 0;
        _quickWidthMin = 0;
        _quickWidthMax = 0;
        _quickHeightMin = 0;
        _quickHeightMax = 0;
        _quickMods.Clear();
        _quickStyle = QuickStyle.Default;
        _quickTab = 0;
    }

    void ApplyQuickTemplate(int index)
    {
        ResetQuickBuilder();
        switch (index)
        {
            case 0:
                _quickHide = false;
                _quickClassMask = QuickClassBit("Body Armours");
                _quickLinksMin = 6;
                break;
            case 1:
                _quickHide = false;
                _quickClassMask = QuickClassBit("Body Armours");
                _quickSocketGroup = "RGB";
                break;
            case 2:
                _quickHide = false;
                _quickClassMask = QuickClassBit("Body Armours");
                _quickMods.Add(new QuickModCondition(0, 1));
                break;
            case 3:
                _quickHide = false;
                _quickClassMask = QuickClassBit("Body Armours");
                _quickRarityIndex = 3;
                _quickItemLevelMin = 84;
                break;
            case 4:
                _quickHide = false;
                _quickClassMask = QuickClassBit("Body Armours");
                _quickInfluenceMask = 0x3F;
                break;
            case 5:
                _quickHide = false;
                _quickClassMask = QuickClassBit("Maps");
                _quickMapTierMin = 14;
                break;
            case 6:
                _quickHide = false;
                _quickClassMask = QuickClassBit("Rings") | QuickClassBit("Amulets");
                _quickRarityIndex = 3;
                _quickIdentified = 2;
                break;
            case 7:
                _quickHide = false;
                _quickClassMask = QuickClassBit("Helmets");
                _quickEnchanted = true;
                break;
            case 8:
                _quickHide = true;
                _quickClassMask = QuickClassBit("Body Armours");
                _quickRarityIndex = 1;
                break;
            case 9:
                _quickHide = false;
                _quickClassMask = QuickClassBit("Body Armours");
                _quickMods.Add(new QuickModCondition(0, 1));
                _quickMods.Add(new QuickModCondition(11, 2));
                _quickMods.Add(new QuickModCondition(12, 2));
                break;
            case 10:
                _quickHide = false;
                _quickClassMask = QuickClassBit("Maps");
                _quickMapTierMin = 16;
                break;
            case 11:
                _quickHide = false;
                _quickClassMask = QuickClassBit("Skill Gems") | QuickClassBit("Support Gems");
                _quickGemLevelMin = 20;
                _quickQualityMin = 20;
                break;
            case 12:
                _quickHide = false;
                _quickClassMask = QuickClassBit("Stackable Currency");
                break;
            case 13:
                _quickHide = false;
                _quickClassMask = QuickClassBit("Jewels");
                _quickRarityIndex = 3;
                _quickItemLevelMin = 84;
                break;
            case 14:
                _quickHide = false;
                _quickClassMask = QuickClassBit("Body Armours");
                _quickSocketsMin = 4;
                _quickSocketsMax = 4;
                _quickSocketColors = "WWWW";
                break;
            case 15:
                _quickHide = false;
                _quickClassMask = QuickClassBit("Body Armours");
                _quickMods.Add(new QuickModCondition(0, 1));
                _quickMods.Add(new QuickModCondition(45, 3, 2));
                break;
            case 16:
                _quickHide = false;
                _quickClassMask = QuickClassBit("Body Armours");
                _quickExtraMin[5] = 90;
                break;
            case 17:
                _quickHide = false;
                _quickClassMask = QuickClassBit("Body Armours");
                _quickLinksMin = 4;
                break;
            case 18:
                _quickHide = false;
                _quickClassMask = QuickClassBit("Boots");
                _quickMods.Add(new QuickModCondition(9, 2));
                break;
            case 19:
                _quickHide = false;
                _quickClassMask = QuickClassBit("Helmets") | QuickClassBit("Gloves") | QuickClassBit("Boots");
                _quickRarityIndex = 3;
                _quickItemLevelMin = 60;
                break;
            case 20:
                _quickHide = false;
                _quickClassMask = QuickClassBit("Body Armours");
                _quickRarityIndex = 3;
                _quickMods.Add(new QuickModCondition(ExplicitModTable.GoodExplicitGroup, 13, 2));
                break;
        }
    }

    void SaveQuickTemplate(string name)
    {
        if (_quickTemplates is null) return;
        string trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            Toast(Loc.T("Template name is empty."), ToastSeverity.Warning);
            return;
        }
        string? inputError = QuickRuleInputError();
        if (inputError is not null)
        {
            Toast(inputError, ToastSeverity.Warning);
            return;
        }
        string text = BuildQuickRuleText(CurrentQuickRarityCondition());
        try
        {
            _quickTemplates.Save(trimmed, text);
            _quickTemplateName = "";
            Toast(Loc.T("Saved template '{0}'.", trimmed), ToastSeverity.Info);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Toast(Loc.T("Template save failed: {0}", e.Message), ToastSeverity.Warning);
        }
    }

    void ApplyQuickTemplateText(string text)
    {
        if (!TryParseQuickRule(text, out QuickRuleFields fields))
        {
            Toast(Loc.T("Saved template is not a quick rule."), ToastSeverity.Warning);
            return;
        }
        ApplyQuickRuleFields(fields);
        _quickTab = fields.Mods is { Length: > 0 } ? 1
            : (fields.Style.HasAny ? 5
            : (fields.Corrupted || fields.Identified != 0 || fields.Mirrored
                || fields.Fractured || fields.Synthesised || fields.Enchanted
                || fields.SpecialMask != 0 ? 4 : 0));
    }

    void DeleteQuickTemplate(string name)
    {
        if (_quickTemplates is null) return;
        try
        {
            if (_quickTemplates.Delete(name))
                Toast(Loc.T("Deleted template '{0}'.", name), ToastSeverity.Info);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Toast(Loc.T("Template delete failed: {0}", e.Message), ToastSeverity.Warning);
        }
    }

    bool DuplicateQuickTemplate(string name)
    {
        if (_quickTemplates is null) return false;
        try
        {
            string copy = _quickTemplates.Duplicate(name);
            _quickTemplateName = "";
            Toast(Loc.T("Copied template '{0}' to '{1}'.", name, copy), ToastSeverity.Info);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
            or KeyNotFoundException or InvalidOperationException)
        {
            Toast(Loc.T("Template copy failed: {0}", e.Message), ToastSeverity.Warning);
            return false;
        }
    }

    bool RenameQuickTemplate(string oldName, string newName)
    {
        if (_quickTemplates is null) return false;
        try
        {
            _quickTemplates.Rename(oldName, newName);
            _quickTemplateName = "";
            Toast(Loc.T("Renamed template '{0}' to '{1}'.", oldName, newName.Trim()), ToastSeverity.Info);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
            or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            Toast(Loc.T("Template rename failed: {0}", e.Message), ToastSeverity.Warning);
            return false;
        }
    }

    void ApplyRawSnippet(int index)
    {
        if (index < 0 || index >= RawRuleSnippets.Length) return;
        _ruleDraft = RawRuleSnippets[index].Text;
        _ruleDraftNeedsSync = true;
        _rawRuleOpen = true;
    }

    static string StripFilterComment(string line)
    {
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"') quoted = !quoted;
            else if (c == '#' && !quoted) return line[..i].TrimEnd();
        }
        return line;
    }

    static bool IsHoverStyleLine(string line)
    {
        foreach (string keyword in HoverStyleKeywords)
            if (HasKeyword(line, keyword, out _)) return true;
        return false;
    }

    internal static bool TrySplitRuleForTest(string ruleText, out List<string> conditions)
    {
        var list = new List<string>();
        int actions = 0;
        foreach (string raw in ruleText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = StripFilterComment(raw).Trim();
            if (line.Length == 0) continue;
            if (line.Equals("Show", StringComparison.OrdinalIgnoreCase)
                || line.Equals("Hide", StringComparison.OrdinalIgnoreCase)
                || line.Equals("Continue", StringComparison.OrdinalIgnoreCase))
            {
                actions++;
                continue;
            }
            if (actions == 0) return FailSplit(out conditions);
            if (IsHoverStyleLine(line)) continue;
            list.Add(line);
        }
        if (actions != 1) return FailSplit(out conditions);
        conditions = list;
        return true;

        static bool FailSplit(out List<string> conditions)
        {
            conditions = [];
            return false;
        }
    }

    static bool HasBalancedQuotes(string text)
    {
        bool quoted = false;
        foreach (string raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string clean = StripFilterComment(raw);
            foreach (char c in clean)
                if (c == '"') quoted = !quoted;
        }
        return !quoted;
    }

    internal enum RawLineClass { Empty, Comment, Action, Style, Condition }

    internal static RawLineClass ClassifyRawLine(string rawLine)
    {
        if (string.IsNullOrWhiteSpace(rawLine)) return RawLineClass.Empty;
        if (rawLine.TrimStart().StartsWith('#')) return RawLineClass.Comment;
        string stripped = StripFilterComment(rawLine).Trim();
        if (stripped.Length == 0) return RawLineClass.Comment;
        if (stripped.Equals("Show", StringComparison.OrdinalIgnoreCase)
            || stripped.Equals("Hide", StringComparison.OrdinalIgnoreCase)
            || stripped.Equals("Continue", StringComparison.OrdinalIgnoreCase))
            return RawLineClass.Action;
        if (IsHoverStyleLine(stripped)) return RawLineClass.Style;
        return RawLineClass.Condition;
    }

    void DrawRawSyntaxHighlight(IOverlayDraw ui, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        int shown = 0;
        foreach (string raw in lines)
        {
            if (shown >= 10)
            {
                ui.TextDisabled("...");
                break;
            }
            if (string.IsNullOrWhiteSpace(raw)) continue;
            RawLineClass kind = ClassifyRawLine(raw);
            string line = raw.TrimEnd();
            if (line.Length > 110) line = line[..107] + "...";
            uint color = kind switch
            {
                RawLineClass.Action => line.TrimStart().StartsWith("Hide", StringComparison.OrdinalIgnoreCase)
                    ? PoeWarn : PoeOk,
                RawLineClass.Comment => PoeMuted,
                RawLineClass.Style => PoeGoldDim,
                RawLineClass.Condition => PoeText,
                _ => PoeMuted,
            };
            ui.TextColored(color, line);
            shown++;
        }
    }

    static string FirstLineKeyword(string line)
    {
        string trimmed = line.TrimStart();
        int end = 0;
        while (end < trimmed.Length && !char.IsWhiteSpace(trimmed[end])) end++;
        return trimmed[..end];
    }

    internal static string? RawRuleDraftWarning(string text, out int conditionCount)
    {
        conditionCount = 0;
        if (string.IsNullOrWhiteSpace(text)) return Loc.T("Rule is empty.");
        if (!HasBalancedQuotes(text)) return Loc.T("Unbalanced double quote.");
        if (!TrySplitRuleForTest(text, out List<string> conditions))
            return Loc.T("Single Show/Hide block recommended; multi-block/Continue rules stay raw "
                + "and cannot be quick-tested.");
        conditionCount = conditions.Count;
        foreach (string condition in conditions)
        {
            string keyword = FirstLineKeyword(condition);
            if (!KnownFilterConditions.Contains(keyword))
                return Loc.T("Unknown condition '{0}'; the client refuses filters with unknown conditions.", keyword);
        }
        return null;
    }

    void DrawRawRuleValidation(IOverlayDraw ui, string text)
    {
        string? warning = RawRuleDraftWarning(text, out int conditions);
        if (warning is not null)
        {
            ui.TextColored(PoeWarn, warning);
            return;
        }
        if (conditions == 0) ui.TextColored(PoeMuted, Loc.T("Valid action with no conditions."));
        else ui.TextColored(PoeOk, Loc.T("Single action block, {0} condition(s).", conditions));
    }

    internal static bool TryEvaluateCondition(IItemFilterService filter, uint entityId, string condition,
        out bool matched)
    {
        string body = condition.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\n    ");
        string text = "Show\n    " + body + "\n\nHide\n";
        ItemFilterResult result = filter.ParseAndEvaluate(text, entityId, out _);
        matched = result.Evaluated && result.IsVisible;
        return result.Evaluated;
    }

    internal static bool EvaluateRuleTextForEntity(IItemFilterService filter, uint entityId, string ruleText,
        out List<HoverConditionResult> results, out bool overall)
    {
        results = [];
        overall = false;
        if (!TrySplitRuleForTest(ruleText, out List<string> conditions)) return false;
        bool all = true;
        foreach (string condition in conditions)
        {
            bool evaluated = TryEvaluateCondition(filter, entityId, condition, out bool matched);
            results.Add(new HoverConditionResult(condition, matched, evaluated));
            if (!evaluated || !matched) all = false;
        }
        overall = all;
        return true;
    }

    internal static bool TryRuleMatchesEntity(IItemFilterService filter, uint entityId, string ruleText,
        out bool matches)
    {
        matches = false;
        if (!EvaluateRuleTextForEntity(filter, entityId, ruleText, out _, out bool overall)) return false;
        matches = overall;
        return true;
    }

    internal static int FirstMatchingEnabledRuleIndex(IReadOnlyList<UserFilterRule> rules,
        IReadOnlyList<(bool Supported, bool Matched)> results)
    {
        int count = Math.Min(rules.Count, results.Count);
        for (int i = 0; i < count; i++)
            if (rules[i].Enabled && results[i].Supported && results[i].Matched) return i;
        return -1;
    }

    internal static List<(bool Supported, bool Matched)> ComputeHoverRuleResults(
        IItemFilterService filter, uint entityId, IReadOnlyList<UserFilterRule> rules)
    {
        var results = new List<(bool Supported, bool Matched)>(rules.Count);
        foreach (UserFilterRule rule in rules)
        {
            bool supported = TryRuleMatchesEntity(filter, entityId, rule.Text, out bool matched);
            results.Add((supported, supported && matched));
        }
        return results;
    }

    List<(bool Supported, bool Matched)> GetHoverRuleResults(IClientContext ctx, string filterId,
        FilterCustomization custom)
    {
        if (_hoverTestEntityId == 0) return [];
        var keyBuilder = new StringBuilder(64 + custom.Rules.Count * 32);
        keyBuilder.Append(_hoverTestEntityId).Append('|').Append(filterId).Append('\n');
        foreach (UserFilterRule rule in custom.Rules)
            keyBuilder.Append(rule.Enabled ? '1' : '0').Append(rule.Text).Append('\u001f');
        string key = keyBuilder.ToString();
        if (!string.Equals(key, _hoverRulesKey, StringComparison.Ordinal))
        {
            _hoverRulesKey = key;
            _hoverRulesResults.Clear();
            _hoverRulesResults.AddRange(ComputeHoverRuleResults(ctx.Game.ItemFilter, _hoverTestEntityId,
                custom.Rules));
        }
        return _hoverRulesResults;
    }

    void UpdateHoveredItemTest(IClientContext ctx)
    {
        try
        {
            WorldEntitySnapshot? hovered = ctx.Game.World.GetHoveredWorldEntity();
            if (hovered is { IsWorldItem: true, WorldItem: { } worldItem })
            {
                _hoverTestEntityId = hovered.EntityId;
                _hoverTestLabel = string.IsNullOrWhiteSpace(worldItem.BaseName)
                    ? Loc.T("(item)")
                    : ExplicitBaseTable.Instance.DisplayNameFor(worldItem.BaseName);
                _hoverTestItemLevel = worldItem.ItemLevel;
                _hoverTestInventoryItem = null;
                _hoverTestInventoryDetails = null;
                _hoverTestInventoryKey = "";
                return;
            }
        }
        catch (Exception)
        {
            // fall through to inventory/stash hover
        }
        try
        {
            HoveredItemInfo? inv = ctx.Game.Hover.HoveredItem;
            if (inv is not null)
            {
                string key = $"{inv.InventoryId}:{inv.ItemId}:{inv.EntityHandle}";
                _hoverTestEntityId = 0;
                _hoverTestInventoryItem = inv;
                _hoverTestLabel = string.IsNullOrWhiteSpace(inv.BaseName)
                    ? Loc.T("(item)")
                    : ExplicitBaseTable.Instance.DisplayNameFor(inv.BaseName);
                _hoverTestItemLevel = inv.ItemLevel;
                if (!string.Equals(_hoverTestInventoryKey, key, StringComparison.Ordinal)
                    || _hoverTestInventoryDetails is null)
                {
                    _hoverTestInventoryKey = key;
                    _hoverTestInventoryDetails = ctx.Game.Inventory.GetItemDetails(inv.InventoryId, inv.ItemId)
                        ?? ctx.Game.Inventory.GetItemDetails(inv.EntityHandle);
                    if (_hoverTestInventoryDetails is { ItemLevel: > 0 } details)
                        _hoverTestItemLevel = details.ItemLevel;
                }
                return;
            }
        }
        catch (Exception)
        {
            // below clears the stale hover target
        }
        _hoverTestEntityId = 0;
        _hoverTestInventoryItem = null;
        _hoverTestInventoryDetails = null;
        _hoverTestInventoryKey = "";
        _hoverTestLabel = "";
    }

    static bool TryEvaluateInventoryCondition(ItemDetails item, string condition, out bool matched)
    {
        matched = false;
        string line = condition.Trim();
        if (line.Length == 0) return false;
        if (HasKeyword(line, "Class", out string value))
        {
            if (!TryParseQuotedNames(value, out string[] classNames)) return false;
            ulong baseMask = ExplicitBaseTable.Instance.ClassMaskFor(item.BaseName);
            foreach (string className in classNames)
            {
                int idx = Array.FindIndex(QuickClasses,
                    c => string.Equals(c, className, StringComparison.OrdinalIgnoreCase));
                if (idx > 0 && (baseMask & (1UL << idx)) != 0) { matched = true; break; }
            }
            return true;
        }
        if (HasKeyword(line, "BaseType", out value))
        {
            if (!TryParseQuotedNames(value, out string[] baseNames)) return false;
            string itemBase = ExplicitBaseTable.Instance.CanonicalName(item.BaseName);
            matched = baseNames.Any(b => string.Equals(
                ExplicitBaseTable.Instance.CanonicalName(b), itemBase, StringComparison.OrdinalIgnoreCase));
            return true;
        }
        if (HasKeyword(line, "Rarity", out value))
        {
            string cond = "Rarity " + value;
            int idx = Array.FindIndex(QuickRarityConditions,
                c => string.Equals(c, cond, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;
            int rarity = item.Rarity switch
            {
                ItemRarity.Normal => 0,
                ItemRarity.Magic => 1,
                ItemRarity.Rare => 2,
                ItemRarity.Unique => 3,
                _ => -1,
            };
            matched = idx switch
            {
                0 => true,
                1 => rarity == 0,
                2 => rarity == 1,
                3 => rarity == 2,
                4 => rarity == 3,
                5 => rarity is >= 0 and <= 1,
                6 => rarity >= 2,
                _ => false,
            };
            return true;
        }
        if (HasKeyword(line, "HasInfluence", out value))
        {
            if (!TryParseInfluence(value, out int mask)) return false;
            if ((mask & QuickInfluenceNoneBit) != 0)
            {
                matched = item.InfluenceNames.Count == 0;
                return true;
            }
            for (int i = 0; i < 6; i++)
                if ((mask & (1 << i)) != 0
                    && item.InfluenceNames.Any(n => string.Equals(n, QuickInfluenceLabels[i],
                        StringComparison.OrdinalIgnoreCase)))
                    matched = true;
            return true;
        }
        if (HasKeyword(line, "SocketGroup", out value))
        {
            string raw = value.Trim().Trim('"');
            string group = NormalizeSocketGroup(raw);
            if (group.Length == 0) return false;
            foreach (var linkGroup in item.Sockets.Sockets.GroupBy(s => s.Group))
            {
                string colors = string.Concat(linkGroup.OrderBy(s => s.Index).Select(s => s.ColorCode));
                if (colors.Contains(group, StringComparison.OrdinalIgnoreCase)) { matched = true; break; }
            }
            return true;
        }
        if (TryParseQuickNumericLine(line, out int numericKeyword, out int boundOp, out int numericValue))
        {
            long? actual = numericKeyword switch
            {
                0 => item.ItemLevel,
                1 => item.Quality,
                2 => item.Sockets.SocketCount,
                3 => item.Sockets.MaxLinkCount,
                4 => item.StackSize,
                5 => item.MapTier,
                6 => item.GemLevel,
                9 => item.Width,
                10 => item.Height,
                11 => item.ScourgeMods.Count,
                12 => item.Armour,
                13 => item.Evasion,
                14 => item.EnergyShield,
                15 => item.Ward,
                17 => item.MemoryStrands,
                18 => item.EnchantMods.Count,
                _ => null,
            };
            if (actual is not long v) return false;
            matched = boundOp switch
            {
                1 => v >= numericValue,
                2 => v <= numericValue,
                _ => v == numericValue,
            };
            return true;
        }
        if (line.StartsWith("Sockets >=", StringComparison.OrdinalIgnoreCase))
        {
            string raw = line["Sockets >=".Length..].Trim().Trim('"');
            string colors = NormalizeSocketGroup(raw);
            if (colors.Length == 0) return false;
            var available = new Dictionary<char, int>();
            foreach (ItemSocketInfo socket in item.Sockets.Sockets)
            {
                char code = socket.ColorCode.Length > 0 ? socket.ColorCode[0] : '?';
                available[code] = available.GetValueOrDefault(code) + 1;
            }
            matched = true;
            foreach (char c in "RGBWAD")
            {
                int need = colors.Count(x => x == c);
                if (need > available.GetValueOrDefault(c)) { matched = false; break; }
            }
            return true;
        }
        if (HasKeyword(line, "HasExplicitMod", out value))
        {
            if (!TryParseQuickExplicitModValue(value, out int minCount, out string[] names)) return false;
            var wanted = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            int count = item.ExplicitMods.Concat(item.CraftedMods).Concat(item.FracturedMods)
                .Count(m => wanted.Contains(m.Name));
            matched = minCount > 1 ? count >= minCount : count > 0;
            return true;
        }
        if (line.Equals("Identified True", StringComparison.OrdinalIgnoreCase)) { matched = item.IsIdentified; return true; }
        if (line.Equals("Identified False", StringComparison.OrdinalIgnoreCase)) { matched = !item.IsIdentified; return true; }
        if (line.Equals("Mirrored True", StringComparison.OrdinalIgnoreCase)) { matched = item.IsMirrored; return true; }
        if (line.Equals("FracturedItem True", StringComparison.OrdinalIgnoreCase)) { matched = item.IsFractured; return true; }
        if (line.Equals("SynthesisedItem True", StringComparison.OrdinalIgnoreCase)) { matched = item.IsSynthesised; return true; }
        if (line.Equals("Corrupted True", StringComparison.OrdinalIgnoreCase)) { matched = item.IsCorrupted; return true; }
        if (line.Equals("AnyEnchantment True", StringComparison.OrdinalIgnoreCase)) { matched = item.EnchantMods.Count > 0; return true; }
        if (line.Equals("HasImplicitMod True", StringComparison.OrdinalIgnoreCase)) { matched = item.ImplicitMods.Count > 0; return true; }
        if (line.Equals("Scourged True", StringComparison.OrdinalIgnoreCase)) { matched = item.ScourgeMods.Count > 0; return true; }
        return false;
    }

    internal static bool EvaluateRuleTextForInventoryItem(ItemDetails item, string ruleText,
        out List<HoverConditionResult> results, out bool overall)
    {
        results = [];
        overall = false;
        if (!TrySplitRuleForTest(ruleText, out List<string> conditions)) return false;
        bool all = true;
        foreach (string condition in conditions)
        {
            bool evaluated = TryEvaluateInventoryCondition(item, condition, out bool matched);
            results.Add(new HoverConditionResult(condition, matched, evaluated));
            if (!evaluated || !matched) all = false;
        }
        overall = all && conditions.Count > 0;
        return true;
    }

    void DrawHoverRuleTest(IOverlayDraw ui, string ruleText, bool includeAllRules = true)
    {
        if (_ctx is not { } ctx) return;
        bool inventoryHover = _hoverTestEntityId == 0 && _hoverTestInventoryKey.Length > 0;
        if (_hoverTestEntityId == 0 && !inventoryHover)
        {
            ui.TextDisabled(Loc.T("Hover a ground or inventory item to test this rule."));
            return;
        }
        string sourceKey = inventoryHover
            ? "inv:" + _hoverTestInventoryKey
            : _hoverTestEntityId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string key = sourceKey + "\n" + ruleText;
        if (!string.Equals(key, _hoverTestRuleKey, StringComparison.Ordinal))
        {
            _hoverTestRuleKey = key;
            _hoverTestConditions.Clear();
            List<HoverConditionResult> results = [];
            if (inventoryHover)
            {
                _hoverTestSupported = _hoverTestInventoryDetails is { } inventoryItem
                    && !string.IsNullOrWhiteSpace(ruleText)
                    && EvaluateRuleTextForInventoryItem(inventoryItem, ruleText, out results, out _hoverTestOverall);
            }
            else
            {
                _hoverTestSupported = !string.IsNullOrWhiteSpace(ruleText)
                    && EvaluateRuleTextForEntity(ctx.Game.ItemFilter, _hoverTestEntityId, ruleText,
                        out results, out _hoverTestOverall);
            }
            if (_hoverTestSupported) _hoverTestConditions.AddRange(results);
        }
        string label = Loc.T("Hover: {0} (ilvl {1})", _hoverTestLabel, _hoverTestItemLevel);
        if (!_hoverTestSupported)
        {
            ui.TextColored(PoeMuted, label + Loc.T(" - enter a single rule to test."));
            if (includeAllRules) DrawHoverAllRulesSummary(ui, ctx);
            return;
        }
        ui.TextColored(_hoverTestOverall ? PoeOk : PoeWarn,
            label + (_hoverTestOverall ? Loc.T(" - MATCH") : Loc.T(" - no match")));
        foreach (HoverConditionResult condition in _hoverTestConditions)
        {
            string prefix = !condition.Evaluated ? Loc.T("  ERR  ") : (condition.Pass ? Loc.T("  PASS ") : Loc.T("  FAIL "));
            ui.TextColored(!condition.Evaluated || !condition.Pass ? PoeWarn : PoeOk,
                prefix + TruncateDisplay(condition.Text, 100));
        }
        if (includeAllRules) DrawHoverAllRulesSummary(ui, ctx);
    }

    void DrawInspectedRuleDetails(IOverlayDraw ui, int index, UserFilterRule rule, float s)
    {
        ui.Indent(14f * s);
        ui.PushId("inspect");
        ui.TextColored(PoeMuted, Loc.T("RULE #{0} CONDITIONS", index + 1));
        DrawHoverRuleTest(ui, rule.Text, false);
        ui.PopId();
        ui.Unindent(14f * s);
        ui.Spacing();
    }

    void DrawHoverAllRulesSummary(IOverlayDraw ui, IClientContext ctx)
    {
        if (_customizingFilterId is not { } filterId || _customizations?.Get(filterId) is not { } custom
            || custom.Rules.Count == 0)
            return;
        List<(bool Supported, bool Matched)> results = GetHoverRuleResults(ctx, filterId, custom);
        int enabled = 0;
        int matched = 0;
        for (int i = 0; i < custom.Rules.Count && i < results.Count; i++)
        {
            if (!custom.Rules[i].Enabled) continue;
            enabled++;
            if (results[i].Supported && results[i].Matched) matched++;
        }
        if (enabled > 0)
        {
            int firstMatch = FirstMatchingEnabledRuleIndex(custom.Rules, results);
            string firstText = firstMatch >= 0 ? Loc.T(" | first match: #{0}", firstMatch + 1) : "";
            ui.TextColored(PoeMuted,
                Loc.T("Enabled rules matching hovered item: {0}/{1}", matched, enabled) + firstText);
        }
    }

    static string QuickNum(int value) =>
        value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    static bool HasKeyword(string line, string keyword, out string rest)
    {
        rest = "";
        if (!line.StartsWith(keyword, StringComparison.OrdinalIgnoreCase)) return false;
        if (line.Length > keyword.Length && !char.IsWhiteSpace(line[keyword.Length])) return false;
        rest = line[keyword.Length..].Trim();
        return true;
    }

    static bool TryParseQuickNumericLine(string line, out int keyword, out int op, out int value)
    {
        keyword = -1;
        op = 0;
        value = 0;
        for (int i = 0; i < QuickNumericKeywords.Length; i++)
        {
            if (!HasKeyword(line, QuickNumericKeywords[i], out string rest)) continue;
            if (rest.StartsWith(">=", StringComparison.Ordinal))
            {
                op = 1;
                rest = rest[2..];
            }
            else if (rest.StartsWith("<=", StringComparison.Ordinal))
            {
                op = 2;
                rest = rest[2..];
            }
            else if (rest.StartsWith("=", StringComparison.Ordinal))
            {
                op = 3;
                rest = rest[1..];
            }
            else
            {
                return false;
            }
            if (!int.TryParse(rest.Trim(), out value) || value < 0) return false;
            keyword = i;
            return true;
        }
        return false;
    }

    static int QuickNumericLimit(int keyword) =>
        keyword >= 0 && keyword < QuickNumericLimits.Length ? QuickNumericLimits[keyword] : 100;

    static bool TryParseQuickSpecialState(string line, out int bit)
    {
        for (int i = 0; i < QuickSpecialStates.Length; i++)
        {
            if (line.Equals(QuickSpecialStates[i].Keyword + " True",
                    StringComparison.OrdinalIgnoreCase))
            {
                bit = i;
                return true;
            }
        }
        bit = -1;
        return false;
    }

    static void ApplyQuickBound(int op, int value, ref int min, ref int max)
    {
        if (op == 1) min = value;
        else if (op == 2) max = value;
        else
        {
            min = value;
            max = value;
        }
    }

    static bool ParseFail(out QuickRuleFields fields)
    {
        fields = default;
        return false;
    }

    static bool TryParseQuickExplicitModValue(string value, out int minCount, out string[] names)
    {
        minCount = 1;
        names = [];
        string raw = value.Trim();
        if (raw.StartsWith(">=", StringComparison.Ordinal))
        {
            raw = raw[2..].TrimStart();
            int digits = 0;
            while (digits < raw.Length && char.IsAsciiDigit(raw[digits])) digits++;
            if (digits == 0 || !int.TryParse(raw[..digits], out minCount)
                || minCount < 1 || minCount > MaxQuickModMinCount)
                return false;
            raw = raw[digits..].Trim();
        }
        return TryParseQuotedNames(raw, out names);
    }

    static bool TryParseQuotedNames(string value, out string[] names)
    {
        names = [];
        var list = new List<string>();
        int i = 0;
        while (i < value.Length)
        {
            while (i < value.Length && char.IsWhiteSpace(value[i])) i++;
            if (i >= value.Length) break;
            if (value[i] != '"') return false;
            int close = value.IndexOf('"', i + 1);
            if (close < 0) return false;
            string name = value[(i + 1)..close];
            if (name.Length == 0) return false;
            list.Add(name);
            i = close + 1;
        }
        if (list.Count == 0) return false;
        names = [.. list];
        return true;
    }

    static bool TryParseInts(string value, out int[] numbers)
    {
        string[] parts = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        numbers = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], out numbers[i])) return false;
        return true;
    }

    static bool TryParseColor(string value, out int r, out int g, out int b, out int a)
    {
        r = g = b = a = 0;
        if (!TryParseInts(value, out int[] n) || (n.Length != 3 && n.Length != 4)) return false;
        for (int i = 0; i < n.Length; i++)
            if (n[i] < 0 || n[i] > 255) return false;
        r = n[0]; g = n[1]; b = n[2];
        a = n.Length == 4 ? n[3] : 255;
        return true;
    }

    bool TryParseQuickRule(string text, out QuickRuleFields fields)
    {
        bool hide = false, action = false, corrupted = false;
        bool mirrored = false, fractured = false, synthesised = false, enchanted = false;
        ulong classMask = 0;
        int rarity = 0;
        int itemLevelMin = 0, itemLevelMax = 0, qualityMin = 0, qualityMax = 0;
        int socketsMin = 0, socketsMax = 0, linksMin = 0, linksMax = 0;
        int stackMin = 0, stackMax = 0;
        int identified = 0, influenceMask = 0;
        int mapTierMin = 0, mapTierMax = 0, gemLevelMin = 0, gemLevelMax = 0;
        int areaLevelMin = 0, areaLevelMax = 0, dropLevelMin = 0, dropLevelMax = 0;
        int widthMin = 0, widthMax = 0, heightMin = 0, heightMax = 0;
        string socketGroup = "";
        string socketColors = "";
        int specialMask = 0;
        int[] extraMin = new int[QuickExtraNumericLabels.Length];
        int[] extraMax = new int[QuickExtraNumericLabels.Length];
        List<(int MinCount, string[] Names)>? modNameLines = null;
        QuickStyle style = QuickStyle.Default;
        string baseName = "";
        string gemType = "";
        foreach (string raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (!action)
            {
                if (line.Equals("Hide", StringComparison.OrdinalIgnoreCase))
                {
                    hide = true;
                    action = true;
                    continue;
                }
                if (line.Equals("Show", StringComparison.OrdinalIgnoreCase))
                {
                    hide = false;
                    action = true;
                    continue;
                }
                return ParseFail(out fields);
            }
            if (HasKeyword(line, "Class", out string value))
            {
                if (!TryParseQuotedNames(value, out string[] classNames))
                    return ParseFail(out fields);
                foreach (string className in classNames)
                {
                    int idx = Array.FindIndex(QuickClasses,
                        c => string.Equals(c, className, StringComparison.OrdinalIgnoreCase));
                    if (idx <= 0) return ParseFail(out fields);
                    classMask |= 1UL << idx;
                }
            }
            else if (HasKeyword(line, "BaseType", out value))
            {
                if (!TryParseQuotedNames(value, out string[] baseNames))
                    return ParseFail(out fields);
                baseName = string.Join(", ", baseNames);
                if (classMask == 0 && baseNames.Length == 1
                    && string.Equals(baseNames[0], ExplicitModTable.BaseScopedBase,
                        StringComparison.OrdinalIgnoreCase))
                    classMask |= 1UL << Array.IndexOf(QuickClasses, "Abyss Jewels");
            }
            else if (HasKeyword(line, "Rarity", out value))
            {
                string cond = "Rarity " + value;
                int idx = Array.FindIndex(QuickRarityConditions,
                    c => string.Equals(c, cond, StringComparison.OrdinalIgnoreCase));
                if (idx < 0) return ParseFail(out fields);
                rarity = idx;
            }
            else if (TryParseQuickNumericLine(line, out int numericKeyword, out int boundOp, out int numericValue))
            {
                int bound = Math.Clamp(numericValue, 0, QuickNumericLimit(numericKeyword));
                switch (numericKeyword)
                {
                    case 0: ApplyQuickBound(boundOp, bound, ref itemLevelMin, ref itemLevelMax); break;
                    case 1: ApplyQuickBound(boundOp, bound, ref qualityMin, ref qualityMax); break;
                    case 2: ApplyQuickBound(boundOp, bound, ref socketsMin, ref socketsMax); break;
                    case 3: ApplyQuickBound(boundOp, bound, ref linksMin, ref linksMax); break;
                    case 4: ApplyQuickBound(boundOp, bound, ref stackMin, ref stackMax); break;
                    case 5: ApplyQuickBound(boundOp, bound, ref mapTierMin, ref mapTierMax); break;
                    case 6: ApplyQuickBound(boundOp, bound, ref gemLevelMin, ref gemLevelMax); break;
                    case 7: ApplyQuickBound(boundOp, bound, ref areaLevelMin, ref areaLevelMax); break;
                    case 8: ApplyQuickBound(boundOp, bound, ref dropLevelMin, ref dropLevelMax); break;
                    case 9: ApplyQuickBound(boundOp, bound, ref widthMin, ref widthMax); break;
                    case 10: ApplyQuickBound(boundOp, bound, ref heightMin, ref heightMax); break;
                    case >= FirstExtraNumeric:
                    {
                        int extra = numericKeyword - FirstExtraNumeric;
                        if (extra >= QuickExtraNumericLabels.Length) return ParseFail(out fields);
                        ApplyQuickBound(boundOp, bound, ref extraMin[extra], ref extraMax[extra]);
                        break;
                    }
                    default: return ParseFail(out fields);
                }
            }
            else if (HasKeyword(line, "HasInfluence", out value))
            {
                if (!TryParseInfluence(value, out influenceMask)) return ParseFail(out fields);
            }
            else if (HasKeyword(line, "SocketGroup", out value))
            {
                string rawGroup = value.Trim();
                if (rawGroup.Length >= 2 && rawGroup[0] == '"' && rawGroup[^1] == '"')
                    rawGroup = rawGroup[1..^1];
                socketGroup = NormalizeSocketGroup(rawGroup);
                if (socketGroup.Length == 0) return ParseFail(out fields);
            }
            else if (HasKeyword(line, "Sockets", out value))
            {
                string rawColors = value.Trim();
                if (rawColors.StartsWith(">=", StringComparison.Ordinal))
                    rawColors = rawColors[2..].Trim();
                if (rawColors.Length >= 2 && rawColors[0] == '"' && rawColors[^1] == '"')
                    rawColors = rawColors[1..^1];
                socketColors = NormalizeSocketGroup(rawColors);
                if (socketColors.Length == 0) return ParseFail(out fields);
            }
            else if (TryParseQuickSpecialState(line, out int specialBit))
            {
                specialMask |= 1 << specialBit;
            }
            else if (line.Equals("Identified True", StringComparison.OrdinalIgnoreCase)) identified = 1;
            else if (line.Equals("Identified False", StringComparison.OrdinalIgnoreCase)) identified = 2;
            else if (line.Equals("Mirrored True", StringComparison.OrdinalIgnoreCase)) mirrored = true;
            else if (line.Equals("FracturedItem True", StringComparison.OrdinalIgnoreCase)) fractured = true;
            else if (line.Equals("SynthesisedItem True", StringComparison.OrdinalIgnoreCase)) synthesised = true;
            else if (line.Equals("AnyEnchantment True", StringComparison.OrdinalIgnoreCase)) enchanted = true;
            else if (line.Equals("Corrupted True", StringComparison.OrdinalIgnoreCase)) corrupted = true;
            else if (HasKeyword(line, "HasExplicitMod", out value))
            {
                if (!TryParseQuickExplicitModValue(value, out int minCount, out string[] names))
                    return ParseFail(out fields);
                (modNameLines ??= []).Add((minCount, names));
            }
            else if (HasKeyword(line, "SetFontSize", out value))
            {
                if (!int.TryParse(value, out int fs) || fs < 1 || fs > 64)
                    return ParseFail(out fields);
                style.FontSizeOn = true;
                style.FontSize = fs;
            }
            else if (HasKeyword(line, "SetTextColor", out value))
            {
                if (!TryParseColor(value, out int r, out int g, out int b, out int a))
                    return ParseFail(out fields);
                style.TextColorOn = true;
                style.TextR = r; style.TextG = g; style.TextB = b; style.TextA = a;
            }
            else if (HasKeyword(line, "SetBorderColor", out value))
            {
                if (!TryParseColor(value, out int r, out int g, out int b, out int a))
                    return ParseFail(out fields);
                style.BorderColorOn = true;
                style.BorderR = r; style.BorderG = g; style.BorderB = b; style.BorderA = a;
            }
            else if (HasKeyword(line, "SetBackgroundColor", out value))
            {
                if (!TryParseColor(value, out int r, out int g, out int b, out int a))
                    return ParseFail(out fields);
                style.BackgroundColorOn = true;
                style.BackgroundR = r; style.BackgroundG = g; style.BackgroundB = b;
                style.BackgroundA = a;
            }
            else if (HasKeyword(line, "MinimapIcon", out value))
            {
                string[] parts = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 3 || !int.TryParse(parts[0], out int size) || size < 0 || size > 2)
                    return ParseFail(out fields);
                int color = Array.FindIndex(StyleColors,
                    c => string.Equals(c, parts[1], StringComparison.OrdinalIgnoreCase));
                int shape = Array.FindIndex(StyleShapes,
                    s => string.Equals(s, parts[2], StringComparison.OrdinalIgnoreCase));
                if (color < 0 || shape < 0) return ParseFail(out fields);
                style.MinimapOn = true;
                style.MinimapSize = size;
                style.MinimapColor = color;
                style.MinimapShape = shape;
            }
            else if (HasKeyword(line, "PlayEffect", out value))
            {
                string[] parts = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                bool temp = parts.Length == 2 && parts[1].Equals("Temp", StringComparison.OrdinalIgnoreCase);
                if (parts.Length != 1 && !temp) return ParseFail(out fields);
                int color = Array.FindIndex(StyleColors,
                    c => string.Equals(c, parts[0], StringComparison.OrdinalIgnoreCase));
                if (color < 0) return ParseFail(out fields);
                style.EffectOn = true;
                style.EffectColor = color;
                style.EffectTemp = temp;
            }
            else if (HasKeyword(line, "PlayAlertSound", out value))
            {
                if (!TryParseInts(value, out int[] sound) || (sound.Length != 1 && sound.Length != 2))
                    return ParseFail(out fields);
                int id = sound[0];
                int volume = sound.Length == 2 ? sound[1] : 300;
                if (id < 1 || id > 32 || volume < 0 || volume > 300) return ParseFail(out fields);
                style.SoundOn = true;
                style.SoundId = id;
                style.SoundVolume = volume;
            }
            else return ParseFail(out fields);
        }
        if (!action || (classMask == 0 && baseName.Length == 0))
            return ParseFail(out fields);
        if (classMask == 0 && baseName.Length > 0)
        {
            foreach (string part in baseName.Split(','))
            {
                string name = part.Trim();
                if (name.Length > 0) classMask |= ExplicitBaseTable.Instance.ClassMaskFor(name);
            }
        }
        if (baseName.Length > 0)
        {
            var baseList = new List<string>();
            foreach (string part in baseName.Split(','))
            {
                string name = part.Trim();
                if (name.Length > 0) baseList.Add(name);
            }
            if (GemTypeTable.Instance.TryDetect(ref baseList, out string detectedGemType))
            {
                gemType = detectedGemType;
                baseName = string.Join(", ", baseList);
            }
        }
        QuickModCondition[]? parsedMods = null;
        if (modNameLines is { Count: > 0 })
        {
            if (classMask == 0 || modNameLines.Count > MaxQuickMods)
                return ParseFail(out fields);
            var list = new List<QuickModCondition>(modNameLines.Count);
            foreach ((int minCount, string[] names) in modNameLines)
            {
                if (minCount < 1 || minCount > MaxQuickModMinCount)
                    return ParseFail(out fields);
                if (ExplicitModTable.Instance.TryMatch(classMask, names, out int modGroup, out int modTier))
                {
                    list.Add(new QuickModCondition(modGroup, modTier, minCount));
                }
                else if (minCount == 1
                    && ExplicitModTable.Instance.TryMatchClause(classMask, names, out var clause)
                    && clause.Count > 1)
                {
                    for (int k = 0; k < clause.Count; k++)
                        list.Add(new QuickModCondition(clause[k].Group, clause[k].Tier, 1, k > 0));
                }
                else
                {
                    return ParseFail(out fields);
                }
                if (list.Count > MaxQuickMods) return ParseFail(out fields);
            }
            parsedMods = [.. list];
        }
        fields = new QuickRuleFields(hide, classMask, rarity, baseName, gemType,
            itemLevelMin, itemLevelMax, qualityMin, qualityMax,
            socketsMin, socketsMax, linksMin, linksMax, stackMin, stackMax, corrupted,
            identified, mirrored, fractured, synthesised, enchanted,
            influenceMask, socketGroup, socketColors, specialMask,
            mapTierMin, mapTierMax, gemLevelMin, gemLevelMax,
            areaLevelMin, areaLevelMax, dropLevelMin, dropLevelMax,
            widthMin, widthMax, heightMin, heightMax,
            extraMin, extraMax, parsedMods, style);
        return true;
    }

    void ApplyQuickRuleFields(QuickRuleFields fields)
    {
        _quickHide = fields.Hide;
        _quickClassMask = fields.ClassMask;
        _quickRarityIndex = fields.RarityIndex;
        _quickBase = ExplicitBaseTable.Instance.DisplayList(fields.Base ?? "");
        _quickGemType = GemTypeTable.Instance.NormalizeKey(fields.GemType);
        _quickItemLevelMin = fields.ItemLevelMin;
        _quickItemLevelMax = fields.ItemLevelMax;
        _quickQualityMin = fields.QualityMin;
        _quickQualityMax = fields.QualityMax;
        _quickSocketsMin = fields.SocketsMin;
        _quickSocketsMax = fields.SocketsMax;
        _quickLinksMin = fields.LinksMin;
        _quickLinksMax = fields.LinksMax;
        _quickStackMin = fields.StackMin;
        _quickStackMax = fields.StackMax;
        _quickCorrupted = fields.Corrupted;
        _quickIdentified = fields.Identified;
        _quickMirrored = fields.Mirrored;
        _quickFractured = fields.Fractured;
        _quickSynthesised = fields.Synthesised;
        _quickEnchanted = fields.Enchanted;
        _quickInfluenceMask = fields.InfluenceMask;
        _quickSocketGroup = fields.SocketGroup ?? "";
        _quickSocketColors = fields.SocketColors ?? "";
        _quickSpecialMask = fields.SpecialMask;
        Array.Clear(_quickExtraMin);
        Array.Clear(_quickExtraMax);
        if (fields.ExtraMin is not null)
            Array.Copy(fields.ExtraMin, _quickExtraMin, Math.Min(fields.ExtraMin.Length, _quickExtraMin.Length));
        if (fields.ExtraMax is not null)
            Array.Copy(fields.ExtraMax, _quickExtraMax, Math.Min(fields.ExtraMax.Length, _quickExtraMax.Length));
        _quickMapTierMin = fields.MapTierMin;
        _quickMapTierMax = fields.MapTierMax;
        _quickGemLevelMin = fields.GemLevelMin;
        _quickGemLevelMax = fields.GemLevelMax;
        // _quickGemType was applied together with Base so parsing can strip detected gem names.
        _quickAreaLevelMin = fields.AreaLevelMin;
        _quickAreaLevelMax = fields.AreaLevelMax;
        _quickDropLevelMin = fields.DropLevelMin;
        _quickDropLevelMax = fields.DropLevelMax;
        _quickWidthMin = fields.WidthMin;
        _quickWidthMax = fields.WidthMax;
        _quickHeightMin = fields.HeightMin;
        _quickHeightMax = fields.HeightMax;
        _quickMods.Clear();
        if (fields.Mods is not null) _quickMods.AddRange(fields.Mods);
        _quickStyle = fields.Style;
    }

    static void AppendRuleCondition(StringBuilder sb, string condition)
    {
        if (condition.Length == 0) return;
        sb.Append('\n');
        sb.Append("    ").Append(condition);
    }

    bool QuickNeedsScopedBase() => _quickMods.Any(c => ExplicitModTable.RequiresBase(c.Group));

    bool QuickNeedsScopedCondition() =>
        _quickMods.Any(c => ExplicitModTable.RequiresScopedCondition(c.Group));

    string[]? QuickRequiredBases(out bool conflict)
    {
        conflict = false;
        string[]? result = null;
        foreach (QuickModCondition condition in _quickMods)
        {
            string[]? bases = ExplicitModTable.RequiredBasesFor(condition.Group);
            if (bases is null) continue;
            if (result is null)
            {
                result = bases;
                continue;
            }
            if (!result.SequenceEqual(bases, StringComparer.OrdinalIgnoreCase))
                conflict = true;
        }
        return result;
    }

    int QuickRequiredInfluenceMask()
    {
        int mask = 0;
        foreach (QuickModCondition condition in _quickMods)
            mask |= ExplicitModTable.RequiredInfluenceMaskFor(condition.Group);
        return mask;
    }

    ulong QuickEffectiveClassMask()
    {
        if (_quickClassMask != 0) return _quickClassMask;
        ulong mask = 0;
        foreach (string name in QuickBaseNames())
            mask |= ExplicitBaseTable.Instance.ClassMaskFor(name);
        string[]? requiredBases = QuickRequiredBases(out _);
        if (requiredBases is not null)
            foreach (string name in requiredBases)
                mask |= ExplicitBaseTable.Instance.ClassMaskFor(name);
        return mask;
    }

    static string QuickBaseTypeCondition(IEnumerable<string> baseNames) =>
        string.Join(" ", baseNames.Select(b => "\"" + b + "\""));

    string QuickTargetCondition()
    {
        var baseNames = QuickBaseNames();
        if (_quickGemType.Length > 0)
        {
            string[] gemNames = GemTypeTable.Instance.NamesFor(_quickGemType);
            if (gemNames.Length > 0)
            {
                var seen = new HashSet<string>(baseNames, StringComparer.OrdinalIgnoreCase);
                foreach (string gemName in gemNames)
                    if (seen.Add(gemName)) baseNames.Add(gemName);
            }
        }
        string[]? requiredBases = QuickRequiredBases(out bool baseConflict);
        if (!baseConflict && requiredBases is not null)
        {
            var scoped = baseNames.Count > 0 ? baseNames : [.. requiredBases];
            return "BaseType " + QuickBaseTypeCondition(scoped);
        }
        if (baseNames.Count > 0)
            return "BaseType " + QuickBaseTypeCondition(baseNames);
        return QuickClassCondition(_quickClassMask);
    }

    string QuickInfluenceConditionForBuild()
    {
        int required = QuickRequiredInfluenceMask();
        int mask = _quickInfluenceMask;
        if (required != 0 && mask == 0) mask = required;
        return QuickInfluenceCondition(mask);
    }

    static int QuickModTier(QuickModCondition condition) =>
        condition.Tier <= 0 ? ExplicitModTable.MaxTier
            : Math.Clamp(condition.Tier, 1, ExplicitModTable.MaxTier);

    static int QuickModMinCount(QuickModCondition condition) =>
        Math.Clamp(condition.MinCount, 1, MaxQuickModMinCount);

    bool QuickModClauseHasOr(int index)
    {
        if (index < 0 || index >= _quickMods.Count) return false;
        if (index + 1 < _quickMods.Count && _quickMods[index + 1].OrPrevious) return true;
        return index > 0 && _quickMods[index].OrPrevious;
    }

    IEnumerable<string> ExplicitModConditions()
    {
        ulong classMask = QuickEffectiveClassMask();
        if (classMask == 0) yield break;
        int i = 0;
        while (i < _quickMods.Count)
        {
            int start = i;
            i++;
            while (i < _quickMods.Count && _quickMods[i].OrPrevious) i++;
            if (i - start == 1)
            {
                QuickModCondition condition = _quickMods[start];
                yield return ExplicitModTable.Instance.BuildCondition(classMask, condition.Group,
                    QuickModTier(condition), QuickModMinCount(condition));
                continue;
            }
            var names = new SortedSet<string>(StringComparer.Ordinal);
            for (int k = start; k < i; k++)
            {
                QuickModCondition condition = _quickMods[k];
                foreach (string name in ExplicitModTable.Instance.NamesFor(classMask,
                             condition.Group, QuickModTier(condition)))
                    names.Add(name);
            }
            yield return ExplicitModTable.BuildNamesCondition(names, 1);
        }
    }

    static bool BadQuickRange(int min, int max) => min > 0 && max > 0 && min > max;

    static string? QuickRangeErrorFor(string label, int min, int max) =>
        BadQuickRange(min, max)
            ? Loc.T("{0}: minimum is greater than maximum.", Loc.T(label))
            : null;

    string? QuickRangeError()
    {
        return QuickRangeErrorFor("Item level", _quickItemLevelMin, _quickItemLevelMax)
            ?? QuickRangeErrorFor("Quality", _quickQualityMin, _quickQualityMax)
            ?? QuickRangeErrorFor("Sockets", _quickSocketsMin, _quickSocketsMax)
            ?? QuickRangeErrorFor("Linked sockets", _quickLinksMin, _quickLinksMax)
            ?? QuickRangeErrorFor("Stack size", _quickStackMin, _quickStackMax)
            ?? QuickRangeErrorFor("Map tier", _quickMapTierMin, _quickMapTierMax)
            ?? QuickRangeErrorFor("Gem level", _quickGemLevelMin, _quickGemLevelMax)
            ?? QuickRangeErrorFor("Area level", _quickAreaLevelMin, _quickAreaLevelMax)
            ?? QuickRangeErrorFor("Drop level", _quickDropLevelMin, _quickDropLevelMax)
            ?? QuickRangeErrorFor("Width", _quickWidthMin, _quickWidthMax)
            ?? QuickRangeErrorFor("Height", _quickHeightMin, _quickHeightMax)
            ?? QuickExtraRangeError();
    }

    string? QuickExtraRangeError()
    {
        for (int i = 0; i < QuickExtraNumericLabels.Length; i++)
            if (QuickRangeErrorFor(QuickExtraNumericLabels[i], _quickExtraMin[i], _quickExtraMax[i]) is { } error)
                return error;
        return null;
    }

    static void AppendQuickRange(StringBuilder sb, string keyword, int min, int max)
    {
        if (min > 0) AppendRuleCondition(sb, keyword + " >= " + QuickNum(min));
        if (max > 0) AppendRuleCondition(sb, keyword + " <= " + QuickNum(max));
    }

    static string QuickRangePreview(string label, int min, int max)
    {
        if (min > 0 && max > 0)
        {
            if (min == max) return label + " = " + QuickNum(min);
            return label + " " + QuickNum(min) + "-" + QuickNum(max);
        }
        if (min > 0) return label + " >= " + QuickNum(min);
        if (max > 0) return label + " <= " + QuickNum(max);
        return "";
    }

    static void AddPreviewRange(List<string> parts, string label, int min, int max)
    {
        string text = QuickRangePreview(label, min, max);
        if (text.Length > 0) parts.Add(text);
    }

    string? QuickRuleInputError()
    {
        if (QuickTargetCondition().Length == 0)
            return Loc.T("Pick a class or type a base name first.");
        if (_quickGemType.Length > 0 && GemTypeTable.Instance.NamesFor(_quickGemType).Length == 0)
            return Loc.T("Pick a valid gem type.");
        var baseNames = QuickBaseNames();
        string[]? requiredBases = QuickRequiredBases(out bool baseConflict);
        if (baseConflict)
            return Loc.T("Base-scoped mod groups require the same base type.");
        if (requiredBases is not null && baseNames.Count > 0)
        {
            foreach (string baseName in baseNames)
                if (!requiredBases.Contains(baseName, StringComparer.OrdinalIgnoreCase))
                    return Loc.T("Selected mod groups only roll on: {0}.", string.Join(", ", requiredBases));
        }
        int requiredInfluence = QuickRequiredInfluenceMask();
        if (requiredInfluence != 0 && _quickInfluenceMask != 0
            && (_quickInfluenceMask == QuickInfluenceNoneBit
                || (_quickInfluenceMask & requiredInfluence) == 0))
            return Loc.T("Selected mod groups require influence: {0}.",
                Loc.T(QuickInfluenceCondition(requiredInfluence)["HasInfluence ".Length..]));
        if (QuickRangeError() is { } rangeError) return rangeError;
        if (_quickSocketsMax > 0 && _quickLinksMin > _quickSocketsMax)
            return Loc.T("Linked sockets minimum is greater than Sockets maximum.");
        string socketGroup = NormalizeSocketGroup(_quickSocketGroup);
        if (socketGroup.Length > 0 && _quickLinksMax > 0 && socketGroup.Length > _quickLinksMax)
            return Loc.T("SocketGroup needs {0} linked sockets but LinkedSockets maximum is {1}.",
                socketGroup.Length, _quickLinksMax);
        if (socketGroup.Length > 0 && _quickSocketsMax > 0 && socketGroup.Length > _quickSocketsMax)
            return Loc.T("SocketGroup needs {0} sockets but Sockets maximum is {1}.",
                socketGroup.Length, _quickSocketsMax);
        string socketColors = NormalizeSocketGroup(_quickSocketColors);
        if (socketColors.Length > 0 && _quickSocketsMax > 0 && socketColors.Length > _quickSocketsMax)
            return Loc.T("Socket colors need {0} sockets but Sockets maximum is {1}.",
                socketColors.Length, _quickSocketsMax);
        if (_quickMods.Count > 0 && ExplicitModConditions().Any(condition => condition.Length == 0))
            return Loc.T("Pick an item class supported by the explicit mod filter.");
        for (int i = 0; i < _quickMods.Count; i++)
        {
            if (!QuickModClauseHasOr(i)) continue;
            if (QuickModMinCount(_quickMods[i]) <= 1) continue;
            return Loc.T("OR requires count 1 (any) on combined mods.");
        }
        foreach (QuickModCondition condition in _quickMods)
        {
            int minCount = QuickModMinCount(condition);
            if (minCount <= 1) continue;
            int maxTier = condition.Tier <= 0 ? ExplicitModTable.MaxTier : condition.Tier;
            int names = ExplicitModTable.Instance.NamesFor(QuickEffectiveClassMask(), condition.Group, maxTier).Length;
            if (names < minCount)
            {
                int labelIndex = Math.Clamp(condition.Group, 0, ExplicitModTable.MaxGroup);
                return Loc.T("Not enough mod names for {0}: need {1}+, found {2}.",
                    Loc.GroupLabel(labelIndex), minCount, names);
            }
        }
        return null;
    }

    string BuildQuickRuleText(string rarityCondition)
    {
        var sb = new StringBuilder();
        sb.Append(_quickHide ? "Hide" : "Show");
        AppendRuleCondition(sb, QuickTargetCondition());
        AppendRuleCondition(sb, rarityCondition);
        AppendQuickRange(sb, "ItemLevel", _quickItemLevelMin, _quickItemLevelMax);
        AppendQuickRange(sb, "Quality", _quickQualityMin, _quickQualityMax);
        AppendQuickRange(sb, "Sockets", _quickSocketsMin, _quickSocketsMax);
        AppendQuickRange(sb, "LinkedSockets", _quickLinksMin, _quickLinksMax);
        AppendQuickRange(sb, "StackSize", _quickStackMin, _quickStackMax);
        if (_quickCorrupted)
            AppendRuleCondition(sb, "Corrupted True");
        if (_quickIdentified == 1)
            AppendRuleCondition(sb, "Identified True");
        else if (_quickIdentified == 2)
            AppendRuleCondition(sb, "Identified False");
        if (_quickMirrored)
            AppendRuleCondition(sb, "Mirrored True");
        if (_quickFractured)
            AppendRuleCondition(sb, "FracturedItem True");
        if (_quickSynthesised)
            AppendRuleCondition(sb, "SynthesisedItem True");
        if (_quickEnchanted)
            AppendRuleCondition(sb, "AnyEnchantment True");
        for (int i = 0; i < QuickSpecialStates.Length; i++)
            if ((_quickSpecialMask & (1 << i)) != 0)
                AppendRuleCondition(sb, QuickSpecialStates[i].Keyword + " True");
        AppendRuleCondition(sb, QuickInfluenceConditionForBuild());
        string socketGroup = NormalizeSocketGroup(_quickSocketGroup);
        if (socketGroup.Length > 0)
            AppendRuleCondition(sb, "SocketGroup \"" + socketGroup + "\"");
        string socketColors = NormalizeSocketGroup(_quickSocketColors);
        if (socketColors.Length > 0)
            AppendRuleCondition(sb, "Sockets >= " + socketColors);
        AppendQuickRange(sb, "MapTier", _quickMapTierMin, _quickMapTierMax);
        AppendQuickRange(sb, "GemLevel", _quickGemLevelMin, _quickGemLevelMax);
        AppendQuickRange(sb, "AreaLevel", _quickAreaLevelMin, _quickAreaLevelMax);
        AppendQuickRange(sb, "DropLevel", _quickDropLevelMin, _quickDropLevelMax);
        AppendQuickRange(sb, "Width", _quickWidthMin, _quickWidthMax);
        AppendQuickRange(sb, "Height", _quickHeightMin, _quickHeightMax);
        for (int i = 0; i < QuickExtraNumericLabels.Length; i++)
            AppendQuickRange(sb, QuickNumericKeywords[FirstExtraNumeric + i],
                _quickExtraMin[i], _quickExtraMax[i]);
        foreach (string condition in ExplicitModConditions())
            AppendRuleCondition(sb, condition);
        if (!_quickHide)
        {
            QuickStyle st = _quickStyle;
            if (st.FontSizeOn)
                AppendRuleCondition(sb, "SetFontSize " + QuickNum(Math.Clamp(st.FontSize, 1, 64)));
            if (st.TextColorOn)
                AppendColorCondition(sb, "SetTextColor",
                    st.TextR, st.TextG, st.TextB, st.TextA);
            if (st.BorderColorOn)
                AppendColorCondition(sb, "SetBorderColor",
                    st.BorderR, st.BorderG, st.BorderB, st.BorderA);
            if (st.BackgroundColorOn)
                AppendColorCondition(sb, "SetBackgroundColor",
                    st.BackgroundR, st.BackgroundG, st.BackgroundB, st.BackgroundA);
            if (st.MinimapOn)
            {
                int color = Math.Clamp(st.MinimapColor, 0, StyleColors.Length - 1);
                int shape = Math.Clamp(st.MinimapShape, 0, StyleShapes.Length - 1);
                int size = Math.Clamp(st.MinimapSize, 0, 2);
                AppendRuleCondition(sb,
                    $"MinimapIcon {size} {StyleColors[color]} {StyleShapes[shape]}");
            }
            if (st.EffectOn)
            {
                int color = Math.Clamp(st.EffectColor, 0, StyleColors.Length - 1);
                AppendRuleCondition(sb, "PlayEffect " + StyleColors[color] + (st.EffectTemp ? " Temp" : ""));
            }
            if (st.SoundOn)
            {
                int id = Math.Clamp(st.SoundId, 1, 32);
                int volume = Math.Clamp(st.SoundVolume, 0, 300);
                AppendRuleCondition(sb, $"PlayAlertSound {id} {volume}");
            }
        }
        return sb.ToString();
    }

    static int ColorPart(int value) => Math.Clamp(value, 0, 255);

    static void AppendColorCondition(StringBuilder sb, string keyword,
        int r, int g, int b, int a)
    {
        AppendRuleCondition(sb, $"{keyword} {ColorPart(r)} {ColorPart(g)} {ColorPart(b)} {ColorPart(a)}");
    }

    static int ColorByte(float value) => (int)MathF.Round(Math.Clamp(value, 0f, 1f) * 255f);

    string QuickRulePreviewText(string rarityCondition)
    {
        var parts = new List<string> { _quickHide ? "Hide" : "Show" };
        string target = QuickTargetCondition();
        bool hasGemType = _quickGemType.Length > 0
            && GemTypeTable.Instance.NamesFor(_quickGemType).Length > 0;
        if (hasGemType)
        {
            string gemLabel = Loc.T(GemTypeTable.Instance.Label(_quickGemType));
            parts.Add(Loc.T("Gem type: {0}", gemLabel));
            if (QuickBaseNames().Count > 0) parts.Add(target);
        }
        else if (target.Length > 0)
        {
            parts.Add(target);
        }
        if (rarityCondition.Length > 0) parts.Add(rarityCondition);
        AddPreviewRange(parts, "ItemLevel", _quickItemLevelMin, _quickItemLevelMax);
        AddPreviewRange(parts, "Quality", _quickQualityMin, _quickQualityMax);
        AddPreviewRange(parts, "Sockets", _quickSocketsMin, _quickSocketsMax);
        AddPreviewRange(parts, "LinkedSockets", _quickLinksMin, _quickLinksMax);
        AddPreviewRange(parts, "StackSize", _quickStackMin, _quickStackMax);
        if (_quickCorrupted) parts.Add("Corrupted True");
        if (_quickIdentified == 1) parts.Add("Identified");
        else if (_quickIdentified == 2) parts.Add("Unidentified");
        if (_quickMirrored) parts.Add("Mirrored");
        if (_quickFractured) parts.Add("Fractured");
        if (_quickSynthesised) parts.Add("Synthesised");
        if (_quickEnchanted) parts.Add("Enchanted");
        for (int i = 0; i < QuickSpecialStates.Length; i++)
            if ((_quickSpecialMask & (1 << i)) != 0) parts.Add(QuickSpecialStates[i].Label);
        string influence = QuickInfluenceConditionForBuild();
        if (influence.Length > 0) parts.Add(influence);
        string socketGroup = NormalizeSocketGroup(_quickSocketGroup);
        if (socketGroup.Length > 0) parts.Add("SocketGroup \"" + socketGroup + "\"");
        string socketColors = NormalizeSocketGroup(_quickSocketColors);
        if (socketColors.Length > 0) parts.Add("Sockets contain " + socketColors);
        AddPreviewRange(parts, "MapTier", _quickMapTierMin, _quickMapTierMax);
        AddPreviewRange(parts, "GemLevel", _quickGemLevelMin, _quickGemLevelMax);
        AddPreviewRange(parts, "AreaLevel", _quickAreaLevelMin, _quickAreaLevelMax);
        AddPreviewRange(parts, "DropLevel", _quickDropLevelMin, _quickDropLevelMax);
        AddPreviewRange(parts, "Width", _quickWidthMin, _quickWidthMax);
        AddPreviewRange(parts, "Height", _quickHeightMin, _quickHeightMax);
        for (int i = 0; i < QuickExtraNumericLabels.Length; i++)
            AddPreviewRange(parts, QuickExtraNumericLabels[i], _quickExtraMin[i], _quickExtraMax[i]);
        if (_quickMods.Count > 0)
        {
            var modParts = new List<string>();
            int m = 0;
            while (m < _quickMods.Count)
            {
                int start = m;
                m++;
                while (m < _quickMods.Count && _quickMods[m].OrPrevious) m++;
                var clause = new List<string>();
                for (int k = start; k < m; k++)
                {
                    QuickModCondition condition = _quickMods[k];
                    int labelIndex = Math.Clamp(condition.Group, 0, ExplicitModTable.MaxGroup);
                    string tierText = condition.Tier <= 0
                        ? "any tier"
                        : (condition.Tier == 1 ? "T1" : $"T1-T{condition.Tier}");
                    int minCount = QuickModMinCount(condition);
                    string suffix = minCount > 1 ? $" (need {minCount}+)" : "";
                    clause.Add($"{ExplicitModTable.GroupLabels[labelIndex]} {tierText}{suffix}");
                }
                modParts.Add(string.Join($" {Loc.T("OR")} ", clause));
            }
            parts.Add("ExplicitMod: " + string.Join($" {Loc.T("AND")} ", modParts));
        }
        if (!_quickHide && _quickStyle.HasAny)
        {
            var styleParts = new List<string>();
            QuickStyle st = _quickStyle;
            if (st.FontSizeOn) styleParts.Add($"font {st.FontSize}");
            if (st.TextColorOn) styleParts.Add($"text {st.TextR}/{st.TextG}/{st.TextB}");
            if (st.BorderColorOn) styleParts.Add($"border {st.BorderR}/{st.BorderG}/{st.BorderB}");
            if (st.BackgroundColorOn) styleParts.Add($"bg {st.BackgroundR}/{st.BackgroundG}/{st.BackgroundB}");
            if (st.MinimapOn) styleParts.Add("minimap");
            if (st.EffectOn) styleParts.Add("effect");
            if (st.SoundOn) styleParts.Add($"sound {st.SoundId}");
            parts.Add("Style: " + string.Join(", ", styleParts));
        }
        return string.Join("  |  ", parts);
    }

    void DrawQuickRuleFields(IOverlayDraw ui, string key, float s)
    {
        bool itemSet = _quickItemLevelMin > 0 || _quickItemLevelMax > 0
            || _quickQualityMin > 0 || _quickQualityMax > 0 || _quickStackMin > 0 || _quickStackMax > 0
            || _quickMapTierMin > 0 || _quickMapTierMax > 0
            || _quickGemLevelMin > 0 || _quickGemLevelMax > 0 || _quickGemType.Length > 0
            || _quickAreaLevelMin > 0 || _quickAreaLevelMax > 0
            || _quickDropLevelMin > 0 || _quickDropLevelMax > 0
            || _quickWidthMin > 0 || _quickWidthMax > 0
            || _quickHeightMin > 0 || _quickHeightMax > 0;
        bool socketsSet = _quickSocketsMin > 0 || _quickSocketsMax > 0
            || _quickLinksMin > 0 || _quickLinksMax > 0 || _quickSocketGroup.Length > 0
            || _quickSocketColors.Length > 0;
        bool statesSet = _quickCorrupted || _quickIdentified != 0 || _quickMirrored
            || _quickFractured || _quickSynthesised || _quickEnchanted || _quickSpecialMask != 0;
        string[] tabs =
        [
            Loc.T("Type"),
            _quickMods.Count > 0 ? Loc.T("Mods ({0})", _quickMods.Count) : Loc.T("Mods"),
            itemSet ? Loc.T("Item *") : Loc.T("Item"),
            socketsSet ? Loc.T("Sockets *") : Loc.T("Sockets"),
            statesSet ? Loc.T("State *") : Loc.T("State"),
            _quickStyle.HasAny ? Loc.T("Style *") : Loc.T("Style"),
        ];
        for (int i = 0; i < tabs.Length; i++)
        {
            if (i > 0) ui.SameLine(0f, 4f * s);
            if (PoeSmallButton(ui, tabs[i], key + $"tab{i}",
                    _quickTab == i ? PoeButtonKind.Primary : PoeButtonKind.Neutral))
                _quickTab = i;
        }
        switch (_quickTab)
        {
            case 0: DrawQuickTypeFields(ui, key, s); break;
            case 1: DrawQuickModFields(ui, key, s); break;
            case 2: DrawQuickItemFields(ui, s); break;
            case 3: DrawQuickSocketsFields(ui, key, s); break;
            case 4: DrawQuickStateFields(ui, key, s); break;
            default: DrawQuickStyleFields(ui, key, s); break;
        }
        string rarityCondition = CurrentQuickRarityCondition();
        string preview = QuickRulePreviewText(rarityCondition);
        ui.TextColored(PoeText, TruncateDisplay(preview, 120));
        DrawHoverRuleTest(ui, BuildQuickRuleText(rarityCondition));
    }

    void DrawQuickTypeFields(IOverlayDraw ui, string key, float s)
    {
        if (PoeButton(ui, Loc.T("HIDE"), key + "hide", 74f * s, 26f * s,
                _quickHide ? PoeButtonKind.Primary : PoeButtonKind.Neutral))
            _quickHide = true;
        ui.SameLine(0f, 6f * s);
        if (PoeButton(ui, Loc.T("SHOW"), key + "show", 74f * s, 26f * s,
                _quickHide ? PoeButtonKind.Neutral : PoeButtonKind.Primary))
            _quickHide = false;
        ui.SameLine(0f, 10f * s);
        ui.TextDisabled(_quickHide ? Loc.T("Hide matching items.") : Loc.T("Show matching items."));

        int rarityIndex = Math.Clamp(_quickRarityIndex, 0, QuickRarityLabels.Length - 1);
        ui.TextColored(PoeMuted, Loc.T("Class"));
        ui.SameLine(0f, 6f * s);
        if (PoeButton(ui, CurrentQuickClassLabel() + "  v", key + "class_pick",
                200f * s, 24f * s))
        {
            _classSearch = "";
            _classSearchFocus = true;
            ui.OpenPopup("class_picker");
        }
        ui.BeginPopup("class_picker");
        if (_classSearchFocus)
        {
            _classSearchFocus = false;
            ui.SetKeyboardFocusHere();
        }
        ui.SetNextItemWidth(240f * s);
        ui.InputText("##class_search", ref _classSearch, Loc.T("search class: helmet, ring..."), 40);
        ui.Separator();
        ui.BeginChild("##class_list", 250f * s, 190f * s, OverlayChildFlags.None,
            OverlayWindowFlags.NoNavInputs | OverlayWindowFlags.NoNavFocus);
        int shownClasses = 0;
        if (_classSearch.Trim().Length == 0)
        {
            shownClasses++;
            if (ui.Selectable(Loc.T(QuickClasses[0]), _quickClassMask == 0))
            {
                _quickClassMask = 0;
                ui.CloseCurrentPopup();
            }
        }
        for (int i = 1; i < QuickClasses.Length; i++)
        {
            if (!MatchesClass(i, _classSearch)) continue;
            shownClasses++;
            bool selected = (_quickClassMask & (1UL << i)) != 0;
            if (ui.Selectable(Loc.T(QuickClasses[i]), selected))
                _quickClassMask ^= 1UL << i;
        }
        if (shownClasses == 0) ui.TextDisabled(Loc.T("no matching classes"));
        ui.EndChild();
        ui.EndPopup();
        ui.SameLine(0f, 10f * s);
        ui.TextColored(PoeMuted, Loc.T("Rarity"));
        ui.SameLine(0f, 6f * s);
        ui.SetNextItemWidth(140f * s);
        ui.Combo("##quick_rarity", ref rarityIndex, Loc.LocalizeAll(QuickRarityLabels));
        _quickRarityIndex = rarityIndex;

        ui.TextColored(PoeMuted, Loc.T("Influence"));
        for (int i = 0; i < QuickInfluenceLabels.Length; i++)
        {
            ui.SameLine(0f, 4f * s);
            bool on = (_quickInfluenceMask & (1 << i)) != 0;
            if (!PoeToggle(ui, key + "infl" + i, Loc.T(QuickInfluenceLabels[i]), on)) continue;
            if (i == 6)
                _quickInfluenceMask = on ? 0 : QuickInfluenceNoneBit;
            else
            {
                int bit = 1 << i;
                int mask = _quickInfluenceMask & ~QuickInfluenceNoneBit;
                _quickInfluenceMask = on ? (mask & ~bit) : (mask | bit);
            }
        }

        ui.SetNextItemWidth(280f * s);
        ui.InputText("##quick_base", ref _quickBase,
            Loc.T("base(s), comma-separated: Astral Plate, Hubris Circlet"), 160);
        ui.SameLine(0f, 6f * s);
        if (PoeSmallButton(ui, Loc.T("Pick base"), key + "base_pick"))
        {
            _baseSearch = "";
            _baseSearchFocus = true;
            ui.OpenPopup("base_picker");
        }
        ui.BeginPopup("base_picker");
        if (_baseSearchFocus)
        {
            _baseSearchFocus = false;
            ui.SetKeyboardFocusHere();
        }
        ui.SetNextItemWidth(300f * s);
        ui.InputText("##base_search", ref _baseSearch, Loc.T("search base: plate, hubris..."), 60);
        List<string> chosenBases = QuickBaseNames();
        if (chosenBases.Count > 0)
        {
            ui.SameLine(0f, 6f * s);
            if (PoeSmallButton(ui, Loc.T("Clear selected ({0})", chosenBases.Count), key + "base_clear"))
            {
                chosenBases.Clear();
                _quickBase = "";
            }
        }
        ui.TextDisabled(Loc.T("Click bases to toggle; scoped by selected classes."));
        ui.Separator();
        ui.BeginChild("##base_list", 320f * s, 200f * s, OverlayChildFlags.None,
            OverlayWindowFlags.NoNavInputs | OverlayWindowFlags.NoNavFocus);
        string[] baseMatches = ExplicitBaseTable.Instance.Search(_quickClassMask, _baseSearch, 150,
            out int baseTotal, Loc.LocalizeAll(QuickClasses));
        if (baseTotal == 0) ui.TextDisabled(Loc.T("no matching bases"));
        if (_baseSearch.Trim().Length == 0 && _pickerPrefs is not null
            && _pickerPrefs.RecentBases.Count > 0)
        {
            int recentShown = 0;
            ui.PushId("base_recent");
            foreach (string recentRaw in _pickerPrefs.RecentBases)
            {
                string recentBase = ExplicitBaseTable.Instance.CanonicalName(recentRaw);
                ulong recentMask = ExplicitBaseTable.Instance.ClassMaskFor(recentBase);
                if (_quickClassMask != 0 && (recentMask & _quickClassMask) == 0) continue;
                if (recentShown == 0) ui.TextDisabled(Loc.T("Recent"));
                recentShown++;
                int chosen = chosenBases.FindIndex(n =>
                    string.Equals(n, recentBase, StringComparison.OrdinalIgnoreCase));
                ui.PushId(recentBase);
                if (ui.Selectable(ExplicitBaseTable.Instance.DisplayName(recentBase), chosen >= 0))
                    ToggleQuickBase(chosenBases, recentBase);
                ui.PopId();
            }
            ui.PopId();
            if (recentShown > 0)
            {
                ui.TextDisabled(Loc.T("All bases"));
                ui.Separator();
            }
        }
        ui.PushId("base_all");
        foreach (string baseMatch in baseMatches)
        {
            int chosen = chosenBases.FindIndex(n =>
                string.Equals(n, baseMatch, StringComparison.OrdinalIgnoreCase));
            ui.PushId(baseMatch);
            if (ui.Selectable(ExplicitBaseTable.Instance.DisplayName(baseMatch), chosen >= 0))
                ToggleQuickBase(chosenBases, baseMatch);
            ui.PopId();
        }
        ui.PopId();
        if (baseTotal > baseMatches.Length)
            ui.TextDisabled(Loc.T("showing {0} of {1}; type to narrow", baseMatches.Length, baseTotal));
        ui.EndChild();
        ui.EndPopup();
    }

    void DrawQuickRangeField(IOverlayDraw ui, string label, string key, ref int min, ref int max,
        int limit, float s)
    {
        ui.TextColored(PoeMuted, Loc.T(label));
        ui.SameLine(0f, 4f * s);
        int minValue = min;
        ui.SetNextItemWidth(42f * s);
        ui.InputInt("##" + key + "_min", ref minValue, 0);
        min = Math.Clamp(minValue, 0, limit);
        ui.SameLine(0f, 2f * s);
        ui.TextDisabled("-");
        ui.SameLine(0f, 2f * s);
        int maxValue = max;
        ui.SetNextItemWidth(42f * s);
        ui.InputInt("##" + key + "_max", ref maxValue, 0);
        max = Math.Clamp(maxValue, 0, limit);
    }

    void DrawQuickItemFields(IOverlayDraw ui, float s)
    {
        DrawQuickRangeField(ui, "Item lvl", "quick_ilevel",
            ref _quickItemLevelMin, ref _quickItemLevelMax, 100, s);
        ui.SameLine(0f, 10f * s);
        DrawQuickRangeField(ui, "Quality", "quick_quality",
            ref _quickQualityMin, ref _quickQualityMax, 100, s);
        ui.SameLine(0f, 10f * s);
        DrawQuickRangeField(ui, "Stack", "quick_stack",
            ref _quickStackMin, ref _quickStackMax, 999, s);

        DrawQuickRangeField(ui, "Map tier", "quick_map_tier",
            ref _quickMapTierMin, ref _quickMapTierMax, 60, s);
        ui.SameLine(0f, 10f * s);
        DrawQuickRangeField(ui, "Gem level", "quick_gem_level",
            ref _quickGemLevelMin, ref _quickGemLevelMax, 99, s);
        ui.SameLine(0f, 10f * s);
        DrawQuickRangeField(ui, "Area lvl", "quick_area_level",
            ref _quickAreaLevelMin, ref _quickAreaLevelMax, 100, s);

        ui.TextColored(PoeMuted, Loc.T("Gem type"));
        ui.SameLine(0f, 6f * s);
        IReadOnlyList<string> gemKeys = GemTypeTable.Instance.Keys;
        string[] gemLabels = new string[gemKeys.Count + 1];
        gemLabels[0] = Loc.T("All gems");
        int gemTypeIndex = 0;
        for (int i = 0; i < gemKeys.Count; i++)
        {
            gemLabels[i + 1] = Loc.T(GemTypeTable.Instance.Label(gemKeys[i]));
            if (string.Equals(gemKeys[i], _quickGemType, StringComparison.OrdinalIgnoreCase))
                gemTypeIndex = i + 1;
        }
        ui.SetNextItemWidth(200f * s);
        ui.Combo("##quick_gem_type", ref gemTypeIndex, gemLabels);
        _quickGemType = gemTypeIndex > 0 && gemTypeIndex <= gemKeys.Count
            ? gemKeys[gemTypeIndex - 1] : "";
        ui.SameLine(0f, 8f * s);
        ui.TextDisabled(Loc.T("Adds BaseType for the chosen gem category."));

        DrawQuickRangeField(ui, "Drop level", "quick_drop_level",
            ref _quickDropLevelMin, ref _quickDropLevelMax, 100, s);
        ui.SameLine(0f, 10f * s);
        DrawQuickRangeField(ui, "Width", "quick_width",
            ref _quickWidthMin, ref _quickWidthMax, 10, s);
        ui.SameLine(0f, 10f * s);
        DrawQuickRangeField(ui, "Height", "quick_height",
            ref _quickHeightMin, ref _quickHeightMax, 10, s);
        ui.TextDisabled(Loc.T("0 = any; ranges use min - max (e.g. Map tier 14 - 16)"));

        ui.Spacing();
        DrawQuickRangeField(ui, "Corr mods", "quick_corr_mods",
            ref _quickExtraMin[0], ref _quickExtraMax[0], QuickNumericLimit(11), s);
        ui.SameLine(0f, 8f * s);
        DrawQuickRangeField(ui, "Memory strands", "quick_memory_strands",
            ref _quickExtraMin[6], ref _quickExtraMax[6], QuickNumericLimit(17), s);
        ui.SameLine(0f, 8f * s);
        DrawQuickRangeField(ui, "Enchant passives", "quick_enchant_num",
            ref _quickExtraMin[7], ref _quickExtraMax[7], QuickNumericLimit(18), s);

        DrawQuickRangeField(ui, "Base armour", "quick_base_armour",
            ref _quickExtraMin[1], ref _quickExtraMax[1], QuickNumericLimit(12), s);
        ui.SameLine(0f, 8f * s);
        DrawQuickRangeField(ui, "Base evasion", "quick_base_evasion",
            ref _quickExtraMin[2], ref _quickExtraMax[2], QuickNumericLimit(13), s);
        ui.SameLine(0f, 8f * s);
        DrawQuickRangeField(ui, "Base ES", "quick_base_es",
            ref _quickExtraMin[3], ref _quickExtraMax[3], QuickNumericLimit(14), s);

        DrawQuickRangeField(ui, "Base ward", "quick_base_ward",
            ref _quickExtraMin[4], ref _quickExtraMax[4], QuickNumericLimit(15), s);
        ui.SameLine(0f, 8f * s);
        DrawQuickRangeField(ui, "Defence %", "quick_defence_pct",
            ref _quickExtraMin[5], ref _quickExtraMax[5], QuickNumericLimit(16), s);
        ui.SameLine(0f, 8f * s);
        DrawQuickRangeField(ui, "Exarch impl", "quick_exarch_impl",
            ref _quickExtraMin[8], ref _quickExtraMax[8], QuickNumericLimit(19), s);

        DrawQuickRangeField(ui, "Eater impl", "quick_eater_impl",
            ref _quickExtraMin[9], ref _quickExtraMax[9], QuickNumericLimit(20), s);
        ui.TextDisabled(Loc.T("Extra predicates use the same min - max bounds (0 = any)."));
    }

    void DrawQuickSocketsFields(IOverlayDraw ui, string key, float s)
    {
        DrawQuickRangeField(ui, "Sockets", "quick_sockets",
            ref _quickSocketsMin, ref _quickSocketsMax, 6, s);
        ui.SameLine(0f, 10f * s);
        DrawQuickRangeField(ui, "Links", "quick_links",
            ref _quickLinksMin, ref _quickLinksMax, 6, s);
        ui.SameLine(0f, 8f * s);
        ui.TextDisabled(Loc.T("0 = any"));

        ui.TextColored(PoeMuted, Loc.T("Linked group"));
        ui.SameLine(0f, 4f * s);
        string group = _quickSocketGroup;
        ui.SetNextItemWidth(84f * s);
        ui.InputText("##quick_socket_group", ref group, Loc.T("e.g. RGB"), 6);
        _quickSocketGroup = NormalizeSocketGroup(group);
        ui.SameLine(0f, 6f * s);
        ui.TextDisabled(Loc.T("R G B W A D"));
        foreach (char color in "RGBWAD")
        {
            ui.SameLine(0f, 2f * s);
            if (PoeSmallButton(ui, color.ToString(), key + "sock_" + color))
                _quickSocketGroup = AppendSocketColor(_quickSocketGroup, color);
        }
        ui.SameLine(0f, 2f * s);
        if (PoeSmallButton(ui, Loc.T("Back"), key + "sock_back"))
            _quickSocketGroup = RemoveLastSocketColor(_quickSocketGroup);
        ui.SameLine(0f, 2f * s);
        if (PoeSmallButton(ui, Loc.T("Clear"), key + "sock_clear"))
            _quickSocketGroup = "";
        ui.TextDisabled(Loc.T("Linked socket group; W = white, A = abyss, D = delve; max 6."));

        ui.TextColored(PoeMuted, Loc.T("Any sockets"));
        ui.SameLine(0f, 4f * s);
        string colors = _quickSocketColors;
        ui.SetNextItemWidth(84f * s);
        ui.InputText("##quick_socket_colors", ref colors, Loc.T("e.g. WWWW"), 6);
        _quickSocketColors = NormalizeSocketGroup(colors);
        ui.SameLine(0f, 6f * s);
        foreach (char color in "RGBWAD")
        {
            ui.SameLine(0f, 2f * s);
            if (PoeSmallButton(ui, color.ToString(), key + "anysock_" + color))
                _quickSocketColors = AppendSocketColor(_quickSocketColors, color);
        }
        ui.SameLine(0f, 2f * s);
        if (PoeSmallButton(ui, Loc.T("Back"), key + "anysock_back"))
            _quickSocketColors = RemoveLastSocketColor(_quickSocketColors);
        ui.SameLine(0f, 2f * s);
        if (PoeSmallButton(ui, Loc.T("Clear"), key + "anysock_clear"))
            _quickSocketColors = "";
        ui.TextWrapped(Loc.T("Sockets >= <colors> matches linked or unlinked sockets; "
            + "combine with exact Sockets count for white-only."), PoeMuted);
    }

    void DrawQuickStateFields(IOverlayDraw ui, string key, float s)
    {
        ui.TextColored(PoeMuted, Loc.T("Identified"));
        ui.SameLine(0f, 6f * s);
        int identified = Math.Clamp(_quickIdentified, 0, QuickIdentifiedLabels.Length - 1);
        ui.SetNextItemWidth(130f * s);
        ui.Combo("##quick_identified", ref identified, Loc.LocalizeAll(QuickIdentifiedLabels));
        _quickIdentified = identified;
        ui.SameLine(0f, 12f * s);
        if (PoeToggle(ui, key + "corrupted", Loc.T("Corrupted"), _quickCorrupted))
            _quickCorrupted = !_quickCorrupted;
        ui.SameLine(0f, 12f * s);
        if (PoeToggle(ui, key + "mirrored", Loc.T("Mirrored"), _quickMirrored))
            _quickMirrored = !_quickMirrored;

        if (PoeToggle(ui, key + "fractured", Loc.T("Fractured"), _quickFractured))
            _quickFractured = !_quickFractured;
        ui.SameLine(0f, 12f * s);
        if (PoeToggle(ui, key + "synthesised", Loc.T("Synthesised"), _quickSynthesised))
            _quickSynthesised = !_quickSynthesised;
        ui.SameLine(0f, 12f * s);
        if (PoeToggle(ui, key + "enchanted", Loc.T("Enchanted"), _quickEnchanted))
            _quickEnchanted = !_quickEnchanted;

        ui.Spacing();
        ui.TextColored(PoeMuted, Loc.T("Special states"));
        for (int i = 0; i < QuickSpecialStates.Length; i++)
        {
            if (i % 3 != 0) ui.SameLine(0f, 8f * s);
            bool on = (_quickSpecialMask & (1 << i)) != 0;
            if (PoeToggle(ui, key + "special" + i, Loc.T(QuickSpecialStates[i].Label), on))
                _quickSpecialMask ^= 1 << i;
        }
    }

    void RecordGroupRecent(int groupId)
    {
        if (_pickerPrefs is null) return;
        try { _pickerPrefs.RecordRecent(groupId); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _ctx?.Logger.Warn($"saving recent picker group failed: {e.Message}");
        }
    }

    void ToggleGroupFavorite(int groupId)
    {
        if (_pickerPrefs is null) return;
        try
        {
            bool added = _pickerPrefs.ToggleFavorite(groupId);
            Toast(added ? Loc.T("Added favourite mod group.") : Loc.T("Removed favourite mod group."), ToastSeverity.Info);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Toast(Loc.T("Saving picker preferences failed: {0}", e.Message), ToastSeverity.Warning);
        }
    }

    internal static bool ShowPickerGroup(bool onlyAvailable, int nameCount) =>
        !onlyAvailable || nameCount > 0;

    bool DrawModPickerRow(IOverlayDraw ui, int groupId, bool selected, int nameCount = -1)
    {
        string label = Loc.GroupLabel(groupId);
        if (nameCount >= 0) label += $" ({nameCount})";
        if (_pickerPrefs?.IsFavorite(groupId) == true) label = "* " + label;
        bool picked = ui.Selectable(label, selected);
        if (ui.IsItemClicked(OverlayMouseButton.Right)) ToggleGroupFavorite(groupId);
        if (ui.IsItemHovered(OverlayHoveredFlags.ForTooltip))
        {
            ui.BeginItemTooltip();
            ui.TextColored(PoeGold, Loc.GroupLabel(groupId));
            if (nameCount >= 0)
                ui.TextDisabled(Loc.T("{0} mod name(s) for the selected class/tier.", nameCount));
            string[]? requiredBases = ExplicitModTable.RequiredBasesFor(groupId);
            int requiredInfluence = ExplicitModTable.RequiredInfluenceMaskFor(groupId);
            if (requiredBases is not null)
            {
                ui.TextWrapped(Loc.T("Base-scoped group: only rolls on {0}; "
                    + "quick rules add BaseType automatically.", string.Join(", ", requiredBases)));
            }
            else if (requiredInfluence != 0)
            {
                ui.TextWrapped(Loc.T("Influence-scoped group: {0}; "
                    + "quick rules add HasInfluence automatically.",
                    Loc.T(QuickInfluenceCondition(requiredInfluence)["HasInfluence ".Length..])));
            }
            else
            {
                ui.TextWrapped(Loc.T("Names shared by different stats on the same item class are omitted "
                    + "from HasExplicitMod conditions. Right-click to add/remove favourite."));
            }
            ui.EndTooltip();
        }
        return picked;
    }

    void DrawQuickModFields(IOverlayDraw ui, string key, float s)
    {
        ulong classMask = QuickEffectiveClassMask();
        ui.TextColored(PoeMuted, Loc.T("Explicit mods"));
        ui.SameLine(0f, 8f * s);
        if (PoeSmallButton(ui, Loc.T("+ Add mod"), key + "addmod") && _quickMods.Count < MaxQuickMods)
            _quickMods.Add(new QuickModCondition(0, 2));
        if (_quickMods.Count == 0)
        {
            ui.SameLine(0f, 8f * s);
            ui.TextDisabled(Loc.T("no conditions; item must match every added mod"));
        }
        else
        {
            ui.TextDisabled(Loc.T("AND = all mods; OR = any of the linked mods (count 1)."));
        }
        for (int m = 0; m < _quickMods.Count; m++)
        {
            QuickModCondition condition = _quickMods[m];
            int group = Math.Clamp(condition.Group, 0, ExplicitModTable.MaxGroup);
            int tier = Math.Clamp(condition.Tier, 0, ExplicitModTable.MaxTier);
            int minCount = Math.Clamp(condition.MinCount, 1, MaxQuickModMinCount);
            bool orPrev = condition.OrPrevious;
            int maxTier = tier <= 0 ? ExplicitModTable.MaxTier : tier;
            int GroupCount(int candidate) => classMask == 0 ? -1
                : ExplicitModTable.Instance.NamesFor(classMask, candidate, maxTier).Length;
            bool GroupVisible(int candidate) =>
                ShowPickerGroup(_pickerAvailableOnly && classMask != 0, GroupCount(candidate));
            ui.PushId(m);
            if (m > 0)
            {
                if (PoeSmallButton(ui, orPrev ? Loc.T("OR") : Loc.T("AND"),
                        key + $"modop{m}",
                        orPrev ? PoeButtonKind.Primary : PoeButtonKind.Neutral))
                {
                    orPrev = !orPrev;
                    _quickMods[m] = new QuickModCondition(group, tier, minCount, orPrev);
                }
                ui.SameLine(0f, 4f * s);
            }
            if (PoeButton(ui, Loc.GroupLabel(group) + "  v",
                    key + $"modgroup{m}", 220f * s, 24f * s))
            {
                _modSearch = "";
                _modSearchFocus = true;
                ui.OpenPopup("mod_picker");
            }
            ui.BeginPopup("mod_picker");
            if (_modSearchFocus)
            {
                _modSearchFocus = false;
                ui.SetKeyboardFocusHere();
            }
            ui.SetNextItemWidth(240f * s);
            ui.InputText("##mod_search", ref _modSearch, Loc.T("search: res, life, armour..."), 40);
            ui.TextDisabled(Loc.T("Right-click a group to add/remove favourite."));
            if (classMask != 0)
            {
                if (PoeSmallButton(ui, _pickerAvailableOnly ? Loc.T("Available for class *") : Loc.T("Available for class"),
                        key + $"avail{m}",
                        _pickerAvailableOnly ? PoeButtonKind.Primary : PoeButtonKind.Neutral))
                    _pickerAvailableOnly = !_pickerAvailableOnly;
                ui.SameLine(0f, 6f * s);
                ui.TextDisabled(Loc.T("hide groups with no names for class/tier"));
            }
            else ui.TextDisabled(Loc.T("Pick a class to show group name counts."));
            ui.Separator();
            ui.BeginChild("##mod_list", 280f * s, 190f * s, OverlayChildFlags.None,
                OverlayWindowFlags.NoNavInputs | OverlayWindowFlags.NoNavFocus);
            bool pickedInPopup = false;
            if (_modSearch.Trim().Length == 0 && _pickerPrefs is not null)
            {
                if (_pickerPrefs.FavoriteGroups.Count > 0)
                {
                    ui.PushId("fav_groups");
                    ui.TextDisabled(Loc.T("Favorites"));
                    foreach (int favGroup in _pickerPrefs.FavoriteGroups)
                    {
                        if (favGroup < 0 || favGroup > ExplicitModTable.MaxGroup) continue;
                        if (!GroupVisible(favGroup)) continue;
                        ui.PushId(favGroup);
                        bool pickedFav = DrawModPickerRow(ui, favGroup, favGroup == group, GroupCount(favGroup));
                        ui.PopId();
                        if (!pickedFav) continue;
                        group = favGroup;
                        _quickMods[m] = new QuickModCondition(favGroup, tier, minCount, orPrev);
                        RecordGroupRecent(favGroup);
                        ui.CloseCurrentPopup();
                        pickedInPopup = true;
                        break;
                    }
                    ui.PopId();
                    if (!pickedInPopup) ui.Separator();
                }
                if (!pickedInPopup && _pickerPrefs.RecentGroups.Count > 0)
                {
                    ui.PushId("recent_groups");
                    ui.TextDisabled(Loc.T("Recent"));
                    foreach (int recentGroup in _pickerPrefs.RecentGroups)
                    {
                        if (recentGroup < 0 || recentGroup > ExplicitModTable.MaxGroup) continue;
                        if (!GroupVisible(recentGroup)) continue;
                        ui.PushId(recentGroup);
                        bool pickedRecent = DrawModPickerRow(ui, recentGroup, recentGroup == group,
                            GroupCount(recentGroup));
                        ui.PopId();
                        if (!pickedRecent) continue;
                        group = recentGroup;
                        _quickMods[m] = new QuickModCondition(recentGroup, tier, minCount, orPrev);
                        RecordGroupRecent(recentGroup);
                        ui.CloseCurrentPopup();
                        pickedInPopup = true;
                        break;
                    }
                    ui.PopId();
                    if (!pickedInPopup) ui.Separator();
                }
            }
            int shown = 0;
            if (!pickedInPopup)
            {
                foreach (int groupId in Loc.SortedGroupIds)
                {
                    if (!ExplicitModTable.MatchesGroup(groupId, _modSearch)) continue;
                    if (!GroupVisible(groupId)) continue;
                    shown++;
                    ui.PushId(groupId);
                    bool picked = DrawModPickerRow(ui, groupId, groupId == group, GroupCount(groupId));
                    ui.PopId();
                    if (!picked) continue;
                    group = groupId;
                    _quickMods[m] = new QuickModCondition(groupId, tier, minCount, orPrev);
                    RecordGroupRecent(groupId);
                    ui.CloseCurrentPopup();
                    break;
                }
            }
            if (shown == 0 && !pickedInPopup) ui.TextDisabled(Loc.T("no matching mods"));
            ui.EndChild();
            ui.EndPopup();
            ui.SameLine(0f, 8f * s);
            ui.SetNextItemWidth(110f * s);
            ui.Combo("##quick_mod_tier", ref tier, Loc.TierLabelsDisplay);
            _quickMods[m] = new QuickModCondition(group, tier, minCount, orPrev);
            ui.SameLine(0f, 6f * s);
            int minCountIndex = minCount - 1;
            ui.SetNextItemWidth(74f * s);
            ui.Combo("##quick_mod_mincount", ref minCountIndex, Loc.LocalizeAll(QuickModCountLabels));
            minCount = Math.Clamp(minCountIndex + 1, 1, MaxQuickModMinCount);
            _quickMods[m] = new QuickModCondition(group, tier, minCount, orPrev);
            ui.SameLine(0f, 8f * s);
            int nameCount = ExplicitModTable.Instance.NamesFor(classMask, group, maxTier).Length;
            if (nameCount == 0)
                ui.TextColored(PoeWarn,
                    classMask == 0 ? Loc.T("pick a class first") : Loc.T("no mod names for this class/tier"));
            else
                ui.TextColored(PoeGoldDim,
                    minCount > 1
                        ? Loc.T("{0} names, need {1}+", nameCount, minCount)
                        : Loc.T("{0} mod names", nameCount));
            ui.SameLine(0f, 8f * s);
            if (PoeSmallButton(ui, Loc.T("Remove"), key + $"removemod{m}", PoeButtonKind.Danger))
            {
                _quickMods.RemoveAt(m);
                if (m < _quickMods.Count && _quickMods[m].OrPrevious)
                    _quickMods[m] = _quickMods[m] with { OrPrevious = false };
                m--;
            }
            ui.PopId();
        }
    }

    void DrawQuickStyleFields(IOverlayDraw ui, string key, float s)
    {
        QuickStyle st = _quickStyle;
        if (_quickHide)
        {
            ui.TextWrapped(Loc.T("Style actions apply to SHOW rules; switch the action to SHOW on the Type tab."), PoeWarn);
            ui.BeginDisabled(true);
        }

        if (PoeToggle(ui, key + "style_font_on", Loc.T("Font size"), st.FontSizeOn))
            st.FontSizeOn = !st.FontSizeOn;
        ui.SameLine(0f, 8f * s);
        ui.SetNextItemWidth(64f * s);
        int fontSize = Math.Clamp(st.FontSize, 10, 64);
        ui.InputInt("##style_font_size", ref fontSize, 0);
        st.FontSize = Math.Clamp(fontSize, 10, 64);
        ui.SameLine(0f, 8f * s);
        ui.TextDisabled("10..64 px");

        if (PoeToggle(ui, key + "style_text_on", Loc.T("Text color"), st.TextColorOn))
            st.TextColorOn = !st.TextColorOn;
        ui.SameLine(0f, 8f * s);
        float tr = ColorPart(st.TextR) / 255f, tg = ColorPart(st.TextG) / 255f;
        float tb = ColorPart(st.TextB) / 255f, ta = ColorPart(st.TextA) / 255f;
        ui.SetNextItemWidth(220f * s);
        if (ui.ColorEdit4("##style_text_color", ref tr, ref tg, ref tb, ref ta))
        {
            st.TextR = ColorByte(tr); st.TextG = ColorByte(tg);
            st.TextB = ColorByte(tb); st.TextA = ColorByte(ta);
        }

        if (PoeToggle(ui, key + "style_border_on", Loc.T("Border color"), st.BorderColorOn))
            st.BorderColorOn = !st.BorderColorOn;
        ui.SameLine(0f, 8f * s);
        float br = ColorPart(st.BorderR) / 255f, bg = ColorPart(st.BorderG) / 255f;
        float bb = ColorPart(st.BorderB) / 255f, ba = ColorPart(st.BorderA) / 255f;
        ui.SetNextItemWidth(220f * s);
        if (ui.ColorEdit4("##style_border_color", ref br, ref bg, ref bb, ref ba))
        {
            st.BorderR = ColorByte(br); st.BorderG = ColorByte(bg);
            st.BorderB = ColorByte(bb); st.BorderA = ColorByte(ba);
        }

        if (PoeToggle(ui, key + "style_bg_on", Loc.T("Background color"), st.BackgroundColorOn))
            st.BackgroundColorOn = !st.BackgroundColorOn;
        ui.SameLine(0f, 8f * s);
        float gr = ColorPart(st.BackgroundR) / 255f, gg = ColorPart(st.BackgroundG) / 255f;
        float gb = ColorPart(st.BackgroundB) / 255f, ga = ColorPart(st.BackgroundA) / 255f;
        ui.SetNextItemWidth(220f * s);
        if (ui.ColorEdit4("##style_bg_color", ref gr, ref gg, ref gb, ref ga))
        {
            st.BackgroundR = ColorByte(gr); st.BackgroundG = ColorByte(gg);
            st.BackgroundB = ColorByte(gb); st.BackgroundA = ColorByte(ga);
        }

        if (PoeToggle(ui, key + "style_minimap_on", Loc.T("Minimap icon"), st.MinimapOn))
            st.MinimapOn = !st.MinimapOn;
        ui.SameLine(0f, 8f * s);
        int minimapSize = Math.Clamp(st.MinimapSize, 0, 2);
        ui.SetNextItemWidth(88f * s);
        ui.Combo("##style_minimap_size", ref minimapSize, Loc.LocalizeAll(MinimapSizes));
        st.MinimapSize = minimapSize;
        ui.SameLine(0f, 6f * s);
        int minimapColor = Math.Clamp(st.MinimapColor, 0, StyleColors.Length - 1);
        ui.SetNextItemWidth(100f * s);
        ui.Combo("##style_minimap_color", ref minimapColor, Loc.LocalizeAll(StyleColors));
        st.MinimapColor = minimapColor;
        ui.SameLine(0f, 6f * s);
        int minimapShape = Math.Clamp(st.MinimapShape, 0, StyleShapes.Length - 1);
        ui.SetNextItemWidth(150f * s);
        ui.Combo("##style_minimap_shape", ref minimapShape, Loc.LocalizeAll(StyleShapes));
        st.MinimapShape = minimapShape;

        if (PoeToggle(ui, key + "style_effect_on", Loc.T("Effect"), st.EffectOn))
            st.EffectOn = !st.EffectOn;
        ui.SameLine(0f, 8f * s);
        int effectColor = Math.Clamp(st.EffectColor, 0, StyleColors.Length - 1);
        ui.SetNextItemWidth(110f * s);
        ui.Combo("##style_effect_color", ref effectColor, Loc.LocalizeAll(StyleColors));
        st.EffectColor = effectColor;
        ui.SameLine(0f, 8f * s);
        if (PoeToggle(ui, key + "style_effect_temp", Loc.T("Temp"), st.EffectTemp))
            st.EffectTemp = !st.EffectTemp;

        if (PoeToggle(ui, key + "style_sound_on", Loc.T("Alert sound"), st.SoundOn))
            st.SoundOn = !st.SoundOn;
        ui.SameLine(0f, 8f * s);
        ui.TextColored(PoeMuted, Loc.T("id"));
        ui.SameLine(0f, 4f * s);
        int soundId = Math.Clamp(st.SoundId, 1, 32);
        ui.SetNextItemWidth(50f * s);
        ui.InputInt("##style_sound_id", ref soundId, 0);
        st.SoundId = Math.Clamp(soundId, 1, 32);
        ui.SameLine(0f, 8f * s);
        ui.TextColored(PoeMuted, Loc.T("volume"));
        ui.SameLine(0f, 4f * s);
        int soundVolume = Math.Clamp(st.SoundVolume, 0, 300);
        ui.SetNextItemWidth(64f * s);
        ui.InputInt("##style_sound_volume", ref soundVolume, 0);
        st.SoundVolume = Math.Clamp(soundVolume, 0, 300);

        if (PoeSmallButton(ui, Loc.T("Reset style"), key + "style_reset", PoeButtonKind.Danger))
            st = QuickStyle.Default;

        if (_quickHide) ui.EndDisabled();
        _quickStyle = st;
    }

    void DrawQuickRuleBuilder(IOverlayDraw ui, FilterSummary entry, float s)
    {
        ui.PushFont(TitleFont, 14f);
        ui.TextColored(PoeOrange, Loc.T("QUICK RULE"));
        ui.PopFont();
        string key = entry.Id + "/quick/";
        ui.SameLine(0f, 12f * s);
        if (PoeButton(ui, Loc.T("TEMPLATES  v"), key + "templates", 118f * s, 24f * s))
        {
            _templateSearch = "";
            ui.OpenPopup("quick_templates");
        }
        ui.SetNextWindowPos(_panelX + 70f * s, _panelY + _panelH - 24f * s, OverlayCond.Always, 0f, 1f);
        ui.BeginPopup("quick_templates");
        ui.TextDisabled(Loc.T("Presets fill the fields below; edit them, then Add Quick Rule."));
        ui.SetNextItemWidth(260f * s);
        ui.InputText("##template_search", ref _templateSearch, Loc.T("search templates..."), 40);
        ui.Separator();
        ui.BeginChild("##template_list", 460f * s, 260f * s, OverlayChildFlags.None,
            OverlayWindowFlags.NoNavInputs | OverlayWindowFlags.NoNavFocus);
        int templateShown = 0;
        for (int i = 0; i < QuickTemplateLabels.Length; i++)
        {
            string templateLabel = Loc.T(QuickTemplateLabels[i]);
            if (!MenuTextMatches(QuickTemplateLabels[i] + " " + templateLabel, _templateSearch)) continue;
            templateShown++;
            if (ui.Selectable(templateLabel))
            {
                ApplyQuickTemplate(i);
                ui.CloseCurrentPopup();
            }
        }
        if (_serverPresets.Count > 0)
        {
            ui.Separator();
            ui.TextColored(PoeGold, Loc.T("SERVER PRESETS"));
            int presetIndex = 0;
            foreach (QuickPreset preset in _serverPresets)
            {
                presetIndex++;
                if (!MenuTextMatches(preset.Name, _templateSearch)) continue;
                templateShown++;
                ui.PushId(1000 + presetIndex);
                if (ui.Selectable(TruncateDisplay(preset.Name, 34)))
                {
                    ApplyQuickTemplateText(preset.Rule);
                    ui.CloseCurrentPopup();
                }
                ui.PopId();
            }
        }
        if (_quickTemplates is not null)
        {
            ui.Separator();
            ui.TextColored(PoeGold, Loc.T("MY TEMPLATES"));
            ui.SetNextItemWidth(170f * s);
            ui.InputText("##quick_template_name", ref _quickTemplateName,
                Loc.T("template name"), QuickTemplateStore.MaxNameLength);
            ui.SameLine(0f, 6f * s);
            if (PoeSmallButton(ui, Loc.T("Save current"), key + "tpl_save"))
                SaveQuickTemplate(_quickTemplateName);
            const int profileListMax = 180;
            float userListH = _quickTemplates.Names.Count > 0
                ? MathF.Min(profileListMax * s, MathF.Max(28f * s, _quickTemplates.Names.Count * 26f * s + 8f * s))
                : 0f;
            if (_quickTemplates.Names.Count > 0)
                ui.BeginChild("##quick_template_list", 460f * s, userListH, OverlayChildFlags.None,
                    OverlayWindowFlags.NoNavInputs | OverlayWindowFlags.NoNavFocus);
            int templateIndex = 0;
            foreach (string templateName in _quickTemplates.Names)
            {
                templateIndex++;
                if (!MenuTextMatches(templateName, _templateSearch)) continue;
                templateShown++;
                ui.PushId(templateIndex);
                string templateDisplay = TruncateDisplay(templateName, 22);
                float templateNameWidth = ui.CalcTextSize(templateDisplay).X + (8f * s);
                if (ui.Selectable(templateDisplay, false, OverlaySelectableFlags.None, templateNameWidth))
                {
                    if (_quickTemplates.Get(templateName) is { } templateText)
                        ApplyQuickTemplateText(templateText);
                    ui.CloseCurrentPopup();
                }
                ui.SameLine(0f, 4f * s);
                if (PoeSmallButton(ui, Loc.T("Copy"), key + "tpl_copy/" + templateIndex))
                {
                    if (DuplicateQuickTemplate(templateName)) { ui.PopId(); break; }
                }
                ui.SameLine(0f, 2f * s);
                if (PoeSmallButton(ui, Loc.T("Rename"), key + "tpl_rename/" + templateIndex))
                {
                    if (RenameQuickTemplate(templateName, _quickTemplateName)) { ui.PopId(); break; }
                }
                ui.SameLine(0f, 2f * s);
                if (PoeSmallButton(ui, Loc.T("Delete"), key + "tpl_del/" + templateIndex, PoeButtonKind.Danger))
                {
                    DeleteQuickTemplate(templateName);
                    ui.PopId();
                    break;
                }
                ui.PopId();
            }
            if (_quickTemplates.Names.Count > 0)
                ui.EndChild();
            if (_quickTemplates.Names.Count == 0)
                ui.TextDisabled(Loc.T("Save the current quick builder fields to reuse them."));
        }
        if (templateShown == 0) ui.TextDisabled(Loc.T("no matching templates"));
        ui.EndChild();
        ui.EndPopup();
        ui.TextDisabled(Loc.T("Pick an action and conditions; no filter syntax needed."));
        DrawQuickRuleFields(ui, key + "add/", s);
        if (PoeButton(ui, Loc.T("ADD QUICK RULE"), key + "add", 160f * s, 28f * s,
                PoeButtonKind.Primary))
        {
            string rarityCondition = CurrentQuickRarityCondition();
            string? inputError = QuickRuleInputError();
            if (inputError is not null)
            {
                Toast(inputError, ToastSeverity.Warning);
            }
            else
            {
                FilterCustomization target = _customizations!.GetOrCreate(entry.Id);
                AddRule(target, entry.Id, 0,
                    new UserFilterRule { Text = BuildQuickRuleText(rarityCondition), Enabled = true });
            }
        }
        ui.SameLine(0f, 8f * s);
        if (PoeButton(ui, Loc.T("COPY RULE"), key + "copy_rule", 92f * s, 28f * s))
            CopyQuickRuleText();
    }

    void SendToServer<T>(IClientContext ctx, T message, string messageType)
    {
        try
        {
            if (ctx.Net.IsHandshakeComplete)
                ctx.Net.Send(message, messageType);
            else
                Toast(Loc.T("Waiting for the server bridge handshake; try again in a moment."), ToastSeverity.Info);
        }
        catch (Exception e)
        {
            _ctx?.Logger.Warn($"sending {messageType} failed: {e.Message}");
        }
    }
}
