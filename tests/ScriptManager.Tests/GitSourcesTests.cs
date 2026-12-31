using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class GitSourcesTests : IDisposable
{
    private readonly string _tempRoot;

    public GitSourcesTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ScriptManagerTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void ParseProfile_ReadsFirstProfile_IgnoringCommentsAndOtherProfiles()
    {
        const string yml = """
            name: "ok-ww"
            uac: true
            profiles:
              - name: "China"
                git_url: "https://cnb.cool/ok-oldking/ok-ww-update2.git"
                main_script: "main.py"   # the entry point
                requires_python: "3.12"
                requirements: "requirements.txt"
                pip_args: "--no-deps"
                admin: true
              - name: "Global"
                main_script: "other.py"
            """;

        var profile = GitCheckoutService.ParseProfile(yml, hasDefaultRequirements: false);

        Assert.Equal("main.py", profile.MainScript);
        Assert.Equal("requirements.txt", profile.Requirements);
        Assert.Equal("--no-deps", profile.PipArgs);
        Assert.Equal("3.12", profile.RequiresPython);
        Assert.True(profile.Admin);
    }

    [Fact]
    public void ParseProfile_DefaultsWithoutPyAppifyYml()
    {
        var withReqs = GitCheckoutService.ParseProfile(null, hasDefaultRequirements: true);
        var without = GitCheckoutService.ParseProfile(null, hasDefaultRequirements: false);

        Assert.Equal("main.py", withReqs.MainScript);
        Assert.Equal("requirements.txt", withReqs.Requirements);
        Assert.Equal(string.Empty, without.Requirements);
        Assert.Null(without.RequiresPython);
    }

    [Fact]
    public void NewestReleaseTag_IgnoresPrereleasesAndSortsNumerically()
    {
        var tags = new[] { "v3.8.9", "v3.8.18", "v3.8.19-beta.1", "v3.8.2", "nightly", "v3.10.0-rc" };
        Assert.Equal("v3.8.18", GitCheckoutService.NewestReleaseTag(tags));
        Assert.Null(GitCheckoutService.NewestReleaseTag(new[] { "latest", "v1.0-beta" }));
    }

    [Fact]
    public void ValidateGitCheckout_RequiresGitAndMainScript()
    {
        var notGit = Directory.CreateDirectory(Path.Combine(_tempRoot, "plain")).FullName;
        var noMain = Directory.CreateDirectory(Path.Combine(_tempRoot, "nomain", ".git")).Parent!.FullName;
        var good = Directory.CreateDirectory(Path.Combine(_tempRoot, "good", ".git")).Parent!.FullName;
        File.WriteAllText(Path.Combine(good, "main.py"), "");

        Assert.NotNull(ManifestService.ValidateGitCheckout(notGit));
        Assert.NotNull(ManifestService.ValidateGitCheckout(noMain));
        Assert.Null(ManifestService.ValidateGitCheckout(good));
    }

    [Fact]
    public void EffectiveManifest_GitCheckout_RunsMainScriptWithVenvPython()
    {
        var checkout = Directory.CreateDirectory(Path.Combine(_tempRoot, "clone", ".git")).Parent!.FullName;
        File.WriteAllText(Path.Combine(checkout, GitCheckoutService.PyAppifyYml),
            "profiles:\n  - name: a\n    main_script: \"app.py\"\n");
        var catalog = new ScriptManifest { Id = "okww", Name = "OK-WW", Executable = "ok-ww.cmd", InstallDirectory = "installed/okww" };

        var effective = ManifestService.CreateEffectiveManifest(catalog, DownloadSourceType.GitCheckout, checkout);

        Assert.Equal(DownloadSourceType.GitCheckout, effective.Source.Type);
        Assert.Equal(checkout, effective.InstallDirectory);
        Assert.Equal(Path.Combine(checkout, ".venv", "Scripts", "python.exe"), effective.Executable);
        Assert.Equal("-X utf8 -u \"app.py\"", effective.Arguments);
        Assert.Equal("ok-ww.cmd", catalog.Executable);
    }

    [Fact]
    public void PyAppify_FindsAppAndInheritsProfileKeysFromFirst()
    {
        var appDir = Path.Combine(_tempRoot, "install", "data", "apps", "ok-ww");
        Directory.CreateDirectory(Path.Combine(appDir, "working"));
        File.WriteAllText(Path.Combine(appDir, "app.json"), """
            {
              "current_version": "v3.8.17",
              "current_profile": "Global",
              "profiles": [
                { "name": "China", "git_url": "https://cnb.cool/x.git", "requirements": "requirements.txt", "pip_args": "--no-deps" },
                { "name": "Global", "git_url": "https://github.com/x.git", "requirements": "", "pip_args": "" }
              ]
            }
            """);

        var app = PyAppifyUpdateService.FindApp(Path.Combine(_tempRoot, "install"));
        Assert.NotNull(app);
        Assert.Equal("ok-ww", app!.Name);

        var info = PyAppifyUpdateService.ReadAppJson(app);
        Assert.Equal("v3.8.17", info.CurrentVersion);
        Assert.Equal("Global", info.Profile.Name);
        Assert.Equal("https://github.com/x.git", info.Profile.GitUrl);
        Assert.Equal("requirements.txt", info.Profile.Requirements);
        Assert.Equal("--no-deps", info.Profile.PipArgs);
    }

    [Fact]
    public void PyAppify_NoAppInPlainInstall()
    {
        Assert.Null(PyAppifyUpdateService.FindApp(_tempRoot));
    }

    [Fact]
    public void Manifest_CannotListGitCheckoutAsDownloadSource()
    {
        Assert.NotNull(ManifestService.ValidateSource(new DownloadSource { Type = DownloadSourceType.GitCheckout }));
    }

    private sealed class GitTheoryAttribute : TheoryAttribute
    {
        public GitTheoryAttribute()
        {
            if (!GitCli.IsAvailable()) Skip = "Requires Git for Windows.";
        }
    }

    [GitTheory]
    [InlineData(false, "ok")]
    [InlineData(true, "ok")]
    [InlineData(false, "restore")]
    [InlineData(true, "restore")]
    [InlineData(false, "lock")]
    [InlineData(true, "lock")]
    [InlineData(false, "cancel")]
    [InlineData(true, "cancel-lock")]
    [InlineData(false, "staged")]
    [InlineData(false, "switched")]
    [InlineData(false, "compete")]
    [InlineData(false, "ignored")]
    [InlineData(true, "ignored")]
    [InlineData(false, "requirements")]
    [InlineData(false, "interrupted")]
    [InlineData(false, "late-stall")]
    [InlineData(true, "late-stall")]
    [InlineData(false, "late-stall-unchanged")]
    [InlineData(false, "late-stall-module")]
    [InlineData(false, "late-stall-disabled")]
    [InlineData(false, "late-stall-filtered")]
    [InlineData(false, "late-stall-none")]
    [InlineData(false, "disabled")]
    public async Task GitUpdate_ReportsOnlyVerifiedRecovery(bool detached, string scenario)
    {
        // Two local snapshots. No clone, fetch, credentials, Python execution or package downloads.
        var dir = Directory.CreateDirectory(Path.Combine(_tempRoot, "checkout")).FullName;
        string At(string file) => Path.Combine(dir, file);
        Task<string> Git(params string[] args) => GitCli.CheckedAsync(dir, args);
        await Git("init", "--quiet", "--template=", "--initial-branch=qa");
        await Git("config", "core.hooksPath", ".git/no-hooks");
        await Git("config", "user.name", "Fixture");
        await Git("config", "user.email", "fixture@example.invalid");
        File.WriteAllText(At("main.py"), "old\n");
        File.WriteAllText(At("local.txt"), "old copy\n");
        var stalled = scenario.StartsWith("late-stall", StringComparison.Ordinal);
        var link = scenario is "late-stall-module" or "late-stall-disabled" or "late-stall-filtered" or "late-stall-none" or "disabled";
        if (stalled)
        {
            File.WriteAllText(At("requirements.txt"), "fixture==1.0\n");
            await Git("add", "-f", "requirements.txt");
        }
        await Git("add", "-f", "main.py", "local.txt");
        await Git("commit", "--quiet", "--no-gpg-sign", "-m", "old");
        var old = await Git("rev-parse", "HEAD");
        File.WriteAllText(At("main.py"), "new\n");
        File.Delete(At("local.txt"));
        File.WriteAllText(At(".gitmodules"), scenario == "interrupted" ? "[submodule \"dep\"]\n\tpath = dep\n" : "");
        if (link)
        {
            File.WriteAllText(At(".gitmodules"), "[submodule \"child\"]\n\tpath = dep space\n");
            if (scenario.EndsWith("disabled")) await Git("config", "submodule.child.active", "false");
            if (scenario.EndsWith("none")) await Git("config", "submodule.child.update", "none");
            if (scenario.EndsWith("filtered"))
            {
                await Git("config", "--add", "submodule.active", ".");
                await Git("config", "--add", "submodule.active", ":(exclude)dep space");
            }
        }
        if (scenario == "late-stall")
            File.WriteAllText(At("requirements.txt"), "fixture==2.0\n");
        if (scenario == "requirements")
            File.WriteAllText(At("pyappify.yml"), "profiles:\n  - requirements: missing.txt\n");
        await Git("add", "-f", "-A");
        if (scenario == "interrupted" || link)
            await Git("update-index", "--add", "--cacheinfo", $"160000,{old}," + (link ? "dep space" : "dep"));
        await Git("commit", "--quiet", "--no-gpg-sign", "-m", "new");
        var next = await Git("rev-parse", "HEAD");
        await Git("update-ref", "refs/tags/v2.0", next);
        if (detached) await Git("checkout", "-q", "--detach", old);
        else
        {
            await Git("remote", "add", "origin", ".");
            await Git("update-ref", "refs/remotes/origin/qa", next);
            await Git("branch", "--set-upstream-to=origin/qa");
            await Git("reset", "--keep", old);
        }

        Directory.CreateDirectory(At(".venv/Scripts"));
        File.WriteAllText(At(".venv/Scripts/python.exe"), "");
        File.WriteAllText(At("notes.txt"), "user notes");
        string? competing = null;
        if (scenario == "compete")
        {
            var tree = await Git("rev-parse", "HEAD^{tree}");
            competing = await Git("commit-tree", tree, "-p", next, "-m", "another writer");
            Directory.CreateDirectory(At(".git/no-hooks"));
            File.WriteAllText(At(".git/no-hooks/post-checkout"),
                $"#!/bin/sh\ngit update-ref refs/heads/qa {competing} {next}\n");
        }
        using var cts = new CancellationTokenSource();
        using var logs = new LogHubService(new AppPaths(_tempRoot));
        var progress = new InlineProgress(report =>
        {
            if (report.Percentage != 35 || scenario is "ok" or "requirements" or "disabled") return;
            if (scenario.EndsWith("lock") || scenario == "interrupted")
                File.WriteAllText(At(".git/index.lock"), "other writer");
            if (scenario == "interrupted") return; // The submodule has no URL; setup fails after switching commits.
            if (scenario == "staged")
            {
                File.WriteAllText(At("main.py"), "user edit");
                Git("add", "main.py").GetAwaiter().GetResult();
            }
            if (scenario == "switched") Git("checkout", "-q", "-b", "other").GetAwaiter().GetResult();
            if (scenario == "ignored")
            {
                Directory.CreateDirectory(At(".git/info"));
                File.WriteAllText(At(".git/info/exclude"), "local.txt\n");
                File.WriteAllText(At("local.txt"), "user file");
            }
            if (scenario.StartsWith("cancel")) cts.Cancel();
            cts.Token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Dependency sync failed");
        });

        var manifest = new ScriptManifest { Id = "fixture", InstallDirectory = dir };
        var service = new GitCheckoutService(logs);
        if (stalled) service = service.ForQueueUpdates(new StallAfterSwitch());
        var error = await Record.ExceptionAsync(() => service.UpdateAsync(
            manifest, new ReleaseInfo { TagName = "v2.0" }, progress, cts.Token));
        Assert.Equal("user notes", File.ReadAllText(At("notes.txt")));
        Assert.Equal(scenario is "restore" or "cancel" or "requirements" or "compete" ? old : next, await Git("rev-parse", "HEAD"));
        Assert.Equal(scenario.StartsWith("cancel"), error is OperationCanceledException);
        Assert.Equal(scenario is "ok" or "disabled", error is null);
        Assert.Equal(scenario is not ("restore" or "cancel" or "requirements" or "ok" or "disabled"),
            error is GitCheckoutRecoveryException || error?.InnerException is GitCheckoutRecoveryException);
        if (scenario is "lock" or "cancel-lock" or "staged" or "switched" or "ignored" or "compete")
        {
            Assert.Contains(Loc.Get("Git_RecoveryUnconfirmed"), error!.Message);
            Assert.DoesNotContain(Loc.Format("Git_PreviousCommit", old[..12]), error.Message);
        }
        if (scenario is "restore" or "requirements")
            Assert.Contains(Loc.Format("Git_PreviousCommit", old[..12]), error!.Message);
        if (scenario == "requirements") Assert.DoesNotContain(Loc.Get("Git_CheckDependencies"), error!.Message);
        if (competing is not null)
        {
            Assert.Empty(await Git("branch", "--show-current"));
            Assert.Equal(competing, await Git("rev-parse", "refs/heads/qa"));
        }
        var recovery = error as GitCheckoutRecoveryException ?? error?.InnerException as GitCheckoutRecoveryException;
        if (scenario == "interrupted")
        {
            var repair = Assert.IsType<GitRepair>(recovery?.Repair);
            Assert.True(repair.Submodules);
            Assert.True(repair.ModuleUpdateStarted);
            Assert.False(repair.Dependencies);
            Assert.Equal(GitCheckoutService.SourceId(dir), repair.Source);
            Assert.Equal("other writer", File.ReadAllText(At(".git/index.lock")));
        }
        else if (scenario == "late-stall-module")
        {
            var repair = Assert.IsType<GitRepair>(recovery?.Repair);
            Assert.True(repair.Submodules);
            Assert.False(repair.ModuleUpdateStarted);
            Assert.False(repair.Dependencies);
        }
        else if (scenario == "late-stall")
        {
            Assert.IsType<QueueInstallStalledException>(recovery?.InnerException);
            var repair = Assert.IsType<GitRepair>(recovery?.Repair);
            Assert.Equal(GitCheckoutService.SourceId(dir), repair.Source);
            Assert.True(repair.Dependencies);
            Assert.False(repair.Submodules);
            Assert.False(repair.EnvironmentTouched);
        }
        else Assert.Null(recovery?.Repair);
        if (scenario.EndsWith("disabled"))
            Assert.Equal("false", await Git("config", "--get", "submodule.child.active"));
        if (scenario == "staged") Assert.Equal("user edit", await Git("show", ":main.py"));
        if (scenario == "switched") Assert.Equal("other", await Git("branch", "--show-current"));
        if (scenario == "ignored") Assert.Equal("user file", File.ReadAllText(At("local.txt")));
        if (scenario.EndsWith("lock")) Assert.Equal("other writer", File.ReadAllText(At(".git/index.lock")));
    }

    // HEAD has moved, but the caller has not received the command result yet.
    private sealed class StallAfterSwitch : IQueueInstallProcess
    {
        private readonly ScriptManager.Win32.QueueInstallProcess _inner = new();
        public IQueueInstallProcess ForInstallation(int? timeoutMinutes) => this;
        public IQueueInstallProcess ForExternalTimeout() => _inner.ForExternalTimeout();

        public async Task<ProcessResult> RunAsync(System.Diagnostics.ProcessStartInfo start, Action<string>? onLine, CancellationToken stop)
        {
            var result = await _inner.RunAsync(start, onLine, stop);
            if (result.ExitCode == 0 && (start.ArgumentList.Contains("merge") || start.ArgumentList.Contains("checkout")))
                throw new QueueInstallStalledException();
            return result;
        }
    }

    [GitTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task GitUpdate_VerifiesIgnoredSubmodulesAfterPartialUpdate(bool failSecond, bool nested)
    {
        var dir = Path.Combine(_tempRoot, "checkout");
        async Task Init(string path)
        {
            Directory.CreateDirectory(path);
            await GitCli.CheckedAsync(path, ["init", "-q", "--template=", "--initial-branch=qa"]);
            await GitCli.CheckedAsync(path, ["config", "core.hooksPath", ".git/no-hooks"]);
            await GitCli.CheckedAsync(path, ["config", "submodule.recurse", "false"]);
            await GitCli.CheckedAsync(path, ["config", "user.name", "Fixture"]);
            await GitCli.CheckedAsync(path, ["config", "user.email", "fixture@example.invalid"]);
        }
        async Task<string> Commit(string path, string label)
        {
            File.WriteAllText(Path.Combine(path, "main.py"), label + "\n");
            await GitCli.CheckedAsync(path, ["add", "-f", "main.py"]);
            await GitCli.CheckedAsync(path, ["commit", "-q", "--no-gpg-sign", "-m", label]);
            return await GitCli.CheckedAsync(path, ["rev-parse", "HEAD"]);
        }

        async Task AddLink(string parent, string name, string revision)
        {
            Task<string> Git(params string[] args) => GitCli.CheckedAsync(parent, args);
            await Git("config", "-f", ".gitmodules", $"submodule.{name}.path", name);
            await Git("config", "-f", ".gitmodules", $"submodule.{name}.url", "./" + name);
            await Git("config", $"submodule.{name}.url", "./" + name);
            await Git("config", $"submodule.{name}.ignore", "all");
            await Git("add", "-f", ".gitmodules");
            await Git("update-index", "--add", "--cacheinfo", "160000", revision, name);
        }

        await Init(dir);
        var container = nested ? Path.Combine(dir, "wrapper") : dir;
        if (nested) await Init(container);
        // Both commits already exist locally. The failed checkout needs no fetch or network.
        var links = new List<(string Path, string Old, string Next)>();
        foreach (var name in new[] { "a first", "b" })
        {
            var path = Path.Combine(container, name);
            await Init(path);
            var before = await Commit(path, "before");
            var after = await Commit(path, "after");
            await GitCli.CheckedAsync(path, ["checkout", "-q", "--detach", before]);
            await AddLink(container, name, before);
            links.Add((path, before, after));
        }
        if (!failSecond)
        {
            // An intentionally uninitialized module is not a mismatched checkout.
            await AddLink(container, "unused", links[0].Old);
            await GitCli.CheckedAsync(container, ["config", "submodule.unused.update", "none"]);
        }
        var old = await Commit(container, "old");
        foreach (var link in links)
            await GitCli.CheckedAsync(container, ["update-index", "--cacheinfo", "160000", link.Next, Path.GetFileName(link.Path)]);
        var next = await Commit(container, "new");
        if (nested)
        {
            await GitCli.CheckedAsync(container, ["checkout", "-q", "--detach", old]);
            await AddLink(dir, "wrapper", old);
            old = await Commit(dir, "original");
            await GitCli.CheckedAsync(dir, ["update-index", "--cacheinfo", "160000", next, "wrapper"]);
            next = await Commit(dir, "updated");
        }
        await GitCli.CheckedAsync(dir, ["update-ref", "refs/tags/v2.0", next]);
        await GitCli.CheckedAsync(dir, ["checkout", "-q", "--detach", old]);
        File.WriteAllText(Path.Combine(links[0].Path, "notes.txt"), "untracked");
        var venv = Directory.CreateDirectory(Path.Combine(dir, ".venv", "Scripts"));
        File.WriteAllText(Path.Combine(venv.FullName, "python.exe"), "");
        var indexLock = Path.Combine(links[1].Path, ".git", "index.lock");
        if (failSecond) File.WriteAllText(indexLock, "other writer");

        using var logs = new LogHubService(new AppPaths(_tempRoot));
        var service = new GitCheckoutService(logs);
        var manifest = new ScriptManifest
        {
            Id = "fixture", InstallDirectory = dir, Source = new DownloadSource { Type = DownloadSourceType.GitCheckout }
        };
        var error = await Record.ExceptionAsync(() => service.UpdateAsync(
            manifest, new ReleaseInfo { TagName = "v2.0" }, null, CancellationToken.None));

        Assert.Equal(links[0].Next, await GitCli.CheckedAsync(links[0].Path, ["rev-parse", "HEAD"]));
        Assert.Equal(failSecond ? links[1].Old : links[1].Next,
            await GitCli.CheckedAsync(links[1].Path, ["rev-parse", "HEAD"]));
        Assert.Equal("untracked", File.ReadAllText(Path.Combine(links[0].Path, "notes.txt")));
        Assert.Empty(await GitCli.CheckedAsync(dir, ["status", "--porcelain", "--untracked-files=no"]));
        if (failSecond)
        {
            Assert.Equal("other writer", File.ReadAllText(indexLock));
            var failure = Assert.IsType<GitCheckoutRecoveryException>(error);
            var pending = Assert.IsType<GitRepair>(failure.Repair);
            Assert.True(pending.Submodules && pending.ModuleUpdateStarted);
            var repair = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RepairAsync(manifest, pending, false, null, CancellationToken.None));
            Assert.Equal(Loc.Get("Git_RepairModules"), repair.Message);
            Assert.Equal(links[1].Old, await GitCli.CheckedAsync(links[1].Path, ["rev-parse", "HEAD"]));
            Assert.Contains(Loc.Get("Git_RecoveryUnconfirmed"), error.Message);
            Assert.DoesNotContain(Loc.Format("Git_PreviousCommit", old[..12]), error.Message);
        }
        else
        {
            Assert.Null(error);
            Assert.False(GitCheckoutService.IsGitCheckout(Path.Combine(container, "unused")));
        }
        Assert.Equal(next, await GitCli.CheckedAsync(dir, ["rev-parse", "HEAD"]));
    }

    private sealed class InlineProgress(Action<InstallProgressReport> report) : IProgress<InstallProgressReport>
    {
        public void Report(InstallProgressReport value) => report(value);
    }

    public void Dispose()
    {
        try
        {
            // Git marks loose objects read-only on Windows.
            foreach (var file in Directory.EnumerateFiles(_tempRoot, "*", SearchOption.AllDirectories))
                if ((File.GetAttributes(file) & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch { }
    }
}
