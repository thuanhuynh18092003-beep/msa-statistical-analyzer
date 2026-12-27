using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Razor.Hosting;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Web.Security;

namespace MSA.Analyzer.Tests.Task034;

/// <summary>
/// TASK-034 (ADR-002 §4.4 mục 2, §9 mục 2): test quét toàn bộ trang Razor đã biên dịch — mọi handler <c>OnGet*</c>/<c>OnPost*</c> phải có
/// <see cref="RequirePermissionAttribute"/>; trang không có handler GET phải khai báo cấp lớp; giả-quyền ẩn danh chỉ ở trang được phép và
/// trang đó phải có <c>[AllowAnonymous]</c>. Bảng mong đợi viết thẳng (đổi quyền của handler hoặc thêm handler mới mà không cập nhật bảng là FAIL).
/// </summary>
public sealed partial class PermissionDeclarationTests
{
    /// <summary>Trang được phép ẩn danh (ADR-002 §4.4 mục 1: đăng nhập, trang lỗi).</summary>
    public static readonly IReadOnlySet<string> AnonymousPages = new HashSet<string>(StringComparer.Ordinal)
    {
        "/Pages/Account/Login.cshtml", "/Pages/Error.cshtml", "/Pages/StatusCode.cshtml"
    };

    [GeneratedRegex("^On(Get|Post|Put|Delete|Patch|Head|Options)")]
    private static partial Regex HandlerName();

    public static IReadOnlyList<(string Page, Type HandlerType)> WebPages() =>
        typeof(RequirePermissionAttribute).Assembly.GetCustomAttributes<RazorCompiledItemAttribute>()
            .Where(a => a.Kind == "mvc.1.0.razor-page")
            .Select(a => (a.Identifier, HandlerTypeOf(a.Type)))
            .OrderBy(p => p.Identifier, StringComparer.Ordinal).ToList();

    private static Type HandlerTypeOf(Type pageType) =>
        pageType.GetProperty("Model")?.PropertyType is { } model && typeof(PageModel).IsAssignableFrom(model) ? model : pageType;

    public static IEnumerable<MethodInfo> Handlers(Type handlerType) =>
        handlerType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => HandlerName().IsMatch(m.Name) && !m.IsSpecialName && m.DeclaringType != typeof(PageModel) && m.DeclaringType != typeof(object));

    /// <summary>Các vi phạm "mặc định từ chối" (rỗng = đạt).</summary>
    public static List<string> Violations(IEnumerable<(string Page, Type HandlerType)> pages)
    {
        var violations = new List<string>();
        foreach (var (page, type) in pages)
        {
            var handlers = Handlers(type).ToList();
            foreach (var handler in handlers.Where(h => h.GetCustomAttribute<RequirePermissionAttribute>() is null))
                violations.Add($"{page}: handler {handler.Name} không khai báo quyền");
            var classLevel = type.GetCustomAttribute<RequirePermissionAttribute>();
            if (!handlers.Any(h => h.Name.StartsWith("OnGet", StringComparison.Ordinal)) && classLevel is null)
                violations.Add($"{page}: không có handler GET và không khai báo quyền cấp lớp");
            var declared = handlers.Select(h => h.GetCustomAttribute<RequirePermissionAttribute>()).Append(classLevel)
                .Where(a => a is not null).SelectMany(a => a!.Permissions).ToList();
            if (declared.Contains(Permissions.Anonymous))
            {
                if (!AnonymousPages.Contains(page)) violations.Add($"{page}: khai báo ẩn danh nhưng không nằm trong danh sách trang ẩn danh");
                if (type.GetCustomAttribute<AllowAnonymousAttribute>() is null) violations.Add($"{page}: khai báo ẩn danh nhưng thiếu [AllowAnonymous]");
            }
            if (type.GetCustomAttribute<AllowAnonymousAttribute>() is not null && !AnonymousPages.Contains(page))
                violations.Add($"{page}: có [AllowAnonymous] nhưng không nằm trong danh sách trang ẩn danh");
        }
        return violations;
    }

    [Fact]
    public void EveryHandlerOfEveryCompiledPage_DeclaresPermission()
    {
        var pages = WebPages();
        Assert.True(pages.Count >= 25, "Không đọc được danh sách trang đã biên dịch.");
        var violations = Violations(pages);
        Assert.True(violations.Count == 0, string.Join("\n", violations));
    }

    /// <summary>Bảng quyền mong đợi của từng handler (ADR-002 §4.3, quyết định TASK-034 cho trang mới và trang tải phiên bản báo cáo).</summary>
    public static readonly IReadOnlyDictionary<string, string> Expected = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["/Pages/Account/ChangePassword.cshtml|OnGet"] = Permissions.SignedIn,
        ["/Pages/Account/ChangePassword.cshtml|OnPostAsync"] = Permissions.SignedIn,
        ["/Pages/Account/Login.cshtml|OnGet"] = Permissions.Anonymous,
        ["/Pages/Account/Login.cshtml|OnPostAsync"] = Permissions.Anonymous,
        ["/Pages/Account/Logout.cshtml|OnGet"] = Permissions.SignedIn,
        ["/Pages/Account/Logout.cshtml|OnPostAsync"] = Permissions.SignedIn,
        ["/Pages/Admin/Users/Create.cshtml|OnGet"] = Permissions.UserManage,
        ["/Pages/Admin/Users/Create.cshtml|OnPostAsync"] = Permissions.UserManage,
        ["/Pages/Admin/Users/Edit.cshtml|OnGetAsync"] = Permissions.UserManage,
        ["/Pages/Admin/Users/Edit.cshtml|OnPostResetPasswordAsync"] = Permissions.UserManage,
        ["/Pages/Admin/Users/Edit.cshtml|OnPostSaveAsync"] = Permissions.UserManage,
        ["/Pages/Admin/Users/Edit.cshtml|OnPostSetActiveAsync"] = Permissions.UserManage,
        ["/Pages/Admin/Users/Edit.cshtml|OnPostUnlockAsync"] = Permissions.UserManage,
        ["/Pages/Admin/Users/Index.cshtml|OnGetAsync"] = Permissions.UserManage,
        // TASK-035
        ["/Pages/Audit/Index.cshtml|OnGetAsync"] = Permissions.AuditRead,
        ["/Pages/ARR/Import.cshtml|OnGetAsync"] = Permissions.WorksheetImport,
        ["/Pages/ARR/Import.cshtml|OnPostConfirmAsync"] = Permissions.WorksheetImport,
        ["/Pages/ARR/Import.cshtml|OnPostPreviewAsync"] = Permissions.WorksheetImport,
        ["/Pages/ARR/Index.cshtml|class"] = Permissions.StudyRead,
        ["/Pages/ARR/Results.cshtml|OnGetAsync"] = Permissions.StudyRead,
        ["/Pages/ARR/Worksheet.cshtml|OnGetAsync"] = Permissions.StudyRead,
        ["/Pages/ARR/Worksheet.cshtml|OnGetDownloadAsync"] = Permissions.WorksheetExport,
        ["/Pages/ARR/Worksheet.cshtml|OnPostAnalyzeAsync"] = Permissions.AnalysisRun,
        ["/Pages/ARR/Worksheet.cshtml|OnPostAsync"] = Permissions.WorksheetEdit,
        ["/Pages/Dashboard/Index.cshtml|OnGetAsync"] = Permissions.StudyRead,
        ["/Pages/Error.cshtml|OnGet"] = Permissions.Anonymous,
        ["/Pages/GRR/History.cshtml|OnGetAsync"] = Permissions.StudyRead,
        ["/Pages/GRR/Index.cshtml|class"] = Permissions.StudyRead,
        ["/Pages/GRR/Results.cshtml|OnGetAsync"] = Permissions.StudyRead,
        // TASK-044 (SPEC-QR-PRINT v1.1 §2): đề nghị/rút = analysis.run; phê duyệt/từ chối = result.approve.
        ["/Pages/GRR/Results.cshtml|OnPostQrApproveAsync"] = Permissions.ResultApprove,
        ["/Pages/GRR/Results.cshtml|OnPostQrRejectAsync"] = Permissions.ResultApprove,
        // TASK-046: in lại = qr.print; thu hồi tem/phê duyệt = qr.revoke.
        ["/Pages/GRR/Results.cshtml|OnPostQrReprintAsync"] = Permissions.QrPrint,
        ["/Pages/GRR/Results.cshtml|OnPostQrRequestAsync"] = Permissions.AnalysisRun,
        ["/Pages/GRR/Results.cshtml|OnPostQrRevokeApprovalAsync"] = Permissions.QrRevoke,
        ["/Pages/GRR/Results.cshtml|OnPostQrRevokeLabelAsync"] = Permissions.QrRevoke,
        ["/Pages/GRR/Results.cshtml|OnPostQrWithdrawAsync"] = Permissions.AnalysisRun,
        ["/Pages/GRR/Worksheet.cshtml|OnGetAsync"] = Permissions.StudyRead,
        ["/Pages/GRR/Worksheet.cshtml|OnGetExportAsync"] = Permissions.WorksheetExport,
        ["/Pages/GRR/Worksheet.cshtml|OnGetTemplateAsync"] = Permissions.WorksheetExport,
        ["/Pages/GRR/Worksheet.cshtml|OnPostAnalyzeAsync"] = Permissions.AnalysisRun,
        ["/Pages/GRR/Worksheet.cshtml|OnPostConfirmAsync"] = Permissions.WorksheetImport,
        ["/Pages/GRR/Worksheet.cshtml|OnPostPreviewAsync"] = Permissions.WorksheetImport,
        ["/Pages/GRR/Worksheet.cshtml|OnPostSaveAsync"] = Permissions.WorksheetEdit,
        ["/Pages/GRR/Worksheet.cshtml|OnPostValidateAsync"] = Permissions.WorksheetEdit,
        // TASK-045 (SPEC-QR-PRINT v1.1 §2, §3.4): mở/tải tem.
        ["/Pages/Labels/Label.cshtml|OnGetAsync"] = Permissions.QrPrint,
        ["/Pages/Labels/Label.cshtml|OnPostOpenAsync"] = Permissions.QrPrint,
        ["/Pages/Labels/Label.cshtml|OnPostPdfA4Async"] = Permissions.QrPrint,
        ["/Pages/Labels/Label.cshtml|OnPostPdfLabelAsync"] = Permissions.QrPrint,
        // TASK-046: tra cứu tem, mọi vai trò.
        ["/Pages/Labels/Lookup.cshtml|OnGetAsync"] = Permissions.StudyRead,
        ["/Pages/Index.cshtml|OnGet"] = Permissions.SignedIn, // trang gốc chuyển hướng theo quyền
        ["/Pages/Reports/Download.cshtml|OnGetAsync"] = Permissions.ReportExport,
        ["/Pages/Reports/Index.cshtml|OnGetAsync"] = Permissions.StudyRead,
        ["/Pages/Reports/Preview.cshtml|OnGetAsync"] = Permissions.StudyRead,
        ["/Pages/Reports/Preview.cshtml|OnPostExportAsync"] = Permissions.ReportExport,
        ["/Pages/StatusCode.cshtml|class"] = Permissions.Anonymous,
        ["/Pages/Studies/Create.cshtml|OnGet"] = Permissions.StudyCreate,
        ["/Pages/Studies/Create.cshtml|OnPostAsync"] = Permissions.StudyCreate,
        ["/Pages/Studies/Details.cshtml|OnGetAsync"] = Permissions.StudyRead,
        ["/Pages/Studies/Edit.cshtml|OnGetAsync"] = Permissions.StudyEdit,
        ["/Pages/Studies/Edit.cshtml|OnPostAsync"] = Permissions.StudyEdit,
        ["/Pages/Studies/Index.cshtml|OnGetAsync"] = Permissions.StudyRead,
        ["/Pages/Studies/Index.cshtml|OnPostArchiveAsync"] = Permissions.StudyArchive,
        ["/Pages/Studies/Index.cshtml|OnPostDuplicateAsync"] = Permissions.StudyCreate,
    };

    [Fact]
    public void DeclaredPermissions_MatchExpectedTable()
    {
        var actual = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (page, type) in WebPages())
        {
            foreach (var handler in Handlers(type))
                actual[$"{page}|{handler.Name}"] = string.Join("|", handler.GetCustomAttribute<RequirePermissionAttribute>()?.Permissions ?? ["(thiếu)"]);
            if (type.GetCustomAttribute<RequirePermissionAttribute>() is { } classLevel) actual[$"{page}|class"] = string.Join("|", classLevel.Permissions);
        }
        Assert.Equal(Expected.OrderBy(p => p.Key, StringComparer.Ordinal), actual.OrderBy(p => p.Key, StringComparer.Ordinal));
    }

    /// <summary>
    /// Đột biến: thêm một handler không khai báo quyền, một trang không có GET và không khai báo cấp lớp, một trang ẩn danh ngoài danh sách →
    /// bộ quét phải báo (tức là test <see cref="EveryHandlerOfEveryCompiledPage_DeclaresPermission"/> sẽ FAIL).
    /// </summary>
    [Fact]
    public void Scanner_DetectsUndeclaredHandler_UndeclaredPage_AndStrayAnonymous()
    {
        var violations = Violations([
            ("/Pages/Mutant/Undeclared.cshtml", typeof(UndeclaredHandlerModel)),
            ("/Pages/Mutant/NoGet.cshtml", typeof(NoGetModel)),
            ("/Pages/Mutant/Anonymous.cshtml", typeof(StrayAnonymousModel)),
            ("/Pages/Account/Login.cshtml", typeof(AnonymousWithoutAllowModel)),
            ("/Pages/Mutant/Ok.cshtml", typeof(DeclaredModel))
        ]);
        Assert.Contains("/Pages/Mutant/Undeclared.cshtml: handler OnPostDeleteAsync không khai báo quyền", violations);
        Assert.Contains("/Pages/Mutant/NoGet.cshtml: không có handler GET và không khai báo quyền cấp lớp", violations);
        Assert.Contains("/Pages/Mutant/Anonymous.cshtml: khai báo ẩn danh nhưng không nằm trong danh sách trang ẩn danh", violations);
        Assert.Contains("/Pages/Mutant/Anonymous.cshtml: có [AllowAnonymous] nhưng không nằm trong danh sách trang ẩn danh", violations);
        Assert.Contains("/Pages/Account/Login.cshtml: khai báo ẩn danh nhưng thiếu [AllowAnonymous]", violations);
        Assert.Equal(5, violations.Count);
    }

    [Fact]
    public void RequirePermission_RejectsUnknownOrEmptyPermission()
    {
        Assert.Throws<ArgumentException>(() => new RequirePermissionAttribute());
        Assert.Throws<ArgumentException>(() => new RequirePermissionAttribute("study.delete"));
        Assert.Equal([Permissions.StudyRead, Permissions.SignedIn], new RequirePermissionAttribute(Permissions.StudyRead, Permissions.SignedIn).Permissions);
    }

    public sealed class UndeclaredHandlerModel : PageModel
    {
        [RequirePermission(Permissions.StudyRead)] public void OnGet() { }
        public Task OnPostDeleteAsync() => Task.CompletedTask;
    }

    public sealed class NoGetModel : PageModel
    {
        [RequirePermission(Permissions.StudyEdit)] public void OnPost() { }
    }

    [AllowAnonymous]
    public sealed class StrayAnonymousModel : PageModel
    {
        [RequirePermission(Permissions.Anonymous)] public void OnGet() { }
    }

    public sealed class AnonymousWithoutAllowModel : PageModel
    {
        [RequirePermission(Permissions.Anonymous)] public void OnGet() { }
    }

    public sealed class DeclaredModel : PageModel
    {
        [RequirePermission(Permissions.StudyRead)] public void OnGet() { }
        [RequirePermission(Permissions.WorksheetEdit)] public void OnPostSave() { }
    }
}

/// <summary>TASK-034 (ADR-002 §4.2, §4.3): ma trận vai trò → quyền cố định trong mã, đúng bảng ADR (viết thẳng).</summary>
public sealed class RolePermissionMatrixTests
{
    // Thứ tự cột: Admin, MsaEngineer, DataEntry, Approver, Viewer (ADR-002 §4.3, PO-A3: Viewer không xuất).
    public static readonly IReadOnlyDictionary<string, string> AdrTable = new Dictionary<string, string>
    {
        [Permissions.StudyRead] = "11111",
        [Permissions.StudyCreate] = "01000",
        [Permissions.StudyEdit] = "01000",
        [Permissions.StudyArchive] = "01000",
        [Permissions.WorksheetEdit] = "01100",
        [Permissions.WorksheetImport] = "01100",
        [Permissions.WorksheetExport] = "01110",
        [Permissions.AnalysisRun] = "01000",
        [Permissions.ReportExport] = "01010",
        [Permissions.ResultApprove] = "00010",
        [Permissions.QrPrint] = "01010",
        // TASK-043 (SPEC-QR-PRINT v1.1 §2): quyền mới thu hồi tem/phê duyệt, chỉ Approver.
        [Permissions.QrRevoke] = "00010",
        [Permissions.UserManage] = "10000",
        [Permissions.AuditRead] = "10010",
    };

    private static readonly string[] Columns = [Roles.Admin, Roles.MsaEngineer, Roles.DataEntry, Roles.Approver, Roles.Viewer];

    [Fact]
    public void RolePermissions_EqualAdr002Table()
    {
        Assert.Equal(AdrTable.Keys.Order(), Permissions.All.Order());
        foreach (var (permission, row) in AdrTable)
            for (var i = 0; i < Columns.Length; i++)
                Assert.True(RolePermissions.Of(Columns[i]).Contains(permission) == (row[i] == '1'), $"{Columns[i]} × {permission}: mong đợi {row[i]}");
        Assert.Equal(Columns, Roles.All);
    }

    [Fact]
    public void MultipleRoles_AreUnion_AndPseudoPermissionsNeverGranted()
    {
        Assert.True(RolePermissions.Grants([Roles.Viewer, Roles.Approver], Permissions.ReportExport));
        Assert.False(RolePermissions.Grants([Roles.Viewer, Roles.DataEntry], Permissions.AnalysisRun));
        Assert.False(RolePermissions.Grants([Roles.Admin], Permissions.StudyCreate)); // tách nhiệm
        Assert.False(RolePermissions.Grants(["KhongTonTai"], Permissions.StudyRead));
        foreach (var role in Roles.All)
        {
            Assert.DoesNotContain(Permissions.SignedIn, RolePermissions.Of(role));
            Assert.DoesNotContain(Permissions.Anonymous, RolePermissions.Of(role));
            Assert.False(string.IsNullOrWhiteSpace(Roles.DisplayName(role)) || Roles.DisplayName(role) == role);
        }
        Assert.Equal([Roles.MsaEngineer, Roles.Approver], RolePermissions.RolesWith(Permissions.ReportExport));
    }
}
