using System.Globalization;
using MSA.Analyzer.Web.Reporting;

namespace MSA.Analyzer.Tests.Reporting;

public sealed class AnalysisReportTests
{
    private static readonly string[] GrrTables =
        ["Thông tin lần phân tích", "Tóm tắt GR&R", "Cấu hình tại lần chạy", "Cảnh báo", "ANOVA đầy đủ", "ANOVA cuối", "Thành phần phương sai"];
    private static readonly string[] ArrTables =
        ["Thông tin lần phân tích", "Thiết kế tại lần chạy", "Đồng thuận", "Kappa", "FAR và FRR", "Ma trận nhầm lẫn"];

    [Fact]
    public async Task Grr_BuildsTablesFromSnapshot()
    {
        var (studyId, view) = await ReportFixtures.GrrBenchmarkAsync(true);
        var report = AnalysisReport.Grr(studyId, view);
        var stats = view.Snapshot.Statistics;

        Assert.Equal("GR&R", report.Type);
        Assert.Equal("Báo cáo GR&R", report.Title);
        Assert.Equal($"MSA-GRR-{view.Id:N}", report.FileName);
        Assert.Equal(studyId, report.StudyId);
        Assert.Equal(view.Id, report.ResultId);
        Assert.False(report.IsHistorical);
        var hasWarnings = stats.Warnings.Count + view.Snapshot.Classification.ValidationIssues.Count > 0;
        Assert.Equal(GrrTables.Where(t => hasWarnings || t != "Cảnh báo"), report.Tables.Select(t => t.Title));

        var trace = Rows(report, "Thông tin lần phân tích");
        Assert.Equal(studyId.ToString(), Value(trace, "Nghiên cứu"));
        Assert.Equal(view.Id.ToString(), Value(trace, "Lần phân tích"));
        Assert.Equal(view.DatasetVersion, Value(trace, "Phiên bản dữ liệu"));
        // BUG-012 (DEV-FIX-027A): định dạng vi-VN dd/MM/yyyy HH:mm:ss, giữ UTC.
        Assert.Equal(view.ExecutedAtUtc.ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture), Value(trace, "Thời điểm chạy (UTC)"));
        Assert.Equal("Kết quả hiện hành", Value(trace, "Trạng thái"));

        var summary = Rows(report, "Tóm tắt GR&R");
        var totalGrr = stats.Components.Single(x => x.Name == "Total GR&R");
        Assert.Equal(totalGrr.StudyVariationRatio, Assert.IsType<ReportRatio>(Value(summary, "%GR&R")).Value);
        Assert.Equal(view.Snapshot.Classification.NdcInteger, Value(summary, "ndc"));
        Assert.Equal(stats.NdcRaw, Value(summary, "ndc thô"));
        Assert.Equal("CLS-NDC-LT5", Value(summary, "Quy tắc"));
        Assert.Equal("WITHOUT_INTERACTION", Value(summary, "Mô hình"));

        var config = Rows(report, "Cấu hình tại lần chạy");
        Assert.Equal(2, Value(config, "Số mẫu"));
        Assert.Equal(2, Value(config, "Số người đo"));
        Assert.Equal(2, Value(config, "Số lần thử"));
        Assert.Equal(8, Value(config, "Số đo"));
        Assert.Equal(0m, Value(config, "LSL"));
        Assert.Equal(16m, Value(config, "USL"));

        var full = Rows(report, "ANOVA đầy đủ");
        var final = Rows(report, "ANOVA cuối");
        Assert.Equal(stats.Full.Count, full.Count);
        Assert.Equal(stats.Final.Count, final.Count);
        Assert.Equal(stats.Final[2].Ms, final[2][3]);
        Assert.Equal(1.7, (double)final[2][3]!, 12);
        Assert.Equal(stats.Final.Select(x => x.Source), final.Select(x => x[0]));

        var components = Rows(report, "Thành phần phương sai");
        Assert.Equal(stats.Components.Count, components.Count);
        Assert.All(components, row => Assert.Equal(9, row.Length));
        Assert.Equal(3.275, (double)components[4][2]!, 12);
        foreach (var (row, component) in components.Zip(stats.Components))
        {
            Assert.Equal(component.Name, row[0]);
            Assert.Equal(component.ContributionRatio, (row[5] as ReportRatio)?.Value);
            Assert.Equal(component.StudyVariationRatio, (row[6] as ReportRatio)?.Value);
            Assert.Equal(component.ToleranceRatio, (row[7] as ReportRatio)?.Value);
        }
        Assert.Contains(components, row => row[7] is ReportRatio);
    }

    [Fact]
    public async Task Grr_WithoutLimits_ShowsNaTolerance_AndHistoricalFlag()
    {
        var (studyId, view) = await ReportFixtures.GrrBenchmarkAsync(false, historical: true);
        var report = AnalysisReport.Grr(studyId, view);
        Assert.True(report.IsHistorical);
        Assert.Equal("Kết quả lịch sử", Value(Rows(report, "Thông tin lần phân tích"), "Trạng thái"));
        var config = Rows(report, "Cấu hình tại lần chạy");
        Assert.Null(Value(config, "LSL"));
        Assert.Null(Value(config, "USL"));
        Assert.All(Rows(report, "Thành phần phương sai"), row => Assert.Null(row[7]));
        Assert.Equal("N/A", AnalysisReport.Format(Rows(report, "Thành phần phương sai")[0][7]));
        var warnings = Rows(report, "Cảnh báo");
        Assert.Equal(view.Snapshot.Statistics.Warnings.Count + view.Snapshot.Classification.ValidationIssues.Count, warnings.Count);
    }

    [Fact]
    public async Task Arr_Small_BuildsAgreementKappaErrorsAndMatrix()
    {
        var (studyId, view) = await ReportFixtures.ArrSmallAsync();
        var report = AnalysisReport.Arr(studyId, view);
        var result = view.Result;

        Assert.Equal("AR&R", report.Type);
        Assert.Equal($"MSA-ARR-{view.Run.Id:N}", report.FileName);
        Assert.Equal(ArrTables, report.Tables.Select(t => t.Title));
        var design = Rows(report, "Thiết kế tại lần chạy");
        Assert.Equal(2, Value(design, "Số mẫu"));
        Assert.Equal(2, Value(design, "Số người đánh giá"));
        Assert.Equal(1, Value(design, "Số lần thử"));
        Assert.Equal(2, Value(design, "Mẫu có chuẩn"));

        var agreement = Rows(report, "Đồng thuận");
        Assert.Equal(2 + 2 * 2, agreement.Count);
        Assert.Equal(new object?[] { "Toàn nhóm", "Giữa người đánh giá", result.Between.Matched, result.Between.Total },
            agreement[0].Take(4));
        Assert.Equal(result.Between.Ratio, (agreement[0][4] as ReportRatio)?.Value);

        var kappa = Rows(report, "Kappa");
        Assert.Equal(new object?[] { "Toàn nhóm", "Fleiss", result.FleissKappa }, kappa[0].Take(3));
        Assert.Equal(new object?[] { "Toàn nhóm", "Cohen", result.Confusion.CohenKappa }, kappa[1].Take(3));
        Assert.Equal(2 + 2, kappa.Count);

        var errors = Rows(report, "FAR và FRR");
        Assert.Equal(2 * (1 + 2), errors.Count);
        Assert.Equal(new object?[] { "Toàn nhóm", "FAR", result.Confusion.FalseAcceptance.Matched, result.Confusion.FalseAcceptance.Total },
            errors[0].Take(4));
        Assert.Equal(new object?[] { "Toàn nhóm", "FRR", result.Confusion.FalseRejection.Matched, result.Confusion.FalseRejection.Total },
            errors[1].Take(4));

        var matrix = Rows(report, "Ma trận nhầm lẫn");
        Assert.Equal(1 + 2, matrix.Count);
        var c = result.Confusion;
        Assert.Equal(new object?[] { "Toàn nhóm", c.TrueAccept, c.FalseReject, c.FalseAccept, c.TrueReject }, matrix[0]);
        Assert.Equal(c.Total, matrix[0].Skip(1).Cast<int>().Sum());
    }

    [Fact]
    public void Arr_Large_HasRowsForEveryAppraiser_InNumericOrder()
    {
        const int appraisers = 100;
        var (studyId, view) = ReportFixtures.ArrLarge(appraisers, 30, 3);
        var report = AnalysisReport.Arr(studyId, view);
        Assert.Equal(appraisers, view.Result.Appraisers.Count);
        Assert.Equal(appraisers, Value(Rows(report, "Thiết kế tại lần chạy"), "Số người đánh giá"));
        Assert.Equal(2 + 2 * appraisers, Rows(report, "Đồng thuận").Count);
        Assert.Equal(2 + appraisers, Rows(report, "Kappa").Count);
        Assert.Equal(2 * (1 + appraisers), Rows(report, "FAR và FRR").Count);
        var matrix = Rows(report, "Ma trận nhầm lẫn");
        Assert.Equal(1 + appraisers, matrix.Count);
        var expectedOrder = Enumerable.Range(1, appraisers).Select(i => i.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(expectedOrder, matrix.Skip(1).Select(row => (string)row[0]!));
        Assert.Equal(expectedOrder, Rows(report, "Kappa").Skip(2).Select(row => (string)row[0]!));
        // Mỗi người: tổng ma trận = số mẫu có chuẩn × số lần thử.
        Assert.All(matrix.Skip(1), row => Assert.Equal(30 * 3, row.Skip(1).Cast<int>().Sum()));
        foreach (var person in view.Result.Appraisers)
        {
            var far = Rows(report, "FAR và FRR").Single(r => (string)r[0]! == person.Appraiser && (string)r[1]! == "FAR");
            Assert.Equal(person.Confusion.FalseAcceptance.Matched, far[2]);
            Assert.Equal(person.Confusion.FalseAcceptance.Ratio, (far[4] as ReportRatio)?.Value);
        }
    }

    [Fact]
    public void Format_UsesVietnameseCulture_AndNaForMissing()
    {
        Assert.Equal("N/A", AnalysisReport.Format(null));
        Assert.Equal(0.5.ToString("P4", CultureInfo.GetCultureInfo("vi-VN")), AnalysisReport.Format(new ReportRatio(0.5)));
        Assert.Contains("50,0000", AnalysisReport.Format(new ReportRatio(0.5)));
        Assert.Equal("1,5", AnalysisReport.Format(1.5));
        Assert.Equal("16", AnalysisReport.Format(16m));
        Assert.Equal("1234,5", AnalysisReport.Format(1234.5));
        Assert.Equal("Toàn nhóm", AnalysisReport.Format("Toàn nhóm"));
    }

    private static IReadOnlyList<object?[]> Rows(AnalysisReport report, string title) => report.Tables.Single(t => t.Title == title).Rows;

    private static object? Value(IReadOnlyList<object?[]> rows, string key) => rows.Single(r => (string)r[0]! == key)[1];
}
