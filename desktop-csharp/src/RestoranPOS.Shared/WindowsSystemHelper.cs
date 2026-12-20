using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace RestoranPOS.Shared;

/// <summary>Windows Node.js tespiti, ağ/port kontrolü, kısayol, uyku modu ve başlangıç yardımcı araçları.</summary>
public static class WindowsSystemHelper
{
    public static string? FindNodeExecutable()
    {
        var candidates = new List<string>();

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = dir.Trim().Trim('"');
            if (!string.IsNullOrEmpty(trimmed))
                candidates.Add(Path.Combine(trimmed, "node.exe"));
        }

        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "nodejs", "node.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "nodejs", "node.exe"));

        return candidates.FirstOrDefault(File.Exists);
    }

    public static string? FindNpmCmd(string? nodeExePath)
    {
        if (!string.IsNullOrWhiteSpace(nodeExePath))
        {
            var nodeDir = Path.GetDirectoryName(nodeExePath);
            if (!string.IsNullOrEmpty(nodeDir))
            {
                var siblingNpm = Path.Combine(nodeDir, "npm.cmd");
                if (File.Exists(siblingNpm))
                    return siblingNpm;
            }
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim().Trim('"'), "npm.cmd");
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    public static async Task<string?> GetNodeVersionAsync(string nodeExe)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = nodeExe,
                Arguments = "-v",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (proc == null) return null;
            var output = await proc.StandardOutput.ReadToEndAsync();
            await proc.WaitForExitAsync();
            return string.IsNullOrWhiteSpace(output) ? null : output.Trim();
        }
        catch
        {
            return null;
        }
    }

    public static async Task<bool> IsPortOpenAsync(int port, int timeoutMs = 250)
    {
        try
        {
            using var client = new TcpClient();
            using var cts = new System.Threading.CancellationTokenSource(timeoutMs);
            await client.ConnectAsync(IPAddress.Loopback, port, cts.Token);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    public static string GetLocalLanIp()
    {
        try
        {
            var ips = new List<(int Priority, string Ip)>();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up)
                    continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;

                var desc = $"{ni.Name} {ni.Description}".ToLowerInvariant();
                bool isVirtual = desc.Contains("virtual") || desc.Contains("vmware") ||
                                 desc.Contains("hyper-v") || desc.Contains("vethernet") || desc.Contains("wsl");

                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;
                    var ip = ua.Address.ToString();
                    if (ip.StartsWith("169.254.", StringComparison.Ordinal))
                        continue;

                    int priority = isVirtual ? 50 : 0;
                    if (ni.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet)
                        priority -= 10;
                    if (ip.StartsWith("192.168.", StringComparison.Ordinal))
                        priority -= 5;
                    else if (ip.StartsWith("10.", StringComparison.Ordinal))
                        priority -= 3;

                    ips.Add((priority, ip));
                }
            }

            return ips.OrderBy(x => x.Priority).Select(x => x.Ip).FirstOrDefault() ?? "127.0.0.1";
        }
        catch
        {
            return "127.0.0.1";
        }
    }

    public static void CreateShortcut(
        string shortcutPath,
        string targetExe,
        string arguments,
        string workingDir,
        string? iconPath,
        string description)
    {
        try
        {
            var dir = Path.GetDirectoryName(shortcutPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic shortcut = shell.CreateShortcut(shortcutPath);
            shortcut.TargetPath = targetExe;
            shortcut.Arguments = arguments;
            shortcut.WorkingDirectory = workingDir;
            shortcut.Description = description;
            shortcut.IconLocation = !string.IsNullOrWhiteSpace(iconPath) && File.Exists(iconPath)
                ? iconPath
                : targetExe;
            shortcut.Save();
        }
        catch
        {
            // Kısayol oluşturma hatası yok sayılır
        }
    }

    public static void SetWindowsAutoStart(bool enabled, string exePath, string arguments = "--tray --no-open")
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key != null)
            {
                if (enabled)
                    key.SetValue(InstallConstants.RegistryRunValueName, $"\"{exePath}\" {arguments}".Trim());
                else
                    key.DeleteValue(InstallConstants.RegistryRunValueName, throwOnMissingValue: false);
            }

            // Eski Startup kısayolu varsa çakışmayı önlemek için temizle
            var startupDir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            var legacyLink = Path.Combine(startupDir, "Restoran-POS-Baslat.lnk");
            if (File.Exists(legacyLink))
                File.Delete(legacyLink);
        }
        catch
        {
            // Kayıt defteri erişim hatası yok sayılır
        }
    }

    public static bool IsWindowsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: false);
            var val = key?.GetValue(InstallConstants.RegistryRunValueName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static async Task<bool> DisableSleepTimeoutsAsync()
    {
        try
        {
            string[][] cmds =
            {
                new[] { "/change", "standby-timeout-ac", "0" },
                new[] { "/change", "standby-timeout-dc", "0" },
                new[] { "/change", "hibernate-timeout-ac", "0" },
                new[] { "/change", "monitor-timeout-ac", "60" }
            };

            bool allOk = true;
            foreach (var args in cmds)
            {
                using var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = "powercfg.exe",
                    Arguments = string.Join(" ", args),
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                if (proc != null)
                {
                    await proc.WaitForExitAsync();
                    if (proc.ExitCode != 0) allOk = false;
                }
            }
            return allOk;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<bool> TryOpenFirewallPortAsync(int port, string ruleName)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "netsh.exe",
                Arguments = $"advfirewall firewall show rule name=\"{ruleName}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (proc != null)
            {
                await proc.WaitForExitAsync();
                if (proc.ExitCode == 0)
                    return true;
            }

            using var addProc = Process.Start(new ProcessStartInfo
            {
                FileName = "netsh.exe",
                Arguments = $"advfirewall firewall add rule name=\"{ruleName}\" dir=in action=allow protocol=TCP localport={port}",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (addProc == null) return false;
            await addProc.WaitForExitAsync();
            return addProc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch
        {
            // Tarayıcı açılamazsa yok say
        }
    }

    public static void OpenFileWithNotepad(string filePath)
    {
        try
        {
            if (!File.Exists(filePath)) return;
            Process.Start(new ProcessStartInfo
            {
                FileName = "notepad.exe",
                Arguments = $"\"{filePath}\"",
                UseShellExecute = true
            });
        }
        catch
        {
            // Yok say
        }
    }
}
