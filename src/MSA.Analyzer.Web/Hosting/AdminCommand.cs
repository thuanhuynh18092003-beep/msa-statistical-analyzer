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
    /// <summary>DEV-FIX-067 (BUG-066): mã nội bộ của kiểm phòng thủ trong <see cref="PrepareAsync"/> (khác thông điệp của bộ tách đối số).</summary>
    public const string InternalGuardCode = "Lỗi nội bộ ADM-ARGS";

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

    /// <summary>DEV-FIX-057 (QS-10): yêu cầu tạo Quản trị đã kiểm xong phần không cần CSDL (tham số, mật khẩu theo chính sách).</summary>
    /// <param name="Arguments">DEV-FIX-076 (QS-073-3): dòng lệnh gốc mà <see cref="PrepareAsync"/> đã tách — để che giá trị của nó trong chi tiết lỗi mã 1.
    /// Nằm trong yêu cầu để Program.cs không phải nối dây riêng (mutant N07 của QC-DEV-FIX-073).</param>
    /// <param name="ConnectionString">DEV-FIX-076: chuỗi kết nối thật của lệnh (kể cả từ appsettings), cùng mục đích (mutant N08).</param>
    /// <param name="Environment">DEV-FIX-076: bộ đọc biến môi trường mà <see cref="PrepareAsync"/> đã dùng, cùng mục đích.</param>
    public sealed record Request(string UserName, string? DisplayName, string Password, string? DatabasePath, string[]? Arguments = null,
        string? ConnectionString = null, Func<string, string?>? Environment = null);

    /// <param name="connectionString">Chuỗi kết nối host đã dùng (QS-6: in tệp CSDL ở dòng đầu); <c>null</c> thì không in.</param>
    public static async Task<int> RunAsync(IServiceProvider services, string[] args, Func<string, string?> environment,
        TextReader input, bool inputRedirected, TextWriter output, TextWriter error, string? connectionString = null)
    {
        var (request, exitCode) = await PrepareAsync(services, args, environment, input, inputRedirected, output, error, connectionString);
        return request is null ? exitCode : await ExecuteAsync(services, request, output, error);
    }

    /// <summary>
    /// DEV-FIX-057 (QS-10): phần của lệnh không cần CSDL — tách tham số, in dòng "CSDL:", lấy mật khẩu (biến môi trường, stdin hoặc hỏi trên console)
    /// và kiểm mật khẩu theo chính sách Identity đã cấu hình (<see cref="UserAdministrationService.ValidateNewAccountPasswordAsync"/>).
    /// Program.cs gọi <b>trước</b> khi tạo thư mục, tạo hay migrate tệp CSDL: mật khẩu không đạt → mã 2, không tạo tệp CSDL nào
    /// (trước đây CSDL mới được tạo và migrate rồi mới báo lỗi). Trả <c>Request</c> khi được phép tạo tài khoản, ngược lại mã thoát.
    /// </summary>
    public static async Task<(Request? Request, int ExitCode)> PrepareAsync(IServiceProvider services, string[] args, Func<string, string?> environment,
        TextReader input, bool inputRedirected, TextWriter output, TextWriter error, string? connectionString = null)
    {
        // DEV-FIX-039A (BUG-054, rà cùng lớp lỗi): cùng bộ tách đối số với Program.cs; tham số sai đã bị từ chối trước khi dựng host.
        var parsed = CommandLineArguments.Parse(args);
        if (parsed.Error is not null)
        {
            error.WriteLine(parsed.Error);
            return (null, 2);
        }
        var userName = parsed.Option("username");
        var displayName = parsed.Option("display-name");
        var databasePath = connectionString is null
            ? null
            : RecomputeStatusCommand.DatabaseDisplayPath(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connectionString).DataSource);
        if (databasePath is not null) output.WriteLine($"CSDL: {databasePath} ({RecomputeStatusCommand.DatabaseSource(parsed)})");
        // DEV-FIX-067 (BUG-066, QS-063-1): kiểm phòng thủ. Khi args[0] là create-admin, bộ tách đối số đã bảo đảm --username có và khác rỗng
        // ("Thiếu --username." / "Giá trị của --username trống." ở trên), nên nhánh này chỉ chạy tới khi PrepareAsync bị gọi với dòng lệnh không phải
        // của create-admin (lỗi lập trình; bộ tách chỉ nhận --username cho create-admin, nên dòng lệnh khác luôn có userName null).
        // Thông điệp khác chữ với bộ tách đối số để test biết lớp nào từ chối; vẫn mã 2, không dựng gì thêm.
        if (string.IsNullOrWhiteSpace(userName))
        {
            error.WriteLine($"{InternalGuardCode}: PrepareAsync chỉ dùng cho dòng lệnh {Name} đã tách (đối số đầu là {Name}, có --username). Cú pháp: {Syntax}");
            return (null, 2);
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
                    return (null, 2);
                }
            }
        }
        if (string.IsNullOrEmpty(password))
        {
            error.WriteLine($"Chưa có mật khẩu: đặt biến môi trường {PasswordVariable} (xóa ngay sau khi chạy) hoặc nhập khi được hỏi.");
            return (null, 2);
        }

        // DEV-FIX-057 (QS-10): chính sách mật khẩu kiểm được mà không cần CSDL (bộ kiểm chỉ đọc IdentityOptions và tên đăng nhập).
        await using (var scope = services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<MSA.Analyzer.Infrastructure.Entities.ApplicationUser>>();
            var errors = await UserAdministrationService.ValidateNewAccountPasswordAsync(users, userName, password);
            if (errors.Count > 0)
            {
                foreach (var message in errors) error.WriteLine(message);
                error.WriteLine("Mật khẩu không đạt chính sách: chưa tạo hay mở tệp CSDL nào, không tạo tài khoản.");
                return (null, 2);
            }
        }
        return (new Request(userName, displayName, password, databasePath, args, connectionString, environment), 0);
    }

    /// <summary>
    /// DEV-FIX-076 (BUG-076, ADR-004 §4.7 mục 1, 3, 5, 7): phần còn lại của lệnh sau <see cref="PrepareAsync"/> — chuẩn bị CSDL
    /// (<paramref name="prepareDatabase"/>: migrate, chuyển WAL) rồi tạo tài khoản. Trước đây migrate/WAL chạy ở Program.cs ngoài mọi <c>try</c>:
    /// tệp không phải CSDL hay <c>Password=</c> trong chuỗi kết nối → ngoại lệ chưa bắt, stack trace, mã 0xE0434352. Nay lỗi ở bước này đi cùng đường
    /// mã 1 với lỗi khi tạo tài khoản: một dòng "Không tạo được tài khoản Quản trị (Chi tiết: &lt;Kiểu&gt;: …)", chi tiết đã che.
    /// Khởi động web không dùng phương thức này (ADR-004 §4.7 mục 13: giữ hành vi TASK-032).
    /// </summary>
    public static async Task<int> CompleteAsync(IServiceProvider services, Request request, Func<Task> prepareDatabase, TextWriter output, TextWriter error)
    {
        try
        {
            await prepareDatabase();
        }
        catch (Exception e)
        {
            error.WriteLine(DescribeUnexpected(e, request));
            return 1;
        }
        return await ExecuteAsync(services, request, output, error);
    }

    /// <summary>Thông điệp mã 1 (ADR-004 §4.7 mục 7): giá trị dòng lệnh, biến môi trường, mật khẩu đã đọc và chuỗi kết nối thật được che.</summary>
    private static string DescribeUnexpected(Exception e, Request request, string[]? args = null, Func<string, string?>? environment = null,
        string? connectionString = null) =>
        CommandHostFailure.DescribeUnexpected("Không tạo được tài khoản Quản trị", e, CommandLineArguments.Parse(args ?? request.Arguments ?? [Name]),
            environment ?? request.Environment ?? System.Environment.GetEnvironmentVariable, request.Password, connectionString, request.ConnectionString);

    /// <summary>DEV-FIX-057 (QS-10): phần cần CSDL (đã migrate) — tạo tài khoản; tên trùng chỉ kiểm được ở đây.</summary>
    /// <param name="args">DEV-FIX-073 (ADR-004 §4.7 mục 7): dòng lệnh gốc, để che giá trị của nó trong chi tiết lỗi mã 1.</param>
    /// <param name="environment">Đọc biến môi trường (mặc định <see cref="Environment.GetEnvironmentVariable(string)"/>), cùng mục đích.</param>
    /// <param name="connectionString">Chuỗi kết nối thật của lệnh (kể cả từ appsettings), cùng mục đích.</param>
    public static async Task<int> ExecuteAsync(IServiceProvider services, Request request, TextWriter output, TextWriter error,
        string[]? args = null, Func<string, string?>? environment = null, string? connectionString = null)
    {
        var (userName, displayName, password, databasePath, _, _, _) = request;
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
            // DEV-FIX-073 (ADR-004 §4.7 mục 7): trước đây in nguyên e.Message; nay chi tiết qua cùng bộ che với thông điệp cấu hình.
            // DEV-FIX-076: tham số truyền thẳng (nếu có) được ưu tiên; không có thì dùng dòng lệnh/biến môi trường/chuỗi kết nối PrepareAsync đã ghi vào yêu cầu.
            error.WriteLine(DescribeUnexpected(e, request, args, environment, connectionString));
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
