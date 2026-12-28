using System.Text;
using System.Text.RegularExpressions;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// DEV-FIX-057 (BUG-059, ADR-004 §4.7): thông điệp một dòng tiếng Việt khi lệnh một lần (<c>create-admin</c>, <c>recompute-study-status</c>) không dựng
/// được host vì cấu hình sai (giá trị khóa trong danh sách trắng sai kiểu, <c>--contentRoot</c> không tồn tại, appsettings hỏng…). Trước đây
/// ngoại lệ không được bắt: stack trace ra console, mã 0xE0434352. Nay Program.cs bắt mọi ngoại lệ khi dựng host <b>chỉ</b> với lệnh một lần,
/// in thông điệp này và trả mã 2. Khởi động web giữ nguyên (ngoại lệ vẫn dừng tiến trình như TASK-032).
/// Thông điệp không in giá trị cấu hình (BUG-058, ADR-004 §4.7 mục 4): chỉ nêu tên khóa và quy tắc; chi tiết .NET (nếu có) cũng được che giá trị.
/// <para>DEV-FIX-067 (BUG-060): che theo <b>vị trí</b>, không chỉ theo so khớp chuỗi, nên giá trị đến từ biến môi trường hay bị .NET chuẩn hóa
/// (đường dẫn <c>/</c> → <c>\</c>) cũng được che; tên khóa không bao giờ bị che một phần:</para>
/// <list type="bullet">
/// <item>thông điệp của bộ đọc cấu hình trong ứng dụng (<c>Cấu hình 'khóa' = 'giá trị' không hợp lệ…</c>): giá trị sau <c>=</c> và giá trị trong ngoặc
/// sau tên khóa luôn là <c>…</c>; mọi đoạn trong nháy còn lại là tên khóa, giữ nguyên; không thay chuỗi con (để không đụng tên khóa và câu quy tắc);</item>
/// <item>chi tiết .NET: mọi đoạn trong nháy đơn là <c>'…'</c>, trừ tên khóa được chấp nhận cho lệnh, đoạn đứng sau "at " (đường dẫn khóa của bộ
/// chuyển kiểu cấu hình) và tên kiểu <c>System.*</c>; phần ngoài nháy vẫn thay chuỗi con giá trị đã biết (dòng lệnh, biến môi trường của các khóa
/// được chấp nhận, dạng đường dẫn đầy đủ) và <c>Password=</c>/<c>Pwd=</c>;</item>
/// <item>DEV-FIX-073 (BUG-074): giá trị có dấu nháy đơn (mọi số lượng) được che trọn — trước khi tách theo nháy, thay <c>'&lt;giá trị đã biết&gt;'</c>
/// và giá trị trong mẫu <c>value '…' is not supported</c> / <c>value '…' at '</c> của .NET; đoạn bị che kéo dài tới dấu nháy cuối cùng trước đoạn
/// được giữ kế tiếp;</item>
/// <item><see cref="DirectoryNotFoundException"/>, lỗi nạp tệp: không in nội dung chi tiết .NET (chỉ đường dẫn/tên tệp; câu chính đã đủ rõ).</item>
/// <item>DEV-FIX-076 (BUG-077, ADR-004 §4.7 mục 8(a)): đoạn trong nháy chỉ được giữ khi <b>không chứa</b> (không chỉ "không trùng hệt") bí mật đã biết
/// — mật khẩu Quản trị, <c>MSA_ADMIN_PASSWORD</c>, mật khẩu trong chuỗi kết nối, chuỗi kết nối thật của lệnh, giá trị của tham số có tên chứa
/// <c>password</c>/<c>secret</c>/<c>key</c>; so sánh không phân biệt hoa thường; cả đoạn thành <c>'…'</c>. QS-073-1: đoạn dạng khóa/kiểu chỉ được giữ
/// khi đứng riêng (trước nó là đầu chuỗi, khoảng trắng hoặc <c>( [ "</c>; sau nó là cuối chuỗi, khoảng trắng hoặc dấu câu đứng cuối) — đoạn dính
/// liền chữ/dấu nháy khác (<c>'System.X'&lt;đoạn&gt;'y'</c>) là một phần của giá trị nên bị che.</item>
/// </list>
/// </summary>
public static partial class CommandHostFailure
{
    /// <summary>Mã thoát khi dựng host thất bại do cấu hình (cùng mã với dòng lệnh sai).</summary>
    public const int ExitCode = 2;

    private const string AppReaderPrefix = "Cấu hình '";
    private const string Hidden = "…";

    /// <summary>Thông điệp một dòng: câu chính tiếng Việt, rồi (nếu có) chi tiết .NET trong ngoặc, đã che giá trị.</summary>
    /// <param name="parsed">Dòng lệnh đã tách (có <see cref="ParsedCommandLine.Command"/>).</param>
    /// <param name="exception">Ngoại lệ khi dựng host.</param>
    /// <param name="environment">Đọc biến môi trường (để che <c>MSA_ADMIN_PASSWORD</c> và giá trị của các khóa được chấp nhận nếu xuất hiện).</param>
    public static string Describe(ParsedCommandLine parsed, Exception exception, Func<string, string?> environment)
    {
        var (secrets, strict) = Secrets(parsed, environment);
        var name = parsed.Command?.Name ?? "?";
        var raw = exception.Message ?? "";
        string cause;
        var detail = true;
        if (exception is InvalidOperationException && raw.StartsWith(AppReaderPrefix, StringComparison.Ordinal))
        {
            // Thông điệp của bộ đọc cấu hình trong ứng dụng (DeploymentSettings, SqliteWriteGateOptions…): đã là tiếng Việt, nêu khóa và quy tắc.
            cause = Mask(raw, secrets, strict).TrimEnd('.');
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
        if (detail)
        {
            // DEV-FIX-067 (BUG-060, S40/S53): chi tiết của hai nhóm này chỉ là đường dẫn hoặc tên tệp (giá trị cấu hình, có thể đã chuẩn hóa) — không in.
            var text = exception switch
            {
                DirectoryNotFoundException => "không in đường dẫn",
                FileNotFoundException or FileLoadException or BadImageFormatException => "không in tên tệp",
                _ => Mask(raw, secrets, strict)
            };
            message += $" (Chi tiết: {exception.GetType().Name}: {text})";
        }
        return OneLine(message);
    }

    /// <summary>
    /// DEV-FIX-073 (ADR-004 §4.7 mục 7, 12(b)): lỗi không lường trước (mã 1) của lệnh một lần — câu chính tiếng Việt giữ nguyên, rồi
    /// <c>(Chi tiết: &lt;Kiểu&gt;: &lt;e.Message đã che&gt;)</c>, một dòng. Chi tiết đi qua cùng bộ che với thông điệp cấu hình (<see cref="Mask"/>):
    /// giá trị dòng lệnh, giá trị biến môi trường của khóa được chấp nhận, <c>MSA_ADMIN_PASSWORD</c>, mật khẩu trong chuỗi kết nối, cùng
    /// <paramref name="extraSecrets"/> (mật khẩu đã đọc, chuỗi kết nối thật của lệnh — kể cả từ appsettings) không xuất hiện.
    /// DEV-FIX-076 (BUG-077): <paramref name="extraSecrets"/> và mật khẩu trong chúng là bí mật nhóm 8(a) — không xuất hiện ở bất kỳ vị trí nào,
    /// kể cả khi là một phần của đoạn trong nháy dạng khóa/kiểu.
    /// DEV-FIX-085 (QS-076-1, ADR-004 §4.7 mục 15, phương án P3): lỗi SQLite có mã trong bảng thì thêm câu gợi ý cố định ở cuối dòng.
    /// </summary>
    /// <param name="sentence">Câu chính tiếng Việt (không có dấu chấm cuối).</param>
    public static string DescribeUnexpected(string sentence, Exception exception, ParsedCommandLine parsed, Func<string, string?> environment,
        params string?[] extraSecrets)
    {
        var (secrets, strict) = Secrets(parsed, environment);
        foreach (var value in extraSecrets)
        {
            if (string.IsNullOrEmpty(value)) continue;
            secrets.Add(value);
            strict.Add(value);
            if (ConnectionPassword(value) is { Length: > 0 } connectionPassword)
            {
                secrets.Add(connectionPassword);
                strict.Add(connectionPassword);
            }
        }
        return OneLine($"{sentence} (Chi tiết: {exception.GetType().Name}: {Mask(exception.Message ?? "", secrets, strict)}).") + SqliteHint(exception, strict);
    }

    /// <summary>
    /// DEV-FIX-085 (QS-076-1): câu gợi ý chọn <b>chỉ</b> theo mã số <see cref="Microsoft.Data.Sqlite.SqliteException.SqliteErrorCode"/>, kể cả khi
    /// <c>SqliteException</c> nằm trong <c>DbUpdateException</c>. Không văn bản nào của SQLite được in thêm: văn bản đó có thể chứa thông điệp RAISE của
    /// trigger. Câu gợi ý trùng một bí mật nhóm 8(a) (không phân biệt hoa thường) thì bỏ cả câu.
    /// </summary>
    private static string SqliteHint(Exception exception, IReadOnlyCollection<string> strict)
    {
        Exception? current = exception;
        while (current is not (null or Microsoft.Data.Sqlite.SqliteException)) current = current.InnerException;
        var hint = (current as Microsoft.Data.Sqlite.SqliteException)?.SqliteErrorCode switch
        {
            5 or 6 => "CSDL đang bị khóa; dừng ứng dụng và công cụ khác đang mở tệp rồi chạy lại.",
            8 => "CSDL chỉ đọc; kiểm quyền ghi vào tệp và thư mục chứa tệp, và Mode= trong chuỗi kết nối.",
            10 or 13 => "lỗi đọc/ghi ổ đĩa hoặc đầy ổ; kiểm ổ đĩa rồi chạy lại.",
            11 => "tệp CSDL hỏng; không sửa tay, khôi phục từ bản sao lưu theo backup-restore.md.",
            14 => "không mở được tệp ở dòng \"CSDL:\"; kiểm đường dẫn và quyền.",
            19 => "CSDL từ chối ghi do ràng buộc hoặc trigger; báo bộ phận phát triển.",
            26 => "tệp ở dòng \"CSDL:\" không phải CSDL SQLite; kiểm lại đường dẫn.",
            _ => null
        };
        if (hint is null) return "";
        hint = " Gợi ý: " + hint;
        return strict.Any(s => s.Length > 0 && hint.Contains(s, StringComparison.OrdinalIgnoreCase)) ? "" : hint;
    }

    /// <summary>
    /// Che giá trị theo vị trí (xem mô tả lớp). <paramref name="secrets"/>: giá trị đã biết (dòng lệnh, biến môi trường, mật khẩu) để thay chuỗi con
    /// ở phần ngoài nháy của chi tiết .NET; giá trị ngắn hơn 4 ký tự không thay chuỗi con (để không làm hỏng số trong câu, ví dụ "tối đa 1000").
    /// </summary>
    public static string Mask(string text, IReadOnlyCollection<string> secrets) => Mask(text, secrets, []);

    /// <summary>
    /// Như <see cref="Mask(string, IReadOnlyCollection{string})"/>; <paramref name="strict"/>: bí mật nhóm 8(a) (DEV-FIX-076, BUG-077) — đoạn trong nháy
    /// <b>chứa</b> một giá trị này (không phân biệt hoa thường) không bao giờ được giữ. Giá trị trong <paramref name="strict"/> cũng nên có trong
    /// <paramref name="secrets"/> để được thay ở phần ngoài nháy.
    /// </summary>
    public static string Mask(string text, IReadOnlyCollection<string> secrets, IReadOnlyCollection<string> strict)
    {
        var appReader = text.StartsWith(AppReaderPrefix, StringComparison.Ordinal);
        // DEV-FIX-073 (BUG-074): chi tiết .NET — che trọn giá trị có dấu nháy TRƯỚC khi tách theo nháy (xem MaskValueSpans).
        if (!appReader) text = MaskValueSpans(text, secrets);
        var output = new StringBuilder(text.Length);
        var position = 0;
        var matches = (appReader ? AppReaderToken() : QuotedToken()).Matches(text);
        for (var i = 0; i < matches.Count; i++)
        {
            var match = matches[i];
            output.Append(MaskPlain(text[position..match.Index], secrets, appReader));
            position = match.Index + match.Length;
            if (match.Groups["assigned"].Success)
            {
                // 'khóa' = 'giá trị' (bộ đọc của ứng dụng; giá trị có thể chứa dấu nháy): khóa giữ nguyên, giá trị che.
                output.Append('\'').Append(match.Groups["key"].Value).Append("' = '").Append(Hidden).Append('\'');
                continue;
            }
            if (match.Groups["paren"].Success)
            {
                // 'khóa' (giá trị) — ví dụ AuthenticationSetup: khóa giữ nguyên, giá trị trong ngoặc che.
                output.Append('\'').Append(match.Groups["pkey"].Value).Append("' (").Append(Hidden).Append(')');
                continue;
            }
            var content = match.Groups["quoted"].Value;
            if (appReader || Kept(match, text, secrets, strict))
            {
                output.Append('\'').Append(content).Append('\'');
                continue;
            }
            // DEV-FIX-073 (BUG-074): đoạn bị che kéo dài tới dấu nháy cuối cùng trước đoạn được giữ kế tiếp (hoặc cuối chuỗi). Giá trị có dấu nháy
            // làm regex ghép sai cặp nháy; phần giữa hai dấu nháy của giá trị trước đây rơi ra "ngoài nháy" và được in nguyên văn.
            var next = i + 1;
            while (next < matches.Count && !Kept(matches[next], text, secrets, strict)) next++;
            var limit = next < matches.Count ? matches[next].Index : text.Length;
            position = text.LastIndexOf('\'', limit - 1) + 1;
            i = next - 1;
            output.Append('\'').Append(Hidden).Append('\'');
        }
        output.Append(MaskPlain(text[position..], secrets, appReader));
        return output.ToString();
    }

    /// <summary>
    /// Đoạn trong nháy của chi tiết .NET được giữ nguyên: dạng tên khóa/kiểu (<see cref="IsKeyLike"/>), đứng riêng (<see cref="StandsAlone"/>, QS-073-1),
    /// không trùng hệt giá trị đã biết và (DEV-FIX-076, BUG-077) không chứa bí mật nhóm 8(a).
    /// </summary>
    private static bool Kept(Match match, string text, IReadOnlyCollection<string> secrets, IReadOnlyCollection<string> strict)
    {
        var content = match.Groups["quoted"].Value;
        return IsKeyLike(content, text[..match.Index]) && StandsAlone(text, match) &&
            !secrets.Any(s => string.Equals(s, content, StringComparison.OrdinalIgnoreCase)) &&
            !strict.Any(s => s.Length > 0 && content.Contains(s, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// QS-073-1: đoạn <c>'…'</c> đứng riêng như trong thông điệp .NET (<c>at 'Khóa:Con'.</c>, <c>type 'System.Int32',</c>), không dính liền phần khác của
    /// một giá trị (<c>'System.X'&lt;đoạn&gt;'y'</c>, <c>x'Khóa'</c>). Trước: đầu chuỗi, khoảng trắng, <c>( [ "</c>. Sau: cuối chuỗi, khoảng trắng,
    /// <c>, ; ) ] "</c>, hoặc <c>. : ! ?</c> rồi tới cuối chuỗi/khoảng trắng.
    /// </summary>
    private static bool StandsAlone(string text, Match match)
    {
        var start = match.Index;
        if (start > 0 && text[start - 1] is var before && !char.IsWhiteSpace(before) && before is not ('(' or '[' or '"')) return false;
        var end = match.Index + match.Length;
        if (end >= text.Length) return true;
        var after = text[end];
        if (char.IsWhiteSpace(after) || after is ',' or ';' or ')' or ']' or '"') return true;
        return after is '.' or ':' or '!' or '?' && (end + 1 >= text.Length || char.IsWhiteSpace(text[end + 1]));
    }

    /// <summary>
    /// DEV-FIX-073 (BUG-074): bước che của chi tiết .NET trước khi tách theo nháy.
    /// <list type="number">
    /// <item>giá trị đã biết đứng trọn trong nháy (<c>'&lt;giá trị&gt;'</c>, mọi độ dài) → <c>'…'</c> (như bản <c>1d994b9</c>);</item>
    /// <item>giá trị đã biết có dấu nháy đơn (từ 4 ký tự) → <c>…</c> ở mọi vị trí;</item>
    /// <item>mẫu .NET <c>value '&lt;giá trị&gt;' is not supported</c> và <c>value '&lt;giá trị&gt;' at '</c>: giá trị là đoạn từ nháy mở sau "value "
    /// tới dấu nháy <b>cuối cùng</b> đứng trước " is not supported" / " at '" → <c>'…'</c>, kể cả giá trị không biết trước (appsettings, biến môi
    /// trường ngoài danh sách) và giá trị có bao nhiêu dấu nháy cũng vậy.</item>
    /// </list>
    /// </summary>
    private static string MaskValueSpans(string text, IReadOnlyCollection<string> secrets)
    {
        foreach (var secret in secrets.Where(s => s.Length > 0).OrderByDescending(s => s.Length))
            text = text.Replace("'" + secret + "'", "'" + Hidden + "'", StringComparison.OrdinalIgnoreCase);
        foreach (var secret in secrets.Where(s => s.Length >= 4 && s.Contains('\'')).OrderByDescending(s => s.Length))
            text = text.Replace(secret, Hidden, StringComparison.OrdinalIgnoreCase);
        return DotNetValue().Replace(text, "${lead}" + Hidden + "'");
    }

    /// <summary>Đoạn trong nháy của chi tiết .NET được giữ: tên khóa được chấp nhận, đường dẫn khóa sau "at ", tên kiểu <c>System.*</c>.</summary>
    private static bool IsKeyLike(string content, string before) =>
        CommandLineArguments.IsAcceptedCommandHostKey(content) ||
        before.EndsWith(" at ", StringComparison.Ordinal) && ConfigurationPath().IsMatch(content) ||
        TypeName().IsMatch(content);

    private static string MaskPlain(string plain, IReadOnlyCollection<string> secrets, bool appReader)
    {
        if (plain.Length == 0) return plain;
        var masked = plain;
        // Thông điệp của bộ đọc ứng dụng: giá trị chỉ nằm ở các vị trí đã che; không thay chuỗi con để không che nhầm câu quy tắc (H13).
        if (!appReader)
            foreach (var secret in secrets.Where(s => s.Length >= 4).OrderByDescending(s => s.Length))
                masked = masked.Replace(secret, Hidden, StringComparison.OrdinalIgnoreCase);
        return PasswordPair().Replace(masked, "${key}=" + Hidden);
    }

    /// <summary>
    /// Giá trị đã biết (<c>All</c>) và bí mật nhóm 8(a) trong số đó (<c>Strict</c>, DEV-FIX-076/BUG-077): <c>MSA_ADMIN_PASSWORD</c>, mật khẩu trong
    /// chuỗi kết nối, giá trị của khóa có tên chứa <c>password</c>/<c>secret</c>/<c>key</c> (dòng lệnh hoặc biến môi trường).
    /// </summary>
    private static (List<string> All, List<string> Strict) Secrets(ParsedCommandLine parsed, Func<string, string?> environment)
    {
        var secrets = new List<string>();
        var strict = new List<string>();
        void Add(string? value, bool secret = false)
        {
            if (string.IsNullOrEmpty(value)) return;
            secrets.Add(value);
            if (secret) strict.Add(value);
            if (value.Trim() is { Length: > 0 } trimmed && trimmed.Length != value.Length)
            {
                secrets.Add(trimmed);
                if (secret) strict.Add(trimmed);
            }
            // DEV-FIX-067 (BUG-060, S40): .NET có thể đưa đường dẫn đã chuẩn hóa (dấu '/' → '\', thêm '\' cuối) vào thông điệp.
            if (FullPath(value) is { } full)
            {
                secrets.Add(full);
                secrets.Add(Path.TrimEndingDirectorySeparator(full));
            }
        }
        foreach (var (key, value) in parsed.HostSettings) Add(value, IsSecretKey(key));
        Add(environment(AdminCommand.PasswordVariable), secret: true);
        // DEV-FIX-067 (BUG-060, S51/S53): giá trị của các khóa được chấp nhận lấy từ biến môi trường (Khóa__Con, ASPNETCORE_/DOTNET_ cho khóa host).
        foreach (var key in CommandLineArguments.CommandHostKeys)
        {
            Add(environment(key.Replace(":", "__", StringComparison.Ordinal)), IsSecretKey(key));
            if (!key.Contains(':', StringComparison.Ordinal))
            {
                Add(environment("ASPNETCORE_" + key.ToUpperInvariant()), IsSecretKey(key));
                Add(environment("DOTNET_" + key.ToUpperInvariant()), IsSecretKey(key));
            }
        }
        // Mật khẩu trong chuỗi kết nối (dòng lệnh hoặc biến môi trường), phòng khi chi tiết .NET trích riêng giá trị này.
        foreach (var connection in new[] { parsed.HostSettings.GetValueOrDefault(CommandLineArguments.DatabaseKey), environment("ConnectionStrings__AnalyzerDatabase") })
            if (ConnectionPassword(connection) is { Length: > 0 } connectionPassword)
            {
                secrets.Add(connectionPassword);
                strict.Add(connectionPassword);
            }
        return (secrets, strict);
    }

    /// <summary>ADR-004 §4.7 mục 8(a): tham số có tên chứa <c>password</c>/<c>secret</c>/<c>key</c> là bí mật.</summary>
    private static bool IsSecretKey(string key) =>
        key.Contains("password", StringComparison.OrdinalIgnoreCase) || key.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("key", StringComparison.OrdinalIgnoreCase);

    private static string? FullPath(string value)
    {
        if (value.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathRooted(value.Trim())) return null;
        try
        {
            var full = Path.GetFullPath(value.Trim());
            return string.Equals(full, value, StringComparison.Ordinal) ? null : full;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static string? ConnectionPassword(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return null;
        try { return new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connectionString).Password; }
        catch (ArgumentException) { return null; }
        catch (FormatException) { return null; }
    }

    private static string OneLine(string text) => text.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\r', ' ').Replace('\n', ' ');

    /// <summary>
    /// Thông điệp của bộ đọc ứng dụng. Thứ tự thử: <c>'khóa' = 'giá trị'</c> (giá trị tới trước " không hợp lệ", có thể chứa nháy);
    /// <c>'khóa' (giá trị)</c>; đoạn trong nháy khác (tên khóa).
    /// </summary>
    [GeneratedRegex(@"'(?<key>[^']*)' = '(?<assigned>.*?)'(?= không hợp lệ)|'(?<pkey>[^']*)' \((?<paren>[^)]*)\)|'(?<quoted>[^']*)'", RegexOptions.Singleline)]
    private static partial Regex AppReaderToken();

    /// <summary>Chi tiết .NET: đoạn trong nháy đơn.</summary>
    [GeneratedRegex(@"'(?<quoted>[^']*)'", RegexOptions.Singleline)]
    private static partial Regex QuotedToken();

    /// <summary>DEV-FIX-073 (BUG-074): giá trị trong hai mẫu thông điệp .NET; <c>.*</c> tham lam để lấy tới dấu nháy cuối cùng của giá trị.</summary>
    [GeneratedRegex(@"(?<lead>\bvalue ')(?<value>.*)'(?= is not supported| at ')", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex DotNetValue();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.]*(:[A-Za-z0-9_.]+)*$")]
    private static partial Regex ConfigurationPath();

    [GeneratedRegex(@"^System(\.[A-Za-z_][A-Za-z0-9_`]*)+(\[[A-Za-z0-9_.`, \[\]]*\])?$")]
    private static partial Regex TypeName();

    [GeneratedRegex(@"(?<key>\b(?:password|pwd))\s*=\s*[^;'""\s]*", RegexOptions.IgnoreCase)]
    private static partial Regex PasswordPair();
}
