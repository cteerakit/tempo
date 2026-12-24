using System.Diagnostics;
using System.Windows.Automation;
using Microsoft.Win32;
using Tempo.App.Interop;
using static Tempo.App.Interop.NativeMethods;

namespace Tempo.App.Shell;

internal static class ShellActions
{
    /// <summary>
    /// Opens (or closes) Start on the given monitor. The Windows key always picks the monitor itself, so this presses
    /// the Start button of that monitor's native taskbar, which works while the taskbar is hidden.
    /// </summary>
    public static void OpenStartMenu(nint monitor) => Task.Run(() => // Explorer can take seconds to answer.
    {
        try
        {
            if (FindStartButton(monitor) is { } button)
            {
                button.Toggle();
                return;
            }
        }
        catch (Exception ex)
        {
            // The press may have gone through, so the Windows key could undo it.
            Log.Error("Could not press the taskbar's Start button", ex);
            return;
        }
        // No taskbar on that monitor, e.g. when Windows is set to show it only on the main display.
        SendKeys((VK_LWIN, false), (VK_LWIN, true));
    });

    private static TogglePattern? FindStartButton(nint monitor)
    {
        try
        {
            var taskbar = TaskbarHider.GetTrayWindows().FirstOrDefault(hwnd => GetTaskbarMonitor(hwnd) == monitor);
            // A hidden taskbar doesn't expose its content, but the XAML host inside it does.
            var host = taskbar == 0 ? 0
                : FindWindowEx(taskbar, 0, "Windows.UI.Composition.DesktopWindowContentBridge", null);
            if (host == 0)
                return null;
            var button = AutomationElement.FromHandle(host).FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "StartButton"));
            return button is not null && button.TryGetCurrentPattern(TogglePattern.Pattern, out var pattern)
                ? (TogglePattern)pattern : null;
        }
        catch (Exception ex)
        {
            Log.Error("Could not find the taskbar's Start button", ex);
            return null;
        }
    }

    /// <summary>Explorer records each taskbar's monitor; an auto-hidden taskbar's bounds may lie on the one below.</summary>
    private static nint GetTaskbarMonitor(nint taskbar) =>
        GetProp(taskbar, "TaskbarMonitor") is var monitor and not 0
            ? monitor : MonitorFromWindow(taskbar, MONITOR_DEFAULTTONEAREST);

    /// <summary>Win+A: quick settings (Wi-Fi, volume, brightness...).</summary>
    public static void OpenQuickSettings() =>
        SendKeys((VK_LWIN, false), (0x41, false), (0x41, true), (VK_LWIN, true));

    /// <summary>Win+N: notification centre and calendar.</summary>
    public static void OpenNotificationCenter() =>
        SendKeys((VK_LWIN, false), (0x4E, false), (0x4E, true), (VK_LWIN, true));

    public static void OpenSoundSettings() => Launch("ms-settings:sound");

    public static void OpenTaskManager() => Launch("taskmgr.exe");

    public static void Launch(string target, string? arguments = null)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, Arguments = arguments ?? "" })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error($"Could not launch {target}", ex);
        }
    }

    /// <summary>Brings a window to the front, working around the foreground-lock rules.</summary>
    public static void Activate(nint hwnd)
    {
        // Windows denies ShowWindowAsync on higher-privilege windows. A pending UAC prompt is one: a minimized
        // placeholder that opens the real prompt only when restored, and it does accept the restore command.
        if (IsIconic(hwnd) && !ShowWindowAsync(hwnd, SW_RESTORE))
            PostMessage(hwnd, WM_SYSCOMMAND, SC_RESTORE, 0);

        if (SetForegroundWindow(hwnd))
            return;

        var foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        var ourThread = GetCurrentThreadId();
        var attached = foregroundThread != ourThread && AttachThreadInput(ourThread, foregroundThread, true);
        try
        {
            BringWindowToTop(hwnd);
            if (SetForegroundWindow(hwnd))
                return;
        }
        finally
        {
            if (attached)
                AttachThreadInput(ourThread, foregroundThread, false);
        }

        // Last resort: a synthetic Alt press makes Windows treat us as the source of recent input.
        SendKeys((VK_MENU, false), (VK_MENU, true));
        SetForegroundWindow(hwnd);
    }

    public static void Minimize(nint hwnd) => ShowWindowAsync(hwnd, SW_MINIMIZE);

    public static void Close(nint hwnd) => PostMessage(hwnd, WM_CLOSE, 0, 0);
}

/// <summary>Start-with-Windows via the per-user Run key.</summary>
internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Tempo";

    public static void Sync(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            var command = $"\"{Environment.ProcessPath}\"";
            if (enabled)
            {
                if (key.GetValue(ValueName) as string != command)
                    key.SetValue(ValueName, command);
            }
            else if (key.GetValue(ValueName) is not null)
            {
                key.DeleteValue(ValueName);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not update the startup registration", ex);
        }
    }
}
