# ADR-007: Hệ thống in QR tự động khi kết quả đạt: hướng kiến trúc sơ bộ

| Mục | Nội dung |
|---|---|
| Trạng thái | **APPROVED (hướng kiến trúc), Project Owner 07/12/2026, theo khuyến nghị.** Chỉ chốt **hướng**: xây trong solution này hay tách dịch vụ, và số phận repo `calibration-management-system`. Thiết kế chi tiết chờ đặc tả nghiệp vụ (TASK-038) |
| Ngày đề xuất | 06/12/2026 |
| Người đề xuất | solution-architect |
| Nguồn | CLAUDE.md "Giai đoạn sau: hệ thống in QR tự động khi kết quả đạt (cần đặc tả trước khi code)"; `D:\thuancoder\calibration-management-system\PROJECT_CONTEXT.md` |
| Liên quan | ADR-002 (phê duyệt, quyền `qr.print`, kiểm toán), ADR-003 (outbox trong cùng CSDL), ADR-004 (mạng tới máy in), TASK-038 |
| Project Owner duyệt | 07/12/2026: duyệt **hướng** theo khuyến nghị. PO-Q1: hướng A (mô-đun trong solution này, outbox). PO-Q2: dừng/đóng băng `calibration-management-system`, không gộp mã. PO-Q3: đặc tả QR (TASK-038) song song với TASK-034/035, chỉ tài liệu. Thiết kế chi tiết vẫn chờ đặc tả TASK-038. |

## 1. Bối cảnh

- Yêu cầu: khi kết quả MSA "đạt", hệ thống tự in nhãn QR (gắn lên thiết bị đo/hồ sơ).
- Hiện trạng liên quan:
  - Phân loại GR&R đã duyệt (`acceptance-classification-v1.0`): `Passed`, `C.Passed`, `Failed`, `Not Evaluated`. AR&R có quyết định riêng.
  - Chưa có luồng phê duyệt. Trạng thái `Reported` chưa được mã nào đặt (DEV-FIX-027A §7.7).
  - Run là snapshot bất biến; run cũ trở thành "Kết quả lịch sử" khi token đổi.
- Repo `D:\thuancoder\calibration-management-system` mới chỉ có `PROJECT_CONTEXT.md` (NestJS + Next.js + PostgreSQL + Prisma, quản lý thiết bị/hiệu chuẩn/chứng chỉ, RBAC theo bộ phận).
  Chưa có mã. Miền nghiệp vụ là quản lý hiệu chuẩn, liên quan nhưng **khác** phân tích MSA.

## 2. Các câu hỏi đặc tả phải trả lời trước khi thiết kế chi tiết (TASK-038)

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
