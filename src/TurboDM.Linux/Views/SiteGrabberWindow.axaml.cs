using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TurboDM.Core.Services;

namespace TurboDM.Linux.Views;

public sealed record PresetOption(GrabberFilterPreset Preset, string Label);
public sealed record DepthOption(int Depth, string Label);

public partial class SiteGrabberWindow : Window
{
    private readonly DownloadManager _manager;
    private readonly SiteGrabberService _grabber = new();
    private CancellationTokenSource? _cts;
    private List<GrabbedLinkItem> _items = [];
    private List<string>? _preloadedUrls;

    public SiteGrabberWindow()
    {
        InitializeComponent();
        _manager = null!;
    }

    public SiteGrabberWindow(DownloadManager manager, string? initialUrl = null, List<string>? preloadedLinks = null)
    {
        InitializeComponent();
        _manager = manager;

        FilterCombo.ItemsSource = new List<PresetOption>
        {
            new(GrabberFilterPreset.All, "Tümü"),
            new(GrabberFilterPreset.Video, "Videolar"),
            new(GrabberFilterPreset.Audio, "Müzik / Ses"),
            new(GrabberFilterPreset.Images, "Resimler"),
            new(GrabberFilterPreset.Archives, "Arşivler (ZIP/RAR)"),
            new(GrabberFilterPreset.Documents, "Belgeler (PDF/DOC)"),
            new(GrabberFilterPreset.Programs, "Programlar"),
            new(GrabberFilterPreset.CustomExtensions, "Özel Uzantılar")
        };
        FilterCombo.SelectedIndex = 0;

        DepthCombo.ItemsSource = new List<DepthOption>
        {
            new(0, "0 (Sayfa)"),
            new(1, "1 (Alt Sayfa)"),
            new(2, "2 (Derin)")
        };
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

    private void FilterCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (FilterCombo.SelectedItem is PresetOption opt)
        {
            CustomExtBox.IsVisible = opt.Preset == GrabberFilterPreset.CustomExtensions;
            if (_preloadedUrls is not null)
                ApplyPreloadedFilter();
        }
    }

    private void ApplyPreloadedFilter()
    {
        if (_preloadedUrls is null) return;
        var preset = (FilterCombo.SelectedItem as PresetOption)?.Preset ?? GrabberFilterPreset.All;
        _items = SiteGrabberService.FilterLinks(_preloadedUrls, preset, CustomExtBox.Text);
        LinksList.ItemsSource = null;
        LinksList.ItemsSource = _items;
    }

    private async void ScanBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_cts is not null)
        {
            _cts.Cancel();
            return;
        }

        var url = UrlBox.Text?.Trim() ?? string.Empty;
        if (!Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            await MessageDialog.ShowInfoAsync(this, "Geçerli bir HTTP/HTTPS adresi girin.");
            return;
        }

        _preloadedUrls = null;
        _cts = new CancellationTokenSource();
        ScanBtn.Content = "Durdur";
        var preset = (FilterCombo.SelectedItem as PresetOption)?.Preset ?? GrabberFilterPreset.All;
        int depth = (DepthCombo.SelectedItem as DepthOption)?.Depth ?? 0;

        try
        {
            var progress = new Progress<string>(msg => Dispatcher.UIThread.Post(() => StatusText.Text = msg));
            _items = await _grabber.GrabAsync(
                url, _manager.Settings, preset, CustomExtBox.Text, depth,
                SameDomainCheck.IsChecked == true, ProbeSizesCheck.IsChecked == true, progress, _cts.Token);

            LinksList.ItemsSource = _items;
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

    private void SelectAll_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var i in _items) i.IsSelected = true;
        LinksList.ItemsSource = null;
        LinksList.ItemsSource = _items;
    }

    private void SelectNone_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var i in _items) i.IsSelected = false;
        LinksList.ItemsSource = null;
        LinksList.ItemsSource = _items;
    }

    private async void DownloadSelected_Click(object? sender, RoutedEventArgs e)
    {
        var selected = _items.Where(i => i.IsSelected).ToList();
        if (selected.Count == 0)
        {
            await MessageDialog.ShowInfoAsync(this, "İndirilecek en az bir bağlantı seçin.");
            return;
        }

        foreach (var link in selected)
        {
            _manager.AddDownload(link.Url, fileName: link.FileName, referer: UrlBox.Text?.Trim(), startImmediately: false);
        }

        _manager.StartQueue("main");
        Close(true);
    }

    private void Close_Click(object? sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        Close();
    }
}
