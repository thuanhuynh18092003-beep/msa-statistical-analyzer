using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using MSA.Analyzer.Core.Models;
using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Infrastructure.Auditing;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;

namespace MSA.Analyzer.Infrastructure.Services;

/// <summary>Một run trong Lịch sử GR&amp;R. <see cref="ExecutedByUserId"/> (TASK-035): null với run trước khi có đăng nhập.</summary>
public sealed record GrrHistoryEntry(Guid RunId, long DatasetVersion, DateTime ExecutedAtUtc,
    string AlgorithmVersion, bool IsHistorical)
{
    public string? ExecutedByUserId { get; init; }
}

public sealed record GrrHistoryPage(string StudyName, IReadOnlyList<GrrHistoryEntry> Entries, bool HasNextPage);

/// <param name="limiter">Bộ giới hạn phân tích đồng thời (singleton qua DI). <c>null</c>: không giới hạn (dùng khi tạo trực tiếp).</param>
/// <param name="audit">TASK-035: người thực hiện và nhật ký kiểm toán (DI). <c>null</c>: <see cref="AuditTrail.Unattended"/>.</param>
public sealed class GrrWorksheetService(AnalyzerDbContext db, AnalysisConcurrencyLimiter? limiter = null, AuditTrail? audit = null)
{
    public const int HistoryPageSize = 20;
    private readonly AuditTrail audit = audit ?? AuditTrail.Unattended;

    public async Task<GrrHistoryPage?> GetHistoryAsync(Guid studyId, int pageNumber, CancellationToken ct)
    {
        if (pageNumber < 1 || pageNumber > int.MaxValue / HistoryPageSize) return null;

        var study = await db.AnalysisStudies.AsNoTracking()
            .Where(x => x.Id == studyId && x.Type == StudyType.Grr)
            .Select(x => new { x.Name, x.ConcurrencyToken, x.AnalysisDataToken, x.AnalysisDataTokenBase }).SingleOrDefaultAsync(ct);
        if (study is null) return null;
        // TASK-039: hiện hành/lịch sử theo token phân tích hiệu lực, tính trong C# (không dịch sang SQL).
        var effective = StudyTokens.Effective(study.ConcurrencyToken, study.AnalysisDataToken, study.AnalysisDataTokenBase);

        var runs = await db.GrrAnalysisRuns.AsNoTracking().Where(x => x.StudyId == studyId)
            .OrderByDescending(x => x.ExecutedAtUtc).ThenByDescending(x => x.Id)
            .Skip((pageNumber - 1) * HistoryPageSize).Take(HistoryPageSize + 1)
            .Select(x => new { x.Id, x.DatasetVersion, x.ExecutedAtUtc, x.AlgorithmVersion, x.SnapshotToken, x.ExecutedByUserId })
            .ToListAsync(ct);
        var entries = runs.Select(x => new GrrHistoryEntry(x.Id, x.DatasetVersion, x.ExecutedAtUtc,
                x.AlgorithmVersion, StudyTokens.IsHistorical(x.SnapshotToken, effective)) { ExecutedByUserId = x.ExecutedByUserId })
            .ToList();
        var hasNextPage = entries.Count > HistoryPageSize;
        if (hasNextPage) entries.RemoveAt(HistoryPageSize);
        return new(study.Name, entries, hasNextPage);
    }

    /// <summary>
    /// ADR-003 §4.1 (TASK-031): phân tích ba pha. (1) Đọc trong một giao dịch trì hoãn, không giữ khóa ghi;
    /// (2) tính ngoài mọi giao dịch, qua bộ giới hạn phân tích đồng thời; (3) ghi run trong giao dịch ngắn, đọc lại
    /// token/phiên bản/lưu trữ, khác thì bỏ kết quả. Mọi đường ghi dữ liệu đầu vào đổi <c>ConcurrencyToken</c> trong cùng
    /// giao dịch (bất biến kiến trúc), nên token không đổi nghĩa là dữ liệu không đổi và run đúng snapshot.
    /// TASK-039 (ADR-003 §4.1.1): run lưu token phân tích hiệu lực đọc ở pha 1 (<c>StudyTokens.Effective</c>) và tìm run cùng snapshot theo token đó.
    /// </summary>
    public async Task<Guid> AnalyzeAsync(Guid studyId, Guid token, long version, CancellationToken ct)
    {
        var (study, rows, snapshot, existing) = await AnalysisTransactions.ReadSnapshotAsync(db, async () =>
        {
            var readiness = await GetReadinessAsync(studyId, ct);
            // LIM-023: Study cũ ngoài giới hạn bị từ chối với E-LIM-LEGACY, không tạo run.
            if (await GetLimitViolationMessageAsync(studyId, ct) is string legacy) throw new StudyOperationException(legacy);
            if (readiness.ConcurrencyToken != token || readiness.DatasetVersion != version)
                throw new StudyOperationException(AnalysisTransactions.ChangedMessage);
            if (!readiness.IsReady) throw new StudyOperationException("Dữ liệu chưa sẵn sàng để phân tích.");
            var (loaded, loadedRows) = await LoadAsync(studyId, ct);
            if (loaded.IsArchived) throw new StudyOperationException("Nghiên cứu đã lưu trữ.");
            // Cùng giao dịch đọc, cùng bản Study đã đọc (pha 1 đã so ConcurrencyToken với token máy khách ở trên).
            var analysisToken = StudyTokens.Effective(loaded);
            return (loaded, loadedRows, analysisToken, await FindRunAsync(studyId, analysisToken, ct));
        }, ct);

        string? payload = null;
        if (existing is null)
            payload = limiter is null ? Compute(study.Configuration, rows)
                : await limiter.RunAsync(() => Compute(study.Configuration, rows), ct);
        ct.ThrowIfCancellationRequested();

        return await AnalysisTransactions.WriteRunAsync(db, audit, studyId, StudyType.Grr, "Không tìm thấy nghiên cứu.", token, snapshot, version,
            GrrResult.AlgorithmVersion, () => FindRunAsync(studyId, snapshot, ct),
            payload is null ? null : () =>
            {
                var run = new GrrAnalysisRun { Id = Guid.NewGuid(), StudyId = studyId, DatasetVersion = study.DatasetVersion,
                    SnapshotToken = snapshot, AlgorithmVersion = GrrResult.AlgorithmVersion, ExecutedAtUtc = DateTime.UtcNow,
                    Payload = payload, ExecutedByUserId = audit.UserId };
                db.GrrAnalysisRuns.Add(run);
                return run.Id;
            }, ct);
    }

    /// <summary>Run cùng snapshot: <paramref name="snapshot"/> là token phân tích hiệu lực (TASK-039, <c>StudyTokens.Effective</c>).</summary>
    private Task<Guid?> FindRunAsync(Guid studyId, Guid snapshot, CancellationToken ct) =>
        db.GrrAnalysisRuns.AsNoTracking().Where(x => x.StudyId == studyId && x.SnapshotToken == snapshot &&
            x.AlgorithmVersion == GrrResult.AlgorithmVersion).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);

    /// <summary>Pha 2: chỉ dùng dữ liệu đã đọc, không truy cập CSDL. Công thức, thứ tự và cách tạo payload giữ nguyên.</summary>
    private static string Compute(StudyConfiguration c, List<GrrWorksheetRow> rows)
    {
        decimal origin = rows[0].Measurement!.Value;
        GrrMeasurement[] centered;
        try
        {
            centered = rows.Select(x => new GrrMeasurement(x.PartId, x.OperatorId, x.Trial,
                (double)(x.Measurement!.Value - origin))).ToArray();
            if (rows.Select(x => x.Measurement!.Value).Distinct().Count() != centered.Select(x => x.Value).Distinct().Count())
                throw new ArithmeticException("Chênh lệch số đo vượt độ chính xác của bộ tính.");
        }
        catch (ArithmeticException)
        {
            throw new StudyOperationException("Không thể bảo toàn chênh lệch số đo trong phạm vi độ chính xác của phép phân tích.");
        }
        var statistics = new GrrAnovaCalculator().Calculate(
            centered, 0, c.LowerSpecificationLimit is decimal low && c.UpperSpecificationLimit is decimal high
                ? DecimalWidth(high, low) : null);
        var classification = new GrrAcceptanceClassificationService().Classify(new(statistics.GrrRatio, statistics.NdcRaw));
        var snapshot = new GrrAnalysisSnapshot(c.AnalysisMethod, c.NumberOfParts, c.NumberOfAppraisers,
            c.NumberOfTrials, rows.Count, c.LowerSpecificationLimit, c.UpperSpecificationLimit,
            c.MeasurementUnit, GrrResult.SpecificationVersion, statistics, classification);
        return JsonSerializer.Serialize(snapshot);
    }

    private static double DecimalWidth(decimal high, decimal low)
    {
        try { return (double)(high - low); }
        catch (OverflowException) { return (double)high - (double)low; }
    }

    /// <exception cref="RunPayloadException">DEV-FIX-085: payload đã lưu của run không đọc được.</exception>
    public async Task<GrrAnalysisView?> GetAnalysisAsync(Guid studyId, Guid? resultId, CancellationToken ct)
    {
        var run = await db.GrrAnalysisRuns.AsNoTracking().Where(x => x.StudyId == studyId &&
            (!resultId.HasValue || x.Id == resultId.Value)).OrderByDescending(x => x.ExecutedAtUtc).FirstOrDefaultAsync(ct);
        if (run is null) return null;
        var tokens = await db.AnalysisStudies.Where(x => x.Id == studyId)
            .Select(x => new { x.ConcurrencyToken, x.AnalysisDataToken, x.AnalysisDataTokenBase }).SingleAsync(ct);
        var effective = StudyTokens.Effective(tokens.ConcurrencyToken, tokens.AnalysisDataToken, tokens.AnalysisDataTokenBase);
        var snapshot = RunPayload.ReadGrr(run.Payload, new("GRR", studyId, run.Id, run.DatasetVersion, run.ExecutedAtUtc, run.AlgorithmVersion, run.ExecutedByUserId));
        return new(run.Id, run.DatasetVersion, run.ExecutedAtUtc, run.AlgorithmVersion, StudyTokens.IsHistorical(run.SnapshotToken, effective),
            snapshot) { ExecutedByUserId = run.ExecutedByUserId };
    }
    public async Task<(AnalysisStudy Study, List<GrrWorksheetRow> Rows)> LoadAsync(Guid studyId, CancellationToken ct = default)
    {
        var study = await db.AnalysisStudies.Include(x => x.Configuration).SingleOrDefaultAsync(x => x.Id == studyId, ct)
            ?? throw new StudyOperationException("Không tìm thấy nghiên cứu.");
        if (study.Type != StudyType.Grr) throw new StudyOperationException("Nghiên cứu này không thuộc loại GR&R.");
        var rows = new List<GrrWorksheetRow>();
        // LIM-022/LIM-024: Study cũ ngoài giới hạn không sinh lưới a×b×r (tránh tải tới 1.000.000 dòng), không đọc số đo.
        if (!GrrConfigurationLimits.IsWithinLimits(study.Configuration.NumberOfParts, study.Configuration.NumberOfAppraisers,
                study.Configuration.NumberOfTrials))
            return (study, rows);
        var saved = await db.GrrObservations.AsNoTracking().Where(x => x.StudyId == studyId).ToListAsync(ct);
        var map = saved.ToDictionary(x => (x.PartId, x.OperatorId, x.Trial));
        for (var p = 1; p <= study.Configuration.NumberOfParts; p++)
        for (var o = 1; o <= study.Configuration.NumberOfAppraisers; o++)
        for (var t = 1; t <= study.Configuration.NumberOfTrials; t++)
        {
            var part = $"P{p:00}";
            var op = $"OP{o:00}";
            rows.Add(new(part, op, t, map.TryGetValue((part, op, t), out var found) ? found.Measurement : null));
        }
        return (study, rows);
    }

    /// <summary>Lưu bảng đo (sự kiện kiểm toán <c>Worksheet.Save</c> trong cùng giao dịch, kể cả khi không có ô nào đổi).</summary>
    public Task<Guid> SaveAsync(Guid studyId, Guid token, IReadOnlyList<GrrWorksheetRow> rows, CancellationToken ct = default) =>
        SaveAsync(studyId, token, rows, AuditActions.WorksheetSave, null, ct);

    /// <summary>
    /// TASK-035: xác nhận nhập tệp. Ghi như <see cref="SaveAsync"/> nhưng sự kiện là <c>Worksheet.ImportConfirm</c> kèm định dạng tệp và số
    /// dòng hợp lệ (không ghi tên tệp, nội dung hay giá trị đo).
    /// </summary>
    public Task<Guid> ImportAsync(Guid studyId, Guid token, IReadOnlyList<GrrWorksheetRow> rows, string format, int importedRows,
        bool overwrite, CancellationToken ct = default) =>
        SaveAsync(studyId, token, rows, AuditActions.WorksheetImportConfirm, new ImportInfo(format, importedRows, overwrite), ct);

    private sealed record ImportInfo(string Format, int ImportedRows, bool Overwrite);

    private static object SaveDetails(ImportInfo? import, int changedCells, int filledCells) => import is null
        ? new { kind = "GRR", changedCells, filledCells }
        : new { kind = "GRR", changedCells, filledCells, format = import.Format, importedRows = import.ImportedRows, overwrite = import.Overwrite };

    private async Task<Guid> SaveAsync(Guid studyId, Guid token, IReadOnlyList<GrrWorksheetRow> rows, string auditAction,
        ImportInfo? import, CancellationToken ct)
    {
        var study = await db.AnalysisStudies.Include(x => x.Configuration).SingleOrDefaultAsync(x => x.Id == studyId, ct)
            ?? throw new StudyOperationException("Không tìm thấy nghiên cứu.");
        if (study.Type != StudyType.Grr || study.IsArchived) throw new StudyOperationException("Không thể lưu dữ liệu cho nghiên cứu này.");
        if (study.ConcurrencyToken != token) throw new StudyOperationException("Dữ liệu đã thay đổi. Hãy tải lại bảng trước khi lưu.");
        var c = study.Configuration;
        // LIM-015/LIM-023: giữ kiểm tra phòng thủ, theo cùng hằng số giới hạn (kể cả a/b/r = 1 của Study cũ).
        if (!GrrConfigurationLimits.IsWithinLimits(c.NumberOfParts, c.NumberOfAppraisers, c.NumberOfTrials))
            throw new StudyOperationException(GrrConfigurationLimits.LegacyMessage(c.NumberOfParts, c.NumberOfAppraisers, c.NumberOfTrials));
        if (c.LowerSpecificationLimit is decimal l && c.UpperSpecificationLimit is decimal u && l >= u)
            throw new StudyOperationException("LSL phải nhỏ hơn USL.");
        if (rows.Count != c.NumberOfParts * c.NumberOfAppraisers * c.NumberOfTrials)
            throw new StudyOperationException("Số dòng không khớp cấu hình nghiên cứu.");
        var seen = new HashSet<(string, string, int)>();
        foreach (var row in rows)
        {
            if (!seen.Add((row.PartId, row.OperatorId, row.Trial))) throw new StudyOperationException("Có tổ hợp chi tiết, người vận hành và lần thử bị trùng.");
            if (string.IsNullOrEmpty(row.PartId) || row.PartId.Length < 2 || !int.TryParse(row.PartId.AsSpan(1), out var p) || !row.PartId.Equals($"P{p:00}", StringComparison.Ordinal) || p < 1 || p > c.NumberOfParts ||
                string.IsNullOrEmpty(row.OperatorId) || row.OperatorId.Length < 3 || !int.TryParse(row.OperatorId.AsSpan(2), out var o) || !row.OperatorId.Equals($"OP{o:00}", StringComparison.Ordinal) || o < 1 || o > c.NumberOfAppraisers ||
                row.Trial < 1 || row.Trial > c.NumberOfTrials)
                throw new StudyOperationException("Có dòng không phù hợp cấu hình nghiên cứu.");
        }
        await using var transaction = await db.BeginWriteTransactionAsync(ct);
        var existing = await db.GrrObservations.Where(x => x.StudyId == studyId).ToDictionaryAsync(x => (x.PartId, x.OperatorId, x.Trial), ct);
        if (rows.All(row => existing.TryGetValue((row.PartId, row.OperatorId, row.Trial), out var old)
                ? row.Measurement == old.Measurement : row.Measurement is null))
        {
            // TASK-035: thao tác thành công nhưng không đổi ô nào: vẫn ghi đúng một sự kiện (changedCells = 0), không đổi Study/dữ liệu.
            audit.Add(db, auditAction, studyId, datasetVersion: study.DatasetVersion, details: SaveDetails(import, 0, existing.Count));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return study.ConcurrencyToken;
        }
        var now = DateTime.UtcNow;
        var changed = 0;
        foreach (var row in rows)
        {
            var key = (row.PartId, row.OperatorId, row.Trial);
            if (!row.Measurement.HasValue)
            {
                if (existing.TryGetValue(key, out var old)) { db.GrrObservations.Remove(old); changed++; }
                continue;
            }
            if (existing.TryGetValue(key, out var item))
            {
                if (item.Measurement == row.Measurement.Value) continue;
                item.Measurement = row.Measurement.Value;
                item.UpdatedAtUtc = now;
                changed++;
            }
            else
            {
                db.GrrObservations.Add(new GrrObservation { Id = Guid.NewGuid(), StudyId = studyId, PartId = row.PartId, OperatorId = row.OperatorId, Trial = row.Trial, Measurement = row.Measurement.Value, CreatedAtUtc = now, UpdatedAtUtc = now });
                changed++;
            }
        }
        study.DatasetVersion++;
        study.UpdatedAtUtc = now;
        // TASK-039: số đo đổi = dữ liệu phân tích đổi: đổi cả ConcurrencyToken và token phân tích.
        StudyTokens.RenewAnalysisData(study);
        study.UpdatedByUserId = audit.UserId;
        audit.Add(db, auditAction, studyId, datasetVersion: study.DatasetVersion,
            details: SaveDetails(import, changed, rows.Count(x => x.Measurement.HasValue)));
        try
        {
            await db.SaveChangesAsync(ct);
            // BUG-011: tính lại trạng thái từ dữ liệu vừa ghi (cùng giao dịch, chưa commit).
            await StudyWorkflow.MarkInputsChangedAsync(db, study, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException) { throw new StudyOperationException("Không thể lưu bảng đo. Dữ liệu cũ được giữ nguyên."); }
        return study.ConcurrencyToken;
    }

    public async Task<GrrReadinessResult> GetReadinessAsync(Guid studyId, CancellationToken ct = default)
    {
        var study = await db.AnalysisStudies.AsNoTracking().Include(x => x.Configuration)
            .SingleOrDefaultAsync(x => x.Id == studyId, ct)
            ?? throw new StudyOperationException("Không tìm thấy nghiên cứu.");
        if (study.Type != StudyType.Grr) throw new StudyOperationException("Nghiên cứu này không thuộc loại GR&R.");
        var errors = new List<string>();
        var issueCodes = new List<string>();
        var c = study.Configuration;
        if (!GrrConfigurationLimits.IsWithinLimits(c.NumberOfParts, c.NumberOfAppraisers, c.NumberOfTrials))
        {
            issueCodes.Add(GrrConfigurationLimits.OutOfLimitsIssueCode);
            errors.Add(GrrConfigurationLimits.LegacyMessage(c.NumberOfParts, c.NumberOfAppraisers, c.NumberOfTrials));
        }
        if (!AnalysisMethodCatalog.IsSupported(study.Type, c.AnalysisMethod))
        {
            issueCodes.Add("UNSUPPORTED_ANALYSIS_METHOD");
            errors.Add("Phương pháp phân tích GR&R không được hỗ trợ. Hãy chỉnh sửa nghiên cứu và chọn ANOVA chéo cân bằng.");
        }
        if (c.NumberOfParts < 2 || c.NumberOfAppraisers < 2 || c.NumberOfTrials < 2)
            errors.Add("Phân tích GR&R chéo cân bằng cần ít nhất 2 chi tiết, 2 người vận hành và 2 lần thử.");
        if (c.LowerSpecificationLimit is decimal l && c.UpperSpecificationLimit is decimal u && l >= u)
            errors.Add("LSL phải nhỏ hơn USL.");
        var requiredLong = (long)c.NumberOfParts * c.NumberOfAppraisers * c.NumberOfTrials;
        if (requiredLong < 1 || requiredLong > GrrConfigurationLimits.MaxTotalRows)
            errors.Add($"Cấu hình số dòng không hợp lệ hoặc vượt quá {GrrConfigurationLimits.FormatNumber(GrrConfigurationLimits.MaxTotalRows)} dòng được hỗ trợ.");
        var saved = await db.GrrObservations.AsNoTracking().Where(x => x.StudyId == studyId).ToListAsync(ct);
        var expected = new HashSet<(string Part, string Operator, int Trial)>();
        if (requiredLong is > 0 and <= GrrConfigurationLimits.MaxTotalRows)
            for (var p = 1; p <= c.NumberOfParts; p++)
            for (var o = 1; o <= c.NumberOfAppraisers; o++)
            for (var t = 1; t <= c.NumberOfTrials; t++)
                expected.Add(($"P{p:00}", $"OP{o:00}", t));
        var groups = saved.GroupBy(x => (x.PartId, x.OperatorId, x.Trial)).ToDictionary(x => x.Key, x => x.ToList());
        foreach (var group in groups)
        {
            if (!expected.Contains(group.Key)) errors.Add($"Tổ hợp ngoài cấu hình: {group.Key.PartId}/{group.Key.OperatorId}/lần {group.Key.Trial}.");
            if (group.Value.Count > 1) errors.Add($"Tổ hợp bị trùng: {group.Key.PartId}/{group.Key.OperatorId}/lần {group.Key.Trial}.");
        }
        var missing = expected.Where(key => !groups.ContainsKey(key)).OrderBy(x => x.Part).ThenBy(x => x.Operator).ThenBy(x => x.Trial).ToList();
        if (missing.Count > 0)
            errors.Add($"Còn thiếu {missing.Count} số đo: {string.Join(", ", missing.Take(20).Select(x => $"{x.Part}/{x.Operator}/lần {x.Trial}"))}{(missing.Count > 20 ? "…" : "")}.");
        var valid = expected.Count(key => groups.TryGetValue(key, out var matches) && matches.Count == 1);
        return new(expected.Count, valid, missing.Count, study.DatasetVersion, study.ConcurrencyToken, errors)
        { IssueCodes = issueCodes };
    }

    /// <summary>E-LIM-LEGACY nếu Study GR&amp;R có cấu hình đã lưu ngoài giới hạn, ngược lại <c>null</c>. Chỉ đọc.</summary>
    public async Task<string?> GetLimitViolationMessageAsync(Guid studyId, CancellationToken ct = default)
    {
        var c = await db.AnalysisStudies.AsNoTracking().Where(x => x.Id == studyId && x.Type == StudyType.Grr)
            .Select(x => new { x.Configuration.NumberOfParts, x.Configuration.NumberOfAppraisers, x.Configuration.NumberOfTrials })
            .SingleOrDefaultAsync(ct);
        return c is null || GrrConfigurationLimits.IsWithinLimits(c.NumberOfParts, c.NumberOfAppraisers, c.NumberOfTrials)
            ? null : GrrConfigurationLimits.LegacyMessage(c.NumberOfParts, c.NumberOfAppraisers, c.NumberOfTrials);
    }

    /// <summary>Số số đo đã lưu (đếm trong CSDL, không nạp dữ liệu), dùng cho trang Worksheet của Study ngoài giới hạn.</summary>
    public Task<int> CountObservationsAsync(Guid studyId, CancellationToken ct = default) =>
        db.GrrObservations.AsNoTracking().CountAsync(x => x.StudyId == studyId, ct);

    public async Task<IReadOnlyList<string>> ValidateAnalysisReadinessAsync(Guid studyId, CancellationToken ct = default) =>
        (await GetReadinessAsync(studyId, ct)).Issues;
}
