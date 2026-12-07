using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static partial class Program
{
    /// <summary>Checks that switching month slides the calendar the right way, also when clicking faster than it slides.</summary>
    private static int CheckCalendar(Application app, Assembly assembly, object services, string[] args)
    {
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Tempo;component/Widgets/WidgetTemplates.xaml") });
        var context = Activator.CreateInstance(assembly.GetType("Tempo.App.Widgets.WidgetContext", true)!,
            ["calendar-check", services, (Action<object>)(_ => { })])!;
        var type = assembly.GetType("Tempo.App.Widgets.ClockWidget", true)!;
        var clock = Activator.CreateInstance(type, [context, Activator.CreateInstance(assembly.GetType("Tempo.App.Widgets.ClockSettings", true)!, true)])!;
        var host = new ContentControl { Content = clock };
        var window = new Window { Content = host, Width = 300, Height = 80, Left = 100, Top = 100, ShowActivated = false };
        void Wait(int ms) { var until = DateTime.UtcNow.AddMilliseconds(ms); do { Pump(); Thread.Sleep(5); } while (DateTime.UtcNow < until); }
        void Run(string command) => ((ICommand)type.GetProperty(command)!.GetValue(clock)!).Execute(null);
        void Open(bool open) => type.GetProperty("IsFlyoutOpen")!.SetValue(clock, open);
        try
        {
            window.Show();
            Open(true);
            Wait(500);
            var panel = (FrameworkElement)Descendants<Popup>(host).Single(p => p.IsOpen).Child;
            var sliders = Descendants<Grid>(panel).Where(g => g.GetType().Name == "SlidingContent").ToList();
            var days = sliders.Last();
            ContentPresenter[] Pages() => days.Children.Cast<ContentPresenter>().ToArray();
            double Y(ContentPresenter page) => ((TranslateTransform)page.RenderTransform).Y;
            string Title() => Descendants<TextBlock>(sliders.First()).Last().Text;
            string Expected(int months) => DateTime.Today.AddDays(1 - DateTime.Today.Day).AddMonths(months).ToString("MMMM yyyy");
            void Snapshot(string name)
            {
                var at = Array.IndexOf(args, "--screenshots");
                if (at < 0) return;
                var bitmap = new RenderTargetBitmap((int)(panel.ActualWidth + 28) * 2, (int)(panel.ActualHeight + 28) * 2, 192, 192, PixelFormats.Pbgra32);
                bitmap.Render(panel);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = System.IO.File.Create(System.IO.Path.Combine(args[at + 1], name));
                encoder.Save(file);
            }
            // Runs a command and returns partway through its slide, once the pages have visibly moved.
            void RunAndCatch(string command)
            {
                Run(command);
                var page = Pages().Last();
                var from = Y(page);
                var frame = new System.Windows.Threading.DispatcherFrame();
                EventHandler onFrame = (_, _) =>
                {
                    if (Math.Abs(Y(page) - from) >= 20) frame.Continue = false;
                };
                CompositionTarget.Rendering += onFrame;
                var timeout = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(2),
                    System.Windows.Threading.DispatcherPriority.Normal, (_, _) => frame.Continue = false, app.Dispatcher);
                System.Windows.Threading.Dispatcher.PushFrame(frame);
                timeout.Stop();
                CompositionTarget.Rendering -= onFrame;
            }
            void Require(bool ok, string failure) { if (!ok) throw new Exception(failure + $" (pages at {string.Join(", ", Pages().Select(Y))}; title {Title()})"); }

            Require(sliders.Count == 2 && Pages().Length == 1 && Title() == Expected(0), "The calendar did not open on this month.");
            var size = panel.RenderSize;
            Snapshot("calendar-before.png");
            if (!SystemParameters.ClientAreaAnimation)
            {
                Run("NextMonthCommand");
                Wait(50);
                Require(Pages().Length == 1 && Title() == Expected(1), "With Windows animations off the month should swap at once.");
                Console.WriteLine("PASS: month swaps without animation (animations are off in Windows).");
                return 0;
            }

            RunAndCatch("NextMonthCommand");
            Snapshot("calendar-sliding.png");
            Require(Pages().Length == 2 && Y(Pages()[0]) < 0 && Y(Pages()[1]) > 0, "The next month does not slide in from below.");
            Require(panel.RenderSize == size, "The panel changed size while sliding.");
            Wait(500);
            Snapshot("calendar-after.png");
            Require(Pages().Length == 1 && Y(Pages()[0]) == 0 && Title() == Expected(1), "The calendar did not settle on the next month.");

            RunAndCatch("PreviousMonthCommand");
            Require(Pages().Length == 2 && Y(Pages()[0]) > 0 && Y(Pages()[1]) < 0, "The previous month does not slide in from above.");

            // Faster than the animation, including a change of direction.
            foreach (var command in new[] { "NextMonthCommand", "NextMonthCommand", "NextMonthCommand", "PreviousMonthCommand" })
            {
                RunAndCatch(command);
                var offsets = Pages().Select(Y).Order().ToArray();
                Require(offsets.Length > 1, "A quick click did not slide.");
                for (var i = 1; i < offsets.Length; i++)
                    Require(Math.Abs(offsets[i] - offsets[i - 1] - days.ActualHeight) < 1, "Pages overlap or leave a gap while clicking quickly.");
            }
            Wait(500);
            Require(Pages().Length == 1 && Y(Pages()[0]) == 0 && Title() == Expected(2), "Quick clicks did not settle on the right month.");

            Open(false);
            Wait(300);
            Open(true);
            Pump();
            Require(Pages().Length == 1 && Title() == Expected(0), "Reopening did not go straight to this month.");
            Console.WriteLine("PASS: months slide in both directions, quick clicks stay continuous, reopening shows this month.");
            return 0;
        }
        finally
        {
            ((IDisposable)clock).Dispose();
            window.Close();
        }
    }
}
