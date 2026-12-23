using System.Diagnostics;

namespace Context.Tests;

// Job 838 AC-3: on Linux there is no desktop app, so `context item <n> --open` must fail cleanly. The test starts the
// real tool (on macOS or Windows it would start the app, so it returns early there) with HOME and XDG_CONFIG_HOME in
// its own temp folder and without CONTEXT_HOME (which has its own refusal line) or CONTEXT_GRAPH.
public sealed class LinuxOpenProcessTests : IDisposable
{
    // The longest the real tool may take for the command before the test fails.
    private const int ProcessWaitMs = 30_000;

    private readonly string user;

    public LinuxOpenProcessTests()
    {
        user = Path.Combine(Path.GetTempPath(), "context-linux-open-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(user);
    }

    public void Dispose()
    {
        Directory.Delete(user, recursive: true);
    }

    [Fact]
    public async Task ItemOpen_OnLinux_SaysTheDesktopAppCantStart_AndExits1()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        string tool = Path.Combine(AppContext.BaseDirectory, "Context.dll");
        Assert.True(File.Exists(tool), tool);
        string host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } path ? path : "dotnet";
        ProcessStartInfo start = new ProcessStartInfo(host)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = user,
        };
        foreach (string arg in new[] { tool, "item", "5", "--open" })
        {
            start.ArgumentList.Add(arg);
        }

        start.Environment["HOME"] = user;
        start.Environment["XDG_CONFIG_HOME"] = Path.Combine(user, ".config");
        start.Environment.Remove("CONTEXT_HOME");
        start.Environment.Remove("CONTEXT_GRAPH");
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";

        using Process process = Process.Start(start)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(ProcessWaitMs))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"context item 5 --open did not exit within {ProcessWaitMs} ms.");
        }

        await process.WaitForExitAsync();
        _ = await stdout;
        Assert.Equal("Can't start the desktop app.\n", await stderr);
        Assert.Equal(1, process.ExitCode);
    }
}
