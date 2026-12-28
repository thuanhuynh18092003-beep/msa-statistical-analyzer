# QR-PASS-CRITERIA v1.3 — Tiêu chí "đạt" để được tạo tem QR (GR&R và AR&R)

| Mục | Nội dung |
|---|---|
| Trạng thái | **Bản 1.1: APPROVED 26/12/2026 (Project Owner).** Căn cứ: dòng "Project Owner quyết định trực tiếp về TASK-038" ngày 26/12/2026 trong `Report_progress\TASK-027\TASK-027_Quyet_dinh_Project_Owner.md`: (1) bản đầu tạo tem trên web/PDF, không gửi lệnh tới máy in; (2) duyệt thư viện QR `Net.Codecrete.QrCodeGenerator`; (3) giữ toàn bộ mặc định PO-QR-01..24, trong đó PO-QR-01..10 là Q1–Q10 và PO-QR-11, PO-QR-12 là OBS-2, OBS-3 của tài liệu này (câu trả lời ở §10). Ghi trạng thái theo căn cứ trên; msa-statistician không tự duyệt. **Bản 1.2 (27/12/2026): APPROVED 27/12/2026** (điều phối viên ghi duyệt theo ủy quyền Project Owner 16–17/12 và 25/12/2026; căn cứ: dòng 27/12/2026 "Lượt tài liệu solution-architect sau TASK-033" và dòng duyệt QR-PASS-CRITERIA v1.2 trong `TASK-027_Quyet_dinh_Project_Owner.md`). Bản 1.2 chỉ sửa văn bản: múi giờ của ngày trên tem và trang tra cứu (§7.1, §7.2, OBS-5), theo quyết định của điều phối viên ngày 27/12/2026 (theo ủy quyền Project Owner); ghi chú làm rõ dưới bảng §3.2 (QS-S1, QS-S2 của ADR-007 §34). Quy tắc quyết định, ngưỡng, tham số và `CriteriaVersion` của bản 1.1 APPROVED giữ nguyên, vẫn hiệu lực (§5.3). **Bản 1.3 (28/12/2026): APPROVED 28/12/2026 (điều phối viên theo ủy quyền Project Owner)**. Chỉ làm rõ xử lý payload hỏng (§5.1.1, §5.4; BUG-085, BUG-086) và cập nhật trạng thái công việc; không đổi ngưỡng, công thức hay kết quả của run lành |
| Phiên bản | 1.3 (28/12/2026). Giữ tên tệp `QR-PASS-CRITERIA-v1.0.md` để không gãy liên kết. Bản 1.0: commit `35a1f26`. Bản 1.1: commit `4240f5b` (tag `accept/TASK-038`). Lịch sử ở §14 |
| Người soạn | msa-statistician |
| Thuộc | TASK-038 (đặc tả in QR, chỉ tài liệu). Trả lời câu hỏi 1 của ADR-007 §2. Đặc tả tổng `docs/specs/SPEC-QR-PRINT-v1.0.md` (bản 1.1, chế độ tem web/PDF) do solution-architect viết, tham chiếu tài liệu này là **[CRIT]**. Thiết kế kỹ thuật bản đầu: ADR-007 Phần C §26–§33 |
| Thuật ngữ (v1.1) | **Tem**: bản ghi tem bất biến (mã tem ngẫu nhiên, bản chụp nội dung `ContentJson`) do ứng dụng tạo khi phê duyệt hoặc in lại. **Mở/tải tem**: mở trang tem để in bằng trình duyệt, hoặc tải PDF khổ tem/A4. **In lại**: tạo tem mới (mã mới), tem cũ thành "Đã thay thế". Bản đầu **không** có lệnh in, hàng đợi in hay bước gửi tới máy in ([SPEC] §0); ứng dụng không biết tem đã ra giấy hay chưa |
| Dựa trên | SPEC-MSA-CLASSIFICATION v1.0 (`acceptance-classification-v1.0.md`, APPROVED 16/11/2026); SPEC-GRR-ANOVA v1.0 (APPROVED); SPEC-GRR-LIMITS v1.0; ADR-002 (PO-A6: phê duyệt bốn mắt bắt buộc; quyền `result.approve`, `qr.print`); ADR-003 §4.1.1 và TASK-039 (token dữ liệu phân tích); TASK-041 (run chỉ thêm); SPEC-QR-PRINT v1.1 và ADR-007 Phần C (chế độ tem web/PDF, từ bản 1.1) |
| Mã đã đọc | `main` = `d7f7f48`: `Core/GRR/GrrAcceptanceClassificationService.cs`, `GrrAnovaCalculator.cs`, `GrrResult.cs`, `Core/ARR/AttributeAgreementCalculator.cs`, `AttributeResult.cs`, `AttributeBootstrap.cs`, `Infrastructure/Services/StudyTokens.cs`, `Web/Reporting/AnalysisReport.cs`, `Web/Pages/GRR/Results.cshtml`, `Web/Pages/ARR/Results.cshtml`. Không sửa `src/` hay `tests/` |
| Quyết định của Project Owner | Bản 1.0 lấy **phương án bảo thủ** làm mặc định cho mỗi điểm nghiệp vụ, cấu hình được. Ngày 26/12/2026 Project Owner giữ toàn bộ các mặc định đó (§10). Các ghi chú "chờ Project Owner xác nhận" của bản 1.0 đã được thay bằng câu trả lời |
| Dữ liệu chuẩn | `D:\thuancoder\Report_progress_QC\Statistical_Validation\QR-PASS-CRITERIA\` (fixture CSV, `qr_reference.js`, `expected_results.json`, `app_core_output.txt`) |

## 0. Tóm tắt

- Đạt về thống kê là điều kiện **cần**, chưa phải điều kiện **đủ** để có tem QR. Tem đầu tiên chỉ được tạo sau khi được phê duyệt bốn mắt (ADR-002 PO-A6), trong cùng giao dịch với phê duyệt. Luồng phê duyệt, tạo tem, mở/tải tem và in lại do solution-architect thiết kế ([SPEC] §3).
- **GR&R, mặc định:** đủ điều kiện tạo tem QR chỉ khi phân loại là **`Passed`** (`CLS-GRR-LT10`: ndc ≥ 5 và %GRR < 10 %), run **hiện hành**, Study **chưa lưu trữ**, phiên bản thuật toán nằm trong danh sách cho phép, và (khi có LSL/USL hợp lệ) %Tolerance của Total GR&R **< 10 %**.
- **`C.Passed`, mặc định: KHÔNG tạo tem** (PO-QR-01). Nếu sau này bật `AllowConditional`, `C.Passed` chỉ được tạo tem sau khi người phê duyệt ghi lý do chấp nhận có điều kiện. Tem khi đó ghi "ĐẠT CÓ ĐIỀU KIỆN".
- **AR&R, mặc định: TẮT tem QR** (PO-QR-04) cho đến khi có đặc tả AR&R được duyệt và kiểm chứng độc lập. Hiện chưa có. Tiêu chí đề xuất (§4) dùng bảng quyết định của AIAG MSA 4th, khớp biểu mẫu nhà máy QCC-06-155 v02: Effectiveness ≥ 90 %, Miss rate ≤ 2 %, False alarm rate ≤ 5 % cho **toàn hệ thống và từng người đánh giá**. Thêm cổng Kappa: Cohen so với chuẩn > 0,75 và Fleiss > 0,75.
- `Not Evaluated`, `Failed`, mọi chỉ số N/A, run lịch sử, Study lưu trữ, phiên bản thuật toán cũ: **không bao giờ** được tạo tem, mở/tải tem hay in lại.
- Không đổi công thức, ngưỡng phân loại hay quy tắc làm tròn đã duyệt. Quyết định luôn dùng **giá trị thô đã lưu trong run**, không dùng giá trị đã làm tròn để hiển thị.

## 1. Thuật ngữ và kết quả của hàm quyết định

Hàm quyết định (đề xuất đặt trong Core theo ADR-007 §4.1, tên gợi ý `QrEligibilityService`) nhận một run đã lưu, trạng thái Study và cấu hình tiêu chí. Hàm trả về một trong bốn kết quả:

| Kết quả | Ý nghĩa | Được tạo tem, mở/tải tem, in lại? |
|---|---|---|
| `Eligible` | Đạt thống kê, không cần điều kiện thêm | Có, sau phê duyệt bốn mắt thông thường |
| `RequiresConditionalApproval` | Chấp nhận có điều kiện (GR&R `C.Passed`/tolerance 10–30 %, AR&R `Marginal`), và `AllowConditional = true` | Có, chỉ khi lần phê duyệt đang hiệu lực có lý do chấp nhận có điều kiện |
| `NotEligible` | Không đạt, hoặc trạng thái run/Study không cho phép | Không |
| `NotEvaluated` | Thiếu dữ liệu, chỉ số N/A, dữ liệu run không toàn vẹn, hoặc tính năng đang tắt | Không |

Mỗi kết quả kèm: mã quy tắc đã áp dụng (`QR-…`), danh sách lý do, phiên bản tiêu chí (§5.3) và dấu vân tay cấu hình (§5.3).

Hàm quyết định chỉ trả lời câu hỏi thống kê và trạng thái run/Study. Các điều kiện quy trình (bốn mắt, người chạy xác định `QR-P-NO-EXECUTOR`, phê duyệt hoặc tem đã bị thu hồi, tem đã bị thay thế, giới hạn tần suất) thuộc Infrastructure theo [SPEC] §3.3, §3.8, không thuộc tài liệu này và không vào dấu vân tay §5.3.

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

**Ghi chú (v1.2, QS-S1/QS-S2 của ADR-007 §34): LSL/USL hợp lệ nhưng `ToleranceRatio(Total GR&R)` = null.** "Tolerance hợp lệ" ở QR-G-05..08 nghĩa là `Lsl`, `Usl` đã lưu trong run đều có giá trị và `Usl > Lsl`. Khi đó, nếu `ToleranceRatio` của Total GR&R là null, hàm quyết định coi %Tolerance là +∞ và áp **QR-G-05**: `NotEligible`, mã `QR-G-TOL-GT30`. Kết quả, mã quy tắc, fixture §9 và `CriteriaVersion` không đổi; chỉ câu lý do hiển thị khác (ADR-007 §34 mục 2, câu ở cuối ghi chú này).

- **Nguyên nhân duy nhất trong bộ tính hiện hành** (`GrrAnovaCalculator`, thuật toán `crossed-random-effects-1.1`, đọc tại `f58613b`): giá trị `6·σ_GRR / (USL − LSL)` (σ_GRR = √σ²_GRR) vượt `double` hữu hạn lớn nhất (≈ 1,80 × 10³⁰⁸), tức phép chia cho ra +∞, và bộ tính đổi thành null kèm cảnh báo "%Tolerance của Total GR&R vượt phạm vi biểu diễn". Không có đường nào khác: σ²_GRR = repeatability + reproducibility luôn hữu hạn và ≥ 0 (tổng bình phương đã được kiểm hữu hạn), nên tử số `6·σ_GRR` hữu hạn; mẫu số `USL − LSL` là hiệu `decimal` chính xác rồi đổi sang `double`, luôn hữu hạn và ≥ 10⁻²⁸ (số chuẩn, không phải số dưới chuẩn) khi `Usl > Lsl`; 0/T = 0 không cho NaN. Khi `USL − LSL` không hợp lệ thì tolerance của bộ tính là null, nhưng khi đó run cũng không thỏa "tolerance hợp lệ" ở trên, nên không rơi vào trường hợp này.
- **Trên dữ liệu nhập qua ứng dụng, trường hợp này không xảy ra được.** Số đo và LSL/USL là `decimal` (tối đa ≈ 7,92 × 10²⁸, bước nhỏ nhất 10⁻²⁸). Kiểm độc lập (Node v24, 27/12/2026): sau khi trừ gốc, biên độ dữ liệu ≤ 1,59 × 10²⁹; mọi tổng bình phương ≤ N·R² nên σ²_GRR ≤ 2R² (repeatability) + 2R² (operator) + 4R² (tương tác) = 8R² và %Tolerance lớn nhất ≈ 6·√8·R/10⁻²⁸ ≈ 2,7 × 10⁵⁸, nhỏ hơn rất nhiều so với 1,8 × 10³⁰⁸. Muốn tràn số cần σ_GRR > 3,0 × 10²⁷⁹ với khoảng dung sai nhỏ nhất. Như vậy null chỉ có thể xuất hiện khi gọi trực tiếp API `double` của Core với giá trị cực trị (ví dụ khoảng dung sai dưới chuẩn 5 × 10⁻³²⁴ và σ_GRR > 1,5 × 10⁻¹⁶), hoặc khi payload đã lưu không còn nhất quán. Test đơn vị của TASK-044 cho trường hợp này phải đưa trực tiếp `ToleranceRatio = null` vào hàm quyết định, không cần dựng dữ liệu đo.
- **Về thống kê:** tràn số nghĩa là giá trị đúng của %Tolerance còn lớn hơn 1,8 × 10³⁰⁸, tức chắc chắn > 0,30. Coi là +∞ cho đúng phía của ngưỡng QR-G-05; không phải phỏng đoán. Vì vậy `QR-G-TOL-GT30` (`NotEligible`) là kết quả đúng tinh thần QR-G-05, đồng thời đóng an toàn: run không bao giờ thành `Eligible`. Nếu nguyên nhân là payload không nhất quán, kết quả cũng không cho tạo tem (giống `QR-C-INTEGRITY` về hệ quả, chỉ khác mã). Đổi sang `NotEvaluated`/`QR-C-INTEGRITY` là đổi quy tắc, cần Project Owner chấp thuận; msa-statistician **không** đề nghị đổi.
- **Câu lý do (đề nghị thay câu ở ADR-007 §34 mục 2, gạch đầu dòng thứ hai).** Câu cũ "thường do khoảng dung sai (USL − LSL) quá nhỏ so với độ biến thiên của hệ đo" đúng về mặt tỷ số (tràn số đúng là σ_GRR quá lớn so với USL − LSL), nhưng chữ "thường" và gợi ý nguyên nhân dễ gây hiểu lầm: trên dữ liệu nhập qua ứng dụng trường hợp này không xảy ra, nên khi gặp nó thì nguyên nhân hay gặp hơn là dữ liệu hoặc cấu hình bất thường. Câu đề nghị, trung tính:
  > "Không tính được %Tolerance của Total GR&R: giá trị vượt giới hạn biểu diễn số (lớn hơn rất nhiều so với 30 %). Hệ thống xử lý như %Tolerance lớn hơn 30 % nên không tạo tem QR. Kiểm lại LSL, USL, đơn vị đo và số đo của Study."

### 3.3. Tham số cấu hình GR&R và mặc định

| Tham số | Mặc định | Ghi chú |
|---|---|---|
| `Grr.AllowConditional` | `false` | Project Owner giữ mặc định 26/12/2026 (Q1, PO-QR-01) |
| `Grr.ToleranceGate` | `true` (áp dụng QR-G-05 và nhánh tolerance của QR-G-08 khi có LSL/USL hợp lệ) | Project Owner giữ mặc định (Q2, PO-QR-02) |
| `Grr.RequireTolerance` | `false` | Project Owner giữ mặc định (Q3, PO-QR-03) |
| `Grr.MinParts` / `MinOperators` / `MinTrials` | 10 / 2 / 2 | Thiết kế điển hình của AIAG (10 mẫu, 2–3 người, 2–3 lần). Thấp hơn vẫn phân tích được (SPEC-GRR-LIMITS cho tối thiểu 2), nhưng không được tạo tem QR. Project Owner giữ mặc định (Q10, PO-QR-10) |
| `Grr.AllowedAlgorithmVersions` | `["crossed-random-effects-1.1"]` | Chỉ phiên bản đang chạy. Thêm phiên bản mới cần msa-statistician duyệt |

Ngưỡng 0,10/0,30 và ndc ≥ 5 **không** là tham số cấu hình. Chúng thuộc SPEC-MSA-CLASSIFICATION v1.0 đã duyệt.

### 3.4. Lý do (AIAG MSA 4th, Chương II §D và Chương III §B)

- AIAG: %GRR < 10 % là chấp nhận được. 10–30 % "có thể chấp nhận" tùy tầm quan trọng của ứng dụng, giá thiết bị, chi phí sửa chữa…, và cần được khách hàng hoặc người có thẩm quyền chấp thuận. > 30 % là không chấp nhận được. ndc nên ≥ 5. Tem QR "đạt" dán lên thiết bị là một tuyên bố không kèm điều kiện. Vì vậy mặc định chỉ `Passed`, còn `C.Passed` phải có quyết định có lý do của một người (tương ứng với "cần chấp thuận" của AIAG).
- Cổng tolerance: AIAG dùng %Tolerance khi hệ đo dùng để phân loại sản phẩm theo dung sai. Bộ phân loại đã duyệt chỉ xét %Study Variation. Hệ đo có thể "Passed/C.Passed" theo biến thiên quá trình nhưng vẫn quá thô so với dung sai. Ví dụ Heightgau: %GRR 14,42 % (C.Passed), nhưng %Tolerance 60,02 %. Cổng này **không** đổi phân loại hiển thị. Nó chỉ chặn tạo tem QR (và mở/tải, in lại).
- Hệ quả toán học, dùng để kiểm tra chéo: vì phương sai tổng = GRR + Part-to-Part (đã cắt về 0), ta có `ndcRaw = 1,41·√(1−g²)/g` với `g = GrrRatio`. Do đó ndc < 5 ⇔ g > 0,271414. `Passed` (g < 0,10) luôn có ndcRaw > 14,03, nên `CLS-NDC-LT5` chỉ có tác dụng trong dải 27,14 %–30 % (fixture G-N5) và trên 30 %.

## 4. Tiêu chí AR&R

### 4.1. Điều kiện tiên quyết (chặn toàn bộ nhánh AR&R)

- `Arr.Enabled = false` (mặc định) khi chưa đủ hai điều kiện: (a) có `SPEC-ARR-AGREEMENT v1.0` được Project Owner duyệt, định nghĩa chính thức các chỉ số ở §2; (b) có kiểm chứng độc lập bộ tính AR&R với dữ liệu nhà máy (gợi ý `MSA_Reference_Data\ARR\Machine\1. … Process No 160 …` và `ARR\Operator\1. … Process 1470 …`). Khi tắt, mọi run AR&R cho kết quả `NotEvaluated` (`QR-A-NE-SPEC`).
- Lý do: bộ tính AR&R chưa có đặc tả thống kê được duyệt và chưa được đối chiếu với nguồn ngoài (chỉ có test đơn vị của developer). Tạo tem "đạt" dựa trên phép tính chưa kiểm chứng trái với nguyên tắc 5 của CLAUDE.md. Project Owner đồng ý (PO-QR-04). [SPEC] v1.1 §0 xếp tem QR AR&R ngoài phạm vi bản đầu; tem bản đầu chỉ có tiêu đề `MSA GR&R` ([SPEC] §4.2). Các mục AR&R dưới đây giữ để dùng khi mở việc SPEC-ARR-AGREEMENT.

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
| `Arr.Enabled` | `false` | Đến khi đủ §4.1. Project Owner giữ mặc định (Q4, PO-QR-04) |
| `Arr.AllowConditional` | `false` | Q1, PO-QR-01 |
| `Arr.MinParts` | 10 | Biểu mẫu nhà máy ghi "10+ parts". Bootstrap CI của ứng dụng cũng cần ≥ 10. AIAG minh họa với 50 mẫu. Trang tra cứu cảnh báo khi < 50. Project Owner giữ mặc định (Q5, PO-QR-05) |
| `Arr.MinTrials` / `MinAppraisers` | 2 / 2 | Cần ≥ 2 lần thử cho đồng thuận nội bộ, ≥ 2 người cho Fleiss |
| `Arr.KappaMin` | 0,75 (so sánh `>`) | AIAG: > 0,75 tốt, < 0,40 kém. Q6, PO-QR-06 |
| `Arr.RequireFleiss` | `true` | Ứng dụng không tính Cohen theo cặp người (A-B, B-C, C-A) như biểu mẫu nhà máy. Fleiss là chỉ số thay thế gần nhất. Q6, PO-QR-06 |
| `Arr.UseCiLowerBound` | `false` | CI 95 % chỉ để tham khảo. Q7, PO-QR-07 |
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

#### 5.1.1. Làm rõ QR-C-04 và QR-C-05 khi payload hỏng (v1.3, BUG-085)

`AlgorithmVersion` là cột riêng của run, đọc được cả khi payload hỏng. `SpecificationVersion` nằm **trong** payload. Vế "`SpecificationVersion ≠ …`" của QR-C-04 chỉ có nghĩa khi payload đọc được: không biết phiên bản đặc tả không phải là khác phiên bản. Sau QR-C-01..03, thứ tự chính xác là:

| Bước | Điều kiện | Kết quả |
|---|---|---|
| 1 (QR-C-04, vế thuật toán) | Cột `AlgorithmVersion` không thuộc danh sách cho phép, **dù payload đọc được hay không** | `NotEligible`, `QR-C-ALGO` |
| 2 (QR-C-05, vế payload) | Payload không đọc được (§5.4) | `NotEvaluated`, `QR-C-INTEGRITY` |
| 3 (QR-C-04, vế đặc tả; chỉ GR&R) | Payload đọc được, `SpecificationVersion ≠ "SPEC-GRR-ANOVA v1.0"` | `NotEligible`, `QR-C-ALGO` |
| 4 (QR-C-05, vế giá trị) | Giá trị không hữu hạn hoặc không nhất quán | `NotEvaluated`, `QR-C-INTEGRITY` |

- Bước đầu tiên khớp quyết định và chỉ trả **một** mã. Payload hỏng **và** thuật toán không được phép: chỉ `QR-C-ALGO`, `NotEligible`. Lý do: kết luận này chắc chắn đúng mà không cần payload, và câu "Hãy phân tích lại" đúng, vì khóa chống trùng có `AlgorithmVersion` nên phân tích lại tạo run mới. Payload hỏng với thuật toán được phép thì phân tích lại trả về chính run hỏng, nên phải là `QR-C-INTEGRITY`.
- Study lưu trữ hoặc run lịch sử vẫn xét trước (`QR-C-ARCHIVED`, `QR-C-HISTORICAL`), kể cả khi payload hỏng.
- AR&R: `Arr.Enabled = false` vẫn chặn trước tiên (`QR-A-NE-SPEC`). Khi bật, theo bước 1, 2, 4.
- Mã quy trình của Infrastructure (ví dụ `QR-P-NO-EXECUTOR`) vẫn có thể được nối thêm sau mã của hàm quyết định.
- Trong hàm Core, "payload không đọc được" là `Statistics` hoặc `Classification` null (AR&R: `Statistics` null). Nếu cả hai có giá trị mà `SpecificationVersion` null thì vẫn là bước 3 (`QR-C-ALGO`).

### 5.2. Thời điểm đánh giá

Đánh giá lại hàm quyết định **ở mỗi bước**, theo cấu hình tiêu chí **hiện hành** và trạng thái run/Study đọc lại tại bước đó. Chế độ tem web/PDF của bản đầu ([SPEC] v1.1 §3.3) có bốn bước:

| # | Bước | Ghi kết quả đánh giá vào ([SPEC], ADR-007 §27) |
|---|---|---|
| 1 | Đề nghị phê duyệt | `QrEligibilityDecisions` (`Stage = Request`) |
| 2 | Phê duyệt, đồng thời **tạo tem đầu tiên** trong cùng giao dịch | `QrEligibilityDecisions` (`Stage = Approve`) |
| 3 | **Mỗi lần mở trang tem hoặc tải PDF tem** (khổ tem, A4), kể cả mở/tải lại cùng tem | `LabelRenderEvents` (`EligibilityOutcome`, `CriteriaVersion`, `ConfigFingerprint`), không ghi dòng quyết định |
| 4 | In lại (tạo tem mới, mã mới) | `QrEligibilityDecisions` (`Stage = Reprint`) |

Bước 3 thay cho "tạo lệnh in và ngay trước khi gửi tới máy in" của bản 1.0: đó là lần cuối ứng dụng kiểm soát được nội dung trước khi tem ra giấy. Bước "gửi tới máy in" chỉ có ở giai đoạn sau ([SPEC] Phụ lục A); khi mở giai đoạn đó, bước gửi phải được đánh giá lại theo cùng quy tắc.

"Cho phép":
- Bước 1: `Eligible` hoặc `RequiresConditionalApproval`.
- Bước 2: `Eligible`; hoặc `RequiresConditionalApproval` **kèm** lý do chấp nhận có điều kiện của người phê duyệt.
- Bước 3 và 4: `Eligible`; hoặc `RequiresConditionalApproval` **và** lần phê duyệt đang hiệu lực có lý do chấp nhận có điều kiện.

Kết quả khác các trường hợp trên ở bất kỳ bước nào thì **từ chối bước đó**: không tạo tem, không trả nội dung tem (0 byte ở cả ba dạng), hiện mã quy tắc và lý do tiếng Việt. Thao tác bị từ chối không ghi dòng (chỉ log, [SPEC] §7). Tra cứu `/q/{mã}` không phải một bước của bảng trên: trang tra cứu chỉ đọc và hiện trạng thái hiện tại của run/Study ([SPEC] §6, I-3, I-5), không ghi quyết định. Cơ chế giao dịch và cổng ghi do solution-architect quyết định (ADR-007 §29: đánh giá ở pha 1 ngoài giao dịch, so lại token phân tích, `IsArchived` và dấu vân tay cấu hình ở pha 3).

### 5.3. Phiên bản tiêu chí

Mỗi quyết định (và mỗi lần mở/tải tem) lưu `CriteriaVersion = "QR-PASS-CRITERIA v1.1"` và dấu vân tay SHA-256 của bộ tham số §3.3/§4.4 dưới dạng JSON chuẩn hóa (khóa sắp xếp, số dạng invariant). Đổi tham số sẽ đổi dấu vân tay. Đổi ngưỡng hay quy tắc thì phải tăng phiên bản đặc tả.

Bản 1.1 không đổi quy tắc, ngưỡng hay tham số nào so với 1.0; chỉ đổi trạng thái và thuật ngữ. Chuỗi `"QR-PASS-CRITERIA v1.0"` chưa từng được lưu (hàm chưa cài đặt), nên bản cài đặt đầu tiên (TASK-043) dùng `"QR-PASS-CRITERIA v1.1"`. Các tham số quy trình (`Qr:Criteria:RequireExecutor`, độ dài lý do, giới hạn tần suất, `Qr:Label:*`) **không** thuộc dấu vân tay ([SPEC] §8).

**Bản 1.2 giữ `CriteriaVersion = "QR-PASS-CRITERIA v1.1"`.** Từ bản 1.2, `CriteriaVersion` là phiên bản **bộ quy tắc quyết định** (quy tắc, thứ tự, ngưỡng, tham số và cách hiểu đầu vào của §3–§5), không phải số phiên bản văn bản. Chuỗi này chỉ tăng khi một run có thể nhận kết quả hoặc mã quy tắc khác. Bản 1.2 chỉ sửa văn bản: múi giờ hiển thị ngày (§7), và ghi chú dưới bảng §3.2 ghi lại đúng hành vi TASK-043 đã cài và QC đã xác nhận (không đổi kết quả hay mã của run nào). Vì vậy giá trị `QrCriteriaFingerprint.CriteriaVersion` đã cài ở TASK-043 và các bản ghi quyết định đã lưu vẫn đúng. Dấu vân tay mặc định `00f2e3a2…fc65` không đổi: nó chỉ băm bộ tham số §3.3/§4.4 (không chứa chuỗi `CriteriaVersion`), và bản 1.2 không đổi tham số nào.

**Bản 1.3 cũng giữ `"QR-PASS-CRITERIA v1.1"`** và dấu vân tay mặc định. §5.1.1 đổi mã của run có payload hỏng từ `QR-C-ALGO` sang `QR-C-INTEGRITY`. Đây là ngoại lệ có chủ ý của quy tắc "chuỗi tăng khi mã có thể khác" ở trên, vì ba lý do: đó là sửa cài đặt cho đúng QR-C-05; run hỏng trước và sau đều không được tạo tem; thao tác bị từ chối không ghi dòng (§5.2) nên không có bản ghi quyết định nào mang mã cũ. Mọi run lành giữ nguyên kết quả và mã.

### 5.4. Payload đầy đủ (v1.3, BUG-086)

Payload "đọc được" khi JSON giải mã được theo bộ đọc nghiêm ngặt và thỏa **mọi** điều kiện dưới đây. Thiếu một điều kiện là không đọc được, áp dụng như nhau cho trang Kết quả, báo cáo và tem QR. Các điều kiện suy từ bộ tính `crossed-random-effects-1.1` và `attribute-agreement-1.1`.

**GR&R**

| Mã | Điều kiện |
|---|---|
| P-G1 | Mỗi dòng ANOVA có đủ 9 khóa `Source, Ss, Df, Ms, F, PValue, ErrorTerm, DenominatorDf, FDiagnostic`. Thiếu khóa là hỏng; khóa có giá trị null là hợp lệ |
| P-G2 | `Full` **luôn** có đúng 5 dòng, theo thứ tự: `Part`, `Operator`, `Part × Operator`, `Repeatability`, `Total`, kể cả khi không chọn được mô hình |
| P-G3 | `SelectedModel` là null, `"WITH_INTERACTION"` hoặc `"WITHOUT_INTERACTION"` |
| P-G4 | `SelectedModel` **null**: `Final` rỗng, `Components` rỗng, `GrrRatio`, `NdcRaw`, `SelectionReason` đều null, phân loại Not Evaluated `CLS-NE-MISSING`, `NdcInteger` null |
| P-G5 | `SelectedModel` **khác null**: `Final` có đúng 5 dòng như `Full` (`WITH_INTERACTION`) hoặc 4 dòng `Part`, `Operator`, `Pooled Error`, `Total` (`WITHOUT_INTERACTION`); `Components` có đúng 7 dòng, mỗi tên một lần: `Repeatability`, `Operator`, `Part × Operator`, `Reproducibility`, `Total GR&R`, `Part-to-Part`, `Total Variation`; `GrrRatio` và `NdcRaw` khác null |

**AR&R**

| Mã | Điều kiện |
|---|---|
| P-A1 | `Appraisers` có **ít nhất 1** dòng (không phải 2: Study AR&R 1 người là hợp lệ) |
| P-A2 (nên có) | Tổng từng ô `TrueAccept`, `FalseAccept`, `FalseReject`, `TrueReject` của mọi người đánh giá bằng ô tương ứng của `Confusion` hệ thống. Bắt được trường hợp mất một vài người, trừ người có cả bốn ô bằng 0 (Study không có mẫu chuẩn) |

**Trường hợp hợp lệ, không được chặn**

- Không chọn được mô hình (kiểm định tương tác 0/0): không chỉ khi mọi số đo bằng nhau (G-NE1), mà cả khi các lần đo lặp giống hệt nhau và không có tương tác, dù mẫu hoặc người đo khác nhau (G-NE2). `Full` vẫn đủ 5 dòng.
- **Có mô hình nhưng Not Evaluated**: `NdcRaw ≥ 2³¹` cho `CLS-NE-INVALID`, `NdcInteger` null, `Components` và `GrrRatio` đầy đủ (H-1). Không được suy "Not Evaluated thì phải rỗng", cũng không được đòi `NdcInteger` khi có mô hình.
- `NdcRaw = 0` và `GrrRatio = 1` khi phương sai Part-to-Part bị cắt về 0 (H-2, H-3).
- Dòng ANOVA: `F, PValue, ErrorTerm, DenominatorDf, FDiagnostic` null ở dòng sai số và `Total` (dòng này có thêm `Ms` null). Dòng được kiểm định có `F` null khi mẫu số 0 (`FDiagnostic` là `ABOVE_FINITE_RANGE` với p = 0, hoặc `UNDEFINED` với p null).
- Thành phần `Part × Operator` có mọi giá trị số null và `IsIncluded = false` khi `WITHOUT_INTERACTION`. `RawVariance` null ở `Reproducibility`, `Total GR&R`, `Total Variation`. `ToleranceRatio` null khi không có LSL/USL hợp lệ.
- AR&R: 1 người, 1 lần thử hoặc không có mẫu chuẩn: các `Total` bằng 0, `FleissKappa`, `FleissConfidence95` và khoảng tin cậy null (A-NE2).

**Căn cứ P-G5.** Có mô hình nghĩa là MS tương tác và MS sai số không cùng bằng 0, nên σ²_GRR > 0; do đó tổng phương sai > 0, `GrrRatio` và `NdcRaw` xác định. Nhánh "tổng phương sai bằng 0" sau khi đã chọn mô hình chỉ tới được khi số `double` tràn xuống 0, không xảy ra với số đo `decimal` (bước nhỏ nhất 10⁻²⁸, bình phương 10⁻⁵⁶).

**Kiểm chứng (28/12/2026).** Harness riêng gọi `MSA.Analyzer.Core.dll` Release: 5 fixture GR&R, 5 ca biên, 200.000 bộ dữ liệu ngẫu nhiên (thang 10⁻²⁰..10¹⁹), 12 fixture AR&R và 5.001 bộ AR&R khác: 0 run lành vi phạm P-G2..P-G5, P-A1, P-A2. P-G1 suy từ mã: bộ ghi mặc định ghi cả khóa null. **NOT VERIFIED:** payload của `crossed-random-effects-1.0` (bản phát triển trước khi TASK-020 đóng), vì không có mẫu để thử.

## 6. Ca biên

| # | Ca | Hành vi đề xuất |
|---|---|---|
| E1 | N/A ở %GRR hoặc ndc (Var_Total = 0, SD_GRR = 0, kiểm định tương tác 0/0) | Phân loại Not Evaluated → `NotEvaluated`. Không tạo tem. Fixture G-NE1, G-NE2 |
| E2 | Mẫu số 0 ở AR&R (không có mẫu chuẩn NG → Miss rate N/A; không có OK → False alarm N/A; kappa không xác định) | `NotEvaluated`. Fixture A-NE1 |
| E3 | Fixture chỉ có N/A (1 người, 1 lần thử, không chuẩn) | `NotEvaluated` với đủ các lý do. Fixture A-NE2 |
| E4 | ndc < 5 khi %GRR ∈ (27,14 %; 30 %] | Failed `CLS-NDC-LT5` → `NotEligible`. Fixture G-N5 |
| E5 | ndc thô 4,9999… | Lấy sàn = 4 → Failed. Không làm tròn lên |
| E6 | %GRR đúng 0,10 / đúng 0,30 | C.Passed → theo `AllowConditional` |
| E7 | %GRR thô 0,09999996: hiển thị `P4` là "10,0000%", nhưng phân loại Passed | Quyết định theo giá trị thô. Trang tra cứu hiển thị thêm giá trị thô `G9` khi giá trị đã làm tròn trùng một ngưỡng (0,10; 0,30; 0,02; 0,05; 0,80; 0,90; 0,75). Tương tự 0,30000004 hiển thị "30,0000%" nhưng Failed; kappa 0,7500004 hiển thị `F4` "0,7500" nhưng > 0,75 (đã kiểm `ToString` vi-VN trên .NET 10) |
| E8 | Không có LSL/USL, hoặc USL ≤ LSL | %Tolerance N/A. Mặc định không chặn (`RequireTolerance = false`, PO-QR-03). Tem và trang tra cứu ghi "%Tolerance: N/A" |
| E9 | Có tolerance, %Tol > 30 % trong khi phân loại Passed/C.Passed | `NotEligible` (`QR-G-TOL-GT30`). Heightgau: C.Passed, %Tol 60,02 % → không tạo tem kể cả khi bật `AllowConditional` |
| E10 | Phương sai âm bị cắt về 0 (cảnh báo) | Không chặn (đúng SPEC-GRR-ANOVA §11.3). Trang tra cứu liệt kê cảnh báo |
| E11 | Kappa/Agreement CI không có (< 10 mẫu, hoặc < 95 % lần lấy mẫu lại xác định được) | Không chặn khi `UseCiLowerBound = false`. CI hiển thị "N/A" |
| E12 | Kappa đúng 0,75 (ví dụ TA = 72, FA = 0, FR = 3, TR = 5) | `NotEligible` (so sánh chặt) |
| E13 | Miss đúng 2 %, False alarm đúng 5 % | Acceptable (bao gồm biên). Fixture A-B1, A-B3 |
| E14 | Run lịch sử (dữ liệu, cấu hình hoặc loại đã đổi) | `NotEligible`. Không tạo tem mới, không mở/tải tem đã có, không in lại ([SPEC] §3.3). Tem đã dán chỉ được báo trên trang tra cứu (PO-QR-08) |
| E15 | Chỉ sửa mô tả Study (tên, mã…) | Token phân tích không đổi (TASK-039) → run vẫn hiện hành → không ảnh hưởng |
| E16 | Study đã lưu trữ | `NotEligible`: không tạo tem mới, không mở/tải tem đã có, không in lại. Bỏ lưu trữ (nếu có chức năng) thì đánh giá lại |
| E17 | Run cùng snapshot nhưng phiên bản thuật toán cũ (`crossed-random-effects-1.0`) | Không bị coi là lịch sử (so sánh token không xét thuật toán) nhưng `NotEligible` (`QR-C-ALGO`). Phải phân tích lại để có run 1.1 |
| E18 | Hai run hiện hành cùng snapshot, khác thuật toán | Chỉ run có thuật toán trong danh sách cho phép được xét |
| E19 | Giá trị phân loại đã lưu khác kết quả phân loại lại (dữ liệu bị sửa bằng công cụ ngoài) | `NotEvaluated` (`QR-C-INTEGRITY`) và ghi kiểm toán. Trigger TASK-041 đã chặn UPDATE run. Đây là lớp phòng thủ thứ hai |
| E20 | Run trước TASK-035 (`ExecutedByUserId = null`) | Về thống kê không ảnh hưởng. Về bốn mắt: không kiểm được "người phê duyệt ≠ người chạy". Phân tích lại cùng snapshot và thuật toán sẽ trả về chính run cũ (chống trùng), nên không tự sửa được. Project Owner giữ mặc định (Q9, PO-QR-09): không tạo tem; [SPEC] §3.8 từ chối bằng mã quy trình `QR-P-NO-EXECUTOR` (Infrastructure, không thuộc hàm quyết định này) |
| E21 | AR&R thiếu chuẩn ở một phần mẫu | `NotEvaluated` (`QR-A-NE-STD-COVERAGE`). Fixture A-NE3 |
| E22 | AR&R 100 người đánh giá | Đánh giá đủ 101 phạm vi. Fixture A-L1 → `Eligible` |
| E23 | GR&R cấu hình tối đa (SPEC-GRR-LIMITS §7) | Hàm quyết định không phụ thuộc kích thước. Chỉ cần kết quả phân loại đúng như bộ chuẩn tối đa đã có |
| E24 | Đổi cấu hình tiêu chí sau khi đã tạo tem | Tem đã tạo giữ quyết định và nội dung cũ (bản ghi quyết định và bản chụp `ContentJson` lưu cùng tem, bất biến). Mở/tải tem, in lại (tem mới) và phê duyệt mới thì đánh giá lại theo cấu hình mới; không còn cho phép thì từ chối ([SPEC] §3.3) |

## 7. Dữ liệu thống kê trên tem và trên trang tra cứu

Nguyên tắc:
- **Không đặt quy tắc làm tròn mới.** Dùng đúng định dạng đang có của trang Results cùng loại (vi-VN). Mọi quyết định dựa trên giá trị thô.
- **Nội dung mã QR chỉ có URL tra cứu** `<Qr:PublicBaseUrl>/q/<mã tem>`, trong đó mã tem là 128 bit ngẫu nhiên mật mã (base32, 26 ký tự) ([SPEC] §1 câu 3, §4.1). QR **không** chứa `RunId`, khóa tự tăng, số tem, chỉ số thống kê hay tên người. Như vậy tem không mang số liệu có thể lỗi thời hoặc bị giả, và trang tra cứu luôn đọc từ run bất biến và bản ghi quyết định. Không bao giờ dùng dữ liệu trong QR hay chữ trên tem để quyết định trạng thái ([SPEC] §6).
- Chữ trên tem là **bản chụp** tại lúc tạo tem (`ContentJson`, bất biến; [SPEC] §4.2). Trang tra cứu hiện trạng thái **hiện tại**.

### 7.1. Trên tem (GR&R, bản đầu; khớp [SPEC] v1.1 §4.2)

| Trường | Nội dung | Định dạng |
|---|---|---|
| Tiêu đề | `MSA GR&R` (cho biết loại nghiên cứu) | |
| Kết luận | "ĐẠT" (`Eligible`) hoặc "ĐẠT CÓ ĐIỀU KIỆN" (`RequiresConditionalApproval` đã được phê duyệt có lý do; mặc định không xảy ra vì `AllowConditional = false`) | Tiếng Việt có dấu |
| Mã Study | Cắt ≤ 20 ký tự trên tem, đầy đủ trên trang tra cứu | |
| Số tem đọc bằng mắt | `QR-yyyyMMdd-nnnn`. Không dùng làm khóa tra cứu | |
| Run | 8 ký tự đầu của `RunId` | |
| Ngày phân tích | Ngày của thời điểm chạy run, đổi từ UTC đã lưu sang **giờ địa phương của máy chủ** | `dd/MM/yyyy` |
| Ngày phê duyệt | Ngày của sự kiện phê duyệt, đổi từ UTC đã lưu sang **giờ địa phương của máy chủ** | `dd/MM/yyyy` |
| %GRR | `Statistics.GrrRatio` | `P4` |
| ndc | Sàn của `NdcRaw` (như phân loại) | Số nguyên |
| %Tolerance Total GR&R | `ToleranceRatio` của thành phần "Total GR&R", hoặc `N/A` (E8) | `P4` |
| QR | Chỉ URL tra cứu (nguyên tắc ở trên) | |

- Múi giờ (v1.2, đóng OBS-5): **cả hai** ngày trên tem dùng **giờ địa phương của máy chủ**, khớp [SPEC] §4.2 ("Ngày phê duyệt: giờ địa phương máy chủ"). Quyết định của điều phối viên 27/12/2026 theo ủy quyền Project Owner. Thời điểm vẫn lưu UTC (`ExecutedAtUtc`, thời điểm phê duyệt); chỉ chữ hiển thị được đổi múi giờ, và chữ trên tem là bản chụp trong `ContentJson` lúc tạo tem. Trang tra cứu hiện hai ngày này giống hệt tem (§7.2). Hệ quả kiểm được: run chạy lúc 00:30 giờ Việt Nam (17:30Z hôm trước) có ngày phân tích là ngày Việt Nam, trùng trên tem và trang tra cứu, và không muộn hơn ngày phê duyệt khi phê duyệt diễn ra sau phân tích. Ngày không tham gia quyết định (§5), nên quy ước này không ảnh hưởng kết quả thống kê hay `CriteriaVersion`.
- Ba chỉ số %GRR, ndc, %Tolerance có thể bỏ khỏi tem bằng `Qr:Label:IncludeMetrics = false` khi tem quá nhỏ ([SPEC] §4.2). Về thống kê điều này chấp nhận được: kết luận trên tem là quyết định, còn số liệu đầy đủ luôn có trên trang tra cứu.
- Không in tên người (PO-QR-14), không in hạn hiệu lực (PO-QR-15), không in nhãn phân loại "Passed/C.Passed" (đã thể hiện qua kết luận; nhãn phân loại có trên trang tra cứu).
- Tem AR&R: chưa có ở bản đầu (§4.1, [SPEC] §0). Khi mở việc SPEC-ARR-AGREEMENT, đề xuất tem AR&R ghi Effectiveness, Miss rate, False alarm rate của hệ thống và Cohen kappa nhỏ nhất (hệ thống và từng người), định dạng như dòng AR&R ở §7.2; danh sách chốt lại trong đặc tả AR&R.

### 7.2. Trên trang tra cứu `/q/{mã}` (thêm, ngoài các trường của tem)

| Nhóm | Nội dung | Định dạng |
|---|---|---|
| Định danh và trạng thái | `RunId` đầy đủ, mã Study đầy đủ, `DatasetVersion`, thời điểm chạy, `AlgorithmVersion`, `SpecificationVersion`, `CriteriaVersion` + dấu vân tay, mã quy tắc QR, người chạy, người phê duyệt, lý do chấp nhận có điều kiện (nếu có), trạng thái run/Study hiện tại (Hiện hành / Lịch sử / Đã lưu trữ), trạng thái tem và số lần mở/tải theo [SPEC] §6 | Ngày phân tích và ngày phê duyệt: giờ địa phương của máy chủ, `dd/MM/yyyy`, trùng chữ trên tem (§7.1), có nhãn múi giờ. Các thời điểm khác (nếu hiện): `dd/MM/yyyy HH:mm:ss` UTC như `DisplayFormat`, có nhãn "UTC" |
| GR&R | Nhãn phân loại (`Passed`/`C.Passed`) và mã `CLS-*`, ndc thô, mô hình đã chọn, LSL/USL/đơn vị, số mẫu × người × lần, cảnh báo | Tỷ lệ `P4`, ndc số nguyên, ndc thô `G9` |
| AR&R (khi bật) | Effectiveness, Miss rate, False alarm rate hệ thống; bảng từng người đánh giá; Cohen kappa, Fleiss kappa, CI 95 %; số mẫu × người × lần, số mẫu chuẩn OK/NG; cảnh báo khi < 50 mẫu (PO-QR-05) | Tỷ lệ `P2`, kappa `F4` (như trang Results AR&R; PO-QR-11 giữ nguyên) |
| Ngưỡng | Khi giá trị đã làm tròn trùng một ngưỡng: hiển thị thêm giá trị thô (E7) | `G9` |

Tên chỉ số AR&R trên tem và trang tra cứu theo AIAG ("Miss rate", "False alarm rate", "Effectiveness"), kèm tên trong ứng dụng ("FAR", "FRR") để không nhầm (PO-QR-12: làm cùng TASK QR AR&R).

## 8. Bất biến

1. **I-1 Một tem gắn với một quyết định gắn với một run.** Mỗi tem tham chiếu đúng một `(RunId, SnapshotToken, AlgorithmVersion)` và một bản ghi quyết định bất biến (đầu vào thô, các mã quy tắc, kết quả, `CriteriaVersion`, dấu vân tay cấu hình, người/thời điểm phê duyệt). Tem đầu tiên gắn với quyết định `Approve`; tem in lại gắn với quyết định `Reprint` của chính lần in lại. Mỗi run có tối đa một tem hiệu lực tại một thời điểm ([SPEC] §3.2).
2. **I-2 Run bất biến** (TASK-041). Hàm quyết định không ghi vào run.
3. **I-3 Khi dữ liệu phân tích của Study đổi** (số đo, đánh giá/chuẩn, cấu hình, loại), run cũ thành "lịch sử": không tạo tem mới, không mở/tải tem đã có, không in lại. Trang tra cứu tem cũ hiển thị **"Kết quả lịch sử: dữ liệu của nghiên cứu đã thay đổi sau lần phân tích này. Nhãn không còn hiệu lực cho in mới."** (Câu trong ngoặc kép giữ nguyên văn vì [SPEC] §6 dẫn đúng câu này.) Muốn có tem mới phải phân tích lại (run mới), đánh giá lại và phê duyệt lại.
4. **I-4** Chỉ sửa mô tả không làm mất hiệu lực (E15).
5. **I-5** Lưu trữ Study: tem cũ hiển thị "Nghiên cứu đã lưu trữ" khi tra cứu; không tạo tem mới, không mở/tải, không in lại.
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
- Bản 1.1 (26/12/2026): §9 **không đổi** (cùng 26 ca §9.2/§9.3, cùng kết quả mong đợi). Kiểm lại: chạy `qr_reference.js` trên bản sao ở thư mục tạm với `Heightgau.csv` của nhánh `docs/TASK-038-tem-web` → 17/17 CSV và `expected_results.json` trùng byte với dữ liệu chuẩn đã lưu. Mã Core, `Web/Reporting`, `Pages/GRR`, `Pages/ARR`, `StudyTokens.cs` không đổi từ `d7f7f48` (git log rỗng), nên bảng §9.2 vẫn hiệu lực.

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

### 9.3. Quyết định QR mong đợi (tính bằng script độc lập)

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
| S-7 | Đổi `Grr.ToleranceGate` | Dấu vân tay đổi. Quyết định đã lưu của tem cũ không đổi. Lần mở/tải tem kế tiếp được đánh giá theo cấu hình mới (E24) |
| S-8 | Thuật toán 1.1, payload là `{}`, chuỗi không phải JSON, hoặc thiếu một trường (`StudyVariationRatio`, `SpecificationVersion`…) | NotEvaluated, chỉ `QR-C-INTEGRITY` |
| S-9 | Như S-8 nhưng cột `AlgorithmVersion = crossed-random-effects-1.0` | NotEligible, chỉ `QR-C-ALGO` |
| S-10 | Payload đọc được, thuật toán 1.1, `SpecificationVersion = "SPEC-GRR-ANOVA v1.1"` | NotEligible, `QR-C-ALGO` |
| S-11 | Như S-8 nhưng Study đã lưu trữ / run đã lịch sử | NotEligible, `QR-C-ARCHIVED` / `QR-C-HISTORICAL` |
| S-12 | AR&R bật, payload hỏng, thuật toán `attribute-agreement-1.1` / `1.0` | NotEvaluated `QR-C-INTEGRITY` / NotEligible `QR-C-ALGO`. Khi tắt: `QR-A-NE-SPEC` |

### 9.5. Ca payload đầy đủ (§5.4)

Run lành phải **đọc được** (3 mẫu × 2 người × 2 lần; i, j, t đếm từ 0):

| Ca | Số đo | Mong đợi |
|---|---|---|
| H-1 | i·10¹⁰, riêng (i, j, t) = (0, 0, 1) là 0,1 | `WITHOUT_INTERACTION`; %GRR ≈ 2,88674E−12; ndc thô ≈ 4,88440E+11; Not Evaluated `CLS-NE-INVALID`; 7 thành phần |
| H-2 | 1 nếu i = j, còn lại 0 | `WITH_INTERACTION`; tương tác F null, p = 0, `ABOVE_FINITE_RANGE`; %GRR = 1; ndc 0; Failed `CLS-NDC-LT5` |
| H-3 | t | `WITHOUT_INTERACTION`; %GRR = 1; ndc 0; Failed `CLS-NDC-LT5`; trong `Full`, dòng Part và Operator có p null, `UNDEFINED` |
| H-4 | G-NE1, G-NE2 | `SelectedModel` null; `Full` 5 dòng, `Final` và `Components` rỗng; Not Evaluated |
| H-5 | A-NE2 (1 người, 1 lần, không chuẩn) | `Appraisers` 1 dòng; đọc được |

Payload hỏng phải **không đọc được** (sửa từ một run Passed có mô hình, hoặc run AR&R): bỏ khóa `F`, `PValue`, `ErrorTerm`, `DenominatorDf` hoặc `FDiagnostic`; `Full` rỗng; `Final` rỗng; `Components` rỗng; mất hoặc lặp dòng `Total GR&R`; `GrrRatio` null; `NdcRaw` null; `SelectedModel` null nhưng còn `Components`; `Appraisers` rỗng; mất một người đánh giá có mẫu chuẩn (P-A2).

## 10. Câu hỏi cho Project Owner và câu trả lời (26/12/2026)

Căn cứ: dòng "Project Owner quyết định trực tiếp về TASK-038" ngày 26/12/2026 (`TASK-027_Quyet_dinh_Project_Owner.md`), quyết định (3) "giữ toàn bộ mặc định PO-QR-01..24". Ánh xạ mã theo [SPEC] §10.1. Mọi câu trả lời **trùng khuyến nghị mặc định của bản 1.0**, nên không có quy tắc, ngưỡng hay tham số nào phải đổi.

| # | Mã [SPEC] | Câu hỏi (bản 1.0) | Khuyến nghị bản 1.0 | Trả lời của Project Owner |
|---|---|---|---|---|
| Q1 | PO-QR-01 | `C.Passed` (GR&R) và `Marginal` (AR&R) có được tạo tem QR không? | Không theo mặc định; nếu bật thì bắt buộc lý do, tem ghi "ĐẠT CÓ ĐIỀU KIỆN" | **Không** (`AllowConditional = false`) |
| Q2 | PO-QR-02 | Khi có LSL/USL, chặn nếu %Tolerance Total GR&R > 30 % và coi 10–30 % là có điều kiện? | Có (Heightgau: 60 % dung sai) | **Có** (`ToleranceGate = true`) |
| Q3 | PO-QR-03 | Bắt buộc LSL/USL để tạo tem GR&R? | Không bắt buộc, tem ghi "%Tolerance: N/A" | **Không** (`RequireTolerance = false`) |
| Q4 | PO-QR-04 | Tem QR AR&R chỉ sau khi có SPEC-ARR duyệt và kiểm chứng độc lập với dữ liệu nhà máy? | Có | **Có**; AR&R tắt (`Arr.Enabled = false`). msa-statistician soạn SPEC-ARR-AGREEMENT khi Project Owner mở việc |
| Q5 | PO-QR-05 | Số mẫu tối thiểu AR&R: 10 hay 50? | 10 làm sàn, cảnh báo trên trang tra cứu khi < 50 | **10** (`Arr.MinParts = 10`, cảnh báo < 50) |
| Q6 | PO-QR-06 | Cổng Kappa: Cohen so với chuẩn > 0,75 (hệ thống và từng người) và Fleiss > 0,75? | Có cả hai | **Có** (`KappaMin = 0,75`, `RequireFleiss = true`) |
| Q7 | PO-QR-07 | Dùng cận dưới CI 95 % thay giá trị điểm? | Không (AIAG dùng giá trị điểm) | **Không** (`UseCiLowerBound = false`) |
| Q8 | PO-QR-08 | Tem đã dán mà run thành lịch sử: chỉ báo khi tra cứu hay thu hồi tem vật lý? | Trang tra cứu báo rõ; quy trình gỡ tem do nhà máy | **Chỉ báo trên trang tra cứu**; quy trình gỡ tem vật lý do nhà máy quy định |
| Q9 | PO-QR-09 | Run cũ (thuật toán 1.0, hoặc không có người chạy trước TASK-035)? | Không tạo tem | **Không tạo tem.** Thuật toán 1.0: `QR-C-ALGO`. Không có người chạy: `QR-P-NO-EXECUTOR` ([SPEC] §3.8); không làm phương án "nhận trách nhiệm run" |
| Q10 | PO-QR-10 | Thiết kế GR&R tối thiểu 10 mẫu × 2 người × 2 lần? | Có | **Có** (`MinParts/MinOperators/MinTrials = 10/2/2`) |
| OBS-2 | PO-QR-11 | Thống nhất định dạng AR&R (`P4`/`F4`)? | Thống nhất `P4`/`F4` | **Chưa đổi** (giữ hiện trạng: Results `P2`/`F4`, PDF/Excel `P4`/`G9`) |
| OBS-3 | PO-QR-12 | Hiển thị Effectiveness và tên AIAG trên trang AR&R? | Thêm khi cài đặt QR | **Làm cùng TASK QR AR&R sau này** |

## 11. NOT VERIFIED

- (Đã đóng) Hàm quyết định QR đã cài ở TASK-043; QC-TASK-043 đối chiếu ứng dụng với §9.3 và §9.4 (U-*, S-1..S-6), harness 296/296 đạt. Các ca S-8..S-12 và §9.5 (v1.3) chưa kiểm trên ứng dụng.
- Số trang AIAG MSA 4th ed. chưa đối chiếu với bản in; chỉ dẫn mức chương/mục. Ngưỡng Kappa > 0,75 lấy theo AIAG. Biểu mẫu QCC-06-155 v02 chỉ có bảng Effectiveness/Miss/False alarm; ngưỡng Kappa của nhà máy chưa xác định.
- Bộ tính AR&R chưa được kiểm chứng với workbook nhà máy (chưa có SPEC-ARR). Đối chiếu ở §9.2 chỉ chứng minh ứng dụng khớp định nghĩa AIAG trên fixture tổng hợp.
- Định dạng vi-VN (`P4`, `P2`, `F4`, `G9`) chỉ kiểm trên máy này (.NET 10, Windows 11), chưa kiểm trên máy chủ nhà máy.
- Câu "AR&R có quyết định riêng" ở ADR-007 §1 chưa tìm được tài liệu nguồn. Mã hiện tại không có phân loại AR&R.
- (Đã đóng) Hiển thị chỉ số trên trang tem và PDF tem: QC-TASK-045 xác nhận %GRR, ndc, %Tolerance và `N/A` khớp payload và trang Kết quả.
- Tem in ra giấy, máy in, kích thước tem, khả năng quét QR: ngoài phạm vi tài liệu này ([SPEC] §11, AC-QR-35, AC-QR-40).

## 12. Quan sát ngoài phạm vi (không tự sửa)

- **OBS-1:** `scope.md` và `acceptance-classification-v1.0.md` §Integration boundary còn ghi bộ tính "throws NotImplementedException". `TASK-020-development-verification.md` ghi `crossed-random-effects-1.0`, trong khi mã hiện tại là 1.1. Tôi sẽ cập nhật trong lượt tài liệu kế tiếp.
- **OBS-2 (TASK-025):** AR&R hiển thị không đồng nhất: trang Results dùng `P2`/`F4`, báo cáo PDF/Excel dùng `P4`/`G9`. Giá trị thô giống nhau, chỉ khác số chữ số. Project Owner 26/12/2026 (PO-QR-11): **chưa đổi**. Giữ mở, không giao developer.
- **OBS-3:** Trang Results và báo cáo AR&R chưa hiển thị Effectiveness (`DecisionAgreement`) và chưa ghi tên AIAG (Miss rate, False alarm rate) bên cạnh FAR/FRR. Project Owner 26/12/2026 (PO-QR-12): **làm cùng TASK QR AR&R sau này**. Không thuộc TASK-043..047.
- **OBS-4:** Ứng dụng không tính Cohen kappa theo cặp người đánh giá (A-B, B-C, C-A) như biểu mẫu nhà máy. Xử lý trong SPEC-ARR.
- **OBS-5 (v1.1, chuyển solution-architect):** Múi giờ của ngày trên tem chưa thống nhất. [SPEC] §4.2 ghi "Ngày phê duyệt: giờ địa phương máy chủ" nhưng không nêu múi giờ của "Ngày phân tích". Ứng dụng hiện hiển thị mọi thời điểm theo UTC, không đổi sang giờ địa phương (`DisplayFormat.cs`), và §7.2 của tài liệu này giữ quy ước đó cho trang tra cứu. Run chạy từ 00:00 đến 06:59 giờ Việt Nam (UTC+7) sẽ có ngày UTC sớm hơn ngày địa phương một ngày. Khi đó tem và trang tra cứu có thể lệch ngày, hoặc ngày phân tích muộn hơn ngày phê duyệt. Không ảnh hưởng quyết định thống kê (quyết định không dùng ngày). Đề nghị: dùng **cùng một** múi giờ cho cả hai ngày trên tem, khớp quy ước của trang tra cứu. Đây là quy ước hiển thị nên tài liệu này không tự chọn. **Đã đóng ở v1.2 (27/12/2026):** điều phối viên quyết định (theo ủy quyền Project Owner) cả hai ngày dùng giờ địa phương của máy chủ, trang tra cứu hiện hai ngày đó giống tem; §7.1 và §7.2 đã sửa theo. Đã cài đặt: tem ở TASK-045 (nghiệm thu 27/12/2026), trang tra cứu ở TASK-046 (nghiệm thu 28/12/2026). Việc còn lại: kiểm múi giờ máy chủ (SE Asia Standard Time) trong go-live checklist (security-devops, trước khi bật `Qr:Enabled` ở TASK-047). Chữ `yyyyMMdd` của số tem đọc bằng mắt: [SPEC] §4.2 đã ghi rõ là ngày phê duyệt, giờ địa phương máy chủ.

## 13. Tài liệu tham chiếu

- AIAG, *Measurement Systems Analysis Reference Manual*, 4th ed., 2010. Chương II §D (tiêu chí chấp nhận GR&R, ndc); Chương III §B (GR&R biến, ANOVA); Chương III §C (nghiên cứu thuộc tính: phân tích bảng chéo, Kappa, bảng Effectiveness/Miss rate/False alarm rate).
- Minitab, *Attribute Agreement Analysis*, mục Methods and formulas (Fleiss kappa, Cohen kappa, đánh giá so với chuẩn).
- Cohen J. (1960), A coefficient of agreement for nominal scales, *Educ. Psychol. Meas.* 20:37–46. Fleiss J.L. (1971), Measuring nominal scale agreement among many raters, *Psychol. Bull.* 76:378–382. Wilson E.B. (1927), *JASA* 22:209–212.
- Nội bộ: SPEC-QR-PRINT v1.1 (`docs/specs/SPEC-QR-PRINT-v1.0.md`, gọi tắt [SPEC]); ADR-007 Phần C §26–§33; SPEC-MSA-CLASSIFICATION v1.0; SPEC-GRR-ANOVA v1.0; SPEC-GRR-LIMITS v1.0; ADR-002; ADR-003 §4.1.1; ADR-007; TASK-039; TASK-041; biểu mẫu nhà máy QCC-06-155 v02 (`MSA_Reference_Data\ARR\Machine\1. … Process No 160 ….xlsx`).

## 14. Lịch sử phiên bản

| Phiên bản | Ngày | Người | Nội dung |
|---|---|---|---|
| 1.0 | 26/12/2026 | msa-statistician | Bản đề xuất đầu tiên (TASK-038), commit `35a1f26`. Chờ Project Owner duyệt |
| 1.1 | 26/12/2026 | msa-statistician | Theo quyết định Project Owner 26/12/2026 và [SPEC] v1.1 (chế độ tem web/PDF). Trạng thái chuyển sang APPROVED 26/12/2026 (Project Owner), ghi theo căn cứ ở đầu tài liệu. §10: câu trả lời Q1–Q10 (PO-QR-01..10), OBS-2/OBS-3 (PO-QR-11/12), tất cả theo mặc định. §5.2: các bước đánh giá lại ở chế độ web (đề nghị; phê duyệt và tạo tem; mỗi lần mở/tải tem; in lại) thay cho "tạo lệnh in / trước khi gửi tới máy in"; định nghĩa "cho phép" từng bước. §5.3: `CriteriaVersion = "QR-PASS-CRITERIA v1.1"`. §7: bỏ gợi ý QR chứa `PrintJobId`/`RunId`; QR chỉ chứa URL tra cứu với mã tem ngẫu nhiên; danh sách trường trên tem khớp [SPEC] §4.2 (thêm "Ngày phân tích", "Ngày phê duyệt", số tem; bỏ nhãn phân loại khỏi tem); tách §7.1 tem và §7.2 trang tra cứu. E14, E16, E20, E24, S-7, I-1, I-3, I-5: đổi "lệnh in"/"nhãn"/"in mới" sang "tem"/"mở/tải tem"/"in lại". Thêm OBS-5 (múi giờ ngày trên tem). **Không đổi** công thức, ngưỡng, tham số mặc định, quy tắc làm tròn, 26 ca kiểm chứng và dữ liệu chuẩn (tái lập trùng byte, §9.1) |
| 1.2 | 27/12/2026 | msa-statistician | PROPOSED, chỉ sửa văn bản; APPROVED 27/12/2026 (điều phối viên theo ủy quyền Project Owner). (1) OBS-5 đóng theo quyết định của điều phối viên 27/12/2026 (theo ủy quyền Project Owner): §7.1 "Ngày phân tích" và "Ngày phê duyệt" dùng giờ địa phương của máy chủ, khớp [SPEC] §4.2; §7.2 trang tra cứu hiện hai ngày đó giống tem, các thời điểm khác giữ UTC có nhãn; §12 OBS-5 ghi đã đóng. (2) §3.2 thêm ghi chú trả lời QS-S1/QS-S2 (ADR-007 §34): `ToleranceRatio(Total GR&R)` null khi LSL/USL hợp lệ chỉ do phép chia tràn `double`, không xảy ra được trên dữ liệu `decimal` nhập qua ứng dụng; xác nhận áp QR-G-05 (`QR-G-TOL-GT30`, `NotEligible`) như TASK-043 đã cài; đề nghị câu lý do trung tính thay câu ở ADR-007 §34 mục 2. (3) §5.3: `CriteriaVersion` là phiên bản bộ quy tắc quyết định; bản 1.2 **giữ** `"QR-PASS-CRITERIA v1.1"` và dấu vân tay mặc định `00f2e3a2…fc65`. **Không đổi** quy tắc, thứ tự, ngưỡng, tham số, quy tắc làm tròn, 26 ca kiểm chứng §9, 17 CSV và `expected_results.json` (trùng byte, kiểm SHA-256 trước và sau khi sửa) |
| 1.3 | 28/12/2026 | msa-statistician | PROPOSED; APPROVED 28/12/2026 (điều phối viên theo ủy quyền Project Owner). (1) §5.1.1: thứ tự QR-C-04/QR-C-05 khi payload hỏng (BUG-085). (2) §5.4: điều kiện payload đầy đủ và các trường hợp rỗng/null hợp lệ (BUG-086). (3) §9.4 thêm S-8..S-12; §9.5 mới. (4) Cập nhật trạng thái đã làm ở §9.3, §11 và OBS-5 (TASK-043, TASK-045, TASK-046 đã nghiệm thu). §5.3: giữ `CriteriaVersion` và dấu vân tay. **Không đổi** ngưỡng, công thức, tham số, quy tắc làm tròn, kết quả hay mã của run lành, 26 ca kiểm chứng và dữ liệu chuẩn |
