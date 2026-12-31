using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>Renders a <see cref="RunReport"/> as a self-contained HTML page (frames are linked from ./frames).</summary>
public static partial class RunReportWriter
{
    private const int ExcerptLines = 25;
    private const int TailLines = 80;

    public static string Render(RunReport report)
        => Render(report, null, false, false);

    internal static string Render(RunReport report, RunEvidenceManifest? evidence, bool requested, bool saved)
    {
        var r = report.Result;
        var duration = report.EndedAt - report.StartedAt;
        var problems = report.Issues.Where(i => i.Kind != RunIssueKind.Failed).ToList();
        var failed = report.Issues.FirstOrDefault(i => i.Kind == RunIssueKind.Failed);

        var (verdictClass, verdictText) = r.TimedOut ? ("bad", "运行失败，脚本超时")
            : r.WasCancelled ? ("warn", "执行已取消")
            : failed is not null || r.GetHistoryStatus() == RunHistoryItemStatus.Failed
                ? ("bad", $"运行失败：{SafeText(failed?.Message ?? r.ErrorMessage ?? $"退出码 {r.ExitCode}")}")
            : evidence is { ProcessSucceeded: false } ? ("bad", "运行失败，项目与结果不一致")
            : problems.Count > 0 ? ("warn", "脚本已退出，运行中发现问题") : ("good", "脚本正常退出");
        var beforeStart = r.StoppedBeforeDesktopStart && report.Mode == ExecutionSessionMode.MainDesktop &&
            r.ScriptId == report.Manifest.Id;
        if (beforeStart) verdictText = $"未启动助手 · {verdictText}";
        var name = E(SafeText(report.Manifest.Name));

        var ticks = report.Frames
            .GroupBy(f => f.Sequence)
            .OrderBy(g => g.Key)
            .Select(g => new Tick(g.Key, g.Min(f => f.Time), g.FirstOrDefault(f => f.Kind == RunFrameKinds.App), g.FirstOrDefault(f => f.Kind == RunFrameKinds.Game)))
            .ToList();

        var (clips, canCheck) = ClipPreview(saved ? evidence : null);
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">")
          .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">")
          .Append(ReportMeta(report.ReportId)).Append(canCheck ? VideoMarker : null)
          .Append("<title>").Append(name).Append(" 运行报告</title><style>").Append(Css).Append("</style></head><body><main>");

        // ---- header ----
        sb.Append("<header><p class=\"eyebrow\">OK-Manager 运行报告 · <a href=\"../index.html\">按账号查看进度</a></p><h1>").Append(name).Append("</h1>");
        sb.Append("<div class=\"verdict ").Append(verdictClass).Append("\">").Append(E(verdictText)).Append("</div>");
        sb.Append(' ').Append(PendingClaim);
        sb.Append("<dl class=\"meta\">");
        Meta(sb, "开始", report.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
        Meta(sb, "结束", report.EndedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
        Meta(sb, "时长", FormatDuration(duration));
        Meta(sb, "运行位置", report.Mode == ExecutionSessionMode.ChildSession ? "子会话" : "主桌面");
        Meta(sb, "退出码", r.WasCancelled ? "—（已取消）" : r.ExitCode.ToString());
        Meta(sb, "截图", evidence is null ? $"记录 {ticks.Count} 组" : CaptureSummary(evidence));
        sb.Append("</dl>");
        if (saved)
        {
            sb.Append("<p class=\"replay-link\">");
            if (ticks.Count > 0)
                sb.Append("<a href=\"replay.html\">").Append(ticks.Count > 1 ? "打开离线截图回放" : "查看单帧").Append("</a> · ");
            sb.Append("<a href=\"evidence.json\">查看证据清单</a></p>");
        }
        else if (requested)
            sb.Append("<p class=\"muted\">回放文件未能写入，请检查目录权限和可用空间。</p>");
        if (ticks.Count == 0)
            sb.Append(beforeStart
                ? "<p class=\"muted\">本次不计入助手运行次数。</p>"
                : "<p class=\"muted\">证据不足。请检查游戏窗口配置、截屏权限与磁盘空间。</p>");
        else if (clips != null)
            sb.Append(clips);
        else if (evidence is { HasGaps: true } || ticks.Count == 1)
            sb.Append("<p class=\"muted\">过程记录不完整，请核对原始截图与业务结果。</p>");
        sb.Append("</header>");

        // ---- issues ----
        sb.Append("<section><h2>问题</h2>");
        if (report.Issues.Count == 0)
        {
            sb.Append(verdictClass == "bad"
                ? "<p class=\"muted\">监控未记录更多失败详情。</p>"
                : "<p class=\"muted\">没有发现卡住或报错。</p>");
        }
        foreach (var issue in report.Issues.OrderBy(i => i.Start))
        {
            var (badgeClass, badge) = issue.Kind switch
            {
                RunIssueKind.StillScreen => ("warn", "画面卡住"),
                RunIssueKind.SilentLog => ("warn", "日志停滞"),
                RunIssueKind.Error => ("bad", "错误"),
                _ => ("bad", "运行失败")
            };
            sb.Append("<article class=\"issue\"><div class=\"issue-head\"><span class=\"badge ").Append(badgeClass).Append("\">").Append(badge).Append("</span>");
            sb.Append("<span class=\"time\">").Append(Time(issue.Start));
            if (issue.End - issue.Start >= TimeSpan.FromSeconds(1))
                sb.Append(" – ").Append(Time(issue.End)).Append("（").Append(FormatDuration(issue.End - issue.Start)).Append("）");
            sb.Append("</span></div><p class=\"issue-msg\">").Append(E(Shorten(SafeText(issue.Message), 400)));
            if (issue.Count > 1) sb.Append(" <span class=\"muted\">（").Append(issue.Count).Append(" 条相近错误）</span>");
            sb.Append("</p>");

            var shots = IssueTicks(issue, ticks);
            if (shots.Count > 0)
            {
                sb.Append("<div class=\"shots\">");
                foreach (var t in shots) AppendTick(sb, t, compact: true);
                sb.Append("</div>");
            }

            var excerpt = IssueExcerpt(issue, report.LogLines);
            if (excerpt.Count > 0) AppendLog(sb, excerpt);
            sb.Append("</article>");
        }
        sb.Append("</section>");

        // ---- timeline ----
        if (ticks.Count > 0)
        {
            sb.Append("<section><h2>画面时间线</h2><p class=\"muted\">点击截图查看原图，黄色边框标记问题时段。</p><div class=\"timeline\">");
            foreach (var t in ticks) AppendTick(sb, t, compact: false, flagged: report.Issues.Any(i => InIssue(t, i)));
            sb.Append("</div></section>");
        }

        // ---- log tail ----
        sb.Append("<section><h2>日志末尾</h2>");
        var tail = report.LogLines.TakeLast(TailLines).ToList();
        if (report.CommitSummary is { } commit) tail.Add(commit);
        if (tail.Count == 0) sb.Append("<p class=\"muted\">没有日志。</p>");
        else AppendLog(sb, tail);
        sb.Append("</section></main></body></html>");
        return sb.ToString();
    }

    private const string VideoMarker = """<meta name="ok-manager-clip-preview" content="2">""";

    // Export runs after the immutable capture. Project only candidates from its original
    // sequences. Never read file names from an editable parts.json or suggest an export succeeded.
    private static (string? Html, bool CanCheck) ClipPreview(RunEvidenceManifest? evidence)
    {
        if (evidence is not { SchemaVersion: 2, ReplayAvailable: true,
                MissingFileCount: 0, OmittedFrameCount: 0, Frames.Count: >= 2 } ||
            evidence.Frames.Any(f => f.GameFile == null)) return default;

        var gaps = new List<string>();
        var spans = new List<(int First, int Last)>();
        static string Range(int start, int end) => start == end ? $"{start}" : $"{start}–{end}";
        int first = evidence.Frames[0].Sequence, last = first;
        if (first > 1) gaps.Add(Range(1, first - 1));
        foreach (var frame in evidence.Frames.Skip(1))
        {
            if (frame.Sequence - last > 1)
            {
                spans.Add((first, last));
                gaps.Add(Range(last + 1, frame.Sequence - 1));
                first = frame.Sequence;
            }
            last = frame.Sequence;
        }
        spans.Add((first, last));
        if (last < evidence.CaptureCount) gaps.Add(Range(last + 1, evidence.CaptureCount));
        var missing = gaps.Count == 0 ? "" : $"缺少第 {string.Join("、", gaps)} 帧";
        if (spans.All(s => s.First == s.Last))
            return ($"""<p class="muted">{missing}，没有连续两帧，请查看原图。</p>""", false);

        var html = new StringBuilder($"""
            <details id="clips" class="replay-link"><summary style="cursor:pointer;padding:10px 0"><strong>检查本机视频</strong>{(missing.Length == 0 ? "" : " · " + missing)}</summary>
            <div style="display:flex;flex-wrap:wrap;gap:0 18px;line-height:3">
            """);
        foreach (var (start, end) in spans)
        {
            if (start == end)
            {
                html.Append($"""<a href="frames/{start:D5}-game.jpg">第 {start} 帧原图</a>""");
                continue;
            }
            var file = spans.Count > 1 ? $"replay-parts/part-{start:D5}-{end:D5}.mp4"
                : evidence.HasGaps ? "replay-segment.mp4" : "replay.mp4";
            html.Append($"""<span data-clip="{file}">第 {Range(start, end)} 帧</span>""");
        }
        return (html.Append("""
            </div><div class="muted" role="status">启用浏览器脚本后可检查本机视频。</div>
            <div hidden>请核对导出设置 <code style="overflow-wrap:anywhere">custom/run-video.json</code>、管家日志和视频文件。
            <button type="button" style="font:inherit;padding:8px 12px;color:inherit;border:1px solid var(--line);background:var(--bg);border-radius:6px;cursor:pointer">重新检查</button> · <a href="replay.html">查看截图回放</a></div>
            </details><script>
            (() => {
              const clips = document.getElementById('clips'), status = clips.querySelector('[role=status]');
              const retry = clips.querySelector('button'), help = retry.parentElement;
              const rows = [...clips.querySelectorAll('[data-clip]')].map(node => ({ node, label: node.textContent }));
              let player, probe, timer;
              function release(video) {
                if (!video) return;
                video.onerror = video.onloadeddata = null;
                video.pause();
                video.removeAttribute('src');
                video.load();
                video.remove();
              }
              function reportAvailability() {
                status.textContent = clips.querySelector('[data-clip] a')
                  ? '仅供预览。文件归属和完整性请核对管家日志。' : '未读到可播放的视频。';
              }
              function unavailable(row) {
                row.node.textContent = row.label + ' · 暂不可播';
                help.hidden = false;
              }
              function playback(row, url) {
                const link = document.createElement('a');
                link.href = url;
                link.style.display = 'inline-block';
                link.textContent = '播放' + row.label;
                row.node.replaceChildren(link);
                link.onclick = event => {
                  event.preventDefault();
                  release(player);
                  const video = player = document.createElement('video');
                  video.setAttribute('aria-label', row.label);
                  video.controls = video.playsInline = true;
                  video.style.cssText = 'display:block;width:100%;max-height:55vh;margin-top:8px;background:#000';
                  video.onerror = () => {
                    release(video); player = null; unavailable(row);
                    if (!probe) reportAvailability();
                  };
                  video.onloadeddata = () => video.scrollIntoView({ block: 'nearest' });
                  clips.append(video);
                  video.src = url;
                  video.play().catch(() => { /* Native controls allow manual playback. */ });
                };
              }
              // Decode just the first frame, in order. No requests before the user opens this section.
              function check(event) {
                if (event.currentTarget === retry) clips.querySelector('summary').focus({ preventScroll: true });
                clearTimeout(timer);
                release(player); release(probe);
                player = probe = null;
                help.hidden = true;
                for (const row of rows) row.node.textContent = row.label;
                status.textContent = clips.open ? '正在检查本机视频…' : '';
                if (!clips.open) return;
                let i = 0;
                function next() {
                  if (i === rows.length) { reportAvailability(); return; }
                  const row = rows[i++], path = row.node.dataset.clip;
                  if (location.protocol !== 'file:' || location.hostname ||
                      !/^(?:replay(?:-segment)?|replay-parts\/part-\d{5,10}-\d{5,10})\.mp4$/.test(path)) {
                    unavailable(row); queueMicrotask(next); return;
                  }
                  const url = new URL(path, location.href).href;
                  const video = probe = document.createElement('video');
                  function finish(ok) {
                    if (probe !== video) return;
                    clearTimeout(timer);
                    release(video); probe = null;
                    if (ok) playback(row, url); else unavailable(row);
                    next();
                  }
                  video.onloadeddata = () => finish(true);
                  video.onerror = () => finish(false);
                  timer = setTimeout(() => finish(false), 5000);
                  video.preload = 'auto';
                  video.src = url;
                }
                next();
              }
              clips.ontoggle = retry.onclick = check;
              if (location.hash === '#clips') clips.open = true;
            })();
            </script>
            """).ToString(), true);
    }

    private sealed record Tick(int Sequence, DateTimeOffset Time, RunFrame? App, RunFrame? Game);

    private static bool InIssue(Tick t, RunIssue issue) => issue.Kind switch
    {
        RunIssueKind.StillScreen or RunIssueKind.SilentLog => t.Time >= issue.Start && t.Time <= issue.End,
        RunIssueKind.Error => (t.Time - issue.Start).Duration() <= TimeSpan.FromSeconds(30),
        _ => false
    };

    /// <summary>Screens shown under an issue: start and end of a stuck stretch, around an error, the last one on failure.</summary>
    private static List<Tick> IssueTicks(RunIssue issue, List<Tick> ticks)
    {
        var result = new List<Tick>();
        switch (issue.Kind)
        {
            case RunIssueKind.StillScreen:
            case RunIssueKind.SilentLog:
                var inside = ticks.Where(t => t.Time >= issue.Start && t.Time <= issue.End).ToList();
                if (inside.Count > 0) result.Add(inside[0]);
                if (inside.Count > 1) result.Add(inside[^1]);
                break;
            case RunIssueKind.Error:
                var before = ticks.LastOrDefault(t => t.Time <= issue.Start);
                var after = ticks.FirstOrDefault(t => t.Time > issue.Start);
                if (before is not null) result.Add(before);
                if (after is not null) result.Add(after);
                break;
            default:
                if (ticks.Count > 0) result.Add(ticks[^1]);
                break;
        }
        return result;
    }

    private static List<LogEntry> IssueExcerpt(RunIssue issue, IReadOnlyList<LogEntry> lines)
    {
        if (issue.Kind == RunIssueKind.Failed)
            return lines.TakeLast(ExcerptLines).ToList();

        var from = issue.Start - TimeSpan.FromSeconds(issue.Kind == RunIssueKind.Error ? 10 : 20);
        var to = issue.End + TimeSpan.FromSeconds(5);
        return lines.Where(l => l.Timestamp.ToLocalTime() >= from && l.Timestamp.ToLocalTime() <= to)
            .TakeLast(ExcerptLines)
            .ToList();
    }

    private static void AppendTick(StringBuilder sb, Tick t, bool compact, bool flagged = false)
    {
        sb.Append("<figure class=\"tick").Append(flagged ? " flagged" : "").Append(compact ? " compact" : "").Append("\">");
        sb.Append("<figcaption>").Append(Time(t.Time));
        var change = (t.Game ?? t.App)?.Change;
        if (change is >= 0) sb.Append(" · 变化 ").Append((change.Value * 100).ToString("0.#")).Append('%');
        sb.Append("</figcaption><div class=\"pics\">");
        if (t.App is not null) Picture(sb, t.App, "程序");
        if (t.Game is not null) Picture(sb, t.Game, "游戏");
        sb.Append("</div></figure>");
    }

    private static void Picture(StringBuilder sb, RunFrame f, string label)
    {
        var src = "frames/" + Uri.EscapeDataString(f.FileName);
        sb.Append("<a href=\"").Append(src).Append("\" target=\"_blank\" rel=\"noopener\" title=\"").Append(label).Append("\">")
          .Append("<img loading=\"lazy\" src=\"").Append(src).Append("\" alt=\"").Append(label).Append(' ').Append(Time(f.Time)).Append("\">")
          .Append("<span>").Append(label).Append("</span></a>");
    }

    private static void AppendLog(StringBuilder sb, IEnumerable<LogEntry> lines)
    {
        sb.Append("<pre class=\"log\">");
        foreach (var l in lines)
        {
            var cls = RunMonitor.IsErrorLine(l) ? "err" : l.Level == LogLevelKind.Warning ? "wrn" : null;
            if (cls is not null) sb.Append("<span class=\"").Append(cls).Append("\">");
            sb.Append(E(SafeText(l.FormattedLine)));
            if (cls is not null) sb.Append("</span>");
            sb.Append('\n');
        }
        sb.Append("</pre>");
    }

    private static void Meta(StringBuilder sb, string label, string value)
        => sb.Append("<div><dt>").Append(label).Append("</dt><dd>").Append(E(value)).Append("</dd></div>");

    private static string Time(DateTimeOffset t) => t.ToLocalTime().ToString("HH:mm:ss");

    public static string FormatDuration(TimeSpan d)
        => d.TotalHours >= 1 ? $"{(int)d.TotalHours} 小时 {d.Minutes} 分"
            : d.TotalMinutes >= 1 ? $"{(int)d.TotalMinutes} 分 {d.Seconds} 秒"
            : $"{Math.Max(0, d.Seconds)} 秒";

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    internal static string CaptureSummary(RunEvidenceManifest manifest)
    {
        var text = manifest.FrameCount == 0 ? "无可用截图" : $"保留 {manifest.FrameCount} 组";
        if (manifest.MissingFileCount > 0) text += $"，{manifest.MissingFileCount} 张异常";
        if (manifest.OmittedFrameCount > 0) text += $"，精简 {manifest.OmittedFrameCount} 组";
        if (manifest.HasGaps && manifest.MissingFileCount == 0 && manifest.OmittedFrameCount == 0 && manifest.FrameCount > 0)
            text += "，游戏画面有缺口";
        return text;
    }

    // Reports can be attached to notifications. Never embed raw command lines or window titles.
    // Omit sensitive log lines as a whole rather than attempting to parse tool-specific argument formats.
    internal static string SafeText(string value)
        => SensitiveText().IsMatch(value) ? "已隐藏可能含隐私的信息" : value;

    [GeneratedRegex(@"验证码|登录码|特征码|密码|账号|帐号|口令|令牌|(?:password|passwd|secret|cookie|token|authorization|account|[a-z]*uid|api[_-]?key|otp)\b|\d{7,}|[\w.+-]+@[\w.-]+\.|[A-Za-z]:[\\/]|\\\\[^\\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex SensitiveText();

    private static string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);

    private const string Css = """
:root{--bg:#f6f7f9;--card:#fff;--text:#1b1f24;--muted:#626a73;--line:#dfe3e8;--good:#1a7f37;--good-bg:#dcf5e3;--warn:#9a6700;--warn-bg:#fff1c2;--bad:#c62828;--bad-bg:#fde2e2;--code:#f0f2f5}
@media (prefers-color-scheme:dark){:root{--bg:#16181c;--card:#1f2228;--text:#e6e8eb;--muted:#9aa3ad;--line:#2e333b;--good:#5fd38a;--good-bg:#173524;--warn:#f0c454;--warn-bg:#3a2f12;--bad:#ff7b7b;--bad-bg:#3d1b1b;--code:#14161a}}
*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--text);font:14px/1.6 "Segoe UI","Microsoft YaHei UI",sans-serif}
main{max-width:1180px;margin:0 auto;padding:24px 16px 48px}
header,section{background:var(--card);border:1px solid var(--line);border-radius:10px;padding:20px;margin-bottom:16px}
h1{margin:0 0 12px;font-size:24px}h2{margin:0 0 12px;font-size:18px}.eyebrow{margin:0;color:var(--muted);font-size:12px}
.verdict{display:inline-block;padding:6px 12px;border-radius:6px;font-weight:600;margin-bottom:12px}
.good{color:var(--good);background:var(--good-bg)}.warn{color:var(--warn);background:var(--warn-bg)}.bad{color:var(--bad);background:var(--bad-bg)}
.meta{display:grid;grid-template-columns:repeat(auto-fill,minmax(170px,1fr));gap:8px 16px;margin:0}.meta dt{color:var(--muted);font-size:12px}.meta dd{margin:0}
h1,.meta dd{overflow-wrap:anywhere}
.replay-link{margin:12px 0 0}.replay-link a{color:inherit;font-weight:600}
.muted{color:var(--muted)}
.issue{border-top:1px solid var(--line);padding:14px 0}.issue:first-of-type{border-top:0;padding-top:0}
.issue-head{display:flex;gap:10px;align-items:center;flex-wrap:wrap}.badge{padding:2px 8px;border-radius:4px;font-size:12px;font-weight:600}
.time{color:var(--muted);font-variant-numeric:tabular-nums}.issue-msg{margin:6px 0 10px;overflow-wrap:anywhere}
.shots,.timeline{display:grid;gap:12px}.shots{grid-template-columns:repeat(auto-fill,minmax(min(100%,280px),1fr))}.timeline{grid-template-columns:repeat(auto-fill,minmax(min(100%,340px),1fr))}
.tick{margin:0;border:1px solid var(--line);border-radius:8px;padding:8px;min-width:0}.tick.flagged{border-color:var(--warn)}
.tick figcaption{font-size:12px;color:var(--muted);margin-bottom:6px;font-variant-numeric:tabular-nums}
.pics{display:grid;grid-template-columns:repeat(auto-fit,minmax(0,1fr));gap:6px}.pics a{position:relative;display:block;color:inherit}
.pics img{display:block;width:100%;height:auto;border-radius:4px;background:#000}
.pics span{position:absolute;left:4px;top:4px;font-size:11px;padding:0 5px;border-radius:3px;background:rgba(0,0,0,.6);color:#fff}
.log{background:var(--code);border-radius:6px;padding:10px;margin:0;max-height:420px;overflow:auto;font:12px/1.5 Consolas,"Cascadia Mono",monospace;white-space:pre-wrap;overflow-wrap:anywhere}
.log .err{color:var(--bad);font-weight:600}.log .wrn{color:var(--warn)}
""";
}
