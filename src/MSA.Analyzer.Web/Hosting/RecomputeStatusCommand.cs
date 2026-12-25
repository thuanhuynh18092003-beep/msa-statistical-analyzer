using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Infrastructure.Auditing;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Web.ViewModels;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// TASK-039 mục 2 (R2-1..R2-10, <c>TASK-039-quan-sat-con-mo.md</c> §2.3): lệnh một lần tính lại trạng thái Study cũ có
/// <c>AnalysisOutdated = 1</c> mà chưa có run cùng loại. Mặc định là <b>xem trước</b> (mở CSDL chỉ đọc, không ghi gì);
/// <c>--apply</c> ghi trong một giao dịch qua cổng ghi, chỉ khi ứng dụng đã dừng; không có <c>--yes</c> thì hỏi xác nhận.
/// <code>dotnet MSA.Analyzer.Web.dll recompute-study-status [--apply] [--yes] [--ConnectionStrings:AnalyzerDatabase "…"] [--environment Production]</code>
/// Được nhận <b>trước</b> <c>MigrateAsync</c> (Program.cs): CSDL còn migration chưa áp thì từ chối. Không tự chạy khi khởi động.
/// Mã thoát: 0 thành công (kể cả không có gì để đổi); 2 tham số sai hoặc bị từ chối; 1 lỗi khác.
/// </summary>
public static class RecomputeStatusCommand
{
    public const string Name = StudyStatusRecomputeService.ToolName;
    public const string Confirmation = "CO";
    public const string Syntax = Name + " [--apply] [--yes]";
    public const string PendingMigrationsMessage =
        "CSDL chưa được nâng cấp lên phiên bản này. Khởi động ứng dụng một lần (hoặc chạy create-admin) rồi chạy lại.";

    public static bool IsRequested(string[] args) => args.Length > 0 && string.Equals(args[0], Name, StringComparison.OrdinalIgnoreCase);

    /// <param name="runningInstance">Kiểm ứng dụng còn chạy (R2-8); mặc định <see cref="SqliteInstanceMarker.RunningInstance(string, TimeProvider?)"/>.</param>
    public static async Task<int> RunAsync(IServiceProvider services, string connectionString, string[] args, TextReader input,
        TextWriter output, TextWriter error, Func<string, string?>? runningInstance = null)
    {
        bool apply = false, yes = false;
        for (var i = 1; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--apply": apply = true; break;
                case "--yes": yes = true; break;
                case var host when AdminCommand.IsHostSetting(host):
                    // Tham số cấu hình host (--ConnectionStrings:AnalyzerDatabase "…", --environment Production) đã được WebApplication đọc.
                    if (!host.Contains('=', StringComparison.Ordinal)) i++;
                    break;
                default:
                    error.WriteLine($"Tham số không hợp lệ: {args[i]}. Cú pháp: {Syntax}");
                    return 2;
            }
        }

        try
        {
            var builder = new SqliteConnectionStringBuilder(connectionString);
            var file = builder.DataSource;
            if (builder.Mode == SqliteOpenMode.Memory || string.IsNullOrEmpty(file) || file == ":memory:" || !File.Exists(file))
            {
                error.WriteLine($"Không tìm thấy tệp CSDL '{file}'. Kiểm khóa ConnectionStrings:AnalyzerDatabase rồi chạy lại.");
                return 2;
            }

            // R2-2: xem trước mở CSDL chỉ đọc, nên kiểm migration và đọc danh sách không ghi gì vào CSDL.
            builder.Mode = SqliteOpenMode.ReadOnly;
            builder.Pooling = false;
            StudyStatusRecomputeResult preview;
            await using (var readOnly = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>()
                             .UseSqlite(builder.ToString()).Options))
            {
                if ((await readOnly.Database.GetPendingMigrationsAsync()).Any())
                {
                    error.WriteLine(PendingMigrationsMessage);
                    return 2;
                }
                preview = await new StudyStatusRecomputeService(readOnly).PreviewAsync();
            }

            if (!apply)
            {
                output.WriteLine("Chế độ xem trước: chưa ghi gì vào CSDL.");
                Print(output, preview, "sẽ đổi");
                if (preview.Changed > 0)
                    output.WriteLine($"Để ghi: sao lưu trước, dừng ứng dụng rồi chạy lại với --apply (xem docs/operations/deployment.md).");
                return 0;
            }

            // R2-8: không ghi khi ứng dụng còn chạy trên CSDL này (quy tắc MSA.Backup restore, ADR-003 §4.5.10).
            if ((runningInstance ?? (cs => SqliteInstanceMarker.RunningInstance(cs)))(connectionString) is string running)
            {
                error.WriteLine("Từ chối --apply: " + running);
                return 2;
            }
            if (preview.Changed == 0)
            {
                Print(output, preview, "sẽ đổi");
                output.WriteLine("Không có Study nào cần tính lại. Không ghi gì.");
                return 0;
            }
            if (!yes)
            {
                Print(output, preview, "sẽ đổi");
                output.Write($"Sẽ tính lại trạng thái {preview.Changed} Study. Gõ {Confirmation} để tiếp tục: ");
                var answer = input.ReadLine();
                output.WriteLine();
                if (!string.Equals(answer?.Trim(), Confirmation, StringComparison.OrdinalIgnoreCase))
                {
                    error.WriteLine("Đã hủy vì không xác nhận. Không ghi gì.");
                    return 2;
                }
            }

            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AnalyzerDbContext>();
            var result = await new StudyStatusRecomputeService(db, AuditTrail.Unattended).ApplyAsync();
            output.WriteLine("Đã ghi (một giao dịch, mỗi Study đổi có một sự kiện Study.StatusRecompute trong nhật ký kiểm toán).");
            Print(output, result, "đã đổi");
            return 0;
        }
        catch (Exception e)
        {
            // ADR-004 §4.7: câu chính tiếng Việt, chi tiết .NET trong ngoặc, một dòng.
            error.WriteLine($"Không tính lại được trạng thái Study ({LogText.Escape(e.Message)}).");
            return 1;
        }
    }

    /// <summary>R2-9: một dòng mỗi Study (mã, loại, trạng thái cũ → mới, cờ cũ → mới) và dòng tổng kết.</summary>
    private static void Print(TextWriter output, StudyStatusRecomputeResult result, string verb)
    {
        foreach (var item in result.Items)
        {
            var type = UiText.TypeLabel(item.Type);
            var line = item.Kind switch
            {
                StudyStatusRecomputeKind.SkippedArchived => $"{item.Code} | {type} | {UiText.StatusLabel(item.OldStatus)} | bỏ qua (đã lưu trữ)",
                StudyStatusRecomputeKind.Anomaly =>
                    $"{item.Code} | {type} | {UiText.StatusLabel(item.OldStatus)} | bất thường, cần kiểm tra tay (trạng thái đã phân tích nhưng không có run cùng loại)",
                _ => $"{item.Code} | {type} | {verb}: trạng thái {UiText.StatusLabel(item.OldStatus)} → {UiText.StatusLabel(item.NewStatus)}; " +
                     $"cờ lỗi thời {Flag(item.OldOutdated)} → {Flag(item.NewOutdated)}"
            };
            output.WriteLine(line);
        }
        output.WriteLine($"Tổng kết: {verb} {result.Changed} Study; bỏ qua (đã lưu trữ) {result.SkippedArchived}; bất thường {result.Anomalies}.");
    }

    private static string Flag(bool value) => value ? "có" : "không";
}
