using Velopack;
using Velopack.Sources;

namespace MsgAgentBridge;

/// <summary>仅下载当前安装渠道的正式更新，应用更新由下次启动时的 Velopack 负责。</summary>
internal sealed class ReleaseUpdates(UpdateManager manager)
{
    private const string Repository = "https://github.com/AtomUICommunity/MsgAgentBridge";

    internal static GithubSource Source(string? token, IFileDownloader? downloader = null) =>
        new(Repository, token, prerelease: false, downloader);

    internal static ReleaseUpdates? Create()
    {
        // 私有仓库可选。不要把更新凭据传给随后启动的 Codex、ACP 或编辑器。
        const string key = "MSGAGENTBRIDGE_UPDATE_TOKEN";
        var token = Environment.GetEnvironmentVariable(key);
        Environment.SetEnvironmentVariable(key, null);
        var manager = new UpdateManager(Source(token));
        return manager.IsInstalled ? new(manager) : null;
    }

    internal async Task<string?> DownloadAsync(CancellationToken token, IProgress<int>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        if (manager.UpdatePendingRestart is { } pending) return pending.Version.ToString();
        var update = await manager.CheckForUpdatesAsync().WaitAsync(token).ConfigureAwait(false);
        if (update == null) return null;

        var target = update.TargetFullRelease;
        if (target.PackageId != manager.AppId || target.Version.IsPrerelease ||
            target.Version <= manager.CurrentVersion || target.SHA256 is not { Length: 64 })
            throw new InvalidDataException("更新清单与当前安装不匹配。");

        await manager.DownloadUpdatesAsync(update, percent => progress?.Report(percent), token).ConfigureAwait(false);
        return target.Version.ToString();
    }
}
