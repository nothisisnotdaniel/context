namespace Context.Tests;

// 836: the window's minimum client size and the outer size Photino gets for it.
public sealed class WindowMinimumTests
{
    // 836 AC-4: the minimum client area is 480 x 360 device-independent pixels.
    [Fact]
    public void Client_Is480By360()
    {
        Assert.Equal((480, 360), (WindowMinimum.ClientWidth, WindowMinimum.ClientHeight));
    }

    // 836 AC-12: the outer size is the scaled client plus the frame, rounded up.
    [Theory]
    [InlineData(16, 39, 1.0, 496, 399)]
    [InlineData(16, 39, 1.5, 736, 579)]
    [InlineData(0, 28, 1.0, 480, 388)]
    [InlineData(0, 0, 1.25, 600, 450)]
    [InlineData(1, 1, 1.0001, 482, 362)]
    public void Outer_AddsTheFrameToTheScaledClient(int frameWidth, int frameHeight, double scale, int width, int height)
    {
        Assert.Equal((width, height), WindowMinimum.Outer(frameWidth, frameHeight, scale));
    }
}
