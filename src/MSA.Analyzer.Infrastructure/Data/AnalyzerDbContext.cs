using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Infrastructure.Entities;

namespace MSA.Analyzer.Infrastructure.Data;

/// <summary>
/// TASK-034 (ADR-002 §5): kế thừa <see cref="IdentityDbContext{TUser, TRole, TKey}"/> trên cùng tệp CSDL thay cho DbContext riêng cho
/// Identity, để mọi lệnh ghi của Identity (đăng nhập sai, khóa, đổi mật khẩu, gán vai trò) cũng đi qua cổng ghi FIFO và bộ canh lệnh ghi
/// (ADR-003 §4.5) và nằm được trong cùng giao dịch với thao tác quản trị nhiều bước. Bảng hiện có không đổi; migration chỉ thêm bảng
/// <c>AspNet*</c> và 5 vai trò cố định.
/// </summary>
public sealed class AnalyzerDbContext : IdentityDbContext<ApplicationUser, IdentityRole, string>
{
    /// <summary>
    /// ADR-003 §4.5: mọi <see cref="AnalyzerDbContext"/> đều đi qua cổng ghi. Tạo qua DI thì dùng cấu hình đã đăng ký
    /// (<c>AddAnalyzerInfrastructure</c>); tạo trực tiếp (công cụ, kiểm thử) mà chưa gắn cổng thì <see cref="OnConfiguring"/>
    /// gắn <see cref="SqliteWriteGateSetup.Default"/>.
    /// </summary>
    public AnalyzerDbContext(DbContextOptions<AnalyzerDbContext> options) : base(options)
    {
        // SaveChanges một lệnh mặc định không mở giao dịch (WhenNeeded) và sẽ ghi ngoài cổng; khi cổng bật luôn mở giao dịch.
        if ((SqliteWriteGateSetup.OptionsIn(options) ?? SqliteWriteGateSetup.Default.Options).Enabled)
            Database.AutoTransactionBehavior = AutoTransactionBehavior.Always;
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (SqliteWriteGateSetup.OptionsIn(optionsBuilder.Options) is null)
            optionsBuilder.UseSqliteWriteGate(SqliteWriteGateSetup.Default);
    }

    /// <summary>
    /// Mở giao dịch ghi (<c>BEGIN IMMEDIATE</c> sau khi lấy cổng ghi FIFO). Phương thức không async: đánh dấu luồng logic của nơi gọi
    /// để phát hiện giao dịch ghi lồng trên DbContext khác (ADR-003 §4.5.3(1)). Mã ứng dụng dùng phương thức này thay cho
    /// <c>Database.BeginTransactionAsync</c> (dây báo tĩnh).
    /// </summary>
    public Task<IDbContextTransaction> BeginWriteTransactionAsync(CancellationToken cancellationToken = default)
    {
        WriteGateFlow.Enter();
        return Database.BeginTransactionAsync(cancellationToken);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        WriteGateFlow.Enter();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        WriteGateFlow.Enter();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public DbSet<AnalysisStudy> AnalysisStudies => Set<AnalysisStudy>();
    public DbSet<StudyConfiguration> StudyConfigurations => Set<StudyConfiguration>();
    public DbSet<ReportRecord> ReportRecords => Set<ReportRecord>();
    public DbSet<ReportRecordContent> ReportRecordContents => Set<ReportRecordContent>();
    public DbSet<GrrObservation> GrrObservations => Set<GrrObservation>();
    public DbSet<GrrAnalysisRun> GrrAnalysisRuns => Set<GrrAnalysisRun>();
    public DbSet<ArrAssessment> ArrAssessments => Set<ArrAssessment>();
    public DbSet<ArrReference> ArrReferences => Set<ArrReference>();
    public DbSet<ArrAnalysisRun> ArrAnalysisRuns => Set<ArrAnalysisRun>();
    /// <summary>TASK-035 (ADR-002 §4.6): nhật ký kiểm toán, chỉ thêm (trigger chặn UPDATE/DELETE).</summary>
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    /// <summary>Độ dài tối đa của cột định danh người dùng (bằng khóa của <c>AspNetUsers</c> theo quy ước Identity).</summary>
    public const int UserIdMaxLength = 450;

    /// <summary>
    /// Vai trò cố định (ADR-002 §4.2) gieo bằng migration (Id và ConcurrencyStamp cố định, không phụ thuộc lần khởi động).
    /// </summary>
    public static readonly IReadOnlyList<IdentityRole> SeedRoles =
    [
        Role("8a1f0c52-34d1-4b0e-9f51-7e2c1d6b0a01", Core.Security.Roles.Admin),
        Role("8a1f0c52-34d1-4b0e-9f51-7e2c1d6b0a02", Core.Security.Roles.MsaEngineer),
        Role("8a1f0c52-34d1-4b0e-9f51-7e2c1d6b0a03", Core.Security.Roles.DataEntry),
        Role("8a1f0c52-34d1-4b0e-9f51-7e2c1d6b0a04", Core.Security.Roles.Approver),
        Role("8a1f0c52-34d1-4b0e-9f51-7e2c1d6b0a05", Core.Security.Roles.Viewer)
    ];

    private static IdentityRole Role(string id, string name) =>
        new() { Id = id, Name = name, NormalizedName = name.ToUpperInvariant(), ConcurrencyStamp = id };

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<ApplicationUser>(entity =>
        {
            entity.Property(user => user.DisplayName).HasMaxLength(ApplicationUser.DisplayNameMaxLength).IsRequired();
        });
        modelBuilder.Entity<IdentityRole>().HasData(SeedRoles);
        modelBuilder.Entity<AuditEvent>(entity =>
        {
            // TASK-035 (ADR-002 §4.6): không khóa ngoài (sự kiện không bị xóa dây chuyền); chỉ mục cho bộ lọc của trang nhật ký.
            entity.HasKey(x => x.Id);
            entity.Property(x => x.UserId).HasMaxLength(UserIdMaxLength);
            entity.Property(x => x.UserName).HasMaxLength(AuditEvent.UserNameMaxLength).IsRequired();
            entity.Property(x => x.Action).HasMaxLength(Core.Auditing.AuditActions.MaxLength).IsRequired();
            entity.Property(x => x.Outcome).HasMaxLength(AuditEvent.OutcomeMaxLength).IsRequired();
            entity.Property(x => x.Details).HasMaxLength(AuditEvent.DetailsMaxBytes).IsRequired();
            entity.Property(x => x.ClientIp).HasMaxLength(AuditEvent.ClientIpMaxLength);
            entity.Property(x => x.CorrelationId).HasMaxLength(AuditEvent.CorrelationIdMaxLength).IsRequired();
            entity.HasIndex(x => x.OccurredAtUtc);
            entity.HasIndex(x => new { x.StudyId, x.OccurredAtUtc });
            entity.HasIndex(x => new { x.UserId, x.OccurredAtUtc });
            entity.HasIndex(x => new { x.Action, x.OccurredAtUtc });
        });
        modelBuilder.Entity<ArrAnalysisRun>(entity =>
        {
            entity.Property(x => x.ExecutedByUserId).HasMaxLength(UserIdMaxLength);
            entity.HasIndex(x => new { x.StudyId, x.SnapshotToken, x.AlgorithmVersion }).IsUnique();
            entity.HasOne<AnalysisStudy>().WithMany().HasForeignKey(x => x.StudyId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ArrAssessment>(entity =>
        {
            entity.HasKey(x => new { x.StudyId, x.PartId, x.AppraiserId, x.Trial });
            entity.HasOne<AnalysisStudy>().WithMany().HasForeignKey(x => x.StudyId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ArrReference>(entity =>
        {
            entity.HasKey(x => new { x.StudyId, x.PartId });
            entity.HasOne<AnalysisStudy>().WithMany().HasForeignKey(x => x.StudyId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<GrrAnalysisRun>(entity =>
        {
            entity.Property(x => x.ExecutedByUserId).HasMaxLength(UserIdMaxLength);
            entity.HasIndex(x => new { x.StudyId, x.SnapshotToken, x.AlgorithmVersion }).IsUnique();
            entity.HasOne<AnalysisStudy>().WithMany().HasForeignKey(x => x.StudyId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AnalysisStudy>(entity =>
        {
            entity.HasKey(study => study.Id);
            entity.Property(study => study.Code).HasMaxLength(40).UseCollation("NOCASE").IsRequired();
            entity.Property(study => study.Name).HasMaxLength(200).IsRequired();
            entity.Property(study => study.ModelCode).HasMaxLength(40);
            entity.Property(study => study.ProcessCode).HasMaxLength(40);
            entity.Property(study => study.ProcessName).HasMaxLength(200);
            entity.Property(study => study.Type).HasConversion<string>().HasMaxLength(10).IsRequired();
            entity.Property(study => study.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(study => study.Description).HasMaxLength(2000);
            entity.Property(study => study.ConcurrencyToken).IsConcurrencyToken();
            entity.Property(study => study.CreatedByUserId).HasMaxLength(UserIdMaxLength);
            entity.Property(study => study.UpdatedByUserId).HasMaxLength(UserIdMaxLength);
            entity.HasIndex(study => study.Code).IsUnique();
            entity.HasIndex(study => new { study.IsArchived, study.Type, study.Status });
            entity.HasIndex(study => study.CreatedAtUtc);
            entity.HasOne(study => study.Configuration)
                .WithOne(configuration => configuration.Study)
                .HasForeignKey<StudyConfiguration>(configuration => configuration.StudyId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<StudyConfiguration>(entity =>
        {
            entity.HasKey(configuration => configuration.StudyId);
            entity.Property(configuration => configuration.MeasurementUnit).HasMaxLength(30);
            entity.Property(configuration => configuration.AnalysisMethod).HasMaxLength(100).IsRequired();
        });

        modelBuilder.Entity<ReportRecord>(entity =>
        {
            entity.HasKey(report => report.Id);
            entity.HasIndex(report => new { report.StudyId, report.ReportVersion }).IsUnique();
            // TASK-026: cột bổ sung đều nullable (dòng cũ giữ nguyên), không FK tới bảng run (phạm vi §4).
            entity.Property(report => report.ReportCode).HasMaxLength(60);
            entity.Property(report => report.RunKind).HasMaxLength(3);
            entity.Property(report => report.RunAlgorithmVersion).HasMaxLength(50);
            entity.Property(report => report.Format).HasMaxLength(4);
            entity.Property(report => report.FileName).HasMaxLength(120);
            entity.Property(report => report.Sha256).HasMaxLength(64);
            entity.Property(report => report.LayoutVersion).HasMaxLength(20);
            entity.Property(report => report.GeneratedByUserId).HasMaxLength(450);
            entity.HasIndex(report => report.GeneratedAtUtc);
            entity.HasIndex(report => new { report.RunKind, report.RunId });
            entity.HasIndex(report => report.ReportCode).IsUnique().HasFilter("\"ReportCode\" IS NOT NULL");
            entity.HasOne(report => report.Study)
                .WithMany(study => study.Reports)
                .HasForeignKey(report => report.StudyId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<ReportRecordContent>(entity =>
        {
            entity.HasKey(content => content.ReportRecordId);
            entity.Property(content => content.Content).IsRequired();
            entity.HasOne<ReportRecord>().WithOne().HasForeignKey<ReportRecordContent>(content => content.ReportRecordId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<GrrObservation>(entity =>
        {
            entity.HasKey(row => row.Id);
            entity.Property(row => row.PartId).HasMaxLength(40).IsRequired();
            entity.Property(row => row.OperatorId).HasMaxLength(40).IsRequired();
            entity.Property(row => row.Measurement).HasConversion<string>().IsRequired();
            entity.HasIndex(row => new { row.StudyId, row.PartId, row.OperatorId, row.Trial }).IsUnique();
            entity.HasOne(row => row.Study).WithMany().HasForeignKey(row => row.StudyId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
