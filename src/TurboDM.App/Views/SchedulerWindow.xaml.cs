using System.Windows;
using System.Windows.Controls;
using TurboDM.Core.Models;
using TurboDM.Core.Services;

namespace TurboDM.App.Views;

public partial class SchedulerWindow : Window
{
    private readonly DownloadManager _manager;
    private DownloadQueue? _selectedQueue;

    public SchedulerWindow(DownloadManager manager)
    {
        InitializeComponent();
        _manager = manager;

        CompletionCombo.ItemsSource = new[]
        {
            new KeyValuePair<PostCompletionAction, string>(PostCompletionAction.None, "Hiçbir şey yapma"),
            new KeyValuePair<PostCompletionAction, string>(PostCompletionAction.ExitApp, "TurboDM'den çık"),
            new KeyValuePair<PostCompletionAction, string>(PostCompletionAction.SleepSystem, "Bilgisayarı uyku moduna al"),
            new KeyValuePair<PostCompletionAction, string>(PostCompletionAction.ShutdownSystem, "Bilgisayarı kapat")
        };
        CompletionCombo.DisplayMemberPath = "Value";
        CompletionCombo.SelectedValuePath = "Key";

        RefreshQueuesList();
    }

    private void RefreshQueuesList()
    {
        var list = _manager.GetQueuesSnapshot();
        QueuesList.ItemsSource = list;
        if (list.Count > 0)
            QueuesList.SelectedIndex = 0;
    }

    private void QueuesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (QueuesList.SelectedItem is not DownloadQueue q) return;
        _selectedQueue = q;

        QueueNameBox.Text = q.Name;
        QueueNameBox.IsEnabled = q.Id != "main";
        MaxConcBox.Text = q.MaxConcurrent.ToString();
        ScheduleCheck.IsChecked = q.ScheduleEnabled;
        StartTimeBox.Text = q.StartTime.ToString(@"hh\:mm");
        UseStopTimeCheck.IsChecked = q.UseStopTime;
        StopTimeBox.Text = q.StopTime.ToString(@"hh\:mm");
        CompletionCombo.SelectedValue = q.CompletionAction;

        var items = _manager.GetItemsSnapshot();
        QueueItemsList.ItemsSource = q.ItemIds
            .Select(id => items.FirstOrDefault(i => i.Id == id))
            .Where(i => i is not null)
            .Select(i => $"[{LocalizationService.StatusName(i!.Status)}] {i.FileName} ({CategoryClassifier.FormatBytes(i.TotalBytes)})")
            .ToList();
    }

    private void NewQueue_Click(object sender, RoutedEventArgs e)
    {
        var count = _manager.GetQueuesSnapshot().Count + 1;
        var created = _manager.CreateQueue($"Özel Kuyruk {count}", 2);
        RefreshQueuesList();
        QueuesList.SelectedItem = created;
    }

    private void DeleteQueue_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedQueue is null || _selectedQueue.Id == "main")
        {
            System.Windows.MessageBox.Show("Ana kuyruk silinemez.", "TurboDM", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _manager.DeleteQueue(_selectedQueue.Id);
        RefreshQueuesList();
    }

    private void SaveQueue_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedQueue is null) return;
        if (_selectedQueue.Id != "main" && !string.IsNullOrWhiteSpace(QueueNameBox.Text))
            _selectedQueue.Name = QueueNameBox.Text.Trim();

        if (int.TryParse(MaxConcBox.Text.Trim(), out int maxC))
            _selectedQueue.MaxConcurrent = Math.Clamp(maxC, 1, 10);

        _selectedQueue.ScheduleEnabled = ScheduleCheck.IsChecked == true;
        if (TimeSpan.TryParse(StartTimeBox.Text.Trim(), out var st))
            _selectedQueue.StartTime = st;
        _selectedQueue.UseStopTime = UseStopTimeCheck.IsChecked == true;
        if (TimeSpan.TryParse(StopTimeBox.Text.Trim(), out var et))
            _selectedQueue.StopTime = et;

        if (CompletionCombo.SelectedValue is PostCompletionAction act)
            _selectedQueue.CompletionAction = act;

        _manager.SaveQueues();
        QueuesList.Items.Refresh();
        System.Windows.MessageBox.Show("Kuyruk ayarları kaydedildi.", "TurboDM", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void StartQueue_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedQueue is null) return;
        SaveQueue_Click(sender, e);
        _manager.StartQueue(_selectedQueue.Id);
    }

    private void StopQueue_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedQueue is null) return;
        _manager.StopQueue(_selectedQueue.Id);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
