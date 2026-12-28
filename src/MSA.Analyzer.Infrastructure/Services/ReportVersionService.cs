using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Infrastructure.Auditing;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;

namespace MSA.Analyzer.Infrastructure.Services;

/// <summary>Run nguồn của một báo cáo (GR&amp;R hoặc AR&amp;R), đã kiểm thuộc đúng Study và đúng loại.</summary>
public sealed record ReportSource(string RunKind, Guid StudyId, Guid RunId, int DatasetVersion, string AlgorithmVersion,
    bool IsHistorical, GrrAnalysisView? Grr, ArrAnalysisView? Arr);

/// <summary>Định danh phát hành in vào tệp: mã báo cáo, phiên bản, thời điểm xuất (UTC).</summary>
public sealed record ReportStamp(string ReportCode, int ReportVersion, DateTime GeneratedAtUtc);

/// <summary>Dựng tệp báo cáo (PDF/XLSX). Cài đặt ở tầng Web (Reporting); Infrastructure không phụ thuộc Web.</summary>
public interface IReportDocumentRenderer
{
    /// <summary>Phiên bản bố cục báo cáo, ví dụ <c>REPORT-1.1</c>; tăng khi đổi bố cục.</summary>
    string LayoutVersion { get; }
    byte[] Render(ReportSource source, ReportStamp stamp, string format);
}

public sealed record IssuedReport(Guid Id, string ReportCode, int ReportVersion, string FileName, string ContentType,
    byte[] Content, string Sha256);

public sealed record StoredReportFile(Guid Id, string FileName, string ContentType, byte[] Content)
{
    /// <summary>TASK-035: dùng cho sự kiện kiểm toán Report.Download.</summary>
    public Guid StudyId { get; init; }
    public Guid? RunId { get; init; }
    public string? ReportCode { get; init; }
    public int AnalysisResultVersion { get; init; }
}

public sealed record ReportVersionRow(Guid Id, Guid StudyId, string StudyCode, string StudyName, bool StudyArchived,
    StudyType StudyType, int ReportVersion, string? ReportCode, string? RunKind, Guid? RunId, bool? RunWasHistorical,
    int AnalysisResultVersion, DateTime GeneratedAtUtc, string? GeneratedByUserId, string? Format, long? SizeBytes,
    string? Sha256, bool HasContent)
{
    /// <summary>TASK-035: tên đăng nhập / tên hiển thị hiện tại của người phát hành (null: không xác định).</summary>
    public string? GeneratedByUserName { get; init; }
    public string? GeneratedByDisplayName { get; init; }

    /// <summary>Dòng ghi trước TASK-026 (không có mã báo cáo, không có tệp).</summary>
    public bool IsLegacy => ReportCode is null;
}

/// <summary>Bộ lọc trang Lịch sử báo cáo. Ngày lọc theo UTC (cùng quy ước hiển thị thời điểm BUG-012).</summary>
public sealed record ReportVersionQuery(string? Search = null, StudyType? Type = null, string? Format = null,
    DateOnly? FromDate = null, DateOnly? ToDate = null, Guid? StudyId = null, Guid? RunId = null, int Page = 1);

public enum ReportIssueFailure
{
    /// <summary>Tệp vượt <c>Reports:MaxStoredFileBytes</c>.</summary>
    TooLarge,
    /// <summary>Đụng số phiên bản quá số lần thử hoặc CSDL bận quá thời gian chờ.</summary>
    Busy,
    /// <summary>Mã báo cáo đã được một Study khác dùng (Mã Study được dùng lại sau khi đổi).</summary>
    CodeConflict
}

public sealed class ReportIssueException(ReportIssueFailure failure, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public ReportIssueFailure Failure { get; } = failure;
}

/// <summary>Byte tệp đã lưu không khớp SHA-256 đã ghi lúc phát hành.</summary>
public sealed class ReportIntegrityException(Guid id) : Exception($"Tệp báo cáo {id} không khớp mã kiểm tra SHA-256.")
{
    public Guid ReportId { get; } = id;
}

/// <summary>Cấu hình lưu tệp báo cáo (<c>Reports:MaxStoredFileBytes</c>, mặc định 10 MB).</summary>
public sealed record ReportStorageOptions(long MaxStoredFileBytes = ReportStorageOptions.DefaultMaxStoredFileBytes)
{
    public const long DefaultMaxStoredFileBytes = 10L * 1024 * 1024;
}

/// <summary>
/// TASK-026: phát hành phiên bản báo cáo (xuất PDF/Excel), liệt kê và tải lại đúng tệp đã phát hành.
/// <list type="number">
/// <item>Đọc run (kiểm Study, loại, run thuộc Study).</item>
/// <item>Tính số phiên bản dự kiến <c>MAX(ReportVersion)+1</c> của Study và mã báo cáo.</item>
/// <item>Dựng tệp <b>ngoài giao dịch</b> (ADR-003: giao dịch ghi ngắn).</item>
/// <item>Giao dịch ngắn: kiểm lại số, mã Study, trạng thái hiện hành/lịch sử của run; INSERT bản ghi + nội dung; commit.
/// Lệch hoặc đụng chỉ mục duy nhất thì quay lại bước 2, tối đa <see cref="MaxAttempts"/> lần, quá thì báo bận (503).</item>
/// </list>
/// Không đổi <c>ConcurrencyToken</c>, <c>DatasetVersion</c>, <c>UpdatedAtUtc</c> của Study, không động vào bảng run.
/// R5: lần xuất đầu từ run hiện hành (Study chưa lưu trữ) đặt Study sang <see cref="StudyStatus.Reported"/>.
/// </summary>
public sealed partial class ReportVersionService(AnalyzerDbContext db, GrrWorksheetService grr, ArrAnalysisService arr,
    IReportDocumentRenderer renderer, ReportStorageOptions options, TimeProvider clock, ILogger<ReportVersionService> logger,
    AuditTrail? audit = null)
{
    public const int MaxAttempts = 3;
    private readonly AuditTrail audit = audit ?? AuditTrail.Unattended;
    public const int PageSize = 20;
    public const string PdfContentType = "application/pdf";
    public const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    public const string BusyMessage = "Hệ thống đang bận, vui lòng thử lại.";

    // Tuần tự hóa việc phát hành theo Study trong một tiến trình: các yêu cầu đồng thời nhận số liên tiếp mà không phải
    // dựng lại tệp nhiều lần (AC-08). Khóa không phải khóa CSDL: dựng tệp trong lúc giữ khóa không chặn ghi khác.
    // Giữa nhiều tiến trình, chỉ mục duy nhất (StudyId, ReportVersion) và vòng thử lại vẫn bảo đảm không trùng số.
    private static readonly SemaphoreSlim[] StudyLocks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public static bool IsSupportedFormat(string? format) => format is "pdf" or "xlsx";

    public static string ContentTypeOf(string format) => format == "pdf" ? PdfContentType : XlsxContentType;

    public static string BuildReportCode(string studyCode, int version) => $"{studyCode}-BC{version:000}";

    /// <summary>Tên tệp = mã báo cáo, ký tự ngoài <c>A–Z a–z 0–9 - _</c> đổi thành <c>_</c>.</summary>
    public static string BuildFileName(string reportCode, string format) => UnsafeFileNameChars().Replace(reportCode, "_") + "." + format;

    public static string Sha256Hex(byte[] content) => Convert.ToHexString(SHA256.HashData(content));

    /// <summary>Run của Study theo loại route (<c>grr</c>/<c>arr</c>); null nếu Study/run không tồn tại, sai loại hoặc không thuộc Study.</summary>
    /// <exception cref="RunPayloadException">DEV-FIX-085: payload đã lưu của run không đọc được.</exception>
    public async Task<ReportSource?> GetSourceAsync(string kind, Guid studyId, Guid runId, CancellationToken ct)
    {
        switch (kind)
        {
            case "grr" when await grr.GetAnalysisAsync(studyId, runId, ct) is { } view:
                return new("GRR", studyId, view.Id, view.DatasetVersion, view.AlgorithmVersion, view.IsHistorical, view, null);
            case "arr" when await arr.GetAsync(studyId, runId, ct) is { } view:
                return new("ARR", studyId, view.Run.Id, view.Run.DatasetVersion, view.Run.AlgorithmVersion, view.IsHistorical, null, view);
            default:
                return null;
        }
    }

    /// <summary>Phát hành một phiên bản. Trả null khi Study/run không tồn tại hoặc không khớp (không ghi gì).</summary>
    public async Task<IssuedReport?> IssueAsync(string kind, Guid studyId, Guid runId, string format, CancellationToken ct)
    {
        if (!IsSupportedFormat(format)) throw new ArgumentOutOfRangeException(nameof(format), format, "Định dạng phải là pdf hoặc xlsx.");
        var gate = StudyLocks[(studyId.GetHashCode() & int.MaxValue) % StudyLocks.Length];
        await gate.WaitAsync(ct);
        try
        {
            for (var attempt = 1; attempt <= MaxAttempts; attempt++)
            {
                // Bước 1: đọc run mỗi lượt để trạng thái hiện hành/lịch sử in trong tệp đúng tại lúc phát hành.
                var source = await GetSourceAsync(kind, studyId, runId, ct);
                if (source is null) return null;
                // Bước 2: số dự kiến và mã Study hiện tại.
                var plan = await PlanAsync(studyId, ct);
                var stamp = new ReportStamp(BuildReportCode(plan.Code, plan.Version), plan.Version, clock.GetUtcNow().UtcDateTime);
                // Kiểm trước (ngoài giao dịch) đúng các điều kiện sẽ kiểm lại trong giao dịch: mã báo cáo trùng thì báo ngay,
                // không phải dựng tệp; đồng thời các truy vấn này đã được EF biên dịch trước khi giữ khóa ghi (giao dịch ngắn).
                await CheckAsync(source, stamp.ReportCode, ct);
                db.ChangeTracker.Clear();
                // Bước 3: dựng tệp ngoài giao dịch.
                var content = renderer.Render(source, stamp, format);
                if (content.LongLength > options.MaxStoredFileBytes)
                {
                    logger.LogWarning("Không phát hành báo cáo {ReportCode} ({Format}) của Study {StudyId}, run {RunId}: tệp {SizeBytes} byte vượt giới hạn {MaxBytes} byte.",
                        stamp.ReportCode, format, studyId, runId, content.LongLength, options.MaxStoredFileBytes);
                    throw new ReportIssueException(ReportIssueFailure.TooLarge,
                        $"Tệp báo cáo ({content.LongLength / 1024d / 1024d:N1} MB) vượt giới hạn lưu trữ {options.MaxStoredFileBytes / 1024d / 1024d:N1} MB nên chưa được phát hành. Liên hệ quản trị.");
                }
                // Bước 4: giao dịch ngắn.
                var issued = await TryCommitAsync(source, stamp, plan, format, content, ct);
                if (issued is not null) return issued;
                logger.LogInformation("Phát hành báo cáo Study {StudyId}: số {ReportVersion} đã thay đổi, thử lại (lần {Attempt}/{MaxAttempts}).",
                    studyId, plan.Version, attempt, MaxAttempts);
            }
        }
        finally
        {
            gate.Release();
        }
        logger.LogWarning("Không phát hành được báo cáo của Study {StudyId}, run {RunId} sau {MaxAttempts} lần thử: đụng số phiên bản.",
            studyId, runId, MaxAttempts);
        throw new ReportIssueException(ReportIssueFailure.Busy, BusyMessage);
    }

    private sealed record Plan(int Version, string Code);

    private async Task<Plan> PlanAsync(Guid studyId, CancellationToken ct)
    {
        var code = await db.AnalysisStudies.AsNoTracking().Where(x => x.Id == studyId).Select(x => x.Code).SingleAsync(ct);
        var max = await db.ReportRecords.AsNoTracking().Where(x => x.StudyId == studyId).MaxAsync(x => (int?)x.ReportVersion, ct) ?? 0;
        return new(max + 1, code);
    }

    /// <summary>
    /// Study (được theo dõi, để R5 đổi Status) và run hiện tại có còn là lịch sử không; mã báo cáo đã có thì ném
    /// <see cref="ReportIssueFailure.CodeConflict"/>. Gọi trước khi dựng tệp và gọi lại trong giao dịch.
    /// </summary>
    private async Task<(AnalysisStudy Study, bool Historical)> CheckAsync(ReportSource source, string reportCode, CancellationToken ct)
    {
        var study = await db.AnalysisStudies.AsTracking().SingleAsync(x => x.Id == source.StudyId, ct);
        var snapshotToken = source.RunKind == "GRR"
            ? await db.GrrAnalysisRuns.AsNoTracking().Where(x => x.Id == source.RunId).Select(x => x.SnapshotToken).SingleAsync(ct)
            : await db.ArrAnalysisRuns.AsNoTracking().Where(x => x.Id == source.RunId).Select(x => x.SnapshotToken).SingleAsync(ct);
        if (await db.ReportRecords.AsNoTracking().AnyAsync(x => x.ReportCode == reportCode, ct))
        {
            logger.LogWarning("Không phát hành báo cáo {ReportCode}: mã đã được dùng cho Study khác.", reportCode);
            throw new ReportIssueException(ReportIssueFailure.CodeConflict,
                $"Mã báo cáo {reportCode} đã được dùng cho một nghiên cứu khác (Mã nghiên cứu từng được đổi). Liên hệ quản trị.");
        }
        // TASK-039: cùng hàm với trang Kết quả/Lịch sử (token phân tích hiệu lực).
        return (study, StudyTokens.IsHistorical(snapshotToken, StudyTokens.Effective(study)));
    }

    private async Task<IssuedReport?> TryCommitAsync(ReportSource source, ReportStamp stamp, Plan plan, string format,
        byte[] content, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var sha = Sha256Hex(content);
        var fileName = BuildFileName(stamp.ReportCode, format);
        db.ChangeTracker.Clear();
        try
        {
            // SQLite: giao dịch không hoãn giữ khóa ghi ngay từ đầu, nên các lần đọc kiểm tra bên dưới không bị chen ngang.
            await using var transaction = await db.BeginWriteTransactionAsync(ct);
            // DEV-FIX-031A (ADR-003 §9.8): thời gian giữ cổng ghi của giao dịch báo cáo (từ lúc có cổng tới commit).
            var held = Stopwatch.StartNew();
            if (await PlanAsync(source.StudyId, ct) != plan) return null;
            var (study, historical) = await CheckAsync(source, stamp.ReportCode, ct);
            // Dữ liệu đổi giữa lúc dựng tệp và lúc ghi: tệp in sai nhãn hiện hành/lịch sử, dựng lại.
            if (historical != source.IsHistorical) return null;

            var record = new ReportRecord
            {
                Id = Guid.NewGuid(), StudyId = source.StudyId, AnalysisResultVersion = source.DatasetVersion,
                ReportVersion = stamp.ReportVersion, GeneratedAtUtc = stamp.GeneratedAtUtc, ReportCode = stamp.ReportCode,
                RunKind = source.RunKind, RunId = source.RunId, RunAlgorithmVersion = source.AlgorithmVersion,
                RunWasHistorical = source.IsHistorical, Format = format, FileName = fileName, SizeBytes = content.LongLength,
                Sha256 = sha, LayoutVersion = renderer.LayoutVersion, GeneratedByUserId = audit.UserId
            };
            db.ReportRecords.Add(record);
            db.ReportRecordContents.Add(new ReportRecordContent { ReportRecordId = record.Id, Content = content });
            // TASK-035 (ADR-002 §4.6): sự kiện Report.Export trong cùng giao dịch với bản ghi phiên bản.
            audit.Add(db, AuditActions.ReportExport, source.StudyId, source.RunId, source.DatasetVersion, new
            {
                reportId = record.Id, reportCode = stamp.ReportCode, reportVersion = stamp.ReportVersion, format, runKind = source.RunKind,
                runWasHistorical = source.IsHistorical, sizeBytes = content.LongLength, sha256 = sha
            });
            // R5: chỉ đổi Status; ConcurrencyToken/DatasetVersion/UpdatedAtUtc giữ nguyên nên run vẫn là hiện hành.
            if (!historical && !study.IsArchived && study.Status != StudyStatus.Reported) study.Status = StudyStatus.Reported;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            watch.Stop();
            logger.LogInformation("Đã phát hành báo cáo {ReportCode} ({Format}, {SizeBytes} byte, SHA-256 {Sha256}) cho Study {StudyId}, run {RunKind} {RunId}; giao dịch ghi {ElapsedMs} ms, giữ cổng ghi {GateHoldMs} ms.",
                stamp.ReportCode, format, content.LongLength, sha, source.StudyId, source.RunKind, source.RunId, watch.ElapsedMilliseconds, held.ElapsedMilliseconds);
            return new(record.Id, stamp.ReportCode, stamp.ReportVersion, fileName, ContentTypeOf(format), content, sha);
        }
        catch (DbUpdateException e) when (e.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            // Đụng chỉ mục duy nhất (StudyId, ReportVersion) hoặc ReportCode do tiến trình khác ghi trước: thử lại.
            return null;
        }
        catch (Exception e) when (IsBusy(e) || e is Data.WriteGate.WriteGateTimeoutException)
        {
            // DEV-FIX-031A (ADR-003 §4.5.4): hết thời gian chờ cổng ghi cũng là "CSDL bận" → 503 với thông điệp TASK-026.
            logger.LogWarning(e, "CSDL bận khi phát hành báo cáo {ReportCode}.", stamp.ReportCode);
            throw new ReportIssueException(ReportIssueFailure.Busy, BusyMessage, e);
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    private static bool IsBusy(Exception e) =>
        (e as SqliteException ?? e.InnerException as SqliteException) is { SqliteErrorCode: 5 or 6 };

    /// <summary>Danh sách phiên bản (mới nhất trước), 20 dòng/trang, trang ngoài khoảng được kẹp. Không đọc cột <c>Content</c>.</summary>
    public async Task<PagedResult<ReportVersionRow>> SearchAsync(ReportVersionQuery query, CancellationToken ct)
    {
        var rows = Filter(query);
        var total = await rows.CountAsync(ct);
        var pages = total == 0 ? 1 : (total + PageSize - 1) / PageSize;
        var page = Math.Clamp(query.Page, 1, pages);
        var items = await Project(rows.OrderByDescending(x => x.GeneratedAtUtc).ThenByDescending(x => x.ReportVersion).ThenBy(x => x.Id)
            .Skip((page - 1) * PageSize).Take(PageSize)).ToListAsync(ct);
        return new(items, total, page, PageSize);
    }

    /// <summary>Các bản mới nhất của Study (hoặc của một run), dùng cho khối "Báo cáo đã phát hành".</summary>
    public async Task<IReadOnlyList<ReportVersionRow>> RecentAsync(Guid studyId, Guid? runId, int take, CancellationToken ct) =>
        await Project(Filter(new(StudyId: studyId, RunId: runId))
            .OrderByDescending(x => x.GeneratedAtUtc).ThenByDescending(x => x.ReportVersion).Take(take)).ToListAsync(ct);

    /// <summary>Lọc trên <c>ReportRecords</c> (không join nội dung). Ngày theo UTC, <c>ToDate</c> tính cả ngày.</summary>
    public IQueryable<ReportRecord> Filter(ReportVersionQuery query)
    {
        var rows = db.ReportRecords.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            rows = rows.Where(x => x.Study.Code.Contains(term) || x.Study.Name.Contains(term));
        }
        if (query.Type is StudyType type) rows = rows.Where(x => x.Study.Type == type);
        if (IsSupportedFormat(query.Format)) rows = rows.Where(x => x.Format == query.Format);
        if (query.FromDate is DateOnly from)
        {
            var start = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            rows = rows.Where(x => x.GeneratedAtUtc >= start);
        }
        if (query.ToDate is DateOnly to && to < DateOnly.MaxValue)
        {
            var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            rows = rows.Where(x => x.GeneratedAtUtc < end);
        }
        if (query.StudyId is Guid studyId) rows = rows.Where(x => x.StudyId == studyId);
        if (query.RunId is Guid runId) rows = rows.Where(x => x.RunId == runId);
        return rows;
    }

    private IQueryable<ReportVersionRow> Project(IQueryable<ReportRecord> rows) => rows.Select(x => new ReportVersionRow(
        x.Id, x.StudyId, x.Study.Code, x.Study.Name, x.Study.IsArchived, x.Study.Type, x.ReportVersion, x.ReportCode, x.RunKind,
        x.RunId, x.RunWasHistorical, x.AnalysisResultVersion, x.GeneratedAtUtc, x.GeneratedByUserId, x.Format, x.SizeBytes,
        x.Sha256, db.ReportRecordContents.Any(c => c.ReportRecordId == x.Id))
    {
        GeneratedByUserName = db.Users.Where(u => u.Id == x.GeneratedByUserId).Select(u => u.UserName).FirstOrDefault(),
        GeneratedByDisplayName = db.Users.Where(u => u.Id == x.GeneratedByUserId).Select(u => u.DisplayName).FirstOrDefault()
    });

    /// <summary>
    /// Tệp đã phát hành, đúng byte đã lưu. Null khi Id không tồn tại hoặc dòng cũ không có tệp.
    /// Byte không khớp SHA-256 đã lưu: ghi log Error và ném <see cref="ReportIntegrityException"/> (không gửi tệp).
    /// </summary>
    public async Task<StoredReportFile?> GetFileAsync(Guid id, CancellationToken ct)
    {
        var record = await db.ReportRecords.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new { x.FileName, x.Format, x.Sha256, x.ReportCode, x.StudyId, x.RunId, x.AnalysisResultVersion }).SingleOrDefaultAsync(ct);
        if (record?.Sha256 is null || record.FileName is null || !IsSupportedFormat(record.Format)) return null;
        var content = await db.ReportRecordContents.AsNoTracking().Where(x => x.ReportRecordId == id)
            .Select(x => x.Content).SingleOrDefaultAsync(ct);
        if (content is null) return null;
        var actual = Sha256Hex(content);
        if (!string.Equals(actual, record.Sha256, StringComparison.Ordinal))
        {
            logger.LogError("Tệp báo cáo {ReportCode} ({ReportId}) không khớp mã kiểm tra: SHA-256 đã lưu {Expected}, tính lại {Actual}. Không gửi tệp.",
                record.ReportCode, id, record.Sha256, actual);
            throw new ReportIntegrityException(id);
        }
        return new(id, record.FileName, ContentTypeOf(record.Format!), content)
        {
            StudyId = record.StudyId, RunId = record.RunId, ReportCode = record.ReportCode, AnalysisResultVersion = record.AnalysisResultVersion
        };
    }

    [GeneratedRegex("[^A-Za-z0-9_-]")]
    private static partial Regex UnsafeFileNameChars();
}
