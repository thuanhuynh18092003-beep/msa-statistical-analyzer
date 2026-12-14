using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Infrastructure.Entities;

namespace MSA.Analyzer.Infrastructure.Data;

public sealed class AnalyzerDbContext(DbContextOptions<AnalyzerDbContext> options)
    : DbContext(options)
{
    public DbSet<AnalysisStudy> AnalysisStudies => Set<AnalysisStudy>();
    public DbSet<StudyConfiguration> StudyConfigurations => Set<StudyConfiguration>();
    public DbSet<ReportRecord> ReportRecords => Set<ReportRecord>();
    public DbSet<ReportRecordContent> ReportRecordContents => Set<ReportRecordContent>();
    public DbSet<GrrObservation> GrrObservations => Set<GrrObservation>();
    public DbSet<GrrAnalysisRun> GrrAnalysisRuns => Set<GrrAnalysisRun>();
    public DbSet<ArrAssessment> ArrAssessments => Set<ArrAssessment>();
    public DbSet<ArrReference> ArrReferences => Set<ArrReference>();
    public DbSet<ArrAnalysisRun> ArrAnalysisRuns => Set<ArrAnalysisRun>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ArrAnalysisRun>(entity =>
        {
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
