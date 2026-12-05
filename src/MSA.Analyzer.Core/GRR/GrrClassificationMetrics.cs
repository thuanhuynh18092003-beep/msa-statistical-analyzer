namespace MSA.Analyzer.Core.GRR;

// Raw, unrounded metrics supplied by a completed statistical calculation.
public sealed record GrrClassificationMetrics(double? PercentGageRrRatio, double? NdcRaw);
