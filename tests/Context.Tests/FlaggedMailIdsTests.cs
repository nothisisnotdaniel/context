using System.Globalization;
using System.Text;

namespace Context.Tests;

// Job 1004: flagged-mail.json, the EntryIDs of the flagged mails already added to the inbox, oldest first.
public sealed class FlaggedMailIdsTests : IDisposable
{
    private readonly string folder;

    public FlaggedMailIdsTests()
    {
        folder = Path.Combine(Path.GetTempPath(), "context-flagged-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private string FilePath => Path.Combine(folder, FlaggedMailIds.FileName);

    // AC-3: a missing file reads as no ids.
    [Fact]
    public void Read_MissingFile_IsEmpty()
    {
        Assert.Empty(new FlaggedMailIds(folder).Read());
        Assert.False(File.Exists(FilePath));
    }

    // AC-3: saved ids read back in order, as {"ids":[…]}.
    [Fact]
    public void Save_ThenRead_KeepsTheOrder()
    {
        FlaggedMailIds store = new FlaggedMailIds(folder);

        store.Save(["00AB", "11CD", "22ef"]);

        Assert.Equal(["00AB", "11CD", "22ef"], store.Read());
        Assert.Equal("{\"ids\":[\"00AB\",\"11CD\",\"22ef\"]}\n", File.ReadAllText(FilePath));
        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
    }

    // AC-3: saving 2005 ids keeps the last 2000 (ids 6..2005), so the oldest are dropped.
    [Fact]
    public void Save_2005Ids_KeepsTheNewest2000()
    {
        FlaggedMailIds store = new FlaggedMailIds(folder);
        List<string> ids = Enumerable.Range(1, 2005).Select(Id).ToList();

        store.Save(ids);

        IReadOnlyList<string> read = store.Read();
        Assert.Equal(FlaggedMailIds.MaxIds, read.Count);
        Assert.Equal(2000, FlaggedMailIds.MaxIds);
        Assert.Equal(Enumerable.Range(6, 2000).Select(Id), read);
    }

    // AC-3: long real-size EntryIDs never make a file Read refuses: the oldest are dropped to stay under MaxBytes.
    [Fact]
    public void Save_LongIds_StaysReadable()
    {
        FlaggedMailIds store = new FlaggedMailIds(folder);
        List<string> ids = Enumerable.Range(1, 2000).Select(i => Id(i).PadLeft(FlaggedMailLine.MaxIdLength, 'A')).ToList();

        store.Save(ids);

        IReadOnlyList<string> read = store.Read();
        Assert.True(new FileInfo(FilePath).Length <= FlaggedMailIds.MaxBytes);
        Assert.True(read.Count > 0 && read.Count < 2000);
        Assert.Equal(ids[^1], read[^1]);
        Assert.Equal(ids.Skip(2000 - read.Count), read);
    }

    // AC-3, AC-7: a broken file throws, so the caller adds nothing.
    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"ids\":\"00AB\"}")]
    [InlineData("{\"ids\":[1]}")]
    [InlineData("{\"ids\":[\"xyz\"]}")]
    [InlineData("{\"ids\":[\"0AB\"]}")]
    public void Read_BrokenFile_Throws(string text)
    {
        File.WriteAllText(FilePath, text, new UTF8Encoding(false));

        Assert.Throws<FlaggedMailIdsException>(() => new FlaggedMailIds(folder).Read());
    }

    // AC-3: a file over 256 KiB or with more than 2000 ids is broken too, and so is a folder in its place.
    [Fact]
    public void Read_TooLargeTooManyOrFolder_Throws()
    {
        File.WriteAllText(FilePath, "{\"ids\":[\"" + new string('A', (int)FlaggedMailIds.MaxBytes) + "\"]}");
        Assert.Throws<FlaggedMailIdsException>(() => new FlaggedMailIds(folder).Read());

        File.WriteAllText(FilePath, "{\"ids\":[" + string.Join(',', Enumerable.Range(1, 2001).Select(i => "\"" + Id(i) + "\"")) + "]}");
        Assert.Throws<FlaggedMailIdsException>(() => new FlaggedMailIds(folder).Read());

        File.Delete(FilePath);
        Directory.CreateDirectory(FilePath);
        Assert.Throws<FlaggedMailIdsException>(() => new FlaggedMailIds(folder).Read());
    }

    // AC-3: Save refuses an id that is no EntryID and leaves the file as it was.
    [Fact]
    public void Save_BadId_ThrowsAndWritesNothing()
    {
        Assert.Throws<ArgumentException>(() => new FlaggedMailIds(folder).Save(["00AB", "nothex"]));
        Assert.False(File.Exists(FilePath));
    }

    private static string Id(int i) => i.ToString("X8", CultureInfo.InvariantCulture);
}
