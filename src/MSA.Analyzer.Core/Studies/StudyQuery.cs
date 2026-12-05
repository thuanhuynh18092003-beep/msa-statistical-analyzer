namespace MSA.Analyzer.Core.Studies;

public sealed record StudyQuery(
    string? Search = null,
    StudyType? Type = null,
    StudyStatus? Status = null,
    bool IncludeArchived = false,
    int Page = 1,
    int PageSize = 10);
