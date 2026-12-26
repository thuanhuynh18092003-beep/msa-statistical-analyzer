# QR-PASS-CRITERIA v1.0 — Tiêu chí "đạt" để được in nhãn QR (GR&R và AR&R)

| Mục | Nội dung |
|---|---|
| Trạng thái | **PROPOSED (Đề xuất)**. Chưa có hiệu lực. Chỉ Project Owner được chuyển sang APPROVED |
| Phiên bản | 1.0 (26/12/2026) |
| Người soạn | msa-statistician |
| Thuộc | TASK-038 (đặc tả in QR, chỉ tài liệu). Trả lời câu hỏi 1 của ADR-007 §2. Đặc tả tổng `docs/specs/SPEC-QR-PRINT-v1.0.md` do solution-architect viết, tham chiếu tài liệu này |
| Dựa trên | SPEC-MSA-CLASSIFICATION v1.0 (`acceptance-classification-v1.0.md`, APPROVED 16/11/2026); SPEC-GRR-ANOVA v1.0 (APPROVED); SPEC-GRR-LIMITS v1.0; ADR-002 (PO-A6: phê duyệt bốn mắt bắt buộc; quyền `result.approve`, `qr.print`); ADR-003 §4.1.1 và TASK-039 (token dữ liệu phân tích); TASK-041 (run chỉ thêm) |
| Mã đã đọc | `main` = `d7f7f48`: `Core/GRR/GrrAcceptanceClassificationService.cs`, `GrrAnovaCalculator.cs`, `GrrResult.cs`, `Core/ARR/AttributeAgreementCalculator.cs`, `AttributeResult.cs`, `AttributeBootstrap.cs`, `Infrastructure/Services/StudyTokens.cs`, `Web/Reporting/AnalysisReport.cs`, `Web/Pages/GRR/Results.cshtml`, `Web/Pages/ARR/Results.cshtml`. Không sửa `src/` hay `tests/` |
| Quyết định thay Project Owner | Project Owner vắng mặt. Theo ủy quyền 16–17/12 và 25/12/2026, mỗi điểm nghiệp vụ dưới đây lấy **phương án bảo thủ** làm mặc định, cấu hình được, và ghi **"chờ Project Owner xác nhận"** |
| Dữ liệu chuẩn | `D:\thuancoder\Report_progress_QC\Statistical_Validation\QR-PASS-CRITERIA\` (fixture CSV, `qr_reference.js`, `expected_results.json`, `app_core_output.txt`) |

## 0. Tóm tắt

- Đạt về thống kê là điều kiện **cần**, chưa phải điều kiện **đủ** để in QR. Lần in đầu chỉ xảy ra sau khi được phê duyệt bốn mắt (ADR-002 PO-A6). Luồng phê duyệt do solution-architect thiết kế.
- **GR&R, mặc định:** đủ điều kiện in QR chỉ khi phân loại là **`Passed`** (`CLS-GRR-LT10`: ndc ≥ 5 và %GRR < 10 %), run **hiện hành**, Study **chưa lưu trữ**, phiên bản thuật toán nằm trong danh sách cho phép, và (khi có LSL/USL hợp lệ) %Tolerance của Total GR&R **< 10 %**.
- **`C.Passed`, mặc định: KHÔNG in.** Khi Project Owner bật `AllowConditional`, `C.Passed` chỉ được in sau khi người phê duyệt ghi lý do chấp nhận có điều kiện. Nhãn khi đó ghi "Đạt có điều kiện". Chờ Project Owner xác nhận.
- **AR&R, mặc định: TẮT in QR** cho đến khi có đặc tả AR&R được duyệt và kiểm chứng độc lập. Hiện chưa có. Tiêu chí đề xuất (§4) dùng bảng quyết định của AIAG MSA 4th, khớp biểu mẫu nhà máy QCC-06-155 v02: Effectiveness ≥ 90 %, Miss rate ≤ 2 %, False alarm rate ≤ 5 % cho **toàn hệ thống và từng người đánh giá**. Thêm cổng Kappa: Cohen so với chuẩn > 0,75 và Fleiss > 0,75.
- `Not Evaluated`, `Failed`, mọi chỉ số N/A, run lịch sử, Study lưu trữ, phiên bản thuật toán cũ: **không bao giờ** in.
- Không đổi công thức, ngưỡng phân loại hay quy tắc làm tròn đã duyệt. Quyết định luôn dùng **giá trị thô đã lưu trong run**, không dùng giá trị đã làm tròn để hiển thị.

## 1. Thuật ngữ và kết quả của hàm quyết định

Hàm quyết định (đề xuất đặt trong Core theo ADR-007 §4.1, tên gợi ý `QrEligibilityService`) nhận một run đã lưu, trạng thái Study và cấu hình tiêu chí. Hàm trả về một trong bốn kết quả:

| Kết quả | Ý nghĩa | Được tạo lệnh in? |
|---|---|---|
| `Eligible` | Đạt thống kê, không cần điều kiện thêm | Có, sau phê duyệt bốn mắt thông thường |
| `RequiresConditionalApproval` | Chấp nhận có điều kiện (GR&R `C.Passed`/tolerance 10–30 %, AR&R `Marginal`), và `AllowConditional = true` | Có, chỉ khi người phê duyệt ghi lý do chấp nhận có điều kiện |
| `NotEligible` | Không đạt, hoặc trạng thái run/Study không cho phép | Không |
| `NotEvaluated` | Thiếu dữ liệu, chỉ số N/A, dữ liệu run không toàn vẹn, hoặc tính năng đang tắt | Không |

Mỗi kết quả kèm: mã quy tắc đã áp dụng (`QR-…`), danh sách lý do, phiên bản tiêu chí (`QR-PASS-CRITERIA v1.0`) và dấu vân tay cấu hình (§5.3).

## 2. Hiện trạng mã (đọc tại `d7f7f48`, không sửa)

| Hạng mục | Hành vi hiện tại |
|---|---|
| Phân loại GR&R | `GrrAcceptanceClassificationService.Classify(GrrRatio, NdcRaw)` trả `NotEvaluated`/`Failed`/`Passed`/`CPassed` (nhãn "Not Evaluated", "Failed", "Passed", "C.Passed") với các mã `CLS-NE-MISSING`, `CLS-NE-INVALID`, `CLS-NDC-LT5`, `CLS-GRR-LT10`, `CLS-GRR-10TO30`, `CLS-GRR-GT30`. Khớp SPEC-MSA-CLASSIFICATION v1.0 |
| Lưu run GR&R | `GrrAnalysisSnapshot` lưu `GrrResult` (giá trị thô) và `GrrClassificationResult`. `AlgorithmVersion = "crossed-random-effects-1.1"`, `SpecificationVersion = "SPEC-GRR-ANOVA v1.0"` |
| %Tolerance | `VarianceComponent.ToleranceRatio` = 6·SD/(USL−LSL), null khi thiếu hoặc sai LSL/USL. **Không** tham gia phân loại hiện tại |
| AR&R | `AttributeResult` (`AlgorithmVersion = "attribute-agreement-1.1"`) chỉ có chỉ số: đồng thuận nội bộ, giữa người, so với chuẩn (Wilson 95 %), ma trận nhầm lẫn theo **từng quyết định**, FAR, FRR, Cohen kappa so với chuẩn (CI bootstrap 2000 lần, hạt giống 22022, cần ≥ 10 mẫu), Fleiss kappa. **Không có phân loại đạt/không đạt** và chưa có đặc tả AR&R trong `docs/statistical-methods/` |
| Ánh xạ tên AR&R sang AIAG | `FalseAcceptance` ("FAR") = FA/(FA+TR) = **Miss rate** của AIAG (chấp nhận mẫu không phù hợp). `FalseRejection` ("FRR") = FR/(TA+FR) = **False alarm rate**. `DecisionAgreement` = (TA+TR)/Tổng = **Effectiveness**. Trang Results và báo cáo hiện **chưa hiển thị** Effectiveness |
| Lịch sử | `StudyTokens.IsHistorical(run.SnapshotToken, Effective(study))`. Từ TASK-039, sửa riêng mô tả Study không làm run thành lịch sử |
| Trùng run | Khóa `(StudyId, SnapshotToken, AlgorithmVersion)`: phân tích lại cùng snapshot với cùng thuật toán trả về run cũ |
| Lưu trữ | `AnalysisStudy.IsArchived`. Study đã lưu trữ không phân tích hay nhập được |
| Hiển thị | GR&R (Results và báo cáo): tỷ lệ `P4`, số `G9`, ndc số nguyên, vi-VN. AR&R Results: tỷ lệ `P2`, kappa `F4`. AR&R báo cáo: tỷ lệ `P4`, kappa `G9` (xem OBS-2) |

## 3. Tiêu chí GR&R

### 3.1. Đầu vào

Lấy từ run đã lưu: `Statistics.GrrRatio`, `Statistics.NdcRaw`, `Classification` (status, rule), `ToleranceRatio` của thành phần "Total GR&R", `Parts`, `Operators`, `Trials`, `Lsl`, `Usl`, `AlgorithmVersion`, `SpecificationVersion`, `SnapshotToken`. Thêm `IsArchived`, `Type` và token phân tích hiệu lực của Study tại thời điểm quyết định.

### 3.2. Thứ tự quyết định

Áp dụng tuần tự. Quy tắc đầu tiên khớp sẽ quyết định kết quả. Các quy tắc chung `QR-C-*` (§5) chạy trước.

| Mã | Điều kiện | Kết quả |
|---|---|---|
| QR-G-01 | Phân loại lại `Classify(GrrRatio, NdcRaw)` bằng dịch vụ đã duyệt **khác** status hoặc rule đã lưu | `NotEvaluated` (`QR-C-INTEGRITY`), ghi kiểm toán |
| QR-G-02 | Status = Not Evaluated (`CLS-NE-MISSING`, `CLS-NE-INVALID`) | `NotEvaluated` |
| QR-G-03 | Status = Failed (`CLS-NDC-LT5` hoặc `CLS-GRR-GT30`) | `NotEligible` |
| QR-G-04 | `Parts < MinParts` hoặc `Operators < MinOperators` hoặc `Trials < MinTrials` | `NotEligible` (`QR-G-DESIGN`) |
| QR-G-05 | Có tolerance hợp lệ và `ToleranceRatio(Total GR&R) > 0.30` | `NotEligible` (`QR-G-TOL-GT30`) |
| QR-G-06 | Không có tolerance hợp lệ và `RequireTolerance = true` | `NotEvaluated` (`QR-G-TOL-NA`) |
| QR-G-07 | Status = Passed và (không có tolerance, hoặc `ToleranceRatio < 0.10`) | `Eligible` (`QR-G-PASS`) |
| QR-G-08 | Status = C.Passed, **hoặc** Passed nhưng `0.10 ≤ ToleranceRatio ≤ 0.30` | `AllowConditional = false`: `NotEligible` (`QR-G-COND-DISABLED`). `true`: `RequiresConditionalApproval` (`QR-G-COND`) |

Biên của tolerance giống biên phân loại đã duyệt: đúng 0,10 và đúng 0,30 thuộc dải có điều kiện. Mọi so sánh dùng giá trị `double` thô.

### 3.3. Tham số cấu hình GR&R và mặc định

| Tham số | Mặc định | Ghi chú |
|---|---|---|
| `Grr.AllowConditional` | `false` | Chờ Project Owner xác nhận (Q1) |
| `Grr.ToleranceGate` | `true` (áp dụng QR-G-05 và nhánh tolerance của QR-G-08 khi có LSL/USL hợp lệ) | Chờ Project Owner xác nhận (Q2) |
| `Grr.RequireTolerance` | `false` | Chờ Project Owner xác nhận (Q3) |
| `Grr.MinParts` / `MinOperators` / `MinTrials` | 10 / 2 / 2 | Thiết kế điển hình của AIAG (10 mẫu, 2–3 người, 2–3 lần). Thấp hơn vẫn phân tích được (SPEC-GRR-LIMITS cho tối thiểu 2), nhưng không in QR. Chờ Project Owner xác nhận (Q10) |
| `Grr.AllowedAlgorithmVersions` | `["crossed-random-effects-1.1"]` | Chỉ phiên bản đang chạy. Thêm phiên bản mới cần msa-statistician duyệt |

Ngưỡng 0,10/0,30 và ndc ≥ 5 **không** là tham số cấu hình. Chúng thuộc SPEC-MSA-CLASSIFICATION v1.0 đã duyệt.

### 3.4. Lý do (AIAG MSA 4th, Chương II §D và Chương III §B)

- AIAG: %GRR < 10 % là chấp nhận được. 10–30 % "có thể chấp nhận" tùy tầm quan trọng của ứng dụng, giá thiết bị, chi phí sửa chữa…, và cần được khách hàng hoặc người có thẩm quyền chấp thuận. > 30 % là không chấp nhận được. ndc nên ≥ 5. Nhãn QR "đạt" gắn lên thiết bị là một tuyên bố không kèm điều kiện. Vì vậy mặc định chỉ `Passed`, còn `C.Passed` phải có quyết định có lý do của một người (tương ứng với "cần chấp thuận" của AIAG).
- Cổng tolerance: AIAG dùng %Tolerance khi hệ đo dùng để phân loại sản phẩm theo dung sai. Bộ phân loại đã duyệt chỉ xét %Study Variation. Hệ đo có thể "Passed/C.Passed" theo biến thiên quá trình nhưng vẫn quá thô so với dung sai. Ví dụ Heightgau: %GRR 14,42 % (C.Passed), nhưng %Tolerance 60,02 %. Cổng này **không** đổi phân loại hiển thị. Nó chỉ chặn in QR.
- Hệ quả toán học, dùng để kiểm tra chéo: vì phương sai tổng = GRR + Part-to-Part (đã cắt về 0), ta có `ndcRaw = 1,41·√(1−g²)/g` với `g = GrrRatio`. Do đó ndc < 5 ⇔ g > 0,271414. `Passed` (g < 0,10) luôn có ndcRaw > 14,03, nên `CLS-NDC-LT5` chỉ có tác dụng trong dải 27,14 %–30 % (fixture G-N5) và trên 30 %.

## 4. Tiêu chí AR&R

### 4.1. Điều kiện tiên quyết (chặn toàn bộ nhánh AR&R)

- `Arr.Enabled = false` (mặc định) khi chưa đủ hai điều kiện: (a) có `SPEC-ARR-AGREEMENT v1.0` được Project Owner duyệt, định nghĩa chính thức các chỉ số ở §2; (b) có kiểm chứng độc lập bộ tính AR&R với dữ liệu nhà máy (gợi ý `MSA_Reference_Data\ARR\Machine\1. … Process No 160 …` và `ARR\Operator\1. … Process 1470 …`). Khi tắt, mọi run AR&R cho kết quả `NotEvaluated` (`QR-A-NE-SPEC`).
- Lý do: bộ tính AR&R chưa có đặc tả thống kê được duyệt và chưa được đối chiếu với nguồn ngoài (chỉ có test đơn vị của developer). In nhãn "đạt" dựa trên phép tính chưa kiểm chứng trái với nguyên tắc 5 của CLAUDE.md.

### 4.2. Phạm vi đánh giá

Bảng AIAG được áp dụng cho **mỗi phạm vi**: toàn hệ thống (ma trận gộp) và từng người đánh giá. Một phạm vi kém là đủ để hạ kết quả chung. Đây là phương án bảo thủ, cùng cách biểu mẫu nhà máy QCC-06-155 đánh giá từng người A/B/C.

### 4.3. Thứ tự quyết định

| Mã | Điều kiện | Kết quả |
|---|---|---|
| QR-A-01 | `PartsWithStandard ≠ Parts` (có mẫu không có chuẩn tham chiếu) | `NotEvaluated` (`QR-A-NE-STD-COVERAGE`) |
| QR-A-02 | `Parts < MinParts` hoặc `Trials < MinTrials` hoặc số người đánh giá `< MinAppraisers` | `NotEvaluated` (`QR-A-NE-DESIGN-*`) |
| QR-A-03 | Ở bất kỳ phạm vi nào, Effectiveness, Miss rate hoặc False alarm rate là N/A (mẫu số 0, ví dụ không có mẫu chuẩn NG) | `NotEvaluated` (`QR-A-NE-METRIC-NA`) |
| QR-A-04 | Cohen kappa so với chuẩn (bất kỳ phạm vi nào) hoặc Fleiss kappa là N/A | `NotEvaluated` (`QR-A-NE-KAPPA-NA`) |
| QR-A-05 | Bất kỳ phạm vi nào **Unacceptable**: Effectiveness < 0,80, hoặc Miss > 0,05, hoặc False alarm > 0,10 | `NotEligible` (`QR-A-FAIL-AIAG-TABLE`) |
| QR-A-06 | Bất kỳ Cohen kappa nào (hệ thống, từng người) `≤ KappaMin`, hoặc Fleiss `≤ KappaMin` | `NotEligible` (`QR-A-FAIL-KAPPA`) |
| QR-A-07 | Bất kỳ phạm vi nào **Marginal**: không Acceptable nhưng Effectiveness ≥ 0,80, Miss ≤ 0,05 và False alarm ≤ 0,10 | `AllowConditional = false`: `NotEligible` (`QR-A-COND-DISABLED`). `true`: `RequiresConditionalApproval` (`QR-A-MARGINAL`) |
| QR-A-08 | Mọi phạm vi **Acceptable**: Effectiveness ≥ 0,90, Miss ≤ 0,02, False alarm ≤ 0,05 | `Eligible` (`QR-A-PASS`) |

Biên: "≥ 90 %", "≤ 2 %", "≤ 5 %" là bao gồm biên (theo AIAG và biểu mẫu nhà máy). Kappa dùng "> 0,75" chặt, theo chữ của AIAG ("greater than 0.75"). Hai biên Miss 2 % và False alarm 5 % biểu diễn được chính xác trong fixture (`3/150`, `3/60`). Ứng dụng tính ra đúng `0.02` và `0.05`.

Ghi chú toán học: khi Miss ≤ 2 % và False alarm ≤ 5 % thì Effectiveness ≥ 95 % > 90 %. Khi Miss ≤ 5 % và False alarm ≤ 10 % thì Effectiveness ≥ 90 %. Như vậy với ma trận theo quyết định, cổng Effectiveness không bao giờ là cổng quyết định. Đặc tả vẫn giữ cổng này cho đúng bảng AIAG và biểu mẫu nhà máy.

### 4.4. Tham số cấu hình AR&R và mặc định

| Tham số | Mặc định | Ghi chú |
|---|---|---|
| `Arr.Enabled` | `false` | Đến khi đủ §4.1 (Q4) |
| `Arr.AllowConditional` | `false` | Q1 |
| `Arr.MinParts` | 10 | Biểu mẫu nhà máy ghi "10+ parts". Bootstrap CI của ứng dụng cũng cần ≥ 10. AIAG minh họa với 50 mẫu. Chờ Project Owner xác nhận (Q5) |
| `Arr.MinTrials` / `MinAppraisers` | 2 / 2 | Cần ≥ 2 lần thử cho đồng thuận nội bộ, ≥ 2 người cho Fleiss |
| `Arr.KappaMin` | 0,75 (so sánh `>`) | AIAG: > 0,75 tốt, < 0,40 kém. Q6 |
| `Arr.RequireFleiss` | `true` | Ứng dụng không tính Cohen theo cặp người (A-B, B-C, C-A) như biểu mẫu nhà máy. Fleiss là chỉ số thay thế gần nhất. Q6 |
| `Arr.UseCiLowerBound` | `false` | CI 95 % chỉ để tham khảo. Q7 |
| `Arr.AllowedAlgorithmVersions` | `["attribute-agreement-1.1"]` | |

### 4.5. Lý do (AIAG MSA 4th, Chương III §C)

- Bảng quyết định Effectiveness/Miss rate/False alarm rate (Acceptable ≥ 90 %/≤ 2 %/≤ 5 %; Marginal ≥ 80 %/≤ 5 %/≤ 10 %; Unacceptable < 80 %/> 5 %/> 10 %) là chuẩn AIAG, và đúng bảng in trên biểu mẫu QCC-06-155 v02 của nhà máy (đã xác nhận bằng chuỗi ký tự trong `ARR\Machine\1. …Process No 160….xlsx`). Miss rate là rủi ro của khách hàng (chấp nhận hàng lỗi), nên ngưỡng chặt nhất.
- Cổng Kappa bắt được trường hợp bảng AIAG đạt nhưng sự phù hợp vượt mức ngẫu nhiên thấp vì mẫu lệch lớp. Fixture A-K1 có 19 mẫu OK, 1 mẫu NG: Effectiveness 96,67 %, Miss 0, False alarm 3,51 % (đều Acceptable), nhưng Cohen kappa = 0,7333 → `NotEligible`.

## 5. Quy tắc chung cho mọi run (chạy trước §3 và §4)

### 5.1. Thứ tự

| Mã | Điều kiện | Kết quả |
|---|---|---|
| QR-C-01 | Run không tồn tại, không thuộc Study, hoặc loại run ≠ `Study.Type` | `NotEligible` |
| QR-C-02 | `Study.IsArchived = true` | `NotEligible` (`QR-C-ARCHIVED`) |
| QR-C-03 | `IsHistorical(run.SnapshotToken, Effective(study)) = true` | `NotEligible` (`QR-C-HISTORICAL`) |
| QR-C-04 | `AlgorithmVersion` không thuộc danh sách cho phép, hoặc (GR&R) `SpecificationVersion ≠ "SPEC-GRR-ANOVA v1.0"` | `NotEligible` (`QR-C-ALGO`) |
| QR-C-05 | Payload không đọc được, hoặc có giá trị không hữu hạn ở chỗ đặc tả đòi hữu hạn | `NotEvaluated` (`QR-C-INTEGRITY`) |

### 5.2. Thời điểm đánh giá

Đánh giá lại hàm quyết định **ở mỗi bước**: khi đề nghị phê duyệt, khi phê duyệt, khi tạo lệnh in và ngay trước khi gửi tới máy in (kể cả in lại). Kết quả khác `Eligible`/`RequiresConditionalApproval` ở bất kỳ bước nào sẽ hủy bước đó. Cơ chế giao dịch và outbox do solution-architect quyết định.

### 5.3. Phiên bản tiêu chí

Mỗi quyết định lưu `CriteriaVersion = "QR-PASS-CRITERIA v1.0"` và dấu vân tay SHA-256 của bộ tham số §3.3/§4.4 dưới dạng JSON chuẩn hóa (khóa sắp xếp, số dạng invariant). Đổi tham số sẽ đổi dấu vân tay. Đổi ngưỡng hay quy tắc thì phải tăng phiên bản đặc tả.

## 6. Ca biên

| # | Ca | Hành vi đề xuất |
|---|---|---|
| E1 | N/A ở %GRR hoặc ndc (Var_Total = 0, SD_GRR = 0, kiểm định tương tác 0/0) | Phân loại Not Evaluated → `NotEvaluated`. Không in. Fixture G-NE1, G-NE2 |
| E2 | Mẫu số 0 ở AR&R (không có mẫu chuẩn NG → Miss rate N/A; không có OK → False alarm N/A; kappa không xác định) | `NotEvaluated`. Fixture A-NE1 |
| E3 | Fixture chỉ có N/A (1 người, 1 lần thử, không chuẩn) | `NotEvaluated` với đủ các lý do. Fixture A-NE2 |
| E4 | ndc < 5 khi %GRR ∈ (27,14 %; 30 %] | Failed `CLS-NDC-LT5` → `NotEligible`. Fixture G-N5 |
| E5 | ndc thô 4,9999… | Lấy sàn = 4 → Failed. Không làm tròn lên |
| E6 | %GRR đúng 0,10 / đúng 0,30 | C.Passed → theo `AllowConditional` |
| E7 | %GRR thô 0,09999996: hiển thị `P4` là "10,0000%", nhưng phân loại Passed | Quyết định theo giá trị thô. Trang tra cứu hiển thị thêm giá trị thô `G9` khi giá trị đã làm tròn trùng một ngưỡng (0,10; 0,30; 0,02; 0,05; 0,80; 0,90; 0,75). Tương tự 0,30000004 hiển thị "30,0000%" nhưng Failed; kappa 0,7500004 hiển thị `F4` "0,7500" nhưng > 0,75 (đã kiểm `ToString` vi-VN trên .NET 10) |
| E8 | Không có LSL/USL, hoặc USL ≤ LSL | %Tolerance N/A. Mặc định không chặn (`RequireTolerance = false`). Nhãn và trang tra cứu ghi "%Tolerance: N/A" |
| E9 | Có tolerance, %Tol > 30 % trong khi phân loại Passed/C.Passed | `NotEligible` (`QR-G-TOL-GT30`). Heightgau: C.Passed, %Tol 60,02 % → không in kể cả khi bật `AllowConditional` |
| E10 | Phương sai âm bị cắt về 0 (cảnh báo) | Không chặn (đúng SPEC-GRR-ANOVA §11.3). Trang tra cứu liệt kê cảnh báo |
| E11 | Kappa/Agreement CI không có (< 10 mẫu, hoặc < 95 % lần lấy mẫu lại xác định được) | Không chặn khi `UseCiLowerBound = false`. CI hiển thị "N/A" |
| E12 | Kappa đúng 0,75 (ví dụ TA = 72, FA = 0, FR = 3, TR = 5) | `NotEligible` (so sánh chặt) |
| E13 | Miss đúng 2 %, False alarm đúng 5 % | Acceptable (bao gồm biên). Fixture A-B1, A-B3 |
| E14 | Run lịch sử (dữ liệu, cấu hình hoặc loại đã đổi) | `NotEligible`. Không in mới, không in lại |
| E15 | Chỉ sửa mô tả Study (tên, mã…) | Token phân tích không đổi (TASK-039) → run vẫn hiện hành → không ảnh hưởng |
| E16 | Study đã lưu trữ | `NotEligible`. Bỏ lưu trữ (nếu có chức năng) thì đánh giá lại |
| E17 | Run cùng snapshot nhưng phiên bản thuật toán cũ (`crossed-random-effects-1.0`) | Không bị coi là lịch sử (so sánh token không xét thuật toán) nhưng `NotEligible` (`QR-C-ALGO`). Phải phân tích lại để có run 1.1 |
| E18 | Hai run hiện hành cùng snapshot, khác thuật toán | Chỉ run có thuật toán trong danh sách cho phép được xét |
| E19 | Giá trị phân loại đã lưu khác kết quả phân loại lại (dữ liệu bị sửa bằng công cụ ngoài) | `NotEvaluated` (`QR-C-INTEGRITY`) và ghi kiểm toán. Trigger TASK-041 đã chặn UPDATE run. Đây là lớp phòng thủ thứ hai |
| E20 | Run trước TASK-035 (`ExecutedByUserId = null`) | Về thống kê không ảnh hưởng. Về bốn mắt: không kiểm được "người phê duyệt ≠ người chạy". Phân tích lại cùng snapshot và thuật toán sẽ trả về chính run cũ (chống trùng), nên không tự sửa được. Chuyển solution-architect (Q9) |
| E21 | AR&R thiếu chuẩn ở một phần mẫu | `NotEvaluated` (`QR-A-NE-STD-COVERAGE`). Fixture A-NE3 |
| E22 | AR&R 100 người đánh giá | Đánh giá đủ 101 phạm vi. Fixture A-L1 → `Eligible` |
| E23 | GR&R cấu hình tối đa (SPEC-GRR-LIMITS §7) | Hàm quyết định không phụ thuộc kích thước. Chỉ cần kết quả phân loại đúng như bộ chuẩn tối đa đã có |
| E24 | Đổi cấu hình tiêu chí sau khi đã in | Nhãn đã in giữ quyết định cũ (lưu cùng lệnh in). In mới và in lại thì đánh giá lại theo cấu hình mới |

## 7. Dữ liệu thống kê tối thiểu in kèm hoặc tra cứu qua QR

Nguyên tắc: **không đặt quy tắc làm tròn mới.** Dùng đúng định dạng đang có của trang Results cùng loại (vi-VN). Mọi quyết định dựa trên giá trị thô. Gợi ý cho solution-architect: nội dung mã QR chỉ nên chứa định danh (URL tra cứu nội bộ + `PrintJobId`/`RunId`), không mã hóa chỉ số thống kê. Như vậy nhãn không mang số liệu có thể lỗi thời hoặc bị giả, và trang tra cứu luôn đọc từ run bất biến.

| Nhóm | Trên nhãn (tối thiểu) | Trên trang tra cứu (thêm) | Định dạng |
|---|---|---|---|
| Định danh | Mã Study, loại (GR&R/AR&R), 8 ký tự đầu `RunId`, ngày chạy, kết quả ("ĐẠT" hoặc "ĐẠT CÓ ĐIỀU KIỆN") | `RunId` đầy đủ, `DatasetVersion`, thời điểm chạy UTC, `AlgorithmVersion`, `SpecificationVersion`, `CriteriaVersion` + dấu vân tay, mã quy tắc QR, người chạy, người phê duyệt, lý do chấp nhận có điều kiện (nếu có), trạng thái hiện tại (Hiện hành / Lịch sử / Đã lưu trữ) | Ngày `dd/MM/yyyy HH:mm:ss` UTC như `DisplayFormat` |
| GR&R | %GRR, ndc, %Tolerance Total GR&R (hoặc N/A), nhãn phân loại | ndc thô, mô hình đã chọn, LSL/USL/đơn vị, số mẫu × người × lần, cảnh báo | Tỷ lệ `P4`, ndc số nguyên, ndc thô `G9` |
| AR&R | Effectiveness, Miss rate, False alarm rate của hệ thống; Cohen kappa nhỏ nhất (trong hệ thống và từng người) | Bảng từng người đánh giá, Fleiss kappa, CI 95 %, số mẫu × người × lần, số mẫu chuẩn OK/NG | Tỷ lệ `P2`, kappa `F4` (như trang Results AR&R) |
| Ngưỡng | – | Khi giá trị đã làm tròn trùng một ngưỡng: hiển thị thêm giá trị thô `G9` (E7) | `G9` |

Tên chỉ số trên nhãn và trang tra cứu theo AIAG ("Miss rate", "False alarm rate", "Effectiveness"), kèm tên trong ứng dụng ("FAR", "FRR") để không nhầm.

## 8. Bất biến

1. **I-1 Một nhãn gắn với một quyết định gắn với một run.** Mỗi lệnh in tham chiếu đúng một `(RunId, SnapshotToken, AlgorithmVersion)` và một bản ghi quyết định bất biến (đầu vào thô, các mã quy tắc, kết quả, `CriteriaVersion`, dấu vân tay cấu hình, người/thời điểm phê duyệt).
2. **I-2 Run bất biến** (TASK-041). Hàm quyết định không ghi vào run.
3. **I-3 Khi dữ liệu phân tích của Study đổi** (số đo, đánh giá/chuẩn, cấu hình, loại), run cũ thành "lịch sử": không in mới, không in lại. Trang tra cứu nhãn cũ hiển thị **"Kết quả lịch sử: dữ liệu của nghiên cứu đã thay đổi sau lần phân tích này. Nhãn không còn hiệu lực cho in mới."** Muốn có nhãn mới phải phân tích lại (run mới), đánh giá lại và phê duyệt lại.
4. **I-4** Chỉ sửa mô tả không làm mất hiệu lực (E15).
5. **I-5** Lưu trữ Study: nhãn cũ hiển thị "Nghiên cứu đã lưu trữ", không in mới.
6. **I-6 Xác định:** cùng run và cùng `CriteriaVersion` + dấu vân tay luôn cho cùng kết quả. CI bootstrap AR&R có hạt giống cố định, và CI không tham gia quyết định khi `UseCiLowerBound = false`.
7. **I-7** Không bao giờ quyết định từ giá trị đã làm tròn, từ ô Excel nguồn, hay từ nội dung PDF/Excel đã phát hành. Chỉ dùng payload của run.
8. **I-8** Quyết định "đạt" không làm đổi `StudyStatus`, `DatasetVersion` hay dữ liệu đo.

## 9. Bộ ca kiểm chứng (cho QC và test Core sau này)

### 9.1. Nguồn và độ chính xác

- Thư mục: `D:\thuancoder\Report_progress_QC\Statistical_Validation\QR-PASS-CRITERIA\`.
- `qr_reference.js`: script tính lại độc lập bằng Node v24.14.0 (ANOVA theo SPEC-GRR-ANOVA v1.0, phân loại theo SPEC-MSA-CLASSIFICATION v1.0, chỉ số AR&R theo AIAG, hàm quyết định §3–§5). Không dùng mã ứng dụng. Chạy `node qr_reference.js <Heightgau.csv>` sẽ sinh lại các CSV và `expected_results.json`.
- Fixture tổng hợp sinh tất định từ công thức trong script. Heightgau lấy từ `tests/MSA.Analyzer.Tests/GRR/Heightgau.csv` (= `Statistical_Validation\GRR\GRR_Heightgau_Canonical_Data.csv`, người đo được thay bằng mã ẩn danh), LSL 0,32, USL 0,42.
- Kiểm tra chéo script: Heightgau khớp tham chiếu đã duyệt của TASK-020 (p tương tác 8,41396E−09; %GRR 14,42 %; ndc 9; %Tol 60,02 %; C.Passed).
- Đối chiếu với ứng dụng: harness `app_core_harness\` gọi `MSA.Analyzer.Core.dll` bản Release (SHA-256 `6160E156…5340`, build 26/12/2026 10:03, sau commit Core cuối `8543f9f`, HEAD `d7f7f48`). Kết quả lưu ở `app_core_output.txt`.
- Độ chính xác so sánh: GR&R sai số tương đối ≤ 1E−9 cho tỷ lệ và ndc thô. Phân loại và mã quy tắc khớp chính xác. AR&R tỷ lệ và kappa khớp chính xác (`double` từ số đếm nguyên). Mọi fixture GR&R cách ngưỡng ít nhất 0,0019 (G-P1-T3: 0,30191 so với 0,30), nên sai số dấu phẩy động không đổi được kết quả.

### 9.2. Bảng đối chiếu chỉ số (mong đợi = script độc lập, thực tế = Core của ứng dụng)

| Ca | Chỉ số | Mong đợi | Thực tế | Sai số | Kết quả |
|---|---|---|---|---|---|
| G-HG | %GRR / ndcRaw / %Tol GRR | 0,14420226442223158 / 9,67573578119931 / 0,6002110739842649 | 0,14420226442222947 / 9,675735781199453 / 0,600211073984256 | ≤ 1,5E−14 tương đối | PASS |
| G-HG | Phân loại | C.Passed `CLS-GRR-10TO30`, ndc 9, WITH_INTERACTION | như mong đợi | 0 | PASS |
| G-P1 | %GRR / ndcRaw | 0,003321313715048585 / 424,5284679514074 | 0,003321313715010782 / 424,52846795623935 | 1,1E−11 tương đối | PASS |
| G-P1 | Phân loại | Passed `CLS-GRR-LT10`, ndc 424, WITHOUT_INTERACTION | như mong đợi | 0 | PASS |
| G-P1-T1/T2/T3 | %Tol GRR (LSL/USL 9,8/10,2; 9,9/10,1; 9,95/10,05) | 0,0754773 / 0,1509547 / 0,3019093 | 0,07547733605889 / 0,15095467211778 / 0,30190934423556 | 1,1E−11 tương đối | PASS |
| G-C1 | %GRR / ndcRaw / phân loại | 0,1896256000131811 / 7,300794964263926 / C.Passed | 0,1896256000131824 / 7,300794964263875 / C.Passed | 7E−15 tương đối | PASS |
| G-N5 | %GRR / ndcRaw / phân loại | 0,27522156188203034 / 4,925293479401195 / Failed `CLS-NDC-LT5` ndc 4 | 0,2752215618820296 / 4,925293479401209 / như mong đợi | 3E−15 tương đối | PASS |
| G-NE1 (hằng số) | phân loại | Not Evaluated `CLS-NE-MISSING`, không có mô hình | như mong đợi | – | PASS |
| G-NE2 (SD_GRR = 0) | phân loại | Not Evaluated `CLS-NE-MISSING`, không có mô hình (0/0) | như mong đợi | – | PASS |
| A-P1 | Eff / Miss / FA / Cohen / Fleiss (hệ thống) | 1 / 0 / 0 / 1 / 1 | như mong đợi | 0 | PASS |
| A-M1 | hệ thống; A2 | 0,98889 / 0 / 0,02222 / 0,97778 / 0,95553; A2 FA = 0,0666667 | như mong đợi | 0 | PASS |
| A-F1 | hệ thống; A3 | Miss 0,0222222; A3 Miss 0,0666667 | như mong đợi | 0 | PASS |
| A-K1 | Cohen (hệ thống, mỗi người) / Fleiss | 0,7333333333333333 / 1 | như mong đợi | 0 | PASS |
| A-NE1 | Miss / Cohen / Fleiss | N/A / N/A / N/A (Eff 1, FA 0) | như mong đợi | – | PASS |
| A-NE2 | mọi chỉ số | N/A, 0/20 mẫu có chuẩn | như mong đợi | – | PASS |
| A-NE3 | mẫu có chuẩn | 19/20 | như mong đợi | – | PASS |
| A-NE4 | số mẫu | 9 | như mong đợi | – | PASS |
| A-B1 | A1 Miss | 0,02 (3/150) | 0,02 | 0 | PASS |
| A-B2 | A1 Miss | 0,02666… (4/150) | như mong đợi | 0 | PASS |
| A-B3 | A1 False alarm | 0,05 (3/60) | 0,05 | 0 | PASS |
| A-L1 (100 người, 6000 dòng) | hệ thống; A100 | Eff 0,9998333 / FA 0,000333 / Cohen 0,9996667 / Fleiss 0,9993333; A100 FA 0,0333333 | như mong đợi | 0 | PASS |

### 9.3. Quyết định QR mong đợi (hàm chưa được cài đặt: NOT VERIFIED trên ứng dụng)

Mặc định: `AllowConditional = false`, `ToleranceGate = true`, `RequireTolerance = false`, `Arr.Enabled = true` (bật riêng cho kiểm thử; mặc định sản phẩm là `false` → mọi ca A-* cho `NotEvaluated` `QR-A-NE-SPEC`).

| Ca | Mặc định | Khi `AllowConditional = true` | Quy tắc |
|---|---|---|---|
| G-P1 (không LSL/USL) | Eligible | Eligible | QR-G-PASS (E8: %Tol N/A) |
| G-P1-T1 (%Tol 7,55 %) | Eligible | Eligible | QR-G-PASS |
| G-P1-T2 (%Tol 15,10 %) | NotEligible | RequiresConditionalApproval | QR-G-COND-DISABLED / QR-G-COND |
| G-P1-T3 (%Tol 30,19 %) | NotEligible | NotEligible | QR-G-TOL-GT30 |
| G-C1 (C.Passed, không LSL/USL) | NotEligible | RequiresConditionalApproval | QR-G-COND-DISABLED / QR-G-COND |
| G-HG (C.Passed, %Tol 60,02 %) | NotEligible | NotEligible | QR-G-TOL-GT30 |
| G-N5 | NotEligible | NotEligible | Failed CLS-NDC-LT5 |
| G-NE1, G-NE2 | NotEvaluated | NotEvaluated | QR-G-02 |
| G-P1 với `RequireTolerance = true` | NotEvaluated | NotEvaluated | QR-G-TOL-NA |
| A-P1, A-B1, A-B3, A-L1 | Eligible | Eligible | QR-A-PASS |
| A-M1 (A2 Marginal theo FA), A-B2 (A1 Marginal theo Miss) | NotEligible | RequiresConditionalApproval | QR-A-COND-DISABLED / QR-A-MARGINAL |
| A-F1 (A3 Unacceptable theo Miss) | NotEligible | NotEligible | QR-A-FAIL-AIAG-TABLE |
| A-K1 | NotEligible | NotEligible | QR-A-FAIL-KAPPA |
| A-NE1 | NotEvaluated | NotEvaluated | QR-A-NE-METRIC-NA, QR-A-NE-KAPPA-NA |
| A-NE2 | NotEvaluated | NotEvaluated | STD-COVERAGE, DESIGN-TRIALS, DESIGN-APPRAISERS, METRIC-NA, KAPPA-NA |
| A-NE3 | NotEvaluated | NotEvaluated | QR-A-NE-STD-COVERAGE |
| A-NE4 (9 mẫu) | NotEvaluated | NotEvaluated | QR-A-NE-DESIGN-PARTS |

### 9.4. Ca đơn vị (không cần dữ liệu thô, đưa trực tiếp vào hàm quyết định)

Đầu vào đơn vị không bắt buộc thỏa đồng nhất thức ndc–%GRR ở §3.4. Chúng chỉ dùng để thử các nhánh quy tắc. Các trường không nêu lấy giá trị đạt (run hiện hành, thiết kế 10 × 3 × 3, không LSL/USL, Fleiss > 0,75).

| Ca | Đầu vào | Mong đợi (mặc định) |
|---|---|---|
| U-G1 | g = 0,0999999, ndcRaw = 14,1 | Eligible |
| U-G2 | g = 0,10, ndcRaw = 14 | NotEligible (C.Passed). Bật điều kiện: RequiresConditionalApproval |
| U-G3 | g = 0,30, ndcRaw = 5 | như U-G2 |
| U-G4 | g = 0,30000004, ndcRaw = 5,1 | NotEligible (CLS-GRR-GT30) |
| U-G5 | g = 0,28, ndcRaw = 4,9999 | NotEligible (CLS-NDC-LT5) |
| U-G6 | g = null hoặc NaN | NotEvaluated |
| U-G7 | Status đã lưu "Passed" nhưng phân loại lại ra C.Passed | NotEvaluated (QR-C-INTEGRITY) |
| U-T1/T2/T3 | Passed, %Tol = 0,10 / 0,30 / 0,3000001 | NotEligible (điều kiện) / NotEligible (điều kiện) / NotEligible (TOL-GT30) |
| U-K1 | TA = 72, FA = 0, FR = 3, TR = 5 cho mọi phạm vi (Cohen = 0,75 chính xác; FA 4 %) | NotEligible (QR-A-FAIL-KAPPA) |
| S-1 | Run đã lịch sử (sửa số đo sau khi chạy) | NotEligible (QR-C-HISTORICAL) |
| S-2 | Study đã lưu trữ | NotEligible (QR-C-ARCHIVED) |
| S-3 | Run `crossed-random-effects-1.0` | NotEligible (QR-C-ALGO) |
| S-4 | Chỉ sửa tên Study sau khi chạy | Kết quả như trước khi sửa |
| S-5 | Sửa dữ liệu rồi phân tích lại | Run cũ NotEligible, run mới được đánh giá độc lập |
| S-6 | Run GR&R gắn với Study AR&R | NotEligible (QR-C-01) |
| S-7 | Đổi `Grr.ToleranceGate` | Dấu vân tay đổi. Quyết định đã lưu của lệnh in cũ không đổi |

## 10. Câu hỏi cho Project Owner (mặc định đang áp dụng ghi trong ngoặc)

1. **Q1.** `C.Passed` (GR&R) và `Marginal` (AR&R) có được in QR không? Khuyến nghị: **không** theo mặc định. Nếu bật thì bắt buộc người phê duyệt ghi lý do, nhãn ghi "ĐẠT CÓ ĐIỀU KIỆN". (Mặc định: tắt. Chờ Project Owner xác nhận.)
2. **Q2.** Khi Study có LSL/USL, có chặn in nếu %Tolerance Total GR&R > 30 % và coi 10–30 % là có điều kiện không? Khuyến nghị: **có** (Heightgau là ví dụ: 60 % dung sai). (Mặc định: bật.)
3. **Q3.** Có bắt buộc LSL/USL để in QR GR&R không? Khuyến nghị: **không bắt buộc**, ghi "%Tolerance: N/A" trên nhãn. Bật nếu mọi thiết bị dán nhãn đều dùng để phân loại theo dung sai. (Mặc định: không.)
4. **Q4.** Chỉ cho in QR AR&R sau khi có SPEC-ARR được duyệt và kiểm chứng độc lập với dữ liệu nhà máy? Khuyến nghị: **có**. Tôi sẽ soạn SPEC-ARR-AGREEMENT v1.0 nếu bạn đồng ý. (Mặc định: AR&R tắt.)
5. **Q5.** Số mẫu tối thiểu AR&R: 10 (biểu mẫu nhà máy) hay 50 (ví dụ AIAG)? Khuyến nghị: **10** làm sàn, cảnh báo trên trang tra cứu khi < 50. (Mặc định: 10.)
6. **Q6.** Cổng Kappa: Cohen so với chuẩn > 0,75 cho hệ thống và từng người, và Fleiss > 0,75? Khuyến nghị: **có cả hai**. (Mặc định: có.)
7. **Q7.** Có dùng cận dưới CI 95 % thay giá trị điểm không? Khuyến nghị: **không**. AIAG dùng giá trị điểm, và với 10–20 mẫu thì cận dưới hầu như luôn trượt. (Mặc định: không.)
8. **Q8.** Nhãn đã dán mà run thành lịch sử: chỉ báo "không còn hiệu lực" khi tra cứu, hay phải thu hồi nhãn vật lý? Khuyến nghị: trang tra cứu báo rõ; quy trình thu hồi do nhà máy quy định. Chờ Project Owner xác nhận.
9. **Q9.** Run cũ (thuật toán 1.0, hoặc không có người chạy trước TASK-035): không in, phải phân tích lại. Run không có người chạy cần solution-architect xử lý vì cơ chế chống trùng trả về chính run cũ. Khuyến nghị: **không in** các run này.
10. **Q10.** Thiết kế GR&R tối thiểu để in QR là 10 mẫu × 2 người × 2 lần? Khuyến nghị: **có**. (Mặc định: có.)

## 11. NOT VERIFIED

- Hàm quyết định QR chưa được cài đặt. Cột "quyết định QR" ở §9.3 chỉ được tính bằng script độc lập, chưa kiểm trên ứng dụng.
- Số trang AIAG MSA 4th ed. chưa đối chiếu với bản in; chỉ dẫn mức chương/mục. Ngưỡng Kappa > 0,75 lấy theo AIAG. Biểu mẫu QCC-06-155 v02 chỉ có bảng Effectiveness/Miss/False alarm; ngưỡng Kappa của nhà máy chưa xác định.
- Bộ tính AR&R chưa được kiểm chứng với workbook nhà máy (chưa có SPEC-ARR). Đối chiếu ở §9.2 chỉ chứng minh ứng dụng khớp định nghĩa AIAG trên fixture tổng hợp.
- Định dạng vi-VN (`P4`, `P2`, `F4`, `G9`) chỉ kiểm trên máy này (.NET 10, Windows 11), chưa kiểm trên máy chủ nhà máy.
- Câu "AR&R có quyết định riêng" ở ADR-007 §1 chưa tìm được tài liệu nguồn. Mã hiện tại không có phân loại AR&R.
- Nhãn in thật, máy in, kích thước nhãn, khả năng quét QR: ngoài phạm vi tài liệu này.

## 12. Quan sát ngoài phạm vi (không tự sửa)

- **OBS-1:** `scope.md` và `acceptance-classification-v1.0.md` §Integration boundary còn ghi bộ tính "throws NotImplementedException". `TASK-020-development-verification.md` ghi `crossed-random-effects-1.0`, trong khi mã hiện tại là 1.1. Tôi sẽ cập nhật trong lượt tài liệu kế tiếp.
- **OBS-2 (TASK-025):** AR&R hiển thị không đồng nhất: trang Results dùng `P2`/`F4`, báo cáo PDF/Excel dùng `P4`/`G9`. Giá trị thô giống nhau, chỉ khác số chữ số. Cần Project Owner chọn một (khuyến nghị: thống nhất `P4`/`F4`), sau đó giao developer.
- **OBS-3:** Trang Results và báo cáo AR&R chưa hiển thị Effectiveness (`DecisionAgreement`) và chưa ghi tên AIAG (Miss rate, False alarm rate) bên cạnh FAR/FRR. Cần thêm khi cài đặt QR (yêu cầu cho developer sau khi đặc tả được duyệt).
- **OBS-4:** Ứng dụng không tính Cohen kappa theo cặp người đánh giá (A-B, B-C, C-A) như biểu mẫu nhà máy. Xử lý trong SPEC-ARR.

## 13. Tài liệu tham chiếu

- AIAG, *Measurement Systems Analysis Reference Manual*, 4th ed., 2010. Chương II §D (tiêu chí chấp nhận GR&R, ndc); Chương III §B (GR&R biến, ANOVA); Chương III §C (nghiên cứu thuộc tính: phân tích bảng chéo, Kappa, bảng Effectiveness/Miss rate/False alarm rate).
- Minitab, *Attribute Agreement Analysis*, mục Methods and formulas (Fleiss kappa, Cohen kappa, đánh giá so với chuẩn).
- Cohen J. (1960), A coefficient of agreement for nominal scales, *Educ. Psychol. Meas.* 20:37–46. Fleiss J.L. (1971), Measuring nominal scale agreement among many raters, *Psychol. Bull.* 76:378–382. Wilson E.B. (1927), *JASA* 22:209–212.
- Nội bộ: SPEC-MSA-CLASSIFICATION v1.0; SPEC-GRR-ANOVA v1.0; SPEC-GRR-LIMITS v1.0; ADR-002; ADR-003 §4.1.1; ADR-007; TASK-039; TASK-041; biểu mẫu nhà máy QCC-06-155 v02 (`MSA_Reference_Data\ARR\Machine\1. … Process No 160 ….xlsx`).

## 14. Lịch sử phiên bản

| Phiên bản | Ngày | Người | Nội dung |
|---|---|---|---|
| 1.0 | 26/12/2026 | msa-statistician | Bản đề xuất đầu tiên (TASK-038). Chờ Project Owner duyệt |
