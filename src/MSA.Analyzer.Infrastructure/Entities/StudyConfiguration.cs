namespace MSA.Analyzer.Infrastructure.Entities;

public sealed class StudyConfiguration
{
    public Guid StudyId { get; set; }
    public int NumberOfParts { get; set; }
    public int NumberOfAppraisers { get; set; }
    public int NumberOfTrials { get; set; }
    public string? MeasurementUnit { get; set; }
    public string AnalysisMethod { get; set; } = string.Empty;
    public decimal? LowerSpecificationLimit { get; set; }
    public decimal? UpperSpecificationLimit { get; set; }
    public AnalysisStudy Study { get; set; } = null!;
}
