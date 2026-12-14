using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Rwml.Win.Core.Launch;

/// <summary>
/// Kill-on-close job object that keeps the game inside the wrapper's process lifetime. Closing
/// the job (which happens when the wrapper exits) terminates every assigned process, so Steam's
/// Stop button and a killed launcher both take the Java game down. The wrapper itself stays
/// outside the job.
/// </summary>
public sealed class GameProcessJob : IDisposable
{
    private const int ExtendedLimitInformationClass = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;

    private IntPtr _handle;

    private GameProcessJob(IntPtr handle) => _handle = handle;

    public static GameProcessJob? Create(Action<string>? log)
    {
        var handle = CreateJobObject(IntPtr.Zero, null);
        if (handle == IntPtr.Zero)
        {
            log?.Invoke("Could not create a job object; the game may survive Steam's Stop.");
            return null;
        }

        var information = new JobObjectExtendedLimitInformation
        {
            BasicLimitInformation = new JobObjectBasicLimitInformation
            {
                LimitFlags = JobObjectLimitKillOnJobClose,
            },
        };

        var size = Marshal.SizeOf<JobObjectExtendedLimitInformation>();
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(information, buffer, false);
            if (!SetInformationJobObject(handle, ExtendedLimitInformationClass, buffer,
                    (uint)size))
            {
                log?.Invoke("Could not configure the job object; Steam's Stop may leave the "
                            + "game running.");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return new GameProcessJob(handle);
    }

    public void Assign(Process process, Action<string>? log)
    {
        if (_handle == IntPtr.Zero)
        {
            return;
        }

        try
        {
            if (!AssignProcessToJobObject(_handle, process.Handle))
            {
                // The wrapper may already run inside another job (for example when Steam or a
                // debugger created one) on systems before Windows 8. The game still runs, it is
                // only the tree kill that is no longer guaranteed.
                log?.Invoke("The game process could not be added to the job object.");
            }
        }
        catch (Exception failure)
        {
            log?.Invoke("Job object assignment failed: " + failure.Message);
        }
    }

    public void Dispose()
    {
        var handle = _handle;
        _handle = IntPtr.Zero;
        if (handle != IntPtr.Zero)
        {
            CloseHandle(handle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public IntPtr Affinity;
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
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int informationClass,
        IntPtr information, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}