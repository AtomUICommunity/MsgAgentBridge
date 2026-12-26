using MsgAgentBridge.Routing.Models;

namespace MsgAgentBridge.Routing.Contracts;

/// <summary>目标客户端适配器；仅允许从确认快照发起一次投递。</summary>
public interface IAgent
{
    /// <summary>显示在目标选择框中的客户端名称。</summary>
    string Name { get; }

    /// <summary>下拉列表中同时显示接入方式，避免把手动交接误认为直发。</summary>
    string Label => Name;

    /// <summary>本地入口是否可用。只判断安装情况，登录和协议能力在使用时核对。</summary>
    bool IsAvailable => true;

    /// <summary>当前适配器是否只能将任务复制到系统剪贴板。</summary>
    bool Manual => false;

    /// <summary>成功表示服务端已确认入队，需要立即定位到桌面端，由桌面端持有并执行任务。</summary>
    bool DesktopQueue => false;

    /// <summary>协议投递和编辑器交接必须选择本地根；通用复制由用户在外部选择。</summary>
    bool RequiresProject => true;

    /// <summary>是否可从界面新建目标会话。仅能恢复已有会话的入口不提供新建选项。</summary>
    bool CanCreateConversation => true;

    /// <summary>当前客户端的安全和能力提示，发送前必须可以查看。</summary>
    string Notice => "图文会保存到目标对话。";

    /// <summary>获取可选的本地项目根，不请求对话历史。</summary>
    /// <param name="token">取消加载。</param>
    /// <returns>按最近使用或服务端顺序排列的项目集合。</returns>
    Task<IReadOnlyList<Project>> ProjectsAsync(CancellationToken token);

    /// <summary>列出当前项目未归档的可见对话。</summary>
    /// <param name="project">已选择的根和项目标识。</param>
    /// <param name="token">取消查询。</param>
    /// <returns>已有对话，不包含新建选项。</returns>
    Task<IReadOnlyList<Conversation>> ConversationsAsync(Project project, CancellationToken token);

    /// <summary>校验归属并发送，按客户端能力确认入队或完成，异常后不得自动重试。</summary>
    /// <param name="draft">用户已确认的内容与去向。</param>
    /// <param name="token">取消等待；不保证已提交的轮次被撤销。</param>
    /// <returns>最终线程标识。</returns>
    Task<string> SendAsync(Forward draft, CancellationToken token);
}

/// <summary>支持在发送期间报告进度并由用户停止等待的客户端。停止等待无法撤回已交付的内容。</summary>
internal interface ICancelableAgent : IAgent
{
    Task<string> SendAsync(Forward draft, CancellationToken token, IProgress<string>? progress);
}
