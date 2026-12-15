using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MsgAgentBridge.Capture.Contracts;
using MsgAgentBridge.Capture.Models;
using MsgAgentBridge.Capture.Services;
using MsgAgentBridge.Routing.Contracts;
using MsgAgentBridge.Routing.Models;

namespace MsgAgentBridge.Presentation.ViewModels;

/// <summary>管理编辑、目标选择和投递。所有用户可见状态在桌面线程修改。</summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly IImporter importer;
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? query;
    private IAgent? selectedAgent;
    private Project? selectedProject;

    /// <summary>悬浮按钮在当前批次提取过程中提供取消入口并显示已核实数量。</summary>
    [ObservableProperty]
    public partial string CaptureCaption { get; set; } = "转发到 AI";

    /// <summary>Windows 主窗口在最小化或关闭时收至托盘。</summary>
    public bool CanMinimizeToTray => OperatingSystem.IsWindows();

    /// <summary>注册候选客户端和由视图层提供的显式导入能力，初始化时不读剪贴板。</summary>
    /// <param name="agents">已安装的适配器，首项为默认客户端。</param>
    /// <param name="importer">用户触发的系统输入接口。</param>
    public MainViewModel(IReadOnlyList<IAgent> agents, IImporter importer)
    {
        Agents = agents;
        this.importer = importer;
        selectedAgent = agents.First();
    }

    /// <summary>可供选择的本地 Agent，发送期间禁止切换。</summary>
    public IReadOnlyList<IAgent> Agents { get; }

    /// <summary>切换客户端立即清空该客户端原有的项目及会话。</summary>
    public IAgent? SelectedAgent
    {
        get => selectedAgent;
        set
        {
            if (SetProperty(ref selectedAgent, value))
            {
                OnPropertyChanged(nameof(AgentHint));
                OnPropertyChanged(nameof(SendLabel));
                OnPropertyChanged(nameof(NeedsThread));
                Receipt = "";
                ReceiptLink = null;
                _ = LoadAsync(null);
            }
        }
    }

    /// <summary>手动交接不展示无法核实的历史会话选择器。</summary>
    public bool NeedsThread => SelectedAgent?.Manual == false;

    /// <summary>最终按钮描述真实操作，复制文本时避免声称已投递。</summary>
    public string SendLabel => SelectedAgent?.Manual == true
        ? SelectedAgent.RequiresProject ? "复制并打开项目" : "复制文本"
        : "发送";

    /// <summary>随客户端切换解释目录归属、能力和权限差异。</summary>
    public string AgentHint => SelectedConversation?.DirectoryOnly == true
        ? $"此对话按目录匹配，请核对工作目录。{SelectedAgent?.Notice}"
        : SelectedAgent?.Notice ?? "";

    /// <summary>项目更改时取消旧请求。列表从不默认选中已有对话。</summary>
    public Project? SelectedProject
    {
        get => selectedProject;
        set
        {
            if (SetProperty(ref selectedProject, value)) _ = LoadAsync(value, false);
        }
    }

    /// <summary>已确认选择顺序的图片，发送前可逐张删除。</summary>
    public ObservableCollection<Picture> Pictures { get; } = [];

    [ObservableProperty] private IReadOnlyList<Project> projects = [];
    [ObservableProperty] private IReadOnlyList<Conversation> conversations = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(AgentHint))] private Conversation? selectedConversation;
    [ObservableProperty] private string quote = "";
    [ObservableProperty] private string instruction = "";
    [ObservableProperty] private string status = "仅在你点击粘贴或导入时读取内容。";
    [ObservableProperty] private bool busy;
    [ObservableProperty] private bool loading;
    [ObservableProperty] private bool floating = OperatingSystem.IsWindows();
    [ObservableProperty] private string receipt = "";
    [ObservableProperty] private Uri? receiptLink;

    /// <summary>刷新当前客户端的项目列表，避免沿用旧的投递目标。</summary>
    [RelayCommand]
    private Task RefreshAsync() => LoadAsync(null);

    /// <summary>切换项目时清空旧会话，异步结果仅写回发起请求的当前选择。</summary>
    /// <param name="project">请求的项目，清空选择时为空。</param>
    /// <param name="reload">是否重载完整项目列表。</param>
    private async Task LoadAsync(Project? project, bool reload = true)
    {
        query?.Cancel();
        query = null;
        SelectedConversation = null;
        Conversations = [];
        Loading = false;
        if (reload)
        {
            SetProperty(ref selectedProject, null, nameof(SelectedProject));
            Projects = [];
        }
        if (SelectedAgent is not { } agent || (!reload && project == null)) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        request.CancelAfter(TimeSpan.FromSeconds(45));
        query = request;
        Loading = true;
        Status = reload ? "正在获取本地项目…" : "正在核对项目对话…";
        try
        {
            if (project == null)
            {
                var items = await Task.Run(() => agent.ProjectsAsync(request.Token));
                if (query != request) return;
                Projects = items;
                Status = !agent.RequiresProject ? agent.Notice :
                    items.Count == 0 ? "未列出项目，请用「选择目录」指定本地项目。" :
                    agent.Name == "Codex" ? $"已加载 {items.Count(p => p.Id != null)} 个项目、{items.Count(p => p.Id == null)} 个独立目录。请选择项目。" :
                    $"已加载 {items.Count} 个目录，请选择项目。";
            }
            else
            {
                var items = await Task.Run(() => agent.ConversationsAsync(project, request.Token));
                if (query != request) return;
                Conversations = [new("＋ 在此项目中新建对话"), .. items];
                Status = agent.Manual ? agent.Notice : $"可续发 {items.Count} 个已有对话，也可新建对话。";
            }
        }
        catch (Exception e)
        {
            if (query == request) Status = Describe(e);
        }
        finally
        {
            if (query == request) { query = null; Loading = false; }
        }
    }

    /// <summary>统一处理取消及本地异常，保留用户草稿，不输出底层通信报文。</summary>
    /// <param name="error">导入、项目查询或投递失败原因。</param>
    /// <returns>面向用户的恢复提示。</returns>
    private static string Describe(Exception error) => error switch
    {
        OperationCanceledException => "操作已取消或超时，请刷新后核对。",
        System.Text.Json.JsonException or KeyNotFoundException => "Codex 响应不兼容，请检查 CLI 版本。",
        _ => error.Message
    };

    /// <summary>选择无项目记录的目录；已有注册根优先使用项目身份，多重归属时要求手选。</summary>
    [RelayCommand]
    private async Task ChooseFolderAsync()
    {
        if (Busy) return;
        try
        {
            if (await importer.FolderAsync() is not { } path) return;
            var matches = Projects.Where(p => p.Id != null && p.Matches(path)).ToArray();
            if (matches.Length > 1) { SelectedProject = null; Status = "此目录关联多个项目，请从列表选择。"; return; }
            var project = matches.FirstOrDefault() ?? Projects.FirstOrDefault(p => p.Matches(path))
                ?? new Project(new DirectoryInfo(path).Name, path);
            if (!Projects.Contains(project)) Projects = [project, .. Projects];
            SelectedProject = project;
        }
        catch (Exception e) { Status = Describe(e); }
    }

    /// <summary>手动粘贴时才读取系统剪贴板，在已有草稿后追加。</summary>
    [RelayCommand]
    private Task PasteAsync() => ImportAsync(false, null);

    /// <summary>打开文件选择器，允许批量插入文本和图片。</summary>
    [RelayCommand]
    private Task FilesAsync() => ImportAsync(true, null);

    /// <summary>优先导入本次原生复制或用户点击后明确识别的勾选气泡。两者都失败时不读取旧剪贴板。</summary>
    /// <param name="stamp">成功复制时为非零序号，否则为零。</param>
    /// <param name="batch">本机批量提取结果，没有勾选气泡时为空。</param>
    internal Task FromToolbarAsync(uint stamp, ImportBatch? batch = null, string? failure = null)
    {
        if (batch != null) return ImportAsync(false, null, batch);
        if (stamp != 0) return ImportAsync(false, stamp);
        Status = failure ?? "未能确认勾选范围。请让所选消息和多选工具栏完整可见后重试，也可批量粘贴或导入。";
        return Task.CompletedTask;
    }

    /// <summary>将单批输入整体校验后追加，取消或超限不改动之前的草稿。</summary>
    /// <param name="files">为真时仅访问显式选择的文件。</param>
    /// <param name="stamp">自动复制时对应的剪贴板序号，手动粘贴为空。</param>
    /// <param name="captured">已核对范围的本机识别结果，存在时不调用系统剪贴板。</param>
    private async Task ImportAsync(bool files, uint? stamp, ImportBatch? captured = null)
    {
        if (Busy) return;
        Busy = true;
        try
        {
            ImportBatch? batch = captured ?? (files ? await importer.FilesAsync() : await importer.PasteAsync(stamp));
            if (batch == null) return;
            string next = string.Join(Environment.NewLine, new[] { Quote, batch.Text }.Where(t => t.Length > 0));
            if (next.Length > 50000 || batch.Images.Count + Pictures.Count > 8 ||
                batch.Images.Sum(b => b.Length) + Pictures.Sum(p => p.Bytes.Length) > 12 * 1024 * 1024)
                throw new InvalidDataException("每次最多 5 万字、8 张图片，图片合计不超过 12 MB。");
            var added = batch.Images.Select(b => new Picture(b)).ToList();
            Quote = next;
            foreach (var item in added) Pictures.Add(item);
            Status = batch.NativeSelection ? $"系统选区直接返回了 {batch.SelectedCount} 条消息。请核对数量和顺序。"
                : batch.CompleteSelection
                ? ClipboardStatus(batch)
                : captured != null
                ? $"仅导入当前可见的 {batch.SelectedCount} 条勾选消息。请核对范围，缺少的内容可手动粘贴或导入。"
                : stamp.HasValue ? "已通过原生批量复制导入。请核对首尾消息、数量和图片。"
                : "已追加到预览，请核对消息范围、顺序和图片。";
        }
        catch (Exception e) { CaptureTrace.Fail("import", e); Status = Describe(e); }
        finally { Busy = false; }
    }

    /// <summary>显示实际导入数量和图片来源，区分原始剪贴板图像、界面预览图和缺失附件。</summary>
    /// <param name="batch">已确认的单次客户端复制结果。</param>
    /// <returns>供用户在转发前核对的简短提示。</returns>
    private static string ClipboardStatus(ImportBatch batch)
    {
        var text = $"批量复制导入了 {batch.SelectedCount} 条，附图 {batch.Images.Count} 张。";
        if (batch.PreviewImages > 0) text += $"其中 {batch.PreviewImages} 张是预览图。";
        int photos = batch.MissingImages - batch.MissingStickers;
        if (photos > 0) text += $"缺 {photos} 张图片。";
        if (batch.MissingStickers > 0) text += $"{batch.MissingStickers} 个表情仅保留标记。";
        if (batch.OmittedVideos > 0) text += $"{batch.OmittedVideos} 个视频仅保留标记。";
        return batch.MissingImages > 0 || batch.OmittedVideos > 0 ? text : text + "请核对勾选数量和顺序。";
    }

    /// <summary>删除当前图片，使其不再包含在发送内容中。</summary>
    /// <param name="item">预览列表中的被选缩略图。</param>
    [RelayCommand]
    private void Remove(Picture item)
    {
        if (!Busy && Pictures.Remove(item)) item.Dispose();
    }

    /// <summary>清空草稿，释放所有缩略图。成功发送后自动执行。</summary>
    [RelayCommand]
    private void Clear()
    {
        foreach (var picture in Pictures) picture.Dispose();
        Pictures.Clear();
        Quote = Instruction = "";
    }

    /// <summary>点击发送时校验目标并提交当前图文。投递失败保留草稿，收到完成回执后清空。</summary>
    [RelayCommand]
    private async Task SendAsync()
    {
        if (Busy || Loading) return;
        if (string.IsNullOrWhiteSpace(Quote) && Pictures.Count == 0) { Status = "请先添加聊天内容。"; return; }
        if (SelectedAgent is not { } agent) return;
        if (agent.Manual && Pictures.Count > 0)
        {
            Status = "手动交接只支持文本，请移除图片或选择可直接接收图片的 Agent。";
            return;
        }
        if (agent.RequiresProject && (SelectedProject == null || !Projects.Contains(SelectedProject)) ||
            !agent.Manual && (SelectedConversation == null || !Conversations.Contains(SelectedConversation)))
        {
            Status = agent.Manual ? "请选择要打开的目录。" : "请选择项目及目标对话。";
            return;
        }
        var project = SelectedProject ?? new Project("手动选择", "");
        var target = agent.Manual ? new Conversation("在目标客户端手动选择对话") : SelectedConversation!;
        var draft = new Forward(project, target, Quote, Instruction, Pictures.Select(p => p.Bytes).ToArray());
        Busy = true;
        Status = agent.Manual ? "正在复制文本…" : $"等待 {agent.Name} 完成，请保持程序运行…";
        Receipt = "";
        ReceiptLink = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            if (agent.Manual)
            {
                // 桌面剪贴板由 UI 线程访问。手动交接没有会话回执，须保留原有草稿。
                Status = await agent.SendAsync(draft, timeout.Token);
                return;
            }
            var id = await Task.Run(() => agent.SendAsync(draft, timeout.Token));
            Receipt = $"最近完成的对话   {id}";
            // 仅在已收到完成回执后提供客户端定位链接，不在 URI 中携带聊天资料。
            if (agent.Name == "Codex" && Guid.TryParseExact(id, "D", out var parsed))
                ReceiptLink = new Uri($"codex://threads/{parsed:D}");
            Clear();
            await LoadAsync(draft.Project, false);
        }
        catch (Exception e) { Status = Describe(e); }
        finally { Busy = false; }
    }

    /// <summary>退出应用时取消等待中的列表和投递，清理临时图像。</summary>
    public void Dispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
        Clear();
    }
}
