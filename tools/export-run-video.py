"""Export the game screenshots in one local OK-Manager v2 report as silent VFR H.264."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys
import tempfile
from datetime import datetime, timezone
from uuid import UUID, uuid4


class ExportError(Exception):
    pass


def check(ok, message):
    if not ok:
        raise ExportError(message)


def local_item(path, directory=False):
    info = path.lstat()
    check(not getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT
          and (stat.S_ISDIR if directory else stat.S_ISREG)(info.st_mode),
          "报告必须使用本地文件和目录，不能包含链接")
    return info


def timestamp(value):
    # Python 3.10 accepts 3/6 digits, while DateTimeOffset can produce 0..7.
    match = re.fullmatch(r"(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d)(?:\.(\d{1,7}))?(Z|[+-]\d\d:\d\d)", value)
    check(match, "需要含时区的采样时间")
    base, fraction, zone = match.groups()
    iso = base + "." + (fraction or "").ljust(6, "0")[:6] + zone.replace("Z", "+00:00")
    return datetime.fromisoformat(iso).astimezone(timezone.utc)


def timeline(manifest, split=False):
    frames = manifest["Frames"]
    check(manifest["ReplayAvailable"] is True and isinstance(frames, list) and len(frames) >= 2
          and type(manifest["FrameCount"]) is int and len(frames) == manifest["FrameCount"],
          "可回放帧不足或帧数不符")
    count = manifest["CaptureCount"]
    check(type(count) is int and len(frames) <= count <= 2147483647, "采样范围无效")
    segment = len(frames) != count
    check(manifest["HasGaps"] is segment and all(type(manifest[k]) is int and manifest[k] == 0
          for k in ("MissingFileCount", "OmittedFrameCount")), "报告含丢失或精简的帧")
    times, runs, gaps = [], [], []
    previous = 0
    for frame in frames:
        seq = frame["Sequence"]
        check(type(seq) is int and previous < seq <= count and frame["GameFile"] == f"{seq:05d}-game.jpg",
              "游戏采样序号或文件名不符")
        if seq > previous + 1:
            check(split or not previous, "游戏帧不连续，可另用 --split-at-gaps 分段核查")
            gaps.append([previous + 1, seq - 1])
        if not previous or seq > previous + 1:
            runs.append([])
        runs[-1].append(frame)
        times.append(timestamp(frame["Time"]))
        previous = seq
    if previous < count:
        gaps.append([previous + 1, count])
    check(not split or len(runs) > 1, "只有中间缺采的报告才可分段")
    end = timestamp(manifest["EndedAt"])
    check(timestamp(manifest["StartedAt"]) <= times[0] and times[-1] <= end, "截图超出本次运行时段")
    pts = [round((t - times[0]).total_seconds() * 1000) for t in times]
    check(all(a < b for a, b in zip(pts, pts[1:])), "帧时间必须按毫秒递增")
    return runs, gaps, None if segment else end


def timing(frames, end):
    times = [timestamp(f["Time"]) for f in frames]
    pts = [round((t - times[0]).total_seconds() * 1000) for t in times]
    check(all(a < b for a, b in zip(pts, pts[1:])), "帧时间必须按毫秒递增")
    # A partial replay stops at the last sample, never padding an unobserved tail.
    stop = end or times[-1]
    duration = max(pts[-1] + 1, round((stop - times[0]).total_seconds() * 1000))
    span = f"{times[0].isoformat()} .. {stop.isoformat()}"
    return pts, duration, span


def tools(ffmpeg):
    suffix = ".exe" if os.name == "nt" else ""
    if ffmpeg is None:
        paths = (Path(p) / ("ffmpeg" + suffix) for p in os.get_exec_path() if Path(p).is_absolute())
        ffmpeg = next((path for path in paths if path.is_file()), None)
    check(ffmpeg and ffmpeg.is_file(), "未找到 FFmpeg，请指定 --ffmpeg 路径")
    probe = ffmpeg.absolute().with_name("ffprobe" + suffix)
    check(probe.is_file(), "需要与 FFmpeg 同目录的 ffprobe")
    return ffmpeg.absolute(), probe


def run(command, folder, timeout):
    result = subprocess.run(command, cwd=folder, stdin=subprocess.DEVNULL, capture_output=True,
                            timeout=timeout)
    check(result.returncode == 0 and not result.stderr,
          f"{command[0].stem} 失败，请检查 JPEG、编码器及剩余磁盘空间")
    return result.stdout


def export(directory, ffmpeg, expected_id=None, recover=False, split_at_gaps=None, *, managed_parts=False):
    check(not managed_parts or (expected_id and split_at_gaps is None), "自动分段须绑定报告且不可指定输出目录")
    encoder, probe = tools(ffmpeg)
    folder = directory.absolute()
    if managed_parts:
        check(not str(folder).startswith(("//", "\\\\")), "自动分段需要本地报告")
    local_item(folder, True)
    source = folder / "evidence.json"
    local_item(source)
    # The manual CLI also participates in the manager's Windows cleanup preflight.
    # Keep the original content checks: an open handle is not proof the bytes are unchanged.
    with source.open("rb") as evidence:
        _export(folder, evidence, encoder, probe, expected_id, recover, split_at_gaps, managed_parts)


def _export(folder, evidence, encoder, probe, expected_id, recover, split_at_gaps, managed_parts):
    source, raw = Path(evidence.name), evidence.read()
    manifest = json.loads(raw)
    report_id = UUID(manifest["ReportId"])
    check(manifest["SchemaVersion"] == 2 and report_id.int, "需要带报告 ID 的 v2 清单")
    check(expected_id is None or report_id == expected_id, "报告编号与本轮不符")
    marker = f'<meta name="ok-manager-report-id" content="{report_id}">'.encode()
    # The manager checks the mutable report page with delete sharing. Never lock it while
    # the history store is attaching a verdict. The replay page remains immutable.
    pages = ["replay.html"] if expected_id and split_at_gaps is None else ["report.html", "replay.html"]
    for page in (folder / filename for filename in pages):
        if expected_id or split_at_gaps is not None or os.path.lexists(page):
            local_item(page)
            with page.open("rb") as stream:
                check(marker in stream.read(4096), "报告与清单不属于同一运行")
    split = managed_parts or split_at_gaps is not None
    if split:
        # Segments must come from the unmodified v2 replay, not a detached list of surviving files.
        replay = (folder / "replay.html").read_bytes().replace(b"\r\n", b"\n")
        check(b"const evidence=" + raw.replace(b"\r\n", b"\n") + b";const ticks=evidence.Frames;" in replay,
              "回放页和清单的采样记录不一致")
    runs, gaps, end = timeline(manifest, split)
    local_item(folder / "frames", True)
    provenance = f"ReportId={report_id} SHA256={hashlib.sha256(raw).hexdigest()}"
    if split:
        check(not recover, "请为分段导出选择新目录")
        export_parts(folder, split_at_gaps, runs, gaps, manifest, encoder, probe, source, raw, provenance)
        return
    pts, duration, span = timing(runs[0], end)
    name = "replay-segment.mp4" if gaps else "replay.mp4"
    if recover and os.path.lexists(folder / name):
        name = f"{Path(name).stem}-recovered-{uuid4().hex}.mp4"
    tag = f"OK-Manager sampled {'segment' if gaps else 'replay'} {span} {provenance}"
    write_video(folder, folder, runs[0], name, tag, pts, duration, encoder, probe, source, raw)
    print(f"{name}  {'采样片段' if gaps else '采样回放'}  {span}  {len(pts)} 帧")


def read_image(folder, frame):
    path = folder / "frames" / frame["GameFile"]
    check(16 <= local_item(path).st_size <= 32 * 1024 * 1024, "游戏帧大小异常")
    image = path.read_bytes()
    check(image.startswith(b"\xff\xd8") and image.endswith(b"\xff\xd9")
          and hashlib.sha256(image).hexdigest() == frame["GameSha256"],
          f"第 {frame['Sequence']} 帧与原图摘要不符")
    return image


def write_video(folder, output, frames, name, tag, pts, duration, encoder, probe, source, raw, verify=False):
    destination = output / name
    existing = verify or os.path.lexists(destination)
    if existing:
        local_item(destination)
    with tempfile.TemporaryDirectory(dir=output.parent if verify else output, prefix=".video-") as scratch:
        work = Path(scratch)
        lines = ["ffconcat version 1.0"]
        for index, frame in enumerate(frames):
            image = read_image(folder, frame)
            if not existing:
                # Only verified bytes and generated leaf names reach the concat demuxer.
                (work / f"{index}.jpg").write_bytes(image)
                lines.extend([f"file {index}.jpg", "option framerate 1000"])
                if index + 1 < len(pts):
                    lines.append(f"duration {(pts[index + 1] - pts[index]) / 1000:.3f}")

        limit = max(120, len(pts) * 2)
        if not existing:
            (work / "input.txt").write_text("\n".join(lines) + "\n", encoding="ascii")
            # Input time base is 1 ms. No interpolation, application screenshots or audio.
            run([encoder, "-v", "error", "-xerror", "-nostdin", "-protocol_whitelist", "file",
                 "-f", "concat", "-safe", "0", "-i", "input.txt", "-map", "0:v:0", "-an",
                 "-map_metadata", "-1", "-vf", "scale=1280:720:force_original_aspect_ratio=decrease:"
                 "force_divisible_by=2,pad=1280:720:(ow-iw)/2:(oh-ih)/2,setsar=1,format=yuv420p",
                 "-c:v", "libx264", "-preset", "veryfast", "-threads", "2", "-g", "1",
                 "-fps_mode", "passthrough", "-enc_time_base", "1:1000", "-video_track_timescale", "1000",
                 "-bsf:v", f"setts=duration={duration - pts[-1]}", "-metadata", "comment=" + tag,
                 "-movflags", "+faststart", name], work, limit)

        # Decode and compare every presentation timestamp, including on repeated calls.
        info = json.loads(run([probe, "-v", "error", "-protocol_whitelist", "file", "-f", "mov",
                               "-show_entries", "format_tags=comment:stream=codec_name,time_base,duration_ts:frame=pts",
                               "-of", "json", name], output if existing else work, limit))
        check(len(info["streams"]) == 1 and info["streams"][0]["codec_name"] == "h264"
              and info["streams"][0]["time_base"] == "1/1000"
              and info["streams"][0]["duration_ts"] == duration
              and info["format"]["tags"]["comment"] == tag
              and [frame["pts"] for frame in info["frames"]] == pts, "视频校验失败，未覆盖现有文件")
        check(source.read_bytes() == raw, "导出期间报告发生变化")
        if not existing:
            # Atomic, same-volume publish without ever replacing another export.
            (os.rename if os.name == "nt" else os.link)(work / name, destination)

def file_hash(path):
    local_item(path)
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def export_parts(folder, output, runs, gaps, manifest, encoder, probe, source, raw, provenance):
    if output is None:
        # The manager owns this fixed child for the lifetime of the report.
        output = folder / "replay-parts"
    else:
        check(not str(output).startswith(("//", "\\\\")), "分段导出需要本地目录")
        output = output.absolute()
        check(not output.resolve().is_relative_to(folder.resolve())
              and not folder.resolve().is_relative_to(output.resolve()), "分段目录必须位于原报告之外")
    local_item(output.parent, True)
    existing = os.path.lexists(output)
    if existing:
        local_item(output, True)
    check(any(len(run) > 1 for run in runs), "缺口之间没有连续两帧")
    index = dict(Format="OK-Manager partial clips v1", ReportId=str(UUID(manifest["ReportId"])),
                 EvidenceSha256=hashlib.sha256(raw).hexdigest(), CaptureCount=manifest["CaptureCount"],
                 FrameCount=manifest["FrameCount"], MissingRanges=gaps, Stills=[], Parts=[])
    # Do not publish a prefix if a later clip fails or the input changes.
    with tempfile.TemporaryDirectory(dir=output.parent, prefix=".video-") as scratch:
        work = Path(scratch)
        target = output if existing else work / "clips"
        if not existing:
            target.mkdir()
        for frames in runs:
            samples = [{k: f[k] for k in ("Sequence", "Time", "GameSha256")} for f in frames]
            if len(frames) == 1:
                # A single sample is not a clip. Check even these original pixels.
                (work / "still.jpg").write_bytes(read_image(folder, frames[0]))
                run([encoder, "-v", "error", "-xerror", "-nostdin", "-protocol_whitelist", "file",
                     "-f", "image2", "-pattern_type", "none", "-i", "still.jpg", "-f", "null", "-"], work, 120)
                index["Stills"].append(samples[0])
                continue
            first, last = frames[0]["Sequence"], frames[-1]["Sequence"]
            name = f"part-{first:05d}-{last:05d}.mp4"
            pts, duration, span = timing(frames, None)
            tag = f"OK-Manager partial samples {first}-{last} {span} {provenance}"
            write_video(folder, target, frames, name, tag, pts, duration, encoder, probe, source, raw, verify=existing)
            index["Parts"].append(dict(File=name, VideoSha256=file_hash(target / name),
                                       DurationMs=duration, Frames=samples))
        summary = target / "parts.json"
        data = (json.dumps(index, indent=2) + "\n").encode("ascii")
        if existing:
            local_item(summary)
            check(summary.read_bytes() == data and {p.name for p in target.iterdir()} ==
                  {"parts.json", *(part["File"] for part in index["Parts"])},
                  "已有分段目录与本次校验不符，请选择新目录")
        else:
            summary.write_bytes(data)
        local_item(folder / "frames", True)
        for frame in manifest["Frames"]:
            read_image(folder, frame)
        local_item(source)
        check(source.read_bytes() == raw, "导出期间报告发生变化")
        if not existing:
            check(not os.path.lexists(output), "分段目录已存在")
            os.rename(target, output)
    print(f"不完整采样，已核验 {len(index['Parts'])} 段，另有 {len(index['Stills'])} 张孤帧。详见 parts.json")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="按原采样时间导出单次游戏回放，保留原图和领取状态")
    parser.add_argument("directory", type=Path, help="含 evidence.json 和 frames 的本地报告目录")
    parser.add_argument("--ffmpeg", type=Path, help="可信 FFmpeg 程序路径，默认从 PATH 查找")
    parser.add_argument("--report-id", type=UUID, help=argparse.SUPPRESS)
    parser.add_argument("--recover", action="store_true", help="已有视频损坏时保留原件并另存恢复副本")
    parser.add_argument("--split-at-gaps", type=Path, metavar="DIR", help="仅中间缺采时，按原序号分段到独立目录")
    parser.add_argument("--managed-parts", action="store_true", help=argparse.SUPPRESS)
    args = parser.parse_args()
    try:
        export(args.directory, args.ffmpeg, args.report_id, args.recover, args.split_at_gaps,
               managed_parts=args.managed_parts)
    except ExportError as error:
        sys.exit(f"视频未导出。{error}")
    except (ValueError, TypeError, KeyError, AttributeError, OSError, OverflowError, subprocess.SubprocessError):
        # Keep private paths, manifest data and tool output out of the console.
        sys.exit("视频未导出。请检查报告清单、原图和 FFmpeg 环境")
