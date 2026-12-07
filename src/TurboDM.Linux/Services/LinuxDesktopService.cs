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
        if (OperatingSystem.IsWindows())
        {
            try { Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true }); } catch { }
            return;
        }
        RunDetached("xdg-open", filePath);
    }

    public static void OpenContainingFolder(string filePath)
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                if (File.Exists(filePath))
                    Process.Start("explorer.exe", $"/select,\"{filePath}\"");
                else
                {
                    var winDir = Path.GetDirectoryName(filePath);
                    if (!string.IsNullOrWhiteSpace(winDir) && Directory.Exists(winDir))
                        Process.Start("explorer.exe", $"\"{winDir}\"");
                }
            }
            catch { }
            return;
        }

        var dir = File.Exists(filePath) ? Path.GetDirectoryName(filePath) : filePath;
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            RunDetached("xdg-open", dir);
    }

    public static void OpenFolder(string folderPath)
    {
        if (!Directory.Exists(folderPath)) return;
        if (OperatingSystem.IsWindows())
        {
            try { Process.Start("explorer.exe", $"\"{folderPath}\""); } catch { }
            return;
        }
        RunDetached("xdg-open", folderPath);
    }

    public static void OpenUrl(string url)
    {
        if (OperatingSystem.IsWindows())
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
            return;
        }
        RunDetached("xdg-open", url);
    }

    public static void PlayCompletionSound()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Console.Beep(880, 180);
                return;
            }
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
                if (OperatingSystem.IsWindows())
                    RunDetached("rundll32.exe", "powrprof.dll,SetSuspendState", "0,1,0");
                else
                    RunDetached("systemctl", "suspend");
                break;
            case PostCompletionAction.ShutdownSystem:
                if (OperatingSystem.IsWindows())
                    RunDetached("shutdown", "/s", "/t", "15");
                else
                    RunDetached("systemctl", "poweroff");
                break;
        }
    }

    public static void SetAutostart(bool enabled)
    {
        if (OperatingSystem.IsWindows())
            return;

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
