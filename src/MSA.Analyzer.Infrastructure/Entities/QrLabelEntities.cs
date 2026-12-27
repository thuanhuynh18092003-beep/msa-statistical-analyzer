namespace MSA.Analyzer.Infrastructure.Entities;

/// <summary>
/// TASK-044 (ADR-007 §14.1, §27.1; QR-PASS-CRITERIA v1.2 §5.2): kết quả đánh giá của một bước thành công (đề nghị, phê duyệt; in lại ở TASK-046).
/// Bảng chỉ thêm (trigger <c>QrLabelTriggers</c>). Đánh giá dẫn tới từ chối thao tác không ghi dòng (AC-QR-06).
/// </summary>
public sealed class QrEligibilityDecision
{
    public const int StageMaxLength = 20;
    public const int OutcomeMaxLength = 30;
    public const int RuleCodesMaxBytes = 1024;
    public const int InputsMaxBytes = 4096;
    public const int CriteriaVersionMaxLength = 40;
    public const int FingerprintLength = 64;
    public const int ProcessRulesMaxBytes = 512;
    public const int AlgorithmVersionMaxLength = 50;

    public const string StageRequest = "Request";
    public const string StageApprove = "Approve";
    /// <summary>TASK-046.</summary>
    public const string StageReprint = "Reprint";

    public Guid Id { get; init; }
    public Guid StudyId { get; init; }
    public Guid? GrrRunId { get; init; }
    public Guid? ArrRunId { get; init; }
    /// <summary>Chép từ run (I-1).</summary>
    public Guid SnapshotToken { get; init; }
    public string AlgorithmVersion { get; init; } = "";
    public string Stage { get; init; } = "";
    /// <summary>Tên <c>QrEligibilityOutcome</c>.</summary>
    public string Outcome { get; init; } = "";
    /// <summary>JSON mảng mã quy tắc ([CRIT] và <c>QR-P-*</c>).</summary>
    public string RuleCodes { get; init; } = "[]";
    /// <summary>JSON giá trị thô đã dùng (không có dữ liệu đo thô).</summary>
    public string InputsJson { get; init; } = "{}";
    public string CriteriaVersion { get; init; } = "";
    public string ConfigFingerprint { get; init; } = "";
    /// <summary>JSON tham số quy trình (không thuộc dấu vân tay [CRIT]).</summary>
    public string ProcessRules { get; init; } = "{}";
    public DateTime EvaluatedAtUtc { get; init; }
    public string? EvaluatedByUserId { get; init; }
}

/// <summary>
/// TASK-044 (ADR-007 §14.2; SPEC-QR-PRINT v1.1 §3.2): sự kiện phê duyệt tem QR của một run — nguồn sự thật của trạng thái phê duyệt
/// (trạng thái hiện tại = <see cref="Action"/> của dòng có <see cref="Sequence"/> lớn nhất). Bảng chỉ thêm.
/// </summary>
public sealed class QrApprovalEvent
{
    public const int ActionMaxLength = 20;
    public const int UserNameMaxLength = 256;
    public const int ReasonMaxLength = 500;
    public const int CorrelationIdMaxLength = 128;

    public const string Requested = "Requested";
    public const string Withdrawn = "Withdrawn";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
    /// <summary>TASK-046 (thu hồi phê duyệt).</summary>
    public const string Revoked = "Revoked";

    public Guid Id { get; init; }
    public Guid StudyId { get; init; }
    public Guid? GrrRunId { get; init; }
    public Guid? ArrRunId { get; init; }
    /// <summary>Bắt đầu 1, tăng 1 theo run; duy nhất theo run.</summary>
    public int Sequence { get; init; }
    public string Action { get; init; } = "";
    public string ActorUserId { get; init; } = "";
    /// <summary>Bản chụp tên đăng nhập như <c>AuditEvents</c>.</summary>
    public string ActorUserName { get; init; } = "";
    /// <summary>Bắt buộc với <see cref="Rejected"/>, <see cref="Revoked"/>.</summary>
    public string? Reason { get; init; }
    /// <summary>Bắt buộc với <see cref="Approved"/> khi quyết định là <c>RequiresConditionalApproval</c>.</summary>
    public string? ConditionalReason { get; init; }
    /// <summary>Bắt buộc với <see cref="Requested"/>, <see cref="Approved"/>.</summary>
    public Guid? EligibilityDecisionId { get; init; }
    /// <summary>Với <see cref="Approved"/>/<see cref="Rejected"/>/<see cref="Withdrawn"/>: sự kiện <see cref="Requested"/> được xử lý.</summary>
    public Guid? RequestEventId { get; init; }
    public DateTime OccurredAtUtc { get; init; }
    public string CorrelationId { get; init; } = "";
}

/// <summary>
/// TASK-044 (ADR-007 §14.3, §27.1; SPEC-QR-PRINT v1.1 §4): tem — bản ghi bất biến (mã tem ngẫu nhiên, bản chụp nội dung). Bảng chỉ thêm.
/// </summary>
public sealed class Label
{
    public const int LookupCodeLength = 26;
    public const int DisplayNumberMaxLength = 20;
    public const int OutcomeMaxLength = 30;
    public const int ResultTextMaxLength = 40;
    public const int ContentMaxBytes = 2048;
    public const int TemplateVersionMaxLength = 20;
    public const int QrPayloadMaxLength = 200;

    /// <summary>ADR-007 §27.1: mẫu tem web/PDF của bản đầu.</summary>
    public const string WebTemplateVersion = "web-v1";

    public Guid Id { get; init; }
    public Guid StudyId { get; init; }
    public Guid? GrrRunId { get; init; }
    public Guid? ArrRunId { get; init; }
    /// <summary><c>[A-Z2-7]{26}</c>, duy nhất.</summary>
    public string LookupCode { get; init; } = "";
    /// <summary><c>QR-yyyyMMdd-nnnn</c> (ngày theo giờ địa phương máy chủ); không duy nhất, không dùng làm khóa tra cứu.</summary>
    public string DisplayNumber { get; init; } = "";
    /// <summary>Sự kiện <c>Approved</c> đang hiệu lực (tem in lại cũng trỏ cùng lần phê duyệt).</summary>
    public Guid ApprovalEventId { get; init; }
    public Guid EligibilityDecisionId { get; init; }
    public string Outcome { get; init; } = "";
    /// <summary>Chữ kết luận đã in ("ĐẠT", "ĐẠT CÓ ĐIỀU KIỆN").</summary>
    public string ResultText { get; init; } = "";
    /// <summary>JSON bản chụp các trường in trên tem ([SPEC] §4.2), ≤ 2 KB.</summary>
    public string ContentJson { get; init; } = "{}";
    public string TemplateVersion { get; init; } = WebTemplateVersion;
    /// <summary>URL đầy đủ trong QR, chụp lúc tạo tem.</summary>
    public string QrPayload { get; init; } = "";
    /// <summary>TASK-046: tem bị thay thế; duy nhất khi khác null.</summary>
    public Guid? SupersedesLabelId { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public string? CreatedByUserId { get; init; }
}

/// <summary>TASK-044 (lược đồ, ADR-007 §14.4): thu hồi tem (ghi ở TASK-046). Bảng chỉ thêm; mỗi tem thu hồi tối đa một lần.</summary>
public sealed class LabelRevocation
{
    public const int ScopeMaxLength = 20;
    public const int ReasonMaxLength = 500;

    public Guid Id { get; init; }
    public Guid LabelId { get; init; }
    /// <summary><c>Label</c> hoặc <c>Approval</c>.</summary>
    public string Scope { get; init; } = "";
    /// <summary>Sự kiện <c>Revoked</c> khi <see cref="Scope"/> = <c>Approval</c>.</summary>
    public Guid? ApprovalEventId { get; init; }
    public string Reason { get; init; } = "";
    public string RevokedByUserId { get; init; } = "";
    public DateTime RevokedAtUtc { get; init; }
}

/// <summary>TASK-044 (lược đồ, ADR-007 §27.2): một lần mở trang tem/tải PDF tem (ghi ở TASK-045). Bảng chỉ thêm.</summary>
public sealed class LabelRenderEvent
{
    public const int FormatMaxLength = 10;
    public const string PageFormat = "Page";
    public const string PdfLabelFormat = "PdfLabel";
    public const string PdfA4Format = "PdfA4";
    public static readonly IReadOnlyList<string> Formats = [PageFormat, PdfLabelFormat, PdfA4Format];

    public Guid Id { get; init; }
    public Guid LabelId { get; init; }
    public string Format { get; init; } = "";
    public string RenderedByUserId { get; init; } = "";
    public string RenderedByUserName { get; init; } = "";
    public DateTime RenderedAtUtc { get; init; }
    public string EligibilityOutcome { get; init; } = "";
    public string CriteriaVersion { get; init; } = "";
    public string ConfigFingerprint { get; init; } = "";
    public decimal LabelWidthMm { get; init; }
    public decimal LabelHeightMm { get; init; }
    public string CorrelationId { get; init; } = "";
}
