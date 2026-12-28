using System.Text.Json;

namespace Context.Tests;

/// <summary>
/// Job 1096: an AI summary's section added at the end of a note, on the bundled editor.js in Jint (no browser, no DOM).
/// The hook types an "x" at the start of the note first, so <c>typed</c> is the exact text before the section.
/// </summary>
public sealed class SummaryBundleTests : IClassFixture<EditorBundle>
{
    private const string Reply = "One. Two.\nThree.\n\n### Decisions\n- Ship it\n\n### Next steps\n- Call Bob\n- Write the plan";

    private const string Section =
        "## Summary\n\nOne. Two.\nThree.\n\n### Decisions\n\n- Ship it\n\n### Next steps\n\n- Call Bob\n- Write the plan\n\n"
            + "*Written by Claude on 2026-10-29*\n";

    private const string Bullets =
        "- ## Summary\n  - One. Two.\n  - Three.\n  - Decisions\n    - Ship it\n  - Next steps\n    - Call Bob\n    - Write the plan\n"
            + "  - *Written by Claude on 2026-10-29*\n";

    private readonly EditorBundle bundle;

    public SummaryBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
    }

    // AC-2, AC-7: a prose note keeps its text exactly and gets the section below it; one undo takes it out again.
    [Theory]
    [InlineData("# Plan\n\nHello\n", "# Plan\n\nxHello\n")]
    [InlineData("# Plan\n\nHello\n\n- a\n- b\n", "# Plan\n\nxHello\n\n- a\n- b\n")]
    [InlineData("# Plan\n\nHello\n\n```\ncode\n```\n", "# Plan\n\nxHello\n\n```\ncode\n```\n")]
    public void Prose_SectionAtTheEnd_OneUndo(string note, string typed)
    {
        Added added = Append(note, outline: false, times: 1);

        Assert.False(added.Outline);
        Assert.Equal(typed, added.Typed);
        Assert.Equal(typed + "\n" + Section, added.Markdown);
        Assert.Equal(typed, added.Undone);
        Assert.Equal(added.Markdown, added.Again);
    }

    // AC-3, AC-7: with a section already there the next one goes below it and the older one stays; one undo takes only
    // the newer one out.
    [Fact]
    public void Prose_Twice_OlderSectionUnchanged()
    {
        Added added = Append("# Plan\n\nHello\n", outline: false, times: 2);

        Assert.Equal(added.Typed + "\n" + Section + "\n" + Section, added.Markdown);
        Assert.Equal(added.Typed + "\n" + Section, added.Undone);

        Added onSaved = Append("# Plan\n\nHello\n\n" + Section, outline: false, times: 1);
        Assert.Equal("# Plan\n\nxHello\n\n" + Section + "\n" + Section, onSaved.Markdown);
        Assert.Equal(onSaved.Typed, onSaved.Undone);
    }

    // AC-8: an outline note gets one bullet with everything else below it, and stays an outline note.
    [Fact]
    public void Outline_OneBulletAtTheEnd_StaysOutline()
    {
        Added added = Append("- a\n  - b\n- c\n", outline: true, times: 1);

        Assert.True(added.Outline);
        Assert.Equal("- xa\n  - b\n- c\n", added.Typed);
        Assert.Equal(added.Typed + Bullets, added.Markdown);
        Assert.Equal(added.Typed, added.Undone);
        Assert.Equal(added.Markdown, added.Again);
        Assert.True(IsOutline(added.Markdown));
    }

    // AC-3, AC-8: the second one is a bullet of its own below the first.
    [Fact]
    public void Outline_Twice_OlderSectionUnchanged()
    {
        Added added = Append("- a\n", outline: true, times: 2);

        Assert.Equal("- xa\n" + Bullets + Bullets, added.Markdown);
        Assert.Equal("- xa\n" + Bullets, added.Undone);
        Assert.True(IsOutline(added.Markdown));
    }

    // AC-9: Markdown in the reply opens no heading, code block or image of its own in the editor either; with a marker as
    // text line, label and item the section has the four blocks of its own and one heading per label.
    [Theory]
    [InlineData("# big")]
    [InlineData("```js")]
    [InlineData("~~~")]
    [InlineData("![a](b.png)")]
    [InlineData("- - 1. deep")]
    [InlineData("LATER [ ] x")]
    [InlineData("> quoted")]
    [InlineData("===")]
    [InlineData("---")]
    [InlineData("    code")]
    [InlineData("<b>x</b>")]
    [InlineData("a | b")]
    public void Markers_AddNoBlockOfTheirOwn(string marker)
    {
        AiSummary? read = AiSummary.Read($"First.\n{marker}\n\n### Label {marker}\n- {marker}\n- last");
        Assert.NotNull(read);
        string json = read.SectionJson(new DateOnly(2026, 10, 29));

        string prose = Append("Hello\n", outline: false, times: 1, json).Markdown;
        Assert.Equal(
            ["paragraph", "heading", "paragraph", "heading", "bullet_list", "paragraph"],
            Blocks(prose).Select(b => b.GetProperty("type").GetString()));
        Assert.DoesNotContain("\"image\"", bundle.Json($"ContextEditor.docJson({JsonSerializer.Serialize(prose)})"), StringComparison.Ordinal);
        Assert.True(IsOutline(Append("- a\n", outline: true, times: 1, json).Markdown));
    }

    // AC-9: numbers that stay (dates, ordinals) are in the note exactly as AiSummary composed them, in both forms, and the
    // editor writes them back unchanged when the note is opened again.
    [Theory]
    [InlineData("3. Quartal gut.\n5. Oktober frei.\n\n### 15. November\n- 15. November: Angebot schicken\n- 3. Mai\n7. Mai")]
    [InlineData("15. 11. 2026\n\n### 15. 11. 2026\n- 15. 11. 2026\n- 15. 11. Angebot schicken\n- 1. 15. November")]
    [InlineData("First.\n9. 8. 2026 ist Termin.\n\n### 01) Mai\n- 15. 01. 2027\n- 01) Mai\n- 0. 5. Mai")]
    [InlineData("15. 01. 2027 ist Termin.")]
    public void KeptNumbers_StayAsComposed(string reply)
    {
        AiSummary? read = AiSummary.Read(reply);
        Assert.NotNull(read);
        DateOnly day = new DateOnly(2026, 10, 29);
        string json = read.SectionJson(day);

        Added prose = Append("Hello\n", outline: false, times: 1, json);
        Assert.Equal(prose.Typed + "\n" + read.ProseSection(day) + "\n", prose.Markdown);
        Assert.Equal(prose.Markdown, RoundTrip(prose.Markdown));

        Added outline = Append("- a\n", outline: true, times: 1, json);
        Assert.Equal(outline.Typed + read.OutlineSection(day) + "\n", outline.Markdown);
        Assert.Equal(outline.Markdown, RoundTrip(outline.Markdown));
        Assert.True(IsOutline(outline.Markdown));
    }

    private string RoundTrip(string markdown) =>
        JsonDocument.Parse(bundle.Json($"ContextEditor.roundTrip({JsonSerializer.Serialize(markdown)})")).RootElement.GetString()!;

    private Added Append(string note, bool outline, int times, string? json = null)
    {
        json ??= AiSummary.Read(Reply)!.SectionJson(new DateOnly(2026, 10, 29));
        string call = "ContextEditor.appendedSummaryJson("
            + $"{JsonSerializer.Serialize(note)}, \"Plan\", {(outline ? "true" : "false")}, {JsonSerializer.Serialize(json)}, {times})";
        string text = JsonDocument.Parse(bundle.Json(call)).RootElement.GetString()!;
        JsonElement added = JsonDocument.Parse(text).RootElement;
        return new Added(
            added.GetProperty("outline").GetBoolean(),
            added.GetProperty("typed").GetString()!,
            added.GetProperty("markdown").GetString()!,
            added.GetProperty("undone").GetString()!,
            added.GetProperty("again").GetString()!);
    }

    private bool IsOutline(string markdown) =>
        JsonDocument.Parse(bundle.Json($"ContextEditor.isOutlineBody({JsonSerializer.Serialize(markdown)})")).RootElement.GetBoolean();

    private List<JsonElement> Blocks(string markdown)
    {
        JsonElement doc = JsonDocument.Parse(bundle.Json($"ContextEditor.docJson({JsonSerializer.Serialize(markdown)})")).RootElement;
        if (doc.ValueKind == JsonValueKind.String)
        {
            doc = JsonDocument.Parse(doc.GetString()!).RootElement;
        }

        return doc.GetProperty("content").EnumerateArray().ToList();
    }

    private sealed record Added(bool Outline, string Typed, string Markdown, string Undone, string Again);
}
