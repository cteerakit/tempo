using System.Text.Json;

namespace Tempo.Core.Shell;

/// <summary>Finds which browser profile an installed web app belongs to, and the avatar that profile uses.</summary>
public static class BrowserProfile
{
    /// <summary>
    /// The profile folder owning a web app icon. Chromium browsers store these icons at
    /// <c>{User Data}\{Profile}\Web Applications\_crx_{id}\{Name}.ico</c>.
    /// </summary>
    public static string? DirectoryFromWebAppIcon(string iconPath)
    {
        for (var folder = Path.GetDirectoryName(iconPath); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            if (Path.GetFileName(folder).Equals("Web Applications", StringComparison.OrdinalIgnoreCase))
                return Path.GetDirectoryName(folder);
        }
        return null;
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
