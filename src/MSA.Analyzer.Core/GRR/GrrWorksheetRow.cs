namespace MSA.Analyzer.Core.GRR;

public sealed record GrrWorksheetRow(string PartId, string OperatorId, int Trial, decimal? Measurement);
