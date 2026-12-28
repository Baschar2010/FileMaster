using System.Diagnostics;
using System.IO;
using FileMaster.Models;

namespace FileMaster.Services;

public class ProcessManagerService
{
    private readonly Dictionary<int, (TimeSpan cpuTime, DateTime timestamp)> _prevCpuSamples = new();
    private readonly int _logicalCores = Math.Max(1, Environment.ProcessorCount);

    private static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
    private static readonly string System32Dir = Environment.GetFolderPath(Environment.SpecialFolder.System).TrimEnd('\\') + "\\";
    private static readonly string SysWow64Dir = Path.Combine(WindowsDir, "SysWOW64") + "\\";
    private static readonly string ProgramFilesDir = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles).TrimEnd('\\') + "\\";

    private static readonly HashSet<string> CriticalSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "smss", "csrss", "wininit", "services", "lsass", "lsm",
        "winlogon", "svchost", "dwm", "fontdrvhost", "sihost", "ctfmon", "explorer",
        "msmpeng", "nissrv", "securityhealthservice", "securityhealthsystray",
        "windefend", "wuauclt", "usoclient", "tiworker", "trustedinstaller",
        "audiodg", "spoolsv", "searchindexer", "memory compression", "registry",
        "dashost", "dllhost", "taskhostw", "runtimebroker", "applicationframehost",
        "shellexperiencehost", "startmenuexperiencehost", "textinputhost", "wudfhost",
        "conhost", "smartscreen", "mpcmdrun", "antimalware"
    };

    private static readonly string[] KnownBackgroundKeywords =
    {
        "discord", "spotify", "steam", "teams", "adobe", "creative cloud", "onedrive",
        "dropbox", "slack", "epicgames", "battle.net", "origin", "ea desktop", "ubisoft",
        "nvidia", "amd", "logitech", "razer", "corsair", "steelseries", "zoom", "skype",
        "whatsapp", "telegram", "notion", "figma", "vscode", "edgewebview", "googleupdate"
    };

    public List<ManagedProcessItem> GetProcesses(List<StartupEntryItem> startupEntries)
    {
        var result = new List<ManagedProcessItem>();
        var now = DateTime.UtcNow;
        var seenPids = new HashSet<int>();

        var startupByPath = new Dictionary<string, StartupEntryItem>(StringComparer.OrdinalIgnoreCase);
        var startupByName = new Dictionary<string, StartupEntryItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var se in startupEntries)
        {
            if (!string.IsNullOrWhiteSpace(se.FilePath))
                startupByPath.TryAdd(se.FilePath, se);
            var exeName = Path.GetFileNameWithoutExtension(se.FilePath);
            if (!string.IsNullOrWhiteSpace(exeName))
                startupByName.TryAdd(exeName, se);
        }

        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch
        {
            return result;
        }

        foreach (var proc in processes)
        {
            try
            {
                int pid = proc.Id;
                if (pid <= 4) continue;
                seenPids.Add(pid);

                string procName = proc.ProcessName;
                double memMb = 0;
                try { memMb = proc.WorkingSet64 / (1024.0 * 1024.0); } catch { }

                double cpuPct = 0;
                try
                {
                    var totalCpu = proc.TotalProcessorTime;
                    if (_prevCpuSamples.TryGetValue(pid, out var prev))
                    {
                        var elapsedMs = (now - prev.timestamp).TotalMilliseconds;
                        if (elapsedMs > 50)
                        {
                            var cpuMs = (totalCpu - prev.cpuTime).TotalMilliseconds;
                            cpuPct = Math.Clamp(cpuMs / (elapsedMs * _logicalCores) * 100.0, 0, 100);
                        }
                    }
                    _prevCpuSamples[pid] = (totalCpu, now);
                }
                catch { }

                string filePath = string.Empty;
                try { filePath = proc.MainModule?.FileName ?? string.Empty; } catch { }

                bool responding = true;
                try { responding = proc.Responding; } catch { }

                int sessionId = -1;
                try { sessionId = proc.SessionId; } catch { }

                var meta = FileMetadataCache.Get(filePath);
                string programName = !string.IsNullOrWhiteSpace(meta.ProductName) ? meta.ProductName : procName;

                StartupEntryItem? matchedStartup = null;
                if (!string.IsNullOrWhiteSpace(filePath) && startupByPath.TryGetValue(filePath, out var byPath))
                    matchedStartup = byPath;
                else if (startupByName.TryGetValue(procName, out var byName))
                    matchedStartup = byName;

                var (category, reason) = ClassifyProcess(
                    procName, filePath, sessionId, meta, matchedStartup != null);

                result.Add(new ManagedProcessItem
                {
                    Pid = pid,
                    ProgramName = programName,
                    ProcessName = procName,
                    MemoryMb = memMb,
                    CpuPercent = cpuPct,
                    Publisher = meta.Publisher,
                    FilePath = string.IsNullOrWhiteSpace(filePath) ? "System / Zugriff verweigert" : filePath,
                    Status = responding ? "Wird ausgeführt" : "Reagiert nicht",
                    SignatureStatus = meta.SignatureStatus,
                    IsSigned = meta.IsSigned,
                    IsMicrosoft = meta.IsMicrosoft,
                    IsInAutostart = matchedStartup != null,
                    AutostartEntryName = matchedStartup?.DisplayName ?? string.Empty,
                    Category = category,
                    ClassificationReason = reason
                });
            }
            catch
            {
                // Process exited or denied
            }
            finally
            {
                proc.Dispose();
            }
        }

        // Clean stale CPU samples
        var stale = _prevCpuSamples.Keys.Where(k => !seenPids.Contains(k)).ToList();
        foreach (var k in stale) _prevCpuSamples.Remove(k);

        return result
            .OrderByDescending(p => p.CpuPercent)
            .ThenByDescending(p => p.MemoryMb)
            .ToList();
    }

    private static (ProcessCategory category, string reason) ClassifyProcess(
        string procName, string filePath, int sessionId, FileMetadata meta, bool isInAutostart)
    {
        bool inWindowsPath = !string.IsNullOrWhiteSpace(filePath) &&
            (filePath.StartsWith(System32Dir, StringComparison.OrdinalIgnoreCase)
             || filePath.StartsWith(SysWow64Dir, StringComparison.OrdinalIgnoreCase)
             || filePath.StartsWith(WindowsDir, StringComparison.OrdinalIgnoreCase)
             || filePath.Contains(@"\Windows Defender\", StringComparison.OrdinalIgnoreCase)
             || filePath.Contains(@"\WindowsApps\Microsoft.SecHealthUI", StringComparison.OrdinalIgnoreCase)
             || filePath.Contains(@"\WinSxS\", StringComparison.OrdinalIgnoreCase));

        bool isProtectedByNameAndContext = CriticalSystemProcesses.Contains(procName)
            && (inWindowsPath || string.IsNullOrWhiteSpace(filePath) || meta.IsMicrosoft || sessionId == 0);

        // Rule 1: Protected Windows system processes (multi-factor: path + publisher/signature + session/role)
        if (isProtectedByNameAndContext)
            return (ProcessCategory.CategoryC_ProtectedWindows, "Geschützte Windows-Systemkomponente oder Sicherheitsdienst");

        if (inWindowsPath && meta.IsMicrosoft && (meta.IsSigned || sessionId == 0))
            return (ProcessCategory.CategoryC_ProtectedWindows, "Signierte Microsoft-Systemdatei im Windows-Verzeichnis");

        if (string.IsNullOrWhiteSpace(filePath) && sessionId == 0)
            return (ProcessCategory.CategoryC_ProtectedWindows, "Geschützter Systemdienst (Sitzung 0, eingeschränkter Zugriff)");

        // Rule 2: Autostart & known persistent background applications
        bool matchesKnownBg = KnownBackgroundKeywords.Any(k =>
            procName.Contains(k, StringComparison.OrdinalIgnoreCase)
            || meta.ProductName.Contains(k, StringComparison.OrdinalIgnoreCase)
            || meta.Publisher.Contains(k, StringComparison.OrdinalIgnoreCase));

        if (isInAutostart)
            return (ProcessCategory.CategoryA_AutostartBackground, "Im Windows-Autostart registriert");

        if (matchesKnownBg && (meta.IsSigned || !string.IsNullOrWhiteSpace(filePath)))
            return (ProcessCategory.CategoryA_AutostartBackground, "Bekanntes Hintergrund- oder Launcher-Programm");

        // Rule 3: Safe-to-stop verified user applications
        bool isUserLocation = !string.IsNullOrWhiteSpace(filePath) &&
            (filePath.StartsWith(ProgramFilesDir, StringComparison.OrdinalIgnoreCase)
             || filePath.Contains(@"\Program Files (x86)\", StringComparison.OrdinalIgnoreCase)
             || filePath.Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase)
             || filePath.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase));

        if (meta.IsSigned && meta.Publisher != "Unbekannt" && isUserLocation)
            return (ProcessCategory.CategoryB_SafeToStop, "Signiertes Benutzerprogramm im Anwendungsordner");

        if (!string.IsNullOrWhiteSpace(meta.ProductName) && meta.Publisher != "Unbekannt" && isUserLocation)
            return (ProcessCategory.CategoryB_SafeToStop, "Identifiziertes Benutzerprogramm");

        // Rule 4: Unknown processes (cannot be clearly identified)
        return (ProcessCategory.CategoryD_Unknown, "Herausgeber, Signatur oder Herkunft nicht eindeutig verifizierbar");
    }

    public (bool success, string message) TerminateProcess(ManagedProcessItem item)
    {
        if (!item.CanStop)
            return (false, $"\"{item.ProgramName}\" ist als {item.CategoryShort} eingestuft und darf nicht beendet werden.");

        try
        {
            using var proc = Process.GetProcessById(item.Pid);
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: false);
                return (true, $"\"{item.ProgramName}\" (PID {item.Pid}) wurde beendet.");
            }
            return (true, $"\"{item.ProgramName}\" wurde bereits beendet.");
        }
        catch (ArgumentException)
        {
            return (true, $"\"{item.ProgramName}\" läuft nicht mehr.");
        }
        catch (Exception ex)
        {
            return (false, $"\"{item.ProgramName}\" konnte nicht beendet werden: {ex.Message}");
        }
    }
}
