using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

internal static partial class Program
{
    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode)]
    private static extern nint FindStartWindow(nint parent, nint after, string className, string title);

    [DllImport("user32.dll", EntryPoint = "MonitorFromWindow")]
    private static extern nint StartMonitor(nint hwnd, uint flags);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int GetStartAttribute(nint hwnd, int attribute, out int value, int size);

    /// <summary>Start opens on the monitor it is asked for, and the same request closes it again.</summary>
    private static int CheckStartMenu(Assembly assembly)
    {
        var open = assembly.GetType("Tempo.App.Shell.ShellActions", true)!.GetMethod("OpenStartMenu")!;
        var monitors = ((System.Collections.IEnumerable)assembly.GetType("Tempo.App.Shell.Monitors", true)!
            .GetMethod("GetAll")!.Invoke(null, null)!).Cast<object>().ToList();
        var start = FindStartWindow(0, 0, "Windows.UI.Core.CoreWindow", "Start");
        if (start == 0 || IsOpen())
        {
            Console.WriteLine("Start menu: close Start before running this check");
            return 1;
        }

        var failures = 0;
        // Twice around, so every monitor is also reached from another one.
        foreach (var monitor in monitors.Concat(monitors))
        {
            var handle = (nint)monitor.GetType().GetProperty("Handle")!.GetValue(monitor)!;
            open.Invoke(null, [handle]);
            var opened = WaitFor(() => IsOpen() && StartMonitor(start, 0) == handle);
            Thread.Sleep(500); // let it finish opening; it must also stay open
            opened &= IsOpen();
            if (IsOpen())
                open.Invoke(null, [handle]);
            var closed = WaitFor(() => !IsOpen());
            Thread.Sleep(500);
            Console.WriteLine($"{monitor.GetType().GetProperty("DeviceName")!.GetValue(monitor)}: opened there {opened}, closed {closed}");
            if (!opened || !closed)
                failures++;
        }
        return failures == 0 ? 0 : 1;

        bool IsOpen() => GetStartAttribute(start, 14 /* DWMWA_CLOAKED */, out var cloaked, sizeof(int)) == 0 && cloaked == 0;

        static bool WaitFor(Func<bool> condition)
        {
            var clock = Stopwatch.StartNew();
            while (!condition())
            {
                if (clock.ElapsedMilliseconds > 3000)
                    return false;
                Thread.Sleep(20);
            }
            return true;
        }
    }
}
