namespace MSA.Analyzer.Web.Hosting;

/// <summary>Mô tả tham số của một lệnh một lần (DEV-FIX-039A).</summary>
/// <param name="Name">Tên lệnh, luôn là đối số đầu tiên.</param>
/// <param name="Syntax">Cú pháp in kèm thông điệp lỗi.</param>
/// <param name="Flags">Cờ không nhận giá trị (ví dụ <c>apply</c>, <c>yes</c>), không có tiền tố <c>--</c>.</param>
/// <param name="ValueOptions">Tham số có giá trị (ví dụ <c>username</c>), không có tiền tố <c>--</c>.</param>
/// <param name="RequiredOptions">Tham số có giá trị bắt buộc phải có.</param>
/// <param name="Validate">DEV-FIX-055 (BUG-056): kiểm giá trị tham số của lệnh trước khi dựng host; trả thông điệp lỗi (mã 2) hoặc <c>null</c>.</param>
public sealed record CommandSpec(string Name, string Syntax, string[] Flags, string[] ValueOptions, string[] RequiredOptions,
    Func<ParsedCommandLine, string?>? Validate = null);

/// <summary>Kết quả tách dòng lệnh: phần của lệnh và phần cấu hình host đã chuẩn hóa về dạng <c>--Khóa=giá trị</c>.</summary>
public sealed class ParsedCommandLine
{
    public CommandSpec? Command { get; init; }

    /// <summary>Đối số đưa vào <c>WebApplication.CreateBuilder</c>. Có lệnh: chỉ gồm tham số cấu hình host, mỗi tham số một đối số <c>--Khóa=giá trị</c>.</summary>
    public string[] HostArgs { get; init; } = [];

    /// <summary>Tham số cấu hình host theo khóa (không có <c>--</c>), so khớp không phân biệt hoa thường.</summary>
    public IReadOnlyDictionary<string, string> HostSettings { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, string> Options { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public IReadOnlySet<string> Flags { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Thông điệp lỗi tiếng Việt (mã thoát 2); <c>null</c> khi dòng lệnh hợp lệ.</summary>
    public string? Error { get; init; }

    public bool HasFlag(string name) => Flags.Contains(name);

    public string? Option(string name) => Options.TryGetValue(name, out var value) ? value : null;

    /// <summary>Chuỗi kết nối CSDL có được chỉ định trên dòng lệnh hay không.</summary>
    public bool DatabaseOnCommandLine => HostSettings.ContainsKey(CommandLineArguments.DatabaseKey);
}

/// <summary>
/// DEV-FIX-039A (BUG-054): tách đối số của lệnh một lần (<c>recompute-study-status</c>, <c>create-admin</c>) khỏi tham số cấu hình host
/// <b>trước</b> khi dựng host. Bộ đọc dòng lệnh của .NET (<c>CommandLineConfigurationProvider</c>) coi mọi <c>--x</c> là khóa cấu hình và lấy
/// đối số kế tiếp làm giá trị, nên <c>--apply --ConnectionStrings:AnalyzerDatabase "X"</c> làm mất chuỗi kết nối X (lệnh ghi vào CSDL theo
/// cấu hình môi trường). Từ bản này host chỉ nhận tham số cấu hình đã tách và chuẩn hóa về một đối số <c>--Khóa=giá trị</c>; cờ của lệnh
/// không bao giờ tới host. Mọi dạng mơ hồ bị từ chối (mã 2) trước khi dựng host, tức trước khi mở hay tạo bất kỳ tệp nào:
/// tham số lạ hoặc đối số không có tiền tố <c>--</c>; tham số có giá trị mà thiếu giá trị hoặc giá trị kế tiếp bắt đầu bằng <c>--</c>;
/// cờ có giá trị (<c>--apply=…</c>); tham số lặp lại; tên lệnh không đứng đầu.
/// Không có lệnh (chạy ứng dụng web): đối số giữ nguyên như trước.
/// DEV-FIX-055 (BUG-055): khi chạy lệnh, tham số cấu hình host chỉ được dùng các khóa trong danh sách trắng <see cref="IsAcceptedCommandHostKey"/>
/// (so khớp đúng tên, không phân biệt hoa thường, không cắt khoảng trắng). Khóa gõ sai hoặc lạ (ví dụ <c>--ConnectionString:AnalyzerDatabase</c>,
/// <c>--ConnectionStrings:AnalyzerDB</c>, <c>"--ConnectionStrings:AnalyzerDatabase "</c>) trước đây được đưa vào host rồi bị bỏ qua im lặng,
/// lệnh dùng CSDL theo cấu hình môi trường; nay bị từ chối mã 2, thông điệp nêu khóa sai và khóa đúng. Danh sách trắng <b>không</b> áp cho
/// khởi động ứng dụng web (không có lệnh): web vẫn nhận mọi khóa cấu hình như trước.
/// DEV-FIX-055 (BUG-056): giá trị tham số của lệnh được kiểm (<see cref="CommandSpec.Validate"/>) cũng trước khi dựng host.
/// </summary>
public static class CommandLineArguments
{
    public const string DatabaseKey = "ConnectionStrings:AnalyzerDatabase";

    private static readonly HashSet<string> HostKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "environment", "urls", "contentRoot", "webroot", "applicationName", "ASPNETCORE_ENVIRONMENT", "DOTNET_ENVIRONMENT"
    };

    /// <summary>
    /// DEV-FIX-055 (BUG-055): khóa cấu hình host mà lệnh một lần chấp nhận trên dòng lệnh (cả <c>recompute-study-status</c> và <c>create-admin</c>).
    /// Gồm khóa host của .NET đã nhận từ DEV-FIX-039A (<see cref="HostKeys"/>) và khóa ứng dụng mà đường chạy của lệnh thật sự đọc
    /// (chuỗi kết nối, cổng ghi, Data Protection, log tệp). Khóa ứng dụng khác (Authentication, RateLimiting, Kestrel, Reports, Hsts, Cookies,
    /// AllowedHosts…) không ảnh hưởng tới lệnh; cần thì đặt qua biến môi trường. Ngoài ra nhận <c>Logging:LogLevel:&lt;hạng mục&gt;</c>.
    /// </summary>
    public static IReadOnlyList<string> CommandHostKeys { get; } =
    [
        DatabaseKey, "environment", "contentRoot", "urls", "webroot", "applicationName", "ASPNETCORE_ENVIRONMENT", "DOTNET_ENVIRONMENT",
        "Database:WriteGate:Enabled", "Database:WriteGate:TimeoutSeconds", "Database:WriteGate:HoldWarningMilliseconds", "Database:WriteGate:Guard",
        "DataProtection:KeysPath", "DataProtection:ProtectKeysWithDpapi",
        "Logging:File:Path", "Logging:File:FileSizeLimitBytes", "Logging:File:RetainedDays"
    ];

    private const string LogLevelPrefix = "Logging:LogLevel:";

    /// <summary>DEV-FIX-055: khóa (không có <c>--</c>) thuộc danh sách trắng của lệnh một lần. Không cắt khoảng trắng: khóa có khoảng trắng đầu/cuối bị từ chối.</summary>
    public static bool IsAcceptedCommandHostKey(string name)
    {
        if (CommandHostKeys.Contains(name, StringComparer.OrdinalIgnoreCase)) return true;
        if (!name.StartsWith(LogLevelPrefix, StringComparison.OrdinalIgnoreCase)) return false;
        var category = name[LogLevelPrefix.Length..];
        return category.Length > 0 && !category.Contains(':', StringComparison.Ordinal) && !category.Any(char.IsWhiteSpace);
    }

    /// <summary>DEV-FIX-055: gợi ý khóa đúng cho khóa gõ sai; chuỗi rỗng khi không có gợi ý cụ thể.</summary>
    public static string SuggestKey(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length != name.Length && IsAcceptedCommandHostKey(trimmed))
        {
            var exact = CommandHostKeys.FirstOrDefault(k => string.Equals(k, trimmed, StringComparison.OrdinalIgnoreCase)) ?? trimmed;
            return $" Tên khóa có khoảng trắng ở đầu hoặc cuối; khóa đúng: --{exact}.";
        }
        var compact = new string([.. name.Where(char.IsLetterOrDigit)]);
        if (compact.Contains("connection", StringComparison.OrdinalIgnoreCase) || compact.Contains("analyzerdb", StringComparison.OrdinalIgnoreCase))
            return $" Khóa chuỗi kết nối đúng: --{DatabaseKey} (ứng dụng chỉ dùng chuỗi kết nối này).";
        if (name.Contains(':', StringComparison.Ordinal) && name.Split(':').Any(part => part.Trim().Length == 0))
            return " Tên khóa có đoạn rỗng giữa hai dấu ':'.";
        return "";
    }

    /// <summary>Các lệnh một lần của ứng dụng.</summary>
    public static IReadOnlyList<CommandSpec> Commands { get; } = [RecomputeStatusCommand.Spec, AdminCommand.Spec];

    /// <summary>Khóa cấu hình host: <c>--</c> rồi tên có dấu ':' (mục cấu hình) hoặc là khóa host thường dùng.</summary>
    public static bool IsHostSetting(string argument) =>
        argument.StartsWith("--", StringComparison.Ordinal) && argument.Length > 2 &&
        (argument.Split('=')[0].Contains(':', StringComparison.Ordinal) || HostKeys.Contains(argument.Split('=')[0][2..]));

    public static ParsedCommandLine Parse(string[] args)
    {
        var command = args.Length > 0
            ? Commands.FirstOrDefault(c => string.Equals(args[0], c.Name, StringComparison.OrdinalIgnoreCase))
            : null;
        if (command is null)
        {
            // Tên lệnh đặt sau tham số khác: trước đây ứng dụng web khởi động (và áp migration) thay vì chạy lệnh.
            if (args.Skip(1).FirstOrDefault(a => Commands.Any(c => string.Equals(a, c.Name, StringComparison.OrdinalIgnoreCase))) is { } misplaced)
                return new()
                {
                    Error = $"Tên lệnh '{misplaced}' phải là đối số đầu tiên, ví dụ: dotnet MSA.Analyzer.Web.dll {misplaced.ToLowerInvariant()} … Không chạy gì."
                };
            return new() { HostArgs = args };
        }

        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var hostSettings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var hostArgs = new List<string>();
        string Fail(string message) => $"{message} Cú pháp: {command.Syntax}";

        for (var i = 1; i < args.Length; i++)
        {
            var argument = args[i];
            if (!argument.StartsWith("--", StringComparison.Ordinal) || argument.Length == 2)
                return new() { Command = command, Error = Fail($"Tham số không hợp lệ: {argument}.") };
            var separator = argument.IndexOf('=', StringComparison.Ordinal);
            var name = separator < 0 ? argument[2..] : argument[2..separator];
            var isFlag = command.Flags.Contains(name, StringComparer.OrdinalIgnoreCase);
            var isOption = command.ValueOptions.Contains(name, StringComparer.OrdinalIgnoreCase);
            var isHost = !isFlag && !isOption && IsHostSetting(argument);
            if (!isFlag && !isOption && !isHost)
                return new() { Command = command, Error = Fail($"Tham số không hợp lệ: {argument}.{SuggestKey(name)}") };
            // DEV-FIX-055 (BUG-055): khóa cấu hình host ngoài danh sách trắng (gõ sai, lạ, có khoảng trắng) → mã 2 thay vì bị host bỏ qua im lặng.
            if (isHost && !IsAcceptedCommandHostKey(name))
                return new()
                {
                    Command = command,
                    Error = Fail($"Khóa cấu hình không được chấp nhận cho lệnh {command.Name}: --{name}.{SuggestKey(name)} " +
                        $"Khóa được chấp nhận: {string.Join(", ", CommandHostKeys.Select(k => "--" + k))}, --{LogLevelPrefix}<hạng mục>. Không mở hay ghi tệp nào.")
                };

            if (isFlag)
            {
                if (separator >= 0)
                    return new() { Command = command, Error = Fail($"--{name} không nhận giá trị.") };
                if (!flags.Add(name))
                    return new() { Command = command, Error = Fail($"Tham số --{name} lặp lại.") };
                continue;
            }

            string value;
            if (separator >= 0) value = argument[(separator + 1)..];
            else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) value = args[++i];
            else
            {
                var next = i + 1 < args.Length ? $"đối số kế tiếp là '{args[i + 1]}'" : "không có đối số kế tiếp";
                return new() { Command = command, Error = Fail($"Thiếu giá trị cho --{name} ({next}).") };
            }

            if (isOption)
            {
                if (!options.TryAdd(name, value))
                    return new() { Command = command, Error = Fail($"Tham số --{name} lặp lại.") };
            }
            else
            {
                // Giá trị trống ghi đè cấu hình môi trường bằng chuỗi rỗng, lệnh có thể rơi về CSDL mặc định: từ chối.
                if (string.IsNullOrWhiteSpace(value))
                    return new() { Command = command, Error = Fail($"Giá trị của --{name} trống.") };
                if (!hostSettings.TryAdd(name, value))
                    return new() { Command = command, Error = Fail($"Tham số --{name} lặp lại.") };
                hostArgs.Add($"--{name}={value}");
            }
        }

        foreach (var required in command.RequiredOptions)
            if (!options.ContainsKey(required))
                return new() { Command = command, Error = Fail($"Thiếu --{required}.") };
            // DEV-FIX-055 (BUG-056): có mặt mà giá trị rỗng/toàn khoảng trắng cũng bị từ chối trước khi dựng host.
            else if (string.IsNullOrWhiteSpace(options[required]))
                return new() { Command = command, Error = Fail($"Giá trị của --{required} trống.") };

        var parsed = new ParsedCommandLine { Command = command, HostArgs = [.. hostArgs], HostSettings = hostSettings, Options = options, Flags = flags };
        if (command.Validate?.Invoke(parsed) is { } invalid)
            return new() { Command = command, Error = Fail(invalid) };
        return parsed;
    }
}
