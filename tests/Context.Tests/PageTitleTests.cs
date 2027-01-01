using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Context.Tests;

// 244 AC-7: PageTitleFetcher reads a pasted link's page title with one GET and never throws; FakeHttpHandler only, no
// network. Job 907: the address check, the handler from CreateHandler() (against loopback listeners on port 0, never
// the internet) and the limit of 3 fetches at once; every wait on async work is bounded by Wait.
public sealed class PageTitleTests
{
    private const string Url = "https://e.x/page";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    // The fetch limit of the loopback listener tests, longer than Wait: on a busy machine the app's 3 s ran out first,
    // which ended the fetch before it connected, or gave the expected null for the wrong reason (job 1167).
    private static readonly TimeSpan FetchLimit = TimeSpan.FromSeconds(30);

    // One GET of the URL, no Cookie or Authorization header, and the first title, cleaned.
    [Fact]
    public async Task Ok_OneGetWithoutCookies_FirstTitle()
    {
        List<HttpRequestMessage> seen = [];
        FakeHttpHandler handler = new FakeHttpHandler((request, _) =>
        {
            seen.Add(request);
            return Task.FromResult(Answer(request, Html("<html><head><TITLE lang=en>\n A &amp; B\t &lt;c&gt;  </TITLE><title>Second</title>")));
        });

        string? title = await Fetch(handler, Url);

        Assert.Equal("A & B <c>", title);
        HttpRequestMessage request = Assert.Single(seen);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(new Uri(Url), request.RequestUri);
        Assert.False(request.Headers.Contains("Cookie"));
        Assert.Null(request.Headers.Authorization);
        Assert.Equal(1, handler.Requests);
    }

    // application/xhtml+xml, a charset and no Content-Type at all are read too.
    [Theory]
    [InlineData("application/xhtml+xml")]
    [InlineData("TEXT/HTML")]
    [InlineData(null)]
    public async Task HtmlContentTypes_AreRead(string? mediaType)
    {
        FakeHttpHandler handler = Ok(Html("<title>Page</title>", mediaType));

        Assert.Equal("Page", await Fetch(handler, Url));
    }

    // The declared charset decodes the bytes.
    [Fact]
    public async Task Charset_DecodesTheBody()
    {
        ByteArrayContent content = new ByteArrayContent(Encoding.Latin1.GetBytes("<title>Café</title>"));
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/html") { CharSet = "iso-8859-1" };

        Assert.Equal("Café", await Fetch(Ok(content), Url));
    }

    // Control characters become spaces, bidi controls are removed; a long title is cut to 200 characters, never inside a surrogate pair.
    [Fact]
    public async Task LongTitle_CutTo200()
    {
        Assert.Equal(new string('a', 200), await Fetch(Ok(Html("<title>" + new string('a', 300) + "</title>")), Url));
        string emoji = new string('b', 199) + "\U0001F600" + "c";
        Assert.Equal(new string('b', 199), await Fetch(Ok(Html("<title>" + emoji + "</title>")), Url));
        Assert.Equal("a b", await Fetch(Ok(Html("<title>a&#1;\u0007b</title>")), Url));
        Assert.Equal("ab c", await Fetch(Ok(Html("<title>a\u202Eb&#x2066; \u200Fc</title>")), Url));
    }

    // A title within the first 256 KiB of a bigger body is found; one after it is not read.
    [Fact]
    public async Task Body_OnlyTheFirst256KiB()
    {
        string padding = new string(' ', PageTitleFetcher.MaxBodyBytes);
        Assert.Equal("Early", await Fetch(Ok(Html("<title>Early</title>" + padding)), Url));
        Assert.Null(await Fetch(Ok(Html(padding + "<title>Late</title>")), Url));
        Assert.Null(await Fetch(Ok(Html(new string(' ', PageTitleFetcher.MaxBodyBytes - 10) + "<title>Cut off</title>")), Url));
    }

    // No title, an empty one or one that is only whitespace gives null.
    [Theory]
    [InlineData("<html><body>No title</body></html>")]
    [InlineData("<title></title>")]
    [InlineData("<title> \n &nbsp; </title>")]
    [InlineData("<title>Never closed")]
    [InlineData("")]
    public async Task NoTitle_Null(string body)
    {
        Assert.Null(await Fetch(Ok(Html(body)), Url));
    }

    // A non-2xx status gives null.
    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.MovedPermanently)]
    public async Task NotSuccess_Null(HttpStatusCode status)
    {
        FakeHttpHandler handler = new FakeHttpHandler(
            (request, _) => Task.FromResult(Answer(request, Html("<title>Error</title>"), status)));

        Assert.Null(await Fetch(handler, Url));
    }

    // A Content-Type that is present and not HTML gives null.
    [Theory]
    [InlineData("text/plain")]
    [InlineData("application/json")]
    [InlineData("image/png")]
    public async Task OtherContentType_Null(string mediaType)
    {
        Assert.Null(await Fetch(Ok(Html("<title>Page</title>", mediaType)), Url));
    }

    // A final address that is not http(s) gives null; one that is still gives the title.
    [Theory]
    [InlineData("ftp://e.x/file", null)]
    [InlineData("file:///etc/passwd", null)]
    [InlineData("http://e.x/moved", "Page")]
    public async Task FinalUri_MustBeWeb(string final, string? expected)
    {
        FakeHttpHandler handler = FakeHttpHandler.RedirectTo(final, Html("<title>Page</title>"));

        Assert.Equal(expected, await Fetch(handler, Url));
    }

    // A timeout, a network error or a cancelled token gives null.
    [Fact]
    public async Task TimeoutErrorOrCancel_Null()
    {
        Assert.Null(await Fetch(FakeHttpHandler.Hang(), Url));
        Assert.Null(await Fetch(FakeHttpHandler.Throw(), Url));

        FakeHttpHandler handler = Ok(Html("<title>Page</title>"));
        using CancellationTokenSource cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        Assert.Null(await new PageTitleFetcher(handler, TimeSpan.FromSeconds(30)).FetchAsync(Url, cancelled.Token));
    }

    // A bad URL gives null and sends nothing.
    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("ftp://e.x/a")]
    [InlineData("file:///etc/passwd")]
    [InlineData("/relative/path")]
    [InlineData("https://user:secret@e.x/a")]
    [InlineData(" https://e.x/a")]
    public async Task BadUrl_NullAndNoRequest(string url)
    {
        FakeHttpHandler handler = Ok(Html("<title>Page</title>"));

        Assert.Null(await Fetch(handler, url));
        Assert.Equal(0, handler.Requests);
    }

    // At most 2048 characters.
    [Fact]
    public async Task LongUrl_Limit()
    {
        string longest = "https://e.x/" + new string('a', PageTitleFetcher.MaxUrlLength - 12);
        FakeHttpHandler handler = Ok(Html("<title>Page</title>"));

        Assert.Equal("Page", await Fetch(handler, longest));
        Assert.Null(await Fetch(handler, longest + "a"));
        Assert.Equal(1, handler.Requests);
    }

    // 907 AC-1: the first, a middle and the last address of every refused range, IPv4 ones also IPv4-mapped.
    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("0.1.2.3")]
    [InlineData("0.255.255.255")]
    [InlineData("10.0.0.0")]
    [InlineData("10.128.0.1")]
    [InlineData("10.255.255.255")]
    [InlineData("100.64.0.0")]
    [InlineData("100.100.0.1")]
    [InlineData("100.127.255.255")]
    [InlineData("127.0.0.0")]
    [InlineData("127.0.0.1")]
    [InlineData("127.255.255.255")]
    [InlineData("169.254.0.0")]
    [InlineData("169.254.169.254")]
    [InlineData("169.254.255.255")]
    [InlineData("172.16.0.0")]
    [InlineData("172.20.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.0.0")]
    [InlineData("192.168.1.1")]
    [InlineData("192.168.255.255")]
    [InlineData("224.0.0.0")]
    [InlineData("230.1.2.3")]
    [InlineData("239.255.255.255")]
    [InlineData("255.255.255.255")]
    public void IsRefused_RefusedIPv4AndMappedForms(string text)
    {
        IPAddress address = IPAddress.Parse(text);

        Assert.True(TitleAddress.IsRefused(address));
        Assert.True(TitleAddress.IsRefused(address.MapToIPv6()));
        Assert.True(TitleAddress.IsRefused(IPAddress.Parse("::ffff:" + text)));
    }

    [Theory]
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("fe80::")]
    [InlineData("fe80::1")]
    [InlineData("fe9f::1")]
    [InlineData("febf:ffff:ffff:ffff:ffff:ffff:ffff:ffff")]
    [InlineData("fc00::")]
    [InlineData("fd12:3456::1")]
    [InlineData("fdff:ffff:ffff:ffff:ffff:ffff:ffff:ffff")]
    [InlineData("ff00::")]
    [InlineData("ff02::1")]
    [InlineData("ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff")]
    public void IsRefused_RefusedIPv6(string text)
    {
        Assert.True(TitleAddress.IsRefused(IPAddress.Parse(text)));
    }

    [Theory]
    [InlineData("93.184.216.34")]
    [InlineData("2606:4700::1")]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("100.128.0.1")]
    [InlineData("192.169.0.1")]
    [InlineData("::ffff:93.184.216.34")]
    public void IsRefused_PublicAllowed(string text)
    {
        Assert.False(TitleAddress.IsRefused(IPAddress.Parse(text)));
    }

    // 907 AC-2 (a): a loopback host, as an IP literal or as a name, gives null and never connects.
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    public async Task Handler_LoopbackHost_NullAndNoConnection(string host)
    {
        TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using SocketsHttpHandler handler = PageTitleFetcher.CreateHandler();

            string? title = await new PageTitleFetcher(handler, FetchLimit)
                .FetchAsync("http://" + host + ":" + port + "/", CancellationToken.None)
                .WaitAsync(Wait);

            Assert.Null(title);
            Assert.False(listener.Pending());
        }
        finally
        {
            listener.Stop();
        }
    }

    // 907 AC-2 (b): a redirect to a refused address gives null; the first hop was served, the target never connected.
    [Fact]
    public async Task Handler_RedirectToRefused_NullAndNoConnection()
    {
        TcpListener first = new TcpListener(IPAddress.Loopback, 0);
        TcpListener target = new TcpListener(IPAddress.Loopback, 0);
        first.Start();
        target.Start();
        try
        {
            int firstPort = ((IPEndPoint)first.LocalEndpoint).Port;
            int targetPort = ((IPEndPoint)target.LocalEndpoint).Port;
            Task<int> served = ServeRedirect(first, "http://127.0.0.1:" + targetPort + "/");
            using SocketsHttpHandler handler =
                PageTitleFetcher.CreateHandler(ep => ep.Port != firstPort && TitleAddress.IsRefused(ep.Address));

            string? title = await new PageTitleFetcher(handler, FetchLimit)
                .FetchAsync("http://127.0.0.1:" + firstPort + "/", CancellationToken.None)
                .WaitAsync(Wait);

            Assert.Null(title);
            Assert.Equal(1, await served.WaitAsync(Wait));
            Assert.False(target.Pending());
        }
        finally
        {
            first.Stop();
            target.Stop();
        }
    }

    // 907 AC-2 (c): the control for (b): with a check that refuses nothing, the redirect target gets a connection.
    [Fact]
    public async Task Handler_RedirectAllowed_TargetConnected()
    {
        TcpListener first = new TcpListener(IPAddress.Loopback, 0);
        TcpListener target = new TcpListener(IPAddress.Loopback, 0);
        first.Start();
        target.Start();
        try
        {
            int firstPort = ((IPEndPoint)first.LocalEndpoint).Port;
            int targetPort = ((IPEndPoint)target.LocalEndpoint).Port;
            Task<int> served = ServeRedirect(first, "http://127.0.0.1:" + targetPort + "/");
            using SocketsHttpHandler handler = PageTitleFetcher.CreateHandler(_ => false);

            Task<string?> fetch = new PageTitleFetcher(handler, FetchLimit)
                .FetchAsync("http://127.0.0.1:" + firstPort + "/", CancellationToken.None);
            Task<TcpClient> accept = target.AcceptTcpClientAsync();
            // The target never answers, so a fetch that ends first has failed before it got there.
            Assert.True(
                await Task.WhenAny(accept, fetch).WaitAsync(Wait) == accept,
                "The fetch ended before the redirect target got a connection.");
            using (TcpClient reached = await accept)
            {
                Assert.True(reached.Connected);
                // The handler connects again when a server closes without an answer. Stopped first, the target refuses
                // that; else the new connection would wait unanswered in the backlog until the fetch's limit (job 1167).
                target.Stop();
            }

            Assert.Null(await fetch.WaitAsync(Wait));
            Assert.Equal(1, await served.WaitAsync(Wait));
        }
        finally
        {
            first.Stop();
            target.Stop();
        }
    }

    // 907 AC-5: the handler's settings.
    [Fact]
    public void CreateHandler_Settings()
    {
        using SocketsHttpHandler handler = PageTitleFetcher.CreateHandler();

        Assert.False(handler.UseProxy);
        Assert.False(handler.UseCookies);
        Assert.Null(handler.Credentials);
        Assert.True(handler.AllowAutoRedirect);
        Assert.Equal(5, handler.MaxAutomaticRedirections);
        Assert.NotNull(handler.ConnectCallback);
    }

    // 907 AC-3: with 3 fetches hanging a 4th waits and times out without a request; once one finishes, the next runs.
    [Fact]
    public async Task AtMostThreeAtOnce()
    {
        int count = 0;
        TaskCompletionSource[] gates =
        [
            new(TaskCreationOptions.RunContinuationsAsynchronously),
            new(TaskCreationOptions.RunContinuationsAsynchronously),
            new(TaskCreationOptions.RunContinuationsAsynchronously),
        ];
        TaskCompletionSource threeArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource fourthArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeHttpHandler handler = new FakeHttpHandler(async (request, _) =>
        {
            int n = Interlocked.Increment(ref count);
            if (n == 3)
            {
                threeArrived.TrySetResult();
            }

            if (n == 4)
            {
                fourthArrived.TrySetResult();
            }

            if (n <= 3)
            {
                await gates[n - 1].Task;
            }

            return Answer(request, Html(n <= 3 ? "<title>Held</title>" : "<title>Next</title>"));
        });
        PageTitleFetcher fetcher = new PageTitleFetcher(handler, TimeSpan.FromSeconds(3));
        try
        {
            Task<string?>[] held =
            [
                fetcher.FetchAsync(Url, CancellationToken.None),
                fetcher.FetchAsync(Url, CancellationToken.None),
                fetcher.FetchAsync(Url, CancellationToken.None),
            ];
            await threeArrived.Task.WaitAsync(Wait);

            Assert.Null(await fetcher.FetchAsync(Url, CancellationToken.None).WaitAsync(Wait));
            Assert.Equal(3, Volatile.Read(ref count));

            Task<string?> fifth = fetcher.FetchAsync(Url, CancellationToken.None);
            gates[0].TrySetResult();
            await fourthArrived.Task.WaitAsync(Wait);
            Assert.Equal("Next", await fifth.WaitAsync(Wait));
            await held[0].WaitAsync(Wait);
        }
        finally
        {
            foreach (TaskCompletionSource gate in gates)
            {
                gate.TrySetResult();
            }
        }
    }

    // 907 AC-5: the desktop builds its title handler with CreateHandler() and keeps the 3 s timeout.
    [Fact]
    public void DesktopProgram_UsesCreateHandler()
    {
        string program = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Context.Desktop", "Program.cs"));

        Assert.Contains("using SocketsHttpHandler titleHttp = PageTitleFetcher.CreateHandler();", program);
        Assert.Contains("new PageTitleFetcher(titleHttp, TimeSpan.FromSeconds(3))", program);
        Assert.DoesNotContain("titleHttp = new SocketsHttpHandler", program);
    }

    // 907 AC-7: the fetcher logs nothing and shows no message.
    [Fact]
    public void PageTitleSource_NoLogging()
    {
        string source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Context.Core", "PageTitle.cs"));

        foreach (string banned in new[] { "ILogger", "Console.", "Debug.", "Trace.", "CrashLog" })
        {
            Assert.DoesNotContain(banned, source);
        }
    }

    // Accepts one connection, reads the request head, answers a 302 to location and closes; the requests it saw.
    private static async Task<int> ServeRedirect(TcpListener listener, string location)
    {
        using TcpClient client = await listener.AcceptTcpClientAsync();
        NetworkStream stream = client.GetStream();
        byte[] buffer = new byte[8192];
        int filled = 0;
        while (filled < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(filled));
            if (read == 0)
            {
                break;
            }

            filled += read;
            if (Encoding.ASCII.GetString(buffer, 0, filled).Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                break;
            }
        }

        string head = Encoding.ASCII.GetString(buffer, 0, filled);
        Assert.StartsWith("GET / HTTP/1.1\r\n", head);
        byte[] answer = Encoding.ASCII.GetBytes(
            "HTTP/1.1 302 Found\r\nLocation: " + location + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(answer);
        await stream.FlushAsync();
        return 1;
    }

    private static string RepoRoot()
    {
        DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Context.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        Assert.Fail("No folder containing Context.slnx found above " + AppContext.BaseDirectory);
        return string.Empty;
    }

    private static Task<string?> Fetch(FakeHttpHandler handler, string url) =>
        new PageTitleFetcher(handler, CalendarFeedTests.TimeoutFor(handler)).FetchAsync(url, CancellationToken.None);

    private static FakeHttpHandler Ok(HttpContent content) =>
        new((request, _) => Task.FromResult(Answer(request, content)));

    private static HttpResponseMessage Answer(
        HttpRequestMessage request, HttpContent content, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = content, RequestMessage = request };

    private static ByteArrayContent Html(string body, string? mediaType = "text/html")
    {
        ByteArrayContent content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        if (mediaType is not null)
        {
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType);
        }

        return content;
    }
}
