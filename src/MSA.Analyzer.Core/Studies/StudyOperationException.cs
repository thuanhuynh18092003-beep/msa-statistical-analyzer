namespace MSA.Analyzer.Core.Studies;

public sealed class StudyOperationException(string message) : Exception(message)
{
    /// <summary>TASK-030: lỗi theo trường (SPEC-GRR-LIMITS §3.1) để trang gắn vào đúng ô; rỗng khi chỉ có thông báo chung.</summary>
    public IReadOnlyList<StudyFieldError> FieldErrors { get; init; } = [];
}
