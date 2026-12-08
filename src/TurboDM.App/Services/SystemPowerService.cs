using System.Diagnostics;
using System.Media;
using Microsoft.Win32;
using TurboDM.Core.Models;

namespace TurboDM.App.Services;

public static class SystemPowerService
{
    private const string RunRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppRegistryName = "TurboDM";

    public static void PlayCompletionSound()
    {
        try
        {
            SystemSounds.Asterisk.Play();
        }
        catch { }
    }

    public static void OpenFile(string filePath)
    {
        if (!File.Exists(filePath)) return;
        try
        {
            Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
        }
        catch { }
    }

    public static void OpenContainingFolder(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                Process.Start("explorer.exe", $"/select,\"{filePath}\"");
            }
            else
            {
                var dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    Process.Start("explorer.exe", $"\"{dir}\"");
            }
        }
        catch { }
    }

    public static void OpenFolder(string folderPath)
    {
        try
        {
            Directory.CreateDirectory(folderPath);
            Process.Start("explorer.exe", $"\"{folderPath}\"");
        }
        catch { }
    }

    public static bool TrySetClipboardText(string text)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                System.Windows.Clipboard.SetDataObject(text ?? string.Empty, true);
                return true;
            }
            catch
            {
                Thread.Sleep(35);
            }
        }
        return false;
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
                System.Windows.Application.Current.Dispatcher.Invoke(() => System.Windows.Application.Current.Shutdown());
                break;
            case PostCompletionAction.SleepSystem:
                System.Windows.Forms.Application.SetSuspendState(System.Windows.Forms.PowerState.Suspend, false, false);
                break;
            case PostCompletionAction.ShutdownSystem:
                Process.Start(new ProcessStartInfo("shutdown", "/s /t 15") { CreateNoWindow = true, UseShellExecute = false });
                break;
        }
    }

    public static void SetStartWithWindows(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryKey, writable: true);
            if (key is null) return;
            if (enabled)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath))
                    key.SetValue(AppRegistryName, $"\"{exePath}\" --minimized");
            }
            else
            {
                key.DeleteValue(AppRegistryName, throwOnMissingValue: false);
            }
        }
        catch { }
    }
}
