using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.RazorPages.Infrastructure;
using Microsoft.AspNetCore.Routing;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.Hosting;

/// <summary>DEV-FIX-027C, BUG-033: bộ lọc POST không khớp handler (kiểm trực tiếp, không qua HTTP).</summary>
public sealed class DevFix027cUnmatchedHandlerFilterTests
{
    private static HandlerMethodDescriptor Handler(string method, string? name) =>
        new() { HttpMethod = method, Name = name, MethodInfo = typeof(DevFix027cUnmatchedHandlerFilterTests).GetMethod(nameof(Handler), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!, Parameters = [] };

    private static async Task<(PageHandlerExecutingContext Context, bool NextCalled)> RunAsync(string method, HandlerMethodDescriptor[] handlers,
        HandlerMethodDescriptor? selected = null, Action<HttpContext>? setup = null)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = method;
        setup?.Invoke(http);
        var descriptor = new CompiledPageActionDescriptor { HandlerMethods = handlers };
        var page = new PageContext(new ActionContext(http, new RouteData(), descriptor));
        var filters = new List<IFilterMetadata>();
        var context = new PageHandlerExecutingContext(page, filters, selected, new Dictionary<string, object?>(), new object());
        var called = false;
        await new RejectUnmatchedHandlerAttribute().OnPageHandlerExecutionAsync(context, () =>
        {
            called = true;
            return Task.FromResult(new PageHandlerExecutedContext(page, filters, selected, new object()));
        });
        return (context, called);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PostToPageWithoutPostHandler_Returns405_AllowGetHead(bool hasOnGet)
    {
        var (context, next) = await RunAsync("POST", hasOnGet ? [Handler("GET", null)] : []);
        Assert.False(next);
        Assert.Equal(405, Assert.IsType<StatusCodeResult>(context.Result).StatusCode);
        Assert.Equal("GET, HEAD", context.HttpContext.Response.Headers.Allow.ToString());
    }

    [Fact]
    public async Task PostWithUnknownHandlerName_ToPageWithNamedPostHandlers_Returns404()
    {
        var (context, next) = await RunAsync("POST", [Handler("GET", null), Handler("POST", "Save"), Handler("POST", "Analyze")]);
        Assert.False(next);
        Assert.IsType<NotFoundResult>(context.Result);
        Assert.Equal("", context.HttpContext.Response.Headers.Allow.ToString());
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("HEAD")]
    public async Task GetAndHead_WithoutHandler_StillRenderPage(string method)
    {
        var (context, next) = await RunAsync(method, []);
        Assert.True(next);
        Assert.Null(context.Result);
    }

    [Fact]
    public async Task PostWithSelectedHandler_IsNotAffected()
    {
        var save = Handler("POST", "Save");
        var (context, next) = await RunAsync("POST", [Handler("GET", null), save], save);
        Assert.True(next);
        Assert.Null(context.Result);
    }

    /// <summary>
    /// Trang lỗi được chạy lại với phương thức POST gốc (UseStatusCodePagesWithReExecute, UseExceptionHandler) phải dựng được,
    /// dù trang lỗi không có handler POST. Thiếu điều này thì POST lỗi sẽ nhận 405 trống thay cho trang tiếng Việt.
    /// </summary>
    [Fact]
    public async Task ErrorReExecution_OfPostRequest_IsNotRejected()
    {
        var (statusContext, statusNext) = await RunAsync("POST", [], setup: http =>
            http.Features.Set<IStatusCodeReExecuteFeature>(new StatusCodeReExecuteFeature { OriginalPath = "/Reports", OriginalPathBase = "" }));
        Assert.True(statusNext);
        Assert.Null(statusContext.Result);

        var (errorContext, errorNext) = await RunAsync("POST", [Handler("GET", null)], setup: http =>
            http.Features.Set<IExceptionHandlerFeature>(new ExceptionHandlerFeature { Error = new InvalidOperationException("x"), Path = "/Studies" }));
        Assert.True(errorNext);
        Assert.Null(errorContext.Result);
    }

    [Fact]
    public void AllowHeader_AlwaysListsGetHead_AndPostOnlyWhenPresent()
    {
        Assert.Equal("GET, HEAD", RejectUnmatchedHandlerAttribute.AllowHeader([]));
        Assert.Equal("GET, HEAD", RejectUnmatchedHandlerAttribute.AllowHeader(["GET"]));
        Assert.Equal("GET, HEAD, POST", RejectUnmatchedHandlerAttribute.AllowHeader(["post", "GET"]));
    }
}

/// <summary>DEV-FIX-027C, BUG-031/BUG-035: Job Object kill-on-close, chạy tiến trình con không chờ EOF, dọn thư mục tạm.</summary>
public sealed class DevFix027cChildProcessTests
{
    /// <summary>
    /// Lệnh thoát với mã 0 sau khoảng 1 giây nhưng để lại tiến trình cháu (ping ~120 s) kế thừa pipe stdout, giống nút MSBuild dùng lại
    /// của BUG-031. Tiến trình cháu chỉ được tạo sau 1 giây (ping -n 2), tức sau lúc gán job.
    /// </summary>
    private static ProcessStartInfo ExitsButLeavesGrandchildHoldingStdout() =>
        new(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe", "/d /s /c \"ping -n 2 127.0.0.1 >nul & start /b ping -n 120 127.0.0.1\"")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
        };

    /// <summary>
    /// Tái hiện cơ chế của BUG-031 (tiến trình đã thoát nhưng pipe stdout vẫn mở vì tiến trình cháu kế thừa) và cách BUG-035 xử lý
    /// (đóng job: hệ điều hành dừng tiến trình cháu, pipe đóng). Đóng job ở đây tương đương việc testhost chết bất thường.
    /// </summary>
    [Fact]
    public async Task GrandchildHoldingStdout_KeepsPipeOpenAfterChildExits_UntilJobIsClosed()
    {
        Assert.True(OperatingSystem.IsWindows(), "Bộ test chạy trên Windows (Job Object).");
        var job = ChildProcessJob.Create();
        try
        {
            Assert.True(job.IsActive);
            using var process = new Process { StartInfo = ExitsButLeavesGrandchildHoldingStdout() };
            process.Start();
            job.Assign(process);
            Assert.True(job.Contains(process), "Tiến trình con phải nằm trong job.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(0, process.ExitCode);
            // Tiến trình con đã thoát mà pipe chưa đóng: ai chờ EOF ở đây sẽ treo tới khi tiến trình cháu thoát.
            Assert.NotSame(stdout, await Task.WhenAny(stdout, Task.Delay(TimeSpan.FromSeconds(3))));
            job.Dispose();
            await stdout.WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally
        {
            job.Dispose();
        }
    }

    [Fact]
    public async Task RunAsync_ReturnsWhenChildExits_WithoutWaitingForPipeEof()
    {
        var watch = Stopwatch.StartNew();
        var result = await PublishPackageTests.RunAsync(ExitsButLeavesGrandchildHoldingStdout(), TimeSpan.FromMinutes(1));
        Assert.Equal(0, result.ExitCode);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"RunAsync chờ {watch.Elapsed.TotalSeconds:F1} s (chờ EOF của pipe?).");
    }

    [Fact]
    public async Task RunAsync_Timeout_KillsTreeAndThrows()
    {
        var info = new ProcessStartInfo("ping") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-n", "120", "127.0.0.1" }) info.ArgumentList.Add(arg);
        var watch = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => PublishPackageTests.RunAsync(info, TimeSpan.FromSeconds(2)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void CleanStale_RemovesDirectoriesOfDeadOwners_AndOldLegacyOnes_KeepsLiveAndRecent()
    {
        int deadPid;
        long deadStart;
        using (var dead = Process.Start(new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe", "/d /c exit 0")
               { UseShellExecute = false, CreateNoWindow = true })!)
        {
            deadPid = dead.Id;
            deadStart = dead.StartTime.ToUniversalTime().Ticks;
            dead.WaitForExit();
        }
        var temp = Path.GetTempPath();
        var deadDir = Directory.CreateDirectory(Path.Combine(temp, "msa-http-" + Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(deadDir, "msa-test-owner.txt"), $"{deadPid} {deadStart}");
        var liveDir = TestTempDirectories.Create("msa-http-");
        var oldLegacy = Directory.CreateDirectory(Path.Combine(temp, "msa-devfix027a-http-" + Guid.NewGuid().ToString("N"))).FullName;
        Directory.SetLastWriteTimeUtc(oldLegacy, DateTime.UtcNow.AddDays(-2));
        var recentLegacy = Directory.CreateDirectory(Path.Combine(temp, "msa-devfix027a-http-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            TestTempDirectories.CleanStale();
            Assert.False(Directory.Exists(deadDir), "Thư mục của tiến trình test đã chết phải được dọn.");
            Assert.True(Directory.Exists(liveDir), "Thư mục của tiến trình đang chạy không được xóa.");
            Assert.False(Directory.Exists(oldLegacy), "Thư mục kiểu cũ quá 24 giờ phải được dọn.");
            Assert.True(Directory.Exists(recentLegacy), "Thư mục kiểu cũ còn mới (có thể của lượt đang chạy) không được xóa.");
        }
        finally
        {
            foreach (var dir in new[] { deadDir, liveDir, oldLegacy, recentLegacy }) TestTempDirectories.TryDelete(dir);
        }
    }
}
