namespace MSA.Analyzer.Core.GRR;

internal static class FDistribution
{
    public static double RightTail(double top, double bottom, int numeratorDf, int denominatorDf)
    {
        if (top == 0) return 1;
        double a = denominatorDf / 2d, b = numeratorDf / 2d;
        double logOdds = Math.Log(top) - Math.Log(bottom) + Math.Log(b / a);
        double odds = Math.Exp(-Math.Abs(logOdds));
        double smaller = odds / (1 + odds);
        double x = logOdds >= 0 ? smaller : 1 - smaller;
        double y = logOdds >= 0 ? 1 - smaller : smaller;
        double logX = logOdds >= 0 ? -logOdds - Math.Log(1 + odds) : -Math.Log(1 + odds);
        double logY = logOdds >= 0 ? -Math.Log(1 + odds) : logOdds - Math.Log(1 + odds);
        double factor = Math.Exp(LogGamma(a + b) - LogGamma(a) - LogGamma(b) + a * logX + b * logY);
        double p = x < (a + 1) / (a + b + 2)
            ? factor * Fraction(a, b, x) / a
            : 1 - factor * Fraction(b, a, y) / b;
        if (!double.IsFinite(p) || p < -1e-10 || p > 1 + 1e-10)
            throw new ArithmeticException("Không thể tính xác suất F.");
        return Math.Clamp(p, 0, 1);
    }

    // Modified Lentz continued fraction for the regularized incomplete beta.
    private static double Fraction(double a, double b, double x)
    {
        static double Guard(double value) => Math.Abs(value) < 1e-300 ? Math.CopySign(1e-300, value) : value;
        double c = 1, d = 1 / Guard(1 - (a + b) * x / (a + 1)), h = d;
        for (int m = 1; m <= 10000; m++)
        {
            double twoM = 2d * m;
            double term = m * (b - m) * x / ((a + twoM - 1) * (a + twoM));
            d = 1 / Guard(1 + term * d);
            c = Guard(1 + term / c);
            h *= d * c;
            term = -(a + m) * (a + b + m) * x / ((a + twoM) * (a + twoM + 1));
            d = 1 / Guard(1 + term * d);
            c = Guard(1 + term / c);
            double step = d * c;
            h *= step;
            if (Math.Abs(step - 1) <= 3e-14) return h;
        }
        throw new ArithmeticException("Hàm beta không hội tụ.");
    }

    // Lanczos approximation for z >= 0.5.
    private static double LogGamma(double z)
    {
        double[] coefficients = [676.5203681218851, -1259.1392167224028, 771.3234287776531,
            -176.6150291621406, 12.507343278686905, -0.13857109526572012,
            9.984369578019572e-6, 1.5056327351493116e-7];
        z--;
        double series = 0.99999999999980993;
        for (int i = 0; i < coefficients.Length; i++) series += coefficients[i] / (z + i + 1);
        double t = z + 7.5;
        return 0.9189385332046727 + (z + 0.5) * Math.Log(t) - t + Math.Log(series);
    }
}
