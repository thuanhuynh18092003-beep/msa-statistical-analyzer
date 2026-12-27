using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Infrastructure.Qr;

namespace MSA.Analyzer.Web.ViewModels;

/// <summary>
/// TASK-044 (SPEC-QR-PRINT v1.1 §5): khối "Tem QR" tối thiểu trên trang Kết quả GR&amp;R: kết quả đánh giá (mã quy tắc, lý do tiếng Việt),
/// trạng thái phê duyệt, nút Đề nghị/Rút/Phê duyệt/Từ chối theo quyền và trạng thái, danh sách tem (số tem, trạng thái, nút mở/tải tem). Không hiện QR.
/// Nút chỉ là gợi ý giao diện; máy chủ luôn kiểm lại quyền, bốn mắt, trạng thái và điều kiện.
/// </summary>
public sealed record QrPanelBlock(
    QrPanel Panel,
    QrActionResult? Failure,
    string? Message,
    string? CurrentUserId,
    string? LastActor,
    bool CanRequest,
    bool CanApprove,
    bool CanPrint,
    string? EnteredReason = null,
    string? EnteredConditionalReason = null)
{
    public string StateText => QrApprovalService.StateText(Panel.State);

    public string OutcomeText => Panel.Outcome switch
    {
        QrEligibilityOutcome.Eligible => "Đủ điều kiện tạo tem",
        QrEligibilityOutcome.RequiresConditionalApproval => "Đủ điều kiện nếu được chấp nhận có điều kiện",
        QrEligibilityOutcome.NotEligible => "Không đủ điều kiện",
        _ => "Không đánh giá được"
    };

    public bool Conditional => Panel.Outcome == QrEligibilityOutcome.RequiresConditionalApproval;

    public bool ShowRequest => CanRequest && Panel.Allowed &&
        Panel.State is QrApprovalState.None or QrApprovalState.Rejected or QrApprovalState.Withdrawn or QrApprovalState.Revoked;

    public bool ShowWithdraw => CanRequest && Panel.State == QrApprovalState.Requested &&
        string.Equals(Panel.PendingRequest?.ActorUserId, CurrentUserId, StringComparison.Ordinal);

    /// <summary>Bốn mắt: người đang xem là người chạy hoặc người đề nghị thì không hiện nút phê duyệt/từ chối (máy chủ vẫn chặn).</summary>
    public bool FourEyesBlocked => string.Equals(Panel.ExecutedByUserId, CurrentUserId, StringComparison.Ordinal) ||
        string.Equals(Panel.PendingRequest?.ActorUserId, CurrentUserId, StringComparison.Ordinal);

    public bool ShowDecision => CanApprove && Panel.State == QrApprovalState.Requested && !FourEyesBlocked;

    public bool ShowApprove => ShowDecision && Panel.Allowed;

    /// <summary>TASK-045: nút mở/tải tem — tem hiệu lực, phê duyệt còn hiệu lực và kết quả còn cho phép ([SPEC] §3.3).</summary>
    public bool ShowPrint(QrLabelSummary label) => CanPrint && !label.Revoked && !label.Superseded && Panel.State == QrApprovalState.Approved &&
        Panel.Allowed && (!Conditional || !string.IsNullOrWhiteSpace(Panel.Last?.ConditionalReason));
}
