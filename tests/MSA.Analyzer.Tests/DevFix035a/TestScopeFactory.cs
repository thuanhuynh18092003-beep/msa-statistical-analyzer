using Microsoft.Extensions.DependencyInjection;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Tests.Task026;

namespace MSA.Analyzer.Tests.DevFix035a;

/// <summary>DEV-FIX-035A: phạm vi DI tối thiểu cho <c>AuditLog</c> trên CSDL test: mỗi phạm vi một <see cref="AnalyzerDbContext"/> mới.</summary>
internal sealed class TestScopeFactory(Task026Database database) : IServiceScopeFactory
{
    public IServiceScope CreateScope() => new Scope(database.Context());

    private sealed class Scope(AnalyzerDbContext db) : IServiceScope, IServiceProvider, IAsyncDisposable
    {
        public IServiceProvider ServiceProvider => this;
        public object? GetService(Type serviceType) => serviceType == typeof(AnalyzerDbContext) ? db : null;
        public void Dispose() => db.Dispose();
        public ValueTask DisposeAsync() => db.DisposeAsync();
    }
}
