using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MSA.Analyzer.Core.Interfaces;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Auditing;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Web.ViewModels;

using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Web.Pages.Studies;

public sealed class DetailsModel(IStudyService studyService, ReportVersionService reports, AuditQueryService audit) : PageModel
{
    public StudyDetails Study { get; private set; } = null!;
    /// <summary>TASK-026: 5 phiên bản báo cáo mới nhất của Study.</summary>
    public IssuedReportsBlock IssuedReports { get; private set; } = null!;
    /// <summary>TASK-035: người tạo / người sửa gần nhất (dữ liệu cũ: "Không xác định (trước khi có đăng nhập)").</summary>
    public string CreatedBy { get; private set; } = ActorDisplay.Unknown;
    public string UpdatedBy { get; private set; } = ActorDisplay.Unknown;
    /// <summary>
    /// TASK-035 (ADR-002 §4.6 quy tắc 4): thẻ "Lịch sử thao tác" (sự kiện kiểm toán của Study). Chỉ đọc khi người dùng có
    /// <c>audit.read</c> (nhật ký có tên người dùng và IP); người khác không thấy thẻ và máy chủ không truy vấn.
    /// </summary>
    public IReadOnlyList<AuditEventRow>? AuditRows { get; private set; }
    public int AuditTotal { get; private set; }

    [RequirePermission(Permissions.StudyRead)]
    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        var study = await studyService.GetAsync(id, cancellationToken);
        if (study is null)
        {
            return NotFound();
        }

        Study = study;
        IssuedReports = new(id, null, await reports.RecentAsync(id, null, IssuedReportsBlock.Size, cancellationToken));
        var labels = await audit.UserLabelsAsync([study.CreatedByUserId, study.UpdatedByUserId], cancellationToken);
        CreatedBy = ActorDisplay.Of(study.CreatedByUserId, labels);
        UpdatedBy = ActorDisplay.Of(study.UpdatedByUserId, labels);
        if (User.HasPermission(Permissions.AuditRead))
            (AuditRows, AuditTotal) = await audit.ForStudyAsync(id, AuditQueryService.StudyTabSize, cancellationToken);
        return Page();
    }
}
