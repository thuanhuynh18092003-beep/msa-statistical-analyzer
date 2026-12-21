using MSA.Analyzer.Tests.Hosting;
using MSA.Analyzer.Web.Pages.GRR;

namespace MSA.Analyzer.Tests.GRR;

/// <summary>
/// SP-12 (DEV-FIX-027B): bộ đệm xem trước GR&amp;R có giới hạn.
/// TASK-034: bản xem trước gắn với người tải lên; các test giới hạn tổng dùng nhiều người để hạn mức mỗi người (4) không can thiệp.
/// </summary>
public sealed class GrrImportStoreTests
{
    private const string User = "user-a";

    private static GrrPendingImport Import(Guid study, int bytes, string user = User) =>
        new(study, Guid.NewGuid(), "a.csv", new byte[bytes], user);

    [Fact]
    public void AddGetRemove_KeepsPreviewForSameStudyOnly()
    {
        var store = new GrrImportStore(new ManualTimeProvider(DateTimeOffset.UnixEpoch));
        var study = Guid.NewGuid();
        var import = Import(study, 10);
        var key = store.Add(import);
        Assert.Same(import, store.Get(key, study, User));
        Assert.Same(import, store.Get(key, study, User)); // Get không loại mục
        Assert.Null(store.Get(key, Guid.NewGuid(), User));
        Assert.Null(store.Get("khong-co", study, User));
        Assert.Null(store.Get(null, study, User));
        store.Remove(key);
        Assert.Null(store.Get(key, study, User));
        Assert.Equal((0, 0L), (store.Count, store.TotalBytes));
    }

    [Fact]
    public void Entries_ExpireAfterLifetime()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var store = new GrrImportStore(clock);
        var study = Guid.NewGuid();
        var key = store.Add(Import(study, 100));
        clock.Advance(GrrImportStore.Lifetime - TimeSpan.FromSeconds(1));
        Assert.NotNull(store.Get(key, study, User));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(store.Get(key, study, User));
        Assert.Equal((0, 0L), (store.Count, store.TotalBytes));
    }

    [Fact]
    public void TotalBytes_IsBounded_OldestEvictedFirst()
    {
        var store = new GrrImportStore(new ManualTimeProvider(DateTimeOffset.UnixEpoch));
        var study = Guid.NewGuid();
        const int size = 2_000_000; // tệp GR&R lớn nhất
        var keys = Enumerable.Range(0, 40).Select(i => store.Add(Import(study, size, "u" + i))).ToList();
        var capacity = (int)(GrrImportStore.MaxTotalBytes / size);
        Assert.Equal(capacity, store.Count);
        Assert.True(store.TotalBytes <= GrrImportStore.MaxTotalBytes);
        Assert.All(Enumerable.Range(0, 40 - capacity), i => Assert.Null(store.Get(keys[i], study, "u" + i)));
        Assert.All(Enumerable.Range(40 - capacity, capacity), i => Assert.NotNull(store.Get(keys[i], study, "u" + i)));
    }

    [Fact]
    public void EntryCount_IsBounded()
    {
        var store = new GrrImportStore(new ManualTimeProvider(DateTimeOffset.UnixEpoch));
        var study = Guid.NewGuid();
        var keys = Enumerable.Range(0, GrrImportStore.MaxEntries + 5).Select(i => store.Add(Import(study, 1, "u" + i))).ToList();
        Assert.Equal(GrrImportStore.MaxEntries, store.Count);
        Assert.Null(store.Get(keys[4], study, "u4"));
        Assert.NotNull(store.Get(keys[5], study, "u5"));
        Assert.Equal(GrrImportStore.MaxEntries, store.TotalBytes);
    }

    [Fact]
    public void ImportLargerThanWholeCache_IsRejected()
    {
        var store = new GrrImportStore(TimeProvider.System);
        Assert.Throws<ArgumentException>(() => store.Add(Import(Guid.NewGuid(), (int)GrrImportStore.MaxTotalBytes + 1)));
        Assert.Equal(0, store.Count);
    }

    /// <summary>TASK-034 (ADR-002 §4.7): người B không lấy được bản xem trước của người A, kể cả khi biết khóa và Study.</summary>
    [Fact]
    public void Preview_IsBoundToUploader()
    {
        var store = new GrrImportStore(new ManualTimeProvider(DateTimeOffset.UnixEpoch));
        var study = Guid.NewGuid();
        var import = Import(study, 10, "nguoi-a");
        var key = store.Add(import);
        Assert.Null(store.Get(key, study, "nguoi-b"));
        Assert.Null(store.Get(key, study, null));
        Assert.Null(store.Get(key, study, ""));
        Assert.Null(store.Get(key, study, "NGUOI-A")); // so khớp phân biệt hoa thường (Id người dùng)
        Assert.Same(import, store.Get(key, study, "nguoi-a"));
        Assert.Throws<ArgumentException>(() => store.Add(Import(study, 1, "")));
    }

    /// <summary>
    /// TASK-034 (ADR-002 §4.7): mỗi người tối đa 4 bản; bản thứ 5 loại bản cũ nhất của chính người đó, bản của người khác giữ nguyên
    /// (dù người A xem trước liên tục).
    /// </summary>
    [Fact]
    public void PerUserQuota_EvictsOwnOldest_NotOtherUsers()
    {
        var store = new GrrImportStore(new ManualTimeProvider(DateTimeOffset.UnixEpoch));
        var study = Guid.NewGuid();
        var other = store.Add(Import(study, 10, "nguoi-b"));
        var mine = Enumerable.Range(0, 20).Select(_ => store.Add(Import(study, 10, "nguoi-a"))).ToList();
        Assert.Equal(GrrImportStore.MaxEntriesPerUser, store.CountFor("nguoi-a"));
        Assert.Equal(1, store.CountFor("nguoi-b"));
        Assert.Equal(GrrImportStore.MaxEntriesPerUser + 1, store.Count);
        Assert.NotNull(store.Get(other, study, "nguoi-b"));
        Assert.All(mine.Take(20 - GrrImportStore.MaxEntriesPerUser), k => Assert.Null(store.Get(k, study, "nguoi-a")));
        Assert.All(mine.Skip(20 - GrrImportStore.MaxEntriesPerUser), k => Assert.NotNull(store.Get(k, study, "nguoi-a")));
        Assert.Equal(10L * (GrrImportStore.MaxEntriesPerUser + 1), store.TotalBytes);
    }
}
