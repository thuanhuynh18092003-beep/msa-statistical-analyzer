using MSA.Analyzer.Core.Security;

namespace MSA.Analyzer.Web.Pages.Admin.Users;

/// <summary>Chọn vai trò trên biểu mẫu tài khoản (checkbox theo mã vai trò, ADR-002 §4.2).</summary>
public static class RoleChoices
{
    public static IReadOnlyList<(string Code, string Name, string Description)> All { get; } =
        Roles.All.Select(r => (r, Roles.DisplayName(r), Roles.Description(r))).ToArray();
}
