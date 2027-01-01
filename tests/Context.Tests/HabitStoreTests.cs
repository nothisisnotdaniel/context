using System.Text;

namespace Context.Tests;

// Job 1182: habits.json, the habits of a graph and their ticks per day.
public sealed class HabitStoreTests : IDisposable
{
    private static readonly DateOnly Day = new(2026, 10, 29);

    private readonly string root;
    private readonly HabitStore store;

    public HabitStoreTests()
    {
        root = Path.Combine(Path.GetTempPath(), "context-habits-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        store = new HabitStore(root);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private string Add(string name)
    {
        Assert.Equal(HabitChange.Done, store.AddHabit(name, out string? id));
        return id!;
    }

    private void WriteRaw(string text) => File.WriteAllText(store.FilePath, text, new UTF8Encoding(false));

    private static string[] Ticked(HabitFile file, DateOnly day) =>
        file.Ticks.TryGetValue(day, out IReadOnlyList<string>? ids) ? ids.ToArray() : [];

    // A missing file is empty; Add gives h1, h2; the file round-trips through Read.
    [Fact]
    public void Add_MissingFile_NumbersFromOneAndReadsBack()
    {
        Assert.Empty(store.Read().Habits);

        Assert.Equal("h1", Add(" Walk "));
        Assert.Equal("h2", Add("Read"));

        HabitFile file = store.Read();
        Assert.Equal([("h1", "Walk", false), ("h2", "Read", false)], file.Habits.Select(h => (h.Id, h.Name, h.Removed)).ToArray());
        Assert.Empty(file.Ticks);
        Assert.False(File.Exists(Path.Combine(root, "." + HabitStore.FileName + ".tmp")));
        Assert.Single(Directory.GetFiles(root));
    }

    // AC-2: unticking removes only that day's entry for that habit; a day left empty is dropped.
    [Fact]
    public void SetTick_Untick_RemovesOnlyThatDaysEntry()
    {
        string h1 = Add("Walk");
        string h2 = Add("Read");
        DateOnly before = Day.AddDays(-1);
        Assert.Equal(HabitChange.Done, store.SetTick(Day, h1, true));
        Assert.Equal(HabitChange.Done, store.SetTick(Day, h2, true));
        Assert.Equal(HabitChange.Done, store.SetTick(before, h1, true));

        Assert.Equal(HabitChange.Done, store.SetTick(Day, h1, false));

        HabitFile file = store.Read();
        Assert.Equal([h2], Ticked(file, Day));
        Assert.Equal([h1], Ticked(file, before));

        Assert.Equal(HabitChange.Done, store.SetTick(Day, h2, false));
        Assert.False(store.Read().Ticks.ContainsKey(Day));
        Assert.Equal([h1], Ticked(store.Read(), before));
    }

    // Ticking twice, or unticking an unticked habit, changes nothing and writes nothing.
    [Fact]
    public void SetTick_Same_UnchangedWritesNothing()
    {
        string h1 = Add("Walk");
        Assert.Equal(HabitChange.Done, store.SetTick(Day, h1, true));
        byte[] bytes = File.ReadAllBytes(store.FilePath);

        Assert.Equal(HabitChange.Unchanged, store.SetTick(Day, h1, true));
        Assert.Equal(HabitChange.Unchanged, store.SetTick(Day.AddDays(1), h1, false));

        Assert.Equal(bytes, File.ReadAllBytes(store.FilePath));
    }

    // AC-8: a removed habit drops out of Active and takes no ticks, its ticks stay; a renamed one keeps its id and
    // ticks; a name equal (ignoring case) to a removed one makes a new habit with a new id.
    [Fact]
    public void RemoveAndRename_KeepTicks_ReAddGetsNewId()
    {
        string h1 = Add("Walk");
        string h2 = Add("Read");
        Assert.Equal(HabitChange.Done, store.SetTick(Day, h1, true));
        Assert.Equal(HabitChange.Done, store.SetTick(Day, h2, true));

        Assert.Equal(HabitChange.Done, store.RemoveHabit(h1));
        Assert.Equal(HabitChange.Done, store.RenameHabit(h2, "Read a book"));

        HabitFile file = store.Read();
        Assert.Equal([(h2, "Read a book")], file.Active.Select(h => (h.Id, h.Name)).ToArray());
        Assert.Contains(file.Habits, h => h.Id == h1 && h.Removed && h.Name == "Walk");
        Assert.Equal([h1, h2], Ticked(file, Day));
        Assert.Equal(HabitChange.Missing, store.SetTick(Day.AddDays(1), h1, true));
        Assert.Equal(HabitChange.Missing, store.RemoveHabit(h1));
        Assert.Equal(HabitChange.Missing, store.RenameHabit(h1, "Run"));

        Assert.Equal("h3", Add("WALK"));
        Assert.Equal([h1, h2], Ticked(store.Read(), Day));
        Assert.Equal(HabitChange.Unchanged, store.RenameHabit(h2, "Read a book"));
    }

    // AC-9: bad names are refused and write nothing.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a\tb")]
    [InlineData("a\u200Bb")]
    [InlineData("a\u202Eb")]
    [InlineData("a\nb")]
    public void AddAndRename_BadName_RefusedWritesNothing(string name)
    {
        string h1 = Add("Walk");
        byte[] bytes = File.ReadAllBytes(store.FilePath);

        Assert.Equal(HabitChange.BadName, store.AddHabit(name, out string? id));
        Assert.Null(id);
        Assert.Equal(HabitChange.BadName, store.RenameHabit(h1, name));

        Assert.Equal(bytes, File.ReadAllBytes(store.FilePath));
    }

    // AC-9: 60 characters are fine, 61 are refused; a missing file stays missing.
    [Fact]
    public void Add_NameLength_SixtyFineSixtyOneRefused()
    {
        Assert.Equal(HabitChange.BadName, store.AddHabit(new string('a', 61), out _));
        Assert.False(File.Exists(store.FilePath));

        Assert.Equal("h1", Add(new string('a', 60)));
    }

    // AC-9: a duplicate active name (ignoring case) is refused for add and rename.
    [Fact]
    public void AddAndRename_Duplicate_Refused()
    {
        Add("Walk");
        string h2 = Add("Read");
        byte[] bytes = File.ReadAllBytes(store.FilePath);

        Assert.Equal(HabitChange.Duplicate, store.AddHabit("walk", out _));
        Assert.Equal(HabitChange.Duplicate, store.RenameHabit(h2, " WALK "));

        Assert.Equal(bytes, File.ReadAllBytes(store.FilePath));
    }

    // AC-9: the 31st active habit is refused; after a removal there is room again.
    [Fact]
    public void Add_ThirtyFirstActive_Refused()
    {
        for (int i = 1; i <= HabitStore.MaxActive; i++)
        {
            Add("Habit " + i);
        }

        byte[] bytes = File.ReadAllBytes(store.FilePath);
        Assert.Equal(HabitChange.TooManyActive, store.AddHabit("One more", out _));
        Assert.Equal(bytes, File.ReadAllBytes(store.FilePath));

        Assert.Equal(HabitChange.Done, store.RemoveHabit("h1"));
        Assert.Equal("h31", Add("One more"));
    }

    // AC-9: the 201st habit in all (removed ones count) is refused.
    [Fact]
    public void Add_TwoHundredFirst_Refused()
    {
        StringBuilder json = new StringBuilder("{\"habits\":[");
        for (int i = 1; i <= HabitStore.MaxHabits; i++)
        {
            json.Append(i == 1 ? string.Empty : ",").Append("{\"id\":\"h").Append(i).Append("\",\"name\":\"H").Append(i)
                .Append("\",\"removed\":").Append(i > 10 ? "true" : "false").Append('}');
        }

        WriteRaw(json.Append("],\"ticks\":{}}").ToString());
        byte[] bytes = File.ReadAllBytes(store.FilePath);

        Assert.Equal(HabitChange.TooMany, store.AddHabit("One more", out _));

        Assert.Equal(bytes, File.ReadAllBytes(store.FilePath));
    }

    // AC-9: a write that would be over MaxBytes is refused and writes nothing.
    [Fact]
    public void SetTick_WriteOverMaxBytes_TooLarge()
    {
        string h1 = Add("Walk");
        StringBuilder json = new StringBuilder("{\"habits\":[{\"id\":\"h1\",\"name\":\"Walk\",\"removed\":false}],\"ticks\":{");
        DateOnly day = new DateOnly(2000, 1, 1);
        bool first = true;
        while (json.Length < HabitStore.MaxBytes - 40)
        {
            json.Append(first ? string.Empty : ",").Append('"').Append(day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture))
                .Append("\":[\"h1\"]");
            day = day.AddDays(1);
            first = false;
        }

        WriteRaw(json.Append("}}").ToString());
        Assert.True(new FileInfo(store.FilePath).Length <= HabitStore.MaxBytes);
        store.Read();
        byte[] bytes = File.ReadAllBytes(store.FilePath);

        // The file is just under MaxBytes, so a few more ticks (each a new day's entry) take it over the limit.
        HabitChange change = HabitChange.Done;
        for (int i = 0; i < 200 && change == HabitChange.Done; i++)
        {
            bytes = File.ReadAllBytes(store.FilePath);
            change = store.SetTick(day.AddDays(i), h1, true);
        }

        Assert.Equal(HabitChange.TooLarge, change);
        Assert.Equal(bytes, File.ReadAllBytes(store.FilePath));
    }

    public static TheoryData<string> Unreadable => new TheoryData<string>
    {
        "not json",
        "{\"habits\":[],\"ticks\":{},\"extra\":1}",
        "{\"habits\":[],\"habits\":[],\"ticks\":{}}",
        "{\"habits\":[{\"id\":\"h01\",\"name\":\"Walk\",\"removed\":false}],\"ticks\":{}}",
        "{\"habits\":[{\"id\":\"h1\",\"name\":\"Walk\",\"removed\":false},{\"id\":\"h1\",\"name\":\"Run\",\"removed\":false}],\"ticks\":{}}",
        "{\"habits\":[{\"id\":\"h1\",\"name\":\"Walk\",\"removed\":false},{\"id\":\"h2\",\"name\":\"walk\",\"removed\":false}],\"ticks\":{}}",
        "{\"habits\":[{\"id\":\"h1\",\"name\":\" Walk\",\"removed\":false}],\"ticks\":{}}",
        "{\"habits\":[{\"id\":\"h1\",\"name\":null,\"removed\":false}],\"ticks\":{}}",
        "{\"habits\":[{\"id\":\"h1\",\"name\":\"Walk\",\"removed\":\"no\"}],\"ticks\":{}}",
        "{\"habits\":[{\"id\":\"h1\",\"name\":\"Walk\",\"removed\":false}],\"ticks\":{\"2026-1-29\":[\"h1\"]}}",
        "{\"habits\":[{\"id\":\"h1\",\"name\":\"Walk\",\"removed\":false}],\"ticks\":{\"2026-10-29\":[\"h2\"]}}",
        "{\"habits\":[{\"id\":\"h1\",\"name\":\"Walk\",\"removed\":false}],\"ticks\":{\"2026-10-29\":[\"h1\",\"h1\"]}}",
    };

    // AC-4: an unreadable file makes Read throw and every writer refuse; the bytes and modified time stay.
    [Theory]
    [MemberData(nameof(Unreadable))]
    public void Unreadable_EveryWriterThrows_FileUnchanged(string text)
    {
        WriteRaw(text);
        DateTime time = new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(store.FilePath, time);
        byte[] bytes = File.ReadAllBytes(store.FilePath);

        AssertAllRefused();

        Assert.Equal(bytes, File.ReadAllBytes(store.FilePath));
        Assert.Equal(time, File.GetLastWriteTimeUtc(store.FilePath));
    }

    // AC-4, AC-9: a file over MaxBytes is unreadable and stays.
    [Fact]
    public void Unreadable_OverMaxBytes_Unchanged()
    {
        WriteRaw("{\"habits\":[],\"ticks\":{}}" + new string(' ', (int)HabitStore.MaxBytes));
        long length = new FileInfo(store.FilePath).Length;

        AssertAllRefused();

        Assert.Equal(length, new FileInfo(store.FilePath).Length);
    }

    // AC-9: more than 200 habits is unreadable.
    [Fact]
    public void Unreadable_TwoHundredOneHabits()
    {
        StringBuilder json = new StringBuilder("{\"habits\":[");
        for (int i = 1; i <= HabitStore.MaxHabits + 1; i++)
        {
            json.Append(i == 1 ? string.Empty : ",").Append("{\"id\":\"h").Append(i).Append("\",\"name\":\"H").Append(i)
                .Append("\",\"removed\":true}");
        }

        WriteRaw(json.Append("],\"ticks\":{}}").ToString());

        AssertAllRefused();
    }

    // AC-4: a folder named habits.json is unreadable and stays a folder.
    [Fact]
    public void Unreadable_Folder_Unchanged()
    {
        Directory.CreateDirectory(store.FilePath);

        AssertAllRefused();

        Assert.True(Directory.Exists(store.FilePath));
        Assert.Empty(Directory.GetFileSystemEntries(store.FilePath));
    }

    // An empty day array is read and then dropped on the next write.
    [Fact]
    public void Read_EmptyDay_Dropped()
    {
        WriteRaw("{\"habits\":[{\"id\":\"h1\",\"name\":\"Walk\",\"removed\":false}],\"ticks\":{\"2026-10-28\":[]}}");

        Assert.Equal(HabitChange.Done, store.SetTick(Day, "h1", true));

        HabitFile file = store.Read();
        Assert.Equal([Day], file.Ticks.Keys.ToArray());
    }

    // IsId and TryParseName: the shapes the widget and the daily note name depend on.
    [Theory]
    [InlineData("h1", true)]
    [InlineData("h999999999", true)]
    [InlineData("h0", false)]
    [InlineData("h01", false)]
    [InlineData("h1000000000", false)]
    [InlineData("H1", false)]
    [InlineData("h", false)]
    [InlineData("h1a", false)]
    [InlineData(null, false)]
    public void IsId_Shapes(string? id, bool expected) => Assert.Equal(expected, HabitStore.IsId(id));

    [Theory]
    [InlineData("2026-12-30", true)]
    [InlineData("2026-2-3", false)]
    [InlineData("2026-02-30", false)]
    [InlineData("Plan", false)]
    [InlineData("journal/2026-12-30", false)]
    [InlineData(null, false)]
    public void TryParseName_OnlyExactDailyNames(string? name, bool expected)
    {
        Assert.Equal(expected, DailyNote.TryParseName(name, out DateOnly day));
        Assert.Equal(expected ? new DateOnly(2026, 12, 30) : default, day);
    }

    private void AssertAllRefused()
    {
        Assert.Throws<HabitFileException>(() => store.Read());
        Assert.Throws<HabitFileException>(() => store.AddHabit("Walk", out _));
        Assert.Throws<HabitFileException>(() => store.RenameHabit("h1", "Run"));
        Assert.Throws<HabitFileException>(() => store.RemoveHabit("h1"));
        Assert.Throws<HabitFileException>(() => store.SetTick(Day, "h1", true));
        Assert.Equal([HabitStore.FileName], Directory.GetFileSystemEntries(root).Select(p => Path.GetFileName(p)!).ToArray());
    }
}
