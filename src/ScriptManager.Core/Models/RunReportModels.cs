namespace ScriptManager.Core.Models;

/// <summary>
/// How to find a project's game window for run reports. Both parts are optional; when both are set a
/// window must match both.
/// </summary>
public sealed class GameWindowSpec
{
    /// <summary>Process file name, e.g. "StarRail.exe" (case-insensitive, ".exe" optional).</summary>
    public string? Process { get; set; }

    /// <summary>Window title substrings separated by '|', e.g. "鸣潮|Wuthering Waves" (case-insensitive).</summary>
    public string? Title { get; set; }

    /// <summary>
    /// Child Session only: when the game's windowed frame (title bar + borders) does not fit the
    /// session desktop, e.g. a 1920x1080 client in a 1920x1080 session, remove the frame and move the
    /// window to the screen origin so the whole client area is visible and capturable.
    /// Null/true = on; false = never touch the game window.
    /// </summary>
    public bool? FitToScreen { get; set; }

    public bool IsEmpty => string.IsNullOrWhiteSpace(Process) && string.IsNullOrWhiteSpace(Title);

    public bool Matches(string? processFileName, string? windowTitle)
    {
        if (IsEmpty) return false;

        if (!string.IsNullOrWhiteSpace(Process))
        {
            var wanted = NormalizeProcess(Process);
            if (processFileName is null || !string.Equals(NormalizeProcess(processFileName), wanted, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        if (!string.IsNullOrWhiteSpace(Title))
        {
            var title = windowTitle ?? string.Empty;
            var any = Title.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Any(part => title.Contains(part, StringComparison.OrdinalIgnoreCase));
            if (!any) return false;
        }

        return true;
    }

    public static string NormalizeProcess(string name)
    {
        var trimmed = Path.GetFileName(name.Trim());
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? trimmed[..^4] : trimmed;
    }

    public static string? NormalizeProcessOrNull(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var normalized = NormalizeProcess(name);
        return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }
}

public static class RunFrameKinds
{
    /// <summary>The project's own window (skipped when it runs headless).</summary>
    public const string App = "app";

    /// <summary>The game window named by <see cref="ScriptManifest.GameWindow"/>.</summary>
    public const string Game = "game";

    /// <summary>A skipped capture tick. Sent through the same pipe as frames, never linked as an image.</summary>
    public const string Gap = "gap";
}

/// <summary>One screenshot taken while a project runs.</summary>
/// <param name="Sequence">Capture tick; the app and game frames of one tick share it.</param>
/// <param name="FileName">JPEG file name inside the run's frames folder.</param>
/// <param name="Change">Share of the picture that changed since the previous frame of the same kind
/// (0–1), or -1 for the first frame.</param>
public sealed record RunFrame(
    int Sequence,
    DateTimeOffset Time,
    string Kind,
    string FileName,
    int Width,
    int Height,
    double Change,
    string? WindowTitle);

/// <summary>
/// Screenshot settings handed to the runner of one run. The runner captures frames into
/// <see cref="FramesDirectory"/> and reports each through <see cref="OnFrame"/>.
/// </summary>
public sealed class RunCapture
{
    public string FramesDirectory { get; init; } = string.Empty;
    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(15);
    public GameWindowSpec? GameWindow { get; init; }

    /// <summary>Called when the child agent confirms that the process started.</summary>
    public Action? OnStarted { get; init; }

    /// <summary>Called for saved frames and gap markers (from a background thread).</summary>
    public Action<RunFrame>? OnFrame { get; init; }

    /// <summary>
    /// Set by the runner once capturing has started: asks for an extra capture right away (used when an
    /// error is logged, so the report shows the screen at that moment).
    /// </summary>
    public Action? CaptureNow { get; set; }

    internal int BeforeRestart { get; set; }
}

/// <summary>Run report settings; null options turn reports off.</summary>
public sealed record RunMonitorOptions(
    TimeSpan Interval,
    TimeSpan StuckAfter,
    int KeepReports = 20,
    int RetentionDays = 7,
    bool SaveReplay = true,
    bool KeepAllFrames = false);
