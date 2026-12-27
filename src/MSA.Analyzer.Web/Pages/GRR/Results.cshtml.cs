using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Infrastructure.Qr;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Web.ViewModels;

using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.GRR;

public sealed class ResultsModel(GrrWorksheetService service, ReportVersionService reports,
    MSA.Analyzer.Infrastructure.Auditing.AuditQueryService audit, QrApprovalService qr, ICurrentUser currentUser) : PageModel
{
    public Guid StudyId { get; private set; }
    public GrrAnalysisView? Analysis { get; private set; }
    public bool MissingRun { get; private set; }
    /// <summary>TASK-026: 5 phiên bản báo cáo mới nhất lập từ run đang xem.</summary>
    public IssuedReportsBlock? IssuedReports { get; private set; }
    /// <summary>TASK-035: người chạy phân tích của run đang xem.</summary>
    public string ExecutedBy { get; private set; } = ActorDisplay.Unknown;

    /// <summary>TASK-044: khối "Tem QR" (null khi <c>Qr:Enabled=false</c>: khối bị ẩn).</summary>
    public QrPanelBlock? Qr { get; private set; }
    /// <summary>TASK-045 (QS-44-2): lý do từ chối thao tác tem QR khi không có kết quả để hiện khối "Tem QR".</summary>
    public QrFailureBlock? QrFailure { get; private set; }

    // TASK-045 (QS-44-3): nội dung người dùng đã gõ, giữ lại trên trang khi thao tác bị từ chối.
    private string? enteredReason;
    private string? enteredConditionalReason;

    [RequirePermission(Permissions.StudyRead)]
    public async Task<IActionResult> OnGetAsync(Guid studyId, Guid? resultId, CancellationToken ct)
    {
        await LoadAsync(studyId, resultId, ModelState.IsValid, null, ct);
        if (MissingRun) Response.StatusCode = StatusCodes.Status404NotFound;
        return Page();
    }

    // TASK-044 (SPEC-QR-PRINT v1.1 §2, §3.2): handler ghi của tem QR. Quyền theo handler; Qr:Enabled=false → 404 (QrFeatureFilter).
    // expectedSequence: số thứ tự sự kiện phê duyệt cuối mà trang đã hiện (token đồng thời, so ở pha 1 và pha 3).

    [QrFeature]
    [RequirePermission(Permissions.AnalysisRun)]
    public Task<IActionResult> OnPostQrRequestAsync(Guid studyId, Guid? resultId, int? expectedSequence, CancellationToken ct) =>
        RunAsync(studyId, resultId, expectedSequence, (run, sequence) => qr.RequestAsync(studyId, run, sequence, ct), ct);

    [QrFeature]
    [RequirePermission(Permissions.AnalysisRun)]
    public Task<IActionResult> OnPostQrWithdrawAsync(Guid studyId, Guid? resultId, int? expectedSequence, CancellationToken ct) =>
        RunAsync(studyId, resultId, expectedSequence, (run, sequence) => qr.WithdrawAsync(studyId, run, sequence, ct), ct);

    [QrFeature]
    [RequirePermission(Permissions.ResultApprove)]
    public Task<IActionResult> OnPostQrApproveAsync(Guid studyId, Guid? resultId, int? expectedSequence, string? conditionalReason,
        CancellationToken ct)
    {
        enteredConditionalReason = conditionalReason;
        return RunAsync(studyId, resultId, expectedSequence, (run, sequence) => qr.ApproveAsync(studyId, run, sequence, conditionalReason, ct), ct);
    }

    [QrFeature]
    [RequirePermission(Permissions.ResultApprove)]
    public Task<IActionResult> OnPostQrRejectAsync(Guid studyId, Guid? resultId, int? expectedSequence, string? reason, CancellationToken ct)
    {
        enteredReason = reason;
        return RunAsync(studyId, resultId, expectedSequence, (run, sequence) => qr.RejectAsync(studyId, run, sequence, reason, ct), ct);
    }

    private async Task<IActionResult> RunAsync(Guid studyId, Guid? resultId, int? expectedSequence,
        Func<Guid, int, Task<QrActionResult>> action, CancellationToken ct)
    {
        QrActionResult result;
        if (!ModelState.IsValid || resultId is not Guid runId || expectedSequence is not int sequence || sequence < 0)
            result = new(resultId is null ? QrActionStatus.NotFound : QrActionStatus.Invalid,
                resultId is null ? QrApprovalService.NotFoundMessage : "Yêu cầu thiếu thông tin trạng thái phê duyệt. Hãy tải lại trang.");
        else
            result = await action(runId, sequence);
        if (result.Succeeded)
        {
            TempData["QrMessage"] = result.Message;
            return RedirectToPage(new { studyId, resultId });
        }
        Response.StatusCode = result.Status switch
        {
            QrActionStatus.Invalid => StatusCodes.Status400BadRequest,
            QrActionStatus.Forbidden => StatusCodes.Status403Forbidden,
            QrActionStatus.NotFound => StatusCodes.Status404NotFound,
            _ => StatusCodes.Status409Conflict
        };
        await LoadAsync(studyId, resultId, resultId is not null, result, ct);
        if (result.Status == QrActionStatus.NotFound && Analysis is null) MissingRun = true;
        return Page();
    }

    private async Task LoadAsync(Guid studyId, Guid? resultId, bool valid, QrActionResult? failure, CancellationToken ct)
    {
        StudyId = studyId;
        Analysis = valid ? await service.GetAnalysisAsync(studyId, resultId, ct) : null;
        MissingRun = Analysis is null && (resultId.HasValue || !valid);
        if (Analysis is null)
        {
            if (failure is not null) QrFailure = new(failure.Message, failure.RuleCodes, failure.Reasons);
            return;
        }
        ExecutedBy = ActorDisplay.Of(Analysis.ExecutedByUserId, await audit.UserLabelsAsync([Analysis.ExecutedByUserId], ct));
        IssuedReports = new(studyId, Analysis.Id, await reports.RecentAsync(studyId, Analysis.Id, IssuedReportsBlock.Size, ct));
        if (!qr.Options.Enabled) return;
        var panel = await qr.GetPanelAsync(studyId, Analysis.Id, ct);
        if (panel is null) return;
        var labels = await audit.UserLabelsAsync([panel.Last?.ActorUserId], ct);
        Qr = new QrPanelBlock(panel, failure, TempData["QrMessage"] as string, currentUser.UserId,
            panel.Last is { } last ? ActorDisplay.Of(last.ActorUserId, labels) : null,
            User.HasPermission(Permissions.AnalysisRun), User.HasPermission(Permissions.ResultApprove),
            User.HasPermission(Permissions.QrPrint), enteredReason, enteredConditionalReason);
    }
}
