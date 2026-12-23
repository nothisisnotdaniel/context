namespace Context.Tests;

// 518 AC-1, AC-5, AC-6: a show request restores the window when it is minimized at that request, raises it, and flashes
// its taskbar button when the raise is refused, all inside one Invoke; no failure leaves FrontRaise.Bring.
public sealed class FrontRaiseTests
{
    // AC-1, AC-5: an open window is only raised.
    [Fact]
    public void Open_RaisedOnly()
    {
        FakeFrontWindow window = new FakeFrontWindow();

        FrontRaise.Bring(window);

        Assert.Equal(["Invoke", "Raise"], window.Calls);
    }

    // AC-1, AC-5: a minimized window is restored, then raised.
    [Fact]
    public void Minimized_RestoredThenRaised()
    {
        FakeFrontWindow window = new FakeFrontWindow();
        window.Minimize();

        FrontRaise.Bring(window);

        Assert.Equal(["Invoke", "Restore", "Raise"], window.Calls);
        Assert.False(window.IsMinimized);
    }

    // AC-1, AC-5: three consecutive handovers alternating open, minimized, open; each one reads the state afresh.
    [Fact]
    public void ConsecutiveHandovers_OpenMinimizedOpen()
    {
        FakeFrontWindow window = new FakeFrontWindow();

        FrontRaise.Bring(window);
        window.Minimize();
        FrontRaise.Bring(window);
        FrontRaise.Bring(window);

        Assert.Equal(["Invoke", "Raise", "Invoke", "Restore", "Raise", "Invoke", "Raise"], window.Calls);
    }

    // AC-1: a primary restored by an earlier request and minimized again is restored again.
    [Fact]
    public void RestoredBefore_MinimizedAgain_RestoredAgain()
    {
        FakeFrontWindow window = new FakeFrontWindow();
        window.Minimize();
        FrontRaise.Bring(window);

        window.Minimize();
        FrontRaise.Bring(window);

        Assert.Equal(["Invoke", "Restore", "Raise", "Invoke", "Restore", "Raise"], window.Calls);
        Assert.False(window.IsMinimized);
    }

    // AC-1, AC-5: a refused raise flashes once; an accepted one never flashes.
    [Fact]
    public void RefusedRaise_FlashesOnce_AcceptedNever()
    {
        FakeFrontWindow window = new FakeFrontWindow();
        window.RaiseAnswers(false, true);
        window.Minimize();

        FrontRaise.Bring(window);
        FrontRaise.Bring(window);

        Assert.Equal(["Invoke", "Restore", "Raise", "Flash", "Invoke", "Raise"], window.Calls);
    }

    // AC-6: a throw from any member stays inside Bring, and the next request still restores and raises.
    [Theory]
    [InlineData("Invoke")]
    [InlineData("IsMinimized")]
    [InlineData("Restore")]
    [InlineData("Raise")]
    [InlineData("Flash")]
    public void Throws_NeverLeavesBring_NextRequestWorks(string member)
    {
        FakeFrontWindow window = new FakeFrontWindow { ThrowsFrom = member, ThrowCount = 1 };
        if (member == "Flash")
        {
            window.RaiseAnswers(false);
        }

        window.Minimize();

        Exception? thrown = Record.Exception(() => FrontRaise.Bring(window));

        Assert.Null(thrown);
        window.Minimize();
        FrontRaise.Bring(window);
        Assert.Equal(["Invoke", "Restore", "Raise"], window.Calls[^3..]);
    }
}
