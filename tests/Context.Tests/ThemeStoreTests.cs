using System.Text.Json.Nodes;

namespace Context.Tests;

// 579: custom theme files (AC-1 to AC-3) and resolving a stored choice (AC-4; the setting is in SettingsStoreTests).
public sealed class ThemeStoreTests : IDisposable
{
    private readonly string parent;
    private readonly string root;

    public ThemeStoreTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-themes-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
        Directory.CreateDirectory(parent);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private string Folder => Path.Combine(root, ThemeStore.FolderName);

    private string PathOf(string slug) => Path.Combine(Folder, slug + ".json");

    private void WriteFile(string fileName, string text)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, fileName), text);
    }

    private static Dictionary<string, string> Colours(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    // ---- AC-1: file format ----

    [Fact]
    public void Create_WritesOnlyDifferingKeys_LowerCase_NoCardColoursForLight()
    {
        ThemeStore store = new ThemeStore(root);
        // 583: the full set as the editor gives it, whose derived keys followed the changed text.
        Dictionary<string, string> colours = new Dictionary<string, string>(ThemeColours.BuiltIn(AppTheme.Light), StringComparer.Ordinal)
        {
            ["accent"] = "#AA00FF",
            ["text"] = "#101010",
            ["sidebar-text"] = "#101010",
            ["todo-text"] = "#101010",
        };

        CustomTheme theme = store.Create("Violet", AppTheme.Light, colours, Colours(("panel", "#000000")));

        Assert.Equal("violet", theme.Slug);
        JsonObject file = JsonNode.Parse(File.ReadAllText(PathOf("violet")))!.AsObject();
        Assert.Equal(["name", "base", "colours"], file.Select(p => p.Key));
        Assert.Equal("Violet", (string?)file["name"]);
        Assert.Equal("light", (string?)file["base"]);
        Assert.Equal(["text", "accent"], file["colours"]!.AsObject().Select(p => p.Key));
        Assert.Equal("#aa00ff", (string?)file["colours"]!["accent"]);
        Assert.Equal("#101010", (string?)file["colours"]!["text"]);
        Assert.True(new FileInfo(PathOf("violet")).Length <= ThemeStore.MaxBytes);
        Assert.Equal(["violet.json"], Directory.GetFiles(Folder).Select(Path.GetFileName));
    }

    [Fact]
    public void Create_Cream_WritesCardColours_AndRoundTrips()
    {
        ThemeStore store = new ThemeStore(root);

        store.Create("Night cream", AppTheme.Cream, Colours(("frame", "#000001")), Colours(("background", "#fffff0"), ("bogus", "#123456")));

        JsonObject file = JsonNode.Parse(File.ReadAllText(PathOf("night-cream")))!.AsObject();
        Assert.Equal(["name", "base", "colours", "cardColours"], file.Select(p => p.Key));
        Assert.Equal("#fffff0", (string?)file["cardColours"]!["background"]);
        Assert.Null(file["cardColours"]!["bogus"]);
        CustomTheme read = Assert.IsType<CustomTheme>(store.Read("night-cream"));
        Assert.Equal("Night cream", read.Name);
        Assert.Equal(AppTheme.Cream, read.Base);
        Assert.Equal(Colours(("frame", "#000001")), read.Colours);
        Assert.Equal(Colours(("background", "#fffff0")), read.CardColours);
    }

    [Fact]
    public void Save_WritesTheFileAnew_WithTheSameSlug()
    {
        ThemeStore store = new ThemeStore(root);
        store.Create("Mine", AppTheme.Dark, Colours(("accent", "#111111")), null);

        store.Save("mine", "Mine", AppTheme.Dark, Colours(("panel", "#222222")), null);

        CustomTheme read = Assert.IsType<CustomTheme>(store.Read("mine"));
        Assert.Equal(Colours(("panel", "#222222")), read.Colours);
        Assert.Equal(["mine.json"], Directory.GetFiles(Folder).Select(Path.GetFileName));
    }

    [Fact]
    public void Create_UnixModes_FolderIs0700_FileIs0600()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        new ThemeStore(root).Create("Private", AppTheme.Light, null, null);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Folder));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(PathOf("private")));
    }

    // ---- AC-2: tolerant reading ----

    [Theory]
    [InlineData("red")]
    [InlineData("#fff;}")]
    [InlineData("url(x)")]
    [InlineData("#fff")]
    [InlineData("#12345g")]
    [InlineData(" #123456")]
    public void Read_DropsBadColours(string bad)
    {
        WriteFile("odd.json", new JsonObject
        {
            ["name"] = "Odd",
            ["base"] = "dark",
            ["colours"] = new JsonObject { ["text"] = bad, ["panel"] = "#ABCDEF", ["unknown"] = "#123456" },
        }.ToJsonString());

        CustomTheme read = Assert.IsType<CustomTheme>(new ThemeStore(root).Read("odd"));

        Assert.Equal(AppTheme.Dark, read.Base);
        Assert.Equal(Colours(("panel", "#abcdef")), read.Colours);
    }

    [Theory]
    [InlineData("{\"name\":\"A\"}")]
    [InlineData("{\"name\":\"A\",\"base\":\"purple\"}")]
    [InlineData("{\"name\":\"A\",\"base\":7}")]
    public void Read_MissingOrUnknownBase_IsSystem(string text)
    {
        WriteFile("a.json", text);

        CustomTheme read = Assert.IsType<CustomTheme>(new ThemeStore(root).Read("a"));

        Assert.Equal(AppTheme.System, read.Base);
        Assert.Empty(read.Colours);
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("[1,2]")]
    [InlineData("\"x\"")]
    [InlineData("{\"name\":\"\"}")]
    [InlineData("{\"name\":\"   \"}")]
    [InlineData("{\"name\":\"\\n \\r\\n\"}")]
    [InlineData("{\"name\":5}")]
    [InlineData("{\"base\":\"dark\"}")]
    [InlineData("{\"name\":\"A\",\"name\":\"B\"}")]
    public void Read_BadFile_IsNull_AndListLeavesItOut(string text)
    {
        WriteFile("bad.json", text);
        WriteFile("good.json", "{\"name\":\"Good\",\"base\":\"light\"}");
        ThemeStore store = new ThemeStore(root);

        Assert.Null(store.Read("bad"));
        Assert.Equal(["good"], store.List().Select(t => t.Slug));
    }

    [Fact]
    public void Read_OverTheLimit_IsNull()
    {
        string padding = new string(' ', ThemeStore.MaxBytes);
        WriteFile("big.json", "{\"name\":\"Big\"," + padding + "\"base\":\"light\"}");

        Assert.Null(new ThemeStore(root).Read("big"));
        Assert.Empty(new ThemeStore(root).List());
    }

    // A name with control characters is kept (the page shows it through DesktopText.OneLine, each control a visible
    // placeholder); only a name that is empty once cleaned to one line is refused.
    [Fact]
    public void Read_NameWithControls_IsKept_ForThePageToClean()
    {
        WriteFile("n.json", "{\"name\":\"Two\\nlines\\u0007\"}");

        CustomTheme read = Assert.IsType<CustomTheme>(new ThemeStore(root).Read("n"));

        Assert.Equal("Two\nlines\u0007", read.Name);
        Assert.Equal("Two lines" + SafeText.Placeholder, SafeText.Clean(read.Name).Replace('\n', ' '));
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("")]
    [InlineData("A")]
    [InlineData("a--b")]
    [InlineData("-a")]
    [InlineData(".x")]
    [InlineData(null)]
    public void Read_BadSlug_IsNull(string? slug)
    {
        WriteFile("x.json", "{\"name\":\"X\"}");

        Assert.Null(new ThemeStore(root).Read(slug));
    }

    [Fact]
    public void List_MissingFolder_IsEmpty_AndCreatesNothing()
    {
        Assert.Empty(new ThemeStore(root).List());
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void List_SortsByName_LeavesOutOtherFiles()
    {
        WriteFile("b.json", "{\"name\":\"beta\"}");
        WriteFile("a.json", "{\"name\":\"Gamma\"}");
        WriteFile("c.json", "{\"name\":\"Alpha\"}");
        WriteFile(".d.json", "{\"name\":\"Dot\"}");
        WriteFile("e.json.tmp", "{\"name\":\"Temp\"}");
        WriteFile("F.json", "{\"name\":\"Upper\"}");
        Directory.CreateDirectory(Path.Combine(Folder, "sub"));
        File.WriteAllText(Path.Combine(Folder, "sub", "g.json"), "{\"name\":\"Sub\"}");

        Assert.Equal(["Alpha", "beta", "Gamma"], new ThemeStore(root).List().Select(t => t.Name));
    }

    [Fact]
    public void List_GivesAtMost50()
    {
        for (int i = 0; i < 60; i++)
        {
            WriteFile($"t{i:D2}.json", $"{{\"name\":\"T{i:D2}\"}}");
        }

        IReadOnlyList<CustomTheme> listed = new ThemeStore(root).List();

        Assert.Equal(ThemeStore.MaxThemes, listed.Count);
        Assert.Equal("T00", listed[0].Name);
        Assert.Equal("T49", listed[^1].Name);
    }

    // ---- AC-3: slug and name ----

    [Theory]
    [InlineData("My Theme", "my-theme")]
    [InlineData("  Ünïcode -- Night!! ", "n-code-night")]
    [InlineData("!!!", "theme")]
    [InlineData("ABC123", "abc123")]
    [InlineData("a/../b", "a-b")]
    public void SlugOf_MakesASlug(string name, string expected)
    {
        Assert.Equal(expected, ThemeStore.SlugOf(name));
        Assert.True(ThemeStore.IsSlug(ThemeStore.SlugOf(name)));
    }

    [Fact]
    public void SlugOf_CutsTo40()
    {
        string slug = ThemeStore.SlugOf(new string('a', 39) + " bbbb");

        Assert.Equal(new string('a', 39), slug);
        Assert.True(slug.Length <= ThemeStore.MaxSlugLength);
    }

    [Fact]
    public void Create_TakenSlug_GetsANumber_WithinTheLimit()
    {
        ThemeStore store = new ThemeStore(root);
        string longName = new string('x', 45);

        Assert.Equal("ocean", store.Create("Ocean", AppTheme.Light, null, null).Slug);
        Assert.Equal("ocean-2", store.Create("ocean", AppTheme.Light, null, null).Slug);
        Assert.Equal("ocean-3", store.Create("OCEAN!", AppTheme.Light, null, null).Slug);
        Assert.Equal(new string('x', 40), store.Create(longName, AppTheme.Light, null, null).Slug);
        Assert.Equal(new string('x', 38) + "-2", store.Create(longName, AppTheme.Light, null, null).Slug);
        Assert.Equal(5, Directory.GetFiles(Folder).Length);
        Assert.Equal("Ocean", store.Read("ocean")!.Name);
        Assert.Equal("ocean", store.Read("ocean-2")!.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890")]
    public void Create_BadName_Throws_AndWritesNothing(string name)
    {
        Assert.Throws<ArgumentException>(() => new ThemeStore(root).Create(name, AppTheme.Light, null, null));
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void CheckedName_TrimsAndAllows60()
    {
        Assert.Equal("Sixty", ThemeStore.CheckedName("  Sixty  "));
        Assert.Equal(new string('n', 60), ThemeStore.CheckedName(new string('n', 60)));
        Assert.Null(ThemeStore.CheckedName(new string('n', 61)));
    }

    [Fact]
    public void Rename_KeepsSlugFileAndColours()
    {
        ThemeStore store = new ThemeStore(root);
        store.Create("Old name", AppTheme.Dark, Colours(("accent", "#123456")), null);

        CustomTheme renamed = store.Rename("old-name", "New name");

        Assert.Equal("old-name", renamed.Slug);
        CustomTheme read = Assert.IsType<CustomTheme>(store.Read("old-name"));
        Assert.Equal("New name", read.Name);
        Assert.Equal(AppTheme.Dark, read.Base);
        Assert.Equal(Colours(("accent", "#123456")), read.Colours);
        Assert.Equal(["old-name.json"], Directory.GetFiles(Folder).Select(Path.GetFileName));
    }

    [Fact]
    public void Delete_RemovesTheFile_MissingThrows()
    {
        ThemeStore store = new ThemeStore(root);
        store.Create("Gone", AppTheme.Light, null, null);

        store.Delete("gone");

        Assert.False(File.Exists(PathOf("gone")));
        Assert.Throws<FileNotFoundException>(() => store.Delete("gone"));
        Assert.Throws<ArgumentException>(() => store.Delete("../gone"));
    }

    // ---- AC-4: the setting ----

    [Fact]
    public void Resolve_Custom_GivesTheTheme()
    {
        ThemeStore store = new ThemeStore(root);
        store.Create("Ocean", AppTheme.Cream, Colours(("accent", "#00aaff")), null);

        ResolvedTheme resolved = store.Resolve(ThemeChoice.Custom("ocean"));

        Assert.Equal(ThemeChoice.Custom("ocean"), resolved.Shown);
        Assert.Equal(AppTheme.Cream, resolved.Base);
        Assert.Equal(Colours(("accent", "#00aaff")), resolved.Colours);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{broken")]
    public void Resolve_MissingOrUnreadableFile_IsSystem(string? text)
    {
        if (text is not null)
        {
            WriteFile("ocean.json", text);
        }

        ResolvedTheme resolved = new ThemeStore(root).Resolve(ThemeChoice.Custom("ocean"));

        Assert.Equal(ThemeChoice.Custom("ocean"), resolved.Stored);
        Assert.Equal(ThemeChoice.Of(AppTheme.System), resolved.Shown);
        Assert.Equal(AppTheme.System, resolved.Base);
        Assert.Empty(resolved.Colours);
    }

    // ---- AC-8: the contrast warnings ----

    [Theory]
    [InlineData(nameof(AppTheme.System))]
    [InlineData(nameof(AppTheme.Light))]
    [InlineData(nameof(AppTheme.Dark))]
    [InlineData(nameof(AppTheme.Cream))]
    public void ContrastWarnings_BuiltInThemes_None(string themeName)
    {
        AppTheme theme = Enum.Parse<AppTheme>(themeName);

        Assert.Empty(ThemeColours.ContrastWarnings(theme, ThemeColours.BuiltIn(theme), ThemeColours.BuiltIn(theme, card: true)));
    }

    [Fact]
    public void ContrastWarnings_NamePairAndCutRatio()
    {
        Dictionary<string, string> colours = new Dictionary<string, string>(ThemeColours.BuiltIn(AppTheme.Light), StringComparer.Ordinal)
        {
            ["text"] = "#888888",
        };

        Assert.Equal(
            ["Low contrast: Text on Background 3.5:1 (needs 4.5:1).", "Low contrast: Text on Panel 3.2:1 (needs 4.5:1)."],
            ThemeColours.ContrastWarnings(AppTheme.Light, colours, ThemeColours.BuiltIn(AppTheme.Light)));
    }

    [Fact]
    public void ContrastWarnings_Cream_ChecksCardsApart()
    {
        Dictionary<string, string> card = new Dictionary<string, string>(ThemeColours.BuiltIn(AppTheme.Cream, card: true), StringComparer.Ordinal)
        {
            ["text"] = "#aaaaaa",
        };

        Assert.Equal(
            ["Low contrast (cards): Text on Background 2.2:1 (needs 4.5:1).", "Low contrast (cards): Text on Panel 2.0:1 (needs 4.5:1)."],
            ThemeColours.ContrastWarnings(AppTheme.Cream, ThemeColours.BuiltIn(AppTheme.Cream), card));
    }

    // ---- 583: finer colour keys ----

    // 583 AC-3: a derived key without a value follows the merged text of its set; one with a value keeps it.
    [Fact]
    public void Merged_DerivedKeys_FollowMergedText_UnlessSet()
    {
        IReadOnlyDictionary<string, string> light = ThemeColours.BuiltIn(AppTheme.Light);

        IReadOnlyDictionary<string, string> follows = ThemeColours.Merged(Colours(("text", "#101010")), light);
        IReadOnlyDictionary<string, string> own = ThemeColours.Merged(Colours(("text", "#101010"), ("sidebar-text", "#202020")), light);
        IReadOnlyDictionary<string, string> card = ThemeColours.Merged(
            Colours(("text", "#303030")), ThemeColours.BuiltIn(AppTheme.Cream, card: true));

        Assert.Equal("#101010", follows["sidebar-text"]);
        Assert.Equal("#101010", follows["todo-text"]);
        Assert.Equal("#202020", own["sidebar-text"]);
        Assert.Equal("#101010", own["todo-text"]);
        Assert.Equal("#303030", card["sidebar-text"]);
        Assert.Equal(light["red"], follows["red"]);
        Assert.Equal(ThemeColours.Keys, follows.Keys);
    }

    // 583 AC-3: Differing drops a derived key equal to the merged text of its set and keeps one that differs from it
    // (even when that equals the base's text); red and yellow compare with the base like every other key.
    [Fact]
    public void Differing_DerivedKeys_ComparedWithMergedText()
    {
        IReadOnlyDictionary<string, string> light = ThemeColours.BuiltIn(AppTheme.Light);

        Assert.Equal(
            Colours(("text", "#101010")),
            ThemeColours.Differing(Colours(("text", "#101010"), ("sidebar-text", "#101010"), ("todo-text", "#101010")), light));
        Assert.Equal(
            Colours(("text", "#101010"), ("sidebar-text", "#1d1d1f")),
            ThemeColours.Differing(Colours(("text", "#101010"), ("sidebar-text", "#1d1d1f"), ("todo-text", "#101010")), light));
        Assert.Empty(ThemeColours.Differing(Colours(("sidebar-text", "#1d1d1f"), ("red", "#d70015")), light));
        Assert.Equal(Colours(("yellow", "#7a5600")), ThemeColours.Differing(Colours(("yellow", "#7a5600")), light));
        Assert.Empty(ThemeColours.Differing(ThemeColours.Merged(Colours(("todo-text", "#1d1d1f")), light), light));
    }

    // 583 AC-3: saving a full set whose only change is Text (the derived keys moved with it) writes text alone; a
    // changed Sidebar text is written.
    [Fact]
    public void Save_OnlyTextChanged_WritesNoDerivedKeys_ChangedSidebarIsWritten()
    {
        ThemeStore store = new ThemeStore(root);
        Dictionary<string, string> colours = new Dictionary<string, string>(ThemeColours.BuiltIn(AppTheme.Dark), StringComparer.Ordinal)
        {
            ["text"] = "#eeeeee",
            ["sidebar-text"] = "#eeeeee",
            ["todo-text"] = "#eeeeee",
        };
        store.Create("Plain", AppTheme.Dark, colours, null);

        Assert.Equal(["text"], JsonNode.Parse(File.ReadAllText(PathOf("plain")))!["colours"]!.AsObject().Select(p => p.Key));

        colours["sidebar-text"] = "#cccccc";
        store.Save("plain", "Plain", AppTheme.Dark, colours, null);

        JsonObject written = JsonNode.Parse(File.ReadAllText(PathOf("plain")))!["colours"]!.AsObject();
        Assert.Equal(["text", "sidebar-text"], written.Select(p => p.Key));
        Assert.Equal("#cccccc", (string?)written["sidebar-text"]);
    }

    // 583 AC-4: the new keys round-trip in a Cream file's frame and card sets.
    [Fact]
    public void NewKeys_RoundTrip_FrameAndCards()
    {
        ThemeStore store = new ThemeStore(root);
        Dictionary<string, string> frame = Colours(("sidebar-text", "#a1a1a1"), ("todo-text", "#b2b2b2"), ("red", "#c3c3c3"), ("yellow", "#d4d4d4"));
        Dictionary<string, string> cards = Colours(("sidebar-text", "#010101"), ("todo-text", "#020202"), ("red", "#030303"), ("yellow", "#040404"));

        store.Create("All keys", AppTheme.Cream, frame, cards);

        CustomTheme read = Assert.IsType<CustomTheme>(store.Read("all-keys"));
        Assert.Equal(frame, read.Colours);
        Assert.Equal(cards, read.CardColours);
        Assert.Equal(["sidebar-text", "todo-text", "red", "yellow"], read.Colours.Keys);
    }

    // 583 AC-4: an invalid value of a new key is dropped like any other.
    [Fact]
    public void NewKeys_BadValues_Dropped()
    {
        WriteFile("odd.json", new JsonObject
        {
            ["name"] = "Odd",
            ["base"] = "light",
            ["colours"] = new JsonObject
            {
                ["sidebar-text"] = "red", ["todo-text"] = "#123", ["red"] = "#ff0000;}", ["yellow"] = "#ABCDEF",
            },
        }.ToJsonString());

        CustomTheme read = Assert.IsType<CustomTheme>(new ThemeStore(root).Read("odd"));

        Assert.Equal(Colours(("yellow", "#abcdef")), read.Colours);
    }

    // 583 AC-4: a file written before this job (none of the new keys) parses to the same overrides as before, and its
    // pickers start the derived keys at its text and red and yellow at the base's.
    [Fact]
    public void OldFile_WithoutNewKeys_ParsesAsBefore()
    {
        WriteFile("old.json", """
            {
              "name": "Old",
              "base": "cream",
              "colours": {
                "text": "#eeeeee",
                "accent": "#00aaff"
              },
              "cardColours": {
                "background": "#fffff0"
              }
            }
            """);

        CustomTheme read = Assert.IsType<CustomTheme>(new ThemeStore(root).Read("old"));

        Assert.Equal(Colours(("text", "#eeeeee"), ("accent", "#00aaff")), read.Colours);
        Assert.Equal(Colours(("background", "#fffff0")), read.CardColours);
        IReadOnlyDictionary<string, string> frame = ThemeColours.Merged(read.Colours, ThemeColours.BuiltIn(AppTheme.Cream));
        Assert.Equal("#eeeeee", frame["sidebar-text"]);
        Assert.Equal("#eeeeee", frame["todo-text"]);
        Assert.Equal("#ff453a", frame["red"]);
        Assert.Equal("#ffd60a", frame["yellow"]);
    }

    // 583 AC-5: the new pairs are checked; a light yellow on the Light base names its pair and the cut ratio.
    [Fact]
    public void ContrastWarnings_NewPairs()
    {
        Assert.Equal(
            ["Sidebar text on Background", "Todo text on Background", "Red on Background", "Red on Panel", "Yellow on Background", "Yellow on Panel"],
            ThemeColours.ContrastPairs.Select(p => p.Label).TakeLast(6));
        Dictionary<string, string> colours = new Dictionary<string, string>(ThemeColours.BuiltIn(AppTheme.Light), StringComparer.Ordinal)
        {
            ["yellow"] = "#ffd60a",
        };

        IReadOnlyList<string> warnings = ThemeColours.ContrastWarnings(AppTheme.Light, colours, ThemeColours.BuiltIn(AppTheme.Light));

        Assert.Equal(["Low contrast: Yellow on Background 1.4:1 (needs 4.5:1).", "Low contrast: Yellow on Panel 1.2:1 (needs 4.5:1)."], warnings);

        Dictionary<string, string> sidebar = new Dictionary<string, string>(ThemeColours.BuiltIn(AppTheme.Light), StringComparer.Ordinal)
        {
            ["sidebar-text"] = "#aaaaaa",
            ["todo-text"] = "#aaaaaa",
            ["red"] = "#ff8888",
        };
        Assert.Equal(
            [
                "Low contrast: Sidebar text on Background 2.3:1 (needs 4.5:1).",
                "Low contrast: Todo text on Background 2.3:1 (needs 4.5:1).",
                "Low contrast: Red on Background 2.3:1 (needs 4.5:1).",
                "Low contrast: Red on Panel 2.1:1 (needs 4.5:1).",
            ],
            ThemeColours.ContrastWarnings(AppTheme.Light, sidebar, ThemeColours.BuiltIn(AppTheme.Light)));
    }
}
