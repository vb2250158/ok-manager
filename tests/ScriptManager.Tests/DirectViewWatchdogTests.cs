using ScriptManager.Win32;

namespace ScriptManager.Tests;

public sealed class DirectViewWatchdogTests
{
    [Fact]
    public void OffscreenPointFallsBackToThePrimaryMonitor()
    {
        var primary = DirectViewMonitor.Primary;
        if (primary == 0) return; // No interactive display on this test host.
        Assert.Equal(primary, DirectViewMonitor.FromPointOrPrimary(new System.Drawing.Point(int.MaxValue, 0)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(123)]
    public void StationaryCursor_RetriesOnceAfterFiveSecondsWithoutWrites(long published)
    {
        var watchdog = new DirectViewWatchdog();
        if (published > 0) Assert.False(watchdog.ShouldRestart(published, false));

        for (var i = 0; i < 4; i++) Assert.False(watchdog.ShouldRestart(published, false));
        Assert.True(watchdog.ShouldRestart(published, false));
        Assert.False(watchdog.ShouldRestart(published, false));
    }

    [Fact]
    public void MovingCursor_DetectsStallSoonerAndProgressResetsIt()
    {
        var watchdog = new DirectViewWatchdog();
        Assert.False(watchdog.ShouldRestart(10, false));
        Assert.False(watchdog.ShouldRestart(10, true));
        Assert.False(watchdog.ShouldRestart(11, true));
        Assert.False(watchdog.ShouldRestart(11, true));
        Assert.True(watchdog.ShouldRestart(11, true));
    }

    [Fact]
    public void RestartedCapture_OneStillFrameDoesNotCauseARetryLoop()
    {
        var watchdog = new DirectViewWatchdog(allowRestart: false);
        for (var i = 0; i < 60; i++) Assert.False(watchdog.ShouldRestart(1, false));

        for (var i = 2; i <= 11; i++) Assert.False(watchdog.ShouldRestart(i, false));
        Assert.False(watchdog.ShouldRestart(11, true));
        Assert.True(watchdog.ShouldRestart(11, true));
    }

    [Fact]
    public void Preview_UncoversRdpEvenIfAgentNeverFinishesRestart_AndResumesOnFreshFrame()
    {
        Assert.False(DirectViewWatchdog.ShouldShow(-1, 100));
        Assert.True(DirectViewWatchdog.ShouldShow(100, 5099));
        Assert.False(DirectViewWatchdog.ShouldShow(100, 5100));
        Assert.False(DirectViewWatchdog.ShouldShow(100, 60_000));
        Assert.True(DirectViewWatchdog.ShouldShow(60_000, 60_000));
    }
}
