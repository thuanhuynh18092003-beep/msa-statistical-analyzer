using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;

namespace MSA.Analyzer.Infrastructure.Services;

/// <summary>
/// Quy tắc trạng thái quy trình của Study (BUG-011, DEV-FIX-027A).
/// <list type="bullet">
/// <item>Dữ liệu đầu vào (bảng đo hoặc cấu hình phân tích) thay đổi: <c>Status</c> = <c>DataReady</c> nếu dữ liệu đã lưu
/// đủ điều kiện phân tích, ngược lại <c>Draft</c>. <c>AnalysisOutdated</c> = true chỉ khi Study đã có ít nhất một lần phân tích,
/// vì khi đó kết quả đã lưu không còn ứng với dữ liệu hiện hành.</item>
/// <item>Phân tích thành công trên dữ liệu hiện hành (tạo run mới hoặc dùng lại run có cùng snapshot):
/// <c>Status</c> = <c>Analyzed</c> (giữ <c>Reported</c> nếu đã ở trạng thái đó), <c>AnalysisOutdated</c> = false.
/// Không đổi <c>ConcurrencyToken</c>/<c>DatasetVersion</c>, nên run vừa tạo vẫn là kết quả hiện hành.</item>
/// </list>
/// </summary>
internal static class StudyWorkflow
{
    public static void MarkAnalyzed(AnalysisStudy study)
    {
        if (study.Status != StudyStatus.Reported) study.Status = StudyStatus.Analyzed;
        study.AnalysisOutdated = false;
    }

    /// <summary>Tính lại trạng thái sau khi dữ liệu đầu vào đã được ghi (trong cùng giao dịch, trước khi commit).</summary>
    public static async Task MarkInputsChangedAsync(AnalyzerDbContext db, AnalysisStudy study, CancellationToken ct)
    {
        (study.Status, study.AnalysisOutdated) = await InputsChangedStateAsync(db, study, ct);
    }

    /// <summary>
    /// Trạng thái (<c>Status</c>, <c>AnalysisOutdated</c>) theo quy tắc "dữ liệu đầu vào đã đổi" mà không gán vào thực thể
    /// (TASK-039 mục 2: xem trước của lệnh <c>recompute-study-status</c> dùng đúng quy tắc này).
    /// </summary>
    public static async Task<(StudyStatus Status, bool AnalysisOutdated)> InputsChangedStateAsync(AnalyzerDbContext db, AnalysisStudy study,
        CancellationToken ct)
    {
        var ready = study.Type switch
        {
            StudyType.Grr => await IsGrrReadyAsync(db, study.Id, ct),
            StudyType.Arr => await IsArrReadyAsync(db, study.Id, ct),
            _ => false
        };
        var outdated = study.Type switch
        {
            StudyType.Grr => await db.GrrAnalysisRuns.AnyAsync(x => x.StudyId == study.Id, ct),
            StudyType.Arr => await db.ArrAnalysisRuns.AnyAsync(x => x.StudyId == study.Id, ct),
            _ => false
        };
        return (ready ? StudyStatus.DataReady : StudyStatus.Draft, outdated);
    }

    private static async Task<bool> IsGrrReadyAsync(AnalyzerDbContext db, Guid id, CancellationToken ct)
    {
        try { return (await new GrrWorksheetService(db).GetReadinessAsync(id, ct)).IsReady; }
        catch (StudyOperationException) { return false; }
    }

    private static async Task<bool> IsArrReadyAsync(AnalyzerDbContext db, Guid id, CancellationToken ct)
    {
        try { return (await new ArrWorksheetService(db).GetSummaryAsync(id, ct)).IsReady; }
        catch (StudyOperationException) { return false; }
    }
}
