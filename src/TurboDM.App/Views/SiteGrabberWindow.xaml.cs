using System.Windows;
using System.Windows.Controls;
using TurboDM.Core.Services;

namespace TurboDM.App.Views;

public partial class SiteGrabberWindow : Window
{
    private readonly DownloadManager _manager;
    private readonly SiteGrabberService _grabber = new();
    private CancellationTokenSource? _cts;
    private List<GrabbedLinkItem> _items = [];
    private List<string>? _preloadedUrls;

    public SiteGrabberWindow(DownloadManager manager, string? initialUrl = null, List<string>? preloadedLinks = null)
    {
        InitializeComponent();
        _manager = manager;

        FilterCombo.ItemsSource = new[]
        {
            new KeyValuePair<GrabberFilterPreset, string>(GrabberFilterPreset.All, "Tümü"),
            new KeyValuePair<GrabberFilterPreset, string>(GrabberFilterPreset.Video, "Videolar"),
            new KeyValuePair<GrabberFilterPreset, string>(GrabberFilterPreset.Audio, "Müzik / Ses"),
            new KeyValuePair<GrabberFilterPreset, string>(GrabberFilterPreset.Images, "Resimler"),
            new KeyValuePair<GrabberFilterPreset, string>(GrabberFilterPreset.Archives, "Arşivler (ZIP/RAR)"),
            new KeyValuePair<GrabberFilterPreset, string>(GrabberFilterPreset.Documents, "Belgeler (PDF/DOC)"),
            new KeyValuePair<GrabberFilterPreset, string>(GrabberFilterPreset.Programs, "Programlar (EXE/APK)"),
            new KeyValuePair<GrabberFilterPreset, string>(GrabberFilterPreset.CustomExtensions, "Özel Uzantılar")
        };
        FilterCombo.DisplayMemberPath = "Value";
        FilterCombo.SelectedValuePath = "Key";
        FilterCombo.SelectedIndex = 0;

        DepthCombo.ItemsSource = new[]
        {
            new KeyValuePair<int, string>(0, "0 (Sayfa)"),
            new KeyValuePair<int, string>(1, "1 (Alt Sayfa)"),
            new KeyValuePair<int, string>(2, "2 (Derin)")
        };
        DepthCombo.DisplayMemberPath = "Value";
        DepthCombo.SelectedValuePath = "Key";
        DepthCombo.SelectedIndex = 0;

        if (!string.IsNullOrWhiteSpace(initialUrl))
            UrlBox.Text = initialUrl;

        if (preloadedLinks is { Count: > 0 })
        {
            _preloadedUrls = preloadedLinks;
            ApplyPreloadedFilter();
            StatusText.Text = $"{_items.Count} bağlantı tarayıcıdan alındı.";
        }
    }

    private void FilterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FilterCombo.SelectedValue is GrabberFilterPreset preset)
        {
            CustomExtBox.Visibility = preset == GrabberFilterPreset.CustomExtensions
                ? Visibility.Visible
                : Visibility.Collapsed;

            if (_preloadedUrls is not null)
                ApplyPreloadedFilter();
        }
    }

    private void ApplyPreloadedFilter()
    {
        if (_preloadedUrls is null) return;
        var preset = FilterCombo.SelectedValue is GrabberFilterPreset p ? p : GrabberFilterPreset.All;
        _items = SiteGrabberService.FilterLinks(_preloadedUrls, preset, CustomExtBox.Text);
        LinksGrid.ItemsSource = null;
        LinksGrid.ItemsSource = _items;
    }

    private async void ScanBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is not null)
        {
            _cts.Cancel();
            return;
        }

        var url = UrlBox.Text.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            System.Windows.MessageBox.Show("Geçerli bir web sayfası URL'si girin.", "TurboDM", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _preloadedUrls = null;
        _cts = new CancellationTokenSource();
        ScanBtn.Content = "Durdur";
        var preset = FilterCombo.SelectedValue is GrabberFilterPreset p ? p : GrabberFilterPreset.All;
        int depth = DepthCombo.SelectedValue is int d ? d : 0;

        try
        {
            var progress = new Progress<string>(msg => StatusText.Text = msg);
            _items = await _grabber.GrabAsync(
                url,
                _manager.Settings,
                preset,
                CustomExtBox.Text,
                depth,
                SameDomainCheck.IsChecked == true,
                ProbeSizesCheck.IsChecked == true,
                progress,
                _cts.Token);

            LinksGrid.ItemsSource = _items;
            StatusText.Text = $"Tarama tamamlandı: {_items.Count} bağlantı bulundu.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Tarama iptal edildi.";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Hata: {ex.Message}";
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            ScanBtn.Content = "Sayfayı Tara";
        }
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _items) item.IsSelected = true;
        LinksGrid.Items.Refresh();
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _items) item.IsSelected = false;
        LinksGrid.Items.Refresh();
    }

    private void DownloadSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = _items.Where(i => i.IsSelected).ToList();
        if (selected.Count == 0)
        {
            System.Windows.MessageBox.Show("İndirilecek en az bir bağlantı seçin.", "TurboDM", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        foreach (var link in selected)
        {
            _manager.AddDownload(
                link.Url,
                fileName: link.FileName,
                referer: UrlBox.Text.Trim(),
                startImmediately: false);
        }

        _manager.StartQueue("main");
        DialogResult = true;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        Close();
    }
}
