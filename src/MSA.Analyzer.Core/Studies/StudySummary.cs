namespace MSA.Analyzer.Core.Studies;

public sealed record StudySummary(
    Guid Id,
    string Code,
    string Name,
    StudyType Type,
    StudyStatus Status,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    bool IsArchived,
    bool AnalysisOutdated,
    Guid ConcurrencyToken,
    bool IsOutsideConfigurationLimits = false);
