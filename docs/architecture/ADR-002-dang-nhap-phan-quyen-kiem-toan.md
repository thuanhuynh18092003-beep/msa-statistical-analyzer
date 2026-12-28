# ADR-002: Đăng nhập, phân quyền, nhật ký kiểm toán và giới hạn tần suất

| Mục | Nội dung |
|---|---|
| Trạng thái | **APPROVED** (Project Owner, 07/12/2026, theo khuyến nghị). Ghi chú 25/12/2026 (§4.5, §4.7, §12): không đổi quyết định; đánh giá đăng xuất ở trạng thái **Đề xuất — điều phối viên duyệt theo ủy quyền Project Owner**. Ghi chú 26/12/2026 (§4.6 quy tắc 2, `<> -1` từ TASK-041; tham chiếu quyền in QR mới, §12): không đổi quyết định. Ghi chú 27/12/2026 (§4.5 đăng xuất: giữ L0, chuyển điểm xem lại sang go-live; §4.7 kết quả TASK-033 phần cục bộ): không đổi quyết định, **Đề xuất** |
| Ngày đề xuất | 06/12/2026 |
| Người đề xuất | solution-architect |
| Nguồn | SP-02 (High) trong `TASK-027_Security_Performance_Report.md`; QC-RETEST-027B §4.3 ("bộ đọc bỏ chạy trước kiểm antiforgery") và §7.1, §7.4; DEV-FIX-027B §3.3, §7.6 |
| Liên quan | ADR-004 (HTTPS, khóa Data Protection), ADR-003 (giao dịch ghi), ADR-005 (trang mới không có script nội tuyến), ADR-007 (phê duyệt, in QR), TASK-034, TASK-035 |
| Project Owner duyệt | 07/12/2026: APPROVED toàn bộ theo khuyến nghị. PO-A1: chưa xác nhận mọi người dùng có tài khoản AD riêng → **Identity cục bộ**. PO-A2: 5 vai trò. PO-A3: Viewer **không** xuất PDF/Excel (chỉ xem trước/in). PO-A4: **chưa** giới hạn theo Study/bộ phận. PO-A5: nhật ký kiểm toán **không tự xóa**, tối thiểu bằng thời hạn lưu hồ sơ MSA. PO-A6: phê duyệt bốn mắt **bắt buộc**. PO-A7: **không** go-live trước khi xong TASK-034/035, chỉ chạy thử mạng giới hạn. |

## 1. Bối cảnh

- Ứng dụng chưa có đăng nhập. Bất kỳ máy nào truy cập được cổng đều có thể tạo/sửa/nhân bản/lưu trữ Study, nhập hoặc ghi đè dữ liệu đo,
  chạy phân tích và tải báo cáo. Không có dấu vết ai làm gì. Các mục ASVS L1 về xác thực, phiên, kiểm soát truy cập và nhật ký kiểm toán chưa đáp ứng (SP-02).
- `Program.cs` đã gọi `UseAuthorization()` nhưng chưa có scheme xác thực hay chính sách nào.
- **Rủi ro tài nguyên đã ghi nhận (QC-RETEST-027B §4.3):** `UploadRequestGuard` là authorization filter thứ tự 950, chạy **trước antiforgery (1000)**.
  Với `Content-Length` trong khoảng (8 MiB, 30.000.000 B], máy chủ đọc bỏ thân tối đa 30 giây rồi trả 413. Như vậy **bất kỳ ai** truy cập được máy chủ
  đều giữ được một kết nối tới 30 giây và gửi tới 30 MB mỗi request. Chưa có giới hạn số kết nối hay tần suất theo IP/người dùng.
  Đo của QC: 8 kết nối đọc bỏ đồng thời không ảnh hưởng `/Dashboard` (bộ nhớ dừng ở ~179 MB). Chưa đo hàng trăm kết nối.
- Bộ đệm xem trước GR&R (`GrrImportStore`, 32 MiB / 64 mục) dùng chung cho mọi người. Một người xem trước liên tục có thể đẩy bản xem trước của người khác ra sớm (QC §7.4).
- Run phân tích (`GrrAnalysisRun`, `ArrAnalysisRun`) và Study (`AnalysisStudy`) chưa có cột người thực hiện.
  `ReportRecord` đã có trong lược đồ nhưng xuất báo cáo hiện chưa ghi bản ghi (TASK-026 chưa làm).
- Thao tác hiện có (handler Razor Pages):

| Trang | GET | POST |
|---|---|---|
| Dashboard, Studies/Index, Studies/Details, GRR/Index, ARR/Index, Reports/Index | Xem | Studies/Index: `Duplicate`, `Archive` |
| Studies/Create, Studies/Edit | Form | Tạo, Sửa |
| GRR/Worksheet | Xem bảng; `Export` (csv/xlsx); `Template` | `Save`, `Validate`, `Analyze`, `Preview` (tải tệp), `Confirm` (nhập) |
| GRR/Results, GRR/History | Xem kết quả, lịch sử run | – |
| ARR/Worksheet | Xem bảng; `Download` (worksheet/mẫu) | `OnPost` (lưu trang), `Analyze` |
| ARR/Import | Form | `Preview` (tải tệp), `Confirm` |
| ARR/Results | Xem | – |
| Reports/Preview | Xem trước/In; `format=pdf`, `format=xlsx` (xuất) | – |

## 2. Yêu cầu và ràng buộc

1. Định danh **từng người** cho mọi thao tác ghi, phân tích, xuất báo cáo và (sau này) phê duyệt/in QR. Đây là điều kiện để hồ sơ MSA có giá trị khi đánh giá (truy vết người thực hiện).
2. Mọi kiểm tra quyền làm ở server. Ẩn nút trên giao diện chỉ để tiện dùng.
3. Mặc định từ chối: trang/handler mới không có khai báo quyền thì không ai (trừ khi được khai báo) dùng được.
4. Khóa tài khoản khi đoán mật khẩu; hết hạn phiên khi bỏ máy (máy dùng chung ở xưởng).
5. Nhật ký kiểm toán chỉ thêm, không sửa/xóa, gắn với Study và run.
6. Dữ liệu cũ không có người tạo vẫn hiển thị và dùng bình thường (cột nullable, không bịa người thực hiện).
7. Core không phụ thuộc ASP.NET. Infrastructure không đọc `HttpContext` trực tiếp.
8. Hoạt động trong LAN, không phụ thuộc Internet.

## 3. Các lựa chọn xác thực

| | A. Windows Authentication (Negotiate/Kerberos, AD nhà máy) | **B. ASP.NET Core Identity cục bộ (cookie)** | C. OIDC với IdP (Entra ID, ADFS, Keycloak) |
|---|---|---|---|
| Đăng nhập một lần (SSO) | Có, trên máy đã vào miền | Không, nhập tên/mật khẩu | Có, nếu IdP có SSO |
| Phụ thuộc | Máy chủ và máy khách vào miền AD; IT tạo nhóm | Không phụ thuộc | IdP nội bộ hoặc Internet (Entra) |
| Máy dùng chung ở xưởng (tài khoản Windows chung) | **Không định danh được từng người**; muốn đổi người phải đăng xuất Windows | Mỗi người đăng nhập ứng dụng riêng trên cùng máy | Phụ thuộc IdP; thường cần đăng xuất IdP |
| Công nhân không có tài khoản miền | Không dùng được | Dùng được | Không dùng được nếu IdP gắn với AD |
| Lưu mật khẩu trong ứng dụng | Không | Có (băm PBKDF2 của Identity) | Không |
| Khóa tài khoản, hết hạn phiên | AD quản lý khóa; phiên theo Windows | Có sẵn (`Lockout`, cookie sliding/absolute) | IdP quản lý |
| Quản trị người dùng | IT (AD) + ánh xạ nhóm → vai trò | Trong ứng dụng (cần trang quản trị) | IdP + ánh xạ claim |
| Lưu trữ ứng dụng | IIS hoặc Kestrel Negotiate (Windows); Linux/Docker cần keytab | Mọi nơi | Mọi nơi, cần HTTPS và đăng ký ứng dụng ở IdP |
| Thư viện mới | `Microsoft.AspNetCore.Authentication.Negotiate` (nếu không qua IIS) | `Microsoft.AspNetCore.Identity.EntityFrameworkCore` | `Microsoft.AspNetCore.Authentication.OpenIdConnect` |
| Công sức (ước lượng) | Thấp–trung bình nếu AD sẵn | Trung bình: trang đăng nhập, đổi mật khẩu, quản trị người dùng | Trung bình–cao, phụ thuộc IT |

D. Lai (Windows cho văn phòng + Identity cho xưởng): linh hoạt nhưng hai luồng đăng nhập, hai nơi quản lý người dùng. Không khuyến nghị ở giai đoạn đầu.

## 4. Quyết định đề xuất

### 4.1 Xác thực: lựa chọn B (ASP.NET Core Identity cục bộ, cookie), có điều kiện

- **Khuyến nghị B làm mặc định**, vì: (1) người nhập liệu ở xưởng thường dùng máy chung và có thể không có tài khoản miền riêng;
  (2) không phụ thuộc IT/AD để bắt đầu; (3) có sẵn khóa tài khoản và hết hạn phiên; (4) chạy được với mọi phương án lưu trữ ở ADR-004.
- **Đổi sang A** nếu Project Owner xác nhận: máy chủ và mọi máy khách đều vào miền **và** mọi người dùng, kể cả người nhập liệu, có tài khoản miền riêng
  và không dùng chung phiên Windows. **[Câu hỏi PO-A1]**
- Chỉ dùng giao diện đăng nhập Identity tối thiểu (tự viết bằng Razor Pages theo giao diện hiện có). Không dùng gói Identity UI mặc định
  (giao diện tiếng Anh, có script nội tuyến, nhiều trang không cần như đăng ký tự do, xác nhận email).
- **Không có đăng ký tự do.** Chỉ Quản trị tạo tài khoản.
- Phân quyền (4.3) **độc lập với scheme xác thực**: vai trò lưu trong CSDL ứng dụng, gắn với định danh người dùng. Nếu sau này đổi sang A hoặc C
  thì chỉ thay phần xác thực và ánh xạ định danh, ma trận quyền giữ nguyên.

### 4.2 Vai trò

| Mã vai trò | Tên hiển thị | Mô tả |
|---|---|---|
| `Admin` | Quản trị | Quản lý tài khoản, vai trò, mở khóa, xem nhật ký kiểm toán. **Không** tự động có quyền nghiệp vụ MSA (tách nhiệm) |
| `MsaEngineer` | Kỹ sư MSA | Tạo/sửa/nhân bản/lưu trữ Study, nhập dữ liệu, chạy phân tích, xuất báo cáo |
| `DataEntry` | Nhập liệu (công nhân/người đo) | Nhập/lưu Worksheet và nhập tệp cho Study đang mở; xem. Không tạo Study, không phân tích, không lưu trữ |
| `Approver` | Người phê duyệt | Xem, xuất báo cáo, phê duyệt/từ chối kết quả (chức năng tương lai), xem nhật ký kiểm toán của Study |
| `Viewer` | Người xem | Chỉ xem và in từ trang xem trước |

- Một người có thể có nhiều vai trò (ví dụ trưởng nhóm = `MsaEngineer` + `Approver`). Quyền là hợp của các vai trò.
- Ánh xạ vai trò → quyền **cố định trong mã** (có test, theo Git), không cấu hình trong CSDL ở giai đoạn này. Gán vai trò cho người thì lưu trong CSDL.

### 4.3 Quyền và ma trận

| Mã quyền | Thao tác (handler) | Admin | MsaEngineer | DataEntry | Approver | Viewer |
|---|---|:-:|:-:|:-:|:-:|:-:|
| `study.read` | Mọi trang GET xem: Dashboard, Studies, Details, GRR/ARR Index, Results, History, Reports/Index, Reports/Preview (xem và in) | ✓ | ✓ | ✓ | ✓ | ✓ |
| `study.create` | Studies/Create POST, Studies/Index `Duplicate` | – | ✓ | – | – | – |
| `study.edit` | Studies/Edit POST | – | ✓ | – | – | – |
| `study.archive` | Studies/Index `Archive` | – | ✓ | – | – | – |
| `worksheet.edit` | GRR/Worksheet `Save`, `Validate`; ARR/Worksheet `OnPost` | – | ✓ | ✓ | – | – |
| `worksheet.import` | GRR/Worksheet `Preview`, `Confirm`; ARR/Import GET/`Preview`/`Confirm` | – | ✓ | ✓ | – | – |
| `worksheet.export` | GRR/Worksheet `Export`, `Template`; ARR/Worksheet `Download` (dữ liệu đo thô và mẫu) | – | ✓ | ✓ | ✓ | – |
| `analysis.run` | GRR/Worksheet `Analyze`; ARR/Worksheet `Analyze` | – | ✓ | – | – | – |
| `report.export` | Reports/Preview `format=pdf`, `format=xlsx` | – | ✓ | – | ✓ | – **[PO-A3]** |
| `result.approve` | (Tương lai) Phê duyệt/từ chối một run. Không được phê duyệt run do chính mình chạy phân tích | – | – | – | ✓ | – |
| `qr.print` | (Tương lai, ADR-007) In lại/hủy nhãn QR có lý do. In lần đầu do hệ thống tự kích hoạt sau phê duyệt | – | ✓ | – | ✓ | – |
| `user.manage` | Tạo/khóa/mở khóa tài khoản, gán vai trò, đặt lại mật khẩu | ✓ | – | – | – | – |
| `audit.read` | Xem nhật ký kiểm toán | ✓ | – | – | ✓ | – |

Ghi chú:
- *(28/12/2026)* `result.approve` và `qr.print` ghi "(Tương lai)" ở bảng trên đã được thực hiện: phê duyệt ở TASK-044; mở, tải và in lại tem ở TASK-045, TASK-046. Thu hồi tem dùng quyền riêng `qr.revoke` (chỉ `Approver`), không dùng `qr.print`. Tem đầu tiên được tạo khi phê duyệt, không tự in. Bản hiệu lực: `SPEC-QR-PRINT-v1.0.md` §2.
- `DataEntry` sửa được dữ liệu **mọi** Study đang mở (chưa lưu trữ). Phân quyền theo từng Study/bộ phận chưa cần ở giai đoạn này. **[PO-A4]**
- Admin cần quyền nghiệp vụ thì gán thêm vai trò; mọi thao tác vẫn được ghi kiểm toán dưới tên người đó.
- Kiểm tra nghiệp vụ hiện có (Study đã lưu trữ, token cũ, dữ liệu chưa sẵn sàng…) giữ nguyên và chạy **sau** kiểm tra quyền.

### 4.4 Cơ chế thực thi (yêu cầu cho developer)

1. **Mặc định từ chối:** `FallbackPolicy = RequireAuthenticatedUser`. Chỉ trang đăng nhập, trang lỗi/`StatusCode`, tệp tĩnh và `/healthz` (ADR-004) được ẩn danh.
2. **Quyền theo handler:** Razor Pages **bỏ qua `[Authorize]` đặt trên từng handler method**. Vì vậy cần:
   - thuộc tính khai báo quyền trên **từng handler** (ví dụ `[RequirePermission("analysis.run")]`) và trên `OnGet` của trang;
   - một bộ lọc thực thi sau khi chọn handler (`IAsyncPageFilter`), trả 403 với trang tiếng Việt;
   - **test quét toàn bộ PageModel**: mọi handler `OnGet*`/`OnPost*` phải có khai báo quyền. Thiếu là test FAIL. Đây là chốt chặn "mặc định từ chối".
3. **Kiểm quyền phải chạy trước bộ đọc bỏ thân (`UploadRequestGuard`, thứ tự 950):**
   - Người chưa đăng nhập bị chặn ở middleware xác thực/ủy quyền (fallback policy), **trước** khi tới MVC filter, nên không bao giờ được đọc bỏ.
   - Với người đã đăng nhập nhưng thiếu quyền (ví dụ `Viewer` POST 9 MiB lên Worksheet), bộ lọc quyền theo handler ở bước 2 chạy sau 950.
     Vì vậy các trang nhận tệp (GRR/Worksheet, ARR/Import, ARR/Worksheet) phải có thêm **kiểm quyền cấp trang cho mọi POST**
     (yêu cầu `worksheet.edit` hoặc `worksheet.import` hoặc `analysis.run`, hợp của các quyền POST của trang), thực hiện ở middleware hoặc authorization filter có `Order < 950`.
   - Kết quả mong đợi: ẩn danh hoặc thiếu quyền gửi 9 MiB thì nhận 302/403 **ngay**, không bị đọc bỏ, không ghi log `[2701]` loại `BodySize`.
4. **Abstraction người dùng hiện hành:** interface `ICurrentUser` (UserId, UserName, DisplayName) đặt ở Core. Web hiện thực từ `HttpContext.User`.
   Infrastructure nhận qua DI để ghi người thực hiện và kiểm toán. Không truyền `ClaimsPrincipal` vào Infrastructure.
5. **Antiforgery** giữ nguyên trên mọi POST. Thêm POST đăng xuất có antiforgery. Không đăng xuất bằng GET.

### 4.5 Phiên, mật khẩu, khóa tài khoản

| Thiết lập | Giá trị đề xuất | Lý do |
|---|---|---|
| Cookie | `HttpOnly`, `Secure` (bắt buộc khi có HTTPS, ADR-004), `SameSite=Lax`, tên riêng của ứng dụng | ASVS V3 |
| Hết hạn khi không thao tác (sliding) | **30 phút**, cấu hình được | Máy dùng chung ở xưởng |
| Hết hạn tuyệt đối | **12 giờ** (một ca dài + dự phòng) | Bắt đăng nhập lại mỗi ca |
| "Ghi nhớ đăng nhập" | Không có | Máy dùng chung |
| Khóa tài khoản | Sai **5 lần** → khóa **15 phút**; áp dụng cả tài khoản Admin | Chống dò mật khẩu |
| Mật khẩu | Tối thiểu **10 ký tự**; không bắt buộc ký tự đặc biệt; chặn mật khẩu trùng tên đăng nhập | Theo hướng NIST SP 800-63B |
| Mật khẩu tạm | Admin đặt lại → người dùng **phải đổi** ở lần đăng nhập kế tiếp | |
| Đổi vai trò/khóa có hiệu lực | Trong ≤ **1 phút** (security stamp validation interval) | Thu hồi quyền nhanh |
| Tài khoản Admin đầu tiên | Tạo bằng lệnh một lần trên máy chủ (tham số dòng lệnh/biến môi trường dùng một lần), **không** có mật khẩu mặc định trong mã | |
| Vô hiệu hóa | Khóa mềm (`IsActive=false`), không xóa tài khoản vì nhật ký kiểm toán tham chiếu tới | Lưu trữ mềm |

Cookie đăng nhập được mã hóa bằng Data Protection. Khóa phải bền vững (ADR-004 §4.4), nếu không mọi người bị đăng xuất mỗi lần khởi động lại.

> **Ghi chú 25/12/2026 (solution-architect, TASK-039): đăng xuất không thu hồi cookie phía máy chủ.** Đề xuất — điều phối viên duyệt theo ủy quyền Project Owner.
>
> - **Hiện trạng (TASK-034):** POST đăng xuất gọi `SignInManager.SignOutAsync()`: trình duyệt nhận lệnh xóa cookie. Máy chủ không lưu phiên, nên một **bản sao** cookie lấy được trước lúc đăng xuất
>   vẫn hợp lệ tới khi hết hạn trượt 30 phút không thao tác (tối đa tới hạn tuyệt đối 12 giờ, nếu bản sao liên tục được dùng). Đổi vai trò, vô hiệu hóa, đặt lại mật khẩu, đổi mật khẩu, khóa do sai mật khẩu
>   thì đổi security stamp và vô hiệu **mọi** cookie trong ≤ 61 giây (đã kiểm ở TASK-034/DEV-FIX-034A). Bảng §4.5 không yêu cầu thu hồi khi đăng xuất.
> - **Đánh giá:** để lợi dụng, kẻ tấn công phải có bản sao cookie: cookie là `HttpOnly` (script không đọc được), `Secure` qua HTTPS, `SameSite=Lax`. CSP ADR-005 không cho script nội tuyến.
>   Còn lại là truy cập vật lý vào hồ sơ trình duyệt hoặc phần mềm độc hại trên máy trạm. Kịch bản máy dùng chung ở xưởng (§6) **được** xử lý: sau đăng xuất, trình duyệt không còn cookie,
>   người kế tiếp không dùng lại được phiên. Mức rủi ro: **thấp (S4)**, như QC-TASK-034 mục 4.
> - **Phương án:**
>
>   | | Cách làm | Ưu | Nhược |
>   |---|---|---|---|
>   | **L0. Giữ như hiện tại** | Không đổi | Không tốn công; đúng §4.5 | Bản sao cookie còn hiệu lực ≤ 30 phút không thao tác |
>   | L1. Đổi security stamp khi đăng xuất | `UpdateSecurityStampAsync` trong POST đăng xuất | ~10 dòng mã, không lược đồ mới | Đăng xuất ở một máy đăng xuất **mọi** máy của người đó trong ≤ 61 s; mỗi lần đăng xuất là một lần ghi CSDL |
>   | L2. Kho phiên phía máy chủ (`ITicketStore`, bảng phiên) | Thu hồi đúng phiên | Thu hồi chính xác, có danh sách phiên | Bảng mới, ghi CSDL mỗi lần làm mới cookie, thêm việc dọn phiên; lớn so với rủi ro |
>
> - **Khuyến nghị: L0**, ghi vào danh sách hạn chế đã biết trong hướng dẫn quản trị (technical-writer). Quản trị cần chấm dứt mọi phiên của một tài khoản ngay thì dùng "Vô hiệu hóa" hoặc "Đặt lại mật khẩu" (≤ 61 s).
>   Xem lại ở đánh giá bảo mật TASK-033. Chuyển sang **L1** (một DEV-FIX nhỏ) nếu: có yêu cầu kiểm định/khách hàng về thu hồi phiên khi đăng xuất, hoặc nhà máy cho phép truy cập ứng dụng từ ngoài VLAN sản xuất.
>
> - **Bổ sung 27/12/2026 (solution-architect; Đề xuất — điều phối viên duyệt theo ủy quyền Project Owner).**
>   - TASK-033 phần cục bộ (nghiệm thu 27/12/2026) không có hạng mục đánh giá thu hồi phiên.
>   - Chưa có điều kiện nào để chuyển sang L1: truy cập vẫn chỉ trong VLAN sản xuất (`deployment.md` §9) và chưa có yêu cầu kiểm định.
>   - **Giữ L0.** Điểm xem lại chuyển sang lúc go-live. security-devops thêm vào `go-live-checklist.md` một dòng có chỗ ký: "Truy cập chỉ từ VLAN sản xuất; không có yêu cầu kiểm định về thu hồi phiên khi đăng xuất → giữ L0". Không xác nhận được dòng này thì mở DEV-FIX L1 trước go-live.
>   - Hạn chế này đã ghi ở `deployment.md` §6.5.3. technical-writer đưa vào hướng dẫn quản trị.

### 4.6 Nhật ký kiểm toán

**Bảng mới `AuditEvents`** (migration bổ sung):

| Cột | Kiểu | Ghi chú |
|---|---|---|
| `Id` | Guid | |
| `OccurredAtUtc` | DateTime | Giờ máy chủ, UTC |
| `UserId` | string? | Null cho sự kiện hệ thống hoặc đăng nhập thất bại với tên không tồn tại |
| `UserName` | string | Bản chụp tên đăng nhập tại thời điểm đó (giữ nguyên nếu người dùng đổi tên) |
| `Action` | string (≤ 50) | Ví dụ `Study.Create`, `Study.Edit`, `Study.Duplicate`, `Study.Archive`, `Worksheet.Save`, `Worksheet.ImportConfirm`, `Analysis.Run`, `Analysis.ReuseRun`, `Report.Export`, `Auth.Login`, `Auth.LoginFailed`, `Auth.Lockout`, `Auth.Logout`, `User.Create`, `User.RoleChange`, `User.Lock`, `Access.Denied` |
| `Outcome` | string | `Success`, `Denied`, `Failed` |
| `StudyId` | Guid? | |
| `RunId` | Guid? | Run GR&R/AR&R liên quan |
| `DatasetVersion` | long? | |
| `Details` | string (JSON, ≤ 4 KB) | Tóm tắt: số dòng nhập, định dạng tệp, trường cấu hình đã đổi (tên trường, giá trị cũ/mới **của cấu hình**). **Không** ghi giá trị đo, nội dung tệp hay mật khẩu |
| `ClientIp` | string? | Sau proxy cần cấu hình Forwarded Headers đúng (ADR-004) |
| `CorrelationId` | string | `HttpContext.TraceIdentifier` (trùng "Mã yêu cầu" trên trang lỗi) |

Quy tắc:
1. Sự kiện nghiệp vụ được ghi **trong cùng giao dịch** với thao tác ghi. Giao dịch rollback thì không có sự kiện "Success" giả.
   Sự kiện `Denied`/`Failed` ghi ngoài giao dịch nghiệp vụ, có giới hạn tần suất như `RequestLimitLogger`.
2. **Chỉ thêm:** không có API sửa/xóa. Migration tạo trigger SQLite `BEFORE UPDATE`/`BEFORE DELETE ON AuditEvents` → `RAISE(ABORT)`.
   *(Ghi chú 26/12/2026: thêm `TR_AuditEvents_NoReplace` (`BEFORE INSERT`, chặn chèn trùng `Id` hoặc trùng rowid) từ DEV-FIX-035A; từ TASK-041 điều kiện rowid là `NEW.rowid <> -1` (trước: `> 0`), để chặn cả `REPLACE` theo rowid 0 hoặc âm (QS-2 của QC-DEV-FIX-053). −1 là giá trị SQLite dùng cho rowid tự cấp trong trigger `BEFORE INSERT`, nên vẫn là điểm mù đã chấp nhận (quyết định 1 của DEV-FIX-053).)*
3. Phân tích dùng lại run cũ (cùng snapshot) ghi `Analysis.ReuseRun` với `RunId` của run cũ. `ExecutedByUserId` của run cũ **không đổi**.
4. Đọc: trang "Nhật ký kiểm toán" (lọc theo thời gian, người, Study, hành động; phân trang) cho `audit.read`, và tab "Lịch sử thao tác" trong Study Details.
5. Lưu giữ: **không tự xóa**. Thời hạn tối thiểu bằng thời hạn lưu hồ sơ MSA của nhà máy. **[PO-A5]**
6. Bảng kiểm toán nằm trong cùng tệp SQLite, nên được sao lưu cùng dữ liệu (ADR-004).

**Cột người thực hiện (bổ sung, nullable):**

| Bảng | Cột mới | Ghi khi |
|---|---|---|
| `AnalysisStudies` | `CreatedByUserId`, `UpdatedByUserId` | Tạo; mỗi lần sửa/lưu dữ liệu |
| `GrrAnalysisRuns`, `ArrAnalysisRuns` | `ExecutedByUserId` | INSERT run. **Không bao giờ UPDATE** (snapshot bất biến) |
| `ReportRecords` | `GeneratedByUserId` | Khi TASK-026 ghi bản ghi phiên bản báo cáo |

**Dữ liệu cũ:** cột null hiển thị "Không xác định (trước khi có đăng nhập)". Không gán người thực hiện giả, không backfill.
Migration ghi một `AuditEvent` hệ thống `System.AuthEnabled` để đánh dấu mốc từ đó dữ liệu có người thực hiện.

### 4.7 Giới hạn tần suất và kết nối

Dùng middleware rate limiting có sẵn trong ASP.NET Core (`Microsoft.AspNetCore.RateLimiting`, thuộc shared framework, **không thêm gói**).
Khóa phân vùng: **UserId** nếu đã đăng nhập, ngược lại **IP**.

| Chính sách | Áp dụng | Giới hạn đề xuất | Khi vượt |
|---|---|---|---|
| `login` | POST đăng nhập | 10 lần / 5 phút / IP (bổ sung cho khóa tài khoản) | 429, trang tiếng Việt |
| `upload` | POST `Preview` GR&R/AR&R | Đồng thời 1 / người; 20 lần / phút / người | 429 |
| `analysis` | POST `Analyze` | Đồng thời 1 / người; toàn hệ thống tối đa `max(2, số nhân CPU / 2)` phân tích chạy cùng lúc (ADR-003) | 429 hoặc xếp hàng ngắn (≤ 10 s) rồi 429 |
| `global` | Mọi request | 300 request / phút / phân vùng | 429 |
| Đọc bỏ thân | `UploadRequestGuard` | Tối đa **4** request đọc bỏ cùng lúc toàn máy chủ; quá mức thì trả 413 ngay **không đọc bỏ** (máy khách có thể thấy lỗi kết nối) | |

Ở tầng máy chủ web (ADR-004): Kestrel `MaxConcurrentConnections` (đề xuất 500), `MinRequestBodyDataRate` giữ mặc định 240 B/s, thời gian chờ 5 s.
Nếu chạy IIS in-process thì giới hạn Kestrel không áp dụng; dùng giới hạn của IIS (`maxConnections` của site, Dynamic IP Restrictions nếu IT cho phép).
Mọi con số trong bảng là **đề xuất ban đầu**; security-devops đo lại trên máy chủ thật (TASK-033) rồi chỉnh.

> **Ghi chú 25/12/2026 (solution-architect, TASK-039; không đổi quyết định).** Dòng `global` ghi "Mọi request", nhưng hiện thực TASK-034 (được điều phối viên chấp nhận ngày 21/12/2026, quyết định (6))
> chỉ áp giới hạn chung cho **trang Razor và yêu cầu không khớp endpoint**. Miễn giới hạn: tệp tĩnh (`MapStaticAssets`), `/healthz`, và lần chạy lại để dựng trang lỗi
> (`IStatusCodeReExecuteFeature`/`IExceptionHandlerFeature`) (`src/MSA.Analyzer.Web/Hosting/RateLimiting.cs`, `IsGloballyLimited`). Văn bản hiệu lực của dòng `global` là:
> "Trang Razor và yêu cầu không khớp endpoint; không áp cho tệp tĩnh, `/healthz` và trang lỗi dựng lại".
> Lý do chấp nhận: một trang có 5–10 tệp tĩnh. Nếu đếm cả tệp tĩnh, 300/phút tương đương 30–60 lần mở trang/phút, dễ chặn nhầm người dùng thật khi có bộ đệm nguội.
> Nếu đếm trang lỗi thì trang 429 cũng bị 429. `/healthz` do giám sát gọi mỗi phút. Rủi ro còn lại: tệp tĩnh không bị giới hạn tần suất. Chấp nhận được: tệp tĩnh không chạm CSDL,
> có nén sẵn, và vẫn chịu giới hạn kết nối của Kestrel/IIS (`MaxConcurrentConnections`). Số đo trên máy chủ thật để ở TASK-033.
>
> **Bổ sung 27/12/2026 (sau TASK-033 phần cục bộ; không đổi quyết định).**
> 1. Công cụ tự động dùng chung một tài khoản sẽ chịu chung phân vùng `global` (300/phút) và `analysis` (1 phân tích đồng thời) (F-033-07). Ở diễn tập: bộ tạo tải khi sao lưu (B1a) nhận 429; PERF-05 phải nới `RateLimiting__*` mới đo được.
>    Đây là hành vi đúng. Mỗi công cụ tự động dùng **tài khoản riêng**, hoặc chỉ gọi `/healthz` (được miễn). Không nới giới hạn ở Production để phục vụ công cụ.
> 2. Văn bản hiệu lực của dòng `global` (ghi chú 25/12/2026) giữ nguyên: miễn tệp tĩnh, `/healthz` và trang lỗi dựng lại.
> 3. Số đo trên LAN và máy chủ thật vẫn NOT VERIFIED (chờ TASK-033 phần máy chủ thật).

Bộ đệm xem trước GR&R: sau khi có đăng nhập, khóa bản xem trước gắn thêm UserId (người A không xác nhận được bản xem trước của người B).
Thêm hạn mức mỗi người ≤ 4 bản xem trước, để một người không đẩy bản của người khác ra khỏi bộ đệm.

## 5. Hệ quả

- Thư viện mới: `Microsoft.AspNetCore.Identity.EntityFrameworkCore` (lựa chọn B). Rate limiting có sẵn trong framework.
- Migration bổ sung: các bảng Identity (`AspNetUsers`, `AspNetRoles`, `AspNetUserRoles`, `AspNetUserClaims`, `AspNetUserLogins`, `AspNetUserTokens`, `AspNetRoleClaims`), `AuditEvents` + trigger, các cột nullable ở 4.6.
  `AnalyzerDbContext` kế thừa `IdentityDbContext` hoặc dùng DbContext riêng cho Identity trên cùng tệp CSDL (developer chọn, nêu lý do trong báo cáo; cả hai đều không đổi bảng hiện có).
- Trang mới: Đăng nhập, Đăng xuất, Đổi mật khẩu, Quản trị người dùng, Nhật ký kiểm toán, 403 tiếng Việt, 429 tiếng Việt. Tất cả tuân thủ ADR-005 (không script/style nội tuyến).
- Thanh trên cùng hiển thị người đang đăng nhập và nút Đăng xuất. Ẩn nút không có quyền (chỉ để tiện dùng, server vẫn kiểm).
- Mọi test HTTP và test PageModel hiện có (trong tổng 195 test của DEV-FIX-027B) phải chạy với người dùng đã đăng nhập. Cần helper test tạo người dùng theo vai trò. Đây là thay đổi lớn của bộ test, nên làm trong cùng TASK.
- Bộ E2E của QC phải thêm bước đăng nhập. QC cập nhật bộ E2E của mình (thuộc thư mục QC).

## 6. Rủi ro và giảm thiểu

| Rủi ro | Mức | Giảm thiểu |
|---|---|---|
| Sót handler không kiểm quyền | Cao | Fallback policy + test quét mọi handler (4.4.2) + ma trận test HTTP vai trò × handler |
| Bộ đọc bỏ thân vẫn bị người thiếu quyền/ẩn danh lợi dụng | Trung bình | 4.4.3 + giới hạn 4 lượt đọc bỏ đồng thời (4.7) + test |
| Mất khóa Data Protection → mọi người bị đăng xuất, form mở dở bị lỗi 400 | Trung bình | ADR-004 §4.4 (khóa bền vững) phải xong **trước** TASK-034 |
| Cookie gửi qua HTTP trong LAN bị nghe lén | Trung bình | HTTPS (ADR-004) trước khi đưa đăng nhập vào dùng thật; `Secure` bắt buộc |
| Kiểm toán làm chậm thao tác ghi | Thấp | Một INSERT nhỏ trong giao dịch đã có. Đo lại PERF-05 |
| Quên mật khẩu Admin duy nhất | Trung bình | Bắt buộc ≥ 2 tài khoản Admin; quy trình khôi phục bằng lệnh trên máy chủ (ghi trong tài liệu vận hành) |
| Máy dùng chung không đăng xuất | Trung bình | Hết hạn sau 30 phút không thao tác; tên người đăng nhập hiển thị rõ trên mọi trang |
| Nhật ký chứa dữ liệu cá nhân (tên người dùng, IP) | Thấp | Chỉ người có `audit.read` xem; không ghi giá trị đo; thời hạn lưu do PO quyết |
| Đổi sang Windows Auth sau này | Thấp | Phân quyền độc lập scheme (4.1); `UserId` lưu dạng chuỗi |

## 7. Kế hoạch thực hiện / chuyển đổi

Điều kiện trước: ADR-002 APPROVED; ADR-004 §4.3 (HTTPS) và §4.4 (Data Protection) đã làm (TASK-032); câu hỏi PO-A1 đến PO-A5 đã trả lời.

1. **TASK-034 (developer): Xác thực + phân quyền + giới hạn tần suất.** Identity, trang đăng nhập/đăng xuất/đổi mật khẩu/quản trị người dùng, `ICurrentUser`,
   fallback policy, thuộc tính và bộ lọc quyền theo handler, kiểm quyền trước `UploadRequestGuard`, rate limiting, giới hạn đọc bỏ đồng thời,
   gắn UserId vào bộ đệm xem trước, lệnh tạo Admin đầu tiên, cập nhật toàn bộ test.
2. **TASK-035 (developer): Nhật ký kiểm toán + cột người thực hiện.** Bảng `AuditEvents` + trigger, ghi sự kiện trong giao dịch, cột nullable, trang xem nhật ký, hiển thị người thực hiện trên Kết quả/Lịch sử.
3. qc-tester: ma trận vai trò × handler, khóa tài khoản, hết hạn phiên, kiểm toán, dữ liệu cũ, đọc bỏ thân, 429.
4. security-devops: đo lại giới hạn tần suất trên máy chủ thử (TASK-033), kiểm cookie `Secure` qua HTTPS.
5. technical-writer: hướng dẫn đăng nhập, đổi mật khẩu, quản trị người dùng, bảng vai trò.

Triển khai lên máy chủ: sao lưu trước (ADR-004), triển khai, Admin tạo tài khoản cho người dùng **trước** ngày bật cho toàn nhà máy.

## 8. Rollback

- Triển khai lại gói phát hành trước (ADR-004 §4.8). Bảng và cột mới là bổ sung, nullable; bản cũ không đọc chúng nên vẫn chạy được trên CSDL mới.
  **Phải diễn tập** trong TASK-033 (chạy bản cũ trên bản sao CSDL đã có migration mới). Đây là điểm NOT VERIFIED.
- Sự kiện kiểm toán ghi trong thời gian chạy bản mới vẫn còn trong CSDL; không xóa.
- Không có cờ cấu hình "tắt đăng nhập" ở Production. Cờ như vậy là lỗ hổng tiềm ẩn.

## 9. Tiêu chí kiểm chứng

1. Truy cập ẩn danh: mọi trang (trừ đăng nhập, lỗi, tĩnh, `/healthz`) chuyển hướng về đăng nhập (GET) hoặc 401/302 (POST). Không có dữ liệu Study trong phản hồi.
2. Test quét handler: 100% handler có khai báo quyền. Thêm thử một handler không khai báo thì test FAIL (QC kiểm bằng mutation).
3. Ma trận HTTP: mỗi ô của bảng 4.3 (5 vai trò × mỗi handler) có test; ô "–" trả **403** và **không thay đổi CSDL**; ô "✓" thực hiện được.
4. Ẩn danh và `Viewer` POST 9 MiB lên GRR/Worksheet `Preview` và ARR/Import `Preview`: nhận 302/403 trong < 1 s, không có dòng log `[2701]` `BodySize`.
5. Sai mật khẩu 5 lần → khóa 15 phút (đăng nhập đúng mật khẩu cũng bị từ chối); sau 15 phút đăng nhập được. Kiểm bằng đồng hồ giả.
6. Không thao tác 30 phút → phải đăng nhập lại; quá 12 giờ → phải đăng nhập lại dù có thao tác. Kiểm bằng đồng hồ giả.
7. Khóa tài khoản/đổi vai trò khi người dùng đang đăng nhập: có hiệu lực ở request kế tiếp sau ≤ 1 phút.
8. Mỗi thao tác ở bảng 4.3 thành công tạo đúng 1 `AuditEvent` với `UserId`, `StudyId`, `RunId` (nếu có). Thao tác thất bại do lỗi nghiệp vụ không tạo sự kiện `Success`.
9. `UPDATE`/`DELETE` trên `AuditEvents` bằng SQL trực tiếp bị từ chối (trigger).
10. Run mới có `ExecutedByUserId`. Run cũ (CSDL trước nâng cấp) vẫn mở được, hiển thị "Không xác định (trước khi có đăng nhập)".
11. Vượt giới hạn tần suất trả 429 trang tiếng Việt. 5 lượt đọc bỏ đồng thời: lượt thứ 5 bị từ chối ngay.
12. Toàn bộ hồi quy PASS, 0 SKIP; E2E của QC PASS sau khi thêm bước đăng nhập; 0 vi phạm CSP trên các trang mới.
13. Cookie đăng nhập có `Secure; HttpOnly; SameSite=Lax` khi chạy HTTPS (kiểm trên máy chủ thử).

## 10. Giả định và câu hỏi cho Project Owner

Giả định: ≤ 50 tài khoản, ≤ 20 người dùng đồng thời; một nhà máy, chưa cần phân quyền theo bộ phận/dây chuyền.

- **PO-A1:** Nhà máy có AD và **mọi** người dùng (kể cả người nhập liệu ở xưởng) có tài khoản miền riêng, không dùng chung máy Windows?
  Khuyến nghị: nếu không chắc chắn → **Identity cục bộ (B)**.
- **PO-A2:** Chấp thuận 5 vai trò ở 4.2 (có vai trò `DataEntry`)? Khuyến nghị: **có**.
- **PO-A3:** `Viewer` có được xuất PDF/Excel không? Khuyến nghị: **không**, chỉ xem trước và in.
- **PO-A4:** Có cần giới hạn người nhập liệu theo Study/bộ phận không? Khuyến nghị: **chưa**, xem lại sau 3 tháng dùng thật.
- **PO-A5:** Thời hạn lưu nhật ký kiểm toán? Khuyến nghị: **không tự xóa**, tối thiểu bằng thời hạn lưu hồ sơ MSA của nhà máy.
- **PO-A6:** Phê duyệt bốn mắt (người chạy phân tích không tự phê duyệt)? Khuyến nghị: **bắt buộc**.
- **PO-A7:** Có cho dùng thật (go-live) trước khi xong TASK-034/035 không? Khuyến nghị: **không**; chỉ chạy thử trong mạng giới hạn.

## 11. NOT VERIFIED

- Thứ tự thực thi giữa fallback policy (middleware), authorization filter `Order < 950` và `UploadRequestGuard` mới là phân tích từ tài liệu ASP.NET Core; phải chứng minh bằng test (tiêu chí 4).
- Giới hạn tần suất chưa đo trên LAN thật; con số là ban đầu.
- Hành vi Windows Authentication (nếu chọn A) chưa thử trong miền của nhà máy.
- Chạy bản cũ trên CSDL đã có migration Identity/kiểm toán chưa diễn tập.

## 12. Nhật ký sửa đổi

| Ngày | Người sửa | Mục | Nội dung | Loại | Căn cứ |
|---|---|---|---|---|---|
| 25/12/2026 | solution-architect | §4.7 (ghi chú sau bảng) | Văn bản hiệu lực của dòng `global`: chỉ trang Razor và yêu cầu không khớp endpoint; miễn tệp tĩnh, `/healthz`, trang lỗi dựng lại (khớp hiện thực TASK-034) | Ghi chú, không đổi quyết định | Quyết định 21/12/2026 (TASK-034 Pending QC, điểm 6) |
| 26/12/2026 | solution-architect | §4.6 quy tắc 2 (ghi chú) | `TR_AuditEvents_NoReplace` dùng điều kiện rowid `<> -1` từ TASK-041 (QS-2) | Ghi nhận hiện trạng đã nghiệm thu, không đổi quyết định | `TASK-041_Development_Report.md` §6; nghiệm thu TASK-041 26/12/2026 |
| 26/12/2026 | solution-architect | §4.3 (tham chiếu, không sửa bảng) | Đề xuất ba quyền mới cho in QR: `qr.revoke` (Approver), `printqueue.read` (Admin, MsaEngineer, Approver), `printqueue.manage` (Admin); `qr.print` thêm thao tác xác nhận/phát hành/tải tệp tem. Chi tiết ở `SPEC-QR-PRINT-v1.0.md` §2 và ADR-007 §13. Bảng §4.3 chỉ được sửa khi đặc tả được duyệt | Đề xuất | TASK-038 bước 2 |
| 25/12/2026 | solution-architect | §4.5 (ghi chú sau bảng) | Đánh giá "đăng xuất không thu hồi cookie phía máy chủ": S4, khuyến nghị L0 (giữ), điều kiện chuyển L1 | Đánh giá, Đề xuất — điều phối viên duyệt theo ủy quyền Project Owner | QC-TASK-034 phát hiện ngoài phạm vi mục 4; quyết định 25/12/2026 |
| 27/12/2026 | solution-architect | §4.5 (bổ sung sau đánh giá đăng xuất) | TASK-033 phần cục bộ không xem lại; giữ L0; điểm xem lại chuyển sang `go-live-checklist.md` (security-devops) | Ghi chú, Đề xuất | `TASK-033_Nghiem_thu.md`; quyết định 21/12/2026 (hẹn ghi chú ADR-002) |
| 27/12/2026 | solution-architect | §4.7 (bổ sung sau ghi chú 25/12/2026) | Công cụ tự động dùng chung tài khoản chịu chung giới hạn (F-033-07); miễn giới hạn cho tệp tĩnh và `/healthz` giữ nguyên | Ghi chú, không đổi quyết định | `TASK-033_Development_Report.md` (F-033-07); `backup-restore.md` §6.1 B1a |
| 28/12/2026 | solution-architect | §4.3 (ghi chú sau bảng) | `result.approve`, `qr.print` đã thực hiện; thu hồi tem dùng `qr.revoke` | Ghi nhận hiện trạng đã nghiệm thu, không đổi quyết định | SPEC-QR-PRINT v1.1 §2 (duyệt 26/12/2026); nghiệm thu TASK-044..046 |
