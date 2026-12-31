using System.Drawing;
using System.Windows.Automation;
using ScriptManager.Agent;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Services;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherWeGameUpdateTests
{
    private static readonly Window Host = new(7, 17, 27, "browser.exe");
    private static readonly Window Owner = new(8, 0, 18, "wegame.exe");
    private static readonly Window Client = new(9, 19, 29, "nikke.exe");
    private static readonly WeGameOffer Offer = new(1528, 149.0m, 2, new('d', 64));
    private static readonly WeGameOcr.Read Label = new("更新 149.0MB", new(1527, 988, 170, 30), 1528);

    [Theory]
    [InlineData("更新 149.0MB", true)]
    [InlineData("更 新 １４９．０ ＭＢ", true)]
    [InlineData("更新149·0MB", true)]
    [InlineData("更新 9KB", true)]
    [InlineData("更新 20.02GB", true)]
    [InlineData("更新", false)]
    [InlineData("更新0.0MB", false)]
    [InlineData("更新 1,5MB", false)]
    [InlineData("更新 1..5MB", false)]
    [InlineData("更新 9 MB/s", false)]
    [InlineData("更新 95%", false)]
    [InlineData("更新 1/4", false)]
    [InlineData("更新 -2GB", false)]
    [InlineData("暂停更新149.0MB", false)]
    [InlineData("继续更新149.0MB", false)]
    [InlineData("安装149.0MB", false)]
    [InlineData("更新149.0MB确认", false)]
    [InlineData("充值更新149.0MB", false)]
    [InlineData("更新149.0MB￥3", false)]
    [InlineData("查询版本信息 1/4", false)]
    public void RequirePositiveDownloadSizeAndKnownUnit(string text, bool accepted) =>
        Assert.Equal(accepted, WeGameOcr.ParsePackage(text) != default);

    [Theory]
    [InlineData("登录")]
    [InlineData("付款")]
    [InlineData("授权")]
    [InlineData("付费")]
    [InlineData("协议")]
    [InlineData("确认")]
    [InlineData("微信")]
    [InlineData("下载中")]
    [InlineData("安装中")]
    [InlineData("切换账号")]
    [InlineData("人机验证")]
    [InlineData("启动")]
    [InlineData("更新说明")]
    [InlineData("更新 149.0MB")]
    public void OtherControlOrModalAlwaysVetoesTheOffer(string text)
    {
        var extra = new WeGameOcr.Read(text, new(770, 450, 170, 26));
        var title = new WeGameOcr.Read("更新说明", new(1368, 736, 88, 21));
        var news = new WeGameOcr.Read("胜利女神：新的希望 活动更新公告", new(1230, 869, 378, 18));
        WeGameOcr.Screen Check(params WeGameOcr.Read[] rows) =>
            WeGameOcr.CheckText(rows, new(149.0m, 2), 1528);
        Assert.Equal(WeGameOcr.Screen.Seen, Check(title, news, Label));
        Assert.NotEqual(WeGameOcr.Screen.Seen, Check(Label, extra));
        Assert.NotEqual(WeGameOcr.Screen.Seen, Check(Label, Label));
        Assert.NotEqual(WeGameOcr.Screen.Seen, Check(Label with { UpdateLeft = 1509 }));
        Assert.NotEqual(WeGameOcr.Screen.Seen, Check(Label with { Text = "更新 149.1MB" }));
        Assert.NotEqual(WeGameOcr.Screen.Seen, Check(Label with { Text = "更新 149.0GB" }));
        Assert.NotEqual(WeGameOcr.Screen.Seen, Check(Label with { Bounds = extra.Bounds }));
        Assert.NotEqual(WeGameOcr.Screen.Seen, Check(title with { Text = "立即更新说明" }, Label));
        Assert.NotEqual(WeGameOcr.Screen.Seen, WeGameOcr.CheckText([Label]));
    }

    [Fact]
    public void UpdateCaptionAndStartCaptionAreNotInterchangeable()
    {
        Assert.True(Offer.Matches("更新"));
        Assert.True(Offer.Matches("更新 149.0 MB"));
        foreach (var text in new[] { "启动", "更新149.1MB", "开始游戏", "更新149.0GB", "暂停更新", "确认" })
            Assert.False(Offer.Matches(text));
        Assert.Equal(Offer.PointAt(0), new Point(Offer.Target.X + Offer.Target.Width / 2, Offer.Target.Y + Offer.Target.Height / 2));
        Assert.True(Offer.Label.Contains(Offer.PointAt(0)));
        Assert.True(Offer.Label.Contains(Offer.PointAt(1)));
    }

    [Fact]
    public void RequireTheSameTwoPointTextAndDocumentPathOnUpdate()
    {
        var client = new Rectangle(110, 95, 1920, 1080);
        var label = Offer.Label;
        label.Offset(client.Location);
        var doc = new WeGamePoint.Node(7, ControlType.Document.Id, client, true, false,
            false, false, false, false, "doc", false);
        var path = new List<WeGamePoint.Node> { doc };
        foreach (var bit in new[] { 0, 0, 0, 1, 1, 0, 1, 0, 0, 1 })
            path.Insert(0, doc with { Kind = ControlType.Custom.Id, Id = path[0].Id + "." + bit });
        var leaf = path[0] with { Kind = ControlType.Text.Id, Area = label, Update = true };
        path[0] = leaf;
        Assert.Null(WeGamePoint.Inspect(7, client, path).Hit);
        Assert.NotNull(WeGamePoint.Inspect(7, client, path, Offer).Hit);
        foreach (var wrong in new[] { leaf with { Pid = 9 }, leaf with { Enabled = false }, leaf with { Hidden = true },
            leaf with { Dialog = true }, leaf with { Password = true }, leaf with { Focusable = true },
            leaf with { Action = true }, leaf with { Id = "other" }, leaf with { Area = WeGamePoint.Label },
            leaf with { Update = false }, leaf with { Start = true } })
        {
            path[0] = wrong;
            Assert.Null(WeGamePoint.Inspect(7, client, path, Offer).Hit);
        }
        path[0] = leaf;
        path[^1] = doc with { Id = "other" };
        Assert.Null(WeGamePoint.Inspect(7, client, path, Offer).Hit);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SameShortcutWaitsForOneUpdateAndTwoFreshStartFrames(bool alreadyUpdating)
    {
        var flow = new WeGameUpdateFlow();
        var actions = new List<string>();
        var statuses = new List<string>();
        var timeline = new Queue<string>([alreadyUpdating ? "busy" : "offer", "offer", "busy", "start",
            "lost", "start", "other", "start", "select", "start", "start"]);
        Observation Next()
        {
            var frame = timeline.Dequeue();
            var host = frame == "other" ? Host with { Created = 29 } : Host;
            var view = frame == "lost" ? new Observation(Step.Wait) :
                new Observation(frame == "select" ? Step.Select : Step.Start, () => actions.Add(frame), LauncherOwner: Owner);
            return flow.Observe(host, view, frame == "offer", frame == "busy", default);
        }
        int clients = 0;
        var actual = await WaitForClientAsync(() => new(Step.Launch, () => actions.Add("shortcut")),
            _ => Task.CompletedTask, statuses.Add, default, () => actions.Add("started"),
            starting: owner => { Assert.Equal(Owner, owner); actions.Add("origin"); },
            afterLaunch: Next, afterStart: () => { clients++; return new(Step.Ready, Client: Client); });
        Assert.Equal(Client, actual);
        Assert.Empty(timeline);
        Assert.Equal(2, clients);
        Assert.Equal(alreadyUpdating ? new[] { "shortcut", "origin", "start", "started" } :
            new[] { "shortcut", "offer", "origin", "start", "started" }, actions);
        Assert.Contains(Loc.Get(alreadyUpdating ? "WG_Updating" : "WG_UpdateSent"), statuses);
    }

    [Fact]
    public void PendingUpdateNeitherReplaysNorTakesForegroundOnLostOrReplacedWindows()
    {
        var flow = new WeGameUpdateFlow();
        int sent = 0;
        var page = new Observation(Step.Start, () => sent++, LauncherOwner: Owner);
        var once = flow.Observe(Host, page, true, false, default);
        Assert.Equal(Step.Update, once.Step);
        Assert.Null(once.LauncherOwner);
        once.Invoke!();
        Assert.Throws<InvalidOperationException>(once.Invoke);
        foreach (var alternate in new[] { Host with { Handle = 30 }, Host with { Pid = 10 }, Host with { Created = 40 } })
        {
            Assert.False(flow.SameWindow(alternate));
            Assert.Null(flow.Observe(alternate, page, false, false, default).Invoke);
        }
        Assert.Null(flow.Observe(Host, page, true, false, default).Invoke);
        Assert.Null(flow.Observe(Host, page with { Step = Step.Select }, false, false, default).Invoke);
        Assert.Equal(Loc.Get("WG_UpdateSent"), flow.Wait().Reason);
        Assert.Equal(1, sent);
    }

    [Fact]
    public async Task CancellationDiscardsThePendingActionAndLeavesTheNextObservationIndependent()
    {
        using var stop = new CancellationTokenSource();
        var flow = new WeGameUpdateFlow();
        var pending = flow.Observe(Host, new(Step.Start, () => Assert.Fail("late update")), true, false, stop.Token);
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(pending.Invoke!);
        Assert.False(flow.Pending);

        int attempts = 0;
        using var limit = new CancellationTokenSource();
        var page = new Observation(Step.Start, () => attempts++);
        int ticks = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitForClientAsync(
            () => flow.Observe(Host, page, true, false, limit.Token),
            _ => { if (++ticks == 4) limit.Cancel(); return Task.CompletedTask; }, _ => { }, limit.Token));
        Assert.Equal(1, attempts);
        Assert.Equal(Loc.Get("WG_UpdateSent"), flow.Wait().Reason);
        Assert.Equal(Client, await WaitForClientAsync(() => new(Step.Ready, Client: Client),
            _ => Task.CompletedTask, _ => { }, default));
    }
}
