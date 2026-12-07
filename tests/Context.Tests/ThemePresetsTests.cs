using System.Globalization;
using System.Text.Json.Nodes;

namespace Context.Tests;

// 580: the preset themes shipped with the app: Dim Cream's file (AC-1), its colours (AC-2), its contrast (AC-3) and
// the stored choice (AC-4).
public sealed class ThemePresetsTests : IDisposable
{
    private readonly string parent;
    private readonly string root;

    public ThemePresetsTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-presets-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
        Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private static CustomTheme DimCream => ThemePresets.Find(ThemePresets.DimCream)!;

    // Dim Cream's full card set: Cream's card values with its overrides.
    private static IReadOnlyDictionary<string, string> Cards =>
        ThemeColours.Merged(DimCream.CardColours, ThemeColours.BuiltIn(AppTheme.Cream, card: true));

    private static IReadOnlyDictionary<string, string> Frame =>
        ThemeColours.Merged(DimCream.Colours, ThemeColours.BuiltIn(AppTheme.Cream));

    // ---- AC-1: the shipped file ----

    [Fact]
    public void All_IsDimCream_BaseCream_FromTheEmbeddedFile()
    {
        CustomTheme preset = Assert.Single(ThemePresets.All);
        Assert.Equal("dim-cream", preset.Slug);
        Assert.Equal("Dim Cream", preset.Name);
        Assert.Equal(AppTheme.Cream, preset.Base);
        Assert.Empty(preset.Colours);
        Assert.NotEmpty(preset.CardColours);
        Assert.Same(preset, ThemePresets.Find("dim-cream"));
        Assert.Null(ThemePresets.Find("cream"));
        Assert.Null(ThemePresets.Find(null));
    }

    [Fact]
    public void EmbeddedFile_IsTheThemeFormat_AndParsesLikeAUserFile()
    {
        byte[] bytes = ThemePresets.Bytes(ThemePresets.DimCream)!;
        JsonObject document = (JsonObject)JsonNode.Parse(bytes)!;
        Assert.Equal(["name", "base", "colours", "cardColours"], document.Select(p => p.Key).ToArray());
        Assert.Equal("cream", document["base"]!.GetValue<string>());
        JsonObject cards = (JsonObject)document["cardColours"]!;
        Assert.All(cards, p => Assert.Contains(p.Key, ThemeColours.Keys));
        Assert.All(cards, p => Assert.Matches("^#[0-9a-f]{6}$", p.Value!.GetValue<string>()));
        Assert.Equal(cards.Count, DimCream.CardColours.Count);
        Assert.Empty((JsonObject)document["colours"]!);

        CustomTheme parsed = ThemeStore.Parse("dim-cream", bytes)!;
        Assert.Equal(DimCream.CardColours, parsed.CardColours);

        // The same bytes as a user's theme file read the same way.
        Directory.CreateDirectory(Path.Combine(root, ThemeStore.FolderName));
        File.WriteAllBytes(Path.Combine(root, ThemeStore.FolderName, "copy.json"), bytes);
        CustomTheme read = new ThemeStore(root).Read("copy")!;
        Assert.Equal((DimCream.Name, DimCream.Base), (read.Name, read.Base));
        Assert.Equal(DimCream.CardColours, read.CardColours);
        Assert.Null(ThemePresets.Bytes("nope"));
    }

    [Fact]
    public void Parse_RejectsWhatReadRejects()
    {
        Assert.Null(ThemeStore.Parse("../x", "{\"name\":\"A\"}"u8));
        Assert.Null(ThemeStore.Parse("a", "[1]"u8));
        Assert.Null(ThemeStore.Parse("a", "{\"base\":\"cream\"}"u8));
        Assert.Null(ThemeStore.Parse("a", new byte[ThemeStore.MaxBytes + 1]));
        Assert.Equal(AppTheme.Dark, ThemeStore.Parse("a", "{\"name\":\"A\",\"base\":\"dark\"}"u8)!.Base);
    }

    // ---- AC-2: dimmer, warmer cards; Cream unchanged ----

    [Fact]
    public void Cards_DimmerAndWarmerThanCream_AccentLessSaturated()
    {
        IReadOnlyDictionary<string, string> cream = ThemeColours.BuiltIn(AppTheme.Cream, card: true);
        string background = Cards["background"];
        Assert.InRange(Luminance(background), Luminance("#e4ddcf"), Luminance("#eee9df"));
        Assert.True(Luminance(background) < Luminance(cream["background"]));
        Assert.True(Channel(background, 1) > Channel(background, 5), "warm: more red than blue");
        foreach (string key in new[] { "background", "panel", "line", "selected-row", "tag-bg" })
        {
            Assert.NotEqual(cream[key], Cards[key]);
            Assert.True(Luminance(Cards[key]) < Luminance(cream[key]), key);
        }

        Assert.True(Saturation(Cards["accent"]) < Saturation(cream["accent"]));
        Assert.True(Saturation(Cards["accent-strong"]) < Saturation(cream["accent-strong"]));

        // Cream itself stays as it is (the frame set is Cream's).
        Assert.Equal("#fefdfb", cream["background"]);
        Assert.Equal("#c4392b", cream["accent"]);
        Assert.Equal(ThemeColours.BuiltIn(AppTheme.Cream), Frame);
    }

    // ---- AC-3: contrast on the cards ----

    [Fact]
    public void Cards_EveryPairAndTheFocusRing_AtLeast45()
    {
        Assert.Empty(ThemeColours.ContrastWarnings(AppTheme.Cream, Frame, Cards));
        (string Text, string Background)[] pairs =
        [
            ("text", "selected-row"),
            ("grey", "selected-row"),
            ("tag-text", "tag-bg"),
            ("accent-strong", "background"),
            ("accent-strong", "panel"),
            ("accent-strong", "selected-row"),
            ("on-accent", "accent-strong"),
        ];
        foreach ((string text, string background) in pairs)
        {
            double ratio = ThemeColours.Contrast(Cards[text], Cards[background]);
            Assert.True(ratio >= ThemeColours.MinimumContrast, $"{text} on {background}: {ratio:0.00}");
        }
    }

    // ---- AC-4: the stored choice ----

    [Fact]
    public void Choice_StoredAsPreset_ParsesBack_NoClashWithCustom()
    {
        ThemeChoice preset = ThemeChoice.Preset("dim-cream");
        Assert.Equal("preset:dim-cream", preset.Stored);
        Assert.True(preset.IsPreset);
        Assert.Equal(preset, ThemeChoice.Parse("preset:dim-cream"));
        Assert.NotEqual(ThemeChoice.Custom("dim-cream"), preset);
        Assert.False(ThemeChoice.Parse("custom:dim-cream").IsPreset);
        Assert.Throws<ArgumentException>(() => ThemeChoice.Preset("../x"));

        SettingsStore settings = new SettingsStore(root);
        settings.SaveThemeChoice(preset);
        Assert.Equal(preset, settings.ReadThemeChoice());
        Assert.Equal(AppTheme.System, settings.ReadTheme());
        Assert.Contains("\"theme\": \"preset:dim-cream\"", File.ReadAllText(Path.Combine(root, SettingsStore.FileName)), StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_Preset_GivesCreamAndTheCards_EvenWithAUserFileOfTheSameSlug()
    {
        Directory.CreateDirectory(Path.Combine(root, ThemeStore.FolderName));
        File.WriteAllText(
            Path.Combine(root, ThemeStore.FolderName, "dim-cream.json"),
            "{\"name\":\"Mine\",\"base\":\"dark\",\"colours\":{\"text\":\"#101010\"}}");
        ThemeStore store = new ThemeStore(root);

        ResolvedTheme preset = store.Resolve(ThemeChoice.Preset("dim-cream"));
        Assert.Equal(ThemeChoice.Preset("dim-cream"), preset.Shown);
        Assert.Equal(AppTheme.Cream, preset.Base);
        Assert.Empty(preset.Colours);
        Assert.Equal(DimCream.CardColours, preset.CardColours);

        ResolvedTheme custom = store.Resolve(ThemeChoice.Custom("dim-cream"));
        Assert.Equal(AppTheme.Dark, custom.Base);
        Assert.Equal("Mine", custom.Theme!.Name);
    }

    [Theory]
    [InlineData("preset:")]
    [InlineData("preset:../x")]
    [InlineData("preset:Dim-Cream")]
    [InlineData("preset:nope")]
    public void Resolve_MalformedOrUnknownPreset_IsSystem(string stored)
    {
        ResolvedTheme resolved = new ThemeStore(root).Resolve(ThemeChoice.Parse(stored));

        Assert.Equal(ThemeChoice.Of(AppTheme.System), resolved.Shown);
        Assert.Equal(AppTheme.System, resolved.Base);
        Assert.Empty(resolved.Colours);
        Assert.Empty(resolved.CardColours);
    }

    private static int Channel(string colour, int at) =>
        int.Parse(colour.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    // The relative luminance, from the contrast ratio against black: (L + 0.05) / 0.05.
    private static double Luminance(string colour) => (ThemeColours.Contrast(colour, "#000000") * 0.05) - 0.05;

    // The HSL saturation, 0 to 1.
    private static double Saturation(string colour)
    {
        double r = Channel(colour, 1) / 255.0;
        double g = Channel(colour, 3) / 255.0;
        double b = Channel(colour, 5) / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double light = (max + min) / 2;
        return max == min ? 0 : (max - min) / (1 - Math.Abs((2 * light) - 1));
    }
}
