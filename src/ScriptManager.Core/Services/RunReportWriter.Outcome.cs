using System.Text.Json;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public static partial class RunReportWriter
{
    private const string PendingClaim = "<div class=\"verdict warn\" id=\"claim-result\">领取未核验</div>";

    internal static string ReportMeta(Guid id) => $"<meta name=\"ok-manager-report-id\" content=\"{id:D}\">";

    private static FileInfo? MatchingReport(AppPaths paths, RunHistoryItem item, Guid id)
    {
        if (string.IsNullOrEmpty(item.ReportPath) || !Path.IsPathFullyQualified(item.ReportPath)) return null;
        var report = new FileInfo(item.ReportPath);
        var dir = report.Directory;
        if (dir?.Parent is null || report.Name != "report.html" ||
            !dir.Parent.FullName.Equals(RunMonitor.ReportsRoot(paths), StringComparison.OrdinalIgnoreCase) ||
            !dir.Name.StartsWith($"{item.ScriptId}~{id:N}-", StringComparison.OrdinalIgnoreCase) ||
            RunMonitor.ReportScriptId(dir.Name) != item.ScriptId ||
            (dir.Parent.Attributes & FileAttributes.ReparsePoint) != 0 ||
            (dir.Attributes & FileAttributes.ReparsePoint) != 0 || !report.Exists ||
            (report.Attributes & FileAttributes.ReparsePoint) != 0 || report.Length is 0 or > 32 * 1024 * 1024) return null;
        return report;
    }

    // history.json owns the verdict. Only project a newly persisted observation into its original
    // report. Never update the capture manifest or re-run the claim detector during presentation.
    internal static void AttachOutcome(AppPaths paths, RunHistoryItem item)
    {
        if (item.ReportId is not { } id || id == Guid.Empty || item.RunCount is not > 0 ||
            item.GameDay is null || item.AttemptId is not { } attempt || attempt == Guid.Empty ||
            string.IsNullOrEmpty(item.ReportPath) || !Path.IsPathFullyQualified(item.ReportPath)) return;

        string? temporary = null;
        try
        {
            var report = MatchingReport(paths, item, id);
            if (report?.Directory is not { } dir) return;

            var html = File.ReadAllText(report.FullName);
            if (!html.Contains(ReportMeta(id), StringComparison.Ordinal) ||
                !html.Contains(PendingClaim, StringComparison.Ordinal) ||
                !html.EndsWith("</html>", StringComparison.Ordinal)) return;

            var status = RunHistoryEvidence.GetClaimStatus(item);
            var photo = item.ScreenshotMatched == true && HasPostClaimFrame(paths, item, id);
            var verified = status == RunClaimStatus.Verified && photo;
            var label = status switch
            {
                RunClaimStatus.Verified when verified => "当时已核实领取",
                RunClaimStatus.Verified => "领取凭据缺失或已更改",
                RunClaimStatus.OutsideDailyTask => "未纳入每日任务",
                RunClaimStatus.AccountUnknown => "未核实账号",
                _ when photo => "画面匹配，领取未确认",
                _ => "领取未核验"
            };
            var link = photo ? $""" · <a href="frames/{E(item.PostClaimFile)}">查看领取后截图</a>""" : "";
            var outcome = $"""
                <div class="verdict {(verified ? "good" : "warn")}" id="claim-result">{label}</div>
                <p class="replay-link">游戏日 {item.GameDay:yyyy-MM-dd} · 第 {item.RunCount} 次尝试{link}</p>
                """;
            temporary = Path.Combine(dir.FullName, $".{Guid.NewGuid():N}.tmp");
            File.WriteAllText(temporary, html.Replace(PendingClaim, outcome, StringComparison.Ordinal));
            File.Replace(temporary, report.FullName, null);
        }
        catch (Exception)
        {
            // A missing/locked report must never turn a durable history update into a failed run.
        }
        finally
        {
            if (temporary != null)
                try { File.Delete(temporary); } catch { }
        }
    }

    // Background readers must not prevent retention cleanup or atomic report replacement.
    private static FileStream OpenEvidence(string path) =>
        File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

    private static RunEvidenceManifest? ReadReplay(AppPaths paths, RunHistoryItem item, Guid id)
    {
        var directory = DailyClaimVerifier.ReadDirectory(paths, item.ReportPath, item.ScriptId, id);
        if (directory is null) return null;
        using var input = OpenEvidence(Path.Combine(directory, "evidence.json"));
        var evidence = JsonSerializer.Deserialize<RunEvidenceManifest>(input);
        using var replay = new StreamReader(OpenEvidence(Path.Combine(directory, "replay.html")));
        if (evidence == null || !MatchesHistory(evidence, item, id) ||
            !RunEvidenceWriter.ReplayMatches(evidence, replay.ReadToEnd())) return null;
        return evidence;
    }

    internal static bool MatchesHistory(RunEvidenceManifest evidence, RunHistoryItem item, Guid id) =>
        evidence is { SchemaVersion: 2, Frames: not null } &&
        evidence.ReportId == id && evidence.ScriptId == item.ScriptId &&
        evidence.FrameCount == evidence.Frames.Count &&
        evidence.StartedAt >= item.StartedAt && evidence.StartedAt < evidence.EndedAt &&
        evidence.EndedAt <= evidence.GeneratedAt && evidence.GeneratedAt <= item.EndedAt &&
        evidence.ExitCode == item.ExitCode &&
        (item.Completed != true || (evidence.ProcessSucceeded && !evidence.TimedOut && !evidence.WasCancelled));

    private static bool HasPostClaimFrame(AppPaths paths, RunHistoryItem item, Guid id)
    {
        if (string.IsNullOrEmpty(item.PostClaimFile) || ReadReplay(paths, item, id) is not
            { FrameCount: >= 2, ReplayAvailable: true, MissingFileCount: 0, OmittedFrameCount: 0 } evidence) return false;
        var directory = Path.GetDirectoryName(item.ReportPath)!;
        var frame = evidence.Frames.SingleOrDefault(t => t.GameFile == item.PostClaimFile);
        return frame != null && RunEvidenceWriter.TryReadFrame(directory, frame.Sequence, RunFrameKinds.Game,
            item.PostClaimFile, out var digest) && digest == frame.GameSha256;
    }
}
