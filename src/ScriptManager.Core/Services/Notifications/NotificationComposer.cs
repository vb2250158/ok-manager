using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services.Notifications;

/// <summary>Turns a finished run into a <see cref="NotificationMessage"/>.</summary>
public static partial class NotificationComposer
{
    /// <summary>Budget for one inlined report file, below Discord's per-upload limit.</summary>
    public const long DefaultReportBudgetBytes = 8 * 1024 * 1024;

    public static NotificationMessage Compose(RunHistoryEntry entry, bool includeReports, long reportBudgetBytes = DefaultReportBudgetBytes)
    {
        var outcomeText = OutcomeText(entry.Outcome);
        var subject = entry.IsQueueRun
            ? Loc.Format("Reports_QueueRunTitle", entry.Items.Count)
            : RunHistoryEvidence.HasMultipleProjects(entry)
                ? Loc.Get("Reports_MultiProjectRun")
                : entry.Items.FirstOrDefault()?.ScriptName ?? Loc.Get("Reports_SingleRun");
        var title = $"{Loc.AppName}: {subject} · {outcomeText}";
        var duration = FormatDuration(entry.EndedAt - entry.StartedAt);
        var period = $"{entry.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm} – {entry.EndedAt.ToLocalTime():HH:mm} ({duration})";

        var text = new StringBuilder();
        text.AppendLine(entry.Summary).AppendLine(period).AppendLine();
        var md = new StringBuilder();
        md.Append("**").Append(MdEscape(entry.Summary)).Append("**\n\n").Append(MdEscape(period)).Append("\n\n");

        foreach (var item in entry.Items)
        {
            var line = ItemLine(item);
            text.Append(StatusIcon(item.Status)).Append(' ').AppendLine(line);
            md.Append("- ").Append(StatusIcon(item.Status)).Append(' ').Append(MdEscape(line)).Append('\n');
            if (!string.IsNullOrWhiteSpace(item.ErrorMessage) && item.Status == RunHistoryItemStatus.Failed)
            {
                var err = Shorten(item.ErrorMessage, 300);
                text.Append("   ").AppendLine(err);
                md.Append("  - ").Append(MdEscape(err)).Append('\n');
            }
        }

        var attachments = new List<NotificationAttachment>();
        if (includeReports)
        {
            foreach (var item in entry.Items)
            {
                if (string.IsNullOrWhiteSpace(item.ReportPath) || !File.Exists(item.ReportPath)) continue;
                try
                {
                    var html = InlineReport(item.ReportPath, reportBudgetBytes);
                    var name = SafeFileName($"{item.ScriptName}-{item.TargetName}-{item.StartedAt.ToLocalTime():HHmmss}") + ".html";
                    attachments.Add(new NotificationAttachment(name, "text/html", Encoding.UTF8.GetBytes(html)));
                }
                catch
                {
                    // A report that cannot be read is left out; the summary still goes out.
                }
            }
        }

        var shortText = entry.Items.Count == 1
            ? $"{ItemLine(entry.Items[0])}\n{entry.Summary}"
            : entry.Summary;

        return new NotificationMessage
        {
            Title = title,
            Text = text.ToString().TrimEnd(),
            Markdown = md.ToString().TrimEnd(),
            Html = RenderHtml(title, entry, period, outcomeText),
            Short = shortText,
            Outcome = entry.Outcome.ToString(),
            Attachments = attachments
        };
    }

    /// <summary>A short message saying a project has started (queue or Run button).</summary>
    public static NotificationMessage ComposeProjectStart(
        string scriptName, string? targetName, string? taskName, bool isQueueRun, DateTimeOffset startedAt)
    {
        var title = Loc.Format("Notify_StartTitle", Loc.AppName, scriptName);
        var parts = new List<string> { Loc.Get(isQueueRun ? "Reports_QueueRun" : "Reports_SingleRun") };
        if (!string.IsNullOrWhiteSpace(targetName)) parts.Add(targetName);
        if (!string.IsNullOrWhiteSpace(taskName)) parts.Add(taskName!);
        var details = string.Join(" · ", parts);
        var time = startedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        var line = Loc.Format("Notify_StartLine", scriptName);
        var html = $"<!doctype html><html><head><meta charset=\"utf-8\"><title>{E(title)}</title></head>" +
                   $"<body style=\"font-family:Segoe UI,Microsoft YaHei,sans-serif\"><h2>{E(title)}</h2>" +
                   $"<p>{E(details)}<br>{E(time)}</p></body></html>";
        return new NotificationMessage
        {
            Title = title,
            Text = $"{line}\n{details}\n{time}",
            Markdown = $"**{MdEscape(line)}**\n\n{MdEscape(details)}\n\n{MdEscape(time)}",
            Html = html,
            Short = $"{details}\n{time}",
            Outcome = "Started"
        };
    }

    public static NotificationMessage ComposeTest()
    {
        var title = Loc.Format("Notify_TestTitle", Loc.AppName);
        var body = Loc.Format("Notify_TestBody", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        var html = $"<!doctype html><html><head><meta charset=\"utf-8\"><title>{E(title)}</title></head>" +
                   $"<body style=\"font-family:Segoe UI,Microsoft YaHei,sans-serif\"><h2>{E(title)}</h2><p>{E(body)}</p></body></html>";
        return new NotificationMessage
        {
            Title = title,
            Text = body,
            Markdown = body,
            Html = html,
            Short = body,
            Outcome = "Test"
        };
    }

    public static bool ShouldNotify(NotificationSettings settings, RunHistoryEntry entry)
    {
        if (entry.IsQueueRun ? !settings.NotifyQueueRuns : !settings.NotifySingleRuns) return false;
        var failed = entry.Outcome is RunHistoryOutcome.Failed or RunHistoryOutcome.PartialFailed;
        return settings.Trigger switch
        {
            NotificationTrigger.FailuresOnly => failed,
            NotificationTrigger.ProblemsOnly => failed || entry.Items.Any(i => i.IssueCount > 0),
            _ => true
        };
    }

    private static string ItemLine(RunHistoryItem item)
    {
        var parts = new List<string> { item.ScriptName };
        if (!string.IsNullOrWhiteSpace(item.TargetName)) parts.Add(item.TargetName);
        if (!string.IsNullOrWhiteSpace(item.TaskName)) parts.Add(item.TaskName!);
        parts.Add(ItemStatusText(item.Status));
        parts.Add(FormatDuration(item.EndedAt - item.StartedAt));
        if (item.IssueCount > 0) parts.Add(Loc.Format("Reports_IssueFound", item.IssueCount));
        return string.Join(" · ", parts);
    }

    private static string RenderHtml(string title, RunHistoryEntry entry, string period, string outcomeText)
    {
        var color = entry.Outcome switch
        {
            RunHistoryOutcome.Succeeded => "#16a34a",
            RunHistoryOutcome.Cancelled => "#d97706",
            _ => "#dc2626"
        };
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html><head><meta charset=\"utf-8\"><title>").Append(E(title)).Append("</title></head>")
          .Append("<body style=\"margin:0;padding:16px;background:#f5f5f5;font-family:'Segoe UI','Microsoft YaHei',sans-serif;color:#1f2937\">")
          .Append("<div style=\"max-width:720px;margin:0 auto;background:#fff;border-radius:8px;padding:20px;border:1px solid #e5e7eb\">")
          .Append("<p style=\"margin:0;color:#6b7280;font-size:12px\">").Append(E(Loc.AppName)).Append("</p>")
          .Append("<h2 style=\"margin:4px 0 8px\">").Append(E(title)).Append("</h2>")
          .Append("<p style=\"margin:0 0 4px\"><span style=\"display:inline-block;padding:2px 10px;border-radius:10px;color:#fff;background:")
          .Append(color).Append("\">").Append(E(outcomeText)).Append("</span> ").Append(E(entry.Summary)).Append("</p>")
          .Append("<p style=\"margin:0 0 16px;color:#6b7280;font-size:13px\">").Append(E(period)).Append("</p>")
          .Append("<table style=\"width:100%;border-collapse:collapse;font-size:13px\">");

        foreach (var item in entry.Items)
        {
            var itemColor = item.Status switch
            {
                RunHistoryItemStatus.Succeeded => "#16a34a",
                RunHistoryItemStatus.Cancelled => "#d97706",
                _ => "#dc2626"
            };
            sb.Append("<tr style=\"border-top:1px solid #e5e7eb\"><td style=\"padding:8px 4px;vertical-align:top\"><b>")
              .Append(E(item.ScriptName)).Append("</b>");
            var sub = string.Join(" · ", new[] { item.TargetName, item.TaskName }.Where(s => !string.IsNullOrWhiteSpace(s)));
            if (sub.Length > 0) sb.Append("<br><span style=\"color:#6b7280\">").Append(E(sub)).Append("</span>");
            if (item.Status == RunHistoryItemStatus.Failed && !string.IsNullOrWhiteSpace(item.ErrorMessage))
                sb.Append("<br><span style=\"color:#dc2626\">").Append(E(Shorten(item.ErrorMessage, 500))).Append("</span>");
            sb.Append("</td><td style=\"padding:8px 4px;vertical-align:top;white-space:nowrap;color:").Append(itemColor).Append("\">")
              .Append(E(ItemStatusText(item.Status))).Append("</td><td style=\"padding:8px 4px;vertical-align:top;white-space:nowrap\">")
              .Append(E(FormatDuration(item.EndedAt - item.StartedAt))).Append("</td><td style=\"padding:8px 4px;vertical-align:top;white-space:nowrap;color:#6b7280\">")
              .Append(E(item.IssueCount > 0 ? Loc.Format("Reports_IssueFound", item.IssueCount) : Loc.Get("Reports_NoIssues")))
              .Append("</td></tr>");
        }

        sb.Append("</table></div></body></html>");
        return sb.ToString();
    }

    /// <summary>
    /// Reads a report.html and replaces its frames/*.jpg links with data URIs, so it opens anywhere.
    /// Screenshots past <paramref name="budgetBytes"/> are dropped and their alt text kept.
    /// </summary>
    public static string InlineReport(string reportPath, long budgetBytes)
    {
        var html = File.ReadAllText(reportPath);
        var dir = Path.GetDirectoryName(reportPath)!;
        long used = Encoding.UTF8.GetByteCount(html);
        return FrameImageRegex().Replace(html, m =>
        {
            var file = Uri.UnescapeDataString(m.Groups["file"].Value);
            var path = Path.Combine(dir, "frames", Path.GetFileName(file));
            try
            {
                var info = new FileInfo(path);
                var encodedSize = (info.Length + 2) / 3 * 4 + 32;
                if (!info.Exists || used + encodedSize > budgetBytes)
                    return m.Groups["pre"].Value + "src=\"data:,\"";
                used += encodedSize;
                var mime = path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
                return m.Groups["pre"].Value + "src=\"data:" + mime + ";base64," + Convert.ToBase64String(File.ReadAllBytes(path)) + "\"";
            }
            catch
            {
                return m.Groups["pre"].Value + "src=\"data:,\"";
            }
        });
    }

    [GeneratedRegex("(?<pre><img\\b[^>]*?)src=\"frames/(?<file>[^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FrameImageRegex();

    public static string OutcomeText(RunHistoryOutcome outcome) => outcome switch
    {
        RunHistoryOutcome.Succeeded => Loc.Get("Reports_OutcomeSucceeded"),
        RunHistoryOutcome.PartialFailed => Loc.Get("Reports_OutcomePartialFailed"),
        RunHistoryOutcome.Failed => Loc.Get("Reports_OutcomeFailed"),
        _ => Loc.Get("Reports_OutcomeCancelled")
    };

    private static string ItemStatusText(RunHistoryItemStatus status) => status switch
    {
        RunHistoryItemStatus.Succeeded => Loc.Get("Reports_ItemSucceeded"),
        RunHistoryItemStatus.Failed => Loc.Get("Reports_ItemFailed"),
        _ => Loc.Get("Reports_ItemCancelled")
    };

    private static string StatusIcon(RunHistoryItemStatus status) => status switch
    {
        RunHistoryItemStatus.Succeeded => "✅",
        RunHistoryItemStatus.Failed => "❌",
        _ => "⏹️"
    };

    public static string FormatDuration(TimeSpan d)
    {
        if (d < TimeSpan.Zero) d = TimeSpan.Zero;
        if (d.TotalHours >= 1) return Loc.Format("Reports_DurationHms", (int)d.TotalHours, d.Minutes, d.Seconds);
        if (d.TotalMinutes >= 1) return Loc.Format("Reports_DurationMs", d.Minutes, d.Seconds);
        return Loc.Format("Reports_DurationS", d.Seconds);
    }

    private static string Shorten(string s, int max)
    {
        s = s.Trim();
        return s.Length <= max ? s : s[..max] + "…";
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) || c == ' ' ? '_' : c).ToArray());
        return cleaned.Length > 80 ? cleaned[..80] : cleaned;
    }

    // Backslash escapes show up literally on WeCom and DingTalk, so only the bold marker is neutralised.
    private static string MdEscape(string s) => s.Replace("**", "*​*");

    private static string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);
}
