using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Auditing;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Infrastructure.DependencyInjection;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Hosting;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task031;
using MSA.Analyzer.Web.Hosting;
using MSA.Backup;

namespace MSA.Analyzer.Tests.Task039;

/// <summary>
/// TASK-039 mục 2 (R2-1..R2-10): lệnh <c>recompute-study-status</c> và dịch vụ <see cref="StudyStatusRecomputeService"/>.
/// </summary>
public sealed class RecomputeStudyStatusTests
{
    private static async Task ExecAsync(Task031Db database, string sql)
    {
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static string Key(Guid id) => id.ToString().ToUpperInvariant();

    /// <summary>Đặt trạng thái như dữ liệu trước DEV-FIX-027A (kết nối ngoài, không qua dịch vụ).</summary>
    private static Task SetLegacyStateAsync(Task031Db database, Guid id, StudyStatus status, bool outdated = true, bool archived = false) =>
        ExecAsync(database, $"UPDATE AnalysisStudies SET Status = '{status}', AnalysisOutdated = {(outdated ? 1 : 0)}, IsArchived = {(archived ? 1 : 0)} WHERE Id = '{Key(id)}'");

    private sealed record Cases(Guid DraftFull, Guid DraftMissing, Guid DataReady, Guid Archived, Guid AnalyzedNoRun, Guid WithRun, Guid TypeChanged,
        Guid NotOutdated);

    /// <summary>Bảng ca của §2.3 (tiêu chí R2-3/R2-4).</summary>
    private static async Task<Cases> SeedCasesAsync(Task031Db database)
    {
        var (draftFull, _, _) = await database.SeedGrrAsync("RC-A-DRAFT-DU");
        await SetLegacyStateAsync(database, draftFull, StudyStatus.Draft);
        Guid draftMissing;
        await using (var db = database.Context()) draftMissing = await new StudyService(db).CreateAsync(Task031Db.GrrRequest("RC-B-DRAFT-THIEU"));
        await SetLegacyStateAsync(database, draftMissing, StudyStatus.Draft);
        var (dataReady, _, _) = await database.SeedArrAsync("RC-C-READY");
        await SetLegacyStateAsync(database, dataReady, StudyStatus.DataReady);
        var (archived, _, _) = await database.SeedGrrAsync("RC-D-LUUTRU");
        await SetLegacyStateAsync(database, archived, StudyStatus.Draft, archived: true);
        var (analyzedNoRun, _, _) = await database.SeedGrrAsync("RC-E-BATTHUONG");
        await SetLegacyStateAsync(database, analyzedNoRun, StudyStatus.Analyzed);
        var (withRun, token, version) = await database.SeedGrrAsync("RC-F-CORUN");
        await using (var db = database.Context()) await new GrrWorksheetService(db).AnalyzeAsync(withRun, token, version, default);
        await SetLegacyStateAsync(database, withRun, StudyStatus.DataReady);
        // Có run GR&R, đổi loại sang AR&R: không có run cùng loại → được chọn.
        var (typeChanged, t2, v2) = await database.SeedGrrAsync("RC-G-DOILOAI");
        await using (var db = database.Context())
        {
            await new GrrWorksheetService(db).AnalyzeAsync(typeChanged, t2, v2, default);
            var current = (await database.StudyAsync(typeChanged)).Token;
            var request = Task031Db.GrrRequest("RC-G-DOILOAI");
            request.Type = StudyType.Arr;
            request.AnalysisMethod = AnalysisMethodCatalog.AttributeAgreement;
            request.LowerSpecificationLimit = request.UpperSpecificationLimit = null;
            await new StudyService(db).UpdateAsync(typeChanged, request, current);
        }
        await SetLegacyStateAsync(database, typeChanged, StudyStatus.Draft);
        var (notOutdated, _, _) = await database.SeedGrrAsync("RC-H-KHONGCO");
        return new(draftFull, draftMissing, dataReady, archived, analyzedNoRun, withRun, typeChanged, notOutdated);
    }

    private static async Task<Dictionary<string, List<string>>> DumpAllAsync(Task031Db database)
    {
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var tables = new List<string>();
        await using (var list = connection.CreateCommand())
        {
            list.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
            await using var reader = await list.ExecuteReaderAsync();
            while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
        }
        var dump = new Dictionary<string, List<string>>();
        foreach (var table in tables) dump[table] = await Task026Data.DumpAsync(connection, table);
        return dump;
    }

    private static List<string> Without(IEnumerable<string> rows, params string[] columns) =>
        rows.Select(r => string.Join("|", r.Split('|').Where(c => !columns.Any(name => c.StartsWith(name + "=", StringComparison.Ordinal))))).ToList();

    [Fact]
    public async Task Apply_TableOfCases_ChangesOnlySelectedStudies_StatusAndFlag_OneEventEach()
    {
        await using var database = await Task031Db.CreateAsync();
        var c = await SeedCasesAsync(database);
        var before = await DumpAllAsync(database);

        StudyStatusRecomputeResult preview, applied;
        await using (var db = database.Context()) preview = await new StudyStatusRecomputeService(db).PreviewAsync();
        Assert.Equal(before, await DumpAllAsync(database)); // xem trước không ghi
        await using (var db = database.Context()) applied = await new StudyStatusRecomputeService(db).ApplyAsync();

        foreach (var result in new[] { preview, applied })
        {
            var byId = result.Items.ToDictionary(x => x.StudyId);
            Assert.Equal(6, byId.Count);
            Assert.DoesNotContain(c.WithRun, byId.Keys);
            Assert.DoesNotContain(c.NotOutdated, byId.Keys);
            Assert.Equal((StudyStatusRecomputeKind.Change, StudyStatus.DataReady), (byId[c.DraftFull].Kind, byId[c.DraftFull].NewStatus));
            Assert.Equal((StudyStatusRecomputeKind.Change, StudyStatus.Draft), (byId[c.DraftMissing].Kind, byId[c.DraftMissing].NewStatus));
            Assert.Equal((StudyStatusRecomputeKind.Change, StudyStatus.DataReady), (byId[c.DataReady].Kind, byId[c.DataReady].NewStatus));
            Assert.Equal(StudyStatusRecomputeKind.SkippedArchived, byId[c.Archived].Kind);
            Assert.Equal(StudyStatusRecomputeKind.Anomaly, byId[c.AnalyzedNoRun].Kind);
            Assert.Equal((StudyStatusRecomputeKind.Change, StudyStatus.Draft), (byId[c.TypeChanged].Kind, byId[c.TypeChanged].NewStatus));
            Assert.All(result.Items.Where(x => x.Kind == StudyStatusRecomputeKind.Change), x => Assert.True(x.OldOutdated && !x.NewOutdated));
            Assert.Equal((4, 1, 1), (result.Changed, result.SkippedArchived, result.Anomalies));
            // Thứ tự theo mã (khớp câu SELECT xem trước §2.4).
            Assert.Equal(result.Items.Select(x => x.Code).Order(StringComparer.OrdinalIgnoreCase), result.Items.Select(x => x.Code));
        }

        // R2-5: chỉ Status và AnalysisOutdated của 4 Study được chọn đổi; mọi bảng khác giữ nguyên (AuditEvents chỉ thêm 4 dòng).
        var after = await DumpAllAsync(database);
        foreach (var table in before.Keys.Where(t => t is not ("AnalysisStudies" or "AuditEvents")))
            Assert.Equal(before[table], after[table]);
        Assert.Equal(Without(before["AnalysisStudies"], "Status", "AnalysisOutdated"), Without(after["AnalysisStudies"], "Status", "AnalysisOutdated"));
        Assert.Equal(before["AuditEvents"].Count + 4, after["AuditEvents"].Count);
        Assert.Empty(before["AuditEvents"].Except(after["AuditEvents"]));
        foreach (var (id, status, outdated) in new[]
                 {
                     (c.DraftFull, StudyStatus.DataReady, false), (c.DraftMissing, StudyStatus.Draft, false), (c.DataReady, StudyStatus.DataReady, false),
                     (c.Archived, StudyStatus.Draft, true), (c.AnalyzedNoRun, StudyStatus.Analyzed, true), (c.WithRun, StudyStatus.DataReady, true),
                     (c.TypeChanged, StudyStatus.Draft, false)
                 })
        {
            var s = await database.StudyAsync(id);
            Assert.Equal((status, outdated), (s.Status, s.Outdated));
        }

        // R2-6: đúng 1 sự kiện mỗi Study đổi, người thực hiện là hệ thống, Details đúng.
        await using (var db = database.Context())
        {
            var events = await db.AuditEvents.AsNoTracking().Where(x => x.Action == AuditActions.StudyStatusRecompute).ToListAsync();
            Assert.Equal(new[] { c.DraftFull, c.DraftMissing, c.DataReady, c.TypeChanged }.Order(), events.Select(x => x.StudyId!.Value).Order());
            Assert.All(events, e =>
            {
                Assert.True(AuditTrail.IsSystemEvent(e.UserId, e.UserName, e.ClientIp, e.Action));
                Assert.Equal(AuditOutcomes.Success, e.Outcome);
                using var details = JsonDocument.Parse(e.Details);
                Assert.True(details.RootElement.GetProperty("oldOutdated").GetBoolean());
                Assert.False(details.RootElement.GetProperty("newOutdated").GetBoolean());
                Assert.Equal("recompute-study-status", details.RootElement.GetProperty("tool").GetString());
            });
            var draftFull = events.Single(x => x.StudyId == c.DraftFull);
            using var json = JsonDocument.Parse(draftFull.Details);
            Assert.Equal(("Draft", "DataReady"), (json.RootElement.GetProperty("oldStatus").GetString(), json.RootElement.GetProperty("newStatus").GetString()));
            Assert.Equal("Tính lại trạng thái nghiên cứu (công cụ)", AuditActions.DisplayName(AuditActions.StudyStatusRecompute));
            Assert.Contains(AuditActions.StudyStatusRecompute, AuditActions.All);
        }

        // R2-9: lần hai → 0 Study đổi (lũy đẳng), không thêm sự kiện.
        await using (var db = database.Context())
        {
            var second = await new StudyStatusRecomputeService(db).ApplyAsync();
            Assert.Equal((0, 1, 1), (second.Changed, second.SkippedArchived, second.Anomalies));
        }
        Assert.Equal(after, await DumpAllAsync(database));
    }

    [Fact]
    public async Task Apply_RereadsSelectionInsideTransaction_AndRollbackLeavesNoEvents()
    {
        await using var database = await Task031Db.CreateAsync();
        var (a, token, version) = await database.SeedGrrAsync("RC-REREAD");
        await SetLegacyStateAsync(database, a, StudyStatus.Draft);
        var (b, _, _) = await database.SeedGrrAsync("RC-ROLLBACK");
        await SetLegacyStateAsync(database, b, StudyStatus.Draft);
        await using (var db = database.Context())
            Assert.Equal(2, (await new StudyStatusRecomputeService(db).PreviewAsync()).Changed);
        // Người khác phân tích A sau khi xem trước: A có run → không còn khớp điều kiện, không bị sửa nhầm.
        await using (var db = database.Context()) await new GrrWorksheetService(db).AnalyzeAsync(a, token, version, default);
        var analyzed = await database.StudyAsync(a);

        // Giao dịch lỗi (trigger từ chối UPDATE): không có sự kiện nào, trạng thái giữ nguyên.
        await ExecAsync(database, "CREATE TRIGGER RejectRecompute BEFORE UPDATE OF Status ON AnalysisStudies BEGIN SELECT RAISE(ABORT, 'test'); END;");
        await using (var db = database.Context())
            await Assert.ThrowsAsync<DbUpdateException>(() => new StudyStatusRecomputeService(db).ApplyAsync());
        await using (var db = database.Context())
            Assert.Equal(0, await db.AuditEvents.CountAsync(x => x.Action == AuditActions.StudyStatusRecompute));
        Assert.Equal((StudyStatus.Draft, true), ((await database.StudyAsync(b)).Status, (await database.StudyAsync(b)).Outdated));
        await ExecAsync(database, "DROP TRIGGER RejectRecompute");

        await using (var db = database.Context())
        {
            var result = await new StudyStatusRecomputeService(db).ApplyAsync();
            Assert.Equal([b], result.Items.Select(x => x.StudyId));
        }
        Assert.Equal(analyzed, await database.StudyAsync(a));
        Assert.Equal((StudyStatus.DataReady, false), ((await database.StudyAsync(b)).Status, (await database.StudyAsync(b)).Outdated));
    }

    // ---------- Lệnh (trong tiến trình test) ----------

    private sealed record CommandResult(int Exit, string Output, string Error);

    private static async Task<CommandResult> CommandAsync(string connectionString, string? stdin, Func<string, string?>? running, params string[] args)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AnalyzerDatabase"] = connectionString
        }).Build();
        await using var services = new ServiceCollection().AddLogging().AddAnalyzerInfrastructure(configuration, "Production").BuildServiceProvider();
        var output = new StringWriter();
        var error = new StringWriter();
        var exit = await RecomputeStatusCommand.RunAsync(services, connectionString, [RecomputeStatusCommand.Name, .. args],
            new StringReader(stdin ?? ""), output, error, running ?? (_ => null));
        return new(exit, output.ToString(), error.ToString());
    }

    private static string FileSha(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string DatabaseFile(Task031Db database) => new SqliteConnectionStringBuilder(database.ConnectionString).DataSource;

    [Fact]
    public async Task Command_PreviewWritesNothing_ApplyNeedsConfirmation_SecondRunChangesNothing()
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, _, _) = await database.SeedGrrAsync("RC-CMD");
        await SetLegacyStateAsync(database, id, StudyStatus.Draft);
        SqliteConnection.ClearAllPools();
        var file = DatabaseFile(database);
        var sha = FileSha(file);
        var dump = await DumpAllAsync(database);

        var preview = await CommandAsync(database.ConnectionString, null, null);
        Assert.True(preview.Exit == 0, preview.Output + preview.Error);
        Assert.Contains("Chế độ xem trước: chưa ghi gì vào CSDL.", preview.Output);
        Assert.Contains("RC-CMD | GR&R | sẽ đổi: trạng thái Bản nháp → Sẵn sàng dữ liệu; cờ lỗi thời có → không", preview.Output);
        Assert.Contains("Tổng kết: sẽ đổi 1 Study; bỏ qua (đã lưu trữ) 0; bất thường 0.", preview.Output);
        Assert.Equal(sha, FileSha(file));
        Assert.Equal(dump, await DumpAllAsync(database));

        // R2-7: không --yes, trả lời khác CO → mã 2, không ghi.
        var refused = await CommandAsync(database.ConnectionString, "khong", null, "--apply");
        Assert.Equal(2, refused.Exit);
        Assert.Contains("Gõ CO để tiếp tục", refused.Output);
        Assert.Contains("Đã hủy vì không xác nhận. Không ghi gì.", refused.Error);
        Assert.Equal(dump, await DumpAllAsync(database));
        var empty = await CommandAsync(database.ConnectionString, null, null, "--apply");
        Assert.Equal(2, empty.Exit);
        Assert.Equal(dump, await DumpAllAsync(database));

        var confirmed = await CommandAsync(database.ConnectionString, " co ", null, "--apply");
        Assert.True(confirmed.Exit == 0, confirmed.Output + confirmed.Error);
        Assert.Contains("RC-CMD | GR&R | đã đổi: trạng thái Bản nháp → Sẵn sàng dữ liệu; cờ lỗi thời có → không", confirmed.Output);
        Assert.Contains("Tổng kết: đã đổi 1 Study; bỏ qua (đã lưu trữ) 0; bất thường 0.", confirmed.Output);
        Assert.Equal((StudyStatus.DataReady, false), ((await database.StudyAsync(id)).Status, (await database.StudyAsync(id)).Outdated));

        // R2-9: lần hai (--yes) → 0 Study đổi, không hỏi, mã 0.
        var after = await DumpAllAsync(database);
        var again = await CommandAsync(database.ConnectionString, null, null, "--apply", "--yes");
        Assert.True(again.Exit == 0, again.Output + again.Error);
        Assert.Contains("Không có Study nào cần tính lại. Không ghi gì.", again.Output);
        Assert.DoesNotContain("Gõ CO", again.Output);
        Assert.Equal(after, await DumpAllAsync(database));
    }

    [Fact]
    public async Task Command_RefusesBadArguments_RunningApplication_PendingMigrations_AndMissingFile()
    {
        await using var database = await Task031Db.CreateAsync();
        var (id, _, _) = await database.SeedGrrAsync("RC-REFUSE");
        await SetLegacyStateAsync(database, id, StudyStatus.Draft);
        var dump = await DumpAllAsync(database);

        var bad = await CommandAsync(database.ConnectionString, null, null, "--force");
        Assert.Equal(2, bad.Exit);
        Assert.Contains("Tham số không hợp lệ: --force", bad.Error);

        // R2-8: ứng dụng còn chạy → --apply từ chối (mã 2); xem trước vẫn chạy.
        var running = await CommandAsync(database.ConnectionString, "CO", _ => "Ứng dụng còn đang chạy trên CSDL này: tiến trình 1.", "--apply", "--yes");
        Assert.Equal(2, running.Exit);
        Assert.Contains("Từ chối --apply: Ứng dụng còn đang chạy", running.Error);
        Assert.Equal(dump, await DumpAllAsync(database));
        Assert.Equal(0, (await CommandAsync(database.ConnectionString, null, _ => "đang chạy")).Exit);

        // Dấu vết thật của tiến trình đang sống (chính tiến trình test) → từ chối với quy tắc mặc định.
        var marker = SqliteInstanceMarker.MarkerPathFor(database.ConnectionString)!;
        var self = Process.GetCurrentProcess();
        await File.WriteAllTextAsync(marker, string.Create(CultureInfo.InvariantCulture,
            $"pid={self.Id}\nmachine={Environment.MachineName}\nstarted={self.StartTime.ToUniversalTime():o}\nupdated={DateTimeOffset.UtcNow:o}\n"));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["ConnectionStrings:AnalyzerDatabase"] = database.ConnectionString }).Build();
        await using (var services = new ServiceCollection().AddLogging().AddAnalyzerInfrastructure(configuration, "Production").BuildServiceProvider())
        {
            var error = new StringWriter();
            Assert.Equal(2, await RecomputeStatusCommand.RunAsync(services, database.ConnectionString,
                [RecomputeStatusCommand.Name, "--apply", "--yes"], new StringReader(""), new StringWriter(), error));
            Assert.Contains($"tiến trình {self.Id}", error.ToString());
        }
        await File.AppendAllTextAsync(marker, "stopped=" + DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture) + "\n");
        Assert.Null(SqliteInstanceMarker.RunningInstance(database.ConnectionString));
        Assert.Equal(dump, await DumpAllAsync(database));

        // R2-2: còn migration chưa áp → mã 2, không ghi (kể cả không tạo bảng/lịch sử migration).
        await using var old = new Task026Database();
        Directory.CreateDirectory(old.Directory);
        await using (var db = old.Context()) await db.GetService<IMigrator>().MigrateAsync(MigrationTests.Task037Migration);
        SqliteConnection.ClearAllPools();
        var oldSha = FileSha(old.FilePath);
        var pending = await CommandAsync(old.ConnectionString, "CO", null, "--apply", "--yes");
        Assert.Equal(2, pending.Exit);
        Assert.Contains(RecomputeStatusCommand.PendingMigrationsMessage, pending.Error);
        Assert.Equal(2, (await CommandAsync(old.ConnectionString, null, null)).Exit);
        Assert.Equal(oldSha, FileSha(old.FilePath));

        // Không có tệp CSDL → mã 2, không tạo tệp.
        var missing = Path.Combine(old.Directory, "khong-co.db");
        var none = await CommandAsync($"Data Source={missing}", null, null);
        Assert.Equal(2, none.Exit);
        Assert.Contains("Không tìm thấy tệp CSDL", none.Error);
        Assert.False(File.Exists(missing));
        SqliteConnection.ClearAllPools();
    }

    /// <summary>R2-8: quy tắc "còn chạy" trùng <c>MSA.Backup restore</c> (<see cref="SqliteBackupTool.RunningInstance"/>) trên cùng tệp dấu vết.</summary>
    [Fact]
    public async Task RunningInstance_MatchesMsaBackupRule()
    {
        var work = TestTempDirectories.Create("msa-task039-");
        try
        {
            var database = Path.Combine(work, "rule.db");
            var connection = $"Data Source={database}";
            var marker = SqliteInstanceMarker.MarkerPathFor(connection)!;
            Assert.Equal(SqliteBackupTool.InstanceMarkerPath(database), marker);
            var self = Process.GetCurrentProcess();
            using var exited = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true, UseShellExecute = false })!;
            await exited.WaitForExitAsync();
            var deadPid = exited.Id;
            var now = DateTimeOffset.UtcNow;
            string M(int pid, string machine, DateTimeOffset started, DateTimeOffset updated, string extra = "") => string.Create(CultureInfo.InvariantCulture,
                $"pid={pid}\nmachine={machine}\nstarted={started:o}\nupdated={updated:o}\n{extra}");
            var cases = new (string Name, string? Content, bool Running)[]
            {
                ("không có tệp", null, false),
                ("tiến trình này còn sống", M(self.Id, Environment.MachineName, self.StartTime.ToUniversalTime(), now), true),
                ("đã dừng (stopped=)", M(self.Id, Environment.MachineName, self.StartTime.ToUniversalTime(), now, $"stopped={now:o}\n"), false),
                ("PID đã thoát", M(deadPid, Environment.MachineName, now.AddMinutes(-1), now), false),
                ("PID bị dùng lại (khởi động sau started + 5 s)", M(self.Id, Environment.MachineName, self.StartTime.ToUniversalTime().AddMinutes(-10), now), false),
                ("máy khác, mới cập nhật", M(4242, "MAY-KHAC-T039", now.AddHours(-1), now.AddSeconds(-30)), true),
                ("máy khác, cũ hơn 120 s", M(4242, "MAY-KHAC-T039", now.AddHours(-1), now.AddMinutes(-5)), false),
                ("sai định dạng (thiếu started)", $"pid={self.Id}\nmachine={Environment.MachineName}\nupdated={now:o}\n", true),
                ("không có pid", "machine=x\n", true),
            };
            foreach (var (name, content, expected) in cases)
            {
                if (content is null) File.Delete(marker);
                else await File.WriteAllTextAsync(marker, content, new UTF8Encoding(false));
                var app = SqliteInstanceMarker.RunningInstance(connection);
                var backup = SqliteBackupTool.RunningInstance(database);
                Assert.True(expected == app is not null, $"{name}: {app}");
                Assert.True(expected == backup is not null, $"{name} (MSA.Backup): {backup}");
            }
        }
        finally
        {
            Directory.Delete(work, true);
        }
    }

    // ---------- Lệnh trên bản build thật (tiến trình con) ----------

    private static async Task<CommandResult> ProcessAsync(string databasePath, string? stdin, params string[] commandArgs)
    {
        var info = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(databasePath)!
        };
        info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "MSA.Analyzer.Web.dll"));
        foreach (var arg in commandArgs) info.ArgumentList.Add(arg);
        foreach (var arg in new[] { "--environment", "Production", "--ConnectionStrings:AnalyzerDatabase", $"Data Source={databasePath}" })
            info.ArgumentList.Add(arg);
        foreach (var name in new[] { "ASPNETCORE_ENVIRONMENT", "DOTNET_ENVIRONMENT", "ASPNETCORE_URLS" }) info.Environment.Remove(name);
        using var process = Process.Start(info)!;
        using var job = ChildProcessJob.Create();
        job.Assign(process);
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        // DEV-FIX-063 (BUG-063): tiến trình con có thể đã thoát (mã 2) mà không đọc stdin; lỗi ghi pipe không làm đỏ ca.
        await ChildProcessInput.WriteLineAndCloseAsync(process, stdin);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await process.WaitForExitAsync(timeout.Token);
        return new(process.ExitCode, await output, await error);
    }

    [Fact]
    public async Task Process_CommandRunsBeforeMigrate_PreviewAndApplyOnRealBuild()
    {
        var work = TestTempDirectories.Create("msa-task039-");
        try
        {
            // CSDL ở lược đồ TASK-037 (thiếu migration TASK-039): lệnh từ chối trước MigrateAsync, tệp không đổi, không có dấu vết tiến trình.
            var old = Path.Combine(work, "old.db");
            var oldOptions = new DbContextOptionsBuilder<MSA.Analyzer.Infrastructure.Data.AnalyzerDbContext>().UseSqlite($"Data Source={old};Pooling=False").Options;
            await using (var db = new MSA.Analyzer.Infrastructure.Data.AnalyzerDbContext(oldOptions))
                await db.GetService<IMigrator>().MigrateAsync(MigrationTests.Task037Migration);
            SqliteConnection.ClearAllPools();
            var oldSha = FileSha(old);
            var refused = await ProcessAsync(old, null, RecomputeStatusCommand.Name);
            Assert.True(refused.Exit == 2, refused.Output + refused.Error);
            Assert.Contains(RecomputeStatusCommand.PendingMigrationsMessage, refused.Error);
            Assert.Equal(oldSha, FileSha(old));
            Assert.False(File.Exists(Path.ChangeExtension(old, ".instance")));

            // CSDL đã nâng cấp, có Study cũ: xem trước (mã 0, tệp không đổi) rồi --apply --yes.
            var current = Path.Combine(work, "current.db");
            var options = new DbContextOptionsBuilder<MSA.Analyzer.Infrastructure.Data.AnalyzerDbContext>().UseSqlite($"Data Source={current};Pooling=False").Options;
            Guid id;
            await using (var db = new MSA.Analyzer.Infrastructure.Data.AnalyzerDbContext(options))
            {
                await db.Database.MigrateAsync();
                id = await new StudyService(db).CreateAsync(Task031Db.GrrRequest("RC-PROC"));
                await db.InWriteTransactionAsync(() => db.Database.ExecuteSqlAsync($"UPDATE AnalysisStudies SET AnalysisOutdated = 1 WHERE Id = {Key(id)}"));
            }
            SqliteConnection.ClearAllPools();
            var sha = FileSha(current);
            var preview = await ProcessAsync(current, null, RecomputeStatusCommand.Name);
            Assert.True(preview.Exit == 0, preview.Output + preview.Error);
            Assert.Contains("RC-PROC | GR&R | sẽ đổi: trạng thái Bản nháp → Bản nháp; cờ lỗi thời có → không", preview.Output);
            Assert.Equal(sha, FileSha(current));
            Assert.False(File.Exists(Path.ChangeExtension(current, ".instance")));

            var apply = await ProcessAsync(current, null, RecomputeStatusCommand.Name, "--apply", "--yes");
            Assert.True(apply.Exit == 0, apply.Output + apply.Error);
            Assert.Contains("Tổng kết: đã đổi 1 Study; bỏ qua (đã lưu trữ) 0; bất thường 0.", apply.Output);
            await using (var db = new MSA.Analyzer.Infrastructure.Data.AnalyzerDbContext(options))
            {
                Assert.False((await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == id)).AnalysisOutdated);
                Assert.Equal(1, await db.AuditEvents.CountAsync(x => x.Action == AuditActions.StudyStatusRecompute && x.StudyId == id));
            }
            var bad = await ProcessAsync(current, null, RecomputeStatusCommand.Name, "--khong-co");
            Assert.Equal(2, bad.Exit);
            SqliteConnection.ClearAllPools();
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(work, true);
        }
    }
}
