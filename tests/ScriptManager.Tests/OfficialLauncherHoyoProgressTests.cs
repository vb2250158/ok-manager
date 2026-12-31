using System.Text.Json;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherHoyoProgressTests
{
    private static readonly Window Host = new(7, 8, 9, "HYP.exe");
    private static readonly Window Game = new(10, 11, 12, "ZenlessZoneZero.exe");
    private static readonly HoyoControl Button = new(Host, Step.Start, "42.51.4.-31", new(10, 20, 120, 30));
    private static readonly Observation Ready = new(Step.Ready, Client: Game);

    [Theory]
    [InlineData("绝区零", "nap_cn")]
    [InlineData("崩坏：星穹铁道", "hkrpg_cn")]
    public void ASecondGameDocumentCannotBorrowTheTargetTitle(string title, string route)
    {
        Assert.False(ForeignHoyoDocument(title, title));
        Assert.False(ForeignHoyoDocument(title, "https://hyp-api.mihoyo.com/hypfe/index.html#/" + route));
        Assert.False(ForeignHoyoDocument(title, null));
        Assert.True(ForeignHoyoDocument(title, "原神"));
        Assert.True(ForeignHoyoDocument(title, "https://hyp-api.mihoyo.com/hypfe/index.html#/hk4e_cn"));
        Assert.True(ForeignHoyoDocument(title, "https://example.invalid/hypfe/index.html#/" + route));
    }

    [Theory]
    [InlineData("ULLMUSSCC", "US")]
    [InlineData("LLUULMSSULCC", "LUS")]
    [InlineData("CLMUSCC", "")]
    [InlineData("RLMUSCC", "")]
    [InlineData("SULMSCC", "S")]
    [InlineData("WWCC", "")]
    public async Task NeverReopenOrReselectAfterUpdateOrObservingTheClient(string steps, string expected)
    {
        var progress = new HoyoProgress();
        var sent = "";
        int i = 0;
        Observation Read() => steps[i++] switch
        {
            'L' => new(Step.Launch, () => sent += 'L'),
            'M' => new(Step.Select, () => sent += 'M'),
            'U' => new(Step.Update, () => sent += 'U'),
            'S' => new(Step.Start, () => sent += 'S', LauncherOwner: Host),
            'R' => new(Step.Wait) { ClientRunning = true },
            'C' => Ready,
            _ => new(Step.Wait)
        };
        var window = await WaitForClientAsync(Read, _ => Task.CompletedTask, _ => { }, default, hoyo: progress);
        Assert.Equal(Game, window);
        Assert.Equal(expected, sent);
        Assert.Equal(steps.Length, i);
        Assert.Equal(HoyoClient.WindowSeen, progress.Receipt!.Client);
        progress.Confirm(sent.Contains('S') && IsNewClient("zzz-od", new(Host, 11), window));
        HoyoAction Expect(char c) => expected.Contains(c) ? HoyoAction.Submitted : HoyoAction.NotAttempted;
        Assert.Equal(new HoyoLaunchReceipt(Expect('L'), Expect('M'), Expect('U'), Expect('S'),
            expected.Contains('S') ? HoyoClient.NewWindowConfirmed : HoyoClient.Confirmed), progress.Receipt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyInvokeTheFreshMatchingControl(bool update)
    {
        var step = update ? Step.Update : Step.Start;
        var button = Button with { Step = step };
        var i = 0;
        var sent = new List<int>();
        Observation Reading(HoyoControl b)
        {
            int captured = i;
            return new(step, () => sent.Add(captured)) { Control = b };
        }
        Observation Read() => ++i switch
        {
            1 or 3 or 7 or 8 or 9 => Reading(button),
            2 => new(Step.Wait),
            4 => Reading(button with { Runtime = "replacement" }),
            5 => Reading(button with { Bounds = new(25, 30, 120, 30) }),
            6 => Reading(button with { Host = Host with { Created = 22 } }),
            10 or 11 => Ready,
            _ => throw new InvalidOperationException()
        };
        await WaitForClientAsync(Read, _ => Task.CompletedTask, _ => { }, default, hoyo: new());
        Assert.Equal([8], sent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationKeepsTheOriginalImmutableReceiptEvenWhenTheProviderReturnsLate(bool inside)
    {
        using var stop = new CancellationTokenSource();
        using var resume = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var left = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = new HoyoProgress();
        var calls = 0;
        void Block() { entered.TrySetResult(); resume.Wait(TimeSpan.FromSeconds(10)); }
        Observation Read()
        {
            if (!inside) Block();
            return new(Step.Start, () => { calls++; Block(); }, LauncherOwner: Host);
        }
        var task = ObserveWithDeadlineAsync(async () =>
        {
            try { return await WaitForClientAsync(Read, _ => Task.CompletedTask, _ => { }, stop.Token, hoyo: progress); }
            finally { left.TrySetResult(); }
        }, stop.Token);
        HoyoLaunchReceipt? saved;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(3)));
            saved = progress.Receipt;
            Assert.False(left.Task.IsCompleted);
        }
        finally { resume.Set(); }
        await left.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(inside ? 1 : 0, calls);
        Assert.Equal(inside ? HoyoAction.Attempted : HoyoAction.NotAttempted, saved!.Start);
    }

    [Fact]
    public async Task ExpiredDeadlineBlocksTheActionWithoutAnAttempt()
    {
        var progress = new HoyoProgress { Deadline = 0 };
        var sent = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitForClientAsync(
            () => new(Step.Start, () => sent = true), _ => Task.CompletedTask, _ => { }, default, hoyo: progress));
        Assert.False(sent);
        Assert.Equal(HoyoAction.NotAttempted, progress.Receipt!.Start);
    }

    [Fact]
    public async Task LauncherReceiptStaysWithTheOriginalTargetWithoutGrantingAttemptCredit()
    {
        var progress = new HoyoProgress();
        Assert.Null(progress.Receipt);
        await Assert.ThrowsAsync<InvalidOperationException>(() => WaitForClientAsync(
            () => new(Step.Update, () => throw new InvalidOperationException()),
            _ => Task.CompletedTask, _ => { }, default, hoyo: progress));
        var at = DateTimeOffset.Now;
        var attempt = new QueueAttempt(at, 1);
        var target = ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop);
        var row = attempt.Record(target, new() { ScriptId = "m7a", StartedAt = at, EndedAt = at,
            Status = RunHistoryItemStatus.Failed, ExitCode = -1 });
        var result = new ScriptRunResult(row.ScriptId, -1, false) { PreflightFailed = true, HoyoLaunch = progress.Receipt };
        var scope = new DailyAttemptScope(row.ScriptId, null, row.TargetKey!, null, new DateOnly(2026, 1, 1), 4);
        Assert.Null(DailyAttemptPolicy.RecordReceipt(row, scope, result, [], null));
        var saved = JsonSerializer.Deserialize<RunHistoryItem>(JsonSerializer.Serialize(row))!;
        Assert.Equal(attempt.Id, saved.AttemptId);
        Assert.Equal(HoyoAction.Attempted, saved.HoyoLaunch!.Update);
        Assert.Equal(HoyoAction.NotAttempted, saved.HoyoLaunch.Start);
        Assert.Null(saved.AssistantStartedAt);
        Assert.Null(saved.RunCount);
        Assert.Null(JsonSerializer.Deserialize<RunHistoryItem>("{}")!.HoyoLaunch);
        var other = new QueueAttempt(at, 1).Record(target, new() { ScriptId = "zzz-od" });
        DailyAttemptPolicy.RecordReceipt(other, scope, result, [], null);
        Assert.DoesNotContain("HoyoLaunch", JsonSerializer.Serialize(other));
    }
}
