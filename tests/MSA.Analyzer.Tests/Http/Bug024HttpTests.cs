using System.Net;
using System.Text.RegularExpressions;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Task030;

namespace MSA.Analyzer.Tests.Http;

/// <summary>
/// BUG-024 (DEV-FIX-030A): form Tạo/Sửa Study GR&amp;R không được mang thông điệp <c>[Range]</c> chung "phải từ 1 đến …"
/// trong <c>data-val-range</c> của jQuery unobtrusive. GR&amp;R: khoảng và thông điệp SPEC-GRR-LIMITS §3.1 (E-LIM-*);
/// AR&amp;R giữ nguyên khoảng chung 1–500/1–100/1–20. Kiểm trên ứng dụng chạy thật (Kestrel, Production, SQLite cô lập).
/// </summary>
[Collection(Task030WebAppCollection.Name)]
public sealed class Bug024HttpTests(WebAppFixture fixture)
{
    private WebAppProcess App => fixture.App;

    private sealed record DimRange(string Field, int Min, int Max, string Message);

    private static readonly DimRange[] Grr =
    [
        new(nameof(StudySaveRequest.NumberOfParts), GrrConfigurationLimits.MinParts, GrrConfigurationLimits.MaxParts, GrrConfigurationLimits.PartsMessage),
        new(nameof(StudySaveRequest.NumberOfAppraisers), GrrConfigurationLimits.MinAppraisers, GrrConfigurationLimits.MaxAppraisers, GrrConfigurationLimits.AppraisersMessage),
        new(nameof(StudySaveRequest.NumberOfTrials), GrrConfigurationLimits.MinTrials, GrrConfigurationLimits.MaxTrials, GrrConfigurationLimits.TrialsMessage)
    ];

    private static readonly DimRange[] Common =
    [
        new(nameof(StudySaveRequest.NumberOfParts), 1, 500, "Số lượng chi tiết phải từ 1 đến 500."),
        new(nameof(StudySaveRequest.NumberOfAppraisers), 1, 100, "Số người đánh giá phải từ 1 đến 100."),
        new(nameof(StudySaveRequest.NumberOfTrials), 1, 20, "Số lần thử phải từ 1 đến 20.")
    ];

    /// <summary>Thuộc tính (đã giải mã HTML) của thẻ input có <c>name</c> cho trước; mỗi tên thuộc tính chỉ được xuất hiện một lần.</summary>
    private static Dictionary<string, string> InputAttributes(string html, string name)
    {
        var tags = Regex.Matches(html, "<input\\b[^>]*\\bname=\"" + Regex.Escape(name) + "\"[^>]*>");
        Assert.Single(tags);
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match attribute in Regex.Matches(tags[0].Value, "\\s([A-Za-z][\\w-]*)=\"([^\"]*)\""))
            Assert.True(attributes.TryAdd(attribute.Groups[1].Value, WebUtility.HtmlDecode(attribute.Groups[2].Value)),
                $"Thuộc tính {attribute.Groups[1].Value} lặp lại trên {name}.");
        return attributes;
    }

    /// <summary>
    /// Ba trường kích thước mang <c>data-val-range*</c> đúng <paramref name="expected"/> và cả hai bộ giá trị để script đổi theo loại.
    /// Không còn chuỗi "phải từ 1 đến" trong data-val-range khi <paramref name="expected"/> là GR&amp;R.
    /// </summary>
    private static async Task AssertRangesAsync(HttpClient client, string html, DimRange[] expected)
    {
        for (var i = 0; i < expected.Length; i++)
        {
            var range = expected[i];
            var input = InputAttributes(html, "Input." + range.Field);
            Assert.Equal("true", input["data-val"]);
            Assert.Equal(range.Min.ToString(), input["data-val-range-min"]);
            Assert.Equal(range.Max.ToString(), input["data-val-range-max"]);
            Assert.Equal(range.Message, input["data-val-range"]);
            if (ReferenceEquals(expected, Grr)) Assert.DoesNotContain("phải từ 1 đến", input["data-val-range"]);
            Assert.Equal((Grr[i].Min.ToString(), Grr[i].Max.ToString(), Grr[i].Message),
                (input["data-range-grr-min"], input["data-range-grr-max"], input["data-range-grr-msg"]));
            Assert.Equal((Common[i].Min.ToString(), Common[i].Max.ToString(), Common[i].Message),
                (input["data-range-common-min"], input["data-range-common-max"], input["data-range-common-msg"]));
            // Thuộc tính khác do tag helper sinh vẫn giữ (bắt buộc, kiểu số).
            Assert.True(input.ContainsKey("data-val-required"));
        }
        // TASK-036 (ADR-005): script của form không còn nội tuyến; đọc đúng tệp mà trang nạp (/js/pages/study-form.js).
        var script = await MSA.Analyzer.Tests.Task036.InlineCodeScanner.PageScriptAsync(client, html, "study-form");
        Assert.Contains("const syncRanges=", script);
        Assert.Contains("rules('add'", script);
    }

    private static Dictionary<string, string> StudyForm(string antiforgery, string type, string parts, string appraisers, string trials)
    {
        var grr = type == "Grr";
        return new()
        {
            ["__RequestVerificationToken"] = antiforgery,
            ["Input.ModelCode"] = "BUG-024", ["Input.ProcessCode"] = "B024", ["Input.ProcessName"] = "Thông điệp trình duyệt",
            ["Input.Type"] = type, ["Input.Description"] = "",
            ["Input.NumberOfParts"] = parts, ["Input.NumberOfAppraisers"] = appraisers, ["Input.NumberOfTrials"] = trials,
            ["Input.MeasurementUnit"] = grr ? "mm" : "",
            ["Input.AnalysisMethod"] = grr ? AnalysisMethodCatalog.BalancedCrossedAnova : AnalysisMethodCatalog.AttributeAgreement,
            ["Input.LowerSpecificationLimit"] = "", ["Input.UpperSpecificationLimit"] = ""
        };
    }

    [Theory]
    [InlineData("/Studies/Create")]
    [InlineData("/Studies/Create?type=Grr")]
    public async Task CreateForm_Grr_RendersGrrRangeAndMessages(string url)
    {
        using var client = App.CreateClient();
        await AssertRangesAsync(client, await client.GetStringAsync(url), Grr);
    }

    [Fact]
    public async Task CreateForm_Arr_KeepsCommonRangeAndMessages()
    {
        using var client = App.CreateClient();
        await AssertRangesAsync(client, await client.GetStringAsync("/Studies/Create?type=Arr"), Common);
    }

    [Theory]
    [InlineData("0", "3", "3")]
    [InlineData("501", "3", "3")]
    [InlineData("10", "0", "3")]
    [InlineData("10", "101", "3")]
    [InlineData("10", "3", "0")]
    [InlineData("10", "3", "21")]
    public async Task CreateGrr_RejectedPost_RerendersGrrRange_AndNoCommonMessageAnywhereVisible(string parts, string appraisers, string trials)
    {
        using var client = App.CreateClient();
        var antiforgery = WebAppProcess.Antiforgery(await client.GetStringAsync("/Studies/Create"));
        using var response = await client.PostAsync("/Studies/Create", new FormUrlEncodedContent(StudyForm(antiforgery, "Grr", parts, appraisers, trials)));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        await AssertRangesAsync(client, raw, Grr);
        var html = WebUtility.HtmlDecode(raw);
        // Thông điệp chung chỉ còn trong data-range-common-msg (để đổi sang AR&R), không trong nội dung hiển thị hay data-val-range.
        foreach (var range in Common)
        {
            Assert.DoesNotContain(">" + range.Message, html);
            Assert.DoesNotContain("data-val-range=\"" + range.Message, html);
        }
    }

    [Fact]
    public async Task CreateArr_RejectedPost_KeepsCommonMessage()
    {
        using var client = App.CreateClient();
        var antiforgery = WebAppProcess.Antiforgery(await client.GetStringAsync("/Studies/Create"));
        using var response = await client.PostAsync("/Studies/Create", new FormUrlEncodedContent(StudyForm(antiforgery, "Arr", "0", "3", "3")));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        await AssertRangesAsync(client, raw, Common);
        Assert.Contains(">" + Common[0].Message + "<", WebUtility.HtmlDecode(raw));
    }

    [Fact]
    public async Task EditForm_Grr_RendersGrrRange_AndArr_KeepsCommonRange()
    {
        Guid grr, arr, legacy;
        await using (var db = App.CreateDbContext())
        {
            grr = await new StudyService(db).CreateAsync(LegacyStudies.GrrRequest("B024-EDIT-GRR", 10, 3, 3));
            arr = await new StudyService(db).CreateAsync(LegacyStudies.ArrRequest("B024-EDIT-ARR", 30, 3, 3));
            legacy = await LegacyStudies.CreateAsync(db, 1, 3, 3, code: "B024-EDIT-LEGACY");
        }
        using var client = App.CreateClient();
        await AssertRangesAsync(client, await client.GetStringAsync($"/Studies/{grr}/Edit"), Grr);
        await AssertRangesAsync(client, await client.GetStringAsync($"/Studies/{arr}/Edit"), Common);
        // Study GR&R cũ (a = 1): máy chủ render khoảng GR&R; script đổi sang khoảng chung khi giữ nguyên cấu hình đã lưu (LIM-025).
        var legacyHtml = await client.GetStringAsync($"/Studies/{legacy}/Edit");
        await AssertRangesAsync(client, legacyHtml, Grr);
        Assert.Contains("data-stored-type=\"Grr\" data-stored-parts=\"1\" data-stored-appraisers=\"3\" data-stored-trials=\"3\"", legacyHtml);
        Assert.Contains("syncRanges(type.value==='Grr' && !keeps)", await MSA.Analyzer.Tests.Task036.InlineCodeScanner.PageScriptAsync(client, legacyHtml, "study-form"));
    }

    [Fact]
    public void CommonRangeConstants_MatchRangeAttributes()
    {
        // Hằng số khoảng chung dùng cho form phải trùng [Range] của StudySaveRequest (máy chủ).
        foreach (var range in Common)
        {
            var attribute = (System.ComponentModel.DataAnnotations.RangeAttribute)Attribute.GetCustomAttribute(
                typeof(StudySaveRequest).GetProperty(range.Field)!, typeof(System.ComponentModel.DataAnnotations.RangeAttribute))!;
            Assert.Equal((range.Min, range.Max, range.Message), ((int)attribute.Minimum, (int)attribute.Maximum, attribute.ErrorMessage));
        }
    }
}
