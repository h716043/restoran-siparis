using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using RestoranPOS.Shared;

namespace RestoranPOS.Manager;

public partial class StatusWidgetWindow : Window
{
    private readonly Func<bool> _isOnlineProvider;
    private static readonly SolidColorBrush HoverBg = (SolidColorBrush)new BrushConverter().ConvertFromString("#B8FFFFFF")!;
    private static readonly SolidColorBrush RestBg = (SolidColorBrush)new BrushConverter().ConvertFromString("#72FFFFFF")!;
    private static readonly SolidColorBrush GreenFill = (SolidColorBrush)new BrushConverter().ConvertFromString("#10B981")!;
    private static readonly SolidColorBrush GreenText = (SolidColorBrush)new BrushConverter().ConvertFromString("#064E3B")!;
    private static readonly SolidColorBrush RedFill = (SolidColorBrush)new BrushConverter().ConvertFromString("#EF4444")!;
    private static readonly SolidColorBrush RedText = (SolidColorBrush)new BrushConverter().ConvertFromString("#7F1D1D")!;
    private static readonly SolidColorBrush AmberText = (SolidColorBrush)new BrushConverter().ConvertFromString("#B45309")!;
    private static readonly SolidColorBrush BtnStopBg = (SolidColorBrush)new BrushConverter().ConvertFromString("#BFDC2626")!;
    private static readonly SolidColorBrush BtnStartBg = (SolidColorBrush)new BrushConverter().ConvertFromString("#BF059669")!;

    public event Action? OpenControlPanelRequested;
    public event Action? ToggleServerRequested;
    public event Action? HiddenToTray;

    public StatusWidgetWindow(Func<bool> isOnlineProvider)
    {
        _isOnlineProvider = isOnlineProvider;
        InitializeComponent();
        MainBorder.Background = RestBg;
        PositionTopRight();
    }

    public void PositionTopRight()
    {
        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - Width - 14;
        Top = workArea.Top + 12;
    }

    public void UpdateStatus(bool webOpen, bool waOpen, bool transitioning = false)
    {
        if (transitioning)
        {
            LblTitle.Text = webOpen ? "SUNUCU DURDURULUYOR..." : "SUNUCU BAŞLATILIYOR...";
            LblTitle.Foreground = AmberText;
            return;
        }

        if (webOpen)
        {
            StatusDot.Fill = GreenFill;
            DotGlow.Color = System.Windows.Media.Color.FromRgb(16, 185, 129);
            LblTitle.Foreground = GreenText;
            string waText = waOpen ? "WA: Açık" : "Bulut WA";
            LblTitle.Text = $"SUNUCU AÇIK ({InstallConstants.WebServerPort} • {waText})";
            BtnToggle.Content = "Durdur";
            BtnToggle.Background = BtnStopBg;
        }
        else
        {
            StatusDot.Fill = RedFill;
            DotGlow.Color = System.Windows.Media.Color.FromRgb(239, 68, 68);
            LblTitle.Foreground = RedText;
            LblTitle.Text = $"SUNUCU KAPALI (Port {InstallConstants.WebServerPort})";
            BtnToggle.Content = "Başlat";
            BtnToggle.Background = BtnStartBg;
        }
    }

    private void Window_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e) =>
        MainBorder.Background = HoverBg;

    private void Window_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e) =>
        MainBorder.Background = RestBg;

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void BtnHide_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        HiddenToTray?.Invoke();
    }

    private void BtnAdmin_Click(object sender, RoutedEventArgs e) =>
        WindowsSystemHelper.OpenUrl($"http://localhost:{InstallConstants.WebServerPort}/admin");

    private void BtnKitchen_Click(object sender, RoutedEventArgs e) =>
        WindowsSystemHelper.OpenUrl($"http://localhost:{InstallConstants.WebServerPort}/kitchen");

    private void BtnPanel_Click(object sender, RoutedEventArgs e) =>
        OpenControlPanelRequested?.Invoke();

    private void BtnToggle_Click(object sender, RoutedEventArgs e)
    {
        UpdateStatus(_isOnlineProvider(), false, transitioning: true);
        ToggleServerRequested?.Invoke();
    }
}
