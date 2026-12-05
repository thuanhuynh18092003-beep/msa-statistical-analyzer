using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Infrastructure.DependencyInjection;
using MSA.Analyzer.Infrastructure.Data;
using System.Globalization;

var vietnameseCulture = CultureInfo.GetCultureInfo("vi-VN");
CultureInfo.DefaultThreadCurrentCulture = vietnameseCulture;
CultureInfo.DefaultThreadCurrentUICulture = vietnameseCulture;

var builder = WebApplication.CreateBuilder(args);
var reportFont = MSA.Analyzer.Web.Reporting.ReportFontResolver.FindFont(builder.Configuration["Reports:FontPath"]);
if (reportFont is not null)
{
    PdfSharp.Fonts.GlobalFontSettings.FontResolver = new MSA.Analyzer.Web.Reporting.ReportFontResolver(reportFont);
    MigraDoc.PredefinedFontsAndChars.ErrorFontName = "MSA Report";
}

builder.Services.AddRazorPages().AddMvcOptions(options =>
{
    options.ModelBinderProviders.Insert(0, new MSA.Analyzer.Web.SpecificationLimitBinder());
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
builder.Services.AddAnalyzerInfrastructure(builder.Configuration);
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<MSA.Analyzer.Web.Pages.ARR.ArrImportStore>();

var app = builder.Build();

Directory.CreateDirectory(Path.Combine(app.Environment.ContentRootPath, "App_Data"));

await using (var scope = app.Services.CreateAsyncScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<AnalyzerDbContext>();
    await dbContext.Database.MigrateAsync();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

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
