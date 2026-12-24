using ScriptManager.App.ViewModels;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class March7thAssistantTests : IDisposable
{
    private readonly string _tempRoot;

    public March7thAssistantTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ScriptManagerTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    private IReadOnlyList<ScriptManifest> LoadCatalog()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var paths = new AppPaths(_tempRoot);
        paths.EnsureDirectoriesExist();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(repoRoot, "scripts"), "*.json"))
            File.Copy(file, Path.Combine(paths.ScriptsDirectory, Path.GetFileName(file)), overwrite: true);

        var result = new ManifestService(paths).LoadAll();
        Assert.Empty(result.Errors);
        return result.Manifests;
    }

    [Fact]
    public void M7a_OffersMirrorChyanThenGitHubFullPackage()
    {
        var m7a = LoadCatalog().Single(m => m.Id == "m7a");

        var sources = m7a.GetDownloadSources();
        Assert.Equal(new[] { DownloadSourceType.MirrorChyan, DownloadSourceType.GitHubRelease }, sources.Select(s => s.Type));
        Assert.Equal("March7thAssistant", sources[0].ResourceId);
        Assert.True(m7a.SupportsChildSession);
        Assert.Equal(ExecutionSessionMode.ChildSession, m7a.DefaultSessionMode);

        // The GitHub release also ships update.7z (a partial package) and an Android apk: pick the full 7z.
        var assets = new List<GitHubReleaseService.GitHubAssetDto>
        {
            new() { Name = "update.7z" },
            new() { Name = "March7thAssistant_full_android.apk" },
            new() { Name = "March7thAssistant_full.zip" },
            new() { Name = "March7thAssistant_full.7z" }
        };
        Assert.Equal("March7thAssistant_full.7z", GitHubReleaseService.SelectBestAsset(assets, sources[1].AssetPattern)!.Name);
    }

    [Fact]
    public void M7a_StartOpensGui_QueueRunsFullRunWithoutWaitingForEnter()
    {
        var m7a = LoadCatalog().Single(m => m.Id == "m7a");

        Assert.Equal("March7th Launcher.exe", m7a.Executable);

        var queued = ManifestService.CreateQueueRunManifest(m7a);
        Assert.Equal("m7a", queued.Id);
        Assert.Equal("March7th Assistant.exe", queued.Executable);
        // Close the game and M7A after the run, whatever after_finish says in the user's M7A config
        // (Shutdown/Sleep would cut the queue short, Loop would never exit).
        Assert.Equal("main --non-interactive --after-finish Exit", queued.Arguments);
        Assert.Equal("March7th Launcher.exe", m7a.Executable); // catalog manifest unchanged
    }

    [Fact]
    public void IncompleteUnicodeInCliJsonDoesNotEscapeTheTaskOrAccountPicker()
    {
        Assert.Empty(March7thTaskService.ParseTasks("""[{"id":"daily","name":"\ud800"}]"""));
        Assert.Empty(March7thTaskService.ParseTasks("""[{"id":"daily","name":"\ud800"""));
        Assert.Null(March7thTaskService.ParseAccounts("""{"accounts":{"list":[{"uid":"123456789","name":"\ud800"}]}}"""));
        Assert.Equal("😀", Assert.Single(March7thTaskService.ParseTasks("""[{"id":"daily","name":"\ud83d\ude00"}]""")).Name);
    }

    [Fact]
    public void TaskList_PreservesCliLabelsAndOrder_RejectsInvalidAndDuplicateIds()
    {
        var tasks = March7thTaskService.ParseTasks("""
            [{"id":"main","name":"\u5b8c\u6574\u8fd0\u884c"},
             {"id":"power","name":"清体力"},
             {"id":"power","name":"Duplicate"},
             {"id":"--help","name":"switch"},
             {"id":"daily --force","name":"extra arguments"},
             {"id":"new_task","name":"New task"},null,{"id":1,"name":"bad"},{"id":"bad"}]
            """);
        Assert.Equal(new[] { "main", "power", "new_task" }, tasks.Select(t => t.Id));
        Assert.Equal("完整运行", tasks[0].Name);
        Assert.Equal("清体力", tasks[1].Name);
        Assert.Empty(March7thTaskService.ParseTasks("invalid json"));
        Assert.Empty(March7thTaskService.ParseTasks("{}"));
        Assert.Throws<ArgumentException>(() => March7thQueueArguments.WithTask("main", "power --force"));
    }

    [Fact]
    public async Task TaskPicker_RestoresById_AndUsesTheSameCliForManualAndQueuedTasks()
    {
        var manifest = LoadCatalog().Single(m => m.Id == "m7a");
        var paths = new AppPaths(_tempRoot);
        Directory.CreateDirectory(paths.ResolveInstallDirectory(manifest));
        File.WriteAllText(paths.ResolveExecutablePath(manifest), "");
        var item = new ScriptItemViewModel(manifest, new InstalledScriptState { QueueTask = "" }, paths);
        Assert.True(item.IsInQueue);
        Assert.True(item.ShowTaskPicker);
        Assert.Equal("main", item.March7thTaskId);

        item.SetMarch7thTasks([new("power", "清体力"), new("main", "完整运行")]);
        Assert.Equal("完整运行", item.SelectedQueueTaskOption!.Label);
        item.SelectedQueueTaskOption = item.QueueTaskOptions.Single(x => x.March7thTaskId == "power");
        Assert.Equal("power", item.QueueTaskStateValue);
        Assert.False(item.ShowResolution);
        Assert.Null(item.QueueInstance);
        Assert.Null(item.QueueTask);
        item.IsQueueEnabled = false;
        item.RefreshLocalization();

        var store = new StateStoreService(paths);
        var list = new ScriptsViewModel(paths, new ManifestService(paths), store, new AppState(),
            new QueueViewModel(new PowerCountdownViewModel()));
        await list.SaveScriptStateAsync(item);
        var restored = new ScriptItemViewModel(manifest, store.Load().Scripts[item.Id], paths);
        Assert.False(restored.IsInQueue);
        Assert.Equal("清体力", restored.March7thTaskLabel);
        Assert.Equal("power", restored.RunTaskStateValue);
        restored.SetMarch7thTasks([new("main", "Full run"), new("power", "Spend power")]);
        Assert.Equal("Spend power", restored.March7thTaskLabel);
        Assert.Equal("power", restored.QueueTaskName);
        var run = ManifestService.CreateQueueRunManifest(manifest, restored.March7thTaskId);
        Assert.Equal("March7th Assistant.exe", run.Executable);
        Assert.Equal("power --non-interactive --after-finish Exit", paths.ResolveLaunch(run).Arguments);
        Assert.Equal("March7th Launcher.exe", manifest.Executable);
        Assert.Empty(paths.ResolveLaunch(manifest).Arguments);

        restored.IsQueueEnabled = true;
        list.Scripts.Add(restored);
        var legacy = new RunHistoryItem { ScriptId = item.Id, Status = RunHistoryItemStatus.Succeeded };
        list.ApplyDailyRunStatus(new Dictionary<string, RunHistoryItem>(),
            new Dictionary<string, RunHistoryItem> { [item.Id] = legacy });
        Assert.False(restored.IsQueueCompleted);

        // No m7a.exe or a removed task must never turn "power" into an unattended full run.
        await restored.RefreshMarch7thTasksAsync();
        Assert.False(restored.HasValidTask);
        Assert.Equal("power", restored.QueueTaskStateValue);
        restored.SetMarch7thTasks([new("main", "Full run"), new("daily", "Daily")]);
        Assert.False(restored.HasValidTask);
        restored.SetMarch7thTasks([new("main", "Full run"), new("power", "Spend power")]);
        Assert.True(restored.HasValidTask);
        Assert.Equal("power", restored.March7thTaskId);
    }

    [Fact]
    public void AccountStatus_ReadsOnlyDistinctNumericSelectors()
    {
        var status = March7thTaskService.ParseAccounts("""
            {"accounts":{"enabled":true,"effective":true,"list":[
              {"uid":"123456789","name":"Main","rotate":true},
              {"uid":123456789,"name":"Duplicate"},
              {"uid":123456780,"name":"Main","rotate":false},
              {"uid":"all"},{"uid":"123 --other"},{"uid":null},null]}}
            """);
        Assert.NotNull(status);
        Assert.True(status.Enabled && status.Effective);
        Assert.Equal(new[] { "123456789", "123456780" }, status.Accounts.Select(a => a.Uid));
        Assert.True(status.Accounts[0].Rotate);
        Assert.False(status.Accounts[1].Rotate);
        Assert.Null(March7thTaskService.ParseAccounts("invalid"));
        Assert.Null(March7thTaskService.ParseAccounts("{}"));
        Assert.Null(March7thTaskService.ParseAccounts("""{"accounts":{"unavailable":true,"list":[]}}"""));
    }

    [Fact]
    public async Task AccountPicker_PersistsUidRevalidatesAndSeparatesQueueCompletion()
    {
        var manifest = LoadCatalog().Single(m => m.Id == "m7a");
        var paths = new AppPaths(_tempRoot);
        Directory.CreateDirectory(paths.ResolveInstallDirectory(manifest));
        File.WriteAllText(paths.ResolveExecutablePath(manifest), "");
        var item = new ScriptItemViewModel(manifest, new InstalledScriptState { QueueTask = "" }, paths);
        Assert.True(item.ShowMarch7thAccounts);
        Assert.Null(item.March7thAccount);
        Assert.Equal(new string?[] { null, "current", "all" }, item.March7thAccountOptions.Select(a => a.Value));
        var accounts = new March7thAccountStatus(true, true,
            [new("123456789", "Main", true), new("123456780", "Main", false)]);
        item.SetMarch7thAccounts(accounts);
        item.SelectedMarch7thAccount = item.March7thAccountOptions.Single(a => a.Value == "123456780");
        Assert.Contains("Main", item.SelectedMarch7thAccount!.Label);
        Assert.DoesNotContain("123456780", item.SelectedMarch7thAccount.Label);
        item.RefreshLocalization();
        Assert.Equal("123456780", item.March7thAccount);
        Assert.True(item.HasValidTask);
        var store = new StateStoreService(paths);
        var list = new ScriptsViewModel(paths, new ManifestService(paths), store, new AppState(),
            new QueueViewModel(new PowerCountdownViewModel()));
        await list.SaveScriptStateAsync(item);
        var restored = new ScriptItemViewModel(manifest, store.Load().Scripts[item.Id], paths);
        Assert.Equal(item.March7thAccount, restored.March7thAccount);
        Assert.Equal("123456780", restored.SelectedMarch7thAccount!.Value);
        await restored.RefreshMarch7thAccountsAsync(); // No CLI in this temporary install.
        Assert.False(restored.HasValidTask);
        restored.SetMarch7thAccounts(accounts with { Accounts = [accounts.Accounts[0]] });
        Assert.False(restored.HasValidTask);
        Assert.Equal("123456780", restored.March7thAccount);
        restored.SetMarch7thAccounts(accounts);
        Assert.True(restored.HasValidTask);
        var run = ManifestService.CreateQueueRunManifest(manifest, restored.March7thTaskId,
            march7thAccount: restored.March7thAccount);
        var launch = paths.ResolveLaunch(run);
        Assert.Equal("main --non-interactive --after-finish Exit --account 123456780", launch.Arguments);
        Assert.DoesNotContain("123456780", launch.DisplayArguments);
        Assert.Empty(paths.ResolveLaunch(manifest).Arguments);
        Assert.NotEqual(restored.March7thAccount, restored.March7thAccountKey);

        list.Scripts.Add(restored);
        var queued = new RunHistoryItem
        {
            ScriptId = item.Id, TaskName = restored.QueueTaskName,
            March7thAccountKey = restored.March7thAccountKey, Status = RunHistoryItemStatus.Succeeded
        };
        void Apply() => list.ApplyDailyRunStatus(new Dictionary<string, RunHistoryItem>(),
            new Dictionary<string, RunHistoryItem> { [item.Id] = queued });
        Apply();
        Assert.True(restored.IsQueueCompleted);
        restored.SelectedMarch7thAccount = restored.March7thAccountOptions.Single(a => a.Value == "all");
        Assert.False(restored.IsQueueCompleted);
        Apply();
        Assert.False(restored.IsQueueCompleted);
        Assert.True(restored.HasValidTask);
    }

    [Fact]
    public void RotateAll_RequiresSupportedTaskEffectiveStatusAndParticipatingAccounts()
    {
        var manifest = LoadCatalog().Single(m => m.Id == "m7a");
        var item = new ScriptItemViewModel(manifest, new InstalledScriptState { March7thAccount = "all" }, new AppPaths(_tempRoot));
        var accounts = new March7thAccountStatus(true, true, [new("123456789", "Main", true)]);
        item.SetMarch7thAccounts(accounts with { Enabled = false });
        Assert.False(item.HasValidTask);
        item.SetMarch7thAccounts(accounts with { Effective = false });
        Assert.False(item.HasValidTask);
        item.SetMarch7thAccounts(accounts with { Accounts = [new("123456789", "Main", false)] });
        Assert.False(item.HasValidTask);
        item.SetMarch7thAccounts(accounts);
        item.SetMarch7thTasks([new("main", "Full run"), new("game", "Game"), new("daily", "Daily")]);
        item.SelectedQueueTaskOption = item.QueueTaskOptions.Single(t => t.March7thTaskId == "game");
        Assert.False(item.HasValidTask);
        item.SelectedQueueTaskOption = item.QueueTaskOptions.Single(t => t.March7thTaskId == "daily");
        Assert.True(item.HasValidTask);
        var run = ManifestService.CreateQueueRunManifest(manifest, item.March7thTaskId, march7thAccount: item.March7thAccount);
        Assert.Equal("daily --non-interactive --after-finish Exit --account all", new AppPaths(_tempRoot).ResolveLaunch(run).Arguments);
        item.SetMarch7thAccounts(null);
        item.SelectedMarch7thAccount = item.March7thAccountOptions.Single(a => a.Value == "current");
        Assert.True(item.HasValidTask);
    }

    [Fact]
    public void QueueRunManifest_IsTheManifestItself_WhenNoQueueOverridesAreSet()
    {
        var manifest = new ScriptManifest { Id = "plain", Executable = "app.exe" };
        Assert.Same(manifest, ManifestService.CreateQueueRunManifest(manifest));
    }

    [Fact]
    public void OnlyOkScriptProjectsAreMarkedForSourceInstall()
    {
        var catalog = LoadCatalog();
        Assert.True(catalog.Single(m => m.Id == "okww").IsOkScript);
        Assert.False(catalog.Single(m => m.Id == "maa").IsOkScript);
        Assert.False(catalog.Single(m => m.Id == "m7a").IsOkScript);
        Assert.False(catalog.Single(m => m.Id == "bettergi").IsOkScript);
    }

    [Fact]
    public void BetterGi_OffersMirrorChyanThenGitHubArchive_AndRunsOneDragonInQueue()
    {
        var bgi = LoadCatalog().Single(m => m.Id == "bettergi");

        var sources = bgi.GetDownloadSources();
        Assert.Equal(new[] { DownloadSourceType.MirrorChyan, DownloadSourceType.GitHubRelease }, sources.Select(s => s.Type));
        Assert.Equal("BGI", sources[0].ResourceId);
        Assert.True(bgi.SupportsChildSession);
        Assert.Equal(ExecutionSessionMode.ChildSession, bgi.DefaultSessionMode);
        Assert.Equal("BetterGI.exe", bgi.Executable);
        Assert.Equal("YuanShen.exe", bgi.GameWindow?.Process);

        // GitHub release ships BetterGI.Install.*.exe and BetterGI_v*.7z: pick the portable 7z archive.
        var assets = new List<GitHubReleaseService.GitHubAssetDto>
        {
            new() { Name = "BetterGI.Install.0.67.0.exe" },
            new() { Name = "BetterGI_v0.67.0.7z" }
        };
        Assert.Equal("BetterGI_v0.67.0.7z", GitHubReleaseService.SelectBestAsset(assets, sources[1].AssetPattern)!.Name);

        var queued = ManifestService.CreateQueueRunManifest(bgi);
        Assert.Equal("bettergi", queued.Id);
        Assert.Equal("BetterGI.exe", queued.Executable);
        Assert.Equal("startOneDragon", queued.Arguments);
    }

    [Fact]
    public void LogLines_DropTerminalColourCodes()
    {
        Assert.Equal("2026-11-30 01:23:56,370 | ERROR | 首次使用请先打开图形界面",
            LogHubService.StripAnsi("2026-11-30 01:23:56,370 | \u001b[91mERROR\u001b[0m | 首次使用请先打开图形界面"));
        Assert.Equal("plain", LogHubService.StripAnsi("plain"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}
