using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Tempo.Core.Layout;
using Tempo.App.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Tempo.App.Interop;
using Tempo.App.Shell;
using Tempo.App.Widgets;
using Tempo.Core.Settings;
using static Tempo.App.Interop.NativeMethods;

namespace Tempo.App.Bar;

/// <summary>
/// The bar itself: a borderless, never-activated, topmost tool window registered as a shell app bar.
/// Placement is done in physical pixels against the chosen monitor.
/// </summary>
internal partial class BarWindow : Window
{
    private readonly AppServices _services;
    private readonly string? _monitor;
    private readonly BarViewModel _viewModel;
    private readonly uint _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");
    private nint _hwnd;
    private BarGlass? _glass;
    private AppBarService? _appBar;
    private bool _placementQueued;
    private bool _hiddenForFullscreen;
    private bool _shellReportsFullscreen;
    private readonly DispatcherTimer _fullscreenCheck = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _placementDeferred;
    private bool _syncingZOrder;

    public BarWindow(AppServices services) : this(services, null) { }

    public BarWindow(AppServices services, string? monitor)
    {
        _services = services;
        _monitor = monitor;
        _viewModel = new BarViewModel(services);
        DataContext = _viewModel;
        InitializeComponent();

        SourceInitialized += OnSourceInitialized;
        SizeChanged += (_, _) => QueuePlacement();
        DpiChanged += (_, _) => QueuePlacement();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) _glass?.Hide();
            else QueuePlacement();
        };
        _fullscreenCheck.Tick += (_, _) => UpdateFullscreen();
        Closed += OnClosed;
    }

    private TempoSettings Settings => _services.Settings.Current;

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(_hwnd);
        source.CompositionTarget.BackgroundColor = Colors.Transparent;
        source.AddHook(WndProc);
        WindowEffects.MakeToolbarWindow(_hwnd);

        _appBar = new AppBarService(_hwnd);
        _appBar.PositionChanged += QueuePlacement;
        _appBar.FullscreenChanged += OnFullscreenChanged;

        _services.Settings.Changed += ApplySettings;
        _services.Theme.Changed += ApplyTheme;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        InputManager.Current.PostProcessInput += OnPostProcessInput;

        ApplySettings();
    }

    private void ApplySettings()
    {
        if (_hwnd == 0)
            return;
        _services.Bar.Scale = Monitors.Find(_monitor ?? Settings.Bar.Monitor).Scale;
        _services.Bar.Edge = Settings.Bar.Edge;
        _services.Bar.IsLocked = Settings.Bar.IsLocked;
        var metrics = Settings.Bar.Metrics;
        _services.Bar.IconSize = metrics.IconSize;
        _services.Bar.GlyphSize = metrics.GlyphSize;
        Application.Current.Resources["Bar.GlyphSize"] = metrics.GlyphSize;
        Application.Current.Resources["Bar.SmallGlyphSize"] = metrics.GlyphSize - 2;
        _viewModel.Reconcile(Settings.Layout);
        _services.Theme.Apply(Settings.Appearance); // raises Theme.Changed → ApplyTheme → placement
    }

    private const string WidgetDragFormat = "Tempo.BarWidget";
    private Point _widgetPressPoint;
    private FrameworkElement? _pressedWidget;
    private GroupWidget? _pressedGroup;
    private AppsWidget? _dockTarget;
    private WidgetViewModelBase? _draggedWidget;
    private double _widgetPressOffset;
    private FrameworkElement? _draggedWidgetContainer;

    private void Widget_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _pressedWidget = null;
        _pressedGroup = null;
        if (Settings.Bar.IsLocked)
            return;

        // Individual app icons keep their own reorder gesture. A group among them moves as a widget, so it can leave.
        GroupWidget? group = null;
        FrameworkElement? groupElement = null;
        var element = e.OriginalSource as DependencyObject;
        for (; element is not null && element != sender;
             element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            if (element is FrameworkElement { DataContext: GroupWidget found } part)
                (group, groupElement) = (found, part);
            else if ((group is null && element is FrameworkElement { DataContext: AppEntry }) || element is Thumb or Slider)
                return;
        }
        // Flyouts are separate windows whose events still arrive here; dragging inside one must not move the widget.
        if (element is null)
            return;

        _widgetPressPoint = e.GetPosition(this);
        _pressedWidget = (FrameworkElement)sender;
        _pressedGroup = group;
        _widgetPressOffset = e.GetPosition(groupElement ?? _pressedWidget).X;
    }

    private void Widget_MouseUp(object sender, MouseButtonEventArgs e) => _pressedWidget = null;

    private void Widget_MouseMove(object sender, MouseEventArgs e)
    {
        if (_pressedWidget != sender || sender is not FrameworkElement { DataContext: WidgetViewModelBase widget } surface)
            return;
        if (Settings.Bar.IsLocked || e.LeftButton != MouseButtonState.Pressed)
        {
            _pressedWidget = null;
            return;
        }
        var delta = e.GetPosition(this) - _widgetPressPoint;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        _pressedWidget = null;
        widget = _pressedGroup ?? widget;
        if (widget is GroupWidget)
            widget.IsFlyoutOpen = false; // it wouldn't follow the button
        // Take capture away from the pressed button so releasing a drag cannot click it.
        surface.CaptureMouse();
        _draggedWidget = widget;
        widget.IsDragging = true;
        e.Handled = true;
        try
        {
            DragDrop.DoDragDrop(surface, new DataObject(WidgetDragFormat, widget.InstanceId), DragDropEffects.Move);
        }
        finally
        {
            surface.ReleaseMouseCapture();
            FinishWidgetDrag();
        }
    }

    private void FinishWidgetDrag()
    {
        if (_draggedWidget is { } widget)
            widget.IsDragging = false;
        _draggedWidget = null;
        if (_draggedWidgetContainer is { } container)
        {
            container.IsHitTestVisible = true;
            Panel.SetZIndex(container, 0);
            if (container.RenderTransform is TranslateTransform transform)
                AppsPanel.Settle(transform);
        }
        _draggedWidgetContainer = null;
        _dockTarget = null;
        foreach (var host in new[] { LeftZone, CenterZone, RightZone })
            Panel.SetZIndex(host, 0);
        _viewModel.Reconcile(Settings.Layout);
    }

    private bool CanDropWidget(DragEventArgs e) => !Settings.Bar.IsLocked &&
        e.Data.GetData(WidgetDragFormat) is string id && Settings.Layout.Find(id) is not null;

    private (WidgetZone Zone, ItemsControl Host, int Index) WidgetDropTarget(Point position)
    {
        var centerStart = LeftColumn.ActualWidth;
        var rightStart = centerStart + Zones.ColumnDefinitions[1].ActualWidth;
        var zone = position.X < centerStart ? WidgetZone.Left : position.X < rightStart ? WidgetZone.Center : WidgetZone.Right;
        var host = zone == WidgetZone.Left ? LeftZone : zone == WidgetZone.Center ? CenterZone : RightZone;
        var index = host.Items.Count;
        for (var i = 0; i < host.Items.Count; i++)
        {
            if (host.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement { IsVisible: true } container)
            {
                var transform = (container.RenderTransform as TranslateTransform)?.X ?? 0;
                var center = container.TranslatePoint(new Point(container.ActualWidth / 2, 0), Zones).X - transform;
                if (position.X < center)
                {
                    index = i;
                    break;
                }
            }
        }
        return (zone, host, index);
    }

    /// <summary>The Apps widget under the pointer, and how many of its entries other than the group are left of it.</summary>
    private (AppsWidget Apps, ItemsControl List, int Index)? DockTarget(GroupWidget group, Point position)
    {
        foreach (var host in new[] { LeftZone, CenterZone, RightZone })
        {
            foreach (var apps in host.Items.OfType<AppsWidget>())
            {
                if (host.ItemContainerGenerator.ContainerFromItem(apps) is not FrameworkElement { IsVisible: true } container
                    || FindList(container) is not { } list)
                    continue;
                var left = SlotLeft(container);
                if (position.X < left || position.X >= left + container.ActualWidth)
                    continue;
                var index = 0;
                foreach (var entry in apps.Entries)
                    if (entry is not GroupSlot slot || slot.Group != group)
                        if (list.ItemContainerGenerator.ContainerFromItem(entry) is FrameworkElement item
                            && position.X > SlotLeft(item) + item.ActualWidth / 2)
                            index++;
                return (apps, list, index);
            }
        }
        return null;
    }

    /// <summary>Where an element sits in the bar, ignoring any slide animation in progress.</summary>
    private double SlotLeft(FrameworkElement element) =>
        element.TranslatePoint(new Point(), Zones).X - ((element.RenderTransform as TranslateTransform)?.X ?? 0);

    private static ItemsControl? FindList(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if ((child as ItemsControl ?? FindList(child)) is { } list)
                return list;
        }
        return null;
    }

    /// <summary>
    /// The Apps widget nearest to files dragged over the bar, the position among its pinned entries they would
    /// take, and where to mark it. Null when the files can't be pinned here.
    /// </summary>
    private (AppsWidget Apps, int Index, double MarkerX)? PinDropTarget(DragEventArgs e)
    {
        var position = e.GetPosition(Zones);
        // Flyouts are separate windows whose events still arrive here.
        if (Settings.Bar.IsLocked || !e.Data.GetDataPresent(DataFormats.FileDrop) || IconDrag.FileEffect(e) == DragDropEffects.None
            || position.Y < 0 || position.Y > Zones.ActualHeight)
            return null;

        (AppsWidget Apps, int Index, double MarkerX)? nearest = null;
        var nearestDistance = double.MaxValue;
        foreach (var host in new[] { LeftZone, CenterZone, RightZone })
        {
            foreach (var apps in host.Items.OfType<AppsWidget>())
            {
                if (host.ItemContainerGenerator.ContainerFromItem(apps) is not FrameworkElement { IsVisible: true } container
                    || FindList(container) is not { } list)
                    continue;
                var left = SlotLeft(container);
                var distance = Math.Max(0, Math.Max(left - position.X, position.X - (left + container.ActualWidth)));
                if (distance >= nearestDistance)
                    continue;
                nearestDistance = distance;
                var index = 0;
                var marker = left;
                foreach (var entry in apps.Entries.Where(x => x.IsPinned))
                {
                    if (list.ItemContainerGenerator.ContainerFromItem(entry) is not FrameworkElement item
                        || position.X <= SlotLeft(item) + item.ActualWidth / 2)
                        break;
                    index++;
                    marker = SlotLeft(item) + item.ActualWidth;
                }
                nearest = (apps, index, marker);
            }
        }
        return nearest;
    }

    private void PreviewWidgetDrag(Point position)
    {
        if (_draggedWidget is not { } widget || Settings.Bar.IsLocked)
            return;
        var target = WidgetDropTarget(position);
        var list = target.Host;
        object item = widget;
        _dockTarget = null;
        if (widget is GroupWidget group && DockTarget(group, position) is { } dock)
        {
            _dockTarget = dock.Apps;
            list = dock.List;
            item = _viewModel.PreviewDock(group, dock.Apps, dock.Index);
        }
        else
        {
            _viewModel.PreviewMove(widget, target.Zone, target.Index);
        }
        Zones.UpdateLayout();
        if (list.ItemContainerGenerator.ContainerFromItem(item) is not FrameworkElement container)
            return;
        if (_draggedWidgetContainer is { } previous && previous != container)
        {
            previous.IsHitTestVisible = true;
            Panel.SetZIndex(previous, 0);
        }
        _draggedWidgetContainer = container;
        container.IsHitTestVisible = false;
        Panel.SetZIndex(container, 1);
        foreach (var host in new[] { LeftZone, CenterZone, RightZone })
            Panel.SetZIndex(host, host == target.Host ? 1 : 0);
        if (container.RenderTransform is not TranslateTransform transform)
            container.RenderTransform = transform = new TranslateTransform();
        var slot = container.TranslatePoint(new Point(), Zones).X - transform.X;
        transform.BeginAnimation(TranslateTransform.XProperty, null);
        transform.X = Math.Clamp(position.X - _widgetPressOffset, 0, Math.Max(0, Zones.ActualWidth - container.ActualWidth)) - slot;
    }

    private void Zones_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        PinMarker.Visibility = Visibility.Collapsed;
        if (CanDropWidget(e))
        {
            e.Effects = DragDropEffects.Move;
            PreviewWidgetDrag(e.GetPosition(Zones));
        }
        else if (PinDropTarget(e) is { } pin)
        {
            e.Effects = IconDrag.FileEffect(e);
            PinMarkerOffset.X = Math.Clamp(pin.MarkerX - PinMarker.Width / 2, 0, Math.Max(0, Zones.ActualWidth - PinMarker.Width));
            PinMarker.Visibility = Visibility.Visible;
        }
    }

    private void Zones_DragLeave(object sender, DragEventArgs e) => PinMarker.Visibility = Visibility.Collapsed;

    private void Zones_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        PinMarker.Visibility = Visibility.Collapsed;
        if (PinDropTarget(e) is { } pin && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            pin.Apps.PinFiles(files, pin.Index);
            e.Effects = IconDrag.FileEffect(e);
            return;
        }
        if (!CanDropWidget(e))
            return;

        var position = e.GetPosition(Zones);
        var target = WidgetDropTarget(position);
        var index = target.Index;
        var zone = target.Zone;
        var id = (string)e.Data.GetData(WidgetDragFormat);
        if (_draggedWidget is { } widget)
        {
            PreviewWidgetDrag(position);
            if (widget is GroupWidget docked && _dockTarget is { } apps)
            {
                _viewModel.CommitDock(docked, apps);
                e.Effects = DragDropEffects.Move;
                return;
            }
            var host = new[] { LeftZone, CenterZone, RightZone }.Single(h => h.Items.Contains(widget));
            zone = host == LeftZone ? WidgetZone.Left : host == CenterZone ? WidgetZone.Center : WidgetZone.Right;
            // The saved zone can hold widgets that aren't shown in it (groups among the apps), so go by the next one that is.
            var next = host.Items.OfType<WidgetViewModelBase>().SkipWhile(w => w != widget).Skip(1).FirstOrDefault();
            index = next is null ? Settings.Layout.GetZone(zone).Count
                : Settings.Layout.GetZone(zone).FindIndex(w => w.InstanceId == next.InstanceId);
            if (widget is GroupWidget undocked)
                _viewModel.CommitDock(undocked, null);
        }
        _services.Settings.Update(s =>
        {
            if (!s.Bar.IsLocked)
                s.Layout.Move(id, zone, index);
        });
        e.Effects = DragDropEffects.Move;
    }

    private void Root_ContextMenuOpening(object sender, System.Windows.Controls.ContextMenuEventArgs e)
    {
        LockBarMenuItem.Header = Settings.Bar.IsLocked ? "Unlock bar" : "Lock bar";
        LockBarMenuItem.Tag = Settings.Bar.IsLocked ? "\uE785" : "\uE72E";
        TaskbarMenuItem.Header = _services.Taskbar.IsSuspended ? "Hide Windows taskbar" : "Show Windows taskbar";
        TaskbarMenuItem.Visibility = Settings.Behavior.TaskbarMode == TaskbarMode.None ? Visibility.Collapsed : Visibility.Visible;

        var menu = Root.ContextMenu;
        var isAppMenu = false;
        for (var element = e.OriginalSource as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
            if (element is FrameworkElement { ContextMenu: { } foundMenu })
            {
                menu = foundMenu;
                isAppMenu = element is FrameworkElement { DataContext: AppEntry or GroupEntry };
                break;
            }
        // App buttons own their menu entirely; the bar's commands don't belong there.
        if (menu is null || isAppMenu)
            return;

        // Rebuild the host section without disturbing widget-specific commands.
        for (var i = menu.Items.Count - 1; i >= 0; i--)
            if (menu.Items[i] is FrameworkElement generated && ReferenceEquals(generated.Tag, _widgetMenuMarker))
                menu.Items.RemoveAt(i);

        WidgetViewModelBase? widget = null;
        for (var element = e.OriginalSource as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
            if (element is FrameworkElement { DataContext: WidgetViewModelBase found })
            {
                widget = found;
                break;
            }

        if (widget is not null && Settings.Layout.Find(widget.InstanceId) is { } instance &&
            _services.Widgets.Find(instance.TypeId) is { } descriptor)
        {
            var id = widget.InstanceId;
            var options = new MenuItem { Header = $"{descriptor.DisplayName} options...", Tag = _widgetMenuMarker };
            options.Click += (_, _) => OpenWidgetOptions(id, descriptor);
            menu.Items.Insert(0, options);
            var remove = new MenuItem { Header = "Remove widget", Tag = _widgetMenuMarker };
            remove.Click += (_, _) => _services.Settings.Update(s => s.Layout.Remove(id));
            menu.Items.Insert(1, remove);
            menu.Items.Insert(2, new Separator { Tag = _widgetMenuMarker });
        }

        if (menu == Root.ContextMenu)
            return;

        // Widget menus are populated before this event bubbles up to the bar.
        // Remove our previous section if the widget keeps its menu between openings.
        for (var index = 0; index < menu.Items.Count; index++)
        {
            if (menu.Items[index] is FrameworkElement item && ReferenceEquals(item.Tag, Root))
            {
                while (menu.Items.Count > index)
                    menu.Items.RemoveAt(index);
                break;
            }
        }
        if (menu.Items.Count > 0)
            menu.Items.Add(new Separator { Tag = Root });
        AddBarItem("Customize Tempo\u2026", "\uE713", Customize_Click);
        AddBarItem((string)LockBarMenuItem.Header, (string)LockBarMenuItem.Tag, ToggleBarLock_Click);
        if (TaskbarMenuItem.Visibility == Visibility.Visible)
            AddBarItem((string)TaskbarMenuItem.Header, "\uE7F4", ToggleTaskbar_Click);
        AddBarItem("Task Manager", "\uE9D9", TaskManager_Click);
        menu.Items.Add(new Separator { Tag = Root });
        AddBarItem("Exit Tempo", "\uE7E8", Exit_Click);

        void AddBarItem(string header, string glyph, RoutedEventHandler click)
        {
            var item = new MenuItem { Header = header, Tag = glyph };
            item.SetResourceReference(StyleProperty, "BarMenuItem");
            item.Click += click;
            menu.Items.Add(item);
        }
    }

    private readonly object _widgetMenuMarker = new();

    private void OpenWidgetOptions(string instanceId, WidgetDescriptor descriptor)
    {
        if (Settings.Layout.Find(instanceId) is not { } instance)
            return;
        var settings = descriptor.ReadSettings(instance.Settings);
        var editor = Tempo.App.Settings.WidgetSettingsEditor.Build(settings, value =>
            _services.Settings.Update(s =>
            {
                if (s.Layout.Find(instanceId) is { } current)
                    current.Settings = descriptor.WriteEditedSettings(value, current.Settings);
            }));
        var window = new Window
        {
            Title = $"{descriptor.DisplayName} options",
            Width = 400,
            Height = 480,
            MinWidth = 320,
            MinHeight = 240,
            ThemeMode = ThemeMode.System,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new ScrollViewer
            {
                Content = editor,
                Margin = new Thickness(20),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
        };
        window.Show();
    }

    private void ApplyTheme()
    {
        if (_hwnd == 0)
            return;
        var theme = _services.Theme.Current;
        WindowEffects.SetBackdrop(_hwnd, BackdropKind.None);
        _glass?.SetStrength(Settings.Appearance.BlurStrength);
        WindowEffects.SetDarkMode(_hwnd, theme.IsDark);
        UpdatePlacement();
    }

    private void QueuePlacement()
    {
        if (_placementQueued || _hwnd == 0)
            return;
        _placementQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            _placementQueued = false;
            UpdatePlacement();
        });
    }

    private void UpdatePlacement()
    {
        // Updating the shell work area broadcasts settings changes, which can
        // rebuild WPF Fluent slider templates and end the current drag.
        if (Mouse.Captured is Thumb)
        {
            _placementDeferred = true;
            return;
        }
        _placementDeferred = false;
        if (_hwnd == 0 || _appBar is null)
            return;

        var bar = Settings.Bar;
        var monitor = Monitors.Find(_monitor ?? bar.Monitor);
        _services.Bar.IsOnPrimaryMonitor = monitor.IsPrimary;
        _services.Bar.Monitor = monitor.Handle;
        _services.Bar.Scale = monitor.Scale;
        var scale = monitor.Scale;
        var height = (int)Math.Round(bar.Height * scale);
        var pill = bar.Mode == BarMode.Pill;
        var radius = pill ? Math.Min(_services.Theme.Current.CornerRadius, bar.Height / 2) : 0;

        // Shape of the bar's surface.
        Root.CornerRadius = new CornerRadius(radius);
        // The tint isn't painted under the outline, so the blurred wallpaper shows through it. That reads as a soft
        // highlight on dark themes but as a black line around a light bar, which goes without.
        Root.BorderThickness = !_services.Theme.Current.IsDark ? new Thickness(0)
            : pill ? new Thickness(1)
            : bar.Edge == BarEdge.Bottom ? new Thickness(0, 1, 0, 0) : new Thickness(0, 0, 0, 1);
        LeftColumn.Width = RightColumn.Width = pill ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        CenterZone.Margin = pill ? new Thickness(6, 0, 6, 0) : new Thickness(0);

        if (!pill)
        {
            SizeToContent = SizeToContent.Manual;
            var granted = _appBar.Reserve(bar.Edge, monitor.Bounds, height);
            SetWindowPos(_hwnd, HWND_TOPMOST, granted.Left, granted.Top, granted.Width, height, SWP_NOACTIVATE);
            UpdateGlass(granted.Left, granted.Top, granted.Width, height, 0);
            return;
        }

        // Pill: WPF sizes the width to the content; Tempo centres it and keeps a gap from the edge.
        SizeToContent = SizeToContent.Width;
        Height = bar.Height;
        var margin = (int)Math.Round(bar.Margin * scale);

        RECT area;
        if (bar.ReserveSpaceInPill)
        {
            area = _appBar.Reserve(bar.Edge, monitor.Bounds, height + margin * 2);
        }
        else
        {
            _appBar.ReleaseReservation();
            area = monitor.WorkArea;
        }

        GetWindowRect(_hwnd, out var current);
        var width = current.Width;
        var x = area.Left + (area.Width - width) / 2;
        var y = bar.Edge == BarEdge.Top ? area.Top + margin : area.Bottom - margin - height;
        SetWindowPos(_hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);

        UpdateGlass(x, y, width, height, radius * scale);
    }

    private void UpdateGlass(int x, int y, int width, int height, double radius)
    {
        WindowEffects.ClearShape(_hwnd);
        var enabled = _services.Theme.Current.Backdrop != BackdropKind.None;
        if (enabled)
            _glass ??= new BarGlass(_hwnd);
        _glass?.Update(x, y, width, height, radius, Settings.Appearance.BlurStrength,
            IsVisible && !_hiddenForFullscreen && enabled);
    }

    private void OnFullscreenChanged(bool fullscreen)
    {
        _shellReportsFullscreen = fullscreen;
        // The shell may not notify again if a real full-screen app opens or closes while an overlay keeps its
        // report active, so keep checking until the report ends.
        _fullscreenCheck.IsEnabled = fullscreen;
        UpdateFullscreen();
        if (fullscreen && Settings.Behavior.HideOnFullscreen && !_hiddenForFullscreen)
            Log.Info("Ignoring the shell's full-screen report: no app fills the bar's monitor.");
    }

    private void UpdateFullscreen()
    {
        var fullscreen = _shellReportsFullscreen && Settings.Behavior.HideOnFullscreen
            && FullscreenDetector.IsAppFullscreen(Monitors.Find(_monitor ?? Settings.Bar.Monitor).Bounds);
        if (_appBar is not null)
            _appBar.SuppressShellZOrder = _shellReportsFullscreen && !fullscreen;
        if (fullscreen == _hiddenForFullscreen)
        {
            if (!fullscreen)
                EnsureZOrder();
            return;
        }

        _hiddenForFullscreen = fullscreen;
        _services.Scheduler.Paused = fullscreen;
        if (fullscreen)
        {
            _glass?.Hide();
            ShowWindow(_hwnd, SW_HIDE);
        }
        else
        {
            ShowWindow(_hwnd, SW_SHOWNA);
            QueuePlacement();
        }
    }

    private void EnsureZOrder()
    {
        if (_syncingZOrder || _hwnd == 0 || !IsVisible || _hiddenForFullscreen)
            return;
        _syncingZOrder = true;
        try
        {
            if (!IsTopmost(_hwnd))
                SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE);
            _glass?.KeepBehindBar();
        }
        finally
        {
            _syncingZOrder = false;
        }
    }

    private static bool WouldDemoteFromTopmost(nint insertAfter) =>
        insertAfter == HWND_BOTTOM
        || insertAfter == HWND_NOTOPMOST
        || (insertAfter != HWND_TOP && insertAfter != HWND_TOPMOST && IsWindow(insertAfter) && !IsTopmost(insertAfter));

    private static bool IsTopmost(nint hwnd) => ((long)GetWindowLongPtr(hwnd, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(QueuePlacement);

    private void OnPostProcessInput(object sender, ProcessInputEventArgs e)
    {
        if (_placementDeferred && Mouse.Captured is not Thumb)
            QueuePlacement();
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WM_MOUSEACTIVATE)
        {
            // Clicking the bar must never take focus away from the user's app.
            handled = true;
            return MA_NOACTIVATE;
        }
        if (msg == WM_WINDOWPOSCHANGING && IsVisible && !_hiddenForFullscreen)
        {
            var pos = Marshal.PtrToStructure<WINDOWPOS>(lParam);
            if ((pos.flags & (SWP_NOZORDER | SWP_HIDEWINDOW)) == 0 && WouldDemoteFromTopmost(pos.hwndInsertAfter))
            {
                pos.flags |= SWP_NOZORDER;
                Marshal.StructureToPtr(pos, lParam, false);
            }
        }
        else if (msg == WM_WINDOWPOSCHANGED)
        {
            EnsureZOrder();
        }
        else if (msg == _taskbarCreatedMessage)
        {
            // Explorer restarted: it has forgotten our app bar and re-shown its taskbar.
            Log.Info("Explorer restarted; re-registering the bar.");
            _appBar?.ReRegisterAfterExplorerRestart();
            _services.Taskbar.Apply(Settings.Behavior.TaskbarMode);
            QueuePlacement();
        }
        else if (msg == WM_DISPLAYCHANGE)
        {
            QueuePlacement();
        }
        return 0;
    }

    private void Customize_Click(object sender, RoutedEventArgs e) => _services.OpenSettings();

    private void TaskManager_Click(object sender, RoutedEventArgs e) => ShellActions.OpenTaskManager();

    private void ToggleBarLock_Click(object sender, RoutedEventArgs e) =>
        _services.Settings.Update(s => s.Bar.IsLocked = !s.Bar.IsLocked);

    private void ToggleTaskbar_Click(object sender, RoutedEventArgs e)
    {
        _services.Taskbar.SetSuspended(!_services.Taskbar.IsSuspended);
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Application.Current.Shutdown();

    private void OnClosed(object? sender, EventArgs e)
    {
        _services.Settings.Changed -= ApplySettings;
        _services.Theme.Changed -= ApplyTheme;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        InputManager.Current.PostProcessInput -= OnPostProcessInput;
        _fullscreenCheck.Stop();
        _glass?.Dispose();
        _hwnd = 0;
        _viewModel.Dispose();
        _appBar?.Dispose();
    }
}
