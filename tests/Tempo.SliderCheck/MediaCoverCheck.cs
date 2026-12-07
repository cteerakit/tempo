using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static partial class Program
{
    /// <summary>
    /// Checks that the media flyout's cover takes the shape of the artwork. With --cover &lt;image&gt; it shows that file instead;
    /// --screenshots &lt;folder&gt; saves the flyout for each cover.
    /// </summary>
    private static int CheckMediaCover(Application app, Assembly assembly, object services, string[] args)
    {
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Tempo;component/Widgets/WidgetTemplates.xaml") });
        var context = Activator.CreateInstance(assembly.GetType("Tempo.App.Widgets.WidgetContext", true)!,
            ["media-check", services, (Action<object>)(_ => { })])!;
        var type = assembly.GetType("Tempo.App.Widgets.MediaWidget", true)!;
        // Never started, so it doesn't pick up whatever is really playing.
        var media = Activator.CreateInstance(type, [context, Activator.CreateInstance(assembly.GetType("Tempo.App.Widgets.MediaSettings", true)!, true)])!;
        void Set(string property, object? value) => type.GetProperty(property)!.SetValue(media, value);
        var decode = type.GetMethod("DecodeCover", BindingFlags.NonPublic | BindingFlags.Static)!;

        // A colourful picture on a canvas, with plain bars where the picture doesn't reach.
        static byte[] Draw(int width, int height, Rect picture)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(90, 80, 70)), null, new Rect(0, 0, width, height));
                dc.DrawRectangle(new LinearGradientBrush(Colors.Orange, Colors.DeepSkyBlue, 45), null, picture);
                dc.DrawEllipse(Brushes.White, null, new Point(width / 2.0, height / 2.0), picture.Width / 5, picture.Width / 5);
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var stream = new System.IO.MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }

        var covers = new List<(string Name, byte[] Data, double? Ratio)>
        {
            ("wide", Draw(320, 180, new Rect(0, 0, 320, 180)), 16 / 9.0),
            ("square", Draw(1000, 1000, new Rect(0, 0, 1000, 1000)), 1),
            ("tall", Draw(180, 320, new Rect(0, 0, 180, 320)), 9 / 16.0),
            ("tall-padded", Draw(320, 180, new Rect(110, 0, 100, 180)), 98 / 180.0),
        };
        var file = Array.IndexOf(args, "--cover");
        if (file >= 0) covers = [("file", System.IO.File.ReadAllBytes(args[file + 1]), null)];

        var host = new ContentControl { Content = media };
        var window = new Window { Content = host, Width = 400, Height = 80, Left = 100, Top = 100, ShowActivated = false };
        try
        {
            Set("HasSession", true);
            Set("Title", "A title");
            Set("Artist", "An artist");
            window.Show();
            Set("IsFlyoutOpen", true);
            var passed = true;
            foreach (var (name, data, ratio) in covers)
            {
                Set("Artwork", decode.Invoke(null, [new System.IO.MemoryStream(data)]));
                for (var i = 0; i < 15; i++) { Pump(); Thread.Sleep(20); }
                var panel = (FrameworkElement)Descendants<Popup>(host).Single(p => p.IsOpen).Child;
                var cover = Descendants<Border>(panel).Single(b => b.Background is ImageBrush { ImageSource: not null });
                var actual = cover.ActualWidth / cover.ActualHeight;
                var ok = (ratio is null || Math.Abs(actual - ratio.Value) < 0.02) && cover.ActualWidth <= 250.5 && cover.ActualHeight <= 300.5;
                passed &= ok;
                Console.WriteLine($"{(ok ? "PASS" : "FAIL")}: {name} cover shown at {cover.ActualWidth:0}x{cover.ActualHeight:0}");

                var at = Array.IndexOf(args, "--screenshots");
                if (at < 0) continue;
                var bitmap = new RenderTargetBitmap((int)(panel.ActualWidth + 28) * 2, (int)(panel.ActualHeight + 28) * 2, 192, 192, PixelFormats.Pbgra32);
                bitmap.Render(panel);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var output = System.IO.File.Create(System.IO.Path.Combine(args[at + 1], $"cover-{name}.png"));
                encoder.Save(output);
            }
            return passed ? 0 : 1;
        }
        finally
        {
            ((IDisposable)media).Dispose();
            window.Close();
        }
    }
}
