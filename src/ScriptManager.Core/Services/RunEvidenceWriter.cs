using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>
/// Writes the durable evidence that accompanies a run report.
/// The HTML replay intentionally uses the already captured JPEG frames, so it works offline and
/// remains inspectable without a video codec or a running manager.
/// </summary>
public static class RunEvidenceWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static void Write(RunReport report, string reportDirectory)
    {
        Directory.CreateDirectory(reportDirectory);
        var (manifest, _) = Inspect(report, reportDirectory);
        WriteCompanions(manifest, reportDirectory);
    }

    internal static string WriteReport(RunReport report, string directory, bool saveReplay)
    {
        Directory.CreateDirectory(directory);
        var (manifest, validFrames) = Inspect(report, directory);
        string path = Path.Combine(directory, "report.html");
        var available = false;
        if (saveReplay)
        {
            try
            {
                WriteCompanions(manifest, directory);
                available = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Preserve this run's readable timeline when optional companions could not be saved.
            }
        }

        WriteNew(path, RunReportWriter.Render(report with { Frames = validFrames }, manifest, saveReplay, available));
        return path;
    }

    private static void WriteCompanions(RunEvidenceManifest manifest, string directory)
    {
        WriteNew(Path.Combine(directory, "replay.html"), RenderReplay(manifest));
        WriteNew(Path.Combine(directory, "evidence.json"), JsonSerializer.Serialize(manifest, JsonOptions));
    }

    private static void WriteNew(string file, string text)
    {
        using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(text);
    }

    private static (RunEvidenceManifest Manifest, List<RunFrame> Frames) Inspect(RunReport report, string directory)
    {
        var ticks = new List<RunEvidenceTick>();
        var valid = new List<RunFrame>();
        var result = report.Result;
        var sameScript = report.Manifest.Id.Equals(result.ScriptId, StringComparison.OrdinalIgnoreCase);
        int captured = report.CaptureCount;
        foreach (var group in report.Frames.GroupBy(f => f.Sequence).OrderBy(g => g.Key))
        {
            captured = Math.Max(captured, group.Key);
            var game = Read(RunFrameKinds.Game, out var gameHash);
            var app = Read(RunFrameKinds.App, out var appHash);
            if (game is null && app is null) continue;
            ticks.Add(new RunEvidenceTick
            {
                Sequence = group.Key,
                Time = (game ?? app!).Time,
                GameFile = game?.FileName,
                GameSha256 = gameHash,
                AppFile = app?.FileName,
                AppSha256 = appHash
            });

            RunFrame? Read(string kind, out string? hash)
            {
                hash = null;
                var candidates = group.Where(f => f.Kind == kind).Take(2).ToArray();
                if (!sameScript || candidates.Length != 1) return null;
                var frame = candidates[0];
                if (frame.Time < report.StartedAt || frame.Time > report.EndedAt ||
                    (ticks.Count > 0 && frame.Time < ticks[^1].Time) ||
                    !TryReadFrame(directory, frame.Sequence, kind, frame.FileName, out var digest)) return null;
                valid.Add(frame);
                hash = digest;
                return frame;
            }
        }

        var rejected = report.Frames.Count - valid.Count;
        return (new RunEvidenceManifest
        {
            SchemaVersion = 2,
            ReportId = report.ReportId,
            GeneratedAt = DateTimeOffset.Now,
            Name = RunReportWriter.SafeText(report.Manifest.Name),
            ScriptId = report.Manifest.Id,
            StartedAt = report.StartedAt,
            EndedAt = report.EndedAt,
            ExitCode = result.ExitCode,
            WasCancelled = result.WasCancelled,
            TimedOut = result.TimedOut,
            ProcessSucceeded = sameScript && result.GetHistoryStatus() == RunHistoryItemStatus.Succeeded,
            ClaimStatus = "unverified",
            ReplayAvailable = ticks.Count >= 2,
            HasGaps = rejected != 0 || ticks.Count == 0 || captured != ticks.Count || ticks.Any(t => t.GameFile is null),
            MissingFileCount = rejected,
            CaptureCount = captured,
            OmittedFrameCount = report.OmittedFrameCount,
            FrameCount = ticks.Count,
            Frames = ticks
        }, valid);
    }

    internal static bool TryFramePath(string directory, RunFrame frame, out string path)
        => TryFramePath(directory, frame.Sequence, frame.Kind, frame.FileName, out path);

    internal static bool TryFramePath(string directory, int sequence, string kind, string fileName, out string path)
    {
        path = string.Empty;
        if (sequence < 1 || kind is not (RunFrameKinds.Game or RunFrameKinds.App) ||
            fileName != $"{sequence:D5}-{kind}.jpg") return false;
        var frames = Path.Combine(directory, "frames");
        path = Path.Combine(frames, fileName);
        try
        {
            return (File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0 &&
                   (File.GetAttributes(frames) & FileAttributes.ReparsePoint) == 0 &&
                   (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Read, decode and bind a JPEG under one read lock. A broken file affects only that frame.</summary>
    internal static bool TryReadFrame(string reportDirectory, int sequence, string kind, string fileName,
        out string sha256, Action<System.Drawing.Bitmap>? onDecoded = null)
    {
        sha256 = string.Empty;
        if (!TryFramePath(reportDirectory, sequence, kind, fileName, out var path)) return false;
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is < 16 or > 32 * 1024 * 1024 || stream.ReadByte() != 0xff || stream.ReadByte() != 0xd8)
                return false;
            // GDI+ alone may accept truncated JPEGs by inventing a missing end marker.
            stream.Seek(-2, SeekOrigin.End);
            if (stream.ReadByte() != 0xff || stream.ReadByte() != 0xd9) return false;
            stream.Position = 0;
            var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
            stream.Position = 0;
            using var image = System.Drawing.Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
            if (image is not System.Drawing.Bitmap bitmap || image.RawFormat.Guid != System.Drawing.Imaging.ImageFormat.Jpeg.Guid ||
                image.Width > 8192 || image.Height > 8192 || (long)image.Width * image.Height > 16_777_216) return false;
            onDecoded?.Invoke(bitmap);
            sha256 = digest;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                   OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
        {
            return false;
        }
    }
    internal static bool ReplayMatches(RunEvidenceManifest manifest, string actualHtml)
        => manifest.SchemaVersion == 2 && (actualHtml == RenderReplay(manifest) ||
            actualHtml == RenderReplay(manifest, "\n"));

    private static string RenderReplay(RunEvidenceManifest evidence, string newline = "\r\n")
    {
        var data = JsonSerializer.Serialize(evidence, JsonOptions);
        var title = System.Net.WebUtility.HtmlEncode(evidence.Name);
        var summary = RunReportWriter.CaptureSummary(evidence);
        FormattableString template = $$"""
<!doctype html>
<html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<meta name="ok-manager-report-id" content="{{evidence.ReportId:D}}">
<title>{{title}} 证据回放</title>
<style>
:root{color-scheme:dark}*{box-sizing:border-box}body{font:14px/1.5 "Segoe UI","Microsoft YaHei UI",sans-serif;margin:0;background:#16181c;color:#e6e8eb}
main{max-width:1100px;margin:auto;padding:20px}header,section{background:#1f2228;border:1px solid #343a43;border-radius:10px;padding:16px;margin-bottom:14px}
h1{margin:0 0 8px;font-size:22px;overflow-wrap:anywhere}.muted{color:#b8c0ca;margin:6px 0}a{color:#a1ccff}
.controls{display:flex;gap:8px;align-items:center;flex-wrap:wrap}button,select{font:inherit;padding:6px 10px;border:1px solid #59636f;border-radius:6px;background:#2b3139;color:inherit;cursor:pointer}button:hover:enabled{background:#3a424d}button:disabled,select:disabled{opacity:.55;cursor:default}
#frame{width:100%;max-height:65vh;object-fit:contain;background:#000;border-radius:6px}.caption{display:flex;justify-content:space-between;flex-wrap:wrap;gap:4px;margin-top:8px;color:#b8c0ca}.bar{width:100%;margin:12px 0}.warning{color:#f5c465}
</style></head><body><main><header><h1>{{title}} 证据回放</h1>
<p class="muted">生成时{{summary}} · 领取未核验</p><a href="report.html">返回运行报告</a> · <a href="evidence.json">查看证据清单</a></header>
<section><img id="frame" hidden alt="运行截图"><p role="status" id="hint" class="warning" hidden></p>
<div id="viewer" hidden><div class="caption"><span id="caption"></span><span id="status"></span></div>
<input id="bar" aria-label="截图序号" class="bar" type="range" min="0" max="0" value="0">
<div class="controls"><button id="prev">上一帧</button><button id="play">播放</button><button id="next">下一帧</button>
<label>间隔 <select id="speed"><option value="500">0.5 秒</option><option value="1000" selected>1 秒</option><option value="2000">2 秒</option></select></label>
<button id="alternate" hidden>查看程序截图</button></div></div></section>
</main><script>
const evidence={{data}};const ticks=evidence.Frames;
const byId=id=>document.getElementById(id);
const image=byId('frame'), bar=byId('bar'), play=byId('play'), speed=byId('speed'), prev=byId('prev'), next=byId('next'), alternate=byId('alternate'), hint=byId('hint');
let index=0, timer=null, app=false;
const last=ticks.length-1;
function pause(){
  clearInterval(timer); timer=null; play.textContent='播放';
}
function show(i){
  index=i;
  const t=ticks[i], useApp=!t.GameFile || app && t.AppFile;
  const file=useApp?t.AppFile:t.GameFile;
  image.hidden=true; hint.hidden=true;
  const src='frames/'+encodeURIComponent(file);
  image.alt=(useApp?'程序':'游戏')+'截图 '+t.Sequence;
  image.onload=()=>{image.hidden=false};
  image.onerror=()=>{
    pause(); image.hidden=true; hint.hidden=false;
    hint.textContent='截图缺失或损坏。请检查 '+src+'，或切换到其他截图。';
  };
  image.src=src;
  byId('caption').textContent=t.Time.slice(11,19)+' · '+(useApp?'程序':'游戏')+' · '+file;
  byId('status').textContent=(i+1)+' / '+ticks.length;
  alternate.hidden=!(t.GameFile && t.AppFile);
  alternate.textContent=useApp?'查看游戏截图':'查看程序截图';
  bar.value=i; prev.disabled=i===0; next.disabled=i===last;
  if(i===last)pause();
}
function start(){
  if(index===last)show(0);
  play.textContent='暂停';
  timer=setInterval(()=>show(index+1),Number(speed.value));
}
if(!ticks.length){
  hint.hidden=false;
  hint.textContent='没有可显示的截图。请检查游戏窗口配置和报告目录，再核对原任务。';
}else{
  byId('viewer').hidden=false;
  bar.max=last;
  play.disabled=bar.disabled=speed.disabled=last===0;
  prev.onclick=()=>{pause();show(index-1)};
  next.onclick=()=>{pause();show(index+1)};
  alternate.onclick=()=>{pause();app=!app;show(index)};
  bar.oninput=()=>{pause();show(Number(bar.value))};
  play.onclick=()=>timer===null?start():pause();
  speed.onchange=()=>{if(timer!==null){pause();start()} };
  show(0);
}
</script></body></html>
""";
        // Earlier builds used the checkout's literal line ending. Format only the
        // template, never normalize input, embedded JSON, title or any other values.
        return string.Format(System.Globalization.CultureInfo.InvariantCulture,
            template.Format.ReplaceLineEndings(newline), template.GetArguments());
    }
}
