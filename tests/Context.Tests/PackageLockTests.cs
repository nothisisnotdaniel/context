using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Context.Tests;

/// <summary>
/// Checks the locked package restore: <c>Directory.Build.props</c>, the committed <c>packages.lock.json</c> next to
/// every project (read as JSON against the csproj read as XML), the runtime identifiers that <c>release.yml</c>
/// publishes, and that neither workflow switches locked mode off.
/// </summary>
public sealed partial class PackageLockTests : IDisposable
{
    private const string Tfm = "net10.0";

    // GHSA-rqwp-67g9-2w53 (NU1903): Microsoft.Extensions.Validation below 10.0.16 is vulnerable (job 591).
    private const string ValidationPackage = "Microsoft.Extensions.Validation";

    private static readonly Version ValidationPatched = new(10, 0, 16);

    private readonly string temp = Path.Combine(Path.GetTempPath(), "context-locks-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(temp))
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    public static TheoryData<string> Projects() => [.. ProjectFiles()];

    // AC-1
    [Fact]
    public void DirectoryBuildProps_UsesLockFiles_AndLocksOnCi()
    {
        XDocument props = XDocument.Load(Path.Combine(RepoRoot(), "Directory.Build.props"));

        XElement[] withLockFile = [.. props.Descendants("RestorePackagesWithLockFile")];
        XElement withLockFileElement = Assert.Single(withLockFile);
        Assert.Equal("true", withLockFileElement.Value.Trim());
        Assert.Null(withLockFileElement.Attribute("Condition"));
        Assert.Null(withLockFileElement.Parent!.Attribute("Condition"));

        XElement[] lockedMode = [.. props.Descendants("RestoreLockedMode")];
        XElement lockedModeElement = Assert.Single(lockedMode);
        Assert.Equal("true", lockedModeElement.Value.Trim());
        Assert.Equal("'$(CI)' == 'true'", lockedModeElement.Attribute("Condition")?.Value);
        Assert.Null(lockedModeElement.Parent!.Attribute("Condition"));
    }

    // AC-2
    [Fact]
    public void EveryProject_IsFound()
    {
        string[] names = [.. ProjectFiles().Select(Path.GetFileName).Order(StringComparer.Ordinal)!];

        Assert.Equal(
            ["Context.Core.csproj", "Context.Desktop.Tests.csproj", "Context.Desktop.csproj", "Context.Tests.csproj", "Context.csproj"],
            names);
    }

    // AC-2
    [Theory]
    [MemberData(nameof(Projects))]
    public void EveryProject_HasALockFile_WithNet10Dependencies(string project)
    {
        string lockPath = LockPath(project);
        Assert.True(File.Exists(lockPath), "missing " + lockPath);

        using JsonDocument lockFile = JsonDocument.Parse(File.ReadAllText(lockPath));
        int version = lockFile.RootElement.GetProperty("version").GetInt32();
        Assert.True(version is 1 or 2, "lock file version " + version);
        Assert.Equal(JsonValueKind.Object, lockFile.RootElement.GetProperty("dependencies").GetProperty(Tfm).ValueKind);
    }

    // AC-3
    [Theory]
    [MemberData(nameof(Projects))]
    public void EveryPackageReference_IsADirectLockEntry_AndNothingElseIs(string project)
    {
        Dictionary<string, string> references = XDocument.Load(project).Descendants("PackageReference")
            .ToDictionary(element => element.Attribute("Include")!.Value, element => element.Attribute("Version")!.Value);

        using JsonDocument lockFile = JsonDocument.Parse(File.ReadAllText(LockPath(project)));
        JsonElement net10 = lockFile.RootElement.GetProperty("dependencies").GetProperty(Tfm);

        foreach ((string name, string version) in references)
        {
            Assert.True(net10.TryGetProperty(name, out JsonElement entry), name + " missing in " + LockPath(project));
            Assert.Equal("Direct", entry.GetProperty("type").GetString());
            Assert.Equal("[" + version + ", )", entry.GetProperty("requested").GetString());
            Assert.Equal(version, entry.GetProperty("resolved").GetString());
        }

        string[] direct = [.. net10.EnumerateObject()
            .Where(entry => entry.Value.GetProperty("type").GetString() == "Direct")
            .Select(entry => entry.Name)
            .Order(StringComparer.Ordinal)];
        Assert.Equal([.. references.Keys.Order(StringComparer.Ordinal)], direct);
    }

    // AC-4
    [Theory]
    [MemberData(nameof(Projects))]
    public void EveryPackageEntry_HasAContentHash(string project)
    {
        using JsonDocument lockFile = JsonDocument.Parse(File.ReadAllText(LockPath(project)));

        int packages = 0;
        foreach (JsonProperty target in lockFile.RootElement.GetProperty("dependencies").EnumerateObject())
        {
            foreach (JsonProperty entry in target.Value.EnumerateObject())
            {
                string? type = entry.Value.GetProperty("type").GetString();
                if (type is "Direct" or "Transitive")
                {
                    packages++;
                    Assert.True(
                        entry.Value.TryGetProperty("contentHash", out JsonElement hash) && !string.IsNullOrEmpty(hash.GetString()),
                        target.Name + "/" + entry.Name + " has no contentHash in " + LockPath(project));
                }
            }
        }

        // Every app lock file has package entries (Context.csproj's own MCP SDK, the desktop's WebView packages).
        Assert.True(packages > 0, "no package entries in " + LockPath(project));
    }

    // AC-5
    [Fact]
    public void ReleaseYml_PublishesTheExpectedRids()
    {
        Assert.Equal(["osx-arm64", "osx-x64", "win-x64"], PublishedRids());
    }

    // AC-5
    [Theory]
    [InlineData("src/Context.Core/Context.Core.csproj")]
    [InlineData("src/Context.Desktop/Context.Desktop.csproj")]
    public void PublishedProjects_DeclareTheReleaseRids_AndLockThem(string relativePath)
    {
        string project = Path.Combine(RepoRoot(), relativePath);
        string[] published = PublishedRids();

        XElement element = Assert.Single(XDocument.Load(project).Descendants("RuntimeIdentifiers"));
        string[] declared = [.. element.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Order(StringComparer.Ordinal)];
        Assert.Equal(published, declared);

        using JsonDocument lockFile = JsonDocument.Parse(File.ReadAllText(LockPath(project)));
        JsonElement dependencies = lockFile.RootElement.GetProperty("dependencies");
        foreach (string rid in published)
        {
            Assert.True(dependencies.TryGetProperty(Tfm + "/" + rid, out _), Tfm + "/" + rid + " missing in " + LockPath(project));
        }
    }

    // AC-6
    [Theory]
    [InlineData("ci.yml")]
    [InlineData("release.yml")]
    public void Workflow_DoesNotBypassLockedMode(string file)
    {
        string text = Workflow(file);

        foreach (string forbidden in (string[])["--force-evaluate", "RestoreLockedMode", "RestorePackagesWithLockFile", "--no-dependencies", "NuGetLockFilePath", "p:CI", "CI="])
        {
            Assert.DoesNotContain(forbidden, text, StringComparison.Ordinal);
        }

        Assert.DoesNotMatch(CiEnvKey(), text);
    }

    // AC-7
    [Theory]
    [MemberData(nameof(Projects))]
    public void LockFile_IsNotGitIgnored(string project)
    {
        string relative = Path.GetRelativePath(RepoRoot(), LockPath(project));
        ProcessStartInfo startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = RepoRoot(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("check-ignore");
        startInfo.ArgumentList.Add("-q");
        startInfo.ArgumentList.Add(relative);

        using Process process = Process.Start(startInfo)!;
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();

        // Exit 1 means "not ignored"; 0 would mean ignored, 128 an error.
        Assert.True(process.ExitCode == 1, "git check-ignore " + relative + " exit " + process.ExitCode + ": " + error);
    }

    // Job 591, AC-4
    [Fact]
    public void EveryLockFile_ResolvesThePatchedValidationPackage()
    {
        string[] problems = [.. ProjectFiles().SelectMany(project => ValidationBelowPatched(LockPath(project)))];

        Assert.Empty(problems);
    }

    // Job 591, AC-4
    [Fact]
    public void ValidationCheck_FailsOnAnUnpatchedLockFile()
    {
        Directory.CreateDirectory(temp);
        string lockPath = Path.Combine(temp, "packages.lock.json");
        File.WriteAllText(
            lockPath,
            """
            {
              "version": 1,
              "dependencies": {
                "net10.0": {
                  "Microsoft.Extensions.Validation": {
                    "type": "Transitive",
                    "resolved": "10.0.13",
                    "contentHash": "AA=="
                  }
                }
              }
            }
            """);

        string problem = Assert.Single(ValidationBelowPatched(lockPath));
        Assert.Contains(ValidationPackage, problem, StringComparison.Ordinal);
        Assert.Contains("10.0.13", problem, StringComparison.Ordinal);
    }

    // Job 591, AC-5
    [Fact]
    public void NoProjectFile_TurnsTheAuditOffOrSuppressesNu1903()
    {
        // Directory.Build.targets and Directory.Packages.props don't exist today; they are checked once they do.
        string[] files = [
            .. ((string[])["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"])
                .Select(name => Path.Combine(RepoRoot(), name))
                .Where(File.Exists),
            .. ProjectFiles(),
        ];

        string[] problems = [.. files.SelectMany(AuditBypasses)];

        Assert.Empty(problems);
    }

    // Job 591, AC-5
    [Theory]
    [InlineData("<PropertyGroup><NuGetAudit>false</NuGetAudit></PropertyGroup>", "NuGetAudit false")]
    [InlineData("<PropertyGroup><NuGetAudit> FALSE </NuGetAudit></PropertyGroup>", "NuGetAudit false")]
    [InlineData("<PropertyGroup><NuGetAuditLevel>critical</NuGetAuditLevel></PropertyGroup>", "NuGetAuditLevel")]
    [InlineData("<PropertyGroup><NuGetAuditMode>direct</NuGetAuditMode></PropertyGroup>", "NuGetAuditMode")]
    [InlineData("<ItemGroup><NuGetAuditSuppress Include=\"https://github.com/advisories/GHSA-rqwp-67g9-2w53\" /></ItemGroup>", "NuGetAuditSuppress")]
    [InlineData("<PropertyGroup><NoWarn>$(NoWarn);NU1903</NoWarn></PropertyGroup>", "NU1903 in NoWarn")]
    [InlineData("<PropertyGroup><WarningsNotAsErrors>nu1903</WarningsNotAsErrors></PropertyGroup>", "NU1903 in WarningsNotAsErrors")]
    [InlineData("<PropertyGroup><MSBuildWarningsAsMessages>NU1903</MSBuildWarningsAsMessages></PropertyGroup>", "NU1903 in MSBuildWarningsAsMessages")]
    [InlineData("<ItemGroup><PackageReference Include=\"bunit\" Version=\"2.13.3\" NoWarn=\"NU1903\" /></ItemGroup>", "NU1903 in NoWarn")]
    [InlineData("<ItemGroup><PackageReference Include=\"bunit\" Version=\"2.13.3\"><NoWarn>NU1903</NoWarn></PackageReference></ItemGroup>", "NU1903 in NoWarn")]
    public void AuditCheck_FailsOnEveryBypass(string inserted, string form)
    {
        Directory.CreateDirectory(temp);
        string original = File.ReadAllText(Path.Combine(RepoRoot(), "Directory.Build.props"));
        int end = original.LastIndexOf("</Project>", StringComparison.Ordinal);
        Assert.True(end >= 0, "Directory.Build.props has no </Project>");
        string path = Path.Combine(temp, "Directory.Build.props");
        File.WriteAllText(path, original[..end] + inserted + "\n" + original[end..]);

        string problem = Assert.Single(AuditBypasses(path));
        Assert.Contains(path, problem, StringComparison.Ordinal);
        Assert.Contains(form, problem, StringComparison.Ordinal);
    }

    /// <summary>
    /// One message per <c>Microsoft.Extensions.Validation</c> entry (any target) in the lock file that resolves below
    /// the patched 10.0.16, naming the file, the target and the version.
    /// </summary>
    private static IEnumerable<string> ValidationBelowPatched(string lockPath)
    {
        using JsonDocument lockFile = JsonDocument.Parse(File.ReadAllText(lockPath));
        List<string> problems = [];
        foreach (JsonProperty target in lockFile.RootElement.GetProperty("dependencies").EnumerateObject())
        {
            foreach (JsonProperty entry in target.Value.EnumerateObject())
            {
                if (!string.Equals(entry.Name, ValidationPackage, StringComparison.OrdinalIgnoreCase)
                    || !entry.Value.TryGetProperty("resolved", out JsonElement resolvedElement))
                {
                    continue;
                }

                string resolved = resolvedElement.GetString() ?? "";
                string release = resolved.Split('-', '+')[0];
                if (!Version.TryParse(release, out Version? version) || version < ValidationPatched)
                {
                    problems.Add(lockPath + ": " + target.Name + "/" + entry.Name + " resolves " + resolved
                        + ", below the patched " + ValidationPatched);
                }
            }
        }

        return problems;
    }

    /// <summary>
    /// One message per way the MSBuild file turns NuGetAudit off or down or hides NU1903: <c>NuGetAudit</c> false,
    /// any <c>NuGetAuditLevel</c> or <c>NuGetAuditMode</c>, a <c>NuGetAuditSuppress</c> item, or NU1903 in a
    /// <c>NoWarn</c> (property, element or attribute), <c>WarningsNotAsErrors</c> or <c>MSBuildWarningsAsMessages</c>.
    /// </summary>
    private static IEnumerable<string> AuditBypasses(string path)
    {
        XDocument document = XDocument.Load(path);
        List<string> problems = [];
        foreach (XElement element in document.Descendants())
        {
            string name = element.Name.LocalName;
            if (name == "NuGetAudit" && string.Equals(element.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase))
            {
                problems.Add(path + ": NuGetAudit false");
            }
            else if (name is "NuGetAuditLevel" or "NuGetAuditMode" or "NuGetAuditSuppress")
            {
                problems.Add(path + ": " + name);
            }
            else if (name is "NoWarn" or "WarningsNotAsErrors" or "MSBuildWarningsAsMessages" && NamesNu1903(element.Value))
            {
                problems.Add(path + ": NU1903 in " + name);
            }

            XAttribute? noWarn = element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "NoWarn");
            if (noWarn is not null && NamesNu1903(noWarn.Value))
            {
                problems.Add(path + ": NU1903 in NoWarn");
            }
        }

        return problems;
    }

    private static bool NamesNu1903(string list) =>
        list.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(code => string.Equals(code, "NU1903", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The RIDs of every <c>dotnet publish -r</c> in <c>release.yml</c>, sorted; <c>-r "$RID"</c> takes the list of the
    /// enclosing <c>for RID in ...; do</c> loop (a <c>done</c> line ends it).
    /// </summary>
    private static string[] PublishedRids()
    {
        string[] lines = Workflow("release.yml").Split('\n');
        SortedSet<string> rids = new(StringComparer.Ordinal);
        string[] loop = [];

        foreach (string line in lines)
        {
            Match loopMatch = RidLoop().Match(line);
            if (loopMatch.Success)
            {
                loop = loopMatch.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            }
            else if (LoopEnd().IsMatch(line))
            {
                loop = [];
            }

            if (!line.Contains("dotnet publish", StringComparison.Ordinal))
            {
                continue;
            }

            Match rid = PublishRid().Match(line);
            Assert.True(rid.Success, "dotnet publish without -r: " + line.Trim());
            string value = rid.Groups[1].Value.Trim('"');
            if (value == "$RID")
            {
                Assert.NotEmpty(loop);
                rids.UnionWith(loop);
            }
            else
            {
                rids.Add(value);
            }
        }

        return [.. rids];
    }

    private static IEnumerable<string> ProjectFiles() =>
        ((string[])["src", "tests"])
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(RepoRoot(), folder), "*.csproj", SearchOption.AllDirectories))
            .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj" or "node_modules"))
            .Order(StringComparer.Ordinal);

    private static string LockPath(string project) => Path.Combine(Path.GetDirectoryName(project)!, "packages.lock.json");

    private static string Workflow(string file) =>
        File.ReadAllText(Path.Combine(RepoRoot(), ".github", "workflows", file)).ReplaceLineEndings("\n");

    [GeneratedRegex(@"^\s*for RID in ([^;]+); do")]
    private static partial Regex RidLoop();

    [GeneratedRegex(@"^\s*done\b")]
    private static partial Regex LoopEnd();

    [GeneratedRegex(@"\s-r\s+(""[^""]+""|\S+)")]
    private static partial Regex PublishRid();

    [GeneratedRegex(@"\bCI\s*:")]
    private static partial Regex CiEnvKey();

    private static string RepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Context.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        Assert.Fail("No folder containing Context.slnx found above " + AppContext.BaseDirectory);
        return "";
    }
}
