using MSA.Analyzer.Tests.Hosting;
using MSA.Analyzer.Web.Pages.GRR;

namespace MSA.Analyzer.Tests.GRR;

/// <summary>SP-12 (DEV-FIX-027B): bộ đệm xem trước GR&amp;R có giới hạn.</summary>
public sealed class GrrImportStoreTests
{
    private static GrrPendingImport Import(Guid study, int bytes) => new(study, Guid.NewGuid(), "a.csv", new byte[bytes]);

    [Fact]
    public void AddGetRemove_KeepsPreviewForSameStudyOnly()
    {
        var store = new GrrImportStore(new ManualTimeProvider(DateTimeOffset.UnixEpoch));
        var study = Guid.NewGuid();
        var import = Import(study, 10);
        var key = store.Add(import);
        Assert.Same(import, store.Get(key, study));
        Assert.Same(import, store.Get(key, study)); // Get không loại mục
        Assert.Null(store.Get(key, Guid.NewGuid()));
        Assert.Null(store.Get("khong-co", study));
        Assert.Null(store.Get(null, study));
        store.Remove(key);
        Assert.Null(store.Get(key, study));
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
        Assert.NotNull(store.Get(key, study));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(store.Get(key, study));
        Assert.Equal((0, 0L), (store.Count, store.TotalBytes));
    }

    [Fact]
    public void TotalBytes_IsBounded_OldestEvictedFirst()
    {
        var store = new GrrImportStore(new ManualTimeProvider(DateTimeOffset.UnixEpoch));
        var study = Guid.NewGuid();
        const int size = 2_000_000; // tệp GR&R lớn nhất
        var keys = Enumerable.Range(0, 40).Select(_ => store.Add(Import(study, size))).ToList();
        var capacity = (int)(GrrImportStore.MaxTotalBytes / size);
        Assert.Equal(capacity, store.Count);
        Assert.True(store.TotalBytes <= GrrImportStore.MaxTotalBytes);
        Assert.All(keys.Take(40 - capacity), k => Assert.Null(store.Get(k, study)));
        Assert.All(keys.Skip(40 - capacity), k => Assert.NotNull(store.Get(k, study)));
    }

    [Fact]
    public void EntryCount_IsBounded()
    {
        var store = new GrrImportStore(new ManualTimeProvider(DateTimeOffset.UnixEpoch));
        var study = Guid.NewGuid();
        var keys = Enumerable.Range(0, GrrImportStore.MaxEntries + 5).Select(_ => store.Add(Import(study, 1))).ToList();
        Assert.Equal(GrrImportStore.MaxEntries, store.Count);
        Assert.Null(store.Get(keys[4], study));
        Assert.NotNull(store.Get(keys[5], study));
        Assert.Equal(GrrImportStore.MaxEntries, store.TotalBytes);
    }

    [Fact]
    public void ImportLargerThanWholeCache_IsRejected()
    {
        var store = new GrrImportStore(TimeProvider.System);
        Assert.Throws<ArgumentException>(() => store.Add(Import(Guid.NewGuid(), (int)GrrImportStore.MaxTotalBytes + 1)));
        Assert.Equal(0, store.Count);
    }
}
