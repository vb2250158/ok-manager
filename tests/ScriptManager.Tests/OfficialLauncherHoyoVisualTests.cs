using ScriptManager.Core.Services;
using ScriptManager.Core.Localization;
using ScriptManager.Agent;
using static ScriptManager.Core.Services.OfficialLauncher;
using System.Drawing;
using System.Security.Cryptography;
using System.Text.Json;
using OA = ScriptManager.Agent.WeGameOcr;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherHoyoVisualTests
{
    private static readonly string Digest = new('a', 64);
    private static readonly HoyoVisual Page = new(144, "Fixture", Digest, Digest, Digest, Digest);
    private static readonly OfficialLauncherProfile P = new(
        Path.GetFullPath("fixture/launcher.exe"), Path.GetFullPath("fixture/ZenlessZoneZero.exe"),
        Path.GetFullPath("fixture/version/HYP.exe"), ["--game=nap_cn"], SelectedGame: "绝区零",
        MatchHoyoButtonPair: true, UiLauncherSha256: Digest) { HoyoVisual = Page };
    private static readonly Window Owner = new(1, 2, 3, P.UiLauncherPath!);
    private static readonly OA.Read Game = new("独家频段", new(215, 475, 126, 30));
    private static readonly OA.Read Start = new("开 始 游 戏", new(1560, 935, 105, 26));
    private static readonly OA.Read Dx = new("使用DX12启动 说明", new(1467, 1011, 276, 29));

    [Fact]
    public void OnlyTheBoundCnHostAndGameCanUseTheVisualFallback()
    {
        Assert.Null(Validate("zzz-od", P));
        Assert.Null(Validate("zzz-od", P with { HoyoVisual = null, UiLauncherSha256 = null }));
        foreach (var bad in new[] { P with { SelectedGame = "原神" }, P with { MatchHoyoButtonPair = false },
                P with { UiLauncherSha256 = null }, P with { Arguments = ["--game=hkrpg_cn"] }, P with { Arguments = null },
                P with { UiLauncherPath = P.LauncherPath }, P with { HoyoVisual = Page with { WindowClass = "" } },
                P with { HoyoVisual = Page with { SelectionSha256 = "" } }, P with { HoyoVisual = Page with { Dpi = 0 } },
                P with { HoyoVisual = Page with { StartMaskSha256 = "" } }, P with { HoyoVisual = Page with { Dx12MaskSha256 = "" } },
                P with { HoyoVisual = Page with { RootSha256 = "" } } })
            Assert.NotNull(Validate("zzz-od", bad));
        var star = P with { SelectedGame = "崩坏：星穹铁道", Arguments = ["--game=hkrpg_cn"],
            ClientPath = Path.GetFullPath("fixture/StarRail.exe") };
        Assert.NotNull(Validate("m7a", star));
        Assert.Null(Validate("m7a", star with { HoyoVisual = null }));
    }

    [Fact]
    public void CalibrationRoundTripsUsingTheOfficialBindingAndAgentContract()
    {
        var wire = JsonSerializer.Serialize(P, AgentMessage.JsonOptions);
        using var doc = JsonDocument.Parse(wire);
        var calibration = doc.RootElement.GetProperty("hoyoVisual");
        Assert.Equal(Page.Dx12MaskSha256, calibration.GetProperty("dx12MaskSha256").GetString());
        Assert.Equal(Page.WindowClass, calibration.GetProperty("windowClass").GetString());
        var restored = JsonSerializer.Deserialize<OfficialLauncherProfile>(wire, AgentMessage.JsonOptions);
        Assert.NotNull(restored);
        Assert.Equal(Page, restored.HoyoVisual);
        Assert.Null(Validate("zzz-od", restored));
        var missing = JsonSerializer.Deserialize<OfficialLauncherProfile>("{}", AgentMessage.JsonOptions);
        Assert.Null(missing!.HoyoVisual);
    }

    [Fact]
    public void AColdLaunchRechecksBothProgramsAndAnyNewHostBeforeOpening()
    {
        var current = typeof(OfficialLauncher).Assembly.Location;
        var digest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(current)));
        var bound = P with { UiLauncherPath = current, LauncherPath = current, UiLauncherSha256 = digest };
        var page = Page with { RootSha256 = digest };
        CheckHoyoOpen(bound, page, _ => false, () => false, default, null);
        Assert.Throws<InvalidOperationException>(() => CheckHoyoOpen(bound, Page, _ => false, () => false, default, null));
        Assert.Throws<InvalidOperationException>(() => CheckHoyoOpen(bound with { UiLauncherSha256 = Digest },
            page, _ => false, () => false, default, null));
        Assert.Throws<InvalidOperationException>(() => CheckHoyoOpen(bound, page, _ => false, () => true, default, null));
        foreach (var file in new[] { bound.ClientPath, current })
            Assert.Throws<InvalidOperationException>(() => CheckHoyoOpen(bound, page, p => p == file, () => false, default, null));
        Assert.ThrowsAny<OperationCanceledException>(() => CheckHoyoOpen(bound, page, _ => false, () => false, new(true), null));
        Assert.ThrowsAny<OperationCanceledException>(() => CheckHoyoOpen(bound, page, _ => false, () => false, default, 0));
    }

    [Fact]
    public void AmbiguousInstancesAndActionableControlsAreNotAnEmptyShell()
    {
        Assert.True(HoyoSingleWindow(2, [2]));
        Assert.False(HoyoSingleWindow(2, []));
        Assert.False(HoyoSingleWindow(2, [3]));
        Assert.False(HoyoSingleWindow(2, [2, 3]));
        Assert.False(HoyoSingleWindow(2, [2, 2]));
        Assert.True(IsHoyoShellNode(1, 1, 50033, "", false, false));
        Assert.False(IsHoyoShellNode(1, 2, 50033, "", false, false));
        Assert.False(IsHoyoShellNode(1, 1, 50033, "", true, false));
        Assert.False(IsHoyoShellNode(1, 1, 50033, "", false, true));
        Assert.False(IsHoyoShellNode(1, 1, 50000, "", false, false));
        Assert.False(IsHoyoShellNode(1, 1, 50030, "", false, false));
        Assert.False(IsHoyoShellNode(1, 1, 50033, "登录", false, false));
    }

    [Fact]
    public void NeitherSelectingATabNorRelaunchingCanReplaceTheActivePage()
    {
        int calls = 0;
        foreach (var select in new[] { new Observation(Step.Select), new(Step.Select, () => calls++) })
        {
            var guarded = PreserveHoyoSelection(P, Owner, select);
            Assert.Equal(Step.Wait, guarded.Step);
            Assert.Null(guarded.Invoke);
        }
        var start = new Observation(Step.Start, () => calls++);
        Assert.Same(start, PreserveHoyoSelection(P, Owner, start));
        Assert.Null(PreserveHoyoSelection(P, Owner with { Image = P.LauncherPath }, start).Invoke);
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("使用 DX12 启动 说明")]
    [InlineData("囗 使 用 D × 12 启 动 说 明 > L")]
    [InlineData("使用Dx12启动说明")]
    public void OnlyOneVerifiedLabelSuppliesTheTarget(string text)
    {
        Assert.Equal(OA.Screen.Seen, OA.CheckHoyoText([Game, Start, Dx with { Text = text }], out var hit));
        Assert.Equal(Start.Bounds, hit);
        Assert.False(HoyoDx12.IntersectsWith(hit!.Value));
        Assert.NotEqual(OA.Screen.Seen, OA.CheckHoyoText([Game, Start, Start, Dx], out _));
        Assert.NotEqual(OA.Screen.Seen, OA.CheckHoyoText([Game, Start], out _));
        Assert.NotEqual(OA.Screen.Seen, OA.CheckHoyoText([Game, Dx], out _));
        Assert.NotEqual(OA.Screen.Seen, OA.CheckHoyoText([Start, Dx], out _));
        Assert.NotEqual(OA.Screen.Seen, OA.CheckHoyoText([Game, Start with { Bounds = Dx.Bounds }, Dx], out _));
        Assert.NotEqual(OA.Screen.Seen, OA.CheckHoyoText([Game with { Bounds = Start.Bounds }, Start, Dx], out _));
        Assert.NotEqual(OA.Screen.Seen, OA.CheckHoyoText([Game, Start, Dx with { Bounds = Start.Bounds }], out _));
    }

    [Theory]
    [InlineData("崩坏：星穹铁道")]
    [InlineData("原神")]
    [InlineData("星穹铁道")]
    [InlineData("崩坏3")]
    [InlineData("未定事件簿")]
    [InlineData("充值")]
    [InlineData("正在解压")]
    [InlineData("退出游戏")]
    [InlineData("请确认")]
    [InlineData("登录")]
    [InlineData("扫码验证")]
    [InlineData("开始更新")]
    [InlineData("暂停下载")]
    [InlineData("购买")]
    [InlineData("维护中")]
    [InlineData("开始游戏")]
    [InlineData("使用DX12启动")]
    public void AnotherPageOrAnUnresolvedDialogVetoesTheAction(string text)
    {
        var note = new OA.Read(text, new(525, 350, 170, 42));
        Assert.NotEqual(OA.Screen.Seen, OA.CheckHoyoText([Game, Start, Dx, note], out _));
        Assert.NotEqual(OA.Screen.Missing, OA.CheckHoyoText([note], out _));
    }

    [Fact]
    public void LocalOcrRequiresAnUnambiguousMatchingLabel()
    {
        var larger = Start with { Bounds = new(1560, 931, 108, 36) };
        Assert.Equal(larger, OA.HoyoLocalLabel([larger], null));
        Assert.Equal(larger, OA.HoyoLocalLabel([larger], Start.Bounds));
        Assert.Null(OA.HoyoLocalLabel([], null));
        Assert.Null(OA.HoyoLocalLabel([larger, Start], Start.Bounds));
        Assert.Null(OA.HoyoLocalLabel([larger with { Text = "确认开始游戏" }], Start.Bounds));
        Assert.Null(OA.HoyoLocalLabel([larger with { Bounds = Dx.Bounds }], null));
        Assert.Null(OA.HoyoLocalLabel([larger with { Bounds = new(1560, 931, 50, 36) }], null));
        Assert.Null(OA.HoyoLocalLabel([larger], new(1536, 918, 68, 14)));
        foreach (var generic in new[] { "调频", "丽都" })
            Assert.NotEqual(OA.Screen.Seen, OA.CheckHoyoText([Game with { Text = generic }, Start, Dx], out _));
    }

    private static (byte[] Pixels, HoyoVisual Page) Sample()
    {
        var bgr = new byte[1920 * 1080 * 3];
        static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
        byte[] Mask(Rectangle area, Func<int, int, bool> on, bool yellow)
        {
            var mask = new byte[area.Width * area.Height];
            for (int y = 0; y < area.Height; y++)
            for (int x = 0; x < area.Width; x++)
            {
                int i = ((area.Top + y) * 1920 + area.Left + x) * 3;
                if (on(x, y))
                {
                    mask[y * area.Width + x] = 1;
                    if (!yellow) Array.Fill(bgr, (byte)160, i, 3);
                }
                else if (yellow) { bgr[i + 1] = 220; bgr[i + 2] = 240; }
                else Array.Fill(bgr, (byte)80, i, 3);
            }
            return mask;
        }
        var ink = Mask(HoyoSearch, (x, y) => x is > 35 and < 85 && y is > 16 and < 32, true);
        var box = Mask(HoyoDx12, (x, y) => x is 5 or 24 || y is 5 or 24, false);
        var icon = new byte[HoyoSelection.Width * HoyoSelection.Height * 3];
        Array.Fill(icon, (byte)244, 0, 3 * 200);
        for (int y = 0; y < HoyoSelection.Height; y++)
            Array.Copy(icon, y * HoyoSelection.Width * 3, bgr, ((HoyoSelection.Top + y) * 1920 + HoyoSelection.Left) * 3,
                HoyoSelection.Width * 3);
        return (bgr, Page with { SelectionSha256 = Hash(icon),
            StartMaskSha256 = Hash(ink), Dx12MaskSha256 = Hash(box) });
    }

    [Fact]
    public void WrongDimensionsSelectionCheckboxOrGlyphCannotSupplyAnAction()
    {
        var (pixels, page) = Sample();
        Assert.Null(HoyoFrameIssue(page, pixels));
        Assert.NotNull(HoyoFrameIssue(page, []));
        foreach (var region in new[] { HoyoSelection, HoyoSearch, HoyoDx12 })
        {
            int i = ((region.Top + region.Height / 2) * 1920 + region.Left + region.Width / 2) * 3;
            byte prior = pixels[i];
            pixels[i] = 255;
            Assert.NotNull(HoyoFrameIssue(page, pixels));
            pixels[i] = prior;
        }
        Assert.Null(HoyoFrameIssue(page, pixels));
        var blank = new byte[HoyoSelection.Width * HoyoSelection.Height * 3];
        for (int y = HoyoSelection.Top; y < HoyoSelection.Bottom; y++)
            Array.Clear(pixels, (y * 1920 + HoyoSelection.Left) * 3, HoyoSelection.Width * 3);
        Assert.NotNull(HoyoFrameIssue(page with { SelectionSha256 = Convert.ToHexString(SHA256.HashData(blank)) }, pixels));
    }

    [Fact]
    public void DarkMarksAndWhiteOcclusionsCannotHideBehindTheSameBinaryMask()
    {
        var (pixels, page) = Sample();
        var dx = ((HoyoDx12.Top + 14) * 1920 + HoyoDx12.X + 14) * 3;
        Array.Fill(pixels, (byte)0, dx, 3);
        Assert.NotNull(HoyoFrameIssue(page, pixels));
        Array.Fill(pixels, (byte)80, dx, 3);
        var edge = ((HoyoSearch.Top + 4) * 1920 + HoyoSearch.X + 4) * 3;
        pixels[edge] = 104;
        Assert.Null(HoyoFrameIssue(page, pixels));
        Array.Fill(pixels, (byte)255, edge, 3);
        Assert.NotNull(HoyoFrameIssue(page, pixels));
    }

    [Fact]
    public void RecheckMustMatchTheActualDetectedWordsAfterHover()
    {
        var (pixels, page) = Sample();
        var hit = Start.Bounds;
        var check = new HoyoFrameCheck(page, (_, _) => hit);
        Assert.Null(check.Verify(pixels, default));
        Assert.Equal(hit, check.Target);
        Assert.Null(check.Verify(pixels, default));
        hit.Offset(2, 0);
        Assert.NotNull(check.Verify(pixels, default));
        Assert.NotEqual(hit, check.Target);
        Assert.NotNull(new HoyoFrameCheck(page, (_, _) => Dx.Bounds).Verify(pixels, default));
        Assert.NotNull(new HoyoFrameCheck(page, (_, _) => null).Verify(pixels, default));
        Assert.NotNull(new HoyoFrameCheck(page, (_, _) => throw new PlatformNotSupportedException()).Verify(pixels, default));
        Assert.ThrowsAny<OperationCanceledException>(() => check.Verify(pixels, new(true)));
    }

    [Fact]
    public async Task ARecoveredUiaPairDoesNotRepeatTheSameStartAction()
    {
        var client = new Window(9, 10, 11, P.ClientPath);
        int clicks = 0, second = 0, frame = 0;
        Observation Next() => ++frame switch
        {
            1 or 2 => new(Step.Start, () => clicks++, LauncherOwner: Owner),
            3 or 4 => new(Step.Start, () => second++, LauncherOwner: Owner),
            _ => new(Step.Ready, Client: client)
        };
        Assert.Equal(client, await WaitForClientAsync(Next, _ => Task.CompletedTask, _ => { }, default));
        Assert.Equal((1, 0, 6), (clicks, second, frame));
    }
}
