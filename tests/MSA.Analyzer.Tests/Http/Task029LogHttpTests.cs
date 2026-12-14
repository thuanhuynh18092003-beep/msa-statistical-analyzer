using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace MSA.Analyzer.Tests.Http;

/// <summary>
/// TASK-029: BUG-018 (trang 400 và log khi một trường biểu mẫu quá dài) và BUG-019 (log tiếng Việt khi stdout được chuyển hướng).
/// Tiến trình riêng để đếm/kiểm log không lẫn với test khác (log từ chối có giới hạn tần suất 30 dòng/phút).
/// </summary>
public sealed class Task029LogHttpTests(WebAppFixture fixture) : IClassFixture<WebAppFixture>
{
    private WebAppProcess App => fixture.App;

    private async Task<string> WaitForLogAsync(params string[] fragments)
    {
        for (var i = 0; i < 50 && !fragments.All(App.Log.Contains); i++) await Task.Delay(100);
        return App.Log;
    }

    /// <summary>
    /// BUG-018: một giá trị dài 4.200.000 ký tự (vượt 4 MiB, nằm trọn trong bộ đệm đọc), 5.000.000 ký tự (dài hơn bộ đệm đọc:
    /// FormReader báo "key length limit 2048 or value length limit 4194304") và một tên trường dài 3.000 ký tự.
    /// Trang 400 phải nói về độ dài trường, không nói "nhiều hơn 10.000 ô dữ liệu"; log ghi đúng loại và giá trị giới hạn.
    /// </summary>
    [Theory]
    [InlineData("value", 4_200_000, "LimitKind=FormValueLength Limit=4194304")]
    [InlineData("value", 5_000_000, "LimitKind=FormValueLength Limit=4194304")]
    [InlineData("key", 3_000, "LimitKind=FormKeyLength Limit=2048")]
    public async Task GrrSave_WithOneOverlongField_Shows400AboutFieldLength_AndLogsCorrectLimit(string what, int length, string expectedLog)
    {
        var id = await DevFix027bHttpTests.CreateGrrStudyAsync(App);
        using var client = App.CreateClient();
        var html = await client.GetStringAsync($"/GRR/{id}/Worksheet");
        var af = WebAppProcess.Antiforgery(html);
        var token = WebAppProcess.StudyToken(html);
        var body = new StringBuilder($"__RequestVerificationToken={Uri.EscapeDataString(af)}&WorksheetMarker=complete&Token={token}");
        for (var i = 0; i < 8; i++) body.Append($"&Measurements%5B{i}%5D=1.5");
        body.Append(what == "value" ? "&Note=" + new string('n', length) : "&" + new string('k', length) + "=1");
        using var response = await client.PostAsync($"/GRR/{id}/Worksheet?handler=Save",
            new StringContent(body.ToString(), Encoding.ASCII, "application/x-www-form-urlencoded"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("<title>Biểu mẫu có trường dữ liệu quá dài - MSA Phân tích thống kê</title>", page);
        Assert.Contains("Một trường của biểu mẫu có tên hoặc giá trị dài vượt giới hạn cho phép của máy chủ (tên tối đa 2.048 ký tự, giá trị tối đa 4 MiB).", page);
        Assert.Contains("Dữ liệu chưa được lưu", page);
        Assert.DoesNotContain("ô dữ liệu", page);
        Assert.DoesNotContain("vượt giới hạn số ô", page);
        Assert.Contains("lang=\"vi\"", page);

        var log = await WaitForLogAsync($"Path=/GRR/{id}/Worksheet");
        var line = Regex.Match(log, $@"[^\n]*Path=/GRR/{id}/Worksheet[^\n]*").Value;
        Assert.Contains($"{expectedLog} Method=POST Path=/GRR/{id}/Worksheet Handler=Save", line);
        Assert.Contains($"StudyId={id} StatusCode=400", line);
        Assert.DoesNotContain("nnnnnnnn", log);
        Assert.DoesNotContain("kkkkkkkk", log);
        await using var db = App.CreateDbContext();
        Assert.Equal(0, await db.GrrObservations.CountAsync(x => x.StudyId == id));
    }

    /// <summary>Hồi quy BUG-018: vượt số trường vẫn hiện thông báo số ô dữ liệu và log FormValueCount.</summary>
    [Fact]
    public async Task GrrValidate_OverFieldCount_StillShowsCellCountMessage()
    {
        var id = await DevFix027bHttpTests.CreateGrrStudyAsync(App);
        using var client = App.CreateClient();
        var html = await client.GetStringAsync($"/GRR/{id}/Worksheet");
        var fields = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", WebAppProcess.Antiforgery(html)), new("Token", WebAppProcess.StudyToken(html))
        };
        for (var i = 0; i < 10_040; i++) fields.Add(new($"X{i}", "1"));
        using var response = await client.PostAsync($"/GRR/{id}/Worksheet?handler=Validate", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("Biểu mẫu vượt giới hạn số ô dữ liệu", page);
        Assert.Contains("nhiều hơn 10.000 ô dữ liệu", page);
        var log = await WaitForLogAsync($"Path=/GRR/{id}/Worksheet");
        Assert.Contains($"LimitKind=FormValueCount Limit=10032 Method=POST Path=/GRR/{id}/Worksheet Handler=Validate", log);
    }

    /// <summary>
    /// BUG-019 bước 1 (ADR-004 §4.5): tiến trình Production chạy với stdout/stderr chuyển hướng (pipe, đọc bằng UTF-8, như khi chuyển
    /// hướng ra tệp). Kích hoạt log tiếng Việt có sẵn (nhân bản Study không tồn tại) rồi so đúng chuỗi có dấu; không có ký tự thay thế.
    /// BUG-021: tiến trình riêng, console ẩn riêng được ép về code page 437 (OEM, không phải UTF-8) ngay trước khi ứng dụng khởi động.
    /// Nhờ vậy test FAIL xác định khi bỏ dòng <c>Console.OutputEncoding = UTF8</c> trong Program.cs, bất kể code page của console
    /// chạy test, code page OEM của máy (kể cả 65001) hay lần chạy trước trong cùng phiên.
    /// BUG-025: điều kiện tiên quyết đo code page <b>đầu ra</b> (GetConsoleOutputCP, thứ ứng dụng dùng để ghi log) bằng đầu dò chạy trong
    /// đúng console của ứng dụng. Lệnh <c>chcp</c> chỉ hiện code page đầu vào nên không dùng để xác nhận được.
    /// </summary>
    [Fact]
    public async Task VietnameseLog_WithRedirectedStdout_IsWrittenAsUtf8()
    {
        await using var app = await WebAppProcess.StartAsync(consoleCodePage: 437);
        // Điều kiện tiên quyết (BUG-025): code page ĐẦU RA của console mà ứng dụng sắp dùng phải là 437, không phải UTF-8.
        // Không đạt thì FAIL rõ ràng (không SKIP): khi đó test không phân biệt được bản đúng với bản bỏ Console.OutputEncoding.
        Assert.True(app.ConsoleOutputCodePage is not null,
            "Điều kiện tiên quyết: không đọc được code page đầu ra của console (thiếu dòng đầu dò MSA-CONSOLE-PROBE). Log:\n" + app.Log);
        Assert.True(app.ConsoleOutputCodePage == 437,
            $"Điều kiện tiên quyết: code page đầu ra của console phải là 437, thực tế {app.ConsoleOutputCodePage} " +
            $"(đầu vào {app.ConsoleInputCodePage}; dòng đầu dò: {app.ConsoleProbeLine}).");

        await DevFix027bHttpTests.CreateArrStudyAsync(app); // để trang /Studies có biểu mẫu kèm antiforgery
        using var client = app.CreateClient();
        var html = await client.GetStringAsync("/Studies");
        var missing = Guid.Parse("00000000-0000-0000-0000-0000000019b2");
        using var response = await client.PostAsync("/Studies?handler=Duplicate", new FormUrlEncodedContent(
            [new("__RequestVerificationToken", WebAppProcess.Antiforgery(html)), new("id", missing.ToString())]));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        // Chờ theo phần ASCII của dòng log (GUID), để bản lỗi mã cũng kết thúc chờ rồi FAIL ở phép so chuỗi có dấu.
        for (var i = 0; i < 50 && !(app.Log.Contains(missing.ToString()) && app.Log.Contains("StudyOperationException")); i++)
            await Task.Delay(100);
        var log = app.Log;
        Assert.Contains($"Không thể nhân bản nghiên cứu {missing}", log);
        Assert.Contains("MSA.Analyzer.Core.Studies.StudyOperationException: Không tìm thấy nghiên cứu.", log);
        Assert.DoesNotContain("�", log);
        Assert.DoesNotContain("Kh?ng", log);
    }
}
