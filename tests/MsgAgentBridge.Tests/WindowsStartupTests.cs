using Xunit;

namespace MsgAgentBridge.Tests;

/// <summary>模拟当前用户的启动项，测试不读写实际注册表。</summary>
public sealed class WindowsStartupTests
{
    [Fact]
    public void ToggleRegistersQuotedPathAndRemovesOnlyOwnEntry()
    {
        const string path = @"C:\Apps With Spaces\current\MsgAgentBridge.exe";
        string? entry = null;
        int writes = 0;
        var startup = new WindowsStartup(path, () => entry, value => { entry = value; writes++; });
        Assert.False(startup.Enabled);
        Assert.Equal(0, writes);
        startup.SetEnabled(true);
        Assert.Equal($"\"{path}\" --start-in-tray", entry);
        Assert.True(startup.Enabled);
        startup.SetEnabled(true);
        Assert.Equal(1, writes);
        startup.SetEnabled(false);
        Assert.Null(entry);
        Assert.False(startup.Enabled);
        entry = "another copy";
        startup.SetEnabled(false);
        Assert.Equal("another copy", entry);
        Assert.Equal(2, writes);
    }

    [Fact]
    public void RefusedRegistrationDoesNotLeaveSwitchOn()
    {
        var startup = new WindowsStartup("app.exe", () => null, _ => throw new UnauthorizedAccessException());
        Assert.Throws<UnauthorizedAccessException>(() => startup.SetEnabled(true));
        Assert.False(startup.Enabled);
    }
}
