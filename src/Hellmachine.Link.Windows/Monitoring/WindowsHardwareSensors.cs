using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Hellmachine.Link.Core.Monitoring;

namespace Hellmachine.Link.Windows.Monitoring;

[SupportedOSPlatform("windows")]
public sealed partial class WindowsHardwareSensors : IHardwareSensors
{
    private (ulong Idle, ulong Total)? priorCpu;

    public Task<CpuSample?> GetCpuAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        double? load = null;
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            var total = kernel + user;
            if (priorCpu is { } prior && total > prior.Total && idle >= prior.Idle &&
                idle - prior.Idle <= total - prior.Total)
            {
                load = 100.0 * (1.0 - (double)(idle - prior.Idle) / (total - prior.Total));
            }

            priorCpu = (idle, total);
        }
        else { priorCpu = null; }

        return Task.FromResult<CpuSample?>(new(load, GetClock(), null));
    }

    public Task<MemorySample?> GetMemoryAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var data = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return Task.FromResult<MemorySample?>(GlobalMemoryStatusEx(ref data) && data.TotalPhysical > 0 &&
            data.TotalPhysical <= long.MaxValue && data.AvailablePhysical <= data.TotalPhysical
            ? new((long)data.TotalPhysical, (long)data.AvailablePhysical) : null);
    }

    public Task<IReadOnlyList<VolumeSample>?> GetVolumesAsync(CancellationToken token)
    {
        List<VolumeSample> volumes = [];
        foreach (var drive in DriveInfo.GetDrives())
        {
            token.ThrowIfCancellationRequested();
            if (drive.DriveType != DriveType.Fixed) { continue; }
            try
            {
                volumes.Add(drive.IsReady ? new(drive.Name, drive.TotalSize, drive.TotalFreeSpace) : new(drive.Name, null, null));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                volumes.Add(new(drive.Name, null, null));
            }

            if (volumes.Count == 12) { break; }
        }

        return Task.FromResult<IReadOnlyList<VolumeSample>?>(volumes);
    }

    public Task<IReadOnlyList<GpuSample>?> GetGpusAsync(CancellationToken token) => NvidiaSmi.ReadAsync(token);

    public Task<SystemSample?> GetSystemAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var hasPowerStatus = GetSystemPowerStatus(out var power);
        return Task.FromResult<SystemSample?>(new(Environment.TickCount64 / 1000,
            hasPowerStatus && power.AcLine <= 1 ? power.AcLine == 1 : null,
            hasPowerStatus && power.BatteryPercent <= 100 ? power.BatteryPercent : null));
    }

    private static unsafe int? GetClock()
    {
        GetSystemInfo(out var info);
        if (info.ProcessorCount is 0 or > 256) { return null; }
        var values = stackalloc ProcessorPower[(int)info.ProcessorCount];
        new Span<ProcessorPower>(values, (int)info.ProcessorCount).Clear();
        if (CallNtPowerInformation(11, 0, 0, values, info.ProcessorCount * (uint)sizeof(ProcessorPower)) != 0)
        {
            return null;
        }

        ulong sum = 0;
        var count = 0;
        for (var index = 0; index < info.ProcessorCount; index++)
        {
            if (values[index].CurrentMhz == 0) { continue; }
            sum += values[index].CurrentMhz;
            count++;
        }

        return count == 0 ? null : (int)(sum / (uint)count);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemInfo
    {
        public uint Architecture, PageSize;
        public nint MinAddress, MaxAddress, ActiveMask;
        public uint ProcessorCount, ProcessorType, AllocationGranularity;
        public ushort ProcessorLevel, ProcessorRevision;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessorPower
    {
        public uint Number, MaxMhz, CurrentMhz, MhzLimit, MaxIdleState, CurrentIdleState;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte AcLine, BatteryFlag, BatteryPercent, SystemStatus;
        public uint BatteryLifeSeconds, FullLifeSeconds;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatus data);

    [LibraryImport("kernel32.dll")]
    private static partial void GetSystemInfo(out SystemInfo info);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out PowerStatus status);

    [LibraryImport("powrprof.dll")]
    private static unsafe partial uint CallNtPowerInformation(uint level, nint input, uint inputLength,
        ProcessorPower* output, uint outputLength);
}
