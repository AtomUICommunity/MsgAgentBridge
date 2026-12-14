using MsgAgentBridge.Capture.Models;

namespace MsgAgentBridge.Capture.Contracts;

/// <summary>仅由显式用户操作触发的桌面输入接口。</summary>
public interface IImporter
{
    /// <summary>读取一次用户指定的剪贴板；自动复制场景前后校验来源。</summary>
    /// <param name="stamp">手动粘贴为空，原生复制为已确认的系统序号。</param>
    /// <returns>待核对的图文。</returns>
    Task<ImportBatch> PasteAsync(uint? stamp);

    /// <summary>显示文件选择器，不遍历相邻文件。</summary>
    /// <returns>所选文本和图片；取消时为空。</returns>
    Task<ImportBatch?> FilesAsync();

    /// <summary>显式选择本地项目根，不改写 Codex 配置。</summary>
    /// <returns>完整目录；取消时为空。</returns>
    Task<string?> FolderAsync();
}
