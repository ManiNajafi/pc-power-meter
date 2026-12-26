using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PowerMeter;

/// <summary>Reads the CPU and GPU energy counters every 2 s and stores one row per minute.</summary>
public class Sampler(Store store, ILogger<Sampler> log) : BackgroundService
{
    // A longer gap means the PC slept: that time is not counted.
    const double MaxGapSeconds = 30;
    PerformanceCounter? _cpu;
    bool _nvml;
    volatile Tuple<double?, double?> _current = new(null, null);

    public (double? Cpu, double? Gpu) Current => (_current.Item1, _current.Item2);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        var (cpu, gpu, at) = (ReadCpuWh(), ReadGpuWh(), Stopwatch.GetTimestamp());
        var row = new Row(DateTime.Now, 0, 0, 0);
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                var (cpu2, gpu2, at2) = (ReadCpuWh(), ReadGpuWh(), Stopwatch.GetTimestamp());
                var sec = Stopwatch.GetElapsedTime(at, at2).TotalSeconds;
                var now = DateTime.Now;

                if (now.Date != row.Time.Date || now.Hour != row.Time.Hour || now.Minute != row.Time.Minute)
                {
                    Flush(row);
                    row = new Row(now, 0, 0, 0);
                }
                if (sec <= MaxGapSeconds)
                {
                    double? dc = cpu2 - cpu, dg = gpu2 - gpu;
                    if (dc < 0) dc = null; // counter was reset
                    if (dg < 0) dg = null;
                    row = row with { Seconds = row.Seconds + sec, CpuWh = row.CpuWh + (dc ?? 0), GpuWh = row.GpuWh + (dg ?? 0) };
                    _current = new(dc * 3600 / sec, dg * 3600 / sec);
                }
                (cpu, gpu, at) = (cpu2, gpu2, at2);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            Flush(row);
            _cpu?.Dispose();
            if (_nvml) nvmlShutdown();
        }
    }

    void Flush(Row row)
    {
        if (row.Seconds <= 0) return;
        try { store.Append(row); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogError(e, "Could not save a sample"); }
    }

    // Both readers reopen their source after a failure: at boot, or during a driver update, it may not be ready.
    double? ReadCpuWh()
    {
        try
        {
            _cpu ??= new PerformanceCounter("Energy Meter", "Energy", "RAPL_Package0_PKG", readOnly: true);
            return _cpu.RawValue / 1e12; // counter unit is picowatt-hours
        }
        catch (Exception e)
        {
            log.LogDebug(e, "CPU energy counter unavailable");
            _cpu?.Dispose();
            _cpu = null;
            return null;
        }
    }

    double? ReadGpuWh()
    {
        try
        {
            if (!_nvml && !(_nvml = nvmlInit_v2() == 0)) return null;
            if (nvmlDeviceGetCount_v2(out var count) == 0 && count > 0)
            {
                double mj = 0;
                var ok = true;
                for (uint i = 0; i < count && ok; i++)
                {
                    ok = nvmlDeviceGetHandleByIndex_v2(i, out var dev) == 0
                        && nvmlDeviceGetTotalEnergyConsumption(dev, out var e) == 0 && Add(ref mj, e);
                }
                if (ok) return mj / 3.6e6;
            }
            nvmlShutdown();
            _nvml = false;
            return null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    static bool Add(ref double sum, ulong value) { sum += value; return true; }

    [DllImport("nvml"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlInit_v2();
    [DllImport("nvml"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlShutdown();
    [DllImport("nvml"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetCount_v2(out uint count);
    [DllImport("nvml"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetTotalEnergyConsumption(IntPtr device, out ulong millijoules);
}