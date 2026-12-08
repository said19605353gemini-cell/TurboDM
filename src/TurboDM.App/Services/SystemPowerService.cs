using System.Diagnostics;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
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

    private const int SwShow = 5;
    private const int SwRestore = 9;

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    public static void PrepareForegroundActivation(Window window)
    {
        try
        {
            window.ShowActivated = true;
            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;
            window.Topmost = true;
        }
        catch { }
    }

    public static void BringWindowToForeground(Window window, bool recenterIfOutOfBounds = false)
    {
        try
        {
            window.ShowActivated = true;
            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;

            var work = SystemParameters.WorkArea;
            if (window.ActualWidth > 0 && window.ActualHeight > 0)
            {
                bool clipped = window.Left < work.Left ||
                               window.Top < work.Top ||
                               window.Left + window.ActualWidth > work.Right ||
                               window.Top + window.ActualHeight > work.Bottom;

                if (recenterIfOutOfBounds || clipped)
                {
                    double w = Math.Min(window.ActualWidth, work.Width);
                    double h = Math.Min(window.ActualHeight, work.Height);
                    window.Left = Math.Max(work.Left, work.Left + (work.Width - w) / 2.0);
                    window.Top = Math.Max(work.Top, work.Top + (work.Height - h) / 2.0);
                }
            }

            window.Topmost = true;

            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != IntPtr.Zero)
            {
                var fg = GetForegroundWindow();
                uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
                uint curThread = GetCurrentThreadId();
                bool attached = false;

                try
                {
                    if (fgThread != 0 && fgThread != curThread)
                        attached = AttachThreadInput(curThread, fgThread, true);

                    ShowWindow(hwnd, window.WindowState == WindowState.Minimized ? SwRestore : SwShow);
                    BringWindowToTop(hwnd);
                    SetForegroundWindow(hwnd);
                }
                finally
                {
                    if (attached)
                        AttachThreadInput(curThread, fgThread, false);
                }
            }

            window.Activate();
            window.Focus();

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                try { window.Topmost = false; } catch { }
            };
            timer.Start();
        }
        catch { }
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
