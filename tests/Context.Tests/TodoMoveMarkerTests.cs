namespace Context.Tests;

// 599 AC-1: the move marker at the end of a todo's raw text after the box.
public sealed class TodoMoveMarkerTests
{
    [Theory]
    [InlineData("Call Bob [=>Projects/Alpha]", nameof(TodoMoveKind.Page), "Projects/Alpha", 9)]
    [InlineData("Call Bob [=>My Page]", nameof(TodoMoveKind.Page), "My Page", 9)]
    [InlineData("Call Bob [=> My Page ]  ", nameof(TodoMoveKind.Page), "My Page", 9)]
    [InlineData("Call Bob [=>My Page]\r", nameof(TodoMoveKind.Page), "My Page", 9)]
    [InlineData("x [=>@next]", nameof(TodoMoveKind.CurrentMeeting), "", 2)]
    [InlineData("x [=>@NEXT]", nameof(TodoMoveKind.CurrentMeeting), "", 2)]
    [InlineData("x [=>Weekly Sync@next]", nameof(TodoMoveKind.NamedMeeting), "Weekly Sync", 2)]
    [InlineData("x [=>Meetings/Standup@next]", nameof(TodoMoveKind.NamedMeeting), "Meetings/Standup", 2)]
    [InlineData("x [=>A] y [=>B]", nameof(TodoMoveKind.Page), "B", 10)]
    [InlineData("x\t[=>A]", nameof(TodoMoveKind.Page), "A", 2)]
    public void TryParse_Marker(string text, string kind, string name, int start)
    {
        Assert.True(TodoMoveMarker.TryParse(text, out TodoMoveTarget? target));
        Assert.Equal((kind, name, start), (target!.Kind.ToString(), target.Name, target.Start));
        Assert.Equal(nameof(TodoMoveTarget), target.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("x [=>A")]
    [InlineData("x [=>]")]
    [InlineData("x [=>   ]")]
    [InlineData("x [=>A] due:2026-12-20")]
    [InlineData("x [=>A] y")]
    [InlineData("[=>A]")]
    [InlineData("x[=>A]")]
    [InlineData("x [=>a[b]")]
    [InlineData("x [=>a\u0001b]")]
    [InlineData("x `[=>A]`")]
    [InlineData("x `` [=>A] ``")]
    public void TryParse_NoMarker(string text)
    {
        Assert.False(TodoMoveMarker.TryParse(text, out TodoMoveTarget? target));
        Assert.Null(target);
    }

    [Fact]
    public void TryParse_NameLength()
    {
        Assert.True(TodoMoveMarker.TryParse("x [=>" + new string('a', 200) + "]", out _));
        Assert.False(TodoMoveMarker.TryParse("x [=>" + new string('a', 201) + "]", out _));
    }

    [Fact]
    public void TryParse_MarkerAfterAClosedCodeSpan()
    {
        Assert.True(TodoMoveMarker.TryParse("x `code` [=>A]", out TodoMoveTarget? target));
        Assert.Equal("A", target!.Name);
    }

    [Theory]
    [InlineData("- LATER Call Bob [=>A]", "- LATER Call Bob")]
    [InlineData("  * LATER Call Bob  [=>A]  \r", "  * LATER Call Bob")]
    [InlineData("- DONE done [=>A]", "- DONE done")]
    [InlineData("- LATER no marker\r", "- LATER no marker")]
    [InlineData("- GNOW global [=>A]", "- GNOW global")]
    [InlineData("- [ ] old box [=>A]", "- [ ] old box")]
    [InlineData("plain [=>A]", "plain [=>A]")]
    public void Unmarked(string line, string expected) => Assert.Equal(expected, TodoMoveMarker.Unmarked(line));
}
