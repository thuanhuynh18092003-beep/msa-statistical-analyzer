using Microsoft.Data.Sqlite;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// SP-07: content root và đường dẫn SQLite không phụ thuộc thư mục làm việc của tiến trình.
/// </summary>
public static class AppPaths
{
    public const string ProjectFileName = "MSA.Analyzer.Web.csproj";

    /// <summary>
    /// Trả về content root cần dùng, hoặc <c>null</c> khi người vận hành đã chỉ định rõ
    /// (<c>--contentRoot</c>, <c>ASPNETCORE_CONTENTROOT</c>, <c>DOTNET_CONTENTROOT</c>) để giữ nguyên lựa chọn đó.
    /// <list type="bullet">
    /// <item>Bản publish: thư mục chứa ứng dụng (<paramref name="baseDirectory"/>).</item>
    /// <item>Chạy từ thư mục build <c>bin/&lt;cấu hình&gt;/&lt;TFM&gt;</c> của project (ví dụ <c>dotnet run</c>): thư mục project,
    /// giống content root mặc định trước đây, nên CSDL mặc định vẫn là <c>src/MSA.Analyzer.Web/App_Data/msa-analyzer.db</c>.</item>
    /// </list>
    /// </summary>
    public static string? ResolveContentRoot(string[] args, string baseDirectory, Func<string, string?> environment)
    {
        if (HasExplicitContentRoot(args) ||
            !string.IsNullOrWhiteSpace(environment("ASPNETCORE_CONTENTROOT")) ||
            !string.IsNullOrWhiteSpace(environment("DOTNET_CONTENTROOT")))
            return null;

        var appDirectory = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory)));
        var bin = appDirectory.Parent?.Parent;
        var project = bin?.Parent;
        if (bin is not null && project is not null &&
            bin.Name.Equals("bin", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(Path.Combine(project.FullName, ProjectFileName)))
            return project.FullName;
        return appDirectory.FullName;
    }

    private static bool HasExplicitContentRoot(string[] args) => args.Any(arg =>
    {
        var name = arg.TrimStart('-', '/');
        return name.Equals("contentRoot", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("contentRoot=", StringComparison.OrdinalIgnoreCase);
    });

    /// <summary>
    /// Giải <c>Data Source</c> tương đối theo content root. Đường dẫn tuyệt đối, CSDL trong bộ nhớ
    /// và URI <c>file:</c> được giữ nguyên.
    /// </summary>
    public static string ResolveSqliteConnectionString(string connectionString, string contentRoot)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        var source = builder.DataSource;
        if (string.IsNullOrWhiteSpace(source) || source == ":memory:" || builder.Mode == SqliteOpenMode.Memory ||
            source.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || Path.IsPathRooted(source))
            return connectionString;
        builder.DataSource = Path.GetFullPath(Path.Combine(contentRoot, source));
        return builder.ToString();
    }

    /// <summary>Thư mục chứa tệp CSDL (để tạo trước khi migrate), hoặc <c>null</c> nếu không áp dụng.</summary>
    public static string? DatabaseDirectory(string connectionString)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(builder.DataSource) || builder.Mode == SqliteOpenMode.Memory ||
            builder.DataSource == ":memory:" || !Path.IsPathRooted(builder.DataSource)) return null;
        return Path.GetDirectoryName(builder.DataSource);
    }
}
