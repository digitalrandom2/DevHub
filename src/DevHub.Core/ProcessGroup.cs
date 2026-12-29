using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DevHub.Core;

/// <summary>
/// Holds a program and everything it starts, so that all of it can be ended at once.
/// On Windows this is a job object: Windows also ends the group itself if DevHub crashes.
/// </summary>
internal sealed partial class ProcessGroup : IDisposable
{
    private const uint KillWhenClosed = 0x2000;
    private const int ExtendedLimits = 9;

    private readonly Process _process;
    private readonly SafeFileHandle? _job;

    public ProcessGroup(Process process)
    {
        _process = process;
        if (!OperatingSystem.IsWindows()) return;

        _job = CreateJobObject(0, null);
        var limits = new JobLimits { LimitFlags = KillWhenClosed };
        if (_job.IsInvalid
            || !SetInformationJobObject(_job, ExtendedLimits, ref limits, (uint)Marshal.SizeOf<JobLimits>())
            || (!AssignProcessToJobObject(_job, process.SafeHandle) && !process.HasExited))
        {
            var error = new Win32Exception();
            process.Kill(entireProcessTree: true);
            _job.Dispose();
            throw error;
        }
    }

    public void End()
    {
        if (_job is not null) TerminateJobObject(_job, 1);
        else _process.Kill(entireProcessTree: true);
    }

    public void Dispose() => _job?.Dispose();

    /// <summary>JOBOBJECT_EXTENDED_LIMIT_INFORMATION, with the parts DevHub does not use kept as padding.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateJobObject(nint attributes, string? name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(SafeFileHandle job, int kind, ref JobLimits limits, uint length);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateJobObject(SafeFileHandle job, uint exitCode);
}
