using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using TurboDM.Linux.Services;

namespace TurboDM.Linux.Views;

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
            "/usr/share/turbodm/TarayiciEklentisi",
            Path.Combine(AppContext.BaseDirectory, "TarayiciEklentisi"),
            Path.Combine(AppContext.BaseDirectory, "BrowserExtension"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "BrowserExtension"))
        };
        return candidates.FirstOrDefault(Directory.Exists);
    }

    private async void OpenChrome_Click(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is not null)
            await Clipboard.SetTextAsync("chrome://extensions");

        foreach (var bin in new[] { "google-chrome", "chromium", "chromium-browser", "brave-browser" })
        {
            try
            {
                var psi = new ProcessStartInfo { FileName = bin, UseShellExecute = false, CreateNoWindow = true };
                psi.ArgumentList.Add("chrome://extensions");
                Process.Start(psi);
                return;
            }
            catch { }
        }

        await MessageDialog.ShowInfoAsync(this, "'chrome://extensions' adresi panoya kopyalandı. Tarayıcı adres çubuğuna yapıştırın.");
    }

    private async void CopyEdge_Click(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is not null)
            await Clipboard.SetTextAsync("edge://extensions");
        await MessageDialog.ShowInfoAsync(this, "'edge://extensions' adresi panoya kopyalandı.");
    }

    private async void OpenFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (_extFolder is not null)
            LinuxDesktopService.OpenFolder(_extFolder);
        else
            await MessageDialog.ShowInfoAsync(this, "Eklenti klasörü bulunamadı.");
    }

    private async void CopyExtPath_Click(object? sender, RoutedEventArgs e)
    {
        if (_extFolder is null || Clipboard is null) return;
        await Clipboard.SetTextAsync(_extFolder);
        await MessageDialog.ShowInfoAsync(this, "Klasör yolu panoya kopyalandı.");
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
