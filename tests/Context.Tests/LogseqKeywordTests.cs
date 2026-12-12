using System.Text;

namespace Context.Tests;

// 602 AC-1, AC-2, AC-3, AC-11: the parsers, the tick, topics, carry-over and board cards read Logseq's keywords.
public sealed class LogseqKeywordTests : IDisposable
{
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    private readonly string root = Path.Combine(Path.GetTempPath(), "context-logseq-" + Guid.NewGuid().ToString("N"));
    private readonly NoteStore store;
    private readonly TagIndex index;

    public LogseqKeywordTests()
    {
        Directory.CreateDirectory(root);
        store = new NoteStore(root);
        index = new TagIndex(root);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private string PathOf(string name) => Path.Combine(root, name + ".md");

    private static byte[] Utf8(string text, bool bom = false) =>
        bom ? [.. Bom, .. Encoding.UTF8.GetBytes(text)] : Encoding.UTF8.GetBytes(text);

    // AC-1: GLATER and GNOW are todos (GNOW with Now), with the due rule; no other marker or spelling is.
    [Fact]
    public void Parse_GlobalLaterAndNow_Only()
    {
        string text = "- GLATER a due:2026-11-20\n- GNOW b\n- { } c\n- LATER d\n- GDONE e\n- glater f\n- GLATERx g\n"
            + "```\n- GNOW fenced\n```\n- GLATER next: @[Ann] t\n";

        IReadOnlyList<ParsedNoteTodo> todos = NoteTodoParser.Parse(text);

        Assert.Equal(["a", "b", "next: @[Ann] t"], todos.Select(t => t.Text));
        Assert.Equal([false, true, false], todos.Select(t => t.Now));
        Assert.Equal(new DateOnly(2026, 11, 20), todos[0].Due);
        Assert.Equal([1, 2, 11], todos.Select(t => t.Line));
    }

    // AC-2: ParseDone reads GDONE only; ParseCheckboxes reads LATER and NOW only; "[>]" is the carried box.
    [Fact]
    public void ParseDoneAndCheckboxes_OwnKeywordsOnly()
    {
        string text = "- GDONE x\n- DONE x2\n- {x} x3\n- LATER y\n- NOW z\n- GLATER w\n- [ ] v\n- [>] u\n- LATERy no\n";

        Assert.Equal(["x"], NoteTodoParser.ParseDone(text).Select(t => t.Text));
        Assert.Equal(["y", "z"], NoteTodoParser.ParseCheckboxes(text).Select(t => t.Text));
        Assert.Equal([false, true], NoteTodoParser.ParseCheckboxes(text).Select(t => t.Now));
        Assert.Equal(["u"], NoteTodoParser.ParseCarried(text).Select(t => t.Text));
    }

    // AC-3: completing a GNOW todo writes GDONE in place of GNOW; CRLF, BOM, indent and due stay.
    [Fact]
    public void Complete_Gnow_WritesGdone()
    {
        File.WriteAllBytes(PathOf("M"), Utf8("x\r\n\t* GNOW call due:2026-11-20\r\n", bom: true));
        NoteTodo todo = Assert.Single(NoteTodos.Load(store, index));

        Assert.Equal(NoteTodoResult.Done, NoteTodos.Complete(store, todo));

        Assert.Equal(Utf8("x\r\n\t* GDONE call due:2026-11-20\r\n", bom: true), File.ReadAllBytes(PathOf("M")));
    }

    // AC-3: a GNOW line changed in between gives Changed and no write.
    [Fact]
    public void Complete_GnowChanged_NoWrite()
    {
        File.WriteAllBytes(PathOf("M"), Utf8("- GNOW call\n"));
        NoteTodo todo = Assert.Single(NoteTodos.Load(store, index));
        byte[] other = Utf8("- GNOW call Anna\n");
        File.WriteAllBytes(PathOf("M"), other);

        Assert.Equal(NoteTodoResult.Changed, NoteTodos.Complete(store, todo));
        Assert.Equal(other, File.ReadAllBytes(PathOf("M")));
    }

    // AC-11: a "NOW" topic line is a topic too, and done it is "DONE".
    [Fact]
    public void Topic_NowLine_DoneFormWritesDone()
    {
        Assert.NotNull(TopicParser.ParseLine(1, "- NOW next: @[A] t"));
        Assert.Equal("- DONE next: @[A] t", TopicParser.DoneForm("- NOW next: @[A] t"));
        Assert.Equal("- DONE next: @[A] t", TopicParser.DoneForm("- LATER next: @[A] t"));
    }

    // AC-11: the carry-over copies "[>]" as "- LATER".
    [Fact]
    public void CarryOver_CarryBox_BecomesLater()
    {
        Assert.Equal(["- LATER a"], MeetingCarryOver.Extract("- [>] a\n"));
    }

    // AC-11: a GNOW todo with the tag is a card with its text after "GNOW ", and its status token moves in place.
    [Fact]
    public void Board_GnowTodo_CardTextAfterKeyword()
    {
        File.WriteAllBytes(PathOf("Work"), Utf8("#launch\n- GNOW #status/todo ship #launch\n"));
        BoardSetting setting = new BoardSetting("launch", ["todo", "doing", "done"]);

        BoardView view = BoardView.Build(store, index, setting);

        BoardCard card = view.Columns.SelectMany(c => c.Cards).Single(c => c.Todo is not null);
        Assert.Equal("todo", card.Column);
        Assert.Equal(BoardMoveResult.Done, BoardView.Move(store, card, "doing"));
        Assert.Equal(Utf8("#launch\n- GNOW #status/doing ship #launch\n"), File.ReadAllBytes(PathOf("Work")));
    }
}
