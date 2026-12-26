#if WINDOWS
using System.Text.Json;
using MsgAgentBridge.Capture.Models;
using MsgAgentBridge.Capture.Services;
using MsgAgentBridge.Codex.Services;
using MsgAgentBridge.Presentation.ViewModels;
using MsgAgentBridge.Routing.Models;
using MsgAgentBridge.Tests.Presentation;
using Xunit;

namespace MsgAgentBridge.Tests.Capture;

/// <summary>在隔离的企业微信目录中核对原片路径的采集、预览和发送，不访问真实聊天记录。</summary>
public sealed class WeWorkVideoTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("MsgAgentBridge-Video-");

    /// <summary>在模拟账号的月份目录中写入可识别的文件头，无须解码器或真实视频。</summary>
    /// <param name="account">模拟的账号目录名。</param>
    /// <returns>该账号下的完整文件路径。</returns>
    private string CreateVideo(string account)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root.FullName, account, "Cache", "Video", "2026-12"));
        var path = Path.Combine(folder.FullName, "测试 录屏.mp4");
        File.WriteAllBytes(path, "\0\0\0\u000cftypisom"u8.ToArray());
        return path;
    }

    /// <summary>核对图文混排中视频不会被当作图片，只有顶层受控引用可供 Codex 读取。</summary>
    [Fact]
    public void ResolvesOriginalWithoutCoverAndRejectsStaleReference()
    {
        string path = CreateVideo("sample");
        var message = new ClipboardMessage("甲", null, "[视频]") { VideoName = Path.GetFileName(path), ImageName = "cover.png" };
        var batch = MultiSelectCopy.BuildWeWork([new("乙", null, "请分析"), message], default, root.FullName);
        Assert.Equal(2, batch.SelectedCount);
        Assert.Equal(0, batch.OmittedVideos);
        Assert.Equal(path, Assert.Single(batch.LocalFiles).FullName);
        Assert.Empty(batch.Images);
        Assert.DoesNotContain(root.FullName, batch.Text);
        Assert.Contains("甲：[视频：测试 录屏.mp4]", batch.Text);
        var draft = new Forward(new("Mock", root.FullName), new("新建"), batch.Text, "分析视频", batch.Images)
        {
            LocalFiles = batch.LocalFiles
        };
        var text = Assert.Single(CodexAgent.Input(draft))!["text"]!.GetValue<string>();
        var data = JsonElement.Parse(text.Split('\n')[^1]);
        Assert.Equal(0, data.GetProperty("imageCount").GetInt32());
        Assert.Equal(path, data.GetProperty("localFiles")[0].GetString());
        File.AppendAllText(path, "changed");
        Assert.Throws<InvalidDataException>(() => CodexAgent.Input(draft));
    }

    /// <summary>模拟同一次多选中的视频及 TXT 附件，按缓存类型和文件字节数核对，禁止读取正文指向的文件。</summary>
    [Fact]
    public void MatchesVideoAndDocumentByKindAndSize()
    {
        var path = CreateVideo("one");
        var folder = Directory.CreateDirectory(Path.Combine(root.FullName, "one", "Cache", "File", "2026-12"));
        var document = Path.Combine(folder.FullName, "测试文档.txt");
        File.WriteAllText(document, "hello");
        var video = new ClipboardMessage("甲", null, "[视频]") { VideoName = Path.GetFileName(path), AttachmentSize = 12 };
        var file = new ClipboardMessage("乙", null, "[文件]") { FileName = Path.GetFileName(document), AttachmentSize = 5 };
        var text = new ClipboardMessage("丙", null, "测试文档.txt");
        var batch = MultiSelectCopy.BuildWeWork([video, text, file], default, root.FullName);
        Assert.Equal(new[] { path, document }, batch.LocalFiles.Select(item => item.FullName));
        Assert.Empty(batch.Images);
        Assert.Equal(0, batch.MissingFiles);
        var draft = new Forward(new("Mock", root.FullName), new("新建"), batch.Text, "核对附件", batch.Images)
        {
            LocalFiles = batch.LocalFiles
        };
        var input = Assert.Single(CodexAgent.Input(draft))!["text"]!.GetValue<string>();
        var references = JsonElement.Parse(input.Split('\n')[^1]).GetProperty("localFiles");
        Assert.Equal(new[] { path, document }, references.EnumerateArray().Select(item => item.GetString()));
        var stale = MultiSelectCopy.BuildWeWork([file with { AttachmentSize = 8 }, video with { AttachmentSize = 9 }],
            default, root.FullName);
        Assert.Empty(stale.LocalFiles);
        Assert.Equal(1, stale.MissingFiles);
        Assert.Equal(1, stale.OmittedVideos);
    }

    /// <summary>无原片、跨账号同名、非法路径和伪装扩展名均不能误附文件。</summary>
    [Fact]
    public void SkipsAmbiguousOrInvalidVideos()
    {
        string path = CreateVideo("one");
        var message = new ClipboardMessage("甲", null, "[视频]") { VideoName = Path.GetFileName(path) };
        CreateVideo("two");
        var batch = MultiSelectCopy.BuildWeWork([message], default, root.FullName);
        Assert.Empty(batch.LocalFiles);
        Assert.Equal(1, batch.OmittedVideos);
        Assert.Null(ImageCacheLocator.FindAttachment(@"..\escape.mp4", true, null, root.FullName));
        Assert.Null(ImageCacheLocator.FindAttachment("missing.mp4", true, null, root.FullName));
        File.WriteAllText(path, "invalid content");
        Assert.Null(LocalAttachment.Open(path));
    }

    /// <summary>只有视频时也能预览和发送。移除引用不删文件，切换客户端时不能意外泄露路径。</summary>
    [Fact]
    public async Task OnlyRetainedVideosGoToCodex()
    {
        var attachment = LocalAttachment.Open(CreateVideo("one"))!;
        var batch = new ImportBatch("", []) { LocalFiles = [attachment] };
        var desktop = new SimulatedDesktop { DesktopQueue = true };
        var other = new SimulatedDesktop { Name = "other" };
        using var vm = new MainViewModel([other, desktop], other);
        await vm.FromToolbarAsync(0, batch);
        Assert.False(vm.SendCommand.CanExecute(null));
        Assert.Contains("仅支持 Codex", vm.SendHint);
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Empty(other.Pending);
        Assert.Contains("仅支持 Codex", vm.Status);
        await vm.FromToolbarAsync(0, batch);
        Assert.True(vm.ChoosingImport);
        vm.AppendImportCommand.Execute(null);
        Assert.Equal(2, vm.LocalFiles.Count);
        vm.RemoveLocalFileCommand.Execute(vm.LocalFiles[0]);
        Assert.True(File.Exists(attachment.FullName));
        vm.SelectedAgent = desktop;
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectedProject = vm.Projects[0];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (vm.Loading) await Task.Delay(10, timeout.Token);
        vm.SelectedConversation = vm.Conversations[0];
        Assert.True(vm.SendCommand.CanExecute(null));
        vm.RemoveLocalFileCommand.Execute(attachment);
        Assert.False(vm.SendCommand.CanExecute(null));
        vm.LocalFiles.Add(attachment);
        Assert.True(vm.SendCommand.CanExecute(null));
        await vm.SendCommand.ExecuteAsync(null);
        var draft = Assert.Single(desktop.Pending);
        Assert.Same(attachment, Assert.Single(draft.LocalFiles));
        Assert.Empty(draft.Images);
        Assert.Empty(vm.LocalFiles);
    }

    /// <summary>仅删除本用例独占的模拟目录。</summary>
    public void Dispose() => root.Delete(recursive: true);
}
#endif
