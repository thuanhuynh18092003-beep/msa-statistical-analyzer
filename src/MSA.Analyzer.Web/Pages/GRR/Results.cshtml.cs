using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Infrastructure.Qr;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Web.ViewModels;

using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.GRR;

public sealed class ResultsModel(GrrWorksheetService service, ReportVersionService reports,
    MSA.Analyzer.Infrastructure.Auditing.AuditQueryService audit, QrApprovalService qr, ICurrentUser currentUser,
    ILogger<ResultsModel> logger) : PageModel
{
    public Guid StudyId { get; private set; }
    public GrrAnalysisView? Analysis { get; private set; }
    public bool MissingRun { get; private set; }
    /// <summary>DEV-FIX-085: run có trong CSDL nhưng payload hỏng; trang chỉ hiện thông báo (<see cref="Analysis"/> là null).</summary>
    public UnreadableRunBlock? Unreadable { get; private set; }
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
    private QrEnteredReason? enteredLabelReason;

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

    // TASK-046 (SPEC-QR-PRINT v1.1 §3.5, §3.6): in lại (qr.print), thu hồi tem và thu hồi phê duyệt (qr.revoke, chỉ Người phê duyệt).

    [QrFeature]
    [RequirePermission(Permissions.QrPrint)]
    public Task<IActionResult> OnPostQrReprintAsync(Guid studyId, Guid? resultId, Guid? labelId, string? reason, CancellationToken ct)
    {
        enteredLabelReason = new(QrLabelAction.Reprint, labelId, reason);
        return RunLabelAsync(studyId, resultId, labelId, (run, label) => qr.ReprintAsync(studyId, run, label, reason, ct), ct);
    }

    [QrFeature]
    [RequirePermission(Permissions.QrRevoke)]
    public Task<IActionResult> OnPostQrRevokeLabelAsync(Guid studyId, Guid? resultId, Guid? labelId, string? reason, CancellationToken ct)
    {
        enteredLabelReason = new(QrLabelAction.Revoke, labelId, reason);
        return RunLabelAsync(studyId, resultId, labelId, (run, label) => qr.RevokeLabelAsync(studyId, run, label, reason, ct), ct);
    }

    [QrFeature]
    [RequirePermission(Permissions.QrRevoke)]
    public Task<IActionResult> OnPostQrRevokeApprovalAsync(Guid studyId, Guid? resultId, int? expectedSequence, string? reason, CancellationToken ct)
    {
        enteredLabelReason = new(QrLabelAction.RevokeApproval, null, reason);
        return RunAsync(studyId, resultId, expectedSequence, (run, sequence) => qr.RevokeApprovalAsync(studyId, run, sequence, reason, ct), ct);
    }

    private async Task<IActionResult> RunLabelAsync(Guid studyId, Guid? resultId, Guid? labelId, Func<Guid, Guid, Task<QrActionResult>> action,
        CancellationToken ct) =>
        await FinishAsync(studyId, resultId,
            resultId is not Guid runId ? new(QrActionStatus.NotFound, QrApprovalService.NotFoundMessage)
            : !ModelState.IsValid || labelId is not Guid label ? new(QrActionStatus.Invalid, "Yêu cầu thiếu thông tin tem. Hãy tải lại trang.")
            : await action(runId, label), ct);

    private async Task<IActionResult> RunAsync(Guid studyId, Guid? resultId, int? expectedSequence,
        Func<Guid, int, Task<QrActionResult>> action, CancellationToken ct)
    {
        QrActionResult result;
        if (!ModelState.IsValid || resultId is not Guid runId || expectedSequence is not int sequence || sequence < 0)
            result = new(resultId is null ? QrActionStatus.NotFound : QrActionStatus.Invalid,
                resultId is null ? QrApprovalService.NotFoundMessage : "Yêu cầu thiếu thông tin trạng thái phê duyệt. Hãy tải lại trang.");
        else
            result = await action(runId, sequence);
        return await FinishAsync(studyId, resultId, result, ct);
    }

    private async Task<IActionResult> FinishAsync(Guid studyId, Guid? resultId, QrActionResult result, CancellationToken ct)
    {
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
            QrActionStatus.RateLimited => StatusCodes.Status429TooManyRequests,
            _ => StatusCodes.Status409Conflict
        };
        if (result.RetryAfter is { } wait)
            Response.Headers.RetryAfter = Math.Max(1, (long)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        await LoadAsync(studyId, resultId, resultId is not null, result, ct);
        if (result.Status == QrActionStatus.NotFound && Analysis is null && Unreadable is null) MissingRun = true;
        return Page();
    }

    private async Task LoadAsync(Guid studyId, Guid? resultId, bool valid, QrActionResult? failure, CancellationToken ct)
    {
        StudyId = studyId;
        RunHeader? damaged = null;
        try
        {
            Analysis = valid ? await service.GetAnalysisAsync(studyId, resultId, ct) : null;
        }
        catch (RunPayloadException e)
        {
            UnreadableRunBlock.Log(logger, e);
            damaged = e.Run;
        }
        MissingRun = Analysis is null && damaged is null && (resultId.HasValue || !valid);
        if ((Analysis?.Id ?? damaged?.RunId) is not Guid runId)
        {
            if (failure is not null) QrFailure = new(failure.Message, failure.RuleCodes, failure.Reasons);
            return;
        }
        var executor = Analysis is null ? damaged!.ExecutedByUserId : Analysis.ExecutedByUserId;
        ExecutedBy = ActorDisplay.Of(executor, await audit.UserLabelsAsync([executor], ct));
        if (damaged is not null) Unreadable = new(damaged, ExecutedBy);
        // Run hỏng: báo cáo và tem đã phát hành trước đó vẫn tra cứu, thu hồi được (đánh giá tem báo dữ liệu không toàn vẹn nên không tạo được tem mới).
        IssuedReports = new(studyId, runId, await reports.RecentAsync(studyId, runId, IssuedReportsBlock.Size, ct));
        if (!qr.Options.Enabled) return;
        var panel = await qr.GetPanelAsync(studyId, runId, ct);
        if (panel is null) return;
        var labels = await audit.UserLabelsAsync([panel.Last?.ActorUserId], ct);
        Qr = new QrPanelBlock(panel, failure, TempData["QrMessage"] as string, currentUser.UserId,
            panel.Last is { } last ? ActorDisplay.Of(last.ActorUserId, labels) : null,
            User.HasPermission(Permissions.AnalysisRun), User.HasPermission(Permissions.ResultApprove),
            User.HasPermission(Permissions.QrPrint), enteredReason, enteredConditionalReason)
        {
            CanRevoke = User.HasPermission(Permissions.QrRevoke), EnteredLabelReason = enteredLabelReason
        };
    }
}
