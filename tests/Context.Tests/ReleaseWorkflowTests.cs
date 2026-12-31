using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Xunit.Sdk;

namespace Context.Tests;

/// <summary>
/// Checks the release flow: <c>.github/workflows/release.yml</c> (read only through <see cref="WorkflowYaml"/>), the
/// scripts in <c>.github/scripts/</c> and the Windows pack and upload steps and the publish step (run with
/// <c>bash</c>, no network; the steps against stub <c>vpk</c>, <c>gh</c> and <c>git</c> commands), the tool packaging in <c>Context.csproj</c>, the Velopack
/// version in <c>Context.Desktop.csproj</c> and the release entry in <c>docs/release.md</c>.
/// </summary>
public sealed partial class ReleaseWorkflowTests
{
    private const string SemVerGrep =
        "LC_ALL=C grep -Eq '^(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)(-[0-9A-Za-z-]+(\\.[0-9A-Za-z-]+)*)?$'";

    private const string CheckoutAction = "actions/checkout@11d5960a326750d5838078e36cf38b85af677262";
    private const string SetupDotnetAction = "actions/setup-dotnet@67a3573c9a986a3f9c594539f4ab511d57bb3ce9";
    private const string JobIf =
        "github.event_name == 'push' || (github.event.pull_request.merged == true"
        + " && github.event.pull_request.head.ref == 'develop'"
        + " && github.event.pull_request.head.repo.full_name == github.repository)";

    private const string TestCommand = "dotnet test -c Release --no-restore";

    // 1125 AC-18: the restore steps and their package credential, which no other step gets.
    private const string RestoreStep = "Restore";
    private const string DesktopRestoreCommand = "dotnet restore src/Context.Desktop --force -p:SelfContained=true";
    private const string PackageSecret = "VERDICT_PACKAGES_READ_TOKEN";
    private const string PackageCredential =
        "NuGetPackageSourceCredentials_github=Username=github-actions;Password=${{ secrets." + PackageSecret + " }}";
    private const string MissingPackageSecret =
        "The repository secret " + PackageSecret + " is missing or empty (docs/release.md, Package source)";

    private const string PackCommand = "dotnet pack src/Context -c Release -p:Version=\"$VERSION\"";
    private const string ReleaseCommand =
        "gh release create \"$TAG\" \"nupkg/Context.$VERSION.nupkg\""
        + " \"context-$VERSION-linux-x64.tar.gz\" \"context-$VERSION-linux-arm64.tar.gz\""
        + " \"context-$VERSION-linux-musl-x64.tar.gz\" \"context-$VERSION-linux-musl-arm64.tar.gz\""
        + " \"context-$VERSION-SHA256SUMS\" --title \"Context $VERSION\""
        + " --notes-file \"$RUNNER_TEMP/release-notes.md\" --generate-notes --target \"$TARGET\" --draft $PRERELEASE";

    private const string NotesCommand =
        "sh .github/scripts/release-notes.sh \"$MACOS_SIGNING\" > \"$RUNNER_TEMP/release-notes.md\"";

    private const string SigningVariable = "${{ vars.MACOS_SIGNING }}";
    private const string AdHocStep = "Bundle, ad-hoc sign and zip";
    private const string SigningEnvironment = "macos-signing";
    private const string SigningStep = "Bundle, sign, notarize and zip";

    private static readonly string[] SigningSecrets =
    [
        "MACOS_CERTIFICATE_P12", "MACOS_CERTIFICATE_PASSWORD", "NOTARY_KEY_P8", "NOTARY_KEY_ID", "NOTARY_ISSUER_ID",
    ];

    // 885 AC-4: the five tools of the signed path and the absolute path each one's variable (the name in upper case)
    // defaults to. spctl lives in /usr/sbin on macOS.
    private static readonly (string Tool, string Path)[] MacSigningTools =
    [
        ("codesign", "/usr/bin/codesign"),
        ("security", "/usr/bin/security"),
        ("xcrun", "/usr/bin/xcrun"),
        ("spctl", "/usr/sbin/spctl"),
        ("ditto", "/usr/bin/ditto"),
    ];

    // 521 AC-5: the macOS upload, retried by gh-retry.sh.
    private const string MacUploadCommand = "sh .github/scripts/gh-retry.sh release upload \"$TAG\" --clobber \"$@\"";

    // The two zips, then each architecture's update package and feed (800 AC-3; 1099 AC-4 for a proper release).
    private static readonly string[] MacUploadLines =
    [
        "set -- \"Context-$VERSION-osx-arm64.zip\" \"Context-$VERSION-osx-x64.zip\"",
        "case \"$VERSION\" in",
        "*-*) ID=\"Context\" CHANNEL=\"develop\" ;;",
        "*) ID=\"Context-stable\" CHANNEL=\"stable\" ;;",
        "esac",
        "for RID in osx-arm64 osx-x64; do",
        "set -- \"$@\" \"updates/$RID/$ID-$RID-$VERSION-$CHANNEL-$RID-full.nupkg\" \"updates/$RID/releases.$CHANNEL-$RID.json\"",
        "done",
        MacUploadCommand,
    ];

    // 800: the steps that make the macOS updater's files.
    private const string MacVpkStep = "Install vpk for macOS";
    private const string MacPartsStep = "Get the updater files";
    private const string MacPackStep = "Pack the updates";

    private const string ViewCommand =
        "sh .github/scripts/gh-retry.sh release view \"$TAG\" --json isDraft,targetCommitish,assets"
        + " --jq '.isDraft, .targetCommitish, (.assets[] | select(.state == \"uploaded\") | .name)'";

    // 272 AC-6: the drafts of this exact tag, listed before the create.
    private const string DraftsCommand =
        "gh api \"repos/$GITHUB_REPOSITORY/releases\" --paginate"
        + " --jq '.[] | select(.draft == true and .tag_name == env.TAG) | .id'";

    // 272 AC-9: the tag check, with gh as the only credential helper.
    private const string LsRemoteCommand =
        "GIT_TERMINAL_PROMPT=0 git -c credential.helper= -c 'credential.helper=!gh auth git-credential' ls-remote"
        + " \"https://github.com/$GITHUB_REPOSITORY\" \"refs/tags/$TAG\" \"refs/tags/$TAG^{}\"";

    // The non-comment lines of the create step (135 AC-1, 272 AC-6): list and delete this tag's drafts, then create.
    private static readonly string[] CreateScriptLines =
    [
        "PRERELEASE=\"\"", "case \"$VERSION\" in", "*-*) PRERELEASE=\"--prerelease\" ;;", "esac", NotesCommand,
        "if ! DRAFTS=\"$(" + DraftsCommand + ")\"; then",
        "echo \"Can't list the drafts of $TAG; nothing is created\" >&2", "exit 1", "fi",
        "if [ -n \"$DRAFTS\" ]; then",
        "while IFS= read -r ID; do", "case \"$ID\" in", "'' | *[!0-9]*)",
        "echo \"A listed draft id of $TAG is not a number; nothing is deleted or created\" >&2", "exit 1", ";;", "esac",
        "done <<< \"$DRAFTS\"",
        "while IFS= read -r ID; do",
        "if ! gh api -X DELETE \"repos/$GITHUB_REPOSITORY/releases/$ID\" > /dev/null; then",
        "echo \"Can't delete stale draft $ID of $TAG; nothing is created\" >&2", "exit 1", "fi",
        "echo \"Deleted stale draft $ID of $TAG\"",
        "done <<< \"$DRAFTS\"",
        "fi",
        ReleaseCommand,
    ];

    private const string ReleaseTarget = "0123456789abcdef0123456789abcdef01234567";

    private const string PublishCommand =
        "dotnet publish src/Context.Desktop -c Release --self-contained --no-restore -p:Version=\"$VERSION\"";

    private const string VersionOutput = "${{ needs.release.outputs.version }}";
    private const string TagOutput = "${{ needs.release.outputs.tag }}";
    private const string TargetOutput = "${{ needs.release.outputs.target }}";

    private static readonly string[] StepNames =
    [
        "Check out", "Set up .NET", "Version", RestoreStep, "Test", "Pack", "Smoke check the packed tool",
        LinuxPublishStep, LinuxSmokeStep, ChecksumStep, "Create GitHub release",
    ];

    private static readonly string[] PublishStepNames =
    [
        "Check out", "Check version", "Publish GitHub release", "Prune old prereleases",
    ];

    private static readonly string[] MacStepNames =
    [
        "Check out", "Check version", "Set up .NET", RestoreStep, "Publish", MacVpkStep, MacPartsStep, AdHocStep,
        SigningStep, MacPackStep, "Upload",
    ];

    private static readonly string[] WindowsStepNames =
    [
        "Check out", "Check version", "Set up .NET", "Install vpk", RestoreStep, "Publish", "Pack", "Upload",
    ];

    private static readonly string[] JobNames = ["release", "desktop-macos", "desktop-windows", "publish"];

    private static readonly string RepoRoot = FindRepoRoot();

    // AC-1, AC-2, AC-3: triggers, permissions, the job if:, step names and order, pins, env-only PR fields.
    [Fact]
    public void Workflow_HasExpectedStructure()
    {
        AssertWorkflowStructure(ReadWorkflow());
    }

    // AC-3: the pinned uses: lines name their version in a trailing comment, and are the two of ci.yml.
    [Fact]
    public void Workflow_PinsTheSameActionsAsCi_ToCommitShasWithVersionComments()
    {
        string workflow = ReadWorkflow();
        List<YamlScalar> uses = [.. AllSteps(workflow)
            .Where(step => step.ContainsKey("uses"))
            .Select(step => Assert.IsType<YamlScalar>(step["uses"]))];
        string[] lines = workflow.Split('\n');
        string ci = File.ReadAllText(Path.Combine(RepoRoot, ".github", "workflows", "ci.yml"));

        // The same two actions in each of the first three jobs, only the checkout in publish, and no other.
        Assert.Equal(
            [
                CheckoutAction, SetupDotnetAction, CheckoutAction, SetupDotnetAction, CheckoutAction, SetupDotnetAction,
                CheckoutAction,
            ],
            uses.Select(scalar => scalar.Value));
        Assert.All(uses, scalar => Assert.EndsWith(
            scalar.Value == CheckoutAction ? " # v4.4.0" : " # v4.3.1",
            lines[scalar.Line - 1],
            StringComparison.Ordinal));
        Assert.All(uses, scalar => Assert.Matches("@[0-9a-f]{40}$", scalar.Value));
        Assert.Contains("uses: " + CheckoutAction + " # v4.4.0", ci, StringComparison.Ordinal);
        Assert.Contains("uses: " + SetupDotnetAction + " # v4.3.1", ci, StringComparison.Ordinal);
    }

    // 146 AC-1, AC-2: the exact list of secret-bearing steps, of vars. uses and of GH_TOKEN uses. The five secrets
    // reach only the env: of the signing step (which has no token), the switch only the job-level env: of release
    // and desktop-macos, and github.token the same six steps as before (as GH_TOKEN). Since 1125 the three restore
    // steps have one secret of their own, the read-only package token, and no github.token.
    [Fact]
    public void Workflow_ScopesSecretsToTheSigningAndRestoreSteps_TheSwitchToTwoJobs_AndTheTokenToSixSteps()
    {
        string workflow = ReadWorkflow();
        YamlNode root = WorkflowYaml.Parse(workflow);
        YamlMapping jobs = Map(Map(root)["jobs"]);

        Assert.DoesNotContain("pull_request_target", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("id-token", workflow, StringComparison.Ordinal);

        // Step level: every env: entry that is not a PR field, as job/step: KEY=value.
        List<string> stepEnv = [.. jobs.Keys.SelectMany(job => JobSteps(root, job)
            .Where(step => step.ContainsKey("env"))
            .SelectMany(step => Map(step["env"]).Entries
                .Where(entry => !Scalar(entry.Value).StartsWith("${{ github.event.pull_request.", StringComparison.Ordinal))
                .Select(entry => job + "/" + Scalar(step["name"]) + ": " + entry.Key + "=" + Scalar(entry.Value))))];
        List<string> expected =
        [
            "release/" + RestoreStep + ": " + PackageCredential,
            "release/Create GitHub release: GH_TOKEN=${{ github.token }}",
            "desktop-macos/" + RestoreStep + ": " + PackageCredential,
            .. SigningSecrets.Select(name => "desktop-macos/" + SigningStep + ": " + name + "=${{ secrets." + name + " }}"),
            "desktop-macos/Upload: GH_TOKEN=${{ github.token }}",
            "desktop-windows/" + RestoreStep + ": " + PackageCredential,
            "desktop-windows/Pack: GH_TOKEN=${{ github.token }}",
            "desktop-windows/Upload: GH_TOKEN=${{ github.token }}",
            "publish/Publish GitHub release: GH_TOKEN=${{ github.token }}",
            "publish/Prune old prereleases: GH_TOKEN=${{ github.token }}",
        ];
        Assert.Equal(expected, stepEnv);

        // Job level: the switch in release and desktop-macos, nothing but the release outputs elsewhere.
        List<string> jobEnv = [.. jobs.Keys
            .Where(job => Map(jobs[job]).ContainsKey("env"))
            .SelectMany(job => Map(Map(jobs[job])["env"]).Entries
                .Where(entry => !Scalar(entry.Value).StartsWith("${{ needs.release.outputs.", StringComparison.Ordinal))
                .Select(entry => job + ": " + entry.Key + "=" + Scalar(entry.Value)))];
        Assert.Equal(
            ["release: MACOS_SIGNING=" + SigningVariable, "desktop-macos: MACOS_SIGNING=" + SigningVariable], jobEnv);

        // 885 AC-1: macos-signing is the one environment: in the file, on desktop-macos; desktop-windows has none.
        Assert.Equal(
            ["desktop-macos: " + SigningEnvironment],
            jobs.Keys
                .Where(job => Map(jobs[job]).ContainsKey("environment"))
                .Select(job => job + ": " + Scalar(Map(jobs[job])["environment"])));
        Assert.False(Map(jobs["desktop-windows"]).ContainsKey("environment"));
        Assert.Single(Regex.Matches(workflow, @"^\s*environment:", RegexOptions.Multiline));

        // The file text (comments included) names secrets., vars. and the token nowhere else.
        Assert.Equal(8, Regex.Matches(workflow, @"secrets\.").Count);
        Assert.Equal(2, Regex.Matches(workflow, @"vars\.").Count);
        Assert.Equal(2, Regex.Matches(workflow, Regex.Escape(SigningVariable)).Count);
        Assert.Equal(6, Regex.Matches(workflow, Regex.Escape("${{ github.token }}")).Count);
        Assert.Equal(3, Regex.Matches(workflow, "NuGetPackageSourceCredentials_github:").Count);
        Assert.DoesNotContain("GITHUB_TOKEN", workflow, StringComparison.Ordinal);

        // Every step if: reads the switch from the job's env:, and only the two bundle steps have one.
        List<string> conditions = [.. jobs.Keys.SelectMany(job => JobSteps(root, job)
            .Where(step => step.ContainsKey("if"))
            .Select(step => job + "/" + Scalar(step["name"]) + ": " + Scalar(step["if"])))];
        Assert.Equal(
            [
                "desktop-macos/" + AdHocStep + ": env.MACOS_SIGNING != 'on'",
                "desktop-macos/" + SigningStep + ": env.MACOS_SIGNING == 'on'",
            ],
            conditions);

        // No script reads the switch or a secret any other way, and no script outside the macOS job signs.
        Assert.All(AllRunScripts(workflow), script =>
        {
            Assert.DoesNotContain("vars.", script, StringComparison.Ordinal);
            Assert.DoesNotContain("secrets.", script, StringComparison.Ordinal);
            Assert.DoesNotContain("openssl", script, StringComparison.Ordinal);
            Assert.DoesNotContain(".sig", script, StringComparison.Ordinal);
            Assert.DoesNotContain("set -x", script, StringComparison.Ordinal);
        });
        Assert.All(
            JobRunScripts(workflow, "release")
                .Concat(JobRunScripts(workflow, "desktop-windows"))
                .Concat(JobRunScripts(workflow, "publish")),
            script =>
            {
                Assert.DoesNotContain("codesign", script, StringComparison.Ordinal);
                Assert.DoesNotContain("notarytool", script, StringComparison.Ordinal);
                Assert.DoesNotContain("macos-sign", script, StringComparison.Ordinal);
                Assert.All(SigningSecrets, name => Assert.DoesNotContain(name, script, StringComparison.Ordinal));
            });

        // The only codesign calls in the workflow itself are the ad-hoc path's; the signed path goes through the scripts.
        List<string> codesign = [.. AllRunScripts(workflow)
            .SelectMany(script => script.Split('\n'))
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("codesign ", StringComparison.Ordinal))];
        Assert.Equal(
            [
                "codesign --force --deep -s - \"app/$RID/Context.app\"",
                "codesign --verify --deep --strict \"app/$RID/Context.app\"",
            ],
            codesign);
    }

    // 146 AC-10: the Windows job is byte-for-byte what it was before signing came to the macOS job (272 changed it
    // on purpose: timeout, line-break check, gh-based delta download; 284 added vpk's --icon; 521 the upload's
    // retry through gh-retry.sh; 583 the publish's -f net10.0-windows10.0.19041.0; 1125 the Restore step with
    // its secret check and the publish's --no-restore), and nothing in the workflow signs a Windows build.
    [Fact]
    public void WindowsJob_IsUnchanged_AndNothingSignsForWindows()
    {
        string workflow = ReadWorkflow();
        int start = workflow.IndexOf("  desktop-windows:\n", StringComparison.Ordinal);
        int end = workflow.IndexOf("\n  # Makes the draft public", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "the desktop-windows job is not where it was");
        string job = workflow[start..end];

        Assert.Equal(
            "2A2A57E86537FF710136CFEB73F8ADDC53A2162B98C39FC3D198FC75D6AC678B",
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(job))));
        Assert.All(AllRunScripts(workflow), script =>
        {
            Assert.DoesNotContain("signtool", script, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("--azure", script, StringComparison.Ordinal);
            Assert.DoesNotContain("--sign", script, StringComparison.Ordinal);
        });
    }

    // AC-12: the structure check reads only the parsed model, so reformatting the YAML keeps it passing.
    [Theory]
    [InlineData("develop")]
    [InlineData("'develop'")]
    public void StructureCheck_PassesOnReformattedCopy(string develop)
    {
        string reformatted = ReformattedWorkflow(ReadWorkflow(), develop);

        Assert.NotEqual(ReadWorkflow(), reformatted);
        Assert.Contains("\n            -   " + develop + "\n", reformatted, StringComparison.Ordinal);
        AssertWorkflowStructure(reformatted);
    }

    // AC-12: the structure check fails on a wider token, a tag-pinned action, pull_request_target and an
    // expression inside a run: script. Every copy is still valid YAML, so it is the check that fails.
    [Theory]
    [InlineData("write-all")]
    [InlineData("more permissions")]
    [InlineData("restore with the workflow token")]
    [InlineData("desktop restore with the workflow token")]
    [InlineData("tag-pinned checkout")]
    [InlineData("pull_request_target")]
    [InlineData("extra trigger")]
    [InlineData("expression in run")]
    [InlineData("expression in a run block")]
    [InlineData("tag-pinned checkout in a desktop job")]
    [InlineData("third action in a desktop job")]
    [InlineData("expression in a desktop run")]
    [InlineData("credentials kept in a desktop job")]
    [InlineData("desktop job without needs")]
    [InlineData("desktop job with its own permissions")]
    [InlineData("secret in a desktop job")]
    [InlineData("secret at job level in release")]
    [InlineData("secret in a release step")]
    [InlineData("secret in a desktop-windows step")]
    [InlineData("signing step without if")]
    [InlineData("ad-hoc step without if")]
    [InlineData("if that reads vars")]
    [InlineData("signing step with GH_TOKEN")]
    [InlineData("secret in the upload step")]
    [InlineData("switch in desktop-windows")]
    [InlineData("publish without the macOS job")]
    [InlineData("publish without the Windows job")]
    [InlineData("publish with its own permissions")]
    [InlineData("publish with an if")]
    [InlineData("expression in a publish run")]
    [InlineData("credentials kept in publish")]
    [InlineData("release not created as a draft")]
    [InlineData("second script that publishes")]
    [InlineData("prune before publish")]
    [InlineData("no concurrency")]
    [InlineData("concurrency per ref")]
    [InlineData("concurrency cancels")]
    [InlineData("job-level concurrency instead")]
    [InlineData("release without a timeout")]
    [InlineData("publish without a timeout")]
    [InlineData("desktop job without a timeout")]
    [InlineData("another timeout")]
    public void StructureCheck_FailsOnUnsafeCopy(string change)
    {
        string workflow = ReadWorkflow();
        string copy = change switch
        {
            "write-all" => ReplaceOnce(workflow, "permissions:\n  contents: write\n", "permissions: write-all\n"),
            "more permissions" => ReplaceOnce(
                workflow,
                "permissions:\n  contents: write\n",
                "permissions:\n  contents: write\n  id-token: write\n"),
            // 1125: the restore steps get the read-only package token, never the token that can write.
            "restore with the workflow token" => ReplaceNth(
                workflow, "${{ secrets." + PackageSecret + " }}", "${{ github.token }}", 0),
            "desktop restore with the workflow token" => ReplaceNth(
                workflow, "${{ secrets." + PackageSecret + " }}", "${{ github.token }}", 2),
            "tag-pinned checkout" => ReplaceNth(workflow, CheckoutAction + " # v4.4.0", "actions/checkout@v4", 0),
            "tag-pinned checkout in a desktop job" =>
                ReplaceNth(workflow, CheckoutAction + " # v4.4.0", "actions/checkout@v4", 2),
            "third action in a desktop job" => ReplaceOnce(
                workflow,
                "      - name: Install vpk\n        run: ",
                "      - name: Install vpk\n        uses: actions/cache@0000000000000000000000000000000000000000 # v4.0.0\n"
                    + "      - name: Install vpk again\n        run: "),
            "expression in a desktop run" => ReplaceOnce(
                workflow,
                "gh-retry.sh release upload \"$TAG\" \"$@\" --clobber",
                "gh-retry.sh release upload \"${{ needs.release.outputs.tag }}\" \"$@\" --clobber"),
            "credentials kept in a desktop job" => ReplaceNth(
                workflow, "          persist-credentials: false\n", "          persist-credentials: true\n", 2),
            "desktop job without needs" => ReplaceNth(workflow, "    needs: release\n", string.Empty, 1),
            "desktop job with its own permissions" => ReplaceNth(
                workflow, "    needs: release\n", "    needs: release\n    permissions: write-all\n", 0),
            "secret in a desktop job" => ReplaceNth(
                workflow,
                "      TAG: ${{ needs.release.outputs.tag }}\n",
                "      TAG: ${{ needs.release.outputs.tag }}\n      KEY: ${{ secrets.SIGNING_KEY }}\n",
                0),
            // 146 AC-1, AC-2: a secret only in the signing step's env:, which has its if: and no token; the switch
            // only through the job-level env: of release and desktop-macos.
            "secret at job level in release" => ReplaceNth(
                workflow,
                "      MACOS_SIGNING: " + SigningVariable + "\n",
                "      MACOS_SIGNING: " + SigningVariable + "\n      KEY: ${{ secrets.NOTARY_KEY_P8 }}\n",
                0),
            "secret in a release step" => ReplaceNth(
                workflow,
                "          GH_TOKEN: ${{ github.token }}\n",
                "          GH_TOKEN: ${{ github.token }}\n          KEY: ${{ secrets.NOTARY_KEY_P8 }}\n",
                0),
            "secret in a desktop-windows step" => ReplaceNth(
                workflow,
                "          GH_TOKEN: ${{ github.token }}\n",
                "          GH_TOKEN: ${{ github.token }}\n          KEY: ${{ secrets.NOTARY_KEY_P8 }}\n",
                2),
            "secret in the upload step" => ReplaceNth(
                workflow,
                "          GH_TOKEN: ${{ github.token }}\n",
                "          GH_TOKEN: ${{ github.token }}\n          KEY: ${{ secrets.NOTARY_KEY_P8 }}\n",
                1),
            "signing step without if" => ReplaceOnce(workflow, "        if: env.MACOS_SIGNING == 'on'\n", string.Empty),
            "ad-hoc step without if" => ReplaceOnce(workflow, "        if: env.MACOS_SIGNING != 'on'\n", string.Empty),
            "if that reads vars" => ReplaceOnce(
                workflow, "        if: env.MACOS_SIGNING == 'on'\n", "        if: vars.MACOS_SIGNING == 'on'\n"),
            "signing step with GH_TOKEN" => ReplaceOnce(
                workflow,
                "          NOTARY_ISSUER_ID: ${{ secrets.NOTARY_ISSUER_ID }}\n",
                "          NOTARY_ISSUER_ID: ${{ secrets.NOTARY_ISSUER_ID }}\n          GH_TOKEN: ${{ github.token }}\n"),
            "switch in desktop-windows" => ReplaceNth(
                workflow,
                "      TAG: ${{ needs.release.outputs.tag }}\n",
                "      TAG: ${{ needs.release.outputs.tag }}\n      MACOS_SIGNING: " + SigningVariable + "\n",
                1),
            // 135 AC-9: the publish job must wait for both desktop jobs, keep the workflow's token scope, never run
            // after a failed job, take its values only through env:, keep no credentials, and the release must
            // start as a draft that only the publish step makes public.
            "publish without the macOS job" => ReplaceOnce(workflow, "      - desktop-macos\n", string.Empty),
            "publish without the Windows job" => ReplaceOnce(workflow, "      - desktop-windows\n", string.Empty),
            "publish with its own permissions" => ReplaceOnce(
                workflow, "  publish:\n", "  publish:\n    permissions: write-all\n"),
            "publish with an if" => ReplaceOnce(workflow, "  publish:\n", "  publish:\n    if: always()\n"),
            "expression in a publish run" => ReplaceOnce(
                workflow,
                "gh release edit \"$TAG\" --draft=false $PRE",
                "gh release edit \"${{ needs.release.outputs.tag }}\" --draft=false $PRE"),
            "credentials kept in publish" => ReplaceNth(
                workflow, "          persist-credentials: false\n", "          persist-credentials: true\n", 3),
            "release not created as a draft" => ReplaceOnce(
                workflow, "--target \"$TARGET\" --draft $PRERELEASE", "--target \"$TARGET\" $PRERELEASE"),
            "second script that publishes" => ReplaceOnce(
                workflow,
                "gh-retry.sh release upload \"$TAG\" \"$@\" --clobber",
                "gh-retry.sh release upload \"$TAG\" \"$@\" --clobber\n          gh release edit \"$TAG\" --draft=false"),
            "prune before publish" => ReplaceOnce(
                ReplaceOnce(workflow, "      - name: Publish GitHub release\n", "      - name: Prune old prereleases\n"),
                "      - name: Prune old prereleases\n        continue-on-error: true\n",
                "      - name: Publish GitHub release\n        continue-on-error: true\n"),
            // 272 AC-2, AC-3: one workflow-level group that never cancels, and a timeout on every job.
            "no concurrency" => ReplaceOnce(
                workflow, "concurrency:\n  group: release\n  cancel-in-progress: false\n", string.Empty),
            "concurrency per ref" => ReplaceOnce(
                workflow, "  group: release\n", "  group: release-${{ github.ref }}\n"),
            "concurrency cancels" => ReplaceOnce(
                workflow, "  cancel-in-progress: false\n", "  cancel-in-progress: true\n"),
            "job-level concurrency instead" => ReplaceOnce(
                ReplaceOnce(workflow, "concurrency:\n  group: release\n  cancel-in-progress: false\n", string.Empty),
                "    timeout-minutes: 30\n",
                "    timeout-minutes: 30\n    concurrency: release\n"),
            "release without a timeout" => ReplaceOnce(workflow, "    timeout-minutes: 30\n", string.Empty),
            "publish without a timeout" => ReplaceOnce(workflow, "    timeout-minutes: 15\n", string.Empty),
            "desktop job without a timeout" => ReplaceOnce(workflow, "    timeout-minutes: 45\n", string.Empty),
            "another timeout" => ReplaceOnce(workflow, "    timeout-minutes: 60\n", "    timeout-minutes: 360\n"),
            "pull_request_target" => ReplaceOnce(workflow, "\n  pull_request:\n", "\n  pull_request_target:\n"),
            "extra trigger" => ReplaceOnce(workflow, "\non:\n", "\non:\n  workflow_dispatch:\n"),
            "expression in run" => ReplaceOnce(
                workflow,
                "run: " + TestCommand + "\n",
                "run: " + TestCommand + " ${{ github.ref_name }}\n"),
            _ => ReplaceOnce(
                workflow,
                "          PRERELEASE=\"\"\n",
                "          PRERELEASE=\"\"\n          echo \"${{ github.event.pull_request.title }}\"\n"),
        };

        WorkflowYaml.Parse(copy);
        Assert.ThrowsAny<XunitException>(() => AssertWorkflowStructure(copy));
    }

    // AC-13 (and the spec's "backlog-only pushes"): the header comment says what the workflow does.
    [Fact]
    public void Workflow_HeaderCommentDescribesTheFlow()
    {
        string workflow = ReadWorkflow();
        int name = workflow.IndexOf("\nname: Release\n", StringComparison.Ordinal);
        Assert.True(name >= 0, "workflow has no 'name: Release' line");
        string header = workflow[..name];

        Assert.Contains("backlog.md", header, StringComparison.Ordinal);
        Assert.Contains("backlog/**", header, StringComparison.Ordinal);
        Assert.Contains("makes no prerelease", header, StringComparison.Ordinal);
        Assert.Contains("release vX.Y.Z", header, StringComparison.Ordinal);
        Assert.Contains("X.Y.(Z+1)-develop.<run number>", header, StringComparison.Ordinal);
        Assert.DoesNotContain("Times", workflow, StringComparison.Ordinal);

        // 133 AC-13: what ships, the two channels, the updater and its trust model.
        string flat = Regex.Replace(header.Replace("\n#", " ", StringComparison.Ordinal), @"\s+", " ");
        string[] expected =
        [
            "Context.<version>.nupkg",
            // 838 AC-1: the four Linux archives of the command-line tool.
            "context-<version>-linux-x64.tar.gz",
            "-linux-arm64.tar.gz",
            "-linux-musl-x64.tar.gz",
            "-linux-musl-arm64.tar.gz",
            "self-contained, single-file, untrimmed",
            // 935 AC-8: the checksum file of the Linux archives and the nupkg.
            "context-<version>-SHA256SUMS",
            "Write checksums",
            "sha256sum -c",
            "the four Linux archives",
            "Context-<version>-osx-arm64.zip",
            "Context-<version>-osx-x64.zip",
            "Setup.exe",
            "portable zip",
            "full .nupkg",
            "delta .nupkg",
            "releases.<channel>.json",
            "--channel develop",
            "default channel (win)",
            "looks at start-up for a newer build",
            // 800: the macOS update files, who gets them, and where vpk runs.
            "Context-<rid>-<version>-develop-<rid>-full.nupkg",
            "releases.develop-<rid>.json",
            ".github/scripts/macos-update-pack.sh",
            // 1099 AC-4, AC-6: proper releases have them too, with their own id, channel and feed address.
            "Context-stable-<rid>-<version>-stable-<rid>-full.nupkg",
            "releases.stable-<rid>.json",
            "On macOS develop prereleases and proper releases update themselves",
            "reads its feed and package from releases/latest/download",
            "vpk runs only in steps without a secret or a token",
            // 146 AC-11: the switch, every secret by name, the scripts, the entitlements file and the trust model.
            "the macOS app can be signed and notarized, the Windows build is unsigned, and the updater checks no signature",
            "repository variable MACOS_SIGNING (empty, off or on",
            "MACOS_CERTIFICATE_P12",
            "MACOS_CERTIFICATE_PASSWORD",
            "NOTARY_KEY_P8",
            "NOTARY_KEY_ID",
            "NOTARY_ISSUER_ID",
            ".github/scripts/macos-sign.sh",
            ".github/scripts/macos-notarize.sh",
            ".github/scripts/release-notes.sh",
            ".github/scripts/macos-entitlements.plist",
            ".github/scripts/gh-retry.sh",
            "allow-jit only",
            "It fails closed",
            "nothing falls back to the ad-hoc signature",
            "ad-hoc signature",
            "checks no signature",
            "HTTPS from this repository's releases, which only this workflow writes",
            "github.token is the only credential",
            // 1125 AC-18: the read-only package token of the restore steps.
            "VERDICT_PACKAGES_READ_TOKEN, a repository secret with a token that has only read:packages",
            "A missing or empty secret stops the step with its name",
            "--clobber",
            // 135 AC-11: draft first, published last, and what a failed desktop job leaves behind.
            "Four jobs",
            "The release is a draft until the publish job runs",
            "A failed desktop job leaves an unpublished draft",
            "re-run the failed job",
            "the publish job deletes every -develop prerelease below X.Y.Z",
            "This is what makes immutable releases work",
            // 272 AC-11: the concurrency group, the timeouts, stale-draft deletion, the delta base and the tag check.
            "concurrency group \"release\" (cancel-in-progress: false) covers both triggers",
            // 524 AC-7: no tag trigger.
            "A pushed tag starts no release; proper releases come only from a merged release PR on main",
            "(develop prerelease, release PR)",
            "a newer run cancels an older pending one",
            "re-run it",
            "Each job has a timeout (release 30 minutes, desktop-macos 60, desktop-windows 45, publish 15)",
            "the release job deletes every draft of this run's tag",
            "The Windows delta base is an earlier published release only",
            "gh release list --exclude-drafts",
            "The tag check",
            "gh auth git-credential",
            "A tag pushed between that check and the publish is not caught",
            "holds a line break",
            "only fully uploaded assets",
        ];
        Assert.All(expected, text => Assert.Contains(text, flat, StringComparison.Ordinal));
        // 1099: a proper macOS release updates itself now.
        Assert.DoesNotContain("only develop prereleases update themselves", flat, StringComparison.Ordinal);
        Assert.DoesNotContain("never updates itself", flat.Replace(
            "The portable copy never updates itself", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("there is no desktop build", flat, StringComparison.Ordinal);
        Assert.DoesNotContain("A pushed version tag", flat, StringComparison.Ordinal);
        Assert.DoesNotContain("three triggers", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("release PR, tag)", flat, StringComparison.Ordinal);
        Assert.DoesNotContain("leaves a release with fewer assets", flat, StringComparison.Ordinal);
        Assert.DoesNotContain("Nothing is signed", flat, StringComparison.Ordinal);
        Assert.DoesNotContain("release-notes-header", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("vpk download", workflow, StringComparison.Ordinal);
    }

    // 272 AC-10, 1125 AC-18: restore sees only nuget.org and github, and every package (Velopack and the vpk tool
    // included) maps to nuget.org, except Verdict.DecisionUi, which maps to github alone. No credential is in the file.
    [Fact]
    public void NugetConfig_ClearsSources_AndMapsOnlyDecisionUiToGithub()
    {
        XDocument config = XDocument.Load(Path.Combine(RepoRoot, "nuget.config"));
        XElement root = Assert.IsType<XElement>(config.Root);
        Assert.Equal("configuration", root.Name.LocalName);
        Assert.Equal(["packageSources", "packageSourceMapping"], root.Elements().Select(element => element.Name.LocalName));

        XElement sources = root.Element("packageSources")!;
        Assert.Equal(["clear", "add", "add"], sources.Elements().Select(element => element.Name.LocalName));
        Assert.Equal(
            [
                "key=nuget.org value=https://api.nuget.org/v3/index.json",
                "key=github value=https://nuget.pkg.github.com/nothisisnotdaniel/index.json",
            ],
            sources.Elements("add").Select(add => string.Join(' ', add.Attributes().Select(a => a.Name + "=" + a.Value))));

        XElement mapping = root.Element("packageSourceMapping")!;
        Assert.Equal(
            ["packageSource nuget.org: package *", "packageSource github: package Verdict.DecisionUi"],
            mapping.Elements().Select(source => source.Name.LocalName + " " + (string?)source.Attribute("key") + ": "
                + string.Join(' ', source.Elements().Select(package => package.Name.LocalName + " " + (string?)package.Attribute("pattern")))));
    }

    // AC-2: the version is set first, the tests run on the normal build, then the pack takes the version.
    [Fact]
    public void Workflow_TestsBeforePack_AndPacksWithTheVersion()
    {
        List<string> scripts = RunScripts(ReadWorkflow());
        string all = string.Join("\n", scripts);

        int export = all.IndexOf("echo \"VERSION=$VERSION\" >> \"$GITHUB_ENV\"", StringComparison.Ordinal);
        int test = all.IndexOf(TestCommand, StringComparison.Ordinal);
        int pack = all.IndexOf(PackCommand, StringComparison.Ordinal);
        Assert.True(export >= 0, "VERSION is not written to $GITHUB_ENV");
        Assert.True(test > export, "dotnet test must run after VERSION is set");
        Assert.True(pack > test, "dotnet pack must run after dotnet test");
        Assert.Equal(TestCommand, Scalar(Step(ReadWorkflow(), "Test")["run"]).Trim());
        Assert.Equal(PackCommand, Scalar(Step(ReadWorkflow(), "Pack")["run"]).Trim());
    }

    // AC-3: no run: script interpolates an expression; refs and PR fields arrive as environment variables.
    [Fact]
    public void Workflow_RunScriptsHaveNoExpressionInterpolation()
    {
        List<string> scripts = RunScripts(ReadWorkflow());

        // 838, 935: the Linux publish, its smoke check and Write checksums are the release job's seventh to ninth
        // run: scripts. 1125: Restore is one more in each job that builds.
        Assert.Equal(9, scripts.Count);
        Assert.All(scripts, script => Assert.DoesNotContain("${{", script, StringComparison.Ordinal));

        // 133 AC-1, 135 AC-4: the same for every run: script of the two desktop jobs and of publish.
        List<string> all = AllRunScripts(ReadWorkflow());
        Assert.Equal(9 + 9 + 6 + 3, all.Count);
        Assert.All(all, script => Assert.DoesNotContain("${{", script, StringComparison.Ordinal));
        Assert.All(all, script => Assert.DoesNotContain("eval", script, StringComparison.Ordinal));
    }

    // AC-4, 524 AC-2: pull_request first, then the develop push, then a final else that only refuses; one SemVer
    // check after them.
    [Fact]
    public void VersionStep_HasTwoBranchesThenRefusal_ThenOneSemVerCheck()
    {
        string script = VersionScript();

        int pr = script.IndexOf("if [ \"$GITHUB_EVENT_NAME\" = \"pull_request\" ]; then", StringComparison.Ordinal);
        int prTarget = script.IndexOf("TARGET=\"$MERGE_SHA\"", StringComparison.Ordinal);
        int branch = script.IndexOf("elif [ \"$GITHUB_REF_TYPE\" = \"branch\" ]; then", StringComparison.Ordinal);
        int compute = script.IndexOf(
            "VERSION=\"$(git tag --list 'v*' | sh .github/scripts/develop-version.sh \"$GITHUB_RUN_NUMBER\")\"",
            StringComparison.Ordinal);
        int tag = script.IndexOf("TAG=\"v$VERSION\"", branch, StringComparison.Ordinal);
        int developTarget = script.IndexOf("TARGET=\"$GITHUB_SHA\"", branch, StringComparison.Ordinal);
        int otherwise = LineIndex(script, "else", branch);
        int fi = LineIndex(script, "fi", otherwise);
        int check = script.IndexOf(SemVerGrep, StringComparison.Ordinal);

        Assert.True(pr >= 0, "no GITHUB_EVENT_NAME pull_request test");
        Assert.True(pr < prTarget && prTarget < branch, "the pull_request branch must come first and set TARGET");
        Assert.True(
            branch < compute && compute < tag && tag < developTarget && developTarget < otherwise,
            "the develop branch must compute VERSION, TAG and TARGET");
        Assert.True(otherwise < fi && fi < check, "the SemVer check must come after both branches and the refusal");
        Assert.Single(Regex.Matches(script, @"^\s*elif ", RegexOptions.Multiline));

        // The final else only refuses: one message to stderr, then exit 1, and nothing else.
        string[] refusal = [.. script[script.IndexOf('\n', otherwise)..fi]
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#'))];
        Assert.Equal(
            [
                "echo \"Only a push to develop or a merged release pull request makes a release\" >&2",
                "exit 1",
            ],
            refusal);
    }

    // 524 AC-2, AC-6: no tag branch is left in the Version step or the workflow; the publish job's tag check stays.
    [Fact]
    public void Workflow_HasNoTagTriggerOrTagBranch()
    {
        string workflow = ReadWorkflow();
        string script = VersionScript();

        Assert.DoesNotContain("GITHUB_REF_NAME#v", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("*-develop*)", script, StringComparison.Ordinal);
        Assert.DoesNotContain("TAG=\"$GITHUB_REF_NAME\"", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("\"$GITHUB_SHA\" origin/main", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("\n    tags:", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("\"v*\"\n", workflow, StringComparison.Ordinal);
        Assert.False(Map(Map(Map(WorkflowYaml.Parse(workflow))["on"])["push"]).ContainsKey("tags"));

        // AC-6: the publish job still reads refs/tags/$TAG before it publishes.
        Assert.Contains(LsRemoteCommand, JobScript("publish", "Publish GitHub release"), StringComparison.Ordinal);
    }

    // AC-4: the release PR branch re-checks what the job's if: checked, and the merge commit, before the version.
    [Fact]
    public void VersionStep_PullRequestBranchRechecksPrAndMergeCommit()
    {
        string script = VersionScript();
        int pr = script.IndexOf("if [ \"$GITHUB_EVENT_NAME\" = \"pull_request\" ]; then", StringComparison.Ordinal);
        string[] checks =
        [
            "if [ \"$PR_MERGED\" != \"true\" ]; then",
            "if [ \"$PR_HEAD_REF\" != \"develop\" ]; then",
            "if [ \"$PR_HEAD_REPO\" != \"$GITHUB_REPOSITORY\" ]; then",
            "'' | *[!0-9a-f]*)",
            "if [ \"${#MERGE_SHA}\" -ne 40 ]; then",
            "if [ \"$(git rev-parse HEAD)\" != \"$MERGE_SHA\" ]; then",
            "if ! git merge-base --is-ancestor \"$MERGE_SHA\" origin/main; then",
            "if ! VERSION=\"$(git tag --list 'v*' | sh .github/scripts/release-pr-version.sh \"$PR_TITLE\")\"; then",
        ];
        int at = pr;
        foreach (string check in checks)
        {
            int next = script.IndexOf(check, at, StringComparison.Ordinal);
            Assert.True(next > at, "'" + check + "' missing or out of order");
            int end = script.IndexOf("elif [", next, StringComparison.Ordinal);
            string closer = check.EndsWith(')') ? ";;" : "fi\n";
            string after = script[next..script.IndexOf(closer, next, StringComparison.Ordinal)];

            Assert.True(end > next, "'" + check + "' must be in the pull_request branch");
            Assert.Contains(">&2", after, StringComparison.Ordinal);
            Assert.Contains("exit 1", after, StringComparison.Ordinal);
            at = next;
        }

        int tag = script.IndexOf("TAG=\"v$VERSION\"", at, StringComparison.Ordinal);
        int target = script.IndexOf("TARGET=\"$MERGE_SHA\"", at, StringComparison.Ordinal);
        Assert.True(at < tag && tag < target, "TAG and TARGET must be set after the version");

        string branch = script[pr..script.IndexOf("elif [", pr, StringComparison.Ordinal)];
        Assert.DoesNotContain("eval", branch, StringComparison.Ordinal);
        Assert.DoesNotContain("sh -c", branch, StringComparison.Ordinal);
        Assert.DoesNotContain("github.event", branch, StringComparison.Ordinal);

        string all = string.Join("\n", RunScripts(ReadWorkflow()));
        Assert.True(
            all.IndexOf("release-pr-version.sh", StringComparison.Ordinal)
                < all.IndexOf("dotnet test", StringComparison.Ordinal),
            "the PR checks must run before dotnet test");
    }

    // 524 AC-3: an event that is neither a release PR nor a branch push (a tag push, should one ever reach the step)
    // is refused before anything is written and before git is asked anything.
    [Theory]
    [InlineData("push", "tag", "v1.2.3")]
    [InlineData("push", "tag", "v1.2.3-develop.4")]
    [InlineData("workflow_dispatch", "", "develop")]
    public async Task VersionStep_RefusesEveryOtherEvent(string eventName, string refType, string refName)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            VersionRun run = await RunVersionStep(
                folder,
                new Dictionary<string, string>
                {
                    ["GITHUB_EVENT_NAME"] = eventName,
                    ["GITHUB_REF_TYPE"] = refType,
                    ["GITHUB_REF_NAME"] = refName,
                    ["GITHUB_SHA"] = ReleaseTarget,
                    ["GITHUB_RUN_NUMBER"] = "7",
                },
                head: ReleaseTarget,
                tags: "v1.2.2\n");

            Assert.NotEqual(0, run.Result.Code);
            Assert.Equal(
                "Only a push to develop or a merged release pull request makes a release\n",
                run.Result.Err);
            Assert.Equal(string.Empty, run.Env);
            Assert.Equal(string.Empty, run.Output);
            Assert.Empty(StubLog(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 524 AC-4: a merged release PR and a develop push still write the three values to $GITHUB_ENV and
    // $GITHUB_OUTPUT.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VersionStep_ReleasePrAndDevelopPushWriteVersionTagAndTarget(bool releasePr)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            VersionRun run = await RunVersionStep(
                folder,
                releasePr ? ReleasePrEnvironment("release v1.2.3") : DevelopPushEnvironment("7", ReleaseTarget),
                head: ReleaseTarget,
                tags: "v1.2.2\nv1.2.3-develop.4\n");

            string version = releasePr ? "1.2.3" : "1.2.3-develop.7";
            Assert.True(run.Result.Code == 0, "Version exit " + run.Result.Code + ": " + run.Result.Err);
            Assert.Equal(
                "VERSION=" + version + "\nTAG=v" + version + "\nTARGET=" + ReleaseTarget + "\n",
                run.Env);
            Assert.Equal(
                "version=" + version + "\ntag=v" + version + "\ntarget=" + ReleaseTarget + "\n",
                run.Output);
            Assert.Equal(
                releasePr
                    ? ["git rev-parse HEAD", "git merge-base --is-ancestor " + ReleaseTarget + " origin/main", "git tag --list v*"]
                    : ["git tag --list v*"],
                StubLog(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 524 AC-4: a release PR whose merge commit is not on main, or whose tag already exists, still makes nothing.
    [Theory]
    [InlineData(1, "v1.2.2\n")]
    [InlineData(0, "v1.2.2\nv1.2.3\n")]
    public async Task VersionStep_ReleasePrRefusesOffMainOrExistingTag(int onMainExit, string tags)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            VersionRun run = await RunVersionStep(
                folder, ReleasePrEnvironment("release v1.2.3"), head: ReleaseTarget, tags: tags, onMainExit: onMainExit);

            Assert.NotEqual(0, run.Result.Code);
            Assert.Equal(string.Empty, run.Env);
            Assert.Equal(string.Empty, run.Output);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // AC-4: the version is checked against SemVer under LC_ALL=C where it enters, before it is exported.
    [Fact]
    public void VersionStep_ChecksSemVerBeforeExportingVersionTagAndTarget()
    {
        string script = VersionScript();

        int check = script.IndexOf(SemVerGrep, StringComparison.Ordinal);
        int export = script.IndexOf(">> \"$GITHUB_ENV\"", StringComparison.Ordinal);
        Assert.True(check >= 0, "no SemVer check on the version");
        Assert.True(check < export, "the version must be checked before it is exported");
        Assert.Contains("exit 1", script[check..export], StringComparison.Ordinal);
        Assert.Single(Regex.Matches(script, @"\bgrep\b"));
        Assert.Contains("| " + SemVerGrep + "; then", script, StringComparison.Ordinal);
        Assert.Contains("echo \"VERSION=$VERSION\" >> \"$GITHUB_ENV\"", script[check..], StringComparison.Ordinal);
        Assert.Contains("echo \"TAG=$TAG\" >> \"$GITHUB_ENV\"", script[check..], StringComparison.Ordinal);
        Assert.Contains("echo \"TARGET=$TARGET\" >> \"$GITHUB_ENV\"", script[check..], StringComparison.Ordinal);
        Assert.Equal(3, Regex.Matches(script, Regex.Escape(">> \"$GITHUB_ENV\"")).Count);

        // 133: the same three values become the job outputs the desktop jobs read, also only after the check.
        Assert.Contains("echo \"version=$VERSION\" >> \"$GITHUB_OUTPUT\"", script[check..], StringComparison.Ordinal);
        Assert.Contains("echo \"tag=$TAG\" >> \"$GITHUB_OUTPUT\"", script[check..], StringComparison.Ordinal);
        Assert.Contains("echo \"target=$TARGET\" >> \"$GITHUB_OUTPUT\"", script[check..], StringComparison.Ordinal);
        Assert.Equal(3, Regex.Matches(script, Regex.Escape(">> \"$GITHUB_OUTPUT\"")).Count);
    }

    // 272 AC-4, 524 AC-5: the Version step (release PR and develop branches, stub git) refuses a PR title or a
    // develop commit with a line feed or carriage return and writes nothing to $GITHUB_ENV or $GITHUB_OUTPUT; the
    // line-based SemVer check alone would let 'v1.2.3<LF>X=y' through. A valid title or commit still writes six lines.
    [Theory]
    [InlineData("pr", "release v1.2.3\nX=y")]
    [InlineData("pr", "release v1.2.3\rX=y")]
    [InlineData("pr", "release v1.2.3\n")]
    [InlineData("pr", "release v1.2.3\r")]
    [InlineData("pr", "release v1.2.3")]
    [InlineData("develop", "\nX=y")]
    [InlineData("develop", "\r")]
    [InlineData("develop", "\n")]
    [InlineData("develop", "")]
    public async Task VersionStep_RefusesLineBreaksBeforeAnyWrite(string trigger, string value)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        bool releasePr = trigger == "pr";
        bool valid = !value.Contains('\n', StringComparison.Ordinal) && !value.Contains('\r', StringComparison.Ordinal);
        string folder = NewTempFolder();
        try
        {
            VersionRun run = await RunVersionStep(
                folder,
                releasePr ? ReleasePrEnvironment(value) : DevelopPushEnvironment("7", ReleaseTarget + value),
                head: ReleaseTarget,
                tags: "v1.2.2\n");

            string version = releasePr ? "1.2.3" : "1.2.3-develop.7";
            if (valid)
            {
                Assert.True(run.Result.Code == 0, "Version exit " + run.Result.Code + ": " + run.Result.Err);
                Assert.Equal(
                    "VERSION=" + version + "\nTAG=v" + version + "\nTARGET=" + ReleaseTarget + "\n",
                    run.Env);
                Assert.Equal(
                    "version=" + version + "\ntag=v" + version + "\ntarget=" + ReleaseTarget + "\n",
                    run.Output);
            }
            else
            {
                Assert.NotEqual(0, run.Result.Code);
                Assert.Contains("line break", run.Result.Err, StringComparison.Ordinal);
                Assert.Equal(string.Empty, run.Env);
                Assert.Equal(string.Empty, run.Output);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 524 AC-5: a develop run number with a line feed or carriage return is refused (by develop-version.sh, before
    // the Version step's own line-break check) and nothing is written.
    [Theory]
    [InlineData("7\nX=y")]
    [InlineData("7\r")]
    [InlineData("7\n")]
    public async Task VersionStep_RefusesRunNumberWithLineBreak(string runNumber)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            VersionRun run = await RunVersionStep(
                folder, DevelopPushEnvironment(runNumber, ReleaseTarget), head: ReleaseTarget, tags: "v1.2.2\n");

            Assert.NotEqual(0, run.Result.Code);
            Assert.Contains("is not a positive whole number", run.Result.Err, StringComparison.Ordinal);
            Assert.Equal(string.Empty, run.Env);
            Assert.Equal(string.Empty, run.Output);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 1125 AC-18: the package source entry says which token each workflow uses and how to set both up.
    [Fact]
    public void ReleaseDoc_DescribesThePackageTokens()
    {
        string doc = File.ReadAllText(Path.Combine(RepoRoot, "docs", "release.md")).ReplaceLineEndings("\n");
        int start = doc.IndexOf("\n- **Package source", StringComparison.Ordinal);
        Assert.True(start >= 0, "docs/release.md has no '- **Package source' entry");
        int end = doc.IndexOf("\n- **", start + 1, StringComparison.Ordinal);
        string entry = Regex.Replace(doc[start..end], @"\s+", " ");

        Assert.Contains("In `ci.yml` that is `github.token` with `packages: read`", entry, StringComparison.Ordinal);
        Assert.Contains("`Manage Actions access`, give the Context repository the role Read", entry, StringComparison.Ordinal);
        Assert.Contains(
            "a classic personal access token with only the `read:packages` scope", entry, StringComparison.Ordinal);
        Assert.Contains("store it as the repository secret `" + PackageSecret + "`", entry, StringComparison.Ordinal);
        Assert.Contains("When the token expires", entry, StringComparison.Ordinal);
        Assert.DoesNotContain("can also write", entry, StringComparison.Ordinal);
    }

    // 1125 AC-18: a missing or empty package secret (GitHub passes an empty text) stops each restore step before the
    // restore, with the secret's name; with a token the restore runs. The token is never printed.
    [Theory]
    [InlineData("release", "dotnet restore --force")]
    [InlineData("desktop-macos", DesktopRestoreCommand)]
    [InlineData("desktop-windows", DesktopRestoreCommand)]
    public async Task Restore_StopsWithoutThePackageSecret_AndNeverPrintsIt(string job, string command)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        foreach (string token in new[] { string.Empty, " \n", "secret-token-value" })
        {
            string folder = NewTempFolder();
            try
            {
                string bin = Path.Combine(folder, "bin");
                Directory.CreateDirectory(bin);
                string dotnet = Path.Combine(bin, "dotnet");
                File.WriteAllText(dotnet, "#!/bin/sh\nprintf 'dotnet %s\\n' \"$*\" >> \"$STUB_LOG\"\n");
                File.SetUnixFileMode(
                    dotnet, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                string script = Path.Combine(folder, "step.sh");
                File.WriteAllText(script, JobScript(job, RestoreStep));
                string log = Path.Combine(folder, "stub.log");

                ScriptResult result = await RunBash(
                    folder,
                    ["--noprofile", "--norc", "-eo", "pipefail", script],
                    new Dictionary<string, string>
                    {
                        ["PATH"] = bin + ":" + Environment.GetEnvironmentVariable("PATH"),
                        ["STUB_LOG"] = log,
                        ["NuGetPackageSourceCredentials_github"] = "Username=github-actions;Password=" + token,
                    });

                Assert.Equal(string.Empty, result.Out);
                if (string.IsNullOrWhiteSpace(token))
                {
                    Assert.Equal(1, result.Code);
                    Assert.Equal(MissingPackageSecret + "\n", result.Err);
                    Assert.False(File.Exists(log), "the restore ran without a token");
                }
                else
                {
                    Assert.Equal(0, result.Code);
                    Assert.Equal(string.Empty, result.Err);
                    Assert.Equal(command + "\n", File.ReadAllText(log));
                }
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    // 272 AC-5: each Check version step refuses a version or tag with a line feed or carriage return as its first
    // check (the SemVer check reads only the first line); a valid version still passes.
    [Theory]
    [InlineData("desktop-macos", "1.2.3\nX=y", null)]
    [InlineData("desktop-macos", "1.2.3", "v1.2.3\r")]
    [InlineData("desktop-macos", "1.2.3\r", null)]
    [InlineData("desktop-macos", "1.2.3", null)]
    [InlineData("desktop-windows", "1.2.3\nX=y", null)]
    [InlineData("desktop-windows", "1.2.3", "v1.2.3\nX=y")]
    [InlineData("desktop-windows", "1.2.4-develop.7\r", null)]
    [InlineData("desktop-windows", "1.2.3", null)]
    [InlineData("publish", "1.2.3\nX=y", null)]
    [InlineData("publish", "1.2.3", "v1.2.3\r")]
    [InlineData("publish", "1.2.3\r", null)]
    [InlineData("publish", "1.2.4-develop.7", null)]
    public async Task CheckVersion_RefusesLineBreaksFirst(string job, string version, string? tag)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        bool valid = !version.Contains('\n', StringComparison.Ordinal) && !version.Contains('\r', StringComparison.Ordinal)
            && tag is null;
        Dictionary<string, string> extra = new Dictionary<string, string> { ["MACOS_SIGNING"] = "" };
        if (tag is not null)
        {
            extra["TAG"] = tag;
        }

        string folder = NewTempFolder();
        try
        {
            ScriptResult result = await RunStep(folder, JobScript(job, "Check version"), version, extra: extra);

            if (valid)
            {
                Assert.True(result.Code == 0, "Check exit " + result.Code + ": " + result.Err);
                Assert.Equal(string.Empty, result.Err);
            }
            else
            {
                Assert.NotEqual(0, result.Code);
                Assert.Equal("The version or tag holds a line break\n", result.Err);
            }

            Assert.Empty(StubLog(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // AC-5
    [Theory]
    [InlineData("v0.1.0-beta\n", "12", "0.1.1-develop.12", true)]
    [InlineData("v0.1.0\n", "12", "0.1.1-develop.12", true)]
    [InlineData("v0.1.0-beta\nv0.1.0\nv0.1.1-develop.5\n", "12", "0.1.1-develop.12", true)]
    [InlineData("v0.2.0\nv0.10.0\nv0.9.3\n", "12", "0.10.1-develop.12", true)]
    [InlineData("v1.2\nvx\n", "12", "0.0.1-develop.12", true)]
    [InlineData("v9.9.9-develop.3\n", "7", "0.0.1-develop.7", true)]
    [InlineData("", "12", "0.0.1-develop.12", true)]
    [InlineData("v0.1.0\n", "0", "", false)]
    [InlineData("v0.1.0\n", "012", "", false)]
    [InlineData("v0.1.0\n", "-1", "", false)]
    [InlineData("v0.1.0\n", "abc", "", false)]
    [InlineData("v0.1.0\n", "12;x", "", false)]
    [InlineData("v0.1.0\n", "$(id)", "", false)]
    [InlineData("v0.1.0\n", "", "", false)]
    // A non-ASCII prerelease is ignored even in a UTF-8 locale.
    [InlineData("v0.1.0\nv9.0.0-bétà\n", "12", "0.1.1-develop.12", true, "en_US.UTF-8")]
    // Tags with a MAJOR, MINOR or PATCH of more than 9 digits are ignored.
    [InlineData("v0.1.0\nv1000000000.0.0\n", "12", "0.1.1-develop.12", true)]
    [InlineData("v0.0.9223372036854775807\n", "12", "0.0.1-develop.12", true)]
    [InlineData("v99999999999999999999.0.0\nv0.2.0\n", "12", "0.2.1-develop.12", true)]
    [InlineData("v999999999.999999999.999999999\n", "12", "999999999.999999999.1000000000-develop.12", true)]
    [InlineData("v0.1000000000.0\nv0.0.1000000000\nv0.0.3\n", "12", "0.0.4-develop.12", true, "en_US.UTF-8")]
    public async Task DevelopVersionScript_PrintsNextPatchDevelopVersion(
        string tags, string build, string expected, bool succeeds, string locale = "")
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        ScriptResult result = await RunScript("develop-version.sh", build, tags, locale);

        Assert.Equal(expected, result.Out.Trim());
        if (succeeds)
        {
            Assert.True(result.Code == 0, "develop-version.sh exit " + result.Code + ": " + result.Err);
        }
        else
        {
            Assert.NotEqual(0, result.Code);
            Assert.NotEqual(string.Empty, result.Err);
        }
    }

    // AC-6: only a plain X.Y.Z comes out. (Times' copy of this script also lets a prerelease label through; here
    // the one pattern line is tighter, see docs/release.md.)
    [Theory]
    [InlineData("release v1.2.3", "", "1.2.3", true)]
    [InlineData("release v0.1.0", "", "0.1.0", true)]
    [InlineData("release v1.2.3", "v1.2.30\nv1.2.2\nv1.2.3-develop.4\n", "1.2.3", true)]
    [InlineData("release v1.2.3", "v1.2.30\nv1.2.2", "1.2.3", true)]
    [InlineData("release v1.2.3", "", "1.2.3", true, "en_US.UTF-8")]
    [InlineData("release v1.2.3", "v1.2.2\nv1.2.3\n", "", false)]
    [InlineData("release v1.2.3", "v1.2.2\nv1.2.3", "", false)]
    [InlineData("Release v1.2.3", "", "", false)]
    [InlineData("release 1.2.3", "", "", false)]
    [InlineData(" release v1.2.3", "", "", false)]
    [InlineData("release v1.2.3 ", "", "", false)]
    [InlineData("release  v1.2.3", "", "", false)]
    [InlineData("release v1.2.3 now", "", "", false)]
    [InlineData("release v1.2", "", "", false)]
    [InlineData("release v01.2.3", "", "", false)]
    [InlineData("release v1.2.3.4", "", "", false)]
    [InlineData("release v1.2.3+abc", "", "", false)]
    [InlineData("release v1.2.3-develop.4", "", "", false)]
    [InlineData("release v1.2.3-beta.1", "", "", false)]
    [InlineData("release v1.2.3-rc1", "", "", false)]
    [InlineData("release v1.2.3-", "", "", false)]
    [InlineData("release v1.2.3;x", "", "", false)]
    [InlineData("release v1.2.3; touch MARKER", "", "", false)]
    [InlineData("release v1.2.3\nrelease v1.2.4", "", "", false)]
    [InlineData("release v1.2.3\n", "", "", false)]
    [InlineData("release v1.2.3\r", "", "", false)]
    [InlineData("release v$(touch MARKER)", "", "", false)]
    [InlineData("release v`touch MARKER`", "", "", false)]
    [InlineData("release v1.2.3-béta", "", "", false, "en_US.UTF-8")]
    [InlineData("", "", "", false)]
    public async Task ReleasePrVersionScript_AcceptsOnlyExactReleaseTitleForNewTag(
        string title, string tags, string expected, bool succeeds, string locale = "")
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        ScriptResult result = await RunScript("release-pr-version.sh", title, tags, locale);

        // Nothing in the title was run: the scripts start in a fresh folder, which stays empty.
        Assert.Empty(result.FilesCreated);
        if (succeeds)
        {
            Assert.Equal(expected + "\n", result.Out);
            Assert.True(result.Code == 0, "release-pr-version.sh exit " + result.Code + ": " + result.Err);
        }
        else
        {
            Assert.Equal(string.Empty, result.Out);
            Assert.NotEqual(0, result.Code);
            Assert.NotEqual(string.Empty, result.Err);
        }
    }

    // AC-6: the title is only compared, never evaluated.
    [Fact]
    public void ReleasePrVersionScript_NeverEvaluatesTheTitle()
    {
        string source = ScriptSource("release-pr-version.sh");
        string code = CodeLines(source);

        Assert.StartsWith("#!/bin/sh\n", source, StringComparison.Ordinal);
        Assert.DoesNotContain("eval", code, StringComparison.Ordinal);
        Assert.DoesNotContain("sh -c", code, StringComparison.Ordinal);
        Assert.Contains("title=\"${1-}\"", code, StringComparison.Ordinal);
        Assert.Contains("LC_ALL=C\nexport LC_ALL\n", code, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"[^""{]\$title", code);
        Assert.DoesNotMatch(@"[^""]\$version", code.Replace("v$version", "", StringComparison.Ordinal));
    }

    // AC-7
    [Theory]
    [InlineData(
        "1.2.3",
        "v1.2.3-develop.5\nv1.2.2-develop.1\nv0.9.10-develop.3\nv1.2.4-develop.9\nv1.3.0-develop.2\nv2.0.0-develop.1\n",
        "v1.2.3-develop.5\nv1.2.2-develop.1\nv0.9.10-develop.3",
        true)]
    [InlineData("1.2.3", "v1.2.2-develop.1", "v1.2.2-develop.1", true)]
    [InlineData(
        "1.2.3",
        "v1.2.2\nv1.2.3\nv1.0.0-beta.1\nv1.2.2-develop\nv1.2.2-develop.0\nv1.2.2-develop.01\nv1.2.2-develop.1.x\n"
            + "v01.2.2-develop.1\nx v1.2.2-develop.1\nv1.2.2-develop.1;rm\nv1.2.2-develop.$(touch MARKER)\n"
            + "`touch MARKER`\n\n \n",
        "",
        true)]
    [InlineData("0.10.0", "v0.9.3-develop.1\nv0.10.1-develop.1\n", "v0.9.3-develop.1", true)]
    [InlineData("0.10.0", "v0.9.3-develop.1\nv0.9.3-dévelop.1\n", "v0.9.3-develop.1", true, "en_US.UTF-8")]
    [InlineData("1.2.3", "v1.2.3-develop.5\r\n", "", true)]
    [InlineData("1.2.3", "", "", true)]
    [InlineData("", "v1.2.2-develop.1\n", "", false)]
    [InlineData("1.2", "v1.2.2-develop.1\n", "", false)]
    [InlineData("1.2.3-beta.1", "v1.2.2-develop.1\n", "", false)]
    [InlineData("1.2.3-develop.4", "v1.2.2-develop.1\n", "", false)]
    [InlineData("v1.2.3", "v1.2.2-develop.1\n", "", false)]
    [InlineData("01.2.3", "v1.2.2-develop.1\n", "", false)]
    [InlineData("1.2.3;x", "v1.2.2-develop.1\n", "", false)]
    [InlineData("1.2.3\n", "v1.2.2-develop.1\n", "", false)]
    public async Task OldPrereleasesScript_PrintsOnlyOlderDevelopTags(
        string release, string tags, string expected, bool succeeds, string locale = "")
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        ScriptResult result = await RunScript("old-prereleases.sh", release, tags, locale);

        Assert.Empty(result.FilesCreated);
        Assert.Equal(expected, result.Out.TrimEnd('\n'));
        if (succeeds)
        {
            Assert.True(result.Code == 0, "old-prereleases.sh exit " + result.Code + ": " + result.Err);
        }
        else
        {
            Assert.NotEqual(0, result.Code);
        }
    }

    // AC-7: tag names are only compared, never evaluated.
    [Fact]
    public void OldPrereleasesScript_NeverEvaluatesTags()
    {
        string source = ScriptSource("old-prereleases.sh");
        string code = CodeLines(source);

        Assert.StartsWith("#!/bin/sh\n", source, StringComparison.Ordinal);
        Assert.DoesNotContain("eval", source, StringComparison.Ordinal);
        Assert.DoesNotContain("sh -c", code, StringComparison.Ordinal);
        Assert.Contains("while IFS= read -r tag", code, StringComparison.Ordinal);
        Assert.Contains("LC_ALL=C\nexport LC_ALL\n", code, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"[^""{]\$tag", code);
    }

    // AC-5: the develop script runs in the C locale before its first grep.
    [Fact]
    public void DevelopVersionScript_SetsCLocaleBeforeFirstGrep()
    {
        string code = CodeLines(ScriptSource("develop-version.sh"));

        int locale = code.IndexOf("\nLC_ALL=C\nexport LC_ALL\n", StringComparison.Ordinal);
        int grep = code.IndexOf("grep", StringComparison.Ordinal);
        Assert.True(locale >= 0, "develop-version.sh must set and export LC_ALL=C on lines of their own");
        Assert.True(grep > locale, "LC_ALL=C must be set before the first grep");
    }

    // AC-8: in $RUNNER_TEMP, with a throwaway nuget.config that knows only the local folder.
    [Fact]
    public void SmokeStep_InstallsFromAnIsolatedNugetConfig()
    {
        string[] lines = [.. SmokeScript().Split('\n').Select(line => line.Trim())];

        int cd = Array.IndexOf(lines, "cd \"$RUNNER_TEMP\"");
        int write = Array.IndexOf(lines, "cat > smoke-nuget.config <<XML");
        int end = Array.IndexOf(lines, "XML");
        int install = Array.FindIndex(lines, line => line.StartsWith("dotnet tool install", StringComparison.Ordinal));
        Assert.True(cd >= 0 && cd < write, "the config must be written in $RUNNER_TEMP");
        Assert.True(write < end && end < install, "the config must be written before the install");

        string[] config = lines[(write + 1)..end];
        string[] sources = [.. config.Where(line => line.StartsWith("<add", StringComparison.Ordinal))];
        Assert.Contains("<clear />", config);
        Assert.Equal(["<add key=\"local\" value=\"$REPO/nupkg\" />"], sources);
        Assert.True(Array.IndexOf(config, "<clear />") < Array.IndexOf(config, sources[0]));
        Assert.Equal(
            "dotnet tool install --global --configfile \"$RUNNER_TEMP/smoke-nuget.config\""
                + " --add-source \"$REPO/nupkg\" --version \"$VERSION\" Context",
            lines[install]);
        Assert.Single(lines, line => line.StartsWith("dotnet ", StringComparison.Ordinal));
        Assert.DoesNotContain("nuget.org", string.Join("\n", lines.Where(line => !line.StartsWith('#'))));
    }

    // AC-8: `context --version` must print exactly "Context $VERSION", then `context tags` must exit 0 against
    // a fresh data folder (run: is bash -e, so a failing last command fails the step).
    [Fact]
    public void SmokeStep_ChecksTheVersionLine_ThenRunsTagsOnAFreshDataFolder()
    {
        string smoke = SmokeScript();
        string[] lines = [.. smoke.Split('\n').Select(line => line.Trim())];

        int install = Array.FindIndex(lines, line => line.StartsWith("dotnet tool install", StringComparison.Ordinal));
        int version = Array.IndexOf(lines, "ACTUAL=\"$(context --version)\"");
        int compare = Array.IndexOf(lines, "if [ \"$ACTUAL\" != \"Context $VERSION\" ]; then");
        int exit = Array.IndexOf(lines, "exit 1", Math.Max(compare, 0));
        int fresh = Array.IndexOf(lines, "SMOKE_CONFIG=\"$(mktemp -d \"$RUNNER_TEMP/smoke-config.XXXXXX\")\"");
        int tags = Array.IndexOf(lines, "XDG_CONFIG_HOME=\"$SMOKE_CONFIG\" context tags");
        Assert.True(install >= 0 && install < version, "the tool must be installed before it is run");
        Assert.True(version < compare && compare < exit, "a wrong version line must fail the step");
        Assert.True(exit < fresh && fresh < tags, "context tags must run after the version check, on a fresh folder");
        Assert.Equal("XDG_CONFIG_HOME=\"$SMOKE_CONFIG\" context tags", lines.Last(line => line.Length > 0));
        // Nothing may swallow a failure of the two tool runs.
        Assert.DoesNotContain("|| true", smoke, StringComparison.Ordinal);
        Assert.DoesNotContain("set +e", smoke, StringComparison.Ordinal);
        Assert.False(Step(ReadWorkflow(), "Smoke check the packed tool").ContainsKey("continue-on-error"));

        string all = string.Join("\n", RunScripts(ReadWorkflow()));
        int pack = all.IndexOf("dotnet pack", StringComparison.Ordinal);
        int check = all.IndexOf("context --version", StringComparison.Ordinal);
        int release = all.IndexOf("gh release create", StringComparison.Ordinal);
        Assert.True(pack < check, "the smoke check must run after dotnet pack");
        Assert.True(check < release, "gh release create must run after the smoke check");
    }

    // AC-9: one .nupkg, the title, generated notes, on $TARGET; --prerelease only for a version with '-'.
    // 135 AC-1: as a draft, and it is the last step of the release job (the prune step moved to publish).
    [Fact]
    public void ReleaseStep_CreatesTheReleaseWithTheNupkg_AndMarksPrereleases()
    {
        List<YamlMapping> steps = Steps(ReadWorkflow());
        Assert.Equal("Create GitHub release", Scalar(steps[^1]["name"]));
        Assert.Contains(" --target \"$TARGET\" --draft $PRERELEASE", ReleaseCommand, StringComparison.Ordinal);
        Assert.DoesNotContain(steps, step => Scalar(step["name"]).Contains("Prune", StringComparison.Ordinal));
        Assert.All(RunScripts(ReadWorkflow()), s => Assert.DoesNotContain("old-prereleases", s, StringComparison.Ordinal));

        string release = Assert.Single(
            RunScripts(ReadWorkflow()),
            script => script.Contains("gh release create", StringComparison.Ordinal));
        string[] lines = [.. release.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0)];

        Assert.Equal(CreateScriptLines, lines.Where(line => !line.StartsWith('#')));
        Assert.DoesNotContain("$GITHUB_SHA", release, StringComparison.Ordinal);
    }

    // 272 AC-6: the create step, run with bash against a stub gh: it lists this tag's drafts, checks every id, deletes
    // each and only then creates; a failed list, a non-numeric id (before any delete) or a failed delete stops it
    // before the create.
    [Theory]
    [InlineData("1.2.3", "none")]
    [InlineData("1.2.3", "one")]
    [InlineData("1.2.3", "two")]
    [InlineData("1.2.4-develop.7", "two")]
    [InlineData("1.2.3", "list fails")]
    [InlineData("1.2.3", "delete fails")]
    [InlineData("1.2.3", "not digits")]
    [InlineData("1.2.3", "empty id")]
    public async Task ReleaseStep_DeletesThisTagsStaleDraftsBeforeTheCreate(string version, string situation)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string tag = "v" + version;
        (string drafts, int draftsExit, string deleteFails, string[] deleted, bool creates) = situation switch
        {
            "none" => ("", 0, "", Array.Empty<string>(), true),
            "one" => ("101\n", 0, "", ["101"], true),
            "two" => ("101\n102\n", 0, "", ["101", "102"], true),
            "list fails" => ("101\n", 1, "", [], false),
            "delete fails" => ("101\n102\n103\n", 0, "102\n", ["101", "102"], false),
            "not digits" => ("101\n12;x\n", 0, "", [], false),
            _ => ("101\n\n102\n", 0, "", [], false),
        };

        string folder = NewTempFolder();
        try
        {
            string scripts = Path.Combine(folder, ".github", "scripts");
            Directory.CreateDirectory(scripts);
            File.Copy(
                Path.Combine(RepoRoot, ".github", "scripts", "release-notes.sh"), Path.Combine(scripts, "release-notes.sh"));
            ScriptResult result = await RunStep(
                folder,
                Scalar(Step(ReadWorkflow(), "Create GitHub release")["run"]),
                version,
                drafts: drafts,
                draftsExit: draftsExit,
                deleteFails: deleteFails,
                extra: new Dictionary<string, string> { ["MACOS_SIGNING"] = "" });

            List<string> expected =
            [
                "gh [token] api repos/owner/repo/releases --paginate"
                    + " --jq .[] | select(.draft == true and .tag_name == env.TAG) | .id",
                .. deleted.Select(id => "gh [token] api -X DELETE repos/owner/repo/releases/" + id),
            ];
            if (creates)
            {
                expected.Add(
                    "gh [token] release create " + tag + " nupkg/Context." + version + ".nupkg"
                    + string.Concat(LinuxRids.Select(rid => " context-" + version + "-" + rid + ".tar.gz"))
                    + " context-" + version + "-SHA256SUMS"
                    + " --title Context " + version
                    + " --notes-file " + Path.Combine(folder, "release-notes.md") + " --generate-notes --target "
                    + ReleaseTarget + " --draft" + (version.Contains('-', StringComparison.Ordinal) ? " --prerelease" : ""));
            }

            Assert.Equal(expected, StubLog(folder));
            Assert.Equal(
                deleted.Where(id => creates || id != deleteFails.Trim()).Select(id => "Deleted stale draft " + id + " of " + tag),
                result.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries));
            if (creates)
            {
                Assert.True(result.Code == 0, "Create exit " + result.Code + ": " + result.Err);
            }
            else
            {
                Assert.NotEqual(0, result.Code);
                Assert.DoesNotContain("12;x", result.Err, StringComparison.Ordinal);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // AC-9: the prune step skips prereleases, fails on a failed listing and deletes only filtered tags.
    // 135 AC-7: it is the last step of the publish job, right after the publish step, with the same script.
    [Fact]
    public void PruneStep_SkipsPrereleases_AndDeletesOnlyFilteredTags()
    {
        string script = Assert.Single(
            AllRunScripts(ReadWorkflow()),
            s => s.Contains("old-prereleases.sh", StringComparison.Ordinal));
        List<YamlMapping> publish = JobSteps(WorkflowYaml.Parse(ReadWorkflow()), "publish");
        Assert.Equal("Publish GitHub release", Scalar(publish[^2]["name"]));
        Assert.Equal("Prune old prereleases", Scalar(publish[^1]["name"]));
        Assert.Equal(script, Scalar(publish[^1]["run"]));
        Assert.Equal("true", Scalar(publish[^1]["continue-on-error"]));
        Assert.Equal(
            [
                "case \"$VERSION\" in",
                "*-*)",
                "echo \"Version '$VERSION' is a prerelease; nothing to prune\"",
                "exit 0",
                ";;",
                "esac",
                "set -o pipefail",
                "gh release list --limit 1000 --json tagName,isPrerelease --jq '.[] | select(.isPrerelease) | .tagName' |",
                "sh .github/scripts/old-prereleases.sh \"$VERSION\" |",
                "while IFS= read -r tag; do",
                "echo \"Deleting prerelease $tag\"",
                "gh release delete \"$tag\" --cleanup-tag --yes || echo \"::warning::Could not delete prerelease $tag\"",
                "done",
            ],
            Lines(script).Where(line => !line.StartsWith('#')));

        int skip = script.IndexOf("case \"$VERSION\" in", StringComparison.Ordinal);
        int hyphen = script.IndexOf("*-*)", Math.Max(skip, 0), StringComparison.Ordinal);
        int exit = script.IndexOf("exit 0", Math.Max(hyphen, 0), StringComparison.Ordinal);
        int esac = LineIndex(script, "esac", Math.Max(exit, 0));
        int firstGh = script.IndexOf("gh ", StringComparison.Ordinal);
        int pipefail = script.IndexOf("set -o pipefail", StringComparison.Ordinal);
        int list = script.IndexOf(
            "gh release list --limit 1000 --json tagName,isPrerelease --jq '.[] | select(.isPrerelease) | .tagName' |",
            StringComparison.Ordinal);
        int filter = script.IndexOf("sh .github/scripts/old-prereleases.sh \"$VERSION\" |", StringComparison.Ordinal);
        int loop = script.IndexOf("while IFS= read -r tag; do", StringComparison.Ordinal);
        int delete = script.IndexOf("gh release delete \"$tag\" --cleanup-tag --yes || echo", StringComparison.Ordinal);
        int done = LineIndex(script, "done", Math.Max(delete, 0));

        Assert.True(skip >= 0 && skip < hyphen && hyphen < exit && exit < esac, "exit 0 for a $VERSION with '-'");
        Assert.True(esac < firstGh, "the prerelease skip must come before any gh call");
        Assert.True(pipefail >= 0 && pipefail < list, "set -o pipefail before the gh release list pipe");
        Assert.True(firstGh == list, "the first gh call must be the prerelease listing");
        Assert.True(list < filter && filter < loop && loop < delete && delete < done, "list | filter | delete loop");
        Assert.Single(Regex.Matches(script, @"gh release delete"));
        Assert.Equal(2, Regex.Matches(script, @"\bgh ").Count);
    }

    // AC-11: the csproj packs the console app as the tool `context`, into the repo-root nupkg folder.
    [Fact]
    public void ProjectFile_PacksAsToolNamedContext()
    {
        XElement project = XDocument.Load(Path.Combine(RepoRoot, "src", "Context", "Context.csproj")).Root!;

        Assert.Equal("true", SingleProperty(project, "PackAsTool"));
        Assert.Equal("context", SingleProperty(project, "ToolCommandName"));
        Assert.Equal("Context", SingleProperty(project, "PackageId"));
        Assert.Equal("$(MSBuildThisFileDirectory)../../nupkg", SingleProperty(project, "PackageOutputPath"));
        Assert.Equal("0.1.0", SingleProperty(project, "Version"));
        Assert.Equal(AppVersion.Current, SingleProperty(project, "Version"));
        Assert.NotEqual(string.Empty, SingleProperty(project, "Description").Trim());
        Assert.Equal("LICENSE.md", SingleProperty(project, "PackageLicenseFile"));
        Assert.Empty(project.Descendants("PackageVersion"));

        XElement license = Assert.Single(project.Descendants("None"));
        Assert.Equal("../../LICENSE.md", license.Attribute("Include")?.Value);
        Assert.Equal("true", license.Attribute("Pack")?.Value);
        Assert.Equal(string.Empty, license.Attribute("PackagePath")?.Value);
        Assert.True(File.Exists(Path.Combine(RepoRoot, "LICENSE.md")));

        XElement target = Assert.Single(project.Descendants("Target"));
        Assert.Equal("ValidateVersion", target.Attribute("Name")?.Value);
        Assert.Equal("BeforeBuild", target.Attribute("BeforeTargets")?.Value);
    }

    // AC-11: ValidateVersion (which runs before every build and pack) accepts only SemVer and names the version.
    // "1.2.3%3Bx" is how a ';' reaches the property; unescaped, msbuild refuses the switch itself (next test).
    [Theory]
    [InlineData("1.2.3", true)]
    [InlineData("0.1.0", true)]
    [InlineData("1.2.3-develop.4", true)]
    [InlineData("1.2.3-beta.1", true)]
    [InlineData("v1.2.3", false)]
    [InlineData("1.2", false)]
    [InlineData("1.2.3.4", false)]
    [InlineData("01.2.3", false)]
    [InlineData("1.2.3+build", false)]
    [InlineData("1.2.3%3Bx", false, "1.2.3;x")]
    [InlineData("abc", false)]
    [InlineData("", false)]
    public async Task ProjectFile_ValidateVersion_AcceptsOnlySemVer(string version, bool valid, string? shown = null)
    {
        (int code, string output) = await ValidateVersion(version);

        if (valid)
        {
            Assert.True(code == 0, "ValidateVersion exit " + code + ": " + output);
        }
        else
        {
            Assert.True(code != 0, "ValidateVersion accepted '" + version + "'");
            Assert.Contains(
                "Version '" + (shown ?? version) + "' is not a valid SemVer version",
                output,
                StringComparison.Ordinal);
        }
    }

    // AC-11: passed unescaped, as the workflow would (-p:Version="$VERSION"), a ';' splits the switch and msbuild
    // itself stops with MSB1006 before any target runs, so nothing is built or packed either way.
    [Fact]
    public async Task ProjectFile_VersionWithUnescapedSemicolon_IsRefusedByMsbuild()
    {
        (int code, string output) = await ValidateVersion("1.2.3;x");

        Assert.NotEqual(0, code);
        Assert.Contains("MSB1006", output, StringComparison.Ordinal);
    }

    // AC-11
    [Theory]
    [InlineData("nupkg/x.nupkg")]
    [InlineData("nupkg/")]
    public void NupkgFolder_IsGitIgnored(string path)
    {
        ProcessStartInfo startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = RepoRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("check-ignore");
        startInfo.ArgumentList.Add("-q");
        startInfo.ArgumentList.Add(path);

        using Process process = Process.Start(startInfo)!;
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();

        Assert.True(process.ExitCode == 0, "git check-ignore exit " + process.ExitCode + ": " + error);
    }

    // AC-13: docs/release.md describes the release flow, and no conventions file calls ci.yml the only workflow.
    [Theory]
    [InlineData("- **Release:**")]
    [InlineData(".github/workflows/release.yml")]
    [InlineData("push to `develop`")]
    [InlineData("`release vX.Y.Z`")]
    [InlineData("`X.Y.(Z+1)-develop.<run number>`")]
    [InlineData(".github/scripts/develop-version.sh")]
    [InlineData(".github/scripts/release-pr-version.sh")]
    [InlineData(".github/scripts/old-prereleases.sh")]
    [InlineData(".github/scripts/gh-retry.sh")]
    // 521 AC-7: the 29 November failure, the retry and what to do with the leftover draft.
    [InlineData("Release run 46264808539 (29 November)")]
    [InlineData("a transient GraphQL failure was masked as \"not found\"")]
    [InlineData("re-run the failed jobs of run 46264808539")]
    [InlineData("publishes `v0.2.1-develop.225`")]
    [InlineData("delete that draft by hand in the GitHub UI instead. Nothing deletes it automatically.")]
    [InlineData("merge commit")]
    [InlineData("`backlog.md`")]
    [InlineData("`backlog/**`")]
    [InlineData("`paths-ignore`")]
    [InlineData("`Prune old prereleases`")]
    [InlineData("`Context.<version>.nupkg`")]
    [InlineData("the macOS app can be signed and notarized, the Windows build is unsigned, and the updater checks no signature")]
    [InlineData("repository variable `MACOS_SIGNING`")]
    [InlineData("`env.MACOS_SIGNING`")]
    [InlineData("`MACOS_CERTIFICATE_P12`")]
    [InlineData("`MACOS_CERTIFICATE_PASSWORD`")]
    [InlineData("`NOTARY_KEY_P8`")]
    [InlineData("`NOTARY_KEY_ID`")]
    [InlineData("`NOTARY_ISSUER_ID`")]
    [InlineData(".github/scripts/macos-sign.sh <Context.app> <identity> <entitlements>")]
    [InlineData(".github/scripts/macos-notarize.sh <Context.app> <zip> <key.p8> <key-id> <issuer-id>")]
    [InlineData(".github/scripts/macos-entitlements.plist")]
    [InlineData("`com.apple.security.cs.allow-jit`")]
    [InlineData("`Bundle, sign, notarize and zip`")]
    [InlineData("fails closed")]
    [InlineData("`desktop-macos` (`macos-latest`)")]
    [InlineData("`desktop-windows` (`windows-latest`, `shell: bash`)")]
    [InlineData("`needs: release`")]
    [InlineData("`Context-<version>-osx-arm64.zip` and `Context-<version>-osx-x64.zip`")]
    [InlineData(".github/scripts/macos-app.sh <publish-dir> <version> <out-dir>")]
    [InlineData("`codesign -s -`")]
    [InlineData("`Setup.exe`, the portable zip, this version's full `.nupkg`, a delta `.nupkg`")]
    [InlineData("`releases.<channel>.json`")]
    [InlineData("never a package of an older version")]
    [InlineData("`--channel develop`")]
    [InlineData("default channel (`win`)")]
    [InlineData("updates itself at start-up")]
    [InlineData("**Trust model:**")]
    [InlineData("no signature check in the updater")]
    [InlineData("the Windows build is unsigned")]
    [InlineData("HTTPS download from this repository's GitHub releases, which only the release workflow writes")]
    [InlineData("No token is embedded")]
    [InlineData("`github.token` is the only credential of every other step")]
    // 1125 AC-18: the package credential.
    [InlineData("the restore steps get only `VERDICT_PACKAGES_READ_TOKEN`, as `NuGetPackageSourceCredentials_github`")]
    [InlineData(".github/scripts/release-notes.sh <macos>")]
    [InlineData("--clobber`, so re-running a failed desktop job works")]
    [InlineData("commit SHAs")]
    [InlineData("tests/Context.Tests/WorkflowYaml.cs")]
    [InlineData("context --version")]
    [InlineData("Four jobs: `release` (`ubuntu-latest`)")]
    [InlineData("`publish` (`ubuntu-latest`, `needs` all three)")]
    [InlineData("created with `--draft`")]
    [InlineData("The release is a draft until `publish` runs")]
    [InlineData("A failed desktop job leaves an unpublished draft")]
    [InlineData("re-run the failed job")]
    [InlineData("`gh release edit \"$TAG\" --draft=false`")]
    [InlineData("runs in `publish`")]
    [InlineData("This is what makes immutable releases work")]
    // 272 AC-11: the concurrency group, the timeouts, stale-draft deletion, the published-only delta base, the tag
    // check and the cancelled pending run.
    [InlineData("concurrency` group `release` (`cancel-in-progress: false`) covers both triggers")]
    // 524 AC-7: two triggers; a pushed tag starts nothing.
    [InlineData("has two triggers: a push to `develop` and a merged `develop` -> `main` pull request")]
    [InlineData("A pushed tag starts no release")]
    [InlineData("a newer push cancels an older pending run")]
    [InlineData("re-run the cancelled run")]
    [InlineData("`timeout-minutes` (`release` 30, `desktop-macos` 60, `desktop-windows` 45, `publish` 15)")]
    [InlineData("stale-draft deletion")]
    [InlineData("Deleted stale draft <id> of <tag>")]
    [InlineData("Re-running the whole workflow works")]
    [InlineData("The delta base is published-only")]
    [InlineData("--exclude-drafts")]
    [InlineData("the tag check")]
    [InlineData("A tag pushed between that check and the publish is not caught")]
    [InlineData("`state` is `uploaded`")]
    [InlineData("line feed or carriage return")]
    [InlineData("`nuget.config`")]
    // 838 AC-1, AC-5, AC-6: the Linux archives, their publish and their smoke check.
    [InlineData("on every release, four things")]
    [InlineData("`context-<version>-linux-x64.tar.gz`")]
    [InlineData("`-linux-arm64`")]
    [InlineData("`-linux-musl-x64`")]
    [InlineData("`-linux-musl-arm64`")]
    [InlineData("`Publish Linux tools`")]
    [InlineData("`Smoke check the Linux tool`")]
    [InlineData("the four Linux archives")]
    // 935 AC-8: the checksum file and its step.
    [InlineData("`context-<version>-SHA256SUMS`")]
    [InlineData("`Write checksums`")]
    [InlineData("sha256sum -c")]
    // 885 AC-3, AC-8: the macos-signing environment, its setup and the secrets' move.
    [InlineData("`environment: macos-signing`")]
    [InlineData("no required reviewer")]
    [InlineData("no deployment-branch rule")]
    [InlineData("delete the repository-level copies, because a repository secret stays readable by every workflow while it exists")]
    [InlineData("falls back to the repository secrets of the same names")]
    [InlineData("`MACOS_SIGNING` stays a repository variable")]
    [InlineData("`SPCTL` (`/usr/sbin/spctl`")]
    // 800 AC-14: how macOS develop copies update, the last manual download, the prompts and the trust model.
    [InlineData(".github/scripts/macos-update-pack.sh")]
    [InlineData("`Context-<rid>-<version>-develop-<rid>-full.nupkg`")]
    [InlineData("`releases.develop-<rid>.json`")]
    // 1099 AC-3, AC-10: only these two kinds of copy need it.
    [InlineData("a copy that holds no updater needs one last manual download")]
    [InlineData("Only two kinds of copy hold none: a release copy from before job 1099, and a develop copy from before develop builds updated themselves (#800).")]
    // 1099 AC-10: who updates to what, the two ids and why, the release feed and why, the trust model.
    [InlineData("a `Context.app` from a zip updates itself")]
    [InlineData("A develop copy follows only develop builds, a release copy only proper releases.")]
    [InlineData("Changing between develop and release builds takes a manual download.")]
    [InlineData("package id `Context-<rid>` and channel `develop-<rid>`")]
    [InlineData("package id `Context-stable-<rid>` and channel `stable-<rid>`")]
    [InlineData("installs the highest version there without looking at the channel")]
    [InlineData("`Context-stable-<rid>-<version>-stable-<rid>-full.nupkg`")]
    [InlineData("`releases.stable-<rid>.json`")]
    [InlineData("`https://github.com/nothisisnotdaniel/context/releases/latest/download/`")]
    [InlineData("reads only the 10 newest releases")]
    [InlineData("since job 1099 a release copy as well")]
    // 1121 AC-3, AC-6: the Windows lookup and the one-time manual install.
    [InlineData("a proper release on Windows reads its feed (`releases.win.json`) and package from the address of the latest proper release")]
    [InlineData("**Where a copy looks (macOS and Windows):**")]
    [InlineData("a Windows release made before job 1121 still has the old lookup")]
    [InlineData("it can miss the next release once ten newer develop builds exist")]
    [InlineData("Then install `Setup.exe` of that release once by hand; later updates come on their own.")]
    [InlineData("macOS may ask again for permissions after an update")]
    [InlineData("the Keychain, screen recording and changing other apps")]
    [InlineData("can run code on every installed copy, on Windows and on macOS")]
    // 1066: the updater replaces an open app after 60 seconds, so it starts only at the end.
    [InlineData("it replaces the app that is still open")]
    [InlineData("So Context never starts it while it is open")]
    [InlineData("the next start puts the downloaded build in place and reopens Context once")]
    [InlineData("`-p:ContextTestUpdateFeed=<folder>`")]
    public void ClaudeMd_DescribesTheReleaseFlow(string expected)
    {
        string release = File.ReadAllText(Path.Combine(RepoRoot, "docs", "release.md")).ReplaceLineEndings("\n");
        string text = RemovedFeature.ConventionText(RepoRoot).ReplaceLineEndings("\n");
        int start = release.IndexOf("\n- **Release:**", StringComparison.Ordinal);
        Assert.True(start >= 0, "docs/release.md has no '- **Release:**' entry");
        int end = release.IndexOf("\n- **", start + 1, StringComparison.Ordinal);
        string entry = Regex.Replace(release[start..(end < 0 ? release.Length : end)], @"\s+", " ");

        Assert.Contains(expected, entry, StringComparison.Ordinal);
        // 1099: the old rule is gone.
        Assert.DoesNotContain("A proper macOS release never updates itself", entry, StringComparison.Ordinal);
        Assert.DoesNotContain("On macOS only develop copies update", entry, StringComparison.Ordinal);
        // 1121 AC-6: the direct address is no longer only for macOS releases.
        Assert.DoesNotContain("release copy on macOS reads", entry, StringComparison.Ordinal);
        Assert.DoesNotContain("the only workflow", text, StringComparison.Ordinal);
        Assert.DoesNotContain("there is no desktop build", text, StringComparison.Ordinal);
        Assert.DoesNotContain("console app only", text, StringComparison.Ordinal);
        Assert.DoesNotContain("leaves a release with fewer assets", Regex.Replace(text, @"\s+", " "), StringComparison.Ordinal);
        Assert.DoesNotContain("Three jobs", text, StringComparison.Ordinal);
        // 524 AC-7: no pushed tag makes a release any more.
        Assert.DoesNotContain("A pushed version tag", text, StringComparison.Ordinal);
        Assert.DoesNotContain("a pushed `vX.Y.Z` tag", Regex.Replace(text, @"\s+", " "), StringComparison.Ordinal);
        Assert.DoesNotContain("three triggers", Regex.Replace(text, @"\s+", " "), StringComparison.Ordinal);
        Assert.DoesNotContain("tag gives its own version", Regex.Replace(text, @"\s+", " "), StringComparison.Ordinal);
        Assert.DoesNotContain("only the root `backlog.md` is skipped", Regex.Replace(text, @"\s+", " "), StringComparison.Ordinal);
        Assert.DoesNotContain("release-notes-header", text, StringComparison.Ordinal);
        Assert.DoesNotContain("builds are only ad-hoc signed", Regex.Replace(text, @"\s+", " "), StringComparison.Ordinal);
        // 272 AC-11: stale drafts are cleaned up now, and the Windows job no longer downloads through vpk.
        string flat = Regex.Replace(text, @"\s+", " ");
        Assert.DoesNotContain("Stale drafts of failed runs are not cleaned up", flat, StringComparison.Ordinal);
        Assert.DoesNotContain("is not supported", entry, StringComparison.Ordinal);
        Assert.DoesNotContain("Delete stale drafts by hand", flat, StringComparison.Ordinal);
        Assert.DoesNotContain("vpk download", flat, StringComparison.Ordinal);
    }

    // 133 AC-2: both architectures are published self-contained with the version, then bundled, ad-hoc signed,
    // verified and zipped, and both zips are uploaded to the release's tag.
    // 146 AC-1, AC-3: this is the path while signing is not on, and its three scripts are what they were.
    [Fact]
    public void MacJob_PublishesBundlesSignsAdHocZipsAndUploadsBothArchitectures()
    {
        YamlMapping adHoc = Assert.Single(
            JobSteps(WorkflowYaml.Parse(ReadWorkflow()), "desktop-macos"), step => Scalar(step["name"]) == AdHocStep);
        Assert.Equal("env.MACOS_SIGNING != 'on'", Scalar(adHoc["if"]));
        Assert.Equal(
            "for RID in osx-arm64 osx-x64; do\n"
                + "  sh .github/scripts/macos-app.sh \"publish/$RID\" \"$VERSION\" \"app/$RID\"\n"
                + "  sh .github/scripts/macos-update-pack.sh add \"$RID\" \"$VERSION\" \"updater/$RID\" \"app/$RID/Context.app\"\n"
                + "  codesign --force --deep -s - \"app/$RID/Context.app\"\n"
                + "  codesign --verify --deep --strict \"app/$RID/Context.app\"\n"
                + "  # ditto keeps the modes and the signature's extended attributes; the zip holds Context.app itself.\n"
                + "  ditto -c -k --keepParent \"app/$RID/Context.app\" \"Context-$VERSION-$RID.zip\"\n"
                + "done",
            Scalar(adHoc["run"]).TrimEnd('\n'));

        string[] publish = Lines(JobScript("desktop-macos", "Publish"));
        Assert.Equal(
            [
                "for RID in osx-arm64 osx-x64; do",
                PublishCommand + " -f net10.0 -r \"$RID\" -o \"publish/$RID\"",
                "done",
            ],
            publish);

        string[] bundle = Lines(JobScript("desktop-macos", "Bundle, ad-hoc sign and zip"));
        Assert.Equal(
            [
                "for RID in osx-arm64 osx-x64; do",
                "sh .github/scripts/macos-app.sh \"publish/$RID\" \"$VERSION\" \"app/$RID\"",
                "sh .github/scripts/macos-update-pack.sh add \"$RID\" \"$VERSION\" \"updater/$RID\" \"app/$RID/Context.app\"",
                "codesign --force --deep -s - \"app/$RID/Context.app\"",
                "codesign --verify --deep --strict \"app/$RID/Context.app\"",
                "ditto -c -k --keepParent \"app/$RID/Context.app\" \"Context-$VERSION-$RID.zip\"",
                "done",
            ],
            bundle);

        Assert.Equal(
            MacUploadLines,
            Lines(JobScript("desktop-macos", "Upload")));
    }

    // 133 AC-3: Info.plist with the bundle keys, and every published file under Contents/MacOS.
    // 1133 AC-1: but wwwroot, which is in Contents/Resources, with a link to it in Contents/MacOS.
    // 284 AC-8: the published Assets/Context.icns also in Contents/Resources, named by CFBundleIconFile.
    [Theory]
    [InlineData("1.2.3", "1.2.3")]
    [InlineData("1.2.4-develop.7", "1.2.4")]
    [InlineData("0.0.1-develop.12", "0.0.1")]
    [InlineData("10.20.30-rc-1.x", "10.20.30")]
    public async Task MacAppScript_BuildsTheBundle(string version, string core)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            WritePublishFolder(folder);

            ScriptResult result = await RunBash(folder, [MacAppScript, "publish", version, "out"]);

            Assert.True(result.Code == 0, "macos-app.sh exit " + result.Code + ": " + result.Err);
            Assert.Equal(["out", "publish"], result.FilesCreated.Order(StringComparer.Ordinal));
            string contents = Path.Combine(folder, "out", "Context.app", "Contents");
            Assert.Equal(["Info.plist", "MacOS", "Resources"], Entries(contents));
            Assert.Equal(["Context.icns", "wwwroot"], Entries(Path.Combine(contents, "Resources")));
            Assert.Equal(
                File.ReadAllBytes(Path.Combine(folder, "publish", "Assets", "Context.icns")),
                File.ReadAllBytes(Path.Combine(contents, "Resources", "Context.icns")));

            Dictionary<string, string> plist = ReadPlist(Path.Combine(contents, "Info.plist"));
            Assert.Equal("Context.Desktop", plist["CFBundleExecutable"]);
            Assert.Equal("com.nothisisnotdaniel.context", plist["CFBundleIdentifier"]);
            Assert.Equal(core, plist["CFBundleShortVersionString"]);
            Assert.Equal(core, plist["CFBundleVersion"]);
            Assert.Equal("Context", plist["CFBundleName"]);
            Assert.Equal("APPL", plist["CFBundlePackageType"]);
            Assert.Equal("Context", plist["CFBundleIconFile"]);

            string publish = Path.Combine(folder, "publish");
            Assert.Equal(WwwrootLink, new FileInfo(Path.Combine(contents, "MacOS", "wwwroot")).LinkTarget);
            Assert.Equal(
                RelativeFiles(publish).Where(file => !file.StartsWith("wwwroot/", StringComparison.Ordinal)),
                RelativeFilesWithoutLinks(Path.Combine(contents, "MacOS")));
            List<string> pages = RelativeFiles(Path.Combine(publish, "wwwroot"));
            Assert.Contains("index.html", pages);
            Assert.Contains("_content/Verdict.DecisionUi/decision.css", pages);
            Assert.Equal(pages, RelativeFilesWithoutLinks(Path.Combine(contents, "Resources", "wwwroot")));
            foreach (string page in pages)
            {
                byte[] published = File.ReadAllBytes(Path.Combine(publish, "wwwroot", page));
                Assert.Equal(published, File.ReadAllBytes(Path.Combine(contents, "Resources", "wwwroot", page)));
                Assert.Equal(published, File.ReadAllBytes(Path.Combine(contents, "MacOS", "wwwroot", page)));
            }

            Assert.True(
                (File.GetUnixFileMode(Path.Combine(contents, "MacOS", "Context.Desktop")) & UnixFileMode.UserExecute) != 0,
                "the executable must stay executable");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 133 AC-3: a version that is not SemVer is refused before anything is created, and is never evaluated.
    [Theory]
    [InlineData("")]
    [InlineData("1.2")]
    [InlineData("v1.2.3")]
    [InlineData("01.2.3")]
    [InlineData("1.2.3.4")]
    [InlineData("1.2.3+abc")]
    [InlineData("1.2.3-")]
    [InlineData("1.2.3 ")]
    [InlineData("1.2.3\n")]
    [InlineData("1.2.3\n1.2.4")]
    [InlineData("1.2.3\r")]
    [InlineData("1.2.3;touch MARKER")]
    [InlineData("1.2.3; touch MARKER")]
    [InlineData("$(touch MARKER)")]
    [InlineData("`touch MARKER`")]
    [InlineData("1.2.3-$(touch MARKER)")]
    [InlineData("1.2.3-béta")]
    [InlineData("1.2.3-béta", "en_US.UTF-8")]
    [InlineData("</string><string>x")]
    public async Task MacAppScript_RefusesAVersionThatIsNotSemVer(string version, string locale = "")
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            WritePublishFolder(folder);
            Dictionary<string, string> environment = [];
            if (locale.Length > 0)
            {
                environment["LC_ALL"] = locale;
                environment["LANG"] = locale;
            }

            ScriptResult result = await RunBash(folder, [MacAppScript, "publish", version, "out"], environment);

            Assert.NotEqual(0, result.Code);
            Assert.NotEqual(string.Empty, result.Err);
            Assert.Equal(string.Empty, result.Out);
            // No out folder, and nothing the version could have run left a trace.
            Assert.Equal(["publish"], result.FilesCreated);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 133 AC-3: a missing or extra argument, an empty one, a publish folder without the executable or an output
    // folder that already holds Context.app exits non-zero and creates nothing.
    [Theory]
    [InlineData("no arguments")]
    [InlineData("one argument")]
    [InlineData("two arguments")]
    [InlineData("four arguments")]
    [InlineData("empty publish folder")]
    [InlineData("empty out folder")]
    [InlineData("no executable")]
    [InlineData("no icon")]
    [InlineData("no publish folder")]
    [InlineData("app already there")]
    public async Task MacAppScript_RefusesWrongArguments_AndCreatesNothing(string situation)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            WritePublishFolder(folder);
            string[] arguments = situation switch
            {
                "no arguments" => [],
                "one argument" => ["publish"],
                "two arguments" => ["publish", "1.2.3"],
                "four arguments" => ["publish", "1.2.3", "out", "more"],
                "empty publish folder" => ["", "1.2.3", "out"],
                "empty out folder" => ["publish", "1.2.3", ""],
                "no publish folder" => ["missing", "1.2.3", "out"],
                _ => ["publish", "1.2.3", "out"],
            };
            if (situation == "no executable")
            {
                File.Delete(Path.Combine(folder, "publish", "Context.Desktop"));
            }

            if (situation == "no icon")
            {
                File.Delete(Path.Combine(folder, "publish", "Assets", "Context.icns"));
            }

            if (situation == "app already there")
            {
                Directory.CreateDirectory(Path.Combine(folder, "out", "Context.app"));
            }

            SortedDictionary<string, DateTime> before = Listing(folder);
            ScriptResult result = await RunBash(folder, [MacAppScript, .. arguments]);

            Assert.NotEqual(0, result.Code);
            Assert.NotEqual(string.Empty, result.Err);
            Assert.Equal(before, Listing(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 284 AC-9: a publish folder without Assets/Context.icns is refused with its own line, and no Context.app is made.
    [Fact]
    public async Task MacAppScript_RefusesAPublishFolderWithoutTheIcon()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            WritePublishFolder(folder);
            File.Delete(Path.Combine(folder, "publish", "Assets", "Context.icns"));
            Directory.CreateDirectory(Path.Combine(folder, "out"));

            ScriptResult result = await RunBash(folder, [MacAppScript, "publish", "1.2.3", "out"]);

            Assert.NotEqual(0, result.Code);
            Assert.Equal("no Assets/Context.icns in the publish folder\n", result.Err);
            Assert.Equal(string.Empty, result.Out);
            Assert.Empty(Entries(Path.Combine(folder, "out")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 1133 AC-3: codesign takes a folder below Contents/MacOS with a dot in its name for a nested bundle, so such a
    // folder outside wwwroot is refused by its path and nothing is created.
    [Theory]
    [InlineData("a.b")]
    [InlineData(".hid")]
    [InlineData("x.")]
    [InlineData("v1.2")]
    [InlineData("Assets/a.b")]
    [InlineData("Assets/deep/.hid")]
    [InlineData("runtimes/x./native")]
    [InlineData("other/wwwroot/a.b")]
    public async Task MacAppScript_RefusesADottedFolderOutsideWwwroot(string dotted)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            WritePublishFolder(folder);
            Directory.CreateDirectory(Path.Combine(folder, "publish", dotted));
            string refused = dotted.EndsWith("/native", StringComparison.Ordinal) ? dotted[..^"/native".Length] : dotted;

            SortedDictionary<string, DateTime> before = Listing(folder);
            ScriptResult result = await RunBash(folder, [MacAppScript, "publish", "1.2.3", "out"]);

            Assert.Equal(1, result.Code);
            Assert.Contains("./" + refused + "\n", result.Err, StringComparison.Ordinal);
            Assert.Equal(string.Empty, result.Out);
            Assert.Equal(before, Listing(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 1133 AC-3: the same names are fine below wwwroot, in file names, and in the path of the publish folder itself.
    [Theory]
    [InlineData("wwwroot/a.b/file")]
    [InlineData("wwwroot/.hid/file")]
    [InlineData("wwwroot/x./file")]
    [InlineData("wwwroot/deep/v1.2/file")]
    [InlineData("a.b")]
    [InlineData(".hid")]
    [InlineData("x.")]
    [InlineData("Assets/v1.2")]
    public async Task MacAppScript_AcceptsDotsBelowWwwrootAndInFileNames(string file)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            WritePublishFolder(folder);
            Directory.Move(Path.Combine(folder, "publish"), Path.Combine(folder, "publish.v1"));
            string path = Path.Combine(folder, "publish.v1", file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "dotted");

            ScriptResult result = await RunBash(folder, [MacAppScript, "publish.v1", "1.2.3", "out"]);

            Assert.True(result.Code == 0, "macos-app.sh exit " + result.Code + ": " + result.Err);
            Assert.Equal("dotted", File.ReadAllText(Path.Combine(folder, "out", "Context.app", "Contents", "MacOS", file)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 1133 AC-4: a publish folder without wwwroot/index.html is refused with its own line and nothing is created.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MacAppScript_RefusesAPublishFolderWithoutTheStartPage(bool noWwwroot)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            WritePublishFolder(folder);
            if (noWwwroot)
            {
                Directory.Delete(Path.Combine(folder, "publish", "wwwroot"), recursive: true);
            }
            else
            {
                File.Delete(Path.Combine(folder, "publish", "wwwroot", "index.html"));
            }

            SortedDictionary<string, DateTime> before = Listing(folder);
            ScriptResult result = await RunBash(folder, [MacAppScript, "publish", "1.2.3", "out"]);

            Assert.Equal(1, result.Code);
            Assert.Equal("no wwwroot/index.html in the publish folder\n", result.Err);
            Assert.Equal(string.Empty, result.Out);
            Assert.Equal(before, Listing(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 284 AC-10: Setup.exe gets the app icon, and the icon file vpk is pointed at is in the repository.
    [Fact]
    public void WindowsJob_PacksWithTheAppIcon()
    {
        string pack = JobScript("desktop-windows", "Pack");
        string line = Assert.Single(Lines(pack), l => l.StartsWith("vpk pack ", StringComparison.Ordinal));

        Assert.Contains(" --icon src/Context.Desktop/Assets/Context.ico ", line, StringComparison.Ordinal);
        Assert.True(
            File.Exists(Path.Combine(RepoRoot, "src", "Context.Desktop", "Assets", "Context.ico")),
            "src/Context.Desktop/Assets/Context.ico is missing");
    }

    // 133 AC-3: the script only builds the bundle (no signing, no zip), and never evaluates its arguments.
    [Fact]
    public void MacAppScript_NeitherSignsNorZips_AndNeverEvaluatesTheVersion()
    {
        string source = ScriptSource("macos-app.sh");
        string code = CodeLines(source);

        Assert.StartsWith("#!/bin/sh\n", source, StringComparison.Ordinal);
        Assert.Contains("set -eu\n", code, StringComparison.Ordinal);
        Assert.Contains("LC_ALL=C\nexport LC_ALL\n", code, StringComparison.Ordinal);
        Assert.DoesNotContain("eval", code, StringComparison.Ordinal);
        Assert.DoesNotContain("sh -c", code, StringComparison.Ordinal);
        Assert.DoesNotContain("codesign", code, StringComparison.Ordinal);
        Assert.DoesNotContain("zip", code, StringComparison.Ordinal);
        Assert.DoesNotContain("ditto", code, StringComparison.Ordinal);
        Assert.DoesNotContain("curl", code, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"[^""{]\$version", code);
        // The SemVer check comes before the first thing the script creates.
        Assert.True(
            code.IndexOf("grep -Eq \"$semver\"", StringComparison.Ordinal) < code.IndexOf("mkdir", StringComparison.Ordinal),
            "the version must be checked before anything is created");
        Assert.Single(Regex.Matches(code, @"\bmkdir\b"));
        // 284: the icon check also comes before the first thing the script creates.
        Assert.True(
            code.IndexOf("no Assets/Context.icns in the publish folder", StringComparison.Ordinal)
                < code.IndexOf("mkdir", StringComparison.Ordinal),
            "the icon must be checked before anything is created");
    }

    // 133 AC-4: vpk is installed at an exact version, equal to the Velopack package of Context.Desktop, and no other
    // project references Velopack.
    [Fact]
    public void WindowsJob_InstallsVpkAtTheVelopackPackageVersion()
    {
        string install = Assert.Single(Lines(JobScript("desktop-windows", "Install vpk")));
        Match match = Regex.Match(install, @"\Adotnet tool install --global vpk --version (\d+\.\d+\.\d+)\z");
        Assert.True(match.Success, "vpk must be installed at an exact version: " + install);

        List<string> references = [];
        foreach (string folder in new[] { "src", "tests" })
        {
            foreach (string project in Directory.EnumerateFiles(
                Path.Combine(RepoRoot, folder), "*.csproj", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(RepoRoot, project).Replace('\\', '/');
                if (relative.Contains("/bin/", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (XElement reference in XDocument.Load(project).Descendants("PackageReference"))
                {
                    string id = (reference.Attribute("Include") ?? reference.Attribute("Update"))?.Value ?? string.Empty;
                    if (id.Contains("Velopack", StringComparison.OrdinalIgnoreCase)
                        || id.Equals("vpk", StringComparison.OrdinalIgnoreCase))
                    {
                        references.Add(relative + ": " + id + " " + reference.Attribute("Version")?.Value);
                    }
                }
            }
        }

        Assert.Equal(["src/Context.Desktop/Context.Desktop.csproj: Velopack " + match.Groups[1].Value], references);
        Assert.Equal(
            [PublishCommand + " -f net10.0-windows10.0.19041.0 -r win-x64 -o publish/win-x64"],
            Lines(JobScript("desktop-windows", "Publish")));
    }

    // 133 AC-4, AC-5, 272 AC-7: the Pack step, run with bash against stub gh and vpk: the newest earlier published
    // release of the same channel is listed and downloaded through gh (with the token in env), then the pack runs
    // without the token; --channel develop exactly for a version with a prerelease label, and only a proper release
    // leaves prereleases out of the list.
    [Theory]
    [InlineData("1.2.3", "", "win", " --exclude-pre-releases")]
    [InlineData("1.2.4-develop.7", " --channel develop", "develop", "")]
    [InlineData("0.0.1-develop.1", " --channel develop", "develop", "")]
    [InlineData("2.0.0", "", "win", " --exclude-pre-releases")]
    public async Task WindowsPackStep_UsesTheDevelopChannelOnlyForPrereleases(
        string version, string channel, string name, string exclude)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            ScriptResult result = await RunStep(
                folder,
                JobScript("desktop-windows", "Pack"),
                version,
                list: "v0.9.0\n",
                downloads: "v0.9.0 0 releases." + name + ".json ContextDesktop-0.9.0-full.nupkg\n");

            Assert.True(result.Code == 0, "Pack exit " + result.Code + ": " + result.Err);
            Assert.Equal(
                [
                    "gh [token] release list --exclude-drafts" + exclude + " --limit 10 --json tagName --jq .[].tagName",
                    "gh [token] release download v0.9.0 --pattern releases." + name + ".json"
                        + " --pattern ContextDesktop-*-full.nupkg --dir Releases",
                    "vpk [no token] pack --packId ContextDesktop --packVersion " + version
                        + " --packDir publish/win-x64 --mainExe Context.Desktop.exe --packTitle Context"
                        + " --icon src/Context.Desktop/Assets/Context.ico --runtime win-x64 --outputDir Releases" + channel,
                ],
                StubLog(folder));
            Assert.DoesNotContain("::warning::", result.Out, StringComparison.Ordinal);
            Assert.Equal(
                ["ContextDesktop-0.9.0-full.nupkg", "releases." + name + ".json"],
                Sorted(Directory.GetFiles(Path.Combine(folder, "Releases")).Select(path => Path.GetFileName(path)!)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 272 AC-7: tags are tried in list order until one download exits 0 with the feed and a full package; a failed or
    // partial try empties Releases/; junk lines and the run's own tag are never downloaded; a failed list or no working
    // tag only warns, and the pack still runs.
    [Theory]
    [InlineData("1.2.3", "first works")]
    [InlineData("1.2.3", "first fails")]
    [InlineData("1.2.3", "feed only")]
    [InlineData("1.2.3", "full package only")]
    [InlineData("1.2.3", "junk and own tag")]
    [InlineData("1.2.3", "list fails")]
    [InlineData("1.2.3", "none work")]
    [InlineData("1.2.4-develop.7", "first fails")]
    [InlineData("1.2.4-develop.7", "junk and own tag")]
    [InlineData("1.2.4-develop.7", "none work")]
    public async Task WindowsPackStep_TriesPublishedTagsInOrder(string version, string situation)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string name = version.Contains('-', StringComparison.Ordinal) ? "develop" : "win";
        string feed = "releases." + name + ".json";
        string Works(string tag, int code = 0) =>
            tag + " " + code + " " + feed + " ContextDesktop-" + tag[1..] + "-full.nupkg\n";
        string list = "v1.0.1\nv1.0.0\n";
        int listExit = 0;
        string downloads = Works("v1.0.1") + Works("v1.0.0");
        string[] tried = ["v1.0.1"];
        string? kept = "v1.0.1";
        switch (situation)
        {
            case "first fails":
                downloads = Works("v1.0.1", 1) + Works("v1.0.0");
                tried = ["v1.0.1", "v1.0.0"];
                kept = "v1.0.0";
                break;
            case "feed only":
                downloads = "v1.0.1 0 " + feed + "\n" + Works("v1.0.0");
                tried = ["v1.0.1", "v1.0.0"];
                kept = "v1.0.0";
                break;
            case "full package only":
                downloads = "v1.0.1 0 ContextDesktop-1.0.1-full.nupkg releases.other.json\n" + Works("v1.0.0");
                tried = ["v1.0.1", "v1.0.0"];
                kept = "v1.0.0";
                break;
            case "junk and own tag":
                list = "v" + version + "\n\nlatest\n1.0.2\nv1.0\nv01.0.0\nv1.0.2;x\nv1.0.2 x\nv1.0.0\n";
                downloads = Works("v" + version) + Works("v1.0.2") + Works("v1.0.0");
                tried = ["v1.0.0"];
                kept = "v1.0.0";
                break;
            case "list fails":
                listExit = 1;
                tried = [];
                kept = null;
                break;
            case "none work":
                downloads = Works("v1.0.1", 1) + "v1.0.0 0 " + feed + "\n";
                tried = ["v1.0.1", "v1.0.0"];
                kept = null;
                break;
        }

        string folder = NewTempFolder();
        try
        {
            ScriptResult result = await RunStep(
                folder, JobScript("desktop-windows", "Pack"), version, list: list, listExit: listExit, downloads: downloads);

            Assert.True(result.Code == 0, "Pack exit " + result.Code + ": " + result.Err);
            List<string> log = StubLog(folder);
            Assert.StartsWith("gh [token] release list --exclude-drafts ", log[0], StringComparison.Ordinal);
            Assert.Equal(
                tried.Select(tag => "gh [token] release download " + tag + " --pattern " + feed
                    + " --pattern ContextDesktop-*-full.nupkg --dir Releases"),
                log.Skip(1).SkipLast(1));
            Assert.StartsWith("vpk [no token] pack ", log[^1], StringComparison.Ordinal);
            string releases = Path.Combine(folder, "Releases");
            if (kept is null)
            {
                Assert.Contains(
                    "::warning::No earlier release downloaded; packing without a delta", result.Out, StringComparison.Ordinal);
                Assert.False(Directory.Exists(releases) && Directory.EnumerateFileSystemEntries(releases).Any());
            }
            else
            {
                Assert.DoesNotContain("::warning::", result.Out, StringComparison.Ordinal);
                Assert.Equal(
                    ["ContextDesktop-" + kept[1..] + "-full.nupkg", feed],
                    Sorted(Directory.GetFiles(releases).Select(path => Path.GetFileName(path)!)));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 133 AC-5, 272 AC-7: a failed pack fails the step; nothing in the workflow downloads through vpk or passes a token
    // on a command line.
    [Theory]
    [InlineData("1.2.3")]
    [InlineData("1.2.4-develop.7")]
    public async Task WindowsPackStep_AFailedPackFails_AndNoTokenIsAnArgument(string version)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string workflow = ReadWorkflow();
        Assert.DoesNotContain("--token", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("vpk download", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("--pre ", workflow, StringComparison.Ordinal);

        string folder = NewTempFolder();
        try
        {
            ScriptResult failed = await RunStep(folder, JobScript("desktop-windows", "Pack"), version, packExit: 1);
            Assert.NotEqual(0, failed.Code);
            Assert.StartsWith("vpk [no token] pack ", StubLog(folder)[^1], StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 133 AC-6: the Upload step, run with bash against a stub gh: Setup.exe, the portable zip, this version's full
    // package, the feed files and the delta when there is one; never the earlier package that sits next to them.
    [Theory]
    [InlineData("1.2.4-develop.7", "develop", "-develop", true)]
    [InlineData("1.2.4-develop.7", "develop", "-develop", false)]
    [InlineData("1.2.3", "win", "", true)]
    [InlineData("1.2.3", "win", "", false)]
    public async Task WindowsUploadStep_UploadsOnlyThisVersionsFiles(string version, string name, string suffix, bool delta)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            string full = "ContextDesktop-" + version + suffix + "-full.nupkg";
            string deltaName = "ContextDesktop-" + version + suffix + "-delta.nupkg";
            List<string> files =
            [
                "ContextDesktop-" + name + "-Setup.exe", "ContextDesktop-" + name + "-Portable.zip", full,
                "releases." + name + ".json", "assets." + name + ".json", "RELEASES" + suffix,
                // What `vpk download` left there: an earlier version, and the other channel's files.
                "ContextDesktop-1.2.2" + suffix + "-full.nupkg", "ContextDesktop-1.2.2" + suffix + "-delta.nupkg",
                "ContextDesktop-1.2.4-develop.6-develop-full.nupkg", "ContextDesktop-1.0.0-full.nupkg",
            ];
            if (delta)
            {
                files.Add(deltaName);
            }

            WriteReleases(folder, files);

            ScriptResult result = await RunStep(folder, JobScript("desktop-windows", "Upload"), version);

            Assert.True(result.Code == 0, "Upload exit " + result.Code + ": " + result.Err);
            string expected = "gh [token] release upload v" + version
                + " Releases/ContextDesktop-" + name + "-Setup.exe Releases/ContextDesktop-" + name + "-Portable.zip"
                + " Releases/" + full + " Releases/releases." + name + ".json Releases/assets." + name + ".json"
                + " Releases/RELEASES" + suffix + (delta ? " Releases/" + deltaName : string.Empty) + " --clobber";
            Assert.Equal([expected], StubLog(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 133 AC-6: without Setup.exe or this version's full package the step fails before gh is called.
    [Theory]
    [InlineData("1.2.4-develop.7", "ContextDesktop-develop-Setup.exe")]
    [InlineData("1.2.4-develop.7", "ContextDesktop-1.2.4-develop.7-develop-full.nupkg")]
    [InlineData("1.2.3", "ContextDesktop-win-Setup.exe")]
    [InlineData("1.2.3", "ContextDesktop-1.2.3-full.nupkg")]
    public async Task WindowsUploadStep_FailsWhenSetupOrTheFullPackageIsMissing(string version, string missing)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            bool develop = version.Contains('-', StringComparison.Ordinal);
            string name = develop ? "develop" : "win";
            string suffix = develop ? "-develop" : string.Empty;
            List<string> files =
            [
                "ContextDesktop-" + name + "-Setup.exe", "ContextDesktop-" + name + "-Portable.zip",
                "ContextDesktop-" + version + suffix + "-full.nupkg", "releases." + name + ".json",
                "assets." + name + ".json", "RELEASES" + suffix,
                // The other channel's installer and an earlier package must not stand in for the missing file.
                "ContextDesktop-" + (develop ? "win" : "develop") + "-Setup.exe", "ContextDesktop-1.2.2" + suffix + "-full.nupkg",
            ];
            Assert.True(files.Remove(missing));
            WriteReleases(folder, files);

            ScriptResult result = await RunStep(folder, JobScript("desktop-windows", "Upload"), version);

            Assert.NotEqual(0, result.Code);
            Assert.Contains(missing + " is missing", result.Err, StringComparison.Ordinal);
            Assert.Empty(StubLog(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 135 AC-5, AC-6: the publish step, run with bash against a stub gh. With a draft on the release's commit that
    // holds every needed asset it publishes with one `gh release edit`, and adds --prerelease only for a prerelease.
    [Theory]
    [InlineData("1.2.4-develop.7", " --prerelease")]
    [InlineData("0.0.1-develop.9", " --prerelease")]
    [InlineData("1.2.3", "")]
    public async Task PublishStep_PublishesACompleteDraft(string version, string prerelease)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            // More assets than the needed ones (portable zip, delta, the other feed files) are fine.
            List<string> assets = PublishAssets(version);
            assets.AddRange(["ContextDesktop-win-Portable.zip", "RELEASES", "assets.win.json", "extra.txt"]);
            ScriptResult result = await RunStep(
                folder, JobScript("publish", "Publish GitHub release"), version, view: ReleaseView("true", ReleaseTarget, assets));

            Assert.True(result.Code == 0, "Publish exit " + result.Code + ": " + result.Err);
            Assert.Equal(
                [
                    "gh [token] release view v" + version + " --json isDraft,targetCommitish,assets"
                        + " --jq .isDraft, .targetCommitish, (.assets[] | select(.state == \"uploaded\") | .name)",
                    LsRemoteLog(version),
                    "gh [token] release edit v" + version + " --draft=false" + prerelease,
                ],
                StubLog(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 135 AC-5: anything but this run's complete draft fails the step before `gh release edit` is called: a release
    // that is already public, one on another commit, one that cannot be read, and each needed asset missing (also
    // when only the other channel's or another version's file is there).
    [Theory]
    [InlineData("1.2.4-develop.7", "not a draft")]
    [InlineData("1.2.3", "not a draft")]
    [InlineData("1.2.3", "wrong target")]
    [InlineData("1.2.3", "target is a longer text")]
    [InlineData("1.2.3", "no target")]
    [InlineData("1.2.3", "view fails")]
    [InlineData("1.2.3", "empty view")]
    [InlineData("1.2.3", "no assets")]
    [InlineData("1.2.3", "asset 0")]
    [InlineData("1.2.3", "asset 1")]
    [InlineData("1.2.3", "asset 2")]
    [InlineData("1.2.3", "asset 3")]
    [InlineData("1.2.3", "asset 4")]
    [InlineData("1.2.3", "asset 5")]
    [InlineData("1.2.3", "asset 6")]
    [InlineData("1.2.3", "asset 7")]
    [InlineData("1.2.3", "asset 8")]
    [InlineData("1.2.3", "asset 9")]
    [InlineData("1.2.3", "asset 10")]
    [InlineData("1.2.3", "asset 11")]
    [InlineData("1.2.3", "asset 12")]
    [InlineData("1.2.3", "asset 13")]
    [InlineData("1.2.3", "asset 14")]
    [InlineData("1.2.4-develop.7", "asset 0")]
    [InlineData("1.2.4-develop.7", "asset 1")]
    [InlineData("1.2.4-develop.7", "asset 2")]
    [InlineData("1.2.4-develop.7", "asset 3")]
    [InlineData("1.2.4-develop.7", "asset 4")]
    [InlineData("1.2.4-develop.7", "asset 5")]
    [InlineData("1.2.4-develop.7", "asset 6")]
    [InlineData("1.2.4-develop.7", "asset 7")]
    [InlineData("1.2.4-develop.7", "asset 8")]
    [InlineData("1.2.4-develop.7", "asset 9")]
    [InlineData("1.2.4-develop.7", "asset 10")]
    [InlineData("1.2.4-develop.7", "asset 11")]
    [InlineData("1.2.4-develop.7", "asset 12")]
    [InlineData("1.2.4-develop.7", "asset 13")]
    [InlineData("1.2.4-develop.7", "asset 14")]
    [InlineData("1.2.3", "other channel")]
    [InlineData("1.2.4-develop.7", "other channel")]
    [InlineData("1.2.3", "other macOS channel")]
    [InlineData("1.2.4-develop.7", "other macOS channel")]
    [InlineData("1.2.3", "other version")]
    [InlineData("1.2.3", "longer names only")]
    public async Task PublishStep_RefusesAnythingButACompleteDraft(string version, string situation)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            List<string> assets = PublishAssets(version);
            string draft = "true";
            string target = ReleaseTarget;
            int viewExit = 0;
            string? view = null;
            switch (situation)
            {
                case "not a draft":
                    draft = "false";
                    break;
                case "wrong target":
                    target = "76543210fedcba9876543210fedcba9876543210";
                    break;
                case "target is a longer text":
                    target = ReleaseTarget + "0";
                    break;
                case "no target":
                    view = "true\n" + string.Join('\n', assets) + "\n";
                    break;
                case "view fails":
                    viewExit = 1;
                    break;
                case "empty view":
                    view = string.Empty;
                    break;
                case "no assets":
                    assets.Clear();
                    break;
                case "other channel":
                    // This version's tool package, Linux archives, checksums and macOS zips, the other channel's
                    // Windows files.
                    assets =
                    [
                        .. assets.Take(8),
                        .. PublishAssets(version.Contains('-', StringComparison.Ordinal) ? "1.2.4" : "1.2.3-develop.1").Skip(8),
                    ];
                    break;
                case "other macOS channel":
                    // 1099 AC-7: everything but the macOS update files, which are the other kind of version's.
                    assets =
                    [
                        .. assets.Take(11),
                        .. PublishAssets(version.Contains('-', StringComparison.Ordinal) ? "1.2.4" : "1.2.3-develop.1").Skip(11),
                    ];
                    break;
                case "other version":
                    assets = PublishAssets("1.2.2");
                    break;
                case "longer names only":
                    assets = [.. assets.Select(name => name + ".sha256").Concat(assets.Select(name => "old-" + name))];
                    break;
                default:
                    assets.RemoveAt(int.Parse(situation["asset ".Length..], System.Globalization.CultureInfo.InvariantCulture));
                    break;
            }

            ScriptResult result = await RunStep(
                folder,
                JobScript("publish", "Publish GitHub release"),
                version,
                view: view ?? ReleaseView(draft, target, assets),
                viewExit: viewExit);

            Assert.NotEqual(0, result.Code);
            List<string> log = StubLog(folder);
            // 521 AC-6: a failing read is tried 3 times (gh-retry.sh), every other refusal reads once.
            Assert.Equal(situation == "view fails" ? 3 : 1, log.Count);
            Assert.All(
                log,
                line => Assert.StartsWith("gh [token] release view v" + version + " ", line, StringComparison.Ordinal));
            Assert.DoesNotContain(log, line => line.Contains(" edit ", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 521 AC-5: an upload that fails once with `release not found` (run 46264808539) is retried with the same files,
    // and the step succeeds.
    [Fact]
    public async Task WindowsUploadStep_RetriesAFailedUpload()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            const string Version = "0.2.1-develop.225";
            WriteReleases(
                folder,
                [
                    "ContextDesktop-develop-Setup.exe", "ContextDesktop-develop-Portable.zip",
                    "ContextDesktop-" + Version + "-develop-full.nupkg", "releases.develop.json", "assets.develop.json",
                    "RELEASES-develop",
                ]);

            ScriptResult result = await RunStep(
                folder, JobScript("desktop-windows", "Upload"), Version, uploadFails: 1);

            Assert.True(result.Code == 0, "Upload exit " + result.Code + ": " + result.Err);
            string expected = "gh [token] release upload v" + Version
                + " Releases/ContextDesktop-develop-Setup.exe Releases/ContextDesktop-develop-Portable.zip"
                + " Releases/ContextDesktop-" + Version + "-develop-full.nupkg Releases/releases.develop.json"
                + " Releases/assets.develop.json Releases/RELEASES-develop --clobber";
            Assert.Equal([expected, expected], StubLog(folder));
            Assert.Contains("release not found", result.Err, StringComparison.Ordinal);
            Assert.Contains("gh release failed (try 1 of 3); retrying", result.Err, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 521 AC-6: a read that fails once and then returns a complete draft still publishes it.
    [Fact]
    public async Task PublishStep_RetriesAFailedRead()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            const string Version = "1.2.4-develop.7";
            ScriptResult result = await RunStep(
                folder,
                JobScript("publish", "Publish GitHub release"),
                Version,
                view: ReleaseView("true", ReleaseTarget, PublishAssets(Version)),
                viewFails: 1);

            Assert.True(result.Code == 0, "Publish exit " + result.Code + ": " + result.Err);
            List<string> log = StubLog(folder);
            Assert.Equal(4, log.Count);
            Assert.All(
                log[..2],
                line => Assert.StartsWith("gh [token] release view v" + Version + " ", line, StringComparison.Ordinal));
            Assert.Equal(LsRemoteLog(Version), log[2]);
            Assert.Equal("gh [token] release edit v" + Version + " --draft=false --prerelease", log[3]);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 135 AC-6: a failing `gh release edit` fails the step (it is the script's last command, with no `||`).
    [Theory]
    [InlineData("1.2.3")]
    [InlineData("1.2.4-develop.7")]
    public async Task PublishStep_FailsWhenTheEditFails(string version)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            ScriptResult result = await RunStep(
                folder,
                JobScript("publish", "Publish GitHub release"),
                version,
                view: ReleaseView("true", ReleaseTarget, PublishAssets(version)),
                editExit: 1);

            Assert.NotEqual(0, result.Code);
            Assert.Equal(3, StubLog(folder).Count);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 272 AC-9: the tag check before the edit, against a stub git: no tag line goes on; a plain or peeled line on the
    // draft's commit goes on (the peeled one wins over the plain one); another commit, or a failed ls-remote, fails
    // without the edit; lines for other refs are ignored. git gets the token only from env, through gh.
    [Theory]
    [InlineData("1.2.3", "no tag line")]
    [InlineData("1.2.3", "plain match")]
    [InlineData("1.2.3", "peeled match")]
    [InlineData("1.2.3", "plain mismatch")]
    [InlineData("1.2.3", "peeled mismatch")]
    [InlineData("1.2.3", "other refs only")]
    [InlineData("1.2.3", "ls-remote fails")]
    [InlineData("1.2.4-develop.7", "no tag line")]
    [InlineData("1.2.4-develop.7", "plain mismatch")]
    public async Task PublishStep_ChecksTheTagBeforeTheEdit(string version, string situation)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        const string Other = "76543210fedcba9876543210fedcba9876543210";
        string tag = "v" + version;
        (string refs, int gitExit, string? tagged) = situation switch
        {
            "no tag line" => ("", 0, null),
            "plain match" => (ReleaseTarget + "\trefs/tags/" + tag + "\n", 0, null),
            "peeled match" => (Other + "\trefs/tags/" + tag + "\n" + ReleaseTarget + "\trefs/tags/" + tag + "^{}\n", 0, null),
            "plain mismatch" => (Other + "\trefs/tags/" + tag + "\n", 0, Other),
            "peeled mismatch" => (ReleaseTarget + "\trefs/tags/" + tag + "\n" + Other + "\trefs/tags/" + tag + "^{}\n", 0, Other),
            "other refs only" => (
                Other + "\trefs/tags/x/refs/tags/" + tag + "\n" + Other + "\trefs/tags/" + tag + "x\n"
                    + Other + "\trefs/heads/" + tag + "\n",
                0,
                null),
            _ => ("", 128, null),
        };
        bool publishes = gitExit == 0 && tagged is null;

        string folder = NewTempFolder();
        try
        {
            ScriptResult result = await RunStep(
                folder,
                JobScript("publish", "Publish GitHub release"),
                version,
                view: ReleaseView("true", ReleaseTarget, PublishAssets(version)),
                lsRemote: refs,
                gitExit: gitExit);

            List<string> log = StubLog(folder);
            Assert.Equal(LsRemoteLog(version), log[1]);
            Assert.DoesNotContain(log, line => line.Contains("stub-token", StringComparison.Ordinal));
            if (publishes)
            {
                Assert.True(result.Code == 0, "Publish exit " + result.Code + ": " + result.Err);
                Assert.Equal(3, log.Count);
                Assert.StartsWith("gh [token] release edit " + tag + " ", log[2], StringComparison.Ordinal);
            }
            else
            {
                Assert.NotEqual(0, result.Code);
                Assert.Equal(2, log.Count);
                if (tagged is not null)
                {
                    Assert.Contains(
                        "Tag " + tag + " points at " + tagged + ", not at " + ReleaseTarget + "; nothing is published",
                        result.Err,
                        StringComparison.Ordinal);
                }
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 135 AC-2: both desktop jobs still upload into the release by its tag, replacing their own assets on a re-run.
    [Fact]
    public void DesktopJobs_UploadIntoTheDraftByTag()
    {
        string workflow = ReadWorkflow();

        Assert.Contains(MacUploadCommand, JobScript("desktop-macos", "Upload"), StringComparison.Ordinal);
        Assert.Contains(
            "sh .github/scripts/gh-retry.sh release upload \"$TAG\" \"$@\" --clobber",
            JobScript("desktop-windows", "Upload"),
            StringComparison.Ordinal);
        // 521 AC-5: both uploads go through the retry script; no bare `gh release upload` is left.
        Assert.Equal(
            2,
            AllRunScripts(workflow).Count(script => script.Contains("gh-retry.sh release upload", StringComparison.Ordinal)));
        Assert.DoesNotContain("gh release upload", workflow, StringComparison.Ordinal);
        Assert.All(
            JobRunScripts(workflow, "release").Concat(JobRunScripts(workflow, "publish")),
            script => Assert.DoesNotContain("release upload", script, StringComparison.Ordinal));
    }

    // 146 AC-9: the release notes header comes from release-notes.sh. Off (or empty) is the text the header file
    // had: how to open an unsigned build on macOS and Windows.
    [Theory]
    [InlineData("off")]
    [InlineData("")]
    public async Task ReleaseNotes_Off_SayHowToOpenAnUnsignedBuild(string macos)
    {
        ScriptResult result = await RunScript("release-notes.sh", macos, string.Empty, string.Empty);

        Assert.True(result.Code == 0, "exit " + result.Code + ": " + result.Err);
        Assert.Equal(string.Empty, result.Err);
        Assert.Empty(result.FilesCreated);
        Assert.StartsWith("## Desktop app (unsigned test builds)\n", result.Out, StringComparison.Ordinal);
        string text = Regex.Replace(result.Out, @"\s+", " ");
        Assert.Contains("`Open Anyway`", text, StringComparison.Ordinal);
        Assert.Contains("`xattr -dr com.apple.quarantine Context.app`", text, StringComparison.Ordinal);
        Assert.Contains("The desktop builds are not signed yet", text, StringComparison.Ordinal);
        Assert.DoesNotContain("notarized", text, StringComparison.Ordinal);
        AssertSharedReleaseNotes(result.Out);
    }

    // 146 AC-9: with signing on the macOS paragraph says signed and notarized and names no workaround; the Windows,
    // update and console-tool text is the same as with signing off.
    [Fact]
    public async Task ReleaseNotes_On_SayTheMacBuildIsSignedAndNotarized_AndKeepTheRest()
    {
        ScriptResult on = await RunScript("release-notes.sh", "on", string.Empty, string.Empty);
        ScriptResult off = await RunScript("release-notes.sh", "off", string.Empty, string.Empty);

        Assert.True(on.Code == 0, "exit " + on.Code + ": " + on.Err);
        Assert.Equal(string.Empty, on.Err);
        Assert.StartsWith("## Desktop app\n", on.Out, StringComparison.Ordinal);
        string text = Regex.Replace(on.Out, @"\s+", " ");
        Assert.Contains("- **macOS:**", text, StringComparison.Ordinal);
        Assert.Contains("signed and notarized by Apple", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Open Anyway", text, StringComparison.Ordinal);
        Assert.DoesNotContain("xattr", text, StringComparison.Ordinal);
        Assert.DoesNotContain("quarantine", text, StringComparison.Ordinal);
        Assert.DoesNotContain("unsigned test builds", text, StringComparison.Ordinal);
        Assert.Contains("The Windows build is not signed yet", text, StringComparison.Ordinal);
        AssertSharedReleaseNotes(on.Out);

        // From the Windows paragraph on, both texts are the same bytes.
        string marker = "- **Windows:**";
        Assert.Equal(
            off.Out[off.Out.IndexOf(marker, StringComparison.Ordinal)..],
            on.Out[on.Out.IndexOf(marker, StringComparison.Ordinal)..]);
    }

    // 146 AC-9: any other value is refused with nothing on stdout, and is never evaluated.
    [Theory]
    [InlineData("ON")]
    [InlineData("On")]
    [InlineData("true")]
    [InlineData("on ")]
    [InlineData(" off")]
    [InlineData("on\n")]
    [InlineData("on; touch MARKER")]
    [InlineData("$(touch MARKER)")]
    [InlineData("`touch MARKER`")]
    public async Task ReleaseNotes_RefuseAnyOtherValue(string macos)
    {
        ScriptResult result = await RunScript("release-notes.sh", macos, string.Empty, string.Empty);

        Assert.NotEqual(0, result.Code);
        Assert.Equal(string.Empty, result.Out);
        Assert.Equal("usage: release-notes.sh <macos: on, off or empty>\n", result.Err);
        Assert.Empty(result.FilesCreated);
    }

    // 146 AC-9: the release job writes the header to a file under $RUNNER_TEMP and passes it to gh; the script
    // prints plain Markdown from quoted here-documents and never evaluates its argument.
    [Fact]
    public async Task ReleaseNotes_ReachGhThroughANotesFile_AndTheScriptEvaluatesNothing()
    {
        string release = JobScript("release", "Create GitHub release");
        Assert.Contains(NotesCommand + "\n", release, StringComparison.Ordinal);
        Assert.Contains("--notes-file \"$RUNNER_TEMP/release-notes.md\" --generate-notes", release, StringComparison.Ordinal);
        Assert.True(
            release.IndexOf(NotesCommand, StringComparison.Ordinal) < release.IndexOf("gh release create", StringComparison.Ordinal),
            "the notes are written before the release is created");
        Assert.False(File.Exists(Path.Combine(RepoRoot, ".github", "release-notes-header.md")));

        string source = ScriptSource("release-notes.sh");
        string code = CodeLines(source);
        Assert.StartsWith("#!/bin/sh\n", source, StringComparison.Ordinal);
        Assert.Contains("set -eu\n", code, StringComparison.Ordinal);
        Assert.DoesNotContain("eval", code, StringComparison.Ordinal);
        Assert.DoesNotContain("sh -c", code, StringComparison.Ordinal);
        Assert.DoesNotContain("set -x", code, StringComparison.Ordinal);
        Assert.DoesNotContain("${{", source, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", source, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, Regex.Matches(code, @"cat <<'NOTES'").Count);
        Assert.Equal(3, Regex.Matches(code, @"<<").Count);

        // No argument at all is refused as well.
        if (!OperatingSystem.IsWindows())
        {
            string folder = NewTempFolder();
            try
            {
                ScriptResult none = await RunBash(folder, [Path.Combine(RepoRoot, ".github", "scripts", "release-notes.sh")]);
                Assert.NotEqual(0, none.Code);
                Assert.Equal(string.Empty, none.Out);
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    // 146 AC-1: the macOS job's first script fails unless the switch is empty, off or on (exact case).
    [Theory]
    [InlineData("", true)]
    [InlineData("off", true)]
    [InlineData("on", true)]
    [InlineData("ON", false)]
    [InlineData("On", false)]
    [InlineData("true", false)]
    [InlineData("on ", false)]
    [InlineData("onn", false)]
    [InlineData("$(touch MARKER)", false)]
    public async Task MacCheckVersion_AcceptsOnlyEmptyOffOrOn(string value, bool accepted)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            ScriptResult result = await RunMac(
                folder,
                JobScript("desktop-macos", "Check version"),
                new Dictionary<string, string> { ["VERSION"] = "1.2.3", ["TAG"] = "v1.2.3", ["MACOS_SIGNING"] = value });

            Assert.Equal(accepted, result.Code == 0);
            Assert.Equal(accepted ? string.Empty : "MACOS_SIGNING must be empty, 'off' or 'on'\n", result.Err);
            Assert.Equal(string.Empty, result.Out);
            Assert.Empty(StubLog(folder));
            Assert.DoesNotContain("MARKER", result.FilesCreated);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 146 AC-8: with signing on each architecture goes through macos-app.sh, macos-sign.sh and macos-notarize.sh, in
    // that order, to the same asset name, and the Upload step is the same script as with signing off.
    [Fact]
    public void MacJob_SignedPath_BundlesSignsNotarizesAndUploadsTheSameNames()
    {
        string[] lines = Lines(JobScript("desktop-macos", SigningStep));
        string[] expected =
        [
            "for RID in osx-arm64 osx-x64; do",
            "APP=\"app/$RID/Context.app\"",
            "sh .github/scripts/macos-app.sh \"publish/$RID\" \"$VERSION\" \"app/$RID\" || fail bundle \"$RID\"",
            "sh .github/scripts/macos-update-pack.sh add \"$RID\" \"$VERSION\" \"updater/$RID\" \"$APP\" || fail bundle \"$RID\"",
            "sh .github/scripts/macos-sign.sh \"$APP\" \"$IDENTITY\" .github/scripts/macos-entitlements.plist || CODE=\"$?\"",
            "sh .github/scripts/macos-notarize.sh \"$APP\" \"Context-$VERSION-$RID.zip\" \"$P8\" \"$NOTARY_KEY_ID\" \"$NOTARY_ISSUER_ID\" || CODE=\"$?\"",
            "done",
        ];
        int at = -1;
        foreach (string line in expected)
        {
            int next = Array.IndexOf(lines, line, at + 1);
            Assert.True(next > at, "'" + line + "' is missing or out of order");
            at = next;
        }

        Assert.Equal("done", lines[^1]);
        string script = JobScript("desktop-macos", SigningStep);
        Assert.DoesNotContain(lines, line => line.StartsWith("codesign ", StringComparison.Ordinal));
        // No ad-hoc identity ("-s -" followed by a space or the line end; "-s -k" is the keychain call's own option).
        Assert.DoesNotMatch(@"-s -(\s|$)", script);
        Assert.DoesNotContain("--deep", script, StringComparison.Ordinal);
        Assert.DoesNotContain("set -x", script, StringComparison.Ordinal);
        Assert.DoesNotContain("gh ", script, StringComparison.Ordinal);
        Assert.Contains("umask 077\n", script, StringComparison.Ordinal);
        // The tight umask ends before the first bundle is built.
        Assert.True(
            script.IndexOf("umask \"$UMASK_BEFORE\"\n", StringComparison.Ordinal) > script.IndexOf("umask 077\n", StringComparison.Ordinal)
            && script.IndexOf("umask \"$UMASK_BEFORE\"\n", StringComparison.Ordinal) < script.IndexOf("macos-app.sh", StringComparison.Ordinal),
            "the umask is not put back before macos-app.sh");
        Assert.Contains("trap cleanup EXIT\n", script, StringComparison.Ordinal);
        Assert.Equal(
            MacUploadLines,
            Lines(JobScript("desktop-macos", "Upload")));
        Assert.Equal("Upload", MacStepNames[^1]);
    }

    // 146 AC-5: the entitlements file holds exactly one key, allow-jit = true.
    [Fact]
    public void Entitlements_HoldOnlyAllowJit()
    {
        string path = Path.Combine(RepoRoot, ".github", "scripts", "macos-entitlements.plist");
        XmlReaderSettings settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using XmlReader reader = XmlReader.Create(path, settings);
        XElement root = XDocument.Load(reader).Root!;

        Assert.Equal("plist", root.Name.LocalName);
        XElement dict = Assert.Single(root.Elements());
        Assert.Equal("dict", dict.Name.LocalName);
        List<XElement> children = [.. dict.Elements()];
        Assert.Equal(["key", "true"], children.Select(child => child.Name.LocalName));
        Assert.Equal("com.apple.security.cs.allow-jit", children[0].Value);
    }

    // 146 AC-4: every file under Contents/MacOS except the main executable, then the main executable, then the
    // bundle, each with the hardened-runtime options and the identity; never --deep or "-" when signing; then verify.
    [Fact]
    public async Task MacSignScript_SignsInsideOut_ThenVerifies()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            WriteApp(folder);

            ScriptResult result = await RunMac(folder, SignCall("out/Context.app", SigningIdentity, "ent.plist"));

            Assert.True(result.Code == 0, "exit " + result.Code + ": " + result.Err);
            string sign = "codesign --force --timestamp --options runtime --entitlements ent.plist -s " + SigningIdentity + " ";
            string macos = "out/Context.app/Contents/MacOS/";
            Assert.Equal(
                [
                    sign + macos + "Assets/Context.icns " + macos + "Context.Desktop.dll",
                    sign + macos + "Context.Desktop",
                    sign + "out/Context.app",
                    "codesign --verify --deep --strict out/Context.app",
                ],
                MacLog(folder));
            Assert.Equal(string.Empty, result.Err);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 146 AC-4: a wrong argument count, the ad-hoc identity, a missing bundle or entitlements file: no codesign call.
    [Theory]
    [InlineData("no arguments")]
    [InlineData("two arguments")]
    [InlineData("four arguments")]
    [InlineData("ad-hoc identity")]
    [InlineData("option as identity")]
    [InlineData("empty identity")]
    [InlineData("no bundle")]
    [InlineData("no main executable")]
    [InlineData("no entitlements")]
    public async Task MacSignScript_Refuses_WithoutCallingCodesign(string change)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            WriteApp(folder);
            string app = "out/Context.app";
            if (change == "no bundle")
            {
                Directory.Delete(Path.Combine(folder, "out"), recursive: true);
            }
            else if (change == "no main executable")
            {
                File.Delete(Path.Combine(folder, "out", "Context.app", "Contents", "MacOS", "Context.Desktop"));
            }
            else if (change == "no entitlements")
            {
                File.Delete(Path.Combine(folder, "ent.plist"));
            }

            string[] arguments = change switch
            {
                "no arguments" => [],
                "two arguments" => [app, SigningIdentity],
                "four arguments" => [app, SigningIdentity, "ent.plist", "extra"],
                "ad-hoc identity" => [app, "-", "ent.plist"],
                "option as identity" => [app, "--deep", "ent.plist"],
                "empty identity" => [app, string.Empty, "ent.plist"],
                _ => [app, SigningIdentity, "ent.plist"],
            };
            SortedDictionary<string, DateTime> before = Listing(folder);

            ScriptResult result = await RunMac(folder, [MacScript("macos-sign.sh"), .. arguments]);

            Assert.Equal(1, result.Code);
            Assert.Equal(string.Empty, result.Out);
            Assert.Single(result.Err.TrimEnd('\n').Split('\n'));
            Assert.Empty(MacLog(folder));
            Assert.Equal(before, WithoutStubs(Listing(folder)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 146 AC-3, AC-4: a failed codesign call stops the script: exit 2 while signing (nothing later is signed), exit 3
    // when the verification fails.
    [Theory]
    [InlineData("codesign --force*Context.Desktop.dll*", 2, 1)]
    [InlineData("codesign --force*/Context.Desktop", 2, 2)]
    [InlineData("codesign --force*/Context.app", 2, 3)]
    [InlineData("codesign --verify*", 3, 4)]
    public async Task MacSignScript_StopsAtTheFirstFailedCall(string fail, int code, int calls)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            WriteApp(folder);

            ScriptResult result = await RunMac(
                folder,
                SignCall("out/Context.app", SigningIdentity, "ent.plist"),
                new Dictionary<string, string> { ["STUB_FAIL"] = fail });

            Assert.Equal(code, result.Code);
            Assert.Equal(calls, MacLog(folder).Count);
            Assert.Contains("macos-sign.sh: ", result.Err, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 146 AC-7: zip, submit and wait, staple, validate, assess, then the final zip again from the stapled app.
    [Fact]
    public async Task MacNotarizeScript_SubmitsStaplesAssesses_ThenWritesTheZip()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            WriteApp(folder);
            File.WriteAllText(Path.Combine(folder, "key.p8"), NotaryKey);

            ScriptResult result = await RunMac(
                folder, NotarizeCall("out/Context.app", "zips/Context-1.2.3-osx-arm64.zip", "key.p8", NotaryKeyId, NotaryIssuer));

            Assert.True(result.Code == 0, "exit " + result.Code + ": " + result.Err);
            Assert.Equal(
                [
                    "ditto -c -k --keepParent out/Context.app zips/notarize.X/submit.zip",
                    "xcrun notarytool submit zips/notarize.X/submit.zip --key key.p8 --key-id " + NotaryKeyId + " --issuer "
                        + NotaryIssuer + " --wait",
                    "xcrun stapler staple out/Context.app",
                    "xcrun stapler validate out/Context.app",
                    "spctl --assess --type execute out/Context.app",
                    "ditto -c -k --keepParent out/Context.app zips/notarize.X/final.zip",
                ],
                MacLog(folder).Where(line => !line.StartsWith("p8 ", StringComparison.Ordinal)));
            // Only the final zip is left next to it, and the key never reaches the output.
            Assert.Equal(["Context-1.2.3-osx-arm64.zip"], Entries(Path.Combine(folder, "zips")));
            Assert.Contains("status: Accepted", result.Out, StringComparison.Ordinal);
            Assert.DoesNotContain(NotaryKey, result.Out + result.Err, StringComparison.Ordinal);
            Assert.Equal(string.Empty, result.Err);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 146 AC-3, AC-7: any failed step (also exit code 0 with the status Invalid) exits non-zero with the stage's
    // code, calls nothing after it and leaves no file at the zip's name.
    [Theory]
    [InlineData("ditto*submit.zip", false, 2, 1)]
    [InlineData("xcrun notarytool*", false, 2, 2)]
    [InlineData("", true, 2, 2)]
    [InlineData("xcrun stapler staple*", false, 3, 3)]
    [InlineData("xcrun stapler validate*", false, 3, 4)]
    [InlineData("spctl*", false, 4, 5)]
    [InlineData("ditto*final.zip", false, 5, 6)]
    public async Task MacNotarizeScript_FailedStep_LeavesNoZip(string fail, bool invalid, int code, int calls)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            WriteApp(folder);
            File.WriteAllText(Path.Combine(folder, "key.p8"), NotaryKey);
            Dictionary<string, string> environment = [];
            if (fail.Length > 0)
            {
                environment["STUB_FAIL"] = fail;
            }

            if (invalid)
            {
                environment["STUB_INVALID_AT"] = "0";
            }

            ScriptResult result = await RunMac(
                folder,
                NotarizeCall("out/Context.app", "zips/Context-1.2.3-osx-arm64.zip", "key.p8", NotaryKeyId, NotaryIssuer),
                environment);

            Assert.Equal(code, result.Code);
            Assert.Equal(calls, MacLog(folder).Count(line => !line.StartsWith("p8 ", StringComparison.Ordinal)));
            Assert.Empty(Entries(Path.Combine(folder, "zips")));
            Assert.Contains("macos-notarize.sh: ", result.Err, StringComparison.Ordinal);
            Assert.DoesNotContain(NotaryKey, result.Out + result.Err, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 146 AC-7: a wrong or missing argument is refused before anything is created or called.
    [Theory]
    [InlineData("no arguments")]
    [InlineData("four arguments")]
    [InlineData("six arguments")]
    [InlineData("empty key id")]
    [InlineData("empty issuer")]
    [InlineData("no bundle")]
    [InlineData("no key file")]
    [InlineData("zip already there")]
    public async Task MacNotarizeScript_Refuses_BeforeAnythingIsCreated(string change)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            WriteApp(folder);
            string app = "out/Context.app";
            string zip = "zips/x.zip";
            if (change != "no key file")
            {
                File.WriteAllText(Path.Combine(folder, "key.p8"), NotaryKey);
            }

            if (change == "no bundle")
            {
                Directory.Delete(Path.Combine(folder, "out"), recursive: true);
            }
            else if (change == "zip already there")
            {
                File.WriteAllText(Path.Combine(folder, "zips", "x.zip"), "old");
            }

            string[] arguments = change switch
            {
                "no arguments" => [],
                "four arguments" => [app, zip, "key.p8", NotaryKeyId],
                "six arguments" => [app, zip, "key.p8", NotaryKeyId, NotaryIssuer, "extra"],
                "empty key id" => [app, zip, "key.p8", string.Empty, NotaryIssuer],
                "empty issuer" => [app, zip, "key.p8", NotaryKeyId, string.Empty],
                _ => [app, zip, "key.p8", NotaryKeyId, NotaryIssuer],
            };
            SortedDictionary<string, DateTime> before = Listing(folder);

            ScriptResult result = await RunMac(folder, [MacScript("macos-notarize.sh"), .. arguments]);

            Assert.Equal(1, result.Code);
            Assert.Equal(string.Empty, result.Out);
            Assert.Single(result.Err.TrimEnd('\n').Split('\n'));
            Assert.Empty(MacLog(folder));
            Assert.Equal(before, WithoutStubs(Listing(folder)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 146 AC-4, AC-7: both scripts are POSIX sh in the style of macos-app.sh and never evaluate an argument.
    [Theory]
    [InlineData("macos-sign.sh")]
    [InlineData("macos-notarize.sh")]
    public void MacSigningScripts_EvaluateNothing(string script)
    {
        string source = ScriptSource(script);
        string code = CodeLines(source);

        Assert.StartsWith("#!/bin/sh\n", source, StringComparison.Ordinal);
        Assert.Contains("set -eu\n", code, StringComparison.Ordinal);
        Assert.DoesNotContain("eval", code, StringComparison.Ordinal);
        Assert.DoesNotContain("sh -c", code, StringComparison.Ordinal);
        Assert.DoesNotContain("set -x", code, StringComparison.Ordinal);
        Assert.DoesNotContain("curl", code, StringComparison.Ordinal);
        Assert.DoesNotContain("-s -", code, StringComparison.Ordinal);
        Assert.DoesNotContain("gh ", code, StringComparison.Ordinal);
        if (script == "macos-sign.sh")
        {
            // --deep only verifies; the three signing calls never have it.
            Assert.Equal("\"$CODESIGN\" --verify --deep --strict \"$app\"", Assert.Single(
                Lines(source), line => line.Contains("--deep", StringComparison.Ordinal))
                .Replace("if ! ", string.Empty, StringComparison.Ordinal)
                .Replace("; then", string.Empty, StringComparison.Ordinal));
            Assert.Equal(
                3,
                Regex.Matches(code, Regex.Escape(
                    "\"$CODESIGN\" --force --timestamp --options runtime --entitlements \"$entitlements\" -s \"$identity\"")).Count);
        }
    }

    // 885 AC-2, AC-4: the signed path calls every tool through its variable. Each source has exactly one assignment
    // per tool it uses, defaulting to the tool's absolute system path when unset or empty, and calls none of the five
    // tools by bare name (comments, the -T /usr/bin/codesign argument and the assignments don't count).
    [Theory]
    [InlineData("macos-sign.sh", "codesign")]
    [InlineData("macos-notarize.sh", "ditto,xcrun,spctl")]
    [InlineData("step", "security")]
    public void SignedPath_CallsEveryToolThroughItsVariable(string source, string tools)
    {
        string code = source == "step" ? CodeLines(JobScript("desktop-macos", SigningStep)) : CodeLines(ScriptSource(source));
        string[] lines = code.Split('\n');

        foreach (string tool in tools.Split(','))
        {
            string variable = tool.ToUpperInvariant();
            string path = MacSigningTools.Single(entry => entry.Tool == tool).Path;
            Assert.Equal(
                variable + "=\"${" + variable + ":-" + path + "}\"",
                Assert.Single(lines, line => line.TrimStart().StartsWith(variable + "=", StringComparison.Ordinal)).Trim());
            Assert.Contains("\"$" + variable + "\" ", code, StringComparison.Ordinal);
        }

        // The other tools' variables are assigned in their own source only.
        foreach ((string tool, _) in MacSigningTools.Where(entry => !tools.Split(',').Contains(entry.Tool)))
        {
            Assert.DoesNotContain(lines, line => line.TrimStart().StartsWith(tool.ToUpperInvariant() + "=", StringComparison.Ordinal));
        }

        // A bare name: not part of a path, a variable or a longer word, at a line start, after -exec, $(, !, && or ||.
        Regex bare = new Regex(@"(?<![\w/$.""-])(codesign|security|xcrun|spctl|ditto)(?=[\s)]|$)");
        Assert.All(lines, line => Assert.DoesNotMatch(bare, line));
    }

    // 885 AC-5, AC-7: with the variables at the stubs and shadowing tools of the same five names first on PATH (each
    // logs "shadow <name>" and exits 1), the signing step and both scripts succeed and log exactly the calls of a run
    // without the shadows, no shadow line, and no secret value in the output.
    [Theory]
    [InlineData("step 1.2.3")]
    [InlineData("step 1.2.4-develop.7")]
    [InlineData("sign")]
    [InlineData("notarize")]
    public async Task SignedPath_IgnoresShadowToolsOnPath(string run)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string plain = NewTempFolder();
        string shadowed = NewTempFolder();
        try
        {
            ScriptResult expected = await RunSignedPath(plain, run, shadow: false);
            ScriptResult result = await RunSignedPath(shadowed, run, shadow: true);

            Assert.True(expected.Code == 0, "exit " + expected.Code + ": " + expected.Err);
            Assert.True(result.Code == 0, "exit " + result.Code + ": " + result.Err);
            List<string> log = MacLog(shadowed);
            Assert.NotEmpty(log);
            Assert.Equal(MacLog(plain), log);
            Assert.DoesNotContain(log, line => line.StartsWith("shadow", StringComparison.Ordinal));
            Assert.Equal(expected.Out, result.Out);
            AssertNoSecret(expected);
            AssertNoSecret(result);
        }
        finally
        {
            Directory.Delete(plain, recursive: true);
            Directory.Delete(shadowed, recursive: true);
        }
    }

    // 885 AC-7: every RunMac run points all five variables at the stub files, so no test reaches a real signing tool.
    [Fact]
    public async Task RunMac_PointsEveryToolVariableAtItsStub()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            ScriptResult result = await RunMac(
                folder, "printf '%s\\n' \"$CODESIGN\" \"$SECURITY\" \"$XCRUN\" \"$SPCTL\" \"$DITTO\"\n");

            Assert.True(result.Code == 0, "exit " + result.Code + ": " + result.Err);
            string bin = Path.Combine(folder, "stub-bin");
            Assert.Equal(
                string.Concat(MacSigningTools.Select(entry => Path.Combine(bin, entry.Tool) + "\n")), result.Out);
            Assert.All(MacSigningTools, entry => Assert.True(File.Exists(Path.Combine(bin, entry.Tool)), entry.Tool));
            Assert.Empty(StubLog(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 146 AC-3, AC-6, AC-8: the signing step with every secret set: a new keychain under $RUNNER_TEMP with a random
    // password, the decoded .p12 and the .p8 readable only by the user, the one Developer ID identity by its hash,
    // then per architecture bundle, sign, notarize; both zips at their asset names; keychain and key files removed;
    // no secret value in the output.
    [Theory]
    [InlineData("1.2.3")]
    [InlineData("1.2.4-develop.7")]
    public async Task SigningStep_SignsAndNotarizesBothArchitectures_AndCleansUp(string version)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            ScriptResult result = await RunSigningStep(folder, version);

            Assert.True(result.Code == 0, "exit " + result.Code + ": " + result.Err);
            string keychain = "runner-temp/macos-signing.X/signing.keychain-db";
            List<string> expected =
            [
                "security create-keychain -p <random> " + keychain,
                "security set-keychain-settings -lut 21600 " + keychain,
                "security unlock-keychain -p <random> " + keychain,
                "security import runner-temp/macos-signing.X/certificate.p12 -k " + keychain + " -f pkcs12 -P "
                    + CertificatePassword + " -T /usr/bin/codesign",
                "p12 -rw------- " + CertificateBytes,
                "security set-key-partition-list -S apple-tool:,apple: -s -k <random> " + keychain,
                "security list-keychains -d user -s " + keychain,
                "security find-identity -v -p codesigning " + keychain,
            ];
            foreach (string rid in new[] { "osx-arm64", "osx-x64" })
            {
                string app = "app/" + rid + "/Context.app";
                string macos = app + "/Contents/MacOS/";
                // 800 AC-7, 1099 AC-4: the bundle holds the updater before it is signed; its link is no regular file.
                string updater = " " + macos + "UpdateMac";
                string sign = "codesign --force --timestamp --options runtime --entitlements"
                    + " .github/scripts/macos-entitlements.plist -s " + SigningIdentity + " ";
                expected.AddRange(
                [
                    sign + macos + "Assets/Context.icns " + macos + "Context.Desktop.dll" + updater,
                    sign + macos + "Context.Desktop",
                    sign + app,
                    "codesign --verify --deep --strict " + app,
                    "ditto -c -k --keepParent " + app + " ./notarize.X/submit.zip",
                    "xcrun notarytool submit ./notarize.X/submit.zip --key runner-temp/macos-signing.X/notary-key.p8 --key-id "
                        + NotaryKeyId + " --issuer " + NotaryIssuer + " --wait",
                    "p8 -rw------- " + NotaryKey,
                    "xcrun stapler staple " + app,
                    "xcrun stapler validate " + app,
                    "spctl --assess --type execute " + app,
                    "ditto -c -k --keepParent " + app + " ./notarize.X/final.zip",
                ]);
            }

            expected.Add("security delete-keychain " + keychain);
            Assert.Equal(expected, MacLog(folder));

            // AC-8: the same two asset names as the ad-hoc path, each written from its own stapled app.
            foreach (string rid in new[] { "osx-arm64", "osx-x64" })
            {
                Assert.Equal(
                    "zip of app/" + rid + "/Context.app\n",
                    File.ReadAllText(Path.Combine(folder, "Context-" + version + "-" + rid + ".zip")));
            }

            Assert.DoesNotContain(result.FilesCreated, name => name.StartsWith("notarize.", StringComparison.Ordinal));
            // AC-6: the keychain, the .p12 and the .p8 are gone.
            Assert.Empty(Entries(Path.Combine(folder, "runner-temp")));
            AssertNoSecret(result);
            // The random keychain password is 48 hex characters, new on every run.
            Assert.Matches("^security create-keychain -p [0-9a-f]{48} ", StubLog(folder)[0]);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 146 AC-6, AC-8 (round 1 security 1): the umask that keeps the key files private does not reach the bundle. Under
    // the runner's usual umask the signed Context.app has the same modes as the ad-hoc one (everyone can read and
    // run it), while the .p12 and the .p8 stay readable only by the user.
    [Fact]
    public async Task SigningStep_ShippedAppKeepsTheAdHocModes_AndTheKeyFilesStayPrivate()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string signed = NewTempFolder();
        string adHoc = NewTempFolder();
        try
        {
            Dictionary<string, List<string>> modes = [];
            foreach ((string folder, string step) in new[] { (signed, SigningStep), (adHoc, AdHocStep) })
            {
                ScriptResult result = await RunSigningStep(folder, "1.2.3", step: step, prefix: "umask 022\n");

                Assert.True(result.Code == 0, "exit " + result.Code + ": " + result.Err);
                List<string> found = [];
                foreach (string rid in new[] { "osx-arm64", "osx-x64" })
                {
                    string app = Path.Combine(folder, "app", rid, "Context.app");
                    foreach (string path in new[]
                    {
                        app,
                        Path.Combine(app, "Contents"),
                        Path.Combine(app, "Contents", "MacOS"),
                        Path.Combine(app, "Contents", "MacOS", "Context.Desktop"),
                        Path.Combine(app, "Contents", "MacOS", "Context.Desktop.dll"),
                        Path.Combine(app, "Contents", "MacOS", "wwwroot", "editor", "editor.js"),
                        Path.Combine(app, "Contents", "Info.plist"),
                    })
                    {
                        found.Add(Path.GetRelativePath(folder, path) + " " + Convert.ToString((int)File.GetUnixFileMode(path), 8));
                    }
                }

                modes[step] = found;
            }

            Assert.Equal(modes[AdHocStep], modes[SigningStep]);
            Assert.Contains("app/osx-arm64/Context.app 755", modes[SigningStep]);
            Assert.Contains("app/osx-arm64/Context.app/Contents/MacOS/Context.Desktop 755", modes[SigningStep]);
            Assert.Contains("app/osx-x64/Context.app/Contents/MacOS/Context.Desktop.dll 644", modes[SigningStep]);
            Assert.Contains("app/osx-x64/Context.app/Contents/Info.plist 644", modes[SigningStep]);
            List<string> log = MacLog(signed);
            Assert.Contains("p12 -rw------- " + CertificateBytes, log);
            Assert.Equal(2, log.Count(line => line == "p8 -rw------- " + NotaryKey));
        }
        finally
        {
            Directory.Delete(signed, recursive: true);
            Directory.Delete(adHoc, recursive: true);
        }
    }

    // 146 AC-3: a missing or empty secret fails the step before any tool is called, with one stderr line that names
    // the variable; nothing is bundled, zipped or left under $RUNNER_TEMP.
    [Theory]
    [InlineData("MACOS_CERTIFICATE_P12", false)]
    [InlineData("MACOS_CERTIFICATE_P12", true)]
    [InlineData("MACOS_CERTIFICATE_PASSWORD", false)]
    [InlineData("MACOS_CERTIFICATE_PASSWORD", true)]
    [InlineData("NOTARY_KEY_P8", false)]
    [InlineData("NOTARY_KEY_P8", true)]
    [InlineData("NOTARY_KEY_ID", false)]
    [InlineData("NOTARY_KEY_ID", true)]
    [InlineData("NOTARY_ISSUER_ID", false)]
    [InlineData("NOTARY_ISSUER_ID", true)]
    public async Task SigningStep_MissingSecret_FailsBeforeAnyTool(string name, bool empty)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            ScriptResult result = await RunSigningStep(
                folder, "1.2.3", new Dictionary<string, string?> { [name] = empty ? string.Empty : null });

            Assert.NotEqual(0, result.Code);
            Assert.Equal(name + " is not set; nothing was signed\n", result.Err);
            Assert.Equal(string.Empty, result.Out);
            Assert.Empty(MacLog(folder));
            Assert.Empty(Entries(Path.Combine(folder, "runner-temp")));
            Assert.DoesNotContain("app", result.FilesCreated);
            Assert.DoesNotContain(result.FilesCreated, file => file.EndsWith(".zip", StringComparison.Ordinal));
            AssertNoSecret(result);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 146 AC-3, AC-6: a failed tool, a notarization that is not Accepted or a certificate without exactly one
    // Developer ID Application identity fails the step with one line of its own naming the stage and the
    // architecture; no file at the failing architecture's asset name, the later architecture is not started,
    // nothing falls back to ad-hoc, and the keychain and key files are removed all the same.
    [Theory]
    [InlineData("security create-keychain*", 0, "", "import", "")]
    [InlineData("security import*", 0, "", "import", "")]
    [InlineData("security set-key-partition-list*", 0, "", "import", "")]
    [InlineData("security find-identity*", 0, "", "import", "")]
    [InlineData("", 0, "no identity", "import", "")]
    [InlineData("", 0, "two identities", "import", "")]
    [InlineData("", 0, "other identity", "import", "")]
    [InlineData("codesign --force*", 0, "", "sign", "osx-arm64")]
    [InlineData("codesign --force*", 2, "", "sign", "osx-arm64")]
    [InlineData("codesign --force*", 3, "", "sign", "osx-x64")]
    [InlineData("codesign --verify*", 0, "", "verify", "osx-arm64")]
    [InlineData("codesign --verify*", 1, "", "verify", "osx-x64")]
    [InlineData("xcrun notarytool*", 0, "", "notarize", "osx-arm64")]
    [InlineData("xcrun notarytool*", 1, "", "notarize", "osx-x64")]
    [InlineData("", 0, "invalid 0", "notarize", "osx-arm64")]
    [InlineData("", 0, "invalid 1", "notarize", "osx-x64")]
    [InlineData("xcrun stapler staple*", 0, "", "staple", "osx-arm64")]
    [InlineData("xcrun stapler staple*", 1, "", "staple", "osx-x64")]
    [InlineData("xcrun stapler validate*", 1, "", "staple", "osx-x64")]
    [InlineData("spctl*", 0, "", "assess", "osx-arm64")]
    [InlineData("spctl*", 1, "", "assess", "osx-x64")]
    [InlineData("ditto*final.zip", 1, "", "notarize", "osx-x64")]
    public async Task SigningStep_FailedStage_FailsClosed(string fail, int skip, string answer, string stage, string rid)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            Dictionary<string, string?> environment = new Dictionary<string, string?>
            {
                ["STUB_FAIL_SKIP"] = skip.ToString(System.Globalization.CultureInfo.InvariantCulture),
            };
            if (fail.Length > 0)
            {
                environment["STUB_FAIL"] = fail;
            }

            if (answer.StartsWith("invalid ", StringComparison.Ordinal))
            {
                environment["STUB_INVALID_AT"] = answer["invalid ".Length..];
            }

            string identity = "  1) " + SigningIdentity + " \"Developer ID Application: Example (TEAM123456)\"\n";
            string? identities = answer switch
            {
                "no identity" => "     0 valid identities found\n",
                "two identities" => identity
                    + "  2) 89ABCDEF0123456789ABCDEF0123456789ABCDEF \"Developer ID Application: Other (TEAM654321)\"\n"
                    + "     2 valid identities found\n",
                "other identity" => "  1) " + SigningIdentity + " \"Apple Development: Example (TEAM123456)\"\n"
                    + "     1 valid identities found\n",
                _ => null,
            };

            ScriptResult result = await RunSigningStep(folder, "1.2.3", environment, identities);

            Assert.NotEqual(0, result.Code);
            string where = rid.Length > 0 ? rid : "before any architecture";
            Assert.Equal(
                ["macOS signing failed: " + stage + " (" + where + "); nothing is uploaded"],
                result.Err.Split('\n').Where(line => line.StartsWith("macOS signing failed", StringComparison.Ordinal)));

            List<string> log = MacLog(folder);
            // No file at the failing architecture's asset name, and the later architecture was not started.
            if (rid != "osx-x64")
            {
                Assert.DoesNotContain(result.FilesCreated, file => file.EndsWith(".zip", StringComparison.Ordinal));
                Assert.DoesNotContain(log, line => line.Contains("osx-x64", StringComparison.Ordinal));
                Assert.False(Directory.Exists(Path.Combine(folder, "app", "osx-x64")));
            }
            else
            {
                // The finished arm64 zip may remain; it is never uploaded because the step failed.
                Assert.Equal(
                    ["Context-1.2.3-osx-arm64.zip"],
                    result.FilesCreated.Where(file => file.EndsWith(".zip", StringComparison.Ordinal)));
            }

            if (rid.Length == 0)
            {
                Assert.False(Directory.Exists(Path.Combine(folder, "app")));
                Assert.DoesNotContain(log, line => line.StartsWith("codesign", StringComparison.Ordinal));
            }

            // Nothing falls back to ad-hoc, and signing never uses --deep.
            Assert.All(log.Where(line => line.StartsWith("codesign --force", StringComparison.Ordinal)), line =>
            {
                Assert.DoesNotContain(" -s - ", line, StringComparison.Ordinal);
                Assert.DoesNotContain("--deep", line, StringComparison.Ordinal);
                Assert.Contains(" -s " + SigningIdentity + " ", line, StringComparison.Ordinal);
            });
            Assert.DoesNotContain(result.FilesCreated, name => name.StartsWith("notarize.", StringComparison.Ordinal));
            // The trap ran: the keychain, the .p12 and the .p8 are gone.
            Assert.Equal("security delete-keychain runner-temp/macos-signing.X/signing.keychain-db", log[^1]);
            Assert.Empty(Entries(Path.Combine(folder, "runner-temp")));
            AssertNoSecret(result);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 146 AC-3, 800 AC-8: Pack the updates and Upload follow the signing step and have no if:, so a failed step skips them.
    [Fact]
    public void UploadStep_RunsOnlyAfterTheBundleStepsSucceeded()
    {
        List<YamlMapping> steps = JobSteps(WorkflowYaml.Parse(ReadWorkflow()), "desktop-macos");
        List<string> names = [.. steps.Select(step => Scalar(step["name"]))];

        Assert.Equal(names.IndexOf(SigningStep) + 1, names.IndexOf(MacPackStep));
        Assert.Equal(names.IndexOf(MacPackStep) + 1, names.IndexOf("Upload"));
        Assert.Equal(names.IndexOf(AdHocStep) + 1, names.IndexOf(SigningStep));
        Assert.All(steps, step => Assert.False(step.ContainsKey("continue-on-error")));
        Assert.False(steps[^1].ContainsKey("if"));
        Assert.DoesNotContain("||", Scalar(steps[^1]["run"]), StringComparison.Ordinal);
    }

    // 800 AC-2, AC-5, AC-7, 1099 AC-4, AC-5: for both kinds of version the three steps, run one after another as the job does, call vpk once per
    // architecture before the signing (for the updater's files) and once after it (for the package), each time with
    // that architecture's own id, runtime and channel. The package comes from the signed bundle without the updater's
    // files, which vpk adds itself; the zipped bundle holds them. Only the package and the feed are kept.
    [Theory]
    [InlineData(AdHocStep, "1.2.4-develop.7", "Context-", "develop-")]
    [InlineData(SigningStep, "1.2.4-develop.7", "Context-", "develop-")]
    [InlineData(AdHocStep, "1.2.3", "Context-stable-", "stable-")]
    [InlineData(SigningStep, "1.2.3", "Context-stable-", "stable-")]
    public async Task MacUpdateSteps_PackEachArchitectureWithItsOwnIdAndChannel(
        string bundleStep, string version, string id, string channel)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        const string PlainFiles =
            "./Info.plist ./MacOS/Assets/Context.icns ./MacOS/Context.Desktop ./MacOS/Context.Desktop.dll"
            + " ./MacOS/wwwroot ./Resources/Context.icns ./Resources/wwwroot/_content/Verdict.DecisionUi/decision.css"
            + " ./Resources/wwwroot/editor/editor.js ./Resources/wwwroot/index.html ";
        const string Work = "runner-temp/macos-update-pack.X/";
        string folder = NewTempFolder();
        try
        {
            ScriptResult parts = await RunSigningStep(folder, version, step: MacPartsStep);

            Assert.True(parts.Code == 0, "exit " + parts.Code + ": " + parts.Err);
            List<string> expected = [];
            foreach (string rid in new[] { "osx-arm64", "osx-x64" })
            {
                expected.AddRange(
                [
                    VpkCall(id + rid, channel + rid, version, rid, Work + "app/Context.app", Work + "out"),
                    "bundle " + PlainFiles,
                    "ditto -x -k " + Work + "out/" + id + rid + "-" + channel + rid + "-Portable.zip " + Work + "portable",
                ]);
                Assert.Equal(
                    ["Contents/MacOS/UpdateMac", "Contents/MacOS/sq.version", "Contents/Resources/sq.version"],
                    RelativeFiles(Path.Combine(folder, "updater", rid)));
            }

            Assert.Equal(expected, MacLog(folder));
            Assert.Empty(Entries(Path.Combine(folder, "runner-temp")));

            ScriptResult bundle = await RunSigningStep(folder, version, step: bundleStep);

            Assert.True(bundle.Code == 0, "exit " + bundle.Code + ": " + bundle.Err);
            foreach (string rid in new[] { "osx-arm64", "osx-x64" })
            {
                string contents = Path.Combine(folder, "app", rid, "Context.app", "Contents");
                Assert.Equal("updater of " + id + rid, File.ReadAllText(Path.Combine(contents, "MacOS", "UpdateMac")));
                Assert.Equal("version of " + id + rid, File.ReadAllText(Path.Combine(contents, "Resources", "sq.version")));
                Assert.Equal("../Resources/sq.version", new FileInfo(Path.Combine(contents, "MacOS", "sq.version")).LinkTarget);
                Assert.Equal(WwwrootLink, new FileInfo(Path.Combine(contents, "MacOS", "wwwroot")).LinkTarget);
                // What codesign would leave: shows below that the package is made from this bundle.
                Directory.CreateDirectory(Path.Combine(contents, "_CodeSignature"));
                File.WriteAllText(Path.Combine(contents, "_CodeSignature", "CodeResources"), "signed " + rid);
            }

            int before = MacLog(folder).Count;
            ScriptResult pack = await RunSigningStep(folder, version, step: MacPackStep);

            Assert.True(pack.Code == 0, "exit " + pack.Code + ": " + pack.Err);
            Assert.Equal(
                new[] { "osx-arm64", "osx-x64" }.SelectMany(rid => new[]
                {
                    VpkCall(id + rid, channel + rid, version, rid, Work + "Context.app", Work + "out"),
                    "bundle " + PlainFiles + "./_CodeSignature/CodeResources ",
                }),
                MacLog(folder).Skip(before));
            Assert.Empty(Entries(Path.Combine(folder, "runner-temp")));
            foreach (string rid in new[] { "osx-arm64", "osx-x64" })
            {
                string updates = Path.Combine(folder, "updates", rid);
                string package = id + rid + "-" + version + "-" + channel + rid + "-full.nupkg";
                string feed = "releases." + channel + rid + ".json";
                Assert.Equal([package, feed], Entries(updates));
                Assert.Equal(
                    "package " + id + rid + " of signed " + rid, File.ReadAllText(Path.Combine(updates, package)));
                Assert.Equal("feed " + channel + rid, File.ReadAllText(Path.Combine(updates, feed)));
                // The bundle that was zipped keeps its updater files.
                Assert.True(File.Exists(Path.Combine(folder, "app", rid, "Context.app", "Contents", "MacOS", "UpdateMac")));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 1099 AC-1, AC-4: the update files of a proper release and of a develop build share no name: no package id (the
    // updater keeps downloads in one folder per id), no channel, no package and no feed, for any architecture, so
    // neither kind of copy ever sees the other's builds.
    [Fact]
    public async Task MacUpdateFiles_OfAReleaseAndADevelopBuild_ShareNoName()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Dictionary<string, List<string>> names = [];
        foreach (string version in new[] { "1.2.3", "1.2.4-develop.7" })
        {
            string folder = NewTempFolder();
            string upload = NewTempFolder();
            try
            {
                foreach (string step in new[] { MacPartsStep, AdHocStep, MacPackStep })
                {
                    ScriptResult result = await RunSigningStep(folder, version, step: step);
                    Assert.True(result.Code == 0, step + " exit " + result.Code + ": " + result.Err);
                }

                List<string> calls =
                    [.. StubLog(folder).Where(line => line.StartsWith("vpk pack ", StringComparison.Ordinal))];
                Assert.Equal(4, calls.Count);
                List<string> made = [.. RelativeFiles(Path.Combine(folder, "updates"))];
                Assert.Equal(4, made.Count);

                // What is packed is exactly what is uploaded.
                ScriptResult uploaded = await RunStep(upload, JobScript("desktop-macos", "Upload"), version);
                Assert.True(uploaded.Code == 0, "exit " + uploaded.Code + ": " + uploaded.Err);
                Assert.Equal(
                    made.Select(name => "updates/" + name).Order(StringComparer.Ordinal),
                    Assert.Single(StubLog(upload)).Split(' ')
                        .Where(word => word.StartsWith("updates/", StringComparison.Ordinal)).Order(StringComparer.Ordinal));

                List<string> found = [.. made.Select(name => name[(name.LastIndexOf('/') + 1)..])];
                foreach (string option in new[] { "--packId", "--channel" })
                {
                    List<string> values =
                        [.. calls.Select(call => Regex.Match(call, option + @" (\S+)").Groups[1].Value).Distinct()];
                    Assert.Equal(2, values.Count);
                    found.AddRange(values);
                }

                Assert.Equal(8, found.Distinct().Count());
                names[version] = found;
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
                Directory.Delete(upload, recursive: true);
            }
        }

        Assert.Empty(names["1.2.3"].Intersect(names["1.2.4-develop.7"], StringComparer.OrdinalIgnoreCase));
        Assert.DoesNotContain(names["1.2.3"], name => name.Contains("develop", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(names["1.2.4-develop.7"], name => name.Contains("stable", StringComparison.OrdinalIgnoreCase));
    }

    // 800 AC-3, AC-5, 1099 AC-2, AC-4, AC-5: the exact upload call: the two zips and the four update files of this kind
    // of version, none of them with a name of the Windows app's files.
    [Theory]
    [InlineData(
        "1.2.3",
        " updates/osx-arm64/Context-stable-osx-arm64-1.2.3-stable-osx-arm64-full.nupkg"
            + " updates/osx-arm64/releases.stable-osx-arm64.json"
            + " updates/osx-x64/Context-stable-osx-x64-1.2.3-stable-osx-x64-full.nupkg"
            + " updates/osx-x64/releases.stable-osx-x64.json")]
    [InlineData(
        "1.2.4-develop.7",
        " updates/osx-arm64/Context-osx-arm64-1.2.4-develop.7-develop-osx-arm64-full.nupkg"
            + " updates/osx-arm64/releases.develop-osx-arm64.json"
            + " updates/osx-x64/Context-osx-x64-1.2.4-develop.7-develop-osx-x64-full.nupkg"
            + " updates/osx-x64/releases.develop-osx-x64.json")]
    public async Task MacUpload_AddsTheUpdateFilesOfItsKindOfVersion(string version, string updates)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            ScriptResult result = await RunStep(folder, JobScript("desktop-macos", "Upload"), version);

            Assert.True(result.Code == 0, "exit " + result.Code + ": " + result.Err);
            string expected = "gh [token] release upload v" + version + " --clobber Context-" + version + "-osx-arm64.zip Context-"
                + version + "-osx-x64.zip" + updates;
            Assert.Equal([expected], StubLog(folder));
            Assert.DoesNotContain("ContextDesktop-", expected, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 800 AC-8, 1099 AC-8: vpk is installed for both kinds of version, at the Velopack package's exact version (the
    // Windows step, which WindowsJob_InstallsVpkAtTheVelopackPackageVersion compares with the project, has the same one).
    [Theory]
    [InlineData("1.2.3")]
    [InlineData("1.2.4-develop.7")]
    public async Task MacJob_InstallsTheSameVpkAsWindows(string version)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            string dotnet = Path.Combine(folder, "stub-bin", "dotnet");
            Directory.CreateDirectory(Path.GetDirectoryName(dotnet)!);
            File.WriteAllText(dotnet, "#!/bin/sh\nprintf 'dotnet %s\\n' \"$*\" >> \"$STUB_LOG\"\n");
            File.SetUnixFileMode(dotnet, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            ScriptResult result = await RunStep(folder, JobScript("desktop-macos", MacVpkStep), version);

            Assert.True(result.Code == 0, "exit " + result.Code + ": " + result.Err);
            Assert.Equal([Assert.Single(Lines(JobScript("desktop-windows", "Install vpk")))], StubLog(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 800 AC-8, AC-13: vpk is only named in steps without any env: (no secret, no token); the signing step runs only the
    // script's add command. No step or script sets the test-feed property.
    [Fact]
    public void MacJob_RunsVpkOnlyInStepsWithoutASecretOrToken()
    {
        List<YamlMapping> steps = JobSteps(WorkflowYaml.Parse(ReadWorkflow()), "desktop-macos");
        List<YamlMapping> packing = [.. steps.Where(step => step.ContainsKey("run")
            && Regex.IsMatch(CodeOnly(Scalar(step["run"])), @"\bvpk\b|macos-update-pack\.sh (?!add )"))];

        Assert.Equal([MacVpkStep, MacPartsStep, MacPackStep], packing.Select(step => Scalar(step["name"])));
        Assert.All(packing, step => Assert.Equal(["name", "run"], Sorted(step.Keys)));
        Assert.All(packing, step => Assert.DoesNotContain("||", Scalar(step["run"]), StringComparison.Ordinal));
        Assert.DoesNotContain("ContextTestUpdateFeed", ReadWorkflow(), StringComparison.Ordinal);
        Assert.All(
            Directory.GetFiles(Path.Combine(RepoRoot, ".github"), "*", SearchOption.AllDirectories),
            file => Assert.DoesNotContain("ContextTestUpdateFeed", File.ReadAllText(file), StringComparison.Ordinal));
    }

    // 800 AC-8: a failing vpk or ditto, or a vpk that leaves out a file, fails its step (so Upload never runs) and
    // leaves nothing for that architecture.
    [Theory]
    [InlineData("1.2.4-develop.7", MacPartsStep, "vpk pack*", 0, "", "")]
    [InlineData("1.2.4-develop.7", MacPartsStep, "vpk pack*", 1, "", "osx-arm64")]
    [InlineData("1.2.4-develop.7", MacPartsStep, "ditto -x*", 0, "", "")]
    [InlineData("1.2.4-develop.7", MacPartsStep, "", 0, "*-Portable.zip", "")]
    [InlineData("1.2.4-develop.7", MacPackStep, "vpk pack*", 0, "", "")]
    [InlineData("1.2.4-develop.7", MacPackStep, "vpk pack*", 1, "", "osx-arm64")]
    [InlineData("1.2.4-develop.7", MacPackStep, "", 0, "*-full.nupkg", "")]
    [InlineData("1.2.4-develop.7", MacPackStep, "", 0, "releases.*.json", "")]
    [InlineData("1.2.3", MacPartsStep, "vpk pack*", 0, "", "")]
    [InlineData("1.2.3", MacPartsStep, "vpk pack*", 1, "", "osx-arm64")]
    [InlineData("1.2.3", MacPartsStep, "ditto -x*", 0, "", "")]
    [InlineData("1.2.3", MacPartsStep, "", 0, "*-Portable.zip", "")]
    [InlineData("1.2.3", MacPackStep, "vpk pack*", 0, "", "")]
    [InlineData("1.2.3", MacPackStep, "vpk pack*", 1, "", "osx-arm64")]
    [InlineData("1.2.3", MacPackStep, "", 0, "*-full.nupkg", "")]
    [InlineData("1.2.3", MacPackStep, "", 0, "releases.*.json", "")]
    public async Task MacUpdateSteps_FailClosed(
        string version, string step, string fail, int skip, string omit, string done)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            if (step == MacPackStep)
            {
                ScriptResult bundle = await RunSigningStep(folder, version, step: AdHocStep);
                Assert.True(bundle.Code == 0, "exit " + bundle.Code + ": " + bundle.Err);
            }

            Dictionary<string, string?> environment = new Dictionary<string, string?>
            {
                ["STUB_FAIL_SKIP"] = skip.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["STUB_VPK_OMIT"] = omit,
            };
            if (fail.Length > 0)
            {
                environment["STUB_FAIL"] = fail;
            }

            ScriptResult result = await RunSigningStep(folder, version, environment, step: step);

            Assert.NotEqual(0, result.Code);
            string output = Path.Combine(folder, step == MacPartsStep ? "updater" : "updates");
            Assert.Equal(done.Length > 0 ? [done] : [], Directory.Exists(output) ? Entries(output) : []);
            Assert.Empty(Entries(Path.Combine(folder, "runner-temp")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // 800 AC-5: a wrong or missing argument is refused before anything is created or called, and is never evaluated.
    [Theory]
    [InlineData("usage")]
    [InlineData("usage", "pack", "osx-arm64", "1.2.4-develop.7", "app/Context.app")]
    [InlineData("usage", "pack", "osx-arm64", "1.2.4-develop.7", "", "to")]
    [InlineData("the command must be", "upload", "osx-arm64", "1.2.4-develop.7", "from", "to")]
    [InlineData("the runtime must be", "pack", "win-x64", "1.2.4-develop.7", "from", "to")]
    [InlineData("the runtime must be", "parts", "$(touch MARKER)", "1.2.4-develop.7", "from", "to")]
    [InlineData("the version is not SemVer", "parts", "osx-x64", "1.2", "from", "to")]
    [InlineData("the version is not SemVer", "parts", "osx-x64", "1.2.4-$(touch MARKER)", "from", "to")]
    [InlineData("the version holds a line break", "parts", "osx-x64", "1.2.4-develop.7\n1.2.3", "from", "to")]
    [InlineData("the bundle has no updater files", "pack", "osx-x64", "1.2.4-develop.7", "from", "to")]
    [InlineData("no updater files in the parts folder", "add", "osx-x64", "1.2.4-develop.7", "from", "to")]
    public async Task MacUpdatePackScript_RefusesWrongArguments(string message, params string[] arguments)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string folder = NewTempFolder();
        try
        {
            ScriptResult result = await RunMac(folder, [MacScript("macos-update-pack.sh"), .. arguments]);

            Assert.Equal(1, result.Code);
            Assert.Contains(message, result.Err, StringComparison.Ordinal);
            Assert.Empty(StubLog(folder));
            Assert.Equal(["stub-bin"], result.FilesCreated);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The one way <c>macos-update-pack.sh</c> calls vpk.</summary>
    private static string VpkCall(string id, string channel, string version, string rid, string bundle, string output) =>
        "vpk pack --skip-updates --packId " + id + " --packVersion " + version + " --packDir " + bundle
            + " --mainExe Context.Desktop --packTitle Context --runtime " + rid + " --channel " + channel
            + " --delta None --noInst --outputDir " + output;

    private const string SigningIdentity = "0123456789ABCDEF0123456789ABCDEF01234567";
    private const string CertificateBytes = "p12-bytes-CERTSECRET";
    private const string CertificatePassword = "p12-password-SECRET";
    private const string NotaryKey = "P8-KEY-TEXT-SECRET";
    private const string NotaryKeyId = "KEYID-SECRET";
    private const string NotaryIssuer = "ISSUER-SECRET";

    /// <summary>The Windows, update and console-tool text every release notes header has (146 AC-9).</summary>
    private static void AssertSharedReleaseNotes(string notes)
    {
        string text = Regex.Replace(notes, @"\s+", " ");
        Assert.Contains("`More info`", text, StringComparison.Ordinal);
        Assert.Contains("`Run anyway`", text, StringComparison.Ordinal);
        Assert.True(
            text.IndexOf("`More info`", StringComparison.Ordinal) < text.IndexOf("`Run anyway`", StringComparison.Ordinal),
            "More info comes before Run anyway");
        Assert.Contains("not signed", text, StringComparison.Ordinal);
        Assert.Contains("Setup.exe", text, StringComparison.Ordinal);
        Assert.Contains("osx-arm64.zip", text, StringComparison.Ordinal);
        Assert.Contains("osx-x64.zip", text, StringComparison.Ordinal);
        Assert.Contains("The installed app keeps itself up to date", text, StringComparison.Ordinal);
        // 800 AC-14, 1099 AC-9: every copy with the updater updates itself, each to its own kind of build, and only the
        // two kinds of copy without it need a manual download.
        Assert.Contains(
            "A copy in your Applications folder updates itself when you close it: a develop copy to develop builds, a"
                + " release copy to releases. An older copy without the updater needs one last manual download: a release"
                + " copy from before releases updated themselves on macOS, or a develop copy from before develop builds did.",
            text,
            StringComparison.Ordinal);
        Assert.DoesNotContain("a release copy does not update itself", text, StringComparison.Ordinal);
        Assert.DoesNotContain("The macOS copy does not update itself", text, StringComparison.Ordinal);
        Assert.Contains(
            "- **Console tool:** `Context.<version>.nupkg` is the .NET tool package (command `context`).",
            text,
            StringComparison.Ordinal);
        // Plain Markdown text for `gh release create --notes-file`: nothing a workflow or a shell would expand.
        Assert.DoesNotContain("${{", text, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", text, StringComparison.OrdinalIgnoreCase);
    }

    private static void AssertNoSecret(ScriptResult result)
    {
        string output = result.Out + result.Err;
        string[] secrets =
        [
            CertificateBytes, Convert.ToBase64String(Encoding.UTF8.GetBytes(CertificateBytes)), CertificatePassword,
            NotaryKey, NotaryKeyId, NotaryIssuer,
        ];
        Assert.All(secrets, secret => Assert.DoesNotContain(secret, output, StringComparison.Ordinal));
    }

    /// <summary>A listing without the stub tools that <see cref="RunMac(string, string[], Dictionary{string, string}?, string?)"/> adds.</summary>
    private static SortedDictionary<string, DateTime> WithoutStubs(SortedDictionary<string, DateTime> listing)
    {
        SortedDictionary<string, DateTime> rest = new SortedDictionary<string, DateTime>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, DateTime> entry in listing)
        {
            if (!entry.Key.StartsWith("stub-bin", StringComparison.Ordinal))
            {
                rest[entry.Key] = entry.Value;
            }
        }

        return rest;
    }

    private static string MacScript(string script) => Path.Combine(RepoRoot, ".github", "scripts", script);

    private static string[] SignCall(string app, string identity, string entitlements) =>
        [MacScript("macos-sign.sh"), app, identity, entitlements];

    private static string[] NotarizeCall(string app, string zip, string key, string keyId, string issuer) =>
        [MacScript("macos-notarize.sh"), app, zip, key, keyId, issuer];

    /// <summary>A stand-in Context.app in <c>out/</c>, an entitlements file and an empty <c>zips/</c> folder.</summary>
    private static void WriteApp(string folder)
    {
        WritePublishFolder(folder);
        string contents = Path.Combine(folder, "out", "Context.app", "Contents");
        Directory.CreateDirectory(contents);
        Directory.Move(Path.Combine(folder, "publish"), Path.Combine(contents, "MacOS"));
        Directory.CreateDirectory(Path.Combine(contents, "Resources"));
        Directory.Move(Path.Combine(contents, "MacOS", "wwwroot"), Path.Combine(contents, "Resources", "wwwroot"));
        File.CreateSymbolicLink(Path.Combine(contents, "MacOS", "wwwroot"), WwwrootLink);
        File.WriteAllText(Path.Combine(contents, "Info.plist"), "<plist/>\n");
        File.WriteAllText(Path.Combine(folder, "ent.plist"), "<plist/>\n");
        Directory.CreateDirectory(Path.Combine(folder, "zips"));
    }

    /// <summary>The three files <c>macos-update-pack.sh parts</c> keeps, in <paramref name="folder"/>.</summary>
    private static void WriteUpdaterParts(string folder)
    {
        string macos = Path.Combine(folder, "Contents", "MacOS");
        string resources = Path.Combine(folder, "Contents", "Resources");
        Directory.CreateDirectory(macos);
        Directory.CreateDirectory(resources);
        File.WriteAllText(Path.Combine(macos, "UpdateMac"), "updater\n");
        File.WriteAllText(Path.Combine(resources, "sq.version"), "version\n");
        File.CreateSymbolicLink(Path.Combine(macos, "sq.version"), "../Resources/sq.version");
    }

    /// <summary>
    /// The stub log without the folder's own path and the random parts (the <c>mktemp</c> suffixes and the keychain
    /// password), and with the files of a several-file <c>codesign</c> call sorted (find gives them in any order).
    /// </summary>
    private static List<string> MacLog(string folder)
    {
        List<string> lines = [];
        foreach (string raw in StubLog(folder))
        {
            string line = raw.Replace(folder + "/", string.Empty, StringComparison.Ordinal);
            line = Regex.Replace(line, @"macos-signing\.[A-Za-z0-9]+", "macos-signing.X");
            line = Regex.Replace(line, @"notarize\.[A-Za-z0-9]+/", "notarize.X/");
            line = Regex.Replace(line, @"macos-update-pack\.[A-Za-z0-9]+", "macos-update-pack.X");
            line = Regex.Replace(line, @" -(p|k) [0-9a-f]{48} ", " -$1 <random> ");
            Match sign = Regex.Match(line, @"^(codesign --force .* -s \S+) (\S+( \S+)+)$");
            if (sign.Success)
            {
                line = sign.Groups[1].Value + " "
                    + string.Join(' ', sign.Groups[2].Value.Split(' ').Order(StringComparer.Ordinal));
            }

            lines.Add(line);
        }

        return lines;
    }

    /// <summary>
    /// Runs the signing step (or <paramref name="step"/>) of the macOS job in <paramref name="folder"/> (a copy of
    /// <c>.github/scripts</c>, a publish folder and the updater's files per architecture, <c>runner-temp/</c> as <c>$RUNNER_TEMP</c>) with every secret set; a <c>null</c> value
    /// in <paramref name="environment"/> removes a variable.
    /// </summary>
    private static async Task<ScriptResult> RunSigningStep(
        string folder, string version, Dictionary<string, string?>? environment = null, string? identities = null,
        string step = SigningStep, string prefix = "")
    {
        string scripts = Path.Combine(folder, ".github", "scripts");
        Directory.CreateDirectory(scripts);
        foreach (string script in Directory.GetFiles(Path.Combine(RepoRoot, ".github", "scripts")))
        {
            File.Copy(script, Path.Combine(scripts, Path.GetFileName(script)), overwrite: true);
        }

        foreach (string rid in new[] { "osx-arm64", "osx-x64" })
        {
            // What the step "Get the updater files" leaves, unless that step already ran here.
            if (step != MacPartsStep && !Directory.Exists(Path.Combine(folder, "updater", rid)))
            {
                WriteUpdaterParts(Path.Combine(folder, "updater", rid));
            }

            if (Directory.Exists(Path.Combine(folder, "publish", rid)))
            {
                continue;
            }

            string scratch = Path.Combine(folder, "scratch");
            WritePublishFolder(scratch);
            Directory.CreateDirectory(Path.Combine(folder, "publish"));
            Directory.Move(Path.Combine(scratch, "publish"), Path.Combine(folder, "publish", rid));
            // As dotnet publish leaves them on the runner: everyone can read and run the executable.
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    Path.Combine(folder, "publish", rid, "Context.Desktop"),
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead
                        | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
            Directory.Delete(scratch);
        }

        Directory.CreateDirectory(Path.Combine(folder, "runner-temp"));
        Dictionary<string, string?> all = new Dictionary<string, string?>
        {
            ["VERSION"] = version,
            ["TAG"] = "v" + version,
            ["MACOS_SIGNING"] = "on",
            ["RUNNER_TEMP"] = Path.Combine(folder, "runner-temp"),
            ["TMPDIR"] = Path.Combine(folder, "runner-temp"),
            ["MACOS_CERTIFICATE_P12"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(CertificateBytes)),
            ["MACOS_CERTIFICATE_PASSWORD"] = CertificatePassword,
            ["NOTARY_KEY_P8"] = NotaryKey,
            ["NOTARY_KEY_ID"] = NotaryKeyId,
            ["NOTARY_ISSUER_ID"] = NotaryIssuer,
        };
        foreach (KeyValuePair<string, string?> variable in environment ?? [])
        {
            all[variable.Key] = variable.Value;
        }

        Dictionary<string, string> set = [];
        foreach (KeyValuePair<string, string?> variable in all)
        {
            if (variable.Value is not null)
            {
                set[variable.Key] = variable.Value;
            }
        }

        return await RunMac(folder, prefix + JobScript("desktop-macos", step), set, identities);
    }

    /// <summary>
    /// Runs the signing step (<c>step &lt;version&gt;</c>), <c>macos-sign.sh</c> (<c>sign</c>) or
    /// <c>macos-notarize.sh</c> (<c>notarize</c>) in <paramref name="folder"/> against the stubs. With
    /// <paramref name="shadow"/>, a <c>shadow-bin</c> folder with a tool of each of the five names comes first on
    /// <c>PATH</c>; each logs <c>shadow &lt;name&gt;</c> to the stub log and exits 1 (885 AC-5).
    /// </summary>
    private static async Task<ScriptResult> RunSignedPath(string folder, string run, bool shadow)
    {
        Dictionary<string, string> environment = [];
        if (shadow)
        {
            string shadowBin = Path.Combine(folder, "shadow-bin");
            Directory.CreateDirectory(shadowBin);
            foreach ((string tool, _) in MacSigningTools)
            {
                string path = Path.Combine(shadowBin, tool);
                File.WriteAllText(path, "#!/bin/sh\nprintf 'shadow %s\\n' \"$(basename \"$0\")\" >> \"$STUB_LOG\"\nexit 1\n");
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }
            }

            environment["PATH"] = shadowBin + ":" + Path.Combine(folder, "stub-bin") + ":"
                + Environment.GetEnvironmentVariable("PATH");
        }

        if (run.StartsWith("step ", StringComparison.Ordinal))
        {
            Dictionary<string, string?> step = [];
            foreach (KeyValuePair<string, string> variable in environment)
            {
                step[variable.Key] = variable.Value;
            }

            return await RunSigningStep(folder, run["step ".Length..], step);
        }

        WriteApp(folder);
        if (run == "sign")
        {
            return await RunMac(folder, SignCall("out/Context.app", SigningIdentity, "ent.plist"), environment);
        }

        File.WriteAllText(Path.Combine(folder, "key.p8"), NotaryKey);
        return await RunMac(
            folder,
            NotarizeCall("out/Context.app", "zips/Context-1.2.3-osx-arm64.zip", "key.p8", NotaryKeyId, NotaryIssuer),
            environment);
    }

    /// <summary>Runs a step's script as the macOS runner does (<c>bash -e</c>) against the stub tools.</summary>
    private static async Task<ScriptResult> RunMac(
        string folder, string script, Dictionary<string, string>? environment = null, string? identities = null)
    {
        string file = Path.Combine(folder, "step.sh");
        File.WriteAllText(file, script);
        return await RunMac(folder, ["--noprofile", "--norc", "-e", file], environment, identities);
    }

    /// <summary>
    /// Runs <c>bash</c> in <paramref name="folder"/> with stub <c>codesign</c>, <c>security</c>, <c>xcrun</c>,
    /// <c>spctl</c> and <c>ditto</c> first on <c>PATH</c> (for the ad-hoc step, which calls them by name) and in
    /// <c>CODESIGN</c>, <c>SECURITY</c>, <c>XCRUN</c>, <c>SPCTL</c> and <c>DITTO</c> (for the signed path, which calls
    /// them only through those variables): no real keychain, certificate, Apple account or network. Each
    /// stub logs its name and arguments to <c>stub.log</c>. A call that matches the glob <c>STUB_FAIL</c> exits 1
    /// (after <c>STUB_FAIL_SKIP</c> matching calls passed); the <c>STUB_INVALID_AT</c>-th <c>notarytool</c> call (from
    /// 0) answers <c>Invalid</c> with exit code 0. <c>security import</c> and <c>notarytool</c> also log the mode and
    /// the text of the key file they were given, <c>find-identity</c> prints <paramref name="identities"/>, and
    /// <c>ditto</c> writes its zip, or for <c>-x</c> a bundle with the updater's files. <c>VPK</c> names a stub too (800):
    /// it logs the files of the bundle it was given and writes a package, a feed and a portable zip, without the one
    /// that matches <c>STUB_VPK_OMIT</c>.
    /// </summary>
    private static async Task<ScriptResult> RunMac(
        string folder, string[] arguments, Dictionary<string, string>? environment = null, string? identities = null)
    {
        string bin = Path.Combine(folder, "stub-bin");
        Directory.CreateDirectory(bin);
        string stub = "#!/bin/sh\n"
            + "name=\"$(basename \"$0\")\"\n"
            + "line=\"$name $*\"\n"
            + "calls=0\n"
            + "if [ -f \"$STUB_LOG\" ]; then calls=\"$(grep -c '^xcrun notarytool ' \"$STUB_LOG\" || true)\"; fi\n"
            + "printf '%s\\n' \"$line\" >> \"$STUB_LOG\"\n"
            + "case \"$line\" in\n"
            + "  $STUB_FAIL)\n"
            + "    seen=0\n"
            + "    if [ -f \"$STUB_HITS\" ]; then seen=\"$(grep -c '' \"$STUB_HITS\" || true)\"; fi\n"
            + "    echo hit >> \"$STUB_HITS\"\n"
            + "    if [ \"$seen\" -ge \"$STUB_FAIL_SKIP\" ]; then echo \"$name: stub failure\" >&2; exit 1; fi\n"
            + "    ;;\n"
            + "esac\n"
            + "case \"$line\" in\n"
            + "  'security create-keychain '*) : > \"$4\" ;;\n"
            + "  'security delete-keychain '*) rm -f \"$2\" ;;\n"
            + "  'security import '*) printf 'p12 %s %s\\n' \"$(ls -ln \"$2\" | cut -c1-10)\" \"$(cat \"$2\")\" >> \"$STUB_LOG\" ;;\n"
            + "  'security find-identity '*) cat \"$STUB_IDENTITIES\" ;;\n"
            + "  'xcrun notarytool submit '*)\n"
            + "    printf 'p8 %s %s\\n' \"$(ls -ln \"$5\" | cut -c1-10)\" \"$(cat \"$5\")\" >> \"$STUB_LOG\"\n"
            + "    status=Accepted\n"
            + "    if [ \"$calls\" -eq \"$STUB_INVALID_AT\" ]; then status=Invalid; fi\n"
            + "    printf 'Current status: In Progress...\\nCurrent status: %s...\\nProcessing complete\\n  id: 0000-1111\\n  status: %s\\n' \"$status\" \"$status\"\n"
            + "    ;;\n"
            + "  'ditto -c -k --keepParent '*)\n"
            + "    if [ ! -d \"$4\" ]; then exit 1; fi\n"
            + "    printf 'zip of %s\\n' \"$4\" > \"$5\"\n"
            + "    ;;\n"
            + "  'ditto -x -k '*)\n"
            + "    if [ ! -f \"$3\" ]; then exit 1; fi\n"
            + "    mkdir -p \"$4/Context.app/Contents/MacOS\" \"$4/Context.app/Contents/Resources\"\n"
            + "    printf 'updater of %s' \"$(cat \"$3\")\" > \"$4/Context.app/Contents/MacOS/UpdateMac\"\n"
            + "    printf 'version of %s' \"$(cat \"$3\")\" > \"$4/Context.app/Contents/Resources/sq.version\"\n"
            + "    ln -s ../Resources/sq.version \"$4/Context.app/Contents/MacOS/sq.version\"\n"
            + "    ;;\n"
            + "  'vpk pack '*)\n"
            + "    while [ \"$#\" -gt 0 ]; do\n"
            + "      case \"$1\" in\n"
            + "        --packId) id=\"$2\" ;;\n"
            + "        --packVersion) version=\"$2\" ;;\n"
            + "        --packDir) dir=\"$2\" ;;\n"
            + "        --channel) channel=\"$2\" ;;\n"
            + "        --outputDir) out=\"$2\" ;;\n"
            + "      esac\n"
            + "      shift\n"
            + "    done\n"
            + "    printf 'bundle %s\\n' \"$(cd \"$dir/Contents\" && find . ! -type d | LC_ALL=C sort | tr '\\n' ' ')\" >> \"$STUB_LOG\"\n"
            + "    mkdir -p \"$out\"\n"
            + "    printf '%s' \"$id\" > \"$out/$id-$channel-Portable.zip\"\n"
            + "    printf 'package %s of %s' \"$id\" \"$(cat \"$dir/Contents/_CodeSignature/CodeResources\" 2> /dev/null)\""
            + " > \"$out/$id-$version-$channel-full.nupkg\"\n"
            + "    printf 'feed %s' \"$channel\" > \"$out/releases.$channel.json\"\n"
            + "    printf 'RELEASES' > \"$out/RELEASES-$channel\"\n"
            + "    if [ -n \"$STUB_VPK_OMIT\" ]; then rm \"$out\"/$STUB_VPK_OMIT; fi\n"
            + "    ;;\n"
            + "esac\n"
            + "exit 0\n";
        foreach (string tool in MacSigningTools.Select(entry => entry.Tool).Append("vpk"))
        {
            string path = Path.Combine(bin, tool);
            File.WriteAllText(path, stub);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        string identityFile = Path.Combine(bin, "identities.txt");
        File.WriteAllText(
            identityFile,
            identities ?? "  1) " + SigningIdentity + " \"Developer ID Application: Example (TEAM123456)\"\n"
                + "     1 valid identities found\n");
        Dictionary<string, string> all = new Dictionary<string, string>
        {
            ["HOME"] = folder,
            ["PATH"] = bin + ":" + Environment.GetEnvironmentVariable("PATH"),
            ["STUB_LOG"] = Path.Combine(folder, "stub.log"),
            ["STUB_HITS"] = Path.Combine(bin, "hits.txt"),
            ["STUB_FAIL"] = "no such call",
            ["STUB_FAIL_SKIP"] = "0",
            ["STUB_INVALID_AT"] = "-1",
            ["STUB_IDENTITIES"] = identityFile,
            ["STUB_VPK_OMIT"] = string.Empty,
            // 800: macos-update-pack.sh calls vpk only through this variable.
            ["VPK"] = Path.Combine(bin, "vpk"),
        };
        // 885 AC-2, AC-7: the signed path calls its tools through these variables, never by name from PATH, so
        // every run points all five at the stubs and no test reaches a real signing tool.
        foreach ((string tool, _) in MacSigningTools)
        {
            all[tool.ToUpperInvariant()] = Path.Combine(bin, tool);
        }

        foreach (KeyValuePair<string, string> variable in environment ?? [])
        {
            all[variable.Key] = variable.Value;
        }

        return await RunBash(folder, arguments, all);
    }

    /// <summary>
    /// Every structural check on the release workflow, on the parsed model only (no raw lines or indents): triggers,
    /// permissions, the job if:, step names and order, the pinned actions, the checkout with:, the Version env:, the
    /// release and prune steps' settings, and no expression in any run: script. Throws on a mismatch.
    /// </summary>
    private static void AssertWorkflowStructure(string yaml)
    {
        YamlMapping root = Map(WorkflowYaml.Parse(yaml));

        // Exact key sets: no workflow- or job-level env:, defaults:, container: or services: next to the write token.
        Assert.Equal(["concurrency", "jobs", "name", "on", "permissions"], Sorted(root.Keys));

        // 272 AC-2: one run at a time across both triggers; a running job is never cancelled.
        Assert.Equal(["cancel-in-progress=false", "group=release"], Pairs(root["concurrency"]));

        YamlMapping on = Map(root["on"]);
        Assert.Equal(["pull_request", "push"], Sorted(on.Keys));
        YamlMapping push = Map(on["push"]);
        // 524 AC-1: a pushed tag starts no release, so push has no tags: filter.
        Assert.Equal(["branches", "paths-ignore"], Sorted(push.Keys));
        Assert.Equal(["develop"], Strings(push["branches"]));
        Assert.Equal(["backlog.md", "backlog/**"], Strings(push["paths-ignore"]));
        YamlMapping pullRequest = Map(on["pull_request"]);
        Assert.Equal(["branches", "types"], Sorted(pullRequest.Keys));
        Assert.Equal(["closed"], Strings(pullRequest["types"]));
        Assert.Equal(["main"], Strings(pullRequest["branches"]));

        Assert.Equal(["contents=write"], Pairs(root["permissions"]));

        YamlMapping jobs = Map(root["jobs"]);
        Assert.Equal(JobNames, jobs.Keys);
        YamlMapping job = Map(jobs["release"]);
        Assert.Equal(["env", "if", "outputs", "runs-on", "steps", "timeout-minutes"], Sorted(job.Keys));
        // 272 AC-3: every job has a timeout.
        Assert.Equal(
            ["30", "60", "45", "15"],
            JobNames.Select(name => Scalar(Map(jobs[name])["timeout-minutes"])));
        // 146 AC-1: the signing switch is the only job-level variable of the release job (no secret).
        Assert.Equal(["MACOS_SIGNING=" + SigningVariable], Pairs(job["env"]));
        Assert.Equal(JobIf, Regex.Replace(Scalar(job["if"]), @"\s+", " ").Trim());
        Assert.Equal("ubuntu-latest", Scalar(job["runs-on"]));
        Assert.Equal(
            [
                "tag=${{ steps.version.outputs.tag }}",
                "target=${{ steps.version.outputs.target }}",
                "version=${{ steps.version.outputs.version }}",
            ],
            Pairs(job["outputs"]));

        List<YamlMapping> steps = Steps(root);
        Assert.Equal(StepNames, steps.Select(step => Scalar(step["name"])));
        Assert.All(steps, step => Assert.False(step.ContainsKey("permissions") || step.ContainsKey("shell")));
        Assert.All(
            steps,
            step => Assert.True(step.ContainsKey("uses") != step.ContainsKey("run"), "each step has uses: or run:"));

        List<YamlScalar> uses = [.. steps
            .Where(step => step.ContainsKey("uses"))
            .Select(step => Assert.IsType<YamlScalar>(step["uses"]))];
        Assert.All(uses, scalar => Assert.Matches("^[A-Za-z0-9_.-]+/[A-Za-z0-9_./-]+@[0-9a-f]{40}$", scalar.Value));
        Assert.All(uses, scalar => Assert.Matches(@"^v\d+\.\d+\.\d+$", scalar.Comment ?? string.Empty));
        Assert.Equal([CheckoutAction, SetupDotnetAction], uses.Select(scalar => scalar.Value));
        Assert.Equal(["v4.4.0", "v4.3.1"], uses.Select(scalar => scalar.Comment));
        Assert.Equal(CheckoutAction, Scalar(steps[0]["uses"]));
        Assert.Equal(SetupDotnetAction, Scalar(steps[1]["uses"]));

        Assert.Equal(
            ["fetch-depth=0", "persist-credentials=false", "ref=${{ github.event.pull_request.merge_commit_sha }}"],
            Pairs(steps[0]["with"]));
        Assert.Equal(["dotnet-version=10.0.x"], Pairs(steps[1]["with"]));

        YamlMapping version = steps[2];
        Assert.Equal(["env", "id", "name", "run"], Sorted(version.Keys));
        Assert.Equal("version", Scalar(version["id"]));
        Assert.Equal(
            [
                "MERGE_SHA=${{ github.event.pull_request.merge_commit_sha }}",
                "PR_HEAD_REF=${{ github.event.pull_request.head.ref }}",
                "PR_HEAD_REPO=${{ github.event.pull_request.head.repo.full_name }}",
                "PR_MERGED=${{ github.event.pull_request.merged }}",
                "PR_TITLE=${{ github.event.pull_request.title }}",
            ],
            Pairs(version["env"]));

        // 1125 AC-18: the restore is a step of its own, the one with the package credential.
        Assert.Equal(["env", "name", "run"], Sorted(steps[3].Keys));
        Assert.Equal([PackageCredential], Pairs(steps[3]["env"]));
        AssertRestoreScript("dotnet restore --force", steps[3]);
        Assert.Equal(["name", "run"], Sorted(steps[4].Keys));
        Assert.Equal(TestCommand, Scalar(steps[4]["run"]).Trim());
        Assert.Equal(["name", "run"], Sorted(steps[5].Keys));
        Assert.Equal(PackCommand, Scalar(steps[5]["run"]).Trim());
        Assert.Equal(["name", "run"], Sorted(steps[6].Keys));
        // 838 AC-1, AC-6: the Linux publish and its smoke check have no env:, token or if:.
        Assert.Equal(["name", "run"], Sorted(steps[7].Keys));
        Assert.Equal(["name", "run"], Sorted(steps[8].Keys));
        // 935 AC-4: Write checksums has no env:, token or if: either.
        Assert.Equal(["name", "run"], Sorted(steps[9].Keys));

        // 135 AC-1: the release is created as a draft, by the last step of this job.
        YamlMapping release = steps[10];
        Assert.Equal(11, steps.Count);
        Assert.Equal(["env", "name", "run"], Sorted(release.Keys));
        Assert.Equal(["GH_TOKEN=${{ github.token }}"], Pairs(release["env"]));
        Assert.Equal(CreateScriptLines, Lines(Scalar(release["run"])).Where(line => !line.StartsWith('#')));

        // Event fields, refs and the token reach a script only as environment variables.
        Assert.All(
            steps.Where(step => step.ContainsKey("run")),
            step => Assert.DoesNotContain("${{", Scalar(step["run"]), StringComparison.Ordinal));

        AssertDesktopJob(root, "desktop-macos", "macos-latest", MacStepNames, ["Upload"]);
        AssertDesktopJob(root, "desktop-windows", "windows-latest", WindowsStepNames, ["Pack", "Upload"]);

        // Only the Windows job sets a shell, and only as its job default.
        Assert.False(Map(jobs["desktop-macos"]).ContainsKey("defaults"));
        YamlMapping defaults = Map(Map(jobs["desktop-windows"])["defaults"]);
        Assert.Equal(["run"], defaults.Keys);
        Assert.Equal(["shell=bash"], Pairs(defaults["run"]));

        AssertPublishJob(root);

        // 135 AC-8: one script creates the release, one publishes it, and nothing outside publish ends the draft.
        List<string> all = [.. jobs.Keys.SelectMany(name => RunScriptsOf(root, name))];
        Assert.Single(all, script => script.Contains("gh release create", StringComparison.Ordinal));
        Assert.Single(all, script => script.Contains("gh release edit", StringComparison.Ordinal));
        Assert.All(
            jobs.Keys.Where(name => name != "publish").SelectMany(name => RunScriptsOf(root, name)),
            script => Assert.DoesNotContain("--draft=false", script, StringComparison.Ordinal));
        Assert.All(
            jobs.Keys.Where(name => name != "publish").SelectMany(name => RunScriptsOf(root, name)),
            script => Assert.DoesNotContain("gh release edit", script, StringComparison.Ordinal));
        Assert.All(
            RunScriptsOf(root, "desktop-macos").Concat(RunScriptsOf(root, "desktop-windows")),
            script => Assert.DoesNotContain("gh release create", script, StringComparison.Ordinal));
    }

    /// <summary>
    /// 135 AC-3, AC-4, AC-7: the publish job needs all three other jobs and has no if:, permissions: or outputs:
    /// (so a failed or skipped needed job skips it), takes version, tag and target only through its env:, checks
    /// out the release's commit without keeping credentials, uses no other action, re-checks the version first,
    /// and gives the token only to the publish and prune steps, in that order.
    /// </summary>
    private static void AssertPublishJob(YamlNode root)
    {
        YamlMapping job = Map(Map(Map(root)["jobs"])["publish"]);
        Assert.Equal(["env", "needs", "runs-on", "steps", "timeout-minutes"], Sorted(job.Keys));
        Assert.Equal(["release", "desktop-macos", "desktop-windows"], Strings(job["needs"]));
        Assert.Equal("ubuntu-latest", Scalar(job["runs-on"]));
        Assert.Equal(["TAG=" + TagOutput, "TARGET=" + TargetOutput, "VERSION=" + VersionOutput], Pairs(job["env"]));

        List<YamlMapping> steps = JobSteps(root, "publish");
        Assert.Equal(PublishStepNames, steps.Select(step => Scalar(step["name"])));
        Assert.All(steps, step => Assert.False(
            step.ContainsKey("permissions") || step.ContainsKey("shell") || step.ContainsKey("if")));
        Assert.All(
            steps,
            step => Assert.True(step.ContainsKey("uses") != step.ContainsKey("run"), "each step has uses: or run:"));

        YamlScalar uses = Assert.IsType<YamlScalar>(Assert.Single(steps, step => step.ContainsKey("uses"))["uses"]);
        Assert.Equal(CheckoutAction, uses.Value);
        Assert.Equal("v4.4.0", uses.Comment);
        Assert.Equal(["name", "uses", "with"], Sorted(steps[0].Keys));
        Assert.Equal(["persist-credentials=false", "ref=" + TargetOutput], Pairs(steps[0]["with"]));

        AssertVersionCheck(steps[1], 3);

        YamlMapping publish = steps[2];
        Assert.Equal(["env", "name", "run"], Sorted(publish.Keys));
        Assert.Equal(["GH_TOKEN=${{ github.token }}"], Pairs(publish["env"]));
        YamlMapping prune = steps[3];
        Assert.Equal(["continue-on-error", "env", "name", "run"], Sorted(prune.Keys));
        Assert.Equal("true", Scalar(prune["continue-on-error"]));
        Assert.Equal(["GH_TOKEN=${{ github.token }}"], Pairs(prune["env"]));

        // Read first, publish last: one view, then one edit as the script's last command, and nothing after a
        // failed check (every check ends in exit 1, no `||` that could swallow a failure).
        string script = Scalar(publish["run"]);
        List<string> lines = [.. Lines(script).Where(line => !line.StartsWith('#'))];
        Assert.Equal("gh release edit \"$TAG\" --draft=false $PRE", lines[^1]);
        Assert.Single(lines, line => line.Contains("gh release edit", StringComparison.Ordinal));
        Assert.Equal("INFO=\"$(" + ViewCommand + ")\"", Assert.Single(lines, line => line.Contains("release view", StringComparison.Ordinal)));
        // 272 AC-9: the tag check comes after the asset checks and right before the edit; gh is git's only
        // credential helper and the token is never named in the script (it stays in env).
        // 521: the read runs through gh-retry.sh, so only the credential helper and the edit name gh.
        Assert.Equal(2, Regex.Matches(CodeOnly(script), @"\bgh ").Count);
        int lsRemote = lines.FindIndex(line => line.Contains("ls-remote", StringComparison.Ordinal));
        Assert.Equal("if ! REFS=\"$(" + LsRemoteCommand + ")\"; then", Assert.Single(lines, line => line.Contains("ls-remote", StringComparison.Ordinal)));
        Assert.True(lsRemote > lines.IndexOf("done"), "the tag check runs after the asset checks");
        Assert.DoesNotContain("GH_TOKEN", CodeOnly(script), StringComparison.Ordinal);
        Assert.DoesNotContain("--token", ReadWorkflow(), StringComparison.Ordinal);
        Assert.DoesNotContain("||", script, StringComparison.Ordinal);
        Assert.DoesNotContain("--draft=false", Scalar(prune["run"]), StringComparison.Ordinal);
        Assert.Contains("old-prereleases.sh", Scalar(prune["run"]), StringComparison.Ordinal);

        // The needs.* values reach a script only through env:, never inside a run: script.
        Assert.All(
            steps.Where(step => step.ContainsKey("run")),
            step => Assert.DoesNotContain("${{", Scalar(step["run"]), StringComparison.Ordinal));
    }

    /// <summary>The SemVer and tag re-check that every job after <c>release</c> runs as its first script.</summary>
    private static void AssertVersionCheck(YamlMapping step, int exits)
    {
        Assert.Equal(["name", "run"], Sorted(step.Keys));
        string check = Scalar(step["run"]);
        Assert.Contains("if ! printf '%s' \"$VERSION\" | " + SemVerGrep + "; then", check, StringComparison.Ordinal);
        Assert.Contains("if [ \"$TAG\" != \"v$VERSION\" ]; then", check, StringComparison.Ordinal);
        Assert.Equal(exits, Regex.Matches(check, @"(?m)^\s*exit 1\s*$").Count);
        // 272 AC-5: the line-break check is the first command.
        Assert.Equal(
            ["case \"$VERSION$TAG\" in", "*[$'\\n\\r']*)", "echo \"The version or tag holds a line break\" >&2", "exit 1", ";;", "esac"],
            Lines(check).Take(6));
        Assert.DoesNotContain("dotnet", check, StringComparison.Ordinal);
        Assert.DoesNotContain("gh ", check, StringComparison.Ordinal);
        Assert.DoesNotContain("||", check, StringComparison.Ordinal);
    }

    /// <summary>
    /// 133 AC-1: a desktop job needs the release job, has no if:, permissions: or outputs: of its own, takes version
    /// and tag only through its env:, checks out the release's commit without keeping credentials, uses only the two
    /// pinned actions, re-checks the version before any dotnet call, and gives the token only to the named steps.
    /// </summary>
    private static void AssertDesktopJob(
        YamlNode root, string name, string runner, string[] stepNames, string[] tokenSteps)
    {
        YamlMapping job = Map(Map(Map(root)["jobs"])[name]);
        List<string> keys = Sorted(job.Keys);
        keys.Remove("defaults");
        bool mac = name == "desktop-macos";
        // 885 AC-1: the macOS job runs in the macos-signing environment, which holds the signing secrets.
        Assert.Equal(
            mac
                ? ["env", "environment", "needs", "runs-on", "steps", "timeout-minutes"]
                : ["env", "needs", "runs-on", "steps", "timeout-minutes"],
            keys);
        if (mac)
        {
            Assert.Equal(SigningEnvironment, Scalar(job["environment"]));
        }

        Assert.Equal("release", Scalar(job["needs"]));
        Assert.Equal(runner, Scalar(job["runs-on"]));
        Assert.Equal(
            mac
                ? ["MACOS_SIGNING=" + SigningVariable, "TAG=" + TagOutput, "VERSION=" + VersionOutput]
                : ["TAG=" + TagOutput, "VERSION=" + VersionOutput],
            Pairs(job["env"]));

        List<YamlMapping> steps = JobSteps(root, name);
        Assert.Equal(stepNames, steps.Select(step => Scalar(step["name"])));
        Assert.All(steps, step => Assert.False(
            step.ContainsKey("permissions") || step.ContainsKey("shell") || step.ContainsKey("continue-on-error")));
        // Only the two bundle steps of the macOS job have an if: (checked below); a failed step still stops the job.
        Assert.All(steps, step => Assert.True(
            !step.ContainsKey("if") || (mac && (Scalar(step["name"]) == AdHocStep || Scalar(step["name"]) == SigningStep))));
        Assert.All(
            steps,
            step => Assert.True(step.ContainsKey("uses") != step.ContainsKey("run"), "each step has uses: or run:"));

        List<YamlScalar> uses = [.. steps
            .Where(step => step.ContainsKey("uses"))
            .Select(step => Assert.IsType<YamlScalar>(step["uses"]))];
        Assert.Equal([CheckoutAction, SetupDotnetAction], uses.Select(scalar => scalar.Value));
        Assert.Equal(["v4.4.0", "v4.3.1"], uses.Select(scalar => scalar.Comment));
        Assert.Equal(["name", "uses", "with"], Sorted(steps[0].Keys));
        Assert.Equal(["persist-credentials=false", "ref=" + TargetOutput], Pairs(steps[0]["with"]));
        Assert.Equal(["name", "uses", "with"], Sorted(steps[2].Keys));
        Assert.Equal(["dotnet-version=10.0.x"], Pairs(steps[2]["with"]));

        // The SemVer re-check is the first script, so it runs before any dotnet call (and before setup-dotnet).
        AssertVersionCheck(steps[1], mac ? 4 : 3);
        if (mac)
        {
            // 146 AC-1: the switch is checked in the first script: only empty, off or on.
            Assert.Equal(
                ["case \"$MACOS_SIGNING\" in", "'' | off | on) ;;", "*)", "echo \"MACOS_SIGNING must be empty, 'off' or 'on'\" >&2", "exit 1", ";;", "esac"],
                Lines(Scalar(steps[1]["run"])).SkipWhile(line => line != "case \"$MACOS_SIGNING\" in"));
        }

        foreach (YamlMapping step in steps.Skip(3))
        {
            if (mac && Scalar(step["name"]) == AdHocStep)
            {
                // 146 AC-3: the ad-hoc path runs only while signing is not on.
                Assert.Equal(["if", "name", "run"], Sorted(step.Keys));
                Assert.Equal("env.MACOS_SIGNING != 'on'", Scalar(step["if"]));
            }
            else if (mac && Scalar(step["name"]) == SigningStep)
            {
                // 146 AC-2: the one step with the signing secrets: its if:, the five secrets and no token.
                Assert.Equal(["env", "if", "name", "run"], Sorted(step.Keys));
                Assert.Equal("env.MACOS_SIGNING == 'on'", Scalar(step["if"]));
                Assert.Equal(
                    Sorted(SigningSecrets.Select(secret => secret + "=${{ secrets." + secret + " }}")), Pairs(step["env"]));
            }
            else if (Scalar(step["name"]) == RestoreStep)
            {
                // 1125 AC-18: the package credential, on the restore step alone.
                Assert.Equal(["env", "name", "run"], Sorted(step.Keys));
                Assert.Equal([PackageCredential], Pairs(step["env"]));
                AssertRestoreScript(DesktopRestoreCommand, step);
            }
            else if (tokenSteps.Contains(Scalar(step["name"])))
            {
                Assert.Equal(["env", "name", "run"], Sorted(step.Keys));
                Assert.Equal(["GH_TOKEN=${{ github.token }}"], Pairs(step["env"]));
            }
            else
            {
                Assert.Equal(["name", "run"], Sorted(step.Keys));
            }
        }

        // The needs.* values reach a script only through env:, never inside a run: script.
        Assert.All(
            steps.Where(step => step.ContainsKey("run")),
            step => Assert.DoesNotContain("${{", Scalar(step["run"]), StringComparison.Ordinal));
    }

    /// <summary>1125 AC-18: a restore step checks its credential, then runs only the given restore.</summary>
    private static void AssertRestoreScript(string command, YamlMapping step)
    {
        Assert.Equal(
            [
                "case \"$NuGetPackageSourceCredentials_github\" in",
                "*Password=*[![:space:]]*) ;;",
                "*)",
                "echo \"" + MissingPackageSecret + "\" >&2",
                "exit 1",
                ";;",
                "esac",
                command,
            ],
            Lines(Scalar(step["run"])));
    }

    /// <summary>
    /// The real workflow with 4-space indents, other quoting, extra comments and blank lines, a folded if: and
    /// reordered step keys.
    /// </summary>
    private static string ReformattedWorkflow(string workflow, string develop)
    {
        string text = workflow;
        text = ReplaceOnce(text, "      - \"develop\"\n", "      - " + develop + "\n");
        text = ReplaceOnce(text, "      - \"main\"\n", "      - main\n");
        text = ReplaceNth(text, "dotnet-version: \"10.0.x\"\n", "dotnet-version: '10.0.x'   # any 10.0 patch\n", 0);
        text = ReplaceNth(text, "dotnet-version: \"10.0.x\"\n", "dotnet-version: 10.0.x\n", 1);
        text = ReplaceNth(text, "    needs: release\n", "    needs: 'release' # the version comes from there\n", 0);
        text = ReplaceOnce(
            text,
            "    defaults:\n      run:\n        shell: bash\n",
            "    defaults:\n\n      # Git Bash on the Windows runner\n      run:\n        shell: \"bash\"\n");
        text = ReplaceOnce(
            text,
            "    needs:\n      - release\n      - desktop-macos\n",
            "    needs: # every other job\n\n      - \"release\"\n      - 'desktop-macos'\n");
        for (int i = 0; i < 4; i++)
        {
            text = ReplaceNth(
                text,
                "      - name: Check out\n        uses: " + CheckoutAction + " # v4.4.0\n",
                "      - uses: " + CheckoutAction + "    # v4.4.0\n"
                    + "        # name after uses\n        name: \"Check out\"\n",
                0);
        }

        text = ReplaceOnce(
            text,
            "        continue-on-error: true\n        env:\n          GH_TOKEN: ${{ github.token }}\n",
            "        env:\n\n          GH_TOKEN: ${{ github.token }}\n        continue-on-error: 'true'\n");
        text = ReplaceOnce(
            text,
            "    if: github.event_name == 'push' || (",
            "    if: >\n      github.event_name == 'push' ||\n        (");
        text = ReplaceOnce(text, "\non:\n", "\non: # triggers\n\n  # every push\n");
        text = ReplaceOnce(
            text,
            "permissions:\n  contents: write\n",
            "permissions:   # token scope\n\n  contents: write # nothing else\n");
        text = ReplaceOnce(text, "      - name: Test\n", "\n      # an extra comment\n\n      - name: Test\n");

        return string.Join('\n', text.Split('\n').Select(line =>
        {
            int indent = line.Length - line.TrimStart(' ').Length;
            string rest = line[indent..];
            if (rest.StartsWith("- ", StringComparison.Ordinal))
            {
                rest = "-   " + rest[2..];
            }

            return new string(' ', indent * 2) + rest;
        }));
    }

    private sealed class ScriptResult
    {
        public ScriptResult(int code, string output, string error, string[] filesCreated)
        {
            Code = code;
            Out = output;
            Err = error;
            FilesCreated = filesCreated;
        }

        public int Code { get; }

        public string Out { get; }

        public string Err { get; }

        /// <summary>What the script left in its (fresh, empty) working folder.</summary>
        public string[] FilesCreated { get; }
    }

    /// <summary>
    /// Runs <c>.github/scripts/&lt;script&gt;</c> with <c>bash</c>, one argument and <paramref name="stdin"/>, in a
    /// fresh empty folder (so anything a hostile argument managed to run would leave a trace there).
    /// </summary>
    private static async Task<ScriptResult> RunScript(string script, string argument, string stdin, string locale)
    {
        string folder = Path.Combine(Path.GetTempPath(), "context-release-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            ProcessStartInfo startInfo = new ProcessStartInfo("bash")
            {
                WorkingDirectory = folder,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            startInfo.ArgumentList.Add(Path.Combine(RepoRoot, ".github", "scripts", script));
            startInfo.ArgumentList.Add(argument);
            if (locale.Length > 0)
            {
                startInfo.Environment["LC_ALL"] = locale;
                startInfo.Environment["LANG"] = locale;
            }

            using Process process = Process.Start(startInfo)!;
            Task<string> error = process.StandardError.ReadToEndAsync();
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            try
            {
                Stream input = process.StandardInput.BaseStream;
                await input.WriteAsync(Encoding.UTF8.GetBytes(stdin));
                input.Close();
            }
            catch (IOException)
            {
                // The script refuses a bad argument before it reads stdin, so the pipe can already be closed.
            }

            string stdout = await output;
            string stderr = await error;
            await process.WaitForExitAsync();
            string[] files = [.. Directory.GetFileSystemEntries(folder).Select(path => Path.GetFileName(path) ?? "")];
            return new ScriptResult(process.ExitCode, stdout, stderr, files);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static readonly string MacAppScript = Path.Combine(FindRepoRoot(), ".github", "scripts", "macos-app.sh");

    /// <summary>The trimmed, non-empty, non-comment lines of a script.</summary>
    private static string CodeOnly(string script) =>
        string.Join("\n", script.Split('\n').Where(line => !line.TrimStart().StartsWith('#')));

    private static string[] Lines(string script) =>
        [.. script.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith('#'))];

    private static string NewTempFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "context-release-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>What <c>Contents/MacOS/wwwroot</c> points at (1133).</summary>
    private const string WwwrootLink = "../Resources/wwwroot";

    /// <summary>A stand-in for a <c>dotnet publish</c> output: the executable, a library and nested files.</summary>
    private static void WritePublishFolder(string folder)
    {
        string publish = Path.Combine(folder, "publish");
        Directory.CreateDirectory(Path.Combine(publish, "wwwroot", "editor"));
        File.WriteAllText(Path.Combine(publish, "Context.Desktop"), "#!/bin/sh\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                Path.Combine(publish, "Context.Desktop"),
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        File.WriteAllText(Path.Combine(publish, "Context.Desktop.dll"), "dll");
        File.WriteAllText(Path.Combine(publish, "wwwroot", "index.html"), "<!doctype html>\n");
        File.WriteAllText(Path.Combine(publish, "wwwroot", "editor", "editor.js"), "// editor\n");
        // 1133: a package's files, in a folder with a dot in its name.
        Directory.CreateDirectory(Path.Combine(publish, "wwwroot", "_content", "Verdict.DecisionUi"));
        File.WriteAllText(Path.Combine(publish, "wwwroot", "_content", "Verdict.DecisionUi", "decision.css"), "/* decision */\n");
        // 284: the bundle icon as dotnet publish copies it from src/Context.Desktop/Assets (fake bytes).
        Directory.CreateDirectory(Path.Combine(publish, "Assets"));
        File.WriteAllBytes(Path.Combine(publish, "Assets", "Context.icns"), FakeIcns);
    }

    private static readonly byte[] FakeIcns = [(byte)'i', (byte)'c', (byte)'n', (byte)'s', 0, 0, 0, 9, 42];

    private static void WriteReleases(string folder, IEnumerable<string> files)
    {
        string releases = Path.Combine(folder, "Releases");
        Directory.CreateDirectory(releases);
        foreach (string file in files)
        {
            File.WriteAllText(Path.Combine(releases, file), file);
        }
    }

    private static List<string> Entries(string folder) =>
        [.. Directory.GetFileSystemEntries(folder).Select(path => Path.GetFileName(path) ?? "").Order(StringComparer.Ordinal)];

    private static List<string> RelativeFiles(string folder) =>
        [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(folder, path))
            .Order(StringComparer.Ordinal)];

    /// <summary>The files under <paramref name="folder"/> without links and what is behind them.</summary>
    private static List<string> RelativeFilesWithoutLinks(string folder)
    {
        EnumerationOptions options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false,
        };
        return [.. Directory.EnumerateFiles(folder, "*", options)
            .Select(path => Path.GetRelativePath(folder, path))
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>Every file and folder under <paramref name="folder"/> with its last-write time.</summary>
    private static SortedDictionary<string, DateTime> Listing(string folder)
    {
        SortedDictionary<string, DateTime> entries = new SortedDictionary<string, DateTime>(StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories))
        {
            entries[Path.GetRelativePath(folder, path)] = File.GetLastWriteTimeUtc(path);
        }

        return entries;
    }

    /// <summary>The <c>key</c>/<c>string</c> pairs of an Info.plist (the DTD is not fetched).</summary>
    private static Dictionary<string, string> ReadPlist(string path)
    {
        XmlReaderSettings settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using XmlReader reader = XmlReader.Create(path, settings);
        XElement dict = Assert.Single(XDocument.Load(reader).Root!.Elements("dict"));
        Dictionary<string, string> values = [];
        List<XElement> children = [.. dict.Elements()];
        for (int i = 0; i + 1 < children.Count; i += 2)
        {
            Assert.Equal("key", children[i].Name.LocalName);
            values.Add(children[i].Value, children[i + 1].Value);
        }

        return values;
    }

    /// <summary>The lines the stub commands logged: <c>&lt;command&gt; [token|no token] &lt;arguments&gt;</c>.</summary>
    /// <summary>What the stub git logs for the publish step's tag check (272 AC-9): token in env, never in argv.</summary>
    private static string LsRemoteLog(string version) =>
        "git [token] -c credential.helper= -c credential.helper=!gh auth git-credential ls-remote"
        + " https://github.com/owner/repo refs/tags/v" + version + " refs/tags/v" + version + "^{}";

    private static List<string> StubLog(string folder)
    {
        string path = Path.Combine(folder, "stub.log");
        return File.Exists(path) ? [.. File.ReadAllLines(path)] : [];
    }

    /// <summary>
    /// The fifteen assets a release must hold before it is published (135 AC-5; 838 AC-5 added the four Linux archives,
    /// 935 AC-5 their checksum file), in the publish step's order: the tool package, the Linux archives, the
    /// checksum file, the macOS zips, the Windows files, then the macOS update package and feed of each architecture
    /// (800 AC-3; 1099 AC-7 for a proper release).
    /// </summary>
    private static List<string> PublishAssets(string version)
    {
        bool prerelease = version.Contains('-', StringComparison.Ordinal);
        string name = prerelease ? "develop" : "win";
        string suffix = prerelease ? "-develop" : string.Empty;
        List<string> assets =
        [
            "Context." + version + ".nupkg",
            "context-" + version + "-linux-x64.tar.gz",
            "context-" + version + "-linux-arm64.tar.gz",
            "context-" + version + "-linux-musl-x64.tar.gz",
            "context-" + version + "-linux-musl-arm64.tar.gz",
            "context-" + version + "-SHA256SUMS",
            "Context-" + version + "-osx-arm64.zip",
            "Context-" + version + "-osx-x64.zip",
            "ContextDesktop-" + name + "-Setup.exe",
            "ContextDesktop-" + version + suffix + "-full.nupkg",
            "releases." + name + ".json",
        ];
        if (prerelease)
        {
            assets.AddRange(
            [
                "Context-osx-arm64-" + version + "-develop-osx-arm64-full.nupkg",
                "releases.develop-osx-arm64.json",
                "Context-osx-x64-" + version + "-develop-osx-x64-full.nupkg",
                "releases.develop-osx-x64.json",
            ]);
        }
        else
        {
            assets.AddRange(
            [
                "Context-stable-osx-arm64-" + version + "-stable-osx-arm64-full.nupkg",
                "releases.stable-osx-arm64.json",
                "Context-stable-osx-x64-" + version + "-stable-osx-x64-full.nupkg",
                "releases.stable-osx-x64.json",
            ]);
        }

        return assets;
    }

    /// <summary>What <c>gh release view</c> prints for the publish step's <c>--jq</c>: draft flag, commit, asset names.</summary>
    private static string ReleaseView(string draft, string target, IEnumerable<string> assets) =>
        string.Concat(new[] { draft, target }.Concat(assets).Select(line => line + "\n"));

    /// <summary>
    /// Runs a workflow step's script the way the runner does (<c>bash --noprofile --norc -eo pipefail</c>) in
    /// <paramref name="folder"/>, with <c>$HOME</c> there and stub <c>vpk</c> (in <c>$HOME/.dotnet/tools</c>),
    /// <c>gh</c> and <c>git</c> commands that log their arguments and whether <c>GH_TOKEN</c> was set. No network,
    /// no real tool. <c>gh release view</c> prints <paramref name="view"/> (what the real one prints after its
    /// <c>--jq</c>); <c>gh release list</c> prints <paramref name="list"/>; <c>gh release download &lt;tag&gt;</c>
    /// looks up the line of <paramref name="downloads"/> that starts with the tag (<c>&lt;tag&gt; &lt;exit&gt;
    /// &lt;files…&gt;</c>), creates those files in <c>Releases/</c> and exits with that code (no line: exit 1);
    /// <c>gh api</c> prints <paramref name="drafts"/>, and <c>gh api -X DELETE …/&lt;id&gt;</c> fails for the ids in
    /// <paramref name="deleteFails"/>; <c>git</c> prints <paramref name="lsRemote"/>. The first
    /// <paramref name="uploadFails"/> <c>gh release upload</c> and <paramref name="viewFails"/> <c>gh release view</c>
    /// calls print <c>release not found</c> and exit 1 (521). <c>.github/scripts/gh-retry.sh</c> is copied into the
    /// folder and runs with <c>GH_RETRY_WAIT=0</c>, so no retry waits.
    /// </summary>
    private static async Task<ScriptResult> RunStep(
        string folder, string script, string version, int packExit = 0, string view = "",
        int viewExit = 0, int editExit = 0, string list = "", int listExit = 0, string downloads = "",
        string drafts = "", int draftsExit = 0, string deleteFails = "", string lsRemote = "", int gitExit = 0,
        int createExit = 0, IDictionary<string, string>? extra = null, int uploadFails = 0, int viewFails = 0)
    {
        string scripts = Path.Combine(folder, ".github", "scripts");
        Directory.CreateDirectory(scripts);
        File.Copy(
            Path.Combine(RepoRoot, ".github", "scripts", "gh-retry.sh"),
            Path.Combine(scripts, "gh-retry.sh"),
            overwrite: true);
        string tools = Path.Combine(folder, ".dotnet", "tools");
        string bin = Path.Combine(folder, "stub-bin");
        Directory.CreateDirectory(tools);
        Directory.CreateDirectory(bin);
        string log = "#!/bin/sh\n"
            + "token='no token'\n"
            + "if [ -n \"${GH_TOKEN-}\" ]; then token='token'; fi\n"
            + "printf '%s [%s] %s\\n' \"$(basename \"$0\")\" \"$token\" \"$*\" >> \"$STUB_LOG\"\n";
        string stub = log
            + "case \"$1\" in\n"
            + "  pack) exit \"$STUB_PACK_EXIT\" ;;\n"
            + "  api)\n"
            + "    if [ \"$2\" = -X ]; then\n"
            + "      if grep -Fxq -- \"${4##*/}\" \"$STUB_DELETE_FAILS\"; then exit 1; fi\n"
            + "      exit 0\n"
            + "    fi\n"
            + "    cat \"$STUB_DRAFTS\"; exit \"$STUB_DRAFTS_EXIT\" ;;\n"
            + "esac\n"
            + "if [ \"$1\" = release ] && [ -f \"$STUB_FAILS.$2\" ]; then\n"
            + "  n=\"$(cat \"$STUB_FAILS.$2\")\"\n"
            + "  if [ \"$n\" -gt 0 ]; then\n"
            + "    echo \"$((n - 1))\" > \"$STUB_FAILS.$2\"\n"
            + "    echo 'release not found' >&2\n"
            + "    exit 1\n"
            + "  fi\n"
            + "fi\n"
            + "case \"$2\" in\n"
            + "  view) cat \"$STUB_VIEW\"; exit \"$STUB_VIEW_EXIT\" ;;\n"
            + "  edit) exit \"$STUB_EDIT_EXIT\" ;;\n"
            + "  create) exit \"$STUB_CREATE_EXIT\" ;;\n"
            + "  list) cat \"$STUB_LIST\"; exit \"$STUB_LIST_EXIT\" ;;\n"
            + "  download)\n"
            + "    line=\"$(awk -v tag=\"$3\" '$1 == tag' \"$STUB_DOWNLOADS\" | head -n 1)\"\n"
            + "    if [ -z \"$line\" ]; then exit 1; fi\n"
            + "    set -- $line\n"
            + "    code=\"$2\"\n"
            + "    shift 2\n"
            + "    mkdir -p Releases\n"
            + "    for file in \"$@\"; do : > \"Releases/$file\"; done\n"
            + "    exit \"$code\" ;;\n"
            + "esac\n";
        string git = log + "cat \"$STUB_LS_REMOTE\"\nexit \"$STUB_GIT_EXIT\"\n";
        foreach ((string path, string text) in new[]
        {
            (Path.Combine(tools, "vpk"), stub), (Path.Combine(bin, "gh"), stub), (Path.Combine(bin, "git"), git),
        })
        {
            File.WriteAllText(path, text);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        string file = Path.Combine(folder, "step.sh");
        File.WriteAllText(file, script);
        string StubFile(string name, string text)
        {
            string path = Path.Combine(folder, name);
            File.WriteAllText(path, text);
            return path;
        }

        static string Code(int code) => code.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Dictionary<string, string> environment = new Dictionary<string, string>
        {
            ["HOME"] = folder,
            ["PATH"] = bin + ":" + Environment.GetEnvironmentVariable("PATH"),
            ["VERSION"] = version,
            ["TAG"] = "v" + version,
            ["TARGET"] = ReleaseTarget,
            ["GH_TOKEN"] = "stub-token",
            ["GITHUB_REPOSITORY"] = "owner/repo",
            ["RUNNER_TEMP"] = folder,
            ["STUB_LOG"] = Path.Combine(folder, "stub.log"),
            ["STUB_PACK_EXIT"] = Code(packExit),
            ["STUB_VIEW"] = StubFile("stub-view.txt", view),
            ["STUB_VIEW_EXIT"] = Code(viewExit),
            ["STUB_EDIT_EXIT"] = Code(editExit),
            ["STUB_CREATE_EXIT"] = Code(createExit),
            ["STUB_LIST"] = StubFile("stub-list.txt", list),
            ["STUB_LIST_EXIT"] = Code(listExit),
            ["STUB_DOWNLOADS"] = StubFile("stub-downloads.txt", downloads),
            ["STUB_DRAFTS"] = StubFile("stub-drafts.txt", drafts),
            ["STUB_DRAFTS_EXIT"] = Code(draftsExit),
            ["STUB_DELETE_FAILS"] = StubFile("stub-delete-fails.txt", deleteFails),
            ["STUB_LS_REMOTE"] = StubFile("stub-ls-remote.txt", lsRemote),
            ["STUB_GIT_EXIT"] = Code(gitExit),
            ["STUB_FAILS"] = Path.Combine(folder, "stub-fails"),
            ["GH_RETRY_WAIT"] = "0",
        };
        StubFile("stub-fails.upload", Code(uploadFails));
        StubFile("stub-fails.view", Code(viewFails));
        foreach (KeyValuePair<string, string> variable in extra ?? new Dictionary<string, string>())
        {
            environment[variable.Key] = variable.Value;
        }

        return await RunBash(folder, ["--noprofile", "--norc", "-eo", "pipefail", file], environment);
    }

    /// <summary>Runs <c>bash</c> with the arguments in <paramref name="folder"/>; reports what is in the folder after.</summary>
    private static async Task<ScriptResult> RunBash(
        string folder, IEnumerable<string> arguments, IDictionary<string, string>? environment = null)
    {
        ProcessStartInfo startInfo = new ProcessStartInfo("bash")
        {
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach (KeyValuePair<string, string> variable in environment ?? new Dictionary<string, string>())
        {
            startInfo.Environment[variable.Key] = variable.Value;
        }

        using Process process = Process.Start(startInfo)!;
        process.StandardInput.Close();
        Task<string> error = process.StandardError.ReadToEndAsync();
        string stdout = await process.StandardOutput.ReadToEndAsync();
        string stderr = await error;
        await process.WaitForExitAsync();
        string[] files = [.. Directory.GetFileSystemEntries(folder).Select(path => Path.GetFileName(path) ?? "")];
        return new ScriptResult(process.ExitCode, stdout, stderr, files);
    }

    /// <summary>Runs only the <c>ValidateVersion</c> target of <c>Context.csproj</c> (no build).</summary>
    private static async Task<(int Code, string Output)> ValidateVersion(string version)
    {
        ProcessStartInfo startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = RepoRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("msbuild");
        startInfo.ArgumentList.Add(Path.Combine("src", "Context", "Context.csproj"));
        startInfo.ArgumentList.Add("-t:ValidateVersion");
        startInfo.ArgumentList.Add("-p:Version=" + version);
        startInfo.ArgumentList.Add("-nologo");
        startInfo.ArgumentList.Add("-nodeReuse:false");

        using Process process = Process.Start(startInfo)!;
        Task<string> error = process.StandardError.ReadToEndAsync();
        string output = await process.StandardOutput.ReadToEndAsync() + await error;
        await process.WaitForExitAsync();
        return (process.ExitCode, output);
    }

    private static string ReadWorkflow() =>
        File.ReadAllText(Path.Combine(RepoRoot, ".github", "workflows", "release.yml")).ReplaceLineEndings("\n");

    private static string ScriptSource(string script) =>
        File.ReadAllText(Path.Combine(RepoRoot, ".github", "scripts", script)).ReplaceLineEndings("\n");

    /// <summary>The script without its comment lines.</summary>
    private static string CodeLines(string source) =>
        string.Join("\n", source.Split('\n').Where(line => !line.TrimStart().StartsWith('#')));

    private static string VersionScript() => Scalar(Step(ReadWorkflow(), "Version")["run"]);

    /// <summary>What a run of the Version step left: its result and the text of $GITHUB_ENV and $GITHUB_OUTPUT.</summary>
    private sealed record VersionRun(ScriptResult Result, string Env, string Output);

    /// <summary>The Version step's environment for a merged release PR from develop in this repository (524).</summary>
    private static Dictionary<string, string> ReleasePrEnvironment(string title) => new Dictionary<string, string>
    {
        ["GITHUB_EVENT_NAME"] = "pull_request",
        ["GITHUB_REF_TYPE"] = "branch",
        ["GITHUB_REF_NAME"] = "main",
        ["GITHUB_SHA"] = ReleaseTarget,
        ["PR_TITLE"] = title,
        ["PR_MERGED"] = "true",
        ["PR_HEAD_REF"] = "develop",
        ["PR_HEAD_REPO"] = "owner/repo",
        ["MERGE_SHA"] = ReleaseTarget,
    };

    /// <summary>The Version step's environment for a push to develop (524).</summary>
    private static Dictionary<string, string> DevelopPushEnvironment(string runNumber, string sha) =>
        new Dictionary<string, string>
        {
            ["GITHUB_EVENT_NAME"] = "push",
            ["GITHUB_REF_TYPE"] = "branch",
            ["GITHUB_REF_NAME"] = "develop",
            ["GITHUB_SHA"] = sha,
            ["GITHUB_RUN_NUMBER"] = runNumber,
        };

    /// <summary>
    /// Runs the Version step through <see cref="RunStep"/> in <paramref name="folder"/>, with the two version scripts
    /// copied in and a stub <c>git</c> ahead of RunStep's on the PATH: <c>git rev-parse HEAD</c> prints
    /// <paramref name="head"/>, <c>git merge-base</c> exits <paramref name="onMainExit"/>, <c>git tag --list</c>
    /// prints <paramref name="tags"/>; every call is logged to <c>stub.log</c> as <c>git &lt;arguments&gt;</c>.
    /// </summary>
    private static async Task<VersionRun> RunVersionStep(
        string folder, IDictionary<string, string> variables, string head, string tags, int onMainExit = 0)
    {
        string scripts = Path.Combine(folder, ".github", "scripts");
        Directory.CreateDirectory(scripts);
        foreach (string name in new[] { "release-pr-version.sh", "develop-version.sh" })
        {
            File.Copy(Path.Combine(RepoRoot, ".github", "scripts", name), Path.Combine(scripts, name), overwrite: true);
        }

        string bin = Path.Combine(folder, "version-bin");
        Directory.CreateDirectory(bin);
        string git = Path.Combine(bin, "git");
        File.WriteAllText(
            git,
            "#!/bin/sh\n"
            + "printf 'git %s\\n' \"$*\" >> \"$STUB_LOG\"\n"
            + "case \"$1\" in\n"
            + "  rev-parse) printf '%s\\n' \"$VERSION_STUB_HEAD\" ;;\n"
            + "  merge-base) exit \"$VERSION_STUB_ON_MAIN\" ;;\n"
            + "  tag) cat \"$VERSION_STUB_TAGS\" ;;\n"
            + "  *) exit 1 ;;\n"
            + "esac\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(git, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        string tagFile = Path.Combine(folder, "version-tags.txt");
        File.WriteAllText(tagFile, tags);
        string env = Path.Combine(folder, "github-env");
        string output = Path.Combine(folder, "github-output");
        File.WriteAllText(env, string.Empty);
        File.WriteAllText(output, string.Empty);

        Dictionary<string, string> extra = new Dictionary<string, string>(variables)
        {
            ["PATH"] = bin + ":" + Path.Combine(folder, "stub-bin") + ":" + Environment.GetEnvironmentVariable("PATH"),
            ["VERSION_STUB_HEAD"] = head,
            ["VERSION_STUB_ON_MAIN"] = onMainExit.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["VERSION_STUB_TAGS"] = tagFile,
            ["GITHUB_ENV"] = env,
            ["GITHUB_OUTPUT"] = output,
        };
        ScriptResult result = await RunStep(folder, VersionScript(), "unused", extra: extra);
        return new VersionRun(result, File.ReadAllText(env), File.ReadAllText(output));
    }

    private static string SmokeScript() => Scalar(Step(ReadWorkflow(), "Smoke check the packed tool")["run"]);

    /// <summary>
    /// The index of the first line at or after <paramref name="start"/> whose trimmed text is
    /// <paramref name="text"/>, or -1.
    /// </summary>
    private static int LineIndex(string script, string text, int start)
    {
        if (start < 0)
        {
            return -1;
        }

        Match match = Regex.Match(script[start..], @"(?m)^[ \t]*" + Regex.Escape(text) + @"[ \t]*$");
        return match.Success ? start + match.Index : -1;
    }

    private static string ReplaceOnce(string text, string old, string replacement)
    {
        Assert.Single(Regex.Matches(text, Regex.Escape(old)));
        return text.Replace(old, replacement, StringComparison.Ordinal);
    }

    /// <summary>Replaces only the occurrence with the 0-based <paramref name="index"/>; it must exist.</summary>
    private static string ReplaceNth(string text, string old, string replacement, int index)
    {
        MatchCollection matches = Regex.Matches(text, Regex.Escape(old));
        Assert.True(matches.Count > index, "'" + old + "' occurs " + matches.Count + " time(s)");
        int at = matches[index].Index;
        return text[..at] + replacement + text[(at + old.Length)..];
    }

    private static YamlMapping Map(YamlNode node) => Assert.IsType<YamlMapping>(node);

    private static string Scalar(YamlNode node) => Assert.IsType<YamlScalar>(node).Value;

    private static List<string> Strings(YamlNode node) =>
        [.. Assert.IsType<YamlSequence>(node).Items.Select(Scalar)];

    private static List<string> Sorted(IEnumerable<string> keys) => [.. keys.Order(StringComparer.Ordinal)];

    /// <summary>A mapping of scalars as sorted <c>key=value</c> strings, so key order does not matter.</summary>
    private static List<string> Pairs(YamlNode node) =>
        Sorted(Map(node).Entries.Select(entry => entry.Key + "=" + Scalar(entry.Value)));

    private static List<YamlMapping> Steps(string yaml) => Steps(WorkflowYaml.Parse(yaml));

    private static List<YamlMapping> Steps(YamlNode root) => JobSteps(root, "release");

    private static List<YamlMapping> JobSteps(YamlNode root, string job)
    {
        YamlNode steps = Map(Map(Map(root)["jobs"])[job])["steps"];
        return [.. Assert.IsType<YamlSequence>(steps).Items.Select(Map)];
    }

    /// <summary>The steps of every job, in file order.</summary>
    private static List<YamlMapping> AllSteps(string yaml)
    {
        YamlNode root = WorkflowYaml.Parse(yaml);
        return [.. Map(Map(root)["jobs"]).Keys.SelectMany(job => JobSteps(root, job))];
    }

    private static List<string> AllRunScripts(string yaml) =>
        [.. AllSteps(yaml).Where(step => step.ContainsKey("run")).Select(step => Scalar(step["run"]))];

    private static List<string> JobRunScripts(string yaml, string job) =>
        [.. JobSteps(WorkflowYaml.Parse(yaml), job)
            .Where(step => step.ContainsKey("run"))
            .Select(step => Scalar(step["run"]))];

    private static List<string> RunScriptsOf(YamlNode root, string job) =>
        [.. JobSteps(root, job).Where(step => step.ContainsKey("run")).Select(step => Scalar(step["run"]))];

    private static string JobScript(string job, string step) =>
        Scalar(Assert.Single(JobSteps(WorkflowYaml.Parse(ReadWorkflow()), job), s => Scalar(s["name"]) == step)["run"]);

    private static YamlMapping Step(string yaml, string name) =>
        Assert.Single(Steps(yaml), step => Scalar(step["name"]) == name);

    private static List<string> RunScripts(string yaml) =>
        [.. Steps(yaml).Where(step => step.ContainsKey("run")).Select(step => Scalar(step["run"]))];

    private static string SingleProperty(XElement project, string name) =>
        Assert.Single(project.Descendants(name)).Value;

    private static string FindRepoRoot()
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

        throw new InvalidOperationException("No Context.slnx found above " + AppContext.BaseDirectory);
    }
}
