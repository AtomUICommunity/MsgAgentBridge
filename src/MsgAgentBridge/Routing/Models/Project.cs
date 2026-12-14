namespace MsgAgentBridge.Routing.Models;

/// <summary>一个本地项目根。Id 为空仅代表没有归属项目的目录会话，不能匹配有 ID 的项目。</summary>
/// <param name="Name">项目列表中的显示名。</param>
/// <param name="Root">用户核对的本地绝对路径。</param>
/// <param name="Id">服务端项目标识；旧版目录分组没有标识。</param>
public sealed record Project(string Name, string Root, string? Id = null)
{
    /// <summary>仅当本地根目录唯一对应此注册项目时，在同一列表展示未分配的旧会话。</summary>
    public bool IncludeDirectoryThreads { get; init; }

    /// <summary>在同一路径下明确区分已登记项目和未绑定项目 ID 的历史对话。</summary>
    public string Label => $"{Name}  ·  {(Id == null ? "按目录" : "Codex 项目")}";

    /// <summary>显示完整路径和归属方式，避免重名目录互相冒充。</summary>
    public override string ToString() => $"{Name}  ·  {Root}  ·  {Id ?? "按目录"}";

    /// <summary>规范化路径尾部分隔符，只比较完整目录，拒绝子目录和相对路径。</summary>
    /// <param name="path">服务端返回的根或会话工作目录。</param>
    /// <returns>仅 Windows 忽略大小写，其他平台从严匹配。</returns>
    public bool Matches(string path) => Path.IsPathFullyQualified(path) &&
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(Root)).Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
