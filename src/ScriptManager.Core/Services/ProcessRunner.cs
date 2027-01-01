using System.Diagnostics;
using System.Text;

namespace ScriptManager.Core.Services;

public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr)
{
    public string CombinedOutput => string.IsNullOrWhiteSpace(StdErr) ? StdOut : StdOut + Environment.NewLine + StdErr;
}

/// <summary>Optional process isolation for unattended checkout updates.</summary>
public interface IQueueInstallProcess
{
    IQueueInstallProcess ForInstallation(int? timeoutMinutes);
    IQueueInstallProcess ForExternalTimeout();
    Task<ProcessResult> RunAsync(ProcessStartInfo start, Action<string>? onLine, CancellationToken stop);
}

public sealed class QueueInstallStalledException(int? limitMinutes = null)
    : TimeoutException(limitMinutes is { } limit
        ? Localization.Loc.Format("Git_InstallTimeout", limit)
        : Localization.Loc.Format("Git_InstallStalled", InstallerService.QueueNetworkTimeout.TotalMinutes));

/// <summary>Do not write to the checkout until termination of its update processes is confirmed.</summary>
public sealed class QueueInstallExitUnconfirmedException(Exception cause)
    : Exception(Localization.Loc.Get("Git_InstallExitUnconfirmed"), cause);

/// <summary>Runs a console tool (git, python, pip) hidden, capturing UTF-8 output, killable on cancel.</summary>
public static class ProcessRunner
{
    public static Task<ProcessResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string workingDirectory,
        Action<string>? onLine = null,
        IReadOnlyDictionary<string, string>? environment = null,
        CancellationToken cancellationToken = default,
        IQueueInstallProcess? queueInstall = null) =>
        RunFilteredAsync(fileName, arguments, workingDirectory, null, onLine, environment, cancellationToken, queueInstall);

    // An optional protocol line may be consumed only from the child's own stdout, never stderr.
    internal static async Task<ProcessResult> RunFilteredAsync(
        string fileName,
        IEnumerable<string> arguments,
        string workingDirectory,
        Func<string, bool>? consumeStdout,
        Action<string>? onLine = null,
        IReadOnlyDictionary<string, string>? environment = null,
        CancellationToken cancellationToken = default,
        IQueueInstallProcess? queueInstall = null,
        OfficialLauncher.ResourceChild? inputProbe = null, Action? beforeStart = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in arguments)
            psi.ArgumentList.Add(arg);

        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        if (environment is not null)
        {
            foreach (var (key, value) in environment)
                psi.Environment[key] = value;
        }

        // An input probe must release its own keys before exiting. Never route
        // that isolated contract through the generic console-tool kill path.
        if (inputProbe != null && consumeStdout != null && onLine != null && queueInstall == null)
            return await inputProbe.RunAsync(psi, consumeStdout, onLine, cancellationToken).ConfigureAwait(false);
        if (inputProbe != null) throw new ArgumentException(nameof(inputProbe));

        if (queueInstall is not null)
            return await queueInstall.RunAsync(psi, onLine, cancellationToken).ConfigureAwait(false);

        using var process = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null || consumeStdout?.Invoke(e.Data) == true) return;
            lock (stdout) stdout.AppendLine(e.Data);
            onLine?.Invoke(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (stderr) stderr.AppendLine(e.Data);
            onLine?.Invoke(e.Data);
        };

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            beforeStart?.Invoke();
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException($"无法启动「{fileName}」: {ex.Message}", ex);
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw;
        }

        // Flush the async output readers.
        process.WaitForExit();
        return new ProcessResult(process.ExitCode, stdout.ToString().TrimEnd(), stderr.ToString().TrimEnd());
    }
}
