using MSA.Analyzer.Core.Dashboard;
using MSA.Analyzer.Core.Studies;

namespace MSA.Analyzer.Core.Interfaces;

public interface IDashboardService
{
    Task<DashboardSnapshot> GetSnapshotAsync(
        string? search = null,
        StudyType? type = null,
        StudyStatus? status = null,
        CancellationToken cancellationToken = default);
}
