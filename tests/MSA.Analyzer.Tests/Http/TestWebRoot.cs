using System.Text.Json;
using MSA.Analyzer.Tests.Hosting;

namespace MSA.Analyzer.Tests.Http;

/// <summary>
/// BUG-034 (DEV-FIX-027C): thư mục bin của project test có manifest tệp tĩnh của MSA.Analyzer.Web
/// (<c>MSA.Analyzer.Web.staticwebassets.endpoints.json</c>) nhưng không có <c>wwwroot</c>. Chạy Production, <c>MapStaticAssets</c>
/// vẫn khớp endpoint nhưng không có tệp nên trả 200 thân rỗng. Lớp này dựng một webroot giống bản publish (một lần cho mỗi tiến trình
/// test) theo <c>MSA.Analyzer.Web.staticwebassets.runtime.json</c> của bản build: tệp gốc từ <c>wwwroot</c> của project Web và tệp nén
/// <c>.gz</c> từ <c>obj\…\compressed</c>, đúng đường dẫn mà manifest endpoint tham chiếu. <see cref="WebAppProcess"/> truyền thư mục này
/// bằng <c>--webroot</c>, nên ứng dụng trong test phục vụ đúng nội dung, <c>Content-Type</c> và bản nén như bản triển khai.
/// <para>Không dùng content root của project Web (sẽ tạo/ghi <c>src\MSA.Analyzer.Web\App_Data</c> thật) và không publish trong test.</para>
/// </summary>
internal static class TestWebRoot
{
    public const string RuntimeManifest = "MSA.Analyzer.Web.staticwebassets.runtime.json";
    private static readonly Lazy<string> path = new(Build, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Đường dẫn webroot đã dựng (dựng ở lần gọi đầu).</summary>
    public static string Path => path.Value;

    private static string Build()
    {
        var manifest = System.IO.Path.Combine(AppContext.BaseDirectory, RuntimeManifest);
        if (!File.Exists(manifest)) throw new FileNotFoundException("Không thấy manifest tệp tĩnh của bản build MSA.Analyzer.Web.", manifest);
        var target = TestTempDirectories.Create("msa-webroot-");
        // Dọn khi tiến trình test kết thúc bình thường; kết thúc bất thường thì lần chạy sau dọn (TestTempDirectories).
        AppDomain.CurrentDomain.ProcessExit += (_, _) => TestTempDirectories.TryDelete(target);
        var root = System.IO.Path.Combine(target, "wwwroot");
        Materialize(manifest, root);
        return root;
    }

    /// <summary>Chép mọi tệp mà manifest runtime ánh xạ vào cây thư mục <paramref name="destination"/>. Trả về số tệp đã chép.</summary>
    internal static int Materialize(string manifestPath, string destination)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
        var contentRoots = document.RootElement.GetProperty("ContentRoots").EnumerateArray().Select(e => e.GetString()!).ToArray();
        var count = 0;
        void Visit(JsonElement node, string relative)
        {
            if (node.TryGetProperty("Patterns", out var patterns) && patterns.ValueKind == JsonValueKind.Array)
                foreach (var pattern in patterns.EnumerateArray())
                {
                    var glob = pattern.GetProperty("Pattern").GetString();
                    if (glob != "**") throw new NotSupportedException($"Mẫu tệp tĩnh chưa hỗ trợ: {glob} tại '{relative}'.");
                    var source = System.IO.Path.Combine(contentRoots[pattern.GetProperty("ContentRootIndex").GetInt32()], relative);
                    if (!Directory.Exists(source)) continue;
                    foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                    {
                        var to = System.IO.Path.Combine(destination, relative, System.IO.Path.GetRelativePath(source, file));
                        if (File.Exists(to)) continue;
                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(to)!);
                        File.Copy(file, to);
                        count++;
                    }
                }
            if (!node.TryGetProperty("Children", out var children) || children.ValueKind != JsonValueKind.Object) return;
            foreach (var child in children.EnumerateObject())
            {
                var childRelative = relative.Length == 0 ? child.Name : relative + "/" + child.Name;
                if (child.Value.TryGetProperty("Asset", out var asset) && asset.ValueKind == JsonValueKind.Object)
                {
                    var from = System.IO.Path.Combine(contentRoots[asset.GetProperty("ContentRootIndex").GetInt32()], asset.GetProperty("SubPath").GetString()!);
                    var to = System.IO.Path.Combine(destination, childRelative);
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(to)!);
                    File.Copy(from, to, overwrite: true);
                    count++;
                }
                Visit(child.Value, childRelative);
            }
        }
        Visit(document.RootElement.GetProperty("Root"), "");
        return count;
    }
}
