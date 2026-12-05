# SPEC-MSA-CLASSIFICATION v1.0

**Status: APPROVED** — Project Owner. 2026-11-16.

## Purpose and inputs

Classify a completed, valid MSA GR&R statistical result. The classification service accepts raw, unrounded metrics:

- `%GRR` as a ratio from `0` through `1` (for example, `0.10` means 10%).
- `ndcRaw` as a nonnegative finite number. `ndcInteger = floor(ndcRaw)`.

Both inputs must come from a real completed statistical calculation. A missing, nonfinite or out-of-range metric returns **Not Evaluated** with validation issues. A value whose floored ndc cannot fit the supported integer output also returns Not Evaluated. Display rounding must never be used for classification.

## Approved decision order

| Rule ID | Condition | Classification |
|---|---|---|
| CLS-NDC-LT5 | `floor(ndcRaw) < 5` | Failed |
| CLS-GRR-LT10 | `floor(ndcRaw) >= 5` and `%GRR < 0.10` | Passed |
| CLS-GRR-10TO30 | `floor(ndcRaw) >= 5` and `0.10 <= %GRR <= 0.30` | C.Passed |
| CLS-GRR-GT30 | `floor(ndcRaw) >= 5` and `%GRR > 0.30` | Failed |

Validation runs before these rules. The output includes classification, `ndcInteger`, the applied rule ID and validation issues. Missing or invalid inputs have no `ndcInteger` and use `CLS-NE-MISSING` or `CLS-NE-INVALID`.

### Boundaries

- Exactly `0.10` and exactly `0.30` are **C.Passed** when `ndcInteger >= 5`.
- `ndcRaw = 4.999...` floors to `4` and is **Failed**. `ndcRaw = 5` or just above floors to `5`.
- Zero `%GRR` and zero `ndcRaw` are valid inputs; the ndc rule determines failure for ndc below 5.
- Negative values, `%GRR > 1`, NaN and infinities are invalid.

## Integration boundary

The pure Core service accepts `GrrClassificationMetrics` and does not read SQLite, Excel or Razor state. The GR&R ANOVA calculator currently throws `NotImplementedException`; no production workflow invokes classification, persists a classification, or displays a Passed result until real metrics are available and validated. Classification does not change observations or DatasetVersion.

QC-DATA-003 identified an incorrect formula in the Heightgau Excel file at `Data!L96`. That formula is **not** a source for this implementation; the rules in this approved specification are authoritative.
