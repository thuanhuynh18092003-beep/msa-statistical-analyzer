using System.Data.Common;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Tests.Task030;

/// <summary>Tiện ích test TASK-030: mô phỏng Study tạo trước SPEC-GRR-LIMITS và chụp toàn bộ CSDL để so trước/sau.</summary>
internal static class LegacyStudies
{
    /// <summary>
    /// Ghi thẳng cấu hình bằng SQL (không qua <see cref="StudyService"/>), như CSDL trước TASK-030. Không đổi
    /// <c>ConcurrencyToken</c>, <c>DatasetVersion</c>, trạng thái. Xóa bộ theo dõi để lần đọc sau thấy cấu hình mới.
    /// </summary>
    public static async Task SetConfigurationAsync(AnalyzerDbContext db, Guid id, int parts, int appraisers, int trials)
    {
        // DEV-FIX-031A: ghi thẳng vẫn phải nằm trong giao dịch ghi (qua cổng ghi, ADR-003 §4.5.8).
        var updated = await db.InWriteTransactionAsync(() => db.StudyConfigurations.Where(x => x.StudyId == id).ExecuteUpdateAsync(setters => setters
            .SetProperty(x => x.NumberOfParts, parts)
            .SetProperty(x => x.NumberOfAppraisers, appraisers)
            .SetProperty(x => x.NumberOfTrials, trials)));
        Assert.Equal(1, updated);
        db.ChangeTracker.Clear();
    }

    /// <summary>Tạo Study GR&amp;R hợp lệ 2×2×2 rồi đặt cấu hình cũ (có thể ngoài giới hạn); tùy chọn lưu 8 số đo trước đó.</summary>
    public static async Task<Guid> CreateAsync(AnalyzerDbContext db, int parts, int appraisers, int trials, bool withMeasurements = false, string code = "LEGACY")
    {
        var request = GrrRequest(code, 2, 2, 2);
        var id = await new StudyService(db).CreateAsync(request);
        if (withMeasurements)
        {
            var service = new GrrWorksheetService(db);
            var (study, rows) = await service.LoadAsync(id);
            decimal[] values = [6.25m, 8.25m, 7.75m, 9.75m, 9.75m, 11.75m, 12.25m, 14.25m];
            await service.SaveAsync(id, study.ConcurrencyToken, rows.Select((row, i) => row with { Measurement = values[i] }).ToList());
        }
        await SetConfigurationAsync(db, id, parts, appraisers, trials);
        return id;
    }

    public static StudySaveRequest GrrRequest(string code, int parts, int appraisers, int trials) => new()
    {
        Code = code, Name = code, ModelCode = "TASK-030", ProcessCode = $"G{parts}x{appraisers}x{trials}", ProcessName = "Giới hạn GR&R",
        Type = StudyType.Grr, NumberOfParts = parts, NumberOfAppraisers = appraisers, NumberOfTrials = trials, MeasurementUnit = "mm",
        AnalysisMethod = AnalysisMethodCatalog.BalancedCrossedAnova, LowerSpecificationLimit = 0, UpperSpecificationLimit = 16
    };

    public static StudySaveRequest ArrRequest(string code, int parts, int appraisers, int trials) => new()
    {
        Code = code, Name = code, ModelCode = "TASK-030", ProcessCode = $"A{parts}x{appraisers}x{trials}", ProcessName = "Giới hạn AR&R",
        Type = StudyType.Arr, NumberOfParts = parts, NumberOfAppraisers = appraisers, NumberOfTrials = trials, MeasurementUnit = null,
        AnalysisMethod = AnalysisMethodCatalog.AttributeAgreement
    };

    /// <summary>Nội dung logic toàn bộ CSDL (mọi bảng, mọi dòng, sắp xếp), để so "không ghi gì" (LIM-013, LIM-020).</summary>
    public static async Task<string> SnapshotAsync(AnalyzerDbContext db)
    {
        var connection = db.Database.GetDbConnection();
        var opened = connection.State != System.Data.ConnectionState.Open;
        if (opened) await connection.OpenAsync();
        try
        {
            var tables = new List<string>();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
            }
            var text = new StringBuilder();
            foreach (var table in tables)
            {
                text.Append('#').AppendLine(table);
                var lines = new List<string>();
                await using var command = connection.CreateCommand();
                command.CommandText = $"SELECT * FROM \"{table}\"";
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync()) lines.Add(Row(reader));
                lines.Sort(StringComparer.Ordinal);
                foreach (var line in lines) text.AppendLine(line);
            }
            return text.ToString();
        }
        finally
        {
            if (opened) await connection.CloseAsync();
        }
    }

    private static string Row(DbDataReader reader) => string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i =>
        reader.IsDBNull(i) ? "NULL" : reader.GetValue(i) switch
        {
            byte[] bytes => Convert.ToHexString(bytes),
            IFormattable value => value.ToString(null, CultureInfo.InvariantCulture),
            var value => value.ToString()
        }));
}
