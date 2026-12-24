using System.Globalization;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Web.ViewModels;

/// <summary>TASK-026: cách hiển thị một phiên bản báo cáo trên trang Lịch sử báo cáo và các khối "Báo cáo đã phát hành".</summary>
public static class ReportVersionDisplay
{
    public const string UnknownCreator = "Không xác định (trước khi có đăng nhập)";
    public const string LegacyCreator = "Không xác định";
    public const string NoStoredFile = "Không có tệp lưu (dữ liệu cũ)";
    private static readonly CultureInfo Vietnamese = CultureInfo.GetCultureInfo("vi-VN");

    public static string Code(ReportVersionRow row) => row.ReportCode ?? $"BC{row.ReportVersion:000} (dữ liệu cũ)";

    /// <summary>TASK-035: người phát hành theo tên hiển thị (tên đăng nhập); null giữ nhãn TASK-026.</summary>
    public static string Creator(ReportVersionRow row) => row.GeneratedByUserId is null
        ? (row.IsLegacy ? LegacyCreator : UnknownCreator)
        : ActorDisplay.Label(row.GeneratedByDisplayName, row.GeneratedByUserName ?? row.GeneratedByUserId);

    public static string Format(ReportVersionRow row) => row.Format switch
    {
        "pdf" => "PDF",
        "xlsx" => "Excel",
        _ => "Không rõ"
    };

    public static string Kind(ReportVersionRow row) => row.RunKind switch
    {
        "GRR" => "GR&R",
        "ARR" => "AR&R",
        _ => UiText.TypeLabel(row.StudyType)
    };

    /// <summary>Nhãn hiện hành/lịch sử của run <b>tại lúc xuất</b>.</summary>
    public static string RunState(ReportVersionRow row) => row.RunWasHistorical switch
    {
        true => "Lịch sử",
        false => "Hiện hành",
        null => "Không rõ"
    };

    public static string Size(ReportVersionRow row) => row.SizeBytes is long bytes
        ? (bytes / 1024d).ToString("N1", Vietnamese) + " KB" : "—";

    public static string ShortSha(ReportVersionRow row) => row.Sha256 is { Length: >= 12 } sha ? sha[..12] : "—";

    /// <summary>Trang Results của run (null với dòng cũ không rõ run).</summary>
    public static string? ResultsPage(ReportVersionRow row) => row.RunKind switch
    {
        "GRR" => "/GRR/Results",
        "ARR" => "/ARR/Results",
        _ => null
    };

    public static StudyType? ParseType(string? value) =>
        Enum.TryParse<StudyType>(value, ignoreCase: false, out var type) && Enum.IsDefined(type) ? type : null;
}

/// <summary>Dữ liệu cho partial <c>_IssuedReports</c>: các bản mới nhất của Study (RunId null) hoặc của một run.</summary>
public sealed record IssuedReportsBlock(Guid StudyId, Guid? RunId, IReadOnlyList<ReportVersionRow> Rows)
{
    public const int Size = 5;
}
