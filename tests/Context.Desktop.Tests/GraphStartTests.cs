using System.Text.Json;

namespace Context.Tests;

// Job 666 AC-11/AC-12: the desktop's start-up graph, its failure prompt (FakeGraphPrompt) and the window title.
public sealed class GraphStartTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private readonly string parent;
    private readonly string app;

    public GraphStartTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-graphstart-" + Guid.NewGuid().ToString("N"));
        app = Path.Combine(parent, "Context");
        PrivateFile.CreateFolder(parent);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private string FilePath => Path.Combine(app, GraphRegistry.FileName);

    private string Folder(string name)
    {
        string folder = Path.Combine(parent, "graphs", name);
        PrivateFile.CreateFolder(folder);
        return folder;
    }

    // Graph work registered and saved.
    private (GraphRegistry Registry, string Work) SavedWork()
    {
        string work = Folder("work");
        GraphRegistry registry = new GraphRegistry(app);
        Assert.Equal(GraphChangeKind.Done, registry.Register("work", work).Kind);
        Assert.Equal(GraphChangeKind.Done, registry.SaveChoice("work").Kind);
        return (registry, work);
    }

    // AC-1: without graphs.json the default graph opens, nothing is asked and nothing is written.
    [Fact]
    public void NoFile_OpensDefault_AsksNothing()
    {
        FakeGraphPrompt prompt = new FakeGraphPrompt(GraphPromptChoice.Quit);

        GraphResolution? opened = new GraphStart(new GraphRegistry(app)).Resolve(prompt);

        Assert.Equal(("default", app), (opened?.Name, opened?.Root));
        Assert.Empty(prompt.Asked);
        Assert.False(Directory.Exists(app));
    }

    // AC-11: the saved graph opens at the next start without a question; the title names it.
    [Fact]
    public void SavedGraph_Opens_TitleNamesIt()
    {
        (GraphRegistry registry, string work) = SavedWork();
        FakeGraphPrompt prompt = new FakeGraphPrompt(GraphPromptChoice.Quit);

        GraphResolution? opened = new GraphStart(registry).Resolve(prompt);

        Assert.Equal(("work", work), (opened?.Name, opened?.Root));
        Assert.Empty(prompt.Asked);
        Assert.Equal("Context · work", GraphStart.Title(opened!.Name!, testStart: false));
        Assert.Equal("Context", GraphStart.Title("default", testStart: false));
        Assert.Equal("Context", GraphStart.Title("DEFAULT", testStart: false));
    }

    // 1173 AC-8, AC-9: in a test start the saved graph isn't opened or asked about, and the title never changes.
    [Fact]
    public void TestStart_OpensOnlyDefault_TitleSaysTestFolder()
    {
        (_, string work) = SavedWork();
        byte[] before = File.ReadAllBytes(FilePath);
        FakeGraphPrompt prompt = new FakeGraphPrompt(GraphPromptChoice.Quit);

        GraphResolution? opened = new GraphStart(new GraphRegistry(app) { OnlyDefault = true }).Resolve(prompt);
        Directory.Delete(work);
        GraphResolution? without = new GraphStart(new GraphRegistry(app) { OnlyDefault = true }).Resolve(prompt);

        Assert.Equal(("default", app), (opened?.Name, opened?.Root));
        Assert.Equal(("default", app), (without?.Name, without?.Root));
        Assert.Empty(prompt.Asked);
        Assert.Equal(before, File.ReadAllBytes(FilePath));
        Assert.Equal("Context (test folder)", GraphStart.Title("default", testStart: true));
        Assert.Equal("Context (test folder)", GraphStart.Title("work", testStart: true));
    }

    // AC-12: a saved graph that fails its checks asks; Open default saves default and starts on it.
    [Fact]
    public void Failure_OpenDefault_SavesDefault_StartsOnIt()
    {
        (GraphRegistry registry, string work) = SavedWork();
        Directory.Delete(work);
        FakeGraphPrompt prompt = new FakeGraphPrompt(GraphPromptChoice.OpenDefault);

        GraphResolution? opened = new GraphStart(registry).Resolve(prompt);

        Assert.Equal(["Context can't open graph work: the folder is missing."], prompt.Asked);
        Assert.Equal(("default", app), (opened?.Name, opened?.Root));
        Assert.Equal("default", registry.Read().Saved);
        Assert.Equal(["work"], registry.Read().Graphs.Select(g => g.Name).ToArray());
        Assert.Equal("Context", GraphStart.Title(opened!.Name!, testStart: false));
    }

    // AC-12: Quit exits with nothing written.
    [Fact]
    public void Failure_Quit_WritesNothing()
    {
        (GraphRegistry registry, string work) = SavedWork();
        Directory.Delete(work);
        File.WriteAllText(work, "now a file");
        byte[] before = File.ReadAllBytes(FilePath);
        FakeGraphPrompt prompt = new FakeGraphPrompt(GraphPromptChoice.Quit);

        GraphResolution? opened = new GraphStart(registry).Resolve(prompt);

        Assert.Null(opened);
        Assert.Equal(["Context can't open graph work: it is not a folder."], prompt.Asked);
        Assert.Equal(before, File.ReadAllBytes(FilePath));
        Assert.Equal<string>(["Context", GraphRegistry.FileName], Directory.GetFileSystemEntries(parent, "*", SearchOption.AllDirectories)
            .Where(e => !e.StartsWith(Path.Combine(parent, "graphs"), StringComparison.Ordinal))
            .Select(e => Path.GetFileName(e))
            .Order(StringComparer.Ordinal)
            .ToArray());
    }

    // AC-12: an unreadable graphs.json asks with its fixed text; Open default starts on default and leaves the file.
    [Fact]
    public void UnreadableFile_Asks_OpenDefault_LeavesTheFile()
    {
        PrivateFile.CreateFolder(app);
        File.WriteAllText(FilePath, "{broken");
        FakeGraphPrompt prompt = new FakeGraphPrompt(GraphPromptChoice.OpenDefault);

        GraphResolution? opened = new GraphStart(new GraphRegistry(app)).Resolve(prompt);

        Assert.Equal([GraphStart.UnreadablePrompt], prompt.Asked);
        Assert.Equal(("default", app), (opened?.Name, opened?.Root));
        Assert.Equal("{broken", File.ReadAllText(FilePath));
    }

    // AC-12: the real prompt hands the question to the window and waits for a button; Open lets the app show.
    [Fact]
    public async Task PhotinoPrompt_AskWaitsForTheAnswer()
    {
        PhotinoGraphPrompt prompt = new PhotinoGraphPrompt(started: false);
        TaskCompletionSource asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        prompt.Changed += () =>
        {
            if (prompt.Text is not null)
            {
                asked.TrySetResult();
            }
        };

        Task<GraphPromptChoice> answer = Task.Run(() => prompt.Ask("Context can't open graph work: the folder is missing."));
        await asked.Task.WaitAsync(Wait);
        Assert.Equal("Context can't open graph work: the folder is missing.", prompt.Text);
        Assert.False(answer.IsCompleted);

        prompt.Answer(GraphPromptChoice.Quit);
        prompt.Answer(GraphPromptChoice.OpenDefault);

        Assert.Equal(GraphPromptChoice.Quit, await answer.WaitAsync(Wait));
        Assert.Null(prompt.Text);
        Assert.False(prompt.Started);
        prompt.Open();
        Assert.True(prompt.Started);
    }

    // AC-9: graphs.json has the shape docs/graphs.md names.
    [Fact]
    public void SavedFile_HasTheDocumentedShape()
    {
        (_, string work) = SavedWork();

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(FilePath));

        Assert.Equal(["version", "graphs", "saved"], document.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(work, document.RootElement.GetProperty("graphs")[0].GetProperty("path").GetString());
    }
}
