using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Context.Tests;

// 992: the Azure DevOps work item lookup. FakeHttpHandler and FakeLicenceStore only, no network; the handler from
// CreateHandler() only against loopback listeners on port 0. Every wait on async work is bounded by Wait.
public sealed class DevOpsLookupTests
{
    public const string Token = "patTok5d3e9a1b7c";

    public const string FoundJson =
        "{\"id\":1234,\"fields\":{\"System.Title\":\"Fix the login\",\"System.State\":\"Active\","
        + "\"System.AssignedTo\":{\"displayName\":\"Anna Berg\",\"uniqueName\":\"anna@example.com\"}}}";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static readonly Uri Base = new Uri("https://dev.azure.com/org/proj");

    // The key store entry of Token saved for Base (round 3: a token is bound to its URL).
    private static readonly string Entry = DevOpsTokenEntry.Format(Base, Token);

    private DateTime now = new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc);

    private DevOpsLookup Lookup(HttpMessageHandler handler, FakeLicenceStore? store = null, TimeSpan? timeout = null) =>
        new DevOpsLookup(handler, store ?? new FakeLicenceStore(stored: Entry), () => now, timeout ?? TimeSpan.FromSeconds(5));

    private static Task<DevOpsStatus> Get(DevOpsLookup lookup, int item = 1234) =>
        lookup.LookupAsync(Base, item, CancellationToken.None).WaitAsync(Wait);

    // AC-10: the two cloud forms, canonical, without a trailing slash.
    [Theory]
    [InlineData("https://dev.azure.com/org", "https://dev.azure.com/org")]
    [InlineData("https://dev.azure.com/org/proj", "https://dev.azure.com/org/proj")]
    [InlineData("https://dev.azure.com/org/proj/", "https://dev.azure.com/org/proj")]
    [InlineData("HTTPS://Dev.Azure.COM/org", "https://dev.azure.com/org")]
    [InlineData("https://org.visualstudio.com", "https://org.visualstudio.com/")]
    [InlineData("https://my-org.visualstudio.com/proj", "https://my-org.visualstudio.com/proj")]
    [InlineData("https://dev.azure.com/org/My%20Project", "https://dev.azure.com/org/My%20Project")]
    public void TryParse_CloudForms_Accepted(string text, string expected)
    {
        Assert.True(DevOpsUrl.TryParse(text, out Uri? url));
        Assert.Equal(expected, url.AbsoluteUri);
        Assert.Equal("https", url.Scheme);
    }

    // AC-10: http, other hosts, an org-less visualstudio.com, localhost, IP literals, userinfo, a port, a query, a
    // fragment, dot segments, too many segments and more than 400 characters are all rejected.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("http://dev.azure.com/org")]
    [InlineData("ftp://dev.azure.com/org")]
    [InlineData("dev.azure.com/org")]
    [InlineData("https://dev.azure.com.evil.com/org")]
    [InlineData("https://evil.com/dev.azure.com/org")]
    [InlineData("https://visualstudio.com/proj")]
    [InlineData("https://a.b.visualstudio.com/proj")]
    [InlineData("https://visualstudio.com.evil.com/proj")]
    [InlineData("https://localhost/org")]
    [InlineData("https://127.0.0.1/org")]
    [InlineData("https://[::1]/org")]
    [InlineData("https://10.0.0.1/org")]
    [InlineData("https://user@dev.azure.com/org")]
    [InlineData("https://user:pass@dev.azure.com/org")]
    [InlineData("https://dev.azure.com:443/org")]
    [InlineData("https://dev.azure.com:8443/org")]
    [InlineData("https://dev.azure.com/org?x=1")]
    [InlineData("https://dev.azure.com/org#x")]
    [InlineData("https://dev.azure.com")]
    [InlineData("https://dev.azure.com/")]
    [InlineData("https://dev.azure.com/org/proj/extra")]
    [InlineData("https://dev.azure.com/../org")]
    [InlineData("https://dev.azure.com/org/%2e%2e")]
    [InlineData("https://dev.azure.com/org/a%2fb")]
    [InlineData("https://dev.azure.com//org")]
    [InlineData("https://dev.azure.com\\org")]
    [InlineData(" https://dev.azure.com/org")]
    [InlineData("https://dev.azure.com/or g")]
    [InlineData("https://dev.azure.com/org\n")]
    [InlineData("https://dev.azure.com/örg")]
    public void TryParse_Others_Rejected(string? text)
    {
        Assert.False(DevOpsUrl.TryParse(text, out Uri? url));
        Assert.Null(url);
    }

    // AC-10: the length limit.
    [Fact]
    public void TryParse_Over400_Rejected()
    {
        string prefix = "https://dev.azure.com/";
        Assert.True(DevOpsUrl.TryParse(prefix + new string('a', DevOpsUrl.MaxLength - prefix.Length), out _));
        Assert.False(DevOpsUrl.TryParse(prefix + new string('a', DevOpsUrl.MaxLength - prefix.Length + 1), out _));
    }

    // AC-1, AC-9: one GET of the work item path with Basic auth from the stored token; the token is not in the URI.
    [Fact]
    public async Task Lookup_Found_OneGetWithBasicAuth()
    {
        FakeHttpHandler http = FakeHttpHandler.Json(FoundJson);
        FakeLicenceStore store = new FakeLicenceStore(stored: Entry);

        DevOpsStatus status = await Get(Lookup(http, store));

        Assert.Equal(DevOpsStatusKind.Found, status.Kind);
        Assert.Equal(1234, status.Item);
        Assert.Equal("Fix the login", status.Title);
        Assert.Equal("Active", status.State);
        Assert.Equal("Anna Berg", status.Assignee);
        Assert.Equal(1, http.Requests);
        Assert.Equal([HttpMethod.Get], http.Methods);
        Uri sent = Assert.Single(http.Uris)!;
        Assert.Equal("dev.azure.com", sent.Host);
        Assert.Equal("/org/proj/_apis/wit/workitems/1234", sent.AbsolutePath);
        Assert.Equal("?fields=System.Title,System.State,System.AssignedTo&api-version=7.1", sent.Query);
        Assert.DoesNotContain(Token, sent.OriginalString, StringComparison.Ordinal);
        Assert.Equal(
            "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + Token)),
            Assert.Single(http.Authorizations));
        Assert.Equal(1, store.Reads);
        Assert.Empty(store.Writes);
        Assert.Equal(0, store.Deletes);
    }

    // A visualstudio.com address without a project gets the same path below the organization.
    [Fact]
    public async Task Lookup_VisualStudioHost_Path()
    {
        FakeHttpHandler http = FakeHttpHandler.Json(FoundJson);
        Assert.True(DevOpsUrl.TryParse("https://org.visualstudio.com", out Uri? url));
        DevOpsLookup lookup = Lookup(http, new FakeLicenceStore(stored: DevOpsTokenEntry.Format(url, Token)));

        DevOpsStatus status = await lookup.LookupAsync(url, 7, CancellationToken.None).WaitAsync(Wait);

        Assert.Equal(DevOpsStatusKind.Found, status.Kind);
        Assert.Equal("https://org.visualstudio.com/_apis/wit/workitems/7?fields=System.Title,System.State,System.AssignedTo&api-version=7.1",
            Assert.Single(http.Uris)!.AbsoluteUri);
    }

    // A work item nobody is assigned to.
    [Fact]
    public async Task Lookup_NoAssignee_Unassigned()
    {
        DevOpsStatus status = await Get(Lookup(FakeHttpHandler.Json(
            "{\"fields\":{\"System.Title\":\"T\",\"System.State\":\"New\"}}")));

        Assert.Equal(DevOpsStatusKind.Found, status.Kind);
        Assert.Equal(DevOpsStatus.Unassigned, status.Assignee);
    }

    // AC-2, AC-11: 401/403 are Refused, 404 NotFound, any other answer (a 302 included, never followed) Failed.
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "Refused")]
    [InlineData(HttpStatusCode.Forbidden, "Refused")]
    [InlineData(HttpStatusCode.NotFound, "NotFound")]
    [InlineData(HttpStatusCode.InternalServerError, "Failed")]
    [InlineData(HttpStatusCode.NonAuthoritativeInformation, "Failed")]
    public async Task Lookup_Status_Kind(HttpStatusCode code, string expected)
    {
        FakeHttpHandler http = FakeHttpHandler.Status(code);

        DevOpsStatus status = await Get(Lookup(http));

        Assert.Equal(expected, status.Kind.ToString());
        Assert.Equal(1, http.Requests);
        Assert.Equal("", status.Title);
    }

    // AC-11: a 302 gives Failed and no second request goes out.
    [Fact]
    public async Task Lookup_Redirect_FailedOneRequest()
    {
        FakeHttpHandler http = FakeHttpHandler.Found("https://evil.example.com/steal");

        DevOpsStatus status = await Get(Lookup(http));

        Assert.Equal(DevOpsStatusKind.Failed, status.Kind);
        Assert.Equal(1, http.Requests);
    }

    // A 200 sign-in page (not JSON), broken JSON, JSON without fields and a body over 64 KiB are Failed.
    [Theory]
    [InlineData("<html>Sign in</html>", false)]
    [InlineData("{not json", true)]
    [InlineData("[1,2]", true)]
    [InlineData("{\"value\":1}", true)]
    [InlineData("{\"fields\":[]}", true)]
    public async Task Lookup_BadBody_Failed(string body, bool json)
    {
        FakeHttpHandler http = json ? FakeHttpHandler.Json(body) : FakeHttpHandler.Ok(body);

        DevOpsStatus status = await Get(Lookup(http));

        Assert.Equal(DevOpsStatusKind.Failed, status.Kind);
    }

    [Fact]
    public async Task Lookup_Over64KiB_Failed()
    {
        string title = new string('a', DevOpsLookup.MaxBodyBytes);
        DevOpsStatus status = await Get(Lookup(FakeHttpHandler.Json("{\"fields\":{\"System.Title\":\"" + title + "\"}}")));

        Assert.Equal(DevOpsStatusKind.Failed, status.Kind);
    }

    // Long fields are cut to MaxFieldLength.
    [Fact]
    public async Task Lookup_LongTitle_Cut()
    {
        string title = new string('t', 2000);
        DevOpsStatus status = await Get(Lookup(FakeHttpHandler.Json("{\"fields\":{\"System.Title\":\"" + title + "\"}}")));

        Assert.Equal(DevOpsStatusKind.Found, status.Kind);
        Assert.Equal(DevOpsStatus.MaxFieldLength, status.Title.Length);
    }

    // AC-2, AC-3: no store, an unreadable store and no token send nothing.
    [Fact]
    public async Task Lookup_NoKeyStore_NoRequestNoRead()
    {
        FakeHttpHandler http = FakeHttpHandler.Json(FoundJson);
        FakeLicenceStore store = new FakeLicenceStore(supported: false, stored: Entry);

        DevOpsStatus status = await Get(Lookup(http, store));

        Assert.Equal(DevOpsStatusKind.NoKeyStore, status.Kind);
        Assert.Equal(0, http.Requests);
        Assert.Equal(0, store.Reads);
    }

    [Fact]
    public async Task Lookup_TokenUnreadable_NoRequest()
    {
        FakeHttpHandler http = FakeHttpHandler.Json(FoundJson);
        FakeLicenceStore store = new FakeLicenceStore(stored: Entry) { ReadThrows = true };

        DevOpsStatus status = await Get(Lookup(http, store));

        Assert.Equal(DevOpsStatusKind.TokenUnreadable, status.Kind);
        Assert.Equal(0, http.Requests);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Lookup_NoToken_NoRequest(string? stored)
    {
        FakeHttpHandler http = FakeHttpHandler.Json(FoundJson);

        DevOpsStatus status = await Get(Lookup(http, new FakeLicenceStore(stored: stored)));

        Assert.Equal(DevOpsStatusKind.NoToken, status.Kind);
        Assert.Equal(0, http.Requests);
    }

    // Round 3 (human feedback): a token saved for URL A is never sent when the lookup asks URL B (another organization
    // or project, or a bare token without a URL): TokenOtherUrl, no request, not cached; saved again for B it is sent.
    [Theory]
    [InlineData("https://dev.azure.com/other/proj")]
    [InlineData("https://dev.azure.com/org")]
    [InlineData("https://org.visualstudio.com/proj")]
    [InlineData(null)]
    public async Task Lookup_TokenForOtherUrl_NoRequest_SavedAgainSends(string? savedFor)
    {
        FakeHttpHandler http = FakeHttpHandler.Json(FoundJson);
        FakeLicenceStore store = new FakeLicenceStore(
            stored: savedFor is null ? Token : DevOpsTokenEntry.Format(new Uri(savedFor), Token));
        DevOpsLookup lookup = Lookup(http, store);

        DevOpsStatus status = await Get(lookup);

        Assert.Equal(DevOpsStatusKind.TokenOtherUrl, status.Kind);
        Assert.Equal(0, http.Requests);
        Assert.Empty(http.Authorizations);

        store.Stored = Entry;
        Assert.Equal(DevOpsStatusKind.Found, (await Get(lookup)).Kind);
        Assert.Equal(
            "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + Token)),
            Assert.Single(http.Authorizations));
    }

    // The entry: URL, one space, token; only an exact canonical URL match gives the token back.
    [Theory]
    [InlineData("https://dev.azure.com/org/proj patTok", "https://dev.azure.com/org/proj", "patTok")]
    [InlineData("https://dev.azure.com/org/proj patTok", "https://dev.azure.com/org/proj/", "patTok")]
    [InlineData("https://dev.azure.com/org/proj patTok", "https://dev.azure.com/org/proj2", null)]
    [InlineData("https://dev.azure.com/org/proj patTok", "https://dev.azure.com/org", null)]
    [InlineData("https://dev.azure.com/org/proj patTok", "https://evil.example.com/org/proj", null)]
    [InlineData("https://evil.example.com/org/proj patTok", "https://dev.azure.com/org/proj", null)]
    [InlineData("patTok", "https://dev.azure.com/org/proj", null)]
    [InlineData("https://dev.azure.com/org/proj ", "https://dev.azure.com/org/proj", null)]
    [InlineData(" patTok", "https://dev.azure.com/org/proj", null)]
    [InlineData("https://dev.azure.com/org/proj pat Tok", "https://dev.azure.com/org/proj", null)]
    [InlineData("", "https://dev.azure.com/org/proj", null)]
    [InlineData(null, "https://dev.azure.com/org/proj", null)]
    public void TokenEntry_TokenFor(string? stored, string url, string? expected)
    {
        Assert.Equal(expected, DevOpsTokenEntry.TokenFor(stored, new Uri(url)));
    }

    [Fact]
    public void TokenEntry_Format_RoundTrips()
    {
        Assert.True(DevOpsUrl.TryParse("https://Org.VisualStudio.com/", out Uri url));
        Assert.Equal("https://org.visualstudio.com/ " + Token, DevOpsTokenEntry.Format(url, Token));
        Assert.Equal(Token, DevOpsTokenEntry.TokenFor(DevOpsTokenEntry.Format(url, Token), url));
    }

    // AC-2: a handler that never answers gives Timeout once the (short, test) timeout is up.
    [Fact]
    public async Task Lookup_Hang_Timeout()
    {
        FakeHttpHandler http = FakeHttpHandler.Hang();

        DevOpsStatus status = await Get(Lookup(http, timeout: TimeSpan.FromMilliseconds(200)));

        Assert.Equal(DevOpsStatusKind.Timeout, status.Kind);
        Assert.Equal(1, http.Requests);
    }

    // AC-7: an exception that carries the token gives Failed, and the token is in no field of the result.
    [Fact]
    public async Task Lookup_ThrowWithToken_FailedNoToken()
    {
        FakeHttpHandler http = new FakeHttpHandler((request, _) =>
            throw new HttpRequestException("boom " + Token + " " + request.Headers.Authorization));

        DevOpsStatus status = await Get(Lookup(http));

        Assert.Equal(DevOpsStatusKind.Failed, status.Kind);
        Assert.DoesNotContain(Token, status.Title + status.State + status.Assignee + status, StringComparison.Ordinal);
    }

    // An item number below 1 and a URL that is not a DevOps address send nothing.
    [Fact]
    public async Task Lookup_BadItemOrUrl_NoRequest()
    {
        FakeHttpHandler http = FakeHttpHandler.Json(FoundJson);
        DevOpsLookup lookup = Lookup(http);

        Assert.Equal(DevOpsStatusKind.Failed, (await Get(lookup, 0)).Kind);
        Assert.Equal(
            DevOpsStatusKind.BadUrl,
            (await lookup.LookupAsync(new Uri("https://evil.example.com/org"), 1, CancellationToken.None).WaitAsync(Wait)).Kind);
        Assert.Equal(0, http.Requests);
    }

    // AC-4, AC-5: a found item is kept for 5 minutes (4:59 still kept, 5:01 asks again).
    [Fact]
    public async Task Lookup_Cache_FiveMinutes()
    {
        FakeHttpHandler http = FakeHttpHandler.Json(FoundJson);
        FakeLicenceStore store = new FakeLicenceStore(stored: Entry);
        DevOpsLookup lookup = Lookup(http, store);
        DateTime start = now;

        Assert.Equal(DevOpsStatusKind.Found, (await Get(lookup)).Kind);
        Assert.Equal(1, http.Requests);

        now = start.AddMinutes(4).AddSeconds(59);
        Assert.Equal("Fix the login", (await Get(lookup)).Title);
        Assert.Equal(1, http.Requests);
        Assert.Equal(1, store.Reads);

        now = start.AddMinutes(5).AddSeconds(1);
        Assert.Equal(DevOpsStatusKind.Found, (await Get(lookup)).Kind);
        Assert.Equal(2, http.Requests);

        // Another item is its own entry.
        await Get(lookup, 99);
        Assert.Equal(3, http.Requests);
    }

    // AC-5: a failure is never kept.
    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Lookup_Failure_NotCached(HttpStatusCode code)
    {
        FakeHttpHandler http = FakeHttpHandler.Status(code);
        DevOpsLookup lookup = Lookup(http);

        await Get(lookup);
        await Get(lookup);

        Assert.Equal(2, http.Requests);
    }

    [Fact]
    public async Task Lookup_NoToken_NotCached()
    {
        FakeHttpHandler http = FakeHttpHandler.Json(FoundJson);
        FakeLicenceStore store = new FakeLicenceStore();
        DevOpsLookup lookup = Lookup(http, store);

        Assert.Equal(DevOpsStatusKind.NoToken, (await Get(lookup)).Kind);
        store.Stored = Entry;

        Assert.Equal(DevOpsStatusKind.Found, (await Get(lookup)).Kind);
        Assert.Equal(1, http.Requests);
    }

    // AC-5: two lookups of one item at once share one request.
    [Fact]
    public async Task Lookup_Concurrent_OneRequest()
    {
        using SemaphoreSlim entered = new SemaphoreSlim(0);
        TaskCompletionSource release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeHttpHandler http = new FakeHttpHandler(async (request, token) =>
        {
            entered.Release();
            await release.Task.WaitAsync(token);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(FoundJson, Encoding.UTF8, "application/json"),
                RequestMessage = request,
            };
        });
        DevOpsLookup lookup = Lookup(http);

        Task<DevOpsStatus> first = lookup.LookupAsync(Base, 1234, CancellationToken.None);
        Task<DevOpsStatus> second = lookup.LookupAsync(Base, 1234, CancellationToken.None);
        Assert.True(await entered.WaitAsync(Wait));
        release.SetResult();

        Assert.Equal(DevOpsStatusKind.Found, (await first.WaitAsync(Wait)).Kind);
        Assert.Equal(DevOpsStatusKind.Found, (await second.WaitAsync(Wait)).Kind);
        Assert.Equal(1, http.Requests);
    }

    // AC-5: ClearCache makes the next lookup ask again.
    [Fact]
    public async Task Lookup_ClearCache_AsksAgain()
    {
        FakeHttpHandler http = FakeHttpHandler.Json(FoundJson);
        DevOpsLookup lookup = Lookup(http);

        await Get(lookup);
        lookup.ClearCache();
        await Get(lookup);

        Assert.Equal(2, http.Requests);
    }

    // A cancelled caller gets Failed at once and the lookup still never throws.
    [Fact]
    public async Task Lookup_CallerCancelled_Failed()
    {
        using CancellationTokenSource cancel = new CancellationTokenSource();
        cancel.Cancel();
        DevOpsLookup lookup = Lookup(FakeHttpHandler.Hang(), timeout: TimeSpan.FromMilliseconds(200));

        DevOpsStatus status = await lookup.LookupAsync(Base, 1234, cancel.Token).WaitAsync(Wait);

        Assert.Equal(DevOpsStatusKind.Failed, status.Kind);
    }

    // AC-11: the app's handler has no cookies, credentials, proxy, pre-authentication or redirects.
    [Fact]
    public void CreateHandler_Settings()
    {
        using SocketsHttpHandler handler = DevOpsLookup.CreateHandler();

        Assert.False(handler.UseCookies);
        Assert.Null(handler.Credentials);
        Assert.False(handler.UseProxy);
        Assert.False(handler.PreAuthenticate);
        Assert.False(handler.AllowAutoRedirect);
        Assert.NotNull(handler.ConnectCallback);
    }

    // AC-11: a GET through the app's handler to a loopback listener throws and the listener sees no connection.
    [Fact]
    public async Task CreateHandler_Loopback_ThrowsNoConnection()
    {
        TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using SocketsHttpHandler handler = DevOpsLookup.CreateHandler();
            using HttpClient client = new HttpClient(handler);

            await Assert.ThrowsAsync<HttpRequestException>(
                () => client.GetAsync(new Uri("http://127.0.0.1:" + port + "/")).WaitAsync(Wait));

            Assert.False(listener.Pending());
        }
        finally
        {
            listener.Stop();
        }
    }
}
