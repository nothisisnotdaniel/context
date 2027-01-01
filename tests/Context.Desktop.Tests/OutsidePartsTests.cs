using System.Net;
using System.Text.RegularExpressions;

namespace Context.Tests;

// Job 1173 AC-2, AC-10: the gate to everything outside the app folder, and that Program.cs builds each real part only
// through it. The real parts' names are spelled in pieces, so this file doesn't name them.
public sealed class OutsidePartsTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    // Asks the gate for every part, with factories that count their calls by part.
    private static Dictionary<string, int> Ask(OutsideParts outside, FakeNotifier notifier, out object?[] parts)
    {
        Dictionary<string, int> calls = new Dictionary<string, int>(StringComparer.Ordinal);
        Func<T> Counted<T>(string part, T made)
        {
            calls[part] = 0;
            return () =>
            {
                calls[part]++;
                return made;
            };
        }

        string activation = Path.Combine(Path.GetTempPath(), "context-outside-" + Guid.NewGuid().ToString("N"));
        parts =
        [
            outside.KeyStore(Counted<IKeyStore>("keys", new FakeKeyStore())),
            outside.LicenceStore(Counted<ILicenceStore>("secret", new FakeLicenceStore())),
            outside.Outlook(Counted<IOutlookSource>("mail", new FakeOutlookSource())),
            outside.Notifier(Counted<INotifier>("notifier", notifier)),
            outside.UpdateSource(Counted<IUpdateSource>("updates", new FakeUpdateSource { Installed = true })),
            outside.ActivationFile(Counted("activation", new LicenceActivationFile(activation))),
            outside.OtherAppFolder(Counted<string?>("other app", "folder")),
            outside.ScreenCapture(Counted<IScreenCapture?>("capture", new FakeScreenCapture())),
            outside.Hotkey(Counted<IGlobalHotkey?>("hotkey", new FakeGlobalHotkey())),
        ];
        return calls;
    }

    [Fact]
    public void TestStart_CallsNoFactory_AndEveryPartIsOff()
    {
        FakeNotifier notifier = new FakeNotifier();
        Dictionary<string, int> calls = Ask(new OutsideParts(off: true), notifier, out object?[] parts);

        Assert.Equal(9, calls.Count);
        Assert.All(calls, c => Assert.Equal((c.Key, 0), (c.Key, c.Value)));
        Assert.IsType<UnsupportedKeyStore>(parts[0]);
        Assert.IsType<UnsupportedLicenceStore>(parts[1]);
        Assert.IsType<UnsupportedOutlookSource>(parts[2]);
        Assert.IsAssignableFrom<INotifier>(parts[3]).Show("made up", "made up");
        Assert.Empty(notifier.Shown);
        Assert.False(Assert.IsAssignableFrom<IUpdateSource>(parts[4]).IsInstalled);
        Assert.All(parts[5..], Assert.Null);
    }

    [Fact]
    public void NormalStart_CallsEachFactoryOnce()
    {
        Dictionary<string, int> calls = Ask(new OutsideParts(off: false), new FakeNotifier(), out object?[] parts);

        Assert.Equal(9, calls.Count);
        Assert.All(calls, c => Assert.Equal((c.Key, 1), (c.Key, c.Value)));
        Assert.All(parts, Assert.NotNull);
    }

    // Feedback 3: the calendar link's requests carry no cookie, sign-in or proxy sign-in in a test start; a normal start
    // downloads as before.
    [Fact]
    public void CalendarHandler_TestStart_CarriesNothingOfTheUser()
    {
        using SocketsHttpHandler off = new OutsideParts(off: true).CalendarHandler();
        using SocketsHttpHandler normal = new OutsideParts(off: false).CalendarHandler();
        using SocketsHttpHandler plain = new SocketsHttpHandler();

        Assert.Equal((false, false, null, null), (off.UseCookies, off.UseProxy, off.Credentials, off.DefaultProxyCredentials));
        Assert.Equal((false, null), (off.PreAuthenticate, off.SslOptions.ClientCertificates));
        Assert.Equal((plain.UseCookies, plain.UseProxy), (normal.UseCookies, normal.UseProxy));
        Assert.All(new[] { off, normal }, h => Assert.Equal((true, 5), (h.AllowAutoRedirect, h.MaxAutomaticRedirections)));
    }

    // Feedback 3: even with its link in the folder, the calendar request has no header that could name the user, and a
    // work item lookup, which needs a token, sends nothing at all.
    [Fact]
    public async Task Requests_OfATestStart_HaveNoSignIn()
    {
        string root = Path.Combine(Path.GetTempPath(), "context-outside-" + Guid.NewGuid().ToString("N"));
        try
        {
            List<string> headers = [];
            using FakeHttpHandler http = new FakeHttpHandler((request, _) =>
            {
                headers.AddRange(request.Headers.Select(h => h.Key));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
            });
            PrivateFile.CreateFolder(root);
            CalendarLink link = new CalendarLink(root);
            link.Set(FakeHttpHandler.Link);
            _ = new CalendarFeed(root, link, http, () => DateTime.UnixEpoch).Fetch();
            Assert.Equal(1, http.Requests);
            Assert.Empty(headers);

            using FakeHttpHandler lookups = FakeHttpHandler.Status(HttpStatusCode.OK);
            ILicenceStore token = new OutsideParts(off: true).LicenceStore(() => throw new InvalidOperationException());
            _ = await new DevOpsLookup(lookups, token, () => DateTime.UnixEpoch, TimeSpan.FromSeconds(5))
                .LookupAsync(new Uri("https://dev.azure.com/org/proj"), 1, CancellationToken.None).WaitAsync(Wait);
            Assert.Equal(0, lookups.Requests);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // Each real part is built in exactly one place, inside a factory the gate gets.
    [Theory]
    [InlineData("KeyStore", "Windows" + "KeyStore")]
    [InlineData("KeyStore", "Mac" + "KeyStore")]
    [InlineData("LicenceStore", "Windows" + "LicenceStore")]
    [InlineData("LicenceStore", "Mac" + "LicenceStore")]
    [InlineData("Outlook", "Outlook" + "ComSource")]
    [InlineData("ScreenCapture", "Mac" + "ScreenCapture")]
    [InlineData("Hotkey", "Mac" + "GlobalHotkey")]
    [InlineData("Notifier", "System" + "Notifier")]
    [InlineData("UpdateSource", "Velopack" + "UpdateSource")]
    [InlineData("ActivationFile", "LicenceActivationFile")]
    [InlineData("OtherAppFolder", null)]
    public void Program_BuildsEachRealPartOnlyThroughTheGate(string method, string? part)
    {
        string program = Program();
        string call = "outside." + method + "(";
        int start = program.IndexOf(call, StringComparison.Ordinal);
        Assert.True(start >= 0, "Program.cs doesn't ask the gate for " + method);
        Assert.Equal(start, program.LastIndexOf(call, StringComparison.Ordinal));
        string factory = Argument(program, start + call.Length);
        Assert.StartsWith("() =>", factory.TrimStart(), StringComparison.Ordinal);

        string built = part is null ? "\"Verdict\"" : "new " + part + "(";
        Assert.Contains(built, factory, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(program, Regex.Escape(built)));
    }

    // AC-2, AC-3, AC-10: the normal folder is named once, for the decision; the other graphs, the update hooks and
    // Photino's notifications are off in a test start.
    [Fact]
    public void Program_KeepsATestStartInItsFolder()
    {
        string program = Program();

        Assert.Single(Regex.Matches(program, @"NoteStore\.DefaultFolder\(\)"));
        Assert.Contains("new GraphRegistry(appFolder) { OnlyDefault = home.IsTest };", program, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Matches(program, @"GraphStart\.Title\((?:[^()]|\([^()]*\))*, home\.IsTest\)").Count);
        Assert.Matches(
            @"\n        if \(home\.IsTest\)\n        \{\n            app\.MainWindow\.SetNotificationsEnabled\(false\);\n"
                + @"            if \(OperatingSystem\.IsWindows\(\)\)\n            \{\n"
                + @"                app\.MainWindow\.SetTemporaryFilesPath\(Path\.Combine\(appFolder, ""\.webview""\)\);\n",
            program);
        Assert.Contains("using SocketsHttpHandler http = outside.CalendarHandler();", program, StringComparison.Ordinal);
        Assert.DoesNotContain("new SocketsHttpHandler", program, StringComparison.Ordinal);
    }

    private static string Program() =>
        File.ReadAllText(Path.Combine(RepoFiles.Root(), "src/Context.Desktop/Program.cs")).ReplaceLineEndings("\n");

    // The text from index up to the bracket that closes the call.
    private static string Argument(string text, int index)
    {
        int open = 1;
        int end = index;
        for (; open > 0; end++)
        {
            open += text[end] == '(' ? 1 : text[end] == ')' ? -1 : 0;
        }

        return text[index..(end - 1)];
    }
}
