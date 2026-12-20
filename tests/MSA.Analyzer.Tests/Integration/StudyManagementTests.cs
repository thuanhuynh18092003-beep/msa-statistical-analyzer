using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Tests.Integration;

public sealed class StudyManagementTests
{
    [Fact]
    public async Task CreateStudy_PersistsConfiguration_AndUpdatesDashboard()
    {
        await using var fixture = await DatabaseFixture.CreateAsync();
        var studyService = new StudyService(fixture.Context);
        var dashboardService = new DashboardService(fixture.Context);

        var id = await studyService.CreateAsync(CreateRequest("GRR-REF-001"));
        var saved = await studyService.GetAsync(id);
        var dashboard = await dashboardService.GetSnapshotAsync();

        Assert.NotNull(saved);
        Assert.Equal(10, saved.NumberOfParts);
        Assert.Equal("MODEL-A01", saved.ModelCode);
        Assert.Equal("OP-010", saved.ProcessCode);
        Assert.Equal("Kiểm tra kích thước", saved.ProcessName);
        Assert.Equal(3, saved.NumberOfAppraisers);
        Assert.Equal(3, saved.NumberOfTrials);
        Assert.Equal(StudyStatus.Draft, saved.Status);
        Assert.Equal(1, dashboard.TotalStudies);
        Assert.Equal(1, dashboard.GrrStudies);
        Assert.Equal(0, dashboard.GeneratedReports);
    }

    [Theory]
    [InlineData(StudyType.Grr)]
    [InlineData(StudyType.Arr)]
    public async Task CreateStudy_WithoutLegacyCodeAndName_PersistsVisibleFields(StudyType type)
    {
        await using var fixture = await DatabaseFixture.CreateAsync();
        var service = new StudyService(fixture.Context);
        var request = CreateRequest("LEGACY-UNUSED");
        request.Code = null;
        request.Name = null;
        request.Type = type;
        if (type == StudyType.Arr)
        {
            request.MeasurementUnit = null;
            request.AnalysisMethod = AnalysisMethodCatalog.AttributeAgreement;
        }
        var id = await service.CreateAsync(request);
        var saved = await service.GetAsync(id);
        Assert.NotNull(saved);
        Assert.StartsWith("ST-", saved.Code);
        Assert.Equal("MODEL-A01", saved.ModelCode);
        Assert.Equal("OP-010", saved.ProcessCode);
        Assert.Equal("Kiểm tra kích thước", saved.ProcessName);
        Assert.Equal(10, saved.NumberOfParts);
    }

    [Fact]
    public async Task DuplicateStudy_CreatesIndependentDraftWithUniqueCode()
    {
        await using var fixture = await DatabaseFixture.CreateAsync();
        var service = new StudyService(fixture.Context);
        var originalId = await service.CreateAsync(CreateRequest("GRR-REF-002"));

        var duplicateId = await service.DuplicateAsync(originalId);
        var original = await service.GetAsync(originalId);
        var duplicate = await service.GetAsync(duplicateId);

        Assert.NotNull(original);
        Assert.NotNull(duplicate);
        Assert.NotEqual(original.Code, duplicate.Code);
        Assert.Equal(StudyStatus.Draft, duplicate.Status);
        Assert.Equal(original.NumberOfParts, duplicate.NumberOfParts);
    }

    [Fact]
    public async Task CreateStudy_RejectsDuplicateCodeCaseInsensitively()
    {
        await using var fixture = await DatabaseFixture.CreateAsync();
        var service = new StudyService(fixture.Context);
        await service.CreateAsync(CreateRequest("GRR-REF-003"));

        var exception = await Assert.ThrowsAsync<StudyOperationException>(
            () => service.CreateAsync(CreateRequest("grr-ref-003")));

        Assert.Contains("đã tồn tại", exception.Message);
    }

    [Theory]
    [InlineData(StudyType.Grr, "UNSUPPORTED METHOD")]
    [InlineData(StudyType.Grr, "")]
    [InlineData(StudyType.Grr, "Phân tích độ đồng thuận thuộc tính")]
    [InlineData(StudyType.Arr, "ANOVA chéo cân bằng")]
    public async Task CreateStudy_RejectsUnsupportedOrMismatchedMethod(StudyType type, string method)
    {
        await using var fixture = await DatabaseFixture.CreateAsync();
        var request = CreateRequest("INVALID-METHOD");
        request.Type = type;
        request.AnalysisMethod = method;
        await Assert.ThrowsAsync<StudyOperationException>(() => new StudyService(fixture.Context).CreateAsync(request));
        Assert.Empty(await fixture.Context.AnalysisStudies.ToListAsync());
    }

    [Fact]
    public async Task EditLegacyStudy_RepairsUnsupportedMethodWithoutChangingMeasurements()
    {
        await using var fixture = await DatabaseFixture.CreateAsync();
        var service = new StudyService(fixture.Context);
        var id = await service.CreateAsync(CreateRequest("LEGACY-METHOD"));
        await fixture.Context.ExecuteSqlInterpolatedInWriteTransactionAsync($"UPDATE StudyConfigurations SET AnalysisMethod = {"UNSUPPORTED METHOD"} WHERE StudyId = {id}");
        fixture.Context.ChangeTracker.Clear();
        var legacy = await service.GetAsync(id);
        Assert.Equal("UNSUPPORTED METHOD", legacy!.AnalysisMethod);
        var request = CreateRequest("LEGACY-METHOD");
        request.AnalysisMethod = AnalysisMethodCatalog.BalancedCrossedAnova;
        await service.UpdateAsync(id, request, legacy.ConcurrencyToken);
        Assert.Equal(AnalysisMethodCatalog.BalancedCrossedAnova, (await service.GetAsync(id))!.AnalysisMethod);
    }

    private static StudySaveRequest CreateRequest(string code) => new()
    {
        Code = code,
        Name = "Verified reference fixture",
        ModelCode = "MODEL-A01",
        ProcessCode = "OP-010",
        ProcessName = "Kiểm tra kích thước",
        Type = StudyType.Grr,
        NumberOfParts = 10,
        NumberOfAppraisers = 3,
        NumberOfTrials = 3,
        MeasurementUnit = "mm",
        AnalysisMethod = "Balanced Crossed ANOVA",
        LowerSpecificationLimit = 9.5m,
        UpperSpecificationLimit = 10.5m
    };

    private sealed class DatabaseFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        public AnalyzerDbContext Context { get; }

        private DatabaseFixture(SqliteConnection connection, AnalyzerDbContext context)
        {
            _connection = connection;
            Context = context;
        }

        public static async Task<DatabaseFixture> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<AnalyzerDbContext>()
                .UseSqlite(connection)
                .Options;
            var context = new AnalyzerDbContext(options);
            await context.Database.EnsureCreatedAsync();
            return new DatabaseFixture(connection, context);
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}
