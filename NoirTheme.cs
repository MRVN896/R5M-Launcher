using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace R5M
{
    internal static class NoirPalette
    {
        internal static readonly Color Bg = Color.FromArgb(0, 0, 0);
        internal static readonly Color GlassWindowBg = Color.FromArgb(13, 13, 13);
        internal static readonly Color GlassHeaderBg = Color.FromArgb(15, 15, 15);
        internal static readonly Color GlassFooterBg = Color.FromArgb(10, 10, 10);
        internal static readonly Color GlassBorder = Color.FromArgb(38, 38, 38);
        internal static readonly Color GlassTopRim = Color.FromArgb(42, 255, 255, 255);
        internal static readonly Color RowHoverBg = Color.FromArgb(22, 22, 22);
        internal static readonly Color RowSelectedBg = Color.FromArgb(28, 28, 28);
        internal static readonly Color DockBg = Color.FromArgb(16, 16, 16);
        internal static readonly Color DockBorder = Color.FromArgb(44, 44, 44);
        internal static readonly Color KeycapBg = Color.FromArgb(20, 20, 20);
        internal static readonly Color KeycapBorder = Color.FromArgb(48, 48, 48);

        internal static readonly Color PanelBg = Color.FromArgb(17, 17, 17);
        internal static readonly Color PanelHover = Color.FromArgb(24, 24, 24);
        internal static readonly Color DrawerBg = Color.FromArgb(7, 7, 7);
        internal static readonly Color InputBg = Color.FromArgb(8, 8, 8);
        internal static readonly Color TrackBg = Color.FromArgb(30, 30, 30);

        internal static readonly Color Ink = Color.FromArgb(255, 255, 255);
        internal static readonly Color InkBody = Color.FromArgb(240, 240, 240);
        internal static readonly Color InkSecondary = Color.FromArgb(138, 138, 138);
        internal static readonly Color InkMuted = Color.FromArgb(88, 88, 88);

        internal static readonly Color Divider = Color.FromArgb(24, 24, 24);
        internal static readonly Color CardBorder = Color.FromArgb(30, 30, 30);
        internal static readonly Color CardBorderHover = Color.FromArgb(58, 58, 58);
        internal static readonly Color InputBorder = Color.FromArgb(40, 40, 40);
        internal static readonly Color InputBorderHover = Color.FromArgb(74, 74, 74);

        internal static readonly Color CtaBg = Color.FromArgb(255, 255, 255);
        internal static readonly Color CtaBgHover = Color.FromArgb(228, 228, 228);
        internal static readonly Color CtaBgDisabled = Color.FromArgb(42, 42, 42);
        internal static readonly Color CtaInk = Color.FromArgb(0, 0, 0);
        internal static readonly Color CtaInkDisabled = Color.FromArgb(118, 118, 118);

        internal static readonly Color PillSoftBg = Color.FromArgb(22, 22, 22);
        internal static readonly Color PillSoftHover = Color.FromArgb(38, 38, 38);
        internal static readonly Color PillSoftBorder = Color.FromArgb(40, 40, 40);

        internal static readonly Color ErrorInk = Color.FromArgb(255, 107, 107);
        internal static readonly Color ErrorSurface = Color.FromArgb(26, 12, 12);
        internal static readonly Color ErrorBorder = Color.FromArgb(92, 34, 34);

        internal static readonly Color WarnInk = Color.FromArgb(245, 196, 81);
        internal static readonly Color WarnSurface = Color.FromArgb(24, 20, 10);
        internal static readonly Color WarnBorder = Color.FromArgb(84, 66, 26);

        internal static readonly Color ReadyDot = Color.FromArgb(74, 222, 128);
        internal static readonly Color WarnDot = Color.FromArgb(245, 196, 81);
        internal static readonly Color ErrorDot = Color.FromArgb(255, 107, 107);

        internal static Font Sans(float logicalPx, float dpiScale, FontStyle style = FontStyle.Regular)
        {
            float px = Math.Max(9f, logicalPx * dpiScale);
            return new Font("Microsoft YaHei UI", px, style, GraphicsUnit.Pixel);
        }

        internal static Font Mono(float logicalPx, float dpiScale, FontStyle style = FontStyle.Regular)
        {
            float px = Math.Max(9f, logicalPx * dpiScale);
            return new Font("Consolas", px, style, GraphicsUnit.Pixel);
        }

        internal static GraphicsPath RoundedRect(RectangleF bounds, float radius)
        {
            var path = new GraphicsPath();
            float r = Math.Max(0f, Math.Min(radius, Math.Min(bounds.Width, bounds.Height) * 0.5f));
            if (r < 0.5f)
            {
                path.AddRectangle(bounds);
                return path;
            }
            float d = r * 2f;
            path.AddArc(bounds.X, bounds.Y, d, d, 180f, 90f);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270f, 90f);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0f, 90f);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }
    }

    internal static class NoirWin32
    {
        internal const int WM_GETMINMAXINFO = 0x0024;
        internal const int WM_NCCALCSIZE = 0x0083;
        internal const int WM_NCHITTEST = 0x0084;
        internal const int WM_NCACTIVATE = 0x0086;
        internal const int WM_NCLBUTTONDOWN = 0x00A1;

        internal const int HTTRANSPARENT = -1;
        internal const int HTCLIENT = 1;
        internal const int HTCAPTION = 2;
        internal const int HTLEFT = 10;
        internal const int HTRIGHT = 11;
        internal const int HTTOP = 12;
        internal const int HTTOPLEFT = 13;
        internal const int HTTOPRIGHT = 14;
        internal const int HTBOTTOM = 15;
        internal const int HTBOTTOMLEFT = 16;
        internal const int HTBOTTOMRIGHT = 17;

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWA_CAPTION_COLOR = 35;
        private const int DWMWA_TEXT_COLOR = 36;
        private const int DWMWCP_ROUND = 2;

        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_FRAMECHANGED = 0x0020;
        private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

        [StructLayout(LayoutKind.Sequential)]
        internal struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct NCCALCSIZE_PARAMS
        {
            public RECT rgrc0;
            public RECT rgrc1;
            public RECT rgrc2;
            public IntPtr lppos;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MINMAXINFO
        {
            public POINT ptReserved;
            public POINT ptMaxSize;
            public POINT ptMaxPosition;
            public POINT ptMinTrackSize;
            public POINT ptMaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MARGINS
        {
            public int cxLeftWidth;
            public int cxRightWidth;
            public int cyTopHeight;
            public int cyBottomHeight;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string pszSubAppName, string pszSubIdList);

        internal static void ApplyDarkScrollbar(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try { SetWindowTheme(hwnd, "DarkMode_Explorer", null); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr hwndInsertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("user32.dll")]
        internal static extern bool IsZoomed(IntPtr hwnd);

        internal static void ApplyDarkTitleBar(IntPtr hwnd)
        {
            ApplyNoirChrome(hwnd, false);
        }

        internal static void ApplyNoirChrome(IntPtr hwnd, bool borderlessShadow)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                int one = 1;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref one, sizeof(int));
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref one, sizeof(int));
                int corner = DWMWCP_ROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
                int black = 0x00000000; // COLORREF 0x00BBGGRR
                int white = 0x00FFFFFF;
                int border = 0x00262626;
                DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref black, sizeof(int));
                DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref white, sizeof(int));
                DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref border, sizeof(int));
                if (borderlessShadow)
                {
                    var m = new MARGINS { cxLeftWidth = 0, cxRightWidth = 0, cyTopHeight = 1, cyBottomHeight = 0 };
                    DwmExtendFrameIntoClientArea(hwnd, ref m);
                    SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                }
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        internal static void DragWindow(Form form)
        {
            if (form == null || !form.IsHandleCreated) return;
            ReleaseCapture();
            SendMessage(form.Handle, WM_NCLBUTTONDOWN, new IntPtr(HTCAPTION), IntPtr.Zero);
        }

        internal static void ToggleMaximize(Form form)
        {
            if (form == null) return;
            form.WindowState = form.WindowState == FormWindowState.Maximized
                ? FormWindowState.Normal
                : FormWindowState.Maximized;
        }

        internal static bool TryGetMonitorWorkRect(IntPtr hwnd, out RECT rcMonitor, out RECT rcWork)
        {
            rcMonitor = new RECT();
            rcWork = new RECT();
            if (hwnd == IntPtr.Zero) return false;
            IntPtr hMon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (hMon == IntPtr.Zero) return false;
            var mi = new MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
            if (!GetMonitorInfo(hMon, ref mi)) return false;
            rcMonitor = mi.rcMonitor;
            rcWork = mi.rcWork;
            return true;
        }

        internal static int HitTestBorder(Form form, Point screenPt, int borderPx)
        {
            if (form == null || form.WindowState == FormWindowState.Maximized) return HTCLIENT;
            Rectangle r = form.Bounds;
            bool left = screenPt.X >= r.Left && screenPt.X < r.Left + borderPx;
            bool right = screenPt.X <= r.Right && screenPt.X > r.Right - borderPx;
            bool top = screenPt.Y >= r.Top && screenPt.Y < r.Top + borderPx;
            bool bottom = screenPt.Y <= r.Bottom && screenPt.Y > r.Bottom - borderPx;

            if (top && left) return HTTOPLEFT;
            if (top && right) return HTTOPRIGHT;
            if (bottom && left) return HTBOTTOMLEFT;
            if (bottom && right) return HTBOTTOMRIGHT;
            if (left) return HTLEFT;
            if (right) return HTRIGHT;
            if (top) return HTTOP;
            if (bottom) return HTBOTTOM;
            return HTCLIENT;
        }

        internal static Point ScreenPointFromLParam(IntPtr lParam)
        {
            int raw = unchecked((int)lParam.ToInt64());
            int x = (short)(raw & 0xFFFF);
            int y = (short)((raw >> 16) & 0xFFFF);
            return new Point(x, y);
        }

        internal static float QueryDpiScale(Control control)
        {
            string overrideRaw = Environment.GetEnvironmentVariable("R5M_TEST_DPI_SCALE");
            if (!String.IsNullOrWhiteSpace(overrideRaw))
            {
                float parsed;
                if (Single.TryParse(overrideRaw.Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out parsed) &&
                    parsed >= 0.75f && parsed <= 3.0f)
                {
                    return parsed;
                }
            }
            if (control != null && control.IsHandleCreated)
            {
                try
                {
                    uint dpi = GetDpiForWindow(control.Handle);
                    if (dpi >= 72 && dpi <= 384)
                        return dpi / 96f;
                }
                catch (EntryPointNotFoundException) { }
                catch (DllNotFoundException) { }
            }
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
            {
                return Math.Max(1.0f, g.DpiX / 96f);
            }
        }
    }

    internal interface INoirBackdropHost
    {
        void PaintBackdropSlice(Graphics g, Control child);
    }

    /// <summary>
    /// Renders the exact r5mrvn.com Noir Dark Fluted Glass Refraction + 14-Node Viscous Cursor Fluid Wake
    /// directly onto the launcher's top hero band at locked smooth framerate (auto-pauses when inactive).
    /// </summary>
    internal sealed class NoirFlutedHeader : Panel, INoirBackdropHost
    {
        private const int SwirlW = 160;
        private const int SwirlH = 56;
        private const int TrailCount = 14;

        private readonly float[] trailX = new float[TrailCount];
        private readonly float[] trailY = new float[TrailCount];
        private readonly float[] trailE = new float[TrailCount];
        private readonly float[] trailR = new float[TrailCount];
        private readonly float[] trailVx = new float[TrailCount];
        private readonly float[] trailVy = new float[TrailCount];
        private readonly float[] swirlField = new float[SwirlW * SwirlH];
        private readonly float[] shearField = new float[SwirlW * SwirlH];
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Timer ticker = new Timer { Interval = 33 };

        private Bitmap frameBmp;
        private int[] pixelBuf;
        private int bmpW, bmpH;
        private float dpiScale = 1.0f;
        private int trailHead;
        private float curX = 0.36f, curY = 0.62f, targetX = 0.36f, targetY = 0.62f;
        private float prevX = 0.36f, prevY = 0.62f, velX, velY;
        private float active, activeTarget;
        private double lastTimeSec;
        private double lastStampSec;
        private float lastStampX = 0.36f, lastStampY = 0.62f;
        private bool windowActive = true;
        private int chromeDividerX = -1;
        private int chromeDividerTop;
        private int chromeDividerHeight;
        private bool centeredHeroVignette = true;

        internal NoirFlutedHeader()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = NoirPalette.Bg;
            ticker.Tick += delegate { StepAndRender(); };
        }

        internal bool CenteredHeroVignette
        {
            get { return centeredHeroVignette; }
            set { if (centeredHeroVignette != value) { centeredHeroVignette = value; Invalidate(true); } }
        }

        internal void SetChromeDivider(int x, int top, int height)
        {
            if (chromeDividerX != x || chromeDividerTop != top || chromeDividerHeight != height)
            {
                chromeDividerX = x;
                chromeDividerTop = top;
                chromeDividerHeight = height;
                Invalidate();
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NoirWin32.WM_NCHITTEST)
            {
                Form hostForm = FindForm();
                int borderPx = Math.Max(5, (int)Math.Round(6f * dpiScale));
                if (hostForm != null && NoirWin32.HitTestBorder(hostForm, NoirWin32.ScreenPointFromLParam(m.LParam), borderPx) != NoirWin32.HTCLIENT)
                {
                    m.Result = new IntPtr(NoirWin32.HTTRANSPARENT);
                    return;
                }
            }
            base.WndProc(ref m);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                if (e.Clicks >= 2)
                    NoirWin32.ToggleMaximize(FindForm());
                else
                    NoirWin32.DragWindow(FindForm());
            }
        }

        internal float DpiScale
        {
            get { return dpiScale; }
            set
            {
                dpiScale = Math.Max(1.0f, value);
                RenderFrame(0.016f);
                Invalidate(true);
            }
        }

        internal void SetWindowActive(bool isActive)
        {
            windowActive = isActive;
            if (isActive && !DesignMode && IsHandleCreated && Visible)
                ticker.Start();
            else
                ticker.Stop();
        }

        internal void NotifyPointer(Point clientInHeader, bool insideBand)
        {
            if (Width <= 0 || Height <= 0) return;
            if (insideBand)
            {
                float nx = Clamp((float)clientInHeader.X / Width, -0.05f, 1.05f);
                float ny = Clamp(1.0f - (float)clientInHeader.Y / Height, -0.05f, 1.05f);
                double now = clock.Elapsed.TotalSeconds;
                bool wasInactive = activeTarget < 0.5f;
                targetX = nx;
                targetY = ny;
                activeTarget = 1.0f;
                if (wasInactive)
                {
                    curX = prevX = lastStampX = nx;
                    curY = prevY = lastStampY = ny;
                    lastStampSec = now;
                    PushTrail(nx, ny, 0f, 0f, 0.58f);
                }
                else
                {
                    float dx = nx - lastStampX;
                    float dy = ny - lastStampY;
                    float dist = (float)Math.Sqrt(dx * dx + dy * dy);
                    double elapsed = Math.Max(0.010, now - lastStampSec);
                    if (dist > 0.012f || elapsed > 0.040)
                    {
                        float vx = Clamp((float)(dx / elapsed), -2.4f, 2.4f);
                        float vy = Clamp((float)(dy / elapsed), -2.4f, 2.4f);
                        float spd = (float)Math.Sqrt(vx * vx + vy * vy);
                        PushTrail(nx, ny, vx, vy, Math.Min(1.0f, 0.42f + spd * 0.42f));
                        lastStampX = nx;
                        lastStampY = ny;
                        lastStampSec = now;
                    }
                }
            }
            else
            {
                activeTarget = 0f;
            }
        }

        private void PushTrail(float x, float y, float vx, float vy, float energy)
        {
            int idx = trailHead % TrailCount;
            trailHead = (trailHead + 1) % TrailCount;
            trailX[idx] = x;
            trailY[idx] = y;
            trailE[idx] = energy;
            trailR[idx] = 1.0f;
            trailVx[idx] = vx;
            trailVy[idx] = vy;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            lastTimeSec = clock.Elapsed.TotalSeconds;
            RenderFrame(0.016f);
            if (windowActive) ticker.Start();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (Width > 0 && Height > 0)
            {
                RenderFrame(0.001f);
                Invalidate(true);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            NotifyPointer(e.Location, true);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            activeTarget = 0f;
        }

        private void StepAndRender()
        {
            if (!Visible || Width <= 4 || Height <= 4) return;
            double now = clock.Elapsed.TotalSeconds;
            float dt = (float)Math.Min(0.05, Math.Max(0.004, now - lastTimeSec));
            lastTimeSec = now;
            RenderFrame(dt);
            Invalidate();
            foreach (Control child in Controls)
            {
                if (child.Visible && child.BackColor == Color.Transparent)
                    child.Invalidate();
            }
        }

        private void EnsureBuffer(int targetW, int targetH)
        {
            int rw = Math.Max(64, Math.Min(960, (targetW + 1) / 2));
            int rh = Math.Max(48, targetH);
            if (frameBmp != null && bmpW == rw && bmpH == rh) return;
            if (frameBmp != null) frameBmp.Dispose();
            bmpW = rw;
            bmpH = rh;
            frameBmp = new Bitmap(bmpW, bmpH, PixelFormat.Format32bppRgb);
            pixelBuf = new int[bmpW * bmpH];
        }

        private void RenderFrame(float dt)
        {
            if (Width <= 4 || Height <= 4) return;
            EnsureBuffer(Width, Height);

            float posK = 1f - (float)Math.Exp(-16f * dt);
            float actK = 1f - (float)Math.Exp(-8f * dt);
            prevX = curX;
            prevY = curY;
            curX += (targetX - curX) * posK;
            curY += (targetY - curY) * posK;
            active += (activeTarget - active) * actK;
            if (active < 0.001f && activeTarget == 0f) active = 0f;

            float instVx = (curX - prevX) / Math.Max(0.004f, dt);
            float instVy = (curY - prevY) / Math.Max(0.004f, dt);
            float velK = 1f - (float)Math.Exp(-12f * dt);
            velX += (instVx - velX) * velK;
            velY += (instVy - velY) * velK;
            float curSpd = Math.Min(1.0f, (float)Math.Sqrt(velX * velX + velY * velY) * 0.85f);

            float decayE = (float)Math.Exp(-1.55f * dt);
            float decayV = (float)Math.Exp(-2.8f * dt);
            for (int i = 0; i < TrailCount; i++)
            {
                float e = trailE[i];
                if (e > 0.002f)
                {
                    trailX[i] += trailVx[i] * dt * 0.18f;
                    trailY[i] += trailVy[i] * dt * 0.18f;
                    trailE[i] = e * decayE;
                    trailR[i] = Math.Min(1.85f, trailR[i] + dt * 0.55f);
                    trailVx[i] *= decayV;
                    trailVy[i] *= decayV;
                }
                else if (e != 0f)
                {
                    trailE[i] = 0f;
                }
            }

            float t = (float)clock.Elapsed.TotalSeconds + 4.2f;
            float aspect = (float)Width / Math.Max(1f, Height);
            float drift = t * 0.11f;

            // Pass 1: Evaluate low-frequency Obsidian Silk Swirl + Viscous Cursor Fluid Wake on SwirlW x SwirlH grid
            for (int sy = 0; sy < SwirlH; sy++)
            {
                float vUvY = 1.0f - (sy + 0.5f) / SwirlH; // 1 at top, 0 at bottom
                float stageFocus = (float)Math.Exp(-Math.Pow((vUvY - 0.58f) * 1.95f, 2.0)) * 0.76f + 0.24f;
                int rowOff = sy * SwirlW;
                for (int sx = 0; sx < SwirlW; sx++)
                {
                    float vUvX = (sx + 0.5f) / SwirlW;
                    float pIsoX = (vUvX - 0.5f) * aspect;
                    float pIsoY = vUvY;

                    float flowX = 0f, flowY = 0f;
                    float darkPocket = 0f;
                    float shear = 0f;

                    for (int i = 0; i < TrailCount; i++)
                    {
                        float e = trailE[i];
                        if (e <= 0.005f) continue;
                        float dx = pIsoX - (trailX[i] - 0.5f) * aspect;
                        float dy = pIsoY - trailY[i];
                        float r = 0.16f * trailR[i];
                        float dist2 = dx * dx + dy * dy;
                        if (dist2 > r * r * 6.5f) continue;
                        float g = (float)Math.Exp(-dist2 / Math.Max(r * r, 0.0015f)) * e;
                        flowX += (trailVx[i] * 0.065f + dx * 0.18f) * g;
                        flowY += (trailVy[i] * 0.065f + dy * 0.18f) * g;
                        float coreG = (float)Math.Exp(-dist2 / Math.Max(r * r * 0.38f, 0.0008f)) * e;
                        if (coreG * 0.85f > darkPocket) darkPocket = coreG * 0.85f;
                        float spd = (float)Math.Sqrt(trailVx[i] * trailVx[i] + trailVy[i] * trailVy[i]);
                        shear += (g - coreG * 0.7f) * Clamp(0.30f + spd * 0.55f, 0f, 1f) * 0.45f;
                    }

                    if (active > 0.004f)
                    {
                        float dx = pIsoX - (curX - 0.5f) * aspect;
                        float dy = pIsoY - curY;
                        float d2 = dx * dx + dy * dy;
                        if (d2 < 0.28f)
                        {
                            float softG = (float)Math.Exp(-d2 / 0.032f) * active;
                            float coreC = (float)Math.Exp(-d2 / 0.012f) * active * 0.72f;
                            if (coreC > darkPocket) darkPocket = coreC;
                            flowX += (velX * 0.035f + dx * 0.20f) * softG;
                            flowY += (velY * 0.035f + dy * 0.20f) * softG;
                            shear += (float)Math.Exp(-d2 / 0.060f) * (1f - (float)Math.Exp(-d2 / 0.014f)) * active * (0.16f + 0.34f * curSpd);
                        }
                    }

                    shear = Clamp(shear, 0f, 0.95f);

                    float px = (vUvX - 0.5f) * aspect * 0.56f - flowX;
                    float py = (vUvY - 0.50f) * 1.25f - flowY;

                    // Architectural obsidian silk waves (matched closely to r5mrvn.com Noir shader)
                    float qx = (float)Math.Sin(px * 1.65f + drift) * 0.48f + (float)Math.Cos(py * 2.15f - drift * 0.65f) * 0.38f;
                    float qy = (float)Math.Cos(px * 1.35f - drift * 0.72f + 1.4f) * 0.46f + (float)Math.Sin(py * 1.85f + drift * 0.52f) * 0.40f;
                    float rx = (float)Math.Sin((px + qx * 0.85f) * 2.1f + (py + qy * 0.65f) * 1.55f + drift * 0.85f) * 0.5f + 0.5f;
                    float ry = (float)Math.Sin((px - qy * 0.75f) * 1.35f - (py + qx * 0.70f) * 1.90f - drift * 0.50f) * 0.5f + 0.5f;
                    float fold = (float)Math.Sin(px * 0.95f + py * 1.45f + rx * 2.35f - ry * 1.45f) * 0.5f + 0.5f;
                    float silk = fold * 0.52f + (rx * 0.62f + ry * 0.38f) * 0.48f;

                    float graphite = SmoothStep(0.36f, 0.86f, silk);
                    float crest = (float)Math.Pow(SmoothStep(0.55f, 0.96f, silk), 1.85);
                    float lum = (graphite * 0.25f + crest * 0.28f) * stageFocus;
                    lum = lum * (1f - Clamp(darkPocket * 0.90f, 0f, 0.90f) * 0.92f);
                    lum += shear * (0.16f + 0.24f * graphite) * stageFocus;

                    swirlField[rowOff + sx] = Clamp(lum, 0f, 0.94f);
                    shearField[rowOff + sx] = shear;
                }
            }

            // Pass 2: Razor-sharp horizontal cylindrical-lens fluted glass refraction per scanline
            float flutePitch = 8.8f * dpiScale;
            for (int y = 0; y < bmpH; y++)
            {
                float vUvY = 1.0f - (y + 0.5f) / bmpH;
                float fadeBottom = SmoothStep(0.0f, 0.42f, vUvY);
                float fadeTop = SmoothStep(1.0f, 0.86f, vUvY) * 0.30f + 0.70f;
                float yMask = fadeBottom * fadeTop;

                float fluteCoord = y / flutePitch;
                float fluteIdx = (float)Math.Floor(fluteCoord);
                float cell = fluteCoord - fluteIdx;
                float rib = cell * 2.0f - 1.0f;
                float absRib = Math.Abs(rib);
                float nz = (float)Math.Sqrt(Math.Max(0.10f, 1.0f - rib * rib * 0.84f));
                float refractY = -rib * (1.0f - nz * 0.38f) * 0.054f;
                float refractX = (nz - 0.66f) * 0.008f * (float)Math.Sin(fluteIdx * 0.61f + 0.4f);

                float grooveAO = 0.72f + 0.28f * SmoothStep(0.0f, 0.38f, 1.0f - absRib);
                float upperShoulder = (float)Math.Exp(-Math.Pow((rib - 0.52f) * 3.8f, 2.0));
                float lowerRim = (float)Math.Exp(-Math.Pow((rib + 0.68f) * 4.6f, 2.0)) * 0.28f;
                float fresnel = (float)Math.Pow(1.0f - nz, 2.6) * 0.22f;

                float sampleV = Clamp(vUvY + refractY, 0f, 1f);
                float syF = (1.0f - sampleV) * (SwirlH - 1);
                int sy0 = (int)syF;
                int sy1 = Math.Min(SwirlH - 1, sy0 + 1);
                float fy = syF - sy0;
                int r0 = sy0 * SwirlW;
                int r1 = sy1 * SwirlW;
                int dstOff = y * bmpW;

                for (int x = 0; x < bmpW; x++)
                {
                    float vUvX = (x + 0.5f) / bmpW;
                    float fadeSides = 1.0f - SmoothStep(0.72f, 1.0f, Math.Abs(vUvX * 2.0f - 1.0f)) * 0.45f;
                    float mask = yMask * fadeSides;
                    if (mask <= 0.001f)
                    {
                        pixelBuf[dstOff + x] = unchecked((int)0xFF000000);
                        continue;
                    }

                    float sxF = Clamp(vUvX + refractX, 0f, 1f) * (SwirlW - 1);
                    int sx0 = (int)sxF;
                    int sx1 = Math.Min(SwirlW - 1, sx0 + 1);
                    float fx = sxF - sx0;

                    float l00 = swirlField[r0 + sx0];
                    float l10 = swirlField[r0 + sx1];
                    float l01 = swirlField[r1 + sx0];
                    float l11 = swirlField[r1 + sx1];
                    float monoLum = (l00 + (l10 - l00) * fx) * (1f - fy) + (l01 + (l11 - l01) * fx) * fy;
                    float sh = shearField[r0 + sx0];

                    float spec = (upperShoulder + lowerRim) * (monoLum * 0.72f + sh * 0.26f);
                    float val = (monoLum * grooveAO + spec + fresnel * monoLum) * mask;
                    val = Math.Max(0f, val - 0.006f);
                    val = (float)Math.Pow(Clamp(val * 1.12f, 0f, 1f), 1.10);

                    int c = (int)(val * 255f + 0.5f);
                    if (c < 0) c = 0;
                    else if (c > 255) c = 255;
                    pixelBuf[dstOff + x] = unchecked((int)(0xFF000000 | ((uint)c << 16) | ((uint)c << 8) | (uint)c));
                }
            }

            BitmapData bd = frameBmp.LockBits(new Rectangle(0, 0, bmpW, bmpH), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            try { Marshal.Copy(pixelBuf, 0, bd.Scan0, pixelBuf.Length); }
            finally { frameBmp.UnlockBits(bd); }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // Fully painted by OnPaint; avoid white/grey erase flicker.
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            PaintBackdropRegion(e.Graphics, Point.Empty);
            if (chromeDividerX > 0 && chromeDividerHeight > 2)
            {
                using (var pen = new Pen(Color.FromArgb(44, 255, 255, 255), 1f))
                    e.Graphics.DrawLine(pen, chromeDividerX, chromeDividerTop, chromeDividerX, chromeDividerTop + chromeDividerHeight);
            }
        }

        public void PaintBackdropSlice(Graphics g, Control child)
        {
            PaintBackdropRegion(g, GetOffsetInHeader(child));
        }

        private void PaintBackdropRegion(Graphics g, Point offset)
        {
            g.Clear(NoirPalette.Bg);
            if (frameBmp == null || Width <= 0 || Height <= 0)
                return;
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            Rectangle dest = new Rectangle(-offset.X, -offset.Y, Width, Height);
            using (var attrs = new ImageAttributes())
            {
                attrs.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(frameBmp, dest, 0, 0, bmpW, bmpH, GraphicsUnit.Pixel, attrs);
            }

            // Subtle obsidian top chrome scrim & 1px optical glass highlight along the top edge
            int scrimH = Math.Max(32, (int)Math.Round(52f * dpiScale));
            Rectangle scrimRect = new Rectangle(-offset.X, -offset.Y, Width, scrimH);
            using (var scrim = new LinearGradientBrush(scrimRect, Color.FromArgb(132, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), LinearGradientMode.Vertical))
                g.FillRectangle(scrim, scrimRect);

            // Soft centered obsidian readability vignette behind the xAI centered hero stage
            if (centeredHeroVignette && Height > (int)Math.Round(100f * dpiScale))
            {
                int vigW = Math.Min(Width, (int)Math.Round(660f * dpiScale));
                int vigH = Math.Max(40, Height - (int)Math.Round(30f * dpiScale));
                int vigX = (Width - vigW) / 2 - offset.X;
                int vigY = (int)Math.Round(24f * dpiScale) - offset.Y;
                using (var gp = new GraphicsPath())
                {
                    gp.AddEllipse(vigX, vigY, vigW, vigH);
                    using (var pgb = new PathGradientBrush(gp))
                    {
                        pgb.CenterColor = Color.FromArgb(135, 0, 0, 0);
                        pgb.SurroundColors = new Color[] { Color.FromArgb(0, 0, 0, 0) };
                        g.FillPath(pgb, gp);
                    }
                }
            }

            using (var topHighlight = new Pen(Color.FromArgb(26, 255, 255, 255), 1f))
                g.DrawLine(topHighlight, -offset.X, -offset.Y, Width - offset.X, -offset.Y);
        }

        private Point GetOffsetInHeader(Control child)
        {
            int ox = 0, oy = 0;
            Control cur = child;
            while (cur != null && cur != this)
            {
                ox += cur.Left;
                oy += cur.Top;
                cur = cur.Parent;
            }
            return new Point(ox, oy);
        }

        private static float Clamp(float v, float min, float max)
        {
            return v < min ? min : (v > max ? max : v);
        }

        private static float SmoothStep(float e0, float e1, float x)
        {
            float t = Clamp((x - e0) / (e1 - e0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ticker.Stop();
                ticker.Dispose();
                if (frameBmp != null) { frameBmp.Dispose(); frameBmp = null; }
            }
            base.Dispose(disposing);
        }
    }

    internal enum NoirButtonKind
    {
        Primary,
        Soft,
        Ghost,
        Danger,
        Nav,
        NavActive
    }

    internal sealed class NoirPillButton : Control
    {
        private NoirButtonKind kind = NoirButtonKind.Soft;
        private bool hovered;
        private bool pressed;
        private float dpiScale = 1.0f;

        internal NoirPillButton(string text, NoirButtonKind buttonKind)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
            Text = text;
            AccessibleName = text;
            kind = buttonKind;
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        internal NoirButtonKind Kind
        {
            get { return kind; }
            set { if (kind != value) { kind = value; Invalidate(); } }
        }

        internal float DpiScale
        {
            get { return dpiScale; }
            set { dpiScale = Math.Max(1.0f, value); Invalidate(); }
        }

        internal void PerformClick()
        {
            if (Enabled && Visible) OnClick(EventArgs.Empty);
        }

        internal int MeasureIdealWidth(int minLogicalWidth = 76, int padXLogical = 18)
        {
            Size sz = TextRenderer.MeasureText(Text ?? String.Empty, Font, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            int pad = (int)Math.Round(padXLogical * 2f * dpiScale);
            return Math.Max((int)Math.Round(minLogicalWidth * dpiScale), sz.Width + pad);
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            AccessibleName = Text;
            Invalidate();
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            if (!Enabled) { hovered = false; pressed = false; }
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); if (Enabled) { hovered = true; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (Enabled && e.Button == MouseButtons.Left) { pressed = true; Focus(); Invalidate(); }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (pressed) { pressed = false; Invalidate(); }
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter))
            {
                e.Handled = true;
                OnClick(EventArgs.Empty);
            }
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaintBackground(PaintEventArgs pevent)
        {
            var host = FindBackdropHost(this);
            if (host != null)
            {
                host.PaintBackdropSlice(pevent.Graphics, this);
                return;
            }
            Color bg = Parent != null && Parent.BackColor != Color.Transparent ? Parent.BackColor : NoirPalette.Bg;
            using (var b = new SolidBrush(bg))
                pevent.Graphics.FillRectangle(b, ClientRectangle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            RectangleF rect = new RectangleF(1f, 1f, Math.Max(1f, Width - 2.5f), Math.Max(1f, Height - 2.5f));
            float radius = rect.Height * 0.5f;

            Color fill;
            Color fore;
            Color border = Color.Transparent;

            if (!Enabled)
            {
                if (kind == NoirButtonKind.Primary)
                {
                    fill = NoirPalette.CtaBgDisabled;
                    fore = NoirPalette.CtaInkDisabled;
                }
                else
                {
                    fill = Color.FromArgb(14, 14, 14);
                    fore = NoirPalette.InkMuted;
                    border = Color.FromArgb(24, 24, 24);
                }
            }
            else if (kind == NoirButtonKind.Primary)
            {
                fill = pressed ? Color.FromArgb(208, 208, 208) : (hovered ? NoirPalette.CtaBgHover : NoirPalette.CtaBg);
                fore = NoirPalette.CtaInk;
            }
            else if (kind == NoirButtonKind.Danger)
            {
                fill = hovered ? Color.FromArgb(46, 20, 20) : Color.FromArgb(30, 14, 14);
                fore = NoirPalette.ErrorInk;
                border = Color.FromArgb(90, 34, 34);
            }
            else if (kind == NoirButtonKind.NavActive)
            {
                fill = Color.FromArgb(210, 32, 32, 32);
                fore = NoirPalette.Ink;
                border = Color.FromArgb(50, 255, 255, 255);
            }
            else if (kind == NoirButtonKind.Nav)
            {
                fill = hovered ? Color.FromArgb(190, 28, 28, 28) : Color.FromArgb(135, 10, 10, 10);
                fore = hovered ? NoirPalette.Ink : Color.FromArgb(206, 206, 206);
                border = hovered ? Color.FromArgb(65, 255, 255, 255) : Color.FromArgb(26, 255, 255, 255);
            }
            else if (kind == NoirButtonKind.Ghost)
            {
                fill = hovered ? Color.FromArgb(170, 26, 26, 26) : Color.Transparent;
                fore = hovered ? NoirPalette.Ink : NoirPalette.InkSecondary;
            }
            else // Soft
            {
                fill = pressed ? Color.FromArgb(48, 48, 48) : (hovered ? NoirPalette.PillSoftHover : NoirPalette.PillSoftBg);
                fore = hovered ? NoirPalette.Ink : NoirPalette.InkBody;
                border = hovered ? Color.FromArgb(64, 64, 64) : NoirPalette.PillSoftBorder;
            }

            using (GraphicsPath path = NoirPalette.RoundedRect(rect, radius))
            {
                if (fill != Color.Transparent)
                {
                    using (var brush = new SolidBrush(fill))
                        g.FillPath(brush, path);
                }
                if (border != Color.Transparent)
                {
                    using (var pen = new Pen(border, 1f))
                        g.DrawPath(pen, path);
                }
                if (Focused && Enabled)
                {
                    using (var focusPen = new Pen(Color.FromArgb(180, 255, 255, 255), 1.4f))
                        g.DrawPath(focusPen, path);
                }
            }

            Rectangle textRect = new Rectangle(0, 0, Width, Height);
            TextRenderer.DrawText(g, Text ?? String.Empty, Font, textRect, fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }

        private static INoirBackdropHost FindBackdropHost(Control c)
        {
            Control p = c.Parent;
            while (p != null)
            {
                var host = p as INoirBackdropHost;
                if (host != null) return host;
                if (p.BackColor != Color.Transparent) return null;
                p = p.Parent;
            }
            return null;
        }
    }

    internal enum NoirCaptionButtonKind
    {
        Minimize,
        MaximizeRestore,
        Close
    }

    internal sealed class NoirCaptionButton : Control
    {
        private readonly NoirCaptionButtonKind kind;
        private bool hovered;
        private bool pressed;
        private bool isMaximized;
        private float dpiScale = 1.0f;

        internal NoirCaptionButton(NoirCaptionButtonKind buttonKind, string accessibleName)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            kind = buttonKind;
            Text = accessibleName;
            AccessibleName = accessibleName;
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            TabStop = false;
        }

        internal bool IsMaximized
        {
            get { return isMaximized; }
            set
            {
                if (isMaximized != value)
                {
                    isMaximized = value;
                    if (kind == NoirCaptionButtonKind.MaximizeRestore)
                    {
                        Text = isMaximized ? "还原" : "最大化";
                        AccessibleName = Text;
                    }
                    Invalidate();
                }
            }
        }

        internal float DpiScale
        {
            get { return dpiScale; }
            set { dpiScale = Math.Max(1.0f, value); Invalidate(); }
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (pressed) { pressed = false; Invalidate(); }
        }

        protected override void OnPaintBackground(PaintEventArgs pevent)
        {
            Control p = Parent;
            while (p != null)
            {
                var host = p as INoirBackdropHost;
                if (host != null) { host.PaintBackdropSlice(pevent.Graphics, this); return; }
                if (p.BackColor != Color.Transparent)
                {
                    using (var b = new SolidBrush(p.BackColor)) pevent.Graphics.FillRectangle(b, ClientRectangle);
                    return;
                }
                p = p.Parent;
            }
            pevent.Graphics.Clear(NoirPalette.Bg);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            RectangleF rect = new RectangleF(1f, 1f, Math.Max(2f, Width - 2.5f), Math.Max(2f, Height - 2.5f));
            float radius = 8f * dpiScale;

            if (hovered || pressed)
            {
                Color fill;
                Color border;
                if (kind == NoirCaptionButtonKind.Close)
                {
                    fill = pressed ? Color.FromArgb(235, 165, 28, 36) : Color.FromArgb(215, 198, 38, 46);
                    border = Color.FromArgb(90, 255, 140, 140);
                }
                else
                {
                    fill = pressed ? Color.FromArgb(210, 44, 44, 44) : Color.FromArgb(185, 32, 32, 32);
                    border = Color.FromArgb(52, 255, 255, 255);
                }
                using (GraphicsPath path = NoirPalette.RoundedRect(rect, radius))
                {
                    using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                    using (var p = new Pen(border, 1f)) g.DrawPath(p, path);
                }
            }

            Color glyphColor = (hovered || pressed) ? NoirPalette.Ink : Color.FromArgb(176, 176, 176);
            float stroke = Math.Max(1.2f, 1.25f * dpiScale);
            float cx = Width * 0.5f;
            float cy = Height * 0.5f;

            using (var pen = new Pen(glyphColor, stroke))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                if (kind == NoirCaptionButtonKind.Minimize)
                {
                    float halfW = 5.0f * dpiScale;
                    g.DrawLine(pen, cx - halfW, cy, cx + halfW, cy);
                }
                else if (kind == NoirCaptionButtonKind.MaximizeRestore)
                {
                    if (!isMaximized)
                    {
                        float s = 8.6f * dpiScale;
                        g.DrawRectangle(pen, cx - s * 0.5f, cy - s * 0.5f, s, s);
                    }
                    else
                    {
                        float s = 7.4f * dpiScale;
                        float shift = 2.2f * dpiScale;
                        float fx = cx - s * 0.5f - shift * 0.5f;
                        float fy = cy - s * 0.5f + shift * 0.5f;
                        g.DrawRectangle(pen, fx, fy, s, s);
                        float bx = fx + shift;
                        float by = fy - shift;
                        g.DrawLine(pen, bx, by, bx + s, by);
                        g.DrawLine(pen, bx + s, by, bx + s, by + s);
                        g.DrawLine(pen, bx, by, bx, by + shift);
                        g.DrawLine(pen, bx + s - shift, by + s, bx + s, by + s);
                    }
                }
                else
                {
                    float half = 4.6f * dpiScale;
                    g.DrawLine(pen, cx - half, cy - half, cx + half, cy + half);
                    g.DrawLine(pen, cx + half, cy - half, cx - half, cy + half);
                }
            }
        }
    }

    internal sealed class NoirBrandMark : Control
    {
        private Bitmap iconBitmap;
        private float dpiScale = 1.0f;

        internal NoirBrandMark(Icon icon)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            TabStop = false;
            if (icon != null)
            {
                try { iconBitmap = icon.ToBitmap(); }
                catch (ArgumentException) { iconBitmap = null; }
            }
        }

        internal float DpiScale
        {
            get { return dpiScale; }
            set { dpiScale = Math.Max(1.0f, value); Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                if (e.Clicks >= 2) NoirWin32.ToggleMaximize(FindForm());
                else NoirWin32.DragWindow(FindForm());
            }
        }

        protected override void OnPaintBackground(PaintEventArgs pevent)
        {
            Control p = Parent;
            while (p != null)
            {
                var host = p as INoirBackdropHost;
                if (host != null) { host.PaintBackdropSlice(pevent.Graphics, this); return; }
                if (p.BackColor != Color.Transparent)
                {
                    using (var b = new SolidBrush(p.BackColor)) pevent.Graphics.FillRectangle(b, ClientRectangle);
                    return;
                }
                p = p.Parent;
            }
            pevent.Graphics.Clear(NoirPalette.Bg);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;

            int side = Math.Max(14, Math.Min(Width, Height) - (int)Math.Round(2f * dpiScale));
            int x = (Width - side) / 2;
            int y = (Height - side) / 2;
            RectangleF rect = new RectangleF(x, y, side, side);

            if (iconBitmap != null)
            {
                using (GraphicsPath clip = NoirPalette.RoundedRect(rect, 4.5f * dpiScale))
                {
                    Region prev = g.Clip;
                    g.SetClip(clip, CombineMode.Intersect);
                    g.DrawImage(iconBitmap, rect);
                    g.Clip = prev;
                    using (var pen = new Pen(Color.FromArgb(46, 255, 255, 255), 1f))
                        g.DrawPath(pen, clip);
                }
            }
            else
            {
                using (GraphicsPath path = NoirPalette.RoundedRect(rect, 4.5f * dpiScale))
                using (var b = new SolidBrush(NoirPalette.Ink))
                    g.FillPath(b, path);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && iconBitmap != null)
            {
                iconBitmap.Dispose();
                iconBitmap = null;
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class NoirTransparentLabel : Control
    {
        private ContentAlignment alignment = ContentAlignment.MiddleLeft;
        private bool endEllipsis = true;
        private bool multiLine;
        private bool dragWindowOnMouseDown;

        internal NoirTransparentLabel(string text, Color fore)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            Text = text;
            ForeColor = fore;
            BackColor = Color.Transparent;
            TabStop = false;
        }

        internal bool DragWindowOnMouseDown
        {
            get { return dragWindowOnMouseDown; }
            set { dragWindowOnMouseDown = value; }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (dragWindowOnMouseDown && e.Button == MouseButtons.Left)
            {
                if (e.Clicks >= 2) NoirWin32.ToggleMaximize(FindForm());
                else NoirWin32.DragWindow(FindForm());
            }
        }

        internal ContentAlignment TextAlign
        {
            get { return alignment; }
            set { alignment = value; Invalidate(); }
        }

        internal bool MultiLine
        {
            get { return multiLine; }
            set { multiLine = value; Invalidate(); }
        }

        internal bool EndEllipsis
        {
            get { return endEllipsis; }
            set { endEllipsis = value; Invalidate(); }
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            AccessibleName = Text;
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs pevent)
        {
            Control p = Parent;
            while (p != null)
            {
                var host = p as INoirBackdropHost;
                if (host != null)
                {
                    host.PaintBackdropSlice(pevent.Graphics, this);
                    return;
                }
                if (p.BackColor != Color.Transparent)
                {
                    using (var b = new SolidBrush(p.BackColor))
                        pevent.Graphics.FillRectangle(b, ClientRectangle);
                    return;
                }
                p = p.Parent;
            }
            pevent.Graphics.Clear(NoirPalette.Bg);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            TextFormatFlags flags = TextFormatFlags.NoPrefix;
            if (multiLine) flags |= TextFormatFlags.WordBreak;
            else flags |= TextFormatFlags.SingleLine;
            if (endEllipsis && !multiLine) flags |= TextFormatFlags.EndEllipsis;
            if (alignment == ContentAlignment.MiddleRight || alignment == ContentAlignment.TopRight)
                flags |= TextFormatFlags.Right;
            else if (alignment == ContentAlignment.MiddleCenter || alignment == ContentAlignment.TopCenter)
                flags |= TextFormatFlags.HorizontalCenter;
            if (alignment == ContentAlignment.MiddleLeft || alignment == ContentAlignment.MiddleCenter || alignment == ContentAlignment.MiddleRight)
                flags |= TextFormatFlags.VerticalCenter;

            TextRenderer.DrawText(e.Graphics, Text ?? String.Empty, Font, ClientRectangle, ForeColor, flags);
        }
    }

    internal sealed class NoirStatusPill : Control
    {
        private Color dotColor = NoirPalette.InkMuted;
        private float dpiScale = 1.0f;

        internal NoirStatusPill()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            ForeColor = NoirPalette.InkBody;
        }

        internal Color DotColor
        {
            get { return dotColor; }
            set { dotColor = value; Invalidate(); }
        }

        internal float DpiScale
        {
            get { return dpiScale; }
            set { dpiScale = Math.Max(1.0f, value); Invalidate(); }
        }

        internal int MeasureIdealWidth(int minLogicalWidth = 108, int maxLogicalWidth = 300)
        {
            Size sz = TextRenderer.MeasureText(Text ?? String.Empty, Font, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            int extra = (int)Math.Round(38f * dpiScale);
            int minPx = (int)Math.Round(minLogicalWidth * dpiScale);
            int maxPx = (int)Math.Round(maxLogicalWidth * dpiScale);
            return Math.Max(minPx, Math.Min(maxPx, sz.Width + extra));
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); AccessibleName = Text; Invalidate(); }

        protected override void OnPaintBackground(PaintEventArgs pevent)
        {
            Control p = Parent;
            while (p != null)
            {
                var host = p as INoirBackdropHost;
                if (host != null) { host.PaintBackdropSlice(pevent.Graphics, this); return; }
                if (p.BackColor != Color.Transparent)
                {
                    using (var b = new SolidBrush(p.BackColor)) pevent.Graphics.FillRectangle(b, ClientRectangle);
                    return;
                }
                p = p.Parent;
            }
            pevent.Graphics.Clear(NoirPalette.Bg);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF rect = new RectangleF(1f, 1f, Math.Max(1f, Width - 2.5f), Math.Max(1f, Height - 2.5f));
            using (GraphicsPath path = NoirPalette.RoundedRect(rect, rect.Height * 0.5f))
            {
                using (var bg = new SolidBrush(Color.FromArgb(205, 16, 16, 16))) g.FillPath(bg, path);
                using (var pen = new Pen(Color.FromArgb(46, 255, 255, 255), 1f)) g.DrawPath(pen, path);
            }
            float dotSz = 6.5f * dpiScale;
            float dotX = 12f * dpiScale;
            float dotY = (Height - dotSz) * 0.5f;
            using (var dotBrush = new SolidBrush(dotColor))
                g.FillEllipse(dotBrush, dotX, dotY, dotSz, dotSz);

            int textX = (int)Math.Round(dotX + dotSz + 7f * dpiScale);
            Rectangle textRect = new Rectangle(textX, 0, Math.Max(1, Width - textX - (int)Math.Round(10f * dpiScale)), Height);
            TextRenderer.DrawText(g, Text ?? String.Empty, Font, textRect, ForeColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    internal class NoirEdgePassThroughPanel : Panel
    {
        private float dpiScale = 1.0f;

        internal float DpiScale
        {
            get { return dpiScale; }
            set { dpiScale = Math.Max(1.0f, value); }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NoirWin32.ApplyDarkScrollbar(Handle);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NoirWin32.WM_NCHITTEST)
            {
                Form hostForm = FindForm();
                int borderPx = Math.Max(5, (int)Math.Round(6f * dpiScale));
                if (hostForm != null && NoirWin32.HitTestBorder(hostForm, NoirWin32.ScreenPointFromLParam(m.LParam), borderPx) != NoirWin32.HTCLIENT)
                {
                    m.Result = new IntPtr(NoirWin32.HTTRANSPARENT);
                    return;
                }
            }
            base.WndProc(ref m);
        }
    }

    internal class NoirCardPanel : Panel
    {
        private Color surfaceColor = NoirPalette.PanelBg;
        private Color borderColor = NoirPalette.CardBorder;
        private Color accentBarColor = Color.Transparent;
        private float cornerRadiusLogical = 16f;
        private float dpiScale = 1.0f;
        private bool specularTopEdge = true;

        internal NoirCardPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = NoirPalette.PanelBg;
        }

        internal bool SpecularTopEdge
        {
            get { return specularTopEdge; }
            set { if (specularTopEdge != value) { specularTopEdge = value; Invalidate(); } }
        }

        internal Color SurfaceColor
        {
            get { return surfaceColor; }
            set { surfaceColor = value; BackColor = value; Invalidate(); }
        }

        internal Color BorderColor
        {
            get { return borderColor; }
            set { borderColor = value; Invalidate(); }
        }

        internal Color AccentBarColor
        {
            get { return accentBarColor; }
            set { accentBarColor = value; Invalidate(); }
        }

        internal float CornerRadiusLogical
        {
            get { return cornerRadiusLogical; }
            set { cornerRadiusLogical = value; Invalidate(); }
        }

        internal float DpiScale
        {
            get { return dpiScale; }
            set { dpiScale = Math.Max(1.0f, value); Invalidate(); }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Color outer = Parent != null && Parent.BackColor != Color.Transparent ? Parent.BackColor : NoirPalette.Bg;
            using (var b = new SolidBrush(outer))
                e.Graphics.FillRectangle(b, ClientRectangle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float r = cornerRadiusLogical * dpiScale;
            RectangleF rect = new RectangleF(0.5f, 0.5f, Math.Max(1f, Width - 1.5f), Math.Max(1f, Height - 1.5f));
            using (GraphicsPath path = NoirPalette.RoundedRect(rect, r))
            {
                using (var bg = new SolidBrush(surfaceColor))
                    g.FillPath(bg, path);
                if (accentBarColor != Color.Transparent)
                {
                    Region prev = g.Clip;
                    g.SetClip(path, CombineMode.Intersect);
                    using (var bar = new SolidBrush(accentBarColor))
                        g.FillRectangle(bar, 0, 0, Math.Max(3f, 3.5f * dpiScale), Height);
                    g.Clip = prev;
                }
                if (borderColor != Color.Transparent)
                {
                    using (var pen = new Pen(borderColor, 1f))
                        g.DrawPath(pen, path);
                }
                if (specularTopEdge && Width > 32)
                {
                    float inset = Math.Max(10f, r * 0.85f);
                    if (Width - inset * 2f > 12f)
                    {
                        using (var rim = new Pen(Color.FromArgb(24, 255, 255, 255), 1f))
                            g.DrawLine(rim, inset, 1.5f, Width - inset, 1.5f);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Raycast-inspired floating dark optical-glass command shell with 1px specular perimeter,
    /// subtle top inner rim highlight, optional header/footer bands, and crisp split hairline.
    /// </summary>
    internal sealed class NoirGlassWindow : NoirEdgePassThroughPanel
    {
        private float cornerRadiusLogical = 16f;
        private int headerBandHeight;
        private int footerBandHeight;
        private int splitLineX = -1;
        private int splitLineTop;
        private int splitLineBottom;

        internal NoirGlassWindow()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = NoirPalette.GlassWindowBg;
        }

        internal float CornerRadiusLogical
        {
            get { return cornerRadiusLogical; }
            set { cornerRadiusLogical = value; Invalidate(); }
        }

        internal int HeaderBandHeight
        {
            get { return headerBandHeight; }
            set { if (headerBandHeight != value) { headerBandHeight = value; Invalidate(); } }
        }

        internal int FooterBandHeight
        {
            get { return footerBandHeight; }
            set { if (footerBandHeight != value) { footerBandHeight = value; Invalidate(); } }
        }

        internal void SetSplitDivider(int x, int top, int bottom)
        {
            if (splitLineX != x || splitLineTop != top || splitLineBottom != bottom)
            {
                splitLineX = x;
                splitLineTop = top;
                splitLineBottom = bottom;
                Invalidate();
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Color outer = Parent != null && Parent.BackColor != Color.Transparent ? Parent.BackColor : NoirPalette.Bg;
            using (var b = new SolidBrush(outer))
                e.Graphics.FillRectangle(b, ClientRectangle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float r = cornerRadiusLogical * DpiScale;
            RectangleF rect = new RectangleF(0.5f, 0.5f, Math.Max(2f, Width - 1.5f), Math.Max(2f, Height - 1.5f));

            using (GraphicsPath path = NoirPalette.RoundedRect(rect, r))
            {
                using (var bg = new SolidBrush(NoirPalette.GlassWindowBg))
                    g.FillPath(bg, path);

                Region prevClip = g.Clip;
                g.SetClip(path, CombineMode.Intersect);

                if (headerBandHeight > 0)
                {
                    using (var hb = new SolidBrush(NoirPalette.GlassHeaderBg))
                        g.FillRectangle(hb, 0, 0, Width, headerBandHeight);
                    using (var hpen = new Pen(NoirPalette.Divider, 1f))
                        g.DrawLine(hpen, 0, headerBandHeight, Width, headerBandHeight);
                }

                if (footerBandHeight > 0 && Height > footerBandHeight)
                {
                    int fy = Height - footerBandHeight;
                    using (var fb = new SolidBrush(NoirPalette.GlassFooterBg))
                        g.FillRectangle(fb, 0, fy, Width, footerBandHeight);
                    using (var fpen = new Pen(NoirPalette.Divider, 1f))
                        g.DrawLine(fpen, 0, fy, Width, fy);
                }

                if (splitLineX > 0 && splitLineBottom > splitLineTop + 8)
                {
                    using (var spen = new Pen(Color.FromArgb(26, 26, 26), 1f))
                        g.DrawLine(spen, splitLineX, splitLineTop, splitLineX, splitLineBottom);
                }

                g.Clip = prevClip;

                using (var borderPen = new Pen(NoirPalette.GlassBorder, 1f))
                    g.DrawPath(borderPen, path);

                // Signature Raycast top specular rim highlight
                float rimInset = Math.Max(14f, r * 0.9f);
                if (Width - rimInset * 2f > 20f)
                {
                    using (var rimBrush = new LinearGradientBrush(
                        new PointF(rimInset, 1f),
                        new PointF(Width - rimInset, 1f),
                        Color.FromArgb(0, 255, 255, 255),
                        Color.FromArgb(0, 255, 255, 255)))
                    {
                        var cb = new ColorBlend();
                        cb.Colors = new Color[]
                        {
                            Color.FromArgb(0, 255, 255, 255),
                            NoirPalette.GlassTopRim,
                            Color.FromArgb(0, 255, 255, 255)
                        };
                        cb.Positions = new float[] { 0f, 0.5f, 1f };
                        rimBrush.InterpolationColors = cb;
                        using (var rimPen = new Pen(rimBrush, 1f))
                            g.DrawLine(rimPen, rimInset, 1.2f, Width - rimInset, 1.2f);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Raycast-style bottom command bar with live monochrome status on the left
    /// and crisp rounded-rect keycap shortcut hints on the right.
    /// </summary>
    internal sealed class NoirCommandFooter : Control
    {
        private Color statusDot = NoirPalette.ReadyDot;
        private float dpiScale = 1.0f;

        internal NoirCommandFooter()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = NoirPalette.GlassFooterBg;
            ForeColor = NoirPalette.InkSecondary;
            TabStop = false;
        }

        internal Color StatusDot
        {
            get { return statusDot; }
            set { if (statusDot != value) { statusDot = value; Invalidate(); } }
        }

        internal float DpiScale
        {
            get { return dpiScale; }
            set { dpiScale = Math.Max(1.0f, value); Invalidate(); }
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (var bg = new SolidBrush(NoirPalette.GlassFooterBg))
                g.FillRectangle(bg, ClientRectangle);

            int padX = (int)Math.Round(16f * dpiScale);
            int rightX = Width - padX;

            using (Font hintF = NoirPalette.Sans(11f, dpiScale, FontStyle.Regular))
            using (Font keyF = NoirPalette.Mono(10f, dpiScale, FontStyle.Bold))
            {
                // Draw right-aligned Raycast keycap hints from right to left
                rightX = DrawKeyHint(g, rightX, "主操作", "Enter", hintF, keyF);
                rightX -= (int)Math.Round(14f * dpiScale);
                rightX = DrawKeyHint(g, rightX, "检查更新", "F5", hintF, keyF);
                rightX -= (int)Math.Round(14f * dpiScale);
                rightX = DrawKeyHint(g, rightX, "切换版本", "1-5", hintF, keyF);

                // Left live monochrome status dot + readout
                float dotSz = 6f * dpiScale;
                float dotY = (Height - dotSz) * 0.5f;
                using (var db = new SolidBrush(statusDot))
                    g.FillEllipse(db, padX, dotY, dotSz, dotSz);

                int textX = (int)Math.Round(padX + dotSz + 8f * dpiScale);
                int textW = Math.Max(40, rightX - textX - (int)Math.Round(16f * dpiScale));
                Rectangle textRect = new Rectangle(textX, 0, textW, Height);
                TextRenderer.DrawText(g, Text ?? String.Empty, hintF, textRect, ForeColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }

        private int DrawKeyHint(Graphics g, int rightEdge, string label, string keyText, Font labelFont, Font keyFont)
        {
            Size kSz = TextRenderer.MeasureText(keyText, keyFont, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            int kw = Math.Max((int)Math.Round(22f * dpiScale), kSz.Width + (int)Math.Round(11f * dpiScale));
            int kh = (int)Math.Round(19f * dpiScale);
            int kx = rightEdge - kw;
            int ky = (Height - kh) / 2;

            RectangleF kr = new RectangleF(kx, ky, kw, kh);
            using (GraphicsPath kp = NoirPalette.RoundedRect(kr, 5f * dpiScale))
            {
                using (var kb = new SolidBrush(NoirPalette.KeycapBg)) g.FillPath(kb, kp);
                using (var kpPen = new Pen(NoirPalette.KeycapBorder, 1f)) g.DrawPath(kpPen, kp);
            }
            TextRenderer.DrawText(g, keyText, keyFont, Rectangle.Round(kr), NoirPalette.InkBody,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

            Size lSz = TextRenderer.MeasureText(label, labelFont, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            int lx = kx - (int)Math.Round(6f * dpiScale) - lSz.Width;
            Rectangle lr = new Rectangle(lx, 0, lSz.Width + 2, Height);
            TextRenderer.DrawText(g, label, labelFont, lr, NoirPalette.InkMuted,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            return lx;
        }
    }

    internal enum NoirDockIconKind
    {
        Home,
        Addons,
        Settings,
        Refresh,
        Folder,
        Drawer
    }

    internal sealed class NoirDockTile : Control
    {
        private readonly NoirDockIconKind iconKind;
        private readonly bool iconOnly;
        private bool active;
        private bool hovered;
        private bool pressed;
        private float dpiScale = 1.0f;

        internal NoirDockTile(string text, NoirDockIconKind icon, bool isIconOnly)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable, true);
            Text = text;
            AccessibleName = text;
            iconKind = icon;
            iconOnly = isIconOnly;
            BackColor = NoirPalette.DockBg;
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        internal bool Active
        {
            get { return active; }
            set { if (active != value) { active = value; Invalidate(); } }
        }

        internal float DpiScale
        {
            get { return dpiScale; }
            set { dpiScale = Math.Max(1.0f, value); Invalidate(); }
        }

        internal int MeasureIdealWidth()
        {
            if (iconOnly) return (int)Math.Round(38f * dpiScale);
            Size sz = TextRenderer.MeasureText(Text ?? String.Empty, Font, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            return Math.Max((int)Math.Round(88f * dpiScale), sz.Width + (int)Math.Round(46f * dpiScale));
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); if (Enabled) { hovered = true; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (Enabled && e.Button == MouseButtons.Left) { pressed = true; Invalidate(); }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (pressed) { pressed = false; Invalidate(); }
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter))
            {
                e.Handled = true;
                OnClick(EventArgs.Empty);
            }
        }
        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            if (!Enabled) { hovered = false; pressed = false; }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (var ob = new SolidBrush(NoirPalette.DockBg))
                g.FillRectangle(ob, ClientRectangle);

            RectangleF rect = new RectangleF(1f, 1f, Math.Max(2f, Width - 2.5f), Math.Max(2f, Height - 2.5f));
            float radius = 11f * dpiScale;

            if (active || hovered || pressed)
            {
                Color topC = active
                    ? Color.FromArgb(46, 46, 46)
                    : (pressed ? Color.FromArgb(40, 40, 40) : Color.FromArgb(30, 30, 30));
                Color botC = active
                    ? Color.FromArgb(30, 30, 30)
                    : (pressed ? Color.FromArgb(30, 30, 30) : Color.FromArgb(22, 22, 22));
                Color border = active
                    ? Color.FromArgb(72, 255, 255, 255)
                    : Color.FromArgb(38, 255, 255, 255);
                using (GraphicsPath p = NoirPalette.RoundedRect(rect, radius))
                {
                    using (var lgb = new LinearGradientBrush(rect, topC, botC, LinearGradientMode.Vertical))
                        g.FillPath(lgb, p);
                    using (var bp = new Pen(border, 1f))
                        g.DrawPath(bp, p);
                }
            }

            Color fg = !Enabled
                ? NoirPalette.InkMuted
                : (active ? NoirPalette.Ink : (hovered ? Color.FromArgb(236, 236, 236) : Color.FromArgb(156, 156, 156)));

            float iconSize = 14f * dpiScale;
            float cy = Height * 0.5f - (active && !iconOnly ? 1f * dpiScale : 0f);
            float ix = iconOnly ? (Width * 0.5f) : (16f * dpiScale + iconSize * 0.5f);
            DrawDockIcon(g, iconKind, ix, cy, iconSize, fg, Math.Max(1.35f, 1.4f * dpiScale));

            if (!iconOnly)
            {
                int textX = (int)Math.Round(ix + iconSize * 0.5f + 7f * dpiScale);
                Rectangle textRect = new Rectangle(textX, 0, Math.Max(10, Width - textX - (int)Math.Round(10f * dpiScale)), Height - (active ? (int)Math.Round(2f * dpiScale) : 0));
                TextRenderer.DrawText(g, Text ?? String.Empty, Font, textRect, fg,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }

            // Signature Raycast active bottom luminous pill indicator
            if (active && !iconOnly)
            {
                float pillW = 16f * dpiScale;
                float pillH = Math.Max(2f, 2.2f * dpiScale);
                RectangleF pr = new RectangleF((Width - pillW) * 0.5f, Height - pillH - 2.5f * dpiScale, pillW, pillH);
                using (GraphicsPath pp = NoirPalette.RoundedRect(pr, pillH * 0.5f))
                using (var pb = new SolidBrush(NoirPalette.Ink))
                    g.FillPath(pb, pp);
            }
        }

        private static void DrawDockIcon(Graphics g, NoirDockIconKind kind, float cx, float cy, float size, Color color, float stroke)
        {
            float r = size * 0.48f;
            using (var pen = new Pen(color, stroke))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                if (kind == NoirDockIconKind.Home)
                {
                    // Clean geometric launch / home glyph
                    PointF[] roof = new PointF[]
                    {
                        new PointF(cx - r, cy - r * 0.05f),
                        new PointF(cx, cy - r * 0.92f),
                        new PointF(cx + r, cy - r * 0.05f)
                    };
                    g.DrawLines(pen, roof);
                    float w = r * 1.32f;
                    float h = r * 0.92f;
                    g.DrawLine(pen, cx - w * 0.5f, cy - r * 0.12f, cx - w * 0.5f, cy + h);
                    g.DrawLine(pen, cx + w * 0.5f, cy - r * 0.12f, cx + w * 0.5f, cy + h);
                    g.DrawLine(pen, cx - w * 0.5f, cy + h, cx + w * 0.5f, cy + h);
                }
                else if (kind == NoirDockIconKind.Addons)
                {
                    // Crisp 2x2 modular package grid
                    float box = r * 0.72f;
                    float gap = r * 0.24f;
                    g.DrawRectangle(pen, cx - gap * 0.5f - box, cy - gap * 0.5f - box, box, box);
                    g.DrawRectangle(pen, cx + gap * 0.5f, cy - gap * 0.5f - box, box, box);
                    g.DrawRectangle(pen, cx - gap * 0.5f - box, cy + gap * 0.5f, box, box);
                    g.DrawRectangle(pen, cx + gap * 0.5f, cy + gap * 0.5f, box, box);
                }
                else if (kind == NoirDockIconKind.Settings)
                {
                    // Precision 3-slider control glyph
                    float y1 = cy - r * 0.65f;
                    float y2 = cy;
                    float y3 = cy + r * 0.65f;
                    g.DrawLine(pen, cx - r, y1, cx + r, y1);
                    g.DrawLine(pen, cx - r, y2, cx + r, y2);
                    g.DrawLine(pen, cx - r, y3, cx + r, y3);
                    float kr = r * 0.28f;
                    using (var fill = new SolidBrush(NoirPalette.DockBg))
                    {
                        g.FillEllipse(fill, cx - r * 0.35f - kr, y1 - kr, kr * 2f, kr * 2f);
                        g.DrawEllipse(pen, cx - r * 0.35f - kr, y1 - kr, kr * 2f, kr * 2f);
                        g.FillEllipse(fill, cx + r * 0.35f - kr, y2 - kr, kr * 2f, kr * 2f);
                        g.DrawEllipse(pen, cx + r * 0.35f - kr, y2 - kr, kr * 2f, kr * 2f);
                        g.FillEllipse(fill, cx - r * 0.15f - kr, y3 - kr, kr * 2f, kr * 2f);
                        g.DrawEllipse(pen, cx - r * 0.15f - kr, y3 - kr, kr * 2f, kr * 2f);
                    }
                }
                else if (kind == NoirDockIconKind.Refresh)
                {
                    RectangleF arc = new RectangleF(cx - r * 0.85f, cy - r * 0.85f, r * 1.7f, r * 1.7f);
                    g.DrawArc(pen, arc, -60f, 290f);
                    float ax = cx + r * 0.42f;
                    float ay = cy - r * 0.74f;
                    g.DrawLine(pen, ax - r * 0.35f, ay - r * 0.05f, ax + r * 0.08f, ay + r * 0.02f);
                    g.DrawLine(pen, ax + r * 0.08f, ay + r * 0.02f, ax + r * 0.05f, ay - r * 0.40f);
                }
                else if (kind == NoirDockIconKind.Drawer)
                {
                    // Sleek side-drawer panel icon
                    float w = r * 1.85f;
                    float h = r * 1.48f;
                    float x0 = cx - w * 0.5f;
                    float y0 = cy - h * 0.5f;
                    g.DrawRectangle(pen, x0, y0, w, h);
                    float split = x0 + w * 0.58f;
                    g.DrawLine(pen, split, y0, split, y0 + h);
                    float mx = x0 + w * 0.24f;
                    g.DrawLine(pen, mx + r * 0.14f, cy - r * 0.24f, mx - r * 0.08f, cy);
                    g.DrawLine(pen, mx - r * 0.08f, cy, mx + r * 0.14f, cy + r * 0.24f);
                }
                else // Folder
                {
                    float w = r * 1.85f;
                    float h = r * 1.38f;
                    float x0 = cx - w * 0.5f;
                    float y0 = cy - h * 0.5f;
                    PointF[] pts = new PointF[]
                    {
                        new PointF(x0, y0 + h * 0.22f),
                        new PointF(x0, y0),
                        new PointF(x0 + w * 0.42f, y0),
                        new PointF(x0 + w * 0.54f, y0 + h * 0.22f),
                        new PointF(x0 + w, y0 + h * 0.22f),
                        new PointF(x0 + w, y0 + h),
                        new PointF(x0, y0 + h),
                        new PointF(x0, y0 + h * 0.22f)
                    };
                    g.DrawLines(pen, pts);
                }
            }
        }
    }

    internal sealed class NoirFloatingDock : Panel
    {
        private float dpiScale = 1.0f;
        private int dividerX = -1;

        internal NoirFloatingDock()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = NoirPalette.Bg;
        }

        internal float DpiScale
        {
            get { return dpiScale; }
            set { dpiScale = Math.Max(1.0f, value); Invalidate(); }
        }

        internal int DividerX
        {
            get { return dividerX; }
            set { if (dividerX != value) { dividerX = value; Invalidate(); } }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            using (var b = new SolidBrush(NoirPalette.Bg))
                e.Graphics.FillRectangle(b, ClientRectangle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF rect = new RectangleF(1f, 1f, Math.Max(2f, Width - 2.5f), Math.Max(2f, Height - 2.5f));
            float radius = 16f * dpiScale;

            using (GraphicsPath path = NoirPalette.RoundedRect(rect, radius))
            {
                using (var bg = new SolidBrush(NoirPalette.DockBg))
                    g.FillPath(bg, path);
                using (var border = new Pen(NoirPalette.DockBorder, 1f))
                    g.DrawPath(border, path);

                // Subtle Raycast top specular rim highlight across floating dock
                float inset = Math.Max(12f, radius * 0.85f);
                if (Width - inset * 2f > 16f)
                {
                    using (var rim = new Pen(Color.FromArgb(36, 255, 255, 255), 1f))
                        g.DrawLine(rim, inset, 1.5f, Width - inset, 1.5f);
                }
            }

            if (dividerX > 0)
            {
                int dy = (int)Math.Round(13f * dpiScale);
                using (var dpen = new Pen(Color.FromArgb(34, 255, 255, 255), 1f))
                    g.DrawLine(dpen, dividerX, dy, dividerX, Height - dy);
            }
        }
    }

    /// <summary>
    /// Luminous white glowing rounded progress bar styled directly after r5mrvn.com /progress.
    /// </summary>
    internal sealed class NoirProgressBar : Control
    {
        private double fraction;
        private bool indeterminate;
        private bool activeGlow;
        private float shimmerPos;
        private float dpiScale = 1.0f;
        private readonly Timer shimmerTimer = new Timer { Interval = 33 };

        internal NoirProgressBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = NoirPalette.PanelBg;
            shimmerTimer.Tick += delegate
            {
                shimmerPos += 0.032f;
                if (shimmerPos > 1.35f) shimmerPos = -0.35f;
                Invalidate();
            };
        }

        internal double Value
        {
            get { return fraction; }
            set
            {
                double clamped = value < 0 ? 0 : (value > 1 ? 1 : value);
                if (Math.Abs(clamped - fraction) > 0.0005)
                {
                    fraction = clamped;
                    Invalidate();
                }
            }
        }

        internal bool Indeterminate
        {
            get { return indeterminate; }
            set
            {
                if (indeterminate == value) return;
                indeterminate = value;
                if (indeterminate) { shimmerPos = -0.35f; shimmerTimer.Start(); }
                else shimmerTimer.Stop();
                Invalidate();
            }
        }

        internal bool ActiveGlow
        {
            get { return activeGlow; }
            set { if (activeGlow != value) { activeGlow = value; Invalidate(); } }
        }

        internal float DpiScale
        {
            get { return dpiScale; }
            set { dpiScale = Math.Max(1.0f, value); Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Parent != null ? Parent.BackColor : NoirPalette.PanelBg))
                g.FillRectangle(bg, ClientRectangle);

            float padV = Math.Max(6f, 7f * dpiScale);
            float trackH = Math.Max(8f, Height - padV * 2f);
            RectangleF track = new RectangleF(2f, padV, Math.Max(4f, Width - 4f), trackH);
            float radius = trackH * 0.5f;

            using (GraphicsPath trackPath = NoirPalette.RoundedRect(track, radius))
            using (var trackBrush = new SolidBrush(NoirPalette.TrackBg))
                g.FillPath(trackBrush, trackPath);

            if (indeterminate)
            {
                float segW = track.Width * 0.28f;
                float segX = track.X + shimmerPos * track.Width;
                float left = Math.Max(track.X, segX);
                float right = Math.Min(track.Right, segX + segW);
                if (right - left > 4f)
                {
                    RectangleF seg = new RectangleF(left, track.Y, right - left, track.Height);
                    DrawGlowFill(g, seg, radius, true);
                }
                return;
            }

            if (fraction <= 0.0005) return;
            float fillW = Math.Max(trackH, (float)(track.Width * fraction));
            if (fillW > track.Width) fillW = track.Width;
            RectangleF fillRect = new RectangleF(track.X, track.Y, fillW, track.Height);
            DrawGlowFill(g, fillRect, radius, activeGlow);
        }

        private static void DrawGlowFill(Graphics g, RectangleF fillRect, float radius, bool strongGlow)
        {
            // Layered soft monochrome white glow halo matching the 3D white hover glow on r5mrvn.com /progress
            int maxLayers = strongGlow ? 5 : 3;
            for (int i = maxLayers; i >= 1; i--)
            {
                float expand = i * 1.9f;
                int alpha = strongGlow ? (12 + (maxLayers - i) * 10) : (6 + (maxLayers - i) * 6);
                RectangleF halo = new RectangleF(
                    fillRect.X - expand * 0.5f,
                    fillRect.Y - expand,
                    fillRect.Width + expand,
                    fillRect.Height + expand * 2f);
                using (GraphicsPath hp = NoirPalette.RoundedRect(halo, radius + expand))
                using (var hb = new SolidBrush(Color.FromArgb(alpha, 255, 255, 255)))
                    g.FillPath(hb, hp);
            }
            using (GraphicsPath fp = NoirPalette.RoundedRect(fillRect, radius))
            using (var fb = new SolidBrush(NoirPalette.Ink))
                g.FillPath(fb, fp);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { shimmerTimer.Stop(); shimmerTimer.Dispose(); }
            base.Dispose(disposing);
        }
    }

    internal sealed class NoirEditionCard : Control
    {
        private bool selected;
        private bool hovered;
        private bool published;
        private bool installed;
        private float dpiScale = 1.0f;

        internal string TierId { get; private set; }
        internal string ShortCode { get; set; }
        internal string ShortcutKey { get; set; }
        internal string Title { get; set; }
        internal string Subtitle { get; set; }
        internal string MetaLine { get; set; }
        internal string BadgeText { get; set; }

        internal NoirEditionCard(string tierId, string title, string subtitle)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable, true);
            TierId = tierId;
            ShortCode = tierId.Length >= 2 ? tierId.Substring(0, 2).ToUpperInvariant() : tierId.ToUpperInvariant();
            ShortcutKey = String.Empty;
            Title = title;
            Subtitle = subtitle;
            MetaLine = "等待检查频道";
            BadgeText = String.Empty;
            Text = title;
            AccessibleName = title;
            Cursor = Cursors.Hand;
            TabStop = true;
            BackColor = NoirPalette.GlassWindowBg;
        }

        internal bool Selected
        {
            get { return selected; }
            set { if (selected != value) { selected = value; Invalidate(); } }
        }

        internal bool Published
        {
            get { return published; }
            set { if (published != value) { published = value; Invalidate(); } }
        }

        internal bool Installed
        {
            get { return installed; }
            set { if (installed != value) { installed = value; Invalidate(); } }
        }

        internal float DpiScale
        {
            get { return dpiScale; }
            set { dpiScale = Math.Max(1.0f, value); Invalidate(); }
        }

        internal void PerformClick()
        {
            if (Enabled && Visible) OnClick(EventArgs.Empty);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter))
            {
                e.Handled = true;
                OnClick(EventArgs.Empty);
            }
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Color outerBg = Parent != null ? Parent.BackColor : NoirPalette.GlassWindowBg;
            using (var ob = new SolidBrush(outerBg)) g.FillRectangle(ob, ClientRectangle);

            float radius = 10f * dpiScale;
            RectangleF rect = new RectangleF(1f, 1f, Math.Max(2f, Width - 2.5f), Math.Max(2f, Height - 2.5f));
            Color fill = selected ? NoirPalette.RowSelectedBg : (hovered ? NoirPalette.RowHoverBg : Color.Transparent);
            Color border = selected ? Color.FromArgb(62, 255, 255, 255) : (hovered ? Color.FromArgb(30, 255, 255, 255) : Color.Transparent);

            if (fill != Color.Transparent || border != Color.Transparent)
            {
                using (GraphicsPath path = NoirPalette.RoundedRect(rect, radius))
                {
                    if (fill != Color.Transparent)
                    {
                        using (var fb = new SolidBrush(fill)) g.FillPath(fb, path);
                    }
                    if (border != Color.Transparent)
                    {
                        using (var bp = new Pen(border, 1f)) g.DrawPath(bp, path);
                    }
                    if (Focused && !selected)
                    {
                        using (var fp = new Pen(Color.FromArgb(120, 255, 255, 255), 1f)) g.DrawPath(fp, path);
                    }
                }
            }

            // Crisp white left vertical accent bar on active Raycast row
            if (selected)
            {
                float barH = Math.Max(14f, Height * 0.44f);
                float barW = Math.Max(2.4f, 2.6f * dpiScale);
                RectangleF barR = new RectangleF(3.5f * dpiScale, (Height - barH) * 0.5f, barW, barH);
                using (GraphicsPath bp = NoirPalette.RoundedRect(barR, barW * 0.5f))
                using (var bb = new SolidBrush(NoirPalette.Ink))
                    g.FillPath(bb, bp);
            }

            // Left square monochrome icon badge (inverted pure white when selected)
            int padLeft = (int)Math.Round(12f * dpiScale);
            int padRight = (int)Math.Round(10f * dpiScale);
            int iconSz = (int)Math.Round(28f * dpiScale);
            int iconY = (Height - iconSz) / 2;
            RectangleF iconRect = new RectangleF(padLeft, iconY, iconSz, iconSz);

            using (Font iconF = NoirPalette.Mono(10f, dpiScale, FontStyle.Bold))
            using (Font titleF = NoirPalette.Sans(13f, dpiScale, FontStyle.Bold))
            using (Font subF = NoirPalette.Sans(11f, dpiScale, FontStyle.Regular))
            using (Font metaF = NoirPalette.Mono(11f, dpiScale, FontStyle.Regular))
            using (Font badgeF = NoirPalette.Sans(9.5f, dpiScale, FontStyle.Bold))
            using (Font keyF = NoirPalette.Mono(10f, dpiScale, FontStyle.Bold))
            {
                Color tileBg = selected
                    ? NoirPalette.Ink
                    : (published ? Color.FromArgb(26, 26, 26) : Color.FromArgb(18, 18, 18));
                Color tileBorder = selected
                    ? NoirPalette.Ink
                    : (published ? Color.FromArgb(52, 52, 52) : Color.FromArgb(32, 32, 32));
                Color tileInk = selected
                    ? NoirPalette.CtaInk
                    : (published ? NoirPalette.InkBody : NoirPalette.InkMuted);

                using (GraphicsPath ip = NoirPalette.RoundedRect(iconRect, 7f * dpiScale))
                {
                    using (var ib = new SolidBrush(tileBg)) g.FillPath(ib, ip);
                    using (var ipen = new Pen(tileBorder, 1f)) g.DrawPath(ipen, ip);
                }
                TextRenderer.DrawText(g, ShortCode ?? String.Empty, iconF, Rectangle.Round(iconRect), tileInk,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

                // Measure right-aligned cluster: [Keycap] <- [Status Badge] <- [Meta Version/Size]
                int rightX = Width - padRight;

                if (!String.IsNullOrEmpty(ShortcutKey))
                {
                    int ksz = (int)Math.Round(20f * dpiScale);
                    int kx = rightX - ksz;
                    int ky = (Height - ksz) / 2;
                    RectangleF kr = new RectangleF(kx, ky, ksz, ksz);
                    using (GraphicsPath kp = NoirPalette.RoundedRect(kr, 5f * dpiScale))
                    {
                        using (var kb = new SolidBrush(selected ? Color.FromArgb(40, 40, 40) : NoirPalette.KeycapBg))
                            g.FillPath(kb, kp);
                        using (var kpen = new Pen(selected ? Color.FromArgb(95, 255, 255, 255) : NoirPalette.KeycapBorder, 1f))
                            g.DrawPath(kpen, kp);
                    }
                    TextRenderer.DrawText(g, ShortcutKey, keyF, Rectangle.Round(kr),
                        selected ? NoirPalette.Ink : NoirPalette.InkMuted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                    rightX = kx - (int)Math.Round(8f * dpiScale);
                }

                if (!String.IsNullOrEmpty(BadgeText))
                {
                    Size bsz = TextRenderer.MeasureText(BadgeText, badgeF, new Size(int.MaxValue, int.MaxValue),
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                    int bw = bsz.Width + (int)Math.Round(12f * dpiScale);
                    int bh = (int)Math.Round(18f * dpiScale);
                    int bx = rightX - bw;
                    int by = (Height - bh) / 2;
                    RectangleF br = new RectangleF(bx, by, bw, bh);
                    using (GraphicsPath bp = NoirPalette.RoundedRect(br, bh * 0.5f))
                    using (var bb = new SolidBrush(installed ? NoirPalette.Ink : Color.FromArgb(42, 42, 42)))
                        g.FillPath(bb, bp);
                    TextRenderer.DrawText(g, BadgeText, badgeF, Rectangle.Round(br),
                        installed ? NoirPalette.CtaInk : NoirPalette.InkBody,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                    rightX = bx - (int)Math.Round(8f * dpiScale);
                }

                // Meta text (size + version) on right side
                string meta = MetaLine ?? String.Empty;
                Size mSz = TextRenderer.MeasureText(meta, metaF, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                int maxMetaW = Math.Max((int)Math.Round(84f * dpiScale), (int)(Width * 0.36f));
                int metaW = Math.Min(maxMetaW, mSz.Width + (int)Math.Round(6f * dpiScale));
                int metaX = rightX - metaW;
                Rectangle metaRect = new Rectangle(metaX, 0, metaW, Height);
                Color metaColor = published ? (selected ? NoirPalette.Ink : NoirPalette.InkSecondary) : NoirPalette.InkMuted;
                TextRenderer.DrawText(g, meta, metaF, metaRect, metaColor,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                // Left text column: Title + subtle subtitle
                int textX = padLeft + iconSz + (int)Math.Round(11f * dpiScale);
                int textAvailW = Math.Max(40, metaX - textX - (int)Math.Round(10f * dpiScale));
                Color titleInk = (published || selected || installed) ? NoirPalette.Ink : NoirPalette.InkSecondary;

                int topHalfH = (int)Math.Round(20f * dpiScale);
                int botHalfH = (int)Math.Round(16f * dpiScale);
                int textTop = (Height - topHalfH - botHalfH) / 2;

                Rectangle titleRect = new Rectangle(textX, textTop, textAvailW, topHalfH);
                TextRenderer.DrawText(g, Title ?? String.Empty, titleF, titleRect, titleInk,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                Rectangle subRect = new Rectangle(textX, textTop + topHalfH, textAvailW, botHalfH);
                TextRenderer.DrawText(g, Subtitle ?? String.Empty, subF, subRect,
                    selected ? Color.FromArgb(166, 166, 166) : NoirPalette.InkMuted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }
    }

    /// <summary>
    /// Monochrome dark-styled numeric port field replacing WinForms' white-chrome NumericUpDown.
    /// </summary>
    internal sealed class NoirPortField : Control
    {
        private readonly TextBox inner;
        private int portValue = 39671;
        private bool focused;
        private bool hovered;
        private bool updating;
        private float dpiScale = 1.0f;

        internal event EventHandler ValueChanged;

        internal NoirPortField()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = NoirPalette.GlassWindowBg;
            inner = new TextBox
            {
                BorderStyle = BorderStyle.None,
                BackColor = NoirPalette.InputBg,
                ForeColor = NoirPalette.Ink,
                MaxLength = 5,
                Text = "39671"
            };
            inner.GotFocus += delegate { focused = true; Invalidate(); };
            inner.LostFocus += delegate { focused = false; CommitText(); Invalidate(); };
            inner.MouseEnter += delegate { hovered = true; Invalidate(); };
            inner.MouseLeave += delegate { hovered = false; Invalidate(); };
            inner.KeyPress += delegate(object sender, KeyPressEventArgs e)
            {
                if (!Char.IsControl(e.KeyChar) && !Char.IsDigit(e.KeyChar))
                    e.Handled = true;
            };
            inner.TextChanged += delegate
            {
                if (updating) return;
                int parsed;
                if (Int32.TryParse(inner.Text.Trim(), System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out parsed) &&
                    parsed >= 1 && parsed <= 65535 && parsed != portValue)
                {
                    portValue = parsed;
                    if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
                }
            };
            Controls.Add(inner);
        }

        internal decimal Value
        {
            get { return portValue; }
            set
            {
                int clamped = (int)Math.Max(1m, Math.Min(65535m, Math.Round(value)));
                if (clamped == portValue && inner.Text == clamped.ToString(System.Globalization.CultureInfo.InvariantCulture))
                    return;
                portValue = clamped;
                updating = true;
                try { inner.Text = portValue.ToString(System.Globalization.CultureInfo.InvariantCulture); }
                finally { updating = false; }
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        internal float DpiScale
        {
            get { return dpiScale; }
            set { dpiScale = Math.Max(1.0f, value); LayoutInner(); Invalidate(); }
        }

        private void CommitText()
        {
            int parsed;
            if (Int32.TryParse(inner.Text.Trim(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out parsed) &&
                parsed >= 1 && parsed <= 65535)
            {
                Value = parsed;
            }
            else
            {
                updating = true;
                try { inner.Text = portValue.ToString(System.Globalization.CultureInfo.InvariantCulture); }
                finally { updating = false; }
            }
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            inner.Font = Font;
            LayoutInner();
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            inner.Enabled = Enabled;
            inner.BackColor = Enabled ? NoirPalette.InputBg : Color.FromArgb(14, 14, 14);
            inner.ForeColor = Enabled ? NoirPalette.Ink : NoirPalette.InkMuted;
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutInner();
        }

        private void LayoutInner()
        {
            int padX = (int)Math.Round(10f * dpiScale);
            int textH = inner.PreferredHeight;
            int y = Math.Max(2, (Height - textH) / 2);
            inner.SetBounds(padX, y, Math.Max(20, Width - padX * 2), textH);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var ob = new SolidBrush(Parent != null ? Parent.BackColor : NoirPalette.GlassWindowBg))
                g.FillRectangle(ob, ClientRectangle);

            RectangleF rect = new RectangleF(0.5f, 0.5f, Math.Max(2f, Width - 1.5f), Math.Max(2f, Height - 1.5f));
            Color border = focused ? NoirPalette.Ink : (hovered ? NoirPalette.InputBorderHover : NoirPalette.InputBorder);
            using (GraphicsPath path = NoirPalette.RoundedRect(rect, 8f * dpiScale))
            {
                using (var bg = new SolidBrush(Enabled ? NoirPalette.InputBg : Color.FromArgb(14, 14, 14)))
                    g.FillPath(bg, path);
                using (var pen = new Pen(border, focused ? 1.25f : 1f))
                    g.DrawPath(pen, path);
            }
        }
    }

    /// <summary>
    /// Monochrome Raycast-style pill toggle switch replacing WinForms' legacy white CheckBox.
    /// </summary>
    internal sealed class NoirToggleCheck : Control
    {
        private bool isChecked;
        private bool hovered;
        private float dpiScale = 1.0f;

        internal event EventHandler CheckedChanged;

        internal NoirToggleCheck()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable, true);
            BackColor = NoirPalette.PanelBg;
            ForeColor = NoirPalette.Ink;
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        internal bool Checked
        {
            get { return isChecked; }
            set
            {
                if (isChecked != value)
                {
                    isChecked = value;
                    Invalidate();
                    if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
                }
            }
        }

        internal float DpiScale
        {
            get { return dpiScale; }
            set { dpiScale = Math.Max(1.0f, value); Invalidate(); }
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            AccessibleName = Text;
            Invalidate();
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            if (!Enabled) hovered = false;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); if (Enabled) { hovered = true; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (Enabled) Checked = !Checked;
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter))
            {
                e.Handled = true;
                Checked = !Checked;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Color bg = Parent != null ? Parent.BackColor : NoirPalette.PanelBg;
            using (var b = new SolidBrush(bg))
                g.FillRectangle(b, ClientRectangle);

            float trackW = 34f * dpiScale;
            float trackH = 19f * dpiScale;
            float trackX = 1f;
            float trackY = (Height - trackH) * 0.5f;
            RectangleF trackRect = new RectangleF(trackX, trackY, trackW, trackH);

            Color trackFill = !Enabled
                ? Color.FromArgb(20, 20, 20)
                : (isChecked ? NoirPalette.Ink : (hovered ? Color.FromArgb(36, 36, 36) : Color.FromArgb(26, 26, 26)));
            Color trackBorder = !Enabled
                ? Color.FromArgb(34, 34, 34)
                : (isChecked ? NoirPalette.Ink : (hovered ? Color.FromArgb(74, 74, 74) : Color.FromArgb(52, 52, 52)));

            using (GraphicsPath tp = NoirPalette.RoundedRect(trackRect, trackH * 0.5f))
            {
                using (var tb = new SolidBrush(trackFill)) g.FillPath(tb, tp);
                using (var tpen = new Pen(trackBorder, 1f)) g.DrawPath(tpen, tp);
            }

            float knobMargin = 2.6f * dpiScale;
            float knobSz = trackH - knobMargin * 2f;
            float knobX = isChecked ? (trackRect.Right - knobMargin - knobSz) : (trackRect.X + knobMargin);
            float knobY = trackRect.Y + knobMargin;
            Color knobColor = !Enabled
                ? NoirPalette.InkMuted
                : (isChecked ? NoirPalette.CtaInk : Color.FromArgb(186, 186, 186));
            using (var kb = new SolidBrush(knobColor))
                g.FillEllipse(kb, knobX, knobY, knobSz, knobSz);

            int textX = (int)Math.Round(trackRect.Right + 10f * dpiScale);
            Rectangle textRect = new Rectangle(textX, 0, Math.Max(10, Width - textX), Height);
            Color fg = Enabled ? ForeColor : NoirPalette.InkMuted;
            TextRenderer.DrawText(g, Text ?? String.Empty, Font, textRect, fg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    internal sealed class NoirTextField : Control
    {
        private readonly TextBox inner;
        private string placeholder = String.Empty;
        private bool focused;
        private bool hovered;
        private float dpiScale = 1.0f;

        private const int EmSetCueBanner = 0x1501;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        internal NoirTextField(string accessibleName, bool readOnly)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = NoirPalette.PanelBg;
            inner = new TextBox
            {
                AccessibleName = accessibleName,
                BorderStyle = BorderStyle.None,
                BackColor = NoirPalette.InputBg,
                ForeColor = NoirPalette.Ink,
                ReadOnly = readOnly
            };
            inner.GotFocus += delegate { focused = true; Invalidate(); };
            inner.LostFocus += delegate { focused = false; Invalidate(); };
            inner.MouseEnter += delegate { hovered = true; Invalidate(); };
            inner.MouseLeave += delegate { hovered = false; Invalidate(); };
            inner.TextChanged += delegate { OnTextChanged(EventArgs.Empty); };
            inner.HandleCreated += delegate { ApplyPlaceholder(); };
            Controls.Add(inner);
        }

        internal string Placeholder
        {
            get { return placeholder; }
            set
            {
                placeholder = value ?? String.Empty;
                ApplyPlaceholder();
            }
        }

        private void ApplyPlaceholder()
        {
            if (inner != null && inner.IsHandleCreated && !String.IsNullOrEmpty(placeholder))
            {
                try { SendMessage(inner.Handle, EmSetCueBanner, (IntPtr)1, placeholder); }
                catch (Exception) { }
            }
        }

        internal TextBox InnerBox { get { return inner; } }

        public override string Text
        {
            get { return inner.Text; }
            set { inner.Text = value ?? String.Empty; }
        }

        internal bool ReadOnly
        {
            get { return inner.ReadOnly; }
            set { inner.ReadOnly = value; inner.ForeColor = value ? NoirPalette.InkSecondary : NoirPalette.Ink; }
        }

        internal float DpiScale
        {
            get { return dpiScale; }
            set
            {
                dpiScale = Math.Max(1.0f, value);
                LayoutInner();
                Invalidate();
            }
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            inner.Font = Font;
            LayoutInner();
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            inner.Enabled = Enabled;
            inner.BackColor = Enabled ? NoirPalette.InputBg : Color.FromArgb(14, 14, 14);
            inner.ForeColor = Enabled ? (inner.ReadOnly ? NoirPalette.InkSecondary : NoirPalette.Ink) : NoirPalette.InkMuted;
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutInner();
        }

        private void LayoutInner()
        {
            int padX = (int)Math.Round(12f * dpiScale);
            int textH = inner.PreferredHeight;
            int y = Math.Max(2, (Height - textH) / 2);
            inner.SetBounds(padX, y, Math.Max(16, Width - padX * 2), textH);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var ob = new SolidBrush(Parent != null ? Parent.BackColor : NoirPalette.PanelBg))
                g.FillRectangle(ob, ClientRectangle);

            RectangleF rect = new RectangleF(0.5f, 0.5f, Math.Max(2f, Width - 1.5f), Math.Max(2f, Height - 1.5f));
            Color border = focused ? NoirPalette.Ink : (hovered ? NoirPalette.InputBorderHover : NoirPalette.InputBorder);
            using (GraphicsPath path = NoirPalette.RoundedRect(rect, 10f * dpiScale))
            {
                using (var bg = new SolidBrush(Enabled ? NoirPalette.InputBg : Color.FromArgb(14, 14, 14)))
                    g.FillPath(bg, path);
                using (var pen = new Pen(border, focused ? 1.25f : 1f))
                    g.DrawPath(pen, path);
            }
        }
    }

    internal sealed class NoirComboBox : Control
    {
        private readonly List<string> items = new List<string>();
        private int selectedIndex = -1;
        private bool hovered;
        private bool menuOpen;
        private float dpiScale = 1.0f;
        private ToolStripDropDown activePopup;

        internal event EventHandler SelectedIndexChanged;

        internal NoirComboBox()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable, true);
            BackColor = NoirPalette.GlassWindowBg;
            ForeColor = NoirPalette.InkBody;
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        internal List<string> Items { get { return items; } }

        internal int ItemHeight { get; set; }

        internal float DpiScale
        {
            get { return dpiScale; }
            set { dpiScale = Math.Max(1.0f, value); Invalidate(); }
        }

        internal int SelectedIndex
        {
            get { return selectedIndex; }
            set
            {
                int next = (value >= 0 && value < items.Count) ? value : -1;
                if (selectedIndex != next)
                {
                    selectedIndex = next;
                    Invalidate();
                    if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
                }
            }
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            if (!Enabled) { hovered = false; ClosePopup(); }
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); if (Enabled) { hovered = true; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!Enabled || e.Button != MouseButtons.Left) return;
            Focus();
            if (menuOpen) ClosePopup();
            else OpenPopup();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!Enabled || items.Count == 0) return;
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter || e.KeyCode == Keys.Down)
            {
                e.Handled = true;
                OpenPopup();
            }
            else if (e.KeyCode == Keys.Up && selectedIndex > 0)
            {
                e.Handled = true;
                SelectedIndex = selectedIndex - 1;
            }
        }

        private void ClosePopup()
        {
            if (activePopup != null)
            {
                ToolStripDropDown p = activePopup;
                activePopup = null;
                p.Close();
                p.Dispose();
            }
            if (menuOpen)
            {
                menuOpen = false;
                Invalidate();
            }
        }

        private void OpenPopup()
        {
            if (items.Count == 0) return;
            ClosePopup();

            int rowH = Math.Max((int)Math.Round(32f * dpiScale), ItemHeight + (int)Math.Round(10f * dpiScale));
            int pad = (int)Math.Round(5f * dpiScale);
            int popW = Math.Max(Width, (int)Math.Round(150f * dpiScale));
            int popH = pad * 2 + items.Count * rowH;

            var listCtrl = new NoirDropdownList(items, selectedIndex, Font, dpiScale, rowH, pad);
            listCtrl.Size = new Size(popW, popH);
            listCtrl.ItemPicked += delegate(int picked)
            {
                ClosePopup();
                SelectedIndex = picked;
            };

            var host = new ToolStripControlHost(listCtrl)
            {
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                AutoSize = false,
                Size = listCtrl.Size
            };
            var popup = new ToolStripDropDown
            {
                AutoSize = false,
                Size = listCtrl.Size,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                BackColor = Color.FromArgb(18, 18, 18),
                DropShadowEnabled = true
            };
            popup.Items.Add(host);
            popup.Closed += delegate
            {
                menuOpen = false;
                activePopup = null;
                Invalidate();
            };

            activePopup = popup;
            menuOpen = true;
            Invalidate();
            popup.Show(this, new Point(0, Height + (int)Math.Round(4f * dpiScale)));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Color outerBg = Parent != null && Parent.BackColor != Color.Transparent ? Parent.BackColor : NoirPalette.GlassWindowBg;
            using (var ob = new SolidBrush(outerBg))
                g.FillRectangle(ob, ClientRectangle);

            float radius = 9f * dpiScale;
            RectangleF rect = new RectangleF(0.5f, 0.5f, Math.Max(2f, Width - 1.5f), Math.Max(2f, Height - 1.5f));
            Color fill = !Enabled
                ? Color.FromArgb(14, 14, 14)
                : (menuOpen ? Color.FromArgb(18, 18, 18) : (hovered ? Color.FromArgb(14, 14, 14) : NoirPalette.InputBg));
            Color border = !Enabled
                ? Color.FromArgb(28, 28, 28)
                : (menuOpen || Focused ? NoirPalette.Ink : (hovered ? NoirPalette.InputBorderHover : NoirPalette.InputBorder));

            using (GraphicsPath path = NoirPalette.RoundedRect(rect, radius))
            {
                using (var bg = new SolidBrush(fill)) g.FillPath(bg, path);
                using (var pen = new Pen(border, (menuOpen || Focused) ? 1.2f : 1f)) g.DrawPath(pen, path);
            }

            int arrowArea = Math.Max((int)Math.Round(26f * dpiScale), Height);
            int padLeft = (int)Math.Round(11f * dpiScale);
            string text = (selectedIndex >= 0 && selectedIndex < items.Count) ? items[selectedIndex] : String.Empty;
            Rectangle textRect = new Rectangle(padLeft, 0, Math.Max(4, Width - arrowArea - padLeft), Height);
            TextRenderer.DrawText(g, text, Font, textRect,
                Enabled ? NoirPalette.InkBody : NoirPalette.InkMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            // Clean monochrome chevron (points up when open, down when closed)
            float cx = Width - arrowArea * 0.5f;
            float cy = Height * 0.5f;
            float sz = Math.Max(3.6f, 4.2f * dpiScale);
            using (var pen = new Pen(Enabled ? (menuOpen || hovered ? NoirPalette.Ink : NoirPalette.InkSecondary) : NoirPalette.InkMuted, Math.Max(1.35f, 1.45f * dpiScale)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                if (menuOpen)
                {
                    g.DrawLine(pen, cx - sz, cy + sz * 0.35f, cx, cy - sz * 0.55f);
                    g.DrawLine(pen, cx, cy - sz * 0.55f, cx + sz, cy + sz * 0.35f);
                }
                else
                {
                    g.DrawLine(pen, cx - sz, cy - sz * 0.35f, cx, cy + sz * 0.55f);
                    g.DrawLine(pen, cx, cy + sz * 0.55f, cx + sz, cy - sz * 0.35f);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) ClosePopup();
            base.Dispose(disposing);
        }
    }

    internal sealed class NoirDropdownList : Control
    {
        private readonly List<string> items;
        private readonly int currentIndex;
        private readonly float dpiScale;
        private readonly int rowHeight;
        private readonly int pad;
        private int hoverIndex = -1;

        internal event Action<int> ItemPicked;

        internal NoirDropdownList(List<string> list, int selected, Font font, float scale, int itemRowH, int innerPad)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            items = list;
            currentIndex = selected;
            Font = font;
            dpiScale = scale;
            rowHeight = itemRowH;
            pad = innerPad;
            BackColor = Color.FromArgb(18, 18, 18);
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = (e.Y - pad) / Math.Max(1, rowHeight);
            if (idx < 0 || idx >= items.Count) idx = -1;
            if (idx != hoverIndex) { hoverIndex = idx; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverIndex != -1) { hoverIndex = -1; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            int idx = (e.Y - pad) / Math.Max(1, rowHeight);
            if (idx >= 0 && idx < items.Count && ItemPicked != null)
                ItemPicked(idx);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            using (var bg = new SolidBrush(Color.FromArgb(18, 18, 18)))
                g.FillRectangle(bg, ClientRectangle);
            using (var border = new Pen(Color.FromArgb(52, 52, 52), 1f))
                g.DrawRectangle(border, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f);

            for (int i = 0; i < items.Count; i++)
            {
                bool isSel = (i == currentIndex);
                bool isHov = (i == hoverIndex);
                RectangleF rr = new RectangleF(pad, pad + i * rowHeight, Width - pad * 2, rowHeight - 1);
                if (isHov || isSel)
                {
                    using (GraphicsPath rp = NoirPalette.RoundedRect(rr, 7f * dpiScale))
                    using (var rb = new SolidBrush(isHov ? Color.FromArgb(42, 42, 42) : Color.FromArgb(30, 30, 30)))
                        g.FillPath(rb, rp);
                }
                int textLeft = pad + (int)Math.Round(10f * dpiScale);
                int checkSpace = (int)Math.Round(22f * dpiScale);
                Rectangle tr = new Rectangle(textLeft, (int)rr.Y, Math.Max(10, Width - textLeft - pad - checkSpace), (int)rr.Height);
                TextRenderer.DrawText(g, items[i], Font, tr, isSel || isHov ? NoirPalette.Ink : NoirPalette.InkBody,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                if (isSel)
                {
                    float cx = Width - pad - (int)Math.Round(13f * dpiScale);
                    float cy = rr.Y + rr.Height * 0.5f;
                    float s = 3.8f * dpiScale;
                    using (var pen = new Pen(NoirPalette.Ink, Math.Max(1.5f, 1.5f * dpiScale)))
                    {
                        pen.StartCap = LineCap.Round;
                        pen.EndCap = LineCap.Round;
                        pen.LineJoin = LineJoin.Round;
                        g.DrawLine(pen, cx - s, cy, cx - s * 0.25f, cy + s * 0.75f);
                        g.DrawLine(pen, cx - s * 0.25f, cy + s * 0.75f, cx + s, cy - s * 0.65f);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Minimalist single-edition Noir showcase card for R5M V1.0 Small (Raycast monogram + clean metadata).
    /// </summary>
    internal sealed class NoirEditionShowcase : Control
    {
        private float dpiScale = 1.0f;
        private string editionTitle = "R5M V1.0 Small";
        private string sizeBadge = "约 9 GB";
        private string versionLine = "准备检测最新版本…";
        private string pathLine = String.Empty;

        internal NoirEditionShowcase()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = NoirPalette.GlassWindowBg;
            TabStop = false;
        }

        internal float DpiScale
        {
            get { return dpiScale; }
            set { dpiScale = Math.Max(1.0f, value); Invalidate(); }
        }

        internal string EditionTitle
        {
            get { return editionTitle; }
            set { if (editionTitle != value) { editionTitle = value ?? String.Empty; Invalidate(); } }
        }

        internal string SizeBadge
        {
            get { return sizeBadge; }
            set { if (sizeBadge != value) { sizeBadge = value ?? String.Empty; Invalidate(); } }
        }

        internal string VersionLine
        {
            get { return versionLine; }
            set { if (versionLine != value) { versionLine = value ?? String.Empty; Invalidate(); } }
        }

        internal string PathLine
        {
            get { return pathLine; }
            set { if (pathLine != value) { pathLine = value ?? String.Empty; Invalidate(); } }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Color bg = Parent != null ? Parent.BackColor : NoirPalette.GlassWindowBg;
            using (var b = new SolidBrush(bg)) g.FillRectangle(b, ClientRectangle);

            int padX = (int)Math.Round(22f * dpiScale);
            int innerW = Math.Max(120, Width - padX * 2);

            using (Font monoBadgeF = NoirPalette.Mono(12f, dpiScale, FontStyle.Bold))
            using (Font titleF = NoirPalette.Sans(18f, dpiScale, FontStyle.Bold))
            using (Font pillF = NoirPalette.Mono(10.5f, dpiScale, FontStyle.Bold))
            using (Font subF = NoirPalette.Mono(11.5f, dpiScale, FontStyle.Regular))
            {
                int iconSz = (int)Math.Round(40f * dpiScale);
                int pathH = (int)Math.Round(22f * dpiScale);
                int blockGap = (int)Math.Round(22f * dpiScale);
                int totalH = iconSz + blockGap + pathH;
                int topY = Math.Max((int)Math.Round(16f * dpiScale), (Height - totalH) / 2);

                // Identity row: inverted pure-white [V1] monogram + R5M V1.0 Small + size/status pill
                RectangleF iconR = new RectangleF(padX, topY, iconSz, iconSz);
                using (GraphicsPath ip = NoirPalette.RoundedRect(iconR, 10f * dpiScale))
                using (var ib = new SolidBrush(NoirPalette.Ink))
                    g.FillPath(ib, ip);
                TextRenderer.DrawText(g, "V1", monoBadgeF, Rectangle.Round(iconR), NoirPalette.CtaInk,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

                int badgeW = 0;
                if (!String.IsNullOrEmpty(sizeBadge))
                {
                    Size bSz = TextRenderer.MeasureText(sizeBadge, pillF, new Size(int.MaxValue, int.MaxValue),
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                    badgeW = bSz.Width + (int)Math.Round(16f * dpiScale);
                    int bh = (int)Math.Round(22f * dpiScale);
                    RectangleF br = new RectangleF(Width - padX - badgeW, topY + (iconSz - bh) / 2, badgeW, bh);
                    using (GraphicsPath bp = NoirPalette.RoundedRect(br, bh * 0.5f))
                    {
                        using (var bb = new SolidBrush(Color.FromArgb(26, 26, 26))) g.FillPath(bb, bp);
                        using (var bpen = new Pen(Color.FromArgb(54, 54, 54), 1f)) g.DrawPath(bpen, bp);
                    }
                    TextRenderer.DrawText(g, sizeBadge, pillF, Rectangle.Round(br), NoirPalette.InkBody,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                }

                int titleX = padX + iconSz + (int)Math.Round(14f * dpiScale);
                int titleW = Math.Max(60, Width - padX - badgeW - titleX - (int)Math.Round(8f * dpiScale));
                Rectangle titleRect = new Rectangle(titleX, topY, titleW, (int)Math.Round(24f * dpiScale));
                TextRenderer.DrawText(g, editionTitle, titleF, titleRect, NoirPalette.Ink,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                Rectangle verRect = new Rectangle(titleX, topY + (int)Math.Round(23f * dpiScale), titleW, (int)Math.Round(18f * dpiScale));
                TextRenderer.DrawText(g, versionLine, subF, verRect, NoirPalette.InkSecondary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                // Subtle divider + clean directory line
                int divY = topY + iconSz + (int)Math.Round(12f * dpiScale);
                using (var pen = new Pen(Color.FromArgb(26, 26, 26), 1f))
                    g.DrawLine(pen, padX, divY, Width - padX, divY);

                int pathY = divY + (int)Math.Round(10f * dpiScale);
                Rectangle pathRect = new Rectangle(padX, pathY, innerW, pathH);
                string displayPath = String.IsNullOrWhiteSpace(pathLine) ? "尚未设置安装目录" : ("目录：" + pathLine);
                TextRenderer.DrawText(g, displayPath, subF, pathRect, NoirPalette.InkMuted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }
    }

    /// <summary>
    /// Sleek right-edge floating glass pull tab that slides out the hidden Tools & Languages drawer.
    /// </summary>
    internal sealed class NoirDrawerHandle : Control
    {
        private bool hovered;
        private bool drawerOpen;
        private float dpiScale = 1.0f;

        internal NoirDrawerHandle()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = NoirPalette.Bg;
            Text = "工具与语言";
            AccessibleName = "工具与语言侧拉框";
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        internal bool DrawerOpen
        {
            get { return drawerOpen; }
            set { if (drawerOpen != value) { drawerOpen = value; Invalidate(); } }
        }

        internal float DpiScale
        {
            get { return dpiScale; }
            set { dpiScale = Math.Max(1.0f, value); Invalidate(); }
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { e.Handled = true; OnClick(EventArgs.Empty); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (var ob = new SolidBrush(NoirPalette.Bg))
                g.FillRectangle(ob, ClientRectangle);

            float r = 11f * dpiScale;
            RectangleF rect = new RectangleF(1f, 1f, Width + r, Math.Max(2f, Height - 2.5f));
            Color fill = hovered ? Color.FromArgb(30, 30, 30) : Color.FromArgb(18, 18, 18);
            Color border = hovered ? Color.FromArgb(88, 255, 255, 255) : Color.FromArgb(46, 255, 255, 255);

            using (GraphicsPath path = NoirPalette.RoundedRect(rect, r))
            {
                using (var bg = new SolidBrush(fill)) g.FillPath(bg, path);
                using (var pen = new Pen(border, 1f)) g.DrawPath(pen, path);
            }

            float cx = Width * 0.52f;
            float topCy = (int)Math.Round(20f * dpiScale);
            float sz = 4.2f * dpiScale;
            Color ink = hovered ? NoirPalette.Ink : Color.FromArgb(186, 186, 186);
            using (var pen = new Pen(ink, Math.Max(1.4f, 1.5f * dpiScale)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                if (drawerOpen)
                {
                    g.DrawLine(pen, cx - sz * 0.4f, topCy - sz, cx + sz * 0.5f, topCy);
                    g.DrawLine(pen, cx + sz * 0.5f, topCy, cx - sz * 0.4f, topCy + sz);
                }
                else
                {
                    g.DrawLine(pen, cx + sz * 0.4f, topCy - sz, cx - sz * 0.5f, topCy);
                    g.DrawLine(pen, cx - sz * 0.5f, topCy, cx + sz * 0.4f, topCy + sz);
                }
            }

            // Crisp stacked vertical Chinese micro-label ("工 / 具 / 栏")
            string[] chars = { "工", "具", "栏" };
            using (Font f = NoirPalette.Sans(10.5f, dpiScale, FontStyle.Bold))
            {
                int startY = (int)Math.Round(34f * dpiScale);
                int stepY = (int)Math.Round(17f * dpiScale);
                for (int i = 0; i < chars.Length; i++)
                {
                    Rectangle cr = new Rectangle(0, startY + i * stepY, Width, stepY);
                    TextRenderer.DrawText(g, chars[i], f, cr, ink,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                }
            }
        }
    }

    /// <summary>
    /// Slide-out Noir Optical-Glass Drawer panel with subtle left specular border.
    /// </summary>
    internal sealed class NoirSlideDrawer : Panel
    {
        private float dpiScale = 1.0f;

        internal NoirSlideDrawer()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.FromArgb(13, 13, 13);
            AutoScroll = true;
        }

        internal float DpiScale
        {
            get { return dpiScale; }
            set { dpiScale = Math.Max(1.0f, value); Invalidate(); }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NoirWin32.ApplyDarkScrollbar(Handle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var leftBorder = new Pen(Color.FromArgb(62, 255, 255, 255), 1f))
                e.Graphics.DrawLine(leftBorder, 0, 0, 0, Height);
            using (var topBorder = new Pen(Color.FromArgb(30, 255, 255, 255), 1f))
                e.Graphics.DrawLine(topBorder, 0, 0, Width, 0);
        }
    }

    /// <summary>
    /// Monochrome picker dialog used when Auto-Detect finds multiple valid local game directories.
    /// </summary>
    internal sealed class NoirChoiceDialog : Form
    {
        private int pickedIndex = -1;

        private NoirChoiceDialog(string title, string subtitle, List<Tuple<string, string>> options, float dpiScale)
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            Text = title;
            BackColor = NoirPalette.Bg;
            ForeColor = NoirPalette.Ink;

            int w = (int)Math.Round(520f * dpiScale);
            int pad = (int)Math.Round(22f * dpiScale);
            int innerW = w - pad * 2;
            Font titleF = NoirPalette.Sans(16f, dpiScale, FontStyle.Bold);
            Font subF = NoirPalette.Sans(12f, dpiScale, FontStyle.Regular);
            Font btnF = NoirPalette.Sans(12f, dpiScale, FontStyle.Bold);

            int y = pad;
            var titleLbl = new Label { Text = title, Font = titleF, ForeColor = NoirPalette.Ink, BackColor = NoirPalette.Bg, Bounds = new Rectangle(pad, y, innerW, (int)Math.Round(26f * dpiScale)), UseMnemonic = false };
            y += (int)Math.Round(30f * dpiScale);
            var subLbl = new Label { Text = subtitle, Font = subF, ForeColor = NoirPalette.InkSecondary, BackColor = NoirPalette.Bg, Bounds = new Rectangle(pad, y, innerW, (int)Math.Round(22f * dpiScale)), UseMnemonic = false };
            y += (int)Math.Round(30f * dpiScale);
            Controls.AddRange(new Control[] { titleLbl, subLbl });

            int rowH = (int)Math.Round(42f * dpiScale);
            int maxShow = Math.Min(options.Count, 5);
            for (int i = 0; i < maxShow; i++)
            {
                int idx = i;
                string label = options[i].Item1 + "  —  " + options[i].Item2;
                var btn = new NoirPillButton(label, i == 0 ? NoirButtonKind.Primary : NoirButtonKind.Soft)
                {
                    Font = btnF,
                    DpiScale = dpiScale,
                    Bounds = new Rectangle(pad, y, innerW, rowH)
                };
                btn.Click += delegate { pickedIndex = idx; DialogResult = DialogResult.OK; Close(); };
                Controls.Add(btn);
                y += rowH + (int)Math.Round(8f * dpiScale);
            }

            var cancelBtn = new NoirPillButton("取消", NoirButtonKind.Ghost)
            {
                Font = btnF,
                DpiScale = dpiScale
            };
            int cw = cancelBtn.MeasureIdealWidth(76, 14);
            cancelBtn.Bounds = new Rectangle(w - pad - cw, y + (int)Math.Round(6f * dpiScale), cw, (int)Math.Round(32f * dpiScale));
            cancelBtn.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(cancelBtn);

            ClientSize = new Size(w, cancelBtn.Bottom + pad);
            FormClosed += delegate { titleF.Dispose(); subF.Dispose(); btnF.Dispose(); };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NoirWin32.ApplyDarkTitleBar(Handle);
        }

        internal static int Pick(IWin32Window owner, string title, string subtitle, List<Tuple<string, string>> options, float dpiScale)
        {
            using (var dlg = new NoirChoiceDialog(title, subtitle, options, dpiScale))
                return dlg.ShowDialog(owner) == DialogResult.OK ? dlg.pickedIndex : -1;
        }
    }

    internal sealed class NoirToast : Control
    {
        private readonly Timer hideTimer = new Timer { Interval = 3400 };
        private float dpiScale = 1.0f;

        internal NoirToast()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Visible = false;
            BackColor = NoirPalette.Bg;
            hideTimer.Tick += delegate { hideTimer.Stop(); Visible = false; };
        }

        internal float DpiScale
        {
            get { return dpiScale; }
            set { dpiScale = Math.Max(1.0f, value); }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NoirWin32.ApplyDarkScrollbar(Handle);
        }

        internal void ShowMessage(string message, Control owner)
        {
            if (String.IsNullOrWhiteSpace(message) || owner == null) return;
            Text = message;
            Font = NoirPalette.Sans(12.5f, dpiScale, FontStyle.Bold);
            Size sz = TextRenderer.MeasureText(message, Font, new Size((int)Math.Round(520f * dpiScale), int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            int padX = (int)Math.Round(20f * dpiScale);
            int h = (int)Math.Round(38f * dpiScale);
            int w = Math.Min(owner.ClientSize.Width - (int)Math.Round(48f * dpiScale), sz.Width + padX * 2);
            Size = new Size(Math.Max((int)Math.Round(120f * dpiScale), w), h);
            Location = new Point(owner.ClientSize.Width - Width - (int)Math.Round(24f * dpiScale),
                owner.ClientSize.Height - Height - (int)Math.Round(80f * dpiScale));
            Visible = true;
            BringToFront();
            Invalidate();
            hideTimer.Stop();
            hideTimer.Start();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var ob = new SolidBrush(NoirPalette.Bg)) g.FillRectangle(ob, ClientRectangle);
            RectangleF rect = new RectangleF(1f, 1f, Math.Max(2f, Width - 2.5f), Math.Max(2f, Height - 2.5f));
            using (GraphicsPath path = NoirPalette.RoundedRect(rect, rect.Height * 0.5f))
            using (var bg = new SolidBrush(NoirPalette.CtaBg))
                g.FillPath(bg, path);
            TextRenderer.DrawText(g, Text ?? String.Empty, Font, ClientRectangle, NoirPalette.CtaInk,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { hideTimer.Stop(); hideTimer.Dispose(); }
            base.Dispose(disposing);
        }
    }

    internal sealed class NoirConfirmDialog : Form
    {
        private NoirConfirmDialog(string title, string message, string confirmLabel, string cancelLabel, float dpiScale)
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            Text = title;
            BackColor = NoirPalette.Bg;
            ForeColor = NoirPalette.Ink;

            int w = (int)Math.Round(460f * dpiScale);
            int pad = (int)Math.Round(24f * dpiScale);
            Font titleF = NoirPalette.Sans(17f, dpiScale, FontStyle.Bold);
            Font bodyF = NoirPalette.Sans(13f, dpiScale, FontStyle.Regular);
            Font btnF = NoirPalette.Sans(13f, dpiScale, FontStyle.Bold);

            int textW = w - pad * 2;
            Size bodySz = TextRenderer.MeasureText(message, bodyF, new Size(textW, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            int titleH = (int)Math.Round(28f * dpiScale);
            int btnH = (int)Math.Round(36f * dpiScale);
            int h = pad + titleH + (int)Math.Round(12f * dpiScale) + bodySz.Height + (int)Math.Round(24f * dpiScale) + btnH + pad;
            ClientSize = new Size(w, h);

            var titleLbl = new Label
            {
                Text = title,
                Font = titleF,
                ForeColor = NoirPalette.Ink,
                BackColor = NoirPalette.Bg,
                Bounds = new Rectangle(pad, pad, textW, titleH),
                UseMnemonic = false
            };
            var bodyLbl = new Label
            {
                Text = message,
                Font = bodyF,
                ForeColor = NoirPalette.InkSecondary,
                BackColor = NoirPalette.Bg,
                Bounds = new Rectangle(pad, pad + titleH + (int)Math.Round(12f * dpiScale), textW, bodySz.Height + (int)Math.Round(6f * dpiScale)),
                UseMnemonic = false
            };

            var confirmBtn = new NoirPillButton(confirmLabel, NoirButtonKind.Primary) { Font = btnF, DpiScale = dpiScale };
            var cancelBtn = new NoirPillButton(cancelLabel, NoirButtonKind.Soft) { Font = btnF, DpiScale = dpiScale };
            int cw = confirmBtn.MeasureIdealWidth(96, 18);
            int xw = cancelBtn.MeasureIdealWidth(84, 16);
            int gap = (int)Math.Round(10f * dpiScale);
            int btnY = ClientSize.Height - pad - btnH;
            confirmBtn.SetBounds(ClientSize.Width - pad - cw, btnY, cw, btnH);
            cancelBtn.SetBounds(confirmBtn.Left - gap - xw, btnY, xw, btnH);
            confirmBtn.Click += delegate { DialogResult = DialogResult.Yes; Close(); };
            cancelBtn.Click += delegate { DialogResult = DialogResult.No; Close(); };

            Controls.AddRange(new Control[] { titleLbl, bodyLbl, cancelBtn, confirmBtn });
            FormClosed += delegate
            {
                titleF.Dispose();
                bodyF.Dispose();
                btnF.Dispose();
            };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NoirWin32.ApplyDarkTitleBar(Handle);
        }

        internal static bool Confirm(IWin32Window owner, string title, string message, string confirmLabel, string cancelLabel, float dpiScale)
        {
            using (var dlg = new NoirConfirmDialog(title, message, confirmLabel, cancelLabel, dpiScale))
                return dlg.ShowDialog(owner) == DialogResult.Yes;
        }
    }

    internal sealed class NoirInstallLocationDialog : Form
    {
        private const string OwnerMarker = ".r5m-owner-v1-7e2042a7";
        private readonly NoirTextField pathInput;
        private readonly Label statusLbl;
        private readonly NoirPillButton startBtn;
        private readonly long requiredBytes;
        private string selectedPath;

        private NoirInstallLocationDialog(string initialPath, long requiredBytes, float dpiScale)
        {
            this.requiredBytes = Math.Max(0L, requiredBytes);

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            KeyPreview = true;
            Text = "选择安装位置";
            BackColor = NoirPalette.Bg;
            ForeColor = NoirPalette.Ink;

            int w = (int)Math.Round(540f * dpiScale);
            int pad = (int)Math.Round(22f * dpiScale);
            int innerW = w - pad * 2;
            Font titleF = NoirPalette.Sans(16f, dpiScale, FontStyle.Bold);
            Font monoF = NoirPalette.Mono(11.5f, dpiScale, FontStyle.Regular);
            Font infoF = NoirPalette.Sans(11.5f, dpiScale, FontStyle.Regular);
            Font btnF = NoirPalette.Sans(12.5f, dpiScale, FontStyle.Bold);

            int y = pad;
            var titleLbl = new Label
            {
                Text = "选择安装位置",
                Font = titleF,
                ForeColor = NoirPalette.Ink,
                BackColor = NoirPalette.Bg,
                Bounds = new Rectangle(pad, y, innerW, (int)Math.Round(26f * dpiScale)),
                UseMnemonic = false
            };
            y += (int)Math.Round(34f * dpiScale);

            int inputH = (int)Math.Round(34f * dpiScale);
            var browseBtn = new NoirPillButton("浏览", NoirButtonKind.Soft) { Font = btnF, DpiScale = dpiScale };
            int bw = browseBtn.MeasureIdealWidth(76, 16);
            int gap = (int)Math.Round(10f * dpiScale);

            pathInput = new NoirTextField("安装目录", false)
            {
                Font = monoF,
                DpiScale = dpiScale,
                BackColor = NoirPalette.Bg,
                Text = initialPath ?? String.Empty,
                Bounds = new Rectangle(pad, y, Math.Max((int)Math.Round(200f * dpiScale), innerW - bw - gap), inputH)
            };
            browseBtn.Bounds = new Rectangle(pathInput.Right + gap, y, bw, inputH);
            y += inputH + (int)Math.Round(10f * dpiScale);

            statusLbl = new Label
            {
                Font = infoF,
                ForeColor = NoirPalette.InkSecondary,
                BackColor = NoirPalette.Bg,
                Bounds = new Rectangle(pad, y, innerW, (int)Math.Round(22f * dpiScale)),
                AutoEllipsis = true,
                UseMnemonic = false
            };
            y += (int)Math.Round(34f * dpiScale);

            int btnH = (int)Math.Round(36f * dpiScale);
            startBtn = new NoirPillButton("开始下载", NoirButtonKind.Primary) { Font = btnF, DpiScale = dpiScale };
            var cancelBtn = new NoirPillButton("取消", NoirButtonKind.Soft) { Font = btnF, DpiScale = dpiScale };
            int sw = startBtn.MeasureIdealWidth(104, 18);
            int cw = cancelBtn.MeasureIdealWidth(80, 16);
            startBtn.Bounds = new Rectangle(w - pad - sw, y, sw, btnH);
            cancelBtn.Bounds = new Rectangle(startBtn.Left - gap - cw, y, cw, btnH);

            ClientSize = new Size(w, startBtn.Bottom + pad);

            browseBtn.Click += delegate
            {
                using (var picker = new FolderBrowserDialog { Description = "选择安装目录", ShowNewFolderButton = true })
                {
                    string cur = (pathInput.Text ?? String.Empty).Trim();
                    if (IsLocalPath(cur))
                    {
                        string probe = cur;
                        while (!String.IsNullOrEmpty(probe) && !Directory.Exists(probe))
                            probe = Path.GetDirectoryName(probe);
                        if (!String.IsNullOrEmpty(probe) && Directory.Exists(probe))
                            picker.SelectedPath = probe;
                    }
                    if (picker.ShowDialog(this) == DialogResult.OK && !String.IsNullOrWhiteSpace(picker.SelectedPath))
                    {
                        pathInput.Text = NormalizeInstallFolder(picker.SelectedPath);
                    }
                }
            };

            pathInput.TextChanged += delegate { ValidateAndUpdate(); };
            startBtn.Click += delegate
            {
                if (ValidateAndUpdate())
                {
                    selectedPath = (pathInput.Text ?? String.Empty).Trim();
                    DialogResult = DialogResult.OK;
                    Close();
                }
            };
            cancelBtn.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };

            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    DialogResult = DialogResult.Cancel;
                    Close();
                }
                else if (e.KeyCode == Keys.Return && startBtn.Enabled)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    if (ValidateAndUpdate())
                    {
                        selectedPath = (pathInput.Text ?? String.Empty).Trim();
                        DialogResult = DialogResult.OK;
                        Close();
                    }
                }
            };

            Controls.AddRange(new Control[] { titleLbl, pathInput, browseBtn, statusLbl, cancelBtn, startBtn });
            FormClosed += delegate
            {
                titleF.Dispose();
                monoF.Dispose();
                infoF.Dispose();
                btnF.Dispose();
            };

            ValidateAndUpdate();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NoirWin32.ApplyDarkTitleBar(Handle);
        }

        private bool ValidateAndUpdate()
        {
            string raw = (pathInput.Text ?? String.Empty).Trim();
            if (!IsLocalPath(raw))
            {
                statusLbl.ForeColor = NoirPalette.ErrorInk;
                statusLbl.Text = "请选择本地磁盘目录（如 D:\\R5M）";
                startBtn.Enabled = false;
                return false;
            }
            string full;
            try { full = Path.GetFullPath(raw); }
            catch (Exception)
            {
                statusLbl.ForeColor = NoirPalette.ErrorInk;
                statusLbl.Text = "目录路径格式无效";
                startBtn.Enabled = false;
                return false;
            }

            string vol = Path.GetPathRoot(full);
            if (String.Equals(full.TrimEnd('\\'), vol.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                statusLbl.ForeColor = NoirPalette.ErrorInk;
                statusLbl.Text = "不能直接安装在磁盘根目录，请使用子目录（如 " + vol + "R5M）";
                startBtn.Enabled = false;
                return false;
            }

            try
            {
                var drive = new DriveInfo(vol);
                if (!drive.IsReady)
                {
                    statusLbl.ForeColor = NoirPalette.ErrorInk;
                    statusLbl.Text = vol + " 磁盘不可用";
                    startBtn.Enabled = false;
                    return false;
                }
                if (!String.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                {
                    statusLbl.ForeColor = NoirPalette.ErrorInk;
                    statusLbl.Text = vol + " 为 " + drive.DriveFormat + " 格式，需 NTFS 磁盘（支持稀疏与压缩省空间）";
                    startBtn.Enabled = false;
                    return false;
                }
                if (IsNonEmptyForeignFolder(full))
                {
                    statusLbl.ForeColor = NoirPalette.ErrorInk;
                    statusLbl.Text = "该目录已有其他文件，请改为空目录（如 " + Path.Combine(full, "R5M") + "）";
                    startBtn.Enabled = false;
                    return false;
                }

                long free = drive.AvailableFreeSpace;
                long recommended = Math.Max(requiredBytes, 25L * 1024 * 1024 * 1024);
                bool cannotFit = requiredBytes > 0 && free < requiredBytes;
                bool tight = !cannotFit && free < recommended;
                if (cannotFit)
                {
                    statusLbl.ForeColor = NoirPalette.ErrorInk;
                    statusLbl.Text = vol + " 可用 " + FormatBytes(free) + "，空间不足";
                    startBtn.Enabled = false;
                    return false;
                }
                statusLbl.ForeColor = tight ? NoirPalette.WarnInk : NoirPalette.InkSecondary;
                statusLbl.Text = vol + " 可用 " + FormatBytes(free) + (tight ? "（建议 ≥ 25 GB）" : " · 空间充足（NTFS 自动空间优化）");
                startBtn.Enabled = true;
                return true;
            }
            catch (Exception)
            {
                statusLbl.ForeColor = NoirPalette.ErrorInk;
                statusLbl.Text = "无法读取磁盘信息";
                startBtn.Enabled = false;
                return false;
            }
        }

        internal static string NormalizeInstallFolder(string picked)
        {
            if (String.IsNullOrWhiteSpace(picked)) return picked;
            string full;
            try { full = Path.GetFullPath(picked.Trim()); }
            catch (Exception) { return picked.Trim(); }

            string vol = Path.GetPathRoot(full);
            bool isRoot = String.Equals(full.TrimEnd('\\'), vol.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            if (!isRoot && !IsNonEmptyForeignFolder(full))
                return full;

            string sub = Path.Combine(full, "R5M");
            if (!IsNonEmptyForeignFolder(sub))
                return sub;
            return Path.Combine(full, "R5M_Game");
        }

        private static bool IsLocalPath(string value)
        {
            return !String.IsNullOrEmpty(value) && value.Length >= 3 &&
                ((value[0] >= 'A' && value[0] <= 'Z') || (value[0] >= 'a' && value[0] <= 'z')) &&
                value[1] == ':' && (value[2] == '\\' || value[2] == '/');
        }

        private static bool IsNonEmptyForeignFolder(string path)
        {
            try
            {
                if (!Directory.Exists(path)) return false;
                if (File.Exists(Path.Combine(path, OwnerMarker))) return false;
                using (var en = Directory.EnumerateFileSystemEntries(path).GetEnumerator())
                    return en.MoveNext();
            }
            catch (Exception) { return false; }
        }

        private static string FormatBytes(long value)
        {
            double v = value;
            foreach (string u in new[] { "B", "KB", "MB", "GB" })
            {
                if (v < 1000 || u == "GB") return v.ToString("0.#", CultureInfo.InvariantCulture) + " " + u;
                v /= 1000;
            }
            return value.ToString(CultureInfo.InvariantCulture) + " B";
        }

        internal static string Pick(IWin32Window owner, string initialPath, long requiredBytes, float dpiScale)
        {
            using (var dlg = new NoirInstallLocationDialog(initialPath, requiredBytes, dpiScale))
                return dlg.ShowDialog(owner) == DialogResult.OK ? dlg.selectedPath : null;
        }
    }
}
