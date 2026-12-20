using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;
using MSA.Analyzer.Tests.Hosting;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.Task032;

/// <summary>
/// TASK-032 (quan sát BUG-034): tệp tĩnh có trong manifest nhưng thiếu trong webroot của bản triển khai trả <b>404</b> (trang 404 tiếng Việt)
/// và ghi Warning, không trả 200 thân rỗng. Tệp có thật vẫn phục vụ như cũ. Kiểm cả trên gói <c>dotnet publish</c> thật và <c>web.config</c> mẫu.
/// </summary>
[Collection(PublishCollection.Name)]
public sealed class StaticAssetMissingFileTests
{
    private static void CopyDirectory(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static HttpRequestMessage Get(string url, string? encoding)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (encoding is not null) request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue(encoding));
        return request;
    }

    private static async Task AssertMissingAsync(HttpClient client, string url, string? encoding)
    {
        using var response = await client.SendAsync(Get(url, encoding));
        Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"GET {url} ({encoding ?? "không nén"}): {(int)response.StatusCode}");
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Empty(response.Content.Headers.ContentEncoding);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("Không tìm thấy", html);
    }

    private static async Task AssertServedAsync(HttpClient client, string url, string? encoding, byte[] expected)
    {
        using var response = await client.SendAsync(Get(url, encoding));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsByteArrayAsync();
        Assert.NotEmpty(body);
        if (encoding == "gzip")
        {
            Assert.Equal(new[] { "gzip" }, response.Content.Headers.ContentEncoding);
            await using var unzip = new GZipStream(new MemoryStream(body), CompressionMode.Decompress);
            var plain = new MemoryStream();
            await unzip.CopyToAsync(plain);
            body = plain.ToArray();
        }
        Assert.Equal(expected, body);
    }

    [Fact]
    public async Task MissingStaticFile_Returns404AndWarnsOnce_PresentFilesStillServed()
    {
        using var temp = new Task032Support.TempDir();
        var webroot = temp.Combine("wwwroot");
        CopyDirectory(TestWebRoot.Path, webroot);
        foreach (var file in Directory.GetFiles(Path.Combine(webroot, "css"), "site.css*")) File.Delete(file);
        // Chỉ thiếu biến thể nén: yêu cầu không nén vẫn được phục vụ; yêu cầu gzip khớp endpoint nén nên 404 (lỗi triển khai lộ ra).
        File.Delete(Path.Combine(webroot, "lib", "bootstrap", "dist", "css", "bootstrap.min.css.gz"));
        var js = await File.ReadAllBytesAsync(Path.Combine(webroot, "js", "site.js"));
        var bootstrap = await File.ReadAllBytesAsync(Path.Combine(webroot, "lib", "bootstrap", "dist", "css", "bootstrap.min.css"));

        await using var app = await WebAppProcess.StartAsync(["--webroot", webroot]);
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.None })
            { BaseAddress = app.BaseAddress };
        for (var i = 0; i < 3; i++)
        {
            await AssertMissingAsync(client, "/css/site.css", null);
            await AssertMissingAsync(client, "/css/site.css", "gzip");
        }
        using (var head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/css/site.css")))
            Assert.Equal(HttpStatusCode.NotFound, head.StatusCode);
        await AssertServedAsync(client, "/js/site.js", null, js);
        await AssertServedAsync(client, "/js/site.js", "gzip", js);
        await AssertServedAsync(client, "/lib/bootstrap/dist/css/bootstrap.min.css", null, bootstrap);
        await AssertMissingAsync(client, "/lib/bootstrap/dist/css/bootstrap.min.css", "gzip");

        // Warning một lần cho mỗi tệp vật lý thiếu (site.css, site.css.gz, bootstrap.min.css.gz), không lặp theo số yêu cầu.
        var log = await LogContainsAsync(app, "bootstrap.min.css.gz");
        var warnings = log.Split('\n').Where(l => l.Contains(StaticAssetGuard.MissingFileMessage)).ToArray();
        Assert.Equal(3, warnings.Length);
        Assert.Contains(warnings, w => w.Contains(": css/site.css (đường dẫn /css/site.css)"));
        Assert.Contains(warnings, w => w.Contains(": css/site.css.gz (đường dẫn /css/site.css)"));
        Assert.Contains($"warn: {typeof(StaticAssetGuard).FullName}", log);
    }

    private static async Task<string> LogContainsAsync(WebAppProcess app, string text)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!app.Log.Contains(text) && DateTime.UtcNow < deadline) await Task.Delay(100);
        return app.Log;
    }

    /// <summary>
    /// Gói publish Release thật: <c>web.config</c> mẫu có giới hạn 30.000.000 B, <c>removeServerHeader</c>, in-process; xóa <c>css/site.css*</c>
    /// khỏi gói rồi chạy gói → 404 cho cả yêu cầu thường và gzip (trước TASK-032: 200 thân rỗng); <c>js/site.js</c> vẫn đủ nội dung.
    /// </summary>
    [Fact]
    public async Task PublishedPackage_HasSampleWebConfig_AndMissingFileReturns404()
    {
        using var temp = new Task032Support.TempDir();
        var output = temp.Combine("app");
        var project = Path.Combine(RepositoryRoot(), "src", "MSA.Analyzer.Web", "MSA.Analyzer.Web.csproj");
        var info = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in new[] { "publish", project, "-c", "Release", "--no-build", "--nologo", "-o", output, "-nodeReuse:false", "--disable-build-servers" })
            info.ArgumentList.Add(arg);
        info.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        info.Environment["MSBUILDNODEHANDSHAKESALT"] = "msa-task032-" + Guid.NewGuid().ToString("N");
        var result = await PublishPackageTests.RunAsync(info, PublishPackageTests.PublishTimeout);
        Assert.True(result.ExitCode == 0, $"dotnet publish thoát với mã {result.ExitCode}.\n{result.Output}");

        // web.config mẫu (ADR-004 §4.2).
        var config = XDocument.Load(Path.Combine(output, "web.config"));
        var server = config.Descendants("system.webServer").Single();
        Assert.Equal("30000000", server.Descendants("requestLimits").Single().Attribute("maxAllowedContentLength")?.Value);
        Assert.Equal("true", server.Descendants("requestFiltering").Single().Attribute("removeServerHeader")?.Value);
        var module = server.Descendants("aspNetCore").Single();
        Assert.Equal("inprocess", module.Attribute("hostingModel")?.Value);
        Assert.Equal("false", module.Attribute("stdoutLogEnabled")?.Value);
        Assert.Equal(@".\MSA.Analyzer.Web.dll", module.Attribute("arguments")?.Value);
        Assert.Empty(config.Descendants("environmentVariable"));
        Assert.Empty(server.Descendants("customHeaders").Elements("add"));

        var webroot = Path.Combine(output, "wwwroot");
        var js = await File.ReadAllBytesAsync(Path.Combine(webroot, "js", "site.js"));
        var removed = Directory.GetFiles(Path.Combine(webroot, "css"), "site.css*");
        Assert.Equal(3, removed.Length); // site.css, .gz, .br
        foreach (var file in removed) File.Delete(file);

        await using var app = await WebAppProcess.StartAsync(["--webroot", webroot], applicationDll: Path.Combine(output, "MSA.Analyzer.Web.dll"));
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.None })
            { BaseAddress = app.BaseAddress };
        await AssertMissingAsync(client, "/css/site.css", null);
        await AssertMissingAsync(client, "/css/site.css", "gzip");
        await AssertMissingAsync(client, "/css/site.css", "br");
        await AssertServedAsync(client, "/js/site.js", null, js);
        await AssertServedAsync(client, "/js/site.js", "gzip", js);
        Assert.Contains(StaticAssetGuard.MissingFileMessage, await LogContainsAsync(app, StaticAssetGuard.MissingFileMessage));
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "MSA.StatisticalAnalyzer.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Không tìm thấy thư mục gốc của solution.");
    }
}
