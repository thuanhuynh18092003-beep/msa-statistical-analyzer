using System.Net;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Tests.Http;

namespace MSA.Analyzer.Tests.Task026;

/// <summary>TASK-026: gọi xuất báo cáo bằng POST (handler <c>Export</c>, có antiforgery) như nút Xuất PDF/Excel trên trang xem trước.</summary>
internal static class Task026Http
{
    public const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>Lấy antiforgery token từ một trang có biểu mẫu POST (cùng cookie của <paramref name="client"/>).</summary>
    public static async Task<string> AntiforgeryAsync(HttpClient client)
    {
        using var page = await client.GetAsync("/Studies/Create");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        return WebAppProcess.Antiforgery(await page.Content.ReadAsStringAsync());
    }

    public static async Task<HttpResponseMessage> ExportAsync(HttpClient client, string kind, Guid studyId, Guid runId, string format,
        string? token = null, bool withToken = true)
    {
        var fields = new List<KeyValuePair<string, string>> { new("format", format), new("pageNumber", "1") };
        if (withToken) fields.Add(new("__RequestVerificationToken", token ?? await AntiforgeryAsync(client)));
        return await client.PostAsync($"/Reports/{kind}/{studyId}/{runId}?handler=Export", new FormUrlEncodedContent(fields));
    }

    public static async Task<(int Records, int Contents)> CountAsync(WebAppProcess app)
    {
        await using var db = app.CreateDbContext();
        return (await db.ReportRecords.CountAsync(), await db.ReportRecordContents.CountAsync());
    }
}
