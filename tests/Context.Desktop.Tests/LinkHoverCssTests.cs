using System.Text.RegularExpressions;

namespace Context.Tests;

public sealed class LinkHoverCssTests
{
    private static string Block(string css, string selector)
    {
        Match match = Regex.Match(css, Regex.Escape(selector) + @"\s*\{([^}]*)\}");
        Assert.True(match.Success, selector + " not found");
        return match.Groups[1].Value;
    }

    private static string Read(params string[] parts)
    {
        return File.ReadAllText(Path.Combine(new[] { RepoFiles.Root(), RepoFiles.DesktopFolder }.Concat(parts).ToArray()));
    }

    [Fact]
    public void Link_HasPointerCursor()
    {
        string css = Read("editor", "src", "editor.css");
        Assert.Contains("cursor: pointer", Block(css, ".note-editor-body .link"));
    }

    [Fact]
    public void LinkHover_ChangesColorOrThicknessWithVariablesOnly()
    {
        string css = Read("editor", "src", "editor.css");
        string block = Block(css, ".note-editor-body .link:hover");
        Assert.True(block.Contains("color:") || block.Contains("text-decoration-thickness:"));
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b|rgb|hsl", block);
        Assert.Matches(@"color:\s*var\(--", block);
    }

    [Fact]
    public void BuiltBundle_HasBothRules()
    {
        string css = Read("wwwroot", "editor", "editor.css");
        Assert.Contains("cursor:pointer", Regex.Replace(Block(css, ".note-editor-body .link"), @"\s", ""));
        Assert.Contains(".note-editor-body .link:hover", css);
    }
}
