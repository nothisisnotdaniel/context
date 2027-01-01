using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.CSharp.RuntimeBinder;

namespace Context;

/// <summary>
/// Reads the running classic Outlook through its COM interface, late-bound (<c>dynamic</c>, no interop assembly), with
/// the profile that is already signed in. It only attaches to a running Outlook (<c>GetActiveObject</c>) and never
/// starts it, never writes to it, and reads only the sensitivity, subject, location, start, end, all-day flag and
/// (job 483) the organizer and attendee display names of the default Calendar's items, and (job 986) whether the
/// first <see cref="TeamsLink.MaxScan"/> characters of the item's text hold a Teams join link; a private or
/// confidential item (see <see cref="OutlookSensitivity"/>) is skipped. For the month calendar's markers (job 1171) it
/// only counts the items of a range of days, by each one's sensitivity, start, end and all-day flag. When the
/// Mail digest asks (job 286, opt-in), it also reads the Inbox, read-only: the sensitivity first, then only the subject,
/// sender name, received time, message class and the first <see cref="MailDigest.MaxBodyLength"/> body characters of
/// each item. Every <c>Restrict</c> date comes from <see cref="OutlookFilterDate"/> (job 950: the culture's short date
/// and time on the Gregorian calendar). To open a note's mail source (job 660) it shows one Inbox mail with
/// <c>Display()</c>, found by its received minute and sender name after the private check, and changes nothing. For
/// flagged mail (job 1004, opt-in) it reads the Inbox's flagged items through a fixed <c>Restrict</c> filter, each one's
/// sensitivity first, then only its EntryID, subject, sender name and received time, and it shows one mail found by its
/// checked EntryID (<c>GetItemFromID</c>) with <c>Display()</c> after the private check; it never changes a flag.
/// Every COM object it touches is released in a <c>finally</c>. A COM error becomes a kind, never an exception text; a COM
/// error on one calendar item's property (job 311) skips only that item, as hidden.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class OutlookComSource : IOutlookSource
{
    private const string ProgId = "Outlook.Application";

    // OlDefaultFolders: olFolderCalendar.
    private const int CalendarFolder = 9;

    // The most items walked per read, whatever the folder holds.
    private const int MaxItems = 500;

    // The month calendar's cap (job 1171): a walk that reaches this many items is Failed, as its counts would be wrong.
    private const int MaxMonthItems = 2000;

    // The most Inbox items walked per mail read, whatever max asks for.
    private const int MaxMails = 200;

    private const int MkEUnavailable = unchecked((int)0x800401E3);
    private const int EAccessDenied = unchecked((int)0x80070005);
    private const int EAbort = unchecked((int)0x80004004);

    // MAPI_E_NOT_FOUND: GetItemFromID has no item with that EntryID.
    private const int MapiENotFound = unchecked((int)0x8004010F);

    public OutlookAvailability Availability()
    {
        try
        {
            return Type.GetTypeFromProgID(ProgId) is null ? OutlookAvailability.NotInstalled : OutlookAvailability.Available;
        }
        catch (Exception)
        {
            return OutlookAvailability.NotInstalled;
        }
    }

    public OutlookRead<int> Month(DateOnly first, int days, TimeZoneInfo zone)
    {
        Stack<object> held = new();
        try
        {
            if (Attach(held) is not { } application)
            {
                return new OutlookRead<int>(OutlookReadKind.NotRunning);
            }

            // As in Appointments, for the whole range: only these two dates go into the filter.
            DateTime from = ToMachine(first.ToDateTime(TimeOnly.MinValue), zone);
            DateTime to = ToMachine(first.AddDays(days).ToDateTime(TimeOnly.MinValue), zone);
            string filter = "[Start] < '" + OutlookFilterDate.Format(to, CultureInfo.CurrentCulture) + "' AND [End] > '" + OutlookFilterDate.Format(from, CultureInfo.CurrentCulture) + "'";

            dynamic ns = Hold(held, application.GetNamespace("MAPI"));
            dynamic folder = Hold(held, ns.GetDefaultFolder(CalendarFolder));
            dynamic items = Hold(held, folder.Items);
            items.Sort("[Start]");
            items.IncludeRecurrences = true;
            dynamic restricted = Hold(held, items.Restrict(filter));
            return ReadMonth(restricted, first, days, zone);
        }
        catch (Exception e)
        {
            return new OutlookRead<int>(KindOf(e));
        }
        finally
        {
            Release(held);
        }
    }

    // Counts the restricted items on each of the days, releasing each item before the next is asked for. The cap's item
    // ends the walk as Failed, without asking for another.
    internal static OutlookRead<int> ReadMonth(dynamic restricted, DateOnly first, int days, TimeZoneInfo zone)
    {
        int[] counts = new int[days];
        int walked = 0;
        for (object? item = restricted.GetFirst(); item is not null; item = restricted.GetNext())
        {
            try
            {
                walked++;
                if (walked >= MaxMonthItems)
                {
                    return new OutlookRead<int>(OutlookReadKind.Failed);
                }

                if (ReadSpan(item, zone) is { } span)
                {
                    CalendarStore.Tally(counts, first, span.Start, span.End);
                }
            }
            finally
            {
                if (Marshal.IsComObject(item))
                {
                    Marshal.FinalReleaseComObject(item);
                }
            }
        }

        return new OutlookRead<int>(OutlookReadKind.Ok, counts);
    }

    // When an item that is not private runs, in the calendar's zone; null for an item the day's list leaves out too.
    private static (DateTime Start, DateTime End)? ReadSpan(dynamic item, TimeZoneInfo zone)
    {
        try
        {
            object? sensitivity = item.Sensitivity;
            if (OutlookSensitivity.IsPrivate(sensitivity))
            {
                return null;
            }

            DateTime start = (DateTime)item.Start;
            DateTime end = (DateTime)item.End;
            bool allDay = (bool)item.AllDayEvent;
            start = allDay ? start.Date : ToZone(start, zone);
            end = allDay ? end.Date : ToZone(end, zone);

            // The day read's filter ([End] after midnight) never finds an item without length at midnight.
            return start == end && start.TimeOfDay == TimeSpan.Zero ? null : (start, end);
        }
        catch (Exception e) when (e is RuntimeBinderException or InvalidCastException or ArgumentException or COMException)
        {
            // As in ReadAppointment: only this item is skipped, as hidden, and the walk goes on.
            return null;
        }
    }

    public OutlookRead<DateOnly> Oldest(DateOnly today, TimeZoneInfo zone)
    {
        Stack<object> held = new();
        try
        {
            if (Attach(held) is not { } application)
            {
                return new OutlookRead<DateOnly>(OutlookReadKind.NotRunning);
            }
            dynamic ns = Hold(held, application.GetNamespace("MAPI"));
            dynamic folder = Hold(held, ns.GetDefaultFolder(CalendarFolder));
            dynamic items = Hold(held, folder.Items);
            items.Sort("[Start]");
            items.IncludeRecurrences = true;
            DateTime end = ToMachine(today.AddDays(1).ToDateTime(TimeOnly.MinValue), zone);
            dynamic visible = Hold(held, items.Restrict("[Start] < '" + OutlookFilterDate.Format(end, CultureInfo.CurrentCulture) + "' AND ([Sensitivity] = 0 OR [Sensitivity] = 1)"));
            int walked = 0;
            for (object? item = visible.GetFirst(); item is not null; item = visible.GetNext())
            {
                try
                {
                    if (walked++ >= MaxItems)
                    {
                        return new OutlookRead<DateOnly>(OutlookReadKind.Failed);
                    }
                    if (ReadStart(item, zone) is { } start && start <= today)
                    {
                        return new OutlookRead<DateOnly>(OutlookReadKind.Ok, [start]);
                    }
                }
                finally
                {
                    if (Marshal.IsComObject(item))
                    {
                        Marshal.ReleaseComObject(item);
                    }
                }
            }
            return new OutlookRead<DateOnly>(OutlookReadKind.Ok);
        }
        catch (Exception e)
        {
            return new OutlookRead<DateOnly>(KindOf(e));
        }
        finally
        {
            Release(held);
        }
    }

    public OutlookRead<Appointment> Appointments(DateOnly day, TimeZoneInfo zone)
    {
        Stack<object> held = new();
        try
        {
            if (Attach(held) is not { } application)
            {
                return new OutlookRead<Appointment>(OutlookReadKind.NotRunning);
            }

            // The day's bounds in the calendar's zone, as the machine's local time Outlook filters in. Only these two
            // dates go into the filter; no outside text does.
            DateTime from = ToMachine(day.ToDateTime(TimeOnly.MinValue), zone);
            DateTime to = ToMachine(day.AddDays(1).ToDateTime(TimeOnly.MinValue), zone);
            string filter = "[Start] < '" + OutlookFilterDate.Format(to, CultureInfo.CurrentCulture) + "' AND [End] > '" + OutlookFilterDate.Format(from, CultureInfo.CurrentCulture) + "'";

            dynamic ns = Hold(held, application.GetNamespace("MAPI"));
            dynamic folder = Hold(held, ns.GetDefaultFolder(CalendarFolder));
            dynamic items = Hold(held, folder.Items);

            // Outlook expands recurring meetings itself: sort by start, include recurrences, then restrict.
            items.Sort("[Start]");
            items.IncludeRecurrences = true;
            dynamic restricted = Hold(held, items.Restrict(filter));

            List<Appointment> found = [];
            int taken = 0;
            int walked = 0;
            object? next = restricted.GetFirst();
            while (next is not null && walked < MaxItems)
            {
                walked++;
                dynamic item = Hold(held, next);
                Appointment? appointment = ReadAppointment(item, zone);
                if (appointment is not null)
                {
                    found.Insert(taken, appointment);
                    taken++;
                }

                next = restricted.GetNext();
            }

            return new OutlookRead<Appointment>(OutlookReadKind.Ok, found);
        }
        catch (Exception e)
        {
            return new OutlookRead<Appointment>(KindOf(e));
        }
        finally
        {
            Release(held);
        }
    }

    public OutlookRead<MailMessage> RecentMail(DateTime sinceUtc, int max)
    {
        // OlDefaultFolders: olFolderInbox.
        const int InboxFolder = 6;
        Stack<object> held = new();
        try
        {
            if (Attach(held) is not { } application)
            {
                return new OutlookRead<MailMessage>(OutlookReadKind.NotRunning);
            }

            // Only this one date goes into the filter; no outside text does.
            DateTime since = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(sinceUtc, DateTimeKind.Utc), TimeZoneInfo.Local);
            string filter = "[ReceivedTime] >= '" + OutlookFilterDate.Format(since, CultureInfo.CurrentCulture) + "'";

            dynamic ns = Hold(held, application.GetNamespace("MAPI"));
            dynamic folder = Hold(held, ns.GetDefaultFolder(InboxFolder));
            dynamic items = Hold(held, folder.Items);
            dynamic restricted = Hold(held, items.Restrict(filter));
            restricted.Sort("[ReceivedTime]", true);

            List<MailMessage> found = [];
            int taken = 0;
            int limit = Math.Clamp(max, 0, MaxMails);
            int walked = 0;
            object? next = walked < limit ? restricted.GetFirst() : null;
            while (next is not null && walked < limit)
            {
                walked++;
                dynamic item = Hold(held, next);
                MailMessage? message = ReadMail(item);
                if (message is not null)
                {
                    // Insert at the end, an append: the source scan refuses list appends outside the actions class.
                    found.Insert(taken, message);
                    taken++;
                }

                next = walked < limit ? restricted.GetNext() : null;
            }

            return new OutlookRead<MailMessage>(OutlookReadKind.Ok, found);
        }
        catch (Exception e)
        {
            return new OutlookRead<MailMessage>(KindOf(e));
        }
        finally
        {
            Release(held);
        }
    }

    public OutlookRead<FlaggedMail> FlaggedMail(int max)
    {
        // OlDefaultFolders: olFolderInbox.
        const int InboxFolder = 6;
        Stack<object> held = new();
        try
        {
            if (Attach(held) is not { } application)
            {
                return new OutlookRead<FlaggedMail>(OutlookReadKind.NotRunning);
            }

            // A fixed filter (OlFlagStatus: olFlagMarked); no outside text goes into it.
            const string Filter = "[FlagStatus] = 2";

            dynamic ns = Hold(held, application.GetNamespace("MAPI"));
            dynamic folder = Hold(held, ns.GetDefaultFolder(InboxFolder));
            dynamic items = Hold(held, folder.Items);
            dynamic restricted = Hold(held, items.Restrict(Filter));
            restricted.Sort("[ReceivedTime]", true);

            List<FlaggedMail> found = [];
            int taken = 0;
            int limit = Math.Clamp(max, 0, MaxMails);
            int walked = 0;
            object? next = walked < limit ? restricted.GetFirst() : null;
            while (next is not null && walked < limit)
            {
                walked++;
                dynamic item = Hold(held, next);
                FlaggedMail? mail = ReadFlagged(item);
                if (mail is not null)
                {
                    // Insert at the end, an append: the source scan refuses list appends outside the actions class.
                    found.Insert(taken, mail);
                    taken++;
                }

                next = walked < limit ? restricted.GetNext() : null;
            }

            return new OutlookRead<FlaggedMail>(OutlookReadKind.Ok, found);
        }
        catch (Exception e)
        {
            return new OutlookRead<FlaggedMail>(KindOf(e));
        }
        finally
        {
            Release(held);
        }
    }

    public OutlookRead<bool> OpenMailById(string entryId)
    {
        Stack<object> held = new();
        try
        {
            if (Attach(held) is not { } application)
            {
                return new OutlookRead<bool>(OutlookReadKind.NotRunning);
            }

            dynamic ns = Hold(held, application.GetNamespace("MAPI"));
            dynamic item = Hold(held, ns.GetItemFromID(entryId));

            // A private item is never shown, as if there were none; only its sensitivity is read first.
            object? sensitivity = item.Sensitivity;
            if (OutlookSensitivity.IsPrivate(sensitivity))
            {
                return new OutlookRead<bool>(OutlookReadKind.Ok, []);
            }

            item.Display();
            return new OutlookRead<bool>(OutlookReadKind.Ok, [true]);
        }
        catch (COMException e) when (e.HResult == MapiENotFound)
        {
            return new OutlookRead<bool>(OutlookReadKind.Ok, []);
        }
        catch (Exception e)
        {
            return new OutlookRead<bool>(KindOf(e));
        }
        finally
        {
            Release(held);
        }
    }

    // Job 1004: Sensitivity first (private items are skipped as in ReadMail), then only EntryID, Subject, SenderName
    // and ReceivedTime; never the body. Called only by FlaggedMail.
    internal static FlaggedMail? ReadFlagged(dynamic item)
    {
        try
        {
            object? sensitivity = item.Sensitivity;
            if (OutlookSensitivity.IsPrivate(sensitivity))
            {
                return null;
            }

            string entryId = (string?)item.EntryID ?? string.Empty;
            string subject = (string?)item.Subject ?? string.Empty;
            string sender = (string?)item.SenderName ?? string.Empty;
            DateTime received = (DateTime)item.ReceivedTime;
            DateTime receivedUtc = TimeZoneInfo.ConvertTimeToUtc(
                DateTime.SpecifyKind(received, DateTimeKind.Unspecified), TimeZoneInfo.Local);
            return new FlaggedMail(entryId, sender, subject, receivedUtc);
        }
        catch (Exception e) when (e is RuntimeBinderException or InvalidCastException or ArgumentException)
        {
            // Not a mail item, or a time that doesn't exist on this machine: skipped.
            return null;
        }
    }

    public OutlookRead<bool> OpenMail(string sender, DateTime receivedUtc)
    {
        // OlDefaultFolders: olFolderInbox.
        const int InboxFolder = 6;
        Stack<object> held = new();
        try
        {
            if (Attach(held) is not { } application)
            {
                return new OutlookRead<bool>(OutlookReadKind.NotRunning);
            }

            // Only the minute's two times go into the filter; the sender is compared here, never put into it.
            DateTime local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(receivedUtc, DateTimeKind.Utc), TimeZoneInfo.Local);
            DateTime minute = new(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0, DateTimeKind.Unspecified);
            string filter = "[ReceivedTime] >= '" + OutlookFilterDate.Format(minute, CultureInfo.CurrentCulture) + "' AND [ReceivedTime] < '" + OutlookFilterDate.Format(minute.AddMinutes(1), CultureInfo.CurrentCulture) + "'";
            string wanted = DesktopText.OneLine(sender);

            dynamic ns = Hold(held, application.GetNamespace("MAPI"));
            dynamic folder = Hold(held, ns.GetDefaultFolder(InboxFolder));
            dynamic items = Hold(held, folder.Items);
            dynamic restricted = Hold(held, items.Restrict(filter));

            int walked = 0;
            object? next = restricted.GetFirst();
            while (next is not null && walked < MaxMails)
            {
                walked++;
                dynamic item = Hold(held, next);
                if (IsSender(item, wanted))
                {
                    item.Display();
                    return new OutlookRead<bool>(OutlookReadKind.Ok, [true]);
                }

                next = restricted.GetNext();
            }

            return new OutlookRead<bool>(OutlookReadKind.Ok, []);
        }
        catch (Exception e)
        {
            return new OutlookRead<bool>(KindOf(e));
        }
        finally
        {
            Release(held);
        }
    }

    // Sensitivity first (private items are skipped as in ReadMail), then only the sender's display name.
    private static bool IsSender(dynamic item, string wanted)
    {
        try
        {
            object? sensitivity = item.Sensitivity;
            if (OutlookSensitivity.IsPrivate(sensitivity))
            {
                return false;
            }

            string name = (string?)item.SenderName ?? string.Empty;
            return string.Equals(DesktopText.OneLine(name), wanted, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is RuntimeBinderException or InvalidCastException)
        {
            // Not a mail item: skipped.
            return false;
        }
    }

    // The running Outlook, or null when none runs. Never starts one.
    private static dynamic? Attach(Stack<object> held)
    {
        int result = CLSIDFromProgID(ProgId, out Guid clsid);
        if (result != 0)
        {
            return null;
        }

        result = GetActiveObject(ref clsid, IntPtr.Zero, out object? running);
        if (result == MkEUnavailable || running is null)
        {
            return null;
        }

        if (result != 0)
        {
            throw new COMException(null, result);
        }

        held.Push(running);
        return running;
    }

    // The journal's history bound needs only an item's start day: Sensitivity first (private items are skipped as in
    // ReadAppointment), then Start and AllDayEvent, nothing else of the item.
    internal static DateOnly? ReadStart(dynamic item, TimeZoneInfo zone)
    {
        try
        {
            object? sensitivity = item.Sensitivity;
            if (OutlookSensitivity.IsPrivate(sensitivity))
            {
                return null;
            }

            DateTime start = (DateTime)item.Start;
            return DateOnly.FromDateTime((bool)item.AllDayEvent ? start.Date : ToZone(start, zone));
        }
        catch (Exception e) when (e is RuntimeBinderException or InvalidCastException or ArgumentException or COMException)
        {
            // Not an appointment item, a time that doesn't exist in the zone, or a property that throws a COM error
            // (job 311): only this item is skipped, as hidden, and the read goes on.
            return null;
        }
    }

    internal static Appointment? ReadAppointment(dynamic item, TimeZoneInfo zone)
    {
        try
        {
            // Private and Confidential items (and any whose sensitivity can't be read) are skipped before
            // anything else of them is read.
            object? sensitivity = item.Sensitivity;
            if (OutlookSensitivity.IsPrivate(sensitivity))
            {
                return null;
            }

            string subject = (string?)item.Subject ?? string.Empty;
            string? location = (string?)item.Location;
            DateTime start = (DateTime)item.Start;
            DateTime end = (DateTime)item.End;
            bool allDay = (bool)item.AllDayEvent;
            string? uid = ReadUid(item);
            // Job 986: only whether the location or the capped body holds a Teams join link; the body is read only
            // when the location has none, and its text is dropped.
            bool teamsCall = TeamsLink.Has(location) || HasTeamsLink(item);
            // Display names only (job 483), read after the private check; OutlookAttendees drops every entry holding
            // an address. The recipient collection, whose entries carry addresses, is never read.
            OutlookPeople people = OutlookAttendees.People(
                (string?)item.Organizer, (string?)item.RequiredAttendees, (string?)item.OptionalAttendees);
            if (allDay)
            {
                return new Appointment(
                    subject,
                    string.IsNullOrEmpty(location) ? null : location,
                    start.Date,
                    end.Date,
                    true,
                    people.Attendees,
                    people.Organizer,
                    people.OptionalAttendees,
                    uid,
                    teamsCall);
            }

            return new Appointment(
                subject,
                string.IsNullOrEmpty(location) ? null : location,
                ToZone(start, zone),
                ToZone(end, zone),
                false,
                people.Attendees,
                people.Organizer,
                people.OptionalAttendees,
                uid,
                teamsCall);
        }
        catch (Exception e) when (e is RuntimeBinderException or InvalidCastException or ArgumentException or COMException)
        {
            // Not an appointment item, a time that doesn't exist in the zone, or a property that throws a COM error
            // (job 311): only this item is skipped, as hidden, and the read goes on.
            return null;
        }
    }

    // "outlook:" + GlobalAppointmentID (job 287, the same on every occurrence of a series); null when it can't be
    // read or is empty. Only stored in todos.json, never shown.
    private static string? ReadUid(dynamic item)
    {
        try
        {
            string? id = (string?)item.GlobalAppointmentID;
            return string.IsNullOrEmpty(id) ? null : MeetingLink.OutlookUidPrefix + id;
        }
        catch (Exception e) when (e is RuntimeBinderException or InvalidCastException or COMException)
        {
            return null;
        }
    }

    // Job 986: whether the item's plain text, cut to TeamsLink.MaxScan, holds a Teams join link. Called only by
    // ReadAppointment after its private check; only the bool is kept, and any failure counts as no link.
    private static bool HasTeamsLink(dynamic item)
    {
        try
        {
            string text = (string?)item.Body ?? string.Empty;
            if (text.Length > TeamsLink.MaxScan)
            {
                text = text[..TeamsLink.MaxScan];
            }

            return TeamsLink.Has(text);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static MailMessage? ReadMail(dynamic item)
    {
        try
        {
            // Private and Confidential items (and any whose sensitivity can't be read) are skipped before
            // anything else of them is read.
            object? sensitivity = item.Sensitivity;
            if (OutlookSensitivity.IsPrivate(sensitivity))
            {
                return null;
            }

            string subject = (string?)item.Subject ?? string.Empty;
            string sender = (string?)item.SenderName ?? string.Empty;
            DateTime received = (DateTime)item.ReceivedTime;
            string messageClass = (string?)item.MessageClass ?? string.Empty;
            string body = (string?)item.Body ?? string.Empty;
            if (body.Length > MailDigest.MaxBodyLength)
            {
                // Never ends in a lone high surrogate.
                int keep = char.IsHighSurrogate(body[MailDigest.MaxBodyLength - 1])
                    ? MailDigest.MaxBodyLength - 1
                    : MailDigest.MaxBodyLength;
                body = body[..keep];
            }

            DateTime receivedUtc = TimeZoneInfo.ConvertTimeToUtc(
                DateTime.SpecifyKind(received, DateTimeKind.Unspecified), TimeZoneInfo.Local);
            return new MailMessage(subject, sender, receivedUtc, messageClass, body);
        }
        catch (Exception e) when (e is RuntimeBinderException or InvalidCastException or ArgumentException)
        {
            // Not a mail item, or a time that doesn't exist on this machine: skipped.
            return null;
        }
    }

    // A wall-clock time in the calendar's zone as the machine's local time.
    private static DateTime ToMachine(DateTime wallClock, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(wallClock, DateTimeKind.Unspecified), zone, TimeZoneInfo.Local);

    // A machine-local time from Outlook as a wall-clock time in the calendar's zone.
    private static DateTime ToZone(DateTime machine, TimeZoneInfo zone) =>
        DateTime.SpecifyKind(
            TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(machine, DateTimeKind.Unspecified), TimeZoneInfo.Local, zone),
            DateTimeKind.Unspecified);

    internal static OutlookReadKind KindOf(Exception e) => e switch
    {
        UnauthorizedAccessException => OutlookReadKind.Denied,
        COMException com when com.HResult == EAccessDenied || com.HResult == EAbort => OutlookReadKind.Denied,
        COMException com when com.HResult == MkEUnavailable => OutlookReadKind.NotRunning,
        _ => OutlookReadKind.Failed,
    };

    private static object Hold(Stack<object> held, object value)
    {
        held.Push(value);
        return value;
    }

    private static void Release(Stack<object> held)
    {
        while (held.TryPop(out object? value))
        {
            try
            {
                if (Marshal.IsComObject(value))
                {
                    Marshal.FinalReleaseComObject(value);
                }
            }
            catch (Exception)
            {
                // Releasing never fails a read.
            }
        }
    }

    [DllImport("ole32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CLSIDFromProgID(string progId, out Guid clsid);

    [DllImport("oleaut32.dll", ExactSpelling = true)]
    private static extern int GetActiveObject(
        ref Guid clsid, IntPtr reserved, [MarshalAs(UnmanagedType.IUnknown)] out object? unknown);
}
