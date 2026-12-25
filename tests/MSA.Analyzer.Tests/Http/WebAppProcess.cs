using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Tests.Hosting;

namespace MSA.Analyzer.Tests.Http;

/// <summary>
/// Chạy bản build thật của MSA.Analyzer.Web (Kestrel, Production) trong tiến trình con với CSDL SQLite tạm, cô lập.
/// Không cần gói kiểm thử bổ sung (Microsoft.AspNetCore.Mvc.Testing): kiểm được cả header Kestrel, giới hạn kích thước yêu cầu
/// và việc khởi động từ thư mục làm việc khác thư mục ứng dụng (SP-07).
/// <para>DEV-FIX-027C:</para>
/// <list type="bullet">
/// <item>BUG-034: ứng dụng nhận <c>--webroot</c> là webroot dựng từ manifest tệp tĩnh của bản build (<see cref="TestWebRoot"/>),
/// nên <c>/css/site.css</c>, <c>/js/site.js</c>… có nội dung và <c>Content-Type</c> như bản triển khai (trước đây 200 rỗng).</item>
/// <item>BUG-035: tiến trình con nằm trong Job Object kill-on-close (<see cref="ChildProcessJob"/>): testhost chết thì hệ điều hành dừng
/// ứng dụng; thư mục tạm có đánh dấu chủ sở hữu và được dọn ở lần chạy sau (<see cref="TestTempDirectories"/>).
/// stdout/stderr được đọc trên hai luồng riêng (không qua thread pool), nên dòng "Now listening on" được ghi nhận ngay cả khi
/// thread pool của testhost nghẽn; hết hạn chờ vẫn kiểm lại tín hiệu trước khi báo lỗi. <see cref="DisposeAsync"/> gọi nhiều lần an toàn.</item>
/// </list>
/// </summary>
public sealed partial class WebAppProcess : IAsyncDisposable
{
    /// <summary>Thời hạn chờ ứng dụng báo "Now listening on".</summary>
    public static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(90);

    private readonly Process process;
    private readonly ChildProcessJob job;
    private readonly List<Thread> readers = [];
    private readonly StringBuilder log = new();
    private int disposed;
    public string WorkDirectory { get; }
    public string DatabasePath { get; }
    public Uri BaseAddress { get; private set; } = null!;
    public string Log { get { lock (log) return log.ToString(); } }

    /// <summary>DEV-FIX-035A (BUG-052): hạn mức chờ một dòng log của tiến trình con (console được đọc bất đồng bộ trên luồng riêng).</summary>
    public static readonly TimeSpan LogTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// DEV-FIX-035A (BUG-052): chờ có hạn mức (<see cref="LogTimeout"/>) tới khi log chứa đủ mọi <paramref name="fragments"/>, rồi trả log.
    /// Dùng thay cho đọc <see cref="Log"/> một lần ngay sau yêu cầu: dưới tải máy, dòng log có thể tới sau phản hồi HTTP.
    /// Hết hạn thì trả log hiện có (phép kiểm của test báo lỗi kèm nội dung).
    /// </summary>
    public async Task<string> WaitForLogAsync(params string[] fragments)
    {
        var deadline = Environment.TickCount64 + (long)LogTimeout.TotalMilliseconds;
        while (!fragments.All(f => Log.Contains(f, StringComparison.Ordinal)) && Environment.TickCount64 < deadline) await Task.Delay(50);
        return Log;
    }
    /// <summary>
    /// BUG-025: dòng kết quả của đầu dò console (chỉ có khi dùng <c>consoleCodePage</c>), dạng
    /// <c>MSA-CONSOLE-PROBE outCP=N inCP=M</c>. Đầu dò chạy trong đúng console của tiến trình ứng dụng, ngay trước <c>dotnet</c>.
    /// </summary>
    public string? ConsoleProbeLine { get; private set; }
    /// <summary>Code page <b>đầu ra</b> của console (GetConsoleOutputCP, chính là <c>Console.OutputEncoding</c> mà ứng dụng .NET thấy).</summary>
    public int? ConsoleOutputCodePage { get; private set; }
    /// <summary>Code page đầu vào của console (GetConsoleCP, cũng là giá trị lệnh <c>chcp</c> hiện ra). Chỉ để chẩn đoán.</summary>
    public int? ConsoleInputCodePage { get; private set; }

    private WebAppProcess(string workDirectory, string databasePath, Process process, ChildProcessJob job)
    {
        WorkDirectory = workDirectory;
        DatabasePath = databasePath;
        this.process = process;
        this.job = job;
    }

    /// <summary>
    /// TASK-034: tệp CSDL thật của ứng dụng (để gieo tài khoản test): mặc định <c>isolated.db</c>; nếu test truyền chuỗi kết nối riêng thì
    /// lấy Data Source của chuỗi đó (đường dẫn tương đối tính theo <c>--contentRoot</c>, mặc định thư mục ứng dụng, như Program).
    /// </summary>
    private static string DatabaseFile(string isolated, string? connectionString, string[]? extraArgs)
    {
        if (connectionString is null) return isolated;
        var source = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connectionString).DataSource;
        if (Path.IsPathRooted(source)) return source;
        var args = extraArgs ?? [];
        var index = Array.FindIndex(args, a => a.TrimStart('-', '/').Equals("contentRoot", StringComparison.OrdinalIgnoreCase));
        var root = index >= 0 && index + 1 < args.Length ? args[index + 1] : AppContext.BaseDirectory;
        return Path.GetFullPath(Path.Combine(root, source));
    }

    /// <summary>PID của tiến trình con (để kiểm vòng đời trong test).</summary>
    public int ProcessId => process.Id;

    /// <summary>Tiến trình con nằm trong Job Object kill-on-close của tiến trình test (Windows, kiểm bằng IsProcessInJob).</summary>
    public bool BoundToTestProcess => job.Contains(process);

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

    /// <summary>TASK-034: giới hạn tần suất nới rộng cho hồi quy (không dùng cho test giới hạn tần suất).</summary>
    public static readonly string[] RelaxedRateLimits =
    [
        "--RateLimiting:LoginPermitLimit", "100000", "--RateLimiting:UploadConcurrencyPerUser", "1000",
        "--RateLimiting:UploadPermitsPerMinute", "100000", "--RateLimiting:AnalysisConcurrencyPerUser", "1000",
        "--RateLimiting:GlobalPermitsPerMinute", "1000000", "--RateLimiting:DrainConcurrency", "64"
    ];

    /// <param name="extraArgs">Tham số dòng lệnh bổ sung.</param>
    /// <param name="connectionString">Chuỗi kết nối; mặc định là tệp tuyệt đối trong thư mục tạm.</param>
    /// <param name="consoleCodePage">
    /// BUG-021/BUG-025: nếu có, chạy ứng dụng qua <c>cmd /d /s /c "chcp N&gt;nul &amp;&amp; &lt;đầu dò&gt; &amp;&amp; dotnet …"</c>.
    /// <c>chcp N</c> đặt cả code page đầu vào lẫn đầu ra của console riêng của tiến trình con; đầu dò (PowerShell) đọc lại
    /// code page <b>đầu ra</b> thật trong đúng console đó, ngay trước khi ứng dụng khởi động, và ghi vào <see cref="ConsoleOutputCodePage"/>
    /// để test xác nhận điều kiện tiên quyết. Lệnh nào trong chuỗi lỗi thì ứng dụng không khởi động và <c>StartAsync</c> ném lỗi.
    /// </param>
    /// <param name="applicationDll">TASK-032: tệp <c>MSA.Analyzer.Web.dll</c> cần chạy (ví dụ trong gói publish); mặc định là bản build trong thư mục test.</param>
    public static async Task<WebAppProcess> StartAsync(string[]? extraArgs = null, string? connectionString = null, int? consoleCodePage = null,
        string? applicationDll = null)
    {
        var work = TestTempDirectories.Create("msa-http-");
        var database = Path.Combine(work, "isolated.db");
        var appArgs = new List<string> { applicationDll ?? Path.Combine(AppContext.BaseDirectory, "MSA.Analyzer.Web.dll"),
            "--urls", "http://127.0.0.1:0", "--environment", "Production",
            "--ConnectionStrings:AnalyzerDatabase", connectionString ?? $"Data Source={database}" };
        // BUG-034: webroot thật (đường dẫn tuyệt đối, không phụ thuộc content root).
        if (!(extraArgs ?? []).Any(a => a.TrimStart('-', '/').StartsWith("webroot", StringComparison.OrdinalIgnoreCase)))
            appArgs.AddRange(["--webroot", TestWebRoot.Path]);
        // DEV-FIX-031A (ADR-003 §4.5.8(2)): hồi quy HTTP chạy với bộ canh lệnh ghi ở chế độ ném lỗi dù ứng dụng chạy Production.
        if (!(extraArgs ?? []).Any(a => a.Contains("WriteGate:Guard", StringComparison.OrdinalIgnoreCase)) &&
            Environment.GetEnvironmentVariable("Database__WriteGate__Guard") is null)
            appArgs.AddRange(["--Database:WriteGate:Guard", "Throw"]);
        // TASK-034 (ADR-002 §4.7): hồi quy HTTP (nhiều yêu cầu, tải lên/phân tích đồng thời của cùng một người dùng test) chạy với giới hạn
        // tần suất nới rộng. Test nào truyền bất kỳ khóa RateLimiting:* thì giữ mặc định của ứng dụng cho các khóa còn lại (Task034RateLimitTests).
        if (!(extraArgs ?? []).Any(a => a.Contains("RateLimiting:", StringComparison.OrdinalIgnoreCase)))
            appArgs.AddRange(RelaxedRateLimits);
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
        var app = new WebAppProcess(work, DatabaseFile(database, connectionString, extraArgs), process, ChildProcessJob.Create());
        var listening = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnLine(string? line)
        {
            if (line is null) return;
            lock (app.log) app.log.AppendLine(line);
            var match = Listening().Match(line);
            if (match.Success) listening.TrySetResult(match.Groups[1].Value);
        }
        void OnOutputLine(string? line)
        {
            if (line is not null && app.ConsoleProbeLine is null && line.StartsWith(ProbePrefix, StringComparison.Ordinal))
            {
                app.ConsoleProbeLine = line;
                if (ProbeLine().Match(line) is { Success: true } probe)
                {
                    app.ConsoleOutputCodePage = int.Parse(probe.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                    app.ConsoleInputCodePage = int.Parse(probe.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                }
            }
            OnLine(line);
        }
        process.Exited += (_, _) => listening.TrySetException(new InvalidOperationException("Ứng dụng đã dừng khi khởi động."));
        try
        {
            process.Start();
            app.job.Assign(process);
            app.StartReader(process.StandardOutput, OnOutputLine, "stdout");
            app.StartReader(process.StandardError, OnLine, "stderr");
            await Task.WhenAny(listening.Task, Task.Delay(StartTimeout));
            // Kiểm lại trước khi báo hết hạn: khi máy rất bận, tín hiệu và bộ hẹn giờ có thể hoàn tất gần như cùng lúc.
            if (!listening.Task.IsCompleted && Listening().Match(app.Log) is { Success: true } late)
                listening.TrySetResult(late.Groups[1].Value);
            if (!listening.Task.IsCompleted)
                throw new TimeoutException($"Ứng dụng không khởi động trong {StartTimeout.TotalSeconds:F0} giây:\n" + app.Log);
            app.BaseAddress = new Uri(await listening.Task);
            return app;
        }
        catch (Exception e)
        {
            // Dọn trước (dừng tiến trình, chờ hai luồng đọc hết pipe) để thông điệp có đủ log của ứng dụng.
            await app.DisposeAsync();
            if (listening.Task.IsFaulted && listening.Task.Exception?.InnerException == e)
                throw new InvalidOperationException("Ứng dụng đã dừng khi khởi động:\n" + app.Log, e);
            throw;
        }
    }

    /// <summary>Đọc từng dòng trên luồng riêng (đồng bộ), không phụ thuộc thread pool. Luồng kết thúc khi pipe đóng.</summary>
    private void StartReader(StreamReader reader, Action<string?> onLine, string name)
    {
        var thread = new Thread(() =>
        {
            try
            {
                string? line;
                while ((line = reader.ReadLine()) is not null) onLine(line);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        }) { IsBackground = true, Name = "WebAppProcess " + name };
        readers.Add(thread);
        thread.Start();
    }

    private readonly Task034.SessionCache sessions = new();

    /// <summary>
    /// TASK-034: client đã đăng nhập là <see cref="Task034.TestUser.Engineer"/> (Kỹ sư MSA: mọi thao tác nghiệp vụ mà các test hồi quy
    /// trước TASK-034 dùng). Tài khoản được tạo trong CSDL tạm và đăng nhập qua trang thật ở yêu cầu đầu tiên.
    /// </summary>
    public HttpClient CreateClient() => CreateClient(Task034.TestUser.Engineer);

    /// <summary>TASK-034: client đã đăng nhập là <paramref name="user"/>.</summary>
    public HttpClient CreateClient(Task034.TestUser user)
    {
        var cookies = new CookieContainer();
        var handler = new Task034.SignedInHandler(() => sessions.GetAsync(this, user), cookies, BaseAddress)
        {
            InnerHandler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = true, CookieContainer = cookies }
        };
        return new HttpClient(handler) { BaseAddress = BaseAddress, Timeout = TimeSpan.FromMinutes(2) };
    }

    /// <summary>TASK-034: client chưa đăng nhập.</summary>
    public HttpClient CreateAnonymousClient() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = true, CookieContainer = new CookieContainer()
    })
    { BaseAddress = BaseAddress, Timeout = TimeSpan.FromMinutes(2) };

    /// <summary>TASK-034: dòng header <c>Cookie: …</c> của phiên đăng nhập (cho máy khách TCP thô).</summary>
    public async Task<string> CookieHeaderAsync(Task034.TestUser? user = null)
    {
        var cookie = await sessions.GetAsync(this, user ?? Task034.TestUser.Engineer);
        return $"Cookie: {cookie.Name}={cookie.Value}\r\n";
    }

    /// <summary>TASK-034: cookie đăng nhập của người dùng (tạo tài khoản và đăng nhập một lần cho mỗi ứng dụng).</summary>
    public Task<Cookie> SessionCookieAsync(Task034.TestUser user) => sessions.GetAsync(this, user);

    public AnalyzerDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AnalyzerDbContext>()
        .UseSqlite($"Data Source={DatabasePath};Pooling=False").Options);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 1) return;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await process.WaitForExitAsync(wait.Token);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
        // Đóng job: hệ điều hành dừng mọi tiến trình còn sót trong job (kể cả khi Kill ở trên thất bại).
        job.Dispose();
        foreach (var reader in readers) reader.Join(TimeSpan.FromSeconds(10));
        process.Dispose();
        SqliteConnection.ClearAllPools();
        TestTempDirectories.TryDelete(WorkDirectory);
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

/// <summary>
/// BUG-035: an toàn khi khởi động thất bại. xUnit vẫn gọi <see cref="DisposeAsync"/> sau khi <see cref="InitializeAsync"/> ném lỗi;
/// trước đây <c>App</c> chưa được gán nên dọn dẹp ném NullReferenceException che mất lỗi khởi động.
/// </summary>
public sealed class WebAppFixture : IAsyncLifetime
{
    private WebAppProcess? app;
    public WebAppProcess App => app ?? throw new InvalidOperationException("Ứng dụng web của fixture chưa khởi động được (xem lỗi khởi tạo fixture).");
    public async ValueTask InitializeAsync() => app = await WebAppProcess.StartAsync();
    public async ValueTask DisposeAsync()
    {
        if (app is not null) await app.DisposeAsync();
    }
}
