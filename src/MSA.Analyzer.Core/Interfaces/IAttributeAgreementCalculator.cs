using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Models;

namespace MSA.Analyzer.Core.Interfaces;

public interface IAttributeAgreementCalculator
{
    AttributeResult Calculate(IReadOnlyCollection<AttributeAssessment> assessments);
}
