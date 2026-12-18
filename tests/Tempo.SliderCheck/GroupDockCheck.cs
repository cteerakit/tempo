using System.Collections;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Tempo.Core.Layout;
using Tempo.Core.Settings;

internal static partial class Program
{
    /// <summary>Checks dragging a group between the pinned apps and back out, on a real bar without physical mouse input.</summary>
    private static int CheckGroupDock(Application app, Assembly assembly, object services, object settings)
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        void Require(bool value, string message) { if (!value) throw new Exception(message); }
        var current = (TempoSettings)settings.GetType().GetProperty("Current")!.GetValue(settings)!;
        string[] pins = [.. new[] { "notepad.exe", "cmd.exe", "charmap.exe" }.Select(f => System.IO.Path.Combine(Environment.SystemDirectory, f))];
        current.Layout = new LayoutSettings();
        var apps = current.Layout.Add(WidgetTypes.Apps, WidgetZone.Center, settings: new JsonObject
        {
            ["showTaskbarPins"] = false,
            ["pins"] = new JsonArray([.. pins.Select(p => (JsonNode)p)]),
        });
        var left = current.Layout.Add(WidgetTypes.Spacer, WidgetZone.Left);
        var group = current.Layout.Add(WidgetTypes.Group, WidgetZone.Left);
        var last = current.Layout.Add(WidgetTypes.Separator, WidgetZone.Left);
        current.Bar.ReserveSpaceInPill = false;
        current.Bar.Mode = BarMode.Pill;
        current.Appearance.Backdrop = BackdropKind.None;
        assembly.GetType("Tempo.App.Widgets.BuiltInWidgets", true)!.GetMethod("RegisterAll")!.Invoke(null,
            [services.GetType().GetProperty("Widgets")!.GetValue(services)]);
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Tempo;component/Widgets/WidgetTemplates.xaml") });
        var bar = (Window)Activator.CreateInstance(assembly.GetType("Tempo.App.Bar.BarWindow", true)!, [services])!;
        void Settle() { for (var i = 0; i < 12; i++) { Pump(); Thread.Sleep(25); } }
        object? Call(string name, params object?[] args) => bar.GetType().GetMethod(name, Hidden)!.Invoke(bar, args);
        object Read(object from, string name) => from.GetType().GetProperty(name)!.GetValue(from)!;
        try
        {
            bar.Show();
            Settle();
            var zones = (Grid)bar.FindName("Zones");
            var center = (ItemsControl)bar.FindName("CenterZone");
            var leftZone = (ItemsControl)bar.FindName("LeftZone");
            IList Entries() => (IList)Read(center.Items[0]!, "Entries");
            ItemsControl List() => Descendants<ItemsControl>((DependencyObject)center.ItemContainerGenerator.ContainerFromIndex(0)).First();
            string[] Keys() => [.. Entries().Cast<object>().Select(e => (string)Read(e, "Key"))];
            var key = "group:" + group.InstanceId;
            string Pin(int i) => "pin:" + pins[i].ToLowerInvariant();
            Point After(int entry)
            {
                var item = (FrameworkElement)List().ItemContainerGenerator.ContainerFromIndex(entry);
                return item.TranslatePoint(new Point(item.ActualWidth * 0.75, item.ActualHeight / 2), zones);
            }
            void Begin()
            {
                var widget = Descendants<ToggleButton>(zones).Select(t => t.DataContext).First(c => c.GetType().Name == "GroupWidget");
                widget.GetType().GetProperty("IsDragging")!.SetValue(widget, true);
                bar.GetType().GetField("_draggedWidget", Hidden)!.SetValue(bar, widget);
                bar.GetType().GetField("_widgetPressOffset", Hidden)!.SetValue(bar, 10d);
            }
            void Over(Point p) { Call("PreviewWidgetDrag", p); Pump(); }
            void Drop(Point p)
            {
                var ctor = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Single(c => c.GetParameters().Length == 5);
                var e = (DragEventArgs)ctor.Invoke([new DataObject("Tempo.BarWidget", group.InstanceId), DragDropKeyStates.LeftMouseButton, DragDropEffects.Move, zones, p]);
                e.RoutedEvent = DragDrop.DropEvent;
                zones.RaiseEvent(e);
                Call("FinishWidgetDrag");
                Settle();
                Require(e.Effects == DragDropEffects.Move, "The drop was refused.");
            }
            int Shown() => Descendants<ToggleButton>(zones).Count(t => t.IsVisible && t.DataContext.GetType().Name == "GroupWidget");

            Require(Keys().Take(3).SequenceEqual([Pin(0), Pin(1), Pin(2)]) && leftZone.Items.Count == 3, "Unexpected starting layout: " + string.Join(", ", Keys()));

            // Preview, then cancel.
            Begin();
            Over(After(0));
            Require(Keys().Take(4).SequenceEqual([Pin(0), key, Pin(1), Pin(2)]), "The group did not slot in after the first pin: " + string.Join(", ", Keys()));
            Require(Shown() == 1 && leftZone.Items.Count == 2, "The group is shown twice while dragging.");
            Call("FinishWidgetDrag");
            Settle();
            Require(!Keys().Contains(key) && leftZone.Items.Count == 3 && Shown() == 1, "Cancelling did not put the group back.");

            // Drop between pins, move it, and survive refreshes.
            Begin();
            Over(After(0));
            Drop(After(1));
            Require(Keys().Take(4).SequenceEqual([Pin(0), key, Pin(1), Pin(2)]) && Shown() == 1 && leftZone.Items.Count == 2, "The group was not kept between the pins: " + string.Join(", ", Keys()));
            Begin();
            Drop(After(2));
            for (var i = 0; i < 50; i++) { Pump(); Thread.Sleep(25); }
            Require(Keys().Take(4).SequenceEqual([Pin(0), Pin(1), key, Pin(2)]), "The group did not move past the second pin: " + string.Join(", ", Keys()));
            var saved = SettingsSerializer.Deserialize(SettingsSerializer.Serialize(current)).Layout.Find(apps.InstanceId)!.Settings;
            Require(saved["groups"]!.AsArray().Single()!.GetValue<string>() == group.InstanceId
                && saved["order"]!.AsArray().Select(n => n!.GetValue<string>()).Take(4).SequenceEqual([Pin(0), Pin(1), key, Pin(2)]), "The position was not saved.");

            // It stays a working group with its own button and panel, and only its middle accepts a dragged app.
            var toggle = Descendants<ToggleButton>(List()).Single(t => t.DataContext.GetType().Name == "GroupWidget");
            toggle.IsChecked = true;
            Settle();
            Require(Descendants<Popup>(List()).Any(p => p.IsOpen), "The group's panel does not open among the pins.");
            toggle.IsChecked = false;
            var findZone = assembly.GetType("Tempo.App.Controls.IconDrag", true)!.GetMethod("FindZone")!;
            object? ZoneAt(double part) => findZone.Invoke(null, [toggle.PointToScreen(new Point(toggle.ActualWidth * part, toggle.ActualHeight / 2))]);
            Require(ReferenceEquals(ZoneAt(0.5), toggle) && ReferenceEquals(ZoneAt(0.1), List()), "Dropping in and reordering around the group are not told apart.");

            // A second bar starts with the same arrangement; changing the group's settings keeps its place.
            settings.GetType().GetMethod("Update")!.Invoke(settings, [(Action<TempoSettings>)(s => s.Layout.Find(group.InstanceId)!.Settings["name"] = "Renamed")]);
            Settle();
            Require(Keys().Take(4).SequenceEqual([Pin(0), Pin(1), key, Pin(2)])
                && (string)Read(Descendants<ToggleButton>(List()).Single(t => t.DataContext.GetType().Name == "GroupWidget").DataContext, "Title") == "Renamed", "Renaming the group lost its place.");

            // Like a pinned app, it belongs to the set it was placed in.
            void Change(Action<TempoSettings> change)
            {
                settings.GetType().GetMethod("Update")!.Invoke(settings, [change]);
                Settle();
            }
            void Activate(string id) => Change(s => s.PinSets.ActiveId = id);
            Change(s => { s.PinSets.Sets.Add(new() { Id = "work", Name = "Work" }); s.PinSets.ActiveId = "work"; });
            Require(!Keys().Contains(key) && Shown() == 0 && leftZone.Items.Count == 2, "The group is still shown in another set.");
            Activate("default");
            Require(Keys().Take(4).SequenceEqual([Pin(0), Pin(1), key, Pin(2)]) && Shown() == 1, "The group did not return with its set.");

            // Back out to its zone, before the last widget.
            Begin();
            var separator = (FrameworkElement)leftZone.ItemContainerGenerator.ContainerFromIndex(1);
            Drop(separator.TranslatePoint(new Point(1, 10), zones));
            Require(!Keys().Contains(key) && Shown() == 1, "The group did not leave the pinned apps.");
            Require(current.Layout.Left.Select(w => w.InstanceId).SequenceEqual([left.InstanceId, group.InstanceId, last.InstanceId]), "The group did not land where it was dropped.");
            Require(current.Layout.Find(apps.InstanceId)!.Settings["groups"]!.AsArray().Count == 0, "The Apps widget still claims the group.");

            // On its own it shows in every set; placed in another set, it stays out of the default one.
            Activate("work");
            Require(Shown() == 1 && leftZone.Items.Count == 3, "A group on its own must show in every set.");
            Change(s => s.Layout.Find(apps.InstanceId)!.Settings["pinSets"] = new JsonObject { ["work"] = new JsonObject { ["pins"] = new JsonArray(pins[0]) } });
            Begin();
            Drop(After(0));
            Require(Keys().Take(2).SequenceEqual([Pin(0), key]) && Shown() == 1, "The group was not placed in the second set: " + string.Join(", ", Keys()));
            Activate("default");
            Require(!Keys().Contains(key) && Shown() == 0, "A group placed in the second set shows in the default one.");
            Change(s => s.PinSets.Sets.RemoveAll(x => x.Id == "work"));
            Require(Shown() == 1 && leftZone.Items.Count == 3, "Deleting a set lost its group.");

            // Removing a group that sits among the pins.
            Begin();
            Drop(After(0));
            settings.GetType().GetMethod("Update")!.Invoke(settings, [(Action<TempoSettings>)(s => s.Layout.Remove(group.InstanceId))]);
            Settle();
            Require(!Keys().Contains(key) && Shown() == 0, "A removed group is still shown.");
            Console.WriteLine("PASS: preview, cancel, drop between pins, move, persistence, panel, drop versus reorder, rename, pinned app sets, back to a zone, set deletion, removal.");
            return 0;
        }
        finally { bar.Close(); }
    }
}
