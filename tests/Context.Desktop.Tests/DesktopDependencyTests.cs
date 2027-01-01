using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;

namespace Context.Tests;

// Architecture test (AC-1): Context.Desktop never depends on Spectre.Console, directly or through a reference.
public sealed class DesktopDependencyTests
{
    private const string DesktopProject = "src/Context.Desktop/Context.Desktop.csproj";
    private const string AppSdkPackage = "Microsoft.WindowsAppSDK.InteractiveExperiences";
    private const string AppSdkVersion = "1.8.260708001";
    private const string AppSdkBasePackage = "Microsoft.WindowsAppSDK.Base";
    private const string AppSdkBaseVersion = "1.8.251216001";
    private const string AppSdkChecklistFile = "docs/release.md";
    private const string AppSdkChecklist = "Windows App SDK update checklist";

    [Fact]
    public void DesktopAssembly_ReferencesNoSpectreAssembly()
    {
        Assembly desktop = typeof(DesktopState).Assembly;
        Assert.Equal("Context.Desktop", desktop.GetName().Name);

        string[] found = desktop.GetReferencedAssemblies()
            .Select(r => r.Name ?? string.Empty)
            .Where(IsSpectre)
            .ToArray();

        Assert.True(found.Length == 0, "Context.Desktop references Spectre assemblies: " + string.Join(", ", found));
    }

    [Fact]
    public void DesktopProject_HasNoSpectrePackageOrProject()
    {
        string root = RepoFiles.Root();
        List<string> found = [];
        HashSet<string> visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Stack<string> pending = new Stack<string>();
        pending.Push(Path.GetFullPath(Path.Combine(root, DesktopProject)));

        while (pending.Count > 0)
        {
            string project = pending.Pop();
            if (!visited.Add(project))
            {
                continue;
            }

            Assert.True(File.Exists(project), "Project file not found: " + project);
            XDocument document = XDocument.Load(project);
            foreach (XElement element in document.Descendants())
            {
                if (element.Name.LocalName == "PackageReference")
                {
                    string id = (element.Attribute("Include") ?? element.Attribute("Update"))?.Value.Trim() ?? string.Empty;
                    if (IsSpectre(id))
                    {
                        found.Add(RepoFiles.Relative(root, project) + ": " + id);
                    }
                }
                else if (element.Name.LocalName == "ProjectReference")
                {
                    string include = element.Attribute("Include")?.Value.Trim() ?? string.Empty;
                    string normalized = include.Replace('\\', Path.DirectorySeparatorChar);
                    string full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project)!, normalized));
                    if (Path.GetFileNameWithoutExtension(full) == "Context")
                    {
                        found.Add(RepoFiles.Relative(root, project) + ": the console app (Spectre)");
                    }

                    pending.Push(full);
                }
            }
        }

        Assert.True(visited.Count >= 2, "Context.Desktop should reference Context.Core");
        Assert.True(found.Count == 0, "Spectre reaches Context.Desktop: " + string.Join(", ", found));
    }

    [Fact]
    public void DesktopRestoredGraph_HasNoSpectrePackage()
    {
        string root = RepoFiles.Root();
        string path = Path.Combine(root, "src/Context.Desktop/obj/project.assets.json");
        Assert.True(File.Exists(path), path + " is missing. Run `dotnet restore` first.");

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement libraries = document.RootElement.GetProperty("libraries");
        string[] found = libraries.EnumerateObject()
            .Select(p => p.Name.Split('/')[0])
            .Where(IsSpectre)
            .Distinct()
            .ToArray();

        Assert.Contains(libraries.EnumerateObject(), p => p.Name.StartsWith("Photino.Blazor/", StringComparison.Ordinal));
        Assert.True(found.Length == 0, "Context.Desktop's restored graph has Spectre: " + string.Join(", ", found));
    }

    [Fact]
    public void DesktopSources_DoNotMentionSpectre()
    {
        string root = RepoFiles.Root();
        string[] found = RepoFiles.Sources(root, RepoFiles.DesktopFolder, ".cs", ".razor", ".csproj", ".props")
            .Where(f => File.ReadAllText(Path.Combine(root, f)).Contains("Spectre", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        Assert.True(found.Length == 0, "Files in Context.Desktop mention Spectre: " + string.Join(", ", found));
    }

    // 094 AC-12: Jint runs the editor bundle in tests only; it never reaches a shipped project.
    [Theory]
    [InlineData("src/Context.Desktop/Context.Desktop.csproj")]
    [InlineData("src/Context.Core/Context.Core.csproj")]
    [InlineData("src/Context/Context.csproj")]
    public void ShippedProjects_HaveNoJint(string project)
    {
        string path = Path.Combine(RepoFiles.Root(), project);
        Assert.True(File.Exists(path), "Project file not found: " + path);

        Assert.DoesNotContain("Jint", File.ReadAllText(path), StringComparison.OrdinalIgnoreCase);
    }

    // 094 AC-12: the editor's npm packages are pinned to exact versions.
    [Fact]
    public void EditorPackages_AreExactVersions()
    {
        string path = Path.Combine(RepoFiles.Root(), "src/Context.Desktop/editor/package.json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        Assert.False(document.RootElement.TryGetProperty("dependencies", out _), "The editor bundles everything; use devDependencies.");
        JsonElement packages = document.RootElement.GetProperty("devDependencies");

        string[] loose = packages.EnumerateObject()
            .Where(p => !System.Text.RegularExpressions.Regex.IsMatch(p.Value.GetString() ?? string.Empty, @"^\d+\.\d+\.\d+$"))
            .Select(p => p.Name + "@" + p.Value.GetString())
            .ToArray();

        Assert.Contains(packages.EnumerateObject(), p => p.Name == "prosemirror-markdown");
        Assert.True(loose.Length == 0, "Editor packages without an exact version: " + string.Join(", ", loose));
    }

    // 263 AC-9: Mermaid is pinned to exactly 12.3.0, and the license file covers the Mermaid frame bundle.
    [Fact]
    public void Mermaid_IsPinnedAndLicensed()
    {
        string editor = Path.Combine(RepoFiles.Root(), "src/Context.Desktop/editor");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(editor, "package.json")));
        Assert.Equal("12.3.0", document.RootElement.GetProperty("devDependencies").GetProperty("mermaid").GetString());

        string licenses = File.ReadAllText(Path.Combine(editor, "THIRD-PARTY-LICENSES.txt"));
        Assert.Contains("mermaid 12.3.0 (MIT)", licenses, StringComparison.Ordinal);
        Assert.Contains("mermaid-frame.js", licenses, StringComparison.Ordinal);
    }

    // 283 AC-11: the syntax highlighter's packages are pinned and their licenses ship with editor.js.
    [Fact]
    public void Highlighter_IsPinnedAndLicensed()
    {
        string editor = Path.Combine(RepoFiles.Root(), "src/Context.Desktop/editor");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(editor, "package.json")));
        JsonElement dev = document.RootElement.GetProperty("devDependencies");
        Assert.Equal("3.3.0", dev.GetProperty("lowlight").GetString());
        Assert.Equal("11.11.2", dev.GetProperty("highlight.js").GetString());

        string licenses = File.ReadAllText(Path.Combine(editor, "THIRD-PARTY-LICENSES.txt"));
        int mermaidPart = licenses.IndexOf("Third-party software bundled into wwwroot/mermaid/mermaid-frame.js", StringComparison.Ordinal);
        int lowlight = licenses.IndexOf("lowlight 3.3.0 (MIT)", StringComparison.Ordinal);
        int highlight = licenses.IndexOf("highlight.js 11.11.2 (BSD-3-Clause)", StringComparison.Ordinal);
        Assert.InRange(lowlight, 0, mermaidPart);
        Assert.InRange(highlight, 0, mermaidPart);
        Assert.Contains("Copyright (c) 2006, Ivan Sagalaev.", licenses, StringComparison.Ordinal);
    }

    // 133 AC-4: Velopack (installer and updater) is a package of the desktop app only, at an exact version.
    [Fact]
    public void Velopack_IsReferencedOnlyByTheDesktopProject_AtAnExactVersion()
    {
        string root = RepoFiles.Root();
        XDocument desktop = XDocument.Load(Path.Combine(root, DesktopProject));
        XElement reference = Assert.Single(
            desktop.Descendants("PackageReference"),
            e => e.Attribute("Include")?.Value == "Velopack");
        Assert.Matches(@"^\d+\.\d+\.\d+$", reference.Attribute("Version")?.Value ?? string.Empty);

        foreach (string project in new[]
        {
            "src/Context.Core/Context.Core.csproj", "src/Context/Context.csproj",
            "tests/Context.Tests/Context.Tests.csproj", "tests/Context.Desktop.Tests/Context.Desktop.Tests.csproj",
        })
        {
            Assert.DoesNotContain("Velopack", File.ReadAllText(Path.Combine(root, project)), StringComparison.OrdinalIgnoreCase);
        }

        // Core and the console app never get it through a reference either.
        foreach (string assets in new[] { "src/Context.Core/obj/project.assets.json", "src/Context/obj/project.assets.json" })
        {
            string path = Path.Combine(root, assets);
            Assert.True(File.Exists(path), path + " is missing. Run `dotnet restore` first.");
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            Assert.DoesNotContain(
                document.RootElement.GetProperty("libraries").EnumerateObject(),
                p => p.Name.StartsWith("Velopack", StringComparison.OrdinalIgnoreCase));
        }
    }

    private static void AssertAppSdkVersion(string package, string expected, string[] found)
    {
        Assert.True(
            found.Length > 0 && found.All(v => v == expected),
            package + ": expected version " + expected + ", found "
                + (found.Length == 0 ? "no entry" : string.Join(", ", found.Distinct()))
                + ". Before you change the version here, follow " + AppSdkChecklistFile
                + ", \"" + AppSdkChecklist + "\".");
    }

    private static bool IsSpectre(string name) => name.StartsWith("Spectre", StringComparison.OrdinalIgnoreCase);

    // 136 AC-10: sensitive notes use only what .NET ships; the desktop project gets no new package. 583 adds the
    // Windows App SDK's title bar package, for the Windows target only. 1125 adds Verdict's decision screen, pinned to
    // one version in the csproj and in both lock files that restore it.
    [Fact]
    public void DesktopProject_HasExactlyItsThreePackages()
    {
        XDocument desktop = XDocument.Load(Path.Combine(RepoFiles.Root(), DesktopProject));
        List<XElement> references = [.. desktop.Descendants("PackageReference")];

        Assert.Equal(
            ["Photino.Blazor", "Velopack", "Verdict.DecisionUi"],
            references
                .Where(e => e.Parent?.Attribute("Condition") is null && e.Attribute("Condition") is null)
                .Select(e => e.Attribute("Include")?.Value ?? string.Empty)
                .Order(StringComparer.Ordinal)
                .ToArray());
        Assert.Equal(
            "[0.2.0]",
            Assert.Single(references, e => e.Attribute("Include")?.Value == "Verdict.DecisionUi").Attribute("Version")?.Value);
        foreach (string file in new[] { "src/Context.Desktop/packages.lock.json", "tests/Context.Desktop.Tests/packages.lock.json" })
        {
            using JsonDocument locked = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoFiles.Root(), file)));
            List<JsonElement> entries = [.. locked.RootElement.GetProperty("dependencies").EnumerateObject()
                .SelectMany(target => target.Value.EnumerateObject())
                .Where(p => p.Name == "Verdict.DecisionUi")
                .Select(p => p.Value)];
            Assert.NotEmpty(entries);
            Assert.All(entries, e => Assert.Equal("0.2.0", e.GetProperty("resolved").GetString()));
            Assert.All(entries, e => Assert.NotEqual(string.Empty, e.GetProperty("contentHash").GetString()));
        }

        XElement windowsOnly = Assert.Single(
            references, e => e.Parent?.Attribute("Condition") is not null || e.Attribute("Condition") is not null);
        Assert.Equal("Microsoft.WindowsAppSDK.InteractiveExperiences", windowsOnly.Attribute("Include")?.Value);
        Assert.Contains(
            "net10.0-windows10.0.19041.0",
            (windowsOnly.Parent?.Attribute("Condition") ?? windowsOnly.Attribute("Condition"))!.Value,
            StringComparison.Ordinal);
    }

    // 583: the App SDK's self-contained step runs mt.exe and its resource index MakePri.exe, so both are on only when
    // the build runs on Windows; off Windows self-contained is false (unset, the App SDK turns it on), and the desktop
    // folder's Directory.Build.targets keeps the App SDK's runtime package check to Windows. The Linux CI still builds
    // the Windows target: both target frameworks stay unconditional.
    [Fact]
    public void DesktopProject_SelfContainedAppSdk_OnlyWhenBuildingOnWindows()
    {
        const string OnWindows = "$([MSBuild]::IsOSPlatform('Windows'))";
        const string OffWindows = "!$([MSBuild]::IsOSPlatform('Windows'))";
        string root = RepoFiles.Root();
        XDocument desktop = XDocument.Load(Path.Combine(root, DesktopProject));

        Assert.Equal(
            [(OnWindows, "true"), (OffWindows, "false")],
            desktop.Descendants("WindowsAppSDKSelfContained")
                .Select(e => (e.Attribute("Condition")?.Value ?? string.Empty, e.Value))
                .ToArray());
        XElement pri = Assert.Single(desktop.Descendants("AppxGeneratePriEnabled"));
        Assert.Equal((OffWindows, "false"), (pri.Attribute("Condition")?.Value ?? string.Empty, pri.Value));
        Assert.All(
            desktop.Descendants("WindowsAppSDKSelfContained").Append(pri),
            e => Assert.Contains(
                "net10.0-windows10.0.19041.0", e.Parent?.Attribute("Condition")?.Value, StringComparison.Ordinal));
        XElement frameworks = Assert.Single(desktop.Descendants("TargetFrameworks"));
        Assert.Equal("net10.0;net10.0-windows10.0.19041.0", frameworks.Value);
        Assert.Null(frameworks.Attribute("Condition"));
        Assert.Null(frameworks.Parent?.Attribute("Condition"));

        XDocument targets = XDocument.Load(Path.Combine(root, "src/Context.Desktop/Directory.Build.targets"));
        XElement check = Assert.Single(targets.Root!.Elements("Target"));
        Assert.Equal("WindowsAppSDKFrameworkPackageDependentWithoutPackages", check.Attribute("Name")?.Value);
        Assert.StartsWith(OnWindows + " and ", check.Attribute("Condition")?.Value, StringComparison.Ordinal);
        Assert.Single(check.Elements("Error"));
    }

    // 1176 AC-1, AC-3: Directory.Build.targets replaces a target of the App SDK's Base package, so a new version of
    // either package needs the checklist first. Base comes in through InteractiveExperiences, so only the lock file
    // has it.
    [Fact]
    public void WindowsAppSdk_VersionsArePinned_UntilTheChecklistIsDone()
    {
        string root = RepoFiles.Root();
        XDocument desktop = XDocument.Load(Path.Combine(root, DesktopProject));
        string[] referenced = desktop.Descendants("PackageReference")
            .Where(e => e.Attribute("Include")?.Value == AppSdkPackage)
            .Select(e => e.Attribute("Version")?.Value ?? "no version")
            .ToArray();
        AssertAppSdkVersion(AppSdkPackage, AppSdkVersion, referenced);

        using JsonDocument locked = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(root, "src/Context.Desktop/packages.lock.json")));
        string[] resolved = locked.RootElement.GetProperty("dependencies").EnumerateObject()
            .SelectMany(target => target.Value.EnumerateObject())
            .Where(p => p.Name == AppSdkBasePackage)
            .Select(p => p.Value.GetProperty("resolved").GetString() ?? "no version")
            .ToArray();
        AssertAppSdkVersion(AppSdkBasePackage, AppSdkBaseVersion, resolved);
    }

    // 1176 AC-2, AC-4, AC-5: the checklist the version test points to is there, with its steps in order.
    [Fact]
    public void ReleaseDocs_HaveTheWindowsAppSdkChecklist_InOrder()
    {
        string[] lines = File.ReadAllLines(Path.Combine(RepoFiles.Root(), AppSdkChecklistFile));
        int heading = Array.IndexOf(lines, "### " + AppSdkChecklist);
        Assert.True(heading >= 0, AppSdkChecklistFile + " has no heading \"### " + AppSdkChecklist + "\".");
        string section = string.Join('\n', lines.Skip(heading + 1).TakeWhile(l => !l.StartsWith('#')));

        int position = 0;
        foreach (string part in new[]
        {
            "WindowsAppSDKFrameworkPackageDependentWithoutPackages",
            "Microsoft.WindowsAppSDK.Base.targets",
            "-warnaserror",
            "dotnet publish src/Context.Desktop -c Release --self-contained -f net10.0-windows10.0.19041.0 -r win-x64",
            "DesktopDependencyTests",
        })
        {
            int found = section.IndexOf(part, position, StringComparison.Ordinal);
            Assert.True(
                found >= 0,
                AppSdkChecklistFile + ", " + AppSdkChecklist + ": \"" + part + "\" is missing or out of order.");
            position = found + part.Length;
        }
    }

    // 217 AC-8: Outlook is read late-bound through dynamic: no Office interop assembly and no Outlook package, in the
    // assembly's references or the desktop's lock file.
    [Fact]
    public void Desktop_HasNoOfficeInterop()
    {
        string[] found = typeof(DesktopState).Assembly.GetReferencedAssemblies()
            .Select(r => r.Name ?? string.Empty)
            .Where(n => n.Contains("Office", StringComparison.OrdinalIgnoreCase) || n.Contains("Outlook", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        string lockFile = File.ReadAllText(Path.Combine(RepoFiles.Root(), "src/Context.Desktop/packages.lock.json"));

        Assert.Empty(found);
        Assert.DoesNotContain("Office", lockFile, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Outlook", lockFile, StringComparison.OrdinalIgnoreCase);
    }
}
