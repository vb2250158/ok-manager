using System.Diagnostics;
using System.Globalization;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>A captured window: its title, size and a small grayscale fingerprint used to detect change.</summary>
public sealed record WindowCaptureResult(string Title, int Width, int Height, byte[] Fingerprint);

/// <summary>The official launcher's client, not the helper process. Never written to a report.</summary>
public sealed record CaptureWindowIdentity(int ProcessId, nint Handle, long Created, string Image)
{
    internal static CaptureWindowIdentity FromHelper(ProcessStartInfo helper)
    {
        string Value(string key) => helper.Environment.TryGetValue("OK_MANAGER_CLIENT_" + key, out var value) ? value ?? "" : "";
        int.TryParse(Value("PID"), NumberStyles.None, CultureInfo.InvariantCulture, out var pid);
        nint.TryParse(Value("HWND"), NumberStyles.None, CultureInfo.InvariantCulture, out var hwnd);
        long.TryParse(Value("CREATED"), NumberStyles.None, CultureInfo.InvariantCulture, out var created);
        // An incomplete official binding must never turn into an unscoped name match.
        return new(pid, hwnd, created, Value("IMAGE"));
    }

    public bool Matches(int pid, nint hwnd, long created, string? image)
        => ProcessId > 0 && ProcessId == pid && Handle != 0 && Handle == hwnd && Created > 0 &&
           Created == created && Path.IsPathFullyQualified(Image) && Image.Equals(image, StringComparison.OrdinalIgnoreCase);

    public bool MatchesProcess(Process process, nint hwnd) =>
        Matches(process.Id, hwnd, process.StartTime.ToFileTimeUtc(), GameGpuPreferenceService.QueryImagePath(process.Id));
}

/// <summary>Captures windows of the current desktop session to JPEG files.</summary>
public interface IWindowCapturer
{
    /// <summary>
    /// Saves the largest visible window owned by <paramref name="processIds"/> (windows matching
    /// <paramref name="exclude"/> are skipped). Returns null when there is no such window.
    /// </summary>
    WindowCaptureResult? CaptureProcessWindow(IReadOnlyCollection<int> processIds, GameWindowSpec? exclude, string jpegPath);

    /// <summary>Saves a unique game window matching the configured spec.</summary>
    WindowCaptureResult? CaptureMatchingWindow(GameWindowSpec spec, string jpegPath);

    /// <summary>Capturers without an identity check cannot substitute an arbitrary same-name window.</summary>
    WindowCaptureResult? CaptureBoundWindow(GameWindowSpec spec, CaptureWindowIdentity identity, string jpegPath) => null;
}

/// <summary>Grayscale fingerprints (<see cref="Width"/>×<see cref="Height"/> bytes) and their difference.</summary>
public static class FrameFingerprint
{
    public const int Width = 64;
    public const int Height = 36;

    /// <summary>Per-pixel brightness change that counts as "changed" (0–255).</summary>
    private const int PixelThreshold = 18;

    /// <summary>Share of pixels that changed between two fingerprints (0–1); -1 when there is no previous one.</summary>
    public static double Difference(byte[]? previous, byte[] current)
    {
        if (previous is null || previous.Length != current.Length || current.Length == 0)
            return -1;

        var changed = 0;
        for (var i = 0; i < current.Length; i++)
        {
            if (Math.Abs(previous[i] - current[i]) > PixelThreshold)
                changed++;
        }
        return (double)changed / current.Length;
    }

    /// <summary>True for an (almost) black picture, e.g. a window that could not be captured.</summary>
    public static bool IsBlank(byte[] fingerprint)
        => fingerprint.Length == 0 || fingerprint.All(b => b < 8);
}

/// <summary>
/// Screenshots a running project's game window every <see cref="RunCapture.Interval"/>
/// (and on request) into the run's frames folder. Runs where the project runs: the main desktop runner, or
/// the agent inside the child session.
/// </summary>
public sealed class RunFrameRecorder : IAsyncDisposable
{
    private static readonly TimeSpan FirstCaptureDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan MinGapBetweenCaptures = TimeSpan.FromSeconds(2);
    // Reserve room for the manifest, the report and the next project's normal log.
    private const long MinimumFreeBytes = 128L * 1024 * 1024;

    private readonly IWindowCapturer _capturer;
    private readonly RunCapture _capture;
    private readonly Action<string>? _warn;
    private readonly Func<string, long> _availableBytes;
    private readonly CaptureWindowIdentity? _identity;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _captureLock = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private long _nextExplicitCapture;
    private int _explicitCapture;
    private Task? _loop;
    private int _sequence;
    private int _pending;
    private int _stopped;
    private byte[]? _lastGame;
    private DateTimeOffset _lastCaptureAt = DateTimeOffset.MinValue;
    private bool _warnedFailure;

    public RunFrameRecorder(IWindowCapturer capturer, RunCapture capture, Func<IReadOnlyCollection<int>> processIds,
        Action<string>? warn = null, ProcessStartInfo? officialHelper = null)
        : this(capturer, capture, processIds, warn, path =>
            new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace)
    {
        if (officialHelper != null) _identity = CaptureWindowIdentity.FromHelper(officialHelper);
    }

    internal RunFrameRecorder(IWindowCapturer capturer, RunCapture capture, Func<IReadOnlyCollection<int>> processIds,
        Action<string>? warn, Func<string, long> availableBytes)
    {
        _capturer = capturer;
        _capture = capture;
        _ = processIds;
        _warn = warn;
        _availableBytes = availableBytes;
    }

    public void Start()
    {
        _capture.CaptureNow = () =>
        {
            try { _wake.Release(); }
            catch (SemaphoreFullException) { /* one pending request is enough */ }
            catch (ObjectDisposedException) { }
        };
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    /// <summary>Called only with this helper's raw stdout. This is a sampler hint, never a result.</summary>
    public void ObserveOutput(string? line)
    {
        if (line != "OK_MANAGER_CAPTURE_NOW" || Volatile.Read(ref _stopped) != 0) return;
        // A short-lived reward screen can follow a normal timer tick by less than two seconds.
        // Allow one extra sample, but don't let repeated helper output backlog the recorder.
        var now = Environment.TickCount64;
        var next = Interlocked.Read(ref _nextExplicitCapture);
        if (now < next || Interlocked.CompareExchange(ref _nextExplicitCapture,
                now + (long)MinGapBetweenCaptures.TotalMilliseconds, next) != next) return;
        Interlocked.Exchange(ref _explicitCapture, 1);
        _capture.CaptureNow?.Invoke();
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        var wait = FirstCaptureDelay;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _wake.WaitAsync(wait, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (Interlocked.Exchange(ref _explicitCapture, 0) == 0 &&
                DateTimeOffset.Now - _lastCaptureAt < MinGapBetweenCaptures)
            {
                wait = _capture.Interval;
                continue;
            }

            await CaptureOnceAsync(ct).ConfigureAwait(false);
            wait = _capture.Interval;
        }
    }

    /// <summary>Takes one game frame now (skipped when no game window spec is configured or the window is not open).</summary>
    public async Task CaptureOnceAsync(CancellationToken ct = default)
    {
        await _captureLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _stopped) != 0) return;
            _lastCaptureAt = DateTimeOffset.Now;
            var game = _capture.GameWindow is { IsEmpty: false } spec ? spec : null;
            if (game is null) return;

            var sequence = ++_sequence;
            Volatile.Write(ref _pending, sequence);
            Capture(sequence, RunFrameKinds.Game, ref _lastGame,
                path => _identity is null ? _capturer.CaptureMatchingWindow(game, path) :
                    _capturer.CaptureBoundWindow(game, _identity, path));
        }
        finally
        {
            _captureLock.Release();
        }
    }

    private void Capture(int sequence, string kind, ref byte[]? previous, Func<string, WindowCaptureResult?> capture)
    {
        var fileName = $"{sequence:D5}-{kind}.jpg";
        var path = Path.Combine(_capture.FramesDirectory, fileName);
        var temporary = Path.Combine(_capture.FramesDirectory, $".{Guid.NewGuid():N}.pending");
        var delivered = false;
        try
        {
            if (_availableBytes(path) < MinimumFreeBytes)
            {
                WarnOnce("可用磁盘空间不足 128 MiB，暂停截图。空间恢复后自动继续。");
                return;
            }
            // The helper is already running. Isolate access errors here and retry next tick.
            Directory.CreateDirectory(_capture.FramesDirectory);
            if ((File.GetAttributes(_capture.FramesDirectory) & FileAttributes.ReparsePoint) != 0) return;
            var result = capture(temporary);
            if (result is null || FrameFingerprint.IsBlank(result.Fingerprint)) return;
            if (Volatile.Read(ref _pending) != sequence) return;
            File.Move(temporary, path);
            if (Interlocked.CompareExchange(ref _pending, 0, sequence) != sequence)
            {
                File.Delete(path);
                return;
            }
            var change = FrameFingerprint.Difference(previous, result.Fingerprint);
            previous = result.Fingerprint;
            _capture.OnFrame?.Invoke(new RunFrame(
                sequence, DateTimeOffset.Now, kind, fileName, result.Width, result.Height, change, null));
            delivered = true;
        }
        catch (Exception ex)
        {
            if (Volatile.Read(ref _stopped) == 0) WarnOnce($"截图失败（之后的失败不再提示）: {ex.Message}");
        }
        finally
        {
            if (!delivered)
            {
                try { File.Delete(temporary); } catch { }
                PublishGap();
            }
        }
    }

    // A trailing failure has no later frame from which a missing sequence can be inferred.
    private void PublishGap()
    {
        var sequence = Interlocked.Exchange(ref _pending, 0);
        if (sequence == 0) return;
        try
        {
            _capture.OnFrame?.Invoke(new RunFrame(sequence, DateTimeOffset.Now, RunFrameKinds.Gap,
                $"{sequence:D5}-game.jpg", 0, 0, -1, null));
        }
        catch { /* A failed notification must not terminate periodic capture. */ }
    }

    private void WarnOnce(string warning)
    {
        if (_warnedFailure) return;
        _warnedFailure = true;
        _warn?.Invoke(warning);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
        _capture.CaptureNow = null;
        _cts.Cancel();
        // PrintWindow is synchronous and may hang inside a foreign process. Drain the loop AND
        // any explicit capture under one deadline. Cleanup completes if the native call returns.
        try { await DrainAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch (TimeoutException) { PublishGap(); }
    }

    private async Task DrainAsync()
    {
        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); } catch { }
        }
        await _captureLock.WaitAsync().ConfigureAwait(false);
        _captureLock.Release();
        _cts.Dispose();
        _wake.Dispose();
    }
}
