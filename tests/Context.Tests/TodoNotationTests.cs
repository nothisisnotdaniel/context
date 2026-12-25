using System.Text;

namespace Context.Tests;

// 602 AC-8: the import rule makes every todo line of an imported file a global todo.
public sealed class TodoNotationTests
{
    [Theory]
    [InlineData("- [ ] a", "- GLATER a")]
    [InlineData("- { } a", "- GLATER a")]
    [InlineData("- [>] a", "- GLATER a")]
    [InlineData("- TODO a", "- GLATER a")]
    [InlineData("- LATER a", "- GLATER a")]
    [InlineData("- GLATER a", "- GLATER a")]
    [InlineData("  * DOING a", "  * GNOW a")]
    [InlineData("- NOW a", "- GNOW a")]
    [InlineData("- GNOW a", "- GNOW a")]
    [InlineData("\t+ [x] a", "\t+ GDONE a")]
    [InlineData("- [X] a", "- GDONE a")]
    [InlineData("- {x} a", "- GDONE a")]
    [InlineData("- {X} a", "- GDONE a")]
    [InlineData("- DONE a", "- GDONE a")]
    [InlineData("- GDONE a", "- GDONE a")]
    [InlineData("- [ ] next: @[Ann] topic", "- LATER next: @[Ann] topic")]
    [InlineData("- TODO next: @[Ann] topic", "- LATER next: @[Ann] topic")]
    [InlineData("- {x} next: @[Ann] topic", "- DONE next: @[Ann] topic")]
    [InlineData("- DONE next: @[Ann] topic", "- DONE next: @[Ann] topic")]
    [InlineData("- todo a", "- todo a")]
    [InlineData("- TODOs a", "- TODOs a")]
    [InlineData("1. [ ] a", "1. [ ] a")]
    [InlineData("TODO a", "TODO a")]
    [InlineData("-  [ ] a", "-  [ ] a")]
    [InlineData("- plain", "- plain")]
    public void ToGlobal_EachMarker(string line, string expected)
    {
        Assert.Equal(expected, TodoNotation.ToGlobal(line));
    }

    // Fenced lines, other lines and CRLF line ends stay.
    [Fact]
    public void ToGlobal_FencesAndLineEnds_Kept()
    {
        string before = "# T\r\n- [ ] a\r\n```\r\n- [ ] fenced\r\n```\r\ntext [ ]\r\n- DONE b";
        string after = "# T\r\n- GLATER a\r\n```\r\n- [ ] fenced\r\n```\r\ntext [ ]\r\n- GDONE b";

        Assert.Equal(after, TodoNotation.ToGlobal(before));
    }

    // 943 AC-9: a "- [ ] fenced" line inside ~~~ is left as written, and a ``` line inside does not close the block.
    [Fact]
    public void ToGlobal_TildeFence_Kept()
    {
        string before = "- [ ] a\n~~~\n- [ ] fenced\n```\n- [ ] still\n~~~\n- [ ] b";
        string after = "- GLATER a\n~~~\n- [ ] fenced\n```\n- [ ] still\n~~~\n- GLATER b";

        Assert.Equal(after, TodoNotation.ToGlobal(before));
    }

    // The bytes: a BOM stays; a file that is not strict UTF-8 comes back as it is.
    [Fact]
    public void ToGlobal_Bytes_BomKept_InvalidUnchanged()
    {
        byte[] bom = [0xEF, 0xBB, 0xBF];
        byte[] withBom = [.. bom, .. Encoding.UTF8.GetBytes("- TODO café\r\n")];
        byte[] invalid = [.. Encoding.UTF8.GetBytes("- TODO caf"), 0xE9, (byte)'\n'];
        byte[] utf16 = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("- TODO a\n")];

        Assert.Equal([.. bom, .. Encoding.UTF8.GetBytes("- GLATER café\r\n")], TodoNotation.ToGlobal(withBom));
        Assert.Same(invalid, TodoNotation.ToGlobal(invalid));
        Assert.Same(utf16, TodoNotation.ToGlobal(utf16));
    }

    // Round 2 (feedback 1): the rewritten bytes may be exactly MaxEditBytes; one byte more throws.
    [Fact]
    public void ToGlobal_Bytes_OverMaxEditBytes_Throws()
    {
        byte[] fits = Line((int)NoteStore.MaxEditBytes - "- GLATER ".Length);
        byte[] over = Line((int)NoteStore.MaxEditBytes - "- GLATER ".Length + 1);

        Assert.Equal(NoteStore.MaxEditBytes, TodoNotation.ToGlobal(fits).Length);
        Assert.Throws<ImportGrowsTooLargeException>(() => TodoNotation.ToGlobal(over));
        Assert.True(over.Length < NoteStore.MaxEditBytes);
    }

    // "- TODO " and then length letters.
    private static byte[] Line(int length) => [.. Encoding.UTF8.GetBytes("- TODO "), .. Enumerable.Repeat((byte)'a', length)];
}
