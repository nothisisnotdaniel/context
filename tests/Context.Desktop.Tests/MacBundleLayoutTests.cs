using System.Diagnostics;
using System.Text.Json;

namespace Context.Tests;

/// <summary>
/// Job 1133: the app's real published names, bundled by <c>macos-app.sh</c>, leave no folder with a dot in its name
/// below <c>Contents/MacOS</c>, which codesign would take for a nested bundle and refuse. On macOS the real codesign
/// signs and verifies the bundles too (ad hoc, so no keychain or certificate). The files are stand-ins; only their
/// names are real.
/// </summary>
public class MacBundleLayoutTests
{
    private const string DecisionCss = "wwwroot/_content/Verdict.DecisionUi/decision.css";
    private const string Codesign = "/usr/bin/codesign";

    /// <summary>The identity the test's codesign wrapper turns into <c>-</c>, which macos-sign.sh itself refuses.</summary>
    private const string AdHocIdentity = "test-ad-hoc";

    /// <summary>Bounds the wait for one process, below the 60 s hang timeout; a run takes a few seconds.</summary>
    private static readonly TimeSpan ProcessLimit = TimeSpan.FromSeconds(50);

    // AC-5 on Linux and macOS, AC-6 on macOS only.
    [Theory]
    [InlineData("osx-arm64")]
    [InlineData("osx-x64")]
    public async Task PublishedApp_BundlesWithoutADottedFolderInMacOS_AndSigns(string rid)
    {
        // macos-app.sh is a POSIX shell script.
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = Path.Combine(Path.GetTempPath(), "context-mac-bundle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            List<string> paths = [.. await PathsOutsideWwwroot(rid, folder), .. WwwrootPaths()];
            Assert.Contains("Context.Desktop", paths);
            Assert.Contains("Assets/Context.icns", paths);
            Assert.Contains("wwwroot/index.html", paths);
            Assert.Contains(DecisionCss, paths);
            WritePublishFolder(Path.Combine(folder, "publish"), paths);

            await RunOk(folder, "sh", [Script("macos-app.sh"), "publish", "1.2.3", "out"]);

            string macos = Path.Combine(folder, "out", "Context.app", "Contents", "MacOS");
            Assert.Equal("../Resources/wwwroot", new FileInfo(Path.Combine(macos, "wwwroot")).LinkTarget);
            Assert.All(paths, path => Assert.True(File.Exists(Path.Combine(macos, path)), path + " is not in the bundle."));
            Assert.DoesNotContain(
                FoldersWithoutLinks(macos), name => Path.GetFileName(name).Contains('.', StringComparison.Ordinal));

            if (OperatingSystem.IsMacOS())
            {
                await RunOk(folder, "cp", ["-R", "out", "out-inside-out"]);
                string deep = Path.Combine("out", "Context.app");
                await RunOk(folder, Codesign, ["--force", "--deep", "-s", "-", deep]);
                await VerifiesUntilAByteChanges(folder, deep);

                string insideOut = Path.Combine("out-inside-out", "Context.app");
                await SignInsideOut(folder, insideOut);
                await VerifiesUntilAByteChanges(folder, insideOut);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// Runs <c>macos-sign.sh</c> itself, with a codesign that passes every call on to the real one, but ad hoc and
    /// without <c>--timestamp</c> (which needs a certificate and the network).
    /// </summary>
    private static async Task SignInsideOut(string folder, string app)
    {
        string wrapper = Path.Combine(folder, "codesign-ad-hoc");
        File.WriteAllText(
            wrapper,
            "#!/bin/sh\n"
                + "for argument do\n"
                + "  shift\n"
                + "  case \"$argument\" in\n"
                + "    --timestamp) ;;\n"
                + "    " + AdHocIdentity + ") set -- \"$@\" - ;;\n"
                + "    *) set -- \"$@\" \"$argument\" ;;\n"
                + "  esac\n"
                + "done\n"
                + "exec " + Codesign + " \"$@\"\n");
        MakeExecutable(wrapper);
        await RunOk(
            folder, "sh", [Script("macos-sign.sh"), app, AdHocIdentity, Script("macos-entitlements.plist")], ("CODESIGN", wrapper));
    }

    private static async Task VerifiesUntilAByteChanges(string folder, string app)
    {
        string[] verify = ["--verify", "--deep", "--strict", app];
        await RunOk(folder, Codesign, verify);

        string css = Path.Combine(folder, app, "Contents", "Resources", DecisionCss);
        byte[] bytes = File.ReadAllBytes(css);
        bytes[0] ^= 1;
        File.WriteAllBytes(css, bytes);

        (int code, _, string error) = await Run(folder, Codesign, verify);
        Assert.True(code != 0, app + " still verifies after a change in " + DecisionCss);
        Assert.Contains("a sealed resource is missing or invalid", error, StringComparison.Ordinal);
    }

    /// <summary>
    /// The relative paths <c>dotnet publish</c> writes for <paramref name="rid"/>, self-contained as release.yml does,
    /// without <c>wwwroot</c>. Nothing is published; MSBuild's own files go to <paramref name="folder"/>.
    /// </summary>
    private static async Task<List<string>> PathsOutsideWwwroot(string rid, string folder)
    {
        string json = await RunOk(
            RepoFiles.Root(),
            "dotnet",
            [
                "msbuild",
                RepoFiles.DesktopFolder,
                "-nologo",
                "-nodeReuse:false",
                "-t:GenerateStaticWebAssetsManifest;ComputeResolvedFilesToPublishList",
                "-getItem:ResolvedFileToPublish",
                "-p:TargetFramework=net10.0",
                "-p:RuntimeIdentifier=" + rid,
                "-p:SelfContained=true",
                "-p:Configuration=" + Configuration(),
                "-p:IntermediateOutputPath=" + Path.Combine(folder, "obj") + "/",
            ]);
        using JsonDocument document = JsonDocument.Parse(json);
        return [.. document.RootElement.GetProperty("Items").GetProperty("ResolvedFileToPublish").EnumerateArray()
            .Select(item => item.GetProperty("RelativePath").GetString()!.Replace('\\', '/'))];
    }

    /// <summary>The paths below <c>wwwroot</c>, packages' files included, from the app's static web assets manifest.</summary>
    private static List<string> WwwrootPaths()
    {
        string manifest = Path.Combine(
            RepoFiles.Root(), RepoFiles.DesktopFolder, "bin", Configuration(), "net10.0", "Context.Desktop.staticwebassets.runtime.json");
        Assert.True(File.Exists(manifest), manifest + " is missing.");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifest));
        List<string> paths = [];
        AddAssets(document.RootElement.GetProperty("Root"), "wwwroot", paths);
        return paths;
    }

    private static void AddAssets(JsonElement node, string path, List<string> paths)
    {
        if (node.GetProperty("Asset").ValueKind == JsonValueKind.Object)
        {
            paths.Add(path);
        }

        JsonElement children = node.GetProperty("Children");
        if (children.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty child in children.EnumerateObject())
            {
                AddAssets(child.Value, path + "/" + child.Name, paths);
            }
        }
    }

    /// <summary>This test run's configuration, which the app was built with too.</summary>
    private static string Configuration() => new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;

    /// <summary>One stand-in file per path; on macOS the executable is a real program, which codesign needs.</summary>
    private static void WritePublishFolder(string publish, List<string> paths)
    {
        foreach (string path in paths)
        {
            string file = Path.Combine(publish, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "stand-in for " + path + "\n");
        }

        string executable = Path.Combine(publish, "Context.Desktop");
        if (OperatingSystem.IsMacOS())
        {
            File.WriteAllBytes(executable, File.ReadAllBytes("/usr/bin/true"));
        }

        MakeExecutable(executable);
    }

    private static void MakeExecutable(string file)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>The folders under <paramref name="folder"/>; links are left out and not followed.</summary>
    private static List<string> FoldersWithoutLinks(string folder)
    {
        EnumerationOptions options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false,
        };
        List<string> found = [.. Directory.EnumerateDirectories(folder, "*", options)];
        Assert.Contains(Path.Combine(folder, "Assets"), found);
        return found;
    }

    private static string Script(string name) => Path.Combine(RepoFiles.Root(), ".github", "scripts", name);

    private static async Task<string> RunOk(
        string folder, string program, string[] arguments, params (string Name, string Value)[] environment)
    {
        (int code, string output, string error) = await Run(folder, program, arguments, environment);
        Assert.True(code == 0, program + " " + string.Join(' ', arguments) + " exit " + code + ": " + error + output);
        return output;
    }

    private static async Task<(int Code, string Output, string Error)> Run(
        string folder, string program, string[] arguments, params (string Name, string Value)[] environment)
    {
        ProcessStartInfo startInfo = new ProcessStartInfo(program)
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach ((string name, string value) in environment)
        {
            startInfo.Environment[name] = value;
        }

        using Process process = Process.Start(startInfo)!;
        using CancellationTokenSource limit = new CancellationTokenSource(ProcessLimit);
        try
        {
            Task<string> error = process.StandardError.ReadToEndAsync(limit.Token);
            string output = await process.StandardOutput.ReadToEndAsync(limit.Token);
            string errors = await error;
            await process.WaitForExitAsync(limit.Token);
            return (process.ExitCode, output, errors);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail(program + " did not end within " + ProcessLimit + ".");
            throw;
        }
    }
}
