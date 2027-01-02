using LocalExile.Client.Sdk;

namespace LocalExile.Mods.ServerFilters.Client;

internal enum ServerFiltersLanguage { English = 0, Russian = 1, Chinese = 2 }

internal enum ServerFiltersLanguagePreference { Auto = 0, English = 1, Russian = 2, Chinese = 3 }

/// <summary>
/// UI-language selection and translations for the Server Filters panel. Game data names (classes, base
/// types, explicit mod names, filter keywords) are never translated here: they are filter identifiers
/// and must stay canonical English. Only UI chrome, our category labels and help text are localized.
/// </summary>
internal static class ServerFiltersLoc
{
    static volatile ServerFiltersLanguage _language = ServerFiltersLanguage.English;
    static string? _gameLanguage;
    static readonly Dictionary<string[], string[]> ArrayCache = new(ReferenceEqualityComparer.Instance);
    static string[]? _tierLabels;
    static int[]? _sortedGroupIds;

    internal static ServerFiltersLanguage Language => _language;
    internal static ServerFiltersLanguagePreference Preference { get; private set; } =
        ServerFiltersLanguagePreference.Auto;
    internal static bool IsRussian => _language == ServerFiltersLanguage.Russian;
    internal static bool IsChinese => _language == ServerFiltersLanguage.Chinese;

    internal static void Init(IClientContext? context, string? savedPreference = null)
    {
        _gameLanguage = context?.Game.DatTables?.ActiveLanguage;
        string? env = Environment.GetEnvironmentVariable("SERVERFILTERS_LANGUAGE");
        ServerFiltersLanguagePreference preference;
        if (!string.IsNullOrWhiteSpace(env))
        {
            preference = string.Equals(env.Trim(), "auto", StringComparison.OrdinalIgnoreCase)
                ? ServerFiltersLanguagePreference.Auto
                : ParsePreference(env, ServerFiltersLanguagePreference.English);
        }
        else
        {
            preference = ParsePreference(savedPreference, ServerFiltersLanguagePreference.Auto);
        }
        SetPreference(preference);
    }

    static bool IsChineseTag(string value) =>
        value == "zh" || value == "zh-hans" || value == "zh-cn" || value == "zh-sg"
        || value == "simplified chinese"
        || (value.StartsWith("zh-hans-", StringComparison.Ordinal)
            && value.Length > "zh-hans-".Length
            && value["zh-hans-".Length] != '-');

    internal static ServerFiltersLanguage Detect(string? tag)
    {
        string value = (tag ?? string.Empty).Trim().Replace('_', '-').ToLowerInvariant();
        if (value.Length == 0 || value == "en" || value == "english"
            || value.StartsWith("en-", StringComparison.Ordinal))
            return ServerFiltersLanguage.English;
        if (value == "ru" || value == "russian" || value.StartsWith("ru-", StringComparison.Ordinal))
            return ServerFiltersLanguage.Russian;
        if (IsChineseTag(value))
            return ServerFiltersLanguage.Chinese;
        return ServerFiltersLanguage.English;
    }

    internal static ServerFiltersLanguagePreference ParsePreference(string? tag,
        ServerFiltersLanguagePreference fallback)
    {
        string value = (tag ?? string.Empty).Trim().Replace('_', '-').ToLowerInvariant();
        if (value.Length == 0 || value == "auto") return ServerFiltersLanguagePreference.Auto;
        if (value == "en" || value == "english" || value.StartsWith("en-", StringComparison.Ordinal))
            return ServerFiltersLanguagePreference.English;
        if (value == "ru" || value == "russian" || value.StartsWith("ru-", StringComparison.Ordinal))
            return ServerFiltersLanguagePreference.Russian;
        if (IsChineseTag(value)) return ServerFiltersLanguagePreference.Chinese;
        return fallback;
    }

    internal static ServerFiltersLanguage ResolveLanguage(ServerFiltersLanguagePreference preference,
        string? gameLanguage) => preference switch
        {
            ServerFiltersLanguagePreference.English => ServerFiltersLanguage.English,
            ServerFiltersLanguagePreference.Russian => ServerFiltersLanguage.Russian,
            ServerFiltersLanguagePreference.Chinese => ServerFiltersLanguage.Chinese,
            _ => Detect(gameLanguage),
        };

    internal static string NormalizePreferenceTag(string? tag) =>
        ParsePreference(tag, ServerFiltersLanguagePreference.Auto) switch
        {
            ServerFiltersLanguagePreference.English => "en",
            ServerFiltersLanguagePreference.Russian => "ru",
            ServerFiltersLanguagePreference.Chinese => "zh",
            _ => "auto",
        };

    internal static string PreferenceTag => Preference switch
    {
        ServerFiltersLanguagePreference.English => "en",
        ServerFiltersLanguagePreference.Russian => "ru",
        ServerFiltersLanguagePreference.Chinese => "zh",
        _ => "auto",
    };

    internal static string PreferenceLabel => Preference switch
    {
        ServerFiltersLanguagePreference.English => T("Language: English"),
        ServerFiltersLanguagePreference.Russian => T("Language: Русский"),
        ServerFiltersLanguagePreference.Chinese => T("Language: 中文"),
        _ => T("Language: Auto"),
    };

    internal static void SetPreference(ServerFiltersLanguagePreference preference)
    {
        Preference = preference;
        SetLanguage(ResolveLanguage(preference, _gameLanguage));
    }

    internal static void SetLanguageForTests(ServerFiltersLanguage language)
    {
        Preference = language switch
        {
            ServerFiltersLanguage.Russian => ServerFiltersLanguagePreference.Russian,
            ServerFiltersLanguage.Chinese => ServerFiltersLanguagePreference.Chinese,
            _ => ServerFiltersLanguagePreference.English,
        };
        _gameLanguage = "English";
        SetLanguage(language);
    }

    internal static void ResetForTests()
    {
        Preference = ServerFiltersLanguagePreference.Auto;
        _gameLanguage = null;
        SetLanguage(ServerFiltersLanguage.English);
    }

    static void SetLanguage(ServerFiltersLanguage language)
    {
        _language = language;
        _tierLabels = null;
        _sortedGroupIds = null;
        ArrayCache.Clear();
    }

    internal static string T(string english, params object?[] args)
    {
        string pattern = english;
        if (_language != ServerFiltersLanguage.English && Table.TryGetValue(english, out (string Ru, string Zh) tr))
            pattern = _language == ServerFiltersLanguage.Russian ? tr.Ru : tr.Zh;
        return args.Length == 0 ? pattern : string.Format(System.Globalization.CultureInfo.InvariantCulture, pattern, args);
    }

    internal static string GroupLabel(int groupId) =>
        T(ExplicitModTable.GroupLabels[Math.Clamp(groupId, 0, ExplicitModTable.MaxGroup)]);

    internal static string[] LocalizeAll(string[] labels)
    {
        if (_language == ServerFiltersLanguage.English) return labels;
        lock (ArrayCache)
        {
            if (ArrayCache.TryGetValue(labels, out string[]? cached)) return cached;
            var copy = new string[labels.Length];
            for (int i = 0; i < labels.Length; i++) copy[i] = T(labels[i]);
            ArrayCache[labels] = copy;
            return copy;
        }
    }

    internal static string[] TierLabelsDisplay
    {
        get
        {
            string[]? cached = _tierLabels;
            if (cached is not null) return cached;
            cached = new string[ExplicitModTable.MaxTier + 1];
            cached[0] = T("Any tier");
            cached[1] = T("T1 only");
            for (int tier = 2; tier <= ExplicitModTable.MaxTier; tier++)
                cached[tier] = T("T{0} or better", tier);
            _tierLabels = cached;
            return cached;
        }
    }

    internal static int[] SortedGroupIds
    {
        get
        {
            int[]? cached = _sortedGroupIds;
            if (cached is not null) return cached;
            cached = Enumerable.Range(0, ExplicitModTable.GroupLabels.Length)
                .OrderBy(GroupLabel, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            _sortedGroupIds = cached;
            return cached;
        }
    }

    internal static IReadOnlyDictionary<string, (string Ru, string Zh)> All => Table;

    static readonly Dictionary<string, (string Ru, string Zh)> Table = new(StringComparer.Ordinal)
    {
        ["Server Filters"] = ("Фильтры сервера", "服务器过滤器"),
        ["Server Filters: toggle panel"] = ("Фильтры сервера: открыть/закрыть панель", "服务器过滤器：切换面板"),
        ["Language: Auto"] = ("Язык: Авто", "语言：自动"),
        ["Language: English"] = ("Язык: English", "语言：English"),
        ["Language: Русский"] = ("Язык: Русский", "语言：Русский"),
        ["Language: 中文"] = ("Язык: 中文", "语言：中文"),
        ["Auto (game language)"] = ("Авто (язык игры)", "自动（游戏语言）"),
        ["English"] = ("Английский", "英语"),
        ["Russian"] = ("Русский", "俄语"),
        ["Chinese"] = ("Китайский", "中文"),
        ["SERVER FILTERS"] = ("ФИЛЬТРЫ СЕРВЕРА", "服务器过滤器"),
        ["BRIDGE ONLINE"] = ("МОСТ ПОДКЛЮЧЁН", "桥接已连接"),
        ["BRIDGE CONNECTING"] = ("ПОДКЛЮЧЕНИЕ МОСТА", "正在连接桥接"),
        ["{0} SUBSCRIBED"] = ("ПОДПИСОК: {0}", "已订阅 {0}"),
        ["Automatic filter updates from the server. Local rules always survive."] = ("Автоматические обновления фильтров с сервера. Локальные правила сохраняются.", "自动从服务器更新过滤器，本地规则始终保留。"),
        ["SYNC CATALOG"] = ("ОБНОВИТЬ КАТАЛОГ", "同步目录"),
        ["Bridge connected."] = ("Мост подключён.", "桥接已连接。"),
        ["Waiting for the server bridge..."] = ("Ожидание моста сервера...", "正在等待服务器桥接..."),
        ["AVAILABLE FILTERS"] = ("ДОСТУПНЫЕ ФИЛЬТРЫ", "可用过滤器"),
        ["Show"] = ("Показать", "显示"),
        ["Hide"] = ("Скрыть", "隐藏"),
        ["No filters received yet"] = ("Фильтры ещё не получены", "尚未收到过滤器"),
        ["Connect to the server and press SYNC CATALOG to load the current collection."] = ("Подключитесь к серверу и нажмите «ОБНОВИТЬ КАТАЛОГ», чтобы загрузить текущую коллекцию.", "连接到服务器并按“同步目录”以加载当前过滤器集合。"),
        ["search filters..."] = ("поиск фильтров...", "搜索过滤器..."),
        ["Clear"] = ("Очистить", "清除"),
        ["Subscribed only"] = ("Только подписанные", "仅已订阅"),
        ["Subscribed only *"] = ("Только подписанные *", "仅已订阅 *"),
        ["No filters match the search."] = ("Нет фильтров по запросу.", "没有匹配的过滤器。"),
        ["showing {0}/{1}"] = ("показано {0}/{1}", "显示 {0}/{1}"),
        ["NOT SUBSCRIBED"] = ("НЕ ПОДПИСАНЫ", "未订阅"),
        ["UP TO DATE"] = ("АКТУАЛЬНО", "已是最新"),
        ["SYNCING..."] = ("СИНХРОНИЗАЦИЯ...", "同步中..."),
        ["DOWNLOADING..."] = ("ЗАГРУЗКА...", "下载中..."),
        ["{0} RULE"] = ("{0} ПРАВИЛО", "{0} 条规则"),
        ["{0} RULES"] = ("ПРАВИЛ: {0}", "{0} 条规则"),
        ["Tags: {0}"] = ("Теги: {0}", "标签：{0}"),
        ["SUBSCRIBE"] = ("ПОДПИСАТЬСЯ", "订阅"),
        ["UNSUBSCRIBE"] = ("ОТПИСАТЬСЯ", "取消订阅"),
        ["CUSTOMIZE"] = ("НАСТРОИТЬ", "自定义"),
        ["LOCAL CUSTOM RULES"] = ("ЛОКАЛЬНЫЕ ПРАВИЛА", "本地自定义规则"),
        ["Make the filter yours."] = ("Настройте фильтр под себя.", "打造你的专属过滤器。"),
        ["Select CUSTOMIZE on a filter to add quick rules (hide swords, show currency, ...) or raw PoE syntax. They stay in your local mod data and are re-applied after every server update."] = ("Нажмите «НАСТРОИТЬ» у фильтра, чтобы добавить быстрые правила (скрыть мечи, показать валюту, ...) или сырой синтаксис PoE. Они хранятся в локальных данных мода и применяются заново после каждого обновления с сервера.", "在过滤器上选择“自定义”以添加快速规则（隐藏剑、显示通货等）或原始 PoE 语法。它们保存在本地模组数据中，并在每次服务器更新后重新应用。"),
        ["CLOSE"] = ("ЗАКРЫТЬ", "关闭"),
        ["Close"] = ("Скрыть", "关闭"),
        ["Your rules are prepended to server content. First matching rule wins; they survive every server update."] = ("Ваши правила добавляются перед содержимым сервера. Срабатывает первое совпадение; правила сохраняются после каждого обновления.", "你的规则会添加到服务器内容之前。先匹配者生效；它们会在每次服务器更新后保留。"),
        ["YOUR RULES ({0})"] = ("ВАШИ ПРАВИЛА ({0})", "你的规则 ({0})"),
        ["Enable all"] = ("Включить все", "全部启用"),
        ["Disable all"] = ("Отключить все", "全部禁用"),
        ["First match wins | drag preview to reorder"] = ("Побеждает первое совпадение | перетаскивайте правило для сортировки", "先匹配者生效 | 拖动预览可重新排序"),
        ["No custom rules yet. Add your first rule below."] = ("Пока нет пользовательских правил. Добавьте первое правило ниже.", "尚无自定义规则。请在下方添加第一条规则。"),
        ["search rules..."] = ("поиск правил...", "搜索规则..."),
        ["Sort A-Z"] = ("Сортировка А-Я", "排序 A-Z"),
        ["Sort Z-A"] = ("Сортировка Я-А", "排序 Z-A"),
        ["Enabled first"] = ("Сначала включённые", "启用的优先"),
        ["Undo"] = ("Отмена", "撤销"),
        ["Redo"] = ("Повтор", "重做"),
        ["Enabled only"] = ("Только вкл.", "仅已启用"),
        ["Enabled only *"] = ("Только вкл. *", "仅已启用 *"),
        ["Matched only"] = ("Только совп.", "仅匹配"),
        ["Matched only *"] = ("Только совп. *", "仅匹配 *"),
        ["Type: All"] = ("Тип: Все", "类型：全部"),
        ["Type: Quick"] = ("Тип: Быстр.", "类型：快速"),
        ["Type: Raw"] = ("Тип: RAW", "类型：原始"),
        ["Reset filters"] = ("Сбросить", "重置筛选"),
        ["No rules match the search."] = ("Нет правил по запросу.", "没有匹配的规则。"),
        ["PROFILES  v"] = ("ПРОФИЛИ  v", "配置  v"),
        ["EXPORT JSON"] = ("ЭКСПОРТ JSON", "导出 JSON"),
        ["IMPORT JSON"] = ("ИМПОРТ JSON", "导入 JSON"),
        ["SHARE  v"] = ("ОБМЕН  v", "分享  v"),
        ["RESET FILTER"] = ("СБРОСИТЬ ФИЛЬТР", "重置过滤器"),
        ["RULE PROFILES"] = ("ПРОФИЛИ ПРАВИЛ", "规则配置"),
        ["Type a name above to Save/Rename; Copy duplicates automatically."] = ("Введите имя выше для сохранения/переименования; «Копия» создаёт дубликат.", "在上方输入名称以保存/重命名；复制会自动创建副本。"),
        ["profile name"] = ("имя профиля", "配置名称"),
        ["Save"] = ("Сохранить", "保存"),
        ["No saved profiles."] = ("Нет сохранённых профилей.", "没有已保存的配置。"),
        ["Load"] = ("Загрузить", "加载"),
        ["Copy"] = ("Копия", "复制"),
        ["Rename"] = ("Переименовать", "重命名"),
        ["Delete"] = ("Удалить", "删除"),
        ["SHARE & SERVER SYNC"] = ("ОБМЕН И СИНХРОНИЗАЦИЯ С СЕРВЕРОМ", "分享与服务器同步"),
        ["Clipboard JSON or per-account server copy (merges by filter id)."] = ("JSON через буфер обмена или серверная копия для аккаунта (слияние по id фильтра).", "通过剪贴板 JSON 或按账号的服务器副本同步（按过滤器 id 合并）。"),
        ["Copy JSON"] = ("Копировать JSON", "复制 JSON"),
        ["Paste JSON"] = ("Вставить JSON", "粘贴 JSON"),
        ["Upload/download your local rules for this account."] = ("Загрузите локальные правила на сервер или скачайте их для этого аккаунта.", "为此账号上传/下载你的本地规则。"),
        ["Upload to server"] = ("Загрузить на сервер", "上传到服务器"),
        ["Download from server"] = ("Скачать с сервера", "从服务器下载"),
        ["Delete server copy"] = ("Удалить копию с сервера", "删除服务器副本"),
        ["The game rejected the item filter."] = ("Игра отклонила фильтр предметов.", "游戏拒绝了物品过滤器。"),
        [" Previous file restored."] = (" Предыдущий файл восстановлен.", " 已恢复上一个文件。"),
        ["Overlay panel is unavailable on this renderer. Use chat commands: /filters, /filter follow <id>."] = ("Панель интерфейса недоступна на этом рендерере. Используйте команды чата: /filters, /filter follow <id>.", "此渲染器无法使用悬浮面板。请使用聊天命令：/filters、/filter follow <id>。"),
        [" Open Options or the Server Filters panel to select it."] = (" Откройте «Настройки» или панель «Фильтры сервера», чтобы выбрать его.", " 打开设置或“服务器过滤器”面板以选择它。"),
        ["Filter '{0}' updated, but the reload was not dispatched."] = ("Фильтр «{0}» обновлён, но перезагрузка не отправлена.", "过滤器“{0}”已更新，但未派发重新加载。"),
        ["Filter '{0}' installed, but the reload was not dispatched."] = ("Фильтр «{0}» установлен, но перезагрузка не отправлена.", "过滤器“{0}”已安装，但未派发重新加载。"),
        ["Filter '{0}' updated.{1}"] = ("Фильтр «{0}» обновлён.{1}", "过滤器“{0}”已更新。{1}"),
        ["Filter '{0}' installed.{1}"] = ("Фильтр «{0}» установлен.{1}", "过滤器“{0}”已安装。{1}"),
        ["Customization saved for '{0}', but the reload was not dispatched. Reload the filter manually."] = ("Настройка для «{0}» сохранена, но перезагрузка не отправлена. Перезагрузите фильтр вручную.", "“{0}”的自定义已保存，但未派发重新加载。请手动重新加载过滤器。"),
        ["Customization applied to '{0}'."] = ("Настройка применена к «{0}».", "已对“{0}”应用自定义。"),
        ["Could not apply customization: {0}"] = ("Не удалось применить настройку: {0}", "无法应用自定义：{0}"),
        ["Filter failed to load: {0}"] = ("Не удалось загрузить фильтр: {0}", "过滤器加载失败：{0}"),
        ["Could not write filter '{0}': {1}"] = ("Не удалось записать фильтр «{0}»: {1}", "无法写入过滤器“{0}”：{1}"),
        ["Could not cache filter '{0}': {1}"] = ("Не удалось кэшировать фильтр «{0}»: {1}", "无法缓存过滤器“{0}”：{1}"),
        ["Filter '{0}' is too large ({1} bytes)."] = ("Фильтр «{0}» слишком большой ({1} байт).", "过滤器“{0}”过大（{1} 字节）。"),
        ["Filter '{0}' failed its checksum check."] = ("Фильтр «{0}» не прошёл проверку контрольной суммы.", "过滤器“{0}”未通过校验和检查。"),
        ["The game rejected the item filter. Previous file restored."] = ("Игра отклонила фильтр предметов. Предыдущий файл восстановлен.", "游戏拒绝了物品过滤器。已恢复上一个文件。"),
        ["QUICK"] = ("БЫСТР", "快速"),
        ["RAW"] = ("RAW", "原始"),
        ["(empty)"] = ("(пусто)", "（空）"),
        ["(item)"] = ("(предмет)", "（物品）"),
        ["[MATCH] "] = ("[СОВП] ", "[匹配] "),
        ["[no] "] = ("[нет] ", "[无] "),
        ["Edit"] = ("Изм.", "编辑"),
        ["Test"] = ("Тест", "测试"),
        ["Up"] = ("Выше", "上移"),
        ["Down"] = ("Ниже", "下移"),
        ["Dup"] = ("Дубль", "副本"),
        ["EDIT QUICK RULE #{0}"] = ("ИЗМЕНЕНИЕ БЫСТРОГО ПРАВИЛА #{0}", "编辑快速规则 #{0}"),
        ["Change the fields, then press Update."] = ("Измените поля и нажмите «Обновить».", "修改字段后点击更新。"),
        ["UPDATE QUICK RULE"] = ("ОБНОВИТЬ ПРАВИЛО", "更新快速规则"),
        ["CANCEL EDIT"] = ("ОТМЕНА", "取消编辑"),
        ["COPY RULE"] = ("КОПИРОВАТЬ", "复制规则"),
        ["CLEAR FIELDS"] = ("ОЧИСТИТЬ", "清空字段"),
        ["Cleared quick rule fields."] = ("Поля быстрого правила очищены.", "已清空快速规则字段。"),
        ["EDIT RULE #{0} - RAW SYNTAX"] = ("ПРАВИЛО #{0} — СЫРОЙ СИНТАКСИС", "规则 #{0} - 原始语法"),
        ["PoE filter syntax. Example: Show / BaseType \"Chaos Orb\" / SetFontSize 50."] = ("Синтаксис фильтра PoE. Пример: Show / BaseType \"Chaos Orb\" / SetFontSize 50.", "PoE 过滤器语法。示例：Show / BaseType \"Chaos Orb\" / SetFontSize 50。"),
        ["SAVE RULE"] = ("СОХРАНИТЬ", "保存规则"),
        ["Rule text is empty."] = ("Текст правила пустой.", "规则文本为空。"),
        ["COPY TEXT"] = ("КОПИРОВАТЬ", "复制文本"),
        ["PASTE TEXT"] = ("ВСТАВИТЬ", "粘贴文本"),
        ["ADD NEW RULE  +"] = ("НОВОЕ ПРАВИЛО  +", "添加新规则  +"),
        ["ADD NEW RULE  -"] = ("НОВОЕ ПРАВИЛО  -", "添加新规则  -"),
        ["ADVANCED RULE (RAW)  +"] = ("РАСШИРЕННОЕ ПРАВИЛО (RAW)  +", "高级规则（原始）  +"),
        ["ADVANCED RULE (RAW)  -"] = ("РАСШИРЕННОЕ ПРАВИЛО (RAW)  -", "高级规则（原始）  -"),
        ["ADD RULE"] = ("ДОБАВИТЬ ПРАВИЛО", "添加规则"),
        ["CLEAR TEXT"] = ("ОЧИСТИТЬ", "清空文本"),
        ["SNIPPETS  v"] = ("ЗАГОТОВКИ  v", "片段  v"),
        ["Load a ready-made raw rule into the editor."] = ("Загрузить готовое сырое правило в редактор.", "将现成的原始规则载入编辑器。"),
        ["search snippets..."] = ("поиск заготовок...", "搜索片段..."),
        ["no matching snippets"] = ("нет подходящих заготовок", "没有匹配的片段"),
        ["Rule is empty."] = ("Правило пустое.", "规则为空。"),
        ["Unbalanced double quote."] = ("Непарная двойная кавычка.", "双引号未配对。"),
        ["Single Show/Hide block recommended; multi-block/Continue rules stay raw and cannot be quick-tested."] = ("Рекомендуется один блок Show/Hide; правила с несколькими блоками или Continue остаются сырыми и не проверяются как быстрые.", "建议使用单个 Show/Hide 块；多块/Continue 规则会保留为原始规则，无法进行快速测试。"),
        ["Unknown condition '{0}'; the client refuses filters with unknown conditions."] = ("Неизвестное условие «{0}»; клиент отклоняет фильтры с неизвестными условиями.", "未知条件“{0}”；客户端会拒绝包含未知条件的过滤器。"),
        ["Valid action with no conditions."] = ("Корректное действие без условий.", "有效的动作，无附加条件。"),
        ["Single action block, {0} condition(s)."] = ("Один блок действий, условий: {0}.", "单一动作块，共 {0} 个条件。"),
        ["Hover a ground item to test this rule."] = ("Наведите на предмет на земле, чтобы проверить правило.", "将鼠标悬停在地面物品上以测试此规则。"),
        ["Hover: {0} (ilvl {1})"] = ("Наведён: {0} (ур. предмета {1})", "悬停：{0}（物品等级 {1}）"),
        ["Hover: {0}"] = ("Наведён: {0}", "悬停：{0}"),
        [" - enter a single rule to test."] = (" — введите одно правило для проверки.", " - 输入单条规则以测试。"),
        [" - MATCH"] = (" — СОВПАДЕНИЕ", " - 匹配"),
        [" - no match"] = (" — нет совпадения", " - 不匹配"),
        ["  ERR  "] = ("  ОШБ  ", "  错误  "),
        ["  PASS "] = ("  УСП  ", "  通过 "),
        ["  FAIL "] = ("  ПРОВ ", "  失败 "),
        ["RULE #{0} CONDITIONS"] = ("УСЛОВИЯ ПРАВИЛА #{0}", "规则 #{0} 条件"),
        [" | first match: #{0}"] = (" | первое совпадение: #{0}", " | 首个匹配: #{0}"),
        ["Enabled rules matching hovered item: {0}/{1}"] = ("Включённые правила для наведённого предмета: {0}/{1}", "匹配悬停物品的已启用规则：{0}/{1}"),
        ["QUICK RULE"] = ("БЫСТРОЕ ПРАВИЛО", "快速规则"),
        ["TEMPLATES  v"] = ("ШАБЛОНЫ  v", "模板  v"),
        ["Presets fill the fields below; edit them, then Add Quick Rule."] = ("Пресеты заполняют поля ниже; измените их и нажмите «Добавить быстрое правило».", "预设会填入下方字段；修改后点击添加快速规则。"),
        ["search templates..."] = ("поиск шаблонов...", "搜索模板..."),
        ["SERVER PRESETS"] = ("ПРЕСЕТЫ СЕРВЕРА", "服务器预设"),
        ["MY TEMPLATES"] = ("МОИ ШАБЛОНЫ", "我的模板"),
        ["template name"] = ("имя шаблона", "模板名称"),
        ["Save current"] = ("Сохранить текущий", "保存当前"),
        ["Save the current quick builder fields to reuse them."] = ("Сохраните текущие поля быстрого конструктора, чтобы использовать их снова.", "保存当前快速构建器字段以便重复使用。"),
        ["no matching templates"] = ("нет подходящих шаблонов", "没有匹配的模板"),
        ["Pick an action and conditions; no filter syntax needed."] = ("Выберите действие и условия; знать синтаксис фильтра не нужно.", "选择动作和条件；无需编写过滤器语法。"),
        ["ADD QUICK RULE"] = ("ДОБАВИТЬ ПРАВИЛО", "添加快速规则"),
        ["Type"] = ("Тип", "类型"),
        ["Mods"] = ("Моды", "词缀"),
        ["Mods ({0})"] = ("Моды ({0})", "词缀 ({0})"),
        ["Item"] = ("Предмет", "物品"),
        ["Item *"] = ("Предмет *", "物品 *"),
        ["Sockets"] = ("Сокеты", "插槽"),
        ["Sockets *"] = ("Сокеты *", "插槽 *"),
        ["State"] = ("Состояние", "状态"),
        ["State *"] = ("Состояние *", "状态 *"),
        ["Style"] = ("Стиль", "样式"),
        ["Style *"] = ("Стиль *", "样式 *"),
        ["HIDE"] = ("СКРЫТЬ", "隐藏"),
        ["SHOW"] = ("ПОКАЗАТЬ", "显示"),
        ["Hide matching items."] = ("Скрывать подходящие предметы.", "隐藏匹配的物品。"),
        ["Show matching items."] = ("Показывать подходящие предметы.", "显示匹配的物品。"),
        ["Class"] = ("Класс", "类别"),
        ["Rarity"] = ("Редкость", "稀有度"),
        ["Influence"] = ("Влияние", "势力"),
        ["Any class"] = ("Любой класс", "任意类别"),
        ["One Hand Swords"] = ("Одноручные мечи", "单手剑"),
        ["Thrusting One Hand Swords"] = ("Колющие одноручные мечи", "细剑"),
        ["Two Hand Swords"] = ("Двуручные мечи", "双手剑"),
        ["One Hand Axes"] = ("Одноручные топоры", "单手斧"),
        ["Two Hand Axes"] = ("Двуручные топоры", "双手斧"),
        ["One Hand Maces"] = ("Одноручные булавы", "单手锤"),
        ["Two Hand Maces"] = ("Двуручные булавы", "双手锤"),
        ["Sceptres"] = ("Скипетры", "权杖"),
        ["Rune Daggers"] = ("Рунные кинжалы", "符文匕首"),
        ["Daggers"] = ("Кинжалы", "匕首"),
        ["Claws"] = ("Когти", "爪"),
        ["Wands"] = ("Жезлы", "法杖"),
        ["Staves"] = ("Посохи", "长杖"),
        ["Warstaves"] = ("Боевые посохи", "战杖"),
        ["Bows"] = ("Луки", "弓"),
        ["Quivers"] = ("Колчаны", "箭袋"),
        ["Shields"] = ("Щиты", "盾"),
        ["Helmets"] = ("Шлемы", "头盔"),
        ["Body Armours"] = ("Нательная броня", "胸甲"),
        ["Gloves"] = ("Перчатки", "手套"),
        ["Boots"] = ("Ботинки", "鞋子"),
        ["Belts"] = ("Пояса", "腰带"),
        ["Amulets"] = ("Амулеты", "项链"),
        ["Rings"] = ("Кольца", "戒指"),
        ["Jewels"] = ("Самоцветы", "珠宝"),
        ["Abyss Jewels"] = ("Самоцветы Бездны", "深渊珠宝"),
        ["Life Flasks"] = ("Фляги жизни", "生命药剂"),
        ["Mana Flasks"] = ("Фляги маны", "魔力药剂"),
        ["Hybrid Flasks"] = ("Гибридные фляги", "复合药剂"),
        ["Utility Flasks"] = ("Фляги эффектов", "功能药剂"),
        ["Critical Utility Flasks"] = ("Крит. фляги эффектов", "暴击功能药剂"),
        ["Tinctures"] = ("Настойки", "萃取物"),
        ["Skill Gems"] = ("Камни умений", "技能宝石"),
        ["Support Gems"] = ("Камни поддержки", "辅助宝石"),
        ["Divination Cards"] = ("Карты предсказаний", "命运卡"),
        ["Stackable Currency"] = ("Стопки валюты", "可堆叠通货"),
        ["Maps"] = ("Карты", "地图"),
        ["Map Fragments"] = ("Фрагменты карт", "地图碎片"),
        ["Shards"] = ("Осколки", "碎片"),
        ["Relics"] = ("Реликвии", "遗物"),
        ["Sanctified Relics"] = ("Освящённые реликвии", "圣化遗物"),
        ["Contracts"] = ("Контракты", "契约"),
        ["Blueprints"] = ("Чертежи", "蓝图"),
        ["Expedition Logbooks"] = ("Журналы экспедиции", "先祖秘藏日志"),
        ["search class: helmet, ring..."] = ("поиск класса: helmet, ring...", "搜索类别：helmet、ring..."),
        ["no matching classes"] = ("нет подходящих классов", "没有匹配的类别"),
        ["Any rarity"] = ("Любая редкость", "任意稀有度"),
        ["Normal only"] = ("Только обычные", "仅普通"),
        ["Magic only"] = ("Только волшебные", "仅魔法"),
        ["Rare only"] = ("Только редкие", "仅稀有"),
        ["Unique only"] = ("Только уникальные", "仅传奇"),
        ["Normal or Magic"] = ("Обычные или волшебные", "普通或魔法"),
        ["Rare or Unique"] = ("Редкие или уникальные", "稀有或传奇"),
        ["Shaper"] = ("Шейпер", "塑界者"),
        ["Elder"] = ("Элдер", "裂界者"),
        ["Crusader"] = ("Крестоносец", "圣战者"),
        ["Redeemer"] = ("Искупитель", "救赎者"),
        ["Hunter"] = ("Охотник", "狩猎者"),
        ["Warlord"] = ("Вождь", "督军"),
        ["None"] = ("Нет", "无"),
        ["base(s), comma-separated: Astral Plate, Hubris Circlet"] = ("базы через запятую: Astral Plate, Hubris Circlet", "基础物品（逗号分隔）：Astral Plate, Hubris Circlet"),
        ["Pick base"] = ("Выбрать базу", "选择基底"),
        ["search base: plate, hubris..."] = ("поиск базы: plate, hubris...", "搜索基底：plate、hubris..."),
        ["Clear selected ({0})"] = ("Сбросить выбранное ({0})", "清除已选 ({0})"),
        ["Click bases to toggle; scoped by selected classes."] = ("Нажимайте на базы для выбора; список ограничен выбранными классами.", "点击基底切换选择；范围受所选类别限制。"),
        ["no matching bases"] = ("нет подходящих баз", "没有匹配的基底"),
        ["Recent"] = ("Недавние", "最近"),
        ["All bases"] = ("Все базы", "所有基底"),
        ["showing {0} of {1}; type to narrow"] = ("показано {0} из {1}; введите запрос для уточнения", "显示 {0}/{1}；输入以缩小范围"),
        ["Item lvl"] = ("Ур. предмета", "物品等级"),
        ["Quality"] = ("Качество", "品质"),
        ["Stack"] = ("Стопка", "堆叠"),
        ["Map tier"] = ("Тир карты", "地图阶级"),
        ["Gem level"] = ("Ур. камня", "宝石等级"),
        ["Area lvl"] = ("Ур. области", "区域等级"),
        ["Drop level"] = ("Ур. выпадения", "掉落等级"),
        ["Width"] = ("Ширина", "宽度"),
        ["Height"] = ("Высота", "高度"),
        ["Linked sockets"] = ("Связки сокетов", "连接插槽"),
        ["Stack size"] = ("Размер стопки", "堆叠数量"),
        ["Area level"] = ("Уровень области", "区域等级"),
        ["Item level"] = ("Ур. предмета", "物品等级"),
        ["0 = any; ranges use min - max (e.g. Map tier 14 - 16)"] = ("0 = любое; диапазон задаётся как мин - макс (напр. тир карты 14 - 16)", "0 = 任意；范围使用 最小 - 最大（例如地图阶级 14 - 16）"),
        ["Corr mods"] = ("Зараж. моды", "腐化词缀"),
        ["Memory strands"] = ("Нити памяти", "记忆丝缕"),
        ["Enchant passives"] = ("Зачар. пассивки", "附魔天赋"),
        ["Base armour"] = ("Баз. броня", "基础护甲"),
        ["Base evasion"] = ("Баз. уклонение", "基础闪避"),
        ["Base ES"] = ("Баз. энергощит", "基础能量护盾"),
        ["Base ward"] = ("Баз. оберег", "基础结界"),
        ["Defence %"] = ("Защита %", "防御 %"),
        ["Exarch impl"] = ("Импл. Экзарха", "灭界者基底"),
        ["Eater impl"] = ("Импл. Пожирателя", "吞噬者基底"),
        ["Extra predicates use the same min - max bounds (0 = any)."] = ("Дополнительные условия используют те же границы мин - макс (0 = любое).", "额外条件使用相同的 最小 - 最大 范围（0 = 任意）。"),
        ["Links"] = ("Связки", "连接"),
        ["0 = any"] = ("0 = любое", "0 = 任意"),
        ["Linked group"] = ("Связанная группа", "连接组"),
        ["e.g. RGB"] = ("напр. RGB", "例如 RGB"),
        ["R G B W A D"] = ("R G B W A D", "R G B W A D"),
        ["Back"] = ("Назад", "返回"),
        ["Linked socket group; W = white, A = abyss, D = delve; max 6."] = ("Группа связанных сокетов; W = белый, A = бездна, D = глубина; максимум 6.", "连接插槽组；W = 白，A = 深渊，D = 矿坑；最多 6 个。"),
        ["Any sockets"] = ("Любые сокеты", "任意插槽"),
        ["e.g. WWWW"] = ("напр. WWWW", "例如 WWWW"),
        ["Sockets >= <colors> matches linked or unlinked sockets; combine with exact Sockets count for white-only."] = ("Sockets >= <цвета> соответствует связанным или несвязанным сокетам; добавьте точное количество Sockets для только белых.", "Sockets >= <颜色> 匹配已连接或未连接的插槽；结合精确的 Sockets 数量可实现仅白孔。"),
        ["Identified"] = ("Опознан", "已鉴定"),
        ["Any"] = ("Любой", "任意"),
        ["Unidentified"] = ("Неопознан", "未鉴定"),
        ["Corrupted"] = ("Заражён", "腐化"),
        ["Mirrored"] = ("Отзеркален", "镜像"),
        ["Fractured"] = ("Расколот", "分裂"),
        ["Synthesised"] = ("Синтезирован", "合成"),
        ["Enchanted"] = ("Зачарован", "附魔"),
        ["Special states"] = ("Особые состояния", "特殊状态"),
        ["Replica"] = ("Реплика", "复制品"),
        ["Twice corrupted"] = ("Дважды заражён", "二次腐化"),
        ["Scourged"] = ("Искажён", "灾变"),
        ["Foulborn"] = ("Сквернорождённый", "秽生"),
        ["Vestigial"] = ("Рудимент", "残余"),
        ["Imbued"] = ("Наделённый силой", "灌注"),
        ["Exceptional"] = ("Исключительный", "卓越"),
        ["Transfigured gem"] = ("Преобразованный камень", "变形宝石"),
        ["Vaal unique"] = ("Уникальный предмет Ваала", "瓦尔传奇"),
        ["Vaal unique mod"] = ("Мод Ваала на уникальном", "瓦尔传奇词缀"),
        ["Crucible tree"] = ("Дерево горнила", "熔炉天赋树"),
        ["Has implicit mod"] = ("Есть имплисит", "有基底词缀"),
        ["Alt quality"] = ("Альт. качество", "异质品质"),
        ["Blighted map"] = ("Заражённая карта", "菌潮地图"),
        ["Uber blighted"] = ("Убер-заражённая карта", "强化菌潮地图"),
        ["Shaped map"] = ("Формированная карта", "塑界地图"),
        ["Elder map"] = ("Карта Элдера", "裂界地图"),
        ["Mirage map"] = ("Карта-мираж", "蜃景地图"),
        ["Zana memory"] = ("Память Заны", "札娜的记忆"),
        ["Explicit mods"] = ("Явные моды", "固定词缀"),
        ["+ Add mod"] = ("+ Добавить мод", "+ 添加词缀"),
        ["no conditions; item must match every added mod"] = ("нет условий; предмет должен иметь все добавленные моды", "无条件；物品必须匹配所有添加的词缀"),
        ["search: res, life, armour..."] = ("поиск: res, life, armour...", "搜索：res、life、armour..."),
        ["Right-click a group to add/remove favourite."] = ("Правый клик по группе — добавить/убрать из избранного.", "右键点击分组以添加/移除收藏。"),
        ["Available for class"] = ("Доступно для класса", "适用于当前类别"),
        ["Available for class *"] = ("Доступно для класса *", "适用于当前类别 *"),
        ["hide groups with no names for class/tier"] = ("скрыть группы без названий для класса/тира", "隐藏该类别/阶级没有名称的分组"),
        ["Pick a class to show group name counts."] = ("Выберите класс, чтобы показать количество названий в группах.", "选择类别以显示分组名称数量。"),
        ["Favorites"] = ("Избранное", "收藏"),
        ["no matching mods"] = ("нет подходящих модов", "没有匹配的词缀"),
        ["Remove"] = ("Убрать", "移除"),
        ["pick a class first"] = ("сначала выберите класс", "请先选择类别"),
        ["no mod names for this class/tier"] = ("нет названий модов для этого класса/тира", "该类别/阶级没有词缀名"),
        ["{0} names, need {1}+"] = ("{0} назв., нужно {1}+", "共 {0} 个名称，需要 {1}+"),
        ["{0} mod names"] = ("{0} назв. модов", "{0} 个词缀名"),
        ["{0} mod name(s) for the selected class/tier."] = ("Названий модов для выбранного класса/тира: {0}.", "所选类别/阶级有 {0} 个词缀名。"),
        ["Base-scoped group: only rolls on {0}; quick rules add BaseType automatically."] = ("Группа с привязкой к базе: выпадает только на {0}; быстрые правила добавляют BaseType автоматически.", "限定基底的组：仅在 {0} 上出现；快速规则会自动添加 BaseType。"),
        ["Names shared by different stats on the same item class are omitted from HasExplicitMod conditions. Right-click to add/remove favourite."] = ("Общие названия для разных статов на одном классе предметов исключены из условий HasExplicitMod. Правый клик — добавить/убрать из избранного.", "同一物品类别上不同属性共用的名称已从 HasExplicitMod 条件中省略。右键点击添加/移除收藏。"),
        ["Style actions apply to SHOW rules; switch the action to SHOW on the Type tab."] = ("Действия стиля применяются к правилам SHOW; переключите действие на SHOW на вкладке «Тип».", "样式操作适用于 SHOW 规则；请在“类型”标签页将动作切换为 SHOW。"),
        ["Font size"] = ("Размер шрифта", "字体大小"),
        ["Text color"] = ("Цвет текста", "文字颜色"),
        ["Border color"] = ("Цвет рамки", "边框颜色"),
        ["Background color"] = ("Цвет фона", "背景颜色"),
        ["Minimap icon"] = ("Иконка миникарты", "小地图图标"),
        ["Effect"] = ("Эффект", "特效"),
        ["Temp"] = ("Врем.", "临时"),
        ["Alert sound"] = ("Звук оповещения", "提示音"),
        ["id"] = ("ID", "ID"),
        ["volume"] = ("громкость", "音量"),
        ["Reset style"] = ("Сбросить стиль", "重置样式"),
        ["Small"] = ("Малая", "小"),
        ["Medium"] = ("Средняя", "中"),
        ["Large"] = ("Большая", "大"),
        ["Red"] = ("Красный", "红"),
        ["Green"] = ("Зелёный", "绿"),
        ["Blue"] = ("Синий", "蓝"),
        ["Brown"] = ("Коричневый", "棕"),
        ["White"] = ("Белый", "白"),
        ["Yellow"] = ("Жёлтый", "黄"),
        ["Cyan"] = ("Голубой", "青"),
        ["Grey"] = ("Серый", "灰"),
        ["Orange"] = ("Оранжевый", "橙"),
        ["Pink"] = ("Розовый", "粉"),
        ["Purple"] = ("Фиолетовый", "紫"),
        ["Circle"] = ("Круг", "圆"),
        ["Cross"] = ("Крест", "十字"),
        ["Diamond"] = ("Ромб", "菱形"),
        ["Hexagon"] = ("Шестиугольник", "六边形"),
        ["Kite"] = ("Кайт", "风筝"),
        ["Moon"] = ("Луна", "月亮"),
        ["Pentagon"] = ("Пятиугольник", "五边形"),
        ["Raindrop"] = ("Капля", "水滴"),
        ["Square"] = ("Квадрат", "方形"),
        ["Star"] = ("Звезда", "星形"),
        ["Triangle"] = ("Треугольник", "三角形"),
        ["UpsideDownHouse"] = ("Перевёрнутый дом", "倒屋"),
        ["Any tier"] = ("Любой тир", "任意阶级"),
        ["T1 only"] = ("Только T1", "仅 T1"),
        ["T{0} or better"] = ("T{0} или лучше", "T{0} 或更好"),
        ["1 (any)"] = ("1 (любой)", "1（任意）"),
        ["2+"] = ("2+", "2+"),
        ["3+"] = ("3+", "3+"),
        ["4+"] = ("4+", "4+"),
        ["Life"] = ("Жизнь", "生命"),
        ["Life Recovery"] = ("Восстановление жизни", "生命回复"),
        ["Energy Shield"] = ("Энергетический щит", "能量护盾"),
        ["Armour"] = ("Броня", "护甲"),
        ["Evasion"] = ("Уклонение", "闪避"),
        ["Block"] = ("Блок", "格挡"),
        ["Spell Suppression"] = ("Подавление заклинаний", "法术抑制"),
        ["Mana"] = ("Мана", "魔力"),
        ["Attributes"] = ("Характеристики", "属性"),
        ["Movement Speed"] = ("Скорость передвижения", "移动速度"),
        ["Any Resistance"] = ("Любое сопротивление", "任意抗性"),
        ["Fire Resistance"] = ("Сопротивление огню", "火焰抗性"),
        ["Cold Resistance"] = ("Сопротивление холоду", "冰霜抗性"),
        ["Lightning Resistance"] = ("Сопротивление молнии", "闪电抗性"),
        ["Chaos Resistance"] = ("Сопротивление хаосу", "混沌抗性"),
        ["Attack Speed"] = ("Скорость атаки", "攻击速度"),
        ["Cast Speed"] = ("Скорость сотворения", "施法速度"),
        ["Critical"] = ("Критический удар", "暴击"),
        ["Accuracy"] = ("Точность", "命中"),
        ["Item Rarity"] = ("Редкость предметов", "物品稀有度"),
        ["Physical Damage"] = ("Физический урон", "物理伤害"),
        ["Fire Damage"] = ("Урон от огня", "火焰伤害"),
        ["Cold Damage"] = ("Урон от холода", "冰霜伤害"),
        ["Lightning Damage"] = ("Урон от молнии", "闪电伤害"),
        ["Elemental Damage"] = ("Стихийный урон", "元素伤害"),
        ["Chaos Damage"] = ("Урон от хаоса", "混沌伤害"),
        ["Spell Damage"] = ("Урон заклинаний", "法术伤害"),
        ["Damage over Time"] = ("Урон со временем", "持续伤害"),
        ["Minions"] = ("Миньоны", "召唤物"),
        ["Gem Levels"] = ("Уровни камней", "宝石等级"),
        ["Added Spell Damage"] = ("Добавленный урон заклинаний", "附加法术伤害"),
        ["Increased Physical Damage"] = ("Повышенный физический урон", "提高物理伤害"),
        ["Added Physical Damage"] = ("Добавленный физический урон", "附加物理伤害"),
        ["Increased Fire Damage"] = ("Повышенный урон от огня", "提高火焰伤害"),
        ["Added Fire Damage"] = ("Добавленный урон от огня", "附加火焰伤害"),
        ["Increased Cold Damage"] = ("Повышенный урон от холода", "提高冰霜伤害"),
        ["Added Cold Damage"] = ("Добавленный урон от холода", "附加冰霜伤害"),
        ["Increased Lightning Damage"] = ("Повышенный урон от молнии", "提高闪电伤害"),
        ["Added Lightning Damage"] = ("Добавленный урон от молнии", "附加闪电伤害"),
        ["Increased Chaos Damage"] = ("Повышенный урон от хаоса", "提高混沌伤害"),
        ["Added Chaos Damage"] = ("Добавленный урон от хаоса", "附加混沌伤害"),
        ["Increased Elemental Damage"] = ("Повышенный стихийный урон", "提高元素伤害"),
        ["Added Elemental Damage"] = ("Добавленный стихийный урон", "附加元素伤害"),
        ["Critical Chance"] = ("Шанс крита", "暴击率"),
        ["Critical Multiplier"] = ("Множитель крита", "暴击伤害加成"),
        ["Elemental Resistance (any)"] = ("Стихийное сопр. (любое)", "元素抗性（任意）"),
        ["Minion Damage"] = ("Урон миньонов", "召唤物伤害"),
        ["Minion Attack/Cast Speed"] = ("Атака/сотворение миньонов", "召唤物攻击/施法速度"),
        ["Minion Life"] = ("Жизнь миньонов", "召唤物生命"),
        ["Minion Resistances"] = ("Сопротивления миньонов", "召唤物抗性"),
        ["Minion Critical"] = ("Крит миньонов", "召唤物暴击"),
        ["Minion Movement Speed"] = ("Передвижение миньонов", "召唤物移动速度"),
        ["Minion Defences"] = ("Защита миньонов", "召唤物防御"),
        ["Minion Gem Levels"] = ("Уровни камней миньонов", "召唤物宝石等级"),
        ["Minion Misc"] = ("Прочие моды миньонов", "召唤物其他"),
        ["Minion Added Physical"] = ("Доб. физ. урон миньонов", "召唤物附加物理伤害"),
        ["Minion Added Fire"] = ("Доб. урон огня миньонов", "召唤物附加火焰伤害"),
        ["Minion Added Cold"] = ("Доб. урон холода миньонов", "召唤物附加冰霜伤害"),
        ["Minion Added Lightning"] = ("Доб. урон молнии миньонов", "召唤物附加闪电伤害"),
        ["Minion Added Chaos"] = ("Доб. урон хаоса миньонов", "召唤物附加混沌伤害"),
        ["Custom / Other"] = ("Пользовательские / прочие", "自定义 / 其他"),
        ["Ward"] = ("Оберег", "结界"),
        ["Show 6-link body armour"] = ("Показать броню на 6 связок", "显示 6 连胸甲"),
        ["Show RGB body armour"] = ("Показать броню RGB", "显示 RGB 胸甲"),
        ["Show T1 life body armour"] = ("Показать броню T1 жизни", "显示 T1 生命胸甲"),
        ["Show ilvl 84+ rare body armour"] = ("Показать редкую броню 84+", "显示 84+ 稀有胸甲"),
        ["Show influenced body armour"] = ("Показать броню с влиянием", "显示带势力的胸甲"),
        ["Show T14+ maps"] = ("Показать карты T14+", "显示 T14+ 地图"),
        ["Show unid rare rings/amulets"] = ("Показать неопознанные редкие кольца/амулеты", "显示未鉴定稀有戒指/项链"),
        ["Show enchanted helmets"] = ("Показать зачарованные шлемы", "显示附魔头盔"),
        ["Hide normal body armour"] = ("Скрыть обычную броню", "隐藏普通胸甲"),
        ["Show T1 life + two resists body armour"] = ("Показать броню T1 жизни + 2 сопротивления", "显示 T1 生命 + 双抗胸甲"),
        ["Show T16+ maps"] = ("Показать карты T16+", "显示 T16+ 地图"),
        ["Show 20/20 gems"] = ("Показать камни 20/20", "显示 20/20 宝石"),
        ["Show currency"] = ("Показать валюту", "显示通货"),
        ["Show rare ilvl 84+ jewels"] = ("Показать редкие самоцветы 84+", "显示 84+ 稀有珠宝"),
        ["Show 4-white-socket body armour"] = ("Показать броню с 4 белыми сокетами", "显示 4 白孔胸甲"),
        ["Show T1 life + 2+ resists body armour"] = ("Показать броню T1 жизни + 2+ сопротивления", "显示 T1 生命 + 2+ 抗性胸甲"),
        ["Show 90%+ defence body armour"] = ("Показать броню с защитой 90%+", "显示 90%+ 防御胸甲"),
        ["Show 6-links"] = ("Показать 6-линк", "显示 6 连"),
        ["Show RGB sockets"] = ("Показать сокеты RGB", "显示 RGB 插槽"),
        ["Show uniques"] = ("Показать уникальные", "显示传奇"),
        ["Hide normal items"] = ("Скрыть обычные предметы", "隐藏普通物品"),
        ["Show influenced rares"] = ("Показать редкие с влиянием", "显示带势力稀有"),
        ["Show fractured items"] = ("Показать расколотые предметы", "显示分裂物品"),
        ["Show ilvl 86+ rares"] = ("Показать редкие 86+", "显示 86+ 稀有"),
        ["Show replica uniques"] = ("Показать реплики уникальных", "显示复制品传奇"),
        ["Show blighted maps"] = ("Показать заражённые карты", "显示菌潮地图"),
        ["Show 60+ memory strands"] = ("Показать 60+ нитей памяти", "显示 60+ 记忆丝缕"),
        ["Show 2 corrupted mods"] = ("Показать 2 заражённых мода", "显示 2 条腐化词缀"),
        ["Server customizations: {0}"] = ("Данные на сервере: {0}", "服务器自定义数据：{0}"),
        ["No customizations saved on the server for this account."] = ("Для этого аккаунта нет сохранённых настроек на сервере.", "此账号在服务器上没有已保存的自定义数据。"),
        ["Server download failed: {0}"] = ("Ошибка загрузки с сервера: {0}", "服务器下载失败：{0}"),
        ["Export failed: {0}"] = ("Ошибка экспорта: {0}", "导出失败：{0}"),
        ["No customizations.export.json found in mod data."] = ("В данных мода нет customizations.export.json.", "模组数据中没有 customizations.export.json。"),
        ["Import failed: {0}"] = ("Ошибка импорта: {0}", "导入失败：{0}"),
        ["Clipboard is unavailable."] = ("Буфер обмена недоступен.", "剪贴板不可用。"),
        ["Clipboard is empty."] = ("Буфер обмена пуст.", "剪贴板为空。"),
        ["Clipboard has no JSON text."] = ("В буфере обмена нет JSON-текста.", "剪贴板中没有 JSON 文本。"),
        ["Clipboard read failed: {0}"] = ("Ошибка чтения буфера обмена: {0}", "读取剪贴板失败：{0}"),
        ["Clipboard copy failed: {0}"] = ("Ошибка копирования в буфер обмена: {0}", "复制到剪贴板失败：{0}"),
        ["Paste failed: {0}"] = ("Ошибка вставки: {0}", "粘贴失败：{0}"),
        ["Exported rules to customizations.export.json"] = ("Правила экспортированы в customizations.export.json", "规则已导出到 customizations.export.json"),
        ["Copied customizations JSON to clipboard."] = ("JSON настроек скопирован в буфер обмена.", "自定义 JSON 已复制到剪贴板。"),
        ["Copied {0} to clipboard."] = ("{0} скопировано в буфер обмена.", "已将{0}复制到剪贴板。"),
        ["Imported {0} rule(s) from {1}."] = ("Импортировано правил: {0} ({1}).", "已从 {1} 导入 {0} 条规则。"),
        ["the server"] = ("сервер", "服务器"),
        ["clipboard"] = ("буфер обмена", "剪贴板"),
        ["rule text"] = ("текст правила", "规则文本"),
        ["quick rule"] = ("быстрое правило", "快速规则"),
        ["rule #{0}"] = ("правило #{0}", "规则 #{0}"),
        ["Profile name is empty."] = ("Имя профиля пустое.", "配置名称为空。"),
        ["Profile '{0}' was not found."] = ("Профиль «{0}» не найден.", "未找到配置“{0}”。"),
        ["Profile '{0}' already exists."] = ("Профиль «{0}» уже существует.", "配置“{0}”已存在。"),
        ["Saved profile '{0}'."] = ("Профиль «{0}» сохранён.", "已保存配置“{0}”。"),
        ["Profile save failed: {0}"] = ("Ошибка сохранения профиля: {0}", "保存配置失败：{0}"),
        ["Loaded profile '{0}'."] = ("Профиль «{0}» загружен.", "已加载配置“{0}”。"),
        ["Profile load failed: {0}"] = ("Ошибка загрузки профиля: {0}", "加载配置失败：{0}"),
        ["Deleted profile '{0}'."] = ("Профиль «{0}» удалён.", "已删除配置“{0}”。"),
        ["Profile delete failed: {0}"] = ("Ошибка удаления профиля: {0}", "删除配置失败：{0}"),
        ["Copied profile '{0}' to '{1}'."] = ("Профиль «{0}» скопирован в «{1}».", "已将配置“{0}”复制为“{1}”。"),
        ["Profile copy failed: {0}"] = ("Ошибка копирования профиля: {0}", "复制配置失败：{0}"),
        ["Renamed profile '{0}' to '{1}'."] = ("Профиль «{0}» переименован в «{1}».", "已将配置“{0}”重命名为“{1}”。"),
        ["Profile rename failed: {0}"] = ("Ошибка переименования профиля: {0}", "重命名配置失败：{0}"),
        ["Template name is empty."] = ("Имя шаблона пустое.", "模板名称为空。"),
        ["Template name is longer than {0} characters."] = ("Имя шаблона длиннее {0} символов.", "模板名称超过 {0} 个字符。"),
        ["Template text is empty."] = ("Текст шаблона пустой.", "模板文本为空。"),
        ["Template text is longer than {0} characters."] = ("Текст шаблона длиннее {0} символов.", "模板文本超过 {0} 个字符。"),
        ["Template '{0}' was not found."] = ("Шаблон «{0}» не найден.", "未找到模板“{0}”。"),
        ["Template '{0}' already exists."] = ("Шаблон «{0}» уже существует.", "模板“{0}”已存在。"),
        ["Saved template '{0}'."] = ("Шаблон «{0}» сохранён.", "已保存模板“{0}”。"),
        ["Template save failed: {0}"] = ("Ошибка сохранения шаблона: {0}", "保存模板失败：{0}"),
        ["Saved template is not a quick rule."] = ("Сохранённый шаблон не является быстрым правилом.", "保存的模板不是快速规则。"),
        ["Deleted template '{0}'."] = ("Шаблон «{0}» удалён.", "已删除模板“{0}”。"),
        ["Template delete failed: {0}"] = ("Ошибка удаления шаблона: {0}", "删除模板失败：{0}"),
        ["Copied template '{0}' to '{1}'."] = ("Шаблон «{0}» скопирован в «{1}».", "已将模板“{0}”复制为“{1}”。"),
        ["Template copy failed: {0}"] = ("Ошибка копирования шаблона: {0}", "复制模板失败：{0}"),
        ["Renamed template '{0}' to '{1}'."] = ("Шаблон «{0}» переименован в «{1}».", "已将模板“{0}”重命名为“{1}”。"),
        ["Template rename failed: {0}"] = ("Ошибка переименования шаблона: {0}", "重命名模板失败：{0}"),
        ["Added favourite mod group."] = ("Группа модов добавлена в избранное.", "已添加收藏词缀分组。"),
        ["Removed favourite mod group."] = ("Группа модов убрана из избранного.", "已移除收藏词缀分组。"),
        ["Saving picker preferences failed: {0}"] = ("Ошибка сохранения настроек выбора: {0}", "保存选择器偏好失败：{0}"),
        ["Waiting for the server bridge handshake; try again in a moment."] = ("Ожидание рукопожатия моста сервера; попробуйте ещё раз чуть позже.", "正在等待服务器桥接握手；请稍后再试。"),
        ["{0}: minimum is greater than maximum."] = ("{0}: минимум больше максимума.", "{0}：最小值大于最大值。"),
        ["Minion added damage mods require base {0}."] = ("Моды миньонов на добавленный урон требуют базу {0}.", "召唤物附加伤害词缀需要基底 {0}。"),
        ["SocketGroup needs {0} linked sockets but LinkedSockets maximum is {1}."] = ("SocketGroup требует {0} связанных сокетов, но максимум LinkedSockets — {1}.", "SocketGroup 需要 {0} 个连接插槽，但 LinkedSockets 最大值为 {1}。"),
        ["SocketGroup needs {0} sockets but Sockets maximum is {1}."] = ("SocketGroup требует {0} сокетов, но максимум Sockets — {1}.", "SocketGroup 需要 {0} 个插槽，但 Sockets 最大值为 {1}。"),
        ["Socket colors need {0} sockets but Sockets maximum is {1}."] = ("Цвета сокетов требуют {0} сокетов, но максимум Sockets — {1}.", "插槽颜色需要 {0} 个插槽，但 Sockets 最大值为 {1}。"),
        ["Not enough mod names for {0}: need {1}+, found {2}."] = ("Недостаточно названий модов для «{0}»: нужно {1}+, найдено {2}.", "“{0}”的词缀名称不足：需要 {1}+，找到 {2} 个。"),
        ["Pick a class or type a base name first."] = ("Сначала выберите класс или введите название базы.", "请先选择类别或输入基底名称。"),
        ["Linked sockets minimum is greater than Sockets maximum."] = ("Минимум связанных сокетов больше максимума сокетов.", "连接插槽最小值大于插槽最大值。"),
        ["Pick an item class supported by the explicit mod filter."] = ("Выберите класс предметов, поддерживаемый фильтром явных модов.", "请选择显式词缀过滤器支持的物品类别。"),
        ["Base energy shield"] = ("Базовый энергощит", "基础能量护盾"),
        ["Base defence %"] = ("Базовый % защиты", "基础防御 %"),
        ["Searing Exarch implicits"] = ("Имплиситы Пылающего Экзарха", "焚界者基底属性"),
        ["Eater of Worlds implicits"] = ("Имплиситы Пожирателя Миров", "噬界者基底属性"),
        ["any tier"] = ("любой тир", "任意阶级"),
        ["ExplicitMod: {0}"] = ("Явные моды: {0}", "固定词缀：{0}"),
        ["Style: {0}"] = ("Стиль: {0}", "样式：{0}"),
        ["font {0}"] = ("шрифт {0}", "字体 {0}"),
        ["text {0}"] = ("текст {0}", "文字 {0}"),
        ["border {0}"] = ("рамка {0}", "边框 {0}"),
        ["bg {0}"] = ("фон {0}", "背景 {0}"),
        ["minimap"] = ("миникарта", "小地图"),
        ["effect"] = ("эффект", "特效"),
        ["sound {0}"] = ("звук {0}", "声音 {0}"),
        ["(need {0}+)"] = (" (нужно {0}+)", "（需要 {0}+）"),
        ["Alt+Shift+F  toggle   |   /filters   /filter follow <id>   |   Tab / Enter   |   /filter sync"] = ("Alt+Shift+F  открыть/закрыть   |   /filters   /filter follow <id>   |   Tab / Enter   |   /filter sync", "Alt+Shift+F  切换   |   /filters   /filter follow <id>   |   Tab / Enter   |   /filter sync"),
        ["Corrupted mods"] = ("Заражённые моды", "腐化词缀"),
        ["Filter"] = ("Фильтр", "过滤器"),
        ["Filters"] = ("Фильтры", "过滤器"),
        ["Minion Ailments"] = ("Аилменты миньонов", "召唤物异常状态"),
        ["Minion Poison"] = ("Яд миньонов", "召唤物中毒"),
        ["Minion Ignite"] = ("Поджог миньонов", "召唤物点燃"),
        ["Minion Bleed"] = ("Кровотечение миньонов", "召唤物流血"),
        ["Spell Gem Levels"] = ("Уровни камней заклинаний", "法术宝石等级"),
        ["Socketed Gem Levels"] = ("Уровни вставленных камней", "插槽宝石等级"),
        ["Elemental Gem Levels"] = ("Уровни элементальных камней", "元素宝石等级"),
        ["Chaos Gem Levels"] = ("Уровни камней хаоса", "混沌宝石等级"),
        ["Physical Gem Levels"] = ("Уровни физических камней", "物理宝石等级"),
        ["Attack Gem Levels"] = ("Уровни атакующих камней", "攻击宝石等级"),
        ["Support & Aura Gem Levels"] = ("Уровни камней поддержки и аур", "辅助与光环宝石等级"),
        ["Gem type"] = ("Тип камня", "宝石类型"),
        ["All gems"] = ("Все камни", "所有宝石"),
        ["Adds BaseType for the chosen gem category."] = ("Добавляет BaseType для выбранной категории камней.", "为所选宝石类别添加 BaseType。"),
        ["Gem type: {0}"] = ("Тип камня: {0}", "宝石类型：{0}"),
        ["Pick a valid gem type."] = ("Выберите корректный тип камня.", "请选择有效的宝石类型。"),
        ["OR requires count 1 (any) on combined mods."] = ("ИЛИ поддерживается только для условий со счётчиком 1 (любой).", "OR 仅支持计数为 1（任意）的组合词缀。"),
        ["AND"] = ("И", "且"),
        ["OR"] = ("ИЛИ", "或"),
        ["AND = all mods; OR = any of the linked mods (count 1)."] = ("И = все моды; ИЛИ = любой из связанных модов (счётчик 1).", "且 = 满足所有词缀；或 = 满足所连接词缀中的任意一个（计数 1）。"),
        ["Minion"] = ("Миньоны", "召唤物"),
        ["Golem"] = ("Голем", "魔像"),
        ["Aura"] = ("Аура", "光环"),
        ["Curse"] = ("Проклятие", "诅咒"),
        ["Herald"] = ("Глашатай", "先驱"),
        ["Warcry"] = ("Боевой клич", "战吼"),
        ["Totem"] = ("Тотем", "图腾"),
        ["Trap"] = ("Ловушка", "陷阱"),
        ["Mine"] = ("Мина", "地雷"),
        ["Brand"] = ("Клеймо", "烙印"),
        ["Banner"] = ("Знамя", "战旗"),
        ["Guard"] = ("Защита", "守护"),
        ["Link"] = ("Связь", "链接"),
        ["Blink"] = ("Рывок", "闪现"),
        ["Vaal"] = ("Ваал", "瓦尔"),
        ["Spell"] = ("Заклинание", "法术"),
        ["Attack"] = ("Атака", "攻击"),
        ["Bow"] = ("Лук", "弓"),
        ["Melee"] = ("Ближний бой", "近战"),
        ["Projectile"] = ("Снаряд", "投射物"),
        ["Fire"] = ("Огонь", "火焰"),
        ["Cold"] = ("Холод", "冰霜"),
        ["Lightning"] = ("Молния", "闪电"),
        ["Chaos"] = ("Хаос", "混沌"),
        ["Physical"] = ("Физический", "物理"),
        ["Elemental"] = ("Стихийный", "元素"),
        ["Support"] = ("Поддержка", "辅助"),
        ["Channelling"] = ("Поддержание", "持续吟唱"),
        ["Duration"] = ("Длительность", "持续时间"),
        ["Area of Effect"] = ("Область действия", "范围效果"),
        ["Orb"] = ("Сфера", "球体"),
        ["Mark"] = ("Метка", "标记"),
        ["Hex"] = ("Чары", "咒术"),
        ["Travel"] = ("Перемещение", "位移"),
        ["Movement"] = ("Движение", "移动"),
        ["Retaliation"] = ("Возмездие", "反击"),
        ["Slam"] = ("Слэм", "重击"),
        ["Strike"] = ("Удар", "打击"),
        ["Nova"] = ("Нова", "新星"),
        ["Ring Minion Mods"] = ("Моды миньонов для колец", "戒指召唤物词缀"),
        ["Wand Minion Mods"] = ("Моды миньонов для жезлов", "法杖召唤物词缀"),
        ["Focus Minion Mods"] = ("Моды миньонов для фокусов", "聚灵盾召唤物词缀"),
        ["Cluster Jewel Minion Mods"] = ("Моды миньонов кластерных самоцветов", "星团珠宝召唤物词缀"),
        ["Shaper Affixes"] = ("Аффиксы Шейпера", "塑界者词缀"),
        ["Elder Affixes"] = ("Аффиксы Древнего", "裂界者词缀"),
        ["Crusader Affixes"] = ("Аффиксы Крестоносца", "圣宗词缀"),
        ["Redeemer Affixes"] = ("Аффиксы Искупительницы", "救赎者词缀"),
        ["Hunter Affixes"] = ("Аффиксы Охотника", "狩猎者词缀"),
        ["Warlord Affixes"] = ("Аффиксы Полководца", "督军词缀"),
        ["Base-scoped mod groups require the same base type."] = ("Группы модов с привязкой к базе требуют один и тот же тип базы.", "限定基底的词缀分组需要相同的基底类型。"),
        ["Selected mod groups only roll on: {0}."] = ("Выбранные группы модов могут появляться только на: {0}.", "所选词缀分组只会出现在：{0}。"),
        ["Selected mod groups require influence: {0}."] = ("Выбранные группы модов требуют влияние: {0}.", "所选词缀分组需要影响：{0}。"),
        ["Influence-scoped group: {0}; quick rules add HasInfluence automatically."] = ("Группа с привязкой к влиянию: {0}; быстрые правила сами добавляют HasInfluence.", "受影响的词缀分组：{0}；快速规则会自动添加 HasInfluence。"),
        ["Show 4+ link body armour"] = ("Показать броню с 4+ связями", "显示 4+ 连接胸甲"),
        ["Show movement speed boots"] = ("Показать обувь со скоростью передвижения", "显示移动速度鞋子"),
        ["Show rare helmets/gloves/boots ilvl 60+"] = ("Показать редкие шлемы/перчатки/ботинки 60+ ур.", "显示 60+ 物品等级稀有头盔/手套/鞋子"),
        ["Good Explicit Mods"] = ("??????? ????? ????", "??????"),
        ["Show 2+ good explicit body armour"] = ("???????? ????? ? 2+ ???????? ?????? ??????", "?? 2+ ????????"),
        ["Hover a ground or inventory item to test this rule."] = ("Наведите на предмет на земле или в инвентаре, чтобы проверить правило.", "将鼠标悬停在地面或物品栏中的物品上以测试规则。"),
    };
}
