using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace MsgAgentBridge.WorkBuddy.Services;

/// <summary>从腾讯官方发布目录下载独立原生 CLI，只安装到当前用户的桥接器工具目录。</summary>
/// <param name="directory">私有工具目录，不修改 PATH 或用户已有的全局安装。</param>
/// <param name="client">下载官方版本、校验清单与安装包的 HTTPS 客户端。</param>
internal sealed class CodeBuddyInstaller(string directory, HttpClient client)
{
    private const string Releases = "https://acc-1258344699.cos.accelerate.myqcloud.com/@tencent-ai/codebuddy-code/releases";
    private const long MaxBytes = 512L * 1024 * 1024;

    /// <summary>安装后的固定可执行文件路径，同时用于刷新和重启后的自动发现。</summary>
    internal string Executable { get; } = Path.Join(directory, OperatingSystem.IsWindows() ? "codebuddy.exe" : "codebuddy");

    /// <summary>按官方原生安装器的目标名称匹配完整包，登录需要交互能力，不能安装 headless 包。</summary>
    /// <returns>仅返回已发布的系统与架构组合，无法识别时拒绝安装。</returns>
    internal static string ArchiveName()
    {
        if (OperatingSystem.IsWindows() && RuntimeInformation.OSArchitecture is Architecture.X64 or Architecture.Arm64)
            return "codebuddy-code_Windows_x86_64.zip";
        var arch = RuntimeInformation.OSArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X64 => "x86_64",
            _ => throw new PlatformNotSupportedException()
        };
        if (OperatingSystem.IsMacOS()) return $"codebuddy-code_Darwin_{arch}.tar.gz";
        if (OperatingSystem.IsLinux())
        {
            var suffix = RuntimeInformation.RuntimeIdentifier.Contains("musl", StringComparison.Ordinal) ? "_musl" : "";
            return $"codebuddy-code_Linux_{arch}{suffix}.tar.gz";
        }
        throw new PlatformNotSupportedException();
    }

    /// <summary>核对版本及 SHA-256 后只提取固定文件，完整写入后在同一目录原子发布，不覆盖并发安装。</summary>
    /// <param name="progress">仅向界面报告下载量与安装阶段，不输出远端响应正文。</param>
    /// <param name="token">切换客户端、停止安装或退出时取消，清理当前操作创建的临时文件。</param>
    /// <returns>安装成功后可重新发现 CLI。</returns>
    /// <exception cref="InvalidDataException">官方清单不完整、文件超限或校验失败。</exception>
    internal async Task InstallAsync(IProgress<string> progress, CancellationToken token)
    {
        if (File.Exists(Executable)) return;
        var name = ArchiveName();
        progress.Report("正在查询腾讯官方 CLI 版本…");
        var version = (await client.GetStringAsync($"{Releases}/latest", token)).Trim();
        if (!Version.TryParse(version, out var v) || v.ToString() != version) throw new InvalidDataException();
        var prefix = $"{Releases}/download/{version}";
        var checksums = await client.GetStringAsync($"{prefix}/checksums.txt", token);
        var hashes = checksums.Split('\n').Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length == 2 && parts[1] == name).ToArray();
        if (hashes.Length != 1 || hashes[0][0].Length != 64) throw new InvalidDataException();

        Directory.CreateDirectory(directory);
        var temporary = Path.Join(directory, $"{Guid.NewGuid():N}.part");
        var package = temporary + ".download";
        try
        {
            using (var response = await client.GetAsync($"{prefix}/{name}", HttpCompletionOption.ResponseHeadersRead, token))
            {
                response.EnsureSuccessStatusCode();
                var length = response.Content.Headers.ContentLength;
                if (length > MaxBytes) throw new InvalidDataException();
                await using var source = await response.Content.ReadAsStreamAsync(token);
                await using var file = new FileStream(package, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                long total = 0, next = 0;
                while (await source.ReadAsync(buffer, token) is var count && count > 0)
                {
                    total += count;
                    if (total > MaxBytes) throw new InvalidDataException();
                    digest.AppendData(buffer, 0, count);
                    await file.WriteAsync(buffer.AsMemory(0, count), token);
                    if (total >= next)
                    {
                        var size = length > 0 ? $" / {length / 1048576} MB" : "";
                        progress.Report($"下载 CodeBuddy CLI {version} · {total / 1048576} MB{size}");
                        next = total + 1048576;
                    }
                }
                if (!Convert.ToHexString(digest.GetHashAndReset()).Equals(hashes[0][0], StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
            }
            progress.Report("校验通过，正在安装…");
            await ExtractAsync(package, temporary, token);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, Executable);
        }
        finally
        {
            File.Delete(package);
            File.Delete(temporary);
        }
    }

    /// <summary>只拷贝根目录中的目标二进制，不采用包内路径或链接，避免写到工具目录之外。</summary>
    /// <param name="package">已核验的安装包。</param>
    /// <param name="temporary">本次安装的独占暂存路径。</param>
    /// <param name="token">取消解压。</param>
    /// <returns>可执行文件内容全部写入后完成。</returns>
    private static async Task ExtractAsync(string package, string temporary, CancellationToken token)
    {
        await using var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        if (OperatingSystem.IsWindows())
        {
            using var zip = ZipFile.OpenRead(package);
            var file = zip.GetEntry("codebuddy.exe") ?? throw new InvalidDataException();
            if (file.Length is <= 0 or > MaxBytes) throw new InvalidDataException();
            await using var stream = file.Open();
            await stream.CopyToAsync(output, token);
            return;
        }
        await using var gzip = new GZipStream(File.OpenRead(package), CompressionMode.Decompress);
        await using var tar = new TarReader(gzip);
        while (await tar.GetNextEntryAsync(cancellationToken: token) is { } entry)
        {
            if (entry.Name is not ("codebuddy" or "./codebuddy")) continue;
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) ||
                entry.Length is <= 0 or > MaxBytes || entry.DataStream == null) throw new InvalidDataException();
            await entry.DataStream.CopyToAsync(output, token);
            return;
        }
        throw new InvalidDataException();
    }
}
