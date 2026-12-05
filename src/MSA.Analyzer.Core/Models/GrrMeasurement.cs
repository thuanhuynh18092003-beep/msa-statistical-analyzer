namespace MSA.Analyzer.Core.Models;

public sealed record GrrMeasurement(
    string Part,
    string Appraiser,
    int Trial,
    double Value);
