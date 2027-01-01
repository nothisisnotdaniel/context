using System.Globalization;

namespace Context.Tests;

public sealed class OutlookFilterDateTests
{
    private const string CurrentCulture = ", CultureInfo.CurrentCulture)";

    // Split so this file never names the real Outlook source (Tests_NeverReferenceTheRealOutlookSource).
    private const string ComSourceFile = "Outlook" + "ComSource.cs";

    private static readonly DateTime Christmas = new(2026, 12, 25, 14, 5, 0);

    // 950 AC-1, AC-2, AC-4, AC-6: the exact text under each culture; th-TH writes the Gregorian 2026, not 2569, and
    // a pattern that would print an apostrophe falls back to the invariant fixed text.
    [Theory]
    [InlineData("en-US", "12/25/2026 2:05\u202FPM")]
    [InlineData("de-DE", "25.12.2026 14:05")]
    [InlineData("th-TH", "25/12/2026 14:05")]
    [InlineData("apostrophe-date", "12/25/2026 14:05")]
    [InlineData("apostrophe-time", "12/25/2026 14:05")]
    public void Format_Culture_GivesExactText(string name, string expected)
    {
        Assert.Equal(expected, OutlookFilterDate.Format(Christmas, Culture(name)));
    }

    // 950 AC-2: the apostrophe cultures would print a "'" with plain "g".
    [Theory]
    [InlineData("apostrophe-date", "25'12'2026 14:05")]
    [InlineData("apostrophe-time", "25.12.2026 14'05")]
    public void Format_ApostropheCulture_WouldPrintAnApostrophe(string name, string plain)
    {
        Assert.Equal(plain, Christmas.ToString("g", Culture(name)));
    }

    // 950 AC-7: a Gregorian culture whose text holds no apostrophe keeps today's string.
    [Theory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    [InlineData("ja-JP")]
    [InlineData("fr-CA")]
    public void Format_GregorianCulture_KeepsTodaysString(string name)
    {
        CultureInfo culture = new CultureInfo(name);

        Assert.Equal(Christmas.ToString("g", culture), OutlookFilterDate.Format(Christmas, culture));
    }

    // 950 AC-1, AC-8: th-TH's own calendar stays Thai Buddhist after the call, and a read-only culture works.
    [Fact]
    public void Format_ThaiCulture_LeavesTheCultureUnchanged()
    {
        CultureInfo thai = new CultureInfo("th-TH");
        Assert.IsType<ThaiBuddhistCalendar>(thai.DateTimeFormat.Calendar);
        Assert.Contains("2569", Christmas.ToString("g", thai));

        Assert.Equal("25/12/2026 14:05", OutlookFilterDate.Format(Christmas, thai));
        Assert.IsType<ThaiBuddhistCalendar>(thai.DateTimeFormat.Calendar);

        CultureInfo readOnly = CultureInfo.GetCultureInfo("th-TH");
        Assert.True(readOnly.IsReadOnly);
        Assert.Equal("25/12/2026 14:05", OutlookFilterDate.Format(Christmas, readOnly));
        Assert.IsType<ThaiBuddhistCalendar>(readOnly.DateTimeFormat.Calendar);
    }

    // 950 AC-9: a non-Gregorian culture with no Gregorian optional calendar gets the invariant fixed text.
    [Fact]
    public void Format_NoGregorianCalendar_GivesFixedText()
    {
        CultureInfo thai = new CultureInfo("th-TH");

        string text = OutlookFilterDate.Format(Christmas, thai, new Calendar[] { new ThaiBuddhistCalendar() });

        Assert.Equal("12/25/2026 14:05", text);
        Assert.IsType<ThaiBuddhistCalendar>(thai.DateTimeFormat.Calendar);
    }

    // A culture by test name: a real one, or a de-DE clone whose short date or short time prints an apostrophe.
    private static CultureInfo Culture(string name)
    {
        if (name == "apostrophe-date")
        {
            CultureInfo date = (CultureInfo)new CultureInfo("de-DE").Clone();
            date.DateTimeFormat.ShortDatePattern = "dd\\'MM\\'yyyy";
            return date;
        }

        if (name == "apostrophe-time")
        {
            CultureInfo time = (CultureInfo)new CultureInfo("de-DE").Clone();
            time.DateTimeFormat.ShortTimePattern = "HH\\'mm";
            return time;
        }

        return new CultureInfo(name);
    }

    // 950 AC-3, AC-10: each of the Restrict filters names the fields it named before job 950 and joins only
    // OutlookFilterDate.Format results into its quotes; the old "g" formatter is gone.
    [Fact]
    public void ComSource_RestrictFilters_UseOnlyTheFormatter()
    {
        string source = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, ComSourceFile));

        Assert.DoesNotContain("ToString(\"g\"", source);
        Assert.DoesNotContain("\"g\"", source);
        Assert.DoesNotContain("private static string Filter(", source);
        // 1004: the flagged-mail read's filter is fixed text, no date.
        // 1171: the month read has the day read's filter, for its whole range.
        Assert.Equal(6, Count(source, ".Restrict("));
        Assert.Equal(8, Count(source, "OutlookFilterDate.Format("));

        AssertIn(source, "Oldest",
            "items.Restrict(\"[Start] < '\" + " + Format("end") + " + \"' AND ([Sensitivity] = 0 OR [Sensitivity] = 1)\"));");
        AssertIn(source, "Appointments",
            "string filter = \"[Start] < '\" + " + Format("to") + " + \"' AND [End] > '\" + " + Format("from") + " + \"'\";");
        AssertIn(source, "Month",
            "string filter = \"[Start] < '\" + " + Format("to") + " + \"' AND [End] > '\" + " + Format("from") + " + \"'\";");
        AssertIn(source, "RecentMail", "string filter = \"[ReceivedTime] >= '\" + " + Format("since") + " + \"'\";");
        AssertIn(source, "OpenMail",
            "string filter = \"[ReceivedTime] >= '\" + " + Format("minute") + " + \"' AND [ReceivedTime] < '\" + "
            + Format("minute.AddMinutes(1)") + " + \"'\";");
        AssertIn(source, "FlaggedMail", "const string Filter = \"[FlagStatus] = 2\";");
        AssertIn(source, "FlaggedMail", "items.Restrict(Filter)");
    }

    private static string Format(string date) => "OutlookFilterDate.Format(" + date + CurrentCulture;

    private static int Count(string text, string part)
    {
        int count = 0;
        int at = text.IndexOf(part, StringComparison.Ordinal);
        while (at >= 0)
        {
            count++;
            at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal);
        }

        return count;
    }

    // The expected line sits in the body of the named public method (up to the next public member).
    private static void AssertIn(string source, string method, string line)
    {
        int start = source.IndexOf("public OutlookRead<", StringComparison.Ordinal);
        int declaration = -1;
        while (start >= 0)
        {
            int nameAt = source.IndexOf(">", start, StringComparison.Ordinal) + 2;
            if (string.CompareOrdinal(source, nameAt, method + "(", 0, method.Length + 1) == 0)
            {
                declaration = start;
                break;
            }

            start = source.IndexOf("public OutlookRead<", start + 1, StringComparison.Ordinal);
        }

        Assert.True(declaration >= 0, "No method " + method + " in " + ComSourceFile);
        int next = source.IndexOf("\n    public ", declaration + 1, StringComparison.Ordinal);
        string body = next < 0 ? source[declaration..] : source[declaration..next];
        Assert.Contains(line, body);
    }
}
