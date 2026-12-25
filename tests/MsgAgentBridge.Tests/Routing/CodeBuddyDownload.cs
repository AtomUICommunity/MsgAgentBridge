using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using MsgAgentBridge.WorkBuddy.Services;

namespace MsgAgentBridge.Tests.Routing;

/// <summary>在内存中提供版本、校验清单和包含惰性测试文本的归档，不联网也不运行下载文件。</summary>
/// <param name="corrupt">返回不匹配的摘要，验证安装失败不残留文件。</param>
internal sealed class CodeBuddyDownload(bool corrupt) : HttpMessageHandler
{
    private readonly byte[] archive = Pack();

    /// <summary>统计 HTTP 请求，自动检测或重复安装不得触发额外下载。</summary>
    internal int Count { get; private set; }

    /// <summary>根据本机平台生成格式与正式安装包一致的最小压缩文件。</summary>
    /// <returns>压缩后的合成文件数据。</returns>
    private static byte[] Pack()
    {
        using var content = new MemoryStream();
        if (OperatingSystem.IsWindows())
        {
            using var zip = new ZipArchive(content, ZipArchiveMode.Create, true);
            using var output = zip.CreateEntry("codebuddy.exe").Open();
            output.Write("fixture"u8);
        }
        else
        {
            using var gzip = new GZipStream(content, CompressionLevel.Fastest, true);
            using var writer = new TarWriter(gzip);
            using var input = new MemoryStream("fixture"u8.ToArray());
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "codebuddy") { DataStream = input });
        }
        return content.ToArray();
    }

    /// <summary>只允许访问预期发布路径，其他请求直接失败。</summary>
    /// <param name="request">安装器的 HTTP 请求。</param>
    /// <param name="cancellationToken">取消安装。</param>
    /// <returns>模拟官方包或清单的响应。</returns>
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Count++;
        var name = CodeBuddyInstaller.ArchiveName();
        var hash = corrupt ? new string('0', 64) : Convert.ToHexString(SHA256.HashData(archive));
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = request.RequestUri!.Segments.Last() switch
            {
                "latest" => new StringContent("2.191.9\n"),
                "checksums.txt" => new StringContent($"{hash}  {name}\n"),
                var file when file == name => new ByteArrayContent(archive),
                _ => throw new InvalidOperationException("未知地址")
            }
        };
        return Task.FromResult(response);
    }
}
