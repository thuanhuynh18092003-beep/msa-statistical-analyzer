using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Tests.DevFix067;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task032;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.DevFix085;

/// <summary>
/// DEV-FIX-085 (QS-076-1, ADR-004 §4.7 mục 15, phương án P3): câu gợi ý cố định theo mã lỗi SQLite ở cuối dòng mã 1 của hai lệnh một lần. Bộ che không
/// đổi: văn bản của SQLite vẫn là <c>'…'</c>.
/// </summary>
public sealed class DevFix085CommandTests
{
    private const string Cs = "--ConnectionStrings:AnalyzerDatabase";
    private const string Password = "Mat-khau-kiem-thu-085";
    private const string Locked = " Gợi ý: CSDL đang bị khóa; dừng ứng dụng và công cụ khác đang mở tệp rồi chạy lại.";
    private const string ReadOnly = " Gợi ý: CSDL chỉ đọc; kiểm quyền ghi vào tệp và thư mục chứa tệp, và Mode= trong chuỗi kết nối.";
    private const string Disk = " Gợi ý: lỗi đọc/ghi ổ đĩa hoặc đầy ổ; kiểm ổ đĩa rồi chạy lại.";
    private const string Corrupt = " Gợi ý: tệp CSDL hỏng; không sửa tay, khôi phục từ bản sao lưu theo backup-restore.md.";
    private const string CannotOpen = " Gợi ý: không mở được tệp ở dòng \"CSDL:\"; kiểm đường dẫn và quyền.";
    private const string Constraint = " Gợi ý: CSDL từ chối ghi do ràng buộc hoặc trigger; báo bộ phận phát triển.";
    private const string NotADatabase = " Gợi ý: tệp ở dòng \"CSDL:\" không phải CSDL SQLite; kiểm lại đường dẫn.";

    private static string Describe(Exception e, params string[] secrets) =>
        CommandHostFailure.DescribeUnexpected("Câu", e, CommandLineArguments.Parse([AdminCommand.Name]), _ => null, extraSecrets: secrets);

    /// <summary>Tiêu chí 1, 3, 5: gợi ý theo mã số; mã ngoài bảng và lỗi không phải SQLite giữ dòng cũ từng ký tự.</summary>
    [Theory]
    [InlineData(5, Locked)]
    [InlineData(6, Locked)]
    [InlineData(8, ReadOnly)]
    [InlineData(10, Disk)]
    [InlineData(13, Disk)]
    [InlineData(11, Corrupt)]
    [InlineData(14, CannotOpen)]
    [InlineData(19, Constraint)]
    [InlineData(26, NotADatabase)]
    [InlineData(1, "")]
    [InlineData(0, "")]
    [InlineData(17, "")]
    public void Hint_DependsOnErrorCodeOnly(int code, string hint)
    {
        // Văn bản cố tình nói về lỗi khác: chọn theo văn bản sẽ ra gợi ý sai.
        foreach (var text in new[] { "file is not a database", "database is locked", "van-ban-la" })
        {
            var sqlite = new SqliteException($"SQLite Error {code}: '{text}'.", code);
            Assert.Equal($"Câu (Chi tiết: SqliteException: SQLite Error {code}: '…'.).{hint}", Describe(sqlite));
            Assert.Equal($"Câu (Chi tiết: DbUpdateException: lỗi lưu).{hint}", Describe(new DbUpdateException("lỗi lưu", sqlite)));
            Assert.Equal($"Câu (Chi tiết: InvalidOperationException: ngoài).{hint}", Describe(new InvalidOperationException("ngoài", new DbUpdateException("giữa", sqlite))));
        }
        Assert.Equal("Câu (Chi tiết: InvalidOperationException: SQLite Error 26).", Describe(new InvalidOperationException("SQLite Error 26")));
    }

    /// <summary>Tiêu chí 4: bí mật trùng một phần câu gợi ý, kể cả phần mở đầu và khác hoa thường → bỏ cả câu.</summary>
    [Theory]
    [InlineData("kiểm lại đường dẫn", false)]
    [InlineData("KHÔNG PHẢI CSDL", false)]
    [InlineData("gợi ý: tệp", false)]
    [InlineData("khong-lien-quan", true)]
    public void Hint_IsDropped_WhenItContainsASecret(string secret, bool shown)
    {
        var line = Describe(new SqliteException("SQLite Error 26: 'file is not a database'.", 26), secret);
        Assert.Equal("Câu (Chi tiết: SqliteException: SQLite Error 26: '…'.)." + (shown ? NotADatabase : ""), line);
    }

    private static async Task<string> DatabaseAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "X.db");
        var created = await DevFix067Support.RunAsync(directory, Environment(), AdminCommand.Name, "--username", "qc.dau", Cs, $"Data Source={path}");
        Assert.True(created.Exit == 0, created.Output + created.Error);
        return path;
    }

    private static Dictionary<string, string> Environment(string password = Password) => new()
    {
        ["ASPNETCORE_ENVIRONMENT"] = "Production", [AdminCommand.PasswordVariable] = password
    };

    /// <summary>Study chưa có run mà ghi "kết quả đã cũ": <c>recompute-study-status --apply</c> phải ghi, nên gặp lỗi khóa và chỉ đọc.</summary>
    private static async Task<string> DatabaseNeedingRecomputeAsync(string directory)
    {
        var path = await DatabaseAsync(directory);
        Guid id;
        await using (var db = new MSA.Analyzer.Infrastructure.Data.AnalyzerDbContext(
                         new DbContextOptionsBuilder<MSA.Analyzer.Infrastructure.Data.AnalyzerDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options))
            id = await new MSA.Analyzer.Infrastructure.Services.StudyService(db).CreateAsync(Task026Data.GrrRequest("SAI-TRANG-THAI"));
        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        await connection.OpenAsync();
        Assert.Equal(1, await Task026Data.ExecuteAsync(connection, $"UPDATE AnalysisStudies SET Status = {(int)StudyStatus.DataReady}, AnalysisOutdated = 1 WHERE Id = '{id.ToString().ToUpperInvariant()}'"));
        return path;
    }

    private static async Task AssertBothAsync(string directory, string connection, string hint, string code, bool recompute = true)
    {
        var commands = new List<(string[], string)> { ([AdminCommand.Name, "--username", "qc.hai"], "Không tạo được tài khoản Quản trị") };
        if (recompute) commands.Add(([RecomputeStatusCommand.Name, "--apply", "--yes"], "Không tính lại được trạng thái Study"));
        foreach (var (args, sentence) in commands)
        {
            var result = await DevFix067Support.RunAsync(directory, Environment(), [.. args, Cs, connection]);
            var detail = $"{args[0]}: {result.Exit}\n{result.Output}\n---\n{result.Error}";
            Assert.True(result.Exit == 1, detail);
            var line = Assert.Single(result.Error.TrimEnd().Split('\n')).TrimEnd('\r');
            // EF bọc lỗi lúc lưu trong DbUpdateException: phần chi tiết là câu của EF, gợi ý vẫn theo SqliteException bên trong.
            Assert.Contains(line, new[]
            {
                $"{sentence} (Chi tiết: SqliteException: SQLite Error {code}: '…'.).{hint}",
                $"{sentence} (Chi tiết: DbUpdateException: An error occurred while saving the entity changes. See the inner exception for details.).{hint}"
            });
        }
    }

    /// <summary>Tiêu chí 1 trên tiến trình thật: mã 26, 14, 11, 5, 8 ở cả hai lệnh.</summary>
    [Theory]
    [InlineData(26)]
    [InlineData(14)]
    [InlineData(11)]
    [InlineData(5)]
    [InlineData(8)]
    public async Task Process_BothCommands_ShowHint(int code)
    {
        using var temp = new Task032Support.TempDir();
        var directory = temp.Combine("d");
        switch (code)
        {
            case 26:
                Directory.CreateDirectory(directory);
                var garbage = Path.Combine(directory, "X.db");
                await File.WriteAllTextAsync(garbage, new string('x', 8192));
                await AssertBothAsync(directory, $"Data Source={garbage}", NotADatabase, "26");
                break;
            case 14:
                Directory.CreateDirectory(directory);
                await AssertBothAsync(directory, $"Data Source={directory}", CannotOpen, "14", recompute: false); // recompute dừng sớm hơn, mã 2 "Không tìm thấy tệp CSDL"
                break;
            case 11:
                var damaged = await DatabaseAsync(directory);
                await using (var file = File.Open(damaged, FileMode.Open))
                {
                    // Giữ trang đầu (header hợp lệ), phá mọi trang sau.
                    var page = new byte[file.Length - 4096];
                    Array.Fill(page, (byte)0xFF);
                    file.Position = 4096;
                    await file.WriteAsync(page);
                }
                await AssertBothAsync(directory, $"Data Source={damaged}", Corrupt, "11");
                break;
            case 5:
                var busy = await DatabaseNeedingRecomputeAsync(directory);
                await using (var holder = new SqliteConnection($"Data Source={busy};Pooling=False"))
                {
                    await holder.OpenAsync();
                    await Task026Data.ExecuteAsync(holder, "BEGIN IMMEDIATE");
                    await AssertBothAsync(directory, $"Data Source={busy};Default Timeout=1", Locked, "5");
                    await Task026Data.ExecuteAsync(holder, "ROLLBACK");
                }
                break;
            case 8:
                await AssertBothAsync(directory, $"Data Source={await DatabaseNeedingRecomputeAsync(directory)};Mode=ReadOnly", ReadOnly, "8");
                break;
        }
    }

    /// <summary>Tiêu chí 2: thông điệp RAISE của trigger chứa mật khẩu và giả văn bản của lỗi 26 → không lộ, gợi ý theo mã 19.</summary>
    [Fact]
    public async Task Process_TriggerMessageWithPassword_IsNotPrinted_HintIsForCode19()
    {
        const string secret = "Mk-Trigger-085-Bi-Mat";
        using var temp = new Task032Support.TempDir();
        var directory = temp.Combine("d");
        var path = await DatabaseAsync(directory);
        await using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            await connection.OpenAsync();
            await Task026Data.ExecuteAsync(connection, $"CREATE TRIGGER df085 BEFORE INSERT ON AspNetUsers BEGIN SELECT RAISE(ABORT, 'file is not a database {secret}'); END;");
        }
        var result = await DevFix067Support.RunAsync(directory, Environment(secret), AdminCommand.Name, "--username", "qc.hai", Cs, $"Data Source={path}");
        Assert.Equal(1, result.Exit);
        Assert.EndsWith(Constraint, Assert.Single(result.Error.TrimEnd().Split('\n')).TrimEnd('\r'), StringComparison.Ordinal);
        Assert.DoesNotContain(secret, result.Output + result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("file is not a database", result.Output + result.Error, StringComparison.OrdinalIgnoreCase);
    }
}
