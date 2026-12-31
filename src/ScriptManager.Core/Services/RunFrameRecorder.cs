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

    /// <summary>Only a verified bound window with no usable pixels can be sampled again. Null alone is ambiguous.</summary>
    WindowCaptureResult? CaptureBoundSample(GameWindowSpec spec, CaptureWindowIdentity identity, string jpegPath, out bool noPixels)
    {
        var result = CaptureBoundWindow(spec, identity, jpegPath);
        noPixels = result != null && FrameFingerprint.IsBlank(result.Fingerprint);
        return result;
    }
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
    private static readonly TimeSpan BlankRetryDelay = TimeSpan.FromMilliseconds(100);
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
    private bool _warnedBlank;

    public RunFrameRecorder(IWindowCapturer capturer, RunCapture capture, Func<IReadOnlyCollection<int>> processIds,
        Action<string>? warn = null, ProcessStartInfo? officialHelper = null)
        : this(capturer, capture, processIds, warn, path =>
            new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace)
    {
        if (officialHelper != null) _identity = CaptureWindowIdentity.FromHelper(officialHelper);
    }

    internal RunFrameRecorder(IWindowCapturer capturer, RunCapture capture, Func<IReadOnlyCollection<int>> processIds,
        Action<string>? warn, Func<string, long> availableBytes, CaptureWindowIdentity? identity = null)
    {
        _capturer = capturer;
        _capture = capture;
        _ = processIds;
        _warn = warn;
        _availableBytes = availableBytes;
        _identity = identity;
    }

    internal int LastGameSequence { get; private set; }
    internal ulong LastGameTick { get; private set; }

    // A second helper in one run must never overwrite an earlier JPEG or reuse a gap.
    internal void ContinueAfter(RunFrameRecorder previous)
    {
        if (!previous.Drained || !ReferenceEquals(previous._capture, _capture) || _loop != null || _sequence != 0)
            throw new InvalidOperationException("无法接续原录制。");
        _sequence = previous._sequence;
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
            await CaptureGameAsync(sequence, game, ct).ConfigureAwait(false);
        }
        finally
        {
            _captureLock.Release();
        }
    }

    private bool CanWriteFrame(string path)
    {
        if (_availableBytes(path) < MinimumFreeBytes)
        {
            WarnOnce("可用磁盘空间不足 128 MiB，暂停截图。空间恢复后自动继续。");
            return false;
        }
        Directory.CreateDirectory(_capture.FramesDirectory);
        return (File.GetAttributes(_capture.FramesDirectory) & FileAttributes.ReparsePoint) == 0;
    }

    private async Task CaptureGameAsync(int sequence, GameWindowSpec game, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var fileName = $"{sequence:D5}-{RunFrameKinds.Game}.jpg";
        var path = Path.Combine(_capture.FramesDirectory, fileName);
        string NewTemporary() => Path.Combine(_capture.FramesDirectory, $".{Guid.NewGuid():N}.pending");
        var temporary = NewTemporary();
        var delivered = false;
        try
        {
            if (!CanWriteFrame(path)) return;
            var noPixels = false;
            var result = _identity is null ? _capturer.CaptureMatchingWindow(game, temporary) :
                _capturer.CaptureBoundSample(game, _identity, temporary, out noPixels);
            if (_identity != null && noPixels)
            {
                // Stay inside this sequence and its lock. A second sample must write its own file.
                File.Delete(temporary);
                if (Stopwatch.GetElapsedTime(started) + BlankRetryDelay >= _capture.Interval) return;
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
                await Task.Delay(BlankRetryDelay, stop.Token).ConfigureAwait(false);
                if (!CanWriteFrame(path) || stop.IsCancellationRequested ||
                    Stopwatch.GetElapsedTime(started) >= _capture.Interval) return;
                temporary = NewTemporary();
                result = _capturer.CaptureBoundSample(game, _identity, temporary, out noPixels);
                if (stop.IsCancellationRequested || Stopwatch.GetElapsedTime(started) >= _capture.Interval) return;
                if (noPixels || result is null)
                {
                    // Do not consume the separate disk/IO warning, or disclose the title or binding.
                    if (!_warnedBlank)
                    {
                        _warnedBlank = true;
                        _warn?.Invoke(noPixels ? "原游戏窗口重采仍为空白，已记录缺帧。" : "原游戏窗口重采未取得图像，已记录缺帧。");
                    }
                    return;
                }
            }
            var capturedAt = DateTimeOffset.Now;
            if (result is null || FrameFingerprint.IsBlank(result.Fingerprint)) return;
            if (Volatile.Read(ref _pending) != sequence) return;
            File.Move(temporary, path);
            if (Interlocked.CompareExchange(ref _pending, 0, sequence) != sequence)
            {
                File.Delete(path);
                return;
            }
            var change = FrameFingerprint.Difference(_lastGame, result.Fingerprint);
            _lastGame = result.Fingerprint;
            _capture.OnFrame?.Invoke(new RunFrame(
                sequence, capturedAt, RunFrameKinds.Game, fileName, result.Width, result.Height, change, null));
            LastGameSequence = sequence;
            LastGameTick = (ulong)Environment.TickCount64;
            delivered = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || _cts.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
        }
        catch (Exception ex)
        {
            if (Volatile.Read(ref _stopped) == 0)
                WarnOnce($"截图失败（之后的失败不再提示）: {(_identity is null ? ex.Message : ex.GetType().Name)}");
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

    internal bool Drained { get; private set; }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
        _capture.CaptureNow = null;
        _cts.Cancel();
        // PrintWindow is synchronous and may hang inside a foreign process. Drain the loop AND
        // any explicit capture under one deadline. Cleanup completes if the native call returns.
        try
        {
            await DrainAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            Drained = true;
        }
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
