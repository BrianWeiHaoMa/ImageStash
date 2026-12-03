"""Windows Media Foundation H.264/MP4 encoder for ImageStash demo captures.

Encodes RGBA Pillow frames with variable durations into a standard progressive
H.264/MP4 file at a constant frame rate using Windows' built-in Media Foundation
(mfplat.dll + mfreadwrite.dll) with zero external dependencies.
"""
from __future__ import annotations

import ctypes
from ctypes import wintypes
import itertools
import math
import os
from pathlib import Path
import sys
import tempfile
import time
from typing import Optional
import uuid

from PIL import Image

MF_VERSION = 0x00020070  # Windows 7+ / Windows 10 / Windows 11
MFSTARTUP_LITE = 0x00000001
COINIT_MULTITHREADED = 0x0
RPC_E_CHANGED_MODE = 0x80010106

MF_VIDEO_INTERLACE_PROGRESSIVE = 2
# Baseline profile disables B-frames so no ctts composition offset shifts the final frame past mvhd duration.
H264_PROFILE_BASELINE = 66
MF_SOURCE_READER_FIRST_VIDEO_STREAM = 0xFFFFFFFC
MF_SOURCE_READERF_ENDOFSTREAM = 0x00000002
MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED = 0x00000020
WINERROR_SHARING_VIOLATION = 32


class _GUID(ctypes.Structure):
    _fields_ = [
        ("Data1", wintypes.DWORD),
        ("Data2", wintypes.WORD),
        ("Data3", wintypes.WORD),
        ("Data4", ctypes.c_ubyte * 8),
    ]


def _guid(text: str) -> _GUID:
    u = uuid.UUID(text)
    d4 = (ctypes.c_ubyte * 8)(*u.bytes[8:])
    return _GUID(u.time_low, u.time_mid, u.time_hi_version, d4)


MF_MT_MAJOR_TYPE = _guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f")
MF_MT_SUBTYPE = _guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5")
MF_MT_AVG_BITRATE = _guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e")
MF_MT_INTERLACE_MODE = _guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd")
MF_MT_FRAME_SIZE = _guid("1652c33d-d6b2-4012-b834-72030849a37d")
MF_MT_FRAME_RATE = _guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0")
MF_MT_PIXEL_ASPECT_RATIO = _guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6")
MF_MT_DEFAULT_STRIDE = _guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6")
MF_MT_MPEG2_PROFILE = _guid("ad76a80b-2d5c-4e0b-b375-64e520137036")
MF_SINK_WRITER_DISABLE_THROTTLING = _guid("08b845d8-2b74-4afe-9d53-be16d2d5ae4f")
MF_TRANSCODE_CONTAINERTYPE = _guid("150ff23f-4abc-478b-ac4f-e1916fba1cca")
MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING = _guid("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d")

MF_MEDIA_TYPE_VIDEO = _guid("73646976-0000-0010-8000-00aa00389b71")
MF_VIDEO_FORMAT_H264 = _guid("34363248-0000-0010-8000-00aa00389b71")
MF_VIDEO_FORMAT_RGB32 = _guid("00000016-0000-0010-8000-00aa00389b71")
MF_TRANSCODE_CONTAINER_MPEG4 = _guid("dc6cd05d-b9d0-40ef-bd35-fa622c1ab28a")


def _pack_u32_pair(high: int, low: int) -> int:
    return ((high & 0xFFFFFFFF) << 32) | (low & 0xFFFFFFFF)


def _unpack_u32_pair(value: int) -> tuple[int, int]:
    return (value >> 32) & 0xFFFFFFFF, value & 0xFFFFFFFF


def _check_hr(hr: int, action: str) -> None:
    if hr < 0:
        raise OSError(f"Media Foundation {action} failed (HRESULT 0x{hr & 0xFFFFFFFF:08X})")


def _vtable_fn(ptr: ctypes.c_void_p, index: int, restype: object, *argtypes: object) -> object:
    vtable = ctypes.cast(ptr, ctypes.POINTER(ctypes.POINTER(ctypes.c_void_p))).contents
    fn_type = ctypes.WINFUNCTYPE(restype, ctypes.c_void_p, *argtypes)
    return fn_type(vtable[index])


def _release(ptr: Optional[ctypes.c_void_p]) -> None:
    if ptr and ptr.value:
        fn = _vtable_fn(ptr, 2, ctypes.c_ulong)
        fn(ptr)


def _attr_set_uint32(ptr: ctypes.c_void_p, key: _GUID, value: int) -> None:
    fn = _vtable_fn(ptr, 21, ctypes.c_long, ctypes.POINTER(_GUID), wintypes.UINT)
    _check_hr(fn(ptr, ctypes.byref(key), value), "IMFAttributes::SetUINT32")


def _attr_set_uint64(ptr: ctypes.c_void_p, key: _GUID, value: int) -> None:
    fn = _vtable_fn(ptr, 22, ctypes.c_long, ctypes.POINTER(_GUID), ctypes.c_uint64)
    _check_hr(fn(ptr, ctypes.byref(key), value), "IMFAttributes::SetUINT64")


def _attr_set_guid(ptr: ctypes.c_void_p, key: _GUID, value: _GUID) -> None:
    fn = _vtable_fn(ptr, 24, ctypes.c_long, ctypes.POINTER(_GUID), ctypes.POINTER(_GUID))
    _check_hr(fn(ptr, ctypes.byref(key), ctypes.byref(value)), "IMFAttributes::SetGUID")


def _attr_get_uint32_optional(ptr: ctypes.c_void_p, key: _GUID) -> Optional[int]:
    fn = _vtable_fn(ptr, 7, ctypes.c_long, ctypes.POINTER(_GUID), ctypes.POINTER(wintypes.UINT))
    out = wintypes.UINT(0)
    hr = fn(ptr, ctypes.byref(key), ctypes.byref(out))
    return out.value if hr >= 0 else None


def _attr_get_uint64(ptr: ctypes.c_void_p, key: _GUID) -> int:
    fn = _vtable_fn(ptr, 8, ctypes.c_long, ctypes.POINTER(_GUID), ctypes.POINTER(ctypes.c_uint64))
    out = ctypes.c_uint64(0)
    _check_hr(fn(ptr, ctypes.byref(key), ctypes.byref(out)), "IMFAttributes::GetUINT64")
    return out.value


class _MFLibs:
    def __init__(self) -> None:
        if sys.platform != "win32":
            raise RuntimeError("MP4 encoding requires Windows Media Foundation (win32)")
        self.ole32 = ctypes.windll.ole32
        self.mfplat = ctypes.windll.mfplat
        self.mfreadwrite = ctypes.windll.mfreadwrite

        self.ole32.CoInitializeEx.argtypes = [ctypes.c_void_p, wintypes.DWORD]
        self.ole32.CoInitializeEx.restype = ctypes.c_long
        self.ole32.CoUninitialize.argtypes = []
        self.ole32.CoUninitialize.restype = None

        self.mfplat.MFStartup.argtypes = [wintypes.ULONG, wintypes.DWORD]
        self.mfplat.MFStartup.restype = ctypes.c_long
        self.mfplat.MFShutdown.argtypes = []
        self.mfplat.MFShutdown.restype = ctypes.c_long
        self.mfplat.MFCreateAttributes.argtypes = [ctypes.POINTER(ctypes.c_void_p), wintypes.UINT]
        self.mfplat.MFCreateAttributes.restype = ctypes.c_long
        self.mfplat.MFCreateMediaType.argtypes = [ctypes.POINTER(ctypes.c_void_p)]
        self.mfplat.MFCreateMediaType.restype = ctypes.c_long
        self.mfplat.MFCreateMemoryBuffer.argtypes = [wintypes.DWORD, ctypes.POINTER(ctypes.c_void_p)]
        self.mfplat.MFCreateMemoryBuffer.restype = ctypes.c_long
        self.mfplat.MFCreateSample.argtypes = [ctypes.POINTER(ctypes.c_void_p)]
        self.mfplat.MFCreateSample.restype = ctypes.c_long

        self.mfreadwrite.MFCreateSinkWriterFromURL.argtypes = [
            wintypes.LPCWSTR,
            ctypes.c_void_p,
            ctypes.c_void_p,
            ctypes.POINTER(ctypes.c_void_p),
        ]
        self.mfreadwrite.MFCreateSinkWriterFromURL.restype = ctypes.c_long
        self.mfreadwrite.MFCreateSourceReaderFromURL.argtypes = [
            wintypes.LPCWSTR,
            ctypes.c_void_p,
            ctypes.POINTER(ctypes.c_void_p),
        ]
        self.mfreadwrite.MFCreateSourceReaderFromURL.restype = ctypes.c_long


class _MFContext:
    def __init__(self) -> None:
        self.libs = _MFLibs()
        self._com_init = False
        self._mf_started = False

    def __enter__(self) -> _MFLibs:
        hr = self.libs.ole32.CoInitializeEx(None, COINIT_MULTITHREADED)
        if hr in (0, 1):
            self._com_init = True
        elif (hr & 0xFFFFFFFF) != RPC_E_CHANGED_MODE:
            _check_hr(hr, "CoInitializeEx")
        try:
            _check_hr(self.libs.mfplat.MFStartup(MF_VERSION, MFSTARTUP_LITE), "MFStartup")
            self._mf_started = True
        except BaseException:
            if self._com_init:
                self.libs.ole32.CoUninitialize()
                self._com_init = False
            raise
        return self.libs

    def __exit__(self, *_exc: object) -> None:
        if self._mf_started:
            self.libs.mfplat.MFShutdown()
            self._mf_started = False
        if self._com_init:
            self.libs.ole32.CoUninitialize()
            self._com_init = False


def compute_mp4_dimensions(src_w: int, src_h: int, target_width: int) -> tuple[int, int]:
    """Compute even H.264 output dimensions without upscaling or exceeding target_width."""
    if isinstance(target_width, bool) or target_width < 2:
        raise ValueError("target_width must be an integer >= 2 for H.264 MP4 encoding")
    if src_w < 2 or src_h < 2:
        raise ValueError("source frames must be at least 2x2 for H.264 MP4 encoding")
    out_w = min(src_w, target_width)
    out_w -= out_w % 2
    out_h = max(2, round(src_h * out_w / src_w)) if out_w != src_w else src_h
    if out_h % 2 != 0:
        out_h = max(2, out_h - 1)
    return out_w, out_h


def sample_cfr_indices(durations_ms: list[float], fps: float) -> list[int]:
    """Map variable-duration frames onto constant-FPS tick indices without drift."""
    tick_ms = 1000.0 / fps
    total_ms = sum(max(0.0, d) for d in durations_ms)
    total_ticks = max(1, round(total_ms / tick_ms))
    indices: list[int] = []
    src_idx = 0
    cum_end = max(0.0, durations_ms[0])
    for tick in range(total_ticks):
        t_ms = (tick + 0.5) * tick_ms
        while src_idx + 1 < len(durations_ms) and t_ms >= cum_end:
            src_idx += 1
            cum_end += max(0.0, durations_ms[src_idx])
        indices.append(src_idx)
    return indices


def _fps_rational(fps: float) -> tuple[int, int]:
    if abs(fps - round(fps)) < 1e-6:
        num = int(round(fps))
        if num < 1:
            raise ValueError("fps is too small for MP4 encoding")
        return num, 1
    num = int(round(fps * 1000.0))
    if num < 1:
        raise ValueError("fps is too small for MP4 encoding")
    return num, 1000


def _retry_sharing_violation(action, attempts: int = 5, delay_s: float = 0.05) -> None:
    for attempt in range(attempts):
        try:
            action()
            return
        except PermissionError as exc:
            if getattr(exc, "winerror", None) != WINERROR_SHARING_VIOLATION or attempt + 1 >= attempts:
                raise
            time.sleep(delay_s)


def _write_mp4_to_path(
    output_path: Path,
    composited_rgba: list[Image.Image],
    durations_ms: list[float],
    out_w: int,
    out_h: int,
    fps: float,
) -> tuple[int, int]:
    fps_num, fps_den = _fps_rational(fps)
    tick_indices = sample_cfr_indices(durations_ms, fps)
    total_ticks = len(tick_indices)
    frame_bytes_len = out_w * out_h * 4
    bitrate = max(1_500_000, min(10_000_000, int(out_w * out_h * fps * 0.22)))

    with _MFContext() as libs:
        writer_attrs = ctypes.c_void_p()
        sink_writer = ctypes.c_void_p()
        out_type = ctypes.c_void_p()
        in_type = ctypes.c_void_p()
        try:
            _check_hr(libs.mfplat.MFCreateAttributes(ctypes.byref(writer_attrs), 2), "MFCreateAttributes")
            _attr_set_uint32(writer_attrs, MF_SINK_WRITER_DISABLE_THROTTLING, 1)
            _attr_set_guid(writer_attrs, MF_TRANSCODE_CONTAINERTYPE, MF_TRANSCODE_CONTAINER_MPEG4)

            _check_hr(
                libs.mfreadwrite.MFCreateSinkWriterFromURL(str(output_path), None, writer_attrs, ctypes.byref(sink_writer)),
                "MFCreateSinkWriterFromURL",
            )

            _check_hr(libs.mfplat.MFCreateMediaType(ctypes.byref(out_type)), "MFCreateMediaType(out)")
            _attr_set_guid(out_type, MF_MT_MAJOR_TYPE, MF_MEDIA_TYPE_VIDEO)
            _attr_set_guid(out_type, MF_MT_SUBTYPE, MF_VIDEO_FORMAT_H264)
            _attr_set_uint32(out_type, MF_MT_AVG_BITRATE, bitrate)
            _attr_set_uint32(out_type, MF_MT_INTERLACE_MODE, MF_VIDEO_INTERLACE_PROGRESSIVE)
            _attr_set_uint64(out_type, MF_MT_FRAME_SIZE, _pack_u32_pair(out_w, out_h))
            _attr_set_uint64(out_type, MF_MT_FRAME_RATE, _pack_u32_pair(fps_num, fps_den))
            _attr_set_uint64(out_type, MF_MT_PIXEL_ASPECT_RATIO, _pack_u32_pair(1, 1))
            _attr_set_uint32(out_type, MF_MT_MPEG2_PROFILE, H264_PROFILE_BASELINE)

            stream_index = wintypes.DWORD(0)
            add_stream = _vtable_fn(sink_writer, 3, ctypes.c_long, ctypes.c_void_p, ctypes.POINTER(wintypes.DWORD))
            _check_hr(add_stream(sink_writer, out_type, ctypes.byref(stream_index)), "IMFSinkWriter::AddStream")

            _check_hr(libs.mfplat.MFCreateMediaType(ctypes.byref(in_type)), "MFCreateMediaType(in)")
            _attr_set_guid(in_type, MF_MT_MAJOR_TYPE, MF_MEDIA_TYPE_VIDEO)
            _attr_set_guid(in_type, MF_MT_SUBTYPE, MF_VIDEO_FORMAT_RGB32)
            _attr_set_uint32(in_type, MF_MT_INTERLACE_MODE, MF_VIDEO_INTERLACE_PROGRESSIVE)
            _attr_set_uint64(in_type, MF_MT_FRAME_SIZE, _pack_u32_pair(out_w, out_h))
            _attr_set_uint64(in_type, MF_MT_FRAME_RATE, _pack_u32_pair(fps_num, fps_den))
            _attr_set_uint64(in_type, MF_MT_PIXEL_ASPECT_RATIO, _pack_u32_pair(1, 1))
            # Positive stride marks RGB32 frames as top-down so Pillow rows map directly without flipping.
            _attr_set_uint32(in_type, MF_MT_DEFAULT_STRIDE, out_w * 4)

            set_input = _vtable_fn(sink_writer, 4, ctypes.c_long, wintypes.DWORD, ctypes.c_void_p, ctypes.c_void_p)
            _check_hr(set_input(sink_writer, stream_index.value, in_type, None), "IMFSinkWriter::SetInputMediaType")

            begin_writing = _vtable_fn(sink_writer, 5, ctypes.c_long)
            _check_hr(begin_writing(sink_writer), "IMFSinkWriter::BeginWriting")

            write_sample = _vtable_fn(sink_writer, 6, ctypes.c_long, wintypes.DWORD, ctypes.c_void_p)
            finalize = _vtable_fn(sink_writer, 11, ctypes.c_long)

            frame_idx = 0
            for src_idx, group in itertools.groupby(tick_indices):
                img = composited_rgba[src_idx]
                resized = img.resize((out_w, out_h), Image.Resampling.LANCZOS) if img.size != (out_w, out_h) else img
                bgra = resized.convert("RGBA").tobytes("raw", "BGRA")
                for _ in group:
                    ts_hns = round(frame_idx * 10_000_000 * fps_den / fps_num)
                    next_hns = round((frame_idx + 1) * 10_000_000 * fps_den / fps_num)
                    dur_hns = max(1, next_hns - ts_hns)

                    buf = ctypes.c_void_p()
                    sample = ctypes.c_void_p()
                    locked = False
                    try:
                        _check_hr(libs.mfplat.MFCreateMemoryBuffer(frame_bytes_len, ctypes.byref(buf)), "MFCreateMemoryBuffer")
                        lock_fn = _vtable_fn(
                            buf, 3, ctypes.c_long,
                            ctypes.POINTER(ctypes.c_void_p), ctypes.POINTER(wintypes.DWORD), ctypes.POINTER(wintypes.DWORD),
                        )
                        unlock_fn = _vtable_fn(buf, 4, ctypes.c_long)
                        set_len_fn = _vtable_fn(buf, 6, ctypes.c_long, wintypes.DWORD)

                        dst_ptr = ctypes.c_void_p()
                        _check_hr(lock_fn(buf, ctypes.byref(dst_ptr), None, None), "IMFMediaBuffer::Lock")
                        locked = True
                        ctypes.memmove(dst_ptr.value, bgra, frame_bytes_len)
                        _check_hr(unlock_fn(buf), "IMFMediaBuffer::Unlock")
                        locked = False
                        _check_hr(set_len_fn(buf, frame_bytes_len), "IMFMediaBuffer::SetCurrentLength")

                        _check_hr(libs.mfplat.MFCreateSample(ctypes.byref(sample)), "MFCreateSample")
                        add_buf_fn = _vtable_fn(sample, 42, ctypes.c_long, ctypes.c_void_p)
                        set_time_fn = _vtable_fn(sample, 36, ctypes.c_long, ctypes.c_int64)
                        set_dur_fn = _vtable_fn(sample, 38, ctypes.c_long, ctypes.c_int64)
                        _check_hr(add_buf_fn(sample, buf), "IMFSample::AddBuffer")
                        _check_hr(set_time_fn(sample, ts_hns), "IMFSample::SetSampleTime")
                        _check_hr(set_dur_fn(sample, dur_hns), "IMFSample::SetSampleDuration")

                        _check_hr(write_sample(sink_writer, stream_index.value, sample), "IMFSinkWriter::WriteSample")
                    finally:
                        if locked:
                            try:
                                _vtable_fn(buf, 4, ctypes.c_long)(buf)
                            except OSError:
                                pass
                        _release(sample)
                        _release(buf)
                    frame_idx += 1

            _check_hr(finalize(sink_writer), "IMFSinkWriter::Finalize")
        finally:
            _release(in_type)
            _release(out_type)
            _release(sink_writer)
            _release(writer_attrs)

    total_ms = round(total_ticks * 1000.0 * fps_den / fps_num)
    return total_ticks, total_ms


def encode_mp4(
    composited_rgba: list[Image.Image],
    durations_ms: list[float],
    output_path: Path,
    target_width: int,
    fps: float,
) -> tuple[int, int, int, int, int]:
    """Encode composited RGBA frames to an H.264 MP4 atomically.

    Returns (out_w, out_h, encoded_frames, total_ms, size_bytes).
    """
    if not composited_rgba or len(composited_rgba) != len(durations_ms):
        raise ValueError("composited_rgba and durations_ms must be non-empty and the same length")
    if isinstance(fps, bool) or not math.isfinite(fps) or fps <= 0:
        raise ValueError("fps must be a finite positive number")
    _fps_rational(fps)

    src_w, src_h = composited_rgba[0].size
    out_w, out_h = compute_mp4_dimensions(src_w, src_h, target_width)
    output_path.parent.mkdir(parents=True, exist_ok=True)

    tmp_path: Optional[Path] = None
    try:
        with tempfile.NamedTemporaryFile(dir=output_path.parent, prefix=f".{output_path.stem}_", suffix=".tmp.mp4", delete=False) as tmp:
            tmp_path = Path(tmp.name)
        encoded_frames, total_ms = _write_mp4_to_path(tmp_path, composited_rgba, durations_ms, out_w, out_h, fps)
        size_bytes = tmp_path.stat().st_size
        _retry_sharing_violation(lambda: os.replace(tmp_path, output_path))
    except BaseException:
        if tmp_path is not None and tmp_path.exists():
            try:
                _retry_sharing_violation(tmp_path.unlink)
            except OSError:
                pass
        raise

    return out_w, out_h, encoded_frames, total_ms, size_bytes


def _decode_rgb32_sample(sample: ctypes.c_void_p, width: int, height: int, stride: int) -> Image.Image:
    buf = ctypes.c_void_p()
    conv_fn = _vtable_fn(sample, 41, ctypes.c_long, ctypes.POINTER(ctypes.c_void_p))
    _check_hr(conv_fn(sample, ctypes.byref(buf)), "IMFSample::ConvertToContiguousBuffer")
    locked = False
    try:
        lock_fn = _vtable_fn(
            buf, 3, ctypes.c_long,
            ctypes.POINTER(ctypes.c_void_p), ctypes.POINTER(wintypes.DWORD), ctypes.POINTER(wintypes.DWORD),
        )
        unlock_fn = _vtable_fn(buf, 4, ctypes.c_long)
        data_ptr = ctypes.c_void_p()
        cur_len = wintypes.DWORD(0)
        _check_hr(lock_fn(buf, ctypes.byref(data_ptr), None, ctypes.byref(cur_len)), "IMFMediaBuffer::Lock")
        locked = True
        raw = ctypes.string_at(data_ptr.value, cur_len.value)
        _check_hr(unlock_fn(buf), "IMFMediaBuffer::Unlock")
        locked = False
        row_stride = abs(stride) if stride != 0 else width * 4
        orientation = 1 if stride >= 0 else -1
        return Image.frombytes("RGB", (width, height), raw, "raw", "BGRX", row_stride, orientation)
    finally:
        if locked:
            try:
                _vtable_fn(buf, 4, ctypes.c_long)(buf)
            except OSError:
                pass
        _release(buf)


def probe_mp4_frames(mp4_path: Path) -> tuple[int, int, int, Image.Image, Image.Image]:
    """Decode an MP4 via Windows Media Foundation and return (width, height, frame_count, first_rgb, last_rgb)."""
    if not mp4_path.is_file():
        raise ValueError(f"MP4 file not found: {mp4_path}")

    with _MFContext() as libs:
        reader_attrs = ctypes.c_void_p()
        reader = ctypes.c_void_p()
        req_type = ctypes.c_void_p()
        try:
            _check_hr(libs.mfplat.MFCreateAttributes(ctypes.byref(reader_attrs), 1), "MFCreateAttributes")
            _attr_set_uint32(reader_attrs, MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, 1)
            _check_hr(
                libs.mfreadwrite.MFCreateSourceReaderFromURL(str(mp4_path), reader_attrs, ctypes.byref(reader)),
                "MFCreateSourceReaderFromURL",
            )

            _check_hr(libs.mfplat.MFCreateMediaType(ctypes.byref(req_type)), "MFCreateMediaType(req)")
            _attr_set_guid(req_type, MF_MT_MAJOR_TYPE, MF_MEDIA_TYPE_VIDEO)
            _attr_set_guid(req_type, MF_MT_SUBTYPE, MF_VIDEO_FORMAT_RGB32)
            set_cur = _vtable_fn(reader, 7, ctypes.c_long, wintypes.DWORD, ctypes.c_void_p, ctypes.c_void_p)
            _check_hr(set_cur(reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, None, req_type), "IMFSourceReader::SetCurrentMediaType")

            get_cur = _vtable_fn(reader, 6, ctypes.c_long, wintypes.DWORD, ctypes.POINTER(ctypes.c_void_p))
            def read_current_geometry() -> tuple[int, int, int]:
                mt = ctypes.c_void_p()
                try:
                    _check_hr(get_cur(reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, ctypes.byref(mt)), "IMFSourceReader::GetCurrentMediaType")
                    w, h = _unpack_u32_pair(_attr_get_uint64(mt, MF_MT_FRAME_SIZE))
                    raw_s = _attr_get_uint32_optional(mt, MF_MT_DEFAULT_STRIDE)
                    s = ctypes.c_int32(raw_s).value if raw_s is not None else w * 4
                    return w, h, s
                finally:
                    _release(mt)

            display_w, display_h, stride = read_current_geometry()
            buf_w, buf_h = display_w, display_h

            read_sample = _vtable_fn(
                reader, 9, ctypes.c_long,
                wintypes.DWORD, wintypes.DWORD,
                ctypes.POINTER(wintypes.DWORD), ctypes.POINTER(wintypes.DWORD),
                ctypes.POINTER(ctypes.c_int64), ctypes.POINTER(ctypes.c_void_p),
            )

            frame_count = 0
            first_img: Optional[Image.Image] = None
            last_img: Optional[Image.Image] = None
            while True:
                actual_idx = wintypes.DWORD(0)
                flags = wintypes.DWORD(0)
                ts = ctypes.c_int64(0)
                sample = ctypes.c_void_p()
                _check_hr(
                    read_sample(
                        reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0,
                        ctypes.byref(actual_idx), ctypes.byref(flags), ctypes.byref(ts), ctypes.byref(sample),
                    ),
                    "IMFSourceReader::ReadSample",
                )
                try:
                    if flags.value & MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED:
                        buf_w, buf_h, stride = read_current_geometry()
                    if flags.value & MF_SOURCE_READERF_ENDOFSTREAM:
                        break
                    if sample.value:
                        frame_count += 1
                        decoded = _decode_rgb32_sample(sample, buf_w, buf_h, stride)
                        if decoded.size != (display_w, display_h):
                            decoded = decoded.crop((0, 0, display_w, display_h))
                        if first_img is None:
                            first_img = decoded
                        last_img = decoded
                finally:
                    _release(sample)

            if first_img is None or last_img is None:
                raise ValueError(f"MP4 contained no decodable video frames: {mp4_path}")
            return display_w, display_h, frame_count, first_img, last_img
        finally:
            _release(req_type)
            _release(reader)
            _release(reader_attrs)
