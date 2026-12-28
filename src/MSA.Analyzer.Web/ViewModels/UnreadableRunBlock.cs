using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Web.ViewModels;

/// <summary>
/// DEV-FIX-085: thông báo "không đọc được dữ liệu kết quả" dùng chung cho trang Kết quả GR&amp;R, AR&amp;R và báo cáo. Chỉ nêu thông tin định danh của run,
/// không có chỉ số nào.
/// </summary>
public sealed record UnreadableRunBlock(RunHeader Run, string ExecutedBy)
{
    /// <summary>Một dòng log Error kèm mã run cho mỗi lần hiện thông báo; không ghi nội dung payload.</summary>
    public static void Log(ILogger logger, RunPayloadException e) =>
        logger.LogError("Dữ liệu kết quả của lần phân tích {RunKind} {RunId} (nghiên cứu {StudyId}) không đọc được: {Reason}.",
            e.Run.Kind, e.Run.RunId, e.Run.StudyId, LogText.Safe(e.Reason));
}
