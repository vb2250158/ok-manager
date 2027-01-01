using System.Diagnostics;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    // The shortcut provided with the game opens its own WeGame page, without arguments.
    // The web helper owns that page, but is never a launch target.
    private static bool IsWeGameBrowser(OfficialLauncherProfile profile) =>
        profile.UiLauncherPath is { } host && Path.IsPathFullyQualified(host) &&
        string.Equals(Path.GetFullPath(host), Path.Combine(Path.GetDirectoryName(
            Path.GetFullPath(profile.LauncherPath))!, "QBBlinkTrial", "browser.exe"), StringComparison.OrdinalIgnoreCase);

    internal static ProcessStartInfo WeGameEntry(OfficialLauncherProfile profile)
    {
        if (profile.WeGameEntrySha256 == null || Validate("custom-ok-nikke-cn", profile) != null)
            throw new InvalidOperationException("需要国服专属 WeGame 入口。");

        var game = Path.GetDirectoryName(Path.GetFullPath(profile.ClientPath))!;
        var folder = Path.Combine(game, "WeGameLauncher");
        var file = Path.Combine(folder, "launcher.exe");
        if (!File.Exists(profile.LauncherPath) || !File.Exists(profile.ClientPath) || !File.Exists(file) ||
            new[] { game, folder, file }.Any(p => File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint)) ||
            !MatchesLauncherDigest(file, profile.WeGameEntrySha256) ||
            (profile.WeGameVisual != null && !MatchesLauncherDigest(profile.LauncherPath, profile.WeGameVisual.RootSha256)) ||
            !File.Exists(profile.UiLauncherPath) || !MatchesLauncherDigest(profile.UiLauncherPath, profile.UiLauncherSha256))
            throw new InvalidOperationException("WeGame 游戏专属入口缺失或已变更，请核对官方安装包。");
        return new ProcessStartInfo(file) { WorkingDirectory = folder, UseShellExecute = false };
    }

    internal static bool IsWeGameOwner(OfficialLauncherProfile profile, Window host, string? parentImage,
        long parentCreated, bool sameSession) =>
        sameSession && parentCreated > 0 && parentCreated <= host.Created &&
        string.Equals(parentImage, Path.GetFullPath(profile.LauncherPath), StringComparison.OrdinalIgnoreCase) &&
        string.Equals(host.Image, Path.GetFullPath(profile.UiLauncherPath!), StringComparison.OrdinalIgnoreCase);

    // The browser displays the page. Its parent, not the browser, starts the game.
    private static Window? WeGameOwner(OfficialLauncherProfile profile, Window host)
    {
        if (!ProcessAncestry.SnapshotParentIds().TryGetValue(host.Pid, out var pid) || pid <= 0) return null;
        try
        {
            using var parent = Process.GetProcessById(pid);
            using var self = Process.GetCurrentProcess();
            var created = parent.StartTime.ToFileTimeUtc();
            return IsWeGameOwner(profile, host, GameGpuPreferenceService.QueryImagePath(pid),
                created, parent.SessionId == self.SessionId)
                ? new(pid, 0, created, Path.GetFullPath(profile.LauncherPath)) : null;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static Observation InspectWeGame(OfficialLauncherProfile profile, CancellationToken token, long? deadline,
        WeGameShortcut? shortcut)
    {
        var stamp = profile.WeGameVisual == null ? (uint?)null : InputTick();
        bool IsIdle() => stamp == null || (DesktopIdleForClick((uint)Environment.TickCount, stamp.Value) &&
            VisualKeysReleased(GetAsyncKeyState, true) && InputTick() == stamp.Value);
        if (!IsIdle()) return new(Step.Wait, Reason: Localization.Loc.Get("WG_Idle"));
        var browser = FindWindow(profile.UiLauncherPath!, null, out _);
        bool ClientPresent()
        {
            FindWindow(profile.ClientPath, profile.ClientTitle, out var running);
            if (running) shortcut?.ClientAppeared();
            return running;
        }
        bool Owned(OfficialLauncherProfile binding, Window host)
        {
            var owner = WeGameOwner(binding, host);
            return owner != null && (shortcut == null || shortcut.Observe(owner) != null);
        }
        return WeGamePage(profile, browser, Owned, ClientPresent, token, start =>
        {
            if (!IsIdle()) throw new InvalidOperationException(Localization.Loc.Get("WG_Changed"));
            CheckLaunchDeadline(token, deadline, Environment.TickCount64);
            using var process = Process.Start(start) ??
                throw new InvalidOperationException("WeGame 游戏专属入口未启动。");
        });
    }

    internal static Observation WeGamePage(OfficialLauncherProfile profile, Window? browser,
        Func<OfficialLauncherProfile, Window, bool> ownsWindow, Func<bool> clientPresent,
        CancellationToken token, Action<ProcessStartInfo> launch)
    {
        if (browser != null && !ownsWindow(profile, browser))
            return new(Step.Wait, Reason: "等待 WeGame 官方页面宿主");
        // A browser digest can take time. Recheck the cancellation and any client
        // started by WeGame during that interval before invoking the shortcut once.
        void OpenPage()
        {
            var start = WeGameEntry(profile);
            token.ThrowIfCancellationRequested();
            if (clientPresent()) return;
            token.ThrowIfCancellationRequested();
            CheckGameDay();
            launch(start);
        }
        return new(Step.Launch, OpenPage,
            Reason: browser == null ? "等待 WeGame 游戏专页" : "等待 WeGame 官方专页启动国服客户端");
    }
}
