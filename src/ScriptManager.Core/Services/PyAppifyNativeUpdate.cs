using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public sealed partial class PyAppifyUpdateService
{
    // Prepare a job without launching the app. The separate applier can replace the
    // Python client itself. Both inline and site-packages installations are supported.
    private const string PreparePackage = """
        import sys
        sys.path.insert(0, sys.argv[1])
        from pyappify import package_apply, package_update
        if not hasattr(package_apply, "sync_launcher"):
            old = package_update.read_package().get("files", {}).get("pyappify-launcher.exe", {})
            print("legacy-launcher:" + old.get("sha256", ""))
        if sys.argv[3]:
            # OK-Manager already authenticated and verified the ZIP. Apply it with the
            # installed client so deletions, launcher replacement and rollback still work.
            import json, os, shutil
            from pathlib import Path
            app = Path(os.environ["PYAPPIFY_PACKAGE_DIR"])
            work = app / ".update"
            work.mkdir(exist_ok=True)
            shutil.copyfile(package_apply.__file__, work / "package_apply.py")
            job = dict(app_dir=str(app), package_path=sys.argv[3], version=sys.argv[2],
                       previous_version=package_update.read_package()["version"], pid=0, relaunch={"argv": []})
            (work / "package-job.json").write_text(json.dumps(job), encoding="utf-8")
        else:
            package_update.update_to_version(sys.argv[2], start=False, pid=0, relaunch={"argv": []})
        """;

    // The first portable updater only replaces files under data/apps. Let the newly
    // installed client verify both hashes and preserve any unrecognized root EXE.
    private const string MigrateLauncher = """
        import inspect, sys
        sys.path.insert(0, sys.argv[1])
        from pyappify import package_update
        install = getattr(package_update, "install_portable_launcher", None)
        if install and "previous_hashes" in inspect.signature(install).parameters:
            install(previous_hashes=[sys.argv[2]] if sys.argv[2] else [])
        """;

    public async Task UpdateReleaseAsync(ScriptManifest manifest, PyAppifyApp app, ReleaseInfo release,
        MirrorChyanService mirror, InstallerService installer, IProgress<InstallProgressReport>? progress, CancellationToken ct)
    {
        if (!app.IsPackage || release.ResolvedSource is not { Type: DownloadSourceType.MirrorChyan } source || !mirror.HasCdk)
        {
            await UpdateAsync(manifest, app, release.TagName, progress, ct).ConfigureAwait(false);
            return;
        }

        // Keep the manager's CDK and signed URL out of the project's Python process.
        var target = new ScriptManifest { Id = manifest.Id, Source = source };
        var current = app.ReadInstalledVersion();
        while (true)
        {
            var download = await mirror.CheckLatestReleaseAsync(target, current, ct).ConfigureAwait(false);
            if (download.TagName != release.TagName || (current is null && download.IsIncremental))
                throw new InvalidOperationException($"MirrorChyan did not return the expected package for {release.TagName}.");
            string? path = null;
            try
            {
                path = await installer.DownloadVerifiedAsync(manifest.Id, download, progress, ct).ConfigureAwait(false);
                await UpdateWithPyAppifyAsync(manifest.Id, app, release.TagName, progress, ct, path).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (download.IsIncremental && ex is not QueueDownloadStalledException &&
                !ct.IsCancellationRequested && app.ReadInstalledVersion() == current)
            {
                _logs.LogWarning(manifest.Id, "增量更新失败，改为下载完整更新包。", "pyappify");
                current = null;
            }
            finally
            {
                if (path is not null)
                    try { File.Delete(path); } catch (IOException) { }
            }
        }
    }

    private async Task UpdateWithPyAppifyAsync(string id, PyAppifyApp app, string version,
        IProgress<InstallProgressReport>? progress, CancellationToken ct, string? packagePath = null)
    {
        ct.ThrowIfCancellationRequested();
        _logs.LogInfo(id, $"PyAppify → {version}", "pyappify");
        if (packagePath is null) progress?.Report(new InstallProgressReport("正在获取更新", 20, Detail: version));
        if (app.IsPackage)
            await UpdatePackageAsync(id, app, version, progress, ct, packagePath).ConfigureAwait(false);
        else
            await UpdateManagedAsync(app, version).ConfigureAwait(false);

        if (app.ReadInstalledVersion() != version)
            throw new InvalidOperationException($"PyAppify 安装版本与目标 {version} 不一致。");
        progress?.Report(new InstallProgressReport("完成", 100, Detail: version));
    }

    private async Task UpdatePackageAsync(string id, PyAppifyApp app, string version,
        IProgress<InstallProgressReport>? progress, CancellationToken ct, string? packagePath)
    {
        Task<ProcessResult> RunClient(string code, string arg, CancellationToken token) =>
            ProcessRunner.RunAsync(app.PythonExe,
                ["-I", "-B", "-X", "utf8", "-c", code, app.WorkingDir, arg, packagePath ?? ""], app.WorkingDir,
                environment: UpdateProxy.Shared.EnvironmentForUpdate(new() { ["PYAPPIFY_PACKAGE_DIR"] = app.AppDir }),
                cancellationToken: token);
        var result = await RunClient(PreparePackage, version, ct).ConfigureAwait(false);
        CheckExit(result);
        ct.ThrowIfCancellationRequested();
        progress?.Report(new InstallProgressReport("正在更新文件", 75, Detail: version));
        // Killing either updater during replacement can interrupt rollback.
        var updateDir = Path.Combine(app.AppDir, ".update");
        CheckExit(await ProcessRunner.RunAsync(app.PythonExe,
            ["-I", "-X", "utf8", "package_apply.py", "package-job.json"], updateDir,
            environment: UpdateProxy.Shared.EnvironmentForUpdate()).ConfigureAwait(false));
        const string prefix = "legacy-launcher:";
        var legacy = GitCli.SplitLines(result.StdOut).FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal));
        if (legacy != null && File.Exists(Path.Combine(app.AppDir, "pyappify-launcher.exe")))
        {
            var migration = await RunClient(MigrateLauncher, legacy[prefix.Length..], CancellationToken.None).ConfigureAwait(false);
            if (migration.ExitCode != 0)
                _logs.LogWarning(id, $"无法同步便携启动器: {GitCli.LastLines(migration.CombinedOutput)}", "pyappify");
        }
    }

    private static async Task UpdateManagedAsync(PyAppifyApp app, string version)
    {
        var launcher = app.ManagedLauncher ?? throw new InvalidOperationException("找不到 PyAppify 2.x 启动器。");
        var response = Path.Combine(Path.GetTempPath(), $"pyappify-{Guid.NewGuid():N}.json");
        try
        {
            var start = new ProcessStartInfo(launcher)
            {
                WorkingDirectory = app.InstallRoot, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden,
                ArgumentList = { "--update-to-version", version, "--response-file", response }
            };
            foreach (var (key, value) in UpdateProxy.Shared.EnvironmentForUpdate())
                start.Environment[key] = value;
            using var process = Process.Start(start) ?? throw new InvalidOperationException("启动 PyAppify 失败。");
            var reply = await WaitForResponseAsync(process, response).ConfigureAwait(false);
            // Only close the instance we started. A forwarded request's process has already exited.
            try { if (!process.HasExited) process.CloseMainWindow(); }
            catch (InvalidOperationException) when (process.HasExited) { }
            if (reply?["error"] is { } error)
                throw new InvalidOperationException(error.ToString());
            if ((bool?)reply?["updated"] != true || (string?)reply?["version"] != version)
                throw new InvalidOperationException($"PyAppify 未确认更新到 {version}。");
        }
        finally
        {
            File.Delete(response);
        }
    }

    // A launcher can stay open after the operation, or exit immediately after forwarding it.
    // The response file is created before its JSON is completely written.
    private static async Task<JsonNode> WaitForResponseAsync(Process process, string path)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromMinutes(10))
        {
            if (File.Exists(path))
            {
                try
                {
                    if (JsonNode.Parse(await File.ReadAllTextAsync(path).ConfigureAwait(false)) is { } reply)
                        return reply;
                }
                catch (IOException) { }
                catch (JsonException) { }
            }
            else if (process.HasExited && process.ExitCode != 0)
                throw new InvalidOperationException($"PyAppify 更新失败 ({process.ExitCode})。");
            await Task.Delay(150).ConfigureAwait(false);
        }
        throw new TimeoutException("等待 PyAppify 更新结果超时。");
    }

    private static void CheckExit(ProcessResult result)
    {
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"PyAppify 更新失败 ({result.ExitCode}): {GitCli.LastLines(result.CombinedOutput)}");
    }
}
