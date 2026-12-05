namespace MSA.Analyzer.Core.Studies;

public static class AnalysisMethodCatalog
{
    public const string BalancedCrossedAnova = "ANOVA chéo cân bằng";
    public const string LegacyBalancedCrossedAnova = "Balanced Crossed ANOVA";
    public const string AttributeAgreement = "Phân tích độ đồng thuận thuộc tính";

    public static string DefaultFor(StudyType type) => type == StudyType.Arr ? AttributeAgreement : BalancedCrossedAnova;

    public static bool IsSupported(StudyType type, string? method)
    {
        var value = method?.Trim();
        return type switch
        {
            StudyType.Grr => string.Equals(value, BalancedCrossedAnova, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(value, LegacyBalancedCrossedAnova, StringComparison.OrdinalIgnoreCase),
            StudyType.Arr => string.Equals(value, AttributeAgreement, StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }
}
