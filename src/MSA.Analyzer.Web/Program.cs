using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Infrastructure.DependencyInjection;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Web.Hosting;
using MSA.Analyzer.Web.Security;
using System.Globalization;

// BUG-019 (ADR-004 §4.5 bước 1): log console ghi UTF-8 cả khi stdout/stderr được chuyển hướng ra tệp hoặc pipe
// (trên Windows .NET mặc định dùng code page OEM của console, chữ tiếng Việt có dấu bị lỗi mã). Đặt trước khi tạo logger.
try { Console.OutputEncoding = System.Text.Encoding.UTF8; }
catch (IOException)
{
    // Tiến trình không gắn console (SetConsoleOutputCP lỗi): giữ mã hóa mặc định, không chặn khởi động.
}

var vietnameseCulture = CultureInfo.GetCultureInfo("vi-VN");
CultureInfo.DefaultThreadCurrentCulture = vietnameseCulture;
CultureInfo.DefaultThreadCurrentUICulture = vietnameseCulture;

// DEV-FIX-039A (BUG-054): lệnh một lần (recompute-study-status, create-admin) — tách cờ/tham số của lệnh khỏi tham số cấu hình host
// TRƯỚC khi dựng host; host chỉ nhận "--Khóa=giá trị" đã tách. Dòng lệnh sai hoặc mơ hồ → mã 2, chưa mở hay tạo tệp nào.
var commandLine = CommandLineArguments.Parse(args);
if (commandLine.Error is not null)
{
    Console.Error.WriteLine(commandLine.Error);
    return 2;
}
var hostArgs = commandLine.HostArgs;

// DEV-FIX-057 (BUG-059): lệnh một lần — cấu hình sai khi dựng host (giá trị khóa sai kiểu, --contentRoot không tồn tại…) → một dòng tiếng Việt,
// mã 2, không stack trace, chưa mở hay tạo tệp CSDL. Khởi động web: bộ lọc "when" không bắt, ngoại lệ dừng tiến trình như trước (TASK-032).
WebApplication app;
DeploymentSettings deployment;
bool fileLogging;
try
{
    (app, deployment, fileLogging) = BuildApplication(hostArgs, oneShotCommand: commandLine.Command is not null);
}
catch (Exception e) when (commandLine.Command is not null)
{
    Console.Error.WriteLine(CommandHostFailure.Describe(commandLine, e, Environment.GetEnvironmentVariable));
    return CommandHostFailure.ExitCode;
}

static (WebApplication App, DeploymentSettings Deployment, bool FileLogging) BuildApplication(string[] hostArgs, bool oneShotCommand)
{
    // SP-07: content root theo vị trí ứng dụng, không theo thư mục làm việc (trừ khi được chỉ định rõ).
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = hostArgs,
        ContentRootPath = AppPaths.ResolveContentRoot(hostArgs, AppContext.BaseDirectory, Environment.GetEnvironmentVariable)
    });
    // SP-03/SP-10: không phát header "Server: Kestrel".
    // TASK-034 (ADR-002 §4.7): tối đa 500 kết nối đồng thời (Kestrel:Limits:MaxConcurrentConnections); IIS in-process dùng giới hạn của IIS.
    builder.WebHost.ConfigureKestrel((context, options) =>
    {
        options.AddServerHeader = false;
        options.Limits.MaxConcurrentConnections = context.Configuration.GetValue<long?>("Kestrel:Limits:MaxConcurrentConnections") ?? 500;
    });

    // SP-07: Data Source tương đối được giải theo content root.
    var configuredDatabase = builder.Configuration.GetConnectionString("AnalyzerDatabase");
    if (!string.IsNullOrWhiteSpace(configuredDatabase))
        builder.Configuration["ConnectionStrings:AnalyzerDatabase"] =
            AppPaths.ResolveSqliteConnectionString(configuredDatabase, builder.Environment.ContentRootPath);

    // TASK-032 (ADR-004 §4.3–4.6): cấu hình triển khai; giá trị sai thì dừng khi khởi động, thông điệp nêu tên khóa.
    var deployment = DeploymentSettings.Read(builder.Configuration, builder.Environment.ContentRootPath);
    builder.Services.AddSingleton(deployment);
    // TASK-039 mục 3 (R3): Host không thuộc AllowedHosts → 400 với trang tĩnh tiếng Việt và header bảo mật (Host Filtering chuẩn vẫn quyết định).
    builder.Services.AddInvalidHostPage();
    // SP-15: khóa Data Protection bền vững (DataProtection:KeysPath), tên ứng dụng cố định.
    deployment.ConfigureDataProtection(builder.Services);
    // ADR-004 §4.3: HSTS không includeSubDomains, không preload; max-age theo Hsts:MaxAgeDays (mặc định 1 ngày).
    builder.Services.AddHsts(options =>
    {
        options.MaxAge = deployment.HstsMaxAge;
        options.IncludeSubDomains = false;
        options.Preload = false;
    });
    // ADR-004 §4.3: cookie antiforgery và TempData có Secure khi yêu cầu qua HTTPS (Cookies:SecurePolicy=Always: luôn Secure).
    builder.Services.AddAntiforgery(options => options.Cookie.SecurePolicy = deployment.CookieSecurePolicy);
    builder.Services.Configure<Microsoft.AspNetCore.Mvc.CookieTempDataProviderOptions>(options =>
        options.Cookie.SecurePolicy = deployment.CookieSecurePolicy);
    // ADR-004 §4.5 bước 2 (PO-T4, PO-T5): log tệp Serilog UTF-8 xoay vòng, giữ 90 ngày (Logging:File:Path).
    var fileLogging = builder.Logging.AddFileLogging(deployment);
    // DEV-FIX-076 (QS-073-4, ADR-004 §4.7 mục 3–4): lệnh một lần không in log của EF Core ra console — khi lưu/mở CSDL lỗi, log mức Error của EF chứa
    // stack trace và văn bản lỗi SQLite chưa qua bộ che (ví dụ thông điệp RAISE của trigger). Dòng lỗi tiếng Việt trên stderr vẫn đủ; log tệp và
    // Windows Event Log giữ nguyên. Khởi động web không đổi.
    if (oneShotCommand)
        builder.Logging.AddFilter<Microsoft.Extensions.Logging.Console.ConsoleLoggerProvider>("Microsoft.EntityFrameworkCore", LogLevel.None);
    // ADR-004 §4.6: /healthz.
    builder.Services.AddAnalyzerHealthChecks();

    var reportFont = MSA.Analyzer.Web.Reporting.ReportFontResolver.FindFont(builder.Configuration["Reports:FontPath"]);
    if (reportFont is not null)
    {
        PdfSharp.Fonts.GlobalFontSettings.FontResolver = new MSA.Analyzer.Web.Reporting.ReportFontResolver(reportFont);
        MigraDoc.PredefinedFontsAndChars.ErrorFontName = "MSA Report";
    }

    builder.Services.AddRazorPages().AddMvcOptions(options =>
    {
        options.ModelBinderProviders.Insert(0, new MSA.Analyzer.Web.SpecificationLimitBinder());
        options.Filters.Add<RequestFailureFilter>();
        // BUG-033: POST không khớp handler của mọi trang Razor trả 405/404 thay vì dựng view với model chưa khởi tạo (500).
        options.Filters.Add(new RejectUnmatchedHandlerAttribute());
        // TASK-034 (ADR-002 §4.4 mục 2–3): quyền cấp trang trước UploadRequestGuard (800 < 950), quyền theo handler sau khi chọn handler.
        options.Filters.Add<PagePermissionAuthorizationFilter>(PagePermissionAuthorizationFilter.FilterOrder);
        options.Filters.Add<HandlerPermissionPageFilter>(-1000);
        // TASK-044 (SPEC-QR-PRINT v1.1 §8): Qr:Enabled=false → handler tem QR trả 404 trước kiểm quyền (700 < 800), không ghi gì.
        options.Filters.Add<MSA.Analyzer.Web.Security.QrFeatureFilter>(MSA.Analyzer.Web.Security.QrFeatureFilter.FilterOrder);
        // SP-01: Worksheet GR&R gắn tới 10.000 ô vào một danh sách; giới hạn mặc định của MVC là 1.024 phần tử.
        options.MaxModelBindingCollectionSize = MSA.Analyzer.Web.Pages.GRR.WorksheetModel.MaxFormFields;
        var messages = options.ModelBindingMessageProvider;
        messages.SetAttemptedValueIsInvalidAccessor((value, field) => $"Giá trị '{value}' không hợp lệ cho trường {field}.");
        messages.SetMissingBindRequiredValueAccessor(field => $"Trường {field} là bắt buộc.");
        messages.SetMissingKeyOrValueAccessor(() => "Vui lòng nhập đầy đủ dữ liệu bắt buộc.");
        messages.SetNonPropertyAttemptedValueIsInvalidAccessor(value => $"Giá trị '{value}' không hợp lệ.");
        messages.SetUnknownValueIsInvalidAccessor(field => $"Giá trị của trường {field} không hợp lệ.");
        messages.SetValueIsInvalidAccessor(value => $"Giá trị '{value}' không hợp lệ.");
        messages.SetValueMustBeANumberAccessor(field => $"Trường {field} phải là một số.");
        messages.SetValueMustNotBeNullAccessor(field => $"Vui lòng nhập trường {field}.");
    });
    // DEV-FIX-031A: môi trường quyết định chế độ bộ canh lệnh ghi (ADR-003 §4.5.8).
    builder.Services.AddAnalyzerInfrastructure(builder.Configuration, builder.Environment.EnvironmentName);
    // TASK-045 (AC-QR-42): module QR của tem nhỏ hơn 0,5 mm với Qr:Label:* và Qr:PublicBaseUrl hiện hành → dừng khởi động.
    LabelPrinting.Validate(MSA.Analyzer.Infrastructure.Qr.QrOptions.FromConfiguration(builder.Configuration));
    // TASK-026: dựng tệp báo cáo cho việc phát hành phiên bản (Infrastructure không phụ thuộc tầng Web).
    builder.Services.AddSingleton<MSA.Analyzer.Infrastructure.Services.IReportDocumentRenderer, MSA.Analyzer.Web.Reporting.ReportDocumentRenderer>();
    builder.Services.AddSingleton(TimeProvider.System);
    // BUG-014: log cảnh báo (có giới hạn tần suất) khi từ chối yêu cầu vượt giới hạn số trường/dung lượng.
    builder.Services.AddSingleton<RequestLimitLogger>();
    builder.Services.AddSingleton<LabelLookupLogger>();
    builder.Services.AddSingleton<MSA.Analyzer.Web.Pages.ARR.ArrImportStore>();
    // SP-12: bộ đệm xem trước GR&R có giới hạn dung lượng/số mục/thời hạn.
    builder.Services.AddSingleton<MSA.Analyzer.Web.Pages.GRR.GrrImportStore>();
    // TASK-034 (ADR-002 §4.1–4.5): Identity cục bộ, cookie đăng nhập, mặc định từ chối; §4.7: giới hạn tần suất, số lượt đọc bỏ đồng thời.
    builder.Services.AddAnalyzerAuthentication(deployment, AuthenticationSettings.Read(builder.Configuration));
    builder.Services.AddAnalyzerRateLimiting(RateLimitSettings.Read(builder.Configuration));

    return (builder.Build(), deployment, fileLogging);
}

// TASK-039 mục 2 (R2-2): lệnh một lần tính lại trạng thái Study cũ; nhận TRƯỚC MigrateAsync và trước mọi ghi tệp (App_Data, dấu vết tiến trình),
// để chế độ xem trước thật sự không ghi gì. Chạy xong thì thoát, không mở cổng HTTP.
if (RecomputeStatusCommand.IsRequested(args))
    return await RecomputeStatusCommand.RunAsync(app.Services, app.Configuration.GetConnectionString("AnalyzerDatabase") ?? "", args,
        Console.In, Console.Out, Console.Error);

// ADR-004 §4.4, §4.5: thiếu cấu hình triển khai ở Production thì cảnh báo khi khởi động (không chặn khởi động).
if (app.Environment.IsProduction())
{
    var deploymentLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(DeploymentLogCategory);
    if (deployment.KeysPath is null)
        deploymentLogger.LogWarning("Chưa cấu hình {Key}: khóa Data Protection nằm trong hồ sơ người dùng; khởi động lại hoặc recycle " +
            "có thể làm form đang mở bị từ chối (400). Đặt biến môi trường DataProtection__KeysPath (ADR-004 §4.4).", DeploymentSettings.KeysPathKey);
    if (!fileLogging)
        deploymentLogger.LogWarning("Chưa cấu hình {Key}: nhật ký chỉ ghi ra console và Windows Event Log, không có tệp xoay vòng. " +
            "Đặt biến môi trường Logging__File__Path (ADR-004 §4.5).", DeploymentSettings.LogFilePathKey);
}

// DEV-FIX-057 (QS-10): create-admin lấy và kiểm mật khẩu theo chính sách Identity TRƯỚC khi tạo thư mục, tạo hay migrate tệp CSDL;
// không đạt → mã 2, không có tệp CSDL nào được tạo. Tên đăng nhập trùng vẫn chỉ kiểm được sau khi mở CSDL.
AdminCommand.Request? adminRequest = null;
if (AdminCommand.IsRequested(args))
{
    var (request, exitCode) = await AdminCommand.PrepareAsync(app.Services, args, Environment.GetEnvironmentVariable, Console.In,
        Console.IsInputRedirected, Console.Out, Console.Error, app.Configuration.GetConnectionString("AnalyzerDatabase") ?? "");
    if (request is null) return exitCode;
    adminRequest = request;
}

// DEV-FIX-067 (BUG-067, ADR-004 §4.1): chỉ tạo thư mục chứa tệp CSDL (App_Data khi CSDL mặc định/tương đối nằm trong đó), không tạo App_Data
// vô điều kiện — gói phát hành chỉ có quyền Read & Execute. Không tạo được → một dòng tiếng Việt (stderr và log Critical), mã 1.
if (AppPaths.EnsureDatabaseDirectory(app.Configuration.GetConnectionString("AnalyzerDatabase") ?? "") is { } directoryFailure)
{
    Console.Error.WriteLine(directoryFailure);
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(DeploymentLogCategory).LogCritical("{Message}", directoryFailure);
    await app.DisposeAsync(); // đẩy log tệp/Event Log trước khi thoát
    return 1;
}

// TASK-034 (ADR-002 §4.5): lệnh một lần tạo tài khoản Quản trị; chạy xong thì thoát, không mở cổng HTTP.
// DEV-FIX-076 (BUG-076, ADR-004 §4.7 mục 7): migrate/WAL của create-admin chạy trong AdminCommand.CompleteAsync — lỗi ở bước này là mã 1 một dòng
// tiếng Việt đã che (trước: ngoại lệ chưa bắt, stack trace, 0xE0434352). Dòng lệnh, biến môi trường và chuỗi kết nối để che đã nằm trong adminRequest.
if (adminRequest is not null)
    return await AdminCommand.CompleteAsync(app.Services, adminRequest, () => PrepareDatabaseAsync(app), Console.Out, Console.Error);

// Khởi động web: lỗi migrate/WAL vẫn dừng tiến trình như TASK-032 (ADR-004 §4.7 mục 13).
await PrepareDatabaseAsync(app);

static async Task PrepareDatabaseAsync(WebApplication app)
{
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var dbContext = scope.ServiceProvider.GetRequiredService<AnalyzerDbContext>();
        await dbContext.Database.MigrateAsync();
    }

    // DEV-FIX-067 (BUG-071, ADR-003): CSDL có sẵn ở chế độ journal khác WAL (bản sao VACUUM INTO, tệp cũ) → chuyển sang WAL; không đổi dữ liệu.
    SqliteJournalMode.EnsureWal(app.Configuration.GetConnectionString("AnalyzerDatabase") ?? "",
        app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(SqliteJournalMode.LoggerCategory));
}

LabelPrinting.WarnIfTextIsSmall(app.Services.GetRequiredService<MSA.Analyzer.Infrastructure.Qr.QrOptions>(),
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(LabelPrinting.LoggerCategory));

// DEV-FIX-031A (ADR-003 §4.5.7(2)): dấu vết tiến trình cạnh tệp CSDL; nhiều tiến trình cùng dùng CSDL thì log Warning (không chặn).
// TASK-040 (ADR-003 §4.5.10, IM-D1): luôn ghi, bất kể Database:WriteGate:Enabled — MSA.Backup restore dựa vào tệp này (BUG-039).
if (SqliteInstanceMarker.Start(app.Configuration.GetConnectionString("AnalyzerDatabase") ?? "",
        app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(SqliteWriteGateSetup.LoggerCategory)) is { } instanceMarker)
    app.Lifetime.ApplicationStopping.Register(instanceMarker.Dispose);

app.UseCorrelationLogScope();
app.UseSecurityHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

// Phản hồi lỗi không có nội dung (400, 404, 413…) hiển thị trang tiếng Việt thay cho trang trắng.
app.UseStatusCodePagesWithReExecute("/StatusCode/{0}");
// DEV-FIX-031A (ADR-003 §4.5.4): hết thời gian chờ cổng ghi mà trang chưa xử lý → 503 + Retry-After, không 500.
app.UseWriteGateBusyHandler();
app.UseHttpsRedirection();
app.UseRequestLocalization(options =>
{
    options.DefaultRequestCulture = new(vietnameseCulture);
    options.SupportedCultures = [vietnameseCulture];
    options.SupportedUICultures = [vietnameseCulture];
});
app.UseRouting();
// SP-11, BUG-037: 405 cho phương thức ngoài GET/HEAD/POST, header Allow theo endpoint đã khớp (cần sau UseRouting).
app.UseAllowedHttpMethods();
// TASK-034: xác thực trước giới hạn tần suất (phân vùng theo UserId); giới hạn trước ủy quyền (ẩn danh bị giới hạn theo IP).
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
// ADR-004 §4.6, ADR-002 §4.4 mục 1: /healthz và tệp tĩnh ẩn danh.
app.MapAnalyzerHealthChecks().AllowAnonymous();
// TASK-032: tệp tĩnh có trong manifest nhưng thiếu trong webroot → 404 (không 200 rỗng).
app.MapStaticAssets().RequirePhysicalFiles(app.Environment.WebRootFileProvider,
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(StaticAssetGuard).FullName!)).AllowAnonymous();
// TASK-045 (ADR-007 §30.2): stylesheet khổ giấy in của trang tem, sinh từ Qr:Label:*; cần đăng nhập (FallbackPolicy).
app.MapLabelStylesheet();
app.MapRazorPages().WithStaticAssets();

app.Run();
return 0;

public partial class Program
{
    /// <summary>Category log của cảnh báo cấu hình triển khai khi khởi động (TASK-032).</summary>
    public const string DeploymentLogCategory = "MSA.Analyzer.Web.Hosting.Deployment";
}
