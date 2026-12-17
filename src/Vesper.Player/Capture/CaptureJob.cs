using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vesper.Player;

// A graphics source can run forever even after its stdin and stdout are closed.
// The job handle belongs only to the player. Windows ends the encoder if the
// player exits unexpectedly, including during a live stream with sound disabled.
internal static class CaptureJob
{
    public static SafeFileHandle Attach(Process encoder)
    {
        const uint killOnClose = 0x2000;
        const int extendedLimitInformation = 9;
        var job = CreateJobObjectW(0, null);
        try
        {
            var limits = new ExtendedLimitInformation { LimitFlags = killOnClose };
            if (job.IsInvalid ||
                !SetInformationJobObject(job, extendedLimitInformation, ref limits, Marshal.SizeOf<ExtendedLimitInformation>()) ||
                !AssignProcessToJobObject(job, encoder.SafeHandle))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows couldn’t attach the screen encoder to the player.");
            return job;
        }
        catch
        {
            job.Dispose();
            throw;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimitInformation
    {
        public long ProcessTime, JobTime;
        public uint LimitFlags;
        public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcesses;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObjectW(nint attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref ExtendedLimitInformation data, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
}
