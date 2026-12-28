# SPEC-QR-PRINT v1.1: Tem QR khi kết quả MSA đạt (bản đầu: tem web/PDF)

| Mục | Nội dung |
|---|---|
| Trạng thái | **Đã duyệt 26/12/2026 (Project Owner).** Căn cứ: dòng "Project Owner quyết định trực tiếp về TASK-038" ngày 26/12/2026 trong `Report_progress\TASK-027\TASK-027_Quyet_dinh_Project_Owner.md`: (1) bản đầu tạo tem trên web, in bằng trình duyệt hoặc lưu PDF, **không** gửi lệnh tới máy in; ZPL/TCP 9100 để giai đoạn sau; (2) duyệt thư viện `Net.Codecrete.QrCodeGenerator` (MIT); (3) giữ toàn bộ mặc định PO-QR-01..24, PO-QR-20/21 không áp dụng cho bản đầu. Phụ lục A (in trực tiếp) **không** thuộc phạm vi duyệt để triển khai; chỉ giữ làm định hướng |
| Phiên bản | 1.1 (26/12/2026). Giữ tên tệp `SPEC-QR-PRINT-v1.0.md` để không gãy liên kết. Bản 1.0: commit `35a1f26` |
| Người soạn | solution-architect (TASK-038) |
| Trả lời | 8 câu hỏi của ADR-007 §2 (xem §1) |
| Đầu vào (chỉ dẫn chiếu) | **[CRIT]** `docs/statistical-methods/QR-PASS-CRITERIA-v1.0.md` (msa-statistician): hàm quyết định, ca biên, bất biến, dữ liệu hiển thị. **[OPS]** `docs/operations/qr-printing-integration-notes.md` (security-devops): mạng, máy in, vận hành. Bản đầu chỉ dùng phần mã tem, QR, tra cứu của [OPS] (K5, K6, §2.3, §2.6); phần máy in dùng cho giai đoạn sau |
| Thiết kế kỹ thuật | ADR-007 Phần C §26–§33 (bản đầu, Chấp nhận); Phần B §12–§25 (thiết kế đầy đủ, phần in trực tiếp Hoãn) |
| Liên quan | ADR-002 (vai trò, PO-A6 bốn mắt, kiểm toán, giới hạn tần suất), ADR-003 (SQLite, cổng ghi §4.5, run bất biến, token phân tích §4.1.1), ADR-004 (IIS, HTTPS, sao lưu, `Reports:FontPath`), ADR-005 (CSP), ADR-006 (thư viện mới, PDFsharp giữ 6.2.4) |

## 0. Phạm vi

**Bản đầu (triển khai):** đánh giá đủ điều kiện in QR cho run GR&R; đề nghị và phê duyệt bốn mắt; tạo tem (bản ghi bất biến, mã ngẫu nhiên) trong cùng giao dịch với phê duyệt; **trang tem** trên web (in bằng trình duyệt) và **PDF tem** (khổ tem và A4) để in sau trên máy in bất kỳ; mở/tải tem có kiểm toán và giới hạn; in lại (tem mới); thu hồi tem và thu hồi phê duyệt; trang tra cứu `/q/{mã tem}`; kiểm toán.

**Giai đoạn sau (không triển khai ở bản đầu, Phụ lục A):** gửi lệnh ZPL qua TCP 9100; hàng đợi in (outbox `PrintJobs`), worker, trạng thái gửi `Uncertain`/`Waiting`/`Failed`; tạm dừng hàng đợi và nhật ký in ngoài CSDL; tệp `.zpl`; trang "Hàng đợi in"; tường lửa và cấu hình máy in. Bắt đầu khi có máy in thật và đủ 15 thông tin nhà máy ([OPS] §4).

**Ngoài phạm vi:** in QR cho AR&R (tắt, [CRIT] §4.1, chờ SPEC-ARR-AGREEMENT); phê duyệt kết quả không gắn với tem; in hàng loạt (nhiều tem một lần); TSPL/EPL/DPL; IPP, Print Spooler, gateway in; chữ ký số trong QR / kiểm tem không cần mạng; tra cứu ẩn danh; quản lý thiết bị và hạn hiệu chuẩn; giao diện cấu hình máy in.

## 1. Trả lời 8 câu hỏi ADR-007 §2

| # | Câu hỏi | Trả lời (bản đầu) | Nguồn |
|---|---|---|---|
| 1 | "Đạt" là gì | GR&R: hàm quyết định [CRIT] §3, §5. Mặc định chỉ `Passed` + %Tolerance < 10 % (khi có LSL/USL), thiết kế ≥ 10×2×2, run hiện hành, Study chưa lưu trữ, thuật toán `crossed-random-effects-1.1`. `C.Passed`/tolerance 10–30 % **không** in (`AllowConditional=false`). AR&R: tắt (`QR-A-NE-SPEC`). Thêm điều kiện quy trình: run có người chạy xác định (§3.8) | [CRIT] §0, §3–§5; PO-QR-01..10 |
| 2 | Tạo tem khi nào | **Chỉ sau phê duyệt bốn mắt.** Tem đầu tiên được tạo trong cùng giao dịch với sự kiện phê duyệt. Hàm quyết định đánh giá lại ở mọi bước, kể cả **mỗi lần mở hoặc tải tem** (§3.3) | ADR-002 PO-A6; [CRIT] §5.2 |
| 3 | QR chứa gì, chống giả | QR chỉ chứa **một URL HTTPS nội bộ**: `<Qr:PublicBaseUrl>/q/<mã tem>`. Mã tem 128 bit ngẫu nhiên mật mã, base32 26 ký tự. Không chứa số liệu, tên người, RunId. Chống giả bằng **tra cứu phía máy chủ**. Không dùng chữ ký số | [OPS] K5, §2.3; PO-QR-18 |
| 4 | Tra cứu | `/q/{mã}` **cần đăng nhập** (`study.read`). Trang hiện trạng thái tem đọc từ CSDL lúc quét (§6). Không có chế độ ẩn danh ở bản đầu | §6; PO-QR-17 |
| 5 | Máy in | **Bản đầu không kết nối máy in.** Người dùng in trang tem bằng trình duyệt hoặc tải PDF tem rồi in trên máy in bất kỳ (máy in văn phòng, máy in tem có driver Windows trên máy trạm). Kích thước tem cấu hình được (mặc định 50 × 30 mm). Máy in tem công nghiệp qua ZPL: giai đoạn sau | Quyết định PO 26/12/2026; Phụ lục A |
| 6 | In lại, hủy, in hàng loạt | Mở/tải lại **cùng tem**: `qr.print`, mỗi lần một sự kiện kiểm toán, ≤ 10 lần/giờ/người. **In lại** (tem mới, mã mới): `qr.print`, lý do ≥ 10 ký tự, tem cũ thành "Đã thay thế"; ≤ 10 lần/giờ/người, ≤ 3 lần/run/24 giờ. Thu hồi: chỉ `Approver` (`qr.revoke`), bắt buộc lý do. In hàng loạt: không | §3.4–§3.6; PO-QR-19, 22, 23 |
| 7 | Lỗi máy in | **Không áp dụng cho bản đầu** (ứng dụng không gửi lệnh tới máy in; in hỏng thì người dùng mở/tải lại tem, hoặc in lại có lý do). PO-QR-20, PO-QR-21 chuyển sang giai đoạn sau | Quyết định PO 26/12/2026 |
| 8 | Hạn hiệu chuẩn, dữ liệu thiết bị | Không liên quan. Tem không in hạn hiệu lực. `calibration-management-system` đã đóng băng (ADR-007 PO-Q2) | PO-QR-15 |

## 2. Vai trò và quyền

Bổ sung vào ma trận ADR-002 §4.3 (ánh xạ cố định trong mã, có test). Mọi kiểm tra ở máy chủ. Mọi POST có antiforgery. Thiếu quyền → 403 tiếng Việt, không ghi CSDL nghiệp vụ (chỉ `Access.Denied` như hiện nay).

| Mã quyền | Thao tác | Admin | MsaEngineer | DataEntry | Approver | Viewer |
|---|---|:-:|:-:|:-:|:-:|:-:|
| `study.read` (có sẵn) | Xem khối "Tem QR" trên trang Kết quả (trạng thái, danh sách tem, **không** hiện mã QR); trang tra cứu `/q/{mã}` | ✓ | ✓ | ✓ | ✓ | ✓ |
| `analysis.run` (có sẵn) | Đề nghị phê duyệt tem QR; rút đề nghị của chính mình | – | ✓ | – | – | – |
| `result.approve` (có sẵn) | Phê duyệt / từ chối đề nghị; ghi lý do chấp nhận có điều kiện | – | – | – | ✓ | – |
| `qr.print` (có sẵn) | Mở trang tem, tải PDF tem; in lại (tem mới) | – | ✓ | – | ✓ | – |
| `qr.revoke` (**mới**) | Thu hồi một tem; thu hồi phê duyệt (thu hồi mọi tem của lần phê duyệt đó) | – | – | – | ✓ | – |

Quy tắc bốn mắt (bắt buộc, PO-A6): người phê duyệt **khác** `ExecutedByUserId` của run **và khác** người đề nghị. Một người có cả `MsaEngineer` và `Approver` chỉ phê duyệt được run của người khác. Kiểm ở máy chủ, sau kiểm quyền.

Quyền `printqueue.read`, `printqueue.manage` của bản 1.0: **giai đoạn sau** (Phụ lục A).

## 3. Luồng nghiệp vụ

### 3.1 Tổng quan

```text
Phân tích (run hiện hành)
  └─► [MsaEngineer] Đề nghị phê duyệt tem QR ── đánh giá #1 ──► Không đạt: báo lý do, không ghi
        └─► [Approver ≠ người chạy ≠ người đề nghị] Phê duyệt ── đánh giá #2 ──► Không đạt: từ chối thao tác
              │      hoặc Từ chối (lý do) ──► có thể đề nghị lại
              └─► (cùng giao dịch) Bản ghi quyết định + Sự kiện phê duyệt + Tem (mã ngẫu nhiên, bản chụp nội dung) + Kiểm toán
                    └─► [qr.print] Mở trang tem / Tải PDF tem ── đánh giá #3 (mỗi lần) ──► in bằng trình duyệt / lưu PDF, in sau
  Bất kỳ lúc nào: [qr.print] In lại (tem mới, đánh giá lại, lý do) · [qr.revoke] Thu hồi tem / thu hồi phê duyệt
  Quét QR ──► /q/{mã} (đăng nhập) ──► trạng thái tem đọc từ CSDL
```

### 3.2 Trạng thái phê duyệt của một run

| Từ | Sự kiện | Tới | Ai | Điều kiện |
|---|---|---|---|---|
| (chưa có) / Từ chối / Đã rút / Đã thu hồi | Đề nghị | Chờ phê duyệt | `analysis.run` | Đánh giá = `Eligible` hoặc `RequiresConditionalApproval`; run có người chạy (§3.8) |
| Chờ phê duyệt | Rút đề nghị | Đã rút | Người đề nghị | |
| Chờ phê duyệt | Từ chối | Từ chối | `result.approve`, bốn mắt | Lý do ≥ 10 ký tự |
| Chờ phê duyệt | Phê duyệt | Đã phê duyệt | `result.approve`, bốn mắt | Đánh giá lại = `Eligible`; hoặc `RequiresConditionalApproval` **kèm** lý do chấp nhận có điều kiện ≥ 20 ký tự |
| Đã phê duyệt | Thu hồi phê duyệt | Đã thu hồi | `qr.revoke` | Lý do ≥ 10 ký tự. Mọi tem của lần phê duyệt này thành "Đã thu hồi" |

- Mọi sự kiện là dòng **chỉ thêm**. Trạng thái hiện tại = sự kiện cuối của run. Không sửa, không xóa.
- Phê duyệt, tạo tem, mở tem **không** ghi vào `AnalysisStudies` hay bảng run: `ConcurrencyToken`, token phân tích, `Status`, `DatasetVersion` không đổi ([CRIT] I-8; ADR-003 §4.1.1).
- Run thành lịch sử khi đang "Chờ phê duyệt": phê duyệt bị từ chối với `QR-C-HISTORICAL`. Muốn có tem thì phân tích lại (run mới) và đề nghị lại.
- Bất biến: **mỗi run có tối đa một tem hiệu lực** (chưa thay thế, chưa thu hồi) tại một thời điểm.
- **Cách đếm độ dài lý do** (QS-44-1, chấp nhận 27/12/2026; áp cho cả mức 10 và mức 20): bỏ khoảng trắng đầu và cuối; chữ có dấu tổ hợp tính một ký tự; ký tự vô hình không được tính; nhiều khoảng trắng liền nhau tính là **một** ký tự. Độ dài tối đa là 500 ký tự.

### 3.3 Đánh giá lại ở mỗi bước

Hàm quyết định ([CRIT] §1, §3, §5) chạy lại ở: đề nghị, phê duyệt, **mỗi lần mở trang tem hoặc tải PDF tem**, in lại. (Đây là bước tương ứng với "tạo lệnh in và ngay trước khi gửi tới máy in" của [CRIT] §5.2 ở chế độ web.) Kết quả không còn cho phép thì **từ chối bước đó**, không trả nội dung tem, hiện lý do (mã quy tắc + câu tiếng Việt).

"Cho phép" ở các bước sau phê duyệt: `Eligible`; hoặc `RequiresConditionalApproval` **và** lần phê duyệt đang hiệu lực có lý do chấp nhận có điều kiện. Các bước sau phê duyệt còn kiểm: phê duyệt chưa bị thu hồi; tem chưa bị thu hồi; tem chưa bị thay thế (chỉ mở/tải được tem hiệu lực).

Mã quy tắc quy trình khi mở/tải tem (TASK-045; hằng số trong `QrRuleCodes`, chấp nhận 27/12/2026):

| Mã | Khi nào | Câu hiển thị |
|---|---|---|
| `QR-P-LABEL-REVOKED` | Tem đã bị thu hồi (riêng, hoặc do thu hồi phê duyệt) | "Tem đã bị thu hồi." |
| `QR-P-LABEL-SUPERSEDED` | Đã có tem in lại thay tem này | "Tem đã được thay thế bằng tem in lại; chỉ mở được tem đang hiệu lực." |
| `QR-P-APPROVAL-REVOKED` | Sự kiện phê duyệt cuối của run không còn là lần phê duyệt đã tạo ra tem | "Phê duyệt tạo ra tem này không còn hiệu lực." |
| `QR-P-NO-COND-REASON` | Theo cấu hình hiện hành kết quả là `RequiresConditionalApproval`, nhưng lần phê duyệt không có lý do chấp nhận có điều kiện | "Theo cấu hình hiện hành kết quả chỉ đạt có điều kiện, nhưng lần phê duyệt không có lý do chấp nhận có điều kiện." |

- Đây là quy tắc quy trình như `QR-P-NO-EXECUTOR` (§3.8): không do hàm quyết định [CRIT] trả, không vào dấu vân tay cấu hình.
- Một lần từ chối có thể nêu nhiều mã; mã `QR-P-LABEL-*` và `QR-P-APPROVAL-REVOKED` đứng trước mã của hàm quyết định. Phản hồi là HTTP 409.
- Nếu trạng thái đổi trong lúc đang mở tem (sau bước đánh giá, trước bước ghi) thì phản hồi vẫn là 409, 0 dòng, không có nội dung tem, với câu "Dữ liệu hoặc trạng thái vừa thay đổi. Hãy tải lại trang." và **không kèm mã**. Thao tác lại sẽ nhận đúng mã.

Đổi cấu hình tiêu chí sau khi đã tạo tem: tem giữ quyết định và nội dung cũ (bản chụp); mở/tải và in lại chỉ được khi còn cho phép theo cấu hình mới ([CRIT] E24).

### 3.4 Mở và tải tem (thay cho "gửi và trạng thái lệnh in" của bản 1.0)

- Ba dạng: **Trang tem** (HTML, in bằng trình duyệt, §4.3), **PDF khổ tem**, **PDF A4** (một tem đúng kích thước thật trên trang A4, §4.3).
- Thao tác là **POST có antiforgery** (không phải GET), quyền `qr.print`, theo `LabelId`. Lý do: mỗi lần mở là một sự kiện ghi CSDL và có giới hạn; GET có tác dụng phụ dễ bị trình duyệt tải trước hoặc trang khác kích hoạt.
- Mỗi lần thành công: một dòng `LabelRenderEvents` và một `AuditEvents` `Label.Render` trong **cùng giao dịch ngắn**, ghi **trước** khi trả nội dung. Tem (QR, SVG hoặc PDF) được dựng trong bộ nhớ **trước** giao dịch ghi, ngoài cổng ghi (ADR-003 §4.5.5, ADR-007 §29.2), và chỉ được trả sau khi giao dịch commit. Nhờ vậy lỗi dựng không để lại sự kiện "đã mở".
- Giới hạn: ≤ 10 lần/giờ/người (vượt → 429 tiếng Việt). Phản hồi có `Cache-Control: no-store`.
- Nội dung tem dựng từ ba cột bất biến của tem: `ContentJson` (chữ), `DisplayNumber` (số tem), `QrPayload` (URL trong QR); không đọc lại số liệu từ run để vẽ tem.
- Ứng dụng **không** biết tem đã được in ra giấy hay chưa. Mở/tải nhiều lần có thể sinh nhiều bản giấy **cùng mã**; điều này được ghi nhận (số lần mở/tải hiện trên trang tra cứu), không ngăn được bằng phần mềm. In hỏng (sai tỉ lệ, kẹt giấy): mở/tải lại cùng tem. Tem đã dán bị mất/hỏng: in lại (tem mới) để tem cũ thành "Đã thay thế".

### 3.5 In lại (tem mới)

- `qr.print`, lý do ≥ 10 ký tự, antiforgery. Đánh giá lại (§3.3). Chỉ in lại được từ tem đang hiệu lực của run.
- Tạo tem mới (mã mới, bản chụp nội dung mới theo [CRIT] §7 tại thời điểm in lại), tem trước thành "Đã thay thế" (vẫn tra cứu được, liên kết tới tem thay thế). Không sửa tem cũ: quan hệ thay thế nằm ở tem mới (`SupersedesLabelId`).
- Giới hạn: 10 lần/giờ/người (vượt → 429 tiếng Việt), 3 lần/run/24 giờ (vượt → thông báo nghiệp vụ, 0 dòng).

Làm rõ theo bản đã nghiệm thu (TASK-046; điều phối viên chấp nhận 28/12/2026 theo ủy quyền Project Owner):

- **Tem mới thuộc cùng lần phê duyệt.** Ngày phê duyệt và phần `yyyyMMdd` của số tem mới lấy theo lần phê duyệt, không theo ngày in lại.
- **Tem cũ hỏng nội dung vẫn in lại được.** Tem mới có bản chụp mới từ run, nên không cần đọc được bản chụp của tem cũ.
- **Thứ tự kiểm giới hạn:** theo run trước (HTTP 409, câu báo nêu thời điểm UTC in lại được tiếp), rồi mới theo người (HTTP 429 kèm `Retry-After`). Cả hai đếm số tem in lại đã tạo, trong giao dịch ghi. Khi hết lượt, tem hiện tại vẫn mở và tải được.
- **Lý do in lại** chỉ lưu ở nhật ký kiểm toán (`Label.Reprint`); bảng `Labels` không có cột này. Chỉ người có `audit.read` xem được.

### 3.6 Thu hồi

- Thu hồi tem: tem đó thành "Đã thu hồi"; không mở/tải được nữa.
- Thu hồi phê duyệt: thu hồi mọi tem của lần phê duyệt đó trong cùng giao dịch. Sau đó có thể đề nghị và phê duyệt lại (bốn mắt lại) nếu run còn hiện hành.
- Thu hồi không xóa gì. Quy trình gỡ tem vật lý do nhà máy quy định (PO-QR-08: chỉ báo trên trang tra cứu).

Làm rõ theo bản đã nghiệm thu (TASK-046; điều phối viên chấp nhận 28/12/2026 theo ủy quyền Project Owner):

- **Luôn thu hồi được**, kể cả khi Study đã lưu trữ, run đã thành lịch sử hoặc tem đã bị thay thế. Thu hồi không đánh giá lại tiêu chí.
- **Lý do** của cả hai kiểu thu hồi dùng ngưỡng `Qr:Approval:ReasonMinLength`, không dùng ngưỡng của in lại.
- **Thu hồi tem hiệu lực duy nhất** thì không in lại được nữa, vì in lại cần một tem đang hiệu lực. Muốn có tem mới, Người phê duyệt thu hồi phê duyệt, rồi đề nghị và phê duyệt lại. Khối "Tem QR" nêu cách này.
- **Thu hồi một tem vừa bị in lại thay thế** (trang mở từ trước đó): từ chối bằng HTTP 409 và yêu cầu tải lại trang, để người dùng thấy tem mới trước khi quyết định.
- **Thu hồi phê duyệt** đọc danh sách tem trong giao dịch ghi, nên gồm cả tem vừa in lại. Nhật ký có một sự kiện `Qr.ApprovalRevoke` kèm danh sách tem, không có `Label.Revoke` cho từng tem.

### 3.7 Khôi phục CSDL (thay cho "tạm dừng hàng đợi" của bản 1.0)

- Bản đầu không có hàng đợi, nên không có rủi ro "gửi lại lệnh cũ" sau khôi phục.
- Rủi ro còn lại: tem tạo sau thời điểm sao lưu mất bản ghi → quét ra "Không tìm thấy tem". Mã ngẫu nhiên bảo đảm không bị cấp lại cho tem khác ([OPS] Q2).
- Giảm thiểu: mỗi lần tạo tem và mở/tải tem ghi một dòng log có cấu trúc (Serilog, thư mục log ngoài CSDL, ADR-004 §4.5): `LabelId`, số tem, mã tem, `RunId`, mã Study, thời điểm. Sau khôi phục, người vận hành đối chiếu log với CSDL để lập danh sách tem bị mất bản ghi; Approver quyết in lại (cho run còn hiện hành sau khôi phục) và gỡ tem cũ. Ghi vào `backup-restore.md` §5 (security-devops, TASK-047).

### 3.8 Run không xác định được người chạy (Q9)

- Run tạo trước TASK-035 có `ExecutedByUserId = null`, nên không kiểm được "người phê duyệt ≠ người chạy". Phân tích lại cùng snapshot và thuật toán trả về chính run cũ (chống trùng, ADR-003 §2 mục 2).
- Khi `Qr:Criteria:RequireExecutor = true` (mặc định), đề nghị/phê duyệt run như vậy bị từ chối với mã `QR-P-NO-EXECUTOR`: "Lần phân tích này được tạo trước khi có đăng nhập nên không xác định được người chạy; không thể phê duyệt bốn mắt để tạo tem QR." Không đổi cơ chế chống trùng, không sửa run, không backfill.
- Đường thoát: đổi dữ liệu phân tích sẽ tạo run mới có người chạy. Phương án "nhận trách nhiệm run" (ADR-007 §15.4 N1): không làm (PO-QR-09 giữ mặc định).
- Mã `QR-P-*` là quy tắc **quy trình** (Infrastructure), không phải quy tắc thống kê của [CRIT]. Người bấm phân tích lại và được trả run cũ (`Analysis.ReuseRun`) **không** thành người chạy.

## 4. Tem, QR, mã tem

### 4.1 QR và mã tem

- Nội dung QR: `<Qr:PublicBaseUrl>/q/<mã tem>`. `Qr:PublicBaseUrl` là `https://` + tên có trong `AllowedHosts`, lấy từ cấu hình, **không** từ header `Host`. Tên DNS cố định cho QR **chờ nhà máy** ([OPS] §4 mục 11, PO-T2 ADR-004); trước khi có tên đó chỉ dùng trên staging/thử. Đề xuất viết hoa toàn bộ URL để QR dùng chế độ alphanumeric (QR nhỏ hơn); route `/q/` không phân biệt hoa thường.
- Mã tem: 128 bit từ `RandomNumberGenerator`, base32 RFC 4648 chữ hoa không đệm, 26 ký tự `[A-Z2-7]`. Duy nhất trong CSDL. Không dùng RunId, khóa tự tăng, số thứ tự ([OPS] Q2).
- Ma trận QR do **máy chủ** sinh bằng `Net.Codecrete.QrCodeGenerator` (PO-QR-25 đã duyệt), mức sửa lỗi M, vùng trống 4 module. Trang tem: SVG do máy chủ sinh, đặt trong HTML chỉ bằng thuộc tính trình bày (không thuộc tính `style`, không script). PDF: module vẽ dạng hình chữ nhật vector bằng PDFsharp 6.2.4. Không sinh QR trong trình duyệt, không dùng dịch vụ QR trực tuyến, không lưu ảnh QR.

### 4.2 Chữ trên tem (mặc định, PO-QR-13)

| Trường | Mặc định | Ghi chú |
|---|---|---|
| Tiêu đề | `MSA GR&R` | |
| Kết luận | `ĐẠT` / `ĐẠT CÓ ĐIỀU KIỆN` | Tiếng Việt có dấu ở trang tem và PDF (phông `Reports:FontPath` cho PDF). Lý do của mặc định ASCII ở bản 1.0 là phông trên máy in ZPL; lý do này không có ở chế độ web/PDF. ASCII giữ cho giai đoạn sau |
| Mã Study | Cắt ≤ 20 ký tự trên tem (đủ trên trang tra cứu) | Razor mã hóa HTML; PDF in chuỗi thuần |
| Số tem đọc bằng mắt | `QR-yyyyMMdd-nnnn` | Lưu ở cột `DisplayNumber`. `yyyyMMdd` là ngày phê duyệt, giờ địa phương máy chủ. Không dùng làm khóa tra cứu, không giả định duy nhất sau khôi phục ([OPS] Q3) |
| Run | 8 ký tự đầu của RunId | [CRIT] §7 |
| Ngày phân tích | `dd/MM/yyyy` | [CRIT] §7 "ngày chạy". Giờ địa phương máy chủ, có nhãn múi giờ (OBS-5) |
| Ngày phê duyệt | `dd/MM/yyyy` | Giờ địa phương máy chủ, có nhãn múi giờ (OBS-5) |
| Chỉ số GR&R | %GRR (`P4`), ndc (số nguyên), %Tolerance Total GR&R (`P4` hoặc `N/A`) | [CRIT] §7. Bỏ được bằng `Qr:Label:IncludeMetrics=false` nếu tem quá nhỏ |
| QR | §4.1 | Cạnh QR mặc định = chiều cao tem − 2 × lề |
| Tên người | **Không in** | PO-QR-14 |
| Hạn hiệu lực | **Không in** | PO-QR-15 |

Chữ trên tem là bản chụp tại lúc tạo tem, lưu cùng tem và bất biến: số tem ở cột `DisplayNumber`, các chữ còn lại ở `ContentJson`. Tem không bao giờ "đổi nội dung"; in lại tạo tem mới. Định dạng số theo vi-VN, không đặt quy tắc làm tròn mới ([CRIT] §7).

**Múi giờ (OBS-5, điều phối viên chấp nhận 27/12/2026 theo ủy quyền Project Owner):** Ngày phân tích và Ngày phê duyệt cùng dùng giờ địa phương của máy chủ và có nhãn múi giờ (ví dụ `UTC+7`), trên tem cũng như trên trang tra cứu. Trang tra cứu hiện hai ngày này trùng chữ trên tem. Các thời điểm khác giữ UTC, có nhãn "UTC". Trên tem, nhãn là một dòng riêng, ví dụ `Giờ UTC+7`. Nếu hai ngày có độ lệch múi giờ khác nhau (giờ mùa hè), nhãn ghi cả hai, ngày phân tích trước: `UTC+1 / UTC+2`. Thiết kế: ADR-007 §30.4.

### 4.3 Trang tem và PDF tem

| Dạng | Mô tả |
|---|---|
| Trang tem (HTML) | Trang riêng, chỉ có tem và thanh công cụ (ẩn khi in): nút "In tem" (gọi `window.print()` từ tệp JS tĩnh `wwwroot/js/pages/…`), nút "Tải PDF khổ tem", "Tải PDF A4", và cảnh báo "Khi in: chọn tỉ lệ 100 % (không 'Vừa trang'), tắt đầu trang và chân trang của trình duyệt". Khổ giấy in qua CSS `@page { size: <rộng>mm <cao>mm; margin: 0 }` |
| PDF khổ tem | Một trang đúng kích thước tem (mm), QR vector, chữ tiếng Việt đúng dấu (phông `Reports:FontPath`) |
| PDF A4 | Một trang A4, một tem đúng kích thước thật ở góc trên trái, có dấu cắt; dùng khi chỉ có máy in văn phòng (in lên giấy decal A4 rồi cắt) |

- Tạo theo yêu cầu, không lưu tệp trên đĩa máy chủ. Tên tệp tải về: `tem-<số tem>-<khổ>.pdf` (chỉ ký tự ASCII an toàn).
- **CSP chặt (ADR-005):** không script/style nội tuyến, không thuộc tính `style`, không `on*`. Kích thước `@page` cấu hình được nên không viết cứng trong tệp CSS tĩnh. Developer chọn một trong hai cách, ghi trong báo cáo: (a) stylesheet do máy chủ sinh từ cấu hình đã kiểm (chỉ số, định dạng invariant), phục vụ từ cùng nguồn (`style-src 'self'`); hoặc (b) danh sách khổ cố định trong tệp CSS tĩnh và cấu hình chỉ được chọn trong danh sách. Không được nới CSP. **Đã chọn (a)** ở TASK-045 (chấp nhận 27/12/2026): `GET /labels/print.css`, xem ADR-007 §30.2.
- **Dung sai kích thước trang** (quyết định 27/12/2026): PDF tải về ≤ 0,1 mm; bản in từ trình duyệt ra PDF ≤ 0,3 mm. Lý do tách: trình duyệt làm tròn khổ giấy theo điểm ảnh, QC đo trên Edge 159 lệch tới 0,178 mm, còn PDF tải về lệch 0,000 mm. QR giải mã đúng ở cả hai loại. Hai dung sai này nói về kích thước trang trong tệp, chưa nói về bản giấy: máy in thật NOT VERIFIED.

### 4.4 Kích thước tem

- `Qr:Label:WidthMm` (mặc định 50), `Qr:Label:HeightMm` (mặc định 30), `Qr:Label:MarginMm` (mặc định 2). Phạm vi cho phép: rộng 30–150 mm, cao 20–100 mm, lề 1–10 mm.
- Kiểm lúc khởi động (khi `Qr:Enabled=true`): với URL mẫu dài nhất (`Qr:PublicBaseUrl` + `/q/` + 26 ký tự), kích thước module QR = cạnh QR / (số module + 8) phải ≥ 0,5 mm; không đạt → lỗi khởi động nêu tên khóa. Ngưỡng 0,5 mm là ước lượng, **NOT VERIFIED** với máy in và thiết bị quét thật.
- Chữ nhỏ: khi khởi động, nếu chữ nhỏ nhất của tem mẫu dưới **1,2 mm** thì ghi log cảnh báo, không chặn. Ngưỡng 1,2 mm là **tạm**, chốt sau khi in thử trên máy thật (quyết định 27/12/2026). Tem mẫu dùng mã Study 15 ký tự, nên không phát hiện được mã dài toàn chữ rộng (QS-45-2, `deployment.md` §6.6).
- Kích thước tem thật của nhà máy: chờ nhà máy ([OPS] §4 mục 4). Đổi kích thước chỉ ảnh hưởng tem dựng sau đó; tem đã có dựng lại theo kích thước hiện hành (nội dung không đổi).

## 5. Màn hình (tối thiểu)

| Màn hình | Nội dung | Quyền |
|---|---|---|
| GR&R Kết quả (mở rộng) | Khối "Tem QR": kết quả đánh giá (mã quy tắc, lý do tiếng Việt), trạng thái phê duyệt, danh sách tem (số tem, trạng thái Hiệu lực/Đã thay thế/Đã thu hồi, số lần mở/tải); nút theo quyền: Đề nghị / Rút / Phê duyệt / Từ chối / Mở tem / Tải PDF / In lại / Thu hồi tem / Thu hồi phê duyệt. **Không** hiện mã QR | `study.read` để xem; nút theo §2 |
| Trang tem | §4.3 (kết quả của POST mở tem) | `qr.print` |
| Tra cứu `/q/{mã}` | §6 | `study.read` |
| Nhật ký kiểm toán (có sẵn) | Thêm các mã hành động §7 vào bộ lọc | `audit.read` |

Mọi trang mới theo CSP ADR-005, tiếng Việt, số và ngày theo vi-VN. Trang "Hàng đợi in": giai đoạn sau.

## 6. Trang tra cứu `/q/{mã}`

- Cần đăng nhập (FallbackPolicy). Chưa đăng nhập → trang đăng nhập rồi quay lại đúng URL tra cứu. Không có chế độ ẩn danh ở bản đầu (PO-QR-17); nếu cần sau này: TASK riêng.
- Mã không đúng mẫu `[A-Z2-7]{26}` (không phân biệt hoa thường) xử lý như mã không tồn tại: cùng trang "Không tìm thấy tem", cùng HTTP 404. Tra cứu mã không tồn tại ghi log có giới hạn tần suất (phát hiện dò mã; dòng log và cách đọc ở ADR-007 §29.5, `deployment.md` §6.6), không ghi kiểm toán. Tra cứu là GET chỉ đọc, không ghi CSDL.
- Trạng thái tem, theo thứ tự ưu tiên (dòng đầu tiên khớp là kết luận; các dòng khác khớp vẫn liệt kê):

| Ưu tiên | Điều kiện | Kết luận hiển thị |
|---|---|---|
| 1 | Tem bị thu hồi (riêng hoặc do thu hồi phê duyệt) | "Đã thu hồi" + ngày + lý do |
| 2 | Có tem thay thế | "Đã thay thế bởi tem …" (liên kết) |
| 3 | Study đã lưu trữ | "Nghiên cứu đã lưu trữ" ([CRIT] I-5) |
| 4 | Run là lịch sử | "Kết quả lịch sử: dữ liệu của nghiên cứu đã thay đổi sau lần phân tích này. Nhãn không còn hiệu lực cho in mới." ([CRIT] I-3) |
| 5 | Không đọc được đủ dữ liệu của tem (điều kiện ở dưới) | "Không xác nhận được tem" + "Không đọc được đầy đủ dữ liệu của lần phân tích hoặc nội dung đã in. Báo quản trị kiểm tra." |
| 6 | Còn lại | "Hợp lệ" |

- **Ghi chú, không phải kết luận:** tem có 0 dòng `LabelRenderEvents` thì trang thêm câu "Tem này chưa từng được mở để in.", với mọi kết luận ở trên.
- **Điều kiện của "Không xác nhận được tem"** (TASK-046; điều phối viên chấp nhận 28/12/2026 theo ủy quyền Project Owner). Chỉ cần một trong bốn điều sau:
  - bản chụp `ContentJson` của tem không đọc được;
  - payload của run không đọc được hoặc thiếu các chỉ số GR&R cần hiện (cũng đúng với tem không phải GR&R);
  - thiếu sự kiện phê duyệt;
  - thiếu bản ghi quyết định.

  Trạng thái này không bao giờ che các trạng thái 1–4: tem đã thu hồi mà hỏng dữ liệu vẫn có kết luận "Đã thu hồi", và dòng này được liệt kê kèm. Tem như vậy không bao giờ được báo "Hợp lệ".
- **Thiếu hẳn Study hoặc run** (chỉ do sửa CSDL bằng công cụ ngoài): trang "Không tìm thấy tem", HTTP 404.
- **Trạng thái không đánh giá lại tiêu chí** theo cấu hình hiện hành ([CRIT] E24). Đổi `Qr:Criteria:*` vì vậy không làm tem đã tạo đổi kết luận tra cứu, nhưng vẫn có thể làm tem không mở hay in lại được (§3.3).

- Nội dung chi tiết: theo [CRIT] §7 cột "Trên trang tra cứu", đọc từ run bất biến và bản ghi quyết định; kèm danh sách tem của cùng run và **số lần mở/tải** của từng tem (lần cuối: ngày, dạng). Khi giá trị đã làm tròn trùng một ngưỡng, hiện thêm giá trị thô `G9` ([CRIT] E7).
- Trang tra cứu không hiện mã QR và không có nút mở tem (người có `qr.print` dùng trang Kết quả).
- Không bao giờ dùng dữ liệu trong QR hay chữ trên tem để quyết định trạng thái.

## 7. Kiểm toán

Bảng `AuditEvents` hiện có (chỉ thêm, ADR-002 §4.6). Sự kiện ghi **trong cùng giao dịch** với thao tác.

| Mã hành động | Khi |
|---|---|
| `Qr.ApprovalRequest`, `Qr.ApprovalWithdraw`, `Qr.Approve`, `Qr.Reject`, `Qr.ApprovalRevoke` | §3.2 |
| `Label.Create` | Tạo tem (cùng giao dịch với `Qr.Approve` hoặc `Label.Reprint`) |
| `Label.Render` | Mỗi lần mở trang tem / tải PDF (Details: dạng `Page`/`PdfLabel`/`PdfA4`) |
| `Label.Reprint` | §3.5 |
| `Label.Revoke` | Thu hồi một tem (§3.6). Thu hồi phê duyệt chỉ ghi `Qr.ApprovalRevoke`, kèm danh sách tem |
| `Access.Denied` (có sẵn) | Thiếu quyền, vi phạm bốn mắt |

`Details` ghi: `LabelId`, số tem, mã quy tắc, lý do người dùng nhập, dạng tem. **Không** ghi giá trị đo, nội dung HTML/PDF, mật khẩu. Mã tem (đã in công khai trong QR) chỉ ghi ở `Label.Create`. Tra cứu thành công không ghi kiểm toán. Thao tác bị từ chối vì không đủ điều kiện không ghi dòng (chỉ log).

## 8. Cấu hình

| Khóa | Mặc định | Ràng buộc |
|---|---|---|
| `Qr:Enabled` | `false` | `false`: ẩn và chặn ở máy chủ mọi handler đề nghị/phê duyệt/mở tem/in lại/thu hồi (404); tra cứu tem đã có vẫn chạy |
| `Qr:PublicBaseUrl` | (trống) | Bắt buộc khi `Qr:Enabled=true`: `https://` + tên có trong `AllowedHosts`, không đường dẫn con. `AllowedHosts` luôn phải có mục tên máy chủ **không cổng**; cổng khác 443 cần **thêm** mục `tên:cổng` làm dấu xác nhận (BUG-081, quyết định 27/12/2026; ADR-007 §31) |
| `Qr:Criteria:Grr:*`, `Qr:Criteria:Arr:*` | Đúng tên và mặc định [CRIT] §3.3, §4.4 | |
| `Qr:Criteria:RequireExecutor` | `true` | §3.8; quy tắc quy trình, không thuộc dấu vân tay [CRIT] §5.3 |
| `Qr:Approval:ReasonMinLength`, `Qr:Approval:ConditionalReasonMinLength` | `10`, `20` | Số nguyên 1–500. `ReasonMinLength` dùng cho cả từ chối, thu hồi tem và thu hồi phê duyệt |
| `Qr:Reprint:ReasonMinLength` | `10` | Lý do in lại (PO-QR-22). Số nguyên 1–500 (500 là độ dài tối đa của lý do) |
| `Qr:Reprint:MaxPerUserPerHour` | `10` | PO-QR-22. Số nguyên 1–1000 |
| `Qr:Reprint:MaxPerRunPerDay` | `3` | PO-QR-22. Số nguyên 1–1000; tính trong 24 giờ gần nhất, không theo ngày lịch |
| `Qr:Label:RenderMaxPerUserPerHour` | `10` | §3.4. Số nguyên 1–1000 |
| `Qr:Label:WidthMm`, `HeightMm`, `MarginMm` | `50`, `30`, `2` | §4.4. Dấu thập phân là dấu chấm, tối đa 2 chữ số lẻ |
| `Qr:Label:IncludeMetrics` | `true` | §4.2 |

- Giá trị sai → lỗi khởi động nêu tên khóa và quy tắc, không in giá trị (như `Analysis:*`, ADR-004 §4.7).
- Khóa lạ hoặc viết sai tên dưới `Qr:`, ở mọi độ sâu, cũng làm ứng dụng không khởi động (QS-45-1). Khóa lạ dưới một nhóm lạ (`Qr:Zzz:A:B`) cũng được nêu đủ tên (QS-46-2, đã sửa ở DEV-FIX-085).
- `Qr:Approval:*`, `Qr:Reprint:*`, `Qr:Criteria:*` được kiểm cả khi `Qr:Enabled=false`. Giá trị của `Qr:PublicBaseUrl` và toàn bộ `Qr:Label:*` (gồm khóa lạ) chỉ được kiểm khi `Qr:Enabled=true`.
- Khóa `Printing:*` của bản 1.0 ([OPS] §3.4): giai đoạn sau, **không** thêm ở bản đầu. `Printing:Lookup:BaseUrl` đổi thành `Qr:PublicBaseUrl` (giai đoạn sau dùng chung khóa này).

## 9. Tiêu chí chấp nhận (AC)

Mỗi AC ghi TASK (ADR-007 §33). Mọi TASK còn phải đạt quy tắc chung CLAUDE.md (Release 0 lỗi 0 cảnh báo, hồi quy PASS ×2 + lượt cổng ghi tắt, 0 SKIP, số test thật, NOT VERIFIED ghi rõ).

Cột "v1.1": **Giữ** (như bản 1.0), **Sửa** (nội dung đã đổi theo chế độ web/PDF), **Mới**, **Giai đoạn sau** (không kiểm ở bản đầu; nội dung bản 1.0 giữ ở Phụ lục A).

### 9.1 Hàm quyết định (TASK-043)

| AC | v1.1 | Tiêu chí |
|---|---|---|
| AC-QR-01 | Giữ | `QrEligibilityService` (Core) cho đúng kết quả **và** đúng tập mã quy tắc cho mọi ca của [CRIT] §9.3 và §9.4 (gồm U-G1..U-G7, U-T1..U-T3, U-K1, S-1..S-7), ở cấu hình mặc định và `AllowConditional = true`. Dữ liệu đầu vào từ fixture `Report_progress_QC\Statistical_Validation\QR-PASS-CRITERIA\` |
| AC-QR-02 | Giữ | Quyết định chỉ dùng giá trị thô của payload run; đột biến "so sánh giá trị đã làm tròn" bị test bắt (E7: 0,09999996 → Eligible; 0,30000004 → NotEligible) |
| AC-QR-03 | Giữ | Dấu vân tay cấu hình: JSON chuẩn hóa (khóa sắp xếp, số invariant) → SHA-256; đổi bất kỳ tham số nào thì đổi; cùng cấu hình thì trùng byte giữa hai lần chạy và hai tiến trình |
| AC-QR-04 | Giữ | Core không tham chiếu Infrastructure/Web/EF; hàm không ghi gì; cùng đầu vào cho cùng đầu ra (I-6) |
| AC-QR-05 | Giữ | Cấu hình `Qr:Criteria:*` sai → lỗi khởi động nêu tên khóa; mặc định đúng [CRIT] §3.3/§4.4; `Arr.Enabled=false` → mọi run AR&R `NotEvaluated` `QR-A-NE-SPEC` |

### 9.2 Lược đồ, phê duyệt, tạo tem (TASK-044)

| AC | v1.1 | Tiêu chí |
|---|---|---|
| AC-QR-06 | Giữ | Đề nghị với run không cho phép (Failed, NotEvaluated, lịch sử, lưu trữ, thuật toán 1.0, AR&R, `QR-P-NO-EXECUTOR`) → thông báo tiếng Việt kèm mã quy tắc, **0 dòng** mới ở mọi bảng (kể cả `AuditEvents` loại `Success`) |
| AC-QR-07 | Sửa | Bốn mắt: người phê duyệt = người chạy, hoặc = người đề nghị → từ chối, 0 dòng nghiệp vụ, 1 `Access.Denied`. Ma trận vai trò × handler mới của §2 (bản 1.1, không có `printqueue.*`) có test cho mọi ô; ô "–" trả 403, CSDL không đổi. Với `Qr:Enabled=false` mọi handler ghi trả 404, 0 dòng |
| AC-QR-08 | Sửa | Phê duyệt `Eligible` → trong **một** giao dịch: bản ghi quyết định, sự kiện phê duyệt, **tem** (mã, số tem, `ContentJson`), sự kiện kiểm toán `Qr.Approve` + `Label.Create`. Lỗi ở bất kỳ bước nào → không còn dòng nào. Bấm phê duyệt hai lần / hai người phê duyệt đồng thời → đúng 1 sự kiện phê duyệt, 1 tem. Không có bảng/lệnh in nào được tạo |
| AC-QR-09 | Giữ | `RequiresConditionalApproval` (bật `AllowConditional`): thiếu lý do hoặc < 20 ký tự → từ chối; đủ → tem ghi kết luận "ĐẠT CÓ ĐIỀU KIỆN", lý do hiện trên trang tra cứu |
| AC-QR-10 | Giữ | Dữ liệu Study đổi giữa đề nghị và phê duyệt → phê duyệt bị từ chối `QR-C-HISTORICAL`, 0 dòng; chỉ sửa mô tả Study → phê duyệt vẫn được (E15) |
| AC-QR-11 | Sửa | Sau mọi thao tác phê duyệt, tạo tem, **mở/tải tem**, in lại, thu hồi: `AnalysisStudies` và hai bảng run trùng byte trước/sau (cả rowid, `ConcurrencyToken`, token phân tích, `Status`, `DatasetVersion`) |
| AC-QR-12 | Sửa | Mã tem: 26 ký tự `[A-Z2-7]`, sinh bằng `RandomNumberGenerator`; 10.000 tem thử không trùng; trùng chỉ mục (giả lập) → thử lại một lần với mã mới; URL tra cứu của tem = `Qr:PublicBaseUrl + "/q/" + mã`; `Qr:Enabled=true` mà `Qr:PublicBaseUrl` trống, không phải `https://` hoặc không thuộc `AllowedHosts` → lỗi khởi động nêu tên khóa. *Bổ sung 27/12/2026 (BUG-081, kiểm ở TASK-045):* cổng khác 443 mà `AllowedHosts` thiếu mục tên không cổng, hoặc thiếu mục `tên:cổng` → lỗi khởi động nêu đủ các mục cần có; cấu hình được chấp nhận thì yêu cầu có `Host` của `Qr:PublicBaseUrl` không bị trả 400 (tiến trình thật) |
| AC-QR-13 | Sửa | Trigger chỉ thêm trên **mọi bảng mới của bản đầu** (ADR-007 §27–§28: 5 bảng): ma trận DML (UPDATE, DELETE, REPLACE, INSERT OR REPLACE, UPSERT, trùng rowid kể cả 0/âm, `UPDATE OR REPLACE` đổi khóa/rowid) × 4 tổ hợp `foreign_keys`/`recursive_triggers` bị chặn, các bảng khác không đổi; mọi ràng buộc duy nhất §28 (gồm "một tem đầu cho mỗi lần phê duyệt", "mỗi tem bị thay thế tối đa một lần", "thu hồi một lần") giữ khi đua; test tập tên trigger sau migrate **bằng đúng** danh sách mới |
| AC-QR-14 | Giữ | Migration chỉ tạo bảng/chỉ mục/trigger mới, không `ALTER`/`DROP`/dựng lại bảng cũ. Nâng cấp CSDL có dữ liệu từ bản nghiệm thu mới nhất lúc làm (hiện `accept/DEV-FIX-062` hoặc mới hơn): mọi bảng cũ trùng byte, `integrity_check`/`foreign_key_check` ok. Bản nghiệm thu trước chạy được trên CSDL đã migrate (đọc, phân tích, phát hành báo cáo) |
| AC-QR-15 | Giai đoạn sau | (`Printing:Mode=Disabled`, lệnh `Held`, "Phát hành") |
| AC-QR-17 | Sửa | Mỗi thao tác thành công tạo đúng các sự kiện kiểm toán ở §7; `Details` không chứa giá trị đo, nội dung HTML/PDF, mật khẩu. (TASK-044 kiểm phần phê duyệt/tạo tem; TASK-045 `Label.Render`; TASK-046 phần còn lại) |
| AC-QR-22 | Sửa | **Không dựng nội dung khi giữ cổng ghi:** hàm quyết định Core, sinh mã tem, dựng `ContentJson`, sinh QR, dựng HTML/PDF đều chạy ngoài giao dịch ghi; dây báo tĩnh và test mọi `DbContext` (ADR-003 §4.5.8) cập nhật đủ đường ghi mới và PASS; lượt hồi quy cổng tắt PASS. (TASK-044 cho phê duyệt; TASK-045 cho mở/tải tem; TASK-046 cho in lại/thu hồi) |

### 9.3 Trang tem, PDF, QR (TASK-045)

| AC | v1.1 | Tiêu chí |
|---|---|---|
| AC-QR-39 | Mới | Trang tem: bố cục và trường đúng §4.2 (số tem từ `DisplayNumber`, chữ còn lại từ `ContentJson`; hai ngày có nhãn múi giờ), kích thước theo `Qr:Label:*` qua `@page` (§4.3); nút In gọi `window.print()` từ tệp JS tĩnh; cảnh báo tỉ lệ 100 %; thanh công cụ ẩn khi in; phản hồi `Cache-Control: no-store`; test quét HTML: 0 script/style nội tuyến, 0 thuộc tính `style`/`on*`; E2E Edge: 0 vi phạm CSP, không nới CSP |
| AC-QR-40 | Mới | QR quét được: QC giải mã độc lập (công cụ trong thư mục QC) QR từ (a) SVG của trang tem, (b) PDF khổ tem, (c) PDF A4, dựng raster 300 dpi, ở khổ mặc định **và** khổ nhỏ nhất cho phép → nội dung đúng URL tra cứu của tem, không thêm ký tự |
| AC-QR-41 | Mới | Mở/tải tem: POST có antiforgery, `qr.print`; đánh giá lại (§3.3); mỗi lần thành công đúng 1 `LabelRenderEvents` + 1 `Label.Render` cùng giao dịch, ghi trước khi trả nội dung; lần thứ 11 trong giờ của cùng người → 429 tiếng Việt, 0 dòng; tem thu hồi / đã thay thế / run lịch sử / Study lưu trữ / phê duyệt thu hồi → từ chối có mã quy tắc, không trả nội dung tem, 0 dòng; GET tới đường mở tem không trả nội dung tem |
| AC-QR-42 | Mới | Cấu hình `Qr:Label:*` ngoài phạm vi §4.4 hoặc module QR < 0,5 mm với `Qr:PublicBaseUrl` hiện hành → lỗi khởi động nêu tên khóa, không in giá trị |
| AC-QR-43 | Mới | Không có I/O mạng ra ngoài trong mọi luồng tem: không mã nào của tính năng mở socket/HTTP client (test tĩnh trên mã mới); PDF và QR không ghi tệp lên đĩa máy chủ |
| AC-QR-31 | Sửa | PDF khổ tem đúng kích thước (mm, sai số ≤ 0,1 mm trong hộp trang PDF), PDF A4 có tem đúng kích thước thật và dấu cắt; QR vector; chữ tiếng Việt đúng dấu (phông `Reports:FontPath`); tên tệp ASCII an toàn; mỗi lần tải 1 `Label.Render` (dạng `PdfLabel`/`PdfA4`), chung giới hạn của AC-QR-41. *Làm rõ 27/12/2026:* dung sai 0,1 mm chỉ áp cho **PDF tải về**. Bản in từ trình duyệt có dung sai riêng **0,3 mm** (§4.3) |
| AC-QR-33 | Giữ | Thư viện `Net.Codecrete.QrCodeGenerator` có trong `Directory.Packages.props` + lock file, chỉ Web tham chiếu, `dotnet list package --vulnerable --include-transitive` = 0, giấy phép MIT xác nhận trong nuspec của đúng phiên bản; PDFsharp vẫn 6.2.4 |
| AC-QR-23 | Sửa | Đánh giá lại ngay trước khi trả tem: run thành lịch sử, Study lưu trữ, phê duyệt/tem bị thu hồi, cấu hình đổi làm kết quả không còn cho phép → từ chối với mã quy tắc, **0 byte** nội dung tem (kiểm cả ba dạng). (Phần in lại kiểm ở TASK-046) |

### 9.4 Tra cứu, in lại, thu hồi, E2E (TASK-046)

**Đã kiểm, đạt cả 5 AC dưới đây** (QC-TASK-046, nghiệm thu 28/12/2026), cùng phần thuộc TASK-046 của AC-QR-07, 11, 17, 22, 23. In trên máy in thật và quét bằng thiết bị thật vẫn NOT VERIFIED (TASK-047).

| AC | v1.1 | Tiêu chí |
|---|---|---|
| AC-QR-16 | Sửa | Trang tra cứu: ẩn danh → đăng nhập → quay lại đúng tem; đủ 6 dòng trạng thái §6 (mỗi dòng một ca) và ghi chú "chưa từng được mở để in" theo `LabelRenderEvents`; số lần mở/tải đúng; Ngày phân tích và Ngày phê duyệt trùng chữ trên tem, có nhãn múi giờ (§4.2); mã sai mẫu và mã không tồn tại cho cùng trang 404; hiện `G9` theo E7; tra cứu không ghi CSDL; 0 vi phạm CSP; không đọc dữ liệu từ QR |
| AC-QR-18 | Sửa | Thu hồi tem / thu hồi phê duyệt (`qr.revoke`, lý do): tem không mở/tải được nữa; tra cứu hiện "Đã thu hồi"; thu hồi phê duyệt thu hồi mọi tem của lần đó trong một giao dịch; đề nghị lại sau thu hồi phê duyệt được, bốn mắt lại; thu hồi hai lần đồng thời → 1 dòng |
| AC-QR-29 | Sửa | In lại: thiếu lý do/lý do ngắn → từ chối; đủ → tem mới mã mới, tem cũ "Đã thay thế", trong cùng giao dịch; chỉ in lại được từ tem hiệu lực; hai lần in lại đồng thời cùng tem → 1 tem mới; 11 lần/giờ/người → lần 11 nhận 429 tiếng Việt; lần 4 trong 24 giờ của một run → thông báo nghiệp vụ, 0 dòng; sau mọi chuỗi thao tác mỗi run có tối đa một tem hiệu lực |
| AC-QR-32 | Sửa | Khối "Tem QR" trên trang Kết quả hiện đúng trạng thái phê duyệt, danh sách tem, trạng thái tem, số lần mở/tải, lý do tiếng Việt; không hiện mã QR; nút chỉ hiện theo quyền (máy chủ vẫn kiểm) |
| AC-QR-34 | Sửa | E2E Edge (bộ QC mở rộng), không cần máy in: đề nghị → phê duyệt (người khác) → mở trang tem → "In" ra PDF bằng trình duyệt (Microsoft Print to PDF hoặc "Lưu dưới dạng PDF") → tải PDF khổ tem và A4 → tra cứu → in lại → thu hồi; 0 vi phạm CSP. QR trên PDF do trình duyệt in ra quét được theo cách AC-QR-40 |

### 9.5 Môi trường thật (TASK-047, security-devops + qc-tester)

| AC | v1.1 | Tiêu chí |
|---|---|---|
| AC-QR-35 | Sửa | Trên staging (TASK-033) với tên DNS và chứng chỉ thật: in trang tem và PDF (khổ tem, A4) trên máy in có sẵn (văn phòng hoặc máy in tem có driver trên máy trạm); quét QR bằng thiết bị của xưởng → trang tra cứu qua HTTPS, chứng chỉ được tin. Mỗi dòng ghi kết quả thật hoặc **NOT VERIFIED** (không có máy in/thiết bị). Không chặn nghiệm thu phần mềm TASK-043..046 |
| AC-QR-38 | Sửa | Diễn tập khôi phục: tạo tem sau thời điểm sao lưu → khôi phục → tra cứu tem đó ra "Không tìm thấy tem"; đối chiếu log (§3.7) lập được danh sách tem mất bản ghi; quy trình ghi trong `backup-restore.md` §5; biên bản |

### 9.6 Giai đoạn sau (in trực tiếp; không kiểm ở bản đầu)

AC-QR-15, AC-QR-19, AC-QR-20, AC-QR-21, AC-QR-24, AC-QR-25, AC-QR-26, AC-QR-27, AC-QR-28, AC-QR-30, AC-QR-36, AC-QR-37: nội dung bản 1.0 ở Phụ lục A.2. Khi mở giai đoạn sau, rà lại từng AC theo máy in thật và đánh số tiếp.

### 9.7 Bảng tổng hợp

| Trạng thái | AC |
|---|---|
| Giữ (10) | 01, 02, 03, 04, 05, 06, 09, 10, 14, 33 |
| Sửa (16) | 07, 08, 11, 12, 13, 16, 17, 18, 22, 23, 29, 31, 32, 34, 35, 38 |
| Mới (5) | 39, 40, 41, 42, 43 |
| Giai đoạn sau (12) | 15, 19, 20, 21, 24, 25, 26, 27, 28, 30, 36, 37 |

Tổng: 38 AC của bản 1.0 (10 + 16 + 12) và 5 AC mới; bản đầu kiểm 31 AC.

## 10. Câu trả lời của Project Owner (26/12/2026)

Nguồn chung: dòng "Project Owner quyết định trực tiếp về TASK-038" ngày 26/12/2026, `TASK-027_Quyet_dinh_Project_Owner.md`. Quyết định (3) "Giữ toàn bộ mặc định PO-QR-01..24".

### 10.1 Tiêu chí "đạt" ([CRIT] §10)

| # | Câu hỏi | Trả lời của Project Owner |
|---|---|---|
| PO-QR-01 (Q1) | In `C.Passed`/Marginal có điều kiện? | **Không** (`AllowConditional=false`) |
| PO-QR-02 (Q2) | Cổng %Tolerance khi có LSL/USL (> 30 % chặn, 10–30 % có điều kiện)? | **Có** |
| PO-QR-03 (Q3) | Bắt buộc LSL/USL để in? | **Không**, tem ghi "%Tolerance: N/A" |
| PO-QR-04 (Q4) | QR AR&R chỉ sau SPEC-ARR-AGREEMENT duyệt và kiểm chứng độc lập? | **Có**; AR&R tắt. Giao msa-statistician soạn SPEC-ARR-AGREEMENT khi Project Owner mở việc |
| PO-QR-05 (Q5) | AR&R tối thiểu 10 mẫu, cảnh báo < 50? | **10** |
| PO-QR-06 (Q6) | Hai cổng Kappa > 0,75? | **Có** |
| PO-QR-07 (Q7) | Dùng cận dưới CI 95 %? | **Không** |
| PO-QR-08 (Q8) | Tem đã dán mà run thành lịch sử? | **Chỉ báo trên trang tra cứu**; quy trình gỡ tem do nhà máy |
| PO-QR-09 (Q9) | Run không có người chạy? | **Không tạo tem** (§3.8); không làm phương án nhận trách nhiệm |
| PO-QR-10 (Q10) | GR&R tối thiểu 10 × 2 × 2? | **Có** |
| PO-QR-11 (OBS-2) | Thống nhất định dạng AR&R `P4`/`F4`? | **Chưa đổi** |
| PO-QR-12 (OBS-3) | Effectiveness và tên AIAG trên trang AR&R? | **Làm cùng TASK QR AR&R sau này** |

### 10.2 Luồng, tem, tra cứu

| # | Câu hỏi | Trả lời của Project Owner |
|---|---|---|
| PO-QR-13 | Danh sách và bố cục chữ trên tem; logo; tiếng Việt có dấu | **Theo §4.2, không logo.** Mặc định bản 1.0 là ASCII vì phông máy in ZPL; ở chế độ web/PDF dùng tiếng Việt có dấu (§4.2). Điều phối viên xác nhận khi ghi duyệt |
| PO-QR-14 | In tên người trên tem? | **Không** |
| PO-QR-15 | Tem có "Hiệu lực đến"? | **Không** |
| PO-QR-16 | Tem dán lên thiết bị nào (trường "Mã thiết bị đo")? | **Dùng Mã Study**, không thêm trường |
| PO-QR-17 | Tra cứu ẩn danh trong LAN? | **Không**, cần đăng nhập |
| PO-QR-18 | Kiểm tem không cần mạng (chữ ký số)? | **Không** |
| PO-QR-19 | In hàng loạt? | **Không** |
| PO-QR-20 | Ai nhận báo khi máy in lỗi? | **Không áp dụng cho bản đầu**; giai đoạn sau |
| PO-QR-21 | Hạn chờ hàng đợi 60 phút? | **Không áp dụng cho bản đầu**; giai đoạn sau |
| PO-QR-22 | Giới hạn in lại 10/giờ/người, 3/run/24 giờ; lý do ≥ 10; lý do có điều kiện ≥ 20 | **Như trên**. Áp thêm cho mở/tải tem: ≤ 10 lần/giờ/người (mặc định giới hạn tải tệp tem của bản 1.0 §4.3) |
| PO-QR-23 | Thu hồi chỉ Approver (`qr.revoke`)? Phê duyệt lại sau thu hồi? | **Có; có** |
| PO-QR-24 | Phê duyệt kết quả không gắn với tem? | **Không** ở bản đầu |
| PO-QR-25 | Thư viện QR `Net.Codecrete.QrCodeGenerator` (MIT)? | **Duyệt.** Dùng cho cả SVG trang tem và PDF |

### 10.3 Câu hỏi của ADR-007 §25

| # | Câu hỏi | Trạng thái |
|---|---|---|
| PO-QR-26 | Lược đồ và một migration | Rút gọn còn 5 bảng, migration `AddQrLabels` (ADR-007 §27). Khuyến nghị "Có"; Project Owner chưa trả lời riêng, điều phối viên xác nhận khi ghi duyệt |
| PO-QR-27 | `Qr:Enabled=false` mặc định | Giữ mặc định `false` tới khi có `Qr:PublicBaseUrl` với tên DNS cố định (không còn chờ TASK-047 máy in). Khuyến nghị "Có"; như PO-QR-26 |
| PO-QR-28 | Nhật ký in ngoài CSDL và tự tạm dừng | **Giai đoạn sau** (không có hàng đợi ở bản đầu); bản đầu chỉ cần log có cấu trúc §3.7 |

### 10.4 Thông tin cần nhà máy

- **Trước khi dùng thật bản đầu:** chỉ cần **tên DNS cố định** cho `Qr:PublicBaseUrl` (mục 11 của [OPS] §4, trùng PO-T2 ADR-004), kèm chứng chỉ CA nội bộ mà thiết bị quét tin được. Nên có thêm kích thước tem thật (mục 4) để đặt `Qr:Label:*`, nhưng không bắt buộc (mặc định 50 × 30 mm, A4).
- 14 mục còn lại của [OPS] §4 chỉ cần cho giai đoạn sau (in trực tiếp).

## 11. NOT VERIFIED

- In trên máy in thật (văn phòng, máy in tem có driver), tỉ lệ in của từng trình duyệt/driver, quét QR bằng thiết bị của xưởng, điện thoại tin CA nội bộ, Wi-Fi xưởng vào được máy chủ.
- Ngưỡng module QR 0,5 mm và ngưỡng cảnh báo chữ 1,2 mm (§4.4) với máy in và thiết bị quét thật.
- `@page size` trên trình duyệt khác Edge (Chrome, Firefox) và với driver máy in tem (khổ giấy tùy chỉnh).
- Toàn bộ Phụ lục A (in trực tiếp).

## 12. Phụ lục A: In trực tiếp tới máy in (giai đoạn sau, chưa triển khai)

Toàn văn bản 1.0 ở commit `35a1f26` (§1 câu 5, 7; §3.4, §3.7; §4.3 tệp `.zpl`; §5 Hàng đợi in; §9.3; §9.5). Tóm tắt để giữ định hướng:

### A.1 Thiết kế giữ lại

- ZPL qua raw TCP 9100 ([OPS] K1), mẫu tem cố định trong mã, có phiên bản, chế độ ký tự ASCII mặc định; chống chèn lệnh ([OPS] §2.4).
- Outbox `PrintJobs` trong cùng CSDL, worker `BackgroundService` trong tiến trình IIS, nhả cổng ghi trước khi gọi mạng (ADR-003 §4.5.5); gửi **nhiều nhất một lần**, `Uncertain` khi lỗi sau byte đầu ([OPS] K7); `Printing:Mode = Disabled | RawTcp | File`; địa chỉ máy in chỉ từ cấu hình ([OPS] K8); tạm dừng hàng đợi, nhật ký in ngoài CSDL và tự tạm dừng sau khôi phục ([OPS] K10).
- Một tem đã tạo ở bản đầu có thể được gửi tới máy in ở giai đoạn sau (cùng `ContentJson`, mẫu ZPL riêng). Lược đồ giai đoạn sau **chỉ thêm** bảng (`PrintJobs`, `PrintAttempts`, `PrintQueueControlEvents`), không sửa bảng của bản đầu (ADR-007 §14.5–§14.7).
- Câu hỏi PO-QR-20, PO-QR-21, PO-QR-28 và 14 thông tin nhà máy ([OPS] §4) trả lời khi mở giai đoạn này.

### A.2 AC của bản 1.0 chuyển sang giai đoạn sau (nguyên văn tóm tắt)

| AC | Nội dung (bản 1.0) |
|---|---|
| AC-QR-15 | `Printing:Mode=Disabled`: phê duyệt tạo lệnh `Held`, 0 kết nối mạng; "Phát hành" đánh giá lại rồi `Queued` |
| AC-QR-19 | ZPL trùng byte golden file 203/300 dpi; một `^XA…^XZ`, `^PQ1`, không `^JU`/`~`/lệnh mạng; chống chèn lệnh qua mã Study |
| AC-QR-20 | Máy in giả lập: `Sent`, `Waiting` đúng lịch, `Uncertain` không gửi lại, quá hạn → `Failed`, mỗi lần thử 1 `PrintAttempts` |
| AC-QR-21 | Dừng tiến trình khi `Sending` → `Uncertain` khi khởi động lại, 0 byte gửi lại |
| AC-QR-24 | Tạm dừng → 0 byte; tiếp tục → gửi theo thứ tự, lệnh quá hạn `Failed`; kiểm toán |
| AC-QR-25 | Tự tạm dừng sau khôi phục; không dương tính giả qua 3 lần khởi động |
| AC-QR-26 | Hai máy in: máy treo không làm chậm máy kia; một kết nối mỗi máy |
| AC-QR-27 | Địa chỉ máy in chỉ từ cấu hình; khóa lạ → `Failed`; loopback ở Production → lỗi khởi động |
| AC-QR-28 | `/healthz` không đổi khi máy in lỗi; Event Log Warning có giới hạn tần suất |
| AC-QR-30 | `Uncertain` → xác nhận đã in/chưa in, `qr.print`, trạng thái kết thúc không đổi được |
| AC-QR-36 | Tường lửa: máy trạm tới 9100 bị chặn, máy chủ tới được |
| AC-QR-37 | IIS recycle: worker chạy lại ≤ 1 phút (`preloadEnabled`) |

AC-QR-22 (cổng ghi) và AC-QR-23 (đánh giá lại) ở giai đoạn sau được mở rộng thêm cho worker và bước gửi.

## 13. Lịch sử phiên bản

| Phiên bản | Ngày | Người | Nội dung |
|---|---|---|---|
| 1.0 | 26/12/2026 | solution-architect | Bản đề xuất đầu tiên (TASK-038 bước 2), commit `35a1f26` |
| 1.1 | 26/12/2026 | solution-architect | Theo quyết định Project Owner 26/12/2026: chế độ duy nhất của bản đầu là tem web/PDF (trang tem, PDF khổ tem, PDF A4), không gửi lệnh tới máy in; in trực tiếp ZPL/TCP 9100, hàng đợi, worker, `Uncertain`, tạm dừng chuyển Phụ lục A (giai đoạn sau). Mở/tải tem là POST có kiểm toán và giới hạn; `LabelRenderEvents`; `Qr:PublicBaseUrl` thay `Printing:Lookup:BaseUrl`; khóa `Qr:Label:*`; bỏ quyền `printqueue.*`; kết luận tiếng Việt có dấu trên tem web/PDF; thêm "Ngày phân tích" theo [CRIT] §7; rà AC-QR-01..38 (giữ/sửa/giai đoạn sau), thêm AC-QR-39..43; §10 ghi câu trả lời của Project Owner. Trạng thái: Đã duyệt 26/12/2026 |
| 1.1 (làm rõ) | 27/12/2026 | solution-architect | Giữ số phiên bản 1.1. (1) §3.4, §4.2, AC-QR-39: số tem lấy từ cột `DisplayNumber`, không từ `ContentJson`. (2) §4.2, AC-QR-16, AC-QR-39: OBS-5, hai ngày dùng giờ địa phương máy chủ, có nhãn múi giờ. (3) §8, AC-QR-12: BUG-081, quy tắc `AllowedHosts` khi dùng cổng khác 443. (2) và (3) theo quyết định của điều phối viên 27/12/2026 (ủy quyền Project Owner) |
| 1.1 (làm rõ) | 27/12/2026 | solution-architect | Giữ số phiên bản 1.1. Ghi lại các quyết định khi nghiệm thu TASK-045 (điều phối viên, ủy quyền Project Owner). (1) §3.3: bốn mã `QR-P-LABEL-REVOKED`, `QR-P-LABEL-SUPERSEDED`, `QR-P-APPROVAL-REVOKED`, `QR-P-NO-COND-REASON`. (2) §3.2: cách đếm độ dài lý do. (3) §4.3, AC-QR-31: dung sai 0,1 mm cho PDF tải về, 0,3 mm cho bản in từ trình duyệt; chọn `/labels/print.css`. (4) §4.4, §8, §11: ngưỡng chữ 1,2 mm là tạm; biên của `Qr:Label:*`. (5) §4.2: nhãn khi hai ngày khác độ lệch múi giờ. (6) §3.4: sửa câu về thứ tự dựng và ghi cho khớp ADR-007 §29.2 và mã (dựng trước, ghi, rồi mới trả) |
| 1.1 (làm rõ) | 28/12/2026 | solution-architect | Giữ số phiên bản 1.1. Ghi theo bản đã nghiệm thu ở TASK-046 (điều phối viên chấp nhận theo ủy quyền Project Owner). (1) §3.5, §3.6: các lựa chọn khi in lại và thu hồi. (2) §6: thêm trạng thái "Không xác nhận được tem"; "chưa từng được mở để in" là ghi chú, không còn là một bậc ưu tiên. (3) §7: một sự kiện cho thu hồi phê duyệt. (4) §8: mặc định và biên của `Qr:Reprint:*`, khóa lạ, khóa nào kiểm khi QR tắt. (5) §9.4: đánh dấu AC đã kiểm. (6) §11: bỏ hai dòng NOT VERIFIED đã xong từ TASK-043 và TASK-045 |
