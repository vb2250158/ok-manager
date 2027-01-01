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
    internal static void SaveFrame(string path, string state, Action<Graphics>? overlay = null)
    {
        var parts = state.Split('/', 2);
        var panel = parts.Length == 2 ? parts[0] : "";
        state = parts[^1];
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
            if (panel == "flat") g.FillRectangle(Brushes.Gray, 40, 16, 32, 32);
            if (panel is "dark" or "upper" or "lower" or "mid")
                g.FillRectangle(panel == "mid" ? Brushes.LightGray : Brushes.Gray,
                    state == "weekly" ? 56 : 40, panel == "lower" ? 32 : 16, 16, panel is "upper" or "lower" ? 16 : 32);
            Draw(80, state != "pending");
            Draw(120, state is not ("pending" or "partial"));
            if (state == "black") g.Clear(Color.Black);
            overlay?.Invoke(g);
        }
        image.Save(path, path.EndsWith(".png", StringComparison.Ordinal) ? ImageFormat.Png : ImageFormat.Jpeg);
    }

    private RunHistoryItem Record(string frames = "pending,claimed", int exitCode = 0,
        Action<Graphics, int>? overlay = null)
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
            SaveFrame(Path.Combine(folder.FullName, file), state, g => overlay?.Invoke(g, i));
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

    [Fact]
    public async Task NteReleaseRequiresTheSameLiveBindingAndVerifiedCapture()
    {
        const string id = "ok-nte", task = "DailyRoutineTask";
        var profile = Path.Combine(Root, id + ".json");
        var target = JsonNode.Parse(File.ReadAllText(Profile))!;
        target["ScriptId"] = id;
        target["DailyTasks"] = new JsonArray(task);
        File.WriteAllText(profile, target.ToJsonString());
        File.SetLastWriteTimeUtc(profile, DateTime.UtcNow.AddMinutes(-5));
        var began = DateTimeOffset.Now;
        var scope = DailyAttemptPolicy.Resolve(_paths, id, task, Target, null, 4, began);
        Assert.Equal(_alias, OfficialLauncher.NteRelease.ResolveAccount(_paths, scope));
        Assert.Null(OfficialLauncher.NteRelease.ResolveAccount(_paths, scope with { TaskName = null }));
        Assert.Null(OfficialLauncher.NteRelease.ResolveAccount(_paths, scope with { TaskName = "DailyClaimTask" }));
        Assert.Null(OfficialLauncher.NteRelease.ResolveAccount(_paths, scope with { TargetKey = "desktop:ChildSession" }));
        Assert.Null(OfficialLauncher.NteRelease.ResolveAccount(_paths, scope with { AccountKey = Guid.NewGuid().ToString("N") }));

        var directory = RunMonitor.NewReportDirectory(_paths, id, began);
        using var monitor = new RunMonitor(
            new ScriptManifest { Id = id, Name = "Sample", GameWindow = new GameWindowSpec { Process = "HTGame.exe" } },
            ExecutionSessionMode.MainDesktop, "sample", directory,
            new RunMonitorOptions(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(2), KeepAllFrames: true),
            new LogHubService(_paths));
        var settings = new OfficialLauncherProfile(Path.GetFullPath("NTELauncher.exe"),
            Path.GetFullPath("HTGame.exe"), Path.GetFullPath("NTEGame.exe"), CloseStartedClient: true,
            UiLauncherSha256: new string('a', 64)) { CloseVerifiedNteClient = true };
        var window = new OfficialLauncher.Window(51, 65, 130, settings.ClientPath);
        var release = new OfficialLauncher.NteRelease(settings, new(new(17, 18, 19, settings.UiLauncherPath!), 100), window, 1);
        var helper = new System.Diagnostics.ProcessStartInfo("python.exe");
        foreach (var (key, value) in OfficialLauncher.ClientEnvironment(id, window)) helper.Environment[key] = value;
        var grant = release.Bind(helper, monitor.Capture, _alias, () => true);
        Assert.NotNull(grant);
        var dispatched = DateTimeOffset.Now;
        Directory.CreateDirectory(monitor.Capture.FramesDirectory);
        for (var i = 1; i <= 2; i++)
        {
            var file = $"{i:D5}-game.jpg";
            SaveFrame(Path.Combine(monitor.Capture.FramesDirectory, file), i == 1 ? "pending" : "claimed");
            monitor.AddFrame(new RunFrame(i, DateTimeOffset.Now, RunFrameKinds.Game, file, 160, 90, -1, null));
        }
        var result = new ScriptRunResult(id, 0, false)
        {
            AssistantStartedAt = dispatched, NteClaim = grant, RequestClose = _ => Task.FromResult("simulated")
        };
        result = result with { ReportPath = monitor.Finish(result), ReportId = monitor.ReportId };
        var row = new RunHistoryItem
        {
            ScriptId = id, TaskName = task, AttemptId = Guid.NewGuid(), TargetKey = Target,
            ReportId = result.ReportId, ReportPath = result.ReportPath, StartedAt = began, EndedAt = DateTimeOffset.Now,
            Status = result.GetHistoryStatus(), ExitCode = result.ExitCode
        };
        Assert.NotNull(DailyAttemptPolicy.RecordReceipt(row, scope, result, [], []));
        Assert.Null(await result.CloseClaimedClientAsync(row, default));
        var claim = Verify(row);
        Assert.True(claim.Completed, claim.Reason);
        row.Completed = claim.Completed;
        row.ScreenshotMatched = claim.ScreenshotMatched;
        row.ClaimReason = claim.Reason;
        row.PostClaimFile = claim.PostClaimFile;
        Assert.Equal("simulated", await result.CloseClaimedClientAsync(row, default));
        File.Delete(profile);
        Assert.Null(OfficialLauncher.NteRelease.ResolveAccount(_paths, scope));
    }

    private DailyClaimResult Verify(RunHistoryItem item) =>
        DailyClaimVerifier.Verify(item, _alias, item.GameDay!.Value, _reset, _paths);

    private bool Skip(RunHistoryItem item) =>
        DailyAttemptPolicy.ShouldSkip(new(SkipIfDone: true),
            new(item.ScriptId, item.TaskName, item.TargetKey!, item.AccountKey, item.GameDay!.Value, _reset),
            [item], [], item.EndedAt, Verify);

    private static string Hash(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private void WriteRewardLayouts(Action<JsonObject>? edit = null)
    {
        var p = JsonNode.Parse(File.ReadAllText(Profile))!.AsObject();
        var positions = new[] { new ClaimPosition(80, 56), new ClaimPosition(120, 48) };
        p["Claimed"] = new JsonObject
        {
            ["Base"] = p["Claimed"]!.DeepClone(),
            ["Layouts"] = JsonSerializer.SerializeToNode(new[] { new RewardLayout(positions, positions) })
        };
        edit?.Invoke(p);
        File.WriteAllText(Profile, p.ToJsonString());
        File.SetLastWriteTimeUtc(Profile, DateTime.UtcNow.AddMinutes(-1));
    }

    // Two original and two moved rewards. Each input string describes a complete, independent frame.
    private RunHistoryItem LayoutFrames(string[] masks, string last = "claimed", int exitCode = 0) =>
        Record(string.Join(',', Enumerable.Repeat("claimed", masks.Length - 1).Append(last)), exitCode, (g, seq) =>
        {
            (int X, int Y)[] boxes = [(80, 16), (120, 16), (80, 56), (120, 48)];
            g.FillRectangle(Brushes.DarkSlateGray, 80, 16, 80, 74);
            for (int i = 0; i < boxes.Length; i++)
            {
                char signal = masks[seq - 1][i];
                if (signal == '-') continue;
                var (x, y) = boxes[i];
                g.FillRectangle(Brushes.Black, x, y, 32, 32);
                var ink = signal switch { 'D' => Brushes.Gray, 'L' => Brushes.LightGray, _ => Brushes.White };
                g.FillRectangle(ink, signal == 'P' ? x + 16 : x, y, 16, 32);
            }
        });

    [Theory]
    [InlineData("--CC", true, false, true)]
    [InlineData("CC--", true, false, true)]
    [InlineData("C--C", false, false, false)]
    [InlineData("-CC-", false, false, false)]
    [InlineData("--C-", false, false, false)]
    [InlineData("P-CC", true, true, false)]
    [InlineData("-PCC", true, true, false)]
    [InlineData("CCP-", true, true, false)]
    [InlineData("CC-P", true, true, false)]
    public void RewardLayoutsRequireACompleteSetAndVetoEachPendingPosition(
        string mask, bool claimed, bool pending, bool complete)
    {
        WriteRewardLayouts();
        var item = LayoutFrames(["PP--", mask]);
        var path = Path.Combine(Path.GetDirectoryName(item.ReportPath!)!, "frames", "00002-game.jpg");
        var observation = DailyClaimVerifier.InspectFrame(_paths, Script, Target, null, path);
        Assert.Equal(new DailyFrameObservation(true, true, claimed, pending), observation);
        Assert.Equal(complete, Verify(item).Completed);
        Assert.Equal(complete, Skip(item));
    }

    [Fact]
    public void RewardLayoutsAreOptInAndReplayCannotBorrowTiersOrHideALaterIncompletePanel()
    {
        Assert.False(Verify(LayoutFrames(["PP--", "--CC"])).Completed);
        WriteRewardLayouts();
        Assert.False(Verify(LayoutFrames(["--C-", "---C"])).Completed);
        Assert.False(Verify(LayoutFrames(["--CC", "C--C"])).Completed);
        Assert.False(Verify(LayoutFrames(["CC--", "--CP"])).Completed);
        Assert.False(Verify(LayoutFrames(["PP--", "--CC"], "weekly")).Completed);
        Assert.False(Verify(LayoutFrames(["PP--", "--CC"], "other")).Completed);
        var failed = LayoutFrames(["PP--", "--CC"], exitCode: 1);
        Assert.True(Verify(failed).ScreenshotMatched);
        Assert.False(Verify(failed).Completed);
        Assert.False(Skip(failed));
        var ok = LayoutFrames(["PP--", "--CC"]);
        Assert.True(Skip(ok));
        Assert.Null(DailyClaimVerifier.OpenReplayProfile(_paths, Script, Target, null, Guid.NewGuid().ToString("N")));
        File.SetLastWriteTimeUtc(Profile, ok.EndedAt.UtcDateTime.AddSeconds(1));
        Assert.False(Skip(ok));
    }

    private void WriteRewardVariants(Action<JsonObject>? edit = null)
    {
        WriteRewardLayouts();
        var profile = JsonNode.Parse(File.ReadAllText(Profile))!.AsObject();
        var group = profile["Claimed"]!.AsObject();
        var variants = new JsonArray();
        string baseline = Hash(Path.Combine(Root, "after.png"));
        foreach (var (file, ink) in new[] { ("shade.png", Brushes.Gray), ("light.png", Brushes.LightGray) })
        {
            var path = Path.Combine(Root, file);
            SaveFrame(path, "claimed", g =>
            {
                g.FillRectangle(ink, 80, 16, 16, 32);
                g.FillRectangle(ink, 120, 16, 16, 32);
            });
            variants.Add(new JsonObject { ["File"] = file, ["Sha256"] = Hash(path), ["BaseSha256"] = baseline });
        }
        group["Variants"] = variants;
        edit?.Invoke(group);
        File.WriteAllText(Profile, profile.ToJsonString());
        foreach (var file in Directory.GetFiles(Root))
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-1));
    }

    [Theory]
    [InlineData("DD--", true)]
    [InlineData("LL--", true)]
    [InlineData("--CC", true)]
    [InlineData("DL--", false)]
    [InlineData("CD--", false)]
    [InlineData("D--C", false)]
    [InlineData("--DD", false)]
    [InlineData("LL-P", false)]
    public void RewardAppearancesCannotMixImagesOrBorrowMovedCoordinates(string mask, bool expected)
    {
        WriteRewardVariants();
        var item = LayoutFrames(["PP--", mask]);
        Assert.Equal(expected, Verify(item).Completed);
        Assert.Equal(expected, Skip(item));
    }

    [Fact]
    public void RewardAppearanceOnlyKeepsTheOriginalIdentityAndDoesNotReviveOldEvidence()
    {
        WriteRewardVariants(group => group.Remove("Layouts"));
        Assert.False(Verify(LayoutFrames(["DD--", "LL--"], "other")).Completed);
        Assert.False(Verify(LayoutFrames(["PP--", "LL--"], "weekly")).Completed);
        // Leaving the daily tab does not revoke a complete observation from its last visible frame.
        Assert.True(Verify(LayoutFrames(["DD--", "LL--"], "weekly")).Completed);
        Assert.False(Verify(LayoutFrames(["D---", "-D--"])).Completed);
        var ok = LayoutFrames(["PP--", "DD--"]);
        Assert.True(Skip(ok));
        string template = Path.Combine(Root, "shade.png");
        Assert.True(DailyClaimVerifier.InspectFrame(_paths, Script, Target, null, template)!.IsReferenceFrame);
        File.SetLastWriteTimeUtc(template, ok.EndedAt.UtcDateTime.AddMinutes(1));
        Assert.False(Skip(ok));
        var fresh = LayoutFrames(["PP--", "DD--"]);
        File.Copy(Path.Combine(Root, "light.png"), template, true);
        File.SetLastWriteTimeUtc(template, fresh.StartedAt.UtcDateTime.AddMinutes(-1));
        Assert.False(Skip(fresh));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("unknown")]
    [InlineData("no-base")]
    [InlineData("same-tier")]
    [InlineData("two-files")]
    [InlineData("null-list")]
    [InlineData("null-item")]
    [InlineData("duplicate")]
    [InlineData("wrong-base")]
    [InlineData("wrong-file")]
    [InlineData("move")]
    public void IncompleteOrUnboundRewardAppearanceFailsClosed(string fault)
    {
        WriteRewardVariants(group =>
        {
            var basis = group["Base"]!.AsArray();
            var variants = group["Variants"]!.AsArray();
            switch (fault)
            {
                case "empty": variants.Clear(); break;
                case "unknown": group.Remove("Layouts"); group.Remove("Variants"); break;
                case "no-base": group.Remove("Base"); break;
                case "same-tier": basis[1] = basis[0]!.DeepClone(); break;
                case "two-files": basis[1]!["File"] = "before.png"; break;
                case "null-list": group["Variants"] = null; break;
                case "null-item": variants[1] = null; break;
                case "duplicate": variants.Add(variants[0]!.DeepClone()); break;
                case "wrong-base": variants[1]!["BaseSha256"] = Hash(Path.Combine(Root, "shade.png")); break;
                case "wrong-file": variants[0]!["Sha256"] = new string('1', 64); break;
                case "move": variants[0]!["X"] = 80; break;
            }
        });
        Assert.Null(DailyClaimVerifier.OpenReplayProfile(_paths, Script, Target, null, _alias));
        Assert.False(Verify(Record()).Completed);
    }

    [Fact]
    public void BothClaimFormatsRoundTripWithoutChangingLegacyArrays()
    {
        string RoundTrip()
        {
            var p = JsonSerializer.Deserialize<DailyClaimProfile>(File.ReadAllText(Profile))!;
            Assert.Equal(2, p.Claimed!.Length);
            return JsonSerializer.Serialize(p);
        }
        Assert.IsType<JsonArray>(JsonNode.Parse(RoundTrip())!["Claimed"]);
        WriteRewardVariants();
        string current = RoundTrip();
        Assert.IsType<JsonObject>(JsonNode.Parse(current)!["Claimed"]);
        File.WriteAllText(Profile, current);
        Assert.True(Verify(LayoutFrames(["--CC", "LL--"])).Completed);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("empty")]
    [InlineData("null-layout")]
    [InlineData("missing-pending")]
    [InlineData("null-position")]
    [InlineData("missing-X")]
    [InlineData("missing-tier")]
    [InlineData("duplicate")]
    [InlineData("overlap")]
    [InlineData("role")]
    [InlineData("heading")]
    [InlineData("negative")]
    [InlineData("out-of-frame")]
    [InlineData("swap-file")]
    public void InvalidRewardLayoutsNeverFallBackToAValidOriginal(string fault)
    {
        WriteRewardLayouts(p =>
        {
            var layouts = p["Claimed"]!["Layouts"]!.AsArray();
            var layout = layouts[0]!.AsObject();
            var rewards = layout["Claimed"]!.AsArray();
            var debts = layout["Pending"]!.AsArray();
            switch (fault)
            {
                case "null": p["Claimed"]!["Layouts"] = null; break;
                case "empty": layouts.Clear(); break;
                case "null-layout": layouts.Add(null); break;
                case "missing-pending": layout.Remove("Pending"); break;
                case "null-position": debts[0] = null; break;
                case "missing-X": rewards[0]!.AsObject().Remove("X"); break;
                case "missing-tier": rewards.RemoveAt(0); break;
                case "duplicate": rewards[1] = rewards[0]!.DeepClone(); break;
                case "overlap": debts[1]!["X"] = 90; break;
                case "role": rewards[0] = JsonSerializer.SerializeToNode(new ClaimPosition(0, 16)); break;
                case "heading": rewards[0] = JsonSerializer.SerializeToNode(new ClaimPosition(40, 16)); break;
                case "negative": rewards[0]!["Y"] = -1; break;
                case "out-of-frame": rewards[0]!["Y"] = int.MaxValue; break;
                case "swap-file": rewards[0]!["File"] = "after.png"; break;
            }
        });
        Assert.Null(DailyClaimVerifier.OpenReplayProfile(_paths, Script, Target, null, _alias));
        Assert.False(Verify(Record()).Completed);
    }

    private void WritePanelProfile(Action<JsonObject>? edit = null)
    {
        var profile = JsonNode.Parse(File.ReadAllText(Profile))!.AsObject();
        profile["Panel"] = JsonSerializer.SerializeToNode(new[]
        {
            new ClaimRegion("before.png", 40, 16, 32, 16),
            new ClaimRegion("before.png", 40, 32, 32, 16)
        });
        var variants = new JsonArray();
        foreach (var shade in new[] { "mid", "dark" })
        {
            var file = shade + ".png";
            SaveFrame(Path.Combine(Root, file), shade + "/claimed");
            variants.Add(new JsonObject
            {
                ["File"] = file, ["Sha256"] = Hash(Path.Combine(Root, file)),
                ["BaseSha256"] = Hash(Path.Combine(Root, "before.png"))
            });
        }
        profile["PanelVariants"] = variants;
        edit?.Invoke(profile);
        File.WriteAllText(Profile, profile.ToJsonString());
    }

    [Fact]
    public void PanelVariantsMatchOneCompleteHeadingOnOneFrameAndKeepTheLatestDecision()
    {
        Assert.False(Verify(Record("pending,dark/claimed")).Completed);
        WritePanelProfile();
        Assert.True(Verify(Record()).Completed);
        Assert.True(Verify(Record("pending,mid/claimed")).Completed);
        var dark = Record("pending,dark/claimed");
        Assert.True(Verify(dark).Completed);
        Assert.True(Skip(dark));
        foreach (var sequence in new[] { "upper/claimed,lower/claimed", "pending,dark/weekly", "pending,flat/claimed",
                     "claimed,dark/pending", "claimed,dark/other", "claimed,mid/partial" })
            Assert.False(Verify(Record(sequence)).Completed, sequence);
        Assert.False(Verify(Record("pending,dark/claimed", exitCode: 2)).Completed);
        File.SetLastWriteTimeUtc(Path.Combine(Root, "dark.png"), dark.EndedAt.UtcDateTime.AddMinutes(1));
        Assert.False(Skip(dark));
    }

    [Theory]
    [InlineData("Sha256")]
    [InlineData("BaseSha256")]
    [InlineData("X")]
    [InlineData("File")]
    [InlineData("duplicate")]
    [InlineData("renamed")]
    [InlineData("missing")]
    [InlineData("resized")]
    [InlineData("empty")]
    [InlineData("null-list")]
    [InlineData("null-item")]
    [InlineData("flat")]
    [InlineData("two-bases")]
    public void InvalidPanelVariantsCannotFallBackToAnOtherwiseValidBase(string field)
    {
        WritePanelProfile(p =>
        {
            var variants = p["PanelVariants"]!.AsArray();
            var v = variants[1]!;
            var image = Path.Combine(Root, "dark.png");
            switch (field)
            {
                case "duplicate": variants.Add(v.DeepClone()); break;
                case "renamed":
                    File.Copy(Path.Combine(Root, "mid.png"), image, overwrite: true);
                    v["Sha256"] = Hash(image);
                    break;
                case "missing": File.Delete(image); break;
                case "resized":
                    using (var bmp = new Bitmap(130, 90)) bmp.Save(image, ImageFormat.Png);
                    v["Sha256"] = Hash(image);
                    break;
                case "empty": variants.Clear(); break;
                case "null-list": p["PanelVariants"] = null; break;
                case "null-item": variants.Add(null); break;
                case "flat":
                    SaveFrame(image, "flat/claimed");
                    v["Sha256"] = Hash(image);
                    break;
                case "two-bases": p["Panel"]![1]!["File"] = "after.png"; break;
                default: v[field] = field == "File" ? "../dark.png" : "invalid"; break;
            }
        });
        var report = Record();
        Assert.False(Verify(report).Completed);
        Assert.False(Skip(report));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedPanelVariantsNeverChangeWhichIdentityEachAccountMayUse(bool borrowIdentity)
    {
        const string a = "AAAA1111AAAA1111", b = "BBBB2222BBBB2222";
        const string script = March7thQueueArguments.ScriptId;
        WritePanelProfile();
        SaveFrame(Path.Combine(Root, "second.png"), "other");
        SaveFrame(Path.Combine(Root, "second-dark.png"), "dark/other");
        ClaimBinding Role(string key, string primary, string alternate) =>
            new(Target, true, key, [new(primary, 0, 16, 32, 32)],
                [new(key, alternate, Hash(Path.Combine(Root, alternate)), Hash(Path.Combine(Root, primary)))]);
        var settings = JsonNode.Parse(File.ReadAllText(Profile))!;
        settings["ScriptId"] = script;
        settings["Bindings"] = JsonSerializer.SerializeToNode(new[]
        {
            Role(a, "before.png", "dark.png"),
            Role(b, "second.png", borrowIdentity ? "dark.png" : "second-dark.png")
        });
        File.WriteAllText(Path.Combine(Root, script + ".json"), settings.ToJsonString());
        DailyFrameObservation? Observe(string key, string state)
        {
            var path = Path.Combine(_paths.BaseDirectory, "observed.jpg");
            SaveFrame(path, state);
            return DailyClaimVerifier.InspectFrame(_paths, script, Target, key, path);
        }
        if (borrowIdentity)
        {
            Assert.Null(Observe(b, "dark/claimed"));
            return;
        }
        Assert.True(Observe(a, "dark/claimed")?.IdentityMatched);
        Assert.True(Observe(b, "dark/other")?.IdentityMatched);
        Assert.Equal(new DailyFrameObservation(true, false, true, false), Observe(b, "dark/claimed"));
        Assert.Equal(new DailyFrameObservation(true, false, true, false), Observe(a, "dark/other"));
        Assert.Null(Observe(March7thQueueArguments.Current, "dark/other"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PanelVariantsMayShareAFileWithDistinctIdentityAndRewardRegionsOnlyWithConsistentPins(bool conflict)
    {
        WriteLightingProfile();
        WritePanelProfile(p =>
        {
            var file = Path.Combine(Root, "dark.png");
            SaveFrame(file, "dark/dim");
            var identity = p["Bindings"]![0]!["IdentityVariants"]![0]!;
            identity["File"] = "dark.png";
            identity["Sha256"] = Hash(file);
            p["Claimed"]![0]!["File"] = "dark.png";
            if (!conflict) p["PanelVariants"]![1]!["Sha256"] = Hash(file);
        });
        Assert.Equal(!conflict, Verify(Record("pending,dark/dim")).Completed);
        Assert.Equal(!conflict, Verify(Record("pending,dark/claimed")).Completed);
        Assert.False(Verify(Record("pending,dark/other")).Completed);
        Assert.False(Verify(Record("claimed,dark/partial")).Completed);
    }

    [Fact]
    public void PanelVariantCalibrationIsNotAnIndependentFrame()
    {
        WritePanelProfile(p =>
        {
            var file = Path.Combine(Root, "dark.jpg");
            SaveFrame(file, "dark/claimed");
            var v = p["PanelVariants"]![1]!;
            v["File"] = "dark.jpg";
            v["Sha256"] = Hash(file);
        });
        Assert.True(DailyClaimVerifier.InspectFrame(_paths, Script, Target, null, Path.Combine(Root, "dark.jpg"))?.IsReferenceFrame);
        var item = Record("pending,dark/claimed");
        Assert.Equal("game-frame-invalid", Verify(item).Reason);
        Assert.False(Skip(item));
    }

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

    [Theory]
    [InlineData(0, false)] // single identity
    [InlineData(0, true)]  // multiple lighting references
    [InlineData(40, false)] // heading
    [InlineData(120, false)] // last reward
    public void PerfectCorrelationStillRequiresContrastInBothImages(int x, bool variants)
    {
        var reference = Path.Combine(Root, "after.png");
        var sample = Path.Combine(_paths.BaseDirectory, "sample.png");
        // Equal halves make the standard deviation exact. The 7 and 8 cases have
        // identical normalized shapes and differ by only one RGB level per pixel.
        void Draw(string path, int deviation) => SaveFrame(path, "claimed", g =>
        {
            for (int half = 0; half < 2; half++)
            {
                int gray = deviation == 0 ? 0 : 8 + (half == 0 ? deviation : -deviation);
                using var brush = new SolidBrush(Color.FromArgb(gray, gray, gray));
                g.FillRectangle(brush, x + half * 16, 16, 16, 32);
            }
            if (path == sample) g.FillRectangle(Brushes.White, 0, 0, 1, 1);
        });

        DailyClaimVerifier.ReplayProfile? Open() =>
            DailyClaimVerifier.OpenReplayProfile(_paths, Script, Target, null, _alias);
        foreach (int deviation in new[] { 0, 7, 8 })
        {
            Draw(reference, deviation);
            if (variants) WriteLightingProfile();
            if (deviation < 8) Assert.Null(Open());
        }

        var replay = Assert.IsType<DailyClaimVerifier.ReplayProfile>(Open());
        foreach (int deviation in new[] { 0, 7, 8 })
        {
            Draw(sample, deviation);
            using var frame = new Bitmap(sample);
            var panel = x != 40 || deviation == 8;
            var expected = new DailyFrameObservation(panel, panel && (x != 0 || deviation == 8),
                panel && (x != 120 || deviation == 8), false);
            Assert.Equal(expected, replay.Observe(frame));
            Assert.Equal(expected, DailyClaimVerifier.InspectFrame(_paths, Script, Target, null, sample));
        }
    }

    [Theory]
    [InlineData("pending,black", null)]
    [InlineData("pending,black,claimed", "00003-game.jpg")]
    [InlineData("pending,claimed,black", "00002-game.jpg")]
    [InlineData("claimed,black,other", null)]
    [InlineData("claimed,black,pending", null)]
    public void BlackPageCannotSupplyAClaimOrHideALaterConflict(string frames, string? postClaim)
    {
        var item = Record(frames);
        var states = frames.Split(',');
        var folder = Path.Combine(Path.GetDirectoryName(item.ReportPath!)!, "frames");
        var replay = Assert.IsType<DailyClaimVerifier.ReplayProfile>(
            DailyClaimVerifier.OpenReplayProfile(_paths, Script, Target, null, _alias));
        foreach (var tick in Evidence(item).Frames)
        {
            var path = Path.Combine(folder, tick.GameFile!);
            using var frame = new Bitmap(path);
            var observed = replay.Observe(frame);
            Assert.Equal(observed, DailyClaimVerifier.InspectFrame(_paths, Script, Target, null, path));
            if (states[tick.Sequence - 1] == "black")
                Assert.Equal(new DailyFrameObservation(false, false, false, false), observed);
        }
        var result = Verify(item);
        Assert.Equal(postClaim, result.PostClaimFile);
        Assert.Equal(postClaim != null, result.ScreenshotMatched);
        Assert.Equal(postClaim != null, result.Completed);
        Assert.Equal(postClaim != null, Skip(item));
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
