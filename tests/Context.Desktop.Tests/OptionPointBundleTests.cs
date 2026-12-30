using System.Text.Json;

namespace Context.Tests;

// Job 1110: Enter and Alt-Enter in a pro or con of an option, and which lists show the sign, in the bundled editor.js run
// in Jint (no browser, no DOM), checked against what Core reads.
public sealed class OptionPointBundleTests : IClassFixture<EditorBundle>
{
    private const string Head = "?d Which database?\n\n- Postgres\n";

    private readonly EditorBundle bundle;

    public OptionPointBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
    }

    private static string Js(string text) => JsonSerializer.Serialize(text);

    // The markdown after keys on markdown (⟦ marks the caret, ⟧ the selection's end), with ⟦ at the caret.
    private string Run(string markdown, bool outline, string[] collapsed, params string[] keys)
    {
        string call = $"ContextEditor.collapseJson({Js(markdown)}, {JsonSerializer.Serialize(collapsed)}, "
            + $"{JsonSerializer.Serialize(keys)}, {(outline ? "true" : "false")})";
        using JsonDocument outer = JsonDocument.Parse(bundle.Json(call));
        using JsonDocument doc = JsonDocument.Parse(outer.RootElement.GetString()!);
        return doc.RootElement.GetProperty("caret").GetString()!;
    }

    // An outline note holds bullets only, so there the first paragraph is a bullet and the list right after it its own.
    private static string In(bool outline, string markdown)
    {
        if (!outline || markdown.StartsWith("- ", StringComparison.Ordinal))
        {
            return markdown;
        }

        string[] lines = markdown.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return "- " + string.Join("\n  ", lines) + "\n";
    }

    private static string Plain(string markdown) =>
        markdown.Replace("⟦", "", StringComparison.Ordinal).Replace("⟧", "", StringComparison.Ordinal);

    // The expected text in both kinds of note, and one Mod-z takes the key back.
    private void AssertKey(string markdown, string key, string expected)
    {
        foreach (bool outline in new[] { true, false })
        {
            string opened = In(outline, markdown);
            Assert.Equal(In(outline, expected), Run(opened, outline, [], key));
            Assert.Equal(Plain(opened), Plain(Run(opened, outline, [], key, "Mod-z")));
        }
    }

    private static DecisionOptions Read(string markdown) => Assert.Single(DecisionOptions.Read(
        markdown, DecisionParser.Parse(markdown).Where(d => d.Open).Select(d => d.Line).ToList()));

    // The points of markdown that show a sign, as "pro text" or "con text".
    private string[] Signs(string markdown)
    {
        string json = JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.optionPointsJson({Js(markdown)})"))!;
        return JsonSerializer.Deserialize<string[][]>(json)!.Select(p => p[0] + " " + p[1]).ToArray();
    }

    // Review round 1: Enter after a pro or con and typing on gives a second one that Core reads.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Enter_AfterAPoint_TypedTextIsReadAsTheNextOne(bool outline)
    {
        string pros = Plain(Run(In(outline, Head + "  - + we know it⟦\n"), outline, [], "Enter", "type:easy backups"));
        Assert.Equal(In(outline, Head + "  - + we know it\n  - + easy backups\n"), pros);
        Assert.Equal(["we know it", "easy backups"], Assert.Single(Read(pros).Options).Pros);

        string con = In(outline, Head + "  - + free\n  - - slow⟦\n- SQLite\n");
        string cons = Plain(Run(con, outline, [], "Enter", "type:big"));
        Assert.Equal(In(outline, Head + "  - + free\n  - - slow\n  - - big\n- SQLite\n"), cons);
        DecisionOption option = Read(cons).Options[0];
        Assert.Equal(["free"], option.Pros);
        Assert.Equal(["slow", "big"], option.Cons);
    }

    // The middle, a selection and the start of the text; a point of a decided question works the same.
    [Theory]
    [InlineData("  - + we ⟦know\n", "  - + we \n  - + ⟦know\n")]
    [InlineData("  - - a⟦b⟧c\n", "  - - a\n  - - ⟦c\n")]
    [InlineData("  - + ⟦ab\n  - - c\n", "  - + \n  - + ⟦ab\n  - - c\n")]
    [InlineData("  - + a⟦\n  - + b\n", "  - + a\n  - + ⟦\n  - + b\n")]
    public void Enter_InAPoint_SplitsTheBulletAroundIt(string points, string expected)
    {
        AssertKey(Head + points, "Enter", Head + expected);
        string decided = Head.Replace("?d", "!d", StringComparison.Ordinal);
        AssertKey(decided + points, "Enter", decided + expected);
    }

    // An empty point becomes a plain empty bullet, where the other sign can be typed.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Enter_InAnEmptyPoint_MakesAPlainBullet(bool outline)
    {
        string point = In(outline, Head + "  - + we know it⟦\n");

        Assert.Equal(In(outline, Head + "  - + we know it\n  - ⟦\n"), Run(point, outline, [], "Enter", "Enter"));
        string other = Plain(Run(point, outline, [], "Enter", "Enter", "type:- needs a server"));
        DecisionOption option = Assert.Single(Read(other).Options);
        Assert.Equal(["we know it"], option.Pros);
        Assert.Equal(["needs a server"], option.Cons);
    }

    // A "- - x" that is no pro or con keeps today's Enter: the new bullet joins its own list.
    [Theory]
    [InlineData("- - a⟦\n", "- - a\n  - ⟦\n")]
    [InlineData("Text\n\n- x\n  - - a⟦\n", "Text\n\n- x\n  - - a\n    - ⟦\n")]
    public void Enter_InANestedListElsewhere_IsUnchanged(string markdown, string expected)
    {
        AssertKey(markdown, "Enter", expected);
    }

    // Only what Core reads as a pro or con shows the sign.
    [Theory]
    [InlineData("?d q\n\n- a\n  - + p\n  - - c\n- b\n  - - d\n", "pro p", "con c", "con d")]
    [InlineData("- ?d q\n  - a\n    - + p\n    - - c\n", "pro p", "con c")]
    [InlineData("?d q\n\n- a\n  - + p\n    + deeper\n", "pro p")]
    [InlineData("?d q\n\n- a\n  - x\n    - + p\n")]
    [InlineData("?d q\n\n- + top\n")]
    [InlineData("?d q\n\n- ?d other\n  - + p\n")]
    [InlineData("?d q\n\nText\n\n- a\n  - + p\n")]
    [InlineData("?d q\n\n1. a\n   - + p\n")]
    public void Signs_AreThePointsCoreReads(string markdown, params string[] expected)
    {
        Assert.Equal(expected, Signs(markdown));
        int first = DecisionParser.Parse(markdown).First(d => d.Open).Line;
        DecisionOptions read = Assert.Single(DecisionOptions.Read(markdown, [first]));
        Assert.Equal(
            expected.Order(StringComparer.Ordinal),
            read.Options.SelectMany(o => o.Pros.Select(p => "pro " + p).Concat(o.Cons.Select(c => "con " + c)))
                .Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Signs_NoneOutsideAQuestion()
    {
        Assert.Empty(Signs("Text\n\n- a\n  - - b\n  - + c\n"));
        Assert.Equal(["pro p"], Signs("!d ab12-1 q\n\n- a\n  - + p\n"));
    }
}
