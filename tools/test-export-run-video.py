"""Offline CLI and real codec tests. Run with Python 3.10+ and FFmpeg/ffprobe on PATH."""

from copy import deepcopy
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from uuid import uuid4


EXPORTER = Path(__file__).with_name("export-run-video.py").absolute()
TIMES = ["2026-01-02T03:59:59.1000017+08:00", "2026-01-01T20:00:00.664Z", "2026-01-02T04:00:08.277+08:00"]


class VideoTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.images = [subprocess.check_output([
            "ffmpeg", "-v", "error", "-f", "lavfi", "-i", f"color=c={color}:s={size}",
            "-frames:v", "1", "-c:v", "mjpeg", "-f", "image2pipe", "-"])
            for color, size in [("red", "160x90"), ("green", "128x72"), ("blue", "160x90")]]

    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.parent = Path(scratch.name)
        self.run_dir = self.parent / "私有 报告"
        self.frames = self.run_dir / "frames"
        self.frames.mkdir(parents=True)
        self.source = self.run_dir / "evidence.json"
        self.video = self.run_dir / "replay.mp4"
        self.report_id = str(uuid4())
        self.html = f'<meta name="ok-manager-report-id" content="{self.report_id}">'.encode()
        (self.run_dir / "replay.html").write_bytes(self.html)
        (self.run_dir / "report.html").write_bytes(self.html)
        self.manifest = self.make_report()

    def make_report(self, start=1, count=3):
        ticks = []
        for seq, (time, data) in enumerate(zip(TIMES, self.images), start):
            file = f"{seq:05d}-game.jpg"
            (self.frames / file).write_bytes(data)
            ticks.append(dict(Sequence=seq, Time=time, GameFile=file, GameSha256=sha256(data).hexdigest()))
        return dict(SchemaVersion=2, ReportId=self.report_id, Name="private-canary", ScriptId="fixture",
                    ReplayAvailable=True, HasGaps=count != len(ticks), MissingFileCount=0, OmittedFrameCount=0,
                    StartedAt="2026-01-02T03:59:54+08:00", EndedAt="2026-01-02T04:00:10.012+08:00",
                    ProcessSucceeded=False, ClaimStatus="unverified",
                    FrameCount=len(ticks), CaptureCount=count, Frames=ticks)

    def invoke(self, manifest, success, *args):
        data = json.dumps(manifest).encode()
        self.source.write_bytes(data)
        result = subprocess.run([sys.executable, "-I", "-S", "-B", "-X", "utf8", EXPORTER, self.run_dir.name, *args],
                                cwd=self.parent, capture_output=True, encoding="utf-8", timeout=30)
        self.assertEqual(result.returncode, 0 if success else 1, result.stderr)
        self.assertNotIn("private-canary", result.stdout + result.stderr)
        self.assertNotIn(self.run_dir.name, result.stdout + result.stderr)
        self.assertEqual(self.source.read_bytes(), data)
        self.assertEqual((self.run_dir / "replay.html").read_bytes(), self.html)
        self.assertEqual((self.run_dir / "report.html").read_bytes(), self.html)
        self.assertFalse(list(self.run_dir.glob(".video-*")))
        return result.stdout

    def inspect(self, video, duration):
        data = json.loads(subprocess.check_output([
            "ffprobe", "-v", "error", "-show_entries", "frame=pts:stream=codec_type,duration_ts:format_tags",
            "-of", "json", video.name], cwd=self.run_dir))
        self.assertEqual([s["codec_type"] for s in data["streams"]], ["video"])
        self.assertEqual([f["pts"] for f in data["frames"]], [0, 1564, 9177])
        self.assertEqual(data["streams"][0]["duration_ts"], duration)
        self.assertIn(sha256(self.source.read_bytes()).hexdigest(), data["format"]["tags"]["comment"])
        self.assertNotIn(b"private-canary", video.read_bytes())

    def test_game_frames_only_and_no_replacement(self):
        # App frames are not part of the game's video stream.
        (self.frames / "00001-app.jpg").write_bytes(self.images[-1])
        self.manifest["Frames"][0].update(AppFile="00001-app.jpg", AppSha256=sha256(self.images[-1]).hexdigest())
        self.invoke(self.manifest, True)
        self.inspect(self.video, 10912)
        pixels = subprocess.check_output(["ffmpeg", "-v", "error", "-i", self.video.name, "-vf", "scale=1:1",
                                          "-fps_mode", "passthrough", "-pix_fmt", "rgb24", "-f", "rawvideo", "-"],
                                         cwd=self.run_dir)
        self.assertEqual([pixels[i:i+3].index(max(pixels[i:i+3])) for i in range(0, len(pixels), 3)], [0, 1, 2])
        previous = self.video.stat().st_mtime_ns
        self.invoke(self.manifest, True)
        self.invoke(dict(self.manifest, ScriptId="other-script"), False)
        self.assertEqual(self.video.stat().st_mtime_ns, previous)
        for frame, original in zip(self.manifest["Frames"], self.images):
            self.assertEqual((self.frames / frame["GameFile"]).read_bytes(), original)

    def test_unobserved_edges_are_labelled_and_never_padded(self):
        output = self.invoke(self.make_report(start=3, count=6), True)
        self.assertIn("replay-segment.mp4", output)
        self.assertIn("20:00:08.277", output)
        self.inspect(self.run_dir / "replay-segment.mp4", 9178)
        self.assertFalse(self.video.exists())

    def test_rejects_invalid_reports_and_cross_run_frames(self):
        for patch in (dict(Frames=[], FrameCount=0), dict(SchemaVersion=1), dict(ReplayAvailable=False),
                      dict(ReportId=str(uuid4())),
                      dict(MissingFileCount=1), dict(OmittedFrameCount=1), dict(HasGaps=True),
                      dict(EndedAt=TIMES[1])):
            with self.subTest(patch=patch):
                self.invoke(dict(self.manifest, **patch), False)
        for patch in (dict(GameFile="../private-canary.jpg"), dict(GameFile="00002-app.jpg"),
                      dict(Sequence=3), dict(Time=TIMES[0]), dict(Time="2026-01-02T04:00:00")):
            with self.subTest(patch=patch):
                altered = deepcopy(self.manifest)
                altered["Frames"][1].update(patch)
                self.invoke(altered, False)
        bad = self.frames / "00002-game.jpg"
        bad.write_bytes(self.images[0])
        self.invoke(self.manifest, False)
        bad.unlink()
        self.invoke(self.manifest, False)
        self.assertFalse(list(self.run_dir.glob("*.mp4")))

    def test_decoder_failure_never_publishes_a_partial_movie(self):
        bad = b"\xff\xd8" + bytes(100) + b"\xff\xd9"
        (self.frames / "00002-game.jpg").write_bytes(bad)
        self.manifest["Frames"][1]["GameSha256"] = sha256(bad).hexdigest()
        self.invoke(self.manifest, False)
        self.assertFalse(list(self.run_dir.glob("*.mp4")))

    def test_manager_id_and_recovery_preserve_the_original(self):
        self.invoke(self.manifest, False, "--report-id", str(uuid4()))
        self.assertFalse(self.video.exists())
        self.invoke(self.manifest, True, "--report-id", self.report_id)
        self.inspect(self.video, 10912)
        damaged = self.video.read_bytes()[:32]
        self.video.write_bytes(damaged)
        self.invoke(self.manifest, False, "--report-id", self.report_id)
        self.invoke(self.manifest, True, "--recover")
        self.assertEqual(self.video.read_bytes(), damaged)
        recovered, = self.run_dir.glob("replay-recovered-*.mp4")
        self.inspect(recovered, 10912)

    def gap_report(self, sequences=(1, 2, 3, 5, 7, 8), count=10):
        rows = []
        for i, seq in enumerate(sequences):
            file = f"{seq:05d}-game.jpg"
            image = self.images[i % 3]
            (self.frames / file).write_bytes(image)
            rows.append(dict(Sequence=seq, Time=f"2026-01-01T20:00:0{i}.{i * 79:03d}Z",
                             GameFile=file, GameSha256=sha256(image).hexdigest()))
        return dict(self.manifest, Frames=rows, FrameCount=len(rows), CaptureCount=count, HasGaps=True)

    def split(self, report, success, output=None, *args):
        data = json.dumps(report).encode()
        self.html = self.html.split(b"\n")[0] + b"\nconst evidence=" + data + b";const ticks=evidence.Frames;"
        for name in ("report.html", "replay.html"):
            (self.run_dir / name).write_bytes(self.html)
        target = output or self.parent / "独立 片段"
        result = self.invoke(report, success, "--split-at-gaps", str(target), *args)
        self.assertFalse(list(self.run_dir.glob("*.mp4")))
        self.assertFalse(list(self.parent.glob(".video-*")))
        return target, result

    def test_split_preserves_gaps_original_images_and_original_timestamps(self):
        report = self.gap_report()
        source_images = {p: p.read_bytes() for p in self.frames.iterdir()}
        self.invoke(report, False)
        target, result = self.split(report, True, None, "--report-id", self.report_id)
        self.assertIn("不完整", result)
        index = json.loads((target / "parts.json").read_bytes())
        self.assertEqual(index["EvidenceSha256"], sha256(self.source.read_bytes()).hexdigest())
        self.assertEqual(index["MissingRanges"], [[4, 4], [6, 6], [9, 10]])
        self.assertEqual([r["Sequence"] for r in index["Stills"]], [5])
        self.assertEqual([p["File"] for p in index["Parts"]], ["part-00001-00003.mp4", "part-00007-00008.mp4"])
        for part, ids in zip(index["Parts"], ([1, 2, 3], [7, 8])):
            movie = target / part["File"]
            self.assertEqual(part["VideoSha256"], sha256(movie.read_bytes()).hexdigest())
            self.assertEqual(part["Frames"], [{k: f[k] for k in ("Sequence", "Time", "GameSha256")}
                                              for f in report["Frames"] if f["Sequence"] in ids])
            decoded = json.loads(subprocess.check_output([
                "ffprobe", "-v", "error", "-show_entries", "frame=pts:stream=codec_type,duration_ts:format_tags",
                "-of", "json", movie.name], cwd=target))
            self.assertEqual([s["codec_type"] for s in decoded["streams"]], ["video"])
            self.assertEqual([f["pts"] for f in decoded["frames"]], [1079 * i for i in range(len(ids))])
            self.assertEqual(decoded["streams"][0]["duration_ts"], 1079 * (len(ids) - 1) + 1)
            self.assertIn("partial", decoded["format"]["tags"]["comment"])
            self.assertNotIn(b"private-canary", movie.read_bytes())
        before = {p: p.stat().st_mtime_ns for p in target.iterdir()}
        self.split(report, True)
        self.assertEqual(before, {p: p.stat().st_mtime_ns for p in target.iterdir()})
        self.assertEqual(source_images, {p: p.read_bytes() for p in self.frames.iterdir()})
        self.assertNotIn(b"private-canary", (target / "parts.json").read_bytes())

    def test_bound_partial_clips_follow_the_report(self):
        report = self.gap_report((3, 4, 5, 7, 8, 9, 10))
        target = self.run_dir / "replay-parts"
        bound = ("--managed-parts", "--report-id", self.report_id)
        self.invoke(report, False, *bound)  # replay page missing the embedded manifest
        self.html += b"\nconst evidence=" + json.dumps(report).encode() + b";const ticks=evidence.Frames;"
        for page in ("report.html", "replay.html"):
            (self.run_dir / page).write_bytes(self.html)
        self.invoke(report, False, "--managed-parts")
        self.invoke(report, False, "--managed-parts", "--report-id", str(uuid4()))
        self.invoke(report, False, *bound, "--recover")
        other = self.parent / "unrelated"
        self.invoke(report, False, *bound, "--split-at-gaps", str(other))
        self.assertFalse(other.exists())
        self.assertFalse(target.exists())
        self.invoke(report, True, *bound)
        index = json.loads((target / "parts.json").read_bytes())
        self.assertEqual(index["ReportId"], self.report_id)
        self.assertEqual(index["MissingRanges"], [[1, 2], [6, 6]])
        self.assertEqual([p["File"] for p in index["Parts"]], ["part-00003-00005.mp4", "part-00007-00010.mp4"])
        self.assertFalse(list(self.run_dir.glob("*.mp4")))
        self.assertFalse((self.parent / target.name).exists())

    def test_split_requires_actual_gap_and_unchanged_source(self):
        report = self.gap_report()
        self.invoke(report, False, "--split-at-gaps", str(self.parent / "detached"))
        self.assertFalse((self.parent / "detached").exists())
        for bad in (self.manifest, self.make_report(start=2, count=6), self.gap_report((1, 3, 5)),
                    dict(report, MissingFileCount=1), dict(report, OmittedFrameCount=1),
                    dict(report, HasGaps=False), dict(report, CaptureCount=7)):
            target, _ = self.split(bad, False)
            self.assertFalse(target.exists())
        for patch in [dict(Sequence=3), dict(Sequence=2), dict(Sequence=True),
                      dict(Time=report["Frames"][2]["Time"]), dict(Time=TIMES[0]),
                      dict(GameFile="00005-app.jpg"), dict(GameFile="../private-canary.jpg")]:
            bad = deepcopy(report)
            bad["Frames"][3].update(patch)
            target, _ = self.split(bad, False)
            self.assertFalse(target.exists())
        self.split(report, False, self.run_dir / "inside")
        self.split(report, False, None, "--recover")
        self.split(report, False, None, "--report-id", str(uuid4()))
        self.assertFalse((self.run_dir / "inside").exists())

    def test_split_rejects_corruption_even_after_first_decoded_part(self):
        for num, mode in [(8, "missing"), (7, "other"), (8, "damaged"), (5, "damaged")]:
            report = self.gap_report()
            f = self.frames / f"{num:05d}-game.jpg"
            if mode == "missing":
                f.unlink()
            elif mode == "other":
                f.write_bytes(self.images[-1])
            else:
                f.write_bytes(b"\xff\xd8" + bytes(64) + b"\xff\xd9")
                next(row for row in report["Frames"] if row["Sequence"] == num)["GameSha256"] = sha256(f.read_bytes()).hexdigest()
            target, _ = self.split(report, False)
            self.assertFalse(target.exists())

    def test_split_never_replaces_existing_parts_or_index(self):
        report = self.gap_report()
        target, _ = self.split(report, True)
        for name in ("parts.json", "part-00007-00008.mp4"):
            f = target / name
            original = f.read_bytes()
            f.write_bytes(original[:24])
            self.split(report, False)
            self.assertEqual(f.read_bytes(), original[:24])
            f.unlink()
            self.split(report, False)
            self.assertFalse(f.exists())
            f.write_bytes(original)

    @unittest.skipUnless(sys.platform == "win32", "Windows delete sharing")
    def test_manual_export_protects_manifest_until_the_encoder_finishes(self):
        import runpy
        from unittest.mock import patch
        export = runpy.run_path(str(EXPORTER))["export"]
        other = self.source.with_name("renamed.json")
        self.source.write_bytes(json.dumps(self.manifest).encode())
        def abort(*args):
            with self.assertRaises(PermissionError):
                self.source.rename(other)
            raise subprocess.TimeoutExpired("ffmpeg", 2)
        with patch.dict(export.__globals__, run=abort):
            with self.assertRaises(subprocess.TimeoutExpired):
                export(self.run_dir, None)
        self.source.rename(other)
        self.assertTrue(other.exists())
        self.assertFalse(self.video.exists())

    def test_split_timeout_and_source_drift_prevent_publish(self):
        import runpy
        from unittest.mock import patch
        lib = runpy.run_path(str(EXPORTER))
        export, real_run = lib["export"], lib["run"]
        target = self.parent / "not-published"
        for fault in ("timeout", "manifest", "image"):
            report = self.gap_report()
            raw = json.dumps(report).encode()
            self.source.write_bytes(raw)
            (self.run_dir / "replay.html").write_bytes(self.html + b"\nconst evidence=" + raw + b";const ticks=evidence.Frames;")
            def failing(command, work, timeout):
                if command[0].stem == "ffprobe" and command[-1] == "part-00007-00008.mp4":
                    if fault == "timeout":
                        raise subprocess.TimeoutExpired(command, timeout)
                    if fault == "manifest":
                        self.source.write_bytes(raw + b" ")
                    else:
                        (self.frames / "00001-game.jpg").write_bytes(self.images[1])
                return real_run(command, work, timeout)
            with patch.dict(export.__globals__, run=failing):
                with self.assertRaises(subprocess.TimeoutExpired if fault == "timeout" else lib["ExportError"]):
                    export(self.run_dir, None, split_at_gaps=target)
            self.assertFalse(target.exists())
            self.assertFalse(list(self.parent.glob(".video-*")))


if __name__ == "__main__":
    unittest.main()
