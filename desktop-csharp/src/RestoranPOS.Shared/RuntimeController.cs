using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace RestoranPOS.Shared;

/// <summary>
/// Port 5439 (Next.js POS/Web) ve Port 3001 (WhatsApp QR Köprüsü) süreçlerini gizli arka planda yönetir,
/// log rotasyonu uygular, rotaları ısıtır ve bakım/sıfırlama işlemlerini gerçekleştirir.
/// </summary>
public sealed class RuntimeController : IDisposable
{
    private const long MaxLogSizeBytes = 5 * 1024 * 1024;
    private readonly object _gate = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private Process? _nextProcess;
    private Process? _waProcess;
    private StreamWriter? _logWriter;
    private CancellationTokenSource? _keepAliveCts;

    public string AppRoot { get; }
    public string LogFilePath => Path.Combine(AppRoot, "data", "sistem.log");
    public string EnvLocalPath => Path.Combine(AppRoot, ".env.local");

    public event Action<string>? LogLineReceived;

    public RuntimeController(string appRoot)
    {
        AppRoot = appRoot;
    }

    public bool UseProductionBuildIfAvailable =>
        File.Exists(Path.Combine(AppRoot, ".next", "BUILD_ID")) &&
        File.Exists(Path.Combine(AppRoot, "node_modules", "next", "dist", "bin", "next"));

    public async Task<(bool Ok, string Message)> StartAllAsync(bool forceDevMode = false)
    {
        var nodeExe = WindowsSystemHelper.FindNodeExecutable();
        if (string.IsNullOrEmpty(nodeExe))
        {
            return (false, "Bu bilgisayarda Node.js (node.exe) bulunamadı. Lütfen Node.js v22 LTS kurun.");
        }

        string nextBin = Path.Combine(AppRoot, "node_modules", "next", "dist", "bin", "next");
        if (!File.Exists(nextBin))
        {
            return (false, $"Gerekli Node paketleri (node_modules) bulunamadı: {AppRoot}");
        }

        Directory.CreateDirectory(Path.Combine(AppRoot, "data"));
        PrepareLogWriter();

        var envVars = EnvConfigManager.ToEnvironmentMap(EnvLocalPath);

        bool waOpen = await WindowsSystemHelper.IsPortOpenAsync(InstallConstants.WhatsAppPort);
        if (!waOpen && (_waProcess == null || _waProcess.HasExited))
        {
            var waScript = Path.Combine(AppRoot, "whatsapp-bridge.mjs");
            if (File.Exists(waScript))
            {
                _waProcess = StartHiddenNodeProcess(nodeExe, $"\"{waScript}\"", envVars, "[WA]");
                AppendLogLine("WhatsApp QR Köprüsü (Port 3001) arka planda başlatıldı.");
            }
        }

        bool webOpen = await WindowsSystemHelper.IsPortOpenAsync(InstallConstants.WebServerPort);
        if (!webOpen && (_nextProcess == null || _nextProcess.HasExited))
        {
            bool useStart = !forceDevMode && UseProductionBuildIfAvailable;
            string modeArg = useStart ? "start" : "dev";
            string args = $"\"{nextBin}\" {modeArg} -p {InstallConstants.WebServerPort}";

            var webEnv = new Dictionary<string, string>(envVars, StringComparer.Ordinal)
            {
                ["PORT"] = InstallConstants.WebServerPort.ToString()
            };

            _nextProcess = StartHiddenNodeProcess(nodeExe, args, webEnv, "[POS]");
            AppendLogLine($"Restoran POS Sunucusu ({modeArg}, Port {InstallConstants.WebServerPort}) başlatıldı.");
        }

        StartCloudKeepAliveLoop(envVars);
        _ = WaitUntilReadyAndPreWarmAsync();

        return (true, "Sunucu ve WhatsApp servisi başlatıldı.");
    }

    public async Task StopAllAsync()
    {
        StopCloudKeepAliveLoop();

        KillManagedProcess(ref _nextProcess);
        KillManagedProcess(ref _waProcess);

        // Eski oturumlardan veya dışarıdan açılmış 5439/3001 süreçlerini de temizle
        foreach (int port in new[] { InstallConstants.WebServerPort, InstallConstants.WhatsAppPort })
        {
            foreach (int pid in FindListeningPidsByPort(port))
            {
                TryKillPidTree(pid);
            }
        }

        AppendLogLine("Port 5439 ve Port 3001 servisleri durduruldu.");
        CloseLogWriter();
        await Task.Delay(350);
    }

    public async Task<(bool Ok, string Message)> RestartAllAsync(bool forceDevMode = false)
    {
        await StopAllAsync();
        await Task.Delay(400);
        return await StartAllAsync(forceDevMode);
    }

    public async Task<(bool Ok, string Message)> WaitUntilReadyAndPreWarmAsync(int timeoutSeconds = 45)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var res = await _http.GetAsync($"http://127.0.0.1:{InstallConstants.WebServerPort}/api/settings");
                if ((int)res.StatusCode < 500)
                {
                    AppendLogLine("Sunucu hazır! Tüm 6 ekran belleğe ön-ısıtılıyor...");
                    _ = PreWarmAllRoutesAsync();
                    return (true, "Sunucu hazır.");
                }
            }
            catch
            {
                // Hazır olana kadar bekle
            }
            await Task.Delay(800);
        }
        return (false, "Sunucu zaman aşımına uğradı.");
    }

    public async Task PreWarmAllRoutesAsync()
    {
        string[] routes =
        {
            "/api/menu",
            "/api/orders?publicTv=1",
            "/api/table-calls",
            "/api/caller-id",
            "/admin",
            "/kitchen",
            "/waiter",
            "/courier",
            "/tv",
            "/"
        };

        foreach (var route in routes)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{InstallConstants.WebServerPort}{route}");
                using var res = await _http.SendAsync(req);
                await Task.Delay(120);
            }
            catch
            {
                // Ön ısıtma hatası kritik değildir
            }
        }
    }

    public async Task<(bool Ok, string Message)> ResetWhatsAppSessionAsync()
    {
        await StopAllAsync();
        var authDir = Path.Combine(AppRoot, "data", "whatsapp_auth");
        if (Directory.Exists(authDir))
        {
            Directory.Delete(authDir, recursive: true);
            return (true, "Kayıtlı WhatsApp QR oturumu silindi. Sistemi yeniden başlattığınızda yeni numara için taze QR kod üretilir.");
        }
        return (true, "Zaten kayıtlı bir WhatsApp oturumu bulunmuyordu; temiz durumda.");
    }

    public async Task<(bool Ok, string Message)> ResetDatabaseWithBackupAsync(DateTime now)
    {
        await StopAllAsync();
        string dataDir = Path.Combine(AppRoot, "data");
        Directory.CreateDirectory(dataDir);

        string[] dbFiles =
        {
            Path.Combine(dataDir, "restaurant.sqlite"),
            Path.Combine(dataDir, "restaurant.sqlite-wal"),
            Path.Combine(dataDir, "restaurant.sqlite-shm"),
            Path.Combine(dataDir, "restaurant.db")
        };

        var existing = dbFiles.Where(File.Exists).ToList();
        string? backupZip = null;
        if (existing.Count > 0)
        {
            string backupDir = Path.Combine(dataDir, "Backups");
            Directory.CreateDirectory(backupDir);
            backupZip = Path.Combine(backupDir, $"Veritabani_Yedek_{now:yyyy-MM-dd_HHmmss}.zip");
            using var zip = ZipFile.Open(backupZip, ZipArchiveMode.Create);
            foreach (var f in existing)
            {
                zip.CreateEntryFromFile(f, Path.GetFileName(f));
            }

            foreach (var f in existing)
            {
                File.Delete(f);
            }
        }

        string msg = backupZip != null
            ? $"Veritabanı sıfırlandı! Eski veriler yedeklendi:\n{backupZip}"
            : "Yerel veritabanı zaten temiz durumdaydı.";
        return (true, msg);
    }

    public static IReadOnlyList<int> FindListeningPidsByPort(int port)
    {
        var pids = new HashSet<int>();
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "netstat.exe",
                Arguments = "-ano -p TCP",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (proc == null) return Array.Empty<int>();
            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3000);

            var pattern = new Regex($@"^\s*TCP\s+\S+:{port}\s+\S+\s+LISTENING\s+(\d+)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            foreach (Match m in pattern.Matches(output))
            {
                if (int.TryParse(m.Groups[1].Value, out int pid) && pid > 4)
                    pids.Add(pid);
            }
        }
        catch
        {
            // Yok say
        }
        return pids.ToList();
    }

    private Process StartHiddenNodeProcess(
        string nodeExe,
        string arguments,
        IReadOnlyDictionary<string, string> envVars,
        string logPrefix)
    {
        var psi = new ProcessStartInfo
        {
            FileName = nodeExe,
            Arguments = arguments,
            WorkingDirectory = AppRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var kvp in envVars)
        {
            psi.EnvironmentVariables[kvp.Key] = kvp.Value;
        }

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) =>
        {
            if (!string.IsNullOrEmpty(e.Data))
                AppendLogLine($"{logPrefix} {e.Data}");
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrEmpty(e.Data))
                AppendLogLine($"{logPrefix}[ERR] {e.Data}");
        };

        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        return proc;
    }

    private void StartCloudKeepAliveLoop(IReadOnlyDictionary<string, string> envVars)
    {
        StopCloudKeepAliveLoop();

        bool isNewFirma = envVars.TryGetValue(EnvConfigManager.KeyIsNewFirma, out var rawFlag) &&
                          string.Equals(rawFlag, "true", StringComparison.OrdinalIgnoreCase);

        string pingBaseUrl = string.Empty;
        if (envVars.TryGetValue(EnvConfigManager.KeyWaGatewayUrl, out var waUrl) &&
            waUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            var idx = waUrl.IndexOf("/send-message", StringComparison.OrdinalIgnoreCase);
            pingBaseUrl = (idx > 0 ? waUrl[..idx] : waUrl).TrimEnd('/') + "/status";
        }
        else if (!isNewFirma)
        {
            // Yalnızca yeni firma paketi olmayan ana sistemde varsayılan bulut durum kontrolü
            pingBaseUrl = "https://restoran-siparis-v55a.onrender.com/status";
        }

        if (string.IsNullOrWhiteSpace(pingBaseUrl))
            return;

        _keepAliveCts = new CancellationTokenSource();
        var token = _keepAliveCts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var res = await _http.GetAsync(pingBaseUrl, token);
                }
                catch
                {
                    // Ağ hatası bir sonraki döngüde tekrar denenir
                }
                try
                {
                    await Task.Delay(TimeSpan.FromMinutes(8), token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, token);
    }

    private void StopCloudKeepAliveLoop()
    {
        try
        {
            _keepAliveCts?.Cancel();
            _keepAliveCts?.Dispose();
        }
        catch
        {
            // Yok say
        }
        _keepAliveCts = null;
    }

    private void PrepareLogWriter()
    {
        lock (_gate)
        {
            CloseLogWriterLocked();
            try
            {
                if (File.Exists(LogFilePath) && new FileInfo(LogFilePath).Length > MaxLogSizeBytes)
                {
                    string oldLog = LogFilePath + ".old";
                    File.Move(LogFilePath, oldLog, overwrite: true);
                }
                var fs = new FileStream(LogFilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                _logWriter = new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = true };
            }
            catch
            {
                _logWriter = null;
            }
        }
    }

    private void AppendLogLine(string text)
    {
        var formatted = $"[{DateTime.Now:HH:mm:ss}] {text}";
        lock (_gate)
        {
            try
            {
                _logWriter?.WriteLine(formatted);
            }
            catch
            {
                // Yok say
            }
        }
        LogLineReceived?.Invoke(formatted);
    }

    private void CloseLogWriter()
    {
        lock (_gate)
        {
            CloseLogWriterLocked();
        }
    }

    private void CloseLogWriterLocked()
    {
        try
        {
            _logWriter?.Dispose();
        }
        catch
        {
            // Yok say
        }
        _logWriter = null;
    }

    private static void KillManagedProcess(ref Process? proc)
    {
        if (proc == null) return;
        try
        {
            if (!proc.HasExited)
                proc.Kill(entireProcessTree: true);
            proc.WaitForExit(1500);
        }
        catch
        {
            // Yok say
        }
        try
        {
            proc.Dispose();
        }
        catch
        {
            // Yok say
        }
        proc = null;
    }

    private static void TryKillPidTree(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            p.Kill(entireProcessTree: true);
            p.WaitForExit(1500);
        }
        catch
        {
            // Zaten kapanmış olabilir
        }
    }

    public void Dispose()
    {
        StopCloudKeepAliveLoop();
        CloseLogWriter();
        _http.Dispose();
    }
}
