# TASK-026 — Lịch sử phiên bản báo cáo: phạm vi và tiêu chí hoàn thành

| Mục | Nội dung |
|---|---|
| Trạng thái | **APPROVED** — Project Owner duyệt ngày 14/12/2026, R1–R8 theo khuyến nghị (§13). Developer bắt đầu sau khi DEV-FIX-025 hoàn tất |
| Người viết | solution-architect, 14/12/2026 |
| Căn cứ | `TASK-027_Quyet_dinh_Project_Owner.md` (14/12/2026, Q29); `docs/architecture/TASK-027-remaining-plan.md` §2.2; ADR-002 §4.6 (`ReportRecords.GeneratedByUserId`); ADR-003 (giao dịch ghi ngắn); TASK-025 (nghiệm thu 05/12/2026) |
| Vị trí sau khi duyệt | Developer chép vào `docs/architecture/TASK-026-lich-su-phien-ban-bao-cao.md` trên nhánh TASK-026 |
| Baseline | Manifest của lượt nghiệm thu gần nhất trước khi bắt đầu (theo thứ tự PO: sau DEV-FIX-025; hiện tại là DEV-FIX-029A `414D217F…9AF96`) |

## 1. Hiện trạng (đã đọc mã)

- Bảng `ReportRecords` có từ migration đầu (`InitialStudyManagement`): `Id`, `StudyId` (FK tới Study, `Restrict`), `AnalysisResultVersion` (int), `ReportVersion` (int), `GeneratedAtUtc`. Chỉ mục duy nhất `(StudyId, ReportVersion)`.
- **Không có mã nào ghi vào bảng này.** Chỉ `DashboardService` đếm số dòng (thẻ "báo cáo đã tạo" luôn bằng 0 trên dữ liệu thật). Một test migration chèn tay một dòng để kiểm migration không làm mất dữ liệu.
- `Reports/Preview` (GET) dựng báo cáo từ run đã lưu. `format=pdf|xlsx` cũng là GET và trả tệp ngay, không ghi gì. Nút "In báo cáo" gọi `window.print()` trên trình duyệt; server không biết người dùng có in hay không.
- PDF (PDFsharp) và XLSX (ClosedXML) **không tất định theo byte**: mỗi lần xuất có thời điểm tạo, mã tài liệu, dấu thời gian zip khác nhau. Hai lần xuất cùng một run cho hai SHA-256 khác nhau.
- Run (`GrrAnalysisRuns`, `ArrAnalysisRuns`) là snapshot bất biến, không bao giờ xóa (Study chỉ lưu trữ mềm). `StudyStatus.Reported` ("Đã lập báo cáo") đã có trong enum nhưng không có mã nào đặt trạng thái này.

## 2. Mục tiêu

Mỗi lần **phát hành** một báo cáo (xuất PDF hoặc Excel) để lại một bản ghi không sửa được, cho biết: báo cáo số mấy của Study nào, lập từ run nào, lúc nào, định dạng gì, ai lập (khi đã có đăng nhập), và đúng tệp đã phát hành (lưu nguyên byte + SHA-256).
Người dùng xem được danh sách các phiên bản và tải lại **đúng tệp đã phát hành**, không phải một bản dựng lại.

## 3. Ghi gì và khi nào

| Thao tác | Ghi `ReportRecord`? | Lý do |
|---|---|---|
| Xem trước (GET trang Preview) | **Không** | Thao tác đọc, tần suất cao; GET không được có tác dụng phụ |
| In từ trình duyệt (`window.print()`) | **Không** (khuyến nghị, xem R2) | Server không biết người dùng in hay hủy hộp thoại; ghi sẽ sai. Trang xem trước thêm dòng: "Bản in từ trình duyệt không được lưu thành phiên bản. Để có hồ sơ, dùng Xuất PDF." |
| Xuất PDF | **Có**, một bản ghi | Phát hành tài liệu |
| Xuất Excel | **Có**, một bản ghi | Phát hành tài liệu |
| Tải lại một phiên bản đã có | **Không** tạo bản ghi mới | Trả đúng byte đã lưu |
| Xuất thất bại (thiếu phông 503, run không tồn tại 404, format sai 400, lỗi dựng tệp) | **Không** | Không có tệp phát hành thì không có phiên bản |

**Đổi cách gọi xuất (xem R1):** nút "Xuất PDF"/"Xuất Excel" chuyển từ link GET sang form POST có antiforgery (handler `Export`, tham số `format`). GET `?format=pdf|xlsx` cũ không còn trả tệp: chuyển hướng 303 về trang xem trước của đúng run. Lý do: thao tác tạo bản ghi phải là POST (chống CSRF, chống trình duyệt/proxy tải trước tạo phiên bản rác, nhất quán với ma trận quyền `report.export` của ADR-002).

**Cột lưu cho mỗi bản ghi** (tất cả cột mới đều nullable, xem §7):

| Cột | Kiểu | Nội dung |
|---|---|---|
| `Id` (có) | Guid | Định danh bản ghi, dùng trong URL tải lại |
| `StudyId` (có) | Guid | Study của run |
| `ReportVersion` (có) | int | Số thứ tự báo cáo trong Study (§5) |
| `AnalysisResultVersion` (có) | int | `DatasetVersion` của run (phiên bản dữ liệu tại lần chạy) |
| `GeneratedAtUtc` (có) | DateTime | Thời điểm xuất (UTC) |
| `ReportCode` | string ≤ 60 | Mã báo cáo chụp tại thời điểm xuất, ví dụ `GRR-001-BC003` (§5) |
| `RunKind` | string ≤ 3 | `GRR` hoặc `ARR` |
| `RunId` | Guid | Id run trong `GrrAnalysisRuns` hoặc `ArrAnalysisRuns` |
| `RunAlgorithmVersion` | string ≤ 50 | Chụp `AlgorithmVersion` của run |
| `RunWasHistorical` | bool | Run có phải "Kết quả lịch sử" tại lúc xuất không |
| `Format` | string ≤ 4 | `pdf` hoặc `xlsx` |
| `FileName` | string ≤ 120 | Tên tệp đã gửi |
| `SizeBytes` | long | Kích thước tệp |
| `Sha256` | string 64 | SHA-256 hex in hoa của tệp |
| `LayoutVersion` | string ≤ 20 | Hằng số phiên bản bố cục báo cáo trong mã, ví dụ `REPORT-1.1`; tăng khi đổi bố cục |
| `GeneratedByUserId` | string ≤ 450 | **Null** cho tới TASK-034/035 (quyết định PO 14/12/2026). Hiển thị "Không xác định (trước khi có đăng nhập)" |

Nội dung tệp lưu ở **bảng mới** `ReportRecordContents` (`ReportRecordId` PK + FK `Restrict` tới `ReportRecords`, `Content` BLOB không null). Tách bảng để truy vấn danh sách không đọc BLOB.

## 4. Gắn với Study/Run

- Mỗi bản ghi gắn đúng một Study (`StudyId`, FK có sẵn, `Restrict`) và một run (`RunKind` + `RunId`).
- **Không thêm FK tới bảng run:** có hai bảng run; thêm FK trong SQLite buộc EF dựng lại bảng `ReportRecords` (không còn là `ADD COLUMN` thuần). Run không bao giờ bị xóa, nên toàn vẹn được bảo đảm bằng mã: service chỉ ghi khi run tồn tại, thuộc đúng Study và đúng loại (dùng lại `GetAnalysisAsync`/`GetAsync` hiện có). Có test cho trường hợp sai.
- Xuất từ run lịch sử vẫn được phép (như TASK-025), `RunWasHistorical = true`, báo cáo vẫn ghi "Kết quả lịch sử".
- Ghi bản ghi **không đổi** `ConcurrencyToken`, `DatasetVersion`, `UpdatedAtUtc` của Study, không động vào bảng run. Run hiện hành vẫn là hiện hành sau khi xuất. Trạng thái `Reported`: xem R5.

## 5. Định danh và số phiên bản

- `ReportVersion`: số nguyên tăng dần **theo Study**, bắt đầu từ 1, dùng chung cho PDF và Excel (xuất PDF rồi Excel cùng run = phiên bản 1 và 2). Không tái sử dụng số, không có lỗ hổng do xóa (không có xóa).
- Cấp số: đọc `MAX(ReportVersion)+1` của Study, ghi trong giao dịch. Nếu đụng chỉ mục duy nhất `(StudyId, ReportVersion)` do hai người xuất cùng lúc: thử lại với số kế tiếp, tối đa 3 lần, quá 3 lần trả 503 tiếng Việt "Hệ thống đang bận, vui lòng thử lại".
- `ReportCode` = `<Mã Study>-BC<ReportVersion 3 chữ số>`, chụp lúc xuất (Mã Study sửa sau này không đổi mã báo cáo cũ). Chỉ mục duy nhất có lọc `ReportCode IS NOT NULL`.
- Tên tệp = `ReportCode` đã lọc ký tự (ngoài `A–Z a–z 0–9 - _` đổi thành `_`) + `.pdf`/`.xlsx`. Thay cho tên `MSA-GRR-<RunId>` hiện tại (xem R3).
- Mã báo cáo, phiên bản và thời điểm xuất được in **trong** tệp: thêm 3 dòng vào bảng "Thông tin lần phân tích" (không đổi chân trang, tránh đụng BUG-009). Trang xem trước hiển thị "Bản xem trước, chưa phát hành" ở vị trí đó (xem R3).
- Thứ tự thực hiện (giữ giao dịch ghi ngắn theo ADR-003): (1) đọc run, (2) tính số dự kiến, (3) dựng tệp **ngoài giao dịch**, (4) giao dịch ngắn: kiểm lại số, INSERT `ReportRecords` + `ReportRecordContents`, commit, (5) trả tệp. Đụng số ở bước 4 thì quay lại bước 2. Chỉ gửi tệp cho người dùng sau khi commit thành công.

## 6. Lưu tệp hay chỉ lưu hash

**Khuyến nghị: lưu nguyên byte trong CSDL + SHA-256** (R4).

| Phương án | Ưu | Nhược |
|---|---|---|
| A. Chỉ metadata + SHA-256, tải lại = dựng lại từ run | CSDL nhỏ | PDF/XLSX không tất định: tệp dựng lại có hash khác, không chứng minh được "đây là tệp đã phát hành". Sau khi đổi bố cục/phông/phiên bản thư viện, nội dung dựng lại khác bản gốc |
| **B. Lưu byte trong bảng `ReportRecordContents` (SQLite)** | Tải lại đúng byte, kiểm được hash; sao lưu CSDL (ADR-004) đã bao gồm tệp; một giao dịch cho bản ghi và tệp | CSDL lớn dần |
| C. Lưu tệp trên đĩa (`App_Data/reports`), CSDL giữ đường dẫn | CSDL nhỏ | Hai nơi phải sao lưu đồng bộ; có thể lệch (tệp mất, bản ghi còn); thêm quyền NTFS |

Ước lượng dung lượng (**NOT VERIFIED**, developer đo thật trong báo cáo): báo cáo thường vài chục KB, AR&R tối đa 100×30×3 vài trăm KB. Giả sử trung bình 100 KB × 20 lần xuất/ngày × 300 ngày ≈ 600 MB/năm, nằm trong khả năng SQLite. Giới hạn một tệp: `Reports:MaxStoredFileBytes`, mặc định 10 MB; vượt thì không phát hành (§8).

## 7. Trang lịch sử và tải lại

**Trang `/Reports` (thay trang hướng dẫn tĩnh hiện tại) — "Lịch sử báo cáo":**
- Cột: Mã báo cáo; Study (mã, tên, nhãn "Đã lưu trữ" nếu có); Loại (GR&R/AR&R); Định dạng; Lần phân tích (link về trang Results của run, nhãn "Hiện hành"/"Lịch sử" **tại lúc xuất**); Phiên bản dữ liệu; Thời điểm xuất (vi-VN `dd/MM/yyyy HH:mm:ss`, cùng quy ước BUG-012); Người tạo ("Không xác định (trước khi có đăng nhập)" khi null); Kích thước (KB, định dạng vi-VN); SHA-256 (12 ký tự đầu, đầy đủ trong `title` và trang chi tiết nếu có); nút **Tải lại**.
- Lọc: mã/tên Study (chứa), loại, định dạng, khoảng ngày xuất. Sắp xếp mặc định: mới nhất trước.
- Phân trang phía server 20 dòng/trang, tham số `pageNumber`; số trang ngoài khoảng được kẹp về trang hợp lệ (như Worksheet AR&R). Không đọc cột BLOB khi liệt kê.
- Hiển thị cả bản ghi của Study đã lưu trữ.

**Trang Study (Details) và trang Results:** khối "Báo cáo đã phát hành" hiển thị 5 bản mới nhất của Study/run đó + link sang `/Reports` đã lọc sẵn.

**Tải lại:** `GET /Reports/Versions/{id}/Download`.
- Đọc byte, tính lại SHA-256, so với `Sha256`. Khớp: trả tệp với `FileName` đã lưu, `Cache-Control: no-store`. Không khớp: không gửi tệp, trang lỗi 500 tiếng Việt "Tệp báo cáo đã lưu không khớp mã kiểm tra. Liên hệ quản trị." và ghi log mức Error.
- Id không tồn tại: 404 trang HTML tiếng Việt có bố cục (cùng quy ước BUG-017/BUG-023).
- Bản ghi cũ không có tệp: nút Tải lại bị vô hiệu, ghi "Không có tệp lưu (dữ liệu cũ)"; gọi trực tiếp URL trả 404.
- **Quyền:** hiện chưa có đăng nhập, mọi người dùng truy cập được ứng dụng đều xem và tải lại được (như xuất hiện nay). Khi làm TASK-034: xem danh sách thuộc `study.read`; tải lại và xuất thuộc `report.export` (Viewer không được, theo PO-A3). Developer đặt các handler mới thành điểm rõ ràng để TASK-034 gắn quyền; solution-architect cập nhật bảng quyền ADR-002 khi TASK-034 bắt đầu.

## 8. Migration và dữ liệu cũ

- Một migration bổ sung, ví dụ `AddReportVersionHistory`: `ADD COLUMN` các cột ở §3, **tất cả nullable**; `CREATE TABLE ReportRecordContents`; chỉ mục `(GeneratedAtUtc)`, `(RunKind, RunId)`, `ReportCode` duy nhất có lọc.
- Hai trigger SQLite chặn `UPDATE` và `DELETE` trên `ReportRecords` và `ReportRecordContents` (bản ghi phiên bản chỉ thêm, giống `AuditEvents` ở ADR-002). Phần `Down` của migration xóa trigger trước.
- Không backfill, không sửa, không xóa dòng cũ. Dòng cũ (nếu có) hiển thị: Mã báo cáo = "BC<ReportVersion> (dữ liệu cũ)", Lần phân tích "Không rõ", Người tạo "Không xác định", không có Tải lại.
- Không `EnsureDeleted`, không xóa `App_Data`. Kiểm migration trên bản sao CSDL (cách làm như test migration hiện có), `PRAGMA integrity_check` = ok, `foreign_key_check` rỗng.
- **Rollback:** bản ứng dụng cũ chạy được trên CSDL đã migrate (chỉ có cột/bảng thêm, mã cũ không ghi `ReportRecords`). Không chạy `Down` trên CSDL thật; nếu cần quay về hoàn toàn thì khôi phục bản sao lưu trước nâng cấp.

## 9. Giới hạn và lỗi

| Tình huống | Hành vi |
|---|---|
| Thiếu phông PDF | 503 như hiện tại, không tạo bản ghi |
| Run/Study không tồn tại, run không thuộc Study, `kind` sai | 404 HTML, không tạo bản ghi |
| `format` khác `pdf`/`xlsx` | 400 như hiện tại |
| Thiếu/sai antiforgery khi POST xuất | 400, không tạo bản ghi |
| Tệp vượt `Reports:MaxStoredFileBytes` | Không phát hành, không gửi tệp, thông báo tiếng Việt trên trang xem trước, log Warning |
| Đụng số phiên bản quá 3 lần, CSDL bận quá thời gian chờ | 503 tiếng Việt, không có bản ghi dở dang (giao dịch hủy) |
| Hash tệp lưu không khớp khi tải lại | Không gửi tệp, 500 tiếng Việt, log Error |
| Người dùng đóng trình duyệt sau khi commit | Bản ghi vẫn tồn tại (đã phát hành từ phía server); tải lại được từ trang lịch sử. Ghi rõ trong hướng dẫn |

## 10. Ngoài phạm vi

- Đăng nhập, ghi `GeneratedByUserId` thật, nhật ký kiểm toán `AuditEvents` (TASK-034/035).
- Phê duyệt báo cáo, chữ ký số PDF, trạng thái "đã ban hành/thu hồi", in QR (ADR-007/TASK-038).
- Ghi nhận lượt xem trước và lượt in từ trình duyệt (trừ khi PO chọn khác ở R2).
- Xóa, sửa, thu hồi phiên bản; chính sách hết hạn lưu trữ tệp.
- Tải lên một tệp để đối chiếu hash ("xác minh tệp").
- Đổi nội dung thống kê, công thức, ngưỡng, làm tròn trong báo cáo. Chỉ thêm 3 dòng định danh vào bảng "Thông tin lần phân tích".
- Làm PDF/XLSX tất định theo byte.
- Gửi email, xuất hàng loạt, nén ZIP nhiều phiên bản.

## 11. Tiêu chí hoàn thành (QC kiểm độc lập)

Chung: Release build 0 lỗi/0 cảnh báo; toàn bộ hồi quy PASS, 0 SKIP (ghi số thật); E2E của QC PASS sau khi cập nhật các ca xuất sang POST; manifest mới; không thêm gói NuGet/JS.

| # | Tiêu chí | Cách kiểm |
|---|---|---|
| AC-01 | Xuất PDF và Excel thành công tạo đúng 1 dòng `ReportRecords` + 1 dòng `ReportRecordContents` mỗi lần, đủ các cột §3, `GeneratedByUserId` null | Test tích hợp + SQLite trước/sau |
| AC-02 | SHA-256 và `SizeBytes` của tệp người dùng nhận trùng giá trị lưu và trùng byte trong `ReportRecordContents` | So hash tệp tải về với CSDL |
| AC-03 | Tải lại trả đúng byte đã lưu (hash trùng bản tải lần đầu), không tạo dòng mới | Hash + đếm dòng |
| AC-04 | Xem trước (GET) và mọi GET khác không tạo dòng; GET `?format=pdf|xlsx` không trả tệp, chuyển 303 về xem trước | Đếm dòng trước/sau; mã HTTP |
| AC-05 | POST xuất không có antiforgery hợp lệ: 400, 0 dòng mới | HTTP + đếm dòng |
| AC-06 | Lỗi (thiếu phông, run sai Study/kind, Id sai, format sai, vượt kích thước): mã HTTP đúng §9, 0 dòng mới, không có dòng con mồ côi | Test từng trường hợp |
| AC-07 | Số phiên bản: 1, 2, 3… theo Study, dùng chung PDF/Excel; Study khác bắt đầu lại từ 1; `ReportCode` đúng mẫu và không đổi khi sửa Mã Study sau đó | Test tích hợp |
| AC-08 | 10 yêu cầu xuất đồng thời trên cùng Study cho 10 số liên tiếp, không trùng, không lỗi 500 | Test tương tranh |
| AC-09 | Sau khi xuất: `ConcurrencyToken`, `DatasetVersion`, `UpdatedAtUtc` của Study và mọi bảng run không đổi; run hiện hành vẫn hiện hành | So SQLite trước/sau |
| AC-10 | `UPDATE`/`DELETE` trên hai bảng phiên bản bị trigger từ chối | SQL trực tiếp trên bản sao |
| AC-11 | Migration trên bản sao CSDL cũ (có dòng `ReportRecords` cũ, run GR&R/AR&R): không mất/đổi dòng nào, `integrity_check` = ok, `foreign_key_check` rỗng; dòng cũ hiển thị nhãn "dữ liệu cũ", không có Tải lại | Test migration + trình duyệt |
| AC-12 | Bản ứng dụng ở baseline chạy được trên CSDL đã migrate (mở Study, Worksheet, Results, xem trước) | Chạy bản baseline trên bản sao |
| AC-13 | Trang `/Reports`: đúng cột §7, 20 dòng/trang, lọc theo Study/loại/định dạng/ngày đúng, trang ngoài khoảng được kẹp, thời gian vi-VN, người tạo null hiển thị đúng chữ | Trình duyệt + test trang |
| AC-14 | Trang `/Reports` với 10.000 bản ghi (mỗi bản có BLOB 100 KB): GET ≤ 1 s trên máy phát triển; truy vấn danh sách không đọc cột `Content` | Đo + kiểm SQL log |
| AC-15 | Xuất AR&R lớn nhất (100×30×3): tổng thời gian không tăng quá 1 s so với baseline; giao dịch ghi ≤ 200 ms | Đo, ghi số thật |
| AC-16 | Hash tệp lưu bị sửa (trên bản sao, tạm gỡ trigger): tải lại trả 500 tiếng Việt, không gửi tệp, có log Error | Test |
| AC-17 | Tệp PDF/Excel có 3 dòng Mã báo cáo/Phiên bản/Thời điểm xuất trong bảng "Thông tin lần phân tích"; các bảng thống kê còn lại trùng nội dung với baseline; test bố cục BUG-009 vẫn PASS | So nội dung bảng + test hiện có |
| AC-18 | Id `/Reports/Versions/{id}/Download` không tồn tại hoặc dòng cũ không có tệp: 404 HTML tiếng Việt có bố cục | HTTP |
| AC-19 | Không có lỗi CSP mới trên các trang sửa/thêm (không script/style nội tuyến mới) | Console trình duyệt Edge |
| AC-20 | Thẻ đếm báo cáo trên Dashboard tăng đúng theo số lần xuất | Trình duyệt |

NOT VERIFIED được chấp nhận: trình duyệt khác Edge, IIS/HTTPS, nhiều máy qua LAN (TASK-033).

## 12. Rủi ro

| Rủi ro | Mức | Giảm thiểu |
|---|---|---|
| CSDL lớn dần do lưu tệp; sao lưu lâu hơn | Trung bình | Giới hạn kích thước một tệp; developer đo kích thước thật; theo dõi dung lượng trong TASK-033; chính sách lưu trữ là quyết định sau |
| Chuyển xuất sang POST làm hỏng ca E2E/bookmark dùng `?format=` | Thấp | GET cũ chuyển 303 về xem trước; QC cập nhật ca E2E; ghi trong báo cáo |
| Hai người xuất cùng lúc trùng số | Thấp | Chỉ mục duy nhất + thử lại; AC-08 |
| Dựng PDF lớn giữ khóa ghi SQLite | Trung bình | Dựng ngoài giao dịch (§5); AC-15 |
| Thêm dòng định danh vào báo cáo làm lệch bố cục đã nghiệm thu ở TASK-025 | Thấp | Chỉ thêm dòng vào bảng có sẵn, không đổi chân trang; AC-17 |
| Hash chỉ chứng minh tệp trùng bản lưu, không chống người có quyền ghi CSDL | Trung bình | Trigger chỉ thêm; quyền NTFS (ADR-004); chữ ký số để sau |
| Phiên bản tạo khi chưa có đăng nhập không bao giờ biết người tạo | Chấp nhận | Quyết định PO 14/12/2026; không backfill |
| Người dùng tưởng bản in trình duyệt đã được lưu | Thấp | Dòng thông báo trên trang xem trước (R2) |

## 13. Câu hỏi cho Project Owner (đã trả lời 14/12/2026: R1–R8 theo khuyến nghị)

| # | Câu hỏi | Khuyến nghị |
|---|---|---|
| R1 | Chuyển nút Xuất PDF/Excel sang POST (có antiforgery); GET `?format=` cũ chuyển 303 về trang xem trước, không trả tệp nữa? | **Có** |
| R2 | Lượt in từ trình duyệt có ghi thành phiên bản không? | **Không ghi**; thêm thông báo "dùng Xuất PDF để có hồ sơ" trên trang xem trước |
| R3 | In Mã báo cáo, Phiên bản, Thời điểm xuất vào bảng "Thông tin lần phân tích" của PDF/Excel và đổi tên tệp thành `<Mã Study>-BC<nnn>`? | **Có** |
| R4 | Lưu nguyên tệp đã phát hành trong CSDL (phương án B), giới hạn 10 MB/tệp? | **Có, phương án B, 10 MB** |
| R5 | Lần xuất đầu tiên từ run **hiện hành** đặt Study sang "Đã lập báo cáo" (`Reported`), không đổi token/phiên bản dữ liệu? Xuất từ run lịch sử không đổi trạng thái | **Có** (trạng thái này đã có nhưng chưa bao giờ được dùng). Nếu PO muốn giữ TASK-026 nhỏ nhất: **để TASK riêng** |
| R6 | Số phiên bản đánh theo từng Study, dùng chung cho PDF và Excel? | **Có** |
| R7 | Trang `/Reports` hiển thị cả báo cáo của Study đã lưu trữ? | **Có**, có nhãn "Đã lưu trữ" |
| R8 | Khi chưa có đăng nhập, mọi người dùng xem và tải lại được mọi phiên bản (như xuất hiện nay); TASK-034 sẽ giới hạn theo `report.export`? | **Có** |
