using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Web.Pages.GRR;

namespace MSA.Analyzer.Tests.Task030;

/// <summary>TASK-030: SPEC-GRR-LIMITS v1.0 §2, §3, §6 — quy tắc giới hạn ở lớp Core (không cần CSDL).</summary>
public sealed class GrrConfigurationLimitsTests
{
    private const string P = GrrConfigurationLimits.PartsCode, A = GrrConfigurationLimits.AppraisersCode,
        T = GrrConfigurationLimits.TrialsCode, N = GrrConfigurationLimits.TotalCode;

    public static TheoryData<string, int, int, int, string[]> BoundaryCases => new()
    {
        { "B01", 2, 2, 2, [] },
        { "B02", 1, 3, 3, [P] },
        { "B03", 10, 1, 3, [A] },
        { "B04", 10, 3, 1, [T] },
        { "B05", 10, 3, 3, [] },
        { "B06", 500, 10, 2, [] },
        { "B07", 50, 100, 2, [] },
        { "B08", 25, 20, 20, [] },
        { "B09", 100, 10, 10, [] },
        { "B10", 101, 11, 9, [] },
        { "B11", 109, 23, 4, [N] },
        { "B12", 115, 29, 3, [N] },
        { "B13", 500, 10, 3, [N] },
        { "B14", 500, 100, 20, [N] },
        { "B15", 501, 2, 2, [P] },
        { "B16", 2, 101, 2, [A] },
        { "B17", 2, 2, 21, [T] },
        { "B18-0", 0, 3, 3, [P] },
        { "B18-am", -5, 3, 3, [P] },
        { "B18-int.Max", int.MaxValue, 3, 3, [P, N] },
        { "B19", 100, 100, 1, [T] },
        // LIM-012: một chiều sai vẫn báo lỗi tích nếu tích tính được và vượt 10.000.
        { "LIM-012", 1, 101, 100, [P, A, T, N] },
        { "LIM-012-am", -1, -200, 200, [P, A, T] }, // chiều < 1: tích không tính được, không báo E-LIM-TOTAL
        // Đúng biên tích và từng chiều.
        { "biên-trên-mỗi-chiều", 500, 2, 10, [] },
        { "biên-dưới-mỗi-chiều+1", 3, 3, 3, [] },
    };

    [Theory]
    [MemberData(nameof(BoundaryCases))]
    public void Validate_ReturnsSpecErrorCodes(string caseId, int parts, int appraisers, int trials, string[] codes)
    {
        var errors = GrrConfigurationLimits.Validate(parts, appraisers, trials);
        Assert.True(codes.SequenceEqual(errors.Select(x => x.Code)), $"{caseId}: {string.Join(",", errors.Select(x => x.Code))}");
        Assert.Equal(codes.Length == 0, GrrConfigurationLimits.IsWithinLimits(parts, appraisers, trials));
        Assert.Equal(codes.Length > 0, GrrConfigurationLimits.IsOutsideLimits(StudyType.Grr, parts, appraisers, trials));
        Assert.False(GrrConfigurationLimits.IsOutsideLimits(StudyType.Arr, parts, appraisers, trials));
    }

    [Fact]
    public void Validate_AttachesErrorsToFields_AndTotalToForm()
    {
        var errors = GrrConfigurationLimits.Validate(1, 101, 100);
        Assert.Equal(new string?[] { nameof(StudySaveRequest.NumberOfParts), nameof(StudySaveRequest.NumberOfAppraisers), nameof(StudySaveRequest.NumberOfTrials), null },
            errors.Select(x => x.Field).ToArray());
    }

    [Fact]
    public void Messages_MatchSpecSection31_WithVietnameseNumberFormat()
    {
        Assert.Equal("Số lượng chi tiết của nghiên cứu GR&R phải từ 2 đến 500.", GrrConfigurationLimits.PartsMessage);
        Assert.Equal("Số người đánh giá của nghiên cứu GR&R phải từ 2 đến 100.", GrrConfigurationLimits.AppraisersMessage);
        Assert.Equal("Số lần thử của nghiên cứu GR&R phải từ 2 đến 20.", GrrConfigurationLimits.TrialsMessage);
        Assert.Equal("Tổng số dòng đo = 109 × 23 × 4 = 10.028 vượt giới hạn 10.000 dòng của nghiên cứu GR&R. Hãy giảm số chi tiết, số người đánh giá hoặc số lần thử.",
            GrrConfigurationLimits.TotalMessage(109, 23, 4));
        Assert.Equal("Không thể nhân bản: cấu hình 500 × 20 × 10 = 100.000 dòng nằm ngoài giới hạn nghiên cứu GR&R (mỗi chiều từ 2, tổng tối đa 10.000 dòng). Hãy tạo nghiên cứu mới với cấu hình trong giới hạn.",
            GrrConfigurationLimits.DuplicateMessage(500, 20, 10));
        Assert.Equal("Cấu hình nghiên cứu này (500 × 20 × 10 = 100.000 dòng) nằm ngoài giới hạn hiện hành của GR&R (mỗi chiều từ 2 đến 500/100/20, tổng tối đa 10.000 dòng). Dữ liệu và kết quả cũ vẫn được giữ nguyên. Hãy chỉnh sửa cấu hình để nhập, lưu và phân tích.",
            GrrConfigurationLimits.LegacyMessage(500, 20, 10));
        Assert.Equal("Thiết kế nhỏ hơn mức khuyến nghị (10 chi tiết × 3 người × 2–3 lần). Ước lượng biến thiên có thể kém tin cậy.",
            GrrConfigurationLimits.BelowRecommendedMessage);
        Assert.Equal(GrrConfigurationLimits.TotalMessage(109, 23, 4), GrrConfigurationLimits.Validate(109, 23, 4).Single().Message);
    }

    [Fact]
    public void Total_IsComputedWithoutIntOverflow()
    {
        // Tích int của 65.536 × 65.536 × 2 tràn thành 0 (≤ 10.000): nếu tính bằng int sẽ không báo E-LIM-TOTAL (AC-12 d).
        var errors = GrrConfigurationLimits.Validate(65_536, 65_536, 2);
        var total = Assert.Single(errors, x => x.Code == N);
        Assert.Contains("= 8.589.934.592 vượt giới hạn", total.Message);
        Assert.Equal((Int128)8_589_934_592, GrrConfigurationLimits.TotalRows(65_536, 65_536, 2));
        // Ba chiều int.MaxValue: vượt cả long, vẫn không ném ngoại lệ.
        Assert.Contains("9.903.520.300.447.984.150.353.281.023", GrrConfigurationLimits.LegacyMessage(int.MaxValue, int.MaxValue, int.MaxValue));
        Assert.False(GrrConfigurationLimits.IsWithinLimits(int.MaxValue, int.MaxValue, int.MaxValue));
    }

    [Theory]
    [InlineData(500, 100, 20)] // B20
    [InlineData(30, 1, 1)]     // B21
    public void ValidateRequest_DoesNotApplyToArr(int parts, int appraisers, int trials) =>
        Assert.Empty(GrrConfigurationLimits.ValidateRequest(LegacyStudies.ArrRequest("ARR", parts, appraisers, trials)));

    [Fact]
    public void ValidateRequest_UsesRequestedType_AndExemptsOnlyUnchangedLegacyConfiguration()
    {
        // LIM-011/B22: AR&R đã lưu đổi sang GR&R thì áp giới hạn GR&R (theo loại trong yêu cầu, không theo loại đã lưu).
        var toGrr = LegacyStudies.GrrRequest("X", 500, 100, 20);
        Assert.Equal([N], GrrConfigurationLimits.ValidateRequest(toGrr, new(StudyType.Arr, 500, 100, 20)).Select(x => x.Code));
        // LIM-025: Study GR&R cũ giữ nguyên loại/a/b/r → được sửa trường khác.
        Assert.Empty(GrrConfigurationLimits.ValidateRequest(LegacyStudies.GrrRequest("X", 109, 23, 4), new(StudyType.Grr, 109, 23, 4)));
        Assert.Empty(GrrConfigurationLimits.ValidateRequest(LegacyStudies.GrrRequest("X", 10, 3, 1), new(StudyType.Grr, 10, 3, 1)));
        // Đổi một chiều bất kỳ → phải thỏa giới hạn.
        Assert.Equal([N], GrrConfigurationLimits.ValidateRequest(LegacyStudies.GrrRequest("X", 109, 23, 5), new(StudyType.Grr, 109, 23, 4)).Select(x => x.Code));
        Assert.Equal([T], GrrConfigurationLimits.ValidateRequest(LegacyStudies.GrrRequest("X", 11, 3, 1), new(StudyType.Grr, 10, 3, 1)).Select(x => x.Code));
        Assert.Empty(GrrConfigurationLimits.ValidateRequest(LegacyStudies.GrrRequest("X", 100, 10, 10), new(StudyType.Grr, 109, 23, 4)));
        // Tạo mới (không có cấu hình đã lưu) luôn kiểm.
        Assert.Equal([T], GrrConfigurationLimits.ValidateRequest(LegacyStudies.GrrRequest("X", 10, 3, 1)).Select(x => x.Code));
    }

    [Theory]
    [InlineData(9, 3, 2, true)]
    [InlineData(10, 2, 2, true)]
    [InlineData(2, 2, 2, true)]
    [InlineData(10, 3, 2, false)]
    [InlineData(10, 3, 3, false)]
    public void BelowRecommended_IsWarningForGrrOnly(int parts, int appraisers, int trials, bool expected)
    {
        Assert.Equal(expected, GrrConfigurationLimits.IsBelowRecommended(StudyType.Grr, parts, appraisers, trials));
        Assert.False(GrrConfigurationLimits.IsBelowRecommended(StudyType.Arr, parts, appraisers, trials));
        // Cảnh báo không chặn (Q4): cấu hình trong giới hạn vẫn hợp lệ.
        Assert.Empty(GrrConfigurationLimits.Validate(parts, appraisers, trials));
    }

    [Fact]
    public void OneConstant_IsSharedByFileImport_FormFields_AndConfiguration()
    {
        // AC-07: một hằng số 10.000 cho cấu hình, nhập tệp, giới hạn trường form.
        Assert.Equal(10_000, GrrConfigurationLimits.MaxTotalRows);
        Assert.Equal(GrrConfigurationLimits.MaxTotalRows, GrrFileService.MaxRows);
        Assert.Equal(GrrConfigurationLimits.MaxTotalRows + 32, WorksheetModel.MaxFormFields);
    }
}
