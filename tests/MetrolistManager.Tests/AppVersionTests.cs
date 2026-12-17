using MetrolistManager.Core;

namespace MetrolistManager.Tests;

public sealed class AppVersionTests
{
    [Theory]
    [InlineData("14.0.1", "14.0.1", 0)]
    [InlineData("14.0.2", "14.0.1", 1)]
    [InlineData("13.9.9", "14.0.0", -1)]
    [InlineData("14.0.0-a5", "14.0.0-a5", 0)]
    [InlineData("14.0.0-a5", "14.0.0-a4", 1)]
    [InlineData("14.0.0-a5", "14.0.0", -1)]
    [InlineData("14.0.0", "14.0.0-a5", 1)]
    [InlineData("18446744073709551615.0.0", "14.0.0", 1)]
    [InlineData("14.1.0+91e22b2", "14.1.0+0abc123", 0)]
    [InlineData("14.1.0+91e22b2", "14.0.2", 1)]
    public void Compare_orders_releases_and_alphas(string left, string right, int expected) =>
        Assert.Equal(expected, Math.Sign(AppVersion.Compare(left, right)));

    [Theory]
    [InlineData("")]
    [InlineData("14")]
    [InlineData("14.0")]
    [InlineData("14.0.0-beta1")]
    [InlineData("14.00.0")]
    [InlineData("14.0.0-a01")]
    [InlineData("18446744073709551616.0.0")]
    [InlineData("+14.0.0")]
    [InlineData("14.0.0+")]
    [InlineData("14.0.0+abc..1")]
    [InlineData("14.0.0+abc_1")]
    public void Validate_rejects_unsupported_versions(string value) =>
        Assert.Throws<ManagerException>(() => AppVersion.Validate(value));

    [Theory]
    [InlineData("0.0.0-dev", "development build")]
    [InlineData("14.0", "target version")]
    [InlineData("14.0.0-a5", "stable")]
    [InlineData("14.0.0-a5+91e22b2", "stable")]
    public void ReleaseTarget_requires_a_stable_bound_version(string version, string message)
    {
        var error = Assert.Throws<ManagerException>(() => new ReleaseTarget(version, TargetArchitecture.X64).Validate());
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseTarget_uses_the_published_asset_names()
    {
        Assert.Equal("Metrolist-Desktop-windows.zip", new ReleaseTarget("14.1.0", TargetArchitecture.X64).DesktopAssetName);
        Assert.Equal("metrolist-desktop-windows-arm64-14.1.0.zip", new ReleaseTarget("14.1.0", TargetArchitecture.Arm64).DesktopAssetName);
        Assert.Equal("v14.1.0", new ReleaseTarget("14.1.0", TargetArchitecture.Arm64).ReleaseTag);
        Assert.Equal("nightly", new ReleaseTarget("14.1.0+91e22b2", TargetArchitecture.X64).ReleaseTag);
        Assert.Throws<ManagerException>(() => new ReleaseTarget("14.1.0+91e22b2", TargetArchitecture.Arm64).Validate());
    }
}
