using System.Diagnostics;
using System.Runtime.InteropServices;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    // A verified resource handoff already requires the game in front. Never
    // issue a second foreground request or change the saved launch preference.
    internal sealed class DesktopHandoff(OfficialLauncherProfile? profile)
    {
        internal OfficialLauncherProfile? Requested { get; private set; } =
            profile is { HandoffForeground: true } ? profile : null;

        internal StartupOrigin? SilverOrigin { get; set; }
        internal Window? StartedAp { get; set; }
        internal Func<nint>? ManagerWindow { get; init; }
        internal ProjectGameDay? RequestedDay { get; init; }
        internal string? KuroSnapshot { get; set; }
        internal void UseApLauncher(OfficialLauncherProfile current)
        {
            if (Requested != null) Requested = current;
        }
        internal NteRelease? StartedNte { get; set; }
        internal void ResourceReady() => Requested = null;
    }

    internal enum Handoff { AlreadyForeground, LeftAlone, Activated, NotConfirmed }
    internal sealed record DesktopSample(Window? Client, bool Usable, nint Foreground,
        Window? Source = null, uint Input = 0, uint IdleMs = 0);

    // The minimized manager can still be foreground. Do not authorize its dialogs by PID alone.
    internal static Window? HandoffSource(nint foreground, int pid, nint manager, Func<Window?> launcher)
    {
        if (foreground == 0 || pid <= 0) return null;
        if (pid == Environment.ProcessId)
        {
            if (foreground != manager) return null;
            using var process = Process.GetCurrentProcess();
            return new(pid, manager, process.StartTime.ToFileTimeUtc(), Environment.ProcessPath ?? "");
        }
        if (foreground == manager) return null;
        var host = launcher();
        return host?.Handle == foreground && host.Pid == pid ? host : null;
    }

    // A null foreground is not permission to activate anything. Limit the passive
    // recheck to a new AP client whose launch chain was verified in this run.
    internal static bool CanObserveAp(string id, OfficialLauncherProfile profile, bool mainDesktop,
        bool startedHere, StartupOrigin? origin, Window client) =>
        mainDesktop && startedHere && id == "ok-ap" && profile.HandoffForeground && origin != null &&
        IsNewClient(id, origin, client) &&
        origin.Host.Image.Equals(Path.GetFullPath(profile.LauncherPath), StringComparison.OrdinalIgnoreCase) &&
        client.Image.Equals(Path.GetFullPath(profile.ClientPath), StringComparison.OrdinalIgnoreCase);

    // Only the main desktop runner opts in. A valid client can still use background capture
    // when Windows declines activation or another application owns the foreground.
    internal static Task<Handoff> HandoffAsync(OfficialLauncherProfile profile, CaptureWindowIdentity expected,
        Func<nint> manager, CancellationToken token, Window? startedAp = null, ProjectGameDay? requestedDay = null)
    {
        static bool NoPopup(nint hwnd) => IsWindowVisible(hwnd) && IsWindowEnabled(hwnd) &&
            GetLastActivePopup(hwnd) == hwnd && GetAncestor(hwnd, 3 /* GA_ROOTOWNER */) == hwnd;

        Window? Launcher()
        {
            // A shared launcher can display a different game. Its executable alone is insufficient.
            if (profile.SelectedGame != null) return null;
            try { return FindWindow(profile.UiLauncherPath ?? profile.LauncherPath, null, out _); }
            catch (InvalidOperationException) { return null; } // Ambiguous launcher, not an ambiguous client.
        }

        DesktopSample Observe()
        {
            var client = FindBoundClient(profile, out _);
            var foreground = GetForegroundWindow();
            if (client == null) return new(null, false, foreground);
            var usable = NoPopup(client.Handle) && !IsIconic(client.Handle);
            if (!usable || client.Handle == foreground || !NoPopup(foreground) ||
                GetWindowThreadProcessId(foreground, out var pid) == 0 ||
                HandoffSource(foreground, (int)pid, manager(), Launcher) is not { } source)
                return new(client, usable, foreground);

            if (!IsOriginalOwner(client)) return new(null, false, foreground);
            var input = new InputInfo { Size = (uint)Marshal.SizeOf<InputInfo>() };
            // Do not transfer a held mouse button or modifier to the client.
            if (!IsOriginalOwner(source) || !NoPopup(client.Handle) || IsIconic(client.Handle) ||
                !NoPopup(foreground) || GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0 ||
                GetAsyncKeyState(4) < 0 || GetAsyncKeyState(5) < 0 || GetAsyncKeyState(6) < 0 ||
                GetAsyncKeyState(16) < 0 || GetAsyncKeyState(17) < 0 || GetAsyncKeyState(18) < 0 ||
                GetAsyncKeyState(91) < 0 || GetAsyncKeyState(92) < 0 ||
                !GetLastInputInfo(ref input) || foreground != GetForegroundWindow()) return new(client, usable, foreground);
            return new(client, usable, foreground, source, input.Tick, IdleMilliseconds((uint)Environment.TickCount, input.Tick));
        }

        return HandoffAsync(expected, Observe, hwnd =>
        {
            requestedDay?.Check();
            SetForegroundWindow(hwnd);
        }, Task.Delay, token, startedAp);
    }

    // Unsigned ticks wrap every 49.7 days. A reading slightly ahead of our clock is not a long idle.
    internal static uint IdleMilliseconds(uint now, uint input)
    {
        var elapsed = unchecked(now - input);
        return elapsed <= int.MaxValue ? elapsed : 0;
    }

    internal static async Task<Handoff> HandoffAsync(CaptureWindowIdentity expected,
        Func<DesktopSample> observe, Action<nint> activate, Func<int, CancellationToken, Task> delay,
        CancellationToken token, Window? startedAp = null)
    {
        DesktopSample Check()
        {
            token.ThrowIfCancellationRequested();
            var sample = observe();
            token.ThrowIfCancellationRequested();
            if (sample.Client is not { } client || startedAp != null && startedAp != client ||
                !expected.Matches(client.Pid, client.Handle, client.Created, client.Image))
                throw new InvalidOperationException(Localization.Loc.Get("Handoff_ClientChanged"));
            return sample;
        }

        async Task<Handoff> ObserveZeroAsync()
        {
            // Never re-enter the activation path after an unknown foreground, even
            // if our launcher becomes visible again. Require two actual readings.
            bool seen = false;
            for (int i = 0; i < 4; i++)
            {
                await delay(150, token).ConfigureAwait(false);
                var sample = Check();
                if (!sample.Usable || (sample.Foreground != 0 && sample.Foreground != expected.Handle))
                    return Handoff.LeftAlone;
                if (sample.Foreground == expected.Handle && seen) return Handoff.AlreadyForeground;
                seen = sample.Foreground == expected.Handle;
            }
            return Handoff.NotConfirmed;
        }

        var first = Check();
        if (!first.Usable) return Handoff.LeftAlone;
        if (startedAp != null && first.Foreground == 0) return await ObserveZeroAsync().ConfigureAwait(false);
        if (first.Foreground == expected.Handle) return Handoff.AlreadyForeground;
        if (first.Source == null || first.Source.Handle != first.Foreground) return Handoff.LeftAlone;

        // A manual start can be the last input. Allow it to settle once without ever resetting the timer.
        // Timer resolution can put an exact-delay recheck a few milliseconds early.
        // Allow two system ticks of slack but never relax the observed idle threshold.
        const int idle = 4200;
        int wait = first.IdleMs >= idle ? 100 : Math.Max(100, idle - (int)first.IdleMs + 32);
        await delay(wait, token).ConfigureAwait(false);
        var current = Check();
        if (!current.Usable) return Handoff.LeftAlone;
        if (startedAp != null && current.Foreground == 0) return await ObserveZeroAsync().ConfigureAwait(false);
        if (current.Foreground == expected.Handle) return Handoff.AlreadyForeground;
        if (current.Source != first.Source || current.Foreground != first.Foreground ||
            current.Input != first.Input || current.IdleMs < idle) return Handoff.LeftAlone;

        token.ThrowIfCancellationRequested();
        CheckGameDay();
        activate(expected.Handle);
        await delay(150, token).ConfigureAwait(false);
        var after = Check();
        if (startedAp != null && after.Usable && after.Foreground == 0) return await ObserveZeroAsync().ConfigureAwait(false);
        return after.Usable && after.Foreground == expected.Handle ? Handoff.Activated : Handoff.NotConfirmed;
    }
}
