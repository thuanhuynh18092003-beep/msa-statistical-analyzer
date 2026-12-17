using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Core.Interfaces;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Infrastructure.DependencyInjection;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddAnalyzerInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("AnalyzerDatabase")
            ?? throw new InvalidOperationException(
                "Chưa cấu hình chuỗi kết nối 'AnalyzerDatabase'.");

        services.AddDbContext<AnalyzerDbContext>(options =>
            options.UseSqlite(connectionString));
        services.AddScoped<IStudyService, StudyService>();
        services.AddScoped<IDashboardService, DashboardService>();
        services.AddScoped<GrrWorksheetService>();
        services.AddScoped<ArrWorksheetService>();
        services.AddScoped<ArrFileService>();
        services.AddScoped<ArrAnalysisService>();
        // TASK-031 (ADR-003 §4.1 bước 2): giới hạn số phân tích chạy đồng thời toàn tiến trình.
        services.AddSingleton(AnalysisConcurrencyLimiter.FromConfiguration(configuration, Environment.ProcessorCount));
        services.AddScoped<IAttributeAgreementCalculator, MSA.Analyzer.Core.ARR.AttributeAgreementCalculator>();
        services.AddScoped<GrrFileService>();
        // TASK-026: phát hành và lưu phiên bản báo cáo. IReportDocumentRenderer do tầng Web đăng ký.
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(ReadReportStorageOptions(configuration));
        services.AddScoped<ReportVersionService>();

        return services;
    }

    /// <summary><c>Reports:MaxStoredFileBytes</c>: số nguyên dương (byte); không cấu hình thì 10 MB.</summary>
    public static ReportStorageOptions ReadReportStorageOptions(IConfiguration configuration)
    {
        var value = configuration["Reports:MaxStoredFileBytes"];
        if (string.IsNullOrWhiteSpace(value)) return new();
        if (long.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var bytes) && bytes > 0)
            return new(bytes);
        throw new InvalidOperationException($"Cấu hình 'Reports:MaxStoredFileBytes' = '{value}' không hợp lệ: phải là số nguyên dương (byte).");
    }
}
