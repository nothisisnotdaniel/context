using System.Text.Json;

namespace Context.Tests;

// Job 1106: Enter and Alt-Enter on a bullet with sub-bullets and on a heading bullet in the bundled editor.js, run in
// Jint (no browser, no DOM) through the collapseJson hook, each case as an outline note and as an ordinary one.
public sealed class EnterBulletBundleTests : IClassFixture<EditorBundle>
{
    private readonly EditorBundle bundle;

    public EnterBulletBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
    }

    private sealed record Result(bool[] Handled, string Caret, string[] Collapsed);

    // Runs keys on markdown (⟦ marks the caret, ⟧ the selection's end) opened with the collapsed paths; Caret is the
    // markdown afterwards with ⟦ at the caret.
    private Result Run(string markdown, bool outline, string[] collapsed, params string[] keys)
    {
        string call = "ContextEditor.collapseJson(" + JsonSerializer.Serialize(markdown) + ", " + JsonSerializer.Serialize(collapsed)
            + ", " + JsonSerializer.Serialize(keys) + ", " + (outline ? "true" : "false") + ")";
        using JsonDocument outer = JsonDocument.Parse(bundle.Json(call));
        using JsonDocument doc = JsonDocument.Parse(outer.RootElement.GetString()!);
        JsonElement root = doc.RootElement;
        return new Result(
            root.GetProperty("handled").EnumerateArray().Select(e => e.GetBoolean()).ToArray(),
            root.GetProperty("caret").GetString()!,
            root.GetProperty("collapsed").EnumerateArray().Select(e => e.GetString()!).ToArray());
    }

    // The result of key is expected (with the caret at ⟦) in both kinds of note, and one Mod-z takes it back.
    private void AssertKey(string markdown, string key, string expected)
    {
        foreach (bool outline in new[] { true, false })
        {
            Result result = Run(markdown, outline, [], key);
            Assert.Equal([true], result.Handled);
            Assert.Equal(expected, result.Caret);

            Result undone = Run(markdown, outline, [], key, "Mod-z");
            Assert.Equal(Plain(markdown), Plain(undone.Caret));
        }
    }

    private static string Plain(string markdown) =>
        markdown.Replace("⟦", "", StringComparison.Ordinal).Replace("⟧", "", StringComparison.Ordinal);

    // AC-1, AC-7, AC-9: at the end of an expanded bullet with sub-bullets the new bullet is its first sub-bullet, a plain
    // one after a task and after an empty bullet too.
    [Theory]
    [InlineData(
        "- ## Journal\n  - ### Today⟦\n    - #### Mikas\n    - #### Vasco\n  - ### Tomorrow\n",
        "- ## Journal\n  - ### Today\n    - ⟦\n    - #### Mikas\n    - #### Vasco\n  - ### Tomorrow\n")]
    [InlineData("- a⟦\n  - b\n- c\n", "- a\n  - ⟦\n  - b\n- c\n")]
    [InlineData("- a⟦\n  1. b\n- c\n", "- a\n  1. ⟦\n  2. b\n- c\n")]
    [InlineData("- LATER a⟦\n  - LATER b\n", "- LATER a\n  - ⟦\n  - LATER b\n")]
    [InlineData("- a\n\n  more⟦\n\n  - b\n", "- a\n\n  more\n\n  - ⟦\n  - b\n")]
    [InlineData("- a⟦\n\n  more\n\n  - b\n", "- a\n\n  more\n\n  - ⟦\n  - b\n")]
    [InlineData("- ⟦\n  - b\n- c\n", "- \n  - ⟦\n  - b\n- c\n")]
    [InlineData("- a\n  - ⟦\n    - b\n  - c\n", "- a\n  - \n    - ⟦\n    - b\n  - c\n")]
    [InlineData("- LATER ⟦\n  - b\n", "- LATER \n  - ⟦\n  - b\n")]
    public void Enter_AtTheEndOfAParent_AddsTheFirstSubBullet(string markdown, string expected)
    {
        AssertKey(markdown, "Enter", expected);
    }

    // AC-2, AC-9: in front of a heading the new plain bullet goes above it, and the bullet keeps its heading and
    // its sub-bullets; in the middle the second part is a plain bullet; at the end the new bullet is plain.
    [Theory]
    [InlineData("- ### Today\n  - #### ⟦Mikas\n  - #### Vasco\n", "- ### Today\n  - \n  - #### ⟦Mikas\n  - #### Vasco\n")]
    [InlineData("- ## ⟦a\n  - b\n", "- \n- ## ⟦a\n  - b\n")]
    [InlineData("- x\n\n  ## ⟦a\n", "- x\n\n- ## ⟦a\n")]
    [InlineData("- ## Mi⟦kas\n- c\n", "- ## Mi\n- ⟦kas\n- c\n")]
    [InlineData("- ## Mi⟦kas\n  - b\n", "- ## Mi\n- ⟦kas\n  - b\n")]
    [InlineData("- ## Mikas⟦\n- c\n", "- ## Mikas\n- ⟦\n- c\n")]
    [InlineData("- ## M⟦ik⟧as\n", "- ## M\n- ⟦as\n")]
    [InlineData("- ## ⟦Mi⟧kas\n", "- \n- ## ⟦kas\n")]
    public void Enter_InAHeadingBullet_NeverCopiesTheHeading(string markdown, string expected)
    {
        AssertKey(markdown, "Enter", expected);
    }

    // AC-2: a heading further down in its bullet starts the new bullet itself, with what follows it.
    [Fact]
    public void Enter_InFrontOfALaterHeading_StartsTheNewBulletThere()
    {
        AssertKey("- x\n\n  ## ⟦a\n\n  - b\n", "Enter", "- x\n\n- ## ⟦a\n\n  - b\n");
    }

    // AC-3: an empty sub-bullet with bullets below it on its level: both keys are handled and change nothing.
    [Theory]
    [InlineData("- a\n  - ⟦\n  - b\n- c\n")]
    [InlineData("- a\n  - b\n  - ⟦\n  - c\n")]
    [InlineData("- a\n  - LATER ⟦\n  - b\n")]
    [InlineData("- a\n  - ## ⟦\n  - b\n")]
    public void Enter_OnAnEmptySubBulletAboveOthers_ChangesNothing(string markdown)
    {
        AssertKey(markdown, "Enter", markdown);
        AssertKey(markdown, "Alt-Enter", markdown);
    }

    // AC-4: no change for a bullet without sub-bullets and without a heading, and an empty last sub-bullet still moves
    // out (values recorded from the bundle before the change).
    [Theory]
    [InlineData("- a⟦\n- c\n", "- a\n- ⟦\n- c\n")]
    [InlineData("- x\n  - a⟦\n  - c\n", "- x\n  - a\n  - ⟦\n  - c\n")]
    [InlineData("- a⟦b\n", "- a\n- ⟦b\n")]
    [InlineData("- ⟦a\n", "- \n- ⟦a\n")]
    [InlineData("- a\n  - b\n  - ⟦\n- c\n", "- a\n  - b\n- ⟦\n- c\n")]
    [InlineData("- a\n  - ⟦\n- ## c\n", "- a\n- ⟦\n- ## c\n")]
    public void Enter_ElsewhereInAList_AsBefore(string markdown, string expected)
    {
        AssertKey(markdown, "Enter", expected);
    }

    // AC-4, AC-8: a collapsed bullet stays collapsed with its sub-bullets: the new bullet follows it at its end, and goes
    // above it in front of its heading.
    [Theory]
    [InlineData("- a⟦\n  - b\n- c\n", "- a\n  - b\n- ⟦\n- c\n", "0.0")]
    [InlineData("- ## a⟦\n  - b\n- c\n", "- ## a\n  - b\n- ⟦\n- c\n", "0.0")]
    [InlineData("- ## ⟦a\n  - b\n- c\n", "- \n- ## ⟦a\n  - b\n- c\n", "0.1")]
    public void Enter_OnACollapsedBullet_KeepsItCollapsed(string markdown, string expected, string collapsed)
    {
        foreach (bool outline in new[] { true, false })
        {
            Result result = Run(markdown, outline, ["0.0"], "Enter");

            Assert.Equal([true], result.Handled);
            Assert.Equal(expected, result.Caret);
            Assert.Equal([collapsed], result.Collapsed);
        }
    }

    // AC-6: Alt-Enter uses the same places and makes an unchecked task of the same kind on a task bullet.
    [Theory]
    [InlineData("- a⟦\n  - b\n", "- a\n  - ⟦\n  - b\n")]
    [InlineData("- DONE a⟦\n  - b\n", "- DONE a\n  - LATER ⟦\n  - b\n")]
    [InlineData("- GNOW a⟦\n  - b\n", "- GNOW a\n  - GLATER ⟦\n  - b\n")]
    [InlineData("- [>] a⟦\n  - b\n", "- [>] a\n  - LATER ⟦\n  - b\n")]
    [InlineData("- ## ⟦a\n", "- \n- ## ⟦a\n")]
    public void AltEnter_UsesTheSamePlaces(string markdown, string expected)
    {
        AssertKey(markdown, "Alt-Enter", expected);
    }

    // AC-2, AC-6: a heading typed in a task bullet: in front of it the new bullet goes above and the task stays on the
    // heading; in the middle the second part is no heading. Enter gives plain bullets, Alt-Enter tasks.
    [Theory]
    [InlineData("- GDONE ⟦ab\n", "Enter", "- \n- GDONE ## ⟦ab\n")]
    [InlineData("- GDONE ⟦ab\n", "Alt-Enter", "- GLATER \n- GDONE ## ⟦ab\n")]
    [InlineData("- LATER ⟦\n", "Enter", "- LATER ## x\n- ⟦y\n")]
    [InlineData("- LATER ⟦\n", "Alt-Enter", "- LATER ## x\n- LATER ⟦y\n")]
    public void EnterKeys_InATaskHeading(string markdown, string key, string expected)
    {
        foreach (bool outline in new[] { true, false })
        {
            string[] typed = markdown.Contains("ab", StringComparison.Ordinal)
                ? ["type:## ", key]
                : ["type:## y", "caret:0.0.0", "type:x", key];

            Assert.Equal(expected, Run(markdown, outline, [], typed).Caret);
        }
    }

    // AC-9: a heading outside a bullet still splits into two headings.
    [Fact]
    public void Enter_InAHeadingOutsideAList_AsBefore()
    {
        Assert.Equal("## a\n\n## ⟦b\n", Run("## a⟦b\n", false, [], "Enter").Caret);
    }
}
