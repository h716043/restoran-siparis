using System;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using RestoranPOS.Shared;

namespace RestoranPOS.Manager;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private RuntimeController? _runtime;
    private TrayIconHost? _tray;
    private StatusWidgetWindow? _widget;
    private ControlPanelWindow? _panel;
    private DispatcherTimer? _pollTimer;
    private CancellationTokenSource? _ipcCts;
    private volatile bool _isOnline;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var args = e.Args ?? Array.Empty<string>();
        bool isTrayMode = args.Any(a => string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase) ||
                                        string.Equals(a, "--background", StringComparison.OrdinalIgnoreCase));
        bool noOpenBrowser = args.Any(a => string.Equals(a, "--no-open", StringComparison.OrdinalIgnoreCase));
        bool openPanel = args.Any(a => string.Equals(a, "--panel", StringComparison.OrdinalIgnoreCase));

        _singleInstanceMutex = new Mutex(true, InstallConstants.MutexName, out bool createdNew);
        if (!createdNew)
        {
            await NotifyRunningInstanceAsync(openPanel ? "SHOW_PANEL" : "SHOW_WIDGET");
            Shutdown();
            return;
        }

        string? appRoot = EnvConfigManager.ResolveAppRoot();
        if (string.IsNullOrEmpty(appRoot))
        {
            System.Windows.MessageBox.Show(
                "RestoranPOS uygulama dosyaları (package.json / whatsapp-bridge.mjs) bulunamadı.\nLütfen RestoranPOS_Kurulum_Setup.exe kurulum sihirbazını çalıştırın.",
                "RestoranPOS Başlatıcı",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            Shutdown();
            return;
        }

        _runtime = new RuntimeController(appRoot);
        _tray = new TrayIconHost();
        _widget = new StatusWidgetWindow(() => _isOnline);

        _tray.ToggleWidgetRequested += ToggleWidget;
        _tray.OpenControlPanelRequested += ShowControlPanel;
        _tray.StartRequested += async () => await HandleStartAsync();
        _tray.RestartRequested += async () => await HandleRestartAsync();
        _tray.StopRequested += async () => await HandleStopAsync();
        _tray.ExitRequested += async () => await HandleExitAsync();

        _widget.OpenControlPanelRequested += ShowControlPanel;
        _widget.ToggleServerRequested += async () =>
        {
            if (_isOnline)
                await HandleStopAsync();
            else
                await HandleStartAsync();
        };
        _widget.HiddenToTray += () =>
            _tray?.ShowBalloon("RestoranPOS Küçültüldü", "Durum göstergesi saat yanındaki simgeye küçültüldü.");

        StartIpcServer();

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _pollTimer.Tick += async (_, _) => await RefreshLiveStatusAsync();
        _pollTimer.Start();

        _widget.Show();
        if (openPanel)
            ShowControlPanel();

        await RefreshLiveStatusAsync();

        bool alreadyRunning = await WindowsSystemHelper.IsPortOpenAsync(InstallConstants.WebServerPort);
        if (!alreadyRunning)
        {
            var (ok, errMsg) = await _runtime.StartAllAsync();
            if (!ok)
            {
                System.Windows.MessageBox.Show(errMsg, "RestoranPOS Başlatma Hatası", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            else if (!noOpenBrowser && !isTrayMode)
            {
                var ready = await _runtime.WaitUntilReadyAndPreWarmAsync();
                if (ready.Ok)
                    WindowsSystemHelper.OpenUrl($"http://localhost:{InstallConstants.WebServerPort}/admin");
            }
        }
        else if (!noOpenBrowser && !isTrayMode && !openPanel)
        {
            WindowsSystemHelper.OpenUrl($"http://localhost:{InstallConstants.WebServerPort}/admin");
        }

        await RefreshLiveStatusAsync();
    }

    private void ToggleWidget()
    {
        if (_widget == null) return;
        if (_widget.IsVisible)
        {
            _widget.Hide();
        }
        else
        {
            _widget.Show();
            _widget.WindowState = WindowState.Normal;
            _widget.Activate();
        }
    }

    private void ShowControlPanel()
    {
        if (_runtime == null) return;
        if (_panel == null)
        {
            _panel = new ControlPanelWindow(_runtime, () => _ = RefreshLiveStatusAsync());
        }
        _panel.Show();
        _panel.WindowState = WindowState.Normal;
        _panel.Activate();
        _ = RefreshLiveStatusAsync();
    }

    private async Task RefreshLiveStatusAsync()
    {
        bool webOpen = await WindowsSystemHelper.IsPortOpenAsync(InstallConstants.WebServerPort);
        bool waOpen = await WindowsSystemHelper.IsPortOpenAsync(InstallConstants.WhatsAppPort);
        _isOnline = webOpen;

        _tray?.UpdateStatus(webOpen, waOpen);
        _widget?.UpdateStatus(webOpen, waOpen);
        _panel?.UpdateLiveStatus(webOpen, waOpen);
    }

    private async Task HandleStartAsync()
    {
        if (_runtime == null) return;
        _tray?.UpdateStatus(_isOnline, false, transitioning: true);
        await _runtime.StartAllAsync();
        await RefreshLiveStatusAsync();
    }

    private async Task HandleRestartAsync()
    {
        if (_runtime == null) return;
        _tray?.UpdateStatus(_isOnline, false, transitioning: true);
        await _runtime.RestartAllAsync();
        await RefreshLiveStatusAsync();
    }

    private async Task HandleStopAsync()
    {
        if (_runtime == null) return;
        _tray?.UpdateStatus(_isOnline, false, transitioning: true);
        await _runtime.StopAllAsync();
        await RefreshLiveStatusAsync();
    }

    private async Task HandleExitAsync()
    {
        if (_isOnline && _runtime != null)
        {
            var answer = System.Windows.MessageBox.Show(
                "Arka planda çalışan Restoran Sunucusu (Port 5439 & WhatsApp 3001) da kapatılsın mı?\n\n• Evet: Sunucuyu da tamamen durdurup çıkar.\n• Hayır: Sunucu arka planda açık kalır, sadece tepsi göstergesi kapanır.",
                "RestoranPOS Çıkış",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (answer == MessageBoxResult.Cancel)
                return;

            if (answer == MessageBoxResult.Yes)
                await _runtime.StopAllAsync();
        }

        _pollTimer?.Stop();
        _ipcCts?.Cancel();
        _tray?.Dispose();
        _runtime?.Dispose();
        _singleInstanceMutex?.Dispose();
        Shutdown();
    }

    private void StartIpcServer()
    {
        _ipcCts = new CancellationTokenSource();
        var token = _ipcCts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        InstallConstants.PipeName,
                        PipeDirection.In,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(token);
                    byte[] buf = new byte[64];
                    int read = await server.ReadAsync(buf, token);
                    string cmd = Encoding.UTF8.GetString(buf, 0, read).Trim();

                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (string.Equals(cmd, "SHOW_PANEL", StringComparison.OrdinalIgnoreCase))
                        {
                            ShowControlPanel();
                        }
                        else if (_widget != null)
                        {
                            _widget.Show();
                            _widget.WindowState = WindowState.Normal;
                            _widget.Activate();
                        }
                    });
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(250, token).ConfigureAwait(false);
                }
            }
        }, token);
    }

    private static async Task NotifyRunningInstanceAsync(string command)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", InstallConstants.PipeName, PipeDirection.Out);
            await client.ConnectAsync(1500);
            byte[] bytes = Encoding.UTF8.GetBytes(command);
            await client.WriteAsync(bytes);
            await client.FlushAsync();
        }
        catch
        {
            // Eski örnek yanıt vermezse sessizce geç
        }
    }
}
