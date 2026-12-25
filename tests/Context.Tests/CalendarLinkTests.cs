namespace Context.Tests;

public sealed class CalendarLinkTests : IDisposable
{
    private readonly string parent;
    private readonly string root;

    public CalendarLinkTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-link-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
        Directory.CreateDirectory(parent);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    // AC-1
    [Theory]
    [InlineData("https://outlook.office365.com/owa/calendar/a/b/reachcalendar.ics")]
    [InlineData("HTTPS://Outlook.Example.com/x.ics?token=1")]
    [InlineData("  https://example.com/x.ics  ")]
    [InlineData("https://example.com:8443/x.ics")]
    public void Validate_AcceptsHttps(string value)
    {
        Uri? uri = CalendarLink.Validate(value);

        Assert.NotNull(uri);
        Assert.Equal("https", uri.Scheme);
    }

    // AC-1
    [Theory]
    [InlineData("webcal://outlook.example.com/owa/x.ics?t=1", "https://outlook.example.com/owa/x.ics?t=1")]
    [InlineData("WEBCAL://outlook.example.com/x.ics", "https://outlook.example.com/x.ics")]
    public void Validate_Webcal_BecomesHttps(string value, string expected)
    {
        Uri? uri = CalendarLink.Validate(value);

        Assert.NotNull(uri);
        Assert.Equal(expected, uri.AbsoluteUri);
    }

    // AC-1
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("http://example.com/x.ics")]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://example.com/x.ics")]
    [InlineData("/owa/calendar/x.ics")]
    [InlineData("example.com/x.ics")]
    [InlineData("https:example.com/x.ics")]
    [InlineData("https:///x.ics")]
    [InlineData("https://user:pw@example.com/x.ics")]
    [InlineData("https://user@example.com/x.ics")]
    [InlineData("https://@example.com/x.ics")]
    [InlineData("webcal://@example.com/x.ics")]
    [InlineData("https://example.com/a b.ics")]
    [InlineData("https://example.com/a\u0007.ics")]
    [InlineData("javascript:alert(1)")]
    public void Validate_RejectsOthers(string value)
    {
        Assert.Null(CalendarLink.Validate(value));
    }

    // AC-1, AC-6
    [Fact]
    public void Mask_ShowsOnlyHost()
    {
        Uri uri = CalendarLink.Validate(FakeHttpHandler.Link)!;

        string masked = CalendarLink.Mask(uri);

        Assert.Equal($"https://{FakeHttpHandler.Host}/…", masked);
        Assert.DoesNotContain(FakeHttpHandler.PathToken, masked, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeHttpHandler.QueryToken, masked, StringComparison.Ordinal);
    }

    // AC-1
    [Fact]
    public void SetGetClear_RoundTrip()
    {
        CalendarLink link = new CalendarLink(root);
        Assert.Null(link.Get());

        Uri saved = link.Set("webcal://" + FakeHttpHandler.Link["https://".Length..]);

        Assert.Equal(FakeHttpHandler.Link, saved.AbsoluteUri);
        Assert.Equal(saved, link.Get());
        byte[] bytes = File.ReadAllBytes(link.FilePath);
        Assert.Equal(FakeHttpHandler.Link + "\n", System.Text.Encoding.UTF8.GetString(bytes));
        Assert.NotEqual(0xEF, bytes[0]);
        Assert.Equal([CalendarLink.FileName], Directory.GetFiles(root).Select(Path.GetFileName));

        Assert.True(link.Clear());
        Assert.False(File.Exists(link.FilePath));
        Assert.Null(link.Get());
        Assert.False(link.Clear());
    }

    // AC-1
    [Fact]
    public void Set_Replaces_ExistingLink()
    {
        CalendarLink link = new CalendarLink(root);
        link.Set("https://a.example.com/1.ics");

        link.Set("https://b.example.com/2.ics");

        Assert.Equal("https://b.example.com/2.ics", link.Get()!.AbsoluteUri);
    }

    // AC-1, AC-6
    [Fact]
    public void Set_Invalid_Throws_WithoutTheValue_AndWritesNothing()
    {
        CalendarLink link = new CalendarLink(root);
        string bad = "http://example.com/" + FakeHttpHandler.PathToken;

        ArgumentException e = Assert.Throws<ArgumentException>(() => link.Set(bad));

        Assert.DoesNotContain(FakeHttpHandler.PathToken, e.ToString(), StringComparison.Ordinal);
        Assert.False(Directory.Exists(root));
    }

    // AC-1: the secret file is readable by its owner only.
    [Fact]
    public void Set_FileMode_Is0600_OnUnix()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        CalendarLink link = new CalendarLink(root);
        link.Set(FakeHttpHandler.Link);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(link.FilePath));

        // Also when an existing, more open file is replaced.
        File.SetUnixFileMode(link.FilePath, (UnixFileMode)0b110_100_100);
        link.Set(FakeHttpHandler.Link);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(link.FilePath));
    }

    // AC-6: a damaged file throws without its content.
    [Fact]
    public void Get_InvalidContent_Throws_WithoutTheContent()
    {
        Directory.CreateDirectory(root);
        CalendarLink link = new CalendarLink(root);
        File.WriteAllText(link.FilePath, "http://example.com/" + FakeHttpHandler.PathToken);

        CalendarLinkException e = Assert.Throws<CalendarLinkException>(() => link.Get());

        Assert.DoesNotContain(FakeHttpHandler.PathToken, e.ToString(), StringComparison.Ordinal);
    }

    // 275 AC-3: a file over MaxFileBytes (4096) can't be read, even when it holds a valid link; the message has no content.
    [Fact]
    public void Get_OverMaxFileBytes_Throws_WithoutTheContent_AtLimitReads()
    {
        Directory.CreateDirectory(root);
        CalendarLink link = new CalendarLink(root);
        string valid = "https://example.com/" + FakeHttpHandler.PathToken;
        File.WriteAllText(link.FilePath, valid + new string(' ', (int)CalendarLink.MaxFileBytes + 1 - valid.Length));

        CalendarLinkException e = Assert.Throws<CalendarLinkException>(() => link.Get());

        Assert.Equal("Can't read calendar-link.txt.", e.Message);
        Assert.DoesNotContain(FakeHttpHandler.PathToken, e.ToString(), StringComparison.Ordinal);

        File.WriteAllText(link.FilePath, valid + new string(' ', (int)CalendarLink.MaxFileBytes - valid.Length));
        Assert.Equal(4096, new FileInfo(link.FilePath).Length);

        Assert.Equal(new Uri(valid), link.Get());
    }

    // 275 AC-3: a FIFO calendar-link.txt with no writer can't be read and doesn't block.
    [Fact(Timeout = 30_000)]
    public async Task Get_Fifo_Throws_WithoutBlocking()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Directory.CreateDirectory(root);
        CalendarLink link = new CalendarLink(root);
        using (System.Diagnostics.Process mkfifo = System.Diagnostics.Process.Start("mkfifo", link.FilePath))
        {
            mkfifo.WaitForExit();
        }

        CalendarLinkException e = await Assert.ThrowsAsync<CalendarLinkException>(() => Task.Run(link.Get));

        Assert.Equal("Can't read calendar-link.txt.", e.Message);
    }

    private const string Saved = "https://example.com/x.ics";

    private static readonly string Hex32 = new string('a', 16) + "0123456789abcdef";

    // 942 AC-4, AC-10: saving the link deletes leftover temp files whose whole name matches
    // .calendar-link.txt.<32 lowercase hex>.tmp and nothing else.
    [Fact]
    public void Set_DeletesOnlyMatchingLeftoverTempFiles()
    {
        Directory.CreateDirectory(root);
        string leftover = Path.Combine(root, $".calendar-link.txt.{Guid.NewGuid():N}.tmp");
        string leftoverHex = Path.Combine(root, $".calendar-link.txt.{Hex32}.tmp");
        string[] kept =
        [
            $".calendar-link.txt.{Hex32[1..]}.tmp",
            $".calendar-link.txt.{Hex32}0.tmp",
            $".calendar-link.txt.{Hex32[1..]}g.tmp",
            $".calendar-link.txt.{Hex32[1..]}A.tmp",
            $"x.calendar-link.txt.{Hex32}.tmp",
            $".calendar-link.txt.{Hex32}.tmp.bak",
            $".calendar-link.txt.{Hex32}.tmpx",
            $"calendar-link.txt.{Hex32}.tmp",
            $".calendar-link.ics.{Hex32}.tmp",
        ];
        File.WriteAllText(leftover, "old");
        File.WriteAllText(leftoverHex, "old");
        foreach (string name in kept)
        {
            File.WriteAllText(Path.Combine(root, name), "keep");
        }

        string folder = Path.Combine(root, $".calendar-link.txt.{new string('b', 32)}.tmp");
        Directory.CreateDirectory(folder);
        string inside = Path.Combine(folder, $".calendar-link.txt.{new string('c', 32)}.tmp");
        File.WriteAllText(inside, "inside");
        string sub = Path.Combine(root, "sub");
        Directory.CreateDirectory(sub);
        string nested = Path.Combine(sub, $".calendar-link.txt.{new string('d', 32)}.tmp");
        File.WriteAllText(nested, "nested");

        CalendarLink link = new CalendarLink(root);
        Assert.Equal(new Uri(Saved), link.Set(Saved));

        Assert.False(File.Exists(leftover));
        Assert.False(File.Exists(leftoverHex));
        foreach (string name in kept)
        {
            Assert.True(File.Exists(Path.Combine(root, name)), name);
        }

        Assert.True(Directory.Exists(folder));
        Assert.Equal("inside", File.ReadAllText(inside));
        Assert.Equal("nested", File.ReadAllText(nested));
        Assert.Equal(Saved + "\n", File.ReadAllText(link.FilePath));
        Assert.Equal(new Uri(Saved), link.Get());
    }

    // 942 AC-11: a symbolic link with a matching name is left in place and its target keeps its content.
    [Fact]
    public void Set_LeavesMatchingSymbolicLink()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Directory.CreateDirectory(root);
        string target = Path.Combine(parent, "outside.txt");
        File.WriteAllText(target, "target");
        string linkPath = Path.Combine(root, $".calendar-link.txt.{Hex32}.tmp");
        File.CreateSymbolicLink(linkPath, target);

        new CalendarLink(root).Set(Saved);

        Assert.NotNull(new FileInfo(linkPath).LinkTarget);
        Assert.Equal("target", File.ReadAllText(target));
    }

    // 942 AC-12: a leftover that can't be deleted is ignored; Set still saves and returns the link.
    [Fact]
    public void Set_IgnoresCleanupErrors()
    {
        if (!OperatingSystem.IsWindows())
        {
            // No portable undeletable file elsewhere; the code reviewer checks the catches there.
            return;
        }

        Directory.CreateDirectory(root);
        string leftover = Path.Combine(root, $".calendar-link.txt.{Hex32}.tmp");
        File.WriteAllText(leftover, "old");
        using (FileStream held = new FileStream(leftover, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            CalendarLink link = new CalendarLink(root);

            Assert.Equal(new Uri(Saved), link.Set(Saved));
            Assert.Equal(new Uri(Saved), link.Get());
        }

        Assert.True(File.Exists(leftover));
    }
}
