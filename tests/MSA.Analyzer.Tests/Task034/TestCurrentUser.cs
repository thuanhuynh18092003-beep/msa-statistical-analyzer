using MSA.Analyzer.Core.Security;

namespace MSA.Analyzer.Tests.Task034;

/// <summary>Người dùng hiện hành cố định cho test PageModel/Infrastructure trong tiến trình (TASK-034).</summary>
public sealed class TestCurrentUser(string? userId, string? userName = null) : ICurrentUser
{
    public string? UserId { get; } = userId;
    public string? UserName { get; } = userName ?? userId;
    public string? DisplayName => UserName;
    public bool IsAuthenticated => UserId is not null;
}
