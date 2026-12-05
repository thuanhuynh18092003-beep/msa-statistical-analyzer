using MSA.Analyzer.Core.Studies;

namespace MSA.Analyzer.Core.Dashboard;

public sealed record DashboardSnapshot(
    int TotalStudies,
    int GrrStudies,
    int ArrStudies,
    int DraftStudies,
    int AnalyzedStudies,
    int GeneratedReports,
    IReadOnlyList<ChartPoint> StudyTypeDistribution,
    IReadOnlyList<ChartPoint> StatusDistribution,
    IReadOnlyList<ChartPoint> MonthlyActivity,
    IReadOnlyList<StudySummary> RecentStudies);

public sealed record ChartPoint(string Label, int Value);
