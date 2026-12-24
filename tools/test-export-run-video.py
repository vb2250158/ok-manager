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


if __name__ == "__main__":
    unittest.main()
