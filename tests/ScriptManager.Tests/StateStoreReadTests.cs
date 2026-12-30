using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class StateStoreReadTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory();
    private AppPaths Paths => new(_dir.FullName);
    private string FileName => Paths.StateFilePath;

    public void Dispose() => _dir.Delete(recursive: true);

    [Fact]
    public async Task FirstStartCanSaveDefaults()
    {
        var state = new StateStoreService(Paths).Load();
        Assert.Empty(state.Scheduling.Groups);
        state.DailyResetHour = 4;
        await new StateStoreService(Paths).SaveAsync(state);
        Assert.Equal(4, new StateStoreService(Paths).Load().DailyResetHour);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{")]
    [InlineData("""{"Scheduling":{"Groups":false}}""")]
    [InlineData("""{"QueueAutoRunMode":"FutureMode"}""")]
    [InlineData("""{"Scheduling":{"SimpleTime":{"Tasks":null}}}""")]
    [InlineData("""{"Scheduling":{"Times":[null]}}""")]
    [InlineData("""{"Scheduling":{"Times":[{"Time":"04:00"},null]}}""")]
    [InlineData("""{"Scheduling":{"Groups":[null]}}""")]
    [InlineData("""{"Scheduling":{"Groups":[{"ProjectIds":null}]}}""")]
    [InlineData("""{"Scheduling":{"Groups":[{"ProjectIds":["sample",null]}]}}""")]
    [InlineData("""{"Scheduling":{"Groups":[{"Times":[null]}]}}""")]
    [InlineData("""{"Scheduling":{"Groups":[{"InactiveTimes":[null]}]}}""")]
    [InlineData("""{"Scheduling":{"Groups":[{"Steps":[null]}]}}""")]
    [InlineData("""{"Scheduling":{"Groups":[{"Times":[{"Tasks":null}]}]}}""")]
    public void InvalidStateIsNotReturnedAsWritableDefaults(string input)
    {
        File.WriteAllText(FileName, input);
        var store = new StateStoreService(Paths);
        var error = Assert.Throws<StateReadException>(() => store.Load());
        Assert.Contains("state.json", error.Message);
        Assert.DoesNotContain("FutureMode", error.Message);
        Assert.Equal(input, File.ReadAllText(FileName));
        var log = File.ReadAllText(Assert.Single(Directory.EnumerateFiles(Paths.LogsDirectory, "system-*.log")));
        Assert.Contains("[state]", log);
        Assert.DoesNotContain("FutureMode", log);

        File.WriteAllText(FileName, """{"DailyResetHour":4}""");
        Assert.Equal(4, store.Load().DailyResetHour);
    }

    [Fact]
    public async Task LockedStateCannotBeOverwrittenByWindowAfterPreload()
    {
        const string original = """
            {"AddedProjectIds":["sample"],"Scheduling":{"Times":[{"Time":"04:00"},{"Time":"05:00"}]}}
            """;
        File.WriteAllText(FileName, original);
        var preload = new StateStoreService(Paths);
        using (File.Open(FileName, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Throws<StateReadException>(() => preload.Load());
        Assert.Equal(original, File.ReadAllText(FileName));

        // The window normally receives the object from another store.
        var state = preload.Load();
        Assert.True(GroupSchedulePlanner.InitializeCatchUp(state.Scheduling, DateTime.Today));
        var window = new StateStoreService(Paths);
        await window.SaveAsync(state);
        var saved = window.Load();
        Assert.Equal(["sample"], saved.AddedProjectIds);
        Assert.Equal(["04:00", "05:00"], saved.Scheduling.Times.Select(t => t.Time));
    }

    [Theory]
    [InlineData("""{"Scheduling":null}""")]
    [InlineData("""{"Scheduling":{"Times":null}}""")]
    public void MissingLegacyScheduleStillLoads(string input)
    {
        File.WriteAllText(FileName, input);
        var state = new StateStoreService(Paths).Load();
        Assert.Empty(state.Scheduling.Times);
        Assert.Empty(state.Scheduling.Groups);
    }

    [Fact]
    public void InaccessibleStatePathIsNotFirstStart()
    {
        Directory.CreateDirectory(FileName);
        var store = new StateStoreService(Paths);
        Assert.Throws<StateReadException>(() => store.Load());
        Assert.True(Directory.Exists(FileName));
    }
}
