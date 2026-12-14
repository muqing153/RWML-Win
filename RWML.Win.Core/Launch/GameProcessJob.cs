// ============================================================
// 文件：RWML.Win.Core/Launch/GameProcessJob.cs
// 职责：通过 Win32 Job 对象把游戏进程绑定到包装器的生命周期，
//       包装器退出时随 Job 关闭一并终止游戏进程树。
// ============================================================
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Rwml.Win.Core.Launch;

/// <summary>
/// 关闭即终止的 Job 对象，使游戏进程的生命周期被约束在包装器进程之内。
/// 包装器退出时 Job 句柄被关闭，其内所有进程随之终止，因此 Steam 的“停止”按钮
/// 与强制结束启动器都能一并结束 Java 游戏进程；包装器自身不在该 Job 内。
/// 创建或配置失败时降级为 <c>null</c>，游戏仍可运行，只是不再保证整棵进程树被终止。
/// </summary>
public sealed class GameProcessJob : IDisposable
{
    /// <summary>Job 扩展限制信息的类别编号（<c>JobObjectExtendedLimitInformation</c>）。</summary>
    private const int ExtendedLimitInformationClass = 9;
    /// <summary>“Job 句柄关闭时终止其内进程”的限制标志位。</summary>
    private const uint JobObjectLimitKillOnJobClose = 0x2000;

    /// <summary>Job 对象句柄；释放后归零。</summary>
    private IntPtr _handle;

    private GameProcessJob(IntPtr handle) => _handle = handle;

    /// <summary>创建并配置一个关闭即终止的 Job 对象。</summary>
    /// <param name="log">可选日志回调，用于报告创建或配置失败的原因。</param>
    /// <returns>已配置的 Job；创建失败时返回 <c>null</c>。</returns>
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

        // 结构体必须先封送到非托管内存，才能交给 SetInformationJobObject。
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

    /// <summary>把游戏进程加入 Job，使其随 Job 关闭一起被终止。</summary>
    /// <param name="process">要纳入管理的游戏进程。</param>
    /// <param name="log">可选日志回调，用于报告加入失败。</param>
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
                // 在 Windows 8 之前的系统上，若包装器本身已处于另一个 Job（例如由 Steam
                // 或调试器创建），则无法再把游戏加入本 Job。游戏仍会运行，只是不再保证
                // 整棵进程树会被终止。
                log?.Invoke("The game process could not be added to the job object.");
            }
        }
        catch (Exception failure)
        {
            log?.Invoke("Job object assignment failed: " + failure.Message);
        }
    }

    /// <summary>关闭 Job 句柄；若句柄带有关闭即终止标志，其内进程将随之终止。</summary>
    public void Dispose()
    {
        var handle = _handle;
        _handle = IntPtr.Zero;
        if (handle != IntPtr.Zero)
        {
            CloseHandle(handle);
        }
    }

    /// <summary>对应 <c>JOBOBJECT_BASIC_LIMIT_INFORMATION</c> 的基本限制结构。</summary>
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

    /// <summary>对应 <c>IO_COUNTERS</c> 的 I/O 统计结构。</summary>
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

    /// <summary>对应 <c>JOBOBJECT_EXTENDED_LIMIT_INFORMATION</c> 的扩展限制结构。</summary>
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

    // 以下为 kernel32 的 Job 对象相关 P/Invoke 声明。

    /// <summary>创建匿名 Job 对象；失败时返回零句柄。</summary>
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    /// <summary>按信息类别设置 Job 对象的限制信息。</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int informationClass,
        IntPtr information, uint length);

    /// <summary>把一个进程加入指定 Job。</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    /// <summary>关闭句柄。</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}