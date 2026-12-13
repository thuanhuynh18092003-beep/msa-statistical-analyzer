using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Infrastructure.Data;

namespace MSA.Analyzer.Tests.Http;

/// <summary>
/// Chạy bản build thật của MSA.Analyzer.Web (Kestrel, Production) trong tiến trình con với CSDL SQLite tạm, cô lập.
/// Không cần gói kiểm thử bổ sung (Microsoft.AspNetCore.Mvc.Testing): kiểm được cả header Kestrel, giới hạn kích thước yêu cầu
/// và việc khởi động từ thư mục làm việc khác thư mục ứng dụng (SP-07).
/// </summary>
public sealed partial class WebAppProcess : IAsyncDisposable
{
    private readonly Process process;
    private readonly StringBuilder log = new();
    public string WorkDirectory { get; }
    public string DatabasePath { get; }
    public Uri BaseAddress { get; private set; } = null!;
    public string Log { get { lock (log) return log.ToString(); } }
    /// <summary>Dòng đầu tiên trên stdout của tiến trình con (với <c>consoleCodePage</c>: kết quả lệnh <c>chcp</c>).</summary>
    public string? FirstOutputLine { get; private set; }

    private WebAppProcess(string workDirectory, string databasePath, Process process)
    {
        WorkDirectory = workDirectory;
        DatabasePath = databasePath;
        this.process = process;
    }

    [GeneratedRegex(@"Now listening on: (http://127\.0\.0\.1:\d+)")]
    private static partial Regex Listening();

    /// <param name="extraArgs">Tham số dòng lệnh bổ sung.</param>
    /// <param name="connectionString">Chuỗi kết nối; mặc định là tệp tuyệt đối trong thư mục tạm.</param>
    /// <param name="consoleCodePage">
    /// BUG-021: nếu có, chạy ứng dụng qua <c>cmd /d /s /c "chcp N&gt;nul &amp;&amp; chcp &amp;&amp; dotnet …"</c> để console riêng của
    /// tiến trình con ở đúng code page N trước khi ứng dụng khởi động (dòng log đầu là kết quả <c>chcp</c>, để test xác nhận điều kiện).
    /// </param>
    public static async Task<WebAppProcess> StartAsync(string[]? extraArgs = null, string? connectionString = null, int? consoleCodePage = null)
    {
        var work = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "msa-devfix027a-http-" + Guid.NewGuid().ToString("N"))).FullName;
        var database = Path.Combine(work, "isolated.db");
        var appArgs = new List<string> { Path.Combine(AppContext.BaseDirectory, "MSA.Analyzer.Web.dll"),
            "--urls", "http://127.0.0.1:0", "--environment", "Production",
            "--ConnectionStrings:AnalyzerDatabase", connectionString ?? $"Data Source={database}" };
        appArgs.AddRange(extraArgs ?? []);
        var info = new ProcessStartInfo
        {
            // Thư mục làm việc cố ý khác thư mục ứng dụng (SP-07).
            WorkingDirectory = work,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            // BUG-021: console ẩn riêng cho tiến trình con. Không dùng chung console với tiến trình chạy test, nên
            // SetConsoleOutputCP(65001) của ứng dụng không còn để lại code page UTF-8 cho các lần chạy sau trong cùng phiên.
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (consoleCodePage is { } codePage)
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Đặt code page console chỉ áp dụng trên Windows.");
            // /s: cmd bỏ cặp ngoặc kép ngoài cùng và chạy phần còn lại nguyên văn; /d: không chạy AutoRun.
            // Trong ngoặc kép, & | < > ^ là chữ thường với cmd; chỉ % và ! (mở rộng biến) và " không dùng được.
            foreach (var arg in appArgs)
                if (arg.IndexOfAny(['"', '%', '!']) >= 0)
                    throw new ArgumentException("Tham số chứa ký tự không an toàn cho cmd: " + arg);
            info.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            info.Arguments = $"/d /s /c \"chcp {codePage}>nul && chcp && \"dotnet\" {string.Join(' ', appArgs.Select(a => $"\"{a}\""))}\"";
        }
        else
        {
            info.FileName = "dotnet";
            foreach (var arg in appArgs) info.ArgumentList.Add(arg);
        }
        foreach (var name in new[] { "ASPNETCORE_ENVIRONMENT", "DOTNET_ENVIRONMENT", "ASPNETCORE_CONTENTROOT", "DOTNET_CONTENTROOT", "ASPNETCORE_URLS" })
            info.Environment.Remove(name);

        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        var app = new WebAppProcess(work, database, process);
        var listening = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnLine(string? line)
        {
            if (line is null) return;
            lock (app.log) app.log.AppendLine(line);
            var match = Listening().Match(line);
            if (match.Success) listening.TrySetResult(match.Groups[1].Value);
        }
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null && app.FirstOutputLine is null) app.FirstOutputLine = e.Data;
            OnLine(e.Data);
        };
        process.ErrorDataReceived += (_, e) => OnLine(e.Data);
        process.Exited += (_, _) => listening.TrySetException(new InvalidOperationException("Ứng dụng đã dừng khi khởi động:\n" + app.Log));
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        var completed = await Task.WhenAny(listening.Task, Task.Delay(TimeSpan.FromSeconds(90)));
        if (completed != listening.Task)
        {
            await app.DisposeAsync();
            throw new TimeoutException("Ứng dụng không khởi động trong 90 giây:\n" + app.Log);
        }
        app.BaseAddress = new Uri(await listening.Task);
        return app;
    }

    public HttpClient CreateClient() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = true, CookieContainer = new CookieContainer()
    })
    { BaseAddress = BaseAddress, Timeout = TimeSpan.FromMinutes(2) };

    public AnalyzerDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AnalyzerDbContext>()
        .UseSqlite($"Data Source={DatabasePath};Pooling=False").Options);

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
        catch (InvalidOperationException) { }
        process.Dispose();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(WorkDirectory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [GeneratedRegex(@"<input[^>]*name=""__RequestVerificationToken""[^>]*value=""([^""]+)""")]
    private static partial Regex AntiforgeryInput();

    [GeneratedRegex(@"<input[^>]*name=""Token""[^>]*value=""([0-9a-fA-F-]{36})""")]
    private static partial Regex TokenInput();

    public static string Antiforgery(string html) => AntiforgeryInput().Match(html) is { Success: true } m
        ? WebUtility.HtmlDecode(m.Groups[1].Value) : throw new InvalidOperationException("Không thấy antiforgery token.");

    public static string StudyToken(string html) => TokenInput().Match(html) is { Success: true } m
        ? m.Groups[1].Value : throw new InvalidOperationException("Không thấy Token.");
}

[CollectionDefinition(Name)]
public sealed class WebAppCollection : ICollectionFixture<WebAppFixture>
{
    public const string Name = "Ứng dụng web chạy thật (DEV-FIX-027A)";
}

public sealed class WebAppFixture : IAsyncLifetime
{
    public WebAppProcess App { get; private set; } = null!;
    public async Task InitializeAsync() => App = await WebAppProcess.StartAsync();
    public async Task DisposeAsync() => await App.DisposeAsync();
}
