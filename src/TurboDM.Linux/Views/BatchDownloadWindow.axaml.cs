using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TurboDM.Core.Models;
using TurboDM.Core.Services;

namespace TurboDM.Linux.Views;

public partial class BatchDownloadWindow : Window
{
    private readonly DownloadManager _manager;
    private List<string> _urls = [];

    public BatchDownloadWindow()
    {
        InitializeComponent();
        _manager = null!;
    }

    public BatchDownloadWindow(DownloadManager manager)
    {
        InitializeComponent();
        _manager = manager;

        SaveDirBox.Text = _manager.Settings.DefaultSaveDirectory;
        QueueCombo.ItemsSource = _manager.GetQueuesSnapshot();
        QueueCombo.SelectedIndex = 0;
    }

    private void InputTextBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdatePreview();
    }

    private void PreviewButton_Click(object? sender, RoutedEventArgs e) => UpdatePreview();

    private void UpdatePreview()
    {
        _urls = BatchUrlExpander.ParseUrlList(InputTextBox.Text ?? string.Empty);
        PreviewList.ItemsSource = _urls;
        CountLabel.Text = $"{_urls.Count} bağlantı üretildi";
    }

    private async void LoadFileButton_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "URL Listesi Seçin",
            AllowMultiple = false
        });
        if (files.Count > 0)
        {
            InputTextBox.Text = await File.ReadAllTextAsync(files[0].Path.LocalPath);
            UpdatePreview();
        }
    }

    private async void BrowseDir_Click(object? sender, RoutedEventArgs e)
    {
        var dirs = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Kayıt Klasörü" });
        if (dirs.Count > 0)
            SaveDirBox.Text = dirs[0].Path.LocalPath;
    }

    private async void AddAll_Click(object? sender, RoutedEventArgs e)
    {
        UpdatePreview();
        if (_urls.Count == 0)
        {
            await MessageDialog.ShowInfoAsync(this, "Eklenecek geçerli bir URL bulunamadı.");
            return;
        }

        var queueId = (QueueCombo.SelectedItem as DownloadQueue)?.Id ?? "main";
        var saveDir = string.IsNullOrWhiteSpace(SaveDirBox.Text) ? null : SaveDirBox.Text.Trim();
        bool startNow = StartImmediatelyCheck.IsChecked == true;

        foreach (var url in _urls)
            _manager.AddDownload(url, saveDirectory: saveDir, queueId: queueId, startImmediately: startNow);

        if (!startNow)
            _manager.StartQueue(queueId);

        Close(true);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
