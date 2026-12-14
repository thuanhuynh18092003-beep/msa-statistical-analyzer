using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Web.Reporting;

/// <summary>TASK-026: dựng tệp PDF/XLSX đã gắn định danh phát hành cho <see cref="ReportVersionService"/>.</summary>
public sealed class ReportDocumentRenderer : IReportDocumentRenderer
{
    public string LayoutVersion => AnalysisReport.LayoutVersion;

    public byte[] Render(ReportSource source, ReportStamp stamp, string format)
    {
        var report = AnalysisReport.From(source, stamp);
        return format switch
        {
            "pdf" => ReportExport.Pdf(report),
            "xlsx" => ReportExport.Excel(report),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Định dạng phải là pdf hoặc xlsx.")
        };
    }
}
