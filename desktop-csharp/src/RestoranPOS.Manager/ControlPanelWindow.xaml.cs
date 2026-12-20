using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using RestoranPOS.Shared;

namespace RestoranPOS.Manager;

public partial class ControlPanelWindow : Window
{
    public sealed record ScreenLinkItem(string Label, string LocalUrl, string LanUrl);

    private readonly RuntimeController _runtime;
    private readonly Action _refreshStatusNow;

    public ControlPanelWindow(RuntimeController runtime, Action refreshStatusNow)
    {
        _runtime = runtime;
        _refreshStatusNow = refreshStatusNow;
        InitializeComponent();

        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        Title = $"RestoranPOS v{ver?.Major}.{ver?.Minor}.{ver?.Build} | C# Kontrol Merkezi";
        TxtFooterAppRoot.Text = $"Klasör: {_runtime.AppRoot}";

        PopulateScreenLinks();
        LoadEnvIntoForm();
        RefreshAutoStartButton();
        LoadRecentLogs();

        _runtime.LogLineReceived += OnRuntimeLogLine;
        Closing += (_, e) =>
        {
            // Pencere kapatıldığında sistem tepsisinde yaşamaya devam et
            e.Cancel = true;
            Hide();
        };
    }

    public void UpdateLiveStatus(bool webOpen, bool waOpen, bool transitioning = false)
    {
        if (transitioning)
        {
            TxtBadgePos.Text = "POS: İşlem Yapılıyor...";
            return;
        }

        TxtBadgePos.Text = webOpen
            ? $"🟢 Port {InstallConstants.WebServerPort}: AÇIK"
            : $"🔴 Port {InstallConstants.WebServerPort}: KAPALI";
        TxtBadgeWa.Text = waOpen
            ? $"🟢 WhatsApp QR ({InstallConstants.WhatsAppPort}): AÇIK"
            : $"🟡 WhatsApp ({InstallConstants.WhatsAppPort}): Kapalı/Bulut";

        BtnStart.IsEnabled = !webOpen;
        BtnStop.IsEnabled = webOpen || waOpen;
        TxtRunMode.Text = _runtime.UseProductionBuildIfAvailable
            ? "Mod: Hızlı Production (.next)"
            : "Mod: Geliştirici (next dev)";
    }

    private void PopulateScreenLinks()
    {
        string lanIp = WindowsSystemHelper.GetLocalLanIp();
        TxtBadgeLan.Text = $"Wi-Fi IP: {lanIp}";

        var items = new List<ScreenLinkItem>
        {
            MakeLink("⚙️ Yönetici (Admin) Paneli", "/admin", lanIp),
            MakeLink("👨‍🍳 Mutfak KDS & Kasa POS", "/kitchen", lanIp),
            MakeLink("📱 Garson Cep Terminali", "/waiter", lanIp),
            MakeLink("🛵 Kurye Cep Ekranı", "/courier", lanIp),
            MakeLink("📺 Sıra Çağrı TV Ekranı", "/tv", lanIp),
            MakeLink("🛒 Müşteri Sipariş Vitrini", "/", lanIp),
            new("💬 WhatsApp QR Bağlantısı",
                $"http://localhost:{InstallConstants.WhatsAppPort}",
                $"http://{lanIp}:{InstallConstants.WhatsAppPort}")
        };
        ScreensList.ItemsSource = items;
    }

    private static ScreenLinkItem MakeLink(string label, string route, string lanIp) =>
        new(label,
            $"http://localhost:{InstallConstants.WebServerPort}{route}",
            $"http://{lanIp}:{InstallConstants.WebServerPort}{route}");

    private void LoadEnvIntoForm()
    {
        var env = EnvConfigManager.Load(_runtime.EnvLocalPath);
        ChkIsNewFirma.IsChecked = env.IsNewFirmaPackage;
        TxtTursoUrl.Text = env.TursoDatabaseUrl;
        TxtTursoToken.Text = env.TursoAuthToken;
        TxtWaGateway.Text = env.WhatsAppGatewayUrl;
    }

    private void RefreshAutoStartButton()
    {
        bool enabled = WindowsSystemHelper.IsWindowsAutoStartEnabled();
        BtnAutoStart.Content = enabled
            ? "🚀 Windows Açılışta Başlat: AÇIK"
            : "🚀 Windows Açılışta Başlat: KAPALI";
    }

    private void LoadRecentLogs()
    {
        try
        {
            if (!File.Exists(_runtime.LogFilePath)) return;
            var lines = File.ReadLines(_runtime.LogFilePath).TakeLast(150);
            TxtLog.Text = string.Join(Environment.NewLine, lines);
            TxtLog.ScrollToEnd();
        }
        catch
        {
            // Log kilitliyse yok say
        }
    }

    private void OnRuntimeLogLine(string line)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (TxtLog.Text.Length > 45000)
                TxtLog.Text = TxtLog.Text[^20000..];
            TxtLog.AppendText((TxtLog.Text.Length > 0 ? Environment.NewLine : string.Empty) + line);
            TxtLog.ScrollToEnd();
        });
    }

    private async void BtnStart_Click(object sender, RoutedEventArgs e)
    {
        TxtFooterStatus.Text = "⏳ Sunucu ve WhatsApp servisi başlatılıyor...";
        var (_, msg) = await _runtime.StartAllAsync(forceDevMode: ChkForceDev.IsChecked == true);
        TxtFooterStatus.Text = msg;
        _refreshStatusNow();
    }

    private async void BtnRestart_Click(object sender, RoutedEventArgs e)
    {
        TxtFooterStatus.Text = "🔄 Servisler yeniden başlatılıyor...";
        var (_, msg) = await _runtime.RestartAllAsync(forceDevMode: ChkForceDev.IsChecked == true);
        TxtFooterStatus.Text = msg;
        _refreshStatusNow();
    }

    private async void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        TxtFooterStatus.Text = "⏹️ Servisler durduruluyor...";
        await _runtime.StopAllAsync();
        TxtFooterStatus.Text = "Tüm servisler (Port 5439 & 3001) durduruldu.";
        _refreshStatusNow();
    }

    private void BtnOpenRoute_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string url })
            WindowsSystemHelper.OpenUrl(url);
    }

    private void BtnCopyUrl_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string url })
        {
            System.Windows.Clipboard.SetText(url);
            TxtFooterStatus.Text = $"📋 Kopyalandı: {url}";
        }
    }

    private void BtnSaveEnv_Click(object sender, RoutedEventArgs e)
    {
        var updated = new EnvConfigState
        {
            IsNewFirmaPackage = ChkIsNewFirma.IsChecked == true,
            TursoDatabaseUrl = TxtTursoUrl.Text.Trim(),
            TursoAuthToken = TxtTursoToken.Text.Trim(),
            WhatsAppGatewayUrl = TxtWaGateway.Text.Trim()
        };
        EnvConfigManager.Save(_runtime.EnvLocalPath, updated);
        TxtFooterStatus.Text = "✅ .env.local kaydedildi! Değişikliğin etkili olması için 'Yeniden Başlat' butonuna basın.";
    }

    private async void BtnResetWa_Click(object sender, RoutedEventArgs e)
    {
        var res = System.Windows.MessageBox.Show(
            "Kayıtlı WhatsApp oturumu (data\\whatsapp_auth) silinecek.\nYeni telefon numarası okutmak için devam edilsin mi?",
            "WhatsApp QR Sıfırlama",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (res != MessageBoxResult.Yes) return;

        var (_, msg) = await _runtime.ResetWhatsAppSessionAsync();
        TxtFooterStatus.Text = msg;
        var restart = System.Windows.MessageBox.Show(msg + "\n\nYeni QR kod almak için servisler şimdi başlatılsın mı?",
            "WhatsApp Sıfırlandı", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (restart == MessageBoxResult.Yes)
        {
            await _runtime.StartAllAsync(forceDevMode: ChkForceDev.IsChecked == true);
            WindowsSystemHelper.OpenUrl($"http://localhost:{InstallConstants.WhatsAppPort}");
        }
        _refreshStatusNow();
    }

    private async void BtnResetDb_Click(object sender, RoutedEventArgs e)
    {
        var res = System.Windows.MessageBox.Show(
            "DİKKAT: Yerel restoran veritabanı (siparişler, menü ve ayarlar) sıfırlanacak.\nİşlem öncesi data\\Backups içine otomatik yedek alınır.\n\nDevam edilsin mi?",
            "Yeni Restoran Temiz Başlangıç",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (res != MessageBoxResult.Yes) return;

        var (_, msg) = await _runtime.ResetDatabaseWithBackupAsync(DateTime.Now);
        TxtFooterStatus.Text = "Veritabanı yedeklenip sıfırlandı.";
        System.Windows.MessageBox.Show(msg, "Veritabanı Sıfırlandı", MessageBoxButton.OK, MessageBoxImage.Information);
        await _runtime.StartAllAsync(forceDevMode: ChkForceDev.IsChecked == true);
        _refreshStatusNow();
    }

    private void BtnToggleAutoStart_Click(object sender, RoutedEventArgs e)
    {
        bool nextState = !WindowsSystemHelper.IsWindowsAutoStartEnabled();
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exePath))
            exePath = Path.Combine(_runtime.AppRoot, InstallConstants.ManagerExeName);

        WindowsSystemHelper.SetWindowsAutoStart(nextState, exePath, "--tray --no-open");
        RefreshAutoStartButton();
        TxtFooterStatus.Text = nextState
            ? "✅ Windows açılışında gizli arka plan başlatma aktif edildi."
            : "Windows otomatik başlatma kapatıldı.";
    }

    private async void BtnOptimizePc_Click(object sender, RoutedEventArgs e)
    {
        TxtFooterStatus.Text = "⚙️ Uyku modu ve güvenlik duvarı yapılandırılıyor...";
        bool sleepOk = await WindowsSystemHelper.DisableSleepTimeoutsAsync();
        bool fwOk = await WindowsSystemHelper.TryOpenFirewallPortAsync(InstallConstants.WebServerPort, InstallConstants.FirewallRuleName);

        TxtFooterStatus.Text = $"Uyku Modu Kapatma: {(sleepOk ? "OK" : "Kısmi")} • Port {InstallConstants.WebServerPort} Güvenlik Duvarı: {(fwOk ? "İzin Verildi" : "Yönetici Yetkisi Gerekebilir")}";
    }

    private void BtnOpenDoc_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string fileName })
        {
            string docPath = Path.Combine(_runtime.AppRoot, fileName);
            if (File.Exists(docPath))
                WindowsSystemHelper.OpenUrl(docPath);
            else
                System.Windows.MessageBox.Show($"Rehber dosyası bulunamadı:\n{docPath}", "Bilgi", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = _runtime.AppRoot, UseShellExecute = true });
        }
        catch { }
    }

    private void BtnOpenLogNotepad_Click(object sender, RoutedEventArgs e) =>
        WindowsSystemHelper.OpenFileWithNotepad(_runtime.LogFilePath);

    private void BtnClearLogView_Click(object sender, RoutedEventArgs e) =>
        TxtLog.Clear();
}
