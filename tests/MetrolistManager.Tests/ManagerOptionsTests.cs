using MetrolistManager.Core;

namespace MetrolistManager.Tests;

public sealed class ManagerOptionsTests
{
    [Theory]
    [InlineData("unknown", "--silent")]
    [InlineData("install", "--bogus", "--silent")]
    [InlineData("install", "--silent", "--bogus")]
    [InlineData("uninstall", "--purge-data=maybe", "--silent")]
    [InlineData("install", "--silent", "leftover")]
    [InlineData("update", "--pid", "4294967296", "--silent")]
    [InlineData("install", "--purge-data", "--silent")]
    public void Errors_keep_a_requested_silent_mode(params string[] arguments)
    {
        Assert.False(ManagerOptions.TryParse(arguments, out var options, out _));
        Assert.True(options.Silent);
    }

    [Fact]
    public void Silent_false_is_honored()
    {
        Assert.True(ManagerOptions.TryParse(["install", "--silent=false"], out var options, out _));
        Assert.False(options.Silent);
    }

    [Fact]
    public void Explicit_booleans_are_tracked()
    {
        Assert.True(ManagerOptions.TryParse(["repair", "--desktop-shortcut=false", "--launch=false"], out var options, out _));
        Assert.True(options.DesktopSet);
        Assert.False(options.DesktopShortcut);
        Assert.False(options.Launch);
    }

    [Fact]
    public void Install_is_the_default_command_and_accepts_go_flag_forms()
    {
        Assert.True(ManagerOptions.TryParse(["-install-dir", @"D:\Apps\Metrolist", "--desktop-shortcut"], out var options, out _));
        Assert.Equal(ManagerCommand.Install, options.Command);
        Assert.Equal(@"D:\Apps\Metrolist", options.InstallRoot);
        Assert.True(options.RootSet);
        Assert.True(options.DesktopShortcut);
        Assert.True(options.Launch);
    }

    [Fact]
    public void Update_reads_the_desktop_process_id()
    {
        // Metrolist Desktop's updater launches exactly this command line.
        Assert.True(ManagerOptions.TryParse(["update", "--pid", "4242"], out var options, out _));
        Assert.Equal(ManagerCommand.Update, options.Command);
        Assert.Equal(4242u, options.RunningPid);
    }

    [Fact]
    public void The_worker_reads_its_parent_and_identity()
    {
        Assert.True(ManagerOptions.TryParse(
            ["uninstall-worker", "--install-dir", @"C:\Metrolist", "--parent-pid", "42", "--installation-id", "0123456789abcdef0123456789abcdef", "--silent"],
            out var options, out _));
        Assert.Equal(42u, options.ParentPid);
        Assert.Equal(0u, options.RunningPid);
        Assert.Equal("0123456789abcdef0123456789abcdef", options.InstallationId);
    }

    [Theory]
    [InlineData("install", "--pid", "0")]
    [InlineData("uninstall", "--install-dir", @"C:\Wrong")]
    [InlineData("uninstall", "--launch=false")]
    [InlineData("install", "--purge-data")]
    [InlineData("repair", "--parent-pid", "1")]
    [InlineData("uninstall", "--installation-id", "0123456789abcdef0123456789abcdef")]
    [InlineData("--purge-data")]
    [InlineData("update", "--pid")]
    [InlineData("install", "---silent")]
    public void Flags_that_a_command_ignores_are_rejected(params string[] arguments) =>
        Assert.False(ManagerOptions.TryParse(arguments, out _, out _));
}
