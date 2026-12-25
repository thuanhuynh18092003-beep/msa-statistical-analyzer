using System.Globalization;
using Microsoft.Data.Sqlite;
using MSA.Analyzer.Infrastructure.Migrations;
using MSA.Analyzer.Tests.Task026;

namespace MSA.Analyzer.Tests.DevFix053;

/// <summary>
/// DEV-FIX-053 (BUG-053): công cụ dùng chung cho test chặn ghi đè/xóa phiên bản báo cáo đã phát hành trên SQLite thật — đọc bảng kèm
/// <c>rowid</c>, sinh mọi dạng DML ghi đè (REPLACE, INSERT OR REPLACE, UPSERT, UPDATE OR REPLACE, DELETE theo Id, rowid và từng chỉ mục
/// UNIQUE) từ chính dòng đang có (không phải chép tay giá trị cột), và kiểm mọi lệnh bị trigger từ chối, hai bảng không đổi kể cả rowid.
/// </summary>
internal static class ReportGuard
{
    public const string Records = "ReportRecords";
    public const string Contents = "ReportRecordContents";

    public static string NewId() => Guid.NewGuid().ToString().ToUpperInvariant();

    public static string Lit(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    public static async Task<string[]> ColumnsAsync(SqliteConnection connection, string table)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT name FROM pragma_table_info('{table}') ORDER BY cid";
        await using var reader = await command.ExecuteReaderAsync();
        var names = new List<string>();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        return [.. names];
    }

    /// <summary>Mọi cột kèm <c>rowid</c> và kiểu lưu, theo rowid: REPLACE thành công sẽ đổi nội dung, kiểu hoặc rowid của dòng.</summary>
    public static async Task<List<string>> DumpWithRowidAsync(SqliteConnection connection, string table)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT rowid, * FROM \"{table}\" ORDER BY rowid";
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "NULL"
                : reader.GetValue(i) is byte[] bytes ? "X'" + Convert.ToHexString(bytes) + "'"
                : reader.GetDataTypeName(i) + ":" + Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))));
        return rows;
    }

    public static async Task<(List<string> Records, List<string> Contents)> SnapshotAsync(SqliteConnection connection) =>
        (await DumpWithRowidAsync(connection, Records), await DumpWithRowidAsync(connection, Contents));

    public static async Task<string> TextAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture)!;
    }

    /// <summary>
    /// <c>{verb} INTO table (cột…) SELECT …</c> lấy từ dòng thỏa <paramref name="where"/>; <paramref name="overrides"/> thay biểu thức cho
    /// một số cột; <paramref name="rowid"/> (nếu có) ghi rowid tường minh qua tên <paramref name="rowidName"/> (rowid, _rowid_, oid).
    /// </summary>
    public static string Copy(string verb, string table, string[] columns, string where, IReadOnlyDictionary<string, string>? overrides = null,
        string? rowid = null, string rowidName = "rowid", string tail = "")
    {
        var target = (rowid is null ? "" : rowidName + ", ") + string.Join(", ", columns.Select(c => $"\"{c}\""));
        var source = (rowid is null ? "" : rowid + ", ") +
                     string.Join(", ", columns.Select(c => overrides is not null && overrides.TryGetValue(c, out var v) ? v : $"\"{c}\""));
        return $"{verb} INTO \"{table}\" ({target}) SELECT {source} FROM \"{table}\" WHERE {where}{tail}";
    }

    /// <summary>Hai bản ghi đã phát hành (khác Study), một dòng cũ trước TASK-026 (<c>ReportCode</c> NULL, không có tệp) và nội dung tệp.</summary>
    public sealed record Targets(string Id, long Rowid, string Code, string StudyId, long Version, long ContentRowid,
        string OtherId, long OtherRowid, string OtherCode, string OtherStudyId, long OtherVersion, long OtherContentRowid, string LegacyId);

    public static async Task<Targets> TargetsAsync(SqliteConnection connection, string id, string otherId, string legacyId)
    {
        async Task<(long Rowid, string Code, string Study, long Version, long ContentRowid)> Row(string key)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT r.rowid, r.ReportCode, r.StudyId, r.ReportVersion, c.rowid FROM ReportRecords r " +
                                  $"JOIN ReportRecordContents c ON c.ReportRecordId = r.Id WHERE r.Id = {Lit(key)}";
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync(), $"Không thấy báo cáo {key}");
            return (reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3), reader.GetInt64(4));
        }
        var t = await Row(id);
        var o = await Row(otherId);
        return new(id, t.Rowid, t.Code, t.Study, t.Version, t.ContentRowid, otherId, o.Rowid, o.Code, o.Study, o.Version, o.ContentRowid, legacyId);
    }

    /// <summary>Mọi lệnh ghi đè/sửa/xóa dòng đã có của hai bảng phiên bản báo cáo.</summary>
    public static IEnumerable<(string Name, string Sql)> TamperStatements(Targets t, string[] recordColumns, string[] contentColumns)
    {
        var self = $"\"Id\" = {Lit(t.Id)}";
        var other = $"\"Id\" = {Lit(t.OtherId)}";
        var legacy = $"\"Id\" = {Lit(t.LegacyId)}";
        var fakeSha = Lit(new string('F', 64));
        Dictionary<string, string> Forged() => new() { ["Sha256"] = fakeSha, ["SizeBytes"] = "13" };
        // Dòng mới (Id mới, Sha256 giả); mặc định mã báo cáo mới và giữ (StudyId, ReportVersion) của dòng nguồn.
        Dictionary<string, string> Fresh(string? code = "fresh", long? version = null, string? versionSql = null) => new()
        {
            ["Id"] = Lit(NewId()), ["Sha256"] = fakeSha,
            ["ReportCode"] = code == "fresh" ? Lit("DF053-MOI-" + Guid.NewGuid().ToString("N")[..8]) : code is null ? "NULL" : code,
            ["ReportVersion"] = versionSql ?? (version is null ? "\"ReportVersion\"" : version.Value.ToString(CultureInfo.InvariantCulture))
        };
        string R(string verb, string where, IReadOnlyDictionary<string, string>? o = null, string? rowid = null, string rowidName = "rowid", string tail = "") =>
            Copy(verb, Records, recordColumns, where, o, rowid, rowidName, tail);
        var selfContent = $"\"ReportRecordId\" = {Lit(t.Id)}";
        string C(string verb, string where, IReadOnlyDictionary<string, string>? o = null, string? rowid = null, string rowidName = "rowid", string tail = "") =>
            Copy(verb, Contents, contentColumns, where, o, rowid, rowidName, tail);
        var forgedContent = new Dictionary<string, string> { ["Content"] = "X'25504446' || \"Content\"" };

        return
        [
            // ---- ReportRecords: khóa chính Id ----
            ("R1 REPLACE INTO trùng Id, Sha256/SizeBytes giả (BUG-053 bước 5)", R("REPLACE", self, Forged())),
            ("R2 INSERT OR REPLACE trùng Id", R("INSERT OR REPLACE", self, Forged())),
            ("R3 REPLACE INTO giữ nguyên mọi cột (chỉ đổi rowid)", R("REPLACE", self)),
            ("R3b REPLACE INTO chỉ trùng Id (mã, số mới)", R("REPLACE", self, new Dictionary<string, string>(Fresh(version: 909)) { ["Id"] = Lit(t.Id) })),
            // ---- rowid tường minh ----
            ("R4 REPLACE INTO trùng rowid (Id, mã, số mới)", R("REPLACE", self, Fresh(version: 901), t.Rowid.ToString(CultureInfo.InvariantCulture))),
            ("R5 INSERT OR REPLACE trùng _rowid_", R("INSERT OR REPLACE", self, Fresh(version: 902), t.Rowid.ToString(CultureInfo.InvariantCulture), "_rowid_")),
            ("R6 INSERT OR REPLACE trùng oid", R("INSERT OR REPLACE", self, Fresh(version: 903), t.Rowid.ToString(CultureInfo.InvariantCulture), "oid")),
            ("R7 REPLACE INTO trùng rowid dạng chữ '…'", R("REPLACE", self, Fresh(version: 904), Lit(t.Rowid.ToString(CultureInfo.InvariantCulture)))),
            // ---- chỉ mục UNIQUE IX_ReportRecords_ReportCode (có lọc) ----
            ("R8 REPLACE INTO Id mới, chỉ trùng ReportCode", R("REPLACE", self, Fresh(code: "\"ReportCode\"", version: 905))),
            ("R9 INSERT OR REPLACE Id mới, chỉ trùng ReportCode", R("INSERT OR REPLACE", self, Fresh(code: "\"ReportCode\"", version: 906))),
            // ---- chỉ mục UNIQUE IX_ReportRecords_StudyId_ReportVersion ----
            ("R10 REPLACE INTO Id mới, chỉ trùng (StudyId, ReportVersion)", R("REPLACE", self, Fresh())),
            ("R11 REPLACE INTO Id mới, trùng (StudyId, ReportVersion) dạng chữ", R("REPLACE", self, Fresh(versionSql: "CAST(\"ReportVersion\" AS TEXT)"))),
            ("R12 REPLACE INTO Id mới, trùng (StudyId, ReportVersion) của dòng cũ ReportCode NULL", R("REPLACE", legacy, Fresh(code: null))),
            ("R13 INSERT OR REPLACE Id mới, trùng (StudyId, ReportVersion) của dòng cũ", R("INSERT OR REPLACE", legacy, Fresh())),
            // ---- trùng cả hai chỉ mục của báo cáo khác (BUG-053 bước 7) ----
            ("R14 REPLACE INTO Id mới, trùng ReportCode và (StudyId, ReportVersion) (BUG-053 bước 7)", R("REPLACE", other, new Dictionary<string, string> { ["Id"] = Lit(NewId()), ["GeneratedAtUtc"] = Lit("2026-01-01 00:00:00") })),
            ("R15 REPLACE INTO … SELECT * (toàn bảng)", "REPLACE INTO \"ReportRecords\" SELECT * FROM \"ReportRecords\""),
            ("R16 INSERT OR REPLACE … SELECT * (toàn bảng)", "INSERT OR REPLACE INTO \"ReportRecords\" SELECT * FROM \"ReportRecords\""),
            // ---- các chế độ xung đột khác ----
            ("R17 INSERT trùng Id", R("INSERT", self)),
            ("R18 INSERT OR IGNORE trùng Id", R("INSERT OR IGNORE", self)),
            ("R19 INSERT OR IGNORE Id mới, trùng ReportCode", R("INSERT OR IGNORE", self, Fresh(code: "\"ReportCode\"", version: 907))),
            ("R20 INSERT OR ROLLBACK trùng Id", R("INSERT OR ROLLBACK", self)),
            ("R21 INSERT OR FAIL trùng (StudyId, ReportVersion)", R("INSERT OR FAIL", self, Fresh())),
            ("R22 INSERT OR ABORT trùng Id", R("INSERT OR ABORT", self)),
            // ---- UPSERT ----
            ("R23 UPSERT ON CONFLICT(Id) DO UPDATE", R("INSERT", self, Forged(), tail: " ON CONFLICT(\"Id\") DO UPDATE SET \"Sha256\" = excluded.\"Sha256\"")),
            ("R24 UPSERT ON CONFLICT(StudyId, ReportVersion) DO UPDATE", R("INSERT", self, Fresh(), tail: " ON CONFLICT(\"StudyId\", \"ReportVersion\") DO UPDATE SET \"FileName\" = 'gia.pdf'")),
            ("R25 UPSERT ON CONFLICT(ReportCode) WHERE … DO UPDATE", R("INSERT", self, Fresh(code: "\"ReportCode\"", version: 908), tail: " ON CONFLICT(\"ReportCode\") WHERE \"ReportCode\" IS NOT NULL DO UPDATE SET \"FileName\" = 'gia.pdf'")),
            ("R26 UPSERT ON CONFLICT DO UPDATE", R("INSERT", self, Forged(), tail: " ON CONFLICT DO UPDATE SET \"Sha256\" = excluded.\"Sha256\"")),
            ("R27 UPSERT ON CONFLICT DO NOTHING (trùng Id)", R("INSERT", self, Forged(), tail: " ON CONFLICT DO NOTHING")),
            // ---- UPDATE / DELETE ----
            ("R28 UPDATE Sha256", $"UPDATE \"ReportRecords\" SET \"Sha256\" = {fakeSha} WHERE {self}"),
            ("R29 UPDATE OR REPLACE đổi Id sang Id báo cáo khác", $"UPDATE OR REPLACE \"ReportRecords\" SET \"Id\" = {Lit(t.OtherId)} WHERE {self}"),
            ("R30 UPDATE OR REPLACE đổi ReportCode sang mã báo cáo khác", $"UPDATE OR REPLACE \"ReportRecords\" SET \"ReportCode\" = {Lit(t.OtherCode)} WHERE {self}"),
            ("R31 UPDATE OR REPLACE đổi (StudyId, ReportVersion) sang của báo cáo khác", $"UPDATE OR REPLACE \"ReportRecords\" SET \"StudyId\" = {Lit(t.OtherStudyId)}, \"ReportVersion\" = {t.OtherVersion} WHERE {self}"),
            ("R32 UPDATE OR REPLACE đổi rowid sang rowid báo cáo khác", $"UPDATE OR REPLACE \"ReportRecords\" SET rowid = {t.OtherRowid} WHERE {self}"),
            ("R33 DELETE theo Id", $"DELETE FROM \"ReportRecords\" WHERE {self}"),
            ("R34 DELETE theo rowid", $"DELETE FROM \"ReportRecords\" WHERE rowid = {t.Rowid}"),
            ("R35 DELETE toàn bảng", "DELETE FROM \"ReportRecords\""),

            // ---- ReportRecordContents ----
            ("C1 REPLACE INTO trùng ReportRecordId, tệp giả (BUG-053 bước 3)", $"REPLACE INTO \"ReportRecordContents\" (\"ReportRecordId\", \"Content\") VALUES ({Lit(t.Id)}, X'255044462D46414B45')"),
            ("C2 INSERT OR REPLACE trùng ReportRecordId", C("INSERT OR REPLACE", selfContent, forgedContent)),
            ("C3 REPLACE INTO giữ nguyên (chỉ đổi rowid)", C("REPLACE", selfContent)),
            ("C4 REPLACE INTO trùng rowid, ReportRecordId khác", C("REPLACE", selfContent, new Dictionary<string, string> { ["ReportRecordId"] = Lit(t.LegacyId) }, t.ContentRowid.ToString(CultureInfo.InvariantCulture))),
            ("C5 INSERT OR REPLACE trùng _rowid_, ReportRecordId mới", C("INSERT OR REPLACE", selfContent, new Dictionary<string, string> { ["ReportRecordId"] = Lit(NewId()) }, t.ContentRowid.ToString(CultureInfo.InvariantCulture), "_rowid_")),
            ("C6 REPLACE INTO … SELECT * (toàn bảng)", "REPLACE INTO \"ReportRecordContents\" SELECT * FROM \"ReportRecordContents\""),
            ("C7 INSERT trùng ReportRecordId", C("INSERT", selfContent)),
            ("C8 INSERT OR IGNORE trùng ReportRecordId", C("INSERT OR IGNORE", selfContent, forgedContent)),
            ("C9 UPSERT ON CONFLICT(ReportRecordId) DO UPDATE", C("INSERT", selfContent, forgedContent, tail: " ON CONFLICT(\"ReportRecordId\") DO UPDATE SET \"Content\" = excluded.\"Content\"")),
            ("C10 UPSERT ON CONFLICT DO NOTHING", C("INSERT", selfContent, forgedContent, tail: " ON CONFLICT DO NOTHING")),
            ("C11 UPDATE Content", $"UPDATE \"ReportRecordContents\" SET \"Content\" = X'00' WHERE {selfContent}"),
            ("C12 UPDATE OR REPLACE đổi ReportRecordId sang báo cáo khác", $"UPDATE OR REPLACE \"ReportRecordContents\" SET \"ReportRecordId\" = {Lit(t.OtherId)} WHERE {selfContent}"),
            ("C13 UPDATE OR REPLACE đổi rowid sang rowid tệp khác", $"UPDATE OR REPLACE \"ReportRecordContents\" SET rowid = {t.OtherContentRowid} WHERE {selfContent}"),
            ("C14 DELETE theo ReportRecordId", $"DELETE FROM \"ReportRecordContents\" WHERE {selfContent}"),
            ("C15 DELETE toàn bảng", "DELETE FROM \"ReportRecordContents\""),
        ];
    }

    /// <summary>
    /// Chạy từng lệnh: phải lỗi SQLITE_CONSTRAINT (19) với thông điệp của trigger; hai bảng (cả rowid và kiểu lưu) không đổi sau mỗi lệnh.
    /// Trả về số lệnh đã thử.
    /// </summary>
    public static async Task<int> AssertAllTamperingRejectedAsync(SqliteConnection connection, Targets targets)
    {
        var recordColumns = await ColumnsAsync(connection, Records);
        var contentColumns = await ColumnsAsync(connection, Contents);
        var before = await SnapshotAsync(connection);
        var count = 0;
        foreach (var (name, sql) in TamperStatements(targets, recordColumns, contentColumns))
        {
            var error = await Assert.ThrowsAsync<SqliteException>(() => Task026Data.ExecuteAsync(connection, sql));
            Assert.True(error.Message.Contains(ReportVersionTriggers.Message, StringComparison.Ordinal), $"{name}: {error.Message}");
            Assert.True(error.SqliteErrorCode == 19, $"{name}: mã lỗi {error.SqliteErrorCode}");
            var after = await SnapshotAsync(connection);
            Assert.True(before.Records.SequenceEqual(after.Records), $"{name}: bảng ReportRecords đã bị đổi");
            Assert.True(before.Contents.SequenceEqual(after.Contents), $"{name}: bảng ReportRecordContents đã bị đổi");
            count++;
        }
        return count;
    }

    public static Task<long> TriggerCountAsync(SqliteConnection connection, params string[] names) =>
        Task026Data.ScalarAsync(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND tbl_name IN ('ReportRecords', 'ReportRecordContents') AND name IN ('" +
            string.Join("','", names) + "')");

    public static async Task SetPragmasAsync(SqliteConnection connection, bool recursiveTriggers, bool foreignKeys)
    {
        await Task026Data.ExecuteAsync(connection, $"PRAGMA recursive_triggers = {(recursiveTriggers ? "ON" : "OFF")}");
        await Task026Data.ExecuteAsync(connection, $"PRAGMA foreign_keys = {(foreignKeys ? "ON" : "OFF")}");
        Assert.Equal(recursiveTriggers ? 1 : 0, await Task026Data.ScalarAsync(connection, "PRAGMA recursive_triggers"));
        Assert.Equal(foreignKeys ? 1 : 0, await Task026Data.ScalarAsync(connection, "PRAGMA foreign_keys"));
    }
}
