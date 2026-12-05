namespace MSA.Analyzer.Core.Models;

public sealed record AttributeAssessment(
    string Part,
    string Appraiser,
    int Trial,
    bool IsAccepted,
    bool? StandardIsAccepted = null);
