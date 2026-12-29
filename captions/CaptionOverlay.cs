using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace Ufc4Captions {
static class Program {
    [STAThread] static int Main(string[] args) {
        string home = AppDomain.CurrentDomain.BaseDirectory;
        try {
            Native.SetProcessDPIAware();
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            if (Array.IndexOf(args, "--watch") < 0) return 2;
            string settingsPath = Value(args, "--settings") ?? Path.Combine(home, "caption-settings.json");
            OverlaySettings settings = JsonFiles.Settings(settingsPath);
            string root = Path.GetDirectoryName(Path.GetFullPath(settingsPath));
            string indexPath = Path.GetFullPath(Path.Combine(root, Value(args, "--index") ?? settings.index_file));
            string eventsPath = Path.GetFullPath(Path.Combine(root, Value(args, "--events") ?? settings.events_file));
            CaptionIndex index = JsonFiles.Index(indexPath);
            string pidText = Value(args, "--pid"), creationText = Value(args, "--creation-filetime");
            if ((pidText == null) != (creationText == null)) throw new ArgumentException("--pid and --creation-filetime are required together.");
            bool created;
            using (Mutex mutex = new Mutex(true, "Local\\UFC4BilingualCaptionOverlayV1", out created)) {
                if (!created) return 0;
                using (PidLifetime lifetime = pidText == null ? null : PidLifetime.Open(UInt32.Parse(pidText, CultureInfo.InvariantCulture), UInt64.Parse(creationText, CultureInfo.InvariantCulture), settings.game_exe))
                using (CaptionForm form = new CaptionForm(settings, index, eventsPath, Path.Combine(home, "caption-overlay.log"), lifetime)) { IntPtr h = form.Handle; Application.Run(); }
            }
            return 0;
        } catch (Exception e) { try { File.AppendAllText(Path.Combine(home, "caption-overlay-error.log"), DateTime.UtcNow.ToString("o") + " " + e + Environment.NewLine, Encoding.UTF8); } catch { } return 1; }
    }
    static string Value(string[] a, string key) { int n = Array.IndexOf(a, key); if (n < 0) return null; if (n + 1 == a.Length) throw new ArgumentException("Missing value for " + key); return a[n + 1]; }
}
public static class CaptionRenderer {
    public static float RussianFontPoints(float englishPoints, OverlaySettings settings) {
        return Math.Min(englishPoints - 2, Math.Max(14, settings.russian_font_points * englishPoints / settings.font_points));
    }
    public static Bitmap Render(ActiveCaption caption, OverlaySettings settings, int width) {
        return Render(caption, settings, width, null);
    }
    public static Bitmap Render(ActiveCaption caption, OverlaySettings settings, int width, CaptionPresentationProfile profile) {
        width = Math.Max(400, width);
        float points = caption.CueIndex >= 0 ? FittingFontPoints(caption, settings, width) : settings.font_points;
        if (points <= 0) throw new InvalidDataException("Cue cannot fit two lines per language; shorten its offline segmentation.");
        using (Font en = new Font("Segoe UI Semibold", points, FontStyle.Regular, GraphicsUnit.Point))
        using (Font ru = new Font("Segoe UI", RussianFontPoints(points, settings), FontStyle.Regular, GraphicsUnit.Point))
        using (Bitmap measure = new Bitmap(1, 1))
        using (Graphics g = Graphics.FromImage(measure)) {
            int textWidth = width - 48;
            float enLine = en.GetHeight(g), ruLine = ru.GetHeight(g);
            SizeF enSize = g.MeasureString(caption.English, en, textWidth), ruSize = g.MeasureString(caption.Russian, ru, textWidth);
            int enHeight = Math.Max((int)Math.Ceiling(enLine), Math.Min((int)Math.Ceiling(enLine * 2.2), (int)Math.Ceiling(enSize.Height)));
            int ruHeight = Math.Max((int)Math.Ceiling(ruLine), Math.Min((int)Math.Ceiling(ruLine * 2.2), (int)Math.Ceiling(ruSize.Height)));
            int height = enHeight + ruHeight + 26;
            int plateWidth = Math.Min(width - 4, Math.Max(180, (int)Math.Ceiling(Math.Max(enSize.Width, ruSize.Width)) + 48));
            Bitmap image = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            using (Graphics paint = Graphics.FromImage(image)) {
                paint.Clear(Color.Transparent); paint.SmoothingMode = SmoothingMode.AntiAlias; paint.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (GraphicsPath path = Rounded(new RectangleF((width - plateWidth) / 2f, 2, plateWidth, height - 4), 6))
                using (Brush bg = new SolidBrush(Color.FromArgb(profile == null ? settings.background_alpha : CaptionPresentationProfile.Alpha(255, profile.BackgroundOpacity), 0, 0, 0))) paint.FillPath(bg, path);
                RectangleF enRect = new RectangleF(24, 10, textWidth, enHeight + 2);
                RectangleF ruRect = new RectangleF(24, 16 + enHeight, textWidth, ruHeight + 2);
                DrawLine(paint, caption.English, en, enRect, Color.White, caption.CueIndex < 0, profile == null ? 100 : profile.TextOpacity);
                DrawLine(paint, caption.Russian, ru, ruRect, Color.FromArgb(255, 224, 224, 224), caption.CueIndex < 0, profile == null ? 100 : profile.TextOpacity);
            }
            return image;
        }
    }
    public static float FittingFontPoints(ActiveCaption caption, float preferred, int width) {
        return FittingFontPoints(caption, new OverlaySettings { font_points = preferred }, width);
    }
    public static float FittingFontPoints(ActiveCaption caption, OverlaySettings settings, int width) {
        using (Bitmap measure = new Bitmap(1, 1)) using (Graphics g = Graphics.FromImage(measure)) {
            for (float points = settings.font_points; points >= 16; points -= 1) {
                using (Font en = new Font("Segoe UI Semibold", points, FontStyle.Regular, GraphicsUnit.Point))
                using (Font ru = new Font("Segoe UI", RussianFontPoints(points, settings), FontStyle.Regular, GraphicsUnit.Point))
                if (Fits(g, caption.English, en, width - 48) && Fits(g, caption.Russian, ru, width - 48)) return points;
            }
        }
        return 0;
    }
    static bool Fits(Graphics g, string text, Font font, int width) {
        if (String.IsNullOrEmpty(text)) return false;
        using (StringFormat f = new StringFormat { Trimming = StringTrimming.None, FormatFlags = StringFormatFlags.LineLimit }) {
            int characters, lines; g.MeasureString(text, font, new SizeF(width, font.GetHeight(g) * 2.2f), f, out characters, out lines); return characters >= text.Length && lines <= 2;
        }
    }
    static void DrawLine(Graphics g, string text, Font font, RectangleF rect, Color color, bool legacyEllipsis, int opacity) {
        if (opacity == 0) return;
        using (StringFormat f = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = legacyEllipsis ? StringTrimming.EllipsisWord : StringTrimming.None, FormatFlags = StringFormatFlags.LineLimit })
        using (Brush shadow = new SolidBrush(Color.FromArgb(CaptionPresentationProfile.Alpha(230, opacity), 0, 0, 0)))
        using (Brush ink = new SolidBrush(Color.FromArgb(CaptionPresentationProfile.Alpha(color.A, opacity), color.R, color.G, color.B))) { RectangleF s = rect; s.Offset(1.5f, 1.5f); g.DrawString(text, font, shadow, s, f); g.DrawString(text, font, ink, rect, f); }
    }
    static GraphicsPath Rounded(RectangleF r, float radius) { GraphicsPath p = new GraphicsPath(); float d = radius * 2; p.AddArc(r.Left, r.Top, d, d, 180, 90); p.AddArc(r.Right - d, r.Top, d, d, 270, 90); p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p; }
}
public sealed class CaptionForm : Form {
    readonly OverlaySettings settings;
    readonly CaptionResolver resolver;
    readonly JsonLineTail tail;
    readonly string logPath;
    readonly System.Windows.Forms.Timer poll;
    readonly System.Windows.Forms.Timer expiry;
    readonly ForegroundGame gate;
    readonly CaptionScheduler scheduler = new CaptionScheduler();
    readonly CaptionPresentationStore presentation;
    readonly CaptionPresentationContext presentationContext = new CaptionPresentationContext();
    readonly PidLifetime lifetime;
    RegisteredWaitHandle lifetimeWait;
    ActiveCaption lastFrame, rejectedFrame;
    Rectangle lastBounds;
    bool shown;
    DateTime nextLog = DateTime.MinValue;
    public CaptionForm(OverlaySettings value, CaptionIndex index, string eventsPath, string log, PidLifetime targetLifetime = null) {
        settings = value; resolver = new CaptionResolver(index, false); tail = new JsonLineTail(eventsPath); logPath = log; lifetime = targetLifetime; gate = new ForegroundGame(settings.game_exe, lifetime == null ? 0 : lifetime.Pid);
        presentation = new CaptionPresentationStore(settings.presentation_settings_file);
        FormBorderStyle = FormBorderStyle.None; TopMost = true; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; Bounds = new Rectangle(-16000, -16000, 1, 1);
        poll = new System.Windows.Forms.Timer { Interval = settings.poll_ms }; poll.Tick += Tick;
        expiry = new System.Windows.Forms.Timer(); expiry.Tick += Expire;
        poll.Start();
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams { get { CreateParams c = base.CreateParams; c.ExStyle |= 0x8 | Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE; return c; } }
    protected override void OnHandleCreated(EventArgs e) {
        base.OnHandleCreated(e);
        if (settings.exclude_from_capture) { bool ok = Native.SetWindowDisplayAffinity(Handle, Native.WDA_EXCLUDEFROMCAPTURE); Log("capture_exclusion=" + ok + (ok ? "" : " win32=" + Marshal.GetLastWin32Error())); }
        if (lifetime != null) lifetimeWait = lifetime.Register(delegate { try { BeginInvoke((Action)delegate { Log("guarded game exited; overlay exiting"); Application.ExitThread(); }); } catch (InvalidOperationException) { } });
        Log("started cue-v2; polling=" + settings.poll_ms + "ms; game=" + settings.game_exe + "; pid=" + (lifetime == null ? "unbound" : lifetime.Pid.ToString()));
    }
    void Tick(object sender, EventArgs args) {
        if (presentation.Poll(CaptionPresentationStore.MonotonicSeconds())) lastBounds = Rectangle.Empty;
        try {
            tail.Drain(delegate(string line) {
                int contextRevision = presentationContext.Revision;
                if (presentationContext.Apply(line)) {
                    if (contextRevision != presentationContext.Revision) {
                        scheduler.Clear();
                        expiry.Stop();
                        Conceal();
                        lastBounds = Rectangle.Empty;
                    }
                    return;
                }
                if (presentation.Current.OutsideOnly && presentationContext.Profile != "outside_fight") return;
                CaptionDecision d = resolver.Resolve(line, DateTime.UtcNow);
                scheduler.Apply(d);
                if (d.Clear) { expiry.Stop(); Conceal(); }
                else if (d.Caption != null) { ScheduleExpiry(); lastBounds = Rectangle.Empty; }
            });
        } catch (IOException) { } catch (UnauthorizedAccessException) { LogLimited("event file access denied"); } catch (Exception e) { LogLimited("tail: " + e.GetType().Name); }
        DateTime now = DateTime.UtcNow;
        if (presentation.Current.OutsideOnly && presentationContext.Profile != "outside_fight") scheduler.Clear();
        ActiveCaption frame = scheduler.Current(now);
        if (scheduler.Timeline == null) expiry.Stop();
        if (frame == null || frame == rejectedFrame) { Conceal(); return; }
        IntPtr target = gate.Current();
        if (target == IntPtr.Zero) { Conceal(); return; }
        Rectangle monitor = Screen.FromHandle(target).Bounds;
        int width = Math.Min(settings.max_width_px, monitor.Width * settings.width_percent / 100);
        if (!shown || lastFrame != frame || lastBounds == Rectangle.Empty || monitor != lastBounds) {
            try { using (Bitmap b = CaptionRenderer.Render(frame, settings, width, presentationContext.Select(presentation.Current))) {
                Rectangle placement = CaptionPresentationSpec.Place(monitor, b.Size, presentation.Current.Position);
                int x = placement.X, y = placement.Y;
                Native.Present(Handle, b, x, y);
                if (!Native.SetWindowPos(Handle, Native.HWND_TOPMOST, x, y, b.Width, b.Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW)) { int positionError = Marshal.GetLastWin32Error(); throw new Win32Exception(positionError, "SetWindowPos(HWND_TOPMOST) failed win32=" + positionError); }
            } shown = true; lastBounds = monitor; lastFrame = frame;
            } catch (Exception e) { rejectedFrame = frame; Conceal(); LogLimited("frame rejected " + frame.SpeechId + ":" + frame.CueIndex + " " + e.GetType().Name + " " + e.Message); }
        }
    }
    void ScheduleExpiry() { if (scheduler.Timeline == null) return; double ms = (scheduler.Timeline.EndUtc - DateTime.UtcNow).TotalMilliseconds; expiry.Stop(); expiry.Interval = Math.Max(1, (int)Math.Min(Int32.MaxValue, Math.Ceiling(ms))); expiry.Start(); }
    void Expire(object sender, EventArgs args) { expiry.Stop(); scheduler.Current(DateTime.UtcNow); if (scheduler.Timeline == null) Conceal(); else ScheduleExpiry(); }
    void Conceal() { if (shown) Native.ShowWindow(Handle, 0); shown = false; }
    void LogLimited(string message) { if (DateTime.UtcNow >= nextLog) { Log(message); nextLog = DateTime.UtcNow.AddSeconds(30); } }
    void Log(string message) { try { File.AppendAllText(logPath, DateTime.UtcNow.ToString("o") + " " + message + Environment.NewLine, Encoding.UTF8); } catch { } }
    protected override void Dispose(bool disposing) { if (disposing) { if (lifetimeWait != null) lifetimeWait.Unregister(null); poll.Stop(); poll.Dispose(); expiry.Stop(); expiry.Dispose(); } base.Dispose(disposing); }
}
public sealed class ForegroundGame {
    readonly string expected;
    readonly uint expectedPid;
    uint cachedPid;
    IntPtr cachedWindow;
    bool cachedValid;
    DateTime nextCheck;
    public ForegroundGame(string path, uint pid = 0) { expected = Path.GetFullPath(path); expectedPid = pid; }
    public IntPtr Current() {
        IntPtr h = Native.GetForegroundWindow(); if (h == IntPtr.Zero || !Native.IsWindowVisible(h) || Native.IsIconic(h)) return IntPtr.Zero;
        uint pid; Native.GetWindowThreadProcessId(h, out pid);
        if (expectedPid != 0 && pid != expectedPid) return IntPtr.Zero;
        if (h != cachedWindow || pid != cachedPid || DateTime.UtcNow >= nextCheck) {
            cachedWindow = h; cachedPid = pid; cachedValid = String.Equals(expected, Native.ProcessPath(pid), StringComparison.OrdinalIgnoreCase); nextCheck = DateTime.UtcNow.AddSeconds(2);
        }
        return cachedValid ? h : IntPtr.Zero;
    }
}
static class Native {
    public const int WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x11, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
    public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
    [StructLayout(LayoutKind.Sequential)] struct Point { public int X, Y; public Point(int x, int y) { X = x; Y = y; } }
    [StructLayout(LayoutKind.Sequential)] struct Size { public int Cx, Cy; public Size(int x, int y) { Cx = x; Cy = y; } }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct Blend { public byte Op, Flags, Alpha, Format; }
    [StructLayout(LayoutKind.Sequential)] struct FileInfoNative { public uint Attr, CLo, CHi, ALo, AHi, WLo, WHi, Volume, SizeHi, SizeLo, Links, IndexHi, IndexLo; }
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowDisplayAffinity(IntPtr h, uint affinity);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool GetWindowDisplayAffinity(IntPtr h, out uint affinity);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int command);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int size);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll")] public static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfoNative info);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll", SetLastError = true)] static extern IntPtr CreateCompatibleDC(IntPtr h);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr h);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll", SetLastError = true)] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dstDc, ref Point dst, ref Size size, IntPtr srcDc, ref Point src, int color, ref Blend blend, int flags);
    public static string ProcessPath(uint pid) {
        IntPtr p = OpenProcess(0x1000, false, pid); if (p == IntPtr.Zero) return null;
        try { StringBuilder b = new StringBuilder(32768); int size = b.Capacity; return QueryFullProcessImageName(p, 0, b, ref size) ? Path.GetFullPath(b.ToString()) : null; } finally { CloseHandle(p); }
    }
    public static string FileIdentity(SafeFileHandle h) { FileInfoNative i; if (!GetFileInformationByHandle(h, out i)) throw new Win32Exception(Marshal.GetLastWin32Error()); return i.Volume.ToString("x") + ":" + i.IndexHi.ToString("x8") + i.IndexLo.ToString("x8"); }
    public static void Present(IntPtr window, Bitmap image, int x, int y) {
        IntPtr screen = GetDC(IntPtr.Zero), memory = IntPtr.Zero, bitmap = IntPtr.Zero, old = IntPtr.Zero;
        try {
            memory = CreateCompatibleDC(screen); if (memory == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            bitmap = image.GetHbitmap(Color.FromArgb(0)); old = SelectObject(memory, bitmap);
            Point dst = new Point(x, y), src = new Point(0, 0); Size size = new Size(image.Width, image.Height); Blend blend = new Blend { Op = 0, Flags = 0, Alpha = 255, Format = 1 };
            if (!UpdateLayeredWindow(window, screen, ref dst, ref size, memory, ref src, 0, ref blend, 2)) throw new Win32Exception(Marshal.GetLastWin32Error());
        } finally { if (old != IntPtr.Zero) SelectObject(memory, old); if (bitmap != IntPtr.Zero) DeleteObject(bitmap); if (memory != IntPtr.Zero) DeleteDC(memory); if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen); }
    }
}
}
