namespace FileMaster.Models;

public enum ProcessCategory
{
    CategoryA_AutostartBackground,
    CategoryB_SafeToStop,
    CategoryC_ProtectedWindows,
    CategoryD_Unknown
}

public class ManagedProcessItem
{
    public int Pid { get; set; }
    public string ProgramName { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public double MemoryMb { get; set; }
    public double CpuPercent { get; set; }
    public string Publisher { get; set; } = "Unbekannt";
    public string FilePath { get; set; } = string.Empty;
    public string Status { get; set; } = "Wird ausgeführt";
    public string SignatureStatus { get; set; } = "Nicht signiert";
    public bool IsSigned { get; set; }
    public bool IsMicrosoft { get; set; }
    public bool IsInAutostart { get; set; }
    public bool IsSelected { get; set; }
    public ProcessCategory Category { get; set; }
    public string ClassificationReason { get; set; } = string.Empty;
    public string AutostartEntryName { get; set; } = string.Empty;

    public string CategoryLabel => Category switch
    {
        ProcessCategory.CategoryA_AutostartBackground => "Kat. A · Autostart/Hintergrund",
        ProcessCategory.CategoryB_SafeToStop => "Kat. B · Sicher stoppbar",
        ProcessCategory.CategoryC_ProtectedWindows => "Kat. C · Geschützt",
        _ => "Kat. D · Unbekannt"
    };

    public string CategoryShort => Category switch
    {
        ProcessCategory.CategoryA_AutostartBackground => "Kat. A",
        ProcessCategory.CategoryB_SafeToStop => "Kat. B",
        ProcessCategory.CategoryC_ProtectedWindows => "Kat. C",
        _ => "Kat. D"
    };

    public string CategoryColor => Category switch
    {
        ProcessCategory.CategoryA_AutostartBackground => "#F59E0B",
        ProcessCategory.CategoryB_SafeToStop => "#3B82F6",
        ProcessCategory.CategoryC_ProtectedWindows => "#10B981",
        _ => "#8B5CF6"
    };

    public bool CanStop => Category is ProcessCategory.CategoryA_AutostartBackground or ProcessCategory.CategoryB_SafeToStop;
    public bool CanDisableAutostart => Category == ProcessCategory.CategoryA_AutostartBackground && IsInAutostart;
    public bool CanSelectForBulk => Category == ProcessCategory.CategoryB_SafeToStop;

    public string MemoryDisplay => MemoryMb >= 1024 ? $"{MemoryMb / 1024.0:F2} GB" : $"{MemoryMb:F1} MB";
    public string CpuDisplay => $"{CpuPercent:F1} %";
}

public class StartupEntryItem
{
    public string Name { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Command { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string Publisher { get; set; } = "Unbekannt";
    public string StartType { get; set; } = string.Empty;
    public string RegistrySubKey { get; set; } = string.Empty;
    public string ApprovedSubKey { get; set; } = string.Empty;
    public bool IsMachineWide { get; set; }
    public bool IsStartupFolder { get; set; }
    public bool IsEnabled { get; set; } = true;
    public bool IsUnknown { get; set; }
    public bool FileExists { get; set; }
    public string SignatureStatus { get; set; } = "Unbekannt";

    public string StatusDisplay => IsEnabled ? "Aktiv" : "Deaktiviert";
    public string StatusColor => IsEnabled ? "#10B981" : "#6B7280";
    public string ActionButtonText => IsEnabled ? "Deaktivieren" : "Aktivieren";
}

public class InstalledProgramItem
{
    public string Name { get; set; } = string.Empty;
    public string Publisher { get; set; } = "Unbekannt";
    public string Version { get; set; } = string.Empty;
    public string InstallLocation { get; set; } = string.Empty;
    public string UninstallString { get; set; } = string.Empty;
    public string QuietUninstallString { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public DateTime? InstallDate { get; set; }
    public DateTime? LastUsedDate { get; set; }
    public string LastUsedDisplay { get; set; } = "Nicht verfügbar";
    public bool IsLongUnused { get; set; }
    public bool IsSelected { get; set; }

    public string SizeDisplay => FormatHelper.FormatBytes(SizeBytes);
    public string InstallDateDisplay => InstallDate?.ToString("dd.MM.yyyy") ?? "Unbekannt";
    public string StatusBadge => IsLongUnused ? "Lange nicht genutzt" : "Aktiv / Kürzlich";
    public string StatusColor => IsLongUnused ? "#F59E0B" : "#10B981";
}

public class StorageFileItem
{
    public string Name { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public string DirectoryPath { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public DateTime LastModified { get; set; }
    public string HashGroup { get; set; } = string.Empty;
    public bool IsSelected { get; set; }
    public bool IsDuplicateOriginal { get; set; }

    public string SizeDisplay => FormatHelper.FormatBytes(SizeBytes);
    public string ModifiedDisplay => LastModified.ToString("dd.MM.yyyy HH:mm");
}

public class StorageFolderItem
{
    public string Name { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public int FileCount { get; set; }
    public double PercentageOfParent { get; set; }

    public string SizeDisplay => FormatHelper.FormatBytes(SizeBytes);
    public string PercentDisplay => $"{PercentageOfParent:F1} %";
}

public class DriveSummaryItem
{
    public string Name { get; set; } = string.Empty;
    public string VolumeLabel { get; set; } = string.Empty;
    public string FileSystem { get; set; } = string.Empty;
    public string DriveType { get; set; } = string.Empty;
    public long TotalBytes { get; set; }
    public long FreeBytes { get; set; }
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
    public double UsedPercent => TotalBytes > 0 ? (double)UsedBytes / TotalBytes * 100.0 : 0;

    public string DisplayTitle => string.IsNullOrWhiteSpace(VolumeLabel)
        ? $"Lokaler Datenträger ({Name.TrimEnd('\\')})"
        : $"{VolumeLabel} ({Name.TrimEnd('\\')})";

    public string TotalDisplay => FormatHelper.FormatBytes(TotalBytes);
    public string FreeDisplay => FormatHelper.FormatBytes(FreeBytes);
    public string UsedDisplay => FormatHelper.FormatBytes(UsedBytes);
    public string PercentDisplay => $"{UsedPercent:F1} %";
    public string UsageColor => UsedPercent >= 90 ? "#EF4444" : UsedPercent >= 75 ? "#F59E0B" : "#3B82F6";
}

public class SystemSnapshot
{
    public double CpuPercent { get; set; }
    public double RamPercent { get; set; }
    public long RamTotalBytes { get; set; }
    public long RamUsedBytes { get; set; }
    public long RamAvailableBytes { get; set; }
    public long TotalDiskBytes { get; set; }
    public long FreeDiskBytes { get; set; }
    public int ProcessCount { get; set; }
    public int AutostartCount { get; set; }
    public int UnusedProgramCount { get; set; }
    public List<DriveSummaryItem> Drives { get; set; } = new();
    public string LoadLevel { get; set; } = "Niedrig";
    public string LoadColor { get; set; } = "#10B981";
}

public class StaticSystemInfo
{
    public string CpuModel { get; set; } = "Unbekannt";
    public int LogicalCores { get; set; }
    public string CpuSpeed { get; set; } = string.Empty;
    public long TotalRamBytes { get; set; }
    public string WindowsVersion { get; set; } = "Windows";
    public string WindowsBuild { get; set; } = string.Empty;
    public string MachineName { get; set; } = Environment.MachineName;
    public string UserName { get; set; } = Environment.UserName;
    public string Architecture { get; set; } = Environment.Is64BitOperatingSystem ? "64-Bit" : "32-Bit";
    public string GpuModel { get; set; } = "Nicht erkannt";
    public string Uptime { get; set; } = string.Empty;
}

public static class FormatHelper
{
    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) bytes = 0;
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double val = bytes;
        int unit = 0;
        while (val >= 1024.0 && unit < units.Length - 1)
        {
            val /= 1024.0;
            unit++;
        }
        return unit <= 1 ? $"{val:F0} {units[unit]}" : $"{val:F2} {units[unit]}";
    }
}
