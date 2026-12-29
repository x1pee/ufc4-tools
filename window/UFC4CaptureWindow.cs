using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Web.Script.Serialization;

// Standalone startup helper. Launch BEFORE the game's next process, never as a
// resident hook. --selftest touches only a hidden window owned by this process.
internal static class UFC4CaptureWindow
{
    static readonly string ExpectedImage = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\games\UFC4\bin\sacredfire-game.exe"));
    const uint QueryLimitedInformation = 0x1000;
    const uint SetInformation = 0x0200, AboveNormalPriorityClass = 0x00008000;
    const int ProcessPowerThrottling = 4;
    const uint PowerThrottlingVersion = 1, ExecutionSpeed = 1;
    const int GwlStyle = -16, GwlExStyle = -20;
    const uint WsCaption = 0x00c00000, WsThickFrame = 0x00040000, WsPopup = 0x80000000;
    const uint WsExTopmost = 0x00000008;
    const uint SwpNoActivate = 0x0010, SwpFrameChanged = 0x0020, SwpNoOwnerZOrder = 0x0200;
    static readonly IntPtr HwndNotTopmost = new IntPtr(-2);
    static readonly string LogPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "UFC4CaptureWindow.log");

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int Size; public Rect Monitor; public Rect Work; public uint Flags; }
    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr parameter);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool IsProcessDPIAware();
    [DllImport("user32.dll", SetLastError = true)] static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", SetLastError = true)] static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll", SetLastError = true)] static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)] static extern IntPtr GetWindowLongPtr64(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] static extern IntPtr SetWindowLongPtr64(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)] static extern int GetWindowLong32(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)] static extern int SetWindowLong32(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder image, ref uint capacity);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] static extern void SetLastError(uint error);
    [StructLayout(LayoutKind.Sequential)] struct FileTime { public uint Low, High; }
    [StructLayout(LayoutKind.Sequential)] struct PowerState { public uint Version, ControlMask, StateMask; }
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetProcessTimes(IntPtr process, out FileTime created, out FileTime exited, out FileTime kernel, out FileTime user);
    [DllImport("kernel32.dll", SetLastError = true)] static extern uint GetPriorityClass(IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetPriorityClass(IntPtr process, uint priorityClass);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetProcessInformation(IntPtr process, int informationClass, ref PowerState information, uint informationSize);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetProcessInformation(IntPtr process, int informationClass, ref PowerState information, uint informationSize);

    [STAThread] static int Main(string[] args)
    {
        try
        {
            int gap = 0, inspectPid = 0, tunePid = 0, restorePid = 0;
            long expectedTicks = 0;
            string receipt = null, fromReceipt = null;
            bool watch = false, selftest = false, cpuSelftest = false, cpuTune = false;
            for (int index = 0; index < args.Length; index++)
            {
                if (args[index] == "--watch") watch = true;
                else if (args[index] == "--selftest") selftest = true;
                else if (args[index] == "--selftest-cpu") cpuSelftest = true;
                else if (args[index] == "--cpu-tune") cpuTune = true;
                else if (args[index] == "--inspect-pid" && index + 1 < args.Length && Int32.TryParse(args[++index], out inspectPid) && inspectPid > 0) { }
                else if (args[index] == "--tune-pid" && index + 1 < args.Length && Int32.TryParse(args[++index], out tunePid) && tunePid > 0) { }
                else if (args[index] == "--restore-pid" && index + 1 < args.Length && Int32.TryParse(args[++index], out restorePid) && restorePid > 0) { }
                else if (args[index] == "--expected-start-ticks" && index + 1 < args.Length && Int64.TryParse(args[++index], out expectedTicks) && expectedTicks > 0) { }
                else if (args[index] == "--receipt" && index + 1 < args.Length) receipt = args[++index];
                else if (args[index] == "--from-receipt" && index + 1 < args.Length) fromReceipt = args[++index];
                else if (args[index] == "--gap" && index + 1 < args.Length && Int32.TryParse(args[++index], out gap) && (gap == 0 || gap == 1)) { }
                else throw new ArgumentException("Usage: --watch [--gap 0|1] [--cpu-tune]; --selftest; --selftest-cpu; --inspect-pid PID --receipt NEW.json; --tune-pid PID --expected-start-ticks UTC_TICKS --receipt NEW.json; --restore-pid PID --expected-start-ticks UTC_TICKS --from-receipt TUNE.json --receipt NEW.json");
            }
            int modes = (watch ? 1 : 0) + (selftest ? 1 : 0) + (cpuSelftest ? 1 : 0) + (inspectPid > 0 ? 1 : 0) + (tunePid > 0 ? 1 : 0) + (restorePid > 0 ? 1 : 0);
            if (modes != 1) throw new ArgumentException("Choose exactly one helper mode");
            if (cpuTune && !watch) throw new ArgumentException("--cpu-tune is a --watch option only");
            if (cpuSelftest) return CpuSelfTest();
            if (inspectPid > 0) return CpuCommand("inspect", (uint)inspectPid, expectedTicks, receipt, null);
            if (tunePid > 0 || restorePid > 0)
            {
                if (expectedTicks <= 0) throw new ArgumentException("PID mutation requires --expected-start-ticks from the intended process's UTC StartTime.Ticks");
                return CpuCommand(tunePid > 0 ? "tune" : "restore", (uint)(tunePid > 0 ? tunePid : restorePid), expectedTicks, receipt, fromReceipt);
            }
            Log("START mode=" + (selftest ? "selftest" : "next-launch-watch") + " gap=" + gap);
            if (!SetProcessDPIAware() && !IsProcessDPIAware()) throw new Win32Exception(Marshal.GetLastWin32Error(), "SetProcessDPIAware failed");
            if (selftest) return SelfTest();
            return Watch(gap, cpuTune);
        }
        catch (Exception error)
        {
            Log("ERROR " + error);
            return 1;
        }
    }

    static void Log(string message)
    {
        try { File.AppendAllText(LogPath, DateTime.UtcNow.ToString("o") + " pid=" + Process.GetCurrentProcess().Id + " " + message + Environment.NewLine, Encoding.UTF8); }
        catch { /* No dialogs or secondary log locations. */ }
    }

    static string ImagePath(uint processId)
    {
        IntPtr process = OpenProcess(QueryLimitedInformation, false, processId);
        if (process == IntPtr.Zero) return null;
        try
        {
            uint capacity = 32768;
            var image = new StringBuilder((int)capacity);
            return QueryFullProcessImageName(process, 0, image, ref capacity) ? image.ToString() : null;
        }
        finally { CloseHandle(process); }
    }

    sealed class CpuState
    {
        public uint priority_class, version, control_mask, state_mask;
        public string priority_name;
    }
    sealed class CpuReceipt
    {
        public int schema = 1;
        public string operation, state, image, utc, error;
        public uint pid;
        public long creation_utc_ticks;
        public CpuState before, after;
        public bool changed;
    }
    static string HandleImage(IntPtr process)
    {
        uint capacity = 32768; var text = new StringBuilder((int)capacity);
        if (!QueryFullProcessImageName(process, 0, text, ref capacity)) throw new Win32Exception(Marshal.GetLastWin32Error(), "QueryFullProcessImageName failed");
        return text.ToString();
    }
    static long CreatedTicks(IntPtr process)
    {
        FileTime created, exited, kernel, user;
        if (!GetProcessTimes(process, out created, out exited, out kernel, out user)) throw new Win32Exception(Marshal.GetLastWin32Error(), "GetProcessTimes failed");
        return DateTime.FromFileTimeUtc(unchecked((long)(((ulong)created.High << 32) | created.Low))).Ticks;
    }
    static CpuState ReadCpu(IntPtr process)
    {
        uint priority = GetPriorityClass(process);
        if (priority == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "GetPriorityClass failed");
        var power = new PowerState { Version = PowerThrottlingVersion };
        if (!GetProcessInformation(process, ProcessPowerThrottling, ref power, (uint)Marshal.SizeOf(typeof(PowerState)))) throw new Win32Exception(Marshal.GetLastWin32Error(), "GetProcessInformation(power throttling) failed");
        return new CpuState { priority_class = priority, priority_name = ((ProcessPriorityClass)priority).ToString(), version = power.Version, control_mask = power.ControlMask, state_mask = power.StateMask };
    }
    static bool CpuEqual(CpuState left, CpuState right)
    { return left != null && right != null && left.priority_class == right.priority_class && left.version == right.version && left.control_mask == right.control_mask && left.state_mask == right.state_mask; }
    static void WriteCpu(IntPtr process, CpuState state)
    {
        // Caller holds a handle bound to the already-validated process object.
        if (!SetPriorityClass(process, state.priority_class)) throw new Win32Exception(Marshal.GetLastWin32Error(), "SetPriorityClass failed");
        var power = new PowerState { Version = PowerThrottlingVersion, ControlMask = state.control_mask, StateMask = state.state_mask };
        if (!SetProcessInformation(process, ProcessPowerThrottling, ref power, (uint)Marshal.SizeOf(typeof(PowerState)))) throw new Win32Exception(Marshal.GetLastWin32Error(), "SetProcessInformation(power throttling) failed");
    }
    static CpuState TunedCpu(CpuState before)
    {
        if (before.priority_class != 0x20 && before.priority_class != 0x4000 && before.priority_class != 0x40 && before.priority_class != AboveNormalPriorityClass)
            throw new InvalidOperationException("Existing priority is outside Normal/BelowNormal/Idle/AboveNormal; no automatic override");
        return new CpuState { priority_class = AboveNormalPriorityClass, priority_name = "AboveNormal", version = PowerThrottlingVersion, control_mask = before.control_mask | ExecutionSpeed, state_mask = before.state_mask & ~ExecutionSpeed };
    }
    static void WriteReceipt(string path, CpuReceipt data, bool replace)
    {
        if (String.IsNullOrWhiteSpace(path)) throw new ArgumentException("A receipt path is required");
        path = Path.GetFullPath(path); Directory.CreateDirectory(Path.GetDirectoryName(path));
        if (!replace && File.Exists(path)) throw new IOException("Preserving existing receipt: " + path);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(data), new UTF8Encoding(false));
        if (replace) File.Replace(temporary, path, null); else File.Move(temporary, path);
    }
    static int CpuCommand(string operation, uint pid, long expectedTicks, string receiptPath, string fromReceipt)
    {
        if (String.IsNullOrWhiteSpace(receiptPath)) throw new ArgumentException("--receipt NEW.json is required");
        if (File.Exists(Path.GetFullPath(receiptPath))) throw new IOException("Receipt already exists; nothing changed");
        IntPtr process = OpenProcess(QueryLimitedInformation | (operation == "inspect" ? 0u : SetInformation), false, pid);
        if (process == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenProcess failed");
        var result = new CpuReceipt { operation = operation, pid = pid, utc = DateTime.UtcNow.ToString("o"), state = "Unvalidated" };
        bool prepared = false, mutationAttempted = false, priorRestored = false;
        try
        {
            result.image = HandleImage(process); result.creation_utc_ticks = CreatedTicks(process);
            if (!String.Equals(result.image, ExpectedImage, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Target image is not the exact UFC4 native executable");
            if (expectedTicks > 0 && result.creation_utc_ticks != expectedTicks) throw new InvalidOperationException("Target creation time does not match expected UTC ticks");
            result.before = ReadCpu(process);
            if (operation == "inspect") { result.after = result.before; result.state = "Inspected"; WriteReceipt(receiptPath, result, false); return 0; }
            CpuState wanted;
            if (operation == "restore")
            {
                if (String.IsNullOrWhiteSpace(fromReceipt)) throw new ArgumentException("Restore requires --from-receipt TUNE.json");
                var previous = new JavaScriptSerializer().Deserialize<CpuReceipt>(File.ReadAllText(fromReceipt, Encoding.UTF8));
                if (previous == null || previous.schema != 1 || previous.operation != "tune" || previous.state != "Tuned" || previous.pid != pid || previous.creation_utc_ticks != result.creation_utc_ticks || !String.Equals(previous.image, result.image, StringComparison.OrdinalIgnoreCase) || !CpuEqual(previous.after, result.before) || !CpuEqual(TunedCpu(previous.before), previous.after))
                    throw new InvalidOperationException("Restore receipt identity/current-state guard failed; nothing changed");
                wanted = previous.before;
            }
            else wanted = TunedCpu(result.before);
            result.state = "Prepared"; WriteReceipt(receiptPath, result, false); prepared = true;
            try
            {
                mutationAttempted = true; WriteCpu(process, wanted); result.after = ReadCpu(process);
                if (!CpuEqual(wanted, result.after)) throw new InvalidOperationException("CPU setting readback mismatch");
                result.changed = !CpuEqual(result.before, result.after); result.state = operation == "restore" ? "Restored" : "Tuned";
                WriteReceipt(receiptPath, result, true);
                Log("CPU " + result.state + " pid=" + pid + " ticks=" + result.creation_utc_ticks + " priority=" + result.after.priority_name + " power-control=" + result.after.control_mask + " power-state=" + result.after.state_mask);
                return 0;
            }
            catch
            {
                // Recover the owned process's prior values if a two-call update failed.
                WriteCpu(process, result.before);
                result.after = ReadCpu(process);
                if (!CpuEqual(result.before, result.after)) throw new InvalidOperationException("CPU update failed and rollback readback mismatched");
                priorRestored = true;
                throw;
            }
        }
        catch (Exception error)
        {
            result.state = !prepared ? "RejectedBeforeMutation" : priorRestored ? "FailedPriorStateRestored" : mutationAttempted ? "FailedStateUncertain" : "FailedBeforeMutation"; result.error = error.ToString();
            WriteReceipt(receiptPath, result, prepared);
            throw;
        }
        finally { CloseHandle(process); }
    }
    static int CpuSelfTest()
    {
        using (Process self = Process.GetCurrentProcess())
        {
            IntPtr process = OpenProcess(QueryLimitedInformation | SetInformation, false, (uint)self.Id);
            if (process == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            CpuState before = null;
            try
            {
                if (!String.Equals(HandleImage(process), self.MainModule.FileName, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Own-process identity mismatch");
                if (CreatedTicks(process) != self.StartTime.ToUniversalTime().Ticks) throw new InvalidOperationException("Creation-ticks conversion mismatch");
                before = ReadCpu(process); CpuState target = TunedCpu(before);
                var serializer = new JavaScriptSerializer();
                var sample = new CpuReceipt { operation = "tune", state = "Tuned", before = before, after = target };
                var decoded = serializer.Deserialize<CpuReceipt>(serializer.Serialize(sample));
                if (!CpuEqual(decoded.before, before) || !CpuEqual(decoded.after, target)) throw new InvalidOperationException("CPU receipt roundtrip failed");
                WriteCpu(process, target);
                if (!CpuEqual(target, ReadCpu(process))) throw new InvalidOperationException("Own-process CPU tune readback failed");
                Log("CPU SELFTEST tune PASS: own helper process only");
            }
            finally
            {
                if (before != null) { WriteCpu(process, before); if (!CpuEqual(before, ReadCpu(process))) throw new InvalidOperationException("Own-process restore readback failed"); }
                CloseHandle(process);
            }
        }
        Log("CPU SELFTEST PASS: own helper priority/power state restored; native game never targeted"); return 0;
    }

    static bool ExactTarget(IntPtr hwnd, uint expectedPid)
    {
        uint actualPid;
        if (!IsWindow(hwnd) || GetWindowThreadProcessId(hwnd, out actualPid) == 0 || actualPid != expectedPid) return false;
        return String.Equals(ImagePath(actualPid), ExpectedImage, StringComparison.OrdinalIgnoreCase);
    }

    static IntPtr FindGameWindow(uint processId)
    {
        IntPtr candidate = IntPtr.Zero;
        long largestArea = 0;
        EnumWindowsProc callback = delegate(IntPtr hwnd, IntPtr unused)
        {
            uint owner;
            if (!IsWindowVisible(hwnd) || GetWindow(hwnd, 4) != IntPtr.Zero) return true;
            if (GetWindowThreadProcessId(hwnd, out owner) == 0 || owner != processId) return true;
            Rect client;
            if (!GetClientRect(hwnd, out client)) return true;
            int width = client.Right - client.Left, height = client.Bottom - client.Top;
            long area = (long)width * height;
            if (width >= 320 && height >= 200 && area > largestArea) { largestArea = area; candidate = hwnd; }
            return true;
        };
        if (!EnumWindows(callback, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error(), "EnumWindows failed");
        GC.KeepAlive(callback);
        return candidate;
    }

    static Rect MonitorBounds(IntPtr hwnd)
    {
        IntPtr monitor = MonitorFromWindow(hwnd, 2);
        if (monitor == IntPtr.Zero) throw new InvalidOperationException("No monitor for target window");
        var info = new MonitorInfo(); info.Size = Marshal.SizeOf(typeof(MonitorInfo));
        if (!GetMonitorInfo(monitor, ref info)) throw new Win32Exception(Marshal.GetLastWin32Error(), "GetMonitorInfo failed");
        return info.Monitor;
    }

    static uint ReadStyle(IntPtr hwnd, int index)
    {
        SetLastError(0);
        IntPtr value = IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, index) : new IntPtr(GetWindowLong32(hwnd, index));
        int error = Marshal.GetLastWin32Error();
        if (value == IntPtr.Zero && error != 0) throw new Win32Exception(error, "GetWindowLong failed");
        return unchecked((uint)value.ToInt64());
    }

    static void WriteStyle(IntPtr hwnd, uint style)
    {
        SetLastError(0);
        IntPtr previous = IntPtr.Size == 8 ? SetWindowLongPtr64(hwnd, GwlStyle, new IntPtr(unchecked((long)style))) : new IntPtr(SetWindowLong32(hwnd, GwlStyle, unchecked((int)style)));
        int error = Marshal.GetLastWin32Error();
        if (previous == IntPtr.Zero && error != 0) throw new Win32Exception(error, "SetWindowLong failed");
    }

    static bool Matches(IntPtr hwnd, Rect bounds, int gap)
    {
        uint style = ReadStyle(hwnd, GwlStyle), extended = ReadStyle(hwnd, GwlExStyle);
        Rect outer, client;
        if (!GetWindowRect(hwnd, out outer)) throw new Win32Exception(Marshal.GetLastWin32Error(), "GetWindowRect failed");
        if (!GetClientRect(hwnd, out client)) throw new Win32Exception(Marshal.GetLastWin32Error(), "GetClientRect failed");
        return (style & (WsCaption | WsThickFrame)) == 0 && (style & WsPopup) != 0 && (extended & WsExTopmost) == 0 &&
            outer.Left == bounds.Left && outer.Top == bounds.Top && outer.Right == bounds.Right && outer.Bottom == bounds.Bottom - gap &&
            client.Right - client.Left == bounds.Right - bounds.Left && client.Bottom - client.Top == bounds.Bottom - bounds.Top - gap;
    }

    static void Apply(IntPtr hwnd, Rect bounds, int gap)
    {
        int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top - gap;
        if (width < 320 || height < 200) throw new InvalidOperationException("Target monitor bounds are too small");
        uint before = ReadStyle(hwnd, GwlStyle);
        WriteStyle(hwnd, (before & ~(WsCaption | WsThickFrame)) | WsPopup);
        if (!SetWindowPos(hwnd, HwndNotTopmost, bounds.Left, bounds.Top, width, height, SwpFrameChanged | SwpNoActivate | SwpNoOwnerZOrder))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SetWindowPos failed");
        if (!Matches(hwnd, bounds, gap)) throw new InvalidOperationException("Borderless physical client size/style did not match requested bounds");
        Log("APPLIED hwnd=0x" + hwnd.ToInt64().ToString("x") + " style-before=0x" + before.ToString("x8") + " client=" + width + "x" + height + " position=" + bounds.Left + "," + bounds.Top + " gap=" + gap + " topmost=false noactivate=true");
    }

    static int Watch(int gap, bool cpuTune)
    {
        // Existing processes are deliberately outside this helper's authority.
        var ignored = new HashSet<int>();
        DateTime helperCreatedUtc;
        using (Process self = Process.GetCurrentProcess()) helperCreatedUtc = self.StartTime.ToUniversalTime();
        foreach (Process process in Process.GetProcessesByName("sacredfire-game"))
        {
            using (process)
            {
                // Start-Process can return before this helper's CLR reaches Main.
                // A game created after the helper process still belongs to this
                // launch, even if it already exists by the first enumeration.
                try { if (process.StartTime.ToUniversalTime() <= helperCreatedUtc) ignored.Add(process.Id); }
                catch { ignored.Add(process.Id); }
            }
        }
        Log("Ignoring " + ignored.Count + " pre-existing native PID(s); waiting 90s for next launch: " + ExpectedImage);
        var timer = Stopwatch.StartNew();
        IntPtr window = IntPtr.Zero;
        uint targetPid = 0;
        while (timer.Elapsed.TotalSeconds < 90 && window == IntPtr.Zero)
        {
            foreach (Process process in Process.GetProcessesByName("sacredfire-game"))
            {
                using (process)
                {
                    int id = process.Id;
                    if (ignored.Contains(id) || !String.Equals(ImagePath((uint)id), ExpectedImage, StringComparison.OrdinalIgnoreCase)) continue;
                    IntPtr candidate = FindGameWindow((uint)id);
                    if (candidate != IntPtr.Zero && ExactTarget(candidate, (uint)id)) { window = candidate; targetPid = (uint)id; break; }
                }
            }
            if (window == IntPtr.Zero) Thread.Sleep(250);
        }
        if (window == IntPtr.Zero) { Log("TIMEOUT no new exact native window; nothing changed"); return 2; }
        if (cpuTune)
        {
            try
            {
                long ticks; using (Process target = Process.GetProcessById((int)targetPid)) ticks = target.StartTime.ToUniversalTime().Ticks;
                string cpuReceipt = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cpu-tune-" + targetPid + "-" + ticks + ".json");
                CpuCommand("tune", targetPid, ticks, cpuReceipt, null);
            }
            catch (Exception error) { Log("CPU-TUNE FAILED/SKIPPED; preserving window helper behavior: " + error.Message); }
        }
        Rect bounds = MonitorBounds(window);
        int changes = 0;
        if (!ExactTarget(window, targetPid)) throw new InvalidOperationException("Target identity changed before startup adjustment");
        if (!Matches(window, bounds, gap)) { Apply(window, bounds, gap); changes++; }
        var stability = Stopwatch.StartNew();
        while (stability.Elapsed.TotalSeconds < 5)
        {
            Thread.Sleep(250);
            if (!ExactTarget(window, targetPid)) { Log("EXIT target closed during startup verification"); return 3; }
            if (!Matches(window, bounds, gap)) { Apply(window, bounds, gap); changes++; }
        }
        Log("PASS startup verified for 5s target-pid=" + targetPid + " adjustments=" + changes + "; exiting with no resident work");
        return 0;
    }

    sealed class HiddenTestForm : Form
    {
        protected override bool ShowWithoutActivation { get { return true; } }
    }

    static int SelfTest()
    {
        IntPtr foreground = GetForegroundWindow();
        using (var form = new HiddenTestForm())
        {
            form.ShowInTaskbar = false; form.StartPosition = FormStartPosition.Manual;
            form.FormBorderStyle = FormBorderStyle.Sizable;
            form.Bounds = new Rectangle(-30000, -30000, 640, 480);
            IntPtr ownWindow = form.Handle;
            uint owner;
            GetWindowThreadProcessId(ownWindow, out owner);
            if (owner != Process.GetCurrentProcess().Id || IsWindowVisible(ownWindow)) throw new InvalidOperationException("Selftest HWND is not our hidden window");
            var testBounds = new Rect { Left = -30000, Top = -30000, Right = -28720, Bottom = -29280 };
            Apply(ownWindow, testBounds, 1);
            if (!Matches(ownWindow, testBounds, 1) || IsWindowVisible(ownWindow)) throw new InvalidOperationException("Hidden/offscreen gap1 test failed");
            Apply(ownWindow, testBounds, 0);
            if (!Matches(ownWindow, testBounds, 0) || IsWindowVisible(ownWindow)) throw new InvalidOperationException("Hidden/offscreen gap0 test failed");
            if (GetForegroundWindow() != foreground) throw new InvalidOperationException("Selftest unexpectedly changed foreground");
            Log("SELFTEST PASS: own hidden/offscreen HWND only; gap1=1280x719, gap0=1280x720; styles/client rectangles exact; foreground unchanged; native game never targeted");
        }
        return 0;
    }
}
