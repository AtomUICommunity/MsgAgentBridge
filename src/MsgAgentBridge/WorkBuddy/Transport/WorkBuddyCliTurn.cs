using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace MsgAgentBridge.WorkBuddy.Transport;

/// <summary>独占一次独立 CLI 进程，标准输入只写入一条图文请求，不重试或回落到其他客户端。</summary>
internal static class WorkBuddyCliTurn
{
    /// <summary>并发排空两个输出管道，要求完整成功回执和正常退出。停止等待时回收子进程。</summary>
    /// <param name="start">包含已核对工作目录和会话 ID 的启动参数。</param>
    /// <param name="id">必须与回执完全一致的桌面会话标识。</param>
    /// <param name="creating">新建尚未登记时不能引导用户查找已有的桌面对话。</param>
    /// <param name="input">单行 JSON 用户请求，只经标准输入传递。</param>
    /// <param name="setupTimeout">输入管道写入超时，避免大量图片被阻塞。</param>
    /// <param name="token">用户停止等待、退出或整轮超时的取消信号。</param>
    /// <param name="progress">仅报告阶段，不回显消息、模型输出或登录信息。</param>
    /// <exception cref="InvalidOperationException">无法确认任务完成，调用方须保留草稿。</exception>
    internal static async Task RunAsync(ProcessStartInfo start, string id, bool creating, string input, TimeSpan setupTimeout,
        CancellationToken token, IProgress<string>? progress)
    {
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.StandardInputEncoding = start.StandardOutputEncoding = new UTF8Encoding(false);
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new IOException("无法启动 CodeBuddy CLI。");
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(token);
        setup.CancelAfter(setupTimeout);
        // Windows 匿名管道写入可能在底层同步阻塞。取消时终止本次启动的进程树，解除读写等待。
        using var stop = setup.Token.Register(() => Stop(process));
        Task write = Task.CompletedTask;
        try
        {
            process.BeginErrorReadLine();
            progress?.Report("正在向独立 CodeBuddy CLI 写入图文…");
            // 大图可能填满输入管道。独立排空输出，避免双方同时等待对方读取。
            var writer = process.StandardInput;
            write = Task.Run(() => WriteAsync(writer, input, setup, progress));
            await ReadAsync(process.StandardOutput, id, setup, write, progress);
            await process.WaitForExitAsync(setup.Token);
            setup.Token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new IOException();
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidOperationException
                                      or OperationCanceledException or InvalidDataException or KeyNotFoundException
                                      or UnauthorizedAccessException)
        {
            var reason = token.IsCancellationRequested ? "已停止本轮 CLI" :
                setup.IsCancellationRequested ? "CLI 启动或写入超时" :
                error is InvalidDataException or UnauthorizedAccessException ? error.Message : "请检查 CLI 版本和登录状态";
            var recovery = creating ? $"新对话未登记到 WorkBuddy，请保留 CLI 会话 ID {id}" : $"请先核对 WorkBuddy AI 对话 {id}";
            throw new InvalidOperationException($"{reason}，未确认完成。{recovery}，避免重复发送。", error);
        }
        finally
        {
            Stop(process);
            // 进程可能在初始化前即退出。等待写端释放管道，保留读取端给出的首个错误。
            await write.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>只写一条消息并关闭输入，让 CLI 结束本轮，不再等待下一条消息。</summary>
    /// <param name="writer">进程标准输入。</param>
    /// <param name="input">一条 JSON 消息。</param>
    /// <param name="setup">完成写入后为首次加载运行时和恢复历史另设时限。</param>
    /// <param name="progress">写入成功后提示用户继续等待，不能当作执行完成。</param>
    /// <returns>写入及关闭输入管道的完成任务。</returns>
    private static async Task WriteAsync(StreamWriter writer, string input, CancellationTokenSource setup,
        IProgress<string>? progress)
    {
        await writer.WriteLineAsync(input.AsMemory(), setup.Token);
        writer.Close();
        // CLI 冷启动及加载桌面历史可能超过一次管道写入时限，仍允许用户随时停止等待。
        setup.CancelAfter(TimeSpan.FromSeconds(90));
        progress?.Report("图文已写入，等待 CodeBuddy CLI 启动…");
    }

    /// <summary>核对流式事件。认证失败也可能退出码为零，不能把启动、部分文本或单独的会话 ID 当作成功。</summary>
    /// <param name="output">当前进程的 UTF-8 标准输出。</param>
    /// <param name="id">已确认的目标会话。</param>
    /// <param name="setup">收到对应会话的初始化事件后取消启动定时器，长任务可由用户主动停止。</param>
    /// <param name="write">输入完成前即使提前收到初始化事件也不能解除写入时限。</param>
    /// <param name="progress">阶段提示，不包含原始事件。</param>
    /// <exception cref="InvalidDataException">登录失败、会话错配或缺失成功终态。</exception>
    private static async Task ReadAsync(StreamReader output, string id, CancellationTokenSource setup,
        Task write, IProgress<string>? progress)
    {
        var initialized = false;
        var complete = false;
        var auth = false;
        long characters = 0;
        var throttle = new Stopwatch();
        while (await output.ReadLineAsync(setup.Token) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var row = doc.RootElement;
            var type = row.GetProperty("type").GetString();
            if (row.TryGetProperty("session_id", out var session) && !session.ValueEquals(id))
                throw new InvalidDataException("CLI 返回了其他会话");
            // 仅用于失败时给出登录指引。普通回复引用这些文字不会导致成功请求被误判。
            auth |= line.Contains("Authentication required", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("/login", StringComparison.OrdinalIgnoreCase);
            if (type == "error" || type == "result" && (!row.TryGetProperty("is_error", out var failed) ||
                failed.ValueKind != JsonValueKind.False || !row.GetProperty("subtype").ValueEquals("success")))
            {
                if (auth) throw new UnauthorizedAccessException("请在独立 codebuddy 中执行 /login 登录同一账号");
                throw new InvalidDataException("独立 CLI 未成功执行，请检查目标会话及账号权限");
            }
            if (type == "system" && row.TryGetProperty("subtype", out var kind) && kind.ValueEquals("init"))
            {
                if (initialized || session.ValueKind != JsonValueKind.String) throw new IOException();
                await write;
                initialized = true;
                setup.CancelAfter(Timeout.InfiniteTimeSpan);
                progress?.Report("CLI 已连接，等待 AI 响应…");
            }
            if (initialized && !complete && progress != null)
            {
                // 仅统计可见文本增量，不投影推理、工具参数或原始事件，避免逐字刷新界面。
                if (type == "stream_event" && row.TryGetProperty("event", out var evt) &&
                    evt.ValueKind == JsonValueKind.Object && evt.TryGetProperty("delta", out var delta) &&
                    delta.ValueKind == JsonValueKind.Object && delta.TryGetProperty("type", out var tag) &&
                    tag.ValueEquals("text_delta") && delta.TryGetProperty("text", out var text) &&
                    text.ValueKind == JsonValueKind.String)
                {
                    characters += text.GetString()!.Length;
                    if (!throttle.IsRunning || throttle.ElapsedMilliseconds >= 400)
                    {
                        progress.Report($"AI 正在回复，已接收 {characters} 个字符");
                        throttle.Restart();
                    }
                }
                if (type == "assistant" && row.TryGetProperty("message", out var message) &&
                    message.ValueKind == JsonValueKind.Object && message.TryGetProperty("content", out var blocks) &&
                    blocks.ValueKind == JsonValueKind.Array && blocks.EnumerateArray().Any(block =>
                        block.ValueKind == JsonValueKind.Object && block.TryGetProperty("type", out var t) && t.ValueEquals("tool_use")))
                    progress.Report("AI 已请求工具，等待结果…");
                if (type == "user" && row.TryGetProperty("message", out var reply) &&
                    reply.ValueKind == JsonValueKind.Object && reply.TryGetProperty("content", out var results) &&
                    results.ValueKind == JsonValueKind.Array && results.EnumerateArray().Any(block =>
                        block.ValueKind == JsonValueKind.Object && block.TryGetProperty("type", out var t) && t.ValueEquals("tool_result")))
                    progress.Report("已收到工具结果，等待 AI 继续…");
                if (type == "control_request")
                    progress.Report("CLI 正在请求交互，桥接器不会自动批准。");
            }
            if (type == "result")
            {
                if (!initialized || complete || session.ValueKind != JsonValueKind.String) throw new IOException();
                complete = true;
                setup.CancelAfter(TimeSpan.FromSeconds(30));
                progress?.Report("已收到最终结果，正在确认 CLI 退出…");
            }
        }
        if (!complete) throw new IOException();
    }

    /// <summary>只终止本次投递创建的进程树。退出与取消并发时允许进程已结束。</summary>
    /// <param name="process">本轮独占的 CLI 进程。</param>
    private static void Stop(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
}
