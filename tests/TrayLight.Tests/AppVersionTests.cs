using TrayLight.Helpers;
using Xunit;

namespace TrayLight.Tests;

/// <summary>
/// The About dialog shows the informational version, so prerelease builds
/// (tag v2.3.0-beta.1, MSI ProductVersion 2.3.0) show "2.3.0-beta.1".
/// </summary>
public class AppVersionTests
{
    private static readonly Version Assembly = new(2, 3, 0, 0);

    [Theory]
    [InlineData("2.3.0", "2.3.0")]
    [InlineData("2.3.0-beta.1", "2.3.0-beta.1")]
    [InlineData("2.3.0-beta.1+9f6a65e9d53f8e34f70c3a3aeb7aa5f8c0e5e855", "2.3.0-beta.1")]
    [InlineData("2.3.0+9f6a65e", "2.3.0")]
    [InlineData("2.3.0-rc.2+meta+more", "2.3.0-rc.2")]
    public void Format_UsesInformationalVersionWithoutBuildMetadata(string informational, string expected) =>
        Assert.Equal(expected, AppVersion.Format(informational, Assembly));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("+9f6a65e")]
    public void Format_FallsBackToThreePartAssemblyVersion(string? informational) =>
        Assert.Equal("2.3.0", AppVersion.Format(informational, Assembly));

    [Fact]
    public void Format_WithoutAnyVersion_ReturnsZero() =>
        Assert.Equal("0.0.0", AppVersion.Format(null, null));

    [Fact]
    public void Display_MatchesTheBuiltVersion()
    {
        var display = AppVersion.Display;
        Assert.DoesNotContain("+", display);
        Assert.Matches(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$", display);
    }
}
