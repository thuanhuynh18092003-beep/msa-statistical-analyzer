using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
        services.AddScoped<IAttributeAgreementCalculator, MSA.Analyzer.Core.ARR.AttributeAgreementCalculator>();
        services.AddScoped<GrrFileService>();

        return services;
    }
}
