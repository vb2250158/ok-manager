using ScriptManager.App.ViewModels;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Core.Services.Notifications;

namespace ScriptManager.Tests;

public sealed class ReportsViewModelTests
{
    private static RunHistoryItem Verified() => new()
    {
        AttemptId = Guid.NewGuid(), ReportId = Guid.NewGuid(), AccountKey = Guid.NewGuid().ToString("N"),
        ScriptId = "sample", TargetKey = "desktop:MainDesktop", GameDay = new DateOnly(2026, 4, 2),
        RunCount = 2, Status = RunHistoryItemStatus.Succeeded, Completed = true, ScreenshotMatched = true,
        ClaimReason = "verified", PostClaimFile = "claimed.jpg"
    };

    [Theory]
    [InlineData("second", true)]
    [InlineData(" FIRST ", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void MultipleProjectsRequireTwoDistinctKnownIds(string? secondId, bool multiple)
    {
        var entry = new RunHistoryEntry
        {
            Items =
            [
                new() { ScriptId = "first", ScriptName = "Sample", TargetName = "A" },
                new() { ScriptId = secondId!, ScriptName = "Sample", TargetName = "B" }
            ]
        };
        var before = System.Text.Json.JsonSerializer.Serialize(entry);
        var vm = new RunHistoryEntryViewModel(entry);
        var label = Loc.Get(multiple ? "Reports_MultiProjectRun" : "Reports_SingleRun");
        Assert.Equal(label, vm.RunTypeText);
        Assert.Equal(label, vm.TitleText);
        var message = NotificationComposer.Compose(entry, includeReports: false);
        Assert.Contains(multiple ? label : "Sample", message.Title);
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(entry));
    }

    [Fact]
    public void QueueAndSingleProjectKeepTheirExistingHeadings()
    {
        var entry = new RunHistoryEntry { Items = [new() { ScriptId = "a", ScriptName = "Sample" }] };
        var single = new RunHistoryEntryViewModel(entry);
        Assert.Equal("Sample", single.TitleText);
        Assert.Equal(Loc.Get("Reports_SingleRun"), single.RunTypeText);
        entry.Items.Add(new() { ScriptId = "b", ScriptName = "Other" });
        entry.IsQueueRun = true;
        var queue = new RunHistoryEntryViewModel(entry);
        Assert.Equal(Loc.Get("Reports_QueueRun"), queue.RunTypeText);
        Assert.Equal(Loc.Format("Reports_QueueRunTitle", 2), queue.TitleText);
    }

    public sealed class AccountProgress : IAsyncLifetime
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ok-progress-");
        private readonly List<string> _opened = [];
        private readonly RunHistoryStoreService _store;
        private readonly ReportsViewModel _vm;
        private readonly string _index;

        public AccountProgress()
        {
            var paths = new AppPaths(_root.FullName);
            _store = new(paths);
            _vm = new(paths, _store, () => 4, _opened.Add);
            _index = Path.Combine(RunMonitor.ReportsRoot(paths), "index.html");
        }

        public Task InitializeAsync() => Task.CompletedTask;

        public async Task DisposeAsync()
        {
            await _store.IndexReady.WaitAsync(TimeSpan.FromSeconds(5));
            _root.Delete(true);
        }

        private Task Open() => _vm.OpenAccountProgressCommand.ExecuteAsync(null);

        [Fact]
        public async Task FirstOpenDoesNotImportLegacyReportsOrWriteHistory()
        {
            var orphan = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(_index)!, $"orphan-{DateTime.Now:yyyyMMdd-HHmmss}"));
            File.WriteAllText(Path.Combine(orphan.FullName, "report.html"), "<html><h1>orphan</h1></html>");
            Assert.Single(_store.Load());
            await Open();
            Assert.Equal(_index, Assert.Single(_opened));
            Assert.Contains("暂无运行记录", File.ReadAllText(_index));
            Assert.False(File.Exists(_store.HistoryFilePath));
            Assert.Single(_store.Load());
        }

        [Fact]
        public async Task MissingPagePreservesTheLiveSnapshotAndDurableHistory()
        {
            var now = DateTimeOffset.Now;
            var item = Verified();
            item.StartedAt = item.EndedAt = now;
            item.AssistantStartedAt = now;
            item.ResetHour = 4;
            item.GameDay = DailyResetSchedule.GetLogicalDate(now, 4);
            await _store.AddAsync(new() { StartedAt = now, EndedAt = now, Items = [item] });
            using var target = _store.BeginTarget("demo", "正在运行的项目", now);
            await _store.IndexReady;
            var history = File.ReadAllBytes(_store.HistoryFilePath);
            File.Delete(_index);
            await Open();
            Assert.Equal(_index, Assert.Single(_opened));
            var html = File.ReadAllText(_index);
            Assert.Contains("正在运行的项目", html);
            Assert.Contains("目标账号 1", html);
            Assert.DoesNotContain(item.AccountKey!, html);
            Assert.Equal(history, File.ReadAllBytes(_store.HistoryFilePath));
        }

        [Fact]
        public async Task FailedCleanupRefreshNeverOpensTheReadableOldPageAndCanRetry()
        {
            var now = DateTimeOffset.Now;
            await _store.AddAsync(new() { StartedAt = now, EndedAt = now, Items = [Verified()] });
            await _store.IndexReady;
            using (File.Open(_index, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await _store.CleanAsync(ReportRange.All, now);
                await _store.IndexReady.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Contains("sample", File.ReadAllText(_index));
                await Open();
                Assert.Equal(Loc.Get("Reports_ProgressUnavailable"), _vm.StatusMessage);
                Assert.Empty(_opened);
            }
            await Open();
            Assert.Equal(_index, Assert.Single(_opened));
            Assert.Contains("暂无运行记录", File.ReadAllText(_index));
            Assert.Empty(_vm.StatusMessage);
        }

        [Fact]
        public async Task UnavailablePageCanRecoverWithoutRewritingAHealthyPage()
        {
            Directory.CreateDirectory(_index);
            await Open();
            Assert.Equal(Loc.Get("Reports_ProgressUnavailable"), _vm.StatusMessage);
            Assert.Empty(_opened);

            Directory.Delete(_index);
            await Open();
            Assert.Equal(_index, Assert.Single(_opened));
            Assert.Empty(_vm.StatusMessage);
            var timestamp = File.GetLastWriteTimeUtc(_index);
            using (File.Open(_index, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                await Open();
                Assert.Equal(Loc.Get("Reports_ProgressUnavailable"), _vm.StatusMessage);
                Assert.Single(_opened);
            }
            await Open();
            Assert.Equal(new[] { _index, _index }, _opened);
            Assert.Equal(timestamp, File.GetLastWriteTimeUtc(_index));
            Assert.Empty(_vm.StatusMessage);
        }
    }

    [Fact]
    public void HistoryKeepsTheRecordedVerdictAfterTheReportIsRemoved()
    {
        var item = Verified();
        item.ReportPath = Path.GetTempFileName();
        var vm = new RunHistoryItemViewModel(item);
        try
        {
            Assert.True(vm.HasReport);
            Assert.True(vm.IsSucceeded);
            Assert.True(vm.IsClaimed);
            Assert.Equal(Loc.Format("Reports_GameDayAttempt", "2026-04-02", 2), vm.AttemptText);
            Assert.DoesNotContain(item.AccountKey!, vm.AttemptText + vm.ClaimText);
        }
        finally { File.Delete(item.ReportPath); }

        Assert.False(vm.HasReport);
        Assert.Equal(Loc.Get("Reports_ClaimVerified"), vm.ClaimText);
        Assert.True(RunHistoryEvidence.IsClaimed(item));
    }

    [Fact]
    public void DesktopAttemptTextDistinguishesLocalPreflightFromAnUnconfirmedReply()
    {
        var now = DateTimeOffset.Now;
        var row = new QueueAttempt(now, 1).Record(ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop),
            new RunHistoryItem
            {
                ScriptId = "demo", StartedAt = now, EndedAt = now, ExitCode = -1,
                Status = RunHistoryItemStatus.Failed, ClaimReason = DailyAttemptPolicy.DesktopStartNotAttempted
            });
        var entry = new RunHistoryEntry { Items = [row] };
        RunHistoryItemViewModel Read() => Assert.Single(new RunHistoryEntryViewModel(entry,
            RunHistoryEvidence.ConfirmedNonStarts(entry.Items, now)).Items);
        Assert.Equal(Loc.Get("Reports_HelperNotStarted"), Read().AttemptText);
        Assert.True(Read().IsFailed);
        Assert.False(Read().IsClaimed);
        row.ClaimReason = DailyAttemptPolicy.DispatchUnverified;
        Assert.Equal(Loc.Get("Reports_StartUnconfirmed"), Read().AttemptText);
    }

    [Theory]
    [InlineData(RunHistoryItemStatus.Succeeded)]
    [InlineData(RunHistoryItemStatus.Failed)]
    [InlineData(RunHistoryItemStatus.Cancelled)]
    public void OldAndPreflightRowsHaveNeitherAnAttemptNumberNorAConfirmedReward(RunHistoryItemStatus status)
    {
        var item = new RunHistoryItem { Status = status };
        var vm = new RunHistoryItemViewModel(item);
        Assert.Empty(vm.AttemptText);
        Assert.Equal(Loc.Get("Reports_ClaimUnchecked"), vm.ClaimText);
        Assert.False(vm.IsClaimed);
        Assert.False(vm.IsClaimUnverified);
    }

    [Theory]
    [InlineData("account-unknown", RunClaimStatus.AccountUnknown, "Reports_ClaimAccountUnknown")]
    [InlineData("daily-task-unverified", RunClaimStatus.OutsideDailyTask, "Reports_ClaimOutsideDailyTask")]
    [InlineData("report-missing", RunClaimStatus.Unverified, "Reports_ClaimUnverified")]
    [InlineData("post-claim-unverified", RunClaimStatus.Unverified, "Reports_ClaimUnverified")]
    [InlineData("new-reason", RunClaimStatus.Unverified, "Reports_ClaimUnverified")]
    public void ScriptSuccessAndAttemptCountDoNotConfirmAClaim(string reason, RunClaimStatus expected, string label)
    {
        var item = Verified();
        item.ClaimReason = reason;
        item.Completed = item.ScreenshotMatched = false;
        item.PostClaimFile = null;
        var vm = new RunHistoryItemViewModel(item);
        Assert.True(vm.IsSucceeded);
        Assert.NotEmpty(vm.AttemptText);
        Assert.False(vm.IsClaimed);
        Assert.Equal(expected, RunHistoryEvidence.GetClaimStatus(item));
        Assert.Equal(Loc.Get(label), vm.ClaimText);
    }

    [Theory]
    [InlineData(null, true)] // Earlier reports had no assistant start field.
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(30, true)]
    [InlineData(59, true)]
    [InlineData(60, false)]
    [InlineData(61, false)]
    public void RecordedClaimHonorsExplicitReceiptBounds(int? seconds, bool expected)
    {
        var item = Verified();
        item.StartedAt = new DateTimeOffset(new DateTime(2026, 4, 2, 12, 0, 0, DateTimeKind.Local));
        item.ResetHour = 4;
        item.EndedAt = item.StartedAt.AddMinutes(1);
        item.AssistantStartedAt = seconds is { } offset ? item.StartedAt.AddSeconds(offset) : null;
        var vm = new RunHistoryItemViewModel(item);
        Assert.Equal(expected, vm.IsClaimed);
        Assert.Equal(Loc.Get(expected ? "Reports_ClaimVerified" : "Reports_ClaimUnverified"), vm.ClaimText);
    }

    [Theory]
    [InlineData(4, 0, 0, true)]  // Launcher started before reset, assistant started at reset.
    [InlineData(4, -1, -1, false)]
    [InlineData(4, 0, -1, false)]
    [InlineData(4, -1, 0, false)]
    [InlineData(-1, 0, 0, false)]
    [InlineData(24, 0, 0, false)]
    public void RecordedClaimUsesTheAssistantDayAndTheFinalDay(int hour, int startOffset, int dayOffset, bool expected)
    {
        var item = Verified();
        var reset = new DateTimeOffset(new DateTime(2026, 4, 2, 4, 0, 0, DateTimeKind.Local));
        item.StartedAt = reset.AddMinutes(-10);
        item.AssistantStartedAt = reset.AddSeconds(startOffset);
        item.EndedAt = reset.AddMinutes(1);
        item.GameDay = new DateOnly(2026, 4, 2).AddDays(dayOffset);
        item.ResetHour = hour;
        Assert.Equal(expected, new RunHistoryItemViewModel(item).IsClaimed);
    }

    [Fact]
    public void MatchedImageDoesNotHideATimeout()
    {
        var item = Verified();
        item.Status = RunHistoryItemStatus.Failed;
        item.Completed = false;
        item.ClaimReason = "process-not-verified";
        item.ErrorMessage = "Timed out";
        var vm = new RunHistoryItemViewModel(item);
        Assert.True(vm.IsFailed);
        Assert.True(vm.IsClaimUnverified);
        Assert.False(vm.IsClaimed);
        Assert.Equal(item.ErrorMessage, vm.ErrorMessage);
    }

    [Fact]
    public void InconsistentOrIncompleteHistoryNeverShowsVerified()
    {
        Action<RunHistoryItem>[] corrupt =
        [
            i => i.AccountKey = null, i => i.GameDay = null, i => i.AttemptId = Guid.Empty,
            i => i.ReportId = null, i => i.TargetKey = null, i => i.RunCount = 0,
            i => i.Completed = false, i => i.ScreenshotMatched = null, i => i.PostClaimFile = null,
            i => i.ExitCode = 1, i => i.Status = RunHistoryItemStatus.Cancelled,
            i => i.ErrorMessage = "Timed out", i => i.ClaimReason = "verification-error", i => i.ClaimReason = null
        ];
        foreach (var change in corrupt)
        {
            var item = Verified();
            change(item);
            Assert.False(new RunHistoryItemViewModel(item).IsClaimed);
            Assert.False(RunHistoryEvidence.IsClaimed(item));
        }
    }
}
