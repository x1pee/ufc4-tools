using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Ufc4Captions {
public sealed class PidLifetime : IDisposable {
    sealed class ProcessWait : WaitHandle { public ProcessWait(IntPtr handle) { SafeWaitHandle = new SafeWaitHandle(handle, true); } }
    readonly ProcessWait wait;
    public uint Pid { get; private set; }
    public ulong CreationFileTime { get; private set; }
    PidLifetime(uint pid, ulong creation, IntPtr handle) { Pid = pid; CreationFileTime = creation; wait = new ProcessWait(handle); }
    public static PidLifetime Open(uint pid, ulong creation, string expectedExe) {
        if (pid == 0 || creation == 0) throw new ArgumentException("PID and creation FILETIME must be positive.");
        IntPtr handle = Native.OpenProcess(0x00101000, false, pid); if (handle == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try {
            if (Creation(handle) != creation) throw new InvalidOperationException("Game PID creation FILETIME mismatch.");
            StringBuilder path = new StringBuilder(32768); int size = path.Capacity;
            if (!Native.QueryFullProcessImageName(handle, 0, path, ref size)) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!String.Equals(Path.GetFullPath(expectedExe), Path.GetFullPath(path.ToString()), StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Game PID executable path mismatch.");
            if (Native.WaitForSingleObject(handle, 0) != 0x102) throw new InvalidOperationException("Game PID has already exited.");
            return new PidLifetime(pid, creation, handle);
        } catch { Native.CloseHandle(handle); throw; }
    }
    public static ulong Creation(IntPtr handle) { long c, e, k, u; if (!Native.GetProcessTimes(handle, out c, out e, out k, out u)) throw new Win32Exception(Marshal.GetLastWin32Error()); return unchecked((ulong)c); }
    public RegisteredWaitHandle Register(Action onExit) { return ThreadPool.RegisterWaitForSingleObject(wait, delegate(object ignored, bool timedOut) { onExit(); }, null, Timeout.Infinite, true); }
    public bool HasExited { get { return wait.WaitOne(0); } }
    public void Dispose() { wait.Dispose(); }
}
}
