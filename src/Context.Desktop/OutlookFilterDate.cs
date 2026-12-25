using System.Globalization;

namespace Context;

/// <summary>
/// Formats a machine-local date for an Outlook <c>Restrict</c> filter (Jet syntax, a date inside <c>'…'</c>), which
/// Outlook parses in the user's current culture. The text is the culture's short date and short time (<c>g</c>) on
/// the Gregorian calendar, so a culture such as th-TH writes 2026 rather than its Buddhist-era 2569; for every
/// Gregorian culture that is the same text as plain <c>g</c>. When the culture offers no Gregorian calendar, or the
/// text would hold an apostrophe (which would end the quoted string), it is the invariant <c>MM/dd/yyyy HH:mm</c>.
/// The culture passed in is never changed: the calendar is set on a clone. Pure and platform-neutral (no COM).
/// </summary>
internal static class OutlookFilterDate
{
    private const string FixedPattern = "MM/dd/yyyy HH:mm";

    /// <summary>The filter text of <paramref name="local"/> in <paramref name="culture"/>.</summary>
    internal static string Format(DateTime local, CultureInfo culture) => Format(local, culture, culture.OptionalCalendars);

    /// <summary>
    /// As <see cref="Format(DateTime, CultureInfo)"/>, with the culture's optional calendars passed in, so a test can
    /// give a non-Gregorian culture no Gregorian calendar to fall back on.
    /// </summary>
    internal static string Format(DateTime local, CultureInfo culture, IReadOnlyList<Calendar> optionalCalendars)
    {
        CultureInfo clone = (CultureInfo)culture.Clone();
        if (clone.DateTimeFormat.Calendar is not GregorianCalendar)
        {
            GregorianCalendar? gregorian = FirstGregorian(optionalCalendars);
            if (gregorian is null)
            {
                return Fixed(local);
            }

            clone.DateTimeFormat.Calendar = gregorian;
        }

        string text = local.ToString("g", clone);
        return text.Contains('\'', StringComparison.Ordinal) ? Fixed(local) : text;
    }

    private static GregorianCalendar? FirstGregorian(IReadOnlyList<Calendar> calendars)
    {
        foreach (Calendar calendar in calendars)
        {
            if (calendar is GregorianCalendar gregorian)
            {
                return gregorian;
            }
        }

        return null;
    }

    private static string Fixed(DateTime local) => local.ToString(FixedPattern, CultureInfo.InvariantCulture);
}
