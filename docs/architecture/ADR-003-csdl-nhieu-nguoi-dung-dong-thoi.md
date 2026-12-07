# ADR-003: CSDL cho nhiều người dùng đồng thời

| Mục | Nội dung |
|---|---|
| Trạng thái | **APPROVED** (Project Owner, 07/12/2026, theo khuyến nghị) |
| Ngày đề xuất | 06/12/2026 |
| Người đề xuất | solution-architect |
| Nguồn | SP-06 trong `TASK-027_Security_Performance_Report.md` §3 và §5.3; `PERF-05-concurrency.txt`, `PERF-06-write-during-analysis.txt`; QC-RETEST-027B §4.4 (3,8 s CPU mỗi lần xem trước 10.000 dòng) |
| Liên quan | ADR-002 (kiểm toán ghi cùng giao dịch, giới hạn phân tích đồng thời), ADR-004 (một tiến trình, sao lưu), ADR-007 (outbox lệnh in), TASK-031 |
| Project Owner duyệt | 07/12/2026: APPROVED theo khuyến nghị. PO-D1: giả định ≤ 50 tài khoản, ≤ 20 đồng thời → **giữ SQLite**. PO-D2: thông tin, chưa cung cấp (chỉ cần khi điều kiện 4.3 kích hoạt). PO-D3: **duyệt** ngưỡng N1–N8, N8 = "ghi p95 ≤ 2 s, max ≤ 5 s". |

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

## 2. Yêu cầu và ràng buộc

1. Run phân tích là snapshot bất biến: kết quả phải tương ứng **chính xác** với dữ liệu tại `SnapshotToken`. Không ghi đè, không lẫn dữ liệu của hai thời điểm.
2. Hai người phân tích cùng một snapshot → chỉ một run (chỉ mục duy nhất đã có).
3. Migration chỉ bổ sung; dữ liệu hiện có (GUID dạng TEXT, số đo `decimal` lưu dạng chuỗi, payload JSON) phải giữ nguyên byte nếu đổi CSDL.
4. Một máy chủ nhà máy. Chi phí vận hành thấp; IT nhà máy có thể không có DBA.
5. Ngưỡng hiệu năng đề xuất N7/N8 của security-devops (chưa duyệt): 25 người dùng ghi p95 ≤ 3 s; 50 người dùng 0 lỗi, ghi p95 ≤ 5 s, không request nào > 30 s.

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

Kết quả kỳ vọng: khóa ghi khi phân tích còn vài ms (một INSERT payload JSON) thay vì 0,3–5,3 s.

### 4.2 Cấu hình SQLite

| Thiết lập | Đề xuất | Ghi chú |
|---|---|---|
| `journal_mode` | WAL (giữ) | |
| `synchronous` | FULL (mặc định, giữ) | Ưu tiên toàn vẹn hồ sơ hơn vài ms ghi |
| Thời gian chờ khóa | 30 s (giữ, ghi tường minh trong chuỗi kết nối `Default Timeout=30`) | Không tăng: giao dịch ngắn mới là cách xử lý đúng |
| Checkpoint | Mặc định (1.000 trang) + `PRAGMA wal_checkpoint(TRUNCATE)` sau mỗi lần sao lưu đêm | WAL từng lên 105 MB khi có tải |
| Vị trí tệp | Ổ cục bộ NTFS của máy chủ; **không** đặt trên ổ mạng/SMB | |
| Số tiến trình | **Một**: IIS một worker process, tắt overlapped recycle; không web garden; không chạy hai bản ứng dụng trỏ cùng tệp (ADR-004) | |
| Giao dịch ghi khác | Giữ ngắn: không gọi I/O tệp, không tính toán nặng, không gọi mạng bên trong giao dịch ghi | Quy tắc review kiến trúc |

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

**Nếu phải chuyển:** chọn **SQL Server** nếu IT nhà máy đã có/chuẩn hóa SQL Server (Express đủ cho ≤ 10 GB). Chọn **PostgreSQL** nếu triển khai Docker/Linux hoặc IT không có SQL Server.
Quyết định cụ thể sẽ là một ADR mới (ADR thay thế phần này), không làm trước khi có điều kiện kích hoạt. **[PO-D2]**

### 4.4 Chuẩn bị rẻ ngay từ bây giờ

- Không viết thêm SQL thô đặc thù SQLite. Nếu bắt buộc, gói trong một lớp duy nhất có test. Hiện chỉ có `SqlQuery<int>` trong `ArrWorksheetFiles` và `BeginTransaction(deferred: true)`.
- Không phụ thuộc hành vi riêng của SQLite (ví dụ so sánh chuỗi `NOCASE`) trong logic nghiệp vụ. Nếu cần không phân biệt hoa thường thì khai báo rõ trong model.
- Giữ payload run dạng JSON chuỗi (đã có), để chuyển CSDL không phải chuyển đổi nội dung run.

## 5. Hệ quả

- TASK-031 chỉ sửa `GrrWorksheetService.AnalyzeAsync`, `ArrAnalysisService.AnalyzeAsync` (và phần dùng chung), thêm bộ giới hạn phân tích đồng thời, thêm test tương tranh. Không migration, không thư viện mới, không đổi Core.
- Ngữ nghĩa nhìn từ người dùng giữ nguyên: cùng thông điệp lỗi, cùng quy tắc dùng lại run.
- Hành vi mới có thể xảy ra: người A bấm Phân tích, trong lúc tính người B lưu dữ liệu, thì A nhận "Dữ liệu đã thay đổi" **sau** khi đã tính xong.
  Trước đây B phải chờ A. Đây là đánh đổi có chủ đích: không ai bị chặn, kết quả không bao giờ sai snapshot.
- Không cần thay đổi vận hành ngoài ADR-004.

## 6. Rủi ro và giảm thiểu

| Rủi ro | Mức | Giảm thiểu |
|---|---|---|
| Một đường ghi dữ liệu không đổi token → run tính trên dữ liệu cũ nhưng gắn token mới | **Cao** nếu xảy ra | Test bất biến "mọi đường ghi đổi token" (4.1); review kiến trúc mọi TASK có ghi dữ liệu; QC mutation (bỏ dòng đổi token → test phải FAIL) |
| Pha đọc không nhất quán (đọc Study và dữ liệu ở hai thời điểm) | Trung bình | Bắt buộc đọc trong **một** giao dịch trì hoãn; test chèn ghi giữa hai lệnh đọc |
| Nhiều phân tích AR&R lớn cùng lúc chiếm hết CPU | Trung bình | Giới hạn phân tích đồng thời; giới hạn theo người (ADR-002) |
| Tính xong rồi bị từ chối (tốn CPU vô ích) khi dữ liệu đổi liên tục | Thấp | Chấp nhận; thông điệp rõ ràng |
| Hai người cùng phân tích một snapshot → vi phạm chỉ mục duy nhất | Thấp | Bắt lỗi, trả run đã có; test |
| SQLite không đủ khi mở rộng | Thấp ở quy mô hiện tại | Điều kiện kích hoạt (4.3) + giám sát (ADR-004) |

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

Ước lượng công sức (chưa kiểm chứng): developer 6–10 ngày, QC 3–5 ngày, security-devops 2–3 ngày (cài đặt, sao lưu, giám sát CSDL mới).

## 8. Rollback

- TASK-031: quay về commit/gói phát hành trước. Không có thay đổi dữ liệu hay lược đồ, nên rollback an toàn.
- Đổi CSDL (nếu có): giữ nguyên tệp SQLite gốc chỉ đọc. Trong khoảng thời gian cho phép (ví dụ 1 tuần), nếu phải quay lại thì dữ liệu ghi trên CSDL mới
  phải được chuyển ngược bằng công cụ ở 7.3 bước 3, hoặc chấp nhận nhập lại. Điều này phải được ghi rõ trong ADR chuyển CSDL.

## 9. Tiêu chí kiểm chứng (TASK-031)

1. `PERF-06`: ghi của người khác trong lúc phân tích AR&R 1.000.000 đánh giá chờ **≤ 500 ms** (trước: 5.053 ms). Đọc không chậm hơn trước.
2. `PERF-05` 50 người dùng ảo: 0 lỗi, 0 "database is locked", ghi p95 **≤ 2 s**, ghi max **≤ 5 s** (trước: 4,1 s / 18,2 s). 25 người: ghi p95 ≤ 1 s.
3. Test tương tranh: lưu dữ liệu chen giữa pha đọc và pha ghi → phân tích bị từ chối, **không có run mới**, dữ liệu mới được lưu. Hai phân tích cùng snapshot → đúng 1 run, cả hai nhận cùng `RunId`.
4. Test bất biến: với mỗi đường ghi dữ liệu đầu vào, token sau ≠ token trước. Mutation bỏ đổi token ở bất kỳ đường nào → test FAIL.
5. Payload run tạo sau sửa **trùng byte** với payload tạo trước sửa cho cùng bộ dữ liệu chuẩn (`docs/statistical-methods`), và cùng `AlgorithmVersion`.
6. Toàn bộ hồi quy PASS, 0 SKIP; E2E QC PASS.

## 10. Giả định và câu hỏi cho Project Owner

Giả định: ≤ 50 tài khoản, ≤ 20 người dùng hoạt động đồng thời lúc cao điểm, một nhà máy, một máy chủ.

- **PO-D1:** Số người dùng dự kiến (tổng tài khoản / đồng thời lúc cao điểm / số trạm nhập liệu) trong 2 năm tới? Khuyến nghị: nếu ≤ 50 đồng thời → **giữ SQLite**.
- **PO-D2:** IT nhà máy có SQL Server hoặc PostgreSQL đang vận hành không? (Chỉ dùng khi điều kiện 4.3 kích hoạt.)
- **PO-D3:** Duyệt ngưỡng hiệu năng N1–N8 (bản của security-devops) với N8 chỉnh thành "ghi p95 ≤ 2 s, max ≤ 5 s"? Khuyến nghị: **duyệt**.

## 11. NOT VERIFIED

- Số đo thật trên máy chủ nhà máy, qua LAN, với nhiều máy khách.
- Hiệu quả của 4.1 mới là phân tích; phải đo lại (9.1, 9.2).
- Ước lượng công sức chuyển CSDL.
