using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using TurboDM.Core.Models;
using TurboDM.Core.Services;

namespace TurboDM.Linux.Views;

public partial class FilePropertiesWindow : Window
{
    private readonly DownloadManager _manager;
    private readonly DownloadItem _item;

    public FilePropertiesWindow()
    {
        InitializeComponent();
        _manager = null!;
        _item = null!;
    }

    public FilePropertiesWindow(DownloadManager manager, DownloadItem item)
    {
        InitializeComponent();
        _manager = manager;
        _item = item;

        FileNameText.Text = item.FileName;
        StatusText.Text = LocalizationService.StatusName(item.Status);
        SizeText.Text = $"{CategoryClassifier.FormatBytes(item.DownloadedBytes)} / {CategoryClassifier.FormatBytes(item.TotalBytes)}";
        PathText.Text = item.DestinationPath;
        RefererText.Text = string.IsNullOrWhiteSpace(item.Referer) ? "--" : item.Referer;
        UrlBox.Text = item.EffectiveUrl;

        Md5Box.Text = item.Md5 ?? "Henüz hesaplanmadı";
        Sha256Box.Text = item.Sha256 ?? "Henüz hesaplanmadı";
        CalcHashBtn.IsEnabled = item.Status == DownloadStatus.Completed && File.Exists(item.DestinationPath);
    }

    private async void RefreshUrl_Click(object? sender, RoutedEventArgs e)
    {
        if (_manager.RefreshUrl(_item.Id, UrlBox.Text ?? string.Empty))
            await MessageDialog.ShowInfoAsync(this, "İndirme adresi güncellendi!");
        else
            await MessageDialog.ShowInfoAsync(this, "Geçerli bir URL girin.");
    }

    private async void CalcHash_Click(object? sender, RoutedEventArgs e)
    {
        if (!File.Exists(_item.DestinationPath)) return;
        CalcHashBtn.IsEnabled = false;
        CalcHashBtn.Content = "Hesaplanıyor...";

        try
        {
            var (md5, sha256) = await SegmentedDownloadEngine.ComputeChecksumsAsync(_item.DestinationPath, CancellationToken.None);
            _item.Md5 = md5;
            _item.Sha256 = sha256;
            _manager.SaveDownloads();

            Md5Box.Text = md5;
            Sha256Box.Text = sha256;
            CheckExpectedHash();
        }
        catch (Exception ex)
        {
            await MessageDialog.ShowInfoAsync(this, $"Hash hesaplama hatası: {ex.Message}");
        }
        finally
        {
            CalcHashBtn.Content = "Hash Hesapla";
            CalcHashBtn.IsEnabled = true;
        }
    }

    private void ExpectedHashBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (!IsLoaded || _item is null) return;
        CheckExpectedHash();
    }

    private void CheckExpectedHash()
    {
        var expected = ExpectedHashBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(expected))
        {
            HashMatchLabel.Text = string.Empty;
            return;
        }

        bool match = string.Equals(expected, _item.Md5, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(expected, _item.Sha256, StringComparison.OrdinalIgnoreCase);

        HashMatchLabel.Text = match ? "EŞLEŞTİ" : "UYUŞMUYOR";
        HashMatchLabel.Foreground = match ? Brushes.LimeGreen : Brushes.OrangeRed;
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
