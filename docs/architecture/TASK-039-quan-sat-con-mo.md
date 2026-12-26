# TASK-039: Các quan sát còn mở: thiết kế và yêu cầu

| Mục | Nội dung |
|---|---|
| Trạng thái | **Đề xuất — điều phối viên duyệt theo ủy quyền Project Owner** (lệnh 16–17/12/2026 và 25/12/2026). Không phải nghiệm thu |
| Ngày | 25/12/2026 |
| Người viết | solution-architect |
| Căn cứ | `TASK-027-remaining-plan.md` §3 TASK-039 và Q28; `TASK-027_Quyet_dinh_Project_Owner.md` (các dòng 06/12, 21/12, 25/12/2026 về TASK-039); ADR-003 §4.1, §4.5; `overview.md` bất biến A; ADR-002 §4.6 (TASK-035); ADR-005; mã tại `main` = `96ca0b3` |
| Baseline | `accept/TASK-037` = `9715077`, manifest phạm vi TASK-037, 354 tệp `07EBE901E6AEC992197ED82353E9331093BEA557E310E02D62E88D7F2022408B` |
| Liên quan | ADR-003 §4.1.1 (bổ sung cùng ngày, trỏ về tài liệu này) |

TASK-039 gồm năm mục. Mục 1–3 theo quyết định điều phối viên 25/12/2026. Mục 4 (NUL bị log `FormValueLength`, IM-D5) theo quyết định 21/12/2026. Mục 5 (hạn mức log 413/429 dùng chung) theo quyết định 25/12/2026 về QC-TASK-034.
Mỗi mục có tiêu chí riêng. Developer có thể làm và nộp theo từng mục (mỗi mục một commit), QC kiểm một lượt.

Thứ tự đề xuất: mục 1 → mục 2 → mục 3 → mục 4 → mục 5. Mục 2 dùng lại quy tắc trạng thái mà mục 1 chạm vào.

---

## 1. Mục 1: tách token dữ liệu phân tích khỏi token chống ghi đè

### 1.1 Hiện trạng (đọc mã tại `96ca0b3`)

- `AnalysisStudy.ConcurrencyToken` (Guid, `IsConcurrencyToken()` trong `AnalyzerDbContext`) đang làm **hai việc**:
  1. chống ghi đè: form Sửa Study, nút Lưu trữ, Worksheet GR&R/AR&R, nhập GR&R/AR&R gửi token đã thấy; server so với token hiện tại;
  2. định danh snapshot phân tích: run lưu `SnapshotToken = token`; chỉ mục duy nhất `(StudyId, SnapshotToken, AlgorithmVersion)`; trạng thái "lịch sử" là `run.SnapshotToken != study.ConcurrencyToken`.
- Nơi tính "lịch sử": `GrrWorksheetService.GetHistoryAsync`, `GrrWorksheetService.GetAnalysisAsync`, `ArrAnalysisService.GetAsync`, `ReportVersionService.CheckAsync` (cả nhãn trong tệp báo cáo và cột `ReportRecords.RunWasHistorical`).
  Trang hiển thị: `GRR/Results`, `GRR/History`, `ARR/Results`, `Reports/Preview`, PDF/Excel (`AnalysisReport.Trace`).
- Nơi đổi token: `StudyService.CreateAsync`/`DuplicateAsync` (token mới), `UpdateAsync` (**luôn** đổi, kể cả khi chỉ sửa mô tả), `ArchiveAsync` (đổi);
  `GrrWorksheetService.SaveAsync`/`ImportAsync` (đổi khi có ô đổi); `ArrWorksheetService.CommitChangesAsync` (lưu và nhập AR&R, đổi khi có ô đổi).
  Phân tích (`AnalysisTransactions.WriteRunAsync` → `StudyWorkflow.MarkAnalyzed`) và phát hành báo cáo (R5) **không** đổi token.
- `StudyService.UpdateAsync` tính `analysisInputsChanged` từ: loại, số chi tiết, số người, số lần thử, LSL, USL, phương pháp. **Không gồm `MeasurementUnit`**.
  Trong khi đó payload GR&R (`GrrAnalysisSnapshot`) lưu `MeasurementUnit` và báo cáo in nó ở bảng "Cấu hình tại lần chạy".
- Hệ quả 1 (Q28): sửa chỉ mô tả (Mã, Tên, Mã model, Mã/Tên công đoạn, Mô tả) đổi token → run hiện hành thành "Kết quả lịch sử. Dữ liệu hoặc cấu hình đã thay đổi.", dù dữ liệu phân tích không đổi.
  `Status`/`AnalysisOutdated` thì giữ nguyên (quyết định BUG-011 (4) ngày 06/12/2026). Kết quả là hai tín hiệu mâu thuẫn trên cùng trang.
- Hệ quả 2 (phát hiện khi đọc mã): sửa `MeasurementUnit` đổi token (run thành lịch sử) nhưng không tính lại `Status`/`AnalysisOutdated`. Đây cũng là mâu thuẫn, xử lý ở D2.
- Hệ quả 3: lưu trữ Study đổi token → run thành "lịch sử" dù dữ liệu không đổi. Xử lý ở D3.

### 1.2 Ràng buộc

1. Không đổi công thức, payload, `AlgorithmVersion`, bố cục báo cáo (`LayoutVersion`). Payload run chuẩn trùng byte (ADR-003 §9.5).
2. Không sửa run cũ, không sửa `ReportRecords` cũ (đều có tính bất biến; `ReportRecords` có trigger chỉ thêm).
3. Migration chỉ bổ sung, cột mới nullable. Không backfill bằng UPDATE trong migration.
4. Lập luận đúng đắn của phân tích ba pha (ADR-003 §4.1) phải giữ nguyên hoặc mạnh hơn, không yếu đi.
5. Chạy được bản cũ (`accept/TASK-037`) trên CSDL đã migrate (rollback ADR-004 §4.8). Sau đó chạy lại bản mới mà không sai trạng thái hiện hành/lịch sử.
6. Hành vi xung đột hiện có (thông điệp, mã HTTP 200/409) không đổi, trừ các điểm ghi rõ ở §1.8.

### 1.3 Các phương án

| | T0. Giữ nguyên | T1. Bỏ đổi token khi chỉ sửa mô tả | **T2. Thêm token dữ liệu phân tích, giữ `ConcurrencyToken` là phiên bản dòng** | T3. Tách hẳn: form dữ liệu so token phân tích, form mô tả so token mô tả |
|---|---|---|---|---|
| Sửa Q28 | Không | Có | Có | Có |
| Chống ghi đè form Sửa | Có | **Mất**: hai người sửa mô tả cùng lúc, người sau ghi đè người trước không báo | Có (không đổi) | Có |
| Bất biến A (`overview.md`) và ADR-003 §4.1 | Giữ | Giữ | **Giữ nguyên văn**, thêm bất biến A2 | Phải viết lại lập luận pha 3 theo token phân tích |
| Rollback chạy bản cũ | — | An toàn | An toàn nhờ cột gắn (§1.5) | An toàn nhờ cột gắn |
| Phạm vi sửa | 0 | Nhỏ | Infrastructure (5 dịch vụ), 1 migration; **Web không đổi** | Infrastructure + mọi trang Worksheet/nhập (token ẩn), Core contract |
| Bớt xung đột giả khi người khác sửa mô tả trong lúc mình nhập số đo | Không | Không | Không (giữ như hiện nay) | Có |
| Đánh giá | Loại | Loại (mất chống ghi đè) | **Chọn** | Để sau (§1.10), nếu người dùng thật gặp xung đột giả |

### 1.4 Thiết kế chọn (T2)

**Hai token, hai ý nghĩa:**

| Token | Ý nghĩa | Đổi khi | Dùng để |
|---|---|---|---|
| `ConcurrencyToken` (giữ nguyên) | Phiên bản dòng của Study **và** dữ liệu đầu vào | **Mọi** lần ghi Study hoặc dữ liệu đầu vào (như hiện nay, bất biến A giữ nguyên văn) | Chống ghi đè ở mọi form; pha 1 và pha 3 của phân tích so với token máy khách gửi |
| Token dữ liệu phân tích (mới) | Định danh "bộ dữ liệu mà bộ tính dùng" | **Chỉ** khi dữ liệu phân tích đổi (§1.6) | `SnapshotToken` của run mới; tìm run cùng snapshot; xác định hiện hành/lịch sử |

**Cột mới trên `AnalysisStudies`** (migration `AddAnalysisDataToken`, hai cột `TEXT NULL`, không chỉ mục, không giá trị mặc định, không UPDATE dữ liệu):

| Cột | Kiểu | Ý nghĩa |
|---|---|---|
| `AnalysisDataToken` | `Guid?` | Token dữ liệu phân tích do bản mới ghi |
| `AnalysisDataTokenBase` | `Guid?` | Giá trị `ConcurrencyToken` tại lần ghi gần nhất của bản mới. Dùng để phát hiện dòng đã bị một bên **không biết** cột mới ghi sau đó (bản cũ khi rollback, công cụ ngoài) |

**Token phân tích hiệu lực** (một hàm duy nhất, mọi nơi dùng hàm này, không tự so sánh):

```text
Effective(s) = (s.AnalysisDataToken != null && s.AnalysisDataTokenBase == s.ConcurrencyToken)
               ? s.AnalysisDataToken
               : s.ConcurrencyToken
```

- Dòng cũ (hai cột null) → `Effective = ConcurrencyToken`, đúng như hành vi hiện tại. Không cần backfill.
- Bên không biết cột mới đổi `ConcurrencyToken` → `Base` lệch → quay về `ConcurrencyToken`. Đây là hướng **bảo thủ**: tệ nhất là một run đúng bị coi là lịch sử, không bao giờ một run sai bị coi là hiện hành.

**Hiện thực (Infrastructure, `internal static class StudyTokens`, cùng thư mục `Services`):**

| Hàm | Làm gì | Ai gọi |
|---|---|---|
| `Effective(AnalysisStudy)` | Công thức trên | Mọi nơi đọc |
| `InitializeNew(AnalysisStudy)` | `ConcurrencyToken` = Guid mới; `AnalysisDataToken` = Guid mới **khác** `ConcurrencyToken`; `Base` = `ConcurrencyToken` | Tạo, Nhân bản |
| `RenewAnalysisData(AnalysisStudy)` | `ConcurrencyToken` mới; `AnalysisDataToken` mới; `Base` = `ConcurrencyToken` mới | Ghi dữ liệu phân tích (§1.6) |
| `RenewRowOnly(AnalysisStudy)` | `a = Effective(s)` (tính **trước** khi đổi); `ConcurrencyToken` mới; `AnalysisDataToken = a`; `Base` = `ConcurrencyToken` mới | Ghi không đụng dữ liệu phân tích (§1.6) |

Ghi chú:
- Tạo mới cho hai token khác nhau là có chủ đích: test nào dùng nhầm token này thay token kia sẽ đỏ ngay.
- `RenewRowOnly` "vật chất hóa" token cho dòng cũ: dòng cũ null sau lần sửa mô tả đầu tiên có `AnalysisDataToken` = `ConcurrencyToken` cũ, nên run hiện hành của dòng cũ vẫn hiện hành.
- Sau TASK-039, phép gán `ConcurrencyToken` chỉ được xuất hiện trong `StudyTokens` (dây báo, §1.9 T-W2). Mỗi đường ghi ở §1.6 gọi đúng một hàm `StudyTokens`.
- Không thêm `AnalysisDataToken` vào `IsConcurrencyToken()`: `ConcurrencyToken` vẫn là token EF duy nhất.
- Core không đổi. Web không đổi (các trang đọc `IsHistorical` từ dịch vụ). `StudyDetails`/`StudySummary` không cần trường mới.

### 1.5 Dữ liệu cũ, run cũ và rollback

| Tình huống | Hành vi | Vì sao đúng |
|---|---|---|
| Study cũ (hai cột null), run hiện hành R1 (`SnapshotToken = ConcurrencyToken` hiện tại) | R1 vẫn hiện hành | `Effective` = `ConcurrencyToken` |
| Study cũ, sửa chỉ mô tả bằng bản mới | `RenewRowOnly`: `AnalysisDataToken` = token cũ, R1 vẫn hiện hành; phân tích lại → dùng lại R1 (`Analysis.ReuseRun`), không có run trùng | `FindRun` theo token hiệu lực |
| Study cũ đã bị sửa mô tả **trước** TASK-039 (R1 đang là lịch sử) | R1 vẫn lịch sử. Phân tích lại tạo R2 (payload trùng R1, run mới) | Không sửa run, không đoán. Trước TASK-035 không có nhật ký để chứng minh chỉ mô tả đổi. **Không có công cụ "sửa lại" trạng thái lịch sử** |
| Run cũ | Không đổi byte nào. `SnapshotToken` cũ là giá trị `ConcurrencyToken` cũ. GUID không trùng với token phân tích mới nên chỉ mục duy nhất không xung đột | Mọi token là Guid mới |
| `ReportRecords` cũ | Không đổi. `RunWasHistorical` cũ (có thể `true` vì sửa mô tả) là sự thật tại lúc phát hành | Bản ghi chỉ thêm |
| Rollback: bản cũ chạy trên CSDL đã migrate | Bản cũ bỏ qua hai cột, so `SnapshotToken` với `ConcurrencyToken`. Run hiện hành sau một lần sửa mô tả bằng bản mới hiện là "lịch sử" trên bản cũ, như hành vi cũ | Không sai dữ liệu |
| Bản cũ ghi dữ liệu (đổi `ConcurrencyToken`), rồi nâng cấp lại bản mới | `Base` ≠ `ConcurrencyToken` → `Effective` = `ConcurrencyToken`. Mọi run trước đó là lịch sử; run bản cũ tạo sau đó (`SnapshotToken` = `ConcurrencyToken`) là hiện hành | Cột gắn `Base` chặn trường hợp `AnalysisDataToken` cũ khớp nhầm một run cũ trong khi dữ liệu đã đổi |
| Công cụ ngoài sửa tay (bị cấm theo `deployment.md` §6.1) có đổi `ConcurrencyToken` | Như dòng trên | Bảo thủ |
| Công cụ ngoài sửa dữ liệu **mà không** đổi `ConcurrencyToken` | Sai như hiện nay (đã có, không phải do TASK-039) | Ngoài phạm vi; `deployment.md` §6.1 |

Migration `Down` (xóa hai cột) chỉ dùng cho test trên bản sao. Rollback thật **không** chạy `Down`: chạy bản cũ trên lược đồ mới (ADR-004 §4.8).
Developer phải kiểm SQL của migration chỉ là `ALTER TABLE "AnalysisStudies" ADD COLUMN …`, **không** dựng lại bảng (EF SQLite dựng lại bảng cho một số thao tác; dựng lại sẽ đụng khóa ngoại của `ReportRecords` và các bảng con).

### 1.6 Thao tác nào đổi token nào

"Dữ liệu phân tích" của Study gồm: số đo GR&R, đánh giá và chuẩn AR&R, **mọi** thuộc tính của `StudyConfiguration`
(số chi tiết, số người, số lần thử, `MeasurementUnit`, `AnalysisMethod`, LSL, USL) và `AnalysisStudy.Type`.
Không thuộc dữ liệu phân tích: `Code`, `Name`, `ModelCode`, `ProcessCode`, `ProcessName`, `Description`, `IsArchived`, `Status`, `AnalysisOutdated`, các cột thời điểm và người thực hiện.

| Thao tác | `ConcurrencyToken` | Token phân tích | `DatasetVersion` | `Status` / `AnalysisOutdated` | Run hiện hành |
|---|---|---|---|---|---|
| Tạo Study | mới | mới (khác) | 1 | Draft / false | — |
| Nhân bản | mới | mới (khác, không chép từ nguồn) | 1 | Draft / false | — (không chép run) |
| Sửa **chỉ** trường mô tả | mới | **giữ** | giữ | giữ (BUG-011 (4)) | **vẫn hiện hành** |
| Sửa trường cấu hình (có hoặc không kèm mô tả), gồm `MeasurementUnit` (D2) | mới | mới | giữ | `MarkInputsChangedAsync` | thành lịch sử |
| Lưu trữ (D3) | mới | **giữ** | giữ | giữ | vẫn hiện hành (phân tích bị chặn vì `IsArchived`) |
| Lưu/nhập GR&R có ô đổi | mới | mới | +1 | `MarkInputsChangedAsync` | thành lịch sử |
| Lưu/nhập AR&R có ô đổi | mới | mới | +1 | `MarkInputsChangedAsync` | thành lịch sử |
| Lưu/nhập không ô nào đổi (GR&R, AR&R) | giữ | giữ | giữ | giữ | giữ (như hiện nay, vẫn ghi 1 sự kiện kiểm toán) |
| Phân tích (pha 3) | giữ | giữ | giữ | `MarkAnalyzed` | run mới/dùng lại là hiện hành |
| Phát hành báo cáo | giữ | giữ | giữ | R5 (`Reported`) | giữ |
| Công cụ tính lại trạng thái (mục 2) | giữ | giữ | giữ | đổi | giữ |
| Thao tác tài khoản (Identity) | không chạm Study | | | | |

`StudyService.UpdateAsync`: `analysisInputsChanged` phải bằng "có thuộc tính `StudyConfiguration` nào đổi giá trị (sau chuẩn hóa như `ApplyConfiguration`) hoặc `Type` đổi".
Tức là thêm `MeasurementUnit` (so sau `NormalizeOptional`). Cùng một điều kiện quyết định cả việc gọi `RenewAnalysisData` lẫn `MarkInputsChangedAsync`.
Không được để hai điều kiện tách rời: lệch nhau thì trang hiện "lịch sử" mà cờ "lỗi thời" lại tắt, hoặc ngược lại.

### 1.7 Phân tích ba pha sau TASK-039

| Pha | Hiện nay | Sau TASK-039 |
|---|---|---|
| 1 (đọc trì hoãn) | So `ConcurrencyToken == token` máy khách và `DatasetVersion`; `FindRun(token)` | **Giữ** phép so với `token` máy khách. Trong cùng giao dịch đọc, lấy `snapshot = Effective(study)` từ đúng bản Study đã đọc; `FindRun(snapshot)` |
| 2 (tính) | Không đổi | Không đổi |
| 3 (ghi ngắn) | Đọc lại; so `ConcurrencyToken == token`, `DatasetVersion`, `IsArchived`; `findExisting(token)`; run mới `SnapshotToken = token` | **Giữ** ba phép so cũ, thêm `Effective(study) == snapshot` (phòng thủ, đã được phép so `ConcurrencyToken` bao hàm); `findExisting(snapshot)`; run mới `SnapshotToken = snapshot` |

Lập luận: pha 3 vẫn đòi `ConcurrencyToken` không đổi kể từ pha 1. Theo bất biến A (giữ nguyên), điều đó có nghĩa là không có lần ghi nào. Vậy `snapshot` đúng là token của dữ liệu đã đọc.
Lập luận của ADR-003 §4.1 vì vậy **không đổi**. TASK-039 chỉ đổi **giá trị lưu vào** `SnapshotToken` và **phép so** hiện hành/lịch sử.

Hệ quả giữ nguyên có chủ đích: người A mở Worksheet, người B sửa mô tả, A bấm Phân tích → A vẫn nhận "Dữ liệu hoặc cấu hình đã thay đổi. Hãy tải lại bảng." (như hiện nay). Xem §1.10.

Đọc hiện hành/lịch sử: 4 nơi ở §1.1 đổi `run.SnapshotToken != study.ConcurrencyToken` thành `run.SnapshotToken != StudyTokens.Effective(study)`.
Với truy vấn LINQ (`GetHistoryAsync`), đọc trước ba cột của Study, tính `Effective` trong C#, rồi dùng giá trị đó trong truy vấn run. Không dịch `Effective` sang SQL.
`ReportVersionService.CheckAsync` dùng cùng hàm, nên `TryCommitAsync` vẫn dựng lại tệp khi trạng thái hiện hành/lịch sử đổi giữa lúc dựng và lúc ghi.

### 1.8 Ảnh hưởng tới xung đột 409 và thông điệp hiện có

| Đường | Hiện nay | Sau TASK-039 |
|---|---|---|
| Sửa Study, Lưu trữ (`EnsureCurrent`, EF `IsConcurrencyToken`) | So `ConcurrencyToken`; lỗi trên trang HTTP 200 | **Không đổi** |
| Worksheet GR&R lưu/nhập/phân tích | So `ConcurrencyToken`; "Dữ liệu đã thay đổi. Hãy tải lại bảng trước khi lưu." | **Không đổi** |
| Worksheet AR&R lưu/phân tích | So `ConcurrencyToken`; 409 cho xung đột phiên bản (BUG-015) | **Không đổi** |
| Nhập AR&R (xem trước → xác nhận) | So `ConcurrencyToken` | **Không đổi** |
| Phát hành báo cáo (409 mã báo cáo trùng) | Không dùng token | **Không đổi** |
| Trang Kết quả/Lịch sử/Xem trước sau khi **chỉ** sửa mô tả | "Kết quả lịch sử…" | "Kết quả hiện hành" (không còn cảnh báo) |
| Sau khi lưu trữ (D3) | "Kết quả lịch sử…" | "Kết quả hiện hành" |
| Sau khi đổi `MeasurementUnit` (D2) | "Kết quả lịch sử…" nhưng `AnalysisOutdated` không bật, `Status` giữ | "Kết quả lịch sử…" **và** `AnalysisOutdated`/`Status` tính lại theo BUG-011 (3) |
| Phát hành báo cáo từ run sau khi chỉ sửa mô tả | `RunWasHistorical = true`, không chuyển `Reported` | `RunWasHistorical = false`, R5 chuyển `Reported` (nếu chưa lưu trữ) |
| Nhật ký kiểm toán `Study.Edit` | `analysisInputsChanged` không tính đơn vị | Tính cả đơn vị (D2). Không thêm loại sự kiện mới |

### 1.9 Tiêu chí nghiệm thu đo được và test cần có

**Tiêu chí (AC):**

| Mã | Tiêu chí | Đo bằng |
|---|---|---|
| AC1-1 | GR&R và AR&R: phân tích → sửa riêng từng trường mô tả (6 trường) → `IsHistorical = false` ở cả 4 nơi đọc; `Status`, `AnalysisOutdated`, `DatasetVersion` giữ; `ConcurrencyToken` đổi | Test tích hợp T-B1 |
| AC1-2 | Sau AC1-1, phân tích lại với token mới → **cùng `RunId`**, số dòng bảng run không tăng, có đúng 1 sự kiện `Analysis.ReuseRun` | T-B2 |
| AC1-3 | Sửa từng trường cấu hình (7 trường `StudyConfiguration` + `Type`) → run thành lịch sử, `AnalysisOutdated = true`, `Status` theo BUG-011 (1) | T-B3 |
| AC1-4 | Lưu/nhập GR&R, lưu/nhập AR&R có ô đổi → lịch sử; không ô nào đổi → giữ hiện hành, token không đổi | T-B4 |
| AC1-5 | Lưu trữ → run vẫn hiện hành; phân tích bị từ chối "Nghiên cứu đã lưu trữ."; không có run mới (theo D3) | T-B5 |
| AC1-6 | CSDL cũ (tạo từ lược đồ `accept/TASK-037`, có Study GR&R/AR&R với run hiện hành và run lịch sử): sau migrate, mọi run giữ đúng trạng thái; byte của run và `ReportRecords` không đổi; hai cột mới null | T-M1 |
| AC1-7 | Mô phỏng rollback: sau khi bản mới ghi, một kết nối ngoài đổi `ConcurrencyToken` và một số đo (như bản cũ) → mọi run trước thành lịch sử; phân tích bằng bản mới tạo run có `SnapshotToken = ConcurrencyToken` | T-M2 |
| AC1-8 | Bất biến A (`TokenInvariantTests`, nguyên văn, không sửa khẳng định) PASS; bất biến A2 (T-I1) PASS; mutation bỏ đổi token phân tích ở **bất kỳ** đường ghi dữ liệu nào → test FAIL; mutation đổi token phân tích ở đường chỉ mô tả → test FAIL | T-I1, QC mutation |
| AC1-9 | Payload run chuẩn trùng byte 6/6, `AlgorithmVersion` và `LayoutVersion` không đổi | Test sẵn có ADR-003 §9.5 |
| AC1-10 | Migration chỉ có `ADD COLUMN`; số trigger sau migrate không đổi (AuditEvents 3, bảng báo cáo 6) *(Ghi chú 26/12/2026: từ TASK-041 câu này hiểu là "migration TASK-039 `20261225170000_AddAnalysisDataToken` không đổi trigger", kiểm bằng cách migrate tới đúng migration đó (T-M3 đã sửa trong TASK-041). Tập trigger sau migration **cuối** do test Task041 khẳng định, hiện 17 tên)* | T-M3 |
| AC1-11 | Release 0 lỗi/0 cảnh báo; toàn bộ hồi quy PASS ×2, 0 SKIP, cả `Database:WriteGate:Enabled` true và false; E2E Edge PASS | Bằng chứng chuẩn |

**Danh sách test (developer viết; tên gợi ý):**

| Mã | Test | Nội dung |
|---|---|---|
| T-I1 | `Task039.AnalysisTokenInvariantTests.EveryWritePath_RenewsAnalysisToken_OnlyWhenAnalysisInputsChange` | `SaveChangesInterceptor`, mỗi lần `SaveChanges`, theo từng Study: (a) có thêm/sửa/xóa `GrrObservation`/`ArrAssessment`/`ArrReference`, có thuộc tính `StudyConfiguration` bị sửa hoặc `AnalysisStudy.Type` bị sửa → `Effective` sau ≠ trước **và** `Base` = `ConcurrencyToken` mới; (b) chỉ có thuộc tính khác của `AnalysisStudy` bị sửa → `Effective` sau = trước. Theory gồm mọi đường của §1.6: lưu/nhập GR&R (đổi, thêm/xóa, không đổi), lưu/nhập AR&R, sửa từng trường cấu hình, sửa từng trường mô tả, lưu trữ, tạo, nhân bản, phân tích GR&R/AR&R, phát hành báo cáo, công cụ mục 2 |
| T-I2 | `…Guard_DetectsMissingAnalysisTokenRenewal` | Tự kiểm của bộ canh: sửa số đo và chỉ đổi `ConcurrencyToken` → bộ canh báo |
| T-W1 | Giữ `InputWriteSites_InSource_MatchReviewedCatalog` | Chỉ cập nhật số đếm nếu thật sự có đường ghi mới, kèm chú thích (`overview.md` A, mục "Khi thêm đường ghi mới") |
| T-W2 | `…TokenAssignments_OnlyInStudyTokens` | Dây báo: quét `src/MSA.Analyzer.Infrastructure` (trừ `Migrations`): mọi phép gán `ConcurrencyToken`, `AnalysisDataToken`, `AnalysisDataTokenBase` của thực thể (dạng `x.ConcurrencyToken =` và trong khởi tạo đối tượng `ConcurrencyToken = Guid.NewGuid()`) chỉ nằm trong `StudyTokens.cs`; mọi phép so `SnapshotToken` với token của Study đi qua `StudyTokens.Effective`. Thuộc tính `ConcurrencyToken` của PageModel ở Web (giá trị form) không thuộc phạm vi quét |
| T-B1..B5 | `Task039.HistoricalStatusTests.*` | AC1-1 đến AC1-5, cho cả GR&R và AR&R; đọc qua dịch vụ **và** qua HTTP (`/GRR/Results`, `/GRR/History`, `/ARR/Results`, `/Reports/Preview`): có/không có chuỗi "Kết quả lịch sử" |
| T-B6 | `…ReportIssue_AfterDescriptionEdit_IsCurrent` | Phát hành sau sửa mô tả: `RunWasHistorical = false`, `Status = Reported`; PDF có "Kết quả hiện hành" |
| T-B7 | `…ConcurrentDescriptionEdit_BetweenPhase1And3_IsRejected` | Giữ hành vi W1: sửa mô tả chen giữa pha 1 và pha 3 → từ chối với `ChangedMessage`, không có run (cùng kiểu chèn của `ThreePhaseAnalysisTests`) |
| T-B8 | `…TwoAnalyses_AfterDescriptionEdit_OneRun` | Hai phân tích đồng thời cùng snapshot sau sửa mô tả → đúng 1 run |
| T-M1 | `Task039.MigrationTests.Upgrade_FromTask037Schema_KeepsRunsAndStatuses` | AC1-6 (dựng CSDL bằng migration tới `ReportVersionInsertGuard`, chèn dữ liệu, rồi migrate) |
| T-M2 | `…OldWriterAfterNewWriter_FallsBackToConcurrencyToken` | AC1-7; kèm mutation bỏ điều kiện `Base` → test phải FAIL |
| T-M3 | `…Migration_IsAddColumnOnly_TriggersUnchanged` | AC1-10 |
| T-L1 | `…LegacyRow_DescriptionEdit_MaterializesToken` | Dòng cũ null: sửa mô tả → `AnalysisDataToken` = `ConcurrencyToken` cũ, R1 hiện hành; sửa dữ liệu → lịch sử |
| T-L2 | `…LegacyHistoricalRun_StaysHistorical` | Run đã lịch sử trước nâng cấp vẫn lịch sử, phân tích lại tạo run mới |

Test cũ có thể đổi kỳ vọng do D2/D3 (ví dụ một test đang khẳng định run thành lịch sử sau khi lưu trữ hoặc đổi đơn vị): developer **liệt kê từng test** trong báo cáo kèm lý do (D2/D3). Không được đổi kỳ vọng test nào ngoài danh sách đó.

**Văn bản bổ sung cho `docs/architecture/overview.md`** (developer chép trong nhánh TASK-039, ngay sau phần A):

> ### A2. Token dữ liệu phân tích chỉ đổi khi dữ liệu phân tích đổi (TASK-039)
>
> `ConcurrencyToken` vẫn đổi ở mọi lần ghi (phần A). Run lưu `SnapshotToken` = **token phân tích hiệu lực** `StudyTokens.Effective(study)`. Hiện hành/lịch sử là `SnapshotToken != Effective(study)`.
> Token phân tích đổi khi và chỉ khi số đo, đánh giá/chuẩn, thuộc tính `StudyConfiguration` hoặc `Type` đổi. Sửa mô tả, lưu trữ, phân tích, phát hành báo cáo không đổi token phân tích.
> Mọi phép gán token chỉ nằm trong `StudyTokens`. Bảo vệ: `Task039.AnalysisTokenInvariantTests`, dây báo `TokenAssignments_OnlyInStudyTokens`.
> Thêm đường ghi mới: chọn `RenewAnalysisData` hoặc `RenewRowOnly`, thêm ca vào hai test bất biến, solution-architect review.

### 1.10 Điểm quyết định và phần để sau

| Mã | Điểm | Khuyến nghị | Phương án khác và hệ quả |
|---|---|---|---|
| D1 | Chọn T2 (token phân tích + cột gắn `Base`), giữ nguyên bất biến A và lập luận ADR-003 §4.1 | **Duyệt** | T3: bớt xung đột giả nhưng sửa mọi trang dữ liệu và lập luận pha 3; làm sau nếu cần |
| D2 | `MeasurementUnit` là dữ liệu phân tích: đổi đơn vị → run thành lịch sử **và** `AnalysisOutdated`/`Status` tính lại (bổ sung cách hiểu "cấu hình phân tích" của BUG-011 (3)) | **Duyệt**. Lý do: payload GR&R và báo cáo in đơn vị như cấu hình tại lần chạy; số liệu ứng với đơn vị đó | Coi đơn vị là mô tả: run vẫn hiện hành, nhưng báo cáo in đơn vị cũ trong khi Study hiện đơn vị mới |
| D3 | Lưu trữ không đổi token phân tích (run vẫn hiện hành) | **Duyệt**. Lý do: dữ liệu không đổi; phân tích sau lưu trữ đã bị chặn bằng `IsArchived` ở pha 1 và pha 3 | Giữ như cũ: lưu trữ làm run thành lịch sử, với thông điệp "Dữ liệu hoặc cấu hình đã thay đổi" không đúng sự thật |
| D4 | Không có công cụ sửa lại run đã bị coi là lịch sử trước TASK-039 | **Duyệt** | Sửa dựa trên nhật ký kiểm toán: chỉ có từ TASK-035, không chứng minh được cho dữ liệu cũ hơn |

Để sau (không thuộc TASK-039): T3 (form dữ liệu so token phân tích, bớt xung đột giả khi người khác chỉ sửa mô tả). Chỉ mở nếu người dùng thật gặp xung đột này.

---

## 2. Mục 2: tính lại trạng thái Study cũ có `AnalysisOutdated = 1` nhưng chưa có run

### 2.1 Bối cảnh

Trước DEV-FIX-027A (BUG-011), cờ `AnalysisOutdated` có thể bật dù Study chưa từng phân tích. Quy tắc từ 06/12/2026 (`StudyWorkflow.MarkInputsChangedAsync`):
`AnalysisOutdated` = có ít nhất một run **cùng loại** Study; `Status` = `DataReady` nếu dữ liệu đã lưu đủ điều kiện, ngược lại `Draft`.
Dòng cũ không tự sửa cho tới lần ghi kế tiếp, nên Tổng quan và bộ lọc trạng thái đếm sai.

### 2.2 Chọn cách làm

| | S1. Tệp SQL chạy tay | **S2. Lệnh một lần của ứng dụng, như `create-admin`** |
|---|---|---|
| Tính `DataReady` | Không làm được đúng bằng SQL: điều kiện sẵn sàng GR&R/AR&R nằm trong mã (giới hạn LIM, phương pháp, LSL/USL, tổ hợp thiếu/trùng) | Gọi đúng `StudyWorkflow` hiện có |
| Kiểm toán TASK-035 | Phải viết tay INSERT `AuditEvents` | Dùng `AuditTrail` có sẵn, cùng giao dịch |
| Cổng ghi, bộ canh | Ngoài cổng (bị `deployment.md` §6.1 cấm khi ứng dụng chạy) | Qua cổng của tiến trình lệnh |
| Đánh giá | Chỉ dùng câu SELECT để **xem trước** (§2.4) | **Chọn** |

### 2.3 Yêu cầu cho developer

| # | Yêu cầu |
|---|---|
| R2-1 | Lệnh `dotnet MSA.Analyzer.Web.dll recompute-study-status [--apply] [--yes]`, cùng cách nhận tham số cấu hình host như `create-admin` (`--ConnectionStrings:AnalyzerDatabase "…"`, `--environment Production`). Mặc định là **xem trước** (không ghi gì) |
| R2-2 | Lệnh được nhận **trước** `MigrateAsync` trong `Program.cs`. Có migration chưa áp → từ chối, mã 2: "CSDL chưa được nâng cấp lên phiên bản này. Khởi động ứng dụng một lần (hoặc chạy create-admin) rồi chạy lại." Nhờ đó xem trước thật sự không ghi |
| R2-3 | Phạm vi chọn: `AnalysisOutdated = 1`, **không** có run cùng loại, `IsArchived = 0`. Study đã lưu trữ khớp điều kiện: chỉ đếm và in "bỏ qua (đã lưu trữ)", không sửa |
| R2-4 | Với mỗi Study được chọn: `AnalysisOutdated` → 0. `Status` ∈ {`Draft`, `DataReady`} → tính lại theo readiness hiện có. `Status` là `Analyzed`/`Reported` mà không có run: **không sửa**, in "bất thường, cần kiểm tra tay" |
| R2-5 | Không đổi `ConcurrencyToken`, token phân tích, `DatasetVersion`, `UpdatedAtUtc`, `UpdatedByUserId`, không chạm run, dữ liệu đo, báo cáo. Lý do: không phải ghi dữ liệu đầu vào (bất biến A: thao tác không đổi dữ liệu đầu vào thì không đổi token) |
| R2-6 | `--apply`: một giao dịch ghi cho toàn bộ (qua `BeginWriteTransactionAsync`, tức là qua cổng). Đọc lại điều kiện R2-3 **trong** giao dịch, nên dòng vừa đổi bởi người khác không bị sửa nhầm. Mỗi Study đổi có 1 sự kiện `Study.StatusRecompute` (thêm vào `AuditActions`, nhãn tiếng Việt cho trang `/Audit`), `UserName = system`, `UserId`/`ClientIp` null (hiển thị "Hệ thống"), `Details` = `{ oldStatus, newStatus, oldOutdated: true, newOutdated: false, tool: "recompute-study-status" }` |
| R2-7 | Không có `--yes`: hỏi xác nhận "Gõ CO để tiếp tục" (stdin chuyển hướng thì đọc một dòng). Trả lời khác → mã 2, không ghi |
| R2-8 | An toàn khi ứng dụng đang chạy: `--apply` **từ chối** (mã 2) nếu dấu vết `<tên CSDL>.instance` cho thấy tiến trình ứng dụng còn sống, theo quy tắc của `MSA.Backup restore` (ADR-003 §4.5.10). Thông điệp hướng dẫn dừng App Pool hoặc đặt `app_offline.htm`. Xem trước vẫn chạy được khi ứng dụng chạy (chỉ đọc) |
| R2-9 | Đầu ra tiếng Việt, một dòng mỗi Study: mã, loại, trạng thái cũ → mới, cờ cũ → mới. Dòng tổng kết: số Study đã đổi, bỏ qua (lưu trữ), bất thường. Chạy lại lần hai → 0 Study đổi (lũy đẳng) |
| R2-10 | Mã thoát: 0 thành công (kể cả không có gì để đổi); 2 tham số sai, từ chối (migration chưa áp, ứng dụng đang chạy, không xác nhận); 1 lỗi khác. Thông điệp lỗi theo ADR-004 §4.7 (câu chính tiếng Việt, chi tiết .NET trong ngoặc) |
| R2-11 | `deployment.md` (technical-writer hoặc developer trong cùng nhánh): quy trình "sao lưu `predeploy` → xem trước → dừng ứng dụng → `--apply` → khởi động → kiểm Tổng quan". Lệnh **không** tự chạy khi khởi động, không chạy trên `App_Data` thật trong TASK-039 |

**Tiêu chí:** test cho R2-2 (từ chối khi có migration chưa áp), R2-3/R2-4 (bảng ca: Draft đủ dữ liệu → DataReady; Draft thiếu → Draft; DataReady → DataReady; lưu trữ → bỏ qua; Analyzed không run → bất thường; có run cùng loại → không chọn; có run khác loại sau khi đổi loại → được chọn),
R2-5 (so byte mọi cột khác của Study và mọi bảng khác trước/sau), R2-6 (số sự kiện = số Study đổi; rollback giao dịch thì 0 sự kiện), R2-7, R2-8 (dấu vết sống → từ chối), R2-9 (lần hai 0), R2-10 (mã thoát), và T-I1 của mục 1 có ca công cụ này.

### 2.4 Câu SELECT xem trước (chỉ đọc, cho QC và vận hành)

Mở bản sao hoặc mở `Mode=ReadOnly`; không giữ giao dịch đọc lâu (`deployment.md` §6.1). `Type` lưu dạng chuỗi `Grr`/`Arr`, cờ lưu 0/1.

```sql
SELECT s.Code, s.Type, s.Status, s.IsArchived
FROM AnalysisStudies AS s
WHERE s.AnalysisOutdated = 1
  AND ((s.Type = 'Grr' AND NOT EXISTS (SELECT 1 FROM GrrAnalysisRuns AS r WHERE r.StudyId = s.Id))
    OR (s.Type = 'Arr' AND NOT EXISTS (SELECT 1 FROM ArrAnalysisRuns AS r WHERE r.StudyId = s.Id)))
ORDER BY s.Code;
```

Kết quả phải trùng danh sách lệnh in ở chế độ xem trước (thêm các dòng `IsArchived = 1` được in là "bỏ qua").

---

## 3. Mục 3: trang 400 tiếng Việt khi Host không hợp lệ

### 3.1 Hiện trạng

`WebApplication` tự thêm middleware Host Filtering (`AllowedHosts`) vào **đầu** pipeline, qua startup filter, trước mọi middleware trong `Program.cs`.
Khi từ chối, middleware tự ghi thân HTML tiếng Anh ("Bad Request - Invalid Hostname"). Vì thân đã ghi và middleware đứng ngoài, `UseStatusCodePagesWithReExecute` không chạy.
Theo đọc mã, `UseSecurityHeaders` cũng không chạy cho phản hồi này (phản hồi có thể thiếu CSP/`X-Frame-Options`). **NOT VERIFIED**: developer xác nhận bằng test trước khi sửa.

### 3.2 Yêu cầu

| # | Yêu cầu |
|---|---|
| R3-1 | **Không nới Host Filtering:** danh sách `AllowedHosts`, mặc định Production (`localhost;127.0.0.1;[::1]`), quy tắc so khớp và mã 400 giữ nguyên. Không thêm khóa cấu hình tắt hay nới. Middleware chuẩn vẫn là nơi quyết định |
| R3-2 | Phản hồi bị từ chối: HTTP 400, `Content-Type: text/html; charset=utf-8`, `Cache-Control: no-store`, thân là trang tĩnh tiếng Việt, ví dụ tiêu đề "Địa chỉ truy cập không hợp lệ" và câu "Máy chủ không phục vụ tên miền hoặc địa chỉ này. Hãy mở ứng dụng bằng địa chỉ do bộ phận IT cung cấp." |
| R3-3 | Trang **không** hiển thị lại giá trị Host hay đường dẫn người dùng gửi (tránh chèn nội dung). Không có script, không có `style` nội tuyến, không tải CSS/JS (trình duyệt sẽ xin tệp đó với cùng Host sai và lại bị 400). HTML thuần, hợp CSP ADR-005 |
| R3-4 | Phản hồi có đủ header của `deployment.md` §8.1 (CSP đúng chuỗi hằng số, `Permissions-Policy`, `X-Content-Type-Options`, `X-Frame-Options`, `Referrer-Policy`), mỗi header đúng một lần. Lấy giá trị từ `SecurityHeaders`, không chép chuỗi |
| R3-5 | Yêu cầu bị từ chối không chạy tới định tuyến, Razor Page, xác thực, giới hạn tần suất hay CSDL. POST với Host sai không ghi gì |
| R3-6 | `HEAD` với Host sai: 400, không thân |
| R3-7 | Cách làm gợi ý (developer chọn, phải chứng minh R3-1..R3-6 bằng test): đặt `HostFilteringOptions.IncludeFailureMessage = false`, và đăng ký một startup filter bọc **ngoài** startup filter Host Filtering (thứ tự đăng ký `IStartupFilter`). Startup filter này đánh dấu `HttpContext` khi yêu cầu đã đi qua Host Filtering, và chỉ ghi trang ở R3-2 khi phản hồi là 400, chưa bắt đầu gửi và chưa có dấu đó. Không tự viết lại logic so khớp Host |
| R3-8 | Log: giữ log sẵn có của Host Filtering; không thêm log mức Warning cho mỗi yêu cầu (tránh đầy log khi bị quét). Nếu muốn có tín hiệu vận hành thì dùng `RequestLimitLogger` (giới hạn tần suất) với `LimitKind` riêng |

**Tiêu chí:** test HTTP (`WebApplicationFactory`, môi trường Production): Host `evil.example` với GET `/Studies`, POST `/Studies/Create`, `/healthz`, `/css/site.css`, HEAD → 400, thân tiếng Việt (trừ HEAD), không chứa "Bad Request" hay "evil.example", header R3-4 đúng một lần;
Host hợp lệ → hành vi cũ (200/302), các trang 400 khác (antiforgery, giới hạn form) vẫn qua `/StatusCode/400` như cũ; mutation bỏ `IncludeFailureMessage = false` hoặc bỏ startup filter → test FAIL. `deployment.md` §6 dòng `AllowedHosts`: "Host lạ trả 400" kèm mô tả trang mới.

---

## 4. Mục 4: NUL trong giá trị form bị phân loại là `FormValueLength` (IM-D5)

Căn cứ: bản nháp `Report_progress\TASK-032\drafts\docs\architecture\ADR-003-bo-sung-4.5.10-dau-vet-tien-trinh.md` §7.2; quyết định 21/12/2026 đưa vào TASK-039.

| # | Yêu cầu |
|---|---|
| R4-1 | Developer xác định thành phần trả 400 khi giá trị form có ký tự NUL (`%00`), ghi vào báo cáo kèm thông điệp ngoại lệ gốc |
| R4-2 | Thêm `RequestFailureReason.FormMalformed` (và `RequestLimitKind` tương ứng nếu log cần). Trang 400: "Biểu mẫu chứa ký tự hoặc dữ liệu không hợp lệ", hướng dẫn tải lại trang |
| R4-3 | **Không đổi** hai trường hợp đã chấp nhận: thông điệp "key … or value length limit" vẫn là `FormValueLength` (Project Owner 13/12/2026, QC-TASK-029 §8); giới hạn phần đầu multipart vẫn theo BUG-018 |
| R4-4 | Phân loại theo kiểu ngoại lệ hoặc mẫu thông điệp đã xác định ở R4-1, không đoán theo "mọi lỗi khác". Lỗi chưa biết giữ nhánh hiện tại |

**Tiêu chí:** test bảng ca của `ClassifyFormError` (các ca cũ giữ nguyên kết quả); test HTTP gửi NUL → 400 với thông điệp R4-2 và log `LimitKind` mới; không còn ghi `FormValueLength` cho ca NUL.

## 5. Mục 5: hạn mức log của 413 và 429 dùng chung (QC-TASK-034, phát hiện ngoài phạm vi mục 6)

| # | Yêu cầu |
|---|---|
| R5-1 | `RequestLimitLogger` tách hạn mức theo nhóm: (a) vượt giới hạn kích thước/số trường (413/400 hiện có); (b) giới hạn tần suất/đồng thời (429). Mỗi nhóm 30 dòng/60 giây, `SuppressedSinceLast` theo nhóm. Không đổi định dạng dòng log hiện có |
| R5-2 | Không đổi mã HTTP, trang lỗi, `Retry-After` (300 s của đăng nhập giữ theo quyết định 25/12/2026) |

**Tiêu chí:** test thời gian giả: 40 lần 429 rồi 1 lần 413 trong cùng cửa sổ → dòng 413 vẫn được ghi; mỗi nhóm tối đa 30 dòng; `SuppressedSinceLast` đúng theo nhóm.

---

## 6. Rủi ro

| Rủi ro | Mức | Giảm thiểu |
|---|---|---|
| Một đường ghi dữ liệu phân tích dùng `RenewRowOnly` → run sai bị coi là hiện hành | **Cao** nếu xảy ra | T-I1 theo mọi đường; dây báo T-W2; QC mutation từng điểm gọi; review kiến trúc |
| Tính `Effective` ở nhiều nơi, mỗi nơi một kiểu | Trung bình | Một hàm duy nhất; T-W2 mở rộng: không so `SnapshotToken` với `ConcurrencyToken` trực tiếp ngoài `StudyTokens` |
| Rollback rồi nâng cấp lại làm run cũ khớp nhầm | Trung bình | Cột `Base` (§1.5); T-M2 + mutation |
| Migration dựng lại bảng `AnalysisStudies` | Trung bình | T-M3 kiểm SQL chỉ có `ADD COLUMN` |
| Lệnh mục 2 chạy khi ứng dụng đang chạy | Trung bình | R2-8 từ chối; quy trình sao lưu trước |
| Startup filter mục 3 đặt sai thứ tự → trang không hiện hoặc Host Filtering bị bỏ qua | Trung bình | Test R3 với Host sai và Host đúng; mutation |

## 7. Rollback

- Mục 1: triển khai lại `accept/TASK-037` (chạy trên lược đồ mới, §1.5). Không chạy `Down`. Hai cột còn lại vô hại.
- Mục 2: lệnh chỉ đổi `Status`/`AnalysisOutdated` của dòng được chọn và có sự kiện kiểm toán cho từng dòng. Muốn hoàn tác thì khôi phục bản sao `predeploy` chụp ngay trước khi chạy (`backup-restore.md`).
- Mục 3–5: triển khai lại bản trước. Không có thay đổi dữ liệu.

## 8. NOT VERIFIED

- Thứ tự startup filter của Host Filtering trong .NET 10 và việc phản hồi 400 hiện thiếu header bảo mật: theo đọc tài liệu/mã, chưa chạy thử.
- Thành phần trả 400 cho NUL (mục 4).
- Chạy bản cũ trên CSDL có cột mới (§1.5) mới phân tích, chưa diễn tập. QC diễn tập ở QC-TASK-039 (UPG) hoặc TASK-033.
- Số Study thật khớp mục 2 trên `App_Data` của nhà máy: chưa biết.
