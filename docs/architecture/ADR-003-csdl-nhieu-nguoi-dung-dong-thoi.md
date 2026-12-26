# ADR-003: CSDL cho nhiều người dùng đồng thời

| Mục | Nội dung |
|---|---|
| Trạng thái | **APPROVED** (Project Owner, 07/12/2026, theo khuyến nghị) cho §1–§11 bản gốc. **Bổ sung §4.5 (17/12/2026): PROPOSED → Duyệt theo khuyến nghị (lệnh PO 17/12/2026)**, điều phối viên ghi thay Project Owner; Project Owner nên xem lại khi có thể. **Bổ sung §4.5.10 (21/12/2026): PROPOSED → APPROVED 21/12/2026** — dấu vết tiến trình độc lập với cổng ghi (IM-D1..IM-D5, §10.2); điều phối viên ghi thay Project Owner theo lệnh 17/12/2026. **Bổ sung §4.1.1 (25/12/2026, TASK-039): Đề xuất — điều phối viên duyệt theo ủy quyền Project Owner** (token dữ liệu phân tích; không đổi lập luận §4.1). Sửa lỗi chữ §4.5.10 mục 2 (25/12/2026, §12): không đổi quyết định. Ghi chú §2 mục 1 (26/12/2026, trigger TASK-041): ghi nhận hiện trạng, không đổi quyết định. |
| Ngày đề xuất | 06/12/2026; bổ sung §4.5 ngày 17/12/2026; bổ sung §4.1.1 ngày 25/12/2026 |
| Người đề xuất | solution-architect |
| Nguồn | SP-06 trong `TASK-027_Security_Performance_Report.md` §3 và §5.3; `PERF-05-concurrency.txt`, `PERF-06-write-during-analysis.txt`; QC-RETEST-027B §4.4 (3,8 s CPU mỗi lần xem trước 10.000 dòng). Bổ sung §4.5: `Report_progress\TASK-031\TASK-031_Development_Report.md` §5.2–5.3, §8; `TASK-031\Test_Evidence\perf\`, `Test_Evidence\experiments\write-gate\`, `Test_Evidence\experiments\busy-timeout\` |
| Liên quan | ADR-002 (kiểm toán ghi cùng giao dịch, giới hạn phân tích đồng thời), ADR-004 (một tiến trình, sao lưu), ADR-007 (outbox lệnh in), TASK-026 (phát hành báo cáo), TASK-031, DEV-FIX-031A (§7.4) |
| Project Owner duyệt | 07/12/2026: APPROVED theo khuyến nghị. PO-D1: giả định ≤ 50 tài khoản, ≤ 20 đồng thời → **giữ SQLite**. PO-D2: thông tin, chưa cung cấp (chỉ cần khi điều kiện 4.3 kích hoạt). PO-D3: **duyệt** ngưỡng N1–N8, N8 = "ghi p95 ≤ 2 s, max ≤ 5 s". 17/12/2026: WG-D1..WG-D6 (§10.1) — **Duyệt theo khuyến nghị (lệnh PO 17/12/2026)**. |

> Ghi chú đánh số: phần bổ sung đặt ở **§4.5** (không phải §4.3) vì §4.3 hiện là "Ngưỡng dùng SQLite và điều kiện kích hoạt chuyển CSDL" và đã được ADR-004, ADR-007 tham chiếu. Các mục §1–§4.4 giữ nguyên nội dung đã duyệt; §5–§11 được bổ sung (đánh dấu "Bổ sung 17/12/2026"), không xóa nội dung cũ.

## 1. Bối cảnh

### 1.1 Hiện trạng

- EF Core 10 + SQLite (`Microsoft.Data.Sqlite`), một tệp CSDL, chế độ WAL. Một tiến trình web. Đọc không chặn ghi (WAL), nhưng **chỉ một giao dịch ghi tại một thời điểm** trên toàn CSDL.
- `GrrWorksheetService.AnalyzeAsync` và `ArrAnalysisService.AnalyzeAsync` mở giao dịch không trì hoãn (`BEGIN IMMEDIATE`, giữ khóa ghi) **trước** khi đọc dữ liệu,
  và giữ khóa suốt phép tính (ANOVA; AR&R có bootstrap 2.000 lần) cho tới khi ghi run. Mục đích hiện tại: bảo đảm dữ liệu không đổi giữa lúc đọc và lúc ghi snapshot.
- Mọi thao tác ghi dữ liệu đầu vào hiện có đều đổi `ConcurrencyToken` (và `DatasetVersion` khi đổi dữ liệu đo) trong cùng giao dịch:
  `GrrWorksheetService` lưu, `ArrWorksheetService` lưu, `StudyService` sửa/tạo, nhập AR&R qua `CommitChangesAsync`. Run lưu `SnapshotToken` và có chỉ mục duy nhất
  `(StudyId, SnapshotToken, AlgorithmVersion)`.
- Đã có tiền lệ đọc nhất quán không giữ khóa ghi: `ArrWorksheetFiles.ExportAsync` dùng giao dịch trì hoãn (`deferred: true`) làm snapshot đọc.
- Thời gian chờ lệnh mặc định của `Microsoft.Data.Sqlite` là 30 s. Quá thời gian thì lỗi "database is locked".

> **Bổ sung 17/12/2026 (đã đo trong TASK-031):** `Microsoft.Data.Sqlite` đặt `PRAGMA busy_timeout = 0` và tự thử lại khi gặp `SQLITE_BUSY` theo chu kỳ khoảng 150 ms
> trong giới hạn `Default Timeout` (probe: chờ 157–173 ms khi khóa chỉ bị giữ 20 ms). Cơ chế thử lại kiểu thăm dò này **không công bằng**: không có hàng đợi,
> yêu cầu đến sau có thể giành khóa trước yêu cầu đã chờ lâu. Đây là nguyên nhân đuôi trễ ở 25–50 người dùng ảo, độc lập với thời gian giữ khóa.

### 1.2 Số đo (máy phát triển, loopback, bản publish Release; chỉ để so sánh tương đối)

| Kịch bản | Kết quả |
|---|---|
| 10 người dùng ảo (35% thao tác ghi) | 124 req/s; ghi p95 478–643 ms; max 1,9 s; 0 lỗi |
| 25 người dùng ảo | 109 req/s; ghi p95 1,7–1,9 s; max 6,9 s; 0 lỗi |
| 50 người dùng ảo | 125 req/s; ghi p95 3,2–4,1 s; **max 18,2 s**; 0 lỗi; 0 "database is locked" |
| Ghi trong lúc phân tích AR&R 1.000.000 đánh giá | Phân tích 5,3 s; ghi của người khác **chờ 5,05 s**; đọc 67 ms |
| Phân tích GR&R 10.000 dòng | 209–339 ms |
| Sao lưu trực tuyến 167 MB khi đang có ghi | 1,7 s; 0 lỗi phía người dùng |

Nhận xét:
- Thông lượng gần như không tăng từ 10 lên 50 người dùng ảo (~110–125 req/s). Hàng đợi ghi là điểm nghẽn.
- Tỉ lệ ghi 35% là **rất cao** so với dùng thật: người dùng nhập/lưu vài phút một lần, phân tích vài lần mỗi ngày.
  Kịch bản 50 người dùng ảo tương đương khoảng ~40 thao tác ghi/giây. Ước lượng dùng thật: 50 người hoạt động × 1 lần ghi / 30 s ≈ 1,7 thao tác ghi/giây.
- Nguyên nhân chính của độ trễ đuôi (max 18 s) là **thời gian giữ khóa ghi**, không phải giới hạn của SQLite.

### 1.3 Số đo sau TASK-031 (bổ sung 17/12/2026)

Máy dev Ryzen 5 5600U 6 nhân/12 luồng, publish Release, Production, Kestrel loopback, SQLite WAL tệp mới, harness TASK-027, 60 s mỗi mức, 0 lỗi mọi lượt, 0 "database is locked".
Nguồn: `TASK-031_Development_Report.md` §5.

| Ghi p95 / max (ms) | Trước TASK-031 (`90b7636`, 2 lượt) | Sau TASK-031 (`226b0e0`, ba pha, 2 lượt) | Thử nghiệm cổng ghi FIFO (1 lượt, ngoài repo) |
|---|---|---|---|
| 25 VU — tạo Study | 959–1.088 / 5.634–6.256 | 945–1.090 / 5.302–6.555 | 184 / 422 |
| 25 VU — phân tích GR&R | 951–1.095 / 6.252–10.784 | 1.243–1.249 / 4.861–6.557 | 190 / 388 |
| 25 VU — lưu GR&R | 1.259–1.261 / 6.874–7.033 | 1.105–1.131 / 5.329–6.118 | 198 / 432 |
| 50 VU — tạo Study | 2.024–2.047 / 10.154–15.284 | 1.868–2.189 / 9.832–22.616 | 513 / 835 |
| 50 VU — phân tích GR&R | 2.348–2.507 / 17.626–18.102 | 2.817–2.833 / 12.492–29.827 | 525 / 834 |
| 50 VU — lưu GR&R | 2.351–2.662 / 13.888–18.722 | 2.349–2.382 / 13.372–19.653 | 527 / 862 |
| Thông lượng 10 / 25 / 50 VU (req/s) | 309–311 / 294–296 / 272–277 | 289–290 / 280–282 / 257–266 | 508 / 382 / 305 |
| PERF-06: ghi chen khi phân tích AR&R 1M, max | 2.551–3.821 | 31–166 | 19–41 |

Kết luận đo:
- Ba pha (§4.1) đạt §9.1 (ghi chen ≤ 500 ms) nhưng **không** đạt §9.2 (N8) — khóa ghi không còn bị giữ lâu, nhưng tranh chấp giữa 25–50 người ghi bằng thử lại thăm dò ~150 ms tạo đuôi trễ hàng giây.
- `PRAGMA busy_timeout = 30000` (để SQLite tự chờ trong C) làm p95 50 VU còn 1,4–1,9 s nhưng max 32,8 s, 2 HTTP 500, 15 thao tác lỗi (`experiments\busy-timeout\`) → **loại**.
- Cổng ghi FIFO trong tiến trình đạt mọi ngưỡng N8 trên máy dev, với thông lượng cao hơn ở mọi mức. Mới đo **một lượt**; cần đo lại ≥ 2 lượt trên mã chính thức (§9.7).

## 2. Yêu cầu và ràng buộc

1. Run phân tích là snapshot bất biến: kết quả phải tương ứng **chính xác** với dữ liệu tại `SnapshotToken`. Không ghi đè, không lẫn dữ liệu của hai thời điểm.
   *(Ghi chú 26/12/2026, TASK-041: từ migration `20261226090000_AnalysisRunAppendOnlyGuard`, bất biến "chỉ thêm" của run còn được **CSDL cưỡng chế** bằng trigger trên `GrrAnalysisRuns`/`ArrAnalysisRuns` (`TR_*AnalysisRuns_NoUpdate`, `_NoDelete`, `_NoReplace`) và trên `AnalysisStudies` (`TR_AnalysisStudies_NoReplace`, `_NoReplaceCode`); danh sách tên trong `AnalysisRunTriggers.AllGuardNames`, test khẳng định đủ tên sau migrate. Kiểm tra tầng ứng dụng (§4.1) giữ nguyên; trigger là lớp thứ hai, không chặn được người có quyền ghi tệp (`DROP TRIGGER`); bảo vệ bằng quyền NTFS (ADR-004 §4.1 bảng thư mục, `deployment.md` §7.3). Hệ quả có chủ đích: xóa Study đã có run bị từ chối khi `foreign_keys` bật.)*
2. Hai người phân tích cùng một snapshot → chỉ một run (chỉ mục duy nhất đã có).
3. Migration chỉ bổ sung; dữ liệu hiện có (GUID dạng TEXT, số đo `decimal` lưu dạng chuỗi, payload JSON) phải giữ nguyên byte nếu đổi CSDL.
4. Một máy chủ nhà máy. Chi phí vận hành thấp; IT nhà máy có thể không có DBA.
5. Ngưỡng hiệu năng đề xuất N7/N8 của security-devops (chưa duyệt): 25 người dùng ghi p95 ≤ 3 s; 50 người dùng 0 lỗi, ghi p95 ≤ 5 s, không request nào > 30 s.
   (Đã được thay bằng PO-D3 ngày 07/12/2026: N8 = ghi p95 ≤ 2 s, max ≤ 5 s; 25 người ghi p95 ≤ 1 s theo §9.2.)

## 3. Các lựa chọn

| | **A. Giữ SQLite, rút ngắn khóa ghi** | B. SQL Server (Express/Standard) | C. PostgreSQL |
|---|---|---|---|
| Đồng thời ghi | Một người ghi tại một thời điểm; đủ nếu giao dịch ngắn (ms) | Khóa theo dòng, nhiều người ghi | MVCC, nhiều người ghi |
| Nhiều tiến trình/máy chủ ứng dụng | Không (một tiến trình, ổ cục bộ) | Có | Có |
| Vận hành | Một tệp; sao lưu bằng Online Backup API | Dịch vụ CSDL, sao lưu SQL Agent (Express không có Agent → Task Scheduler), bản vá | Dịch vụ CSDL, `pg_dump`/WAL archiving, bản vá |
| Giấy phép | Miễn phí | Express miễn phí (giới hạn 10 GB mỗi CSDL, ~1,4 GB bộ nhớ đệm, 4 nhân); Standard có phí | Miễn phí |
| Phù hợp hạ tầng | Mọi nơi | Tốt nếu IT chuẩn hóa SQL Server/Windows | Tốt với Linux/Docker |
| Công sức chuyển đổi | Nhỏ (sửa 2 dịch vụ phân tích) | Lớn (mục 7.3) | Lớn (mục 7.3) |
| Rủi ro mới | Thấp | Trung bình (collation, kiểu dữ liệu, migration mới) | Trung bình (collation không phân biệt hoa thường, kiểu dữ liệu) |

## 4. Quyết định đề xuất

### 4.1 Giữ SQLite (lựa chọn A) và rút ngắn thời gian giữ khóa ghi khi phân tích

Phân tích chia hai pha (TASK-031, developer):

1. **Pha đọc, không khóa ghi:** mở giao dịch **trì hoãn** (snapshot đọc của WAL, như `ArrWorksheetFiles.ExportAsync`). Trong đó đọc Study (token, version, lưu trữ, cấu hình)
   và toàn bộ dữ liệu đầu vào, kiểm `token`/`version` client gửi lên khớp, kiểm sẵn sàng, rồi **đóng giao dịch đọc**.
2. **Pha tính, ngoài mọi giao dịch:** chạy bộ tính Core trên dữ liệu đã đọc, có `CancellationToken`.
   Giới hạn số phân tích chạy đồng thời toàn hệ thống (đề xuất `max(2, số nhân / 2)`, cấu hình được) để không chiếm hết CPU (ADR-002 §4.7).
3. **Pha ghi, giao dịch ngắn `BEGIN IMMEDIATE`:**
   - đọc lại `ConcurrencyToken`, `DatasetVersion`, `IsArchived` của Study;
   - nếu khác giá trị đã đọc ở pha 1 → **bỏ kết quả**, báo "Dữ liệu hoặc cấu hình đã thay đổi. Hãy tải lại bảng." (thông điệp hiện có);
   - nếu đã có run cùng `(StudyId, SnapshotToken, AlgorithmVersion)` → trả run đó (`MarkAnalyzed` như hiện nay);
   - ngược lại INSERT run + `MarkAnalyzed` (+ `AuditEvent` khi có ADR-002) rồi commit;
   - vi phạm chỉ mục duy nhất do hai người cùng ghi → đọc lại và trả run đã có.

Vì mọi thao tác ghi dữ liệu đầu vào đều đổi `ConcurrencyToken` trong cùng giao dịch (1.1), token không đổi giữa pha 1 và pha 3 nghĩa là dữ liệu không đổi.
Do đó run vẫn đúng snapshot. **Điều kiện tiên quyết:** developer bổ sung test chứng minh **mọi** đường ghi dữ liệu đầu vào (kể cả đường thêm sau này) đều đổi token.
Đây là bất biến kiến trúc mới, ghi vào `docs/architecture/overview.md` khi TASK-031 xong.
(Bổ sung 17/12/2026: đoạn văn bản đề xuất cho `overview.md` ở `Report_progress\TASK-031\drafts\docs\architecture\overview-token-invariant.md`.)

Kết quả kỳ vọng: khóa ghi khi phân tích còn vài ms (một INSERT payload JSON) thay vì 0,3–5,3 s.

#### 4.1.1 Token dữ liệu phân tích (bổ sung 25/12/2026, TASK-039; Đề xuất — điều phối viên duyệt theo ủy quyền Project Owner)

Thiết kế đầy đủ, tiêu chí và danh sách test: [TASK-039-quan-sat-con-mo.md](TASK-039-quan-sat-con-mo.md) §1. Tóm tắt phần ràng buộc kiến trúc:

1. `ConcurrencyToken` **giữ nguyên** vai trò và bất biến: đổi ở mọi lần ghi Study hoặc dữ liệu đầu vào (§1.1, `overview.md` phần A). Pha 1 và pha 3 vẫn so token máy khách với `ConcurrencyToken`. Lập luận ở §4.1 ("token không đổi nghĩa là dữ liệu không đổi") không đổi.
2. Thêm hai cột nullable trên `AnalysisStudies`: `AnalysisDataToken` và `AnalysisDataTokenBase`. Token phân tích hiệu lực = `AnalysisDataToken` khi `AnalysisDataTokenBase == ConcurrencyToken`, ngược lại = `ConcurrencyToken`. Dòng cũ (null) và dòng bị bên không biết cột mới ghi (bản cũ khi rollback, công cụ ngoài) tự quay về `ConcurrencyToken`. Đây là hướng bảo thủ.
3. Token phân tích chỉ đổi khi số đo, đánh giá/chuẩn, thuộc tính `StudyConfiguration` (gồm `MeasurementUnit`) hoặc `Type` đổi. Sửa mô tả, lưu trữ, phân tích, phát hành báo cáo không đổi token phân tích.
4. Run mới lưu `SnapshotToken` = token phân tích hiệu lực đọc ở pha 1. Pha 3 đọc lại và kiểm thêm token phân tích hiệu lực không đổi (phòng thủ). Tìm run cùng snapshot và xác định hiện hành/lịch sử đều theo token phân tích hiệu lực, qua **một** hàm duy nhất (`StudyTokens.Effective`, Infrastructure).
5. Run cũ, `ReportRecords` cũ không bị sửa. Run đã bị coi là lịch sử trước TASK-039 vẫn là lịch sử.
6. Migration chỉ `ADD COLUMN`, không UPDATE dữ liệu, không dựng lại bảng. Không đổi Core, Web, payload, `AlgorithmVersion`.

### 4.2 Cấu hình SQLite

| Thiết lập | Đề xuất | Ghi chú |
|---|---|---|
| `journal_mode` | WAL (giữ) | |
| `synchronous` | FULL (mặc định, giữ) | Ưu tiên toàn vẹn hồ sơ hơn vài ms ghi |
| Thời gian chờ khóa | 30 s (giữ, ghi tường minh trong chuỗi kết nối `Default Timeout=30`) | Không tăng: giao dịch ngắn mới là cách xử lý đúng. Bổ sung 17/12/2026: **không** đặt `PRAGMA busy_timeout` (đã đo làm xấu đuôi trễ); thứ tự công bằng do cổng ghi §4.5 bảo đảm, thử lại của `Microsoft.Data.Sqlite` chỉ còn là lớp dự phòng |
| Checkpoint | Mặc định (1.000 trang) + `PRAGMA wal_checkpoint(TRUNCATE)` sau mỗi lần sao lưu đêm | WAL từng lên 105 MB khi có tải |
| Vị trí tệp | Ổ cục bộ NTFS của máy chủ; **không** đặt trên ổ mạng/SMB | |
| Số tiến trình | **Một**: IIS một worker process, tắt overlapped recycle; không web garden; không chạy hai bản ứng dụng trỏ cùng tệp (ADR-004) | Bổ sung 17/12/2026: điều kiện đúng của cổng ghi §4.5 |
| Giao dịch ghi khác | Giữ ngắn: không gọi I/O tệp, không tính toán nặng, không gọi mạng bên trong giao dịch ghi | Quy tắc review kiến trúc; từ 17/12/2026 cũng là quy tắc giữ cổng ghi (§4.5.5) |

### 4.3 Ngưỡng dùng SQLite và điều kiện kích hoạt chuyển CSDL

**Phạm vi đề xuất cho SQLite** (sau TASK-031, cần security-devops đo lại để xác nhận):

| Chỉ tiêu | Ngưỡng |
|---|---|
| Người dùng hoạt động đồng thời | ≤ 50 |
| Thao tác ghi duy trì | ≤ 5 thao tác/giây (ước lượng dùng thật ~2/giây ở 50 người) |
| Ghi p95 / max | ≤ 1 s / ≤ 5 s |
| Kích thước CSDL | ≤ 10 GB (sao lưu trực tuyến vẫn trong vài chục giây) |
| Triển khai | Một máy chủ, một tiến trình |

**Chuyển sang CSDL máy chủ khi xảy ra bất kỳ điều kiện nào:**

1. Cần hơn một tiến trình/máy chủ ứng dụng (cân bằng tải, dự phòng nóng), hoặc một hệ thống khác (ví dụ dịch vụ in QR tách riêng, ADR-007) cần ghi trực tiếp vào cùng CSDL từ máy khác.
2. Sau TASK-031, nhật ký Production có lỗi "database is locked", hoặc ghi p95 > 3 s trong giờ cao điểm hai tuần liên tiếp.
3. Số người dùng hoạt động đồng thời dự kiến > 50, hoặc mở rộng cho nhiều nhà máy dùng chung.
4. CSDL > 10 GB hoặc thời gian sao lưu/khôi phục vượt RTO đã duyệt (ADR-004).
5. Chính sách IT yêu cầu dữ liệu nằm trên máy chủ CSDL tập trung có sao lưu do IT quản lý.
6. (Bổ sung 17/12/2026) Nhật ký Production ghi cảnh báo "khóa ghi bị giữ ngoài cổng" (§4.5.7) lặp lại hằng ngày, hoặc số lần hết thời gian chờ cổng ghi (§4.5.4) > 0 trong giờ cao điểm hai tuần liên tiếp.

**Nếu phải chuyển:** chọn **SQL Server** nếu IT nhà máy đã có/chuẩn hóa SQL Server (Express đủ cho ≤ 10 GB). Chọn **PostgreSQL** nếu triển khai Docker/Linux hoặc IT không có SQL Server.
Quyết định cụ thể sẽ là một ADR mới (ADR thay thế phần này), không làm trước khi có điều kiện kích hoạt. **[PO-D2]**

### 4.4 Chuẩn bị rẻ ngay từ bây giờ

- Không viết thêm SQL thô đặc thù SQLite. Nếu bắt buộc, gói trong một lớp duy nhất có test. Hiện chỉ có `SqlQuery<int>` trong `ArrWorksheetFiles` và `BeginTransaction(deferred: true)`.
- Không phụ thuộc hành vi riêng của SQLite (ví dụ so sánh chuỗi `NOCASE`) trong logic nghiệp vụ. Nếu cần không phân biệt hoa thường thì khai báo rõ trong model.
- Giữ payload run dạng JSON chuỗi (đã có), để chuyển CSDL không phải chuyển đổi nội dung run.
- (Bổ sung 17/12/2026) Cổng ghi §4.5 nằm trong Infrastructure, gắn vào EF bằng interceptor, không lộ ra Core hay Web. Khi chuyển sang CSDL máy chủ, tắt cổng bằng cấu hình (§4.5.9) là đủ; không phải sửa dịch vụ nghiệp vụ.

### 4.5 Cổng ghi tuần tự FIFO trong tiến trình (bổ sung 17/12/2026)

#### 4.5.1 Quyết định

Mọi giao dịch ghi vào tệp SQLite của ứng dụng phải **lấy một cổng ghi dùng chung trong tiến trình** trước khi phát `BEGIN IMMEDIATE`, và nhả cổng ngay khi giao dịch kết thúc
(commit, rollback, lỗi, dispose không commit, hoặc đóng kết nối). Cổng có **một chỗ**, cấp theo **thứ tự đến (FIFO)**, có **thời gian chờ tối đa** và **hủy theo request**.

Lý do: SQLite chỉ cho một người ghi tại một thời điểm, và điều đó không đổi. Cổng không làm tăng song song ghi. Nó thay việc 25–50 yêu cầu cùng thăm dò khóa mỗi ~150 ms (không công bằng, đuôi trễ hàng giây)
bằng một hàng đợi trong bộ nhớ: người đến trước được ghi trước, người được cấp cổng có khóa SQLite ngay, không mất chu kỳ thử lại.
Thử nghiệm TASK-031 §5.3: 50 VU ghi p95 513–527 ms, max ≤ 862 ms, 0 lỗi; thông lượng 305 req/s so với 257–266 req/s khi không có cổng.

**Phạm vi phương án đã cân nhắc:**

| Phương án | Kết quả / đánh giá | Chọn |
|---|---|---|
| G0. Giữ nguyên (ba pha + `Default Timeout=30`) | Đã đo: không đạt N8 (§1.3) | Không |
| G1. `PRAGMA busy_timeout = 30000` | Đã đo: max 32,8 s, 2 HTTP 500, 15 thao tác lỗi | Không |
| G2. Nới N8 | N8 đã được PO duyệt 07/12/2026 (PO-D3); nới chỉ tiêu thay vì sửa nguyên nhân | Không |
| G3. Chuyển SQL Server/PostgreSQL | Đúng hướng khi có nhiều tiến trình; chi phí lớn (§7.3), chưa có điều kiện kích hoạt (§4.3) | Không (giữ làm đường thoát) |
| G4. Một luồng ghi nền duy nhất (mọi ghi thành thông điệp xếp hàng) | Công bằng, nhưng phải viết lại mọi dịch vụ ghi, đổi ngữ nghĩa lỗi và giao dịch | Không |
| G5. Mỗi dịch vụ tự gọi `writeGate.RunAsync(...)` tường minh | Rõ vòng đời; nhưng đường ghi mới quên gọi là thoát cổng, không tự phát hiện | Không (chỉ dùng làm API phụ, §4.5.3) |
| **G6. Cổng FIFO gắn vào EF bằng interceptor giao dịch + bộ canh lệnh ghi ngoài cổng** | Tự bao phủ mọi giao dịch EF (kể cả giao dịch ngầm của `SaveChanges`); đường ghi lách cổng bị phát hiện (§4.5.8) | **Có** |

#### 4.5.2 Phạm vi áp dụng

Áp dụng cho **mọi** giao dịch ghi tới tệp CSDL của ứng dụng, hiện có và tương lai. Danh mục tại `226b0e0`:

| Đường ghi | Vị trí | Ghi chú |
|---|---|---|
| Tạo / nhân bản / sửa / lưu trữ Study | `StudyService` (4 giao dịch tường minh) | |
| Lưu worksheet GR&R | `GrrWorksheetService.SaveAsync` | |
| Lưu worksheet AR&R | `ArrWorksheetService` (`CommitChangesAsync`) | |
| Nhập AR&R (CSV/XLSX) | `ArrWorksheetFiles` (giao dịch tường minh) | Đọc/parse tệp **trước** khi lấy cổng |
| Phân tích GR&R/AR&R — **chỉ pha 3** | `AnalysisTransactions.WriteRunAsync` | Pha 1 (đọc trì hoãn) và pha 2 (tính) **không** qua cổng |
| Phát hành báo cáo (TASK-026) | `ReportVersionService.TryCommitAsync` | Dựng PDF/XLSX **ngoài** cổng; chỉ INSERT bản ghi + nội dung trong cổng |
| Migration khi khởi động | `Program.cs` `MigrateAsync` | Chạy trước khi nhận request; qua cổng là vô hại, không được làm hỏng migration |
| Tương lai | Kiểm toán (ADR-002, cùng giao dịch nghiệp vụ), Identity/người dùng (ADR-002), outbox và trạng thái lệnh in QR (ADR-007/TASK-038), mọi dịch vụ nền ghi CSDL | Tự đi qua cổng nếu dùng `DbContext` đã đăng ký interceptor (§4.5.3); mọi `DbContext` mới trỏ cùng tệp bắt buộc đăng ký |

**Không áp dụng:** giao dịch đọc trì hoãn (`SqliteConnection.BeginTransaction(deferred: true)`) và truy vấn đọc ngoài giao dịch. Giao dịch đọc trì hoãn **phải chỉ đọc** (§4.5.8).

#### 4.5.3 Cách dùng và hiện thực (Infrastructure)

1. **`SqliteWriteGate`** (internal sealed, Infrastructure), đăng ký **singleton**, một thể hiện cho mỗi tệp CSDL (khóa theo đường dẫn tuyệt đối đã chuẩn hóa của `Data Source`).
   - Hàng đợi **FIFO tường minh**: một cờ "đang giữ" + `LinkedList<TaskCompletionSource>` dưới `lock`. Nhả cổng thì trao trực tiếp cho phần tử đầu hàng (không để yêu cầu mới chen ngang).
     Không dùng `SemaphoreSlim` làm cơ chế chính: tài liệu .NET không cam kết thứ tự FIFO, và trộn `Wait()` đồng bộ với `WaitAsync()` cho phép chen ngang.
   - `AcquireAsync(TimeSpan timeout, CancellationToken ct)`: hết thời gian hoặc bị hủy thì **gỡ chính phần tử đó khỏi hàng** (không để lại "chỗ ma"), không ảnh hưởng thứ tự người khác.
   - Phát hiện lấy lồng: dùng `AsyncLocal` đánh dấu luồng logic đang giữ cổng. Cùng luồng logic xin cổng lần nữa (hai `DbContext` ghi lồng nhau) → ném `InvalidOperationException` ngay (lỗi lập trình),
     không tự chờ chính mình tới hết thời gian.
   - Số liệu: số đang chờ, thời gian chờ, thời gian giữ, số lần hết thời gian, số lần bị hủy (log có cấu trúc; health check của ADR-004 đọc được).
2. **`SqliteWriteGateInterceptor`** (`DbTransactionInterceptor` + `IDbConnectionInterceptor`), thêm vào `AddDbContext<AnalyzerDbContext>` trong `ServiceCollectionExtensions`:
   - `TransactionStartingAsync`: lấy cổng với `cancellationToken` EF truyền vào (là `ct` của request). Bao phủ cả `Database.BeginTransactionAsync` lẫn giao dịch ngầm của `SaveChangesAsync`.
   - Nhả cổng ở `TransactionCommitted`, `TransactionRolledBack`, `TransactionFailed`, khi giao dịch bị dispose mà chưa commit, và — lớp chặn cuối — `ConnectionClosed` của kết nối đang giữ.
     Developer phải chứng minh bằng test mọi đường thoát nhả cổng đúng **một lần** (xem `return null` sớm trong `ReportVersionService.TryCommitAsync`, ngoại lệ, hủy request).
   - Nhánh đồng bộ (`TransactionStarting`): giữ cho đủ hợp đồng, nhưng mã ứng dụng **không** dùng API ghi đồng bộ (dây báo §4.5.8).
3. **API phụ tường minh** `SqliteWriteGate.RunAsync(...)`: chỉ cho trường hợp ghi không qua giao dịch EF (nếu buộc phải có). Hiện không có trường hợp nào; thêm mới phải qua review kiến trúc.
4. Không thêm thư viện, không migration, không đổi Core, không đổi công thức/thông điệp đã có (ngoài thông điệp bận mới ở §4.5.4).

#### 4.5.4 Thời gian chờ, thông điệp bận và hủy

| Thiết lập | Mặc định | Ghi chú |
|---|---|---|
| `Database:WriteGate:Enabled` | `true` | Công tắc rollback (§8). `false` → trở lại hành vi TASK-031 (chỉ thử lại của SQLite) |
| `Database:WriteGate:TimeoutSeconds` | `15` | Số nguyên dương; sai → lỗi khởi động nêu tên khóa (như `Analysis:*`). Tổng chờ tối đa của một yêu cầu ghi = chờ cổng (≤ 15 s) + thử lại SQLite dự phòng (≤ 30 s, chỉ khi có bên ngoài cổng giữ khóa) |
| `Database:WriteGate:HoldWarningMilliseconds` | `1000` | Giữ cổng lâu hơn → log Warning kèm tên thao tác (dùng scope log của request) |

- **Hết thời gian chờ** → ném `WriteGateTimeoutException` (Infrastructure). Không ghi gì, không giữ cổng. Ánh xạ:
  - lưu worksheet, tạo/sửa/lưu trữ Study, nhập AR&R, phân tích (pha 3): hiển thị trên trang như lỗi nghiệp vụ hiện có, **giữ nguyên dữ liệu người dùng đã nhập trên form**, HTTP 200 với thông điệp
    "Hệ thống đang bận ghi dữ liệu của người dùng khác. Dữ liệu bạn nhập chưa được lưu. Hãy thử lại sau ít giây.";
  - phát hành báo cáo: chuyển thành `ReportIssueException(ReportIssueFailure.Busy, BusyMessage)` → HTTP 503 như hiện nay (thông điệp TASK-026 giữ nguyên);
  - lớp chặn cuối: middleware xử lý lỗi trả **503** + `Retry-After: 5` + trang lỗi tiếng Việt cho `WriteGateTimeoutException` chưa được bắt; **không** trả 500.
  - Thông điệp mới cần technical-writer bổ sung vào hướng dẫn người dùng và vận hành.
- **Hủy request** (`RequestAborted`) khi đang chờ → rời hàng, ném `OperationCanceledException`, không ghi gì. Hủy khi đã giữ cổng → EF hủy lệnh, giao dịch rollback khi dispose, cổng được nhả.
- **Phân tích:** thời gian chờ hàng đợi tính toán (`Analysis:QueueTimeoutSeconds`, 120 s) và thời gian chờ cổng ghi là hai giới hạn độc lập; pha 3 xin cổng **sau khi** đã nhả chỗ của `AnalysisConcurrencyLimiter`.

#### 4.5.5 Quy tắc giữ cổng (review kiến trúc bắt buộc)

Trong khi giữ cổng (tức là trong giao dịch ghi) **cấm**:
- gọi bộ tính Core, dựng PDF/XLSX, nén/giải nén, parse CSV/XLSX, băm nội dung lớn (băm SHA-256 báo cáo làm trước khi mở giao dịch nếu được);
- I/O tệp, gọi mạng, gọi máy in/dịch vụ in QR (ADR-007: chỉ ghi outbox trong giao dịch, gửi lệnh in ngoài giao dịch);
- chờ một khóa/hàng đợi khác. **Thứ tự khóa cố định:** `AnalysisConcurrencyLimiter` (nhả trước) → … ; `ReportVersionService.StudyLocks` → cổng ghi. Không bao giờ xin `StudyLocks` hay limiter khi đang giữ cổng;
- mở giao dịch ghi thứ hai (lồng) trên `DbContext` khác.

Ngoại lệ đã biết: INSERT nội dung báo cáo tới 10 MB (`Reports:MaxStoredFileBytes`) nằm trong giao dịch — chấp nhận vì là ghi CSDL thuần, nhưng phải đo thời gian giữ cổng (§9.8).

#### 4.5.6 Quan hệ với `BEGIN IMMEDIATE` và thử lại của SQLite

- Cổng **không thay** `BEGIN IMMEDIATE`. Thứ tự: lấy cổng → `BEGIN IMMEDIATE` → đọc kiểm lại/ghi → `COMMIT` → nhả cổng. Khóa SQLite vẫn là bảo đảm đúng đắn cuối cùng (kể cả giữa nhiều tiến trình);
  cổng chỉ bảo đảm **thứ tự công bằng và không chờ thăm dò** trong một tiến trình.
- Giữ `Default Timeout=30` trong chuỗi kết nối và cơ chế thử lại của `Microsoft.Data.Sqlite` làm **lớp dự phòng**: khi khóa ghi bị một tác nhân ngoài cổng giữ
  (tiến trình thứ hai, công cụ sao lưu/checkpoint bên ngoài, đường ghi lách cổng), yêu cầu vẫn chờ và thành công trong 30 s như trước TASK-031, không hỏng dữ liệu.
- Không đặt `PRAGMA busy_timeout` (G1 đã loại).
- Mọi kiểm tra tương tranh đã có (token/version/IsArchived đọc lại trong pha 3, chỉ mục duy nhất run, chỉ mục duy nhất `(StudyId, ReportVersion)` và vòng thử lại TASK-026) **giữ nguyên**:
  chúng là bảo đảm đúng đắn, cổng chỉ là tối ưu thứ tự. Không được bỏ chúng với lý do "đã có cổng".

#### 4.5.7 Giả định một tiến trình và cách phát hiện vi phạm

**Giả định:** đúng một tiến trình ứng dụng ghi vào một tệp SQLite — IIS in-process, Maximum Worker Processes = 1, tắt overlapped recycle (ADR-004); với Docker (ADR-004 phương án D) chỉ một replica.
Cổng là đối tượng trong bộ nhớ; hai tiến trình có hai cổng độc lập.

**Nếu giả định bị vi phạm** (overlapped recycle bật nhầm, web garden, chạy thêm bản ứng dụng/công cụ trỏ cùng tệp):
dữ liệu **vẫn đúng** (khóa SQLite, kiểm token, chỉ mục duy nhất), nhưng giữa các tiến trình quay lại thử lại không công bằng → đuôi trễ như trước TASK-031, có thể chạm 30 s và lỗi "database is locked".

**Phát hiện (bắt buộc hiện thực):**
1. **Đo chờ khóa SQLite khi đã giữ cổng:** sau khi có cổng, nếu `BEGIN IMMEDIATE` mất > 200 ms thì chắc chắn có tác nhân ngoài cổng giữ khóa ghi → log Warning
   "Khóa ghi SQLite đang bị giữ bởi tác nhân ngoài cổng ghi (tiến trình khác, công cụ bên ngoài hoặc đường ghi lách cổng)" kèm thời gian chờ; tăng bộ đếm.
2. **Dấu vết tiến trình:** khi khởi động ghi tệp `App_Data/<tên CSDL>.instance` (PID, thời điểm khởi động, tên máy) và cập nhật định kỳ 30 s; nếu khi khởi động thấy dấu vết của PID khác còn sống và cập nhật trong 60 s gần nhất
   → log Warning "Phát hiện nhiều tiến trình cùng dùng CSDL". **Chỉ cảnh báo, không chặn khởi động** (overlapped recycle hợp lệ trong vài giây vẫn phải chạy được).
   Tệp dấu vết không phải dữ liệu nghiệp vụ; không xóa tệp khác trong `App_Data`.
   > Bổ sung 21/12/2026: tệp dấu vết được ghi **bất kể** `Database:WriteGate:Enabled` và còn là căn cứ để `MSA.Backup restore` từ chối khôi phục khi ứng dụng còn chạy (BUG-039). Quy tắc "còn sống" và xử lý tệp hỏng: xem §4.5.10.
3. Cảnh báo (1)(2) đưa vào giám sát của ADR-004; lặp lại → điều kiện kích hoạt §4.3 mục 6.

#### 4.5.8 Bảo đảm "mọi đường ghi đi qua cổng"

1. **Bộ canh lệnh ghi** (`DbCommandInterceptor`, cùng đăng ký): lệnh không phải đọc (`INSERT`, `UPDATE`, `DELETE`, `REPLACE`, `CREATE`, `DROP`, `ALTER`, `PRAGMA` có gán) chạy trên kết nối **không giữ cổng**
   — gồm `ExecuteSql*`, `ExecuteUpdate*`, `ExecuteDelete*` tự commit, hoặc ghi trong giao dịch đọc trì hoãn — thì:
   môi trường Development/Testing → **ném lỗi**; Production → log Error + bộ đếm, **không chặn** (thử lại SQLite vẫn giữ dữ liệu đúng).
   Ngoại lệ có danh sách: migration khi khởi động nếu chạy trong giao dịch ngoài EF (developer xác định), lệnh PRAGMA cấu hình kết nối chỉ đọc.
2. **Chạy toàn bộ hồi quy với bộ canh ở chế độ ném lỗi**: mọi test tích hợp dùng `DbContext` từ cùng cấu hình DI (hoặc factory dùng chung đăng ký interceptor). Đường ghi nào lách cổng → test hiện có FAIL.
3. **Dây báo tĩnh** (mở rộng `InputWriteSites_InSource_MatchReviewedCatalog` hoặc test mới cùng kiểu): quét `src` đếm theo tệp và so danh mục đã review:
   `BeginTransaction`/`BeginTransactionAsync`, `SaveChanges`/`SaveChangesAsync`, `ExecuteSql*`, `ExecuteUpdate*`, `ExecuteDelete*`, `BeginTransaction(deferred`, `new SqliteConnection`,
   và **cấm** `SaveChanges(` / `BeginTransaction(` đồng bộ của EF. Thêm đường ghi mới mà không cập nhật danh mục → test đỏ.
4. **Kiểm mọi kiểu `DbContext`:** test phản chiếu liệt kê mọi lớp con `DbContext` trong Infrastructure (và Web nếu có, ví dụ Identity sau này) và khẳng định mỗi lớp khi tạo từ DI có `SqliteWriteGateInterceptor`.

#### 4.5.9 Tác động

- Người dùng: thời gian ghi ổn định hơn; tình huống mới duy nhất là thông điệp bận khi chờ cổng > 15 s (quá tải hoặc lỗi giữ cổng).
- Vận hành: ba khóa cấu hình mới (§4.5.4), hai cảnh báo mới (§4.5.7). Không đổi lược đồ, không đổi tệp CSDL.
- Phát triển: quy tắc §4.5.5 thành mục bắt buộc trong review kiến trúc mọi TASK có ghi CSDL.

#### 4.5.10 Dấu vết tiến trình độc lập với cổng ghi (bổ sung 21/12/2026)

Nguồn: `TASK-032_Nghiem_thu.md` "Việc mở chuyển tiếp" mục 3; QC-RETEST-032 §3.1, §6; bản nháp `Report_progress\TASK-032\drafts\docs\architecture\ADR-003-bo-sung-4.5.10-dau-vet-tien-trinh.md` (phân tích phương án M0–M3, L0–L4).

Tệp `<tên CSDL>.instance` có hai vai trò: (1) cảnh báo nhiều tiến trình (§4.5.7(2)); (2) dấu hiệu (b) để `MSA.Backup restore` từ chối khôi phục khi ứng dụng còn chạy nhưng nhàn rỗi (BUG-039, ADR-004 §4.7). Vai trò (2) là bảo vệ an toàn dữ liệu nên không được phụ thuộc công tắc tối ưu hiệu năng.

1. **Luôn ghi** dấu vết cho mọi chuỗi kết nối SQLite dạng tệp, không phụ thuộc `Database:WriteGate:Enabled`, không có công tắc riêng. CSDL bộ nhớ: không ghi. Định dạng, tên, vị trí, nhịp 30 s, `stopped=` khi dừng êm, category log và thông điệp cảnh báo giữ nguyên.
2. **Quy tắc còn sống (cùng máy)**, giống `MSA.Backup`: PID không tồn tại hoặc đã thoát → chết; đọc được `StartTime` và tiến trình khởi động sau `started` + 5 s → chết (PID bị dùng lại); **không đọc được** thông tin tiến trình (khác tài khoản) → **còn sống**. Ưu tiên cảnh báo thừa hơn bỏ sót.
   Làm rõ 25/12/2026 (theo mã `MSA.Backup` `IsSameProcessAlive` đã nghiệm thu và quyết định 21/12/2026): `ArgumentException` khi mở PID → chết; `HasExited = true` → chết;
   `Win32Exception`, **`InvalidOperationException`**, `NotSupportedException` khi đọc `HasExited`/`StartTime` → **còn sống**. Bảng §2.2 của bản nháp
   (`Report_progress\TASK-032\drafts\…\ADR-003-bo-sung-4.5.10-dau-vet-tien-trinh.md`) xếp `InvalidOperationException` vào "chết" là lỗi chữ; văn bản này là bản có hiệu lực (§12).
3. Khác biệt có chủ đích giữa ứng dụng (cảnh báo) và công cụ (từ chối): cùng máy ứng dụng còn đòi `updated` ≤ 60 s, công cụ thì không; khác máy 60 s / 120 s; tệp hỏng: ứng dụng bỏ qua và ghi đè, công cụ từ chối. Một bảng ca test dùng chung khẳng định phần giao và các khác biệt này.
4. **Tệp phụ không được làm dừng ứng dụng:** đọc/phân tích tệp không bao giờ ném ra ngoài (khóa trùng: dòng cuối thắng). Không ghi được tệp → log `Warning` nêu hệ quả với `restore` (tối đa 1 lần/10 phút), không chặn khởi động.
5. Thực hiện: TASK-040. Không migration, không thư viện mới, không đổi Core, không đổi logic `restore` đã nghiệm thu.

## 5. Hệ quả

- TASK-031 chỉ sửa `GrrWorksheetService.AnalyzeAsync`, `ArrAnalysisService.AnalyzeAsync` (và phần dùng chung), thêm bộ giới hạn phân tích đồng thời, thêm test tương tranh. Không migration, không thư viện mới, không đổi Core.
- Ngữ nghĩa nhìn từ người dùng giữ nguyên: cùng thông điệp lỗi, cùng quy tắc dùng lại run.
- Hành vi mới có thể xảy ra: người A bấm Phân tích, trong lúc tính người B lưu dữ liệu, thì A nhận "Dữ liệu đã thay đổi" **sau** khi đã tính xong.
  Trước đây B phải chờ A. Đây là đánh đổi có chủ đích: không ai bị chặn, kết quả không bao giờ sai snapshot.
- Không cần thay đổi vận hành ngoài ADR-004.
- (Bổ sung 17/12/2026) §4.5 thêm một thay đổi mô hình đồng thời toàn ứng dụng: mọi giao dịch ghi xếp hàng FIFO trong tiến trình. Thực hiện trong **DEV-FIX-031A** (§7.4), là phần của TASK-031
  (TASK-031 chỉ hoàn thành khi §9.2 đạt). Thêm thông điệp bận mới, ba khóa cấu hình, hai cảnh báo vận hành. Không migration, không thư viện mới, không đổi Core.

## 6. Rủi ro và giảm thiểu

| Rủi ro | Mức | Giảm thiểu |
|---|---|---|
| Một đường ghi dữ liệu không đổi token → run tính trên dữ liệu cũ nhưng gắn token mới | **Cao** nếu xảy ra | Test bất biến "mọi đường ghi đổi token" (4.1); review kiến trúc mọi TASK có ghi dữ liệu; QC mutation (bỏ dòng đổi token → test phải FAIL) |
| Pha đọc không nhất quán (đọc Study và dữ liệu ở hai thời điểm) | Trung bình | Bắt buộc đọc trong **một** giao dịch trì hoãn; test chèn ghi giữa hai lệnh đọc |
| Nhiều phân tích AR&R lớn cùng lúc chiếm hết CPU | Trung bình | Giới hạn phân tích đồng thời; giới hạn theo người (ADR-002) |
| Tính xong rồi bị từ chối (tốn CPU vô ích) khi dữ liệu đổi liên tục | Thấp | Chấp nhận; thông điệp rõ ràng |
| Hai người cùng phân tích một snapshot → vi phạm chỉ mục duy nhất | Thấp | Bắt lỗi, trả run đã có; test |
| SQLite không đủ khi mở rộng | Thấp ở quy mô hiện tại | Điều kiện kích hoạt (4.3) + giám sát (ADR-004) |
| (Bổ sung 17/12/2026) **Rò cổng**: một đường thoát không nhả cổng → mọi ghi sau đó chờ 15 s rồi báo bận, tới khi khởi động lại | **Cao** nếu xảy ra | Nhả ở 5 điểm (commit/rollback/failed/dispose/đóng kết nối); test từng đường thoát; QC mutation bỏ từng điểm nhả; cảnh báo giữ cổng > 1 s; health check báo "cổng bị giữ > 60 s"; công tắc `Enabled=false` |
| Tự khóa chết do giao dịch ghi lồng (hai `DbContext`) hoặc đảo thứ tự khóa (`StudyLocks`/limiter trong cổng) | Trung bình | Phát hiện lấy lồng bằng `AsyncLocal` → lỗi ngay; quy tắc thứ tự khóa §4.5.5; test |
| Nhiều tiến trình → cổng mất tác dụng | Trung bình | Dữ liệu vẫn đúng; thử lại SQLite dự phòng; phát hiện §4.5.7; cấu hình ADR-004; điều kiện kích hoạt §4.3 |
| Đường ghi mới lách cổng (SQL thô, `ExecuteUpdate`, `DbContext` mới) | Trung bình | Bộ canh lệnh ghi, hồi quy ở chế độ ném lỗi, dây báo tĩnh, test mọi `DbContext` (§4.5.8) |
| Giao dịch ghi dài (BLOB báo cáo 10 MB, migration) làm cả hàng đợi chờ | Thấp | Đo thời gian giữ cổng (§9.8); cảnh báo > 1 s; giới hạn `Reports:MaxStoredFileBytes` giữ nguyên |
| Đánh đổi FIFO: một yêu cầu chậm chặn những yêu cầu sau (head-of-line) | Thấp | Quy tắc §4.5.5 (không việc chậm trong cổng); thời gian chờ có trần 15 s |
| Kết quả thử nghiệm mới một lượt, máy dev, loopback | Trung bình | §9.7: ≥ 2 lượt trên mã chính thức; đo lại trên máy chủ nhà máy (TASK-033), NOT VERIFIED tới lúc đó |

## 7. Kế hoạch thực hiện / chuyển đổi

### 7.1 TASK-031 (developer, qc-tester, security-devops)

1. developer: hiện thực 4.1; test bất biến token; test tương tranh (lưu chen giữa pha đọc và pha ghi; hai phân tích cùng snapshot; lưu trữ Study trong lúc tính; hủy request giữa chừng).
2. security-devops: chạy lại `PERF-05` (10/25/50 người dùng ảo) và `PERF-06` bằng harness cũ trên bản publish mới. So với số ở mục 1.2.
3. qc-tester: kiểm độc lập tính bất biến snapshot (so payload run với dữ liệu tại token), mutation các nhánh kiểm token.

### 7.2 Ngưỡng hiệu năng

Project Owner duyệt bảng N1–N8 của security-devops (`TASK-027_Security_Performance_Report.md` §5.2), có thể kèm chỉnh N8 theo 9.2.

### 7.3 Nếu sau này phải đổi CSDL (để ước lượng, chưa thực hiện)

1. ADR mới chọn SQL Server hoặc PostgreSQL.
2. Bộ migration mới cho provider đích (assembly migrations riêng), dựng lược đồ tương đương. Lưu ý:
   chỉ mục duy nhất không phân biệt hoa thường cho `Code` (`NOCASE` → collation CI của SQL Server, hoặc `citext`/collation ICU của PostgreSQL);
   GUID (TEXT → `uniqueidentifier`/`uuid`); `decimal` đang lưu dạng chuỗi (giữ nguyên dạng chuỗi để không đổi giá trị); `DateTime`; giao dịch `deferred` và `SqlQuery<int>`.
3. Công cụ chuyển dữ liệu một lần (đọc SQLite → ghi đích theo thứ tự khóa ngoại, giữ nguyên Id, token, payload byte-by-byte).
4. Đối chiếu: số dòng từng bảng; SHA-256 payload từng run; danh sách token. Phải khớp 100%.
5. Chạy song song trên máy thử: bản ứng dụng mới trên CSDL đích + toàn bộ hồi quy + E2E.
6. Chuyển thật trong cửa sổ bảo trì: sao lưu SQLite → dừng ứng dụng → chuyển → đối chiếu → khởi động bản mới.
   Ước lượng: dừng dịch vụ ~1 giờ cho CSDL vài trăm MB.
7. (Bổ sung 17/12/2026) Trên CSDL máy chủ: đặt `Database:WriteGate:Enabled=false` (cổng chỉ dành cho SQLite một tiến trình); giữ bộ canh lệnh ghi ở chế độ tắt.

Ước lượng công sức (chưa kiểm chứng): developer 6–10 ngày, QC 3–5 ngày, security-devops 2–3 ngày (cài đặt, sao lưu, giám sát CSDL mới).

### 7.4 DEV-FIX-031A — Cổng ghi FIFO (bổ sung 17/12/2026)

Nhánh từ `qc/TASK-031-r1` (`226b0e0`), baseline manifest 217 tệp `AB10CC3D…F5F2`. Thứ tự:

| Bước | Vai trò | Nội dung | Tiêu chí chấp nhận |
|---|---|---|---|
| 1 | developer | `SqliteWriteGate`, interceptor giao dịch/kết nối, bộ canh lệnh ghi, cấu hình `Database:WriteGate:*`, ánh xạ bận (§4.5.4), phát hiện §4.5.7 | §9.7–9.12 |
| 2 | developer | Test đơn vị/tương tranh/dây báo (§9.9–9.11); hồi quy toàn bộ ở chế độ ném lỗi; Release 0 lỗi 0 cảnh báo; 2 clone sạch | Số test thật, 0 SKIP |
| 3 | developer | Đo PERF-05 (10/25/50 VU) và PERF-06 ≥ 2 lượt trên bản publish, cùng harness/máy với §1.3; thêm kịch bản xuất báo cáo đồng thời (§9.8) | §9.2, §9.7, §9.8 |
| 4 | security-devops | Đo độc lập lại PERF-05/06; kiểm cấu hình IIS một tiến trình trong tài liệu triển khai (ADR-004) phản ánh giả định §4.5.7 | Số đo tự chạy, ghi NOT VERIFIED phần máy chủ thật |
| 5 | qc-tester | QC độc lập TASK-031 + DEV-FIX-031A: E2E, tương tranh, mutation các điểm nhả cổng/FIFO/hết thời gian/bộ canh | READY / NOT READY |
| 6 | technical-writer | Thông điệp bận mới; khóa cấu hình `Database:WriteGate:*`, `Analysis:*`, `Default Timeout=30`; hai cảnh báo vận hành | Tài liệu người dùng/vận hành |
| 7 | developer | Chép `overview.md` (đoạn bất biến) và ADR-003 bản này vào repo trong cùng nhánh | Văn bản trùng bản nháp đã duyệt |

Kèm (WG-D6): sửa phát hiện ngoài phạm vi 3 của TASK-031 — `ArrWorksheetFiles.ExportAsync` gọi `UseTransactionAsync` mà không dispose wrapper (kết nối giữ mở tới hết request).
Lý do gộp: cùng chủ đề vòng đời kết nối/giao dịch mà cổng dựa vào (`ConnectionClosed` là điểm nhả cuối); thay đổi nhỏ, có test riêng.

## 8. Rollback

- TASK-031: quay về commit/gói phát hành trước. Không có thay đổi dữ liệu hay lược đồ, nên rollback an toàn.
- Đổi CSDL (nếu có): giữ nguyên tệp SQLite gốc chỉ đọc. Trong khoảng thời gian cho phép (ví dụ 1 tuần), nếu phải quay lại thì dữ liệu ghi trên CSDL mới
  phải được chuyển ngược bằng công cụ ở 7.3 bước 3, hoặc chấp nhận nhập lại. Điều này phải được ghi rõ trong ADR chuyển CSDL.
- (Bổ sung 17/12/2026) Cổng ghi §4.5, hai mức:
  1. **Không triển khai lại:** đặt `Database:WriteGate:Enabled=false` trong `appsettings.Production.json`/biến môi trường, khởi động lại ứng dụng → hành vi TASK-031 (ba pha, thử lại SQLite).
     Dữ liệu không bị ảnh hưởng vì cổng không đổi lược đồ hay cách ghi. Test bắt buộc: toàn bộ hồi quy PASS ở cả hai giá trị `Enabled`.
  2. **Triển khai lại** gói `qc/TASK-031-r1` hoặc bản nghiệm thu trước. Xóa tệp dấu vết `*.instance` là tùy chọn (không phải dữ liệu nghiệp vụ).

## 9. Tiêu chí kiểm chứng (TASK-031)

1. `PERF-06`: ghi của người khác trong lúc phân tích AR&R 1.000.000 đánh giá chờ **≤ 500 ms** (trước: 5.053 ms). Đọc không chậm hơn trước.
2. `PERF-05` 50 người dùng ảo: 0 lỗi, 0 "database is locked", ghi p95 **≤ 2 s**, ghi max **≤ 5 s** (trước: 4,1 s / 18,2 s). 25 người: ghi p95 ≤ 1 s.
3. Test tương tranh: lưu dữ liệu chen giữa pha đọc và pha ghi → phân tích bị từ chối, **không có run mới**, dữ liệu mới được lưu. Hai phân tích cùng snapshot → đúng 1 run, cả hai nhận cùng `RunId`.
4. Test bất biến: với mỗi đường ghi dữ liệu đầu vào, token sau ≠ token trước. Mutation bỏ đổi token ở bất kỳ đường nào → test FAIL.
5. Payload run tạo sau sửa **trùng byte** với payload tạo trước sửa cho cùng bộ dữ liệu chuẩn (`docs/statistical-methods`), và cùng `AlgorithmVersion`.
6. Toàn bộ hồi quy PASS, 0 SKIP; E2E QC PASS.

Bổ sung 17/12/2026 cho §4.5 (DEV-FIX-031A):

7. **Hiệu năng:** §9.1 và §9.2 đạt ở **mọi** lượt của ≥ 2 lượt đo (cổng bật), cùng máy/harness với §1.3; thông lượng 10/25/50 VU không thấp hơn số "Sau TASK-031" ở §1.3.
   Với `Enabled=false`, một lượt đo đối chứng cho số tương đương "Sau TASK-031" (chứng minh công tắc rollback có tác dụng).
8. **Báo cáo đồng thời:** kịch bản mới — 10 VU phát hành báo cáo PDF (Study khác nhau) song song với 25 VU PERF-05: ghi p95 ≤ 1 s, max ≤ 5 s, 0 lỗi; log ghi thời gian giữ cổng của giao dịch báo cáo (p95, max).
9. **Test cổng (đơn vị):** FIFO đúng thứ tự với ≥ 50 người chờ; không chen ngang khi nhả; hết thời gian gỡ đúng phần tử, người sau không bị ảnh hưởng; hủy khi chờ không để "chỗ ma";
   lấy lồng cùng luồng logic → `InvalidOperationException` ngay; cấu hình sai → lỗi khởi động nêu tên khóa.
10. **Test tích hợp nhả cổng:** mỗi đường thoát — commit, rollback tường minh, ngoại lệ trong giao dịch, `return` sớm không commit (`ReportVersionService.TryCommitAsync`), hủy request khi đang giữ, vi phạm chỉ mục duy nhất —
    sau đó cổng rảnh (số chờ = 0, lần xin kế tiếp được ngay); nhả đúng một lần (không làm hỏng trạng thái của người giữ kế tiếp).
11. **Test tương tranh qua cổng:** N người ghi đồng thời (lưu GR&R, lưu AR&R, nhập AR&R, tạo/sửa/lưu trữ Study, phân tích pha 3, phát hành báo cáo) → tất cả thành công, không SQLITE_BUSY, thứ tự cấp cổng bằng thứ tự đến;
    hết thời gian chờ ở từng đường → đúng thông điệp/HTTP ở §4.5.4, không có run/bản ghi mới, dữ liệu form được giữ (kiểm trên trình duyệt cho ít nhất lưu GR&R và phát hành báo cáo).
12. **"Mọi đường ghi đi qua cổng":** (a) toàn bộ hồi quy chạy với bộ canh ở chế độ ném lỗi, PASS; (b) test cố ý ghi bằng `ExecuteSql`/`ExecuteUpdate` ngoài giao dịch và ghi trong giao dịch trì hoãn → bộ canh báo;
    (c) dây báo tĩnh FAIL khi thêm một lời gọi ghi mới không có trong danh mục (kiểm bằng mutation thêm dòng); (d) mọi kiểu `DbContext` có interceptor.
13. **Phát hiện ngoài cổng:** một kết nối SQLite riêng (mô phỏng tiến trình khác) giữ `BEGIN IMMEDIATE` 500 ms → yêu cầu ghi trong ứng dụng vẫn thành công (thử lại dự phòng) và log Warning §4.5.7(1);
    hai thể hiện ứng dụng cùng tệp → Warning §4.5.7(2), cả hai vẫn khởi động.
14. Không migration, không thư viện mới, không đổi Core; payload run chuẩn vẫn trùng byte 6/6 (§9.5); hồi quy PASS ở cả `Enabled=true` và `Enabled=false`.

## 10. Giả định và câu hỏi cho Project Owner

Giả định: ≤ 50 tài khoản, ≤ 20 người dùng hoạt động đồng thời lúc cao điểm, một nhà máy, một máy chủ.

- **PO-D1:** Số người dùng dự kiến (tổng tài khoản / đồng thời lúc cao điểm / số trạm nhập liệu) trong 2 năm tới? Khuyến nghị: nếu ≤ 50 đồng thời → **giữ SQLite**.
- **PO-D2:** IT nhà máy có SQL Server hoặc PostgreSQL đang vận hành không? (Chỉ dùng khi điều kiện 4.3 kích hoạt.)
- **PO-D3:** Duyệt ngưỡng hiệu năng N1–N8 (bản của security-devops) với N8 chỉnh thành "ghi p95 ≤ 2 s, max ≤ 5 s"? Khuyến nghị: **duyệt**.

### 10.1 Điểm quyết định của bổ sung §4.5 (17/12/2026)

| Mã | Điểm quyết định | Khuyến nghị | Trạng thái |
|---|---|---|---|
| WG-D1 | Áp dụng cổng ghi FIFO trong tiến trình (G6) cho **mọi** giao dịch ghi, thay vì nới N8 hoặc chuyển CSDL | Áp dụng G6 | **Duyệt theo khuyến nghị (lệnh PO 17/12/2026)** |
| WG-D2 | Cách gắn: interceptor EF tự bao phủ + bộ canh lệnh ghi (Development/Testing ném lỗi, Production log Error không chặn) | Như §4.5.3, §4.5.8 | **Duyệt theo khuyến nghị (lệnh PO 17/12/2026)** |
| WG-D3 | Thời gian chờ cổng 15 s; hết thời gian → thông điệp bận mới (giữ dữ liệu form), báo cáo giữ 503 như TASK-026; lớp chặn cuối 503 + `Retry-After` | Như §4.5.4 | **Duyệt theo khuyến nghị (lệnh PO 17/12/2026)** |
| WG-D4 | Giữ `Default Timeout=30` và thử lại của SQLite làm lớp dự phòng; không đặt `busy_timeout` | Như §4.5.6 | **Duyệt theo khuyến nghị (lệnh PO 17/12/2026)** |
| WG-D5 | Giả định một tiến trình; vi phạm chỉ cảnh báo (không chặn khởi động) | Như §4.5.7 | **Duyệt theo khuyến nghị (lệnh PO 17/12/2026)** |
| WG-D6 | Thực hiện trong DEV-FIX-031A thuộc TASK-031, gộp sửa `ArrWorksheetFiles.ExportAsync` không dispose wrapper | Gộp | **Duyệt theo khuyến nghị (lệnh PO 17/12/2026)** |

Project Owner nên xem lại WG-D3 (câu chữ thông điệp bận mới) khi có thể; các điểm còn lại là kỹ thuật thuần.

### 10.2 Điểm quyết định của bổ sung §4.5.10 (21/12/2026)

| Mã | Điểm quyết định | Khuyến nghị | Trạng thái |
|---|---|---|---|
| IM-D1 | Luôn ghi tệp dấu vết, không phụ thuộc `Database:WriteGate:Enabled`, không thêm công tắc riêng (M1) | **Duyệt** | **APPROVED 21/12/2026** (điều phối viên, lệnh PO 17/12/2026) |
| IM-D2 | Ứng dụng coi tiến trình không đọc được là còn sống, kiểm PID bị dùng lại theo `StartTime`, giống `MSA.Backup` (L1); chấp nhận cảnh báo dương tính giả hiếm | **Duyệt** | **APPROVED 21/12/2026** (điều phối viên, lệnh PO 17/12/2026) |
| IM-D3 | Cứng hóa: tệp hỏng không bao giờ làm lỗi khởi động hay dừng tiến trình (L3); không ghi được tệp thì log `Warning` (L4) | **Duyệt** | **APPROVED 21/12/2026** (điều phối viên, lệnh PO 17/12/2026) |
| IM-D4 | Gộp sửa `restore` vào CSDL đích ReadOnly (thông điệp tiếng Việt, không sót `.restoring`) vào TASK-040 | **Duyệt** | **APPROVED 21/12/2026** (điều phối viên, lệnh PO 17/12/2026) |
| IM-D5 | NUL/`FormValueLength`: đưa vào TASK-039 (cần Project Owner quyết định), không gộp TASK-040 | **Duyệt**; hoặc chấp nhận như hiện tại | **APPROVED 21/12/2026**: đưa vào TASK-039 (điều phối viên, lệnh PO 17/12/2026) |

## 11. NOT VERIFIED

- Số đo thật trên máy chủ nhà máy, qua LAN, với nhiều máy khách.
- Hiệu quả của 4.1 mới là phân tích; phải đo lại (9.1, 9.2).
- Ước lượng công sức chuyển CSDL.
- (Bổ sung 17/12/2026) Đã đo: 4.1 đạt 9.1, không đạt 9.2 (§1.3). Cổng ghi §4.5: mới thử nghiệm **một lượt**, ngoài repo, máy dev, loopback, mã thử nghiệm khác bản hiện thực sẽ làm
  (thử nghiệm bỏ qua cổng khi hết 30 s thay vì báo bận; không có bộ canh, không phát hiện lấy lồng). Hiệu quả trên IIS in-process, máy chủ nhà máy, ổ đĩa/antivirus thật; overlapped recycle thực tế; Docker — chưa kiểm.
- (Bổ sung 25/12/2026) §4.1.1: chạy bản cũ trên CSDL có hai cột token mới rồi nâng cấp lại mới phân tích, chưa diễn tập.

## 12. Nhật ký sửa đổi

| Ngày | Người sửa | Mục | Nội dung | Loại | Căn cứ |
|---|---|---|---|---|---|
| 26/12/2026 | solution-architect | §2 mục 1 (ghi chú) | Bất biến run được CSDL cưỡng chế bằng trigger từ TASK-041 (tên trigger, phạm vi, giới hạn); không đổi quyết định | Ghi nhận hiện trạng đã nghiệm thu | `TASK-041_Development_Report.md` §6; nghiệm thu TASK-041 26/12/2026 |
| 26/12/2026 | solution-architect | Ghi nhận (không sửa văn bản) | "Lỗi chữ ADR-003 §2.2" hẹn ở CLAUDE.md là bảng §2.2 của **bản nháp** TASK-032 (`InvalidOperationException` → "chết"); đã xử lý bằng dòng 25/12/2026 dưới đây. §2 mục 2 của ADR này không có lỗi | Ghi chú | `TASK-040_Nghiem_thu.md` mục 2 |
| 25/12/2026 | solution-architect | §4.5.10 mục 2 | Ghi rõ ánh xạ ngoại lệ của quy tắc còn sống: `InvalidOperationException` khi đọc thông tin tiến trình → **còn sống**, như mã `MSA.Backup` đã nghiệm thu. Bảng §2.2 của bản nháp TASK-032 ghi "chết" là lỗi chữ. Văn bản §4.5.10 đã chép trước đây không sai, chỉ chưa nêu ngoại lệ này | Sửa lỗi chữ, không đổi quyết định IM-D2 | `TASK-040_Development_Report.md` §6.2, §8 mục 3; quyết định 21/12/2026 (TASK-040 Pending QC, điểm 3) |
| 25/12/2026 | solution-architect | §4.1.1 (mới), bảng trạng thái, §11 | Token dữ liệu phân tích (TASK-039 mục 1) | Bổ sung, Đề xuất | Q28; quyết định 25/12/2026 mở TASK-039 |
