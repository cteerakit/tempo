using ManagedShell.WindowsTray;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Data;
using System.Windows.Threading;
using static Tempo.App.Interop.NativeMethods;

namespace Tempo.App.Services;

internal sealed class TrayIconService : IDisposable
{
    private TrayService? _listener;
    private NotificationArea? _area;
    private ManagedShell.AppBar.AppBarManager? _appBars;
    private TraySubclass? _subclass;
    private int _users;
    private readonly DispatcherTimer _cleanup = new() { Interval = TimeSpan.FromSeconds(2) };

    public TrayIconService()
    {
        _cleanup.Tick += (_, _) =>
        {
            if (_area is null) return;
            foreach (var icon in _area.TrayIcons.Where(icon => !IsWindow(icon.HWnd)).ToArray())
                _area.TrayIcons.Remove(icon);
            // Explorer restarts recreate its task band.
            if (!IsWindow(GetProp(_area.Handle, TaskbandProperty)))
                LinkTaskband(_area.Handle);
        };
    }

    /// <summary>App icons, as in Windows' own overflow flyout. Shared by every Hidden icons widget.</summary>
    public ICollectionView? AppIcons { get; private set; }

    /// <summary>Windows' own network, volume and battery icons, which open quick settings.</summary>
    public ICollectionView? QuickSettingsIcons { get; private set; }

    private static bool IsQuickSettingsIcon(NotifyIcon icon) =>
        icon.GUID == new Guid(NotificationArea.NETWORK_GUID)
        || icon.GUID == new Guid(NotificationArea.VOLUME_GUID)
        || icon.GUID == new Guid(NotificationArea.POWER_GUID);

    private static ListCollectionView CreateView(NotificationArea area, bool quickSettings) => new(area.TrayIcons)
    {
        Filter = item => item is NotifyIcon { IsHidden: false } icon && IsQuickSettingsIcon(icon) == quickSettings,
        LiveFilteringProperties = { nameof(NotifyIcon.IsHidden) },
        IsLiveFiltering = true,
    };

    private const string TaskbandProperty = "TaskbandHWND";

    /// <summary>
    /// The listener's window takes the Shell_TrayWnd class so notification icons reach it, which also
    /// makes it the window ITaskbarList finds. ITaskbarList::HrInit reads the task band from this
    /// property and fails without it (taskbar progress is lost, and NanaZip crashes after extracting).
    /// Point it at Explorer's task band so those calls still reach Explorer.
    /// </summary>
    private static void LinkTaskband(nint listener)
    {
        var explorerTray = Shell.TaskbarHider.GetTrayWindows()
            .FirstOrDefault(hwnd => GetWindowClass(hwnd) == "Shell_TrayWnd");
        if (explorerTray == 0) return;

        var taskband = GetProp(explorerTray, TaskbandProperty);
        if (!IsWindow(taskband))
        {
            taskband = 0;
            EnumChildWindows(explorerTray, (child, _) =>
            {
                if (GetWindowClass(child) != "MSTaskSwWClass") return true;
                taskband = child;
                return false;
            }, 0);
        }
        if (taskband != 0 && !SetProp(listener, TaskbandProperty, taskband))
            Log.Error($"Could not link the taskbar progress window (error {Marshal.GetLastWin32Error()}).");
    }

    public NotificationArea GetArea()
    {
        if (_area is not null)
        {
            _users++;
            return _area;
        }
        _listener = new TrayService();
        _area = new NotificationArea([], _listener, new ExplorerTrayService());
        // The tray listener also intercepts app-bar IPC; forward its shared position data to Explorer.
        _appBars = new ManagedShell.AppBar.AppBarManager(new ManagedShell.AppBar.ExplorerHelper(_area));
        _area.Initialize();
        if (_area.IsFailed || _area.Handle == 0)
        {
            _listener.Dispose();
            _appBars = null;
            _area = null;
            _listener = null;
            throw new InvalidOperationException("The notification icon listener could not start.");
        }
        _subclass = ProcessTrayMessage;
        if (!SetWindowSubclass(_area.Handle, _subclass, 1, 0))
        {
            Dispose();
            throw new InvalidOperationException("The notification icon listener could not be attached.");
        }
        LinkTaskband(_area.Handle);
        AppIcons = CreateView(_area, quickSettings: false);
        QuickSettingsIcons = CreateView(_area, quickSettings: true);
        _cleanup.Start();
        _users = 1;
        return _area;
    }

    public void Release()
    {
        if (_users > 0 && --_users == 0)
            Dispose();
    }

    private nint ProcessTrayMessage(nint hwnd, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
        // ManagedShell 0.0.374 drops the GUID when matching NIM_DELETE. Match the original
        // identifier here so GUID-only deletions don't leave an icon behind in the flyout.
        if (message == 0x004A && lParam != 0 && _area is not null)
        {
            var copy = Marshal.PtrToStructure<ManagedShell.Interop.NativeMethods.COPYDATASTRUCT>(lParam);
            if (copy.dwData == 1 && copy.lpData != 0
                && copy.cbData >= Marshal.SizeOf<ManagedShell.Interop.NativeMethods.SHELLTRAYDATA>())
            {
                var tray = Marshal.PtrToStructure<ManagedShell.Interop.NativeMethods.SHELLTRAYDATA>(copy.lpData);
                if (tray.dwMessage == 2)
                {
                    var icon = _area.TrayIcons.FirstOrDefault(icon => tray.nid.guidItem != Guid.Empty
                        ? icon.GUID == tray.nid.guidItem
                        : icon.HWnd == tray.nid.hWnd && icon.UID == tray.nid.uID);
                    if (icon is not null)
                    {
                        _area.TrayIcons.Remove(icon);
                        return 1;
                    }
                }
                // Windows Security answers TaskbarCreated by modifying its icon without a callback message,
                // and only adds it again (with the callback) if that fails. ManagedShell passes the modify
                // on to Explorer, which knows the icon and reports success, leaving one here that ignores
                // clicks. Report the failure ourselves so the owner registers the icon in full.
                else if (tray.dwMessage == 1
                    && (tray.nid.uFlags & ManagedShell.Interop.NativeMethods.NIF.MESSAGE) == 0
                    && !_area.TrayIcons.Any(icon => (icon.HWnd == tray.nid.hWnd && icon.UID == tray.nid.uID)
                        || (tray.nid.guidItem != Guid.Empty && icon.GUID == tray.nid.guidItem)))
                {
                    DefSubclassProc(hwnd, message, wParam, lParam);
                    return 0;
                }
            }
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    public void Dispose()
    {
        _cleanup.Stop();
        if (_area is not null && _subclass is not null)
            RemoveWindowSubclass(_area.Handle, _subclass, 1);
        _area?.Dispose();
        // Not disposed: that only resets the work area for apps that replace Explorer, and it throws here
        // because it needs Windows Forms, which Tempo doesn't ship.
        _appBars = null;
        _area?.TrayIcons.Clear();
        _area = null;
        AppIcons = null;
        QuickSettingsIcons = null;
        _listener = null;
        _subclass = null;
        _users = 0;
    }
}
