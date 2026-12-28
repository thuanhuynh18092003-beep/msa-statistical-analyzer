using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task031;

namespace MSA.Analyzer.Tests.Task039;

/// <summary>
/// TASK-039 mục 1, AC1-8 (T-I1, T-I2, T-W2): bất biến A2 — token dữ liệu phân tích đổi khi và chỉ khi số đo, đánh giá/chuẩn, thuộc tính
/// <c>StudyConfiguration</c> hoặc <c>Type</c> đổi; mọi phép gán token chỉ nằm trong <c>StudyTokens</c>. Bất biến A (ConcurrencyToken đổi ở mọi
/// lần ghi) giữ nguyên ở <see cref="TokenInvariantTests"/> (không sửa).
/// </summary>
public sealed class AnalysisTokenInvariantTests
{
    public enum WritePath
    {
        GrrSaveChange, GrrSaveAddAndClear, GrrSaveNoChange, GrrImportChange, GrrImportNoChange,
        ArrSaveChange, ArrSaveNoChange, ArrImportChange, ArrImportNoChange,
        EditParts, EditAppraisers, EditTrials, EditUnit, EditMethod, EditLsl, EditUsl, EditType, ArrEditTrials,
        EditCode, EditName, EditModelCode, EditProcessCode, EditProcessName, EditDescription,
        Archive, Create, Duplicate, AnalyzeGrr, AnalyzeArr, ReportIssue, RecomputeStatus
    }

    /// <summary>Đường ghi đổi dữ liệu phân tích (token phân tích phải đổi). Các đường còn lại giữ token phân tích.</summary>
    private static bool ChangesAnalysisData(WritePath path) => path is WritePath.GrrSaveChange or WritePath.GrrSaveAddAndClear
        or WritePath.GrrImportChange or WritePath.ArrSaveChange or WritePath.ArrImportChange or WritePath.EditParts or WritePath.EditAppraisers
        or WritePath.EditTrials or WritePath.EditUnit or WritePath.EditMethod or WritePath.EditLsl or WritePath.EditUsl or WritePath.EditType
        or WritePath.ArrEditTrials;

    private static bool IsArr(WritePath path) => path is WritePath.ArrSaveChange or WritePath.ArrSaveNoChange or WritePath.ArrImportChange
        or WritePath.ArrImportNoChange or WritePath.ArrEditTrials or WritePath.AnalyzeArr;

    /// <summary>Đường ghi chỉ đổi ConcurrencyToken (bất biến A) mà không đổi token phân tích.</summary>
    private static bool RenewsRowOnly(WritePath path) => path is WritePath.EditCode or WritePath.EditName or WritePath.EditModelCode
        or WritePath.EditProcessCode or WritePath.EditProcessName or WritePath.EditDescription or WritePath.Archive;

    public static TheoryData<WritePath> Paths() => new(Enum.GetValues<WritePath>());

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task EveryWritePath_RenewsAnalysisToken_OnlyWhenAnalysisInputsChange(WritePath path)
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, token, _) = IsArr(path) ? await database.SeedArrAsync("T039-INV") : await database.SeedGrrAsync("T039-INV");
        Guid run = Guid.Empty;
        if (path == WritePath.RecomputeStatus)
        {
            // Dữ liệu trước DEV-FIX-027A: cờ lỗi thời bật, chưa có run (kết nối ngoài, không qua dịch vụ).
            await using var pre = database.Context();
            await pre.InWriteTransactionAsync(() => pre.AnalysisStudies.Where(x => x.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.AnalysisOutdated, true).SetProperty(x => x.Status, StudyStatus.Draft)));
        }
        if (path == WritePath.ReportIssue)
        {
            await using var pre = database.Context();
            run = await new GrrWorksheetService(pre).AnalyzeAsync(id, token, (await database.StudyAsync(id)).Version, default);
        }
        var before = await Task039Data.TokensAsync(database, id);
        var guard = new AnalysisTokenGuard();
        await using (var db = database.Context(guard))
            await RunAsync(db, path, id, token, run);

        Assert.Empty(guard.Violations);
        Assert.True(guard.Saves > 0);
        var after = await Task039Data.TokensAsync(database, id);
        if (ChangesAnalysisData(path))
        {
            Assert.True(guard.AnalysisDataChanges > 0);
            Assert.NotEqual(before.Effective, after.Effective);
            Assert.NotEqual(before.Concurrency, after.Concurrency);
            Assert.Equal(after.Concurrency, after.Base);
        }
        else
        {
            // Tạo/Nhân bản: Study mới (kèm cấu hình mới) được bộ canh đếm và kiểm riêng; Study đã có không đổi dữ liệu phân tích.
            if (path is not (WritePath.Create or WritePath.Duplicate)) Assert.Equal(0, guard.AnalysisDataChanges);
            Assert.Equal(before.Effective, after.Effective);
            // Bất biến A: sửa mô tả, lưu trữ vẫn đổi ConcurrencyToken; lưu không ô nào đổi, phân tích, phát hành thì giữ.
            if (RenewsRowOnly(path)) Assert.NotEqual(before.Concurrency, after.Concurrency);
            else Assert.Equal(before.Concurrency, after.Concurrency);
        }
    }

    private static async Task RunAsync(AnalyzerDbContext db, WritePath path, Guid id, Guid token, Guid run)
    {
        var grr = new GrrWorksheetService(db);
        var arr = new ArrWorksheetService(db);
        var studies = new StudyService(db);
        StudySaveRequest Edit(Action<StudySaveRequest> change)
        {
            var request = Task031Db.GrrRequest("T039-INV");
            change(request);
            return request;
        }
        switch (path)
        {
            case WritePath.GrrSaveChange:
            {
                var rows = (await grr.LoadAsync(id)).Rows;
                rows[3] = rows[3] with { Measurement = 9.5m };
                await grr.SaveAsync(id, token, rows);
                break;
            }
            case WritePath.GrrSaveAddAndClear:
            {
                var rows = (await grr.LoadAsync(id)).Rows;
                rows[0] = rows[0] with { Measurement = null };
                var current = await grr.SaveAsync(id, token, rows);
                rows[0] = rows[0] with { Measurement = 1m };
                await grr.SaveAsync(id, current, rows);
                break;
            }
            case WritePath.GrrSaveNoChange:
                await grr.SaveAsync(id, token, (await grr.LoadAsync(id)).Rows);
                break;
            case WritePath.GrrImportChange:
            {
                var rows = (await grr.LoadAsync(id)).Rows;
                rows[1] = rows[1] with { Measurement = 7.5m };
                await grr.ImportAsync(id, token, rows, "csv", rows.Count, overwrite: true);
                break;
            }
            case WritePath.GrrImportNoChange:
            {
                var rows = (await grr.LoadAsync(id)).Rows;
                await grr.ImportAsync(id, token, rows, "csv", rows.Count, overwrite: true);
                break;
            }
            case WritePath.ArrSaveChange:
                await arr.SaveAsync(id, 1, token, Task031Db.ArrFields(4, (p, a, t) => a == 2), default);
                break;
            case WritePath.ArrSaveNoChange:
                await arr.SaveAsync(id, 1, token, Task031Db.ArrFields(4), default);
                break;
            case WritePath.ArrImportChange:
                await arr.ImportAsync(id, token, new ArrFileData(
                    [new ArrFileRow(2, new ArrFileKey(1, 1, 1), false), new ArrFileRow(3, new ArrFileKey(2), true)], []), overwrite: true, default);
                break;
            case WritePath.ArrImportNoChange:
                // Giá trị trùng giá trị đã lưu (chi tiết 1: OK; chuẩn chi tiết 2: NG).
                await arr.ImportAsync(id, token, new ArrFileData(
                    [new ArrFileRow(2, new ArrFileKey(1, 1, 1), true), new ArrFileRow(3, new ArrFileKey(2), false)], []), overwrite: true, default);
                break;
            case WritePath.EditParts: await studies.UpdateAsync(id, Edit(r => r.NumberOfParts = 3), token); break;
            case WritePath.EditAppraisers: await studies.UpdateAsync(id, Edit(r => r.NumberOfAppraisers = 3), token); break;
            case WritePath.EditTrials: await studies.UpdateAsync(id, Edit(r => r.NumberOfTrials = 3), token); break;
            case WritePath.EditUnit: await studies.UpdateAsync(id, Edit(r => r.MeasurementUnit = "µm"), token); break;
            case WritePath.EditMethod: await studies.UpdateAsync(id, Edit(r => r.AnalysisMethod = AnalysisMethodCatalog.BalancedCrossedAnova), token); break;
            case WritePath.EditLsl: await studies.UpdateAsync(id, Edit(r => r.LowerSpecificationLimit = 1), token); break;
            case WritePath.EditUsl: await studies.UpdateAsync(id, Edit(r => r.UpperSpecificationLimit = 20), token); break;
            case WritePath.EditType:
                await studies.UpdateAsync(id, Edit(r => { r.Type = StudyType.Arr; r.AnalysisMethod = AnalysisMethodCatalog.AttributeAgreement;
                    r.LowerSpecificationLimit = null; r.UpperSpecificationLimit = null; }), token);
                break;
            case WritePath.ArrEditTrials:
            {
                var request = Task031Db.ArrRequest("T039-INV");
                request.NumberOfTrials = 3;
                await studies.UpdateAsync(id, request, token);
                break;
            }
            case WritePath.EditCode: await studies.UpdateAsync(id, Edit(r => r.Code = "T039-INV-MOI"), token); break;
            case WritePath.EditName: await studies.UpdateAsync(id, Edit(r => r.Name = "Tên nội bộ mới"), token); break;
            case WritePath.EditModelCode: await studies.UpdateAsync(id, Edit(r => r.ModelCode = "T039-MOI"), token); break;
            case WritePath.EditProcessCode: await studies.UpdateAsync(id, Edit(r => r.ProcessCode = "OP-039-MOI"), token); break;
            case WritePath.EditProcessName: await studies.UpdateAsync(id, Edit(r => r.ProcessName = "Công đoạn mới"), token); break;
            case WritePath.EditDescription: await studies.UpdateAsync(id, Edit(r => r.Description = "Mô tả mới"), token); break;
            case WritePath.Archive: await studies.ArchiveAsync(id, token); break;
            case WritePath.Create: await studies.CreateAsync(Task031Db.GrrRequest("T039-INV-NEW")); break;
            case WritePath.Duplicate: await studies.DuplicateAsync(id); break;
            case WritePath.AnalyzeGrr:
                await grr.AnalyzeAsync(id, token, (await grr.GetReadinessAsync(id)).DatasetVersion, default);
                break;
            case WritePath.AnalyzeArr:
            {
                var study = (await arr.LoadAsync(id, 1, default)).Study;
                await new ArrAnalysisService(db, arr, new AttributeAgreementCalculator()).AnalyzeAsync(id, token, study.DatasetVersion, default);
                break;
            }
            case WritePath.ReportIssue:
                Assert.NotNull(await Task026Data.Service(db, new DelegateRenderer()).IssueAsync("grr", id, run, "xlsx", default));
                break;
            case WritePath.RecomputeStatus:
                Assert.Equal(1, (await new StudyStatusRecomputeService(db).ApplyAsync()).Changed);
                break;
        }
    }

    [Fact]
    public async Task CreateAndDuplicate_IssueDistinctAnalysisTokens_NotCopiedFromSource()
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, _, _) = await database.SeedGrrAsync("T039-NEW");
        await using var db = database.Context(new AnalysisTokenGuard());
        var copy = await new StudyService(db).DuplicateAsync(id);
        var source = await Task039Data.TokensAsync(database, id);
        var copied = await Task039Data.TokensAsync(database, copy);
        Assert.NotNull(copied.Analysis);
        Assert.NotEqual(copied.Concurrency, copied.Analysis);
        Assert.Equal(copied.Concurrency, copied.Base);
        Assert.NotEqual(source.Effective, copied.Effective);
        Assert.NotEqual(source.Concurrency, copied.Concurrency);
    }

    [Fact]
    public async Task Guard_DetectsMissingAnalysisTokenRenewal()
    {
        // T-I2: tự kiểm của bộ canh — sửa số đo và chỉ đổi ConcurrencyToken (như bản cũ) phải bị báo.
        await using var database = await Task031Db.CreateAsync();
        var (id, _, _) = await database.SeedGrrAsync("T039-I2");
        // (1) Đường ghi dùng nhầm RenewRowOnly: ConcurrencyToken mới, Base theo, token phân tích giữ nguyên.
        var guard = new AnalysisTokenGuard();
        await using (var db = database.Context(guard))
        {
            var row = await db.GrrObservations.FirstAsync(x => x.StudyId == id);
            row.Measurement = 42m;
            var study = await db.AnalysisStudies.SingleAsync(x => x.Id == id);
            study.ConcurrencyToken = Guid.NewGuid();
            study.AnalysisDataTokenBase = study.ConcurrencyToken;
            await db.SaveChangesAsync();
        }
        Assert.Contains(guard.Violations, v => v.Contains("token phân tích hiệu lực không đổi", StringComparison.Ordinal));

        // (2) Ghi kiểu bản cũ: chỉ đổi ConcurrencyToken (token hiệu lực tự quay về ConcurrencyToken, nhưng Base lệch bị báo).
        var old = new AnalysisTokenGuard();
        await using (var db = database.Context(old))
        {
            var row = await db.GrrObservations.FirstAsync(x => x.StudyId == id);
            row.Measurement = 43m;
            var study = await db.AnalysisStudies.SingleAsync(x => x.Id == id);
            study.ConcurrencyToken = Guid.NewGuid();
            await db.SaveChangesAsync();
        }
        Assert.Contains(old.Violations, v => v.Contains("AnalysisDataTokenBase khác ConcurrencyToken mới", StringComparison.Ordinal));

        // (3) Sửa số đo mà không ghi Study.
        var none = new AnalysisTokenGuard();
        await using (var db = database.Context(none))
        {
            var row = await db.GrrObservations.FirstAsync(x => x.StudyId == id);
            row.Measurement = 44m;
            await db.SaveChangesAsync();
        }
        Assert.Contains(none.Violations, v => v.Contains("Study không được ghi", StringComparison.Ordinal));

        // Ngược lại: đổi token phân tích khi chỉ sửa mô tả cũng bị báo.
        var reverse = new AnalysisTokenGuard();
        await using (var db = database.Context(reverse))
        {
            var study = await db.AnalysisStudies.SingleAsync(x => x.Id == id);
            study.Description = "Chỉ mô tả";
            study.AnalysisDataToken = Guid.NewGuid();
            study.AnalysisDataTokenBase = study.ConcurrencyToken;
            await db.SaveChangesAsync();
        }
        Assert.Contains(reverse.Violations, v => v.Contains("chỉ trường ngoài dữ liệu phân tích", StringComparison.Ordinal));
    }

    private static string Root()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "MSA.StatisticalAnalyzer.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        return root.FullName;
    }

    /// <summary>Mã nguồn Infrastructure (trừ Migrations, bin, obj), bỏ chú thích <c>//</c>.</summary>
    private static Dictionary<string, string> InfrastructureSource()
    {
        var src = Path.Combine(Root(), "src", "MSA.Analyzer.Infrastructure");
        return Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"[\\/](bin|obj|Migrations)[\\/]"))
            .ToDictionary(f => Path.GetRelativePath(src, f).Replace('\\', '/'),
                f => string.Join('\n', File.ReadAllLines(f).Select(l => Regex.Replace(l, @"//.*$", ""))));
    }

    /// <summary>
    /// T-W2 (dây báo): mọi phép gán <c>ConcurrencyToken</c>, <c>AnalysisDataToken</c>, <c>AnalysisDataTokenBase</c> của thực thể trong
    /// Infrastructure chỉ nằm trong <c>StudyTokens.cs</c>; không có phép so <c>SnapshotToken</c> với <c>ConcurrencyToken</c> trực tiếp; mọi phép so
    /// hiện hành/lịch sử đi qua <c>StudyTokens.IsHistorical</c> với token hiệu lực; run mới lưu <c>SnapshotToken = snapshot</c> (token hiệu lực pha 1).
    /// Thuộc tính <c>ConcurrencyToken</c> của PageModel ở Web (giá trị form) không thuộc phạm vi quét.
    /// </summary>
    [Fact]
    public void TokenAssignments_OnlyInStudyTokens()
    {
        var source = InfrastructureSource();
        Assert.Contains("Services/StudyTokens.cs", source.Keys);
        var assignment = new Regex(@"\b(ConcurrencyToken|AnalysisDataToken|AnalysisDataTokenBase)\s*=(?![=>])", RegexOptions.CultureInvariant);
        var assignments = source.Where(x => x.Key != "Services/StudyTokens.cs")
            .SelectMany(x => assignment.Matches(x.Value).Select(m => $"{x.Key}: {m.Value}")).ToList();
        Assert.Empty(assignments);
        Assert.True(assignment.Matches(source["Services/StudyTokens.cs"]).Count >= 9);

        // Không so SnapshotToken với ConcurrencyToken trực tiếp (kể cả qua biến trung gian trên cùng dòng).
        Assert.Empty(source.SelectMany(x => x.Value.Split('\n').Where(l => l.Contains("SnapshotToken") && l.Contains("ConcurrencyToken"))
            .Select(l => $"{x.Key}: {l.Trim()}")));
        // Không có phép so "khác" trên SnapshotToken ngoài StudyTokens.IsHistorical.
        Assert.Empty(source.Where(x => x.Key != "Services/StudyTokens.cs")
            .SelectMany(x => Regex.Matches(x.Value, @"SnapshotToken\s*!=|!=\s*[\w.]*SnapshotToken").Select(m => $"{x.Key}: {m.Value}")));
        // Phép so bằng: chỉ trong hai hàm tìm run cùng snapshot, với tham số snapshot.
        var equalities = source.SelectMany(x => Regex.Matches(x.Value, @"SnapshotToken\s*==\s*(\w+)").Select(m => (x.Key, m.Groups[1].Value))).ToList();
        Assert.Equal([("Services/ArrAnalysisService.cs", "snapshot"), ("Services/GrrWorksheetService.cs", "snapshot")],
            equalities.OrderBy(x => x.Key, StringComparer.Ordinal).ToList());
        // Run mới: SnapshotToken = snapshot.
        var stores = source.SelectMany(x => Regex.Matches(x.Value, @"SnapshotToken\s*=\s*(\w+)\s*,").Select(m => (x.Key, m.Groups[1].Value))).ToList();
        Assert.Equal([("Services/ArrAnalysisService.cs", "snapshot"), ("Services/GrrWorksheetService.cs", "snapshot")],
            stores.OrderBy(x => x.Key, StringComparer.Ordinal).ToList());
        // Bốn nơi đọc hiện hành/lịch sử (§1.1) dùng StudyTokens.IsHistorical.
        var readers = source.SelectMany(x => Regex.Matches(x.Value, @"StudyTokens\.IsHistorical\(").Select(_ => x.Key))
            .GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(new Dictionary<string, int>
        {
            ["Services/ArrAnalysisService.cs"] = 1, ["Services/GrrWorksheetService.cs"] = 2, ["Services/ReportVersionService.cs"] = 1,
            ["Qr/LabelLookupService.cs"] = 1 // TASK-046: trạng thái "Kết quả lịch sử" của trang tra cứu tem
        }, readers);
    }

    /// <summary>
    /// T-W2 bổ sung: mỗi đường ghi ở §1.6 gọi đúng một hàm <c>StudyTokens</c>. Danh mục số lần gọi theo tệp; thêm đường ghi mới thì test FAIL:
    /// chọn <c>RenewAnalysisData</c> hoặc <c>RenewRowOnly</c>, thêm ca vào <see cref="EveryWritePath_RenewsAnalysisToken_OnlyWhenAnalysisInputsChange"/>.
    /// </summary>
    [Fact]
    public void StudyTokensCallSites_MatchReviewedCatalog()
    {
        var calls = InfrastructureSource().Where(x => x.Key != "Services/StudyTokens.cs")
            .SelectMany(x => Regex.Matches(x.Value, @"StudyTokens\.(InitializeNew|RenewAnalysisData|RenewRowOnly)\(").Select(m => $"{x.Key}:{m.Groups[1].Value}"))
            .GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(new Dictionary<string, int>
        {
            // Lưu/nhập AR&R có ô đổi (CommitChangesAsync).
            ["Services/ArrWorksheetService.cs:RenewAnalysisData"] = 1,
            // Lưu/nhập GR&R có ô đổi.
            ["Services/GrrWorksheetService.cs:RenewAnalysisData"] = 1,
            // Tạo, Nhân bản.
            ["Services/StudyService.cs:InitializeNew"] = 2,
            // Sửa cấu hình/loại.
            ["Services/StudyService.cs:RenewAnalysisData"] = 1,
            // Sửa chỉ mô tả, Lưu trữ (D3).
            ["Services/StudyService.cs:RenewRowOnly"] = 2,
        }, calls);
    }
}
