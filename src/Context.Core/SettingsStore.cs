using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Context;

/// <summary><c>settings.json</c> can't be read, isn't valid JSON or holds a bad value; it is never overwritten then.</summary>
internal sealed class SettingsStoreException : IOException
{
    public SettingsStoreException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>
/// The new <c>settings.json</c> would be over <see cref="SettingsStore.MaxBytes"/>, so it would read as broken; nothing
/// was written.
/// </summary>
internal sealed class SettingsTooLargeException : IOException
{
    public SettingsTooLargeException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// The desktop colour theme (job 341): follow the OS, or always light or dark; or Cream (job 575), a dark frame with
/// light cards.
/// </summary>
internal enum AppTheme
{
    /// <summary>Follow the OS colour scheme.</summary>
    System,

    /// <summary>Always light.</summary>
    Light,

    /// <summary>Always dark.</summary>
    Dark,

    /// <summary>A near-black frame with warm off-white cards (job 575).</summary>
    Cream,
}

/// <summary>
/// A saved search: its <see cref="Name"/> as shown in the sidebar and its <see cref="Query"/> (full-text text or a
/// tag filter), both raw outside text.
/// </summary>
internal sealed record SavedSearch
{
    public SavedSearch(string name, string query)
    {
        Name = name;
        Query = query;
    }

    /// <summary>The name, normalized (<see cref="SavedSearches.NormalizeName"/>).</summary>
    public string Name { get; }

    /// <summary>The query as typed, trimmed.</summary>
    public string Query { get; }

    /// <summary>
    /// Both values, for the desktop sidebar: Context.Desktop never names a <c>.Query</c> member (a source rule that
    /// keeps the calendar link's text unread).
    /// </summary>
    public void Deconstruct(out string name, out string query)
    {
        name = Name;
        query = Query;
    }

    /// <summary>Only the type name: the contents are raw outside text.</summary>
    public override string ToString() => nameof(SavedSearch);
}

/// <summary>The rules for saved searches, shared by <see cref="SettingsStore"/> and the desktop actions.</summary>
internal static class SavedSearches
{
    /// <summary>The most characters a name may have after normalizing.</summary>
    public const int MaxNameLength = 50;

    /// <summary>The most saved searches.</summary>
    public const int MaxCount = 50;

    /// <summary>
    /// The name trimmed with whitespace runs collapsed to one space; <c>null</c> when that is empty, longer than
    /// <see cref="MaxNameLength"/> or holds a control or format character (bidi marks, zero-width characters) or a lone surrogate.
    /// </summary>
    public static string? NormalizeName(string name)
    {
        string normalized = TagParser.CollapseWhitespace(name);
        if (normalized.Length == 0 || normalized.Length > MaxNameLength || normalized.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format)
            || HasLoneSurrogate(normalized))
        {
            return null;
        }

        return normalized;
    }

    // A lone surrogate isn't text and would be written as a six-byte escape.
    private static bool HasLoneSurrogate(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(text[i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when the trimmed <paramref name="query"/> can be saved. A text that starts with <c>#</c> or <c>not #</c>
    /// (<see cref="TagFilter.StartsWithHash"/>) must parse as a tag filter, a lone work item number <c>#&lt;n&gt;</c>
    /// included, and have at most <see cref="TagFilterView.MaxQueryLength"/> characters. Any other text needs
    /// <see cref="SearchView.MinQueryLength"/> to <see cref="SearchView.MaxQueryLength"/> characters. That covers a text
    /// starting with <c>AB#&lt;n&gt;</c> even when it doesn't parse as a filter: it could be saved as full text before
    /// work item terms existed, and refusing it now would make the whole settings file unreadable.
    /// </summary>
    public static bool IsValidQuery(string query)
    {
        string trimmed = query.Trim();
        if (TagFilter.StartsWithHash(trimmed))
        {
            return trimmed.Length <= TagFilterView.MaxQueryLength && TagFilter.TryParse(trimmed, out _, out _);
        }

        return trimmed.Length >= SearchView.MinQueryLength && trimmed.Length <= SearchView.MaxQueryLength;
    }

    /// <summary>
    /// True when every entry has a normalized valid name and a valid query, no two names are equal ignoring case and
    /// there are at most <see cref="MaxCount"/>.
    /// </summary>
    public static bool IsValidList(IReadOnlyList<SavedSearch> searches)
    {
        if (searches.Count > MaxCount)
        {
            return false;
        }

        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (SavedSearch search in searches)
        {
            if (SavedSearches.NormalizeName(search.Name) != search.Name
                || !IsValidQuery(search.Query)
                || !names.Add(search.Name))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>Why a repository folder can't be added (<see cref="Repositories.CheckAdd"/>).</summary>
internal enum RepositoryCheck
{
    /// <summary>The folder can be added.</summary>
    Ok,

    /// <summary>Nothing was typed.</summary>
    Blank,

    /// <summary>The path is not absolute (fully qualified).</summary>
    Relative,

    /// <summary>The path is over <see cref="Repositories.MaxPathLength"/> characters or holds a control character.</summary>
    TooLong,

    /// <summary>No directory exists at the path.</summary>
    Missing,

    /// <summary>The folder is already in the list (ignoring case).</summary>
    Duplicate,

    /// <summary>The list already holds <see cref="Repositories.MaxCount"/> folders.</summary>
    Full,
}

/// <summary>
/// The rules for the repository folders in <c>settings.json</c> (job 280): each entry trimmed, fully qualified, at most
/// <see cref="MaxPathLength"/> characters without control characters, distinct ignoring case, at most
/// <see cref="MaxCount"/> entries. Only <see cref="CheckAdd"/> checks that the folder exists.
/// </summary>
internal static class Repositories
{
    /// <summary>The most repository folders.</summary>
    public const int MaxCount = 20;

    /// <summary>The longest repository folder path.</summary>
    public const int MaxPathLength = 400;

    /// <summary>True for a stored entry's shape: trimmed, fully qualified, 1 to 400 characters, no control characters.</summary>
    public static bool IsValidStored(string folder) =>
        folder.Length > 0
        && folder.Length <= MaxPathLength
        && string.Equals(folder, folder.Trim(), StringComparison.Ordinal)
        && !folder.Any(char.IsControl)
        && Path.IsPathFullyQualified(folder);

    /// <summary>True when every entry has the stored shape, no two are equal ignoring case and there are at most 20.</summary>
    public static bool IsValidList(IReadOnlyList<string> folders) =>
        folders.Count <= MaxCount
        && folders.All(IsValidStored)
        && folders.Distinct(StringComparer.OrdinalIgnoreCase).Count() == folders.Count;

    /// <summary>
    /// Checks the typed <paramref name="typed"/> (trimmed into <paramref name="folder"/>) against the rules and the
    /// list <paramref name="current"/>, in this order: blank, too long, relative, missing, duplicate, full.
    /// </summary>
    public static RepositoryCheck CheckAdd(IReadOnlyList<string> current, string? typed, out string folder)
    {
        folder = (typed ?? string.Empty).Trim();
        if (folder.Length == 0)
        {
            return RepositoryCheck.Blank;
        }

        if (folder.Length > MaxPathLength || folder.Any(char.IsControl))
        {
            return RepositoryCheck.TooLong;
        }

        if (!Path.IsPathFullyQualified(folder))
        {
            return RepositoryCheck.Relative;
        }

        if (!Directory.Exists(folder))
        {
            return RepositoryCheck.Missing;
        }

        string candidate = folder;
        if (current.Any(f => string.Equals(f, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            return RepositoryCheck.Duplicate;
        }

        return current.Count >= MaxCount ? RepositoryCheck.Full : RepositoryCheck.Ok;
    }
}

/// <summary>
/// A board (job 242): the tag whose notes and note todos it shows and its columns in order, both normalized
/// (<see cref="TagIndex.NormalizeTag"/>, lower-cased columns). Set by hand in <c>settings.json</c>; never written.
/// </summary>
internal sealed record BoardSetting
{
    public BoardSetting(string tag, IReadOnlyList<string> columns)
    {
        Tag = tag;
        Columns = columns;
    }

    /// <summary>The tag, normalized, without <c>#</c>.</summary>
    public string Tag { get; }

    /// <summary>The columns in settings order, lower-cased, distinct (<see cref="BoardView.NormalizeColumn"/>).</summary>
    public IReadOnlyList<string> Columns { get; }

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(BoardSetting);
}

/// <summary>How often the On this day banner shows at start (job 1005, <c>"onThisDay":{"banner":…}</c>).</summary>
internal enum OnThisDayBannerChoice
{
    /// <summary>Never at start; the top-bar button still opens it.</summary>
    Off,

    /// <summary>At the first start of the day (the default).</summary>
    Daily,

    /// <summary>At every start.</summary>
    Always,
}

/// <summary>The stored On this day setting: how often the banner shows and the day it last showed at start.</summary>
internal sealed record OnThisDaySetting
{
    public OnThisDaySetting(OnThisDayBannerChoice banner, DateOnly? lastShown)
    {
        Banner = banner;
        LastShown = lastShown;
    }

    /// <summary>How often the banner shows at start.</summary>
    public OnThisDayBannerChoice Banner { get; }

    /// <summary>The day a daily banner was last offered, or <c>null</c> when none is stored.</summary>
    public DateOnly? LastShown { get; }
}

/// <summary>The stored backup setting (job 1079): the chosen folder and the time of the last complete backup.</summary>
internal sealed record BackupSetting
{
    public BackupSetting(string folder, DateTime? lastUtc)
    {
        Folder = folder;
        LastUtc = lastUtc;
    }

    /// <summary>The chosen folder's full path, raw; whether it exists is not checked.</summary>
    public string Folder { get; }

    /// <summary>When the last backup was made (UTC, whole seconds), or <c>null</c> before the first one.</summary>
    public DateTime? LastUtc { get; }

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(BackupSetting);
}

/// <summary>
/// <c>&lt;root&gt;/settings.json</c>: <c>{"savedSearches":[{"name":"…","query":"…"}]</c>, <c>"outlook":{"enabled":true|false}</c>, <c>"mailDigest":{"enabled":true|false}</c>, <c>"paste":{"fetchTitles":true|false}</c>, <c>"calls":{"notify":true|false}</c>,
/// <c>"onThisDay":{"banner":"off"|"daily"|"always","lastShown":"yyyy-MM-dd"}</c> and
/// <c>"boards":[{"tag":"…","columns":["…"]}]</c> (read only, see <see cref="ReadBoards"/>); job 992 adds
/// <c>"devOps":{"enabled":true|false,"url":"…"}</c> (<see cref="ReadDevOps"/>, never the token); job 1087 adds
/// <c>"ai":{"enabled":true|false,"model":"…"}</c> (<see cref="ReadAi"/>, never the key), and job 1094 to that section
/// <c>"budget":5</c> and <c>"prices":{"&lt;row&gt;":{"input":2,"output":10}}</c> (<see cref="ReadAiCosts"/>); job 1062 adds
/// <c>"changelog":{"lastSeen":"X.Y.Z"}</c> (<see cref="ReadChangelogSeen"/>); job 1079 adds
/// <c>"backup":{"folder":"…","last":"yyyy-MM-ddTHH:mm:ssZ"}</c> (<see cref="ReadBackup"/>); job 1092 adds
/// <c>"history":{"thinByAge":true|false}</c> (<see cref="ReadThinByAge"/>). Read through
/// <see cref="BoundedFile"/>; written as UTF-8 without BOM through a temp file and a move, keeping every other property
/// (an older <c>dayEnd</c> property is never read and stays as it is).
/// </summary>
internal sealed class SettingsStore
{
    /// <summary>The settings file's name in the root.</summary>
    public const string FileName = "settings.json";

    /// <summary>The largest settings file that is read (64 KiB).</summary>
    public const long MaxBytes = 64 * 1024;

    private const string SavedSearchesKey = "savedSearches";
    private const string NameKey = "name";
    private const string QueryKey = "query";
    private const string OutlookKey = "outlook";
    private const string EnabledKey = "enabled";
    private const string MailDigestKey = "mailDigest";
    private const string FlaggedMailKey = "flaggedMail";
    private const string PasteKey = "paste";
    private const string FetchTitlesKey = "fetchTitles";
    private const string CallsKey = "calls";
    private const string NotifyKey = "notify";
    private const string BoardsKey = "boards";
    private const string TagKey = "tag";
    private const string ColumnsKey = "columns";
    private const string ScreenshotsKey = "screenshots";
    private const string FolderKey = "folder";
    private const string RepositoriesKey = "repositories";
    private const string AppearanceKey = "appearance";
    private const string ThemeKey = "theme";
    private const string SidebarsKey = "sidebars";
    private const string SidebarFoldsKey = "sidebarFolds";
    private const string SplitKey = "split";
    private const string DividerKey = "divider";
    private const string LeftKey = "left";
    private const string RightKey = "right";
    private const string LeftPagesKey = "leftPages";
    private const string RightPagesKey = "rightPages";
    private const string PagesKey = "pages";
    private const string PageKey = "page";
    private const string SubjectKey = "subject";
    private const string DayKey = "day";
    private const string WidthKey = "width";
    private const string CollapsedKey = "collapsed";
    private const string KeyBindingsKey = "keyBindings";
    private const string OnThisDayKey = "onThisDay";
    private const string BannerKey = "banner";
    private const string LastShownKey = "lastShown";
    private const string DevOpsKey = "devOps";
    private const string AiKey = "ai";
    private const string ModelKey = "model";
    private const string BudgetKey = "budget";
    private const string PricesKey = "prices";
    private const string InputKey = "input";
    private const string OutputKey = "output";
    private const string UrlKey = "url";
    private const string ChangelogKey = "changelog";
    private const string LastSeenKey = "lastSeen";
    private const string BackupKey = "backup";
    private const string LastKey = "last";
    private const string HistoryKey = "history";
    private const string ThinByAgeKey = "thinByAge";
    private const string LastFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    /// <summary>The longest screenshot folder path.</summary>
    public const int MaxScreenshotFolderLength = 1024;

    /// <summary>The most boards.</summary>
    public const int MaxBoards = 50;

    /// <summary>The most columns of one board.</summary>
    public const int MaxColumns = 12;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string root;

    public SettingsStore(string root)
    {
        this.root = root;
    }

    /// <summary>The settings file's path.</summary>
    public string FilePath => Path.Combine(root, FileName);

    /// <summary>
    /// The saved searches in saved order; a missing file or <c>savedSearches</c> property gives an empty list. Names
    /// come back normalized (<see cref="SavedSearches.NormalizeName"/>). Throws <see cref="SettingsStoreException"/>
    /// when the file can't be read, or <c>savedSearches</c> isn't an array of at most <see cref="SavedSearches.MaxCount"/>
    /// objects with exactly a string <c>name</c> and <c>query</c> that keep the rules (a valid name, a valid query,
    /// no two names equal ignoring case).
    /// </summary>
    public IReadOnlyList<SavedSearch> ReadSavedSearches() => SavedSearchesOf(ReadRoot());

    /// <summary>
    /// Writes <paramref name="searches"/> as <c>savedSearches</c>, in order, keeping every other property, creating
    /// the root folder if needed. Throws <see cref="ArgumentException"/> for a list that breaks the rules. Reads the
    /// file again first and throws <see cref="SettingsStoreException"/> (writing nothing) when it is broken, its
    /// <c>savedSearches</c> included; throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/>
    /// when it can't be written, <see cref="SettingsTooLargeException"/> (writing nothing) when the file would be over
    /// <see cref="MaxBytes"/>.
    /// </summary>
    public void SaveSavedSearches(IReadOnlyList<SavedSearch> searches)
    {
        if (!SavedSearches.IsValidList(searches))
        {
            throw new ArgumentException("Bad saved searches.", nameof(searches));
        }

        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        JsonArray array = [];
        foreach (SavedSearch search in searches)
        {
            array.Add(new JsonObject { [NameKey] = search.Name, [QueryKey] = search.Query });
        }

        document[SavedSearchesKey] = array;
        Write(document);
    }

    /// <summary>
    /// True when <c>outlook</c> is exactly <c>{"enabled":true}</c>. A missing file or section, or any other value
    /// (another property, a non-boolean <c>enabled</c>, no object), counts as off. Throws
    /// <see cref="SettingsStoreException"/> only when the file itself can't be read or isn't a JSON object.
    /// </summary>
    public bool ReadOutlook() => OutlookOf(ReadRoot()) ?? false;

    internal static bool ReadOutlook(FileStream file) => OutlookOf(ParseRoot(BoundedFile.Read(file, MaxBytes))) ?? false;

    /// <summary>
    /// Writes <c>"outlook":{"enabled":<paramref name="enabled"/>}</c>, replacing whatever <c>outlook</c> held and
    /// keeping every other property, creating the root folder if needed. Reads the file again first and throws
    /// <see cref="SettingsStoreException"/> (writing nothing) when it is broken, its
    /// <c>savedSearches</c> included; throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/>
    /// when it can't be written, <see cref="SettingsTooLargeException"/> (writing nothing) when the file would be over
    /// <see cref="MaxBytes"/>.
    /// </summary>
    public void SaveOutlook(bool enabled)
    {
        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        document[OutlookKey] = new JsonObject { [EnabledKey] = enabled };
        Write(document);
    }

    /// <summary>
    /// True when <c>mailDigest</c> is exactly <c>{"enabled":true}</c> (job 286: the Mail digest may read the Inbox when
    /// the user clicks Read mail). A missing file or section, or any other value, counts as off. Throws
    /// <see cref="SettingsStoreException"/> only when the file itself can't be read or isn't a JSON object.
    /// </summary>
    public bool ReadMailDigest() => FlagOf(ReadRoot(), MailDigestKey, EnabledKey) ?? false;

    /// <summary>
    /// Writes <c>"mailDigest":{"enabled":<paramref name="enabled"/>}</c>, replacing whatever <c>mailDigest</c> held and
    /// keeping every other property, creating the root folder if needed. Throws like <see cref="SaveOutlook"/>.
    /// </summary>
    public void SaveMailDigest(bool enabled)
    {
        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        document[MailDigestKey] = new JsonObject { [EnabledKey] = enabled };
        Write(document);
    }

    /// <summary>
    /// True when <c>flaggedMail</c> is exactly <c>{"enabled":true}</c> (job 1004: flagged Inbox mail is added to the
    /// inbox). A missing file or section, or any other value, counts as off. Throws
    /// <see cref="SettingsStoreException"/> only when the file itself can't be read or isn't a JSON object; every caller
    /// reads that as off too.
    /// </summary>
    public bool ReadFlaggedMail() => FlagOf(ReadRoot(), FlaggedMailKey, EnabledKey) ?? false;

    /// <summary>
    /// Writes <c>"flaggedMail":{"enabled":<paramref name="enabled"/>}</c>, replacing whatever <c>flaggedMail</c> held
    /// and keeping every other property, creating the root folder if needed. Throws like <see cref="SaveOutlook"/>.
    /// </summary>
    public void SaveFlaggedMail(bool enabled)
    {
        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        document[FlaggedMailKey] = new JsonObject { [EnabledKey] = enabled };
        Write(document);
    }

    /// <summary>
    /// True when <c>paste</c> is exactly <c>{"fetchTitles":true}</c>: a pasted link's page may be downloaded for its
    /// title. A missing file or section, or any other value, counts as off. Throws <see cref="SettingsStoreException"/>
    /// only when the file itself can't be read or isn't a JSON object.
    /// </summary>
    public bool ReadFetchTitles() => FlagOf(ReadRoot(), PasteKey, FetchTitlesKey) ?? false;

    /// <summary>
    /// Writes <c>"paste":{"fetchTitles":<paramref name="enabled"/>}</c>, replacing whatever <c>paste</c> held and
    /// keeping every other property, creating the root folder if needed. Throws like <see cref="SaveOutlook"/>.
    /// </summary>
    public void SaveFetchTitles(bool enabled)
    {
        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        document[PasteKey] = new JsonObject { [FetchTitlesKey] = enabled };
        Write(document);
    }

    /// <summary>
    /// The Azure DevOps status setting (job 992): <c>devOps</c> as <c>{"enabled":true|false,"url":"…"}</c>. Enabled
    /// only when <c>enabled</c> is exactly <c>true</c>; the URL is the stored string (checked by its reader with
    /// <see cref="DevOpsUrl.TryParse"/>), or <c>null</c>. A missing file or section, or any other shape, gives off and
    /// no URL. The token is never part of it. Throws <see cref="SettingsStoreException"/> only when the file itself
    /// can't be read or isn't a JSON object.
    /// </summary>
    public (bool Enabled, string? Url) ReadDevOps() => DevOpsOf(ReadRoot());

    /// <summary>
    /// Writes <c>devOps.enabled</c>, keeping the stored URL and every other property. Throws like
    /// <see cref="SaveOutlook"/>.
    /// </summary>
    public void SaveDevOpsEnabled(bool enabled)
    {
        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        (_, string? url) = DevOpsOf(document);
        document[DevOpsKey] = DevOpsSection(enabled, url);
        Write(document);
    }

    /// <summary>
    /// Writes <c>devOps.url</c> as the address <see cref="DevOpsUrl.TryParse"/> gives for <paramref name="url"/>,
    /// keeping the enabled flag and every other property. Throws <see cref="ArgumentException"/> for a URL it rejects,
    /// otherwise like <see cref="SaveOutlook"/>.
    /// </summary>
    public void SaveDevOpsUrl(string url)
    {
        if (!DevOpsUrl.TryParse(url, out Uri? parsed))
        {
            throw new ArgumentException("Not an Azure DevOps address.", nameof(url));
        }

        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        (bool enabled, _) = DevOpsOf(document);
        document[DevOpsKey] = DevOpsSection(enabled, parsed.AbsoluteUri.TrimEnd('/'));
        Write(document);
    }

    /// <summary>
    /// The AI setting (job 1087): <c>ai</c> as <c>{"enabled":true|false,"model":"…"}</c>. Enabled only when
    /// <c>enabled</c> is exactly <c>true</c>; a missing or unlisted model id gives <see cref="AiModels.Default"/>. A
    /// missing file or section, or any other shape, gives off. The key is never part of it. Throws
    /// <see cref="SettingsStoreException"/> only when the file itself can't be read or isn't a JSON object.
    /// </summary>
    public (bool Enabled, AiModel Model) ReadAi() => AiOf(ReadRoot());

    /// <summary>
    /// Writes <c>ai.enabled</c>, keeping the model and every other property. Turning it on also writes the
    /// <see cref="AiCostSetting.DefaultBudget"/> when no budget is stored (job 1094). Throws like
    /// <see cref="SaveOutlook"/>.
    /// </summary>
    public void SaveAiEnabled(bool enabled) => ChangeAi(section =>
    {
        section[EnabledKey] = enabled;
        if (enabled && !section.ContainsKey(BudgetKey))
        {
            section[BudgetKey] = AiCostSetting.DefaultBudget;
        }
    });

    /// <summary>
    /// Writes <c>ai.model</c>, keeping the enabled flag and every other property. Throws like
    /// <see cref="SaveOutlook"/>.
    /// </summary>
    public void SaveAiModel(AiModel model) => ChangeAi(section => section[ModelKey] = model.Id);

    /// <summary>
    /// The monthly AI budget and the prices of this graph (job 1094). What is not stored has its default; a stored value
    /// that is not valid gives <c>null</c>, never a default. A price row this version doesn't know is ignored. Throws
    /// like <see cref="ReadAi"/>.
    /// </summary>
    public AiCostSetting ReadAiCosts()
    {
        JsonObject section = ReadRoot()[AiKey] as JsonObject ?? new JsonObject();
        decimal? budget = AiCostSetting.DefaultBudget;
        if (section.TryGetPropertyValue(BudgetKey, out JsonNode? stored))
        {
            budget = DecimalOf(stored) is { } value && AiCostSetting.IsBudget(value) ? value : null;
        }

        return new AiCostSetting(budget, AiAmountsOf(section));
    }

    /// <summary>
    /// Writes <c>ai.budget</c>, keeping every other property. Throws <see cref="ArgumentOutOfRangeException"/> for an
    /// amount that is no <see cref="AiCostSetting.IsBudget"/>, otherwise like <see cref="SaveOutlook"/>.
    /// </summary>
    public void SaveAiBudget(decimal budget)
    {
        if (!AiCostSetting.IsBudget(budget))
        {
            throw new ArgumentOutOfRangeException(nameof(budget));
        }

        ChangeAi(section => section[BudgetKey] = budget);
    }

    /// <summary>
    /// Writes <c>ai.prices</c> with only the prices that differ from <see cref="AiPriceList.Defaults"/>, or removes it
    /// when none does, keeping every other property and the rows this version doesn't know. Throws like
    /// <see cref="SaveOutlook"/>.
    /// </summary>
    public void SaveAiPrices(AiPriceList prices) => ChangeAi(section =>
    {
        JsonObject rows = section[PricesKey] is JsonObject stored ? stored : new JsonObject();
        foreach ((AiPrice row, AiPrice normal) in prices.Rows.Zip(AiPriceList.Defaults))
        {
            JsonObject changed = new JsonObject();
            if (row.Input != normal.Input)
            {
                changed[InputKey] = row.Input;
            }

            if (row.Output != normal.Output)
            {
                changed[OutputKey] = row.Output;
            }

            rows.Remove(row.Key);
            if (changed.Count > 0)
            {
                rows[row.Key] = changed;
            }
        }

        section.Remove(PricesKey);
        if (rows.Count > 0)
        {
            section[PricesKey] = rows;
        }
    });

    // Changes the "ai" section in place, so its other properties stay; a section that is no object is replaced. The
    // enabled flag and the model are always written, as what they count as.
    private void ChangeAi(Action<JsonObject> change)
    {
        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        (bool enabled, AiModel model) = AiOf(document);
        JsonObject section = document[AiKey] is JsonObject stored ? stored : new JsonObject();
        section[EnabledKey] = enabled;
        section[ModelKey] = model.Id;
        change(section);
        document[AiKey] = section;
        Write(document);
    }

    /// <summary>
    /// True when <c>calls</c> is exactly <c>{"notify":true}</c> (job 986): a Teams call's start raises a
    /// notification. A missing file or section, or any other value, counts as off. Throws
    /// <see cref="SettingsStoreException"/> only when the file itself can't be read or isn't a JSON object.
    /// </summary>
    public bool ReadCallNotify() => FlagOf(ReadRoot(), CallsKey, NotifyKey) ?? false;

    /// <summary>
    /// Writes <c>"calls":{"notify":<paramref name="enabled"/>}</c>, replacing whatever <c>calls</c> held and
    /// keeping every other property, creating the root folder if needed. Throws like <see cref="SaveOutlook"/>.
    /// </summary>
    public void SaveCallNotify(bool enabled)
    {
        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        document[CallsKey] = new JsonObject { [NotifyKey] = enabled };
        Write(document);
    }

    /// <summary>
    /// The On this day setting (job 1005): <c>"onThisDay":{"banner":"off"|"daily"|"always","lastShown":"yyyy-MM-dd"}</c>.
    /// A missing file or section, or a <c>banner</c> that is no known lower-case string, gives
    /// <see cref="OnThisDayBannerChoice.Daily"/>; a missing or malformed <c>lastShown</c> gives no date. Throws
    /// <see cref="SettingsStoreException"/> only when the file itself can't be read or isn't a JSON object.
    /// </summary>
    public OnThisDaySetting ReadOnThisDay() => OnThisDayOf(ReadRoot());

    /// <summary>
    /// Writes <c>"banner":"&lt;off|daily|always&gt;"</c> into <c>onThisDay</c>, keeping its <c>lastShown</c> and every
    /// other property, creating the root folder if needed. Throws like <see cref="SaveOutlook"/>.
    /// </summary>
    public void SaveOnThisDayBanner(OnThisDayBannerChoice banner)
    {
        string name = BannerName(banner);
        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        OnThisDaySection(document)[BannerKey] = name;
        Write(document);
    }

    /// <summary>
    /// Writes <c>"lastShown":"yyyy-MM-dd"</c> (<paramref name="day"/>) into <c>onThisDay</c>, keeping its <c>banner</c>
    /// and every other property, creating the root folder if needed. Throws like <see cref="SaveOutlook"/>.
    /// </summary>
    public void MarkOnThisDayShown(DateOnly day)
    {
        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        OnThisDaySection(document)[LastShownKey] = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Write(document);
    }

    /// <summary>
    /// The version whose changelog the desktop app showed last (job 1062): <c>"changelog":{"lastSeen":"X.Y.Z"}</c>, or
    /// <c>null</c> when it is missing or no plain version. Throws <see cref="SettingsStoreException"/> only when the
    /// file itself can't be read or isn't a JSON object.
    /// </summary>
    public Version? ReadChangelogSeen() =>
        ReadRoot().TryGetPropertyValue(ChangelogKey, out JsonNode? node) && node is JsonObject section
            && section.TryGetPropertyValue(LastSeenKey, out JsonNode? seen)
            ? ChangelogNotes.ParseVersion(StringOf(seen))
            : null;

    /// <summary>
    /// Writes <c>"lastSeen":"X.Y.Z"</c> (<paramref name="version"/>) into <c>changelog</c>, keeping every other property,
    /// creating the root folder if needed. Throws like <see cref="SaveOutlook"/>.
    /// </summary>
    public void MarkChangelogSeen(Version version)
    {
        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        if (!document.TryGetPropertyValue(ChangelogKey, out JsonNode? node) || node is not JsonObject section)
        {
            section = new JsonObject();
            document[ChangelogKey] = section;
        }

        section[LastSeenKey] = version.ToString(3);
        Write(document);
    }

    /// <summary>
    /// The user's answer to thinning out note versions by age (job 1092), <c>"history":{"thinByAge":true|false}</c>, or
    /// <c>null</c> when it is missing or no boolean: not answered. Throws <see cref="SettingsStoreException"/> only when
    /// the file itself can't be read or isn't a JSON object.
    /// </summary>
    public bool? ReadThinByAge()
    {
        if (!ReadRoot().TryGetPropertyValue(HistoryKey, out JsonNode? node) || node is not JsonObject section
            || !section.TryGetPropertyValue(ThinByAgeKey, out JsonNode? answer))
        {
            return null;
        }

        return answer?.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };
    }

    /// <summary>
    /// Whether the user agreed to thinning by age; the check <see cref="NoteHistory"/> asks. Never throws: a file that
    /// can't be read counts as not agreed.
    /// </summary>
    public bool AgreedToThinByAge()
    {
        try
        {
            return ReadThinByAge() == true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Writes <c>"thinByAge":<paramref name="agreed"/></c> into <c>history</c>, keeping every other property, creating the
    /// root folder if needed. Throws like <see cref="SaveOutlook"/>.
    /// </summary>
    public void SaveThinByAge(bool agreed)
    {
        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        if (!document.TryGetPropertyValue(HistoryKey, out JsonNode? node) || node is not JsonObject section)
        {
            section = new JsonObject();
            document[HistoryKey] = section;
        }

        section[ThinByAgeKey] = agreed;
        Write(document);
    }

    /// <summary>The stored name of <paramref name="banner"/>: <c>off</c>, <c>daily</c> or <c>always</c>.</summary>
    public static string BannerName(OnThisDayBannerChoice banner) => banner switch
    {
        OnThisDayBannerChoice.Off => "off",
        OnThisDayBannerChoice.Daily => "daily",
        OnThisDayBannerChoice.Always => "always",
        _ => throw new ArgumentOutOfRangeException(nameof(banner)),
    };

    // The document's "onThisDay" object, replaced by a new one when it is missing or no object.
    private static JsonObject OnThisDaySection(JsonObject document)
    {
        if (document.TryGetPropertyValue(OnThisDayKey, out JsonNode? node) && node is JsonObject section)
        {
            return section;
        }

        JsonObject created = new();
        document[OnThisDayKey] = created;
        return created;
    }

    // The stored On this day setting; a bad banner gives daily, a bad date none.
    private static OnThisDaySetting OnThisDayOf(JsonObject document)
    {
        if (!document.TryGetPropertyValue(OnThisDayKey, out JsonNode? node) || node is not JsonObject section)
        {
            return new OnThisDaySetting(OnThisDayBannerChoice.Daily, null);
        }

        string? bannerText = section.TryGetPropertyValue(BannerKey, out JsonNode? bannerNode) ? StringOf(bannerNode) : null;
        OnThisDayBannerChoice banner = bannerText switch
        {
            "off" => OnThisDayBannerChoice.Off,
            "always" => OnThisDayBannerChoice.Always,
            _ => OnThisDayBannerChoice.Daily,
        };
        string? lastText = section.TryGetPropertyValue(LastShownKey, out JsonNode? lastNode) ? StringOf(lastNode) : null;
        DateOnly? lastShown = lastText is not null
            && DateOnly.TryParseExact(lastText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly parsed)
            ? parsed
            : null;
        return new OnThisDaySetting(banner, lastShown);
    }

    /// <summary>
    /// The saved theme (job 341): <c>appearance</c> exactly <c>{"theme":"system"|"light"|"dark"|"cream"}</c>
    /// (lower-case strings). A missing file or section, or any other value, gives <see cref="AppTheme.System"/>. Throws
    /// <see cref="SettingsStoreException"/> only when the file itself can't be read or isn't a JSON object.
    /// </summary>
    public AppTheme ReadTheme() => ThemeOf(ReadRoot());

    /// <summary>
    /// Writes <c>"appearance":{"theme":"<lower-case name>"}</c>, replacing whatever <c>appearance</c> held and keeping
    /// every other property, creating the root folder if needed. Throws like <see cref="SaveOutlook"/>.
    /// </summary>
    public void SaveTheme(AppTheme theme) => SaveThemeChoice(ThemeChoice.Of(theme));

    /// <summary>
    /// The saved theme choice (job 579): like <see cref="ReadTheme"/>, and <c>custom:&lt;slug&gt;</c> with a valid slug
    /// gives that custom theme; a malformed custom value (<c>custom:</c>, <c>custom:../x</c>) gives System. Throws like
    /// <see cref="ReadTheme"/>.
    /// </summary>
    public ThemeChoice ReadThemeChoice() => ThemeChoiceOf(ReadRoot());

    /// <summary>
    /// Writes <c>"appearance":{"theme":"&lt;stored value&gt;"}</c> (<see cref="ThemeChoice.Stored"/>), replacing whatever
    /// <c>appearance</c> held and keeping every other property. Throws like <see cref="SaveOutlook"/>.
    /// </summary>
    public void SaveThemeChoice(ThemeChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        string name = choice.Stored;
        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        document[AppearanceKey] = new JsonObject { [ThemeKey] = name };
        Write(document);
    }

    /// <summary>
    /// The saved sidebar layout (job 490): <c>"sidebars":{"left":{"width":N,"collapsed":B},"right":{…}}</c>. A missing
    /// file or section gives <see cref="SidebarLayout.Default"/>; a side that isn't an object with an integer
    /// <c>width</c> in its bounds and a boolean <c>collapsed</c> gives that side's default. Throws
    /// <see cref="SettingsStoreException"/> only when the file itself can't be read or isn't a JSON object.
    /// </summary>
    public SidebarLayout ReadSidebars() => SidebarsOf(ReadRoot());

    /// <summary>
    /// Writes <c>"sidebars":{"left":{"width":N,"collapsed":B},"right":{…}}</c>, replacing whatever <c>sidebars</c>
    /// held and keeping every other property. Throws <see cref="ArgumentOutOfRangeException"/> (nothing read or
    /// written) for a width outside its bounds, otherwise like <see cref="SaveOutlook"/>.
    /// </summary>
    public void SaveSidebars(SidebarLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (!SidebarLayout.IsWidth(SidebarSide.Left, layout.LeftWidth))
        {
            throw new ArgumentOutOfRangeException(nameof(layout), "The left width is out of range.");
        }

        if (!SidebarLayout.IsWidth(SidebarSide.Right, layout.RightWidth))
        {
            throw new ArgumentOutOfRangeException(nameof(layout), "The right width is out of range.");
        }

        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        document[SidebarsKey] = new JsonObject
        {
            [LeftKey] = new JsonObject { [WidthKey] = layout.LeftWidth, [CollapsedKey] = layout.LeftCollapsed },
            [RightKey] = new JsonObject { [WidthKey] = layout.RightWidth, [CollapsedKey] = layout.RightCollapsed },
        };
        Write(document);
    }

    /// <summary>
    /// The folded sections of the left notes sidebar (job 696): <c>"sidebarFolds":["pinned",…]</c>. A missing file or
    /// key, or a value that isn't an array, gives none folded; unknown, non-string and repeated ids are skipped. Throws
    /// <see cref="SettingsStoreException"/> only when the file itself can't be read or isn't a JSON object.
    /// </summary>
    public IReadOnlySet<SidebarSection> ReadSidebarFolds() => SidebarFoldsOf(ReadRoot());

    /// <summary>
    /// Writes <c>"sidebarFolds":[…]</c> with the stored id of each section in <paramref name="folded"/> (sidebar order,
    /// once each), replacing whatever <c>sidebarFolds</c> held and keeping every other property; otherwise like
    /// <see cref="SaveSidebars"/>.
    /// </summary>
    public void SaveSidebarFolds(IReadOnlyCollection<SidebarSection> folded)
    {
        ArgumentNullException.ThrowIfNull(folded);
        JsonArray array = [];
        foreach (SidebarSection section in SidebarSections.All)
        {
            if (folded.Contains(section))
            {
                array.Add(SidebarSections.Stored(section));
            }
        }

        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        document[SidebarFoldsKey] = array;
        Write(document);
    }

    /// <summary>
    /// The saved layout (jobs 806 and 1156, see <see cref="SplitLayout"/>). A missing file or key, or a value that isn't an
    /// object, gives null; a <c>divider</c> that isn't an integer in bounds gives <see cref="SplitLayout.Default"/>. Without
    /// a pages property it takes two different non-empty names, as older versions wrote them. With one, a name or page that
    /// is missing, malformed or already in the left pane is left out, so a pane may come back empty; null when all are.
    /// Throws <see cref="SettingsStoreException"/> only when the file itself can't be read or isn't a JSON object.
    /// </summary>
    public SplitLayout? ReadSplit() => SplitOf(ReadRoot());

    /// <summary>
    /// Writes <paramref name="layout"/> as <c>"split"</c>, or removes the key when it is null, keeping every other property.
    /// Throws <see cref="ArgumentException"/> (nothing read or written) for an empty name, a pane with neither a note nor a
    /// page, or the same note in both panes, otherwise like <see cref="SaveSidebars"/>.
    /// </summary>
    public void SaveSplit(SplitLayout? layout)
    {
        if (layout is not null && (layout.Left?.Length == 0 || layout.Right?.Length == 0))
        {
            throw new ArgumentException("A pane's note name is empty.", nameof(layout));
        }

        if (layout is not null
            && ((layout.Left is null && layout.LeftPages.Count == 0) || (layout.IsSplit && layout.Right is null && layout.RightPages.Count == 0)))
        {
            throw new ArgumentException("A pane shows nothing.", nameof(layout));
        }

        if (layout is { Left: not null } && string.Equals(layout.Left, layout.Right, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Both panes show the same note.", nameof(layout));
        }

        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        if (layout is null)
        {
            document.Remove(SplitKey);
        }
        else
        {
            document[SplitKey] = SplitNode(layout);
        }

        Write(document);
    }

    /// <summary>
    /// The saved key bindings (job 688): <c>"keyBindings":{"&lt;id&gt;":"Mod+F"|"Mod+Shift+F"}</c> on top of the
    /// defaults. A missing file or section gives <see cref="KeyBindingMap.Default"/>. An unknown id, a value that is
    /// not a string, a malformed or a reserved value is ignored, and overrides that make two actions share a key are
    /// dropped (<see cref="KeyBindingMap.Resolve"/>). Throws <see cref="SettingsStoreException"/> only when the file
    /// itself can't be read or isn't a JSON object.
    /// </summary>
    public KeyBindingMap ReadKeyBindings() => KeyBindingsOf(ReadRoot());

    /// <summary>
    /// Writes the non-default bindings of <paramref name="map"/> as
    /// <c>"keyBindings":{"&lt;id&gt;":"&lt;stored&gt;"}</c> in registry order, or removes <c>keyBindings</c> when every
    /// binding is the default, keeping every other property. Throws <see cref="ArgumentException"/> (nothing read or
    /// written) for a map with a reserved key or two actions on one key, otherwise like <see cref="SaveOutlook"/>.
    /// </summary>
    public void SaveKeyBindings(KeyBindingMap map)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (!map.IsValid)
        {
            throw new ArgumentException("Bad key bindings.", nameof(map));
        }

        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        if (map.IsAllDefault)
        {
            document.Remove(KeyBindingsKey);
        }
        else
        {
            JsonObject section = [];
            foreach ((KeyAction action, KeyBinding binding) in map.Overrides)
            {
                section[KeyBindings.Id(action)] = binding.Stored;
            }

            document[KeyBindingsKey] = section;
        }

        Write(document);
    }

    /// <summary>
    /// The stored and JS name of <paramref name="theme"/>: <c>system</c>, <c>light</c>, <c>dark</c> or <c>cream</c>.
    /// </summary>
    public static string ThemeName(AppTheme theme) => theme switch
    {
        AppTheme.System => "system",
        AppTheme.Light => "light",
        AppTheme.Dark => "dark",
        AppTheme.Cream => "cream",
        _ => throw new ArgumentOutOfRangeException(nameof(theme)),
    };

    /// <summary>
    /// The watched screenshot folder (job 260), or null when the file or <c>screenshots</c> is missing. Throws
    /// <see cref="SettingsStoreException"/> when the file can't be read, or <c>screenshots</c> isn't an object with
    /// exactly a string <c>folder</c> that is a fully qualified path of at most
    /// <see cref="MaxScreenshotFolderLength"/> characters without control characters.
    /// </summary>
    public string? ReadScreenshotFolder() => ScreenshotFolderOf(ReadRoot());

    /// <summary>
    /// Writes <c>"screenshots":{"folder":<paramref name="folder"/>}</c>, replacing whatever <c>screenshots</c> held and
    /// keeping every other property. Throws <see cref="ArgumentException"/> for a folder
    /// <see cref="IsValidScreenshotFolder"/> refuses, otherwise like <see cref="SaveOutlook"/>.
    /// </summary>
    public void SaveScreenshotFolder(string folder)
    {
        if (!IsValidScreenshotFolder(folder))
        {
            throw new ArgumentException("Not a valid screenshot folder.", nameof(folder));
        }

        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        document[ScreenshotsKey] = new JsonObject { [FolderKey] = folder };
        Write(document);
    }

    /// <summary>
    /// Removes <c>screenshots</c>, keeping every other property; writes nothing when it is not there. Returns whether
    /// it was there. Throws like <see cref="SaveOutlook"/>.
    /// </summary>
    public bool RemoveScreenshotFolder()
    {
        JsonObject document = ReadRoot();
        if (!document.ContainsKey(ScreenshotsKey))
        {
            return false;
        }

        SavedSearchesOf(document);
        document.Remove(ScreenshotsKey);
        Write(document);
        return true;
    }

    /// <summary>
    /// Removes the folder paths of another computer in one write (job 1088, a restored backup): <c>repositories</c>,
    /// <c>screenshots</c> and <c>backup</c>, whatever they hold; every other property is kept unchecked. Writes nothing
    /// when none is there. Returns whether one was. A file that would get too large with indentation is written without
    /// it, so a file that can be read loses the paths. Throws <see cref="SettingsStoreException"/> when the file can't be
    /// read and <see cref="SettingsTooLargeException"/> when it would be too large even so.
    /// </summary>
    public bool RemoveFolderPaths()
    {
        JsonObject document = ReadRoot();
        bool removed = document.Remove(RepositoriesKey);
        removed |= document.Remove(ScreenshotsKey);
        removed |= document.Remove(BackupKey);
        if (removed)
        {
            Write(document, compactWhenLarge: true);
        }

        return removed;
    }

    /// <summary>
    /// True for a stored screenshot folder's shape: fully qualified, 1 to <see cref="MaxScreenshotFolderLength"/>
    /// characters, no control characters. Whether it exists is not checked.
    /// </summary>
    public static bool IsValidScreenshotFolder(string folder) =>
        folder.Length > 0
        && folder.Length <= MaxScreenshotFolderLength
        && !folder.Any(char.IsControl)
        && Path.IsPathFullyQualified(folder);

    /// <summary>
    /// The backup setting (job 1079), or null when the file or <c>backup</c> is missing. Throws
    /// <see cref="SettingsStoreException"/> when the file can't be read, or <c>backup</c> isn't an object with a
    /// <c>folder</c> of the shape <see cref="IsValidScreenshotFolder"/> checks and, optionally, a <c>last</c> time
    /// (<c>yyyy-MM-ddTHH:mm:ssZ</c>), and nothing else.
    /// </summary>
    public BackupSetting? ReadBackup() => BackupOf(ReadRoot());

    /// <summary>
    /// Sets the backup folder to <paramref name="folder"/>, keeping the time of the last backup (dropped only when the
    /// stored <c>backup</c> was broken) and every other property. Throws <see cref="ArgumentException"/> for a folder
    /// <see cref="IsValidScreenshotFolder"/> refuses, otherwise like <see cref="SaveOutlook"/>.
    /// </summary>
    public void SaveBackupFolder(string folder)
    {
        if (!IsValidScreenshotFolder(folder))
        {
            throw new ArgumentException("Not a valid backup folder.", nameof(folder));
        }

        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        DateTime? last;
        try
        {
            last = BackupOf(document)?.LastUtc;
        }
        catch (SettingsStoreException)
        {
            last = null;
        }

        document[BackupKey] = BackupNode(folder, last);
        Write(document);
    }

    /// <summary>
    /// Sets the time of the last backup to <paramref name="utc"/> (whole seconds), keeping the folder and every other
    /// property. Throws <see cref="SettingsStoreException"/> when no valid backup folder is stored, otherwise like
    /// <see cref="SaveOutlook"/>.
    /// </summary>
    public void SaveBackupTime(DateTime utc)
    {
        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        BackupSetting stored = BackupOf(document) ?? throw new SettingsStoreException("No backup folder.");
        document[BackupKey] = BackupNode(stored.Folder, utc);
        Write(document);
    }

    private static JsonObject BackupNode(string folder, DateTime? last)
    {
        JsonObject section = new JsonObject { [FolderKey] = folder };
        if (last is DateTime time)
        {
            section[LastKey] = time.ToString(LastFormat, CultureInfo.InvariantCulture);
        }

        return section;
    }

    /// <summary>
    /// The repository folders (job 280) in saved order; a missing file or <c>repositories</c> property gives an empty
    /// list. Throws <see cref="SettingsStoreException"/> when the file can't be read, or <c>repositories</c> isn't an
    /// array of at most <see cref="Repositories.MaxCount"/> strings of the stored shape
    /// (<see cref="Repositories.IsValidStored"/>), distinct ignoring case. Whether each folder exists is not checked.
    /// </summary>
    public IReadOnlyList<string> ReadRepositories() => RepositoriesOf(ReadRoot());

    /// <summary>
    /// Writes <paramref name="folders"/> as <c>repositories</c>, in order (an empty list removes the property),
    /// keeping every other property. Throws <see cref="ArgumentException"/> for a list that breaks the stored rules,
    /// otherwise like <see cref="SaveOutlook"/>; the file's <c>repositories</c> is re-checked too.
    /// </summary>
    public void SaveRepositories(IReadOnlyList<string> folders)
    {
        if (!Repositories.IsValidList(folders))
        {
            throw new ArgumentException("Bad repository folders.", nameof(folders));
        }

        JsonObject document = ReadRoot();
        SavedSearchesOf(document);
        RepositoriesOf(document);
        if (folders.Count == 0)
        {
            document.Remove(RepositoriesKey);
        }
        else
        {
            JsonArray array = [];
            foreach (string folder in folders)
            {
                array.Add(folder);
            }

            document[RepositoriesKey] = array;
        }

        Write(document);
    }

    /// <summary>
    /// The boards in saved order; a missing file or <c>boards</c> property gives an empty list. Each tag goes through
    /// <see cref="TagIndex.NormalizeTag"/> and each column is lower-cased. Throws <see cref="SettingsStoreException"/>
    /// when the file can't be read, or <c>boards</c> isn't an array of at most <see cref="MaxBoards"/> objects with
    /// exactly a string <c>tag</c> (a valid tag, unique ignoring case) and an array <c>columns</c> of 1 to
    /// <see cref="MaxColumns"/> strings that are columns (<see cref="BoardView.NormalizeColumn"/>), distinct once lower-cased. No write of this
    /// store changes <c>boards</c>: every other write keeps it as it is.
    /// </summary>
    public IReadOnlyList<BoardSetting> ReadBoards() => BoardsOf(ReadRoot());

    // Non-ASCII text is written as is rather than as six-byte \uXXXX escapes, so the rules' longest names and queries
    // stay well under MaxBytes. Only the file is written this way; it is never put into HTML.
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions CompactOptions = new(WriteOptions) { WriteIndented = false };

    /// <summary>
    /// Writes <paramref name="document"/> through a temp file and a move. Throws <see cref="SettingsTooLargeException"/>,
    /// writing nothing, when it would be over <see cref="MaxBytes"/>; with <paramref name="compactWhenLarge"/> only when
    /// it is so without indentation too.
    /// </summary>
    private void Write(JsonObject document, bool compactWhenLarge = false)
    {
        string json = document.ToJsonString(WriteOptions) + "\n";
        byte[] bytes = Utf8NoBom.GetBytes(json);
        if (bytes.Length > MaxBytes && compactWhenLarge)
        {
            bytes = Utf8NoBom.GetBytes(document.ToJsonString(CompactOptions));
        }

        if (bytes.Length > MaxBytes)
        {
            throw new SettingsTooLargeException($"{FileName} would be over {MaxBytes} bytes.");
        }

        PrivateFile.CreateFolder(root);
        string temp = Path.Combine(root, $".{FileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (FileStream stream = PrivateFile.OpenNew(temp))
            {
                stream.Write(bytes);
            }

            File.Move(temp, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private JsonObject ReadRoot()
    {
        byte[] bytes;
        try
        {
            if (Directory.Exists(FilePath))
            {
                throw new SettingsStoreException("Not a file.");
            }

            bytes = BoundedFile.Read(FilePath, MaxBytes);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new JsonObject();
        }
        catch (Exception ex) when (ex is not SettingsStoreException
            && ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new SettingsStoreException("Can't read settings.json.", ex);
        }

        return ParseRoot(bytes);
    }

    private static JsonObject ParseRoot(ReadOnlySpan<byte> json)
    {
        try
        {
            if (json.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            {
                json = json[3..];
            }

            JsonNode? node = JsonNode.Parse(
                json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (node is not JsonObject document)
            {
                throw new SettingsStoreException("Not an object.");
            }

            return document;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new SettingsStoreException("Not valid JSON.", ex);
        }
    }

    private static List<SavedSearch> SavedSearchesOf(JsonObject document)
    {
        if (!document.TryGetPropertyValue(SavedSearchesKey, out JsonNode? node))
        {
            return [];
        }

        if (node is not JsonArray array || array.Count > SavedSearches.MaxCount)
        {
            throw new SettingsStoreException("Bad savedSearches.");
        }

        List<SavedSearch> searches = [];
        foreach (JsonNode? item in array)
        {
            if (item is not JsonObject entry
                || entry.Count != 2
                || !entry.TryGetPropertyValue(NameKey, out JsonNode? nameNode)
                || !entry.TryGetPropertyValue(QueryKey, out JsonNode? queryNode)
                || StringOf(nameNode) is not { } rawName
                || StringOf(queryNode) is not { } query
                || SavedSearches.NormalizeName(rawName) is not { } name
                || !SavedSearches.IsValidQuery(query))
            {
                throw new SettingsStoreException("Bad saved search.");
            }

            searches.Add(new SavedSearch(name, query));
        }

        if (!SavedSearches.IsValidList(searches))
        {
            throw new SettingsStoreException("Bad savedSearches.");
        }

        return searches;
    }

    private static List<BoardSetting> BoardsOf(JsonObject document)
    {
        if (!document.TryGetPropertyValue(BoardsKey, out JsonNode? node))
        {
            return [];
        }

        if (node is not JsonArray array || array.Count > MaxBoards)
        {
            throw new SettingsStoreException("Bad boards.");
        }

        List<BoardSetting> boards = [];
        HashSet<string> tags = new(StringComparer.OrdinalIgnoreCase);
        foreach (JsonNode? item in array)
        {
            if (item is not JsonObject entry
                || entry.Count != 2
                || !entry.TryGetPropertyValue(TagKey, out JsonNode? tagNode)
                || !entry.TryGetPropertyValue(ColumnsKey, out JsonNode? columnsNode)
                || StringOf(tagNode) is not { } rawTag
                || !BoardView.TryNormalizeTag(rawTag, out string tag)
                || !tags.Add(tag)
                || columnsNode is not JsonArray columnArray
                || columnArray.Count < 1
                || columnArray.Count > MaxColumns)
            {
                throw new SettingsStoreException("Bad board.");
            }

            List<string> columns = [];
            foreach (JsonNode? columnNode in columnArray)
            {
                if (StringOf(columnNode) is not { } rawColumn
                    || BoardView.NormalizeColumn(rawColumn) is not { } column
                    || columns.Contains(column, StringComparer.Ordinal))
                {
                    throw new SettingsStoreException("Bad board column.");
                }

                columns.Add(column);
            }

            boards.Add(new BoardSetting(tag, columns));
        }

        return boards;
    }

    private static string? ScreenshotFolderOf(JsonObject document)
    {
        if (!document.TryGetPropertyValue(ScreenshotsKey, out JsonNode? node))
        {
            return null;
        }

        if (node is not JsonObject section
            || section.Count != 1
            || !section.TryGetPropertyValue(FolderKey, out JsonNode? folderNode)
            || StringOf(folderNode) is not string folder
            || !IsValidScreenshotFolder(folder))
        {
            throw new SettingsStoreException("Not a valid screenshots value.");
        }

        return folder;
    }

    private static BackupSetting? BackupOf(JsonObject document)
    {
        if (!document.TryGetPropertyValue(BackupKey, out JsonNode? node))
        {
            return null;
        }

        if (node is not JsonObject section
            || StringOf(section[FolderKey]) is not string folder
            || !IsValidScreenshotFolder(folder)
            || section.Any(p => p.Key is not (FolderKey or LastKey)))
        {
            throw new SettingsStoreException("Not a valid backup value.");
        }

        if (!section.TryGetPropertyValue(LastKey, out JsonNode? lastNode))
        {
            return new BackupSetting(folder, null);
        }

        return DateTime.TryParseExact(
            StringOf(lastNode), LastFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime last)
            ? new BackupSetting(folder, last)
            : throw new SettingsStoreException("Not a valid backup time.");
    }

    private static List<string> RepositoriesOf(JsonObject document)
    {
        List<string> folders = [];
        if (!document.TryGetPropertyValue(RepositoriesKey, out JsonNode? node))
        {
            return folders;
        }

        if (node is not JsonArray array || array.Count > Repositories.MaxCount)
        {
            throw new SettingsStoreException("Not a valid repositories value.");
        }

        foreach (JsonNode? item in array)
        {
            if (StringOf(item) is not string folder || !Repositories.IsValidStored(folder))
            {
                throw new SettingsStoreException("Not a valid repositories value.");
            }

            folders.Add(folder);
        }

        if (!Repositories.IsValidList(folders))
        {
            throw new SettingsStoreException("Not a valid repositories value.");
        }

        return folders;
    }

    // The "devOps" section: enabled only for exactly true, the URL only when it is a string.
    private static (bool Enabled, string? Url) DevOpsOf(JsonObject document)
    {
        if (!document.TryGetPropertyValue(DevOpsKey, out JsonNode? node) || node is not JsonObject section)
        {
            return (false, null);
        }

        bool enabled = BoolOf(section, EnabledKey) ?? false;
        string? url = section.TryGetPropertyValue(UrlKey, out JsonNode? urlNode) ? StringOf(urlNode) : null;
        return (enabled, url);
    }

    private static JsonObject DevOpsSection(bool enabled, string? url)
    {
        JsonObject section = new JsonObject { [EnabledKey] = enabled };
        if (url is not null)
        {
            section[UrlKey] = url;
        }

        return section;
    }

    // The "ai" section: enabled only for exactly true, the model only when its id is a listed one.
    private static (bool Enabled, AiModel Model) AiOf(JsonObject document)
    {
        if (!document.TryGetPropertyValue(AiKey, out JsonNode? node) || node is not JsonObject section)
        {
            return (false, AiModels.Default);
        }

        bool enabled = BoolOf(section, EnabledKey) ?? false;
        string? id = section.TryGetPropertyValue(ModelKey, out JsonNode? modelNode) ? StringOf(modelNode) : null;
        return (enabled, AiModels.Find(id) ?? AiModels.Default);
    }

    // The input and output price of every row, each null when it is not valid: a row is an object with only "input" and
    // "output".
    private static List<decimal?> AiAmountsOf(JsonObject section)
    {
        bool hasPrices = section.TryGetPropertyValue(PricesKey, out JsonNode? node);
        List<decimal?> amounts = [];
        foreach (AiPrice normal in AiPriceList.Defaults)
        {
            decimal? input = normal.Input;
            decimal? output = normal.Output;
            JsonNode? row = null;
            if (hasPrices && (node is not JsonObject rows || rows.TryGetPropertyValue(normal.Key, out row)))
            {
                bool valid = row is JsonObject stored && stored.All(p => p.Key is InputKey or OutputKey);
                input = valid ? AmountOf(row!.AsObject(), InputKey, normal.Input) : null;
                output = valid ? AmountOf(row!.AsObject(), OutputKey, normal.Output) : null;
            }

            amounts.Add(input);
            amounts.Add(output);
        }

        return amounts;
    }

    // A stored price, null when it is not valid; normal when none is stored.
    private static decimal? AmountOf(JsonObject row, string key, decimal normal)
    {
        if (!row.TryGetPropertyValue(key, out JsonNode? node))
        {
            return normal;
        }

        return DecimalOf(node) is { } price && AiPriceList.IsPrice(price) ? price : null;
    }

    // The stored value of "outlook", or null when it is missing or anything other than exactly {"enabled":<bool>}.
    private static bool? OutlookOf(JsonObject document) => FlagOf(document, OutlookKey, EnabledKey);

    // The stored value of a section that is exactly {"<flag>":<bool>}, or null when it is missing or anything else.
    private static bool? FlagOf(JsonObject document, string key, string flag)
    {
        if (!document.TryGetPropertyValue(key, out JsonNode? node)
            || node is not JsonObject section
            || section.Count != 1
            || !section.TryGetPropertyValue(flag, out JsonNode? enabledNode)
            || enabledNode is not JsonValue value)
        {
            return null;
        }

        return value.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };
    }

    // The stored choice, or System when "appearance" is missing or anything other than exactly {"theme":<known value>}.
    private static ThemeChoice ThemeChoiceOf(JsonObject document)
    {
        if (!document.TryGetPropertyValue(AppearanceKey, out JsonNode? node)
            || node is not JsonObject section
            || section.Count != 1
            || !section.TryGetPropertyValue(ThemeKey, out JsonNode? themeNode))
        {
            return ThemeChoice.Of(AppTheme.System);
        }

        return ThemeChoice.Parse(StringOf(themeNode));
    }

    // The stored theme, or System when "appearance" is missing or anything other than exactly {"theme":<known name>}.
    private static AppTheme ThemeOf(JsonObject document)
    {
        if (!document.TryGetPropertyValue(AppearanceKey, out JsonNode? node)
            || node is not JsonObject section
            || section.Count != 1
            || !section.TryGetPropertyValue(ThemeKey, out JsonNode? themeNode))
        {
            return AppTheme.System;
        }

        return StringOf(themeNode) switch
        {
            "light" => AppTheme.Light,
            "dark" => AppTheme.Dark,
            "cream" => AppTheme.Cream,
            _ => AppTheme.System,
        };
    }

    // The stored sidebars; each side that isn't {"width":<integer in bounds>,"collapsed":<bool>} gets its default.
    private static SidebarLayout SidebarsOf(JsonObject document)
    {
        SidebarLayout layout = SidebarLayout.Default;
        if (!document.TryGetPropertyValue(SidebarsKey, out JsonNode? node) || node is not JsonObject section)
        {
            return layout;
        }

        foreach ((SidebarSide side, string key) in new[] { (SidebarSide.Left, LeftKey), (SidebarSide.Right, RightKey) })
        {
            if (section.TryGetPropertyValue(key, out JsonNode? sideNode)
                && sideNode is JsonObject stored
                && IntOf(stored, WidthKey) is { } width
                && SidebarLayout.IsWidth(side, width)
                && BoolOf(stored, CollapsedKey) is { } collapsed)
            {
                layout = layout.WithWidth(side, width).WithCollapsed(side, collapsed);
            }
        }

        return layout;
    }

    // The stored folded sidebar sections; anything but an array folds none, and other items are skipped.
    private static HashSet<SidebarSection> SidebarFoldsOf(JsonObject document)
    {
        HashSet<SidebarSection> folded = [];
        if (!document.TryGetPropertyValue(SidebarFoldsKey, out JsonNode? node) || node is not JsonArray array)
        {
            return folded;
        }

        foreach (JsonNode? item in array)
        {
            if (SidebarSections.Parse(StringOf(item)) is { } section)
            {
                folded.Add(section);
            }
        }

        return folded;
    }

    private static JsonObject SplitNode(SplitLayout layout)
    {
        JsonObject section = [];
        if (!layout.IsSplit)
        {
            section[PagesKey] = PagesNode(layout.LeftPages);
            return section;
        }

        if (layout.Left is { } left)
        {
            section[LeftKey] = left;
        }

        if (layout.Right is { } right)
        {
            section[RightKey] = right;
        }

        section[DividerKey] = layout.Divider;
        if (layout.LeftPages.Count > 0)
        {
            section[LeftPagesKey] = PagesNode(layout.LeftPages);
        }

        if (layout.RightPages.Count > 0)
        {
            section[RightPagesKey] = PagesNode(layout.RightPages);
        }

        return section;
    }

    // Each page as {"page":"<word>"}, with "subject" and "day" where it has them.
    private static JsonArray PagesNode(IReadOnlyList<SplitPage> pages)
    {
        JsonArray array = [];
        foreach (SplitPage page in pages)
        {
            JsonObject entry = new JsonObject { [PageKey] = page.Word };
            if (page.Subject is { } subject)
            {
                entry[SubjectKey] = subject;
            }

            if (page.Day is { } day)
            {
                entry[DayKey] = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }

            array.Add(entry);
        }

        return array;
    }

    // The stored layout; null unless it is an object with something to show. Without a pages property only two different
    // non-empty string names count, as before job 1156. A divider that isn't an integer in bounds gets the default.
    private static SplitLayout? SplitOf(JsonObject document)
    {
        if (!document.TryGetPropertyValue(SplitKey, out JsonNode? node) || node is not JsonObject section)
        {
            return null;
        }

        string? left = section.TryGetPropertyValue(LeftKey, out JsonNode? leftNode) ? StringOf(leftNode) : null;
        string? right = section.TryGetPropertyValue(RightKey, out JsonNode? rightNode) ? StringOf(rightNode) : null;
        left = string.IsNullOrEmpty(left) ? null : left;
        right = string.IsNullOrEmpty(right) || string.Equals(left, right, StringComparison.OrdinalIgnoreCase) ? null : right;
        IReadOnlyList<SplitPage> leftPages = PagesOf(section, LeftPagesKey);
        IReadOnlyList<SplitPage> rightPages = PagesOf(section, RightPagesKey).Where(p => !leftPages.Contains(p)).ToList();
        bool paged = section.ContainsKey(LeftPagesKey) || section.ContainsKey(RightPagesKey);
        if ((left is not null && right is not null) || (paged && (left ?? right) is not null) || leftPages.Count > 0 || rightPages.Count > 0)
        {
            int divider = IntOf(section, DividerKey) is { } stored && SplitLayout.IsDivider(stored) ? stored : SplitLayout.Default;
            return new SplitLayout(left, leftPages, right, rightPages, divider);
        }

        IReadOnlyList<SplitPage> alone = PagesOf(section, PagesKey);
        return alone.Count == 0 ? null : SplitLayout.Alone(alone);
    }

    // A pane's stored pages; whatever isn't a well-formed known page is ignored, and so is one over the pane's most.
    private static IReadOnlyList<SplitPage> PagesOf(JsonObject section, string key) =>
        section.TryGetPropertyValue(key, out JsonNode? node) && node is JsonArray array
            ? SplitPage.InPane(array.Select(PageOf).OfType<SplitPage>())
            : [];

    private static SplitPage? PageOf(JsonNode? node)
    {
        if (node is not JsonObject entry)
        {
            return null;
        }

        try
        {
            string? word = entry.TryGetPropertyValue(PageKey, out JsonNode? wordNode) ? StringOf(wordNode) : null;
            string? subject = entry.TryGetPropertyValue(SubjectKey, out JsonNode? subjectNode) ? StringOf(subjectNode) : null;
            string? dayText = entry.TryGetPropertyValue(DayKey, out JsonNode? dayNode) ? StringOf(dayNode) : null;
            DateOnly? day = DateOnly.TryParseExact(dayText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly parsed)
                ? parsed
                : null;
            return SplitPage.Of(word, subject, day);
        }
        catch (InvalidOperationException)
        {
            // Half a surrogate pair in a text.
            return null;
        }
    }

    // The stored key bindings; every entry that isn't a known id with a well-formed, unreserved string is ignored.
    private static KeyBindingMap KeyBindingsOf(JsonObject document)
    {
        if (!document.TryGetPropertyValue(KeyBindingsKey, out JsonNode? node) || node is not JsonObject section)
        {
            return KeyBindingMap.Default;
        }

        Dictionary<KeyAction, KeyBinding> stored = [];
        foreach ((string id, JsonNode? value) in section)
        {
            if (KeyBindings.ActionOf(id) is { } action && KeyBinding.Parse(StringOf(value)) is { } binding)
            {
                stored[action] = binding;
            }
        }

        return KeyBindingMap.Resolve(stored);
    }

    private static int? IntOf(JsonObject section, string key) =>
        section.TryGetPropertyValue(key, out JsonNode? node)
            && node is JsonValue value
            && value.GetValueKind() == JsonValueKind.Number
            && value.TryGetValue(out JsonElement element)
            && element.TryGetInt32(out int number)
            ? number
            : null;

    private static decimal? DecimalOf(JsonNode? node) =>
        node is JsonValue value
            && value.GetValueKind() == JsonValueKind.Number
            && value.TryGetValue(out JsonElement element)
            && element.TryGetDecimal(out decimal number)
            ? number
            : null;

    private static bool? BoolOf(JsonObject section, string key) =>
        section.TryGetPropertyValue(key, out JsonNode? node) && node is JsonValue value
            ? value.GetValueKind() switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            }
            : null;

    private static string? StringOf(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;
}
