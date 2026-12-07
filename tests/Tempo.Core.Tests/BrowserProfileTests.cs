using Tempo.Core.Shell;

namespace Tempo.Core.Tests;

public class BrowserProfileTests
{
    [Theory]
    [InlineData(@"C:\User Data\Profile 5\Web Applications\_crx_abc\Gmail.ico", @"C:\User Data\Profile 5")]
    [InlineData(@"C:\User Data\Default\Web Applications\_crx_abc\Shortcuts Menu Icons\0.ico", @"C:\User Data\Default")]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", null)]
    [InlineData("Gmail.ico", null)]
    public void WebAppIcon_IdentifiesItsProfile(string icon, string? expected) =>
        Assert.Equal(expected, BrowserProfile.DirectoryFromWebAppIcon(icon));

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
