namespace MSA.Analyzer.Core.Studies;

public sealed record StudyDetails(
    Guid Id,
    string Code,
    string Name,
    StudyType Type,
    string? Description,
    int NumberOfParts,
    int NumberOfAppraisers,
    int NumberOfTrials,
    string? MeasurementUnit,
    string AnalysisMethod,
    decimal? LowerSpecificationLimit,
    decimal? UpperSpecificationLimit,
    StudyStatus Status,
    int DatasetVersion,
    bool AnalysisOutdated,
    bool IsArchived,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    Guid ConcurrencyToken,
    string? ModelCode,
    string? ProcessCode,
    string? ProcessName)
{
    /// <summary>TASK-035 (ADR-002 §4.6): người tạo. Null với Study tạo trước khi có đăng nhập.</summary>
    public string? CreatedByUserId { get; init; }

    /// <summary>TASK-035: người sửa/lưu dữ liệu gần nhất. Null với Study chưa được sửa sau khi có đăng nhập.</summary>
    public string? UpdatedByUserId { get; init; }
}
