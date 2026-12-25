using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Auditing;
using MSA.Analyzer.Infrastructure.Data;

namespace MSA.Analyzer.Infrastructure.Services;

/// <summary>
/// ADR-003 §4.1/§4.4 (TASK-031): phần phụ thuộc SQLite của luồng phân tích ba pha, gom vào một chỗ.
/// </summary>
internal static class AnalysisTransactions
{
    /// <summary>
    /// Pha 1: chạy <paramref name="read"/> trong một giao dịch <b>trì hoãn</b> (snapshot đọc của WAL, không giữ khóa ghi),
    /// nên mọi lệnh đọc bên trong thấy cùng một thời điểm dữ liệu. Giao dịch luôn được đóng (rollback, vì chỉ đọc) trước khi trả về.
    /// Bộ theo dõi thay đổi được xóa sau pha đọc để pha ghi đọc lại giá trị mới từ CSDL.
    /// </summary>
    public static async Task<T> ReadSnapshotAsync<T>(AnalyzerDbContext db, Func<Task<T>> read, CancellationToken ct)
    {
        var connection = (SqliteConnection)db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var transaction = connection.BeginTransaction(deferred: true);
            // Giải phóng wrapper của EF (không sở hữu giao dịch) trả lại lượt mở kết nối mà UseTransaction đã lấy;
            // sau đó SqliteTransaction bị giải phóng mà không commit (chỉ đọc, rollback).
            await using (await db.Database.UseTransactionAsync(transaction, ct))
                return await read();
        }
        finally
        {
            db.ChangeTracker.Clear();
            await db.Database.CloseConnectionAsync();
        }
    }

    /// <summary>Vi phạm ràng buộc (chỉ mục duy nhất của run) do một yêu cầu khác ghi cùng snapshot trước.</summary>
    public static bool IsConstraintViolation(DbUpdateException e) =>
        e.InnerException is SqliteException { SqliteErrorCode: 19 };

    public const string ChangedMessage = "Dữ liệu hoặc cấu hình đã thay đổi. Hãy tải lại bảng.";

    /// <summary>
    /// Pha 3: giao dịch ghi ngắn (<c>BEGIN IMMEDIATE</c>). Đọc lại <c>ConcurrencyToken</c>, <c>DatasetVersion</c>, <c>IsArchived</c>;
    /// khác giá trị của pha đọc thì bỏ kết quả. Đã có run cùng <c>(StudyId, SnapshotToken, AlgorithmVersion)</c> thì trả run đó.
    /// Ngược lại thêm run (<paramref name="addRun"/>) và đánh dấu đã phân tích trong cùng giao dịch.
    /// Không tính toán, không I/O tệp bên trong giao dịch.
    /// </summary>
    /// <param name="token">Token dòng (<c>ConcurrencyToken</c>) máy khách gửi, đã so ở pha 1.</param>
    /// <param name="snapshot">TASK-039: token phân tích hiệu lực đọc ở pha 1 (<c>StudyTokens.Effective</c>); là <c>SnapshotToken</c> của run.</param>
    /// <param name="findExisting">Tìm run cùng snapshot (đọc trong giao dịch ghi).</param>
    /// <param name="addRun">Thêm run mới vào context và trả Id; <c>null</c> khi pha đọc đã thấy run cùng snapshot (không có kết quả tính).</param>
    /// <param name="audit">TASK-035: sự kiện <c>Analysis.Run</c> (run mới) hoặc <c>Analysis.ReuseRun</c> (run cùng snapshot đã có, <c>RunId</c> của run cũ;
    /// <c>ExecutedByUserId</c> của run cũ không đổi) được thêm trong cùng giao dịch ghi.</param>
    public static async Task<Guid> WriteRunAsync(AnalyzerDbContext db, AuditTrail audit, Guid studyId, StudyType type,
        string notFoundMessage, Guid token, Guid snapshot, long version, string algorithmVersion, Func<Task<Guid?>> findExisting,
        Func<Guid>? addRun, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.BeginWriteTransactionAsync(ct);
        var study = await db.AnalysisStudies.AsTracking().SingleOrDefaultAsync(x => x.Id == studyId && x.Type == type, ct)
            ?? throw new StudyOperationException(notFoundMessage);
        // TASK-039: giữ ba phép so cũ; thêm so token phân tích hiệu lực (phòng thủ, đã được phép so ConcurrencyToken bao hàm).
        if (study.ConcurrencyToken != token || study.DatasetVersion != version || study.IsArchived ||
            StudyTokens.Effective(study) != snapshot)
            throw new StudyOperationException(ChangedMessage);
        if (await findExisting() is Guid existing)
        {
            // Run cùng snapshot đã có: dữ liệu hiện hành đã được phân tích (BUG-011).
            StudyWorkflow.MarkAnalyzed(study);
            AddRunEvent(db, audit, AuditActions.AnalysisReuseRun, studyId, existing, version, type, algorithmVersion);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return existing;
        }
        // Pha đọc đã thấy run cùng snapshot nhưng pha ghi không thấy: run không bao giờ bị xóa, nên coi như dữ liệu đã đổi.
        if (addRun is null) throw new StudyOperationException(ChangedMessage);
        var runId = addRun();
        StudyWorkflow.MarkAnalyzed(study);
        AddRunEvent(db, audit, AuditActions.AnalysisRun, studyId, runId, version, type, algorithmVersion);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (IsConstraintViolation(e))
        {
            // Hai yêu cầu cùng ghi một snapshot: chỉ mục duy nhất giữ đúng một run, trả run đã có.
            db.ChangeTracker.Clear();
            if (await findExisting() is not Guid winner) throw;
            var current = await db.AnalysisStudies.AsTracking().SingleAsync(x => x.Id == studyId, ct);
            StudyWorkflow.MarkAnalyzed(current);
            // Sự kiện Analysis.Run đã bị bỏ cùng run thua; ghi Analysis.ReuseRun với run thắng.
            AddRunEvent(db, audit, AuditActions.AnalysisReuseRun, studyId, winner, version, type, algorithmVersion);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return winner;
        }
        await transaction.CommitAsync(ct);
        return runId;
    }

    private static void AddRunEvent(AnalyzerDbContext db, AuditTrail audit, string action, Guid studyId, Guid runId, long version,
        StudyType type, string algorithmVersion) =>
        audit.Add(db, action, studyId, runId, version,
            new { kind = type == StudyType.Grr ? "GRR" : "ARR", algorithmVersion });
}
