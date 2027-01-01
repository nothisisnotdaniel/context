using System.Globalization;
using System.Text.Json.Nodes;

namespace Context.Tests;

// 171: settings.json, the settings that live in the data folder.
public sealed class SettingsStoreTests : IDisposable
{
    private readonly string parent;
    private readonly string root;

    public SettingsStoreTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-settings-" + Guid.NewGuid().ToString("N"));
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

    private string FilePath => Path.Combine(root, SettingsStore.FileName);

    // 632 AC-7: a saved-search write keeps an older dayEnd property as it is, whatever its shape; written as UTF-8
    // without BOM, no temp file left.
    [Theory]
    [InlineData("{\"worked\":\"2026-11-14T17:30\",\"moved\":\"2026-11-14\",\"other\":1}")]
    [InlineData("{\"moved\":5}")]
    [InlineData("{\"worked\":\"2026-11-14T8:00\"}")]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    public void SaveSavedSearches_KeepsDayEndUnchanged(string dayEnd)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"theme\":\"dark\",\"dayEnd\":" + dayEnd + "}");
        SettingsStore store = new SettingsStore(root);

        store.SaveSavedSearches([new SavedSearch("Work", "#work")]);

        byte[] bytes = File.ReadAllBytes(FilePath);
        Assert.NotEqual(0xEF, bytes[0]);
        JsonNode after = JsonNode.Parse(File.ReadAllText(FilePath))!;
        Assert.Equal(
            JsonNode.Parse("{\"dayEnd\":" + dayEnd + "}")!["dayEnd"]!.ToJsonString(),
            after["dayEnd"]!.ToJsonString());
        Assert.Equal("dark", (string?)after["theme"]);
        SavedSearch saved = Assert.Single(store.ReadSavedSearches());
        Assert.Equal(("Work", "#work"), (saved.Name, saved.Query));
        Assert.Equal([SettingsStore.FileName], Directory.GetFiles(root).Select(Path.GetFileName));
    }

    [Fact]
    public void SaveSavedSearches_CreatesTheFolder_AndReadsABom()
    {
        SettingsStore store = new SettingsStore(root);
        store.SaveSavedSearches([new SavedSearch("Work", "#work")]);
        Assert.Equal("Work", Assert.Single(store.ReadSavedSearches()).Name);

        File.WriteAllBytes(FilePath, [0xEF, 0xBB, 0xBF, .. "{\"savedSearches\":[{\"name\":\"B\",\"query\":\"#b\"}]}"u8]);
        Assert.Equal("B", Assert.Single(store.ReadSavedSearches()).Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("nope")]
    [InlineData("[]")]
    public void Broken_Throws_AndIsNeverOverwritten(string text)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, text);
        SettingsStore store = new SettingsStore(root);

        Assert.Throws<SettingsStoreException>(() => store.ReadSavedSearches());
        Assert.Throws<SettingsStoreException>(() => store.SaveSavedSearches([new SavedSearch("Work", "#work")]));
        Assert.Equal(text, File.ReadAllText(FilePath));
    }

    [Fact]
    public void Oversized_Throws()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{" + new string(' ', (int)SettingsStore.MaxBytes) + "}");

        Assert.Throws<SettingsStoreException>(() => new SettingsStore(root).ReadSavedSearches());
    }

    // 207 AC-7: a missing file or property is an empty list, and nothing is created.
    [Theory]
    [InlineData(null)]
    [InlineData("{\"dayEnd\":{\"moved\":\"2026-11-01\"}}")]
    [InlineData("{\"savedSearches\":[]}")]
    public void ReadSavedSearches_MissingOrEmpty_GivesEmpty(string? text)
    {
        if (text is not null)
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(FilePath, text);
        }

        Assert.Empty(new SettingsStore(root).ReadSavedSearches());
        Assert.Equal(text is not null, Directory.Exists(root));
    }

    // 207 AC-7: saved in order, read back the same, every other property kept, written without BOM and no temp left.
    [Fact]
    public void SaveSavedSearches_RoundTrip_KeepsOtherProperties()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"theme\":\"dark\",\"dayEnd\":{\"moved\":\"2026-11-01\",\"x\":1}}");
        SettingsStore store = new SettingsStore(root);
        SavedSearch[] searches =
        [
            new SavedSearch("Open work", "#work and not #done"),
            new SavedSearch("Budget", "budget 2027"),
        ];

        store.SaveSavedSearches(searches);

        IReadOnlyList<SavedSearch> read = store.ReadSavedSearches();
        Assert.Equal(searches.Select(s => (s.Name, s.Query)), read.Select(s => (s.Name, s.Query)));
        string json = File.ReadAllText(FilePath);
        Assert.Contains("\"theme\": \"dark\"", json, StringComparison.Ordinal);
        Assert.Contains("\"x\": 1", json, StringComparison.Ordinal);
        Assert.Contains("\"savedSearches\": [", json, StringComparison.Ordinal);
        Assert.True(json.IndexOf("Open work", StringComparison.Ordinal) < json.IndexOf("Budget", StringComparison.Ordinal));
        Assert.NotEqual(0xEF, File.ReadAllBytes(FilePath)[0]);
        Assert.Equal([SettingsStore.FileName], Directory.GetFiles(root).Select(f => Path.GetFileName(f)!).ToArray());

        store.SaveSavedSearches([searches[1]]);
        Assert.Equal(["Budget"], store.ReadSavedSearches().Select(s => s.Name).ToArray());
    }

    // 1019 AC-3: a settings file with a saved work item number is read; so is an older full-text query that starts like
    // a work item filter, next to the others.
    [Fact]
    public void ReadSavedSearches_WorkItemQueries()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(
            FilePath,
            "{\"savedSearches\":[{\"name\":\"Item\",\"query\":\"#1234\"},{\"name\":\"Old\",\"query\":\"AB#1234 review\"}]}");

        Assert.Equal(
            ["#1234", "AB#1234 review"],
            new SettingsStore(root).ReadSavedSearches().Select(s => s.Query).ToArray());
    }

    // 207 AC-7: names are read back normalized (trimmed, whitespace runs collapsed).
    [Fact]
    public void ReadSavedSearches_NormalizesNames()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"savedSearches\":[{\"query\":\"#work\",\"name\":\"  Open \\t work \"}]}");

        SavedSearch saved = Assert.Single(new SettingsStore(root).ReadSavedSearches());

        Assert.Equal("Open work", saved.Name);
        Assert.Equal("#work", saved.Query);
    }

    // 207 AC-7: every broken shape throws on read and on save, and the file is never overwritten.
    [Theory]
    [InlineData("{\"savedSearches\":{}}")]
    [InlineData("{\"savedSearches\":null}")]
    [InlineData("{\"savedSearches\":\"#work\"}")]
    [InlineData("{\"savedSearches\":[1]}")]
    [InlineData("{\"savedSearches\":[null]}")]
    [InlineData("{\"savedSearches\":[[]]}")]
    [InlineData("{\"savedSearches\":[{\"name\":\"a\"}]}")]
    [InlineData("{\"savedSearches\":[{\"query\":\"#a\"}]}")]
    [InlineData("{\"savedSearches\":[{\"name\":\"a\",\"query\":\"#a\",\"x\":1}]}")]
    [InlineData("{\"savedSearches\":[{\"name\":1,\"query\":\"#a\"}]}")]
    [InlineData("{\"savedSearches\":[{\"name\":\"a\",\"query\":null}]}")]
    [InlineData("{\"savedSearches\":[{\"name\":\"a\",\"name\":\"b\",\"query\":\"#a\"}]}")]
    [InlineData("{\"savedSearches\":[{\"name\":\"   \",\"query\":\"#a\"}]}")]
    [InlineData("{\"savedSearches\":[{\"name\":\"a\\u0001b\",\"query\":\"#a\"}]}")]
    [InlineData("{\"savedSearches\":[{\"name\":\"a\",\"query\":\"ab\"}]}")]
    [InlineData("{\"savedSearches\":[{\"name\":\"a\",\"query\":\"  \"}]}")]
    [InlineData("{\"savedSearches\":[{\"name\":\"a\",\"query\":\"#a or #b\"}]}")]
    [InlineData("{\"savedSearches\":[{\"name\":\"a\",\"query\":\"#a\"},{\"name\":\"A\",\"query\":\"#b\"}]}")]
    [InlineData("long-name")]
    [InlineData("long-query")]
    [InlineData("too-many")]
    public void SavedSearches_Broken_Throws_AndIsNeverOverwritten(string text)
    {
        text = text switch
        {
            "long-name" => "{\"savedSearches\":[{\"name\":\"" + new string('n', 51) + "\",\"query\":\"#a\"}]}",
            "long-query" => "{\"savedSearches\":[{\"name\":\"a\",\"query\":\"" + new string('q', 201) + "\"}]}",
            "too-many" => "{\"savedSearches\":[" + string.Join(
                ",", Enumerable.Range(0, 51).Select(i => $"{{\"name\":\"n{i}\",\"query\":\"#a\"}}")) + "]}",
            _ => text,
        };
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, text);
        byte[] before = File.ReadAllBytes(FilePath);
        SettingsStore store = new SettingsStore(root);

        Assert.Throws<SettingsStoreException>(() => store.ReadSavedSearches());
        Assert.Throws<SettingsStoreException>(() => store.SaveSavedSearches([new SavedSearch("Work", "#work")]));
        Assert.Equal(before, File.ReadAllBytes(FilePath));
    }

    // 207 AC-7: the store writes only lists that keep the rules; 50 entries and 50-character names are fine.
    [Fact]
    public void SaveSavedSearches_BadList_ThrowsArgument_WritesNothing()
    {
        SettingsStore store = new SettingsStore(root);
        SavedSearch[] fifty = Enumerable.Range(0, 50).Select(i => new SavedSearch($"n{i}", "#a")).ToArray();

        Assert.Throws<ArgumentException>(() => store.SaveSavedSearches([.. fifty, new SavedSearch("n50", "#a")]));
        Assert.Throws<ArgumentException>(() => store.SaveSavedSearches([new SavedSearch(" a", "#a")]));
        Assert.Throws<ArgumentException>(() => store.SaveSavedSearches([new SavedSearch("a", "#a"), new SavedSearch("A", "#b")]));
        Assert.Throws<ArgumentException>(() => store.SaveSavedSearches([new SavedSearch("a", "x")]));
        Assert.False(File.Exists(FilePath));

        store.SaveSavedSearches([.. fifty.Take(49), new SavedSearch(new string('n', 50), "#a")]);
        Assert.Equal(50, store.ReadSavedSearches().Count);
    }

    // 207 security: the longest names and queries in non-ASCII and HTML-special characters are written unescaped, stay
    // under MaxBytes and read back.
    [Fact]
    public void SaveSavedSearches_LongestNonAscii_RoundTrips_UnderTheLimit()
    {
        SettingsStore store = new SettingsStore(root);
        string query = string.Concat(Enumerable.Repeat("äö<>&'+\"", 25));
        SavedSearch[] fifty = Enumerable.Range(0, SavedSearches.MaxCount)
            .Select(i => new SavedSearch(new string('ü', 48) + i.ToString("00", CultureInfo.InvariantCulture), query))
            .ToArray();

        store.SaveSavedSearches(fifty);

        Assert.True(new FileInfo(FilePath).Length <= SettingsStore.MaxBytes);
        Assert.Contains("üüü", File.ReadAllText(FilePath), StringComparison.Ordinal);
        Assert.Equal(
            fifty.Select(s => (s.Name, s.Query)).ToArray(),
            store.ReadSavedSearches().Select(s => (s.Name, s.Query)).ToArray());
    }

    // 207 security: a save that would make the file over MaxBytes throws and writes nothing, leaving no temp file.
    [Fact]
    public void SaveSavedSearches_OverTheLimit_Throws_Unchanged()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"padding\":\"" + new string('x', 65_500) + "\"}");
        byte[] before = File.ReadAllBytes(FilePath);
        SettingsStore store = new SettingsStore(root);

        Assert.Throws<SettingsTooLargeException>(
            () => store.SaveSavedSearches([new SavedSearch("Mine", "#work and not #done")]));
        Assert.Throws<SettingsTooLargeException>(() => store.SaveFetchTitles(true));

        Assert.Equal(before, File.ReadAllBytes(FilePath));
        Assert.Equal([SettingsStore.FileName], Directory.GetFiles(root).Select(f => Path.GetFileName(f)!).ToArray());
    }

    // 207 security: a lone surrogate makes a name invalid; a pair is fine. Built here because xUnit replaces lone
    // surrogates in InlineData.
    [Fact]
    public void NormalizeName_LoneSurrogate_GivesNull()
    {
        string high = char.ConvertFromUtf32(0x1F600)[..1];
        string low = char.ConvertFromUtf32(0x1F600)[1..];

        Assert.Null(SavedSearches.NormalizeName("a" + high + "b"));
        Assert.Null(SavedSearches.NormalizeName("a" + low));
        Assert.Null(SavedSearches.NormalizeName(low + high));
        Assert.Equal("a" + high + low, SavedSearches.NormalizeName("a" + high + low));
    }

    // 207 AC-6: name normalizing and the query rules.
    [Theory]
    [InlineData("  My \t  search  ", "My search")]
    [InlineData("a", "a")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("a\u0001", null)]
    [InlineData("a\u007f", null)]
    [InlineData("a\u202Eb", null)]
    [InlineData("a\u2066b", null)]
    [InlineData("a\u200Bb", null)]
    public void NormalizeName(string name, string? expected)
    {
        Assert.Equal(expected, SavedSearches.NormalizeName(name));
    }

    [Theory]
    [InlineData("abc", true)]
    [InlineData("  abc  ", true)]
    [InlineData("ab", false)]
    [InlineData("", false)]
    [InlineData("#a", true)]
    [InlineData("not #a and #b", true)]
    [InlineData("#a or #b", false)]
    [InlineData("not #a", false)]
    // 1019 AC-3, AC-9: work item numbers, alone and next to tags; a tag never starts with a digit.
    [InlineData("#1234", true)]
    [InlineData("AB#1234", true)]
    [InlineData("#1234 and not #done", true)]
    [InlineData("AB#1234 and #work", true)]
    [InlineData("#1abc", false)]
    [InlineData("#123abc", false)]
    [InlineData("#0123", false)]
    [InlineData("#1234 or #a", false)]
    [InlineData("not #1234", false)]
    // Could be saved as full text before job 1019, so still valid: refusing it would make the file unreadable.
    [InlineData("AB#1234 review", true)]
    public void IsValidQuery(string query, bool expected)
    {
        Assert.Equal(expected, SavedSearches.IsValidQuery(query));
        Assert.True(SavedSearches.IsValidQuery(new string('q', 200)));
        Assert.False(SavedSearches.IsValidQuery(new string('q', 201)));
    }

    // 217 AC-1: a missing file or section, or anything other than exactly {"enabled":<bool>}, is off; nothing is created.
    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("{\"outlook\":{\"enabled\":false}}")]
    [InlineData("{\"outlook\":true}")]
    [InlineData("{\"outlook\":null}")]
    [InlineData("{\"outlook\":{}}")]
    [InlineData("{\"outlook\":{\"enabled\":\"true\"}}")]
    [InlineData("{\"outlook\":{\"enabled\":1}}")]
    [InlineData("{\"outlook\":{\"enabled\":true,\"x\":1}}")]
    [InlineData("{\"outlook\":[true]}")]
    public void ReadOutlook_MissingOrOther_IsOff(string? text)
    {
        if (text is not null)
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(FilePath, text);
        }

        Assert.False(new SettingsStore(root).ReadOutlook());
        Assert.Equal(text is not null, Directory.Exists(root));
    }

    // 217 AC-1: exactly {"enabled":true} is on.
    [Fact]
    public void ReadOutlook_EnabledTrue_IsOn()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"outlook\":{\"enabled\":true}}");

        Assert.True(new SettingsStore(root).ReadOutlook());
    }

    // 217 AC-1: SaveOutlook writes exactly {"enabled":<bool>} and keeps dayEnd, savedSearches and every other
    // property equal in value; no temp file is left.
    [Fact]
    public void SaveOutlook_RoundTrip_KeepsDayEndAndSavedSearches()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(
            FilePath,
            "{\"theme\":\"dark\",\"dayEnd\":{\"worked\":\"2026-11-14T17:00\",\"moved\":\"2026-11-14\"},"
            + "\"savedSearches\":[{\"name\":\"Work\",\"query\":\"#work\"},{\"name\":\"Budget\",\"query\":\"budget 2027\"}]}");
        SettingsStore store = new SettingsStore(root);
        System.Text.Json.Nodes.JsonNode before = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!;

        store.SaveOutlook(true);

        Assert.True(store.ReadOutlook());
        System.Text.Json.Nodes.JsonNode after = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!;
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(before["dayEnd"], after["dayEnd"]));
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(before["savedSearches"], after["savedSearches"]));
        Assert.Equal("dark", (string?)after["theme"]);
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.Nodes.JsonNode.Parse("{\"enabled\":true}"), after["outlook"]));
        Assert.Equal([SettingsStore.FileName], Directory.GetFiles(root).Select(f => Path.GetFileName(f)!).ToArray());

        store.SaveOutlook(false);

        Assert.False(store.ReadOutlook());
        System.Text.Json.Nodes.JsonNode off = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!;
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(before["dayEnd"], off["dayEnd"]));
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(before["savedSearches"], off["savedSearches"]));
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.Nodes.JsonNode.Parse("{\"enabled\":false}"), off["outlook"]));
    }

    // 217 AC-1: SaveOutlook replaces a malformed outlook section, but creates the file when there is none.
    [Fact]
    public void SaveOutlook_ReplacesAnOtherOutlookValue_AndCreatesTheFile()
    {
        SettingsStore store = new SettingsStore(root);
        store.SaveOutlook(true);
        Assert.True(store.ReadOutlook());

        File.WriteAllText(FilePath, "{\"outlook\":{\"enabled\":true,\"x\":1}}");
        store.SaveOutlook(true);

        Assert.True(store.ReadOutlook());
        Assert.DoesNotContain("\"x\"", File.ReadAllText(FilePath), StringComparison.Ordinal);
    }

    // 217 AC-1: a broken settings.json (its savedSearches included) is never overwritten by SaveOutlook.
    [Theory]
    [InlineData("not json")]
    [InlineData("[1]")]
    [InlineData("{\"savedSearches\":5}")]
    public void SaveOutlook_Broken_Throws_AndIsNeverOverwritten(string text)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, text);
        byte[] before = File.ReadAllBytes(FilePath);

        Assert.Throws<SettingsStoreException>(() => new SettingsStore(root).SaveOutlook(true));
        Assert.Equal(before, File.ReadAllBytes(FilePath));
        Assert.Equal([SettingsStore.FileName], Directory.GetFiles(root).Select(f => Path.GetFileName(f)!).ToArray());
    }

    // 217 AC-1: a save that would make the file over MaxBytes throws and writes nothing.
    [Fact]
    public void SaveOutlook_OverTheLimit_Throws_Unchanged()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"padding\":\"" + new string('x', 65_516) + "\"}");
        byte[] before = File.ReadAllBytes(FilePath);

        Assert.Throws<SettingsTooLargeException>(() => new SettingsStore(root).SaveOutlook(true));
        Assert.Equal(before, File.ReadAllBytes(FilePath));
    }

    // 244 AC-9: a missing file or section, or anything but exactly {"fetchTitles":true}, is off; nothing is created.
    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("{\"paste\":{\"fetchTitles\":false}}")]
    [InlineData("{\"paste\":true}")]
    [InlineData("{\"paste\":{}}")]
    [InlineData("{\"paste\":{\"fetchTitles\":\"true\"}}")]
    [InlineData("{\"paste\":{\"fetchTitles\":true,\"x\":1}}")]
    [InlineData("{\"outlook\":{\"enabled\":true}}")]
    public void ReadFetchTitles_MissingOrOther_IsOff(string? text)
    {
        if (text is not null)
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(FilePath, text);
        }

        Assert.False(new SettingsStore(root).ReadFetchTitles());
        Assert.Equal(text is not null, Directory.Exists(root));
    }

    // 244 AC-9: a broken file throws on read.
    [Theory]
    [InlineData("not json")]
    [InlineData("[1]")]
    public void ReadFetchTitles_Broken_Throws(string text)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, text);

        Assert.Throws<SettingsStoreException>(() => new SettingsStore(root).ReadFetchTitles());
    }

    // 244 AC-9: SaveFetchTitles round-trips, writes exactly {"fetchTitles":<bool>} and keeps dayEnd, savedSearches,
    // boards, outlook and every other property equal in value.
    [Fact]
    public void SaveFetchTitles_RoundTrip_KeepsOthers()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(
            FilePath,
            "{\"theme\":\"dark\",\"dayEnd\":{\"worked\":\"2026-11-14T17:00\",\"moved\":\"2026-11-14\"},"
            + "\"savedSearches\":[{\"name\":\"Work\",\"query\":\"#work\"}],"
            + "\"boards\":[{\"tag\":\"work\",\"columns\":[\"todo\",\"done\"]}],\"outlook\":{\"enabled\":true}}");
        SettingsStore store = new SettingsStore(root);
        System.Text.Json.Nodes.JsonNode before = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!;

        store.SaveFetchTitles(true);

        Assert.True(store.ReadFetchTitles());
        System.Text.Json.Nodes.JsonNode on = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!;
        foreach (string key in new[] { "theme", "dayEnd", "savedSearches", "boards", "outlook" })
        {
            Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(before[key], on[key]), key);
        }

        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.Nodes.JsonNode.Parse("{\"fetchTitles\":true}"), on["paste"]));
        Assert.Equal([SettingsStore.FileName], Directory.GetFiles(root).Select(f => Path.GetFileName(f)!).ToArray());

        store.SaveFetchTitles(false);

        Assert.False(store.ReadFetchTitles());
        System.Text.Json.Nodes.JsonNode off = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!;
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(before["boards"], off["boards"]));
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.Nodes.JsonNode.Parse("{\"fetchTitles\":false}"), off["paste"]));
        Assert.Single(store.ReadBoards());
    }

    // 244 AC-9: a save creates the file when there is none.
    [Fact]
    public void SaveFetchTitles_CreatesTheFile()
    {
        SettingsStore store = new SettingsStore(root);

        store.SaveFetchTitles(true);

        Assert.True(store.ReadFetchTitles());
    }

    // 244 AC-9: a broken settings.json is never overwritten by SaveFetchTitles.
    [Theory]
    [InlineData("not json")]
    [InlineData("{\"savedSearches\":5}")]
    public void SaveFetchTitles_Broken_Throws_AndIsNeverOverwritten(string text)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, text);
        byte[] before = File.ReadAllBytes(FilePath);

        Assert.Throws<SettingsStoreException>(() => new SettingsStore(root).SaveFetchTitles(true));
        Assert.Equal(before, File.ReadAllBytes(FilePath));
    }

    // 244 AC-9: a folder that can't be written makes the save throw, and the file stays as it was.
    [Fact]
    public void SaveFetchTitles_ReadOnlyFolder_Throws_Unchanged()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"theme\":\"dark\"}");
        byte[] before = File.ReadAllBytes(FilePath);
        File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            if (CanWriteIn(root))
            {
                // Running as root: the folder stays writable, nothing to check.
                return;
            }

            Exception thrown = Assert.ThrowsAny<Exception>(() => new SettingsStore(root).SaveFetchTitles(true));
            Assert.True(thrown is IOException or UnauthorizedAccessException, thrown.GetType().Name);
            Assert.Equal(before, File.ReadAllBytes(FilePath));
        }
        finally
        {
            File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static bool CanWriteIn(string folder)
    {
        string probe = Path.Combine(folder, "probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(probe, "x");
            File.Delete(probe);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    // 242 AC-1: no file or no boards property gives no boards, and nothing is created.
    [Fact]
    public void ReadBoards_MissingFileOrProperty_GivesEmpty()
    {
        Assert.Empty(new SettingsStore(root).ReadBoards());
        Assert.False(Directory.Exists(root));

        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"dayEnd\":{\"moved\":\"2026-11-01\"}}");

        Assert.Empty(new SettingsStore(root).ReadBoards());
    }

    // 242 AC-1: tags are normalized, columns lower-cased, order kept.
    [Fact]
    public void ReadBoards_NormalizesTagsAndColumns_InSavedOrder()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath,
            "{\"boards\":[{\"tag\":\"#Launch\",\"columns\":[\"Todo\",\"doing\",\"DONE\"]},"
            + "{\"columns\":[\"a-1_b\"],\"tag\":\"#[Big  Plan]\"}]}");

        IReadOnlyList<BoardSetting> boards = new SettingsStore(root).ReadBoards();

        Assert.Equal(2, boards.Count);
        Assert.Equal("launch", boards[0].Tag);
        Assert.Equal(["todo", "doing", "done"], boards[0].Columns);
        Assert.Equal("big plan", boards[1].Tag);
        Assert.Equal(["a-1_b"], boards[1].Columns);
        Assert.Equal(nameof(BoardSetting), boards[0].ToString());
    }

    // 242 AC-1: the limits themselves are accepted: 12 columns, 40-character columns, 50 boards.
    [Fact]
    public void ReadBoards_AcceptsTheLimits()
    {
        Directory.CreateDirectory(root);
        string twelve = string.Join(",", Enumerable.Range(1, SettingsStore.MaxColumns).Select(n => "\"c" + n + "\""));
        string long40 = "\"a" + new string('b', BoardView.MaxColumnLength - 1) + "\"";
        string boards = string.Join(",", Enumerable.Range(1, SettingsStore.MaxBoards)
            .Select(n => "{\"tag\":\"t" + n + "\",\"columns\":[" + (n == 1 ? twelve : long40) + "]}"));
        File.WriteAllText(FilePath, "{\"boards\":[" + boards + "]}");

        IReadOnlyList<BoardSetting> read = new SettingsStore(root).ReadBoards();

        Assert.Equal(SettingsStore.MaxBoards, read.Count);
        Assert.Equal(SettingsStore.MaxColumns, read[0].Columns.Count);
        Assert.Equal(BoardView.MaxColumnLength, read[1].Columns[0].Length);
    }

    // 242 AC-1: anything else throws.
    [Theory]
    [InlineData("{\"boards\":5}")]
    [InlineData("{\"boards\":{}}")]
    [InlineData("{\"boards\":[5]}")]
    [InlineData("{\"boards\":[null]}")]
    [InlineData("{\"boards\":[{\"tag\":\"a\"}]}")]
    [InlineData("{\"boards\":[{\"columns\":[\"a\"]}]}")]
    [InlineData("{\"boards\":[{\"tag\":\"a\",\"columns\":[\"a\"],\"x\":1}]}")]
    [InlineData("{\"boards\":[{\"tag\":5,\"columns\":[\"a\"]}]}")]
    [InlineData("{\"boards\":[{\"tag\":\"\",\"columns\":[\"a\"]}]}")]
    [InlineData("{\"boards\":[{\"tag\":\"1abc\",\"columns\":[\"a\"]}]}")]
    [InlineData("{\"boards\":[{\"tag\":\"#a!b\",\"columns\":[\"a\"]}]}")]
    [InlineData("{\"boards\":[{\"tag\":\"a\",\"columns\":[]}]}")]
    [InlineData("{\"boards\":[{\"tag\":\"a\",\"columns\":\"a\"}]}")]
    [InlineData("{\"boards\":[{\"tag\":\"a\",\"columns\":[\"\"]}]}")]
    [InlineData("{\"boards\":[{\"tag\":\"a\",\"columns\":[\"1a\"]}]}")]
    [InlineData("{\"boards\":[{\"tag\":\"a\",\"columns\":[\"a b\"]}]}")]
    [InlineData("{\"boards\":[{\"tag\":\"a\",\"columns\":[\"a/b\"]}]}")]
    [InlineData("{\"boards\":[{\"tag\":\"a\",\"columns\":[\"ä\"]}]}")]
    [InlineData("{\"boards\":[{\"tag\":\"a\",\"columns\":[5]}]}")]
    [InlineData("{\"boards\":[{\"tag\":\"a\",\"columns\":[\"Todo\",\"todo\"]}]}")]
    [InlineData("{\"boards\":[{\"tag\":\"a\",\"columns\":[\"x\"]},{\"tag\":\"#A\",\"columns\":[\"y\"]}]}")]
    public void ReadBoards_Broken_Throws(string text)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, text);

        Assert.Throws<SettingsStoreException>(() => new SettingsStore(root).ReadBoards());
    }

    // 242 AC-1: over the limits throws: 13 columns, a 41-character column, 51 boards.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ReadBoards_OverTheLimits_Throws(int which)
    {
        Directory.CreateDirectory(root);
        string text = which switch
        {
            0 => "{\"boards\":[{\"tag\":\"a\",\"columns\":["
                + string.Join(",", Enumerable.Range(1, SettingsStore.MaxColumns + 1).Select(n => "\"c" + n + "\"")) + "]}]}",
            1 => "{\"boards\":[{\"tag\":\"a\",\"columns\":[\"a" + new string('b', BoardView.MaxColumnLength) + "\"]}]}",
            _ => "{\"boards\":[" + string.Join(",", Enumerable.Range(1, SettingsStore.MaxBoards + 1)
                .Select(n => "{\"tag\":\"t" + n + "\",\"columns\":[\"a\"]}")) + "]}",
        };
        File.WriteAllText(FilePath, text);

        Assert.Throws<SettingsStoreException>(() => new SettingsStore(root).ReadBoards());
    }

    // 242 AC-1: every write keeps boards as it was (compared as parsed JSON).
    [Fact]
    public void Writes_KeepBoards()
    {
        Directory.CreateDirectory(root);
        const string Boards = "[{\"tag\":\"Launch\",\"columns\":[\"Todo\",\"doing\"]}]";
        File.WriteAllText(FilePath, "{\"boards\":" + Boards + "}");
        SettingsStore store = new SettingsStore(root);
        System.Text.Json.Nodes.JsonNode expected = System.Text.Json.Nodes.JsonNode.Parse(Boards)!;

        store.SaveSavedSearches([new SavedSearch("Plan", "#plan")]);
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(expected,
            System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!["boards"]));

        store.SaveFetchTitles(true);
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(expected,
            System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!["boards"]));

        store.SaveOutlook(true);
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(expected,
            System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!["boards"]));
        Assert.Equal(["todo", "doing"], store.ReadBoards()[0].Columns);
    }

    // 260 AC-8: the screenshot folder.
    private string ShotFolder => Path.Combine(parent, "shots");

    [Fact]
    public void ReadScreenshotFolder_MissingFileOrKey_GivesNull()
    {
        Assert.Null(new SettingsStore(root).ReadScreenshotFolder());
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"theme\":\"dark\"}");

        Assert.Null(new SettingsStore(root).ReadScreenshotFolder());
    }

    [Fact]
    public void SaveAndRemoveScreenshotFolder_KeepOtherProperties()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(
            FilePath,
            "{\"theme\":\"dark\",\"dayEnd\":{\"worked\":\"2026-11-14T17:30\"},"
                + "\"savedSearches\":[{\"name\":\"Open\",\"query\":\"todo\"}],"
                + "\"boards\":[{\"tag\":\"work\",\"columns\":[\"todo\"]}],\"paste\":{\"fetchTitles\":true}}");
        SettingsStore store = new SettingsStore(root);

        store.SaveScreenshotFolder(ShotFolder);

        Assert.Equal(ShotFolder, store.ReadScreenshotFolder());
        AssertOthersKept(store);

        Assert.True(store.RemoveScreenshotFolder());

        Assert.Null(store.ReadScreenshotFolder());
        Assert.DoesNotContain("screenshots", File.ReadAllText(FilePath), StringComparison.Ordinal);
        AssertOthersKept(store);
    }

    private void AssertOthersKept(SettingsStore store)
    {
        Assert.Contains("\"theme\": \"dark\"", File.ReadAllText(FilePath), StringComparison.Ordinal);
        Assert.Equal(
            "2026-11-14T17:30",
            (string?)System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!["dayEnd"]!["worked"]);
        Assert.Equal("Open", Assert.Single(store.ReadSavedSearches()).Name);
        Assert.Equal("work", Assert.Single(store.ReadBoards()).Tag);
        Assert.True(store.ReadFetchTitles());
    }

    [Fact]
    public void RemoveScreenshotFolder_NotSet_WritesNothing()
    {
        Assert.False(new SettingsStore(root).RemoveScreenshotFolder());
        Assert.False(Directory.Exists(root));

        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"theme\":\"dark\"}");
        Assert.False(new SettingsStore(root).RemoveScreenshotFolder());
        Assert.Equal("{\"theme\":\"dark\"}", File.ReadAllText(FilePath));
    }

    [Theory]
    [InlineData("42")]
    [InlineData("\"x\"")]
    [InlineData("{}")]
    [InlineData("{\"folder\":42}")]
    [InlineData("{\"folder\":\"relative/shots\"}")]
    [InlineData("{\"folder\":\"\"}")]
    [InlineData("{\"folder\":\"/a\\u0001b\",\"x\":1}")]
    public void ReadScreenshotFolder_BrokenValue_Throws(string value)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"screenshots\":" + value + "}");

        Assert.Throws<SettingsStoreException>(() => new SettingsStore(root).ReadScreenshotFolder());
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative/shots")]
    [InlineData("long")]
    [InlineData("control")]
    public void SaveScreenshotFolder_InvalidShape_ThrowsAndWritesNothing(string kind)
    {
        string folder = kind switch
        {
            "long" => Path.Combine(parent, new string('a', SettingsStore.MaxScreenshotFolderLength)),
            "control" => Path.Combine(parent, "a\u0007b"),
            _ => kind,
        };

        Assert.Throws<ArgumentException>(() => new SettingsStore(root).SaveScreenshotFolder(folder));
        Assert.False(Directory.Exists(root));
    }

    // ---- 1079: the backup folder and the time of the last backup ----

    [Fact]
    public void ReadBackup_MissingFileOrKey_GivesNull()
    {
        Assert.Null(new SettingsStore(root).ReadBackup());
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"theme\":\"dark\"}");

        Assert.Null(new SettingsStore(root).ReadBackup());
    }

    // 1079 AC-9, AC-12: folder and time each keep the other and every other property.
    [Fact]
    public void SaveBackup_RoundTrips_KeepsOtherProperties()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(
            FilePath,
            "{\"theme\":\"dark\",\"dayEnd\":{\"worked\":\"2026-11-14T17:30\"},"
                + "\"savedSearches\":[{\"name\":\"Open\",\"query\":\"todo\"}],"
                + "\"boards\":[{\"tag\":\"work\",\"columns\":[\"todo\"]}],\"paste\":{\"fetchTitles\":true}}");
        SettingsStore store = new SettingsStore(root);
        string other = Path.Combine(parent, "other");

        store.SaveBackupFolder(ShotFolder);
        Assert.Equal(new BackupSetting(ShotFolder, null), store.ReadBackup());

        store.SaveBackupTime(new DateTime(2026, 12, 28, 8, 5, 30, DateTimeKind.Utc));
        store.SaveBackupFolder(other);

        BackupSetting saved = store.ReadBackup()!;
        Assert.Equal(new BackupSetting(other, new DateTime(2026, 12, 28, 8, 5, 30, DateTimeKind.Utc)), saved);
        Assert.Equal(DateTimeKind.Utc, saved.LastUtc!.Value.Kind);
        Assert.Contains("\"last\": \"2026-12-28T08:05:30Z\"", File.ReadAllText(FilePath), StringComparison.Ordinal);
        AssertOthersKept(store);
    }

    [Theory]
    [InlineData("42")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"folder\":\"relative\"}")]
    [InlineData("{\"folder\":\"<folder>\",\"last\":5}")]
    [InlineData("{\"folder\":\"<folder>\",\"last\":null}")]
    [InlineData("{\"folder\":\"<folder>\",\"last\":\"2026-12-28 08:05\"}")]
    [InlineData("{\"folder\":\"<folder>\",\"x\":1}")]
    public void Backup_BrokenValue_ThrowsUntilAFolderIsSaved(string value)
    {
        Directory.CreateDirectory(root);
        string folder = ShotFolder.Replace("\\", "\\\\", StringComparison.Ordinal);
        File.WriteAllText(FilePath, "{\"backup\":" + value.Replace("<folder>", folder, StringComparison.Ordinal) + "}");
        SettingsStore store = new SettingsStore(root);
        string before = File.ReadAllText(FilePath);

        Assert.Throws<SettingsStoreException>(() => store.ReadBackup());
        Assert.Throws<SettingsStoreException>(() => store.SaveBackupTime(new DateTime(2026, 12, 28, 8, 5, 0, DateTimeKind.Utc)));
        Assert.Equal(before, File.ReadAllText(FilePath));

        store.SaveBackupFolder(ShotFolder);
        Assert.Equal(new BackupSetting(ShotFolder, null), store.ReadBackup());
    }

    [Fact]
    public void SaveBackup_InvalidFolderOrNoFolder_WritesNothing()
    {
        SettingsStore store = new SettingsStore(root);

        Assert.Throws<ArgumentException>(() => store.SaveBackupFolder("relative"));
        Assert.Throws<SettingsStoreException>(() => store.SaveBackupTime(new DateTime(2026, 12, 28, 8, 5, 0, DateTimeKind.Utc)));

        Assert.False(Directory.Exists(root));
    }

    // ---- 341: the theme ----

    // 341 AC-1: a missing file or section, or anything but exactly {"theme":"system"|"light"|"dark"|"cream"}, is System; a
    // missing file creates nothing.
    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("{\"appearance\":{\"theme\":\"system\"}}")]
    [InlineData("{\"appearance\":{\"theme\":\"Dark\"}}")]
    [InlineData("{\"appearance\":{\"theme\":\"LIGHT\"}}")]
    [InlineData("{\"appearance\":{\"theme\":\" dark\"}}")]
    [InlineData("{\"appearance\":{\"theme\":\"blue\"}}")]
    [InlineData("{\"appearance\":{\"theme\":\"Cream\"}}")]
    [InlineData("{\"appearance\":{\"theme\":\"CREAM\"}}")]
    [InlineData("{\"appearance\":{\"theme\":1}}")]
    [InlineData("{\"appearance\":{\"theme\":null}}")]
    [InlineData("{\"appearance\":{\"theme\":[\"dark\"]}}")]
    [InlineData("{\"appearance\":{\"theme\":\"dark\",\"x\":1}}")]
    [InlineData("{\"appearance\":{}}")]
    [InlineData("{\"appearance\":\"dark\"}")]
    [InlineData("{\"appearance\":[\"dark\"]}")]
    [InlineData("{\"theme\":\"dark\"}")]
    public void ReadTheme_MissingOrOther_IsSystem(string? text)
    {
        if (text is not null)
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(FilePath, text);
        }

        Assert.Equal(AppTheme.System, new SettingsStore(root).ReadTheme());
        Assert.Equal(text is not null, Directory.Exists(root));
    }

    // 341 AC-1: each valid value is read as its theme, broken savedSearches elsewhere included.
    [Theory]
    [InlineData("light", nameof(AppTheme.Light))]
    [InlineData("dark", nameof(AppTheme.Dark))]
    [InlineData("system", nameof(AppTheme.System))]
    [InlineData("cream", nameof(AppTheme.Cream))]
    public void ReadTheme_ValidValue_GivesTheme(string name, string expectedName)
    {
        AppTheme expected = Enum.Parse<AppTheme>(expectedName);
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"savedSearches\":5,\"appearance\":{\"theme\":\"" + name + "\"}}");

        Assert.Equal(expected, new SettingsStore(root).ReadTheme());
    }

    // 341 AC-1: a file that isn't a JSON object, or can't be read, throws.
    [Theory]
    [InlineData("not json")]
    [InlineData("[1]")]
    [InlineData("\"dark\"")]
    public void ReadTheme_Broken_Throws(string text)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, text);

        Assert.Throws<SettingsStoreException>(() => new SettingsStore(root).ReadTheme());
    }

    // 341 AC-1: a folder in place of the file can't be read.
    [Fact]
    public void ReadTheme_FolderInPlace_Throws()
    {
        Directory.CreateDirectory(FilePath);

        Assert.Throws<SettingsStoreException>(() => new SettingsStore(root).ReadTheme());
    }

    // 341 AC-2: each theme is written as {"theme":"<lower-case name>"}, replacing what appearance held, keeping every
    // other property equal in value.
    [Theory]
    [InlineData(nameof(AppTheme.System), "system")]
    [InlineData(nameof(AppTheme.Light), "light")]
    [InlineData(nameof(AppTheme.Dark), "dark")]
    [InlineData(nameof(AppTheme.Cream), "cream")]
    public void SaveTheme_WritesName_ReplacesAppearance_KeepsOthers(string themeName, string name)
    {
        AppTheme theme = Enum.Parse<AppTheme>(themeName);
        Directory.CreateDirectory(root);
        File.WriteAllText(
            FilePath,
            "{\"theme\":\"x\",\"dayEnd\":{\"worked\":\"2026-11-14T17:00\",\"moved\":\"2026-11-14\"},"
            + "\"savedSearches\":[{\"name\":\"Work\",\"query\":\"#work\"}],"
            + "\"boards\":[{\"tag\":\"work\",\"columns\":[\"todo\",\"done\"]}],\"outlook\":{\"enabled\":true},"
            + "\"paste\":{\"fetchTitles\":true},\"appearance\":{\"theme\":\"blue\",\"extra\":[1]}}");
        SettingsStore store = new SettingsStore(root);
        System.Text.Json.Nodes.JsonNode before = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!;

        store.SaveTheme(theme);

        Assert.Equal(theme, store.ReadTheme());
        System.Text.Json.Nodes.JsonNode after = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!;
        foreach (string key in new[] { "theme", "dayEnd", "savedSearches", "boards", "outlook", "paste" })
        {
            Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(before[key], after[key]), key);
        }

        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.Nodes.JsonNode.Parse("{\"theme\":\"" + name + "\"}"), after["appearance"]));
        Assert.Equal(7, after.AsObject().Count);
        Assert.Equal([SettingsStore.FileName], Directory.GetFiles(root).Select(f => Path.GetFileName(f)!).ToArray());
    }

    // 341 AC-2: a save creates the folder and the file when there are none.
    [Fact]
    public void SaveTheme_CreatesTheFile()
    {
        SettingsStore store = new SettingsStore(root);

        store.SaveTheme(AppTheme.Dark);

        Assert.Equal(AppTheme.Dark, store.ReadTheme());
        Assert.Equal("{\n  \"appearance\": {\n    \"theme\": \"dark\"\n  }\n}\n", File.ReadAllText(FilePath));
    }

    // 341 AC-2: a broken file (not an object, not JSON, broken savedSearches) is never overwritten.
    [Theory]
    [InlineData("not json")]
    [InlineData("[1]")]
    [InlineData("{\"savedSearches\":[{\"name\":\"\",\"query\":\"#work\"}]}")]
    [InlineData("{\"savedSearches\":5}")]
    public void SaveTheme_Broken_Throws_AndIsNeverOverwritten(string text)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, text);
        byte[] before = File.ReadAllBytes(FilePath);

        Assert.Throws<SettingsStoreException>(() => new SettingsStore(root).SaveTheme(AppTheme.Light));
        Assert.Equal(before, File.ReadAllBytes(FilePath));
        Assert.Equal([SettingsStore.FileName], Directory.GetFiles(root).Select(f => Path.GetFileName(f)!).ToArray());
    }

    // 341 AC-2: a save that would make the file over MaxBytes throws and writes nothing.
    [Fact]
    public void SaveTheme_OverTheLimit_Throws_Unchanged()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"padding\":\"" + new string('x', 65_516) + "\"}");
        byte[] before = File.ReadAllBytes(FilePath);

        Assert.Throws<SettingsTooLargeException>(() => new SettingsStore(root).SaveTheme(AppTheme.Dark));
        Assert.Equal(before, File.ReadAllBytes(FilePath));
        Assert.Equal([SettingsStore.FileName], Directory.GetFiles(root).Select(f => Path.GetFileName(f)!).ToArray());
    }

    // 341: the fixed names, the only theme text that reaches the page.
    [Fact]
    public void ThemeName_IsLowerCaseName()
    {
        Assert.Equal("system", SettingsStore.ThemeName(AppTheme.System));
        Assert.Equal("light", SettingsStore.ThemeName(AppTheme.Light));
        Assert.Equal("dark", SettingsStore.ThemeName(AppTheme.Dark));
        Assert.Equal("cream", SettingsStore.ThemeName(AppTheme.Cream));
        Assert.Throws<ArgumentOutOfRangeException>(() => SettingsStore.ThemeName((AppTheme)7));
    }

    // 490 AC-1: a missing file or a missing sidebars property gives the default layout and creates nothing.
    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("{\"theme\":\"dark\"}")]
    [InlineData("{\"sidebars\":5}")]
    [InlineData("{\"sidebars\":[]}")]
    public void ReadSidebars_Missing_IsDefault(string? text)
    {
        if (text is not null)
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(FilePath, text);
        }

        Assert.Equal(SidebarLayout.Default, new SettingsStore(root).ReadSidebars());
        Assert.Equal(text is not null, Directory.Exists(root));
    }

    // 490 AC-1: valid sides are read; extra properties are ignored.
    [Fact]
    public void ReadSidebars_Valid_GivesStoredLayout()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(
            FilePath,
            "{\"sidebars\":{\"left\":{\"width\":160,\"collapsed\":true,\"x\":1},\"right\":{\"width\":520,\"collapsed\":false}}}");

        Assert.Equal(new SidebarLayout(160, true, 520, false), new SettingsStore(root).ReadSidebars());
    }

    // 490 AC-1: a side whose width isn't an integer in bounds, or whose collapsed isn't a boolean, is that side's
    // default; the other side is still read.
    [Theory]
    [InlineData("{\"width\":159,\"collapsed\":true}")]
    [InlineData("{\"width\":481,\"collapsed\":true}")]
    [InlineData("{\"width\":300.5,\"collapsed\":true}")]
    [InlineData("{\"width\":\"300\",\"collapsed\":true}")]
    [InlineData("{\"width\":300,\"collapsed\":\"true\"}")]
    [InlineData("{\"width\":300,\"collapsed\":1}")]
    [InlineData("{\"width\":300}")]
    [InlineData("{\"collapsed\":true}")]
    [InlineData("5")]
    [InlineData("null")]
    public void ReadSidebars_BadSide_FallsBackForThatSide(string left)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"sidebars\":{\"left\":" + left + ",\"right\":{\"width\":400,\"collapsed\":true}}}");

        Assert.Equal(new SidebarLayout(240, false, 400, true), new SettingsStore(root).ReadSidebars());
    }

    // 490 AC-1: a file that isn't a JSON object, or a folder in its place, throws.
    [Theory]
    [InlineData("not json")]
    [InlineData("[1]")]
    public void ReadSidebars_Broken_Throws(string text)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, text);

        Assert.Throws<SettingsStoreException>(() => new SettingsStore(root).ReadSidebars());
    }

    [Fact]
    public void ReadSidebars_FolderInPlace_Throws()
    {
        Directory.CreateDirectory(FilePath);

        Assert.Throws<SettingsStoreException>(() => new SettingsStore(root).ReadSidebars());
    }

    // 490 AC-2: a save writes exactly the sidebars shape, replaces what it held, keeps the other properties and
    // round-trips.
    [Fact]
    public void SaveSidebars_ReplacesSidebars_KeepsOthers_RoundTrips()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(
            FilePath,
            "{\"appearance\":{\"theme\":\"dark\"},\"dayEnd\":{\"moved\":\"2026-11-14\"},"
            + "\"savedSearches\":[{\"name\":\"Work\",\"query\":\"#work\"}],\"sidebars\":{\"old\":[1]}}");
        SettingsStore store = new SettingsStore(root);
        System.Text.Json.Nodes.JsonNode before = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!;
        SidebarLayout layout = new(300, true, 216, false);

        store.SaveSidebars(layout);

        Assert.Equal(layout, store.ReadSidebars());
        System.Text.Json.Nodes.JsonNode after = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!;
        foreach (string key in new[] { "appearance", "dayEnd", "savedSearches" })
        {
            Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(before[key], after[key]), key);
        }

        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.Nodes.JsonNode.Parse(
                "{\"left\":{\"width\":300,\"collapsed\":true},\"right\":{\"width\":216,\"collapsed\":false}}"),
            after["sidebars"]));
        Assert.Equal(4, after.AsObject().Count);
        Assert.Equal([SettingsStore.FileName], Directory.GetFiles(root).Select(f => Path.GetFileName(f)!).ToArray());
    }

    // 490 AC-2: a save creates the folder and the file when there are none.
    [Fact]
    public void SaveSidebars_CreatesTheFile()
    {
        SettingsStore store = new SettingsStore(root);

        store.SaveSidebars(SidebarLayout.Default);

        Assert.Equal(SidebarLayout.Default, store.ReadSidebars());
        Assert.Equal(
            "{\n  \"sidebars\": {\n    \"left\": {\n      \"width\": 240,\n      \"collapsed\": false\n    },\n"
            + "    \"right\": {\n      \"width\": 280,\n      \"collapsed\": false\n    }\n  }\n}\n",
            File.ReadAllText(FilePath));
    }

    // 490 AC-2: a width outside its bounds throws and writes nothing.
    [Theory]
    [InlineData(159, 280)]
    [InlineData(481, 280)]
    [InlineData(240, 199)]
    [InlineData(240, 521)]
    public void SaveSidebars_OutOfRange_Throws_WritesNothing(int left, int right)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"theme\":\"x\"}");
        byte[] before = File.ReadAllBytes(FilePath);

        Assert.Throws<ArgumentOutOfRangeException>(() => new SettingsStore(root).SaveSidebars(new SidebarLayout(left, false, right, false)));
        Assert.Equal(before, File.ReadAllBytes(FilePath));
        Assert.Equal([SettingsStore.FileName], Directory.GetFiles(root).Select(f => Path.GetFileName(f)!).ToArray());
    }

    // 490 AC-2: a broken file is never overwritten.
    [Theory]
    [InlineData("not json")]
    [InlineData("[1]")]
    public void SaveSidebars_Broken_Throws_AndIsNeverOverwritten(string text)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, text);
        byte[] before = File.ReadAllBytes(FilePath);

        Assert.Throws<SettingsStoreException>(() => new SettingsStore(root).SaveSidebars(SidebarLayout.Default));
        Assert.Equal(before, File.ReadAllBytes(FilePath));
    }

    // 490 AC-2: a save that would make the file over MaxBytes throws and writes nothing.
    [Fact]
    public void SaveSidebars_OverTheLimit_Throws_Unchanged()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"padding\":\"" + new string('x', 65_516) + "\"}");
        byte[] before = File.ReadAllBytes(FilePath);

        Assert.Throws<SettingsTooLargeException>(() => new SettingsStore(root).SaveSidebars(SidebarLayout.Default));
        Assert.Equal(before, File.ReadAllBytes(FilePath));
        Assert.Equal([SettingsStore.FileName], Directory.GetFiles(root).Select(f => Path.GetFileName(f)!).ToArray());
    }

    // 579 AC-4: a custom theme choice.
    [Fact]
    public void SaveThemeChoice_Custom_StoresPrefixedSlug_AndKeepsOtherProperties()
    {
        Directory.CreateDirectory(root);
        string settingsPath = Path.Combine(root, SettingsStore.FileName);
        File.WriteAllText(settingsPath, "{\"other\":{\"x\":1},\"appearance\":{\"theme\":\"dark\"}}");
        SettingsStore settings = new SettingsStore(root);

        settings.SaveThemeChoice(ThemeChoice.Custom("ocean"));

        JsonObject saved = JsonNode.Parse(File.ReadAllText(settingsPath))!.AsObject();
        Assert.Equal(1, (int?)saved["other"]!["x"]);
        Assert.Equal("custom:ocean", (string?)saved["appearance"]!["theme"]);
        Assert.Equal(ThemeChoice.Custom("ocean"), settings.ReadThemeChoice());
        Assert.Equal(AppTheme.System, settings.ReadTheme());
    }

    [Theory]
    [InlineData("custom:")]
    [InlineData("custom:../x")]
    [InlineData("custom:A")]
    [InlineData("Custom:ocean")]
    [InlineData("custom:a/b")]
    public void ReadThemeChoice_Malformed_IsSystem(string value)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, SettingsStore.FileName), new JsonObject
        {
            ["appearance"] = new JsonObject { ["theme"] = value },
        }.ToJsonString());

        Assert.Equal(ThemeChoice.Of(AppTheme.System), new SettingsStore(root).ReadThemeChoice());
    }

    // 688 AC-1: no file or no keyBindings gives the defaults.
    [Theory]
    [InlineData(null)]
    [InlineData("{\"theme\":\"dark\"}")]
    [InlineData("{\"keyBindings\":[]}")]
    [InlineData("{\"keyBindings\":\"Mod+G\"}")]
    [InlineData("{\"keyBindings\":{}}")]
    public void ReadKeyBindings_Missing_IsDefault(string? text)
    {
        if (text is not null)
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(FilePath, text);
        }

        Assert.True(new SettingsStore(root).ReadKeyBindings().IsAllDefault);
    }

    // 688 AC-2: only the non-default entry is written, the other properties stay, and the read gives the map back.
    [Fact]
    public void SaveKeyBindings_WritesOnlyOverrides_KeepsOthers_RoundTrips()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"theme\":\"dark\",\"outlook\":{\"enabled\":true}}");
        KeyBindingMap map = KeyBindingMap.Default.With(KeyAction.FocusMode, new KeyBinding(true, 'G'));

        new SettingsStore(root).SaveKeyBindings(map);

        JsonObject saved = Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(FilePath)));
        Assert.Equal("dark", saved["theme"]!.GetValue<string>());
        Assert.True(saved["outlook"]!["enabled"]!.GetValue<bool>());
        JsonObject section = Assert.IsType<JsonObject>(saved["keyBindings"]);
        KeyValuePair<string, JsonNode?> only = Assert.Single(section);
        Assert.Equal("focusMode", only.Key);
        Assert.Equal("Mod+Shift+G", only.Value!.GetValue<string>());
        Assert.Contains("\"Mod+Shift+G\"", File.ReadAllText(FilePath), StringComparison.Ordinal);
        KeyBindingMap read = new SettingsStore(root).ReadKeyBindings();
        Assert.Equal(map.Overrides, read.Overrides);
        Assert.Equal(new KeyBinding(true, 'G'), read.Of(KeyAction.FocusMode));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    // 688 AC-2: saving the defaults removes keyBindings and keeps the rest.
    [Fact]
    public void SaveKeyBindings_Defaults_RemovesTheSection()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"theme\":\"dark\",\"keyBindings\":{\"focusMode\":\"Mod+Shift+G\"}}");

        new SettingsStore(root).SaveKeyBindings(KeyBindingMap.Default);

        JsonObject saved = Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(FilePath)));
        Assert.False(saved.ContainsKey("keyBindings"));
        Assert.Equal("dark", saved["theme"]!.GetValue<string>());
    }

    // 688 AC-2: a map with a reserved key or a clash is refused before anything is read or written.
    [Fact]
    public void SaveKeyBindings_InvalidMap_ThrowsAndWritesNothing()
    {
        SettingsStore store = new SettingsStore(root);
        Assert.Throws<ArgumentException>(
            () => store.SaveKeyBindings(KeyBindingMap.Default.With(KeyAction.FocusMode, new KeyBinding(false, 'A'))));
        Assert.Throws<ArgumentException>(
            () => store.SaveKeyBindings(KeyBindingMap.Default.With(KeyAction.FocusMode, new KeyBinding(false, 'K'))));
        Assert.False(File.Exists(FilePath));
    }

    // 688: the write throws like SaveSidebars: a broken file is never overwritten, a folder in place throws.
    [Fact]
    public void SaveKeyBindings_BrokenFile_ThrowsAndKeepsIt()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{broken");
        KeyBindingMap map = KeyBindingMap.Default.With(KeyAction.FocusMode, new KeyBinding(true, 'G'));

        Assert.Throws<SettingsStoreException>(() => new SettingsStore(root).SaveKeyBindings(map));
        Assert.Equal("{broken", File.ReadAllText(FilePath));

        File.Delete(FilePath);
        Directory.CreateDirectory(FilePath);
        Assert.Throws<SettingsStoreException>(() => new SettingsStore(root).SaveKeyBindings(map));
    }

    // 688: the 64 KiB rule holds for this write too.
    [Fact]
    public void SaveKeyBindings_TooLarge_ThrowsAndWritesNothing()
    {
        Directory.CreateDirectory(root);
        string big = "{\"other\":\"" + new string('x', (int)SettingsStore.MaxBytes - 40) + "\"}";
        File.WriteAllText(FilePath, big);
        KeyBindingMap map = KeyBindingMap.Default.With(KeyAction.FocusMode, new KeyBinding(true, 'G'));

        Assert.Throws<SettingsTooLargeException>(() => new SettingsStore(root).SaveKeyBindings(map));
        Assert.Equal(big, File.ReadAllText(FilePath));
    }

    // 688 AC-3: unknown ids, non-strings, malformed and reserved values are ignored; the valid entry is kept.
    [Fact]
    public void ReadKeyBindings_BadEntries_AreIgnored()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(
            FilePath,
            "{\"keyBindings\":{\"newNote\":\"Mod+D\",\"commandPalette\":5,\"quickSwitcher\":null,"
            + "\"focusMode\":\"Mod+Alt+J\",\"search\":\"Mod+1\",\"openSource\":\"J\",\"saveNote\":\"Mod+JJ\"}}");
        Assert.True(new SettingsStore(root).ReadKeyBindings().IsAllDefault);

        File.WriteAllText(
            FilePath, "{\"keyBindings\":{\"focusMode\":\"Mod+Shift+C\",\"search\":\"Mod+A\",\"saveNote\":\"Mod+D\"}}");
        KeyBindingMap map = new SettingsStore(root).ReadKeyBindings();
        Assert.Equal(KeyBindings.Default(KeyAction.FocusMode), map.Of(KeyAction.FocusMode));
        Assert.Equal(KeyBindings.Default(KeyAction.Search), map.Of(KeyAction.Search));
        Assert.Equal(new KeyBinding(false, 'D'), map.Of(KeyAction.SaveNote));
    }

    // 688 AC-3: clashing overrides are dropped, a saved swap is kept.
    [Fact]
    public void ReadKeyBindings_Clash_Dropped_SwapKept()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"keyBindings\":{\"focusMode\":\"Mod+K\",\"saveNote\":\"Mod+D\",\"search\":\"Mod+D\"}}");
        Assert.True(new SettingsStore(root).ReadKeyBindings().IsAllDefault);

        File.WriteAllText(FilePath, "{\"keyBindings\":{\"focusMode\":\"Mod+Shift+U\",\"search\":\"Mod+Shift+F\"}}");
        KeyBindingMap swap = new SettingsStore(root).ReadKeyBindings();
        Assert.Equal(new KeyBinding(true, 'U'), swap.Of(KeyAction.FocusMode));
        Assert.Equal(new KeyBinding(true, 'F'), swap.Of(KeyAction.Search));
    }

    // 688 AC-3: a file that is not a JSON object still throws.
    [Theory]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("{broken")]
    public void ReadKeyBindings_NotAnObject_Throws(string text)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, text);
        Assert.Throws<SettingsStoreException>(() => new SettingsStore(root).ReadKeyBindings());
    }

    // 696 AC-7: a missing file or key, or a value that isn't an array, folds nothing.
    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("{\"sidebarFolds\":5}")]
    [InlineData("{\"sidebarFolds\":\"pinned\"}")]
    [InlineData("{\"sidebarFolds\":{\"pinned\":true}}")]
    [InlineData("{\"sidebarFolds\":null}")]
    public void ReadSidebarFolds_MissingOrNotArray_NoneFolded(string? text)
    {
        if (text is not null)
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(FilePath, text);
        }

        Assert.Empty(new SettingsStore(root).ReadSidebarFolds());
    }

    // 696 AC-7: unknown, non-string and repeated ids are skipped (exact case only).
    [Fact]
    public void ReadSidebarFolds_SkipsUnknownAndRepeated()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(
            FilePath,
            "{\"sidebarFolds\":[\"recent\",\"Pinned\",\"folders\",1,null,[\"pinned\"],\"recent\",\"saved-searches\"]}");

        IReadOnlySet<SidebarSection> folded = new SettingsStore(root).ReadSidebarFolds();

        Assert.Equal(
            [SidebarSection.SavedSearches, SidebarSection.Recent],
            folded.Order().ToArray());
    }

    // 696 AC-7: a file that isn't a JSON object, or a folder in its place, throws.
    [Theory]
    [InlineData("not json")]
    [InlineData("[1]")]
    public void ReadSidebarFolds_Broken_Throws(string text)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, text);

        Assert.Throws<SettingsStoreException>(() => new SettingsStore(root).ReadSidebarFolds());
    }

    // 696 AC-7: every subset round-trips, stored as the ids in sidebar order, and every other property is kept.
    [Fact]
    public void SaveSidebarFolds_RoundTripsEverySubset_KeepsOthers()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(
            FilePath,
            "{\"appearance\":{\"theme\":\"dark\"},\"sidebars\":{\"left\":{\"width\":300,\"collapsed\":true},"
            + "\"right\":{\"width\":216,\"collapsed\":false}},\"savedSearches\":[{\"name\":\"Work\",\"query\":\"#work\"}],"
            + "\"sidebarFolds\":{\"old\":1}}");
        System.Text.Json.Nodes.JsonNode before = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!;
        SettingsStore store = new SettingsStore(root);
        SidebarSection[] all = [SidebarSection.SavedSearches, SidebarSection.Pinned, SidebarSection.Recent];
        string[] ids = ["saved-searches", "pinned", "recent"];

        for (int mask = 0; mask < 8; mask++)
        {
            SidebarSection[] subset = all.Where((_, i) => (mask & (1 << i)) != 0).Reverse().ToArray();

            store.SaveSidebarFolds(subset);

            Assert.Equal(subset.Order().ToArray(), store.ReadSidebarFolds().Order().ToArray());
            System.Text.Json.Nodes.JsonNode after = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!;
            Assert.Equal(
                ids.Where((_, i) => (mask & (1 << i)) != 0).ToArray(),
                after["sidebarFolds"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
            foreach (string key in new[] { "appearance", "sidebars", "savedSearches" })
            {
                Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(before[key], after[key]), key);
            }

            Assert.Equal(4, after.AsObject().Count);
        }
    }

    // 696 AC-7: a save creates the folder and the file when there are none; the ids match SidebarSections.
    [Fact]
    public void SaveSidebarFolds_CreatesTheFile_StoredIds()
    {
        SettingsStore store = new SettingsStore(root);

        store.SaveSidebarFolds([SidebarSection.Pinned, SidebarSection.Pinned]);

        Assert.Equal([SidebarSection.Pinned], store.ReadSidebarFolds().ToArray());
        Assert.Equal("{\"sidebarFolds\":[\"pinned\"]}", System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!.ToJsonString());
        Assert.Equal("saved-searches", SidebarSections.Stored(SidebarSection.SavedSearches));
        Assert.Equal(SidebarSection.Recent, SidebarSections.Parse("recent"));
        Assert.Null(SidebarSections.Parse("Recent"));
    }

    // Job 806 AC-16: the split view round-trips, keeps every other property, and null removes it.
    [Fact]
    public void SaveSplit_RoundTrips_KeepsOthers_NullRemoves()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"appearance\":{\"theme\":\"dark\"},\"other\":[1,2]}");
        SettingsStore store = new SettingsStore(root);

        store.SaveSplit(new SplitLayout("Plan/Child", "Notes", 35));

        Assert.Equal(new SplitLayout("Plan/Child", "Notes", 35), store.ReadSplit());
        Assert.Equal(AppTheme.Dark, store.ReadTheme());
        Assert.Contains("\"split\":{\"left\":\"Plan/Child\",\"right\":\"Notes\",\"divider\":35}", File.ReadAllText(FilePath).Replace(" ", string.Empty).Replace("\n", string.Empty).Replace("\r", string.Empty), StringComparison.Ordinal);
        Assert.Contains("\"other\"", File.ReadAllText(FilePath), StringComparison.Ordinal);

        store.SaveSplit(null);

        Assert.Null(store.ReadSplit());
        Assert.DoesNotContain("\"split\"", File.ReadAllText(FilePath), StringComparison.Ordinal);
        Assert.Equal(AppTheme.Dark, store.ReadTheme());
    }

    // Job 806 AC-16: no file, no split property, or a split that is not one gives no split; a divider out of bounds
    // or not a whole number gives the default.
    [Theory]
    [InlineData(null, null)]
    [InlineData("{}", null)]
    [InlineData("{\"split\":null}", null)]
    [InlineData("{\"split\":5}", null)]
    [InlineData("{\"split\":[]}", null)]
    [InlineData("{\"split\":{\"right\":\"B\",\"divider\":40}}", null)]
    [InlineData("{\"split\":{\"left\":\"A\",\"divider\":40}}", null)]
    [InlineData("{\"split\":{\"left\":1,\"right\":\"B\",\"divider\":40}}", null)]
    [InlineData("{\"split\":{\"left\":\"\",\"right\":\"B\",\"divider\":40}}", null)]
    [InlineData("{\"split\":{\"left\":\"A\",\"right\":\"a\",\"divider\":40}}", null)]
    [InlineData("{\"split\":{\"left\":\"A\",\"right\":\"B\",\"divider\":40}}", 40)]
    [InlineData("{\"split\":{\"left\":\"A\",\"right\":\"B\"}}", 50)]
    [InlineData("{\"split\":{\"left\":\"A\",\"right\":\"B\",\"divider\":19}}", 50)]
    [InlineData("{\"split\":{\"left\":\"A\",\"right\":\"B\",\"divider\":81}}", 50)]
    [InlineData("{\"split\":{\"left\":\"A\",\"right\":\"B\",\"divider\":40.5}}", 50)]
    [InlineData("{\"split\":{\"left\":\"A\",\"right\":\"B\",\"divider\":\"40\"}}", 50)]
    public void ReadSplit_Shapes(string? text, int? divider)
    {
        if (text is not null)
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(FilePath, text);
        }

        SplitLayout? read = new SettingsStore(root).ReadSplit();

        Assert.Equal(divider is int value ? new SplitLayout("A", "B", value) : null, read);
    }

    // Job 806 AC-16: an empty name or the same note twice (in any case) is refused and nothing is written.
    [Theory]
    [InlineData("", "B")]
    [InlineData("A", "")]
    [InlineData("A", "A")]
    [InlineData("Plan", "plan")]
    public void SaveSplit_BadPair_Throws_Unchanged(string left, string right)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{}");

        Assert.Throws<ArgumentException>(() => new SettingsStore(root).SaveSplit(new SplitLayout(left, right, 50)));

        Assert.Equal("{}", File.ReadAllText(FilePath));
    }

    // Job 1156 AC-1, AC-5: panes with pages round-trip with their subjects and the appointment's day; a pane without a note
    // has no name in the file, one without a page no pages.
    [Fact]
    public void SaveSplit_Pages_RoundTrip()
    {
        SettingsStore store = new SettingsStore(root);
        SplitLayout[] layouts =
        [
            new SplitLayout("Plan", [Page("board", "work"), Page("review"), Page("tag", "home"), Page("similar")], null, [Page("settings")], 35),
            new SplitLayout(null, [Page("question", "ab12-9")], "Notes", [], 50),
            new SplitLayout("Plan", [], "Notes", [SplitPage.Of("appointment", "Sync", new DateOnly(2026, 10, 29))!], 50),
            SplitLayout.Alone([Page("mail-digest")]),
        ];

        foreach (SplitLayout layout in layouts)
        {
            store.SaveSplit(layout);
            Assert.Equal(layout, store.ReadSplit());
        }
    }

    // Job 1156 AC-1, AC-6: the exact file: the note names keep the names and types older versions read; the pages stand
    // beside them.
    [Fact]
    public void SaveSplit_Pages_ExactJson()
    {
        SettingsStore store = new SettingsStore(root);

        store.SaveSplit(new SplitLayout("Plan", [Page("board", "work")], "Notes", [SplitPage.Of("appointment", "Sync", new DateOnly(2026, 10, 29))!], 35));

        Assert.Equal(
            "{\"split\":{\"left\":\"Plan\",\"right\":\"Notes\",\"divider\":35,\"leftPages\":[{\"page\":\"board\",\"subject\":\"work\"}],"
            + "\"rightPages\":[{\"page\":\"appointment\",\"subject\":\"Sync\",\"day\":\"2026-10-29\"}]}}",
            System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!.ToJsonString());

        store.SaveSplit(SplitLayout.Alone([Page("people")]));

        Assert.Equal("{\"split\":{\"pages\":[{\"page\":\"people\"}]}}", System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!.ToJsonString());
    }

    // Job 1156 AC-7: whatever isn't a well-formed page is left out and the rest stays; nothing throws. The expected text
    // is left note, left pages, right note, right pages; null is no layout at all.
    [Theory]
    [InlineData("""{"left":"A","right":"B","leftPages":[{"page":"nonsense"}]}""", "A||B|")]
    [InlineData("""{"left":"A","right":"B","leftPages":5,"rightPages":{"page":"people"}}""", "A||B|")]
    [InlineData("""{"left":"A","right":"B","leftPages":[1,null,"people",[],{},{"page":3},{"page":"people"}]}""", "A|people|B|")]
    [InlineData("""{"left":"A","right":"B","rightPages":[{"page":"board"},{"page":"tag","subject":7}]}""", "A||B|")]
    [InlineData("""{"left":"A","right":"B","rightPages":[{"page":"board","subject":"no tag!"}]}""", "A||B|")]
    [InlineData("""{"left":"A","right":"B","rightPages":[{"page":"question","subject":"nine"}]}""", "A||B|")]
    [InlineData("""{"left":"A","right":"B","rightPages":[{"page":"appointment","subject":"Sync"}]}""", "A||B|")]
    [InlineData("""{"left":"A","right":"B","rightPages":[{"page":"appointment","subject":"Sync","day":"29.10.2026"}]}""", "A||B|")]
    [InlineData("""{"left":"A","right":"B","rightPages":[{"page":"tag","subject":"\ud800"}]}""", "A||B|")]
    [InlineData("""{"left":"A","right":"B","leftPages":[{"page":"people"}],"rightPages":[{"page":"people"},{"page":"review"}]}""", "A|people|B|review")]
    [InlineData("""{"left":"A","right":"B","leftPages":[{"page":"people"},{"page":"tags"},{"page":"similar"},{"page":"review"},{"page":"todos"}]}""", "A|people,review,similar|B|")]
    [InlineData("""{"left":"A","rightPages":[{"page":"nonsense"}]}""", "A|||")]
    [InlineData("""{"left":"A","right":"a","rightPages":[{"page":"people"}]}""", "A|||people")]
    [InlineData("""{"left":3,"rightPages":[{"page":"people"}]}""", "|||people")]
    [InlineData("""{"leftPages":[{"page":"nonsense"}],"rightPages":[]}""", null)]
    [InlineData("""{"pages":[{"page":"people"}]}""", "|people||")]
    [InlineData("""{"pages":[{"page":"nonsense"}]}""", null)]
    [InlineData("""{"pages":"people"}""", null)]
    public void ReadSplit_MalformedPages_LeftOut(string split, string? expected)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"split\":" + split + "}");

        SplitLayout? read = new SettingsStore(root).ReadSplit();

        Assert.Equal(expected, read is null ? null : $"{read.Left}|{Words(read.LeftPages)}|{read.Right}|{Words(read.RightPages)}");
    }

    // Job 1156 AC-7: a subject over 500 characters is left out, one of 500 is kept.
    [Theory]
    [InlineData(500, true)]
    [InlineData(501, false)]
    public void ReadSplit_LongSubject(int length, bool kept)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(
            FilePath,
            "{\"split\":{\"left\":\"A\",\"rightPages\":[{\"page\":\"appointment\",\"day\":\"2026-10-29\",\"subject\":\"" + new string('x', length) + "\"}]}}");

        Assert.Equal(kept ? 1 : 0, new SettingsStore(root).ReadSplit()!.RightPages.Count);
    }

    // Job 1156: a pane with neither a note nor a page is refused and nothing is written.
    [Fact]
    public void SaveSplit_EmptyPane_Throws_Unchanged()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{}");
        SettingsStore store = new SettingsStore(root);

        Assert.Throws<ArgumentException>(() => store.SaveSplit(new SplitLayout("A", [], null, [], 50)));
        Assert.Throws<ArgumentException>(() => store.SaveSplit(new SplitLayout(null, [], "B", [], 50)));
        Assert.Throws<ArgumentException>(() => store.SaveSplit(SplitLayout.Alone([])));

        Assert.Equal("{}", File.ReadAllText(FilePath));
    }

    private static SplitPage Page(string word, string? subject = null) => SplitPage.Of(word, subject)!;

    private static string Words(IReadOnlyList<SplitPage> pages) => string.Join(',', pages.Select(p => p.Word));

    // 992: devOps is off with no URL until saved; the flag and the URL are kept apart, every other property kept.
    [Fact]
    public void DevOps_SaveAndRead_KeepsTheOther()
    {
        SettingsStore store = new SettingsStore(root);
        Assert.Equal((false, (string?)null), store.ReadDevOps());
        store.SaveFetchTitles(true);

        store.SaveDevOpsUrl("https://dev.azure.com/org/proj/");
        Assert.Equal((false, "https://dev.azure.com/org/proj"), store.ReadDevOps());
        store.SaveDevOpsEnabled(true);
        Assert.Equal((true, "https://dev.azure.com/org/proj"), store.ReadDevOps());
        store.SaveDevOpsUrl("https://org.visualstudio.com");
        Assert.Equal((true, "https://org.visualstudio.com"), store.ReadDevOps());
        store.SaveDevOpsEnabled(false);

        Assert.Equal((false, "https://org.visualstudio.com"), store.ReadDevOps());
        Assert.True(store.ReadFetchTitles());
        JsonObject saved = JsonNode.Parse(File.ReadAllText(FilePath))!.AsObject();
        Assert.Equal("{\"enabled\":false,\"url\":\"https://org.visualstudio.com\"}", saved["devOps"]!.ToJsonString());
    }

    // 992 AC-10: a rejected URL throws and writes nothing.
    [Fact]
    public void SaveDevOpsUrl_Rejected_WritesNothing()
    {
        SettingsStore store = new SettingsStore(root);

        Assert.Throws<ArgumentException>(() => store.SaveDevOpsUrl("http://dev.azure.com/org"));

        Assert.False(File.Exists(FilePath));
    }

    // 992: another shape of devOps reads as off with no URL.
    [Theory]
    [InlineData("{\"devOps\":true}")]
    [InlineData("{\"devOps\":[1]}")]
    [InlineData("{\"devOps\":{\"enabled\":\"yes\",\"url\":5}}")]
    public void ReadDevOps_OtherShape_Off(string text)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, text);

        Assert.Equal((false, (string?)null), new SettingsStore(root).ReadDevOps());
    }

    // 986 AC-7: a missing file or section, or anything but exactly {"notify":true}, is off; nothing is created.
    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("{\"calls\":{\"notify\":false}}")]
    [InlineData("{\"calls\":true}")]
    [InlineData("{\"calls\":{\"notify\":\"true\"}}")]
    [InlineData("{\"calls\":{\"notify\":true,\"x\":1}}")]
    [InlineData("{\"paste\":{\"fetchTitles\":true}}")]
    public void ReadCallNotify_MissingOrOther_IsOff(string? text)
    {
        if (text is not null)
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(FilePath, text);
        }

        Assert.False(new SettingsStore(root).ReadCallNotify());
        Assert.Equal(text is not null, Directory.Exists(root));
    }

    // 986 AC-7: SaveCallNotify round-trips, writes exactly {"notify":<bool>} and keeps every other property.
    [Fact]
    public void SaveCallNotify_RoundTrip_KeepsOthers()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(
            FilePath,
            "{\"theme\":\"dark\",\"savedSearches\":[{\"name\":\"Work\",\"query\":\"#work\"}],"
            + "\"paste\":{\"fetchTitles\":true},\"outlook\":{\"enabled\":true},\"calls\":{\"old\":1}}");
        SettingsStore store = new SettingsStore(root);
        System.Text.Json.Nodes.JsonNode before = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!;

        store.SaveCallNotify(true);

        Assert.True(store.ReadCallNotify());
        System.Text.Json.Nodes.JsonNode on = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!;
        foreach (string key in new[] { "theme", "savedSearches", "paste", "outlook" })
        {
            Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(before[key], on[key]), key);
        }

        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.Nodes.JsonNode.Parse("{\"notify\":true}"), on["calls"]));

        store.SaveCallNotify(false);

        Assert.False(store.ReadCallNotify());
        Assert.True(store.ReadFetchTitles());
    }

    // 986 AC-7: a broken settings.json throws and is never overwritten by SaveCallNotify.
    [Theory]
    [InlineData("not json")]
    [InlineData("{\"savedSearches\":5}")]
    public void SaveCallNotify_Broken_Throws_Unchanged(string text)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, text);

        Assert.Throws<SettingsStoreException>(() => new SettingsStore(root).SaveCallNotify(true));
        Assert.Equal(text, File.ReadAllText(FilePath));
    }

    // 1092: no file, no section or a value that isn't a boolean means the question was not answered.
    [Theory]
    [InlineData(null, null)]
    [InlineData("{}", null)]
    [InlineData("{\"history\":true}", null)]
    [InlineData("{\"history\":{\"thinByAge\":\"true\"}}", null)]
    [InlineData("{\"history\":{\"thinByAge\":1}}", null)]
    [InlineData("{\"history\":{\"thinByAge\":true}}", true)]
    [InlineData("{\"history\":{\"thinByAge\":false}}", false)]
    public void ReadThinByAge_OnlyABooleanIsAnAnswer(string? text, bool? answer)
    {
        if (text is not null)
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(FilePath, text);
        }

        SettingsStore store = new SettingsStore(root);
        Assert.Equal(answer, store.ReadThinByAge());
        Assert.Equal(answer == true, store.AgreedToThinByAge());
        Assert.Equal(text is not null, Directory.Exists(root));
    }

    // 1092: saving the answer keeps every other property, those next to it too.
    [Fact]
    public void SaveThinByAge_RoundTrip_KeepsOthers()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "{\"theme\":\"dark\",\"calls\":{\"notify\":true},\"history\":{\"later\":[1]}}");
        SettingsStore store = new SettingsStore(root);

        store.SaveThinByAge(false);
        Assert.False(store.ReadThinByAge());
        store.SaveThinByAge(true);

        Assert.True(store.ReadThinByAge());
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("{\"theme\":\"dark\",\"calls\":{\"notify\":true},\"history\":{\"later\":[1],\"thinByAge\":true}}"),
            JsonNode.Parse(File.ReadAllText(FilePath))));
    }

    // 1092: an unreadable settings.json is no agreement and is never overwritten.
    [Fact]
    public void ThinByAge_Broken_NotAgreed_Unchanged()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "not json");
        SettingsStore store = new SettingsStore(root);

        Assert.Throws<SettingsStoreException>(() => store.ReadThinByAge());
        Assert.False(store.AgreedToThinByAge());
        Assert.Throws<SettingsStoreException>(() => store.SaveThinByAge(true));
        Assert.Equal("not json", File.ReadAllText(FilePath));
    }

    // 1005 AC-2: no file, no section or values that aren't one of the three names or a real date read as Daily, never
    // shown; reading creates nothing.
    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("{\"onThisDay\":5}")]
    [InlineData("{\"onThisDay\":{\"banner\":\"sometimes\",\"lastShown\":\"2026-02-30\"}}")]
    [InlineData("{\"onThisDay\":{\"banner\":1,\"lastShown\":20261029}}")]
    [InlineData("{\"onThisDay\":{\"banner\":\"Off\",\"lastShown\":\"29.10.2026\"}}")]
    public void ReadOnThisDay_MissingOrOther_IsDailyNeverShown(string? text)
    {
        if (text is not null)
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(FilePath, text);
        }

        Assert.Equal(new OnThisDaySetting(OnThisDayBannerChoice.Daily, null), new SettingsStore(root).ReadOnThisDay());
        Assert.Equal(text is not null, Directory.Exists(root));
    }

    // 1005 AC-2: each choice and the last-shown date round-trip, the section keeps its other values and every other
    // property stays as it was.
    [Fact]
    public void SaveOnThisDay_RoundTrip_KeepsOthers()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(
            FilePath,
            "{\"theme\":\"dark\",\"savedSearches\":[{\"name\":\"Work\",\"query\":\"#work\"}],"
            + "\"calls\":{\"notify\":true},\"onThisDay\":{\"old\":1}}");
        SettingsStore store = new SettingsStore(root);
        JsonNode before = JsonNode.Parse(File.ReadAllText(FilePath))!;

        foreach (OnThisDayBannerChoice choice in new[] { OnThisDayBannerChoice.Off, OnThisDayBannerChoice.Always, OnThisDayBannerChoice.Daily })
        {
            store.SaveOnThisDayBanner(choice);
            Assert.Equal(new OnThisDaySetting(choice, null), store.ReadOnThisDay());
        }

        store.MarkOnThisDayShown(new DateOnly(2026, 10, 29));
        store.SaveOnThisDayBanner(OnThisDayBannerChoice.Always);

        Assert.Equal(new OnThisDaySetting(OnThisDayBannerChoice.Always, new DateOnly(2026, 10, 29)), store.ReadOnThisDay());
        JsonNode after = JsonNode.Parse(File.ReadAllText(FilePath))!;
        foreach (string key in new[] { "theme", "savedSearches", "calls" })
        {
            Assert.True(JsonNode.DeepEquals(before[key], after[key]), key);
        }

        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("{\"old\":1,\"banner\":\"always\",\"lastShown\":\"2026-10-29\"}"), after["onThisDay"]));
        Assert.True(store.ReadCallNotify());
    }

    // 1005 AC-2: a write with no file creates it with only the section.
    [Fact]
    public void MarkOnThisDayShown_NoFile_CreatesIt()
    {
        SettingsStore store = new SettingsStore(root);

        store.MarkOnThisDayShown(new DateOnly(2026, 1, 5));

        Assert.Equal(new OnThisDaySetting(OnThisDayBannerChoice.Daily, new DateOnly(2026, 1, 5)), store.ReadOnThisDay());
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("{\"onThisDay\":{\"lastShown\":\"2026-01-05\"}}"), JsonNode.Parse(File.ReadAllText(FilePath))));
    }

    // 1005 AC-2: a broken settings.json throws on both writes (and on read when it isn't JSON) and is never overwritten.
    [Theory]
    [InlineData("not json")]
    [InlineData("{\"savedSearches\":5}")]
    public void OnThisDay_Broken_Throws_Unchanged(string text)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, text);
        SettingsStore store = new SettingsStore(root);

        if (text == "not json")
        {
            Assert.Throws<SettingsStoreException>(() => store.ReadOnThisDay());
        }

        Assert.Throws<SettingsStoreException>(() => store.SaveOnThisDayBanner(OnThisDayBannerChoice.Off));
        Assert.Throws<SettingsStoreException>(() => store.MarkOnThisDayShown(new DateOnly(2026, 10, 29)));
        Assert.Equal(text, File.ReadAllText(FilePath));
    }

    // 1062 AC-5: the last seen version round-trips; every other property and the section's other values are kept.
    [Fact]
    public void MarkChangelogSeen_RoundTrip_KeepsOthers()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(
            FilePath, "{\"theme\":\"dark\",\"onThisDay\":{\"banner\":\"off\"},\"changelog\":{\"old\":1,\"lastSeen\":\"0.9.0\"}}");
        SettingsStore store = new SettingsStore(root);
        Assert.Equal(new Version(0, 9, 0), store.ReadChangelogSeen());

        store.MarkChangelogSeen(new Version(0, 10, 0));

        Assert.Equal(new Version(0, 10, 0), store.ReadChangelogSeen());
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse(
                "{\"theme\":\"dark\",\"onThisDay\":{\"banner\":\"off\"},\"changelog\":{\"old\":1,\"lastSeen\":\"0.10.0\"}}"),
            JsonNode.Parse(File.ReadAllText(FilePath))));
    }

    // 1062 AC-5: a missing or malformed last seen version is none, and marking replaces it.
    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("{\"changelog\":5}")]
    [InlineData("{\"changelog\":{\"lastSeen\":7}}")]
    [InlineData("{\"changelog\":{\"lastSeen\":\"0.6.0-develop.3\"}}")]
    [InlineData("{\"changelog\":{\"lastSeen\":\"soon\"}}")]
    public void ReadChangelogSeen_MissingOrMalformed_IsNone(string? text)
    {
        if (text is not null)
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(FilePath, text);
        }

        SettingsStore store = new SettingsStore(root);
        Assert.Null(store.ReadChangelogSeen());

        store.MarkChangelogSeen(new Version(0, 6, 0));

        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("{\"changelog\":{\"lastSeen\":\"0.6.0\"}}"), JsonNode.Parse(File.ReadAllText(FilePath))));
    }

    // 1062 AC-8: a broken settings.json throws and is never overwritten.
    [Fact]
    public void ChangelogSeen_Broken_Throws_Unchanged()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "not json");
        SettingsStore store = new SettingsStore(root);

        Assert.Throws<SettingsStoreException>(() => store.ReadChangelogSeen());
        Assert.Throws<SettingsStoreException>(() => store.MarkChangelogSeen(new Version(0, 6, 0)));
        Assert.Equal("not json", File.ReadAllText(FilePath));
    }

    // 1088 AC-11: the old computer's folder paths go in one write, whatever they hold; every other property stays, and
    // with none of them nothing is written.
    [Fact]
    public void RemoveFolderPaths_KeepsTheRest()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(
            FilePath, "{\"theme\":5,\"repositories\":[\"/a\"],\"other\":{\"x\":1},\"screenshots\":7,\"backup\":{\"folder\":\"/b\"}}");
        SettingsStore store = new SettingsStore(root);

        Assert.True(store.RemoveFolderPaths());
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("{\"theme\":5,\"other\":{\"x\":1}}"), JsonNode.Parse(File.ReadAllText(FilePath))));

        File.WriteAllText(FilePath, "{ \"theme\": 5 }");
        Assert.False(store.RemoveFolderPaths());
        Assert.Equal("{ \"theme\": 5 }", File.ReadAllText(FilePath));

        File.Delete(FilePath);
        Assert.False(store.RemoveFolderPaths());
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    // 1088 AC-11: a broken file throws and keeps its bytes.
    [Fact]
    public void RemoveFolderPaths_Broken_Throws_Unchanged()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "not json");

        Assert.Throws<SettingsStoreException>(() => new SettingsStore(root).RemoveFolderPaths());
        Assert.Equal("not json", File.ReadAllText(FilePath));
    }
}
