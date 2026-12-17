using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.Hosting;

/// <summary>SP-07, SP-09, SP-10 (DEV-FIX-027A).</summary>
public sealed class HostingConfigurationTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "msa-devfix027a-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    private static string? NoEnvironment(string _) => null;

    [Fact]
    public void ContentRoot_ForProjectBuildOutput_IsProjectDirectory()
    {
        var project = Directory.CreateDirectory(Path.Combine(root, "src", "MSA.Analyzer.Web")).FullName;
        File.WriteAllText(Path.Combine(project, AppPaths.ProjectFileName), "<Project />");
        var output = Directory.CreateDirectory(Path.Combine(project, "bin", "Release", "net10.0")).FullName;
        Assert.Equal(project, AppPaths.ResolveContentRoot([], output + Path.DirectorySeparatorChar, NoEnvironment));
    }

    [Fact]
    public void ContentRoot_ForPublishedApplication_IsApplicationDirectory()
    {
        var publish = Directory.CreateDirectory(Path.Combine(root, "publish")).FullName;
        Assert.Equal(publish, AppPaths.ResolveContentRoot([], publish + Path.DirectorySeparatorChar, NoEnvironment));
        // Thư mục bin/... không thuộc project Web (ví dụ thư mục test) vẫn dùng chính thư mục ứng dụng.
        var other = Directory.CreateDirectory(Path.Combine(root, "tests", "bin", "Release", "net10.0")).FullName;
        Assert.Equal(other, AppPaths.ResolveContentRoot([], other, NoEnvironment));
    }

    [Theory]
    [InlineData("--contentRoot", "D:\\khac")]
    [InlineData("--contentroot=D:\\khac", null)]
    [InlineData("/contentRoot", "D:\\khac")]
    public void ContentRoot_ExplicitArgument_IsRespected(string first, string? second)
    {
        string[] args = second is null ? [first] : [first, second];
        Assert.Null(AppPaths.ResolveContentRoot(args, root, NoEnvironment));
    }

    [Theory]
    [InlineData("ASPNETCORE_CONTENTROOT")]
    [InlineData("DOTNET_CONTENTROOT")]
    public void ContentRoot_ExplicitEnvironment_IsRespected(string variable)
    {
        Assert.Null(AppPaths.ResolveContentRoot([], root, name => name == variable ? "D:\\khac" : null));
    }

    [Fact]
    public void Sqlite_RelativeDataSource_IsResolvedAgainstContentRoot_KeepingDefaultLocation()
    {
        var resolved = AppPaths.ResolveSqliteConnectionString("Data Source=App_Data/msa-analyzer.db", root);
        Assert.Equal(Path.GetFullPath(Path.Combine(root, "App_Data", "msa-analyzer.db")), new SqliteConnectionStringBuilder(resolved).DataSource);
        Assert.Equal(Path.Combine(root, "App_Data"), AppPaths.DatabaseDirectory(resolved));
    }

    [Theory]
    [InlineData("Data Source=:memory:")]
    [InlineData("Data Source=shared;Mode=Memory;Cache=Shared")]
    [InlineData("Data Source=file:msa.db?mode=ro")]
    public void Sqlite_InMemoryAndUriSources_AreUnchanged(string connectionString)
    {
        Assert.Equal(connectionString, AppPaths.ResolveSqliteConnectionString(connectionString, root));
    }

    [Fact]
    public void Sqlite_AbsoluteDataSource_IsUnchanged()
    {
        var absolute = $"Data Source={Path.Combine(root, "x.db")}";
        Assert.Equal(absolute, AppPaths.ResolveSqliteConnectionString(absolute, "C:\\khac"));
    }

    private static IConfigurationRoot Load(params string[] files)
    {
        var builder = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory);
        foreach (var file in files) builder.AddJsonFile(file, optional: false);
        return builder.Build();
    }

    [Fact]
    public void Production_DoesNotLogEverySqlCommand_AndRestrictsAllowedHosts()
    {
        var production = Load("appsettings.json", "appsettings.Production.json");
        Assert.Equal("Warning", production["Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command"]);
        var hosts = production["AllowedHosts"];
        Assert.False(string.IsNullOrWhiteSpace(hosts));
        Assert.DoesNotContain("*", hosts!.Split(';'));
        Assert.Contains("localhost", hosts.Split(';'));
        // Chuỗi kết nối mặc định: vị trí CSDL giữ nguyên; TASK-031 (ADR-003 §4.2) ghi tường minh thời gian chờ khóa 30 s.
        Assert.Equal("Data Source=App_Data/msa-analyzer.db;Default Timeout=30", production.GetConnectionString("AnalyzerDatabase"));
    }
}
