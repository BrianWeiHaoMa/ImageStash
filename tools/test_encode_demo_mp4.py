"""Focused unit and Media Foundation round-trip tests for tools/encode_demo_mp4.py."""
import contextlib
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest

from PIL import Image, ImageDraw

TOOLS_DIR = Path(__file__).resolve().parent
if str(TOOLS_DIR) not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR))

import encode_demo_mp4 as em  # noqa: E402
import render_demo_gif as rdg  # noqa: E402


class EncodeDemoMp4Tests(unittest.TestCase):
    def test_compute_mp4_dimensions_even_and_no_upscale(self) -> None:
        self.assertEqual(em.compute_mp4_dimensions(960, 640, 1440), (960, 640))
        self.assertEqual(em.compute_mp4_dimensions(1440, 960, 1440), (1440, 960))
        self.assertEqual(em.compute_mp4_dimensions(960, 640, 721), (720, 480))
        self.assertEqual(em.compute_mp4_dimensions(321, 241, 400), (320, 240))
        with self.assertRaises(ValueError):
            em.compute_mp4_dimensions(1, 100, 100)
        with self.assertRaises(ValueError):
            em.compute_mp4_dimensions(320, 240, 1)

    def test_sample_cfr_indices_no_drift_and_speed_up(self) -> None:
        idx_24 = em.sample_cfr_indices([1000.0 / 24.0] * 24, 24.0)
        self.assertEqual(idx_24, list(range(24)))

        # Halved durations (--speed 2.0) must emit 12 ticks, not 24.
        idx_fast = em.sample_cfr_indices([500.0 / 24.0] * 24, 24.0)
        self.assertEqual(len(idx_fast), 12)

        idx_hold = em.sample_cfr_indices([500.0, 1000.0], 24.0)
        self.assertEqual(idx_hold.count(0), 12)
        self.assertEqual(idx_hold.count(1), 24)

    @unittest.skipUnless(sys.platform == "win32", "Windows Media Foundation only")
    def test_encode_and_decode_orientation_color_stride_and_final_frame(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            # Non-16-aligned 322x242 with horizontal AND vertical distinct quadrants to catch stride or flip bugs.
            first_src = Image.new("RGBA", (322, 242), (220, 30, 30, 255))
            draw = ImageDraw.Draw(first_src)
            draw.rectangle([0, 121, 322, 242], fill=(30, 80, 220, 255))
            draw.rectangle([0, 0, 100, 120], fill=(30, 200, 50, 255))
            draw.rectangle([220, 0, 322, 120], fill=(240, 240, 240, 255))

            last_src = Image.new("RGBA", (322, 242), (240, 220, 20, 255))
            frames_in = [first_src] * 23 + [last_src]
            out = root / "nested" / "demo.mp4"

            out_w, out_h, frames, total_ms, size_bytes = em.encode_mp4(
                frames_in, [1000.0 / 24.0] * 24, out, target_width=400, fps=24.0
            )
            self.assertEqual((out_w, out_h), (322, 242))
            self.assertEqual(frames, 24)
            self.assertEqual(total_ms, 1000)
            self.assertGreater(size_bytes, 500)
            payload = out.read_bytes()
            self.assertEqual(payload[4:8], b"ftyp")
            # Baseline profile emits no ctts composition offset box, keeping the final frame inside mvhd duration.
            self.assertNotIn(b"ctts", payload)

            w, h, decoded_count, first, last = em.probe_mp4_frames(out)
            self.assertEqual((w, h), (322, 242))
            self.assertEqual(decoded_count, 24)

            # Top-left green, top-right white, bottom blue on first frame.
            tl_r, tl_g, tl_b = first.getpixel((50, 60))
            tr_r, tr_g, tr_b = first.getpixel((270, 60))
            bot_r, bot_g, bot_b = first.getpixel((160, 200))
            self.assertGreater(tl_g, 160)
            self.assertLess(tl_r, 80)
            self.assertGreater(tr_r, 200)
            self.assertGreater(tr_g, 200)
            self.assertGreater(tr_b, 200)
            self.assertGreater(bot_b, 180)
            self.assertLess(bot_r, 80)

            # Final frame is yellow.
            end_r, end_g, end_b = last.getpixel((160, 120))
            self.assertGreater(end_r, 200)
            self.assertGreater(end_g, 180)
            self.assertLess(end_b, 80)

    @unittest.skipUnless(sys.platform == "win32", "Windows Media Foundation only")
    def test_atomic_write_and_validation(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            im = Image.new("RGBA", (160, 120), (40, 60, 80, 255))
            existing = root / "keep.mp4"
            existing.write_bytes(b"ORIGINAL_MP4_BYTES")

            with self.assertRaises(ValueError):
                em.encode_mp4([], [], existing, target_width=160, fps=24.0)
            with self.assertRaises(ValueError):
                em.encode_mp4([im], [100.0], existing, target_width=160, fps=0.0)
            with self.assertRaises(ValueError):
                em.encode_mp4([im], [100.0], existing, target_width=160, fps=0.00001)
            with self.assertRaises(ValueError):
                em.encode_mp4([im], [100.0], existing, target_width=1, fps=24.0)
            self.assertEqual(existing.read_bytes(), b"ORIGINAL_MP4_BYTES")

            blocking_dir = root / "blocked.mp4"
            blocking_dir.mkdir()
            with self.assertRaises(OSError):
                em.encode_mp4([im], [250.0], blocking_dir, target_width=160, fps=12.0)
            self.assertTrue(blocking_dir.is_dir())
            self.assertEqual(list(root.glob("*.tmp.mp4")), [])

    @unittest.skipUnless(sys.platform == "win32", "Windows Media Foundation only")
    def test_render_demo_gif_cli_writes_mp4_and_honors_speed(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cap = root / "cap"
            cap.mkdir()
            frames = []
            for idx in range(24):
                img = Image.new("RGB", (960, 640), (30, 34, 44))
                ImageDraw.Draw(img).rectangle([40 + idx * 30, 100, 140 + idx * 30, 240], fill=(240, 190, 50))
                img.save(cap / f"f{idx}.png", format="PNG")
                frames.append(
                    {
                        "file": f"f{idx}.png", "t_ms": round(idx * 1000.0 / 24.0), "beat": "paste1",
                        "keys": ["Ctrl", "Alt", "Space"], "label": "Search & paste",
                        "cursor": [200 + idx * 5, 200], "cursor_visible": True,
                        "recording_rect": None, "recording_elapsed_ms": None,
                        "hold_ms": 0, "compress_idle": False,
                    }
                )
            timeline = {"version": 1, "width": 960, "height": 640, "scale": 1.0, "frames": frames, "clicks": []}
            (cap / "timeline.json").write_text(json.dumps(timeline), encoding="utf-8")

            out_1x = root / "demo_1x.mp4"
            out_2x = root / "demo_2x.mp4"
            stdout_1x = io.StringIO()
            stdout_2x = io.StringIO()
            with contextlib.redirect_stdout(stdout_1x):
                rc1 = rdg.main(["--input", str(cap), "--output", str(out_1x), "--width", "720", "--fps", "24", "--speed", "1.0"])
            with contextlib.redirect_stdout(stdout_2x):
                rc2 = rdg.main(["--input", str(cap), "--output", str(out_2x), "--width", "720", "--fps", "24", "--speed", "2.0"])
            self.assertEqual(rc1, 0)
            self.assertEqual(rc2, 0)
            self.assertRegex(stdout_1x.getvalue().strip(), r"^wrote .* \(720x480, 24 frames, 1\.0s, \d+ KB\)$")
            self.assertRegex(stdout_2x.getvalue().strip(), r"^wrote .* \(720x480, 12 frames, 0\.5s, \d+ KB\)$")
            w1, h1, count1, _, _ = em.probe_mp4_frames(out_1x)
            w2, h2, count2, _, _ = em.probe_mp4_frames(out_2x)
            self.assertEqual((w1, h1, count1), (720, 480, 24))
            self.assertEqual((w2, h2, count2), (720, 480, 12))


if __name__ == "__main__":
    unittest.main()
