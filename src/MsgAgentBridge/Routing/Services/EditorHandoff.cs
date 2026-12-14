using System.Diagnostics;
using System.Text.Json;
using MsgAgentBridge.Routing.Contracts;
using MsgAgentBridge.Routing.Models;

namespace MsgAgentBridge.Routing.Services;

/// <summary>仅支持交接的编辑器可打开明确的项目，不模拟点击、输入和回车。</summary>
/// <param name="name">编辑器的显示名称。</param>
/// <param name="executable">预先解析好的可执行文件。空表示只复制。</param>
/// <param name="copy">桌面剪贴板写入函数，只能在明确确认后调用。</param>
internal sealed class EditorHandoff(string name, string? executable, Func<string, Task> copy) : IAgent
{
    /// <inheritdoc/>
    public string Name => name;

    /// <inheritdoc/>
    public string Label => executable == null ? "其他客户端 · 仅复制文本" : $"{name} · 复制并打开";

    /// <inheritdoc/>
    public bool Manual => true;

    /// <inheritdoc/>
    public bool RequiresProject => executable != null;

    /// <inheritdoc/>
    public string Notice => executable == null ? "只复制任务和引用文本。请在目标客户端自行选择对话并粘贴发送。" :
        "将文本写入剪贴板并打开选定项目。请在编辑器中选择已有或新建对话，粘贴后自行发送。";

    /// <inheritdoc/>
    public Task<IReadOnlyList<Project>> ProjectsAsync(CancellationToken token)
    {
        var projects = new List<Project>();
        if (executable != null)
        {
            var config = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var folder = Path.Combine(config, name == "VS Code" ? "Code" : name, "User", "workspaceStorage");
            if (Directory.Exists(folder))
            {
                // 只读取编辑器工作区清单中的本地目录 URI，不访问扩展数据库或对话内容。
                foreach (var sub in Directory.EnumerateDirectories(folder))
                {
                    token.ThrowIfCancellationRequested();
                    var metadata = new FileInfo(Path.Combine(sub, "workspace.json"));
                    try
                    {
                        if (!metadata.Exists || metadata.Length > 65536) continue;
                        using var json = JsonDocument.Parse(File.ReadAllBytes(metadata.FullName));
                        if (!json.RootElement.TryGetProperty("folder", out var value) ||
                            value.ValueKind != JsonValueKind.String ||
                            !Uri.TryCreate(value.GetString(), UriKind.Absolute, out var uri) || !uri.IsFile || uri.IsUnc) continue;
                        var path = WorkspacePath(uri);
                        if (path != null && Directory.Exists(path) && !projects.Any(p => p.Matches(path)))
                            projects.Add(new(new DirectoryInfo(path).Name, path));
                    }
                    catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
                    {
                        // 单条工作区已损坏或正在更新时，其余目录仍可使用。
                    }
                }
            }
        }
        return Task.FromResult<IReadOnlyList<Project>>(projects.OrderBy(p => p.Name).ToList());
    }

    /// <summary>兼容编辑器的百分号编码盘符。仅接受本地绝对路径，不探测远程共享或远端工作区。</summary>
    /// <param name="uri">来自 workspace.json 的文件地址。</param>
    /// <returns>规范化的操作系统目录，不支持的地址返回空。</returns>
    internal static string? WorkspacePath(Uri uri)
    {
        if (!uri.IsAbsoluteUri || !uri.IsFile || uri.IsUnc || uri.Host.Length != 0) return null;
        var path = uri.LocalPath;
        // file:///e%3A/... 的 LocalPath 是 /e:/...，此时只去掉驱动器前多出的一条斜线。
        if (OperatingSystem.IsWindows() && path.Length >= 4 && path[0] == '/' && char.IsAsciiLetter(path[1])
            && path[2] == ':' && path[3] is '/' or '\\') path = path[1..];
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//") || path.Contains('\0')) return null;
        return Path.GetFullPath(path);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<Conversation>> ConversationsAsync(Project project, CancellationToken token) =>
        Task.FromResult<IReadOnlyList<Conversation>>([]);

    /// <inheritdoc/>
    public async Task<string> SendAsync(Forward draft, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (draft.Target.Id != null || draft.Images.Count != 0)
            throw new InvalidOperationException("手动交接仅支持文字，不能指定会话 ID 或附加图片。");
        if (executable != null && (!Path.IsPathFullyQualified(draft.Project.Root) || !Directory.Exists(draft.Project.Root)))
            throw new InvalidOperationException("所选项目目录不可用。");
        await copy(QuotedPrompt.Build(draft));
        if (executable != null)
        {
            try
            {
                using var editor = Process.Start(new ProcessStartInfo(executable)
                {
                    UseShellExecute = false, ArgumentList = { draft.Project.Root }
                });
            }
            catch (System.ComponentModel.Win32Exception e)
            {
                throw new InvalidOperationException("文本已复制，但编辑器未打开。请手动选择项目及对话。", e);
            }
        }
        return "文本已复制，尚未发送。请在目标对话中粘贴并确认发送。";
    }
}
