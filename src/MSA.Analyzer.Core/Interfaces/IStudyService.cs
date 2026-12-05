using MSA.Analyzer.Core.Studies;

namespace MSA.Analyzer.Core.Interfaces;

public interface IStudyService
{
    Task<PagedResult<StudySummary>> SearchAsync(StudyQuery query, CancellationToken cancellationToken = default);
    Task<StudyDetails?> GetAsync(Guid id, CancellationToken cancellationToken = default);
    Task<Guid> CreateAsync(StudySaveRequest request, CancellationToken cancellationToken = default);
    Task UpdateAsync(Guid id, StudySaveRequest request, Guid concurrencyToken, CancellationToken cancellationToken = default);
    Task<Guid> DuplicateAsync(Guid id, CancellationToken cancellationToken = default);
    Task ArchiveAsync(Guid id, Guid concurrencyToken, CancellationToken cancellationToken = default);
}
