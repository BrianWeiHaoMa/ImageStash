using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace ImageStashDemo
{
    public static class DemoDesk
    {
        private delegate bool EnumProc(IntPtr window, IntPtr data);

        [StructLayout(LayoutKind.Explicit, Size = 40)]
        private struct KeyInput
        {
            [FieldOffset(0)] public uint Type;
            [FieldOffset(8)] public ushort Key;
            [FieldOffset(10)] public ushort Scan;
            [FieldOffset(12)] public uint Flags;
        }

        [StructLayout(LayoutKind.Explicit, Size = 40)]
        private struct MouseInput
        {
            [FieldOffset(0)] public uint Type;
            [FieldOffset(8)] public int X;
            [FieldOffset(12)] public int Y;
            [FieldOffset(20)] public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct GuiThreadInfo { public int Size; public uint Flags; public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret; public Rect CaretRect; }
        [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }

        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr data);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern int GetWindowLongW(IntPtr window, int index);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr window, StringBuilder text, int length);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out Rect rect, int size);
        [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref Point point);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point point, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll")] private static extern uint SendInput(uint count, KeyInput[] inputs, int size);
        [DllImport("user32.dll", EntryPoint = "SendInput")] private static extern uint SendMouse(uint count, MouseInput[] inputs, int size);
        [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint type);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint threadId);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
        [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformationW(IntPtr obj, int index, StringBuilder info, uint length, out uint needed);

        private static string DesktopName(IntPtr desktop)
        {
            if (desktop == IntPtr.Zero) return "";
            var sb = new StringBuilder(256);
            uint needed;
            return GetUserObjectInformationW(desktop, 2, sb, (uint)(sb.Capacity * 2), out needed) ? sb.ToString() : "";
        }

        public static string DesktopMismatch()
        {
            string threadDesk = DesktopName(GetThreadDesktop(GetCurrentThreadId()));
            IntPtr input = OpenInputDesktop(0, false, 0x0001);
            if (input == IntPtr.Zero) return "cannot open the active input desktop (session may be locked or non-interactive)";
            try
            {
                string inputDesk = DesktopName(input);
                if (!string.Equals(threadDesk, inputDesk, StringComparison.OrdinalIgnoreCase))
                {
                    return "shell is on desktop '" + threadDesk + "', not the interactive input desktop '" + inputDesk + "'";
                }
                return null;
            }
            finally { CloseDesktop(input); }
        }

        public static void Physical() { SetThreadDpiAwarenessContext(new IntPtr(-4)); }

        public static double Scale() { Physical(); return GetDpiForSystem() / 96.0; }

        public static int[] WorkArea()
        {
            Physical();
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            GetMonitorInfoW(MonitorFromPoint(new Point(), 1), ref info);
            return new[] { info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom };
        }

        public static IntPtr Foreground() { return GetForegroundWindow(); }

        public static List<IntPtr> TitledAll(int processId, string title)
        {
            var found = new List<IntPtr>();
            EnumWindows(delegate(IntPtr window, IntPtr data)
            {
                uint owner;
                GetWindowThreadProcessId(window, out owner);
                var text = new StringBuilder(256);
                GetWindowTextW(window, text, text.Capacity);
                if (owner == processId && IsWindowVisible(window) && !IsIconic(window) && text.ToString() == title)
                {
                    found.Add(window);
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public static IntPtr Titled(int processId, string title)
        {
            var all = TitledAll(processId, title);
            return all.Count > 0 ? all[0] : IntPtr.Zero;
        }

        public static bool HasCaption(IntPtr window)
        {
            return window != IntPtr.Zero && (GetWindowLongW(window, -16) & 0x00C00000) == 0x00C00000;
        }

        // Pop window above any background user windows without leaving it stuck topmost over ImageStash flyouts/overlays.
        public static void RaiseWindow(IntPtr window)
        {
            if (window == IntPtr.Zero) return;
            const uint flags = 0x0001 | 0x0002 | 0x0010; // SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE
            SetWindowPos(window, new IntPtr(-1), 0, 0, 0, 0, flags);
            SetWindowPos(window, new IntPtr(-2), 0, 0, 0, 0, flags);
        }

        public static int[] WindowRect(IntPtr window)
        {
            Physical();
            Rect r;
            GetWindowRect(window, out r);
            return new[] { r.Left, r.Top, r.Right, r.Bottom };
        }

        public static int[] FrameRect(IntPtr window)
        {
            Physical();
            Rect r;
            if (DwmGetWindowAttribute(window, 9, out r, Marshal.SizeOf(typeof(Rect))) != 0)
            {
                GetWindowRect(window, out r);
            }
            return new[] { r.Left, r.Top, r.Right, r.Bottom };
        }

        public static int[] Caret(IntPtr window)
        {
            Physical();
            uint process;
            var info = new GuiThreadInfo { Size = Marshal.SizeOf(typeof(GuiThreadInfo)) };
            if (!GetGUIThreadInfo(GetWindowThreadProcessId(window, out process), ref info) || info.Caret == IntPtr.Zero)
            {
                return null;
            }
            var corner = new Point { X = info.CaretRect.Left, Y = info.CaretRect.Top };
            ClientToScreen(info.Caret, ref corner);
            return new[] { corner.X, corner.Y, info.CaretRect.Right - info.CaretRect.Left, info.CaretRect.Bottom - info.CaretRect.Top };
        }

        public static bool Press(params ushort[] keys)
        {
            var inputs = new List<KeyInput>();
            foreach (var key in keys)
            {
                inputs.Add(new KeyInput { Type = 1, Key = key, Scan = (ushort)MapVirtualKeyW(key, 0) });
            }
            for (var at = keys.Length - 1; at >= 0; at--)
            {
                inputs.Add(new KeyInput { Type = 1, Key = keys[at], Scan = (ushort)MapVirtualKeyW(keys[at], 0), Flags = 2 });
            }
            return SendInput((uint)inputs.Count, inputs.ToArray(), 40) == inputs.Count;
        }

        public static int[] Pointer()
        {
            Physical();
            Point p;
            GetCursorPos(out p);
            return new[] { p.X, p.Y };
        }

        public static void MovePointer(int x, int y)
        {
            Physical();
            SetCursorPos(x, y);
        }

        private static void SendMouseAbs(int x, int y, uint buttons)
        {
            Physical();
            int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
            int ax = (int)Math.Round((x - vx) * 65535.0 / (vw - 1));
            int ay = (int)Math.Round((y - vy) * 65535.0 / (vh - 1));
            var input = new MouseInput { Type = 0, X = ax, Y = ay, Flags = 0xC001 | buttons };
            SendMouse(1, new[] { input }, 40);
        }

        public static void GlideTo(int toX, int toY, int durationMs)
        {
            int[] start = Pointer();
            int steps = Math.Max(4, durationMs / 20);
            for (int i = 1; i <= steps; i++)
            {
                double t = (double)i / steps;
                // Smooth cubic ease-in-out.
                double eased = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
                int x = (int)Math.Round(start[0] + (toX - start[0]) * eased);
                int y = (int)Math.Round(start[1] + (toY - start[1]) * eased);
                SendMouseAbs(x, y, 0);
                Thread.Sleep(Math.Max(8, durationMs / steps));
            }
            SendMouseAbs(toX, toY, 0);
        }

        public static void Click(int x, int y)
        {
            SendMouseAbs(x, y, 0);
            Thread.Sleep(20);
            SendMouseAbs(x, y, 0x0002);
            Thread.Sleep(25);
            SendMouseAbs(x, y, 0x0004);
        }

        public static void DoubleClick(int x, int y)
        {
            SendMouseAbs(x, y, 0);
            Thread.Sleep(20);
            SendMouseAbs(x, y, 0x0002);
            Thread.Sleep(20);
            SendMouseAbs(x, y, 0x0004);
            Thread.Sleep(60);
            SendMouseAbs(x, y, 0x0002);
            Thread.Sleep(20);
            SendMouseAbs(x, y, 0x0004);
        }

        public static void SmoothDrag(int fromX, int fromY, int toX, int toY, int durationMs)
        {
            SendMouseAbs(fromX, fromY, 0);
            Thread.Sleep(40);
            SendMouseAbs(fromX, fromY, 0x0002);
            Thread.Sleep(40);
            int steps = Math.Max(10, durationMs / 25);
            for (int i = 1; i <= steps; i++)
            {
                double t = (double)i / steps;
                double eased = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
                int x = (int)Math.Round(fromX + (toX - fromX) * eased);
                int y = (int)Math.Round(fromY + (toY - fromY) * eased);
                SendMouseAbs(x, y, 0);
                Thread.Sleep(Math.Max(10, durationMs / steps));
            }
            Thread.Sleep(50);
            SendMouseAbs(toX, toY, 0x0004);
        }
    }

    public sealed class StageRecorder : IDisposable
    {
        private sealed class FrameMeta
        {
            public string File;
            public long Tms;
            public string Beat;
            public string[] Keys;
            public string Label;
            public int[] Cursor;
            public bool CursorVisible;
            public int[] RecordingRect;
            public long? RecordingElapsedMs;
            public int HoldMs;
            public bool CompressIdle;
        }

        private sealed class ClickMeta
        {
            public long Tms;
            public int X;
            public int Y;
            public string Kind;
        }

        private readonly string folder;
        private readonly int stageLeft;
        private readonly int stageTop;
        private readonly int stageWidth;
        private readonly int stageHeight;
        private readonly double scale;
        private readonly int intervalMs;
        private readonly object gate = new object();
        private readonly List<FrameMeta> frames = new List<FrameMeta>();
        private readonly List<ClickMeta> clicks = new List<ClickMeta>();
        private readonly Stopwatch wall = new Stopwatch();

        private Thread worker;
        private volatile bool stopping;
        private bool paused = true;
        private bool inFlight;
        private long pausedAtMs;
        private long totalPausedMs;

        private string currentBeat = "";
        private string[] currentKeys = new string[0];
        private string currentLabel = "";
        private bool currentCursorVisible = true;
        private bool currentCompressIdle = true;
        private int[] currentRecRect;
        private bool recTimerActive;
        private long recStartedAtMs;
        private Exception workerError;

        public StageRecorder(string folder, int left, int top, int width, int height, double scale, int fps)
        {
            this.folder = Path.GetFullPath(folder);
            this.stageLeft = left;
            this.stageTop = top;
            this.stageWidth = width;
            this.stageHeight = height;
            this.scale = scale;
            this.intervalMs = Math.Max(40, (int)Math.Round(1000.0 / Math.Max(4, fps)));
            Directory.CreateDirectory(this.folder);
        }

        public void Start()
        {
            wall.Start();
            paused = true;
            pausedAtMs = 0;
            stopping = false;
            worker = new Thread(CaptureLoop) { IsBackground = true };
            worker.Start();
        }

        private void ThrowIfFaultedLocked()
        {
            if (workerError != null)
            {
                throw new InvalidOperationException("Capture worker failed: " + workerError.Message, workerError);
            }
        }

        private long VirtualMsLocked()
        {
            long now = paused ? pausedAtMs : wall.ElapsedMilliseconds;
            return Math.Max(0, now - totalPausedMs);
        }

        public void Resume()
        {
            lock (gate)
            {
                ThrowIfFaultedLocked();
                if (paused)
                {
                    totalPausedMs += wall.ElapsedMilliseconds - pausedAtMs;
                    paused = false;
                }
            }
        }

        public void Pause()
        {
            lock (gate)
            {
                if (!paused)
                {
                    pausedAtMs = wall.ElapsedMilliseconds;
                    paused = true;
                }
                while (inFlight)
                {
                    Monitor.Wait(gate, 100);
                }
                ThrowIfFaultedLocked();
            }
        }

        public void SetCue(string beat, string[] keys, string label, bool cursorVisible, bool compressIdle)
        {
            lock (gate)
            {
                ThrowIfFaultedLocked();
                currentBeat = beat ?? "";
                currentKeys = keys ?? new string[0];
                currentLabel = label ?? "";
                currentCursorVisible = cursorVisible;
                currentCompressIdle = compressIdle;
            }
        }

        public void SetCompressIdle(bool compressIdle)
        {
            lock (gate)
            {
                ThrowIfFaultedLocked();
                currentCompressIdle = compressIdle;
            }
        }

        public void SetRecordingRect(int left, int top, int width, int height, bool active)
        {
            lock (gate)
            {
                ThrowIfFaultedLocked();
                currentRecRect = new[] { left - stageLeft, top - stageTop, width, height };
                recTimerActive = active;
                if (active)
                {
                    recStartedAtMs = VirtualMsLocked();
                }
            }
        }

        public void ClearRecording()
        {
            lock (gate)
            {
                ThrowIfFaultedLocked();
                currentRecRect = null;
                recTimerActive = false;
            }
        }

        public void RecordClick(int screenX, int screenY, string kind)
        {
            lock (gate)
            {
                ThrowIfFaultedLocked();
                clicks.Add(new ClickMeta
                {
                    Tms = VirtualMsLocked(),
                    X = screenX - stageLeft,
                    Y = screenY - stageTop,
                    Kind = kind ?? "click",
                });
            }
        }

        public void HoldLastFrame(int holdMs)
        {
            lock (gate)
            {
                ThrowIfFaultedLocked();
                if (frames.Count > 0)
                {
                    frames[frames.Count - 1].HoldMs = Math.Max(frames[frames.Count - 1].HoldMs, holdMs);
                }
            }
        }

        private void CaptureLoop()
        {
            DemoDesk.Physical();
            var tickClock = new Stopwatch();
            try
            {
                while (!stopping)
                {
                    tickClock.Restart();
                    bool shouldGrab;
                    long tMs;
                    string beat;
                    string[] keys;
                    string label;
                    bool cursorVisible;
                    bool compressIdle;
                    int[] recRect;
                    long? recElapsed;

                    lock (gate)
                    {
                        shouldGrab = !paused;
                        if (shouldGrab)
                        {
                            inFlight = true;
                        }
                        tMs = VirtualMsLocked();
                        beat = currentBeat;
                        keys = (string[])currentKeys.Clone();
                        label = currentLabel;
                        cursorVisible = currentCursorVisible;
                        compressIdle = currentCompressIdle;
                        recRect = currentRecRect != null ? (int[])currentRecRect.Clone() : null;
                        recElapsed = (currentRecRect != null && recTimerActive) ? (long?)Math.Max(0, tMs - recStartedAtMs) : null;
                    }

                    if (shouldGrab)
                    {
                        try
                        {
                            int[] ptr = DemoDesk.Pointer();
                            int relX = ptr[0] - stageLeft;
                            int relY = ptr[1] - stageTop;
                            int[] cursor = (relX >= 0 && relX <= stageWidth && relY >= 0 && relY <= stageHeight)
                                ? new[] { relX, relY }
                                : null;

                            int index;
                            lock (gate) { index = frames.Count; }
                            string fileName = string.Format(CultureInfo.InvariantCulture, "frame_{0:D5}.png", index);
                            string fullPath = Path.Combine(folder, fileName);

                            using (var bmp = new Bitmap(stageWidth, stageHeight, PixelFormat.Format32bppArgb))
                            {
                                using (var g = Graphics.FromImage(bmp))
                                {
                                    g.CopyFromScreen(stageLeft, stageTop, 0, 0, new Size(stageWidth, stageHeight));
                                }
                                bmp.Save(fullPath, ImageFormat.Png);
                            }

                            lock (gate)
                            {
                                frames.Add(new FrameMeta
                                {
                                    File = fileName,
                                    Tms = tMs,
                                    Beat = beat,
                                    Keys = keys,
                                    Label = label,
                                    Cursor = cursor,
                                    CursorVisible = cursorVisible,
                                    RecordingRect = recRect,
                                    RecordingElapsedMs = recElapsed,
                                    HoldMs = 0,
                                    CompressIdle = compressIdle,
                                });
                            }
                        }
                        finally
                        {
                            lock (gate)
                            {
                                inFlight = false;
                                Monitor.PulseAll(gate);
                            }
                        }
                    }

                    int remaining = intervalMs - (int)tickClock.ElapsedMilliseconds;
                    if (remaining > 1)
                    {
                        Thread.Sleep(remaining);
                    }
                }
            }
            catch (Exception ex)
            {
                lock (gate)
                {
                    workerError = ex;
                    inFlight = false;
                    Monitor.PulseAll(gate);
                }
            }
        }

        public int StopAndWriteTimeline()
        {
            stopping = true;
            if (worker != null && !worker.Join(10000))
            {
                throw new InvalidOperationException("Capture worker did not stop within 10 seconds");
            }

            List<FrameMeta> framesSnap;
            List<ClickMeta> clicksSnap;
            Exception err;
            lock (gate)
            {
                err = workerError;
                framesSnap = new List<FrameMeta>(frames);
                clicksSnap = new List<ClickMeta>(clicks);
            }
            if (err != null)
            {
                throw new InvalidOperationException("Capture worker failed: " + err.Message, err);
            }

            var sb = new StringBuilder(65536);
            sb.Append("{\n");
            sb.Append("  \"version\": 1,\n");
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"width\": {0},\n", stageWidth);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"height\": {0},\n", stageHeight);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  \"scale\": {0:0.###},\n", scale);
            sb.Append("  \"frames\": [\n");
            for (int i = 0; i < framesSnap.Count; i++)
            {
                FrameMeta f = framesSnap[i];
                sb.Append("    {");
                sb.AppendFormat(CultureInfo.InvariantCulture, "\"file\": {0}, \"t_ms\": {1}, \"beat\": {2}, ", JsonStr(f.File), f.Tms, JsonStr(f.Beat));
                sb.Append("\"keys\": [");
                for (int k = 0; k < f.Keys.Length; k++)
                {
                    if (k > 0) sb.Append(", ");
                    sb.Append(JsonStr(f.Keys[k]));
                }
                sb.AppendFormat(CultureInfo.InvariantCulture, "], \"label\": {0}, ", JsonStr(f.Label));
                sb.Append(f.Cursor != null ? string.Format(CultureInfo.InvariantCulture, "\"cursor\": [{0}, {1}], ", f.Cursor[0], f.Cursor[1]) : "\"cursor\": null, ");
                sb.AppendFormat(CultureInfo.InvariantCulture, "\"cursor_visible\": {0}, ", f.CursorVisible ? "true" : "false");
                sb.Append(f.RecordingRect != null
                    ? string.Format(CultureInfo.InvariantCulture, "\"recording_rect\": [{0}, {1}, {2}, {3}], ", f.RecordingRect[0], f.RecordingRect[1], f.RecordingRect[2], f.RecordingRect[3])
                    : "\"recording_rect\": null, ");
                sb.Append(f.RecordingElapsedMs.HasValue
                    ? string.Format(CultureInfo.InvariantCulture, "\"recording_elapsed_ms\": {0}, ", f.RecordingElapsedMs.Value)
                    : "\"recording_elapsed_ms\": null, ");
                sb.AppendFormat(CultureInfo.InvariantCulture, "\"hold_ms\": {0}, \"compress_idle\": {1}", f.HoldMs, f.CompressIdle ? "true" : "false");
                sb.Append(i + 1 < framesSnap.Count ? "},\n" : "}\n");
            }
            sb.Append("  ],\n");
            sb.Append("  \"clicks\": [\n");
            for (int i = 0; i < clicksSnap.Count; i++)
            {
                ClickMeta c = clicksSnap[i];
                sb.AppendFormat(CultureInfo.InvariantCulture, "    {{\"t_ms\": {0}, \"x\": {1}, \"y\": {2}, \"kind\": {3}}}", c.Tms, c.X, c.Y, JsonStr(c.Kind));
                sb.Append(i + 1 < clicksSnap.Count ? ",\n" : "\n");
            }
            sb.Append("  ]\n");
            sb.Append("}\n");

            File.WriteAllText(Path.Combine(folder, "timeline.json"), sb.ToString(), new UTF8Encoding(false));
            return framesSnap.Count;
        }

        private static string JsonStr(string value)
        {
            if (value == null) return "null";
            var sb = new StringBuilder(value.Length + 2);
            sb.Append('"');
            foreach (char ch in value)
            {
                if (ch == '"') sb.Append("\\\"");
                else if (ch == '\\') sb.Append("\\\\");
                else if (ch == '\n') sb.Append("\\n");
                else if (ch == '\r') sb.Append("\\r");
                else if (ch == '\t') sb.Append("\\t");
                else if (ch < 0x20) sb.AppendFormat(CultureInfo.InvariantCulture, "\\u{0:X4}", (int)ch);
                else sb.Append(ch);
            }
            sb.Append('"');
            return sb.ToString();
        }

        public void Dispose()
        {
            stopping = true;
            if (worker != null && worker.IsAlive)
            {
                worker.Join(5000);
            }
        }
    }
}
