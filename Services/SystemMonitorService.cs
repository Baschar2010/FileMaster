using System.Diagnostics;
using System.IO;
using FileMaster.Models;
using Microsoft.Win32;

namespace FileMaster.Services;

public class SystemMonitorService
{
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasBaseline;

    public Queue<double> CpuHistory { get; } = new();
    public Queue<double> RamHistory { get; } = new();
    private const int MaxHistory = 36;

    public SystemMonitorService()
    {
        for (int i = 0; i < MaxHistory; i++)
        {
            CpuHistory.Enqueue(0);
            RamHistory.Enqueue(0);
        }
        SampleCpuPercent();
    }

    public SystemSnapshot GetSnapshot(int autostartCount, int unusedProgramCount)
    {
        double cpu = SampleCpuPercent();
        var (ramTotal, ramAvail, ramUsed, ramPct) = GetMemoryInfo();
        var drives = GetDrives();

        long totalDisk = 0;
        long freeDisk = 0;
        foreach (var d in drives)
        {
            totalDisk += d.TotalBytes;
            freeDisk += d.FreeBytes;
        }

        int processCount = 0;
        try
        {
            processCount = Process.GetProcesses().Length;
        }
        catch
        {
            processCount = 0;
        }

        CpuHistory.Enqueue(cpu);
        if (CpuHistory.Count > MaxHistory) CpuHistory.Dequeue();

        RamHistory.Enqueue(ramPct);
        if (RamHistory.Count > MaxHistory) RamHistory.Dequeue();

        var peak = Math.Max(cpu, ramPct);
        string loadLevel;
        string loadColor;
        if (peak >= 85)
        {
            loadLevel = "Hoch / Kritisch";
            loadColor = "#EF4444";
        }
        else if (peak >= 60)
        {
            loadLevel = "Erhöht";
            loadColor = "#F59E0B";
        }
        else
        {
            loadLevel = "Normal / Optimal";
            loadColor = "#10B981";
        }

        return new SystemSnapshot
        {
            CpuPercent = cpu,
            RamPercent = ramPct,
            RamTotalBytes = ramTotal,
            RamUsedBytes = ramUsed,
            RamAvailableBytes = ramAvail,
            TotalDiskBytes = totalDisk,
            FreeDiskBytes = freeDisk,
            ProcessCount = processCount,
            AutostartCount = autostartCount,
            UnusedProgramCount = unusedProgramCount,
            Drives = drives,
            LoadLevel = loadLevel,
            LoadColor = loadColor
        };
    }

    private double SampleCpuPercent()
    {
        if (!NativeMethods.GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
            return 0;

        ulong idle = idleFt.ToUInt64();
        ulong kernel = kernelFt.ToUInt64();
        ulong user = userFt.ToUInt64();

        if (!_hasBaseline)
        {
            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            _hasBaseline = true;
            return 0;
        }

        ulong idleDelta = idle - _prevIdle;
        ulong kernelDelta = kernel - _prevKernel;
        ulong userDelta = user - _prevUser;

        _prevIdle = idle;
        _prevKernel = kernel;
        _prevUser = user;

        ulong total = kernelDelta + userDelta;
        if (total == 0) return 0;

        double usage = (double)(total - idleDelta) / total * 100.0;
        return Math.Clamp(usage, 0, 100);
    }

    public static (long total, long available, long used, double percent) GetMemoryInfo()
    {
        var mem = new NativeMethods.MEMORYSTATUSEX();
        if (!NativeMethods.GlobalMemoryStatusEx(mem))
            return (0, 0, 0, 0);

        long total = (long)mem.ullTotalPhys;
        long avail = (long)mem.ullAvailPhys;
        long used = Math.Max(0, total - avail);
        double pct = total > 0 ? (double)used / total * 100.0 : 0;
        return (total, avail, used, Math.Clamp(pct, 0, 100));
    }

    public static List<DriveSummaryItem> GetDrives()
    {
        var list = new List<DriveSummaryItem>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady || d.DriveType is not (DriveType.Fixed or DriveType.Removable))
                        continue;

                    list.Add(new DriveSummaryItem
                    {
                        Name = d.Name,
                        VolumeLabel = d.VolumeLabel,
                        FileSystem = d.DriveFormat,
                        DriveType = d.DriveType == DriveType.Fixed ? "Internes Laufwerk" : "Wechseldatenträger",
                        TotalBytes = d.TotalSize,
                        FreeBytes = d.AvailableFreeSpace
                    });
                }
                catch
                {
                    // Skip inaccessible drive
                }
            }
        }
        catch
        {
            // Ignore
        }
        return list;
    }

    public static StaticSystemInfo GetStaticSystemInfo()
    {
        var info = new StaticSystemInfo
        {
            LogicalCores = Environment.ProcessorCount,
            MachineName = Environment.MachineName,
            UserName = Environment.UserName,
            Architecture = Environment.Is64BitOperatingSystem ? "64-Bit" : "32-Bit"
        };

        var (ramTotal, _, _, _) = GetMemoryInfo();
        info.TotalRamBytes = ramTotal;

        try
        {
            using var cpuKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (cpuKey != null)
            {
                info.CpuModel = cpuKey.GetValue("ProcessorNameString")?.ToString()?.Trim() ?? "Unbekannt";
                var mhz = cpuKey.GetValue("~MHz");
                if (mhz != null)
                    info.CpuSpeed = $"{mhz} MHz";
            }
        }
        catch { }

        try
        {
            using var osKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (osKey != null)
            {
                string product = osKey.GetValue("ProductName")?.ToString() ?? "Windows";
                string displayVersion = osKey.GetValue("DisplayVersion")?.ToString() ?? string.Empty;
                string build = osKey.GetValue("CurrentBuild")?.ToString() ?? string.Empty;
                string ubr = osKey.GetValue("UBR")?.ToString() ?? string.Empty;

                if (int.TryParse(build, out int buildNum) && buildNum >= 22000 && product.Contains("Windows 10"))
                    product = product.Replace("Windows 10", "Windows 11");

                info.WindowsVersion = string.IsNullOrWhiteSpace(displayVersion) ? product : $"{product} ({displayVersion})";
                info.WindowsBuild = string.IsNullOrWhiteSpace(ubr) ? build : $"{build}.{ubr}";
            }
        }
        catch { }

        try
        {
            using var gpuRoot = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (gpuRoot != null)
            {
                var gpus = new List<string>();
                foreach (var sub in gpuRoot.GetSubKeyNames())
                {
                    if (!sub.StartsWith("00")) continue;
                    using var subKey = gpuRoot.OpenSubKey(sub);
                    var desc = subKey?.GetValue("DriverDesc")?.ToString();
                    if (!string.IsNullOrWhiteSpace(desc) && !gpus.Contains(desc))
                        gpus.Add(desc);
                }
                if (gpus.Count > 0)
                    info.GpuModel = string.Join(" / ", gpus);
            }
        }
        catch { }

        info.Uptime = GetUptimeString();
        return info;
    }

    public static string GetUptimeString()
    {
        var ts = TimeSpan.FromMilliseconds(NativeMethods.GetTickCount64());
        return ts.Days > 0
            ? $"{ts.Days} T, {ts.Hours} Std, {ts.Minutes} Min"
            : $"{ts.Hours} Std, {ts.Minutes} Min";
    }
}
