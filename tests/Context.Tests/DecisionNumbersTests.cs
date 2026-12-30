namespace Context.Tests;

// 349 AC-3, AC-4, AC-5: numbering !d markers with the folder's prefix and adding the decision-folder line, as pure text.
public sealed class DecisionNumbersTests
{
    private static readonly Guid Own = new("11111111-2222-3333-4444-555555555555");

    private static readonly Guid Other = new("99999999-8888-7777-6666-555555555555");

    private static readonly DecisionFolder Folder = new("ab12", Own, true);

    private static readonly string Line = "decision-folder:: " + Own.ToString("D");

    private static int? Never(int count) => throw new InvalidOperationException("next must not be called");

    private static bool KeepAll(int number, string text) => true;

    private static bool KeepNone(int number, string text) => false;

    // Core's numbering for this folder as it is, with nothing saved as decided yet.
    private static DecisionEdits Apply(string text, Func<int, string, bool> keeps, Func<int, int?> next)
    {
        Guid? noteGuid = DecisionFolder.NoteGuid(text);
        return DecisionNumbers.Apply(
            text,
            Folder.Guid,
            prefix => Folder.Owns(prefix) && !Folder.Clashes(noteGuid, prefix),
            (_, number, decision) => keeps(number, decision),
            (_, _) => false,
            count => next(count) is int first ? (Folder.Prefix, first) : null);
    }

    // AC-3, AC-4: bare markers get consecutive own-prefix tokens in document order, next is called once with their
    // count, and the folder line goes after the title.
    [Fact]
    public void Apply_NumbersBareMarkers_InOrder_AddsFolderLine()
    {
        List<int> calls = [];
        DecisionEdits edits = Apply(
            "# Plan\n!d one\n\n- !d two\n\n!d three",
            KeepAll,
            count =>
            {
                calls.Add(count);
                return 40;
            });

        Assert.Equal($"# Plan\n{Line}\n!d ab12-40 one\n\n- !d ab12-41 two\n\n!d ab12-42 three", edits.Text);
        Assert.Equal(
            [new DecisionSet(0, null, "ab12-40"), new DecisionSet(1, null, "ab12-41"), new DecisionSet(2, null, "ab12-42")],
            edits.Set);
        Assert.Equal(Own, edits.Folder);
        Assert.True(edits.Changed);
        Assert.Equal([3], calls);
    }

    // AC-3: a plain number and an own token the callback refuses are replaced in place; an upper-case own token the
    // callback keeps and another graph's marker (1110 AC-10) stay as typed.
    [Fact]
    public void Apply_ReplacesPlainAndRefused_KeepsForeign()
    {
        string text = $"{Line}\n!d 12 plain\n\n!d zz99-3 other\n\n!d ab12-7 refused\n\n!d AB12-8 kept";
        DecisionEdits edits = Apply(text, (n, _) => n == 8, _ => 50);

        Assert.Equal(
            $"{Line}\n!d ab12-50 plain\n\n!d zz99-3 other\n\n!d ab12-51 refused\n\n!d AB12-8 kept",
            edits.Text);
        Assert.Equal(
            [new DecisionSet(0, "12", "ab12-50"), new DecisionSet(2, "ab12-7", "ab12-51")],
            edits.Set);
        Assert.Null(edits.Folder);
    }

    // AC-3: every other byte stays: CRLF, a BOM, tabs, a whole-line marker; the folder line takes the note's ending.
    [Fact]
    public void Apply_KeepsEveryOtherChar()
    {
        string text = "﻿!d\r\nOne\r\n\r\n!d\t two  \r\n\r\n!d\r\n";
        DecisionEdits edits = Apply(text, KeepAll, _ => 5);

        Assert.Equal($"﻿{Line}\r\n!d ab12-5\r\nOne\r\n\r\n!d ab12-6\t two  \r\n\r\n!d\r\n", edits.Text);
    }

    // AC-3: nothing to do gives the same instance and never asks for numbers.
    [Fact]
    public void Apply_NothingToDo_SameText()
    {
        string text = $"{Line}\n!d ab12-12 x\nsee #!d3\n\nDecision: old";
        DecisionEdits edits = Apply(text, KeepAll, Never);

        Assert.Same(text, edits.Text);
        Assert.False(edits.Changed);
        Assert.False(edits.Noteworthy);
    }

    // AC-4: a kept own token in a note without the line still gets it; a note with no title gets it as line 1.
    [Fact]
    public void Apply_KeptToken_AddsLineAsFirstLine()
    {
        DecisionEdits edits = Apply("!d ab12-4 x\n", KeepAll, Never);

        Assert.Equal($"{Line}\n!d ab12-4 x\n", edits.Text);
        Assert.Empty(edits.Set);
        Assert.Equal(Own, edits.Folder);
        Assert.True(edits.Changed);
    }

    // AC-4: after the title, the line joins an attribute block that follows blank lines.
    [Fact]
    public void Apply_FolderLine_JoinsAttributeBlock()
    {
        DecisionEdits edits = Apply("# T\n\nstatus:: open\n\n!d x", KeepAll, _ => 1);

        Assert.Equal($"# T\n\n{Line}\nstatus:: open\n\n!d ab12-1 x", edits.Text);
    }

    // 1110 AC-10: in another folder's note bare markers and plain numbers get this folder's prefix; its line stays, and
    // none is added.
    [Fact]
    public void Apply_ForeignNote_Numbered_LineStays()
    {
        string text = $"# T\ndecision-folder:: {Other:D}\n!d bare\n\n!d 12 plain";
        DecisionEdits edits = Apply(text, KeepNone, _ => 7);

        Assert.Equal($"# T\ndecision-folder:: {Other:D}\n!d ab12-7 bare\n\n!d ab12-8 plain", edits.Text);
        Assert.Null(edits.Folder);
        Assert.Equal(0, edits.Unnumbered);
    }

    // 1110 AC-10: the same with a decision-folder line whose value is no GUID.
    [Fact]
    public void Apply_BadFolderLine_Numbered_LineStays()
    {
        Assert.Equal(
            "decision-folder:: nope\n!d ab12-7 x",
            Apply("decision-folder:: nope\n!d x", KeepAll, _ => 7).Text);
    }

    // 1110 AC-1: questions and decisions share one series, in document order.
    [Fact]
    public void Apply_QuestionsAndDecisions_OneSeries()
    {
        DecisionEdits edits = Apply($"{Line}\n?d one\n\n!d two\n\n- ?d 9 three", KeepAll, _ => 5);

        Assert.Equal($"{Line}\n?d ab12-5 one\n\n!d ab12-6 two\n\n- ?d ab12-7 three", edits.Text);
        Assert.Empty(edits.Reclosed);
    }

    // 1110 AC-2, AC-8: a complete marker keeps its number, whether open or decided, with its leading zeros as typed.
    [Theory]
    [InlineData("?d ab12-0042 x")]
    [InlineData("!d ab12-0042 x")]
    public void Apply_LeadingZeros_StayAsTyped(string marker)
    {
        string text = $"{Line}\n{marker}";

        Assert.Same(text, Apply(text, KeepAll, Never).Text);
    }

    // 1110 AC-11: a kept question on a decided number of this folder is a decision again, zeros as typed; one that is
    // renumbered, and another graph's, stays open.
    [Fact]
    public void Apply_DecidedNumber_BecomesDecisionAgain()
    {
        string text = $"{Line}\n?d ab12-0042 kept\n\n?d ab12-7 refused\n\n?d zz99-42 theirs\n\n?d cd34-42 earlier\n\n?d ab12-8 open";
        DecisionEdits edits = DecisionNumbers.Apply(
            text,
            Own,
            prefix => prefix is "ab12" or "cd34",
            (_, number, _) => number != 7,
            (_, number) => number is 42 or 7,
            _ => ("ab12", 50));

        Assert.Equal(
            $"{Line}\n!d ab12-0042 kept\n\n?d ab12-50 refused\n\n?d zz99-42 theirs\n\n!d cd34-42 earlier\n\n?d ab12-8 open", edits.Text);
        Assert.Equal([new DecisionReclosed(0, "ab12-42"), new DecisionReclosed(3, "cd34-42")], edits.Reclosed);
        Assert.True(edits.Noteworthy);
    }

    // AC-5: the same own token twice with the same text is one decision (both kept, the callback asked once); with
    // another text the repeat is renumbered.
    [Fact]
    public void Apply_RepeatInNote_SameTextKept_OtherTextReplaced()
    {
        int asked = 0;
        string text = $"{Line}\n!d ab12-5 x\n\n!d ab12-5 x\n\n!d ab12-5 y";
        DecisionEdits edits = Apply(
            text,
            (_, _) =>
            {
                asked++;
                return true;
            },
            _ => 9);

        Assert.Equal($"{Line}\n!d ab12-5 x\n\n!d ab12-5 x\n\n!d ab12-9 y", edits.Text);
        Assert.Equal([new DecisionSet(2, "ab12-5", "ab12-9")], edits.Set);
        Assert.Equal(1, asked);
    }

    // AC-5: the callback gets the number and the paragraph's text.
    [Fact]
    public void Apply_KeepsCallback_GetsNumberAndText()
    {
        List<(int, string)> asked = [];
        Apply(
            $"{Line}\n!d ab12-1234 x\nsee #!d1234\n\n!d ab12-9 mine",
            (n, text) =>
            {
                asked.Add((n, text));
                return true;
            },
            Never);

        Assert.Equal([(1234, "x\nsee #!d1234"), (9, "mine")], asked);
    }

    // AC-3: no numbers left keeps the markers as typed and counts them; no folder line is added for them alone.
    [Fact]
    public void Apply_NoNumbersLeft_Unnumbered()
    {
        string text = "!d a\n\n!d 3 b";
        DecisionEdits edits = Apply(text, KeepAll, _ => null);

        Assert.Same(text, edits.Text);
        Assert.Equal(2, edits.Unnumbered);
        Assert.False(edits.Changed);
        Assert.True(edits.Noteworthy);
    }

    // A start out of range is a bug in the caller, never written.
    [Theory]
    [InlineData(0)]
    [InlineData(999_999_999)]
    public void Apply_OutOfRangeStart_Throws(int start)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Apply("!d a\n\n!d b", KeepAll, _ => start));
    }

    // The records never print raw text.
    [Fact]
    public void ToString_IsTypeName()
    {
        Assert.Equal(nameof(DecisionEdits), new DecisionEdits("secret", []).ToString());
        Assert.Equal(nameof(DecisionSet), new DecisionSet(0, "secret", "ab12-1").ToString());
    }
}
