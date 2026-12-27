using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Infrastructure.Auditing;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Infrastructure.Identity;
using MSA.Analyzer.Core.Interfaces;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Infrastructure.DependencyInjection;

public static class ServiceCollectionExtensions
{
    /// <param name="environmentName">
    /// Môi trường chạy (quyết định chế độ bộ canh lệnh ghi, ADR-003 §4.5.8): Development/Testing ném lỗi, còn lại ghi log Error.
    /// Không truyền thì đọc khóa <c>environment</c> của cấu hình host; không có thì coi là Production.
    /// </param>
    public static IServiceCollection AddAnalyzerInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        string? environmentName = null)
    {
        var connectionString = configuration.GetConnectionString("AnalyzerDatabase")
            ?? throw new InvalidOperationException(
                "Chưa cấu hình chuỗi kết nối 'AnalyzerDatabase'.");

        // DEV-FIX-031A (ADR-003 §4.5): cổng ghi FIFO trong tiến trình + bộ canh lệnh ghi; cấu hình sai thì dừng khi khởi động.
        var writeGate = SqliteWriteGateOptions.FromConfiguration(configuration, environmentName ?? configuration["environment"] ?? "Production");
        services.AddSingleton(writeGate);
        services.AddSingleton(sp => new SqliteWriteGateSetup(writeGate, sp.GetService<ILoggerFactory>()));
        services.AddDbContext<AnalyzerDbContext>((sp, options) =>
            options.UseSqlite(connectionString).UseSqliteWriteGate(sp.GetRequiredService<SqliteWriteGateSetup>()));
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
        // TASK-034 (ADR-002 §4.1, §4.4 mục 4): Identity cục bộ trên AnalyzerDbContext; người dùng hiện hành qua ICurrentUser
        // (tầng Web đăng ký bản đọc từ HttpContext, bản này chỉ là mặc định khi không có HTTP).
        services.AddAnalyzerIdentityCore();
        services.TryAddScoped<MSA.Analyzer.Core.Security.ICurrentUser, NoCurrentUser>();
        services.AddScoped<UserAdministrationService>();
        // TASK-035 (ADR-002 §4.6): nhật ký kiểm toán. Tầng Web đăng ký IAuditRequestContext đọc từ HttpContext (IP, mã yêu cầu).
        services.TryAddScoped<MSA.Analyzer.Core.Auditing.IAuditRequestContext>(_ => NoAuditRequestContext.Instance);
        services.AddScoped<AuditTrail>();
        services.AddScoped<AuditLog>();
        services.TryAddSingleton<AuditFailureThrottle>();
        services.AddScoped<AuditQueryService>();
        // TASK-043 (SPEC-QR-PRINT v1.1 §8, AC-QR-05): tiêu chí tem QR Qr:Criteria:*; cấu hình sai thì dừng khi khởi động (nêu tên khóa,
        // không in giá trị). Không có khóa nào: mặc định QR-PASS-CRITERIA v1.1. Hàm quyết định thuần; nơi gọi: QrApprovalService (TASK-044).
        var qrCriteria = MSA.Analyzer.Core.Qr.QrCriteriaOptions.FromConfiguration(
            configuration.GetSection(MSA.Analyzer.Core.Qr.QrCriteriaOptions.SectionName).AsEnumerable(makePathsRelative: true));
        services.AddSingleton(qrCriteria);
        services.AddSingleton(new MSA.Analyzer.Core.Qr.QrEligibilityService(qrCriteria));
        // TASK-044 (SPEC-QR-PRINT v1.1 §8, ADR-007 §31, AC-QR-12): Qr:Enabled, Qr:PublicBaseUrl, Qr:Approval:*; sai thì dừng khi khởi động.
        services.AddSingleton(MSA.Analyzer.Infrastructure.Qr.QrOptions.FromConfiguration(configuration));
        services.AddSingleton<MSA.Analyzer.Infrastructure.Qr.LabelCodeGenerator>();
        services.AddScoped(sp => new MSA.Analyzer.Infrastructure.Qr.QrApprovalService(sp.GetRequiredService<AnalyzerDbContext>(),
            sp.GetRequiredService<MSA.Analyzer.Core.Qr.QrEligibilityService>(), sp.GetRequiredService<MSA.Analyzer.Infrastructure.Qr.QrOptions>(),
            sp.GetRequiredService<AuditTrail>(), sp.GetRequiredService<AuditLog>(), sp.GetRequiredService<MSA.Analyzer.Infrastructure.Qr.LabelCodeGenerator>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<MSA.Analyzer.Infrastructure.Qr.QrApprovalService>>()));
        // TASK-045 (SPEC-QR-PRINT v1.1 §3.4, ADR-007 §29.2): mở/tải tem. Hàm dựng tem do tầng Web truyền vào.
        services.AddScoped<MSA.Analyzer.Infrastructure.Qr.LabelRenderService>();
        services.AddScoped<MSA.Analyzer.Infrastructure.Qr.LabelLookupService>();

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
