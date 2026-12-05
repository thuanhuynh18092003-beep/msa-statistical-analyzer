using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Core.Models;

namespace MSA.Analyzer.Core.Interfaces;

public interface IGrrAnovaCalculator
{
    GrrResult Calculate(IReadOnlyCollection<GrrMeasurement> measurements);
}
