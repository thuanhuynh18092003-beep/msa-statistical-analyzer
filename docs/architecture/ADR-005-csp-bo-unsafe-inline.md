# ADR-005: Content Security Policy bỏ `'unsafe-inline'`

| Mục | Nội dung |
|---|---|
| Trạng thái | **APPROVED** (Project Owner, 07/12/2026, theo khuyến nghị) |
| Ngày đề xuất | 06/12/2026 |
| Người đề xuất | solution-architect |
| Nguồn | SP-03 (giai đoạn 2); DEV-FIX-027A §3 SP-03 và §7.4; QC-RETEST-027B §8 ("CSP còn `unsafe-inline`") |
| Liên quan | ADR-002 (trang đăng nhập/quản trị mới), ADR-006 (nâng thư viện JS), TASK-036 |
| Project Owner duyệt | 07/12/2026: APPROVED theo khuyến nghị. PO-C1: lựa chọn A (chuyển script ra tệp), không dùng nonce. |

## 1. Bối cảnh

CSP hiện tại do `Hosting/SecurityHeaders.cs` phát cho mọi phản hồi:

```text
default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self';
connect-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'
```

`'unsafe-inline'` vô hiệu hóa phần lớn tác dụng chống XSS của CSP: nếu một lỗi mã hóa đầu ra lọt qua, script chèn vào vẫn chạy.
Hiện Razor mã hóa đầu ra đúng và JSON cho Chart.js đã được thoát (SEC-03 đạt). CSP chặt là **lớp phòng thủ thứ hai**.

**Kiểm kê mã nội tuyến trong `src/MSA.Analyzer.Web/Pages` (06/12/2026, đọc mã):**

| Tệp | Loại | Ghi chú |
|---|---|---|
| `Shared/_Layout.cshtml` | `<script type="importmap"></script>` rỗng | Mẫu dự án mặc định, không dùng. Importmap nội tuyến cũng chịu CSP |
| `Studies/_StudyForm.cshtml` | 1 khối `<script>` | Logic form tạo/sửa Study |
| `Studies/Index.cshtml` | `onsubmit="return confirm(...)"` | Xác nhận lưu trữ |
| `GRR/Worksheet.cshtml` | 1 khối `<script>` + 2 thuộc tính `style` | Gồm chặn phía trình duyệt BUG-013/016 (đếm trường, kích thước tệp) |
| `GRR/Results.cshtml` | 1 khối `<script>` (vẽ Chart.js) + `<script type="application/json">` | Khối JSON là dữ liệu, không bị CSP chặn |
| `ARR/Worksheet.cshtml` | 1 khối `<script>` | |
| `ARR/Import.cshtml` | 1 khối `<script>` | Chặn phía trình duyệt kích thước tệp |
| `ARR/Results.cshtml` | 1 khối `<script>` + JSON + 1 `style` **động** (`min-width` theo số người đánh giá) | |
| `Dashboard/Index.cshtml` | 1 khối `<script>` (Chart.js) | |
| `Reports/Preview.cshtml` | 1 khối `<style>` (in ấn) + script 1 dòng (nút In) | |
| `StatusCode.cshtml` | script 1 dòng (nút Quay lại) | |

Tổng: 9 khối script, 2 script một dòng, 1 thuộc tính sự kiện, 1 importmap rỗng, 1 khối `<style>`, 3 thuộc tính `style` (1 động).
Thư viện cục bộ: Bootstrap 5.3.3 và Chart.js 4.5.1 đặt style qua CSSOM (`element.style`). CSSOM **không** bị `style-src` chặn. Không thấy `eval`/`new Function` trong mã trang và `site.js`.

## 2. Yêu cầu và ràng buộc

1. Không thay đổi hành vi giao diện, gồm các lớp chặn phía trình duyệt (BUG-013, BUG-016) mà QC kiểm bằng E2E.
2. Không thêm thư viện. Không thêm bước build JS (bundler) chỉ vì CSP.
3. Tệp tĩnh phục vụ qua `MapStaticAssets` (fingerprint, nén), tương thích quy trình publish hiện có (SP-08).
4. Trang mới (đăng nhập, quản trị, kiểm toán, in QR) phải tuân thủ ngay từ đầu.

## 3. Các lựa chọn

| | **A. Chuyển ra tệp `.js`/`.css`, cấu hình qua `data-*`** | B. Nonce theo request | C. Hash (`'sha256-…'`) |
|---|---|---|---|
| Cách làm | Mỗi trang có `wwwroot/js/pages/<trang>.js`; Razor chỉ render dữ liệu vào `data-*` hoặc `<script type="application/json">` | Middleware sinh nonce, Tag Helper gắn `nonce` vào `<script>`/`<style>` | Tính hash từng khối nội tuyến, đưa vào header |
| CSP cuối | `script-src 'self'; style-src 'self'` (tĩnh) | `script-src 'self' 'nonce-…'` (đổi mỗi request) | `script-src 'self' 'sha256-…' …` |
| Thuộc tính sự kiện (`onsubmit`) | Phải bỏ, dùng `addEventListener` | Vẫn phải bỏ (nonce không áp dụng cho thuộc tính sự kiện) | Vẫn phải bỏ (trừ `'unsafe-hashes'`) |
| `style` động | Đặt qua JS từ `data-*` | Vẫn phải bỏ thuộc tính `style` | Vẫn phải bỏ |
| Bộ nhớ đệm trình duyệt | Tệp JS được cache, fingerprint | Mã nằm trong HTML, không cache riêng | Như B |
| Bảo trì | Dễ test, dễ review, tách mã khỏi markup | Phải nhớ gắn nonce; header động | Rất dễ vỡ: sửa một ký tự là sai hash; khối có dữ liệu Razor không hash được |
| Công sức | Trung bình (một lần) | Trung bình | Thấp ban đầu, cao về sau |

## 4. Quyết định đề xuất

### 4.1 Lựa chọn A: không còn mã nội tuyến

CSP đích:

```text
default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self'; connect-src 'self';
object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'
```

Quy tắc mã (áp dụng cho mọi trang hiện có và tương lai):

1. Không `<script>` có nội dung, trừ `<script type="application/json">` chứa dữ liệu đã được serializer thoát.
2. Không thuộc tính `on*=`. Xác nhận dùng `data-confirm="…"` + một trình xử lý chung trong `site.js`.
3. Không `<style>` và không thuộc tính `style`. Dùng lớp CSS trong `site.css` (hoặc tệp CSS theo trang). Giá trị động đặt bằng JS từ `data-*` qua CSSOM.
4. Giới hạn/ngưỡng phía trình duyệt (`data-max-fields`, `data-max-bytes`) tiếp tục render từ hằng số server vào `data-*` như hiện nay, để không lệch với server.
5. Tệp JS theo trang: `wwwroot/js/pages/*.js`, nạp bằng `<script src="~/js/pages/…" asp-append-version="true">` trong section `Scripts`.
6. Bỏ `<script type="importmap"></script>` rỗng khỏi `_Layout`.
7. Thư viện bên thứ ba không được dùng `eval`. Nếu phiên bản mới cần `'unsafe-eval'` thì không nâng cấp (ADR-006).

### 4.2 Lộ trình (một TASK, hai bước, không có giai đoạn "nửa chặt" trên Production)

1. **Bước 1, refactor theo trang**, giữ CSP hiện tại. Thứ tự: trang nhỏ trước (StatusCode, Reports/Preview, Studies/Index, `_Layout`), rồi `_StudyForm`, Dashboard,
   GRR/Results, ARR/Results, ARR/Import, ARR/Worksheet, GRR/Worksheet (lớn nhất, có lớp chặn BUG-013/016).
   Trong môi trường Development và test, phát thêm `Content-Security-Policy-Report-Only` với CSP đích, để thấy vi phạm sớm trong console trình duyệt/E2E.
   **Không** thêm endpoint nhận báo cáo vi phạm (`report-uri`) ở Production: đó là một endpoint ghi ẩn danh, không cần thiết.
2. **Bước 2, bật CSP đích** trong `SecurityHeaders.cs` (một hằng số), bỏ Report-Only.

CSP là hằng số trong mã, không có cờ cấu hình để nới lỏng ở Production. Muốn quay lại thì triển khai lại gói trước (mục 8).

### 4.3 Header bổ sung (cùng TASK, nhỏ)

- `Permissions-Policy: camera=(), microphone=(), geolocation=(), payment=(), usb=()`. Ứng dụng không dùng các API này.
  Nếu sau này in QR cần quét bằng camera trên trình duyệt thì mở `camera=(self)` theo ADR-007.

## 5. Hệ quả

- Khoảng 9 tệp JS mới dưới `wwwroot/js/pages/`, sửa 11 tệp `.cshtml`, `site.css`, `site.js`, `SecurityHeaders.cs`.
  Phạm vi manifest hiện tại chỉ có `wwwroot/js/site.js` và `wwwroot/css/site.css`. **Phải mở rộng manifest** sang `wwwroot/js/pages/*.js`
  (hoặc dùng phạm vi `git ls-files` theo ADR-001), nếu không mã giao diện mới sẽ nằm ngoài kiểm soát baseline.
- Không đổi server, không đổi dữ liệu, không thư viện mới.
- Trang mới của ADR-002/ADR-007 viết theo quy tắc 4.1 ngay từ đầu.

## 6. Rủi ro và giảm thiểu

| Rủi ro | Mức | Giảm thiểu |
|---|---|---|
| Sót mã nội tuyến → chức năng hỏng âm thầm sau khi bật CSP đích | Trung bình | Test quét HTML (9.2); E2E bắt sự kiện `securitypolicyviolation` trên mọi trang (QC đã có cơ chế) |
| Lớp chặn phía trình duyệt BUG-013/016 hỏng khi chuyển ra tệp | Trung bình | Giữ các ca E2E RT-013-OVER-*, RT-SP13-01, RT-016-01; test tĩnh `ClientSideGuards_*` cập nhật theo vị trí mới |
| Chart.js/Bootstrap cần inline style trong trường hợp chưa gặp | Thấp | Kiểm 18 trang + biểu đồ vẽ được (`chartDrawn`), như DEV-FIX-027A |
| Trình duyệt cũ không hỗ trợ CSP level 2/3 | Thấp | Chỉ hỗ trợ Edge/Chrome hiện hành trong LAN; CSP chỉ là lớp bổ sung |
| Cache trình duyệt giữ JS cũ sau triển khai | Thấp | `asp-append-version`/fingerprint của `MapStaticAssets` |

## 7. Kế hoạch thực hiện

TASK-036 (developer; qc-tester kiểm; không cần security-devops ngoài việc kiểm header trên staging):

1. Bước 1 (4.2) cho từng trang, mỗi trang một commit (ADR-001).
2. Test quét HTML và test header.
3. Bước 2: bật CSP đích.
4. QC: E2E toàn bộ + 0 vi phạm CSP + các ca chặn phía trình duyệt.

Phụ thuộc: không phụ thuộc ADR khác. Nên làm **trước hoặc cùng lúc** TASK-034 (đăng nhập), để các trang mới không phải sửa lại.

## 8. Rollback

Triển khai lại gói phát hành trước (CSP cũ có `'unsafe-inline'`). Không có thay đổi dữ liệu.

## 9. Tiêu chí kiểm chứng

1. Header `Content-Security-Policy` của mọi phản hồi (trang, tệp tĩnh, trang lỗi) **bằng đúng** chuỗi CSP đích ở 4.1. Có `Permissions-Policy`.
2. Test tự động render từng trang (gồm trang lỗi 400/403/404/413/429 và trang có dữ liệu biểu đồ) và khẳng định: 0 `<script>` có nội dung (trừ `type="application/json"`),
   0 thuộc tính `on*=`, 0 `<style>`, 0 thuộc tính `style`.
3. E2E trên Edge (và Chrome nếu có): 0 sự kiện `securitypolicyviolation` trên toàn bộ trang; biểu đồ vẽ được ở Dashboard, Results GR&R, Results AR&R;
   hộp xác nhận lưu trữ, nút In, nút Quay lại, lớp chặn số trường/kích thước tệp hoạt động như trước.
4. Toàn bộ hồi quy PASS, 0 SKIP.

## 10. Giả định và câu hỏi cho Project Owner

- Giả định: người dùng dùng Edge/Chrome bản hiện hành.
- **PO-C1:** Chấp thuận lựa chọn A (chuyển script ra tệp), không dùng nonce? Khuyến nghị: **có**.

## 11. NOT VERIFIED

- Chart.js 4.5.1 không chèn `<style>` trong mọi cấu hình biểu đồ đang dùng: suy ra từ tài liệu và lượt kiểm 18 trang của DEV-FIX-027A (khi đó CSP còn cho phép inline style nên chưa chứng minh). Phải kiểm ở bước 2.
- Trình duyệt Chrome/Firefox chưa được kiểm.
