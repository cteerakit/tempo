namespace Tempo.Core.Shell;

public static class AppLauncher
{
    public static string? ResolveExecutable(string? executable)
    {
        const string helper = @"\bin\cef\cef.win64\steamwebhelper.exe";
        if (executable?.EndsWith(helper, StringComparison.OrdinalIgnoreCase) == true)
            return executable[..^helper.Length] + @"\Steam.exe";
        return executable;
    }

    /// <summary>
    /// Splits <c>{root}\app-1.2.3\App.exe</c>, the layout of apps (Discord, Slack, Gemini...) that install every
    /// update into a new folder and delete the old one.
    /// </summary>
    public static bool TryParseVersioned(string? executable, out string root, out string fileName)
    {
        root = fileName = "";
        if (string.IsNullOrWhiteSpace(executable))
            return false;
        var folder = Path.GetDirectoryName(executable);
        var parent = Path.GetDirectoryName(folder);
        if (string.IsNullOrEmpty(parent) || ParseVersion(folder!) is null)
            return false;
        root = parent;
        fileName = Path.GetFileName(executable);
        return true;
    }

    /// <summary>
    /// The executable to start for a pinned path that may name an outdated version: the launcher the app keeps
    /// in its root folder, else the newest installed version, else the path unchanged.
    /// </summary>
    public static string ResolveInstalledVersion(string executable)
    {
        if (!TryParseVersioned(executable, out var root, out var fileName))
            return executable;
        var launcher = Path.Combine(root, fileName);
        if (File.Exists(launcher))
            return launcher;
        try
        {
            // An update can leave a folder behind without its executable, so each one is checked.
            return Directory.EnumerateDirectories(root, "app-*")
                .Select(folder => (Version: ParseVersion(folder), Path: Path.Combine(folder, fileName)))
                .Where(x => x.Version is not null && File.Exists(x.Path))
                .OrderByDescending(x => x.Version)
                .Select(x => x.Path)
                .FirstOrDefault() ?? executable;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return executable;
        }
    }

    private static Version? ParseVersion(string folder)
    {
        var name = Path.GetFileName(folder);
        if (!name.StartsWith("app-", StringComparison.OrdinalIgnoreCase))
            return null;
        // Pre-release suffixes ("app-1.2.3-beta1") don't parse as a Version.
        return Version.TryParse(name[4..].Split('-', '+')[0], out var version) ? version : null;
    }
}
