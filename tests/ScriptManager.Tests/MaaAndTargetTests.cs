using System.Text.Json.Nodes;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Core.Services.RunAdapters;

namespace ScriptManager.Tests;

public sealed class MaaAndTargetTests : IDisposable
{
    private readonly string _tempDir;

    public MaaAndTargetTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"okm-maa-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    [Fact]
    public void TryReadMaaVersion_ReadsProductVersionOfMaaDll_WithoutBuildMetadata()
    {
        Assert.Null(ReleaseResolverService.TryReadMaaVersion(_tempDir));

        // Any assembly stamped with a product version stands in for MAA.dll.
        var source = typeof(ReleaseResolverService).Assembly.Location;
        File.Copy(source, Path.Combine(_tempDir, "MAA.dll"));
        var expected = System.Diagnostics.FileVersionInfo.GetVersionInfo(source).ProductVersion!.Split('+')[0].Trim();

        Assert.Equal(expected, ReleaseResolverService.TryReadMaaVersion(_tempDir));
    }

    [Fact]
    public void TryReadInstallFileVersion_ReadsMaaFrameworkInterfaceVersion()
    {
        Assert.Null(ReleaseResolverService.TryReadInstallFileVersion(_tempDir));

        File.WriteAllText(Path.Combine(_tempDir, "interface.json"), """{ "name": "MaaEnd", "version": "v3.5.0" }""");
        Assert.Equal("v3.5.0", ReleaseResolverService.TryReadInstallFileVersion(_tempDir));

        // The placeholder of an untagged build is no version.
        File.WriteAllText(Path.Combine(_tempDir, "interface.json"), """{ "name": "MaaEnd", "version": "v0.1.0" }""");
        Assert.Null(ReleaseResolverService.TryReadInstallFileVersion(_tempDir));
    }

    [Fact]
    public void TryReadInstallFileVersion_ReadsMarch7thVersionTxt()
    {
        var config = Path.Combine(_tempDir, "assets", "config");
        Directory.CreateDirectory(config);
        File.WriteAllText(Path.Combine(config, "version.txt"), "v2026.12.12\n");

        Assert.Equal("v2026.12.12", ReleaseResolverService.TryReadInstallFileVersion(_tempDir));
        Assert.False(AppUpdateService.IsUpdateAvailable("v2026.12.12", "v2026.12.12"));
    }

    [Fact]
    public void TryReadInstallFileVersion_ReadsManifestVersionFile()
    {
        // zzz-od: CI writes the tag into a Python module (PowerShell 5 writes it with a BOM).
        var module = Path.Combine(_tempDir, "src", "one_dragon");
        Directory.CreateDirectory(module);
        File.WriteAllText(Path.Combine(module, "version.py"), "__version__ = 'v2.6.2'\r\n", new System.Text.UTF8Encoding(true));
        Assert.Equal("v2.6.2", ReleaseResolverService.TryReadInstallFileVersion(_tempDir, "src/one_dragon/version.py"));

        // The source tree's placeholder (after a git self-update) is no version.
        File.WriteAllText(Path.Combine(module, "version.py"), "__version__ = \"v0.0.0\"");
        Assert.Null(ReleaseResolverService.TryReadInstallFileVersion(_tempDir, "src/one_dragon/version.py"));

        // BetterGI: the product version of its exe.
        var source = typeof(ReleaseResolverService).Assembly.Location;
        File.Copy(source, Path.Combine(_tempDir, "BetterGI.exe"));
        var expected = System.Diagnostics.FileVersionInfo.GetVersionInfo(source).ProductVersion!.Split('+')[0].Trim();
        Assert.Equal(expected, ReleaseResolverService.TryReadInstallFileVersion(_tempDir, "BetterGI.exe"));
    }

    [Fact]
    public void Manifests_VersionFile_IsSetForBetterGiAndZzzOd()
    {
        var manifests = new ManifestService(new AppPaths(FindRepoRoot())).LoadAll().Manifests;
        Assert.Equal("BetterGI.exe", Assert.Single(manifests, m => m.Id == "bettergi").VersionFile);
        Assert.Equal("src/one_dragon/version.py", Assert.Single(manifests, m => m.Id == "zzz-od").VersionFile);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ScriptManager.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate ScriptManager.sln");
    }

    [Fact]
    public void MaaManifest_LoadsWithEmulatorAndMaaAdapter()
    {
        var paths = new AppPaths(FindRepoRoot());
        var service = new ManifestService(paths);
        var result = service.LoadAll();

        Assert.Empty(result.Errors);
        var maa = Assert.Single(result.Manifests, m => m.Id == "maa");
        Assert.Equal(ScriptAppAdapter.Maa, maa.AppAdapter);
        Assert.True(maa.SupportsDesktop);
        Assert.True(maa.SupportsChildSession);
        Assert.True(maa.SupportsEmulator);
        // Existing emulator queues must not gain a PC client run.
        Assert.False(maa.DesktopTargetEnabledByDefault);

        var sources = maa.GetDownloadSources();
        Assert.Contains(sources, s => s.Type == DownloadSourceType.MirrorChyan && s.ResourceId == "MAA");
        Assert.Contains(sources, s => s.Type == DownloadSourceType.GitHubRelease && s.Repo == "MaaAssistantArknights/MaaAssistantArknights");
    }

    [Fact]
    public void ManifestValidation_RejectsNeitherDesktopNorEmulator()
    {
        var manifest = new ScriptManifest
        {
            Id = "invalid",
            Name = "Invalid",
            Executable = "app.exe",
            Source = new DownloadSource { Type = DownloadSourceType.GitHubRelease, Repo = "a/b" },
            SupportsDesktop = false,
            SupportsEmulator = false
        };

        var err = ManifestService.Validate(manifest);
        Assert.NotNull(err);
        Assert.Contains("supportsDesktop", err);
    }

    [Fact]
    public async Task MaaRunAdapter_PatchesDualConfigsAndRestoresOnlyTouchedKeys()
    {
        var installDir = Path.Combine(_tempDir, "maa");
        var configDir = Path.Combine(installDir, "config");
        Directory.CreateDirectory(configDir);

        var guiJsonPath = Path.Combine(configDir, "gui.json");
        var guiNewJsonPath = Path.Combine(configDir, "gui.new.json");

        await File.WriteAllTextAsync(guiJsonPath, """
        {
          "Global": {
            "Current": "MainAcc",
            "Theme": "Dark"
          },
          "Configurations": {
            "MainAcc": {
              "Connect.Address": "127.0.0.1:5555",
              "Start.RunDirectly": "False",
              "MainFunction.PostActions": "1024",
              "CustomUserKey": "keep-me"
            }
          }
        }
        """);

        await File.WriteAllTextAsync(guiNewJsonPath, """
        {
          "Current": "MainAcc",
          "Configurations": {
            "MainAcc": {
              "Gui": {
                "ConnectSettings": {
                  "Address": "127.0.0.1:5555"
                },
                "StartUpSettings": {
                  "RunDirectly": false,
                  "StartEmulator": true
                },
                "PostActions": 1024
              }
            }
          }
        }
        """);

        var manifest = new ScriptManifest
        {
            Id = "maa",
            Name = "MAA",
            Executable = "MAA.exe",
            AppAdapter = ScriptAppAdapter.Maa,
            SupportsDesktop = false,
            SupportsEmulator = true
        };

        var emu = new EmulatorInstanceInfo(
            "mumu:test", EmulatorType.MuMu, "MuMu模拟器", @"C:\MuMu\shell\MuMuManager.exe",
            "2", "明日方舟小号", EmulatorInstanceStatus.Online, "127.0.0.1:16448");

        var adapter = new MaaRunAdapter();
        using (var prepared = await adapter.PrepareAsync(
            manifest, installDir, ExecutionTarget.Emulator(emu), null, isQueueRun: true))
        {
            var patchedGui = JsonNode.Parse(await File.ReadAllTextAsync(guiJsonPath))!.AsObject();
            var cfg = patchedGui["Configurations"]!["MainAcc"]!.AsObject();
            Assert.Equal("127.0.0.1:16448", cfg["Connect.Address"]!.GetValue<string>());
            Assert.Equal("True", cfg["Start.RunDirectly"]!.GetValue<string>());
            Assert.Equal("False", cfg["Start.OpenEmulatorAfterLaunch"]!.GetValue<string>());
            Assert.Equal("8", cfg["MainFunction.PostActions"]!.GetValue<string>());
            Assert.Equal("keep-me", cfg["CustomUserKey"]!.GetValue<string>());

            var patchedNew = JsonNode.Parse(await File.ReadAllTextAsync(guiNewJsonPath))!.AsObject();
            var newGui = patchedNew["Configurations"]!["MainAcc"]!["Gui"]!.AsObject();
            Assert.Equal("127.0.0.1:16448", newGui["ConnectSettings"]!["Address"]!.GetValue<string>());
            Assert.True(newGui["StartUpSettings"]!["RunDirectly"]!.GetValue<bool>());
            Assert.False(newGui["StartUpSettings"]!["StartEmulator"]!.GetValue<bool>());
            Assert.Equal(8, newGui["PostActions"]!.GetValue<int>());

            // Simulate MAA writing runtime progress into gui.json while running.
            cfg["LastRunTimestamp"] = "2026-12-02T00:00:00Z";
            await File.WriteAllTextAsync(guiJsonPath, patchedGui.ToJsonString());
        }

        // After Dispose: injected keys are restored, but MAA's runtime write is preserved!
        var restoredGui = JsonNode.Parse(await File.ReadAllTextAsync(guiJsonPath))!.AsObject();
        var restoredCfg = restoredGui["Configurations"]!["MainAcc"]!.AsObject();
        Assert.Equal("127.0.0.1:5555", restoredCfg["Connect.Address"]!.GetValue<string>());
        Assert.Equal("False", restoredCfg["Start.RunDirectly"]!.GetValue<string>());
        Assert.Equal("1024", restoredCfg["MainFunction.PostActions"]!.GetValue<string>());
        Assert.Null(restoredCfg["Start.OpenEmulatorAfterLaunch"]);
        Assert.Equal("2026-12-02T00:00:00Z", restoredCfg["LastRunTimestamp"]!.GetValue<string>());

        var restoredNew = JsonNode.Parse(await File.ReadAllTextAsync(guiNewJsonPath))!.AsObject();
        var restoredNewGui = restoredNew["Configurations"]!["MainAcc"]!["Gui"]!.AsObject();
        Assert.Equal("127.0.0.1:5555", restoredNewGui["ConnectSettings"]!["Address"]!.GetValue<string>());
        Assert.False(restoredNewGui["StartUpSettings"]!["RunDirectly"]!.GetValue<bool>());
        Assert.True(restoredNewGui["StartUpSettings"]!["StartEmulator"]!.GetValue<bool>());
        Assert.Equal(1024, restoredNewGui["PostActions"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(ExecutionSessionMode.ChildSession)]
    [InlineData(ExecutionSessionMode.MainDesktop)]
    public async Task MaaRunAdapter_DesktopTargetSwitchesToPcClientAndRunsElevated(ExecutionSessionMode mode)
    {
        var installDir = Path.Combine(_tempDir, $"maa-pc-{mode}");
        var configDir = Path.Combine(installDir, "config");
        Directory.CreateDirectory(configDir);
        var clientPath = Path.Combine(_tempDir, "Arknights.exe");
        await File.WriteAllTextAsync(clientPath, "");

        var guiNewJsonPath = Path.Combine(configDir, "gui.new.json");
        var original = JsonNode.Parse($$"""
        {
          "Current": "Default",
          "Configurations": {
            "Default": {
              "Gui": {
                "ConnectSettings": { "Config": 2, "Address": "127.0.0.1:16384" },
                "StartUpSettings": { "RunDirectly": false, "StartEmulator": true, "StartPcClient": false, "PcClientPath": {{System.Text.Json.JsonSerializer.Serialize(clientPath)}} },
                "PostActions": 0
              }
            }
          }
        }
        """)!.ToJsonString();
        await File.WriteAllTextAsync(guiNewJsonPath, original);

        var manifest = new ScriptManifest
        {
            Id = "maa",
            Name = "MAA",
            Executable = "MAA.exe",
            AppAdapter = ScriptAppAdapter.Maa,
            SupportsDesktop = true,
            SupportsChildSession = true,
            SupportsEmulator = true
        };

        var adapter = new MaaRunAdapter(() => null);
        using (var prepared = await adapter.PrepareAsync(
            manifest, installDir, ExecutionTarget.Desktop(mode), null, isQueueRun: true))
        {
            var gui = JsonNode.Parse(await File.ReadAllTextAsync(guiNewJsonPath))!["Configurations"]!["Default"]!["Gui"]!;
            Assert.Equal(8, gui["ConnectSettings"]!["Config"]!.GetValue<int>());
            Assert.Equal("127.0.0.1:16384", gui["ConnectSettings"]!["Address"]!.GetValue<string>());
            Assert.True(gui["StartUpSettings"]!["RunDirectly"]!.GetValue<bool>());
            Assert.False(gui["StartUpSettings"]!["StartEmulator"]!.GetValue<bool>());
            Assert.True(gui["StartUpSettings"]!["StartPcClient"]!.GetValue<bool>());
            Assert.Equal(8, gui["PostActions"]!.GetValue<int>());

            Assert.True(prepared.Manifest.RequiresAdmin);
            Assert.Equal("Arknights.exe", prepared.Manifest.GameWindow!.Process);
            Assert.False(manifest.RequiresAdmin);
            Assert.Null(manifest.GameWindow);
        }

        var restored = JsonNode.Parse(await File.ReadAllTextAsync(guiNewJsonPath))!["Configurations"]!["Default"]!["Gui"]!;
        Assert.Equal(2, restored["ConnectSettings"]!["Config"]!.GetValue<int>());
        Assert.False(restored["StartUpSettings"]!["RunDirectly"]!.GetValue<bool>());
        Assert.True(restored["StartUpSettings"]!["StartEmulator"]!.GetValue<bool>());
        Assert.False(restored["StartUpSettings"]!["StartPcClient"]!.GetValue<bool>());
        Assert.Equal(0, restored["PostActions"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(ExecutionSessionMode.MainDesktop, 1024, 1088, 1032, 1032)]
    [InlineData(ExecutionSessionMode.ChildSession, 1056, 1024, 1032, 1032)]
    [InlineData(ExecutionSessionMode.MainDesktop, 64, 1024, 8, 1032)]
    [InlineData(ExecutionSessionMode.ChildSession, 1024, 32, 1032, 8)]
    public async Task MaaRunAdapter_PcKeepsOnlyExitClientAlongsideExitSelf(
        ExecutionSessionMode mode, int legacy, int current, int expectedLegacy, int expectedCurrent)
    {
        // ExitSelf = 8, Hibernate = 32, Shutdown = 64, ExitPCClient = 1024.
        var dir = Directory.CreateDirectory(Path.Combine(_tempDir, "config")).FullName;
        var oldPath = Path.Combine(dir, "gui.json");
        var newPath = Path.Combine(dir, "gui.new.json");
        await File.WriteAllTextAsync(oldPath, $$"""
        { "Configurations": { "Main": { "MainFunction.PostActions": "{{legacy}}" } } }
        """);
        await File.WriteAllTextAsync(newPath, $$"""
        { "Current": "Main", "Configurations": { "Main": { "Gui": { "PostActions": {{current}} } } } }
        """);

        void AssertActions(int oldValue, int newValue)
        {
            var oldConfig = JsonNode.Parse(File.ReadAllText(oldPath))!["Configurations"]!["Main"]!;
            var newConfig = JsonNode.Parse(File.ReadAllText(newPath))!["Configurations"]!["Main"]!;
            Assert.Equal(newValue, newConfig["Gui"]!["PostActions"]!.GetValue<int>());
            Assert.Equal(oldValue.ToString(), oldConfig["MainFunction.PostActions"]!.GetValue<string>());
        }

        var adapter = new MaaRunAdapter(() => null);
        using (await adapter.PrepareAsync(new ScriptManifest { Id = "maa", Name = "MAA", Executable = "MAA.exe" },
            _tempDir, ExecutionTarget.Desktop(mode), null, isQueueRun: true))
        {
            AssertActions(expectedLegacy, expectedCurrent);
        }
        AssertActions(legacy, current);
    }

    [Theory]
    [InlineData(ExecutionSessionMode.MainDesktop, 64, 1032, 1088)]
    [InlineData(ExecutionSessionMode.ChildSession, 1088, 8, 64)]
    public async Task MaaRunAdapter_PcKeepsExitClientEditsWhenRestoringOtherActions(
        ExecutionSessionMode mode, int saved, int edited, int expected)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_tempDir, "config")).FullName;
        var oldPath = Path.Combine(dir, "gui.json");
        var newPath = Path.Combine(dir, "gui.new.json");
        async Task WriteActions(int actions)
        {
            await File.WriteAllTextAsync(oldPath, $$"""
            { "Configurations": { "Default": { "MainFunction.PostActions": "{{actions}}" } } }
            """);
            await File.WriteAllTextAsync(newPath, $$"""
            { "Configurations": { "Default": { "Gui": { "PostActions": {{actions}} } } } }
            """);
        }

        await WriteActions(saved);
        var adapter = new MaaRunAdapter(() => null);
        using (await adapter.PrepareAsync(new ScriptManifest { Id = "maa", Name = "MAA", Executable = "MAA.exe" },
            _tempDir, ExecutionTarget.Desktop(mode), null, isQueueRun: true))
        {
            await WriteActions(edited);
        }
        var oldConfig = JsonNode.Parse(await File.ReadAllTextAsync(oldPath))!["Configurations"]!["Default"]!;
        var newConfig = JsonNode.Parse(await File.ReadAllTextAsync(newPath))!["Configurations"]!["Default"]!;
        Assert.Equal(expected.ToString(), oldConfig["MainFunction.PostActions"]!.GetValue<string>());
        Assert.Equal(expected, newConfig["Gui"]!["PostActions"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(ExecutionSessionMode.MainDesktop, "ExitArknights, ExitSelf, SkipOnError, ExitPCClient", 1032)]
    [InlineData(ExecutionSessionMode.ChildSession, "ExitPCClient", 1032)]
    [InlineData(ExecutionSessionMode.MainDesktop, "ExitArknights, ExitSelf, SkipOnError", 8)]
    [InlineData(ExecutionSessionMode.ChildSession, "None", 8)]
    public async Task MaaRunAdapter_PcPreservesStringFlagExitClientInGuiNewJson(
        ExecutionSessionMode mode, string saved, int expectedQueued)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_tempDir, "config")).FullName;
        var newPath = Path.Combine(dir, "gui.new.json");
        await File.WriteAllTextAsync(newPath, $$"""
        { "Current": "Default", "Configurations": { "Default": { "Gui": { "PostActions": {{System.Text.Json.JsonSerializer.Serialize(saved)}} } } } }
        """);

        var adapter = new MaaRunAdapter(() => null);
        using (await adapter.PrepareAsync(new ScriptManifest { Id = "maa", Name = "MAA", Executable = "MAA.exe" },
            _tempDir, ExecutionTarget.Desktop(mode), null, isQueueRun: true))
        {
            var running = JsonNode.Parse(await File.ReadAllTextAsync(newPath))!["Configurations"]!["Default"]!["Gui"]!;
            Assert.Equal(expectedQueued, running["PostActions"]!.GetValue<int>());

            // Simulate MAA v6 saving PostActions back as flag names on exit without changing ExitPCClient.
            var runtimeSaved = expectedQueued == 1032 ? "ExitSelf, ExitPCClient" : "ExitSelf";
            await File.WriteAllTextAsync(newPath, $$"""
            { "Current": "Default", "Configurations": { "Default": { "Gui": { "PostActions": {{System.Text.Json.JsonSerializer.Serialize(runtimeSaved)}} } } } }
            """);
        }

        var restored = JsonNode.Parse(await File.ReadAllTextAsync(newPath))!["Configurations"]!["Default"]!["Gui"]!;
        Assert.Equal(saved, restored["PostActions"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(ExecutionSessionMode.MainDesktop, "ExitArknights, ExitSelf, SkipOnError", "ExitSelf, ExitPCClient", "ExitArknights, ExitSelf, SkipOnError, ExitPCClient")]
    [InlineData(ExecutionSessionMode.MainDesktop, "None", "ExitSelf, ExitPCClient", "ExitPCClient")]
    [InlineData(ExecutionSessionMode.ChildSession, "ExitArknights, ExitSelf, SkipOnError, ExitPCClient", "ExitSelf", "ExitArknights, ExitSelf, SkipOnError")]
    [InlineData(ExecutionSessionMode.ChildSession, "ExitPCClient", "ExitSelf", "None")]
    public async Task MaaRunAdapter_PcKeepsStringFlagExitClientEditsWhenRestoringOtherActions(
        ExecutionSessionMode mode, string saved, string edited, string expected)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_tempDir, "config")).FullName;
        var newPath = Path.Combine(dir, "gui.new.json");
        async Task WriteActions(string actions) => await File.WriteAllTextAsync(newPath, $$"""
        { "Current": "Default", "Configurations": { "Default": { "Gui": { "PostActions": {{System.Text.Json.JsonSerializer.Serialize(actions)}} } } } }
        """);

        await WriteActions(saved);
        var adapter = new MaaRunAdapter(() => null);
        using (await adapter.PrepareAsync(new ScriptManifest { Id = "maa", Name = "MAA", Executable = "MAA.exe" },
            _tempDir, ExecutionTarget.Desktop(mode), null, isQueueRun: true))
        {
            await WriteActions(edited);
        }

        var restored = JsonNode.Parse(await File.ReadAllTextAsync(newPath))!["Configurations"]!["Default"]!["Gui"]!;
        Assert.Equal(expected, restored["PostActions"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(ExecutionSessionMode.MainDesktop, 64, "ExitSelf, ExitPCClient", 1088)]
    [InlineData(ExecutionSessionMode.ChildSession, 1088, "ExitSelf", 64)]
    public async Task MaaRunAdapter_PcKeepsNumericSavedWhenMaaWritesStringFlagsOnExit(
        ExecutionSessionMode mode, int saved, string edited, int expected)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_tempDir, "config")).FullName;
        var newPath = Path.Combine(dir, "gui.new.json");
        await File.WriteAllTextAsync(newPath, $$"""
        { "Current": "Default", "Configurations": { "Default": { "Gui": { "PostActions": {{saved}} } } } }
        """);

        var adapter = new MaaRunAdapter(() => null);
        using (await adapter.PrepareAsync(new ScriptManifest { Id = "maa", Name = "MAA", Executable = "MAA.exe" },
            _tempDir, ExecutionTarget.Desktop(mode), null, isQueueRun: true))
        {
            await File.WriteAllTextAsync(newPath, $$"""
            { "Current": "Default", "Configurations": { "Default": { "Gui": { "PostActions": {{System.Text.Json.JsonSerializer.Serialize(edited)}} } } } }
            """);
        }

        var restored = JsonNode.Parse(await File.ReadAllTextAsync(newPath))!["Configurations"]!["Default"]!["Gui"]!;
        Assert.Equal(expected, restored["PostActions"]!.GetValue<int>());
    }

    [Fact]
    public async Task MaaRunAdapter_FillsMissingPcClientPathAndKeepsIt()
    {
        var installDir = Path.Combine(_tempDir, "maa-pc-detect");
        var configDir = Path.Combine(installDir, "config");
        Directory.CreateDirectory(configDir);
        var gameDir = Path.Combine(_tempDir, "Hypergryph Launcher", "games", "Arknights");
        Directory.CreateDirectory(gameDir);
        var clientPath = Path.Combine(gameDir, "Arknights.exe");
        await File.WriteAllTextAsync(clientPath, "");

        var guiNewJsonPath = Path.Combine(configDir, "gui.new.json");
        await File.WriteAllTextAsync(guiNewJsonPath, """
        { "Current": "Default", "Configurations": { "Default": { "Gui": { "StartUpSettings": { "PcClientPath": "D:/gone/Arknights.exe", "StartPcClient": false } } } } }
        """);

        var manifest = new ScriptManifest
        {
            Id = "maa",
            Name = "MAA",
            Executable = "MAA.exe",
            AppAdapter = ScriptAppAdapter.Maa,
            SupportsDesktop = true,
            SupportsChildSession = true,
            SupportsEmulator = true
        };

        var adapter = new MaaRunAdapter(() => clientPath);
        using (await adapter.PrepareAsync(
            manifest, installDir, ExecutionTarget.Desktop(ExecutionSessionMode.ChildSession), null, isQueueRun: true))
        {
            var startUp = JsonNode.Parse(await File.ReadAllTextAsync(guiNewJsonPath))!["Configurations"]!["Default"]!["Gui"]!["StartUpSettings"]!;
            Assert.Equal(clientPath, startUp["PcClientPath"]!.GetValue<string>());
            Assert.True(startUp["StartPcClient"]!.GetValue<bool>());
        }

        // The found path stays, like one chosen in MAA; the run-only switch is restored.
        var restored = JsonNode.Parse(await File.ReadAllTextAsync(guiNewJsonPath))!["Configurations"]!["Default"]!["Gui"]!["StartUpSettings"]!;
        Assert.Equal(clientPath, restored["PcClientPath"]!.GetValue<string>());
        Assert.False(restored["StartPcClient"]!.GetValue<bool>());

        // The launcher folder (registry InstallLocation) and an uninstaller value both lead to the client.
        var launcherDir = Path.Combine(_tempDir, "Hypergryph Launcher");
        Assert.Equal(clientPath, ArknightsPcClientLocator.FromCandidates([Path.Combine(_tempDir, "nothing"), launcherDir]));
        Assert.Equal(launcherDir, ArknightsPcClientLocator.DirectoryOfExecutable($"\"{Path.Combine(launcherDir, "uninst.exe")}\",0"));
    }

    [Fact]
    public async Task MaaRunAdapter_EmulatorTargetLeavesPcMode()
    {
        var installDir = Path.Combine(_tempDir, "maa-emu-from-pc");
        var configDir = Path.Combine(installDir, "config");
        Directory.CreateDirectory(configDir);
        var guiNewJsonPath = Path.Combine(configDir, "gui.new.json");
        await File.WriteAllTextAsync(guiNewJsonPath, """
        { "Current": "Default", "Configurations": { "Default": { "Gui": { "ConnectSettings": { "Config": 8 } } } } }
        """);

        var manifest = new ScriptManifest
        {
            Id = "maa",
            Name = "MAA",
            Executable = "MAA.exe",
            AppAdapter = ScriptAppAdapter.Maa,
            SupportsEmulator = true
        };
        var emu = new EmulatorInstanceInfo(
            "mumu:test", EmulatorType.MuMu, "MuMu模拟器", @"C:\MuMu\shell\MuMuManager.exe",
            "0", "明日方舟", EmulatorInstanceStatus.Online, "127.0.0.1:16384");

        var adapter = new MaaRunAdapter();
        using (var prepared = await adapter.PrepareAsync(
            manifest, installDir, ExecutionTarget.Emulator(emu), null, isQueueRun: true))
        {
            var gui = JsonNode.Parse(await File.ReadAllTextAsync(guiNewJsonPath))!["Configurations"]!["Default"]!["Gui"]!;
            Assert.Equal(0, gui["ConnectSettings"]!["Config"]!.GetValue<int>());
            Assert.False(prepared.Manifest.RequiresAdmin);
        }

        var restored = JsonNode.Parse(await File.ReadAllTextAsync(guiNewJsonPath))!["Configurations"]!["Default"]!["Gui"]!;
        Assert.Equal(8, restored["ConnectSettings"]!["Config"]!.GetValue<int>());
    }

    [Fact]
    public async Task MaaRunAdapter_ManualLaunchDoesNotTouchConfig()
    {
        var installDir = Path.Combine(_tempDir, "maa-manual");
        var configDir = Path.Combine(installDir, "config");
        Directory.CreateDirectory(configDir);

        var guiJsonPath = Path.Combine(configDir, "gui.json");
        var original = """{"Global":{"Current":"Default"},"Configurations":{"Default":{"Start.RunDirectly":"False"}}}""";
        await File.WriteAllTextAsync(guiJsonPath, original);

        var manifest = new ScriptManifest
        {
            Id = "maa",
            Name = "MAA",
            Executable = "MAA.exe",
            AppAdapter = ScriptAppAdapter.Maa,
            SupportsDesktop = false,
            SupportsEmulator = true
        };

        var adapter = new MaaRunAdapter();
        using var prepared = await adapter.PrepareAsync(
            manifest, installDir, ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop), null, isQueueRun: false);

        Assert.Equal(original, await File.ReadAllTextAsync(guiJsonPath));
    }

    [Fact]
    public async Task MaaFrameworkAdapter_ReadsInterfaceAndPatchesPiConfigForHybridTargets()
    {
        var installDir = Path.Combine(_tempDir, "maafw-app");
        var configDir = Path.Combine(installDir, "config");
        var emuDir = Path.Combine(_tempDir, "mumu", "shell");
        Directory.CreateDirectory(configDir);
        Directory.CreateDirectory(emuDir);

        var fakeAdb = Path.Combine(emuDir, "adb.exe");
        await File.WriteAllTextAsync(fakeAdb, "");

        await File.WriteAllTextAsync(Path.Combine(installDir, "interface.json"), """
        {
          "name": "MaaSample",
          "version": "1.2.3",
          "controller": [
            { "name": "安卓端", "type": "Adb" },
            { "name": "PC 端", "type": "Win32" }
          ],
          "resource": [
            { "name": "官服" }
          ],
          "task": [
            { "name": "日常", "entry": "Daily" }
          ]
        }
        """);

        var piConfigPath = Path.Combine(configDir, "maa_pi_config.json");
        await File.WriteAllTextAsync(piConfigPath, """
        {
          "controller": { "name": "PC 端", "type": "Win32" },
          "adb": { "adb_path": "old-adb.exe", "address": "127.0.0.1:5555" },
          "resource": "官服"
        }
        """);

        var iface = MaaFrameworkInterfaceReader.TryRead(installDir);
        Assert.NotNull(iface);
        Assert.True(iface!.SupportsAdb);
        Assert.True(iface.SupportsWin32);
        Assert.Equal("安卓端", iface.FindControllerName("Adb"));
        Assert.Equal("PC 端", iface.FindControllerName("Win32"));

        var manifest = new ScriptManifest
        {
            Id = "maafw-sample",
            Name = "MaaSample",
            Executable = "MaaPiCli.exe",
            Arguments = "-d --addr {adbAddress} --ctrl {controllerType}",
            AppAdapter = ScriptAppAdapter.MaaFramework,
            SupportsDesktop = true,
            SupportsChildSession = true,
            SupportsEmulator = true
        };

        var emu = new EmulatorInstanceInfo(
            "mumu:1", EmulatorType.MuMu, "MuMu模拟器", Path.Combine(emuDir, "MuMuManager.exe"),
            "1", "MuMu #1", EmulatorInstanceStatus.Online, "127.0.0.1:16416");

        var adapter = new MaaFrameworkRunAdapter();

        // 1. Emulator target
        using (var prepared = await adapter.PrepareAsync(
            manifest, installDir, ExecutionTarget.Emulator(emu), null, isQueueRun: true))
        {
            Assert.Equal("-d --addr 127.0.0.1:16416 --ctrl Adb", prepared.ArgumentsOverride);

            var patched = JsonNode.Parse(await File.ReadAllTextAsync(piConfigPath))!.AsObject();
            Assert.Equal("Adb", patched["controller"]!["type"]!.GetValue<string>());
            Assert.Equal("安卓端", patched["controller"]!["name"]!.GetValue<string>());
            Assert.Equal("127.0.0.1:16416", patched["adb"]!["address"]!.GetValue<string>());
            Assert.Equal(fakeAdb, patched["adb"]!["adb_path"]!.GetValue<string>());
        }

        // Restored after dispose
        var restored = JsonNode.Parse(await File.ReadAllTextAsync(piConfigPath))!.AsObject();
        Assert.Equal("Win32", restored["controller"]!["type"]!.GetValue<string>());
        Assert.Equal("127.0.0.1:5555", restored["adb"]!["address"]!.GetValue<string>());
        Assert.Equal("old-adb.exe", restored["adb"]!["adb_path"]!.GetValue<string>());

        // 2. Desktop target
        using (var preparedDesktop = await adapter.PrepareAsync(
            manifest, installDir, ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop), null, isQueueRun: true))
        {
            Assert.Equal("-d --addr  --ctrl Win32", preparedDesktop.ArgumentsOverride);
            var patched = JsonNode.Parse(await File.ReadAllTextAsync(piConfigPath))!.AsObject();
            Assert.Equal("Win32", patched["controller"]!["type"]!.GetValue<string>());
            Assert.Equal("PC 端", patched["controller"]!["name"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task StateStore_PersistsDesktopToggleAndSelectedEmulatorKeys()
    {
        var paths = new AppPaths(_tempDir);
        var store = new StateStoreService(paths);

        var state = new AppState();
        state.Scripts["hybrid-app"] = new InstalledScriptState
        {
            ScriptId = "hybrid-app",
            PreferredSessionMode = ExecutionSessionMode.MainDesktop,
            DesktopTargetEnabled = true,
            SelectedEmulatorInstanceKeys = ["mumu:path::0", "mumu:path::1"],
            AutoUpdateBeforeQueue = true
        };

        await store.SaveAsync(state);
        var loaded = store.Load();

        Assert.True(loaded.Scripts.TryGetValue("hybrid-app", out var saved));
        Assert.Equal(ExecutionSessionMode.MainDesktop, saved!.PreferredSessionMode);
        Assert.True(saved.DesktopTargetEnabled);
        Assert.Equal(["mumu:path::0", "mumu:path::1"], saved.SelectedEmulatorInstanceKeys);
        Assert.True(saved.AutoUpdateBeforeQueue);
    }

    [Fact]
    public void ExecutionTarget_PcClientDesktopTargetHasDistinctPcClientLabel()
    {
        var desktopMain = ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop);
        var desktopChild = ExecutionTarget.Desktop(ExecutionSessionMode.ChildSession);
        var pcMain = ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop, isPcClient: true);
        var pcChild = ExecutionTarget.Desktop(ExecutionSessionMode.ChildSession, isPcClient: true);

        Assert.NotEqual(desktopMain.ShortDisplayName, pcMain.ShortDisplayName);
        Assert.NotEqual(desktopChild.ShortDisplayName, pcChild.ShortDisplayName);
        Assert.Contains("PC", pcMain.DisplayName, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("PC", pcChild.DisplayName, StringComparison.OrdinalIgnoreCase);
    }
}
