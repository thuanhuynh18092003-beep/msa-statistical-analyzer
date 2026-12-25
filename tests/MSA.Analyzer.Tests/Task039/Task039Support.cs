using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Tests.Task031;

namespace MSA.Analyzer.Tests.Task039;

/// <summary>Ba cột token của một Study và token phân tích hiệu lực (công thức <c>TASK-039-quan-sat-con-mo.md</c> §1.4).</summary>
internal sealed record StudyTokenRow(Guid Concurrency, Guid? Analysis, Guid? Base)
{
    /// <summary>
    /// Chép độc lập công thức của <c>StudyTokens.Effective</c> (lớp internal của Infrastructure) để test không dựa vào chính mã được kiểm.
    /// </summary>
    public static Guid EffectiveOf(Guid concurrency, Guid? analysis, Guid? @base) =>
        analysis is Guid token && @base == concurrency ? token : concurrency;

    public Guid Effective => EffectiveOf(Concurrency, Analysis, Base);
}

internal static class Task039Data
{
    public static async Task<StudyTokenRow> TokensAsync(Task031Db database, Guid id)
    {
        await using var db = database.Context();
        var s = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == id);
        return new(s.ConcurrencyToken, s.AnalysisDataToken, s.AnalysisDataTokenBase);
    }
}

/// <summary>
/// T-I1/T-I2 (bất biến A2): tại mỗi SaveChanges, theo từng Study:
/// (a) có thêm/sửa/xóa <see cref="GrrObservation"/>/<see cref="ArrAssessment"/>/<see cref="ArrReference"/>, có thuộc tính
/// <see cref="StudyConfiguration"/> bị sửa hoặc <see cref="AnalysisStudy.Type"/> bị sửa → token phân tích hiệu lực sau ≠ trước
/// <b>và</b> <c>AnalysisDataTokenBase</c> = <c>ConcurrencyToken</c> mới;
/// (b) chỉ có thuộc tính khác của <see cref="AnalysisStudy"/> bị sửa → token phân tích hiệu lực sau = trước.
/// Study thêm mới: <c>AnalysisDataToken</c> có, khác <c>ConcurrencyToken</c>, <c>Base</c> = <c>ConcurrencyToken</c>.
/// </summary>
internal sealed class AnalysisTokenGuard : SaveChangesInterceptor
{
    public int AnalysisDataChanges { get; private set; }
    public int RowOnlyChanges { get; private set; }
    public int Saves { get; private set; }
    public List<string> Violations { get; } = [];

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Inspect(eventData.Context!.ChangeTracker);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Inspect(eventData.Context!.ChangeTracker);
        return result;
    }

    private void Inspect(ChangeTracker tracker)
    {
        Saves++;
        tracker.DetectChanges();
        var dataChanged = new HashSet<Guid>();
        foreach (var entry in tracker.Entries().Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            Guid? studyOf = entry.Entity switch
            {
                GrrObservation o => o.StudyId,
                ArrAssessment a => a.StudyId,
                ArrReference r => r.StudyId,
                StudyConfiguration c when entry.State != EntityState.Modified || entry.Properties.Any(p => p.IsModified) => c.StudyId,
                AnalysisStudy s when entry.State == EntityState.Modified && entry.Property(nameof(AnalysisStudy.Type)).IsModified &&
                    !Equals(entry.Property(nameof(AnalysisStudy.Type)).OriginalValue, entry.Property(nameof(AnalysisStudy.Type)).CurrentValue) => s.Id,
                _ => null
            };
            if (studyOf is Guid g) dataChanged.Add(g);
        }

        var studies = tracker.Entries<AnalysisStudy>().ToDictionary(x => x.Entity.Id);
        foreach (var id in dataChanged)
        {
            if (!studies.TryGetValue(id, out var study) || study.State is not (EntityState.Added or EntityState.Modified))
            {
                Violations.Add($"Study {id}: dữ liệu phân tích đổi nhưng Study không được ghi trong cùng lần SaveChanges.");
                continue;
            }
            AnalysisDataChanges++;
            if (study.State == EntityState.Added) continue;
            var (before, after) = EffectiveBeforeAfter(study);
            if (before == after) Violations.Add($"Study {id}: dữ liệu phân tích đổi nhưng token phân tích hiệu lực không đổi.");
            if (study.Entity.AnalysisDataTokenBase != study.Entity.ConcurrencyToken)
                Violations.Add($"Study {id}: AnalysisDataTokenBase khác ConcurrencyToken mới.");
            if (study.Property(x => x.ConcurrencyToken).OriginalValue == study.Entity.ConcurrencyToken)
                Violations.Add($"Study {id}: dữ liệu phân tích đổi nhưng ConcurrencyToken không đổi (bất biến A).");
        }

        foreach (var (id, study) in studies)
        {
            if (study.State == EntityState.Added)
            {
                var s = study.Entity;
                if (s.AnalysisDataToken is not Guid token || token == s.ConcurrencyToken || s.AnalysisDataTokenBase != s.ConcurrencyToken)
                    Violations.Add($"Study {id}: Study mới không có token phân tích riêng (InitializeNew).");
                continue;
            }
            if (study.State != EntityState.Modified || dataChanged.Contains(id)) continue;
            RowOnlyChanges++;
            var (before, after) = EffectiveBeforeAfter(study);
            if (before != after) Violations.Add($"Study {id}: chỉ trường ngoài dữ liệu phân tích đổi nhưng token phân tích hiệu lực đổi.");
        }
    }

    private static (Guid Before, Guid After) EffectiveBeforeAfter(EntityEntry<AnalysisStudy> study)
    {
        var c = study.Property(x => x.ConcurrencyToken);
        var a = study.Property(x => x.AnalysisDataToken);
        var b = study.Property(x => x.AnalysisDataTokenBase);
        return (StudyTokenRow.EffectiveOf(c.OriginalValue, a.OriginalValue, b.OriginalValue),
            StudyTokenRow.EffectiveOf(c.CurrentValue, a.CurrentValue, b.CurrentValue));
    }
}
