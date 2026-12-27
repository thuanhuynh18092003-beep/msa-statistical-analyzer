using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Migrations;
using MSA.Analyzer.Infrastructure.Qr;
using MSA.Analyzer.Tests.DevFix031a;
using MSA.Analyzer.Tests.DevFix053;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task041;
using MSA.Analyzer.Tests.Task035;
using MSA.Analyzer.Tests.Task042;
using static MSA.Analyzer.Tests.Task044.QrSupport;

namespace MSA.Analyzer.Tests.Task044;

/// <summary>
/// TASK-044 (ADR-007 §20, §27.3, §28; AC-QR-12, AC-QR-17): lược đồ năm bảng tem QR, 15 trigger chỉ thêm, ma trận DML × 4 tổ hợp PRAGMA,
/// nâng cấp từ CSDL ở trạng thái <c>accept/TASK-042</c> … <c>8b7cc70</c> (migration cuối <c>AnalysisStudyDeleteAndKeyGuard</c>), Down/Up.
/// </summary>
public sealed class QrSchemaTests
{
    private const string Lookup1 = "AAAAAAAAAAAAAAAAAAAAAAAAAA";

    /// <summary>Một dòng đích (và một dòng khác cùng bảng) cho ma trận DML.</summary>
    public sealed record Target(string Table, string Id, long Rowid, string OtherId, long OtherRowid);

    /// <summary>Dữ liệu gieo: đủ dòng ở cả năm bảng, gồm sự kiện AR&amp;R, tem thay thế (SupersedesLabelId), thu hồi, lượt in.</summary>
    public sealed record Seeded(Target Decision, Target Event, Target Label, Target Revocation, Target Render,
        string RequestEventId, string ArrEventId, string SupersedingLabelId, string UnrevokedLabelId, string ArrRunId, string ArrStudyId)
    {
        public IEnumerable<Target> All => [Decision, Event, Label, Revocation, Render];
    }

    private static string K(Guid id) => id.ToString().ToUpperInvariant();

    private static async Task<long> RowidAsync(SqliteConnection connection, string table, string id) =>
        await Task026Data.ScalarAsync(connection, $"SELECT rowid FROM \"{table}\" WHERE \"Id\" = {ReportGuard.Lit(id)}");

    private static async Task<Target> TargetAsync(SqliteConnection connection, string table, string id, string otherId) =>
        new(table, id, await RowidAsync(connection, table, id), otherId, await RowidAsync(connection, table, otherId));

    internal static async Task<Seeded> SeedAsync(GateDb database, SqliteConnection connection)
    {
        var (s1, r1) = await SeedGrrAsync(database, "QR-DML1");
        var (s2, r2) = await SeedGrrAsync(database, "QR-DML2");
        var first = await RequestAndApproveAsync(database, s1, r1, codes: new LabelCodeGenerator(span => span.Fill(0)));
        var second = await RequestAndApproveAsync(database, s2, r2);
        Assert.True(first.Succeeded && second.Succeeded);
        Guid arrStudy, arrRun;
        await using (var db = database.Context()) (arrStudy, arrRun) = await Task026Data.ArrWithRunAsync(db, "QR-DML-ARR");
        await using var context = database.Context();
        var label1 = await context.Labels.AsNoTracking().SingleAsync(x => x.Id == first.LabelId);
        var label2 = await context.Labels.AsNoTracking().SingleAsync(x => x.Id == second.LabelId);
        Assert.Equal(Lookup1, label1.LookupCode);
        var request1 = await context.QrApprovalEvents.AsNoTracking().SingleAsync(x => x.GrrRunId == r1 && x.Sequence == 1);
        var arrEvent = new QrApprovalEvent
        {
            Id = Guid.NewGuid(), StudyId = arrStudy, ArrRunId = arrRun, Sequence = 1, Action = QrApprovalEvent.Requested, ActorUserId = Engineer,
            ActorUserName = Engineer, OccurredAtUtc = Now.UtcDateTime, CorrelationId = "seed"
        };
        var arrEvent2 = new QrApprovalEvent
        {
            Id = Guid.NewGuid(), StudyId = arrStudy, ArrRunId = arrRun, Sequence = 2, Action = QrApprovalEvent.Withdrawn, ActorUserId = Engineer,
            ActorUserName = Engineer, OccurredAtUtc = Now.UtcDateTime, CorrelationId = "seed"
        };
        var superseding = new Label
        {
            Id = Guid.NewGuid(), StudyId = s1, GrrRunId = r1, LookupCode = new string('B', 26), DisplayNumber = "QR-20261227-0003",
            ApprovalEventId = label1.ApprovalEventId, EligibilityDecisionId = label1.EligibilityDecisionId, Outcome = label1.Outcome,
            ResultText = label1.ResultText, ContentJson = label1.ContentJson, QrPayload = "HTTPS://MSA.NHAMAY.LOCAL/Q/" + new string('B', 26),
            SupersedesLabelId = label1.Id, CreatedAtUtc = Now.UtcDateTime, CreatedByUserId = Approver
        };
        var revocation = new LabelRevocation
        {
            Id = Guid.NewGuid(), LabelId = label1.Id, Scope = "Label", Reason = "Tem bị hỏng, đã in lại", RevokedByUserId = Approver, RevokedAtUtc = Now.UtcDateTime
        };
        LabelRenderEvent Render(Guid label) => new()
        {
            Id = Guid.NewGuid(), LabelId = label, Format = LabelRenderEvent.Formats[0], RenderedByUserId = Engineer, RenderedByUserName = Engineer,
            RenderedAtUtc = Now.UtcDateTime, EligibilityOutcome = "Eligible", CriteriaVersion = "QR-PASS-CRITERIA-v1.2", ConfigFingerprint = new string('a', 64),
            LabelWidthMm = 50m, LabelHeightMm = 30m, CorrelationId = "seed"
        };
        var renders = new[] { Render(label1.Id), Render(label2.Id) };
        await using (var transaction = await context.BeginWriteTransactionAsync())
        {
            context.QrApprovalEvents.AddRange(arrEvent, arrEvent2);
            context.Labels.Add(superseding);
            context.LabelRevocations.Add(revocation);
            context.LabelRenderEvents.AddRange(renders);
            await context.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        var decisions = await context.QrEligibilityDecisions.AsNoTracking().OrderBy(x => x.EvaluatedAtUtc).Select(x => x.Id).ToListAsync();
        var approved = await context.QrApprovalEvents.AsNoTracking().Where(x => x.Action == QrApprovalEvent.Approved).Select(x => x.Id).ToListAsync();
        var revocation2 = new LabelRevocation
        {
            Id = Guid.NewGuid(), LabelId = label2.Id, Scope = "Label", Reason = "Thu hồi thử nghiệm", RevokedByUserId = Approver, RevokedAtUtc = Now.UtcDateTime
        };
        await using (var transaction = await context.BeginWriteTransactionAsync())
        {
            context.LabelRevocations.Add(revocation2);
            await context.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        return new Seeded(
            await TargetAsync(connection, "QrEligibilityDecisions", K(decisions[0]), K(decisions[^1])),
            await TargetAsync(connection, "QrApprovalEvents", K(approved[0]), K(approved[1])),
            await TargetAsync(connection, "Labels", K(label1.Id), K(label2.Id)),
            await TargetAsync(connection, "LabelRevocations", K(revocation.Id), K(revocation2.Id)),
            await TargetAsync(connection, "LabelRenderEvents", K(renders[0].Id), K(renders[1].Id)),
            K(request1.Id), K(arrEvent.Id), K(superseding.Id), K(superseding.Id), K(arrRun), K(arrStudy));
    }

    /// <summary>Cột văn bản dùng để giả mạo nội dung trong từng bảng.</summary>
    private static string ForgeColumn(string table) => table switch
    {
        "QrEligibilityDecisions" => "Outcome",
        "QrApprovalEvents" => "Reason",
        "Labels" => "ResultText",
        "LabelRevocations" => "Reason",
        _ => "CorrelationId"
    };

    /// <summary>Thay các cột thuộc chỉ mục UNIQUE (ngoài Id) để dòng chèn chỉ còn đúng một kiểu trùng được kiểm.</summary>
    private static Dictionary<string, string> FreshUniques(string table, Seeded s) => table switch
    {
        "QrApprovalEvents" => new() { ["Sequence"] = "\"Sequence\" + 1000" },
        "Labels" => new() { ["LookupCode"] = ReportGuard.Lit(new string('C', 26)), ["ApprovalEventId"] = ReportGuard.Lit(s.RequestEventId), ["SupersedesLabelId"] = "NULL" },
        "LabelRevocations" => new() { ["LabelId"] = ReportGuard.Lit(s.UnrevokedLabelId) },
        _ => []
    };

    private static Dictionary<string, string> With(Dictionary<string, string> source, params (string Key, string Value)[] extra)
    {
        var copy = new Dictionary<string, string>(source);
        foreach (var (k, v) in extra) copy[k] = v;
        return copy;
    }

    /// <summary>Mọi lệnh sửa/xóa/chèn đè dòng đã có của một bảng tem QR.</summary>
    public static IEnumerable<(string Name, string Sql)> TamperStatements(Target t, string[] columns, Seeded s)
    {
        var table = t.Table;
        var self = $"\"Id\" = {ReportGuard.Lit(t.Id)}";
        var other = $"\"Id\" = {ReportGuard.Lit(t.OtherId)}";
        var forge = ForgeColumn(table);
        string C(string verb, string where, IReadOnlyDictionary<string, string>? o = null, string? rowid = null, string rowidName = "rowid", string tail = "") =>
            ReportGuard.Copy(verb, table, columns, where, o, rowid, rowidName, tail);
        Dictionary<string, string> Forged() => new() { [forge] = "'giả mạo'" };
        Dictionary<string, string> Fresh() => With(FreshUniques(table, s), ("Id", ReportGuard.Lit(ReportGuard.NewId())));
        string R(long rowid) => rowid.ToString(CultureInfo.InvariantCulture);
        var p = table;
        var list = new List<(string, string)>
        {
            // ---- khóa chính Id ----
            ($"{p}-1 REPLACE INTO trùng Id, nội dung giả", C("REPLACE", self, Forged())),
            ($"{p}-2 INSERT OR REPLACE trùng Id", C("INSERT OR REPLACE", self, Forged())),
            ($"{p}-3 REPLACE INTO giữ nguyên mọi cột", C("REPLACE", self)),
            ($"{p}-4 REPLACE chỉ trùng Id (khóa duy nhất khác)", C("REPLACE", self, With(FreshUniques(table, s), (forge, "'giả mạo'")))),
            // ---- rowid tường minh (Id mới, khóa duy nhất mới) ----
            ($"{p}-5 REPLACE INTO trùng rowid", C("REPLACE", self, Fresh(), R(t.Rowid))),
            ($"{p}-6 INSERT OR REPLACE trùng _rowid_", C("INSERT OR REPLACE", self, Fresh(), R(t.Rowid), "_rowid_")),
            ($"{p}-7 INSERT OR REPLACE trùng oid", C("INSERT OR REPLACE", self, Fresh(), R(t.Rowid), "oid")),
            ($"{p}-8 REPLACE INTO trùng rowid dạng chữ", C("REPLACE", self, Fresh(), ReportGuard.Lit(R(t.Rowid)))),
            ($"{p}-9 REPLACE INTO trùng rowid dạng thực N.0", C("REPLACE", self, Fresh(), R(t.Rowid) + ".0")),
            ($"{p}-10 REPLACE INTO rowid biểu thức (SELECT rowid …)", C("REPLACE", self, Fresh(), $"(SELECT rowid FROM \"{table}\" WHERE {other})")),
            ($"{p}-11 INSERT trùng rowid", C("INSERT", self, Fresh(), R(t.Rowid))),
            // ---- toàn bảng, CTE ----
            ($"{p}-12 REPLACE INTO … SELECT * (toàn bảng)", $"REPLACE INTO \"{table}\" SELECT * FROM \"{table}\""),
            ($"{p}-13 INSERT OR REPLACE … SELECT * (toàn bảng)", $"INSERT OR REPLACE INTO \"{table}\" SELECT * FROM \"{table}\""),
            ($"{p}-14 WITH … REPLACE (CTE)", $"WITH s AS (SELECT * FROM \"{table}\" WHERE {self}) REPLACE INTO \"{table}\" SELECT * FROM s"),
            // ---- chế độ xung đột khác ----
            ($"{p}-15 INSERT trùng Id", C("INSERT", self)),
            ($"{p}-16 INSERT OR IGNORE trùng Id", C("INSERT OR IGNORE", self, Forged())),
            ($"{p}-17 INSERT OR ROLLBACK trùng Id", C("INSERT OR ROLLBACK", self)),
            ($"{p}-18 INSERT OR FAIL trùng Id", C("INSERT OR FAIL", self)),
            ($"{p}-19 INSERT OR ABORT trùng Id", C("INSERT OR ABORT", self)),
            // ---- UPSERT ----
            ($"{p}-20 UPSERT ON CONFLICT(Id) DO UPDATE", C("INSERT", self, Forged(), tail: $" ON CONFLICT(\"Id\") DO UPDATE SET \"{forge}\" = excluded.\"{forge}\"")),
            ($"{p}-21 UPSERT ON CONFLICT DO UPDATE", C("INSERT", self, Forged(), tail: $" ON CONFLICT DO UPDATE SET \"{forge}\" = excluded.\"{forge}\"")),
            ($"{p}-22 UPSERT ON CONFLICT DO NOTHING (trùng Id)", C("INSERT", self, Forged(), tail: " ON CONFLICT DO NOTHING")),
            // ---- UPDATE ----
            ($"{p}-23 UPDATE nội dung", $"UPDATE \"{table}\" SET \"{forge}\" = 'giả mạo' WHERE {self}"),
            ($"{p}-24 UPDATE không đổi giá trị", $"UPDATE \"{table}\" SET \"{forge}\" = \"{forge}\""),
            ($"{p}-25 UPDATE OR REPLACE đổi Id sang Id dòng khác", $"UPDATE OR REPLACE \"{table}\" SET \"Id\" = {ReportGuard.Lit(t.OtherId)} WHERE {self}"),
            ($"{p}-26 UPDATE OR REPLACE đổi rowid sang rowid dòng khác", $"UPDATE OR REPLACE \"{table}\" SET rowid = {R(t.OtherRowid)} WHERE {self}"),
            ($"{p}-27 UPDATE OR IGNORE", $"UPDATE OR IGNORE \"{table}\" SET \"{forge}\" = 'giả mạo'"),
            // ---- DELETE ----
            ($"{p}-28 DELETE theo Id", $"DELETE FROM \"{table}\" WHERE {self}"),
            ($"{p}-29 DELETE theo rowid", $"DELETE FROM \"{table}\" WHERE rowid = {R(t.Rowid)}"),
            ($"{p}-30 DELETE toàn bảng", $"DELETE FROM \"{table}\""),
        };
        // ---- chỉ mục UNIQUE (Id mới, không ghi rowid) ----
        IEnumerable<(string, string)> Clash(string name, string where, Dictionary<string, string> o, string conflict, string set) =>
        [
            ($"{p}-{name} INSERT Id mới, trùng khóa duy nhất", C("INSERT", where, o)),
            ($"{p}-{name} REPLACE Id mới, trùng khóa duy nhất", C("REPLACE", where, o)),
            ($"{p}-{name} INSERT OR REPLACE Id mới, trùng khóa duy nhất", C("INSERT OR REPLACE", where, o)),
            ($"{p}-{name} INSERT OR IGNORE Id mới, trùng khóa duy nhất", C("INSERT OR IGNORE", where, o)),
            ($"{p}-{name} UPSERT ON CONFLICT({conflict}) DO UPDATE", C("INSERT", where, o, tail: $" ON CONFLICT({conflict}) DO UPDATE SET {set}")),
            ($"{p}-{name} UPSERT ON CONFLICT DO NOTHING", C("INSERT", where, o, tail: " ON CONFLICT DO NOTHING")),
        ];
        Dictionary<string, string> NewId(params (string, string)[] extra) => With(new() { ["Id"] = ReportGuard.Lit(ReportGuard.NewId()) }, extra);
        switch (table)
        {
            case "QrApprovalEvents":
                list.AddRange(Clash("u1 (GrrRunId, Sequence)", self, NewId(), "\"GrrRunId\", \"Sequence\") WHERE (\"GrrRunId\" IS NOT NULL", "\"Reason\" = 'giả mạo'"));
                list.AddRange(Clash("u2 (ArrRunId, Sequence)", $"\"Id\" = {ReportGuard.Lit(s.ArrEventId)}", NewId(), "\"ArrRunId\", \"Sequence\") WHERE (\"ArrRunId\" IS NOT NULL", "\"Reason\" = 'giả mạo'"));
                list.Add(($"{p}-u3 UPDATE OR REPLACE đổi Sequence trùng sự kiện trước", $"UPDATE OR REPLACE \"{table}\" SET \"Sequence\" = 1 WHERE {self}"));
                break;
            case "Labels":
                list.AddRange(Clash("u1 LookupCode", other, NewId(("ApprovalEventId", ReportGuard.Lit(s.RequestEventId)), ("LookupCode", ReportGuard.Lit(Lookup1))),
                    "\"LookupCode\"", "\"ResultText\" = 'giả mạo'"));
                list.AddRange(Clash("u2 SupersedesLabelId", $"\"Id\" = {ReportGuard.Lit(s.SupersedingLabelId)}", NewId(("LookupCode", ReportGuard.Lit(new string('D', 26)))),
                    "\"SupersedesLabelId\") WHERE (\"SupersedesLabelId\" IS NOT NULL", "\"ResultText\" = 'giả mạo'"));
                list.AddRange(Clash("u3 ApprovalEventId (tem đầu)", self, NewId(("LookupCode", ReportGuard.Lit(new string('E', 26)))),
                    "\"ApprovalEventId\") WHERE (\"SupersedesLabelId\" IS NULL", "\"ResultText\" = 'giả mạo'"));
                list.Add(($"{p}-u4 UPDATE OR REPLACE đổi LookupCode trùng tem khác", $"UPDATE OR REPLACE \"{table}\" SET \"LookupCode\" = {ReportGuard.Lit(Lookup1)} WHERE {other}"));
                break;
            case "LabelRevocations":
                list.AddRange(Clash("u1 LabelId", self, NewId(), "\"LabelId\"", "\"Reason\" = 'giả mạo'"));
                break;
        }
        return list;
    }

    private static async Task<int> AssertMatrixRejectedAsync(SqliteConnection connection, Seeded seeded)
    {
        var before = await AllTablesAsync(connection);
        var count = 0;
        foreach (var target in seeded.All)
        {
            var columns = await ReportGuard.ColumnsAsync(connection, target.Table);
            foreach (var (name, sql) in TamperStatements(target, columns, seeded))
            {
                var error = await Assert.ThrowsAsync<SqliteException>(() => Task026Data.ExecuteAsync(connection, sql));
                Assert.True(error.Message.Contains(QrLabelTriggers.Message, StringComparison.Ordinal), $"{name}: {error.Message}\n{sql}");
                Assert.True(error.SqliteErrorCode == 19, $"{name}: mã lỗi {error.SqliteErrorCode}");
                AssertSameTables(before, await AllTablesAsync(connection), name);
                count++;
            }
        }
        return count;
    }

    /// <summary>Số lệnh của ma trận: 30 lệnh chung × 5 bảng + 13 (sự kiện) + 19 (tem) + 6 (thu hồi).</summary>
    public const int MatrixSize = 30 * 5 + 13 + 19 + 6;

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task EveryTamperStatement_IsRejected_UnderEveryPragmaCombination(bool recursiveTriggers, bool foreignKeys)
    {
        await using var database = await GateDb.CreateAsync();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var seeded = await SeedAsync(database, connection);
        await ReportGuard.SetPragmasAsync(connection, recursiveTriggers, foreignKeys);
        Assert.Equal(MatrixSize, await AssertMatrixRejectedAsync(connection, seeded));
        Assert.Equal("ok", await ReportGuard.TextAsync(connection, "PRAGMA integrity_check"));
        Assert.Equal(0, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM pragma_foreign_key_check"));
    }

    /// <summary>Đối chứng: trigger không chặn chèn dòng mới hợp lệ (Id mới, khóa duy nhất mới, kể cả điều kiện lọc của chỉ mục).</summary>
    [Fact]
    public async Task NewRows_AreStillAccepted_IncludingFilteredIndexBoundaries()
    {
        await using var database = await GateDb.CreateAsync();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var s = await SeedAsync(database, connection);
        await ReportGuard.SetPragmasAsync(connection, recursiveTriggers: true, foreignKeys: true);
        Dictionary<string, string> NewId(params (string, string)[] extra) => With(new() { ["Id"] = ReportGuard.Lit(ReportGuard.NewId()) }, extra);
        async Task Insert(string table, string id, Dictionary<string, string> o) =>
            Assert.Equal(1, await Task026Data.ExecuteAsync(connection,
                ReportGuard.Copy("INSERT", table, await ReportGuard.ColumnsAsync(connection, table), $"\"Id\" = {ReportGuard.Lit(id)}", o)));
        await Insert("QrEligibilityDecisions", s.Decision.Id, NewId());
        await Insert("QrApprovalEvents", s.Event.Id, NewId(("Sequence", "99")));
        // Sequence trùng nhưng run khác loại (GrrRunId NULL → ngoài điều kiện lọc của chỉ mục GRR).
        await Insert("QrApprovalEvents", s.ArrEventId, NewId(("Sequence", "3")));
        // Tem thay thế thứ hai cho cùng sự kiện phê duyệt (SupersedesLabelId khác) → hợp lệ theo chỉ mục lọc.
        await Insert("Labels", s.Label.OtherId, NewId(("LookupCode", ReportGuard.Lit(new string('F', 26))), ("SupersedesLabelId", ReportGuard.Lit(s.Label.OtherId))));
        await Insert("LabelRevocations", s.Revocation.Id, NewId(("LabelId", ReportGuard.Lit(s.SupersedingLabelId))));
        await Insert("LabelRenderEvents", s.Render.Id, NewId());
        // REPLACE/INSERT OR IGNORE của dòng hoàn toàn mới (không trùng gì) vẫn chỉ là chèn.
        Assert.Equal(1, await Task026Data.ExecuteAsync(connection, ReportGuard.Copy("REPLACE", "LabelRenderEvents",
            await ReportGuard.ColumnsAsync(connection, "LabelRenderEvents"), $"\"Id\" = {ReportGuard.Lit(s.Render.Id)}", NewId())));
        Assert.Equal(1, await Task026Data.ExecuteAsync(connection, ReportGuard.Copy("INSERT OR IGNORE", "QrEligibilityDecisions",
            await ReportGuard.ColumnsAsync(connection, "QrEligibilityDecisions"), $"\"Id\" = {ReportGuard.Lit(s.Decision.Id)}", NewId())));
    }

    [Fact]
    public async Task FreshDatabase_HasFiveTables_ThirtyFiveTriggers_ChecksIndexesAndRestrictForeignKeys()
    {
        await using var database = await GateDb.CreateAsync();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using (var db = database.Context())
        {
            Assert.Equal(QrLabelTriggers.MigrationId, (await db.Database.GetAppliedMigrationsAsync()).Last());
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.False(db.Database.HasPendingModelChanges());
        }
        Assert.Equal(RunGuard.ExpectedTriggerNames(), await RunGuard.TriggerNamesAsync(connection));
        Assert.Equal(35, (await RunGuard.TriggerNamesAsync(connection)).Count);
        foreach (var table in QrLabelTriggers.Tables)
        {
            Assert.Equal(1, await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '{table}'"));
            Assert.Equal(3, await Task026Data.ScalarAsync(connection, $"SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND tbl_name = '{table}'"));
            Assert.Equal(QrLabelTriggers.CreateNoUpdate(table).TrimEnd(';'), await RunGuard.TriggerSqlAsync(connection, QrLabelTriggers.NoUpdateName(table)));
            Assert.Equal(QrLabelTriggers.CreateNoDelete(table).TrimEnd(';'), await RunGuard.TriggerSqlAsync(connection, QrLabelTriggers.NoDeleteName(table)));
            Assert.Equal(QrLabelTriggers.CreateNoReplace(table).TrimEnd(';'), await RunGuard.TriggerSqlAsync(connection, QrLabelTriggers.NoReplaceName(table)));
            // Mọi khóa ngoại RESTRICT (không xóa dây chuyền hồ sơ tem).
            await using var fk = connection.CreateCommand();
            fk.CommandText = $"SELECT \"table\", on_delete FROM pragma_foreign_key_list('{table}')";
            await using var reader = await fk.ExecuteReaderAsync();
            var any = false;
            while (await reader.ReadAsync())
            {
                any = true;
                Assert.True(reader.GetString(1) == "RESTRICT", $"{table} → {reader.GetString(0)}: ON DELETE {reader.GetString(1)}");
            }
            Assert.True(any, table + " không có khóa ngoại");
        }
        // Chỉ mục UNIQUE và điều kiện lọc.
        async Task<string> IndexSql(string name) => await ReportGuard.TextAsync(connection, $"SELECT sql FROM sqlite_master WHERE type = 'index' AND name = '{name}'");
        Assert.Contains("UNIQUE", await IndexSql("IX_Labels_LookupCode"), StringComparison.Ordinal);
        Assert.Contains("WHERE \"SupersedesLabelId\" IS NOT NULL", await IndexSql("IX_Labels_SupersedesLabelId"), StringComparison.Ordinal);
        Assert.Contains("WHERE \"SupersedesLabelId\" IS NULL", await IndexSql("IX_Labels_ApprovalEventId_Initial"), StringComparison.Ordinal);
        Assert.Contains("WHERE \"GrrRunId\" IS NOT NULL", await IndexSql("IX_QrApprovalEvents_GrrRunId_Sequence"), StringComparison.Ordinal);
        Assert.Contains("WHERE \"ArrRunId\" IS NOT NULL", await IndexSql("IX_QrApprovalEvents_ArrRunId_Sequence"), StringComparison.Ordinal);
        Assert.Contains("UNIQUE", await IndexSql("IX_LabelRevocations_LabelId"), StringComparison.Ordinal);
        Assert.DoesNotContain("UNIQUE", await IndexSql("IX_Labels_DisplayNumber"), StringComparison.Ordinal);

        // CHECK: đúng một trong hai run; định dạng lượt in.
        var (studyId, runId) = await SeedGrrAsync(database, "QR-CK");
        await using var db2 = database.Context();
        foreach (var (grr, arr) in new (Guid?, Guid?)[] { (null, null), (runId, runId) })
        {
            db2.QrEligibilityDecisions.Add(new QrEligibilityDecision
            {
                Id = Guid.NewGuid(), StudyId = studyId, GrrRunId = grr, ArrRunId = arr, AlgorithmVersion = "x", Stage = "Request", Outcome = "Eligible",
                CriteriaVersion = "x", ConfigFingerprint = new string('0', 64), EvaluatedAtUtc = DateTime.UtcNow
            });
            await using var transaction = await db2.BeginWriteTransactionAsync();
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => db2.SaveChangesAsync());
            Assert.Contains("CK_QrEligibilityDecisions_Run", error.InnerException!.Message, StringComparison.Ordinal);
            await transaction.RollbackAsync();
            db2.ChangeTracker.Clear();
        }
    }

    /// <summary>
    /// Ghi nhận giới hạn của mẫu trigger TASK-041 (<c>NEW.rowid &lt;&gt; -1</c>) trên bảng mới: rowid -1 ghi tường minh không phân biệt được với
    /// rowid tự sinh. Ứng dụng không bao giờ tạo dòng rowid âm; dòng duy nhất có thể bị REPLACE theo rowid -1 là dòng chính kẻ ghi trực tiếp CSDL
    /// đã chèn bằng rowid -1. Dòng ứng dụng tạo (rowid dương) không bị ảnh hưởng.
    /// </summary>
    [Fact]
    public async Task ExplicitRowidMinusOne_OnlyAffectsRowsInsertedOutOfBandWithThatRowid()
    {
        await using var database = await GateDb.CreateAsync();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var s = await SeedAsync(database, connection);
        var table = "LabelRenderEvents";
        var columns = await ReportGuard.ColumnsAsync(connection, table);
        Dictionary<string, string> NewId() => new() { ["Id"] = ReportGuard.Lit(ReportGuard.NewId()) };
        var appRows = await ReportGuard.DumpWithRowidAsync(connection, table);
        Assert.All(appRows, r => Assert.True(long.Parse(r.Split('|')[0].Split(':')[1], CultureInfo.InvariantCulture) > 0));
        // Chèn ngoài ứng dụng với rowid -1 (một dòng mới, chỉ thêm) rồi REPLACE theo rowid -1.
        Assert.Equal(1, await Task026Data.ExecuteAsync(connection, ReportGuard.Copy("INSERT", table, columns, $"\"Id\" = {ReportGuard.Lit(s.Render.Id)}", NewId(), "-1")));
        var outcome = await Record.ExceptionAsync(() => Task026Data.ExecuteAsync(connection,
            ReportGuard.Copy("REPLACE", table, columns, $"\"Id\" = {ReportGuard.Lit(s.Render.Id)}", NewId(), "-1")));
        // Dòng ứng dụng tạo vẫn nguyên dù kết quả REPLACE thế nào.
        var after = await ReportGuard.DumpWithRowidAsync(connection, table);
        Assert.All(appRows, r => Assert.Contains(r, after));
        // OBS-44-2 (ghi vào báo cáo, chuyển solution-architect): REPLACE theo rowid -1 thay được chính dòng chèn ngoài ứng dụng đó.
        Assert.Null(outcome);
    }

    /// <summary>
    /// AC-QR-13 "trùng rowid kể cả 0/âm": dòng có rowid 0 hoặc âm (chèn ngoài ứng dụng) không bị REPLACE/INSERT OR REPLACE theo rowid đó thay thế,
    /// trên cả năm bảng và cả bốn tổ hợp PRAGMA.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ZeroAndNegativeRowids_CannotBeReplaced(bool recursiveTriggers, bool foreignKeys)
    {
        await using var database = await GateDb.CreateAsync();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var s = await SeedAsync(database, connection);
        await ReportGuard.SetPragmasAsync(connection, recursiveTriggers, foreignKeys);
        var count = 0;
        foreach (var target in s.All)
        {
            var columns = await ReportGuard.ColumnsAsync(connection, target.Table);
            var where = $"\"Id\" = {ReportGuard.Lit(target.Id)}";
            foreach (var rowid in new[] { "0", "-5" })
            {
                // Dòng mới (Id mới, khóa duy nhất mới) với rowid 0/âm: chỉ là chèn thêm, được phép.
                var setup = With(FreshUniques(target.Table, s), ("Id", ReportGuard.Lit(ReportGuard.NewId())));
                if (target.Table == "QrApprovalEvents") setup["Sequence"] = rowid == "0" ? "\"Sequence\" + 1000" : "\"Sequence\" + 1500";
                if (target.Table == "Labels")
                {
                    setup["LookupCode"] = ReportGuard.Lit(new string(rowid == "0" ? 'H' : 'J', 26));
                    if (rowid != "0") setup["SupersedesLabelId"] = ReportGuard.Lit(target.OtherId); // tem 2 chưa bị thay thế
                }
                Assert.Equal(1, await Task026Data.ExecuteAsync(connection, ReportGuard.Copy("INSERT", target.Table, columns, where, setup, rowid)));
                var before = await AllTablesAsync(connection);
                foreach (var verb in new[] { "REPLACE", "INSERT OR REPLACE", "INSERT OR IGNORE", "INSERT" })
                {
                    var fresh = With(FreshUniques(target.Table, s), ("Id", ReportGuard.Lit(ReportGuard.NewId())));
                    if (target.Table == "QrApprovalEvents") fresh["Sequence"] = "\"Sequence\" + 2000";
                    if (target.Table == "Labels")
                    {
                        // Chỉ trùng rowid: mã mới, tem đầu của một sự kiện chưa có tem.
                        fresh["LookupCode"] = ReportGuard.Lit(new string('G', 26));
                        fresh["ApprovalEventId"] = ReportGuard.Lit(s.ArrEventId);
                    }
                    if (target.Table == "LabelRevocations") continue; // LabelId duy nhất đã dùng hết cho dòng 0/âm; trùng rowid kiểm ở ma trận chính
                    var sql = ReportGuard.Copy(verb, target.Table, columns, where, fresh, rowid);
                    var error = await Assert.ThrowsAsync<SqliteException>(() => Task026Data.ExecuteAsync(connection, sql));
                    Assert.True(error.SqliteErrorCode == 19 && error.Message.Contains(QrLabelTriggers.Message, StringComparison.Ordinal), $"{target.Table} {verb} rowid {rowid}: {error.Message}");
                    AssertSameTables(before, await AllTablesAsync(connection), $"{target.Table} {verb} rowid {rowid}");
                    count++;
                }
                if (target.Table == "LabelRevocations") break;
            }
        }
        Assert.Equal(4 * 4 * 2, count);
    }

    /// <summary>
    /// Nâng cấp từ CSDL ở trạng thái <c>8b7cc70</c> (migration cuối <c>AnalysisStudyDeleteAndKeyGuard</c>, 20 trigger) có dữ liệu: migration chờ duy
    /// nhất là <c>AddQrLabels</c>; mọi bảng cũ giữ nguyên byte (cả rowid, kiểu lưu); năm bảng mới rỗng; đủ 35 trigger; integrity/foreign key đạt.
    /// Down (bản sao) về TASK-042: đúng 20 trigger, không còn bảng tem, dữ liệu cũ giữ nguyên; Up lại: 35 trigger.
    /// </summary>
    [Fact]
    public async Task Upgrade_FromTask042Database_KeepsAllData_AddsQrTables_AndDownUpOnCopy()
    {
        await using var database = new Task026Database();
        Directory.CreateDirectory(database.Directory);
        await using (var db = database.Context()) await db.GetService<IMigrator>().MigrateAsync(StudyGuardTriggers.MigrationId);
        await using var seedDatabase = await Task026Database.CreateAsync();
        await using var seedConnection = new SqliteConnection(seedDatabase.ConnectionString);
        await seedConnection.OpenAsync();
        await StudyGuard.SeedAsync(seedDatabase.Context, seedConnection, "T44U");
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await LegacySchema.CopyIntersectingAsync(seedDatabase.FilePath, connection);
        var previousTriggers = await RunGuard.TriggerNamesAsync(connection);
        Assert.Equal([.. StudyGuardTriggers.AllGuardNames.Order(StringComparer.Ordinal)], previousTriggers);
        Assert.Equal(0, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'Labels'"));
        var before = await AllTablesAsync(connection);
        Assert.True(before["AnalysisStudies"].Count == 6 && before["GrrAnalysisRuns"].Count == 3 && before["ArrAnalysisRuns"].Count == 2 &&
                    before["ReportRecords"].Count == 1 && before["AuditEvents"].Count > 0 && before["GrrObservations"].Count > 0,
            "dữ liệu cũ: " + string.Join(", ", before.Select(t => $"{t.Key}={t.Value.Count}")));
        var schemaBefore = await SchemaAsync(connection);

        await using (var db = database.Context())
        {
            Assert.Equal([QrLabelTriggers.MigrationId], await db.Database.GetPendingMigrationsAsync());
            await db.Database.MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }
        var after = await AllTablesAsync(connection);
        foreach (var (table, rows) in before)
            Assert.True(rows.SequenceEqual(after[table]) || table == "__EFMigrationsHistory", $"nâng cấp: bảng {table} đã bị đổi");
        Assert.Equal(before["__EFMigrationsHistory"], after["__EFMigrationsHistory"].Take(before["__EFMigrationsHistory"].Count));
        foreach (var table in QrLabelTriggers.Tables) Assert.Empty(after[table]);
        Assert.Equal(RunGuard.ExpectedTriggerNames(), await RunGuard.TriggerNamesAsync(connection));
        Assert.Equal("ok", await ReportGuard.TextAsync(connection, "PRAGMA integrity_check"));
        Assert.Equal(0, await Task026Data.ScalarAsync(connection, "SELECT COUNT(*) FROM pragma_foreign_key_check"));
        // Chỉ bổ sung: mọi đối tượng lược đồ cũ (bảng, chỉ mục, trigger) giữ nguyên câu SQL.
        var schemaAfter = await SchemaAsync(connection);
        foreach (var (name, sql) in schemaBefore) Assert.True(schemaAfter.TryGetValue(name, out var now) && now == sql, $"đối tượng lược đồ cũ {name} đã đổi");
        Assert.All(schemaAfter.Keys.Except(schemaBefore.Keys), name => Assert.True(
            QrLabelTriggers.Tables.Any(t => name.Contains(t, StringComparison.Ordinal)) || name.StartsWith("sqlite_autoindex_", StringComparison.Ordinal),
            "đối tượng mới ngoài phạm vi: " + name));

        var downCopy = Path.Combine(database.Directory, "down.db");
        await using (var copy = new SqliteConnection($"Data Source={downCopy};Pooling=False"))
        {
            await copy.OpenAsync();
            connection.BackupDatabase(copy);
        }
        var downOptions = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite($"Data Source={downCopy};Pooling=False").Options;
        await using (var db = new AnalyzerDbContext(downOptions)) await db.GetService<IMigrator>().MigrateAsync(StudyGuardTriggers.MigrationId);
        await using (var down = new SqliteConnection($"Data Source={downCopy};Pooling=False"))
        {
            await down.OpenAsync();
            Assert.Equal(previousTriggers, await RunGuard.TriggerNamesAsync(down));
            Assert.Equal(schemaBefore, await SchemaAsync(down));
            var afterDown = await AllTablesAsync(down);
            foreach (var (table, rows) in before) Assert.True(rows.SequenceEqual(afterDown[table]), $"Down: bảng {table} đã bị đổi");
        }
        await using (var db = new AnalyzerDbContext(downOptions)) await db.Database.MigrateAsync();
        await using (var up = new SqliteConnection($"Data Source={downCopy};Pooling=False"))
        {
            await up.OpenAsync();
            Assert.Equal(RunGuard.ExpectedTriggerNames(), await RunGuard.TriggerNamesAsync(up));
        }
        SqliteConnection.ClearAllPools();
    }

    private static async Task<Dictionary<string, string>> SchemaAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name, COALESCE(sql, '') FROM sqlite_master WHERE name NOT LIKE '__EFMigrations%' ORDER BY name";
        await using var reader = await command.ExecuteReaderAsync();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        while (await reader.ReadAsync()) result[reader.GetString(0)] = reader.GetString(1);
        return result;
    }
}
