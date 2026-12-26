using MSA.Analyzer.Tests.Http;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.DevFix067;

/// <summary>
/// BUG-068 (F-033-03, QS-3 của QC-TASK-039): Kestrel trực tiếp nhận <c>Host:</c> rỗng hoặc toàn khoảng trắng như Host hợp lệ (200), bỏ qua
/// <c>AllowedHosts</c>. Nay: 400 với trang tĩnh tiếng Việt "Địa chỉ truy cập không hợp lệ" và đủ header bảo mật, như Host lạ.
/// Chạy trên ứng dụng thật (Kestrel, Production, <c>AllowedHosts=localhost;127.0.0.1;[::1]</c>) của <see cref="WebAppFixture"/>, gửi HTTP/1.1 thô qua TCP.
/// </summary>
[Collection(WebAppCollection.Name)]
public sealed class DevFix067EmptyHostTests(WebAppFixture fixture)
{
    private WebAppProcess App => fixture.App;

    private static void AssertInvalidHostPage(DevFix067Support.RawResponse response, string label)
    {
        Assert.True(response.Status == 400, $"{label}: {response.Head}");
        Assert.Equal("text/html; charset=utf-8", response.Header("Content-Type"));
        Assert.Equal("no-store", response.Header("Cache-Control"));
        Assert.Equal(SecurityHeaders.ContentSecurityPolicy, response.Header("Content-Security-Policy"));
        Assert.Equal(SecurityHeaders.PermissionsPolicy, response.Header("Permissions-Policy"));
        Assert.Equal("nosniff", response.Header("X-Content-Type-Options"));
        Assert.Equal("DENY", response.Header("X-Frame-Options"));
        Assert.Equal("same-origin", response.Header("Referrer-Policy"));
        Assert.Null(response.Header("Server"));
        Assert.Null(response.Header("Set-Cookie"));
        Assert.Equal(InvalidHostPage.Html, response.Text);
    }

    [Theory]
    [InlineData("/Account/Login", "")]
    [InlineData("/Account/Login", "  ")]
    [InlineData("/healthz", "")]
    [InlineData("/healthz", " \t ")]
    [InlineData("/Studies", "")]
    [InlineData("/Studies", "  ")]
    public async Task EmptyOrWhitespaceHost_Returns400_VietnamesePage(string path, string host)
    {
        var response = await DevFix067Support.SendRawAsync(App.BaseAddress, $"GET {path} HTTP/1.1\r\nHost:{host}\r\nConnection: close\r\n\r\n");
        AssertInvalidHostPage(response, $"Host '{host}' {path}");
    }

    /// <summary>HTTP/1.0 không có Host: trước đây Host Filtering cho qua (<c>AllowEmptyHosts</c>); nay cũng 400 trang tiếng Việt.</summary>
    [Fact]
    public async Task Http10_WithoutHost_Returns400_VietnamesePage()
    {
        var response = await DevFix067Support.SendRawAsync(App.BaseAddress, "GET /healthz HTTP/1.0\r\n\r\n");
        AssertInvalidHostPage(response, "HTTP/1.0 không Host");
    }

    /// <summary>Không đổi hành vi với Host đúng (đối chứng trên cùng đường gửi thô).</summary>
    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    public async Task ValidHost_Unchanged(string host)
    {
        var login = await DevFix067Support.SendRawAsync(App.BaseAddress, $"GET /Account/Login HTTP/1.1\r\nHost: {host}\r\nConnection: close\r\n\r\n");
        Assert.Equal(200, login.Status);
        Assert.DoesNotContain("Địa chỉ truy cập không hợp lệ", login.Text);
        var health = await DevFix067Support.SendRawAsync(App.BaseAddress, $"GET /healthz HTTP/1.1\r\nHost: {host}:{App.BaseAddress.Port}\r\nConnection: close\r\n\r\n");
        Assert.Equal(200, health.Status);
        var studies = await DevFix067Support.SendRawAsync(App.BaseAddress, $"GET /Studies HTTP/1.1\r\nHost: {host}\r\nConnection: close\r\n\r\n");
        Assert.Equal(302, studies.Status);
    }
}
