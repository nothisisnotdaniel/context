namespace Context;

/// <summary>
/// The todos tied to the other occurrences of a meeting series (job 1061), as <see cref="MeetingSeriesTodos.Select"/>
/// gives them. The todos hold raw text and an untrusted Uid that is never shown.
/// </summary>
internal sealed record MeetingSeriesTodosView
{
    public MeetingSeriesTodosView(IReadOnlyList<TodoItem> open, IReadOnlyList<TodoItem> done)
    {
        Open = open;
        Done = done;
    }

    /// <summary>The open todos, by <see cref="MeetingLink.Start"/>, earliest first; ties in <see cref="TodoStore.List"/> order.</summary>
    public IReadOnlyList<TodoItem> Open { get; }

    /// <summary>The done todos, in <see cref="TodoStore.ListAllDone"/> order (latest done first).</summary>
    public IReadOnlyList<TodoItem> Done { get; }

    /// <summary>Returns only the type name, so formatting it never prints todo text or a Uid.</summary>
    public override string ToString() => nameof(MeetingSeriesTodosView);
}

/// <summary>
/// Picks the todos of a whole meeting series (job 1061): those tied to an occurrence with the same
/// <see cref="MeetingLink.Uid"/> as the page's appointments, but to none of these appointments themselves.
/// </summary>
internal static class MeetingSeriesTodos
{
    /// <summary>The non-null Uids of <paramref name="appointments"/> (ordinal): the series they belong to.</summary>
    public static IReadOnlySet<string> Uids(IReadOnlyList<Appointment> appointments) =>
        appointments.Select(a => a.Uid).OfType<string>().ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The todos of <paramref name="open"/> (<see cref="TodoStore.List"/>) and <paramref name="done"/>
    /// (<see cref="TodoStore.ListAllDone"/>) whose meeting has one of the <see cref="Uids"/> of
    /// <paramref name="appointments"/> and <see cref="MeetingLink.Matches"/> none of them; titles are never compared. A
    /// done todo whose id is open too (its archive copy was left behind) is dropped: the open copy counts.
    /// </summary>
    public static MeetingSeriesTodosView Select(
        IReadOnlyList<TodoItem> open, IReadOnlyList<TodoItem> done, IReadOnlyList<Appointment> appointments)
    {
        IReadOnlySet<string> uids = Uids(appointments);
        bool InSeries(TodoItem todo) =>
            todo.Meeting is { } link && uids.Contains(link.Uid) && !appointments.Any(link.Matches);

        HashSet<Guid> openIds = open.Select(t => t.Id).ToHashSet();

        // OrderBy is stable, so todos of the same occurrence keep their List() order.
        return new MeetingSeriesTodosView(
            open.Where(InSeries).OrderBy(t => t.Meeting!.Start).ToList(),
            done.Where(t => InSeries(t) && !openIds.Contains(t.Id)).ToList());
    }
}
