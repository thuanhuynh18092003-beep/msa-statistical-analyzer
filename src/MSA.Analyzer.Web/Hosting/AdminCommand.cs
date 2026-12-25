using System.Text;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Identity;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// TASK-034 (ADR-002 §4.5): lệnh một lần trên máy chủ để tạo tài khoản Quản trị (tài khoản đầu tiên, hoặc thêm Quản trị khi quên mật khẩu).
/// Không có mật khẩu mặc định trong mã. Mật khẩu lấy từ biến môi trường dùng một lần <see cref="PasswordVariable"/>; không có thì đọc
/// từ stdin (khi được chuyển hướng) hoặc hỏi hai lần trên console (không hiện ký tự). Tài khoản tạo ra phải đổi mật khẩu ở lần đăng nhập đầu.
/// <code>dotnet MSA.Analyzer.Web.dll create-admin --username quantri --display-name "Quản trị hệ thống"</code>
/// Mã thoát: 0 thành công; 2 tham số/mật khẩu không hợp lệ hoặc tên đã tồn tại; 1 lỗi khác.
/// DEV-FIX-039A: tham số sai/mơ hồ (ví dụ <c>--username --ConnectionStrings:…</c>) bị từ chối trước khi dựng host và áp migration; dòng đầu in tệp CSDL.
/// </summary>
public static class AdminCommand
{
    public const string Name = "create-admin";
    public const string PasswordVariable = "MSA_ADMIN_PASSWORD";
    public const string DefaultDisplayName = "Quản trị hệ thống";

    public static bool IsRequested(string[] args) => args.Length > 0 && string.Equals(args[0], Name, StringComparison.OrdinalIgnoreCase);

    public const string Syntax = Name + " --username <tên> [--display-name \"<tên hiển thị>\"] [--environment Production] " +
        "[--ConnectionStrings:AnalyzerDatabase \"…\"]";

    /// <summary>DEV-FIX-039A: tham số của lệnh; tham số cấu hình host được tách riêng (<see cref="CommandLineArguments"/>).
    /// DEV-FIX-055 (BUG-056): tên đăng nhập/tên hiển thị sai (trống, quá dài, ký tự cấm) bị từ chối ngay khi tách đối số, trước khi dựng host.</summary>
    public static CommandSpec Spec { get; } = new(Name, Syntax, [], ["username", "display-name"], ["username"], ValidateNames);

    /// <summary>DEV-FIX-055 (BUG-056): cùng quy tắc với <see cref="UserAdministrationService.CreateAsync"/>; <c>--display-name</c> trống thì dùng tên mặc định.</summary>
    private static string? ValidateNames(ParsedCommandLine parsed)
    {
        var displayName = parsed.Option("display-name");
        var errors = UserAdministrationService.ValidateNewAccountNames(parsed.Option("username"),
            string.IsNullOrWhiteSpace(displayName) ? DefaultDisplayName : displayName);
        return errors.Count == 0 ? null : string.Join(" ", errors);
    }

    /// <param name="connectionString">Chuỗi kết nối host đã dùng (QS-6: in tệp CSDL ở dòng đầu); <c>null</c> thì không in.</param>
    public static async Task<int> RunAsync(IServiceProvider services, string[] args, Func<string, string?> environment,
        TextReader input, bool inputRedirected, TextWriter output, TextWriter error, string? connectionString = null)
    {
        // DEV-FIX-039A (BUG-054, rà cùng lớp lỗi): cùng bộ tách đối số với Program.cs; tham số sai đã bị từ chối trước khi dựng host.
        var parsed = CommandLineArguments.Parse(args);
        if (parsed.Error is not null)
        {
            error.WriteLine(parsed.Error);
            return 2;
        }
        var userName = parsed.Option("username");
        var displayName = parsed.Option("display-name");
        var databasePath = connectionString is null
            ? null
            : RecomputeStatusCommand.DatabaseDisplayPath(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connectionString).DataSource);
        if (databasePath is not null) output.WriteLine($"CSDL: {databasePath} ({RecomputeStatusCommand.DatabaseSource(parsed)})");
        if (string.IsNullOrWhiteSpace(userName))
        {
            error.WriteLine($"Thiếu --username. Cú pháp: {Syntax}");
            return 2;
        }

        var password = environment(PasswordVariable);
        if (string.IsNullOrEmpty(password))
        {
            if (inputRedirected) password = input.ReadLine();
            else
            {
                password = ReadHidden(output, "Mật khẩu: ");
                var again = ReadHidden(output, "Nhập lại mật khẩu: ");
                if (!string.Equals(password, again, StringComparison.Ordinal))
                {
                    error.WriteLine("Mật khẩu nhập lại không khớp.");
                    return 2;
                }
            }
        }
        if (string.IsNullOrEmpty(password))
        {
            error.WriteLine($"Chưa có mật khẩu: đặt biến môi trường {PasswordVariable} (xóa ngay sau khi chạy) hoặc nhập khi được hỏi.");
            return 2;
        }

        try
        {
            await using var scope = services.CreateAsyncScope();
            var accounts = scope.ServiceProvider.GetRequiredService<UserAdministrationService>();
            var before = await accounts.CountActiveAdminsAsync();
            await accounts.CreateAsync(userName, string.IsNullOrWhiteSpace(displayName) ? DefaultDisplayName : displayName, [Roles.Admin],
                password, mustChangePassword: true);
            output.WriteLine($"Đã tạo tài khoản Quản trị '{userName.Trim()}'{(databasePath is null ? "" : $" trong CSDL {databasePath}")} (số Quản trị đang hoạt động: {before + 1}). " +
                "Đăng nhập và đổi mật khẩu ở lần đầu. Xóa biến môi trường " + PasswordVariable + " nếu đã đặt.");
            if (before + 1 < 2) output.WriteLine("Khuyến nghị: tạo thêm ít nhất một tài khoản Quản trị (ADR-002 §6).");
            return 0;
        }
        catch (UserAdministrationException e)
        {
            foreach (var message in e.Errors) error.WriteLine(message);
            return 2;
        }
        catch (Exception e)
        {
            error.WriteLine("Không tạo được tài khoản Quản trị: " + e.Message);
            return 1;
        }
    }

    /// <summary>Khóa cấu hình host: có dấu ':' (mục cấu hình) hoặc là khóa host thường dùng (<see cref="CommandLineArguments.IsHostSetting"/>).</summary>
    public static bool IsHostSetting(string argument) => CommandLineArguments.IsHostSetting(argument);

    private static string ReadHidden(TextWriter output, string prompt)
    {
        output.Write(prompt);
        var builder = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace) { if (builder.Length > 0) builder.Length--; continue; }
            if (!char.IsControl(key.KeyChar)) builder.Append(key.KeyChar);
        }
        output.WriteLine();
        return builder.ToString();
    }
}
