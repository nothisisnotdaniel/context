namespace Context.Tests;

// Job 840: the one WebView2 start-up argument the Windows window passes.
public sealed class WebViewArgumentsTests
{
    // AC-1, AC-5: only the sandboxed-frame process isolation is switched off; no argument loosens web security, opens
    // file access or lets the frame reach another host.
    [Fact]
    public void Windows_TurnsOffOnlyTheSandboxedFrameProcess()
    {
        Assert.Equal("--disable-features=IsolateSandboxedIframes", WebViewArguments.Windows);
    }
}
