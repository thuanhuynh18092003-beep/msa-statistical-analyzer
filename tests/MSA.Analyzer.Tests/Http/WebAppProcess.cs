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
    /// <summary>
    /// BUG-025: dòng kết quả của đầu dò console (chỉ có khi dùng <c>consoleCodePage</c>), dạng
    /// <c>MSA-CONSOLE-PROBE outCP=N inCP=M</c>. Đầu dò chạy trong đúng console của tiến trình ứng dụng, ngay trước <c>dotnet</c>.
    /// </summary>
    public string? ConsoleProbeLine { get; private set; }
    /// <summary>Code page <b>đầu ra</b> của console (GetConsoleOutputCP, chính là <c>Console.OutputEncoding</c> mà ứng dụng .NET thấy).</summary>
    public int? ConsoleOutputCodePage { get; private set; }
    /// <summary>Code page đầu vào của console (GetConsoleCP, cũng là giá trị lệnh <c>chcp</c> hiện ra). Chỉ để chẩn đoán.</summary>
    public int? ConsoleInputCodePage { get; private set; }

    private WebAppProcess(string workDirectory, string databasePath, Process process)
    {
        WorkDirectory = workDirectory;
        DatabasePath = databasePath;
        this.process = process;
    }

    [GeneratedRegex(@"Now listening on: (http://127\.0\.0\.1:\d+)")]
    private static partial Regex Listening();

    private const string ProbePrefix = "MSA-CONSOLE-PROBE";

    [GeneratedRegex(@"^MSA-CONSOLE-PROBE outCP=(\d+) inCP=(\d+)$")]
    private static partial Regex ProbeLine();

    /// <summary>
    /// BUG-025: lệnh PowerShell (Windows PowerShell 5.1 có sẵn trong Windows) in code page đầu ra và đầu vào của console.
    /// <c>[Console]::OutputEncoding</c> của .NET đọc GetConsoleOutputCP, cùng nguồn với <c>Console.OutputEncoding</c> của ứng dụng.
    /// Không dùng <c>chcp</c> hay <c>mode con cp</c>: cả hai chỉ hiện code page đầu vào (GetConsoleCP).
    /// Mã hóa base64 UTF-16LE (<c>-EncodedCommand</c>) để không phải trích dẫn lồng trong dòng lệnh cmd.
    /// </summary>
    private static string ConsoleProbeCommand()
    {
        const string script =
            "try { $o = [Console]::OutputEncoding.CodePage; $i = [Console]::InputEncoding.CodePage; " +
            "[Console]::Out.WriteLine('" + ProbePrefix + " outCP=' + $o + ' inCP=' + $i); exit 0 } " +
            "catch { [Console]::Error.WriteLine('" + ProbePrefix + " error: ' + $_); exit 1 }";
        var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        return $"\"{powershell}\" -NoLogo -NoProfile -NonInteractive -EncodedCommand {encoded}";
    }

    /// <param name="extraArgs">Tham số dòng lệnh bổ sung.</param>
    /// <param name="connectionString">Chuỗi kết nối; mặc định là tệp tuyệt đối trong thư mục tạm.</param>
    /// <param name="consoleCodePage">
    /// BUG-021/BUG-025: nếu có, chạy ứng dụng qua <c>cmd /d /s /c "chcp N&gt;nul &amp;&amp; &lt;đầu dò&gt; &amp;&amp; dotnet …"</c>.
    /// <c>chcp N</c> đặt cả code page đầu vào lẫn đầu ra của console riêng của tiến trình con; đầu dò (PowerShell) đọc lại
    /// code page <b>đầu ra</b> thật trong đúng console đó, ngay trước khi ứng dụng khởi động, và ghi vào <see cref="ConsoleOutputCodePage"/>
    /// để test xác nhận điều kiện tiên quyết. Lệnh nào trong chuỗi lỗi thì ứng dụng không khởi động và <c>StartAsync</c> ném lỗi.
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
            info.Arguments = $"/d /s /c \"chcp {codePage}>nul && {ConsoleProbeCommand()} && \"dotnet\" {string.Join(' ', appArgs.Select(a => $"\"{a}\""))}\"";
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
            if (e.Data is not null && app.ConsoleProbeLine is null && e.Data.StartsWith(ProbePrefix, StringComparison.Ordinal))
            {
                app.ConsoleProbeLine = e.Data;
                if (ProbeLine().Match(e.Data) is { Success: true } probe)
                {
                    app.ConsoleOutputCodePage = int.Parse(probe.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                    app.ConsoleInputCodePage = int.Parse(probe.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                }
            }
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
