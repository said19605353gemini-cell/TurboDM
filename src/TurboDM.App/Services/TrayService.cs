using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TurboDM.App.Services;

public sealed class TrayService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _icon;
    private readonly ToolStripMenuItem _clipboardMenuItem;
    private readonly ToolStripMenuItem _basketMenuItem;

    public event Action? OpenMainRequested;
    public event Action? AddUrlRequested;
    public event Action? PauseAllRequested;
    public event Action? ToggleClipboardRequested;
    public event Action? ToggleBasketRequested;
    public event Action? ExitRequested;

    public TrayService()
    {
        _icon = CreateAppIcon();

        var menu = new ContextMenuStrip();
        menu.Items.Add("TurboDM Penceresini Aç", null, (_, _) => OpenMainRequested?.Invoke());
        menu.Items.Add("Yeni İndirme Ekle...", null, (_, _) => AddUrlRequested?.Invoke());
        menu.Items.Add("Tüm İndirmeleri Durdur", null, (_, _) => PauseAllRequested?.Invoke());
        menu.Items.Add(new ToolStripSeparator());

        _clipboardMenuItem = new ToolStripMenuItem("Pano İzleme Aktif") { Checked = true, CheckOnClick = false };
        _clipboardMenuItem.Click += (_, _) => ToggleClipboardRequested?.Invoke();
        menu.Items.Add(_clipboardMenuItem);

        _basketMenuItem = new ToolStripMenuItem("Kayan Bırakma Kutusunu Göster") { Checked = false, CheckOnClick = false };
        _basketMenuItem.Click += (_, _) => ToggleBasketRequested?.Invoke();
        menu.Items.Add(_basketMenuItem);

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Çıkış", null, (_, _) => ExitRequested?.Invoke());

        _notifyIcon = new NotifyIcon
        {
            Icon = _icon,
            Text = "TurboDM - İndirme Yöneticisi",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.DoubleClick += (_, _) => OpenMainRequested?.Invoke();
    }

    public Icon AppIcon => _icon;

    public void UpdateState(bool clipboardEnabled, bool basketVisible, int activeCount, string speedText)
    {
        _clipboardMenuItem.Checked = clipboardEnabled;
        _basketMenuItem.Checked = basketVisible;

        var tip = activeCount > 0
            ? $"TurboDM | {activeCount} aktif • {speedText}"
            : "TurboDM - Hazır";
        _notifyIcon.Text = tip.Length > 63 ? tip[..63] : tip;
    }

    public void ShowNotification(string title, string message, ToolTipIcon icon = ToolTipIcon.Info)
    {
        _notifyIcon.ShowBalloonTip(3500, title, message, icon);
    }

    public static Icon CreateAppIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var bgBrush = new LinearGradientBrush(
            new Point(0, 0), new Point(32, 32),
            Color.FromArgb(14, 165, 233),
            Color.FromArgb(29, 78, 216));
        g.FillEllipse(bgBrush, 1, 1, 30, 30);

        using var pen = new Pen(Color.White, 3.2f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        // Downward lightning/arrow icon
        g.DrawLine(pen, 16, 7, 16, 22);
        g.DrawLines(pen, new[] { new PointF(10, 16), new PointF(16, 23), new PointF(22, 16) });
        g.DrawLine(pen, 9, 25, 23, 25);

        IntPtr hIcon = bmp.GetHicon();
        return Icon.FromHandle(hIcon);
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _icon.Dispose();
    }
}
