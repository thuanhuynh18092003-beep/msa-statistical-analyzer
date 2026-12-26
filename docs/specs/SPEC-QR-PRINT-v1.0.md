# SPEC-QR-PRINT v1.0: In tem QR khi kết quả MSA đạt

| Mục | Nội dung |
|---|---|
| Trạng thái | **Đề xuất (PROPOSED).** Chưa có hiệu lực, chưa được dùng để viết mã. Chỉ Project Owner được chuyển sang APPROVED. Các điểm nghiệp vụ ghi **[Chờ PO]** đang dùng mặc định bảo thủ do điều phối viên tạm áp dụng theo ủy quyền 16–17/12 và 25/12/2026 (nhật ký `Report_progress\TASK-027\TASK-027_Quyet_dinh_Project_Owner.md`, dòng 26/12/2026 "TASK-038 bước 1 xong") |
| Phiên bản | 1.0 (26/12/2026) |
| Người soạn | solution-architect (TASK-038 bước 2) |
| Trả lời | 8 câu hỏi của ADR-007 §2 (xem §1) |
| Đầu vào (không lặp lại chi tiết, chỉ dẫn chiếu) | **[CRIT]** `docs/statistical-methods/QR-PASS-CRITERIA-v1.0.md` (msa-statistician): hàm quyết định, ca biên, bất biến, dữ liệu hiển thị. **[OPS]** `docs/operations/qr-printing-integration-notes.md` (security-devops): K1–K10, mạng, máy in, `Printing:*`, vận hành |
| Thiết kế kỹ thuật | ADR-007 §12–§25 (bản chi tiết, Đề xuất): lược đồ, trigger, worker, giao thức, thư viện, migration, rollback, chia TASK |
| Liên quan | ADR-002 (vai trò, PO-A6 bốn mắt, kiểm toán, giới hạn tần suất), ADR-003 (SQLite, cổng ghi §4.5, run bất biến, token phân tích §4.1.1), ADR-004 (IIS, HTTPS, sao lưu), ADR-005 (CSP), ADR-006 (thư viện mới, PDFsharp giữ 6.2.4) |

## 0. Phạm vi

**Trong phạm vi v1:** đánh giá đủ điều kiện in QR cho run GR&R; đề nghị và phê duyệt bốn mắt; tạo tem và lệnh in (outbox); gửi lệnh ZPL qua TCP 9100; chế độ dự phòng tệp (PDF/ZPL) và chế độ tắt; trạng thái gửi, `Uncertain`, in lại, xác nhận, thu hồi; tạm dừng hàng đợi (tay và tự động sau khôi phục); trang tra cứu `/q/{mã tem}`; kiểm toán.

**Ngoài phạm vi v1:** in QR cho AR&R (mặc định tắt, [CRIT] §4.1, chờ SPEC-ARR-AGREEMENT); phê duyệt kết quả **không** gắn với in tem; in hàng loạt; TSPL/EPL/DPL (chỉ ZPL, [OPS] §1.1); IPP, Print Spooler, gateway in ([OPS] K3); chữ ký số trong QR / kiểm tem không cần mạng; quản lý hiệu chuẩn thiết bị và hạn hiệu chuẩn; giao diện cấu hình máy in.

## 1. Trả lời 8 câu hỏi ADR-007 §2

| # | Câu hỏi | Trả lời v1 | Nguồn |
|---|---|---|---|
| 1 | "Đạt" là gì | GR&R: hàm quyết định [CRIT] §3, §5. Mặc định chỉ `Passed` + %Tolerance < 10 % (khi có LSL/USL), thiết kế ≥ 10×2×2, run hiện hành, Study chưa lưu trữ, thuật toán `crossed-random-effects-1.1`. `C.Passed`/tolerance 10–30 % **không** in (cấu hình `AllowConditional`, mặc định tắt). AR&R: tắt (`QR-A-NE-SPEC`). Thêm điều kiện quy trình: run phải có người chạy xác định (§3.8, Q9) | [CRIT] §0, §3–§5, §10; §3.8 |
| 2 | In khi nào | **Chỉ sau phê duyệt bốn mắt.** Lệnh in đầu tiên được tạo tự động trong cùng giao dịch với sự kiện phê duyệt. Hàm quyết định được đánh giá lại ở mọi bước (§3.3) | ADR-002 PO-A6; [CRIT] §5.2 |
| 3 | QR chứa gì, chống giả | QR chỉ chứa **một URL HTTPS nội bộ**: `<BaseUrl>/q/<mã tem>`. Mã tem 128 bit ngẫu nhiên mật mã, base32 26 ký tự. Không chứa số liệu, tên người, RunId. Chống giả bằng **tra cứu phía máy chủ** và phân đoạn mạng máy in. Không dùng chữ ký số ở v1 | [OPS] K5, §2.2–§2.3; [CRIT] §7 |
| 4 | Tra cứu | `/q/{mã}` **cần đăng nhập** (`study.read`). Trang hiện trạng thái tem (Hợp lệ / Đã thay thế / Đã thu hồi / Kết quả lịch sử / Nghiên cứu đã lưu trữ / Không tìm thấy), đọc từ CSDL tại thời điểm quét. Câu chữ lịch sử theo [CRIT] §8 I-3. Ẩn danh trong LAN là tùy chọn cấu hình, mặc định tắt [Chờ PO] | §6; [OPS] §2.6 |
| 5 | Máy in | Raw TCP 9100, ZPL, mẫu tem cố định trong mã, tham số theo kích thước và DPI. Mặc định `Printing:Mode = Disabled` tới khi có máy in thật. Dự phòng `File` (PDF và `.zpl` tải về in tay). Model, kích thước, số máy, vị trí: **chưa biết** (15 thông tin cần nhà máy, [OPS] §4) | [OPS] K1–K4, §1, §4 |
| 6 | In lại, hủy, in hàng loạt | In lại: `qr.print`, bắt buộc lý do ≥ 10 ký tự, tạo **tem mới mã mới**, tem cũ thành "Đã thay thế"; ≤ 10 lần/giờ/người, ≤ 3 lần/run/24 giờ. Thu hồi tem hoặc thu hồi phê duyệt: chỉ `Approver` (quyền mới `qr.revoke`), bắt buộc lý do. In hàng loạt: **không** có ở v1 [Chờ PO] | §3.5–§3.7; [OPS] §2.5 |
| 7 | Lỗi máy in | Gửi **nhiều nhất một lần** tự động. Chỉ thử lại khi chưa gửi byte nào của tem (lịch 30 s → 10 phút, hạn chờ 60 phút). Lỗi sau byte đầu tiên → `Uncertain` ("Chưa rõ đã in"), người có quyền quyết. Báo động qua log/Event Log và trang "Hàng đợi in". Ai nhận báo, trong bao lâu: [Chờ PO] | §3.4; [OPS] K7, §2.5, §3.2–§3.3 |
| 8 | Hạn hiệu chuẩn, dữ liệu thiết bị | **Không** liên quan ở v1. Ứng dụng không có dữ liệu thiết bị hay hạn hiệu chuẩn; `calibration-management-system` đã đóng băng (ADR-007 PO-Q2). Tem không in hạn hiệu lực mặc định. Nếu cần: thêm khóa `Printing:Label:ValidityMonths` (in "Hiệu lực đến") hoặc ADR riêng cho dữ liệu thiết bị [Chờ PO] | ADR-007 §4.3 |

## 2. Vai trò và quyền

Bổ sung vào ma trận ADR-002 §4.3 (ánh xạ cố định trong mã, có test). Mọi kiểm tra ở máy chủ. Mọi POST có antiforgery. Thiếu quyền → 403 tiếng Việt, không ghi CSDL.

| Mã quyền | Thao tác | Admin | MsaEngineer | DataEntry | Approver | Viewer |
|---|---|:-:|:-:|:-:|:-:|:-:|
| `study.read` (có sẵn) | Xem trạng thái phê duyệt/tem trên trang Kết quả; trang tra cứu `/q/{mã}` | ✓ | ✓ | ✓ | ✓ | ✓ |
| `analysis.run` (có sẵn) | **Đề nghị phê duyệt in QR**; rút đề nghị của chính mình | – | ✓ | – | – | – |
| `result.approve` (có sẵn) | Phê duyệt / từ chối đề nghị; ghi lý do chấp nhận có điều kiện | – | – | – | ✓ | – |
| `qr.print` (có sẵn) | In lại; xác nhận lệnh `Uncertain`/`FileReady`; phát hành lệnh `Held`; tải tệp tem (chế độ `File`) | – | ✓ | – | ✓ | – |
| `qr.revoke` (**mới**) | Thu hồi một tem; thu hồi phê duyệt (thu hồi mọi tem của lần phê duyệt đó) | – | – | – | ✓ | – |
| `printqueue.read` (**mới**) | Xem trang "Hàng đợi in" (mọi lệnh, lần gửi, trạng thái tạm dừng) | ✓ | ✓ | – | ✓ | – |
| `printqueue.manage` (**mới**) | Tạm dừng / tiếp tục hàng đợi | ✓ | – | – | – | – |

Quy tắc bốn mắt (bắt buộc, PO-A6): người phê duyệt **khác** `ExecutedByUserId` của run **và khác** người đề nghị. Một người có cả `MsaEngineer` và `Approver` chỉ phê duyệt được run của người khác. Kiểm ở máy chủ, sau kiểm quyền.

Cấu hình máy in không có giao diện: chỉ qua biến môi trường cấp App Pool ([OPS] K8).

## 3. Luồng nghiệp vụ

### 3.1 Tổng quan

```text
Phân tích (run hiện hành)
  └─► [MsaEngineer] Đề nghị phê duyệt in QR ── đánh giá #1 ──► Không đạt: báo lý do, không ghi
        └─► [Approver ≠ người chạy ≠ người đề nghị] Phê duyệt ── đánh giá #2 ──► Không đạt: từ chối thao tác
              │      hoặc Từ chối (lý do) ──► có thể đề nghị lại
              └─► (cùng giao dịch) Tem + Lệnh in "Initial" + Kiểm toán
                    ├─ Mode=Disabled ──► Held ──[qr.print: Phát hành]──► Queued
                    ├─ Mode=File     ──► FileReady ──[qr.print: tải PDF/ZPL, in tay, Xác nhận đã in]──► ConfirmedPrinted
                    └─ Mode=RawTcp   ──► Queued ──(worker: đánh giá #3 ngay trước khi gửi)──►
                          Sent | Waiting (thử lại) | Uncertain | Failed | Cancelled
                          Uncertain ──[qr.print]──► Xác nhận đã in | Xác nhận chưa in (rồi In lại)
  Bất kỳ lúc nào: [qr.print] In lại (tem mới, đánh giá lại) · [qr.revoke] Thu hồi tem / thu hồi phê duyệt
```

### 3.2 Trạng thái phê duyệt của một run

| Từ | Sự kiện | Tới | Ai | Điều kiện |
|---|---|---|---|---|
| (chưa có) / Từ chối / Đã rút / Đã thu hồi | Đề nghị | Chờ phê duyệt | `analysis.run` | Đánh giá = `Eligible` hoặc `RequiresConditionalApproval`; run có người chạy (§3.8) |
| Chờ phê duyệt | Rút đề nghị | Đã rút | Người đề nghị | |
| Chờ phê duyệt | Từ chối | Từ chối | `result.approve`, bốn mắt | Lý do ≥ 10 ký tự |
| Chờ phê duyệt | Phê duyệt | Đã phê duyệt | `result.approve`, bốn mắt | Đánh giá lại = `Eligible`; hoặc `RequiresConditionalApproval` **kèm** lý do chấp nhận có điều kiện ≥ 20 ký tự |
| Đã phê duyệt | Thu hồi phê duyệt | Đã thu hồi | `qr.revoke` | Lý do ≥ 10 ký tự. Mọi tem của lần phê duyệt này thành "Đã thu hồi"; lệnh chưa gửi thành `Cancelled` |

- Mọi sự kiện là dòng **chỉ thêm**. Trạng thái hiện tại = sự kiện cuối của run. Không sửa, không xóa.
- Phê duyệt và in **không** ghi vào `AnalysisStudies` hay bảng run: `ConcurrencyToken`, token phân tích, `Status`, `DatasetVersion` không đổi ([CRIT] I-8; ADR-003 §4.1.1).
- Run thành lịch sử (dữ liệu đổi) khi đang "Chờ phê duyệt": phê duyệt bị từ chối với `QR-C-HISTORICAL`. Muốn in thì phân tích lại (run mới) và đề nghị lại.

### 3.3 Đánh giá lại ở mỗi bước

Hàm quyết định ([CRIT] §1, §3, §5) chạy lại ở: đề nghị, phê duyệt, phát hành lệnh `Held`, ngay trước mỗi lần gửi tới máy in, in lại, tải tệp tem. Kết quả không còn cho phép thì **hủy bước đó** và hiện lý do (mã quy tắc + câu tiếng Việt).

"Cho phép" ở các bước sau phê duyệt nghĩa là: `Eligible`; hoặc `RequiresConditionalApproval` **và** lần phê duyệt đang hiệu lực có lý do chấp nhận có điều kiện. Ngoài ra các bước sau phê duyệt còn kiểm: phê duyệt chưa bị thu hồi, tem chưa bị thu hồi, hàng đợi không tạm dừng (chỉ bước gửi).

Đổi cấu hình tiêu chí sau khi đã in: tem đã in giữ quyết định cũ; in lại và gửi mới theo cấu hình mới ([CRIT] E24).

### 3.4 Gửi và trạng thái lệnh in

Áp dụng nguyên bảng trạng thái của [OPS] §2.5 và thời gian chờ/thử lại [OPS] §3.2. Điểm chốt của đặc tả:

| Trạng thái | Nghĩa với người dùng (hiển thị) | Kết thúc? |
|---|---|---|
| `Held` | "Chưa cấu hình máy in — chờ phát hành" | Không |
| `Queued` | "Đang chờ in" | Không |
| `Waiting` | "Đang chờ máy in (lần thử kế tiếp lúc …)" + lý do | Không |
| `Sending` | "Đang gửi tới máy in" | Không |
| `Sent` | "Đã gửi tới máy in" (**không** khẳng định đã in ra giấy) | Có |
| `FileReady` | "Đã tạo tệp tem — chờ in tay và xác nhận" | Không |
| `Uncertain` | "Chưa rõ đã in — cần người xác nhận" | Không |
| `ConfirmedPrinted` | "Đã xác nhận in" | Có |
| `ConfirmedNotPrinted` | "Đã xác nhận không in được" | Có |
| `Failed` | "In thất bại" + lý do (hết lần thử, hết hạn chờ 60 phút, máy in không tồn tại trong cấu hình) | Có |
| `Cancelled` | "Đã hủy" + lý do (không còn đủ điều kiện, phê duyệt/tem bị thu hồi) | Có |

- Không bao giờ tự gửi lại sau `Uncertain`. Không gửi khi hàng đợi tạm dừng. Không gửi lệnh đã quá hạn chờ, kể cả khi vừa bỏ tạm dừng.
- Dự phòng khi máy in mạng hỏng ([OPS] K2): "In lại" cho chọn kênh **Tệp** kể cả khi `Mode=RawTcp` (khóa `Printing:File:FallbackEnabled`, mặc định `true`). Tem mới (mã mới) đi vào `FileReady`, người in tay xác nhận. Mọi trường hợp in tiếp sau `Failed` hoặc `Uncertain` đều qua "In lại" để không bao giờ có hai tem vật lý cùng mã.

### 3.5 In lại

- `qr.print`, lý do ≥ 10 ký tự, có antiforgery. Đánh giá lại (§3.3). Chọn kênh: theo `Printing:Mode` (mặc định) hoặc Tệp (§3.4).
- Tạo tem mới (mã mới), tem trước thành "Đã thay thế" (tem trước vẫn tra cứu được, hiện liên kết tới tem thay thế). Lệnh cũ chưa kết thúc (`Queued`/`Waiting`/`Held`/`FileReady`/`Uncertain`) được kết thúc trong cùng giao dịch (`Cancelled`, hoặc `ConfirmedNotPrinted` với `Uncertain` theo lựa chọn của người in lại).
- Giới hạn: 10 lần/giờ/người (vượt → 429 tiếng Việt), 3 lần/run/24 giờ (vượt → thông báo nghiệp vụ, không ghi).

### 3.6 Thu hồi

- Thu hồi tem: tem đó thành "Đã thu hồi"; lệnh chưa kết thúc của tem bị `Cancelled`.
- Thu hồi phê duyệt: thu hồi mọi tem của lần phê duyệt đó trong cùng giao dịch. Sau đó có thể đề nghị và phê duyệt lại (bốn mắt lại) nếu run còn hiện hành.
- Thu hồi không xóa gì. Quy trình gỡ tem vật lý do nhà máy quy định [Chờ PO] ([CRIT] Q8).

### 3.7 Tạm dừng hàng đợi

- Tạm dừng hiệu lực khi: `Printing:QueuePaused = true`, **hoặc** sự kiện điều khiển cuối là "Tạm dừng"/"Tự tạm dừng". Tiếp tục chỉ bỏ được phần do sự kiện (phần cấu hình phải sửa cấu hình).
- **Tự tạm dừng sau khôi phục CSDL** ([OPS] K10): khi khởi động, ứng dụng so CSDL với nhật ký in ngoài CSDL; nếu nhật ký có lần gửi mà CSDL không biết thì tự tạm dừng, ghi Event Log Warning và hiện cảnh báo trên trang "Hàng đợi in". Cơ chế ở ADR-007 §17.
- Admin tiếp tục sau khi rà soát theo quy trình [OPS] §3.5.

### 3.8 Run không xác định được người chạy (Q9)

- Run tạo trước TASK-035 có `ExecutedByUserId = null`, nên không kiểm được quy tắc bốn mắt "người phê duyệt ≠ người chạy". Phân tích lại cùng snapshot và thuật toán trả về chính run cũ (chống trùng, ADR-003 §2 mục 2), nên người dùng không tự tạo được run mới có người chạy.
- **Quyết định đề xuất:** khi `Qr:Criteria:RequireExecutor = true` (mặc định), đề nghị/phê duyệt run như vậy bị từ chối với mã `QR-P-NO-EXECUTOR`: "Lần phân tích này được tạo trước khi có đăng nhập nên không xác định được người chạy; không thể phê duyệt bốn mắt để in tem QR." Không đổi cơ chế chống trùng, không sửa run, không backfill người chạy.
- Đường thoát cho người dùng: đổi dữ liệu phân tích (ví dụ nhập lại số đo đúng) sẽ tạo run mới có người chạy. Nếu Project Owner cần in cho run cũ mà không đổi dữ liệu: phương án "nhận trách nhiệm run" (bảng chỉ thêm, ADR-007 §15.4) làm thành TASK riêng sau khi duyệt [Chờ PO, PO-QR-09].
- Lý do chọn mặc định: CSDL nhà máy chưa go-live (CLAUDE.md: CSDL thật chưa nâng cấp, go-live sau TASK-033), nên số run như vậy dự kiến bằng 0 hoặc rất ít.
- Mã `QR-P-*` là quy tắc **quy trình** (thuộc luồng phê duyệt, Infrastructure), không phải quy tắc thống kê của [CRIT]. Người chạy là người tạo run (`ExecutedByUserId`). Người bấm phân tích lại và được trả run cũ (`Analysis.ReuseRun`) **không** thành người chạy.

## 4. Nội dung tem, QR, mã tem

### 4.1 QR

- Nội dung: `<Printing:Lookup:BaseUrl>/q/<mã tem>`. `BaseUrl` là `https://` + tên có trong `AllowedHosts`, lấy từ cấu hình, **không** từ header `Host`. Đề xuất viết hoa toàn bộ URL để QR dùng chế độ alphanumeric (QR nhỏ hơn); route không phân biệt hoa thường.
- Mã tem: 128 bit từ `RandomNumberGenerator`, base32 RFC 4648 chữ hoa không đệm, 26 ký tự `[A-Z2-7]`. Duy nhất trong CSDL. Không dùng RunId, khóa tự tăng, số thứ tự ([OPS] Q2).
- Mức sửa lỗi M (mặc định) hoặc Q; kích thước ô tối thiểu kiểm trên máy in thật (NOT VERIFIED).

### 4.2 Chữ trên tem (mặc định, [Chờ PO] danh sách cuối và bố cục theo kích thước tem)

| Trường | Mặc định | Ghi chú |
|---|---|---|
| Tiêu đề | `MSA GR&R` | |
| Kết luận | `DAT` / `DAT CO DIEU KIEN` (chế độ ASCII, mặc định); `ĐẠT` / `ĐẠT CÓ ĐIỀU KIỆN` (chế độ Unicode) | Unicode chỉ bật khi phông Unicode trên máy in thật đã được kiểm (`Printing:Label:TextMode`, [OPS] §1.2 mục 3) |
| Mã Study | Cắt ≤ 20 ký tự, lọc theo danh sách ký tự cho phép | Chống chèn lệnh [OPS] §2.4 |
| Số tem đọc bằng mắt | `QR-yyyyMMdd-nnnn` | Không dùng làm khóa tra cứu, không giả định duy nhất sau khôi phục ([OPS] Q3) |
| Run | 8 ký tự đầu của RunId | [CRIT] §7 |
| Ngày phê duyệt | `dd/MM/yyyy` | Giờ địa phương máy chủ |
| Chỉ số GR&R | %GRR (`P4`), ndc (số nguyên), %Tolerance Total GR&R (`P4` hoặc `N/A`) | [CRIT] §7. Bỏ được bằng `Printing:Label:IncludeMetrics=false` nếu tem quá nhỏ [Chờ PO] |
| Tên người | **Không in** | Dữ liệu cá nhân trên tem dán ở xưởng [Chờ PO] |
| Hạn hiệu lực | **Không in** | §1 câu 8 [Chờ PO] |

Chữ trên tem là bản chụp tại lúc tạo tem, lưu cùng tem (bất biến). Tem không bao giờ "đổi nội dung"; in lại tạo tem mới.

### 4.3 Tệp tem (chế độ `File`)

- PDF đúng kích thước tem (mm), QR vẽ dạng vector, chữ tiếng Việt có dấu dùng phông của báo cáo (`Reports:FontPath`). Tệp `.zpl` giống hệt chuỗi sẽ gửi qua mạng.
- Tạo theo yêu cầu từ bản chụp của tem, không lưu tệp trên đĩa máy chủ. Mỗi lần tải là một sự kiện kiểm toán; ≤ 10 lần/giờ/người.
- Cảnh báo trên trang: "In đúng tỉ lệ 100 %, không co giãn" (in sai tỉ lệ làm QR khó quét).

## 5. Màn hình (tối thiểu)

| Màn hình | Nội dung | Quyền |
|---|---|---|
| GR&R Kết quả (mở rộng) | Khối "Tem QR": kết quả đánh giá (mã quy tắc, lý do tiếng Việt), trạng thái phê duyệt, các tem và trạng thái lệnh in; nút theo quyền: Đề nghị / Rút / Phê duyệt / Từ chối / In lại / Xác nhận / Tải tệp tem / Thu hồi | `study.read` để xem; nút theo §2 |
| Hàng đợi in | Lệnh chưa kết thúc và 24 giờ gần nhất: trạng thái, máy in, số lần thử, lần thử kế tiếp, lỗi gần nhất; trạng thái tạm dừng và lý do; nút Tạm dừng/Tiếp tục | `printqueue.read`; nút `printqueue.manage` |
| Tra cứu `/q/{mã}` | §6 | `study.read` |
| Nhật ký kiểm toán (có sẵn) | Thêm các mã hành động ở §7 vào bộ lọc | `audit.read` |

Mọi trang mới theo CSP ADR-005 (không script/style nội tuyến), tiếng Việt, số và ngày theo vi-VN.

## 6. Trang tra cứu `/q/{mã}`

- Cần đăng nhập (FallbackPolicy). Chưa đăng nhập → trang đăng nhập rồi quay lại đúng URL tra cứu. `Printing:Lookup:AllowAnonymous` mặc định `false`; bật thì chỉ hiện khối "Trạng thái tem" tối thiểu ([OPS] T2), giới hạn 30 yêu cầu/phút/IP [Chờ PO].
- Mã không đúng mẫu `[A-Z2-7]{26}` (không phân biệt hoa thường) xử lý như mã không tồn tại: cùng trang "Không tìm thấy tem", cùng mã HTTP 404. Tra cứu mã không tồn tại ghi log có giới hạn tần suất (phát hiện dò mã), không ghi kiểm toán.
- Trạng thái tem, theo thứ tự ưu tiên (dòng đầu tiên khớp được hiển thị làm kết luận; các dòng khác khớp vẫn liệt kê):

| Ưu tiên | Điều kiện | Kết luận hiển thị |
|---|---|---|
| 1 | Tem bị thu hồi (riêng hoặc do thu hồi phê duyệt) | "Đã thu hồi" + ngày + lý do |
| 2 | Có tem thay thế | "Đã thay thế bởi tem …" (liên kết) |
| 3 | Study đã lưu trữ | "Nghiên cứu đã lưu trữ" ([CRIT] I-5) |
| 4 | Run là lịch sử | "Kết quả lịch sử: dữ liệu của nghiên cứu đã thay đổi sau lần phân tích này. Nhãn không còn hiệu lực cho in mới." ([CRIT] I-3) |
| 5 | Lệnh in của tem chưa ở `Sent`/`ConfirmedPrinted` | Thêm ghi chú "Tem chưa được xác nhận đã in" (không đổi kết luận) |
| 6 | Còn lại | "Hợp lệ" |

- Nội dung chi tiết: theo [CRIT] §7 cột "Trên trang tra cứu", đọc từ run bất biến và bản ghi quyết định, kèm số lần in và danh sách tem của cùng run. Khi giá trị đã làm tròn trùng một ngưỡng, hiện thêm giá trị thô `G9` ([CRIT] E7).
- Không bao giờ dùng dữ liệu trong QR hay chữ trên tem để quyết định trạng thái.

## 7. Kiểm toán

Bảng `AuditEvents` hiện có (chỉ thêm, ADR-002 §4.6). Sự kiện nghiệp vụ ghi **trong cùng giao dịch** với thao tác. Sự kiện của worker có `UserId = null`.

| Mã hành động | Khi |
|---|---|
| `Qr.ApprovalRequest`, `Qr.ApprovalWithdraw`, `Qr.Approve`, `Qr.Reject`, `Qr.ApprovalRevoke` | §3.2 |
| `Print.Enqueued`, `Print.Released`, `Print.Sent`, `Print.Waiting`, `Print.Uncertain`, `Print.Failed`, `Print.Cancelled`, `Print.ConfirmedPrinted`, `Print.ConfirmedNotPrinted`, `Print.Reprint`, `Print.FileDownload` | §3.4–§3.5. `Print.Waiting` có giới hạn tần suất (một sự kiện cho mỗi lần chuyển vào `Waiting`, không mỗi lần thử) |
| `Label.Revoke` | §3.6 |
| `PrintQueue.Pause`, `PrintQueue.Resume`, `PrintQueue.AutoPause` | §3.7 |
| `Access.Denied` (có sẵn) | Thiếu quyền, vi phạm bốn mắt |

`Details` ghi: mã tem, số tem, khóa máy in (theo cấu hình), số lần thử, mã quy tắc, lý do người dùng nhập, SHA-256 chuỗi lệnh. **Không** ghi chuỗi ZPL, giá trị đo, mật khẩu. Tra cứu thành công không ghi kiểm toán.

## 8. Cấu hình

- Tiêu chí: `Qr:Criteria:Grr:*`, `Qr:Criteria:Arr:*` đúng tên và mặc định của [CRIT] §3.3, §4.4 (tiền tố đề xuất `Qr:Criteria`). Thêm `Qr:Criteria:RequireExecutor = true` (§3.8, quy tắc quy trình, không phải tham số thống kê; không thuộc bộ tham số tạo dấu vân tay của [CRIT] §5.3; giá trị được ghi riêng trong bản ghi quyết định).
- Máy in và hàng đợi: `Printing:*` theo [OPS] §3.4, với điều chỉnh của ADR-007 §20 (bỏ `Printing:File:OutputPath`; thêm `Printing:Label:TextMode`, `Printing:Label:IncludeMetrics`, `Printing:Journal:Path`; `Language = Tspl` báo lỗi khởi động "chưa hỗ trợ" ở v1).
- Lý do tối thiểu: `Qr:Approval:ReasonMinLength = 10`, `Qr:Approval:ConditionalReasonMinLength = 20`, `Printing:Reprint:ReasonMinLength = 10`.
- Giá trị sai → lỗi khởi động nêu tên khóa và quy tắc, không in giá trị (như `Analysis:*`, ADR-004 §4.7).

## 9. Tiêu chí chấp nhận (AC)

Đánh số để developer dẫn chiếu trong báo cáo và QC dùng làm ca kiểm. Mỗi AC ghi TASK đề xuất (ADR-007 §23). Mọi TASK còn phải đạt quy tắc chung CLAUDE.md (Release 0 lỗi 0 cảnh báo, hồi quy PASS ×2 + lượt cổng ghi tắt, 0 SKIP, số test thật, NOT VERIFIED ghi rõ).

### 9.1 Hàm quyết định (TASK-043)

| AC | Tiêu chí |
|---|---|
| AC-QR-01 | `QrEligibilityService` (Core) cho đúng kết quả **và** đúng tập mã quy tắc cho mọi ca của [CRIT] §9.3 và §9.4 (gồm U-G1..U-G7, U-T1..U-T3, U-K1, S-1..S-7), ở cấu hình mặc định và `AllowConditional = true`. Dữ liệu đầu vào lấy từ fixture `Report_progress_QC\Statistical_Validation\QR-PASS-CRITERIA\` |
| AC-QR-02 | Quyết định chỉ dùng giá trị thô của payload run; đột biến "so sánh giá trị đã làm tròn" bị test bắt (E7: 0,09999996 → Eligible; 0,30000004 → NotEligible) |
| AC-QR-03 | Dấu vân tay cấu hình: JSON chuẩn hóa (khóa sắp xếp, số invariant) → SHA-256; đổi bất kỳ tham số nào thì đổi; cùng cấu hình thì trùng byte giữa hai lần chạy và hai tiến trình |
| AC-QR-04 | Core không tham chiếu Infrastructure/Web/EF; hàm không ghi gì; cùng đầu vào cho cùng đầu ra (I-6) |
| AC-QR-05 | Cấu hình `Qr:Criteria:*` sai → lỗi khởi động nêu tên khóa; mặc định đúng [CRIT] §3.3/§4.4; `Arr.Enabled=false` → mọi run AR&R `NotEvaluated` `QR-A-NE-SPEC` |

### 9.2 Phê duyệt, tem, lược đồ (TASK-044)

| AC | Tiêu chí |
|---|---|
| AC-QR-06 | Đề nghị với run không cho phép (Failed, NotEvaluated, lịch sử, lưu trữ, thuật toán 1.0, AR&R, `QR-P-NO-EXECUTOR`) → thông báo tiếng Việt kèm mã quy tắc, **0 dòng** mới ở mọi bảng (kể cả `AuditEvents` loại `Success`) |
| AC-QR-07 | Bốn mắt: người phê duyệt = người chạy, hoặc = người đề nghị → từ chối, 0 dòng nghiệp vụ, 1 `Access.Denied`. Ma trận vai trò × handler mới (§2) có test cho mọi ô; ô "–" trả 403, CSDL không đổi |
| AC-QR-08 | Phê duyệt `Eligible` → trong **một** giao dịch: sự kiện phê duyệt, bản ghi quyết định, tem, lệnh in `Initial`, sự kiện kiểm toán. Lỗi ở bất kỳ bước nào → không còn dòng nào. Bấm phê duyệt hai lần / hai người phê duyệt đồng thời → đúng 1 sự kiện phê duyệt, 1 tem, 1 lệnh in |
| AC-QR-09 | `RequiresConditionalApproval` (bật `AllowConditional`): thiếu lý do hoặc < 20 ký tự → từ chối; đủ → tem ghi kết luận "có điều kiện", lý do hiện trên trang tra cứu |
| AC-QR-10 | Dữ liệu Study đổi giữa đề nghị và phê duyệt → phê duyệt bị từ chối `QR-C-HISTORICAL`, 0 dòng; chỉ sửa mô tả Study → phê duyệt vẫn được (E15) |
| AC-QR-11 | Sau mọi thao tác phê duyệt/in/thu hồi: `AnalysisStudies` và hai bảng run trùng byte trước/sau (cả rowid, `ConcurrencyToken`, token phân tích, `Status`, `DatasetVersion`) |
| AC-QR-12 | Mã tem: 26 ký tự `[A-Z2-7]`, sinh bằng `RandomNumberGenerator`; 10.000 tem thử không trùng; trùng chỉ mục (giả lập) → thử lại một lần với mã mới; nội dung QR = `BaseUrl + "/q/" + mã`; `BaseUrl` không phải `https://` hoặc không thuộc `AllowedHosts` → lỗi khởi động |
| AC-QR-13 | Trigger chỉ thêm trên mọi bảng mới theo ADR-007 §16: ma trận DML (UPDATE, DELETE, REPLACE, INSERT OR REPLACE, UPSERT, trùng rowid kể cả 0/âm, `UPDATE OR REPLACE` đổi khóa/rowid) × 4 tổ hợp `foreign_keys`/`recursive_triggers` bị chặn, các bảng khác không đổi; `PrintJobs` chỉ cập nhật được cột trạng thái, theo đúng bảng chuyển trạng thái, trạng thái kết thúc không đổi được; test tập tên trigger sau migrate **bằng đúng** danh sách mới |
| AC-QR-14 | Migration chỉ tạo bảng/chỉ mục/trigger mới, không `ALTER`/`DROP`/dựng lại bảng cũ. Nâng cấp CSDL có dữ liệu từ `accept/TASK-041` (và bản nghiệm thu mới nhất lúc làm): mọi bảng cũ trùng byte, `integrity_check`/`foreign_key_check` ok. Bản nghiệm thu trước chạy được trên CSDL đã migrate (đọc, phân tích, phát hành báo cáo) |
| AC-QR-15 | `Printing:Mode=Disabled`: phê duyệt tạo lệnh `Held`, **0 kết nối mạng**; "Phát hành" (`qr.print`) đánh giá lại rồi chuyển `Queued` với hạn chờ mới |
| AC-QR-16 | Trang tra cứu: ẩn danh → đăng nhập → quay lại đúng tem; đủ 6 dòng trạng thái §6 (mỗi dòng một ca); mã sai mẫu và mã không tồn tại cho cùng trang 404; hiện `G9` theo E7; 0 vi phạm CSP; không đọc dữ liệu từ QR |
| AC-QR-17 | Mỗi thao tác thành công tạo đúng các sự kiện kiểm toán ở §7; `Details` không chứa ZPL, giá trị đo, mật khẩu |
| AC-QR-18 | Thu hồi tem / thu hồi phê duyệt (`qr.revoke`, lý do): lệnh chưa kết thúc → `Cancelled`; tra cứu hiện "Đã thu hồi"; đề nghị lại sau thu hồi phê duyệt được, bốn mắt lại |

### 9.3 Gửi tới máy in (TASK-045)

| AC | Tiêu chí |
|---|---|
| AC-QR-19 | Chuỗi ZPL sinh ra trùng byte tệp mẫu đã duyệt (golden) cho 203 và 300 dpi; chỉ một `^XA…^XZ`, có `^PQ1`, không có `^JU`, `~` (ngoài lệnh trạng thái gửi riêng), lệnh mạng/tải tệp; mã Study chứa `^XZ^XA`, `~JR`, xuống dòng, Unicode, chuỗi dài tối đa không làm đổi cấu trúc lệnh ([OPS] §2.4) |
| AC-QR-20 | Máy in giả lập (`TcpListener` loopback): nhận đủ → `Sent`; từ chối kết nối/hết thời gian kết nối → `Waiting` đúng lịch thử lại; trạng thái hết tem/tạm dừng/mở nắp → `Waiting`, 0 byte tem; đóng sau N byte / hết thời gian ghi → `Uncertain`, **không** gửi lại; quá hạn 60 phút → `Failed`; mỗi lần thử đúng 1 dòng `PrintAttempts` |
| AC-QR-21 | Dừng tiến trình khi lệnh `Sending` (giả lập) → lần khởi động sau chuyển `Uncertain` + 1 dòng lần thử "Bị gián đoạn", 0 byte gửi lại |
| AC-QR-22 | **Không I/O mạng khi giữ cổng ghi:** test đo cổng (bộ đếm của `SqliteWriteGate`) khẳng định cổng rảnh trong suốt kết nối/ghi socket; dây báo tĩnh và test mọi `DbContext` (ADR-003 §4.5.8) cập nhật và PASS; lượt hồi quy cổng tắt PASS |
| AC-QR-23 | Đánh giá lại ngay trước khi gửi: run thành lịch sử, Study lưu trữ, phê duyệt/tem bị thu hồi, cấu hình đổi làm kết quả không còn cho phép → `Cancelled` với mã quy tắc, **0 byte** tới máy in |
| AC-QR-24 | Tạm dừng (cấu hình hoặc Admin) → 0 byte tới máy in; tiếp tục → lệnh còn hạn được gửi theo thứ tự tạo, lệnh quá hạn → `Failed`; mỗi lần tạm dừng/tiếp tục 1 sự kiện kiểm toán |
| AC-QR-25 | Tự tạm dừng sau khôi phục: gửi một lệnh → sao lưu từ thời điểm trước → `MSA.Backup restore` → khởi động: hàng đợi tạm dừng (`PrintQueue.AutoPause`), Event Log Warning, 0 byte tới máy in giả lập tới khi Admin tiếp tục. Không khôi phục → không tự tạm dừng (không dương tính giả qua 3 lần khởi động lại) |
| AC-QR-26 | Hai máy in giả lập: máy A treo không làm chậm lệnh của máy B; mỗi máy tối đa 1 kết nối tại một thời điểm |
| AC-QR-27 | Địa chỉ máy in chỉ từ cấu hình: không handler nào nhận host/port; `PrinterKey` lạ trong lệnh → `Failed` "máy in không có trong cấu hình"; loopback/`0.0.0.0` ở Production → lỗi khởi động |
| AC-QR-28 | `/healthz` không đổi khi máy in lỗi; cảnh báo Event Log mức Warning theo [OPS] §3.3 (lệnh chờ > 10 phút, có `Uncertain`/`Failed`, máy in không tới được 3 lần liên tiếp), có giới hạn tần suất |

### 9.4 Thao tác người dùng và chế độ tệp (TASK-046)

| AC | Tiêu chí |
|---|---|
| AC-QR-29 | In lại: thiếu lý do/lý do ngắn → từ chối; đủ → tem mới mã mới, tem cũ "Đã thay thế", lệnh cũ chưa kết thúc được kết thúc trong cùng giao dịch; 11 lần/giờ/người → lần 11 nhận 429 tiếng Việt; lần 4 trong 24 giờ của một run → thông báo nghiệp vụ, 0 dòng |
| AC-QR-30 | `Uncertain` → "Xác nhận đã in" (`ConfirmedPrinted`) hoặc "Xác nhận chưa in" (`ConfirmedNotPrinted`), cần `qr.print`, có kiểm toán; trạng thái kết thúc không đổi lại được (trigger) |
| AC-QR-31 | Chế độ `File`: PDF đúng kích thước tem, QR quét được (QC giải mã độc lập bằng công cụ của QC), chữ tiếng Việt đúng dấu; `.zpl` trùng byte chuỗi của AC-QR-19; 0 kết nối mạng; mỗi lần tải 1 `Print.FileDownload`; lần tải thứ 11/giờ → 429 |
| AC-QR-32 | Trang "Hàng đợi in" và khối "Tem QR" trên trang Kết quả hiện đúng trạng thái/lý do tiếng Việt §3.4; nút chỉ hiện theo quyền (máy chủ vẫn kiểm) |
| AC-QR-33 | Thư viện QR mới (ADR-007 §19) có trong `Directory.Packages.props` + lock file, `dotnet list package --vulnerable --include-transitive` = 0, giấy phép MIT xác nhận trong nuspec của đúng phiên bản; PDFsharp vẫn 6.2.4 |
| AC-QR-34 | E2E Edge (bộ QC mở rộng): đề nghị → phê duyệt (người khác) → tem (giả lập) → tra cứu → in lại → thu hồi, trên trình duyệt thật, 0 vi phạm CSP |

### 9.5 Môi trường thật (TASK-047, security-devops + qc-tester)

| AC | Tiêu chí |
|---|---|
| AC-QR-35 | Trên máy in thật trong môi trường cô lập: in tem, quét QR bằng thiết bị của xưởng tới trang tra cứu qua HTTPS; hết tem, mở nắp, rút cáp giữa lệnh, tắt máy in → đúng trạng thái AC-QR-20; mỗi dòng ghi kết quả thật hoặc NOT VERIFIED |
| AC-QR-36 | Tường lửa: từ máy trạm kết nối TCP 9100 tới máy in bị chặn; từ máy chủ ứng dụng được ([OPS] N2, N3) |
| AC-QR-37 | IIS: sau recycle App Pool không có request nào, worker chạy lại trong ≤ 1 phút (`preloadEnabled` + Application Initialization, ADR-004 §4.1) |
| AC-QR-38 | Diễn tập khôi phục có lệnh in đang chờ: tự tạm dừng, rà soát theo [OPS] §3.5, tiếp tục; biên bản |

## 10. Câu hỏi cho Project Owner (gộp)

Mặc định đang áp dụng (tạm, theo ủy quyền) ghi trong ngoặc. Không câu nào chặn việc duyệt đặc tả; các câu đánh dấu (*) cần trả lời trước TASK triển khai tương ứng.

### 10.1 Tiêu chí "đạt" ([CRIT] §10)

| # | Câu hỏi | Mặc định |
|---|---|---|
| PO-QR-01 (Q1) | In `C.Passed`/Marginal có điều kiện? | Không (`AllowConditional=false`) |
| PO-QR-02 (Q2) | Cổng %Tolerance khi có LSL/USL (> 30 % chặn, 10–30 % có điều kiện)? | Có |
| PO-QR-03 (Q3) | Bắt buộc LSL/USL để in? | Không, nhãn ghi "%Tolerance: N/A" |
| PO-QR-04 (Q4) | QR AR&R chỉ sau SPEC-ARR-AGREEMENT duyệt và kiểm chứng độc lập? Giao msa-statistician soạn? | Có; AR&R tắt |
| PO-QR-05 (Q5) | AR&R tối thiểu 10 mẫu, cảnh báo < 50? | 10 |
| PO-QR-06 (Q6) | Hai cổng Kappa > 0,75 (Cohen hệ thống và từng người, Fleiss)? | Có |
| PO-QR-07 (Q7) | Dùng cận dưới CI 95 %? | Không |
| PO-QR-08 (Q8) | Tem đã dán mà run thành lịch sử: chỉ báo trên trang tra cứu hay phải gỡ tem vật lý? | Chỉ báo; quy trình gỡ do nhà máy |
| PO-QR-09 (Q9) | Run không có người chạy (trước TASK-035): không in (§3.8)? Có cần phương án "nhận trách nhiệm run" không? | Không in; chưa làm phương án nhận trách nhiệm |
| PO-QR-10 (Q10) | GR&R tối thiểu 10 mẫu × 2 người × 2 lần? | Có |
| PO-QR-11 (OBS-2) | Thống nhất định dạng AR&R `P4`/`F4` giữa trang Kết quả và PDF/Excel? | Chưa đổi (giao developer sau khi chọn) |
| PO-QR-12 (OBS-3) | Thêm Effectiveness và tên AIAG (Miss rate, False alarm rate) lên trang/báo cáo AR&R? | Làm cùng TASK QR AR&R sau này |

### 10.2 Luồng, tem, tra cứu ([OPS] [Chờ PO] và đặc tả này)

| # | Câu hỏi | Mặc định |
|---|---|---|
| PO-QR-13 (*) | Danh sách và bố cục chữ trên tem (§4.2); có logo không; có cần tiếng Việt có dấu trên tem không | §4.2, ASCII |
| PO-QR-14 | In tên người (người chạy/phê duyệt) trên tem? | Không |
| PO-QR-15 | Tem có "Hiệu lực đến" (ví dụ 12 tháng sau phê duyệt)? Có liên quan hạn hiệu chuẩn thiết bị? | Không |
| PO-QR-16 | Tem dán lên thiết bị nào: Study hiện không có trường "Mã thiết bị đo". Có cần thêm trường (thay đổi lược đồ riêng) hay dùng Mã Study? | Dùng Mã Study |
| PO-QR-17 | Trang tra cứu cho phép ẩn danh trong LAN (thông tin tối thiểu)? | Không, cần đăng nhập |
| PO-QR-18 | Có cần kiểm tem không cần mạng (chữ ký số trong QR)? | Không |
| PO-QR-19 | In hàng loạt? | Không có ở v1 |
| PO-QR-20 (*) | Ai nhận báo khi máy in lỗi, trong bao lâu (ADR-007 §2 câu 7)? | Người xem trang Hàng đợi in + IT qua Event Log |
| PO-QR-21 | Hạn chờ tối đa 60 phút trước khi `Failed` (không in tem muộn)? | 60 phút |
| PO-QR-22 | Giới hạn in lại 10 lần/giờ/người, 3 lần/run/24 giờ; lý do ≥ 10 ký tự; lý do chấp nhận có điều kiện ≥ 20 ký tự? | Như trên |
| PO-QR-23 | Thu hồi chỉ dành cho Người phê duyệt (quyền mới `qr.revoke`)? Sau thu hồi phê duyệt cho phép phê duyệt lại cùng run? | Có; có |
| PO-QR-24 | Phê duyệt kết quả **không** gắn với in tem (ví dụ phê duyệt AR&R để lưu hồ sơ) có cần không? | Không có ở v1 |
| PO-QR-25 (*) | Chấp thuận thư viện QR mới cho chế độ tệp (ADR-007 §19, `Net.Codecrete.QrCodeGenerator`, MIT)? | Chờ duyệt; không có thì chế độ tệp chỉ có `.zpl` |

### 10.3 Thông tin cần nhà máy (không chặn đặc tả, chặn TASK-047)

15 mục ở [OPS] §4 (model/firmware, ngôn ngữ lệnh, DPI, kích thước tem, số máy và vị trí, IP/VLAN, tường lửa, gateway sẵn có, yêu cầu mã hóa, thiết bị quét, tên DNS cố định cho QR, nội dung tem, người xử lý lỗi, kiểm offline, máy in mẫu để thử). Tên DNS trùng PO-T2 của ADR-004.

## 11. NOT VERIFIED

- Toàn bộ hành vi trên máy in thật, mạng xưởng, tường lửa, thiết bị quét, điện thoại tin CA nội bộ ([OPS] §0).
- Kích thước QR tối thiểu quét được trên tem thật; phông Unicode trên máy in.
- Hàm quyết định chưa cài đặt: kết quả mong đợi ở [CRIT] §9.3 chỉ từ script độc lập.
- Worker trong IIS sau recycle với `preloadEnabled` (chưa có máy chủ thử).
- Phiên bản và giấy phép thư viện QR tại thời điểm cài đặt (ADR-007 §19).

## 12. Lịch sử phiên bản

| Phiên bản | Ngày | Người | Nội dung |
|---|---|---|---|
| 1.0 | 26/12/2026 | solution-architect | Bản đề xuất đầu tiên (TASK-038 bước 2). Chờ Project Owner duyệt |
