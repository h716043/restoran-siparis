using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using RestoranPOS.Shared;

namespace RestoranPOS.Setup;

public sealed record SetupOptions(
    string InstallDir,
    bool CreateDesktopShortcut,
    bool CreateStartMenuShortcut,
    bool AutoStartWindows,
    bool OptimizePcAndFirewall,
    bool CleanInstall,
    bool IsNewFirmaPackage,
    string TursoUrl,
    string TursoToken,
    string WhatsAppGatewayUrl);

/// <summary>
/// Kurulum sırasında mevcut data/ ve .env.local korunumu, yedekleme, arşiv çıkartma ve bağımlılık kurulumunu yönetir.
/// </summary>
public static class SetupInstallerEngine
{
    public static bool HasExistingData(string installDir)
    {
        string dataDir = Path.Combine(installDir, "data");
        return File.Exists(Path.Combine(dataDir, "restaurant.sqlite")) ||
               File.Exists(Path.Combine(dataDir, "restaurant.db")) ||
               Directory.Exists(Path.Combine(dataDir, "whatsapp_auth"));
    }

    public static string? BackupExistingInstallData(string installDir, DateTime now)
    {
        string dataDir = Path.Combine(installDir, "data");
        if (!Directory.Exists(dataDir))
            return null;

        var filesToBackup = new List<string>();
        foreach (string name in new[] { "restaurant.sqlite", "restaurant.sqlite-wal", "restaurant.sqlite-shm", "restaurant.db" })
        {
            string p = Path.Combine(dataDir, name);
            if (File.Exists(p)) filesToBackup.Add(p);
        }

        string envPath = Path.Combine(installDir, ".env.local");
        bool hasEnv = File.Exists(envPath);
        if (filesToBackup.Count == 0 && !hasEnv)
            return null;

        string backupDir = Path.Combine(dataDir, "Backups");
        Directory.CreateDirectory(backupDir);
        string zipPath = Path.Combine(backupDir, $"Kurulum_Oncesi_Yedek_{now:yyyy-MM-dd_HHmmss}.zip");

        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var f in filesToBackup)
            zip.CreateEntryFromFile(f, Path.GetFileName(f));
        if (hasEnv)
            zip.CreateEntryFromFile(envPath, ".env.local");

        return zipPath;
    }

    public static void ApplyEnvConfiguration(SetupOptions opts)
    {
        string envPath = Path.Combine(opts.InstallDir, ".env.local");
        bool exists = File.Exists(envPath);

        if (exists && !opts.CleanInstall)
        {
            var existing = EnvConfigManager.Load(envPath);
            var merged = new EnvConfigState
            {
                IsNewFirmaPackage = opts.IsNewFirmaPackage,
                TursoDatabaseUrl = !string.IsNullOrWhiteSpace(opts.TursoUrl)
                    ? opts.TursoUrl.Trim()
                    : existing.TursoDatabaseUrl,
                TursoAuthToken = !string.IsNullOrWhiteSpace(opts.TursoToken)
                    ? opts.TursoToken.Trim()
                    : existing.TursoAuthToken,
                WhatsAppGatewayUrl = !string.IsNullOrWhiteSpace(opts.WhatsAppGatewayUrl)
                    ? opts.WhatsAppGatewayUrl.Trim()
                    : existing.WhatsAppGatewayUrl,
                ExtraVariables = existing.ExtraVariables
            };
            EnvConfigManager.Save(envPath, merged);
            return;
        }

        EnvConfigManager.Save(envPath, new EnvConfigState
        {
            IsNewFirmaPackage = opts.IsNewFirmaPackage,
            TursoDatabaseUrl = opts.TursoUrl.Trim(),
            TursoAuthToken = opts.TursoToken.Trim(),
            WhatsAppGatewayUrl = opts.WhatsAppGatewayUrl.Trim()
        });
    }

    public static bool ShouldSkipPayloadEntry(string relativeEntryPath, bool cleanInstall)
    {
        string norm = relativeEntryPath.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        if (!cleanInstall && string.Equals(norm, ".env.local", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!cleanInstall && norm.StartsWith("data" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    public static void CleanDatabaseAndWhatsAppAuth(string installDir)
    {
        string dataDir = Path.Combine(installDir, "data");
        if (!Directory.Exists(dataDir)) return;

        foreach (string name in new[] { "restaurant.sqlite", "restaurant.sqlite-wal", "restaurant.sqlite-shm", "restaurant.db" })
        {
            string p = Path.Combine(dataDir, name);
            if (File.Exists(p)) File.Delete(p);
        }

        string waDir = Path.Combine(dataDir, "whatsapp_auth");
        if (Directory.Exists(waDir))
            Directory.Delete(waDir, recursive: true);
    }

    public static async Task<(bool Ok, string Message)> RunProcessWithOutputAsync(
        string fileName,
        string arguments,
        string workingDirectory,
        Action<string> onOutput)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = new Process { StartInfo = psi };
            proc.OutputDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                    onOutput(e.Data);
            };
            proc.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                    onOutput(e.Data);
            };

            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            await proc.WaitForExitAsync();

            return proc.ExitCode == 0
                ? (true, "Başarılı")
                : (false, $"Çıkış kodu: {proc.ExitCode}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
