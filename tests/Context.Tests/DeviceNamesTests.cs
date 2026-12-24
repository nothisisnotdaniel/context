namespace Context.Tests;

// Job 895: the one pure device-name rule, the same answers on every OS (no file system).
public sealed class DeviceNamesTests
{
    public static TheoryData<string> Reserved()
    {
        TheoryData<string> names = new TheoryData<string>();
        List<string> stems = ["CON", "PRN", "AUX", "NUL"];
        for (int i = 1; i <= 9; i++)
        {
            stems.Add("COM" + i);
            stems.Add("LPT" + i);
        }

        foreach (string stem in stems)
        {
            string mixed = stem[0] + stem[1..].ToLowerInvariant();
            foreach (string form in new[] { stem, stem.ToLowerInvariant(), mixed })
            {
                names.Add(form);
                names.Add(form + ".md");
                names.Add(form + ".tar.gz");
            }
        }

        return names;
    }

    // AC-1, AC-4
    [Theory]
    [InlineData("con.md")]
    [InlineData("CON")]
    [InlineData("Nul.tar.gz")]
    [InlineData("com1.md")]
    [InlineData("LPT9.txt")]
    [InlineData("aux.")]
    [InlineData("CON .md")]
    [InlineData("con:x")]
    [InlineData("COM\u00B9.md")]
    [InlineData("notes/con.md")]
    [InlineData("notes\\PRN.md")]
    [InlineData("\\\\.\\COM1")]
    [InlineData("\\\\.\\pipe\\x")]
    [InlineData("\\\\?\\C:\\a.md")]
    [InlineData("//./COM1")]
    [InlineData("\\??\\C:\\a.md")]
    public void IsDevicePath_True(string path) => Assert.True(DeviceNames.IsDevicePath(path));

    // AC-4
    [Theory]
    [InlineData("a.md")]
    [InlineData("COM10.md")]
    [InlineData("COM0.md")]
    [InlineData("LPT.md")]
    [InlineData("console.md")]
    [InlineData("con-notes.md")]
    [InlineData("a.con")]
    [InlineData("notcon.md")]
    [InlineData("con/a.md")]
    [InlineData("C:\\a\\b.md")]
    [InlineData("/tmp/x.md")]
    [InlineData("")]
    public void IsDevicePath_False(string path) => Assert.False(DeviceNames.IsDevicePath(path));

    // AC-1: every reserved name in upper, lower and mixed case, bare and with one or two extensions.
    [Theory]
    [MemberData(nameof(Reserved))]
    public void IsDevicePath_EveryReservedName(string name) => Assert.True(DeviceNames.IsDevicePath(name));
}
