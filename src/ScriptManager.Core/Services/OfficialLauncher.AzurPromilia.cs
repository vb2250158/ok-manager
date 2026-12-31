using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    private static Rect? ReadApBounds(AutomationElement action)
    {
        try { return action.Current.BoundingRectangle; }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException)
        {
            return null; // Optional geometry must not prevent a supported UIA action.
        }
    }

    // The UIA provider can stall inside Invoke. The timeout owner must not enter UIA
    // again to decide what happened. Keep only observations, never launcher text.
    internal sealed class ApProgress
    {
        internal enum Phase { Looking, Calling, Returned, Running, Window, Missing, Exited }
        internal Phase Stage => _stage;
        private volatile Phase _stage;
        private volatile bool _covered;
        private Window? _process;
        private bool _updating;

        internal bool ObserveOnly => _stage != Phase.Looking;

        internal string Timeout(string fallback, AppLanguage language)
        {
            var stage = _stage;
            if (stage == Phase.Looking) return fallback;
            return string.Format(Loc.Get("AP_TimeoutFmt", language), Loc.Get($"AP_{stage}", language),
                _covered ? Loc.Get("AP_Covered", language) : "");
        }

        internal void Invoke(Action action, bool covered, CancellationToken token, long? deadline)
        {
            CheckLaunchDeadline(token, deadline, Environment.TickCount64);
            _covered = covered;
            _stage = Phase.Calling;
            action();
            // Do not replace an outstanding request with a late acknowledgement.
            CheckLaunchDeadline(token, deadline, Environment.TickCount64);
            _stage = Phase.Returned;
        }

        internal Observation Track(Window? window, bool running, Window? process, Func<Window, bool> exited)
        {
            if (window != null || running)
            {
                _process = window ?? process;
                _stage = window != null ? Phase.Window : Phase.Running;
            }
            else if (_stage is Phase.Window or Phase.Running or Phase.Missing)
            {
                _stage = Phase.Missing;
                try
                {
                    if (_process != null && exited(_process)) _stage = Phase.Exited;
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
            }
            return new(window != null ? Step.Ready : Step.Wait, Client: window) { ClientRunning = running };
        }

        internal Observation Poll(OfficialLauncherProfile profile)
        {
            Window? process = null;
            var window = FindWindow(profile.ClientPath, profile.ClientTitle, out var running, p => process = p);
            return Track(window, running, process, OriginalProcessExited);
        }

        internal Observation Observe(Func<Observation> inspect, Func<Observation> poll, CancellationToken token,
            long? deadline)
        {
            // A launcher may refresh, disappear or hang after a successful request.
            // Once the client was seen, even a short-lived one, only watch the client.
            if (ObserveOnly) return poll();
            var current = inspect();
            if (current.Client != null || current.ClientRunning)
                return Track(current.Client, current.ClientRunning, null, OriginalProcessExited);
            if (_updating && current.Step is Step.Launch or Step.Restore or Step.Select or Step.Update)
                return new(Step.Wait, Reason: "等待官方更新完成");
            if (current is { Step: Step.Update, Invoke: { } update })
                return current with { Invoke = () =>
                {
                    CheckLaunchDeadline(token, deadline, Environment.TickCount64);
                    _updating = true;
                    update();
                } };
            if (current is not { Step: Step.Start, LauncherOwner: { } host, Invoke: { } invoke }) return current;

            // A client arriving during a slow UIA walk wins over a stale start button.
            var late = poll();
            if (late.Client != null || late.ClientRunning) return late;
            return current with { Invoke = () => Invoke(invoke, Covered(host, current.ApBounds, OwnerAt), token, deadline) };
        }

        internal static bool Covered(Window host, Rect? bounds, Func<int, int, nint> ownerAt)
        {
            if (bounds is not { IsEmpty: false, Width: > 0, Height: > 0 } rect) return false;
            var owner = ownerAt((int)(rect.X + rect.Width / 2), (int)(rect.Y + rect.Height / 2));
            return owner != 0 && owner != host.Handle;
        }

        private static nint OwnerAt(int x, int y)
        {
            using var pixels = new PhysicalPixels();
            return pixels.Ready ? GetAncestor(WindowFromPoint(new(x, y)), 2 /* GA_ROOT */) : 0;
        }
    }
}
