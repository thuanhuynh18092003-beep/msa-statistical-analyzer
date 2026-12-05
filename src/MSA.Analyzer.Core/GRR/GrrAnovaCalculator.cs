using MSA.Analyzer.Core.Interfaces;
using MSA.Analyzer.Core.Models;

namespace MSA.Analyzer.Core.GRR;

public sealed class GrrAnovaCalculator : IGrrAnovaCalculator
{
    public GrrResult Calculate(IReadOnlyCollection<GrrMeasurement> measurements) =>
        Calculate(measurements, null, null);

    public GrrResult Calculate(IReadOnlyCollection<GrrMeasurement> measurements, double? lsl, double? usl)
    {
        ArgumentNullException.ThrowIfNull(measurements);
        if (measurements.Any(x => string.IsNullOrWhiteSpace(x.Part) || string.IsNullOrWhiteSpace(x.Appraiser) ||
                                  x.Trial < 1 || !double.IsFinite(x.Value)))
            throw new ArgumentException("Số đo hoặc khóa tổ hợp không hợp lệ.", nameof(measurements));

        var parts = measurements.Select(x => x.Part).Distinct().Order(StringComparer.Ordinal).ToArray();
        var operators = measurements.Select(x => x.Appraiser).Distinct().Order(StringComparer.Ordinal).ToArray();
        int a = parts.Length, b = operators.Length;
        var cells = measurements.GroupBy(x => (x.Part, x.Appraiser)).ToDictionary(g => g.Key, g => g.OrderBy(x => x.Trial).ToArray());
        int r = cells.Values.FirstOrDefault()?.Length ?? 0;
        if (a < 2 || b < 2 || r < 2 || (long)a * b * r != measurements.Count ||
            cells.Values.Any(cell => cell.Length != r || cell.Where((x, i) => x.Trial != i + 1).Any()))
            throw new ArgumentException("Cần đủ tổ hợp GR&R chéo cân bằng, mỗi lần thử xuất hiện đúng một lần.", nameof(measurements));

        double origin = cells[(parts[0], operators[0])][0].Value;
        var data = parts.Select(p => operators.Select(o => cells[(p, o)].Select(x => x.Value - origin).ToArray()).ToArray()).ToArray();
        var means = data.Select(row => row.Select(cell => cell.Average()).ToArray()).ToArray();
        var part = means.Select(row => row.Average()).ToArray();
        var op = Enumerable.Range(0, b).Select(j => means.Average(row => row[j])).ToArray();
        double grand = part.Average();
        static double Sq(double x) => x * x;
        double ssPart = b * (double)r * part.Sum(x => Sq(x - grand));
        double ssOp = a * (double)r * op.Sum(x => Sq(x - grand));
        double ssInt = 0, ssErr = 0, ssTotal = 0;
        for (int i = 0; i < a; i++)
        for (int j = 0; j < b; j++)
        {
            ssInt += r * Sq(means[i][j] - part[i] - op[j] + grand);
            foreach (double value in data[i][j])
            {
                ssErr += Sq(value - means[i][j]);
                ssTotal += Sq(value - grand);
            }
        }

        if (!double.IsFinite(ssTotal) || !double.IsFinite(ssPart + ssOp + ssInt + ssErr) ||
            Math.Abs(ssTotal - (ssPart + ssOp + ssInt + ssErr)) > ssTotal * 1e-10 ||
            (ssTotal == 0 && measurements.Any(x => x.Value != origin)))
            throw new ArithmeticException("Không thể biểu diễn phân rã tổng bình phương với độ chính xác hiện tại.");

        var p = Row("Part", ssPart, a - 1);
        var o = Row("Operator", ssOp, b - 1);
        var interaction = Row("Part × Operator", ssInt, (a - 1) * (b - 1));
        var error = Row("Repeatability", ssErr, a * b * (r - 1));
        var total = new AnovaRow("Total", ssTotal, measurements.Count - 1, null);
        var testedInteraction = Test(interaction, error);
        AnovaRow[] full = [Test(p, interaction), Test(o, interaction), testedInteraction, error, total];
        double? probability = testedInteraction.PValue;
        const double alpha = 0.05;
        string? model = SelectModel(probability, alpha);
        var warnings = new List<string>();
        if (model is null)
            return new GrrResult { Full = full, Warnings = ["Không xác định được kiểm định tương tác (0/0)."] };

        bool retained = model == "WITH_INTERACTION";
        var finalError = retained ? error : Row("Pooled Error", ssErr + ssInt, error.Df + interaction.Df);
        AnovaRow[] final = retained ? full : [Test(p, finalError), Test(o, finalError), finalError, total];
        double denominator = retained ? interaction.Ms!.Value : finalError.Ms!.Value;
        double repeat = finalError.Ms!.Value;
        double opRaw = (o.Ms!.Value - denominator) / (a * (double)r);
        double? intRaw = retained ? (interaction.Ms!.Value - repeat) / r : null;
        double partRaw = (p.Ms!.Value - denominator) / (b * (double)r);
        double repro = Math.Max(0, opRaw) + Math.Max(0, intRaw ?? 0);
        double grr = repeat + repro;
        double variance = grr + Math.Max(0, partRaw);
        double? tolerance = lsl is double low && usl is double high && double.IsFinite(high - low) && high > low ? high - low : null;
        if (tolerance is null) warnings.Add("Cần LSL và USL hợp lệ để tính %Tolerance.");
        if (variance == 0) warnings.Add("Tổng phương sai bằng 0 nên các tỷ lệ theo tổng không xác định.");
        double? ndc = grr > 0 ? 1.41 * (Math.Sqrt(Math.Max(0, partRaw)) / Math.Sqrt(grr)) : null;
        if (ndc is null || !double.IsFinite(ndc.Value))
        {
            ndc = null;
            warnings.Add("Không xác định được ndc.");
        }

        VarianceComponent Component(string name, double? raw, double? reported = null)
        {
            double? value = reported ?? (raw is double estimate ? Math.Max(0, estimate) : null);
            if (raw < 0) warnings.Add($"Phương sai âm của {name} được báo cáo bằng 0.");
            double? sd = value is double v ? Math.Sqrt(v) : null;
            double? study = 6 * sd;
            double? toleranceRatio = study / tolerance;
            if (toleranceRatio is double ratio && !double.IsFinite(ratio))
            {
                toleranceRatio = null;
                warnings.Add($"%Tolerance của {name} vượt phạm vi biểu diễn.");
            }
            return new(name, raw, value, raw < 0, value.HasValue, sd, study,
                variance > 0 ? value / variance : null, variance > 0 ? sd / Math.Sqrt(variance) : null, toleranceRatio);
        }

        return new GrrResult
        {
            SelectedModel = model, Full = full, Final = final, NdcRaw = ndc,
            SelectionReason = retained ? "pInteraction < 0.05" : "pInteraction >= 0.05",
            GrrRatio = variance > 0 ? Math.Sqrt(grr) / Math.Sqrt(variance) : null,
            Components = [Component("Repeatability", repeat), Component("Operator", opRaw),
                Component("Part × Operator", intRaw), Component("Reproducibility", null, repro),
                Component("Total GR&R", null, grr), Component("Part-to-Part", partRaw),
                Component("Total Variation", null, variance)],
            Warnings = warnings.ToArray()
        };
    }

    internal static string? SelectModel(double? probability, double alpha)
    {
        if (probability is null) return null;
        return probability.Value < alpha ? "WITH_INTERACTION" : "WITHOUT_INTERACTION";
    }

    private static AnovaRow Row(string name, double ss, int df) => new(name, ss, df, ss / df);

    private static AnovaRow Test(AnovaRow numerator, AnovaRow denominator)
    {
        double top = numerator.Ms!.Value, bottom = denominator.Ms!.Value;
        double f = top / bottom;
        double? p = bottom == 0 ? (top > 0 ? 0 : null) :
            FDistribution.RightTail(top, bottom, numerator.Df, denominator.Df);
        return numerator with { F = double.IsFinite(f) ? f : null, PValue = p,
            ErrorTerm = denominator.Source, DenominatorDf = denominator.Df,
            FDiagnostic = double.IsFinite(f) ? null : top == 0 ? "UNDEFINED" : "ABOVE_FINITE_RANGE" };
    }
}
