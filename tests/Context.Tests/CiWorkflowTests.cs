using System.Text.RegularExpressions;

namespace Context.Tests;

/// <summary>Checks <c>.github/workflows/ci.yml</c> as plain text (no YAML package).</summary>
public sealed class CiWorkflowTests
{
    // AC-1 (131: release.yml joined it; these two files are the only workflows)
    [Fact]
    public void CiYml_IsTheOnlyWorkflow()
    {
        string folder = Path.Combine(RepoRoot(), ".github", "workflows");

        string[] files = [.. Directory.GetFileSystemEntries(folder)
            .Select(path => Path.GetFileName(path) ?? "")
            .Order(StringComparer.Ordinal)];

        Assert.Equal(["ci.yml", "release.yml"], files);
    }

    // AC-2 (1060 AC-9: a pull request also runs after an edit, since a release's version is in its title)
    [Fact]
    public void Triggers_ArePushToDevelopAndMain_AndEveryPullRequest()
    {
        string text = Workflow();

        Assert.Contains(
            "\non:\n  push:\n    branches:\n      - \"develop\"\n      - \"main\"\n  pull_request:\n"
            + "    types:\n      - \"opened\"\n      - \"synchronize\"\n      - \"reopened\"\n      - \"edited\"\n"
            + "\npermissions:",
            text);
        Assert.Single(Regex.Matches(text, @"^on:", RegexOptions.Multiline));
        Assert.Single(Regex.Matches(text, @"branches"));
        Assert.DoesNotContain("pull_request_target", text);
        Assert.DoesNotContain("paths", text);
        Assert.DoesNotContain("tags", text);
    }

    // AC-3 (529 AC-6: the build job's steps, after the changes job's two)
    [Fact]
    public void Steps_AreCheckoutSetupRestoreBuildTest_InThatOrder()
    {
        string text = Job(Workflow(), "build");
        string[] steps =
        [
            "uses: actions/checkout@",
            "uses: actions/setup-dotnet@",
            "dotnet-version: \"10.0.x\"",
            "run: dotnet restore --force\n",
            "run: dotnet build --no-restore -warnaserror\n",
            "run: dotnet test --no-build\n",
        ];

        int[] indexes = [.. steps.Select(step => text.IndexOf(step, StringComparison.Ordinal))];

        Assert.All(indexes, index => Assert.True(index >= 0, "A step is missing from the build job."));
        Assert.Equal(indexes.Order(), indexes);
        // Nothing else runs: exactly these two actions and these three commands.
        Assert.Equal(2, Regex.Matches(text, @"^\s*(- )?uses:", RegexOptions.Multiline).Count);
        Assert.Equal(3, Regex.Matches(text, @"^\s*(- )?run:", RegexOptions.Multiline).Count);
        Assert.Equal(
            ["Check out", "Set up .NET", "Restore", "Build", "Test"],
            StepNames(JobMap("build")));
    }

    // 535 AC-6: every restore forces a new restore, so a persistent obj/ can't skip the locked-mode check of
    // packages.lock.json (#180). release.yml has three restore steps since job 1125.
    [Theory]
    [InlineData("ci.yml")]
    [InlineData("release.yml")]
    public void EveryDotnetRestore_IsForced(string file)
    {
        string text = File.ReadAllText(Path.Combine(RepoRoot(), ".github", "workflows", file)).ReplaceLineEndings("\n");

        string[] restores = [.. text.Split('\n').Where(line => line.Contains("dotnet restore", StringComparison.Ordinal))];

        Assert.NotEmpty(restores);
        Assert.All(restores, line => Assert.Matches(@"\bdotnet restore\b.*\s--force(\s|$)", line));
    }

    // 529 AC-6: changes, then build; build waits for changes and runs only when it says tests=true.
    // 1060 AC-9: the third job, changelog, waits for neither.
    [Fact]
    public void Jobs_AreChangesThenBuildThenChangelog_AndBuildRunsOnlyWhenTestsAreNeeded()
    {
        YamlMapping jobs = Map(Map(WorkflowYaml.Parse(Workflow()))["jobs"]);

        Assert.Equal(["changes", "build", "changelog"], jobs.Keys);
        YamlMapping build = Map(jobs["build"]);
        Assert.Equal("changes", Scalar(build["needs"]));
        Assert.Equal("needs.changes.outputs.tests == 'true'", Scalar(build["if"]));
        Assert.False(Map(jobs["changes"]).ContainsKey("needs"));
        Assert.False(Map(jobs["changes"]).ContainsKey("if"));
    }

    // 529 AC-6: the changes job checks out the whole history without credentials and runs only the script.
    [Fact]
    public void ChangesJob_ChecksOutFullHistory_AndRunsTheScript()
    {
        YamlMapping changes = JobMap("changes");

        Assert.Equal("${{ steps.changes.outputs.tests }}", Scalar(Map(changes["outputs"])["tests"]));
        Assert.Equal(["Check out", "Check what changed"], StepNames(changes));
        YamlSequence steps = (YamlSequence)changes["steps"];
        YamlMapping checkout = Map(steps.Items[0]);
        Assert.StartsWith("actions/checkout@", Scalar(checkout["uses"]), StringComparison.Ordinal);
        YamlMapping with = Map(checkout["with"]);
        Assert.Equal("0", Scalar(with["fetch-depth"]));
        Assert.Equal("false", Scalar(with["persist-credentials"]));
        YamlMapping script = Map(steps.Items[1]);
        Assert.Equal("changes", Scalar(script["id"]));
        Assert.Equal("python3 .github/scripts/ci_changes.py", Scalar(script["run"]));
        Assert.Equal(["name", "id", "run"], script.Keys);
        Assert.True(File.Exists(Path.Combine(RepoRoot(), ".github", "scripts", "ci_changes.py")));
    }

    // 1060 AC-9: the changelog job runs only for this repo's develop into main, and the title reaches it only as env.
    [Fact]
    public void ChangelogJob_RunsOnlyForReleasePullRequests_AndGetsTheTitleThroughEnv()
    {
        YamlMapping changelog = JobMap("changelog");

        Assert.Equal(["if", "runs-on", "timeout-minutes", "steps"], changelog.Keys);
        Assert.Equal(
            "github.event_name == 'pull_request' && github.base_ref == 'main' && github.head_ref == 'develop'"
            + " && github.event.pull_request.head.repo.full_name == github.repository",
            Scalar(changelog["if"]));
        Assert.Equal("2", Scalar(changelog["timeout-minutes"]));
        Assert.Equal(["Check out", "Check the changelog"], StepNames(changelog));
        YamlMapping script = Map(((YamlSequence)changelog["steps"]).Items[1]);
        Assert.Equal(["name", "env", "run"], script.Keys);
        YamlMapping env = Map(script["env"]);
        Assert.Equal(["PR_TITLE"], env.Keys);
        Assert.Equal("${{ github.event.pull_request.title }}", Scalar(env["PR_TITLE"]));
        Assert.Equal("python3 .github/scripts/changelog.py check", Scalar(script["run"]));
        Assert.Single(Regex.Matches(Workflow(), @"pull_request\.title"));
        Assert.True(File.Exists(Path.Combine(RepoRoot(), ".github", "scripts", "changelog.py")));
    }

    // AC-4
    [Fact]
    public void Workflow_HasNoNodeSetup_AndNoContinueOnError()
    {
        string text = Workflow();

        Assert.Null(NodeUse(text));
        Assert.DoesNotContain("continue-on-error", text, StringComparison.OrdinalIgnoreCase);
    }

    // 272 AC-1: only the code part of a line counts, and only the whole words node, npm and npx (or setup-node).
    [Theory]
    [InlineData("      # Runs on many nodes.\n", true)]
    [InlineData("      # Node is not needed here.\n", true)]
    [InlineData("      # No npm either.\n", true)]
    [InlineData("        run: dotnet test --filter nodes\n", true)]
    [InlineData("        uses: actions/setup-node@0123456789abcdef0123456789abcdef01234567 # v4\n", false)]
    [InlineData("        run: npm ci\n", false)]
    [InlineData("        run: node x.js\n", false)]
    [InlineData("        run: npx y\n", false)]
    [InlineData("        run: NPM ci # nodes\n", false)]
    public void NodeCheck_LooksOnlyAtCode_AndWholeWords(string line, bool passes)
    {
        string text = Workflow() + line;

        Assert.Equal(passes, NodeUse(text) is null);
    }

    /// <summary>The first line whose code part (the text before the first <c>#</c>) uses Node, else null.</summary>
    internal static string? NodeUse(string text) =>
        text.Split('\n')
            .Select(line => line.Split('#')[0])
            .FirstOrDefault(code =>
                code.Contains("setup-node", StringComparison.OrdinalIgnoreCase)
                || Regex.IsMatch(code, @"\b(node|npm|npx)\b", RegexOptions.IgnoreCase));

    // 1125 AC-18: only the Restore step gets the package credential; no other step of the build job has an env:.
    [Fact]
    public void PackageCredential_ReachesOnlyTheRestoreStep()
    {
        YamlSequence steps = (YamlSequence)JobMap("build")["steps"];

        YamlMapping restore = Assert.Single(steps.Items.Select(Map), step => step.ContainsKey("env"));
        Assert.Equal("Restore", Scalar(restore["name"]));
        YamlMapping env = Map(restore["env"]);
        Assert.Equal(["NuGetPackageSourceCredentials_github"], env.Keys);
        Assert.Equal(
            "Username=github-actions;Password=${{ github.token }}", Scalar(env["NuGetPackageSourceCredentials_github"]));
        Assert.Single(Regex.Matches(Workflow(), @"github\.token|GITHUB_TOKEN"));
        Assert.Single(Regex.Matches(Workflow(), "NuGetPackageSourceCredentials"));
        Assert.False(JobMap("build").ContainsKey("env"));
        Assert.False(Map(WorkflowYaml.Parse(Workflow())).ContainsKey("env"));
    }

    // AC-5 (1125 AC-18: packages: read joined it)
    [Fact]
    public void Permissions_AreReadOnly_AndCheckoutDropsCredentials()
    {
        string text = Workflow();

        // Top level, two entries, and the next line is not indented (so nothing else is granted).
        Assert.Matches(new Regex(@"^permissions:\n  contents: read\n  packages: read\n(?![ \t]+\S)", RegexOptions.Multiline), text);
        Assert.Single(Regex.Matches(text, @"permissions:"));
        // No permission value grants write access (a comment may still use the word).
        Assert.DoesNotMatch(new Regex(@"^[^#\n]*:\s*write\b", RegexOptions.Multiline), text);

        // Every checkout (one per job) drops its credentials.
        foreach (string job in (string[])["changes", "build", "changelog"])
        {
            YamlMapping checkout = Map(((YamlSequence)JobMap(job)["steps"]).Items[0]);
            Assert.StartsWith("actions/checkout@", Scalar(checkout["uses"]), StringComparison.Ordinal);
            Assert.Equal("false", Scalar(Map(checkout["with"])["persist-credentials"]));
        }

        Assert.Equal(3, Regex.Matches(text, @"^\s+persist-credentials: false$", RegexOptions.Multiline).Count);
    }

    // AC-6
    [Fact]
    public void Actions_ArePinnedToFullShas_AndRunValuesAreFixedText()
    {
        string text = Workflow();
        string[] uses = [.. text.Split('\n').Where(line => line.TrimStart().TrimStart('-', ' ').StartsWith("uses:", StringComparison.Ordinal))];
        string[] runs = [.. text.Split('\n').Where(line => line.TrimStart().TrimStart('-', ' ').StartsWith("run:", StringComparison.Ordinal))];

        Assert.NotEmpty(uses);
        Assert.All(uses, line => Assert.Matches(@"uses: [\w.-]+/[\w./-]+@[0-9a-f]{40} # v\d[\w.-]*$", line));
        Assert.DoesNotContain("secrets.", text);
        Assert.NotEmpty(runs);
        // Each run value is one line of fixed text: no expression, and no block scalar that could hide one.
        Assert.All(runs, line => Assert.Matches(@"run: (dotnet [a-z -]+|python3 \.github/scripts/(ci_changes\.py|changelog\.py check))$", line));
        Assert.All(runs, line => Assert.DoesNotContain("${{", line));
    }

    // AC-7 (529 AC-6: each job; 1060: three jobs)
    [Fact]
    public void Jobs_RunOnUbuntu_WithATimeoutWithinTheFactoryWait()
    {
        string text = Workflow();

        MatchCollection timeouts = Regex.Matches(text, @"^    timeout-minutes: (\d+)$", RegexOptions.Multiline);
        Assert.Equal(3, timeouts.Count);
        Assert.All(timeouts, timeout => Assert.InRange(int.Parse(timeout.Groups[1].Value), 1, 8));
        Assert.Equal(3, Regex.Matches(text, @"^    runs-on: ubuntu-latest$", RegexOptions.Multiline).Count);
        Assert.Equal(3, Regex.Matches(text, @"runs-on:").Count);
        foreach (string job in (string[])["changes", "build", "changelog"])
        {
            YamlMapping map = JobMap(job);
            Assert.Equal("ubuntu-latest", Scalar(map["runs-on"]));
            Assert.InRange(int.Parse(Scalar(map["timeout-minutes"])), 1, 8);
        }
    }

    private static YamlMapping Map(YamlNode node) => Assert.IsType<YamlMapping>(node);

    private static string Scalar(YamlNode node) => Assert.IsType<YamlScalar>(node).Value;

    private static YamlMapping JobMap(string name) => Map(Map(Map(WorkflowYaml.Parse(Workflow()))["jobs"])[name]);

    private static string[] StepNames(YamlMapping job) =>
        [.. ((YamlSequence)job["steps"]).Items.Select(step => Scalar(Map(step)["name"]))];

    /// <summary>The text of one job: from its <c>  name:</c> line to the next job or the end.</summary>
    private static string Job(string text, string name)
    {
        int start = text.IndexOf("\n  " + name + ":\n", StringComparison.Ordinal);
        Assert.True(start >= 0, "No job " + name + " in the workflow.");
        Match next = new Regex(@"^  [A-Za-z0-9_-]+:$", RegexOptions.Multiline).Match(text, start + name.Length + 4);
        return next.Success ? text[start..next.Index] : text[start..];
    }

    private static string Workflow() =>
        File.ReadAllText(Path.Combine(RepoRoot(), ".github", "workflows", "ci.yml")).ReplaceLineEndings("\n");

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
