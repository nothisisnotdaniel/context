using Jint;
using Jint.Runtime;

namespace Context.Tests;

// 525: the editor-bundle engines stop a runaway script by a count of statements, not by the clock, so a busy machine
// can't fail a sound script; every engine of the bundle tests is made by BundleEngine.
public sealed class BundleEngineTests
{
    [Fact]
    public void RunawayScript_IsStoppedByTheStatementCount()
    {
        Engine engine = BundleEngine.Create();

        Assert.Throws<StatementsCountOverflowException>(() => engine.Execute("while (true) { }"));
    }

    [Fact]
    public void CountStartsAgainOnEachCall()
    {
        Engine engine = BundleEngine.Create();
        string loop = $"var n = 0; while (n < {BundleEngine.MaxStatements / 2}) {{ n++; }} n";

        Assert.Equal(BundleEngine.MaxStatements / 2, engine.Evaluate(loop).AsNumber());
        Assert.Equal(BundleEngine.MaxStatements / 2, engine.Evaluate(loop).AsNumber());
    }

    [Fact]
    public void EveryEngineOfTheTests_ComesFromBundleEngine()
    {
        string folder = Path.Combine(RepoFiles.Root(), "tests", "Context.Desktop.Tests");
        string obj = Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar;
        string bin = Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar;
        string[] offenders = Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(obj, StringComparison.Ordinal) && !f.Contains(bin, StringComparison.Ordinal))
            .Where(f => Path.GetFileName(f) != "BundleEngine.cs" && Path.GetFileName(f) != "BundleEngineTests.cs")
            .Where(f => File.ReadAllText(f).Contains("new Engine(", StringComparison.Ordinal)
                || File.ReadAllText(f).Contains("TimeoutInterval(", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)
            .ToArray()!;

        Assert.Empty(offenders);
    }
}
