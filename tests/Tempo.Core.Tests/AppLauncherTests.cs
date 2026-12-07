using Tempo.Core.Shell;

namespace Tempo.Core.Tests;

public class AppLauncherTests
{
    [Theory]
    [InlineData(@"C:\Program Files (x86)\Steam\bin\cef\cef.win64\steamwebhelper.exe", @"C:\Program Files (x86)\Steam\Steam.exe")]
    [InlineData(@"D:\Steam\BIN\CEF\CEF.WIN64\STEAMWEBHELPER.EXE", @"D:\Steam\Steam.exe")]
    [InlineData(@"D:\Other\steamwebhelper.exe", @"D:\Other\steamwebhelper.exe")]
    [InlineData(@"D:\Steam\Steam.exe", @"D:\Steam\Steam.exe")]
    [InlineData(null, null)]
    public void ResolvesLaunchableExecutable(string? executable, string? expected) =>
        Assert.Equal(expected, AppLauncher.ResolveExecutable(executable));

    [Fact]
    public void PinnedVersion_FollowsTheAppAfterAnUpdate()
    {
        var root = Directory.CreateTempSubdirectory("tempo-versions-").FullName;
        try
        {
            string Install(string folder)
            {
                Directory.CreateDirectory(Path.Combine(root, folder));
                var exe = Path.Combine(root, folder, "App.exe");
                File.WriteAllText(exe, "");
                return exe;
            }

            var pinned = Path.Combine(root, "app-1.0.8", "App.exe");
            Assert.Equal(pinned, AppLauncher.ResolveInstalledVersion(pinned));

            Install("app-1.0.9");
            var newest = Install("app-1.0.10");
            Directory.CreateDirectory(Path.Combine(root, "app-1.0.11")); // left without its executable
            Assert.Equal(newest, AppLauncher.ResolveInstalledVersion(pinned));

            // The old version can still be on disk; it must not be started.
            Install("app-1.0.8");
            Assert.Equal(newest, AppLauncher.ResolveInstalledVersion(pinned));

            var launcher = Install("");
            Assert.Equal(launcher, AppLauncher.ResolveInstalledVersion(pinned));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(@"C:\Missing\App.exe")]
    [InlineData(@"C:\Missing\app-data\App.exe")]
    [InlineData(@"C:\Missing\app-1.2.3\App.exe")]
    [InlineData("App.exe")]
    public void PathsWithoutAnInstalledVersion_AreUnchanged(string path) =>
        Assert.Equal(path, AppLauncher.ResolveInstalledVersion(path));
}
