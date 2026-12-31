using System.Security.Cryptography;
using System.Text;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public static partial class RunReportWriter
{
    private sealed record IndexRow(RunHistoryItem Item, DailyAttemptScope? Scope, bool Incomplete)
    {
        public DateTimeOffset Start => Item.AssistantStartedAt ?? Item.StartedAt;
        public bool HasReceipt => Item.AssistantStartedAt != null;
        public bool ConflictingReceipt => RunHistoryEvidence.HasConflictingReceipt(Item);
        public bool WasClaimed => HasReceipt && Scope != null && RunHistoryEvidence.IsClaimed(Item) &&
            DailyResetSchedule.GetLogicalDate(Item.EndedAt, Scope.ResetHour) == Scope.GameDay;
    }

    internal sealed record HistoryPage(string Navigation, string Body, Dictionary<(string, string), int> Accounts);

    private static bool IndexRootReady(AppPaths paths) =>
        (Directory.CreateDirectory(paths.LogsDirectory).Attributes & FileAttributes.ReparsePoint) == 0 &&
        (Directory.CreateDirectory(RunMonitor.ReportsRoot(paths)).Attributes & FileAttributes.ReparsePoint) == 0;

    internal static HistoryPage? BuildHistoryPage(AppPaths paths, List<RunHistoryEntry> entries, Func<bool> superseded)
    {
        if (!IndexRootReady(paths)) return null;
        var now = DateTimeOffset.Now;
        var rows = entries.SelectMany(entry => entry.Items.Select(item =>
            new IndexRow(item, DailyAttemptPolicy.ReadScope(item, now), entry.IsIncomplete)))
            .OrderByDescending(row => row.Start).ToList();
        var repeated = rows.Where(r => r.Item.ReportId != null).GroupBy(r => r.Item.ReportId)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var duplicateAttempts = rows.Where(r => r.Scope != null).GroupBy(r => (r.Scope, r.Item.AttemptId))
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        // One attempt can have several targets. A second row for the same target,
        // even in another checkpoint, makes a negative conclusion unsafe.
        var notSubmitted = new HashSet<IndexRow>();
        foreach (var attempt in rows.Where(r => r.Item.AttemptId != null)
                     .GroupBy(r => (r.Item.AttemptId, r.Item.ScriptId?.Trim().ToUpperInvariant())))
        {
            if (attempt.Any(r => string.IsNullOrWhiteSpace(r.Item.TargetKey))) continue;
            var targetsByKey = attempt.ToLookup(r => r.Item.TargetKey!.Trim(), StringComparer.OrdinalIgnoreCase);
            foreach (var target in targetsByKey.Where(g => g.Count() == 1))
            {
                var row = target.First();
                if (row.Item.EndedAt <= now && row.Item.ExpectedTargetCount >= targetsByKey.Count && NotSubmitted(row))
                    notSubmitted.Add(row);
            }
        }
        var days = rows.GroupBy(row => row.Scope?.GameDay).OrderByDescending(g => g.Key).ToList();
        var accounts = new Dictionary<(string, string), int>();
        var targets = rows.Select(r => r.Scope).OfType<DailyAttemptScope>().Distinct()
            .GroupBy(s => (s.GameDay, s.ScriptId, s.AccountKey)).Where(g => g.Count() > 1)
            .SelectMany(g => g.Select((scope, i) => (scope, number: i + 1))).ToDictionary(p => p.scope, p => p.number);
        var html = new StringBuilder();
        if (days.FirstOrDefault(d => !d.Key.HasValue) is { } pending)
        {
            var count = pending.Count(notSubmitted.Contains);
            var note = count > 0 ? $"　其中 {count} 条未提交给助手" : "";
            html.Append($"""<p><a href="#d-unknown">未确认游戏日 · {pending.Count()} 条</a>{note}</p>""");
        }
        html.Append("""<nav aria-label="游戏日">""");
        foreach (var day in days.Where(d => d.Key.HasValue))
            html.Append($"""<a href="#{DayId(day.Key)}">{day.Key:yyyy-MM-dd}</a>""");
        html.Append("</nav></header>");
        var navigation = html.ToString();
        html.Clear();
        if (days.Count == 0) html.Append("<section>暂无运行记录</section>");
        foreach (var day in days)
        {
            html.Append($"""<section id="{DayId(day.Key)}"><h2>{(day.Key is { } d ? $"{d:yyyy-MM-dd} 游戏日" : "未确认游戏日")}</h2>""");
            html.Append("""<div class="columns"><span>游戏与账号</span><span>最近记录</span><span>助手</span><span>领取核验</span></div>""");
            // A missing account is not a shared account. Never roll several unknown runs into one.
            foreach (var group in day.GroupBy(r => (r.Scope, Separate: string.IsNullOrWhiteSpace(r.Scope?.AccountKey) ? r.Item : null)))
            {
                if (superseded()) return null;
                var latest = group.First();
                var item = latest.Item;
                var alias = "角色未核实";
                if (latest.Scope?.AccountKey is { } key && !string.IsNullOrWhiteSpace(key))
                {
                    var binding = (item.ScriptId, key);
                    if (!accounts.TryGetValue(binding, out var number))
                        accounts[binding] = number = accounts.Count + 1;
                    alias = $"目标账号 {number}";
                }
                var name = !string.IsNullOrWhiteSpace(item.ScriptName) ? item.ScriptName : item.ScriptId;
                var title = E(ProjectTitle(item.ScriptId, name, item.AccountKey, item.March7thAccountKey));
                if (latest.Scope is { } scope)
                {
                    if (targets.TryGetValue(scope, out var target)) alias += $" · 任务 {target}";
                    alias += $" · {scope.ResetHour:00}:00 刷新";
                }
                var details = new StringBuilder();
                var seen = new HashSet<Guid>();
                bool claimed = false, available = false;
                foreach (var row in group)
                {
                    if (superseded()) return null;
                    if (row.Scope != null && row.Item.AttemptId is { } attempt && !seen.Add(attempt)) continue;
                    var conflict = repeated.Contains(row.Item.ReportId) || duplicateAttempts.Contains((row.Scope, row.Item.AttemptId));
                    var (links, original) = conflict ? ("报告归属冲突", false) : IndexLinks(paths, row.Item);
                    var verified = row.WasClaimed && !conflict;
                    claimed |= verified;
                    available |= verified && original;
                    var receipt = row.ConflictingReceipt ? "回执冲突" : !row.HasReceipt ? "无启动回执" :
                        row.Scope == null ? "有回执，游戏日未核实" : $"第 {row.Item.RunCount} 次";
                    var state = row.Incomplete ? " · 仅部分记录" : "";
                    details.Append($"""<div class="attempt"><span>{row.Start:yyyy-MM-dd HH:mm:ss} · {receipt}{state}</span><span>{ProcessText(row, notSubmitted.Contains(row))} · {ClaimText(row, verified, original)}</span><span>{links}</span></div>""");
                }
                var time = latest.HasReceipt && !latest.ConflictingReceipt && latest.Scope != null
                    ? $"{latest.Start:HH:mm:ss} · 第 {item.RunCount} 次" : $"{latest.Start:MM-dd HH:mm:ss}";
                var badge = item.Status == RunHistoryItemStatus.Failed ? "bad" : "muted";
                html.Append($$"""
                    <details><summary><span><strong>{{title}}</strong><small>{{alias}}</small></span>
                    <span>{{time}}{{(latest.Incomplete ? "<small>仅部分记录</small>" : "")}}</span>
                    <span class="badge {{badge}}">{{ProcessText(latest, notSubmitted.Contains(latest), compact: true)}}</span>
                    <span class="badge {{(available ? "good" : "warn")}}">{{ClaimText(latest, claimed, available)}}</span></summary>
                    {{details}}</details>
                    """);
            }
            html.Append("</section>");
        }
        html.Append("""
            <footer class="muted">展开查看各次记录。账号编号仅区分本页绑定。领取结论来自当次运行历史，原图与回放请按同一次记录核对。</footer>
            </main></body></html>
            """);
        return new(navigation, html.ToString(), accounts);
    }

    private static string ScheduleLine(RunHistoryStoreService.ScheduleSnapshot? schedule)
    {
        var current = schedule?.Mode switch
        {
            RunHistoryStoreService.ScheduleMode.Off => "定时模式未开启",
            RunHistoryStoreService.ScheduleMode.NoTimes => "无启用时段",
            RunHistoryStoreService.ScheduleMode.NoProjects => "时段未选项目",
            RunHistoryStoreService.ScheduleMode.Enabled => "时段已启用",
            _ => "定时状态未知"
        };
        if (schedule?.Last is not { } last) return current + " · 本次启动后暂无时段记录";
        var decision = last.Decision switch
        {
            ScheduleDecision.Busy => "队列忙，未派发",
            ScheduleDecision.NoProjects => "无可用项目，未派发",
            ScheduleDecision.SucceededToday => "当天已有队列成功记录，未派发",
            ScheduleDecision.SucceededForPlan => "计划日或当前游戏日已有队列成功记录，未派发",
            ScheduleDecision.Requested => "已请求派发",
            _ => "派发结果未知"
        };
        return $"{current} · 本次启动后最近时段 <time datetime=\"{last.Slot:yyyy-MM-ddTHH:mm}\">{last.Slot:MM-dd HH:mm}</time> · <strong>{decision}</strong>";
    }

    // The independent page is a fixed local link. Never read its contents or assign it to a run.
    private static bool HasIndependentPage(AppPaths paths)
    {
        try
        {
            var file = new FileInfo(Path.Combine(paths.LogsDirectory, "independent.html"));
            return file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint) && file.Length > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private const string IndexStart = "<!doctype html><html lang=\"zh-CN\"";
    private const string LinkedStart = IndexStart + " data-independent>";

    // The sibling can appear or disappear while the manager is closed. Only check our own header.
    internal static bool IndependentLinkChanged(AppPaths paths, Stream index)
    {
        using var reader = new StreamReader(index, leaveOpen: true);
        Span<char> start = stackalloc char[LinkedStart.Length];
        var linked = reader.ReadBlock(start) == start.Length && start.SequenceEqual(LinkedStart);
        return linked != HasIndependentPage(paths);
    }

    // Independent stores can publish to the same local report directory.
    // Protect both snapshot checks, without waiting or leaving a lock file.
    private static void WithIndexWriter(string root, Action write)
    {
        var key = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).ToUpperInvariant();
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        using var writer = new Mutex(false, $@"Global\OK-Manager-ReportIndex-{id}");
        try
        {
            if (!writer.WaitOne(0)) throw new IOException();
        }
        catch (AbandonedMutexException) { } // This caller now owns the mutex.
        try { write(); }
        finally { writer.ReleaseMutex(); }
    }

    internal static void WriteIndex(AppPaths paths, HistoryPage page,
        RunHistoryStoreService.TargetSnapshot[] targets, RunHistoryStoreService.ScheduleSnapshot? schedule,
        Func<bool> superseded)
    {
        var root = RunMonitor.ReportsRoot(paths);
        WithIndexWriter(root, () => WriteCurrentIndex(paths, root, page, targets, schedule, superseded));
    }

    private static void WriteCurrentIndex(AppPaths paths, string root, HistoryPage page,
        RunHistoryStoreService.TargetSnapshot[] targets, RunHistoryStoreService.ScheduleSnapshot? schedule,
        Func<bool> superseded)
    {
        if (superseded()) return;
        if (!IndexRootReady(paths)) throw new IOException();
        var independent = HasIndependentPage(paths);
        var scope = independent
            ? """<a href="../independent.html">手动领取实拍</a> 供独立核对。"""
            : "未记录的领取请在游戏内核对。";
        var html = new StringBuilder();
        html.Append($$"""
            {{(independent ? LinkedStart : IndexStart + ">")}}<head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none';style-src 'unsafe-inline';base-uri 'none'">
            <title>账号进度 · OK-Manager</title><style>{{Css}}{{IndexCss}}</style></head><body><main>
            <header><p class="eyebrow">OK-Manager · 本机运行报告</p><h1>账号进度</h1>
            <p class="muted">生成于 {{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}} · <a href="index.html">刷新</a></p>
            <p class="schedule">{{ScheduleLine(schedule)}}</p>
            <p class="schedule muted">本页只统计管家运行记录。{{scope}}</p>
            {{page.Navigation}}
            """);
        if (targets.Length > 0)
        {
            var aliases = new Dictionary<(string, string), int>(page.Accounts);
            html.Append("""<aside aria-labelledby="progress"><h2 id="progress">生成时正在进行</h2>""");
            foreach (var row in targets)
            {
                var alias = "角色未核实";
                if (row.AccountKey is { Length: > 0 } key)
                {
                    if (!aliases.TryGetValue((row.ScriptId, key), out var number))
                        aliases[(row.ScriptId, key)] = number = aliases.Count + 1;
                    alias = $"目标账号 {number}";
                }
                var stage = row.Stage switch
                {
                    RunHistoryStoreService.TargetStage.Started => "助手已启动",
                    RunHistoryStoreService.TargetStage.Verifying => "核验中",
                    _ => "准备中"
                };
                var title = E(ProjectTitle(row.ScriptId, row.Name, row.AccountKey));
                html.Append($$"""
                    <div class="progress-row"><span><strong>{{title}}</strong> · {{alias}}</span>
                    <span class="badge">{{stage}}</span><time class="time" datetime="{{row.Since:O}}">{{row.Since:MM-dd HH:mm:ss}}</time></div>
                    """);
            }
            html.Append("</aside>");
        }
        var temp = Path.Combine(root, $".index-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var writer = new StreamWriter(temp))
            {
                writer.Write(html);
                writer.Write(page.Body);
            }
            if (!superseded()) PublishIndex(temp, Path.Combine(root, "index.html"));
        }
        finally { File.Delete(temp); }
    }

    // A reader can keep the previous snapshot open. Replace an existing
    // page only when its sharing mode permits it. Never rewrite it in place.
    private static void PublishIndex(string temporary, string path)
    {
        try
        {
            const FileAttributes protectedPage = FileAttributes.ReadOnly | FileAttributes.System |
                FileAttributes.Hidden | FileAttributes.ReparsePoint | FileAttributes.Directory;
            if ((File.GetAttributes(path) & protectedPage) != 0) throw new UnauthorizedAccessException();
            File.Replace(temporary, path, null);
        }
        catch (FileNotFoundException) when (File.Exists(temporary))
        {
            // First publish or concurrent cleanup. Never overwrite a new arrival.
            File.Move(temporary, path);
        }
    }

    private static string DayId(DateOnly? day) => "d-" + (day?.ToString("yyyyMMdd") ?? "unknown");

    private static string ProjectTitle(string id, string? name, string? binding, string? native = null)
    {
        if (!CustomScriptService.IsCustomId(id)) return DisplayName(name, binding, native);
        if (OfficialLauncher.PublicGameName(id) is { } game) return game;
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(id.ToUpperInvariant()));
        return "自定义项目 " + Convert.ToHexString(digest.AsSpan(0, 4));
    }

    private static string DisplayName(string? name, string? binding, string? native = null)
    {
        if (string.IsNullOrWhiteSpace(name) ||
            binding is { Length: > 0 } key && name.Contains(key, StringComparison.OrdinalIgnoreCase) ||
            native is { Length: > 0 } account && name.Contains(account, StringComparison.OrdinalIgnoreCase))
            return "匿名项目";
        return SafeText(name);
    }

    // Older rows without a receipt cannot distinguish a failed preparation from a lost reply.
    private static bool NotSubmitted(IndexRow row) => row.Item is
    {
        ClaimReason: DailyAttemptPolicy.DispatchNotRequested, Status: RunHistoryItemStatus.Failed,
        ExitCode: -1, IssueCount: 0, AttemptId: { } id, AttemptStartedAt: { } start, ExpectedTargetCount: > 0,
        AssistantStartedAt: null, RunCount: null, GameDay: null, ResetHour: null, AccountKey: null,
        ReportId: null, ReportPath: null, Completed: null, ScreenshotMatched: null, PostClaimFile: null
    } && id != Guid.Empty && start != default && start <= row.Item.StartedAt && row.Item.StartedAt <= row.Item.EndedAt &&
         !string.IsNullOrWhiteSpace(row.Item.ScriptId) && !string.IsNullOrWhiteSpace(row.Item.TargetKey);

    private static string ProcessText(IndexRow row, bool notSubmitted, bool compact = false) => row.Item.Status switch
    {
        RunHistoryItemStatus.Cancelled => "已取消",
        _ when row.ConflictingReceipt => "启动未确认",
        _ when notSubmitted => "未提交给助手",
        _ when !row.HasReceipt => "启动未确认",
        RunHistoryItemStatus.Succeeded when row.Item.ExitCode == 0 => "助手正常退出",
        _ when compact => "助手失败",
        _ => $"助手失败（退出码 {row.Item.ExitCode}）"
    };

    private static string ClaimText(IndexRow row, bool claimed, bool available)
    {
        if (claimed) return available ? "曾核实已领" : "曾核实已领 · 凭据缺失";
        if (!row.HasReceipt) return "未核验";
        return RunHistoryEvidence.GetClaimStatus(row.Item) switch
        {
            RunClaimStatus.AccountUnknown => "角色未核实",
            RunClaimStatus.OutsideDailyTask => "非每日任务",
            _ when row.Item.ScreenshotMatched == true => "画面匹配 · 未确认",
            _ => "领取未确认"
        };
    }

    private static (string Links, bool Original) IndexLinks(AppPaths paths, RunHistoryItem item)
    {
        var links = "报告不可用";
        try
        {
            if (item.ReportId is not { } id || id == Guid.Empty || string.IsNullOrEmpty(item.ScriptId) ||
                DisplayName(item.ScriptId, item.AccountKey, item.March7thAccountKey) != item.ScriptId ||
                MatchingReport(paths, item, id) is not { } report)
                return (links, false);
            bool canCheck;
            using (var reader = new StreamReader(OpenEvidence(report.FullName)))
            {
                Span<char> header = stackalloc char[512];
                var prefix = header[..reader.ReadBlock(header)];
                var meta = ReportMeta(id);
                if (!prefix.Contains(meta, StringComparison.Ordinal)) return (links, false);
                canCheck = prefix.Contains(meta + VideoMarker, StringComparison.Ordinal);
            }
            var dir = report.Directory!;
            var leaf = Uri.EscapeDataString(dir.Name);
            links = $"""<a href="{leaf}/report.html">运行报告</a>""";
            if (ReadReplay(paths, item, id) is not { FrameCount: > 0 } replay) return (links + " · 无回放", false);
            var check = canCheck ? $""" · <a href="{leaf}/report.html#clips">检查本机视频</a>""" : "";
            var frames = new DirectoryInfo(Path.Combine(dir.FullName, "frames"));
            if (!frames.Exists) return (links + " · 缺图" + check, false);
            if ((frames.Attributes & FileAttributes.ReparsePoint) != 0) return ("原图目录异常", false);
            // Check file metadata only. Never decode a history of JPEGs while updating the index.
            var files = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in frames.EnumerateFiles("*.jpg"))
            {
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0) return ("原图路径异常", false);
                if (file.Length > 0) files.Add(file.Name);
            }
            var count = replay.Frames.Count(f => f.GameFile == $"{f.Sequence:D5}-game.jpg" && files.Contains(f.GameFile));
            if (count == 0) return (links + " · 无游戏帧" + check, false);
            var label = count == 1 ? "查看单帧" :
                replay.HasGaps || count < replay.FrameCount ? "截图回放（有缺口）" : "截图回放";
            links += $""" · <a href="{leaf}/replay.html">{label}</a>""" + check;
            if (item.ScreenshotMatched != true || item.PostClaimFile is not { } photo ||
                replay.Frames.SingleOrDefault(f => f.GameFile == photo) is not { } tick ||
                !RunEvidenceWriter.TryFramePath(dir.FullName, tick.Sequence, RunFrameKinds.Game, photo, out var path))
                return (links, false);
            using var stream = OpenEvidence(path);
            if (stream.Length is < 16 or > 32 * 1024 * 1024 ||
                Convert.ToHexStringLower(SHA256.HashData(stream)) != tick.GameSha256) return (links, false);
            links += $""" · <a href="{leaf}/frames/{photo}">领取后截图</a>""";
            return (links, count >= 2 && count == replay.Frames.Count(f => f.GameFile != null) &&
                replay is { ReplayAvailable: true, MissingFileCount: 0, OmittedFrameCount: 0 });
        }
        catch (Exception) { return (links + " · 凭据不可用", false); }
    }

    private const string IndexCss = """
        a{color:var(--good)}nav,.attempt{display:flex;align-items:center;gap:8px;flex-wrap:wrap}
        header{display:grid;grid-template-columns:minmax(0,1fr) auto;align-items:center}
        header h1,header p{grid-column:1;margin:0 0 5px}header nav{grid-column:2;grid-row:1/5;max-width:48vw}
        .schedule{font-size:13px}.schedule time,.schedule strong{white-space:nowrap}
        nav{flex-wrap:nowrap;overflow:auto;padding:4px 2px}nav a{color:inherit;text-decoration:none;white-space:nowrap;padding:6px 10px;border:1px solid var(--line);border-radius:6px}
        main:has(section:target) section:not(:target),main:not(:has(section:target)) section:not(:first-of-type){display:none}
        section{scroll-margin-top:190px}details+details{border-top:1px solid var(--line)}
        summary,.columns,.progress-row{display:grid;grid-template-columns:minmax(0,1.25fr) 1fr 1fr 1.25fr 12px;gap:10px;align-items:center;padding:12px;overflow-wrap:anywhere}
        .columns,.attempt{background:var(--bg);border-radius:6px;padding:8px 12px;font-size:13px}
        small,.columns{color:var(--muted)}small{display:block;margin-top:2px}summary{cursor:pointer}
        summary::after{content:"⌄"}details[open] summary::after{transform:rotate(180deg)}
        .badge{justify-self:start}.attempt{justify-content:space-between;margin-bottom:8px}
        a:focus-visible,summary:focus-visible{outline:2px solid var(--good);outline-offset:-2px}
        aside{background:var(--card);border:1px solid var(--line);border-radius:10px;padding:20px;margin-bottom:16px}
        .progress-row{padding:0 12px}.progress-row>span:first-child{grid-column:span 2}
        .progress-row+.progress-row{margin-top:10px}.progress-row .badge{background:var(--code)}
        @media(max-width:740px){main{padding:10px}header,section,aside{padding:12px}.columns{display:none}
        .progress-row{grid-template-columns:1fr auto;gap:4px;padding:0}
        header{display:block}header nav{max-width:100%}
        summary{grid-template-columns:1fr 1fr 10px;padding:10px 0;gap:6px}summary::after{grid-column:3;grid-row:1/4}
        summary>span:nth-child(-n+2){grid-column:1/3}summary>span:nth-child(2){font-size:13px}
        .attempt{align-items:start;flex-direction:column}h1{font-size:22px}}
        """;
}
