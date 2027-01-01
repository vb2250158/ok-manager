using System.Drawing;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Automation;
using ScriptManager.Core.Localization;
using ScriptManager.Agent;
using ScriptManager.Core.Services;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherWeGameVisualTests
{
    private const string Id = "custom-ok-nikke-cn";
    private static readonly string Pin = new('e', 64);
    private static readonly WeGameVisual Page = new(1920, 1080, 144, Pin, Pin, Pin);
    private static OfficialLauncherProfile Profile() =>
        new(Path.GetFullPath("platform/wegame.exe"), Path.GetFullPath("client/nikke.exe"),
            Path.GetFullPath("platform/QBBlinkTrial/browser.exe"), SelectedGame: "胜利女神：新的希望",
            StartButton: "启动", UiLauncherSha256: Pin, WeGameEntrySha256: Pin, WeGameVisual: Page);

    [Fact]
    public void WeGameReadCompletesBeforeAControlCanBeUsed()
    {
        var value = ObserveWeGamePage(ct => !ct.IsCancellationRequested, default);
        Assert.True(value);
    }

    [Fact]
    public void ABlockedWebViewCannotHoldTheQueueOrDeliverALateDecision()
    {
        using var release = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        var clicked = false;
        var cancelled = false;
        try
        {
            Assert.Throws<TimeoutException>(() =>
            {
                clicked = ObserveWeGamePage(ct =>
                {
                    release.Wait(TimeSpan.FromSeconds(3));
                    cancelled = ct.IsCancellationRequested;
                    finished.Set();
                    return true;
                }, default, 120);
            });
        }
        finally { release.Set(); }
        Assert.True(finished.Wait(TimeSpan.FromSeconds(3)));
        Assert.True(cancelled);
        Assert.False(clicked);
        Assert.Equal(7, ObserveWeGamePage(_ => 7, default));
    }

    [Fact]
    public void CancellingWhileReadingTheWebViewDiscardsEvenASuccessfulReply()
    {
        using var cancel = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => ObserveWeGamePage(_ =>
        {
            cancel.Cancel();
            return true;
        }, cancel.Token));
        var inspected = false;
        Assert.ThrowsAny<OperationCanceledException>(() => ObserveWeGamePage(_ => inspected = true, cancel.Token));
        Assert.False(inspected);
    }

    [Fact]
    public void TheSignedGameSpecificShortcutAndVisualOptInAreSeparate()
    {
        var p = Profile();
        Assert.Null(Validate(Id, p));
        var json = JsonSerializer.Serialize(p, AgentMessage.JsonOptions);
        Assert.Contains("\"weGameVisual\"", json);
        Assert.Equal(p, JsonSerializer.Deserialize<OfficialLauncherProfile>(json, AgentMessage.JsonOptions));
        Assert.Null(Validate(Id, p with { WeGameVisual = null }));
        Assert.Null(Validate(Id, p with { WeGameVisual = null, WeGameEntrySha256 = null, UiLauncherPath = null }));
        foreach (var wrong in new[] {
            p with { WeGameEntrySha256 = null }, p with { UiLauncherSha256 = null },
            p with { StartButton = "开始游戏" }, p with { SelectedGame = "其他游戏" },
            p with { WeGameVisual = Page with { Dpi = 96 } },
            p with { WeGameVisual = Page with { Width = 1280, Height = 720 } },
            p with { WeGameVisual = Page with { RootSha256 = "" } },
            p with { WeGameVisual = Page with { SelectionSha256 = "" } },
            p with { WeGameVisual = Page with { CheckedTermsSha256 = "" } },
            p with { WeGameVisual = Page with { CheckedTermsSha256 = new('z', 64) } },
            p with { WeGameVisual = Page with { StartMaskSha256 = "" } } })
            Assert.NotNull(Validate(Id, wrong));
    }

    [Fact]
    public void TheTermsCardRequiresTheEntirePinnedRectangleAndAllFiveCheckMarks()
    {
        var pixels = new byte[1920 * 1080 * 3];
        Assert.Equal(WeGameTerms.Absent, CheckWeGameTerms(Page, pixels));
        int At(int x, int y) => (y * 1920 + x) * 3;
        WeGameVisual WithCurrentDigest()
        {
            var card = new byte[470 * 282 * 3];
            for (int y = 0; y < 282; y++)
                Array.Copy(pixels, At(1360, 640 + y), card, y * 470 * 3, 470 * 3);
            return Page with { CheckedTermsSha256 = Convert.ToHexString(SHA256.HashData(card)) };
        }
        for (int y = 640; y < 922; y++)
            for (int x = 1360; x < 1830; x++)
            {
                var i = At(x, y);
                pixels[i] = 23; pixels[i + 1] = 20; pixels[i + 2] = 19;
            }
        Assert.Equal(WeGameTerms.Changed, CheckWeGameTerms(WithCurrentDigest(), pixels));
        int[] positions = [658, 709, 760, 811, 881];
        foreach (int top in positions)
        {
            void Mark(int x, int y)
            {
                int i = At(x + 1365, y + top);
                pixels[i + 1] = 185; pixels[i + 2] = 255;
            }
            for (int i = 0; i < 69; i++) Mark(i % 35, i / 35);
            Mark(9, 13); Mark(14, 22); Mark(25, 9);
        }
        var pinned = WithCurrentDigest();
        Assert.Null(Validate(Id, Profile() with { WeGameVisual = pinned }));
        Assert.Equal(WeGameTerms.Verified, CheckWeGameTerms(pinned, pixels));
        Assert.Equal(WeGameTerms.Changed, CheckWeGameTerms(Page, pixels));
        Assert.Equal(WeGameTerms.Changed, CheckWeGameTerms(pinned, []));
        foreach (var top in positions)
        {
            var i = At(1379, top + 22) + 2;
            pixels[i] = 0;
            Assert.Equal(WeGameTerms.Changed, CheckWeGameTerms(WithCurrentDigest(), pixels));
            pixels[i] = 255;
        }
        pixels[At(1829, 921) + 2] ^= 1;
        Assert.Equal(WeGameTerms.Changed, CheckWeGameTerms(pinned, pixels));
    }

    [Fact]
    public void NativeRendererDoesNotSubstituteForAnUnknownButtonOrUpdate()
    {
        var card = Page with { CheckedTermsSha256 = Pin };
        Assert.True(CanReadWeGameRenderer(card, null));
        Assert.False(CanReadWeGameRenderer(Page, null));
        Assert.False(CanReadWeGameRenderer(card with { Dpi = 96 }, null));
        Assert.False(CanReadWeGameRenderer(card, new WeGameOffer(1500, 1, 2, Pin)));
        var rect = new Rectangle(100, 50, 1920, 1080);
        var native = new WeGamePoint.Renderer(101, 100, 33, "Chrome_RenderWidgetHostHWND", true);
        var nodes = Enumerable.Range(0, 4).Select(i => new WeGamePoint.Node(33,
            i == 3 ? ControlType.Window.Id : ControlType.Pane.Id, rect, true, false, false, false,
            false, false, "node." + i, false) { NativeHandle = i == 3 ? 100 : 101 + i }).ToArray();
        WeGamePoint.Hit? Read(WeGamePoint.Renderer surface, WeGamePoint.Node[] path) =>
            WeGamePoint.InspectRenderer(33, rect, 100, surface, path).Hit;
        Assert.Equal(WeGamePoint.Fault.Structure, WeGamePoint.Inspect(33, rect, [nodes[0]]).Fault);
        Assert.Null(WeGamePoint.Path(33, rect, nodes));
        Assert.NotNull(Read(native, nodes));
        Assert.Null(Read(native, nodes[..3]));
        Assert.Null(Read(native, [.. nodes, nodes[3]]));
        foreach (var changed in new[] { native with { Child = 100 }, native with { Child = 77 },
            native with { Root = 77 }, native with { Pid = 55 }, native with { Available = false },
            native with { ClassName = "CefTopWindow" }, native with { ClassName = "WorkerW" } })
            Assert.Null(Read(changed, nodes));
        for (int i = 0; i < nodes.Length; i++)
        {
            var n = nodes[i];
            foreach (var changed in new[] { n with { Kind = ControlType.Custom.Id },
                n with { Kind = ControlType.Text.Id }, n with { Pid = 1 }, n with { Area = rect with { X = 105 } },
                n with { Enabled = false }, n with { Hidden = true }, n with { Password = true }, n with { Action = true },
                n with { Dialog = true }, n with { Start = true }, n with { Update = true },
                n with { Id = "" }, n with { Id = nodes[(i + 1) % 4].Id } })
            {
                var wrong = nodes.ToArray();
                wrong[i] = changed;
                Assert.Null(Read(native, wrong));
            }
        }
        Assert.Null(Read(native, [nodes[0] with { NativeHandle = 0 }, .. nodes.Skip(1)]));
        Assert.Null(Read(native, [.. nodes.Take(3), nodes[3] with { NativeHandle = 555 }]));
        var original = Read(native, nodes);
        var sameRoot = native with { Child = 102 };
        var replaced = Read(sameRoot, [nodes[0] with { NativeHandle = 102 }, .. nodes.Skip(1)]);
        Assert.NotNull(replaced);
        foreach (var other in new[] { replaced, new WeGamePoint.Hit("label", "document"),
            Read(native, [nodes[0], nodes[1] with { Id = "other" }, .. nodes.Skip(2)]) })
        {
            var mixed = new WeGameSequence();
            Assert.True(mixed.Read(_ => original, default));
            Assert.False(mixed.Read(i => i == 0 ? original : other, default));
            Assert.False(mixed.Complete);
        }
        var sequence = new WeGameSequence();
        for (int i = 0; i < 3; i++) Assert.True(sequence.Read(_ => original, default));
        Assert.True(sequence.Complete);
        Assert.True(sequence.SameRenderer(100, 33, rect.Location, _ => native));
        foreach (int i in new[] { 0, 1 })
        {
            var covered = WeGamePoint.PointAt(i);
            covered.Offset(rect.Location);
            Assert.False(sequence.SameRenderer(100, 33, rect.Location, p => p == covered ? sameRoot : native));
            Assert.False(sequence.SameRenderer(100, 33, rect.Location, p => p == covered ? default : native));
        }
    }

    [Fact]
    public void MatchingScreenSizeAndRendererDoNotReplaceTitleTabChannelOrStart()
    {
        // Synthetic masks only. No screenshot, profile, text or machine identity is embedded.
        var pixels = Enumerable.Repeat((byte)200, 1920 * 1080 * 3).ToArray();
        int At(int x, int y) => (y * 1920 + x) * 3;
        void Paint(int x, int y, int w, int h, byte b, byte g, byte r)
        {
            for (int j = y; j < y + h; j++)
                for (int i = x; i < x + w; i++)
                {
                    var k = At(i, j);
                    pixels[k] = b; pixels[k + 1] = g; pixels[k + 2] = r;
                }
        }
        byte[] Mask(int x, int y, int w, int h, int limit, bool light = false)
        {
            var bits = new byte[w * h];
            for (int i = 0; i < bits.Length; i++)
            {
                var k = At(x + i % w, y + i / w);
                int sum = pixels[k] + pixels[k + 1] + pixels[k + 2];
                if (light ? sum > limit : sum < limit) bits[i] = 1;
            }
            return bits;
        }
        Paint(45, 120, 140, 20, 0, 0, 0);
        Paint(70, 240, 15, 20, 0, 0, 0);
        Paint(70, 269, 90, 1, 255, 210, 0);
        Paint(1330, 987, 38, 31, 0, 0, 0);
        Paint(1330, 987, 15, 20, 250, 250, 250);
        Paint(1430, 970, 320, 60, 5, 195, 251);
        Paint(1591, 994, 37, 18, 0, 0, 0);
        byte[] selection = [.. Mask(45, 120, 140, 75, 180), .. Mask(70, 240, 90, 35, 360),
            .. Mask(1330, 987, 38, 31, 475, true)];
        var pinned = Page with { CheckedTermsSha256 = Pin,
            SelectionSha256 = Convert.ToHexString(SHA256.HashData(selection)),
            StartMaskSha256 = Convert.ToHexString(SHA256.HashData(Mask(1585, 987, 61, 31, 180))) };
        Assert.Null(CheckWeGamePixels(pinned, pixels));
        Assert.True(WeGamePoint.SingleGlyph(pixels));
        Assert.False(WeGamePoint.CentrePanel(pixels));
        foreach (var (x, y) in new[] { (45, 120), (70, 240), (1330, 987), (1591, 994) })
        {
            var changed = pixels.ToArray();
            for (int j = 0; j < 3; j++) changed[At(x, y) + j] ^= 255;
            Assert.NotNull(CheckWeGamePixels(pinned, changed));
        }
        Paint(70, 269, 90, 1, 200, 200, 200);
        Assert.NotNull(CheckWeGamePixels(pinned, pixels));
    }

    [Fact]
    public void TheHoverReadRequiresTwoSuccessfulPairsAndTheSameFinalPair()
    {
        var sequence = new WeGameSequence();
        Assert.False(sequence.Hovered);
        Assert.True(sequence.Read(_ => new("text", "page"), default));
        Assert.False(sequence.Hovered);
        Assert.True(sequence.Read(_ => new("text", "page"), default));
        Assert.True(sequence.Hovered);
        Assert.False(sequence.Complete);
        Assert.False(sequence.Read(_ => new("text", "other"), default));
        Assert.False(sequence.Hovered);
        Assert.False(sequence.Complete);
    }

    [Fact]
    public void BothOrdinaryFramesMustStayFreeOfTheTermsCard()
    {
        var sequence = new WeGameSequence();
        for (int round = 1; round <= 2; round++)
        {
            Assert.True(sequence.Read(_ => new("start", "doc"), default));
            Assert.False(sequence.CardReappeared(WeGameTerms.Absent));
            Assert.True(sequence.CardReappeared(WeGameTerms.Changed));
            Assert.True(sequence.CardReappeared(WeGameTerms.Verified));
        }
        Assert.True(sequence.Read(_ => new("start", "doc"), default));
        Assert.True(sequence.Complete);
        Assert.False(sequence.CardReappeared(WeGameTerms.Verified));
    }

    [Theory]
    [InlineData(100, 200)]
    [InlineData(-2950, -675)]
    public void BothPointsMustResolveTheSamePhysicalTextOnEveryFrame(int x, int y)
    {
        var region = new Rectangle(x, y, 1920, 1080);
        var label = new Rectangle(x + 1585, y + 987, 61, 31);
        foreach (var variant in new[] { "", ".4" })
        {
            const string doc = "42.3";
            var path = new List<WeGamePoint.Node>
            {
                new(33, ControlType.Document.Id, region, true, false, false, false, false, false, doc, false)
            };
            var id = doc + variant;
            foreach (var n in new[] { 0, 0, 0, 1, 1, 0, 1, 0, 0 })
            {
                id += "." + n;
                path.Insert(0, new(33, ControlType.Custom.Id, label, true, false, false, false, false, false, id, false));
            }
            path.Insert(0, new(33, ControlType.Text.Id, label, true, false, false, false, false, false, id + ".1", true));
            Assert.NotNull(WeGamePoint.Path(33, region, path));
            Assert.Null(WeGamePoint.Path(33, region, path.Take(1).ToArray()));
            Assert.Null(WeGamePoint.Path(33, region, path.Skip(1).ToArray()));
            Assert.Null(WeGamePoint.Path(33, region with { Width = 800 }, path));
            Assert.Null(WeGamePoint.Path(33, region with { Y = y + 1 }, path));
            for (int index = 0; index < path.Count; index++)
            {
                var t = path[index];
                foreach (var changed in new[] { t with { Pid = 37 }, t with { Id = t.Id + ".1" },
                    t with { Enabled = false }, t with { Password = true }, t with { Dialog = true },
                    t with { Hidden = true }, t with { Kind = ControlType.Window.Id } })
                {
                    var wrong = path.ToArray();
                    wrong[index] = changed;
                    Assert.Null(WeGamePoint.Path(33, region, wrong));
                }
            }
            var node = path[0];
            Assert.Equal(WeGamePoint.Fault.Geometry, WeGamePoint.Inspect(33, region with { X = x + 1 }, path).Fault);
            Assert.Equal(WeGamePoint.Fault.PathId, WeGamePoint.Inspect(33, region, [node with { Id = "other" }, .. path.Skip(1)]).Fault);
            Assert.Equal(WeGamePoint.Fault.Structure, WeGamePoint.Inspect(33, region, [node with { Start = false }, .. path.Skip(1)]).Fault);
            Assert.Equal(WeGamePoint.Fault.Unsafe, WeGamePoint.Inspect(33, region, [node with { Hidden = true }, .. path.Skip(1)]).Fault);
            foreach (var other in new[] { node with { Start = false }, node with { Action = true },
                node with { Focusable = true }, node with { Area = label with { X = x + 1586 } } })
            {
                var wrong = path.ToArray();
                wrong[0] = other;
                Assert.Null(WeGamePoint.Path(33, region, wrong));
            }
        }
        var action = WeGameAction;
        var target = new SilverButton(Profile(), new(33, 34, 80, "browser.exe"),
            x + action.X, y + action.Y, action.Width, action.Height);
        Assert.Equal((x + 1588, y + 1000), target.Center);
        Assert.Equal(new Point(1588, 1000), WeGamePoint.PointAt(0));
        Assert.Equal(new Point(1615, 1002), WeGamePoint.PointAt(1));
        Assert.True(OwnsSurface(region, target, (_, _) => true));
        Assert.False(OwnsSurface(region, target, (a, b) => (a, b) != target.Center));
    }

    [Theory]
    [InlineData("启动中")]
    [InlineData("QQ 扫码")]
    [InlineData("切换账号")]
    [InlineData("短信验证码")]
    [InlineData("用户协议")]
    [InlineData("确认支付")]
    [InlineData("更新")]
    [InlineData("立即更新")]
    [InlineData("修复")]
    [InlineData("游戏运行中")]
    [InlineData("安装游戏")]
    [InlineData("登录活动")]
    [InlineData("登录七天领取奖励")]
    [InlineData("隐 私 协 议")]
    [InlineData("维护中")]
    [InlineData("停服")]
    [InlineData("未开服")]
    [InlineData("当前停服")]
    [InlineData("服务器已停服")]
    [InlineData("服务器正在维护")]
    [InlineData("服务器正在维护，预计16点结束")]
    [InlineData("维护尚未结束")]
    [InlineData("暂未开服")]
    [InlineData("正在维护")]
    [InlineData("正在维护，请稍后再试")]
    [InlineData("当前正在维护，请稍后再试")]
    [InlineData("目前正在维护")]
    [InlineData("当前未开服")]
    [InlineData("当前已停服")]
    [InlineData("已开服 正在维护")]
    [InlineData("已开服 当前停服")]
    [InlineData("已开服 确认支付")]
    [InlineData("未登录")]
    [InlineData("请选择服务器")]
    [InlineData("立即电新")]
    [InlineData("修思游戏")]
    [InlineData("委托授权")]
    [InlineData("委托授杈")]
    [InlineData("请求授杈")]
    [InlineData("委托")]
    [InlineData("允许授")]
    [InlineData("微信")]
    [InlineData("验证")]
    [InlineData("人机")]
    public void TheButtonCanRemainVisibleBehindARequest(string text)
    {
        var start = new WeGameOcr.Read("启动", new(1586, 988, 58, 28));
        var msg = new WeGameOcr.Read(text, new(570, 345, 350, 30));
        Assert.NotEqual(WeGameOcr.Screen.Seen, WeGameOcr.CheckText([start, msg]));
        Assert.Equal(WeGameOcr.Screen.Seen, WeGameOcr.CheckText([start]));
        Assert.NotEqual(WeGameOcr.Screen.Seen, WeGameOcr.CheckText([start, start]));
        Assert.NotEqual(WeGameOcr.Screen.Seen, WeGameOcr.CheckText([msg]));
    }

    [Fact]
    public void WeGameServiceStatusUsesOnlyNearbyFragments()
    {
        var start = new WeGameOcr.Read("启动", new(1586, 988, 58, 28));
        var update = new WeGameOcr.Read("更新1MB", new(1500, 988, 120, 28), 1500);
        foreach (var (first, next, unavailable) in new[] {
            ("正在", "维护", true), ("未", "开服", true), ("停", "服", true),
            ("正在", "维护道具", false), ("当前", "停服维护已结束", false) })
        {
            var a = new WeGameOcr.Read(first, new(650, 340, first.Length * 28, 30));
            foreach (var (x, y, near) in new[] { (a.Bounds.Right + 2, 341, true), (651, 376, true), (994, 709, false) })
            {
                var b = new WeGameOcr.Read(next, new(x, y, next.Length * 28, 30));
                var stop = near && unavailable;
                var expected = stop ? WeGameOcr.Screen.Attention : WeGameOcr.Screen.Seen;
                Assert.Equal(expected, WeGameOcr.CheckText([a, b, start]));
                Assert.Equal(expected, WeGameOcr.CheckText([a, b, update], new(1, 2), 1500));
                Assert.Equal(stop ? WeGameOcr.Screen.Attention : WeGameOcr.Screen.Missing, WeGameOcr.CheckText([a, b]));
            }
        }
    }

    [Fact]
    public void WeGameNewsDoesNotOverrideCurrentServiceStatus()
    {
        var start = new WeGameOcr.Read("启动", new(1586, 988, 58, 28));
        var update = new WeGameOcr.Read("更新1MB", new(1500, 988, 120, 28), 1500);
        var a = new WeGameOcr.Read("服务器正在", new(730, 405, 180, 32));
        var b = new WeGameOcr.Read("维护", new(910, 405, 72, 32));
        foreach (var text in new[] { "服务器未开服", "游戏未开服" })
        {
            var status = a with { Text = text };
            Assert.Equal(WeGameOcr.Screen.Attention, WeGameOcr.CheckText([status, start]));
            Assert.Equal(WeGameOcr.Screen.Attention, WeGameOcr.CheckText([status, update], new(1, 2), 1500));
        }
        foreach (var text in new[] { "维护预告", "今日停服维护时间安排", "维护结束公告", "已开服",
            "不停服维护公告", "正在维护道具", "服务器正在维护公告" })
        {
            var news = new WeGameOcr.Read(text, new(1180, 828, 250, 24));
            Assert.Equal(WeGameOcr.Screen.Seen, WeGameOcr.CheckText([news, start]));
            Assert.Equal(WeGameOcr.Screen.Seen, WeGameOcr.CheckText([news, update], new(1, 2), 1500));
            Assert.Equal(WeGameOcr.Screen.Attention, WeGameOcr.CheckText([news, a, b, start]));
            Assert.Equal(WeGameOcr.Screen.Attention, WeGameOcr.CheckText([a, b, news, update], new(1, 2), 1500));
        }
    }

    [Fact]
    public void SplitCentralChecksBlockStartWithoutRejectingTheNewsOrUpdateLabel()
    {
        var start = new WeGameOcr.Read("启动", new(1586, 988, 58, 28));
        var badge = new WeGameOcr.Read("QQ", new(1330, 987, 38, 31));
        foreach (var (left, right) in new[] { ("验", "证"), ("人", "机") })
        {
            var a = new WeGameOcr.Read(left, new(760, 460, 40, 30));
            var b = new WeGameOcr.Read(right, new(800, 460, 40, 30));
            Assert.Equal(WeGameOcr.Screen.Attention, WeGameOcr.CheckText([a, b, start]));
            var news = new WeGameOcr.Read(left + right + "说明", new(1140, 826, 150, 28));
            Assert.Equal(WeGameOcr.Screen.Seen, WeGameOcr.CheckText([badge, start, news]));
        }
        var update = new WeGameOcr.Read("更新1MB", new(1500, 988, 120, 28), 1500);
        Assert.Equal(WeGameOcr.Screen.Seen, WeGameOcr.CheckText([badge, update], new(1, 2), 1500));
        Assert.NotEqual(WeGameOcr.Screen.Seen, WeGameOcr.CheckText([badge, start, update]));
    }

    [Fact]
    public void AShortCentralOverlayIsStillARequestEvenWithoutRecognizableText()
    {
        const int width = 1920, height = 1080;
        foreach (var (area, blocked) in new[] {
            (new Rectangle(740, 486, 440, 108), true),
            (new Rectangle(410, 190, 1060, 655), true),
            (new Rectangle(1060, 815, 640, 92), false) })
        {
            var frame = new byte[3 * width * height];
            for (int y = area.Top; y < area.Bottom; y++)
                frame.AsSpan((y * width + area.Left) * 3, area.Width * 3).Fill(54);
            Assert.Equal(blocked, WeGamePoint.CentrePanel(frame));
        }
    }

    [Fact]
    public void OnlyTheMeasuredUpdateAnnouncementIsExempt()
    {
        var start = new WeGameOcr.Read("启动", new(1586, 988, 58, 28));
        var news = new WeGameOcr.Read("胜利女神：新的希望 活动更新公告", new(1230, 869, 378, 18));
        Assert.Equal(WeGameOcr.Screen.Seen, WeGameOcr.CheckText([news, start]));
        Assert.NotEqual(WeGameOcr.Screen.Seen, WeGameOcr.CheckText([news with { Bounds = new(560, 405, 378, 18) }, start]));
        Assert.NotEqual(WeGameOcr.Screen.Seen, WeGameOcr.CheckText([news with { Text = "立即" + news.Text }, start]));
        Assert.NotEqual(WeGameOcr.Screen.Seen, WeGameOcr.CheckText([news with { Text = "购买" + news.Text }, start]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(-1)]
    public void TransientContainersAreNotHitsAndLateSuccessCannotContinueTheAttempt(int gap)
    {
        var sequence = new WeGameSequence();
        var order = new List<int>();
        WeGamePoint.Hit? Read(int index)
        {
            order.Add(index);
            return gap == order.Count - 1 ? null : new("text", "doc");
        }
        for (int cycle = 0; cycle < 3; cycle++)
            Assert.Equal(gap == -1 || cycle < gap / 2, sequence.Read(Read, default));
        Assert.Equal(gap == -1, sequence.Complete);
        Assert.False(sequence.Read(Read, default));
        Assert.Equal(new[] { 1, 0, 0, 1, 1, 0 }.Take(gap == -1 ? 6 : gap + 1), order);
    }

    [Fact]
    public void AnIncompleteSurfaceNeverCountsAsAHitOrTriggersAnotherProbe()
    {
        var area = new Rectangle(0, 0, 1920, 1080);
        var surface = new WeGamePoint.Node(33, ControlType.Custom.Id, area,
            true, false, false, false, false, false, "private-id", false);
        Assert.Equal(WeGamePoint.Fault.Empty, WeGamePoint.Inspect(33, area, []).Fault);
        foreach (var item in new[] { surface, surface with { Area = Rectangle.Empty, Id = "" },
            surface with { Action = true }, surface with { Hidden = true }, surface with { Focusable = true },
            surface with { Pid = 34 }, surface with { Dialog = true }, surface with { Start = true } })
        {
            var observed = WeGamePoint.Inspect(33, area, [item]);
            Assert.Null(observed.Hit);
            Assert.Equal(item == surface, observed.Fault == WeGamePoint.Fault.PassiveSurface);
        }
    }

    [Theory]
    [InlineData(0, "initial", "center")]
    [InlineData(1, "initial", "edge")]
    [InlineData(2, "confirm", "edge")]
    [InlineData(3, "confirm", "center")]
    [InlineData(4, "hover", "center")]
    [InlineData(5, "hover", "edge")]
    public void ControlFailureReportsOnlyTheFirstRejectedPoint(int gap, string stage, string point)
    {
        var sequence = new WeGameSequence();
        var reports = new List<string>();
        var shortcut = new WeGameShortcut(1) { Report = reports.Add };
        var reads = new List<int>();
        WeGamePoint.Sample Probe(int index)
        {
            reads.Add(index);
            return reads.Count == gap + 1 ? new(WeGamePoint.Fault.PassiveSurface) :
                new(WeGamePoint.Fault.None, new("private-text-id", "private-doc-id"));
        }
        for (int i = 0; i <= gap / 2; i++)
        {
            var issue = sequence.CheckControls(() => true, Probe, default);
            Assert.Equal(i == gap / 2 ? Loc.Get("WG_Controls") : null, issue);
            sequence.ReportFailure(shortcut.Report, default);
        }
        sequence.ReportFailure(shortcut.Report, default);
        Assert.Equal($"event=WG_Controls stage={stage} point={point} reason=PassiveSurface", Assert.Single(reports));
        Assert.Equal(new[] { 1, 0, 0, 1, 1, 0 }.Take(gap + 1), reads);
        Assert.False(sequence.Complete);
    }

    [Fact]
    public void FailureDistinguishesSurfacesIdentityAndUiaWithoutLoggingValues()
    {
        const string secret = "private-id-and-message";
        static WeGamePoint.Sample Hit(string text = secret, string doc = secret) =>
            new(WeGamePoint.Fault.None, new(text, doc));
        void Check(string reason, string point, Func<int, WeGamePoint.Sample> sample, Func<bool>? visible = null)
        {
            var sequence = new WeGameSequence();
            Assert.Equal(Loc.Get("WG_Controls"), sequence.CheckControls(visible ?? (() => true), sample, default));
            var lines = new List<string>();
            sequence.ReportFailure(lines.Add, default);
            Assert.Equal($"event=WG_Controls stage=initial point={point} reason={reason}", Assert.Single(lines));
        }
        var visits = 0;
        Check("LayerBefore", "none", _ => throw new Exception(), () => false);
        Check("LayerAfter", "none", _ => Hit(), () => ++visits == 1);
        Check("DocumentChanged", "edge", i => i == 1 ? Hit() : Hit(doc: "different"));
        Check("TextChanged", "edge", i => i == 1 ? Hit() : Hit(text: "different"));
        Check("ElementUnavailable", "center", _ => throw new ElementNotAvailableException(secret));
        Check("AccessDenied", "center", _ => throw new COMException(secret, unchecked((int)0x80070005)));
        Check("Com", "center", _ => throw new COMException(secret));
        Check("InvalidRead", "center", _ => throw new InvalidOperationException(secret));
    }

    [Fact]
    public void CancelledOrLateObserversCannotEmitAndLoggingCannotChangeTheFailure()
    {
        foreach (var cancelled in new[] { true, false })
        {
            var sequence = new WeGameSequence();
            var callbacks = 0;
            var issue = sequence.CheckControls(() => true, _ => new(WeGamePoint.Fault.PointRoot), default);
            sequence.ReportFailure(_ => { callbacks++; throw new InvalidOperationException(); }, new(cancelled));
            sequence.ReportFailure(_ => callbacks++, default);
            Assert.Equal(cancelled ? 0 : 1, callbacks);
            Assert.Equal(Loc.Get("WG_Controls"), issue);
        }
    }

    [Fact]
    public void ASecondMirrorIsNotTheOriginalHitAndCancellationStopsImmediately()
    {
        var changed = new WeGameSequence();
        Assert.False(changed.Read(index => new("text", index.ToString()), default));
        Assert.False(changed.Read(_ => new("text", "1"), default));
        var stopped = new WeGameSequence();
        using var cancel = new CancellationTokenSource();
        int reads = 0;
        Assert.ThrowsAny<OperationCanceledException>(() => stopped.Read(_ =>
        {
            reads++;
            cancel.Cancel();
            return new("text", "doc");
        }, cancel.Token));
        Assert.Equal(1, reads);
        Assert.False(stopped.Complete);
    }


    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(18)]
    [InlineData(91)]
    [InlineData(92)]
    public void HeldMouseButtonsOrModifiersPrecludeAWeGameClick(int key)
    {
        Assert.True(VisualKeysReleased(_ => 0, true));
        Assert.False(VisualKeysReleased(k => k == key ? short.MinValue : (short)0, true));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(999, false)]
    [InlineData(1000, true)]
    [InlineData(1175, true)]
    public void ADelayedTimerDoesNotGrantThePageAnExtraStart(int elapsed, bool expired)
    {
        const long start = 2L * uint.MaxValue;
        using var delayed = new CancellationTokenSource();
        var deadline = start + 1000;
        void Check() => CheckLaunchDeadline(delayed.Token, deadline, start + elapsed);
        if (expired) Assert.Throws<OperationCanceledException>(Check);
        else Check();
        Assert.False(delayed.IsCancellationRequested);
        CheckLaunchDeadline(delayed.Token, null, start + elapsed);
        delayed.Cancel();
        Assert.Throws<OperationCanceledException>(Check);
        Assert.Throws<OperationCanceledException>(() => CheckLaunchDeadline(delayed.Token, null, start + elapsed));
    }

    [Theory]
    [InlineData(1750, 750, true)]
    [InlineData(1751, 750, false)]
    [InlineData(10, 751, false)]
    [InlineData(10, 840, false)]
    [InlineData(1900, 200, true)]
    public void TheFinalWindowCheckCannotExtendEitherDeadline(int controls, int delay, bool allow)
    {
        long time = 100;
        var hover = new HoverCheck(() => { time += controls; return null; }, () => time) { Moved = true };
        Assert.Null(hover.Read(() => null, default));
        time += delay;
        Assert.Equal(allow, hover.Fresh);
    }

    [Theory]
    [InlineData("login")]
    [InlineData("disabled")]
    [InlineData("replaced")]
    [InlineData("focus")]
    [InlineData("overlay")]
    [InlineData("timeout")]
    [InlineData("stale")]
    [InlineData("cancel")]
    [InlineData("normal")]
    public void AfterHoverRechecksTheControlsBeforeTheLastFrame(string state)
    {
        var b = new SilverButton(Profile(), new(12, 2, 20, "browser.exe"), 100, 120, 120, 40);
        using var cts = new CancellationTokenSource();
        var order = new List<string>();
        var presses = 0;
        long clock = 1000;
        string? Controls()
        {
            order.Add("controls");
            if (state == "cancel") cts.Cancel();
            if (state == "timeout") clock += 2501;
            return state is "login" or "disabled" or "replaced" or "focus" ? state : null;
        }
        var hover = new HoverCheck(Controls, () => clock);
        string? Pixels()
        {
            order.Add("pixels");
            if (hover.Moved && state == "stale") clock += 2501;
            return hover.Moved && state == "overlay" ? state : null;
        }
        void Click() => ClickVerifiedSilver(b, () => hover.Read(Pixels, cts.Token) == null ? b : null,
            _ => { }, (_, _) => { order.Add("move"); hover.Moved = true; }, () => b.Center,
            () =>
            {
                if (!hover.Fresh) throw new InvalidOperationException();
                presses++;
            }, () => { }, cts.Token);
        if (state == "normal") Click();
        else if (state == "cancel") Assert.ThrowsAny<OperationCanceledException>(Click);
        else Assert.Throws<InvalidOperationException>(Click);
        Assert.Equal(state == "normal" ? 1 : 0, presses);
        Assert.Equal(["pixels", "pixels", "move", "controls"], order.Take(4));
        Assert.Equal(state is "normal" or "overlay" or "stale" ? 5 : 4, order.Count);
    }

    [Fact]
    public void CheckTheSelectedPageChannelAndEnabledGlyphsEvenWhenTheIconChanges()
    {
        var frame = new byte[1920 * 1080 * 3];
        static int At(int x, int y) => (y * 1920 + x) * 3;
        byte[] Fill(int x, int y, int width, int height, int ones, bool inverted = false)
        {
            var mask = new byte[width * height];
            for (var i = 0; i < mask.Length; i++)
            {
                var at = At(x + i % width, y + i / width);
                if (i < ones) mask[i] = 1;
                if (inverted == (i < ones)) frame.AsSpan(at, 3).Fill(235);
                else frame.AsSpan(at, 3).Clear();
            }
            return mask;
        }
        var title = Fill(45, 120, 140, 75, 2500);
        var tab = Fill(70, 240, 90, 35, 265);
        var qq = Fill(1330, 987, 38, 31, 330, true);
        for (var x = 75; x < 155; x++)
        {
            frame[At(x, 269)] = 255;
            frame[At(x, 269) + 2] = 60;
        }
        for (var y = 970; y < 1030; y++)
            for (var x = 1430; x < 1750; x++)
            {
                frame[At(x, y) + 1] = 185;
                frame[At(x, y) + 2] = 255;
            }
        static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
        var page = Page with
        {
            SelectionSha256 = Hash([.. title, .. tab, .. qq]),
            StartMaskSha256 = Hash(Fill(1585, 987, 61, 31, 750))
        };
        string? Check() => CheckWeGamePixels(page, frame);
        Assert.Null(Check());
        frame.AsSpan(At(1540, 989), 12 * 3).Clear();
        Assert.Null(Check());
        foreach (var (x, y) in new[] { (46, 120), (72, 241), (1335, 987), (1586, 988) })
        {
            var at = At(x, y);
            for (var c = 0; c < 3; c++) frame[at + c] ^= 255;
            Assert.NotNull(Check());
            for (var c = 0; c < 3; c++) frame[at + c] ^= 255;
        }
        Assert.Null(Check());
        Assert.NotNull(CheckWeGamePixels(page with { Dpi = 96 }, frame));
        Assert.NotNull(CheckWeGamePixels(page, []));
        for (var y = 970; y < 1030; y++) frame.AsSpan(At(1430, y), 100 * 3).Fill(150);
        Assert.NotNull(Check());
    }

    [Theory]
    [InlineData("already-running", 0, 0)]
    [InlineData("after-shortcut", 1, 0)]
    [InlineData("normal", 1, 1)]
    public async Task AtMostOneShortcutAndOneClickAndNoLauncherInputAfterThat(string mode, int open, int press)
    {
        var client = new Window(73, 74, 200, "nikke.exe");
        var platform = new Window(15, 0, 20, "wegame.exe");
        var ready = new Observation(Step.Ready, Client: client);
        int shortcuts = 0, clicks = 0, pages = 0, checks = 0;
        StartupOrigin? origin = null;
        var actual = await WaitForClientAsync(
            () => mode == "already-running" ? ready : new(Step.Launch, () => shortcuts++),
            _ => Task.CompletedTask, _ => { }, default, starting: owner => origin = new(owner, 100),
            afterLaunch: () => mode == "after-shortcut" ? ready :
                ++pages == 1 ? new(Step.Wait) : new(Step.Start, () => clicks++, LauncherOwner: platform),
            afterStart: () => ++checks < 5 ? new(Step.Wait) :
                ObserveWeGameClient(origin, client, _ => platform.Pid, (o, _) => o.Host == platform));
        Assert.Equal(client, actual);
        Assert.Equal((open, press), (shortcuts, clicks));
        Assert.Equal((press * 2, press * 6), (pages, checks));
    }

    [Fact]
    public void AStableInputIndicatorCannotStandInForTheGameWindow()
    {
        var indicator = new Window(49, 30, 117, "nikke.exe");
        var game = indicator with { Handle = 32 };
        string Class(nint h) => h switch
        {
            30 => "UAC_InputIndicatorOverlayWnd",
            31 => "#32770",
            32 => "UnityWndClass",
            _ => ""
        };
        Assert.Equal(game, SelectWeGameClient(game, "", 32, Class, window => window == game));
        Assert.Equal(game, SelectWeGameClient(indicator, null, 32, Class, window => window == game));
        Assert.Null(SelectWeGameClient(indicator, null, 30, Class, _ => true));
        Assert.Null(SelectWeGameClient(indicator, null, 31, Class, _ => true));
        Assert.Null(SelectWeGameClient(indicator, null, 32, Class, _ => false));
        Assert.Null(SelectWeGameClient(indicator, "required", 32, Class, _ => true));
        Assert.Null(SelectWeGameClient(indicator with { Handle = 31 }, null, 32, Class, _ => true));
        Assert.Null(SelectWeGameClient(game, null, 32, Class, _ => false));
    }

    [Fact]
    public async Task TheVerifiedPlatformCanOutliveItsWebViewWithoutGrantingACloseRequest()
    {
        var owner = new Window(15, 0, 20, "wegame.exe");
        var game = new Window(73, 74, 200, "nikke.exe");
        foreach (bool before in new[] { false, true })
        {
            var shortcut = new WeGameShortcut(100);
            int dispatched = 0, clicked = 0, reads = 0, started = 0;
            if (before) Assert.NotNull(shortcut.Observe(owner));
            var result = await WaitForClientAsync(
                () => new(Step.Launch, () => dispatched++), _ => Task.CompletedTask, _ => { }, default,
                started: () => started++, starting: _ => clicked++,
                afterLaunch: () =>
                {
                    Assert.True(++reads <= 2);
                    shortcut.ClientAppeared();
                    var pinned = shortcut.Observe(reads == 1 && !before ? owner : null);
                    return ObserveWeGameClient(pinned, game, _ => owner.Pid, (o, _) => o.Host == owner);
                });
            Assert.Equal(game, result);
            Assert.Equal((1, 0, 2, 0), (dispatched, clicked, reads, started));
            Assert.True(shortcut.AttachOnly);
        }
    }

    [Fact]
    public void TheShortcutCannotInventOrSwitchPlatformIdentity()
    {
        var owner = new Window(15, 0, 20, "wegame.exe");
        var shortcut = new WeGameShortcut(100);
        Assert.Null(shortcut.Observe(null));
        Assert.False(shortcut.AttachOnly);
        Assert.Equal(new StartupOrigin(owner, 100), shortcut.Observe(owner));
        shortcut.ClientAppeared();
        foreach (var impostor in new[] { owner with { Pid = 16 }, owner with { Created = 21 },
            owner with { Image = "unrelated.exe" } })
            Assert.Null(shortcut.Observe(impostor));
        Assert.Equal(new StartupOrigin(owner, 100), shortcut.Observe(null));
        Assert.True(shortcut.AttachOnly);
        Assert.Null(new WeGameShortcut(300).Observe(null));
    }

    [Fact]
    public void TheRealClientMustBeNewAndBelongToThatSamePlatformProcess()
    {
        var origin = new StartupOrigin(new(15, 0, 20, "wegame.exe"), 100);
        var fresh = new Window(73, 74, 200, "nikke.exe");
        foreach (var rejected in new[] {
            ObserveWeGameClient(origin, fresh, _ => 16, (_, _) => true),
            ObserveWeGameClient(origin, fresh, _ => 15, (_, _) => false),
            ObserveWeGameClient(origin, fresh with { Created = 99 }, _ => 15, (_, _) => true),
            ObserveWeGameClient(null, fresh, _ => 15, (_, _) => true) })
        {
            Assert.Equal(Step.Wait, rejected.Step);
            Assert.Null(rejected.Client);
            Assert.Null(rejected.Invoke);
        }
    }

    [Fact]
    public void OnlyConsecutiveVerifiedBackgroundSamplesChangeTheWaitReason()
    {
        var platform = new Window(15, 0, 20, "wegame.exe");
        var origin = new StartupOrigin(platform, 100);
        var game = new Window(73, 74, 200, "nikke.exe");
        Observation Sample(Window? w, int pid = 15, bool same = true) =>
            CheckWeGameClient(origin, null, w, _ => pid, (_, _) => same);
        foreach (var reset in new[] { Sample(null), Sample(game, 16), Sample(game, same: false),
            Sample(game with { Created = 100 }), Sample(game with { Handle = 75 }),
            Sample(game with { Created = 201 }), Sample(game with { Pid = 80 }),
            ObserveWeGameClient(origin, game, _ => 15, (_, _) => true) })
        {
            var shortcut = new WeGameShortcut(100);
            var first = shortcut.Describe(Sample(game));
            Assert.Equal(Loc.Get("WG_Client"), first.Reason);
            var repeated = shortcut.Describe(Sample(game));
            Assert.Equal(Loc.Get("WG_Background"), repeated.Reason);
            Assert.Equal(Step.Wait, repeated.Step);
            Assert.Null(repeated.Client);
            Assert.Null(repeated.Invoke);
            Assert.Null(repeated.LauncherOwner);
            Assert.Equal(Loc.Get("WG_Client"), shortcut.Describe(reset).Reason);
            Assert.Equal(Loc.Get("WG_Client"), shortcut.Describe(Sample(game)).Reason);
        }
    }

    [Fact]
    public async Task BackgroundReportsDoNotCountAsReadyOrStartAnotherClient()
    {
        var host = new Window(15, 0, 20, "wegame.exe");
        var origin = new StartupOrigin(host, 100);
        var game = new Window(73, 74, 200, "nikke.exe");
        var shortcut = new WeGameShortcut(100);
        int starts = 0, samples = 0, warnings = 0;
        var accepted = await WaitForClientAsync(
            () => new(Step.Start, () => starts++, LauncherOwner: host), _ => Task.CompletedTask,
            reason => { if (reason == Loc.Get("WG_Background")) warnings++; }, default,
            afterStart: () =>
            {
                Assert.True(++samples <= 4);
                return shortcut.Describe(CheckWeGameClient(origin, samples > 2 ? game : null,
                    samples > 2 ? null : game, _ => host.Pid, (_, _) => true));
            });
        Assert.Equal(game, accepted);
        Assert.Equal((1, 4, 1), (starts, samples, warnings));
    }

    [Fact]
    public async Task AStoppedQueueCannotClickAfterLateControlDiscovery()
    {
        using var stop = new CancellationTokenSource();
        var clicks = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitForClientAsync(
            () => new(Step.Launch, () => { }), _ => Task.CompletedTask, _ => { }, stop.Token,
            afterLaunch: () =>
            {
                stop.Cancel();
                return new(Step.Start, () => clicks++);
            }));
        Assert.Equal(0, clicks);
    }

    [Theory]
    [InlineData(AppLanguage.En)]
    [InlineData(AppLanguage.ZhHans)]
    [InlineData(AppLanguage.ZhHant)]
    public void AllWeGameStatesAreLocalized(AppLanguage language)
    {
        foreach (var suffix in new[] { "Binding", "Version", "Window", "Size", "Selected", "Start", "Changed", "Controls", "Attention",
            "Idle", "Visible", "Client", "Background", "Capture", "Stale", "Ocr", "TimeoutFmt" })
            Assert.Contains("WG_" + suffix, Loc.GetKeys(language));
    }
}
