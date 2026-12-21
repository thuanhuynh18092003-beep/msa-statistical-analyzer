namespace MSA.Analyzer.Web.Pages.GRR;

/// <summary>Bản xem trước tệp nhập GR&amp;R đang chờ xác nhận. <see cref="UserId"/>: người đã tải tệp lên (TASK-034).</summary>
public sealed record GrrPendingImport(Guid StudyId, Guid Token, string FileName, byte[] Bytes, string UserId);

/// <summary>
/// SP-12: bộ đệm riêng, có giới hạn, cho bản xem trước tệp nhập GR&amp;R (thay cho <c>IMemoryCache</c> dùng chung không giới hạn).
/// <list type="bullet">
/// <item>Mỗi mục hết hạn sau <see cref="Lifetime"/> (10 phút) kể từ lúc xem trước.</item>
/// <item>Tổng dung lượng tệp giữ trong bộ đệm ≤ <see cref="MaxTotalBytes"/> (32 MiB, khoảng 16 tệp 2 MB) và ≤ <see cref="MaxEntries"/> mục.
/// Khi đầy, mục cũ nhất bị loại trước (người dùng của mục đó sẽ được yêu cầu xem trước lại).</item>
/// <item>Mục được loại khi xác nhận nhập xong (<see cref="Remove"/>).</item>
/// <item>TASK-034 (ADR-002 §4.7): khóa gắn với người tải lên — chỉ đúng người đó lấy được bản xem trước (<see cref="Get"/>), và mỗi người
/// giữ tối đa <see cref="MaxEntriesPerUser"/> bản: thêm bản thứ 5 thì bản cũ nhất <b>của chính người đó</b> bị loại trước, nên một người
/// xem trước liên tục không đẩy bản của người khác ra (trừ khi vượt giới hạn tổng).</item>
/// </list>
/// </summary>
public sealed class GrrImportStore(TimeProvider time)
{
    public const long MaxTotalBytes = 32L * 1024 * 1024;
    public const int MaxEntries = 64;
    public const int MaxEntriesPerUser = 4;
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private sealed record Entry(string Key, GrrPendingImport Import, DateTimeOffset ExpiresAt);

    private readonly Lock gate = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> entries = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> order = new(); // cũ nhất ở đầu
    private long totalBytes;

    public int Count { get { lock (gate) return entries.Count; } }
    public long TotalBytes { get { lock (gate) return totalBytes; } }

    /// <summary>Số bản xem trước còn giữ của một người.</summary>
    public int CountFor(string userId)
    {
        lock (gate) return order.Count(e => e.Import.UserId == userId);
    }

    /// <summary>Lưu bản xem trước, trả về khóa; loại mục hết hạn, rồi mục cũ nhất của cùng người nếu vượt hạn mức mỗi người,
    /// rồi mục cũ nhất nếu vượt giới hạn tổng.</summary>
    public string Add(GrrPendingImport import)
    {
        ArgumentNullException.ThrowIfNull(import);
        ArgumentException.ThrowIfNullOrEmpty(import.UserId);
        if (import.Bytes.LongLength > MaxTotalBytes)
            throw new ArgumentException("Tệp lớn hơn dung lượng bộ đệm xem trước.", nameof(import));
        var key = Guid.NewGuid().ToString("N");
        lock (gate)
        {
            var now = time.GetUtcNow();
            RemoveExpired(now);
            var own = new List<LinkedListNode<Entry>>();
            for (var node = order.First; node is not null; node = node.Next)
                if (node.Value.Import.UserId == import.UserId) own.Add(node);
            for (var i = 0; i <= own.Count - MaxEntriesPerUser; i++) RemoveNode(own[i]);
            while (order.First is { } oldest &&
                   (entries.Count >= MaxEntries || totalBytes + import.Bytes.LongLength > MaxTotalBytes))
                RemoveNode(oldest);
            var added = order.AddLast(new Entry(key, import, now + Lifetime));
            entries.Add(key, added);
            totalBytes += import.Bytes.LongLength;
        }
        return key;
    }

    /// <summary>Lấy bản xem trước còn hạn của đúng Study và đúng người tải lên; không loại khỏi bộ đệm.</summary>
    public GrrPendingImport? Get(string? key, Guid studyId, string? userId)
    {
        if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(userId)) return null;
        lock (gate)
        {
            RemoveExpired(time.GetUtcNow());
            return entries.TryGetValue(key, out var node) && node.Value.Import.StudyId == studyId &&
                string.Equals(node.Value.Import.UserId, userId, StringComparison.Ordinal) ? node.Value.Import : null;
        }
    }

    public void Remove(string? key)
    {
        if (string.IsNullOrEmpty(key)) return;
        lock (gate)
            if (entries.TryGetValue(key, out var node)) RemoveNode(node);
    }

    private void RemoveExpired(DateTimeOffset now)
    {
        // Mục được thêm theo thứ tự thời gian với cùng thời hạn, nên mục hết hạn luôn nằm ở đầu danh sách.
        while (order.First is { } oldest && oldest.Value.ExpiresAt <= now) RemoveNode(oldest);
    }

    private void RemoveNode(LinkedListNode<Entry> node)
    {
        order.Remove(node);
        entries.Remove(node.Value.Key);
        totalBytes -= node.Value.Import.Bytes.LongLength;
    }
}
