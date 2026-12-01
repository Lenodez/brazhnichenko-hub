using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LocalAIHub.Services;

/// <summary>
/// Windows Job Object supervisor with JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE:
/// guarantees that GPU-heavy child processes (llama-server, ComfyUI) spawned by the Desktop Hub
/// are cleanly terminated by the OS kernel if the Hub process exits unexpectedly or crashes.
/// </summary>
public static class ProcessJobGuard
{
    private static readonly object LockObj = new();
    private static IntPtr _jobHandle = IntPtr.Zero;
    private static bool _enabled;

    public static bool IsActive => _enabled && _jobHandle != IntPtr.Zero;

    /// <summary>
    /// Opts the current host process (e.g. LocalAIHub.exe) into automatic child cleanup on exit.
    /// </summary>
    public static bool EnableForCurrentProcess()
    {
        if (!OperatingSystem.IsWindows()) return false;
        lock (LockObj)
        {
            if (_enabled && _jobHandle != IntPtr.Zero) return true;
            IntPtr hJob = CreateJobObjectW(IntPtr.Zero, null);
            if (hJob == IntPtr.Zero) return false;

            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                {
                    LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                }
            };

            int size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                if (!SetInformationJobObject(hJob, JobObjectExtendedLimitInformation, ptr, (uint)size))
                {
                    CloseHandle(hJob);
                    return false;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }

            _jobHandle = hJob;
            _enabled = true;
            return true;
        }
    }

    public static bool TryAssign(Process proc)
    {
        if (!OperatingSystem.IsWindows()) return false;
        lock (LockObj)
        {
            if (!_enabled || _jobHandle == IntPtr.Zero) return false;
            try
            {
                return AssignProcessToJobObject(_jobHandle, proc.Handle);
            }
            catch
            {
                return false;
            }
        }
    }

    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr hJob, int infoClass, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
