using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using RestoranPOS.Shared;

namespace RestoranPOS.Manager;

/// <summary>Sağ alt sistem tepsisi (saat yanı) canlı durum ikonu ve hızlı erişim menüsü.</summary>
public sealed class TrayIconHost : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _statusItem;
    private readonly Icon _greenIcon;
    private readonly Icon _redIcon;
    private readonly Icon _amberIcon;

    public event Action? ToggleWidgetRequested;
    public event Action? OpenControlPanelRequested;
    public event Action? StartRequested;
    public event Action? RestartRequested;
    public event Action? StopRequested;
    public event Action? ExitRequested;

    public TrayIconHost()
    {
        _greenIcon = CreateBadgeIcon(Color.FromArgb(16, 185, 129), Color.FromArgb(5, 150, 105));
        _redIcon = CreateBadgeIcon(Color.FromArgb(239, 68, 68), Color.FromArgb(185, 28, 28));
        _amberIcon = CreateBadgeIcon(Color.FromArgb(245, 158, 11), Color.FromArgb(180, 83, 9));

        var menu = new ContextMenuStrip();
        _statusItem = new ToolStripMenuItem("Durum: Kontrol Ediliyor...") { Enabled = false };
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());

        menu.Items.Add("Masaüstü Durum Kutucuğunu Göster / Gizle", null, (_, _) => ToggleWidgetRequested?.Invoke());
        menu.Items.Add("Kontrol Merkezini Aç (Yönetim, Log & Bakım)", null, (_, _) => OpenControlPanelRequested?.Invoke());
        menu.Items.Add(new ToolStripSeparator());

        menu.Items.Add("Yönetici (Admin) Panelini Aç (/admin)", null, (_, _) =>
            WindowsSystemHelper.OpenUrl($"http://localhost:{InstallConstants.WebServerPort}/admin"));
        menu.Items.Add("Mutfak & Kasa POS Ekranını Aç (/kitchen)", null, (_, _) =>
            WindowsSystemHelper.OpenUrl($"http://localhost:{InstallConstants.WebServerPort}/kitchen"));
        menu.Items.Add("WhatsApp QR Durum Ekranını Aç (:3001)", null, (_, _) =>
            WindowsSystemHelper.OpenUrl($"http://localhost:{InstallConstants.WhatsAppPort}"));
        menu.Items.Add(new ToolStripSeparator());

        menu.Items.Add("Sunucuyu Başlat (Gizli Arka Plan)", null, (_, _) => StartRequested?.Invoke());
        menu.Items.Add("Sunucuyu Yeniden Başlat", null, (_, _) => RestartRequested?.Invoke());
        menu.Items.Add("Sunucuyu Durdur", null, (_, _) => StopRequested?.Invoke());
        menu.Items.Add(new ToolStripSeparator());

        menu.Items.Add("Yönetim Aracından Çık", null, (_, _) => ExitRequested?.Invoke());

        _notifyIcon = new NotifyIcon
        {
            Icon = _amberIcon,
            Text = "RestoranPOS: Başlatılıyor...",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                ToggleWidgetRequested?.Invoke();
        };
        _notifyIcon.DoubleClick += (_, _) => OpenControlPanelRequested?.Invoke();
    }

    public void UpdateStatus(bool webOpen, bool waOpen, bool transitioning = false)
    {
        if (transitioning)
        {
            _notifyIcon.Icon = _amberIcon;
            _notifyIcon.Text = "RestoranPOS: İşlem Yapılıyor...";
            _statusItem.Text = "Durum: İşlem Yapılıyor...";
            return;
        }

        if (webOpen)
        {
            _notifyIcon.Icon = _greenIcon;
            string waState = waOpen ? "WA: Açık" : "Bulut WA";
            _notifyIcon.Text = $"RestoranPOS AÇIK (5439 • {waState})";
            _statusItem.Text = $"Sunucu AÇIK (Port 5439 • {waState})";
        }
        else
        {
            _notifyIcon.Icon = _redIcon;
            _notifyIcon.Text = "RestoranPOS: KAPALI (Port 5439)";
            _statusItem.Text = "Sunucu KAPALI";
        }
    }

    public void ShowBalloon(string title, string message)
    {
        try
        {
            _notifyIcon.ShowBalloonTip(2200, title, message, ToolTipIcon.Info);
        }
        catch
        {
            // Yok say
        }
    }

    private static Icon CreateBadgeIcon(Color fill, Color border)
    {
        using var bmp = new Bitmap(16, 16);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);
        using var brush = new SolidBrush(fill);
        using var pen = new Pen(border, 1.5f);
        g.FillEllipse(brush, 1, 1, 13, 13);
        g.DrawEllipse(pen, 1, 1, 13, 13);
        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(hIcon);
            return (Icon)tmp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _greenIcon.Dispose();
        _redIcon.Dispose();
        _amberIcon.Dispose();
    }
}
