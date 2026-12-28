using System.Diagnostics;
using System.Globalization;
using System.IO;
using FileMaster.Models;
using Microsoft.Win32;

namespace FileMaster.Services;

public class InstalledProgramsService
{
    private static readonly string[] SystemPublishers =
    {
        "Microsoft Corporation"
    };

    private static readonly string[] ProtectedNameFragments =
    {
        "Visual C++", ".NET ", "Windows SDK", "Windows Software Development",
        "Microsoft Edge WebView2", "Windows Driver Package", "Security Update",
        "Update for Windows", "Hotfix", "Microsoft Windows Desktop Runtime",
        "ASP.NET Core", "DirectX", "Vulkan Runtime"
    };

    public List<InstalledProgramItem> GetInstalledPrograms()
    {
        var list = new List<InstalledProgramItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        ReadKey(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", seen, list);
        ReadKey(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", seen, list);
        ReadKey(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", seen, list);

        return list
            .OrderByDescending(p => p.IsLongUnused)
            .ThenByDescending(p => p.SizeBytes)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void ReadKey(RegistryKey root, string subKeyPath, HashSet<string> seen, List<InstalledProgramItem> list)
    {
        try
        {
            using var rootKey = root.OpenSubKey(subKeyPath, false);
            if (rootKey == null) return;

            foreach (var subName in rootKey.GetSubKeyNames())
            {
                try
                {
                    using var appKey = rootKey.OpenSubKey(subName, false);
                    if (appKey == null) continue;

                    string displayName = appKey.GetValue("DisplayName")?.ToString()?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(displayName)) continue;

                    // Skip Windows system components and updates
                    var sysComp = appKey.GetValue("SystemComponent");
                    if (sysComp is int sc && sc == 1) continue;

                    var releaseType = appKey.GetValue("ReleaseType")?.ToString();
                    if (!string.IsNullOrWhiteSpace(releaseType) &&
                        (releaseType.Contains("Update", StringComparison.OrdinalIgnoreCase) ||
                         releaseType.Contains("Hotfix", StringComparison.OrdinalIgnoreCase)))
                        continue;

                    string publisher = appKey.GetValue("Publisher")?.ToString()?.Trim() ?? "Unbekannt";
                    string uninstall = appKey.GetValue("UninstallString")?.ToString()?.Trim() ?? string.Empty;
                    string quietUninstall = appKey.GetValue("QuietUninstallString")?.ToString()?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(uninstall) && string.IsNullOrWhiteSpace(quietUninstall))
                        continue;

                    if (IsProtectedSystemComponent(displayName, publisher))
                        continue;

                    if (!seen.Add(displayName)) continue;

                    string version = appKey.GetValue("DisplayVersion")?.ToString()?.Trim() ?? string.Empty;
                    string location = appKey.GetValue("InstallLocation")?.ToString()?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(location))
                    {
                        var icon = appKey.GetValue("DisplayIcon")?.ToString();
                        if (!string.IsNullOrWhiteSpace(icon))
                        {
                            var exe = FileMetadataCache.ExtractExecutablePath(icon);
                            if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
                                location = Path.GetDirectoryName(exe) ?? string.Empty;
                        }
                    }

                    long sizeBytes = 0;
                    var estSize = appKey.GetValue("EstimatedSize");
                    if (estSize is int kb && kb > 0)
                        sizeBytes = kb * 1024L;
                    else if (estSize is long kbl && kbl > 0)
                        sizeBytes = kbl * 1024L;

                    DateTime? installDate = ParseInstallDate(appKey.GetValue("InstallDate")?.ToString());
                    DateTime? lastUsed = DetectLastUsedDate(location, installDate);

                    bool isLongUnused = false;
                    string lastUsedDisplay;
                    if (lastUsed.HasValue)
                    {
                        int daysAgo = (int)(DateTime.Now - lastUsed.Value).TotalDays;
                        lastUsedDisplay = daysAgo <= 0 ? "Heute" : $"vor {daysAgo} Tagen ({lastUsed.Value:dd.MM.yyyy})";
                        isLongUnused = daysAgo >= 90;
                    }
                    else
                    {
                        lastUsedDisplay = "Nicht zuverlässig verfügbar";
                        if (installDate.HasValue && (DateTime.Now - installDate.Value).TotalDays >= 180)
                            isLongUnused = true;
                    }

                    list.Add(new InstalledProgramItem
                    {
                        Name = displayName,
                        Publisher = publisher,
                        Version = version,
                        InstallLocation = location,
                        UninstallString = uninstall,
                        QuietUninstallString = quietUninstall,
                        SizeBytes = sizeBytes,
                        InstallDate = installDate,
                        LastUsedDate = lastUsed,
                        LastUsedDisplay = lastUsedDisplay,
                        IsLongUnused = isLongUnused
                    });
                }
                catch { }
            }
        }
        catch { }
    }

    private static bool IsProtectedSystemComponent(string name, string publisher)
    {
        if (ProtectedNameFragments.Any(f => name.Contains(f, StringComparison.OrdinalIgnoreCase)))
            return true;

        if (SystemPublishers.Any(p => publisher.Equals(p, StringComparison.OrdinalIgnoreCase)))
        {
            if (name.StartsWith("Windows ", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Runtime", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Defender", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Edge", StringComparison.OrdinalIgnoreCase) && name.Contains("WebView", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static DateTime? ParseInstallDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (raw.Length == 8 && DateTime.TryParseExact(raw, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return dt;
        return null;
    }

    private static DateTime? DetectLastUsedDate(string installLocation, DateTime? installDate)
    {
        if (string.IsNullOrWhiteSpace(installLocation) || !Directory.Exists(installLocation))
            return null;

        try
        {
            DateTime? latest = null;
            foreach (var exe in Directory.EnumerateFiles(installLocation, "*.exe", SearchOption.TopDirectoryOnly).Take(8))
            {
                var fi = new FileInfo(exe);
                if (fi.LastAccessTime > (latest ?? DateTime.MinValue) && fi.LastAccessTime.Year >= 2015)
                    latest = fi.LastAccessTime;
            }

            if (latest.HasValue && installDate.HasValue && latest.Value < installDate.Value)
                return null;

            return latest;
        }
        catch
        {
            return null;
        }
    }

    public (bool success, string message) LaunchUninstaller(InstalledProgramItem item)
    {
        string cmd = !string.IsNullOrWhiteSpace(item.UninstallString) ? item.UninstallString : item.QuietUninstallString;
        if (string.IsNullOrWhiteSpace(cmd))
            return (false, $"Kein Deinstallationsbefehl für \"{item.Name}\" gefunden.");

        try
        {
            string expanded = Environment.ExpandEnvironmentVariables(cmd.Trim());
            string fileName;
            string arguments = string.Empty;

            if (expanded.StartsWith('\"'))
            {
                int end = expanded.IndexOf('\"', 1);
                fileName = expanded[1..end];
                arguments = end + 1 < expanded.Length ? expanded[(end + 1)..].Trim() : string.Empty;
            }
            else if (expanded.StartsWith("msiexec", StringComparison.OrdinalIgnoreCase))
            {
                fileName = "msiexec.exe";
                int space = expanded.IndexOf(' ');
                arguments = space > 0 ? expanded[(space + 1)..].Trim() : string.Empty;
            }
            else
            {
                int exeIdx = expanded.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (exeIdx > 0)
                {
                    fileName = expanded[..(exeIdx + 4)].Trim();
                    arguments = expanded[(exeIdx + 4)..].Trim();
                }
                else
                {
                    fileName = expanded;
                }
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = true
            });

            return (true, $"Deinstallation für \"{item.Name}\" wurde gestartet.");
        }
        catch (Exception ex)
        {
            return (false, $"Deinstallation konnte nicht gestartet werden: {ex.Message}");
        }
    }
}
