using System.Diagnostics;
using System.Windows;
using TurboDM.App.Services;

namespace TurboDM.App.Views;

public partial class BrowserSetupWindow : Window
{
    private readonly string? _extFolder;

    public BrowserSetupWindow()
    {
        InitializeComponent();
        _extFolder = ResolveExtensionFolder();
        FolderPathText.Text = _extFolder ?? "Eklenti klasörü bulunamadı.";
    }

    public static string? ResolveExtensionFolder()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "TarayiciEklentisi"),
            Path.Combine(AppContext.BaseDirectory, "BrowserExtension"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "BrowserExtension")),
            @"C:\Users\SaidNurs\.gemini\antigravity\scratch\TurboDM\BrowserExtension"
        };
        return candidates.FirstOrDefault(Directory.Exists);
    }

    private void OpenChrome_Click(object sender, RoutedEventArgs e) => LaunchBrowserExtensions("chrome.exe", "chrome://extensions");
    private void OpenEdge_Click(object sender, RoutedEventArgs e) => LaunchBrowserExtensions("msedge.exe", "edge://extensions");

    private static void LaunchBrowserExtensions(string exeName, string url)
    {
        try
        {
            System.Windows.Clipboard.SetText(url);
            Process.Start(new ProcessStartInfo(exeName, url) { UseShellExecute = true });
        }
        catch
        {
            System.Windows.MessageBox.Show(
                $"Tarayıcı doğrudan açılamadı. Tarayıcınızın adres çubuğuna şunu yapıştırın (panoya kopyalandı):\n\n{url}",
                "TurboDM", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_extFolder is not null)
            SystemPowerService.OpenFolder(_extFolder);
        else
            System.Windows.MessageBox.Show("Eklenti klasörü bulunamadı.", "TurboDM", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void CopyExtAddress_Click(object sender, RoutedEventArgs e)
    {
        if (_extFolder is null) return;
        System.Windows.Clipboard.SetText(_extFolder);
        System.Windows.MessageBox.Show("Eklenti klasörü yolu panoya kopyalandı.", "TurboDM", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
