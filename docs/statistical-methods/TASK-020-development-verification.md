# TASK-020 Developer verification

20 November 2026 · SPEC-GRR-ANOVA v1.0 · algorithm `crossed-random-effects-1.0`

The implementation computes centered full ANOVA sums of squares, then uses the interaction right-tail F probability to select the final model at alpha 0.05. The reduced model recomputes pooled residual degrees of freedom, mean square, and factor tests. The probability implementation uses the regularized incomplete beta with a continued fraction and requires no new package. Probabilities below the range of double precision may underflow to 0. An undefined 0/0 test preserves the full diagnostic table and produces no final model or success classification.

Variance estimates retain their raw values and record negative estimates reported as zero. Summary metrics use reported variances and the approved independent classification service. The result is saved in `GrrAnalysisRuns`, keyed by Study, concurrency token and algorithm version. It retains both ANOVA tables and configuration in JSON. The worksheet loads persisted results and flags a previous token as historical. The result and observations are read and written under the SQLite transaction used for analysis. Duplicate requests reuse the same result.

## Reference checks

| Reference | Expected and observed within test tolerance |
|---|---|
| Heightgau Full SS, Part / Operator / Interaction / Error | 0.383783066667 / 0.000217488889 / 0.004169400000 / 0.002057333333 |
| Heightgau df, including Total | 9 / 2 / 18 / 60 / 89 |
| Heightgau F, Part / Operator / Interaction | 184.095105611 / 0.469468029 / 6.755346727 |
| Heightgau right-tail p | 7.49221E−16 / 0.632779420 / 8.41396E−09 |
| Heightgau final model and summary | WITH_INTERACTION · %GRR ≈ 14.42% · ndc integer 9 · GRR %Tolerance ≈ 60.02% · C.Passed |
| Heightgau Operator variance | Raw ≈ −0.000004096296 · reported 0 |
| Benchmark Full SS and df | SS 32 / 8 / 0.5 / 8 / 48.5 · df 1 / 1 / 1 / 4 / 7 |
| Benchmark pooled error | SS 8.5 · df 5 · MS 1.7 · final F values 32/1.7 and 8/1.7 |
| Benchmark variance and summary | GRR 3.275 · Part-to-Part 7.575 · Total 10.85 · %GRR 54.9402692% · ndcRaw 2.144394966 · Failed |

Heightgau fixture preserves observations and replaces operator labels with synthetic identifiers. SS uses absolute tolerance 1E−12 for the rounded published references. F uses relative tolerance 1E−8 and p uses relative tolerance 1E−5 to check the smallest probability without treating zero as equivalent. Benchmark sums and degrees of freedom use exact comparisons. The pooled model summary independently follows from the approved variance components.

## Verification scope

- Release build passed with zero warnings and errors. All 63 automated tests passed.
- Migration `AddGrrAnalysisRuns` applied to an isolated SQLite database.
- Benchmark tests cover ANV-T01–T05, the F/error-term portion of T06, T07–T09, T14–T15, T19–T23 and T44–T45. Existing classification tests cover threshold behavior and ratio scale.
- Validation tests cover missing data, duplicated combinations, NaN and constant observations. A metamorphic test checks translation, scaling, renaming and reordering.
- SQLite and PageModel tests cover a persisted Analyze result, missing and stale requests, unchanged observations and version, scoped reads, historical status and duplicate reuse.
- Browser verification is NOT VERIFIED. The complete ANV-T01–T67 matrix still needs scenario-level verification, particularly exact alpha boundaries, extreme inputs, pooled factor p-value reference checks, competing writes and simulated persistence failures.

Developer status **PARTIALLY IMPLEMENTED** against the complete acceptance checklist. Both numerical branches and the integrated workflow are available for Independent QC. TASK-020 acceptance remains pending.
