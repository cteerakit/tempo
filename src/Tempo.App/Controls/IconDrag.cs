using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using Tempo.App.Widgets;
using static Tempo.App.Interop.NativeMethods;

namespace Tempo.App.Controls;

/// <summary>
/// Carries an icon between the Apps widget and groups. The element being dragged keeps mouse capture; this
/// finds what is under the pointer, including in other popups and bars, and draws the icon there.
/// </summary>
internal static class IconDrag
{
    private static readonly HashSet<FrameworkElement> Zones = [];
    private static Popup? _ghost;
    private static Image? _ghostImage;
    private static GroupWidget? _highlighted;

    /// <summary>Marks an element that icons can be dropped on; its data context is the widget that receives them.</summary>
    public static readonly DependencyProperty IsDropZoneProperty = DependencyProperty.RegisterAttached(
        "IsDropZone", typeof(bool), typeof(IconDrag), new PropertyMetadata(false, OnIsDropZoneChanged));

    public static bool GetIsDropZone(DependencyObject d) => (bool)d.GetValue(IsDropZoneProperty);

    public static void SetIsDropZone(DependencyObject d, bool value) => d.SetValue(IsDropZoneProperty, value);

    private static void OnIsDropZoneChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element || e.NewValue is not true)
            return;
        element.Loaded += (_, _) => Zones.Add(element);
        element.Unloaded += (_, _) =>
        {
            if (!element.IsLoaded)
                Zones.Remove(element);
        };
    }

    public static bool HasGroups => Zones.Any(z => z.DataContext is GroupWidget);

    public static FrameworkElement? FindZone(Point screen) => Zones.Where(zone =>
    {
        if (!zone.IsVisible || PresentationSource.FromVisual(zone) is null)
            return false;
        var point = zone.PointFromScreen(screen);
        // Among the apps, only the middle of a group takes a drop, so icons can still be dragged past it.
        var edge = Zones.Any(outer => outer != zone && outer.IsAncestorOf(zone)) ? zone.ActualWidth / 4 : 0;
        return point.X >= edge && point.Y >= 0 && point.X < zone.ActualWidth - edge && point.Y < zone.ActualHeight;
    }).OrderBy(zone => zone.DataContext is GroupWidget ? 0 : 1).FirstOrDefault();

    /// <summary>Shows the icon at the pointer and highlights the group it would land in.</summary>
    public static void Show(Point screen, ImageSource? icon, double size, GroupWidget? target)
    {
        Highlight(target);
        if (_ghost is null)
        {
            _ghostImage = new Image { Opacity = 0.85 };
            _ghost = new Popup
            {
                Child = _ghostImage,
                AllowsTransparency = true,
                IsHitTestVisible = false,
                Placement = PlacementMode.AbsolutePoint,
            };
        }
        _ghostImage!.Source = icon;
        _ghostImage.Width = _ghostImage.Height = size;
        _ghost.IsOpen = true;
        if (PresentationSource.FromVisual(_ghostImage) is not HwndSource source)
            return;

        // Positioned in pixels: popup offsets are ambiguous across monitors with different scaling. The window
        // is click-through so that looking up the window under the pointer never finds the icon itself.
        var style = GetWindowLongPtr(source.Handle, GWL_EXSTYLE);
        if ((style & WS_EX_TRANSPARENT) == 0)
            SetWindowLongPtr(source.Handle, GWL_EXSTYLE, style | WS_EX_TRANSPARENT);
        var half = size * source.CompositionTarget.TransformToDevice.M11 / 2;
        SetWindowPos(source.Handle, HWND_TOPMOST, (int)(screen.X - half), (int)(screen.Y - half), 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public static void Hide()
    {
        Highlight(null);
        if (_ghost is not null)
            _ghost.IsOpen = false;
    }

    /// <summary>The effect to report for dropped files. They stay where they are, so ask for a link; some sources only offer a copy.</summary>
    public static DragDropEffects FileEffect(DragEventArgs e) =>
        e.AllowedEffects.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : e.AllowedEffects & DragDropEffects.Copy;

    public static void Highlight(GroupWidget? target)
    {
        if (_highlighted == target)
            return;
        if (_highlighted is not null)
            _highlighted.IsDropTarget = false;
        _highlighted = target;
        if (target is not null)
            target.IsDropTarget = true;
    }
}
