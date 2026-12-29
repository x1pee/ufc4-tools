using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// Staged integration component. It creates no window/hook and sends no input.
// Call Tick from the HUD timer and OnKeyboardMessage from its existing LL hook.
public sealed class ConorHotkeyBridge
{
    public sealed class NativeContext
    {
        public int Pid;
        public long CreationFileTime;
        public string Executable;
    }

    const string PhaseLeaf = "ufc4-caption-phase-request-v2.txt";
    const string RequestLeaf = "ufc4-conor-request-v1.txt";
    const string LogLeaf = "ufc4-conor-hotkey-v1.log";
    const int Multiply = 0x6a;
    readonly string temp0;
    readonly Func<NativeContext, bool> verifyNative;
    readonly object sync = new object();
    static readonly Regex Phase = new Regex(@"\AUFC4_CAPTION_PHASE_REQUEST_V2 token=([0-9a-f]{32}) native_pid=([1-9][0-9]{0,9}) creation_filetime=([1-9][0-9]{0,19})\n\z", RegexOptions.CultureInvariant);
    static readonly Regex State = new Regex(@"\AUFC4_CONOR_STATE_V1 token=([0-9a-f]{32}) generation=([a-zA-Z0-9]{1,96}) seq=([1-9][0-9]{0,15}) status=([a-z_]{1,40}) action=(none|[0-9a-f]{32}) corner=(none|red|blue) appended=([01])\n\z", RegexOptions.CultureInvariant);
    static readonly Regex OwnedRequest = new Regex(@"\AUFC4_CONOR_REQUEST_V1 token=[0-9a-f]{32} generation=[a-zA-Z0-9]{1,96} action=[0-9a-f]{32} operation=select_classic_conor\n\z", RegexOptions.CultureInvariant);
    [StructLayout(LayoutKind.Sequential)] struct FileTime { public uint Low, High; }
    [DllImport("kernel32.dll", SetLastError=true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool GetProcessTimes(IntPtr process, out FileTime creation, out FileTime exit, out FileTime kernel, out FileTime user);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder path, ref int size);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    NativeContext native;
    string token, generation, pendingAction, partial = "";
    long offset, nextPoll, readyAt = -1, pendingAt;
    ulong sequence;
    bool tailStarted, multiplyDown, currentForeground;
    public string LastStatus { get; private set; }
    public string LastAction { get; private set; }

    public ConorHotkeyBridge(string guestTemp0) : this(guestTemp0, VerifyNative) { }

    // Injectable identity check supports file/protocol fixtures without a game.
    internal ConorHotkeyBridge(string guestTemp0, Func<NativeContext, bool> identityCheck)
    {
        if (!Path.IsPathRooted(guestTemp0)) throw new ArgumentException("Absolute temp0 required");
        temp0 = Path.GetFullPath(guestTemp0);
        verifyNative = identityCheck;
    }

    static bool Same(NativeContext a, NativeContext b)
    {
        return a != null && b != null && a.Pid == b.Pid && a.CreationFileTime == b.CreationFileTime
            && String.Equals(a.Executable, b.Executable, StringComparison.OrdinalIgnoreCase);
    }

    public static NativeContext CaptureNative(int pid)
    {
        if (pid <= 0) return null;
        IntPtr process = IntPtr.Zero;
        try
        {
            process = OpenProcess(0x101000, false, pid); // SYNCHRONIZE + QUERY_LIMITED_INFORMATION
            if (process == IntPtr.Zero || WaitForSingleObject(process, 0) != 258) return null;
            FileTime created, exited, kernel, user;
            if (!GetProcessTimes(process, out created, out exited, out kernel, out user)) return null;
            StringBuilder path = new StringBuilder(32768); int length = path.Capacity;
            if (!QueryFullProcessImageNameW(process, 0, path, ref length) || WaitForSingleObject(process, 0) != 258) return null;
            return new NativeContext { Pid=pid, CreationFileTime=unchecked((long)(((ulong)created.High << 32) | created.Low)), Executable=Path.GetFullPath(path.ToString()) };
        }
        catch { return null; }
        finally { if (process != IntPtr.Zero) CloseHandle(process); }
    }

    internal static bool VerifyNative(NativeContext expected)
    {
        if (expected == null || expected.Pid <= 0 || expected.CreationFileTime <= 0 || String.IsNullOrEmpty(expected.Executable) || !Path.IsPathRooted(expected.Executable)) return false;
        return Same(expected, CaptureNative(expected.Pid));
    }

    void VerifyPlainPaths(string destination)
    {
        if (!Directory.Exists(temp0)) throw new IOException("Guest temp0 is absent");
        for (DirectoryInfo part = new DirectoryInfo(temp0); part != null; part = part.Parent)
            if ((part.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Reparse temp0 ancestry");
        if (File.Exists(destination) && (File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Reparse request destination");
    }

    string ReadBounded(string leaf, int maximum)
    {
        using (FileStream file = new FileStream(Path.Combine(temp0, leaf), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            byte[] bytes = new byte[maximum + 1];
            int total = 0, got;
            while (total < bytes.Length && (got = file.Read(bytes, total, bytes.Length - total)) > 0) total += got;
            if (total > maximum) return null;
            for (int i = 0; i < total; i++) if (bytes[i] > 127) return null;
            return Encoding.ASCII.GetString(bytes, 0, total);
        }
    }

    string CurrentToken(NativeContext context)
    {
        string raw = ReadBounded(PhaseLeaf, 256);
        Match m = raw == null ? Match.Empty : Phase.Match(raw);
        if (!m.Success || m.Groups[2].Value != context.Pid.ToString(CultureInfo.InvariantCulture)
            || m.Groups[3].Value != context.CreationFileTime.ToString(CultureInfo.InvariantCulture)) return null;
        return m.Groups[1].Value;
    }

    void Invalidate(bool resetTail)
    {
        CancelOwnedPending();
        readyAt = -1; generation = null; sequence = 0;
        pendingAction = null; currentForeground = false;
        if (resetTail) { tailStarted = false; partial = ""; }
    }

    void CancelOwnedPending()
    {
        if (pendingAction == null || token == null || generation == null) return;
        try
        {
            string destination = Path.Combine(temp0, RequestLeaf);
            VerifyPlainPaths(destination);
            string previous = ReadBounded(RequestLeaf, 384);
            string exact = "UFC4_CONOR_REQUEST_V1 token=" + token + " generation=" + generation + " action=" + pendingAction + " operation=select_classic_conor\n";
            if (previous == exact) File.Delete(destination); // only this bridge's outstanding ephemeral action
        }
        catch { }
    }

    public void Tick(NativeContext observed, bool activeNativeForeground, long monotonicMilliseconds)
    {
        lock (sync)
        {
            if (monotonicMilliseconds < nextPoll) return;
            nextPoll = monotonicMilliseconds + 200; // at most five timer polls/second
            if (!activeNativeForeground || !verifyNative(observed)) { Invalidate(true); return; }
            if (!Same(native, observed))
            {
                Invalidate(true);
                native = new NativeContext { Pid = observed.Pid, CreationFileTime = observed.CreationFileTime, Executable = observed.Executable };
                token = null;
            }
            try
            {
                string phaseToken = CurrentToken(native);
                if (phaseToken == null) { Invalidate(true); token = null; return; }
                if (phaseToken != token) { Invalidate(true); token = phaseToken; }
                currentForeground = true;
                using (FileStream file = new FileStream(Path.Combine(temp0, LogLeaf), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (!tailStarted || file.Length < offset)
                    {
                        offset = file.Length; tailStarted = true; partial = "";
                        return; // preexisting READY never authorizes a key press
                    }
                    if (file.Length - offset > 65536) { offset = file.Length; Invalidate(false); partial = ""; return; }
                    file.Position = offset;
                    byte[] bytes = new byte[(int)(file.Length - offset)];
                    int got = file.Read(bytes, 0, bytes.Length);
                    offset += got;
                    partial += Encoding.ASCII.GetString(bytes, 0, got);
                }
                int newline;
                while ((newline = partial.IndexOf('\n')) >= 0)
                {
                    string line = partial.Substring(0, newline + 1);
                    partial = partial.Substring(newline + 1);
                    if (line.Length <= 512) Observe(line, monotonicMilliseconds);
                }
                if (partial.Length > 512) { partial = ""; Invalidate(false); }
                if (pendingAction != null && monotonicMilliseconds - pendingAt > 6000)
                { CancelOwnedPending(); LastStatus = "ack_timeout"; pendingAction = null; readyAt = -1; }
            }
            catch { Invalidate(true); }
        }
    }

    void Observe(string line, long now)
    {
        Match m = State.Match(line);
        if (!m.Success || m.Groups[1].Value != token) return;
        string entry = m.Groups[2].Value, status = m.Groups[4].Value, action = m.Groups[5].Value;
        ulong seq;
        if (!UInt64.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out seq)) return;
        if (entry != generation)
        {
            if (status != "ready") return;
            generation = entry; sequence = 0; pendingAction = null;
        }
        if (seq <= sequence) return;
        sequence = seq;
        if (status == "ready") { readyAt = now; LastStatus = "ready"; return; }
        readyAt = -1;
        if (action == pendingAction) { LastStatus = status; pendingAction = null; }
        else if (status == "inactive") LastStatus = status;
    }

    // Always returns false: the existing low-level hook must pass this key on.
    public bool OnKeyboardMessage(int virtualKey, bool down, bool injected, bool activeNativeForeground, long now)
    {
        lock (sync)
        {
            if (virtualKey != Multiply || injected) return false;
            if (!down) { multiplyDown = false; return false; }
            if (multiplyDown) return false;
            multiplyDown = true; // repeat guard also applies while outside FightNow
            if (!activeNativeForeground || !currentForeground || readyAt < 0 || now - readyAt > 1500 || now < readyAt
                || pendingAction != null || generation == null || !verifyNative(native)) return false;
            try
            {
                if (CurrentToken(native) != token) { Invalidate(true); return false; }
                byte[] random = new byte[16]; using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(random);
                string action = BitConverter.ToString(random).Replace("-", "").ToLowerInvariant();
                string body = "UFC4_CONOR_REQUEST_V1 token=" + token + " generation=" + generation + " action=" + action + " operation=select_classic_conor\n";
                string destination = Path.Combine(temp0, RequestLeaf), temporary = destination + ".tmp." + action;
                VerifyPlainPaths(destination);
                if (File.Exists(destination))
                {
                    string previous = ReadBounded(RequestLeaf, 384);
                    if (previous == null || !OwnedRequest.IsMatch(previous)) throw new IOException("Existing request is not our protocol");
                }
                try
                {
                    using (FileStream file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    { byte[] data = Encoding.ASCII.GetBytes(body); file.Write(data, 0, data.Length); file.Flush(true); }
                    if (File.Exists(destination)) File.Replace(temporary, destination, null);
                    else File.Move(temporary, destination);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
                pendingAction = action; pendingAt = now; LastAction = action; LastStatus = "requested";
            }
            catch { LastStatus = "request_write_failed"; readyAt = -1; }
            return false;
        }
    }
}
