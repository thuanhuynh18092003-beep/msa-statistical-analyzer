using System.Diagnostics;
using System.Text;

namespace MSA.Analyzer.Tests.Hosting;

/// <summary>SP-14 (DEV-FIX-027A): gói publish Release không chứa appsettings.Development.json và tệp .pdb.</summary>
[Collection(PublishCollection.Name)]
public sealed class PublishPackageTests
{
    /// <summary>Thời hạn cho lệnh <c>dotnet publish --no-build</c> (bình thường vài giây đến vài chục giây).</summary>
    internal static readonly TimeSpan PublishTimeout = TimeSpan.FromMinutes(5);

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "MSA.StatisticalAnalyzer.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Không tìm thấy thư mục gốc của solution.");
    }

    /// <summary>
    /// BUG-031 (DEV-FIX-027C): trước đây test chờ EOF của stdout/stderr (<c>ReadToEndAsync</c>, tính cả khi publish thành công).
    /// Khi không có nút MSBuild rảnh để dùng lại, <c>dotnet publish</c> tạo nút mới với <c>/nodeReuse:true</c>; nút kế thừa pipe stdout
    /// và sống sau khi publish thoát (5–19 phút), nên test treo tới khi nút thoát. Nay:
    /// <list type="bullet">
    /// <item>không dùng lại nút: <c>-nodeReuse:false</c>, <c>--disable-build-servers</c>, <c>MSBUILDDISABLENODEREUSE=1</c>;</item>
    /// <item><c>MSBUILDNODEHANDSHAKESALT</c> riêng cho mỗi lần chạy: không bao giờ nối vào nút của bản build/test khác đang chạy song song,
    /// nên luôn đi đúng nhánh "tạo nút mới" từng gây treo (điều kiện xấu nhất được kiểm ở mọi lượt, không phụ thuộc máy đang bận hay rảnh);</item>
    /// <item>chỉ chờ tiến trình <c>dotnet publish</c> thoát, có thời hạn <see cref="PublishTimeout"/>; quá hạn thì dừng cả cây và FAIL có thông điệp;</item>
    /// <item>chỉ đọc stdout/stderr cho thông điệp khi mã thoát khác 0, và chỉ chờ tối đa 10 giây;</item>
    /// <item>tiến trình publish và mọi tiến trình con nằm trong Job Object kill-on-close (<see cref="ChildProcessJob"/>), đóng khi test kết thúc.</item>
    /// </list>
    /// </summary>
    [Fact]
    public async Task ReleasePublish_ExcludesDevelopmentSettingsAndSymbols()
    {
        var output = TestTempDirectories.Create("msa-publish-");
        try
        {
            var project = Path.Combine(RepositoryRoot(), "src", "MSA.Analyzer.Web", "MSA.Analyzer.Web.csproj");
            var info = new ProcessStartInfo("dotnet")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            // --no-build: dùng bản build Release vừa tạo (dự án test đã tham chiếu dự án Web), không ghi lại obj/bin.
            foreach (var arg in new[] { "publish", project, "-c", "Release", "--no-build", "--nologo", "-o", Path.Combine(output, "app"),
                         "-nodeReuse:false", "--disable-build-servers" })
                info.ArgumentList.Add(arg);
            info.Environment["MSBUILDDISABLENODEREUSE"] = "1";
            info.Environment["MSBUILDNODEHANDSHAKESALT"] = "msa-devfix027c-" + Guid.NewGuid().ToString("N");
            var result = await RunAsync(info, PublishTimeout);
            Assert.True(result.ExitCode == 0, $"dotnet publish thoát với mã {result.ExitCode} sau {result.Elapsed.TotalSeconds:F1} s.\n{result.Output}");

            var files = Directory.GetFiles(Path.Combine(output, "app"), "*", SearchOption.AllDirectories).Select(Path.GetFileName).ToArray();
            Assert.Contains("MSA.Analyzer.Web.dll", files);
            Assert.Contains("appsettings.json", files);
            Assert.Contains("appsettings.Production.json", files);
            Assert.DoesNotContain("appsettings.Development.json", files);
            Assert.DoesNotContain(files, f => f!.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            TestTempDirectories.TryDelete(output);
        }
    }

    internal sealed record RunResult(int ExitCode, TimeSpan Elapsed, string Output);

    /// <summary>
    /// Chạy tiến trình con trong Job Object kill-on-close và chỉ chờ <b>tiến trình đó</b> thoát (không chờ EOF của pipe, vì tiến trình cháu
    /// có thể kế thừa pipe và sống lâu hơn). Quá <paramref name="timeout"/>: dừng cả cây và ném <see cref="TimeoutException"/>.
    /// Đầu ra chỉ được thu (tối đa 10 giây) khi mã thoát khác 0. Khi trả về, job đã đóng nên không còn tiến trình cháu nào sống.
    /// </summary>
    internal static async Task<RunResult> RunAsync(ProcessStartInfo info, TimeSpan timeout)
    {
        using var job = ChildProcessJob.Create();
        using var process = new Process { StartInfo = info };
        var watch = Stopwatch.StartNew();
        process.Start();
        job.Assign(process);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using (var limit = new CancellationTokenSource(timeout))
        {
            try
            {
                await process.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                throw new TimeoutException($"{info.FileName} {string.Join(' ', info.ArgumentList)} không thoát trong {timeout.TotalMinutes:F0} phút.");
            }
        }
        var elapsed = watch.Elapsed;
        var output = "";
        if (process.ExitCode != 0)
        {
            async Task<string> Collect(Task<string> read)
            {
                try { return await read.WaitAsync(TimeSpan.FromSeconds(10)); }
                catch (TimeoutException) { return "(không đọc hết đầu ra trong 10 giây)"; }
            }
            output = await Collect(stdout) + await Collect(stderr);
        }
        return new(process.ExitCode, elapsed, output);
    }
}

/// <summary>
/// TASK-032: các test chạy <c>dotnet publish</c> dự án Web dùng chung <c>obj\Release\net10.0\compressed\publish</c>; chạy song song thì
/// MSBuild khóa tệp nén của nhau (IOException "being used by another process"). Cùng collection → chạy tuần tự với nhau.
/// </summary>
[CollectionDefinition(Name)]
public sealed class PublishCollection
{
    public const string Name = "dotnet publish dự án Web";
}
