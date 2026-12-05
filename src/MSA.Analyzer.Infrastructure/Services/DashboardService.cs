using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Dashboard;
using MSA.Analyzer.Core.Interfaces;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;

namespace MSA.Analyzer.Infrastructure.Services;

public sealed class DashboardService(AnalyzerDbContext dbContext) : IDashboardService
{
    public async Task<DashboardSnapshot> GetSnapshotAsync(
        string? search = null,
        StudyType? type = null,
        StudyStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        var studies = dbContext.AnalysisStudies.AsNoTracking().Where(study => !study.IsArchived);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            studies = studies.Where(study => study.Code.Contains(term) || study.Name.Contains(term));
        }

        if (type.HasValue)
        {
            studies = studies.Where(study => study.Type == type.Value);
        }

        if (status.HasValue)
        {
            studies = studies.Where(study => study.Status == status.Value);
        }

        var totalStudies = await studies.CountAsync(cancellationToken);
        var grrStudies = await studies.CountAsync(study => study.Type == StudyType.Grr, cancellationToken);
        var arrStudies = await studies.CountAsync(study => study.Type == StudyType.Arr, cancellationToken);
        var draftStudies = await studies.CountAsync(study => study.Status == StudyStatus.Draft, cancellationToken);
        var analyzedStudies = await studies.CountAsync(
            study => study.Status == StudyStatus.Analyzed || study.Status == StudyStatus.Reported,
            cancellationToken);
        var generatedReports = await dbContext.ReportRecords
            .AsNoTracking()
            .CountAsync(report => studies.Select(study => study.Id).Contains(report.StudyId), cancellationToken);

        var statusCounts = await studies
            .GroupBy(study => study.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToDictionaryAsync(item => item.Status, item => item.Count, cancellationToken);

        var oldestMonth = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1).AddMonths(-11);
        var activityDates = await studies
            .Where(study => study.CreatedAtUtc >= oldestMonth)
            .Select(study => study.CreatedAtUtc)
            .ToListAsync(cancellationToken);
        var monthlyActivity = Enumerable.Range(0, 12)
            .Select(offset => oldestMonth.AddMonths(offset))
            .Select(month => new ChartPoint(
                month.ToString("MM/yyyy"),
                activityDates.Count(date => date.Year == month.Year && date.Month == month.Month)))
            .ToList();

        var recentStudies = await studies
            .OrderByDescending(study => study.UpdatedAtUtc)
            .Take(8)
            .Select(study => new StudySummary(
                study.Id,
                study.Code,
                study.Name,
                study.Type,
                study.Status,
                study.CreatedAtUtc,
                study.UpdatedAtUtc,
                study.IsArchived,
                study.AnalysisOutdated,
                study.ConcurrencyToken))
            .ToListAsync(cancellationToken);

        return new DashboardSnapshot(
            totalStudies,
            grrStudies,
            arrStudies,
            draftStudies,
            analyzedStudies,
            generatedReports,
            [new("GR&R", grrStudies), new("AR&R", arrStudies)],
            Enum.GetValues<StudyStatus>()
                .Select(value => new ChartPoint(ToDisplayName(value), statusCounts.GetValueOrDefault(value)))
                .ToList(),
            monthlyActivity,
            recentStudies);
    }

    private static string ToDisplayName(StudyStatus status) => status switch
    {
        StudyStatus.Draft => "Bản nháp",
        StudyStatus.DataReady => "Sẵn sàng dữ liệu",
        StudyStatus.Analyzed => "Đã phân tích",
        StudyStatus.Reported => "Đã lập báo cáo",
        _ => "Không xác định"
    };
}
