using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Infrastructure.DependencyInjection;
using MSA.Analyzer.Tests.Task031;

namespace MSA.Analyzer.Tests.DevFix031a;

/// <summary>
/// DEV-FIX-031A, ADR-003 §9.12: "mọi đường ghi đi qua cổng". (b) Bộ canh lệnh ghi bắt ghi ngoài cổng (SQL thô, cập nhật hàng loạt,
/// ghi trong giao dịch đọc trì hoãn); (c) dây báo tĩnh các lời gọi ghi trong <c>src</c>; (d) mọi kiểu <see cref="DbContext"/> có interceptor.
/// </summary>
public sealed class WriteGuardTests
{
    private static async Task<Guid> SeedAsync(GateDb database)
    {
        await using var context = database.Context();
        return await new MSA.Analyzer.Infrastructure.Services.StudyService(context).CreateAsync(Task031Db.GrrRequest("WG-GUARD"));
    }

    private static async Task<string?> DescriptionAsync(GateDb database, Guid id)
    {
        await using var context = database.Context();
        return await context.AnalysisStudies.Where(x => x.Id == id).Select(x => x.Description).SingleAsync();
    }

    [Fact]
    public async Task ThrowMode_RawSqlAndBulkUpdateOutsideGate_AreRejected_AndWriteNothing()
    {
        await using var database = await GateDb.CreateAsync();
        var id = await SeedAsync(database);
        await using var context = database.Context();
        var raw = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            context.Database.ExecuteSqlInterpolatedAsync($"UPDATE AnalysisStudies SET Description = {"raw"} WHERE Id = {id}"));
        Assert.StartsWith(SqliteWriteGuardInterceptor.ViolationMessage, raw.Message);
        var bulk = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            context.AnalysisStudies.Where(x => x.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Description, "bulk")));
        Assert.StartsWith(SqliteWriteGuardInterceptor.ViolationMessage, bulk.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => context.AnalysisStudies.Where(x => x.Id == Guid.Empty).ExecuteDeleteAsync());
        Assert.Null(await DescriptionAsync(database, id));
        Assert.Equal(3, database.Gate.Snapshot().GuardViolations);
        // Đọc ngoài cổng (kể cả SQL thô chỉ đọc và tên cột chứa "Update") không bị chặn.
        Assert.Single(await context.Database.SqlQueryRaw<int>("SELECT 1 AS \"Value\" FROM \"AnalysisStudies\" WHERE \"UpdatedAtUtc\" IS NOT NULL").ToListAsync());
        // Cùng lệnh trong giao dịch ghi (qua cổng) thì được.
        await context.ExecuteSqlInterpolatedInWriteTransactionAsync($"UPDATE AnalysisStudies SET Description = {"gated"} WHERE Id = {id}");
        Assert.Equal("gated", await DescriptionAsync(database, id));
        Assert.Equal(3, database.Gate.Snapshot().GuardViolations);
    }

    [Fact]
    public async Task ThrowMode_WriteInsideDeferredReadTransaction_IsRejected()
    {
        await using var database = await GateDb.CreateAsync();
        var id = await SeedAsync(database);
        await using var context = database.Context();
        await context.Database.OpenConnectionAsync();
        var connection = (SqliteConnection)context.Database.GetDbConnection();
        await using (var deferred = connection.BeginTransaction(deferred: true))
        await using (await context.Database.UseTransactionAsync(deferred))
        {
            Assert.Equal(1, await context.AnalysisStudies.CountAsync(x => x.Id == id));
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                context.Database.ExecuteSqlInterpolatedAsync($"UPDATE AnalysisStudies SET Description = {"deferred"} WHERE Id = {id}"));
            Assert.StartsWith(SqliteWriteGuardInterceptor.ViolationMessage, error.Message);
        }
        Assert.Null(await DescriptionAsync(database, id));
    }

    [Fact]
    public async Task LogMode_OutsideGateWrite_IsLoggedAsError_AndNotBlocked()
    {
        await using var database = await GateDb.CreateAsync(guardThrows: false);
        var id = await SeedAsync(database);
        await using var context = database.Context();
        Assert.Equal(1, await context.Database.ExecuteSqlInterpolatedAsync($"UPDATE AnalysisStudies SET Description = {"logged"} WHERE Id = {id}"));
        Assert.Equal("logged", await DescriptionAsync(database, id));
        Assert.Equal(1, database.Gate.Snapshot().GuardViolations);
        var error = Assert.Single(database.Logs.Entries, e => e.Level == LogLevel.Error);
        Assert.Contains(SqliteWriteGuardInterceptor.ViolationMessage, error.Message);
        Assert.Contains("UPDATE AnalysisStudies", error.Message);
        Assert.Contains(nameof(LogMode_OutsideGateWrite_IsLoggedAsError_AndNotBlocked), error.Message);
    }

    [Theory]
    [InlineData("INSERT INTO t VALUES (1)", true)]
    [InlineData("update t set a = 1", true)]
    [InlineData("DELETE FROM t", true)]
    [InlineData("REPLACE INTO t VALUES (1)", true)]
    [InlineData("CREATE TABLE x (a)", true)]
    [InlineData("DROP INDEX i", true)]
    [InlineData("ALTER TABLE t ADD b", true)]
    [InlineData("PRAGMA journal_mode = WAL", true)]
    [InlineData("PRAGMA main.user_version=3", true)]
    [InlineData("VACUUM", true)]
    [InlineData("SELECT 1; DELETE FROM t", true)]
    [InlineData("SELECT \"UpdatedAtUtc\", \"DeletedFlag\" FROM \"AnalysisStudies\"", false)]
    [InlineData("SELECT replace(Code, 'a', 'b') FROM t", false)]
    [InlineData("SELECT 'INSERT INTO t' AS s", false)]
    [InlineData("SELECT 1 -- DELETE FROM t", false)]
    [InlineData("SELECT 1 /* UPDATE t */", false)]
    [InlineData("SELECT [Update] FROM t", false)]
    [InlineData("PRAGMA journal_mode", false)]
    [InlineData("PRAGMA foreign_keys", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsWrite_ClassifiesStatements(string? sql, bool expected) => Assert.Equal(expected, SqliteWriteGuardInterceptor.IsWrite(sql));

    // ---------- §9.12(d): mọi kiểu DbContext có interceptor ----------

    [Fact]
    public void EveryDbContextType_FromDi_HasWriteGateInterceptors()
    {
        var types = new[] { typeof(AnalyzerDbContext).Assembly, typeof(MSA.Analyzer.Web.Hosting.WriteGateBusyHandling).Assembly }
            .SelectMany(a => a.GetTypes()).Where(t => typeof(DbContext).IsAssignableFrom(t) && !t.IsAbstract).ToList();
        Assert.Equal([typeof(AnalyzerDbContext)], types);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AnalyzerDatabase"] = "Data Source=:memory:"
        }).Build();
        var services = new ServiceCollection().AddLogging().AddAnalyzerInfrastructure(configuration, "Production").BuildServiceProvider();
        using var scope = services.CreateScope();
        foreach (var type in types)
        {
            var context = (DbContext)scope.ServiceProvider.GetRequiredService(type);
            AssertGated(context);
            Assert.Same(services.GetRequiredService<SqliteWriteGateSetup>().Gate,
                context.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()!.Interceptors!.OfType<SqliteWriteGateInterceptor>().Single());
        }
        // Tạo trực tiếp (công cụ, kiểm thử) cũng có cổng (SqliteWriteGateSetup.Default).
        using var direct = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite("Data Source=:memory:").Options);
        AssertGated(direct);
    }

    private static void AssertGated(DbContext context)
    {
        var interceptors = context.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.Interceptors?.ToList() ?? [];
        Assert.Single(interceptors.OfType<SqliteWriteGateInterceptor>());
        Assert.Single(interceptors.OfType<SqliteWriteGuardInterceptor>());
        Assert.IsType<GatedRelationalTransactionFactory>(context.GetService<Microsoft.EntityFrameworkCore.Storage.IRelationalTransactionFactory>());
        // Cổng tắt (công tắc rollback, kể cả lượt hồi quy Database__WriteGate__Enabled=false): giữ hành vi mặc định của EF.
        var enabled = SqliteWriteGateSetup.OptionsIn(context.GetService<IDbContextOptions>() is DbContextOptions o ? o : throw new InvalidOperationException())!.Enabled;
        Assert.Equal(enabled ? AutoTransactionBehavior.Always : AutoTransactionBehavior.WhenNeeded, context.Database.AutoTransactionBehavior);
    }

    [Fact]
    public void DisabledGate_KeepsDefaultAutoTransactions()
    {
        var setup = new SqliteWriteGateSetup(new SqliteWriteGateOptions { Enabled = false }, null);
        using var context = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite("Data Source=:memory:").UseSqliteWriteGate(setup).Options);
        Assert.Equal(AutoTransactionBehavior.WhenNeeded, context.Database.AutoTransactionBehavior);
    }

    [Fact]
    public void AddAnalyzerInfrastructure_InvalidWriteGateSetting_FailsNamingKey()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AnalyzerDatabase"] = "Data Source=:memory:", [SqliteWriteGateOptions.TimeoutKey] = "0"
        }).Build();
        var error = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddAnalyzerInfrastructure(configuration, "Production"));
        Assert.Contains(SqliteWriteGateOptions.TimeoutKey, error.Message);
    }

    // ---------- §9.12(c): dây báo tĩnh ----------

    private static readonly Regex WriteCall = new(
        @"\bBeginTransaction\(deferred|\bBeginTransaction(Async)?\(|\bBeginWriteTransactionAsync\(|\bSaveChanges(Async)?\(" +
        @"|\bExecuteSql[A-Za-z]*|\bExecuteUpdate[A-Za-z]*|\bExecuteDelete[A-Za-z]*|\bnew SqliteConnection\(|\bUseTransaction(Async)?\(",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Danh mục đã review (ADR-003 §4.5.8(3)): mọi lời gọi mở giao dịch/ghi/kết nối thô trong <c>src</c>, đếm theo tệp và loại.
    /// Thêm đường ghi mới → test này FAIL; phải review (đi qua cổng? giữ cổng ngắn §4.5.5?) rồi mới cập nhật danh mục.
    /// </summary>
    private static readonly Dictionary<string, string> Catalog = new()
    {
        // TASK-035 (review 25/12/2026): sự kiện ngoài giao dịch nghiệp vụ (xuất tệp, đăng nhập, từ chối) — một giao dịch ghi ngắn qua cổng
        // trên DbContext của scope riêng; không lồng trong giao dịch khác (gọi sau khi giao dịch nghiệp vụ, nếu có, đã kết thúc).
        ["MSA.Analyzer.Infrastructure/Auditing/AuditLog.cs"] = "BeginWriteTransactionAsync(×1, SaveChangesAsync(×1",
        // BeginWriteTransactionAsync (đánh dấu luồng → Database.BeginTransactionAsync) và hai override SaveChanges* (đánh dấu luồng).
        ["MSA.Analyzer.Infrastructure/Data/AnalyzerDbContext.cs"] =
            "BeginTransactionAsync(×1, BeginWriteTransactionAsync(×1, SaveChanges(×2, SaveChangesAsync(×2",
        // DEV-FIX-067 (BUG-071, review 27/12/2026): kết nối thô Pooling=false, chỉ PRAGMA journal_mode (đọc; đặt WAL khi khác WAL) — gọi một lần lúc
        // khởi động sau MigrateAsync, trước khi mở cổng HTTP (chưa có yêu cầu nào giữ cổng); không ghi dữ liệu; tiến trình khác giữ khóa → Warning.
        ["MSA.Analyzer.Infrastructure/Data/SqliteJournalMode.cs"] = "new SqliteConnection(×1",
        // Interceptor: BEGIN thật trên SqliteConnection sau khi có cổng (async + nhánh đồng bộ), tài liệu nhắc giao dịch trì hoãn.
        ["MSA.Analyzer.Infrastructure/Data/WriteGate/SqliteWriteGateInterceptor.cs"] =
            "BeginTransaction(×1, BeginTransaction(deferred×1, BeginTransactionAsync(×1",
        // Pha 1 đọc trì hoãn (không qua cổng, chỉ đọc) và pha 3 ghi run (qua cổng).
        ["MSA.Analyzer.Infrastructure/Services/AnalysisTransactions.cs"] =
            "BeginTransaction(deferred×1, BeginWriteTransactionAsync(×1, SaveChangesAsync(×3, UseTransactionAsync(×1",
        // Nhập AR&R (qua cổng), xuất AR&R đọc trì hoãn.
        // TASK-034 (review 21/12/2026): quản trị tài khoản, mỗi thao tác một giao dịch ghi qua cổng (UserManager ghi bằng SaveChangesAsync của
        // AnalyzerDbContext). Ghi của đăng nhập (đếm sai, khóa) đi qua override SaveChangesAsync của AnalyzerDbContext (cổng tự động).
        // TASK-035 (review 25/12/2026): sự kiện kiểm toán quản trị ghi bằng SaveChangesAsync trong chính giao dịch của thao tác.
        ["MSA.Analyzer.Infrastructure/Identity/UserAdministrationService.cs"] = "BeginWriteTransactionAsync(×6, SaveChangesAsync(×1",
        // TASK-044 (review 27/12/2026, ADR-007 §29.1): đề nghị/rút/phê duyệt/từ chối tem QR — pha 1 đọc qua AnalysisTransactions.ReadSnapshotAsync,
        // pha 3 một giao dịch ghi ngắn qua cổng (đọc lại + đếm số tem trong ngày + INSERT); hàm quyết định Core, mã tem, ContentJson dựng trước pha 3.
        // TASK-045 (review 27/12/2026, ADR-007 §29.2): mở/tải tem — pha 1 đọc qua ReadSnapshotAsync, dựng SVG/PDF ngoài giao dịch, pha 3 một giao dịch ghi
        // ngắn qua cổng (đọc lại + đếm lần mở trong 60 phút + INSERT LabelRenderEvents và AuditEvents).
        ["MSA.Analyzer.Infrastructure/Qr/LabelRenderService.cs"] = "BeginWriteTransactionAsync(×1, SaveChangesAsync(×1",
        ["MSA.Analyzer.Infrastructure/Qr/QrApprovalService.cs"] = "BeginWriteTransactionAsync(×1, SaveChangesAsync(×1",
        ["MSA.Analyzer.Infrastructure/Services/ArrWorksheetFiles.cs"] =
            "BeginTransaction(deferred×1, BeginWriteTransactionAsync(×1, UseTransactionAsync(×1",
        // TASK-035: lưu/nhập không đổi ô vẫn ghi đúng một sự kiện (SaveChangesAsync chỉ sự kiện) trong cùng giao dịch qua cổng.
        ["MSA.Analyzer.Infrastructure/Services/ArrWorksheetService.cs"] = "BeginWriteTransactionAsync(×1, SaveChangesAsync(×3",
        ["MSA.Analyzer.Infrastructure/Services/GrrWorksheetService.cs"] = "BeginWriteTransactionAsync(×1, SaveChangesAsync(×3",
        ["MSA.Analyzer.Infrastructure/Services/ReportVersionService.cs"] = "BeginWriteTransactionAsync(×1, SaveChangesAsync(×1",
        ["MSA.Analyzer.Infrastructure/Services/StudyService.cs"] = "BeginWriteTransactionAsync(×4, SaveChangesAsync(×7",
        // TASK-039 mục 2 (review 25/12/2026): lệnh recompute-study-status --apply, một giao dịch ghi qua cổng cho toàn bộ (R2-6);
        // xem trước dùng DbContext chỉ đọc (Mode=ReadOnly) ở tầng Web, không ghi.
        ["MSA.Analyzer.Infrastructure/Services/StudyStatusRecomputeService.cs"] = "BeginWriteTransactionAsync(×1, SaveChangesAsync(×1",
        // TASK-032 /healthz: kết nối thô Mode=ReadOnly, Pooling=false, chỉ SELECT sqlite_master — không ghi, không cần cổng (review 21/12/2026).
        ["MSA.Analyzer.Web/Hosting/HealthChecks.cs"] = "new SqliteConnection(×1",
    };

    private static string Root()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "MSA.StatisticalAnalyzer.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine(root.FullName, "src");
    }

    internal static Dictionary<string, string> Scan(string src) => Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
        .Where(f => !Regex.IsMatch(f, @"[\\/](bin|obj|Migrations)[\\/]"))
        .Select(f => (File: Path.GetRelativePath(src, f).Replace('\\', '/'), Matches: WriteCall.Matches(File.ReadAllText(f))))
        .Where(x => x.Matches.Count > 0)
        .OrderBy(x => x.File, StringComparer.Ordinal)
        .ToDictionary(x => x.File, x => string.Join(", ", x.Matches.Select(m => m.Value).GroupBy(v => v).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Key}×{g.Count()}")));

    [Fact]
    public void WriteCallSites_InSource_MatchReviewedCatalog()
    {
        var found = Scan(Root());
        Assert.Equal(Catalog.OrderBy(x => x.Key, StringComparer.Ordinal), found.OrderBy(x => x.Key, StringComparer.Ordinal));
    }

    [Fact]
    public void SynchronousEfWrites_AreNotUsed_OutsideDbContextOverride()
    {
        var src = Root();
        var sync = new Regex(@"\.Database\.BeginTransaction\(|(?<!base)\.SaveChanges\(", RegexOptions.CultureInvariant);
        var offenders = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"[\\/](bin|obj|Migrations)[\\/]"))
            .Where(f => sync.IsMatch(File.ReadAllText(f))).Select(f => Path.GetRelativePath(src, f)).ToList();
        Assert.Empty(offenders);
        // Dịch vụ mở giao dịch ghi bằng BeginWriteTransactionAsync (đánh dấu luồng để phát hiện lồng), không gọi thẳng Database.BeginTransactionAsync.
        var direct = Directory.EnumerateFiles(Path.Combine(src, "MSA.Analyzer.Infrastructure", "Services"), "*.cs")
            .Where(f => File.ReadAllText(f).Contains("Database.BeginTransactionAsync(", StringComparison.Ordinal)).ToList();
        Assert.Empty(direct);
    }

    [Fact]
    public void Catalog_DetectsNewWriteCall()
    {
        // Mutation dây báo (§9.12(c)): thêm một lời gọi ghi vào bản sao src → kết quả quét khác danh mục.
        var copy = Directory.CreateTempSubdirectory("msa-wire-");
        try
        {
            var src = Root();
            foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories).Where(f => !Regex.IsMatch(f, @"[\\/](bin|obj)[\\/]")))
            {
                var target = Path.Combine(copy.FullName, Path.GetRelativePath(src, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
            Assert.Equal(Catalog.OrderBy(x => x.Key, StringComparer.Ordinal), Scan(copy.FullName).OrderBy(x => x.Key, StringComparer.Ordinal));
            var dashboard = Path.Combine(copy.FullName, "MSA.Analyzer.Infrastructure", "Services", "DashboardService.cs");
            File.AppendAllText(dashboard, "\n// await db.Database.ExecuteSqlRawAsync(\"DELETE FROM X\");\n");
            Assert.NotEqual(Catalog.OrderBy(x => x.Key, StringComparer.Ordinal), Scan(copy.FullName).OrderBy(x => x.Key, StringComparer.Ordinal));
        }
        finally { copy.Delete(true); }
    }
}
