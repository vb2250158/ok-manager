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
        var frames = report.Frames
            .GroupBy(f => f.Sequence)
            .OrderBy(g => g.Key)
            .Select(g => new ReplayTick(
                g.Key,
                g.Min(f => f.Time),
                g.Where(f => f.Kind == RunFrameKinds.Game).Select(f => f.FileName).FirstOrDefault(),
                g.Where(f => f.Kind == RunFrameKinds.App).Select(f => f.FileName).FirstOrDefault()))
            .ToList();

        var evidence = new EvidenceManifest(
            SchemaVersion: 1,
            GeneratedAt: DateTimeOffset.Now,
            Name: report.Manifest.Name,
            ScriptId: report.Manifest.Id,
            StartedAt: report.StartedAt,
            EndedAt: report.EndedAt,
            ExitCode: report.Result.ExitCode,
            WasCancelled: report.Result.WasCancelled,
            FrameCount: frames.Count,
            Frames: frames);

        File.WriteAllText(
            Path.Combine(reportDirectory, "evidence.json"),
            JsonSerializer.Serialize(evidence, JsonOptions),
            new UTF8Encoding(false));
        File.WriteAllText(
            Path.Combine(reportDirectory, "replay.html"),
            RenderReplay(evidence),
            new UTF8Encoding(false));
    }

    private static string RenderReplay(EvidenceManifest evidence)
    {
        var data = JsonSerializer.Serialize(evidence, JsonOptions)
            .Replace("</", "<\\/");
        var title = System.Net.WebUtility.HtmlEncode(evidence.Name);
        var html = """
<!doctype html>
<html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>__TITLE__ 证据回放</title>
<style>
:root{color-scheme:light dark}body{font:14px/1.5 "Segoe UI","Microsoft YaHei UI",sans-serif;margin:0;background:#16181c;color:#e6e8eb}
main{max-width:1100px;margin:auto;padding:20px}header,section{background:#1f2228;border:1px solid #343a43;border-radius:10px;padding:16px;margin-bottom:14px}
h1{margin:0 0 8px;font-size:22px}.muted{color:#9aa3ad}.controls{display:flex;gap:8px;align-items:center;flex-wrap:wrap}button{font:inherit;padding:6px 12px;border:1px solid #59636f;border-radius:6px;background:#2b3139;color:inherit;cursor:pointer}button:hover{background:#3a424d}
#frame{display:block;width:100%;max-height:70vh;object-fit:contain;background:#000;border-radius:6px}.caption{display:flex;justify-content:space-between;gap:10px;margin-top:8px;color:#b8c0ca}.bar{width:100%}code{font-family:Consolas,"Cascadia Mono",monospace}
</style></head><body><main><header><h1>__TITLE__ 证据回放</h1><p class="muted">离线回放 __FRAME_COUNT__ 组截图。原始文件保存在 <code>frames/</code>，机器可读清单为 <code>evidence.json</code>。</p></header>
<section><img id="frame" alt="运行截图"><div class="caption"><span id="caption"></span><span id="status"></span></div><input id="bar" class="bar" type="range" min="0" max="0" value="0"><div class="controls"><button id="prev">上一帧</button><button id="play">播放</button><button id="next">下一帧</button><label>间隔 <select id="speed"><option value="500">0.5 秒</option><option value="1000" selected>1 秒</option><option value="2000">2 秒</option></select></label></div></section>
</main><script>
const evidence=__DATA__;const ticks=evidence.Frames||[];let index=0,timer=null;
const image=document.getElementById('frame'),caption=document.getElementById('caption'),status=document.getElementById('status'),bar=document.getElementById('bar'),play=document.getElementById('play'),speed=document.getElementById('speed');
bar.max=Math.max(0,ticks.length-1);
function file(t){return t.GameFile||t.AppFile||''}function show(i){if(!ticks.length){caption.textContent='没有截图';status.textContent='';return}index=Math.max(0,Math.min(ticks.length-1,i));const t=ticks[index];const src=file(t);image.src=src?'frames/'+encodeURIComponent(src):'';caption.textContent=new Date(t.Time).toLocaleString()+' · '+(src||'无文件');status.textContent=(index+1)+' / '+ticks.length;bar.value=index}
function step(d){show(index+d);if(index===ticks.length-1&&timer)toggle()}
function toggle(){if(timer){clearInterval(timer);timer=null;play.textContent='播放'}else{timer=setInterval(()=>step(1),Number(speed.value));play.textContent='暂停'}}
document.getElementById('prev').onclick=()=>step(-1);document.getElementById('next').onclick=()=>step(1);play.onclick=toggle;bar.oninput=()=>show(Number(bar.value));speed.onchange=()=>{if(timer){toggle();toggle()}};show(0);
</script></body></html>
""";
        return html
            .Replace("__TITLE__", title, StringComparison.Ordinal)
            .Replace("__FRAME_COUNT__", evidence.FrameCount.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__DATA__", data, StringComparison.Ordinal);
    }

    private sealed record EvidenceManifest(
        int SchemaVersion,
        DateTimeOffset GeneratedAt,
        string Name,
        string ScriptId,
        DateTimeOffset StartedAt,
        DateTimeOffset EndedAt,
        int ExitCode,
        bool WasCancelled,
        int FrameCount,
        IReadOnlyList<ReplayTick> Frames);

    private sealed record ReplayTick(int Sequence, DateTimeOffset Time, string? GameFile, string? AppFile);
}
