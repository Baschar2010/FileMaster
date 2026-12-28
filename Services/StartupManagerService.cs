using System.IO;
using FileMaster.Models;
using Microsoft.Win32;

namespace FileMaster.Services;

public class StartupManagerService
{
    private const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string WowRunSubKey = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ApprovedRun32SubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";
    private const string ApprovedFolderSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    public List<StartupEntryItem> GetStartupEntries()
    {
        var items = new List<StartupEntryItem>();

        ReadRegistryRunKey(Registry.CurrentUser, RunSubKey, ApprovedRunSubKey, false, "Benutzer-Registry (HKCU)", items);
        ReadRegistryRunKey(Registry.LocalMachine, RunSubKey, ApprovedRunSubKey, true, "System-Registry (HKLM)", items);
        ReadRegistryRunKey(Registry.LocalMachine, WowRunSubKey, ApprovedRun32SubKey, true, "System-Registry 32-Bit", items);

        ReadStartupFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup), false, "Benutzer-Autostart-Ordner", items);
        ReadStartupFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), true, "Allgemeiner Autostart-Ordner", items);

        return items
            .OrderByDescending(i => i.IsEnabled)
            .ThenBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void ReadRegistryRunKey(RegistryKey root, string subKeyPath, string approvedPath, bool isMachine, string startType, List<StartupEntryItem> items)
    {
        try
        {
            using var key = root.OpenSubKey(subKeyPath, false);
            if (key == null) return;

            var approvedMap = ReadApprovedStates(root, approvedPath);

            foreach (var name in key.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                string command = key.GetValue(name)?.ToString() ?? string.Empty;
                string exePath = FileMetadataCache.ExtractExecutablePath(command);
                bool fileExists = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath);
                var meta = FileMetadataCache.Get(fileExists ? exePath : null);
                bool enabled = !approvedMap.TryGetValue(name, out var isEnabled) || isEnabled;

                bool isUnknown = !fileExists || (!meta.IsSigned && meta.Publisher == "Unbekannt");
                string displayName = !string.IsNullOrWhiteSpace(meta.ProductName) ? meta.ProductName : name;

                items.Add(new StartupEntryItem
                {
                    Name = name,
                    DisplayName = displayName,
                    Command = command,
                    FilePath = exePath,
                    Publisher = meta.Publisher,
                    StartType = startType,
                    RegistrySubKey = subKeyPath,
                    ApprovedSubKey = approvedPath,
                    IsMachineWide = isMachine,
                    IsStartupFolder = false,
                    IsEnabled = enabled,
                    IsUnknown = isUnknown,
                    FileExists = fileExists,
                    SignatureStatus = meta.SignatureStatus
                });
            }
        }
        catch
        {
            // Skip inaccessible keys
        }
    }

    private void ReadStartupFolder(string folderPath, bool isMachine, string startType, List<StartupEntryItem> items)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return;

        var root = isMachine ? Registry.LocalMachine : Registry.CurrentUser;
        var approvedMap = ReadApprovedStates(root, ApprovedFolderSubKey);

        try
        {
            foreach (var file in Directory.EnumerateFiles(folderPath))
            {
                var fileName = Path.GetFileName(file);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;

                bool enabled = !approvedMap.TryGetValue(fileName, out var isEnabled) || isEnabled;
                var meta = FileMetadataCache.Get(file);
                bool isUnknown = !meta.IsSigned && meta.Publisher == "Unbekannt";

                items.Add(new StartupEntryItem
                {
                    Name = fileName,
                    DisplayName = Path.GetFileNameWithoutExtension(file),
                    Command = file,
                    FilePath = file,
                    Publisher = meta.Publisher,
                    StartType = startType,
                    ApprovedSubKey = ApprovedFolderSubKey,
                    IsMachineWide = isMachine,
                    IsStartupFolder = true,
                    IsEnabled = enabled,
                    IsUnknown = isUnknown,
                    FileExists = true,
                    SignatureStatus = meta.SignatureStatus
                });
            }
        }
        catch
        {
            // Skip inaccessible folder
        }
    }

    private static Dictionary<string, bool> ReadApprovedStates(RegistryKey root, string approvedSubKey)
    {
        var map = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var key = root.OpenSubKey(approvedSubKey, false);
            if (key == null) return map;

            foreach (var name in key.GetValueNames())
            {
                if (key.GetValue(name) is byte[] bytes && bytes.Length >= 1)
                {
                    // Even (0x02, 0x06) = Enabled; Odd (0x03, 0x07) = Disabled
                    bool enabled = (bytes[0] & 0x01) == 0;
                    map[name] = enabled;
                }
            }
        }
        catch
        {
            // Ignore
        }
        return map;
    }

    public (bool success, string message) SetStartupEnabled(StartupEntryItem entry, bool enable)
    {
        try
        {
            var root = entry.IsMachineWide ? Registry.LocalMachine : Registry.CurrentUser;
            using var key = root.CreateSubKey(entry.ApprovedSubKey, true);
            if (key == null)
                return (false, "Registry-Schlüssel konnte nicht geöffnet werden.");

            byte[] data = new byte[12];
            if (enable)
            {
                data[0] = 0x02;
            }
            else
            {
                data[0] = 0x03;
                long ft = DateTime.UtcNow.ToFileTimeUtc();
                BitConverter.GetBytes(ft).CopyTo(data, 4);
            }

            key.SetValue(entry.Name, data, RegistryValueKind.Binary);
            entry.IsEnabled = enable;
            return (true, enable
                ? $"Autostart für \"{entry.DisplayName}\" wurde aktiviert."
                : $"Autostart für \"{entry.DisplayName}\" wurde deaktiviert.");
        }
        catch (UnauthorizedAccessException)
        {
            return (false, "Keine Administratorrechte. Bitte FileMaster als Administrator ausführen, um systemweite Einträge zu ändern.");
        }
        catch (Exception ex)
        {
            return (false, $"Fehler beim Ändern des Autostarts: {ex.Message}");
        }
    }
}
