using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Context;

/// <summary>
/// A custom theme (job 579) as read from <c>themes/&lt;slug&gt;.json</c>: its raw name (never cleaned), its base and
/// the checked overrides of its base's colours (<see cref="CardColours"/> only for Cream; empty otherwise).
/// </summary>
internal sealed record CustomTheme
{
    public CustomTheme(
        string slug,
        string name,
        AppTheme baseTheme,
        IReadOnlyDictionary<string, string> colours,
        IReadOnlyDictionary<string, string> cardColours)
    {
        Slug = slug;
        Name = name;
        Base = baseTheme;
        Colours = colours;
        CardColours = cardColours;
    }

    public string Slug { get; }

    public string Name { get; }

    public AppTheme Base { get; }

    public IReadOnlyDictionary<string, string> Colours { get; }

    public IReadOnlyDictionary<string, string> CardColours { get; }

    public override string ToString() => nameof(CustomTheme);
}

/// <summary>
/// The stored theme choice (job 579): one of the built-in themes, or a custom theme by its slug
/// (<c>custom:&lt;slug&gt;</c> in <c>settings.json</c>), or (job 580) a preset theme shipped with the app
/// (<c>preset:&lt;slug&gt;</c>, <see cref="ThemePresets"/>).
/// </summary>
internal sealed record ThemeChoice
{
    /// <summary>The prefix of a custom choice in <c>settings.json</c>.</summary>
    public const string CustomPrefix = "custom:";

    /// <summary>The prefix of a preset choice in <c>settings.json</c> (job 580).</summary>
    public const string PresetPrefix = "preset:";

    private ThemeChoice(AppTheme builtIn, string? slug, bool isPreset = false)
    {
        BuiltIn = builtIn;
        Slug = slug;
        IsPreset = isPreset;
    }

    /// <summary>The built-in theme; System for a custom choice.</summary>
    public AppTheme BuiltIn { get; }

    /// <summary>The custom or preset theme's slug, or null for a built-in choice.</summary>
    public string? Slug { get; }

    /// <summary>Whether <see cref="Slug"/> names a preset (job 580) rather than a custom theme file.</summary>
    public bool IsPreset { get; }

    /// <summary>
    /// The stored value: <c>system</c>, <c>light</c>, <c>dark</c>, <c>cream</c>, <c>custom:&lt;slug&gt;</c> or
    /// <c>preset:&lt;slug&gt;</c>.
    /// </summary>
    public string Stored => Slug is null ? SettingsStore.ThemeName(BuiltIn) : (IsPreset ? PresetPrefix : CustomPrefix) + Slug;

    /// <summary>The built-in <paramref name="theme"/>.</summary>
    public static ThemeChoice Of(AppTheme theme) => new(theme, null);

    /// <summary>The custom theme <paramref name="slug"/>; throws <see cref="ArgumentException"/> for a bad slug.</summary>
    public static ThemeChoice Custom(string slug)
    {
        if (!ThemeStore.IsSlug(slug))
        {
            throw new ArgumentException("Not a theme slug.", nameof(slug));
        }

        return new ThemeChoice(AppTheme.System, slug);
    }

    /// <summary>The preset theme <paramref name="slug"/> (job 580); throws <see cref="ArgumentException"/> for a bad slug.</summary>
    public static ThemeChoice Preset(string slug)
    {
        if (!ThemeStore.IsSlug(slug))
        {
            throw new ArgumentException("Not a theme slug.", nameof(slug));
        }

        return new ThemeChoice(AppTheme.System, slug, isPreset: true);
    }

    /// <summary>
    /// The choice a stored value names: exactly a lower-case built-in name, or <c>custom:</c> or <c>preset:</c> and a
    /// valid slug. Anything else (<c>custom:</c>, <c>preset:../x</c>, <c>Dark</c>) gives System.
    /// </summary>
    public static ThemeChoice Parse(string? stored) => stored switch
    {
        "light" => Of(AppTheme.Light),
        "dark" => Of(AppTheme.Dark),
        "cream" => Of(AppTheme.Cream),
        not null when stored.StartsWith(CustomPrefix, StringComparison.Ordinal)
            && ThemeStore.IsSlug(stored[CustomPrefix.Length..]) => new ThemeChoice(AppTheme.System, stored[CustomPrefix.Length..]),
        not null when stored.StartsWith(PresetPrefix, StringComparison.Ordinal)
            && ThemeStore.IsSlug(stored[PresetPrefix.Length..]) => Preset(stored[PresetPrefix.Length..]),
        _ => Of(AppTheme.System),
    };

    public override string ToString() => nameof(ThemeChoice);
}

/// <summary>
/// What the window shows (job 579): the stored choice, the custom theme it names when that file could be read, and
/// the base theme. A custom choice whose file is gone or can't be read, and (job 580) a preset choice the app does not
/// ship, show System with no overrides.
/// </summary>
internal sealed record ResolvedTheme
{
    private static readonly IReadOnlyDictionary<string, string> None = new Dictionary<string, string>(StringComparer.Ordinal);

    public ResolvedTheme(ThemeChoice stored, CustomTheme? theme)
    {
        Stored = stored;
        Theme = theme;
    }

    /// <summary>The choice in <c>settings.json</c>.</summary>
    public ThemeChoice Stored { get; }

    /// <summary>The custom or preset theme that is shown, or null.</summary>
    public CustomTheme? Theme { get; }

    /// <summary>The choice that is shown: the stored one, or System when its custom file or preset is missing.</summary>
    public ThemeChoice Shown => Stored.Slug is null || Theme is not null ? Stored : ThemeChoice.Of(AppTheme.System);

    /// <summary>The base theme that is shown.</summary>
    public AppTheme Base => Theme?.Base ?? (Stored.Slug is null ? Stored.BuiltIn : AppTheme.System);

    /// <summary>The frame (or only) overrides.</summary>
    public IReadOnlyDictionary<string, string> Colours => Theme?.Colours ?? None;

    /// <summary>Cream's card overrides.</summary>
    public IReadOnlyDictionary<string, string> CardColours => Theme?.CardColours ?? None;

    public override string ToString() => nameof(ResolvedTheme);
}

/// <summary>
/// The custom themes (job 579): one JSON file per theme in <c>&lt;root&gt;/themes/</c>, named
/// <c>&lt;slug&gt;.json</c>, <c>{"name":…,"base":"system"|"light"|"dark"|"cream","colours":{…}}</c> plus
/// <c>"cardColours":{…}</c> for a Cream base. Only colours that differ from the base are written; reading is tolerant
/// (unknown keys and bad colours are dropped, a missing or unknown base is System) and a file that can't be read is
/// left out. Writes go through <see cref="PrivateFile"/>, a temp file and a move.
/// </summary>
internal sealed class ThemeStore
{
    /// <summary>The folder name below the data folder.</summary>
    public const string FolderName = "themes";

    /// <summary>The largest theme file read or written.</summary>
    public const int MaxBytes = 16 * 1024;

    /// <summary>The most themes listed.</summary>
    public const int MaxThemes = 50;

    /// <summary>The longest name, after trimming.</summary>
    public const int MaxNameLength = 60;

    /// <summary>The longest slug.</summary>
    public const int MaxSlugLength = 40;

    private const string Extension = ".json";
    private const string NameKey = "name";
    private const string BaseKey = "base";
    private const string ColoursKey = "colours";
    private const string CardColoursKey = "cardColours";

    // The most files looked at by one listing, so a folder full of junk can't hold the window.
    private const int MaxScanned = 1000;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string folder;

    public ThemeStore(string root)
    {
        folder = Path.Combine(root, FolderName);
    }

    /// <summary>The themes folder.</summary>
    public string Folder => folder;

    /// <summary>Whether <paramref name="slug"/> is 1 to 40 of <c>a-z0-9</c> in runs joined by single <c>-</c>.</summary>
    public static bool IsSlug(string? slug)
    {
        if (string.IsNullOrEmpty(slug) || slug.Length > MaxSlugLength || slug[0] == '-' || slug[^1] == '-')
        {
            return false;
        }

        for (int i = 0; i < slug.Length; i++)
        {
            char c = slug[i];
            bool ok = char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || (c == '-' && slug[i - 1] != '-');
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The trimmed name when it is 1 to <see cref="MaxNameLength"/> characters, else null.</summary>
    public static string? CheckedName(string? name)
    {
        string trimmed = (name ?? string.Empty).Trim();
        return trimmed.Length is >= 1 and <= MaxNameLength ? trimmed : null;
    }

    /// <summary>
    /// The slug of <paramref name="name"/>: lower-case <c>a-z0-9</c>, every other run becomes one <c>-</c>, trimmed of
    /// <c>-</c>, at most <see cref="MaxSlugLength"/> characters; <c>theme</c> when nothing is left.
    /// </summary>
    public static string SlugOf(string name)
    {
        StringBuilder slug = new StringBuilder();
        foreach (char raw in name.ToLowerInvariant())
        {
            if (char.IsAsciiLetterLower(raw) || char.IsAsciiDigit(raw))
            {
                slug.Append(raw);
            }
            else if (slug.Length > 0 && slug[^1] != '-')
            {
                slug.Append('-');
            }
        }

        return Cut(slug.ToString(), MaxSlugLength) is { Length: > 0 } cut ? cut : "theme";
    }

    /// <summary>
    /// The themes that can be read, sorted by name (ignoring case, then by slug), at most <see cref="MaxThemes"/>. Never
    /// throws: a folder that can't be read lists nothing.
    /// </summary>
    public IReadOnlyList<CustomTheme> List()
    {
        List<CustomTheme> themes = [];
        try
        {
            if (!Directory.Exists(folder))
            {
                return themes;
            }

            int scanned = 0;
            foreach (string path in Directory.EnumerateFiles(folder, "*" + Extension, SearchOption.TopDirectoryOnly))
            {
                if (++scanned > MaxScanned)
                {
                    break;
                }

                string file = Path.GetFileName(path);
                if (!file.EndsWith(Extension, StringComparison.Ordinal))
                {
                    continue;
                }

                if (Read(file[..^Extension.Length]) is { } theme)
                {
                    themes.Add(theme);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // What was read so far is listed.
        }

        return themes
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.Name, StringComparer.Ordinal)
            .ThenBy(t => t.Slug, StringComparer.Ordinal)
            .Take(MaxThemes)
            .ToList();
    }

    /// <summary>
    /// The theme <paramref name="slug"/>, or null when the slug is not valid, or its file is missing, over
    /// <see cref="MaxBytes"/>, not a JSON object or has no name that is left after cleaning. Never throws.
    /// </summary>
    public CustomTheme? Read(string? slug)
    {
        if (!IsSlug(slug))
        {
            return null;
        }

        byte[] bytes;
        try
        {
            bytes = BoundedFile.Read(PathOf(slug!), MaxBytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }

        return Parse(slug!, bytes);
    }

    /// <summary>
    /// The theme <paramref name="slug"/> held in <paramref name="bytes"/> (a theme file's content, job 580: also a
    /// preset's), or null when the slug is not valid, or the bytes are over <see cref="MaxBytes"/>, not a JSON object
    /// or have no name that is left after cleaning. Unknown keys and bad colours are dropped. Never throws.
    /// </summary>
    public static CustomTheme? Parse(string? slug, ReadOnlySpan<byte> bytes)
    {
        if (!IsSlug(slug) || bytes.Length > MaxBytes)
        {
            return null;
        }

        JsonObject document;
        try
        {
            ReadOnlySpan<byte> json = bytes;
            if (json.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            {
                json = json[3..];
            }

            if (JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) is not JsonObject parsed)
            {
                return null;
            }

            document = parsed;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }

        string? name = StringOf(document, NameKey);
        if (name is null || SafeText.Clean(name).Replace('\n', ' ').Trim().Length == 0)
        {
            return null;
        }

        AppTheme baseTheme = BaseOf(StringOf(document, BaseKey));
        IReadOnlyDictionary<string, string> colours = ColoursOf(document, ColoursKey);
        IReadOnlyDictionary<string, string> cardColours = baseTheme == AppTheme.Cream
            ? ColoursOf(document, CardColoursKey)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        return new CustomTheme(slug!, name, baseTheme, colours, cardColours);
    }

    /// <summary>
    /// What the window shows for <paramref name="stored"/>: its custom theme when that can be read, or (job 580) its
    /// preset when the app ships it.
    /// </summary>
    public ResolvedTheme Resolve(ThemeChoice stored) =>
        new ResolvedTheme(
            stored,
            stored.Slug is null ? null : stored.IsPreset ? ThemePresets.Find(stored.Slug) : Read(stored.Slug));

    /// <summary>
    /// Writes a new theme named <paramref name="name"/> under a free slug made from it (<c>-2</c>, <c>-3</c>, … when
    /// taken), holding only the colours that differ from <paramref name="baseTheme"/>. Throws
    /// <see cref="ArgumentException"/> (nothing written) for a name that is not 1 to <see cref="MaxNameLength"/>
    /// characters after trimming, and <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when it
    /// can't be written.
    /// </summary>
    public CustomTheme Create(
        string name,
        AppTheme baseTheme,
        IReadOnlyDictionary<string, string>? colours,
        IReadOnlyDictionary<string, string>? cardColours)
    {
        string trimmed = CheckedName(name) ?? throw new ArgumentException("The theme name must be 1 to 60 characters.", nameof(name));
        string stem = SlugOf(trimmed);
        for (int n = 1; n <= 1000; n++)
        {
            string suffix = n == 1 ? string.Empty : "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string slug = Cut(stem, MaxSlugLength - suffix.Length) + suffix;
            if (!IsSlug(slug) || File.Exists(PathOf(slug)) || Directory.Exists(PathOf(slug)))
            {
                continue;
            }

            CustomTheme theme = Theme(slug, trimmed, baseTheme, colours, cardColours);
            if (Write(theme, overwrite: false))
            {
                return theme;
            }
        }

        throw new IOException("No free theme file name.");
    }

    /// <summary>
    /// Writes the theme <paramref name="slug"/> anew with <paramref name="name"/>, its base and only the colours that
    /// differ from it. Throws <see cref="ArgumentException"/> (nothing written) for a bad slug or name, otherwise like
    /// <see cref="Create"/>.
    /// </summary>
    public CustomTheme Save(
        string slug,
        string name,
        AppTheme baseTheme,
        IReadOnlyDictionary<string, string>? colours,
        IReadOnlyDictionary<string, string>? cardColours)
    {
        if (!IsSlug(slug))
        {
            throw new ArgumentException("Not a theme slug.", nameof(slug));
        }

        string trimmed = CheckedName(name) ?? throw new ArgumentException("The theme name must be 1 to 60 characters.", nameof(name));
        CustomTheme theme = Theme(slug, trimmed, baseTheme, colours, cardColours);
        Write(theme, overwrite: true);
        return theme;
    }

    /// <summary>
    /// Gives the theme <paramref name="slug"/> the name <paramref name="name"/>; its slug, file, base and colours stay.
    /// Throws <see cref="ArgumentException"/> for a bad slug or name and <see cref="FileNotFoundException"/> when the
    /// theme can't be read (nothing written in both), otherwise like <see cref="Create"/>.
    /// </summary>
    public CustomTheme Rename(string slug, string name)
    {
        if (!IsSlug(slug))
        {
            throw new ArgumentException("Not a theme slug.", nameof(slug));
        }

        string trimmed = CheckedName(name) ?? throw new ArgumentException("The theme name must be 1 to 60 characters.", nameof(name));
        CustomTheme old = Read(slug) ?? throw new FileNotFoundException("No such theme.");
        return Save(slug, trimmed, old.Base, old.Colours, old.CardColours);
    }

    /// <summary>
    /// Deletes the theme file <paramref name="slug"/>. Throws <see cref="ArgumentException"/> for a bad slug and
    /// <see cref="FileNotFoundException"/> when there is no such file.
    /// </summary>
    public void Delete(string slug)
    {
        if (!IsSlug(slug))
        {
            throw new ArgumentException("Not a theme slug.", nameof(slug));
        }

        string path = PathOf(slug);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("No such theme.");
        }

        File.Delete(path);
    }

    // The theme as it is written: only the checked colours that differ from the base, card colours only for Cream.
    private static CustomTheme Theme(
        string slug,
        string name,
        AppTheme baseTheme,
        IReadOnlyDictionary<string, string>? colours,
        IReadOnlyDictionary<string, string>? cardColours) =>
        new CustomTheme(
            slug,
            name,
            baseTheme,
            ThemeColours.Differing(colours, ThemeColours.BuiltIn(baseTheme)),
            baseTheme == AppTheme.Cream
                ? ThemeColours.Differing(cardColours, ThemeColours.BuiltIn(baseTheme, card: true))
                : new Dictionary<string, string>(StringComparer.Ordinal));

    // Writes the theme through a temp file and a move; false (nothing written) when overwrite is off and the file
    // appeared meanwhile.
    private bool Write(CustomTheme theme, bool overwrite)
    {
        JsonObject document = new JsonObject
        {
            [NameKey] = theme.Name,
            [BaseKey] = SettingsStore.ThemeName(theme.Base),
            [ColoursKey] = Object(theme.Colours),
        };
        if (theme.Base == AppTheme.Cream)
        {
            document[CardColoursKey] = Object(theme.CardColours);
        }

        byte[] bytes = Utf8NoBom.GetBytes(document.ToJsonString(WriteOptions) + "\n");
        if (bytes.Length > MaxBytes)
        {
            throw new IOException("The theme file would be too large.");
        }

        PrivateFile.CreateFolder(folder);
        string temp = Path.Combine(folder, $".{theme.Slug}{Extension}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (FileStream stream = PrivateFile.OpenNew(temp))
            {
                stream.Write(bytes);
            }

            string path = PathOf(theme.Slug);
            if (!overwrite && (File.Exists(path) || Directory.Exists(path)))
            {
                return false;
            }

            File.Move(temp, path, overwrite);
            return true;
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private static JsonObject Object(IReadOnlyDictionary<string, string> colours)
    {
        JsonObject result = new JsonObject();
        foreach ((string key, string value) in ThemeColours.Checked(colours))
        {
            result[key] = value;
        }

        return result;
    }

    private string PathOf(string slug) => Path.Combine(folder, slug + Extension);

    // At most length characters, without a trailing '-'.
    private static string Cut(string slug, int length) => (slug.Length > length ? slug[..length] : slug).Trim('-');

    private static AppTheme BaseOf(string? stored) => stored switch
    {
        "light" => AppTheme.Light,
        "dark" => AppTheme.Dark,
        "cream" => AppTheme.Cream,
        _ => AppTheme.System,
    };

    private static IReadOnlyDictionary<string, string> ColoursOf(JsonObject document, string key)
    {
        Dictionary<string, string> raw = new Dictionary<string, string>(StringComparer.Ordinal);
        if (document.TryGetPropertyValue(key, out JsonNode? node) && node is JsonObject section)
        {
            foreach (KeyValuePair<string, JsonNode?> pair in section)
            {
                if (pair.Value is JsonValue value && value.GetValueKind() == JsonValueKind.String)
                {
                    raw[pair.Key] = value.GetValue<string>();
                }
            }
        }

        return ThemeColours.Checked(raw);
    }

    private static string? StringOf(JsonObject document, string key) =>
        document.TryGetPropertyValue(key, out JsonNode? node) && node is JsonValue value
            && value.GetValueKind() == JsonValueKind.String
            ? value.GetValue<string>()
            : null;
}
