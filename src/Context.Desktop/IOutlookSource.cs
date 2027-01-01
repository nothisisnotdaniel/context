namespace Context;

/// <summary>Whether Outlook can be read on this machine at all.</summary>
internal enum OutlookAvailability
{
    /// <summary>Not Windows: there is no Outlook COM interface.</summary>
    Unsupported,

    /// <summary>Windows without classic Outlook (the new Outlook has no COM interface).</summary>
    NotInstalled,

    /// <summary>Classic Outlook is installed; it can be read while it runs.</summary>
    Available,
}

/// <summary>How one read from Outlook ended.</summary>
internal enum OutlookReadKind
{
    /// <summary>Read; the items are filled.</summary>
    Ok,

    /// <summary>Outlook isn't running; it is never started.</summary>
    NotRunning,

    /// <summary>Outlook (or its object-model guard) refused access.</summary>
    Denied,

    /// <summary>Any other error.</summary>
    Failed,

    /// <summary>Consent was withdrawn before the source was called.</summary>
    Off,
}

/// <summary>
/// One read from Outlook: its <see cref="Kind"/> and, for <see cref="OutlookReadKind.Ok"/>, the items (raw outside
/// text). Never an exception message.
/// </summary>
internal sealed record OutlookRead<T>
{
    public OutlookRead(OutlookReadKind kind, IReadOnlyList<T>? items = null)
    {
        Kind = kind;
        Items = items ?? [];
    }

    public OutlookReadKind Kind { get; }

    /// <summary>The items read; empty unless <see cref="Kind"/> is <see cref="OutlookReadKind.Ok"/>.</summary>
    public IReadOnlyList<T> Items { get; }

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(OutlookRead<T>);
}

/// <summary>
/// Reads the default Calendar of the Outlook that is already running, read-only. Calls may block (Outlook
/// busy, a security prompt); <see cref="DesktopState"/> bounds them with its <see cref="DesktopState.OutlookTimeout"/>.
/// </summary>
internal interface IOutlookSource
{
    /// <summary>Whether classic Outlook can be read here; reads no calendar data.</summary>
    public OutlookAvailability Availability();

    public OutlookRead<DateOnly> Oldest(DateOnly today, TimeZoneInfo zone);

    /// <summary>The appointments touching <paramref name="day"/>, with times in <paramref name="zone"/>.</summary>
    public OutlookRead<Appointment> Appointments(DateOnly day, TimeZoneInfo zone);

    /// <summary>
    /// How many appointments each of the <paramref name="days"/> days from <paramref name="first"/> on has in
    /// <paramref name="zone"/> (job 1171, the month calendar's markers), in one read-only walk: Ok with one number per
    /// day, private items not counted. Reads only each item's sensitivity, start, end and all-day flag; a range with
    /// too many items to count is Failed, never a wrong number.
    /// </summary>
    public OutlookRead<int> Month(DateOnly first, int days, TimeZoneInfo zone);

    /// <summary>
    /// At most <paramref name="max"/> Inbox mails received since <paramref name="sinceUtc"/>, newest first, read-only
    /// (job 286): only subject, sender name, received time, message class and the first
    /// <see cref="MailDigest.MaxBodyLength"/> body characters; private items are skipped.
    /// </summary>
    public OutlookRead<MailMessage> RecentMail(DateTime sinceUtc, int max);

    /// <summary>
    /// Shows the first non-private Inbox mail from <paramref name="sender"/> received in the minute of
    /// <paramref name="receivedUtc"/> in Outlook's own window (job 660, a note's mail source): Ok with
    /// <c>[true]</c> when one was shown, Ok and empty when none matches. Reads only each item's sensitivity and sender
    /// name, never starts Outlook and never changes an item.
    /// </summary>
    public OutlookRead<bool> OpenMail(string sender, DateTime receivedUtc);

    /// <summary>
    /// At most <paramref name="max"/> flagged Inbox mails (job 1004; the Inbox only, flag status "flagged"), newest
    /// received first, read-only: only each item's sensitivity (private items are skipped), EntryID, subject, sender
    /// name and received time; never a body, never a change to an item or its flag.
    /// </summary>
    public OutlookRead<FlaggedMail> FlaggedMail(int max);

    /// <summary>
    /// Shows the mail whose EntryID is <paramref name="entryId"/> (job 1004, an inbox line's Open in Outlook link) in
    /// Outlook's own window: Ok with <c>[true]</c> when shown, Ok and empty when there is no such mail or it is private.
    /// Reads only its sensitivity before it is shown, never starts Outlook and never changes the item.
    /// </summary>
    public OutlookRead<bool> OpenMailById(string entryId);
}

/// <summary>
/// One flagged Inbox mail (job 1004), raw outside text: its EntryID (the inbox line's link), sender display name,
/// subject and received time in UTC.
/// </summary>
internal sealed record FlaggedMail
{
    public FlaggedMail(string entryId, string sender, string subject, DateTime receivedUtc)
    {
        EntryId = entryId;
        Sender = sender;
        Subject = subject;
        ReceivedUtc = receivedUtc;
    }

    public string EntryId { get; }

    public string Sender { get; }

    public string Subject { get; }

    public DateTime ReceivedUtc { get; }

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(FlaggedMail);
}

/// <summary>The Outlook source on an OS other than Windows: nothing can be read.</summary>
internal sealed class UnsupportedOutlookSource : IOutlookSource
{
    public OutlookRead<DateOnly> Oldest(DateOnly today, TimeZoneInfo zone) => new(OutlookReadKind.Failed);

    public OutlookAvailability Availability() => OutlookAvailability.Unsupported;

    public OutlookRead<Appointment> Appointments(DateOnly day, TimeZoneInfo zone) => new(OutlookReadKind.Failed);

    public OutlookRead<int> Month(DateOnly first, int days, TimeZoneInfo zone) => new(OutlookReadKind.Failed);

    public OutlookRead<MailMessage> RecentMail(DateTime sinceUtc, int max) => new(OutlookReadKind.Failed);

    public OutlookRead<bool> OpenMail(string sender, DateTime receivedUtc) => new(OutlookReadKind.Failed);

    public OutlookRead<FlaggedMail> FlaggedMail(int max) => new(OutlookReadKind.Failed);

    public OutlookRead<bool> OpenMailById(string entryId) => new(OutlookReadKind.Failed);
}

/// <summary>
/// The settings page's Outlook section (<see cref="DesktopState.OutlookSetting"/>): whether Outlook can be read here,
/// whether the setting is on, and whether <c>settings.json</c> couldn't be read (then it shows as off).
/// </summary>
internal sealed record OutlookSettingView
{
    public OutlookSettingView(OutlookAvailability availability, bool enabled, bool unreadable)
    {
        Availability = availability;
        Enabled = enabled;
        Unreadable = unreadable;
    }

    public OutlookAvailability Availability { get; }

    /// <summary>The stored value; false when there is none or it can't be read.</summary>
    public bool Enabled { get; }

    /// <summary>True when <c>settings.json</c> couldn't be read.</summary>
    public bool Unreadable { get; }

    /// <summary>Whether mail suggestions are on (job 286); false when unset or unreadable.</summary>
    public bool MailDigestEnabled { get; init; }

    /// <summary>Whether flagged mail is added to the inbox (job 1004); false when unset or unreadable.</summary>
    public bool FlaggedMailEnabled { get; init; }

    /// <summary>Only the type name, like the other view records.</summary>
    public override string ToString() => nameof(OutlookSettingView);
}
