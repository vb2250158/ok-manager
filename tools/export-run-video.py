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


def timeline(manifest):
    frames = manifest["Frames"]
    check(manifest["ReplayAvailable"] is True and isinstance(frames, list) and len(frames) >= 2
          and len(frames) == manifest["FrameCount"], "可回放帧不足或帧数不符")
    first, count = frames[0]["Sequence"], manifest["CaptureCount"]
    check(type(first) is int and type(count) is int and 1 <= first <= count - len(frames) + 1,
          "采样范围无效")
    segment = len(frames) != count
    check(manifest["HasGaps"] is segment and manifest["MissingFileCount"] == 0
          and manifest["OmittedFrameCount"] == 0, "报告含丢失或精简的帧")
    times = []
    for seq, frame in enumerate(frames, first):
        check(type(frame["Sequence"]) is int and frame["Sequence"] == seq
              and frame["GameFile"] == f"{seq:05d}-game.jpg",
              "游戏帧不连续或文件名不符")
        times.append(timestamp(frame["Time"]))
    end = timestamp(manifest["EndedAt"])
    check(timestamp(manifest["StartedAt"]) <= times[0] and times[-1] <= end, "截图超出本次运行时段")
    pts = [round((t - times[0]).total_seconds() * 1000) for t in times]
    check(all(a < b for a, b in zip(pts, pts[1:])), "帧时间必须按毫秒递增")
    # A partial replay stops at the last sample, never padding an unobserved tail.
    stop = times[-1] if segment else end
    duration = max(pts[-1] + 1, round((stop - times[0]).total_seconds() * 1000))
    span = f"{times[0].isoformat()} .. {stop.isoformat()}"
    return segment, pts, duration, span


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


def export(directory, ffmpeg, expected_id=None, recover=False):
    encoder, probe = tools(ffmpeg)
    folder = directory.absolute()
    local_item(folder, True)
    source = folder / "evidence.json"
    local_item(source)
    raw = source.read_bytes()
    manifest = json.loads(raw)
    report_id = UUID(manifest["ReportId"])
    check(manifest["SchemaVersion"] == 2 and report_id.int, "需要带报告 ID 的 v2 清单")
    check(expected_id is None or report_id == expected_id, "报告编号与本轮不符")
    marker = f'<meta name="ok-manager-report-id" content="{report_id}">'.encode()
    # The manager checks the mutable report page with delete sharing. Never lock it while
    # the history store is attaching a verdict. The replay page remains immutable.
    pages = ["replay.html"] if expected_id else ["report.html", "replay.html"]
    for page in (folder / filename for filename in pages):
        if expected_id or os.path.lexists(page):
            local_item(page)
            with page.open("rb") as stream:
                check(marker in stream.read(4096), "报告与清单不属于同一运行")
    segment, pts, duration, span = timeline(manifest)
    name = "replay-segment.mp4" if segment else "replay.mp4"
    if recover and os.path.lexists(folder / name):
        name = f"{Path(name).stem}-recovered-{uuid4().hex}.mp4"
    tag = (f"OK-Manager sampled {'segment' if segment else 'replay'} {span} "
           f"ReportId={report_id} SHA256={hashlib.sha256(raw).hexdigest()}")
    destination = folder / name
    existing = os.path.lexists(destination)
    if existing:
        local_item(destination)
    local_item(folder / "frames", True)
    with tempfile.TemporaryDirectory(dir=folder, prefix=".video-") as scratch:
        work = Path(scratch)
        lines = ["ffconcat version 1.0"]
        for index, frame in enumerate(manifest["Frames"]):
            path = folder / "frames" / frame["GameFile"]
            check(16 <= local_item(path).st_size <= 32 * 1024 * 1024, "游戏帧大小异常")
            image = path.read_bytes()
            check(image.startswith(b"\xff\xd8") and image.endswith(b"\xff\xd9")
                  and hashlib.sha256(image).hexdigest() == frame["GameSha256"],
                  f"第 {frame['Sequence']} 帧与原图摘要不符")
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
                               "-of", "json", name], folder if existing else work, limit))
        check(len(info["streams"]) == 1 and info["streams"][0]["codec_name"] == "h264"
              and info["streams"][0]["time_base"] == "1/1000"
              and info["streams"][0]["duration_ts"] == duration
              and info["format"]["tags"]["comment"] == tag
              and [frame["pts"] for frame in info["frames"]] == pts, "视频校验失败，未覆盖现有文件")
        check(source.read_bytes() == raw, "导出期间报告发生变化")
        if not existing:
            # Atomic, same-volume publish without ever replacing another export.
            (os.rename if os.name == "nt" else os.link)(work / name, destination)
    print(f"{name}  {'采样片段' if segment else '采样回放'}  {span}  {len(pts)} 帧")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="按原采样时间导出单次游戏回放，保留原图和领取状态")
    parser.add_argument("directory", type=Path, help="含 evidence.json 和 frames 的本地报告目录")
    parser.add_argument("--ffmpeg", type=Path, help="可信 FFmpeg 程序路径，默认从 PATH 查找")
    parser.add_argument("--report-id", type=UUID, help=argparse.SUPPRESS)
    parser.add_argument("--recover", action="store_true", help="已有视频损坏时保留原件并另存恢复副本")
    args = parser.parse_args()
    try:
        export(args.directory, args.ffmpeg, args.report_id, args.recover)
    except ExportError as error:
        sys.exit(f"视频未导出。{error}")
    except (ValueError, TypeError, KeyError, AttributeError, OSError, OverflowError, subprocess.SubprocessError):
        # Keep private paths, manifest data and tool output out of the console.
        sys.exit("视频未导出。请检查报告清单、原图和 FFmpeg 环境")
