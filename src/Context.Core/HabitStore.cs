using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Context;

/// <summary>
/// <c>habits.json</c> can't be read, is too large or isn't of its shape; it is never overwritten then.
/// </summary>
internal sealed class HabitFileException : IOException
{
    /// <summary>The one text for an unreadable habit file.</summary>
    public const string Text = "Can't read habits.json.";

    public HabitFileException(Exception? inner = null)
        : base(Text, inner)
    {
    }
}

/// <summary>
/// One habit of a graph: its id (<c>h&lt;n&gt;</c>, never reused), its name and whether it was removed.
/// </summary>
internal sealed record Habit
{
    public Habit(string id, string name, bool removed)
    {
        Id = id;
        Name = name;
        Removed = removed;
    }

    public string Id { get; }

    public string Name { get; }

    public bool Removed { get; }

    /// <summary>Only the type name, so the name never leaks through formatting.</summary>
    public override string ToString() => nameof(Habit);
}

/// <summary>
/// What <c>habits.json</c> holds: every habit in the order added (removed ones too) and the ticks by day.
/// </summary>
internal sealed record HabitFile
{
    public HabitFile(IReadOnlyList<Habit> habits, IReadOnlyDictionary<DateOnly, IReadOnlyList<string>> ticks)
    {
        Habits = habits;
        Ticks = ticks;
    }

    /// <summary>The file of a graph without <c>habits.json</c>.</summary>
    public static HabitFile Empty { get; } = new HabitFile([], new Dictionary<DateOnly, IReadOnlyList<string>>());

    public IReadOnlyList<Habit> Habits { get; }

    /// <summary>The ids ticked on each day, in the order ticked; a day without ticks is not in it.</summary>
    public IReadOnlyDictionary<DateOnly, IReadOnlyList<string>> Ticks { get; }

    /// <summary>The habits not removed, in the order added.</summary>
    public IReadOnlyList<Habit> Active => Habits.Where(h => !h.Removed).ToList();

    /// <summary>Only the type name, so the names never leak through formatting.</summary>
    public override string ToString() => nameof(HabitFile);
}

/// <summary>What a write of <see cref="HabitStore"/> did, or why it wrote nothing.</summary>
internal enum HabitChange
{
    Done,
    Unchanged,
    BadName,
    Duplicate,
    TooManyActive,
    TooMany,
    TooLarge,
    Missing,
}

/// <summary>
/// <c>&lt;root&gt;/habits.json</c> (job 1182): a graph's habits and which of them were ticked on which day,
/// <c>{"habits":[{"id":"h1","name":"Run","removed":false},…],"ticks":{"2026-12-30":["h1"],…}}</c>. Ticks live here and
/// never in a note. A removed or renamed habit keeps its ticks. A broken file is not read as empty and never
/// overwritten: <see cref="Read"/> throws <see cref="HabitFileException"/>, and every writer reads first, so it then
/// writes nothing.
/// </summary>
internal sealed class HabitStore
{
    /// <summary>The file's name in the root.</summary>
    public const string FileName = "habits.json";

    /// <summary>The largest file that is read or written (1 MiB).</summary>
    public const long MaxBytes = 1024 * 1024;

    /// <summary>The most habits that are not removed.</summary>
    public const int MaxActive = 30;

    /// <summary>The most habits in all, removed ones included.</summary>
    public const int MaxHabits = 200;

    /// <summary>The longest name, after trimming.</summary>
    public const int MaxNameLength = 60;

    private const string HabitsKey = "habits";
    private const string TicksKey = "ticks";
    private const string IdKey = "id";
    private const string NameKey = "name";
    private const string RemovedKey = "removed";
    private const string DayFormat = "yyyy-MM-dd";

    // h1 to h999999999: the id's number fits an int with room for the next one.
    private const int MaxIdDigits = 9;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string root;

    public HabitStore(string root)
    {
        this.root = root;
    }

    /// <summary>The file's full path.</summary>
    public string FilePath => Path.Combine(root, FileName);

    /// <summary>
    /// The trimmed name when <paramref name="name"/> is a valid habit name (1 to <see cref="MaxNameLength"/> characters
    /// after trimming, no control or invisible character), else null. Says nothing about duplicates.
    /// </summary>
    public static string? CleanName(string? name)
    {
        if (name is null)
        {
            return null;
        }

        string trimmed = name.Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxNameLength)
        {
            return null;
        }

        for (int i = 0; i < trimmed.Length; i++)
        {
            if (char.IsControl(trimmed[i]) || SafeText.IsInvisible(trimmed, i))
            {
                return null;
            }
        }

        return trimmed;
    }

    /// <summary>
    /// True for an id of the form <c>h&lt;n&gt;</c>: <c>h</c>, then 1 to 9 digits without a leading zero.
    /// </summary>
    public static bool IsId(string? id)
    {
        if (id is null || id.Length < 2 || id.Length > MaxIdDigits + 1 || id[0] != 'h' || id[1] == '0')
        {
            return false;
        }

        for (int i = 1; i < id.Length; i++)
        {
            if (id[i] < '0' || id[i] > '9')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The habits and ticks; a missing file is empty. Throws <see cref="HabitFileException"/> when the file can't be
    /// read, is a folder, is over <see cref="MaxBytes"/>, isn't valid JSON of its shape (duplicate or unknown
    /// properties included), holds more than <see cref="MaxHabits"/> habits, a bad or repeated id, a bad name, two
    /// active habits with the same name (ignoring case), a bad day, or a tick on an unknown id or twice on one day.
    /// </summary>
    public HabitFile Read()
    {
        byte[] bytes;
        try
        {
            if (Directory.Exists(FilePath))
            {
                throw new HabitFileException();
            }

            bytes = BoundedFile.Read(FilePath, MaxBytes);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return HabitFile.Empty;
        }
        catch (Exception ex) when (ex is not HabitFileException
            && ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new HabitFileException(ex);
        }

        return Parse(bytes);
    }

    /// <summary>
    /// Adds a habit named <paramref name="name"/> with the next id; <paramref name="id"/> is that id when done.
    /// </summary>
    public HabitChange AddHabit(string name, out string? id)
    {
        id = null;
        HabitFile file = Read();
        string? clean = CleanName(name);
        if (clean is null)
        {
            return HabitChange.BadName;
        }

        if (file.Active.Any(h => SameName(h.Name, clean)))
        {
            return HabitChange.Duplicate;
        }

        if (file.Active.Count >= MaxActive)
        {
            return HabitChange.TooManyActive;
        }

        if (file.Habits.Count >= MaxHabits)
        {
            return HabitChange.TooMany;
        }

        int highest = file.Habits.Count == 0 ? 0 : file.Habits.Max(h => Number(h.Id));
        string next = "h" + (highest + 1).ToString(CultureInfo.InvariantCulture);
        if (!IsId(next))
        {
            return HabitChange.TooMany;
        }

        List<Habit> habits = [.. file.Habits, new Habit(next, clean, removed: false)];
        HabitChange change = Write(new HabitFile(habits, file.Ticks));
        if (change == HabitChange.Done)
        {
            id = next;
        }

        return change;
    }

    /// <summary>Renames the active habit <paramref name="id"/>; its ticks stay under the same id.</summary>
    public HabitChange RenameHabit(string id, string name)
    {
        HabitFile file = Read();
        Habit? habit = file.Habits.FirstOrDefault(h => h.Id == id && !h.Removed);
        if (habit is null)
        {
            return HabitChange.Missing;
        }

        string? clean = CleanName(name);
        if (clean is null)
        {
            return HabitChange.BadName;
        }

        if (string.Equals(habit.Name, clean, StringComparison.Ordinal))
        {
            return HabitChange.Unchanged;
        }

        if (file.Active.Any(h => h.Id != id && SameName(h.Name, clean)))
        {
            return HabitChange.Duplicate;
        }

        List<Habit> habits = file.Habits.Select(h => h.Id == id ? new Habit(h.Id, clean, removed: false) : h).ToList();
        return Write(new HabitFile(habits, file.Ticks));
    }

    /// <summary>Marks the active habit <paramref name="id"/> removed; its ticks stay in the file.</summary>
    public HabitChange RemoveHabit(string id)
    {
        HabitFile file = Read();
        if (!file.Habits.Any(h => h.Id == id && !h.Removed))
        {
            return HabitChange.Missing;
        }

        List<Habit> habits = file.Habits.Select(h => h.Id == id ? new Habit(h.Id, h.Name, removed: true) : h).ToList();
        return Write(new HabitFile(habits, file.Ticks));
    }

    /// <summary>
    /// Ticks or unticks the active habit <paramref name="id"/> on <paramref name="day"/>: adds or removes only that id
    /// in that day; a day left without ticks is dropped. Every other day stays as it is.
    /// </summary>
    public HabitChange SetTick(DateOnly day, string id, bool ticked)
    {
        HabitFile file = Read();
        if (!file.Habits.Any(h => h.Id == id && !h.Removed))
        {
            return HabitChange.Missing;
        }

        IReadOnlyList<string> before = file.Ticks.TryGetValue(day, out IReadOnlyList<string>? ids) ? ids : [];
        if (before.Contains(id, StringComparer.Ordinal) == ticked)
        {
            return HabitChange.Unchanged;
        }

        Dictionary<DateOnly, IReadOnlyList<string>> ticks = new Dictionary<DateOnly, IReadOnlyList<string>>(file.Ticks);
        List<string> after = ticked ? [.. before, id] : before.Where(i => i != id).ToList();
        if (after.Count == 0)
        {
            ticks.Remove(day);
        }
        else
        {
            ticks[day] = after;
        }

        return Write(new HabitFile(file.Habits, ticks));
    }

    private static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static int Number(string id) => int.Parse(id.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture);

    // Writes file through a private temp file and a move; refuses a file over MaxBytes. Throws IOException or
    // UnauthorizedAccessException when it can't be written.
    private HabitChange Write(HabitFile file)
    {
        byte[] bytes = Serialize(file);
        if (bytes.Length > MaxBytes)
        {
            return HabitChange.TooLarge;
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

        return HabitChange.Done;
    }

    private static byte[] Serialize(HabitFile file)
    {
        JsonArray habits = [];
        foreach (Habit habit in file.Habits)
        {
            habits.Add(new JsonObject { [IdKey] = habit.Id, [NameKey] = habit.Name, [RemovedKey] = habit.Removed });
        }

        JsonObject ticks = new JsonObject();
        foreach (KeyValuePair<DateOnly, IReadOnlyList<string>> day in file.Ticks.OrderBy(d => d.Key))
        {
            JsonArray ids = [];
            foreach (string id in day.Value)
            {
                ids.Add(id);
            }

            ticks[day.Key.ToString(DayFormat, CultureInfo.InvariantCulture)] = ids;
        }

        JsonObject document = new JsonObject { [HabitsKey] = habits, [TicksKey] = ticks };
        return Utf8NoBom.GetBytes(document.ToJsonString() + "\n");
    }

    private static HabitFile Parse(byte[] bytes)
    {
        try
        {
            ReadOnlySpan<byte> json = bytes;
            if (json.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            {
                json = json[3..];
            }

            JsonNode? node = JsonNode.Parse(
                json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (node is not JsonObject document
                || document.Count != 2
                || !document.TryGetPropertyValue(HabitsKey, out JsonNode? habitsNode)
                || habitsNode is not JsonArray habitsArray
                || habitsArray.Count > MaxHabits
                || !document.TryGetPropertyValue(TicksKey, out JsonNode? ticksNode)
                || ticksNode is not JsonObject ticksObject)
            {
                throw new HabitFileException();
            }

            List<Habit> habits = ParseHabits(habitsArray);
            HashSet<string> known = new HashSet<string>(habits.Select(h => h.Id), StringComparer.Ordinal);
            Dictionary<DateOnly, IReadOnlyList<string>> ticks = new Dictionary<DateOnly, IReadOnlyList<string>>();
            foreach (KeyValuePair<string, JsonNode?> day in ticksObject)
            {
                if (!DateOnly.TryParseExact(day.Key, DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date)
                    || date.ToString(DayFormat, CultureInfo.InvariantCulture) != day.Key
                    || day.Value is not JsonArray array)
                {
                    throw new HabitFileException();
                }

                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                List<string> ids = new List<string>(array.Count);
                foreach (JsonNode? item in array)
                {
                    if (item is not JsonValue value || !value.TryGetValue(out string? id)
                        || !known.Contains(id) || !seen.Add(id))
                    {
                        throw new HabitFileException();
                    }

                    ids.Add(id);
                }

                if (ids.Count > 0)
                {
                    ticks.Add(date, ids);
                }
            }

            return new HabitFile(habits, ticks);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or FormatException)
        {
            throw new HabitFileException(ex);
        }
    }

    private static List<Habit> ParseHabits(JsonArray array)
    {
        List<Habit> habits = new List<Habit>(array.Count);
        HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string> active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonNode? item in array)
        {
            if (item is not JsonObject habit
                || habit.Count != 3
                || !habit.TryGetPropertyValue(IdKey, out JsonNode? idNode)
                || idNode is not JsonValue idValue
                || !idValue.TryGetValue(out string? id)
                || !IsId(id)
                || !ids.Add(id)
                || !habit.TryGetPropertyValue(NameKey, out JsonNode? nameNode)
                || nameNode is not JsonValue nameValue
                || !nameValue.TryGetValue(out string? name)
                || name is null
                || CleanName(name) != name
                || !habit.TryGetPropertyValue(RemovedKey, out JsonNode? removedNode)
                || removedNode is not JsonValue removedValue
                || !removedValue.TryGetValue(out bool removed)
                || (!removed && !active.Add(name!)))
            {
                throw new HabitFileException();
            }

            habits.Add(new Habit(id!, name!, removed));
        }

        return habits;
    }
}
