using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Identity;
using MSA.Analyzer.Tests.Hosting;
using MSA.Analyzer.Tests.Task026;

namespace MSA.Analyzer.Tests.Task034;

/// <summary>
/// TASK-034 (ADR-002 §4.1, §4.5): quản trị tài khoản (Infrastructure) trên CSDL SQLite tạm: chính sách mật khẩu, vai trò hợp lệ,
/// giữ ít nhất một Quản trị hoạt động, chống ghi đè (ConcurrencyStamp → Conflict), mật khẩu tạm, vô hiệu hóa mềm, đổi security stamp.
/// </summary>
public sealed class UserAdministrationTests : IAsyncLifetime
{
    private readonly string directory = TestTempDirectories.Create("msa-task034-");
    private ServiceProvider provider = null!;
    private string ConnectionString => $"Data Source={Path.Combine(directory, "u.db")};Pooling=False";

    public async ValueTask InitializeAsync()
    {
        provider = TestAuth.IdentityServices(ConnectionString);
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AnalyzerDbContext>().Database.MigrateAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await provider.DisposeAsync();
        SqliteConnection.ClearAllPools();
        TestTempDirectories.TryDelete(directory);
    }

    private async Task<T> Run<T>(Func<UserAdministrationService, AnalyzerUserManager, Task<T>> action)
    {
        await using var scope = provider.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<UserAdministrationService>(), scope.ServiceProvider.GetRequiredService<AnalyzerUserManager>());
    }

    private Task<string> Create(string name, params string[] roles) =>
        Run((s, _) => s.CreateAsync(name, "Tên " + name, roles, TestUser.Password));

    private Task<string> Stamp(string id) => Run(async (s, _) => (await s.GetAsync(id))!.ConcurrencyStamp);

    private async Task<UserAdministrationException> Fails(Func<UserAdministrationService, Task> action) =>
        await Assert.ThrowsAsync<UserAdministrationException>(() => Run(async (s, _) => { await action(s); return 0; }));

    [Fact]
    public async Task Migration_SeedsFiveRoles_WithFixedIds()
    {
        await using var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Name FROM AspNetRoles ORDER BY Id";
        var names = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync()) while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        Assert.Equal(Roles.All, names);
    }

    [Theory]
    [InlineData("ngan", "Tên", "ngan-qua", "Mật khẩu phải có ít nhất 10 ký tự.")]
    [InlineData("trung.ten.dai", "Tên", " TRUNG.TEN.DAI ", "Mật khẩu không được trùng tên đăng nhập.")]
    [InlineData("", "Tên", "mat-khau-du-dai", "Nhập tên đăng nhập.")]
    [InlineData("co dau", "Tên", "mat-khau-du-dai", "Tên đăng nhập 'co dau' không hợp lệ")]
    [InlineData("khong.ten", "", "mat-khau-du-dai", "Nhập tên hiển thị.")]
    public async Task Create_InvalidInput_RejectedWithVietnameseMessage(string user, string display, string password, string message)
    {
        var e = await Fails(s => s.CreateAsync(user, display, [Roles.Viewer], password));
        Assert.Contains(e.Errors, m => m.StartsWith(message, StringComparison.Ordinal));
        Assert.Equal(0, await Run((_, u) => u.Users.CountAsync()));
    }

    [Fact]
    public async Task Create_TenCharPassword_WithoutSpecialCharacters_IsAccepted_AndRolesValidated()
    {
        var id = await Run((s, _) => s.CreateAsync("du.muoi", "Đủ mười", [Roles.DataEntry, Roles.Approver], "abcdefghij"));
        var account = await Run((s, _) => s.GetAsync(id));
        Assert.Equal([Roles.DataEntry, Roles.Approver], account!.Roles);
        Assert.True(account.MustChangePassword);
        Assert.True(account.IsActive);
        Assert.Contains("Chọn ít nhất một vai trò.", (await Fails(s => s.CreateAsync("khong.vaitro", "X", [], "abcdefghij"))).Errors);
        Assert.Contains("Vai trò 'Root' không hợp lệ.", (await Fails(s => s.CreateAsync("vaitro.la", "X", ["Root"], "abcdefghij"))).Errors);
        Assert.Contains((await Fails(s => s.CreateAsync("DU.MUOI", "X", [Roles.Viewer], "abcdefghij"))).Errors, m => m.Contains("đã tồn tại"));
    }

    [Fact]
    public async Task LastActiveAdmin_CannotBeDeactivated_OrLoseAdminRole()
    {
        var admin = await Create("quantri.duy.nhat", Roles.Admin);
        var e = await Fails(async s => await s.SetActiveAsync(admin, await Stamp(admin), false));
        Assert.Equal(UserAdministrationService.LastAdminMessage, e.Message);
        e = await Fails(async s => await s.UpdateAsync(admin, await Stamp(admin), "X", [Roles.Viewer]));
        Assert.Equal(UserAdministrationService.LastAdminMessage, e.Message);
        // Có Quản trị thứ hai thì được.
        await Create("quantri.hai", Roles.Admin);
        await Run(async (s, _) => { await s.SetActiveAsync(admin, await Stamp(admin), false); return 0; });
        Assert.Equal(1, await Run((s, _) => s.CountActiveAdminsAsync()));
    }

    [Fact]
    public async Task StaleConcurrencyStamp_IsConflict_AndChangesNothing()
    {
        var id = await Create("hai.nguoi", Roles.Viewer);
        var stale = await Stamp(id);
        await Run(async (s, _) => { await s.UpdateAsync(id, stale, "Lần 1", [Roles.Approver]); return 0; });
        var e = await Fails(s => s.UpdateAsync(id, stale, "Lần 2", [Roles.MsaEngineer]));
        Assert.Equal(UserAdministrationErrorKind.Conflict, e.Kind);
        var account = await Run((s, _) => s.GetAsync(id));
        Assert.Equal("Lần 1", account!.DisplayName);
        Assert.Equal([Roles.Approver], account.Roles);
        Assert.Equal(UserAdministrationErrorKind.Conflict, (await Fails(s => s.ResetPasswordAsync(id, stale, "mat-khau-moi-1"))).Kind);
        Assert.Equal(UserAdministrationErrorKind.Conflict, (await Fails(s => s.SetActiveAsync(id, stale, false))).Kind);
        Assert.Equal(UserAdministrationErrorKind.Conflict, (await Fails(s => s.UnlockAsync(id, stale))).Kind);
        Assert.Equal(UserAdministrationErrorKind.NotFound, (await Fails(s => s.UnlockAsync("khong-co", stale))).Kind);
    }

    [Fact]
    public async Task RoleChange_Deactivate_ResetPassword_ChangeSecurityStamp()
    {
        var id = await Create("stamp.user", Roles.MsaEngineer);
        async Task<string> SecurityStamp() => await Run(async (_, u) => (await u.FindByIdAsync(id))!.SecurityStamp!);
        var s0 = await SecurityStamp();
        await Run(async (s, _) => { await s.UpdateAsync(id, await Stamp(id), "X", [Roles.Viewer]); return 0; });
        var s1 = await SecurityStamp();
        Assert.NotEqual(s0, s1);
        await Run(async (s, _) => { await s.SetActiveAsync(id, await Stamp(id), false); return 0; });
        var s2 = await SecurityStamp();
        Assert.NotEqual(s1, s2);
        Assert.False((await Run((s, _) => s.GetAsync(id)))!.IsActive);
        await Run(async (s, _) => { await s.ResetPasswordAsync(id, await Stamp(id), "mat-khau-tam-moi"); return 0; });
        Assert.NotEqual(s2, await SecurityStamp());
        Assert.True(await Run(async (_, u) => await u.CheckPasswordAsync((await u.FindByIdAsync(id))!, "mat-khau-tam-moi")));
        Assert.True((await Run((s, _) => s.GetAsync(id)))!.MustChangePassword);
    }

    [Fact]
    public async Task ResetPassword_InvalidPassword_KeepsOldPassword()
    {
        var id = await Create("giu.mat.khau", Roles.Viewer);
        var e = await Fails(async s => await s.ResetPasswordAsync(id, await Stamp(id), "ngan"));
        Assert.Contains("Mật khẩu phải có ít nhất 10 ký tự.", e.Errors);
        Assert.True(await Run(async (_, u) => await u.CheckPasswordAsync((await u.FindByIdAsync(id))!, TestUser.Password)));
    }

    [Fact]
    public async Task ResetPassword_And_Unlock_ClearLockout()
    {
        var id = await Create("bi.khoa.tk", Roles.Viewer);
        await Run(async (_, u) =>
        {
            var user = (await u.FindByIdAsync(id))!;
            for (var i = 0; i < 5; i++) await u.AccessFailedAsync(user);
            return 0;
        });
        Assert.True((await Run((s, _) => s.GetAsync(id)))!.IsLockedOut);
        await Run(async (s, _) => { await s.UnlockAsync(id, await Stamp(id)); return 0; });
        Assert.False((await Run((s, _) => s.GetAsync(id)))!.IsLockedOut);
    }

    [Fact]
    public async Task ChangeOwnPassword_RequiresCurrentPassword_ClearsMustChange()
    {
        var id = await Run((s, _) => s.CreateAsync("tu.doi", "Tự đổi", [Roles.Viewer], TestUser.Password, mustChangePassword: true));
        var e = await Fails(s => s.ChangeOwnPasswordAsync(id, "sai-mat-khau-hien-tai", "mat-khau-moi-123"));
        Assert.Equal("Mật khẩu hiện tại không đúng.", e.Message);
        Assert.Equal("Mật khẩu mới phải khác mật khẩu hiện tại.",
            (await Fails(s => s.ChangeOwnPasswordAsync(id, TestUser.Password, TestUser.Password))).Message);
        Assert.Contains("Mật khẩu phải có ít nhất 10 ký tự.", (await Fails(s => s.ChangeOwnPasswordAsync(id, TestUser.Password, "ngan"))).Errors);
        await Run((s, _) => s.ChangeOwnPasswordAsync(id, TestUser.Password, "mat-khau-moi-123"));
        Assert.False((await Run((s, _) => s.GetAsync(id)))!.MustChangePassword);
    }

    [Fact]
    public async Task SelfDeactivation_IsRejected()
    {
        await Create("quantri.a", Roles.Admin);
        var self = await Create("quantri.b", Roles.Admin);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AnalyzerDbContext>(o => o.UseSqlite(ConnectionString));
        services.AddAnalyzerIdentityCore();
        services.AddScoped<ICurrentUser>(_ => new TestCurrentUser(self));
        services.AddScoped<UserAdministrationService>();
        await using var sp = services.BuildServiceProvider();
        await using var scope = sp.CreateAsyncScope();
        var accounts = scope.ServiceProvider.GetRequiredService<UserAdministrationService>();
        var e = await Assert.ThrowsAsync<UserAdministrationException>(async () => await accounts.SetActiveAsync(self, (await accounts.GetAsync(self))!.ConcurrencyStamp, false));
        Assert.Equal("Không thể tự vô hiệu hóa tài khoản đang đăng nhập.", e.Message);
    }
}

/// <summary>
/// TASK-034: migration <c>AddIdentityAuthentication</c> chỉ bổ sung. CSDL lược đồ trước TASK-034 có dữ liệu (Study GR&amp;R/AR&amp;R, run, báo cáo đã
/// phát hành) nâng cấp xong: mọi bảng cũ giữ nguyên từng dòng, integrity ok, foreign_key_check rỗng, có 5 vai trò, chưa có tài khoản nào.
/// </summary>

public sealed class IdentityMigrationTests
{
    private const string Previous = "20261214142632_AddReportVersionHistory";
    private const string Target = "AddIdentityAuthentication";

    [Fact]
    public async Task Migration_OnPopulatedPreviousSchema_KeepsAllRows_AddsIdentityTablesOnly()
    {
        await using var database = new Task026Database();
        Directory.CreateDirectory(database.Directory);
        await using (var db = database.Context())
        {
            await db.GetService<IMigrator>().MigrateAsync(Previous);
            Assert.DoesNotContain(await db.Database.GetAppliedMigrationsAsync(), m => m.EndsWith(Target, StringComparison.Ordinal));
        }
        // TASK-035: dữ liệu dựng bằng dịch vụ trên CSDL tạm đủ lược đồ, chép sang lược đồ cũ đúng các cột cũ (LegacySchema).
        await using var seedDatabase = await Task026Database.CreateAsync();
        await using (var seed = seedDatabase.Context())
        {
            await Task026Data.GrrWithRunAsync(seed, "MIG34-GRR");
            await Task026Data.ArrWithRunAsync(seed, "MIG34-ARR");
        }
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await MSA.Analyzer.Tests.Task035.LegacySchema.CopyIntersectingAsync(seedDatabase.FilePath, connection);
        var tablesBefore = await TablesAsync(connection);
        Assert.DoesNotContain(tablesBefore, t => t.StartsWith("AspNet", StringComparison.Ordinal));
        var before = new Dictionary<string, List<string>>();
        foreach (var table in tablesBefore.Where(t => t is not ("__EFMigrationsHistory" or "__EFMigrationsLock")))
            before[table] = await Task026Data.DumpAsync(connection, table);
        Assert.True(before["GrrAnalysisRuns"].Count >= 1 && before["ArrAnalysisRuns"].Count >= 1 && before["AnalysisStudies"].Count == 2);

        // TASK-035: chỉ áp đúng migration TASK-034 (migration sau thêm bảng AuditEvents, kiểm ở Task035).
        await using (var db = database.Context()) await db.GetService<IMigrator>().MigrateAsync("20261221122641_AddIdentityAuthentication");

        var tablesAfter = await TablesAsync(connection);
        Assert.Equal(
            ["AspNetRoleClaims", "AspNetRoles", "AspNetUserClaims", "AspNetUserLogins", "AspNetUserRoles", "AspNetUserTokens", "AspNetUsers"],
            tablesAfter.Except(tablesBefore).Order(StringComparer.Ordinal).ToArray());
        foreach (var (table, rows) in before) Assert.Equal(rows, await Task026Data.DumpAsync(connection, table));
        Assert.Equal("ok", await ScalarAsync(connection, "PRAGMA integrity_check"));
        Assert.Null(await ScalarAsync(connection, "PRAGMA foreign_key_check"));
        Assert.Equal("5", await ScalarAsync(connection, "SELECT COUNT(*) FROM AspNetRoles"));
        Assert.Equal("0", await ScalarAsync(connection, "SELECT COUNT(*) FROM AspNetUsers"));
        // Dữ liệu cũ đọc được qua dịch vụ sau nâng cấp.
        await using (var db = database.Context())
            Assert.Equal(2, await db.AnalysisStudies.CountAsync());
    }

    private static async Task<List<string>> TablesAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        return names;
    }

    private static async Task<string?> ScalarAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (await command.ExecuteScalarAsync())?.ToString();
    }
}
