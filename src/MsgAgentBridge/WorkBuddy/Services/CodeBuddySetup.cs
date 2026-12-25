using System.Diagnostics;
using System.Text.Json;
using MsgAgentBridge.Acp.Transport;

namespace MsgAgentBridge.WorkBuddy.Services;

/// <summary>定位独立 CLI，在不创建任务的前提下检查账号，登录交给用户在官方终端中完成。</summary>
/// <param name="data">发送时使用的 WorkBuddy AI 数据根目录。</param>
/// <param name="directory">桥接器管理的独立工具目录，与项目和聊天记录分离。</param>
/// <param name="discover">重新查找原生安装和 npm 全局安装的入口。</param>
/// <param name="client">可替换的安装包下载客户端，测试使用本地模拟响应。</param>
internal sealed class CodeBuddySetup(string data, string directory, Func<Func<ProcessStartInfo>?> discover,
    HttpClient? client = null)
{
    // 版本和校验列表必须来自官方发布地址，限制文本响应大小，不跟随跨站重定向。
    private static readonly HttpClient Downloads = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        MaxResponseContentBufferSize = 1024 * 1024,
        Timeout = TimeSpan.FromMinutes(5)
    };

    /// <summary>用户主动点击安装时才访问网络，安装结束后重新发现入口。</summary>
    internal CodeBuddyInstaller Installer { get; } = new(directory, client ?? Downloads);

    /// <summary>没有桌面数据时先引导启动 WorkBuddy AI，避免检测动作建立空的桌面目录。</summary>
    internal bool HasDesktopData => Directory.Exists(data);

    /// <summary>优先使用已经通过校验的私有安装，缺少时扫描用户原有的独立 CLI。</summary>
    /// <returns>启动参数工厂，未安装时为空。</returns>
    internal Func<ProcessStartInfo>? Find() => File.Exists(Installer.Executable)
        ? () => new ProcessStartInfo(Installer.Executable) : discover();

    /// <summary>仅向独立 CLI 查询当前用户，不读取登录文件、不创建会话、不发送模型请求。</summary>
    /// <param name="launch">本次扫描得到的绝对入口。</param>
    /// <param name="token">界面切换、退出或超时后中断握手并回收探测进程。</param>
    /// <returns>仅将当前用户标识用于比对桌面索引，不显示账号资料或写入日志。</returns>
    internal async Task<string?> GetUserAsync(Func<ProcessStartInfo> launch, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = launch();
        start.WorkingDirectory = Directory.CreateDirectory(Path.Join(directory, "login")).FullName;
        start.Environment["CODEBUDDY_CONFIG_DIR"] = data;
        foreach (var arg in new[] { "--acp", "--setting-sources", "user", "--strict-mcp-config",
                     "--mcp-config", "{\"mcpServers\":{}}", "--tools", "" })
            start.ArgumentList.Add(arg);
        // 握手成功只能说明 CLI 可通信。独立 CLI 的用户信息扩展在未登录时返回空对象。
        using var connection = new AcpConnection(start) { AllowStringIds = true };
        await connection.InitializeAsync(token);
        var result = await connection.RequestAsync("_codebuddy.ai/getUserInfo", new(), token);
        if (!result.TryGetProperty("userInfo", out var user) || user.ValueKind == JsonValueKind.Null) return null;
        var id = user.GetProperty("userId");
        var value = id.ValueKind == JsonValueKind.Number ? id.GetRawText() : id.GetString();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>仅对 Windows 已验证的单账号桌面索引启用实验性新建。检测阶段只读。</summary>
    internal WorkBuddyIndex? FindIndex(string user)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var index = new WorkBuddyIndex(Path.Join(data, "workbuddy.db"),
            Path.Join(directory, "backups", "WorkBuddy"), user);
        return index.Available(user) ? index : null;
    }

    /// <summary>打开独立的交互式登录终端，不重定向终端输入输出，不接收验证码或令牌。</summary>
    /// <param name="launch">与检测时相同的独立 CLI 入口，不传入任何聊天或项目内容。</param>
    internal void OpenLogin(Func<ProcessStartInfo> launch)
    {
        var start = LoginStart(launch(), Directory.CreateDirectory(Path.Join(directory, "login")).FullName);
        using var process = Process.Start(start) ?? throw new IOException("登录窗口无法打开。");
    }

    /// <summary>使用独立终端展示官方登录向导。仅传固定选项和已发现的程序路径，不拼接 shell 命令。</summary>
    /// <param name="cli">原生程序，或 Windows 上由 Node 启动的 npm 脚本。</param>
    /// <param name="cwd">独立登录工作目录。</param>
    /// <returns>由操作系统显示的可交互终端配置。</returns>
    internal static ProcessStartInfo LoginStart(ProcessStartInfo cli, string cwd)
    {
        var terminal = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WindowsApps", "wt.exe");
        if (OperatingSystem.IsMacOS())
            return new ProcessStartInfo("/usr/bin/open") { WorkingDirectory = cwd, ArgumentList = { "-a", "Terminal", cli.FileName } };

        cli.ArgumentList.Add("--setting-sources");
        cli.ArgumentList.Add("user");
        cli.ArgumentList.Add("--strict-mcp-config");
        cli.WorkingDirectory = cwd;
        if (OperatingSystem.IsWindows() && !File.Exists(terminal))
        {
            cli.UseShellExecute = true;
            return cli;
        }
        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo(terminal) { ArgumentList = { "-w", "new", "new-tab", "--title", "CodeBuddy", "-d", cwd } }
            : new ProcessStartInfo(File.Exists("/usr/bin/x-terminal-emulator") ? "/usr/bin/x-terminal-emulator" : "xterm")
                { ArgumentList = { "-e" } };
        start.WorkingDirectory = cwd;
        start.ArgumentList.Add(cli.FileName);
        foreach (var arg in cli.ArgumentList) start.ArgumentList.Add(arg);
        return start;
    }
}
