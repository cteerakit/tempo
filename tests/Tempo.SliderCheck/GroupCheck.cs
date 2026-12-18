using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tempo.Core.Settings;

internal static partial class Program
{
    /// <summary>Checks the group widget's panel, drops, ordering and persistence without physical mouse input.</summary>
    private static int CheckGroup(Application app, Assembly assembly, object services, object settings, string[] args)
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Tempo;component/Widgets/WidgetTemplates.xaml") });
        void Require(bool value, string message) { if (!value) throw new Exception(message); }
        Type TypeOf(string name) => assembly.GetType("Tempo.App." + name, true)!;

        var current = (TempoSettings)settings.GetType().GetProperty("Current")!.GetValue(settings)!;
        var dataFolder = System.IO.Path.GetDirectoryName((string)settings.GetType().GetProperty("FilePath")!.GetValue(settings)!)!;
        var options = (JsonSerializerOptions)TypeOf("Widgets.WidgetJson").GetField("Options")!.GetValue(null)!;
        var groupSettingsType = TypeOf("Widgets.GroupSettings");
        string? saved = null;
        object Context(Action<object> save) => Activator.CreateInstance(TypeOf("Widgets.WidgetContext"), ["group-check", services, save])!;
        var groupType = TypeOf("Widgets.GroupWidget");
        object CreateGroup(string json, Action<object> save) =>
            Activator.CreateInstance(groupType, [Context(save), JsonSerializer.Deserialize(json, groupSettingsType, options)!])!;
        var group = CreateGroup("""{ "name": "Work" }""", s => saved = JsonSerializer.Serialize(s, groupSettingsType, options));
        groupType.GetMethod("Start")!.Invoke(group, null);
        IList Items(object g) => (IList)groupType.GetProperty("Items")!.GetValue(g)!;
        string[] Names(object g) => [.. Items(g).Cast<object>().Select(i => (string)i.GetType().GetProperty("Name")!.GetValue(i)!)];

        var appsSettings = Activator.CreateInstance(TypeOf("Widgets.AppsSettings"), true)!;
        var appsType = TypeOf("Widgets.AppsWidget");
        var apps = Activator.CreateInstance(appsType, [Context(_ => { }), appsSettings])!;
        var pins = (List<string>)appsSettings.GetType().GetProperty("Pins")!.GetValue(appsSettings)!;

        var host = new ContentControl { Content = group };
        var window = new Window { Content = host, Width = 300, Height = 86, Left = 300, Top = 500, ShowActivated = false };
        void Settle() { for (var i = 0; i < 12; i++) { Pump(); Thread.Sleep(30); } }
        void Snapshot(FrameworkElement element, string name)
        {
            var at = Array.IndexOf(args, "--screenshots");
            if (at < 0) return;
            var bitmap = new RenderTargetBitmap((int)(element.ActualWidth + 28) * 2, (int)(element.ActualHeight + 28) * 2, 192, 192, PixelFormats.Pbgra32);
            // Drawn through a brush, which ignores where the element sits in its window.
            var drawing = new DrawingVisual();
            using (var context = drawing.RenderOpen())
            {
                context.DrawRectangle(Brushes.DimGray, null, new Rect(0, 0, element.ActualWidth + 28, element.ActualHeight + 28));
                context.DrawRectangle(new VisualBrush(element) { Stretch = Stretch.None }, null, new Rect(0, 0, element.ActualWidth + 28, element.ActualHeight + 28));
            }
            bitmap.Render(drawing);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = System.IO.File.Create(System.IO.Path.Combine(args[at + 1], name));
            encoder.Save(file);
        }
        DragDropEffects Drop(FrameworkElement zone, Point point, params string[] files)
        {
            var ctor = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Single(c => c.GetParameters().Length == 5);
            var e = (DragEventArgs)ctor.Invoke([new DataObject(DataFormats.FileDrop, files), DragDropKeyStates.None,
                DragDropEffects.Copy | DragDropEffects.Link, zone, point]);
            e.RoutedEvent = DragDrop.DropEvent;
            zone.RaiseEvent(e);
            Settle();
            return e.Effects;
        }
        try
        {
            window.Show();
            Settle();
            var toggle = Descendants<ToggleButton>(host).Single();
            Snapshot(toggle, "group-button-empty.png");
            toggle.IsChecked = true;
            Settle();
            var popup = Descendants<Popup>(host).Single(p => p.IsOpen);
            var panel = (FrameworkElement)popup.Child;
            Snapshot(panel, "group-empty.png");
            Require(Descendants<TextBlock>(panel).Any(t => t.IsVisible && t.Text.StartsWith("Drag icons here")), "An empty group does not explain itself.");

            // Files dropped on the button, then at a position in the panel.
            var system = Environment.SystemDirectory;
            string notepad = System.IO.Path.Combine(system, "notepad.exe"), cmd = System.IO.Path.Combine(system, "cmd.exe");
            Require(Drop(toggle, new Point(5, 5), notepad, system) == DragDropEffects.Link, "The button refused dropped files.");
            Require(Items(group).Count == 2 && Names(group)[1].Equals("system32", StringComparison.OrdinalIgnoreCase), "Dropped files were not added: " + string.Join(", ", Names(group)));
            Require(!Descendants<TextBlock>(panel).Any(t => t.IsVisible && t.Text.StartsWith("Drag icons here")), "The empty hint is still shown.");
            var firstButton = Descendants<Button>(panel).First();
            Drop(panel, firstButton.TranslatePoint(new Point(2, 10), panel), cmd);
            Require(Items(group).Count == 3 && Descendants<Button>(panel).Count() == 3, "A drop on the panel was not added.");
            Require(((string)GetTarget(Items(group)[0]!)).EndsWith("cmd.exe", StringComparison.OrdinalIgnoreCase), "A drop before the first icon did not land there.");
            Drop(panel, new Point(290, panel.ActualHeight - 5), cmd);
            Require(Items(group).Count == 3 && GetTarget(Items(group)[2]!).EndsWith("cmd.exe", StringComparison.OrdinalIgnoreCase), "Dropping an icon again must move it, not duplicate it.");

            // A shortcut keeps working after the original is deleted.
            var shortcut = System.IO.Path.Combine(dataFolder, "..", $"tempo-group-{Guid.NewGuid():N}.url");
            System.IO.File.WriteAllText(shortcut, "[InternetShortcut]\r\nURL=https://example.com/\r\n");
            Drop(toggle, new Point(5, 5), shortcut);
            System.IO.File.Delete(shortcut);
            var kept = GetTarget(Items(group)[3]!);
            Require(System.IO.File.Exists(kept) && kept.StartsWith(dataFolder, StringComparison.OrdinalIgnoreCase), "The dropped shortcut was not preserved.");

            // An app dragged from the bar moves into the group; unpinned (running) apps have nothing to unpin.
            var explorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            pins.Add(explorer);
            var entry = Activator.CreateInstance(TypeOf("Widgets.AppEntry"), ["pin:explorer", apps])!;
            entry.GetType().GetProperty("Name")!.SetValue(entry, "Explorer");
            entry.GetType().GetProperty("Pin")!.SetValue(entry, TypeOf("Shell.PinnedApps").GetMethod("FromTarget")!.Invoke(null, [explorer]));
            TypeOf("Widgets.WidgetTemplates").GetMethod("DropAppInGroup", Hidden)!.Invoke(null, [entry, toggle, new Point()]);
            Settle();
            Require(Names(group).Last() == "Explorer" && pins.Count == 0, "Dragging a pinned app in must move it off the bar.");
            appsType.GetMethod("PinTarget")!.Invoke(apps, [explorer]);
            Require(pins.SequenceEqual([explorer]), "An icon could not be moved back to the bar.");
            Snapshot(toggle, "group-button.png");
            Snapshot(panel, "group.png");

            // Hit testing covers the button and the open panel.
            var findZone = TypeOf("Controls.IconDrag").GetMethod("FindZone")!;
            object? ZoneAt(FrameworkElement e) => findZone.Invoke(null, [e.PointToScreen(new Point(e.ActualWidth / 2, e.ActualHeight / 2))]);
            Require(ReferenceEquals(ZoneAt(panel), panel) && ReferenceEquals(ZoneAt(toggle), toggle), "Drop zones were not found under the pointer.");

            // A left press elsewhere may be the start of a drag, so only its release closes the panel.
            var watcher = TypeOf("Services.OutsideClickWatcher");
            var pointType = watcher.GetMethod("OnMouseUp", Hidden)!.GetParameters()[0].ParameterType;
            object At(Point p)
            {
                var point = Activator.CreateInstance(pointType)!;
                pointType.GetField("X")!.SetValue(point, (int)p.X);
                pointType.GetField("Y")!.SetValue(point, (int)p.Y);
                return point;
            }
            void Down(Point p, bool left) { watcher.GetMethod("OnMouseDown", Hidden)!.Invoke(null, [At(p), left]); Pump(); }
            void Up(Point p) { watcher.GetMethod("OnMouseUp", Hidden)!.Invoke(null, [At(p)]); Pump(); }
            var outside = new Point(-30000, -30000);
            Down(outside, true);
            Require(popup.IsOpen, "Pressing outside closed the panel before a drag could reach it.");
            Up(panel.PointToScreen(new Point(panel.ActualWidth / 2, 20)));
            Require(popup.IsOpen, "Dropping on the panel closed it.");
            Down(outside, true);
            Up(outside);
            Require(!popup.IsOpen, "Clicking outside did not close the panel.");
            toggle.IsChecked = true;
            Settle();
            Down(outside, false);
            Require(!popup.IsOpen, "Right-clicking outside did not close the panel.");

            // Locked bars refuse drops.
            var bar = services.GetType().GetProperty("Bar")!.GetValue(services)!;
            bar.GetType().GetProperty("IsLocked")!.SetValue(bar, true);
            var count = Items(group).Count;
            Require(Drop(toggle, new Point(5, 5), System.IO.Path.Combine(system, "calc.exe")) == DragDropEffects.None && Items(group).Count == count, "A locked bar accepted a drop.");
            bar.GetType().GetProperty("IsLocked")!.SetValue(bar, false);

            // Saved state restores the same icons; options edited in a stale window don't undo drops.
            var restored = CreateGroup(saved!, _ => { });
            Require(Names(restored).SequenceEqual(Names(group)) && (string)groupType.GetProperty("Title")!.GetValue(restored)! == "Work", "The group did not survive saving.");
            ((IDisposable)restored).Dispose();
            var registry = services.GetType().GetProperty("Widgets")!.GetValue(services)!;
            TypeOf("Widgets.BuiltInWidgets").GetMethod("RegisterAll")!.Invoke(null, [registry]);
            var descriptor = registry.GetType().GetMethod("Find")!.Invoke(registry, ["tempo.group"])!;
            var merged = (System.Text.Json.Nodes.JsonObject)descriptor.GetType().GetMethod("WriteEditedSettings")!.Invoke(descriptor,
                [JsonSerializer.Deserialize("""{ "name": "Renamed" }""", groupSettingsType, options)!, System.Text.Json.Nodes.JsonNode.Parse(saved!)!.AsObject()])!;
            Require((string)merged["name"]! == "Renamed" && merged["apps"]!.AsArray().Count == count, "Renaming dropped the group's icons.");

            groupType.GetMethod("Remove")!.Invoke(group, [Items(group)[0]]);
            Require(Items(group).Count == count - 1, "An icon could not be removed.");
            Console.WriteLine("PASS: empty hint, file drops, drop position, no duplicates, preserved shortcuts, moving apps in and out, hit testing, close on release, lock, persistence, rename, removal.");
            return 0;
        }
        finally
        {
            ((IDisposable)group).Dispose();
            ((IDisposable)apps).Dispose();
            window.Close();
        }

        static string GetTarget(object item)
        {
            var pin = item.GetType().GetProperty("App")!.GetValue(item)!;
            return (string)pin.GetType().GetProperty("Id")!.GetValue(pin)!;
        }
    }
}
