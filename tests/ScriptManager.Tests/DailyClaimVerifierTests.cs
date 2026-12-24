using System.Drawing;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

namespace ScriptManager.Tests;

public sealed class DailyClaimVerifierTests : IDisposable
{
    private const string Script = "sample";
    private const string Target = "desktop:MainDesktop";
    private const string TaskId = "daily";
    private readonly AppPaths _paths = new(Path.Combine(Path.GetTempPath(), "ok-claim-" + Guid.NewGuid().ToString("N")));
    private readonly string _alias = Guid.NewGuid().ToString("N");
    private string Root => Path.Combine(_paths.BaseDirectory, "custom", "claim-profiles");
    private string Profile => Path.Combine(Root, Script + ".json");
    private readonly int _reset = (DateTime.Now.Hour + 12) % 24;

    public DailyClaimVerifierTests()
    {
        _paths.EnsureDirectoriesExist();
        Directory.CreateDirectory(Root);
        SaveFrame(Path.Combine(Root, "before.png"), "pending");
        SaveFrame(Path.Combine(Root, "after.png"), "claimed");
        WriteProfile();
    }

    private void WriteProfile(int enabled = 1, bool overlap = false)
    {
        static object Region(int x, string file = "after.png") => new { File = file, X = x, Y = 16, Width = 32, Height = 32 };
        File.WriteAllText(Profile, JsonSerializer.Serialize(new
        {
            ScriptId = Script, ResetHour = _reset, DailyTasks = new[] { TaskId },
            Bindings = Enumerable.Range(0, Math.Max(1, enabled)).Select(i => new
            {
                TargetKey = Target, Enabled = i < enabled, AccountKey = i == 0 ? _alias : Guid.NewGuid().ToString("N"),
                Identity = new[] { Region(overlap ? 80 : 0) }
            }),
            Panel = new[] { Region(40) },
            Claimed = new[] { Region(80), Region(120) },
            Pending = new[] { Region(80, "before.png"), Region(120, "before.png") }
        }));
        foreach (var file in Directory.GetFiles(Root))
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-5));
    }

    // Independent calibration PNGs and captured JPEGs. Four regions represent an opaque identity,
    // the daily tab and two separate tiers. Unrelated screen pixels may change throughout a run.
    private static void SaveFrame(string path, string state)
    {
        using var image = new Bitmap(160, 90);
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(Color.DarkSlateGray);
            void Draw(int x, bool positive)
            {
                g.FillRectangle(Brushes.Black, x, 16, 32, 32);
                g.FillRectangle(Brushes.White, x + (positive ? 0 : 16), 16, 16, 32);
            }
            Draw(0, state is not ("other" or "hud"));
            if (state is "dim" or "top" or "bottom")
            {
                int y = state == "bottom" ? 32 : 16;
                int height = state == "dim" ? 32 : 16;
                g.FillRectangle(Brushes.LightGray, 0, y, 16, height);
                g.FillRectangle(Brushes.DarkSlateGray, 16, y, 16, height);
            }
            Draw(40, state is not ("weekly" or "hud"));
            Draw(80, state != "pending");
            Draw(120, state is not ("pending" or "partial"));
        }
        image.Save(path, path.EndsWith(".png", StringComparison.Ordinal) ? ImageFormat.Png : ImageFormat.Jpeg);
    }

    private RunHistoryItem Record(string frames = "pending,claimed", int exitCode = 0)
    {
        var began = DateTimeOffset.Now;
        var directory = RunMonitor.NewReportDirectory(_paths, Script, began);
        var folder = Directory.CreateDirectory(Path.Combine(directory, "frames"));
        using var monitor = new RunMonitor(
            new ScriptManifest { Id = Script, Name = "Sample", GameWindow = new GameWindowSpec { Process = "Game.exe" } },
            ExecutionSessionMode.MainDesktop, "sample", directory,
            new RunMonitorOptions(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(2), KeepAllFrames: true),
            new LogHubService(_paths));
        var i = 0;
        foreach (var state in frames.Split(','))
        {
            var kind = state == "app" ? RunFrameKinds.App : RunFrameKinds.Game;
            var file = $"{++i:D5}-{kind}.jpg";
            SaveFrame(Path.Combine(folder.FullName, file), state);
            monitor.AddFrame(new RunFrame(i, DateTimeOffset.Now, kind, file, 160, 90, -1, null));
        }
        var result = new ScriptRunResult(Script, exitCode, false);
        var report = monitor.Finish(result);
        var item = new RunHistoryItem
        {
            ScriptId = Script, TaskName = TaskId, AttemptId = Guid.NewGuid(), TargetKey = Target,
            ReportId = monitor.ReportId, ReportPath = report, StartedAt = began, EndedAt = DateTimeOffset.Now,
            Status = result.GetHistoryStatus(), ExitCode = exitCode
        };
        var scope = DailyAttemptPolicy.Resolve(_paths, Script, TaskId, Target, null, 4, began);
        DailyAttemptPolicy.RecordDispatch(item, scope, [], []);
        return item;
    }

    private DailyClaimResult Verify(RunHistoryItem item) =>
        DailyClaimVerifier.Verify(item, _alias, item.GameDay!.Value, _reset, _paths);

    private bool Skip(RunHistoryItem item) =>
        DailyAttemptPolicy.ShouldSkip(new(SkipIfDone: true),
            new(item.ScriptId, item.TaskName, item.TargetKey!, item.AccountKey, item.GameDay!.Value, _reset),
            [item], [], item.EndedAt, Verify);

    private static string Hash(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private void WriteLightingProfile(Action<JsonObject>? change = null)
    {
        var alternate = Path.Combine(Root, "low.png");
        SaveFrame(alternate, "dim");
        var settings = JsonNode.Parse(File.ReadAllText(Profile))!;
        var binding = settings["Bindings"]![0]!;
        binding["Identity"] = JsonSerializer.SerializeToNode(new[]
        {
            new ClaimRegion("after.png", 0, 16, 32, 16),
            new ClaimRegion("after.png", 0, 32, 32, 16)
        });
        var variant = new JsonObject
        {
            ["File"] = "low.png", ["AccountKey"] = _alias, ["Sha256"] = Hash(alternate),
            ["BaseSha256"] = Hash(Path.Combine(Root, "after.png"))
        };
        change?.Invoke(variant);
        binding["IdentityVariants"] = new JsonArray(variant);
        File.WriteAllText(Profile, settings.ToJsonString());
    }

    [Fact]
    public void LightingVariantsRequireOneEntireRoleOnASingleFrame()
    {
        Assert.False(Verify(Record("pending,dim")).Completed);
        WriteLightingProfile();
        Assert.True(Verify(Record()).Completed);
        var dim = Record("pending,dim");
        Assert.True(Verify(dim).Completed);
        Assert.True(Skip(dim));
        Assert.False(Verify(Record("pending,top")).Completed);
        Assert.False(Verify(Record("top,bottom")).Completed);
        Assert.False(Verify(Record("dim,other")).Completed);
        Assert.False(Verify(Record("dim,partial")).Completed);
        SaveFrame(Path.Combine(Root, "low.png"), "other");
        Assert.False(Skip(dim));
    }

    [Theory]
    [InlineData("AccountKey")]
    [InlineData("Sha256")]
    [InlineData("BaseSha256")]
    [InlineData("File")]
    [InlineData("X")]
    public void MisboundOrModifiedVariantCannotAuthorizeEvenAnOtherwiseValidRun(string field)
    {
        WriteLightingProfile(v => v[field] = field == "File" ? "../other.png" : "invalid");
        var item = Record();
        Assert.False(Verify(item).Completed);
        Assert.False(Skip(item));
    }

    [Fact]
    public void VariantCalibrationCannotBeReplayedAsAnIndependentGameFrame()
    {
        var path = Path.Combine(Root, "dim.jpg");
        SaveFrame(path, "dim");
        WriteLightingProfile(v =>
        {
            v["File"] = "dim.jpg";
            v["Sha256"] = Hash(path);
        });
        var item = Record("pending,dim");
        Assert.Equal("game-frame-invalid", Verify(item).Reason);
        Assert.False(Skip(item));
    }

    [Fact]
    public void DisabledRolesCannotLendTheirCalibrationToTheActiveAccount()
    {
        WriteLightingProfile();
        var settings = JsonNode.Parse(File.ReadAllText(Profile))!;
        settings["Bindings"]!.AsArray().Add(JsonSerializer.SerializeToNode(new ClaimBinding(
            Target, false, Guid.NewGuid().ToString("N"), [new("LOW.png", 0, 16, 32, 32)])));
        File.WriteAllText(Profile, settings.ToJsonString());
        var item = Record("pending,dim");
        Assert.Equal("templates-missing", Verify(item).Reason);
        Assert.False(Skip(item));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RenamedCopyOfAnotherRolesImageCannotBeUsedAsALightingVariant(bool copied)
    {
        WriteLightingProfile();
        var candidate = Path.Combine(Root, "low.png");
        var inactive = Path.Combine(Root, "inactive-role.png");
        SaveFrame(inactive, "other");
        if (copied) File.Copy(inactive, candidate, overwrite: true);
        var settings = JsonNode.Parse(File.ReadAllText(Profile))!;
        settings["Bindings"]![0]!["IdentityVariants"]![0]!["Sha256"] = Hash(candidate);
        settings["Bindings"]!.AsArray().Add(JsonSerializer.SerializeToNode(new ClaimBinding(
            Target, false, Guid.NewGuid().ToString("N"), [new("inactive-role.png", 0, 16, 32, 32)])));
        File.WriteAllText(Profile, settings.ToJsonString());
        var item = Record(copied ? "pending,other" : "pending,dim");
        Assert.Equal(!copied, Verify(item).Completed);
        Assert.Equal(!copied, Skip(item));
    }

    [Fact]
    public void ASecondFilenameCannotTurnTheBaseImageIntoAnIndependentVariant()
    {
        WriteLightingProfile(v =>
        {
            File.Copy(Path.Combine(Root, "after.png"), Path.Combine(Root, "low.png"), overwrite: true);
            v["Sha256"] = Hash(Path.Combine(Root, "low.png"));
        });
        Assert.Equal("templates-missing", Verify(Record()).Reason);
    }

    [Fact]
    public void VariantProfilesCannotReviveAnOldManifestOrRebindAnAlreadyCompletedAttempt()
    {
        WriteLightingProfile();
        var item = Record("pending,dim");
        Assert.True(Skip(item));
        var manifestPath = Path.Combine(Path.GetDirectoryName(item.ReportPath!)!, "evidence.json");
        var old = JsonNode.Parse(File.ReadAllText(manifestPath))!;
        old["SchemaVersion"] = 1;
        File.WriteAllText(manifestPath, old.ToJsonString());
        Assert.Equal("report-mismatch", Verify(item).Reason);
        Assert.False(Skip(item));

        var fresh = Record("pending,dim");
        Assert.True(Skip(fresh));
        File.SetLastWriteTimeUtc(Path.Combine(Root, "low.png"), fresh.EndedAt.UtcDateTime.AddMinutes(1));
        Assert.False(Skip(fresh));
    }

    // Synthetic equal-sized glyphs reproduce the substitution counts without shipping any
    // screen captures, UID digits or actual account keys. Both backgrounds must pass unmodified.
    [Theory]
    [InlineData("ABCDEFGG", false, 54)]
    [InlineData("ABCDEFGG", true, 54)]
    [InlineData("ABCDEFGHH", false, 70)]
    [InlineData("AAABBBCCDEFG", true, 118)]
    public void AOneGlyphSubstitutionCannotMatchAnyReference(string symbols, bool dim, int expected)
    {
        using var frame = new Bitmap(Path.Combine(Root, "after.png"));
        void Draw(string label, bool lowLight)
        {
            using var graphics = Graphics.FromImage(frame);
            var dark = lowLight ? Brushes.DarkSlateGray : Brushes.Black;
            var light = lowLight ? Brushes.LightGray : Brushes.White;
            for (int i = 0; i < label.Length; i++)
                for (int col = 0; col < 4; col++)
                    for (int row = 0; row < 4; row++)
                    {
                        var bits = (label[i] - 'A' + 1) & (row * 4 + col);
                        bool bright = (System.Numerics.BitOperations.PopCount((uint)bits) & 1) == 1;
                        graphics.FillRectangle(bright ? light : dark, 8 + 12 * i + col * 3, 56 + row * 6, 3, 6);
                    }
        }
        string normal = Path.Combine(Root, "normal.png"), shadow = Path.Combine(Root, "shadow.png");
        Draw(symbols, false);
        frame.Save(normal, ImageFormat.Png);
        Draw(symbols, true);
        frame.Save(shadow, ImageFormat.Png);
        var binding = new ClaimBinding(Target, true, _alias,
            [new("normal.png", 8, 56, symbols.Length * 12, 24)],
            [new(_alias, "shadow.png", Hash(shadow), Hash(normal))]);
        var profile = JsonSerializer.Deserialize<DailyClaimProfile>(File.ReadAllText(Profile))!;
        var templates = DailyClaimTemplates.Load(Root, profile with { Bindings = [binding] }, binding, null)!;
        Draw(symbols, dim);
        Assert.Equal(new DailyFrameObservation(true, true, true, false), templates.Observe(frame));

        int count = 0;
        for (int i = 0; i < symbols.Length; i++)
            foreach (var replacement in symbols)
            {
                if (replacement == symbols[i]) continue;
                var altered = symbols.ToCharArray();
                altered[i] = replacement;
                Draw(new string(altered), dim);
                Assert.Equal(new DailyFrameObservation(true, false, true, false), templates.Observe(frame));
                count++;
            }
        Assert.Equal(expected, count);
    }

    [Theory]
    [InlineData("replay.html")]
    [InlineData("report.html")]
    [InlineData("evidence.json")]
    [InlineData("frames/00002-game.jpg")]
    public void NativeReplayIsRecheckedEvenWhenCachedHistorySaysCompleted(string file)
    {
        var item = Record();
        var result = Verify(item);
        Assert.True(result.Completed, result.Reason);
        Assert.True(result.ScreenshotMatched);
        Assert.Equal("00002-game.jpg", result.PostClaimFile);
        item.Completed = item.ScreenshotMatched = true;
        Assert.True(Skip(item));
        var path = Path.Combine(Path.GetDirectoryName(item.ReportPath!)!, file);
        if (file.EndsWith(".jpg", StringComparison.Ordinal)) SaveFrame(path, "other");
        else if (file == "evidence.json") File.Delete(path);
        else File.WriteAllText(path, "<html>different run</html>");
        Assert.False(Skip(item));
        Assert.False(Verify(item).Completed);
    }

    [Theory]
    [InlineData("pending,other")]
    [InlineData("pending,weekly")]
    [InlineData("pending,partial")]
    [InlineData("pending,claimed,partial")]
    [InlineData("pending,claimed,other")]
    [InlineData("pending,app,claimed")]
    [InlineData("claimed,claimed")]
    [InlineData("claimed,app")]
    [InlineData("app,app")]
    [InlineData("claimed")]
    public void AmbiguousOrIncompleteDailyScreensCannotPass(string frames)
    {
        var item = Record(frames);
        Assert.False(Verify(item).Completed);
        Assert.False(Skip(item));
    }

    private static RunEvidenceManifest Evidence(RunHistoryItem item) =>
        JsonSerializer.Deserialize<RunEvidenceManifest>(File.ReadAllText(
            Path.Combine(Path.GetDirectoryName(item.ReportPath!)!, "evidence.json")))!;

    [Fact]
    public void LauncherCanCrossResetOnlyWhenARealDispatchTimeIsKnown()
    {
        var item = Record("weekly,pending,claimed");
        item.StartedAt = item.StartedAt.AddDays(-1);
        foreach (var file in Directory.GetFiles(Root))
        {
            File.SetCreationTimeUtc(file, item.StartedAt.UtcDateTime.AddMinutes(-5));
            File.SetLastWriteTimeUtc(file, item.StartedAt.UtcDateTime.AddMinutes(-5));
        }
        Assert.False(Verify(item).Completed);
        var evidence = Evidence(item);
        item.AssistantStartedAt = evidence.StartedAt.AddTicks(-1);
        Assert.False(Verify(item).Completed);
        item.AssistantStartedAt = evidence.EndedAt;
        Assert.False(Verify(item).Completed);
        item.AssistantStartedAt = evidence.Frames[1].Time;
        var result = Verify(item);
        Assert.True(result.Completed, result.Reason);
        SaveFrame(Path.Combine(Path.GetDirectoryName(item.ReportPath!)!, "frames", "00001-game.jpg"), "other");
        Assert.Equal("game-frame-invalid", Verify(item).Reason);
    }

    [Theory]
    [InlineData("claimed,weekly,hud", "post-claim-unverified")]
    [InlineData("pending,claimed", "replay-insufficient")]
    public void PreflightFramesAreNotRewardEvidence(string frames, string reason)
    {
        var item = Record(frames);
        item.AssistantStartedAt = Evidence(item).Frames[1].Time;
        Assert.Equal(reason, Verify(item).Reason);
        Assert.False(Skip(item));
    }

    [Fact]
    public void LauncherScreensAtBothEndsAreNotAnInterruptionInGame()
    {
        var result = Verify(Record("app,pending,claimed,app"));
        Assert.True(result.Completed, result.Reason);
        Assert.Equal("00003-game.jpg", result.PostClaimFile);
    }

    [Fact]
    public void NonZeroExitAndObservedScreenshotAreReportedSeparately()
    {
        var result = Verify(Record(exitCode: 2));
        Assert.True(result.ScreenshotMatched, result.Reason);
        Assert.False(result.Completed);
    }

    [Fact]
    public void UntrustedAccountAndScopeAreNotAccepted()
    {
        var item = Record();
        Assert.False(DailyClaimVerifier.Verify(item, "another", item.GameDay!.Value, _reset, _paths).Completed);
        Assert.False(DailyClaimVerifier.Verify(item, _alias, item.GameDay!.Value.AddDays(1), _reset, _paths).Completed);
        Assert.False(DailyClaimVerifier.Verify(item, _alias, item.GameDay!.Value, (_reset + 1) % 24, _paths).Completed);
        item.TaskName = "weekly";
        Assert.False(Verify(item).Completed);
        item.TaskName = TaskId;
        item.ReportId = Guid.NewGuid();
        Assert.False(Verify(item).Completed);
    }

    [Fact]
    public void MissingAmbiguousAndDisabledBindingsCannotSelectAnAccount()
    {
        Assert.Equal(_alias, DailyClaimVerifier.ResolveAccountKey(_paths, Script, Target, null));
        Assert.Equal(_reset, DailyClaimVerifier.ResolveResetHour(_paths, Script, 5));
        Assert.Null(DailyClaimVerifier.ResolveAccountKey(_paths, Script, "other", null));
        WriteProfile(enabled: 2);
        Assert.Null(DailyClaimVerifier.ResolveAccountKey(_paths, Script, Target, null));
        WriteProfile(enabled: 0);
        Assert.Null(DailyClaimVerifier.ResolveAccountKey(_paths, Script, Target, null));
        File.WriteAllText(Profile, "{");
        Assert.Null(DailyClaimVerifier.ResolveAccountKey(_paths, Script, Target, null));
        Assert.Equal(5, DailyClaimVerifier.ResolveResetHour(_paths, Script, 5));
        Assert.Equal("A1B2C3D4E5F67890", DailyClaimVerifier.ResolveAccountKey(_paths, "m7a", Target, "A1B2C3D4E5F67890"));
        Assert.Null(DailyClaimVerifier.ResolveAccountKey(_paths, "m7a", Target, "all"));
        Assert.Null(DailyClaimVerifier.ResolveAccountKey(_paths, "m7a", Target, null));
    }

    [Fact]
    public void TemplatesCannotUseTheRewardAsIdentityOrCalibrateAfterTheRun()
    {
        WriteProfile(overlap: true);
        Assert.False(Verify(Record()).Completed);
        WriteProfile();
        var item = Record();
        File.SetLastWriteTimeUtc(Path.Combine(Root, "after.png"), item.EndedAt.UtcDateTime.AddSeconds(1));
        Assert.False(Verify(item).Completed);
    }

    [Fact]
    public void ExactDuplicateOfCalibrationImageIsNotAnIndependentObservation()
    {
        var copy = Path.Combine(Root, "after.jpg");
        SaveFrame(copy, "claimed");
        File.Copy(copy, Path.Combine(Root, "after.png"), overwrite: true);
        WriteProfile();
        Assert.Equal("game-frame-invalid", Verify(Record()).Reason);
    }

    [Fact]
    public void UnboundFixturesCanTestOnlyTheKnownRegions()
    {
        File.WriteAllText(Profile, JsonSerializer.Serialize(new
        {
            ScriptId = Script,
            Panel = new[] { new { File = "before.png", X = 40, Y = 16, Width = 32, Height = 32 } }
        }));
        DailyFrameObservation? Observe(string path) =>
            DailyClaimVerifier.InspectFrame(_paths, Script, "-", null, Path.Combine(Root, path));
        Assert.Equal(new DailyFrameObservation(true, false, false, false, true), Observe("before.png"));
        Assert.Equal(new DailyFrameObservation(true, false, false, false), Observe("after.png"));
        Assert.Null(Observe("missing.png"));
        Assert.Null(Observe("sample.json"));
        Assert.Null(DailyClaimVerifier.ResolveAccountKey(_paths, Script, Target, null));
        Assert.False(Verify(Record()).Completed);
    }

    [Fact]
    public void OfflineFrameChecksExposeOnlyObservationsAndWriteNoHistory()
    {
        var path = Path.Combine(_paths.BaseDirectory, "qa.jpg");
        DailyFrameObservation? Observe(string state)
        {
            SaveFrame(path, state);
            return DailyClaimVerifier.InspectFrame(_paths, Script, Target, null, path);
        }
        Assert.Equal(new DailyFrameObservation(true, true, false, true), Observe("pending"));
        Assert.Equal(new DailyFrameObservation(true, true, true, false), Observe("claimed"));
        Assert.Equal(new DailyFrameObservation(true, false, true, false), Observe("other"));
        Assert.Equal(new DailyFrameObservation(false, false, false, false), Observe("weekly"));
        Assert.False(File.Exists(_paths.StateFilePath));
        Assert.False(Directory.Exists(RunMonitor.ReportsRoot(_paths)));
    }

    [Theory]
    [InlineData("verified")]
    [InlineData("missing")]
    [InlineData("changed")]
    [InlineData("cross-run")]
    [InlineData("failed")]
    [InlineData("cleaned")]
    public async Task HistoryAnnotatesOnlyTheOriginalReportAndKeepsCaptureEvidenceUnchanged(string scenario)
    {
        var item = Record(exitCode: scenario == "failed" ? 1 : 0);
        var result = Verify(item);
        Assert.True(result.ScreenshotMatched);
        Assert.Equal(scenario != "failed", result.Completed);
        item.Completed = result.Completed;
        item.ScreenshotMatched = result.ScreenshotMatched;
        item.ClaimReason = result.Reason;
        item.PostClaimFile = result.PostClaimFile;
        var directory = Path.GetDirectoryName(item.ReportPath!)!;
        var manifest = Path.Combine(directory, "evidence.json");
        var replay = Path.Combine(directory, "replay.html");
        var post = Path.Combine(directory, "frames", item.PostClaimFile!);
        var before = (File.ReadAllText(manifest), File.ReadAllText(replay));
        if (scenario == "missing") File.Delete(post);
        if (scenario == "changed") SaveFrame(post, "other");
        if (scenario == "cross-run") item.ReportPath = Record().ReportPath;
        if (scenario == "cleaned") File.Delete(item.ReportPath!);

        var store = new RunHistoryStoreService(_paths);
        var entry = new RunHistoryEntry { StartedAt = item.StartedAt, EndedAt = item.EndedAt, Items = [item] };
        Assert.True(await store.TrySaveCheckpointAsync(entry));
        await store.IndexReady;
        Assert.Equal(before, (File.ReadAllText(manifest), File.ReadAllText(replay)));
        if (scenario == "cleaned")
        {
            Assert.False(File.Exists(item.ReportPath));
            Assert.Contains(store.Load(), e => e.Id == entry.Id);
            return;
        }

        var html = File.ReadAllText(item.ReportPath!);
        Assert.Equal(scenario == "verified", html.Contains("当时已核实领取", StringComparison.Ordinal));
        Assert.Equal(scenario != "cross-run", html.Contains("第 1 次尝试", StringComparison.Ordinal));
        Assert.Equal(scenario is "verified" or "failed", html.Contains("查看领取后截图", StringComparison.Ordinal));
        if (scenario == "verified")
        {
            Assert.True(Verify(item).Completed);
            Assert.True(Skip(item));
            Assert.Contains("href=\"frames/00002-game.jpg\">查看领取后截图", html);
            Assert.DoesNotContain(_alias, html);
        }
        if (scenario == "failed") Assert.Contains("运行失败", html);
        if (scenario == "cross-run") Assert.DoesNotContain("第 1 次尝试", File.ReadAllText(Path.Combine(directory, "report.html")));
        item.RunCount = 9;
        await store.AddAsync(entry);
        await store.IndexReady;
        Assert.Equal(html, File.ReadAllText(item.ReportPath!));
    }

    public void Dispose()
    {
        var root = new DirectoryInfo(_paths.BaseDirectory);
        if (root.Name.StartsWith("ok-claim-", StringComparison.Ordinal) &&
            root.Parent!.FullName.Equals(Path.TrimEndingDirectorySeparator(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
            root.Delete(recursive: true);
    }
}
