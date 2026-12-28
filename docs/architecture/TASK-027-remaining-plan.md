# Đề xuất tách TASK-027 và kế hoạch các TASK tiếp theo

> solution-architect, 06/12/2026. **Đề xuất**, chờ Project Owner quyết định. Tài liệu này không phải nghiệm thu và không đổi trạng thái TASK nào.
> Căn cứ: `TASK-027_Security_Performance_Report.md`, DEV-FIX-027A/027B, QC-RETEST-027A/027B, `TASK-027_Quyet_dinh_Project_Owner.md`, ADR-001 đến ADR-007.

## 1. Hiện trạng TASK-027

| Phần | Trạng thái theo QC | Bằng chứng |
|---|---|---|
| E2E (bộ của QC, 75 ca chính thức) | 75 PASS / 0 FAIL / 0 SKIP | QC-RETEST-027B §5 |
| Gia cố HTTP đợt 1 (DEV-FIX-027A): SP-01/BUG-013, BUG-010/SP-11, BUG-011, BUG-012, SP-03 (giai đoạn 1), SP-04, SP-07, SP-09, SP-10, SP-13, SP-14 | Đã đóng, hồi quy PASS | QC-RETEST-027A, QC-RETEST-027B §4.5 |
| Gia cố HTTP đợt 2 (DEV-FIX-027B): BUG-014, BUG-015, BUG-016, SP-12, test mutant M02/M20/M29 | **PASS**, BUG-014/015/016 CLOSED | QC-RETEST-027B §1 |
| Build/test snapshot DEV-FIX-027B | 0 lỗi, 0 cảnh báo; 195 PASS / 0 FAIL / 0 SKIP (3 lần) | manifest `25C41D258A579FA7DA7D2CC8A0D7F156A7ABF0CB32EAC16636F820E7313FEF8D`, 162 tệp |
| Còn mở | SP-02, SP-05, SP-06, SP-15, CSP `unsafe-inline`, SP-16, BUG-017/018/019, RPO/RTO, triển khai máy chủ | QC-RETEST-027B §8: **NOT READY FOR ACCEPTANCE** cho TASK-027 tổng thể |

QC nêu rõ: nếu tách phần "E2E + gia cố HTTP" thì phần đó đã đủ điều kiện về mặt QC để Project Owner xem xét.

## 2. Đề xuất tách

### 2.1 TASK-027 (thu hẹp phạm vi): "Kiểm thử E2E và gia cố HTTP"

- **Phạm vi sau khi thu hẹp:** E2E + DEV-FIX-027A + DEV-FIX-027B như bảng mục 1 (các dòng đã PASS).
- **Snapshot đề nghị xem xét:** manifest DEV-FIX-027B `25C41D25…FEF8D` (162 tệp).
  Các tệp `docs/architecture/*.md` mới tạo trong lượt này nằm ngoài manifest đó. Chúng là tài liệu, không ảnh hưởng build/test.
  Nếu Project Owner muốn snapshot nghiệm thu gồm cả ADR thì developer sinh manifest mới (chỉ khác ở `docs/architecture/`) và QC xác nhận chênh lệch chỉ là tài liệu.
- **Điều kiện:** Project Owner ghi quyết định thu hẹp phạm vi vào `TASK-027_Quyet_dinh_Project_Owner.md`, rồi mới xem xét `Nghiệm thu`.
  Việc nghiệm thu là quyết định riêng của Project Owner.
- Phần bảo mật/hiệu năng còn mở chuyển sang TASK-028 đến TASK-039 bên dưới. Không còn hạng mục treo trong TASK-027.

### 2.2 Ánh xạ hạng mục còn mở → TASK mới

| Hạng mục | TASK mới | ADR |
|---|---|---|
| Git, gắn commit với manifest | TASK-028 | ADR-001 |
| BUG-017, BUG-018, BUG-019 (bước 1), test còn thiếu theo mutant M31/M34/M36/M50/M64 | TASK-029 | ADR-004 §4.5 bước 1 (riêng BUG-019) |
| SP-05 giới hạn cấu hình GR&R + phân trang Worksheet GR&R | TASK-030 | Không (đặc tả của msa-statistician) |
| SP-06 khóa ghi khi phân tích, ngưỡng hiệu năng | TASK-031 | ADR-003 |
| SP-15 Data Protection, logging tệp, HSTS/cookie Secure, `/healthz`, công cụ sao lưu, `web.config` | TASK-032 | ADR-004 |
| Triển khai thử máy chủ, sao lưu/khôi phục/rollback, LAN, trình duyệt khác, IIS limits | TASK-033 | ADR-004 |
| SP-02 đăng nhập, phân quyền, giới hạn tần suất, rủi ro đọc bỏ thân trước antiforgery | TASK-034 | ADR-002 |
| SP-02 nhật ký kiểm toán, người thực hiện, dữ liệu cũ | TASK-035 | ADR-002 |
| CSP bỏ `unsafe-inline` | TASK-036 | ADR-005 |
| SP-16 nâng gói, SCA cho JS | TASK-037 | ADR-006 |
| Hệ thống in QR (đặc tả) | TASK-038 | ADR-007 |
| (26/12/2026) QS-41-2, QS-41-4, QS-41-5, BUG-061 | TASK-042 | ADR-003 §2 mục 1, nguyên tắc 2–3 `README.md` |
| (26/12/2026) In QR: triển khai bản đầu tem web/PDF | TASK-043 đến TASK-047 (chia lại 26/12/2026; TASK-043..046 đã nghiệm thu, TASK-047 chờ nhà máy) | ADR-007 Phần C §33; SPEC-QR-PRINT v1.1 |
| (26/12/2026) In QR trực tiếp ZPL/TCP 9100 (giai đoạn sau) | TASK-048 (chưa giao) | ADR-007 Phần B (mục Hoãn); SPEC-QR-PRINT Phụ lục A |
| Quan sát còn mở: "Kết quả lịch sử" sau khi chỉ sửa mô tả; SQL tính lại trạng thái Study cũ; trang 400 Host không hợp lệ bằng tiếng Anh | TASK-039 (cần Project Owner quyết định) | Không |

TASK-026 (Lịch sử phiên bản báo cáo, chưa thực hiện) giữ nguyên số. Khuyến nghị làm **sau TASK-035**, để mỗi phiên bản báo cáo ghi được người tạo (`ReportRecords.GeneratedByUserId`).
Nếu Project Owner muốn làm sớm hơn, thêm cột đó dạng nullable ngay trong TASK-026.

## 3. Danh sách TASK mới

Quy ước chung cho mọi TASK: baseline theo manifest (và commit/tag sau TASK-028); Release build 0 lỗi/0 cảnh báo; toàn bộ hồi quy PASS, 0 SKIP;
migration chỉ bổ sung; không đổi công thức thống kê; báo cáo theo thư mục của CLAUDE.md; QC độc lập kết luận; Project Owner nghiệm thu.

### TASK-028: Đưa repo vào Git

| Mục | Nội dung |
|---|---|
| Phạm vi | `.gitattributes` (`* -text`), bổ sung `.gitignore`, `scripts/make-manifest.ps1`, remote nội bộ, commit/tag lịch sử theo ADR-001 §4.7, quy ước nhánh/commit/tag |
| Phụ thuộc | ADR-001 APPROVED; PO-G1, PO-G2. Nên làm **ngay sau** khi Project Owner quyết định về TASK-027 thu hẹp, để commit đầu là trạng thái đã quyết định |
| Vai trò | security-devops (cấu hình Git, remote, quét bí mật); developer (manifest, commit/tag); qc-tester (xác minh tag ↔ manifest); technical-writer (tùy chọn: hướng dẫn Git cho các vai trò) |
| Hoàn thành khi | ADR-001 §9 đạt: checkout sạch `qc/DEV-FIX-027B` sinh lại đúng manifest `25C41D25…FEF8D`; `git ls-files` không có CSDL/bí mật/sản phẩm build; build/test trên checkout sạch 195 PASS, 0 SKIP |

### TASK-029: Sửa lỗi S4 còn mở và bổ sung test

| Mục | Nội dung |
|---|---|
| Phạm vi | **BUG-017:** GET Worksheet/Export/Template/History GR&R, Worksheet/Import/Results AR&R với ID sai trả 404 trang tiếng Việt có bố cục (nêu rõ lựa chọn cho Export/Template). **BUG-018:** tách lý do `FormValueLength` khỏi `FormFieldLimit`, ghi `Limit` đúng loại. **BUG-019 bước 1:** `Console.OutputEncoding = UTF8` + test tiến trình có chuyển hướng stdout. **Test thiếu:** M31 (Import AR&R máy khách chậm), M34 (`DrainTimeout`/kết nối treo), M36 (chunked), M50 (bản xem trước lỗi bị loại khỏi bộ đệm), M64 (regex chặn phía trình duyệt AR&R chặt hơn), thân gần 30 MB |
| Phụ thuộc | BUG-019: Project Owner duyệt ADR-004 §4.5 bước 1 (hoặc duyệt riêng hướng xử lý BUG-019). Phần còn lại không cần ADR |
| Vai trò | developer; qc-tester (QC-RETEST, mutation M31/M34/M36/M50/M64 phải bị bắt) |
| Hoàn thành khi | BUG-017/018/019 CLOSED theo bước retest trong từng BUG; mutant M31, M34, M36, M50, M64 bị test xUnit bắt (M19, M60 tương đương, giữ nguyên); E2E PASS |

### TASK-030: Giới hạn cấu hình GR&R (SP-05) và phân trang Worksheet GR&R

| Mục | Nội dung |
|---|---|
| Phạm vi | (1) msa-statistician viết đặc tả giới hạn cấu hình GR&R (số chi tiết × người × lần, tổng số dòng), đồng bộ với giới hạn 10.000 dòng của bộ tính và giới hạn lưu 10.000 ô (BUG-013). Xử lý trường hợp 10.001–10.029 ô (QC-RETEST-027B §7.5). (2) Project Owner duyệt. (3) developer validate ở server khi tạo/sửa Study (thông báo tiếng Việt), phân trang Worksheet GR&R như AR&R nếu đặc tả giữ giới hạn lớn. Study cũ vượt giới hạn: không sửa dữ liệu, chỉ chặn phân tích/lưu với thông báo rõ |
| Phụ thuộc | Đặc tả msa-statistician + Project Owner. Không cần ADR |
| Vai trò | msa-statistician (đặc tả); developer; qc-tester |
| Hoàn thành khi | Không tạo/sửa được Study vượt giới hạn đã duyệt (server từ chối, kể cả khi bỏ qua phía trình duyệt); GET Worksheet ở giới hạn tối đa ≤ 3 s (N2); Study cũ vượt giới hạn mở được, có thông báo; hồi quy và E2E PASS |

### TASK-031: Rút ngắn khóa ghi khi phân tích (SP-06)

| Mục | Nội dung |
|---|---|
| Phạm vi | ADR-003 §4.1–4.2: phân tích ba pha (đọc trì hoãn → tính ngoài giao dịch → ghi ngắn có kiểm token), giới hạn phân tích đồng thời, chuỗi kết nối tường minh `Default Timeout=30`, test bất biến "mọi đường ghi đổi token", test tương tranh |
| Phụ thuộc | ADR-003 APPROVED; PO-D3 (ngưỡng hiệu năng) |
| Vai trò | developer; security-devops (chạy lại PERF-05/06); qc-tester (tính bất biến snapshot, mutation) |
| Hoàn thành khi | ADR-003 §9 đạt: ghi chờ ≤ 500 ms trong lúc phân tích AR&R tối đa; 50 người dùng ảo ghi p95 ≤ 2 s, max ≤ 5 s, 0 lỗi; payload run chuẩn trùng byte |

### TASK-032: Sẵn sàng triển khai: phần mã (ADR-004)

| Mục | Nội dung |
|---|---|
| Phạm vi | Data Protection bền vững (SP-15); Serilog tệp UTF-8 xoay vòng (nếu PO-T4 đồng ý); HSTS theo ADR-004 §4.3; cookie `Secure` khi HTTPS; `https_port`; `/healthz`; `web.config` mẫu với `maxAllowedContentLength=30000000`, `removeServerHeader`; công cụ `tools/MSA.Backup` (sao lưu trực tuyến + kiểm tra + SHA-256 + xoay vòng) có test; cập nhật `docs/operations/deployment.md`, `backup-restore.md` |
| Phụ thuộc | ADR-004 APPROVED (ít nhất §4.3–4.7); PO-T3, PO-T4, PO-T5, PO-T7 |
| Vai trò | developer; security-devops (review cấu hình); qc-tester |
| Hoàn thành khi | ADR-004 §9 mục 1, 2, 3 (trên máy phát triển với IIS Express/Kestrel), 7 (`/healthz`); công cụ sao lưu tạo bản sao `integrity_check=ok` khi đang có ghi; khôi phục từ bản sao chạy được |

### TASK-033: Triển khai thử máy chủ (staging) và diễn tập vận hành

| Mục | Nội dung |
|---|---|
| Phạm vi | Dựng máy chủ thử theo ADR-004 §4.1–4.3 (IIS/App Pool/NTFS/HTTPS/AllowedHosts); Task Scheduler sao lưu 1 tuần; diễn tập khôi phục (đo RTO) và rollback (bản cũ trên CSDL đã migrate); kiểm giới hạn request qua IIS (9 MiB, 29 MB, 31 MB); đo PERF-05 qua LAN từ nhiều máy; E2E trên Edge và Chrome từ máy khác; giám sát cơ bản. Các mục NOT VERIFIED của TASK-027 về IIS/HTTPS/LAN/trình duyệt được kiểm tại đây |
| Phụ thuộc | TASK-032; PO-T1, PO-T2, PO-T6; có máy chủ thử |
| Vai trò | security-devops (chủ trì); qc-tester (E2E, giới hạn, trình duyệt); technical-writer (sổ tay vận hành chính thức) |
| Hoàn thành khi | ADR-004 §9 mục 3–10 đạt trên staging; `docs/operations/` chuyển từ "BẢN NHÁP" sang bản chính thức chờ PO duyệt |
| Cập nhật 27/12/2026 (solution-architect) | **Đã nghiệm thu phần cục bộ ngày 27/12/2026** (điều phối viên theo lệnh Project Owner 16–17/12 và 25/12/2026). Tag `accept/TASK-033` = `a65cde0`, là bản gộp `accept/DEV-FIX-067` (`74df710`) với TASK-033 r2 + DEV-FIX-069 (`15f28d8`). Manifest phạm vi TASK-037: 427 tệp `A2BC72AB08F7CD6C6715F3301F1A0505B327D95C14E5F9580FCE2DBBA6DED3B9`; thêm manifest bổ sung `scripts\deploy` (10 tệp, `03B3B6AA…3D4F`). QC-RETEST-033: 29/29 ca, hồi quy 1390/1390. Diễn tập trên bản sao CSDL 105 MB: triển khai đầu; nâng cấp (journal delete → wal); Rollback A/B; sao lưu trực tuyến khi đang ghi; khôi phục, RTO kỹ thuật 12,3 s. Kết quả theo ADR-004 §9: `deployment.md` §10a. **Còn mở: phần máy chủ thật (NOT VERIFIED), chờ Project Owner cung cấp** PO-T1 (máy chủ; IT cài IIS Web-Server, Web-Filtering, Web-AppInit và Hosting Bundle 10), PO-T2 (tên DNS cố định; chứng chỉ CA nội bộ có CRL), PO-T6 (công cụ giám sát, NAS). Khi có máy chủ, kiểm: WAS/ApplicationPoolIdentity; recycle (§9 mục 3, 12); SNI; Event Log; Task Scheduler chạy 7 ngày; LAN; Edge/Chrome từ máy khác; 413 và 413.1 gửi từ máy khách. Phần này dùng baseline mới nhất lúc đó (xem §4, cập nhật 27/12/2026). Việc S4 và tài liệu: QS-R33-1 (security-devops); F-033-06 và F-033-08 đã xử lý ở lượt tài liệu 27/12/2026 (ADR-004 §4.2, §9 mục 4, §4.10); Project Owner xác nhận cách hiểu "giữ 1 tuần" |

### TASK-034: Đăng nhập, phân quyền, giới hạn tần suất (SP-02 phần A)

| Mục | Nội dung |
|---|---|
| Phạm vi | ADR-002 §4.1–4.5 và §4.7: Identity cục bộ (hoặc Windows Auth theo PO-A1), trang đăng nhập/đăng xuất/đổi mật khẩu/quản trị người dùng, 5 vai trò, ma trận quyền, fallback policy, thuộc tính + bộ lọc quyền theo handler, test quét handler, kiểm quyền trước `UploadRequestGuard`, rate limiting, giới hạn 4 lượt đọc bỏ đồng thời, gắn UserId vào bộ đệm xem trước, lệnh tạo Admin đầu tiên, cập nhật toàn bộ test |
| Phụ thuộc | ADR-002 APPROVED; PO-A1 đến PO-A4, PO-A6; TASK-032 (Data Protection, HTTPS); nên sau TASK-036 (CSP) |
| Vai trò | developer; qc-tester (ma trận vai trò × handler, khóa, phiên, 429, đọc bỏ); security-devops (cookie Secure qua HTTPS, đo giới hạn tần suất trên staging); technical-writer (hướng dẫn người dùng/quản trị) |
| Hoàn thành khi | ADR-002 §9 mục 1–7, 11–13 đạt |

### TASK-035: Nhật ký kiểm toán và người thực hiện (SP-02 phần B)

| Mục | Nội dung |
|---|---|
| Phạm vi | ADR-002 §4.6: bảng `AuditEvents` + trigger chỉ thêm, ghi trong giao dịch, cột `CreatedByUserId`/`UpdatedByUserId`/`ExecutedByUserId` nullable, hiển thị "Không xác định (trước khi có đăng nhập)" cho dữ liệu cũ, trang nhật ký kiểm toán, tab lịch sử thao tác của Study |
| Phụ thuộc | TASK-034; PO-A5 |
| Vai trò | developer; qc-tester; technical-writer |
| Hoàn thành khi | ADR-002 §9 mục 8–10 đạt; CSDL bản sao trước nâng cấp mở được, run cũ hiển thị đúng |

### TASK-036: CSP bỏ `unsafe-inline`

| Mục | Nội dung |
|---|---|
| Phạm vi | ADR-005: chuyển 9 khối script, 2 script một dòng, `onsubmit`, `<style>`, 3 thuộc tính `style` ra tệp; bỏ importmap rỗng; CSP đích; `Permissions-Policy`; test quét HTML; mở rộng phạm vi manifest cho `wwwroot/js/pages/*.js`. *Ghi chú 21/12/2026 (TASK-040): thực tế 7 khối script / 4 thuộc tính `style`, xem ADR-005 §5.* |
| Phụ thuộc | ADR-005 APPROVED (PO-C1) |
| Vai trò | developer; qc-tester |
| Hoàn thành khi | ADR-005 §9 đạt (0 vi phạm CSP, lớp chặn phía trình duyệt và biểu đồ hoạt động) |

### TASK-037: Cập nhật gói và quét SCA

| Mục | Nội dung |
|---|---|
| Phạm vi | ADR-006 §4.2 nhóm #1–#5 (bản vá 10.0.x, SCA JS, xunit.v3, PDFsharp 6.5, ClosedXML nếu có bản mới) và §4.3 (Central Package Management, lock file, kiểm DLL công cụ thiết kế trong gói publish). Mỗi nhóm một commit/DEV-FIX |
| Phụ thuộc | ADR-006 APPROVED (PO-P1 đến PO-P3); TASK-028 (mỗi nhóm một commit) |
| Vai trò | developer; security-devops (SCA, kiểm gói publish); qc-tester (báo cáo chuẩn PDF/Excel, danh sách test) |
| Hoàn thành khi | ADR-006 §9 đạt cho từng nhóm |

### TASK-038: Đặc tả hệ thống in QR

| Mục | Nội dung |
|---|---|
| Phạm vi | Đặc tả `docs/specs/SPEC-QR-PRINT-v1.0.md` trả lời 8 câu hỏi của ADR-007 §2; sau đó cập nhật ADR-007 thành bản chi tiết. **Không code** |
| Phụ thuộc | ADR-007 (hướng) APPROVED (PO-Q1, PO-Q2). Có thể làm song song với TASK-031 đến TASK-035 |
| Vai trò | Project Owner (yêu cầu nghiệp vụ); msa-statistician (tiêu chí "đạt" GR&R/AR&R); solution-architect (luồng, outbox, tích hợp); security-devops (mạng/máy in) |
| Hoàn thành khi | Project Owner duyệt đặc tả; ADR-007 chi tiết ở trạng thái Đề xuất |
| Cập nhật 26/12/2026 (solution-architect) | Bước 1 (msa-statistician `QR-PASS-CRITERIA-v1.0.md`, security-devops `qr-printing-integration-notes.md`) và bước 2 (`docs/specs/SPEC-QR-PRINT-v1.0.md`, ADR-007 §12–§25) xong, trạng thái Đề xuất. Câu hỏi gộp PO-QR-01..28 ở SPEC §10 và ADR-007 §25. TASK triển khai đề xuất (chưa giao): TASK-043 (Core), TASK-044 (phê duyệt, lược đồ, tem, tra cứu), TASK-045 (worker, ZPL), TASK-046 (in lại, chế độ tệp, hàng đợi), TASK-047 (máy in thật, staging) — ADR-007 §23. Việc còn lại của TASK-038: Project Owner duyệt đặc tả |
| Cập nhật 26/12/2026 (solution-architect, sau quyết định Project Owner) | Project Owner quyết định trực tiếp: bản đầu tạo tem trên web (in bằng trình duyệt/PDF), không gửi lệnh tới máy in; duyệt thư viện QR (PO-QR-25); giữ mặc định PO-QR-01..24. Đã sửa: `SPEC-QR-PRINT-v1.0.md` thành v1.1 (Đã duyệt 26/12/2026), ADR-007 Phần C §26–§33 (Chấp nhận) và đánh dấu mục Hoãn ở Phần B, mục cập nhật đầu `qr-printing-integration-notes.md`. TASK-043..047 chia lại theo chế độ web/PDF, TASK-048 (in trực tiếp) giai đoạn sau: xem dưới. Hoàn thành khi: điều phối viên ghi duyệt đặc tả vào sổ quyết định |

### TASK-043..048: Tem QR (chia lại 26/12/2026 theo chế độ web/PDF)

Căn cứ: `docs/specs/SPEC-QR-PRINT-v1.0.md` v1.1 (gọi [SPEC]), ADR-007 Phần C, `QR-PASS-CRITERIA-v1.0.md` ([CRIT]). Chung cho mọi TASK: `Qr:Enabled=false` mặc định nên mã mới không đổi hành vi khi chưa bật; migration chỉ bổ sung; không đổi công thức thống kê; mọi trang mới theo CSP ADR-005; ghi NOT VERIFIED cho máy in, thiết bị quét, trình duyệt ngoài Edge.

#### TASK-043: Hàm quyết định "đạt" (Core)

| Mục | Nội dung |
|---|---|
| Phạm vi | Core: `QrEligibilityService`, `QrCriteriaOptions` + kiểm cấu hình `Qr:Criteria:*`, `QrCriteriaFingerprint`, hằng mã quy tắc, quyền mới `qr.revoke` (hằng + ánh xạ vai trò Approver, chưa có handler); test theo fixture [CRIT] §9.3, §9.4 |
| Không làm | Không bảng, không migration, không trang, không thư viện mới |
| AC | AC-QR-01..05 |
| Phụ thuộc | [CRIT] được ghi APPROVED (PO-QR-01..12 đã trả lời 26/12/2026; dòng trạng thái của tài liệu do điều phối viên/msa-statistician cập nhật) |
| Vai trò | developer; qc-tester; msa-statistician đối chiếu kết quả với `expected_results.json` |
| Kích thước | Nhỏ; không chạm CSDL nên làm được song song với TASK-033 |

#### TASK-044: Lược đồ, phê duyệt bốn mắt, tạo bản ghi tem

| Mục | Nội dung |
|---|---|
| Phạm vi | Migration `AddQrLabels` (5 bảng ADR-007 §27, chỉ mục và 15 trigger §28); `QrApprovalService` (đề nghị, rút, phê duyệt, từ chối; bốn mắt; `QR-P-NO-EXECUTOR`); `LabelCodeGenerator`, `LabelContentBuilder`; tạo tem trong giao dịch phê duyệt (§29.1); kiểm khởi động `Qr:Enabled`, `Qr:PublicBaseUrl`, `Qr:Approval:*`; khối "Tem QR" tối thiểu trên GR&R Kết quả (đánh giá, trạng thái phê duyệt, nút đề nghị/rút/phê duyệt/từ chối, danh sách số tem); kiểm toán `Qr.*`, `Label.Create`; dây báo tĩnh cổng ghi |
| Không làm | Không hiện/dựng QR, không trang tem, không PDF, không tra cứu, không in lại/thu hồi |
| AC | AC-QR-06..14; AC-QR-17, AC-QR-22 phần phê duyệt/tạo tem |
| Phụ thuộc | TASK-043 |
| Vai trò | developer; qc-tester (ma trận DML 5 bảng × 4 tổ hợp, ma trận vai trò, đua phê duyệt, nâng cấp từ bản nghiệm thu mới nhất, rollback) |
| Bổ sung phạm vi 27/12/2026 (QC-TASK-043 §10) | **QS-43-1:** `QrCriteriaOptions.FromConfiguration` báo cả lỗi phạm vi (`Validate`) trong cùng lần với lỗi cú pháp và khóa lạ. Ví dụ `Grr:MinParts=1` + `Arr:KappaMin=2` + khóa `Zzz` phải báo đủ 3 lỗi trong một lần. **QS-43-2:** khóa lạ dưới `Qr:Criteria:*` cũng bị báo khi giá trị rỗng (ví dụ `Qr__Criteria__Grr__AllowConditonal=`). **QS-43-3:** thêm 3 ca vào `QrEligibilityUnitTests`: QM02 (trùng Total GR&R ở run Failed), QM16 (biên trên Marginal của False alarm), QM18 (kappa thấp chỉ ở một người trong khi kappa hệ thống > 0,75). **QS-43-4:** `QrApprovalService` chọn `EvaluateGrr`/`EvaluateArr` theo `Study.Type` đọc lại từ CSDL ở pha 1 và so lại ở pha 3. Run không thuộc Study hoặc khác loại → `QR-C-RUN-MISMATCH`, không gọi nhánh còn lại. **QS-43-7:** thêm vào Core hàm thuần kiểm mẫu mã tem `[A-Z2-7]{26}` (ADR-007 §26.2). `LabelCodeGenerator` dùng hàm này để khẳng định đầu ra; trang `/q/{mã}` dùng lại ở TASK-046. **QS-43-5:** câu lý do của `QR-G-TOL-GT30` khi %Tolerance không biểu diễn được, theo ADR-007 §34 (không đổi quyết định) |
| Tiêu chí bổ sung | Mỗi mục trên có test. Các đột biến sau phải bị test của repo bắt: QM02, QM16, QM18; bỏ kiểm `Study.Type`; bỏ kiểm mẫu mã. Mọi fixture [CRIT] §9 cho đúng mã và kết quả như ở TASK-043 |
| Baseline | `main` sau lượt tài liệu 27/12/2026 (bản nghiệm thu `a65cde0` + `docs/`). Nếu TASK-049 được nghiệm thu khi TASK-044 đang làm: theo ADR-004 §4.10 bước 5 |
| Trạng thái | **Đã nghiệm thu 27/12/2026** (tag `accept/TASK-044`), cùng DEV-FIX-076 (tag `accept/DEV-FIX-076`), merge `main` = `99cb088`. Hồ sơ: `Report_progress\TASK-044\TASK-044_Nghiem_thu.md`, `Report_progress\DEV-FIX-076\DEV-FIX-076_Nghiem_thu.md`. Việc mở BUG-081, BUG-082, QS-44-1..4 (đều S4) chuyển TASK-045 |

#### TASK-045: Trang tem, PDF tem, QR

| Mục | Nội dung |
|---|---|
| Phạm vi | Thêm `Net.Codecrete.QrCodeGenerator` (CPM, lock file, SCA, nuspec MIT); `LabelQrRenderer` (SVG trong trang, vector trong PDF); `LabelPdfRenderer` (khổ tem, A4, phông `Reports:FontPath`); trang tem + stylesheet `@page` (ADR-007 §30.2) + JS nút In; POST mở/tải tem với đánh giá lại, `LabelRenderEvents`, `Label.Render`, giới hạn 10/giờ/người (§29.2); kiểm khởi động `Qr:Label:*` và module ≥ 0,5 mm; nút "Mở tem"/"Tải PDF" trên khối "Tem QR" |
| Không làm | Không tra cứu `/q/`, không in lại, không thu hồi |
| AC | AC-QR-23, 31, 33, 39, 40, 41, 42, 43; AC-QR-17, AC-QR-22 phần mở tem |
| Phụ thuộc | TASK-044 |
| Vai trò | developer; qc-tester (giải mã QR độc lập từ SVG/PDF, đo kích thước PDF, quét HTML/CSP, E2E Edge in ra PDF) |
| Baseline | `main` = `99cb088`, phạm vi TASK-049: 465 tệp `DC67F335EF1AE2C5FC7B676018EF7B6C5027D131893102C4AF816BCA8D4E4FCF` (`Report_progress\TASK-044\source-manifest-main-99cb088-TASK-049.txt`). Các commit sau đó trên `main` chỉ được khác ở tài liệu |
| Bổ sung 27/12/2026: số tem | Trang tem và PDF lấy số tem từ cột `DisplayNumber`, không tìm trong `ContentJson` (ADR-007 §14.3) |
| Gộp BUG-081 (S4) | Sửa `QrOptions.ValidateBaseUrl` và thông điệp theo ADR-007 §31: luôn cần mục tên không cổng; cổng khác 443 cần thêm mục `tên:cổng`. **Bắt buộc trước khi bật `Qr:Enabled`.** Tiêu chí: chỉ có `tên:8443` → dừng khởi động, nêu đủ các mục cần có; chỉ có tên không cổng → dừng; có cả hai → chạy và `Host: tên:8443` trả 200, Host lạ trả 400 (tiến trình thật). Đổi ca `cong.local:8443` trong `QrOptionsTests` |
| Gộp BUG-082 (S4, chỉ `tests/`) | `ConcurrentWriters_OnEveryWritePath_AllSucceed_WithoutBusy` dùng cấu hình kết nối gần sản phẩm (`Pooling=True`) hoặc bớt phụ thuộc tốc độ đĩa. Không tăng hạn cổng ghi 15 s của sản phẩm. Tiêu chí: đạt dưới tải chép tệp của BUG-082; tắt cổng ghi thì ca này phải FAIL |
| Gộp QS-44-1..4 (S4) | **QS-44-1:** lý do (cả hai mức tối thiểu 10 và 20) không được đạt nhờ ký tự vô hình; 12 × U+200B bị từ chối, 0 dòng. **QS-44-2:** gửi đề nghị cho run AR&R qua đường dẫn GR&R vẫn 409, 0 dòng, nhưng thông điệp nêu đúng lý do kèm mã quy tắc (AC-QR-06), không báo "không tìm thấy". **QS-44-3:** lý do quá ngắn thì trang giữ nội dung đã gõ. **QS-44-4** (tùy chọn): test loại Study đổi giữa pha 1 và pha 3 mà token không đổi |
| Bổ sung 27/12/2026: OBS-5 ([CRIT] §12) | **ĐÃ CHẤP NHẬN 27/12/2026** (điều phối viên theo ủy quyền Project Owner): "Ngày phân tích" và "Ngày phê duyệt" trên tem, và khi hiện trên trang tra cứu, cùng dùng **giờ địa phương của máy chủ**, có nhãn múi giờ. Các thời điểm khác giữ UTC, có nhãn "UTC". Ghi ở [SPEC] §4.2, ADR-007 §30.4, [CRIT] v1.2 §7. Đã có từ TASK-044: đổi hai ngày sang giờ địa phương. Đã xong: nhãn múi giờ trên tem (TASK-045); hai ngày trên trang tra cứu (TASK-046). Còn lại: kiểm múi giờ máy chủ SE Asia Standard Time (security-devops, TASK-047). Tiêu chí: run chạy lúc 00:30 giờ Việt Nam (17:30Z hôm trước) → ngày phân tích trên tem trùng ngày trên trang tra cứu, và không muộn hơn ngày phê duyệt khi phê duyệt diễn ra sau phân tích |
| Trạng thái | **Đã nghiệm thu 27/12/2026** (tag `accept/TASK-045` = `bfc8535`, merge `main` = `e3d8b6b`). QC-TASK-045: 1723/1723 ở 3 lượt (1 lượt cổng tắt), 0 SKIP; E2E Edge 131/131; giải mã QR độc lập 195/195. BUG-081, BUG-082 CLOSED; OBS-5 phần tem và QS-44-1..4 đã xong. Hồ sơ: `Report_progress\TASK-045\TASK-045_Nghiem_thu.md`. Việc mở (đều S4): BUG-083, QS-45-1/3/5/7 chuyển TASK-046; QS-45-2 đã ghi ở `deployment.md` §6.6; QS-45-6 vào hướng dẫn người dùng; QS-45-4 không sửa |

#### TASK-046: Tra cứu, in lại, thu hồi, kiểm toán, E2E

| Mục | Nội dung |
|---|---|
| Phạm vi | Trang `/q/{mã}` (đăng nhập, 6 trạng thái, số lần mở/tải, 404 thống nhất, log dò mã); in lại (tem mới, lý do, 10/giờ/người, 3/run/24 giờ); thu hồi tem và thu hồi phê duyệt (`qr.revoke`); khối "Tem QR" đầy đủ; bộ lọc nhật ký kiểm toán; hướng dẫn người dùng (technical-writer) |
| AC | AC-QR-16, 18, 29, 32, 34; AC-QR-17, AC-QR-22 phần còn lại |
| Phụ thuộc | TASK-045 |
| Vai trò | developer; qc-tester (E2E đề nghị → phê duyệt → mở tem → in PDF → tra cứu → in lại → thu hồi); technical-writer |
| Trạng thái | **Đã nghiệm thu 28/12/2026** (tag `accept/TASK-046` = `d0a2c66`, merge `main` = `e429324`; manifest `main` phạm vi TASK-049: 495 tệp `995DA776B438F2D3465B294979AD3393208CB4355C2A568EA547A2D6945C0752`). QC-TASK-046: 1801/1801 ở 3 lượt (1 lượt cổng tắt), 0 SKIP; E2E Edge 131/131; luồng tem 55/55; giải mã QR độc lập 12/12 PDF. BUG-083, BUG-084 CLOSED; QS-45-1/3/5/7 đạt. Hồ sơ: `Report_progress\TASK-046\TASK-046_Nghiem_thu.md`. Việc mở (đều S4): QS-46-1, QS-46-2 và trang Kết quả trả 500 chuyển DEV-FIX-085; QS-46-3 (hướng dẫn) đã sửa, QC chưa kiểm lại |
| Baseline | `main` = `e3d8b6b`, phạm vi TASK-049: 486 tệp `F6F0B4E6D6849CC87D0EF17560CD09B4B5F3B592333CBD7B5889C62462A30C54` (`Report_progress\TASK-045\source-manifest-main-e3d8b6b-TASK-049.txt`). Các commit sau đó trên `main` chỉ được khác ở tài liệu |
| Gộp BUG-083 (S4) | Khi `Qr:Enabled=false`, GET `/Labels/{id}?handler=Open`, `PdfLabel`, `PdfA4` phải trả 404 và không ghi dòng nào, với mọi vai trò (hiện trả 302, hoặc 403 kèm một dòng kiểm toán với người thiếu quyền). Yêu cầu chi tiết: `Bug_Reports\BUG-083.md` |
| Gộp QS-45-1/3/5/7 (S4) | **QS-45-1:** khóa lạ lồng dưới khóa đúng (`Qr:Label:MarginMm:Zzz`) phải bị báo khi khởi động. **QS-45-3:** nút mở tem không hiện khi phê duyệt của tem đã bị thay hoặc nội dung tem hỏng; máy chủ vẫn kiểm. **QS-45-5:** ở 390 px, bảng "Tem đã tạo" phải cuộn ngang mới thấy nút và không có dấu hiệu nào báo còn nút bên phải; QC đề nghị sửa trước khi thêm nút In lại và Thu hồi vào bảng này. **QS-45-7:** thêm test bắt sáu đột biến còn sống Q12, Q13, Q18, Q40, Q43, Q48 (QC-TASK-045 §6) |
| Xác minh | Trang Kết quả GR&R trả 500 (`NullReferenceException` ở `Results.cshtml`) khi payload của run bị sửa hỏng bằng tay trong CSDL. QC chưa đối chiếu bản cũ. Việc cần làm là xác minh lỗi có từ bản nào và ghi vào báo cáo |
| Hướng dẫn người dùng (technical-writer) | **QS-45-6:** nút Quay lại về trang tem làm Edge hỏi gửi lại biểu mẫu; gửi lại là một lần mở tem mới, tính vào giới hạn. Dùng nút "Về kết quả" trên trang tem |

#### DEV-FIX-085: Các việc S4 còn lại sau TASK-046

| Mục | Nội dung |
|---|---|
| Trạng thái | **Đã nghiệm thu 28/12/2026** (tag `accept/DEV-FIX-085` = `ed53704`, `main` = `58c65e4`). BUG-085, BUG-086, QS-85-2 phát hiện ở lượt này đã sửa ở DEV-FIX-086, **nghiệm thu 29/12/2026** (tag `accept/DEV-FIX-086` = `ff28700`, `main` = `9265f84`; 1892/1892 ×3). Còn mở: QS-85-1 chờ Project Owner; QS-86-1 (thiếu test) gộp lần sửa mã kế tiếp |
| Baseline | `main` = `e429324`, phạm vi TASK-049: 495 tệp `995DA776B438F2D3465B294979AD3393208CB4355C2A568EA547A2D6945C0752`. Các commit sau đó trên `main` chỉ được khác ở tài liệu |
| QS-46-1 (chỉ `tests/`) | Thêm test cho 12 hành vi đúng nhưng chưa có test giữ, và cho đột biến N02 (QC-TASK-046). Tiêu chí: mỗi đột biến tương ứng làm ít nhất một test đỏ |
| QS-46-2 | Khóa lạ dưới nhóm lạ: `Qr:Zzz:A:B` phải được nêu đủ tên, không chỉ `Qr:Zzz`. Sau khi sửa, cập nhật câu tương ứng ở `deployment.md` §6.6 và [SPEC] §8 |
| Trang Kết quả GR&R trả 500 | Khi payload của run bị sửa hỏng trong CSDL: trang phải báo bằng tiếng Việt là không đọc được kết quả của lần phân tích, không trả 500, không sửa run, không hiện số liệu thiếu như thể hợp lệ. Có test cho JSON hỏng và JSON thiếu phần thống kê |
| Mô tả vai trò Kỹ sư MSA | `Roles.Description` chưa nêu việc đề nghị phê duyệt, mở và in lại tem QR. Chỉ đổi câu chữ, không đổi quyền |
| QS-076-1 | Gợi ý tiếng Việt theo mã lỗi SQLite cho hai lệnh một lần: phương án P3, đã chấp nhận 27/12/2026. Thiết kế và 7 tiêu chí test: ADR-004 §4.7 mục 15 |
| Không làm | Không migration, không đổi gói, công thức, ngưỡng hay ma trận quyền; `Qr:Enabled=false` giữ nguyên |
| Hoàn thành khi | Các mục trên có test; Release 0 lỗi, 0 cảnh báo; hồi quy PASS ×2 và một lượt cổng ghi tắt, 0 SKIP |
| Rollback | Triển khai lại bản `e429324`; không có thay đổi CSDL |
| Vai trò | developer; qc-tester |

#### TASK-047: Môi trường thật cho tem web

**Thông tin Project Owner hoặc nhà máy phải cung cấp** (mã T… theo [thong-tin-can-nha-may.md](../operations/thong-tin-can-nha-may.md)):

| # | Cần gì | Vì sao |
|---|---|---|
| 1 | Máy chủ Windows cài được IIS, đã dựng xong theo TASK-033 (PO-T1) | TASK-047 chạy trên máy chủ này |
| 2 | Tên DNS nội bộ cố định và cổng (PO-T2) | Được in vào mã QR; đổi tên sau đó làm hỏng tem đã dán |
| 3 | Chứng chỉ HTTPS mà thiết bị quét tin được: CA nội bộ và cách cài CA lên thiết bị | Không tin chứng chỉ thì quét xong không mở được trang |
| 4 | Thiết bị quét dùng ở xưởng: loại, có vào được mạng của máy chủ không, ai đăng nhập khi quét | Trang tra cứu cần mạng và đăng nhập |
| 5 | Máy in dùng để thử, khổ tem hoặc giấy decal | Đặt `Qr:Label:*`; chốt ngưỡng chữ nhỏ 1,2 mm |
| 6 | Mã Study dài nhất đang dùng | In thử trường hợp chữ nhỏ nhất (QS-45-2) |
| 7 | Quyết định nghiệp vụ: làm gì với tem đã dán khi nghiên cứu bị lưu trữ hoặc kết quả thành lịch sử | Ghi vào quy trình; phần mềm chỉ báo trên trang tra cứu (PO-QR-08) |

Mục 1–3 bắt buộc trước khi bắt đầu. Thiếu mục 4 hoặc 5 thì phần tương ứng của AC-QR-35 ghi NOT VERIFIED. Mục 7 cần trước khi dùng thật.

| Mục | Nội dung |
|---|---|
| Phạm vi | Trên staging của TASK-033: đặt `Qr:PublicBaseUrl` theo tên DNS cố định, bật `Qr:Enabled`; in trang tem và PDF trên máy in có sẵn; quét bằng thiết bị của xưởng tới trang tra cứu qua HTTPS; diễn tập khôi phục có tem; cập nhật `deployment.md` (khóa `Qr:*`, migration `AddQrLabels`) và `backup-restore.md` §5. *Bổ sung 27/12/2026:* kiểm múi giờ máy chủ (OBS-5); ở `deployment.md` §6, sửa câu "`AllowedHosts` … (không ghi cổng)" để nêu ngoại lệ mục `tên:cổng` khi tem dùng cổng khác 443 (BUG-081) — *câu này và khóa `Qr:Label:*` đã ghi ở lượt tài liệu sau TASK-045 (`deployment.md` §6, §6.6)*; in thử để chốt ngưỡng cảnh báo chữ 1,2 mm ([SPEC] §4.4); sửa số trigger 20 thành 35 ở phần mô tả bản hiện hành |
| AC | AC-QR-35, 38 (dòng nào không có máy in/thiết bị ghi NOT VERIFIED) |
| Phụ thuộc | TASK-046 (đã nghiệm thu 28/12/2026); TASK-033 phần máy chủ thật; tên DNS cố định của nhà máy |
| Baseline | Bản nghiệm thu mới nhất khi có máy chủ (29/12/2026: DEV-FIX-086, `main` = `9265f84`) |
| Vai trò | security-devops (chủ trì); qc-tester |

#### TASK-048: In trực tiếp tới máy in tem (giai đoạn sau, chưa giao)

| Mục | Nội dung |
|---|---|
| Phạm vi | Outbox `PrintJobs`, `PrintAttempts`, `PrintQueueControlEvents` (migration bổ sung, FK tới `Labels`, không sửa bảng bản đầu); worker trong tiến trình IIS; ZPL qua TCP 9100; `Uncertain`; tạm dừng và nhật ký in; trang Hàng đợi in; tường lửa; máy in thật. Khi mở: solution-architect rà lại ADR-007 Phần B mục Hoãn và tách thành 2–3 TASK |
| AC | AC-QR-15, 19–21, 24–28, 30, 36, 37 ([SPEC] Phụ lục A) |
| Phụ thuộc | TASK-047; máy in thật; 15 thông tin nhà máy ([OPS] §4); PO-QR-20, 21, 28 |

### TASK-049 (đề xuất 27/12/2026): Mở rộng phạm vi manifest nghiệm thu

Đề xuất — điều phối viên duyệt theo ủy quyền Project Owner. Nguồn: F-033-08 (`TASK-033_Development_Report.md`, `TASK-033_Nghiem_thu.md`), QS-43-6 (`QC-TASK-043_Report.md` §10). Thiết kế: ADR-004 §4.10 (phương án M2).

| Mục | Nội dung |
|---|---|
| Phạm vi | `scripts\make-manifest.ps1`: thêm `-Scope TASK-049` và đặt làm mặc định. Phạm vi mới = phạm vi TASK-037 + mọi tệp dưới `scripts\` + `*.json` dưới `tests\` và `tools\` + mọi tệp dưới `tests\**\Fixtures\` + `.gitattributes`, `.gitignore`, `global.json` (nếu có). Giữ mọi phạm vi cũ. Cập nhật `deployment.md` §2 và `runbook-trien-khai.md`: hash dùng cho `Build-MsaRelease.ps1 -ExpectedManifestSha256` phải theo đúng tag |
| Không làm | Không đổi `src\`, `tests\`, `tools\`. Không đổi thuật toán, định dạng dòng hay cách sắp xếp của manifest |
| Tiêu chí | ADR-004 §4.10, mục "Tiêu chí". Hồ sơ nghiệm thu có hai manifest (TASK-037 và TASK-049) cho cùng commit |
| Phụ thuộc | Điều phối viên duyệt ADR-004 §4.10 |
| Thứ tự | Nên xong trước khi TASK-044 bắt đầu. Chỉ đụng `scripts\` và `docs\operations\`, nên làm song song được với DEV-FIX-073 |
| Vai trò | security-devops; qc-tester (sinh lại hai manifest trên clone sạch, đột biến 1 byte, sinh lại manifest lịch sử). Sau nghiệm thu: điều phối viên đổi dòng baseline trong CLAUDE.md sang "phạm vi TASK-049" |

### TASK-039: Các quan sát còn mở (cần Project Owner quyết định)

| Mục | Nội dung |
|---|---|
| Phạm vi | (1) Sửa **chỉ mô tả** Study (tên, mã…) đang đổi `ConcurrencyToken`, làm run hiện hành thành "Kết quả lịch sử" dù dữ liệu phân tích không đổi. Đề xuất: tách "token dữ liệu phân tích" (đổi khi dữ liệu/cấu hình phân tích đổi) khỏi token chống ghi đè của form mô tả. Thêm cột nullable, không sửa run cũ. Cần review ADR-003 §4.1 vì bất biến token liên quan. (2) Lệnh SQL tính lại trạng thái cho Study cũ `Draft` + `AnalysisOutdated=1` chưa có run (sau sao lưu). (3) Trang 400 khi Host không hợp lệ hiển thị tiếng Anh (do middleware Host Filtering trả trước khi tới trang trạng thái) |
| Phụ thuộc | Project Owner chọn làm/không làm từng mục. Mục (1) cần solution-architect bổ sung thiết kế trước khi giao developer |
| Vai trò | developer; qc-tester |
| Hoàn thành khi | Theo từng mục được duyệt |
| Cập nhật 25/12/2026 (solution-architect) | Điều phối viên duyệt làm cả ba mục (quyết định 25/12/2026, Q28 = Có). Gộp thêm (4) NUL bị log `FormValueLength` (IM-D5, quyết định 21/12/2026) và (5) hạn mức log 413/429 dùng chung (quyết định 25/12/2026 về QC-TASK-034). Thiết kế và yêu cầu: [TASK-039-quan-sat-con-mo.md](TASK-039-quan-sat-con-mo.md); bổ sung ADR-003 §4.1.1. Mục (1): thêm token dữ liệu phân tích `AnalysisDataToken` + cột gắn `AnalysisDataTokenBase` (nullable), `ConcurrencyToken` giữ nguyên vai trò chống ghi đè; run mới lưu token phân tích hiệu lực; điểm quyết định D1–D4. Mục (2): lệnh `recompute-study-status` (xem trước mặc định, `--apply` sau sao lưu, kiểm toán `Study.StatusRecompute`). Mục (3): trang 400 Host không hợp lệ tiếng Việt, không nới Host Filtering. Hoàn thành khi: tiêu chí AC1-1..AC1-11, R2, R3, R4, R5 của tài liệu thiết kế đạt và QC kết luận |

### TASK-041 (đề xuất 25/12/2026): Bảo vệ chỉ thêm ở CSDL cho run và chống `REPLACE` Study

Đề xuất — điều phối viên duyệt theo ủy quyền Project Owner. Nguồn: QS-1, QS-2 của `QC-DEV-FIX-053_Report.md` §8; quyết định 25/12/2026 (nghiệm thu DEV-FIX-053).

**Đánh giá QS-1.** QC xác nhận: `GrrAnalysisRuns`/`ArrAnalysisRuns` không có trigger; công cụ ngoài `UPDATE`/`DELETE`/`REPLACE` run được; `REPLACE INTO AnalysisStudies` cùng Id với `foreign_keys` bật xóa dây chuyền
(`ON DELETE CASCADE`) run **và cả dữ liệu đo** (`GrrObservations`, `ArrAssessments`, `ArrReferences`, `StudyConfigurations` cũng cascade) của Study chưa có báo cáo. Mã ứng dụng không có đường nào làm vậy.
Yêu cầu đã duyệt chỉ đòi bất biến ở tầng ứng dụng, nên QC không ghi BUG. Tôi đồng ý: **không phải lỗi, mức S4 (cải tiến phòng thủ)**.
Tuy vậy nên làm, vì: (1) "run là snapshot bất biến" là nguyên tắc kiến trúc số 2 của `README.md`; (2) `AuditEvents` và bảng báo cáo đã có lớp bảo vệ này, run là mắt xích còn thiếu; (3) đường `REPLACE` Study làm **mất dữ liệu đo**, nặng hơn mất run; (4) chi phí nhỏ (một migration bổ sung, mẫu trigger đã có từ DEV-FIX-035A/053).
**Khuyến nghị: mở TASK riêng, làm sau TASK-039 và trước TASK-033 (go-live).** Không gộp vào TASK-039 vì khác chủ đề và TASK-039 đã có migration riêng.

| Mục | Nội dung |
|---|---|
| Phạm vi | (1) `GrrAnalysisRuns`, `ArrAnalysisRuns`: trigger `BEFORE UPDATE`, `BEFORE DELETE` → `RAISE(ABORT)`; trigger `BEFORE INSERT` chặn chèn trùng Id/khóa duy nhất theo mẫu DEV-FIX-053 (điều kiện rowid `<> -1`), vì `REPLACE` xóa dòng xung đột **không** kích hoạt trigger DELETE khi `recursive_triggers` tắt. (2) `AnalysisStudies`: trigger `BEFORE INSERT` chặn chèn trùng `Id` (chặn `REPLACE`/`INSERT OR REPLACE` cùng Id). Trùng `Code` để chỉ mục duy nhất xử lý như hiện nay, **không** đổi thông điệp "Mã nghiên cứu này đang được sử dụng." (`StudyService` nhận dạng theo chữ `UNIQUE`); developer kiểm `REPLACE` khác Id nhưng trùng `Code` và đề xuất cách chặn không làm đổi thông điệp đó. (3) QS-2: đồng bộ `TR_AuditEvents_NoReplace` sang `<> -1` |
| Không làm | Không đổi `ON DELETE CASCADE` (SQLite phải dựng lại bảng để đổi khóa ngoại; dựng lại bảng làm mất trigger và đụng dữ liệu). Không chặn `DELETE` Study bằng trigger trong TASK này trừ khi developer chứng minh không ảnh hưởng migration/test (ứng dụng không xóa Study, chỉ lưu trữ mềm) |
| Tiêu chí | Ma trận DML như QC-DEV-FIX-053 (UPDATE, DELETE, REPLACE, INSERT OR REPLACE, UPSERT, trùng rowid) trên hai bảng run và `AnalysisStudies` bị chặn; `REPLACE INTO AnalysisStudies` cùng Id không còn xóa run/dữ liệu đo; mọi đường ghi của ứng dụng (tạo, nhân bản, phân tích, dùng lại run, vi phạm chỉ mục duy nhất khi hai phân tích cùng snapshot) vẫn đúng; migration chỉ thêm trigger, nâng cấp CSDL cũ có dữ liệu giữ nguyên byte; test khẳng định đủ tên trigger sau migrate (để migration sau này dựng lại bảng làm mất trigger thì test đỏ); hồi quy ×2, 0 SKIP |
| Giới hạn đã biết | Trigger không chặn người có quyền ghi tệp (`DROP TRIGGER`, sửa tệp). Như QS-4 của QC-DEV-FIX-053: cần quyền NTFS (ADR-004 §7.3) |
| Vai trò | developer; qc-tester |

### TASK-042 (đề xuất 26/12/2026): Chặn `UPDATE OR REPLACE` và `DELETE` trên `AnalysisStudies`; vá khoảng trống test của TASK-041

Đề xuất — điều phối viên duyệt theo ủy quyền Project Owner. Nguồn: QS-41-2, QS-41-4, QS-41-5 của `QC-TASK-041_Report.md` §7–§8; BUG-061; nghiệm thu TASK-041 26/12/2026 (QS-41-2/QS-41-4 giao solution-architect).

**Đánh giá QS-41-2** (`UPDATE OR REPLACE AnalysisStudies SET Code/rowid = <của Study khác>`). QC xác nhận: với `foreign_keys` bật, Study bị trùng mà chưa có run bị xóa cùng cấu hình và dữ liệu đo (ca của QC: 1.020 số đo); Study có run thì trigger run chặn. `SET Id` sang Id khác thì lỗi khóa ngoại khi bật, chuyển dữ liệu đo sang Study khác khi tắt. Đây là cùng loại với QS-1 (S4, cải tiến phòng thủ): chỉ xảy ra bằng công cụ ngoài, lệnh viết tay; lưới sửa của DB Browser sinh `UPDATE` thường và bị chỉ mục chặn. **Nhưng** hậu quả là mất dữ liệu đo, đúng loại hậu quả TASK-041 nhắm tới, và cách vá rẻ (trigger, không dựng lại bảng). **Khuyến nghị: làm.**

**Đánh giá QS-41-4** (`DELETE` Study). Hai trường hợp:
- `foreign_keys` tắt: Study có run bị xóa, run và dữ liệu đo mồ côi (không còn đường vào từ ứng dụng).
- `foreign_keys` bật (mặc định của nhiều công cụ, kể cả nút "Xóa dòng" của DB Browser): Study **chưa có run** xóa được cùng dây chuyền cấu hình và dữ liệu đo. QC xếp đúng "Không làm" của TASK-041, nhưng đây là đường mất dữ liệu đo dễ gặp hơn QS-41-2 (một thao tác chuột).

Ứng dụng, `MSA.Backup` và công cụ vận hành không xóa Study (lưu trữ mềm, CLAUDE.md quy tắc 4; QC-TASK-041 §4). Chặn `DELETE` Study vì vậy không đổi hành vi ứng dụng, chỉ cần sửa test đang dùng `DELETE` Study để dựng dữ liệu. Không cần ADR mới: đây là áp dụng nguyên tắc kiến trúc 2–3 của `README.md` và ADR-003 §2 mục 1, cùng loại quyết định với TASK-041. **Khuyến nghị: làm, gộp cùng QS-41-2.** Không chặn `DELETE` trên bảng con (`GrrObservations`, `ArrAssessments`, `ArrReferences`, `StudyConfigurations`): ứng dụng có thể xóa/ghi lại các dòng này khi lưu worksheet; người có quyền ghi tệp vẫn sửa được dữ liệu đo trực tiếp (giới hạn đã biết, quyền NTFS).

| Mục | Nội dung |
|---|---|
| Phạm vi | (1) `AnalysisStudies`: `BEFORE UPDATE` khi `NEW.Id IS NOT OLD.Id` hoặc `NEW.rowid <> OLD.rowid` → `RAISE(ABORT, <thông điệp Study của TASK-041>)`. (2) `BEFORE UPDATE OF Code` khi tồn tại Study khác `Id` có `Code = NEW.Code COLLATE NOCASE` → `RAISE(ABORT, 'UNIQUE constraint failed: AnalysisStudies.Code')` (đúng chữ chỉ mục, để `StudyService` vẫn trả "Mã nghiên cứu này đang được sử dụng." khi đua sửa mã; cùng cách đã chấp nhận ở quyết định (1) của TASK-041). (3) `BEFORE DELETE ON AnalysisStudies` → `RAISE(ABORT, 'Nghiên cứu không được xóa; hãy dùng Lưu trữ trong ứng dụng.')`. (4) QS-41-5: thêm vào ma trận `RunGuard` lệnh `REPLACE`/`INSERT OR REPLACE` **chỉ** trùng `Id` (khác `SnapshotToken`, không ghi rowid) cho hai bảng run. (5) BUG-061: sửa `GracefulStopAsync` của test Task040 (lấy handle tiến trình trước khi gửi Ctrl+Break, hoặc coi `ArgumentException` là đã thoát), chạy lặp ≥ 30 lần mỗi trạng thái cổng ghi. Một migration bổ sung chỉ thêm trigger |
| Không làm | Không đổi `ON DELETE CASCADE`, không dựng lại bảng, không trigger trên bảng con. Không chặn `UPDATE` thường của Study (ứng dụng sửa Study bằng `UPDATE`). Không đổi thông điệp người dùng |
| Tiêu chí | Ma trận DML của QC-TASK-041 §8 (`UPDATE OR REPLACE` đổi `Code`/`Id`/rowid sang của Study khác, cả hai Study có/không run, khác hoa/thường) × 4 tổ hợp `foreign_keys`/`recursive_triggers` bị chặn, mười bảng dữ liệu không đổi byte; `DELETE` Study (có/không run, theo Id/rowid/toàn bảng) bị chặn ở 4 tổ hợp; sửa Study bằng ứng dụng (đổi tên, đổi mã sang mã chưa dùng, lưu trữ) vẫn được; đua sửa mã trùng vẫn ra "Mã nghiên cứu này đang được sử dụng."; test tập tên trigger cập nhật **bằng đúng** danh sách mới (17 + 3 = 20); nâng cấp CSDL có dữ liệu từ `accept/TASK-041` giữ nguyên byte; rollback `da6bfd5` chạy được trên CSDL mới; BUG-061 0 lỗi qua ≥ 30 lần × 2 trạng thái cổng; hồi quy ×2 + cổng tắt, 0 SKIP |
| Rà trước khi làm | Mọi test và công cụ đang `DELETE FROM AnalysisStudies` (QC nêu `BackupToolTests`): đổi sang thao tác khác cho cùng mục đích (ví dụ `UPDATE` tên Study bằng SQL thô) hoặc tạm gỡ trigger trong test như tiền lệ `AuditHttpTests` của TASK-041, ghi rõ trong báo cáo. Hướng dẫn dọn dữ liệu thử (nếu có trong `docs/operations/`) bỏ bước xóa Study |
| Thứ tự | Sau TASK-038 (tài liệu), **trước TASK-033** (go-live), như TASK-041. Nhỏ, một vòng QC |
| Vai trò | developer; qc-tester |

## 4. Thứ tự ưu tiên khuyến nghị

```text
Bước 0  Project Owner: quyết định TASK-027 thu hẹp; duyệt ADR-001
Bước 1  TASK-028 Git                                   (security-devops + developer)
Bước 2  TASK-029 BUG S4 + test                         (developer)           ║ song song: TASK-030 đặc tả (msa-statistician)
Bước 3  TASK-031 SP-06                                 (developer)           ║ song song: TASK-038 đặc tả QR (PO, statistician, architect)
Bước 4  TASK-032 sẵn sàng triển khai (mã)              (developer)
Bước 5  TASK-033 staging + diễn tập                    (security-devops, QC) ║ song song: TASK-036 CSP (developer)
Bước 6  TASK-034 đăng nhập/phân quyền                  (developer)
Bước 7  TASK-035 kiểm toán                             (developer)
Bước 8  TASK-030 phần mã (khi đặc tả đã duyệt; có thể chèn sớm hơn nếu đặc tả xong sớm)
Bước 9  TASK-026 lịch sử phiên bản báo cáo; TASK-037 nâng gói; TASK-039 (nếu duyệt)
```

*Cập nhật 26/12/2026 (solution-architect, đề xuất):* thứ tự còn lại sau TASK-041 và TASK-038 (tài liệu):

```text
developer      TASK-042 (QS-41-2/4/5, BUG-061) ─► TASK-043 (Core QR, khi QR-PASS-CRITERIA duyệt) ─► [sau duyệt SPEC-QR-PRINT] TASK-044 ─► TASK-045 ─► TASK-046
security-devops TASK-033 staging + diễn tập (song song với TASK-042/043; bổ sung preloadEnabled theo ADR-004 §4.1) ─────────────► TASK-047 (máy in thật, cần thông tin nhà máy)
gộp lần sửa dòng lệnh kế tiếp: BUG-060 + QS-14 + ADR-004 §4.7 mục 7–9;   gộp lần sửa MSA.Backup kế tiếp: BUG-045 + ADR-004 §4.7 mục 5
```

Go-live (TASK-033) không chờ in QR: `Qr:Enabled=false` mặc định (ADR-007 §20).

*Cập nhật 26/12/2026 (solution-architect, sau quyết định Project Owner về tem web/PDF), thay sơ đồ trên:*

```text
developer       DEV-FIX-063 ─► TASK-043 (Core, không chạm CSDL) ─────────────► [sau khi TASK-033 nghiệm thu] TASK-044 ─► TASK-045 ─► TASK-046
security-devops                TASK-033 staging + diễn tập (baseline = bản nghiệm thu DEV-FIX-063, đóng băng) ──────────────────────────► TASK-047 (tem web trên staging)
giai đoạn sau   TASK-048 in trực tiếp ZPL (khi có máy in thật và thông tin nhà máy)
```

**Khuyến nghị: TASK-033 đi trước các TASK QR có migration (TASK-044 trở đi).** Lý do:
1. TASK-033 là cổng go-live cuối cùng (§4 "Cổng đưa vào dùng thật"); tem QR là tính năng sau go-live. Đưa thêm migration `AddQrLabels` và một thư viện mới vào giữa đợt staging sẽ đổi baseline đang diễn tập (nâng cấp, rollback bản cũ trên CSDL đã migrate, khôi phục), phải làm lại.
2. Kiểm triển khai trên bản ổn định trước giúp tách nguyên nhân: lỗi IIS/HTTPS/NTFS/sao lưu ở staging không bị lẫn với lỗi của tính năng mới.
3. TASK-047 cần đúng những thứ TASK-033 dựng: máy chủ thật, tên DNS, chứng chỉ CA nội bộ mà thiết bị quét tin được. QR chỉ dùng thật được khi có tên DNS cố định.
4. Developer không phải chờ: TASK-043 chỉ có Core (không migration, không UI, không đổi gói), không làm đổi kết quả staging, làm song song với TASK-033. Bản nghiệm thu TASK-043 khác baseline staging chỉ ở Core và test; nếu Project Owner muốn staging chạy đúng bản cuối, gộp TASK-043 vào `main` sau khi TASK-033 nghiệm thu.
5. Ngoại lệ: nếu máy chủ staging chưa có trong thời gian dài (đang chờ thông tin bên ngoài), Project Owner có thể cho TASK-044..046 đi trước trên `main` với `Qr:Enabled=false`; khi đó TASK-033 dùng baseline mới nhất và thêm ca nâng cấp có migration `AddQrLabels`. Đây là quyết định của Project Owner.

*Cập nhật 27/12/2026 (solution-architect, sau khi nghiệm thu DEV-FIX-067 và phần cục bộ TASK-033; Đề xuất). Sơ đồ này thay sơ đồ trên:*

```text
developer        DEV-FIX-073 (BUG-073, BUG-074, QS-067-1; đề xuất thêm ADR-004 §4.7 mục 7) ─► TASK-044 (+ QS-43-1/2/3/4/5/7) ─► TASK-045 (gồm OBS-5) ─► TASK-046
security-devops  TASK-049 phạm vi manifest (song song DEV-FIX-073, xong trước khi TASK-044 bắt đầu) · QS-R33-1 · TASK-033 phần máy chủ thật (khi có PO-T1/T2/T6) ─► TASK-047
giai đoạn sau    TASK-048 in trực tiếp ZPL (khi có máy in thật và thông tin nhà máy)
```

- TASK-033 đã nghiệm thu phần làm được trên máy phát triển. Phần máy chủ thật đang chờ thông tin từ bên ngoài, nên áp dụng **ngoại lệ ở điểm 5**: TASK-044, 045, 046 đi trước trên `main` với `Qr:Enabled=false`.
- Khi có máy chủ, phần còn lại của TASK-033 dùng baseline mới nhất lúc đó và thêm hai ca: nâng cấp có migration `AddQrLabels`; rollback về bản trước `AddQrLabels` (ADR-007 §32.1 R2). **Quyết định cần điều phối viên chấp nhận.** Điểm 5 ghi đây là quyết định của Project Owner; điều phối viên ghi theo ủy quyền 16–17/12 và 25/12/2026.
- TASK-047 vẫn cần TASK-033 phần máy chủ thật và tên DNS cố định.
- Thứ tự TASK-044 → TASK-045 → TASK-046 → TASK-047 giữ nguyên.

*Cập nhật 27/12/2026 (solution-architect, sau khi nghiệm thu TASK-044 và DEV-FIX-076). Sơ đồ này thay sơ đồ trên; các gạch đầu dòng ở trên vẫn áp dụng:*

```text
developer        TASK-045 (+ OBS-5, BUG-081, BUG-082, QS-44-1..4) ─► TASK-046
security-devops  TASK-033 phần máy chủ thật (khi có PO-T1/T2/T6) ─► TASK-047 (sau TASK-046, cần tên DNS cố định)
giai đoạn sau    TASK-048 in trực tiếp ZPL (khi có máy in thật và thông tin nhà máy)
lần sửa dòng lệnh kế tiếp   QS-076-1: gợi ý theo mã lỗi SQLite (ADR-004 §4.7 mục 15, phương án P3, đã chấp nhận 27/12/2026)
```

- Đã nghiệm thu 27/12/2026: DEV-FIX-073, TASK-049, TASK-044, DEV-FIX-076. Baseline cho TASK-045: `main` = `99cb088` (xem mục TASK-045).
- TASK-045 nên tách commit: phần tem, phần sửa lỗi `src/` (BUG-081, QS-44-1..3), phần chỉ `tests/` (BUG-082, QS-44-4), để QC khoanh nguyên nhân dễ hơn.

*Cập nhật 27/12/2026 (solution-architect, sau khi nghiệm thu TASK-045). Sơ đồ này thay sơ đồ trên:*

```text
developer        TASK-046 (+ BUG-083, QS-45-1/3/5/7, xác minh trang Kết quả trả 500 khi payload run hỏng) — đang thực hiện
technical-writer hướng dẫn người dùng về tem QR (gồm QS-45-6), cùng TASK-046
security-devops  TASK-033 phần máy chủ thật (khi có PO-T1/T2/T6) ─► TASK-047 (sau TASK-046, cần tên DNS cố định)
giai đoạn sau    TASK-048 in trực tiếp ZPL (khi có máy in thật và thông tin nhà máy)
lần sửa dòng lệnh kế tiếp   QS-076-1 (ADR-004 §4.7 mục 15, phương án P3)
```

- Đã nghiệm thu 27/12/2026: TASK-045. Baseline cho TASK-046: `main` = `e3d8b6b` (xem mục TASK-046).
- Sau TASK-046, phần mềm tem QR của bản đầu chỉ còn TASK-047. TASK-047 chờ máy chủ và tên DNS của nhà máy.

*Cập nhật 28/12/2026 (solution-architect, sau khi nghiệm thu TASK-046). Sơ đồ này thay sơ đồ trên:*

```text
developer        DEV-FIX-085 (QS-46-1, QS-46-2, trang Kết quả trả 500, mô tả vai trò, QS-076-1) ─► DEV-FIX-086 (BUG-085, BUG-086, QS-85-2) — đã nghiệm thu
--- chờ nhà máy cung cấp máy chủ, tên DNS, chứng chỉ ---
security-devops  TASK-033 phần máy chủ thật ─► TASK-047 tem web trên môi trường thật
giai đoạn sau    TASK-048 in trực tiếp ZPL (khi có máy in thật và thông tin nhà máy)
```

- Đã nghiệm thu 28/12/2026: TASK-046. Baseline cho DEV-FIX-085: `main` = `e429324`.
- Sau DEV-FIX-085 và DEV-FIX-086 (nghiệm thu 28 và 29/12/2026), không còn việc phần mềm nào trong kế hoạch làm được mà không cần nhà máy. Hai việc còn lại là TASK-033 phần máy chủ thật và TASK-047; thông tin cần cung cấp ở mục TASK-047.

Lý do:
- Git trước tiên: mọi TASK sau có commit/tag, rollback source dễ, nâng gói tách commit.
- TASK-029 nhỏ, đóng hết BUG đang mở, bổ sung test chặn hồi quy cho phần gia cố HTTP vừa làm.
- SP-06 trước đăng nhập: đăng nhập thêm ghi kiểm toán vào giao dịch; nên rút ngắn giao dịch phân tích trước.
- Data Protection bền vững và HTTPS (TASK-032/033) là điều kiện kỹ thuật của cookie đăng nhập (ADR-002 §6).
- CSP trước đăng nhập để các trang mới không phải viết lại.
- SP-02 là mức High. Đây là **điều kiện go-live**, dù xếp sau về thứ tự kỹ thuật.

**Cổng đưa vào dùng thật (go-live) đề xuất:** TASK-031, 032, 033, 034, 035 đạt QC và được Project Owner nghiệm thu; TASK-036 khuyến nghị.
Trước đó chỉ chạy thử trong mạng giới hạn (VLAN/tường lửa, như `deployment.md` §9).

Developer là một vai trò, nên các TASK của developer làm tuần tự theo thứ tự trên. Các TASK chỉ có tài liệu (030 đặc tả, 038) và vận hành (033) chạy song song.

## 5. Quyết định Project Owner cần đưa ra

Mỗi câu có lựa chọn khuyến nghị (**in đậm**). Nhóm "Cần ngay" chặn các bước 0–2.

### Cần ngay

| # | Câu hỏi | Khuyến nghị |
|---|---|---|
| Q1 | Tách TASK-027 thành phần "E2E + gia cố HTTP" (xem xét nghiệm thu trên manifest `25C41D25…FEF8D`) và chuyển phần còn lại sang TASK-028 đến TASK-039? | **Có** |
| Q2 | Duyệt ADR-001 (Git, `* -text`, trunk + nhánh theo TASK, tag `qc/`, `accept/`, `release/`, giữ manifest SHA-256 song song)? | **Có** |
| Q3 (PO-G1) | Có máy chủ Git nội bộ không? | **Dùng nếu có; nếu không, bare repo trên máy chủ nội bộ có sao lưu** |
| Q4 (PO-G2) | Dựng lịch sử Git từ snapshot TASK-025 và DEV-FIX-027A nếu bản sao khớp manifest? | **Có** |
| Q5 | Duyệt hướng xử lý BUG-019 bước 1 (`Console.OutputEncoding = UTF8`, không thêm thư viện) để đưa vào TASK-029? | **Có** |
| Q6 | Giao msa-statistician đặc tả giới hạn GR&R (SP-05)? | **Có**, đồng bộ với giới hạn 10.000 dòng |

### Cần trước TASK-031 đến TASK-033

| # | Câu hỏi | Khuyến nghị |
|---|---|---|
| Q7 (PO-D1) | Số người dùng dự kiến 2 năm tới (tổng / đồng thời cao điểm / số trạm nhập liệu)? | Giả định ≤ 50 tài khoản, ≤ 20 đồng thời → **giữ SQLite** |
| Q8 (PO-D3) | Duyệt ngưỡng hiệu năng N1–N8, chỉnh N8 thành "ghi p95 ≤ 2 s, max ≤ 5 s"? | **Duyệt** |
| Q9 (PO-T1) | Máy chủ có/được cài IIS? | **IIS in-process**; không được thì Windows Service + Kestrel |
| Q10 (PO-T2) | Tên DNS nội bộ cho ứng dụng; có CA nội bộ (AD CS)? | **Dùng chứng chỉ CA nội bộ** |
| Q11 (PO-T3) | RPO/RTO? | **RPO ≤ 4 giờ trong ca, ≤ 24 giờ ngoài ca; RTO ≤ 1 giờ** |
| Q12 (PO-T4) | Thêm Serilog cho log tệp UTF-8 xoay vòng? | **Có** |
| Q13 (PO-T5) | Thời hạn giữ log ứng dụng? | **90 ngày** |
| Q14 (PO-T7) | Công cụ sao lưu .NET trong repo thay vì cài `sqlite3.exe`? | **Có** |
| Q15 (PO-T6) | IT dùng công cụ giám sát nào; có NAS để chép bản sao ra ngoài máy chủ? | (thông tin) |

### Cần trước TASK-034/035/036

| # | Câu hỏi | Khuyến nghị |
|---|---|---|
| Q16 (PO-A1) | Mọi người dùng (kể cả công nhân nhập liệu) có tài khoản AD riêng và không dùng chung máy Windows? | Nếu không chắc chắn → **Identity cục bộ** |
| Q17 (PO-A2) | 5 vai trò: Quản trị, Kỹ sư MSA, Nhập liệu, Người phê duyệt, Người xem? | **Có** |
| Q18 (PO-A3) | Người xem được xuất PDF/Excel? | **Không** (chỉ xem trước/in) |
| Q19 (PO-A4) | Giới hạn người nhập liệu theo Study/bộ phận? | **Chưa** |
| Q20 (PO-A5) | Thời hạn lưu nhật ký kiểm toán? | **Không tự xóa**, tối thiểu bằng thời hạn lưu hồ sơ MSA |
| Q21 (PO-A6) | Phê duyệt bốn mắt (người phân tích không tự phê duyệt)? | **Bắt buộc** |
| Q22 (PO-A7) | Dùng thật trước khi xong TASK-034/035? | **Không**, chỉ chạy thử mạng giới hạn |
| Q23 (PO-C1) | CSP: chuyển script ra tệp (không nonce)? | **Có** |

### Có thể quyết sau

| # | Câu hỏi | Khuyến nghị |
|---|---|---|
| Q24 (PO-P1) | Ở lại .NET 10 LTS, hoãn EF Core 11? | **Có** |
| Q25 (PO-P2) | Cập nhật bản vá hằng tháng thành việc định kỳ? | **Có** |
| Q26 (PO-Q1) | In QR là mô-đun trong solution này (outbox)? | **Có** |
| Q27 (PO-Q2) | Repo `calibration-management-system`? | **Dừng/đóng băng, không gộp mã**; mở ADR riêng nếu cần quản lý hiệu chuẩn |
| Q28 | TASK-039: tách token "dữ liệu phân tích" khỏi token sửa mô tả? | **Có**, sau TASK-035. *25/12/2026: điều phối viên duyệt "Có" (lệnh PO 16–17/12, 25/12/2026); thiết kế ở [TASK-039-quan-sat-con-mo.md](TASK-039-quan-sat-con-mo.md) §1, điểm D1–D4 chờ điều phối viên duyệt* |
| Q29 | TASK-026 làm sau TASK-035 (để có người tạo báo cáo)? | **Có** |

## 6. Ghi chú cho các vai trò

- **developer:** chưa có TASK nào trong tài liệu này được phép bắt đầu trước quyết định của Project Owner. Phát hiện ngoài phạm vi tiếp tục ghi vào báo cáo.
- **qc-tester:** các ca NOT VERIFIED của TASK-027 (IIS, HTTPS, LAN, Chrome/Firefox, nhiều máy) chuyển sang TASK-033. Mutation còn sống chuyển sang TASK-029.
- **security-devops:** `docs/operations/*` vẫn là bản nháp; cập nhật theo ADR-004 sau khi duyệt (TASK-032/033).
- **msa-statistician:** TASK-030 (giới hạn GR&R), TASK-038 (tiêu chí "đạt" cho QR), ADR-006 nhóm #7 (MathNet).
- **technical-writer:** hướng dẫn đăng nhập/vai trò (TASK-034/035), sổ tay vận hành (TASK-033), hướng dẫn Git (TASK-028, tùy chọn).
- **Manifest:** các tệp mới `docs/architecture/*.md` của lượt này sẽ xuất hiện là "tệp mới" ở lượt baseline kế tiếp. Đây là thay đổi tài liệu hợp lệ của solution-architect.
