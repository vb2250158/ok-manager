using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services.RunAdapters;

/// <summary>
/// Runs a project's <see cref="ScriptManifest.QueueUpdate"/> before a queue run. NKAS updates itself only from its
/// launcher (start_nkas.bat → deploy/installer.py), while the queue starts main.py directly, so fixes never arrived (#50).
/// A failed or timed-out update is logged and the queue run goes ahead on the installed version.
/// </summary>
public static class QueueUpdateRunner
{
    /// <summary>A project emulator queue runs once per instance; update it once for all of them.</summary>
    private static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(30);

    private static readonly ConcurrentDictionary<string, DateTime> LastRun = new(StringComparer.OrdinalIgnoreCase);

    public static async Task RunAsync(
        ScriptManifest manifest,
        string installDirectory,
        LogHubService? logs,
        CancellationToken cancellationToken)
    {
        var step = manifest.QueueUpdate;
        if (step is null || string.IsNullOrWhiteSpace(step.Executable)) return;

        if (LastRun.TryGetValue(manifest.Id, out var last) && DateTime.UtcNow - last < MinInterval) return;

        if (!IsEnabled(step, installDirectory))
        {
            logs?.LogInfo(manifest.Id, $"已在项目设置中关闭自动更新（{step.EnabledSetting}），跳过运行前更新。", "更新");
            return;
        }

        var exe = Path.IsPathRooted(step.Executable) ? step.Executable : Path.Combine(installDirectory, step.Executable);
        if (OfficialLauncher.IsClient(exe))
        {
            logs?.LogWarning(manifest.Id, "更新入口指向游戏本体，已跳过助手更新。", "更新");
            return;
        }
        if (!File.Exists(exe))
        {
            logs?.LogWarning(manifest.Id, $"找不到更新程序 {exe}，跳过运行前更新。", "更新");
            return;
        }

        LastRun[manifest.Id] = DateTime.UtcNow;
        logs?.LogInfo(manifest.Id, $"运行前更新：{step.Executable} {step.Arguments}", "更新");

        var info = new ProcessStartInfo(exe, step.Arguments)
        {
            WorkingDirectory = installDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        // The updaters are Python: make their output UTF-8 whatever the console code page.
        info.StandardOutputEncoding = System.Text.Encoding.UTF8;
        info.StandardErrorEncoding = System.Text.Encoding.UTF8;
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        info.Environment["PYTHONUTF8"] = "1";

        try
        {
            using var process = new Process { StartInfo = info };
            process.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) logs?.LogInfo(manifest.Id, e.Data, "更新"); };
            process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) logs?.LogInfo(manifest.Id, e.Data, "更新"); };
            process.Start();
            // The installer waits for Enter on errors: closed stdin makes that input() fail and the process exit.
            process.StandardInput.Close();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(30, step.TimeoutSeconds)));
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                cancellationToken.ThrowIfCancellationRequested();
                logs?.LogWarning(manifest.Id, $"运行前更新超过 {step.TimeoutSeconds} 秒未完成，已停止，继续运行当前版本。", "更新");
                return;
            }

            if (process.ExitCode == 0)
                logs?.LogInfo(manifest.Id, "运行前更新完成。", "更新");
            else
                logs?.LogWarning(manifest.Id, $"运行前更新失败（退出码 {process.ExitCode}），继续运行当前版本。", "更新");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logs?.LogWarning(manifest.Id, $"运行前更新出错：{ex.Message}，继续运行当前版本。", "更新");
        }
    }

    /// <summary>
    /// False only when <see cref="QueueUpdateStep.EnabledSetting"/> names a YAML key that is set to false; a missing
    /// file or key keeps the update on (the project's templates default to auto-update).
    /// </summary>
    public static bool IsEnabled(QueueUpdateStep step, string installDirectory)
    {
        if (string.IsNullOrWhiteSpace(step.EnabledSetting)) return true;
        var separator = step.EnabledSetting.LastIndexOf(':');
        if (separator <= 0) return true;

        var file = Path.Combine(installDirectory, step.EnabledSetting[..separator]);
        var key = step.EnabledSetting[(separator + 1)..].Trim();
        try
        {
            if (!File.Exists(file)) return true;
            var pattern = new Regex($@"^\s*{Regex.Escape(key)}\s*:\s*(\S+)", RegexOptions.Multiline);
            var match = pattern.Match(File.ReadAllText(file));
            return !match.Success || !string.Equals(match.Groups[1].Value.Trim('\'', '"'), "false", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }
}
