namespace Context.Tests;

// 583: CaptionLayout, pure: a reported layout becomes drag strips in physical pixels and caption button colours, and
// TitleBarLayout.TryParse refuses every report that is not the expected shape.
public sealed class CaptionLayoutTests
{
    private const string Dark = "rgb(13, 13, 15)";
    private const string Light = "rgb(229, 229, 231)";

    private static TitleBarLayout Layout(
        CssRect? bar, double viewportWidth = 1000, double ratio = 1, string background = Dark, string text = Light,
        params CssRect[] holes) =>
        new TitleBarLayout(bar, holes, viewportWidth, ratio, background, text);

    // 583 AC-2: the bar's strip minus each hole's x-range, full bar height, cut at viewport width − inset.
    [Fact]
    public void Plan_SubtractsHoles_AndStopsBeforeTheCaptionButtons()
    {
        TitleBarLayout layout = Layout(
            new CssRect(48, 8, 952, 36),
            holes: [new CssRect(100, 12, 20, 28), new CssRect(300, 10, 50, 30)]);

        CaptionPlan plan = CaptionLayout.Plan(layout, 138);

        Assert.Equal(
            [new PixelRect(48, 8, 52, 36), new PixelRect(120, 8, 180, 36), new PixelRect(350, 8, 512, 36)],
            plan.Rects);
        Assert.All(plan.Rects, r => Assert.True(r.X + r.Width <= 862));
    }

    // 583 AC-2: strips are scaled by devicePixelRatio and rounded outward (left and top down, right and bottom up),
    // but never past the scaled limit.
    [Fact]
    public void Plan_ScalesByRatio_AndRoundsOutward()
    {
        TitleBarLayout layout = Layout(
            new CssRect(10.3, 8.4, 500, 36.2), viewportWidth: 600, ratio: 1.5,
            holes: [new CssRect(100.2, 10, 20.1, 20)]);

        CaptionPlan plan = CaptionLayout.Plan(layout, 100);

        // 10.3*1.5=15.45 → 15; 100.2*1.5=150.3 → 151; 120.3*1.5=180.45 → 180; limit (600−100)*1.5=750;
        // 8.4*1.5=12.6 → 12; 44.6*1.5=66.9 → 67.
        Assert.Equal([new PixelRect(15, 12, 136, 55), new PixelRect(180, 12, 570, 55)], plan.Rects);
    }

    // 583 AC-2: zero-width strips and holes are dropped; a hole outside the bar's height cuts nothing; a hole that
    // covers the whole bar leaves no strip.
    [Fact]
    public void Plan_DropsEmptyStrips_AndIgnoresHolesOutsideTheBar()
    {
        CssRect bar = new CssRect(0, 0, 500, 36);

        CaptionPlan touching = CaptionLayout.Plan(
            Layout(bar, holes: [new CssRect(0, 0, 100, 36), new CssRect(100, 0, 0, 36), new CssRect(200, 40, 50, 300)]),
            0);
        CaptionPlan covered = CaptionLayout.Plan(Layout(bar, holes: [new CssRect(-10, -10, 2000, 100)]), 0);

        Assert.Equal([new PixelRect(100, 0, 400, 36)], touching.Rects);
        Assert.Empty(covered.Rects);
    }

    // 583 AC-2: a bar that ends under the caption buttons is cut; one that starts past the limit gives no strip.
    [Fact]
    public void Plan_NothingReachesPastTheLimit()
    {
        CaptionPlan cut = CaptionLayout.Plan(Layout(new CssRect(0, 0, 1000, 36), viewportWidth: 1000), 200);
        CaptionPlan past = CaptionLayout.Plan(Layout(new CssRect(900, 0, 100, 36), viewportWidth: 1000), 200);

        Assert.Equal([new PixelRect(0, 0, 800, 36)], cut.Rects);
        Assert.Empty(past.Rects);
    }

    // 583 round 2: the frame strip right of the bar (above the right column, which starts below the caption buttons)
    // drags too, from the top edge down to the caption height and up to the caption buttons, minus every hole that
    // overlaps it (the right column's resize separator, an open popover); it is scaled like the bar's strips.
    [Fact]
    public void Plan_AddsTheFrameStripRightOfTheBar_MinusItsHoles()
    {
        TitleBarLayout layout = Layout(
            new CssRect(48, 8, 652, 36),
            holes: [new CssRect(700, 8, 6, 600), new CssRect(760, 40, 30, 200), new CssRect(500, 60, 400, 100)]);

        CaptionPlan plan = CaptionLayout.Plan(layout, 138, 48);
        CaptionPlan scaled = CaptionLayout.Plan(Layout(new CssRect(48, 8, 652, 36), ratio: 1.5), 138, 48);

        Assert.Equal(
            [new PixelRect(48, 8, 652, 36), new PixelRect(706, 0, 54, 48), new PixelRect(790, 0, 72, 48)],
            plan.Rects);
        Assert.Equal([new PixelRect(72, 12, 978, 54), new PixelRect(1050, 0, 243, 72)], scaled.Rects);
    }

    // 583 round 2: no frame strip without a caption height, when the bar reaches the caption buttons (collapsed right
    // column) or past them; a caption height above MaxCaptionHeight is cut to it.
    [Fact]
    public void Plan_FrameStrip_OnlyWithRoomAndHeight()
    {
        CssRect bar = new CssRect(48, 8, 652, 36);

        CaptionPlan noHeight = CaptionLayout.Plan(Layout(bar), 138);
        CaptionPlan collapsed = CaptionLayout.Plan(Layout(new CssRect(48, 8, 912, 36)), 138, 48);
        CaptionPlan tall = CaptionLayout.Plan(Layout(bar), 138, 5000);

        Assert.Equal([new PixelRect(48, 8, 652, 36)], noHeight.Rects);
        Assert.Equal([new PixelRect(48, 8, 814, 36)], collapsed.Rects);
        Assert.Equal(new PixelRect(700, 0, 162, (int)CaptionLayout.MaxCaptionHeight), tall.Rects[^1]);
    }

    // 583 AC-3: no .top-bar gives one strip, 32 CSS px tall, from x 0 to viewport width − inset (scaled).
    [Theory]
    [InlineData(1.0, 0, 0, 862, 32)]
    [InlineData(2.0, 0, 0, 1724, 64)]
    public void Plan_NoBar_IsOneStrip(double ratio, int x, int y, int width, int height)
    {
        CaptionPlan plan = CaptionLayout.Plan(Layout(null, viewportWidth: 1000, ratio: ratio), 138);

        Assert.Equal([new PixelRect(x, y, width, height)], plan.Rects);
    }

    // 583 AC-4: transparent button backgrounds, the text as every foreground, the text mixed about 10% into the
    // background for hover, greyed (half mixed) inactive foreground; alpha values pinned.
    [Fact]
    public void Colours_FromBackgroundAndText()
    {
        CaptionColours colours = CaptionLayout.Colours("rgb(0, 0, 0)", "rgba(200, 100, 50, 0.5)")!;

        Assert.Equal(new CaptionColour(0, 0, 0, 0), colours.Background);
        Assert.Equal(new CaptionColour(255, 200, 100, 50), colours.Foreground);
        Assert.Equal(new CaptionColour(255, 20, 10, 5), colours.HoverBackground);
        Assert.Equal(new CaptionColour(255, 200, 100, 50), colours.HoverForeground);
        Assert.Equal(new CaptionColour(255, 40, 20, 10), colours.PressedBackground);
        Assert.Equal(new CaptionColour(255, 200, 100, 50), colours.PressedForeground);
        Assert.Equal(new CaptionColour(0, 0, 0, 0), colours.InactiveBackground);
        Assert.Equal(new CaptionColour(255, 100, 50, 25), colours.InactiveForeground);
        Assert.Equal(0.1, CaptionLayout.HoverMix);
    }

    // 583 AC-4: a plan carries the colours of its layout.
    [Fact]
    public void Plan_CarriesTheColours()
    {
        CaptionPlan plan = CaptionLayout.Plan(Layout(null), 0);

        Assert.Equal(CaptionLayout.Colours(Dark, Light), plan.Colours);
        Assert.Equal(new CaptionColour(255, 229, 229, 231), plan.Colours!.Foreground);
    }

    // 583 AC-4: the computed forms browsers give, with their alpha.
    [Theory]
    [InlineData("rgb(1, 2, 3)", 255, 1, 2, 3)]
    [InlineData("rgba(1, 2, 3, 0)", 0, 1, 2, 3)]
    [InlineData("rgba(1,2,3,1)", 255, 1, 2, 3)]
    [InlineData("rgb(1 2 3 / 50%)", 128, 1, 2, 3)]
    [InlineData("  rgb(255, 255, 255)  ", 255, 255, 255, 255)]
    [InlineData("rgb(10.4, 10.5, 0)", 255, 10, 11, 0)]
    public void ParseColour_ReadsRgbForms(string css, int a, int r, int g, int b)
    {
        Assert.Equal(new CaptionColour((byte)a, (byte)r, (byte)g, (byte)b), CaptionLayout.ParseColour(css));
    }

    // 583 AC-4: an unparseable background or text gives no colours, so the system defaults stay.
    [Theory]
    [InlineData("transparent", Light)]
    [InlineData(Dark, "#ffffff")]
    [InlineData("rgb(256, 0, 0)", Light)]
    [InlineData(Dark, "rgba(1, 2, 3, 2)")]
    [InlineData("color(srgb 1 0 0)", Light)]
    [InlineData("", Light)]
    [InlineData(null, Light)]
    public void Colours_Unparseable_IsNull(string? background, string text)
    {
        Assert.Null(CaptionLayout.Colours(background, text));
    }

    [Fact]
    public void ParseColour_TooLong_IsNull()
    {
        Assert.Null(CaptionLayout.ParseColour("rgb(1, 2, 3" + new string(' ', TitleBarLayout.MaxColourLength) + ")"));
    }

    // 583: equal strips and colours make equal plans, so Main does not apply one twice.
    [Fact]
    public void Plans_WithEqualStripsAndColours_AreEqual()
    {
        TitleBarLayout layout = Layout(new CssRect(0, 0, 500, 36));

        Assert.Equal(CaptionLayout.Plan(layout, 100), CaptionLayout.Plan(layout, 100));
        Assert.NotEqual(CaptionLayout.Plan(layout, 100), CaptionLayout.Plan(layout, 600));
    }

    [Fact]
    public void TryParse_ReadsAReport()
    {
        TitleBarLayout layout = TitleBarLayout.TryParse(
            "{\"bar\":{\"x\":1,\"y\":2,\"width\":3,\"height\":4},\"holes\":[{\"x\":5,\"y\":6,\"width\":7,\"height\":8}],"
            + "\"viewportWidth\":900,\"devicePixelRatio\":1.25,\"background\":\"rgb(1, 2, 3)\",\"text\":\"x\"}")!;

        Assert.Equal(new CssRect(1, 2, 3, 4), layout.Bar);
        Assert.Equal([new CssRect(5, 6, 7, 8)], layout.Holes);
        Assert.Equal(900, layout.ViewportWidth);
        Assert.Equal(1.25, layout.DevicePixelRatio);
        Assert.Equal("rgb(1, 2, 3)", layout.Background);
        Assert.Equal("x", layout.Text);

        TitleBarLayout noBar = TitleBarLayout.TryParse(
            "{\"bar\":null,\"holes\":[],\"viewportWidth\":900,\"devicePixelRatio\":1,\"background\":\"\",\"text\":\"\"}")!;
        Assert.Null(noBar.Bar);
    }

    // 583: TryParse refuses anything but the expected shape, so a broken page never reaches the window.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{\"bar\":")]
    [InlineData("{\"bar\":null,\"viewportWidth\":900,\"devicePixelRatio\":1,\"background\":\"\",\"text\":\"\"}")]
    [InlineData("{\"bar\":null,\"holes\":[],\"viewportWidth\":\"900\",\"devicePixelRatio\":1,\"background\":\"\",\"text\":\"\"}")]
    [InlineData("{\"bar\":null,\"holes\":[],\"viewportWidth\":900,\"devicePixelRatio\":0,\"background\":\"\",\"text\":\"\"}")]
    [InlineData("{\"bar\":null,\"holes\":[],\"viewportWidth\":900,\"devicePixelRatio\":11,\"background\":\"\",\"text\":\"\"}")]
    [InlineData("{\"bar\":null,\"holes\":[],\"viewportWidth\":-1,\"devicePixelRatio\":1,\"background\":\"\",\"text\":\"\"}")]
    [InlineData("{\"bar\":null,\"holes\":[],\"viewportWidth\":900,\"devicePixelRatio\":1,\"background\":1,\"text\":\"\"}")]
    [InlineData("{\"bar\":null,\"holes\":[],\"viewportWidth\":900,\"devicePixelRatio\":1,\"background\":\"\"}")]
    [InlineData("{\"bar\":{\"x\":0,\"y\":0,\"width\":-1,\"height\":4},\"holes\":[],\"viewportWidth\":900,"
        + "\"devicePixelRatio\":1,\"background\":\"\",\"text\":\"\"}")]
    [InlineData("{\"bar\":{\"x\":1e9,\"y\":0,\"width\":1,\"height\":4},\"holes\":[],\"viewportWidth\":900,"
        + "\"devicePixelRatio\":1,\"background\":\"\",\"text\":\"\"}")]
    [InlineData("{\"bar\":null,\"holes\":[{\"x\":0,\"y\":0,\"width\":1}],\"viewportWidth\":900,"
        + "\"devicePixelRatio\":1,\"background\":\"\",\"text\":\"\"}")]
    [InlineData("{\"bar\":null,\"holes\":[null],\"viewportWidth\":900,\"devicePixelRatio\":1,\"background\":\"\",\"text\":\"\"}")]
    public void TryParse_RefusesOtherShapes(string? json)
    {
        Assert.Null(TitleBarLayout.TryParse(json));
    }

    [Fact]
    public void TryParse_RefusesTooManyHolesOrTooLongText()
    {
        string hole = "{\"x\":0,\"y\":0,\"width\":1,\"height\":1}";
        string many = "{\"bar\":null,\"holes\":[" + string.Join(",", Enumerable.Repeat(hole, TitleBarLayout.MaxHoles + 1))
            + "],\"viewportWidth\":900,\"devicePixelRatio\":1,\"background\":\"\",\"text\":\"\"}";
        string tooLong = "{\"bar\":null,\"holes\":[],\"viewportWidth\":900,\"devicePixelRatio\":1,\"background\":\""
            + new string('a', TitleBarLayout.MaxJsonLength) + "\",\"text\":\"\"}";

        Assert.Null(TitleBarLayout.TryParse(many));
        Assert.Null(TitleBarLayout.TryParse(tooLong));
    }
}
