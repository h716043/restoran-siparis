using System;
using System.IO;
using System.IO.Compression;
using System.Threading;

namespace RestoranPOS.Shared;

/// <summary>
/// Zip-Slip korumalı ve antivirüs/Windows geçici dosya kilitlerine karşı tekrar denemeli arşiv çıkartıcı.
/// </summary>
public static class ArchiveExtractor
{
    public static int ExtractWithRetry(
        ZipArchive archive,
        string targetDir,
        IProgress<(int Extracted, int Total, string EntryName)>? progress = null,
        Func<string, bool>? shouldSkipEntry = null,
        int maxAttempts = 5,
        int retryDelayMs = 250)
    {
        var fullTargetRoot = Path.GetFullPath(targetDir);
        if (!fullTargetRoot.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
            fullTargetRoot += Path.DirectorySeparatorChar;

        Directory.CreateDirectory(fullTargetRoot);

        int total = 0;
        foreach (var e in archive.Entries)
        {
            if (!string.IsNullOrEmpty(e.Name))
                total++;
        }

        int processed = 0;
        int extractedFiles = 0;

        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
                continue;

            processed++;
            var normalizedRel = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            if (shouldSkipEntry != null && shouldSkipEntry(normalizedRel))
            {
                progress?.Report((processed, total, normalizedRel));
                continue;
            }

            var destPath = Path.GetFullPath(Path.Combine(fullTargetRoot, normalizedRel));
            if (!destPath.StartsWith(fullTargetRoot, StringComparison.OrdinalIgnoreCase))
                continue; // Zip-Slip koruması

            var parentDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    entry.ExtractToFile(destPath, overwrite: true);
                    extractedFiles++;
                    break;
                }
                catch (IOException) when (attempt < Math.Max(1, maxAttempts))
                {
                    Thread.Sleep(Math.Max(10, retryDelayMs));
                }
                catch (UnauthorizedAccessException) when (attempt < Math.Max(1, maxAttempts))
                {
                    Thread.Sleep(Math.Max(10, retryDelayMs));
                }
            }

            progress?.Report((processed, total, normalizedRel));
        }

        return extractedFiles;
    }
}
