using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using ScriptManager.Core.Localization;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    private const string EndfieldWindowClass = "Qt5158QWindowIcon";
    internal enum EndfieldEntry { Cold, Tray, Hung, Reopen, Watch }

    // One attempt only. An unresponsive launcher can be updating. Never send a close,
    // replay the start button or extend the queue's original deadline.
    internal sealed class EndfieldRecovery(Action<string>? report)
    {
        private Window? _stalled;
        private int _samples;
        private bool _reported;
        internal EndfieldEntry Entry { get; private set; }

        internal void ClientSeen()
        {
            Entry = EndfieldEntry.Watch;
            _samples = 0;
        }

        internal void RootOpened()
        {
            var reopened = Entry == EndfieldEntry.Reopen;
            Entry = EndfieldEntry.Watch;
            if (reopened) report?.Invoke(Loc.Get("EF_Reopened"));
        }

        internal void ClientReady()
        {
            if (_reported) report?.Invoke(Loc.Get("EF_Recovered"));
        }

        internal Observation? Inspect(Window? window, bool running, bool hung, bool bound,
            Func<Window, bool> exited)
        {
            if (window != null)
            {
                // A healthy page may contain an update or a dialog. Keep using the
                // normal visual checks, but do not infer permission to restart it.
                if (!hung)
                {
                    Entry = EndfieldEntry.Watch;
                    _samples = 0;
                    return null;
                }
                if (Entry != EndfieldEntry.Watch)
                    Entry = bound && (_stalled == null || _stalled == window)
                        ? EndfieldEntry.Hung : EndfieldEntry.Watch;
                if (_stalled != window) _samples = 0;
                _stalled = window;
                if (++_samples >= 3 && !_reported)
                {
                    _reported = true;
                    report?.Invoke(Loc.Get("EF_Hung"));
                }
                return new(Step.Wait, Reason: Loc.Get("EF_Hung"));
            }

            // Preserve the original official shortcut for a launcher already in the tray.
            // Once it changes or a window has been seen, hiding is not proof of exit.
            if (Entry == EndfieldEntry.Cold)
            {
                if (running) Entry = EndfieldEntry.Tray;
                return null;
            }
            if (Entry == EndfieldEntry.Tray)
            {
                if (running) return null;
                Entry = EndfieldEntry.Watch;
            }
            _samples = 0;
            if (Entry is EndfieldEntry.Hung or EndfieldEntry.Reopen)
            {
                var gone = !running && _reported && _stalled != null && exited(_stalled);
                if (gone && Entry == EndfieldEntry.Reopen) return null;
                Entry = gone ? EndfieldEntry.Reopen : EndfieldEntry.Hung;
            }
            return new(Step.Wait, Reason: Loc.Get("EF_Window"));
        }
    }

    private static bool IsEndfieldOwner(OfficialLauncherProfile profile, Window host)
    {
        var name = new StringBuilder(80);
        return host.Image.Equals(Path.GetFullPath(profile.UiLauncherPath!), StringComparison.OrdinalIgnoreCase) &&
            GetClassName(host.Handle, name, name.Capacity) > 0 && name.ToString() == EndfieldWindowClass &&
            IsOriginalOwner(host) && IsWindowEnabled(host.Handle) && GetLastActivePopup(host.Handle) == host.Handle;
    }

    private static bool EndfieldExited(Window host)
    {
        try { return OriginalProcessExited(host); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { return false; }
    }

    // The root may be unchanged while a newly installed version owns a different Games.exe.
    internal static bool EndfieldConflict(string path, string launcher, string? image, bool allowTrayHost)
    {
        if (string.IsNullOrWhiteSpace(image)) return true;
        if (Path.GetFullPath(path).Equals(image, StringComparison.OrdinalIgnoreCase)) return !allowTrayHost;
        var root = Path.GetDirectoryName(Path.GetFullPath(launcher))! + Path.DirectorySeparatorChar;
        return Path.GetFileName(path).Equals("Games.exe", StringComparison.OrdinalIgnoreCase) &&
            image.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private static bool EndfieldRunning(string path, string launcher) =>
        EndfieldRunning(path, launcher, allowTrayHost: false);

    private static bool EndfieldRunning(string path, string launcher, bool allowTrayHost)
    {
        using var self = Process.GetCurrentProcess();
        var active = false;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path)))
        {
            using (process)
            {
                try
                {
                    if (process.SessionId != self.SessionId) continue;
                    var image = GameGpuPreferenceService.QueryImagePath(process.Id);
                    active |= EndfieldConflict(path, launcher, image, allowTrayHost);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { active = true; }
            }
        }
        return active;
    }

    private static bool StillInTray(OfficialLauncherProfile profile)
    {
        var root = FindWindow(profile.LauncherPath, null, out var rootRunning);
        var host = FindWindow(profile.UiLauncherPath!, null, out var hostRunning);
        return root == null && host == null && (rootRunning || hostRunning) &&
            !EndfieldRunning(profile.UiLauncherPath!, profile.LauncherPath, allowTrayHost: true);
    }

    internal static bool CanOpenEndfield(OfficialLauncherProfile profile, EndfieldPage page, EndfieldEntry entry,
        Func<string, string, bool> running, CancellationToken token, long? deadline,
        Func<OfficialLauncherProfile, bool>? tray = null)
    {
        CheckLaunchDeadline(token, deadline, Environment.TickCount64);
        if (entry is EndfieldEntry.Hung or EndfieldEntry.Watch) return false;
        var root = profile.LauncherPath;
        if (!MatchesLauncherDigest(root, page.RootSha256) ||
            (entry == EndfieldEntry.Reopen && !MatchesLauncherDigest(profile.UiLauncherPath!, profile.UiLauncherSha256)))
            throw new InvalidOperationException(Loc.Get("EF_Version"));
        if (entry == EndfieldEntry.Tray ? tray?.Invoke(profile) != true :
            running(root, root) || running(profile.UiLauncherPath!, root))
            return false;
        if (running(profile.ClientPath, root)) return false;
        CheckLaunchDeadline(token, deadline, Environment.TickCount64);
        return true;
    }
}
