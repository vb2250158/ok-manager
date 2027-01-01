using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Automation;
using ScriptManager.Core.Localization;

namespace ScriptManager.Core.Services;

// Local calibration for the measured CN Zenless Zone Zero launcher. Never store frames or account text.
public sealed record HoyoVisual(int Dpi, string WindowClass, string RootSha256,
    string SelectionSha256, string StartMaskSha256, string Dx12MaskSha256);

public static partial class OfficialLauncher
{
    // These rectangles constrain recognition at the verified physical size. Only the
    // current OCR result supplies the click target. The DX12 row is never an input.
    internal static readonly Rectangle HoyoSelection = new(12, 692, 84, 84);
    internal static readonly Rectangle HoyoSearch = new(1536, 918, 152, 60);
    internal static readonly Rectangle HoyoDx12 = new(1464, 1008, 30, 30);

    internal static bool IsHoyoVisual(OfficialLauncherProfile profile, HoyoVisual page) =>
        profile.MatchHoyoButtonPair && profile.SelectedGame == "绝区零" && profile.StartButton == "开始游戏" &&
        profile.Arguments is ["--game=nap_cn"] && profile.UiLauncherPath is { } path &&
        Path.GetFileName(path).Equals("HYP.exe", StringComparison.OrdinalIgnoreCase) &&
        IsDigest(profile.UiLauncherSha256) && IsDigest(page.RootSha256) && IsDigest(page.SelectionSha256) &&
        IsDigest(page.StartMaskSha256) && IsDigest(page.Dx12MaskSha256) && page.Dpi is >= 96 and <= 384 &&
        page.WindowClass is { Length: > 0 and < 79 } && !string.IsNullOrWhiteSpace(page.WindowClass);

    // A second installation or version may have a different path. Chromium renderer
    // processes do not own a main window, but a hidden host must still block a cold launch.
    private static bool HasOtherHoyoHost(int? owner)
    {
        using var self = Process.GetCurrentProcess();
        bool conflict = false;
        foreach (var process in Process.GetProcessesByName("HYP"))
        {
            using (process)
            {
                try
                {
                    if (process.SessionId == self.SessionId && process.Id != owner &&
                        (owner == null || process.MainWindowHandle != 0)) conflict = true;
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { conflict = true; }
            }
        }
        return conflict;
    }

    internal static void CheckHoyoOpen(OfficialLauncherProfile profile, HoyoVisual page,
        Func<string, bool> running, Func<bool> busy, CancellationToken token, long? deadline)
    {
        CheckLaunchDeadline(token, deadline, Environment.TickCount64);
        if (!MatchesLauncherDigest(profile.LauncherPath, page.RootSha256) ||
            !MatchesLauncherDigest(profile.UiLauncherPath!, profile.UiLauncherSha256))
            throw new InvalidOperationException(Loc.Get("HY_Version"));
        if (running(profile.ClientPath) || running(profile.LauncherPath) || busy())
            throw new InvalidOperationException(Loc.Get("HY_Changed"));
        CheckLaunchDeadline(token, deadline, Environment.TickCount64);
    }

    // Reusing a launcher must never select another game on the user's behalf.
    internal static Observation PreserveHoyoSelection(OfficialLauncherProfile profile, Window host, Observation state) =>
        state.Step == Step.Select || !IsHoyoPage(profile, host)
            ? new(Step.Wait, Reason: Loc.Get("HY_Selected")) : state;

    internal static bool IsHoyoShellNode(int host, int pid, int kind, string name, bool password, bool invoke) =>
        host == pid && !password && !invoke && name is "" or "米哈游启动器" or "HYP" &&
        (kind == ControlType.Pane.Id || kind == ControlType.Group.Id || kind == ControlType.Custom.Id);

    internal static bool HoyoSingleWindow(nint expected, IEnumerable<nint> visible) =>
        expected != 0 && visible.Take(2).SequenceEqual([expected]);

    private static bool StillHoyoShell(OfficialLauncherProfile profile, Window host)
    {
        try
        {
            var windows = AutomationElement.RootElement.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ProcessIdProperty, host.Pid));
            return HoyoSingleWindow(host.Handle, windows.Cast<AutomationElement>()
                .Where(w => !w.Current.IsOffscreen).Select(w => (nint)w.Current.NativeWindowHandle)) &&
                InspectControls(profile, host).BlankHoyoShell;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException) { return false; }
    }

    internal static string? HoyoFrameIssue(HoyoVisual page, byte[] bgr)
    {
        if (bgr.Length != 1920 * 1080 * 3) return Loc.Get("HY_Size");
        static bool Same(byte[] data, string expected) =>
            Convert.ToHexString(SHA256.HashData(data)).Equals(expected, StringComparison.OrdinalIgnoreCase);
        var icon = HoyoSelection;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int bright = 0, shadow = 0;
        for (int y = icon.Top; y < icon.Bottom; y++)
        {
            int offset = (y * 1920 + icon.X) * 3;
            hash.AppendData(bgr, offset, icon.Width * 3);
            for (int i = offset; i < offset + icon.Width * 3; i += 3)
            {
                int sum = bgr[i] + bgr[i + 1] + bgr[i + 2];
                if (sum >= 3 * 195) bright++;
                if (sum < 3 * 55) shadow++;
            }
        }
        // Reject blank and loading placeholders even if accidentally calibrated.
        if (bright < 120 || shadow < 600 ||
            !Convert.ToHexString(hash.GetHashAndReset()).Equals(page.SelectionSha256, StringComparison.OrdinalIgnoreCase))
            return Loc.Get("HY_Selected");

        // A locally verified empty checkbox must remain empty. Account for the
        // translucent background with a binary mask instead of retaining any pixels.
        var box = HoyoDx12;
        var mask = new byte[box.Width * box.Height];
        int index = 0, border = 0;
        for (int y = box.Top; y < box.Bottom; y++)
        for (int x = box.Left; x < box.Right; x++)
        {
            int at = (y * 1920 + x) * 3;
            var on = bgr[at] >= 108 || bgr[at + 1] >= 108 || bgr[at + 2] >= 108;
            // The binary mask alone cannot distinguish dark occlusions from an
            // empty grey interior. Reject both dark and bright marks in the centre.
            if (x - box.Left is >= 9 and < 21 && y - box.Top is >= 9 and < 21 &&
                (on || bgr[at] < 55 || bgr[at + 1] < 55 || bgr[at + 2] < 55))
                return Loc.Get("HY_Dx12");
            if (on) border++;
            mask[index++] = on ? (byte)1 : (byte)0;
        }
        if (border is < 55 or > 390 || !Same(mask, page.Dx12MaskSha256)) return Loc.Get("HY_Dx12");

        var search = HoyoSearch;
        var ink = new byte[search.Width * search.Height];
        int dark = 0, yellow = 0;
        index = 0;
        for (int y = search.Top; y < search.Bottom; y++)
        for (int x = search.Left; x < search.Right; x++)
        {
            int at = (y * 1920 + x) * 3;
            // White overlays on yellow padding do not change the glyph mask.
            if (bgr[at] >= 165 || Math.Abs(bgr[at + 1] - bgr[at + 2]) > 65) return Loc.Get("HY_Start");
            if (bgr[at + 1] >= 180 && bgr[at + 2] >= 215) yellow++;
            if (bgr[at] < 115 && bgr[at + 1] < 115 && bgr[at + 2] < 115) { ink[index] = 1; dark++; }
            index++;
        }
        return dark >= 320 && yellow * 4 >= ink.Length * 3 && Same(ink, page.StartMaskSha256)
            ? null : Loc.Get("HY_Start");
    }

    internal sealed class HoyoFrameCheck(HoyoVisual page, Func<byte[], CancellationToken, Rectangle?> read)
    {
        internal Rectangle? Target { get; private set; }
        internal string? Verify(byte[] pixels, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (HoyoFrameIssue(page, pixels) is { } issue) return issue;
            Rectangle? found;
            try { found = read(pixels, token); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return Loc.Get("WG_Ocr"); }
            token.ThrowIfCancellationRequested();
            if (found is not { } hit || hit.Width < 65 || hit.Height < 14 || !HoyoSearch.Contains(hit) ||
                (Target != null && Target != hit)) return Loc.Get("HY_Start");
            Target = hit;
            return null;
        }
    }

    private static Observation InspectHoyoVisual(OfficialLauncherProfile profile, Window host, HoyoVisual page,
        CancellationToken token, long? deadline)
    {
        if (!IsHoyoPage(profile, host) || !IsHoyoVisual(profile, page) || !StillHoyoShell(profile, host))
            return new(Step.Wait, Reason: Loc.Get("HY_Selected"));
        Func<byte[], CancellationToken, Rectangle?>? ocr = null;
        var frame = new HoyoFrameCheck(page, (pixels, ct) => (ocr ??= LoadHoyoOcr())(pixels, ct));
        var state = InspectVisualPage(profile, host, new("HY", page.WindowClass, page.RootSha256, 1920, 1080,
            page.Dpi, HoyoSearch, host, pixels => frame.Verify(pixels, token),
            OwnerValid: () => !HasOtherHoyoHost(host.Pid),
            ControlIssue: (_, visible, unchanged) =>
                visible() && StillHoyoShell(profile, host) && unchanged() ? null : Loc.Get("HY_Changed"),
            Deadline: deadline, DetectedTarget: () => frame.Target), token);
        return RecheckHoyoTarget(host, state, frame.Target);
    }

    // The visual path has no UIA runtime ID. Two polls must agree on both
    // the owner and the OCR label before the ordinary fresh hover checks.
    internal static Observation RecheckHoyoTarget(Window host, Observation state, Rectangle? target)
    {
        // Acquiring foreground is not a request to select another game.
        if (state.Step == Step.Select) return state with { Step = Step.Focus };
        if (state.Step != Step.Start) return state;
        if (state.LauncherOwner != host || target is not { } hit || hit.Width < 65 ||
            hit.Height < 14 || !HoyoSearch.Contains(hit)) return new(Step.Wait, Reason: Loc.Get("HY_Start"));
        return state with { Control = new(host, Step.Start, null, new(hit.X, hit.Y, hit.Width, hit.Height)) };
    }
}
