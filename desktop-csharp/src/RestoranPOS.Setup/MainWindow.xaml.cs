using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using RestoranPOS.Shared;

namespace RestoranPOS.Setup;

public partial class MainWindow : Window
{
    private string _installedManagerExe = string.Empty;
    private readonly bool _updateMode;
    private readonly string? _updateTargetDir;

    public MainWindow()
    {
        InitializeComponent();

        var args = Environment.GetCommandLineArgs();
        _updateMode = args.Any(a => string.Equals(a, "/guncelle", StringComparison.OrdinalIgnoreCase));
        int hedefIdx = Array.FindIndex(args, a => string.Equals(a, "/hedef", StringComparison.OrdinalIgnoreCase));
        if (hedefIdx >= 0 && hedefIdx + 1 < args.Length)
            _updateTargetDir = args[hedefIdx + 1];

        if (_updateMode)
            Loaded += async (_, _) => await RunUpdateModeAsync();
    }

    private async Task RunUpdateModeAsync()
    {
        if (!string.IsNullOrWhiteSpace(_updateTargetDir))
            TxtInstallDir.Text = _updateTargetDir;
        ChkCleanInstall.IsChecked = false;
        ChkDesktopShortcut.IsChecked = false;
        ChkStartMenuShortcut.IsChecked = false;
        ChkAutoStartWindows.IsChecked = false;
        Title = "RestoranPOS Güncelleniyor...";
        await Task.Delay(1200);
        await RunInstallAsync();
    }

    private void BtnBrowseDir_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "RestoranPOS Kurulum Klasörünü Seçin",
            SelectedPath = TxtInstallDir.Text,
            ShowNewFolderButton = true
        };

        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
        {
            TxtInstallDir.Text = dlg.SelectedPath;
        }
    }

    private async void BtnInstall_Click(object sender, RoutedEventArgs e) => await RunInstallAsync();

    private void Log(string msg)
    {
        Dispatcher.BeginInvoke(() =>
        {
            TxtInstallLog.AppendText($"{Environment.NewLine}[{DateTime.Now:HH:mm:ss}] {msg}");
            TxtInstallLog.ScrollToEnd();
        });
    }

    private void SetProgress(int value, string statusText)
    {
        Dispatcher.BeginInvoke(() =>
        {
            ProgInstall.Value = value;
            TxtStatus.Text = statusText;
        });
    }

    private async Task RunInstallAsync()
    {
        string targetDir = TxtInstallDir.Text.Trim();
        if (string.IsNullOrWhiteSpace(targetDir))
        {
            System.Windows.MessageBox.Show("Lütfen geçerli bir kurulum klasörü seçin.", "Uyarı", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var opts = new SetupOptions(
            InstallDir: targetDir,
            CreateDesktopShortcut: ChkDesktopShortcut.IsChecked == true,
            CreateStartMenuShortcut: ChkStartMenuShortcut.IsChecked == true,
            AutoStartWindows: ChkAutoStartWindows.IsChecked == true,
            OptimizePcAndFirewall: ChkOptimizePc.IsChecked == true,
            CleanInstall: ChkCleanInstall.IsChecked == true,
            IsNewFirmaPackage: ChkNewFirmaIsolation.IsChecked == true,
            TursoUrl: TxtTursoUrl.Text.Trim(),
            TursoToken: TxtTursoToken.Text.Trim(),
            WhatsAppGatewayUrl: TxtWaGatewayUrl.Text.Trim());

        if (opts.CleanInstall && SetupInstallerEngine.HasExistingData(targetDir))
        {
            var confirm = System.Windows.MessageBox.Show(
                "Temiz Firma Kurulumu seçili.\n\nBu klasördeki mevcut veritabanı (sipariş/menü/ayarlar) ve WhatsApp QR oturumu sıfırlanacak.\n(Sıfırlamadan önce data\\Backups içine otomatik yedek alınır.)\n\nProgramı yalnızca GÜNCELLEMEK istiyorsanız 'Hayır' deyip kutunun işaretini kaldırın.\n\nDevam edilsin mi?",
                "Mevcut Veriler Sıfırlanacak",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes)
                return;
        }

        try
        {
            BtnInstall.IsEnabled = false;
            TxtInstallLog.Clear();
            Log($"Kurulum başlatılıyor -> {targetDir}");

            // 1) Çalışan mevcut RestoranPOS ve Port 5439/3001 süreçlerini kapat
            SetProgress(10, "⏳ Çalışan eski süreçler durduruluyor...");
            await Task.Run(async () =>
            {
                foreach (var p in Process.GetProcessesByName("RestoranPOS"))
                {
                    try { p.Kill(); p.WaitForExit(2000); } catch { }
                }

                var controller = new RuntimeController(targetDir);
                await controller.StopAllAsync();
                Directory.CreateDirectory(targetDir);
            });
            Log("Eski süreçler ve açık portlar temizlendi.");

            // 2) Temiz kurulum seçildiyse yedekle ve sıfırla
            SetProgress(25, "💾 Veritabanı & ayar yedeklemesi kontrol ediliyor...");
            if (opts.CleanInstall)
            {
                string? backupZip = await Task.Run(() => SetupInstallerEngine.BackupExistingInstallData(targetDir, DateTime.Now));
                if (!string.IsNullOrEmpty(backupZip))
                    Log($"Otomatik yedek alındı: {backupZip}");

                await Task.Run(() => SetupInstallerEngine.CleanDatabaseAndWhatsAppAuth(targetDir));
                Log("Temiz firma başlangıcı için eski veritabanı ve WhatsApp oturumu temizlendi.");
            }

            // 3) Gömülü tam uygulama paketini çıkart
            SetProgress(42, "📦 Gömülü RestoranPOS uygulama dosyaları çıkartılıyor...");
            int extractedCount = await Task.Run(() => ExtractEmbeddedPayload(targetDir, opts.CleanInstall));
            Directory.CreateDirectory(Path.Combine(targetDir, "data"));
            Log($"{extractedCount} uygulama dosyası çıkartıldı.");

            // 4) .env.local yapılandırmasını yaz
            SetProgress(58, "⚙️ .env.local izolasyon ve bulut ayarları yazılıyor...");
            await Task.Run(() => SetupInstallerEngine.ApplyEnvConfiguration(opts));
            Log(".env.local yapılandırması uygulandı.");

            // 5) Node.js kontrolü & gerekirse otomatik kurulum
            SetProgress(68, "🟢 Node.js sürümü kontrol ediliyor...");
            string? nodeExe = WindowsSystemHelper.FindNodeExecutable();
            if (string.IsNullOrEmpty(nodeExe))
            {
                Log("Node.js bulunamadı; winget ile Node.js LTS kurulumu deneniyor...");
                var wingetRes = await SetupInstallerEngine.RunProcessWithOutputAsync(
                    "winget.exe",
                    "install OpenJS.NodeJS.LTS --accept-package-agreements --accept-source-agreements --silent",
                    targetDir,
                    line => Log($"[winget] {line}"));

                nodeExe = WindowsSystemHelper.FindNodeExecutable();
                if (!wingetRes.Ok || string.IsNullOrEmpty(nodeExe))
                {
                    Log("⚠️ Otomatik Node.js kurulumu tamamlanamadı. Lütfen https://nodejs.org/ adresinden Node.js LTS kurun.");
                    WindowsSystemHelper.OpenUrl("https://nodejs.org/");
                    System.Windows.MessageBox.Show(
                        "Bu bilgisayarda Node.js kurulu değil ve otomatik kurulamadı.\nAçılan sayfadan Node.js v22 LTS kurup 'npm install' adımının tamamlanması için Kurulumu tekrar çalıştırabilirsiniz.",
                        "Node.js Gerekli",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }

            if (!string.IsNullOrEmpty(nodeExe))
            {
                string? nodeVer = await WindowsSystemHelper.GetNodeVersionAsync(nodeExe);
                Log($"Node.js bulundu ({nodeVer ?? "aktif"}): {nodeExe}");

                // 6) node_modules eksikse npm install çalıştır
                string nextBin = Path.Combine(targetDir, "node_modules", "next", "dist", "bin", "next");
                if (!File.Exists(nextBin))
                {
                    SetProgress(76, "📥 Sistem paketleri (npm install) yükleniyor...");
                    string? npmCmd = WindowsSystemHelper.FindNpmCmd(nodeExe);
                    if (!string.IsNullOrEmpty(npmCmd))
                    {
                        var npmRes = await SetupInstallerEngine.RunProcessWithOutputAsync(
                            "cmd.exe",
                            $"/c \"\"{npmCmd}\" install --no-audit --no-fund\"",
                            targetDir,
                            line => Log($"[npm] {line}"));
                        Log(npmRes.Ok ? "✅ npm paketleri başarıyla kuruldu." : $"⚠️ npm uyarısı: {npmRes.Message}");
                    }
                }
                else
                {
                    Log("Mevcut node_modules korundu (hızlı kurulum).");
                }
            }

            // 7) Kısayollar, Windows Autostart ve Uyku Modu / Güvenlik Duvarı
            SetProgress(92, "🖥️ Masaüstü kısayolları ve Windows başlangıç ayarlanıyor...");
            _installedManagerExe = Path.Combine(targetDir, InstallConstants.ManagerExeName);
            string iconPath = Path.Combine(targetDir, "desktop-csharp", "Assets", "app.ico");
            if (!File.Exists(iconPath))
                iconPath = Path.Combine(targetDir, "app.ico");

            await Task.Run(async () =>
            {
                if (File.Exists(_installedManagerExe))
                {
                    if (opts.CreateDesktopShortcut)
                    {
                        string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                        WindowsSystemHelper.CreateShortcut(
                            Path.Combine(desktopDir, InstallConstants.DesktopShortcutName),
                            _installedManagerExe,
                            string.Empty,
                            targetDir,
                            iconPath,
                            "RestoranPOS Sunucu, Mutfak POS ve WhatsApp Başlatıcı");

                        WindowsSystemHelper.CreateShortcut(
                            Path.Combine(desktopDir, "RestoranPOS Kontrol Merkezi.lnk"),
                            _installedManagerExe,
                            "--panel --no-open",
                            targetDir,
                            iconPath,
                            "RestoranPOS C# Bakım, Log ve Servis Kontrol Paneli");
                    }

                    if (opts.CreateStartMenuShortcut)
                    {
                        string startMenu = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                        WindowsSystemHelper.CreateShortcut(
                            Path.Combine(startMenu, InstallConstants.StartMenuShortcutName),
                            _installedManagerExe,
                            "--panel",
                            targetDir,
                            iconPath,
                            "RestoranPOS Yönetim ve Kontrol Merkezi");
                    }

                    WindowsSystemHelper.SetWindowsAutoStart(opts.AutoStartWindows, _installedManagerExe, "--tray --no-open");
                }

                if (opts.OptimizePcAndFirewall)
                {
                    await WindowsSystemHelper.DisableSleepTimeoutsAsync();
                    await WindowsSystemHelper.TryOpenFirewallPortAsync(InstallConstants.WebServerPort, InstallConstants.FirewallRuleName);
                }
            });

            Log("Kısayollar ve Windows sistem ayarları tamamlandı.");
            SetProgress(100, "✅ Kurulum başarıyla tamamlandı!");
            BtnLaunchAfter.Visibility = Visibility.Visible;

            if (_updateMode)
            {
                LaunchInstalledApp();
                return;
            }

            var askLaunch = System.Windows.MessageBox.Show(
                $"RestoranPOS C# kurulumu başarıyla tamamlandı!\n\n📁 Kurulum Klasörü: {targetDir}\n🚀 Yönetici & Tepsi Uygulaması: {InstallConstants.ManagerExeName}\n🖥️ Masaüstü Kısayolları: {(opts.CreateDesktopShortcut ? "Oluşturuldu" : "Hayır")}\n\nSistemi şimdi başlatıp Kontrol Merkezi / Yönetim panelini açmak ister misiniz?",
                "Kurulum Tamamlandı | RestoranPOS",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);

            if (askLaunch == MessageBoxResult.Yes)
                LaunchInstalledApp();
        }
        catch (Exception ex)
        {
            SetProgress(0, $"❌ Kurulum hatası: {ex.Message}");
            Log($"HATA: {ex}");
            System.Windows.MessageBox.Show($"Kurulum sırasında hata oluştu:\n{ex.Message}", "Kurulum Hatası", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            BtnInstall.IsEnabled = true;
        }
    }

    private int ExtractEmbeddedPayload(string targetDir, bool cleanInstall)
    {
        var asm = Assembly.GetExecutingAssembly();
        string? resName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("app_payload.zip", StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrEmpty(resName))
        {
            using var stream = asm.GetManifestResourceStream(resName);
            if (stream != null)
            {
                using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
                return ArchiveExtractor.ExtractWithRetry(
                    archive,
                    targetDir,
                    shouldSkipEntry: rel => SetupInstallerEngine.ShouldSkipPayloadEntry(rel, cleanInstall));
            }
        }

        string adjacentPayload = Path.Combine(AppContext.BaseDirectory, "app_payload.zip");
        if (File.Exists(adjacentPayload))
        {
            using var archive = ZipFile.OpenRead(adjacentPayload);
            return ArchiveExtractor.ExtractWithRetry(
                archive,
                targetDir,
                shouldSkipEntry: rel => SetupInstallerEngine.ShouldSkipPayloadEntry(rel, cleanInstall));
        }

        throw new FileNotFoundException("Gömülü uygulama paketi (app_payload.zip) bulunamadı.");
    }

    private void BtnLaunchAfter_Click(object sender, RoutedEventArgs e) => LaunchInstalledApp();

    private void LaunchInstalledApp()
    {
        if (File.Exists(_installedManagerExe))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _installedManagerExe,
                Arguments = "--panel",
                WorkingDirectory = Path.GetDirectoryName(_installedManagerExe) ?? string.Empty,
                UseShellExecute = true
            });
            Close();
        }
    }
}
