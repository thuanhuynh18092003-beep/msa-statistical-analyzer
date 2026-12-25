using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Interfaces;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Infrastructure.Auditing;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;

namespace MSA.Analyzer.Infrastructure.Services;

/// <param name="audit">TASK-035: người thực hiện và nhật ký kiểm toán (DI). <c>null</c> (tạo trực tiếp): <see cref="AuditTrail.Unattended"/>.</param>
public sealed class StudyService(AnalyzerDbContext dbContext, AuditTrail? audit = null) : IStudyService
{
    private readonly AuditTrail audit = audit ?? AuditTrail.Unattended;

    public async Task<PagedResult<StudySummary>> SearchAsync(
        StudyQuery query,
        CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        var studies = ApplyFilters(dbContext.AnalysisStudies.AsNoTracking(), query);
        var totalCount = await studies.CountAsync(cancellationToken);
        var items = await studies
            .OrderByDescending(study => study.UpdatedAtUtc)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(study => new StudySummary(
                study.Id,
                study.Code,
                study.Name,
                study.Type,
                study.Status,
                study.CreatedAtUtc,
                study.UpdatedAtUtc,
                study.IsArchived,
                study.AnalysisOutdated,
                study.ConcurrencyToken,
                // LIM-027: nhãn "Ngoài giới hạn cấu hình" cho Study GR&R cũ (tính trên máy khách từ cấu hình đã lưu).
                GrrConfigurationLimits.IsOutsideLimits(study.Type, study.Configuration.NumberOfParts,
                    study.Configuration.NumberOfAppraisers, study.Configuration.NumberOfTrials)))
            .ToListAsync(cancellationToken);

        return new PagedResult<StudySummary>(items, totalCount, page, pageSize);
    }

    public Task<StudyDetails?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        dbContext.AnalysisStudies
            .AsNoTracking()
            .Where(study => study.Id == id)
            .Select(study => new StudyDetails(
                study.Id,
                study.Code,
                study.Name,
                study.Type,
                study.Description,
                study.Configuration.NumberOfParts,
                study.Configuration.NumberOfAppraisers,
                study.Configuration.NumberOfTrials,
                study.Configuration.MeasurementUnit,
                study.Configuration.AnalysisMethod,
                study.Configuration.LowerSpecificationLimit,
                study.Configuration.UpperSpecificationLimit,
                study.Status,
                study.DatasetVersion,
                study.AnalysisOutdated,
                study.IsArchived,
                study.CreatedAtUtc,
                study.UpdatedAtUtc,
                study.ConcurrencyToken,
                study.ModelCode,
                study.ProcessCode,
                study.ProcessName)
            {
                CreatedByUserId = study.CreatedByUserId,
                UpdatedByUserId = study.UpdatedByUserId
            })
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<Guid> CreateAsync(
        StudySaveRequest request,
        CancellationToken cancellationToken = default)
    {
        Validate(request);
        var code = await CreateInternalCodeAsync(request, cancellationToken);

        if (await dbContext.AnalysisStudies.AnyAsync(study => study.Code == code, cancellationToken))
        {
            throw new StudyOperationException($"Mã nghiên cứu '{code}' đã tồn tại.");
        }

        var now = DateTime.UtcNow;
        var study = new AnalysisStudy
        {
            Id = Guid.NewGuid(),
            Code = code,
            Name = request.ProcessName.Trim(),
            ModelCode = request.ModelCode.Trim(),
            ProcessCode = request.ProcessCode.Trim(),
            ProcessName = request.ProcessName.Trim(),
            Type = request.Type,
            Description = NormalizeOptional(request.Description),
            Status = StudyStatus.Draft,
            DatasetVersion = 1,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            CreatedByUserId = audit.UserId,
            UpdatedByUserId = audit.UserId,
            Configuration = CreateConfiguration(request)
        };
        // TASK-039: token dòng và token dữ liệu phân tích mới (khác nhau).
        StudyTokens.InitializeNew(study);

        await using var transaction = await dbContext.BeginWriteTransactionAsync(cancellationToken);
        dbContext.AnalysisStudies.Add(study);
        // TASK-035: sự kiện kiểm toán trong cùng giao dịch (rollback thì không có sự kiện).
        audit.Add(dbContext, AuditActions.StudyCreate, study.Id, datasetVersion: study.DatasetVersion,
            details: new { code = study.Code, type = study.Type.ToString(), configuration = ConfigurationSummary(study.Configuration) });
        await SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return study.Id;
    }

    public async Task UpdateAsync(
        Guid id,
        StudySaveRequest request,
        Guid concurrencyToken,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var study = await dbContext.AnalysisStudies
            .Include(item => item.Configuration)
            .SingleOrDefaultAsync(item => item.Id == id, cancellationToken)
            ?? throw new StudyOperationException("Không tìm thấy nghiên cứu.");

        // LIM-011/LIM-025: giới hạn GR&R áp theo loại trong yêu cầu; Study cũ giữ nguyên loại/a/b/r thì được sửa trường khác.
        // Bị từ chối thì thực thể chưa bị đổi và không SaveChanges (LIM-013).
        Validate(request, new StoredStudyConfiguration(study.Type, study.Configuration.NumberOfParts,
            study.Configuration.NumberOfAppraisers, study.Configuration.NumberOfTrials));
        EnsureCurrent(study, concurrencyToken);
        if (study.IsArchived)
        {
            throw new StudyOperationException("Không thể chỉnh sửa nghiên cứu đã lưu trữ.");
        }

        if (study.Type == StudyType.Arr &&
            (await dbContext.ArrAssessments.AnyAsync(x => x.StudyId == id &&
                (request.Type != StudyType.Arr || x.PartId > request.NumberOfParts ||
                 x.AppraiserId > request.NumberOfAppraisers || x.Trial > request.NumberOfTrials), cancellationToken) ||
             await dbContext.ArrReferences.AnyAsync(x => x.StudyId == id &&
                (request.Type != StudyType.Arr || x.PartId > request.NumberOfParts), cancellationToken)))
        {
            throw new StudyOperationException("Thao tác này sẽ làm ẩn đánh giá hoặc chuẩn tham chiếu AR&R đã lưu. Hãy xóa các giá trị liên quan trong bảng dữ liệu trước khi đổi loại hoặc thu nhỏ cấu hình.");
        }

        var code = string.IsNullOrWhiteSpace(request.Code) ? study.Code : NormalizeCode(request.Code);
        if (await dbContext.AnalysisStudies.AnyAsync(
                item => item.Id != id && item.Code == code,
                cancellationToken))
        {
            throw new StudyOperationException($"Mã nghiên cứu '{code}' đã tồn tại.");
        }

        // TASK-039 (D2): dữ liệu phân tích = mọi thuộc tính StudyConfiguration (sau chuẩn hóa như ApplyConfiguration, gồm
        // MeasurementUnit) và Type. Cùng một điều kiện quyết định cả việc đổi token phân tích lẫn tính lại trạng thái (BUG-011).
        var analysisInputsChanged = study.Type != request.Type ||
            study.Configuration.NumberOfParts != request.NumberOfParts ||
            study.Configuration.NumberOfAppraisers != request.NumberOfAppraisers ||
            study.Configuration.NumberOfTrials != request.NumberOfTrials ||
            study.Configuration.LowerSpecificationLimit != request.LowerSpecificationLimit ||
            study.Configuration.UpperSpecificationLimit != request.UpperSpecificationLimit ||
            !string.Equals(study.Configuration.AnalysisMethod, request.AnalysisMethod.Trim(), StringComparison.Ordinal) ||
            !string.Equals(study.Configuration.MeasurementUnit, NormalizeOptional(request.MeasurementUnit), StringComparison.Ordinal);

        var before = Describe(study);
        study.Code = code;
        study.Name = request.ProcessName.Trim();
        study.ModelCode = request.ModelCode.Trim();
        study.ProcessCode = request.ProcessCode.Trim();
        study.ProcessName = request.ProcessName.Trim();
        study.Type = request.Type;
        study.Description = NormalizeOptional(request.Description);
        study.UpdatedAtUtc = DateTime.UtcNow;
        // TASK-039: ConcurrencyToken luôn đổi (bất biến A); token phân tích chỉ đổi khi dữ liệu phân tích đổi (A2).
        if (analysisInputsChanged) StudyTokens.RenewAnalysisData(study);
        else StudyTokens.RenewRowOnly(study);
        study.UpdatedByUserId = audit.UserId;
        ApplyConfiguration(study.Configuration, request);

        await using var transaction = await dbContext.BeginWriteTransactionAsync(cancellationToken);
        audit.Add(dbContext, AuditActions.StudyEdit, study.Id, datasetVersion: study.DatasetVersion,
            details: new { code = study.Code, changes = Changes(before, Describe(study)), analysisInputsChanged });
        await SaveChangesAsync(cancellationToken);
        if (analysisInputsChanged)
        {
            // BUG-011: cấu hình phân tích đổi thì tính lại trạng thái theo dữ liệu đã lưu và cấu hình mới.
            await StudyWorkflow.MarkInputsChangedAsync(dbContext, study, cancellationToken);
            await SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<Guid> DuplicateAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var source = await dbContext.AnalysisStudies
            .AsNoTracking()
            .Include(study => study.Configuration)
            .SingleOrDefaultAsync(study => study.Id == id, cancellationToken)
            ?? throw new StudyOperationException("Không tìm thấy nghiên cứu.");

        // LIM-026: không tạo thêm Study GR&R ngoài giới hạn bằng đường nhân bản.
        var sourceConfiguration = source.Configuration;
        if (GrrConfigurationLimits.IsOutsideLimits(source.Type, sourceConfiguration.NumberOfParts,
                sourceConfiguration.NumberOfAppraisers, sourceConfiguration.NumberOfTrials))
        {
            var message = GrrConfigurationLimits.DuplicateMessage(sourceConfiguration.NumberOfParts,
                sourceConfiguration.NumberOfAppraisers, sourceConfiguration.NumberOfTrials);
            throw new StudyOperationException(message)
            {
                FieldErrors = [new StudyFieldError(null, GrrConfigurationLimits.DuplicateCode, message)]
            };
        }

        var now = DateTime.UtcNow;
        var code = await CreateCopyCodeAsync(source.Code, cancellationToken);
        var copy = new AnalysisStudy
        {
            Id = Guid.NewGuid(),
            Code = code,
            Name = $"{source.Name} (Bản sao)",
            ModelCode = source.ModelCode,
            ProcessCode = source.ProcessCode,
            ProcessName = source.ProcessName is null ? null : $"{source.ProcessName} (Bản sao)",
            Type = source.Type,
            Description = source.Description,
            Status = StudyStatus.Draft,
            DatasetVersion = 1,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            CreatedByUserId = audit.UserId,
            UpdatedByUserId = audit.UserId,
            Configuration = new StudyConfiguration
            {
                NumberOfParts = source.Configuration.NumberOfParts,
                NumberOfAppraisers = source.Configuration.NumberOfAppraisers,
                NumberOfTrials = source.Configuration.NumberOfTrials,
                MeasurementUnit = source.Configuration.MeasurementUnit,
                AnalysisMethod = source.Configuration.AnalysisMethod,
                LowerSpecificationLimit = source.Configuration.LowerSpecificationLimit,
                UpperSpecificationLimit = source.Configuration.UpperSpecificationLimit
            }
        };
        // TASK-039: token mới, không chép token phân tích của Study nguồn (bản sao không có run).
        StudyTokens.InitializeNew(copy);

        await using var transaction = await dbContext.BeginWriteTransactionAsync(cancellationToken);
        dbContext.AnalysisStudies.Add(copy);
        audit.Add(dbContext, AuditActions.StudyDuplicate, copy.Id, datasetVersion: copy.DatasetVersion,
            details: new { code = copy.Code, sourceStudyId = source.Id, sourceCode = source.Code });
        await SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return copy.Id;
    }

    public async Task ArchiveAsync(
        Guid id,
        Guid concurrencyToken,
        CancellationToken cancellationToken = default)
    {
        var study = await dbContext.AnalysisStudies.SingleOrDefaultAsync(
            item => item.Id == id,
            cancellationToken) ?? throw new StudyOperationException("Không tìm thấy nghiên cứu.");

        EnsureCurrent(study, concurrencyToken);
        study.IsArchived = true;
        study.UpdatedAtUtc = DateTime.UtcNow;
        // TASK-039 (D3): lưu trữ không đổi dữ liệu phân tích; run hiện hành vẫn hiện hành (phân tích đã bị chặn bởi IsArchived).
        StudyTokens.RenewRowOnly(study);
        study.UpdatedByUserId = audit.UserId;

        await using var transaction = await dbContext.BeginWriteTransactionAsync(cancellationToken);
        audit.Add(dbContext, AuditActions.StudyArchive, study.Id, datasetVersion: study.DatasetVersion, details: new { code = study.Code });
        await SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static IQueryable<AnalysisStudy> ApplyFilters(
        IQueryable<AnalysisStudy> studies,
        StudyQuery query)
    {
        if (!query.IncludeArchived)
        {
            studies = studies.Where(study => !study.IsArchived);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim();
            studies = studies.Where(study =>
                study.Code.Contains(search) || study.Name.Contains(search));
        }

        if (query.Type.HasValue)
        {
            studies = studies.Where(study => study.Type == query.Type.Value);
        }

        if (query.Status.HasValue)
        {
            studies = studies.Where(study => study.Status == query.Status.Value);
        }

        return studies;
    }

    private async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new StudyOperationException("Nghiên cứu đã được thay đổi trong một yêu cầu khác. Vui lòng tải lại trang và thử lại.");
        }
        catch (DbUpdateException exception) when (exception.InnerException?.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase) == true)
        {
            throw new StudyOperationException("Mã nghiên cứu này đang được sử dụng.");
        }
    }

    private async Task<string> CreateCopyCodeAsync(string sourceCode, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var suffix = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
            var prefix = sourceCode[..Math.Min(sourceCode.Length, 28)];
            var candidate = $"{prefix}-SAO-{suffix}";
            if (!await dbContext.AnalysisStudies.AnyAsync(study => study.Code == candidate, cancellationToken))
            {
                return candidate;
            }
        }

        throw new StudyOperationException("Không thể tạo mã duy nhất cho bản sao nghiên cứu.");
    }

    private static void Validate(StudySaveRequest request, StoredStudyConfiguration? stored = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var results = new List<ValidationResult>();
        var valid = Validator.TryValidateObject(request, new ValidationContext(request), results, true);
        // SPEC-GRR-LIMITS LIM-010: kiểm ở máy chủ cho mọi đường ghi cấu hình, không phụ thuộc kiểm tra phía trình duyệt.
        var limitErrors = GrrConfigurationLimits.ValidateRequest(request, stored);
        if (limitErrors.Count > 0)
        {
            // Khoảng GR&R nằm trong khoảng [Range] chung: lỗi [Range] của trường kích thước được thay bằng lỗi GR&R cùng trường.
            results.RemoveAll(result => result.MemberNames.Any(member => StudySaveRequest.RangeMessageFor(member) == result.ErrorMessage));
            var fieldErrors = results
                .Select(result => new StudyFieldError(result.MemberNames.FirstOrDefault(), "VALIDATION", result.ErrorMessage ?? ""))
                .Concat(limitErrors)
                .ToList();
            throw new StudyOperationException(string.Join(" ", fieldErrors.Select(error => error.Message))) { FieldErrors = fieldErrors };
        }

        if (!valid)
        {
            throw new StudyOperationException(string.Join(" ", results.Select(result => result.ErrorMessage)));
        }

        if (!Enum.IsDefined(request.Type))
        {
            throw new StudyOperationException("Vui lòng chọn loại nghiên cứu hợp lệ.");
        }
        if (!string.IsNullOrWhiteSpace(request.Code) && (request.Code.Trim().Length is < 2 or > 40 ||
            !System.Text.RegularExpressions.Regex.IsMatch(request.Code.Trim(), "^[A-Za-z0-9][A-Za-z0-9._-]*$")))
            throw new StudyOperationException("Mã nghiên cứu nội bộ không hợp lệ.");
        if (!string.IsNullOrWhiteSpace(request.Name) && request.Name.Trim().Length > 200)
            throw new StudyOperationException("Tên nghiên cứu nội bộ quá dài.");
    }

    private static StudyConfiguration CreateConfiguration(StudySaveRequest request)
    {
        var configuration = new StudyConfiguration();
        ApplyConfiguration(configuration, request);
        return configuration;
    }

    private static void ApplyConfiguration(StudyConfiguration configuration, StudySaveRequest request)
    {
        configuration.NumberOfParts = request.NumberOfParts;
        configuration.NumberOfAppraisers = request.NumberOfAppraisers;
        configuration.NumberOfTrials = request.NumberOfTrials;
        configuration.MeasurementUnit = NormalizeOptional(request.MeasurementUnit);
        configuration.AnalysisMethod = request.AnalysisMethod.Trim();
        configuration.LowerSpecificationLimit = request.LowerSpecificationLimit;
        configuration.UpperSpecificationLimit = request.UpperSpecificationLimit;
    }

    private static void EnsureCurrent(AnalysisStudy study, Guid concurrencyToken)
    {
        if (study.ConcurrencyToken != concurrencyToken)
        {
            throw new StudyOperationException("Nghiên cứu đã được thay đổi trong một yêu cầu khác. Vui lòng tải lại trang và thử lại.");
        }
    }

    private static string NormalizeCode(string code) => code.Trim().ToUpperInvariant();
    private async Task<string> CreateInternalCodeAsync(StudySaveRequest request, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(request.Code)) return NormalizeCode(request.Code);
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var candidate = $"ST-{Guid.NewGuid():N}"[..15].ToUpperInvariant();
            if (!await dbContext.AnalysisStudies.AnyAsync(x => x.Code == candidate, cancellationToken)) return candidate;
        }
        throw new StudyOperationException("Không thể tạo mã nội bộ cho nghiên cứu.");
    }
    private static string? NormalizeOptional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static object ConfigurationSummary(StudyConfiguration c) => new
    {
        parts = c.NumberOfParts, appraisers = c.NumberOfAppraisers, trials = c.NumberOfTrials, unit = c.MeasurementUnit,
        method = c.AnalysisMethod, lsl = c.LowerSpecificationLimit, usl = c.UpperSpecificationLimit
    };

    /// <summary>
    /// TASK-035 (ADR-002 §4.6): giá trị mô tả và cấu hình của Study để ghi "trường đã đổi (cũ/mới)". Mô tả (tới 2.000 ký tự) chỉ ghi
    /// "đã đổi", không ghi nội dung, để chi tiết sự kiện nằm trong 4 KB.
    /// </summary>
    private static Dictionary<string, string?> Describe(AnalysisStudy s) => new(StringComparer.Ordinal)
    {
        ["Code"] = s.Code, ["Name"] = s.Name, ["ModelCode"] = s.ModelCode, ["ProcessCode"] = s.ProcessCode, ["ProcessName"] = s.ProcessName,
        ["Type"] = s.Type.ToString(), ["Description"] = s.Description,
        ["NumberOfParts"] = Invariant(s.Configuration.NumberOfParts), ["NumberOfAppraisers"] = Invariant(s.Configuration.NumberOfAppraisers),
        ["NumberOfTrials"] = Invariant(s.Configuration.NumberOfTrials), ["MeasurementUnit"] = s.Configuration.MeasurementUnit,
        ["AnalysisMethod"] = s.Configuration.AnalysisMethod, ["LowerSpecificationLimit"] = Invariant(s.Configuration.LowerSpecificationLimit),
        ["UpperSpecificationLimit"] = Invariant(s.Configuration.UpperSpecificationLimit)
    };

    private static List<object> Changes(Dictionary<string, string?> before, Dictionary<string, string?> after) =>
        before.Where(x => !string.Equals(x.Value, after[x.Key], StringComparison.Ordinal))
            .Select(x => x.Key == "Description" ? (object)new { field = x.Key, changed = true }
                : new { field = x.Key, oldValue = x.Value, newValue = after[x.Key] })
            .ToList();

    private static string? Invariant(IFormattable? value) => value?.ToString(null, System.Globalization.CultureInfo.InvariantCulture);
}
