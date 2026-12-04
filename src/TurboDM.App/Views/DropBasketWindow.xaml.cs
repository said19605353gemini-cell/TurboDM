using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TurboDM.Core.Services;

namespace TurboDM.App.Views;

public partial class DropBasketWindow : Window
{
    private readonly DownloadManager _manager;
    private readonly DispatcherTimer _timer;

    public event Action<string>? UrlDropped;
    public event Action? OpenMainRequested;
    public event Action? BasketHidden;

    public DropBasketWindow(DownloadManager manager)
    {
        InitializeComponent();
        _manager = manager;

        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - Width - 24;
        Top = workArea.Bottom - Height - 24;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _timer.Tick += (_, _) => UpdateStats();
        Loaded += (_, _) => _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    private void UpdateStats()
    {
        var (active, speed) = _manager.GetLiveStats();
        BasketCountText.Text = $"{active} aktif";
        BasketSpeedText.Text = active > 0 ? CategoryClassifier.FormatSpeed(speed) : "Link Bırak";
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void Window_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        OpenMainRequested?.Invoke();
    }

    private void Window_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.UnicodeText) ||
            e.Data.GetDataPresent(System.Windows.DataFormats.Text))
        {
            e.Effects = System.Windows.DragDropEffects.Copy;
            BasketBorder.BorderBrush = System.Windows.Media.Brushes.LimeGreen;
        }
        else
        {
            e.Effects = System.Windows.DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void Window_Drop(object sender, System.Windows.DragEventArgs e)
    {
        BasketBorder.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248));
        var raw = (e.Data.GetData(System.Windows.DataFormats.UnicodeText) ?? e.Data.GetData(System.Windows.DataFormats.Text)) as string;
        if (!string.IsNullOrWhiteSpace(raw))
        {
            var urls = BatchUrlExpander.ParseUrlList(raw);
            if (urls.Count > 0)
            {
                UrlDropped?.Invoke(urls[0]);
            }
            else if (Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var u) &&
                     (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
            {
                UrlDropped?.Invoke(u.ToString());
            }
        }
    }

    private void OpenMain_Click(object sender, RoutedEventArgs e) => OpenMainRequested?.Invoke();

    private void HideBasket_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        BasketHidden?.Invoke();
    }
}
