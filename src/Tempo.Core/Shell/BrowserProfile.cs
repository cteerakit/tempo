using System.Text.Json;

namespace Tempo.Core.Shell;

/// <summary>Finds which browser profile an installed web app belongs to, and the avatar that profile uses.</summary>
public static class BrowserProfile
{
    private const string WebAppsFolder = "Web Applications";

    /// <summary>
    /// The profile folder owning a web app icon, and the app's folder name, which is the same in every profile. Chromium browsers store these icons at
    /// <c>{User Data}\{Profile}\Web Applications\_crx_{id}\{Name}.ico</c>.
    /// </summary>
    public static (string ProfileDirectory, string AppFolder)? LocateWebApp(string iconPath)
    {
        var appFolder = "";
        for (var folder = Path.GetDirectoryName(iconPath); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            var name = Path.GetFileName(folder);
            if (name.Equals(WebAppsFolder, StringComparison.OrdinalIgnoreCase))
                return appFolder.Length > 0 && Path.GetDirectoryName(folder) is { } profile ? (profile, appFolder) : null;
            appFolder = name;
        }
        return null;
    }

    /// <summary>
    /// Whether another profile of the same browser has this web app installed. Apps that are only synced to a
    /// profile have no icon file there, so they don't count.
    /// </summary>
    public static bool IsInstalledInAnotherProfile(string profileDirectory, string appFolder)
    {
        if (Path.GetDirectoryName(profileDirectory) is not { } userData || !Directory.Exists(userData))
            return false;
        return Directory.EnumerateDirectories(userData)
            .Where(other => !Path.GetFileName(other).Equals(Path.GetFileName(profileDirectory), StringComparison.OrdinalIgnoreCase))
            .Select(other => Path.Combine(other, WebAppsFolder, appFolder))
            .Any(app => Directory.Exists(app) && Directory.EnumerateFiles(app, "*.ico").Any());
    }

    /// <summary>
    /// Reads a profile's avatar choice from the browser's "Local State" JSON. Like the browser, reports no badge
    /// when there is only one profile to tell apart. <c>PictureFile</c> is the account picture's file name inside the
    /// profile folder, or null when the profile uses one of the browser's built-in avatars.
    /// </summary>
    public static (bool ShowBadge, string? PictureFile) ReadAvatar(string localState, string profileName)
    {
        using var document = JsonDocument.Parse(localState);
        if (!TryGetObject(document.RootElement, "profile", out var profiles)
            || !TryGetObject(profiles, "info_cache", out var cache)
            || cache.EnumerateObject().Count() < 2
            || !TryGetObject(cache, profileName, out var profile))
            return (false, null);

        // The account picture is also preferred over an avatar the user never customised.
        var usesPicture = IsTrue(profile, "use_gaia_picture") || IsTrue(profile, "is_using_default_avatar");
        var file = usesPicture && profile.TryGetProperty("gaia_picture_file_name", out var name) && name.ValueKind == JsonValueKind.String
            ? Path.GetFileName(name.GetString()) : null;
        return (true, string.IsNullOrEmpty(file) ? null : file);
    }

    private static bool TryGetObject(JsonElement parent, string name, out JsonElement value) =>
        parent.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Object;

    private static bool IsTrue(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
