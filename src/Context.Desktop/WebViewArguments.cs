namespace Context;

/// <summary>
/// The browser start-up argument the Windows window hands WebView2 (job 840). WebView2 runs a sandboxed iframe in its
/// own renderer process by default, and that process's requests skip Photino's <c>WebResourceRequested</c> handler, so
/// the Mermaid frame's <c>mermaid-frame.js</c> went to whatever listens on <c>localhost:80</c> (an HTML 404 from
/// Windows' own web server). With <c>IsolateSandboxedIframes</c> off, the frame shares the page's process and the app
/// answers its script request from <c>wwwroot</c> like every other one. The frame keeps its <c>sandbox</c> attribute,
/// its opaque origin and its CSP; only the separate process is given up. Photino appends this to its own default
/// arguments, which it keeps.
/// </summary>
internal static class WebViewArguments
{
    /// <summary>The WebView2 argument for the Windows window; macOS passes none.</summary>
    public const string Windows = "--disable-features=IsolateSandboxedIframes";
}
