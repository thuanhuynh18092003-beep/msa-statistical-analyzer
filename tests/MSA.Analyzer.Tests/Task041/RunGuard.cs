using System.Globalization;
using Microsoft.Data.Sqlite;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Migrations;
using MSA.Analyzer.Tests.DevFix053;
using MSA.Analyzer.Tests.Task026;

namespace MSA.Analyzer.Tests.Task041;

/// <summary>
/// TASK-041: công cụ dùng chung cho test bảo vệ chỉ thêm của run phân tích và chống chèn đè Study trên SQLite thật — dựng dữ liệu, sinh
/// mọi dạng DML ghi đè (REPLACE, INSERT OR REPLACE, UPSERT, UPDATE OR REPLACE, DELETE theo Id, rowid, chỉ mục UNIQUE) từ chính dòng đang có
/// (cách của <see cref="ReportGuard"/>, DEV-FIX-053), và kiểm mọi lệnh bị từ chối, <b>mọi</b> bảng dữ liệu không đổi kể cả rowid.
/// </summary>
internal static class RunGuard
{
    /// <summary>Mọi bảng dữ liệu nghiệp vụ (REPLACE Study cùng Id với foreign_keys bật từng xóa dây chuyền run và dữ liệu đo).</summary>
    public static readonly string[] DataTables =
    [
        "AnalysisStudies", "StudyConfigurations", "GrrObservations", "ArrAssessments", "ArrReferences",
        "GrrAnalysisRuns", "ArrAnalysisRuns", "ReportRecords", "ReportRecordContents", "AuditEvents"
    ];

    public static async Task<Dictionary<string, List<string>>> SnapshotAsync(SqliteConnection connection)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var table in DataTables) result[table] = await ReportGuard.DumpWithRowidAsync(connection, table);
        return result;
    }

    public static void AssertSame(Dictionary<string, List<string>> before, Dictionary<string, List<string>> after, string because)
    {
        foreach (var table in DataTables)
            Assert.True(before[table].SequenceEqual(after[table]), $"{because}: bảng {table} đã bị đổi");
    }

    /// <summary>Run đích (của Study có hai run GR&amp;R) và run khác cùng bảng.</summary>
    public sealed record RunRow(string Table, string Id, long Rowid, string OtherId, long OtherRowid);

    /// <summary>Study đích (có hai run GR&amp;R và dữ liệu đo, chưa có báo cáo) và Study khác.</summary>
    public sealed record StudyRow(string Id, long Rowid, string Code, string OtherId, string OtherCode);

    public sealed record Targets(RunRow Grr, RunRow Arr, StudyRow Study, StudyRow ArrStudy);

    /// <summary>
    /// Hai Study GR&amp;R (A có hai run, B một run), hai Study AR&amp;R (mỗi Study một run, có đánh giá và chuẩn), một báo cáo của B.
    /// Không Study nào của A có báo cáo (đúng ca QS-1: xóa dây chuyền khi REPLACE cùng Id).
    /// </summary>
    public static async Task<Targets> SeedAsync(Func<AnalyzerDbContext> context, SqliteConnection connection, string prefix)
    {
        Guid grrA, grrB, arrA, arrB, runB;
        await using (var db = context())
        {
            (grrA, _) = await Task026Data.GrrWithRunAsync(db, prefix + "-GA");
            await Task026Data.AnalyzeGrrAsync(db, grrA, 6.5m); // dữ liệu đổi → run thứ hai (snapshot khác)
            (grrB, runB) = await Task026Data.GrrWithRunAsync(db, prefix + "-GB");
            (arrA, _) = await Task026Data.ArrWithRunAsync(db, prefix + "-AA");
            (arrB, _) = await Task026Data.ArrWithRunAsync(db, prefix + "-AB");
            await Task026Data.Service(db, new DelegateRenderer()).IssueAsync("grr", grrB, runB, "pdf", default);
        }
        Assert.Equal(2, await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM GrrAnalysisRuns WHERE StudyId = {Key(grrA)}"));
        return new(await RunAsync(connection, "GrrAnalysisRuns", grrA, grrB), await RunAsync(connection, "ArrAnalysisRuns", arrA, arrB),
            await StudyAsync(connection, grrA, grrB), await StudyAsync(connection, arrA, arrB));
    }

    public static string Key(Guid id) => ReportGuard.Lit(id.ToString().ToUpperInvariant());

    private static async Task<RunRow> RunAsync(SqliteConnection connection, string table, Guid study, Guid otherStudy)
    {
        async Task<(string Id, long Rowid)> First(Guid s)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT Id, rowid FROM \"{table}\" WHERE StudyId = {Key(s)} ORDER BY rowid LIMIT 1";
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            return (reader.GetString(0), reader.GetInt64(1));
        }
        var t = await First(study);
        var o = await First(otherStudy);
        return new(table, t.Id, t.Rowid, o.Id, o.Rowid);
    }

    public static async Task<StudyRow> StudyAsync(SqliteConnection connection, Guid study, Guid other)
    {
        async Task<(long Rowid, string Code)> Row(Guid s)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT rowid, Code FROM AnalysisStudies WHERE Id = {Key(s)}";
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            return (reader.GetInt64(0), reader.GetString(1));
        }
        var t = await Row(study);
        var o = await Row(other);
        return new(study.ToString().ToUpperInvariant(), t.Rowid, t.Code, other.ToString().ToUpperInvariant(), o.Code);
    }

    private static string R(long rowid) => rowid.ToString(CultureInfo.InvariantCulture);

    /// <summary>Mọi lệnh sửa/xóa/ghi đè một run đã có. Thông điệp mong đợi: <see cref="AnalysisRunTriggers.RunMessage"/>.</summary>
    public static IEnumerable<(string Name, string Sql)> RunTamperStatements(RunRow t, string[] columns)
    {
        var table = t.Table;
        var self = $"\"Id\" = {ReportGuard.Lit(t.Id)}";
        var other = $"\"Id\" = {ReportGuard.Lit(t.OtherId)}";
        string C(string verb, string where, IReadOnlyDictionary<string, string>? o = null, string? rowid = null, string rowidName = "rowid", string tail = "") =>
            ReportGuard.Copy(verb, table, columns, where, o, rowid, rowidName, tail);
        Dictionary<string, string> Forged() => new() { ["Payload"] = "'{\"gia\":true}'", ["ExecutedAtUtc"] = "'2000-01-01 00:00:00'" };
        Dictionary<string, string> Fresh() => new() { ["Id"] = ReportGuard.Lit(ReportGuard.NewId()), ["SnapshotToken"] = ReportGuard.Lit(ReportGuard.NewId()) };
        Dictionary<string, string> NewId() => new() { ["Id"] = ReportGuard.Lit(ReportGuard.NewId()), ["Payload"] = "'{}'" };
        var p = table[..3];
        return
        [
            // ---- khóa chính Id ----
            ($"{p}-1 REPLACE INTO trùng Id, Payload/ExecutedAtUtc giả", C("REPLACE", self, Forged())),
            ($"{p}-2 INSERT OR REPLACE trùng Id", C("INSERT OR REPLACE", self, Forged())),
            ($"{p}-3 REPLACE INTO giữ nguyên mọi cột (chỉ đổi rowid)", C("REPLACE", self)),
            // ---- rowid tường minh ----
            ($"{p}-4 REPLACE INTO trùng rowid (Id, snapshot mới)", C("REPLACE", self, Fresh(), R(t.Rowid))),
            ($"{p}-5 INSERT OR REPLACE trùng _rowid_", C("INSERT OR REPLACE", self, Fresh(), R(t.Rowid), "_rowid_")),
            ($"{p}-6 INSERT OR REPLACE trùng oid", C("INSERT OR REPLACE", self, Fresh(), R(t.Rowid), "oid")),
            ($"{p}-7 REPLACE INTO trùng rowid dạng chữ", C("REPLACE", self, Fresh(), ReportGuard.Lit(R(t.Rowid)))),
            ($"{p}-8 REPLACE INTO trùng rowid dạng thực N.0", C("REPLACE", self, Fresh(), R(t.Rowid) + ".0")),
            ($"{p}-9 REPLACE INTO rowid biểu thức (SELECT rowid …)", C("REPLACE", self, Fresh(), $"(SELECT rowid FROM \"{table}\" WHERE {other})")),
            // ---- chỉ mục UNIQUE (StudyId, SnapshotToken, AlgorithmVersion) ----
            ($"{p}-10 REPLACE INTO Id mới, trùng (StudyId, SnapshotToken, AlgorithmVersion)", C("REPLACE", self, NewId())),
            ($"{p}-11 INSERT OR REPLACE Id mới, trùng khóa duy nhất của run khác", C("INSERT OR REPLACE", other, NewId())),
            ($"{p}-12 REPLACE INTO … SELECT * (toàn bảng)", $"REPLACE INTO \"{table}\" SELECT * FROM \"{table}\""),
            ($"{p}-13 INSERT OR REPLACE … SELECT * (toàn bảng)", $"INSERT OR REPLACE INTO \"{table}\" SELECT * FROM \"{table}\""),
            ($"{p}-14 WITH … REPLACE (CTE)", $"WITH s AS (SELECT * FROM \"{table}\" WHERE {self}) REPLACE INTO \"{table}\" SELECT * FROM s"),
            // ---- các chế độ xung đột khác ----
            ($"{p}-15 INSERT trùng Id", C("INSERT", self)),
            ($"{p}-16 INSERT OR IGNORE trùng Id", C("INSERT OR IGNORE", self, Forged())),
            ($"{p}-17 INSERT OR IGNORE Id mới, trùng khóa duy nhất", C("INSERT OR IGNORE", self, NewId())),
            ($"{p}-18 INSERT OR ROLLBACK trùng Id", C("INSERT OR ROLLBACK", self)),
            ($"{p}-19 INSERT OR FAIL Id mới, trùng khóa duy nhất", C("INSERT OR FAIL", self, NewId())),
            ($"{p}-20 INSERT OR ABORT trùng Id", C("INSERT OR ABORT", self)),
            ($"{p}-21 INSERT Id mới, trùng khóa duy nhất (hai phân tích cùng snapshot)", C("INSERT", self, NewId())),
            // ---- UPSERT ----
            ($"{p}-22 UPSERT ON CONFLICT(Id) DO UPDATE", C("INSERT", self, Forged(), tail: " ON CONFLICT(\"Id\") DO UPDATE SET \"Payload\" = excluded.\"Payload\"")),
            ($"{p}-23 UPSERT ON CONFLICT(StudyId, SnapshotToken, AlgorithmVersion) DO UPDATE", C("INSERT", self, NewId(),
                tail: " ON CONFLICT(\"StudyId\", \"SnapshotToken\", \"AlgorithmVersion\") DO UPDATE SET \"Payload\" = '{}'")),
            ($"{p}-24 UPSERT ON CONFLICT DO UPDATE", C("INSERT", self, Forged(), tail: " ON CONFLICT DO UPDATE SET \"Payload\" = excluded.\"Payload\"")),
            ($"{p}-25 UPSERT ON CONFLICT DO NOTHING (trùng Id)", C("INSERT", self, Forged(), tail: " ON CONFLICT DO NOTHING")),
            // ---- UPDATE ----
            ($"{p}-26 UPDATE Payload", $"UPDATE \"{table}\" SET \"Payload\" = '{{}}' WHERE {self}"),
            ($"{p}-27 UPDATE ExecutedByUserId (xóa người thực hiện)", $"UPDATE \"{table}\" SET \"ExecutedByUserId\" = NULL WHERE {self}"),
            ($"{p}-28 UPDATE không đổi giá trị (SET Payload = Payload)", $"UPDATE \"{table}\" SET \"Payload\" = \"Payload\""),
            ($"{p}-29 UPDATE OR REPLACE đổi Id sang Id run khác", $"UPDATE OR REPLACE \"{table}\" SET \"Id\" = {ReportGuard.Lit(t.OtherId)} WHERE {self}"),
            ($"{p}-30 UPDATE OR REPLACE đổi khóa duy nhất sang của run khác", $"UPDATE OR REPLACE \"{table}\" SET " +
                $"(\"StudyId\", \"SnapshotToken\", \"AlgorithmVersion\") = (SELECT \"StudyId\", \"SnapshotToken\", \"AlgorithmVersion\" FROM \"{table}\" WHERE {other}) WHERE {self}"),
            ($"{p}-31 UPDATE OR REPLACE đổi rowid sang rowid run khác", $"UPDATE OR REPLACE \"{table}\" SET rowid = {R(t.OtherRowid)} WHERE {self}"),
            // ---- DELETE ----
            ($"{p}-32 DELETE theo Id", $"DELETE FROM \"{table}\" WHERE {self}"),
            ($"{p}-33 DELETE theo rowid", $"DELETE FROM \"{table}\" WHERE rowid = {R(t.Rowid)}"),
            ($"{p}-34 DELETE toàn bảng", $"DELETE FROM \"{table}\""),
            // ---- TASK-042 (QS-41-5): chỉ trùng Id — SnapshotToken khác (không trùng khóa duy nhất), không ghi rowid ----
            ($"{p}-35 REPLACE INTO chỉ trùng Id (SnapshotToken khác, không rowid)", C("REPLACE", self, OnlyId())),
            ($"{p}-36 INSERT OR REPLACE chỉ trùng Id (SnapshotToken khác, không rowid)", C("INSERT OR REPLACE", self, OnlyId())),
        ];
        Dictionary<string, string> OnlyId() => new() { ["SnapshotToken"] = ReportGuard.Lit(ReportGuard.NewId()), ["Payload"] = "'{\"gia\":true}'" };
    }

    /// <summary>
    /// Mọi lệnh chèn đè một Study đã có, kèm thông điệp mong đợi: trùng Id/rowid → <see cref="AnalysisRunTriggers.StudyMessage"/>; trùng Code
    /// của Study khác Id → <see cref="AnalysisRunTriggers.StudiesCodeMessage"/> (đúng chữ của chỉ mục UNIQUE).
    /// </summary>
    public static IEnumerable<(string Name, string Sql, string Message)> StudyTamperStatements(StudyRow t, string[] columns)
    {
        const string table = "AnalysisStudies";
        var self = $"\"Id\" = {ReportGuard.Lit(t.Id)}";
        var other = $"\"Id\" = {ReportGuard.Lit(t.OtherId)}";
        string C(string verb, string where, IReadOnlyDictionary<string, string>? o = null, string? rowid = null, string rowidName = "rowid", string tail = "") =>
            ReportGuard.Copy(verb, table, columns, where, o, rowid, rowidName, tail);
        Dictionary<string, string> Renamed() => new() { ["Name"] = "'Ghi đè bằng REPLACE'", ["Description"] = "'gia'" };
        Dictionary<string, string> NewCode() => new() { ["Code"] = ReportGuard.Lit("T41-MOI-" + Guid.NewGuid().ToString("N")[..8]) };
        Dictionary<string, string> Fresh() => new()
        {
            ["Id"] = ReportGuard.Lit(ReportGuard.NewId()), ["Code"] = ReportGuard.Lit("T41-MOI-" + Guid.NewGuid().ToString("N")[..8])
        };
        Dictionary<string, string> NewIdSameCode(string? code = null) => new()
        {
            ["Id"] = ReportGuard.Lit(ReportGuard.NewId()), ["Name"] = "'Study giả'", ["Code"] = code ?? "\"Code\""
        };
        var id = AnalysisRunTriggers.StudyMessage;
        var code = AnalysisRunTriggers.StudiesCodeMessage;
        var r = R(t.Rowid);
        return
        [
            // ---- khóa chính Id (QS-1: REPLACE cùng Id xóa dây chuyền run và dữ liệu đo) ----
            ("S-1 REPLACE INTO trùng Id (đổi tên)", C("REPLACE", self, Renamed()), id),
            ("S-2 INSERT OR REPLACE trùng Id", C("INSERT OR REPLACE", self, Renamed()), id),
            ("S-3 REPLACE INTO giữ nguyên mọi cột (chỉ đổi rowid)", C("REPLACE", self), id),
            ("S-4 REPLACE INTO trùng Id, Code mới", C("REPLACE", self, NewCode()), id),
            // ---- rowid tường minh ----
            ("S-5 REPLACE INTO trùng rowid (Id, Code mới)", C("REPLACE", self, Fresh(), r), id),
            ("S-6 INSERT OR REPLACE trùng _rowid_", C("INSERT OR REPLACE", self, Fresh(), r, "_rowid_"), id),
            ("S-7 INSERT OR REPLACE trùng oid", C("INSERT OR REPLACE", self, Fresh(), r, "oid"), id),
            ("S-8 REPLACE INTO trùng rowid dạng chữ", C("REPLACE", self, Fresh(), ReportGuard.Lit(r)), id),
            ("S-9 REPLACE INTO trùng rowid dạng thực N.0", C("REPLACE", self, Fresh(), r + ".0"), id),
            // ---- chỉ mục UNIQUE IX_AnalysisStudies_Code (NOCASE), Study khác Id ----
            ("S-10 REPLACE INTO Id mới, trùng Code", C("REPLACE", self, NewIdSameCode()), code),
            ("S-11 REPLACE INTO Id mới, trùng Code khác hoa/thường (NOCASE)", C("REPLACE", self, NewIdSameCode("lower(\"Code\")")), code),
            ("S-12 INSERT OR REPLACE Id mới, trùng Code của Study khác", C("INSERT OR REPLACE", other, NewIdSameCode()), code),
            ("S-13 INSERT Id mới, trùng Code", C("INSERT", self, NewIdSameCode()), code),
            ("S-14 INSERT OR IGNORE Id mới, trùng Code", C("INSERT OR IGNORE", self, NewIdSameCode()), code),
            ("S-15 UPSERT ON CONFLICT(Code) DO UPDATE (Id mới)", C("INSERT", self, NewIdSameCode(), tail: " ON CONFLICT(\"Code\") DO UPDATE SET \"Name\" = 'gia'"), code),
            // ---- toàn bảng, CTE ----
            ("S-16 REPLACE INTO … SELECT * (toàn bảng)", $"REPLACE INTO \"{table}\" SELECT * FROM \"{table}\"", id),
            ("S-17 INSERT OR REPLACE … SELECT * (toàn bảng)", $"INSERT OR REPLACE INTO \"{table}\" SELECT * FROM \"{table}\"", id),
            ("S-18 WITH … REPLACE (CTE)", $"WITH s AS (SELECT * FROM \"{table}\" WHERE {self}) REPLACE INTO \"{table}\" SELECT * FROM s", id),
            // ---- các chế độ xung đột khác, UPSERT ----
            ("S-19 INSERT trùng Id", C("INSERT", self), id),
            ("S-20 INSERT OR IGNORE trùng Id", C("INSERT OR IGNORE", self, Renamed()), id),
            ("S-21 INSERT OR ROLLBACK trùng Id", C("INSERT OR ROLLBACK", self), id),
            ("S-22 INSERT OR FAIL trùng Id", C("INSERT OR FAIL", self), id),
            ("S-23 UPSERT ON CONFLICT(Id) DO UPDATE", C("INSERT", self, Renamed(), tail: " ON CONFLICT(\"Id\") DO UPDATE SET \"Name\" = excluded.\"Name\""), id),
            ("S-24 UPSERT ON CONFLICT DO UPDATE", C("INSERT", self, Renamed(), tail: " ON CONFLICT DO UPDATE SET \"Name\" = excluded.\"Name\""), id),
            ("S-25 UPSERT ON CONFLICT DO NOTHING (trùng Id)", C("INSERT", self, Renamed(), tail: " ON CONFLICT DO NOTHING"), id),
        ];
    }

    /// <summary>
    /// Chạy từng lệnh của hai bảng run và <c>AnalysisStudies</c>: phải lỗi SQLITE_CONSTRAINT (19) với đúng thông điệp trigger; mọi bảng dữ liệu
    /// (cả rowid và kiểu lưu) không đổi sau mỗi lệnh. Trả về số lệnh đã thử.
    /// </summary>
    public static async Task<int> AssertAllTamperingRejectedAsync(SqliteConnection connection, Targets targets)
    {
        var statements = new List<(string Name, string Sql, string Message)>();
        foreach (var run in new[] { targets.Grr, targets.Arr })
            statements.AddRange(RunTamperStatements(run, await ReportGuard.ColumnsAsync(connection, run.Table))
                .Select(s => (s.Name, s.Sql, AnalysisRunTriggers.RunMessage)));
        var studyColumns = await ReportGuard.ColumnsAsync(connection, "AnalysisStudies");
        statements.AddRange(StudyTamperStatements(targets.Study, studyColumns));
        statements.AddRange(StudyTamperStatements(targets.ArrStudy, studyColumns).Select(s => ("ARR " + s.Name, s.Sql, s.Message)));
        var before = await SnapshotAsync(connection);
        foreach (var (name, sql, message) in statements)
        {
            var error = await Assert.ThrowsAsync<SqliteException>(() => Task026Data.ExecuteAsync(connection, sql));
            Assert.True(error.Message.Contains(message, StringComparison.Ordinal), $"{name}: {error.Message}");
            Assert.True(error.SqliteErrorCode == 19, $"{name}: mã lỗi {error.SqliteErrorCode}");
            AssertSame(before, await SnapshotAsync(connection), name);
        }
        return statements.Count;
    }

    public static async Task<List<string>> TriggerNamesAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'trigger' ORDER BY name";
        await using var reader = await command.ExecuteReaderAsync();
        var names = new List<string>();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        return names;
    }

    /// <summary>Tập trigger của bản hiện hành: 17 của TASK-041 + 3 của TASK-042 + 15 của TASK-044 (<c>QrLabelTriggers</c>) = 35.</summary>
    public static List<string> ExpectedTriggerNames() => [.. QrLabelTriggers.AllGuardNames.Order(StringComparer.Ordinal)];

    public static async Task<string> TriggerSqlAsync(SqliteConnection connection, string name) =>
        await ReportGuard.TextAsync(connection, $"SELECT sql FROM sqlite_master WHERE type = 'trigger' AND name = {ReportGuard.Lit(name)}");
}
