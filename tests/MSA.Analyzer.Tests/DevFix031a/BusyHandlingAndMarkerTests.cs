using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Tests.Hosting;
using MSA.Analyzer.Web.Hosting;
using MSA.Analyzer.Web.Pages;

namespace MSA.Analyzer.Tests.DevFix031a;

/// <summary>
/// DEV-FIX-031A: lớp chặn cuối 503 + <c>Retry-After</c> (ADR-003 §4.5.4) và dấu vết tiến trình <c>.instance</c> (§4.5.7(2)).
/// </summary>
public sealed class BusyHandlingAndMarkerTests
{
    private static async Task<HttpContext> InvokeAsync(RequestDelegate endpoint)
    {
        var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var app = new ApplicationBuilder(services);
        app.UseWriteGateBusyHandler();
        app.Run(endpoint);
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = "POST";
        context.Request.Path = "/Studies";
        await app.Build()(context);
        return context;
    }

    [Fact]
    public async Task UnhandledGateTimeout_Returns503_WithRetryAfter_NotServerError()
    {
        var context = await InvokeAsync(_ => throw new WriteGateTimeoutException(TimeSpan.FromSeconds(15)));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
        Assert.Equal("5", context.Response.Headers.RetryAfter.ToString());
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task UnhandledGateTimeout_ThroughStatusCodeReExecute_Keeps503AndRetryAfter_WithVietnamesePage()
    {
        // Cùng thứ tự middleware như Program.cs: UseStatusCodePagesWithReExecute rồi UseWriteGateBusyHandler.
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        app.UseStatusCodePagesWithReExecute("/StatusCode/{0}");
        app.UseWriteGateBusyHandler();
        app.MapPost("/ghi", (HttpContext _) => { throw new WriteGateTimeoutException(TimeSpan.FromSeconds(15)); });
        app.MapMethods("/StatusCode/{code}", ["GET", "POST"], (int code) => Results.Text($"Trang lỗi {code}: {WriteGateTimeoutException.BusyMessage}", "text/plain; charset=utf-8"));
        await app.StartAsync();
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
            using var response = await client.PostAsync("/ghi", new StringContent(""));
            Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal(TimeSpan.FromSeconds(5), response.Headers.RetryAfter?.Delta);
            Assert.Equal($"Trang lỗi 503: {WriteGateTimeoutException.BusyMessage}", await response.Content.ReadAsStringAsync());
        }
        finally { await app.StopAsync(); }
    }

    [Fact]
    public async Task OtherExceptions_AreNotSwallowed()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => InvokeAsync(_ => throw new InvalidOperationException("x")));
        var ok = await InvokeAsync(c => { c.Response.StatusCode = 204; return Task.CompletedTask; });
        Assert.Equal(204, ok.Response.StatusCode);
        Assert.False(ok.Response.Headers.ContainsKey("Retry-After"));
    }

    [Fact]
    public void StatusPage503_ShowsVietnameseBusyMessage()
    {
        var http = new DefaultHttpContext();
        http.Response.StatusCode = 503;
        var page = new StatusCodeModel
        {
            PageContext = new Microsoft.AspNetCore.Mvc.RazorPages.PageContext { HttpContext = http, RouteData = new Microsoft.AspNetCore.Routing.RouteData() }
        };
        var message = page.Describe();
        Assert.Equal(("Hệ thống đang bận", WriteGateTimeoutException.BusyMessage, true), (message.Title, message.Detail, message.DataNotSaved));
    }

    // ---------- §4.5.7(2): tệp dấu vết tiến trình ----------

    private static string Connection(DirectoryInfo directory) => $"Data Source={Path.Combine(directory.FullName, "data.db")}";

    [Fact]
    public void MarkerPath_IsNextToDatabase_AndNullForMemory()
    {
        Assert.Equal(Path.GetFullPath(Path.Combine("App_Data", "msa-analyzer.instance")),
            SqliteInstanceMarker.MarkerPathFor("Data Source=App_Data/msa-analyzer.db"));
        Assert.Null(SqliteInstanceMarker.MarkerPathFor("Data Source=:memory:"));
        Assert.Null(SqliteInstanceMarker.MarkerPathFor("Data Source=x;Mode=Memory;Cache=Shared"));
    }

    [Fact]
    public void Marker_WritesPidAndHeartbeat_WithoutWarningWhenAlone_AndKeepsFileOnStop()
    {
        var directory = Directory.CreateTempSubdirectory("msa-marker-");
        try
        {
            var logger = new ListLogger<SqliteInstanceMarker>();
            var time = new ManualTimeProvider(new DateTimeOffset(2026, 12, 20, 1, 0, 0, TimeSpan.Zero));
            using (var marker = SqliteInstanceMarker.Start(Connection(directory), logger, time, TimeSpan.FromHours(1))!)
            {
                var text = File.ReadAllText(marker.MarkerPath);
                Assert.Contains($"pid={Environment.ProcessId}\n", text);
                Assert.Contains($"machine={Environment.MachineName}\n", text);
                Assert.Contains("updated=2026-12-20T01:00:00.0000000+00:00", text);
                Assert.Equal(0, marker.Warnings);
            }
            var stopped = File.ReadAllText(Path.Combine(directory.FullName, "data.instance"));
            Assert.Contains("stopped=", stopped);
            Assert.True(File.Exists(Path.Combine(directory.FullName, "data.instance")));
            Assert.DoesNotContain(logger.Entries, e => e.Level >= LogLevel.Warning);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void Marker_OtherLiveProcessUpdatedRecently_LogsWarning_ButStarts()
    {
        var directory = Directory.CreateTempSubdirectory("msa-marker-");
        using var other = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1 >nul") { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            var now = new DateTimeOffset(2026, 12, 20, 1, 0, 0, TimeSpan.Zero);
            var path = Path.Combine(directory.FullName, "data.instance");
            // TASK-040 (L1, ADR-003 §4.5.10 mục 2): started phải khớp thời điểm khởi động thật của tiến trình kia; trước đây là "now − 5 phút" của
            // đồng hồ giả (trước thời điểm khởi động thật của tiến trình con), nay quy tắc mới coi đó là PID bị dùng lại. Chỉ sửa dữ liệu, không sửa khẳng định.
            var otherStarted = new DateTimeOffset(other.StartTime.ToUniversalTime(), TimeSpan.Zero);
            File.WriteAllText(path, $"pid={other.Id}\nmachine={Environment.MachineName}\nstarted={otherStarted:o}\nupdated={now.AddSeconds(-20):o}\n");
            var logger = new ListLogger<SqliteInstanceMarker>();
            using var marker = SqliteInstanceMarker.Start(Connection(directory), logger, new ManualTimeProvider(now), TimeSpan.FromHours(1))!;
            Assert.Equal(1, marker.Warnings);
            var warning = Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
            Assert.Contains(SqliteInstanceMarker.WarningMessage, warning.Message);
            Assert.Contains(other.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), warning.Message);
            // Tệp nay mang PID của tiến trình hiện tại.
            Assert.Contains($"pid={Environment.ProcessId}\n", File.ReadAllText(path));
        }
        finally
        {
            other.Kill(true);
            other.WaitForExit();
            directory.Delete(true);
        }
    }

    [Theory]
    [InlineData("stale")]
    [InlineData("stopped")]
    [InlineData("dead")]
    [InlineData("garbage")]
    public void Marker_StaleStoppedOrDeadOther_DoesNotWarn(string kind)
    {
        var directory = Directory.CreateTempSubdirectory("msa-marker-");
        try
        {
            var now = new DateTimeOffset(2026, 12, 20, 1, 0, 0, TimeSpan.Zero);
            // PID chắc chắn không còn sống: tiến trình con đã thoát.
            using var exited = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true, UseShellExecute = false })!;
            exited.WaitForExit();
            var livePid = Environment.ProcessId == 4 ? 8 : 4;
            var text = kind switch
            {
                "stale" => $"pid={exited.Id}\nmachine=MAY-KHAC\nstarted={now.AddHours(-1):o}\nupdated={now.AddSeconds(-61):o}\n",
                "stopped" => $"pid={exited.Id}\nmachine=MAY-KHAC\nstarted={now.AddHours(-1):o}\nupdated={now.AddSeconds(-5):o}\nstopped={now.AddSeconds(-4):o}\n",
                "dead" => $"pid={exited.Id}\nmachine={Environment.MachineName}\nstarted={now.AddHours(-1):o}\nupdated={now.AddSeconds(-5):o}\n",
                _ => $"khong-phai-dau-vet pid=abc {livePid}"
            };
            File.WriteAllText(Path.Combine(directory.FullName, "data.instance"), text);
            var logger = new ListLogger<SqliteInstanceMarker>();
            using var marker = SqliteInstanceMarker.Start(Connection(directory), logger, new ManualTimeProvider(now), TimeSpan.FromHours(1))!;
            Assert.Equal(0, marker.Warnings);
            Assert.DoesNotContain(logger.Entries, e => e.Level >= LogLevel.Warning);
        }
        finally { directory.Delete(true); }
    }
}
