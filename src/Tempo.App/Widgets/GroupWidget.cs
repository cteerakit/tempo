using System.Collections.ObjectModel;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tempo.App.Shell;
using Tempo.Core.Shell;

namespace Tempo.App.Widgets;

internal sealed class GroupSettings
{
    public string Name { get; set; } = "Group";

    public List<GroupApp> Apps { get; set; } = [];
}

/// <summary>One saved icon: an executable, file, folder, shortcut or <c>shell:AppsFolder\AUMID</c> target.</summary>
internal sealed class GroupApp
{
    public string Target { get; set; } = "";
    public string Name { get; set; } = "";
}

internal sealed partial class GroupEntry(PinnedApp app, string name, GroupWidget owner) : ObservableObject
{
    public PinnedApp App { get; } = app;

    public string Name { get; } = name;

    public GroupWidget Owner { get; } = owner;

    [ObservableProperty]
    public partial ImageSource? Icon { get; set; }

    /// <summary>The miniature shown on the bar.</summary>
    [ObservableProperty]
    public partial ImageSource? SmallIcon { get; set; }

    [ObservableProperty]
    public partial bool IsDragging { get; set; }
}

/// <summary>A folder of icons: the bar shows miniatures, and clicking opens a panel that icons can be dragged into.</summary>
internal sealed partial class GroupWidget : WidgetViewModelBase
{
    public const double PanelIconSize = 28;
    private const int MaxPreviewIcons = 4;

    private double _iconScale;
    private double _iconSize;

    public GroupWidget(WidgetContext context, GroupSettings settings) : base(context)
    {
        Settings = settings;
        Settings.Apps ??= [];
        foreach (var app in Settings.Apps.Where(a => !string.IsNullOrWhiteSpace(a?.Target)))
            Items.Add(CreateItem(app.Target, app.Name));
        Items.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(PreviewItems));
            OnPropertyChanged(nameof(IsEmpty));
        };
    }

    public GroupSettings Settings { get; }

    public string Title => string.IsNullOrWhiteSpace(Settings.Name) ? "Group" : Settings.Name.Trim();

    public ObservableCollection<GroupEntry> Items { get; } = [];

    public IReadOnlyList<GroupEntry> PreviewItems => [.. Items.Take(MaxPreviewIcons)];

    public bool IsEmpty => Items.Count == 0;

    public double SmallIconSize => Bar.IconSize / 2 - 1;

    /// <summary>True while a dragged icon is over this group.</summary>
    [ObservableProperty]
    public partial bool IsDropTarget { get; set; }

    // Pressing an icon elsewhere is how a drag into the panel starts, so that press must not close it.
    protected override bool StaysOpenDuringDrag => true;

    public override void Start()
    {
        Services.Settings.Changed += RefreshIcons;
        Own(() => Services.Settings.Changed -= RefreshIcons);
        RefreshIcons();
    }

    protected override void OnFlyoutOpenChanged(bool isOpen)
    {
        if (isOpen)
            RefreshIcons();
    }

    /// <summary>Adds an icon, or moves it to <paramref name="index"/> when the group already has it.</summary>
    public bool Add(string target, string? name, int index)
    {
        if (string.IsNullOrWhiteSpace(target) || PreserveShortcut(target) is not { } preserved)
            return false;

        index = Math.Clamp(index, 0, Items.Count);
        var existing = Items.ToList().FindIndex(i => string.Equals(i.App.Id, preserved, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0)
        {
            Items.Move(existing, existing < index ? index - 1 : index);
        }
        else
        {
            var item = CreateItem(preserved, IsShortcut(preserved) ? null : name);
            LoadIcons(item);
            Items.Insert(index, item);
        }
        Save();
        return true;
    }

    [RelayCommand]
    public void Remove(GroupEntry item)
    {
        if (Items.Remove(item))
            Save();
    }

    public void Save()
    {
        Settings.Apps = [.. Items.Select(i => new GroupApp { Target = i.App.Id, Name = i.Name })];
        Context.SaveSettings(Settings);
    }

    /// <summary>Like a taskbar pin: switches to the app when it's running, otherwise starts it.</summary>
    [RelayCommand]
    private void Open(GroupEntry item)
    {
        IsFlyoutOpen = false;
        if (FindWindow(item.App) is { } window)
            ShellActions.Activate(window.Hwnd);
        else
            ShellActions.Launch(item.App.LaunchPath);
    }

    [RelayCommand]
    private void OpenNew(GroupEntry item)
    {
        IsFlyoutOpen = false;
        ShellActions.Launch(item.App.LaunchPath);
    }

    private static TrackedWindow? FindWindow(PinnedApp app)
    {
        // A shortcut that passes arguments (e.g. a folder for Explorer) means that exact thing, not any window
        // of the same program. Update.exe is the exception: it only starts the app it belongs to.
        if (app.Aumid is null && !string.IsNullOrWhiteSpace(app.Arguments)
            && !string.Equals(Path.GetFileName(app.TargetPath), "Update.exe", StringComparison.OrdinalIgnoreCase))
            return null;

        // A new tracker lists windows front to back, so the first match is the one used most recently.
        using var tracker = new WindowTracker();
        return tracker.GetWindows().FirstOrDefault(w =>
            AppGrouping.MatchesPin(app.Aumid, app.TargetPath, w.Aumid, w.ExePath, app.Arguments));
    }

    private GroupEntry CreateItem(string target, string? name)
    {
        var app = PinnedApps.FromTarget(target);
        if (string.IsNullOrWhiteSpace(name))
            name = Directory.Exists(target) ? Path.GetFileName(target.TrimEnd('\\')) : app.DisplayName;
        return new GroupEntry(app, string.IsNullOrWhiteSpace(name) ? target : name, this);
    }

    private static bool IsShortcut(string target) =>
        Path.GetExtension(target).ToLowerInvariant() is ".lnk" or ".url";

    /// <summary>
    /// Keeps a copy of a shortcut beside Tempo's settings, so the icon keeps working after the original is
    /// deleted from the desktop or unpinned from Windows. Other targets are returned unchanged.
    /// </summary>
    private string? PreserveShortcut(string target)
    {
        var data = Path.GetDirectoryName(Path.GetFullPath(Services.Settings.FilePath))!;
        if (!IsShortcut(target) || Path.GetFullPath(target).StartsWith(data + "\\", StringComparison.OrdinalIgnoreCase))
            return target;
        try
        {
            // Named by content: adding the same shortcut twice finds the first copy.
            var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(target)))[..16];
            var folder = Directory.CreateDirectory(Path.Combine(data, "Shortcuts", hash)).FullName;
            var copy = Path.Combine(folder, Path.GetFileName(target));
            if (!File.Exists(copy))
                File.Copy(target, copy);
            return copy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Could not add {target} to a group", ex);
            return null;
        }
    }

    private void RefreshIcons()
    {
        if (_iconScale == Bar.Scale && _iconSize == Bar.IconSize)
            return;
        _iconScale = Bar.Scale;
        _iconSize = Bar.IconSize;
        OnPropertyChanged(nameof(SmallIconSize));
        foreach (var item in Items)
            LoadIcons(item);
    }

    private void LoadIcons(GroupEntry item)
    {
        // Requested at exactly the drawn size, as in AppsWidget, because scaling bitmaps blurs them.
        item.Icon = LoadIcon(item.App, (int)Math.Round(PanelIconSize * Bar.Scale));
        item.SmallIcon = LoadIcon(item.App, (int)Math.Round(SmallIconSize * Bar.Scale));
    }

    private static ImageSource? LoadIcon(PinnedApp app, int pixels)
    {
        if (app.Aumid is { } aumid && AppGrouping.IsBrowserWebApp(aumid))
        {
            if (ShellIcons.ForWebApp(aumid, pixels) is { } icon)
                return ProfileBadges.Apply(icon, aumid, 0, pixels);
        }
        else if (AppGrouping.IsBrowserIdentity(app.Aumid)
                 && ShellIcons.ForBrowserProfile(0, app.LaunchPath, pixels) is { } profile)
        {
            return profile;
        }
        return ShellIcons.ForPath(app.LaunchPath, pixels);
    }

    public override void Dispose()
    {
        IsFlyoutOpen = false;
        base.Dispose();
    }
}
