using System.Drawing;
using System.Windows.Automation;
using ScriptManager.Core.Localization;
using Rect = System.Windows.Rect;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    internal sealed record NteControl(int Pid, int Hwnd, string Id, int Type, Rect Bounds,
        bool Enabled, bool Hidden, string Name);
    internal sealed record NtePair(NteControl Button, NteControl Text)
    {
        // Center an inner hit area on the actual parent. The label can be asymmetric.
        internal SilverButton Target(OfficialLauncherProfile profile, Window host)
        {
            var box = Button.Bounds;
            int x = (int)Math.Round(box.Left + box.Width / 2);
            int y = (int)Math.Round(box.Top + box.Height / 2);
            var label = Text.Bounds;
            int dx = (int)Math.Min(x - label.Left, label.Right - x);
            int dy = (int)Math.Min(y - label.Top, label.Bottom - y);
            return new(profile, host, x - dx, y - dy, dx * 2, dy * 2);
        }
    }

    internal static bool RequiresNtePair(OfficialLauncherProfile profile) =>
        profile.UiLauncherSha256 != null && profile.StartButton == "开始游戏" && profile.UiLauncherPath is { } ui &&
        Path.GetFileName(ui).Equals("NTEGame.exe", StringComparison.OrdinalIgnoreCase) &&
        Validate("ok-nte", profile) == null;

    internal static bool IsNteHost(OfficialLauncherProfile profile, Window host) =>
        Path.GetFullPath(profile.UiLauncherPath!).Equals(host.Image, StringComparison.OrdinalIgnoreCase);

    internal static bool IsNteUpdateLabel(OfficialLauncherProfile profile, string name) =>
        name == "开始更新" && profile.UpdateButton is "更新" or "开始更新";

    internal static bool NteConflict(int type, string name, bool interactive) =>
        type == ControlType.Button.Id ? name != "" :
        type != ControlType.Text.Id || interactive || (name != "更新公告" && System.Text.RegularExpressions.Regex.IsMatch(name,
            @"更新|维护|下载|安装|修复|登录|验证|协议|同意|授权|购买|支付|确认|确定|取消|开始|启动|进入游戏|等待|暂停|进度|重试|校验|解压|人机"));

    internal static NtePair? MatchNtePair(Window host, NteControl button, NteControl text,
        bool rawParent, bool controlParent, bool sameRoot)
    {
        bool Visible(NteControl c) => c.Enabled && !c.Hidden && c.Id.Length > 0 &&
            c.Pid == host.Pid && (c.Hwnd == 0 || c.Hwnd == host.Handle) && c.Name == button.Name &&
            c.Bounds.Width > 10 && c.Bounds.Height > 10 &&
            c.Bounds.Left >= int.MinValue && c.Bounds.Right <= int.MaxValue &&
            c.Bounds.Top >= int.MinValue && c.Bounds.Bottom <= int.MaxValue;
        if (button.Name is not ("开始游戏" or "开始更新") ||
            !rawParent || !controlParent || !sameRoot || !Visible(button) || !Visible(text) ||
            button.Id == text.Id || button.Type != ControlType.Button.Id || text.Type != ControlType.Text.Id ||
            !button.Bounds.Contains(text.Bounds)) return null;
        var x = Math.Round(button.Bounds.Left + button.Bounds.Width / 2);
        var y = Math.Round(button.Bounds.Top + button.Bounds.Height / 2);
        return text.Bounds.Contains(new Rect(x - 6, y - 6, 12, 12)) ? new(button, text) : null;
    }

    private static NteControl ReadNteControl(AutomationElement element)
    {
        var c = element.Current;
        return new(c.ProcessId, c.NativeWindowHandle, string.Join('.', element.GetRuntimeId()),
            c.ControlType.Id, c.BoundingRectangle, c.IsEnabled, c.IsOffscreen, c.Name.Trim());
    }

    internal static bool IsNteUpdateHit(NtePair pair, NteControl? hit) =>
        pair.Button.Name == "开始更新" && (hit == pair.Button || hit == pair.Text);

    private static NtePair? ReadNtePair(AutomationElement root, Window host, AutomationElement button,
        AutomationElement text)
    {
        if (button.Current.ControlType == ControlType.Text) (button, text) = (text, button);
        static bool Parent(TreeWalker view, AutomationElement child, AutomationElement expected) =>
            view.GetParent(child) is { } actual && Automation.Compare(actual, expected);
        return MatchNtePair(host, ReadNteControl(button), ReadNteControl(text),
            Parent(TreeWalker.RawViewWalker, text, button),
            Parent(TreeWalker.ControlViewWalker, text, button),
            Parent(TreeWalker.ControlViewWalker, button, root));
    }

    internal sealed class NteProgress
    {
        internal volatile bool UpdateSent;
        internal bool CleanStart;
    }

    // The action is recorded only after the verified click returns. Selecting a pair is not a click.
    internal static string NteTimeout(OfficialLauncherProfile profile, bool started, AppLanguage language,
        bool updateSent = false)
    {
        var key = started ? "NTE_Client" : !IsDigest(profile.UiLauncherSha256) ? "NTE_Version" :
            updateSent ? "NTE_UpdateSent" : "NTE_Changed";
        return string.Format(Loc.Get("NTE_TimeoutFmt", language), Loc.Get(key, language));
    }

    // Start still requires both Invoke patterns. Updates rely on the verified pair and a
    // fresh UIA hit at its center. Neither action uses a generic Invoke as a fallback.
    internal static Observation ChooseNteAction(Window host, int candidates, int starts, int updates,
        bool conflict, Func<NtePair?> read, List<Rect>? extras = null)
    {
        var changed = Loc.Get("NTE_Changed");
        if (conflict || candidates != 2 || updates != 0 || starts is not (0 or 2) || read() is not { } pair ||
            extras?.Any(r => r.IsEmpty || r.IntersectsWith(pair.Button.Bounds)) == true)
            return new(Step.Wait, Reason: changed);
        if (starts == 2 && pair.Button.Name == "开始游戏")
            return new(Step.Start, Reason: changed, LauncherOwner: host) { Nte = pair };
        if (starts == 0 && pair.Button.Name == "开始更新")
            return new(Step.Update, Reason: "等待官方更新完成", LauncherOwner: host) { Nte = pair };
        return new(Step.Wait, Reason: changed);
    }

    private static Observation PlanNteAction(OfficialLauncherProfile profile, Window host, Observation state,
        CancellationToken token, long? deadline)
    {
        var button = state.Nte!.Target(profile, host);
        var hwnd = host.Handle;
        var changed = Loc.Get("NTE_Changed");
        if (!IsDigest(profile.UiLauncherSha256)) return new(Step.Wait, Reason: Loc.Get("NTE_Version"));
        var last = InputTick();
        bool Foreground() => GetForegroundWindow() == hwnd;
        bool Quiet() => !token.IsCancellationRequested && InputTick() == last && VisualKeysReleased(GetAsyncKeyState, true) &&
            IsWindowVisible(hwnd) && IsWindowEnabled(hwnd) && !IsIconic(hwnd) && !IsHungAppWindow(hwnd) &&
            GetLastActivePopup(hwnd) == hwnd && GetAncestor(hwnd, 3) == hwnd;
        void Check()
        {
            CheckLaunchDeadline(token, deadline, Environment.TickCount64);
            FindWindow(profile.ClientPath, profile.ClientTitle, out var running);
            if (running || FindWindow(host.Image, null, out _) != host || !Quiet())
                throw new InvalidOperationException(changed);
            CheckLaunchDeadline(token, deadline, Environment.TickCount64);
        }
        void Pin()
        {
            if (!MatchesLauncherDigest(host.Image, profile.UiLauncherSha256))
                throw new InvalidOperationException(Loc.Get("NTE_Version"));
            Check();
        }
        void Pause(int ms) { if (token.WaitHandle.WaitOne(ms)) token.ThrowIfCancellationRequested(); }
        if (!DesktopIdleForClick((uint)Environment.TickCount, last) || !Quiet())
            return new(Step.Wait, Reason: changed);
        if (!Foreground())
            return new(Step.Select, () =>
            {
                Pin();
                RecoverSilverForeground(Foreground, Check, () => SetForegroundWindow(hwnd),
                    () => ShowWindowAsync(hwnd, 6), () =>
                    {
                        if (IsOriginalOwner(host)) ShowWindowAsync(hwnd, !token.IsCancellationRequested &&
                            Environment.TickCount64 < deadline.GetValueOrDefault(long.MaxValue) &&
                            InputTick() == last && VisualKeysReleased(GetAsyncKeyState, true) && MayActivate ? 9 : 4);
                    }, () => BringWindowToTop(hwnd), Pause, token, changed);
            }, Reason: changed);

        Rectangle? original = null;
        bool Visible()
        {
            var origin = Point.Empty;
            if (!Foreground() || !Quiet() || !GetClientRect(hwnd, out var client) ||
                !ClientToScreen(hwnd, ref origin)) return false;
            var bounds = new Rectangle(origin, client.Size);
            original ??= bounds;
            return bounds == original && new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height).Contains(state.Nte.Button.Bounds) &&
                OwnsSurface(bounds, button, (x, y) => GetAncestor(WindowFromPoint(new(x, y)), 2) == hwnd) &&
                Quiet() && Foreground();
        }
        return state with { Invoke = () =>
        {
            using var scope = new PhysicalPixels();
            if (!scope.Ready) throw new InvalidOperationException(changed);
            Pin();
            var moved = false;
            long readAt = 0;
            void VerifyFresh()
            {
                CheckLaunchDeadline(token, deadline, Environment.TickCount64);
                if (Environment.TickCount64 - readAt >= 2000) throw new InvalidOperationException(changed);
            }
            bool Hit()
            {
                if (state.Step != Step.Update) return true;
                var point = new System.Windows.Point(button.Center.X, button.Center.Y);
                return AutomationElement.FromPoint(point) is { } hit && IsNteUpdateHit(state.Nte, ReadNteControl(hit));
            }
            SilverButton? Read()
            {
                // Hash before the final UIA read, so slow disk I/O cannot age the verified button.
                if (moved) Pin();
                readAt = Environment.TickCount64;
                if (!Visible() || InspectControls(profile, host).Nte != state.Nte || !Hit()) return null;
                Check();
                return Visible() ? button : null;
            }
            ClickVerifiedSilver(button, Read, Pause, (x, y) =>
            {
                if (!Visible()) throw new InvalidOperationException(changed);
                VerifyFresh();
                var before = (uint)Environment.TickCount;
                if (!SetCursorPos(x, y)) throw new InvalidOperationException(changed);
                var after = (uint)Environment.TickCount;
                var updated = InputTick();
                if (!IsMoveTick(last, updated, before, after)) throw new InvalidOperationException(changed);
                last = updated;
                moved = true;
                Pause(40); // plus the shared 180 ms hover
            }, () => GetCursorPos(out var p) ? (p.X, p.Y) : (-1, -1), () =>
            {
                Check();
                if (!Visible() || !Hit() || !GetCursorPos(out var p) || (p.X, p.Y) != button.Center || !Quiet() || !Foreground())
                    throw new InvalidOperationException(changed);
                VerifyFresh();
                mouse_event(2, 0, 0, 0, 0);
            }, () => mouse_event(4, 0, 0, 0, 0), token, changed);
        }};
    }
}
