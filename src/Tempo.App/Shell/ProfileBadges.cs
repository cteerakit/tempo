using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tempo.App.Interop;
using Tempo.Core.Shell;

namespace Tempo.App.Shell;

/// <summary>
/// Badges web app icons with their browser profile's avatar when the same app is installed in more than one profile.
/// The browser sends its own badge only to the Windows taskbar, so without this those apps look identical.
/// </summary>
internal static class ProfileBadges
{
    private sealed record Avatar(DateTime CheckedAt, string? Path, long Modified, BitmapSource? Image);
    private sealed record Duplicate(DateTime CheckedAt, bool Exists);
    private sealed record Badged(BitmapSource Avatar, ImageSource Image);

    private static readonly TimeSpan RecheckAfter = TimeSpan.FromSeconds(30);
    private static readonly Dictionary<string, (string ProfileDirectory, string AppFolder)> WebApps = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Duplicate> Duplicates = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Avatar> Avatars = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConditionalWeakTable<ImageSource, Badged> Results = [];

    /// <summary>Returns <paramref name="icon"/> with the avatar added, or unchanged when there is none to show.</summary>
    public static ImageSource Apply(ImageSource icon, string aumid, nint hwnd, int sizePx)
    {
        if (FindWebApp(aumid, hwnd) is not { } app || !HasDuplicate(app.ProfileDirectory, app.AppFolder)
            || GetAvatar(app.ProfileDirectory) is not { } avatar)
            return icon;
        // Reusing the image keeps frequent refreshes from redrawing the button.
        if (Results.TryGetValue(icon, out var cached) && cached.Avatar == avatar)
            return cached.Image;
        var image = Compose(icon, avatar, sizePx);
        Results.AddOrUpdate(icon, new Badged(avatar, image));
        return image;
    }

    private static (string ProfileDirectory, string AppFolder)? FindWebApp(string aumid, nint hwnd)
    {
        if (WebApps.TryGetValue(aumid, out var known))
            return known;
        var shortcut = PinnedApps.FindWebAppShortcut(aumid);
        var app = FromResource(shortcut is null ? null : PinnedApps.ReadShortcutIconResource(shortcut))
                  ?? FromResource(hwnd == 0 ? null : WindowTracker.ReadWindowProperty(hwnd, PROPERTYKEY.AppUserModel_RelaunchIconResource));
        if (app is { } found)
            WebApps[aumid] = found;
        return app;

        static (string, string)? FromResource(string? resource) =>
            IconResource.TryParse(resource, out var icon) ? BrowserProfile.LocateWebApp(icon.Path) : null;
    }

    private static bool HasDuplicate(string profileDirectory, string appFolder)
    {
        var key = Path.Combine(profileDirectory, appFolder);
        Duplicates.TryGetValue(key, out var previous);
        if (previous is not null && DateTime.UtcNow - previous.CheckedAt < RecheckAfter)
            return previous.Exists;

        bool exists;
        try
        {
            exists = BrowserProfile.IsInstalledInAnotherProfile(profileDirectory, appFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The browser may be changing its folders; keep what was shown and look again later.
            exists = previous?.Exists ?? false;
        }
        Duplicates[key] = new Duplicate(DateTime.UtcNow, exists);
        return exists;
    }

    private static BitmapSource? GetAvatar(string directory)
    {
        Avatars.TryGetValue(directory, out var previous);
        if (previous is not null && DateTime.UtcNow - previous.CheckedAt < RecheckAfter)
            return previous.Image;

        Avatar current;
        try
        {
            var path = FindAvatarFile(directory, out var isPicture);
            var modified = path is null ? 0 : File.GetLastWriteTimeUtc(path).Ticks;
            var image = path is null ? null
                : previous?.Image is { } unchanged && previous.Path == path && previous.Modified == modified ? unchanged
                : Load(path, isPicture);
            current = new Avatar(DateTime.UtcNow, path, modified, image);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException
                                       or ArgumentException or FormatException or System.Runtime.InteropServices.COMException)
        {
            // The browser may be replacing the file; keep what was shown and look again later.
            current = new Avatar(DateTime.UtcNow, previous?.Path, previous?.Modified ?? 0, previous?.Image);
        }
        Avatars[directory] = current;
        return current.Image;
    }

    private static string? FindAvatarFile(string directory, out bool isPicture)
    {
        isPicture = false;
        var localState = Path.Combine(Path.GetDirectoryName(directory) ?? "", "Local State");
        if (!File.Exists(localState))
            return null;
        using var reader = new StreamReader(OpenShared(localState));
        var (showBadge, pictureFile) = BrowserProfile.ReadAvatar(reader.ReadToEnd(), Path.GetFileName(directory));
        if (!showBadge)
            return null;
        if (pictureFile is not null && Path.Combine(directory, pictureFile) is var picture && File.Exists(picture))
        {
            isPicture = true;
            return picture;
        }
        var profileIcon = Path.Combine(directory, "Google Profile.ico");
        return File.Exists(profileIcon) ? profileIcon : null;
    }

    private static BitmapSource? Load(string path, bool isPicture)
    {
        using var stream = OpenShared(path);
        var frames = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames;
        BitmapSource image = frames.MaxBy(f => f.PixelWidth)!;
        if (!isPicture)
        {
            // Built-in avatars have no file of their own, but Chrome draws them in the top right quarter of its profile icon.
            var half = image.PixelWidth / 2;
            image = new CroppedBitmap(image, new Int32Rect(image.PixelWidth - half, 0, half, half));
        }
        image.Freeze();
        return image;
    }

    private static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>Same placement as Chrome's own profile icons: a circle filling the top right quarter.</summary>
    private static ImageSource Compose(ImageSource icon, BitmapSource avatar, int sizePx)
    {
        var bounds = new Rect(0, 0, sizePx, sizePx);
        var diameter = Math.Ceiling(sizePx / 2d);
        var badge = new Rect(sizePx - diameter, 0, diameter, diameter);
        // A thin gap keeps a light avatar from blending into a light app icon.
        var gap = Math.Max(1, sizePx / 24d);
        var cutout = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(bounds),
            new EllipseGeometry(Rect.Inflate(badge, gap, gap)));

        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var drawing = visual.RenderOpen())
        {
            drawing.PushClip(cutout);
            drawing.DrawImage(icon, bounds);
            drawing.Pop();
            drawing.PushClip(new EllipseGeometry(badge));
            drawing.DrawImage(avatar, badge);
            drawing.Pop();
        }
        var result = new RenderTargetBitmap(sizePx, sizePx, 96, 96, PixelFormats.Pbgra32);
        result.Render(visual);
        result.Freeze();
        return result;
    }
}
