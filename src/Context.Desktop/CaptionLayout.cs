using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Context;

/// <summary>A rectangle the page reported, in CSS pixels from the top left of the viewport.</summary>
internal readonly record struct CssRect
{
    public CssRect(double x, double y, double width, double height)
    {
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    public double X { get; }

    public double Y { get; }

    public double Width { get; }

    public double Height { get; }

    public double Right => X + Width;

    public double Bottom => Y + Height;
}

/// <summary>A rectangle in physical pixels of the window's client area (what the Windows App SDK takes).</summary>
internal readonly record struct PixelRect
{
    public PixelRect(int x, int y, int width, int height)
    {
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    public int X { get; }

    public int Y { get; }

    public int Width { get; }

    public int Height { get; }
}

/// <summary>One colour with alpha, each channel 0-255.</summary>
internal readonly record struct CaptionColour
{
    public CaptionColour(byte a, byte r, byte g, byte b)
    {
        A = a;
        R = r;
        G = g;
        B = b;
    }

    public byte A { get; }

    public byte R { get; }

    public byte G { get; }

    public byte B { get; }
}

/// <summary>The caption buttons' colours, derived from the bar's background and text colours.</summary>
internal sealed record CaptionColours
{
    public CaptionColours(
        CaptionColour background,
        CaptionColour foreground,
        CaptionColour hoverBackground,
        CaptionColour hoverForeground,
        CaptionColour pressedBackground,
        CaptionColour pressedForeground,
        CaptionColour inactiveBackground,
        CaptionColour inactiveForeground)
    {
        Background = background;
        Foreground = foreground;
        HoverBackground = hoverBackground;
        HoverForeground = hoverForeground;
        PressedBackground = pressedBackground;
        PressedForeground = pressedForeground;
        InactiveBackground = inactiveBackground;
        InactiveForeground = inactiveForeground;
    }

    public CaptionColour Background { get; }

    public CaptionColour Foreground { get; }

    public CaptionColour HoverBackground { get; }

    public CaptionColour HoverForeground { get; }

    public CaptionColour PressedBackground { get; }

    public CaptionColour PressedForeground { get; }

    public CaptionColour InactiveBackground { get; }

    public CaptionColour InactiveForeground { get; }
}

/// <summary>
/// What the window gets (job 583): the drag strips in physical pixels and the caption button colours, or no colours
/// (the system defaults stay). Two plans are equal when their strips and colours are.
/// </summary>
internal sealed record CaptionPlan
{
    public CaptionPlan(IReadOnlyList<PixelRect> rects, CaptionColours? colours)
    {
        Rects = rects;
        Colours = colours;
    }

    public IReadOnlyList<PixelRect> Rects { get; }

    public CaptionColours? Colours { get; }

    public bool Equals(CaptionPlan? other) =>
        other is not null && Rects.SequenceEqual(other.Rects) && Equals(Colours, other.Colours);

    public override int GetHashCode()
    {
        HashCode hash = new HashCode();
        foreach (PixelRect rect in Rects)
        {
            hash.Add(rect);
        }

        hash.Add(Colours);
        return hash.ToHashCode();
    }
}

/// <summary>
/// The layout <c>wwwroot/titlebar/titlebar.js</c> reports (job 583): the <c>.top-bar</c> rect (null when the page has
/// none), the rects of its buttons and inputs and of open popovers and dialogs (the holes), the viewport width and
/// <c>devicePixelRatio</c>, and the computed background and text colours (raw CSS text) of what lies under the caption
/// buttons.
/// </summary>
internal sealed class TitleBarLayout
{
    /// <summary>The most holes a report may hold; a longer one is ignored.</summary>
    internal const int MaxHoles = 200;

    /// <summary>The longest report, in chars; a longer one is ignored.</summary>
    internal const int MaxJsonLength = 32 * 1024;

    /// <summary>The longest colour text; a longer one counts as unparseable.</summary>
    internal const int MaxColourLength = 64;

    // Any coordinate or size outside this range makes the report invalid.
    private const double MaxCoordinate = 100_000;

    public TitleBarLayout(
        CssRect? bar,
        IReadOnlyList<CssRect> holes,
        double viewportWidth,
        double devicePixelRatio,
        string background,
        string text)
    {
        Bar = bar;
        Holes = holes;
        ViewportWidth = viewportWidth;
        DevicePixelRatio = devicePixelRatio;
        Background = background;
        Text = text;
    }

    public CssRect? Bar { get; }

    public IReadOnlyList<CssRect> Holes { get; }

    public double ViewportWidth { get; }

    public double DevicePixelRatio { get; }

    public string Background { get; }

    public string Text { get; }

    /// <summary>Only the type name, so the page's text never leaks through formatting.</summary>
    public override string ToString() => nameof(TitleBarLayout);

    /// <summary>
    /// The layout in <paramref name="json"/> (<c>{"bar":{x,y,width,height}|null,"holes":[…],"viewportWidth":n,
    /// "devicePixelRatio":n,"background":"…","text":"…"}</c>), or null when it is anything else: too long, not that
    /// shape, a number that is not finite or out of range, a negative size, or too many holes.
    /// </summary>
    internal static TitleBarLayout? TryParse(string? json)
    {
        if (json is null || json.Length > MaxJsonLength)
        {
            return null;
        }

        try
        {
            if (JsonNode.Parse(json) is not JsonObject root
                || root["holes"] is not JsonArray holesNode
                || holesNode.Count > MaxHoles
                || Number(root["viewportWidth"]) is not { } width || width < 0 || width > MaxCoordinate
                || Number(root["devicePixelRatio"]) is not { } ratio || ratio <= 0 || ratio > 10
                || StringOf(root["background"]) is not { } background
                || StringOf(root["text"]) is not { } text)
            {
                return null;
            }

            CssRect? bar = null;
            if (root["bar"] is { } barNode)
            {
                if (Rect(barNode) is not { } parsed)
                {
                    return null;
                }

                bar = parsed;
            }

            List<CssRect> holes = [];
            foreach (JsonNode? holeNode in holesNode)
            {
                if (Rect(holeNode) is not { } hole)
                {
                    return null;
                }

                holes.Add(hole);
            }

            return new TitleBarLayout(bar, holes, width, ratio, background, text);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static CssRect? Rect(JsonNode? node)
    {
        if (node is not JsonObject rect
            || Number(rect["x"]) is not { } x || Math.Abs(x) > MaxCoordinate
            || Number(rect["y"]) is not { } y || Math.Abs(y) > MaxCoordinate
            || Number(rect["width"]) is not { } width || width < 0 || width > MaxCoordinate
            || Number(rect["height"]) is not { } height || height < 0 || height > MaxCoordinate)
        {
            return null;
        }

        return new CssRect(x, y, width, height);
    }

    private static double? Number(JsonNode? node)
    {
        if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.Number)
        {
            return null;
        }

        double number = value.GetValue<double>();
        return double.IsFinite(number) ? number : null;
    }

    private static string? StringOf(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;
}

/// <summary>
/// Job 583: turns a reported <see cref="TitleBarLayout"/> into a <see cref="CaptionPlan"/>. Pure: no window, no page.
/// </summary>
internal static partial class CaptionLayout
{
    /// <summary>The drag strip's height, in CSS pixels, on a page without <c>.top-bar</c>.</summary>
    internal const double NoBarHeight = 32;

    /// <summary>The tallest caption height, in CSS pixels, a plan takes (Windows' tall title bar is 48).</summary>
    internal const double MaxCaptionHeight = 100;

    /// <summary>How much of the text colour the hover background mixes into the bar background (about 10%).</summary>
    internal const double HoverMix = 0.1;

    /// <summary>How much of the text colour the pressed background mixes into the bar background.</summary>
    internal const double PressedMix = 0.2;

    /// <summary>How much of the text colour the inactive window's foreground keeps (the rest is background).</summary>
    internal const double InactiveMix = 0.5;

    /// <summary>A fully transparent colour: the caption buttons show the page's bar behind them.</summary>
    internal static readonly CaptionColour Transparent = new CaptionColour(0, 0, 0, 0);

    /// <summary>
    /// The plan for <paramref name="layout"/> with the caption buttons <paramref name="insetDip"/> CSS pixels wide and
    /// <paramref name="captionHeightDip"/> tall. With a bar: its horizontal strips (full bar height) minus the x-range
    /// of every hole that overlaps the bar vertically, plus the frame strip right of the bar (from the top edge down
    /// to the caption height; job 695: the bar spans the main and right columns, so it ends past the limit and the
    /// strip stays empty) minus the holes that overlap that strip; without a bar: one <see cref="NoBarHeight"/> strip
    /// from x 0. Nothing reaches past
    /// <c>viewport width − inset</c>; strips are scaled by <c>devicePixelRatio</c> and rounded outward to whole
    /// pixels, and empty ones are dropped. Colours come from <see cref="Colours"/>.
    /// </summary>
    internal static CaptionPlan Plan(TitleBarLayout layout, double insetDip, double captionHeightDip = 0)
    {
        double ratio = layout.DevicePixelRatio;
        double limit = Math.Max(0, layout.ViewportWidth - Math.Max(0, insetDip));
        int limitPx = (int)Math.Floor(limit * ratio);
        CaptionColours? colours = Colours(layout.Background, layout.Text);
        List<PixelRect> rects = [];

        if (layout.Bar is not { } bar)
        {
            AddStrip(rects, 0, limit, 0, NoBarHeight, ratio, limitPx);
            return new CaptionPlan(rects, colours);
        }

        double barLeft = Math.Max(0, bar.X);
        AddStrips(rects, layout.Holes, barLeft, Math.Min(bar.Right, limit), bar.Y, bar.Bottom, ratio, limitPx);
        double frameHeight = Math.Min(Math.Max(0, captionHeightDip), MaxCaptionHeight);
        AddStrips(rects, layout.Holes, Math.Max(0, bar.Right), limit, 0, frameHeight, ratio, limitPx);
        return new CaptionPlan(rects, colours);
    }

    /// <summary>
    /// The caption button colours for <paramref name="background"/> and <paramref name="text"/> (computed CSS,
    /// <c>rgb(…)</c> or <c>rgba(…)</c>): transparent backgrounds, the text colour as every foreground, the text mixed
    /// <see cref="HoverMix"/> and <see cref="PressedMix"/> into the background for hover and pressed (opaque, because
    /// Windows ignores the alpha of those), and the text mixed <see cref="InactiveMix"/> into the background as the
    /// inactive foreground. Null when either colour doesn't parse, so the system defaults stay.
    /// </summary>
    internal static CaptionColours? Colours(string? background, string? text)
    {
        if (ParseColour(background) is not { } back || ParseColour(text) is not { } fore)
        {
            return null;
        }

        CaptionColour foreground = new CaptionColour(255, fore.R, fore.G, fore.B);
        return new CaptionColours(
            Transparent,
            foreground,
            Mix(fore, back, HoverMix),
            foreground,
            Mix(fore, back, PressedMix),
            foreground,
            Transparent,
            Mix(fore, back, InactiveMix));
    }

    /// <summary>
    /// The colour in <paramref name="css"/>: <c>rgb(r, g, b)</c>, <c>rgba(r, g, b, a)</c> or the space form
    /// <c>rgb(r g b / a)</c>, channels 0-255 and alpha 0-1 or a percentage; null for anything else.
    /// </summary>
    internal static CaptionColour? ParseColour(string? css)
    {
        if (css is null || css.Length > TitleBarLayout.MaxColourLength)
        {
            return null;
        }

        Match match = RgbPattern().Match(css.Trim());
        if (!match.Success
            || Channel(match.Groups["r"].Value) is not { } r
            || Channel(match.Groups["g"].Value) is not { } g
            || Channel(match.Groups["b"].Value) is not { } b)
        {
            return null;
        }

        byte a = 255;
        if (match.Groups["a"].Success)
        {
            if (Alpha(match.Groups["a"].Value) is not { } alpha)
            {
                return null;
            }

            a = alpha;
        }

        return new CaptionColour(a, r, g, b);
    }

    // Adds the strip from left to right (CSS px) between top and bottom minus the x-range of every hole that overlaps
    // it vertically.
    private static void AddStrips(
        List<PixelRect> rects,
        IReadOnlyList<CssRect> holes,
        double left,
        double right,
        double top,
        double bottom,
        double ratio,
        int limitPx)
    {
        if (right <= left || bottom <= top)
        {
            return;
        }

        List<(double Left, double Right)> strips = [(left, right)];
        foreach (CssRect hole in holes)
        {
            if (hole.Width <= 0 || hole.Height <= 0 || hole.Bottom <= top || hole.Y >= bottom)
            {
                continue;
            }

            strips = Subtract(strips, hole.X, hole.Right);
        }

        foreach ((double start, double end) in strips)
        {
            AddStrip(rects, start, end, top, bottom, ratio, limitPx);
        }
    }

    // Adds the strip from left to right (CSS px) between top and bottom, rounded outward and cut at limitPx.
    private static void AddStrip(
        List<PixelRect> rects, double left, double right, double top, double bottom, double ratio, int limitPx)
    {
        if (right <= left || bottom <= top)
        {
            return;
        }

        int x = (int)Math.Floor(Math.Max(0, left) * ratio);
        int end = Math.Min((int)Math.Ceiling(right * ratio), limitPx);
        int y = (int)Math.Floor(Math.Max(0, top) * ratio);
        int yEnd = (int)Math.Ceiling(bottom * ratio);
        if (end > x && yEnd > y)
        {
            rects.Add(new PixelRect(x, y, end - x, yEnd - y));
        }
    }

    // The strips minus the range from left to right; strips left with no width are dropped.
    private static List<(double Left, double Right)> Subtract(
        List<(double Left, double Right)> strips, double left, double right)
    {
        List<(double Left, double Right)> rest = [];
        foreach ((double start, double end) in strips)
        {
            if (right <= start || left >= end)
            {
                rest.Add((start, end));
                continue;
            }

            if (left > start)
            {
                rest.Add((start, left));
            }

            if (right < end)
            {
                rest.Add((right, end));
            }
        }

        return rest;
    }

    // The opaque colour that is share parts of top over the rest of bottom.
    private static CaptionColour Mix(CaptionColour top, CaptionColour bottom, double share) =>
        new CaptionColour(
            255,
            MixChannel(top.R, bottom.R, share),
            MixChannel(top.G, bottom.G, share),
            MixChannel(top.B, bottom.B, share));

    private static byte MixChannel(byte top, byte bottom, double share) =>
        (byte)Math.Round(top * share + bottom * (1 - share), MidpointRounding.AwayFromZero);

    private static byte? Channel(string text)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            || !double.IsFinite(value) || value < 0 || value > 255)
        {
            return null;
        }

        return (byte)Math.Round(value, MidpointRounding.AwayFromZero);
    }

    private static byte? Alpha(string text)
    {
        bool percent = text.EndsWith('%');
        string number = percent ? text[..^1] : text;
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            || !double.IsFinite(value))
        {
            return null;
        }

        double alpha = percent ? value / 100 : value;
        if (alpha < 0 || alpha > 1)
        {
            return null;
        }

        return (byte)Math.Round(alpha * 255, MidpointRounding.AwayFromZero);
    }

    [GeneratedRegex(
        @"^rgba?\(\s*(?<r>[0-9]+(?:\.[0-9]+)?)\s*(?:,\s*|\s+)(?<g>[0-9]+(?:\.[0-9]+)?)\s*(?:,\s*|\s+)"
            + @"(?<b>[0-9]+(?:\.[0-9]+)?)\s*(?:[,/]\s*(?<a>[0-9]*\.?[0-9]+%?)\s*)?\)$",
        RegexOptions.CultureInvariant)]
    private static partial Regex RgbPattern();
}
