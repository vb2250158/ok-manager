using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using ScriptManager.Core.Localization;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    // Local to a single authorized AP attempt. No retry based on old logs or process age.
    internal sealed class ApRecovery(long entered, long deadline, Func<long> clock,
        Func<Window, Rect, bool> stable, Func<Window, Rect, bool> reopen, Func<Window, Rect, bool> newRoot,
        Action<string>? report, Func<Window, Rect, bool> arm)
    {
        private Window? _old;
        private Rect _button;
        private long _returned, _last;
        private int _checks;
        private bool _disabled, _opened;

        internal static bool Enabled(string id, OfficialLauncherProfile profile, bool mainDesktop) =>
            mainDesktop && id == "ok-ap" && profile.RecoverStaleApLauncher &&
            profile.UiLauncherPath == null && IsDigest(profile.UiLauncherSha256) &&
            profile.StartButton == "启动游戏" && Validate(id, profile) == null;

        internal static ApRecovery? Create(OfficialLauncherProfile profile, CancellationToken token,
            long deadline, Action<string>? report)
        {
            if (DesktopInputs.SoleRun() is not { } generation) return null;
            var tray = new ApTray(profile, generation, token, deadline, report);
            return new(DateTime.UtcNow.ToFileTimeUtc(), deadline, () => Environment.TickCount64,
                tray.Stable, tray.Reopen, tray.NewRoot, report, tray.Arm);
        }

        // The ordinary news list has a passive “更新” label. A real action or progress bar is different.
        internal static bool Busy(string name, ControlType kind) =>
            kind == ControlType.ProgressBar || kind == ControlType.Window ||
            name is "取消" or "重试" or "正在启动" or "启动中" or "游戏运行中" or "暂停" or "继续下载" or
                "更新游戏" or "立即更新" or "开始更新" or "预下载中" or "资源校验中" ||
            name == "更新" && kind != ControlType.ListItem && kind != ControlType.Text;

        internal Observation Observe(Observation current, ApProgress.Phase stage, Action forgetOld)
        {
            if (_disabled) return current;
            if (_opened)
            {
                // A late client or replacement launcher cannot borrow the new process's start receipt.
                if (current.Client != null || current.ClientRunning || current.Step is Step.Update or Step.Restore)
                    throw Changed();
                if (current.Step != Step.Start) return current;
                if (current.LauncherOwner is not { } host || host.Pid == _old!.Pid ||
                    current.Invoke is not { } start || !current.ApIdleGroup ||
                    current.ApBounds is not { Width: > 0, Height: > 0 } rect) throw Changed();
                return current with { Invoke = () =>
                {
                    if (!newRoot(host, rect)) throw Changed();
                    _disabled = true;
                    start();
                }};
            }

            // Even a single observation of a client, update, cold launch or restore disarms this path.
            if (_old == null)
            {
                if (stage != ApProgress.Phase.Looking || current.Step != Step.Start || !current.ApIdleGroup ||
                    current.LauncherOwner is not { } old || old.Created <= 0 || old.Created >= entered ||
                    current.ApBounds is not { Width: > 0, Height: > 0 } rect || current.Invoke is not { } start ||
                    current.Client != null || current.ClientRunning) return Keep(current);
                _old = old;
                _button = rect;
                return current with { Invoke = () =>
                {
                    // Pin the foreground, process set and input before Invoke can stall. A failed
                    // optional observation must not prevent the ordinary first request.
                    _disabled = !arm(old, rect);
                    start();
                    _returned = _last = clock();
                }};
            }
            long now = clock();
            if (stage != ApProgress.Phase.Returned || current.Step != Step.Wait ||
                current.Client != null || current.ClientRunning || now < _last || now - _last > 6_000 ||
                deadline - now < 45_000) return Keep(current);
            _last = now;
            // Monitor the client on every normal poll. Also compare the original surface and process
            // group after return and at 55, 60 and 65 seconds. No retry after an observation gap.
            if (_checks != 0 && now - _returned < 50_000 + _checks * 5_000) return current;
            try
            {
                if (!stable(_old, _button)) return Keep(current, true);
                if (++_checks < 4) return current;
                _disabled = true;
                var attempted = false;
                return current with { ReopenAp = () =>
                {
                    if (attempted) return false;
                    attempted = true;
                    if (deadline - clock() < 45_000 || !reopen(_old, _button))
                    {
                        report?.Invoke(Loc.Get("AP_Retained"));
                        return false;
                    }
                    _opened = true;
                    _disabled = false;
                    forgetOld();
                    report?.Invoke(Loc.Get("AP_Reopened"));
                    return true;
                }};
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or COMException or
                IOException or UnauthorizedAccessException or ElementNotAvailableException)
            {
                return Keep(current, true);
            }
        }

        private Observation Keep(Observation current, bool explain = false)
        {
            _disabled = true;
            if (explain) report?.Invoke(Loc.Get("AP_Retained"));
            return current;
        }

        internal static InvalidOperationException Changed() => new(Loc.Get("AP_Retained"));
    }
}
