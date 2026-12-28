using System.Security.Cryptography;
using System.Text.Json;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Win32;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherWeGameTests : IDisposable
{
    private const string Id = "custom-ok-nikke-cn";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private string Local(string path) => Path.GetFullPath(Path.Combine(_root.FullName, path));

    private OfficialLauncherProfile Profile()
    {
        foreach (var path in new[] { "WeGame/wegame.exe", "WeGame/QBBlinkTrial/browser.exe",
            "cn/nikke.exe", "cn/WeGameLauncher/launcher.exe" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Local(path))!);
            File.WriteAllText(Local(path), path);
        }
        static string Hash(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
        return new(Local("WeGame/wegame.exe"), Local("cn/nikke.exe"), Local("WeGame/QBBlinkTrial/browser.exe"),
            SelectedGame: "胜利女神：新的希望", StartButton: "启动",
            UiLauncherSha256: Hash(Local("WeGame/QBBlinkTrial/browser.exe")),
            WeGameEntrySha256: Hash(Local("cn/WeGameLauncher/launcher.exe")));
    }

    private (CustomProjectDefinition Project, string Command) DailyProject(bool script)
    {
        void Write(string path, string contents = "")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, contents);
        }

        var wrapper = Local($"custom/attach-only/{Id}.py");
        var python = Local("CN helper/.venv/Scripts/python.exe");
        var entry = Local("CN helper/daily.py");
        Write(Local($"custom/official-launchers/{Id}.json"), JsonSerializer.Serialize(Profile(), AgentMessage.JsonOptions));
        Write(wrapper);
        Write(python);
        Write(entry);
        return (new CustomProjectDefinition { Id = Id, Name = "NIKKE CN", ScriptPath = script ? entry : python },
            $"-I -B -X utf8 -u \"{wrapper}\"");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void DailyLaunchKeepsTheBoundHelperAndQueueIdentity(bool script, bool registered)
    {
        var (project, command) = DailyProject(script);
        var paths = new AppPaths(_root.FullName);
        project.Arguments = registered ? command : "";
        var manifest = CustomScriptService.CreateManifest(project);
        var queued = ManifestService.CreateQueueRunManifest(manifest).ForOfficialClient();
        foreach (var input in new[] { manifest, queued })
        {
            var launch = paths.ResolveSessionLaunch(input, null);
            Assert.Null(launch.Error);
            Assert.Equal(Id, input.Id);
            Assert.Equal(Local("CN helper/.venv/Scripts/python.exe"), launch.ExecutablePath);
            Assert.Equal(command, launch.Arguments);
            Assert.Equal($"custom/attach-only/{Id}.py", launch.DisplayArguments);
            Assert.Equal("胜利女神：新的希望", launch.OfficialLauncher?.SelectedGame);
        }
        Assert.Equal(project.Arguments, manifest.Arguments);
    }

    [Theory]
    [InlineData("--only weekly")]
    [InlineData("--only mail")]
    [InlineData("--only weekly,mail")]
    [InlineData("-t weekly")]
    [InlineData("--task=interception")]
    [InlineData("--only simulation")]
    [InlineData("--unknown")]
    [InlineData("--auto-start")]
    [InlineData("--account other")]
    public void UnsupportedTasksCannotBecomeFullDailyRuns(string option)
    {
        var paths = new AppPaths(_root.FullName);
        foreach (var script in new[] { true, false })
        {
            var (project, command) = DailyProject(script);
            var original = CustomScriptService.CreateManifest(project);
            project.Arguments = script ? option : command + " " + option;
            var custom = CustomScriptService.CreateManifest(project);
            var queued = ManifestService.CreateQueueRunManifest(custom).ForOfficialClient();
            foreach (var (input, replacement) in new[] { (custom, (string?)null), (queued, null), (original, option) })
            {
                Assert.EndsWith(option, paths.ResolveLaunch(input, replacement).Arguments);
                var rejected = paths.ResolveSessionLaunch(input, replacement);
                Assert.Equal(Loc.Get("WG_DailyOnly"), rejected.Error);
                Assert.Null(rejected.OfficialLauncher);
                Assert.Empty(rejected.Arguments);
                Assert.Empty(rejected.DisplayArguments);
            }
            project.Id = "custom-other";
            Assert.EndsWith(option, paths.ResolveSessionLaunch(CustomScriptService.CreateManifest(project), null).Arguments);
        }
    }

    [Fact]
    public async Task WrongHelperIsRejectedBeforeStartingWeGame()
    {
        var (project, command) = DailyProject(false);
        project.Arguments = command.Replace(Id + ".py", "other.py");
        var paths = new AppPaths(_root.FullName);
        using var logs = new LogHubService(paths);
        using var runner = new MainDesktopScriptRunner(paths, logs, new Win32ProcessJobFactory());
        var result = await runner.RunAsync(CustomScriptService.CreateManifest(project));
        Assert.True(result.PreflightFailed);
        Assert.Null(result.AssistantStartedAt);
        Assert.Equal(Loc.Get("WG_DailyOnly"), result.ErrorMessage);
    }

    [Fact]
    public void GameShortcutTargetsOnlyTheBundledWeGameEntry()
    {
        var profile = Profile();
        Assert.Null(Validate(Id, profile));
        var start = WeGameEntry(profile);
        Assert.Equal(Local("cn/WeGameLauncher/launcher.exe"), start.FileName);
        Assert.Equal(Local("cn/WeGameLauncher"), start.WorkingDirectory);
        Assert.False(start.UseShellExecute);
        Assert.Empty(start.ArgumentList);
        Assert.Empty(start.Arguments);
        Assert.NotEqual(profile.ClientPath, start.FileName);
        Assert.NotEqual(profile.UiLauncherPath, start.FileName);
    }

    [Fact]
    public void RequiresPinsAndExactLayoutWithoutBreakingOldBindings()
    {
        var profile = Profile();
        var old = profile with { WeGameEntrySha256 = null, UiLauncherPath = null, UiLauncherSha256 = null };
        Assert.Null(Validate(Id, old));
        Assert.Throws<InvalidOperationException>(() => WeGameEntry(old));
        foreach (var wrong in new[] {
            profile with { WeGameEntrySha256 = null },
            profile with { WeGameEntrySha256 = "1234" },
            profile with { UiLauncherSha256 = null },
            profile with { UiLauncherPath = Local("WeGame/browser.exe") },
            profile with { UiLauncherPath = Local("WeGame/fake/browser.exe") },
            profile with { UiLauncherPath = Local("WeGame/../other/QBBlinkTrial/browser.exe") },
            profile with { UiLauncherPath = profile.ClientPath },
            profile with { LauncherPath = Local("cn/WeGameLauncher/launcher.exe") },
            profile with { LauncherPath = profile.ClientPath },
            profile with { ClientPath = Local("cn/launcher.exe") },
            profile with { SelectedGame = "其他游戏" },
            profile with { Arguments = ["--game=2002017"] } })
        {
            Assert.NotNull(Validate(Id, wrong));
            Assert.Throws<InvalidOperationException>(() => WeGameEntry(wrong));
        }
        Assert.NotNull(Validate("ok-ap", profile with {
            ClientPath = Local("cn/AzurPromilia.exe"), LauncherPath = Local("cn/launcher.exe"),
            SelectedGame = null, UiLauncherPath = null }));
    }

    [Fact]
    public void ChangedOrMissingBootstrapNeverFallsBackToGame()
    {
        var profile = Profile();
        var path = Local("cn/WeGameLauncher/launcher.exe");
        File.WriteAllText(path, "unverified replacement");
        Assert.Throws<InvalidOperationException>(() => WeGameEntry(profile));
        File.Delete(path);
        Assert.Throws<InvalidOperationException>(() => WeGameEntry(profile));
    }

    [Fact]
    public void BrowserMustBeTheCurrentPlatformsOwnChild()
    {
        var profile = Profile();
        var host = new Window(21, 41, 200, profile.UiLauncherPath!);
        Assert.True(IsWeGameOwner(profile, host, profile.LauncherPath, 100, true));
        Assert.False(IsWeGameOwner(profile, host, "other/wegame.exe", 100, true));
        Assert.False(IsWeGameOwner(profile, host, profile.LauncherPath, 201, true));
        Assert.False(IsWeGameOwner(profile, host, profile.LauncherPath, 100, false));
        Assert.False(IsWeGameOwner(profile, host with { Image = Local("other/browser.exe") },
            profile.LauncherPath, 100, true));
    }

    [Fact]
    public async Task EmptyUiLaunchesOnlyOnceAndWaitsForTwoClientFrames()
    {
        var profile = Profile();
        var client = new Window(1, 2, 3, profile.ClientPath);
        int calls = 0, steps = 0;
        var result = await WaitForClientAsync(() => ++steps <= 4
            ? new(Step.Launch, () => { _ = WeGameEntry(profile); calls++; })
            : new(Step.Ready, Client: client),
            _ => Task.CompletedTask, _ => {}, CancellationToken.None);
        Assert.Equal(client, result);
        Assert.Equal(1, calls);
        Assert.Equal(6, steps);
    }

    [Fact]
    public void WrongOwnerOrChangedHelperCannotRequestAnAction()
    {
        var profile = Profile();
        var host = new Window(21, 41, 200, profile.UiLauncherPath!);
        var wrong = WeGamePage(profile, host, (_, _) => false, () => false, default, _ => Assert.Fail("Unverified owner"));
        Assert.Equal(Step.Wait, wrong.Step);
        Assert.Null(wrong.Invoke);
        var routed = WeGamePage(profile, host, (_, _) => true, () => false, default, _ => Assert.Fail("Changed helper"));
        File.WriteAllText(host.Image, "unverified");
        Assert.Throws<InvalidOperationException>(() => routed.Invoke!());
        File.Delete(host.Image);
        Assert.Throws<InvalidOperationException>(() => routed.Invoke!());
    }

    [Fact]
    public async Task DedicatedPageNeverInvokesGenericSelectionStartOrUpdate()
    {
        var profile = Profile();
        var host = new Window(21, 41, 200, profile.UiLauncherPath!);
        var client = new Window(22, 42, 310, profile.ClientPath);
        int shortcuts = 0, ownedStarts = 0, steps = 0;
        var observed = await WaitForClientAsync(() =>
        {
            if (++steps > 5) return new(Step.Ready, Client: client);
            var state = WeGamePage(profile, steps == 1 ? null : host, (_, _) => true, () => false, default, start =>
            {
                Assert.Equal(Local("cn/WeGameLauncher/launcher.exe"), start.FileName);
                Assert.Empty(start.ArgumentList);
                ++shortcuts;
            });
            Assert.Equal(Step.Launch, state.Step);
            Assert.Null(state.LauncherOwner);
            return state;
        }, _ => Task.CompletedTask, _ => { }, CancellationToken.None, () => ++ownedStarts);
        Assert.Equal(client, observed);
        Assert.Equal(1, shortcuts);
        Assert.Equal(0, ownedStarts);
        Assert.Equal(7, steps);
    }

    [Fact]
    public async Task CancelledPageCheckCannotDispatchLateShortcut()
    {
        var profile = Profile();
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitForClientAsync(() =>
        {
            var state = WeGamePage(profile, null, (_, _) => true, () => false, cancel.Token, _ => Assert.Fail("Late launch"));
            cancel.Cancel();
            return state;
        }, _ => Task.CompletedTask, _ => { }, cancel.Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CancellationDuringEntryVerificationOrClientRecheckCannotLaunch(bool beforeClientCheck)
    {
        var profile = Profile();
        using var cancel = new CancellationTokenSource();
        int checks = 0, launched = 0;
        var page = WeGamePage(profile, null, (_, _) => true, () =>
        {
            checks++;
            cancel.Cancel();
            return false;
        }, cancel.Token, _ => launched++);
        if (beforeClientCheck) cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => page.Invoke!());
        Assert.Equal(beforeClientCheck ? 0 : 1, checks);
        Assert.Equal(0, launched);
    }

    [Fact]
    public async Task AClientAppearingDuringVerificationNeedsTwoSamplesButNoShortcut()
    {
        var profile = Profile();
        var client = new Window(22, 42, 310, profile.ClientPath);
        int attempts = 0, steps = 0, launched = 0;
        var result = await WaitForClientAsync(() => ++steps == 1
            ? WeGamePage(profile, null, (_, _) => true, () => true, default, _ => launched++)
            : new(Step.Ready, Client: client),
            _ => Task.CompletedTask, _ => { }, default, () => attempts++);
        Assert.Equal(client, result);
        Assert.Equal((3, 0, 0), (steps, attempts, launched));
    }

    public void Dispose() => _root.Delete(recursive: true);
}
