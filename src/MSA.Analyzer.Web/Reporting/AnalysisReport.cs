using System.Globalization;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Web.Reporting;

public sealed record ReportRatio(double Value);
public sealed record ReportTable(string Title, string[] Headers, IReadOnlyList<object?[]> Rows);

public sealed record AnalysisReport(string Type, Guid StudyId, Guid ResultId, bool IsHistorical, IReadOnlyList<ReportTable> Tables)
{
    public string Title => $"Báo cáo {Type}";
    public string FileName => $"MSA-{Type.Replace("&", "")}-{ResultId:N}";

    public static string Format(object? value) => value switch
    {
        null => "N/A",
        ReportRatio ratio => ratio.Value.ToString("P4", CultureInfo.GetCultureInfo("vi-VN")),
        double number => number.ToString("G9", CultureInfo.GetCultureInfo("vi-VN")),
        IFormattable formattable => formattable.ToString(null, CultureInfo.GetCultureInfo("vi-VN")),
        _ => value.ToString() ?? ""
    };

    private static ReportRatio? Percent(double? value) => value is double number ? new(number) : null;
    private static ReportTable Trace(Guid studyId, Guid runId, int version, DateTime executed, string algorithm, bool historical) =>
        new("Thông tin lần phân tích", ["Thông tin", "Giá trị"],
            [["Nghiên cứu", studyId.ToString()], ["Lần phân tích", runId.ToString()], ["Phiên bản dữ liệu", version],
             ["Thời điểm chạy (UTC)", MSA.Analyzer.Web.ViewModels.DisplayFormat.UtcTimestamp(executed)],
             ["Thuật toán", algorithm], ["Trạng thái", historical ? "Kết quả lịch sử" : "Kết quả hiện hành"]]);

    public static AnalysisReport Grr(Guid studyId, GrrAnalysisView view)
    {
        var snapshot = view.Snapshot;
        var stats = snapshot.Statistics;
        var tables = new List<ReportTable>
        {
            Trace(studyId, view.Id, view.DatasetVersion, view.ExecutedAtUtc, view.AlgorithmVersion, view.IsHistorical),
            new("Tóm tắt GR&R", ["Chỉ số", "Giá trị"],
                [["%GR&R", Percent(stats.Components.FirstOrDefault(x => x.Name == "Total GR&R")?.StudyVariationRatio)],
                 ["ndc", snapshot.Classification.NdcInteger], ["ndc thô", stats.NdcRaw],
                 ["Phân loại", snapshot.Classification.StatusLabel], ["Quy tắc", snapshot.Classification.RuleId],
                 ["Mô hình", stats.SelectedModel], ["Lý do chọn mô hình", stats.SelectionReason]]),
            new("Cấu hình tại lần chạy", ["Thông tin", "Giá trị"],
                [["Phương pháp", snapshot.Method], ["Đặc tả", snapshot.SpecificationVersion], ["α", stats.Alpha],
                 ["Số mẫu", snapshot.Parts], ["Số người đo", snapshot.Operators], ["Số lần thử", snapshot.Trials],
                 ["Số đo", snapshot.ObservationCount], ["Đơn vị", snapshot.Unit], ["LSL", snapshot.Lsl], ["USL", snapshot.Usl]])
        };
        var warnings = stats.Warnings.Concat(snapshot.Classification.ValidationIssues).Select(x => new object?[] { x }).ToArray();
        if (warnings.Length > 0) tables.Add(new("Cảnh báo", ["Nội dung"], warnings));
        foreach (var (name, rows) in new[] { ("ANOVA đầy đủ", stats.Full), ("ANOVA cuối", stats.Final) })
            tables.Add(new(name, ["Nguồn", "SS", "df", "MS", "F", "p", "Sai số", "df mẫu số", "Ghi chú"],
                rows.Select(x => new object?[] { x.Source, x.Ss, x.Df, x.Ms, x.F, x.PValue, x.ErrorTerm, x.DenominatorDf, x.FDiagnostic }).ToArray()));
        tables.Add(new("Thành phần phương sai", ["Thành phần", "Thô", "Báo cáo", "SD", "6 × SD", "%Contribution", "%Study Var.", "%Tolerance", "Ghi chú"],
            stats.Components.Select(x => new object?[] { x.Name, x.RawVariance, x.ReportedVariance, x.StandardDeviation, x.StudyVariation,
                Percent(x.ContributionRatio), Percent(x.StudyVariationRatio), Percent(x.ToleranceRatio),
                !x.IsIncluded ? "Loại khỏi mô hình" : x.WasClamped ? "Giới hạn về 0" : null }).ToArray()));
        return new("GR&R", studyId, view.Id, view.IsHistorical, tables);
    }

    public static AnalysisReport Arr(Guid studyId, ArrAnalysisView view)
    {
        var x = view.Result;
        var people = x.Appraisers.OrderBy(a => int.TryParse(a.Appraiser, out var id) ? id : int.MaxValue)
            .ThenBy(a => a.Appraiser, StringComparer.Ordinal).ToArray();
        var agreement = new List<object?[]>();
        var kappa = new List<object?[]>();
        var errors = new List<object?[]>();
        var matrix = new List<object?[]>();
        agreement.Add(["Toàn nhóm", "Giữa người đánh giá", x.Between.Matched, x.Between.Total,
            Percent(x.Between.Ratio), Percent(x.Between.Confidence95?.Lower), Percent(x.Between.Confidence95?.Upper)]);
        agreement.Add(["Toàn nhóm", "So với chuẩn", x.AllVsStandard.Matched, x.AllVsStandard.Total,
            Percent(x.AllVsStandard.Ratio), Percent(x.AllVsStandard.Confidence95?.Lower), Percent(x.AllVsStandard.Confidence95?.Upper)]);
        kappa.Add(["Toàn nhóm", "Fleiss", x.FleissKappa, x.FleissConfidence95?.Lower, x.FleissConfidence95?.Upper]);
        AddConfusion("Toàn nhóm", x.Confusion, x.Intervals);
        foreach (var person in people)
        {
            foreach (var (label, rate) in new[] { ("Nội bộ", person.Within), ("So với chuẩn", person.VsStandard) })
                agreement.Add([person.Appraiser, label, rate.Matched, rate.Total, Percent(rate.Ratio),
                    Percent(rate.Confidence95?.Lower), Percent(rate.Confidence95?.Upper)]);
            AddConfusion(person.Appraiser, person.Confusion, person.Intervals);
        }

        void AddConfusion(string label, MSA.Analyzer.Core.ARR.AttributeConfusionMatrix counts,
            MSA.Analyzer.Core.ARR.AttributeMetricIntervals ci)
        {
            kappa.Add([label, "Cohen", counts.CohenKappa, ci.CohenKappa?.Lower, ci.CohenKappa?.Upper]);
            foreach (var (name, rate, interval) in new[] { ("FAR", counts.FalseAcceptance, ci.FalseAcceptance),
                ("FRR", counts.FalseRejection, ci.FalseRejection) })
                errors.Add([label, name, rate.Matched, rate.Total, Percent(rate.Ratio), Percent(interval?.Lower), Percent(interval?.Upper)]);
            matrix.Add([label, counts.TrueAccept, counts.FalseReject, counts.FalseAccept, counts.TrueReject]);
        }

        return new("AR&R", studyId, view.Run.Id, view.IsHistorical,
        [
            Trace(studyId, view.Run.Id, view.Run.DatasetVersion, view.Run.ExecutedAtUtc, view.Run.AlgorithmVersion, view.IsHistorical),
            new("Thiết kế tại lần chạy", ["Thông tin", "Giá trị"],
                [["Số mẫu", x.Parts], ["Số người đánh giá", people.Length], ["Số lần thử", x.Trials], ["Mẫu có chuẩn", x.PartsWithStandard]]),
            new("Đồng thuận", ["Phạm vi", "Chỉ số", "Số khớp", "Tổng", "Tỷ lệ", "CI 95% dưới", "CI 95% trên"], agreement),
            new("Kappa", ["Phạm vi", "Phương pháp", "Kappa", "CI 95% dưới", "CI 95% trên"], kappa),
            new("FAR và FRR", ["Phạm vi", "Chỉ số", "Số sai", "Tổng", "Tỷ lệ", "CI 95% dưới", "CI 95% trên"], errors),
            new("Ma trận nhầm lẫn", ["Phạm vi", "Chuẩn OK / ĐG OK", "Chuẩn OK / ĐG NG", "Chuẩn NG / ĐG OK", "Chuẩn NG / ĐG NG"], matrix)
        ]);
    }
}
