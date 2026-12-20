using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// TASK-032 (ADR-004 §4.6): <c>/healthz</c> ẩn danh, chỉ trả <c>Healthy</c> (200) hoặc <c>Unhealthy</c> (503), không lộ chi tiết.
/// Kiểm: mở được tệp CSDL hiện có và đọc lược đồ; thư mục log (nếu có cấu hình) ghi được. Chỉ nhận GET/HEAD.
/// </summary>
public static class HealthEndpoints
{
    public const string Path = "/healthz";

    public static IServiceCollection AddAnalyzerHealthChecks(this IServiceCollection services)
    {
        services.AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>("database", timeout: TimeSpan.FromSeconds(10))
            .AddCheck<LogDirectoryHealthCheck>("log-directory", timeout: TimeSpan.FromSeconds(10));
        return services;
    }

    public static IEndpointConventionBuilder MapAnalyzerHealthChecks(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapHealthChecks(Path, new HealthCheckOptions { AllowCachingResponses = false })
            .WithMetadata(new HttpMethodMetadata([HttpMethods.Get, HttpMethods.Head]));
}

/// <summary>
/// Mở CSDL ở chế độ chỉ đọc, không tạo tệp mới (tệp bị đổi tên/xóa → lỗi, không tạo CSDL rỗng), không dùng pool, rồi đọc lược đồ.
/// Không qua EF nên không đi qua cổng ghi; chỉ đọc nên không tranh khóa ghi.
/// </summary>
internal sealed class DatabaseHealthCheck(IConfiguration configuration) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var builder = new SqliteConnectionStringBuilder(configuration.GetConnectionString("AnalyzerDatabase"));
            if (builder.Mode != SqliteOpenMode.Memory && builder.DataSource != ":memory:")
                builder.Mode = SqliteOpenMode.ReadOnly;
            builder.Pooling = false;
            builder.DefaultTimeout = 5;
            await using var connection = new SqliteConnection(builder.ToString());
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master";
            await command.ExecuteScalarAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception e) when (e is SqliteException or InvalidOperationException or ArgumentException or IOException)
        {
            return HealthCheckResult.Unhealthy("Không mở được CSDL.", e);
        }
    }
}

/// <summary>Tạo rồi xóa một tệp thử trong thư mục log. Không cấu hình log tệp thì luôn đạt.</summary>
internal sealed class LogDirectoryHealthCheck(DeploymentSettings settings) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (settings.LogDirectory is not { } directory) return Task.FromResult(HealthCheckResult.Healthy());
        try
        {
            var probe = System.IO.Path.Combine(directory, $".healthz-{Guid.NewGuid():N}.tmp");
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
            }
            return Task.FromResult(HealthCheckResult.Healthy());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy("Không ghi được thư mục log.", e));
        }
    }
}
