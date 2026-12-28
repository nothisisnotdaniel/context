namespace Context.Tests;

// 455 AC-2, AC-5: the StatusBar service on its own.
public sealed class StatusBarTests
{
    // AC-2: the bar starts empty.
    [Fact]
    public void NewBar_IsEmpty()
    {
        StatusBar bar = new(new FakeUndoPause());

        Assert.Equal(string.Empty, bar.Text);
        Assert.Equal(string.Empty, bar.Css);
        Assert.Empty(bar.Lines);
        Assert.Equal(0, bar.Current.Id);
    }

    // AC-2: Show sets text and class, raises Changed, and a newer Show replaces the older one.
    [Fact]
    public void Show_ReplacesTheShownMessage()
    {
        StatusBar bar = new(new FakeUndoPause());
        int changes = 0;
        bar.Changed += () => changes++;

        long first = bar.Show("Saved.", "accent");
        long second = bar.Show("Can't save.", "red");

        Assert.NotEqual(first, second);
        Assert.Equal("Can't save.", bar.Text);
        Assert.Equal("red", bar.Css);
        Assert.Equal(2, changes);
    }

    // AC-2: all text goes through DesktopText.OneLine.
    [Fact]
    public void Show_MakesTheTextOneLine()
    {
        StatusBar bar = new(new FakeUndoPause());

        bar.Show("Can't save:\r\nthe disk\tis full", "red");

        Assert.Equal(DesktopText.OneLine("Can't save:\r\nthe disk\tis full"), bar.Text);
        Assert.DoesNotContain('\n', bar.Text);
    }

    // A recovery warning keeps its paths, is one line of text, and a plain Show ends it.
    [Fact]
    public void ShowRecovery_KeepsThePathsUntilTheNextMessage()
    {
        StatusBar bar = new(new FakeUndoPause());

        long id = bar.ShowRecovery("History left:\nat two places", "red", ["a.md", "b.md"]);

        Assert.Equal(id, bar.Current.Id);
        Assert.True(bar.Current.Recovery);
        Assert.Equal(["a.md", "b.md"], bar.Current.RecoveryPaths);
        Assert.Equal(DesktopText.OneLine("History left:\nat two places"), bar.Text);
        Assert.Equal("red", bar.Css);

        bar.Show("Saved.", "accent");

        Assert.False(bar.Current.Recovery);
        Assert.Empty(bar.Current.RecoveryPaths);
    }

    // AC-2: Clear with the current id empties the bar.
    [Fact]
    public void Clear_WithCurrentId_EmptiesTheBar()
    {
        StatusBar bar = new(new FakeUndoPause());
        long id = bar.Show("Saved.", "accent");

        bar.Clear(id);

        Assert.Equal(string.Empty, bar.Text);
        Assert.Equal(string.Empty, bar.Css);
    }

    // AC-5: Clear with an older id leaves a newer message of another panel.
    [Fact]
    public void Clear_WithStaleId_KeepsTheNewerMessage()
    {
        StatusBar bar = new(new FakeUndoPause());
        long older = bar.Show("Added: milk", "accent");
        bar.Show("Can't move the note.", "red");

        bar.Clear(older);
        bar.Clear(0);

        Assert.Equal("Can't move the note.", bar.Text);
        Assert.Equal("red", bar.Css);
    }

    // AC-5: Update with an empty text clears only the caller's own message.
    [Fact]
    public void Update_WithEmptyText_ClearsOnlyItsOwnMessage()
    {
        StatusBar bar = new(new FakeUndoPause());
        long mine = bar.Update(0, "Saved.", "accent");
        long other = bar.Show("Copied x.", "grey");

        Assert.Equal(0, bar.Update(mine, string.Empty, "grey"));
        Assert.Equal("Copied x.", bar.Text);

        bar.Update(other, string.Empty, "grey");
        Assert.Equal(string.Empty, bar.Text);
    }

    // AC-2: a multi-line message has one entry per line, each one line, and no single Text.
    [Fact]
    public void Show_Lines_KeepsEachLineWithItsClass()
    {
        StatusBar bar = new(new FakeUndoPause());

        bar.Show([("Attached a.png", "accent"), ("Can't attach\nb.exe", "red")]);

        Assert.Equal(string.Empty, bar.Text);
        Assert.Equal([("Attached a.png", "accent"), (DesktopText.OneLine("Can't attach\nb.exe"), "red")], bar.Lines);
    }

    // AC-4: Restore puts back the earlier message only while the given message is still shown.
    [Fact]
    public void Restore_OnlyWhileTheMessageIsShown()
    {
        StatusBar bar = new(new FakeUndoPause());
        bar.Show("Saved.", "accent");
        StatusBar.Message before = bar.Current;
        long saving = bar.Show("Saving…", "grey");

        bar.Restore(saving, before);
        Assert.Equal("Saved.", bar.Text);
        Assert.Equal("accent", bar.Css);

        long saving2 = bar.Show("Saving…", "grey");
        bar.Show("Copied x.", "grey");
        bar.Restore(saving2, before);
        Assert.Equal("Copied x.", bar.Text);
    }

    // AC-2: a throwing listener does not break Show.
    [Fact]
    public void Show_WithThrowingListener_StillShows()
    {
        StatusBar bar = new(new FakeUndoPause());
        bar.Changed += () => throw new InvalidOperationException("listener");

        bar.Show("Saved.", "accent");

        Assert.Equal("Saved.", bar.Text);
    }

    private static DoneUndo Undo(string text) =>
        DoneUndo.ForStored(new TodoItem(Guid.NewGuid(), text, new DateOnly(2026, 10, 29), DateTime.UnixEpoch), false, null, null);

    // Ends one pause and waits until the bar raised the change it makes.
    private static async Task Elapse(StatusBar bar, FakeUndoPause pause, int index)
    {
        TaskCompletionSource changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged() => changed.TrySetResult();
        bar.Changed += OnChanged;
        pause.Elapse(index);
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        bar.Changed -= OnChanged;
    }

    // 1077 AC-10: another message leaves the offer; its pause ends it and leaves the message.
    [Fact]
    public async Task Offer_OutlivesOtherMessages_UntilItsPauseEnds()
    {
        FakeUndoPause pause = new();
        StatusBar bar = new(pause);

        bar.ShowDone("Done: a", "accent", Undo("a\nb"));
        Assert.Equal(bar.Current.Id, bar.Offer!.Id);
        Assert.Equal(DesktopText.OneLine("a\nb"), bar.Offer.Text);
        bar.Show("Saved.", "accent");
        Assert.NotNull(bar.Offer);
        Assert.NotEqual(bar.Current.Id, bar.Offer.Id);

        await Elapse(bar, pause, 0);

        Assert.Null(bar.Offer);
        Assert.Equal("Saved.", bar.Text);
    }

    // 1077 AC-10: a newer Done replaces the offer, and the older pause doesn't end the newer one.
    [Fact]
    public async Task Offer_NewerReplaces_OlderPauseEndsNothing()
    {
        FakeUndoPause pause = new();
        StatusBar bar = new(pause);
        bar.ShowDone("Done: a", "accent", Undo("a"));
        long first = bar.Offer!.Id;
        bar.ShowDone("Done: b", "accent", Undo("b"));

        bar.EndOffer(first);
        Assert.Equal("b", bar.Offer!.Text);
        pause.Elapse(0);
        await Elapse(bar, pause, 1);

        Assert.Null(bar.Offer);
        Assert.Equal("Done: b", bar.Text);
    }

    // 1077 AC-12: an undo's result ends its offer and is held until its own pause ends; a newer message isn't held.
    [Fact]
    public async Task ShowUndone_HoldsItsMessageForItsOwnPause()
    {
        FakeUndoPause pause = new();
        StatusBar bar = new(pause);
        bar.ShowDone("Done: a", "accent", Undo("a"));

        bar.ShowUndone(bar.Offer!.Id, "Reopened: a", "accent");

        Assert.Null(bar.Offer);
        Assert.True(bar.Shown.Held);
        Assert.Equal(2, pause.Started);
        await Elapse(bar, pause, 1);
        Assert.False(bar.Shown.Held);
        Assert.Equal("Reopened: a", bar.Text);

        bar.ShowUndone(0, "Reopened: b", "accent");
        bar.Show("Saved.", "accent");
        Assert.False(bar.Shown.Held);
    }

    // 1077 AC-1: the real pause is ten seconds.
    [Fact]
    public void UndoPause_IsTenSeconds() => Assert.Equal(TimeSpan.FromSeconds(10), UndoPause.Pause);
}
