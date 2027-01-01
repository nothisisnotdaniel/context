namespace Context.Tests;

/// <summary>
/// An Outlook source in memory: the test sets the availability, the kind and the items each call answers, and can
/// make a call throw or block on a gate until <see cref="Release"/> (or <see cref="Dispose"/>). It counts the calls
/// and records their arguments; it never touches COM or Outlook. A blocked read waits at most its release bound
/// (30 s unless the ctor sets one, job 491), then throws a <see cref="TimeoutException"/> that says
/// <see cref="Release"/> was not called, so a test that fails before it releases never blocks a pool thread forever.
/// </summary>
internal sealed class FakeOutlookSource(TimeSpan? releaseBound = null) : IOutlookSource, IDisposable
{
    /// <summary>The longest a blocked read waits for <see cref="Release"/> unless the ctor sets a bound.</summary>
    public static readonly TimeSpan DefaultReleaseBound = TimeSpan.FromSeconds(30);

    private readonly TimeSpan releaseBound = releaseBound ?? DefaultReleaseBound;
    private readonly object gate = new();
    private readonly ManualResetEventSlim open = new(initialState: true);
    private readonly ManualResetEventSlim appointmentsOpen = new(initialState: true);
    private readonly List<(DateOnly Day, TimeZoneInfo Zone)> appointmentCalls = [];
    private readonly List<(DateTime SinceUtc, int Max)> mailCalls = [];
    private readonly List<(string Sender, DateTime ReceivedUtc)> openCalls = [];
    private readonly List<int> flaggedCalls = [];
    private readonly List<string> openedIds = [];
    private int availabilityCalls;
    private int oldestCalls;
    private readonly ManualResetEventSlim monthOpen = new(initialState: true);
    private readonly List<DateOnly> monthCalls = [];

    /// <summary>The first day of every <see cref="Month"/> call (job 1171), in order.</summary>
    public IReadOnlyList<DateOnly> MonthCalls
    {
        get
        {
            lock (gate)
            {
                return [.. monthCalls];
            }
        }
    }

    /// <summary>
    /// Set when the first <see cref="Month"/> call, or the first after the last <see cref="BlockMonths"/>, has been
    /// recorded, before it waits on a gate.
    /// </summary>
    public TaskCompletionSource MonthEntered { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The kind every <see cref="Month"/> call answers; Ok counts the items of <see cref="Days"/>.</summary>
    public OutlookReadKind MonthKind { get; set; } = OutlookReadKind.Ok;

    /// <summary>When set, <see cref="Month"/> throws this after counting the call.</summary>
    public Exception? MonthThrows { get; set; }

    public int OldestCalls => Volatile.Read(ref oldestCalls);
    public TaskCompletionSource OldestEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource AppointmentsEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Set when the first <see cref="OpenMail"/> call has been recorded (job 660), before it waits on the gate.</summary>
    public TaskCompletionSource OpenEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public OutlookAvailability Available { get; set; } = OutlookAvailability.Available;

    /// <summary>The kind every <see cref="Appointments"/> call answers.</summary>
    public OutlookReadKind AppointmentKind { get; set; } = OutlookReadKind.Ok;

    /// <summary>The items an <see cref="OutlookReadKind.Ok"/> <see cref="Appointments"/> call answers, by day.</summary>
    public Dictionary<DateOnly, IReadOnlyList<Appointment>> Days { get; } = [];

    /// <summary>The kind every <see cref="RecentMail"/> call answers.</summary>
    public OutlookReadKind MailKind { get; set; } = OutlookReadKind.Ok;

    /// <summary>The mails an <see cref="OutlookReadKind.Ok"/> <see cref="RecentMail"/> call answers.</summary>
    public List<MailMessage> Mails { get; } = [];

    /// <summary>The kind every <see cref="OpenMail"/> call answers (job 660).</summary>
    public OutlookReadKind OpenKind { get; set; } = OutlookReadKind.Ok;

    /// <summary>Whether an <see cref="OutlookReadKind.Ok"/> <see cref="OpenMail"/> call found (and showed) the mail.</summary>
    public bool OpenFound { get; set; } = true;

    /// <summary>The kind every <see cref="FlaggedMail"/> call answers (job 1004).</summary>
    public OutlookReadKind FlaggedKind { get; set; } = OutlookReadKind.Ok;

    /// <summary>The flagged mails an <see cref="OutlookReadKind.Ok"/> <see cref="FlaggedMail"/> call answers; the test may change it between calls.</summary>
    public List<FlaggedMail> Flagged { get; } = [];

    /// <summary>The kind every <see cref="OpenMailById"/> call answers (job 1004).</summary>
    public OutlookReadKind OpenByIdKind { get; set; } = OutlookReadKind.Ok;

    /// <summary>Whether an <see cref="OutlookReadKind.Ok"/> <see cref="OpenMailById"/> call found (and showed) the mail.</summary>
    public bool OpenByIdFound { get; set; } = true;

    /// <summary>
    /// When set, <see cref="Appointments"/>, <see cref="RecentMail"/>, <see cref="OpenMail"/>, <see cref="FlaggedMail"/>
    /// and <see cref="OpenMailById"/> throw this after counting the call.
    /// </summary>
    public Exception? Throws { get; set; }

    public int AppointmentCalls
    {
        get
        {
            lock (gate)
            {
                return appointmentCalls.Count;
            }
        }
    }

    public int MailCalls
    {
        get
        {
            lock (gate)
            {
                return mailCalls.Count;
            }
        }
    }

    /// <summary>The arguments of every <see cref="RecentMail"/> call, in order.</summary>
    public IReadOnlyList<(DateTime SinceUtc, int Max)> MailArguments
    {
        get
        {
            lock (gate)
            {
                return [.. mailCalls];
            }
        }
    }

    /// <summary>The arguments of every <see cref="OpenMail"/> call, in order.</summary>
    public IReadOnlyList<(string Sender, DateTime ReceivedUtc)> OpenCalls
    {
        get
        {
            lock (gate)
            {
                return [.. openCalls];
            }
        }
    }

    /// <summary>The number of <see cref="FlaggedMail"/> calls (job 1004).</summary>
    public int FlaggedCalls
    {
        get
        {
            lock (gate)
            {
                return flaggedCalls.Count;
            }
        }
    }

    /// <summary>The max of every <see cref="FlaggedMail"/> call, in order.</summary>
    public IReadOnlyList<int> FlaggedArguments
    {
        get
        {
            lock (gate)
            {
                return [.. flaggedCalls];
            }
        }
    }

    /// <summary>The EntryID of every <see cref="OpenMailById"/> call, in order (job 1004).</summary>
    public IReadOnlyList<string> OpenedIds
    {
        get
        {
            lock (gate)
            {
                return [.. openedIds];
            }
        }
    }

    public int AvailabilityCalls => Volatile.Read(ref availabilityCalls);

    /// <summary>The arguments of every <see cref="Appointments"/> call, in order.</summary>
    public IReadOnlyList<(DateOnly Day, TimeZoneInfo Zone)> AppointmentArguments
    {
        get
        {
            lock (gate)
            {
                return [.. appointmentCalls];
            }
        }
    }

    /// <summary>Makes every later read wait until <see cref="Release"/> or <see cref="Dispose"/>.</summary>
    public void Block() => open.Reset();

    public void BlockAppointments() => appointmentsOpen.Reset();

    /// <summary>Makes every later <see cref="Month"/> read wait, and no other; call it only while none runs.</summary>
    public void BlockMonths()
    {
        MonthEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        monthOpen.Reset();
    }

    /// <summary>Lets every waiting and later read through.</summary>
    public void Release()
    {
        monthOpen.Set();
        appointmentsOpen.Set();
        open.Set();
    }

    public OutlookAvailability Availability()
    {
        Interlocked.Increment(ref availabilityCalls);
        return Available;
    }

    public OutlookRead<DateOnly> Oldest(DateOnly today, TimeZoneInfo zone)
    {
        Interlocked.Increment(ref oldestCalls);
        OldestEntered.TrySetResult();
        WaitForRelease();
        return new OutlookRead<DateOnly>(AppointmentKind, Days.Where(pair => pair.Key <= today && pair.Value.Count > 0)
            .Select(pair => pair.Key).Order().Take(1).ToList());
    }

    public OutlookRead<Appointment> Appointments(DateOnly day, TimeZoneInfo zone)
    {
        lock (gate)
        {
            appointmentCalls.Add((day, zone));
        }

        AppointmentsEntered.TrySetResult();
        WaitForRelease(appointmentsOpen);
        WaitForRelease();
        if (Throws is not null)
        {
            throw Throws;
        }

        if (AppointmentKind != OutlookReadKind.Ok)
        {
            return new OutlookRead<Appointment>(AppointmentKind);
        }

        return new OutlookRead<Appointment>(OutlookReadKind.Ok, Days.TryGetValue(day, out IReadOnlyList<Appointment>? items) ? items : []);
    }

    public OutlookRead<int> Month(DateOnly first, int days, TimeZoneInfo zone)
    {
        lock (gate)
        {
            monthCalls.Add(first);
        }

        MonthEntered.TrySetResult();
        WaitForRelease(monthOpen);
        WaitForRelease();
        if (MonthThrows is not null)
        {
            throw MonthThrows;
        }

        return MonthKind == OutlookReadKind.Ok
            ? new OutlookRead<int>(
                OutlookReadKind.Ok,
                Enumerable.Range(0, days).Select(i => Days.TryGetValue(first.AddDays(i), out IReadOnlyList<Appointment>? items) ? items.Count : 0).ToArray())
            : new OutlookRead<int>(MonthKind);
    }

    public OutlookRead<MailMessage> RecentMail(DateTime sinceUtc, int max)
    {
        lock (gate)
        {
            mailCalls.Add((sinceUtc, max));
        }

        WaitForRelease();
        if (Throws is not null)
        {
            throw Throws;
        }

        if (MailKind != OutlookReadKind.Ok)
        {
            return new OutlookRead<MailMessage>(MailKind);
        }

        lock (gate)
        {
            return new OutlookRead<MailMessage>(OutlookReadKind.Ok, [.. Mails]);
        }
    }

    public OutlookRead<bool> OpenMail(string sender, DateTime receivedUtc)
    {
        lock (gate)
        {
            openCalls.Add((sender, receivedUtc));
        }

        OpenEntered.TrySetResult();
        WaitForRelease();
        if (Throws is not null)
        {
            throw Throws;
        }

        if (OpenKind != OutlookReadKind.Ok)
        {
            return new OutlookRead<bool>(OpenKind);
        }

        return new OutlookRead<bool>(OutlookReadKind.Ok, OpenFound ? [true] : []);
    }

    public OutlookRead<FlaggedMail> FlaggedMail(int max)
    {
        lock (gate)
        {
            flaggedCalls.Add(max);
        }

        WaitForRelease();
        if (Throws is not null)
        {
            throw Throws;
        }

        if (FlaggedKind != OutlookReadKind.Ok)
        {
            return new OutlookRead<FlaggedMail>(FlaggedKind);
        }

        lock (gate)
        {
            return new OutlookRead<FlaggedMail>(OutlookReadKind.Ok, [.. Flagged]);
        }
    }

    public OutlookRead<bool> OpenMailById(string entryId)
    {
        lock (gate)
        {
            openedIds.Add(entryId);
        }

        WaitForRelease();
        if (Throws is not null)
        {
            throw Throws;
        }

        if (OpenByIdKind != OutlookReadKind.Ok)
        {
            return new OutlookRead<bool>(OpenByIdKind);
        }

        return new OutlookRead<bool>(OutlookReadKind.Ok, OpenByIdFound ? [true] : []);
    }

    // Waits for the gate with the release bound; past it the read fails, naming what it waited for.
    private void WaitForRelease() => WaitForRelease(open);

    private void WaitForRelease(ManualResetEventSlim latch)
    {
        if (!latch.Wait(releaseBound))
        {
            throw new TimeoutException($"FakeOutlookSource: Release() not called within {BoundedWait.Describe(releaseBound)}");
        }
    }

    /// <summary>Releases the gate, so no read stays blocked after the test; the gate itself is kept for late reads.</summary>
    public void Dispose() => Release();
}
