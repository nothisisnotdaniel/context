using System.Text.Json;
using System.Text.RegularExpressions;

namespace Context.Tests;

// Source and file scans of Context.Desktop: raw markup, risky elements, the page's CSP and the guarded write path.
public sealed class DesktopSourceTests
{
    private const string Csp =
        "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' blob: data:; font-src 'self'; "
        + "connect-src 'self'; frame-src 'self'; base-uri 'none'; form-action 'none'";

    // 263 AC-7: the Mermaid renderer frame's own CSP: no network, its one script from its own folder, and the inline
    // <style> that Mermaid's SVG needs.
    private const string FrameCsp =
        "default-src 'none'; script-src 'self'; style-src 'unsafe-inline'; img-src data:; base-uri 'none'; form-action 'none'";

    // The Core calls that change data (AC-8). CalendarLink's real names are Set/Clear; Save/Delete are listed too.
    // 134: NoteStore.Rename and NoteStore.Delete. 136: sealing (SealedNote.Seal, AddRecipient), NoteStore.DeleteSensitive
    // and the key store's two changing calls; RecoveryFile.Create is caught by Create. 140: Inbox.Capture.
    // 152: NoteStore.CreateChild and NoteStore.Move. 164: DailyNote.Ensure. 165: NoteStore.CreateWithText.
    // 172: Briefing.Ensure (caught by Ensure). 174: NoteHistory.Keep and RemoveHistory, and DesktopActions.RestoreVersion,
    // which components reach only through the injected Actions (only Actions.RestoreVersion( itself is let through).
    // 177: NoteAttachments.Add (caught by Add), MoveWithNote and RemoveUnlinked. 178: TodoStore.MarkNotified.
    // 179: InboxTriage.Snooze; InboxTriage.Remove is checked on its own (Sources_CallInboxTriageWritesOnlyInDesktopActions),
    // since components remove from their own lists. 201: NoteTodos.Complete (matched by Complete). 217: SettingsStore.SaveOutlook.
    // 286: SettingsStore.SaveMailDigest. 287: TodoStore.Tie. 657: TodoStore.SetActive, TodoStore.SetPriority.
    // 1089: TodoStore.SetTextAndDue.
    // 662: LogseqImport.ImportGraph. 691: NoteAttachments.DeleteUnused. 1004: SettingsStore.SaveFlaggedMail
    // (FlaggedMailIds.Save is matched by Save). 1005: SettingsStore.SaveOnThisDayBanner and
    // MarkOnThisDayShown (components reach the first only as Actions.SaveOnThisDayBanner(, which is let through).
    // 1062: SettingsStore.MarkChangelogSeen (ChangelogNotes.Ensure is matched by Ensure).
    // 1070: MeetingHeadings.ChangeHeadings. 1079: GraphBackup.WriteBackup, SettingsStore.SaveBackupFolder and
    // SaveBackupTime. 1085: NoteHistory.ProtectVersion and UnprotectVersion (components reach DesktopActions' own two
    // only as Actions.ProtectVersion( and Actions.UnprotectVersion(, which are let through).
    // 1077: TodoStore.Reopen, NoteTodos.Reopen and DoneLog.RemoveLastLine.
    // 1088: GraphRestore.RestoreBackup, SettingsStore.RemoveFolderPaths and PrivateFile.CloseFolder.
    // 1092: NoteHistory.ThinByAge and SettingsStore.SaveThinByAge. 1125: DecisionAnswer.Decide and AddOption, the text
    // edits of DesktopActions.DecideQuestion and AddQuestionOption. 1136: VerdictIntake.SendToVerdict (VerdictSent.Save is
    // matched by Save). 1138: VerdictEdit.ReplaceDecision and AppendDecision, the text edits of
    // DesktopActions.PrepareVerdictDecision (VerdictTaken.Save is matched by Save). 1182: HabitStore.AddHabit,
    // RenameHabit, RemoveHabit and SetTick (components reach DesktopActions' own first three only as Actions.AddHabit(,
    // Actions.RenameHabit( and Actions.RemoveHabit(, which are let through).
    private static readonly Regex Writes = new(
        @"(?:(?<!\bActions)|(?!\.\s*(?:RestoreVersion|ProtectVersion|UnprotectVersion|SaveOnThisDayBanner|AddHabit|RenameHabit|RemoveHabit)\s*\())\.\s*(Create|Save|SaveIfUnchanged|Add|Complete|Set|Clear|Delete|Rename|ClearCache"
        + @"|Seal|AddRecipient|DeleteSensitive|CreateMachineKey|StoreRecoveryPublicKey|Capture|CreateChild|Move|Ensure|CreateWithText"
        + @"|CloseDay|RefreshStandup|MoveTodos|MoveDue|SaveSavedSearches|Keep|RemoveHistory|RestoreVersion|MoveWithNote|RemoveUnlinked|DeleteUnused|MarkNotified|Tie|SetActive|SetPriority|SetTextAndDue|Snooze|SaveOutlook|SaveMailDigest|SaveFlaggedMail|SaveScreenshotFolder|RemoveScreenshotFolder|ImportGraph|SaveOnThisDayBanner|MarkOnThisDayShown|MarkChangelogSeen|ChangeHeadings|WriteBackup|SaveBackupFolder|SaveBackupTime|Reopen|RemoveLastLine|ProtectVersion|UnprotectVersion|RestoreBackup|RemoveFolderPaths|CloseFolder|ThinByAge|SaveThinByAge|Decide|AddOption|SendToVerdict|ReplaceDecision|AppendDecision|AddHabit|RenameHabit|RemoveHabit|SetTick)\s*\(",
        RegexOptions.CultureInvariant);

    // 136: the real key stores and the real file dialog, spelled in pieces: no test file may hold their names (see
    // Tests_NeverReferenceTheRealKeyStoresOrFileDialog).
    private const string RealWindowsStore = "Windows" + "KeyStore";
    private const string RealMacStore = "Mac" + "KeyStore";
    private const string RealFileDialog = "Photino" + "FileDialog";
    private const string RealWindowsStoreFile = "src/Context.Desktop/" + RealWindowsStore + ".cs";
    private const string RealMacStoreFile = "src/Context.Desktop/" + RealMacStore + ".cs";

    // 367: the real licence stores (Keychain, Credential Manager), spelled in pieces: no test file may hold their names.
    private const string RealMacProStore = "Mac" + "LicenceStore";
    private const string RealWindowsProStore = "Windows" + "LicenceStore";
    private const string RealMacProStoreFile = "src/Context.Desktop/" + RealMacProStore + ".cs";
    private const string RealWindowsProStoreFile = "src/Context.Desktop/" + RealWindowsProStore + ".cs";

    // 260: the real area picker (runs screencapture) and the real hotkey (Carbon), spelled in pieces: no test file may
    // hold their names.
    private const string RealScreenCapture = "Mac" + "ScreenCapture";
    private const string RealHotkey = "Mac" + "GlobalHotkey";
    private const string RealScreenCaptureFile = "src/Context.Desktop/" + RealScreenCapture + ".cs";
    private const string RealHotkeyFile = "src/Context.Desktop/" + RealHotkey + ".cs";

    // 663: the real running icons (the Dock through the Objective-C runtime, and the window icon file), spelled in
    // pieces: no test file may hold their names.
    private const string RealDockIcon = "Mac" + "DockIcon";
    private const string RealWindowIcon = "Window" + "AppIcon";
    private const string RealDockIconFile = "src/Context.Desktop/" + RealDockIcon + ".cs";

    // 836: the window frame's read-only native calls (Windows and macOS), for the window's minimum size.
    private const string WindowFrameFile = "src/Context.Desktop/WindowFrame.cs";
    private const string RealWindowIconFile = "src/Context.Desktop/" + RealWindowIcon + ".cs";

    // 518: the real front windows (Win32 and Photino), spelled in pieces: no test file may hold their names.
    private const string RealWindowsFront = "Windows" + "FrontWindow";
    private const string RealPhotinoFront = "Photino" + "FrontWindow";
    private const string RealWindowsFrontFile = "src/Context.Desktop/" + RealWindowsFront + ".cs";
    private const string RealPhotinoFrontFile = "src/Context.Desktop/" + RealPhotinoFront + ".cs";

    private const string CommandBarFolder = "src/Context.Desktop/wwwroot/commandbar/";

    // 136: SealedNote.cs makes P-256 keys in memory with .NET's ECDiffieHellman.Create; that writes no data.
    private const string SealedNoteFile = "src/Context.Desktop/SealedNote.cs";
    private const string KeyFactory = "ECDiffieHellman.Create(";

    private static readonly string[] RawMarkup = ["MarkupString", "AddMarkupContent", "@(("];

    private static readonly string[] RazorForbidden = ["style=", "<a ", "<form", "<script"];

    // The only Desktop file allowed to call the writing methods.
    private const string ActionsFile = "src/Context.Desktop/DesktopActions.cs";
    private const string JournalFile = "src/Context.Desktop/JournalDirectory.cs";
    private const string RegularFileFile = "src/Context.Core/RegularFile.cs";

    // 094: the only Desktop file that may use JavaScript interop (IJSRuntime, [JSInvokable]).
    private const string InteropFile = "src/Context.Desktop/EditorInterop.cs";

    // 094: DotNetObjectReference.Create only wraps EditorInterop for the page's callbacks; it writes no data.
    private const string InteropReference = "DotNetObjectReference.Create(";

    // 094: DOM and code-eval APIs the editor's own sources must not use.
    private static readonly string[] EditorForbidden =
        ["innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "eval(", "new Function"];

    // The .cs files that may name DesktopActions (besides DesktopActions.cs itself).
    private const string ProgramFile = "src/Context.Desktop/Program.cs";
    private const string StoreNamesFile = "src/Context.Core/ILicenceStore.cs";

    // 138: where the calendar link may be named, and the page that sets it.
    private const string StateFile = "src/Context.Desktop/DesktopState.cs";
    private const string SettingsFile = "src/Context.Desktop/SettingsPanel.razor";

    // The link's type as a whole word: CalendarLinkView, SetCalendarLink and CalendarLinkSetting don't count.
    private static readonly Regex LinkType = new(@"\bCalendarLink\b", RegexOptions.CultureInvariant);

    // A read of the link's text: the link's Get(), or the members of Uri that hold the path or the query.
    private static readonly Regex LinkText = new(
        @"\.\s*(Get\s*\(\s*\)|(AbsoluteUri|OriginalString|PathAndQuery|Query)\b)", RegexOptions.CultureInvariant);

    private static readonly Regex LinkRun = new(@"\bCalendarLinkView\s*\.\s*Run\b", RegexOptions.CultureInvariant);

    // A Core type that holds or reads the link, unlike the masked view, its kind and the feed's status.
    private static readonly Regex LinkCoreType = new(
        @"\b(CalendarLink|CalendarLinkException|CalendarFeed)\b", RegexOptions.CultureInvariant);

    private static readonly Regex Storage = new(
        @"\b(localStorage|sessionStorage|indexedDB|NavigationManager|NavigateTo)\b|\bdocument\s*\.\s*cookie\b",
        RegexOptions.CultureInvariant);

    private static readonly Regex Logging = new(
        @"\bILogger\b|\b(Console|Debug|Trace)\s*\.", RegexOptions.CultureInvariant);

    // Spelled in pieces: no test file may hold the real source's name (see Tests_NeverReferenceTheRealUpdateSource).
    private const string RealUpdateSource = "Velopack" + "UpdateSource";
    private const string RealUpdateSourceFile = "src/Context.Desktop/" + RealUpdateSource + ".cs";

    // 134: spelled in pieces too: no test file may hold the real launcher's name.
    // 217: the real Outlook COM source, spelled in pieces: no test file may hold its name.
    private const string RealOutlook = "Outlook" + "ComSource";
    private const string RealOutlookFile = "src/Context.Desktop/" + RealOutlook + ".cs";

    // 334: the Windows session end watcher (user32), spelled in pieces: no test may construct it or call into it.
    private const string RealSessionWatcher = "SessionEnd" + "Watcher";
    private const string RealSessionWatcherFile = "src/Context.Desktop/" + RealSessionWatcher + ".cs";

    private const string RealLauncher = "Shell" + "NoteLauncher";
    private const string RealLauncherFile = "src/Context.Desktop/" + RealLauncher + ".cs";

    // Job 354: the real URL launcher, named the same way so no test names it.
    private const string RealUrlLauncher = "Shell" + "UrlLauncher";
    private const string RealUrlLauncherFile = "src/Context.Desktop/" + RealUrlLauncher + ".cs";

    // #339: the real PDF renderers (a hidden web view), spelled in pieces: no test file may hold their names.
    private const string RealMacPdf = "Mac" + "PdfRenderer";
    private const string RealWindowsPdf = "Windows" + "PdfRenderer";
    private const string RealMacPdfFile = "src/Context.Desktop/" + RealMacPdf + ".cs";
    private const string RealWindowsPdfFile = "src/Context.Desktop/" + RealWindowsPdf + ".cs";

    // 178: the real notifier, spelled in pieces too: no test file may hold its name (it would run osascript or PowerShell).
    private const string RealNotifier = "System" + "Notifier";
    private const string NotifierFolder = "src/Context.Desktop/";
    private const string RealNotifierFile = NotifierFolder + RealNotifier + ".cs";

    // 237: the crash log prunes its own old logs in <root>/.logs with File.Delete; it writes through no other method.
    private const string CrashLogFile = "src/Context.Desktop/CrashLog.cs";
    private const string CrashLogDelete = "File.Delete(";

    // 139: System.IO's file system classes as whole words (RecoveryFile. is none).
    private static readonly Regex FileSystemClass = new(@"\b(File|Directory|Path)\.", RegexOptions.CultureInvariant);

    // 1066: asks libc whether the app's folder is writable.
    private const string MacAppBundleFile = "src/Context.Desktop/MacAppBundle.cs";

    // 1066: AppKit's quit notification, which starts the updater, and the time limit on a quit.
    private const string MacAppQuitFile = "src/Context.Desktop/MacAppQuit.cs";

    private static readonly string[] UpdateFiles =
    [
        "src/Context.Desktop/IUpdateSource.cs", "src/Context.Desktop/StartupUpdate.cs", RealUpdateSourceFile,
        "src/Context.Desktop/UpdateOutcome.cs", "src/Context.Desktop/UpdateStatus.cs", MacAppBundleFile,
        MacAppQuitFile, "src/Context.Desktop/RunningCopies.cs",
    ];

    private static readonly string[] ActionsUsers = ["src/Context.Desktop/Program.cs", "src/Context.Desktop/StateComponent.cs"];

    private static readonly string[] Lifecycle =
        ["OnInitialized", "OnParametersSet", "OnAfterRender", "SetParametersAsync", "BuildRenderTree"];

    private static readonly Regex ActionsName = new(@"\bDesktopActions\b", RegexOptions.CultureInvariant);

    private static readonly Regex ActionsCall = new(@"\bActions\s*\.", RegexOptions.CultureInvariant);

    // A tag with its attributes; quoted values may hold '>' (as in "() => Ask(n)").
    private static readonly Regex Tag = new(
        @"<([A-Za-z][\w.-]*)((?:[^>""']|""[^""]*""|'[^']*')*)>", RegexOptions.CultureInvariant);

    // An event binding: @on<event>= on an element, or an On<Event>= event-callback parameter on a component.
    private static readonly Regex EventBinding = new(
        @"(?:@on[a-z]+|\bOn[A-Z]\w*)\s*=\s*""([^""]*)""", RegexOptions.CultureInvariant);

    // A plain HTML event attribute: on<event>= not preceded by '@' (checked on HTML elements only).
    private static readonly Regex PlainEvent = new(
        @"(?<![@\w.:-])on[a-z]+\s*=", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex ButtonType = new(@"(?<![\w-])type\s*=\s*""button""", RegexOptions.CultureInvariant);

    // A method header in a @code block: a name, a parameter list, then a body or an arrow.
    private static readonly Regex MethodHeader = new(@"\b([A-Za-z_]\w*)\s*\(([^()]*)\)\s*(\{|=>)", RegexOptions.CultureInvariant);

    private static readonly string[] Keywords =
        ["if", "for", "foreach", "while", "switch", "using", "lock", "catch", "return", "when", "nameof", "fixed"];

    // 970 AC-4: the editor doc has the old escape cleanup's section, which names the bundle function, says what goes
    // and why some escapes stay.
    [Fact]
    public void Docs_DescribeTheOldEscapeCleanup()
    {
        string doc = File.ReadAllText(Path.Combine(RepoFiles.Root(), "docs", "desktop-editor.md")).ReplaceLineEndings("\n");
        int at = doc.IndexOf("\n## Old escape cleanup\n", StringComparison.Ordinal);
        Assert.True(at >= 0, "docs/desktop-editor.md has no ## Old escape cleanup section");
        int end = doc.IndexOf("\n## ", at + 1, StringComparison.Ordinal);
        string section = end < 0 ? doc[at..] : doc[at..end];
        Assert.Contains("`oldEscapeCleanupJson(markdown)`", section, StringComparison.Ordinal);
        Assert.Contains("removes the escapes the note doesn't need", section, StringComparison.Ordinal);
        Assert.Contains("some escapes stay because removing them would change it", section, StringComparison.Ordinal);
    }

    // AC-10: no raw markup anywhere in the Desktop sources.
    [Fact]
    public void Sources_UseNoRawMarkup()
    {
        string root = RepoFiles.Root();
        List<string> files = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor");
        Assert.Contains("src/Context.Desktop/Main.razor", files);

        List<string> found = [];
        foreach (string file in files)
        {
            string text = File.ReadAllText(Path.Combine(root, file));
            found.AddRange(RawMarkup.Where(m => text.Contains(m, StringComparison.Ordinal)).Select(m => $"{file}: {m}"));
        }

        Assert.True(found.Count == 0, "Raw markup in Context.Desktop: " + string.Join(", ", found));
    }

    // 834 AC-5: the desktop app ignores CONTEXT_HOME: no desktop file names the variable, the command line's switch
    // that turns modes off or its property, and NoteStore (the desktop's app folder) reads no environment variable.
    [Fact]
    public void Sources_IgnoreContextHome()
    {
        string root = RepoFiles.Root();
        List<string> files = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor", ".csproj", ".html", ".js");
        Assert.Contains("src/Context.Desktop/Program.cs", files);

        string[] names = ["CONTEXT_HOME", "SkipModes", "HomeVariable"];
        List<string> found = [];
        foreach (string file in files)
        {
            string text = File.ReadAllText(Path.Combine(root, file));
            found.AddRange(names.Where(n => text.Contains(n, StringComparison.Ordinal)).Select(n => $"{file}: {n}"));
        }

        Assert.True(found.Count == 0, "CONTEXT_HOME in Context.Desktop: " + string.Join(", ", found));
        string noteStore = File.ReadAllText(Path.Combine(root, "src", "Context.Core", "NoteStore.cs"));
        Assert.DoesNotContain("GetEnvironmentVariable", noteStore, StringComparison.Ordinal);
    }

    // AC-10: no inline styles, links, forms or scripts in the components.
    [Fact]
    public void Razor_HasNoRiskyElements()
    {
        string root = RepoFiles.Root();
        List<string> files = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".razor");
        Assert.True(files.Count >= 7, "Expected the seven components, found " + files.Count);

        List<string> found = [];
        foreach (string file in files)
        {
            string text = File.ReadAllText(Path.Combine(root, file));
            found.AddRange(RazorForbidden
                .Where(m => text.Contains(m, StringComparison.OrdinalIgnoreCase))
                .Select(m => $"{file}: {m}"));
        }

        Assert.True(found.Count == 0, "Forbidden markup in .razor files: " + string.Join(", ", found));
    }

    // AC-6 / 094 AC-12: exactly the CSP meta tag, six external scripts (journal.js, keys.js (job 948), pagemenu.js
    // (job 1130), the editor bundle, titlebar.js and blazor.webview.js, in that order), no inline script or style.
    [Fact]
    public void IndexHtml_HasCspAndNoInlineCode()
    {
        string html = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "index.html"));

        MatchCollection metas = Regex.Matches(
            html, "<meta\\s+http-equiv=\"Content-Security-Policy\"\\s+content=\"([^\"]*)\"\\s*/?>",
            RegexOptions.IgnoreCase);
        Match meta = Assert.Single(metas);
        Assert.Equal(Csp, meta.Groups[1].Value);
        Assert.Single(Regex.Matches(html, "Content-Security-Policy", RegexOptions.IgnoreCase));

        MatchCollection scripts = Regex.Matches(html, "<script\\b([^>]*)>(.*?)</script>", RegexOptions.IgnoreCase
            | RegexOptions.Singleline);
        Assert.Equal(
            [" src=\"journal.js\"", " src=\"keys.js\"", " src=\"pagemenu.js\"", " src=\"editor/editor.js\"", " src=\"titlebar/titlebar.js\"", " src=\"_framework/blazor.webview.js\""],
            scripts.Select(m => m.Groups[1].Value).ToArray());
        Assert.All(scripts, m => Assert.Equal(string.Empty, m.Groups[2].Value));
        Assert.Equal(6, Regex.Matches(html, "<script", RegexOptions.IgnoreCase).Count);
        Assert.Equal(
            ["_content/Verdict.DecisionUi/decision.css", "app.css", "editor/editor.css"],
            Regex.Matches(html, "<link\\s+href=\"([^\"]*)\"\\s+rel=\"stylesheet\"").Select(m => m.Groups[1].Value).ToArray());
        Assert.Equal(3, Regex.Matches(html, "<link", RegexOptions.IgnoreCase).Count);

        Assert.DoesNotContain("<style", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("style=", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch("\\son[a-z]+\\s*=", html);
        Assert.DoesNotContain("http:", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https:", html, StringComparison.OrdinalIgnoreCase);
    }

    private const string WrappedTitles = ".decision-screen .decision-title.truncate,.decision-screen .option-name.truncate";

    // 1125 AC-7: the build serves the decision screen's stylesheet from the restored package, and no source of the app
    // holds a copy of it or of the screen's markup: app.css only sets tokens and five small corrections.
    [Fact]
    public void DecisionScreen_ServedFromPackage_NotCopied()
    {
        string root = RepoFiles.Root();
        string css = File.ReadAllText(DecisionCss());
        Assert.Contains(".option-card", css, StringComparison.Ordinal);

        List<string> files = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".razor", ".css", ".cs", ".html", ".js");
        Assert.DoesNotContain(files, f => f.EndsWith("/decision.css", StringComparison.OrdinalIgnoreCase));
        Assert.All(
            files.Where(f => f.EndsWith(".razor", StringComparison.Ordinal)),
            f => Assert.DoesNotMatch("option-card|option-radio|suggest-form|verdict-box|pro-con-", Read(root, f)));
        Assert.Contains("<DecisionScreen ", Read(root, "src/Context.Desktop/DecisionPanel.razor"), StringComparison.Ordinal);
        Assert.Equal(
            [
                ".decision-screen", ".decision-screen h2", ".decision-screen .input,.decision-screen .textarea",
                ".decision-screen .option-card", WrappedTitles, ".decision-screen .option-title-group",
            ],
            CssRules(Read(root, "src/Context.Desktop/wwwroot/app.css"))
                .Where(r => r.Selector.Contains(".decision-screen", StringComparison.Ordinal))
                .Select(r => Regex.Replace(r.Selector.Trim(), ",\\s+", ",")));
    }

    // 1125 AC-1: the package cuts the question and the option titles to one line; app.css wraps both, so that they can be
    // read whole. The selector has more classes than the package's rule, which must still be the one it overrides.
    [Fact]
    public void DecisionScreen_QuestionAndOptionTitlesWrap()
    {
        Assert.Contains(
            CssRules(File.ReadAllText(DecisionCss())),
            r => r.Selector.Trim() == ".decision-screen .truncate" && r.Body.Contains("nowrap", StringComparison.Ordinal));

        string body = Assert.Single(
            CssRules(Read(RepoFiles.Root(), "src/Context.Desktop/wwwroot/app.css")),
            r => Regex.Replace(r.Selector.Trim(), ",\\s+", ",") == WrappedTitles).Body;
        Assert.Matches(@"white-space:\s*normal;", body);
        Assert.Matches(@"overflow:\s*visible;", body);
        Assert.Matches(@"overflow-wrap:\s*anywhere;", body);
        string group = Assert.Single(
            CssRules(Read(RepoFiles.Root(), "src/Context.Desktop/wwwroot/app.css")),
            r => r.Selector.Trim() == ".decision-screen .option-title-group").Body;
        Assert.Matches(@"align-items:\s*flex-start;", group);
    }

    // 1156 AC-4, AC-12, AC-13: in a narrow pane Settings, Search and Triage move their groups below each other instead of
    // scrolling sideways, only the board's columns do that, and no rule makes the pane a containing block (container-type),
    // which would keep a confirmation inside it. The widths were measured in a web view (the job's build.md).
    [Theory]
    [InlineData(".settings-panel .theme-row", @"flex-wrap:\s*wrap;")]
    [InlineData(".settings-panel .theme-row-buttons", @"flex-wrap:\s*wrap;")]
    [InlineData(".settings-panel .theme-row .theme-name", @"flex:\s*1 1 160px;")]
    [InlineData(".settings-panel .theme-row .theme-rename-field", @"min-width:\s*0;")]
    [InlineData(".settings-panel .theme-name-field", @"max-width:\s*100%;")]
    [InlineData(".settings-panel .theme-card-colours", @"minmax\(min\(200px, 100%\), 1fr\)")]
    [InlineData(".settings-panel .theme-editor-buttons", @"flex-wrap:\s*wrap;")]
    [InlineData(".graph-row .graph-name", @"overflow-wrap:\s*anywhere;")]
    [InlineData(".search-panel .search-dates", @"flex-wrap:\s*wrap;")]
    [InlineData(".triage-item", @"flex-wrap:\s*wrap;")]
    [InlineData(".triage-form", @"flex-wrap:\s*wrap;")]
    [InlineData(".triage-form input", @"flex:\s*1 1 120px;")]
    [InlineData(".board-columns", @"overflow-x:\s*auto;")]
    [InlineData(".board-column", @"min-width:\s*180px;")]
    public void NarrowPane_Rules(string selector, string rule)
    {
        List<(string Selector, string Body)> rules = CssRules(Read(RepoFiles.Root(), "src/Context.Desktop/wwwroot/app.css")).ToList();

        Assert.Contains(rules, r => r.Selector.Split(',').Select(s => s.Trim()).Contains(selector) && Regex.IsMatch(r.Body, rule));
        Assert.DoesNotContain(rules, r => Regex.IsMatch(r.Body, @"(^|[;\s])container(-type)?:"));
    }

    // 1125 AC-17: every colour token of the package's stylesheet, and the shadows made of one, is set on the screen from
    // Context's theme variables only, so the screen follows the theme and never the system's mode on its own.
    [Fact]
    public void DecisionScreen_EveryColourTokenSetFromTheTheme()
    {
        string css = File.ReadAllText(DecisionCss());
        Dictionary<string, string> tokens = [];
        foreach (Match m in Regex.Matches(css, @"(--[a-z0-9-]+)\s*:\s*([^;]+);"))
        {
            tokens.TryAdd(m.Groups[1].Value, m.Groups[2].Value);
        }

        List<string> colours = [.. tokens
            .Where(t => Regex.IsMatch(t.Value, @"#[0-9a-fA-F]{3,8}\b|rgb|hsl|color|var\(--shadow-color\)"))
            .Select(t => t.Key)];
        Assert.True(colours.Count > 20, "The package's tokens were not found.");
        string app = Read(RepoFiles.Root(), "src/Context.Desktop/wwwroot/app.css");
        Dictionary<string, string> set = Variables(Assert.Single(CssRules(app), r => r.Selector.Trim() == ".decision-screen").Body);
        HashSet<string> theme = [.. Variables(ThemeBlock(app, ":root {")).Keys];

        Assert.Empty(colours.Except(set.Keys));
        Assert.All(set.Values, v => Assert.DoesNotMatch("#[0-9a-fA-F]|rgb\\(|hsl", v));
        Assert.All(
            set.Values.SelectMany(v => Regex.Matches(v, @"var\((--[a-z0-9-]+)\)").Select(m => m.Groups[1].Value)).Distinct(),
            used => Assert.True(theme.Contains(used) || used == "--shadow-color", used + " is no theme variable."));
    }

    // The package's decision.css as the desktop app's build output serves it (_content/Verdict.DecisionUi/decision.css),
    // read from the static web assets manifest next to the app, for this test run's configuration.
    private static string DecisionCss()
    {
        string configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        string manifest = Path.Combine(
            RepoFiles.Root(), "src", "Context.Desktop", "bin", configuration, "net10.0", "Context.Desktop.staticwebassets.runtime.json");
        Assert.True(File.Exists(manifest), manifest + " is missing.");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifest));
        JsonElement asset = document.RootElement.GetProperty("Root").GetProperty("Children").GetProperty("_content")
            .GetProperty("Children").GetProperty("Verdict.DecisionUi").GetProperty("Children").GetProperty("decision.css").GetProperty("Asset");
        string folder = document.RootElement.GetProperty("ContentRoots")[asset.GetProperty("ContentRootIndex").GetInt32()].GetString()!;
        string file = Path.Combine(folder, asset.GetProperty("SubPath").GetString()!);
        Assert.True(File.Exists(file), file + " is missing.");
        Assert.DoesNotContain(RepoFiles.Root(), file, StringComparison.Ordinal);
        return file;
    }

    // 263 AC-7: frame.html has exactly its CSP, one external script (mermaid-frame.js) and no inline code or URLs.
    [Fact]
    public void FrameHtml_HasCspAndOneScript()
    {
        string html = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "mermaid", "frame.html"));

        MatchCollection metas = Regex.Matches(
            html, "<meta\\s+http-equiv=\"Content-Security-Policy\"\\s+content=\"([^\"]*)\"\\s*/?>",
            RegexOptions.IgnoreCase);
        Match meta = Assert.Single(metas);
        Assert.Equal(FrameCsp, meta.Groups[1].Value);
        Assert.Single(Regex.Matches(html, "Content-Security-Policy", RegexOptions.IgnoreCase));

        MatchCollection scripts = Regex.Matches(html, "<script\\b([^>]*)>(.*?)</script>", RegexOptions.IgnoreCase
            | RegexOptions.Singleline);
        Match script = Assert.Single(scripts);
        Assert.Equal(" src=\"mermaid-frame.js\"", script.Groups[1].Value);
        Assert.Equal(string.Empty, script.Groups[2].Value);
        Assert.Single(Regex.Matches(html, "<script", RegexOptions.IgnoreCase));

        Assert.DoesNotContain("<style", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("style=", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<link", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch("\\son[a-z]+\\s*=", html);
        Assert.DoesNotContain("http:", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https:", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("//", html, StringComparison.Ordinal);
    }

    // 263 AC-8: nothing grants the renderer frame the page's origin, and the editor sets no sandbox but "allow-scripts".
    [Fact]
    public void Sources_NeverAllowSameOrigin_AndSandboxOnlyAllowsScripts()
    {
        string root = RepoFiles.Root();
        string desktop = Path.Combine(root, RepoFiles.DesktopFolder);
        string editor = Path.Combine(desktop, "editor", "src");
        List<string> files = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor");
        files.AddRange(Directory.EnumerateFiles(editor, "*", SearchOption.AllDirectories).Select(f => RepoFiles.Relative(root, f)));
        files.AddRange(Directory.EnumerateFiles(Path.Combine(desktop, "wwwroot"), "*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f) is ".js" or ".html" or ".css")
            .Select(f => RepoFiles.Relative(root, f)));
        Assert.Contains(RepoFiles.DesktopFolder + "/wwwroot/mermaid/frame.html", files);
        Assert.Contains(RepoFiles.DesktopFolder + "/wwwroot/mermaid/mermaid-frame.js", files);
        Assert.Contains(RepoFiles.DesktopFolder + "/editor/src/mermaid.js", files);

        List<string> found = files
            .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains("allow-same-origin", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.True(found.Count == 0, "allow-same-origin in: " + string.Join(", ", found));

        // Every sandbox value in the sources: setAttribute("sandbox", "..."), .sandbox = "..." and sandbox="..." alike.
        string[] sandboxes = Directory.EnumerateFiles(editor, "*.js")
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"\bsandbox[""']?\s*[,=]\s*[""']([^""']*)[""']").Select(m => m.Groups[1].Value))
            .ToArray();
        Assert.NotEmpty(sandboxes);
        Assert.All(sandboxes, value => Assert.Equal("allow-scripts", value));
        Assert.DoesNotContain(".sandbox.add", string.Concat(Directory.EnumerateFiles(editor, "*.js").Select(File.ReadAllText)), StringComparison.Ordinal);
    }

    // 263 AC-8: the page's editor bundle holds no Mermaid library code; the frame bundle holds Mermaid in strict mode.
    [Fact]
    public void Bundles_KeepMermaidInTheFrameOnly()
    {
        string wwwroot = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot");
        string editor = File.ReadAllText(Path.Combine(wwwroot, "editor", "editor.js"));
        string frame = File.ReadAllText(Path.Combine(wwwroot, "mermaid", "mermaid-frame.js"));

        Assert.DoesNotContain("securityLevel", editor, StringComparison.Ordinal);
        Assert.Contains("mermaid/frame.html", editor, StringComparison.Ordinal);
        Assert.Contains("securityLevel:\"strict\"", frame, StringComparison.Ordinal);
        Assert.DoesNotContain("allow-same-origin", frame, StringComparison.Ordinal);
    }

    // AC-6 / 094 AC-12: the stylesheets load nothing from outside (no CDN, no external fonts).
    [Theory]
    [InlineData("app.css")]
    [InlineData("editor/editor.css")]
    public void Css_LoadsNothingExternal(string file)
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", file));

        Assert.DoesNotContain("@import", css, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("url(", css, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@font-face", css, StringComparison.OrdinalIgnoreCase);
    }

    // 094 review: the editing components are styled in app.css (layout, the palette's selected row, the entry row,
    // themed text and date fields, note names as plain text); editor.css styles only the editor body (and ProseMirror's own
    // classes, from prosemirror-view's stylesheet).
    [Theory]
    [InlineData(".palette-row.selected")]
    [InlineData(".palette-row {")]
    [InlineData(".todo-entry {")]
    [InlineData("input[type=\"text\"],")]
    [InlineData("input[type=\"date\"],")]
    [InlineData(".note .name,")]
    [InlineData(".tag-notes .note-button")]
    [InlineData(".editor-bar,")]
    [InlineData(".note-entry {")]
    [InlineData(".note-toolbar {")]
    [InlineData(".dirty-dot {")]
    public void AppCss_StylesEditingComponents(string selector)
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

        Assert.Contains(selector, css, StringComparison.Ordinal);
    }

    // PR #7 review: the Recovery paths summary opens on a click, so it shows the hand pointer.
    [Fact]
    public void AppCss_RecoveryPathsSummary_ShowsThePointer()
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

        Assert.Contains(".recovery-paths summary {\n    cursor: pointer;\n}", css.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    // 192 AC-5: the capture bar is a band; the note time rule is gone. 695: the band is the frame, with no border.
    [Fact]
    public void AppCss_TopBarIsABand_NoNoteTimeRule()
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

        // 695: the rule that starts a line, not ".layout > .top-bar".
        Match rule = Regex.Match(css, @"(?m)^\.top-bar \{");
        Assert.True(rule.Success);
        int at = rule.Index;
        string block = css[at..css.IndexOf('}', at)];
        Assert.Contains("background: var(--frame)", block, StringComparison.Ordinal);
        Assert.DoesNotContain("border-bottom", block, StringComparison.Ordinal);
        Assert.DoesNotContain(".note .time", css, StringComparison.Ordinal);
    }

    // 210 AC-7, AC-8, 1169: the outline is styled for the right sidebar (a tinted box of at most 40vh whose links
    // scroll, a margin above the todos, only the theme's colour variables); no 30vh rule tied to the note area, no
    // .lossy rule, and the sidebar keeps its fixed column.
    [Fact]
    public void AppCss_OutlineInSidebar_NoLossyRule()
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

        string panel = RuleBody(css, ".todos-region .outline-panel");
        Assert.Contains("max-height: 40vh;", panel, StringComparison.Ordinal);
        Assert.DoesNotContain("overflow", panel, StringComparison.Ordinal);
        Assert.Contains("overflow-y: auto;", RuleBody(css, ".outline-links"), StringComparison.Ordinal);
        Assert.DoesNotContain("border-bottom", panel, StringComparison.Ordinal);
        Assert.Matches(@"margin-bottom: \d+px;", panel);
        Assert.DoesNotContain(".lossy", css, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"(?m)^\.outline-panel\s*\{", css);
        Assert.Contains("grid-template-columns: 56px var(--left-width, 240px) 6px minmax(0, 1fr) 6px var(--right-width, 280px);", css, StringComparison.Ordinal);

        string[] outlineRules = System.Text.RegularExpressions.Regex.Matches(css.ReplaceLineEndings("\n"), @"(?m)^([^\n{}]*outline-(?:panel|links|item)[^\n{]*)\{([^}]*)\}")
            .Select(m => m.Groups[2].Value)
            .ToArray();
        Assert.NotEmpty(outlineRules);
        Assert.All(outlineRules, r => Assert.DoesNotContain("30vh", r, StringComparison.Ordinal));
        string[] colours = outlineRules
            .SelectMany(r => System.Text.RegularExpressions.Regex.Matches(r, @"(?m)^\s*(?:color|background(?:-color)?|border(?:-(?:top|bottom|left|right))?(?:-color)?):\s*([^;]+);").Select(m => m.Groups[1].Value))
            .ToArray();
        Assert.All(colours, c => Assert.Matches(@"^(none|1px solid var\(--line\)|var\(--(accent-strong|line|text|grey|panel)\))$", c.Trim()));
        Assert.Contains(colours, c => c.Contains("var(--accent-strong)", StringComparison.Ordinal));
    }

    // 1169 AC-4, AC-6: title and links share the 40vh box: only the links give way and scroll, while the title and each
    // link keep their height. The box itself has no scroll, else the title would scroll away.
    [Fact]
    public void AppCss_Outline_OnlyTheLinksScroll()
    {
        string css = AppCss();

        Dictionary<string, string> panel = CssDeclarations(CssRule(css, ".todos-region .outline-panel"));
        Assert.Equal(("flex", "column", "40vh"), (panel["display"], panel["flex-direction"], panel["max-height"]));
        Assert.DoesNotContain(panel.Keys, k => k.StartsWith("overflow", StringComparison.Ordinal));
        Dictionary<string, string> links = CssDeclarations(CssRule(css, ".outline-links"));
        Assert.Equal(("flex", "column"), (links["display"], links["flex-direction"]));
        Assert.Equal(("0", "auto"), (links["min-height"], links["overflow-y"]));
        Assert.Equal("none", CssDeclarations(CssRule(css, ".todos-region .outline-panel h3"))["flex"]);
        Assert.Equal("none", CssDeclarations(CssRule(css, ".outline-item"))["flex"]);
    }

    // 1169 AC-5: the outline's title looks like the To review title; only flex: none is its own.
    [Fact]
    public void AppCss_OutlineTitle_LooksLikeToReview()
    {
        string css = AppCss();
        Dictionary<string, string> title = CssDeclarations(CssRule(css, ".todos-region .outline-panel h3"));
        Dictionary<string, string> review = CssDeclarations(CssRule(css, ".todos-region .to-review h3"));

        Assert.All(
            ["color", "font-size", "font-weight", "letter-spacing", "margin", "text-transform"],
            (string name) => Assert.Equal(review[name], title[name]));
        Assert.True(title.Remove("flex"));
        Assert.Equal(review.OrderBy(d => d.Key, StringComparer.Ordinal), title.OrderBy(d => d.Key, StringComparer.Ordinal));
    }

    // 236 AC-8: the note's attribute box is styled with only the theme's colour variables (no hex, rgb( or named
    // colour), so light and dark mode both apply.
    [Fact]
    public void AppCss_AttributeBox_ThemeVariablesOnly()
    {
        string css = AppCss();

        (string Selector, string Body)[] rules = CssRules(css).Where(r => r.Selector.Contains(".note-attributes", StringComparison.Ordinal)).ToArray();
        Assert.Contains(rules, r => r.Selector.Trim() == ".note-attributes");
        string[] colours = rules
            .SelectMany(r => System.Text.RegularExpressions.Regex.Matches(r.Body, @"(?m)^\s*(?:color|background(?:-color)?|border(?:-(?:top|bottom|left|right))?(?:-color)?|outline):\s*([^;]+);").Select(m => m.Groups[1].Value))
            .ToArray();
        Assert.NotEmpty(colours);
        Assert.All(colours, c => Assert.Matches(@"^(none|1px solid var\(--line\)|var\(--(accent-strong|line|text|grey|panel|red|background)\))$", c.Trim()));
        Assert.All(rules, r => Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b|rgba?\(|hsla?\(", r.Body));
    }

    // 214 AC-10 (395: and the title field's row): the sidebar appointments, the appointment page and its create link are styled with only the theme's
    // variables: no hex, rgb( or named colour, so light and dark mode both work.
    [Theory]
    [InlineData("day-appointments")]
    [InlineData("appointment-item")]
    [InlineData("appointment-page")]
    [InlineData("create-note-link")]
    [InlineData("create-note-entry")]
    public void AppCss_AppointmentRules_UseOnlyThemeVariables(string name)
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"))
            .ReplaceLineEndings("\n");

        string[] rules = Regex.Matches(css, @"(?m)^([^\n{}]*\." + Regex.Escape(name) + @"\b[^{]*)\{([^}]*)\}")
            .Select(m => m.Groups[2].Value)
            .ToArray();
        Assert.NotEmpty(rules);
        Assert.All(rules, r => Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b|rgba?\(|hsla?\(", r));
        string[] colours = rules
            .SelectMany(r => Regex.Matches(r, @"(?m)^\s*(color|background(?:-color)?|border(?:-(?:top|right|bottom|left))?(?:-color)?|outline|fill|stroke):\s*([^;]+);")
                .Select(m => m.Groups[2].Value.Trim()))
            .ToArray();
        Assert.NotEmpty(colours);
        Assert.All(colours, c => Assert.Matches(@"^(none|(\d+px solid )?var\(--[a-z-]+\))$", c));
    }

    // 143 AC-9: the editor-failed line shares the margin rule of the unreadable line and has no rule of its own.
    [Fact]
    public void AppCss_EditorFailed_OnlyInTheUnreadableRule()
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

        int at = css.IndexOf(".note-editor .unreadable", StringComparison.Ordinal);
        Assert.True(at >= 0);
        int start = css.LastIndexOf('}', at) + 1;
        int brace = css.IndexOf('{', at);
        string[] selectors = css[start..brace].Split(',').Select(sel => sel.Trim()).ToArray();
        Assert.Contains(".note-editor .editor-failed", selectors);
        Assert.Contains(".note-editor .unreadable", selectors);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(css, "editor-failed"));
    }

    // 196, 211 AC-3: the editor area has no box and the layout stays as it was.
    [Fact]
    public void AppCss_EditorHost_HasNoBox_AndNoFocusMarker()
    {
        string root = RepoFiles.Root();
        string css = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "wwwroot", "app.css"));
        string host = RuleBody(css, ".editor-host");
        string bar = RuleBody(css, ".editor-bar,\n.panel-bar");

        Assert.Equal("margin-top: 12px;", host.Trim());
        Assert.DoesNotContain("border", host, StringComparison.Ordinal);
        Assert.DoesNotContain("background", host, StringComparison.Ordinal);
        Assert.DoesNotContain("padding", host, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"(margin|padding)-(left|inline)", host);
        Assert.DoesNotMatch(@"margin:\s*\S+\s+\S+", host);
        Assert.DoesNotContain("padding", bar, StringComparison.Ordinal);
        Assert.DoesNotContain("margin-left", bar, StringComparison.Ordinal);

        Assert.Equal("display: none;", RuleBody(css, ".editor-host:empty").Trim());
        string editorCss = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "wwwroot", "editor", "editor.css"));
        Assert.Contains("outline: none;", RuleBody(editorCss, ".note-editor-body"), StringComparison.Ordinal);
    }

    // 1144 AC-1: while split each pane scrolls on its own; the column still scrolls without a split. The Journal's
    // bottom marker is watched in what scrolls around it.
    [Fact]
    public void AppCss_SplitPane_ScrollsItself()
    {
        string wwwroot = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot");
        string css = File.ReadAllText(Path.Combine(wwwroot, "app.css"));

        string pane = RuleBody(css, "\n.note-pane");
        Assert.Contains("overflow: auto;", pane, StringComparison.Ordinal);
        Assert.Contains("position: relative;", pane, StringComparison.Ordinal);
        // Room at the sides, so the pane doesn't cut the focus rings of what touches its edges.
        Assert.Contains("padding-inline: 6px;", pane, StringComparison.Ordinal);
        Assert.Contains("overflow-y: auto;", RuleBody(css, "\n.current-region"), StringComparison.Ordinal);
        Assert.Contains("grid-template-rows: minmax(0, 1fr);", RuleBody(css, "\n.note-area.split"), StringComparison.Ordinal);
        Assert.Contains(
            """marker.closest(".note-pane") ?? marker.closest(".current-region")""",
            File.ReadAllText(Path.Combine(wwwroot, "journal.js")),
            StringComparison.Ordinal);
    }

    // 489 AC-1: the own .editor-bar rule is sticky at the top, opaque, below the popovers and as high as the shared
    // height variable; the shared .editor-bar/.panel-bar rule gains nothing and .panel-bar is never sticky.
    [Fact]
    public void AppCss_EditorBar_IsSticky()
    {
        string css = AppCss();
        string own = Assert.Single(CssRules(css), r => r.Selector == ".editor-bar").Body;
        foreach (string declaration in new[]
        {
            "position: sticky;", "top: 0;", "z-index: 1;", "background: var(--background);",
            "height: var(--editor-bar-height);", "justify-content: flex-start;",
        })
        {
            Assert.Contains(declaration, own, StringComparison.Ordinal);
        }

        string shared = RuleBody(css, ".editor-bar,\n.panel-bar");
        Assert.DoesNotContain("padding", shared, StringComparison.Ordinal);
        Assert.DoesNotContain("margin-left", shared, StringComparison.Ordinal);
        Assert.DoesNotContain("position", shared, StringComparison.Ordinal);
        Assert.All(
            CssRules(css).Where(r => r.Selector.Split(',').Any(sel => sel.Trim().Contains(".panel-bar", StringComparison.Ordinal))),
            r => Assert.DoesNotContain("sticky", r.Body, StringComparison.Ordinal));
    }

    // 489 AC-2: the middle column still scrolls, defines the bar height and pads jump targets below the bar; the
    // editor bar is the only sticky rule (695: the top bar is on the frame, so it no longer sticks).
    [Fact]
    public void AppCss_CurrentRegion_ScrollPaddingForTheBar()
    {
        string css = AppCss();
        string region = Assert.Single(CssRules(css), r => r.Selector == ".current-region").Body;
        Assert.Contains("overflow-y: auto;", region, StringComparison.Ordinal);
        Assert.Contains("--editor-bar-height: 44px;", region, StringComparison.Ordinal);
        Assert.Contains("scroll-padding-top: var(--editor-bar-height);", region, StringComparison.Ordinal);
        Assert.Contains("padding-top: 12px;", region, StringComparison.Ordinal);

        (string Selector, string Body)[] sticky = CssRules(css)
            .Where(r => System.Text.RegularExpressions.Regex.IsMatch(r.Body, @"position:\s*sticky"))
            .ToArray();
        Assert.Equal([".editor-bar"], sticky.Select(r => r.Selector).ToArray());
    }

    // 695 AC-2: the top bar is a row on the frame above both cards: columns 4 to 6 of row 1, the frame's colour, no
    // border, not sticky, a z-index above the editor bar and below the crash hint and the sidebar calendar's backdrop;
    // the regions take their rows, --top-bar-height is declared once (on .layout), the editor bar is the only sticky
    // rule, at the card's top, and the right column no longer moves down for the caption buttons.
    [Fact]
    public void AppCss_TopBar_IsAFrameRowAboveTheCards()
    {
        string css = AppCss();
        string placed = UnscopedRule(css, ".layout > .top-bar");
        Assert.Contains("grid-column: 4 / 7;", placed, StringComparison.Ordinal);
        Assert.Contains("grid-row: 1;", placed, StringComparison.Ordinal);

        string topBar = Assert.Single(CssRules(css), r => r.Selector == ".top-bar").Body;
        foreach (string declaration in new[]
        {
            "background: var(--frame);", "height: var(--top-bar-height);", "box-sizing: border-box;", "position: relative;",
            "margin: 0;",
        })
        {
            Assert.Contains(declaration, topBar, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("border-bottom", topBar, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"position:\s*sticky", topBar);
        int z = int.Parse(System.Text.RegularExpressions.Regex.Match(topBar, @"z-index:\s*(\d+);").Groups[1].Value);
        Assert.InRange(z, 2, 9);
        foreach (string above in new[] { ".crash-hint", ".day-appointments .day-pick-backdrop" })
        {
            string body = Assert.Single(CssRules(css), r => r.Selector == above).Body;
            Assert.True(
                int.Parse(System.Text.RegularExpressions.Regex.Match(body, @"z-index:\s*(\d+);").Groups[1].Value) > z,
                above);
        }

        string layout = UnscopedRule(css, ".layout");
        Assert.Contains("--top-bar-height: 36px;", layout, StringComparison.Ordinal);
        Assert.Contains(
            "grid-template-rows: max(var(--top-bar-height), calc(var(--caption-height, 0px) - 8px)) minmax(0, 1fr);",
            layout,
            StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(css, @"--top-bar-height:\s*\d+px;"));

        (string Selector, string Body)[] sticky = CssRules(css)
            .Where(r => System.Text.RegularExpressions.Regex.IsMatch(r.Body, @"position:\s*sticky"))
            .ToArray();
        (string Selector, string Body) bar = Assert.Single(sticky);
        Assert.Equal(".editor-bar", bar.Selector);
        Assert.Contains("top: 0;", bar.Body, StringComparison.Ordinal);

        Assert.DoesNotContain(
            CssRules(css),
            r => r.Selector.Contains(".todos-region", StringComparison.Ordinal)
                && System.Text.RegularExpressions.Regex.IsMatch(r.Body, @"margin-top:[^;]*--caption-height"));
    }

    // 695 AC-7: the search popover is centred under the bar; the bar pads right once by the caption inset beyond the
    // 8px frame, and a collapsed right rail no longer widens the frame for the caption buttons.
    [Fact]
    public void AppCss_TopBar_CaptionPaddingAndCentredSearchPopover()
    {
        string css = AppCss();
        string pop = Assert.Single(CssRules(css), r => r.Selector == ".search-pop").Body;
        Assert.Contains("left: 50%;", pop, StringComparison.Ordinal);
        Assert.Contains("transform: translateX(-50%);", pop, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"(?m)^\s*right\s*:", pop);

        string[] paddings = CssRules(css)
            .Where(r => r.Selector.Split(',').Any(sel => System.Text.RegularExpressions.Regex.IsMatch(sel.Trim(), @"\.top-bar$")))
            .SelectMany(r => System.Text.RegularExpressions.Regex.Matches(r.Body, @"(?m)^\s*padding-right:\s*([^;]+);").Select(m => m.Groups[1].Value))
            .ToArray();
        Assert.Equal(["max(0px, calc(var(--caption-inset, 0px) - 8px))"], paddings);

        Assert.DoesNotContain(
            CssRules(css),
            r => r.Selector.Split(',').Any(sel => sel.Trim().StartsWith(".layout.right-collapsed", StringComparison.Ordinal))
                && System.Text.RegularExpressions.Regex.IsMatch(r.Body, @"padding-right:[^;]*--caption-inset"));
    }

    // 489 AC-3: the outline (1169: its links) and both sidebars still scroll on their own; the layout takes the height
    // left above the status bar (job 490: the columns now hold the two separators and the saved widths).
    [Fact]
    public void AppCss_StickyBar_LeavesSidebarsAndLayout()
    {
        string css = AppCss();
        string panel = RuleBody(css, ".todos-region .outline-panel");
        Assert.Contains("max-height: 40vh;", panel, StringComparison.Ordinal);
        Assert.Contains("overflow-y: auto;", RuleBody(css, ".outline-links"), StringComparison.Ordinal);
        string sidebars = Assert.Single(CssRules(css), r => r.Selector == ".notes-region,\n.todos-region").Body;
        Assert.Contains("overflow-y: auto;", sidebars, StringComparison.Ordinal);
        string layout = Assert.Single(CssRules(css), r => r.Selector == ".layout").Body;
        Assert.Contains("grid-template-columns: 56px var(--left-width, 240px) 6px minmax(0, 1fr) 6px var(--right-width, 280px);", layout, StringComparison.Ordinal);
        Assert.Contains("flex: 1 1 0;", layout, StringComparison.Ordinal);
        Assert.Contains("min-height: 0;", layout, StringComparison.Ordinal);
    }

    // 489 AC-4: the editor's top scroll margin is the bar height in app.css plus ProseMirror's default 5, and view.js
    // passes it to the EditorView, so the two cannot drift apart.
    [Fact]
    public void ViewJs_ScrollMargin_MatchesEditorBarHeight()
    {
        System.Text.RegularExpressions.Match height = System.Text.RegularExpressions.Regex.Match(
            AppCss(), @"--editor-bar-height:\s*(\d+)px;");
        Assert.True(height.Success);
        string view = EditorFile("editor/src/view.js").ReplaceLineEndings("\n");
        System.Text.RegularExpressions.Match margin = System.Text.RegularExpressions.Regex.Match(
            view, @"export const EditorBarMargin = (\d+);");
        Assert.True(margin.Success);
        Assert.Equal(int.Parse(height.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) + 5,
            int.Parse(margin.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));

        int at = view.IndexOf("new EditorView(element, {", StringComparison.Ordinal);
        Assert.True(at >= 0);
        int end = view.IndexOf("dispatchTransaction(tr)", at, StringComparison.Ordinal);
        Assert.True(end > at);
        Assert.Contains("scrollMargin: { top: EditorBarMargin, right: 5, bottom: 5, left: 5 },", view[at..end], StringComparison.Ordinal);
    }

    // 211 AC-1, AC-5: no selector in app.css (inside @media blocks too) pairs the editor with a focus pseudo-class;
    // editor.css has only the chip's focus ring, (job 349) the Copy reference button's, the inline code's Copy button's and
    // (job 1116) the rewrite popup's buttons' and (job 1184) the habit box's, a checkbox drawn without its system look.
    [Fact]
    public void Css_HasNoEditorFocusSelector()
    {
        string root = RepoFiles.Root();
        string css = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "wwwroot", "app.css"));
        string editorCss = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "wwwroot", "editor", "editor.css"));

        Assert.DoesNotContain(".editor-host:focus", css, StringComparison.Ordinal);
        Assert.DoesNotContain(CssSelectors(css), IsEditorFocusSelector);
        Assert.Equal(
            [
                ".note-editor-body .chip:focus-visible",
                ".note-editor-body button.decision-copy:focus-visible",
                ".note-editor-body button.inline-code-copy:focus",
                ".note-editor-body button.inline-code-copy:focus-visible",
                ".note-editor-body button.rewrite-pick:focus-visible",
                ".note-editor-body .habits .habit input:focus-visible",
            ],
            CssSelectors(editorCss).Where(IsEditorFocusSelector));

        int media = css.IndexOf("@media (prefers-color-scheme: dark)", StringComparison.Ordinal);
        Assert.True(media >= 0);
        int open = css.IndexOf('{', media);
        int depth = 0;
        int close = open;
        do
        {
            depth += css[close] == '{' ? 1 : css[close] == '}' ? -1 : 0;
            close++;
        }
        while (depth > 0);
        Assert.DoesNotMatch(@"editor-host|note-editor|ProseMirror", css[open..close]);
    }

    // 211 AC-2: no rule whose subject is the editor host, the editor or its body draws a box, a border, a shadow,
    // an outline or a background, in any state.
    [Fact]
    public void Css_EditorItselfHasNoBorderShadowOutlineOrBackground()
    {
        string root = RepoFiles.Root();
        string wwwroot = Path.Combine(root, RepoFiles.DesktopFolder, "wwwroot");
        Regex subject = new(
            @"(^|[\s>+~])\.(editor-host|note-editor|note-editor-body|ProseMirror)(:[\w-]+(\([^)]*\))?)*$");
        Regex forbidden = new(
            @"(?m)(^|[\s;])(box-shadow|border|border-left|border-inline-start|outline|background)\s*:\s*([^;]*)");
        int checkedRules = 0;

        foreach (string file in new[] { Path.Combine(wwwroot, "app.css"), Path.Combine(wwwroot, "editor", "editor.css") })
        {
            foreach ((string selector, string body) in CssRules(File.ReadAllText(file)))
            {
                if (!selector.Split(',').Any(sel => subject.IsMatch(sel.Trim())))
                {
                    continue;
                }

                checkedRules++;
                foreach (System.Text.RegularExpressions.Match m in forbidden.Matches(body))
                {
                    bool outlineNone = m.Groups[2].Value == "outline" && m.Groups[3].Value.Trim() == "none";
                    Assert.True(outlineNone, $"{Path.GetFileName(file)}: {selector} sets {m.Groups[2].Value}");
                }
            }
        }

        Assert.True(checkedRules >= 4, checkedRules.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    // 211 AC-4: the keyboard focus rings on other controls stay.
    [Fact]
    public void Css_KeepsTheFocusRingsOfOtherControls()
    {
        // Job 213 added one more: the calendar's focus day; job 289 two: the sidebar's heading button and its Today buttons.
        const int RingsInAppCssBefore211 = 9;
        const int CalendarDayRing = 1;
        const int SidebarDayPickerRings = 2;
        const int DecisionPickerAndCopyRings = 2; // Job 349: the picker and its rows; the Copy and clash buttons.
        const int SidebarResizeRings = 2; // Job 490: the separators and the sidebar toggles.
        const int ColourFieldRing = 1; // Job 579: the theme editor's colour pickers.
        const int LogoToggleRing = 1; // Job 642: the left toggle's logo.
        const int LogseqPreviewRing = 1; // Job 662: the scrolled LogSeq import preview.
        const int SearchPillRing = 1; // Job 695: the top bar's search pill.
        const int SectionFoldRing = 1; // Job 696: the notes sidebar's section fold buttons.
        const int HandoverRing = 1; // Job 998: the Vacation handover… button and its form's buttons.
        const int OnThisDayRing = 1; // Job 1005: the On this day banner's and page's buttons.
        const int DoneTodoRing = 1; // Job 1089: a done todo's text in a meeting's series, which opens its details.
        const int AiRequestRing = 1; // Job 1087: the scrolled note names and text of an AI request.
        const int HistoryThinRing = 1; // Job 1092: the scrolled list of notes whose versions would go.
        const int AiSummaryRing = 1; // Job 1096: the scrolled text of an AI summary.
        const int TodoSuggestionsRing = 1; // Job 1101: the scrolled todo suggestions of a note.
        const int AiRewriteRing = 1; // Job 1116: the scrolled texts of an AI rewrite.
        const int MoreActionsPillRing = 1; // Job 1130: the note header's More actions pill.
        const int VerdictParagraphRing = 1; // Job 1138: the scrolled paragraph of a decision from Verdict.
        string root = RepoFiles.Root();
        string css = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "wwwroot", "app.css"));
        string editorCss = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "wwwroot", "editor", "editor.css"));

        Assert.Equal(
            RingsInAppCssBefore211 + CalendarDayRing + SidebarDayPickerRings + DecisionPickerAndCopyRings + SidebarResizeRings
                + ColourFieldRing + LogoToggleRing + LogseqPreviewRing + SearchPillRing + SectionFoldRing + HandoverRing
                + AiRequestRing + OnThisDayRing + DoneTodoRing + HistoryThinRing + AiSummaryRing + TodoSuggestionsRing
                + AiRewriteRing + MoreActionsPillRing + VerdictParagraphRing,
            System.Text.RegularExpressions.Regex.Matches(css, @"outline: 2px solid var\(--accent-strong\)").Count);
        Assert.Contains(
            "outline: 2px solid var(--accent-strong);",
            RuleBody(css, ".logseq-preview:focus-visible"),
            StringComparison.Ordinal);
        Assert.Contains(
            "outline: 2px solid var(--accent-strong);",
            RuleBody(editorCss, ".note-editor-body .chip:focus-visible"),
            StringComparison.Ordinal);
    }

    // 349 AC-13: the picker, the Copy reference buttons, the copied line and the clash line take every colour from the
    // theme variables (so light and dark both work) and the picker and the buttons have a visible focus ring.
    [Fact]
    public void Css_DecisionControls_ThemeColoursAndFocus()
    {
        string root = RepoFiles.Root();
        string wwwroot = Path.Combine(root, RepoFiles.DesktopFolder, "wwwroot");
        Regex mine = new(@"decision-(picker|copy|clash|copied)");
        Regex colourProperty = new(@"(?m)(^|[\s;])(color|background|background-color|border|border-color|outline|box-shadow)\s*:\s*([^;]*)");
        Regex fixedColour = new(@"#[0-9a-fA-F]{3,8}\b|\b(rgb|rgba|hsl|hsla)\(|\b(white|black|red|blue|green|gray|grey)\b");
        List<string> selectors = [];

        foreach (string file in new[] { Path.Combine(wwwroot, "app.css"), Path.Combine(wwwroot, "editor", "editor.css") })
        {
            foreach ((string selector, string body) in CssRules(File.ReadAllText(file)))
            {
                if (!mine.IsMatch(selector))
                {
                    continue;
                }

                selectors.AddRange(selector.Split(',').Select(sel => sel.Trim()));
                foreach (System.Text.RegularExpressions.Match m in colourProperty.Matches(body))
                {
                    string value = m.Groups[3].Value.Trim();
                    Assert.False(
                        fixedColour.IsMatch(Regex.Replace(value, @"var\(--[\w-]+\)", "var()")),
                        $"{selector}: {m.Groups[2].Value}: {value}");
                    Assert.True(
                        value.Contains("var(--", StringComparison.Ordinal) || value is "none" or "transparent" or "inherit",
                        $"{selector}: {m.Groups[2].Value}: {value}");
                }
            }
        }

        Assert.Contains(".decision-picker:focus-visible", selectors);
        Assert.Contains(".decision-picker li:focus-visible", selectors);
        Assert.Contains("button.decision-copy:focus-visible", selectors);
        Assert.Contains("p.decision-clash button:focus-visible", selectors);
        Assert.Contains(".note-editor-body button.decision-copy:focus-visible", selectors);
        Assert.Contains("p.decision-clash", selectors);
    }

    // 349: the names job 343's strip-on-copy design used are gone from the sources and the committed bundle.
    [Theory]
    [InlineData("StripMarkers")]
    [InlineData("pastedDecisionMarkdown")]
    [InlineData("DecisionHolder")]
    [InlineData("StripLength")]
    public void Decisions_RemovedNamesAreGone(string name)
    {
        string root = RepoFiles.Root();
        List<string> found = [];
        foreach (string folder in new[] { "src/Context.Core", "src/Context", RepoFiles.DesktopFolder })
        {
            found.AddRange(RepoFiles.Sources(root, folder, ".cs", ".razor")
                .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains(name, StringComparison.Ordinal)));
        }

        foreach (string file in new[] { "editor/src/decisions.js", "editor/src/view.js", "wwwroot/editor/editor.js" })
        {
            if (EditorFile(file).Contains(name, StringComparison.Ordinal))
            {
                found.Add(file);
            }
        }

        Assert.Empty(found);
    }

    private static bool IsEditorFocusSelector(string selector) =>
        System.Text.RegularExpressions.Regex.IsMatch(selector, @"editor-host|note-editor|ProseMirror")
        && System.Text.RegularExpressions.Regex.IsMatch(selector, @":focus(-within|-visible)?\b");

    private static IEnumerable<string> CssSelectors(string css) =>
        CssRules(css).SelectMany(rule => rule.Selector.Split(',')).Select(sel => sel.Trim());

    // Every style rule as (selector list, body), including rules nested in @media blocks; comments are dropped.
    private static IEnumerable<(string Selector, string Body)> CssRules(string css)
    {
        css = System.Text.RegularExpressions.Regex.Replace(css.ReplaceLineEndings("\n"), @"/\*.*?\*/", " ",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}"))
        {
            string selector = m.Groups[1].Value.Trim();
            if (!selector.StartsWith('@'))
            {
                yield return (selector, m.Groups[2].Value);
            }
        }
    }

    // Job 587 AC-10, AC-11: the built editor.css draws an expanded parent's thread line as a 1px vertical line in
    // var(--line), hides a collapsed item's sub-lists and keeps its toggle shown; no rule naming the toggle or the
    // classes is scoped to a theme, so every theme gets it from its own --line.
    [Fact]
    public void EditorCss_CollapsedBullets_ThreadLineAndToggle()
    {
        List<(string Selector, string Body)> rules = CssRules(BuiltEditorCss()).ToList();
        string Body(string selector) => Assert.Single(rules, r => r.Selector.Split(',').Select(s => s.Trim()).Contains(selector)).Body;

        string line = Body(".note-editor-body li.has-children:not(.collapsed)::after");
        Assert.Matches(@"border-left\s*:\s*1px solid var\(--line\)", line);
        Assert.Matches(@"(^|[;\s])width\s*:\s*0", line);
        Assert.Matches(@"display\s*:\s*none", Body(".note-editor-body li.collapsed > div > ul"));
        Assert.Matches(@"display\s*:\s*none", Body(".note-editor-body li.collapsed > div > ol"));
        Assert.Matches(@"visibility\s*:\s*visible", Body(".note-editor-body li.collapsed > .bullet-toggle"));
        Assert.Matches(@"cursor\s*:\s*pointer", Body(".note-editor-body .bullet-toggle"));
        foreach (string css in new[] { EditorFile("editor/src/editor.css"), BuiltEditorCss() })
        {
            List<(string Selector, string Body)> all = CssRules(css).ToList();
            string Rule(string selector) => Assert.Single(all, r => r.Selector.Split(',').Select(s => s.Trim()).Contains(selector)).Body;
            string toggle = Rule(".note-editor-body .bullet-toggle");
            Assert.Matches(@"(^|[;\s])height\s*:\s*1\.25em", toggle);
            Assert.Matches(@"(^|[;\s])line-height\s*:\s*1\.25em", toggle);
            System.Text.RegularExpressions.Match width = System.Text.RegularExpressions.Regex.Match(toggle, @"(^|[;\s])width\s*:\s*(\d+)px");
            Assert.True(width.Success && int.Parse(width.Groups[2].Value) >= 20);
            System.Text.RegularExpressions.Match size = System.Text.RegularExpressions.Regex.Match(toggle, @"(^|[;\s])font-size\s*:\s*([\d.]+)em");
            Assert.True(size.Success && double.Parse(size.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) > 1);
            Assert.Matches(@"position\s*:\s*absolute", toggle);
            Assert.Matches(@"left\s*:\s*-\d+px", toggle);
            // 730 AC-5: the toggle of a task item takes the base rule; no rule of its own repeats its place.
            Assert.DoesNotContain(all, r => r.Selector.Split(',').Select(x => x.Trim()).Contains(".note-editor-body li.task > .bullet-toggle"));
            Assert.Matches(@"visibility\s*:\s*visible", Rule(".note-editor-body li.has-children:hover > .bullet-toggle"));
        }
        Assert.DoesNotContain(rules, r => (r.Selector.Contains("bullet-toggle", StringComparison.Ordinal)
                || r.Selector.Contains("has-children", StringComparison.Ordinal)
                || r.Selector.Contains("li.collapsed", StringComparison.Ordinal))
            && (r.Selector.Contains("data-theme", StringComparison.Ordinal) || r.Selector.Contains(":root", StringComparison.Ordinal)));
    }

    // 215 AC-2 (user change): no editor rule (inside @media blocks too) whose selector names h4 to h6 sets a size, weight or case.
    [Fact]
    public void EditorCss_LeavesH4ToH6Sizes()
    {
        foreach ((string selector, string body) in CssRules(BuiltEditorCss()))
        {
            bool namesLowHeading = selector.Split(',').Select(sel => sel.Trim()).Any(sel =>
                sel.StartsWith(".note-editor-body", StringComparison.Ordinal)
                && System.Text.RegularExpressions.Regex.IsMatch(sel, @"\bh[4-6]\b"));
            if (!namesLowHeading)
            {
                continue;
            }

            Assert.DoesNotMatch(@"(^|[;\s])font-size\s*:", body);
            Assert.DoesNotMatch(@"(^|[;\s])font\s*:", body);
            Assert.DoesNotMatch(@"(^|[;\s])font-weight\s*:", body);
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(body, @"text-transform\s*:\s*([^;]*)"))
            {
                Assert.Equal("none", m.Groups[1].Value.Trim());
            }
        }
    }

    // 215 AC-3: from app.css then the built editor.css, the element headingDom draws for each level resolves to
    // level 1 > level 2 > level 3 > level 4 (user change: h3 1.3em), with h4 to h6 unchanged.
    [Fact]
    public void EditorHeadings_RenderLargestFirst()
    {
        EditorBundle bundle = new();
        Dictionary<int, decimal> expected = new() { [1] = 28m, [2] = 22.4m, [3] = 18.2m, [4] = 14m, [5] = 11.62m, [6] = 9.38m };
        foreach ((int level, decimal px) in expected)
        {
            using System.Text.Json.JsonDocument dom = System.Text.Json.JsonDocument.Parse(bundle.Json($"ContextEditor.headingDom({level})"));
            System.Text.Json.JsonElement root = dom.RootElement;
            string tag = root[0].GetString()!;
            string? cls = root.GetArrayLength() == 3 ? root[1].GetProperty("class").GetString() : null;

            Assert.Equal(px, Math.Round(EditorHeadingPx(tag, cls), 2));
        }

        Assert.True(EditorHeadingPx("h2", "heading-level-1") > EditorHeadingPx("h2", null));
        Assert.True(EditorHeadingPx("h2", null) > EditorHeadingPx("h3", null));
        Assert.True(EditorHeadingPx("h3", null) > EditorHeadingPx("h4", null));
    }

    // 215 AC-3: the resolver's inputs: body is 14px, nothing around the editor sets a font-size, and the only app.css
    // heading selectors are the global h1/h2 and the panel ones (219: plus the appointment page's h3 Notes; 243: the
    // sidebar's Waiting for h3; 256: the To review h3; 577: the bold h1 is the global one again; 579: the theme editor's
    // h4; 590: a meeting's Todos h3, in the todo group heading rule; 683: the Last closed tasks h3; 1169: the
    // outline's h3).
    [Fact]
    public void EditorHeadings_ResolverInputsHold()
    {
        string app = AppCss();
        string editor = BuiltEditorCss();

        Assert.Contains(CssRules(app), rule => rule.Selector == "body" && rule.Body.Contains("font-size: 14px;", StringComparison.Ordinal));
        string[] around = [".note-editor-body", ".editor-host", ".ProseMirror"];
        foreach ((string selector, string body) in CssRules(app).Concat(CssRules(editor)))
        {
            if (selector.Split(',').Select(sel => sel.Trim()).Any(around.Contains))
            {
                Assert.DoesNotContain("font-size", body, StringComparison.Ordinal);
                Assert.DoesNotMatch(@"(^|[;\s])font\s*:", body);
            }
        }

        string[] headings = CssSelectors(app)
            .Where(sel => System.Text.RegularExpressions.Regex.IsMatch(sel.Split(' ', '>', '+', '~')[^1], @"^h[1-6]\b"))
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();
        string[] expected =
        [
            "h1", "h2", ".decision-screen h2", ".notes-region h2", ".todos-region h2", ".panel-bar h2", ".settings-panel h3", ".person-panel h2",
            ".decisions-panel h3", ".links-panel h2", ".review-panel h3", ".review-panel h4.review-day", ".history-bar h2", ".appointment-page h3",
            ".subpages h2", ".board-column h3", ".todos .waiting-for h3", ".todos-region .to-review h3",
            ".todos-region .last-closed h3", ".todos-region .outline-panel h3", ".item-panel h2",
            ".done-panel h3.done-week", ".all-todos-panel .all-todos-group h3", ".settings-panel .theme-editor h4",
            ".meeting-todos h3", ".sources-panel h2", "section.on-this-day h3", ".verdict-offers h3",
        ];
        Assert.Equal(expected.Order(StringComparer.Ordinal), headings);
    }

    // 256 review: the To review note name is readable text: --accent-strong (not the light --accent) and underlined,
    // one line (not the weekly review's flex row), with a focus ring.
    [Fact]
    public void ToReviewNote_ReadableTextColour()
    {
        (string Selector, string Body)[] rules = CssRules(AppCss())
            .Where(r => r.Selector.Split(',').Select(sel => sel.Trim()).Contains(".to-review .review-note"))
            .ToArray();
        string body = Assert.Single(rules).Body;
        Assert.Contains("color: var(--accent-strong);", body, StringComparison.Ordinal);
        Assert.Contains("text-decoration: underline;", body, StringComparison.Ordinal);
        Assert.Contains("display: inline-block;", body, StringComparison.Ordinal);
        Assert.DoesNotContain("var(--accent)", AppCss(), StringComparison.Ordinal);
        Assert.Contains(CssSelectors(AppCss()), sel => sel == ".to-review .review-note:focus-visible");
    }

    // 215 AC-4: the three size rules set no colour, and the shared editor heading rule keeps its colour and case.
    [Fact]
    public void EditorCss_HeadingSizeRules_SetNoColour()
    {
        string css = BuiltEditorCss();
        foreach (string selector in new[] { "\n.note-editor-body h2", ".note-editor-body h2.heading-level-1", "\n.note-editor-body h3" })
        {
            string body = RuleBody(css, selector);
            Assert.DoesNotContain("color", body, StringComparison.Ordinal);
            Assert.DoesNotContain("background", body, StringComparison.Ordinal);
            Assert.DoesNotContain("border", body, StringComparison.Ordinal);
            Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b|rgb\(|hsl\(", body);
        }

        string shared = RuleBody(css, ".note-editor-body h6");
        Assert.Contains("color: var(--accent-strong);", shared, StringComparison.Ordinal);
        Assert.Contains("text-transform: none;", shared, StringComparison.Ordinal);
        Assert.Contains("letter-spacing: normal;", shared, StringComparison.Ordinal);
    }

    // 215 AC-5: the global h1 and h2 rules stay, and app.css never styles the editor body.
    [Fact]
    public void AppCss_GlobalHeadings_Unchanged()
    {
        string css = AppCss();
        string h1 = RuleBody(css, "\nh1");
        string h2 = RuleBody(css, "}\n\nh2");

        Assert.Contains("font-size: 20px;", h1, StringComparison.Ordinal);
        Assert.Contains("color: var(--accent-strong);", h1, StringComparison.Ordinal);
        Assert.Contains("font-size: 13px;", h2, StringComparison.Ordinal);
        Assert.Contains("color: var(--grey);", h2, StringComparison.Ordinal);
        Assert.Contains("text-transform: uppercase;", h2, StringComparison.Ordinal);
        Assert.DoesNotContain("note-editor-body", css, StringComparison.Ordinal);
    }

    // 215 AC-6: source and built editor.css hold the three size rules; the built editor.js draws the level-1 class.
    [Fact]
    public void EditorCss_SourceAndBuilt_HoldHeadingSizes()
    {
        string[] rules =
        [
            ".note-editor-body h2 { font-size: 1.6em; }",
            ".note-editor-body h2.heading-level-1 { font-size: 2em; }",
            ".note-editor-body h3 { font-size: 1.3em; }",
        ];
        foreach (string css in new[] { EditorFile("editor/src/editor.css"), BuiltEditorCss() })
        {
            string flat = System.Text.RegularExpressions.Regex.Replace(css, @"\s+", " ");
            foreach (string rule in rules)
            {
                Assert.Contains(rule, flat, StringComparison.Ordinal);
            }
        }

        Assert.Contains("heading-level-1", EditorFile("wwwroot/editor/editor.js"), StringComparison.Ordinal);
    }

    private static string AppCss() => EditorFile("wwwroot/app.css");

    private static string BuiltEditorCss() => EditorFile("wwwroot/editor/editor.css");

    // The font-size in px of a heading element inside .note-editor-body: the most specific of "tag",
    // ".note-editor-body tag" and ".note-editor-body tag.cls" in app.css then editor.css (later wins on a tie),
    // em times the inherited 14px, else the browser default.
    private static decimal EditorHeadingPx(string tag, string? cls)
    {
        List<(string Selector, int Specificity)> candidates = [(tag, 1), (".note-editor-body " + tag, 11)];
        if (cls is not null)
        {
            candidates.Add(($".note-editor-body {tag}.{cls}", 21));
        }

        string? best = null;
        int bestSpecificity = -1;
        foreach ((string selector, string body) in CssRules(AppCss()).Concat(CssRules(BuiltEditorCss())))
        {
            System.Text.RegularExpressions.Match size = System.Text.RegularExpressions.Regex.Match(body, @"font-size\s*:\s*([^;]+);");
            if (!size.Success)
            {
                continue;
            }

            foreach (string sel in selector.Split(',').Select(s => s.Trim()))
            {
                foreach ((string candidate, int specificity) in candidates)
                {
                    if (sel == candidate && specificity >= bestSpecificity)
                    {
                        best = size.Groups[1].Value.Trim();
                        bestSpecificity = specificity;
                    }
                }
            }
        }

        Dictionary<string, string> defaults = new() { ["h2"] = "1.5em", ["h3"] = "1.17em", ["h4"] = "1em", ["h5"] = "0.83em", ["h6"] = "0.67em" };
        string value = best ?? defaults[tag];
        if (value.EndsWith("px", StringComparison.Ordinal))
        {
            return decimal.Parse(value[..^2], System.Globalization.CultureInfo.InvariantCulture);
        }

        Assert.EndsWith("em", value, StringComparison.Ordinal);
        return decimal.Parse(value[..^2], System.Globalization.CultureInfo.InvariantCulture) * 14m;
    }

    // 209 AC-8: no rule styles a Save button in the editor bar; the shared bar rule stays and a later editor-bar rule
    // keeps the dirty dot right after the title.
    [Fact]
    public void AppCss_EditorBar_HasNoSaveRule_AndKeepsTheDotAfterTheTitle()
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"))
            .ReplaceLineEndings("\n");

        Assert.DoesNotContain(".editor-bar .save", css, StringComparison.Ordinal);
        Assert.Contains("justify-content: space-between;", RuleBody(css, ".editor-bar,\n.panel-bar"), StringComparison.Ordinal);
        Assert.Contains("justify-content: flex-start;", RuleBody(css, ".editor-bar"), StringComparison.Ordinal);
        Assert.True(
            css.IndexOf(".editor-bar {", StringComparison.Ordinal) > css.IndexOf(".editor-bar,\n.panel-bar {", StringComparison.Ordinal));
        Assert.Contains("flex: none;", RuleBody(css, "\n.panel-bar .close"), StringComparison.Ordinal);
    }

    // 209 AC-9: README and CLAUDE.md mention no Save button in the note editor, and still name Ctrl/Cmd+S and /save.
    [Theory]
    [InlineData("README.md")]
    [InlineData("conventions")]
    public void Docs_NameNoEditorSaveButton_ButKeepTheKeyboardSaves(string file)
    {
        // "conventions" means CLAUDE.md plus docs/*.md; the keyboard saves are in docs/desktop-editing.md.
        string root = RepoFiles.Root();
        bool conventions = file == "conventions";
        string text = conventions ? RemovedFeature.ConventionText(root) : File.ReadAllText(Path.Combine(root, file));
        string saves = conventions ? File.ReadAllText(Path.Combine(root, "docs", "desktop-editing.md")) : text;

        Assert.DoesNotContain("Save button", text, StringComparison.Ordinal);
        Assert.Contains("`/save`", saves, StringComparison.Ordinal);
        Assert.Matches(@"Ctrl/Cmd\+S|Ctrl\+S \(Cmd\+S", saves);
    }

    private static string RuleBody(string css, string selector)
    {
        css = css.ReplaceLineEndings("\n");
        int at = css.IndexOf(selector + " {", StringComparison.Ordinal);
        Assert.True(at >= 0, selector);
        int open = css.IndexOf('{', at);
        return css[(open + 1)..css.IndexOf('}', open)];
    }

    [Fact]
    public void EditorCss_StylesOnlyTheEditorBody()
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "editor", "editor.css"));
        string[] selectors = System.Text.RegularExpressions.Regex.Matches(css, @"(?m)^([^\s{}/*][^{]*)\{")
            .SelectMany(m => m.Groups[1].Value.Split(','))
            .Select(sel => sel.Trim())
            .ToArray();

        Assert.NotEmpty(selectors);
        Assert.Contains(selectors, sel => sel.StartsWith(".note-editor-body", StringComparison.Ordinal));
        // 343: the decision flash's animation and its reduced-motion switch (whose rule is .note-editor-body's).
        Assert.All(selectors, sel => Assert.True(
            sel.StartsWith(".note-editor-body", StringComparison.Ordinal) || sel.Contains("ProseMirror", StringComparison.Ordinal)
                || sel is "@keyframes decision-flash" or "@media (prefers-reduced-motion: reduce)",
            sel));
    }

    // AC-8: no Desktop file except DesktopActions.cs calls a Core method that changes data.
    [Fact]
    public void Sources_CallWritingMethodsOnlyInDesktopActions()
    {
        string root = RepoFiles.Root();
        List<string> files = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor");
        Assert.Contains(ActionsFile, files);
        Assert.Matches(Writes, File.ReadAllText(Path.Combine(root, ActionsFile)));

        List<string> found = [];
        foreach (string file in files.Where(f => f != ActionsFile))
        {
            string text = File.ReadAllText(Path.Combine(root, file));
            if (file == InteropFile)
            {
                Assert.Single(Regex.Matches(text, Regex.Escape(InteropReference)));
                text = text.Replace(InteropReference, string.Empty, StringComparison.Ordinal);
            }

            if (file == SealedNoteFile)
            {
                Assert.Contains(KeyFactory, text, StringComparison.Ordinal);
                text = text.Replace(KeyFactory, string.Empty, StringComparison.Ordinal);
            }

            // 136: the Windows key store is the OS store itself. Its Create/Add/Delete calls are .NET's own (CngKey,
            // X509Store, CertificateRequest) and change the certificate store, never the data folder; that it names
            // no Core store is checked in WindowsStore_TouchesNoDataFolder.
            if (file == RealWindowsStoreFile)
            {
                continue;
            }

            // 178: the notifier's Add calls fill a ProcessStartInfo's own argument list, never a Core store.
            if (file == RealNotifierFile)
            {
                Assert.Contains(".ArgumentList.Add(", text, StringComparison.Ordinal);
                text = text.Replace(".ArgumentList.Add(", string.Empty, StringComparison.Ordinal);
            }

            // 237: the crash log deletes its own pruned logs (only regular crash-*.log files in .logs) and nothing else;
            // any other writing call in it (.Move(, .Save( and so on) still fails.
            if (file == CrashLogFile)
            {
                Assert.Contains(CrashLogDelete, text, StringComparison.Ordinal);
                text = text.Replace(CrashLogDelete, string.Empty, StringComparison.Ordinal);
            }

            // 1173: a test start tries writing in its folder with a new file of its own and deletes exactly that file.
            if (file == "src/Context.Desktop/DesktopHome.cs")
            {
                const string Call = "File.Delete(probe);";
                Assert.Single(Regex.Matches(text, Regex.Escape(Call)));
                text = text.Replace(Call, string.Empty, StringComparison.Ordinal);
            }

            // 663: the window icon moves its own new temp file over <app>/.desktop/app-icon.* and deletes the temp
            // file when the move failed; nothing else (see Sources_WindowIconWritesOnlyUnderDesktop_AndNothingWritesToAssets).
            if (file == RealWindowIconFile)
            {
                foreach (string call in new[] { "File.Move(temp, path, overwrite: true);", "File.Delete(temp);" })
                {
                    Assert.Single(Regex.Matches(text, Regex.Escape(call)));
                    text = text.Replace(call, string.Empty, StringComparison.Ordinal);
                }
            }

            // #339: each PDF renderer removes its own new work folder under the system temp folder and nothing else.
            if (file == RealMacPdfFile || file == RealWindowsPdfFile)
            {
                const string Call = "Directory.Delete(workFolder, recursive: true);";
                Assert.Single(Regex.Matches(text, Regex.Escape(Call)));
                Assert.Single(Regex.Matches(text, @"\bstring workFolder = "));
                Assert.Contains(
                    "string workFolder = Path.Combine(Path.GetTempPath(), \"context-pdf-\" + Guid.NewGuid().ToString(\"N\"));",
                    text,
                    StringComparison.Ordinal);
                text = text.Replace(Call, string.Empty, StringComparison.Ordinal);
            }

            // 455: Bar.Clear( empties the status bar (StatusBar, in memory), never a store or the data folder.
            text = Regex.Replace(text, @"\bBar\.Clear\(", string.Empty);

            // Job 582: the note trail appends to its own in-memory list of names; it touches no store or file.
            // The adapter records observations, undo steps and recovery locations in memory.
            // Job 583: the caption layout fills its own local lists and a hash; it touches no store or file.
            (string Call, int Count)[] fileOperations = file switch
            {
                "src/Context.Desktop/JournalDirectory.Edit.cs" =>
                    [("changes.Add(new(() => RemoveAt", 1), ("changes.Add(new(() =>", 1), ("changes.Add(new(Undo,", 1), ("changes.Clear();", 2),
                        ("absent.Add(path);", 1), ("absent.Add(to + child[from.Length..]);", 1), ("absent.Add(from);", 1),
                        ("readable.Add(location.Path);", 1), ("entries.Clear();", 1), ("absent.Clear();", 1),
                        ("notChecked.Add(", 4), ("refused.Add(", 3), ("reopened.Add(location.Path);", 1)],
                "src/Context.Desktop/NoteTrail.cs" => [("entries.Add(entry);", 1)],
                "src/Context.Desktop/CaptionLayout.cs" =>
                    [("hash.Add(", 2), ("holes.Add(hole);", 1), ("rects.Add(new PixelRect(", 1), ("rest.Add((", 3)],
                _ => [],
            };
            foreach ((string operation, int count) in fileOperations)
            {
                Assert.Equal(count, Regex.Matches(text, Regex.Escape(operation)).Count);
                text = text.Replace(operation, string.Empty, StringComparison.Ordinal);
            }
            found.AddRange(Writes.Matches(text).Select(m => $"{file}: {m.Value}"));
        }

        Assert.True(found.Count == 0, "Context.Desktop calls writing methods outside DesktopActions: " + string.Join(", ", found));
    }

    // 666 AC-9: the graph registry's writing calls (Register, Unregister, SaveChoice) appear only in DesktopActions.cs and
    // once in GraphStart.cs (SaveChoice of default); the command line has none. The hotkeys' and the command bar's own
    // Register/Unregister are other methods.
    [Fact]
    public void Sources_CallGraphRegistryWritesOnlyInActionsAndGraphStart()
    {
        string root = RepoFiles.Root();
        Regex calls = new Regex(@"(\w+)(?:\(\))?\??\.\s*(Register|Unregister|SaveChoice)\s*\(", RegexOptions.CultureInvariant);
        string[] others = ["hotkey", "screenshotHotkey", "commandBarHotkey", "CommandBar"];
        List<string> found = [];
        foreach (string file in RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor")
            .Concat(RepoFiles.Sources(root, "src/Context", ".cs")))
        {
            string text = File.ReadAllText(Path.Combine(root, file));
            found.AddRange(calls.Matches(text)
                .Where(m => !others.Contains(m.Groups[1].Value, StringComparer.Ordinal))
                .Select(m => $"{file}: {m.Groups[2].Value}"));
        }

        Assert.Equal(
            [
                $"{ActionsFile}: Register", $"{ActionsFile}: SaveChoice", $"{ActionsFile}: Unregister",
                "src/Context.Desktop/GraphStart.cs: SaveChoice",
            ],
            found.Order(StringComparer.Ordinal).ToArray());
        Assert.Contains(
            "_ = registry.SaveChoice(GraphRegistry.DefaultName);",
            File.ReadAllText(Path.Combine(root, "src/Context.Desktop/GraphStart.cs")),
            StringComparison.Ordinal);
    }

    // 666 AC-11: the window title comes from GraphStart.Title (Context, or Context · <name>), never a fixed text.
    [Fact]
    public void Program_TitlesTheWindowByTheGraph()
    {
        string program = File.ReadAllText(Path.Combine(RepoFiles.Root(), ProgramFile));

        Assert.Equal(2, Regex.Matches(program, @"SetTitle\(GraphStart\.Title\(").Count);
        Assert.Equal(2, Regex.Matches(program, @"SetTitle\(").Count);
        Assert.Contains("new OpenRequestWatcher(appFolder)", program, StringComparison.Ordinal);
        Assert.Contains("DesktopStartup.Begin(appFolder,", program, StringComparison.Ordinal);
    }

    // AC-8: DesktopActions is named only by .razor files, Program.cs and StateComponent.cs, never by the state,
    // the watcher or the snapshot.
    [Fact]
    public void DesktopActions_ReferencedOnlyByComponentsAndProgram()
    {
        string root = RepoFiles.Root();
        List<string> found = [];
        foreach (string file in RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs"))
        {
            if (file == ActionsFile || ActionsUsers.Contains(file))
            {
                continue;
            }

            if (ActionsName.IsMatch(File.ReadAllText(Path.Combine(root, file))))
            {
                found.Add(file);
            }
        }

        Assert.True(found.Count == 0, "DesktopActions named in: " + string.Join(", ", found));
        foreach (string file in new[] { "DesktopState.cs", "DataWatcher.cs", "DesktopSnapshot.cs" })
        {
            string text = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, file));
            Assert.DoesNotMatch(ActionsName, text);
            Assert.DoesNotMatch(ActionsCall, text);
        }
    }

    // 691 AC-9: Main.razor calls Actions.DeleteImage once, from DeleteImageConfirmed, which only the image delete
    // question's OnConfirm binds (and Razor_CallsActionsOnlyFromEventHandlers checks no other method calls it).
    [Fact]
    public void Main_DeleteImage_OnlyFromConfirm()
    {
        string main = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "Main.razor"));
        Assert.Single(Regex.Matches(main, @"Actions\.DeleteImage\("));
        Assert.Single(Regex.Matches(main, @"OnConfirm=""DeleteImageConfirmed"""));
        int call = main.IndexOf("Actions.DeleteImage(", StringComparison.Ordinal);
        int method = main.LastIndexOf("private async Task DeleteImageConfirmed(Confirmation confirmed)", call, StringComparison.Ordinal);
        Assert.True(method >= 0);
        Assert.DoesNotContain("\n    private ", main[method..call], StringComparison.Ordinal);
        Assert.Equal(2, Regex.Matches(main, @"\bDeleteImageConfirmed\b").Count);
    }

    // AC-9: in .razor files every @code method that calls Actions. is bound by an event attribute in the same file,
    // is no lifecycle method and is called by no other method; no .cs file calls Actions.
    [Fact]
    public void Razor_CallsActionsOnlyFromEventHandlers()
    {
        string root = RepoFiles.Root();
        List<string> found = [];
        int callers = 0;
        foreach (string file in RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".razor"))
        {
            string text = File.ReadAllText(Path.Combine(root, file));
            callers += ActionCallers(text).Count;
            found.AddRange(ActionCallProblems(text).Select(p => $"{file}: {p}"));
        }

        foreach (string file in RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs"))
        {
            if (file != ActionsFile && ActionsCall.IsMatch(File.ReadAllText(Path.Combine(root, file))))
            {
                found.Add($"{file}: calls Actions.");
            }
        }

        Assert.True(callers >= 1, "Expected at least one component calling Actions.");
        Assert.True(found.Count == 0, "Actions called outside event handlers: " + string.Join(", ", found));
    }

    // AC-9 (control): a handler bound by @onclick, a lambda or a component event callback passes.
    [Theory]
    [InlineData("<button type=\"button\" @onclick=\"Go\">x</button>\n@code {\n private async Task Go() { await Actions.CompleteTodo(1, t, c); }\n}")]
    [InlineData("<button type=\"button\" @onclick=\"() => Go(1)\">x</button>\n@code {\n private Task Go(int n) => Actions.CompleteTodo(n, t, c);\n}")]
    [InlineData("<ConfirmDialog OnConfirm=\"Go\" />\n@code {\n private async Task Go(Confirmation c)\n {\n if (x) { await Actions.CompleteTodo(1, t, c); }\n }\n}")]
    [InlineData("<Bar OnRun=\"Run\" OnGo=\"Go\" />\n@code {\n private Task Run() => Go();\n private Task Go() => Actions.CompleteTodo(1, t, c);\n}")]
    [InlineData("<button type=\"button\" @onclick=\"() => SaveAsync(false)\">x</button>\n@code {\n public Task SaveFirstAsync() => SaveAsync(true);\n private Task AutoSaveAsync() => SaveAsync(true);\n private Task SaveAsync(bool a) => Actions.CompleteTodo(1, t, c);\n}")]
    [InlineData("<section @onkeydown=\"e => Save(e)\"></section>\n@code {\n public Task SaveFirstAsync() => SaveAsync(true);\n private Task Save(KeyboardEventArgs k) => SaveAsync(false);\n private Task SaveAsync(bool a) => Actions.CompleteTodo(1, t, c);\n}")]
    public void ActionCall_Pattern_AllowsEventHandlers(string razor)
    {
        Assert.Single(ActionCallers(razor));
        Assert.Empty(ActionCallProblems(razor));
    }

    // AC-9 (control): unbound methods, lifecycle methods and handlers called from other methods are flagged.
    [Theory]
    [InlineData("<p title=\"Go\">x</p>\n@code {\n private void Go() { Actions.CompleteTodo(1, t, c); }\n}")]
    [InlineData("<button type=\"button\" @onclick=\"Other\">x</button>\n@code {\n private void Go() { Actions.CompleteTodo(1, t, c); }\n private void Other() { }\n}")]
    [InlineData("@code {\n protected override void OnInitialized() { _ = Actions.CompleteTodo(1, t, c); }\n}")]
    [InlineData("<p @onclick=\"OnAfterRenderAsync\">x</p>\n@code {\n protected override async Task OnAfterRenderAsync(bool first) { await Actions.CompleteTodo(1, t, c); }\n}")]
    [InlineData("@code {\n protected override Task OnParametersSetAsync() => Actions.CompleteTodo(1, t, c);\n}")]
    [InlineData("<button type=\"button\" @onclick=\"Go\">x</button>\n@code {\n protected override void OnInitialized() { Go(); }\n private void Go() { Actions.CompleteTodo(1, t, c); }\n}")]
    [InlineData("<button type=\"button\" @onclick=\"Go\">x</button>\n@code {\n private void Helper() { Go(); }\n private void Go() { Actions.CompleteTodo(1, t, c); }\n}")]
    [InlineData("<button type=\"button\" @onclick=\"Go\">x</button>\n@code {\n private void SaveFirstAsync() { Go(); }\n private void Go() { Actions.CompleteTodo(1, t, c); }\n}")]
    [InlineData("<button type=\"button\" @onclick=\"SaveAsync\">x</button>\n@code {\n private void Helper() { SaveAsync(); }\n private void SaveAsync() { Actions.CompleteTodo(1, t, c); }\n}")]
    [InlineData("<section></section>\n@code {\n private Task Save(KeyboardEventArgs k) => SaveAsync(false);\n private Task SaveAsync(bool a) => Actions.CompleteTodo(1, t, c);\n}")]
    [InlineData("<section @onkeydown=\"e => Keys(e)\"></section>\n@code {\n private Task Keys(KeyboardEventArgs k) => SaveAsync(false);\n private Task SaveAsync(bool a) => Actions.CompleteTodo(1, t, c);\n}")]
    public void ActionCall_Pattern_FlagsOtherCallers(string razor)
    {
        Assert.NotEmpty(ActionCallProblems(razor));
    }

    // AC-9: only ConfirmDialog creates a Confirmation.
    [Fact]
    public void Confirmation_CreatedOnlyByConfirmDialog()
    {
        string root = RepoFiles.Root();
        List<string> found = [];
        foreach (string file in RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor"))
        {
            if (Regex.IsMatch(File.ReadAllText(Path.Combine(root, file)), @"new\s+Confirmation\s*\("))
            {
                found.Add(file);
            }
        }

        Assert.Equal(["src/Context.Desktop/ConfirmDialog.razor"], found);
    }

    // AC-10: every <button> in the components has type="button".
    [Fact]
    public void Razor_ButtonsHaveTypeButton()
    {
        string root = RepoFiles.Root();
        List<string> found = [];
        int buttons = 0;
        foreach (string file in RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".razor"))
        {
            string text = File.ReadAllText(Path.Combine(root, file));
            buttons += Regex.Matches(text, "<button", RegexOptions.IgnoreCase).Count;
            found.AddRange(UntypedButtons(text).Select(b => $"{file}: {b}"));
        }

        Assert.True(buttons >= 2, "Expected the confirm and Cancel buttons, found " + buttons);
        Assert.True(found.Count == 0, "Buttons without type=\"button\": " + string.Join(", ", found));
    }

    // AC-10 (control): the button check.
    [Theory]
    [InlineData("<button type=\"button\" @onclick=\"() => Go(1)\">x</button>", 0)]
    [InlineData("<button class=\"done\" type=\"button\">x</button>", 0)]
    [InlineData("<button>x</button>", 1)]
    [InlineData("<button type=\"submit\">x</button>", 1)]
    [InlineData("<button data-type=\"button\">x</button>", 1)]
    [InlineData("<BUTTON @onclick=\"() => Go(1)\">x</BUTTON>", 1)]
    public void ButtonType_Pattern(string razor, int untyped)
    {
        Assert.Equal(untyped, UntypedButtons(razor).Count);
    }

    // 080 round 2 / 094 AC-12 / 136 / 178 / 579: every <input> is a checkbox, text, date, time, search, password (the
    // recovery password in SensitiveSetup) or colour field (the theme editor), nothing binds a value with
    // @bind and there is no <textarea> (the note editor is the bundled editor, not a form field).
    [Fact]
    public void Razor_InputsAreAllowedTypesOnly()
    {
        string root = RepoFiles.Root();
        List<string> found = [];
        int inputs = 0;
        foreach (string file in RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".razor"))
        {
            string text = File.ReadAllText(Path.Combine(root, file));
            inputs += Regex.Matches(text, "<input", RegexOptions.IgnoreCase).Count;
            found.AddRange(BadInputs(text).Select(i => $"{file}: {i}"));
        }

        Assert.True(inputs >= 1, "Expected the todo checkboxes, found " + inputs);
        Assert.True(found.Count == 0, "Inputs other than checkbox, text, date, time, search, password or color: " + string.Join(", ", found));
    }

    // 080 round 2 / 094 (control): the input check.
    [Theory]
    [InlineData("<input type=\"checkbox\" checked=\"@x\" @onchange=\"() => Ask(t)\" />", 0)]
    [InlineData("<input class=\"done\" type=\"checkbox\">", 0)]
    [InlineData("<input type=\"text\" value=\"@x\" @oninput=\"Typed\" />", 0)]
    [InlineData("<input type=\"date\" @onchange=\"Chosen\" />", 0)]
    [InlineData("<input type=\"search\" />", 0)]
    [InlineData("<input>", 1)]
    [InlineData("<input type=\"password\" />", 0)]
    [InlineData("<input type=\"password\" @bind=\"secret\" />", 1)]
    [InlineData("<input type=\"color\" value=\"@c\" @oninput=\"Changed\" />", 0)]
    [InlineData("<input type=\"color\" @bind=\"c\" />", 1)]
    [InlineData("<input type=\"range\" />", 1)]
    [InlineData("<input type=\"text\" @bind=\"x\" />", 1)]
    [InlineData("<input type=\"hidden\" />", 1)]
    [InlineData("<INPUT type=\"file\">", 1)]
    [InlineData("<input data-type=\"checkbox\">", 1)]
    [InlineData("<input type=\"checkbox\" @bind=\"done\" />", 1)]
    [InlineData("<input type=\"checkbox\" @bind-value=\"done\" />", 1)]
    [InlineData("<textarea>x</textarea>", 1)]
    public void Input_Pattern(string razor, int bad)
    {
        Assert.Equal(bad, BadInputs(razor).Count);
    }

    // AC-10: no plain HTML event attributes (on<event>= without '@') on elements.
    [Fact]
    public void Razor_HasNoPlainEventAttributes()
    {
        string root = RepoFiles.Root();
        HashSet<string> components = Components(root);
        List<string> found = [];
        foreach (string file in RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".razor"))
        {
            string text = File.ReadAllText(Path.Combine(root, file));
            found.AddRange(PlainEvents(text, components).Select(e => $"{file}: {e}"));
        }

        Assert.True(found.Count == 0, "Plain HTML event attributes: " + string.Join(", ", found));
    }

    // AC-10 (control): plain event attributes are caught; Blazor's @on<event> and component callbacks are not.
    [Theory]
    [InlineData("<button type=\"button\" onclick=\"alert(1)\">x</button>", 1)]
    [InlineData("<div ONMOUSEOVER='x'>x</div>", 1)]
    [InlineData("<p class=\"a\"\n   onfocus = \"x\">x</p>", 1)]
    [InlineData("<ConfirmDialog onclick=\"x\" />", 1)]
    [InlineData("<button type=\"button\" @onclick=\"Go\">x</button>", 0)]
    [InlineData("<div @onkeydown=\"Key\" @onclick:preventDefault=\"true\">x</div>", 0)]
    [InlineData("<ConfirmDialog OnConfirm=\"Go\" OnCancel=\"Close\" />", 0)]
    [InlineData("<p title=\"turn onclick= off\">x</p>", 0)]
    public void PlainEvent_Pattern(string razor, int count)
    {
        Assert.Equal(count, PlainEvents(razor, ["ConfirmDialog"]).Count);
    }

    // 138 AC-9: the calendar link's type is named only where it is wired, read for the settings and written.
    [Fact]
    public void Sources_NameTheCalendarLinkOnlyInProgramStateAndActions()
    {
        string root = RepoFiles.Root();
        List<string> found = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor")
            .Where(f => LinkType.IsMatch(File.ReadAllText(Path.Combine(root, f))))
            .ToList();

        Assert.Equal([ActionsFile, StateFile, ProgramFile], found.Order(StringComparer.Ordinal).ToArray());
    }

    // 138 AC-9: nothing in the desktop project reads the link's text. 354: the URL launcher is the one exception; it
    // gets only a checked web link's Uri (never the calendar link) and must pass its AbsoluteUri to the shell.
    [Fact]
    public void Sources_NeverReadTheCalendarLinksText()
    {
        string root = RepoFiles.Root();
        List<string> found = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor")
            .Where(f => f != RealUrlLauncherFile)
            .Where(f => LinkText.IsMatch(File.ReadAllText(Path.Combine(root, f))))
            .ToList();

        Assert.True(found.Count == 0, "The link's text is read in: " + string.Join(", ", found));
    }

    // 138 AC-9: the calendar link is changed only by DesktopActions; components see only the masked view.
    [Fact]
    public void Sources_RunTheCalendarLinkCommandOnlyInDesktopActions()
    {
        string root = RepoFiles.Root();
        List<string> files = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor");
        List<string> runs = files.Where(f => LinkRun.IsMatch(File.ReadAllText(Path.Combine(root, f)))).ToList();
        List<string> razor = files
            .Where(f => f.EndsWith(".razor", StringComparison.Ordinal))
            .Where(f => LinkCoreType.IsMatch(File.ReadAllText(Path.Combine(root, f))))
            .ToList();

        Assert.Equal([ActionsFile], runs.ToArray());
        Assert.True(razor.Count == 0, "A component names a calendar-link type other than the view: " + string.Join(", ", razor));
        Assert.Contains("CalendarLinkView", File.ReadAllText(Path.Combine(root, SettingsFile)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CalendarLink link", true, false, false, true)]
    [InlineData("new CalendarLink(root)", true, false, false, true)]
    [InlineData("CalendarLink? calendarLink = null", true, false, false, true)]
    [InlineData("State.CalendarLinkSetting()", false, false, false, false)]
    [InlineData("Actions.SetCalendarLink(typed, null)", false, false, false, false)]
    [InlineData("Actions.RemoveCalendarLink(confirmed)", false, false, false, false)]
    [InlineData("CalendarLinkView view; CalendarLinkViewKind.Shown", false, false, false, false)]
    [InlineData("DesktopActions.MaxCalendarLinkLength", false, false, false, false)]
    [InlineData("calendarLink", false, false, false, false)]
    [InlineData("link.Get()", false, true, false, false)]
    [InlineData("link . Get ( )", false, true, false, false)]
    [InlineData("uri.AbsoluteUri", false, true, false, false)]
    [InlineData("uri.OriginalString", false, true, false, false)]
    [InlineData("uri.PathAndQuery", false, true, false, false)]
    [InlineData("uri.Query", false, true, false, false)]
    [InlineData("items.GetValueOrDefault(1)", false, false, false, false)]
    [InlineData("tags.QueryTags()", false, false, false, false)]
    [InlineData("CalendarLinkView.Run(link, feed, value)", false, false, true, false)]
    [InlineData("CalendarLinkView . Run(link, feed, value)", false, false, true, false)]
    [InlineData("CalendarLinkView.Show(link, feed)", false, false, false, false)]
    [InlineData("Run(() => 1)", false, false, false, false)]
    [InlineData("CalendarFeed feed", false, false, false, true)]
    [InlineData("catch (CalendarLinkException)", false, false, false, true)]
    [InlineData("CalendarFeedStatus.Stale", false, false, false, false)]
    public void CalendarLink_Patterns(string source, bool type, bool text, bool run, bool core)
    {
        Assert.Equal(type, LinkType.IsMatch(source));
        Assert.Equal(text, LinkText.IsMatch(source));
        Assert.Equal(run, LinkRun.IsMatch(source));
        Assert.Equal(core, LinkCoreType.IsMatch(source));
    }

    // 138 AC-9: nothing can put the link into browser storage or a URL.
    [Fact]
    public void Sources_UseNoBrowserStorageOrNavigation()
    {
        string root = RepoFiles.Root();
        List<string> files = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor");
        files.Add(RepoFiles.DesktopFolder + "/wwwroot/index.html");
        string editor = Path.Combine(root, RepoFiles.DesktopFolder, "editor", "src");
        files.AddRange(Directory.EnumerateFiles(editor, "*.js").Select(f => RepoFiles.Relative(root, f)));
        Assert.Contains(RepoFiles.DesktopFolder + "/editor/src/index.js", files);

        List<string> found = files.Where(f => Storage.IsMatch(File.ReadAllText(Path.Combine(root, f)))).ToList();

        Assert.True(found.Count == 0, "Browser storage or navigation in: " + string.Join(", ", found));
    }

    [Theory]
    [InlineData("localStorage.setItem('a', b)", true)]
    [InlineData("window.sessionStorage", true)]
    [InlineData("indexedDB.open('x')", true)]
    [InlineData("document.cookie = x", true)]
    [InlineData("document . cookie", true)]
    [InlineData("@inject NavigationManager Navigation", true)]
    [InlineData("nav.NavigateTo(url)", true)]
    [InlineData("document.createElement('div')", false)]
    [InlineData("storage", false)]
    public void Storage_Pattern(string source, bool match)
    {
        Assert.Equal(match, Storage.IsMatch(source));
    }

    // 138 AC-9: the files that hold the link, or the typed value, log nothing.
    [Theory]
    [InlineData(SettingsFile)]
    [InlineData(ActionsFile)]
    [InlineData(StateFile)]
    public void LinkFiles_LogNothing(string file)
    {
        string text = File.ReadAllText(Path.Combine(RepoFiles.Root(), file));

        Assert.False(Logging.IsMatch(text), file + " logs");
    }

    [Theory]
    [InlineData("ILogger<Main> log", true)]
    [InlineData("Console.WriteLine(x)", true)]
    [InlineData("Console . Error.WriteLine(x)", true)]
    [InlineData("Debug.WriteLine(x)", true)]
    [InlineData("System.Diagnostics.Trace.TraceError(x)", true)]
    [InlineData("AnsiConsole text", false)]
    [InlineData("StackTrace trace", false)]
    [InlineData("IConsole console", false)]
    public void Logging_Pattern(string source, bool match)
    {
        Assert.Equal(match, Logging.IsMatch(source));
    }

    // 138 AC-10: the settings and the key table are styled.
    [Theory]
    [InlineData(".settings-panel {")]
    [InlineData(".calendar-link-entry {")]
    [InlineData(".key-details td {")]
    [InlineData(".activity-strip {")]
    public void AppCss_StylesTheSettings(string selector)
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

        Assert.Contains(selector, css, StringComparison.Ordinal);
    }

    // AC-10 / 094 AC-12: only EditorInterop.cs uses JavaScript interop (IJSRuntime, [JSInvokable]).
    [Fact]
    public void Sources_MentionJSRuntimeOnlyInEditorInterop()
    {
        string root = RepoFiles.Root();
        List<string> files = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor");
        Assert.Contains(InteropFile, files);
        Assert.True(MentionsJSRuntime(File.ReadAllText(Path.Combine(root, InteropFile))));

        List<string> found = files
            .Where(f => f != InteropFile)
            .Where(f =>
            {
                string text = File.ReadAllText(Path.Combine(root, f));
                return MentionsJSRuntime(text) || text.Contains("JSInvokable", StringComparison.Ordinal);
            })
            .ToList();

        Assert.True(found.Count == 0, "JavaScript interop in: " + string.Join(", ", found));
    }

    // 094 AC-9: the [JSInvokable] methods only raise EditorInterop's events; none calls Actions or DesktopActions.
    // 156 AC-10: OnPerson is one more of them. 177 AC-6, AC-9: OnDrop and OnAttachment too. 244 AC-4: OnPasteLink too. 435: OnPasteImages too.
    [Fact]
    public void JSInvokable_MethodsChangeNothing()
    {
        string text = File.ReadAllText(Path.Combine(RepoFiles.Root(), InteropFile));
        MatchCollection invokable = Regex.Matches(
            text,
            @"\[JSInvokable\]\s*public\s+Task\s+(\w+)\((?:string raw, bool other|bool dirty|int count, DroppedFile\[\] files|string href|string url|)\)\s*=>\s*([^;]*);");

        // 203: OnChanged (no parameters) only raises Changed; the editor decides when to save.
        Assert.Equal(
            ["OnJournalBottom", "OnTag", "OnLink", "OnPerson", "OnDirty", "OnDrop", "OnPasteImages", "OnAttachment", "OnWebLink", "OnChanged", "OnPasteLink"],
            invokable.Select(m => m.Groups[1].Value).ToArray());
        // 476: OnJournalBottom adds one. 587: OnCollapsed only raises CollapseChanged, and only for a valid list of
        // paths. 599: MoveTargets only reads through MoveTargetsSource (DesktopState.MoveTargets, List() only).
        // 583: OnTitleBar adds one; it only raises TitleBarChanged, and only for a layout TryParse accepts.
        // 691: OnDeleteImage adds one; it only raises ImageDeleteAsked.
        // 836: OnViewportWidth adds one; it only raises ViewportWidthChanged, and only for 1 to 100000.
        // 957: NoteLinkPicks adds one; it only reads through NoteLinkPicksSource (DesktopState.NoteLinkPicks: List() names without ListSensitive() ones).
        // 1012: OnWorkItemHover adds one; it only raises WorkItemHovered, and only for 1 to 999999999.
        // 1116: OnRewrite adds one; it only raises RewritePicked, and only for a kind AiRewrite.KindOf knows.
        // 1182: OnHabitToggled adds one; it only raises HabitToggled, and only for an id HabitStore.IsId accepts.
        Assert.Equal(23, Regex.Matches(text, @"\[JSInvokable").Count);
        Assert.Contains(
            "public Task OnRewrite(string kind) =>\n        AiRewrite.KindOf(kind) is not null ? RewritePicked?.Invoke(kind) ?? Task.CompletedTask : Task.CompletedTask;",
            text.Replace("\r\n", "\n", StringComparison.Ordinal),
            StringComparison.Ordinal);
        Assert.Contains(
            "public Task OnHabitToggled(string id, bool ticked) =>\n        HabitStore.IsId(id) ? HabitToggled?.Invoke(id, ticked) ?? Task.CompletedTask : Task.CompletedTask;",
            text.Replace("\r\n", "\n", StringComparison.Ordinal),
            StringComparison.Ordinal);
        Assert.Contains(
            "public Task OnWorkItemHover(int item) =>\n        item >= 1 && item <= 999999999 ? WorkItemHovered?.Invoke(item) ?? Task.CompletedTask : Task.CompletedTask;",
            text.Replace("\r\n", "\n", StringComparison.Ordinal),
            StringComparison.Ordinal);
        Assert.Contains(
            "public Task OnViewportWidth(int width) =>\n        width >= 1 && width <= 100000 ? ViewportWidthChanged?.Invoke(width) ?? Task.CompletedTask : Task.CompletedTask;",
            text.Replace("\r\n", "\n", StringComparison.Ordinal),
            StringComparison.Ordinal);
        Assert.Contains(
            "public Task OnDeleteImage(string src, int pos) => ImageDeleteAsked?.Invoke(src, pos) ?? Task.CompletedTask;",
            text,
            StringComparison.Ordinal);
        Assert.Contains(
            "public Task OnTitleBar(string json) =>\n        TitleBarLayout.TryParse(json) is { } layout\n"
            + "            ? TitleBarChanged?.Invoke(layout) ?? Task.CompletedTask\n            : Task.CompletedTask;",
            text.Replace("\r\n", "\n", StringComparison.Ordinal),
            StringComparison.Ordinal);
        Assert.Contains("public async Task<string> MoveTargets(string query)", text, StringComparison.Ordinal);
        Assert.Contains("targets = await source(query);", text, StringComparison.Ordinal);
        Assert.Contains("public async Task<string> NoteLinkPicks(string query)", text, StringComparison.Ordinal);
        Assert.Contains(
            "public Task OnCollapsed(string json) =>\n        CollapsedPaths(json) is { } paths ? CollapseChanged?.Invoke(paths) ?? Task.CompletedTask : Task.CompletedTask;",
            text.Replace("\r\n", "\n", StringComparison.Ordinal),
            StringComparison.Ordinal);
        // 354: OnWebLink only raises WebLinkClicked.
        Assert.Contains("public Task OnWebLink(string href) => WebLinkClicked?.Invoke(href) ?? Task.CompletedTask;", text, StringComparison.Ordinal);

        // 343, 349: OnDecision only raises DecisionClicked and OnCopiedDecision only DecisionCopied, each only for a
        // reference that parses; DecisionPicks only reads through DecisionPicksSource (DesktopState.DecisionPicks).
        string unix = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        foreach ((string method, string parameters, string raise) in new[]
        {
            // 1144: the click tells whether it asks for the split view's other pane.
            ("OnDecision", "string reference, bool other", "PaneClick.During(other, () => DecisionClicked?.Invoke(parsed) ?? Task.CompletedTask)"),
            ("OnCopiedDecision", "string reference", "DecisionCopied?.Invoke(parsed) ?? Task.CompletedTask"),
        })
        {
            Assert.Contains(
                $"public Task {method}({parameters}) =>\n        reference is not null && reference.Length <= 30 && DecisionParser.TryParseReference(reference, out DecisionRef parsed)\n"
                + $"            ? {raise}\n            : Task.CompletedTask;",
                unix,
                StringComparison.Ordinal);
        }

        Assert.Contains("public async Task<string> DecisionPicks(string query)", unix, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\bActions\b|DesktopActions", unix);
        Assert.All(invokable, m => Assert.Matches(
            @"^\s*(JournalBottom\?\.Invoke\(\)|DirtyChanged\?\.Invoke\(dirty\)"
            + @"|FilesDropped\?\.Invoke\(new DroppedFiles\(count, files\)\)|ImagesPasted\?\.Invoke\(new DroppedFiles\(count, files\)\)|AttachmentClicked\?\.Invoke\(href\)|WebLinkClicked\?\.Invoke\(href\)|LinkPasted\?\.Invoke\(url\)|Changed\?\.Invoke\(\)) \?\? Task\.CompletedTask$"
            // 1144: a click on a chip tells whether it asks for the split view's other pane.
            + @"|^\s*PaneClick\.During\(other, \(\) => (Tag|Link|Person)Clicked\?\.Invoke\(raw\) \?\? Task\.CompletedTask\)$",
            m.Groups[2].Value));
        Assert.Equal(
            "DirtyChanged?.Invoke(dirty) ?? Task.CompletedTask",
            invokable.Single(m => m.Groups[1].Value == "OnDirty").Groups[2].Value);
        Assert.Contains("js.InvokeAsync<bool>(\"ContextEditor.isDirty\", element)", text, StringComparison.Ordinal);
        Assert.DoesNotMatch(ActionsCall, text);
        Assert.DoesNotMatch(ActionsName, text);
    }

    // 141 AC-9: the editor source and the committed bundle both report dirty flips through the OnDirty callback.
    [Theory]
    [InlineData("editor/src/view.js")]
    [InlineData("wwwroot/editor/editor.js")]
    public void Editor_ReportsDirtyFlips(string file)
    {
        string text = File.ReadAllText(Path.Combine([RepoFiles.Root(), RepoFiles.DesktopFolder, .. file.Split('/')]));

        Assert.Contains("\"OnDirty\"", text, StringComparison.Ordinal);
    }

    // 142 AC-4: chipDom is the only place that sets a tabindex (644 AC-3: -1, no Tab stop), and only the tag, noteLink
    // and (156) mention nodes use it.
    [Fact]
    public void EditorSchema_MakesOnlyChipsTabStops()
    {
        string text = EditorFile("editor/src/schema.js");

        Assert.Single(Regex.Matches(text, "tabindex"));
        Match chipDom = Regex.Match(text, @"export function chipDom\(kind, raw\) \{.*?\n\}\n", RegexOptions.Singleline);
        Assert.True(chipDom.Success, "chipDom not found");
        Assert.Contains("tabindex: \"-1\"", chipDom.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("tabindex: \"0\"", text, StringComparison.Ordinal);

        // Each call sits in the toDOM of the node of the same name: the last node opened above it.
        MatchCollection calls = Regex.Matches(text, @"toDOM\(node\) \{ return chipDom\(""(\w+)"", node\.attrs\.raw\); \}");
        Assert.Equal(["tag", "noteLink", "mention"], calls.Select(m => m.Groups[1].Value));
        Assert.Equal(
            ["tag", "noteLink", "mention"],
            calls.Select(m => Regex.Matches(text[..m.Index], @"(?m)^    (\w+): \{").Last().Groups[1].Value));
        Assert.Equal(4, Regex.Matches(text, @"chipDom\(").Count);
    }

    // 142 AC-5: Enter on a focused chip goes through a keydown handler in the source and in the committed bundle,
    // and the page still calls back only through OnTag, OnLink, (141) OnDirty, (156) OnPerson, (177) OnDrop and
    // OnAttachment, (244) OnPasteLink, (354) OnWebLink, (587) OnCollapsed and (691) OnDeleteImage; (957) the [[ picker
    // asks NoteLinkPicks.
    [Theory]
    [InlineData("editor/src/view.js")]
    [InlineData("wwwroot/editor/editor.js")]
    public void Editor_OpensChipsOnKeydown_WithoutANewCallback(string file)
    {
        string text = EditorFile(file);

        Assert.Matches(@"handleDOMEvents:\s*\{\s*(?://[^\n]*\n\s*)*keydown\(", text);
        Assert.Contains("opensChip", text, StringComparison.Ordinal);
        // 836: the bundle (sidebars.js, not view.js) reports the window's width through OnViewportWidth. 1012: the view
        // reports a hovered work item reference through OnWorkItemHover. 1116: the rewrite popup reports its pick through
        // OnRewrite. 1182: a checkbox of the habits widget reports its change through OnHabitToggled.
        List<string> callbacks = ["DecisionPicks", "MoveTargets", "NoteLinkPicks", "OnAttachment", "OnChanged", "OnCollapsed", "OnCopiedDecision", "OnDecision", "OnDeleteImage", "OnDirty", "OnDrop", "OnHabitToggled", "OnLink", "OnPasteImages", "OnPasteLink", "OnPerson", "OnRewrite", "OnTag", "OnWebLink", "OnWorkItemHover"];
        if (file == "wwwroot/editor/editor.js")
        {
            callbacks.Add("OnViewportWidth");
        }

        Assert.Equal(
            callbacks.Order(StringComparer.Ordinal),
            Regex.Matches(text, @"invokeMethodAsync\(""(\w+)""").Select(m => m.Groups[1].Value).Distinct().Order(StringComparer.Ordinal));
    }

    // 142 AC-6: the chip rules are the same in the source and the committed stylesheet, exactly one of them is the
    // focus ring (the app's), and none of them removes an outline.
    [Fact]
    public void EditorCss_ShowsAFocusRingOnChips()
    {
        List<(string Selector, string Block)> source = ChipRules(EditorFile("editor/src/editor.css"));
        List<(string Selector, string Block)> committed = ChipRules(EditorFile("wwwroot/editor/editor.css"));

        Assert.Equal(source.Select(r => r.Block), committed.Select(r => r.Block));
        foreach (List<(string Selector, string Block)> rules in new[] { source, committed })
        {
            (string Selector, string Block) ring = Assert.Single(rules, r => r.Selector == ".note-editor-body .chip:focus-visible");
            Assert.Contains("outline: 2px solid var(--accent-strong)", ring.Block, StringComparison.Ordinal);
            Assert.Contains("outline-offset: 2px", ring.Block, StringComparison.Ordinal);
            Assert.All(rules, r => Assert.DoesNotMatch(@"outline:\s*(none|0)\b", r.Block));
        }
    }

    // Every rule block whose selector contains ".note-editor-body .chip", in file order: the selector and the text
    // from the selector to the closing brace.
    private static List<(string Selector, string Block)> ChipRules(string css)
    {
        return Regex.Matches(css.Replace("\r\n", "\n"), @"(?m)^([^\s{}/*][^{}]*)\{[^}]*\}")
            .Where(m => m.Groups[1].Value.Contains(".note-editor-body .chip", StringComparison.Ordinal))
            .Select(m => (m.Groups[1].Value.Trim(), m.Value))
            .ToList();
    }

    private static string EditorFile(string file) =>
        File.ReadAllText(Path.Combine([RepoFiles.Root(), RepoFiles.DesktopFolder, .. file.Split('/')]));

    // 094 AC-3: the editor's own sources build no HTML from strings and evaluate no code.
    [Fact]
    public void EditorSources_UseNoHtmlStringsOrEval()
    {
        string root = RepoFiles.Root();
        string folder = Path.Combine(root, RepoFiles.DesktopFolder, "editor");
        List<string> files = Directory.EnumerateFiles(Path.Combine(folder, "src"), "*.js").ToList();
        files.Add(Path.Combine(folder, "build.mjs"));
        Assert.True(files.Count >= 4, "Expected the editor sources, found " + files.Count);

        List<string> found = [];
        foreach (string file in files)
        {
            string text = File.ReadAllText(file);
            found.AddRange(EditorForbidden
                .Where(m => text.Contains(m, StringComparison.Ordinal))
                .Select(m => $"{RepoFiles.Relative(root, file)}: {m}"));
        }

        Assert.True(found.Count == 0, "Forbidden APIs in the editor sources: " + string.Join(", ", found));
    }

    // AC-10 (control): the JSRuntime check.
    [Theory]
    [InlineData("@inject IJSRuntime JS", true)]
    [InlineData("[Inject] private IJSRuntime js { get; set; }", true)]
    [InlineData("JSRuntime.InvokeVoidAsync(\"x\")", true)]
    [InlineData("await cancelButton.FocusAsync();", false)]
    public void JSRuntime_Pattern(string source, bool mentions)
    {
        Assert.Equal(mentions, MentionsJSRuntime(source));
    }

    // AC-8 (control): the pattern catches each forbidden call.
    [Theory]
    [InlineData("notes.Create(title)")]
    [InlineData("notes.Save(title, bytes)")]
    [InlineData("todos.Add(text, due)")]
    [InlineData("todos.Complete(1)")]
    [InlineData("todos.Complete(todo.Id)")]
    [InlineData("link.Set(value)")]
    [InlineData("link.Clear()")]
    [InlineData("link.Save(value)")]
    [InlineData("link.Delete()")]
    [InlineData("feed.ClearCache()")]
    [InlineData("notes.SaveIfUnchanged(opened, text, out saved)")]
    [InlineData("notes.Rename(source.Name, title)")]
    [InlineData("notes.Delete(name)")]
    [InlineData("notes . Rename (a, b)")]
    [InlineData("notes.CreateChild(owner.Name, normalized)")]
    [InlineData("attachments.MoveWithNote(source.Name, owner?.Name)")]
    [InlineData("attachments.RemoveUnlinked(plain, linked)")]
    [InlineData("attachments.DeleteUnused(reference, src)")]
    [InlineData("attachments.Add(name, file.Name, file.Bytes)")]
    [InlineData("SealedNote.Seal(name, text, recipients)")]
    [InlineData("SealedNote.AddRecipient(name, file, key, agree, added)")]
    [InlineData("notes.DeleteSensitive(name)")]
    [InlineData("state.KeyStore.CreateMachineKey()")]
    [InlineData("keys.StoreRecoveryPublicKey(publicKey)")]
    [InlineData("RecoveryFile.Create(password, out publicKey)")]
    [InlineData("Inbox.Capture(notes, cleaned, localNow(), BeforeCaptureSave)")]
    [InlineData("Inbox . Capture (store, text, now)")]
    [InlineData("InboxTriage.Snooze(notes, item.Line, until, BeforeWrite)")]
    [InlineData("DailyNote.Ensure(notes, day, compose)")]
    [InlineData("Briefing.Ensure(notes, day, compose)")]
    [InlineData("notes.CreateWithText(prepared.Title, prepared.Text)")]
    [InlineData("dayEnd.CloseDay(day)")]
    [InlineData("dayEnd.RefreshStandup(day, calendar.Zone)")]
    [InlineData("dayEnd.MoveTodos(day)")]
    [InlineData("todos.MoveDue(day, day.AddDays(1))")]
    [InlineData("settings.SaveSavedSearches(searches)")]
    [InlineData("settings.SaveOutlook(on)")]
    [InlineData("settings.SaveMailDigest(on)")]
    [InlineData("todos.Tie(id, link)")]
    [InlineData("todos.SetActive(id, true)")]
    [InlineData("todos.Reopen(done, wasActive, next)")]
    [InlineData("NoteTodos.Reopen(notes, todo)")]
    [InlineData("DoneLog.RemoveLastLine(notes, line)")]
    [InlineData("todos.SetPriority(id, null)")]
    [InlineData("todos.SetTextAndDue(shown, text, due)")]
    [InlineData("history.Keep(note.Path, bytes)")]
    [InlineData("state.HistoryStore.Keep(found.Path, current, found.Name)")]
    [InlineData("state.HistoryStore.RemoveHistory(path, \".md\")")]
    [InlineData("desktopActions.RestoreVersion(name, id, opened, confirmed)")]
    [InlineData("Actions.Save(text)")]
    [InlineData("x.Actions.Delete(name)")]
    [InlineData("LogseqImport.ImportGraph(plan, notes, attachments)")]
    [InlineData("MeetingHeadings.ChangeHeadings(notes, scanned, history)")]
    [InlineData("GraphBackup.WriteBackup(notes, folder, graph, now, realPaths)")]
    [InlineData("settings.SaveBackupFolder(folder)")]
    [InlineData("settings.SaveBackupTime(now)")]
    [InlineData("GraphRestore.RestoreBackup(check, name, graphs, options)")]
    [InlineData("settings.RemoveFolderPaths()")]
    [InlineData("PrivateFile.CloseFolder(folder)")]
    [InlineData("state.HistoryStore.ProtectVersion(note, id, name, out changed)")]
    [InlineData("history.UnprotectVersion(note, id, out changed)")]
    [InlineData("state.HistoryStore.ThinByAge(note, asOfUtc, out removed, edit)")]
    [InlineData("settings.SaveThinByAge(true)")]
    public void Writes_Pattern_CatchesCalls(string call)
    {
        Assert.Matches(Writes, call);
    }

    [Theory]
    [InlineData("Actions.CheckBackup(zip, folder)")]
    [InlineData("Actions.RestoreGraph(check, name, confirmed)")]
    [InlineData("GraphRestore.Check(zip, folder, graphs, options)")]
    [InlineData("dialog.OpenRestoreFolder()")]
    [InlineData("Actions.RestoreVersion(name, version.Id, request.Note, confirmed)")]
    [InlineData("Actions.ProtectVersion(StoredTarget(name), version.Id, version.VersionName)")]
    [InlineData("Actions.UnprotectVersion(StoredTarget(name), id)")]
    [InlineData("Actions.ThinHistory(shown, confirmed)")]
    [InlineData("Actions.DeclineHistoryThinning()")]
    [InlineData("Actions.MarkSensitive(name, confirmed)")]
    [InlineData("Actions.TriageSnooze(item, until)")]
    [InlineData("Actions.TieTodo(todo.Id, next)")]
    [InlineData("Actions.AddMeetingTodo(shown[0], newText)")]
    public void Writes_Pattern_LeavesCallsOnActions(string call)
    {
        Assert.DoesNotMatch(Writes, call);
    }

    // AC-8 (control): the pattern doesn't flag the reads the Desktop needs.
    [Theory]
    [InlineData("PhotinoBlazorAppBuilder.CreateDefault(args)")]
    [InlineData("builder.Services.AddSingleton(state)")]
    [InlineData("todos.List()")]
    [InlineData("Directory.CreateDirectory(root)")]
    [InlineData("builder.Services.AddSingleton(actions)")]
    [InlineData("Actions.CompleteTodo(todo)")]
    [InlineData("Actions.SaveNote(request.Note, request.Text)")]
    [InlineData("Actions.AddTodo(newText, due)")]
    [InlineData("notes.ReadForEdit(found)")]
    [InlineData("Actions.CreateNote(newTitle)")]
    [InlineData("Actions.RenameNote(name, renameText, null)")]
    [InlineData("Actions.RenameNote(name, renameText, confirmed)")]
    [InlineData("Actions.DeleteNote(name, confirmed)")]
    [InlineData("Actions.OpenExternally(name)")]
    [InlineData("Actions.MarkSensitive(name, confirmed)")]
    [InlineData("Actions.MakePlain(name, confirmed)")]
    [InlineData("Actions.SetUpSensitive(password, path)")]
    [InlineData("Actions.RestoreFromRecovery(path, password)")]
    [InlineData("Actions.CaptureText(typed)")]
    [InlineData("Actions.OpenDailyNote()")]
    [InlineData("Actions.DailyNoteName()")]
    [InlineData("@onkeydown=\"e => Capture(e)\"")]
    [InlineData("SealedNote.Open(found.Name, file, machine, KeyStore.Agree)")]
    [InlineData("State.ReadSensitive(Name)")]
    [InlineData("State.Session.Lock()")]
    [InlineData("State.Session.Touch()")]
    [InlineData("Dialog.SaveRecoveryFile()")]
    [InlineData("builder.Services.AddSingleton<IFileDialog>(dialog)")]
    [InlineData("Actions.ImportLogseqGraph(plan, confirmed)")]
    [InlineData("Actions.PreviewLogseqImport(folder)")]
    [InlineData("Dialog.OpenFolder()")]
    [InlineData("Dialog.OpenBackupFolder()")]
    [InlineData("Actions.BackUpNow()")]
    [InlineData("Actions.SetBackupFolder(folder)")]
    [InlineData("GraphBackup.CheckFolder(notes, folder)")]
    [InlineData("LogseqImport.Scan(path, notes)")]
    [InlineData("MeetingHeadings.Scan(notes)")]
    [InlineData("Actions.ChangeMeetingHeadings(names, confirmed)")]
    public void Writes_Pattern_AllowsReads(string call)
    {
        Assert.DoesNotMatch(Writes, call);
    }

    // AC-8 (control): the DesktopActions name check.
    [Theory]
    [InlineData("private readonly DesktopActions actions;", true)]
    [InlineData("new DesktopActions(notes, todos, this)", true)]
    [InlineData("<see cref=\"DesktopActions\"/>", true)]
    [InlineData("DesktopActionsTests", false)]
    [InlineData("internal DesktopState State", false)]
    public void ActionsName_Pattern(string source, bool mentions)
    {
        Assert.Equal(mentions, ActionsName.IsMatch(source));
    }

    // 583 AC-6: only WindowsTitleBar.cs (and the project file, for the package) names the Windows App SDK; every other
    // source under src/ stays free of it, so the macOS build and the shared code never need it.
    [Fact]
    public void Sources_NameTheWindowsAppSdkOnlyInWindowsTitleBar()
    {
        string root = RepoFiles.Root();
        List<string> found = RepoFiles.Sources(root, "src", ".cs", ".razor", ".js", ".mjs", ".html", ".css", ".csproj")
            .Where(f =>
            {
                string text = File.ReadAllText(Path.Combine(root, f));
                return text.Contains("Microsoft.UI", StringComparison.Ordinal)
                    || text.Contains("WindowsAppSDK", StringComparison.Ordinal);
            })
            .ToList();

        Assert.Equal(["src/Context.Desktop/Context.Desktop.csproj", "src/Context.Desktop/WindowsTitleBar.cs"], found);
        string project = File.ReadAllText(Path.Combine(root, "src/Context.Desktop/Context.Desktop.csproj"));
        Assert.Contains("<Compile Remove=\"WindowsTitleBar.cs\" />", project, StringComparison.Ordinal);
    }

    // 583 AC-6: the title bar script reads geometry and colours only: none of the HTML-string or code-eval APIs.
    [Fact]
    public void TitleBarScript_UsesNoHtmlStringsOrEval()
    {
        string text = File.ReadAllText(
            Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "titlebar", "titlebar.js"));

        Assert.Contains("globalThis.ContextTitleBar = Object.freeze(", text, StringComparison.Ordinal);
        string[] found = [.. EditorForbidden.Where(m => text.Contains(m, StringComparison.Ordinal))];
        Assert.True(found.Length == 0, "titlebar.js uses: " + string.Join(", ", found));
    }

    // 948 AC-8: keys.js sets a frozen ContextKeys and builds no markup and runs no strings as code.
    [Fact]
    public void KeysScript_UsesNoHtmlStringsOrEval()
    {
        string text = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "keys.js"));

        Assert.Contains("window.ContextKeys = Object.freeze({ prevent, release })", text, StringComparison.Ordinal);
        string[] found = [.. EditorForbidden.Where(m => text.Contains(m, StringComparison.Ordinal))];
        Assert.True(found.Length == 0, "keys.js uses: " + string.Join(", ", found));
    }

    // 1130: pagemenu.js sets a frozen ContextPageMenu and builds no markup and runs no strings as code.
    [Fact]
    public void PageMenuScript_UsesNoHtmlStringsOrEval()
    {
        string text = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "pagemenu.js"));

        Assert.Contains("window.ContextPageMenu = Object.freeze({ place, release })", text, StringComparison.Ordinal);
        string[] found = [.. EditorForbidden.Where(m => text.Contains(m, StringComparison.Ordinal))];
        Assert.True(found.Length == 0, "pagemenu.js uses: " + string.Join(", ", found));
    }

    // 934 AC-5, AC-6: titlebar.js follows theme changes through the editor's context-theme event, still listens for
    // the OS colour scheme and data-theme, and never names ContextEditor, so it neither replaces nor wraps it.
    [Fact]
    public void TitleBarScript_FollowsTheThemeEventAndLeavesContextEditorAlone()
    {
        string text = File.ReadAllText(
            Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "titlebar", "titlebar.js"));

        Assert.Contains("document.addEventListener('context-theme', schedule)", text, StringComparison.Ordinal);
        Assert.Contains("addEventListener('context-theme'", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ContextEditor", text, StringComparison.Ordinal);
        Assert.Contains(
            "window.matchMedia('(prefers-color-scheme: dark)').addEventListener('change', schedule)", text,
            StringComparison.Ordinal);
        Assert.Contains("attributeFilter: ['data-theme']", text, StringComparison.Ordinal);
    }

    // 583: Main starts the title bar only through EditorInterop, and Program registers the Windows one only on Windows.
    [Fact]
    public void Program_RegistersTheWindowsTitleBarOnlyOnWindows()
    {
        string program = File.ReadAllText(Path.Combine(RepoFiles.Root(), ProgramFile));

        Assert.Matches(
            @"#if WINDOWS\s+if \(OperatingSystem\.IsWindows\(\)\)\s+\{\s+return new WindowsTitleBar\(\);\s+\}\s+#endif\s+"
                + @"return new NoTitleBar\(\);",
            program.ReplaceLineEndings("\n"));
        Assert.Single(Regex.Matches(program, @"new WindowsTitleBar\("));
    }

    // 133 AC-12: only the real update source and Program.cs name Velopack; nothing else in the app can reach it.
    [Fact]
    public void Sources_NameVelopackOnlyInTheUpdateSourceAndProgram()
    {
        string root = RepoFiles.Root();
        List<string> found = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor")
            .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains("Velopack", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.Equal([ProgramFile, RealUpdateSourceFile], found);
    }

    // 133 AC-12: Velopack's hooks run before anything else in Main (an install or update run exits there); only the
    // count of open copies comes first. 1066 AC-10: a pending package is put in place there only when no other copy is
    // open and this one can be replaced (always true off macOS).
    [Fact]
    public void Program_RunsVelopackAppFirst_AndStartsTheUpdateWithTheBuildsChannel()
    {
        string program = File.ReadAllText(Path.Combine(RepoFiles.Root(), ProgramFile)).ReplaceLineEndings("\n");

        // 1173: before that only the start's folder is decided and a refusal ends the app; a test start has no hooks.
        Assert.Matches(
            @"private static int Main\(string\[\] args\)\n    \{\n(?:        //[^\n]*\n)*        DesktopHome home = DesktopHome\.Resolve\(\n"
                + @"            Environment\.GetEnvironmentVariable\(DesktopHome\.VariableName\), NoteStore\.DefaultFolder\(\)\);\n"
                + @"        if \(home\.Refusal is string refusal\)\n        \{\n"
                + @"            if \(OperatingSystem\.IsWindows\(\)\)\n            \{\n                ParentConsole\.Attach\(\);\n            \}\n\n"
                + @"            Console\.Error\.WriteLine\(refusal\);\n            return 1;\n        \}\n\n"
                + @"(?:        //[^\n]*\n)*        string appFolder = home\.Folder;\n"
                + @"        OutsideParts outside = new OutsideParts\(off: home\.IsTest\);\n\n"
                + @"(?:        //[^\n]*\n)*        using RunningCopies copies = RunningCopies\.Enter\(Environment\.ProcessPath\);\n"
                + @"        if \(!home\.IsTest\)\n        \{\n"
                + @"            VelopackApp\.Build\(\)\.SetAutoApplyOnStartup\(copies\.AloneAtStart && MacAppBundle\.CanReplaceRunning\(\)\)\.Run\(\);\n"
                + @"        \}\n",
            program);
        Assert.Single(Regex.Matches(program, @"VelopackApp"));
        Assert.Contains(
            "new " + RealUpdateSource + "(StartupUpdate.IncludePrereleases(StartupUpdate.CurrentVersion))",
            program,
            StringComparison.Ordinal);
        Assert.Single(Regex.Matches(program, @"new StartupUpdate\("));
        Assert.Contains("_ = update.Start();", program, StringComparison.Ordinal);
        // Fire and forget: the window never waits for the update.
        Assert.DoesNotMatch(@"update\.Start\(\)\s*\.\s*(Wait|Result|GetAwaiter)", program);
        Assert.DoesNotContain("await", program, StringComparison.Ordinal);
    }

    // 1066 AC-1: Velopack's updater replaces the app 60 seconds after it was started, open or not (on Windows it ends
    // the app first), so nothing starts it before the app closes: StartupUpdate only in Closing, and Program calls
    // Closing last, after the data is closed, and on macOS, where Run never returns, from AppKit's quit notification.
    [Fact]
    public void Updater_IsStartedOnlyWhenTheAppCloses()
    {
        string root = RepoFiles.Root();
        List<string> callers = RepoFiles.Sources(root, "src", ".cs", ".razor")
            .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains(".ApplyOnExit(", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(["src/Context.Desktop/StartupUpdate.cs"], callers);

        string update = File.ReadAllText(Path.Combine(root, callers[0])).ReplaceLineEndings("\n");
        Match closing = Assert.Single(Regex.Matches(update, @"(?<=\n)    public void Closing\(\)\n    \{\n.*?\n    \}\n", RegexOptions.Singleline));
        Assert.Contains("source.ApplyOnExit();", closing.Value, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(update, @"\.ApplyOnExit\("));
        Assert.DoesNotMatch(@"(?<![\w.])Closing\(\);", update);

        string program = File.ReadAllText(Path.Combine(root, ProgramFile)).ReplaceLineEndings("\n");
        Assert.Equal(2, Regex.Matches(program, @"\bupdate\.Closing\b").Count);
        Assert.Matches(
            @"\n        app\.Run\(\);\n        crashLog\.End\(\);\n        data\?\.Dispose\(\);\n\n(?:        //[^\n]*\n)*        update\.Closing\(\);\n        return 0;\n    \}\n",
            program);
        // The session is marked clean before the updater can end or replace anything, on macOS too.
        Assert.Matches(
            @"MacAppQuit\.OnQuit\(\(\) =>\n            \{\n                crashLog\.End\(\);\n                update\.Closing\(\);\n            \}\);",
            program);
        Assert.Contains(
            "        if (OperatingSystem.IsMacOS())\n        {\n            FinishOnQuit(crashLog, update);\n        }\n",
            program,
            StringComparison.Ordinal);
        Assert.Contains("copies.Leave);", program, StringComparison.Ordinal);

        // A quit that hangs is ended before the updater stops waiting for it.
        string source = File.ReadAllText(Path.Combine(root, RealUpdateSourceFile)).ReplaceLineEndings("\n");
        Match limit = Assert.Single(Regex.Matches(source, @"const uint SecondsToQuit = (\d+);"));
        Assert.InRange(int.Parse(limit.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 5, 30);
        int cut = source.IndexOf("MacAppQuit.EndWithin(SecondsToQuit);", StringComparison.Ordinal);
        Assert.True(cut >= 0 && cut < source.IndexOf("WaitExitThenApplyUpdates(", StringComparison.Ordinal));
    }

    // 396 AC-6: only UpdateLog writes, only .logs/update.log, through PrivateFile and the crash log's no-link rule;
    // Program.cs builds it on the data folder and starts the one update after the hand-over return.
    [Fact]
    public void UpdateLog_WritesOnlyThroughPrivateFile_AndProgramWiresIt()
    {
        string root = RepoFiles.Root();
        string source = File.ReadAllText(Path.Combine(root, "src/Context.Desktop/UpdateLog.cs"));

        Assert.DoesNotMatch(@"\bNoteStore\b|\bDesktopActions\b|\bDesktopState\b|\bConsole\.|\bVelopack|\.Move\(|\.Delete\(|File\.Replace\(", source);
        Assert.Contains("PrivateFile.CreateFolder(", source, StringComparison.Ordinal);
        Assert.Contains("PrivateFile.OpenNew(", source, StringComparison.Ordinal);
        Assert.Contains("PrivateFile.Rewrite(", source, StringComparison.Ordinal);
        Assert.Contains("CrashLog.IsPlainFolder(", source, StringComparison.Ordinal);

        string program = File.ReadAllText(Path.Combine(root, ProgramFile)).ReplaceLineEndings("\n");
        int handOver = program.IndexOf("if (start.HandOver)", StringComparison.Ordinal);
        Assert.True(handOver >= 0);
        Assert.True(program.IndexOf("new StartupUpdate(", StringComparison.Ordinal) > handOver);
        Assert.Single(Regex.Matches(program, @"new UpdateLog\("));
        Assert.Matches(@"new UpdateLog\(\s*appFolder,", program);
        Assert.Contains("builder.Services.AddSingleton(updateStatus);", program, StringComparison.Ordinal);
    }

    // 133 AC-12, AC-10: the update classes know nothing about the data folder, the actions, the environment or the
    // command line, and write no output.
    [Theory]
    [InlineData("NoteStore")]
    [InlineData("DefaultFolder")]
    [InlineData("DesktopActions")]
    [InlineData("DesktopState")]
    [InlineData("Environment.GetEnvironmentVariable")]
    [InlineData("args")]
    [InlineData("Console.")]
    [InlineData("Debug.")]
    [InlineData("Trace.")]
    [InlineData("File.")]
    [InlineData("Directory.")]
    [InlineData("Process.")]
    public void UpdateClasses_DoNotMention(string forbidden)
    {
        string root = RepoFiles.Root();
        Assert.All(UpdateFiles, file =>
        {
            string path = Path.Combine(root, file);
            Assert.True(File.Exists(path), path + " is missing");
            Assert.DoesNotContain(forbidden, File.ReadAllText(path), StringComparison.Ordinal);
        });
    }

    // 133 AC-11, 1099 AC-1, AC-6: GitHub releases of this repository over HTTPS, no token, no explicit channel (the installed one
    // stays), no downgrade; installed means Windows and not the portable copy, or macOS; applying asks for no restart.
    // 135 AC-10: the null token is what keeps a draft release out of the updater's sight (GitHub lists drafts only
    // to a caller with write access), so a release is never installed before the publish job made it public.
    [Fact]
    public void RealUpdateSource_UsesThisRepositorysReleases_WithoutTokenChannelOrDowngrade()
    {
        string source = File.ReadAllText(Path.Combine(RepoFiles.Root(), RealUpdateSourceFile));

        Assert.Contains(
            "private const string Repository = \"https://github.com/nothisisnotdaniel/context\";",
            source,
            StringComparison.Ordinal);
        Assert.Single(Regex.Matches(source, @"https?://"));
        Assert.Single(Regex.Matches(source, @"new GithubSource\("));
        Assert.Contains("new GithubSource(Repository, null, prereleases)", source, StringComparison.Ordinal);
        // 1099 AC-6, 1121 AC-1: every proper release, on Windows and on macOS, reads GitHub's address of the latest
        // proper release, and every develop build reads the list of releases. The system plays no part in the choice.
        Assert.Single(Regex.Matches(source, @"new SimpleWebSource\("));
        Match feed = Assert.Single(Regex.Matches(
            source.ReplaceLineEndings("\n"),
            @"(?<=\n)    private Velopack\.Sources\.IUpdateSource Feed\(\)\n    \{\n(?<body>.*?)\n    \}\n",
            RegexOptions.Singleline));
        Assert.Matches(
            @"\A(?:\s*//[^\n]*\n)*\s*if \(!prereleases\)\s*\{\s*"
                + @"return new SimpleWebSource\(Repository \+ ""/releases/latest/download/""\);\s*\}\s*"
                + @"return new GithubSource\(Repository, null, prereleases\);\s*\z",
            feed.Groups["body"].Value);
        Assert.DoesNotContain("OperatingSystem", feed.Groups["body"].Value, StringComparison.Ordinal);
        Assert.Contains("this.prereleases = prereleases;", source, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(source, @"new UpdateManager\("));
        Assert.Contains("new UpdateOptions { AllowVersionDowngrade = false }", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ExplicitChannel", source, StringComparison.Ordinal);
        Assert.DoesNotContain("AccessToken", source, StringComparison.Ordinal);
        Assert.DoesNotContain("token", source.Replace("No access token", string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())", source, StringComparison.Ordinal);
        Assert.Contains(
            "return OperatingSystem.IsMacOS() ? updates.IsInstalled : updates.IsInstalled && !updates.IsPortable;",
            source,
            StringComparison.Ordinal);
        Assert.Contains("public bool CanReplace => MacAppBundle.CanReplaceRunning();", source, StringComparison.Ordinal);

        // After exit, silent, no restart; never one of the calls that restart or close the app.
        Assert.Contains("WaitExitThenApplyUpdates(found.TargetFullRelease, true, false)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ApplyUpdatesAndRestart", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ApplyUpdatesAndExit", source, StringComparison.Ordinal);
    }

    // 1066 AC-13: a local feed exists only behind a build property that is off by default; its folder is fixed in the
    // build, and this normal build carries none.
    [Fact]
    public void LocalUpdateFeed_IsOnlyInABuildWithTheProperty()
    {
        string root = RepoFiles.Root();
        string source = File.ReadAllText(Path.Combine(root, RealUpdateSourceFile)).ReplaceLineEndings("\n");
        Match test = Assert.Single(Regex.Matches(
            source, @"(?<=\n)#if CONTEXT_TEST_UPDATE_FEED\n(?:(?!#)[^\n]*\n)+#else\n(?<normal>(?:(?!#)[^\n]*\n)+)#endif\n"));
        Assert.Contains("new GithubSource(Repository, null, prereleases)", test.Groups["normal"].Value, StringComparison.Ordinal);
        Assert.Contains("new SimpleWebSource(Repository + ", test.Groups["normal"].Value, StringComparison.Ordinal);
        string normal = source.Replace(test.Value, test.Groups["normal"].Value, StringComparison.Ordinal);
        Assert.DoesNotContain("SimpleFileSource", normal, StringComparison.Ordinal);
        Assert.DoesNotContain("ContextTestUpdateFeed", normal, StringComparison.Ordinal);

        string project = File.ReadAllText(Path.Combine(root, "src/Context.Desktop/Context.Desktop.csproj"));
        Assert.Equal(2, Regex.Matches(project, @"Condition=""'\$\(ContextTestUpdateFeed\)' != ''""").Count);
        Assert.Single(Regex.Matches(project, "CONTEXT_TEST_UPDATE_FEED"));
        Assert.DoesNotContain("<ContextTestUpdateFeed", project, StringComparison.Ordinal);
        Assert.DoesNotContain(
            typeof(StartupUpdate).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
                .Cast<System.Reflection.AssemblyMetadataAttribute>(),
            entry => entry.Key == "ContextTestUpdateFeed");
    }

    // 133 AC-12: no test touches the real source (it would reach the network); tests use FakeUpdateSource.
    [Fact]
    public void Tests_NeverReferenceTheRealUpdateSource()
    {
        string root = RepoFiles.Root();
        List<string> found = [];
        foreach (string folder in new[] { "tests/Context.Tests", "tests/Context.Desktop.Tests" })
        {
            found.AddRange(RepoFiles.Sources(root, folder, ".cs", ".csproj")
                .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains(RealUpdateSource, StringComparison.Ordinal)));
        }

        Assert.True(found.Count == 0, "Tests name the real update source: " + string.Join(", ", found));
        Assert.Contains(
            "tests/Context.Desktop.Tests/FakeUpdateSource.cs",
            RepoFiles.Sources(root, "tests/Context.Desktop.Tests", ".cs"));
    }

    // 134 AC-9, 178, 260: only the real launcher, the real notifier, the real area picker and the real URL launcher
    // start a process; Process and System.Diagnostics appear nowhere else in the app.
    [Fact]
    public void Sources_UseProcessOnlyInTheLauncher()
    {
        string root = RepoFiles.Root();
        Regex process = new Regex(@"\bProcess\b|System\.Diagnostics", RegexOptions.CultureInvariant);
        List<string> found = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor")
            .Where(f => process.IsMatch(File.ReadAllText(Path.Combine(root, f))))
            .ToList();

        Assert.Equal(
            new[] { RealLauncherFile, RealNotifierFile, RealScreenCaptureFile, RealUrlLauncherFile }.Order(StringComparer.Ordinal),
            found.Order(StringComparer.Ordinal));
    }

    // 134 AC-9: the real launcher is named only by itself and Program.cs, which wires it into the actions.
    [Fact]
    public void Sources_NameTheLauncherOnlyInItselfAndProgram()
    {
        string root = RepoFiles.Root();
        List<string> found = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor")
            .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains(RealLauncher, StringComparison.Ordinal))
            .ToList();

        Assert.Equal([ProgramFile, RealLauncherFile], found);
        Assert.Contains(
            "notes, todos, state, new " + RealLauncher + "(), calendarLink, feed, () => DateTime.Now, calendar,",
            File.ReadAllText(Path.Combine(root, ProgramFile)),
            StringComparison.Ordinal);
    }

    // 172 AC-10 and 632 AC-7: the timer runs only the automatic briefing: Program.cs calls exactly AutoBriefing as a
    // method on the actions (in AutoWrites, which runs once at start and in the timer; the constructor and
    // DesktopActions.DayEndInterval are allowed), never an automatic day end, and no other .cs or .razor file calls
    // it. 1004 AC-8: AutoFlaggedMail runs once at start, last in the start chain, then on its own 5-minute timer.
    [Fact]
    public void Program_CallsOnlyTheAutomaticWritesOnTheActions()
    {
        string root = RepoFiles.Root();
        string program = File.ReadAllText(Path.Combine(root, ProgramFile)).ReplaceLineEndings("\n");

        string[] calls = Regex.Matches(program, @"\bactions\s*\.\s*(\w+)\s*\(")
            .Select(m => m.Groups[1].Value)
            .ToArray();
        Assert.Equal(
            // 634: MovePro runs once at start, before ConvertTodoMarkers. 329: ConvertTodoMarkers runs once at start,
            // before todos.Migrate(); 349: MigrateDecisions right after.
            ["MovePro", "ConvertTodoMarkers", "MigrateDecisions", "AutoBriefing", "AutoReminders", "AutoOpenToday", "AutoOnThisDay", "AutoFlaggedMail", "AutoReminders", "AutoFlaggedMail", "OpenRequestedItem", "ImportScreenshot", "CaptureScreenshot"],
            calls);
        Assert.Contains(
            "static Task AutoWrites(DesktopActions actions) => actions.AutoBriefing();\n",
            program,
            StringComparison.Ordinal);

        // 178 AC-6, AC-7: the reminders run once at start before the automatic writes, then on their own timer.
        // 216 AC-4: today's note is made sure of and offered once at start, after the reminders and before the writes.
        // 666: these run in Program's StartData, once the graph is known.
        Assert.Contains(
            "            _ = actions.AutoReminders()\n"
            + "                .ContinueWith(_ => actions.AutoOpenToday(), TaskScheduler.Default).Unwrap()\n"
            + "                .ContinueWith(_ => actions.AutoOnThisDay(), TaskScheduler.Default).Unwrap()\n"
            + "                .ContinueWith(_ => AutoWrites(actions), TaskScheduler.Default).Unwrap()\n"
            + "                .ContinueWith(_ => actions.AutoFlaggedMail(), TaskScheduler.Default).Unwrap();\n",
            program,
            StringComparison.Ordinal);
        Assert.Contains(
            "_ = started.Own(new Timer(\n                _ => _ = actions.AutoFlaggedMail(), null, "
            + "DesktopActions.FlaggedMailInterval, DesktopActions.FlaggedMailInterval));",
            program,
            StringComparison.Ordinal);
        Assert.Equal(
            2, Regex.Matches(program, @"\bDesktopActions\s*\.\s*FlaggedMailInterval\b").Count);
        Assert.Single(Regex.Matches(program, @"\bAutoOpenToday\b"));
        // 1005 AC-8: the On this day banner is offered once at start, after today's note and before the writes.
        Assert.Single(Regex.Matches(program, @"\bAutoOnThisDay\b"));
        Assert.Contains(
            "_ = started.Own(new Timer(\n                _ => _ = actions.AutoReminders(), null, "
            + "DesktopActions.ReminderInterval / 2, DesktopActions.ReminderInterval));",
            program,
            StringComparison.Ordinal);
        Assert.Equal(
            2, Regex.Matches(program, @"\bDesktopActions\s*\.\s*ReminderInterval\b").Count);
        Assert.Contains(
            "_ = started.Own(new Timer(\n                _ => _ = AutoWrites(actions), null, DesktopActions.DayEndInterval, DesktopActions.DayEndInterval));",
            program,
            StringComparison.Ordinal);
        Assert.Equal(3, Regex.Matches(program, @"\bAutoWrites\s*\(").Count);
        Assert.Equal(
            2, Regex.Matches(program, @"\bDesktopActions\s*\.\s*DayEndInterval\b").Count);
        Assert.DoesNotMatch(@"\bAutoDayEnd\b|\bAutoClose\b", program);
        Assert.DoesNotMatch(@"\bDesktopActions\s*\.\s*(EndDay|AutoBriefing|OpenBriefing|AutoReminders|AutoOpenToday|AutoOnThisDay|AutoFlaggedMail)\b", program);

        foreach (string name in new[] { "AutoBriefing", "AutoReminders", "AutoOpenToday", "AutoOnThisDay", "AutoFlaggedMail" })
        {
            List<string> others = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor")
                .Where(f => f != ProgramFile && f != ActionsFile)
                .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains(name, StringComparison.Ordinal))
                .ToList();
            Assert.Empty(others);
        }
    }

    // 172 AC-10: Briefing.Ensure and the offer (DesktopState.OfferBriefing) are called only in DesktopActions.cs.
    [Theory]
    [InlineData(@"\bBriefing\s*\.\s*Ensure\s*\(")]
    [InlineData(@"\.\s*OfferBriefing\s*\(")]
    [InlineData(@"\.\s*OfferStartNote\s*\(")]
    [InlineData(@"\.\s*OfferOnThisDay\s*\(")]
    public void Sources_CallBriefingWritesOnlyInDesktopActions(string pattern)
    {
        string root = RepoFiles.Root();
        Regex call = new Regex(pattern, RegexOptions.CultureInvariant);
        List<string> found = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor")
            .Where(f => call.IsMatch(File.ReadAllText(Path.Combine(root, f))))
            .ToList();

        Assert.Equal([ActionsFile], found);
    }

    // 1062 AC-10: the command line and the MCP server write no changelog notes: src/Context names neither write; in the
    // desktop app only DesktopActions.cs calls them, and only it offers the note.
    [Theory]
    [InlineData(@"\bChangelogNotes\s*\.\s*Ensure\s*\(")]
    [InlineData(@"\.\s*MarkChangelogSeen\s*\(")]
    [InlineData(@"\.\s*OfferChangelogNote\s*\(")]
    public void Sources_WriteChangelogNotesOnlyInDesktopActions(string pattern)
    {
        string root = RepoFiles.Root();
        Regex call = new Regex(pattern, RegexOptions.CultureInvariant);
        List<string> found = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor")
            .Where(f => call.IsMatch(File.ReadAllText(Path.Combine(root, f))))
            .ToList();

        Assert.Equal([ActionsFile], found);
        Assert.DoesNotContain(
            RepoFiles.Sources(root, "src/Context", ".cs"),
            f => Regex.IsMatch(File.ReadAllText(Path.Combine(root, f)), "ChangelogNotes|MarkChangelogSeen"));
    }

    // 1062 AC-4: the release marker comes only from a passed Version, so a plain build or dotnet run has none (build.md
    // of the job shows the evaluated items). Program.cs hands the shipped changelog to the actions.
    [Fact]
    public void DesktopProject_ReleaseVersionOnlyFromAPassedVersion()
    {
        string root = RepoFiles.Root();
        string project = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "Context.Desktop.csproj"));

        Assert.Contains("<ReleaseVersion>$(Version)</ReleaseVersion>", project, StringComparison.Ordinal);
        Assert.Contains(
            "<AssemblyMetadata Include=\"ReleaseVersion\" Value=\"$(ReleaseVersion)\" Condition=\"'$(ReleaseVersion)' != ''\" />",
            project,
            StringComparison.Ordinal);
        Assert.DoesNotMatch(@"<Version(Prefix)?>", project);
        Assert.DoesNotMatch(@"<Version(Prefix)?>", File.ReadAllText(Path.Combine(root, "Directory.Build.props")));
        Assert.Contains(
            "actions.Changelog = ShippedChangelog.Of(typeof(ShippedChangelog).Assembly)",
            File.ReadAllText(Path.Combine(root, ProgramFile)),
            StringComparison.Ordinal);
    }

    // 1062 AC-11: the assembly holds the repo's CHANGELOG.md exactly when there is one, with the same text.
    [Fact]
    public void DesktopAssembly_EmbedsTheRepoChangelog()
    {
        string path = Path.Combine(RepoFiles.Root(), "CHANGELOG.md");
        System.Reflection.Assembly assembly = typeof(ShippedChangelog).Assembly;

        Assert.Equal(File.Exists(path), assembly.GetManifestResourceNames().Contains(ShippedChangelog.ResourceName));
        Assert.Equal(File.Exists(path) ? File.ReadAllText(path) : string.Empty, ShippedChangelog.Of(assembly).Text);
    }

    // 178 AC-11: MarkNotified is defined in TodoStore.cs and called only in DesktopActions.cs (tests are not checked).
    [Fact]
    public void Sources_NameMarkNotifiedOnlyInTodoStoreAndDesktopActions()
    {
        string root = RepoFiles.Root();
        List<string> found = RepoFiles.Sources(root, "src", ".cs", ".razor")
            .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains("MarkNotified", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(["src/Context.Core/TodoStore.cs", ActionsFile], found);
    }

    // 287 AC-14: the store write .Tie( is called only in DesktopActions.cs (in the Core and the desktop sources), and
    // the meeting todos panel reaches the new writes only through Actions.TieTodo( and Actions.AddMeetingTodo(.
    [Fact]
    public void Sources_CallTieOnlyInDesktopActions()
    {
        string root = RepoFiles.Root();
        Regex tie = new(@"\.\s*Tie\s*\(", RegexOptions.CultureInvariant);
        List<string> found = RepoFiles.Sources(root, "src", ".cs", ".razor")
            .Where(f => tie.IsMatch(File.ReadAllText(Path.Combine(root, f))))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal([ActionsFile], found);
        string panel = File.ReadAllText(Path.Combine(root, "src/Context.Desktop/MeetingTodosPanel.razor"));
        Assert.Contains("Actions.TieTodo(", panel, StringComparison.Ordinal);
        Assert.Contains("Actions.AddMeetingTodo(", panel, StringComparison.Ordinal);
    }

    // 237 AC-12: the crash log names no data store, no actions and no console; its session file is written in place
    // (no temp file, no move), and Program.cs hooks both exception events and ends the session after the window.
    [Fact]
    public void CrashLog_NamesNoStoreActionsOrConsole()
    {
        string root = RepoFiles.Root();
        string source = File.ReadAllText(Path.Combine(root, CrashLogFile));

        Assert.DoesNotMatch(@"\bNoteStore\b|\bDesktopActions\b|\bConsole\.|\.Move\(|File\.Replace\(", source);
        // 274: the logs are opened through PrivateFile.OpenNew (FileMode.CreateNew, 0600 off Windows).
        Assert.Contains("PrivateFile.OpenNew(path)", source, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(source, Regex.Escape(CrashLogDelete)));

        string program = File.ReadAllText(Path.Combine(root, ProgramFile)).ReplaceLineEndings("\n");
        Assert.Matches(@"VelopackApp\.Build\(\)[^\n]*\.Run\(\);\n        \}\n\n(?:        //[^\n]*\n)*        CrashLog crashLog = new CrashLog\(", program);
        Assert.Contains("AppDomain.CurrentDomain.UnhandledException +=", program, StringComparison.Ordinal);
        Assert.Contains("TaskScheduler.UnobservedTaskException +=", program, StringComparison.Ordinal);
        Assert.Contains("e.SetObserved();", program, StringComparison.Ordinal);
        Assert.Contains("        app.Run();\n        crashLog.End();\n", program, StringComparison.Ordinal);
    }

    // 334 AC-8: Program.cs records ProcessExit through the crash log and starts the session end watcher only on
    // Windows, after the hand-over return; the watcher is named only by itself and Program.cs.
    [Fact]
    public void Program_RecordsTheExitReason()
    {
        string root = RepoFiles.Root();
        string program = File.ReadAllText(Path.Combine(root, ProgramFile)).ReplaceLineEndings("\n");

        Assert.Contains(
            "AppDomain.CurrentDomain.ProcessExit += (_, _) => crashLog.RecordExit(ExitReason.ProcessExit);",
            program,
            StringComparison.Ordinal);
        int handOver = program.IndexOf("if (start.HandOver)", StringComparison.Ordinal);
        Assert.True(handOver >= 0, "Program.cs has no hand-over return");
        Match started = Regex.Match(
            program,
            @"if \(OperatingSystem\.IsWindows\(\)\)\n\s*\{\n\s*_ = new " + RealSessionWatcher + @"\(crashLog\)\.Start\(\);\n\s*\}");
        Assert.True(started.Success, "Program.cs doesn't start the watcher inside an OperatingSystem.IsWindows() branch");
        Assert.True(started.Index > handOver, "The watcher starts before the hand-over return");
        Assert.Single(Regex.Matches(program, @"\bnew " + RealSessionWatcher + @"\b"));

        List<string> found = RepoFiles.Sources(root, "src", ".cs", ".razor")
            .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains(RealSessionWatcher, StringComparison.Ordinal))
            .ToList();
        Assert.Equal(
            new[] { ProgramFile, RealSessionWatcherFile }.Order(StringComparer.Ordinal),
            found.Order(StringComparer.Ordinal));
    }

    // 840 AC-1, AC-6: Program.cs hands WebView2 the frame argument once, inside an OperatingSystem.IsWindows() branch,
    // so the macOS window set-up stays as it was; no other source passes browser start-up arguments.
    [Fact]
    public void Program_PassesTheFrameArgumentOnWindowsOnly()
    {
        string root = RepoFiles.Root();
        string program = File.ReadAllText(Path.Combine(root, ProgramFile)).ReplaceLineEndings("\n");

        int passed = program.IndexOf("SetBrowserControlInitParameters(WebViewArguments.Windows)", StringComparison.Ordinal);
        Assert.True(passed >= 0, "Program.cs doesn't pass WebViewArguments.Windows");
        int windows = program.LastIndexOf("OperatingSystem.IsWindows()", passed, StringComparison.Ordinal);
        Assert.True(windows >= 0, "The argument isn't passed after an OperatingSystem.IsWindows() check");
        Assert.Single(Regex.Matches(program, @"\bSetBrowserControlInitParameters\("));
        int run = program.IndexOf("app.Run()", StringComparison.Ordinal);
        Assert.True(run < 0 || passed < run, "The argument is set after the window starts");

        List<string> found = RepoFiles.Sources(root, "src", ".cs", ".razor")
            .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains("SetBrowserControlInitParameters", StringComparison.Ordinal)
                || File.ReadAllText(Path.Combine(root, f)).Contains("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(new[] { ProgramFile }, found);
    }

    // 334 AC-8: no test constructs the session end watcher or calls into it (it would make a user32 window), and the
    // job adds no package.
    [Fact]
    public void Tests_NeverLoadTheSessionEndWatcher()
    {
        string root = RepoFiles.Root();
        Regex use = new(@"\bnew\s+" + RealSessionWatcher + @"\b|\b" + RealSessionWatcher + @"\s*\.|typeof\s*\(\s*"
            + RealSessionWatcher + @"\b|<\s*" + RealSessionWatcher + @"\s*>", RegexOptions.CultureInvariant);
        List<string> found = [];
        foreach (string folder in new[] { "tests/Context.Tests", "tests/Context.Desktop.Tests" })
        {
            found.AddRange(RepoFiles.Sources(root, folder, ".cs", ".csproj")
                .Where(f => use.IsMatch(File.ReadAllText(Path.Combine(root, f)))));
        }

        Assert.True(found.Count == 0, "Tests load the session end watcher: " + string.Join(", ", found));
        // Every desktop package is one CLAUDE.md's stack names, so the watcher brought no interop package with it.
        string project = File.ReadAllText(Path.Combine(root, "src/Context.Desktop/Context.Desktop.csproj"));
        string conventions = File.ReadAllText(Path.Combine(root, "CLAUDE.md"));
        MatchCollection packages = Regex.Matches(project, @"<PackageReference Include=""([^""]+)""");
        Assert.NotEmpty(packages);
        Assert.All(packages, m => Assert.Contains("`" + m.Groups[1].Value + "`", conventions, StringComparison.Ordinal));
    }

    // 315 AC-9: Program.cs takes the running lock through DesktopStartup before the window is built, never calls
    // crashLog.Begin() or PrivateFile.OpenLock itself, and brings the window to the front on a show request.
    [Fact]
    public void Program_StartsThroughDesktopStartup()
    {
        string root = RepoFiles.Root();
        string program = File.ReadAllText(Path.Combine(root, ProgramFile)).ReplaceLineEndings("\n");

        int begin = program.IndexOf("DesktopStartup.Begin(", StringComparison.Ordinal);
        int builder = program.IndexOf("PhotinoBlazorAppBuilder", StringComparison.Ordinal);
        Assert.True(begin >= 0, "Program.cs doesn't call DesktopStartup.Begin");
        Assert.True(builder > begin, "DesktopStartup.Begin comes after PhotinoBlazorAppBuilder");
        Assert.DoesNotContain("crashLog.Begin()", program, StringComparison.Ordinal);
        Assert.DoesNotContain("PrivateFile.OpenLock", program, StringComparison.Ordinal);
        Assert.Contains("openRequests.ShowRequested +=", program, StringComparison.Ordinal);
        // 518: the show request goes to FrontRaise on the Win32 window on Windows, else on Photino's calls.
        Assert.Contains("openRequests.ShowRequested += () => FrontRaise.Bring(front);", program, StringComparison.Ordinal);
        Assert.Contains("IFrontWindow front = FrontWindow(app.MainWindow);", program, StringComparison.Ordinal);
        Assert.Matches(
            @"if \(OperatingSystem\.IsWindows\(\)\)\s*\{\s*return new " + RealWindowsFront + @"\(shown\);\s*\}\s*return new "
                + RealPhotinoFront + @"\(shown\);",
            program);
        Assert.Matches(
            @"if \(OperatingSystem\.IsWindows\(\)\)\s*\{\s*allowForeground = " + RealWindowsFront + @"\.AllowForeground;\s*\}",
            program);
        Assert.Contains("crashLog, OperatingSystem.IsWindows(), allowForeground);", program, StringComparison.Ordinal);
        Assert.DoesNotContain("BringToFront", program, StringComparison.Ordinal);
        Assert.Matches(@"if \(start\.HandOver\)\n\s*\{\n\s*return 0;\n\s*\}", program);
    }

    // 178 AC-11: the real notifier is named only by itself and Program.cs, which hands it to the actions.
    [Fact]
    public void Sources_NameTheNotifierOnlyInItselfAndProgram()
    {
        string root = RepoFiles.Root();
        List<string> found = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor")
            .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains(RealNotifier, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal([ProgramFile, RealNotifierFile], found);
        string program = File.ReadAllText(Path.Combine(root, ProgramFile)).ReplaceLineEndings("\n");
        Assert.Contains(
            "            notifier, ScreenCapture(folder), new " + RealUrlLauncher + "(), pdfRenderer);",
            program,
            StringComparison.Ordinal);

        // 945 AC-10: one notifier per app run, built once outside StartData on the app folder's notify log.
        Assert.Single(Regex.Matches(program, @"new " + RealNotifier + @"\("));
        Assert.Contains("new " + RealNotifier + "(notifyLog.Write);", program, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(program, @"new NotifyLog\("));
        Assert.Single(Regex.Matches(program, @"new NotifyLog\(appFolder,"));
        Assert.True(
            program.IndexOf("new " + RealNotifier + "(", StringComparison.Ordinal)
                < program.IndexOf("GraphData StartData(", StringComparison.Ordinal));
    }

    // #339: the real PDF renderers are named only by themselves and Program.cs, which makes one per app run outside
    // StartData; no test holds their names. Both turn page scripts off.
    [Theory]
    [InlineData(RealMacPdf, RealMacPdfFile, "setAllowsContentJavaScript:\"), false);")]
    [InlineData(RealWindowsPdf, RealWindowsPdfFile, "(settings, 0)); // put_IsScriptEnabled")]
    public void Sources_NameThePdfRenderersOnlyInThemselvesAndProgram(string renderer, string file, string scriptsOff)
    {
        string root = RepoFiles.Root();
        List<string> found = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor")
            .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains(renderer, StringComparison.Ordinal))
            .ToList();
        Assert.Equal(new[] { ProgramFile, file }.Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(
            RepoFiles.Sources(root, "tests/Context.Desktop.Tests", ".cs"),
            f => File.ReadAllText(Path.Combine(root, f)).Contains(renderer, StringComparison.Ordinal));

        string program = File.ReadAllText(Path.Combine(root, ProgramFile));
        Assert.Single(Regex.Matches(program, "new " + renderer + @"\("));
        Assert.Single(Regex.Matches(program, @"= PdfRenderer\(\(\) => window\);"));
        Assert.True(
            program.IndexOf("= PdfRenderer(", StringComparison.Ordinal)
                < program.IndexOf("GraphData StartData(", StringComparison.Ordinal));
        Assert.Contains(scriptsOff, File.ReadAllText(Path.Combine(root, file)), StringComparison.Ordinal);
    }

    // 945 AC-10: the notifier kills a hung helper with its tree and never blocks on its wait; NotifyLog writes only
    // through PrivateFile and the crash log's no-link rule and names no process.
    [Fact]
    public void Notifier_KillsTree_NeverBlocks_NotifyLogWritesOnlyThroughPrivateFile()
    {
        string root = RepoFiles.Root();
        string notifier = File.ReadAllText(Path.Combine(root, RealNotifierFile));
        Assert.Contains("Kill(entireProcessTree: true)", notifier, StringComparison.Ordinal);
        Assert.Contains("TimeSpan HelperTimeout = TimeSpan.FromSeconds(10);", notifier, StringComparison.Ordinal);
        Assert.DoesNotContain(".Wait(", notifier, StringComparison.Ordinal);
        Assert.DoesNotContain(".Result", notifier, StringComparison.Ordinal);
        Assert.DoesNotContain("GetAwaiter().GetResult()", notifier, StringComparison.Ordinal);

        string log = File.ReadAllText(Path.Combine(root, "src/Context.Desktop/NotifyLog.cs"));
        Assert.DoesNotMatch(@"\bProcess\b|System\.Diagnostics|\bNoteStore\b|\bDesktopActions\b|\bDesktopState\b", log);
        Assert.DoesNotMatch(@"\bConsole\.|\.Move\(|\.Delete\(|File\.Replace\(|File\.WriteAll|File\.AppendAll", log);
        Assert.Contains("PrivateFile.CreateFolder(", log, StringComparison.Ordinal);
        Assert.Contains("PrivateFile.OpenNew(", log, StringComparison.Ordinal);
        Assert.Contains("PrivateFile.Rewrite(", log, StringComparison.Ordinal);
        Assert.Contains("CrashLog.IsPlainFolder(", log, StringComparison.Ordinal);
    }

    // 178 AC-11: the title and body reach the fixed scripts only as separate arguments or environment values, the
    // programs are absolute paths started without a shell, and no script text is built from them.
    [Fact]
    public void Notifier_PassesTextOnlyAsArgumentsOrEnvironment()
    {
        string source = File.ReadAllText(Path.Combine(RepoFiles.Root(), RealNotifierFile)).ReplaceLineEndings("\n");

        Assert.Contains("mac.ArgumentList.Add(title);\n", source, StringComparison.Ordinal);
        Assert.Contains("mac.ArgumentList.Add(body);\n", source, StringComparison.Ordinal);
        Assert.Contains("windows.Environment[TitleVariable] = title;\n", source, StringComparison.Ordinal);
        Assert.Contains("windows.Environment[BodyVariable] = body;\n", source, StringComparison.Ordinal);
        Assert.Contains("\"/usr/bin/osascript\"", source, StringComparison.Ordinal);
        Assert.Contains(
            "Path.Combine(Environment.SystemDirectory, \"WindowsPowerShell\", \"v1.0\", \"powershell.exe\")",
            source,
            StringComparison.Ordinal);
        Assert.Contains("UseShellExecute = false,", source, StringComparison.Ordinal);
        Assert.Contains("\"on run argv\",", source, StringComparison.Ordinal);
        Assert.Contains("$env:\" + TitleVariable + \"", source, StringComparison.Ordinal);
        Assert.Contains("$env:\" + BodyVariable + \"", source, StringComparison.Ordinal);
        Assert.Contains("CreateTextNode(", source, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(source, @"Process\.Start\("));

        // title and body appear only in Show, the runner's Start (interface and real one) and the two arguments or
        // environment values.
        string code = Regex.Replace(
            string.Join("\n", source.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal))),
            @"""[^""\n]*""",
            "\"\"");
        Assert.Equal(6, Regex.Matches(code, @"\btitle\b").Count);
        Assert.Equal(6, Regex.Matches(code, @"\bbody\b").Count);
        Assert.DoesNotContain("Arguments =", source, StringComparison.Ordinal);
        Assert.DoesNotContain("$\"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("string.Format", source, StringComparison.Ordinal);
        Assert.DoesNotContain("string.Concat", source, StringComparison.Ordinal);
        Assert.DoesNotContain("string.Join", source, StringComparison.Ordinal);
    }

    // 178 AC-11, 945 (Decision 4): no test touches the real notifier (it would show notifications) except
    // its own test class (RealNotifier + "Tests"), which builds it only over its FakeHelperRunner; the others use
    // FakeNotifier.
    [Fact]
    public void Tests_NeverReferenceTheRealNotifier()
    {
        string root = RepoFiles.Root();
        List<string> found = [];
        foreach (string folder in new[] { "tests/Context.Tests", "tests/Context.Desktop.Tests" })
        {
            found.AddRange(RepoFiles.Sources(root, folder, ".cs", ".csproj")
                .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains(RealNotifier, StringComparison.Ordinal)));
        }

        string ownTests = "tests/Context.Desktop.Tests/" + RealNotifier + "Tests.cs";
        Assert.Equal([ownTests], found);
        string tests = File.ReadAllText(Path.Combine(root, ownTests));
        Assert.DoesNotContain("ProcessHelperRunner", tests, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"new " + RealNotifier + @"\((?!runner, )", tests);
        Assert.Contains(
            "tests/Context.Desktop.Tests/FakeNotifier.cs",
            RepoFiles.Sources(root, "tests/Context.Desktop.Tests", ".cs"));
    }

    // 282 AC-9: the bar page sets shown text only through textContent and runs no built code.
    [Fact]
    public void CommandBarScript_UsesNoHtmlOrEval()
    {
        string script = File.ReadAllText(Path.Combine(RepoFiles.Root(), CommandBarFolder, "commandbar.js"));

        Assert.DoesNotContain("innerHTML", script, StringComparison.Ordinal);
        Assert.DoesNotContain("outerHTML", script, StringComparison.Ordinal);
        Assert.DoesNotContain("insertAdjacentHTML", script, StringComparison.Ordinal);
        Assert.DoesNotContain("document.write", script, StringComparison.Ordinal);
        Assert.DoesNotMatch(new Regex(@"\beval\s*\(", RegexOptions.CultureInvariant), script);
        Assert.DoesNotContain("new Function", script, StringComparison.Ordinal);
        Assert.Contains("textContent", script, StringComparison.Ordinal);
    }

    // 282 AC-9: the bar page is local-only: a strict CSP and its one script.
    [Fact]
    public void CommandBarPage_HasTheCspAndOneLocalScript()
    {
        string root = RepoFiles.Root();
        string page = File.ReadAllText(Path.Combine(root, CommandBarFolder, "commandbar.html"));

        Assert.Contains(
            "content=\"default-src 'none'; script-src 'self'; style-src 'self'; base-uri 'none'; form-action 'none'\"",
            page,
            StringComparison.Ordinal);
        Assert.Single(Regex.Matches(page, "<script", RegexOptions.CultureInvariant));
        Assert.Contains("<script src=\"commandbar.js\"></script>", page, StringComparison.Ordinal);
        Assert.DoesNotContain("http", page.Replace("http-equiv", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(
            ["commandbar.css", "commandbar.html", "commandbar.js"],
            Directory.GetFiles(Path.Combine(root, CommandBarFolder)).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    // 282: the bar window serves only its three files.
    [Theory]
    [InlineData("ctxbar://localhost/commandbar.html", "commandbar.html")]
    [InlineData("ctxbar://localhost/commandbar.js?v=1", "commandbar.js")]
    [InlineData("ctxbar://localhost/commandbar.css#x", "commandbar.css")]
    [InlineData("ctxbar://localhost/../appsettings.json", null)]
    [InlineData("ctxbar://localhost/index.html", null)]
    [InlineData("ctxbar://localhost/commandbar/commandbar.js", null)]
    [InlineData("ctxbar://evil/commandbar.js", null)]
    [InlineData("https://localhost/commandbar.js", null)]
    [InlineData("ctxbar://localhost/COMMANDBAR.JS", null)]
    public void CommandBarWindow_ServesOnlyItsFiles(string url, string? file)
    {
        Assert.Equal(file, PhotinoCommandBarWindow.FileFor(url));
    }

    // 134 AC-9: the launcher passes the path as FileName through the shell, with no arguments.
    [Fact]
    public void Launcher_UsesShellExecuteWithThePathOnly()
    {
        string source = File.ReadAllText(Path.Combine(RepoFiles.Root(), RealLauncherFile));

        Assert.Contains("FileName = path,", source, StringComparison.Ordinal);
        Assert.Contains("UseShellExecute = true,", source, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(source, @"Process\.Start\("));
        Assert.DoesNotContain("Arguments", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ArgumentList", source, StringComparison.Ordinal);
    }

    // 354: the URL launcher passes only the checked URI's AbsoluteUri as FileName through the shell, with no arguments.
    [Fact]
    public void UrlLauncher_UsesShellExecuteWithTheAbsoluteUriOnly()
    {
        string source = File.ReadAllText(Path.Combine(RepoFiles.Root(), RealUrlLauncherFile));

        Assert.Contains("FileName = uri.AbsoluteUri,", source, StringComparison.Ordinal);
        Assert.Contains("UseShellExecute = true,", source, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(source, @"Process\.Start\("));
        Assert.DoesNotContain("Arguments", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ArgumentList", source, StringComparison.Ordinal);
    }

    // 354: the real URL launcher is named only by itself and Program.cs, no test names it (tests use FakeUrlLauncher),
    // and only DesktopActions calls Open on a URL launcher.
    [Fact]
    public void UrlLauncher_NamedOnlyInItselfAndProgram_NeverInTests()
    {
        string root = RepoFiles.Root();
        List<string> named = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor")
            .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains(RealUrlLauncher, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.Equal([ProgramFile, RealUrlLauncherFile], named);

        List<string> inTests = [];
        foreach (string folder in new[] { "tests/Context.Tests", "tests/Context.Desktop.Tests" })
        {
            inTests.AddRange(RepoFiles.Sources(root, folder, ".cs", ".csproj")
                .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains(RealUrlLauncher, StringComparison.Ordinal)));
        }

        Assert.True(inTests.Count == 0, "Tests name the real URL launcher: " + string.Join(", ", inTests));
        Assert.Contains("tests/Context.Desktop.Tests/FakeUrlLauncher.cs", RepoFiles.Sources(root, "tests/Context.Desktop.Tests", ".cs"));

        List<string> opening = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor")
            .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains("urlLauncher.Open(", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(["src/Context.Desktop/DesktopActions.cs"], opening);
    }

    // 354 AC-9: a link in the editor is the accent colour and keeps its underline, and --accent-strong reaches 4.5:1 on
    // the editor background in the light and both dark theme blocks.
    [Fact]
    public void Css_EditorLinks_AccentColourReadable()
    {
        string desktop = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder);
        foreach (string css in new[] { Path.Combine(desktop, "editor", "src", "editor.css"), Path.Combine(desktop, "wwwroot", "editor", "editor.css") })
        {
            string link = ThemeBlock(File.ReadAllText(css), ".note-editor-body .link {");
            Assert.Contains("color: var(--accent-strong);", link, StringComparison.Ordinal);
            Assert.Contains("text-decoration: underline;", link, StringComparison.Ordinal);
        }

        string app = File.ReadAllText(Path.Combine(desktop, "wwwroot", "app.css"));
        foreach (string theme in new[] { ThemeBlock(app, ":root {"), ThemeBlock(app, "@media (prefers-color-scheme: dark) {"), ThemeBlock(app, ":root[data-theme=\"dark\"] {") })
        {
            double ratio = Contrast(Colour(theme, "--accent-strong"), Colour(theme, "--background"));
            Assert.True(ratio >= 4.5, $"--accent-strong on --background: {ratio:F2}");
        }
    }

    // 518 AC-9: no test names the real front windows (they would call Win32 or Photino); tests use FakeFrontWindow.
    [Fact]
    public void Tests_NeverReferenceTheRealFrontWindows()
    {
        string root = RepoFiles.Root();
        List<string> found = [];
        foreach (string folder in new[] { "tests/Context.Tests", "tests/Context.Desktop.Tests" })
        {
            found.AddRange(RepoFiles.Sources(root, folder, ".cs", ".csproj")
                .Where(f =>
                {
                    string text = File.ReadAllText(Path.Combine(root, f));
                    return text.Contains(RealWindowsFront, StringComparison.Ordinal)
                        || text.Contains(RealPhotinoFront, StringComparison.Ordinal);
                }));
        }

        Assert.True(found.Count == 0, "Tests name the real front windows: " + string.Join(", ", found));
        Assert.Contains("tests/Context.Desktop.Tests/FakeFrontWindow.cs", RepoFiles.Sources(root, "tests/Context.Desktop.Tests", ".cs"));
    }

    // 518 AC-10: off Windows the front window makes exactly job 315's Photino calls: SetMinimized(false) when
    // Minimized, then SetTopMost(true) and SetTopMost(false); its raise always succeeds and it never flashes.
    [Fact]
    public void FrontWindowOffWindows_MakesTodaysPhotinoCalls()
    {
        string root = RepoFiles.Root();
        string front = File.ReadAllText(Path.Combine(root, RealPhotinoFrontFile));

        Assert.Equal(
            ["Minimized", "Invoke", "SetMinimized", "SetTopMost", "SetTopMost"],
            Regex.Matches(front, @"\bwindow\.(\w+)").Select(match => match.Groups[1].Value).ToArray());
        Assert.Contains("public bool IsMinimized => window.Minimized;", front, StringComparison.Ordinal);
        Assert.Contains("public void Restore() => window.SetMinimized(false);", front, StringComparison.Ordinal);
        Assert.Matches(
            @"public bool Raise\(\)\s*\{\s*window\.SetTopMost\(true\);\s*window\.SetTopMost\(false\);\s*return true;\s*\}",
            front);
        Assert.Matches(@"public void Flash\(\)\s*\{\s*//[^\n]*\s*\}", front);
        Assert.DoesNotContain("DllImport", front, StringComparison.Ordinal);
    }

    // 134 AC-9: no test touches the real launcher (it would open apps); tests use FakeNoteLauncher.
    [Fact]
    public void Tests_NeverReferenceTheRealLauncher()
    {
        string root = RepoFiles.Root();
        List<string> found = [];
        foreach (string folder in new[] { "tests/Context.Tests", "tests/Context.Desktop.Tests" })
        {
            found.AddRange(RepoFiles.Sources(root, folder, ".cs", ".csproj")
                .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains(RealLauncher, StringComparison.Ordinal)));
        }

        Assert.True(found.Count == 0, "Tests name the real launcher: " + string.Join(", ", found));
        Assert.Contains(
            "tests/Context.Desktop.Tests/FakeNoteLauncher.cs",
            RepoFiles.Sources(root, "tests/Context.Desktop.Tests", ".cs"));
    }

    // 136 AC-10, 217 AC-8: native calls live only in the macOS key store and the Outlook COM source (334: and the
    // Windows session end watcher); JournalDirectory verifies its open handles, and editor removals and sealed copies
    // use the verified directory.
    [Fact]
    public void Sources_HaveNativeCallsOnlyInTheMacStore()
    {
        string root = RepoFiles.Root();
        string[] native = ["DllImport", "LibraryImport", "extern "];
        List<string> found = RepoFiles.Sources(root, "src", ".cs", ".razor")
            .Where(f => native.Any(n => File.ReadAllText(Path.Combine(root, f)).Contains(n, StringComparison.Ordinal)))
            .ToList();

        Assert.Equal(
            new[]
            {
                RealHotkeyFile, RealMacStoreFile, RealOutlookFile, RealSessionWatcherFile, RealMacProStoreFile,
                RealWindowsProStoreFile, JournalFile, RealDockIconFile, WindowFrameFile, RealWindowsFrontFile,
                RegularFileFile, RealMacPdfFile, RealWindowsPdfFile, MacAppBundleFile, MacAppQuitFile,
                "src/Context.Desktop/ParentConsole.cs",
            }.Order(StringComparer.Ordinal),
            found.Order(StringComparer.Ordinal));

        // 920: Core's regular-file open calls only libc's open, fstat (or statx on Linux) and flock.
        string regular = File.ReadAllText(Path.Combine(root, RegularFileFile));
        Assert.Equal(["flock", "fstat", "fstat$INODE64", "open", "statx"],
            Regex.Matches(regular, @"\[DllImport\(""libc"", EntryPoint = ""([\w$]+)""").Select(match => match.Groups[1].Value).Distinct()
                .Order(StringComparer.Ordinal));
        Assert.Equal(
            Regex.Matches(regular, @"\bextern\b").Count,
            Regex.Matches(regular, @"\[DllImport\(""libc"", EntryPoint = ""[\w$]+"", SetLastError = true\)\]\s*private static extern").Count);

        // 1173: the refusal's terminal joins its parent's console and does nothing else.
        string console = File.ReadAllText(Path.Combine(root, "src/Context.Desktop/ParentConsole.cs"));
        Assert.Single(Regex.Matches(console, @"\bextern\b"));
        Assert.Single(Regex.Matches(console, "DllImport"));
        Assert.Contains("[DllImport(\"kernel32.dll\", ExactSpelling = true, EntryPoint = \"AttachConsole\")]", console, StringComparison.Ordinal);
        Assert.Contains("[SupportedOSPlatform(\"windows\")]", console, StringComparison.Ordinal);

        // 1066: the bundle check calls only libc's access, which changes nothing.
        string bundle = File.ReadAllText(Path.Combine(root, MacAppBundleFile));
        Assert.Single(Regex.Matches(bundle, @"\bextern\b"));
        Assert.Contains("[DllImport(\"libc\", EntryPoint = \"access\", SetLastError = true)]", bundle, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\b(File|Directory)\.", bundle);

        // 1066: the quit observer calls only the Objective-C runtime and libc's alarm, and asks AppKit only for the
        // notification; it can't quit or restart the app.
        string quit = File.ReadAllText(Path.Combine(root, MacAppQuitFile));
        Assert.Equal(
            ["alarm", "class_addMethod", "objc_allocateClassPair", "objc_getClass", "objc_msgSend", "objc_registerClassPair", "sel_registerName"],
            Regex.Matches(quit, @"EntryPoint = ""(\w+)""").Select(match => match.Groups[1].Value).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(
            Regex.Matches(quit, @"\bextern\b").Count,
            Regex.Matches(quit, @"\[DllImport\((?:ObjC|""libc""), EntryPoint = ""\w+""\)\]\s*(?:\[return: [^\]]+\]\s*)?private static extern").Count);
        Assert.Contains("private const string ObjC = \"/usr/lib/libobjc.A.dylib\";", quit, StringComparison.Ordinal);
        Assert.Equal(
            ["addObserver:selector:name:object:", "contextWillTerminate:", "defaultCenter", "new", "stringWithUTF8String:"],
            Regex.Matches(quit, @"RegisterSelector\(""([^""]+)""\)").Select(match => match.Groups[1].Value).Order(StringComparer.Ordinal));

        // 518: the front window calls only user32's restore, raise, flash and foreground-grant entry points.
        string front = File.ReadAllText(Path.Combine(root, RealWindowsFrontFile));
        Assert.Equal(
            ["AllowSetForegroundWindow", "FlashWindowEx", "GetForegroundWindow", "IsIconic", "SetForegroundWindow", "ShowWindow"],
            Regex.Matches(front, @"EntryPoint = ""(\w+)""").Select(match => match.Groups[1].Value).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(
            Regex.Matches(front, @"\bextern\b").Count,
            Regex.Matches(front, @"\[DllImport\(""user32\.dll"", ExactSpelling = true, EntryPoint = ""\w+""\)\]\s*(?:\[return: [^\]]+\]\s*)?private static extern").Count);
        Assert.Contains("[SupportedOSPlatform(\"windows\")]", front, StringComparison.Ordinal);

        // 663: the Dock icon calls only the Objective-C runtime's class and selector lookups and objc_msgSend.
        string dock = File.ReadAllText(Path.Combine(root, RealDockIconFile));
        Assert.Equal(
            ["objc_getClass", "objc_msgSend", "sel_registerName"],
            Regex.Matches(dock, @"EntryPoint = ""(\w+)""").Select(match => match.Groups[1].Value).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(
            Regex.Matches(dock, @"\bextern\b").Count,
            Regex.Matches(dock, @"\[DllImport\(ObjC, EntryPoint = ""\w+""\)\]\s*private static extern").Count);
        Assert.Contains("private const string ObjC = \"/usr/lib/libobjc.A.dylib\";", dock, StringComparison.Ordinal);

        // #339: the macOS PDF renderer calls only the Objective-C runtime, the Windows one only WebView2's loader.
        string macPdf = File.ReadAllText(Path.Combine(root, RealMacPdfFile));
        Assert.Equal(
            ["class_addMethod", "objc_allocateClassPair", "objc_getClass", "objc_msgSend", "objc_registerClassPair", "sel_registerName"],
            Regex.Matches(macPdf, @"EntryPoint = ""(\w+)""").Select(match => match.Groups[1].Value).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(
            Regex.Matches(macPdf, @"\bextern\b").Count,
            Regex.Matches(macPdf, @"\[DllImport\(ObjC, EntryPoint = ""\w+""\)\]\s*(?:\[return: [^\]]+\]\s*)?private static extern").Count);
        Assert.Contains("private const string ObjC = \"/usr/lib/libobjc.A.dylib\";", macPdf, StringComparison.Ordinal);
        string windowsPdf = File.ReadAllText(Path.Combine(root, RealWindowsPdfFile));
        Assert.Single(Regex.Matches(windowsPdf, @"\bextern\b"));
        Assert.Contains(
            "[DllImport(\"WebView2Loader.dll\", EntryPoint = \"CreateCoreWebView2EnvironmentWithOptions\", ExactSpelling = true)]",
            windowsPdf,
            StringComparison.Ordinal);

        // 836: the window frame reads only the window's rects and DPI, and asks AppKit one class method.
        string frame = File.ReadAllText(Path.Combine(root, WindowFrameFile));
        Assert.Equal(
            ["GetClientRect", "GetDpiForWindow", "GetWindowRect", "objc_getClass", "objc_msgSend", "objc_msgSend_stret", "sel_registerName"],
            Regex.Matches(frame, @"EntryPoint = ""(\w+)""").Select(match => match.Groups[1].Value).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(
            Regex.Matches(frame, @"\bextern\b").Count,
            Regex.Matches(frame, @"\[DllImport\((?:ObjC|""user32\.dll"")[^\]]*EntryPoint = ""\w+""\)\]\s*(?:\[return: [^\]]+\]\s*)?private static extern").Count);
        Assert.Equal(
            ["frameRectForContentRect:styleMask:"],
            Regex.Matches(frame, @"RegisterSelector\(""([^""]+)""\)").Select(match => match.Groups[1].Value).ToArray());
        string journal = File.ReadAllText(Path.Combine(root, JournalFile));
        Assert.Equal(["CreateDirectoryW", "CreateFileW", "FGetAttrList", "GetAttrListBulk", "GetDirectoryInformation", "GetFileInformationByHandleEx",
            "GetFileType", "GetFinalPathNameByHandleW", "LinuxRenameAt", "MacArmCreateAt", "MacRenameAt", "NtOpenFile",
            "NtSetInformationFile", "SetFileInformationByHandle", "Statx", "UnixCreateAt", "UnixMakeDirectoryAt", "UnixOpen", "UnixOpenAt", "UnixUnlinkAt"],
            Regex.Matches(journal, @"\bextern\s+\w+\s+(\w+)\(").Select(match => match.Groups[1].Value).Order(StringComparer.Ordinal));
    }

    // 260 AC-10, AC-11: the real area picker and hotkey are named only by themselves and Program.cs, which picks them
    // on macOS only.
    [Theory]
    [InlineData(RealScreenCapture, RealScreenCaptureFile, "return new " + RealScreenCapture + "(root);")]
    [InlineData(RealHotkey, RealHotkeyFile, "return new " + RealHotkey + "(keyCode, modifiers, id);")]
    [InlineData(RealDockIcon, RealDockIconFile, "return new " + RealDockIcon + "(window, layers);")]
    public void Sources_NameTheScreenshotPartsOnlyInThemselvesAndProgram(string name, string file, string made)
    {
        string root = RepoFiles.Root();
        List<string> found = RepoFiles.Sources(root, "src", ".cs", ".razor")
            .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains(name, StringComparison.Ordinal))
            .ToList();

        Assert.Equal(new[] { file, ProgramFile }.Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));
        string program = File.ReadAllText(Path.Combine(root, ProgramFile));
        Assert.Single(Regex.Matches(program, @"\bnew " + name + @"\b"));
        Assert.Matches(@"if \(OperatingSystem\.IsMacOS\(\)\)\s*\{\s*" + Regex.Escape(made), program);
    }

    // 663 AC-10: the real window icon is named only by itself and Program.cs, which makes it once, as the branch after
    // the Dock icon's macOS branch.
    [Fact]
    public void Sources_NameTheWindowIconOnlyInItselfAndProgram()
    {
        string root = RepoFiles.Root();
        List<string> found = RepoFiles.Sources(root, "src", ".cs", ".razor")
            .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains(RealWindowIcon, StringComparison.Ordinal))
            .ToList();

        Assert.Equal(new[] { RealWindowIconFile, ProgramFile }.Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));
        string program = File.ReadAllText(Path.Combine(root, ProgramFile));
        Assert.Single(Regex.Matches(program, @"\bnew " + RealWindowIcon + @"\b"));
        // Job 666: the icon file goes to the app folder's .desktop, next to the open requests, whatever graph is open.
        Assert.Contains("RunningIcon(appFolder, () => window, AppIcon.Layers(AppContext.BaseDirectory))", program, StringComparison.Ordinal);
        Assert.Matches(
            @"if \(OperatingSystem\.IsMacOS\(\)\)\s*\{\s*return new " + RealDockIcon + @"\(window, layers\);\s*\}\s*return new "
                + RealWindowIcon + @"\(root, OperatingSystem\.IsWindows\(\), window, layers\);",
            program);
    }

    // 663 AC-10: no test names the real running icons (they would change the Dock or write the icon file); tests use
    // FakeAppIcon.
    [Fact]
    public void Tests_NeverReferenceTheRealRunningIcons()
    {
        string root = RepoFiles.Root();
        List<string> found = [];
        foreach (string folder in new[] { "tests/Context.Tests", "tests/Context.Desktop.Tests" })
        {
            found.AddRange(RepoFiles.Sources(root, folder, ".cs", ".csproj")
                .Where(f =>
                {
                    string text = File.ReadAllText(Path.Combine(root, f));
                    return text.Contains(RealDockIcon, StringComparison.Ordinal)
                        || text.Contains(RealWindowIcon, StringComparison.Ordinal);
                }));
        }

        Assert.True(found.Count == 0, "Tests name the real running icons: " + string.Join(", ", found));
    }

    // 663 AC-10: the window icon writes only a new temp file through PrivateFile and moves it over app-icon.* in
    // <app folder>/.desktop; no source that names an Assets folder writes a file.
    [Fact]
    public void Sources_WindowIconWritesOnlyUnderDesktop_AndNothingWritesToAssets()
    {
        string root = RepoFiles.Root();
        string icon = File.ReadAllText(Path.Combine(root, RealWindowIconFile));

        Assert.Equal(
            ["File.Delete", "File.Exists", "File.Move", "PrivateFile.CreateFolder", "PrivateFile.Write"],
            Regex.Matches(icon, @"\b(File|PrivateFile|Directory)\.(\w+)\(").Select(m => m.Groups[1].Value + "." + m.Groups[2].Value)
                .Distinct().Order(StringComparer.Ordinal));
        Assert.Contains("folder = Path.Combine(root, DesktopRequest.FolderName);", icon, StringComparison.Ordinal);
        Assert.Contains("string path = Path.Combine(folder, windows ? \"app-icon.ico\" : \"app-icon.png\");", icon, StringComparison.Ordinal);
        Assert.Contains("string temp = Path.Combine(folder, $\".app-icon.{Guid.NewGuid():N}.tmp\");", icon, StringComparison.Ordinal);
        Assert.Contains("File.Move(temp, path, overwrite: true);", icon, StringComparison.Ordinal);
        Assert.DoesNotContain("Assets", icon, StringComparison.Ordinal);

        string[] writes = ["File.Write", "File.Move", "File.Copy", "File.Create", "PrivateFile.", "new FileStream(", "File.Open"];
        List<string> assetWriters = RepoFiles.Sources(root, "src", ".cs", ".razor")
            .Where(f =>
            {
                string text = File.ReadAllText(Path.Combine(root, f));
                return text.Contains("\"Assets\"", StringComparison.Ordinal) && writes.Any(w => text.Contains(w, StringComparison.Ordinal));
            })
            .ToList();
        Assert.True(assetWriters.Count == 0, "Sources name Assets and write files: " + string.Join(", ", assetWriters));
    }

    // 260 AC-11: no test names the real area picker or hotkey (they would open the screen picker or register a
    // system-wide key); tests use FakeScreenCapture and FakeGlobalHotkey.
    [Fact]
    public void Tests_NeverReferenceTheRealScreenshotParts()
    {
        string root = RepoFiles.Root();
        List<string> found = [];
        foreach (string folder in new[] { "tests/Context.Tests", "tests/Context.Desktop.Tests" })
        {
            found.AddRange(RepoFiles.Sources(root, folder, ".cs", ".csproj")
                .Where(f =>
                {
                    string text = File.ReadAllText(Path.Combine(root, f));
                    return text.Contains(RealScreenCapture, StringComparison.Ordinal)
                        || text.Contains(RealHotkey, StringComparison.Ordinal);
                }));
        }

        Assert.True(found.Count == 0, "Tests name the real screenshot parts: " + string.Join(", ", found));
    }

    // 260: the area picker runs only the fixed screencapture program with fixed arguments and an app-made temp path,
    // without a shell.
    [Fact]
    public void ScreenCapture_RunsAFixedProgramWithoutAShell()
    {
        string source = File.ReadAllText(Path.Combine(RepoFiles.Root(), RealScreenCaptureFile));

        Assert.Contains("\"/usr/sbin/screencapture\"", source, StringComparison.Ordinal);
        Assert.Contains("UseShellExecute = false", source, StringComparison.Ordinal);
        Assert.Contains("\"-i\", \"-x\", temp", source, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(source, @"\bnew ProcessStartInfo\b"));
    }

    // 217 AC-8: the Outlook COM source is named only by itself and Program.cs, which picks it on Windows.
    [Fact]
    public void Sources_NameTheOutlookSourceOnlyInItselfAndProgram()
    {
        string root = RepoFiles.Root();
        List<string> found = RepoFiles.Sources(root, "src", ".cs", ".razor")
            .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains(RealOutlook, StringComparison.Ordinal))
            .ToList();

        Assert.Equal([RealOutlookFile, ProgramFile], found.Order(StringComparer.Ordinal));
        string program = File.ReadAllText(Path.Combine(root, ProgramFile));
        Assert.Contains("return new " + RealOutlook + "();", program, StringComparison.Ordinal);
        Assert.Contains("return new UnsupportedOutlookSource();", program, StringComparison.Ordinal);
        Assert.Contains("OperatingSystem.IsWindows()", program, StringComparison.Ordinal);
    }

    // 217 AC-8: no test touches the real Outlook source (it would talk to COM); tests use FakeOutlookSource.
    // 311: the one exception is the real source's own test file, which names only ReadAppointment, ReadStart and
    // KindOf (they touch no COM), never the constructor or a read that attaches. 1004: and ReadFlagged; 1171:
    // and ReadMonth.
    [Fact]
    public void Tests_NeverReferenceTheRealOutlookSource()
    {
        string root = RepoFiles.Root();
        const string Allowed = "tests/Context.Desktop.Tests/" + RealOutlook + "Tests.cs";
        List<string> found = [];
        foreach (string folder in new[] { "tests/Context.Tests", "tests/Context.Desktop.Tests" })
        {
            found.AddRange(RepoFiles.Sources(root, folder, ".cs", ".csproj")
                .Where(f => f != Allowed)
                .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains(RealOutlook, StringComparison.Ordinal)));
        }

        Assert.True(found.Count == 0, "Tests name the real Outlook source: " + string.Join(", ", found));
        string allowed = File.ReadAllText(Path.Combine(root, Allowed));
        string[] members = Regex.Matches(allowed, @"\b" + RealOutlook + @"\b(\s*\.\s*(\w+))?")
            .Select(m => m.Groups[2].Success ? m.Groups[2].Value : "(bare)")
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(["KindOf", "ReadAppointment", "ReadFlagged", "ReadMonth", "ReadStart"], members);
        Assert.Contains(
            "tests/Context.Desktop.Tests/FakeOutlookSource.cs",
            RepoFiles.Sources(root, "tests/Context.Desktop.Tests", ".cs"));
    }

    // 217 AC-8: the Outlook source only attaches to a running Outlook (GetActiveObject) and never starts one or
    // writes to it. 660: Display( is allowed once, in OpenMail (OutlookSource_DisplaysOnlyAFoundMailInOpenMail); 1004:
    // once more, in OpenMailById.
    [Theory]
    [InlineData("Activator.CreateInstance")]
    [InlineData("CoCreateInstance")]
    [InlineData(".Save(")]
    [InlineData(".Send(")]
    [InlineData(".Delete(")]
    [InlineData(".Move(")]
    [InlineData("CreateItem")]
    public void OutlookSource_AttachesOnlyAndNeverWrites(string forbidden)
    {
        string source = File.ReadAllText(Path.Combine(RepoFiles.Root(), RealOutlookFile));

        Assert.DoesNotContain(forbidden, source, StringComparison.Ordinal);
        Assert.Contains("GetActiveObject(", source, StringComparison.Ordinal);
        Assert.Contains("CLSIDFromProgID(", source, StringComparison.Ordinal);
        Assert.Contains("Marshal.FinalReleaseComObject(", source, StringComparison.Ordinal);
        Assert.Contains("[SupportedOSPlatform(\"windows\")]", source, StringComparison.Ordinal);
    }

    // 217 AC-8: the Outlook source reads no HTML body and no recipients, and never asks a folder for its Count.
    // 286 AC-11: the plain Body is allowed only as the Mail digest's capped read (OutlookSource_ReadsBodyOnlyCapped).
    // 483 AC-6: the attendee name lists are allowed (OutlookSource_ReadsPeopleOnlyAfterPrivateCheck); Recipients is not.
    [Theory]
    [InlineData("HTMLBody")]
    [InlineData("Recipients")]
    [InlineData("SenderEmailAddress")]
    [InlineData("Attachments")]
    [InlineData(".Count")]
    public void OutlookSource_ReadsNoBodyOrRecipients(string forbidden)
    {
        string source = File.ReadAllText(Path.Combine(RepoFiles.Root(), RealOutlookFile));

        Assert.DoesNotContain(forbidden, source, StringComparison.Ordinal);
    }

    // 223 AC-3, 286 AC-11: the Outlook source reads no sender, no received time and no Inbox folder outside the
    // Mail digest's two mail methods (comments aside), and those read only the listed fields. 660: OpenMail and its
    // IsSender sit between RecentMail and Attach, so they count as mail methods here. 1004: so do FlaggedMail,
    // OpenMailById and ReadFlagged.
    [Theory]
    [InlineData("SenderName")]
    [InlineData("ReceivedTime")]
    [InlineData("InboxFolder")]
    [InlineData("Inbox")]
    public void OutlookSource_ReadsMailOnlyInTheMailMethods(string name)
    {
        string source = File.ReadAllText(Path.Combine(RepoFiles.Root(), RealOutlookFile)).ReplaceLineEndings("\n");
        string recent = Between(source, "public OutlookRead<MailMessage> RecentMail(", "// The running Outlook");
        string read = Between(source, "private static MailMessage? ReadMail(", "// A wall-clock time");
        string rest = source.Replace(recent, string.Empty, StringComparison.Ordinal).Replace(read, string.Empty, StringComparison.Ordinal);
        string code = string.Join('\n', rest.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));

        Assert.DoesNotContain(name, code, StringComparison.Ordinal);
        Assert.Contains(name, recent + read, StringComparison.Ordinal);
    }

    // 286 AC-11: the mail read asks each item for exactly these properties, and nothing else.
    [Fact]
    public void OutlookSource_ReadMail_ReadsOnlyTheListedFields()
    {
        string source = File.ReadAllText(Path.Combine(RepoFiles.Root(), RealOutlookFile)).ReplaceLineEndings("\n");
        string read = Between(source, "private static MailMessage? ReadMail(", "// A wall-clock time");

        string[] names = [.. Regex.Matches(read, @"\bitem\.(\w+)").Select(m => m.Groups[1].Value).Distinct()];

        Assert.Equal(["Sensitivity", "Subject", "SenderName", "ReceivedTime", "MessageClass", "Body"], names);
    }

    // 286 AC-11: the plain Body is read in the mail read and cut to MailDigest.MaxBodyLength right after. 986: it is
    // read once more, in HasTeamsLink, cut to TeamsLink.MaxScan right after, keeping only a bool; HasTeamsLink is
    // called only in ReadAppointment, after its private check. Nowhere else names Body.
    [Fact]
    public void OutlookSource_ReadsBodyOnlyCapped()
    {
        string source = File.ReadAllText(Path.Combine(RepoFiles.Root(), RealOutlookFile)).ReplaceLineEndings("\n");
        string read = Between(source, "private static MailMessage? ReadMail(", "// A wall-clock time");
        string teams = Between(source, "private static bool HasTeamsLink(", "private static MailMessage? ReadMail(");
        string appointment = Between(source, "internal static Appointment? ReadAppointment(", "private static string? ReadUid(");

        Assert.Equal(2, Regex.Matches(source, @"\bBody\b").Count);
        Assert.Single(Regex.Matches(read, @"\bBody\b"));
        int body = read.IndexOf("item.Body", StringComparison.Ordinal);
        int cap = read.IndexOf("body.Length > MailDigest.MaxBodyLength", StringComparison.Ordinal);
        int cut = read.IndexOf("body = body[..keep]", StringComparison.Ordinal);
        Assert.True(body >= 0 && cap > body && cut > cap);
        Assert.Equal(4000, MailDigest.MaxBodyLength);

        Assert.Single(Regex.Matches(teams, @"\bBody\b"));
        int teamsBody = teams.IndexOf("item.Body", StringComparison.Ordinal);
        int teamsCap = teams.IndexOf("text.Length > TeamsLink.MaxScan", StringComparison.Ordinal);
        int teamsCut = teams.IndexOf("text = text[..TeamsLink.MaxScan]", StringComparison.Ordinal);
        int answer = teams.IndexOf("return TeamsLink.Has(text);", StringComparison.Ordinal);
        Assert.True(teamsBody >= 0 && teamsCap > teamsBody && teamsCut > teamsCap && answer > teamsCut);
        Assert.Equal(65536, TeamsLink.MaxScan);

        Assert.Equal(2, Regex.Matches(source, @"\bHasTeamsLink\(").Count);
        Assert.Single(Regex.Matches(appointment, @"\bHasTeamsLink\("));
        int isPrivate = appointment.IndexOf("OutlookSensitivity.IsPrivate(", StringComparison.Ordinal);
        Assert.True(isPrivate >= 0 && appointment.IndexOf("HasTeamsLink(item)", StringComparison.Ordinal) > isPrivate);
    }

    // 286 AC-11: the mail read never writes, sends, deletes, moves or shows an item. 660: only OpenMail shows one
    // (OutlookSource_DisplaysOnlyAFoundMailInOpenMail).
    [Theory]
    [InlineData(".Save(")]
    [InlineData(".Send(")]
    [InlineData(".Delete(")]
    [InlineData(".Move(")]
    [InlineData("HTMLBody")]
    [InlineData("Recipients")]
    [InlineData("SenderEmailAddress")]
    public void OutlookSource_MailRead_StillRefuses(string forbidden)
    {
        string source = File.ReadAllText(Path.Combine(RepoFiles.Root(), RealOutlookFile));

        Assert.DoesNotContain(forbidden, source, StringComparison.Ordinal);
    }

    // 660: a note's mail source is shown with Display(), once in OpenMail, after IsSender matched; IsSender reads each
    // item's Sensitivity first, skips private items, then reads only SenderName; the Restrict filter holds only times,
    // never the sender. 1004 AC-9: the one other Display() is in OpenMailById, after its private check, on the item
    // GetItemFromID found.
    [Fact]
    public void OutlookSource_DisplaysOnlyAFoundMailInOpenMail()
    {
        string source = File.ReadAllText(Path.Combine(RepoFiles.Root(), RealOutlookFile)).ReplaceLineEndings("\n");
        string open = Between(source, "public OutlookRead<bool> OpenMail(", "// Sensitivity first");
        string match = Between(source, "private static bool IsSender(", "// The running Outlook");
        string byId = Between(source, "public OutlookRead<bool> OpenMailById(", "internal static FlaggedMail? ReadFlagged(");

        Assert.Equal(2, Regex.Matches(source, @"\.Display\(").Count);
        Assert.Single(Regex.Matches(open, @"\.Display\("));
        Assert.Single(Regex.Matches(byId, @"\.Display\("));
        int found = byId.IndexOf("ns.GetItemFromID(entryId)", StringComparison.Ordinal);
        int byIdPrivate = byId.IndexOf("OutlookSensitivity.IsPrivate(", StringComparison.Ordinal);
        Assert.True(found >= 0 && byIdPrivate > found && byId.IndexOf("item.Display()", StringComparison.Ordinal) > byIdPrivate);
        Assert.Equal(["Sensitivity", "Display"], [.. Regex.Matches(byId, @"\bitem\.(\w+)").Select(m => m.Groups[1].Value).Distinct()]);
        int check = open.IndexOf("IsSender(item, wanted)", StringComparison.Ordinal);
        Assert.True(check >= 0 && open.IndexOf("item.Display()", StringComparison.Ordinal) > check);
        Assert.Contains("restricted.GetFirst()", open, StringComparison.Ordinal);
        Assert.DoesNotContain("item.Body", open + match, StringComparison.Ordinal);
        string filter = open.Split('\n').Single(l => l.Contains("string filter =", StringComparison.Ordinal));
        Assert.DoesNotContain("sender", filter, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("wanted", filter, StringComparison.Ordinal);

        string[] names = [.. Regex.Matches(match, @"\bitem\.(\w+)").Select(m => m.Groups[1].Value).Distinct()];
        Assert.Equal(["Sensitivity", "SenderName"], names);
        int sensitivity = match.IndexOf("item.Sensitivity", StringComparison.Ordinal);
        int isPrivate = match.IndexOf("OutlookSensitivity.IsPrivate(", StringComparison.Ordinal);
        Assert.True(sensitivity >= 0 && isPrivate > sensitivity && match.IndexOf("item.SenderName", StringComparison.Ordinal) > isPrivate);
    }

    // 1004 AC-9: the flagged read asks each item for exactly these properties, Sensitivity first and checked before
    // the rest; FlaggedMail reads only the Inbox through the fixed Restrict filter; nothing changes a flag.
    [Fact]
    public void OutlookSource_ReadFlagged_ReadsOnlyTheListedFieldsSensitivityFirst()
    {
        string source = File.ReadAllText(Path.Combine(RepoFiles.Root(), RealOutlookFile)).ReplaceLineEndings("\n");
        string read = Between(source, "internal static FlaggedMail? ReadFlagged(", "public OutlookRead<bool> OpenMail(");
        string flagged = Between(source, "public OutlookRead<FlaggedMail> FlaggedMail(", "public OutlookRead<bool> OpenMailById(");

        string[] names = [.. Regex.Matches(read, @"\bitem\.(\w+)").Select(m => m.Groups[1].Value).Distinct()];
        Assert.Equal(["Sensitivity", "EntryID", "Subject", "SenderName", "ReceivedTime"], names);
        int sensitivity = read.IndexOf("item.Sensitivity", StringComparison.Ordinal);
        int check = read.IndexOf("OutlookSensitivity.IsPrivate(", StringComparison.Ordinal);
        Assert.True(sensitivity >= 0 && check > sensitivity && read.IndexOf("item.EntryID", StringComparison.Ordinal) > check);
        Assert.Equal(sensitivity, read.IndexOf("item.", StringComparison.Ordinal));
        Assert.DoesNotMatch(@"\bBody\b", read + flagged);
        Match only = Assert.Single(Regex.Matches(read, @"\bcatch\b[^\n]*"));
        Assert.DoesNotContain("COMException", only.Value, StringComparison.Ordinal);

        Assert.Contains("const string Filter = \"[FlagStatus] = 2\";", flagged, StringComparison.Ordinal);
        Assert.Contains("items.Restrict(Filter)", flagged, StringComparison.Ordinal);
        Assert.Contains("const int InboxFolder = 6;", flagged, StringComparison.Ordinal);
        Assert.Contains("Math.Clamp(max, 0, MaxMails)", flagged, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(flagged, @"\bReadFlagged\("));
        Assert.Equal(2, Regex.Matches(source, @"\bReadFlagged\(").Count);
        Assert.DoesNotContain("ClearTaskFlag", source, StringComparison.Ordinal);
        Assert.DoesNotContain("MarkAsTask", source, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\bFlagStatus\s*=[^=]", Regex.Replace(source, "\"[^\"\n]*\"", "\"\""));
        Assert.DoesNotMatch(@"\.FlagStatus\b", source);
    }

    // 1171 AC-13: the month read asks each item for exactly these properties, Sensitivity first and checked before the
    // rest, releases each item in the walk's finally, and its filter holds only the two dates.
    [Fact]
    public void OutlookSource_ReadMonth_ReadsOnlyTheTimesSensitivityFirst_ReleasesEachItem()
    {
        string source = File.ReadAllText(Path.Combine(RepoFiles.Root(), RealOutlookFile)).ReplaceLineEndings("\n");
        string month = Between(source, "public OutlookRead<int> Month(", "internal static OutlookRead<int> ReadMonth(");
        string walk = Between(source, "internal static OutlookRead<int> ReadMonth(", "private static (DateTime Start, DateTime End)? ReadSpan(");
        string span = Between(source, "private static (DateTime Start, DateTime End)? ReadSpan(", "public OutlookRead<DateOnly> Oldest(");

        string[] names = [.. Regex.Matches(span, @"\bitem\.(\w+)").Select(m => m.Groups[1].Value).Distinct()];
        Assert.Equal(["Sensitivity", "Start", "End", "AllDayEvent"], names);
        int check = span.IndexOf("OutlookSensitivity.IsPrivate(", StringComparison.Ordinal);
        Assert.True(check > span.IndexOf("item.Sensitivity", StringComparison.Ordinal));
        Assert.True(check < span.IndexOf("item.Start", StringComparison.Ordinal));
        Assert.DoesNotMatch(@"\bitem\.", month + walk);
        Assert.DoesNotMatch(@"Subject|Body|Location|Attendees|Recipients|Organizer|\.Save|\.Delete|\.Send|\.Display", month + walk + span);
        Assert.Matches(@"finally\s*\{\s*if \(Marshal\.IsComObject\(item\)\)\s*\{\s*Marshal\.FinalReleaseComObject\(item\);", walk);
        Assert.Contains("Release(held);", month, StringComparison.Ordinal);
        Assert.Contains("items.Restrict(filter)", month, StringComparison.Ordinal);
    }

    // 286 AC-11: the mail read, too, reads each item's Sensitivity and skips private ones before anything else.
    [Fact]
    public void OutlookSource_ReadMail_ReadsSensitivityFirst()
    {
        string source = File.ReadAllText(Path.Combine(RepoFiles.Root(), RealOutlookFile)).ReplaceLineEndings("\n");
        string read = Between(source, "private static MailMessage? ReadMail(", "// A wall-clock time");

        int sensitivity = read.IndexOf("item.Sensitivity", StringComparison.Ordinal);
        int check = read.IndexOf("OutlookSensitivity.IsPrivate(", StringComparison.Ordinal);
        int subject = read.IndexOf("item.Subject", StringComparison.Ordinal);
        Assert.True(sensitivity >= 0 && check > sensitivity && subject > check);
        Assert.Equal(sensitivity, read.IndexOf("item.", StringComparison.Ordinal));
    }

    // 483 AC-6: Organizer, RequiredAttendees and OptionalAttendees are read only inside ReadAppointment, after its
    // private check; nowhere else in the source (comments aside) names them.
    [Theory]
    [InlineData("item.Organizer")]
    [InlineData("item.RequiredAttendees")]
    [InlineData("item.OptionalAttendees")]
    public void OutlookSource_ReadsPeopleOnlyAfterPrivateCheck(string read)
    {
        string source = File.ReadAllText(Path.Combine(RepoFiles.Root(), RealOutlookFile)).ReplaceLineEndings("\n");
        string method = Between(source, "internal static Appointment? ReadAppointment(", "private static string? ReadUid(");
        string rest = source.Replace(method, string.Empty, StringComparison.Ordinal);
        string name = read["item.".Length..];

        int check = method.IndexOf("OutlookSensitivity.IsPrivate(", StringComparison.Ordinal);
        int at = method.IndexOf(read, StringComparison.Ordinal);
        Assert.True(check >= 0 && at > check);
        Assert.Single(Regex.Matches(source, @"\bitem\." + name + @"\b"));
        Assert.DoesNotContain(name, rest, StringComparison.Ordinal);
        Assert.DoesNotContain("Recipients", source, StringComparison.Ordinal);
        Assert.DoesNotContain("SenderEmailAddress", source, StringComparison.Ordinal);
        Assert.DoesNotContain("HTMLBody", source, StringComparison.Ordinal);
    }

    // 311 AC-7: ReadAppointment and ReadStart each have one catch whose filter names COMException, so one item's COM
    // error skips only that item; Appointments and Oldest keep their one outer catch mapped through KindOf, with no try
    // added around the per-item calls; ReadMail and IsSender keep their filters without COMException.
    [Fact]
    public void OutlookSource_SkipsOneItemOnACOMError()
    {
        string source = File.ReadAllText(Path.Combine(RepoFiles.Root(), RealOutlookFile)).ReplaceLineEndings("\n");
        string appointment = Between(source, "internal static Appointment? ReadAppointment(", "private static string? ReadUid(");
        string start = Between(source, "internal static DateOnly? ReadStart(", "internal static Appointment? ReadAppointment(");
        string appointments = Between(source, "public OutlookRead<Appointment> Appointments(", "public OutlookRead<MailMessage> RecentMail(");
        string oldest = Between(source, "public OutlookRead<DateOnly> Oldest(", "public OutlookRead<Appointment> Appointments(");
        string mail = Between(source, "private static MailMessage? ReadMail(", "// A wall-clock time");
        string sender = Between(source, "private static bool IsSender(", "// The running Outlook");

        foreach (string method in new[] { appointment, start })
        {
            Match only = Assert.Single(Regex.Matches(method, @"\bcatch\b[^\n]*"));
            Assert.Contains("when (", only.Value, StringComparison.Ordinal);
            Assert.Contains("COMException", only.Value, StringComparison.Ordinal);
        }

        foreach ((string method, string call, string kind) in new[]
        {
            (appointments, "ReadAppointment(", "new OutlookRead<Appointment>(KindOf(e))"),
            (oldest, "ReadStart(", "new OutlookRead<DateOnly>(KindOf(e))"),
        })
        {
            Match only = Assert.Single(Regex.Matches(method, @"\bcatch\b[^\n]*"));
            Assert.Equal("catch (Exception e)", only.Value.Trim());
            Assert.Contains("return " + kind + ";", method, StringComparison.Ordinal);
            int at = method.IndexOf(call, StringComparison.Ordinal);
            Assert.True(at >= 0, call);
            int lastTry = method.LastIndexOf("try", at, StringComparison.Ordinal);
            Assert.True(lastTry >= 0);
            Assert.DoesNotContain(call, method[..lastTry], StringComparison.Ordinal);
        }

        Assert.Single(Regex.Matches(appointments, @"\btry\b"));
        Assert.Equal(2, Regex.Matches(oldest, @"\btry\b").Count);
        foreach (string method in new[] { mail, sender })
        {
            Match only = Assert.Single(Regex.Matches(method, @"\bcatch\b[^\n]*"));
            Assert.DoesNotContain("COMException", only.Value, StringComparison.Ordinal);
        }
    }

    // The text from start up to (not including) end; both must be found.
    private static string Between(string text, string start, string end)
    {
        int from = text.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, start);
        int to = text.IndexOf(end, from, StringComparison.Ordinal);
        Assert.True(to > from, end);
        return text[from..to];
    }

    // 227 AC-6: the Outlook source reads each item's Sensitivity and skips private ones before reading its Subject.
    [Fact]
    public void OutlookSource_ReadsSensitivityBeforeSubject()
    {
        string source = File.ReadAllText(Path.Combine(RepoFiles.Root(), RealOutlookFile));
        int method = source.IndexOf("Appointment? ReadAppointment(", StringComparison.Ordinal);
        Assert.True(method >= 0);
        string body = source[method..];

        Assert.Contains("item.Sensitivity", source, StringComparison.Ordinal);
        Assert.Contains("OutlookSensitivity.IsPrivate(", source, StringComparison.Ordinal);
        int sensitivity = body.IndexOf("item.Sensitivity", StringComparison.Ordinal);
        int check = body.IndexOf("OutlookSensitivity.IsPrivate(", StringComparison.Ordinal);
        int subject = body.IndexOf("item.Subject", StringComparison.Ordinal);
        Assert.True(sensitivity >= 0 && check > sensitivity && subject > check);
        Assert.True(body.IndexOf("item.", StringComparison.Ordinal) == sensitivity);
    }

    // 223 AC-2: the Mail panel is gone, and no source names its summary or view (286 brings back only RecentMail).
    [Fact]
    public void Sources_HaveNoMailPanel()
    {
        string root = RepoFiles.Root();
        List<string> found = RepoFiles.Sources(root, "src", ".cs", ".razor")
            .Where(f =>
            {
                string text = File.ReadAllText(Path.Combine(root, f));
                return new[] { "MailSummary", "RecentMailView", "RecentMailPanel" }
                    .Any(n => text.Contains(n, StringComparison.Ordinal));
            })
            .ToList();

        Assert.False(File.Exists(Path.Combine(root, RepoFiles.DesktopFolder, "RecentMailPanel.razor")));
        Assert.Empty(found);
    }

    // 223 AC-4: the stylesheet has no mail rules left.
    [Theory]
    [InlineData("recent-mail")]
    [InlineData("mail-item")]
    public void AppCss_HasNoMailRules(string forbidden)
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

        Assert.DoesNotContain(forbidden, css, StringComparison.Ordinal);
    }

    // 223 AC-5, 286: the settings page mentions mail only for the Mail digest's checkbox. 1004: and for the flagged-mail
    // checkbox, its hint and its handler.
    [Fact]
    public void SettingsPanel_MentionsMailOnlyForTheDigest()
    {
        string text = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "SettingsPanel.razor"));
        string rest = Regex.Replace(
            text.Replace("Suggest todos from Outlook mail", string.Empty, StringComparison.Ordinal)
                .Replace("Add flagged mail to the inbox", string.Empty, StringComparison.Ordinal)
                .Replace("each flagged Inbox mail once", string.Empty, StringComparison.Ordinal),
            "mail-?digest|flagged-?mail",
            string.Empty,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        Assert.DoesNotContain("mail", rest, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Read calendar from Outlook", text, StringComparison.Ordinal);
        Assert.Contains("Suggest todos from Outlook mail", text, StringComparison.Ordinal);
        Assert.Contains("Add flagged mail to the inbox", text, StringComparison.Ordinal);
    }

    // 1004 AC-5, AC-8: the feature doc describes the flagged-mail setting and its checkbox, and CLAUDE.md lists the
    // new automatic write.
    [Fact]
    public void Docs_DescribeFlaggedMail()
    {
        string root = RepoFiles.Root();
        string features = File.ReadAllText(Path.Combine(root, "docs", "desktop-features.md")).ReplaceLineEndings("\n");
        string rules = File.ReadAllText(Path.Combine(root, "CLAUDE.md"));

        Assert.Contains("\n## Flagged mail\n", features, StringComparison.Ordinal);
        Assert.Contains("\"flaggedMail\":{\"enabled\":true}", features, StringComparison.Ordinal);
        Assert.Contains("input.flagged-mail-enabled", features, StringComparison.Ordinal);
        Assert.Contains("`DesktopActions.AutoFlaggedMail()`", rules, StringComparison.Ordinal);
        Assert.Contains("`FlaggedMailIds.Save`", rules, StringComparison.Ordinal);
    }

    // 223 AC-8: README's Outlook section mentions no mail or Inbox.
    [Fact]
    public void Readme_OutlookSection_MentionsNoMail()
    {
        string text = File.ReadAllText(Path.Combine(RepoFiles.Root(), "README.md")).ReplaceLineEndings("\n");
        int start = text.IndexOf("\n### Outlook\n", StringComparison.Ordinal);
        Assert.True(start >= 0);
        int end = text.IndexOf("\n#", start + 1, StringComparison.Ordinal);
        string section = end < 0 ? text[start..] : text[start..end];

        Assert.Contains("Read calendar from Outlook", section, StringComparison.Ordinal);
        Assert.DoesNotContain("mail", section, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("inbox", section, StringComparison.OrdinalIgnoreCase);
    }

    // 223 AC-8: no conventions file (CLAUDE.md, docs/*.md) names a removed mail panel or summary.
    [Theory]
    [InlineData("RecentMailPanel")]
    [InlineData("MailSummary")]
    public void ClaudeMd_NamesNoMailPanel(string forbidden)
    {
        string text = RemovedFeature.ConventionText(RepoFiles.Root());

        Assert.DoesNotContain(forbidden, text, StringComparison.Ordinal);
    }

    // 286 AC-12: no conventions file says Context never reads the Inbox; docs/desktop-features.md names the Mail digest's
    // read as the only one.
    [Fact]
    public void ClaudeMd_NamesTheMailDigestInboxRead()
    {
        string root = RepoFiles.Root();
        string text = RemovedFeature.ConventionText(root);
        string mail = File.ReadAllText(Path.Combine(root, "docs", "desktop-features.md"));

        Assert.DoesNotContain("never reads the Inbox", text, StringComparison.Ordinal);
        Assert.Contains("The Mail digest's read and the flagged-mail read are the only Inbox reads", mail, StringComparison.Ordinal);
    }

    // 136 AC-10: the certificate store and CNG are used only in the Windows key store.
    [Theory]
    [InlineData("X509Store")]
    [InlineData("CngKey")]
    public void Sources_UseTheCertificateStoreOnlyInTheWindowsStore(string name)
    {
        string root = RepoFiles.Root();
        List<string> found = RepoFiles.Sources(root, "src", ".cs", ".razor")
            .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains(name, StringComparison.Ordinal))
            .ToList();

        Assert.Equal([RealWindowsStoreFile], found);
    }

    // 136: the Windows key store is left out of the writing-calls scan, so it must not know the data folder at all.
    [Theory]
    [InlineData("NoteStore")]
    [InlineData("TodoStore")]
    [InlineData("CalendarLink")]
    [InlineData("CalendarFeed")]
    [InlineData("DesktopState")]
    [InlineData("File.")]
    [InlineData("Directory.")]
    [InlineData("Path.")]
    public void WindowsStore_TouchesNoDataFolder(string forbidden)
    {
        string source = File.ReadAllText(Path.Combine(RepoFiles.Root(), RealWindowsStoreFile));

        Assert.DoesNotContain(forbidden, source, StringComparison.Ordinal);
    }

    // 136: the real key stores and the real file dialog are created only in Program.cs.
    [Fact]
    public void Sources_NameTheRealKeyStoresAndFileDialogOnlyInThemselvesAndProgram()
    {
        string root = RepoFiles.Root();
        Assert.All(new[] { RealWindowsStore, RealMacStore, RealFileDialog }, name =>
        {
            List<string> found = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor")
                .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains(name, StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)
                .ToList();
            string[] expected = [ProgramFile, "src/Context.Desktop/" + name + ".cs"];

            Assert.Equal(expected.Order(StringComparer.Ordinal), found);
        });
    }

    // 136 AC-10 / AC-11: no test touches a real key store, Keychain or file dialog; tests use the fakes.
    [Fact]
    public void Tests_NeverReferenceTheRealKeyStoresOrFileDialog()
    {
        string root = RepoFiles.Root();
        List<string> found = [];
        foreach (string folder in new[] { "tests/Context.Tests", "tests/Context.Desktop.Tests" })
        {
            found.AddRange(RepoFiles.Sources(root, folder, ".cs", ".csproj")
                .Where(f => new[] { RealWindowsStore, RealMacStore, RealFileDialog, RealMacProStore, RealWindowsProStore }.Any(
                    name => File.ReadAllText(Path.Combine(root, f)).Contains(name, StringComparison.Ordinal))));
        }

        Assert.True(found.Count == 0, "Tests name a real key store or the real file dialog: " + string.Join(", ", found));
        List<string> tests = RepoFiles.Sources(root, "tests/Context.Desktop.Tests", ".cs");
        Assert.Contains("tests/Context.Desktop.Tests/FakeKeyStore.cs", tests);
        Assert.Contains("tests/Context.Desktop.Tests/FakeFileDialog.cs", tests);
        Assert.Contains("tests/Context.Tests/FakeLicenceStore.cs", RepoFiles.Sources(root, "tests/Context.Tests", ".cs"));
    }

    // 367 AC-9: the licence files only verify: no private key import, no signing, no network, no private key PEM, and
    // nothing that logs. Other files (the calendar feed, the sensitive-note key stores) are not checked.
    [Fact]
    public void LicenceFiles_OnlyVerify()
    {
        string root = RepoFiles.Root();
        List<string> files = RepoFiles.Sources(root, "src/Context.Core", ".cs")
            .Where(f => Path.GetFileName(f).StartsWith("Licence", StringComparison.Ordinal) || f == "src/Context.Core/Pro.cs")
            .Concat([RealMacProStoreFile, RealWindowsProStoreFile])
            .ToList();
        Assert.Equal(8, files.Count);
        string[] banned =
        [
            "ImportECPrivateKey", "ImportPkcs8PrivateKey", "SignData", "HttpClient", "PRIVATE" + " KEY", "Console.",
            "CrashLog", "Debug.Write", "Trace.",
        ];

        foreach (string file in files)
        {
            string text = File.ReadAllText(Path.Combine(root, file));
            Assert.All(banned, b => Assert.False(text.Contains(b, StringComparison.Ordinal), file + " mentions " + b));
        }
    }

    // 367 AC-9: the real licence stores are named only by themselves and Program.cs, which picks one per OS.
    [Theory]
    [InlineData(RealMacProStore, RealMacProStoreFile)]
    [InlineData(RealWindowsProStore, RealWindowsProStoreFile)]
    public void Sources_NameTheLicenceStoresOnlyInThemselvesAndProgram(string name, string file)
    {
        string root = RepoFiles.Root();
        List<string> found = RepoFiles.Sources(root, "src", ".cs", ".razor")
            .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains(name, StringComparison.Ordinal))
            .ToList();

        Assert.Equal(new[] { file, ProgramFile }.Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));
        Assert.Single(Regex.Matches(File.ReadAllText(Path.Combine(root, ProgramFile)), @"\bnew " + name + @"\b"));
    }

    // 634 AC-1: the paid tier is Context Pro everywhere under src/: the old names stay only as the old item's constants.
    [Fact]
    public void Sources_NameSuiteProOnlyAsTheOldLicenceItem()
    {
        string root = RepoFiles.Root();
        List<string> files = RepoFiles.Sources(
            root, "src", ".cs", ".razor", ".css", ".html", ".js", ".mjs", ".json", ".md", ".txt", ".sh", ".csproj", ".svg");
        Assert.Contains(StoreNamesFile, files);
        List<string> found = [];
        foreach (string file in files)
        {
            string text = File.ReadAllText(Path.Combine(root, file));
            foreach (string old in new[] { "Suite " + "Pro", "Times and " + "Context", "Times uses " + "it too", "Suite/" + "ProLicence" })
            {
                int expected = file == StoreNamesFile && old is "Suite " + "Pro" or "Suite/" + "ProLicence" ? 1 : 0;
                int count = Regex.Matches(text, Regex.Escape(old)).Count;
                if (count != expected)
                {
                    found.Add($"{file}: {old} x{count}");
                }
            }
        }

        Assert.True(found.Count == 0, "Old names: " + string.Join(", ", found));
        string names = File.ReadAllText(Path.Combine(root, StoreNamesFile));
        Assert.Contains("public const string OldMacService = \"Suite " + "Pro licence\";", names, StringComparison.Ordinal);
        Assert.Contains("public const string OldWindowsTarget = \"Suite/" + "ProLicence\";", names, StringComparison.Ordinal);
    }

    // 634 AC-3: Program.cs builds the Context Pro store with the new names and the old store with the old names, each
    // through the one LicenceStore(macService, windowsTarget) helper that passes them to the real stores.
    [Fact]
    public void Program_BuildsTheNewAndTheOldLicenceStore()
    {
        string program = File.ReadAllText(Path.Combine(RepoFiles.Root(), ProgramFile)).ReplaceLineEndings("\n");

        Assert.Contains(
            "pro: Pro.ForBuild(LicenceStore(LicenceStoreNames.MacService, LicenceStoreNames.WindowsTarget)),",
            program,
            StringComparison.Ordinal);
        Assert.Contains(
            // 666: the state also takes the graph registry and the open graph's name in an initializer.
            "oldLicenceStore: LicenceStore(LicenceStoreNames.OldMacService, LicenceStoreNames.OldWindowsTarget))\n",
            program,
            StringComparison.Ordinal);
        Assert.Contains("        ILicenceStore LicenceStore(string macService, string windowsTarget)\n", program, StringComparison.Ordinal);
        Assert.Contains("return new " + RealWindowsProStore + "(windowsTarget);", program, StringComparison.Ordinal);
        Assert.Contains("return new " + RealMacProStore + "(macService, Environment.ProcessPath);", program, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Matches(program, @"\bLicenceStore\(LicenceStoreNames\.").Count);
    }

    // 992 AC-12: the Azure DevOps setting and the token store are written only in DesktopActions.cs; the token item's
    // names are named only in their own file and Program.cs, which builds the store through the one LicenceStore
    // helper and gives the lookup its own guarded handler and the 5 s timeout.
    [Fact]
    public void DevOps_WritesOnlyInDesktopActions_NamesOnlyInProgram()
    {
        // Spelled in pieces, so this file does not name it.
        const string TokenNames = "DevOps" + "TokenNames";
        string root = RepoFiles.Root();
        List<string> sources = Directory.GetDirectories(Path.Combine(root, "src"))
            .SelectMany(d => RepoFiles.Sources(root, Path.GetRelativePath(root, d), ".cs", ".razor"))
            .ToList();
        List<string> tests = Directory.GetDirectories(Path.Combine(root, "tests"))
            .SelectMany(d => RepoFiles.Sources(root, Path.GetRelativePath(root, d), ".cs"))
            .ToList();

        string[] settingWrites = sources
            .Where(f => Regex.IsMatch(Read(root, f), @"\.SaveDevOps(Enabled|Url)\("))
            .ToArray();
        Assert.Equal(["src/Context.Desktop/DesktopActions.cs"], settingWrites);
        string[] tokenWrites = sources
            .Where(f => Regex.IsMatch(Read(root, f), @"\b(store|token|DevOpsToken)\??\.(Write|Delete)\("))
            .ToArray();
        Assert.Equal(["src/Context.Desktop/DesktopActions.cs"], tokenWrites);
        string lookup = Read(root, "src/Context.Core/DevOpsLookup.cs");
        Assert.DoesNotMatch(@"\btoken\.(Write|Delete|WriteRefusal)\b", lookup);
        string[] names = sources.Concat(tests)
            .Where(f => Read(root, f).Contains(TokenNames, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(["src/Context.Core/DevOpsLookup.cs", "src/Context.Desktop/Program.cs"], names);

        string program = Read(root, ProgramFile);
        Assert.Contains(
            "ILicenceStore devOpsToken = LicenceStore(" + TokenNames + ".MacService, " + TokenNames + ".WindowsTarget);",
            program,
            StringComparison.Ordinal);
        Assert.Contains("using SocketsHttpHandler devOpsHttp = DevOpsLookup.CreateHandler();", program, StringComparison.Ordinal);
        Assert.Contains(
            "new DevOpsLookup(devOpsHttp, devOpsToken, () => DateTime.UtcNow, TimeSpan.FromSeconds(5));",
            program,
            StringComparison.Ordinal);
        Assert.Contains("DevOpsToken = devOpsToken,", program, StringComparison.Ordinal);
        Assert.Contains("DevOps = devOps,", program, StringComparison.Ordinal);
        Assert.Contains("public const string MacService = \"Context Azure DevOps token\";", lookup, StringComparison.Ordinal);
        Assert.Contains("public const string WindowsTarget = \"Context/AzureDevOpsToken\";", lookup, StringComparison.Ordinal);
    }

    // 992 AC-9: the lookup only ever builds GET requests, and only of the work item path.
    [Fact]
    public void DevOpsLookup_OnlyGetsTheWorkItemPath()
    {
        string lookup = Read(RepoFiles.Root(), "src/Context.Core/DevOpsLookup.cs");

        Assert.Single(Regex.Matches(lookup, @"new HttpRequestMessage\("));
        Assert.Contains("new HttpRequestMessage(HttpMethod.Get, uri)", lookup, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"HttpMethod\.(Post|Put|Patch|Delete)|PostAsync|PutAsync|PatchAsync|DeleteAsync", lookup);
        Assert.Single(Regex.Matches(lookup, "/_apis/"));
        Assert.Contains("\"/_apis/wit/workitems/\"", lookup, StringComparison.Ordinal);
    }

    // 1087 AC-17: one file names Anthropic's package, one file sends through the layer and writes the AI key and setting,
    // and the command line and its MCP server name neither. Program.cs gives the layer its own key store item, its own
    // guarded handler, the 2-minute timeout and the AI log.
    [Fact]
    public void Ai_OneClientFile_SendsAndWritesOnlyInDesktopActions()
    {
        string root = RepoFiles.Root();
        List<string> sources = Directory.GetDirectories(Path.Combine(root, "src"))
            .SelectMany(d => RepoFiles.Sources(root, Path.GetRelativePath(root, d), ".cs", ".razor"))
            .ToList();
        string[] Naming(string pattern) =>
            sources.Where(f => Regex.IsMatch(Read(root, f), pattern)).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(["src/Context.Core/ClaudeClient.cs"], Naming(@"\busing (static )?(\w+ = )?Anthropic\b|\bAnthropic\.\w|\bAnthropicClient\b"));
        Assert.Equal(["src/Context.Core/AiRequests.cs"], Naming(@"\bnew ClaudeClient\("));
        Assert.Equal(["src/Context.Desktop/Program.cs"], Naming(@"\bnew AiRequests\("));
        Assert.Equal(["src/Context.Desktop/DesktopActions.cs"], Naming(@"\.SaveAi(Enabled|Model|Budget|Prices)\("));
        Assert.Equal(
            ["src/Context.Desktop/DesktopActions.cs"],
            Naming(@"\.SendAsync\(").Where(f => f.StartsWith("src/Context.Desktop/", StringComparison.Ordinal)));
        Assert.Single(Regex.Matches(Read(root, "src/Context.Desktop/DesktopActions.cs"), @"\.SendAsync\("));
        Assert.Equal(
            ["src/Context.Desktop/DesktopActions.cs"],
            Naming(@"\b(store|ClaudeKey|claudeKey)\??\.(Write|Delete)\("));
        Assert.DoesNotMatch(@"\bkey\.(Write|Delete|WriteRefusal)\b", Read(root, "src/Context.Core/AiRequests.cs"));
        Assert.DoesNotContain(
            Naming(@"\b(AiRequests?|AiPreview|ClaudeClient|AiKeyNames|AiCosts|ReadAi|ReadAiCosts)\b"),
            f => f.StartsWith("src/Context/", StringComparison.Ordinal));

        string program = Read(root, ProgramFile);
        Assert.Contains(
            "ILicenceStore claudeKey = LicenceStore(AiKeyNames.MacService, AiKeyNames.WindowsTarget);", program, StringComparison.Ordinal);
        Assert.Contains("using SocketsHttpHandler aiHttp = ClaudeClient.CreateHandler();", program, StringComparison.Ordinal);
        Assert.Contains("AiLog aiLog = new AiLog(appFolder, () => DateTime.UtcNow);", program, StringComparison.Ordinal);
        Assert.Contains(
            "notes, new SettingsStore(folder), claudeKey, aiHttp, TimeSpan.FromMinutes(2), aiLog.Write,\n"
                + "                    () => DateTime.UtcNow),",
            program.ReplaceLineEndings("\n"),
            StringComparison.Ordinal);
        Assert.Contains("ClaudeKey = claudeKey,", program, StringComparison.Ordinal);
    }

    // 1094 AC-17: a request goes out in one place, after the budget check; one file has the cost log's path, and nothing
    // there deletes, moves or rewrites it: the one file that is emptied is the held lock.
    [Fact]
    public void AiCosts_OneSendAfterTheCheck_LogOnlyGrows()
    {
        string root = RepoFiles.Root();
        string requests = Read(root, "src/Context.Core/AiRequests.cs");
        int reserve = requests.IndexOf("Task.Run(() => Reserve(preview))", StringComparison.Ordinal);
        Match send = Assert.Single(Regex.Matches(requests, @"\bclient\s*\.SendAsync\("));
        Assert.True(reserve >= 0 && reserve < send.Index);

        List<string> sources = Directory.GetDirectories(Path.Combine(root, "src"))
            .SelectMany(d => RepoFiles.Sources(root, Path.GetRelativePath(root, d), ".cs", ".razor"))
            .ToList();
        Assert.Equal(
            ["src/Context.Core/AiCosts.cs"], sources.Where(f => Read(root, f).Contains("\"ai-costs.jsonl\"", StringComparison.Ordinal)));
        Assert.DoesNotContain(
            sources, f => f != "src/Context.Core/AiCosts.cs" && Regex.IsMatch(Read(root, f), @"\bAiCosts\.FileName\b"));
        string costs = Read(root, "src/Context.Core/AiCosts.cs");
        Assert.DoesNotMatch(@"\bFile\.|\bFileInfo\b|\.(Delete|Move|Rewrite|OpenNew)\(|FileMode\.(Create|Truncate)", costs);
        Assert.All(Regex.Matches(costs, @"(\w+)\.SetLength\("), m => Assert.Equal("held", m.Groups[1].Value));
    }

    // Job 1150 AC-14, AC-16: Settings names no page state, so nothing typed there (keys, tokens) can stay in a trail; and
    // every component that shows a dialog counts it, so Back and Forward never step under one. The palette and the
    // switcher are held by Main's own flags.
    [Fact]
    public void Settings_KeepsNoState_EveryDialogIsCounted()
    {
        string root = RepoFiles.Root();
        string settings = Read(root, "src/Context.Desktop/SettingsPanel.razor");
        string[] states = Regex.Matches(Read(root, "src/Context.Desktop/PageState.cs"), @"\bclass (\w+State)\b").Select(m => m.Groups[1].Value).ToArray();
        Assert.Contains("SearchState", states);
        Assert.All(
            [.. states, "PageState", "PageSlot", "KeepState", "RestoreState"],
            name => Assert.DoesNotMatch($@"\b{name}\b", settings));
        string[] uncounted = Directory.GetFiles(Path.Combine(root, "src", "Context.Desktop"), "*.razor")
            .Where(f => File.ReadAllText(f) is { } text
                && (text.Contains("role=\"dialog\"", StringComparison.Ordinal) || text.Contains("role=\"alertdialog\"", StringComparison.Ordinal))
                && !text.Contains("<DialogMark />", StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f)!)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(["CommandPalette.razor", "QuickSwitcher.razor"], uncounted);
    }

    private static string Read(string root, string file) =>
        File.ReadAllText(Path.Combine(root, file)).ReplaceLineEndings("\n");

    // 634 AC-9: the licence moves once at start, synchronously, before the todo marker conversion; only Program.cs and
    // DesktopActions.cs name MovePro.
    [Fact]
    public void MovePro_RunsOnceAtStart_BeforeTheTodoConversion()
    {
        string root = RepoFiles.Root();
        string program = File.ReadAllText(Path.Combine(root, ProgramFile));

        const string Call = "actions.MovePro().GetAwaiter()" + ".GetResult();";
        int move = program.IndexOf(Call, StringComparison.Ordinal);
        Assert.True(move >= 0);
        Assert.Single(Regex.Matches(program, @"\bMovePro\b"));
        Assert.True(move < program.IndexOf("actions.ConvertTodoMarkers()", StringComparison.Ordinal));
        List<string> naming = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor")
            .Where(f => Regex.IsMatch(File.ReadAllText(Path.Combine(root, f)), @"\bMovePro\b"))
            .ToList();
        Assert.Equal(new[] { ActionsFile, ProgramFile }.Order(StringComparer.Ordinal), naming.Order(StringComparer.Ordinal));
    }

    // 139 AC-10, 597 AC-9, 927 AC-13: the Core calls that read an import source (and its images, resolved and within
    // the import's total) and write an export copy are named only in DesktopActions.cs.
    [Theory]
    [InlineData("WritePlainCopy")]
    [InlineData("WritePlainCopyBytes")]
    [InlineData("ReadImport")]
    [InlineData("ReadImportImage")]
    [InlineData("ResolveImportImagePath")]
    [InlineData("MaxImportTotalBytes")]
    public void Sources_NameTheTransferCallsOnlyInDesktopActions(string call)
    {
        string root = RepoFiles.Root();
        List<string> found = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor")
            .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains(call, StringComparison.Ordinal))
            .ToList();

        Assert.Equal([ActionsFile], found);
    }

    // 139 AC-10: no component touches the file system itself; paths only pass through to DesktopActions.
    [Fact]
    public void Razor_NamesNoFileSystemClass()
    {
        string root = RepoFiles.Root();
        List<string> files = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".razor");
        Assert.Contains("src/Context.Desktop/NotesPanel.razor", files);
        List<string> found = [];
        foreach (string file in files)
        {
            found.AddRange(FileSystemClass.Matches(File.ReadAllText(Path.Combine(root, file))).Select(m => $"{file}: {m.Value}"));
        }

        Assert.True(found.Count == 0, "Components name a file system class: " + string.Join(", ", found));
    }

    // 240 AC-8: the recently opened list belongs to the desktop app; the command-line tool never names it.
    [Fact]
    public void Cli_NamesNoRecentNotes()
    {
        string root = RepoFiles.Root();
        List<string> files = RepoFiles.Sources(root, "src/Context", ".cs", ".csproj", ".json");
        Assert.Contains("src/Context/Cli.cs", files);
        List<string> found = files
            .Where(file =>
            {
                string text = File.ReadAllText(Path.Combine(root, file));
                return text.Contains("recent.json", StringComparison.OrdinalIgnoreCase)
                    || text.Contains("RecentNotes", StringComparison.Ordinal);
            })
            .ToList();

        Assert.True(found.Count == 0, "The CLI names the recent notes: " + string.Join(", ", found));
    }

    // 278 AC-9: the pinned list belongs to the desktop app; the command-line tool never names it.
    [Fact]
    public void Cli_NamesNoPinnedNotes()
    {
        string root = RepoFiles.Root();
        List<string> files = RepoFiles.Sources(root, "src/Context", ".cs", ".csproj", ".json");
        Assert.Contains("src/Context/Cli.cs", files);
        List<string> found = files
            .Where(file =>
            {
                string text = File.ReadAllText(Path.Combine(root, file));
                return text.Contains("pinned.json", StringComparison.OrdinalIgnoreCase)
                    || text.Contains("PinnedNotes", StringComparison.Ordinal);
            })
            .ToList();

        Assert.True(found.Count == 0, "The CLI names the pinned notes: " + string.Join(", ", found));
    }

    // 139 AC-10 (control): whole words only, so RecoveryFile. does not count.
    [Theory]
    [InlineData("File.Exists(path)", true)]
    [InlineData("System.IO.Directory.CreateDirectory(x)", true)]
    [InlineData("Path.Combine(a, b)", true)]
    [InlineData("@RecoveryFile.MinPasswordLength", false)]
    [InlineData("line.Source", false)]
    [InlineData("note.Path)", false)]
    [InlineData("Dialog.OpenMarkdownFiles()", false)]
    public void FileSystemClass_Pattern(string source, bool match)
    {
        Assert.Equal(match, FileSystemClass.IsMatch(source));
    }

    // 139 AC-6 / AC-8: the import row and its result lines are styled.
    [Theory]
    [InlineData(".note-import {")]
    [InlineData(".import-result {")]
    public void AppCss_StylesTheImport(string selector)
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

        Assert.Contains(selector, css, StringComparison.Ordinal);
    }

    // 140 AC-10: Inbox.Capture is called only in DesktopActions.cs, and the capture box calls the action only.
    [Fact]
    public void Sources_CallInboxCaptureOnlyInDesktopActions()
    {
        string root = RepoFiles.Root();
        Regex call = new Regex(@"\bInbox\s*\.\s*Capture\s*\(", RegexOptions.CultureInvariant);
        List<string> found = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor")
            .Where(f => call.IsMatch(File.ReadAllText(Path.Combine(root, f))))
            .ToList();

        Assert.Equal([ActionsFile], found);
    }

    // 179: the inbox triage writes (InboxTriage.Remove and InboxTriage.Snooze) are called only in DesktopActions.cs.
    [Theory]
    [InlineData(@"\bInboxTriage\s*\.\s*Remove\s*\(")]
    [InlineData(@"\bInboxTriage\s*\.\s*Snooze\s*\(")]
    public void Sources_CallInboxTriageWritesOnlyInDesktopActions(string pattern)
    {
        string root = RepoFiles.Root();
        Regex call = new Regex(pattern, RegexOptions.CultureInvariant);
        List<string> found = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor")
            .Where(f => call.IsMatch(File.ReadAllText(Path.Combine(root, f))))
            .ToList();

        Assert.Equal([ActionsFile], found);
    }

    // 179: the triage panel passes the component rules and shows only fixed texts or text that went through
    // DesktopText.OneLine.
    [Fact]
    public void TriagePanel_FollowsTheComponentRules()
    {
        string razor = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "TriagePanel.razor"));

        Assert.DoesNotContain(RawMarkup, m => razor.Contains(m, StringComparison.Ordinal));
        Assert.DoesNotContain(RazorForbidden, m => razor.Contains(m, StringComparison.Ordinal));
        Assert.Equal(
            ["AppendToNote", "CreateFromItem", "DelegateItem", "DropConfirmed", "PanelKeyDown", "SnoozeChosen", "SnoozeTyped", "TodoFromItem"],
            ActionCallers(razor).Order(StringComparer.Ordinal).ToArray());
        Assert.Empty(ActionCallProblems(razor));
        Assert.Empty(UntypedButtons(razor));
        Assert.Empty(BadInputs(razor));
        Assert.DoesNotMatch(FileSystemClass, razor);
        Assert.DoesNotContain("@bind", razor, StringComparison.Ordinal);
        Assert.DoesNotContain("new Confirmation(", razor, StringComparison.Ordinal);
        Assert.DoesNotContain("Session.Lock(", razor, StringComparison.Ordinal);

        // 455: ShowStatus forwards to the status bar; its own definition is not a call.
        List<string> shown = Regex.Matches(razor, @"ShowStatus\(([^;]*)\);")
            .Select(m => m.Groups[1].Value)
            .Where(s => !s.StartsWith("string text, string cssClass)", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(shown);
        Assert.All(
            shown,
            s => Assert.True(
                s.StartsWith("DesktopText.OneLine(", StringComparison.Ordinal)
                || s.StartsWith("DesktopActions.Triage", StringComparison.Ordinal)
                || s.StartsWith("string.Empty, string.Empty", StringComparison.Ordinal),
                s));
    }

    // 179: the triage panel is styled.
    [Theory]
    [InlineData(".triage-panel {")]
    [InlineData(".triage-buttons,")]
    public void AppCss_StylesTheTriagePanel(string selector)
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

        Assert.Contains(selector, css, StringComparison.Ordinal);
    }

    // 136: the sensitive session and the sealed format are not named by the console or the Core (see
    // CoreDependencyTests); in the Desktop a Confirmation still comes only from ConfirmDialog, also for Mark
    // sensitive and Make plain.
    [Fact]
    public void Main_AsksInAConfirmDialogBeforeMarkAndMakePlain()
    {
        string main = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "Main.razor"));

        Assert.Contains("OnConfirm=\"MarkConfirmed\"", main, StringComparison.Ordinal);
        Assert.Contains("OnConfirm=\"MakePlainConfirmed\"", main, StringComparison.Ordinal);
        Assert.Contains("Actions.MarkSensitive(name, confirmed)", main, StringComparison.Ordinal);
        Assert.Contains("Actions.MakePlain(name, confirmed)", main, StringComparison.Ordinal);
    }

    // 349 AC-6: a state change never waits on the index for the clash lines; it starts the read only while one is due.
    [Fact]
    public void Main_StateChange_NeverAwaitsTheClashRead()
    {
        string main = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "Main.razor"));
        string changed = Between(main, "protected override async Task OnStateChangedAsync()", "TakeConversion();");

        Assert.Contains("if (State.DecisionClashesDue)", changed, StringComparison.Ordinal);
        Assert.Contains("ShowDecisionClashesLater();", changed, StringComparison.Ordinal);
        Assert.DoesNotContain("await TakeDecisionClashesAsync", changed, StringComparison.Ordinal);
    }

    private static bool MentionsJSRuntime(string source) => source.Contains("JSRuntime", StringComparison.Ordinal);

    private static HashSet<string> Components(string root) =>
        RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".razor")
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .Append(nameof(Verdict.DecisionUi.DecisionScreen)) // 1125: from the package.
            .ToHashSet(StringComparer.Ordinal);

    // Every <input> that is not type="checkbox", "text", "date", "time", "search", "password" or "color" or that uses @bind,
    // and every <textarea>.
    private static List<string> BadInputs(string razor) =>
        Tag.Matches(MarkupOf(razor))
            .Where(m => m.Groups[1].Value.Equals("input", StringComparison.OrdinalIgnoreCase)
                ? !Regex.IsMatch(m.Groups[2].Value, @"(?<![\w-])type\s*=\s*""(checkbox|text|date|time|search|password|color)""")
                    || m.Groups[2].Value.Contains("@bind", StringComparison.Ordinal)
                : m.Groups[1].Value.Equals("textarea", StringComparison.OrdinalIgnoreCase))
            .Select(m => m.Value)
            .ToList();

    // Every <button ...> tag (any case) without type="button".
    private static List<string> UntypedButtons(string razor) =>
        Tag.Matches(MarkupOf(razor))
            .Where(m => string.Equals(m.Groups[1].Value, "button", StringComparison.OrdinalIgnoreCase))
            .Where(m => !ButtonType.IsMatch(m.Groups[2].Value))
            .Select(m => m.Value)
            .ToList();

    // Every on<event>= attribute without '@' on an HTML element (a tag that names no component). Quoted values
    // are blanked first, so text inside an attribute value is not an attribute.
    private static List<string> PlainEvents(string razor, IReadOnlyCollection<string> components)
    {
        List<string> found = [];
        foreach (Match tag in Tag.Matches(MarkupOf(razor)))
        {
            string attributes = Regex.Replace(tag.Groups[2].Value, @"""[^""]*""|'[^']*'", "\"\"");
            bool component = components.Contains(tag.Groups[1].Value);
            foreach (Match plain in PlainEvent.Matches(attributes))
            {
                if (!component || !char.IsUpper(plain.Value[0]))
                {
                    found.Add($"<{tag.Groups[1].Value} {plain.Value}");
                }
            }
        }

        return found;
    }

    // The markup part of a .razor file: everything outside its @code blocks.
    private static string MarkupOf(string razor)
    {
        string markup = razor;
        foreach ((int start, int end) in CodeBlocks(razor).OrderByDescending(b => b.Start))
        {
            markup = markup.Remove(start, end - start);
        }

        return markup;
    }

    // The @code blocks of a .razor file as (start of "@code", index after its closing brace).
    private static List<(int Start, int End)> CodeBlocks(string razor)
    {
        List<(int Start, int End)> blocks = [];
        foreach (Match code in Regex.Matches(razor, @"@code\s*\{"))
        {
            int open = code.Index + code.Length - 1;
            int close = MatchingBrace(razor, open);
            blocks.Add((code.Index, close + 1));
        }

        return blocks;
    }

    private static int MatchingBrace(string text, int open)
    {
        int depth = 0;
        for (int i = open; i < text.Length; i++)
        {
            if (text[i] == '{')
            {
                depth++;
            }
            else if (text[i] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return i;
                }
            }
        }

        return text.Length - 1;
    }

    // The top-level methods of the @code blocks: name and body (block or expression).
    private static List<(string Name, string Body)> CodeMethods(string razor)
    {
        List<(string Name, string Body)> methods = [];
        foreach ((int start, int end) in CodeBlocks(razor))
        {
            string code = razor[start..end];
            int bodyStart = code.IndexOf('{') + 1;
            foreach (Match header in MethodHeader.Matches(code, bodyStart))
            {
                if (Keywords.Contains(header.Groups[1].Value) || Depth(code, bodyStart, header.Index) != 0)
                {
                    continue;
                }

                string body;
                if (header.Groups[3].Value == "{")
                {
                    int open = header.Index + header.Length - 1;
                    body = code[open..(MatchingBrace(code, open) + 1)];
                }
                else
                {
                    int semicolon = code.IndexOf(';', header.Index + header.Length);
                    body = code[(header.Index + header.Length)..(semicolon < 0 ? code.Length : semicolon)];
                }

                methods.Add((header.Groups[1].Value, body));
            }
        }

        return methods;
    }

    private static int Depth(string code, int from, int to)
    {
        int depth = 0;
        for (int i = from; i < to; i++)
        {
            if (code[i] == '{')
            {
                depth++;
            }
            else if (code[i] == '}')
            {
                depth--;
            }
        }

        return depth;
    }

    private static List<string> ActionCallers(string razor) =>
        CodeMethods(razor).Where(m => ActionsCall.IsMatch(m.Body)).Select(m => m.Name).ToList();

    // Why the @code methods that call Actions. aren't plain event handlers (empty when they all are).
    private static List<string> ActionCallProblems(string razor)
    {
        List<(string Name, string Body)> methods = CodeMethods(razor);
        List<string> bindings = EventBinding.Matches(MarkupOf(razor)).Select(m => m.Groups[1].Value).ToList();
        List<string> problems = [];
        // 240: recording an open (Actions.RecordOpened, run by Main.ShowNote on every route that opens a note) changes
        // no note or other user data, is never refused as Busy and never refreshes, so it is the one call let through.
        foreach ((string name, string body) in methods.Where(m => ActionsCall.IsMatch(m.Body.Replace(RecordOpenedCall, string.Empty, StringComparison.Ordinal))))
        {
            Regex word = new Regex(@"\b" + Regex.Escape(name) + @"\b", RegexOptions.CultureInvariant);
            if (Lifecycle.Any(l => name.StartsWith(l, StringComparison.Ordinal)))
            {
                problems.Add(name + " is a lifecycle method");
            }

            // 209: with the Save button gone, the note editor's SaveAsync is bound only through the bound key handler
            // Save (Ctrl/Cmd+S); only this pair counts as bound through its caller.
            bool boundThrough = methods.Any(m => KeyCallers.Contains((m.Name, name)) && word.IsMatch(m.Body)
                && IsBoundHandler(m.Name, bindings));
            // 282: the command bar's runner (Main's RunFromBar) is bound to the bar window's Enter key through
            // CommandBarContext: it counts as bound only when OnInitialized registers exactly it.
            bool barBound = IsBarRunner(name, methods);
            if (!bindings.Any(b => word.IsMatch(b)) && !boundThrough && !barBound)
            {
                problems.Add(name + " is bound by no event attribute");
            }

            // 199: a helper shared by handlers (Main's CaptureAsync, run by the palette's RunCommand and bound to the
            // top bar's OnCapture) may be called by another method only when that caller is itself a bound,
            // non-lifecycle event handler.
            // 203: the note editor's one save path (SaveAsync, run by Ctrl/Cmd+S and /save) is also run by the pause after
            // the last edit (AutoSaveAsync) and by the parent before it leaves the note (SaveFirstAsync); only these
            // two pairs are exempt.
            if (methods.Any(m => m.Name != name && word.IsMatch(m.Body) && !IsBoundHandler(m.Name, bindings)
                && !SaveCallers.Contains((m.Name, name))
                && !(barBound && m.Name == "OnInitialized")))
            {
                problems.Add(name + " is called by another method");
            }
        }

        return problems;
    }

    private const string RecordOpenedCall = "Actions.RecordOpened(";

    private const string BarRunner = "RunFromBar";

    // 282: RunFromBar is the bar's runner when OnInitialized stores exactly it and registers that with CommandBar.
    private static bool IsBarRunner(string name, List<(string Name, string Body)> methods) =>
        name == BarRunner
        && methods.Any(m => m.Name == "OnInitialized"
            && m.Body.Contains("barRunner = " + BarRunner + ";", StringComparison.Ordinal)
            && m.Body.Contains("CommandBar.Register(barRunner);", StringComparison.Ordinal));

    private static readonly HashSet<(string Caller, string Callee)> SaveCallers =
        [("SaveFirstAsync", "SaveAsync"), ("AutoSaveAsync", "SaveAsync")];

    private static readonly HashSet<(string Caller, string Callee)> KeyCallers = [("Save", "SaveAsync")];

    private static bool IsBoundHandler(string name, List<string> bindings)
    {
        Regex word = new Regex(@"\b" + Regex.Escape(name) + @"\b", RegexOptions.CultureInvariant);
        return !Lifecycle.Any(l => name.StartsWith(l, StringComparison.Ordinal)) && bindings.Any(b => word.IsMatch(b));
    }

    // 136 round 2 (ui 1): the focus and disabled looks of a field apply only in that state, for every input type.
    [Theory]
    [InlineData("text")]
    [InlineData("date")]
    [InlineData("search")]
    [InlineData("password")]
    [InlineData("color")]
    public void AppCss_FocusAndDisabledRules_NameTheStateForEveryInputType(string type)
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));
        string bare = type == "color" ? $".settings-panel input[type=\"{type}\"]" : $"input[type=\"{type}\"]";

        Assert.Single(Regex.Matches(css, Regex.Escape(bare) + @"(?=[,\s]*[,{])"));
        if (type == "color")
        {
            Assert.DoesNotMatch(@"(?<!\.settings-panel )input\[type=""color""\]", css);
        }

        Assert.Single(Regex.Matches(css, Regex.Escape(bare + ":focus-visible")));
        Assert.Single(Regex.Matches(css, Regex.Escape(bare + ":disabled")));
    }

    // 613 AC-4: both colour inputs sit inside the settings-panel section.
    [Fact]
    public void SettingsPanel_ColourInputs_AreInsideTheSettingsPanelSection()
    {
        string razor = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "SettingsPanel.razor"));
        int open = razor.IndexOf("<section class=\"page settings-panel\"", StringComparison.Ordinal);
        int close = razor.LastIndexOf("</section>", StringComparison.Ordinal);

        Assert.True(open >= 0 && close > open);
        Assert.InRange(razor.IndexOf("theme-colour-field", StringComparison.Ordinal), open, close);
        Assert.InRange(razor.IndexOf("theme-card-colour-field", StringComparison.Ordinal), open, close);
    }

    // 193 AC-9: the page, close and hidden note-area rules exist and use theme variables only.
    [Theory]
    [InlineData(".page {")]
    [InlineData(".page .close {")]
    [InlineData(".note-area[hidden] {")]
    public void AppCss_PageRules_ExistWithoutColourLiterals(string selector)
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

        int at = css.IndexOf("\n" + selector, StringComparison.Ordinal);
        Assert.True(at >= 0);
        string block = css[at..css.IndexOf('}', at)];
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b|\b(rgb|rgba|hsl|hsla)\(|\b(white|black|red|green|blue|gray|grey|transparent|orange|yellow|purple|silver)\b", block);
    }

    // 194 AC-1: the capture bar starts at the top edge: no top padding on the region, no top margin or padding on the bar,
    // and the dead button rule is gone.
    [Fact]
    public void Css_CaptureBarIsFlushAtTheTop()
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));
        // 608: the first rule that starts a line, not ".layout > .current-region".
        string region = css[Regex.Match(css, @"(?m)^\.current-region \{").Index..];
        region = region[..region.IndexOf('}')];
        // 695: the top bar left the card, so the card keeps a 12px top padding above its content.
        Assert.Contains("padding-top: 12px;", region);
        // 695: the rule that starts a line, not ".layout > .top-bar".
        string bar = css[Regex.Match(css, @"(?m)^\.top-bar \{").Index..];
        bar = bar[..bar.IndexOf('}')];
        Assert.Contains("padding: 0;", bar);
        Assert.DoesNotContain(".capture-box", css);
    }

    // 194 AC-8, 197 AC-4/AC-5: every submit-only box has exactly its short placeholder, and the submit buttons are gone.
    [Theory]
    [InlineData("NotesPanel.razor", "New note title", "class=\"note-new\"")]
    [InlineData("TodoPanel.razor", "New todo", "class=\"add\"")]
    [InlineData("SettingsPanel.razor", "https:// or webcal:// link", "class=\"calendar-link-save\"")]
    [InlineData("Main.razor", "Empty: top level", "class=\"move-here\"")]
    [InlineData("Main.razor", "Subpage title", "class=\"create-subpage\"")]
    [InlineData("Main.razor", "New name", "class=\"save-name\"")]
    [InlineData("TriagePanel.razor", "yyyy-MM-dd", "class=\"triage-submit\"")]
    [InlineData("TriagePanel.razor", "Note name", "class=\"triage-submit\"")]
    [InlineData("TriagePanel.razor", "Todo text", "class=\"triage-submit\"")]
    [InlineData("TriagePanel.razor", "Note title", "class=\"triage-submit\"")]
    public void Razor_SubmitButtonGone_PlaceholderIsShort(string file, string placeholder, string removed)
    {
        string razor = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, file));
        Assert.Contains("placeholder=\"" + placeholder + "\"", razor);
        Assert.DoesNotContain("Return to", razor);
        Assert.DoesNotContain(removed, razor);
    }

    // 197 AC-2, AC-5, AC-7
    [Fact]
    public void Css_NoLogoRule_BarAlignsRight_NoReturnHints_ClaudeMdUpdated()
    {
        string root = RepoFiles.Root();
        string css = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "wwwroot", "app.css"));
        Assert.DoesNotContain(".logo", css);
        // 608: the bar's buttons moved into the icon strip, stacked from the top.
        Assert.Contains("flex-direction: column;", UnscopedRule(css, ".activity-strip"));
        Assert.DoesNotContain(".notes-bar", css, StringComparison.Ordinal);
        foreach (string f in Directory.EnumerateFiles(Path.Combine(root, RepoFiles.DesktopFolder), "*.razor", SearchOption.AllDirectories)
                     .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)))
        {
            Assert.DoesNotContain("Return to", File.ReadAllText(f));
        }

        string md = RemovedFeature.ConventionText(root);
        Assert.DoesNotContain("Sidebar logo", md);
        Assert.DoesNotContain("svg.logo", md);
        Assert.Contains("Return to", File.ReadAllText(Path.Combine(root, "docs", "desktop-pages.md")));
    }

    // 198 AC-2: the top bar's buttons align right, the icons are 18px like the sidebar's, no URL in TopBar.razor.
    [Fact]
    public void TopBar_CssAndMarkup()
    {
        string root = RepoFiles.Root();
        string css = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "wwwroot", "app.css"));
        string razor = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "TopBar.razor"));
        string buttons = css[css.IndexOf(".top-bar-buttons {", StringComparison.Ordinal)..];
        buttons = buttons[..buttons.IndexOf('}')];
        Assert.Contains("justify-content: flex-end;", buttons);
        string svg = css[css.IndexOf(".top-bar-buttons button svg {", StringComparison.Ordinal)..];
        svg = svg[..svg.IndexOf('}')];
        Assert.Contains("width: 18px;", svg);
        Assert.Contains("height: 18px;", svg);
        Assert.DoesNotContain("http", razor, StringComparison.Ordinal);
        // Back and Forward (job 582), Capture, Search (job 218), Today, Journal (job 703), On this day (job 1005), Pick
        // a day, and (job 213) the calendar's Previous and Next month arrows, which job 289 moved into DayPicker.razor.
        string picker = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "DayPicker.razor"));
        Assert.Equal(8, Regex.Matches(razor, "stroke=\"currentColor\"").Count);
        Assert.Equal(2, Regex.Matches(picker, "stroke=\"currentColor\"").Count);
        Assert.DoesNotContain("http", picker, StringComparison.Ordinal);
    }

    // 199 AC-1, AC-8, AC-9: the Capture icon is inline (no URL, no img), the popover is styled like the day pick, and
    // Main captures in one place.
    [Fact]
    public void TopBar_CaptureIconPopoverAndOneCaptureCall()
    {
        string root = RepoFiles.Root();
        string css = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "wwwroot", "app.css"));
        string razor = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "TopBar.razor"));
        string main = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "Main.razor"));

        Assert.DoesNotContain("http", razor, StringComparison.Ordinal);
        Assert.DoesNotContain("<img", razor, StringComparison.Ordinal);
        Assert.Contains("class=\"capture-open\"", razor, StringComparison.Ordinal);
        Assert.Contains("Func<string, Task<bool>>", razor, StringComparison.Ordinal);

        string backdrop = css[css.IndexOf(".capture-pop-backdrop {", StringComparison.Ordinal)..];
        backdrop = backdrop[..backdrop.IndexOf('}')];
        Assert.Contains("position: fixed;", backdrop);
        Assert.Contains("inset: 0;", backdrop);
        string pop = css[css.IndexOf(".capture-pop {", StringComparison.Ordinal)..];
        pop = pop[..pop.IndexOf('}')];
        Assert.Contains("top: 100%;", pop);
        Assert.Contains("background: var(--panel);", pop);
        Assert.Contains("border: 1px solid var(--line);", pop);
        Assert.Contains(".capture-pop input {", css, StringComparison.Ordinal);
        string button = css[css.IndexOf(".top-bar-buttons button {", StringComparison.Ordinal)..];
        button = button[..button.IndexOf('}')];
        Assert.Contains("width: 30px;", button);
        Assert.Contains("color: var(--text);", button);
        Assert.Contains(".top-bar-buttons button:hover {\n    color: var(--accent-strong);", css.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains(".top-bar-buttons button:focus-visible {", css, StringComparison.Ordinal);
        // 703 AC-4: the Journal button has no rule of its own; the shared rules give its size, hover and focus ring.
        Assert.DoesNotContain("journal-page-open", css, StringComparison.Ordinal);

        // 282: the second call is the command bar's capture line, in its runner RunFromBar.
        Assert.Equal(2, Regex.Matches(main, Regex.Escape("Actions.CaptureText(")).Count);
        Assert.Single(Regex.Matches(main, Regex.Escape("captured = await Actions.CaptureText(text);")));
        Assert.Single(Regex.Matches(main, Regex.Escape("captured = await Actions.CaptureText(rest);")));
        Assert.Contains("OnCapture=\"CaptureAsync\"", main, StringComparison.Ordinal);
        Assert.Contains("Task<bool> CaptureAsync(string text)", main, StringComparison.Ordinal);
    }

    // 218 AC-9: the Search popover and its backdrop are styled like Capture's, with theme colours only (var(--…) or
    // transparent), so light and dark mode both follow the theme; Main hands the text to ShowSearch.
    [Fact]
    public void TopBar_SearchPopover_ThemeColoursOnly()
    {
        string root = RepoFiles.Root();
        string css = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "wwwroot", "app.css")).ReplaceLineEndings("\n");
        string main = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "Main.razor"));

        string backdrop = CssBlock(css, ".search-pop-backdrop {");
        Assert.Contains("position: fixed;", backdrop);
        Assert.Contains("inset: 0;", backdrop);
        Assert.Contains("background: transparent;", backdrop);
        string pop = CssBlock(css, ".search-pop {");
        Assert.Contains("top: 100%;", pop);
        Assert.Contains("background: var(--panel);", pop);
        Assert.Contains("border: 1px solid var(--line);", pop);
        Assert.Contains(".search-pop input {", css, StringComparison.Ordinal);
        foreach (string block in new[] { backdrop, pop, CssBlock(css, ".search-pop input {") })
        {
            foreach (Match m in Regex.Matches(block, @"(?m)^\s*(color|background|background-color|border|border-color)\s*:\s*([^;]*);"))
            {
                string value = m.Groups[2].Value;
                string colour = Regex.Replace(value, @"^\d+px\s+solid\s+", string.Empty);
                Assert.True(colour == "transparent" || Regex.IsMatch(colour, @"^var\(--[a-z-]+\)$"), m.Value);
            }
        }

        Assert.Contains("OnSearch=\"ShowSearch\"", main[..main.IndexOf("@code", StringComparison.Ordinal)][main.IndexOf("<TopBar", StringComparison.Ordinal)..], StringComparison.Ordinal);
    }

    private static string CssRule(string css, string selector)
    {
        List<string> bodies = CssRules(css).Where(r => Regex.Replace(r.Selector, @"\s+", " ") == selector).Select(r => r.Body).ToList();
        Assert.True(bodies.Count == 1, selector + " should be one rule, found " + bodies.Count);
        return bodies[0];
    }

    // Declarations of a rule body as name -> value.
    private static Dictionary<string, string> CssDeclarations(string body)
    {
        Dictionary<string, string> map = new(StringComparer.Ordinal);
        foreach (string part in body.Split(';'))
        {
            int colon = part.IndexOf(':');
            if (colon > 0)
            {
                map[part[..colon].Trim()] = part[(colon + 1)..].Trim();
            }
        }

        return map;
    }

    // 226 AC-1: Pick a day has its own rule, the same popover box as before plus width: max-content.
    [Fact]
    public void DayPick_OwnRule_MaxContentWidth()
    {
        Dictionary<string, string> d = CssDeclarations(CssRule(AppCss(), ".day-pick"));
        Assert.Equal("max-content", d["width"]);
        Assert.Equal("var(--panel)", d["background"]);
        Assert.Equal("1px solid var(--line)", d["border"]);
        Assert.Equal("8px", d["padding"]);
        Assert.Equal("absolute", d["position"]);
        Assert.Equal("8px", d["right"]);
        Assert.Equal("100%", d["top"]);
        Assert.Equal("3", d["z-index"]);
    }

    // 226 AC-2: Capture keeps its popover box with no width, and its input rule is unchanged.
    [Fact]
    public void CapturePop_Unchanged_NoWidth()
    {
        string css = AppCss();
        Dictionary<string, string> d = CssDeclarations(CssRule(css, ".capture-pop"));
        Assert.Equal("var(--panel)", d["background"]);
        Assert.Equal("1px solid var(--line)", d["border"]);
        Assert.Equal("8px", d["padding"]);
        Assert.Equal("absolute", d["position"]);
        Assert.Equal("8px", d["right"]);
        Assert.Equal("100%", d["top"]);
        Assert.Equal("3", d["z-index"]);
        Assert.False(d.ContainsKey("width"));
        Dictionary<string, string> input = CssDeclarations(CssRule(css, ".capture-pop input"));
        Assert.Equal("320px", input["width"]);
        Assert.Equal("calc(100vw - 48px)", input["max-width"]);
    }

    // 226 AC-3: day cells are 1.8em wide with 3px 0 padding; no Pick a day rule keeps 2.2em.
    [Fact]
    public void DayPick_Day_NarrowWidth()
    {
        string css = AppCss();
        Dictionary<string, string> d = CssDeclarations(CssRule(css, ".day-pick .day"));
        Assert.Equal("1.8em", d["width"]);
        // 1171: room below the number for the markers.
        Assert.Equal("3px 0 8px", d["padding"]);
        Assert.False(d.ContainsKey("min-width"));
        foreach ((string selector, string body) in CssRules(css).Where(r => r.Selector.StartsWith(".day-pick", StringComparison.Ordinal)))
        {
            Assert.False(body.Contains("2.2em", StringComparison.Ordinal), selector);
        }
    }

    // 226 AC-4: grid cells have no padding; the week column keeps its line with 4px right padding.
    [Fact]
    public void DayPick_GridPadding_Tight()
    {
        string css = AppCss();
        Assert.Equal("0", CssDeclarations(CssRule(css, ".day-pick .day-pick-grid td"))["padding"]);
        Dictionary<string, string> week = CssDeclarations(CssRule(css, ".day-pick .day-pick-grid th.week"));
        Assert.Equal("4px", week["padding-right"]);
        Assert.Equal("1px solid var(--line)", week["border-right"]);
    }

    // 226 AC-5: every Pick a day rule uses theme colours only, and the focus ring stays.
    [Fact]
    public void DayPick_ThemeColoursOnly()
    {
        string css = AppCss();
        List<(string Selector, string Body)> rules = CssRules(css).Where(r => r.Selector.StartsWith(".day-pick", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(rules);
        foreach ((string selector, string body) in rules)
        {
            Assert.False(Regex.IsMatch(body, @"#[0-9a-fA-F]|rgb\(|hsl\(", RegexOptions.IgnoreCase), selector);
            foreach ((string name, string value) in CssDeclarations(body))
            {
                if (name != "color" && name != "background" && !name.StartsWith("border", StringComparison.Ordinal)
                    && name != "box-shadow" && name != "outline")
                {
                    continue;
                }

                // Border properties that take no colour (collapse, radius, width, style, spacing) are not checked.
                if (Regex.IsMatch(name, @"^border(-[a-z]+)*-(collapse|radius|width|style|spacing)$"))
                {
                    continue;
                }

                foreach (string token in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    bool skip = Regex.IsMatch(token, @"^-?\d*\.?\d+([a-z]+|%)?$") || token == "solid" || token == "inset";
                    bool colour = Regex.IsMatch(token, @"^var\(--[a-z0-9-]+\)$") || token is "transparent" or "none" or "currentColor";
                    Assert.True(skip || colour, selector + " " + name + ": " + value);
                }
            }
        }

        Assert.Equal("2px solid var(--accent-strong)", CssDeclarations(CssRule(css, ".day-pick .day:focus-visible"))["outline"]);
    }

    private static string CssBlock(string css, string head)
    {
        int at = css.IndexOf(head, StringComparison.Ordinal);
        Assert.True(at >= 0, head);
        string block = css[at..];
        return block[..block.IndexOf('}')];
    }

    // 212 AC-8: the read-only day view is gone; no desktop source names it.
    [Fact]
    public void NoDayView_NoShownDay()
    {
        string root = RepoFiles.Root();
        foreach (string file in RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".razor", ".cs"))
        {
            string text = File.ReadAllText(Path.Combine(root, file));
            // 1005: the whole word only, so Core's OnThisDayView (the On this day matches) is not the old day view.
            Assert.False(Regex.IsMatch(text, @"\bDayView\b"), file + " mentions DayView");
            Assert.False(text.Contains("shownDay", StringComparison.Ordinal), file + " mentions shownDay");
        }
    }

    // 216 AC-5: the dashboard is gone: no desktop source names CurrentPanel, and its file and styles are removed.
    [Fact]
    public void NoCurrentPanel()
    {
        string root = RepoFiles.Root();
        foreach (string file in RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".razor", ".cs", ".css", ".html"))
        {
            string text = File.ReadAllText(Path.Combine(root, file));
            Assert.False(text.Contains("CurrentPanel", StringComparison.Ordinal), file + " mentions CurrentPanel");
        }

        Assert.False(File.Exists(Path.Combine(root, RepoFiles.DesktopFolder, "CurrentPanel.razor")));
        Assert.Null(typeof(Main).Assembly.GetType("Context.CurrentPanel"));
        string css = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "wwwroot", "app.css"));
        Assert.DoesNotMatch(@"(^|[\s,}])\.current\b(?!-)", css);
    }

    // 216 AC-11: the start offer is made only by the actions, and no lifecycle method of Main calls the actions.
    [Fact]
    public void Main_TakesTheStartNoteWithoutCallingActionsInLifecycle()
    {
        string root = RepoFiles.Root();
        string main = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "Main.razor")).ReplaceLineEndings("\n");
        Assert.Contains("State.TakeStartNote()", main, StringComparison.Ordinal);
        Assert.DoesNotContain("OfferStartNote", main, StringComparison.Ordinal);
        Assert.DoesNotContain("AutoOpenToday", main, StringComparison.Ordinal);
    }

    // 224 AC-5: the editor source registers the contextmenu listener and the committed bundle was rebuilt with it.
    [Fact]
    public void Editor_RegistersContextMenuListener()
    {
        string root = RepoFiles.Root();
        string index = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "editor", "src", "index.js"));
        string bundle = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "wwwroot", "editor", "editor.js"));

        Assert.Contains("globalThis.addEventListener(\"contextmenu\"", index, StringComparison.Ordinal);
        Assert.Contains("contextmenu", bundle, StringComparison.Ordinal);
    }

    // 224 AC-6: dev tools only in Debug, set only through SetDevToolsEnabled(DevTools); no source names the platform
    // context-menu switch, in code or comments.
    [Fact]
    public void Program_DevToolsOnlyInDebug_NoContextMenuSwitch()
    {
        string root = RepoFiles.Root();
        string program = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "Program.cs")).ReplaceLineEndings("\n");

        Assert.Matches(@"#if DEBUG\s*\n\s*const bool DevTools = true;\s*\n\s*#else\s*\n\s*const bool DevTools = false;\s*\n\s*#endif", program);
        Assert.Single(Regex.Matches(program, @"SetDevToolsEnabled\s*\("));
        Assert.Contains(".SetDevToolsEnabled(DevTools)", program, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(program, @"const bool DevTools = true;"));

        IEnumerable<string> files = Directory.EnumerateDirectories(Path.Combine(root, "src"))
            .SelectMany(d => RepoFiles.Sources(root, RepoFiles.Relative(root, d), ".cs", ".razor", ".js", ".mjs", ".html", ".css", ".csproj", ".json"));
        foreach (string file in files)
        {
            string text = File.ReadAllText(Path.Combine(root, file));
            Assert.False(text.Contains("ContextMenuEnabled", StringComparison.Ordinal), file + " names the context-menu switch");
        }
    }

    // ---- 329: global todos and note checkboxes ----

    // 643 AC-1, 2, 4 as changed by 730: a task item of a bullet list is not pulled left, so its bullet is drawn by the
    // one ul > li::before rule at its plain sibling's place, in the text colour; it has no bullet rule of its own; an
    // ordered task item keeps its old rule; the committed css has it too.
    [Fact]
    public void TaskItem_InBulletList_KeepsDisc()
    {
        string desktop = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder);
        string editorCss = File.ReadAllText(Path.Combine(desktop, "editor", "src", "editor.css"));
        string builtCss = File.ReadAllText(Path.Combine(desktop, "wwwroot", "editor", "editor.css"));
        Assert.Matches(@"\.note-editor-body ul > li\.task \{[^}]*margin-left: 0;", editorCss);
        Assert.Matches(
            @"\.note-editor-body ul > li::before \{[^}]*background: currentColor;[^}]*border-radius: 50%;[^}]*content: """";[^}]*position: absolute;",
            editorCss);
        Assert.Matches(@"\.note-editor-body li\.task \{[^}]*margin-left: -20px;", editorCss);
        Assert.DoesNotMatch(@"\.note-editor-body ol > li\.task::before", editorCss);
        foreach (string css in new[] { editorCss, builtCss })
        {
            Assert.Contains("ul > li::before", css, StringComparison.Ordinal);
            Assert.DoesNotContain("ul > li.task::before", css, StringComparison.Ordinal);
        }
    }

    // 329 AC-7 as changed by 730: the li gets its kind's classes and the box names the kind; editor.css tints no line
    // and draws no todo marker, and view.js adds none; the committed bundle and stylesheet match.
    [Fact]
    public void TaskItems_ClassesLabelsAndMarker()
    {
        string desktop = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder);
        string editorCss = File.ReadAllText(Path.Combine(desktop, "editor", "src", "editor.css"));
        string view = File.ReadAllText(Path.Combine(desktop, "editor", "src", "view.js"));
        string schema = File.ReadAllText(Path.Combine(desktop, "editor", "src", "schema.js"));
        string bundle = File.ReadAllText(Path.Combine(desktop, "wwwroot", "editor", "editor.js"));
        string builtCss = File.ReadAllText(Path.Combine(desktop, "wwwroot", "editor", "editor.css"));

        // 730 AC-2, AC-3, AC-9: no line tint and no marker any more; the box still names the kind.
        foreach (string css in new[] { editorCss, builtCss })
        {
            Assert.DoesNotContain("--task-local-bg", css, StringComparison.Ordinal);
            Assert.DoesNotContain("--task-global-bg", css, StringComparison.Ordinal);
            Assert.DoesNotContain(".task-marker", css, StringComparison.Ordinal);
        }

        Assert.Contains(editorCss, builtCss, StringComparison.Ordinal);
        Assert.Contains("\"task \" + kind + (node.attrs.checked ? \" done\" : \"\")", schema, StringComparison.Ordinal);
        Assert.Contains("box.setAttribute(\"aria-label\", global ? \"Todo\" : node.attrs.kind === \"carry\" ? \"Next meeting\" : \"Checkbox\");", view, StringComparison.Ordinal);
        Assert.DoesNotContain("task-marker", view, StringComparison.Ordinal);
        Assert.DoesNotContain("task-marker", bundle, StringComparison.Ordinal);
        foreach (string needle in new[] { "\"Todo\"", "\"Checkbox\"", "toggledMarkdown" })
        {
            Assert.Contains(needle, bundle, StringComparison.Ordinal);
        }
    }

    // ---- 730: even bullet points in the note editor ----

    private static readonly string[] BulletShape = ["width", "height", "border-radius", "font-weight", "list-style"];

    // The selectors of a rule, one by one, with runs of whitespace made one space.
    private static string[] SelectorsOf(string selectorList) =>
        selectorList.Split(',').Select(s => Regex.Replace(s.Trim(), @"\s+", " ")).ToArray();

    // The value of a declaration in a rule body, or null; "(^|[;\s])" keeps "width" from matching "border-width".
    private static string? CssValue(string body, string property)
    {
        Match m = Regex.Match(body, @"(^|[;\s])" + Regex.Escape(property) + @"\s*:\s*([^;]+);");
        return m.Success ? m.Groups[2].Value.Trim() : null;
    }

    private static bool IsBulletPseudo(string selector) =>
        selector.EndsWith("::before", StringComparison.Ordinal) || selector.EndsWith("::marker", StringComparison.Ordinal);

    // 730 AC-1, AC-7: in source and built editor.css, ul draws no browser disc and one rule, ul > li::before, draws
    // every bullet item's bullet (plain, TODO, global; prose and outline): a round dot in the text colour with equal em
    // width and height. No other ::before/::marker rule naming a task kind or the outline note sets a bullet's shape,
    // no rule names .outline-note with li, and no bullet rule is scoped to a theme.
    [Theory]
    [InlineData("editor/src/editor.css")]
    [InlineData("wwwroot/editor/editor.css")]
    public void EditorCss_OneBulletRule(string file)
    {
        string css = EditorFile(file);
        List<(string Selector, string Body)> rules = CssRules(css).ToList();

        string ul = Assert.Single(rules, r => SelectorsOf(r.Selector).Contains(".note-editor-body ul")).Body;
        Assert.Equal("none", CssValue(ul, "list-style"));

        string bullet = Assert.Single(rules, r => SelectorsOf(r.Selector).Contains(".note-editor-body ul > li::before")).Body;
        Assert.Equal("\"\"", CssValue(bullet, "content"));
        Assert.Equal("absolute", CssValue(bullet, "position"));
        Assert.Equal("50%", CssValue(bullet, "border-radius"));
        Assert.Equal("currentColor", CssValue(bullet, "background"));
        string? width = CssValue(bullet, "width");
        Assert.NotNull(width);
        Assert.Matches(@"^[\d.]+em$", width);
        Assert.Equal(width, CssValue(bullet, "height"));
        Assert.Matches(@"^-\d+px$", CssValue(bullet, "left") ?? "");
        string li = Assert.Single(rules, r => SelectorsOf(r.Selector).Contains(".note-editor-body ul > li")).Body;
        Assert.Equal("relative", CssValue(li, "position"));

        // Exactly one rule sets a bullet's shape on a ul > li…::before/::marker selector.
        Assert.Single(rules, r => SelectorsOf(r.Selector).Any(s => s.Contains("ul > li", StringComparison.Ordinal) && IsBulletPseudo(s))
            && (CssValue(r.Body, "width") is not null || CssValue(r.Body, "height") is not null || CssValue(r.Body, "border-radius") is not null));
        foreach ((string selector, string body) in rules)
        {
            foreach (string sel in SelectorsOf(selector))
            {
                bool kind = sel.Contains("li.task", StringComparison.Ordinal) || sel.Contains(".global", StringComparison.Ordinal)
                    || sel.Contains(".local", StringComparison.Ordinal) || sel.Contains(".outline-note", StringComparison.Ordinal);
                if (kind && IsBulletPseudo(sel) && !sel.Contains("task-box", StringComparison.Ordinal))
                {
                    Assert.All(BulletShape, p => Assert.Null(CssValue(body, p)));
                }

                Assert.False(sel.Contains(".outline-note", StringComparison.Ordinal) && Regex.IsMatch(sel, @"\bli\b"), sel);
            }
        }

        Assert.DoesNotContain("ul > li.task::before", css, StringComparison.Ordinal);
        string unscoped = Regex.Replace(css.ReplaceLineEndings("\n"), @"/\*.*?\*/", " ", RegexOptions.Singleline);
        Assert.DoesNotContain("data-theme", unscoped, StringComparison.Ordinal);
        Assert.DoesNotContain(":root", unscoped, StringComparison.Ordinal);
        Assert.DoesNotContain("prefers-color-scheme", unscoped, StringComparison.Ordinal);
    }

    // 730 AC-2, AC-3: a global todo's bullet differs only in colour (its ::before rule sets only the accent background),
    // no rule draws an extra accent dot (.task-marker), and no rule naming li.task sets a background other than that.
    [Theory]
    [InlineData("editor/src/editor.css")]
    [InlineData("wwwroot/editor/editor.css")]
    public void EditorCss_GlobalTodo_AccentBulletOnly_NoTint(string file)
    {
        List<(string Selector, string Body)> rules = CssRules(EditorFile(file)).ToList();
        const string GlobalBullet = ".note-editor-body ul > li.task.global::before";
        string body = Assert.Single(rules, r => SelectorsOf(r.Selector).Contains(GlobalBullet)).Body;
        Assert.Equal("background: var(--accent-strong);", Regex.Replace(body.Trim(), @"\s+", " "));
        Assert.DoesNotContain(rules, r => r.Selector.Contains("task-marker", StringComparison.Ordinal));
        foreach ((string selector, string ruleBody) in rules.Where(r => r.Selector.Contains("li.task", StringComparison.Ordinal)))
        {
            if (SelectorsOf(selector).SequenceEqual([GlobalBullet]))
            {
                continue;
            }

            Assert.Null(CssValue(ruleBody, "background"));
            Assert.Null(CssValue(ruleBody, "background-color"));
        }
    }

    // 1069 AC-1, AC-2 (changes 730 AC-4): a bullet item whose first block is a heading has a plain item's bullet: no
    // ul > li…::before rule but the base rule sets a size or left position, and one ::before rule per drawn heading size
    // sets only top, 0.75 x the heading's font size (the middle of its 1.5 line) less half the bullet. That heading has
    // no top margin, so its first line starts at the item's top. The body keeps line-height 1.5 and the headings their
    // sizes, which the centring relies on.
    [Theory]
    [InlineData("editor/src/editor.css")]
    [InlineData("wwwroot/editor/editor.css")]
    public void EditorCss_HeadingItemBullet_SameSizeAndCentred(string file)
    {
        List<(string Selector, string Body)> rules = CssRules(EditorFile(file)).ToList();
        string Rule(string selector) => Assert.Single(rules, r => SelectorsOf(r.Selector).Contains(selector)).Body;
        decimal Em(string value) => decimal.Parse(value.TrimEnd('m', 'e'), System.Globalization.CultureInfo.InvariantCulture);
        const string BaseBullet = ".note-editor-body ul > li::before";

        string body = Assert.Single(rules, r => SelectorsOf(r.Selector).Contains(".note-editor-body")
            && CssValue(r.Body, "line-height") is not null).Body;
        Assert.Equal("1.5", CssValue(body, "line-height"));
        string bullet = Rule(BaseBullet);
        string size = CssValue(bullet, "width")!;
        Match half = Regex.Match(CssValue(bullet, "top") ?? "", @"^calc\(0\.75em - ([\d.]+)em\)$");
        Assert.True(half.Success, "top is not calc(0.75em - <half>em)");
        decimal halfSize = Em(size) / 2;
        Assert.Equal(halfSize, Em(half.Groups[1].Value));
        Assert.Equal("0.4em", size);
        Assert.Equal("-15px", CssValue(bullet, "left"));
        Assert.Null(CssValue(bullet, "font-size"));

        foreach ((string selector, string ruleBody) in rules.Where(r => SelectorsOf(r.Selector).Any(s =>
            s.StartsWith(BaseBullet[..^"::before".Length], StringComparison.Ordinal)
            && s.EndsWith("::before", StringComparison.Ordinal) && s != BaseBullet)))
        {
            foreach (string property in new[] { "font-size", "width", "height", "left" })
            {
                Assert.True(CssValue(ruleBody, property) is null, selector + " sets " + property);
            }
        }

        foreach ((string heading, string em) in new[] { ("h2.heading-level-1", "2em"), ("h2", "1.6em"), ("h3", "1.3em") })
        {
            string sized = Assert.Single(rules, r => SelectorsOf(r.Selector).Contains(".note-editor-body " + heading)
                && CssValue(r.Body, "font-size") is not null).Body;
            Assert.Equal(em, CssValue(sized, "font-size"));
            string centred = Rule(".note-editor-body ul > li:has(> div > " + heading + ":first-child)::before");
            Match top = Regex.Match(centred.Trim(), @"^top: calc\(([\d.]+)em - ([\d.]+)em\);$");
            Assert.True(top.Success, heading + ": the rule is not just top: calc(<c>em - <half>em)");
            Assert.Equal(0.75m * Em(em), Em(top.Groups[1].Value));
            Assert.Equal(halfSize, Em(top.Groups[2].Value));
        }

        foreach (string heading in new[] { "h2", "h3" })
        {
            string first = Rule(".note-editor-body li > div > " + heading + ":first-child");
            Assert.Equal("0", CssValue(first, "margin-top"));
        }
    }

    // 730 AC-6: docs/desktop-editor.md has a Bullets section on how bullets look.
    [Fact]
    public void Docs_DescribeBullets()
    {
        string doc = File.ReadAllText(Path.Combine(RepoFiles.Root(), "docs", "desktop-editor.md")).ReplaceLineEndings("\n");
        int at = doc.IndexOf("\n## Bullets\n", StringComparison.Ordinal);
        Assert.True(at >= 0, "docs/desktop-editor.md has no ## Bullets section");
        int end = doc.IndexOf("\n## ", at + 1, StringComparison.Ordinal);
        string section = end < 0 ? doc[at..] : doc[at..end];
        foreach (string word in new[] { "one bullet", "accent", "tint", "heading" })
        {
            Assert.Contains(word, section, StringComparison.Ordinal);
        }
    }

    // 730 AC-8: the todo views' sub-bullets stay small discs (app.css .todo-children), and every editor.css rule is
    // scoped to .note-editor-body (keyframe steps aside), so the editor's bullets reach nothing outside it.
    [Fact]
    public void EditorCss_ScopedToEditor_TodoChildrenUnchanged()
    {
        string todoChildren = Assert.Single(CssRules(AppCss()), r => r.Selector == ".todo-children").Body;
        Assert.Equal("disc", CssValue(todoChildren, "list-style"));
        Assert.Equal("12px", CssValue(todoChildren, "font-size"));
        foreach ((string selector, string _) in CssRules(EditorFile("editor/src/editor.css")))
        {
            foreach (string sel in SelectorsOf(selector))
            {
                if (Regex.IsMatch(sel, @"^(from|to|\d+(\.\d+)?%)$"))
                {
                    continue;
                }

                Assert.StartsWith(".note-editor-body", sel, StringComparison.Ordinal);
            }
        }
    }

    // 730 AC-10: the TODO line tints are gone from every theme and nothing under src/ names them.
    [Fact]
    public void TaskTintVariables_Removed()
    {
        string root = RepoFiles.Root();
        List<string> files = RepoFiles.Sources(root, "src", ".css", ".js", ".razor", ".cs")
            .Where(f => !f.Contains("/node_modules/", StringComparison.Ordinal) && !f.Contains("/bin/", StringComparison.Ordinal)
                && !f.Contains("/obj/", StringComparison.Ordinal))
            .ToList();
        Assert.Contains(files, f => f.EndsWith("wwwroot/app.css", StringComparison.Ordinal));
        foreach (string file in files)
        {
            string text = File.ReadAllText(Path.Combine(root, file));
            Assert.False(text.Contains("--task-local-bg", StringComparison.Ordinal), file + " names --task-local-bg");
            Assert.False(text.Contains("--task-global-bg", StringComparison.Ordinal), file + " names --task-global-bg");
        }
    }

    // ---- 330: carry a line to the next meeting ----

    // 330 AC-10: the box handles contextmenu (preventDefault and toggleCarry only for an open local item), a carried
    // box is named "Next meeting", every open local box names the right click and the key, editor.css draws the arrow,
    // and the committed bundle and stylesheet have it all.
    [Fact]
    public void CarryBox_ContextMenuLabelsKeyAndArrow()
    {
        string desktop = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder);
        string editorCss = File.ReadAllText(Path.Combine(desktop, "editor", "src", "editor.css"));
        string view = File.ReadAllText(Path.Combine(desktop, "editor", "src", "view.js"));
        string bundle = File.ReadAllText(Path.Combine(desktop, "wwwroot", "editor", "editor.js"));
        string builtCss = File.ReadAllText(Path.Combine(desktop, "wwwroot", "editor", "editor.css"));

        Assert.Matches(
            @"box\.addEventListener\(""contextmenu"", event => \{\s*const pos = getPos\(\);\s*if \(typeof pos !== ""number"" \|\| !carriable\(node\)\) \{\s*return;\s*\}\s*event\.preventDefault\(\);\s*const tr = toggleCarry\(view\.state, pos\);",
            view);
        Assert.Matches(
            @"function carriable\(node\) \{\s*return node\.type === schema\.nodes\.list_item && node\.attrs\.checked === false\s*&& \(node\.attrs\.kind === ""local"" \|\| node\.attrs\.kind === ""carry""\);",
            view);
        Assert.Contains("node.attrs.kind === \"carry\" ? \"Next meeting\" : \"Checkbox\"", view, StringComparison.Ordinal);
        Assert.Matches(
            @"if \(carriable\(node\)\) \{[^}]*box\.setAttribute\(""aria-keyshortcuts"", carryKeyAria\);\s*box\.title = ""Right-click or "" \+ carryKeyTitle",
            view);
        Assert.Contains("const carryKeyTitle = onMac ? \"Cmd+Option+N\" : \"Ctrl+Alt+N\";", view, StringComparison.Ordinal);
        Assert.Contains("const carryKeyAria = onMac ? \"Meta+Alt+N\" : \"Control+Alt+N\";", view, StringComparison.Ordinal);
        Assert.Contains("\"Mod-Alt-n\": carryCommand,", view, StringComparison.Ordinal);
        Assert.Matches(@"\.note-editor-body li\.task\.carry > \.task-box::before \{[^}]*content: ", editorCss);
        Assert.Contains(editorCss, builtCss, StringComparison.Ordinal);
        foreach (string needle in new[] { "Next meeting", "carriedMarkdown", "aria-keyshortcuts", "contextmenu" })
        {
            Assert.Contains(needle, bundle, StringComparison.Ordinal);
        }
    }

    // 330 AC-11: the /todo help text and the README's Meeting notes and in-note todos sections name "- [>]", the right
    // click and the key.
    [Fact]
    public void CarryMarker_PaletteAndReadme_NameMarkerClickAndKey()
    {
        string root = RepoFiles.Root();
        string palette = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "CommandPalette.razor"));
        string todo = palette.Split('\n').Single(l => l.Contains("new PaletteCommand(\"/todo\"", StringComparison.Ordinal));
        foreach (string needle in new[] { "- [>]", "right-click", "Ctrl/Cmd+Alt+N" })
        {
            Assert.Contains(needle, todo, StringComparison.Ordinal);
        }

        string readme = File.ReadAllText(Path.Combine(root, "README.md")).Replace("\r", string.Empty, StringComparison.Ordinal);
        foreach (string heading in new[] { "### Meeting notes\n", "### Todos inside notes\n" })
        {
            int start = readme.IndexOf(heading, StringComparison.Ordinal);
            Assert.True(start >= 0, heading);
            int end = readme.IndexOf("\n#", start + heading.Length, StringComparison.Ordinal);
            string section = readme[start..(end < 0 ? readme.Length : end)];
            foreach (string needle in new[] { "- [>]", "right-click", "Ctrl+Alt+N", "Cmd+Option+N" })
            {
                Assert.Contains(needle, section, StringComparison.Ordinal);
            }
        }
    }

    // 329: Program.cs converts the todo markers once, before todos.Migrate(); only DesktopActions runs the conversion.
    [Fact]
    public void TodoMarkerConversion_RunsOnceAtStart_OnlyThroughTheActions()
    {
        string root = RepoFiles.Root();
        string program = File.ReadAllText(Path.Combine(root, ProgramFile));

        int convert = program.IndexOf("actions.ConvertTodoMarkers()", StringComparison.Ordinal);
        Assert.True(convert >= 0);
        Assert.Equal(convert, program.LastIndexOf("actions.ConvertTodoMarkers()", StringComparison.Ordinal));
        Assert.True(convert < program.IndexOf("todos.Migrate();", StringComparison.Ordinal));
        List<string> callers = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor")
            .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains("TodoMarkerConversion.Run(", StringComparison.Ordinal))
            .ToList();
        Assert.Equal([ActionsFile], callers);
    }

    // ---- 341: the theme setting ----

    // 341 AC-7: data-theme="light" sets color-scheme light and keeps the light variables (no variable of its own),
    // data-theme="dark" sets color-scheme dark and exactly the media block's dark variables, the media block applies
    // only without data-theme="light", and app.css is the only stylesheet the page and editor use that queries the
    // system scheme.
    [Fact]
    public void Css_ThemeBlocks_FollowDataTheme()
    {
        string desktop = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder);
        string app = File.ReadAllText(Path.Combine(desktop, "wwwroot", "app.css"));
        string light = ThemeBlock(app, ":root {");
        string media = ThemeBlock(app, "@media (prefers-color-scheme: dark) {");
        string chosenLight = ThemeBlock(app, ":root[data-theme=\"light\"] {");
        string chosenDark = ThemeBlock(app, ":root[data-theme=\"dark\"] {");

        Assert.Contains("color-scheme: light dark;", light, StringComparison.Ordinal);
        Assert.Contains(":root:not([data-theme=\"light\"]) {", media, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(app, @"@media \(prefers-color-scheme"));
        Assert.Single(Regex.Matches(app, @":root\[data-theme=""light""\] \{"));
        Assert.Single(Regex.Matches(app, @":root\[data-theme=""dark""\] \{"));
        Assert.Matches(@"\{\s*color-scheme: light;\s*\}", chosenLight);
        Assert.Empty(Variables(chosenLight));
        Assert.Contains("color-scheme: dark;", chosenDark, StringComparison.Ordinal);

        Dictionary<string, string> mediaVars = Variables(media);
        Dictionary<string, string> darkVars = Variables(chosenDark);
        Assert.True(mediaVars.Count >= 20, string.Join(", ", mediaVars.Keys));
        Assert.Equal(mediaVars.OrderBy(p => p.Key, StringComparer.Ordinal), darkVars.OrderBy(p => p.Key, StringComparer.Ordinal));
        foreach (string name in darkVars.Keys)
        {
            Assert.Contains(name + ":", light, StringComparison.Ordinal);
        }

        // Text and grey keep 4.5:1 on the background and the panel in every block.
        foreach (string theme in new[] { light, media, chosenDark })
        {
            foreach (string background in new[] { "--background", "--panel" })
            {
                foreach (string text in new[] { "--text", "--grey" })
                {
                    double ratio = Contrast(Colour(theme, text), Colour(theme, background));
                    Assert.True(ratio >= 4.5, $"{text} on {background}: {ratio:F2}");
                }
            }
        }

        // Only .css files are scanned: theme.js needs the query to pick Mermaid's theme (AC-8).
        List<string> querying = Directory.EnumerateFiles(Path.Combine(desktop, "wwwroot"), "*.css", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(Path.Combine(desktop, "wwwroot"), f).Replace('\\', '/').StartsWith("commandbar/", StringComparison.Ordinal))
            .Concat(Directory.EnumerateFiles(Path.Combine(desktop, "editor", "src"), "*.css", SearchOption.AllDirectories))
            .Where(f => File.ReadAllText(f).Contains("prefers-color-scheme", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(desktop, f).Replace('\\', '/'))
            .ToList();
        Assert.Equal(["wwwroot/app.css"], querying);
    }

    // 341 (review round 1): the theme buttons sit in a row with a gap, the pressed one is filled with --accent-strong
    // and --on-accent text (4.5:1 in every theme block), and the empty result line takes no room.
    [Fact]
    public void Css_ThemeChoice_RowAndVisiblePressedState()
    {
        string app = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

        Assert.Matches(@"\.settings-panel \.theme-choice \{[^}]*display: flex;[^}]*gap: 6px;", app);
        string pressed = ThemeBlock(app, ".settings-panel .theme-choice button[aria-pressed=\"true\"] {");
        Assert.Contains("background: var(--accent-strong);", pressed, StringComparison.Ordinal);
        Assert.Contains("border-color: var(--accent-strong);", pressed, StringComparison.Ordinal);
        Assert.Contains("color: var(--on-accent);", pressed, StringComparison.Ordinal);
        Assert.DoesNotContain(".theme-result", app, StringComparison.Ordinal);

        string light = ThemeBlock(app, ":root {");
        foreach (string theme in new[] { light, ThemeBlock(app, "@media (prefers-color-scheme: dark) {"), ThemeBlock(app, ":root[data-theme=\"dark\"] {") })
        {
            // Every block sets both --accent-strong and --on-accent.
            double ratio = Contrast(Colour(theme, "--on-accent"), Colour(theme, "--accent-strong"));
            Assert.True(ratio >= 4.5, $"--on-accent on --accent-strong: {ratio:F2}");
        }
    }

    // 341: text fields take the root's colour scheme, so a chosen theme reaches their native parts too.
    [Fact]
    public void Css_TextFields_InheritColourScheme()
    {
        string app = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

        Assert.Single(Regex.Matches(app, "color-scheme: light dark;"));
        Assert.Matches(@"input\[type=""password""\] \{[^}]*color-scheme: inherit;", app);
    }

    // ---- 575: the Cream theme ----

    private const string CreamFrameHead = ":root[data-theme=\"cream\"] {";
    private const string CreamCardHead = ":root[data-theme=\"cream\"] .current-region,";
    private const string CreamTopBarHead = ":root[data-theme=\"cream\"] .top-bar {";

    // 575 AC-5: the frame block and the card block (main and right regions, dialogs) come after the media block, set
    // their colour scheme and every custom property of the first :root block and every --code-* variable editor.css
    // uses, so no OS-dark value leaks in; the top bar takes exactly the frame's values back.
    [Fact]
    public void Css_Cream_FrameAndCardBlocks_DeclareEveryVariable()
    {
        string desktop = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder);
        string app = File.ReadAllText(Path.Combine(desktop, "wwwroot", "app.css"));
        string editor = File.ReadAllText(Path.Combine(desktop, "editor", "src", "editor.css"));
        string frame = ThemeBlock(app, CreamFrameHead);
        string card = ThemeBlock(app, CreamCardHead);
        string topBar = ThemeBlock(app, CreamTopBarHead);

        int media = app.IndexOf("@media (prefers-color-scheme: dark) {", StringComparison.Ordinal);
        Assert.True(app.IndexOf(CreamFrameHead, StringComparison.Ordinal) > media);
        Assert.True(app.IndexOf(CreamCardHead, StringComparison.Ordinal) > media);
        Assert.Single(Regex.Matches(app, Regex.Escape(CreamFrameHead)));
        Assert.Matches(
            @"^:root\[data-theme=""cream""\] \.current-region,\s*:root\[data-theme=""cream""\] \.todos-region,\s*"
            + @":root\[data-theme=""cream""\] \.dialog \{",
            card);
        Assert.Contains("color-scheme: dark;", frame, StringComparison.Ordinal);
        Assert.Contains("color-scheme: light;", card, StringComparison.Ordinal);
        Assert.Contains("color-scheme: dark;", topBar, StringComparison.Ordinal);

        Dictionary<string, string> rootVars = Variables(ThemeBlock(app, ":root {"));
        Dictionary<string, string> frameVars = Variables(frame);
        Dictionary<string, string> cardVars = Variables(card);
        Assert.True(rootVars.Count >= 20, string.Join(", ", rootVars.Keys));
        List<string> codeVars = Regex.Matches(editor, @"var\((--code-[a-z-]+)\)").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.True(codeVars.Count >= 9, string.Join(", ", codeVars));
        foreach (string name in rootVars.Keys.Concat(codeVars).Append("--selected-row"))
        {
            Assert.True(frameVars.ContainsKey(name), "frame " + name);
            Assert.True(cardVars.ContainsKey(name), "card " + name);
        }

        foreach (string name in frameVars.Keys)
        {
            Assert.True(cardVars.ContainsKey(name), "card " + name);
            // 583: a derived key follows the block's own --text.
            string value = ThemeColours.IsDerived(name[2..]) ? "^var\\(--text\\)$" : "^#[0-9a-f]{6}$";
            Assert.Matches(value, frameVars[name]);
            Assert.Matches(value, cardVars[name]);
        }

        Assert.Equal(frameVars.OrderBy(p => p.Key, StringComparer.Ordinal), Variables(topBar).OrderBy(p => p.Key, StringComparer.Ordinal));
        Assert.Contains("--tag-bg", cardVars.Keys);
        Assert.Contains("--tag-text", cardVars.Keys);
    }

    // 575 AC-6: in both Cream blocks the text colours keep 4.5:1 on the background and the panel, the accent text on
    // the accent, the text on the selected row (frame), the tag chip text on its tint (card), every code colour on the
    // code background, and the text and grey on both task line backgrounds.
    [Fact]
    public void Css_Cream_Contrast()
    {
        string app = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));
        string frame = ThemeBlock(app, CreamFrameHead);
        string card = ThemeBlock(app, CreamCardHead);

        void AtLeast(string block, string text, string background)
        {
            double ratio = Contrast(Colour(block, text), Colour(block, background));
            Assert.True(ratio >= 4.5, $"{block[..30]}: {text} on {background}: {ratio:F2}");
        }

        foreach (string theme in new[] { frame, card })
        {
            foreach (string background in new[] { "--background", "--panel" })
            {
                foreach (string text in new[] { "--text", "--grey", "--accent-strong", "--red", "--yellow" })
                {
                    AtLeast(theme, text, background);
                }
            }

            AtLeast(theme, "--on-accent", "--accent");
            AtLeast(theme, "--on-accent", "--accent-strong");
            foreach (string name in Variables(theme).Keys.Where(k => k.StartsWith("--code-", StringComparison.Ordinal) && k != "--code-bg"))
            {
                AtLeast(theme, name, "--code-bg");
            }
        }

        AtLeast(frame, "--text", "--selected-row");
        AtLeast(card, "--tag-text", "--tag-bg");
    }

    // ---- 577: the card layout in every theme ----

    // The theme blocks that declare colours (not :root[data-theme="light"], which inherits the first :root block), by
    // theme name.
    private static (string Name, string Block)[] ColourBlocks(string app) =>
    [
        ("Light", ThemeBlock(app, ":root {")),
        ("System dark", ThemeBlock(app, "@media (prefers-color-scheme: dark) {")),
        ("Dark", ThemeBlock(app, ":root[data-theme=\"dark\"] {")),
        ("Cream frame", ThemeBlock(app, CreamFrameHead)),
        ("Cream card", ThemeBlock(app, CreamCardHead)),
        ("Cream top bar", ThemeBlock(app, CreamTopBarHead)),
    ];

    // The top-level rules of app.css (outside the @media block, comments dropped) whose selectors name no
    // [data-theme=, as (selector list joined by ", ", body).
    private static List<(string Selector, string Body)> UnscopedRules(string app)
    {
        string media = ThemeBlock(app, "@media (prefers-color-scheme: dark) {");
        return CssRules(app.Replace(media, string.Empty, StringComparison.Ordinal))
            .Where(r => !r.Selector.Contains("[data-theme=", StringComparison.Ordinal))
            .Select(r => (string.Join(", ", r.Selector.Split(',').Select(sel => sel.Trim())), r.Body))
            .ToList();
    }

    // The body of the one unscoped rule with exactly this selector list.
    private static string UnscopedRule(string app, string selector) =>
        Assert.Single(UnscopedRules(app), r => r.Selector == selector).Body;

    // 577 AC-1: every colour block declares the frame, selected row and tag colours, and each theme keeps its text,
    // grey, selected row, tag chip and focus ring readable on them.
    [Fact]
    public void Css_CardLayout_ThemeColoursReadable()
    {
        string app = AppCss();
        foreach ((string name, string block) in ColourBlocks(app))
        {
            foreach (string variable in new[] { "--frame", "--selected-row", "--tag-bg", "--tag-text" })
            {
                Assert.True(Variables(block).ContainsKey(variable), $"{name}: {variable}");
            }

            void AtLeast(double minimum, string text, string background)
            {
                double ratio = Contrast(Colour(block, text), Colour(block, background));
                Assert.True(ratio >= minimum, $"{name}: {text} on {background}: {ratio:F2}");
            }

            foreach (string text in new[] { "--text", "--grey" })
            {
                foreach (string background in new[] { "--frame", "--background", "--panel" })
                {
                    AtLeast(4.5, text, background);
                }
            }

            AtLeast(4.5, "--text", "--selected-row");
            AtLeast(4.5, "--tag-text", "--tag-bg");
            AtLeast(3, "--accent-strong", "--frame");
            AtLeast(3, "--accent-strong", "--background");
        }

        Assert.Empty(Variables(ThemeBlock(app, ":root[data-theme=\"light\"] {")));
    }

    // 577 AC-2: the body, the layout and the left sidebar are the frame; the layout leaves 8px on its top and right,
    // and the separators keep their columns.
    [Fact]
    public void Css_CardLayout_Frame()
    {
        string app = AppCss();
        Assert.Contains(UnscopedRules(app), r => r.Selector == "body" && r.Body.Contains("background: var(--frame);", StringComparison.Ordinal));
        string layout = UnscopedRule(app, ".layout");
        Assert.Contains("background: var(--frame);", layout, StringComparison.Ordinal);
        Assert.Contains("padding-right: 8px;", layout, StringComparison.Ordinal);
        Assert.Contains("padding-top: 8px;", layout, StringComparison.Ordinal);
        Assert.Contains("grid-template-columns: 56px var(--left-width, 240px) 6px minmax(0, 1fr) 6px var(--right-width, 280px);", layout, StringComparison.Ordinal);
        Assert.Contains("grid-column: 3;", UnscopedRule(app, ".layout > .left-resizer"), StringComparison.Ordinal);
        Assert.Contains("grid-column: 5;", UnscopedRule(app, ".layout > .right-resizer"), StringComparison.Ordinal);

        string notes = UnscopedRule(app, ".notes-region");
        Assert.Contains("background: var(--frame);", notes, StringComparison.Ordinal);
        Assert.Contains("border-right: none;", notes, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"border-right:\s*1px", string.Concat(UnscopedRules(app).Where(r => r.Selector.Split(", ").Contains(".notes-region")).Select(r => r.Body)));
    }

    // 577 AC-3: the main and right regions are rounded cards with an 8px bottom gap; a collapsed right rail is flat on
    // the frame.
    [Fact]
    public void Css_CardLayout_Cards()
    {
        string app = AppCss();
        string cards = UnscopedRule(app, ".current-region, .todos-region");
        Assert.Contains("background: var(--background);", cards, StringComparison.Ordinal);
        Match radius = Regex.Match(cards, @"border-radius: (\d+)px;");
        Assert.True(radius.Success);
        Assert.InRange(int.Parse(radius.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 14, 16);
        Assert.Contains("border-left: none;", cards, StringComparison.Ordinal);
        Assert.Contains("border-right: none;", cards, StringComparison.Ordinal);
        Assert.Contains("margin-bottom: 8px;", cards, StringComparison.Ordinal);

        string rail = UnscopedRule(app, ".layout.right-collapsed > .todos-region");
        Assert.Contains("background: var(--frame);", rail, StringComparison.Ordinal);
        Assert.Contains("border-radius: 0;", rail, StringComparison.Ordinal);
    }

    // 577 AC-4: buttons are pills and a tag chip is a tinted pill (:root .chip.tag outranks editor.css's
    // .note-editor-body .chip).
    [Fact]
    public void Css_CardLayout_Pills()
    {
        string app = AppCss();
        Assert.Contains("border-radius: 999px;", UnscopedRule(app, "button, .tag-button"), StringComparison.Ordinal);
        // The editor's own .note-editor-body .chip rule loads later, so :root raises the tag rule above it.
        string chip = UnscopedRule(app, ":root .chip.tag");
        Assert.Contains("background: var(--tag-bg);", chip, StringComparison.Ordinal);
        Assert.Contains("color: var(--tag-text);", chip, StringComparison.Ordinal);
        Assert.Contains("border-radius: 999px;", chip, StringComparison.Ordinal);
        Assert.Contains("border-color: transparent;", chip, StringComparison.Ordinal);
    }

    // 577 AC-5: the icon buttons of the top bar and the notes bar and the sidebar toggles are round.
    [Theory]
    [InlineData(".top-bar-buttons button")]
    [InlineData(".top-bar-start button")]
    public void Css_CardLayout_RoundIconButtons(string selector)
    {
        string body = UnscopedRule(AppCss(), selector);
        Match width = Regex.Match(body, @"(?m)^\s*width: (\d+px);");
        Match height = Regex.Match(body, @"(?m)^\s*height: (\d+px);");
        Assert.True(width.Success && height.Success, selector);
        Assert.Equal(width.Groups[1].Value, height.Groups[1].Value);
        Assert.Contains("border-radius: 50%;", body, StringComparison.Ordinal);
    }

    // 641 AC-1 to AC-3, AC-5: the strip's buttons and the sidebar toggles are rounded squares, the same in every theme.
    [Theory]
    [InlineData(".activity-strip button", 42)]
    [InlineData(".sidebar-toggle", 24)]
    public void Css_CardLayout_RoundedSquareIconButtons(string selector, int side)
    {
        string css = AppCss();
        string body = UnscopedRule(css, selector);
        Assert.Matches(@"(?m)^\s*width: " + side + "px;", body);
        Assert.Matches(@"(?m)^\s*height: " + side + "px;", body);
        Match radius = Regex.Match(body, @"(?m)^\s*border-radius: (\d+)px;");
        Assert.True(radius.Success, selector);
        Assert.True(int.Parse(radius.Groups[1].Value) < side / 2, selector);
        Assert.DoesNotContain("50%", body, StringComparison.Ordinal);
        foreach ((string Selector, string Body) r in CssRules(css))
        {
            if (r.Selector.Contains("data-theme", StringComparison.Ordinal) && r.Selector.Contains(selector, StringComparison.Ordinal))
            {
                Assert.DoesNotContain("border-radius", r.Body, StringComparison.Ordinal);
            }
        }
    }

    // 642 AC-6, AC-7: the left toggle keeps its 42px button, the logo svg is sized inside it and has fixed colours.
    [Fact]
    public void Css_LeftToggle_LogoSizedAndHasFeedback()
    {
        string app = AppCss();
        Assert.Contains("height: 42px;", UnscopedRule(app, ".activity-strip button"), StringComparison.Ordinal);
        Assert.Contains("width: 42px;", UnscopedRule(app, ".activity-strip button"), StringComparison.Ordinal);
        string logo = UnscopedRule(app, ".activity-strip .left-toggle svg.toggle-mark");
        int h = int.Parse(Regex.Match(logo, @"height: (\d+)px;").Groups[1].Value);
        int w = int.Parse(Regex.Match(logo, @"width: (\d+)px;").Groups[1].Value);
        Assert.Equal(30, h);
        Assert.Equal(30, w);
        Assert.Contains("filter:", UnscopedRule(app, ".activity-strip .left-toggle:hover"), StringComparison.Ordinal);
        Assert.Contains("outline:", UnscopedRule(app, ".activity-strip .left-toggle:focus-visible"), StringComparison.Ordinal);
        Assert.Contains("filter:", UnscopedRule(app, ".activity-strip .left-toggle:active"), StringComparison.Ordinal);

        string main = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "Main.razor"));
        int start = main.IndexOf("<svg class=\"toggle-mark\"", StringComparison.Ordinal);
        Assert.True(start > 0);
        string svg = main.Substring(start, main.IndexOf("</svg>", start, StringComparison.Ordinal) - start);
        Assert.DoesNotContain("currentColor", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("var(", svg, StringComparison.Ordinal);
        // 653 AC-6: the folded book has no ids and no <defs>, so nothing can clash or need a theme rule.
        Assert.DoesNotContain("id=", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("<defs", svg, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(app, @"@media \(prefers-color-scheme"));
    }

    // 608 AC-10: six fixed columns, each region placed by its class (never :first-child/:last-child); the strip's
    // buttons are 42px rounded squares with 26px icons and the accent focus ring; no rule of the old notes bar is left.
    [Fact]
    public void Css_ActivityStrip_ColumnsAndButtons()
    {
        string app = AppCss();
        Assert.Contains("grid-template-columns: 56px var(--left-width, 240px) 6px minmax(0, 1fr) 6px var(--right-width, 280px);", UnscopedRule(app, ".layout"), StringComparison.Ordinal);
        Assert.Contains("grid-template-columns: 56px 0 0 minmax(0, 1fr) 6px var(--right-width, 280px);", UnscopedRule(app, ".layout.left-collapsed"), StringComparison.Ordinal);
        Assert.Contains("grid-template-columns: 56px var(--left-width, 240px) 6px minmax(0, 1fr) 0 32px;", UnscopedRule(app, ".layout.right-collapsed"), StringComparison.Ordinal);
        Assert.Contains("grid-template-columns: 56px 0 0 minmax(0, 1fr) 0 32px;", UnscopedRule(app, ".layout.left-collapsed.right-collapsed"), StringComparison.Ordinal);
        // 695: row 1 is the top bar's; the strip, the left sidebar and its separator take both rows, the rest row 2.
        Assert.Contains(
            "grid-template-rows: max(var(--top-bar-height), calc(var(--caption-height, 0px) - 8px)) minmax(0, 1fr);",
            UnscopedRule(app, ".layout"),
            StringComparison.Ordinal);
        string[] regions = [".activity-strip", ".notes-region", ".left-resizer", ".current-region", ".right-resizer", ".todos-region"];
        for (int i = 0; i < regions.Length; i++)
        {
            string body = UnscopedRule(app, ".layout > " + regions[i]);
            Assert.Contains($"grid-column: {i + 1};", body, StringComparison.Ordinal);
            Assert.Contains(i < 3 ? "grid-row: 1 / 3;" : "grid-row: 2;", body, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(UnscopedRules(app), r => r.Selector.StartsWith(".layout > ", StringComparison.Ordinal) && r.Selector.Contains("-child", StringComparison.Ordinal));

        string strip = UnscopedRule(app, ".activity-strip");
        Assert.Contains("background: var(--frame);", strip, StringComparison.Ordinal);
        Assert.Contains("color: var(--text);", strip, StringComparison.Ordinal);
        Assert.Contains("flex-direction: column;", strip, StringComparison.Ordinal);
        string button = UnscopedRule(app, ".activity-strip button");
        Assert.Matches(@"(?m)^\s*width: 42px;", button);
        Assert.Matches(@"(?m)^\s*height: 42px;", button);
        Assert.Matches(@"(?m)^\s*border-radius: 8px;", button);
        Assert.DoesNotContain("50%", button, StringComparison.Ordinal);
        string svg = UnscopedRule(app, ".activity-strip button svg");
        Assert.Contains("width: 26px;", svg, StringComparison.Ordinal);
        Assert.Contains("height: 26px;", svg, StringComparison.Ordinal);
        Assert.Contains("outline: 2px solid var(--accent-strong);", UnscopedRule(app, ".activity-strip button:focus-visible"), StringComparison.Ordinal);
        Assert.Contains("color: var(--accent-strong);", UnscopedRule(app, ".activity-strip button:hover"), StringComparison.Ordinal);
        Assert.DoesNotContain(".notes-bar", app, StringComparison.Ordinal);
    }

    // 608 AC-11: in every colour block the strip's text keeps 4.5:1 on the frame, and the accent (hover, focus ring)
    // 3:1.
    [Fact]
    public void Css_ActivityStrip_ThemeContrast()
    {
        foreach ((string name, string block) in ColourBlocks(AppCss()))
        {
            double text = Contrast(Colour(block, "--text"), Colour(block, "--frame"));
            Assert.True(text >= 4.5, $"{name}: --text on --frame: {text:F2}");
            double accent = Contrast(Colour(block, "--accent-strong"), Colour(block, "--frame"));
            Assert.True(accent >= 3, $"{name}: --accent-strong on --frame: {accent:F2}");
        }
    }

    // 695 AC-6: the search pill (unscoped, in no theme block) is a rounded field on the panel colour with a line
    // border and grey text, at most 480px wide, cuts its text and shows the accent focus ring; its slot is centred, and
    // in every colour block (the Cream top bar's too) --grey and --text read at 4.5:1 on --panel and --frame.
    [Fact]
    public void Css_TopBar_SearchPill()
    {
        string app = AppCss();
        string pill = UnscopedRule(app, ".top-bar-search button.search-open");
        foreach (string declaration in new[]
        {
            "border-radius: 999px;", "background: var(--panel);", "border: 1px solid var(--line);", "color: var(--grey);",
        })
        {
            Assert.Contains(declaration, pill, StringComparison.Ordinal);
        }

        Match max = Regex.Match(pill, @"(?m)^\s*max-width: (\d+)px;");
        Assert.True(max.Success);
        Assert.InRange(int.Parse(max.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 1, 480);
        Assert.Contains("text-overflow: ellipsis;", UnscopedRule(app, ".search-open-text"), StringComparison.Ordinal);
        Assert.Contains(
            "outline: 2px solid var(--accent-strong);",
            UnscopedRule(app, ".top-bar-search button.search-open:focus-visible"),
            StringComparison.Ordinal);
        // The centred item stays inside its grid column (else it keeps its text's width and overlaps the buttons),
        // and the pill clips what doesn't fit.
        string search = UnscopedRule(app, ".top-bar-search");
        Assert.Contains("justify-self: center;", search, StringComparison.Ordinal);
        Assert.Contains("max-width: 100%;", search, StringComparison.Ordinal);
        Assert.Contains("min-width: 0;", search, StringComparison.Ordinal);
        Assert.Contains("overflow: hidden;", pill, StringComparison.Ordinal);
        Assert.DoesNotContain(
            CssRules(app),
            r => r.Selector.Contains("data-theme", StringComparison.Ordinal)
                && (r.Selector.Contains("search-open", StringComparison.Ordinal) || r.Selector.Contains("top-bar-search", StringComparison.Ordinal)));

        foreach ((string name, string block) in ColourBlocks(app))
        {
            foreach (string text in new[] { "--grey", "--text" })
            {
                foreach (string background in new[] { "--panel", "--frame" })
                {
                    double ratio = Contrast(Colour(block, text), Colour(block, background));
                    Assert.True(ratio >= 4.5, $"{name}: {text} on {background}: {ratio:F2}");
                }
            }
        }
    }

    // 577 AC-6: a todo's checkbox is drawn round with a grey ring, filled with the accent while checked, keeps the
    // checkbox focus ring and stays a real checkbox in every panel.
    [Fact]
    public void Css_CardLayout_RoundTodoCheckbox()
    {
        string app = AppCss();
        string box = UnscopedRule(app, ".todo input.done");
        Assert.Contains("appearance: none;", box, StringComparison.Ordinal);
        Assert.Contains("border-radius: 50%;", box, StringComparison.Ordinal);
        Assert.Matches(@"border: [0-9.]+px solid var\(--grey\);", box);
        string checkedBox = UnscopedRule(app, ".todo input.done:checked");
        Assert.Contains("background: var(--accent-strong);", checkedBox, StringComparison.Ordinal);
        // PR review: a shape cue as well, not only the accent colour; 590: a tick over the fill (was a dot in the ring).
        string tick = UnscopedRule(app, ".todo input.done:checked + .tick");
        Assert.Contains("border-right: 2px solid var(--on-accent);", tick, StringComparison.Ordinal);
        Assert.Contains("border-bottom: 2px solid var(--on-accent);", tick, StringComparison.Ordinal);
        // 657: the group also rings a todo's priority picker.
        Assert.Contains("outline: 2px solid var(--accent-strong);", UnscopedRule(app, "input[type=\"checkbox\"]:focus-visible, select.code-language:focus-visible, .todo select.todo-priority:focus-visible"), StringComparison.Ordinal);
        foreach ((string Selector, string Body) rule in CssRules(app).Where(r => r.Selector.Contains("input", StringComparison.Ordinal)))
        {
            Assert.DoesNotMatch(@"outline:\s*(none|0)\b", rule.Body);
        }

        string desktop = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder);
        foreach (string panel in new[] { "TodoPanel.razor", "AllTodosPanel.razor", "MeetingTodosPanel.razor" })
        {
            Assert.Contains("<input type=\"checkbox\" class=\"done\"", File.ReadAllText(Path.Combine(desktop, panel)), StringComparison.Ordinal);
        }
    }

    // ---- 590: two-line todo rows with a tick ----

    // 590 AC-2: the meta line is grey and small, its date grey whatever its class; Overdue and an overdue row's time
    // are in the accent.
    [Fact]
    public void Css_TodoRows_MetaLineGreyOverdueAccent()
    {
        string app = AppCss();
        string meta = UnscopedRule(app, ".todo-meta");
        Assert.Contains("color: var(--grey);", meta, StringComparison.Ordinal);
        Match size = Regex.Match(meta, @"font-size: (\d+)px;");
        Assert.True(size.Success);
        Assert.InRange(int.Parse(size.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 11, 12);
        Assert.Contains("color: var(--grey);", UnscopedRule(app, ".todo-meta .date"), StringComparison.Ordinal);
        Assert.Contains("color: var(--accent-strong);", UnscopedRule(app, ".todo-meta .overdue-label"), StringComparison.Ordinal);
        Assert.Contains("color: var(--accent-strong);", UnscopedRule(app, ".overdue-label ~ .time"), StringComparison.Ordinal);
        // The overdue time rule comes after the grey .todo .time rule of the same weight, so it wins.
        List<(string Selector, string Body)> rules = UnscopedRules(app);
        Assert.True(
            rules.FindIndex(r => r.Selector == ".overdue-label ~ .time") > rules.FindIndex(r => r.Selector == ".todo .time"));
    }

    // 1073 AC-3: the person page's Overdue label looks like the todo list's (Css_TodoRows_ThemeContrast and
    // Css_Cream_Contrast check that colour in every theme) and never shrinks.
    [Fact]
    public void Css_PersonPanel_OverdueLabelLikeTodoList()
    {
        string app = AppCss();
        string label = UnscopedRule(app, ".person-panel .overdue-label");
        Assert.Contains("color: var(--accent-strong);", label, StringComparison.Ordinal);
        Assert.Contains("flex: none;", label, StringComparison.Ordinal);
        Assert.Equal(UnscopedRule(app, ".todo-meta .overdue-label"), label);
    }

    // 590 AC-3: the body is a column, the meta line one row that cuts its overflow, the checkbox on the first line.
    [Fact]
    public void Css_TodoRows_TwoLineLayout()
    {
        string app = AppCss();
        string body = UnscopedRule(app, ".todo-body");
        Assert.Contains("display: flex;", body, StringComparison.Ordinal);
        Assert.Contains("flex-direction: column;", body, StringComparison.Ordinal);
        Assert.Contains("min-width: 0;", body, StringComparison.Ordinal);
        Assert.Contains("flex: 1 1 auto;", body, StringComparison.Ordinal);
        string meta = UnscopedRule(app, ".todo-meta");
        Assert.Contains("white-space: nowrap;", meta, StringComparison.Ordinal);
        Assert.Contains("overflow: hidden;", meta, StringComparison.Ordinal);
        Assert.Matches(@"align-items: (flex-start|baseline);", UnscopedRule(app, ".todo-line"));
    }

    // 590 AC-4, AC-5: --accent-strong and --grey are readable on the background and the panel, and --on-accent (the
    // tick) on --accent-strong, in every theme.
    [Fact]
    public void Css_TodoRows_ThemeContrast()
    {
        foreach ((string name, string block) in ColourBlocks(AppCss()))
        {
            void AtLeast(double minimum, string text, string background)
            {
                double ratio = Contrast(Colour(block, text), Colour(block, background));
                Assert.True(ratio >= minimum, $"{name}: {text} on {background}: {ratio:F2}");
            }

            foreach (string text in new[] { "--accent-strong", "--grey" })
            {
                AtLeast(4.5, text, "--background");
                AtLeast(4.5, text, "--panel");
            }

            AtLeast(3, "--on-accent", "--accent-strong");
        }
    }

    // 590 AC-5: every todo checkbox is followed by its aria-hidden tick; the tick is a shape in --on-accent over the
    // box, lets clicks through and shows only while checked; still no url( in app.css.
    [Fact]
    public void Css_TodoRows_TickAfterEveryCheckbox()
    {
        string desktop = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder);
        foreach (string panel in new[] { "TodoPanel.razor", "AllTodosPanel.razor", "MeetingTodosPanel.razor" })
        {
            string source = File.ReadAllText(Path.Combine(desktop, panel));
            MatchCollection boxes = Regex.Matches(source, @"<input type=""checkbox"" class=""done""[\s\S]*?/>\s*(?<next><[^>]*>(</span>)?)");
            Assert.NotEmpty(boxes);
            Assert.Equal(Regex.Matches(source, @"<input type=""checkbox"" class=""done""").Count, boxes.Count);
            Assert.All(boxes, m => Assert.Equal("<span class=\"tick\" aria-hidden=\"true\"></span>", m.Groups["next"].Value));
        }

        string app = AppCss();
        string tick = UnscopedRule(app, ".todo .tick");
        Assert.Contains("pointer-events: none;", tick, StringComparison.Ordinal);
        Assert.Contains("display: none;", tick, StringComparison.Ordinal);
        string shown = UnscopedRule(app, ".todo input.done:checked + .tick");
        Assert.Contains("display: block;", shown, StringComparison.Ordinal);
        Assert.Contains("position: absolute;", shown, StringComparison.Ordinal);
        Assert.Matches(@"transform: rotate\(", shown);
        Assert.Contains("position: relative;", UnscopedRule(app, ".todo-line"), StringComparison.Ordinal);
        Assert.DoesNotContain("url(", app, StringComparison.Ordinal);
    }

    // 611 AC-1, AC-3 to AC-6: the tick is drawn in --on-accent, readable on the fill in the cream block too (the
    // other three blocks are covered by Css_ThemeChoice_RowAndVisiblePressedState), fits the 16px box, and the box
    // stays a real checkbox.
    [Fact]
    public void Css_TodoTick_ReadableFitsAndBoxStaysCheckbox()
    {
        string app = AppCss();
        string shown = UnscopedRule(app, ".todo input.done:checked + .tick");
        Assert.Equal(2, Regex.Matches(shown, @"border-(bottom|right): 2px solid var\(--on-accent\);").Count);

        string cream = ThemeBlock(app, CreamFrameHead);
        double ratio = Contrast(Colour(cream, "--on-accent"), Colour(cream, "--accent-strong"));
        Assert.True(ratio >= 3, $"cream --on-accent on --accent-strong: {ratio:F2}");

        // Measured from the top-left of the .todo-line (the tick's containing block); the box starts 2px down.
        int Px(string name) => int.Parse(Regex.Match(shown, name + @": (\d+)px;").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(Px("left"), 0, 16 - Px("width"));
        Assert.InRange(Px("top") - 2, 0, 16 - Px("height"));

        string box = UnscopedRule(app, ".todo input.done");
        Assert.Contains("appearance: none;", box, StringComparison.Ordinal);
        Assert.Contains("height: 16px;", box, StringComparison.Ordinal);
        Assert.Contains("width: 16px;", box, StringComparison.Ordinal);
        foreach ((string selector, string body) in CssRules(app))
        {
            if (selector.Contains("input.done", StringComparison.Ordinal))
            {
                Assert.DoesNotContain("pointer-events", body, StringComparison.Ordinal);
            }
        }

        string docs = File.ReadAllText(Path.Combine(RepoFiles.Root(), "docs", "desktop-editor.md"));
        Assert.Matches(@"input\.done`[^.]*tick", docs);
    }

    // 590 AC-7: one rule makes every todo group heading a small grey label; no other rule sets their colour or size.
    [Fact]
    public void Css_TodoRows_GroupHeadings()
    {
        string app = AppCss();
        string[] headings = [".all-todos-panel .all-todos-group h3", ".meeting-todos h3", ".todos .waiting-for h3"];
        string rule = UnscopedRule(app, string.Join(", ", headings));
        Assert.Contains("color: var(--grey);", rule, StringComparison.Ordinal);
        Match size = Regex.Match(rule, @"font-size: (\d+)px;");
        Assert.True(size.Success);
        Assert.True(int.Parse(size.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) <= 13);
        Assert.Contains("font-weight: 600;", rule, StringComparison.Ordinal);
        foreach ((string selector, string body) in CssRules(app))
        {
            string[] selectors = selector.Split(',').Select(sel => sel.Trim()).ToArray();
            if (selectors.Length == headings.Length && headings.All(selectors.Contains))
            {
                continue;
            }

            if (selectors.Any(sel => headings.Contains(sel) || sel == "h3"))
            {
                Assert.DoesNotMatch(@"(^|[;\s])(color|font-size|font)\s*:", body);
            }
        }
    }

    // 577 AC-7: a bold, tight title and a small grey h2 label.
    [Fact]
    public void Css_CardLayout_TitleAndLabels()
    {
        string app = AppCss();
        string h1 = UnscopedRule(app, "h1");
        Assert.Contains("font-weight: 700;", h1, StringComparison.Ordinal);
        Assert.Matches(@"letter-spacing: -[0-9.]+(em|px);", h1);
        string h2 = UnscopedRule(app, "h2");
        Assert.Contains("color: var(--grey);", h2, StringComparison.Ordinal);
        Match size = Regex.Match(h2, @"font-size: (\d+)px;");
        Assert.True(size.Success);
        Assert.True(int.Parse(size.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) <= 13);
    }

    // 697 AC-1: the page title is 24px, bold and slightly tight, and keeps its colour and shrink; no theme rule sets a
    // weight, spacing or radius (577 AC-9 checks every theme rule).
    [Fact]
    public void Css_PageHeader_Title()
    {
        string title = UnscopedRule(AppCss(), ".editor-bar .note-title, .panel-bar h2");
        Assert.Contains("font-size: 24px;", title, StringComparison.Ordinal);
        Assert.Contains("font-weight: 700;", title, StringComparison.Ordinal);
        Assert.Matches(@"letter-spacing: -[0-9.]+(em|px);", title);
        Assert.Contains("color: var(--accent-strong);", title, StringComparison.Ordinal);
        Assert.Contains("min-width: 0;", title, StringComparison.Ordinal);
        Assert.Contains("margin: 0;", title, StringComparison.Ordinal);
        Assert.Contains("text-transform: none;", title, StringComparison.Ordinal);
    }

    // 697 AC-2: the subtitle is a small, unscoped grey line.
    [Fact]
    public void Css_PageHeader_Subtitle()
    {
        string subtitle = UnscopedRule(AppCss(), ".page-subtitle");
        Assert.Contains("color: var(--grey);", subtitle, StringComparison.Ordinal);
        Match size = Regex.Match(subtitle, @"font-size: (\d+)px;");
        Assert.True(size.Success);
        Assert.InRange(int.Parse(size.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 12, 13);
        Assert.DoesNotContain(CssRules(AppCss()), r => r.Selector.Contains("page-subtitle", StringComparison.Ordinal)
            && (r.Selector.Contains("[data-theme=", StringComparison.Ordinal) || r.Selector.Contains(":root", StringComparison.Ordinal)));
    }

    // 697 AC-3: the bar's buttons are pills grouped at the right, the format bar's too; the icon close keeps its
    // 32px rounded square; none of them drops its focus outline.
    [Fact]
    public void Css_PageHeader_PillActions()
    {
        string app = AppCss();
        Assert.Contains("margin-left: auto;", UnscopedRule(app, ".panel-bar > button:first-of-type"), StringComparison.Ordinal);
        foreach (string selector in new[] { ".panel-bar > button", ".format-bar button" })
        {
            string body = UnscopedRule(app, selector);
            Assert.Contains("border-radius: 999px;", body, StringComparison.Ordinal);
            Assert.Contains("white-space: nowrap;", body, StringComparison.Ordinal);
            Assert.Contains("flex: none;", body, StringComparison.Ordinal);
        }

        Assert.Contains("font-size: 13px;", UnscopedRule(app, ".format-bar button"), StringComparison.Ordinal);
        string close = UnscopedRule(app, ".page .close");
        Assert.Matches(@"(?m)^\s*width: 32px;", close);
        Assert.Matches(@"(?m)^\s*height: 32px;", close);
        Assert.Contains("border-radius: 6px;", close, StringComparison.Ordinal);
        foreach ((string selector, string body) in CssRules(app))
        {
            if (selector.Split(',').Select(sel => sel.Trim()).Any(sel =>
                sel.StartsWith(".panel-bar", StringComparison.Ordinal) || sel.StartsWith(".format-bar", StringComparison.Ordinal)
                || sel.StartsWith(".page .close", StringComparison.Ordinal)))
            {
                Assert.DoesNotMatch(@"outline:\s*(none|0)\b", body);
            }
        }
    }

    // 697 AC-6: only the note editor and the appointment page render a subtitle.
    [Fact]
    public void PageSubtitle_OnlyInNoteEditorAndAppointmentPage()
    {
        string root = RepoFiles.Root();
        string[] files = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".razor")
            .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains("page-subtitle", StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(["AppointmentPanel.razor", "NoteEditor.razor"], files);
    }

    // 696 AC-8: the bodies of every unscoped rule whose selector list names exactly this selector, joined.
    private static string UnscopedBodies(string app, string selector) =>
        string.Join("\n", UnscopedRules(app).Where(r => r.Selector.Split(", ").Contains(selector)).Select(r => r.Body));

    // 696 AC-8: the row icons are small, grey and fixed; the rows put icon and label side by side; the fold buttons
    // look like the grey h2 label and keep a visible focus ring. None of it is theme scoped.
    [Fact]
    public void Css_SidebarIconRows_UnscopedRules()
    {
        string app = AppCss();
        string icon = UnscopedBodies(app, ".row-icon");
        Match width = Regex.Match(icon, @"(?m)^\s*width: (\d+)px;");
        Match height = Regex.Match(icon, @"(?m)^\s*height: (\d+)px;");
        Assert.True(width.Success && height.Success);
        Assert.Equal(width.Groups[1].Value, height.Groups[1].Value);
        Assert.InRange(int.Parse(width.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 14, 18);
        Assert.Contains("flex: none;", icon, StringComparison.Ordinal);
        Assert.Contains("color: var(--grey);", icon, StringComparison.Ordinal);

        foreach (string row in new[] { ".note-list .note .name", ".saved-search-row .saved-search" })
        {
            string body = UnscopedBodies(app, row);
            Assert.Contains("display: flex;", body, StringComparison.Ordinal);
            Assert.Matches(@"(?m)^\s*gap: \d+px;", body);
            Assert.Contains("align-items: center;", body, StringComparison.Ordinal);
        }

        string fold = UnscopedBodies(app, ".section-fold");
        foreach (string declaration in new[] { "color: inherit;", "font: inherit;", "background: none;", "border: none;" })
        {
            Assert.Contains(declaration, fold, StringComparison.Ordinal);
        }

        Assert.Contains(
            "outline: 2px solid var(--accent-strong);",
            UnscopedBodies(app, ".section-fold:focus-visible"),
            StringComparison.Ordinal);
        foreach ((string selector, string body) in CssRules(app))
        {
            if (selector.Contains("section-fold", StringComparison.Ordinal))
            {
                Assert.DoesNotMatch(@"outline:\s*(none|0)\b", body);
            }

            Assert.False(
                selector.Contains("[data-theme=", StringComparison.Ordinal)
                    && (selector.Contains("row-icon", StringComparison.Ordinal) || selector.Contains("section-fold", StringComparison.Ordinal)),
                selector);
        }

        string media = ThemeBlock(app, "@media (prefers-color-scheme: dark) {");
        Assert.DoesNotContain("row-icon", media, StringComparison.Ordinal);
        Assert.DoesNotContain("section-fold", media, StringComparison.Ordinal);
    }

    // 577 AC-8: the selected note row is a rounded fill without the accent bar.
    [Fact]
    public void Css_CardLayout_SelectedRow()
    {
        string row = UnscopedRule(AppCss(), ".note-list .note .name[aria-current=\"page\"]");
        Assert.Contains("background: var(--selected-row);", row, StringComparison.Ordinal);
        Match radius = Regex.Match(row, @"border-radius: (\d+)px;");
        Assert.True(radius.Success);
        Assert.InRange(int.Parse(radius.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 6, 10);
        Assert.Contains("box-shadow: none;", row, StringComparison.Ordinal);
        Assert.Contains("font-weight: 600;", row, StringComparison.Ordinal);
    }

    // 577 AC-9 (replaces 575's Css_Cream_ShapeRules_OnlyUnderCream): only colours are theme specific; no rule under
    // [data-theme= or in the prefers-color-scheme block sets a shape, size or weight.
    [Fact]
    public void Css_CardLayout_ThemeRulesSetOnlyColours()
    {
        string app = AppCss();
        string media = ThemeBlock(app, "@media (prefers-color-scheme: dark) {");
        List<(string Selector, string Body)> themed = CssRules(app.Replace(media, string.Empty, StringComparison.Ordinal))
            .Where(r => r.Selector.Contains("[data-theme=", StringComparison.Ordinal))
            .Concat(CssRules(media))
            .ToList();
        Assert.True(themed.Count >= 6, themed.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        string[] properties = ["border-radius", "width", "height", "padding", "margin", "font-weight", "letter-spacing", "appearance"];
        foreach ((string selector, string body) in themed)
        {
            foreach (Match declaration in Regex.Matches(body, @"(?m)^\s*([a-z-]+)\s*:"))
            {
                string property = declaration.Groups[1].Value;
                Assert.False(
                    properties.Any(p => property == p || property.StartsWith(p + "-", StringComparison.Ordinal) || property.EndsWith("-" + p, StringComparison.Ordinal)),
                    $"{selector}: {property}");
            }

            Assert.DoesNotContain("999px", body, StringComparison.Ordinal);
            Assert.DoesNotContain("font-weight: 700", body, StringComparison.Ordinal);
            Assert.DoesNotContain("letter-spacing: -", body, StringComparison.Ordinal);
        }
    }

    // 579 AC-12: the theme editor's start values are app.css's: light from :root, dark from the dark block (an unset key
    // from :root), Cream's frame and card sets from its two blocks; the bar block repeats the frame set. 583 AC-1/AC-2:
    // the derived keys are var(--text) in every theme block (the OS-dark media block too) and the set's text in the
    // table; red and yellow come from each block.
    [Fact]
    public void ThemeColours_BuiltIn_MatchAppCss()
    {
        string app = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));
        Dictionary<string, string> light = Variables(ThemeBlock(app, ":root {"));
        Dictionary<string, string> media = Variables(ThemeBlock(app, "@media (prefers-color-scheme: dark) {"));
        Dictionary<string, string> dark = Variables(ThemeBlock(app, ":root[data-theme=\"dark\"] {"));
        Dictionary<string, string> frame = Variables(ThemeBlock(app, ":root[data-theme=\"cream\"] {"));
        Dictionary<string, string> card = Variables(ThemeBlock(app, ":root[data-theme=\"cream\"] .current-region,"));
        Dictionary<string, string> bar = Variables(ThemeBlock(app, ":root[data-theme=\"cream\"] .layout.right-collapsed > .todos-region,"));
        Assert.Equal(["sidebar-text", "todo-text"], ThemeColours.DerivedKeys);
        List<string> keys = ThemeColours.Keys.ToList();
        Assert.Equal(["text", "sidebar-text", "todo-text"], keys.Skip(keys.IndexOf("text")).Take(3));
        Assert.Equal(["red", "yellow"], ThemeColours.Keys.TakeLast(2));
        foreach (string key in ThemeColours.DerivedKeys)
        {
            foreach (Dictionary<string, string> block in new[] { light, media, dark, frame, card, bar })
            {
                Assert.Equal("var(--text)", block["--" + key]);
            }

            foreach (IReadOnlyDictionary<string, string> set in new[]
            {
                ThemeColours.BuiltIn(AppTheme.System), ThemeColours.BuiltIn(AppTheme.Light), ThemeColours.BuiltIn(AppTheme.Dark),
                ThemeColours.BuiltIn(AppTheme.Cream), ThemeColours.BuiltIn(AppTheme.Cream, card: true),
            })
            {
                Assert.Equal(set["text"], set[key]);
            }
        }

        foreach (string key in ThemeColours.Keys.Where(k => !ThemeColours.IsDerived(k)))
        {
            string name = "--" + key;
            Assert.Equal(light[name].ToLowerInvariant(), ThemeColours.BuiltIn(AppTheme.Light)[key]);
            Assert.Equal(light[name].ToLowerInvariant(), ThemeColours.BuiltIn(AppTheme.System)[key]);
            string darkValue = dark.TryGetValue(name, out string? set) ? set : light[name];
            Assert.Equal(darkValue.ToLowerInvariant(), ThemeColours.BuiltIn(AppTheme.Dark)[key]);
            Assert.Equal(frame[name].ToLowerInvariant(), ThemeColours.BuiltIn(AppTheme.Cream)[key]);
            Assert.Equal(card[name].ToLowerInvariant(), ThemeColours.BuiltIn(AppTheme.Cream, card: true)[key]);
            Assert.Equal(frame[name], bar[name]);
        }
    }

    // 580 AC-1/AC-3: the shipped Dim Cream file is the one in the source tree. 583 AC-6: Dim Cream's card red (Cream's)
    // and its own card yellow reach 4.5:1 on its card background and panel.
    [Fact]
    public void DimCream_ShippedFile_CardRedAndYellowReadable()
    {
        string source = Path.Combine(RepoFiles.Root(), "src", "Context.Core", "Themes", "dim-cream.json");
        Assert.Equal(File.ReadAllBytes(source), ThemePresets.Bytes(ThemePresets.DimCream));

        CustomTheme dim = ThemePresets.Find(ThemePresets.DimCream)!;
        IReadOnlyDictionary<string, string> cards = ThemeColours.Merged(dim.CardColours, ThemeColours.BuiltIn(AppTheme.Cream, card: true));
        Assert.Equal("#7a5600", dim.CardColours["yellow"]);
        foreach (string text in new[] { "red", "yellow" })
        {
            foreach (string background in new[] { "background", "panel" })
            {
                double ratio = ThemeColours.Contrast(cards[text], cards[background]);
                Assert.True(ratio >= ThemeColours.MinimumContrast, $"{text} on {background}: {ratio:0.00}");
            }
        }
    }

    // 583 AC-2: exactly one rule colours text with --sidebar-text, the expanded right sidebar, after the Cream card
    // block (same weight); no rule naming the main region, dialogs or the collapsed rail uses it; a todo's text uses
    // --todo-text. 564 / AC-7: a contrast warning line has a left border in the warning colour.
    [Fact]
    public void Css_SidebarAndTodoText_ContrastBorder()
    {
        string app = AppCss();
        List<(string Selector, string Body)> rules = CssRules(app)
            .Select(r => (Regex.Replace(r.Selector, @"\s+", " ").Trim(), r.Body))
            .ToList();
        (string Selector, string Body) sidebar = Assert.Single(rules, r => Regex.IsMatch(r.Body, @"(?m)^\s*color: var\(--sidebar-text\);"));
        Assert.Equal(".layout:not(.right-collapsed) > .todos-region", sidebar.Selector);
        Assert.True(
            app.IndexOf(".layout:not(.right-collapsed) > .todos-region {", StringComparison.Ordinal)
                > app.IndexOf(CreamCardHead, StringComparison.Ordinal));
        foreach ((string selector, string body) in rules.Where(r => r.Selector.Contains(".current-region", StringComparison.Ordinal)
            || r.Selector.Contains(".dialog", StringComparison.Ordinal) || r.Selector.Contains(".right-collapsed", StringComparison.Ordinal)))
        {
            if (selector == sidebar.Selector)
            {
                continue;
            }

            Assert.DoesNotContain("var(--sidebar-text)", body, StringComparison.Ordinal);
        }

        Assert.Single(rules, r => r.Body.Contains("var(--todo-text)", StringComparison.Ordinal));
        Assert.Contains("color: var(--todo-text);", UnscopedRule(app, ".todo .text"), StringComparison.Ordinal);
        Assert.Matches(@"border-left: \d+px solid var\(--yellow\);", UnscopedRule(app, ".settings-panel .theme-contrast"));
    }

    // ---- 581: readable text in Cream cards ----

    // The selector list of the block that opens with start (up to its brace), whitespace folded to single spaces.
    private static string BlockSelector(string css, string start)
    {
        string block = ThemeBlock(css, start);
        return Regex.Replace(block[..block.IndexOf('{', StringComparison.Ordinal)], @"\s+", " ").Trim();
    }

    // 836 AC-1, AC-10: the narrow view's rules are scoped to .layout.narrow only, with no new @media (the one
    // prefers-color-scheme query stays): the top bar fits its window (no max-content floor on the outer columns, the
    // pill's column keeps its magnifier) and its buttons wrap, so Capture stays inside the window.
    [Fact]
    public void AppCss_NarrowRules_AreScopedAndFitTheTopBar()
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);

        Assert.Single(Regex.Matches(css, @"@media"));
        Assert.Single(Regex.Matches(css, @"@media \(prefers-color-scheme"));
        string rules = Regex.Replace(css, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        List<(string Selector, string Body)> narrow = Regex.Matches(rules, @"(?m)^([^{}@/\n][^{}]*)\{([^{}]*)\}")
            .Select(m => (Selector: m.Groups[1].Value.Trim(), Body: m.Groups[2].Value))
            .Where(rule => rule.Selector.Contains("narrow", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(narrow);
        foreach ((string selector, string _) in narrow)
        {
            foreach (string part in selector.Split(','))
            {
                Assert.StartsWith(".layout.narrow", part.Trim(), StringComparison.Ordinal);
            }
        }

        Assert.Contains(
            narrow,
            rule => rule.Selector.EndsWith(".top-bar", StringComparison.Ordinal)
                && rule.Body.Contains("grid-template-columns: auto minmax(min-content, 1fr) auto;", StringComparison.Ordinal));
        Assert.Contains(
            narrow,
            rule => rule.Selector.EndsWith(".top-bar-buttons", StringComparison.Ordinal)
                && rule.Body.Contains("flex-wrap: wrap;", StringComparison.Ordinal));
    }

    // 836 AC-4: the window gets its native minimum client size through Photino, from WindowMinimum.Outer.
    [Fact]
    public void Program_SetsTheNativeMinimumSize()
    {
        string program = File.ReadAllText(Path.Combine(RepoFiles.Root(), ProgramFile));

        Assert.Contains("WindowMinimum.Outer(", program, StringComparison.Ordinal);
        Assert.Contains(".SetMinSize(", program, StringComparison.Ordinal);
    }

    // The text of a const in theme.js built from single-quoted parts joined with +.
    private static string ThemeJsConst(string js, string name)
    {
        Match match = Regex.Match(js, @"const " + name + @" = ([^;]+);");
        Assert.True(match.Success, name);
        return string.Concat(Regex.Matches(match.Groups[1].Value, "'([^']*)'").Select(m => m.Groups[1].Value));
    }

    // 581 AC-1/AC-2/AC-3: the Cream card block and the bar block (top bar, collapsed rail) each set the text colour
    // from their own --text, on the same selectors theme.js keys a custom Cream theme's overrides on, and that text
    // keeps 4.5:1 on what it is drawn on (card background, frame).
    [Fact]
    public void Css_Cream_RegionsSetTextColour()
    {
        string desktop = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder);
        string app = File.ReadAllText(Path.Combine(desktop, "wwwroot", "app.css"));
        string js = File.ReadAllText(Path.Combine(desktop, "editor", "src", "theme.js"));
        const string BarHead = ":root[data-theme=\"cream\"] .layout.right-collapsed > .todos-region,";
        string card = ThemeBlock(app, CreamCardHead);
        string bar = ThemeBlock(app, BarHead);

        Assert.Single(Regex.Matches(card, @"(?m)^\s*color\s*:"));
        Assert.Single(Regex.Matches(bar, @"(?m)^\s*color\s*:"));
        Assert.Matches(@"(?m)^\s*color: var\(--text\);", card);
        Assert.Matches(@"(?m)^\s*color: var\(--text\);", bar);
        Assert.Equal(ThemeJsConst(js, "CREAM_CARD_SELECTOR"), BlockSelector(app, CreamCardHead));
        Assert.Equal(ThemeJsConst(js, "CREAM_BAR_SELECTOR"), BlockSelector(app, BarHead));
        Assert.True(Contrast(Colour(card, "--text"), Colour(card, "--background")) >= 4.5);
        Assert.True(Contrast(Colour(bar, "--text"), Colour(bar, "--frame")) >= 4.5);
    }

    // 581 AC-3: Dim Cream sets no card text, so its cards draw Cream's card --text, which keeps 4.5:1 on Dim Cream's
    // card background and panel.
    [Fact]
    public void DimCream_CardTextReadable()
    {
        string app = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));
        Dictionary<string, string> card = Variables(ThemeBlock(app, CreamCardHead));
        CustomTheme dim = ThemePresets.Find(ThemePresets.DimCream)!;
        Assert.False(dim.CardColours.ContainsKey("text"));
        foreach (string key in new[] { "background", "panel" })
        {
            double ratio = ThemeColours.Contrast(card["--text"].ToLowerInvariant(), dim.CardColours[key]);
            Assert.True(ratio >= ThemeColours.MinimumContrast, $"--text on {key}: {ratio:0.00}");
        }
    }

    // 581 AC-4: no other theme rule (Light, Dark, the media block, Cream's frame block) sets a text colour.
    [Fact]
    public void Css_Cream_TextColourOnlyInCreamRegions()
    {
        string app = AppCss();
        string media = ThemeBlock(app, "@media (prefers-color-scheme: dark) {");
        List<string> withColour = CssRules(app.Replace(media, string.Empty, StringComparison.Ordinal))
            .Where(r => r.Selector.Contains("[data-theme=", StringComparison.Ordinal))
            .Concat(CssRules(media))
            .Where(r => Regex.IsMatch(r.Body, @"(?m)^\s*color\s*:"))
            .Select(r => Regex.Replace(r.Selector, @"\s+", " ").Trim())
            .ToList();
        Assert.Equal(2, withColour.Count);
        Assert.Contains(withColour, sel => sel.StartsWith(CreamCardHead, StringComparison.Ordinal));
        Assert.Contains(withColour, sel => sel.EndsWith(":root[data-theme=\"cream\"] .top-bar", StringComparison.Ordinal));
    }

    // The custom properties (--name: value) set directly in a block, by name.
    private static Dictionary<string, string> Variables(string block) =>
        Regex.Matches(block, @"(--[a-z0-9-]+):\s*([^;]+);")
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value.Trim(), StringComparer.Ordinal);

    // The text of the first block that opens with start, up to its matching brace (nested blocks included).
    private static string ThemeBlock(string css, string start)
    {
        int at = css.IndexOf(start, StringComparison.Ordinal);
        Assert.True(at >= 0, start);
        int depth = 0;
        for (int i = at; i < css.Length; i++)
        {
            if (css[i] == '{')
            {
                depth++;
            }
            else if (css[i] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return css[at..(i + 1)];
                }
            }
        }

        return css[at..];
    }

    // The #rrggbb value of the custom property name in block.
    private static (double R, double G, double B) Colour(string block, string name)
    {
        Match match = Regex.Match(block, Regex.Escape(name) + @":\s*#([0-9a-fA-F]{6});");
        Assert.True(match.Success, name);
        string hex = match.Groups[1].Value;
        double Channel(int i) => Convert.ToInt32(hex.Substring(i, 2), 16) / 255.0;
        return (Channel(0), Channel(2), Channel(4));
    }

    // The WCAG 2 contrast ratio of two sRGB colours.
    private static double Contrast((double R, double G, double B) a, (double R, double G, double B) b)
    {
        static double Linear(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        static double Luminance((double R, double G, double B) c) =>
            (0.2126 * Linear(c.R)) + (0.7152 * Linear(c.G)) + (0.0722 * Linear(c.B));
        double la = Luminance(a);
        double lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }
}
