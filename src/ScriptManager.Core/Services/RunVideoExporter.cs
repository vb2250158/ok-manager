using System.Diagnostics;
using System.Text.Json;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>Optional, local post-processing. The report and its verdict never depend on encoding.</summary>
internal sealed partial class RunVideoExporter(Func<ProcessStartInfo, Task<bool>>? encode = null)
{
    internal static readonly RunVideoExporter Shared = new();
    internal const int Capacity = 16;
    private readonly SemaphoreSlim _encoder = new(1, 1);
    private int _pending;

    private sealed record Settings(string Python, string FFmpeg);

    internal Task ScheduleAsync(AppPaths paths, string reportPath, Guid reportId, string scriptId, LogHubService logs) =>
        EnqueueAsync(paths, reportPath, reportId, scriptId, logs, null, null);

    private async Task EnqueueAsync(AppPaths paths, string reportPath, Guid reportId, string scriptId,
        LogHubService logs, RunHistoryItem? interrupted, Func<bool>? enabled)
    {
        var settingsFile = Path.Combine(paths.BaseDirectory, "custom", "run-video.json");
        if (!File.Exists(settingsFile)) return;
        var trusted = interrupted == null;
        void Warn(string reason)
        {
            if (trusted) logs.LogWarning(scriptId,
                $"报告 {reportId:N} 未生成 MP4，{reason}。请查看原报告。", RunMonitor.LogSource);
        }

        // One encode across both desktop modes. No resident reader or unbounded backlog.
        if (Interlocked.Increment(ref _pending) > Capacity)
        {
            Interlocked.Decrement(ref _pending);
            Warn("导出队列已满，可从原图重试");
            return;
        }
        using var waiting = interrupted == null ? MarkQueued(paths, reportPath, reportId, scriptId) : null;
        await _encoder.WaitAsync().ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            if (waiting != null) Consume(waiting);
            if (interrupted != null && (!LocalRoot(paths) || enabled?.Invoke() != true)) return;
            var directory = DailyClaimVerifier.ReadDirectory(paths, reportPath, scriptId, reportId);
            // Keep the immutable pair stable through encoder exit. report.html remains replaceable.
            using var manifest = directory == null ? null : File.OpenRead(Path.Combine(directory, "evidence.json"));
            Settings? restored = null;
            if (interrupted != null)
            {
                if (directory == null || manifest == null) return;
                using var config = File.OpenRead(settingsFile);
                if (!TakePending(directory, reportPath, reportId, scriptId, config, manifest)) return;
                trusted = true;
                // A damaged, partial, recovered or independently created export needs human review.
                if (Directory.EnumerateFileSystemEntries(directory).Any(p =>
                    p.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ||
                    Path.GetFileName(p).Equals("replay-parts", StringComparison.OrdinalIgnoreCase))) return;
                using var reader = new StreamReader(config);
                restored = JsonSerializer.Deserialize<Settings>(reader.ReadToEnd(), JsonSerializerOptions.Web);
            }
            var evidence = manifest == null ? null : JsonSerializer.Deserialize<RunEvidenceManifest>(manifest);
            if (directory == null || evidence is not { SchemaVersion: 2, ReplayAvailable: true, FrameCount: >= 2 }
                || evidence.ReportId != reportId || evidence.ScriptId != scriptId || !MatchesReport(reportPath, reportId))
            {
                Warn("本次报告缺少可回放的截图或身份不符");
                return;
            }

            if (interrupted != null && (evidence.WasCancelled || !RunReportWriter.MatchesHistory(evidence, interrupted, reportId) ||
                evidence.MissingFileCount != 0 || evidence.OmittedFrameCount != 0 ||
                !evidence.Frames.Zip(evidence.Frames.Skip(1)).Any(p => p.Second.Sequence - p.First.Sequence == 1) ||
                evidence.Frames.Any(f => f.GameFile == null || !RunEvidenceWriter.TryFramePath(
                    directory, f.Sequence, RunFrameKinds.Game, f.GameFile, out _)))) return;
            using var replay = File.OpenText(Path.Combine(directory, "replay.html"));
            if (!RunEvidenceWriter.ReplayMatches(evidence, replay.ReadToEnd()))
            {
                Warn("回放页与本次清单不一致");
                return;
            }

            var tool = Path.Combine(paths.BaseDirectory, "tools", "export-run-video.py");
            var settings = interrupted != null ? restored :
                JsonSerializer.Deserialize<Settings>(File.ReadAllText(settingsFile), JsonSerializerOptions.Web);
            if (settings == null || !File.Exists(tool) || !Installed(settings.Python, "python.exe")
                || !Installed(settings.FFmpeg, "ffmpeg.exe")
                || !File.Exists(Path.Combine(Path.GetDirectoryName(settings.FFmpeg)!, "ffprobe.exe")))
            {
                Warn("请检查 custom/run-video.json、导出脚本及本机 Python 和 FFmpeg 工具");
                return;
            }

            var start = new ProcessStartInfo(settings.Python)
            {
                WorkingDirectory = paths.BaseDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList = { "-I", "-S", "-B", "-X", "utf8", tool, directory,
                    "--ffmpeg", settings.FFmpeg, "--report-id", reportId.ToString("D") }
            };
            // The bundled exporter checks frame hashes and decodes every MP4 timestamp before success.
            // A missing prefix/suffix still fits one clip. Never bridge a hole inside the sequence.
            var split = evidence.HasGaps && evidence.Frames.Count == evidence.FrameCount &&
                (long)evidence.Frames[^1].Sequence - evidence.Frames[0].Sequence >= evidence.FrameCount;
            if (split) start.ArgumentList.Add("--managed-parts");
            var name = split ? "replay-parts/parts.json" : evidence.HasGaps ? "replay-segment.mp4" : "replay.mp4";
            if (enabled != null && !enabled()) return;
            var ok = await (encode ?? RunAsync)(start).ConfigureAwait(false);
            var file = new FileInfo(Path.Combine(directory, name));
            if (!ok || !file.Exists || file.Length == 0 || (file.Attributes & FileAttributes.ReparsePoint) != 0)
                Warn("编码或文件校验失败，请检查原图和已有视频");
            else if (split)
                logs.LogInfo(scriptId, $"报告 {reportId:N} 采样不完整，已校验分段回放 {name}", RunMonitor.LogSource);
            else
                logs.LogInfo(scriptId, $"报告 {reportId:N} 已校验采样回放 {name}", RunMonitor.LogSource);
        }
        catch (TimeoutException) { Warn("导出超时，可从原图重试"); }
        catch (Exception) { Warn("无法读取配置、报告或运行本机编码工具"); }
        finally
        {
            Interlocked.Decrement(ref _pending);
            _encoder.Release();
        }
    }

    private static bool Installed(string? path, string name) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) && Path.GetPathRoot(path)?.Length == 3 &&
        Path.GetFileName(path).Equals(name, StringComparison.OrdinalIgnoreCase) && File.Exists(path);

    private static bool MatchesReport(string path, Guid reportId)
    {
        // Allow the history owner to replace report.html with the final verdict while we read its header.
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var text = new StreamReader(input);
        Span<char> header = stackalloc char[4096];
        return header[..text.ReadBlock(header)].Contains(RunReportWriter.ReportMeta(reportId), StringComparison.Ordinal);
    }

    private static async Task<bool> RunAsync(ProcessStartInfo start)
    {
        using var process = Process.Start(start) ?? throw new InvalidOperationException();
        try
        {
            // Never forward private local paths or arbitrary encoder diagnostics to the run log.
            await Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(Stream.Null),
                               process.StandardError.BaseStream.CopyToAsync(Stream.Null),
                               process.WaitForExitAsync()).WaitAsync(TimeSpan.FromMinutes(10)).ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            throw;
        }
    }
}
