using System.ComponentModel.DataAnnotations;

namespace MSA.Analyzer.Core.Studies;

public sealed class StudySaveRequest : IValidatableObject
{
    // Giới hạn chung GR&R/AR&R (AR&R giữ nguyên). Với GR&R, lỗi các khoảng này được thay bằng thông điệp của
    // GrrConfigurationLimits (SPEC-GRR-LIMITS §3.1) vì khoảng GR&R nằm trong khoảng chung.
    public const string PartsRangeMessage = "Số lượng chi tiết phải từ 1 đến 500.";
    public const string AppraisersRangeMessage = "Số người đánh giá phải từ 1 đến 100.";
    public const string TrialsRangeMessage = "Số lần thử phải từ 1 đến 20.";

    // Khoảng chung của [Range]; BUG-024: form Tạo/Sửa dùng lại cho data-val-range phía trình duyệt (AR&R, hoặc GR&R giữ nguyên cấu hình đã lưu).
    public const int CommonMinParts = 1;
    public const int CommonMaxParts = 500;
    public const int CommonMinAppraisers = 1;
    public const int CommonMaxAppraisers = 100;
    public const int CommonMinTrials = 1;
    public const int CommonMaxTrials = 20;

    /// <summary>Thông điệp <c>[Range]</c> chung của một trường kích thước, hoặc <c>null</c> nếu không phải trường kích thước.</summary>
    public static string? RangeMessageFor(string field) => field switch
    {
        nameof(NumberOfParts) => PartsRangeMessage,
        nameof(NumberOfAppraisers) => AppraisersRangeMessage,
        nameof(NumberOfTrials) => TrialsRangeMessage,
        _ => null
    };

    [Display(Name = "Mã nghiên cứu")]
    public string? Code { get; set; }

    [Display(Name = "Tên nghiên cứu")]
    public string? Name { get; set; }

    [Display(Name = "Mã Model")]
    [Required(ErrorMessage = "Vui lòng nhập mã Model.")]
    [StringLength(40, ErrorMessage = "Mã Model không được vượt quá 40 ký tự.")]
    public string ModelCode { get; set; } = string.Empty;

    [Display(Name = "Mã công đoạn")]
    [Required(ErrorMessage = "Vui lòng nhập mã công đoạn.")]
    [StringLength(40, ErrorMessage = "Mã công đoạn không được vượt quá 40 ký tự.")]
    public string ProcessCode { get; set; } = string.Empty;

    [Display(Name = "Tên công đoạn")]
    [Required(ErrorMessage = "Vui lòng nhập tên công đoạn.")]
    [StringLength(200, ErrorMessage = "Tên công đoạn không được vượt quá 200 ký tự.")]
    public string ProcessName { get; set; } = string.Empty;

    [Display(Name = "Loại nghiên cứu")]
    public StudyType Type { get; set; } = StudyType.Grr;

    [Display(Name = "Mô tả")]
    [StringLength(2000, ErrorMessage = "Mô tả không được vượt quá 2.000 ký tự.")]
    public string? Description { get; set; }

    [Display(Name = "Số lượng chi tiết")]
    [Range(CommonMinParts, CommonMaxParts, ErrorMessage = PartsRangeMessage)]
    public int NumberOfParts { get; set; } = 10;

    [Display(Name = "Số người đánh giá")]
    [Range(CommonMinAppraisers, CommonMaxAppraisers, ErrorMessage = AppraisersRangeMessage)]
    public int NumberOfAppraisers { get; set; } = 3;

    [Display(Name = "Số lần thử")]
    [Range(CommonMinTrials, CommonMaxTrials, ErrorMessage = TrialsRangeMessage)]
    public int NumberOfTrials { get; set; } = 3;

    [Display(Name = "Đơn vị đo")]
    [StringLength(30, ErrorMessage = "Đơn vị đo không được vượt quá 30 ký tự.")]
    public string? MeasurementUnit { get; set; } = "mm";

    [Display(Name = "Phương pháp phân tích")]
    [Required(ErrorMessage = "Vui lòng nhập phương pháp phân tích.")]
    [StringLength(100, ErrorMessage = "Phương pháp phân tích không được vượt quá 100 ký tự.")]
    public string AnalysisMethod { get; set; } = AnalysisMethodCatalog.BalancedCrossedAnova;

    [Display(Name = "Giới hạn kỹ thuật dưới (LSL)")]
    public decimal? LowerSpecificationLimit { get; set; }

    [Display(Name = "Giới hạn kỹ thuật trên (USL)")]
    public decimal? UpperSpecificationLimit { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!AnalysisMethodCatalog.IsSupported(Type, AnalysisMethod))
            yield return new ValidationResult(
                "Phương pháp phân tích không được hỗ trợ cho loại nghiên cứu đã chọn.",
                [nameof(AnalysisMethod)]);
        if (Type == StudyType.Grr && string.IsNullOrWhiteSpace(MeasurementUnit))
        {
            yield return new ValidationResult(
                "Vui lòng nhập đơn vị đo cho nghiên cứu GR&R.",
                [nameof(MeasurementUnit)]);
        }

        if (LowerSpecificationLimit.HasValue && UpperSpecificationLimit.HasValue &&
            LowerSpecificationLimit.Value >= UpperSpecificationLimit.Value)
        {
            yield return new ValidationResult(
                "LSL phải nhỏ hơn USL.",
                [nameof(LowerSpecificationLimit), nameof(UpperSpecificationLimit)]);
        }
    }
}
