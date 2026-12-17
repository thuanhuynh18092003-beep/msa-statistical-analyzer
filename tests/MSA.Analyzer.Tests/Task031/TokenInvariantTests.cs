using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Tests.Task031;

/// <summary>
/// TASK-031 (ADR-003 §4.1 điều kiện tiên quyết, §9 mục 4): <b>mọi</b> đường ghi dữ liệu đầu vào của phân tích
/// (số đo GR&amp;R, đánh giá/chuẩn AR&amp;R, cấu hình, trạng thái lưu trữ) đổi <c>ConcurrencyToken</c> của Study trong cùng
/// lần ghi. Pha ghi của phân tích dựa vào bất biến này để biết dữ liệu không đổi kể từ pha đọc.
/// </summary>
public sealed class TokenInvariantTests
{
    /// <summary>
    /// Kiểm tại mỗi SaveChanges: có thay đổi dữ liệu đầu vào của Study nào thì Study đó phải được thêm mới hoặc có token mới
    /// trong cùng lần ghi (cùng giao dịch).
    /// </summary>
    private sealed class TokenInvariantGuard : SaveChangesInterceptor
    {
        public int InputChanges { get; private set; }
        public List<string> Violations { get; } = [];

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var tracker = eventData.Context!.ChangeTracker;
            tracker.DetectChanges();
            var changed = new List<Guid>();
            foreach (var entry in tracker.Entries().Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                Guid? studyOf = entry.Entity switch
                {
                    GrrObservation o => o.StudyId,
                    ArrAssessment a => a.StudyId,
                    ArrReference r => r.StudyId,
                    StudyConfiguration c => c.StudyId,
                    AnalysisStudy s when entry.State == EntityState.Modified &&
                        entry.Property(nameof(AnalysisStudy.IsArchived)).IsModified => s.Id,
                    _ => null
                };
                if (studyOf is Guid g && !changed.Contains(g)) changed.Add(g);
            }
            foreach (var studyId in changed)
            {
                InputChanges++;
                var study = tracker.Entries<AnalysisStudy>().SingleOrDefault(x => x.Entity.Id == studyId);
                var renewed = study is not null && (study.State == EntityState.Added ||
                    (study.State == EntityState.Modified && study.Property(x => x.ConcurrencyToken).IsModified &&
                     study.Property(x => x.ConcurrencyToken).OriginalValue != study.Entity.ConcurrencyToken));
                if (!renewed) Violations.Add($"Study {studyId}: dữ liệu đầu vào đổi nhưng ConcurrencyToken không đổi trong cùng lần ghi.");
            }
            return ValueTask.FromResult(result);
        }
    }

    public enum InputWrite
    {
        GrrSaveChange, GrrSaveAddAndClear, ArrSave, ArrImport, StudyUpdateConfiguration, StudyUpdateDescriptionOnly, StudyArchive
    }

    [Theory]
    [InlineData(InputWrite.GrrSaveChange)]
    [InlineData(InputWrite.GrrSaveAddAndClear)]
    [InlineData(InputWrite.ArrSave)]
    [InlineData(InputWrite.ArrImport)]
    [InlineData(InputWrite.StudyUpdateConfiguration)]
    [InlineData(InputWrite.StudyUpdateDescriptionOnly)]
    [InlineData(InputWrite.StudyArchive)]
    public async Task EveryInputWritePath_RenewsConcurrencyToken_InSameSave(InputWrite path)
    {
        await using var database = await Task031Db.CreateAsync();
        var arr = path is InputWrite.ArrSave or InputWrite.ArrImport;
        var (id, token, version) = arr ? await database.SeedArrAsync("T031-INV") : await database.SeedGrrAsync("T031-INV");
        var guard = new TokenInvariantGuard();
        await using (var db = database.Context(guard))
        {
            switch (path)
            {
                case InputWrite.GrrSaveChange:
                {
                    var service = new GrrWorksheetService(db);
                    var rows = (await service.LoadAsync(id)).Rows;
                    rows[3] = rows[3] with { Measurement = 9.5m };
                    await service.SaveAsync(id, token, rows);
                    break;
                }
                case InputWrite.GrrSaveAddAndClear:
                {
                    var service = new GrrWorksheetService(db);
                    var rows = (await service.LoadAsync(id)).Rows;
                    rows[0] = rows[0] with { Measurement = null };
                    await service.SaveAsync(id, token, rows);
                    var current = (await service.LoadAsync(id)).Study.ConcurrencyToken;
                    Assert.NotEqual(token, current);
                    rows[0] = rows[0] with { Measurement = 1m };
                    await service.SaveAsync(id, current, rows);
                    break;
                }
                case InputWrite.ArrSave:
                    await new ArrWorksheetService(db).SaveAsync(id, 1, token, Task031Db.ArrFields(4, (p, a, t) => a == 2), default);
                    break;
                case InputWrite.ArrImport:
                    await new ArrWorksheetService(db).ImportAsync(id, token, new ArrFileData(
                        [new ArrFileRow(2, new ArrFileKey(1, 1, 1), false), new ArrFileRow(3, new ArrFileKey(2), true)], []),
                        overwrite: true, default);
                    break;
                case InputWrite.StudyUpdateConfiguration:
                    await new StudyService(db).UpdateAsync(id, Task031Db.GrrRequest("T031-INV", 1, 20), token);
                    break;
                case InputWrite.StudyUpdateDescriptionOnly:
                {
                    var request = Task031Db.GrrRequest("T031-INV");
                    request.Description = "Mô tả mới";
                    await new StudyService(db).UpdateAsync(id, request, token);
                    break;
                }
                case InputWrite.StudyArchive:
                    await new StudyService(db).ArchiveAsync(id, token);
                    break;
            }
        }

        Assert.Empty(guard.Violations);
        if (path != InputWrite.StudyUpdateDescriptionOnly) Assert.True(guard.InputChanges > 0);
        var after = await database.StudyAsync(id);
        Assert.NotEqual(token, after.Token);
        var dataWrite = path is InputWrite.GrrSaveChange or InputWrite.GrrSaveAddAndClear or InputWrite.ArrSave or InputWrite.ArrImport;
        if (dataWrite) Assert.True(after.Version > version);
        else Assert.Equal(version, after.Version);
    }

    [Fact]
    public async Task CreateAndDuplicate_IssueFreshTokens()
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, token, _) = await database.SeedGrrAsync("T031-INV");
        var guard = new TokenInvariantGuard();
        await using var db = database.Context(guard);
        var copy = await new StudyService(db).DuplicateAsync(id);
        var other = await new StudyService(db).CreateAsync(Task031Db.GrrRequest("T031-INV-2"));
        Assert.Empty(guard.Violations);
        var tokens = new[] { token, (await database.StudyAsync(copy)).Token, (await database.StudyAsync(other)).Token };
        Assert.Equal(3, tokens.Distinct().Count());
        Assert.DoesNotContain(Guid.Empty, tokens);
    }

    [Fact]
    public async Task Guard_DetectsInputWriteWithoutTokenRenewal()
    {
        // Tự kiểm của bộ canh: ghi số đo mà không đổi token phải bị phát hiện.
        await using var database = await Task031Db.CreateAsync();
        var (id, _, _) = await database.SeedGrrAsync("T031-INV");
        var guard = new TokenInvariantGuard();
        await using var db = database.Context(guard);
        var row = await db.GrrObservations.FirstAsync(x => x.StudyId == id);
        row.Measurement = 42m;
        await db.SaveChangesAsync();
        Assert.Single(guard.Violations);
    }

    /// <summary>
    /// Dây báo cho đường ghi mới: mọi chỗ trong <c>src</c> thêm/sửa/xóa dữ liệu đầu vào (số đo, đánh giá, chuẩn, cấu hình, Study)
    /// hoặc chạy SQL ghi trực tiếp phải nằm trong danh mục đã được test bất biến ở trên bao phủ. Thêm đường ghi mới thì test này
    /// FAIL: bổ sung ca vào <see cref="EveryInputWritePath_RenewsConcurrencyToken_InSameSave"/> rồi mới cập nhật danh mục.
    /// </summary>
    [Fact]
    public void InputWriteSites_InSource_MatchReviewedCatalog()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "MSA.StatisticalAnalyzer.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var pattern = new Regex(
            @"\b(GrrObservations|ArrAssessments|ArrReferences|StudyConfigurations|AnalysisStudies)\s*\.\s*(Add|AddRange|Update|UpdateRange|Remove|RemoveRange|Attach|AttachRange)\b" +
            @"|ExecuteSql[A-Za-z]*|\.ExecuteUpdate[A-Za-z]*|\.ExecuteDelete[A-Za-z]*|\.(Measurement|IsAccepted|IsArchived)\s*=[^=>]|\bApplyConfiguration\(",
            RegexOptions.CultureInvariant);
        var src = Path.Combine(root.FullName, "src");
        var found = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"[\\/](bin|obj|Migrations)[\\/]"))
            .Select(f => (File: Path.GetRelativePath(src, f).Replace('\\', '/'), Count: pattern.Matches(File.ReadAllText(f)).Count))
            .Where(x => x.Count > 0).OrderBy(x => x.File, StringComparer.Ordinal)
            .ToDictionary(x => x.File, x => x.Count);
        var catalog = new Dictionary<string, int>
        {
            // ArrWorksheetService.ImportAsync -> CommitChangesAsync (đổi token) — ca ArrImport.
            ["MSA.Analyzer.Infrastructure/Services/ArrWorksheetFiles.cs"] = 4,
            // ArrWorksheetService.SaveAsync -> CommitChangesAsync (đổi token) — ca ArrSave.
            ["MSA.Analyzer.Infrastructure/Services/ArrWorksheetService.cs"] = 6,
            // GrrWorksheetService.SaveAsync (đổi token) — ca GrrSaveChange, GrrSaveAddAndClear.
            ["MSA.Analyzer.Infrastructure/Services/GrrWorksheetService.cs"] = 3,
            // StudyService Create/Duplicate (token mới), UpdateAsync (ApplyConfiguration + đổi token), ArchiveAsync (đổi token).
            ["MSA.Analyzer.Infrastructure/Services/StudyService.cs"] = 6,
        };
        Assert.Equal(catalog, found);
    }
}
