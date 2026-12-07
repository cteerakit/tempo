using System.Reflection;
using System.Windows;
using Tempo.Core.Settings;

internal static partial class Program
{
    /// <summary>Compares on-screen pixels: a light bar's edge must match its surface instead of drawing a dark line.</summary>
    private static int CheckBarOutline(Assembly assembly, object services, object settings, Action<string> applyTheme)
    {
        var saved = (TempoSettings)settings.GetType().GetProperty("Current")!.GetValue(settings)!;
        saved.Behavior.HideOnFullscreen = false;
        saved.Bar.Edge = BarEdge.Bottom;
        saved.Bar.Mode = BarMode.Full;
        applyTheme("Glass");
        var bar = (Window)Activator.CreateInstance(assembly.GetType("Tempo.App.Bar.BarWindow", true)!, [services])!;
        void Settle() { for (var i = 0; i < 60; i++) { Pump(); Thread.Sleep(15); } }
        var passed = true;
        try
        {
            bar.Show();
            foreach (var (theme, mode) in new[] { ("Glass", BarMode.Full), ("White", BarMode.Full), ("White", BarMode.Pill) })
            {
                settings.GetType().GetMethod("Update")!.Invoke(settings, [(Action<TempoSettings>)(s => s.Bar.Mode = mode)]);
                applyTheme(theme);
                Settle();
                GetWindowRect(new System.Windows.Interop.WindowInteropHelper(bar).Handle, out var rect);
                var x = (rect.Left + rect.Right) / 2;
                var dc = GetDC(0);
                int Brightness(int y)
                {
                    var c = GetPixel(dc, x, y);
                    return (int)((c & 255) + (c >> 8 & 255) + (c >> 16 & 255)) / 3;
                }
                var (edge, surface) = (Brightness(rect.Top), Brightness(rect.Top + 4));
                ReleaseDC(0, dc);
                var ok = theme != "White" || Math.Abs(edge - surface) <= 8;
                passed &= ok;
                Console.WriteLine($"{(theme != "White" ? "INFO" : ok ? "PASS" : "FAIL")}: {theme} {mode} edge brightness {edge}, surface {surface}");
            }
            return passed ? 0 : 1;
        }
        finally { bar.Close(); Settle(); }
    }
}
