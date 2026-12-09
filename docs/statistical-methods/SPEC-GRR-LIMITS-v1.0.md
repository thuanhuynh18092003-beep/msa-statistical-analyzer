# SPEC-GRR-LIMITS v1.0 — Giới hạn cấu hình Study GR&R

| Mục | Nội dung |
|---|---|
| Mã | SPEC-GRR-LIMITS |
| Phiên bản | 1.0 |
| Trạng thái | **APPROVED** (Project Owner, 07/12/2026, Q1–Q8 theo đề xuất §9) |
| Ngày | 07/12/2026 |
| Người soạn | msa-statistician |
| Giao việc | Quyết định Project Owner 07/12/2026 (`Report_progress\TASK-027\TASK-027_Quyet_dinh_Project_Owner.md`) |
| Hạng mục | SP-05, thuộc TASK-030 (`docs/architecture/TASK-027-remaining-plan.md` §TASK-030) |
| Liên quan | SPEC-GRR-ANOVA v1.0 (APPROVED), acceptance-classification v1.0 (APPROVED) |
| Phạm vi | Chỉ Study loại GR&R (Crossed ANOVA cân bằng). AR&R giữ nguyên giới hạn hiện tại |

Đặc tả này **không** đổi công thức, ngưỡng phân loại (ndc ≥ 5; %GRR < 10 %, 10–30 %, > 30 %) hay quy tắc làm tròn. Nó chỉ quy định cấu hình nào được tạo hoặc sửa, và cách xử lý Study cũ nằm ngoài giới hạn.

---

## 1. Hiện trạng (đọc mã ở baseline DEV-FIX-027B, không sửa)

| Vị trí | Giới hạn hiện có | Ghi chú |
|---|---|---|
| `Core/Studies/StudySaveRequest.cs` `[Range]` | chi tiết 1–500, người đánh giá 1–100, lần thử 1–20 | Dùng chung cho GR&R và AR&R. **Không** kiểm tích a×b×r. GR&R có thể tạo tới 1.000.000 dòng |
| `Infrastructure/Services/StudyService.cs` `Validate`, `CreateAsync`, `UpdateAsync` | Chỉ gọi DataAnnotations ở trên | Không có quy tắc riêng cho GR&R |
| `StudyService.DuplicateAsync` | Không kiểm tra gì | Sao chép nguyên cấu hình, kể cả cấu hình vượt giới hạn |
| `GrrWorksheetService.SaveAsync` (dòng 132) | a, b, r ≥ 1 và a×b×r ≤ 10.000, nếu không: "Cấu hình số dòng không hợp lệ." | Đây là lý do Study vượt giới hạn **không lưu được dữ liệu** |
| `GrrWorksheetService.GetReadinessAsync` (dòng 198–207) | a, b, r ≥ 2 (theo SPEC-GRR-ANOVA §7.3); a×b×r ≤ 10.000 | Vượt thì "vượt quá 10.000 dòng được hỗ trợ", lưới mong đợi rỗng → "0/0 tổ hợp hợp lệ" (khó hiểu, QC ghi nhận) |
| `GrrWorksheetService.LoadAsync` | Không giới hạn | Sinh lưới đủ a×b×r dòng; 100.000 dòng: GET Worksheet 19,3 s, 45,9 MB HTML (PERF-01) |
| `GrrFileService.MaxRows` | 10.000 dòng dữ liệu nhập CSV/XLSX | |
| `Pages/GRR/Worksheet.cshtml.cs` `MaxFormFields` | 10.000 + 32 trường form | Trình duyệt đếm mọi trường có `name`, nên chỉ chặn khi > 10.029 ô. Khoảng **10.001–10.029 ô** lọt qua trình duyệt rồi bị máy chủ từ chối (QC-RETEST-027A/027B) |
| `ArrWorksheetService` dòng 126 | AR&R 1–500 × 1–100 × 1–20 | Không thuộc đặc tả này |

Kết luận: ba giới hạn "phía sau" (lưu, nhập tệp, phân tích) đã thống nhất ở **10.000 dòng**, nhưng giới hạn "phía trước" (tạo/sửa cấu hình) chưa có. SP-05 là khoảng hở giữa hai lớp này.

---

## 2. Giới hạn đề xuất cho Study GR&R

Ký hiệu theo SPEC-GRR-ANOVA §7.3: a = số chi tiết (part), b = số người đánh giá (appraiser/operator), r = số lần thử (trial), N = a × b × r.

| Mã quy tắc | Đại lượng | Tối thiểu | Tối đa | Căn cứ |
|---|---|---|---|---|
| LIM-001 | a (chi tiết) | **2** | **500** | Tối thiểu: SPEC-GRR-ANOVA §7.3 (a ≥ 2, df_Part = a − 1 ≥ 1). Tối đa: giữ giá trị hiện có |
| LIM-002 | b (người đánh giá) | **2** | **100** | Tối thiểu: §7.3 (b ≥ 2, df_Operator ≥ 1, mới ước lượng được reproducibility). Tối đa: giữ giá trị hiện có |
| LIM-003 | r (lần thử) | **2** | **20** | Tối thiểu: §7.3 (r ≥ 2, df_Error = ab(r − 1) ≥ 1, mới ước lượng được repeatability). Tối đa: giữ giá trị hiện có |
| LIM-004 | N = a × b × r | **8** (hệ quả của LIM-001..003) | **10.000** | Bằng `GrrFileService.MaxRows`, giới hạn lưu `SaveAsync`, giới hạn phân tích `GetReadinessAsync`, giới hạn trường form `MaxFormFields − 32`. Một hằng số duy nhất cho cả bốn chỗ |

Tích N phải tính bằng số nguyên 64 bit (hoặc kiểm từng chiều trước), không để tràn số `int`.

### 2.1. Vì sao 10.000 (không đề xuất tăng hay giảm)

1. **Đồng bộ:** mọi lớp sau đã dùng 10.000. Chọn số khác phải đổi đồng thời bốn chỗ và kiểm lại SP-01, BUG-013.
2. **Hiệu năng đã đo** (TASK-027 Security/Performance §5.3, cấu hình 100×10×10): GET Worksheet 2.856 ms (ngưỡng đề xuất N2 ≤ 3 s, đạt sát ngưỡng), phân tích 209–339 ms, xuất XLSX 1.045 ms. 100.000 dòng thì 19,3 s, không chấp nhận được.
3. **Số học:** tôi đã kiểm độc lập thuật toán p-value F hiện có (`FDistribution.RightTail`, chép sang script riêng, không sửa `src/`) với Math.NET `BetaRegularized` ở bậc tự do lớn nhất có thể khi N ≤ 10.000 (ví dụ df = 4.851/5.000, 499/9.500, 1/9.998, 4.999/5.000; 13 giá trị F từ 0,5 đến 100). Kết quả: 169 ca, 0 ngoại lệ "không hội tụ", sai số tương đối lớn nhất 3,8 × 10⁻¹¹. Script: `Statistical_Validation\GRR\SPEC-GRR-LIMITS\check_fdistribution_large_df.cs`.
4. **Thực tế MSA:** AIAG MSA 4th ed. (Chương III, nghiên cứu biến đo) và Minitab (Create Gage R&R Study Worksheet) lấy 10 chi tiết × 3 người × 2–3 lần (60–90 dòng) làm thiết kế điển hình. Nghiên cứu mở rộng hiếm khi vượt vài nghìn dòng. Vì vậy 10.000 dư cho sản xuất.

### 2.2. Vì sao tối thiểu là 2 khi tạo/sửa (hiện tại là 1)

- SPEC-GRR-ANOVA §7.3 (APPROVED) yêu cầu a, b, r ≥ 2 để tính ANOVA chéo đầy đủ. Với 1 ở bất kỳ chiều nào, ít nhất một nguồn biến thiên có df = 0 (MS = SS/0, §8.4 cấm chia cho df bằng 0). Study như vậy không bao giờ phân tích được.
- Cho tạo Study chắc chắn không phân tích được là cùng loại lỗi với SP-05 (tạo được nhưng không dùng được). Đặc tả chặn ngay ở bước tạo/sửa.
- Thiết kế nhỏ nhất 2×2×2 (N = 8): df_Part = 1, df_Operator = 1, df_Interaction = 1, df_Error = 4. Tính được về toán học (đã có benchmark ở TASK-020). Như §7.3 đã ghi, tính được không có nghĩa là đạt yêu cầu lấy mẫu MSA của doanh nghiệp; đó là câu hỏi Q4.

### 2.3. Không thay đổi

- AR&R: giữ 1–500 × 1–100 × 1–20 (tối đa 1.000.000 đánh giá, đã có phân trang và đo PERF-02). Quy tắc GR&R chỉ áp khi `Type = GR&R`.
- Công thức ANOVA, alpha 0,05, chọn mô hình, ndc = floor(1,41 × SD_Part/SD_GRR), phân loại Passed/C.Passed/Failed, quy tắc làm tròn: không đổi.
- Định dạng mã chi tiết `P{p:00}` và người `OP{o:00}`: vẫn đúng tới P500, OP100 (P100, OP100 có 3 chữ số), không cần đổi.

---

## 3. Quy tắc kiểm tra (server-side)

| Mã | Quy tắc |
|---|---|
| LIM-010 | Kiểm tra LIM-001..LIM-004 phải chạy **ở máy chủ**, trong lớp dùng chung cho mọi đường ghi cấu hình: `StudyService.CreateAsync`, `StudyService.UpdateAsync`, `StudyService.DuplicateAsync` (đường này hiện chưa kiểm). Không phụ thuộc kiểm tra phía trình duyệt. Nên đặt trong `StudySaveRequest.Validate` (khi `Type == Grr`) và một hằng số/lớp giới hạn trong `MSA.Analyzer.Core` (tên do developer chọn). `GrrFileService.MaxRows`, `WorksheetModel.MaxFormFields` và kiểm tra trong `GrrWorksheetService` dùng chung hằng số đó, không viết lại số 10.000 |
| LIM-011 | Áp dụng theo **loại nghiên cứu trong yêu cầu**, không theo loại đã lưu. Đổi loại AR&R → GR&R thì cấu hình mới phải thỏa LIM-001..004. Đổi GR&R → AR&R thì áp giới hạn AR&R hiện có |
| LIM-012 | Kiểm từng chiều trước (LIM-001..003), sau đó mới kiểm tích (LIM-004), tính bằng `long`. Khi một chiều sai, vẫn báo lỗi tích nếu tích tính được và vượt 10.000 (để người dùng thấy đủ lỗi trong một lần) |
| LIM-013 | Bị từ chối thì **không ghi gì** vào CSDL: không tạo Study, không đổi cấu hình, không đổi `ConcurrencyToken`, `DatasetVersion`, trạng thái hay cờ lỗi thời |
| LIM-014 | Trình duyệt nên hiện tích N trực tiếp và báo trước khi gửi (tiện cho người dùng, không thay kiểm tra máy chủ). Thuộc tính `[Range]` phía trình duyệt dùng chung với AR&R nên không đủ; nếu developer không làm được phần trình duyệt theo loại Study thì chấp nhận chỉ có kiểm tra máy chủ |
| LIM-015 | `GrrWorksheetService.SaveAsync` và `GetReadinessAsync` **giữ** kiểm tra phòng thủ hiện có (Study cũ vẫn có thể vượt giới hạn, xem §5) |

### 3.1. Thông điệp lỗi đề xuất (tiếng Việt, số theo vi-VN)

| Mã lỗi | Điều kiện | Thông điệp |
|---|---|---|
| E-LIM-PARTS | a < 2 hoặc a > 500 | "Số lượng chi tiết của nghiên cứu GR&R phải từ 2 đến 500." |
| E-LIM-APPRAISERS | b < 2 hoặc b > 100 | "Số người đánh giá của nghiên cứu GR&R phải từ 2 đến 100." |
| E-LIM-TRIALS | r < 2 hoặc r > 20 | "Số lần thử của nghiên cứu GR&R phải từ 2 đến 20." |
| E-LIM-TOTAL | N > 10.000 | "Tổng số dòng đo = {a} × {b} × {r} = {N:N0} vượt giới hạn 10.000 dòng của nghiên cứu GR&R. Hãy giảm số chi tiết, số người đánh giá hoặc số lần thử." |
| E-LIM-DUPLICATE | Nhân bản Study GR&R có cấu hình ngoài giới hạn | "Không thể nhân bản: cấu hình {a} × {b} × {r} = {N:N0} dòng nằm ngoài giới hạn nghiên cứu GR&R (mỗi chiều từ 2, tổng tối đa 10.000 dòng). Hãy tạo nghiên cứu mới với cấu hình trong giới hạn." |
| E-LIM-LEGACY | Mở Worksheet của Study cũ ngoài giới hạn | "Cấu hình nghiên cứu này ({a} × {b} × {r} = {N:N0} dòng) nằm ngoài giới hạn hiện hành của GR&R (mỗi chiều từ 2 đến 500/100/20, tổng tối đa 10.000 dòng). Dữ liệu và kết quả cũ vẫn được giữ nguyên. Hãy chỉnh sửa cấu hình để nhập, lưu và phân tích." |

`{N:N0}` hiển thị theo vi-VN (ví dụ `10.028`, `100.000`). Lỗi gắn vào đúng trường (`NumberOfParts`, `NumberOfAppraisers`, `NumberOfTrials`); lỗi tích gắn vào cả ba trường hoặc vào thông báo chung đầu form.

Câu "Dữ liệu chưa sẵn sàng — 0/0 tổ hợp hợp lệ" không được hiện cho Study ngoài giới hạn; thay bằng E-LIM-LEGACY.

---

## 4. Thứ tự áp dụng và tương tác với quy tắc hiện có

1. DataAnnotations hiện có (`[Range]` 1–500/1–100/1–20, các trường văn bản) chạy trước như hiện nay.
2. `Validate` theo loại: nếu `Type == Grr` → LIM-001..004.
3. `UpdateAsync`: kiểm `ConcurrencyToken`, Study đã lưu trữ, quy tắc AR&R hiện có, rồi LIM-020 (§5) cho Study cũ.
4. Quy tắc trạng thái BUG-011 (Project Owner duyệt 06/12/2026) giữ nguyên: chỉ chạy khi yêu cầu được chấp nhận.

---

## 5. Study cũ đã nằm ngoài giới hạn

Study cũ có thể có a, b hoặc r = 1, hoặc N > 10.000 (kể cả khoảng 10.001–10.029). Có thể đã có số đo (ví dụ đã lưu đủ ở 100×10×10 rồi sửa cấu hình lên 500×10×10).

| Mã | Quy tắc |
|---|---|
| LIM-020 | **Không xóa, không sửa, không chuẩn hóa** Study, cấu hình, `GrrObservations`, `GrrAnalysisRuns`, `ReportRecords`. Không migration dữ liệu. Không đổi `DatasetVersion`, `ConcurrencyToken`, trạng thái khi chỉ mở xem |
| LIM-021 | Run phân tích cũ là snapshot bất biến: trang Kết quả, Lịch sử, xem trước/in/xuất PDF/Excel của run cũ hoạt động như trước, số liệu trùng byte với trước khi triển khai. Không tính lại |
| LIM-022 | Mở Worksheet GR&R của Study ngoài giới hạn: trả 200, hiện E-LIM-LEGACY, **không sinh lưới a×b×r** (tránh tải 1.000.000 dòng), ẩn/khóa Lưu, Nhập tệp, Phân tích, Tải mẫu. Có liên kết "Chỉnh sửa cấu hình" |
| LIM-023 | POST Lưu, Xem trước nhập, Xác nhận nhập, Phân tích cho Study ngoài giới hạn: máy chủ từ chối với E-LIM-LEGACY, không ghi gì (hiện `SaveAsync` đã chặn N > 10.000; cần bổ sung chặn a/b/r = 1 ở bước lưu theo cùng hằng số) |
| LIM-024 | Xuất CSV/XLSX Worksheet và Tải mẫu cho Study ngoài giới hạn: không sinh lưới đầy đủ. Đề xuất mặc định: từ chối với E-LIM-LEGACY (xem Q6 cho phương án xuất riêng các số đo đã lưu) |
| LIM-025 | Sửa Study cũ: nếu yêu cầu **giữ nguyên** loại, a, b, r so với giá trị đã lưu thì chấp nhận các thay đổi khác (mô tả, mã, tên, đơn vị, LSL/USL, phương pháp) và hiện cảnh báo ngoài giới hạn; nếu đổi bất kỳ giá trị nào trong loại, a, b, r thì cấu hình mới phải thỏa LIM-001..004 (xem Q5) |
| LIM-026 | Nhân bản Study GR&R ngoài giới hạn: từ chối (E-LIM-DUPLICATE). Không tạo thêm Study ngoài giới hạn mới |
| LIM-027 | Danh sách Study và trang Chi tiết: hiện nhãn "Ngoài giới hạn cấu hình" cho Study GR&R vi phạm (khuyến nghị; không bắt buộc cho tiêu chí chấp nhận) |
| LIM-028 | Developer cung cấp truy vấn chỉ đọc đếm Study GR&R ngoài giới hạn trên CSDL đang dùng (theo loại vi phạm, có/không có số đo, có/không có run), chạy trên bản sao trước khi triển khai, ghi kết quả vào báo cáo TASK-030. CSDL phát triển trong `src/MSA.Analyzer.Web/App_Data` tôi đã đọc ở chế độ chỉ đọc: migration cuối `20261119214729_AddGrrAnalysisRuns`, 0 Study. Vì vậy số Study cũ vi phạm trên CSDL thật là **NOT VERIFIED** |

---

## 6. Ca biên

| # | Loại | Cấu hình (a × b × r) | N | Kết quả mong đợi |
|---|---|---|---|---|
| B01 | GR&R tạo | 2 × 2 × 2 | 8 | Chấp nhận (nhỏ nhất) |
| B02 | GR&R tạo | 1 × 3 × 3 | 9 | Từ chối E-LIM-PARTS |
| B03 | GR&R tạo | 10 × 1 × 3 | 30 | Từ chối E-LIM-APPRAISERS |
| B04 | GR&R tạo | 10 × 3 × 1 | 30 | Từ chối E-LIM-TRIALS |
| B05 | GR&R tạo | 10 × 3 × 3 | 90 | Chấp nhận (mặc định của form) |
| B06 | GR&R tạo | 500 × 10 × 2 | 10.000 | Chấp nhận (tối đa chi tiết, đúng biên N) |
| B07 | GR&R tạo | 50 × 100 × 2 | 10.000 | Chấp nhận (tối đa người đánh giá) |
| B08 | GR&R tạo | 25 × 20 × 20 | 10.000 | Chấp nhận (tối đa lần thử) |
| B09 | GR&R tạo | 100 × 10 × 10 | 10.000 | Chấp nhận (cấu hình đo PERF-01) |
| B10 | GR&R tạo | 101 × 11 × 9 | 9.999 | Chấp nhận |
| B11 | GR&R tạo | 109 × 23 × 4 | 10.028 | Từ chối E-LIM-TOTAL (khoảng 10.001–10.029 của QC) |
| B12 | GR&R tạo | 115 × 29 × 3 | 10.005 | Từ chối E-LIM-TOTAL |
| B13 | GR&R tạo | 500 × 10 × 3 | 15.000 | Từ chối E-LIM-TOTAL |
| B14 | GR&R tạo | 500 × 100 × 20 | 1.000.000 | Từ chối E-LIM-TOTAL |
| B15 | GR&R tạo | 501 × 2 × 2 | 2.004 | Từ chối E-LIM-PARTS (`[Range]` hiện có) |
| B16 | GR&R tạo | 2 × 101 × 2 | 404 | Từ chối E-LIM-APPRAISERS |
| B17 | GR&R tạo | 2 × 2 × 21 | 84 | Từ chối E-LIM-TRIALS |
| B18 | GR&R tạo | 0, số âm, rỗng, chữ, `2147483647`, `1e3`, `2.5` | — | Từ chối, không 500, không tràn số |
| B19 | GR&R tạo | 100 × 100 × 1 | 10.000 | Từ chối E-LIM-TRIALS (N đúng biên nhưng r = 1) |
| B20 | AR&R tạo | 500 × 100 × 20 | 1.000.000 | Chấp nhận (AR&R không đổi) |
| B21 | AR&R tạo | 30 × 1 × 1 | 30 | Chấp nhận (AR&R không đổi) |
| B22 | Sửa AR&R → GR&R | 500 × 100 × 20 | 1.000.000 | Từ chối E-LIM-TOTAL; Study giữ nguyên là AR&R, token không đổi |
| B23 | Sửa GR&R hợp lệ | 10×3×3 → 500×10×3 | 15.000 | Từ chối; cấu hình cũ giữ nguyên |
| B24 | Sửa GR&R hợp lệ | 10×3×3 → 500×10×2 | 10.000 | Chấp nhận; trạng thái tính lại theo BUG-011 |
| B25 | Study cũ 500×20×10 (100.000) | Mở Worksheet | — | 200, E-LIM-LEGACY, không có lưới, thời gian ≤ 1 s (không sinh 100.000 dòng) |
| B26 | Study cũ 109×23×4 (10.028), có số đo | Sửa chỉ mô tả | — | Chấp nhận (nếu Q5 duyệt), số đo, run, `DatasetVersion` không đổi |
| B27 | Study cũ 109×23×4 | Sửa thành 100×10×10 | 10.000 | Chấp nhận; số đo trong lưới mới được giữ và hiện; số đo ngoài lưới vẫn nằm trong CSDL (xem Q8) |
| B28 | Study cũ 10×3×1 | Phân tích qua POST trực tiếp | — | Từ chối, không tạo run |
| B29 | Study cũ ngoài giới hạn | Nhân bản | — | Từ chối E-LIM-DUPLICATE, không có Study mới |
| B30 | Study cũ ngoài giới hạn có run cũ | Kết quả, Lịch sử, PDF, Excel | — | Hiển thị như trước; số liệu không đổi |
| B31 | GR&R tạo | Bỏ qua kiểm tra trình duyệt, POST thẳng 109×23×4 | 10.028 | Máy chủ từ chối, 0 bản ghi mới |

---

## 7. Bộ dữ liệu chuẩn cho cấu hình tối đa

Thư mục: `D:\thuancoder\Report_progress_QC\Statistical_Validation\GRR\SPEC-GRR-LIMITS\`

| Tệp | Cấu hình | Mục đích |
|---|---|---|
| `LIM-MAX-P500-O10-T2.csv` | 500 × 10 × 2 | Tối đa chi tiết; mô hình gộp (WITHOUT_INTERACTION) |
| `LIM-MAX-P50-O100-T2.csv` | 50 × 100 × 2 | Tối đa người đánh giá; giữ tương tác (p_Interaction ≈ 1,95 × 10⁻¹⁸⁰, kiểm p rất nhỏ với df 4.851/5.000) |
| `LIM-MAX-P25-O20-T20.csv` | 25 × 20 × 20 | Tối đa lần thử; df_Error = 9.500 |
| `LIM-MAX-P100-O10-T10.csv` | 100 × 10 × 10 | Cấu hình đo hiệu năng; phân loại C.Passed |
| `LIM-MIN-P2-O2-T2.csv` | 2 × 2 × 2 | Nhỏ nhất; Var_Operator thô âm, bị kẹp về 0 |
| `SPEC-GRR-LIMITS_Expected_Results.csv` | — | Kết quả mong đợi (SS, df, MS, F, p, mô hình, thành phần phương sai, GrrRatio, ndcRaw, ndcInteger, phân loại, SHA-256 của từng CSV) |
| `gen_reference_SPEC-GRR-LIMITS.cs` | — | Script độc lập sinh dữ liệu và tính kết quả (C# + Math.NET 5.0.0, không dùng mã ứng dụng). Chạy: `dotnet run gen_reference_SPEC-GRR-LIMITS.cs -- <thư mục ra>` |
| `check_fdistribution_large_df.cs` | — | So thuật toán F hiện có với Math.NET ở df lớn (§2.1 mục 3) |

Nguồn dữ liệu: tổng hợp (synthetic), sinh tất định (xorshift64*, hạt giống 1–5), làm tròn 4 chữ số thập phân. **CSV là dữ liệu chuẩn**, script chỉ là nguồn gốc. Định dạng nhập đúng header `Part,Operator,Trial,Measurement`, UTF-8 không BOM, mỗi tệp khoảng 190 KB (dưới giới hạn 2 MB).

Tóm tắt kết quả mong đợi (giá trị đầy đủ trong CSV):

| Fixture | Mô hình | %GRR | ndcRaw | ndc | Phân loại |
|---|---|---|---|---|---|
| LIM-MAX-P500-O10-T2 | WITHOUT_INTERACTION | 5,441980 % | 25,871291 | 25 | Passed |
| LIM-MAX-P50-O100-T2 | WITH_INTERACTION | 6,793912 % | 20,705923 | 20 | Passed |
| LIM-MAX-P25-O20-T20 | WITHOUT_INTERACTION | 4,658091 % | 30,237054 | 30 | Passed |
| LIM-MAX-P100-O10-T10 | WITHOUT_INTERACTION | 21,112613 % | 6,527932 | 6 | C.Passed |
| LIM-MIN-P2-O2-T2 | WITHOUT_INTERACTION | 24,633293 % | 5,547578 | 5 | C.Passed |

Độ chính xác dùng để so (giá trị nội bộ, trước làm tròn hiển thị):
- SS, MS, F, thành phần phương sai, GrrRatio, ndcRaw: sai số tương đối ≤ 1 × 10⁻⁹ (tuyệt đối ≤ 1 × 10⁻¹² khi giá trị mong đợi bằng 0).
- p-value: nếu mong đợi ≥ 1 × 10⁻³⁰⁰ thì sai số tương đối ≤ 1 × 10⁻⁶; nếu mong đợi < 1 × 10⁻³⁰⁰ hoặc bằng 0 thì giá trị ứng dụng ≤ 1 × 10⁻³⁰⁰ (chấp nhận 0).
- df, mô hình được chọn, ndcInteger, phân loại: khớp chính xác.
- Giá trị hiển thị/in: theo quy tắc làm tròn hiện có của trang Kết quả và báo cáo TASK-025, không đổi.

---

## 8. Tiêu chí chấp nhận (cho developer và QC)

| Mã | Tiêu chí | Cách kiểm |
|---|---|---|
| AC-01 | Tạo Study GR&R với các ca B01, B05–B10: chấp nhận | xUnit trên `StudyService` + E2E |
| AC-02 | Tạo Study GR&R với B02–B04, B11–B19: từ chối đúng mã lỗi §3.1, 0 bản ghi mới trong `AnalysisStudies` và `StudyConfigurations` | xUnit + SQLite đếm trước/sau |
| AC-03 | B31: POST trực tiếp (bỏ qua JS, harness/curl có antiforgery hợp lệ) bị máy chủ từ chối; trang trả 200 kèm thông điệp, không 400/500 | Harness HTTP của QC |
| AC-04 | Sửa (B22, B23): từ chối, cấu hình, `ConcurrencyToken`, `Status`, cờ lỗi thời, `UpdatedAtUtc` không đổi. B24: chấp nhận | xUnit + SQLite |
| AC-05 | Nhân bản Study ngoài giới hạn (B29): từ chối; nhân bản Study hợp lệ: như hiện nay | xUnit |
| AC-06 | AR&R (B20, B21): hành vi không đổi; toàn bộ test AR&R hiện có PASS | Hồi quy |
| AC-07 | Một hằng số 10.000 duy nhất được dùng ở cấu hình, lưu, nhập tệp, phân tích, giới hạn trường form; không còn literal `10000`/`10_000` rải rác cho GR&R | Review mã + mutation: đổi hằng số thì mọi test biên đổi kết quả |
| AC-08 | Study cũ (B25–B30) theo LIM-020..LIM-026: dữ liệu, run, báo cáo trùng byte trước/sau (so SHA-256 payload run và tệp PDF/XLSX xuất từ run cũ, trừ trường thời điểm tạo tệp nếu có) | Tạo Study cũ bằng SQL trên bản sao CSDL, chạy E2E |
| AC-09 | B25: GET Worksheet Study 100.000 dòng ≤ 1 s, không có lưới | Đo thời gian |
| AC-10 | GET Worksheet ở B06, B07, B08 ≤ 3 s (N2) trên máy đo QC; nếu vượt thì báo Project Owner (Q7), không tự đổi giới hạn | PERF |
| AC-11 | Nhập 5 fixture §7 qua CSV, lưu, phân tích: kết quả khớp `SPEC-GRR-LIMITS_Expected_Results.csv` theo độ chính xác §7; trang Kết quả, PDF, Excel hiển thị cùng giá trị đã làm tròn | Bảng đối chiếu của QC (Statistical_Validation) |
| AC-12 | Mutation phải bị test bắt: (a) `> 10000` thành `>= 10000`; (b) bỏ điều kiện `Type == Grr`; (c) tối thiểu 2 thành 1 ở một chiều bất kỳ; (d) tính tích bằng `int` (tràn); (e) bỏ kiểm tra ở `DuplicateAsync`; (f) kiểm loại đã lưu thay vì loại trong yêu cầu (B22) | Mutation QC |
| AC-13 | Release build 0 lỗi 0 cảnh báo; toàn bộ hồi quy PASS, 0 SKIP; E2E PASS | Theo CLAUDE.md |

---

## 9. Câu hỏi Project Owner cần quyết

| # | Câu hỏi | Đề xuất của tôi |
|---|---|---|
| Q1 | Duyệt giới hạn tổng N ≤ 10.000 dòng cho GR&R? | **Có.** Trùng với mọi giới hạn đang có; đo được 2,9 s ở 10.000 dòng |
| Q2 | Nâng tối thiểu mỗi chiều từ 1 lên 2 cho GR&R khi tạo/sửa? | **Có.** SPEC-GRR-ANOVA §7.3 đã yêu cầu ≥ 2; Study có chiều = 1 không bao giờ phân tích được |
| Q3 | Giữ tối đa mỗi chiều 500 / 100 / 20, hay siết lại (ví dụ người đánh giá ≤ 20, lần thử ≤ 10)? | **Giữ.** Tích N ≤ 10.000 đã là ràng buộc chính; siết thêm không có căn cứ AIAG bắt buộc. Nếu nhà máy có quy định nội bộ thì cho tôi biết |
| Q4 | Có hiện **cảnh báo không chặn** khi thiết kế nhỏ hơn mức điển hình AIAG/Minitab (a < 10, b < 3 hoặc r < 2)? Cảnh báo không ảnh hưởng phân loại | Có, chỉ là cảnh báo, ví dụ: "Thiết kế nhỏ hơn mức khuyến nghị (10 chi tiết × 3 người × 2–3 lần). Ước lượng biến thiên có thể kém tin cậy." Nếu muốn **chặn** thì cần đặc tả riêng và quyết định riêng |
| Q5 | Study cũ ngoài giới hạn: cho sửa các trường khác (mô tả, mã, LSL/USL…) khi giữ nguyên loại/a/b/r (LIM-025)? | **Có.** Phù hợp quyết định 06/12/2026 về "sửa chỉ mô tả"; vẫn không phân tích được cho tới khi sửa cấu hình |
| Q6 | Study cũ ngoài giới hạn: Xuất CSV/XLSX Worksheet bị từ chối (LIM-024), hay xuất **chỉ các số đo đã lưu** để người dùng không mất đường lấy dữ liệu? | Từ chối ở TASK-030; nếu bạn cần lấy dữ liệu ra thì mở yêu cầu riêng (xuất số đo đã lưu, không sinh lưới) |
| Q7 | Với N ≤ 10.000, có cần phân trang Worksheet GR&R trong TASK-030 không? (Kế hoạch TASK-030 ghi "phân trang nếu đặc tả giữ giới hạn lớn") | **Không bắt buộc** về mặt thống kê; N2 đạt sát ngưỡng (2.856 ms / 3 s). Đây là quyết định hiệu năng/kiến trúc, nên hỏi thêm solution-architect |
| Q8 | (Ngoài phạm vi SP-05, ghi nhận để quyết riêng) Khi thu nhỏ cấu hình GR&R, `UpdateAsync` **không** kiểm số đo đã lưu nằm ngoài lưới mới (AR&R thì có kiểm và từ chối). Số đo đó bị ẩn và `GetReadinessAsync` báo "Tổ hợp ngoài cấu hình", Study không phân tích được. Có áp quy tắc giống AR&R cho GR&R không? | Có, nhưng làm trong TASK riêng có đặc tả riêng; không gộp vào TASK-030 |

**Quyết định Project Owner (07/12/2026): đồng ý Q1–Q8 theo cột "Đề xuất của tôi".** Cụ thể: Q1 N ≤ 10.000; Q2 tối thiểu 2 mỗi chiều; Q3 giữ 500/100/20; Q4 có cảnh báo không chặn; Q5 cho sửa trường khác của Study cũ khi giữ nguyên loại/a/b/r; Q6 từ chối xuất CSV/XLSX Worksheet của Study cũ ngoài giới hạn ở TASK-030 (xuất số đo đã lưu là yêu cầu riêng nếu cần); Q7 không bắt buộc phân trang trong TASK-030, solution-architect xem xét về hiệu năng/kiến trúc; Q8 áp quy tắc giống AR&R cho GR&R khi thu nhỏ cấu hình, làm ở TASK riêng có đặc tả riêng, không gộp vào TASK-030.

Không có câu hỏi nào về đổi công thức, ngưỡng phân loại hay làm tròn: đặc tả này không cần thay đổi những thứ đó.

---

## 10. Tài liệu tham chiếu

- AIAG, *Measurement Systems Analysis Reference Manual*, 4th ed., 2010. Chương III, mục nghiên cứu hệ thống đo biến (thiết kế điển hình 10 chi tiết, 2–3 người đánh giá, 2–3 lần thử; phương pháp ANOVA; ndc ≥ 5). Số trang chưa đối chiếu với bản in: **NOT VERIFIED**.
- Minitab, *Create Gage R&R Study Worksheet*: mặc định 10 chi tiết, 3 người, 2 lần lặp, được xem là mức tối thiểu; số lần lặp ít nhất 2. https://support.minitab.com/en-us/minitab/help-and-how-to/modules/measurement-system-analysis/destructive-gage-r-and-r-study/perform-crossed-study/create-gage-r-r-study-worksheet/
- Minitab Assistant White Paper, *Gage R&R*: nhắc chọn hơn 10 chi tiết để ước lượng chính xác hơn. https://support.minitab.com/en-us/minitab/20/media/pdfs/translate/Assistant_Gage_R_and_R.pdf
- SPEC-GRR-ANOVA v1.0 §7.3, §8.3–8.4 (APPROVED).
- TASK-027 Security/Performance Report: SP-05, §5.2–5.3 (PERF-01).
- QC-RETEST-027A/027B; BUG-013 (RT-013-10028).

## 11. Lịch sử phiên bản

| Phiên bản | Ngày | Trạng thái | Thay đổi |
|---|---|---|---|
| 1.0 | 07/12/2026 | Đề xuất — chờ Project Owner duyệt | Bản đầu |
| 1.0 | 07/12/2026 | APPROVED | Project Owner duyệt Q1–Q8 theo đề xuất §9, không đổi nội dung kỹ thuật |
