using System.Text.Json;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Services;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherHandoffTests
{
    private static readonly Window Client = new(8, 432, 900, Path.GetFullPath("game/Client.exe"));
    private static readonly Window Host = new(9, 231, 500, Path.GetFullPath("launcher/Launcher.exe"));
    private static readonly CaptureWindowIdentity Expected = new(Client.Pid, Client.Handle, Client.Created, Client.Image);
    private static readonly DesktopSample Ready = new(Client, true, Host.Handle, Host, 700, 5500);
    private static readonly DesktopSample Active = new(Client, true, Client.Handle);

    [Fact]
    public void ExistingBindingsDoNotRequestForeground()
    {
        var profile = JsonSerializer.Deserialize<OfficialLauncherProfile>(
            """{"launcherPath":"Launcher.exe","clientPath":"Client.exe"}""", AgentMessage.JsonOptions)!;
        Assert.False(profile.HandoffForeground);
        var json = JsonSerializer.Serialize(profile with { HandoffForeground = true }, AgentMessage.JsonOptions);
        Assert.True(JsonSerializer.Deserialize<OfficialLauncherProfile>(json, AgentMessage.JsonOptions)!.HandoffForeground);
    }

    [Fact]
    public void OnlyRegisteredMainWindowOrVerifiedLauncherCanYield()
    {
        var pid = Environment.ProcessId;
        var manager = HandoffSource(321, pid, 321, () => throw new Exception());
        Assert.Equal((pid, (nint)321), (manager!.Pid, manager.Handle));
        Assert.Null(HandoffSource(322, pid, 321, () => throw new Exception())); // Manager dialog.
        Assert.Null(HandoffSource(321, pid + 1, 321, () => throw new Exception())); // Recycled HWND.
        Assert.Null(HandoffSource(0, 0, 0, () => throw new Exception()));
        Assert.Null(HandoffSource(Host.Handle, Host.Pid + 1, 321, () => Host));
        Assert.Null(HandoffSource(Host.Handle + 1, Host.Pid, 321, () => Host));
        Assert.Null(HandoffSource(Host.Handle, Host.Pid, 321, () => null));
        Assert.Equal(Host, HandoffSource(Host.Handle, Host.Pid, 321, () => Host));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task IdleMainWindowOrLauncherYieldsAtMostOnceAndChecksResult(bool manager, bool accepted)
    {
        var source = manager ? HandoffSource(321, Environment.ProcessId, 321, () => null)! : Host;
        var start = Ready with { Source = source, Foreground = source.Handle, IdleMs = 1000 };
        var samples = new Queue<DesktopSample>([start, start with { IdleMs = 4200 }, accepted ? Active : start]);
        var delays = new List<int>();
        var calls = new List<nint>();
        var status = await HandoffAsync(Expected, samples.Dequeue, calls.Add,
            (ms, _) => { delays.Add(ms); return Task.CompletedTask; }, default);
        Assert.Equal(accepted ? Handoff.Activated : Handoff.NotConfirmed, status);
        Assert.Equal([Client.Handle], calls);
        Assert.Equal([3232, 150], delays);
        Assert.Empty(samples);
    }

    [Theory]
    [InlineData(1, false, 1)]
    [InlineData(4, false, 1)]
    [InlineData(32, false, 1)]
    [InlineData(33, false, 0)]
    [InlineData(4, true, 0)]
    public async Task AShortTimerTickIsToleratedButNewInputIsNot(int early, bool interrupted, int requests)
    {
        int sent = 0, waits = 0;
        var sample = Ready with { IdleMs = 0 };
        await HandoffAsync(Expected, () => sample, _ => sent++, (ms, _) =>
        {
            if (++waits == 1)
            {
                Assert.Equal(4232, ms);
                sample = Ready with { IdleMs = (uint)(ms - early), Input = interrupted ? 701u : 700u };
            }
            else sample = Active;
            return Task.CompletedTask;
        }, default);
        Assert.Equal(requests, sent);
        Assert.Equal(1 + sent, waits);
    }

    [Fact]
    public void InputTicksWrapWithoutTreatingAFutureTickAsIdle()
    {
        Assert.Equal(4200u, IdleMilliseconds(3150, uint.MaxValue - 1049));
        Assert.Equal(0u, IdleMilliseconds(2600, 2603));
    }

    [Fact]
    public void HandoffMessagesExistInEachLanguage()
    {
        foreach (var language in new[] { AppLanguage.En, AppLanguage.ZhHans, AppLanguage.ZhHant })
        foreach (var name in Enum.GetNames<Handoff>().Append("ClientChanged"))
        {
            var key = "Handoff_" + name;
            Assert.Contains(key, Loc.GetKeys(language));
            Assert.DoesNotContain('\r', Loc.Get(key, language));
            Assert.DoesNotContain('\n', Loc.Get(key, language));
        }
    }

    [Fact]
    public async Task ActiveClientForeignForegroundOrMinimizedClientNeedsNoInputOrDelay()
    {
        foreach (var sample in new[] { Active with { Input = 1999 }, Ready with { Usable = false },
            Ready with { Source = null }, Ready with { Foreground = 932 } })
        {
            var status = await HandoffAsync(Expected, () => sample, _ => throw new Exception(),
                (_, _) => throw new Exception(), default);
            Assert.Equal(sample.Foreground == Client.Handle ? Handoff.AlreadyForeground : Handoff.LeftAlone, status);
        }
    }

    [Fact]
    public async Task ChangesDuringIdlePeriodNeverStealForeground()
    {
        foreach (var now in new[] { Ready with { Input = 701 }, Ready with { IdleMs = 4100 },
            Ready with { Usable = false }, Ready with { Source = null }, Ready with { Foreground = 333 },
            Ready with { Source = Host with { Created = 550 } }, Active })
        {
            var samples = new Queue<DesktopSample>([Ready, now]);
            var status = await HandoffAsync(Expected, samples.Dequeue, _ => throw new Exception(),
                (_, _) => Task.CompletedTask, default);
            Assert.Equal(now == Active ? Handoff.AlreadyForeground : Handoff.LeftAlone, status);
            Assert.Empty(samples);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task LostOrReplacedClientNeverReachesHelper(int at)
    {
        foreach (var changed in new Window?[] { null, Client with { Created = 955 }, Client with { Pid = 99 },
            Client with { Handle = 999 }, Client with { Image = Host.Image } })
        {
            int checks = 0, sent = 0;
            await Assert.ThrowsAsync<InvalidOperationException>(() => HandoffAsync(Expected,
                () => ++checks == at ? Ready with { Client = changed } : Ready,
                _ => sent++, (_, _) => Task.CompletedTask, default));
            Assert.Equal(at == 3 ? 1 : 0, sent);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task StopBeforeDuringOrAfterHandoffIsPreserved(int at)
    {
        using var stop = new CancellationTokenSource();
        int checks = 0, sent = 0;
        if (at == 0) stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HandoffAsync(Expected,
            () => { if (++checks == at) stop.Cancel(); return Ready; },
            _ => sent++, (_, _) => Task.CompletedTask, stop.Token));
        Assert.Equal(at == 3 ? 1 : 0, sent);
        Assert.Equal(at, checks);
    }
}
