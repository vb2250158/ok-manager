using System.Text.Json;
using ScriptManager.App.ViewModels;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class GitRepairTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory();
    private AppPaths Paths => new(_dir.FullName);
    private static GitRepair Pending => new(new string('A', 64), new string('B', 64), new string('C', 64), false, true, true);

    public void Dispose() => _dir.Delete(recursive: true);

    [Fact]
    public void SetupErrorsRetainCauseWithoutSourceOrCheckoutDetails()
    {
        var message = "pip: exit 1 in C:/fixture/.venv, see https://example.invalid/private and git@example.invalid:private";
        var safe = GitCheckoutService.SafeDiagnostic(message, @"C:\fixture");
        Assert.Equal("pip: exit 1 in [checkout]/.venv, see [URL] and [URL]", safe);
        Assert.Equal(@"[checkout]\\.venv", GitCheckoutService.SafeDiagnostic(@"C:\\fixture\\.venv", @"C:\fixture"));
    }

    [Fact]
    public void RepairReusesTheExistingActionWhenNoUpdateIsAvailable()
    {
        var manifest = new ScriptManifest
        {
            Id = "qa", Name = "qa", InstallDirectory = _dir.FullName,
            Source = new DownloadSource { Type = DownloadSourceType.GitCheckout }
        };
        var item = new ScriptManager.App.ViewModels.ScriptItemViewModel(manifest,
            new InstalledScriptState { ScriptId = manifest.Id }, Paths);
        item.IsInstalled = true;
        Assert.False(item.HasUpdate);
        Assert.False(item.ShowInstallButton);
        item.HasGitRepair = true;
        Assert.True(item.ShowInstallButton);
        Assert.NotEmpty(item.InstallButtonText);
        item.RunState = ScriptRunState.Running;
        Assert.False(item.ShowInstallButton);
        item.RunState = ScriptRunState.Error;
        Assert.True(item.ShowInstallButton);
        item.HasGitRepair = false;
        Assert.False(item.ShowInstallButton);
    }

    [Theory]
    [InlineData("QA-name == 1.0", true)]
    [InlineData("qa_name==1.0", true)]
    [InlineData("qa.name==1.0", true)]
    [InlineData("qa-name==1.0.0", true)]
    [InlineData("other==1.0\nqa-name==1.0", true)]
    [InlineData("qa-name==1.0; platform_system == 'Darwin'", false)]
    [InlineData("qa-name[extras]==1.0", false)]
    [InlineData("qa-name==1.0 # old", false)]
    [InlineData("# qa-name==1.0", false)]
    [InlineData("qa-name==1.0 \\\n --hash=sha256:abcd", false)]
    [InlineData("-r \\\nqa-name==1.0", false)]
    [InlineData("qa-name>=1.0", false)]
    [InlineData("other==1.0", false)]
    public void PinLossRequiresAnUninstallReceiptAndMissingMetadata(string declaration, bool supported)
    {
        var metadata = _dir.CreateSubdirectory("Lib/site-packages/qa_name-1.0.dist-info");
        var file = Path.Combine(metadata.FullName, "METADATA");
        File.WriteAllText(file, "Name: qa-name\nVersion: 1.0\n");
        var profile = GitCheckoutService.ParseProfile(null, true);
        var python = Path.Combine(_dir.FullName, "Scripts", "python.exe");
        var pins = new GitCheckoutService.PinnedPackages(python, profile, declaration);
        pins.Observe("Successfully uninstalled other-2.0");
        File.Move(file, file + ".saved");
        Assert.False(pins.LostPin());
        pins.Observe("  Successfully uninstalled qa-name-1.0");
        Assert.Equal(supported, pins.LostPin());
        File.Move(file + ".saved", file);
        Assert.False(pins.LostPin());
    }

    [Theory]
    [InlineData("1.0", "qa-name", "1.0", true)]
    [InlineData("1.0.0", "QA.Name", "1.0.0", true)]
    [InlineData("1", "qa_name", "1", true)]
    [InlineData("01.00.0.0.0", "qa-name", "01.00.0.0.0", true)]
    [InlineData("1.0+cpu", "qa-name", "1.0+cpu", true)]
    [InlineData("1.0.1", "qa-name", "1.0.1", false)]
    [InlineData("1.1.0", "qa-name", "1.1.0", false)]
    [InlineData("1.0rc1", "qa-name", "1.0rc1", false)]
    [InlineData("1.0.post1", "qa-name", "1.0.post1", false)]
    [InlineData("1.0.dev1", "qa-name", "1.0.dev1", false)]
    [InlineData("1.0+cpu", "qa-name", "1.0+gpu", false)]
    [InlineData("1.0", "qa-name-extra", "1.0", false)]
    [InlineData("1.0", "qa-name", "2.0", false)]
    public void RepairedNumericPinRequiresMatchingPackageDirectoryAndMetadata(string folderVersion,
        string metadataName, string metadataVersion, bool restored)
    {
        var site = _dir.CreateSubdirectory("Lib/site-packages");
        var info = site.CreateSubdirectory("qa_name-" + folderVersion + ".dist-info");
        File.WriteAllText(Path.Combine(info.FullName, "METADATA"), $"Name: {metadataName}\nVersion: {metadataVersion}\n");
        var other = site.CreateSubdirectory("qa_name_extra-1.0.0.dist-info");
        File.WriteAllText(Path.Combine(other.FullName, "METADATA"), "Name: qa-name-extra\nVersion: 1.0.0\n");
        var python = Path.Combine(_dir.FullName, "Scripts", "python.exe");
        var pins = new GitCheckoutService.PinnedPackages(python, GitCheckoutService.ParseProfile(null, true), "qa-name==1.0.0");
        Assert.Equal(restored, pins.Complete);
    }

    [Fact]
    public void MissingBeforeInstallationIsNotAnObservedLoss()
    {
        var python = Path.Combine(_dir.FullName, "Scripts", "python.exe");
        var pins = new GitCheckoutService.PinnedPackages(python, GitCheckoutService.ParseProfile(null, true), "qa-name==1.0");
        pins.Observe("Successfully uninstalled qa-name-1.0");
        Assert.False(pins.LostPin());
    }

    [Theory]
    [InlineData("shared")]
    [InlineData("failed-save")]
    [InlineData("changed-source")]
    [InlineData("both-sources")]
    [InlineData("last-card")]
    [InlineData("legacy")]
    public async Task RemovingACardPreservesPendingRepairsBySource(string scenario)
    {
        var path = _dir.CreateSubdirectory("checkout").FullName;
        var other = _dir.CreateSubdirectory("independent").FullName;
        Directory.CreateDirectory(Path.Combine(path, ".git"));
        Directory.CreateDirectory(Path.Combine(other, ".git"));
        var repair = Pending with { Source = GitCheckoutService.SourceId(path)! };
        var independent = Pending with { Source = GitCheckoutService.SourceId(other)! };
        var dir = scenario == "changed-source" ? other : path;
        var alias = Path.Combine(dir.ToUpperInvariant(), ".") + Path.DirectorySeparatorChar;
        var store = new StateStoreService(Paths);
        var state = new AppState();
        void Add(string id, string folder)
        {
            state.AddedProjectIds.Add(id);
            state.Scripts[id] = new InstalledScriptState
            {
                ScriptId = id, SourceType = DownloadSourceType.GitCheckout, LocalDirectory = folder
            };
        }
        Add("a", path);
        if (scenario != "last-card") Add("b", alias);
        Add("c", other);
        if (scenario != "legacy") state.RememberGitRepair(repair);
        if (scenario == "both-sources") state.RememberGitRepair(independent);
        await store.SaveAsync(state);
        var view = new ScriptsViewModel(Paths, new ManifestService(Paths), store, state, new QueueViewModel(null!), false)
        {
            ConfirmHandler = (_, _, _) => Task.FromResult(true)
        };
        view.ApplyManifests(new ManifestLoadResult(state.AddedProjectIds.Select(id =>
            new ScriptManifest { Id = id, Name = id, IsOkScript = true }).ToList(), []));
        using var blocker = scenario == "failed-save"
            ? File.Open(Paths.StateFilePath + ".tmp", FileMode.CreateNew, FileAccess.Write, FileShare.None) : null;
        await view.UninstallProjectCommand.ExecuteAsync(view.Scripts.Single(i => i.Id == "a"));
        if (scenario != "last-card")
            Assert.Equal(scenario is not ("legacy" or "changed-source"), view.Scripts.Single(i => i.Id == "b").HasGitRepair);
        Assert.Equal(scenario == "both-sources", view.Scripts.Single(i => i.Id == "c").HasGitRepair);
        var restored = new AppState();
        restored.CopyFrom(store.Load());
        foreach (var data in new[] { state, restored })
        {
            if (scenario == "failed-save")
            {
                Assert.Equal(["a", "b", "c"], data.AddedProjectIds);
                Assert.DoesNotContain("a", data.IgnoredDiscoveryIds);
            }
            else
            {
                Assert.Equal(scenario == "last-card" ? new[] { "c" } : ["b", "c"], data.AddedProjectIds);
                Assert.Contains("a", data.IgnoredDiscoveryIds);
                Assert.False(data.Scripts.ContainsKey("a"));
            }
            Assert.Equal(scenario == "legacy" ? null : repair, data.PendingGitRepairs?.GetValueOrDefault(repair.Source));
            Assert.Equal(scenario == "both-sources" ? independent : null, data.PendingGitRepairs?.GetValueOrDefault(independent.Source));
        }
    }

    [Fact]
    public void EmptyOrMismatchedRepairKeysCannotRequestRepair()
    {
        var state = JsonSerializer.Deserialize<AppState>("{}", ManifestService.JsonOptions)!;
        Assert.Null(state.PendingGitRepairs);
        Assert.DoesNotContain("PendingGitRepair", JsonSerializer.Serialize(state, ManifestService.JsonOptions));
        var json = JsonSerializer.Serialize(new
        {
            PendingGitRepairs = new Dictionary<string, GitRepair?>
            {
                [Pending.Previous] = Pending,
                [Pending.Source] = null
            }
        });
        var loaded = JsonSerializer.Deserialize<AppState>(json, ManifestService.JsonOptions)!;
        Assert.Null(loaded.PendingGitRepairs);
    }

    [Fact]
    public void ClearingAnEarlierFailureKeepsTheNewerOne()
    {
        var state = new AppState();
        state.RememberGitRepair(Pending);
        var latest = Pending with { Submodules = true, ModuleUpdateStarted = true };
        state.RememberGitRepair(latest);
        Assert.False(state.ForgetGitRepair(Pending));
        var loaded = new AppState();
        loaded.CopyFrom(state);
        Assert.True(state.ForgetGitRepair(latest));
        Assert.Equal(latest, Assert.Single(loaded.PendingGitRepairs!).Value);
        Assert.Null(state.PendingGitRepairs);
    }

    [Fact]
    public async Task PendingRepairSurvivesACopyAndScheduleModeSwitch()
    {
        var source = new AppState { Scheduling = new() { SimpleTime = new() { Time = "05:00" } } };
        source.RememberGitRepair(Pending);
        var store = new StateStoreService(Paths);
        await store.SaveAsync(source);
        var current = new AppState();
        current.CopyFrom(store.Load());
        current.Scheduling.SetAdvancedMode(true, new DateTime(2026, 12, 20, 4, 0, 0));
        await store.SaveAsync(current);
        var saved = store.Load();
        Assert.Equal(Pending, Assert.Single(saved.PendingGitRepairs!).Value);
        Assert.True(saved.Scheduling.AdvancedMode);
        Assert.Equal("05:00", saved.Scheduling.SimpleTime!.Time);
    }

    [Fact]
    public void OnlyDigestsAndExpectedStagesCanRequestRepair()
    {
        var record = Pending;
        var state = new AppState();
        foreach (var invalid in new[]
        {
            record with { Source = "unknown" },
            record with { ModuleUpdateStarted = true },
            record with { Applied = record.Previous },
            record with { Applied = new string('X', 64) },
            record with { Dependencies = false },
            record with { Dependencies = false, EnvironmentTouched = false },
        })
        {
            state.RememberGitRepair(invalid);
            Assert.Null(state.PendingGitRepairs);
        }
        state.RememberGitRepair(record);
        var json = JsonSerializer.SerializeToElement(state, ManifestService.JsonOptions)
            .GetProperty("PendingGitRepairs").GetProperty(record.Source);
        Assert.Equal(["Applied", "Dependencies", "EnvironmentTouched", "Previous", "Source", "Submodules"],
            json.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task FailedSavePreservesStateAndSubsequentCheckpointPersistsRepair()
    {
        var store = new StateStoreService(Paths);
        var state = store.Load();
        state.DailyResetHour = 4;
        state.AddedProjectIds.Add("other");
        state.Scripts["s"] = new InstalledScriptState { ScriptId = "s", InstalledVersion = "existing" };
        await store.SaveAsync(state);
        var original = await File.ReadAllBytesAsync(Paths.StateFilePath);
        state.RememberGitRepair(Pending);
        using (File.Open(Paths.StateFilePath + ".tmp", FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => store.SaveAsync(state));
            Assert.Equal(original, await File.ReadAllBytesAsync(Paths.StateFilePath));
        }
        await store.SaveAsync(state);
        var resumed = new AppState();
        resumed.CopyFrom(new StateStoreService(Paths).Load());
        Assert.Equal(Pending, resumed.PendingGitRepairs?[Pending.Source]);
        Assert.Equal("existing", resumed.Scripts["s"].InstalledVersion);
        Assert.Equal(4, resumed.DailyResetHour);
        Assert.Contains("other", resumed.AddedProjectIds);
        Assert.True(resumed.ForgetGitRepair(Pending));
        await store.SaveAsync(resumed);
        Assert.Null(store.Load().PendingGitRepairs);
    }

    [Theory]
    [InlineData("resolved")]
    [InlineData("different-target")]
    [InlineData("no-target")]
    [InlineData("check-failed")]
    [InlineData("pending-repair")]
    [InlineData("install-failed")]
    public async Task UpdateAllSkipsOnlyAnAlreadyInstalledSharedTarget(string scenario)
    {
        var view = new ScriptsViewModel(Paths, new ManifestService(Paths), new StateStoreService(Paths),
            new AppState(), new QueueViewModel(null!), false);
        var checkout = _dir.CreateSubdirectory("checkout").FullName;
        var other = _dir.CreateSubdirectory("other").FullName;
        var target = new ReleaseInfo { Version = "main@v2" };
        ScriptItemViewModel Add(string id, string folder)
        {
            Directory.CreateDirectory(Path.Combine(folder, ".git"));
            var item = new ScriptItemViewModel(new ScriptManifest
            {
                Id = id, Name = id, InstallDirectory = folder,
                Source = new DownloadSource { Type = DownloadSourceType.GitCheckout }
            }, null, Paths) { IsInstalled = true, InstalledVersion = "main@v1", LatestRelease = target };
            view.Scripts.Add(item);
            return item;
        }

        Add("a", checkout);
        var peer = Add("b", Path.Combine(checkout.ToUpperInvariant(), "."));
        Add("c", other);
        var calls = new List<string>();
        view.InstallOrUpdateHandler = item =>
        {
            calls.Add(item.Id);
            if (item.Id != "a") return Task.FromResult(InstallResult.Success);

            // The first completion can change the second card after Update All took its snapshot.
            item.InstalledVersion = peer.InstalledVersion = target.Version;
            if (scenario == "different-target") peer.LatestRelease = new ReleaseInfo { Version = "main@v3" };
            if (scenario == "no-target") peer.LatestRelease = null;
            if (scenario == "check-failed") peer.RunState = ScriptRunState.Error;
            if (scenario == "pending-repair") peer.HasGitRepair = true;
            return Task.FromResult(scenario == "install-failed" ? InstallResult.Failed("save failed") : InstallResult.Success);
        };

        await view.CheckAllUpdatesCommand.ExecuteAsync(null);
        Assert.Equal(scenario == "resolved" ? new[] { "a", "c" } : new[] { "a", "b", "c" }, calls);
    }

    [Fact]
    public void AliasesMatchButAReplacementAtTheSamePathDoesNot()
    {
        var folder = _dir.FullName;
        var git = Path.Combine(folder, ".git");
        Directory.CreateDirectory(git);
        var source = GitCheckoutService.SourceId(folder);
        Assert.NotNull(source);
        Assert.Equal(source, GitCheckoutService.SourceId(Path.Combine(folder.ToUpperInvariant(), ".") + Path.DirectorySeparatorChar));
        var timestamp = Directory.GetCreationTimeUtc(git);
        Directory.Move(git, Path.Combine(folder, "previous"));
        Directory.CreateDirectory(git);
        Directory.SetCreationTimeUtc(git, timestamp);
        Assert.NotEqual(source, GitCheckoutService.SourceId(folder));
    }
}
