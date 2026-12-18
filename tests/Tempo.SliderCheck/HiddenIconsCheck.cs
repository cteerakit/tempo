using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ManagedShell.WindowsTray;

internal static partial class Program
{
    private sealed record FakeTrayIcon(string Title, ImageSource Icon);

    /// <summary>Windows' volume/network/battery icons belong to the Quick settings widget, never to the hidden icons panel.</summary>
    private static void CheckQuickSettingsSplit(Assembly assembly, object context, object hiddenIcons, Window window, string output)
    {
        var type = assembly.GetType("Tempo.App.Widgets.QuickSettingsWidget", true)!;
        var widget = Activator.CreateInstance(type, [context])!;
        var previous = window.Content;
        var host = new ContentControl { Content = widget };
        try
        {
            type.GetMethod("Start")!.Invoke(widget, null);
            window.Content = host;
            for (var i = 0; i < 20; i++) { Pump(); Thread.Sleep(30); }
            Guid[] system = [new(NotificationArea.NETWORK_GUID), new(NotificationArea.VOLUME_GUID), new(NotificationArea.POWER_GUID)];
            NotifyIcon[] Read(object from) => [.. ((System.Collections.IEnumerable)from.GetType().GetProperty("Icons")!.GetValue(from)!).Cast<NotifyIcon>()];
            var quick = Read(widget);
            if (Read(hiddenIcons).Any(i => system.Contains(i.GUID))) throw new Exception("The hidden icons panel still shows a Windows quick settings icon.");
            if (quick.Any(i => !system.Contains(i.GUID))) throw new Exception("The quick settings widget shows an app icon.");
            var button = Descendants<Button>(host).Single();
            if (Descendants<TextBlock>(button).Single().IsVisible != (quick.Length == 0)) throw new Exception("The stand-in glyph does not match the live icons.");
            if (Descendants<System.Windows.Shapes.Rectangle>(button).Count(r => r.OpacityMask is ImageBrush { ImageSource: not null }) != quick.Length)
                throw new Exception("A quick settings icon has no image.");
            var bitmap = new RenderTargetBitmap((int)button.ActualWidth * 4, (int)button.ActualHeight * 4, 384, 384, PixelFormats.Pbgra32);
            bitmap.Render(button);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = System.IO.File.Create(output)) encoder.Save(file);
            Console.WriteLine($"Quick settings icons: {quick.Length} ({string.Join(" | ", quick.Select(i => i.Title))}). Preview: {output}");
        }
        finally
        {
            window.Content = previous;
            ((IDisposable)widget).Dispose();
        }
    }

    /// <summary>Checks the hidden icons panel with stand-in icons, without starting the real tray listener.</summary>
    private static int CheckHiddenIconsPanel(Application app, Assembly assembly, object services, string[] args)
    {
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Tempo;component/Widgets/WidgetTemplates.xaml") });
        var context = Activator.CreateInstance(assembly.GetType("Tempo.App.Widgets.WidgetContext", true)!,
            ["hidden-icons-check", services, (Action<object>)(_ => { })])!;
        var type = assembly.GetType("Tempo.App.Widgets.HiddenIconsWidget", true)!;
        var widget = Activator.CreateInstance(type, [context])!;
        var image = new BitmapImage(new Uri("pack://application:,,,/Tempo;component/Assets/Tempo.ico"));
        var icons = new System.Collections.ObjectModel.ObservableCollection<FakeTrayIcon>(
            Enumerable.Range(1, 8).Select(i => new FakeTrayIcon($"Icon {i}", image)));
        type.GetProperty("Icons")!.SetValue(widget, CollectionViewSource.GetDefaultView(icons));

        var host = new ContentControl { Content = widget };
        var window = new Window { Content = host, Width = 300, Height = 80, Left = 100, Top = 400, ShowActivated = false };
        void Settle() { for (var i = 0; i < 20; i++) { Pump(); Thread.Sleep(30); } }
        void Snapshot(FrameworkElement element, string name)
        {
            var at = Array.IndexOf(args, "--screenshots");
            if (at < 0) return;
            var bitmap = new RenderTargetBitmap((int)(element.ActualWidth + 28) * 2, (int)(element.ActualHeight + 28) * 2, 192, 192, PixelFormats.Pbgra32);
            bitmap.Render(element);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = System.IO.File.Create(System.IO.Path.Combine(args[at + 1], name));
            encoder.Save(file);
        }
        try
        {
            window.Show();
            Settle();
            var toggle = Descendants<ToggleButton>(host).Single();
            var chevron = Descendants<TextBlock>(toggle).Single();
            double Angle() => ((RotateTransform)chevron.RenderTransform).Angle;
            Snapshot(toggle, "chevron-closed.png");
            if (Angle() != 0) throw new Exception("Chevron is turned while the panel is closed.");

            toggle.IsChecked = true;
            var sawTurning = false;
            for (var i = 0; i < 40; i++) { Pump(); sawTurning |= Angle() is > 0 and < 180; Thread.Sleep(15); }
            if (!sawTurning || Angle() != 180) throw new Exception($"Chevron did not animate to half a turn (at {Angle()}).");
            Snapshot(toggle, "chevron-open.png");

            var panel = (FrameworkElement)Descendants<Popup>(host).Single(p => p.IsOpen).Child;
            Snapshot(panel, "hidden-icons.png");
            if (Descendants<TextBlock>(panel).Any(t => t.IsVisible)) throw new Exception("The panel shows text besides the icons.");
            if (Descendants<Button>(panel).Count() != icons.Count) throw new Exception("Not every icon is shown.");

            icons.Clear();
            Settle();
            Snapshot(panel, "hidden-icons-empty.png");
            if (!Descendants<TextBlock>(panel).Any(t => t.IsVisible)) throw new Exception("An empty panel does not explain itself.");

            toggle.IsChecked = false;
            Settle();
            if (Angle() != 0) throw new Exception("Chevron did not turn back after closing.");
            Console.WriteLine("PASS: icons-only panel, empty message, chevron turns on open and back on close.");
            return 0;
        }
        finally
        {
            ((IDisposable)widget).Dispose();
            window.Close();
        }
    }
}
