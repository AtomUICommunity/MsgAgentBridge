using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MsgAgentBridge.Codex.Transport;

/// <summary>一次操作独享一个 stdio 会话。串行请求，同时缓冲先于响应到达的完成事件。</summary>
internal sealed class AppServer : IDisposable
{
    private readonly Process process;
    private readonly List<JsonElement> completions = [];
    private int serial;

    /// <summary>启动本地可执行文件，参数恒定。聊天、项目路径都不经命令行或 shell。</summary>
    /// <exception cref="InvalidOperationException">未找到可启动的 Codex CLI。</exception>
    internal AppServer()
    {
        var encoding = new UTF8Encoding(false);
        var file = CodexExecutable.Resolve();
        try
        {
            process = Process.Start(new ProcessStartInfo(file, "app-server")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = encoding, StandardOutputEncoding = encoding
            })!;
            // 丢弃诊断输出，防止写满管道阻塞，也不把原文落入日志。
            process.BeginErrorReadLine();
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new InvalidOperationException($"无法启动 {file}（系统错误 {e.NativeErrorCode}）。请检查文件和执行权限。", e);
        }
    }

    /// <summary>协商本机项目元数据接口；旧服务端不支持项目列表时由上层处理。</summary>
    /// <param name="token">限制握手等待时间。</param>
    internal async Task ConnectAsync(CancellationToken token)
    {
        await CallAsync("initialize", new JsonObject
        {
            ["clientInfo"] = new JsonObject { ["name"] = "msg_agent_bridge", ["title"] = "MsgAgentBridge", ["version"] = Program.Version },
            ["capabilities"] = new JsonObject { ["experimentalApi"] = true }
        }, token);
        await WriteAsync(new JsonObject { ["method"] = "initialized", ["params"] = new JsonObject() }, token);
    }

    /// <summary>编码一条换行分隔的 JSON 请求，不保留明文临时文件。</summary>
    /// <param name="message">待传输对象。</param>
    /// <param name="token">取消写入。</param>
    private async Task WriteAsync(JsonObject message, CancellationToken token)
    {
        await process.StandardInput.WriteLineAsync(message.ToJsonString().AsMemory(), token);
        await process.StandardInput.FlushAsync(token);
    }

    /// <summary>等待一个响应或通知，同时明确拒绝服务端权限、交互及工具请求。</summary>
    /// <param name="token">取消读取，调用方随后关闭会话。</param>
    /// <returns>无需客户端应答的消息。</returns>
    private async Task<JsonElement> ReadAsync(CancellationToken token)
    {
        while (true)
        {
            var line = await process.StandardOutput.ReadLineAsync(token)
                ?? throw new IOException("Codex 进程已退出，请检查 CLI 配置。");
            var message = JsonElement.Parse(line);
            if (!message.TryGetProperty("method", out var method)) return message;
            if (message.TryGetProperty("id", out var id))
            {
                await WriteAsync(new JsonObject
                {
                    ["id"] = JsonValue.Create(id),
                    ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Interactive requests disabled" }
                }, token);
            }
            else if (method.GetString() == "turn/completed")
                completions.Add(message.GetProperty("params"));
            // 忽略流式输出，既不渲染也不持久化对话响应。
            if (method.GetString() == "turn/completed") return message;
        }
    }

    /// <summary>只接受当前请求 ID 对应的结果，排除交错通知和反向请求。</summary>
    /// <param name="method">App Server 方法名。</param>
    /// <param name="args">协议参数。</param>
    /// <param name="token">取消写入或等待。</param>
    /// <returns>服务端 result 节点。</returns>
    /// <exception cref="ServerError">服务端返回协议错误。</exception>
    internal async Task<JsonElement> CallAsync(string method, JsonObject args, CancellationToken token)
    {
        int id = ++serial;
        await WriteAsync(new JsonObject { ["method"] = method, ["id"] = id, ["params"] = args }, token);
        while (true)
        {
            var response = await ReadAsync(token);
            if (!response.TryGetProperty("id", out var key) || key.ValueKind != JsonValueKind.Number || key.GetInt32() != id) continue;
            if (response.TryGetProperty("error", out var error))
                throw new ServerError(method, error.GetProperty("code").GetInt32());
            return response.GetProperty("result");
        }
    }

    /// <summary>只有完全相同的线程和轮次才结束等待，避免错误地报告投递成功。</summary>
    /// <param name="thread">已校验的目标线程。</param>
    /// <param name="turn">turn/start 返回的轮次。</param>
    /// <param name="token">取消等待，不进行重发。</param>
    /// <returns>completed、failed 或 interrupted 等终态。</returns>
    internal async Task<string> WaitAsync(string thread, string turn, CancellationToken token)
    {
        while (true)
        {
            foreach (var item in completions)
            {
                var result = item.GetProperty("turn");
                if (item.GetProperty("threadId").GetString() == thread && result.GetProperty("id").GetString() == turn)
                    return result.GetProperty("status").GetString()!;
            }
            completions.Clear();
            await ReadAsync(token);
        }
    }

    /// <summary>先以输入结束通知服务端清理，再回收本次创建的子进程。</summary>
    public void Dispose()
    {
        try
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(1000)) process.Kill(true);
        }
        catch (InvalidOperationException) { /* 服务端可能先行退出。 */ }
        finally { process.Dispose(); }
    }
}
