using System.Net;
using System.Text;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// 992: the Azure DevOps status at the top of the work item page, its Settings section and the token actions. The
// lookup runs on Task.Run behind a fake handler and a fake key store; every wait passes this bounded timeout.
public sealed class DevOpsStatusTests : IDisposable
{
    private const string Token = "patTok5d3e9a1b7c";

    private const string Url = "https://dev.azure.com/org/proj";

    // The key store entry of a token saved for Url (round 3: a token is bound to its URL).
    private static readonly string Entry = Bound(Url, Token);

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly DesktopFixture data = new();

    private IRenderedComponent<StatusBarView>? bar;

    public void Dispose() => data.Dispose();

    // Feedback goes to the status bar, which Main renders; tests render the bar next to the panel.
    private IRenderedComponent<StatusBarView> Bar => bar ??= data.Bunit.Render<StatusBarView>();

    private SettingsStore Settings => new SettingsStore(data.Root);

    // The setting on (or off), the URL and the token stored, and the lookup over handler; then the state.
    private void Arrange(HttpMessageHandler handler, bool on = true, string? token = Token)
    {
        Assert.Null(data.State);
        data.DevOpsHttp = handler;
        data.DevOpsToken.Stored = token is null ? null : Bound(Url, token);
        Settings.SaveDevOpsUrl(Url);
        Settings.SaveDevOpsEnabled(on);
        data.CreateState();
    }

    private IRenderedComponent<ItemPanel> Open(int item = 1234) =>
        data.Bunit.Render<ItemPanel>(p => p
            .Add(c => c.Item, item)
            .Add(c => c.OnOpen, (string _) => { })
            .Add(c => c.OnPerson, (string _) => { }));

    // Waits for the page's own load and then for the status: the found block or one grey line.
    private static IElement WaitStatus(IRenderedComponent<ItemPanel> cut)
    {
        cut.WaitForAssertion(
            () =>
            {
                Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal);
                IElement status = Assert.Single(cut.FindAll(".devops-status"));
                Assert.NotEqual(DesktopText.DevOpsLoadingText, status.TextContent);
            },
            Wait);
        return cut.Find(".devops-status");
    }

    private static void WaitPage(IRenderedComponent<ItemPanel> cut) =>
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal), Wait);

    private static string Json(string title = "Fix the login") =>
        "{\"fields\":{\"System.Title\":\"" + title + "\",\"System.State\":\"Active\","
        + "\"System.AssignedTo\":{\"displayName\":\"Anna Berg\"}}}";

    private Task<DevOpsStatus> Status(int item = 1234) => data.State!.DevOpsStatus(item, CancellationToken.None).WaitAsync(Wait);

    // Every file under the temp data folder (settings.json and .logs/ included), its name and its text.
    private string AllFiles() =>
        string.Join("\n", Directory.EnumerateFiles(data.Root, "*", SearchOption.AllDirectories).Select(Text));

    private static string Text(string path)
    {
        using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using StreamReader reader = new StreamReader(stream);
        return path + "\n" + reader.ReadToEnd();
    }

    // AC-1, AC-9: the found item's title, state and assignee at the top of items/1234, from one GET with Basic auth
    // from the stored token; the token is nowhere on the page or in a file.
    [Fact]
    public async Task ItemPage_Found_TitleStateAssignee()
    {
        FakeHttpHandler http = FakeHttpHandler.Json(Json());
        Arrange(http);
        data.WriteNote("Plan", "#1234\n");
        await data.RefreshAsync();

        IRenderedComponent<ItemPanel> cut = Open();

        IElement status = WaitStatus(cut);
        Assert.Equal("DIV", status.TagName);
        Assert.Contains("devops-status", cut.Find("section.item-panel").FirstElementChild!.ClassList);
        Assert.Equal("Fix the login", cut.Find(".devops-status .devops-title").TextContent);
        Assert.Equal("Fix the login", cut.Find(".devops-status .devops-title").GetAttribute("title"));
        Assert.Contains("cut", cut.Find(".devops-title").ClassList);
        Assert.Equal("Active", cut.Find(".devops-status .devops-state").TextContent);
        Assert.Contains("grey", cut.Find(".devops-state").ClassList);
        Assert.Equal("Anna Berg", cut.Find(".devops-status .devops-assignee").TextContent);
        Assert.Contains("grey", cut.Find(".devops-assignee").ClassList);
        Assert.Equal(1, http.Requests);
        Assert.Equal([HttpMethod.Get], http.Methods);
        Assert.Equal("/org/proj/_apis/wit/workitems/1234", Assert.Single(http.Uris)!.AbsolutePath);
        Assert.Equal(
            "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + Token)),
            Assert.Single(http.Authorizations));
        Assert.Equal(["Notes"], cut.FindAll("h2").Select(h => h.TextContent).ToArray());
        Assert.DoesNotContain(Token, cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, AllFiles(), StringComparison.Ordinal);
    }

    // A title with markup or a line break is shown as one line of text.
    [Fact]
    public void ItemPage_Title_OneLineText()
    {
        Arrange(FakeHttpHandler.Json(Json("<b>bold</b>\\nnext")));

        IRenderedComponent<ItemPanel> cut = Open();

        WaitStatus(cut);
        Assert.Equal("<b>bold</b> next", cut.Find(".devops-title").TextContent);
        Assert.Empty(cut.FindAll(".devops-status b"));
    }

    // AC-2, AC-3: each failure is exactly one grey p.devops-status with its fixed text, no server or exception text.
    [Theory]
    [InlineData("NoToken")]
    [InlineData("TokenOtherUrl")]
    [InlineData("NoKeyStore")]
    [InlineData("TokenUnreadable")]
    [InlineData("Timeout")]
    [InlineData("Refused401")]
    [InlineData("Refused403")]
    [InlineData("NotFound")]
    [InlineData("BadUrl")]
    [InlineData("Failed")]
    [InlineData("Thrown")]
    [InlineData("Redirect")]
    public void ItemPage_Failure_OneGreyLine(string kind)
    {
        FakeHttpHandler http = kind switch
        {
            "Timeout" => FakeHttpHandler.Hang(),
            "Refused401" => FakeHttpHandler.Status(HttpStatusCode.Unauthorized),
            "Refused403" => FakeHttpHandler.Status(HttpStatusCode.Forbidden),
            "NotFound" => FakeHttpHandler.Status(HttpStatusCode.NotFound),
            "Failed" => FakeHttpHandler.Status(HttpStatusCode.InternalServerError),
            "Thrown" => new FakeHttpHandler((request, _) =>
                throw new HttpRequestException("boom " + Token + " " + request.Headers.Authorization)),
            "Redirect" => FakeHttpHandler.Found("https://evil.example.com/" + Token),
            _ => FakeHttpHandler.Json(Json()),
        };
        string expected = kind switch
        {
            "NoToken" => "Set an Azure DevOps token in Settings to see this item's status.",
            "TokenOtherUrl" =>
                "The Azure DevOps token in Settings was saved for another URL. Save the token again for this URL.",
            "NoKeyStore" => "No key store on this system for the Azure DevOps token.",
            "TokenUnreadable" => "Can't read the Azure DevOps token from the key store.",
            "Timeout" => "Azure DevOps didn't answer within 5 seconds.",
            "Refused401" or "Refused403" => "Azure DevOps refused the token.",
            "NotFound" => "Azure DevOps has no work item #1234.",
            "BadUrl" => "The Azure DevOps URL in Settings is not a dev.azure.com or visualstudio.com address.",
            _ => "Can't read the status from Azure DevOps.",
        };
        data.DevOpsToken.IsSupported = kind != "NoKeyStore";
        data.DevOpsToken.ReadThrows = kind == "TokenUnreadable";
        if (kind == "Timeout")
        {
            data.DevOpsTimeout = TimeSpan.FromMilliseconds(200);
        }

        Arrange(http, token: kind == "NoToken" ? null : Token);
        if (kind == "TokenOtherUrl")
        {
            Settings.SaveDevOpsUrl("https://dev.azure.com/other");
        }

        if (kind == "BadUrl")
        {
            // Settings refuses such a URL, so it is a hand-edited settings.json.
            File.WriteAllText(
                Path.Combine(data.Root, SettingsStore.FileName),
                "{\"devOps\":{\"enabled\":true,\"url\":\"https://dev.azure.com.evil.com/org\"}}");
        }

        IRenderedComponent<ItemPanel> cut = Open();

        IElement line = WaitStatus(cut);
        Assert.Equal("P", line.TagName);
        Assert.Equal(expected, line.TextContent);
        Assert.Contains("grey", line.ClassList);
        Assert.Null(line.GetAttribute("role"));
        Assert.Single(cut.FindAll("p.devops-status.grey"));
        Assert.Empty(cut.FindAll(".devops-title"));
        Assert.DoesNotContain("error page", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("boom", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, AllFiles(), StringComparison.Ordinal);
        bool sends = kind is not ("NoToken" or "TokenOtherUrl" or "NoKeyStore" or "TokenUnreadable" or "BadUrl");
        Assert.Equal(sends ? 1 : 0, http.Requests);
        if (kind is "BadUrl" or "NoKeyStore")
        {
            Assert.Equal(0, data.DevOpsToken.Reads);
        }
    }

    // AC-2, AC-9: with the setting off the page shows nothing, sends nothing and reads no key store.
    [Fact]
    public async Task ItemPage_Off_NothingNoRequestNoRead()
    {
        FakeHttpHandler http = FakeHttpHandler.Json(Json());
        Arrange(http, on: false);
        data.WriteNote("Plan", "#1234\n");
        await data.RefreshAsync();

        IRenderedComponent<ItemPanel> cut = Open();

        WaitPage(cut);
        Assert.Equal(DevOpsStatusKind.Off, (await Status()).Kind);
        Assert.False(await data.State!.DevOpsOn().WaitAsync(Wait));
        Assert.Empty(cut.FindAll(".devops-status"));
        Assert.Equal(0, http.Requests);
        Assert.Equal(0, data.DevOpsToken.Reads);
    }

    // AC-2: no URL stored (on, but never saved) is the bad-URL line, and nothing is sent or read.
    [Fact]
    public async Task Status_NoUrl_BadUrlNoRequest()
    {
        FakeHttpHandler http = FakeHttpHandler.Json(Json());
        data.DevOpsHttp = http;
        data.DevOpsToken.Stored = Token;
        Settings.SaveDevOpsEnabled(true);
        data.CreateState();

        Assert.Equal(DevOpsStatusKind.BadUrl, (await Status()).Kind);
        Assert.Equal(0, http.Requests);
        Assert.Equal(0, data.DevOpsToken.Reads);
    }

    // An unreadable settings.json counts as off.
    [Fact]
    public async Task Status_SettingsUnreadable_Off()
    {
        FakeHttpHandler http = FakeHttpHandler.Json(Json());
        Arrange(http);
        File.WriteAllText(Path.Combine(data.Root, SettingsStore.FileName), "{broken");

        Assert.Equal(DevOpsStatusKind.Off, (await Status()).Kind);
        Assert.Equal(0, http.Requests);
    }

    // AC-4, AC-5: a second open within 5 minutes uses the cache (4:59 still), after 5 minutes a new open asks again.
    [Fact]
    public void ItemPage_SecondOpen_Cached_ThenAfterFiveMinutesAsks()
    {
        FakeHttpHandler http = FakeHttpHandler.Json(Json());
        Arrange(http);
        DateTime start = data.UtcNow;

        WaitStatus(Open());
        Assert.Equal(1, http.Requests);

        data.UtcNow = start.AddMinutes(4).AddSeconds(59);
        IRenderedComponent<ItemPanel> second = Open();
        WaitStatus(second);
        Assert.Equal("Fix the login", second.Find(".devops-title").TextContent);
        Assert.Equal(1, http.Requests);
        Assert.Equal(1, data.DevOpsToken.Reads);

        data.UtcNow = start.AddMinutes(5).AddSeconds(1);
        WaitStatus(Open());
        Assert.Equal(2, http.Requests);
    }

    // AC-5: a failure is never kept: the next open asks again.
    [Fact]
    public async Task Status_Failure_NotCached()
    {
        FakeHttpHandler http = FakeHttpHandler.Status(HttpStatusCode.NotFound);
        Arrange(http);

        Assert.Equal(DevOpsStatusKind.NotFound, (await Status()).Kind);
        Assert.Equal(DevOpsStatusKind.NotFound, (await Status()).Kind);

        Assert.Equal(2, http.Requests);
    }

    // AC-5: two lookups of one item at once send one request.
    [Fact]
    public async Task Status_Concurrent_OneRequest()
    {
        using SemaphoreSlim entered = new SemaphoreSlim(0);
        TaskCompletionSource release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        FakeHttpHandler http = new FakeHttpHandler(async (request, token) =>
        {
            Interlocked.Increment(ref calls);
            entered.Release();
            await release.Task.WaitAsync(token);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Json(), Encoding.UTF8, "application/json"),
                RequestMessage = request,
            };
        });
        Arrange(http);

        // Both have passed the setting read and joined the one running request before it is released.
        Task<DevOpsStatus> first = data.State!.DevOpsStatus(1234, CancellationToken.None);
        Assert.True(await entered.WaitAsync(Wait));
        Task<DevOpsStatus> second = data.State.DevOpsStatus(1234, CancellationToken.None);
        Assert.False(second.IsCompleted);
        Assert.False(first.IsCompleted);
        release.SetResult();

        Assert.Equal(DevOpsStatusKind.Found, (await first.WaitAsync(Wait)).Kind);
        Assert.Equal(DevOpsStatusKind.Found, (await second.WaitAsync(Wait)).Kind);
        Assert.Equal(1, Volatile.Read(ref calls));
    }

    // AC-5: saving or removing the token, changing the URL or the setting clears the cache.
    [Fact]
    public async Task Actions_ClearTheCache()
    {
        FakeHttpHandler http = FakeHttpHandler.Json(Json());
        Arrange(http);
        await Status();
        await Status();
        Assert.Equal(1, http.Requests);

        Assert.Equal(ActionKind.Done, (await data.Actions!.SaveDevOpsToken("other-token-1")).Kind);
        await Status();
        Assert.Equal(2, http.Requests);

        Assert.Equal(ActionKind.Done, (await data.Actions.SetDevOpsUrl("https://dev.azure.com/org/other")).Kind);
        Assert.Equal(DevOpsStatusKind.TokenOtherUrl, (await Status()).Kind);
        Assert.Equal(2, http.Requests);
        Assert.Equal(ActionKind.Done, (await data.Actions.SaveDevOpsToken("other-token-1")).Kind);
        await Status();
        Assert.Equal(3, http.Requests);
        Assert.Equal("/org/other/_apis/wit/workitems/1234", http.Uris[^1]!.AbsolutePath);

        Assert.Equal(ActionKind.Done, (await data.Actions.SetDevOps(true)).Kind);
        await Status();
        Assert.Equal(4, http.Requests);

        Assert.Equal(ActionKind.Done, (await data.Actions.RemoveDevOpsToken(new Confirmation())).Kind);
        Assert.Equal(DevOpsStatusKind.NoToken, (await Status()).Kind);
        Assert.Equal(4, http.Requests);
    }

    // AC-6, AC-7: the token is saved, replaced and removed through the key store, and appears in no result text, no
    // file (settings.json and .logs/ included) and no request URI.
    [Fact]
    public async Task Token_SaveReplaceRemove_ThroughTheKeyStoreOnly()
    {
        FakeHttpHandler http = FakeHttpHandler.Json(Json());
        Arrange(http, token: null);
        List<ActionResult> results = [];

        results.Add(await data.Actions!.SaveDevOpsToken(Token));
        Assert.Equal(Entry, data.DevOpsToken.Stored);
        Assert.Equal(DevOpsStatusKind.Found, (await Status()).Kind);

        string replaced = Token + "2";
        results.Add(await data.Actions.SaveDevOpsToken(replaced));
        Assert.Equal(Bound(Url, replaced), data.DevOpsToken.Stored);
        Assert.Equal([Entry, Bound(Url, replaced)], data.DevOpsToken.Writes);

        results.Add(await data.Actions.RemoveDevOpsToken(new Confirmation()));
        Assert.Null(data.DevOpsToken.Stored);
        Assert.Equal(1, data.DevOpsToken.Deletes);
        results.Add(await data.Actions.RemoveDevOpsToken(new Confirmation()));

        Assert.Equal(
            [DesktopActions.DevOpsTokenSavedText, DesktopActions.DevOpsTokenSavedText, DesktopActions.DevOpsTokenRemovedText,
                DesktopActions.DevOpsNoTokenText],
            results.Select(r => r.Text).ToArray());
        Assert.Equal(ActionReason.Unchanged, results[^1].Reason);
        Assert.All(results, r => Assert.DoesNotContain(Token, r.Text, StringComparison.Ordinal));
        Assert.DoesNotContain(Token, File.ReadAllText(Path.Combine(data.Root, SettingsStore.FileName)), StringComparison.Ordinal);
        Assert.DoesNotContain(Token, AllFiles(), StringComparison.Ordinal);
        Assert.All(http.Uris, u => Assert.DoesNotContain(Token, u!.OriginalString, StringComparison.Ordinal));
    }

    // AC-6: an empty, too long or spaced token, no store, a store that refuses writes and a failing store are
    // refused with fixed texts, never echoing the token; removing takes a confirmation.
    [Theory]
    [InlineData("empty")]
    [InlineData("long")]
    [InlineData("space")]
    [InlineData("control")]
    [InlineData("nostore")]
    [InlineData("sharedhost")]
    [InlineData("writefails")]
    public async Task Token_Save_Refused(string kind)
    {
        Arrange(FakeHttpHandler.Json(Json()), token: "kept");
        data.DevOpsToken.IsSupported = kind != "nostore";
        data.DevOpsToken.WriteRefusal = kind == "sharedhost" ? "shared host" : null;
        data.DevOpsToken.WriteThrows = kind == "writefails";
        string token = kind switch
        {
            "empty" => string.Empty,
            "long" => new string('t', DesktopActions.MaxDevOpsTokenLength + 1),
            "space" => Token + " x",
            "control" => Token + "\t",
            _ => Token,
        };

        ActionResult result = await data.Actions!.SaveDevOpsToken(token);

        Assert.NotEqual(ActionKind.Done, result.Kind);
        Assert.Equal(
            kind switch
            {
                "nostore" => DesktopActions.DevOpsNoKeyStoreText,
                "sharedhost" => DesktopActions.DevOpsSharedHostText,
                "writefails" => DesktopActions.DevOpsTokenNotSavedText,
                _ => DesktopActions.DevOpsTokenRefusedText,
            },
            result.Text);
        Assert.DoesNotContain(Token, result.Text, StringComparison.Ordinal);
        Assert.Equal(Bound(Url, "kept"), data.DevOpsToken.Stored);
        Assert.Equal(kind == "writefails" ? 1 : 0, data.DevOpsToken.Writes.Count);
    }

    [Fact]
    public async Task Token_Remove_NeedsConfirmation_FailedDelete()
    {
        Arrange(FakeHttpHandler.Json(Json()));

        ActionResult unconfirmed = await data.Actions!.RemoveDevOpsToken(null);
        Assert.Equal(ActionReason.NotConfirmed, unconfirmed.Reason);
        Assert.Equal(0, data.DevOpsToken.Deletes);

        data.DevOpsToken.DeleteThrows = true;
        ActionResult failed = await data.Actions.RemoveDevOpsToken(new Confirmation());
        Assert.Equal(DesktopActions.DevOpsTokenNotRemovedText, failed.Text);
        Assert.Equal(Entry, data.DevOpsToken.Stored);
    }

    // AC-10: SetDevOpsUrl refuses a rejected URL and writes nothing; an accepted one is stored without a slash.
    [Theory]
    [InlineData("http://dev.azure.com/org")]
    [InlineData("https://dev.azure.com.evil.com/org")]
    [InlineData("https://user@dev.azure.com/org")]
    [InlineData("https://dev.azure.com:8443/org")]
    [InlineData("https://dev.azure.com/org?q=1")]
    [InlineData("https://localhost/org")]
    public async Task SetDevOpsUrl_Rejected_WritesNothing(string url)
    {
        data.CreateState();
        string settings = Path.Combine(data.Root, SettingsStore.FileName);
        bool existed = File.Exists(settings);
        string? before = existed ? File.ReadAllText(settings) : null;

        ActionResult result = await data.Actions!.SetDevOpsUrl(url);

        Assert.Equal(ActionKind.Refused, result.Kind);
        Assert.Equal(DesktopActions.DevOpsUrlRefusedText, result.Text);
        Assert.Equal(existed, File.Exists(settings));
        Assert.Equal(before, existed ? File.ReadAllText(settings) : null);
    }

    [Fact]
    public async Task SetDevOpsUrl_Accepted_Trimmed()
    {
        data.CreateState();

        ActionResult result = await data.Actions!.SetDevOpsUrl("  https://dev.azure.com/org/proj/ ");

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal((false, "https://dev.azure.com/org/proj"), Settings.ReadDevOps());
    }

    // AC-8: the Settings section: the checkbox, the URL field and a masked token field with no value; each saves.
    [Fact]
    public async Task Settings_Section_SetsAll_TokenNeverShown()
    {
        data.Outlook.Available = OutlookAvailability.Unsupported;
        data.DevOpsHttp = FakeHttpHandler.Json(Json());
        data.CreateState();
        _ = Bar;
        IRenderedComponent<SettingsPanel> cut = await Show();

        IElement box = cut.Find("input.devops-enabled");
        Assert.Equal("checkbox", box.GetAttribute("type"));
        Assert.False(box.HasAttribute("checked"));
        IElement url = cut.Find("input.devops-url");
        Assert.Equal("text", url.GetAttribute("type"));
        Assert.Equal("Azure DevOps URL", url.GetAttribute("aria-label"));
        IElement field = cut.Find("input[type=password].devops-token");
        Assert.False(field.HasAttribute("value"));
        Assert.Equal("off", field.GetAttribute("autocomplete"));
        Assert.Equal("Azure DevOps token", field.GetAttribute("aria-label"));
        Assert.Equal("No token is stored.", cut.Find("p.devops-token-state").TextContent);
        Assert.Empty(cut.FindAll("button.devops-token-remove"));

        await StaleClick.ChangeAsync(cut, "input.devops-enabled", new ChangeEventArgs { Value = true });
        cut.WaitForAssertion(() => Assert.True(Settings.ReadDevOps().Enabled), Wait);
        Assert.Equal(DesktopActions.DevOpsOnText, data.StatusBar.Text);

        await StaleClick.InputAsync(cut, "input.devops-url", new ChangeEventArgs { Value = "http://dev.azure.com/org" });
        await StaleClick.ClickAsync(cut, "button.devops-url-save");
        cut.WaitForAssertion(() => Assert.Equal(DesktopActions.DevOpsUrlRefusedText, data.StatusBar.Text), Wait);
        Assert.Null(Settings.ReadDevOps().Url);

        await StaleClick.InputAsync(cut, "input.devops-url", new ChangeEventArgs { Value = Url });
        await StaleClick.KeyDownAsync(cut, "input.devops-url", new KeyboardEventArgs { Key = "Enter" });
        cut.WaitForAssertion(() => Assert.Equal(Url, Settings.ReadDevOps().Url), Wait);
        cut.WaitForAssertion(() => Assert.Contains(Url, cut.Find("p.devops-url-state").TextContent, StringComparison.Ordinal), Wait);

        await StaleClick.InputAsync(cut, "input.devops-token", new ChangeEventArgs { Value = Token });
        Assert.DoesNotContain(Token, cut.Markup, StringComparison.Ordinal);
        await StaleClick.ClickAsync(cut, "button.devops-token-save");
        cut.WaitForAssertion(() => Assert.Equal("A token is stored.", cut.Find("p.devops-token-state").TextContent), Wait);
        Assert.Equal(Entry, data.DevOpsToken.Stored);
        Assert.Equal(DesktopActions.DevOpsTokenSavedText, data.StatusBar.Text);
        Assert.False(cut.Find("input.devops-token").HasAttribute("value"));
        Assert.DoesNotContain(Token, cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, Bar.Markup, StringComparison.Ordinal);
        Assert.Equal(string.Empty, TypedToken(cut));

        await StaleClick.ClickAsync(cut, "button.devops-token-remove");
        Assert.Equal("Remove the Azure DevOps token?", cut.Find("[role=dialog] .question").TextContent);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        cut.WaitForAssertion(() => Assert.Equal("No token is stored.", cut.Find("p.devops-token-state").TextContent), Wait);
        Assert.Null(data.DevOpsToken.Stored);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.DoesNotContain(Token, AllFiles(), StringComparison.Ordinal);
    }

    // AC-7: a typed, unsaved token is dropped when the panel closes or is disposed; the dialog's Cancel removes nothing.
    [Fact]
    public async Task Settings_TypedToken_DroppedOnDispose_CancelKeeps()
    {
        data.DevOpsToken.Stored = Token;
        data.CreateState();
        IRenderedComponent<SettingsPanel> cut = await Show();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.devops-token-remove")), Wait);

        await StaleClick.ClickAsync(cut, "button.devops-token-remove");
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(Token, data.DevOpsToken.Stored);

        await StaleClick.InputAsync(cut, "input.devops-token", new ChangeEventArgs { Value = "typed-not-saved" });
        Assert.Equal("typed-not-saved", TypedToken(cut));
        cut.Instance.Dispose();
        Assert.Equal(string.Empty, TypedToken(cut));
    }

    // The section shows a key store that can't be read, or none, in red; nothing is shown of the token itself.
    [Theory]
    [InlineData(false, false, "No key store on this system for the Azure DevOps token.")]
    [InlineData(true, true, "Can't read the Azure DevOps token from the key store.")]
    public async Task Settings_TokenState_Red(bool supported, bool throws, string text)
    {
        data.DevOpsToken.IsSupported = supported;
        data.DevOpsToken.ReadThrows = throws;
        data.CreateState();

        IRenderedComponent<SettingsPanel> cut = await Show();

        IElement line = cut.Find("p.devops-token-state");
        Assert.Equal(text, line.TextContent);
        Assert.Contains("red", line.ClassList);
    }

    // AC-8: docs/desktop-features.md describes the section: the setting, the URL and the token field.
    [Fact]
    public void Docs_DesktopFeatures_NameTheSetting()
    {
        string doc = File.ReadAllText(Path.Combine(RepoFiles.Root(), "docs", "desktop-features.md"));
        int start = doc.IndexOf("\n## Azure DevOps status\n", StringComparison.Ordinal);
        Assert.True(start >= 0);
        int end = doc.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        string section = end < 0 ? doc[start..] : doc[start..end];

        Assert.Contains(SettingsPanel.DevOpsLabel, section, StringComparison.Ordinal);
        Assert.Contains("URL", section, StringComparison.Ordinal);
        Assert.Contains("token", section, StringComparison.Ordinal);
        Assert.Contains("dev.azure.com", section, StringComparison.Ordinal);
    }

    // Round 3 (human feedback): a token saved for URL A is not sent when the graph's setting is URL B (as a graph folder
    // someone else made or synced may say): the page shows the grey "saved for another URL" line, no request is sent,
    // Settings says so; saving the token again for B makes it work, and the token then goes only to B.
    [Fact]
    public async Task Token_SavedForA_NotSentToB_SavedAgainWorks()
    {
        string other = "https://other-org.visualstudio.com";
        FakeHttpHandler http = FakeHttpHandler.Json(Json());
        data.DevOpsHttp = http;
        data.DevOpsToken.Stored = Entry;
        Settings.SaveDevOpsUrl(other);
        Settings.SaveDevOpsEnabled(true);
        data.CreateState();

        IRenderedComponent<ItemPanel> cut = Open();
        IElement line = WaitStatus(cut);
        Assert.Equal("P", line.TagName);
        Assert.Contains("grey", line.ClassList);
        Assert.Equal(DesktopText.DevOpsTokenOtherUrlText, line.TextContent);
        Assert.Equal(0, http.Requests);
        Assert.Empty(http.Authorizations);
        Assert.Equal(DevOpsStatusKind.TokenOtherUrl, (await Status()).Kind);
        Assert.Equal(0, http.Requests);

        IRenderedComponent<SettingsPanel> settings = await Show();
        settings.WaitForAssertion(() => Assert.Equal(SettingsPanel.DevOpsTokenOtherUrlText, settings.Find("p.devops-token-state").TextContent), Wait);
        Assert.Contains("grey", settings.Find("p.devops-token-state").ClassList);
        Assert.Single(settings.FindAll("button.devops-token-remove"));
        Assert.DoesNotContain(Url, settings.Markup, StringComparison.Ordinal);

        Assert.Equal(ActionKind.Done, (await data.Actions!.SaveDevOpsToken(Token)).Kind);
        Assert.Equal(Bound(other, Token), data.DevOpsToken.Stored);
        DevOpsStatus found = await Status();
        Assert.Equal(DevOpsStatusKind.Found, found.Kind);
        Assert.Equal("other-org.visualstudio.com", Assert.Single(http.Uris)!.Host);
        Assert.Equal(
            "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + Token)),
            Assert.Single(http.Authorizations));

        // And back: the token now bound to B is not sent to A.
        Assert.Equal(ActionKind.Done, (await data.Actions.SetDevOpsUrl(Url)).Kind);
        Assert.Equal(DevOpsStatusKind.TokenOtherUrl, (await Status()).Kind);
        Assert.Equal(1, http.Requests);
    }

    // Round 3: with no valid URL saved, a token is refused (it would be bound to nothing) and nothing is written.
    [Fact]
    public async Task Token_Save_NoUrl_Refused()
    {
        data.DevOpsHttp = FakeHttpHandler.Json(Json());
        data.CreateState();

        ActionResult result = await data.Actions!.SaveDevOpsToken(Token);

        Assert.Equal(ActionKind.Refused, result.Kind);
        Assert.Equal(DesktopActions.DevOpsTokenNoUrlText, result.Text);
        Assert.Null(data.DevOpsToken.Stored);
        Assert.Empty(data.DevOpsToken.Writes);
    }

    // AC-8 (round 2): the Settings URL and token rows are laid out like the Context Pro row: a wrapping flex row, a
    // growing field, accent-filled save buttons; the Settings state lines don't share the item page's devops-state.
    [Fact]
    public async Task Settings_Rows_StyledLikeTheProRow()
    {
        IRenderedComponent<SettingsPanel> cut = await Show();
        Assert.Single(cut.FindAll("div.devops-url-entry input.devops-url"));
        Assert.Single(cut.FindAll("div.devops-url-entry button.devops-url-save"));
        Assert.Single(cut.FindAll("div.devops-token-entry input.devops-token"));
        Assert.Single(cut.FindAll("div.devops-token-entry button.devops-token-save"));
        Assert.Empty(cut.FindAll(".devops-state"));
    }

    private async Task<IRenderedComponent<SettingsPanel>> Show()
    {
        data.CreateState();
        IRenderedComponent<SettingsPanel> cut = data.Bunit.Render<SettingsPanel>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal), Wait);
        await Task.CompletedTask;
        return cut;
    }

    // The key store entry of token saved for url.
    private static string Bound(string url, string token)
    {
        Assert.True(DevOpsUrl.TryParse(url, out Uri address));
        return DevOpsTokenEntry.Format(address, token);
    }

    // The component's own copy of the typed token.
    private static string TypedToken(IRenderedComponent<SettingsPanel> cut) =>
        (string)typeof(SettingsPanel)
            .GetField("typedDevOpsToken", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(cut.Instance)!;
}
