using System.Diagnostics;
using System.Globalization;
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
    private int bannerLines;
    private int stopped;

    /// <summary>桌面 CLI 的服务横幅可能与握手响应交错。整个连接共用一个上限。</summary>
    internal bool HasStartupBanner { get; init; }

    internal bool AllowStringIds { get; init; }
    internal TimeSpan SetupTimeout { get; init; } = Timeout.InfiniteTimeSpan;

    /// <summary>使用安装时确定的绝对路径与固定参数启动进程，绝不执行聊天提供的命令。</summary>
    /// <param name="start">不经过 shell 的适配器启动参数。</param>
    internal AcpConnection(ProcessStartInfo start)
    {
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.StandardInputEncoding = start.StandardOutputEncoding = new UTF8Encoding(false);
        process = Process.Start(start) ?? throw new IOException("无法启动 ACP 客户端。");
        process.StandardInput.NewLine = "\n";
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
        await process.StandardInput.WriteLineAsync(message.ToJsonString().AsMemory(), token).WaitAsync(token);
        await process.StandardInput.FlushAsync(token).WaitAsync(token);
    }

    /// <summary>仅接收对应请求 ID 的 JSON-RPC 结果；恢复期间重放的会话通知直接丢弃。</summary>
    /// <param name="method">协议方法。</param>
    /// <param name="args">精确项目、会话或任务参数。</param>
    /// <param name="token">取消读写，调用方随即关闭进程。</param>
    /// <param name="written">仅在整帧写入后报告进度，不代表客户端完成了任务。</param>
    /// <param name="updated">仅报告一次目标会话的轮次更新，不转发更新内容。</param>
    /// <returns>服务端的 result 对象。</returns>
    internal async Task<JsonElement> RequestAsync(string method, JsonObject args, CancellationToken token,
        Action? written = null, Action? updated = null)
    {
        token.ThrowIfCancellationRequested();
        string? stage = method switch
        {
            "initialize" => "ACP 握手",
            "session/new" => "新建对话",
            "session/load" => "恢复对话",
            "session/prompt" => "任务写入",
            _ => null
        };
        using var timeout = stage != null && SetupTimeout != Timeout.InfiniteTimeSpan
            ? CancellationTokenSource.CreateLinkedTokenSource(token) : null;
        timeout?.CancelAfter(SetupTimeout);
        var pending = timeout?.Token ?? token;
        // Windows 重定向管道可能阻塞在同步系统调用内，仅向 ReadLineAsync 传令牌无法保证退出。
        using var stop = pending.Register(StopProcess);
        try
        {
            int id = ++serial;
            Task<string?>? firstLine = null;
            if (HasStartupBanner && method == "initialize")
            {
                // 等服务开始输出再写握手，避免启动阶段消费标准输入。静默版本仍可主动握手，复用同一次读取。
                bannerLines = 32;
                firstLine = process.StandardOutput.ReadLineAsync(pending).AsTask();
                await Task.WhenAny(firstLine, Task.Delay(TimeSpan.FromSeconds(2), pending));
            }
            pending.ThrowIfCancellationRequested();
            await WriteAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = args }, pending);
            string? sessionId = null;
            if (method == "session/prompt")
            {
                timeout?.CancelAfter(Timeout.InfiniteTimeSpan);
                sessionId = args["sessionId"]!.GetValue<string>();
                bannerLines = 0;
            }
            written?.Invoke();
            return await ReadResponseAsync(method, id, firstLine, sessionId, updated, pending);
        }
        catch (Exception) when (pending.IsCancellationRequested)
        {
            // WaitAsync 可能先于取消回调返回。不能在未终止写入时同步刷新输入管道。
            StopProcess();
            token.ThrowIfCancellationRequested();
            if (method == "session/prompt") throw new TimeoutException("任务写入超时。");
            throw new TimeoutException($"{stage}超时，未发送任务。请检查桌面版登录状态和内置 CLI 版本。");
        }
    }

    private async Task<JsonElement> ReadResponseAsync(string method, int id, Task<string?>? firstLine,
        string? sessionId, Action? updated, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var read = firstLine ?? process.StandardOutput.ReadLineAsync(token).AsTask();
            var line = await read.WaitAsync(token);
            firstLine = null;
            if (line == null) throw new IOException("ACP 客户端已退出。请检查版本、登录状态和启动参数。");
            if (string.IsNullOrWhiteSpace(line)) continue;
            // 启动横幅可能含临时服务密码，不记录、不显示，也不跳过损坏的 JSON 对象。
            if (bannerLines > 0 && !line.AsSpan().TrimStart().StartsWith("{"))
            {
                bannerLines--;
                continue;
            }
            var packet = JsonElement.Parse(line);
            if (!packet.TryGetProperty("id", out var key))
            {
                if (updated != null && sessionId != null &&
                    packet.TryGetProperty("method", out var name) && name.ValueKind == JsonValueKind.String && name.ValueEquals("session/update") &&
                    packet.TryGetProperty("params", out var details) && details.ValueKind == JsonValueKind.Object &&
                    details.TryGetProperty("sessionId", out var target) && target.ValueKind == JsonValueKind.String && target.ValueEquals(sessionId))
                {
                    updated();
                    updated = null;
                }
                continue;
            }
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
            // 部分桌面 CLI 会将编号转为字符串，只允许与本次请求完全一致的十进制表示。
            var matches = key.ValueKind switch
            {
                JsonValueKind.Number => key.TryGetInt32(out var number) && number == id,
                JsonValueKind.String when AllowStringIds => key.ValueEquals(id.ToString(CultureInfo.InvariantCulture)),
                _ => false
            };
            if (!matches) continue;
            if (packet.TryGetProperty("error", out var error))
                throw new IOException($"ACP {method} 失败（{error.GetProperty("code").GetInt32()}），请检查登录与会话状态。");
            return packet.GetProperty("result");
        }
    }

    private void StopProcess()
    {
        if (Interlocked.Exchange(ref stopped, 1) != 0) return;
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { /* 进程已经退出。 */ }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or AggregateException or NotSupportedException)
        {
            try { process.Kill(); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }

    /// <summary>关闭当前操作专用的传输进程，不关闭用户已打开的客户端。</summary>
    public void Dispose()
    {
        try
        {
            if (Volatile.Read(ref stopped) == 0 && !process.HasExited)
            {
                try { process.StandardInput.Close(); }
                catch (IOException) { /* 对端已关闭管道。 */ }
                if (!process.WaitForExit(1000)) StopProcess();
            }
        }
        catch (InvalidOperationException) { /* 适配器可能自行退出。 */ }
        finally { process.Dispose(); }
    }
}
