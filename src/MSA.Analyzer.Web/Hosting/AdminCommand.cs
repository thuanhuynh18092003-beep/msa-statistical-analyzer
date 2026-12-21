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
/// </summary>
public static class AdminCommand
{
    public const string Name = "create-admin";
    public const string PasswordVariable = "MSA_ADMIN_PASSWORD";
    public const string DefaultDisplayName = "Quản trị hệ thống";

    public static bool IsRequested(string[] args) => args.Length > 0 && string.Equals(args[0], Name, StringComparison.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, Func<string, string?> environment,
        TextReader input, bool inputRedirected, TextWriter output, TextWriter error)
    {
        string? userName = null, displayName = null;
        for (var i = 1; i < args.Length; i++)
        {
            var value = i + 1 < args.Length ? args[i + 1] : null;
            switch (args[i].ToLowerInvariant())
            {
                case "--username": userName = value; i++; break;
                case "--display-name": displayName = value; i++; break;
                case var host when IsHostSetting(host):
                    // Tham số cấu hình của host (ví dụ --ConnectionStrings:AnalyzerDatabase "...", --environment Production):
                    // WebApplication.CreateBuilder đã đọc; lệnh bỏ qua cả giá trị đi kèm.
                    if (!host.Contains('=', StringComparison.Ordinal)) i++;
                    break;
                default:
                    error.WriteLine($"Tham số không hợp lệ: {args[i]}. Cú pháp: {Name} --username <tên> [--display-name \"<tên hiển thị>\"]");
                    return 2;
            }
        }
        if (string.IsNullOrWhiteSpace(userName))
        {
            error.WriteLine($"Thiếu --username. Cú pháp: {Name} --username <tên> [--display-name \"<tên hiển thị>\"]");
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
            output.WriteLine($"Đã tạo tài khoản Quản trị '{userName.Trim()}' (số Quản trị đang hoạt động: {before + 1}). " +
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

    /// <summary>Khóa cấu hình host: có dấu ':' (mục cấu hình) hoặc là khóa host thường dùng.</summary>
    public static bool IsHostSetting(string argument) =>
        argument.StartsWith("--", StringComparison.Ordinal) && argument.Length > 2 &&
        (argument.Contains(':', StringComparison.Ordinal) || HostKeys.Contains(argument.Split('=')[0][2..]));

    private static readonly HashSet<string> HostKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "environment", "urls", "contentRoot", "webroot", "applicationName", "ASPNETCORE_ENVIRONMENT", "DOTNET_ENVIRONMENT"
    };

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
