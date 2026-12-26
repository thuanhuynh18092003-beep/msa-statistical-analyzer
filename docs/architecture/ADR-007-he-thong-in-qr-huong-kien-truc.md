# ADR-007: Hệ thống in QR tự động khi kết quả đạt: hướng kiến trúc và thiết kế chi tiết

| Mục | Nội dung |
|---|---|
| Trạng thái | §1–§11: **APPROVED (hướng kiến trúc), Project Owner 07/12/2026, theo khuyến nghị.** Chỉ chốt **hướng**: xây trong solution này hay tách dịch vụ, và số phận repo `calibration-management-system`. **§12–§25 (thiết kế chi tiết, 26/12/2026, TASK-038 bước 2): Đề xuất (PROPOSED)**, chờ Project Owner duyệt cùng `docs/specs/SPEC-QR-PRINT-v1.0.md`. Không TASK triển khai nào được bắt đầu trước khi §12–§25 và đặc tả được duyệt |
| Ngày đề xuất | 06/12/2026; bản chi tiết 26/12/2026 |
| Người đề xuất | solution-architect |
| Nguồn | CLAUDE.md "Giai đoạn sau: hệ thống in QR tự động khi kết quả đạt (cần đặc tả trước khi code)"; `D:\thuancoder\calibration-management-system\PROJECT_CONTEXT.md`. Bản chi tiết: `docs/specs/SPEC-QR-PRINT-v1.0.md`, `docs/statistical-methods/QR-PASS-CRITERIA-v1.0.md` (msa-statistician), `docs/operations/qr-printing-integration-notes.md` (security-devops), mã `main` = `d7f7f48` (chỉ đọc) |
| Liên quan | ADR-002 (phê duyệt, quyền `qr.print`, kiểm toán), ADR-003 (outbox trong cùng CSDL, cổng ghi §4.5, run bất biến, token phân tích §4.1.1), ADR-004 (mạng tới máy in, IIS, sao lưu), ADR-005 (CSP), ADR-006 (thư viện mới, PDFsharp), TASK-038, TASK-041 (mẫu trigger chỉ thêm) |
| Project Owner duyệt | 07/12/2026: duyệt **hướng** theo khuyến nghị. PO-Q1: hướng A (mô-đun trong solution này, outbox). PO-Q2: dừng/đóng băng `calibration-management-system`, không gộp mã. PO-Q3: đặc tả QR (TASK-038) song song với TASK-034/035, chỉ tài liệu. Thiết kế chi tiết vẫn chờ đặc tả TASK-038. |

## 1. Bối cảnh

- Yêu cầu: khi kết quả MSA "đạt", hệ thống tự in nhãn QR (gắn lên thiết bị đo/hồ sơ).
- Hiện trạng liên quan:
  - Phân loại GR&R đã duyệt (`acceptance-classification-v1.0`): `Passed`, `C.Passed`, `Failed`, `Not Evaluated`. AR&R có quyết định riêng.
    *(Ghi chú 26/12/2026: câu "AR&R có quyết định riêng" không đúng với mã: AR&R hiện chỉ có chỉ số, không có phân loại đạt/không đạt và chưa có đặc tả duyệt (QR-PASS-CRITERIA §2, §11). In QR AR&R vì vậy tắt ở v1, §12.)*
  - Chưa có luồng phê duyệt. Trạng thái `Reported` chưa được mã nào đặt (DEV-FIX-027A §7.7).
  - Run là snapshot bất biến; run cũ trở thành "Kết quả lịch sử" khi token đổi.
- Repo `D:\thuancoder\calibration-management-system` mới chỉ có `PROJECT_CONTEXT.md` (NestJS + Next.js + PostgreSQL + Prisma, quản lý thiết bị/hiệu chuẩn/chứng chỉ, RBAC theo bộ phận).
  Chưa có mã. Miền nghiệp vụ là quản lý hiệu chuẩn, liên quan nhưng **khác** phân tích MSA.

## 2. Các câu hỏi đặc tả phải trả lời trước khi thiết kế chi tiết (TASK-038)

*(26/12/2026: 8 câu dưới đây được trả lời ở `SPEC-QR-PRINT-v1.0.md` §1, trạng thái Đề xuất.)*

1. "Đạt" là gì: chỉ `Passed`? Có `C.Passed` không? AR&R dùng tiêu chí nào? (msa-statistician + Project Owner)
2. In khi nào: ngay sau phân tích, hay **sau khi người phê duyệt duyệt** (khuyến nghị: sau phê duyệt, bốn mắt theo ADR-002)?
3. QR chứa gì: mã Study, RunId, ngày, thời hạn hiệu lực, URL tra cứu nội bộ? Có cần chữ ký số/mã kiểm tra chống giả không?
4. Tra cứu bằng QR: trang tra cứu có cần đăng nhập không? Hiển thị thông tin gì khi run đã thành "lịch sử" hoặc kết quả bị thu hồi?
5. Máy in: loại (Zebra/TSC/Honeywell, giao thức ZPL/TSPL qua TCP 9100, hay máy in văn phòng qua driver Windows), kích thước nhãn, số máy, vị trí.
6. In lại, hủy nhãn, in hàng loạt: ai được làm, có cần lý do, giới hạn số lần?
7. Xử lý lỗi máy in (hết giấy, mất mạng): xếp hàng và thử lại bao lâu, ai được báo?
8. Có liên quan quản lý hiệu chuẩn thiết bị (hạn hiệu chuẩn in trên nhãn) không? Nếu có thì dữ liệu thiết bị lấy từ đâu?

## 3. Các lựa chọn hướng kiến trúc

| | **A. Mô-đun trong solution .NET này** | B. Dịch vụ .NET riêng (tiến trình/máy khác) | C. Đặt trong `calibration-management-system` (NestJS) |
|---|---|---|---|
| Mô tả | Bảng `PrintJobs` (outbox) trong cùng CSDL, ghi cùng giao dịch với sự kiện phê duyệt; `BackgroundService` trong cùng tiến trình gửi lệnh tới máy in | Dịch vụ in đọc hàng đợi/API của ứng dụng MSA, gửi lệnh in | Hệ thống hiệu chuẩn nhận sự kiện từ MSA và in |
| Nhất quán dữ liệu | Cao: lệnh in sinh nguyên tử cùng phê duyệt | Cần API/hàng đợi, xử lý trùng lặp | Hai CSDL, hai stack; đồng bộ phức tạp |
| Đăng nhập/phân quyền/kiểm toán | Dùng chung ADR-002 | Phải tích hợp lại | Hệ thống riêng (JWT/RBAC khác) |
| SQLite | Một tiến trình, phù hợp | Tiến trình thứ hai ghi cùng tệp: chỉ được nếu cùng máy; khác máy → phải đổi CSDL (ADR-003 §4.3) | Không liên quan |
| Vận hành | Một gói, một máy chủ | Thêm dịch vụ | Thêm cả stack Node.js + PostgreSQL |
| Khi nào hợp lý | Một ứng dụng nguồn sự kiện, máy in trong LAN | Nhiều hệ thống cùng cần in | Chỉ khi quản lý hiệu chuẩn trở thành hệ thống chính của nhà máy |

## 4. Quyết định đề xuất (hướng)

1. **Lựa chọn A:** xây hệ thống in QR như **một mô-đun trong solution này**, theo mẫu outbox:
   - `PrintJobs` chỉ thêm (lệnh in, trạng thái gửi, số lần thử, người yêu cầu, lý do in lại). Lịch sử in không bị ghi đè.
   - Lệnh in tham chiếu `RunId` bất biến. Nhãn không bao giờ "đổi nội dung" sau khi in; in lại tạo lệnh mới.
   - Gửi tới máy in nằm **ngoài** giao dịch CSDL (ADR-003 §4.2).
   - Sinh QR: một thư viện QR mã nguồn mở nhỏ (ví dụ QRCoder, MIT) hoặc lệnh QR có sẵn của ngôn ngữ máy in nhãn (ZPL `^BQ`). Chọn khi có đặc tả. Thư viện mới cần ghi vào ADR chi tiết.
   - Logic "đủ điều kiện in" là quy tắc nghiệp vụ thuần, đặt trong Core, có test, dựa trên đặc tả đã duyệt.
2. Chuyển sang B chỉ khi có hệ thống thứ hai cần in, hoặc máy in nằm ở mạng mà máy chủ ứng dụng không tới được.
3. **Repo `calibration-management-system`: đề xuất DỪNG (đóng băng).**
   - Không phát triển tiếp; giữ `PROJECT_CONTEXT.md` làm tài liệu yêu cầu tham khảo (ma trận quyền, quy tắc hạn hiệu chuẩn).
   - **Không gộp mã** vào solution này: khác stack (NestJS/Next.js/PostgreSQL), khác miền, chưa có mã để gộp.
   - Nếu Project Owner cần quản lý hiệu chuẩn thật: mở ADR riêng, đánh giá xây thành mô-đun .NET dùng chung đăng nhập/CSDL với ứng dụng này (giảm số hệ thống phải vận hành),
     so với tiếp tục stack NestJS riêng. **[PO-Q2]**
4. Không viết mã in QR trước khi TASK-038 (đặc tả) được Project Owner duyệt và ADR này được cập nhật thành bản chi tiết.

## 5. Hệ quả

- Phụ thuộc: ADR-002 (phê duyệt, quyền, kiểm toán) phải xong trước; ADR-004 (máy chủ tới được máy in, cổng 9100 qua tường lửa).
- Không đổi kiến trúc phân lớp: Core chứa quy tắc đủ điều kiện; Infrastructure chứa `PrintJobs`, trình gửi máy in; Web chứa trang phê duyệt, in lại, tra cứu.

## 6. Rủi ro

| Rủi ro | Mức | Giảm thiểu |
|---|---|---|
| In nhãn "đạt" cho kết quả sai/chưa duyệt | Cao | In sau phê duyệt bốn mắt; quy tắc trong Core có test; kiểm toán |
| In trùng khi thử lại | Trung bình | Outbox idempotent theo `PrintJobId`; trạng thái gửi rõ ràng |
| Máy in thật khác giả lập | Trung bình | Kiểm thử trên máy in thật bắt buộc trước khi nghiệm thu (hiện là NOT VERIFIED trong mọi TASK) |
| Hai hệ thống (MSA và hiệu chuẩn) phát triển song song, trùng chức năng | Trung bình | Đóng băng `calibration-management-system` (4.3) |

## 7. Kế hoạch

1. TASK-038 (Project Owner chủ trì; msa-statistician cho tiêu chí "đạt"; solution-architect cho luồng và tích hợp; security-devops cho mạng/máy in): đặc tả `docs/specs/SPEC-QR-PRINT-v1.0.md` trả lời mục 2.
2. Cập nhật ADR-007 thành bản chi tiết (lược đồ `PrintJobs`, giao thức máy in, trang tra cứu), Project Owner duyệt.
3. Các TASK triển khai (developer), QC trên máy in thật.

## 8. Rollback

Chưa có thay đổi mã. Nếu Project Owner chọn hướng khác (B/C), ADR này chuyển `SUPERSEDED`.

## 9. Tiêu chí kiểm chứng (cho bước đặc tả)

- Đặc tả trả lời đủ 8 câu hỏi ở mục 2, có chữ ký duyệt của Project Owner và ý kiến của msa-statistician về tiêu chí "đạt".

## 10. Câu hỏi cho Project Owner

- **PO-Q1:** Đồng ý hướng A (mô-đun trong solution này, outbox)? Khuyến nghị: **có**.
- **PO-Q2:** `calibration-management-system`: dừng/đóng băng, không gộp mã? Khuyến nghị: **dừng**, mở ADR riêng nếu cần quản lý hiệu chuẩn.
- **PO-Q3:** Khi nào bắt đầu đặc tả QR? Khuyến nghị: song song với TASK-034/035 (chỉ tài liệu), triển khai sau khi có phê duyệt.

## 11. NOT VERIFIED

- Chưa có thông tin máy in, mạng xưởng, kích thước nhãn.

---

# Phần B. Thiết kế chi tiết (bổ sung 26/12/2026, TASK-038 bước 2; Đề xuất)

## 12. Phạm vi và căn cứ của bản chi tiết

- Nghiệp vụ, vai trò, nội dung tem, trang tra cứu, kiểm toán, tiêu chí chấp nhận AC-QR-01..38: `docs/specs/SPEC-QR-PRINT-v1.0.md` (gọi tắt **[SPEC]**). Tiêu chí "đạt": **[CRIT]** `QR-PASS-CRITERIA-v1.0.md`. Mạng, máy in, vận hành: **[OPS]** `qr-printing-integration-notes.md`. Phần B không lặp lại các tài liệu đó; chỉ chốt quyết định kỹ thuật.
- Giữ nguyên hướng A đã duyệt (§4): mô-đun trong solution này, outbox trong cùng tệp SQLite, worker trong cùng tiến trình. Điều kiện chuyển hướng B (§4.2) và điều kiện đổi CSDL (ADR-003 §4.3 mục 1) **không** bị kích hoạt.
- v1 chỉ in GR&R. Nhánh AR&R của hàm quyết định có trong Core nhưng tắt bằng cấu hình (`QR-A-NE-SPEC`).

## 13. Phân lớp

| Lớp | Thành phần | Ghi chú |
|---|---|---|
| Core | `QrEligibilityService` (hàm quyết định thuần, [CRIT] §1–§5), `QrCriteriaOptions` (POCO), `QrEligibilityResult` (kết quả, mã quy tắc, lý do), `QrCriteriaFingerprint` (JSON chuẩn hóa → SHA-256, chỉ dùng BCL), hằng mã quy tắc, hằng quyền mới trong `Security/Permissions` + ánh xạ vai trò | Không tham chiếu EF, ASP.NET, mạng. Không ghi gì |
| Infrastructure | Entity + cấu hình EF của các bảng §14; migration `AddQrPrinting` + trigger §16; `QrApprovalService` (đề nghị/phê duyệt/từ chối/rút/thu hồi, quy tắc `QR-P-*` gồm bốn mắt và người chạy); `PrintJobService` (in lại, xác nhận, phát hành, tạm dừng/tiếp tục); `PrintDispatcher` (một vòng xử lý của worker, kiểm thử được không cần host); `RawTcpPrinterClient` (`TcpClient`); `ZplLabelRenderer` + bộ lọc ký tự; `LabelCodeGenerator` (`RandomNumberGenerator`, base32); `PrintJournal` (nhật ký ngoài CSDL); kiểm cấu hình `Printing:*`, `Qr:*` | Mọi ghi CSDL qua `AnalyzerDbContext` có interceptor cổng ghi (ADR-003 §4.5.3). Không đọc `HttpContext`; người thực hiện qua `ICurrentUser` |
| Web | Trang/handler (khối "Tem QR" trên GR&R Kết quả, Hàng đợi in, `/q/{mã}`), khai báo quyền theo handler, chính sách giới hạn tần suất mới, `PrintDispatchHostedService : BackgroundService` (vỏ mỏng gọi `PrintDispatcher`), `LabelPdfRenderer` (Reporting, PDFsharp 6.2.4 + thư viện QR §19), thẻ sức khỏe riêng `print` | Trang mới theo ADR-005. Vỏ `BackgroundService` đặt ở Web để Infrastructure không cần thêm tham chiếu hosting |

## 14. Lược đồ bổ sung

Mọi bảng **mới**; không thêm cột vào bảng cũ (bảng run có trigger chặn UPDATE từ TASK-041; Study không cần cột mới). Khóa chính `Guid` lưu TEXT như các bảng hiện có. Thời gian UTC. Khóa ngoại tới bảng cũ dùng **`ON DELETE RESTRICT`** (không `CASCADE`): một Study đã có hồ sơ in không bị xóa dây chuyền.

Run tham chiếu bằng hai cột nullable `GrrRunId` (FK `GrrAnalysisRuns`) và `ArrRunId` (FK `ArrAnalysisRuns`) với `CHECK ((GrrRunId IS NULL) <> (ArrRunId IS NULL))`. Lý do: SQLite cưỡng chế khóa ngoại thật, không cần trigger giả lập khóa ngoại cho cặp `(RunKind, RunId)`.

### 14.1 `QrEligibilityDecisions` (chỉ thêm)

| Cột | Kiểu | Ghi chú |
|---|---|---|
| `Id` | Guid | |
| `StudyId` | Guid, FK RESTRICT | |
| `GrrRunId` / `ArrRunId` | Guid?, FK RESTRICT | CHECK đúng một |
| `SnapshotToken`, `AlgorithmVersion` | Guid, string | Chép từ run (I-1) |
| `Stage` | string ≤ 20 | `Request`, `Approve`, `Release`, `Reprint`, `FileDownload` (bước gửi ghi ở `PrintAttempts`) |
| `Outcome` | string ≤ 30 | `Eligible`, `RequiresConditionalApproval`, `NotEligible`, `NotEvaluated` |
| `RuleCodes` | JSON ≤ 1 KB | Mã [CRIT] và `QR-P-*` |
| `InputsJson` | JSON ≤ 4 KB | Giá trị thô đã dùng (tỷ lệ, ndc thô, %Tol, thiết kế, phiên bản, trạng thái Study). Không có dữ liệu đo thô |
| `CriteriaVersion`, `ConfigFingerprint` | string, hex 64 | [CRIT] §5.3 |
| `ProcessRules` | JSON ≤ 512 B | `RequireExecutor`, độ dài lý do tối thiểu (không thuộc dấu vân tay [CRIT]) |
| `EvaluatedAtUtc`, `EvaluatedByUserId?` | | |

Chỉ ghi khi bước **thành công** (đánh giá dẫn tới thao tác được ghi). Đánh giá dẫn tới từ chối không ghi dòng (AC-QR-06); lý do hiện cho người dùng và vào log.

### 14.2 `QrApprovalEvents` (chỉ thêm; nguồn sự thật của trạng thái phê duyệt)

| Cột | Ghi chú |
|---|---|
| `Id`, `StudyId`, `GrrRunId?`, `ArrRunId?` | Như 14.1 |
| `Sequence` | int, bắt đầu 1, tăng 1 theo run. **Duy nhất** theo run (§15) |
| `Action` | `Requested`, `Withdrawn`, `Approved`, `Rejected`, `Revoked` |
| `ActorUserId`, `ActorUserName` | Bản chụp tên như `AuditEvents` |
| `Reason?` | Bắt buộc với `Rejected`, `Revoked` |
| `ConditionalReason?` | Bắt buộc với `Approved` khi quyết định là `RequiresConditionalApproval` |
| `EligibilityDecisionId?` | FK `QrEligibilityDecisions`; bắt buộc với `Requested`, `Approved` |
| `RequestEventId?` | FK self; với `Approved`/`Rejected`/`Withdrawn`: sự kiện `Requested` được xử lý |
| `OccurredAtUtc`, `CorrelationId` | |

Trạng thái hiện tại của run = `Action` của dòng có `Sequence` lớn nhất. Máy trạng thái [SPEC] §3.2 kiểm trong giao dịch ghi (§18.2).

### 14.3 `Labels` (tem; chỉ thêm)

| Cột | Ghi chú |
|---|---|
| `Id`, `StudyId`, `GrrRunId?`, `ArrRunId?` | |
| `LookupCode` | TEXT 26 `[A-Z2-7]`, chữ hoa, **duy nhất** |
| `DisplayNumber` | `QR-yyyyMMdd-nnnn`; chỉ mục **không** duy nhất ([OPS] Q3) |
| `ApprovalEventId` | FK `QrApprovalEvents` (dòng `Approved`) |
| `EligibilityDecisionId` | FK; quyết định tại lúc tạo tem |
| `Outcome`, `ResultText` | `Eligible`/`RequiresConditionalApproval`; chữ kết luận đã in |
| `ContentJson` | ≤ 2 KB: bản chụp mọi trường in trên tem ([SPEC] §4.2) sau khi lọc ký tự |
| `TemplateVersion` | Ví dụ `zpl-v1`; mẫu cố định trong mã, có phiên bản |
| `SupersedesLabelId?` | FK self; **duy nhất khi khác null** (mỗi tem bị thay thế tối đa một lần) |
| `CreatedAtUtc`, `CreatedByUserId?` | |

### 14.4 `LabelRevocations` (chỉ thêm)

`Id`, `LabelId` (FK, **duy nhất**), `Scope` (`Label`/`Approval`), `ApprovalEventId?` (dòng `Revoked` khi `Scope=Approval`), `Reason`, `RevokedByUserId`, `RevokedAtUtc`.

### 14.5 `PrintJobs` (outbox; cột định danh bất biến, cột trạng thái cập nhật có kiểm soát)

| Nhóm | Cột |
|---|---|
| Bất biến | `Id`, `LabelId` (FK, **duy nhất**), `StudyId`, `GrrRunId?`/`ArrRunId?`, `ApprovalEventId` (FK), `Kind` (`Initial`/`Reprint`), `RequestedByUserId?` (null với `Initial`), `Reason?`, `CreatedAtUtc` |
| Chỉ đổi được khi `Status = Held` | `Channel` (`Unassigned`/`RawTcp`/`File`), `PrinterKey?` (khóa trong `Printing:Printers`, không phải địa chỉ) |
| Trạng thái | `Status`, `AttemptCount`, `NextAttemptAtUtc?`, `NotAfterUtc?`, `LeaseUntilUtc?`, `LastErrorCode?`, `StatusReason?` (≤ 200), `UpdatedAtUtc`, `ConcurrencyToken` (token tương tranh EF) |

Lịch sử thay đổi trạng thái nằm ở `PrintAttempts` (lần gửi) và `AuditEvents` (thao tác người, sự kiện worker). Không có API xóa.

### 14.6 `PrintAttempts` (chỉ thêm)

`Id`, `PrintJobId` (FK), `AttemptNumber` (duy nhất theo lệnh), `StartedAtUtc`, `FinishedAtUtc`, `PrinterKey`, `Endpoint` (`host:port` lấy từ cấu hình lúc gửi; không bí mật), `Outcome` (`Sent`, `NotConnected`, `PrinterNotReady`, `StatusUnreadable`, `PartialWrite`, `Interrupted`), `LabelBytesSent` (byte của tem, không tính lệnh hỏi trạng thái), `PayloadSha256`, `PrinterStatus?` (≤ 200, đã lọc), `EligibilityOutcome`, `ConfigFingerprint`, `ErrorCode?`.

### 14.7 `PrintQueueControlEvents` (chỉ thêm)

`Id`, `Action` (`Pause`/`Resume`/`AutoPause`), `Reason`, `ActorUserId?` (null với `AutoPause`), `Evidence?` (JSON ≤ 2 KB: số mục nhật ký không khớp, mã lệnh), `OccurredAtUtc`.

### 14.8 `AuditEvents` (có sẵn)

Không đổi lược đồ. Thêm mã hành động [SPEC] §7 (≤ 50 ký tự). `RunId` của sự kiện = run liên quan.

## 15. Ràng buộc duy nhất, CHECK và chống trùng

| Bảng | Ràng buộc | Chống |
|---|---|---|
| `QrApprovalEvents` | Duy nhất `(GrrRunId, Sequence)` khi `GrrRunId` khác null; tương tự `ArrRunId` | Hai thao tác đồng thời trên cùng run: một bên vi phạm → đọc lại, báo "Trạng thái phê duyệt vừa thay đổi" |
| `PrintJobs` | Duy nhất `LabelId`; duy nhất `ApprovalEventId` khi `Kind='Initial'` | Phê duyệt lặp/bấm hai lần không sinh lệnh thứ hai ([OPS] §2.5 mục 2; đổi từ "một lệnh đầu cho mỗi run" sang "cho mỗi lần phê duyệt" vì cho phép phê duyệt lại sau thu hồi, [SPEC] §3.6) |
| `Labels` | Duy nhất `LookupCode`; duy nhất `SupersedesLabelId` khi khác null | Mã tem trùng (xác suất không đáng kể; vẫn thử lại một lần); hai lần in lại song song cùng thay một tem |
| `LabelRevocations` | Duy nhất `LabelId` | Thu hồi hai lần |
| `PrintAttempts` | Duy nhất `(PrintJobId, AttemptNumber)` | Ghi kết quả hai lần |
| Bảng có cặp run | `CHECK ((GrrRunId IS NULL) <> (ArrRunId IS NULL))` | |
| `PrintJobs` | `CHECK (Status IN (…))`, `CHECK (Kind IN (…))`, `CHECK (Channel IN (…))` | Giá trị lạ từ công cụ ngoài |

Chỉ mục phụ (không duy nhất): `PrintJobs(Status, NextAttemptAtUtc)` cho worker; `Labels(GrrRunId)`, `Labels(ArrRunId)`; `QrApprovalEvents(StudyId)`.

### 15.4 Phương án cho run không có người chạy (Q9; **chưa làm**, chỉ ghi để Project Owner chọn)

| | Cách làm | Đánh giá |
|---|---|---|
| **N0. Không in (mặc định)** | `QR-P-NO-EXECUTOR` khi `ExecutedByUserId` null ([SPEC] §3.8) | Không lược đồ thêm. Đường thoát: đổi dữ liệu → run mới |
| N1. Nhận trách nhiệm run | Bảng chỉ thêm `AnalysisRunAttestations` (`RunId` duy nhất, `UserId` có `analysis.run`, lý do, thời điểm). "Người chạy" cho bốn mắt = `ExecutedByUserId` hoặc người nhận trách nhiệm. Người phê duyệt ≠ người nhận | Không sửa run, không đổi chống trùng. Thêm một bảng, một handler, một mã kiểm toán. Làm thành TASK riêng nếu PO-QR-09 = có |
| N2. Cho phép run mới cùng snapshot | Đổi khóa chống trùng `(StudyId, SnapshotToken, AlgorithmVersion)` | **Loại**: phá ADR-003 §2 mục 2 và chỉ mục/trigger của TASK-041 |
| N3. Backfill `ExecutedByUserId` | UPDATE run cũ | **Loại**: vi phạm run bất biến (nguyên tắc 2), trigger TASK-041 chặn |

## 16. Trigger chỉ thêm (mẫu TASK-041)

Theo đúng mẫu `AnalysisRunTriggers` của TASK-041: thông điệp tiếng Việt cố định, `RAISE(ABORT, …)`; điều kiện rowid `NEW.rowid <> -1` (không phải `> 0`); điều kiện trùng khóa duy nhất mô phỏng **đúng** collation và điều kiện lọc của chỉ mục.

| Bảng | Trigger |
|---|---|
| `QrEligibilityDecisions`, `QrApprovalEvents`, `Labels`, `LabelRevocations`, `PrintAttempts`, `PrintQueueControlEvents` | `TR_<Bảng>_NoUpdate` (`BEFORE UPDATE` → luôn chặn), `TR_<Bảng>_NoDelete` (`BEFORE DELETE` → luôn chặn), `TR_<Bảng>_NoReplace` (`BEFORE INSERT` khi trùng `Id`, hoặc `NEW.rowid <> -1` và trùng rowid, hoặc trùng bất kỳ khóa duy nhất nào ở §15) |
| `PrintJobs` | `TR_PrintJobs_NoDelete`; `TR_PrintJobs_NoReplace` (trùng `Id`/rowid/`LabelId`/`ApprovalEventId` với `Kind='Initial'`); `TR_PrintJobs_Immutable` (`BEFORE UPDATE` khi bất kỳ cột "Bất biến" nào đổi (`IS NOT`), hoặc `NEW.rowid <> OLD.rowid`, hoặc `Channel`/`PrinterKey` đổi khi `OLD.Status <> 'Held'`); `TR_PrintJobs_Transition` (`BEFORE UPDATE OF Status` khi cặp `(OLD.Status, NEW.Status)` không có trong bảng §17.1, gồm mọi thay đổi từ trạng thái kết thúc) |

- `TR_PrintJobs_Immutable` bao trùm mọi cột tham gia chỉ mục duy nhất, nên `UPDATE OR REPLACE` không thể dùng bước giải quyết xung đột để xóa dòng khác. Đây là bài học QS-41-2 (TASK-041), áp ngay từ đầu cho bảng mới.
- Test tập tên trigger (`FreshMigrate_HasExactlyAllGuardTriggers…`, hiện 17 tên) được cập nhật **bằng đúng** danh sách mới (17 + 22 = 39 tên). Migration sau này dựng lại bảng làm mất trigger thì test đỏ.
- Giới hạn đã biết giữ nguyên như TASK-041: người có quyền ghi tệp vẫn `DROP TRIGGER` được; bảo vệ bằng quyền NTFS (ADR-004 §4.1 bảng thư mục, `deployment.md` §7.3).

## 17. Trạng thái, chuyển trạng thái, tạm dừng

### 17.1 Bảng chuyển trạng thái `PrintJobs`

| Từ \ Tới | Người/hệ thống | Điều kiện |
|---|---|---|
| (tạo) → `Held` | Phê duyệt / in lại khi `Printing:Mode=Disabled` | `Channel='Unassigned'` |
| (tạo) → `Queued` | Phê duyệt / in lại khi `Mode=RawTcp` | `Channel='RawTcp'`, `PrinterKey` = `Printing:DefaultPrinter`, `NotAfterUtc` = tạo + `MaxPendingMinutes` |
| (tạo) → `FileReady` | Phê duyệt / in lại khi `Mode=File`; in lại chọn kênh Tệp khi `Printing:File:FallbackEnabled=true` | `Channel='File'` |
| `Held` → `Queued` / `FileReady` | `qr.print` "Phát hành" | Đánh giá lại; gán `Channel`, `PrinterKey`, `NotAfterUtc` mới |
| `Queued`/`Waiting` → `Sending` | Worker | §18.3 bước 3 |
| `Sending` → `Sent` | Worker | Ghi đủ byte, đóng bình thường |
| `Sending` → `Waiting` | Worker | 0 byte tem đã gửi (không kết nối được, máy in báo chưa sẵn sàng, không đọc được trạng thái) và còn hạn |
| `Sending` → `Uncertain` | Worker / khôi phục lúc khởi động | Lỗi sau byte tem đầu tiên; hoặc tiến trình dừng khi đang `Sending` |
| `Queued`/`Waiting`/`Sending` → `Failed` | Worker | Quá `NotAfterUtc`; `PrinterKey` không còn trong cấu hình; hết lịch thử lại. (`Sending` → `Failed` chỉ khi 0 byte tem) |
| `Held`/`Queued`/`Waiting`/`FileReady` → `Cancelled` | Worker / thao tác người trong cùng giao dịch | Đánh giá lại không còn cho phép; tem/phê duyệt bị thu hồi; in lại thay thế |
| `Uncertain`/`FileReady` → `ConfirmedPrinted` / `ConfirmedNotPrinted` | `qr.print` | |
| Cùng trạng thái (không kết thúc) | Worker | Chỉ cập nhật cột trạng thái phụ (`NextAttemptAtUtc`, `LeaseUntilUtc`, `UpdatedAtUtc`…) |

Trạng thái kết thúc: `Sent`, `ConfirmedPrinted`, `ConfirmedNotPrinted`, `Failed`, `Cancelled`. Trigger `TR_PrintJobs_Transition` cưỡng chế đúng bảng này; mã ứng dụng kiểm trước để báo lỗi tiếng Việt, trigger là lớp phòng thủ thứ hai.

Thu hồi khi lệnh đang `Sending`: không chuyển được (`Sending` không vào `Cancelled`); tem đã bị thu hồi nên tra cứu vẫn hiện "Đã thu hồi" dù kết quả gửi là `Sent`. Ghi rõ trong hướng dẫn.

### 17.2 Tạm dừng

Tạm dừng hiệu lực = `Printing:QueuePaused = true` **hoặc** dòng cuối của `PrintQueueControlEvents` là `Pause`/`AutoPause`. Khi tạm dừng, worker không chuyển lệnh nào sang `Sending`, nhưng vẫn chuyển lệnh quá hạn sang `Failed` (không in tem muộn khi bỏ tạm dừng, [OPS] §3.2).

### 17.3 Nhật ký in ngoài CSDL và tự tạm dừng sau khôi phục ([OPS] K10, §3.5)

1. `PrintJournal` ghi tệp JSON Lines tại `Printing:Journal:Path` (bắt buộc khi `Mode ≠ Disabled`; **không** được nằm trong thư mục chứa tệp CSDL, kiểm lúc khởi động; đề xuất `D:\MSALogs\print-journal\`). Một dòng cho mỗi pha: `Dispatching` (ghi và flush `WriteThrough` **trước** khi mở socket) và `Result`. Trường: phiên bản định dạng, thời điểm UTC, `PrintJobId`, `AttemptNumber`, `LookupCode`, `RunId`, mã Study, pha, kết quả, SHA-256 chuỗi lệnh. Không có giá trị đo. Xoay vòng theo tháng, **không tự xóa** (vài KB mỗi ngày; cần giữ ít nhất bằng thời gian giữ bản sao lưu tháng của ADR-004 §4.7).
2. Khi khởi động (trước vòng gửi đầu tiên, chạy ở mọi `Mode`): đọc tối đa 500 dòng cuối. Bỏ qua dòng cuối bị cắt dở. Với mỗi dòng `Dispatching`: nếu CSDL không có lệnh đó, hoặc `AttemptCount` của lệnh < `AttemptNumber` → **không khớp** (CSDL cũ hơn nhật ký, tức đã khôi phục bản cũ hoặc thay tệp).
3. Có không khớp, hoặc không đọc được nhật ký (quyền, tệp hỏng toàn bộ) → ghi `PrintQueueControlEvents(AutoPause)` + `PrintQueue.AutoPause` trong một giao dịch ngắn, Event Log Warning "Hàng đợi in đã tự tạm dừng: CSDL có thể đã được khôi phục từ bản cũ hơn nhật ký in. Hãy rà soát theo backup-restore.md trước khi tiếp tục." Chọn hướng bảo thủ: tạm dừng thừa tốt hơn in lặp.
4. Sau đó mới khôi phục lệnh `Sending` → `Uncertain` (§17.1). Thứ tự này để lệnh `Sending` của chính lần chạy trước (có dòng `Dispatching`, `AttemptCount` khớp) không bị coi là không khớp.
5. Tùy chọn, không bắt buộc ở v1: `MSA.Backup restore` ghi thêm tệp dấu `<tên CSDL>.restored`; ứng dụng thấy tệp thì tự tạm dừng rồi đổi tên tệp. Gộp vào lần sửa `MSA.Backup` kế tiếp (cùng BUG-045) nếu Project Owner muốn hai lớp.

## 18. Giao dịch, cổng ghi và worker

### 18.1 Quy tắc chung

- Áp nguyên ADR-003 §4.5.5: trong giao dịch ghi (giữ cổng) **cấm** gọi hàm quyết định Core, dựng ZPL/PDF, sinh QR, I/O tệp (kể cả nhật ký in), gọi mạng. Mọi đường ghi mới phải có trong danh mục dây báo tĩnh (ADR-003 §4.5.8 mục 3).
- Mẫu ba pha giống phân tích (ADR-003 §4.1): (1) đọc trong giao dịch trì hoãn và đánh giá ngoài giao dịch; (2) chuẩn bị ngoài giao dịch (mã tem, bản chụp nội dung tem); (3) giao dịch `BEGIN IMMEDIATE` ngắn: đọc lại và so các giá trị đã dùng, rồi ghi.
- Giá trị so ở pha 3: token phân tích hiệu lực của Study (`StudyTokens.Effective`) và `IsArchived`; run còn tồn tại; `Sequence` lớn nhất của `QrApprovalEvents` của run; không có thu hồi mới; với lệnh in: `ConcurrencyToken` của `PrintJobs`; dấu vân tay cấu hình hiện hành bằng dấu vân tay đã dùng ở pha 1. Khác bất kỳ giá trị nào → bỏ, báo "Dữ liệu hoặc trạng thái vừa thay đổi. Hãy tải lại trang." (hoặc thông điệp cụ thể hơn).
- Phê duyệt và in **không** ghi `AnalysisStudies`/bảng run, nên không đổi token và không làm run thành lịch sử (AC-QR-11).

### 18.2 Phê duyệt (một giao dịch)

Pha 3 ghi, theo thứ tự: `QrEligibilityDecisions(Stage=Approve)` → `QrApprovalEvents(Approved, Sequence = cuối + 1, RequestEventId)` → `Labels` → `PrintJobs(Initial)` → `AuditEvents` (`Qr.Approve`, `Print.Enqueued`). Commit xong mới báo cho worker qua tín hiệu trong bộ nhớ (`IPrintQueueSignal`); worker cũng tự quét định kỳ nên mất tín hiệu không làm mất lệnh. `DisplayNumber`: đếm tem trong ngày ngay trong giao dịch (truy vấn đọc ngắn, được phép khi giữ cổng).

Bốn mắt kiểm ở pha 1 **và** pha 3 (người chạy đọc từ run; người đề nghị đọc từ sự kiện `Requested`).

### 18.3 Worker (`PrintDispatchHostedService` → `PrintDispatcher`)

1. **Khởi động:** kiểm cấu hình; §17.3 bước 2–4; rồi vào vòng lặp. Đăng ký luôn (mọi `Mode`); khi `Mode ≠ RawTcp` vòng lặp chỉ làm việc hết hạn và giám sát.
2. **Chọn lệnh:** mỗi `PrinterKey` một "làn" tuần tự (tối đa một kết nối mỗi máy in, [OPS] §2.5); lỗi một làn không chặn làn khác. Lệnh kế tiếp của làn: `Status IN (Queued, Waiting)`, `NextAttemptAtUtc ≤ now` (hoặc null), sắp theo `CreatedAtUtc`. Đánh thức bằng tín hiệu hoặc mỗi `Printing:Worker:PollIntervalSeconds`.
3. **Pha 1–3 nhận lệnh:** đọc trì hoãn (lệnh, tem, sự kiện phê duyệt, thu hồi, Study, payload run, trạng thái tạm dừng) → đánh giá lại ngoài giao dịch → không cho phép thì giao dịch ngắn `→ Cancelled` + kiểm toán; cho phép thì giao dịch ngắn: so lại (§18.1) và chưa tạm dừng, `→ Sending`, `AttemptCount + 1`, `LeaseUntilUtc`.
4. **Ngoài mọi giao dịch:** dựng ZPL từ `ContentJson` + `TemplateVersion` (phiên bản mẫu không còn trong mã → `Failed` "mẫu tem không còn được hỗ trợ"); SHA-256; ghi nhật ký `Dispatching`; mở `TcpClient` (thời gian chờ kết nối), nếu `StatusQuery` thì gửi `~HS` và đọc phản hồi (thời gian chờ trạng thái), gửi tem (thời gian chờ ghi), đóng; ghi nhật ký `Result`.
5. **Giao dịch ngắn ghi kết quả:** `PrintAttempts` + cập nhật `PrintJobs` theo §17.1 + `AuditEvents` (giới hạn tần suất cho `Print.Waiting`). Hết lịch thử lại hoặc quá hạn → `Failed`.
6. **Dừng êm:** nhận tín hiệu dừng thì không nhận lệnh mới; lệnh đang gửi tự kết thúc trong thời gian chờ kết nối + ghi (mặc định 5 + 10 s < 30 s `HostOptions.ShutdownTimeout`). Bị dừng cứng → bước 1 của lần sau chuyển `Uncertain`.
7. **Một tiến trình:** dựa trên giả định ADR-003 §4.5.7 (IIS một worker process, tắt overlapped recycle). Không dùng khóa phân tán. `LeaseUntilUtc` chỉ để chẩn đoán (lệnh `Sending` quá lease hiện cảnh báo trên trang Hàng đợi in).
8. **Thao tác người song song với worker:** mọi thao tác trên `PrintJobs` dùng `ConcurrencyToken` (EF) + trigger chuyển trạng thái. Xung đột → "Trạng thái lệnh in vừa thay đổi, hãy tải lại trang."

### 18.4 Giám sát

Bộ đếm và log có cấu trúc theo [OPS] §3.3. Thẻ sức khỏe riêng `print` (không thuộc `/healthz`; `/healthz` không đổi, AC-QR-28). Không lộ địa chỉ máy in trong phản hồi ẩn danh.

## 19. Thư viện QR cho chế độ `File` (đánh giá theo ADR-006)

Đường `RawTcp` **không** cần thư viện: máy in tự vẽ QR bằng `^BQ` (ZPL). Chỉ PDF tem của chế độ `File` cần ma trận QR.

| Lựa chọn | Giấy phép | Phụ thuộc | Đánh giá |
|---|---|---|---|
| **`Net.Codecrete.QrCodeGenerator` 3.2.x** | MIT | **Không có** (netstandard2.0, net6.0) | Trả ma trận module (`GetModule(x, y)`) và SVG; vẽ module dạng hình chữ nhật vector bằng `XGraphics` của PDFsharp 6.2.4, không cần ảnh raster. **Khuyến nghị** |
| `QRCoder` 1.8.1 | MIT | Đích net6.0/netstandard2.x kéo `System.Drawing.Common` (chỉ hỗ trợ Windows, gói bắc cầu thêm vào SCA) | Phổ biến hơn, nhưng phụ thuộc không cần thiết. Không chọn |
| `ZXing.Net` | Apache-2.0 | Lớn (mã hóa + giải mã nhiều loại mã) | Nhiều hơn mức cần. Không chọn cho sản phẩm. QC có thể dùng bộ giải mã độc lập trong thư mục QC để kiểm AC-QR-31 |
| Tự viết bộ mã hóa QR | – | – | Loại: rủi ro đúng đắn (Reed–Solomon, mặt nạ), không có lợi ích |
| Dựng QR trong trình duyệt (thư viện JS) | – | Thư viện JS mới + CSP | Loại: thêm bề mặt phía trình duyệt, tệp tem không còn do máy chủ quyết định |

Điều kiện khi thêm (TASK-046): CPM `Directory.Packages.props` + lock file; kiểm `license` trong nuspec **đúng phiên bản** được thêm (MIT); `dotnet list package --vulnerable --include-transitive` = 0; ghi vào danh mục SCA; chỉ Web tham chiếu. **PDFsharp giữ 6.2.4 (MIT)** theo ADR-006 §4.4: từ 6.5.0 đổi sang AGPL-3.0-only và kiểm giấy phép lúc chạy. TASK QR **không** được nâng PDFsharp. Nếu Project Owner không duyệt thư viện (PO-QR-25): chế độ `File` chỉ cung cấp `.zpl`, không có PDF.

Phiên bản và giấy phép trên là thông tin trang NuGet tại 26/12/2026 (NOT VERIFIED tại thời điểm cài đặt, phải kiểm lại).

## 20. Giao thức máy in và cấu hình

- `RawTcp` + `Zpl` qua cổng 9100 ([OPS] K1, §1.1). Mẫu tem cố định trong mã, có phiên bản (`TemplateVersion`), tham số kích thước (mm) và DPI (203/300). Một tem một lệnh `^XA…^XZ`, `^PQ1`. Trường dữ liệu: chế độ ASCII lọc theo danh sách cho phép (ASCII in được trừ `^`, `~`, `\`; bỏ dấu tiếng Việt, `Đ`→`D`; cắt độ dài); chế độ Unicode dùng `^CI28` + `^FH` (mã hóa hex) cho mọi trường ([OPS] §2.4). QR: `^BQN,2,<độ phóng>` + `^FDMA,<URL>^FS` (mức sửa lỗi M, chế độ nhập tự động; URL viết hoa để mã hóa được bằng chế độ alphanumeric, QR nhỏ hơn). Cú pháp chính xác theo tài liệu ZPL của hãng; developer khẳng định bằng golden file, QC kiểm quét được trên máy thật (NOT VERIFIED tới TASK-047).
- Hỏi trạng thái `~HS` trước khi gửi khi `StatusQuery=true`. Phản hồi không đọc được → `Waiting` với `StatusUnreadable` và Event Log gợi ý đặt `StatusQuery=false` cho model đó. Cờ trạng thái chỉ dùng: hết giấy, tạm dừng, mở đầu in, hết ribbon (NOT VERIFIED theo model).
- `Tspl`: giữ trong danh sách giá trị nhưng v1 báo lỗi khởi động "Ngôn ngữ máy in TSPL chưa được hỗ trợ" cho tới khi nhà máy xác nhận có máy TSPL (TASK riêng, cần golden file và máy thử riêng).
- `File`: tạo theo yêu cầu khi người dùng tải (PDF qua `LabelPdfRenderer`, `.zpl` qua `ZplLabelRenderer`), không ghi đĩa máy chủ. Vì vậy **bỏ** `Printing:File:OutputPath` của [OPS] §3.4 (bớt một thư mục phải cấp quyền; [OPS] N9 không còn cần).
- `Disabled` (mặc định): không mở kết nối nào; lệnh mới ở `Held`.
- Điều chỉnh bộ khóa [OPS] §3.4: thêm `Qr:Enabled` (mặc định `false`: ẩn và chặn ở máy chủ mọi handler đề nghị/phê duyệt/in, trả 404; tra cứu tem đã có vẫn chạy), `Printing:Label:TextMode` (`Ascii`/`Unicode`, mặc định `Ascii`), `Printing:Label:IncludeMetrics` (`true`), `Printing:File:FallbackEnabled` (`true`: in lại được chọn kênh Tệp khi `Mode=RawTcp`), `Printing:Journal:Path`, `Qr:Criteria:*` ([SPEC] §8), `Qr:Approval:*`. Mọi khóa kiểm lúc khởi động, lỗi nêu tên khóa, không in giá trị (ADR-004 §4.7).

## 21. Migration

- Một migration bổ sung `AddQrPrinting` (TASK-044): `CREATE TABLE` 7 bảng §14, chỉ mục §15, 22 trigger §16. **Không** `ALTER`, `DROP`, dựng lại bảng cũ, không UPDATE dữ liệu. TASK-045/046 không cần migration (nếu phát sinh cột mới: migration bổ sung riêng, cột nullable).
- `Down` (chỉ dùng trên bản sao, như mọi migration): gỡ trigger rồi bảng mới. Không có ở Production.
- Nâng cấp: tự chạy khi khởi động như hiện nay; sao lưu "trước triển khai" bắt buộc (ADR-004 §4.8). Test nâng cấp từ CSDL có dữ liệu ở bản nghiệm thu mới nhất (AC-QR-14).
- Cập nhật `deployment.md` §6.5.1 (bảng migration) và `backup-restore.md` §5 (hàng đợi in sau khôi phục): security-devops, trong TASK-044/045.

## 22. Rollback

| Mức | Cách | Hệ quả |
|---|---|---|
| R0 | `Printing:QueuePaused=true` hoặc `Printing:Mode=Disabled` (biến môi trường App Pool, khởi động lại) | Dừng gửi; phê duyệt vẫn chạy, lệnh mới ở `Held` |
| R1 | `Qr:Enabled=false` | Tắt toàn bộ luồng đề nghị/phê duyệt/in; dữ liệu giữ nguyên; tra cứu tem cũ vẫn chạy |
| R2 | Triển khai lại gói trước (ADR-004 §4.8) | Bảng mới bị bỏ qua (bản cũ không đọc); FK `RESTRICT` không ảnh hưởng vì bản cũ không xóa Study. Lệnh còn chờ không được gửi; khi nâng lại, lệnh quá hạn → `Failed`. Phải diễn tập trên bản sao (AC-QR-14) |
| R3 | Khôi phục bản sao trước triển khai | Mất dữ liệu sau thời điểm sao lưu; nhật ký in ngoài CSDL làm hàng đợi tự tạm dừng (§17.3) |

## 23. Chia TASK triển khai (đề xuất, **chưa giao**)

Điều kiện chung: Project Owner duyệt [SPEC], [CRIT] và §12–§25; TASK-033 không bị chặn bởi các TASK này (chúng là tính năng sau go-live, trừ TASK-043 làm được song song vì chỉ có Core).

| TASK | Vai trò | Phạm vi | AC | Phụ thuộc |
|---|---|---|---|---|
| TASK-043 | developer; qc-tester (+ msa-statistician đối chiếu) | Core: `QrEligibilityService`, tùy chọn tiêu chí, dấu vân tay, mã quy tắc, test theo fixture [CRIT] §9. Không DB, không UI | AC-QR-01..05 | [CRIT] APPROVED |
| TASK-044 | developer; qc-tester; security-devops (tài liệu); technical-writer | Migration `AddQrPrinting` + trigger; `QrApprovalService` (bốn mắt, `QR-P-NO-EXECUTOR`); tạo tem + lệnh `Held`/`FileReady`/`Queued` (chưa có worker); thu hồi; quyền mới; `Qr:Enabled`; khối "Tem QR" trên GR&R Kết quả; trang `/q/{mã}`; kiểm toán | AC-QR-06..18 | TASK-043; [SPEC] APPROVED. Nếu QC thấy quá lớn: tách trang tra cứu thành TASK-044B |
| TASK-045 | developer; qc-tester; security-devops | Worker, `RawTcpPrinterClient`, `ZplLabelRenderer` + golden file, máy in giả lập trong test, trạng thái/thử lại/`Uncertain`, hết hạn, tạm dừng, nhật ký in + tự tạm dừng, giám sát, cập nhật `backup-restore.md` | AC-QR-19..28 | TASK-044 |
| TASK-046 | developer; qc-tester; technical-writer | In lại, xác nhận, phát hành `Held`, trang Hàng đợi in, giới hạn tần suất, chế độ `File` (PDF + thư viện QR §19, `.zpl`), E2E | AC-QR-29..34 | TASK-045; PO-QR-25 (thư viện) |
| TASK-047 | security-devops (chủ trì); qc-tester | Máy in thật trong môi trường cô lập, tường lửa N2/N3, IIS `preloadEnabled`, diễn tập khôi phục có lệnh chờ | AC-QR-35..38 | TASK-046; TASK-033 (staging); thông tin nhà máy [SPEC] §10.3 |
| (tùy PO-QR-04) | msa-statistician | SPEC-ARR-AGREEMENT v1.0 + kiểm chứng AR&R với dữ liệu nhà máy; sau đó TASK mở `Arr.Enabled` | – | PO-QR-04 |
| (tùy PO-QR-09) | developer | Phương án N1 "nhận trách nhiệm run" (§15.4) | – | PO-QR-09 |

## 24. Rủi ro

| Rủi ro | Mức | Giảm thiểu |
|---|---|---|
| In tem "đạt" cho kết quả không còn đúng (dữ liệu đổi, thu hồi, cấu hình đổi) | Cao | Đánh giá lại ở mọi bước, kể cả ngay trước khi gửi (§18.3); so token ở pha 3 |
| In lặp (lỗi mạng giữa chừng, recycle, khôi phục CSDL) | Trung bình | Gửi nhiều nhất một lần, `Uncertain`; nhật ký in ngoài CSDL + tự tạm dừng (§17.3); mã tem ngẫu nhiên không bị cấp lại |
| Worker giữ cổng ghi khi gọi mạng → mọi người ghi bị chặn | Cao nếu xảy ra | Quy tắc §18.1; AC-QR-22 đo cổng trong lúc gọi socket; dây báo tĩnh |
| Sửa/xóa lịch sử in bằng công cụ ngoài | Thấp | Trigger §16 (gồm chống `UPDATE OR REPLACE` đổi khóa); quyền NTFS |
| Nhật ký in ngoài CSDL mất/không ghi được | Trung bình | Không ghi được dòng `Dispatching` → không gửi (lệnh ở `Waiting`, Event Log Error); khởi động không đọc được → tự tạm dừng |
| Tự tạm dừng dương tính giả | Thấp | Chỉ khi thiếu bản ghi tương ứng; Admin tiếp tục sau rà soát; AC-QR-25 có ca không khôi phục |
| Hàng đợi đứng sau recycle IIS | Thấp–Trung bình | `preloadEnabled` + Application Initialization (ADR-004 §4.1, bổ sung 26/12/2026) |
| Máy in thật khác giả lập (phông, DPI, `~HS`) | Trung bình | TASK-047 bắt buộc trước khi dùng thật; NOT VERIFIED tới lúc đó |
| Thư viện QR đổi giấy phép (như PDFsharp 6.5) | Thấp | Khóa phiên bản qua lock file; kiểm nuspec mỗi lần nâng (ADR-006 §4.3); đường `RawTcp` không phụ thuộc thư viện |
| Bảng mới tăng kích thước CSDL | Thấp | Vài KB mỗi tem; không lưu tệp tem |

## 25. NOT VERIFIED (bản chi tiết) và nhật ký sửa đổi

NOT VERIFIED: mọi hành vi trên máy in thật, mạng và IIS thật; mức hỗ trợ `~HS`, `^CI28`, kích thước QR quét được; `preloadEnabled` dưới ApplicationPoolIdentity; phiên bản/giấy phép thư viện QR tại lúc cài đặt; số trigger chính xác (39) phụ thuộc thiết kế cuối của developer, test tập tên mới là căn cứ.

Câu hỏi riêng của bản chi tiết (ngoài [SPEC] §10): **PO-QR-26** chấp thuận lược đồ §14 và một migration `AddQrPrinting`; **PO-QR-27** chấp thuận `Qr:Enabled=false` làm mặc định tới khi TASK-047 đạt; **PO-QR-28** chấp thuận nhật ký in ngoài CSDL và tự tạm dừng (§17.3) thay cho quy trình tay thuần túy. Khuyến nghị: **có** cả ba.

| Ngày | Người sửa | Mục | Nội dung | Loại |
|---|---|---|---|---|
| 26/12/2026 | solution-architect | Bảng trạng thái, §1 (ghi chú), §2 (ghi chú), §12–§25 (mới) | Bản chi tiết TASK-038 bước 2: lược đồ, trigger, trạng thái, worker, giao thức, thư viện QR, migration, rollback, chia TASK, xử lý Q9. §1–§11 giữ nguyên, chỉ thêm ghi chú | Bổ sung, Đề xuất |
