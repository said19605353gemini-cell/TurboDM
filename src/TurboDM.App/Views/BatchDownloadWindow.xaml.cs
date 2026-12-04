using System.Windows;
using Microsoft.Win32;
using TurboDM.Core.Models;
using TurboDM.Core.Services;

namespace TurboDM.App.Views;

public partial class BatchDownloadWindow : Window
{
    private readonly DownloadManager _manager;
    private List<string> _urls = [];

    public BatchDownloadWindow(DownloadManager manager)
    {
        InitializeComponent();
        _manager = manager;

        SaveDirBox.Text = _manager.Settings.DefaultSaveDirectory;
        QueueCombo.ItemsSource = _manager.GetQueuesSnapshot();
        QueueCombo.DisplayMemberPath = nameof(DownloadQueue.Name);
        QueueCombo.SelectedValuePath = nameof(DownloadQueue.Id);
        QueueCombo.SelectedIndex = 0;
    }

    private void InputTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdatePreview();
    }

    private void PreviewButton_Click(object sender, RoutedEventArgs e) => UpdatePreview();

    private void UpdatePreview()
    {
        _urls = BatchUrlExpander.ParseUrlList(InputTextBox.Text);
        PreviewList.ItemsSource = _urls;
        CountLabel.Text = $"{_urls.Count} bağlantı üretildi";
    }

    private void LoadFileButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Metin Dosyaları (*.txt)|*.txt|Tüm Dosyalar (*.*)|*.*"
        };
        if (dlg.ShowDialog() == true)
        {
            InputTextBox.Text = File.ReadAllText(dlg.FileName);
            UpdatePreview();
        }
    }

    private void BrowseDir_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            SelectedPath = Directory.Exists(SaveDirBox.Text) ? SaveDirBox.Text : _manager.Settings.DefaultSaveDirectory
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            SaveDirBox.Text = dlg.SelectedPath;
    }

    private void AddAll_Click(object sender, RoutedEventArgs e)
    {
        UpdatePreview();
        if (_urls.Count == 0)
        {
            System.Windows.MessageBox.Show("Eklenecek geçerli bir URL bulunamadı.", "TurboDM", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var queueId = QueueCombo.SelectedValue as string ?? "main";
        var saveDir = string.IsNullOrWhiteSpace(SaveDirBox.Text) ? null : SaveDirBox.Text.Trim();
        bool startNow = StartImmediatelyCheck.IsChecked == true;

        foreach (var url in _urls)
        {
            _manager.AddDownload(url, saveDirectory: saveDir, queueId: queueId, startImmediately: startNow);
        }

        if (!startNow)
            _manager.StartQueue(queueId);

        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
