using System.Diagnostics;
using System.IO;
using System.Security.Cryptography.X509Certificates;

namespace FileMaster.Services;

public record FileMetadata(string Publisher, string ProductName, bool IsSigned, string SignatureStatus, bool IsMicrosoft);

public static class FileMetadataCache
{
    private static readonly object _lock = new();
    private static readonly Dictionary<string, FileMetadata> _cache = new(StringComparer.OrdinalIgnoreCase);

    public static FileMetadata Get(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return new FileMetadata("Unbekannt", string.Empty, false, "Nicht prüfbar", false);

        lock (_lock)
        {
            if (_cache.TryGetValue(filePath, out var existing))
                return existing;
        }

        var meta = Inspect(filePath);
        lock (_lock)
        {
            if (_cache.Count > 2000)
                _cache.Clear();
            _cache[filePath] = meta;
        }
        return meta;
    }

    private static FileMetadata Inspect(string path)
    {
        string publisher = "Unbekannt";
        string productName = string.Empty;
        bool isSigned = false;
        string signatureStatus = "Nicht signiert";

        if (!File.Exists(path))
            return new FileMetadata("Unbekannt", string.Empty, false, "Datei nicht gefunden", false);

        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            if (!string.IsNullOrWhiteSpace(info.CompanyName))
                publisher = info.CompanyName.Trim();
            if (!string.IsNullOrWhiteSpace(info.FileDescription))
                productName = info.FileDescription.Trim();
            else if (!string.IsNullOrWhiteSpace(info.ProductName))
                productName = info.ProductName.Trim();
        }
        catch
        {
            // Ignore metadata errors
        }

        try
        {
#pragma warning disable SYSLIB0057
            using var cert = X509Certificate.CreateFromSignedFile(path);
            if (cert != null)
            {
                isSigned = true;
                var subject = cert.Subject ?? string.Empty;
                var cn = ExtractCommonName(subject);
                signatureStatus = string.IsNullOrWhiteSpace(cn) ? "Signiert" : $"Signiert ({cn})";
                if (publisher == "Unbekannt" && !string.IsNullOrWhiteSpace(cn))
                    publisher = cn;
            }
#pragma warning restore SYSLIB0057
        }
        catch
        {
            isSigned = false;
            signatureStatus = "Nicht signiert";
        }

        bool isMicrosoft = publisher.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)
            || signatureStatus.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);

        return new FileMetadata(publisher, productName, isSigned, signatureStatus, isMicrosoft);
    }

    private static string ExtractCommonName(string subject)
    {
        foreach (var part in subject.Split(','))
        {
            var trimmed = part.Trim();
            if (trimmed.StartsWith("CN=", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed[3..].Trim().Trim('"');
            }
        }
        return string.Empty;
    }

    public static string ExtractExecutablePath(string rawCommand)
    {
        if (string.IsNullOrWhiteSpace(rawCommand))
            return string.Empty;

        var cmd = Environment.ExpandEnvironmentVariables(rawCommand.Trim());
        if (cmd.StartsWith('\"'))
        {
            int endQuote = cmd.IndexOf('\"', 1);
            if (endQuote > 1)
                return cmd[1..endQuote].Trim();
        }

        int exeIdx = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx > 0)
            return cmd[..(exeIdx + 4)].Trim();

        int firstSpace = cmd.IndexOf(' ');
        return firstSpace > 0 ? cmd[..firstSpace].Trim() : cmd;
    }
}
