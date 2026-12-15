using MsgAgentBridge.Startup;
using Xunit;

namespace MsgAgentBridge.Tests.Startup;

/// <summary>使用独立标识验证启动互斥和唤醒，避免触碰用户正在运行的程序。</summary>
public sealed class SingleInstanceTests
{
    /// <summary>手动重复启动只恢复原实例，登录项静默启动不打扰桌面，退出后可重新启动。</summary>
    [Fact]
    public async Task RepeatedLaunchRestoresOnlyOnExplicitRequest()
    {
        string name = Guid.NewGuid().ToString("N");
        using (var primary = SingleInstance.Start(true, name))
        {
            Assert.NotNull(primary);
            using var signals = new SemaphoreSlim(0);
            primary.Listen(() => signals.Release());
            Assert.Null(SingleInstance.Start(true, name));
            Assert.False(await signals.WaitAsync(150));
            for (int i = 0; i < 3; i++)
            {
                Assert.Null(SingleInstance.Start(false, name));
                Assert.True(await signals.WaitAsync(TimeSpan.FromSeconds(3)));
            }
        }
        using var next = SingleInstance.Start(false, name);
        Assert.NotNull(next);
    }

    /// <summary>启动尚未完成时重复打开，原实例建立界面后仍可收到通知。</summary>
    [Fact]
    public async Task PreservesActivationDuringStartup()
    {
        string name = Guid.NewGuid().ToString("N");
        using var primary = SingleInstance.Start(true, name);
        Assert.NotNull(primary);
        var activated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var launch = Task.Run(() => SingleInstance.Start(false, name));
        // 主实例尚未注册窗口时，副进程仍应能退出，唤醒信号需由主实例保留。
        Assert.Null(await launch.WaitAsync(TimeSpan.FromSeconds(3)));
        primary.Listen(() => activated.TrySetResult());
        await activated.Task.WaitAsync(TimeSpan.FromSeconds(3));
    }
}
