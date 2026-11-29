using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace UsageTray;

/// <summary>
/// Confines a background CLI probe to a single hidden Win32 process inside a Job Object:
/// no child processes may be spawned (blocking detached auto-updaters or console windows)
/// and the process is terminated automatically if the job handle is closed.
/// </summary>
internal sealed class SilentProcessJob : IDisposable
{
    private const int JobObjectExtendedLimitInformationClass = 9;
    private const uint JobObjectLimitActiveProcess = 0x00000008;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;

    private nint _handle;

    private SilentProcessJob(nint handle) => _handle = handle;

    public static void ConfigureHidden(ProcessStartInfo startInfo)
    {
        startInfo.CreateNoWindow = true;
        startInfo.UseShellExecute = false;
        startInfo.WindowStyle = ProcessWindowStyle.Hidden;
    }

    public static SilentProcessJob? Attach(Process process)
    {
        nint job = CreateJobObjectW(0, null);
        if (job == 0)
            return null;

        var limits = new JobObjectExtendedLimitInformation
        {
            BasicLimitInformation = new JobObjectBasicLimitInformation
            {
                // Intentionally omit JOB_OBJECT_LIMIT_BREAKAWAY_OK so children cannot escape into detached consoles.
                LimitFlags = JobObjectLimitKillOnJobClose | JobObjectLimitActiveProcess,
                ActiveProcessLimit = 1
            }
        };

        if (!SetInformationJobObject(job, JobObjectExtendedLimitInformationClass, in limits,
                (uint)Marshal.SizeOf<JobObjectExtendedLimitInformation>()))
        {
            CloseHandle(job);
            return null;
        }

        try
        {
            if (AssignProcessToJobObject(job, process.Handle))
                return new SilentProcessJob(job);
        }
        catch (InvalidOperationException) { } // Process exited before attachment.
        catch (Win32Exception) { }

        CloseHandle(job);
        return null;
    }

    public void Dispose()
    {
        nint handle = Interlocked.Exchange(ref _handle, 0);
        if (handle != 0)
            CloseHandle(handle);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateJobObjectW(nint jobAttributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(nint job, int infoClass,
        in JobObjectExtendedLimitInformation info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(nint job, nint process);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
