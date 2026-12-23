using Context;

static DateOnly Today() => DateOnly.FromDateTime(DateTime.Now);

// One command, plain text, then exit: the scriptable command line. No arguments is a usage error.
Console.OutputEncoding = System.Text.Encoding.UTF8;
using SocketsHttpHandler http = new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 };
return new Cli(
    Console.Out,
    Console.Error,
    NoteStore.DefaultFolder(),
    Today,
    () => DateTime.Now,
    http,
    new ProcessDesktopLauncher())
{
    // Job 666: the graph variable is read here, so Cli itself reads no environment.
    GraphVariable = Environment.GetEnvironmentVariable("CONTEXT_GRAPH"),
    // Job 834: the app folder variable and the folder a relative one is resolved from, read here for the same reason.
    HomeVariable = Environment.GetEnvironmentVariable("CONTEXT_HOME"),
    WorkingFolder = Environment.CurrentDirectory,
    // Job 668: `context mcp` serves MCP over the standard streams; nothing else is written to stdout meanwhile.
    Mcp = new StdioMcpHost(
        Console.OpenStandardInput(), Console.OpenStandardOutput(), Today, TimeZoneInfo.Local, new GitCommitLog()),
}.Run(args);
