using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;

namespace MSA.Analyzer.Infrastructure.Qr;

/// <summary>
/// TASK-046 (SPEC-QR-PRINT v1.1 §5, §6): mọi tem của một run kèm thu hồi, quan hệ thay thế và số lần mở/tải, đọc trong giao dịch đọc của nơi gọi. Dùng
/// chung cho khối "Tem QR" và trang tra cứu, để hai nơi không tính trạng thái khác nhau.
/// </summary>
internal sealed record QrLabelHistory(IReadOnlyList<Label> Labels, IReadOnlyDictionary<Guid, LabelRevocation> Revocations,
    IReadOnlyDictionary<Guid, QrRenderSummary> Renders)
{
    /// <param name="db">Ngữ cảnh đang ở trong giao dịch đọc.</param>
    /// <param name="labels">Tem của đúng một run.</param>
    /// <param name="ct">Hủy.</param>
    public static async Task<QrLabelHistory> LoadAsync(AnalyzerDbContext db, IQueryable<Label> labels, CancellationToken ct)
    {
        var rows = await labels.AsNoTracking().OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.DisplayNumber).ToListAsync(ct);
        var ids = rows.Select(x => x.Id).ToList();
        var revocations = await db.LabelRevocations.AsNoTracking().Where(x => ids.Contains(x.LabelId)).ToDictionaryAsync(x => x.LabelId, ct);
        // Tối đa ba dòng mỗi tem (theo dạng), không tải từng lần mở.
        var renders = await db.LabelRenderEvents.AsNoTracking().Where(x => ids.Contains(x.LabelId)).GroupBy(x => new { x.LabelId, x.Format })
            .Select(g => new { g.Key.LabelId, g.Key.Format, Count = g.Count(), Last = g.Max(x => x.RenderedAtUtc) }).ToListAsync(ct);
        return new(rows, revocations, renders.GroupBy(x => x.LabelId).ToDictionary(g => g.Key, g =>
        {
            var last = g.MaxBy(x => x.Last)!;
            return new QrRenderSummary(g.Sum(x => x.Count), last.Last, last.Format);
        }));
    }

    /// <summary>Tem thay thế trực tiếp (null khi chưa bị thay thế).</summary>
    public Label? SuccessorOf(Guid labelId) => Labels.FirstOrDefault(x => x.SupersedesLabelId == labelId);

    public IEnumerable<QrLabelSummary> Summaries() => Labels.Select(x =>
    {
        var revocation = Revocations.GetValueOrDefault(x.Id);
        var successor = SuccessorOf(x.Id);
        return new QrLabelSummary(x.Id, x.DisplayNumber, x.ResultText, x.CreatedAtUtc, revocation is not null, successor is not null)
        {
            Renders = Renders.GetValueOrDefault(x.Id, QrRenderSummary.None), SupersededBy = successor?.DisplayNumber,
            RevocationReason = revocation?.Reason, RevokedAtUtc = revocation?.RevokedAtUtc
        };
    });
}
