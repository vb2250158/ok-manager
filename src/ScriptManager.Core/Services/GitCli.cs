namespace ScriptManager.Core.Services;

/// <summary>Thin wrapper over the git command line (Git for Windows must be on PATH).</summary>
public static class GitCli
{
    /// <summary>
    /// Runs git in <paramref name="workingDirectory"/>. OK-Manager runs elevated, so every repository
    /// is trusted explicitly; otherwise git's ownership check can refuse a user-owned checkout.
    /// </summary>
    public static async Task<ProcessResult> RunAsync(
        string workingDirectory,
        IEnumerable<string> args,
        CancellationToken ct = default,
        Action<string>? onLine = null,
        IQueueInstallProcess? queueInstall = null)
    {
        var full = new List<string> { "-c", "safe.directory=*" };
        var environment = UpdateProxy.Shared.EnvironmentForUpdate();
        // Override a saved Git proxy for this invocation only, including submodules.
        if (environment.TryGetValue("HTTPS_PROXY", out var proxy))
            full.AddRange(["-c", "http.proxy=" + proxy]);
        full.AddRange(args);
        try
        {
            return await ProcessRunner.RunAsync("git", full, workingDirectory, onLine, environment, ct, queueInstall).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex) when (ex.InnerException is System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException("未找到 git，请先安装 Git for Windows 并确保 git 在 PATH 中。", ex);
        }
    }

    /// <summary>True when git is on PATH (git.exe or git.cmd), so git-based updates can run.</summary>
    public static bool IsAvailable() => IsOnPath(Environment.GetEnvironmentVariable("PATH"));

    public static bool IsOnPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var folder = dir.Trim('"');
                if (File.Exists(Path.Combine(folder, "git.exe")) || File.Exists(Path.Combine(folder, "git.cmd")))
                    return true;
            }
            catch (ArgumentException)
            {
                // Invalid PATH entry.
            }
        }
        return false;
    }

    /// <summary>Runs git and throws with its last output lines when it fails; returns stdout.</summary>
    public static async Task<string> CheckedAsync(
        string workingDirectory,
        IEnumerable<string> args,
        CancellationToken ct = default,
        IQueueInstallProcess? queueInstall = null)
    {
        var list = args.ToList();
        var result = await RunAsync(workingDirectory, list, ct, queueInstall: queueInstall).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            var verb = list.FirstOrDefault(a => !a.StartsWith('-') && !a.Contains('=')) ?? "";
            throw new InvalidOperationException($"git {verb} 失败: {LastLines(result.CombinedOutput)}");
        }
        return result.StdOut;
    }

    public static IEnumerable<string> SplitLines(string text)
        => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static string LastLines(string text, int count = 3)
    {
        var lines = SplitLines(text).ToList();
        return lines.Count == 0 ? "(无输出)" : string.Join(" ", lines.TakeLast(count));
    }
}
