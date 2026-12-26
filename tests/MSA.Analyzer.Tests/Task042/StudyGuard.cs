using System.Globalization;
using Microsoft.Data.Sqlite;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Migrations;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.DevFix053;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task041;

namespace MSA.Analyzer.Tests.Task042;

/// <summary>
/// TASK-042 (QS-41-2, QS-41-4 của QC-TASK-041): công cụ dùng chung cho test chặn <c>UPDATE OR REPLACE</c> đổi <c>Id</c>/rowid/<c>Code</c> và
/// <c>DELETE</c> trên <c>AnalysisStudies</c> — dựng Study có/không run (đều có dữ liệu đo), sinh ma trận lệnh từ chính dòng đang có, kiểm mọi
/// lệnh bị trigger từ chối (mã 19, mở rộng 1811, đúng thông điệp) và mười bảng dữ liệu của <see cref="RunGuard.DataTables"/> không đổi kể cả rowid.
/// </summary>
internal static class StudyGuard
{
    public sealed record StudyInfo(string Name, string Id, long Rowid, string Code);

    /// <summary>
    /// Hai Study GR&amp;R có run (A: hai run; B: một run và báo cáo đã phát hành), hai Study AR&amp;R có run (của <see cref="RunGuard.SeedAsync"/>),
    /// và hai Study GR&amp;R <b>chưa có run</b> nhưng đã có cấu hình và 8 dòng dữ liệu đo (ca QC: Study bị xóa cùng dữ liệu đo).
    /// </summary>
    public sealed record Seeded(RunGuard.Targets Runs, StudyInfo GrrRunA, StudyInfo GrrRunB, StudyInfo ArrRun, StudyInfo NoRunA, StudyInfo NoRunB)
    {
        public IEnumerable<StudyInfo> All => [GrrRunA, GrrRunB, ArrRun, NoRunA, NoRunB];
    }

    public static async Task<Seeded> SeedAsync(Func<AnalyzerDbContext> context, SqliteConnection connection, string prefix)
    {
        var runs = await RunGuard.SeedAsync(context, connection, prefix);
        Guid noRunA, noRunB;
        await using (var db = context())
        {
            noRunA = await SeedWithoutRunAsync(db, prefix + "-NA");
            noRunB = await SeedWithoutRunAsync(db, prefix + "-NB");
        }
        foreach (var id in new[] { noRunA, noRunB })
        {
            Assert.Equal(8, await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM GrrObservations WHERE StudyId = {RunGuard.Key(id)}"));
            Assert.Equal(0, await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM GrrAnalysisRuns WHERE StudyId = {RunGuard.Key(id)}"));
        }
        return new(runs,
            await InfoAsync(connection, "GR&R có 2 run", runs.Study.Id),
            await InfoAsync(connection, "GR&R có run và báo cáo", runs.Study.OtherId),
            await InfoAsync(connection, "AR&R có run", runs.ArrStudy.Id),
            await InfoAsync(connection, "GR&R chưa run A", noRunA.ToString().ToUpperInvariant()),
            await InfoAsync(connection, "GR&R chưa run B", noRunB.ToString().ToUpperInvariant()));
    }

    /// <summary>Study GR&amp;R 2×2×2 đã lưu đủ 8 số đo, chưa phân tích.</summary>
    public static async Task<Guid> SeedWithoutRunAsync(AnalyzerDbContext db, string code)
    {
        var id = await new StudyService(db).CreateAsync(Task026Data.GrrRequest(code));
        var service = new GrrWorksheetService(db);
        var (study, rows) = await service.LoadAsync(id);
        await service.SaveAsync(id, study.ConcurrencyToken, rows.Select((r, i) => r with { Measurement = 6.25m + i }).ToList());
        db.ChangeTracker.Clear();
        return id;
    }

    public static async Task<StudyInfo> InfoAsync(SqliteConnection connection, string name, string id)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT rowid, Code FROM AnalysisStudies WHERE Id = {ReportGuard.Lit(id)}";
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync(), name);
        return new(name, id, reader.GetInt64(0), reader.GetString(1));
    }

    private static string R(long rowid) => rowid.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// <c>UPDATE OR REPLACE</c> (và các chế độ xung đột khác) đưa Study <paramref name="x"/> về <c>Code</c>/<c>Id</c>/rowid của Study
    /// <paramref name="n"/>. Đổi Code → <see cref="AnalysisRunTriggers.StudiesCodeMessage"/>; đổi Id/rowid → <see cref="AnalysisRunTriggers.StudyMessage"/>.
    /// </summary>
    public static IEnumerable<(string Name, string Sql, string Message)> PairStatements(StudyInfo x, StudyInfo n)
    {
        var self = $"\"Id\" = {ReportGuard.Lit(x.Id)}";
        var other = $"\"Id\" = {ReportGuard.Lit(n.Id)}";
        var code = AnalysisRunTriggers.StudiesCodeMessage;
        var key = AnalysisRunTriggers.StudyMessage;
        var p = $"[{x.Name} → {n.Name}]";
        Assert.NotEqual(n.Code, n.Code.ToLowerInvariant()); // ca khác hoa/thường có nghĩa
        return
        [
            ($"{p} K-1 UPDATE OR REPLACE SET Code = mã Study kia", $"UPDATE OR REPLACE AnalysisStudies SET Code = {ReportGuard.Lit(n.Code)} WHERE {self}", code),
            ($"{p} K-2 UPDATE OR REPLACE SET Code = mã Study kia viết thường (NOCASE)", $"UPDATE OR REPLACE AnalysisStudies SET Code = {ReportGuard.Lit(n.Code.ToLowerInvariant())} WHERE {self}", code),
            ($"{p} K-3 UPDATE OR REPLACE SET Code = (SELECT Code …)", $"UPDATE OR REPLACE AnalysisStudies SET Code = (SELECT Code FROM AnalysisStudies WHERE {other}) WHERE {self}", code),
            ($"{p} K-4 UPDATE OR REPLACE SET (Code, Name) = (…)", $"UPDATE OR REPLACE AnalysisStudies SET (Code, Name) = (SELECT upper(Code), 'gia' FROM AnalysisStudies WHERE {other}) WHERE {self}", code),
            ($"{p} K-5 UPDATE thường SET Code = mã Study kia", $"UPDATE AnalysisStudies SET Code = {ReportGuard.Lit(n.Code)} WHERE {self}", code),
            ($"{p} K-6 UPDATE OR IGNORE SET Code = mã Study kia", $"UPDATE OR IGNORE AnalysisStudies SET Code = {ReportGuard.Lit(n.Code)} WHERE {self}", code),
            ($"{p} K-7 UPDATE OR REPLACE SET Id = Id Study kia", $"UPDATE OR REPLACE AnalysisStudies SET Id = {ReportGuard.Lit(n.Id)} WHERE {self}", key),
            ($"{p} K-8 UPDATE OR REPLACE SET Id = Id Study kia viết thường", $"UPDATE OR REPLACE AnalysisStudies SET Id = {ReportGuard.Lit(n.Id.ToLowerInvariant())} WHERE {self}", key),
            ($"{p} K-9 UPDATE OR REPLACE SET rowid = rowid Study kia", $"UPDATE OR REPLACE AnalysisStudies SET rowid = {R(n.Rowid)} WHERE {self}", key),
            ($"{p} K-10 UPDATE OR REPLACE SET _rowid_ = …", $"UPDATE OR REPLACE AnalysisStudies SET _rowid_ = {R(n.Rowid)} WHERE {self}", key),
            ($"{p} K-11 UPDATE OR REPLACE SET oid = … dạng chữ", $"UPDATE OR REPLACE AnalysisStudies SET oid = {ReportGuard.Lit(R(n.Rowid))} WHERE {self}", key),
            ($"{p} K-12 UPDATE OR REPLACE SET rowid = (SELECT rowid …)", $"UPDATE OR REPLACE AnalysisStudies SET rowid = (SELECT rowid FROM AnalysisStudies WHERE {other}) WHERE {self}", key),
            ($"{p} K-13 UPDATE OR REPLACE SET (Id, Code) = của Study kia", $"UPDATE OR REPLACE AnalysisStudies SET (Id, Code) = (SELECT Id, Code FROM AnalysisStudies WHERE {other}) WHERE {self}", key),
            ($"{p} K-14 UPDATE OR REPLACE SET rowid và Code của Study kia", $"UPDATE OR REPLACE AnalysisStudies SET rowid = {R(n.Rowid)}, Code = {ReportGuard.Lit(n.Code)} WHERE {self}", key),
            ($"{p} K-15 UPDATE OR FAIL SET Id = Id Study kia", $"UPDATE OR FAIL AnalysisStudies SET Id = {ReportGuard.Lit(n.Id)} WHERE {self}", key),
        ];
    }

    /// <summary>Đổi khóa của chính Study (không trùng ai) và lệnh toàn bảng.</summary>
    public static IEnumerable<(string Name, string Sql, string Message)> SelfAndTableStatements(StudyInfo x, long maxRowid)
    {
        var self = $"\"Id\" = {ReportGuard.Lit(x.Id)}";
        var key = AnalysisRunTriggers.StudyMessage;
        var p = $"[{x.Name}]";
        return
        [
            ($"{p} S-1 UPDATE SET Id = Id mới (dữ liệu con mồ côi khi foreign_keys tắt)", $"UPDATE AnalysisStudies SET Id = {ReportGuard.Lit(ReportGuard.NewId())} WHERE {self}", key),
            ($"{p} S-2 UPDATE OR REPLACE SET Id = lower(Id)", $"UPDATE OR REPLACE AnalysisStudies SET Id = lower(Id) WHERE {self}", key),
            ($"{p} S-3 UPDATE OR REPLACE SET rowid = rowid chưa dùng", $"UPDATE OR REPLACE AnalysisStudies SET rowid = {R(maxRowid + 1000)} WHERE {self}", key),
            ($"{p} S-4 UPDATE SET rowid = rowid + 0.0 + 500", $"UPDATE AnalysisStudies SET rowid = rowid + 500.0 WHERE {self}", key),
        ];
    }

    public static IEnumerable<(string Name, string Sql, string Message)> TableStatements() =>
    [
        ("T-1 UPDATE OR REPLACE toàn bảng SET Code = một mã", "UPDATE OR REPLACE AnalysisStudies SET Code = 'T42-TOAN-BANG'", AnalysisRunTriggers.StudiesCodeMessage),
        ("T-2 UPDATE OR REPLACE toàn bảng SET rowid = rowid + 1", "UPDATE OR REPLACE AnalysisStudies SET rowid = rowid + 1", AnalysisRunTriggers.StudyMessage),
        ("T-3 UPDATE OR REPLACE toàn bảng SET Id = (Id của dòng rowid nhỏ nhất)", "UPDATE OR REPLACE AnalysisStudies SET Id = (SELECT Id FROM AnalysisStudies ORDER BY rowid LIMIT 1)", AnalysisRunTriggers.StudyMessage),
        ("T-4 WITH … UPDATE OR REPLACE Code", "WITH n AS (SELECT Code FROM AnalysisStudies ORDER BY rowid LIMIT 1) UPDATE OR REPLACE AnalysisStudies SET Code = (SELECT Code FROM n) WHERE rowid = (SELECT MAX(rowid) FROM AnalysisStudies)", AnalysisRunTriggers.StudiesCodeMessage),
    ];

    /// <summary>Mọi dạng <c>DELETE</c> Study (có/không run; theo Id, rowid, mã, toàn bảng, truy vấn con, CTE).</summary>
    public static IEnumerable<(string Name, string Sql, string Message)> DeleteStatements(Seeded s)
    {
        var m = StudyGuardTriggers.DeleteMessage;
        var list = new List<(string, string, string)>();
        foreach (var x in s.All)
        {
            list.Add(($"[{x.Name}] D-1 DELETE theo Id", $"DELETE FROM AnalysisStudies WHERE Id = {ReportGuard.Lit(x.Id)}", m));
            list.Add(($"[{x.Name}] D-2 DELETE theo rowid", $"DELETE FROM AnalysisStudies WHERE rowid = {R(x.Rowid)}", m));
            list.Add(($"[{x.Name}] D-3 DELETE theo mã viết thường", $"DELETE FROM \"AnalysisStudies\" WHERE Code = {ReportGuard.Lit(x.Code.ToLowerInvariant())}", m));
        }
        list.Add(("D-4 DELETE toàn bảng", "DELETE FROM AnalysisStudies", m));
        list.Add(("D-5 DELETE Study chưa có run (truy vấn con)", "DELETE FROM AnalysisStudies WHERE Id NOT IN (SELECT StudyId FROM GrrAnalysisRuns) AND Id NOT IN (SELECT StudyId FROM ArrAnalysisRuns)", m));
        list.Add(("D-6 WITH … DELETE", $"WITH s AS (SELECT Id FROM AnalysisStudies WHERE Id = {ReportGuard.Lit(s.NoRunA.Id)}) DELETE FROM AnalysisStudies WHERE Id IN s", m));
        list.Add(("D-7 DELETE Study đã lưu trữ/chưa lưu trữ", "DELETE FROM AnalysisStudies WHERE IsArchived = 0", m));
        return list;
    }

    public static List<(string Name, string Sql, string Message)> Matrix(Seeded s, long maxRowid)
    {
        var statements = new List<(string, string, string)>();
        // Study có/không run ở cả hai phía.
        foreach (var (x, n) in new[] { (s.NoRunA, s.NoRunB), (s.NoRunA, s.GrrRunA), (s.GrrRunA, s.NoRunA), (s.GrrRunA, s.GrrRunB), (s.ArrRun, s.NoRunB) })
            statements.AddRange(PairStatements(x, n));
        foreach (var x in new[] { s.NoRunA, s.GrrRunA })
            statements.AddRange(SelfAndTableStatements(x, maxRowid));
        statements.AddRange(TableStatements());
        statements.AddRange(DeleteStatements(s));
        return statements;
    }

    /// <summary>
    /// Chạy từng lệnh: lỗi SQLITE_CONSTRAINT (19) mở rộng SQLITE_CONSTRAINT_TRIGGER (1811) — tức trigger bắt, không phải chỉ mục hay khóa
    /// ngoại — với đúng thông điệp; mười bảng dữ liệu không đổi sau mỗi lệnh. Trả về số lệnh đã thử.
    /// </summary>
    public static async Task<int> AssertMatrixRejectedAsync(SqliteConnection connection, Seeded s)
    {
        var statements = Matrix(s, await Task026Data.ScalarAsync(connection, "SELECT MAX(rowid) FROM AnalysisStudies"));
        var before = await RunGuard.SnapshotAsync(connection);
        foreach (var (name, sql, message) in statements)
        {
            var error = await Assert.ThrowsAsync<SqliteException>(() => Task026Data.ExecuteAsync(connection, sql));
            Assert.True(error.Message.Contains(message, StringComparison.Ordinal), $"{name}: {error.Message}");
            Assert.True(error.SqliteErrorCode == 19 && error.SqliteExtendedErrorCode == 1811, $"{name}: mã lỗi {error.SqliteErrorCode}/{error.SqliteExtendedErrorCode}");
            RunGuard.AssertSame(before, await RunGuard.SnapshotAsync(connection), name);
        }
        return statements.Count;
    }
}
