"""Stage 2 GIF/MP4 compositor and optimizer for ImageStash demo captures.

Reads captured PNG frames and timeline.json from an input directory, composites
recording-frame, cursor/click-ripple, and bottom shortcut-pill overlays in RGBA,
compresses idle spans, and writes an optimized animated GIF or H.264 MP4 atomically.

    python tools/render_demo_gif.py --input <capture_dir> --output <gif_or_mp4_path>
"""
import argparse
from dataclasses import dataclass
import io
import json
import math
import os
from pathlib import Path
import sys
import tempfile
from typing import Optional

from PIL import Image, ImageChops, ImageDraw, ImageFont

import encode_demo_mp4

RIPPLE_DURATION_MS = 420.0
IDLE_MAX_PAUSE_MS = 1300.0
IDLE_CHANNEL_DIFF = 8
IDLE_CHANGED_PIXEL_LIMIT = 48
TYPING_CHANGED_PIXEL_MAX = 4500
TYPING_MIN_DWELL_MS = 180.0
CURSOR_MOVE_THRESHOLD_PX = 2.0
MIN_DELAY_MS = 20
FLOOR_WIDTH = 640
FLOOR_COLORS = 128

ACCENT_BLUE = (47, 107, 255)      # #2F6BFF
REC_RED = (229, 72, 77)           # #E5484D
PILL_BG = (20, 24, 34, 224)
PILL_BORDER = (255, 255, 255, 44)
KEYCAP_BG = (45, 53, 72, 240)
KEYCAP_BORDER = (255, 255, 255, 70)
TEXT_PRIMARY = (244, 246, 250, 255)
TEXT_MUTED = (195, 205, 224, 220)

FONT_REGULAR_PATH = Path(r"C:\Windows\Fonts\segoeui.ttf")
FONT_BOLD_PATH = Path(r"C:\Windows\Fonts\segoeuib.ttf")


@dataclass(frozen=True)
class ClickEvent:
    t_ms: float
    x: float
    y: float
    kind: str


@dataclass(frozen=True)
class SourceFrame:
    path: Path
    t_ms: float
    keys: tuple[str, ...]
    label: str
    cursor: Optional[tuple[float, float]]
    cursor_visible: bool
    recording_rect: Optional[tuple[float, float, float, float]]
    recording_elapsed_ms: Optional[int]
    hold_ms: float
    compress_idle: bool


@dataclass
class SampledFrame:
    source: SourceFrame
    sample_t_ms: float
    duration_ms: float


class FontPair:
    """Loaded regular and bold fonts with graceful fallback."""

    def __init__(self, size: int) -> None:
        self.regular = _load_font(FONT_REGULAR_PATH, size)
        self.bold = _load_font(FONT_BOLD_PATH, size)
        self.small_bold = _load_font(FONT_BOLD_PATH, max(10, round(size * 0.85)))


def _load_font(path: Path, size: int) -> ImageFont.ImageFont:
    try:
        if path.is_file():
            return ImageFont.truetype(str(path), size=size)
    except OSError:
        pass
    return ImageFont.load_default()


def _num(value: object, name: str) -> float:
    if isinstance(value, bool) or not isinstance(value, (int, float)) or not math.isfinite(value):
        raise ValueError(f"{name} must be a finite number")
    return float(value)


def _parse_tuple(raw: object, length: int, name: str) -> Optional[tuple[float, ...]]:
    if raw is None:
        return None
    if not isinstance(raw, list) or len(raw) != length:
        raise ValueError(f"{name} must be null or a {length}-element list")
    return tuple(_num(v, f"{name}[{i}]") for i, v in enumerate(raw))


def _bool_field(entry: dict, key: str, default: bool, name: str) -> bool:
    raw = entry.get(key)
    if raw is None:
        return default
    if not isinstance(raw, bool):
        raise ValueError(f"{name} must be a boolean")
    return raw


def _parse_frame(entry: object, idx: int, input_dir: Path, base_resolved: Path, prev_t: float) -> SourceFrame:
    if not isinstance(entry, dict):
        raise ValueError(f"frames[{idx}] must be an object")
    rel_file = entry.get("file")
    if not isinstance(rel_file, str) or not rel_file.strip():
        raise ValueError(f"frames[{idx}].file must be a non-empty string")
    frame_path = (input_dir / rel_file).resolve()
    try:
        frame_path.relative_to(base_resolved)
    except ValueError as exc:
        raise ValueError(f"frames[{idx}].file escapes input directory: {rel_file}") from exc
    if not frame_path.is_file():
        raise ValueError(f"frames[{idx}].file not found: {frame_path}")
    t_ms = _num(entry.get("t_ms"), f"frames[{idx}].t_ms")
    if t_ms < 0 or t_ms < prev_t:
        raise ValueError(f"frames[{idx}].t_ms must be >= 0 and non-decreasing")
    raw_keys = entry.get("keys")
    if raw_keys is None:
        raw_keys = []
    if not isinstance(raw_keys, list) or not all(isinstance(k, str) for k in raw_keys):
        raise ValueError(f"frames[{idx}].keys must be a list of strings")
    label = entry.get("label")
    if label is None:
        label = ""
    if not isinstance(label, str):
        raise ValueError(f"frames[{idx}].label must be a string")
    elapsed_raw = entry.get("recording_elapsed_ms")
    elapsed_ms = None if elapsed_raw is None else int(_num(elapsed_raw, f"frames[{idx}].recording_elapsed_ms"))
    hold_ms = _num(entry.get("hold_ms", 0), f"frames[{idx}].hold_ms")
    if hold_ms < 0:
        raise ValueError(f"frames[{idx}].hold_ms must be >= 0")
    rec_rect = _parse_tuple(entry.get("recording_rect"), 4, f"frames[{idx}].recording_rect")
    if rec_rect is not None and (rec_rect[2] < 0 or rec_rect[3] < 0):
        raise ValueError(f"frames[{idx}].recording_rect width and height must be >= 0")
    return SourceFrame(
        path=frame_path, t_ms=t_ms, keys=tuple(raw_keys), label=label,
        cursor=_parse_tuple(entry.get("cursor"), 2, f"frames[{idx}].cursor"),  # type: ignore[arg-type]
        cursor_visible=_bool_field(entry, "cursor_visible", False, f"frames[{idx}].cursor_visible"),
        recording_rect=rec_rect,  # type: ignore[arg-type]
        recording_elapsed_ms=elapsed_ms, hold_ms=hold_ms,
        compress_idle=_bool_field(entry, "compress_idle", True, f"frames[{idx}].compress_idle"),
    )


def load_timeline(input_dir: Path) -> tuple[float, list[SourceFrame], list[ClickEvent]]:
    """Validate and parse timeline.json and referenced frame paths."""
    if not input_dir.is_dir():
        raise ValueError(f"input directory does not exist: {input_dir}")
    timeline_path = input_dir / "timeline.json"
    if not timeline_path.is_file():
        raise ValueError(f"missing timeline.json in {input_dir}")
    try:
        data = json.loads(timeline_path.read_text(encoding="utf-8"))
    except (OSError, UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise ValueError(f"invalid timeline.json: {exc}") from exc

    version = data.get("version") if isinstance(data, dict) else None
    if not isinstance(data, dict) or isinstance(version, bool) or version != 1:
        raise ValueError("timeline.json must be a JSON object with version == 1")
    raw_frames = data.get("frames")
    if not isinstance(raw_frames, list) or not raw_frames:
        raise ValueError("timeline.json 'frames' must be a non-empty list")

    base_resolved = input_dir.resolve()
    frames: list[SourceFrame] = []
    prev_t = -1.0
    for idx, entry in enumerate(raw_frames):
        frame = _parse_frame(entry, idx, input_dir, base_resolved, prev_t)
        prev_t = frame.t_ms
        frames.append(frame)

    raw_clicks = data.get("clicks")
    if raw_clicks is None:
        raw_clicks = []
    if not isinstance(raw_clicks, list):
        raise ValueError("timeline.json 'clicks' must be a list")
    clicks = []
    for idx, entry in enumerate(raw_clicks):
        if not isinstance(entry, dict):
            raise ValueError(f"clicks[{idx}] must be an object")
        kind = entry.get("kind", "click")
        if kind not in ("click", "double"):
            raise ValueError(f"clicks[{idx}].kind must be 'click' or 'double'")
        click_t = _num(entry.get("t_ms"), f"clicks[{idx}].t_ms")
        if click_t < 0:
            raise ValueError(f"clicks[{idx}].t_ms must be >= 0")
        clicks.append(ClickEvent(click_t, _num(entry.get("x"), f"clicks[{idx}].x"), _num(entry.get("y"), f"clicks[{idx}].y"), kind))
    meta_w = _num(data.get("width", 0), "width") if data.get("width") is not None else 0.0
    if meta_w < 0:
        raise ValueError("width must be >= 0")
    return meta_w, frames, clicks


def recording_badge_text(frame: SourceFrame) -> Optional[str]:
    if frame.recording_rect is None:
        return None
    if frame.recording_elapsed_ms is None:
        return "READY"
    total_s = max(0, frame.recording_elapsed_ms) // 1000
    return f"REC {total_s // 60}:{total_s % 60:02d}"


def _has_active_ripple(t_ms: float, clicks: list[ClickEvent]) -> bool:
    return any(0.0 <= (t_ms - c.t_ms) <= RIPPLE_DURATION_MS for c in clicks)


def _changed_pixels(img_a: Image.Image, img_b: Image.Image) -> int:
    """Count pixels whose R/G/B difference exceeds IDLE_CHANNEL_DIFF (preserves small text/tag edits)."""
    if img_a.size != img_b.size:
        return img_a.size[0] * img_a.size[1]
    diff = ImageChops.difference(img_a, img_b)
    r, g, b = diff.split()
    max_ch = ImageChops.lighter(ImageChops.lighter(r, g), b)
    hist = max_ch.histogram()
    return sum(hist[IDLE_CHANNEL_DIFF + 1:])


def _cursor_moved(a: SourceFrame, b: SourceFrame) -> bool:
    if a.cursor_visible != b.cursor_visible:
        return True
    if not a.cursor_visible or a.cursor is None or b.cursor is None:
        return (a.cursor is None) != (b.cursor is None) and a.cursor_visible
    return math.hypot(a.cursor[0] - b.cursor[0], a.cursor[1] - b.cursor[1]) > CURSOR_MOVE_THRESHOLD_PX


def sample_and_compress_frames(
    frames: list[SourceFrame],
    clicks: list[ClickEvent],
    fps: float,
    raw_images: dict[Path, Image.Image],
    include_cursor: bool,
    speed: float = 1.0,
) -> list[SampledFrame]:
    """Resample timeline to target fps, animate active ripples, collapse idle spans, and apply speed pacing."""
    step_ms = 1000.0 / fps
    kept_indices: list[int] = [0]
    last_kept_t = frames[0].t_ms
    for i in range(1, len(frames)):
        curr, prev = frames[i], frames[kept_indices[-1]]
        state_changed = (
            curr.keys != prev.keys or curr.label != prev.label
            or curr.recording_rect != prev.recording_rect
            or recording_badge_text(curr) != recording_badge_text(prev)
            or curr.hold_ms > 0 or not curr.compress_idle
        )
        click_started = any(prev.t_ms < c.t_ms <= curr.t_ms for c in clicks)
        if state_changed or click_started or (curr.t_ms - last_kept_t) >= step_ms * 0.85:
            kept_indices.append(i)
            last_kept_t = curr.t_ms

    sampled: list[SampledFrame] = []
    for pos, idx in enumerate(kept_indices):
        src = frames[idx]
        span_ms = max(0.0, frames[kept_indices[pos + 1]].t_ms - src.t_ms) if pos + 1 < len(kept_indices) else step_ms
        overlaps_ripple = any(src.t_ms + span_ms >= c.t_ms and src.t_ms <= c.t_ms + RIPPLE_DURATION_MS for c in clicks)
        if include_cursor and span_ms > step_ms * 1.15 and overlaps_ripple:
            elapsed = 0.0
            while elapsed < span_ms - 1e-6:
                dt = min(step_ms, span_ms - elapsed)
                sampled.append(SampledFrame(source=src, sample_t_ms=src.t_ms + elapsed, duration_ms=dt))
                elapsed += dt
            if src.hold_ms > 0:
                sampled[-1].duration_ms += src.hold_ms
        else:
            sampled.append(SampledFrame(source=src, sample_t_ms=src.t_ms, duration_ms=span_ms + src.hold_ms))

    compressed: list[SampledFrame] = []
    for item in sampled:
        if not compressed:
            compressed.append(item)
            continue
        prev_item = compressed[-1]
        a, b = prev_item.source, item.source
        changed = _changed_pixels(raw_images[a.path], raw_images[b.path])
        can_collapse = (
            a.compress_idle and b.compress_idle and a.hold_ms == 0 and b.hold_ms == 0
            and a.keys == b.keys and a.label == b.label
            and a.recording_rect == b.recording_rect and recording_badge_text(a) == recording_badge_text(b)
            and not (include_cursor and (_has_active_ripple(prev_item.sample_t_ms, clicks) or _has_active_ripple(item.sample_t_ms, clicks)))
            and not (include_cursor and _cursor_moved(a, b))
            and changed <= IDLE_CHANGED_PIXEL_LIMIT
        )
        if can_collapse:
            prev_item.duration_ms = min(prev_item.duration_ms + item.duration_ms, IDLE_MAX_PAUSE_MS)
        else:
            # Give small local UI/text changes (typing keystrokes, tag chips) readable dwell when slowed down.
            if speed < 1.0 and b.compress_idle and IDLE_CHANGED_PIXEL_LIMIT < changed <= TYPING_CHANGED_PIXEL_MAX and not _cursor_moved(a, b):
                item.duration_ms = max(item.duration_ms, TYPING_MIN_DWELL_MS)
            compressed.append(item)

    if speed != 1.0:
        for item in compressed:
            # Keep live animated clips slightly snappier when slowed down so recorded GIF motion still looks fluid.
            effective = min(1.0, speed * 1.15) if (speed < 1.0 and not item.source.compress_idle and item.source.hold_ms == 0) else speed
            item.duration_ms = item.duration_ms / effective
    return compressed


def quantize_delays_ms(durations_ms: list[float]) -> list[int]:
    """Quantize frame durations to 10 ms centiseconds (>= 20 ms) without cumulative drift."""
    ideal_cum, actual_cum = 0.0, 0
    delays: list[int] = []
    for dur in durations_ms:
        ideal_cum += max(float(MIN_DELAY_MS), dur)
        delay = max(MIN_DELAY_MS, int(round((ideal_cum - actual_cum) / 10.0) * 10))
        actual_cum += delay
        delays.append(delay)
    return delays


def _draw_recording_overlay(overlay: Image.Image, frame: SourceFrame, coord_scale: float, ui_scale: float, fonts: FontPair) -> None:
    if frame.recording_rect is None:
        return
    draw = ImageDraw.Draw(overlay, "RGBA")
    left, top, w, h = (v * coord_scale for v in frame.recording_rect)
    border_w = max(2, round(3 * ui_scale))
    draw.rectangle([left, top, left + max(1.0, w), top + max(1.0, h)], outline=REC_RED + (245,), width=border_w)

    badge_text = recording_badge_text(frame) or "READY"
    is_rec = frame.recording_elapsed_ms is not None
    pad_x, pad_y = max(6, round(8 * ui_scale)), max(3, round(4 * ui_scale))
    dot_r = max(3, round(4 * ui_scale)) if is_rec else 0
    dot_gap = max(5, round(6 * ui_scale)) if is_rec else 0
    bbox = draw.textbbox((0, 0), badge_text, font=fonts.small_bold)
    text_w, text_h = bbox[2] - bbox[0], bbox[3] - bbox[1]
    badge_w = pad_x * 2 + (dot_r * 2 + dot_gap if is_rec else 0) + text_w
    badge_h = pad_y * 2 + text_h
    bx = max(4.0, min(left, overlay.size[0] - badge_w - 4.0))
    by = top - badge_h - 4 if top >= badge_h + 6 else top + border_w + 4
    draw.rounded_rectangle([bx, by, bx + badge_w, by + badge_h], radius=max(4, round(6 * ui_scale)), fill=(20, 24, 34, 232), outline=REC_RED + (220,), width=1)
    cur_x = bx + pad_x
    if is_rec:
        cy = by + badge_h / 2.0
        draw.ellipse([cur_x, cy - dot_r, cur_x + dot_r * 2, cy + dot_r], fill=REC_RED + (255,))
        cur_x += dot_r * 2 + dot_gap
    draw.text((cur_x - bbox[0], by + (badge_h - text_h) / 2.0 - bbox[1]), badge_text, font=fonts.small_bold, fill=TEXT_PRIMARY)


def _draw_cursor_and_ripples(overlay: Image.Image, frame: SourceFrame, sample_t_ms: float, clicks: list[ClickEvent], coord_scale: float, ui_scale: float) -> None:
    draw = ImageDraw.Draw(overlay, "RGBA")
    for click in clicks:
        age = sample_t_ms - click.t_ms
        if not (0.0 <= age <= RIPPLE_DURATION_MS):
            continue
        cx, cy = click.x * coord_scale, click.y * coord_scale
        rings = [(0.0, 340.0), (90.0, 330.0)] if click.kind == "double" else [(0.0, RIPPLE_DURATION_MS)]
        for start_offset, dur in rings:
            local_age = age - start_offset
            if 0.0 <= local_age <= dur:
                progress = min(1.0, local_age / dur)
                radius = (6.0 + 28.0 * (1.0 - (1.0 - progress) ** 2)) * ui_scale
                alpha = max(0, min(255, round(215 * (1.0 - progress))))
                draw.ellipse([cx - radius, cy - radius, cx + radius, cy + radius], fill=ACCENT_BLUE + (alpha // 6,), outline=ACCENT_BLUE + (alpha,), width=max(2, round(2.5 * ui_scale)))

    if frame.cursor_visible and frame.cursor is not None:
        x, y = frame.cursor[0] * coord_scale, frame.cursor[1] * coord_scale
        s = max(0.75, ui_scale)
        arrow = [(0, 0), (0, 17 * s), (4.2 * s, 13.2 * s), (7.4 * s, 20 * s), (9.8 * s, 18.8 * s), (6.6 * s, 12.1 * s), (12.2 * s, 11.8 * s)]
        draw.polygon([(x + px + 1.5 * s, y + py + 2.0 * s) for px, py in arrow], fill=(0, 0, 0, 95))
        draw.polygon([(x + px, y + py) for px, py in arrow], fill=(255, 255, 255, 255), outline=(20, 24, 34, 255))


def _draw_caption_pill(overlay: Image.Image, frame: SourceFrame, ui_scale: float, fonts: FontPair) -> None:
    if not frame.keys and not frame.label:
        return
    draw = ImageDraw.Draw(overlay, "RGBA")
    img_w, img_h = overlay.size
    pad_x, pad_y = max(12, round(16 * ui_scale)), max(7, round(9 * ui_scale))
    kpad_x, kpad_y = max(7, round(9 * ui_scale)), max(3, round(4 * ui_scale))
    plus_gap, sec_gap = max(4, round(5 * ui_scale)), max(10, round(12 * ui_scale))

    plus_bbox = draw.textbbox((0, 0), "+", font=fonts.regular)
    plus_w = plus_bbox[2] - plus_bbox[0]
    key_boxes, keys_w, max_h = [], 0, 0
    for idx, key in enumerate(frame.keys):
        kb = draw.textbbox((0, 0), key, font=fonts.bold)
        kw, kh = (kb[2] - kb[0]) + kpad_x * 2, (kb[3] - kb[1]) + kpad_y * 2
        key_boxes.append((key, kw, kh, kb))
        keys_w += kw + (plus_w + plus_gap * 2 if idx > 0 else 0)
        max_h = max(max_h, kh)

    lbox = draw.textbbox((0, 0), frame.label, font=fonts.regular) if frame.label else (0, 0, 0, 0)
    lw, lh = lbox[2] - lbox[0], lbox[3] - lbox[1]
    if frame.label:
        max_h = max(max_h, lh + kpad_y)

    pill_w = keys_w + (sec_gap if frame.keys and frame.label else 0) + lw + pad_x * 2
    pill_h = max_h + pad_y * 2
    px = max(4.0, min((img_w - pill_w) / 2.0, img_w - pill_w - 4.0))
    py = img_h - pill_h - max(14, round(20 * ui_scale))
    radius = round(pill_h / 2.0)

    draw.rounded_rectangle([px + 1, py + 3, px + pill_w + 1, py + pill_h + 3], radius=radius, fill=(0, 0, 0, 90))
    draw.rounded_rectangle([px, py, px + pill_w, py + pill_h], radius=radius, fill=PILL_BG, outline=PILL_BORDER, width=1)

    cur_x, cy = px + pad_x, py + pill_h / 2.0
    for idx, (key, kw, kh, kb) in enumerate(key_boxes):
        if idx > 0:
            cur_x += plus_gap
            draw.text((cur_x - plus_bbox[0], cy - (plus_bbox[3] - plus_bbox[1]) / 2.0 - plus_bbox[1]), "+", font=fonts.regular, fill=TEXT_MUTED)
            cur_x += plus_w + plus_gap
        ky = cy - kh / 2.0
        draw.rounded_rectangle([cur_x, ky, cur_x + kw, ky + kh], radius=max(4, round(6 * ui_scale)), fill=KEYCAP_BG, outline=KEYCAP_BORDER, width=1)
        draw.text((cur_x + kpad_x - kb[0], cy - (kb[3] - kb[1]) / 2.0 - kb[1]), key, font=fonts.bold, fill=TEXT_PRIMARY)
        cur_x += kw
    if frame.label:
        cur_x += sec_gap if frame.keys else 0
        draw.text((cur_x - lbox[0], cy - lh / 2.0 - lbox[1]), frame.label, font=fonts.regular, fill=TEXT_PRIMARY)


def composite_frame(base_rgba: Image.Image, sampled: SampledFrame, clicks: list[ClickEvent], meta_width: float, include_labels: bool, include_cursor: bool, fonts: FontPair) -> Image.Image:
    """Composite overlays onto a copy of base_rgba in RGBA space."""
    canvas = base_rgba.copy()
    src_w, _ = canvas.size
    coord_scale = (src_w / meta_width) if meta_width > 0 else 1.0
    ui_scale = max(0.65, src_w / 960.0)

    overlay = Image.new("RGBA", canvas.size, (0, 0, 0, 0))
    _draw_recording_overlay(overlay, sampled.source, coord_scale, ui_scale, fonts)
    if include_cursor:
        _draw_cursor_and_ripples(overlay, sampled.source, sampled.sample_t_ms, clicks, coord_scale, ui_scale)
    if include_labels:
        _draw_caption_pill(overlay, sampled.source, ui_scale, fonts)
    return Image.alpha_composite(canvas, overlay)


def _encode_gif_bytes(composited_rgba: list[Image.Image], delays_ms: list[int], target_width: int, colors: int) -> tuple[bytes, int, int]:
    src_w, src_h = composited_rgba[0].size
    out_w = min(src_w, target_width)
    out_h = max(1, round(src_h * out_w / src_w)) if out_w != src_w else src_h

    palettized = [
        (f.resize((out_w, out_h), Image.Resampling.LANCZOS) if out_w != src_w else f)
        .convert("RGB")
        .quantize(colors=colors, method=Image.Quantize.MEDIANCUT, dither=Image.Dither.NONE)
        for f in composited_rgba
    ]
    buf = io.BytesIO()
    palettized[0].save(buf, format="GIF", save_all=True, append_images=palettized[1:], duration=delays_ms, loop=0, optimize=True, disposal=1)
    return buf.getvalue(), out_w, out_h


def _write_atomic(output_path: Path, payload: bytes) -> None:
    output_path.parent.mkdir(parents=True, exist_ok=True)
    tmp_path: Optional[Path] = None
    try:
        with tempfile.NamedTemporaryFile(dir=output_path.parent, prefix=f".{output_path.stem}_", suffix=".tmp", delete=False) as tmp:
            tmp_path = Path(tmp.name)
            tmp.write(payload)
            tmp.flush()
            os.fsync(tmp.fileno())
        os.replace(tmp_path, output_path)
    except BaseException:
        if tmp_path is not None and tmp_path.exists():
            try:
                tmp_path.unlink()
            except OSError:
                pass
        raise


def render_demo_gif(input_dir: Path, output_path: Path, width: int = 840, fps: float = 12.0, no_labels: bool = False, no_cursor: bool = False, max_mb: float = 7.5, speed: float = 1.0) -> tuple[int, int, int, int, int]:
    """Render timeline.json + PNG frames into an optimized animated GIF."""
    if (
        isinstance(width, bool) or width <= 0
        or isinstance(fps, bool) or not math.isfinite(fps) or fps <= 0
        or isinstance(max_mb, bool) or not math.isfinite(max_mb) or max_mb <= 0
        or isinstance(speed, bool) or not math.isfinite(speed) or speed <= 0
    ):
        raise ValueError("--width, --fps, --max-mb, and --speed must be finite positive numbers")
    meta_w, frames, clicks = load_timeline(input_dir)

    raw_rgb, raw_rgba = {}, {}
    for frame in frames:
        if frame.path not in raw_rgba:
            with Image.open(frame.path) as im:
                rgba = im.convert("RGBA")
                raw_rgba[frame.path] = rgba
                raw_rgb[frame.path] = rgba.convert("RGB")

    sampled = sample_and_compress_frames(frames, clicks, fps, raw_rgb, include_cursor=not no_cursor, speed=speed)
    del raw_rgb

    src_w, _ = raw_rgba[frames[0].path].size
    fonts = FontPair(max(12, round(15 * max(0.65, src_w / 960.0))))
    composited = [composite_frame(raw_rgba[s.source.path], s, clicks, meta_w, not no_labels, not no_cursor, fonts) for s in sampled]
    del raw_rgba

    if output_path.suffix.lower() == ".mp4":
        return encode_demo_mp4.encode_mp4(composited, [s.duration_ms for s in sampled], output_path, width, fps)

    delays_ms = quantize_delays_ms([s.duration_ms for s in sampled])

    initial_w = min(src_w, width)
    floor_w = min(initial_w, FLOOR_WIDTH)
    candidates = [(initial_w, 256), (initial_w, 192), (initial_w, FLOOR_COLORS)]
    if initial_w > floor_w:
        mid_w = max(floor_w, round(initial_w * 0.88))
        if mid_w < initial_w:
            candidates.extend([(mid_w, 192), (mid_w, FLOOR_COLORS)])
        candidates.extend([(floor_w, 192), (floor_w, FLOOR_COLORS)])

    max_bytes = int(max_mb * 1024 * 1024)
    best_payload, best_w, best_h, best_colors = b"", initial_w, composited[0].size[1], 256
    seen: set[tuple[int, int]] = set()
    for cand_w, cand_colors in candidates:
        if (cand_w, cand_colors) in seen:
            continue
        seen.add((cand_w, cand_colors))
        payload, out_w, out_h = _encode_gif_bytes(composited, delays_ms, cand_w, cand_colors)
        if not best_payload or len(payload) < len(best_payload):
            best_payload, best_w, best_h, best_colors = payload, out_w, out_h, cand_colors
        if len(payload) <= max_bytes:
            best_payload, best_w, best_h, best_colors = payload, out_w, out_h, cand_colors
            break

    if len(best_payload) > max_bytes:
        print(f"warning: encoded GIF is {len(best_payload) / (1024 * 1024):.2f} MB, above --max-mb {max_mb:.2f} MB at floor ({best_w}px, {best_colors} colors)", file=sys.stderr)

    _write_atomic(output_path, best_payload)
    return best_w, best_h, len(sampled), sum(delays_ms), len(best_payload)


def main(argv: Optional[list[str]] = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--input", required=True, type=Path, help="capture directory with timeline.json and PNGs")
    parser.add_argument("--output", required=True, type=Path, help="destination .gif or .mp4 path")
    parser.add_argument("--width", type=int, default=840, help="max output width in pixels (default: 840)")
    parser.add_argument("--fps", type=float, default=12.0, help="target playback fps (default: 12)")
    parser.add_argument("--no-labels", action="store_true", help="omit bottom shortcut/caption pill")
    parser.add_argument("--no-cursor", action="store_true", help="omit cursor and click-ripple overlays")
    parser.add_argument("--max-mb", type=float, default=7.5, help="soft size ceiling in MB (default: 7.5)")
    parser.add_argument("--speed", type=float, default=1.0, help="playback speed multiplier, <1 slows down (default: 1.0)")
    args = parser.parse_args(argv)

    try:
        out_w, out_h, count, total_ms, size_bytes = render_demo_gif(
            input_dir=args.input, output_path=args.output, width=args.width, fps=args.fps,
            no_labels=args.no_labels, no_cursor=args.no_cursor, max_mb=args.max_mb, speed=args.speed,
        )
    except Exception as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 1

    print(f"wrote {args.output} ({out_w}x{out_h}, {count} frames, {total_ms / 1000.0:.1f}s, {round(size_bytes / 1024)} KB)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
