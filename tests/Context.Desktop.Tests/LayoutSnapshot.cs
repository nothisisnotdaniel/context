using System.Text.Json;
using System.Text.Json.Nodes;
using Bunit;

namespace Context.Tests;

/// <summary>
/// The files of a folder without the saved pane layout (job 1156): opening or closing a page saves the layout in
/// <c>settings.json</c>, so a test that proves nothing else changed compares the settings without their <c>split</c>.
/// </summary>
internal static class LayoutSnapshot
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    /// <summary>
    /// <see cref="FileSnapshot.Take"/> once the layout <paramref name="cut"/> shows is saved, with <c>settings.json</c>
    /// as its properties other than <c>split</c>; a missing file counts as empty settings.
    /// </summary>
    public static SortedDictionary<string, string> Take(IRenderedComponent<Main> cut, string root, params string[] ignorePrefixes)
    {
        WaitSaved(cut);
        SortedDictionary<string, string> files = FileSnapshot.Take(root, [.. ignorePrefixes, SettingsStore.FileName]);
        files[SettingsStore.FileName] = Settings(root);
        return files;
    }

    /// <summary>
    /// <see cref="Take"/> with <c>context.db</c> read under the index gate, as in
    /// <see cref="DesktopFixture.SnapshotUnderIndexGate"/> (job 1167). The layout's save is waited for before the gate is
    /// taken: waiting inside it could hold up the very render the wait needs.
    /// </summary>
    public static SortedDictionary<string, string> TakeUnderIndexGate(
        IRenderedComponent<Main> cut, DesktopFixture data, bool syncFirst)
    {
        WaitSaved(cut);
        SortedDictionary<string, string> files = data.SnapshotUnderIndexGate(syncFirst, SettingsStore.FileName);
        files[SettingsStore.FileName] = Settings(data.Root);
        return files;
    }

    /// <summary>The settings under <paramref name="root"/> without the saved layout, as JSON text.</summary>
    public static string Settings(string root)
    {
        string path = Path.Combine(root, SettingsStore.FileName);
        if (!File.Exists(path))
        {
            return "{}";
        }

        JsonObject settings = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        settings.Remove("split");
        return settings.ToJsonString(JsonSerializerOptions.Default);
    }

    /// <summary>Waits until the layout <paramref name="cut"/> shows is saved.</summary>
    public static void WaitSaved(IRenderedComponent<Main> cut) =>
        cut.WaitForAssertion(() => Assert.True(cut.Instance.SplitSaved), Wait);
}
