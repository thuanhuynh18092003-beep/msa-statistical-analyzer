using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.Task039;

/// <summary>
/// TASK-039 mục 3 (R3-1..R3-8): Host không nằm trong <c>AllowedHosts</c> → 400 với trang tĩnh tiếng Việt và đủ header bảo mật.
/// Chạy trên ứng dụng thật (Kestrel, Production, CSDL tạm của <see cref="WebAppFixture"/>).
/// </summary>
[Collection(WebAppCollection.Name)]
public sealed class InvalidHostPageTests(WebAppFixture fixture)
{
    private WebAppProcess App => fixture.App;

    private static HttpRequestMessage Request(HttpMethod method, string path, string host, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = content };
        request.Headers.Host = host;
        return request;
    }

    private static void AssertSecurityHeadersOnce(HttpResponseMessage response)
    {
        Assert.Equal(SecurityHeaders.ContentSecurityPolicy, Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal(SecurityHeaders.PermissionsPolicy, Assert.Single(response.Headers.GetValues("Permissions-Policy")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
        Assert.Equal("same-origin", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
        Assert.False(response.Headers.Contains("Server"), "Không được phát header Server.");
    }

    public static TheoryData<string, string> Rejected => new()
    {
        { "GET", "/Studies" }, { "GET", "/" }, { "GET", "/healthz" }, { "GET", "/css/site.css" }, { "GET", "/khong-ton-tai" },
        { "POST", "/Studies/Create" }, { "POST", "/Account/Login" }
    };

    [Theory]
    [MemberData(nameof(Rejected))]
    public async Task UnknownHost_Returns400_VietnameseStaticPage_WithSecurityHeaders(string method, string path)
    {
        using var client = App.CreateAnonymousClient();
        int studiesBefore, eventsBefore;
        await using (var db = App.CreateDbContext())
            (studiesBefore, eventsBefore) = (await db.AnalysisStudies.CountAsync(), await db.AuditEvents.CountAsync());

        foreach (var host in new[] { "evil.example", "evil.example:5000", "10.0.0.99", "EVIL.example." })
        {
            using var request = Request(new HttpMethod(method), path, host, method == "POST"
                ? new FormUrlEncodedContent(new Dictionary<string, string> { ["ModelCode"] = "EVIL", ["UserName"] = "evil" })
                : null);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("utf-8", response.Content.Headers.ContentType?.CharSet);
            Assert.True(response.Headers.CacheControl?.NoStore, "Trang Host sai không được lưu đệm.");
            AssertSecurityHeadersOnce(response);
            var body = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync());
            Assert.Equal(InvalidHostPage.Html, body);
            Assert.Contains("<title>Địa chỉ truy cập không hợp lệ</title>", body);
            Assert.Contains("Máy chủ không phục vụ tên miền hoặc địa chỉ này. Hãy mở ứng dụng bằng địa chỉ do bộ phận IT cung cấp.", body);
            Assert.DoesNotContain("Bad Request", body);
            Assert.DoesNotContain("evil", body, StringComparison.OrdinalIgnoreCase);
            if (path != "/") Assert.DoesNotContain(path.Trim('/'), body);
            Assert.DoesNotContain("<script", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("style", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<link", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("src=", body, StringComparison.OrdinalIgnoreCase);
            Assert.False(response.Headers.Contains("Set-Cookie"), "Yêu cầu bị từ chối không được tới antiforgery/xác thực.");
        }

        // R3-5: POST với Host sai không ghi gì.
        await using (var db = App.CreateDbContext())
            Assert.Equal((studiesBefore, eventsBefore), (await db.AnalysisStudies.CountAsync(), await db.AuditEvents.CountAsync()));
    }

    [Theory]
    [InlineData("/Studies")]
    [InlineData("/healthz")]
    public async Task UnknownHost_Head_Returns400_WithoutBody(string path)
    {
        using var client = App.CreateAnonymousClient();
        using var response = await client.SendAsync(Request(HttpMethod.Head, path, "evil.example"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        AssertSecurityHeadersOnce(response);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task ValidHost_KeepsPreviousBehaviour_AndOther400sStillUseStatusCodePage()
    {
        using var client = App.CreateAnonymousClient();
        foreach (var host in new[] { "localhost", $"localhost:{App.BaseAddress.Port}", "127.0.0.1" })
        {
            using var page = await client.SendAsync(Request(HttpMethod.Get, "/Account/Login", host));
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.DoesNotContain("Địa chỉ truy cập không hợp lệ", await page.Content.ReadAsStringAsync());
            using var redirect = await client.SendAsync(Request(HttpMethod.Get, "/Studies", host));
            Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
            using var health = await client.SendAsync(Request(HttpMethod.Get, "/healthz", host));
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        }

        // 400 khác (thiếu antiforgery) vẫn qua /StatusCode/400 như cũ (trang của ứng dụng, có layout), không phải trang Host sai.
        using var noToken = await client.SendAsync(Request(HttpMethod.Post, "/Account/Login", "localhost",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["Input.UserName"] = "x", ["Input.Password"] = "y" })));
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        var body = await noToken.Content.ReadAsStringAsync();
        Assert.NotEqual(InvalidHostPage.Html, body);
        Assert.DoesNotContain("Địa chỉ truy cập không hợp lệ", body);
        Assert.Contains("id=\"status-code-message\" data-status-code=\"400\"", body);
        AssertSecurityHeadersOnce(noToken);
    }

    /// <summary>
    /// R3-7: thứ tự startup filter trên chính service collection của <c>WebApplicationBuilder</c>: filter ghi trang đứng trước (bọc ngoài)
    /// startup filter Host Filtering của framework, filter đánh dấu đứng sau (bên trong).
    /// </summary>
    [Fact]
    public void StartupFilters_WrapOutsideHostFiltering_MarkInside()
    {
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder();
        builder.Services.AddInvalidHostPage();
        var filters = builder.Services.Select((d, i) => (d, i)).Where(x => x.d.ServiceType == typeof(Microsoft.AspNetCore.Hosting.IStartupFilter))
            .Select(x => (Name: x.d.ImplementationType?.Name ?? "", x.i)).ToList();
        var host = Assert.Single(filters, x => x.Name == "HostFilteringStartupFilter").i;
        Assert.True(filters.Single(x => x.Name == nameof(InvalidHostPage.OuterFilter)).i < host);
        Assert.True(filters.Single(x => x.Name == nameof(InvalidHostPage.MarkFilter)).i > host);
        Assert.Equal(nameof(InvalidHostPage.OuterFilter), filters.First().Name); // ngoài cùng
    }

    /// <summary>
    /// Ứng dụng tự trả 400 không có thân (yêu cầu đã qua Host Filtering, có dấu) → không bị thay bằng trang Host sai; không có dấu → thay.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pipeline_Bare400FromApplication_IsNotReplaced_OnlyUnmarked400Is(bool passedHostFiltering)
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection().BuildServiceProvider();
        var app = new Microsoft.AspNetCore.Builder.ApplicationBuilder(services);
        Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> terminal = b => b.Run(context =>
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return Task.CompletedTask;
        });
        // Ngoài → (Host Filtering: cho qua hoặc từ chối không thân) → dấu → ứng dụng.
        Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> hostFiltering = passedHostFiltering
            ? new InvalidHostPage.MarkFilter().Configure(terminal)
            : b => b.Run(context =>
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return Task.CompletedTask;
            });
        new InvalidHostPage.OuterFilter().Configure(hostFiltering)(app);
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        http.Request.Method = "GET";
        http.Response.Body = new MemoryStream();
        await app.Build()(http);
        Assert.Equal(400, http.Response.StatusCode);
        var body = Encoding.UTF8.GetString(((MemoryStream)http.Response.Body).ToArray());
        Assert.Equal(passedHostFiltering ? "" : InvalidHostPage.Html, body);
        Assert.Equal(!passedHostFiltering, http.Response.Headers.ContainsKey("Content-Security-Policy"));
    }

    /// <summary>Trang tĩnh: HTML hợp lệ tối thiểu, không có tài nguyên ngoài, chỉ chữ (R3-3).</summary>
    [Fact]
    public void Page_IsStaticPlainHtml()
    {
        Assert.StartsWith("<!DOCTYPE html>", InvalidHostPage.Html);
        Assert.Contains("<html lang=\"vi\">", InvalidHostPage.Html);
        Assert.Contains("<meta charset=\"utf-8\">", InvalidHostPage.Html);
        Assert.DoesNotContain("{", InvalidHostPage.Html);
        Assert.DoesNotMatch("(?i)<(script|style|link|img|iframe|object)|\\sstyle=|\\son[a-z]+=|href=|src=", InvalidHostPage.Html);
    }
}
