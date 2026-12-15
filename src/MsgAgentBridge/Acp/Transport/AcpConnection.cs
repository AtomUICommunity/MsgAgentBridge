using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MsgAgentBridge.Acp.Transport;

/// <summary>单次操作独占的 ACP v1 标准输入输出连接。客户端不开放文件、终端和交互授权功能。</summary>
internal sealed class AcpConnection : IDisposable
{
    private readonly Process process;
    private JsonElement capabilities;
    private int serial;

    /// <summary>指定桌面 CLI 在初始化响应之前是否输出服务横幅；普通 ACP 连接严格按 JSON 解析。</summary>
    internal bool HasStartupBanner { get; init; }

    /// <summary>使用安装时确定的绝对路径与固定参数启动进程，绝不执行聊天提供的命令。</summary>
    /// <param name="start">不经过 shell 的适配器启动参数。</param>
    internal AcpConnection(ProcessStartInfo start)
    {
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.StandardInputEncoding = start.StandardOutputEncoding = new UTF8Encoding(false);
        process = Process.Start(start) ?? throw new IOException("无法启动 ACP 客户端。");
        process.BeginErrorReadLine();
    }

    /// <summary>服务器是否支持只读枚举会话，未声明时不得调用列表接口。</summary>
    internal bool CanList => capabilities.TryGetProperty("sessionCapabilities", out var sessions) &&
        sessions.ValueKind == JsonValueKind.Object && sessions.TryGetProperty("list", out var value) && value.ValueKind == JsonValueKind.Object;

    /// <summary>仅在客户端明确支持按原始标识恢复时显示续发选项。</summary>
    internal bool CanLoad => capabilities.TryGetProperty("loadSession", out var load) && load.ValueKind == JsonValueKind.True;

    /// <summary>是否支持内联图片；不支持时整笔拒绝，禁止静默丢图。</summary>
    internal bool CanSendImages => capabilities.TryGetProperty("promptCapabilities", out var prompt) &&
        prompt.ValueKind == JsonValueKind.Object && prompt.TryGetProperty("image", out var image) && image.ValueKind == JsonValueKind.True;

    /// <summary>执行协议握手。需要登录时由用户在原客户端完成，不在桥接器收集凭据。</summary>
    /// <param name="token">终止本次握手。</param>
    internal async Task InitializeAsync(CancellationToken token)
    {
        var result = await RequestAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = 1, ["clientCapabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "msg-agent-bridge", ["version"] = Program.Version }
        }, token);
        if (result.GetProperty("protocolVersion").GetInt32() != 1) throw new IOException("客户端不支持 ACP v1。");
        capabilities = result.GetProperty("agentCapabilities");
    }

    /// <summary>发送单行 JSON-RPC 帧，不保留传输内容或写临时文件。</summary>
    /// <param name="message">请求或对反向请求的拒绝应答。</param>
    /// <param name="token">限制写入时间。</param>
    private async Task WriteAsync(JsonObject message, CancellationToken token)
    {
        await process.StandardInput.WriteLineAsync(message.ToJsonString().AsMemory(), token);
        await process.StandardInput.FlushAsync(token);
    }

    /// <summary>仅接收对应请求 ID 的 JSON-RPC 结果；恢复期间重放的会话通知直接丢弃。</summary>
    /// <param name="method">协议方法。</param>
    /// <param name="args">精确项目、会话或任务参数。</param>
    /// <param name="token">取消读写，调用方随即关闭进程。</param>
    /// <returns>服务端的 result 对象。</returns>
    internal async Task<JsonElement> RequestAsync(string method, JsonObject args, CancellationToken token)
    {
        int id = ++serial;
        int bannerLines = HasStartupBanner && method == "initialize" ? 32 : 0;
        await WriteAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = args }, token);
        while (true)
        {
            var line = await process.StandardOutput.ReadLineAsync(token) ??
                throw new IOException("ACP 客户端已退出。请检查版本、登录状态和启动参数。");
            if (string.IsNullOrWhiteSpace(line)) continue;
            // 启动横幅可能含临时服务密码，不记录、不显示，也不跳过损坏的 JSON 对象。
            if (bannerLines > 0 && !line.AsSpan().TrimStart().StartsWith("{"))
            {
                bannerLines--;
                continue;
            }
            var packet = JsonElement.Parse(line);
            bannerLines = 0;
            if (!packet.TryGetProperty("id", out var key)) continue;
            if (packet.TryGetProperty("method", out var callback))
            {
                // 不因聊天中的文字授予权限，也不代为批准原客户端发来的工具申请。
                if (callback.GetString() == "session/request_permission")
                    await WriteAsync(new JsonObject
                    {
                        ["jsonrpc"] = "2.0", ["id"] = JsonValue.Create(key),
                        ["result"] = new JsonObject { ["outcome"] = new JsonObject { ["outcome"] = "cancelled" } }
                    }, token);
                else
                    await WriteAsync(new JsonObject
                    {
                        ["jsonrpc"] = "2.0", ["id"] = JsonValue.Create(key),
                        ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Unsupported" }
                    }, token);
                continue;
            }
            if (key.ValueKind != JsonValueKind.Number || key.GetInt32() != id) continue;
            if (packet.TryGetProperty("error", out var error))
                throw new IOException($"ACP {method} 失败（{error.GetProperty("code")}），请检查登录与会话状态。");
            return packet.GetProperty("result");
        }
    }

    /// <summary>关闭当前操作专用的传输进程，不关闭用户已打开的客户端。</summary>
    public void Dispose()
    {
        try
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(1000)) process.Kill(true);
        }
        catch (InvalidOperationException) { /* 适配器可能自行退出。 */ }
        finally { process.Dispose(); }
    }
}
