using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Core.Security;
using MSA.Analyzer.Infrastructure.Auditing;

namespace MSA.Analyzer.Tests.Task035;

/// <summary>TASK-035: dựng <see cref="AuditTrail"/>/<see cref="AuditLog"/> cho test PageModel/Infrastructure trong tiến trình.</summary>
public static class TestAudit
{
    public sealed class FixedRequest(string? ip = "10.0.0.35", string? correlationId = "test-correlation") : IAuditRequestContext
    {
        public string? ClientIp { get; } = ip;
        public string? CorrelationId { get; } = correlationId;
    }

    public static AuditTrail Trail(ICurrentUser user, TimeProvider? clock = null) =>
        new(user, new FixedRequest(), clock ?? TimeProvider.System);

    public static AuditTrail Trail(string userId, string? userName = null) => Trail(new Task034.TestCurrentUser(userId, userName ?? userId));

    /// <summary>
    /// <see cref="AuditLog"/> cho PageModel mà handler được kiểm không ghi sự kiện ngoài giao dịch (Preview, Save, Analyze).
    /// Gọi ghi thật thì ném (không có DbContext đăng ký), để lộ nếu test vô tình đi qua đường ghi.
    /// </summary>
    public static AuditLog UnusedLog(ICurrentUser? user = null) =>
        new(new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            Trail(user ?? new Task034.TestCurrentUser("u-test")), new AuditFailureThrottle(TimeProvider.System), NullLogger<AuditLog>.Instance);
}
