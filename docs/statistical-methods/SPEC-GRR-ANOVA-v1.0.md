# SPEC-GRR-ANOVA v1.0

**APPROVED BY PROJECT OWNER**

# 5. APPROVED STATISTICAL SPECIFICATION

Lưu đặc tả vào thư mục tài liệu phù hợp với convention của project.

Suggested path:

`docs/specifications/SPEC-GRR-ANOVA-v1.0.md`

| Rule ID | Approved Rule |
|---|---|
| ANOVA-001 | Balanced Crossed Random Effects ANOVA |
| ANOVA-002 | Automatic Model Selection |
| ANOVA-003 | Alpha = 0.05 |
| ANOVA-004 | Interaction p-value < alpha: retain Interaction |
| ANOVA-005 | Interaction p-value >= alpha: use Pooled ANOVA |
| ANOVA-006 | Preserve Full Model and Final Model |
| ANOVA-007 | Clamp negative variance estimates to zero and retain raw values |
| ANOVA-008 | Study Variation = 6 × Standard Deviation |
| ANOVA-009 | %GRR = %Study Variation of Total Gage R&R |
| ANOVA-010 | ndcRaw = 1.41 × SD(Part-to-Part) / SD(GRR) |
| ANOVA-011 | ndcInteger = floor(ndcRaw) |
| ANOVA-012 | %Tolerance requires valid LSL and USL |
| ANOVA-013 | Undefined or unavailable metrics return N/A with reason |
| ANOVA-014 | No intermediate display rounding |
| ANOVA-015 | Integrate SPEC-MSA-CLASSIFICATION v1.0 |
| ANOVA-016 | Preserve DatasetVersion, method, alpha and algorithm version |

Production workflow sử dụng alpha cố định 0.05.

Calculator có thể nhận alpha qua typed configuration để phục vụ test và mở rộng trong tương lai.

Không cho phép người dùng tự thay đổi alpha trên UI trong TASK-020.

---

# 6. ARCHITECTURE REQUIREMENTS

Kiểm tra cấu trúc solution và các thành phần hiện có trước khi triển khai.

Đặc biệt:

- `GrrAnovaCalculator`
- `GrrWorksheetService`
- `GrrReadinessResult`
- `AnalysisMethodCatalog`
- `GrrAcceptanceClassificationService`
- GR&R Worksheet PageModel
- Existing Analysis Result Models
- Existing ReportRecord entities
- EF Core DbContext and persistence services

Tái sử dụng các thành phần đang có.

Không tạo thêm service trùng trách nhiệm hoặc kiến trúc phức tạp không cần thiết.

## Logical Responsibilities

### Statistical Calculator

- Pure statistical computation.
- Không truy cập trực tiếp SQLite.
- Không phụ thuộc Razor Pages.
- Không đọc Excel.
- Không sửa Measurement.
- Có thể unit test độc lập.

### Analysis Application Service

- Load persisted Study snapshot.
- Validate StudyType và AnalysisMethod.
- Kiểm tra Readiness.
- Kiểm tra DatasetVersion và Study Configuration.
- Gọi Statistical Calculator.
- Gọi Classification Service.
- Lưu kết quả hợp lệ.
- Xử lý concurrency và exception.

### Result Persistence

- Lưu kết quả theo Study và Dataset snapshot.
- Bảo toàn provenance.
- Không sửa observations khi phân tích.
- Không làm tăng DatasetVersion chỉ vì Analyze.

### Presentation Layer

- Hiển thị trạng thái Analyze.
- Hiển thị kết quả thật.
- Hiển thị warnings và unavailable metrics.
- Không thực hiện công thức thống kê trong Razor PageModel.

Tên class, interface, file và folder phải phù hợp convention thực tế.

---

# 7. INPUT DATA CONTRACT

## 7.1. Study Configuration

Required:

- StudyId.
- StudyType = GR&R.
- AnalysisMethod = Supported Balanced Crossed ANOVA.
- NumberOfParts.
- NumberOfOperators.
- NumberOfTrials.
- DatasetVersion.

Optional:

- MeasurementUnit.
- LSL.
- USL.

## 7.2. Observations

Mỗi observation có:

- Part identifier.
- Operator identifier.
- Trial.
- Measurement.

Khóa logic:

`StudyId + Part + Operator + Trial`

## 7.3. Design Requirements

Đặt:

- a = Number of Parts.
- b = Number of Operators.
- r = Number of Trials.
- N = a × b × r.

Điều kiện tối thiểu để tính full crossed ANOVA:

- a >= 2.
- b >= 2.
- r >= 2.
- Dataset có đủ N tổ hợp duy nhất.
- Mỗi Operator đo cùng tập Parts.
- Mỗi Part × Operator combination có đúng r observations.
- Measurement hữu hạn và hợp lệ.

Các Study nhỏ như 2×2×2 được hỗ trợ về mặt toán học, nhưng không mặc nhiên được xem là đáp ứng mọi yêu cầu lấy mẫu MSA của doanh nghiệp.

Không tự bổ sung số đo còn thiếu.

Không thay null bằng 0.

Không phân tích dataset chưa được lưu.

Không chỉ kiểm tra tổng số dòng.

---

# 8. FULL ANOVA CALCULATION

## 8.1. Notation

- i: Part index.
- j: Operator index.
- k: Trial index.
- y[i,j,k]: Measurement.
- GrandMean: trung bình tất cả observations.
- PartMean[i]: trung bình mỗi Part.
- OperatorMean[j]: trung bình mỗi Operator.
- CellMean[i,j]: trung bình mỗi Part × Operator combination.

## 8.2. Sum of Squares

### Total

`SS_Total = Σ(i,j,k) (y[i,j,k] - GrandMean)^2`

### Part

`SS_Part = b × r × Σ(i) (PartMean[i] - GrandMean)^2`

### Operator

`SS_Operator = a × r × Σ(j) (OperatorMean[j] - GrandMean)^2`

### Part × Operator Interaction

`SS_Interaction = r × Σ(i,j) (CellMean[i,j] - PartMean[i] - OperatorMean[j] + GrandMean)^2`

### Repeatability / Error

`SS_Error = Σ(i,j,k) (y[i,j,k] - CellMean[i,j])^2`

Kiểm tra:

`SS_Total ≈ SS_Part + SS_Operator + SS_Interaction + SS_Error`

Sử dụng numerical tolerance phù hợp.

Không làm tròn các Mean trước khi tính SS.

Ưu tiên thuật toán centered calculations có numerical stability tốt.

Không sử dụng công thức trừ hai tổng bình phương lớn thiếu ổn định nếu có phương án chính xác hơn.

## 8.3. Degrees of Freedom

| Source | Degrees of Freedom |
|---|---|
| Part | a - 1 |
| Operator | b - 1 |
| Part × Operator | (a - 1) × (b - 1) |
| Repeatability | a × b × (r - 1) |
| Total | N - 1 |

Xác minh tổng degrees of freedom.

## 8.4. Mean Squares

`MS_Source = SS_Source / df_Source`

Không chia cho zero degrees of freedom.

## 8.5. Full Model F-statistics

### Part

`F_Part = MS_Part / MS_Interaction`

Numerator df = df_Part.

Denominator df = df_Interaction.

### Operator

`F_Operator = MS_Operator / MS_Interaction`

Numerator df = df_Operator.

Denominator df = df_Interaction.

### Interaction

`F_Interaction = MS_Interaction / MS_Error`

Numerator df = df_Interaction.

Denominator df = df_Error.

Không sử dụng MS_Error làm mẫu số của Part và Operator trong Full Model.

## 8.6. P-values

Tính xác suất đuôi phải:

`p = P(F_distribution >= observed F)`

Sử dụng thư viện thống kê đáng tin cậy hoặc numerical implementation đã được kiểm chứng.

Trước khi bổ sung dependency:

- Kiểm tra dependencies hiện có.
- Xác minh tương thích .NET 10.
- Kiểm tra license.
- Ghi tên và version package.
- Không bổ sung package lớn nếu không cần thiết.

Ưu tiên survival function hoặc phương pháp tương đương ổn định về số học, đặc biệt đối với p-value rất nhỏ.

Không sử dụng p-value hardcode.

Không làm tròn p-value trước Automatic Model Selection.

---

# 9. AUTOMATIC MODEL SELECTION

## 9.1. Decision Rule

Alpha = 0.05.

### Branch A

Nếu:

`pInteraction < alpha`

Expected:

- SelectedModel = WITH_INTERACTION.
- Full ANOVA là final model.
- Giữ Part × Operator Interaction.

### Branch B

Nếu:

`pInteraction >= alpha`

Expected:

- SelectedModel = WITHOUT_INTERACTION.
- Sử dụng Pooled ANOVA.
- Tính lại error term, F-statistics và p-values.

### Boundary

Nếu pInteraction = 0.05:

SelectedModel = WITHOUT_INTERACTION.

Không sử dụng display-rounded p-value.

Ví dụ:

- p = 0.049999 → WITH_INTERACTION.
- p = 0.050000 → WITHOUT_INTERACTION.
- p = 0.050001 → WITHOUT_INTERACTION.

## 9.2. Undefined P-value

Nếu interaction F-test không xác định về mặt toán học:

- Không tự động chọn Pooled Model.
- Không thay p-value bằng 1 hoặc 0 tùy ý.
- Trả structured diagnostic.
- Không tạo classification thành công dựa trên kết quả không xác định.

Đối với mẫu số bằng 0:

- Phân biệt numerator > 0 và numerator = 0.
- Trường hợp giới hạn F tiến tới vô cùng có thể được xử lý bằng trạng thái toán học phù hợp và p-value giới hạn bằng 0.
- Trường hợp 0/0 phải được ghi nhận là undefined.

Không serialize NaN hoặc Infinity vào JSON kết quả.

Không áp dụng epsilon tùy tiện để biến phép chia không xác định thành kết quả hợp lệ.

## 9.3. Model Provenance

Mọi Analysis Result phải ghi:

- Alpha.
- Original interaction F-statistic.
- Original interaction p-value.
- Selected Model.
- Selection Reason.
- Full ANOVA Table.
- Final ANOVA Table.

Không xóa Full ANOVA Table sau khi chọn Pooled Model.

---

# 10. POOLED ANOVA CALCULATION

Nếu model selection chọn WITHOUT_INTERACTION:

## 10.1. Pooled Error

`SS_PooledError = SS_Interaction + SS_Error`

`df_PooledError = df_Interaction + df_Error`

`MS_PooledError = SS_PooledError / df_PooledError`

## 10.2. Final ANOVA Table

Bao gồm:

- Part.
- Operator.
- Pooled Repeatability / Error.
- Total.

Không trình bày Interaction như một nguồn biến thiên riêng trong Final Model.

Full ANOVA diagnostic vẫn phải giữ Interaction.

## 10.3. Recalculate F-statistics

`F_Part = MS_Part / MS_PooledError`

`F_Operator = MS_Operator / MS_PooledError`

Denominator df = df_PooledError.

Tính lại p-value cho Part và Operator.

Không tái sử dụng F-statistics hoặc p-values của Full Model cho Final Model.

**Không được triển khai Pooled ANOVA bằng cách chỉ đặt Interaction Variance = 0.**

---

# 11. VARIANCE COMPONENTS

## 11.1. Full Model — WITH_INTERACTION

Raw components:

`Var_Repeatability_Raw = MS_Error`

`Var_Operator_Raw = (MS_Operator - MS_Interaction) / (a × r)`

`Var_Interaction_Raw = (MS_Interaction - MS_Error) / r`

`Var_PartToPart_Raw = (MS_Part - MS_Interaction) / (b × r)`

## 11.2. Pooled Model — WITHOUT_INTERACTION

Raw components:

`Var_Repeatability_Raw = MS_PooledError`

`Var_Operator_Raw = (MS_Operator - MS_PooledError) / (a × r)`

`Var_PartToPart_Raw = (MS_Part - MS_PooledError) / (b × r)`

Interaction:

- Excluded from Final Model.
- Không có Interaction Variance riêng trong mô hình cuối.
- Có thể biểu diễn bằng zero contribution trong phép tổng hợp, nhưng phải phân biệt trạng thái excluded.

## 11.3. Negative Variance Handling

Theo ANOVA-007:

`ReportedVariance = max(RawVariance, 0)`

Yêu cầu:

- Bảo toàn RawVariance.
- Lưu ReportedVariance.
- Lưu thông tin component đã clamp.
- Phát sinh warning/diagnostic.
- Không âm thầm xóa raw estimate.
- Không chỉnh sửa MS hoặc SS để tạo variance dương.

Phân biệt:

- Variance âm do estimation.
- Sai số dấu phẩy động rất nhỏ.
- Kết quả không hợp lệ do lỗi thuật toán.

Không dùng clamp để che giấu lỗi SS/df/MS hoặc numerical overflow.

## 11.4. Aggregate Variance Components

Sử dụng reported non-negative components.

`Var_Reproducibility = Var_Operator + Var_Interaction`

`Var_GRR = Var_Repeatability + Var_Reproducibility`

`Var_Total = Var_GRR + Var_PartToPart`

Đối với Pooled Model:

`Var_Reproducibility = Var_Operator`

Không tính Interaction hai lần.

## 11.5. Variance Components Output

Tối thiểu:

- Repeatability.
- Operator.
- Part × Operator — nếu retained.
- Reproducibility.
- Total Gage R&R.
- Part-to-Part.
- Total Variation.

---

# 12. STATISTICAL METRICS

## 12.1. Standard Deviation

`SD_Component = sqrt(ReportedVariance_Component)`

## 12.2. Study Variation

`StudyVariation_Component = 6 × SD_Component`

Hệ số 6 cố định trong SPEC-GRR-ANOVA v1.0.

## 12.3. %Contribution

Internal ratio:

`ContributionRatio = Var_Component / Var_Total`

Display percentage:

`%Contribution = ContributionRatio × 100`

Không nhầm với %Study Variation.

Chỉ kiểm tra tổng 100% đối với các component không chồng lặp.

Không cộng đồng thời Total GR&R với những thành phần con của chính Total GR&R.

## 12.4. %Study Variation

Internal ratio:

`StudyVariationRatio = SD_Component / SD_Total`

Display percentage:

`%StudyVariation = StudyVariationRatio × 100`

%Study Variation của các components không bắt buộc cộng bằng 100%.

## 12.5. %GR&R

Approved contract:

`GrrRatio = SD_GRR / SD_Total`

`%GRR = GrrRatio × 100`

Classification Service phải nhận GrrRatio ở thang 0–1.

Ví dụ:

- GrrRatio = 0.1442.
- UI hiển thị 14.42%.
- Classification input = 0.1442, không phải 14.42.

Không sử dụng %Contribution hoặc %Tolerance làm `%GRR` để classification.

## 12.6. %Tolerance

Nếu LSL và USL hợp lệ:

`Tolerance = USL - LSL`

`ToleranceRatio_Component = (6 × SD_Component) / Tolerance`

`%Tolerance_Component = ToleranceRatio_Component × 100`

Required validation:

- LSL hữu hạn.
- USL hữu hạn.
- USL > LSL.
- Tolerance > 0.

Nếu thiếu hoặc giới hạn không hợp lệ:

- %Tolerance = N/A.
- Trả reason tương ứng.
- Không tự tạo tolerance.
- Không mặc định tolerance bằng 1.
- Không chặn các ANOVA metrics độc lập với tolerance.

%Tolerance có thể lớn hơn 100%; không clamp về 100%.

## 12.7. Number of Distinct Categories

`ndcRaw = 1.41 × SD_PartToPart / SD_GRR`

`ndcInteger = floor(ndcRaw)`

Theo business rule đã phê duyệt:

- Không dùng round().
- Không tự tăng ndc lên 1.
- Không tự ép ndc đạt 5.
- Không phân loại dựa trên ndc đã làm tròn hiển thị theo cách khác.

Nếu SD_GRR = 0:

- ndc không xác định trong phạm vi đặc tả hiện tại.
- Trả N/A kèm reason.
- Không hardcode ndc = 999.
- Không hiển thị Infinity.
- Không tạo Passed giả.

## 12.8. Undefined Metrics

Nếu Var_Total = 0 hoặc SD_Total = 0:

- Các ratio cần mẫu số Total tương ứng trả N/A.
- Không chia cho 0.
- Không trả NaN/Infinity.
- Không thay giá trị undefined bằng 0.
- Classification trả Not Evaluated khi thiếu metrics cần thiết.

---

# 13. ACCEPTANCE CLASSIFICATION INTEGRATION

Tái sử dụng `GrrAcceptanceClassificationService` đã nghiệm thu.

Không viết lại business rules trong Statistical Calculator.

Input:

- GrrRatio.
- ndcRaw.

Approved rules:

1. Missing/invalid input → Not Evaluated.
2. floor(ndcRaw) < 5 → Failed.
3. floor(ndcRaw) >= 5 và GrrRatio < 0.10 → Passed.
4. floor(ndcRaw) >= 5 và 0.10 <= GrrRatio <= 0.30 → C.Passed.
5. floor(ndcRaw) >= 5 và GrrRatio > 0.30 → Failed.

Output:

- Classification Status.
- Applied Rule ID.
- ndcInteger.
- Reason/Validation Issues.

Preserve existing Classification Service behavior.

Không thay đổi threshold hoặc Rule IDs đã được QC xác minh.

Không sao chép công thức Excel nguồn `Data!L96`.

Không dùng giá trị Excel cached làm Classification input thay cho Statistical Engine.

---

# 14. ANALYSIS RESULT CONTRACT

Thiết kế result model phù hợp kiến trúc hiện tại.

Tối thiểu cần lưu được các nhóm thông tin:

## Metadata

- AnalysisResultId.
- StudyId.
- DatasetVersion.
- Study Configuration snapshot hoặc fingerprint.
- AnalysisMethod.
- AlgorithmVersion.
- SpecificationVersion.
- Alpha.
- ExecutedAtUtc.
- NumberOfParts.
- NumberOfOperators.
- NumberOfTrials.
- ObservationCount.

## Model Selection

- SelectedModel.
- InteractionRetained.
- OriginalInteractionF.
- OriginalInteractionPValue.
- SelectionReason.

## Full ANOVA Table

Mỗi row:

- Source.
- SS.
- df.
- MS.
- F.
- PValue.
- ErrorTerm.
- DenominatorDf.

Các giá trị không áp dụng phải thể hiện N/A/null thay vì zero giả.

## Final ANOVA Table

Cấu trúc tương đương.

## Variance Components

- ComponentName.
- RawVariance nếu áp dụng.
- ReportedVariance.
- WasClamped.
- IsIncludedInFinalModel.
- StandardDeviation.
- StudyVariation.
- ContributionRatio.
- StudyVariationRatio.
- ToleranceRatio.

## Summary Metrics

- TotalGrrVariance.
- TotalGrrStandardDeviation.
- GrrRatio.
- PartToPartVariance.
- TotalVariance.
- ndcRaw.
- ndcInteger.
- Classification.
- ClassificationRuleId.
- ClassificationSpecificationVersion.

## Diagnostics

- Warnings.
- Validation Issues.
- Undefined Metrics.
- Numerical Diagnostics.

Không bắt buộc tạo đúng tên class/property đề xuất nếu project có contract hiện hành phù hợp.

Không lưu giá trị thống kê dưới dạng chuỗi định dạng hiển thị nếu cần sử dụng số cho các chức năng sau.

---

# 15. PERSISTENCE & DATA INTEGRITY

Kiểm tra các entity và persistence model hiện có trước khi quyết định thay đổi database.

Nếu ReportRecord hoặc AnalysisResult entity hiện có đáp ứng yêu cầu, tái sử dụng.

Nếu thực sự cần database migration:

- Giải thích lý do.
- Chỉ bổ sung cấu trúc cần thiết.
- Kiểm tra migration trên database test.
- Không xóa dữ liệu cũ.
- Không reset database.
- Không áp dụng migration thử nghiệm lên database sản xuất.

## Dataset Snapshot

Phép phân tích phải sử dụng cùng một persisted snapshot cho:

- Study Configuration.
- Observation keys.
- Measurement values.
- DatasetVersion.
- AnalysisMethod.
- LSL/USL.

Chỉ dùng DatasetVersion là chưa đủ nếu Study Configuration có thể thay đổi mà DatasetVersion không tăng.

Sử dụng concurrency token, configuration fingerprint hoặc cơ chế hiện có phù hợp để xác minh cả dữ liệu và cấu hình.

## Atomic Persistence

- Không lưu Analysis Result một phần khi có exception.
- Kiểm tra lại snapshot trước khi commit kết quả.
- Không lưu kết quả stale như thể thuộc dataset mới.
- Không sửa Measurement trong quá trình phân tích.
- Không tăng DatasetVersion chỉ vì Analyze.
- Không ghi đè kết quả của Study khác.

Nếu người dùng phân tích lại cùng snapshot, phải xác định rõ hành vi tái sử dụng kết quả hoặc tạo analysis run mới theo mô hình persistence hiện có.

Không tạo bản ghi trùng ngoài ý muốn do double-click hoặc retry.

## Historical Results

Khi Measurement hoặc Study Configuration thay đổi:

- Kết quả cũ không được trình bày như kết quả hiện tại.
- Kết quả lịch sử phải giữ provenance tương ứng phiên bản đã phân tích.
- Không silently relabel kết quả cũ bằng DatasetVersion mới.

---

# 16. ANALYZE BUTTON INTEGRATION

Sau khi Statistical Engine thực sự triển khai và được đăng ký đúng:

`IsEngineAvailable = true`

Chỉ áp dụng cho phương pháp được hỗ trợ.

`CanAnalyze = IsDataReady AND IsEngineAvailable AND NOT HasUnsavedChanges`

Frontend không phải cơ chế bảo mật duy nhất.

## Analyze Handler Workflow

1. Validate request.
2. Load Study.
3. Validate StudyType.
4. Validate AnalysisMethod.
5. Validate expected DatasetVersion.
6. Validate relevant Study Configuration.
7. Recheck Data Readiness.
8. Load persisted dataset snapshot.
9. Run Full ANOVA.
10. Select final model.
11. Calculate Variance Components.
12. Calculate Statistical Metrics.
13. Call Classification Service.
14. Verify snapshot/concurrency again.
15. Persist completed result atomically.
16. Navigate or render Analysis Results.

## Failure Handling

Nếu:

- Study không tồn tại.
- Method không hỗ trợ.
- Dataset không đầy đủ.
- DatasetVersion cũ.
- Configuration thay đổi.
- Invalid numeric data.
- Calculator không thể hoàn thành.
- Persistence thất bại.

Expected:

- Không trả Analysis Success giả.
- Hiển thị thông báo phù hợp.
- Không làm mất Measurements.
- Không tạo partial result.
- Không tăng DatasetVersion.
- Không expose stack trace cho người dùng.

Không chuyển AR&R sang trạng thái Engine Available.

---

# 17. MINIMAL ANALYSIS RESULTS UI

Sử dụng màn hình Analysis Results hiện có.

Trong TASK-020, chỉ triển khai giao diện đủ để xác minh Statistical Engine và kết quả thực tế.

## Study Information

- Mã Model.
- Mã công đoạn.
- Tên công đoạn.
- Study Type.
- Analysis Method.
- DatasetVersion.
- Analysis Time.

## Model Selection Summary

- Alpha = 0.05.
- Original Interaction p-value.
- Selected Model.
- Full/Pooled ANOVA.
- Reason for model selection.

## ANOVA Table

Hiển thị:

- Source.
- SS.
- df.
- MS.
- F.
- p-value.

Cho phép xem Full Model và Final Model nếu mô hình được pooled.

Không hiển thị F hoặc p-value giả cho Total/Error rows.

## Variance Components Table

Hiển thị:

- Variance Components.
- %Contribution.
- Standard Deviation.
- Study Variation.
- %Study Variation.
- %Tolerance.

## Summary

- %GR&R.
- ndc.
- Classification.
- Diagnostic warnings.

## Display Precision

- Không làm tròn trong core calculation.
- Chỉ format ở presentation layer.
- Không hiển thị p-value rất nhỏ là 0.000 theo cách gây hiểu nhầm.
- Sử dụng scientific notation hoặc biểu diễn threshold phù hợp.
- Hiển thị N/A cho chỉ số không xác định.

Không thay đổi toàn bộ Design System.

Không triển khai advanced charts hoặc report redesign trong nhiệm vụ này.

---

