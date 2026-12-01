"""Focused unit and CLI tests for tools/render_demo_gif.py."""
import contextlib
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest

from PIL import Image, ImageChops, ImageDraw

TOOLS_DIR = Path(__file__).resolve().parent
if str(TOOLS_DIR) not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR))

import render_demo_gif as rdg  # noqa: E402


def _make_solid_png(path: Path, size: tuple[int, int], color: tuple[int, int, int], accent: tuple[int, int] | None = None, accent_size: int = 40) -> None:
    img = Image.new("RGB", size, color)
    if accent is not None:
        draw = ImageDraw.Draw(img)
        draw.rectangle([accent[0], accent[1], accent[0] + accent_size, accent[1] + accent_size], fill=(240, 200, 60))
    img.save(path, format="PNG")


def _make_noisy_png(path: Path, size: tuple[int, int], seed: int) -> None:
    """Deterministic pseudo-random RGB image to exercise --max-mb size reduction."""
    w, h = size
    buf = bytearray(w * h * 3)
    state = (seed * 1103515245 + 12345) & 0xFFFFFFFF
    for i in range(0, len(buf), 3):
        state = (state * 1664525 + 1013904223) & 0xFFFFFFFF
        buf[i] = (state >> 16) & 0xFF
        buf[i + 1] = (state >> 8) & 0xFF
        buf[i + 2] = state & 0xFF
    Image.frombytes("RGB", size, bytes(buf)).save(path, format="PNG")


def _write_timeline(capture_dir: Path, frames: list[dict], clicks: list[dict] | None = None, width: int = 960, height: int = 640) -> None:
    payload = {
        "version": 1,
        "width": width,
        "height": height,
        "scale": 1.0,
        "frames": frames,
        "clicks": clicks or [],
    }
    (capture_dir / "timeline.json").write_text(json.dumps(payload), encoding="utf-8")


def _frame_entry(file: str, t_ms: int, **overrides: object) -> dict:
    entry: dict = {
        "file": file,
        "t_ms": t_ms,
        "beat": "demo",
        "keys": [],
        "label": "",
        "cursor": [200, 200],
        "cursor_visible": True,
        "recording_rect": None,
        "recording_elapsed_ms": None,
        "hold_ms": 0,
        "compress_idle": True,
    }
    entry.update(overrides)
    return entry


def _images_differ(a: Image.Image, b: Image.Image) -> bool:
    diff = ImageChops.difference(a.convert("RGB"), b.convert("RGB"))
    return diff.getbbox() is not None


class RenderDemoGifTests(unittest.TestCase):
    def test_basic_render_and_aspect_ratio_no_upscale(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cap = root / "cap"
            cap.mkdir()
            _make_solid_png(cap / "f0.png", (960, 640), (30, 34, 44), accent=(100, 100), accent_size=200)
            _make_solid_png(cap / "f1.png", (960, 640), (30, 34, 44), accent=(400, 200), accent_size=200)
            _write_timeline(
                cap,
                [
                    _frame_entry("f0.png", 0, keys=["Ctrl", "Alt", "Space"], label="Open ImageStash"),
                    _frame_entry("f1.png", 100, keys=["Ctrl", "Alt", "Space"], label="Open ImageStash"),
                ],
            )
            out = root / "nested" / "demo.gif"
            stdout = io.StringIO()
            with contextlib.redirect_stdout(stdout):
                rc = rdg.main(["--input", str(cap), "--output", str(out), "--width", "720", "--fps", "12"])
            self.assertEqual(rc, 0)
            self.assertTrue(out.is_file())
            self.assertRegex(stdout.getvalue().strip(), r"^wrote .* \(720x480, 2 frames, \d+\.\ds, \d+ KB\)$")

            with Image.open(out) as gif:
                self.assertEqual(gif.format, "GIF")
                self.assertTrue(getattr(gif, "is_animated", False))
                self.assertEqual(gif.n_frames, 2)
                self.assertEqual(gif.size, (720, 480))

            # Source width <= --width must not upscale.
            out_no_upscale = root / "no_upscale.gif"
            with contextlib.redirect_stdout(io.StringIO()):
                rc2 = rdg.main(["--input", str(cap), "--output", str(out_no_upscale), "--width", "1280"])
            self.assertEqual(rc2, 0)
            with Image.open(out_no_upscale) as gif2:
                self.assertEqual(gif2.size, (960, 640))

    def test_no_labels_and_no_cursor_differ_from_default(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cap = root / "cap"
            cap.mkdir()
            _make_solid_png(cap / "f0.png", (640, 480), (40, 44, 56))
            _make_solid_png(cap / "f1.png", (640, 480), (40, 44, 56), accent=(50, 50))
            _write_timeline(
                cap,
                [
                    _frame_entry("f0.png", 0, keys=["Ctrl", "V"], label="Paste reaction", cursor=[320, 240], cursor_visible=True),
                    _frame_entry("f1.png", 100, keys=["Ctrl", "V"], label="Paste reaction", cursor=[340, 240], cursor_visible=True),
                ],
                clicks=[{"t_ms": 20, "x": 320, "y": 240, "kind": "click"}],
                width=640,
                height=480,
            )
            default_gif = root / "default.gif"
            no_labels_gif = root / "no_labels.gif"
            no_cursor_gif = root / "no_cursor.gif"
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(rdg.main(["--input", str(cap), "--output", str(default_gif)]), 0)
                self.assertEqual(rdg.main(["--input", str(cap), "--output", str(no_labels_gif), "--no-labels"]), 0)
                self.assertEqual(rdg.main(["--input", str(cap), "--output", str(no_cursor_gif), "--no-cursor"]), 0)

            with Image.open(default_gif) as d, Image.open(no_labels_gif) as nl, Image.open(no_cursor_gif) as nc:
                self.assertTrue(_images_differ(d, nl))
                self.assertTrue(_images_differ(d, nc))

            # Also verify --no-cursor suppresses click ripples when cursor_visible is False.
            ripple_cap = root / "ripple_only"
            ripple_cap.mkdir()
            _make_solid_png(ripple_cap / "f0.png", (640, 480), (40, 44, 56))
            _write_timeline(
                ripple_cap,
                [
                    _frame_entry("f0.png", 0, cursor_visible=False),
                    _frame_entry("f0.png", 100, cursor_visible=False),
                ],
                clicks=[{"t_ms": 20, "x": 320, "y": 240, "kind": "click"}],
                width=640,
                height=480,
            )
            with_ripple = root / "with_ripple.gif"
            without_ripple = root / "without_ripple.gif"
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(rdg.main(["--input", str(ripple_cap), "--output", str(with_ripple), "--no-labels"]), 0)
                self.assertEqual(rdg.main(["--input", str(ripple_cap), "--output", str(without_ripple), "--no-labels", "--no-cursor"]), 0)
            with Image.open(with_ripple) as wr, Image.open(without_ripple) as wor:
                self.assertGreaterEqual(wr.n_frames, 2)
                wr.seek(1)
                self.assertTrue(_images_differ(wr, wor))

    def test_double_click_ripple_renders_two_rings(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            single_dir = root / "single"
            double_dir = root / "double"
            for d, kind in ((single_dir, "click"), (double_dir, "double")):
                d.mkdir()
                _make_solid_png(d / "f0.png", (640, 480), (28, 32, 40))
                _make_solid_png(d / "f1.png", (640, 480), (28, 32, 40))
                _write_timeline(
                    d,
                    [
                        _frame_entry("f0.png", 0, cursor=[320, 240], cursor_visible=True),
                        _frame_entry("f1.png", 160, cursor=[320, 240], cursor_visible=True),
                    ],
                    clicks=[{"t_ms": 0, "x": 320, "y": 240, "kind": kind}],
                    width=640,
                    height=480,
                )

            single_out = root / "single.gif"
            double_out = root / "double.gif"
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(rdg.main(["--input", str(single_dir), "--output", str(single_out)]), 0)
                self.assertEqual(rdg.main(["--input", str(double_dir), "--output", str(double_out)]), 0)

            # At t=160ms, double-click has a second staggered ring that single-click lacks.
            with Image.open(single_out) as sg, Image.open(double_out) as dg:
                sg.seek(2)
                dg.seek(2)
                self.assertTrue(_images_differ(sg, dg))

    def test_recording_frame_and_badge_render_even_with_no_labels(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cap_none = root / "none"
            cap_ready = root / "ready"
            cap_rec = root / "rec"
            for d, elapsed, rect in (
                (cap_none, None, None),
                (cap_ready, None, [100, 80, 400, 280]),
                (cap_rec, 4200, [100, 80, 400, 280]),
            ):
                d.mkdir()
                _make_solid_png(d / "f0.png", (640, 480), (35, 40, 50))
                _write_timeline(
                    d,
                    [_frame_entry("f0.png", 0, cursor_visible=False, recording_rect=rect, recording_elapsed_ms=elapsed)],
                    width=640,
                    height=480,
                )

            out_none = root / "none.gif"
            out_ready = root / "ready.gif"
            out_rec = root / "rec.gif"
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(rdg.main(["--input", str(cap_none), "--output", str(out_none), "--no-labels"]), 0)
                self.assertEqual(rdg.main(["--input", str(cap_ready), "--output", str(out_ready), "--no-labels"]), 0)
                self.assertEqual(rdg.main(["--input", str(cap_rec), "--output", str(out_rec), "--no-labels"]), 0)

            with Image.open(out_none) as i_none, Image.open(out_ready) as i_ready, Image.open(out_rec) as i_rec:
                self.assertTrue(_images_differ(i_none, i_ready))
                self.assertTrue(_images_differ(i_ready, i_rec))

    def test_idle_compression_vs_compress_idle_false_and_hold_ms(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cap = root / "cap"
            cap.mkdir()
            _make_solid_png(cap / "idle.png", (640, 480), (40, 40, 40))
            _make_solid_png(cap / "anim1.png", (640, 480), (40, 40, 40), accent=(100, 100))
            _make_solid_png(cap / "anim2.png", (640, 480), (40, 40, 40), accent=(120, 100))

            # 16 identical idle frames spanning 1600ms should collapse to 1 frame capped at 1300ms (speed=1.0).
            idle_frames = [_frame_entry("idle.png", i * 100, compress_idle=True) for i in range(16)]
            _write_timeline(cap, idle_frames, width=640, height=480)
            out_idle = root / "idle.gif"
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(rdg.main(["--input", str(cap), "--output", str(out_idle), "--fps", "10", "--speed", "1.0"]), 0)
            with Image.open(out_idle) as gif:
                self.assertEqual(gif.n_frames, 1)
                self.assertEqual(gif.info.get("duration", 0), 1300)

            # Sub-threshold pixel changes (4x4 = 16 px, <= IDLE_CHANGED_PIXEL_LIMIT=48) collapse when compress_idle=True
            # but are preserved when compress_idle=False.
            sub_paths = []
            for i in range(5):
                _make_solid_png(cap / f"sub{i}.png", (640, 480), (40, 40, 40), accent=(50 + i * 20, 50), accent_size=3)
                sub_paths.append(f"sub{i}.png")
            _write_timeline(cap, [_frame_entry(p, i * 100, compress_idle=True) for i, p in enumerate(sub_paths)], width=640, height=480)
            out_sub_collapsed = root / "sub_collapsed.gif"
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(rdg.main(["--input", str(cap), "--output", str(out_sub_collapsed), "--fps", "10"]), 0)
            with Image.open(out_sub_collapsed) as gif:
                self.assertEqual(gif.n_frames, 1)

            _write_timeline(cap, [_frame_entry(p, i * 100, compress_idle=False) for i, p in enumerate(sub_paths)], width=640, height=480)
            out_anim = root / "no_collapse.gif"
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(rdg.main(["--input", str(cap), "--output", str(out_anim), "--fps", "10"]), 0)
            with Image.open(out_anim) as gif:
                self.assertEqual(gif.n_frames, 5)

            # Explicit hold_ms > 0 is preserved and not collapsed even when adjacent frames differ by <= IDLE_CHANGED_PIXEL_LIMIT.
            hold_frames = [
                _frame_entry("idle.png", 0, hold_ms=700, compress_idle=True),
                _frame_entry("sub0.png", 100, hold_ms=0, compress_idle=True),
            ]
            _write_timeline(cap, hold_frames, width=640, height=480)
            out_hold = root / "hold.gif"
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(rdg.main(["--input", str(cap), "--output", str(out_hold), "--fps", "10"]), 0)
            with Image.open(out_hold) as gif:
                self.assertEqual(gif.n_frames, 2)
                gif.seek(0)
                self.assertEqual(gif.info.get("duration", 0), 800)

    def test_max_mb_budget_steps_down_and_warns_if_over_floor(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cap = root / "cap"
            cap.mkdir()
            for i in range(4):
                _make_noisy_png(cap / f"n{i}.png", (900, 600), seed=i + 1)
            frames = [_frame_entry(f"n{i}.png", i * 100, compress_idle=False) for i in range(4)]
            _write_timeline(cap, frames, width=900, height=600)

            out = root / "budget.gif"
            stderr = io.StringIO()
            with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(stderr):
                rc = rdg.main(["--input", str(cap), "--output", str(out), "--width", "900", "--max-mb", "0.02"])
            self.assertEqual(rc, 0)
            self.assertTrue(out.is_file())
            self.assertIn("warning:", stderr.getvalue())
            with Image.open(out) as gif:
                self.assertEqual(gif.size[0], 640)

    def test_atomic_write_preserves_existing_on_error_and_nonzero_exit(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            out = root / "existing.gif"
            out.write_bytes(b"ORIGINAL_GIF_BYTES")

            # Missing timeline.json
            empty_dir = root / "empty"
            empty_dir.mkdir()
            stderr = io.StringIO()
            with contextlib.redirect_stderr(stderr):
                rc = rdg.main(["--input", str(empty_dir), "--output", str(out)])
            self.assertNotEqual(rc, 0)
            self.assertTrue(stderr.getvalue().strip())
            self.assertEqual(out.read_bytes(), b"ORIGINAL_GIF_BYTES")
            self.assertEqual(list(root.glob("*.tmp")), [])

            # Malformed JSON / bad version / missing frame file
            bad_dir = root / "bad"
            bad_dir.mkdir()
            (bad_dir / "timeline.json").write_text("{not-json", encoding="utf-8")
            with contextlib.redirect_stderr(io.StringIO()):
                self.assertNotEqual(rdg.main(["--input", str(bad_dir), "--output", str(out)]), 0)

            (bad_dir / "timeline.json").write_text(json.dumps({"version": 2, "frames": []}), encoding="utf-8")
            with contextlib.redirect_stderr(io.StringIO()):
                self.assertNotEqual(rdg.main(["--input", str(bad_dir), "--output", str(out)]), 0)

            _write_timeline(bad_dir, [_frame_entry("missing.png", 0)])
            with contextlib.redirect_stderr(io.StringIO()):
                self.assertNotEqual(rdg.main(["--input", str(bad_dir), "--output", str(out)]), 0)
            self.assertEqual(out.read_bytes(), b"ORIGINAL_GIF_BYTES")

            # Replacement failure inside _write_atomic (destination is a directory) cleans up its temp file.
            good_dir = root / "good"
            good_dir.mkdir()
            _make_solid_png(good_dir / "ok.png", (320, 240), (20, 20, 20))
            _write_timeline(good_dir, [_frame_entry("ok.png", 0)], width=320, height=240)
            blocking_dir = root / "blocked.gif"
            blocking_dir.mkdir()
            with contextlib.redirect_stderr(io.StringIO()):
                rc_atomic = rdg.main(["--input", str(good_dir), "--output", str(blocking_dir)])
            self.assertNotEqual(rc_atomic, 0)
            self.assertTrue(blocking_dir.is_dir())
            self.assertEqual(list(root.glob("*.tmp")), [])

    def test_quantize_delays_no_cumulative_drift(self) -> None:
        delays = rdg.quantize_delays_ms([1000.0 / 12.0] * 12)
        self.assertEqual(len(delays), 12)
        self.assertTrue(all(d >= 20 and d % 10 == 0 for d in delays))
        self.assertEqual(sum(delays), 1000)

    def test_small_local_text_edits_not_collapsed_under_compress_idle(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cap = root / "cap"
            cap.mkdir()
            # Simulate typing one letter at a time on a 960x640 canvas (~10x14 px change per keystroke).
            frames = []
            for i in range(4):
                _make_solid_png(cap / f"k{i}.png", (960, 640), (35, 38, 46), accent=(200 + i * 14, 120), accent_size=12)
                frames.append(_frame_entry(f"k{i}.png", i * 100, compress_idle=True))
            _write_timeline(cap, frames, width=960, height=640)
            out = root / "typing.gif"
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(rdg.main(["--input", str(cap), "--output", str(out), "--fps", "10"]), 0)
            with Image.open(out) as gif:
                self.assertEqual(gif.n_frames, 4)

    def test_hidpi_scale_and_delta_disposal_size(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cap = root / "cap"
            cap.mkdir()
            # 150% DPI stage (1440x960) with small moving element should downscale to 840x560 and stay compact via disposal=1.
            frames = []
            for i in range(10):
                _make_solid_png(cap / f"h{i}.png", (1440, 960), (24, 30, 44), accent=(120 + i * 24, 240), accent_size=36)
                frames.append(_frame_entry(f"h{i}.png", i * 85, keys=["Ctrl", "E"], label="Edit", compress_idle=False))
            _write_timeline(cap, frames, width=1440, height=960)
            out = root / "hidpi.gif"
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(rdg.main(["--input", str(cap), "--output", str(out), "--width", "840"]), 0)
            with Image.open(out) as gif:
                self.assertEqual(gif.size, (840, 560))
                self.assertEqual(gif.n_frames, 10)
            # Delta disposal keeps 10 solid-bg moving-box frames far under 50 KB.
            self.assertLess(out.stat().st_size, 50_000)

    def test_load_timeline_rejects_traversal_and_bad_values(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cap = root / "cap"
            cap.mkdir()
            _make_solid_png(cap / "ok.png", (320, 240), (20, 20, 20))
            _make_solid_png(root / "outside.png", (320, 240), (20, 20, 20))

            # Path traversal outside input directory
            _write_timeline(cap, [_frame_entry("../outside.png", 0)], width=320, height=240)
            with self.assertRaises(ValueError):
                rdg.load_timeline(cap)

            # Non-monotonic timestamps
            _write_timeline(cap, [_frame_entry("ok.png", 200), _frame_entry("ok.png", 100)], width=320, height=240)
            with self.assertRaises(ValueError):
                rdg.load_timeline(cap)

            # Negative hold_ms
            _write_timeline(cap, [_frame_entry("ok.png", 0, hold_ms=-50)], width=320, height=240)
            with self.assertRaises(ValueError):
                rdg.load_timeline(cap)

            # Invalid click kind
            _write_timeline(cap, [_frame_entry("ok.png", 0)], clicks=[{"t_ms": 0, "x": 10, "y": 10, "kind": "triple"}], width=320, height=240)
            with self.assertRaises(ValueError):
                rdg.load_timeline(cap)

            # Boolean version (True == 1 in Python)
            (cap / "timeline.json").write_text(json.dumps({"version": True, "frames": [_frame_entry("ok.png", 0)]}), encoding="utf-8")
            with self.assertRaises(ValueError):
                rdg.load_timeline(cap)

            # Wrong falsy types and non-bool boolean fields
            for bad_overrides in (
                {"keys": ""},
                {"label": 0},
                {"cursor_visible": "false"},
                {"compress_idle": "false"},
                {"recording_rect": [10, 10, -5, 20]},
            ):
                _write_timeline(cap, [_frame_entry("ok.png", 0, **bad_overrides)], width=320, height=240)
                with self.assertRaises(ValueError):
                    rdg.load_timeline(cap)

            # Non-list falsy clicks, negative width, negative click timestamp
            (cap / "timeline.json").write_text(json.dumps({"version": 1, "width": 320, "frames": [_frame_entry("ok.png", 0)], "clicks": False}), encoding="utf-8")
            with self.assertRaises(ValueError):
                rdg.load_timeline(cap)

            _write_timeline(cap, [_frame_entry("ok.png", 0)], width=-100, height=240)
            with self.assertRaises(ValueError):
                rdg.load_timeline(cap)

            _write_timeline(cap, [_frame_entry("ok.png", 0)], clicks=[{"t_ms": -1, "x": 10, "y": 10, "kind": "click"}], width=320, height=240)
            with self.assertRaises(ValueError):
                rdg.load_timeline(cap)

            # Non-finite CLI parameters rejected
            _write_timeline(cap, [_frame_entry("ok.png", 0)], width=320, height=240)
            for kwargs in ({"fps": float("nan")}, {"max_mb": float("inf")}, {"speed": float("nan")}):
                with self.assertRaises(ValueError):
                    rdg.render_demo_gif(cap, root / "bad_param.gif", **kwargs)

    def test_speed_above_one_and_compress_idle_false_motion(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cap = root / "cap"
            cap.mkdir()
            frames = []
            for i in range(4):
                _make_solid_png(cap / f"a{i}.png", (960, 640), (30, 34, 44), accent=(200 + i * 14, 120), accent_size=12)
                frames.append(_frame_entry(f"a{i}.png", i * 100, compress_idle=False))
            _write_timeline(cap, frames, width=960, height=640)

            raw_rgb = {}
            for i in range(4):
                p = cap / f"a{i}.png"
                with Image.open(p) as im:
                    raw_rgb[p] = im.convert("RGB")
            _, parsed, clicks = rdg.load_timeline(cap)

            # speed > 1.0 must speed up compress_idle=False frames too.
            fast = rdg.sample_and_compress_frames(parsed, clicks, 10.0, raw_rgb, include_cursor=False, speed=2.0)
            self.assertTrue(all(abs(f.duration_ms - 50.0) < 1e-6 for f in fast))

            # speed < 1.0 must not force TYPING_MIN_DWELL_MS onto compress_idle=False animated frames.
            slow = rdg.sample_and_compress_frames(parsed, clicks, 10.0, raw_rgb, include_cursor=False, speed=0.75)
            expected_slow = 100.0 / (0.75 * 1.15)
            self.assertTrue(all(abs(f.duration_ms - expected_slow) < 1e-6 for f in slow))

    def test_edge_clamping_for_recording_badge_and_caption_pill(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cap = root / "cap"
            cap.mkdir()
            _make_solid_png(cap / "bg.png", (400, 300), (24, 28, 36))
            _write_timeline(
                cap,
                [
                    _frame_entry(
                        "bg.png",
                        0,
                        keys=["Ctrl", "Shift", "PrtScn"],
                        label="A very long publicity label that stretches past narrow edges",
                        recording_rect=[370, 50, 20, 80],
                        recording_elapsed_ms=12000,
                        cursor_visible=False,
                    )
                ],
                width=400,
                height=300,
            )
            out = root / "clamped.gif"
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(rdg.main(["--input", str(cap), "--output", str(out), "--width", "400"]), 0)
            with Image.open(out) as gif, Image.open(cap / "bg.png") as bg:
                self.assertEqual(gif.size, (400, 300))
                # Verify badge rendered inside the canvas rather than being clipped past the right edge.
                self.assertTrue(_images_differ(gif, bg))

    def test_speed_slows_playback_and_typing_dwell(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cap = root / "cap"
            cap.mkdir()
            frames = []
            for i in range(4):
                _make_solid_png(cap / f"t{i}.png", (960, 640), (30, 34, 44), accent=(200 + i * 14, 120), accent_size=12)
                frames.append(_frame_entry(f"t{i}.png", i * 80, compress_idle=True))
            _write_timeline(cap, frames, width=960, height=640)

            fast_out = root / "fast.gif"
            slow_out = root / "slow.gif"
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(rdg.main(["--input", str(cap), "--output", str(fast_out), "--speed", "1.0"]), 0)
                self.assertEqual(rdg.main(["--input", str(cap), "--output", str(slow_out), "--speed", "0.75"]), 0)

            def total_ms(path: Path) -> int:
                with Image.open(path) as gif:
                    total = 0
                    for i in range(gif.n_frames):
                        gif.seek(i)
                        total += gif.info.get("duration", 0)
                    return total

            self.assertGreater(total_ms(slow_out), total_ms(fast_out) * 1.4)


if __name__ == "__main__":
    unittest.main()
