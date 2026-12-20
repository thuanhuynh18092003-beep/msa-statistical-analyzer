using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Infrastructure.DependencyInjection;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Web.Hosting;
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

// SP-07: content root theo vị trí ứng dụng, không theo thư mục làm việc (trừ khi được chỉ định rõ).
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppPaths.ResolveContentRoot(args, AppContext.BaseDirectory, Environment.GetEnvironmentVariable)
});
// SP-03/SP-10: không phát header "Server: Kestrel".
builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

// SP-07: Data Source tương đối được giải theo content root.
var configuredDatabase = builder.Configuration.GetConnectionString("AnalyzerDatabase");
if (!string.IsNullOrWhiteSpace(configuredDatabase))
    builder.Configuration["ConnectionStrings:AnalyzerDatabase"] =
        AppPaths.ResolveSqliteConnectionString(configuredDatabase, builder.Environment.ContentRootPath);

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
// TASK-026: dựng tệp báo cáo cho việc phát hành phiên bản (Infrastructure không phụ thuộc tầng Web).
builder.Services.AddSingleton<MSA.Analyzer.Infrastructure.Services.IReportDocumentRenderer, MSA.Analyzer.Web.Reporting.ReportDocumentRenderer>();
builder.Services.AddSingleton(TimeProvider.System);
// BUG-014: log cảnh báo (có giới hạn tần suất) khi từ chối yêu cầu vượt giới hạn số trường/dung lượng.
builder.Services.AddSingleton<RequestLimitLogger>();
builder.Services.AddSingleton<MSA.Analyzer.Web.Pages.ARR.ArrImportStore>();
// SP-12: bộ đệm xem trước GR&R có giới hạn dung lượng/số mục/thời hạn.
builder.Services.AddSingleton<MSA.Analyzer.Web.Pages.GRR.GrrImportStore>();

var app = builder.Build();

Directory.CreateDirectory(Path.Combine(app.Environment.ContentRootPath, "App_Data"));
if (AppPaths.DatabaseDirectory(app.Configuration.GetConnectionString("AnalyzerDatabase") ?? "") is string databaseDirectory)
    Directory.CreateDirectory(databaseDirectory);

await using (var scope = app.Services.CreateAsyncScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<AnalyzerDbContext>();
    await dbContext.Database.MigrateAsync();
}

// DEV-FIX-031A (ADR-003 §4.5.7(2)): dấu vết tiến trình cạnh tệp CSDL; nhiều tiến trình cùng dùng CSDL thì log Warning (không chặn).
if (app.Services.GetRequiredService<SqliteWriteGateOptions>().Enabled &&
    SqliteInstanceMarker.Start(app.Configuration.GetConnectionString("AnalyzerDatabase") ?? "",
        app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(SqliteWriteGateSetup.LoggerCategory)) is { } instanceMarker)
    app.Lifetime.ApplicationStopping.Register(instanceMarker.Dispose);

app.UseSecurityHeaders();
app.UseAllowedHttpMethods();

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
app.UseAuthorization();
app.MapStaticAssets();
app.MapRazorPages().WithStaticAssets();

app.Run();
