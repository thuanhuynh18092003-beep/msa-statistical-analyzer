using MSA.Analyzer.Core.Security;

namespace MSA.Analyzer.Tests.DevFix085;

/// <summary>DEV-FIX-085: mô tả vai trò Kỹ sư MSA nêu đúng việc tem QR mà quyền của vai trò cho phép; quyền không đổi.</summary>
public sealed class DevFix085RoleTests
{
    [Fact]
    public void EngineerRole_DescriptionMatchesQrPermissions()
    {
        Assert.Contains("đề nghị phê duyệt tem QR, in và in lại tem", Roles.Description(Roles.MsaEngineer), StringComparison.Ordinal);
        var permissions = RolePermissions.Of(Roles.MsaEngineer);
        Assert.Equal((true, false, false), (permissions.Contains(Permissions.QrPrint), permissions.Contains(Permissions.ResultApprove), permissions.Contains(Permissions.QrRevoke)));
    }
}
