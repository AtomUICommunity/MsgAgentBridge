using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MsgAgentBridge.Capture.Contracts;
using MsgAgentBridge.Capture.Models;
using MsgAgentBridge.Capture.Services;
using MsgAgentBridge.Routing.Contracts;
using MsgAgentBridge.Routing.Models;
using MsgAgentBridge.WorkBuddy.Services;

namespace MsgAgentBridge.Presentation.ViewModels;

/// <summary>管理编辑、目标选择和投递。所有用户可见状态在桌面线程修改。</summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly IImporter importer;
    private readonly Func<Uri, Task<bool>>? openThread;
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? query;
    private CancellationTokenSource? sending;
    private IAgent? selectedAgent;
    private Project? selectedProject;
    private Conversation? selectedConversation;

    /// <summary>悬浮按钮在当前批次提取过程中提供取消入口并显示已核实数量。</summary>
    [ObservableProperty]
    public partial string CaptureCaption { get; set; } = "转发到 AI";

    /// <summary>Windows 主窗口在最小化或关闭时收至托盘。</summary>
    public bool CanMinimizeToTray => OperatingSystem.IsWindows();

    /// <summary>注册候选客户端和由视图层提供的显式导入能力，初始化时不读剪贴板。</summary>
    /// <param name="agents">按优先级排列的候选客户端，默认选择第一个检测到的入口。</param>
    /// <param name="importer">用户触发的系统输入接口。</param>
    /// <param name="openThread">通过系统协议定位已确认的对话。链接仅包含固定路由和经过校验的标识。</param>
    public MainViewModel(IReadOnlyList<IAgent> agents, IImporter importer, Func<Uri, Task<bool>>? openThread = null)
    {
        Agents = agents;
        this.importer = importer;
        Pictures.CollectionChanged += (_, _) => NotifySendStateChanged();
        LocalFiles.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasLocalFiles));
            NotifySendStateChanged();
        };
        this.openThread = openThread;
        selectedAgent = agents.FirstOrDefault(agent => agent.IsAvailable);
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
                NotifySendStateChanged();
            }
        }
    }

    /// <summary>手动交接不展示无法核实的历史会话选择器。</summary>
    public bool NeedsThread => !ShowCodeBuddySetup && SelectedAgent?.Manual == false;

    /// <summary>最终按钮描述真实操作，复制文本时避免声称已投递。</summary>
    public string SendLabel => SelectedAgent?.Manual == true
        ? SelectedAgent.RequiresProject ? "复制并打开项目" : "复制文本"
        : "发送";

    /// <summary>随客户端切换解释目录归属、能力和权限差异。</summary>
    public string AgentHint => SelectedAgent is WorkBuddyCliAgent && SelectedConversation is { Id: null }
        ? "新对话在 CLI 完成后才会出现在 WorkBuddy。登记前会备份本地数据库。执行进度请在这里查看。"
        : SelectedConversation?.DirectoryOnly == true
        ? $"此对话按目录匹配，请核对工作目录。{SelectedAgent?.Notice}"
        : SelectedAgent?.Notice ?? "";

    /// <summary>项目更改时取消旧请求。列表从不默认选中已有对话。</summary>
    public Project? SelectedProject
    {
        get => selectedProject;
        set
        {
            if (!SetProperty(ref selectedProject, value)) return;
            _ = LoadAsync(value, false);
            NotifySendStateChanged();
        }
    }

    /// <summary>只有当前列表里的选项才代表明确选择。不同项目的「新建」记录值相同，不能沿用。</summary>
    public Conversation? SelectedConversation
    {
        get => selectedConversation;
        set
        {
            if (value != null && !Conversations.Any(item => ReferenceEquals(item, value))) value = null;
            if (!SetProperty(ref selectedConversation, value)) return;
            OnPropertyChanged(nameof(AgentHint));
            NotifySendStateChanged();
        }
    }

    /// <summary>已确认选择顺序的图片，发送前可逐张删除。</summary>
    public ObservableCollection<Picture> Pictures { get; } = [];

    /// <summary>预览区逐项显示的本机文件引用。发送时只保留未被用户移除的路径。</summary>
    public ObservableCollection<LocalAttachment> LocalFiles { get; } = [];

    /// <summary>仅当文件引用列表非空时显示本机路径及移除入口。</summary>
    public bool HasLocalFiles => LocalFiles.Count > 0;

    [ObservableProperty] private IReadOnlyList<Project> projects = [];
    [ObservableProperty] private IReadOnlyList<Conversation> conversations = [];
    [ObservableProperty] private string quote = "";
    [ObservableProperty] private string instruction = "";
    [ObservableProperty] private string status = "仅在你点击粘贴或导入时读取内容。";
    [ObservableProperty] private bool busy;
    [ObservableProperty] private bool canStopSending;
    [ObservableProperty] private bool loading;
    [ObservableProperty] private bool floating = OperatingSystem.IsWindows();
    [ObservableProperty] private string receipt = "";
    [ObservableProperty] private Uri? receiptLink;

    /// <summary>按钮和命令共用投递前置条件。加载和发送期间保留原有进度提示。</summary>
    public bool CanSend => !Busy && !Loading && SendBlockReason == null;

    /// <summary>在按钮旁提示缺少的操作，避免被粘贴或列表加载的状态消息覆盖。</summary>
    public string? SendHint => Busy || Loading ? null : SendBlockReason ??
        (NeedsThread && SelectedConversation is { Id: null } ? "点击「发送」将在当前项目中新建对话。" : null);

    private string? SendBlockReason
    {
        get
        {
            if (SelectedAgent is not { } agent) return "请选择 AI 客户端。";
            if (agent is WorkBuddyCliAgent && WorkBuddyRunning) return "可继续编辑下一条，当前任务结束后可发送。";
            if (ShowCodeBuddySetup) return "请先完成上方的客户端设置。";
            if (!agent.IsAvailable) return $"未检测到 {agent.Name}，请检查安装或选择其他客户端。";
            if (HasLocalFiles && !agent.DesktopQueue)
                return "本机文件引用仅支持 Codex，请切换客户端或移除文件引用。";
            if (agent.Manual && Pictures.Count > 0)
                return "手动交接只支持文本，请移除图片或选择可直接接收图片的 Agent。";
            if (agent.RequiresProject && (SelectedProject == null || !Projects.Contains(SelectedProject)))
                return agent.Manual ? "请选择要打开的目录。" : "请先选择项目或目录。";
            if (!agent.CanCreateConversation && SelectedConversation?.Id == null)
                return Conversations.Count == 0 ? "请先在桌面端创建对话并完成首轮，再刷新。" : "请选择已有对话。";
            if (!agent.Manual && (SelectedConversation == null || !Conversations.Contains(SelectedConversation)))
                return Conversations.Count switch
                {
                    0 => "未能加载对话，请刷新后重试。",
                    1 => "请在对话列表中选择「在此项目中新建对话」。",
                    _ => "请选择已有对话或新建对话。"
                };
            if (string.IsNullOrWhiteSpace(Quote) && Pictures.Count == 0 && !HasLocalFiles)
                return "请先添加聊天内容。";
            return null;
        }
    }

    private void NotifySendStateChanged()
    {
        OnPropertyChanged(nameof(CanSend));
        OnPropertyChanged(nameof(SendHint));
        SendCommand.NotifyCanExecuteChanged();
    }

    partial void OnBusyChanged(bool value) => NotifySendStateChanged();
    partial void OnLoadingChanged(bool value) => NotifySendStateChanged();
    partial void OnQuoteChanged(string value) => NotifySendStateChanged();
    partial void OnProjectsChanged(IReadOnlyList<Project> value) => NotifySendStateChanged();
    partial void OnConversationsChanged(IReadOnlyList<Conversation> value)
    {
        SelectedConversation = null;
        NotifySendStateChanged();
    }

    /// <summary>刷新当前客户端的项目列表，避免沿用旧的投递目标。</summary>
    [RelayCommand]
    private Task RefreshAsync() => LoadAsync(null);

    /// <summary>切换项目时清空旧会话，异步结果仅写回发起请求的当前选择。</summary>
    /// <param name="project">请求的项目，清空选择时为空。</param>
    /// <param name="reload">是否重载完整项目列表。</param>
    /// <param name="install">仅在用户主动点击安装后允许下载独立 CLI。</param>
    private async Task LoadAsync(Project? project, bool reload = true, bool install = false)
    {
        query?.Cancel();
        query = null;
        SelectedConversation = null;
        Conversations = [];
        Loading = false;
        if (reload)
        {
            SetCodeBuddyStep(CodeBuddyStep.Hidden);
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
                if (agent is WorkBuddyCliAgent { Setup: { } setup } cli)
                {
                    Status = "正在准备 WorkBuddy AI…";
                    if (!await PrepareCodeBuddyAsync(cli, setup, request, install))
                    {
                        if (query == request) Status = "WorkBuddy AI 尚未就绪，聊天内容已保留。";
                        return;
                    }
                }
                var items = await Task.Run(() => agent.ProjectsAsync(request.Token));
                if (query != request) return;
                Projects = items;
                Status = agent is WorkBuddyCliAgent { Setup: not null }
                    ? items.Count == 0 ? agent.CanCreateConversation ? "CLI 已登录，可选择本机目录新建对话。"
                        : "CLI 已登录。请在 WorkBuddy AI 完成首轮对话，等待标题生成后刷新。" :
                        $"CodeBuddy CLI 已登录，已加载 {items.Count} 个目录。请选择项目。"
                    : !agent.RequiresProject ? agent.Notice :
                    items.Count == 0 ? "未列出项目，请用「选择目录」指定本地项目。" :
                    agent.Name == "Codex" ? $"已加载 {items.Count(p => p.Id != null)} 个项目、{items.Count(p => p.Id == null)} 个独立目录。请选择项目。" :
                    $"已加载 {items.Count} 个目录，请选择项目。";
            }
            else
            {
                var items = await Task.Run(() => agent.ConversationsAsync(project, request.Token));
                if (query != request) return;
                Conversations = agent.CanCreateConversation ? [new(agent is WorkBuddyCliAgent
                    ? "＋ 在此项目中新建对话（实验性）" : "＋ 在此项目中新建对话"), .. items] : items;
                Status = agent.Manual ? agent.Notice : !agent.CanCreateConversation
                    ? $"可续发 {items.Count} 个已有对话。请先在桌面端完成首轮。"
                    : $"可续发 {items.Count} 个已有对话，也可新建对话。";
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
        System.Text.Json.JsonException or KeyNotFoundException => "客户端响应不兼容，请检查 CLI 版本。",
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

    /// <summary>打开文件选择器，允许批量插入文本、图片，Windows 下还可补充文件引用。</summary>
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

    /// <summary>只暂存已经核实的新批次，等待选择期间不再次读取剪贴板或修改原草稿。</summary>
    private (ImportBatch Batch, string Status)? pendingImport;

    /// <summary>有待处理的转发时，主窗口遮罩阻止误发旧草稿。</summary>
    [ObservableProperty]
    public partial bool ChoosingImport { get; private set; }

    /// <summary>只展示新旧图文数量，避免把聊天正文重复显示在提示框中。</summary>
    [ObservableProperty]
    public partial string ImportSummary { get; private set; } = "";

    /// <summary>合并超限时仍允许用户取消或用本批次替换原预览。</summary>
    [ObservableProperty]
    public partial bool CanAppendImport { get; private set; }

    /// <summary>在修改预览前校验新批次和合并结果，手动粘贴、文件导入仍按原有方式追加。</summary>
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
            if (batch == null || lifetime.IsCancellationRequested) return;
            if (string.IsNullOrWhiteSpace(batch.Text) && batch.Images.Count == 0 && batch.LocalFiles.Count == 0)
                throw new InvalidDataException("没有可导入的文字、图片或文件，原预览已保留。");
            if (!Fits(batch, false)) throw new InvalidDataException(ImportLimit);

            var status = batch.NativeSelection ? $"系统选区直接返回了 {batch.SelectedCount} 条消息。请核对数量和顺序。"
                : batch.CompleteSelection ? ClipboardStatus(batch)
                : captured != null ? $"仅导入当前可见的 {batch.SelectedCount} 条勾选消息。请核对范围，缺少的内容可手动粘贴或导入。"
                : stamp.HasValue ? "已通过原生批量复制导入。请核对首尾消息、数量和图片。"
                : "已追加到预览，请核对消息范围、顺序和图片。";
            if (!batch.CompleteSelection && batch.LocalFiles.Count > 0) status = $"已添加 {batch.LocalFiles.Count} 个本机文件引用，请核对文件路径。";
            if ((captured != null || stamp.HasValue) && (Quote.Length != 0 || Pictures.Count != 0 || LocalFiles.Count != 0))
            {
                CanAppendImport = Fits(batch, true);
                ImportSummary = $"原有 {Quote.Length} 字符、{Pictures.Count} 张图片、{LocalFiles.Count} 个文件。本次转发 {batch.Text.Length} 字符、{batch.Images.Count} 张图片、{batch.LocalFiles.Count} 个文件。";
                pendingImport = (batch, status);
                ChoosingImport = true;
                return;
            }
            ApplyImport(batch, status, true);
        }
        catch (Exception e) { CaptureTrace.Fail("import", e); Status = Describe(e); }
        finally { Busy = ChoosingImport; }
    }

    /// <summary>单次发送支持的图文上限，追加和替换使用同一标准。</summary>
    private const string ImportLimit = "每次最多 5 万字、8 张图片，图片合计不超过 12 MB。";

    /// <summary>追加时计入原有附件和两段正文之间的换行，替换时仅检查本次导入。</summary>
    /// <param name="batch">本次确认来源的图文。</param>
    /// <param name="append">是否累计原预览的内容。</param>
    private bool Fits(ImportBatch batch, bool append)
    {
        int prefix = append ? Quote.Length : 0;
        if (prefix > 0 && batch.Text.Length > 0) prefix += Environment.NewLine.Length;
        return batch.Text.Length <= 50000 - prefix && batch.Images.Count + (append ? Pictures.Count : 0) <= 8 &&
            batch.Images.Sum(b => (long)b.Length) + (append ? Pictures.Sum(p => (long)p.Bytes.Length) : 0) <= 12 * 1024 * 1024;
    }

    /// <summary>保留原预览，把新批次追加到末尾。</summary>
    [RelayCommand]
    private void AppendImport()
    {
        if (CanAppendImport) ResolveImport(true);
    }

    /// <summary>移除原有聊天和图片，保留任务要求和已选发送目标。</summary>
    [RelayCommand]
    private void ReplaceImport() => ResolveImport(false);

    /// <summary>取消时仅释放待确认批次，原草稿完整保留。</summary>
    [RelayCommand]
    private void CancelImport() => ResolveImport(null);

    /// <summary>只处理当前待选批次一次，解除编辑和发送限制。</summary>
    /// <param name="append">真为追加，假为替换，空为取消。</param>
    private void ResolveImport(bool? append)
    {
        if (pendingImport is not { } pending) return;
        pendingImport = null;
        try
        {
            if (append.HasValue) ApplyImport(pending.Batch, pending.Status, append.Value);
            else Status = "已取消本次导入，原预览已保留。";
        }
        catch (Exception e) { CaptureTrace.Fail("import", e); Status = Describe(e); }
        finally
        {
            ChoosingImport = false;
            Busy = false;
        }
    }

    /// <summary>先准备好全部缩略图，任一解码失败时保留原图文，避免替换到一半丢失草稿。</summary>
    /// <param name="batch">本次确认来源的图文。</param>
    /// <param name="status">导入成功后展示的来源及结果说明。</param>
    /// <param name="append">追加时保留原有图文，替换时移除。</param>
    private void ApplyImport(ImportBatch batch, string status, bool append)
    {
        if (!Fits(batch, append)) throw new InvalidDataException(ImportLimit);
        string next = batch.TextWithImageOffset(append ? Pictures.Count : 0);
        if (append && Quote.Length > 0) next = next.Length == 0 ? Quote : Quote + Environment.NewLine + next;
        var added = new List<Picture>();
        try
        {
            foreach (var bytes in batch.Images) added.Add(new Picture(bytes));
        }
        catch
        {
            foreach (var picture in added) picture.Dispose();
            throw;
        }
        if (!append) ClearAttachments();
        Quote = next;
        foreach (var item in added) Pictures.Add(item);
        foreach (var attachment in batch.LocalFiles) LocalFiles.Add(attachment);
        Status = status;
    }

    /// <summary>显示实际导入数量和图片来源，区分原始剪贴板图像、界面预览图和缺失附件。</summary>
    /// <param name="batch">已确认的单次客户端复制结果。</param>
    /// <returns>供用户在转发前核对的简短提示。</returns>
    private static string ClipboardStatus(ImportBatch batch)
    {
        var text = $"批量复制导入了 {batch.SelectedCount} 条，附图 {batch.Images.Count} 张。";
        if (batch.LocalFiles.Count > 0) text += $"已附 {batch.LocalFiles.Count} 个本机文件引用。";
        if (batch.PreviewImages > 0) text += $"其中 {batch.PreviewImages} 张是预览图。";
        int photos = batch.MissingImages - batch.MissingStickers;
        if (photos > 0) text += $"缺 {photos} 张图片。";
        if (batch.MissingStickers > 0) text += $"{batch.MissingStickers} 个表情仅保留标记。";
        if (batch.OmittedVideos > 0) text += $"{batch.OmittedVideos} 个视频仅保留标记，可通过「导入文件」补充 MP4。";
        if (batch.MissingFiles > 0) text += $"{batch.MissingFiles} 个文件未匹配，请下载原文件后重试。";
        return batch.MissingImages > 0 || batch.OmittedVideos > 0 || batch.MissingFiles > 0 ? text : text + "请核对勾选数量和顺序。";
    }

    /// <summary>删除当前图片，使其不再包含在发送内容中。</summary>
    /// <param name="item">预览列表中的被选缩略图。</param>
    [RelayCommand]
    private void Remove(Picture item)
    {
        if (!Busy && Pictures.Remove(item)) item.Dispose();
    }

    /// <summary>仅从本次投递中移除附件路径，保留聊天记录，不改动磁盘文件。</summary>
    /// <param name="attachment">预览中选定的本机文件。</param>
    [RelayCommand]
    private void RemoveLocalFile(LocalAttachment attachment)
    {
        if (!Busy) LocalFiles.Remove(attachment);
    }

    /// <summary>清空草稿，释放所有缩略图。成功发送后自动执行。</summary>
    [RelayCommand]
    private void Clear()
    {
        if (ChoosingImport) return;
        ClearAttachments();
        Quote = Instruction = "";
    }

    /// <summary>移除附件并释放缩略图，不修改任务和目标。</summary>
    private void ClearAttachments()
    {
        LocalFiles.Clear();
        foreach (var picture in Pictures) picture.Dispose();
        Pictures.Clear();
    }

    /// <summary>只结束本次等待及专用进程，不能撤回客户端已经收到的请求。</summary>
    [RelayCommand]
    private async Task StopSendingAsync()
    {
        if (sending is not { } current) return;
        CanStopSending = false;
        Status = "正在停止等待，请核对目标对话…";
        await current.CancelAsync();
    }

    /// <summary>点击发送时校验目标并提交当前图文。提交失败保留草稿，支持接收回执的客户端无需等待回答。</summary>
    [RelayCommand(CanExecute = nameof(CanSend), AllowConcurrentExecutions = true)]
    private async Task SendAsync()
    {
        if (Busy || Loading) return;
        // 直接调用 ExecuteAsync 也要校验，不能绕过按钮状态或把本机路径交给其他客户端。
        if (SendBlockReason is { } reason) { Status = reason; return; }
        var agent = SelectedAgent!;
        var project = SelectedProject ?? new Project("手动选择", "");
        var target = agent.Manual ? new Conversation("在目标客户端手动选择对话") : SelectedConversation!;
        var draft = new Forward(project, target, Quote, Instruction, Pictures.Select(p => p.Bytes).ToArray())
        {
            LocalFiles = LocalFiles.ToArray()
        };
        // 独立 CLI 拥有自己的停止入口和进度，不占用导入、编辑及其他客户端的忙碌状态。
        if (agent is WorkBuddyCliAgent cli)
        {
            await RunWorkBuddyAsync(cli, draft);
            return;
        }
        Busy = true;

        Status = agent.Manual ? "正在复制文本…" : agent.DesktopQueue ? $"正在核对目标并提交给 {agent.Name}…" :
            agent is ICancelableAgent ? $"正在连接 {agent.Name}…" : $"等待 {agent.Name} 完成，请保持程序运行…";
        Receipt = "";
        ReceiptLink = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(agent.DesktopQueue ? TimeSpan.FromSeconds(45) : TimeSpan.FromMinutes(10));
        try
        {
            if (agent.Manual)
            {
                // 桌面剪贴板由 UI 线程访问。手动交接没有会话回执，须保留原有草稿。
                Status = await agent.SendAsync(draft, timeout.Token);
                return;
            }
            string id;
            if (agent is ICancelableAgent cancelable)
            {
                sending = timeout;
                CanStopSending = true;
                var progress = new Progress<string>(message =>
                {
                    if (sending == timeout && !timeout.IsCancellationRequested) Status = message;
                });
                try
                {
                    id = await Task.Run(() => cancelable.SendAsync(draft, timeout.Token, progress));
                }
                finally
                {
                    sending = null;
                    CanStopSending = false;
                }
            }
            else id = await Task.Run(() => agent.SendAsync(draft, timeout.Token));
            if (agent.DesktopQueue)
            {
                // 入队已确认。打开失败也不能再发同一批内容，保留直达原对话的链接供用户重试。
                Clear();
                SelectedConversation = null;
                if (target.Id == null && SelectedAgent == agent && SelectedProject == project &&
                    Conversations.All(item => item.Id != id))
                    Conversations = [.. Conversations.Take(1), new("刚刚新建", id), .. Conversations.Skip(1)];
                Receipt = $"已入队   {id}";
                Status = "已入队，正在打开 Codex…";
                if (!Guid.TryParseExact(id, "D", out var thread))
                {
                    Status = "已入队，无法打开目标。请在 Codex 核对，勿重复发送。";
                    return;
                }
                ReceiptLink = new Uri($"codex://threads/{thread:D}");
                bool opened = false;
                try
                {
                    if (openThread != null)
                        opened = await openThread(ReceiptLink).WaitAsync(TimeSpan.FromSeconds(5));
                }
                catch (Exception) { /* 已经入队，只允许重试定位。 */ }
                Status = opened ? "已入队，请在 Codex 中查看或继续对话。" : "已入队，请点「打开对话」重试打开，勿重复发送。";
                return;
            }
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
        CancelImport();
        lifetime.Cancel();
        lifetime.Dispose();
        Clear();
    }
}
