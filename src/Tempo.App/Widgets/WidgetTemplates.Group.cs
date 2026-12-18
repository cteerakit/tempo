using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Tempo.App.Controls;

namespace Tempo.App.Widgets;

public partial class WidgetTemplates
{
    // ───────────── Groups: drag icons in, out and around ─────────────

    private GroupEntry? _pressedItem;
    private Point _itemPressPoint;
    private bool _draggingItem;

    /// <summary>Where a drop lands in a group: after every icon the pointer is past, reading left to right, top to bottom.</summary>
    private static int GroupIndexAt(FrameworkElement zone, Point screen, GroupEntry? dragged = null)
    {
        if (zone.DataContext is not GroupWidget group)
            return 0;
        // The button on the bar has no positions to aim for.
        if (zone is ButtonBase || FindItemsHost(zone) is not { } host)
            return group.Items.Count;

        var point = host.PointFromScreen(screen);
        var index = 0;
        foreach (var item in group.Items)
        {
            if (item == dragged || host.ItemContainerGenerator.ContainerFromItem(item) is not FrameworkElement container)
                continue;
            var origin = container.TranslatePoint(new Point(), host);
            if (origin.Y + container.ActualHeight <= point.Y
                || (origin.Y <= point.Y && origin.X + container.ActualWidth / 2 < point.X))
                index++;
        }
        return index;
    }

    private static ItemsControl? FindItemsHost(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if ((child as ItemsControl ?? FindItemsHost(child)) is { } host)
                return host;
        }
        return null;
    }

    /// <summary>Moves an app dropped from the Apps widget into a group. A pinned app gives up its place on the bar.</summary>
    private static void DropAppInGroup(AppEntry entry, FrameworkElement zone, Point screen)
    {
        if (zone.DataContext is not GroupWidget group || (entry.Pin?.Id ?? entry.PinTarget) is not { } target)
            return;
        if (group.Add(target, entry.Name, GroupIndexAt(zone, screen)) && entry.IsPinned)
            entry.Owner.UnpinCommand.Execute(entry);
    }

    private void Group_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _pressedItem = (e.OriginalSource as FrameworkElement)?.DataContext as GroupEntry;
        _itemPressPoint = e.GetPosition((IInputElement)sender);
        _draggingItem = false;
    }

    private void Group_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_pressedItem is not { } item || e.LeftButton != MouseButtonState.Pressed)
            return;
        var host = (ItemsControl)sender;
        if (item.Owner.Bar.IsLocked)
        {
            FinishItemDrag(host);
            return;
        }

        var position = e.GetPosition(host);
        if (!_draggingItem)
        {
            var delta = position - _itemPressPoint;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            _draggingItem = true;
            item.IsDragging = true;
            host.CaptureMouse(); // the button loses its press, so the drag can't click it
        }

        var screen = host.PointToScreen(position);
        var zone = IconDrag.FindZone(screen);
        var group = zone?.DataContext as GroupWidget;
        if (group == item.Owner && zone is not ButtonBase)
        {
            var from = group.Items.IndexOf(item);
            var to = GroupIndexAt(zone!, screen, item);
            if (from >= 0 && from != to)
                group.Items.Move(from, to);
        }
        IconDrag.Show(screen, item.Icon, GroupWidget.PanelIconSize, group == item.Owner ? null : group);
        e.Handled = true;
    }

    private void Group_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var host = (ItemsControl)sender;
        var item = _draggingItem ? _pressedItem : null;
        var screen = host.PointToScreen(e.GetPosition(host));
        FinishItemDrag(host);
        if (item is null)
            return;
        e.Handled = true;

        var zone = IconDrag.FindZone(screen);
        if (zone?.DataContext is GroupWidget group && group != item.Owner)
        {
            if (group.Add(item.App.Id, item.Name, GroupIndexAt(zone, screen)))
                item.Owner.Remove(item);
        }
        else if (zone?.DataContext is AppsWidget apps)
        {
            apps.PinTarget(item.App.Id);
            item.Owner.Remove(item);
        }
    }

    private void Group_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_draggingItem && Mouse.Captured != sender)
            FinishItemDrag((ItemsControl)sender);
    }

    private void FinishItemDrag(ItemsControl host)
    {
        var item = _draggingItem ? _pressedItem : null;
        _pressedItem = null;
        _draggingItem = false;
        if (item is null)
            return;
        IconDrag.Hide();
        host.ReleaseMouseCapture();
        item.IsDragging = false;
        if (!item.Owner.Items.Select(i => i.App.Id).SequenceEqual(item.Owner.Settings.Apps.Select(a => a.Target)))
            item.Owner.Save();
    }

    // Files and shortcuts from File Explorer, the desktop and other apps arrive by OLE drag and drop.

    private static bool CanDropFiles(object sender, DragEventArgs e) =>
        sender is FrameworkElement { DataContext: GroupWidget { Bar.IsLocked: false } } && e.Data.GetDataPresent(DataFormats.FileDrop);

    private void Group_DragOver(object sender, DragEventArgs e)
    {
        // A widget being rearranged on the bar passes over the button; leave that to the bar.
        if (sender is ButtonBase && !e.Data.GetDataPresent(DataFormats.FileDrop))
            return;
        var accepted = CanDropFiles(sender, e);
        // The file stays where it is, so ask for a link; some sources only offer a copy.
        e.Effects = !accepted ? DragDropEffects.None
            : e.AllowedEffects.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link
            : e.AllowedEffects & DragDropEffects.Copy;
        IconDrag.Highlight(accepted ? (GroupWidget)((FrameworkElement)sender).DataContext : null);
        e.Handled = true;
    }

    private void Group_DragLeave(object sender, DragEventArgs e) => IconDrag.Highlight(null);

    private void Group_Drop(object sender, DragEventArgs e)
    {
        Group_DragOver(sender, e);
        IconDrag.Highlight(null);
        if (!CanDropFiles(sender, e) || e.Data.GetData(DataFormats.FileDrop) is not string[] files)
            return;
        var zone = (FrameworkElement)sender;
        var group = (GroupWidget)zone.DataContext;
        var index = GroupIndexAt(zone, zone.PointToScreen(e.GetPosition(zone)));
        foreach (var file in files)
        {
            var count = group.Items.Count;
            if (group.Add(file, null, index) && group.Items.Count > count)
                index++;
        }
    }
}
