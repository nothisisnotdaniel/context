namespace Context.Tests;

// 614: every todos.json writer holds <root>/.todos.lock from its read through its last write.
public sealed class TodoStoreLockTests : IDisposable
{
    // The bound of every wait on another thread's signal or task; never a time a test sleeps for.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    // The bound of a hundred real locked writes on a busy machine.
    private static readonly TimeSpan ManyWritesWait = TimeSpan.FromSeconds(30);

    private static readonly DateTime Start = new(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Due = new(2026, 11, 3);
    private static readonly MeetingLink Weekly = new("abc", new DateTime(2026, 11, 20, 10, 0, 0), "Weekly sync");

    private const string Legacy = "[\n  {\"text\": \"no id\", \"due\": \"2026-11-01\"}\n]\n";

    private readonly string parent;
    private readonly string root;
    private int ids;

    public TodoStoreLockTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-todolock-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
        Directory.CreateDirectory(parent);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private string FilePath => Path.Combine(root, TodoStore.FileName);

    private string ArchivePath => Path.Combine(root, TodoStore.ArchiveFileName);

    private string LockPath => Path.Combine(root, TodoStore.LockFileName);

    // todos.json's bytes as base64, or null while it is missing.
    private string? FileText() => File.Exists(FilePath) ? Convert.ToBase64String(File.ReadAllBytes(FilePath)) : null;

    // A counting id: store <prefix> gets ids <prefix>-0001, <prefix>-0002, ... so two stores never clash.
    private Func<Guid> Ids(int prefix)
    {
        int count = 0;
        return () =>
        {
            count++;
            return new Guid(prefix, 0, 0, 0, 0, 0, 0, 0, 0, (byte)(count >> 8), (byte)count);
        };
    }

    private TodoStore Store(Action<TimeSpan>? wait = null, Action<string>? beforeWrite = null, int prefix = 1) =>
        new(root, () => Start.AddMinutes(Interlocked.Increment(ref ids)), Ids(prefix))
        {
            WaitForLock = wait ?? (_ => { }),
            BeforeWrite = beforeWrite,
        };

    private static void AssertBusy(Exception ex)
    {
        Assert.IsType<TodoStoreBusyException>(ex);
        Assert.IsAssignableFrom<IOException>(ex);
        Assert.False(typeof(TodoStoreException).IsInstanceOfType(ex));
        Assert.Equal("todos.json is busy.", ex.Message);
    }

    // B's wait hook: the first call tells the test B is waiting, then holds B until A has finished (bounded), so B's
    // next try finds the lock free; every call is counted.
    private sealed class FirstWaitGate
    {
        private int calls;

        public ManualResetEventSlim Waiting { get; } = new();

        public ManualResetEventSlim AFinished { get; } = new();

        public int Calls => Volatile.Read(ref calls);

        public void OnWait(TimeSpan retry)
        {
            Assert.Equal(TodoStore.LockRetry, retry);
            if (Interlocked.Increment(ref calls) == 1)
            {
                Waiting.Set();
                AFinished.Wait(Wait);
            }
        }
    }

    // A's BeforeWrite: on its first call starts B on a task and returns only once B waits for the lock; B has
    // written nothing by then.
    private Action<string> StartBWhileHeld(FirstWaitGate gate, Func<TodoItem> b, Action<Task<TodoItem>> started)
    {
        bool once = false;
        return _ =>
        {
            if (once)
            {
                return;
            }

            once = true;
            string? before = FileText();
            Task<TodoItem> task = Task.Run(b);
            started(task);
            Assert.True(gate.Waiting.Wait(Wait));
            Assert.False(task.IsCompleted);
            Assert.Equal(before, FileText());
        };
    }

    // AC-1
    [Fact]
    public async Task Add_WhileAnotherAddHoldsTheLock_WaitsThenAddsOnTheLatestList()
    {
        FirstWaitGate gate = new FirstWaitGate();
        TodoStore b = Store(gate.OnWait, prefix: 2);
        Task<TodoItem>? bTask = null;
        TodoStore a = Store(beforeWrite: StartBWhileHeld(gate, () => b.Add("from B", Due), t => bTask = t));

        TodoItem fromA = a.Add("from A", Due);
        gate.AFinished.Set();
        TodoItem fromB = await bTask!.WaitAsync(Wait);

        Assert.True(gate.Calls >= 1);
        Assert.Equal(
            new[] { fromA.Id, fromB.Id }.ToHashSet(),
            new TodoStore(root).List().Select(t => t.Id).ToHashSet());
    }

    // AC-2
    [Fact]
    public async Task Add_WhileCompleteHoldsTheLock_KeepsBothChanges()
    {
        TodoItem open = Store(prefix: 3).Add("open", Due);
        FirstWaitGate gate = new FirstWaitGate();
        TodoStore b = Store(gate.OnWait, prefix: 2);
        Task<TodoItem>? bTask = null;
        TodoStore a = Store(beforeWrite: StartBWhileHeld(gate, () => b.Add("from B", Due), t => bTask = t));

        TodoItem? done = a.Complete(open);
        gate.AFinished.Set();
        TodoItem fromB = await bTask!.WaitAsync(Wait);

        Assert.NotNull(done);
        TodoStore reader = new TodoStore(root);
        Assert.Equal(open.Id, Assert.Single(reader.ListDone()).Id);
        Assert.Equal(fromB.Id, Assert.Single(reader.List()).Id);
    }

    // Lets a waiting writer go on once the other thread has finished one more Add (or all of them), so neither
    // thread spins through its tries while the other holds the lock.
    private sealed class AddGate
    {
        private readonly object sync = new();
        private int completed;
        private int finished;

        public void Completed()
        {
            lock (sync)
            {
                completed++;
                Monitor.PulseAll(sync);
            }
        }

        public void Finished()
        {
            lock (sync)
            {
                finished++;
                Monitor.PulseAll(sync);
            }
        }

        public void OnWait(TimeSpan retry)
        {
            lock (sync)
            {
                Assert.Equal(TodoStore.LockRetry, retry);

                // Every pulse changes a count, so one bounded wait is enough; a finished thread holds no lock.
                if (finished == 0)
                {
                    Monitor.Wait(sync, Wait);
                }
            }
        }
    }

    // AC-3. Each writer has its own thread (LongRunning): in a full run other tests can hold every pool thread, and a
    // writer that waits for one uses up the time limit before it starts.
    [Fact]
    public async Task TwoThreads_FiftyAddsEach_KeepAllHundred()
    {
        Directory.CreateDirectory(root);
        AddGate gate = new AddGate();
        using Barrier barrier = new Barrier(2);

        Task Writer(int prefix) => Task.Factory.StartNew(() =>
        {
            TodoStore store = Store(gate.OnWait, prefix: prefix);
            barrier.SignalAndWait(Wait);
            try
            {
                for (int i = 0; i < 50; i++)
                {
                    store.Add($"todo {prefix}-{i}", Due);
                    gate.Completed();
                }
            }
            finally
            {
                gate.Finished();
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        await Task.WhenAll(Writer(1), Writer(2)).WaitAsync(ManyWritesWait);

        IReadOnlyList<TodoItem> all = new TodoStore(root).List();
        Assert.Equal(100, all.Count);
        Assert.Equal(100, all.Select(t => t.Id).Distinct().Count());
    }

    public static TheoryData<string> Writers =>
        new() { "Add", "Complete", "MarkNotified", "MoveDue", "Tie", "SetActive", "SetPriority", "SetTextAndDue" };

    private static void Call(TodoStore store, string writer, TodoItem todo)
    {
        Guid id = todo.Id;
        switch (writer)
        {
            case "Add":
                store.Add("new", Due);
                break;
            case "Complete":
                store.Complete(todo);
                break;
            case "MarkNotified":
                store.MarkNotified([id]);
                break;
            case "MoveDue":
                store.MoveDue(Due, Due.AddDays(1));
                break;
            case "SetActive":
                store.SetActive(id, true);
                break;
            case "SetPriority":
                store.SetPriority(id, TodoPriority.High);
                break;
            case "SetTextAndDue":
                store.SetTextAndDue(todo, "edited", Due.AddDays(1));
                break;
            default:
                store.Tie(id, Weekly);
                break;
        }
    }

    // AC-4: a timed todo due long ago (every writer would change it) and an archive that would get a done todo.
    [Theory]
    [MemberData(nameof(Writers))]
    public void Writer_LockHeld_ThrowsBusyAfterAllTries_WritesNothing(string writer)
    {
        TodoStore setup = Store();
        TodoItem old = setup.Add("old", new DateOnly(2026, 9, 1));
        setup.Complete(old);
        TodoItem todo = setup.Add("timed", new DateOnly(2026, 10, 1), null, new TimeOnly(8, 0));
        File.WriteAllText(ArchivePath, "[]\n");
        byte[] file = File.ReadAllBytes(FilePath);
        byte[] archive = File.ReadAllBytes(ArchivePath);
        List<TimeSpan> waits = [];
        TodoStore store = new(root, () => Start.AddDays(60)) { WaitForLock = waits.Add };

        using (FileStream held = PrivateFile.OpenLock(store.LockPath))
        {
            Exception ex = Assert.ThrowsAny<Exception>(() => Call(store, writer, todo));
            AssertBusy(ex);
        }

        Assert.Equal(TodoStore.LockAttempts - 1, waits.Count);
        Assert.All(waits, w => Assert.Equal(TodoStore.LockRetry, w));
        Assert.Equal(file, File.ReadAllBytes(FilePath));
        Assert.Equal(archive, File.ReadAllBytes(ArchivePath));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    // AC-4: the documented bound.
    [Fact]
    public void LockBound_HundredTriesFiftyMillisecondsApart()
    {
        Assert.Equal(100, TodoStore.LockAttempts);
        Assert.Equal(TimeSpan.FromMilliseconds(50), TodoStore.LockRetry);
        Assert.Equal(".todos.lock", TodoStore.LockFileName);
        Assert.Equal(LockPath, new TodoStore(root).LockPath);
    }

    // AC-5
    [Fact]
    public void Migrate_LockHeld_ReturnsFalse_WritesNothing()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, Legacy);
        byte[] before = File.ReadAllBytes(FilePath);
        int waits = 0;
        TodoStore store = Store(_ => waits++);

        using (FileStream held = PrivateFile.OpenLock(store.LockPath))
        {
            Assert.False(store.Migrate(out int badIds));
            Assert.Equal(0, badIds);
        }

        Assert.Equal(TodoStore.LockAttempts - 1, waits);
        Assert.Equal(before, File.ReadAllBytes(FilePath));
        Assert.True(Store().Migrate());
    }

    // AC-6
    [Fact]
    public void Add_LockReleasedDuringTheWaits_Succeeds()
    {
        Directory.CreateDirectory(root);
        FileStream held = PrivateFile.OpenLock(LockPath);
        int waits = 0;
        TodoStore store = Store(_ =>
        {
            waits++;
            if (waits == 3)
            {
                held.Dispose();
            }
        });

        try
        {
            TodoItem todo = store.Add("after the wait", Due);

            Assert.Equal(3, waits);
            Assert.Equal(todo.Id, Assert.Single(new TodoStore(root).List()).Id);
        }
        finally
        {
            held.Dispose();
        }
    }

    private void AssertLockFree()
    {
        using FileStream free = PrivateFile.OpenLock(LockPath);
    }

    // AC-7
    [Fact]
    public void Writers_ReleaseTheLock_AlsoWhenTheyThrowOrDoNothing()
    {
        TodoItem todo = Store().Add("first", Due);
        AssertLockFree();

        TodoStore failing = Store(beforeWrite: _ => throw new IOException("disk full"));
        Assert.Throws<IOException>(() => failing.Add("second", Due));
        AssertLockFree();
        Assert.Throws<IOException>(() => failing.Complete(todo));
        AssertLockFree();

        Assert.Null(Store().Complete(new TodoItem(Guid.NewGuid(), "unknown", Due, DateTime.UnixEpoch)));
        AssertLockFree();
        Assert.Null(Store().Tie(Guid.NewGuid(), Weekly));
        Assert.Empty(Store().MarkNotified([Guid.NewGuid()]));
        Assert.Empty(Store().MoveDue(Due.AddDays(-10), Due));
        Assert.False(Store().Migrate());
        AssertLockFree();

        File.WriteAllText(FilePath, "not json");
        Assert.Throws<TodoStoreException>(() => Store().Add("third", Due));
        AssertLockFree();
        Assert.Throws<TodoStoreException>(() => Store().MoveDue(Due, Due.AddDays(1)));
        AssertLockFree();
        Assert.False(Store().Migrate());
        AssertLockFree();
    }

    // AC-8
    [Fact]
    public void LockFile_IsOwnerOnly_AndStaysAfterAWrite()
    {
        Store().Add("x", Due);

        Assert.True(File.Exists(LockPath));
        Assert.Equal(0, new FileInfo(LockPath).Length);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(LockPath));
        }
    }

    // AC-9
    [Fact]
    public void Writers_MissingRoot_CreateNothing()
    {
        TodoStore store = Store();

        Assert.Null(store.Complete(new TodoItem(Guid.NewGuid(), "unknown", Due, DateTime.UnixEpoch)));
        Assert.Empty(store.MarkNotified([Guid.NewGuid()]));
        Assert.Empty(store.MoveDue(Due, Due.AddDays(1)));
        Assert.Null(store.Tie(Guid.NewGuid(), Weekly));
        Assert.False(store.Migrate(out int badIds));
        Assert.Equal(0, badIds);

        Assert.False(Directory.Exists(root));
        Assert.Empty(Directory.GetFileSystemEntries(parent));
    }

    // AC-9: reads take no lock.
    [Fact]
    public void Reads_CreateNoLockFile()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, "[]\n");
        TodoStore store = Store();

        Assert.Empty(store.List());
        Assert.Empty(store.ListDone());
        Assert.Empty(store.ListAllDone(out _));
        Assert.Empty(store.DueReminders(new DateTime(2026, 12, 1, 9, 0, 0)));

        Assert.False(File.Exists(LockPath));
    }

    // AC-9: reads don't wait for a held lock either.
    [Fact]
    public void Reads_LockHeld_StillRead()
    {
        TodoItem todo = Store().Add("x", Due);
        int waits = 0;
        TodoStore store = Store(_ => waits++);

        using (FileStream held = PrivateFile.OpenLock(LockPath))
        {
            Assert.Equal(todo.Id, Assert.Single(store.List()).Id);
        }

        Assert.Equal(0, waits);
    }

    // Job 920 AC-1, AC-2, AC-10: a FIFO or a symlink (to a regular file) as .todos.lock fails a write at once with the
    // message, with no wait and no retry; todos.json is unchanged and Migrate returns false.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Add_LockNotARegularFile_FailsAtOnce_NothingWritten(bool fifo)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Directory.CreateDirectory(root);
        File.WriteAllText(FilePath, Legacy);
        string? before = FileText();
        string target = Path.Combine(parent, "elsewhere.txt");
        if (fifo)
        {
            SpecialFiles.MakeFifo(LockPath);
        }
        else
        {
            File.WriteAllText(target, "kept");
            File.CreateSymbolicLink(LockPath, target);
        }

        List<TimeSpan> waits = [];
        TodoStore store = Store(waits.Add);

        Exception? ex = await Task.Run(() => Record.Exception(() => store.Add("x", Due))).WaitAsync(Wait);
        bool migrated = await Task.Run(() => store.Migrate()).WaitAsync(Wait);

        NotRegularFileException refused = Assert.IsType<NotRegularFileException>(ex);
        Assert.Equal($"Can't use {LockPath}: it is not a regular file.", refused.Message);
        Assert.False(migrated);
        Assert.Empty(waits);
        Assert.Equal(before, FileText());
        if (fifo)
        {
            Assert.True(SpecialFiles.IsFifo(LockPath));
        }
        else
        {
            Assert.Equal(target, new FileInfo(LockPath).LinkTarget);
            Assert.Equal("kept", File.ReadAllText(target));
        }
    }
}
