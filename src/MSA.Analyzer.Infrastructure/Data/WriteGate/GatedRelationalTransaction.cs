using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;

namespace MSA.Analyzer.Infrastructure.Data.WriteGate;

/// <summary>
/// ADR-003 §4.5.3(2) "giao dịch bị dispose mà chưa commit": EF không có sự kiện interceptor cho việc dispose giao dịch
/// (<c>return</c> sớm, ngoại lệ, hủy request trong <c>await using var transaction</c>). Giao dịch EF được tạo qua factory này
/// nhả cổng sau khi giao dịch SQLite đã rollback trong <see cref="Dispose"/>/<see cref="DisposeAsync"/>.
/// Nhả lặp (đã nhả ở commit/rollback) là vô hại.
/// </summary>
internal sealed class GatedRelationalTransactionFactory(RelationalTransactionFactoryDependencies dependencies)
    : RelationalTransactionFactory(dependencies)
{
    public override RelationalTransaction Create(IRelationalConnection connection, DbTransaction transaction, Guid transactionId,
        IDiagnosticsLogger<DbLoggerCategory.Database.Transaction> logger, bool transactionOwned) =>
        new GatedRelationalTransaction(connection, transaction, transactionId, logger, transactionOwned, Dependencies.SqlGenerationHelper);
}

internal sealed class GatedRelationalTransaction(IRelationalConnection connection, DbTransaction transaction, Guid transactionId,
    IDiagnosticsLogger<DbLoggerCategory.Database.Transaction> logger, bool transactionOwned, ISqlGenerationHelper sqlGenerationHelper)
    : RelationalTransaction(connection, transaction, transactionId, logger, transactionOwned, sqlGenerationHelper)
{
    private readonly DbTransaction dbTransaction = transaction;

    public override void Dispose()
    {
        try { base.Dispose(); }
        finally { WriteGateLeases.ReleaseTransaction(dbTransaction, "dispose"); }
    }

    public override async ValueTask DisposeAsync()
    {
        try { await base.DisposeAsync().ConfigureAwait(false); }
        finally { WriteGateLeases.ReleaseTransaction(dbTransaction, "dispose"); }
    }
}
