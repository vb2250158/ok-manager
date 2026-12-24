using ScriptManager.App.ViewModels;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class SettingsViewModelTests
{
    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(15)]
    [InlineData(60)]
    public async Task SavedScreenshotIntervalMatchesTheRecorderAfterReopeningAndRelocalizing(int seconds)
    {
        var root = Directory.CreateTempSubdirectory("ok-settings-");
        try
        {
            var paths = new AppPaths(root.FullName);
            var store = new StateStoreService(paths);
            await store.SaveAsync(new AppState { RunReportEnabled = true, RunReportIntervalSeconds = seconds });
            var state = store.Load();
            using var github = new GitHubReleaseService();
            using var updater = new AppUpdateService(paths, github);
            var vm = new SettingsViewModel(store, state, updater);

            Assert.Equal(seconds, vm.SelectedReportInterval.Value);
            vm.RefreshLocalization();
            Assert.Equal(seconds, vm.SelectedReportInterval.Value);
            Assert.Equal(TimeSpan.FromSeconds(seconds), state.GetRunMonitorOptions()!.Interval);
        }
        finally { root.Delete(recursive: true); }
    }
}
