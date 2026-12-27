using System.Globalization;
using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Qr;

namespace MSA.Analyzer.Web.ViewModels;

/// <summary>
/// TASK-044, TASK-046 (SPEC-QR-PRINT v1.1 §5): khối "Tem QR" trên trang Kết quả GR&amp;R: kết quả đánh giá (mã quy tắc, lý do tiếng Việt),
/// trạng thái phê duyệt, nút Đề nghị/Rút/Phê duyệt/Từ chối/Thu hồi phê duyệt theo quyền và trạng thái, danh sách tem (số tem, trạng thái, số lần mở/tải,
/// nút mở/tải, in lại, thu hồi). Không hiện QR hay mã tem.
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
    /// <summary>TASK-046: quyền <c>qr.revoke</c>.</summary>
    public bool CanRevoke { get; init; }
    /// <summary>Lý do đã gõ ở biểu mẫu in lại/thu hồi vừa bị từ chối; biểu mẫu đó mở sẵn.</summary>
    public QrEnteredReason? EnteredLabelReason { get; init; }

    public bool Entered(QrLabelAction action, Guid? labelId) => EnteredLabelReason is { } entered && entered.Action == action && entered.LabelId == labelId;
    public string? EnteredText(QrLabelAction action, Guid? labelId) => Entered(action, labelId) ? EnteredLabelReason!.Text : null;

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

    /// <summary>
    /// Nút mở/tải tem ([SPEC] §3.3). TASK-046 (QS-45-3): theo đúng hàm kiểm của máy chủ (<see cref="QrLabelSummary.CanOpen"/>), nên không hiện cho tem của
    /// lần phê duyệt cũ hay tem hỏng nội dung.
    /// </summary>
    public bool ShowPrint(QrLabelSummary label) => CanPrint && label.CanOpen;
    public bool ShowReprint(QrLabelSummary label) => CanPrint && label.CanReprint;
    public bool ShowRevoke(QrLabelSummary label) => CanRevoke && !label.Revoked;
    public bool ShowActions => CanPrint || CanRevoke;

    /// <summary>Tem chưa thu hồi, chưa thay thế mà không mở được: nêu lý do thay cho nút (tem thu hồi/thay thế đã có ở cột Trạng thái).</summary>
    public string? NotOpenableText(QrLabelSummary label) => CanPrint && !label.CanOpen && !label.Revoked && !label.Superseded
        ? "Không mở được tem này: " + label.OpenRefusalReasons.FirstOrDefault() : null;

    public bool ShowRevokeApproval => CanRevoke && Panel.Last?.Action == QrApprovalEvent.Approved;

    /// <summary>Đã phê duyệt nhưng mọi tem đã bị thu hồi: không in lại được, phải thu hồi phê duyệt rồi đề nghị lại.</summary>
    public bool NoLiveLabel => Panel.State == QrApprovalState.Approved && Panel.Labels.Count > 0 && Panel.Labels.All(x => x.Revoked || x.Superseded);

    /// <summary>Trạng thái tem kèm chi tiết (dùng cả ở trang tra cứu).</summary>
    public static string LabelStatus(QrLabelSummary label) => label.StatusText +
        (label.Revoked
            ? (label.RevokedAtUtc is { } at ? $" {DisplayFormat.UtcTimestampWithZone(at)}. Lý do: {label.RevocationReason}" : "")
            : label.SupersededBy is { } next ? $" bởi {next}" : "");

    public static string RenderText(QrRenderSummary renders) => renders.Count == 0 ? "Chưa mở" :
        $"{renders.Count.ToString(CultureInfo.GetCultureInfo("vi-VN"))} lần; lần cuối {DisplayFormat.UtcTimestampWithZone(renders.LastAtUtc!.Value)} ({FormatText(renders.LastFormat)})";

    private static string FormatText(string? format) => format switch
    {
        LabelRenderEvent.PageFormat => "trang tem",
        LabelRenderEvent.PdfLabelFormat => "PDF khổ tem",
        LabelRenderEvent.PdfA4Format => "PDF A4",
        _ => format ?? "không rõ"
    };
}

/// <summary>TASK-046: biểu mẫu có ô lý do gắn với tem hoặc phê duyệt.</summary>
public enum QrLabelAction { Reprint, Revoke, RevokeApproval }

/// <summary>Nội dung đã gõ ở biểu mẫu bị từ chối.</summary>
public sealed record QrEnteredReason(QrLabelAction Action, Guid? LabelId, string? Text);
