using System.Collections;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Tempo.Core.Layout;
using Tempo.Core.Settings;

internal static partial class Program
{
    /// <summary>Checks pinning files dropped on a real bar, without physical mouse input.</summary>
    private static int CheckPinDrop(Application app, Assembly assembly, object services, object settings)
    {
        void Require(bool value, string message) { if (!value) throw new Exception(message); }
        var current = (TempoSettings)settings.GetType().GetProperty("Current")!.GetValue(settings)!;
        string Sys(string file) => System.IO.Path.Combine(Environment.SystemDirectory, file);
        var folder = System.IO.Path.GetDirectoryName((string)settings.GetType().GetProperty("FilePath")!.GetValue(settings)!)!;
        var desktop = System.IO.Directory.CreateTempSubdirectory("tempo-desktop-").FullName;
        current.Layout = new LayoutSettings();
        var apps = current.Layout.Add(WidgetTypes.Apps, WidgetZone.Center, settings: new JsonObject
        {
            ["showTaskbarPins"] = false,
            ["pins"] = new JsonArray(Sys("notepad.exe"), Sys("cmd.exe")),
        });
        current.Bar.ReserveSpaceInPill = false;
        current.Bar.Mode = BarMode.Pill;
        current.Appearance.Backdrop = BackdropKind.None;
        assembly.GetType("Tempo.App.Widgets.BuiltInWidgets", true)!.GetMethod("RegisterAll")!.Invoke(null,
            [services.GetType().GetProperty("Widgets")!.GetValue(services)]);
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Tempo;component/Widgets/WidgetTemplates.xaml") });
        var bar = (Window)Activator.CreateInstance(assembly.GetType("Tempo.App.Bar.BarWindow", true)!, [services])!;
        void Settle() { for (var i = 0; i < 12; i++) { Pump(); Thread.Sleep(25); } }
        void Change(Action<TempoSettings> change)
        {
            settings.GetType().GetMethod("Update")!.Invoke(settings, [change]);
            Settle();
        }
        try
        {
            bar.Show();
            Settle();
            var zones = (Grid)bar.FindName("Zones");
            var marker = (FrameworkElement)bar.FindName("PinMarker");
            var center = (ItemsControl)bar.FindName("CenterZone");
            IList Entries() => (IList)center.Items[0]!.GetType().GetProperty("Entries")!.GetValue(center.Items[0])!;
            string Key(object entry) => (string)entry.GetType().GetProperty("Key")!.GetValue(entry)!;
            string[] Pinned() => [.. Entries().Cast<object>().Select(Key).Where(k => k.StartsWith("pin:")).Select(k => System.IO.Path.GetFileName(k[4..]))];
            Point At(int entry, double part)
            {
                var list = Descendants<ItemsControl>((DependencyObject)center.ItemContainerGenerator.ContainerFromIndex(0)).First();
                var item = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(entry);
                return item.TranslatePoint(new Point(item.ActualWidth * part, item.ActualHeight / 2), zones);
            }
            DragDropEffects Raise(RoutedEvent routed, Point p, params string[] files)
            {
                var ctor = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Single(c => c.GetParameters().Length == 5);
                var e = (DragEventArgs)ctor.Invoke([new DataObject(DataFormats.FileDrop, files), DragDropKeyStates.LeftMouseButton, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link, zones, p]);
                e.RoutedEvent = routed;
                zones.RaiseEvent(e);
                return e.Effects;
            }
            void Drop(Point p, params string[] files)
            {
                Require(Raise(DragDrop.DragOverEvent, p, files) == DragDropEffects.Link && marker.IsVisible, "The drag was not accepted.");
                Require(Raise(DragDrop.DropEvent, p, files) == DragDropEffects.Link && !marker.IsVisible, "The drop was not accepted.");
                Settle();
            }
            void Expect(string step, params string[] names) =>
                Require(Pinned().SequenceEqual(names), $"{step}: expected {string.Join(", ", names)}; got {string.Join(", ", Pinned())}");

            Expect("Start", "notepad.exe", "cmd.exe");
            Raise(DragDrop.DragOverEvent, At(0, 0.75), Sys("charmap.exe"));
            Require(marker.IsVisible, "No marker while dragging.");
            Raise(DragDrop.DragLeaveEvent, At(0, 0.75), Sys("charmap.exe"));
            Require(!marker.IsVisible, "The marker stayed after the drag left.");
            Expect("Cancel", "notepad.exe", "cmd.exe");

            Drop(At(0, 0.75), Sys("charmap.exe"));
            Expect("Between pins", "notepad.exe", "charmap.exe", "cmd.exe");
            Drop(At(2, 0.75), Sys("notepad.exe"));
            Expect("Already pinned", "charmap.exe", "cmd.exe", "notepad.exe");

            // A shortcut outlives the original, and one to an app that is already pinned only moves it.
            var shell = (dynamic)Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            string Link(string name, string target)
            {
                var path = System.IO.Path.Combine(desktop, name);
                var link = shell.CreateShortcut(path);
                link.TargetPath = target;
                link.Save();
                return path;
            }
            var paint = Link("My tool.lnk", Sys("write.exe"));
            Drop(new Point(1, 5), paint, desktop);
            System.IO.File.Delete(paint);
            var folderName = System.IO.Path.GetFileName(desktop).ToLowerInvariant();
            Expect("Shortcut and folder", "my tool.lnk", folderName, "charmap.exe", "cmd.exe", "notepad.exe");
            Drop(At(0, 0.25), Link("Prompt.lnk", Sys("cmd.exe")));
            Expect("Shortcut to a pinned app", "cmd.exe", "my tool.lnk", folderName, "charmap.exe", "notepad.exe");

            var saved = SettingsSerializer.Deserialize(SettingsSerializer.Serialize(current)).Layout.Find(apps.InstanceId)!.Settings["pins"]!
                .AsArray().Select(n => n!.GetValue<string>()).ToList();
            Require(saved.Count == 5 && saved.Any(p => p.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(p)), "The pins were not saved with a copy of the shortcut.");

            Change(s => { s.PinSets.Sets.Add(new() { Id = "work", Name = "Work" }); s.PinSets.ActiveId = "work"; });
            Expect("Empty set");
            Drop(new Point(zones.ActualWidth - 1, 5), Sys("charmap.exe"));
            Expect("Other set", "charmap.exe");
            Change(s => s.PinSets.ActiveId = "default");
            Expect("Default set", "cmd.exe", "my tool.lnk", folderName, "charmap.exe", "notepad.exe");

            Change(s => s.Bar.IsLocked = true);
            Require(Raise(DragDrop.DragOverEvent, At(0, 0.25), Sys("calc.exe")) == DragDropEffects.None && !marker.IsVisible
                && Raise(DragDrop.DropEvent, At(0, 0.25), Sys("calc.exe")) == DragDropEffects.None, "A locked bar accepted a file.");
            Console.WriteLine("PASS: marker, cancel, placement, already pinned, shortcuts, folders, persistence, pinned app sets, locked bar.");
            return 0;
        }
        finally
        {
            bar.Close();
            System.IO.Directory.Delete(desktop, true);
        }
    }
}
