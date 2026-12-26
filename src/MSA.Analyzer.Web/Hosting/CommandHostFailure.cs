using System.Text.RegularExpressions;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// DEV-FIX-057 (BUG-059, ADR-004 §4.7): thông điệp một dòng tiếng Việt khi lệnh một lần (<c>create-admin</c>, <c>recompute-study-status</c>) không dựng
/// được host vì cấu hình sai (giá trị khóa trong danh sách trắng sai kiểu, <c>--contentRoot</c> không tồn tại, appsettings hỏng…). Trước đây
/// ngoại lệ không được bắt: stack trace ra console, mã 0xE0434352. Nay Program.cs bắt mọi ngoại lệ khi dựng host <b>chỉ</b> với lệnh một lần,
/// in thông điệp này và trả mã 2. Khởi động web giữ nguyên (ngoại lệ vẫn dừng tiến trình như TASK-032).
/// Thông điệp không in giá trị cấu hình (BUG-058, ADR-004 §4.7 mục 4): chỉ nêu tên khóa và quy tắc; chi tiết .NET (nếu có) cũng được che giá trị.
/// </summary>
public static partial class CommandHostFailure
{
    /// <summary>Mã thoát khi dựng host thất bại do cấu hình (cùng mã với dòng lệnh sai).</summary>
    public const int ExitCode = 2;

    /// <summary>Thông điệp một dòng: câu chính tiếng Việt, rồi (nếu có) chi tiết .NET trong ngoặc, đã che giá trị.</summary>
    /// <param name="parsed">Dòng lệnh đã tách (có <see cref="ParsedCommandLine.Command"/>).</param>
    /// <param name="exception">Ngoại lệ khi dựng host.</param>
    /// <param name="environment">Đọc biến môi trường (để che <c>MSA_ADMIN_PASSWORD</c> nếu xuất hiện).</param>
    public static string Describe(ParsedCommandLine parsed, Exception exception, Func<string, string?> environment)
    {
        var secrets = Secrets(parsed, environment);
        var name = parsed.Command?.Name ?? "?";
        var raw = exception.Message ?? "";
        string cause;
        var detail = true;
        if (exception is InvalidOperationException && raw.StartsWith("Cấu hình '", StringComparison.Ordinal))
        {
            // Thông điệp của bộ đọc cấu hình trong ứng dụng (DeploymentSettings, SqliteWriteGateOptions…): đã là tiếng Việt, nêu khóa và quy tắc.
            cause = Mask(raw, secrets).TrimEnd('.');
            detail = false;
        }
        else
            cause = exception switch
            {
                DirectoryNotFoundException => "thư mục không tồn tại (kiểm --contentRoot, biến môi trường ASPNETCORE_CONTENTROOT và các đường dẫn cấu hình)",
                FileNotFoundException or FileLoadException or BadImageFormatException =>
                    "không nạp được tệp cần cho host (kiểm --applicationName, biến môi trường ASPNETCORE_APPLICATIONNAME và gói đã publish)",
                FormatException or InvalidDataException => "tệp appsettings*.json hoặc giá trị cấu hình sai định dạng",
                ArgumentException => $"giá trị cấu hình không hợp lệ (thường là chuỗi kết nối --{CommandLineArguments.DatabaseKey} sai cú pháp)",
                _ => "lỗi khi đọc cấu hình hoặc dựng host"
            };
        var message = $"Không đọc được cấu hình cho lệnh {name}: {cause}. Sửa khóa hoặc giá trị (trên dòng lệnh hoặc biến môi trường) rồi chạy lại. " +
            "Chưa mở hay tạo tệp CSDL.";
        if (detail) message += $" (Chi tiết: {exception.GetType().Name}: {Mask(raw, secrets)})";
        return OneLine(message);
    }

    /// <summary>Che giá trị: <c>'khóa' = 'giá trị'</c>, <c>Password=…</c>/<c>Pwd=…</c>, giá trị tham số host trên dòng lệnh, mật khẩu trong biến môi trường.</summary>
    public static string Mask(string text, IReadOnlyCollection<string> secrets)
    {
        var masked = QuotedValue().Replace(text, "'${key}' = '…'");
        foreach (var secret in secrets.OrderByDescending(s => s.Length))
        {
            masked = masked.Replace($"'{secret}'", "'…'", StringComparison.OrdinalIgnoreCase);
            // Giá trị ngắn (ví dụ "0", "abc") chỉ che khi nằm trong nháy, để không làm hỏng số trong câu quy tắc ("tối đa 1000").
            if (secret.Length >= 4) masked = masked.Replace(secret, "…", StringComparison.OrdinalIgnoreCase);
        }
        return PasswordPair().Replace(masked, "${key}=…");
    }

    private static List<string> Secrets(ParsedCommandLine parsed, Func<string, string?> environment)
    {
        var secrets = new List<string>();
        foreach (var value in parsed.HostSettings.Values)
        {
            if (!string.IsNullOrEmpty(value)) secrets.Add(value);
            if (value.Trim() is { Length: > 0 } trimmed && trimmed.Length != value.Length) secrets.Add(trimmed);
        }
        if (environment(AdminCommand.PasswordVariable) is { Length: > 0 } password) secrets.Add(password);
        // Mật khẩu trong chuỗi kết nối (dòng lệnh hoặc biến môi trường), phòng khi chi tiết .NET trích riêng giá trị này.
        foreach (var connection in new[] { parsed.HostSettings.GetValueOrDefault(CommandLineArguments.DatabaseKey), environment("ConnectionStrings__AnalyzerDatabase") })
            if (ConnectionPassword(connection) is { Length: > 0 } connectionPassword) secrets.Add(connectionPassword);
        return secrets;
    }

    private static string? ConnectionPassword(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return null;
        try { return new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connectionString).Password; }
        catch (ArgumentException) { return null; }
        catch (FormatException) { return null; }
    }

    private static string OneLine(string text) => text.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\r', ' ').Replace('\n', ' ');

    [GeneratedRegex(@"'(?<key>[^']*)' = '[^']*'")]
    private static partial Regex QuotedValue();

    [GeneratedRegex(@"(?<key>\b(?:password|pwd))\s*=\s*[^;'""\s]*", RegexOptions.IgnoreCase)]
    private static partial Regex PasswordPair();
}
