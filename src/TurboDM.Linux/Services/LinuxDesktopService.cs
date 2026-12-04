using System.Diagnostics;
using Avalonia;
using Avalonia.Threading;
using TurboDM.Core.Models;

namespace TurboDM.Linux.Services;

public static class LinuxDesktopService
{
    public static void OpenFile(string filePath)
    {
        if (!File.Exists(filePath)) return;
        RunDetached("xdg-open", filePath);
    }

    public static void OpenContainingFolder(string filePath)
    {
        var dir = File.Exists(filePath) ? Path.GetDirectoryName(filePath) : filePath;
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            RunDetached("xdg-open", dir);
    }

    public static void OpenFolder(string folderPath)
    {
        if (Directory.Exists(folderPath))
            RunDetached("xdg-open", folderPath);
    }

    public static void OpenUrl(string url)
    {
        RunDetached("xdg-open", url);
    }

    public static void PlayCompletionSound()
    {
        try
        {
            var soundPath = "/usr/share/sounds/freedesktop/stereo/complete.oga";
            if (File.Exists(soundPath))
                RunDetached("paplay", soundPath);
        }
        catch { }
    }

    public static void ExecutePostCompletion(PostCompletionAction action, string target)
    {
        switch (action)
        {
            case PostCompletionAction.OpenFile:
                OpenFile(target);
                break;
            case PostCompletionAction.OpenFolder:
                OpenContainingFolder(target);
                break;
            case PostCompletionAction.ExitApp:
                Dispatcher.UIThread.Post(() => (Application.Current as App)?.ExitApplication());
                break;
            case PostCompletionAction.SleepSystem:
                RunDetached("systemctl", "suspend");
                break;
            case PostCompletionAction.ShutdownSystem:
                RunDetached("systemctl", "poweroff");
                break;
        }
    }

    public static void SetAutostart(bool enabled)
    {
        try
        {
            var autostartDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "autostart");
            Directory.CreateDirectory(autostartDir);
            var desktopPath = Path.Combine(autostartDir, "turbodm.desktop");

            if (enabled)
            {
                var exe = Environment.ProcessPath ?? "/usr/bin/turbodm";
                var content = $"""
                    [Desktop Entry]
                    Type=Application
                    Name=TurboDM
                    Exec="{exe}" --minimized
                    Icon=turbodm
                    Terminal=false
                    Categories=Network;FileTransfer;
                    X-GNOME-Autostart-enabled=true
                    """;
                File.WriteAllText(desktopPath, content.Replace("\r\n", "\n"));
            }
            else if (File.Exists(desktopPath))
            {
                File.Delete(desktopPath);
            }
        }
        catch { }
    }

    private static void RunDetached(string fileName, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            Process.Start(psi);
        }
        catch { }
    }
}
