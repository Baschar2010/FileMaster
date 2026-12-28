using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using FileMaster.Models;

namespace FileMaster.Services;

public class StorageManagerService
{
    private static readonly EnumerationOptions SafeEnumOptions = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
    };

    public Task<List<StorageFileItem>> ScanLargeFilesAsync(
        string rootPath, long minBytes, IProgress<string>? progress, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var results = new List<StorageFileItem>();
            int scanned = 0;

            foreach (var file in EnumerateFilesSafe(rootPath, ct))
            {
                ct.ThrowIfCancellationRequested();
                scanned++;
                if (scanned % 400 == 0)
                    progress?.Report($"Durchsuche Dateien... ({scanned:N0} geprüft, {results.Count} groß)");

                try
                {
                    var fi = new FileInfo(file);
                    if (fi.Length >= minBytes)
                    {
                        results.Add(new StorageFileItem
                        {
                            Name = fi.Name,
                            FullPath = fi.FullName,
                            DirectoryPath = fi.DirectoryName ?? string.Empty,
                            Category = "Große Datei",
                            SizeBytes = fi.Length,
                            LastModified = fi.LastWriteTime
                        });
                    }
                }
                catch { }
            }

            return results.OrderByDescending(r => r.SizeBytes).Take(500).ToList();
        }, ct);
    }

    public Task<List<StorageFileItem>> ScanDuplicateFilesAsync(
        string rootPath, long minBytes, IProgress<string>? progress, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var bySize = new Dictionary<long, List<string>>();
            int scanned = 0;

            foreach (var file in EnumerateFilesSafe(rootPath, ct))
            {
                ct.ThrowIfCancellationRequested();
                scanned++;
                if (scanned % 500 == 0)
                    progress?.Report($"Sammle Dateigrößen... ({scanned:N0} geprüft)");

                try
                {
                    var fi = new FileInfo(file);
                    if (fi.Length < minBytes) continue;

                    if (!bySize.TryGetValue(fi.Length, out var list))
                    {
                        list = new List<string>();
                        bySize[fi.Length] = list;
                    }
                    list.Add(fi.FullName);
                }
                catch { }
            }

            var candidates = bySize.Where(kv => kv.Value.Count > 1).ToList();
            var hashGroups = new Dictionary<string, List<StorageFileItem>>();
            int hashed = 0;

            foreach (var group in candidates)
            {
                var partialMap = new Dictionary<string, List<string>>();
                foreach (var path in group.Value)
                {
                    ct.ThrowIfCancellationRequested();
                    string? pHash = ComputePartialHash(path);
                    if (pHash == null) continue;
                    if (!partialMap.TryGetValue(pHash, out var pList))
                    {
                        pList = new List<string>();
                        partialMap[pHash] = pList;
                    }
                    pList.Add(path);
                }

                foreach (var pg in partialMap.Where(x => x.Value.Count > 1))
                {
                    foreach (var path in pg.Value)
                    {
                        ct.ThrowIfCancellationRequested();
                        hashed++;
                        if (hashed % 20 == 0)
                            progress?.Report($"Prüfe Duplikate (SHA-256)... ({hashed} Dateien)");

                        string? fullHash = ComputeFullHash(path);
                        if (fullHash == null) continue;

                        if (!hashGroups.TryGetValue(fullHash, out var hList))
                        {
                            hList = new List<StorageFileItem>();
                            hashGroups[fullHash] = hList;
                        }

                        var fi = new FileInfo(path);
                        hList.Add(new StorageFileItem
                        {
                            Name = fi.Name,
                            FullPath = fi.FullName,
                            DirectoryPath = fi.DirectoryName ?? string.Empty,
                            Category = "Duplikat",
                            SizeBytes = fi.Length,
                            LastModified = fi.LastWriteTime,
                            HashGroup = fullHash[..Math.Min(8, fullHash.Length)].ToUpperInvariant()
                        });
                    }
                }
            }

            var results = new List<StorageFileItem>();
            foreach (var dupGroup in hashGroups.Values.Where(v => v.Count > 1).OrderByDescending(v => v[0].SizeBytes))
            {
                for (int i = 0; i < dupGroup.Count; i++)
                {
                    dupGroup[i].IsDuplicateOriginal = i == 0;
                    dupGroup[i].IsSelected = i > 0;
                    dupGroup[i].Category = i == 0 ? "Original (behalten)" : "Duplikat";
                    results.Add(dupGroup[i]);
                }
            }
            return results.Take(600).ToList();
        }, ct);
    }

    public Task<List<StorageFileItem>> ScanTempFilesAsync(IProgress<string>? progress, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var targets = new List<(string label, string path)>
            {
                ("Benutzer-Temp", Path.GetTempPath()),
                ("Windows-Temp", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp")),
                ("Edge-Cache", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Edge\User Data\Default\Cache")),
                ("Chrome-Cache", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\User Data\Default\Cache")),
                ("Crash-Dumps", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrashDumps"))
            };

            var results = new List<StorageFileItem>();
            foreach (var (label, folder) in targets)
            {
                if (!Directory.Exists(folder)) continue;
                progress?.Report($"Scanne {label}...");

                foreach (var file in EnumerateFilesSafe(folder, ct))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var fi = new FileInfo(file);
                        if (fi.Length == 0) continue;
                        results.Add(new StorageFileItem
                        {
                            Name = fi.Name,
                            FullPath = fi.FullName,
                            DirectoryPath = fi.DirectoryName ?? string.Empty,
                            Category = label,
                            SizeBytes = fi.Length,
                            LastModified = fi.LastWriteTime,
                            IsSelected = true
                        });
                    }
                    catch { }
                }
            }

            return results.OrderByDescending(r => r.SizeBytes).Take(1000).ToList();
        }, ct);
    }

    public Task<List<StorageFolderItem>> AnalyzeFoldersAsync(
        string rootPath, IProgress<string>? progress, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var folders = new List<StorageFolderItem>();
            if (!Directory.Exists(rootPath)) return folders;

            long totalParent = 0;
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(rootPath, "*", SafeEnumOptions))
                {
                    ct.ThrowIfCancellationRequested();
                    string dirName = Path.GetFileName(dir);
                    progress?.Report($"Analysiere Ordner: {dirName}...");

                    long size = 0;
                    int count = 0;
                    foreach (var file in EnumerateFilesSafe(dir, ct))
                    {
                        try
                        {
                            size += new FileInfo(file).Length;
                            count++;
                        }
                        catch { }
                    }

                    totalParent += size;
                    folders.Add(new StorageFolderItem
                    {
                        Name = dirName,
                        FullPath = dir,
                        SizeBytes = size,
                        FileCount = count
                    });
                }
            }
            catch { }

            if (totalParent > 0)
            {
                foreach (var f in folders)
                    f.PercentageOfParent = (double)f.SizeBytes / totalParent * 100.0;
            }

            return folders.OrderByDescending(f => f.SizeBytes).ToList();
        }, ct);
    }

    public static (int deleted, int failed, long freedBytes) DeleteFiles(IEnumerable<StorageFileItem> files, bool useRecycleBin)
    {
        int deleted = 0, failed = 0;
        long freed = 0;

        foreach (var item in files)
        {
            try
            {
                if (!File.Exists(item.FullPath))
                    continue;

                bool ok;
                if (useRecycleBin)
                {
                    ok = NativeMethods.MoveToRecycleBin(item.FullPath);
                }
                else
                {
                    File.SetAttributes(item.FullPath, FileAttributes.Normal);
                    File.Delete(item.FullPath);
                    ok = true;
                }

                if (ok)
                {
                    deleted++;
                    freed += item.SizeBytes;
                }
                else
                {
                    failed++;
                }
            }
            catch
            {
                failed++;
            }
        }

        return (deleted, failed, freed);
    }

    public static void RevealInExplorer(string path)
    {
        try
        {
            if (File.Exists(path))
                Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Directory.Exists(path))
                Process.Start("explorer.exe", $"\"{path}\"");
        }
        catch { }
    }

    public static (long sizeBytes, long itemCount) GetRecycleBinInfo()
    {
        try
        {
            var info = new NativeMethods.SHQUERYRBINFO();
            info.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(info);
            if (NativeMethods.SHQueryRecycleBin(null, ref info) == 0)
                return (info.i64Size, info.i64NumItems);
        }
        catch { }
        return (0, 0);
    }

    private static IEnumerable<string> EnumerateFilesSafe(string rootPath, CancellationToken ct)
    {
        var stack = new Stack<string>();
        stack.Push(rootPath);

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var current = stack.Pop();

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(current, "*", SafeEnumOptions);
            }
            catch
            {
                continue;
            }

            foreach (var f in files)
                yield return f;

            IEnumerable<string> dirs;
            try
            {
                dirs = Directory.EnumerateDirectories(current, "*", SafeEnumOptions);
            }
            catch
            {
                continue;
            }

            foreach (var d in dirs)
            {
                // Skip problematic virtual/system folders
                var name = Path.GetFileName(d);
                if (name.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase))
                    continue;
                stack.Push(d);
            }
        }
    }

    private static string? ComputePartialHash(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            byte[] buffer = new byte[Math.Min(65536, fs.Length)];
            int read = fs.Read(buffer, 0, buffer.Length);
            return Convert.ToHexString(SHA256.HashData(buffer.AsSpan(0, read)));
        }
        catch
        {
            return null;
        }
    }

    private static string? ComputeFullHash(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return Convert.ToHexString(SHA256.HashData(fs));
        }
        catch
        {
            return null;
        }
    }
}
