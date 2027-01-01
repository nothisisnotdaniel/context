using System.Text.Json;

namespace Context;

/// <summary>
/// The graph's habits (job 1182) as <see cref="DesktopState.Habits"/> reads them, for Settings' Habits section and the
/// habit widget of a daily note.
/// </summary>
internal sealed record HabitsView
{
    public HabitsView(IReadOnlyList<Habit> active, IReadOnlyDictionary<DateOnly, IReadOnlyList<string>> ticks, bool unreadable)
    {
        Active = active;
        Ticks = ticks;
        Unreadable = unreadable;
    }

    /// <summary>The view of a <c>habits.json</c> that can't be read: no habits and <see cref="Unreadable"/>.</summary>
    public static HabitsView UnreadableFile { get; } =
        new HabitsView([], new Dictionary<DateOnly, IReadOnlyList<string>>(), unreadable: true);

    /// <summary>The habits not removed, in the order added.</summary>
    public IReadOnlyList<Habit> Active { get; }

    /// <summary>The ids ticked on each day (removed habits' too); a day without ticks is not in it.</summary>
    public IReadOnlyDictionary<DateOnly, IReadOnlyList<string>> Ticks { get; }

    /// <summary>True when <c>habits.json</c> can't be read (Settings and the widget say so).</summary>
    public bool Unreadable { get; }

    /// <summary>True when the active habit <paramref name="id"/> is ticked on <paramref name="day"/>.</summary>
    public bool IsTicked(DateOnly day, string id) =>
        Ticks.TryGetValue(day, out IReadOnlyList<string>? ids) && ids.Contains(id, StringComparer.Ordinal);

    /// <summary>
    /// What the editor's habit widget draws for <paramref name="day"/>: <c>{"habits":[{"id","name","ticked"},…]}</c>
    /// with the active habits, or <c>{"problem":"Can't read habits.json."}</c>.
    /// </summary>
    public string WidgetJson(DateOnly day)
    {
        if (Unreadable)
        {
            return JsonSerializer.Serialize(new Dictionary<string, string> { ["problem"] = HabitFileException.Text });
        }

        List<Dictionary<string, object>> habits = Active
            .Select(h => new Dictionary<string, object> { ["id"] = h.Id, ["name"] = h.Name, ["ticked"] = IsTicked(day, h.Id) })
            .ToList();
        return JsonSerializer.Serialize(new Dictionary<string, object> { ["habits"] = habits });
    }

    /// <summary>Only the type name, like the other view records.</summary>
    public override string ToString() => nameof(HabitsView);
}

/// <summary>
/// One change of a checkbox in a daily note's habits widget (job 1182): the note's day, the habit id (checked by
/// <see cref="HabitStore.IsId"/>) and whether it is ticked now. The page keeps it in <c>habits.json</c>.
/// </summary>
public sealed record HabitTick
{
    public HabitTick(DateOnly day, string id, bool ticked)
    {
        Day = day;
        Id = id;
        Ticked = ticked;
    }

    public DateOnly Day { get; }

    public string Id { get; }

    public bool Ticked { get; }

    /// <summary>Only the type name, like the other view records.</summary>
    public override string ToString() => nameof(HabitTick);
}
