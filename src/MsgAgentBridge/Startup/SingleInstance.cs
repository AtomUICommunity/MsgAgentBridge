using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace MsgAgentBridge.Startup;

/// <summary>同一用户的安装版和便携版共享启动标识，重复启动只向原窗口发送唤醒信号。</summary>
internal sealed class SingleInstance : IDisposable
{
    private const byte Activate = 1;
    private readonly Mutex lifetime;
    private readonly CancellationTokenSource closing = new();
    private readonly TaskCompletionSource<Action> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task listener;

    /// <summary>使用管道所属进程的系统标识授权前台激活，不接受调用方提供的进程号。</summary>
    /// <param name="handle">已连接到本机当前用户的管道句柄。</param>
    /// <param name="processId">原有实例的进程号。</param>
    /// <returns>系统成功识别服务端时为真。</returns>
    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle handle, out uint processId);

    /// <summary>将用户本次手动打开程序的前台激活权限交给原有窗口。</summary>
    /// <param name="processId">原有实例的进程号。</param>
    /// <returns>系统允许该进程激活窗口时为真。</returns>
    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);

    /// <summary>在创建 UI 前建立当前用户专用的管道，接住主窗口尚未就绪时的第二次启动。</summary>
    /// <param name="gate">本进程创建的命名互斥量，存活至桌面生命周期结束。</param>
    /// <param name="name">同一用户及桌面会话内稳定的管道名。</param>
    private SingleInstance(Mutex gate, string name)
    {
        lifetime = gate;
        listener = ListenAsync(name, closing.Token);
    }

    /// <summary>争取唯一启动权。显式启动时通知现有实例，开机托盘启动则安静退出。</summary>
    /// <param name="background">本次启动是否由后台登录项触发。</param>
    /// <param name="appId">跨版本固定的应用标识，测试可传入独立名称。</param>
    /// <returns>首个实例返回需持续持有的对象，其他实例返回空且不初始化 Avalonia。</returns>
    internal static SingleInstance? Start(bool background, string appId = "MsgAgentBridge")
    {
        // Windows 每个桌面会话独立。Unix 终端和桌面启动器可能属于不同进程会话，按用户共享。
        using var process = Process.GetCurrentProcess();
        int session = OperatingSystem.IsWindows() ? process.SessionId : 0;
        var identity = Encoding.UTF8.GetBytes($"{appId}/{Environment.UserDomainName}/{Environment.UserName}/{session}");
        string name = "MsgAgentBridge-" + Convert.ToHexString(SHA256.HashData(identity).AsSpan(0, 12));
        var options = new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = OperatingSystem.IsWindows() };
        var gate = new Mutex(false, name, options, out bool created);
        if (created)
        {
            try { return new SingleInstance(gate, name); }
            catch { gate.Dispose(); throw; }
        }
        gate.Dispose();
        if (!background) Notify(name);
        return null;
    }

    /// <summary>仅向本机同一用户的实例写入一个固定字节，管道忙或主进程正在退出时也不重复启动。</summary>
    /// <param name="name">主实例的管道名。</param>
    private static void Notify(string name)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", name, PipeDirection.Out,
                PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
            client.Connect(1500);
            if (OperatingSystem.IsWindows() && GetNamedPipeServerProcessId(client.SafePipeHandle, out uint pid))
                AllowSetForegroundWindow(pid);
            // 已建立连接的原进程也可能无响应，不能让第二个进程一直卡在写入阶段。
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            client.WriteAsync(new byte[] { Activate }, timeout.Token).AsTask().GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            // 唤醒失败不能绕过单实例限制，也不能强制结束持有草稿的进程。
        }
    }

    /// <summary>在主窗口初始化后接收唤醒请求，每个实例只允许注册一次。</summary>
    /// <param name="restore">将窗口恢复操作投递到界面线程的回调。</param>
    internal void Listen(Action restore)
    {
        ready.TrySetResult(restore);
    }

    /// <summary>串行处理本地激活信号，短连接只允许一次请求，空连接超时后继续接受下一次启动。</summary>
    /// <param name="name">仅供本用户唤醒当前应用的管道名。</param>
    /// <param name="token">桌面退出时取消等待。</param>
    /// <returns>退出时完成的监听任务。</returns>
    private async Task ListenAsync(string name, CancellationToken token)
    {
        var request = new byte[1];
        while (!token.IsCancellationRequested)
        {
            try
            {
                // 每次使用新管道，避免客户端提前退出时复用已断开的句柄导致连续失败。
                using var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(1000);
                if (await pipe.ReadAsync(request, timeout.Token).ConfigureAwait(false) != 1 || request[0] != Activate)
                    continue;
                // 先接收信号让副进程及时退出，主窗口准备就绪后再恢复，避免阻塞界面初始化。
                var restore = await ready.Task.WaitAsync(token).ConfigureAwait(false);
                if (!token.IsCancellationRequested) restore();
            }
            catch (OperationCanceledException) { /* 退出或本次连接超时。 */ }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // 连接被中断或管道暂时不可用时退避，不能阻塞 UI 或忙等。
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
    }

    /// <summary>停止监听并释放管道，最后放开启动权，确保后续启动可以接管。</summary>
    public void Dispose()
    {
        closing.Cancel();
        try { listener.GetAwaiter().GetResult(); }
        finally
        {
            closing.Dispose();
            lifetime.Dispose();
        }
    }
}
