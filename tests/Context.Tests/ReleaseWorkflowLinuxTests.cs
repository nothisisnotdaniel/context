using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Context.Tests;

/// <summary>
/// Job 838: the Linux archives of the command-line tool in <c>release.yml</c> (the publish loop, its smoke check run
/// in <c>bash</c> against stub archives) and the tool package that stays one portable <c>Context.&lt;version&gt;.nupkg</c>.
/// Job 935: their checksum file <c>context-&lt;version&gt;-SHA256SUMS</c>, written by <c>Write checksums</c>.
/// </summary>
public sealed partial class ReleaseWorkflowTests
{
    private const string LinuxPublishStep = "Publish Linux tools";
    private const string LinuxSmokeStep = "Smoke check the Linux tool";
    private const string ChecksumStep = "Write checksums";

    /// <summary>Bounds each <c>sha256sum -c</c> run of the 935 tests; it waits for the exit, never for a time.</summary>
    private const int ChecksumWaitMs = 60_000;

    /// <summary>Bounds the <c>dotnet pack</c> of the AC-7 test; it waits for the exit, never for a time.</summary>
    private const int PackWaitMs = 300_000;

    private static readonly string[] LinuxRids = ["linux-x64", "linux-arm64", "linux-musl-x64", "linux-musl-arm64"];

    // AC-1: one loop over the four RIDs publishes a self-contained, single-file, untrimmed binary, renames it to
    // context and packs it as the only entry of context-<version>-<rid>.tar.gz.
    [Fact]
    public void LinuxPublishStep_PublishesFourSelfContainedSingleFiles()
    {
        YamlMapping step = Step(ReadWorkflow(), LinuxPublishStep);
        Assert.Equal(["name", "run"], Sorted(step.Keys));

        Assert.Equal(
            [
                "for RID in linux-x64 linux-arm64 linux-musl-x64 linux-musl-arm64; do",
                "dotnet publish src/Context -c Release --self-contained -p:Version=\"$VERSION\" -r \"$RID\""
                    + " -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishTrimmed=false"
                    + " -o \"publish/$RID\"",
                "mkdir -p \"dist/$RID\"",
                "cp \"publish/$RID/Context\" \"dist/$RID/context\"",
                "tar -czf \"context-$VERSION-$RID.tar.gz\" -C \"dist/$RID\" context",
                "done",
            ],
            Lines(Scalar(step["run"])));
    }

    // AC-1, AC-5: the four archives go into the draft with the tool package, and the publish step waits for them.
    // 935 AC-1, AC-5: their checksum file follows them in the create line and in the publish list.
    [Fact]
    public void LinuxArchives_AreInTheCreateLine_AndInThePublishList()
    {
        string create = Scalar(Step(ReadWorkflow(), "Create GitHub release")["run"]);
        string line = Assert.Single(Lines(create), text => text.StartsWith("gh release create ", StringComparison.Ordinal));
        string names = string.Concat(LinuxRids.Select(rid => " \"context-$VERSION-" + rid + ".tar.gz\""));
        Assert.Contains(
            "\"nupkg/Context.$VERSION.nupkg\"" + names + " \"context-$VERSION-SHA256SUMS\" --title",
            line,
            StringComparison.Ordinal);

        string publish = string.Join("\n", JobRunScripts(ReadWorkflow(), "publish"));
        Assert.Contains(
            "\"Context.$VERSION.nupkg\"" + names + " \"context-$VERSION-SHA256SUMS\" \"Context-$VERSION-osx-arm64.zip\"",
            publish,
            StringComparison.Ordinal);
        Assert.Equal(
            LinuxRids.Select(rid => "context-1.2.3-" + rid + ".tar.gz").Append("context-1.2.3-SHA256SUMS"),
            PublishAssets("1.2.3").Skip(1).Take(5));
    }

    // 935 AC-4: Write checksums is a plain run: step with only name and run, right before Create GitHub release,
    // and its two lines swallow no failure and interpolate no expression.
    [Fact]
    public void ChecksumStep_IsAPlainRunStepRightBeforeTheCreate()
    {
        YamlMapping step = Step(ReadWorkflow(), ChecksumStep);
        Assert.Equal(["name", "run"], Sorted(step.Keys));
        int index = Array.IndexOf(StepNames, ChecksumStep);
        Assert.Equal("Create GitHub release", StepNames[index + 1]);
        Assert.Equal(LinuxSmokeStep, StepNames[index - 1]);

        string script = Scalar(step["run"]);
        Assert.Equal(
            [
                "sha256sum \"context-$VERSION-linux-x64.tar.gz\" \"context-$VERSION-linux-arm64.tar.gz\""
                    + " \"context-$VERSION-linux-musl-x64.tar.gz\" \"context-$VERSION-linux-musl-arm64.tar.gz\""
                    + " > \"context-$VERSION-SHA256SUMS\"",
                "(cd nupkg && sha256sum \"Context.$VERSION.nupkg\") >> \"context-$VERSION-SHA256SUMS\"",
            ],
            Lines(script));
        Assert.DoesNotContain("${{", script, StringComparison.Ordinal);
        Assert.DoesNotContain("|| true", script, StringComparison.Ordinal);
        Assert.DoesNotContain("set +e", script, StringComparison.Ordinal);
    }

    // 935 AC-2, AC-3: the step run in bash against stub archives and a stub nupkg writes five sha256sum lines with
    // plain names, sha256sum -c accepts them in one folder and refuses a changed byte.
    [Fact]
    public async Task ChecksumStep_WritesTheSha256SumsOfTheLinuxArchivesAndTheNupkg()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            List<string> names = [.. LinuxRids.Select(rid => "context-1.2.3-" + rid + ".tar.gz")];
            Dictionary<string, byte[]> contents = new Dictionary<string, byte[]>();
            foreach (string name in names)
            {
                contents[name] = System.Text.Encoding.UTF8.GetBytes("archive " + name);
                File.WriteAllBytes(Path.Combine(folder, name), contents[name]);
            }

            Directory.CreateDirectory(Path.Combine(folder, "nupkg"));
            contents["Context.1.2.3.nupkg"] = System.Text.Encoding.UTF8.GetBytes("package");
            File.WriteAllBytes(Path.Combine(folder, "nupkg", "Context.1.2.3.nupkg"), contents["Context.1.2.3.nupkg"]);
            names.Add("Context.1.2.3.nupkg");

            ScriptResult result = await RunStep(folder, Scalar(Step(ReadWorkflow(), ChecksumStep)["run"]), "1.2.3");
            Assert.True(result.Code == 0, "Write checksums exit " + result.Code + ": " + result.Err);

            string sums = Path.Combine(folder, "context-1.2.3-SHA256SUMS");
            Assert.Equal(
                names.Select(name => Convert.ToHexStringLower(SHA256.HashData(contents[name])) + "  " + name),
                File.ReadAllLines(sums));
            Assert.DoesNotContain('/', File.ReadAllText(sums));
            Assert.DoesNotContain("osx", File.ReadAllText(sums), StringComparison.Ordinal);
            Assert.DoesNotContain("ContextDesktop", File.ReadAllText(sums), StringComparison.Ordinal);

            // AC-3: the five files and the SHA256SUMS in one folder, as a user downloads them.
            string download = Path.Combine(folder, "download");
            Directory.CreateDirectory(download);
            foreach (string name in names)
            {
                File.WriteAllBytes(Path.Combine(download, name), contents[name]);
            }

            File.Copy(sums, Path.Combine(download, "context-1.2.3-SHA256SUMS"));
            Assert.Equal(0, await Sha256Check(download, "context-1.2.3-SHA256SUMS"));

            byte[] changed = (byte[])contents[names[1]].Clone();
            changed[0] ^= 1;
            File.WriteAllBytes(Path.Combine(download, names[1]), changed);
            Assert.NotEqual(0, await Sha256Check(download, "context-1.2.3-SHA256SUMS"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 935 AC-3: a missing input file (no nupkg, or no archive) makes the step fail.
    [Theory]
    [InlineData("no nupkg")]
    [InlineData("no linux-musl-x64")]
    public async Task ChecksumStep_FailsOnAMissingFile(string situation)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            foreach (string rid in LinuxRids)
            {
                if (situation != "no " + rid)
                {
                    File.WriteAllText(Path.Combine(folder, "context-1.2.3-" + rid + ".tar.gz"), rid);
                }
            }

            Directory.CreateDirectory(Path.Combine(folder, "nupkg"));
            if (situation != "no nupkg")
            {
                File.WriteAllText(Path.Combine(folder, "nupkg", "Context.1.2.3.nupkg"), "package");
            }

            ScriptResult result = await RunStep(folder, Scalar(Step(ReadWorkflow(), ChecksumStep)["run"]), "1.2.3");
            Assert.True(result.Code != 0, situation + ": Write checksums exited 0");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // AC-2, AC-5, AC-6: each archive must list exactly context; then the linux-x64 binary checks its version line
    // and runs new, notes and tags on a fresh CONTEXT_HOME in $RUNNER_TEMP, and nothing swallows a failure.
    [Fact]
    public void LinuxSmokeStep_ChecksTheArchives_ThenRunsTheToolOnAFreshDataFolder()
    {
        YamlMapping step = Step(ReadWorkflow(), LinuxSmokeStep);
        Assert.Equal(["name", "run"], Sorted(step.Keys));
        string smoke = Scalar(step["run"]);
        string[] lines = Lines(smoke);

        int loop = Array.IndexOf(lines, "for RID in linux-x64 linux-arm64 linux-musl-x64 linux-musl-arm64; do");
        int list = Array.IndexOf(lines, "ENTRIES=\"$(tar -tzf \"context-$VERSION-$RID.tar.gz\")\"");
        int entries = Array.IndexOf(lines, "if [ \"$ENTRIES\" != \"context\" ]; then");
        int tool = Array.IndexOf(lines, "TOOL=\"$(mktemp -d \"$RUNNER_TEMP/linux-tool.XXXXXX\")\"");
        int extract = Array.IndexOf(lines, "tar -xzf \"context-$VERSION-linux-x64.tar.gz\" -C \"$TOOL\"");
        int version = Array.IndexOf(lines, "ACTUAL=\"$(\"$TOOL/context\" --version)\"");
        int compare = Array.IndexOf(lines, "if [ \"$ACTUAL\" != \"Context $VERSION\" ]; then");
        int home = Array.IndexOf(lines, "CONTEXT_HOME=\"$(mktemp -d \"$RUNNER_TEMP/linux-home.XXXXXX\")\"");
        int export = Array.IndexOf(lines, "export CONTEXT_HOME");
        int write = Array.IndexOf(lines, "\"$TOOL/context\" new Smoke");
        int notes = Array.IndexOf(lines, "NOTES=\"$(\"$TOOL/context\" notes)\"");
        int listed = Array.IndexOf(lines, "if ! grep -Fxq Smoke <<< \"$NOTES\"; then");
        int tags = Array.IndexOf(lines, "\"$TOOL/context\" tags");
        int database = Array.IndexOf(lines, "if [ ! -f \"$CONTEXT_HOME/context.db\" ]; then");
        int[] order = [loop, list, entries, tool, extract, version, compare, home, export, write, notes, listed, tags, database];
        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.Order(), order);

        // Every check ends in exit 1, and nothing may swallow a failure of a tool run.
        Assert.Equal(4, lines.Count(text => text == "exit 1"));
        Assert.DoesNotContain("|| true", smoke, StringComparison.Ordinal);
        Assert.DoesNotContain("set +e", smoke, StringComparison.Ordinal);
        Assert.DoesNotContain("${{", smoke, StringComparison.Ordinal);
        Assert.False(step.ContainsKey("continue-on-error"));
    }

    // AC-5, AC-6: the smoke step run in bash against four stub archives, each holding a stub context.
    [Theory]
    [InlineData("good", 0, "")]
    [InlineData("second entry", 1, "context-1.2.3-linux-musl-x64.tar.gz must hold exactly one entry, context")]
    [InlineData("renamed entry", 1, "context-1.2.3-linux-arm64.tar.gz must hold exactly one entry, context")]
    [InlineData("wrong version", 1, "The Linux context --version printed 'Context 1.2.2', expected 'Context 1.2.3'")]
    [InlineData("new fails", 1, "")]
    [InlineData("note not listed", 1, "The Linux context notes did not list the note Smoke")]
    [InlineData("tags fails", 1, "")]
    [InlineData("no database", 1, "The Linux context tags left no ")]
    public async Task LinuxSmokeStep_RefusesABadArchiveOrTool(string situation, int exit, string error)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            string tool = "#!/bin/sh\n"
                + "echo \"$*\" >> \"$STUB_TOOL_LOG\"\n"
                + "case \"$1\" in\n"
                + "  --version) echo '" + (situation == "wrong version" ? "Context 1.2.2" : "Context 1.2.3") + "' ;;\n"
                + "  new) " + (situation == "new fails" ? "exit 1" : ": > \"$CONTEXT_HOME/$2.md\"") + " ;;\n"
                + "  notes) " + (situation == "note not listed" ? "echo Other" : "printf 'Smoke\\tlocked\\nSmoke\\n'") + " ;;\n"
                + "  tags) " + situation switch
                {
                    "tags fails" => "exit 1",
                    "no database" => ":",
                    _ => ": > \"$CONTEXT_HOME/context.db\"",
                } + " ;;\n"
                + "esac\n";
            foreach (string rid in LinuxRids)
            {
                List<(string Name, string Text)> entries =
                    [(situation == "renamed entry" && rid == "linux-arm64" ? "Context" : "context", tool)];
                if (situation == "second entry" && rid == "linux-musl-x64")
                {
                    entries.Add(("Context.pdb", "pdb"));
                }

                WriteArchive(Path.Combine(folder, "context-1.2.3-" + rid + ".tar.gz"), entries);
            }

            string toolLog = Path.Combine(folder, "tool.log");
            ScriptResult result = await RunStep(
                folder,
                Scalar(Step(ReadWorkflow(), LinuxSmokeStep)["run"]),
                "1.2.3",
                extra: new Dictionary<string, string> { ["STUB_TOOL_LOG"] = toolLog });

            Assert.True(result.Code == exit, situation + ": exit " + result.Code + ": " + result.Err);
            Assert.Contains(error, result.Err, StringComparison.Ordinal);
            string[] runs = File.Exists(toolLog) ? File.ReadAllLines(toolLog) : [];
            string[] expected = situation switch
            {
                "second entry" or "renamed entry" => [],
                "wrong version" => ["--version"],
                "new fails" => ["--version", "new Smoke"],
                "note not listed" => ["--version", "new Smoke", "notes"],
                _ => ["--version", "new Smoke", "notes", "tags"],
            };
            Assert.Equal(expected, runs);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // AC-7: the Linux RIDs of Context.csproj leave dotnet pack alone: it still writes exactly one package,
    // Context.<version>.nupkg, with the portable implementation in it and no RID-specific tool package.
    [Fact]
    public async Task Pack_WritesOnePortableToolPackage()
    {
#if DEBUG
        const string Configuration = "Debug";
#else
        const string Configuration = "Release";
#endif
        string folder = NewTempFolder();
        try
        {
            ProcessStartInfo startInfo = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = RepoRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (string argument in new[]
            {
                "pack", Path.Combine("src", "Context", "Context.csproj"), "-c", Configuration, "--no-build", "--no-restore",
                "-p:Version=1.2.3", "-o", folder, "-nologo", "-nodeReuse:false",
            })
            {
                startInfo.ArgumentList.Add(argument);
            }

            using Process process = Process.Start(startInfo)!;
            Task<string> error = process.StandardError.ReadToEndAsync();
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            using CancellationTokenSource timeout = new CancellationTokenSource(PackWaitMs);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                Assert.Fail("dotnet pack did not exit within " + PackWaitMs + " ms");
            }

            string log = await output + await error;
            Assert.True(process.ExitCode == 0, "dotnet pack exit " + process.ExitCode + ": " + log);
            Assert.Equal(["Context.1.2.3.nupkg"], Directory.GetFiles(folder).Select(Path.GetFileName));
            using ZipArchive package = ZipFile.OpenRead(Path.Combine(folder, "Context.1.2.3.nupkg"));
            List<string> entries = [.. package.Entries.Select(entry => entry.FullName)];
            Assert.Contains("tools/net10.0/any/Context.dll", entries);
            Assert.Contains("tools/net10.0/any/DotnetToolSettings.xml", entries);
            // A RID-specific tool package would put its implementation under tools/net10.0/<rid>/; the portable one
            // has only tools/net10.0/any/ (with every SQLite native library under any/runtimes/).
            Assert.All(
                entries.Where(entry => entry.StartsWith("tools/", StringComparison.Ordinal)),
                entry => Assert.StartsWith("tools/net10.0/any/", entry, StringComparison.Ordinal));
            Assert.Contains("tools/net10.0/any/runtimes/linux-x64/native/libe_sqlite3.so", entries);
            Assert.Contains("tools/net10.0/any/runtimes/osx-arm64/native/libe_sqlite3.dylib", entries);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Runs <c>sha256sum -c &lt;sums&gt;</c> in <paramref name="folder"/> and returns its exit code.</summary>
    private static async Task<int> Sha256Check(string folder, string sums)
    {
        ProcessStartInfo startInfo = new ProcessStartInfo("sha256sum")
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(sums);
        using Process process = Process.Start(startInfo)!;
        Task<string> error = process.StandardError.ReadToEndAsync();
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        using CancellationTokenSource timeout = new CancellationTokenSource(ChecksumWaitMs);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("sha256sum -c did not exit within " + ChecksumWaitMs + " ms");
        }

        await output;
        await error;
        return process.ExitCode;
    }

    /// <summary>Writes a .tar.gz with the given executable entries, as <c>tar -czf</c> would.</summary>
    private static void WriteArchive(string path, IEnumerable<(string Name, string Text)> entries)
    {
        using FileStream file = File.Create(path);
        using GZipStream gzip = new GZipStream(file, CompressionLevel.Fastest);
        using TarWriter writer = new TarWriter(gzip, TarEntryFormat.Pax);
        foreach ((string name, string text) in entries)
        {
            PaxTarEntry entry = new PaxTarEntry(TarEntryType.RegularFile, name)
            {
                Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)),
            };
            writer.WriteEntry(entry);
        }
    }
}
