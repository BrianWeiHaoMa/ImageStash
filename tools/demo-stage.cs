using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ImageStashDemo
{
    public static class StageApp
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        public static void Run(string[] args)
        {
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            if (args.Length < 6)
            {
                throw new ArgumentException("Usage: <mode> <x> <y> <w> <h> <scale> [extra]");
            }

            string mode = args[0];
            int x = int.Parse(args[1], CultureInfo.InvariantCulture);
            int y = int.Parse(args[2], CultureInfo.InvariantCulture);
            int w = int.Parse(args[3], CultureInfo.InvariantCulture);
            int h = int.Parse(args[4], CultureInfo.InvariantCulture);
            double scale = double.Parse(args[5], CultureInfo.InvariantCulture);
            string extra = args.Length > 6 ? args[6] : "";
            string extra2 = args.Length > 7 ? args[7] : "";

            Form form;
            if (mode == "backdrop")
            {
                form = new BackdropForm(x, y, w, h);
            }
            else if (mode == "friends")
            {
                form = new ChatForm("Friends Chat", false, x, y, w, h, scale, extra);
            }
            else if (mode == "team")
            {
                form = new ChatForm("Team Chat", true, x, y, w, h, scale, extra);
            }
            else if (mode == "media")
            {
                form = new MediaCardForm(x, y, w, h, scale, extra, extra2);
            }
            else
            {
                throw new ArgumentException("Unknown stage mode: " + mode);
            }

            Application.Run(form);
        }

        internal static void WriteFileAtomic(string path, string content)
        {
            if (string.IsNullOrEmpty(path)) return;
            string tmp = path + ".tmp." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(tmp, content);
                if (File.Exists(path))
                {
                    File.Replace(tmp, path, null);
                }
                else
                {
                    File.Move(tmp, path);
                }
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); }
                catch { }
            }
        }
    }

    internal sealed class BackdropForm : Form
    {
        public BackdropForm(int x, int y, int w, int h)
        {
            Text = "ImageStash Demo Backdrop";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(x, y, w, h);
            ShowInTaskbar = false;
            DoubleBuffered = true;
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Rectangle r = ClientRectangle;
            if (r.Width <= 0 || r.Height <= 0) return;
            using (var brush = new LinearGradientBrush(
                r,
                Color.FromArgb(0xD8, 0xE6, 0xFB),
                Color.FromArgb(0xE9, 0xE2, 0xF7),
                35f))
            {
                e.Graphics.FillRectangle(brush, r);
            }
            // Subtle soft decorative glow blobs for a clean Windows 11 wallpaper feel.
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var g1 = new SolidBrush(Color.FromArgb(55, 0x5A, 0x8B, 0xFF)))
            {
                e.Graphics.FillEllipse(g1, -r.Width / 6, -r.Height / 4, r.Width * 2 / 3, r.Height * 2 / 3);
            }
            using (var g2 = new SolidBrush(Color.FromArgb(45, 0x9B, 0x6B, 0xFF)))
            {
                e.Graphics.FillEllipse(g2, r.Width / 2, r.Height / 3, r.Width * 2 / 3, r.Height * 2 / 3);
            }
        }
    }

    internal sealed class PasteTextBox : TextBox
    {
        public event EventHandler ImagePasted;
        public event EventHandler EnterPressed;

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Return)
            {
                EventHandler enter = EnterPressed;
                if (enter != null) enter(this, EventArgs.Empty);
                return true;
            }
            if (keyData == (Keys.Control | Keys.V) || keyData == (Keys.Shift | Keys.Insert))
            {
                if (HasClipboardImageOrFile())
                {
                    EventHandler handler = ImagePasted;
                    if (handler != null) handler(this, EventArgs.Empty);
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_PASTE = 0x0302;
            if (m.Msg == WM_PASTE && HasClipboardImageOrFile())
            {
                EventHandler handler = ImagePasted;
                if (handler != null) handler(this, EventArgs.Empty);
                return;
            }
            base.WndProc(ref m);
        }

        private static bool HasClipboardImageOrFile()
        {
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    var files = Clipboard.GetFileDropList();
                    if (files != null && files.Count > 0) return true;
                }
                if (Clipboard.ContainsImage()) return true;
            }
            catch
            {
                return false;
            }
            return false;
        }
    }

    internal sealed class ChatForm : Form
    {
        private readonly bool dark;
        private readonly double scale;
        private readonly string markerFile;
        private readonly Panel messagesPanel;
        private readonly PasteTextBox composer;
        private readonly Panel pastedCard;
        private readonly PictureBox pastedPicture;
        private readonly Label pastedStatus;
        private MemoryStream activeImageStream;
        private Image activeImage;
        private int pasteCount;
        private int nextMsgY;

        public ChatForm(string title, bool darkTheme, int x, int y, int w, int h, double scale, string markerFile)
        {
            this.dark = darkTheme;
            this.scale = scale;
            this.markerFile = markerFile ?? "";

            Text = title;
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(x, y, w, h);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            DoubleBuffered = true;
            BackColor = dark ? Color.FromArgb(0x1E, 0x22, 0x2B) : Color.FromArgb(0xF8, 0xFA, 0xFC);
            Font = new Font("Segoe UI", 10.5f);

            int sidebarWidth = dark ? U(168) : 0;
            int headerHeight = U(52);
            int composerBarHeight = U(58);
            int innerW = ClientSize.Width;
            int innerH = ClientSize.Height;

            if (dark)
            {
                var sidebar = new Panel
                {
                    Bounds = new Rectangle(0, 0, sidebarWidth, innerH),
                    BackColor = Color.FromArgb(0x15, 0x18, 0x20),
                };
                var brand = new Label
                {
                    Text = "Team Chat",
                    ForeColor = Color.White,
                    Font = new Font("Segoe UI", 11.5f, FontStyle.Bold),
                    Location = new Point(U(16), U(15)),
                    AutoSize = true,
                };
                sidebar.Controls.Add(brand);

                string[] channels = { "# releases", "# general", "# memes", "# design" };
                for (int i = 0; i < channels.Length; i++)
                {
                    bool active = i == 0;
                    var ch = new Label
                    {
                        Text = channels[i],
                        ForeColor = active ? Color.White : Color.FromArgb(0x8D, 0x96, 0xA8),
                        BackColor = active ? Color.FromArgb(0x2A, 0x32, 0x44) : Color.Transparent,
                        Font = new Font("Segoe UI", 10f, active ? FontStyle.Bold : FontStyle.Regular),
                        Bounds = new Rectangle(U(10), U(58) + i * U(34), sidebarWidth - U(20), U(28)),
                        TextAlign = ContentAlignment.MiddleLeft,
                        Padding = new Padding(U(10), 0, 0, 0),
                    };
                    sidebar.Controls.Add(ch);
                }
                Controls.Add(sidebar);
            }

            var header = new Panel
            {
                Bounds = new Rectangle(sidebarWidth, 0, innerW - sidebarWidth, headerHeight),
                BackColor = dark ? Color.FromArgb(0x24, 0x29, 0x35) : Color.White,
            };
            header.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var pen = new Pen(dark ? Color.FromArgb(0x32, 0x38, 0x47) : Color.FromArgb(0xE2, 0xE8, 0xF0)))
                {
                    e.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);
                }
            };

            if (!dark)
            {
                var avatar = new Label
                {
                    Text = "S",
                    ForeColor = Color.White,
                    BackColor = Color.FromArgb(0x2F, 0x6B, 0xFF),
                    Font = new Font("Segoe UI", 11f, FontStyle.Bold),
                    Bounds = new Rectangle(U(16), U(10), U(32), U(32)),
                    TextAlign = ContentAlignment.MiddleCenter,
                };
                avatar.Paint += delegate(object s, PaintEventArgs e)
                {
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    e.Graphics.Clear(Color.White);
                    using (var b = new SolidBrush(Color.FromArgb(0x2F, 0x6B, 0xFF)))
                    {
                        e.Graphics.FillEllipse(b, 0, 0, avatar.Width - 1, avatar.Height - 1);
                    }
                    TextRenderer.DrawText(e.Graphics, "S", avatar.Font, avatar.ClientRectangle, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                };
                header.Controls.Add(avatar);
            }

            var headerTitle = new Label
            {
                Text = dark ? "# releases" : "Sam",
                ForeColor = dark ? Color.White : Color.FromArgb(0x11, 0x18, 0x27),
                Font = new Font("Segoe UI", 11.5f, FontStyle.Bold),
                Location = new Point(dark ? U(18) : U(58), U(10)),
                AutoSize = true,
            };
            var headerSub = new Label
            {
                Text = dark ? "4 members online" : "Online",
                ForeColor = dark ? Color.FromArgb(0x8D, 0x96, 0xA8) : Color.FromArgb(0x16, 0xA3, 0x4A),
                Font = new Font("Segoe UI", 8.5f),
                Location = new Point(dark ? U(18) : U(58), U(31)),
                AutoSize = true,
            };
            header.Controls.Add(headerTitle);
            header.Controls.Add(headerSub);
            Controls.Add(header);

            messagesPanel = new Panel
            {
                Bounds = new Rectangle(sidebarWidth, headerHeight, innerW - sidebarWidth, innerH - headerHeight - composerBarHeight),
                BackColor = dark ? Color.FromArgb(0x1E, 0x22, 0x2B) : Color.FromArgb(0xF8, 0xFA, 0xFC),
            };
            Controls.Add(messagesPanel);

            nextMsgY = U(16);
            if (!dark)
            {
                nextMsgY = AddBubble("Sam", "Movie starts at 8, where are you?", false, nextMsgY);
            }
            else
            {
                nextMsgY = AddBubble("Alex", "v2.0 just shipped to prod!", false, nextMsgY);
                nextMsgY = AddBubble("Maya", "Nice!! How is it looking?", false, nextMsgY);
            }

            // Placeholder card that appears when a reaction image or GIF is pasted via Ctrl+V.
            int cardW = dark ? U(248) : U(216);
            int cardH = dark ? U(176) : U(148);
            pastedCard = new Panel
            {
                Bounds = new Rectangle(messagesPanel.Width - U(20) - cardW, nextMsgY + U(2), cardW, cardH),
                BackColor = dark ? Color.FromArgb(0x2B, 0x33, 0x46) : Color.FromArgb(0xDC, 0xEA, 0xFF),
                Padding = new Padding(U(6)),
                Visible = false,
            };
            pastedPicture = new PictureBox
            {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = dark ? Color.FromArgb(0x18, 0x1B, 0x23) : Color.White,
            };
            pastedCard.Controls.Add(pastedPicture);
            messagesPanel.Controls.Add(pastedCard);

            // Accessible status label lets UI Automation verify the paste deterministically.
            pastedStatus = new Label
            {
                Text = "",
                AccessibleName = "PastedCount:0",
                Bounds = new Rectangle(U(2), messagesPanel.Height - U(2), 1, 1),
            };
            messagesPanel.Controls.Add(pastedStatus);

            var composerBar = new Panel
            {
                Bounds = new Rectangle(sidebarWidth, innerH - composerBarHeight, innerW - sidebarWidth, composerBarHeight),
                BackColor = dark ? Color.FromArgb(0x24, 0x29, 0x35) : Color.White,
            };
            composerBar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var pen = new Pen(dark ? Color.FromArgb(0x32, 0x38, 0x47) : Color.FromArgb(0xE2, 0xE8, 0xF0)))
                {
                    e.Graphics.DrawLine(pen, 0, 0, composerBar.Width, 0);
                }
            };

            composer = new PasteTextBox
            {
                Text = "",
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 11.5f),
                BackColor = dark ? Color.FromArgb(0x2E, 0x34, 0x44) : Color.White,
                ForeColor = dark ? Color.White : Color.FromArgb(0x11, 0x18, 0x27),
                AccessibleName = "Message composer",
            };
            int boxH = composer.PreferredHeight;
            composer.SetBounds(U(16), (composerBarHeight - boxH) / 2, composerBar.Width - U(32), boxH);
            composer.ImagePasted += OnImagePasted;
            composer.EnterPressed += OnEnterPressed;
            composerBar.Controls.Add(composer);
            Controls.Add(composerBar);

            Shown += delegate
            {
                composer.Focus();
                composer.SelectionStart = composer.Text.Length;
                composer.SelectionLength = 0;
            };
        }

        private int U(double dips)
        {
            return (int)Math.Round(dips * scale);
        }

        private int AddBubble(string sender, string text, bool mine, int top)
        {
            var bubble = new Label
            {
                Text = dark && !mine ? sender + ":  " + text : text,
                AutoSize = true,
                Padding = new Padding(U(12), U(8), U(12), U(8)),
                BackColor = mine
                    ? Color.FromArgb(0x2F, 0x6B, 0xFF)
                    : (dark ? Color.FromArgb(0x2B, 0x30, 0x3C) : Color.FromArgb(0xE8, 0xEE, 0xF5)),
                ForeColor = mine || dark ? Color.White : Color.FromArgb(0x11, 0x18, 0x27),
                Font = new Font("Segoe UI", 10.5f),
            };
            messagesPanel.Controls.Add(bubble);
            int left = mine ? messagesPanel.Width - U(20) - bubble.PreferredWidth : U(20);
            bubble.Location = new Point(left, top);
            return top + bubble.PreferredHeight + U(12);
        }

        private void OnEnterPressed(object sender, EventArgs e)
        {
            string text = (composer.Text ?? "").Trim();
            if (text.Length == 0) return;
            nextMsgY = AddBubble("You", text, true, nextMsgY);
            composer.Text = "";
            messagesPanel.Refresh();
        }

        private void OnImagePasted(object sender, EventArgs e)
        {
            Image loaded = null;
            MemoryStream ownedStream = null;
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    var files = Clipboard.GetFileDropList();
                    if (files != null && files.Count > 0 && File.Exists(files[0]))
                    {
                        try
                        {
                            // Copy bytes into memory so WinForms never locks ImageStash's stash file on disk.
                            byte[] bytes = File.ReadAllBytes(files[0]);
                            ownedStream = new MemoryStream(bytes);
                            loaded = Image.FromStream(ownedStream);
                        }
                        catch
                        {
                            if (ownedStream != null) { ownedStream.Dispose(); ownedStream = null; }
                            loaded = null;
                        }
                    }
                }
                if (loaded == null && Clipboard.ContainsImage())
                {
                    loaded = Clipboard.GetImage();
                }
            }
            catch
            {
                if (ownedStream != null) ownedStream.Dispose();
                return;
            }

            if (loaded == null) return;

            pastedPicture.Image = null;
            if (activeImage != null) activeImage.Dispose();
            if (activeImageStream != null) activeImageStream.Dispose();

            activeImage = loaded;
            activeImageStream = ownedStream;
            pastedPicture.Image = activeImage;
            if (!pastedCard.Visible)
            {
                pastedCard.Location = new Point(messagesPanel.Width - U(20) - pastedCard.Width, nextMsgY + U(2));
                pastedCard.Visible = true;
                nextMsgY = pastedCard.Bottom + U(10);
            }
            pastedCard.BringToFront();

            pasteCount++;
            pastedStatus.AccessibleName = "PastedCount:" + pasteCount.ToString(CultureInfo.InvariantCulture);
            pastedCard.Refresh();
            if (!string.IsNullOrEmpty(markerFile))
            {
                StageApp.WriteFileAtomic(markerFile, pasteCount.ToString(CultureInfo.InvariantCulture));
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (activeImage != null) activeImage.Dispose();
                if (activeImageStream != null) activeImageStream.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class MediaCardForm : Form
    {
        private readonly double scale;
        private readonly RocketClipPanel clipPanel;
        private readonly PictureBox photoBox;
        private readonly MemoryStream photoStream;
        private readonly Image photo;

        public MediaCardForm(int x, int y, int w, int h, double scale, string photoPath, string rectsFile)
        {
            this.scale = scale;

            Text = "Reaction Feed";
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(x, y, w, h);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            DoubleBuffered = true;
            BackColor = Color.FromArgb(0xF4, 0xF6, 0xFA);
            Font = new Font("Segoe UI", 10f);

            int innerW = ClientSize.Width;
            int innerH = ClientSize.Height;

            var topBar = new Panel
            {
                Bounds = new Rectangle(0, 0, innerW, U(48)),
                BackColor = Color.White,
            };
            var urlPill = new Label
            {
                Text = "  reactions.local / trending",
                ForeColor = Color.FromArgb(0x47, 0x55, 0x69),
                BackColor = Color.FromArgb(0xF1, 0xF5, 0xF9),
                Font = new Font("Segoe UI", 9.5f),
                Bounds = new Rectangle(U(18), U(10), innerW - U(36), U(28)),
                TextAlign = ContentAlignment.MiddleLeft,
            };
            topBar.Controls.Add(urlPill);
            Controls.Add(topBar);

            int margin = U(22);
            int gap = U(22);
            int cardTop = U(66);
            int cardW = (innerW - margin * 2 - gap) / 2;
            int cardH = innerH - cardTop - margin;

            var leftCard = MakeCard(margin, cardTop, cardW, cardH, "Trending photo");
            if (!string.IsNullOrEmpty(photoPath) && File.Exists(photoPath))
            {
                byte[] bytes = File.ReadAllBytes(photoPath);
                photoStream = new MemoryStream(bytes);
                photo = Image.FromStream(photoStream);
            }
            photoBox = new PictureBox
            {
                Bounds = new Rectangle(U(12), U(42), cardW - U(24), cardH - U(54)),
                SizeMode = PictureBoxSizeMode.Zoom,
                Image = photo,
                BackColor = Color.FromArgb(0xE2, 0xE8, 0xF0),
                AccessibleName = "DemoPhotoTarget",
            };
            leftCard.Controls.Add(photoBox);
            Controls.Add(leftCard);

            var rightCard = MakeCard(margin + cardW + gap, cardTop, cardW, cardH, "Live clip  (playing)");
            clipPanel = new RocketClipPanel(scale)
            {
                Bounds = new Rectangle(U(12), U(42), cardW - U(24), cardH - U(54)),
                AccessibleName = "DemoClipTarget",
            };
            rightCard.Controls.Add(clipPanel);
            Controls.Add(rightCard);

            if (!string.IsNullOrEmpty(rectsFile))
            {
                Shown += delegate
                {
                    Point p0 = photoBox.PointToScreen(new Point(0, 0));
                    Point c0 = clipPanel.PointToScreen(new Point(0, 0));
                    string line = string.Format(
                        CultureInfo.InvariantCulture,
                        "{0},{1},{2},{3}|{4},{5},{6},{7}",
                        p0.X, p0.Y, p0.X + photoBox.Width, p0.Y + photoBox.Height,
                        c0.X, c0.Y, c0.X + clipPanel.Width, c0.Y + clipPanel.Height);
                    StageApp.WriteFileAtomic(rectsFile, line);
                };
            }
        }

        private Panel MakeCard(int x, int y, int w, int h, string heading)
        {
            var card = new Panel
            {
                Bounds = new Rectangle(x, y, w, h),
                BackColor = Color.White,
            };
            var lbl = new Label
            {
                Text = heading,
                ForeColor = Color.FromArgb(0x1E, 0x29, 0x3B),
                Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                Location = new Point(U(14), U(12)),
                AutoSize = true,
            };
            card.Controls.Add(lbl);
            return card;
        }

        private int U(double dips)
        {
            return (int)Math.Round(dips * scale);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (photo != null) photo.Dispose();
                if (photoStream != null) photoStream.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class RocketClipPanel : Panel
    {
        private readonly double scale;
        private readonly Timer timer;
        private int tick;

        public RocketClipPanel(double scale)
        {
            this.scale = scale;
            DoubleBuffered = true;
            BackColor = Color.FromArgb(0x13, 0x1A, 0x35);
            timer = new Timer { Interval = 33 };
            timer.Tick += delegate
            {
                tick = (tick + 1) % 120;
                Invalidate();
            };
            timer.Start();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            if (w <= 0 || h <= 0) return;

            using (var bg = new LinearGradientBrush(ClientRectangle, Color.FromArgb(0x11, 0x18, 0x33), Color.FromArgb(0x23, 0x2B, 0x58), 90f))
            {
                g.FillRectangle(bg, ClientRectangle);
            }

            // Twinkling drifting starfield.
            int[] starX = { 12, 24, 38, 63, 78, 88, 17, 47, 71, 91, 31, 56 };
            int[] starY = { 14, 42, 22, 18, 35, 62, 74, 58, 82, 24, 88, 70 };
            for (int i = 0; i < starX.Length; i++)
            {
                int sx = (starX[i] * w) / 100;
                int sy = ((starY[i] * h) / 100 + tick * 3) % h;
                int alpha = 130 + (int)(110 * Math.Sin((tick * 0.25) + i));
                int sz = (i % 3 == 0) ? Math.Max(3, (int)(4 * scale)) : Math.Max(2, (int)(2.5 * scale));
                using (var sb = new SolidBrush(Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF)))
                {
                    g.FillEllipse(sb, sx, sy, sz, sz);
                }
            }

            // Smooth bobbing + thrust oscillation for lively GIF motion.
            double phase = tick * (2.0 * Math.PI / 30.0);
            float cx = w * 0.5f + (float)(Math.Sin(phase * 0.5) * 10.0 * scale);
            float cy = h * 0.48f + (float)(Math.Cos(phase) * 14.0 * scale);
            float s = Math.Min(w, h) / 220f;

            // Speed lines passing behind the rocket.
            using (var linePen = new Pen(Color.FromArgb(70, 0x7A, 0xA8, 0xFF), Math.Max(1.5f, 2f * s)))
            {
                for (int i = 0; i < 4; i++)
                {
                    float lx = w * (0.2f + i * 0.2f);
                    float ly = ((tick * 11 + i * 75) % (h + 60)) - 30;
                    g.DrawLine(linePen, lx, ly, lx, ly + 36 * s);
                }
            }

            // Animated rocket exhaust flame.
            float flameLen = (48f + (float)(Math.Sin(phase * 3.0) * 16f)) * s;
            PointF[] outerFlame =
            {
                new PointF(cx - 16 * s, cy + 44 * s),
                new PointF(cx + 16 * s, cy + 44 * s),
                new PointF(cx, cy + 44 * s + flameLen),
            };
            using (var fb = new SolidBrush(Color.FromArgb(0xFF, 0x6B, 0x2C)))
            {
                g.FillPolygon(fb, outerFlame);
            }
            PointF[] innerFlame =
            {
                new PointF(cx - 8 * s, cy + 44 * s),
                new PointF(cx + 8 * s, cy + 44 * s),
                new PointF(cx, cy + 44 * s + flameLen * 0.65f),
            };
            using (var ib = new SolidBrush(Color.FromArgb(0xFF, 0xDF, 0x4D)))
            {
                g.FillPolygon(ib, innerFlame);
            }

            // Rocket fins.
            PointF[] leftFin =
            {
                new PointF(cx - 22 * s, cy + 16 * s),
                new PointF(cx - 44 * s, cy + 46 * s),
                new PointF(cx - 20 * s, cy + 44 * s),
            };
            PointF[] rightFin =
            {
                new PointF(cx + 22 * s, cy + 16 * s),
                new PointF(cx + 44 * s, cy + 46 * s),
                new PointF(cx + 20 * s, cy + 44 * s),
            };
            using (var finBrush = new SolidBrush(Color.FromArgb(0xE5, 0x48, 0x4D)))
            {
                g.FillPolygon(finBrush, leftFin);
                g.FillPolygon(finBrush, rightFin);
            }

            // Rocket hull.
            using (var path = new GraphicsPath())
            {
                path.AddBezier(
                    new PointF(cx, cy - 64 * s),
                    new PointF(cx + 30 * s, cy - 30 * s),
                    new PointF(cx + 28 * s, cy + 16 * s),
                    new PointF(cx + 20 * s, cy + 44 * s));
                path.AddLine(new PointF(cx + 20 * s, cy + 44 * s), new PointF(cx - 20 * s, cy + 44 * s));
                path.AddBezier(
                    new PointF(cx - 20 * s, cy + 44 * s),
                    new PointF(cx - 28 * s, cy + 16 * s),
                    new PointF(cx - 30 * s, cy - 30 * s),
                    new PointF(cx, cy - 64 * s));
                using (var hullBrush = new SolidBrush(Color.FromArgb(0xF8, 0xFA, 0xFC)))
                {
                    g.FillPath(hullBrush, path);
                }
            }

            // Nose cone accent & porthole window.
            using (var portRing = new SolidBrush(Color.FromArgb(0x2F, 0x6B, 0xFF)))
            using (var portGlass = new SolidBrush(Color.FromArgb(0x93, 0xC5, 0xFD)))
            {
                g.FillEllipse(portRing, cx - 14 * s, cy - 22 * s, 28 * s, 28 * s);
                g.FillEllipse(portGlass, cx - 9 * s, cy - 17 * s, 18 * s, 18 * s);
            }

            // Colorful orbiting celebration confetti dots.
            Color[] confetti =
            {
                Color.FromArgb(0xFF, 0xD4, 0x3B),
                Color.FromArgb(0x4D, 0xAB, 0xF7),
                Color.FromArgb(0x69, 0xDB, 0x7C),
                Color.FromArgb(0xFF, 0x87, 0x87),
            };
            for (int i = 0; i < 8; i++)
            {
                double ang = phase * 0.75 + i * (Math.PI / 4.0);
                float rad = (76f + 10f * (float)Math.Sin(phase + i)) * s;
                float px = cx + (float)Math.Cos(ang) * rad;
                float py = cy + (float)Math.Sin(ang) * rad * 0.65f;
                using (var cb = new SolidBrush(confetti[i % confetti.Length]))
                {
                    g.FillEllipse(cb, px - 4 * s, py - 4 * s, 8 * s, 8 * s);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }
}
