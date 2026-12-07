using Tempo.Core.Shell;

namespace Tempo.Core.Tests;

public class BrowserProfileTests
{
    [Theory]
    [InlineData(@"C:\User Data\Profile 5\Web Applications\_crx_abc\Gmail.ico", @"C:\User Data\Profile 5")]
    [InlineData(@"C:\User Data\Default\Web Applications\_crx_abc\Shortcuts Menu Icons\0.ico", @"C:\User Data\Default")]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", null)]
    [InlineData("Gmail.ico", null)]
    public void WebAppIcon_IdentifiesItsProfileAndApp(string icon, string? expected) =>
        Assert.Equal(expected is null ? null : (expected, "_crx_abc"), BrowserProfile.LocateWebApp(icon));

    [Theory]
    [InlineData(@"Profile 5\Web Applications\_crx_abc\Gmail.ico", true)]
    [InlineData(@"Profile 5\Web Applications\_crx_other\Other.ico", false)]
    [InlineData(@"Profile 5\Web Applications\Manifest Resources\abc\Icons\32.png", false)]
    [InlineData(@"Profile 5\Web Applications\_crx_abc\leftover.tmp", false)]
    public void WebApp_IsDuplicatedOnlyWhenInstalledInAnotherProfile(string otherFile, bool expected)
    {
        var userData = Directory.CreateTempSubdirectory("tempo-profiles-").FullName;
        try
        {
            foreach (var file in new[] { @"Default\Web Applications\_crx_abc\Gmail.ico", otherFile })
            {
                var path = Path.Combine(userData, file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "");
            }
            Assert.Equal(expected, BrowserProfile.IsInstalledInAnotherProfile(Path.Combine(userData, "Default"), "_crx_abc"));
        }
        finally
        {
            Directory.Delete(userData, recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"is_using_default_avatar":true,"gaia_picture_file_name":"Picture.png"}""", "Picture.png")]
    [InlineData("""{"use_gaia_picture":true,"gaia_picture_file_name":"Picture.png"}""", "Picture.png")]
    [InlineData("""{"is_using_default_avatar":false,"gaia_picture_file_name":"Picture.png"}""", null)]
    [InlineData("""{"is_using_default_avatar":true,"gaia_picture_file_name":""}""", null)]
    public void Avatar_UsesTheAccountPictureUnlessCustomised(string profile, string? expected)
    {
        var state = """{"profile":{"info_cache":{"Default":{},"Profile 5":PROFILE}}}""".Replace("PROFILE", profile);
        Assert.Equal((true, expected), BrowserProfile.ReadAvatar(state, "Profile 5"));
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"profile":{"info_cache":{"Default":{"is_using_default_avatar":true,"gaia_picture_file_name":"Picture.png"}}}}""")]
    [InlineData("""{"profile":{"info_cache":{"Profile 1":{},"Profile 2":{}}}}""")]
    public void Avatar_IsHiddenForASingleOrUnknownProfile(string state) =>
        Assert.Equal((false, null), BrowserProfile.ReadAvatar(state, "Default"));
}
