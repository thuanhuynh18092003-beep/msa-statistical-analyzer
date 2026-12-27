# ADR-005: Content Security Policy bỏ `'unsafe-inline'`

| Mục | Nội dung |
|---|---|
| Trạng thái | **APPROVED** (Project Owner, 07/12/2026, theo khuyến nghị) |
| Ngày đề xuất | 06/12/2026 |
| Người đề xuất | solution-architect |
| Nguồn | SP-03 (giai đoạn 2); DEV-FIX-027A §3 SP-03 và §7.4; QC-RETEST-027B §8 ("CSP còn `unsafe-inline`") |
| Liên quan | ADR-002 (trang đăng nhập/quản trị mới), ADR-006 (nâng thư viện JS), TASK-036 (thực hiện, nghiệm thu 21/12/2026, `accept/TASK-036` = `18290f5`) |
| Project Owner duyệt | 07/12/2026: APPROVED theo khuyến nghị. PO-C1: lựa chọn A (chuyển script ra tệp), không dùng nonce. |
| Sửa đổi | 21/12/2026 (TASK-040): §1 và §5 khớp mã đã nghiệm thu, ghi chú §11. Không đổi quyết định. Xem §12 |

## 1. Bối cảnh

CSP do `Hosting/SecurityHeaders.cs` phát cho mọi phản hồi **tại thời điểm đề xuất** (06/12/2026, trước TASK-036):

```text
default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self';
connect-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'
```

Từ TASK-036 (nghiệm thu 21/12/2026), ứng dụng phát CSP đích ở 4.1 và `Permissions-Policy` ở 4.3. Phần thực hiện xem §5.

`'unsafe-inline'` vô hiệu hóa phần lớn tác dụng chống XSS của CSP: nếu một lỗi mã hóa đầu ra lọt qua, script chèn vào vẫn chạy.
Hiện Razor mã hóa đầu ra đúng và JSON cho Chart.js đã được thoát (SEC-03 đạt). CSP chặt là **lớp phòng thủ thứ hai**.

**Kiểm kê mã nội tuyến trong `src/MSA.Analyzer.Web/Pages`**

Bản 06/12/2026 được lập bằng cách đọc mã. Ngày 21/12/2026 bảng được đối chiếu lại với mã trước TASK-036 (`e0269d9` = `accept/TASK-032` cộng một commit chỉ sửa `CLAUDE.md`).
Nguồn đối chiếu: TASK-036 Development Report §3 và QC-TASK-036 §4, hai bên đếm trùng nhau. Các chỗ đã sửa so với bản 06/12/2026 được đánh dấu *(sửa 21/12)*.

| Tệp | Loại | Ghi chú |
|---|---|---|
| `Shared/_Layout.cshtml` | `<script type="importmap"></script>` rỗng | Mẫu dự án mặc định, không dùng. Importmap nội tuyến cũng chịu CSP |
| `Studies/_StudyForm.cshtml` | 1 khối `<script>` | Logic form tạo/sửa Study (partial) |
| `Studies/Index.cshtml` | `onsubmit="return confirm(...)"` | Xác nhận lưu trữ |
| `GRR/Worksheet.cshtml` | 1 khối `<script>` + **3** thuộc tính `style` *(sửa 21/12, bản cũ ghi 2)* | Ba thuộc tính: khung cuộn, `min-width` của bảng, `max-width` của ô chọn tệp. Gồm chặn phía trình duyệt BUG-013/016 (đếm trường, kích thước tệp) |
| `GRR/Results.cshtml` | 1 khối `<script>` (vẽ Chart.js) + `<script type="application/json">` | Khối JSON là dữ liệu, không bị CSP chặn |
| `ARR/Worksheet.cshtml` | 1 khối `<script>` + 2 `asp-validation-summary="All"` *(bổ sung 21/12)* | Xem dòng "phần tử do framework sinh" bên dưới |
| `ARR/Import.cshtml` | 1 khối `<script>` + 1 `asp-validation-summary="All"` *(bổ sung 21/12)* | Chặn phía trình duyệt kích thước tệp |
| `ARR/Results.cshtml` | 1 khối `<script>` + JSON + 1 `style` **động** (`min-width` theo số người đánh giá) | |
| `Dashboard/Index.cshtml` | 1 khối `<script>` (Chart.js), dữ liệu JSON chèn thẳng vào thân script bằng `@Html.Raw` *(bổ sung 21/12)* | |
| `Reports/Preview.cshtml` | 1 khối `<style>` (in ấn) + script 1 dòng (nút In) | Trang không dùng layout |
| `StatusCode.cshtml` | script 1 dòng (nút Quay lại) | |
| *Phần tử do framework sinh* *(bổ sung 21/12)* | `<li style="display:none"></li>` | ASP.NET Core (`DefaultHtmlGenerator`) tự thêm phần tử giữ chỗ này vào `asp-validation-summary="All"` khi chưa có lỗi. Có 3 chỗ: ARR/Import ×1, ARR/Worksheet ×2. Đọc `.cshtml` không thấy, chỉ lộ ra khi quét HTML đã render |

Tổng phần viết trong `.cshtml`:

- **7** khối script *(sửa 21/12)*. Bản 06/12/2026 ghi "9 khối script" nhưng chính bảng chỉ liệt kê 7; nhiều khả năng đã cộng nhầm 2 script một dòng.
- 2 script một dòng, 1 thuộc tính sự kiện, 1 importmap rỗng, 1 khối `<style>`.
- **4** thuộc tính `style`, trong đó 1 động *(sửa 21/12, bản cũ ghi 3)*.

Phần do framework sinh: 3 thuộc tính `style` trên phần tử giữ chỗ của validation summary.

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

### 5.1 Ước lượng lúc đề xuất (06/12/2026)

- Khoảng 9 tệp JS mới dưới `wwwroot/js/pages/`, sửa 11 tệp `.cshtml`, `site.css`, `site.js`, `SecurityHeaders.cs`.
- Phải mở rộng phạm vi manifest sang `wwwroot/js/pages/*.js`, nếu không mã giao diện mới sẽ nằm ngoài kiểm soát baseline.
- Không đổi server, không đổi dữ liệu, không thư viện mới.
- Trang mới của ADR-002/ADR-007 viết theo quy tắc 4.1 ngay từ đầu.

### 5.2 Thực tế khi thực hiện (TASK-036)

TASK-036 được nghiệm thu ngày 21/12/2026 ở commit `18290f5` (`accept/TASK-036`), manifest 271 tệp, SHA-256 `1556CD46407289D2CB0D2E1343F527D13C689DC1BEF3857B44F9D4C7080969C2`.

| Hạng mục | Thực tế |
|---|---|
| JS theo trang | 9 tệp `wwwroot/js/pages/`: `study-form.js`, `grr-worksheet.js`, `grr-results.js`, `arr-worksheet.js`, `arr-import.js`, `arr-results.js`, `dashboard.js`, `report-preview.js`, `status-code.js`. Nội dung chép nguyên từ khối nội tuyến cũ, chỉ có 3 khác biệt: Dashboard đọc dữ liệu từ khối JSON và được bọc IIFE; ARR/Results đặt `min-width` qua CSSOM từ `data-min-width` |
| CSS | Tệp mới `wwwroot/css/report-preview.css`, chứa khối `<style>` cũ của Reports/Preview (gồm `@page` và kiểu in). `site.css` thêm 4 lớp thay 4 thuộc tính `style`: `.worksheet-scroll`, `.worksheet-table`, `.import-file-input`, `.arr-chart-box` |
| `site.js` | Một trình xử lý chung cho `data-confirm` (sự kiện `submit` ở `document`), thay `onsubmit` của Studies/Index |
| `.cshtml` | Sửa 11 tệp, cộng `_ViewImports.cshtml` để đăng ký tag helper. `_Layout` bỏ importmap rỗng |
| Dữ liệu cho JS | GRR/Results, ARR/Results và Dashboard (3 khối) dùng `<script type="application/json">`. Dashboard không còn chèn JSON vào thân script bằng `@Html.Raw`. Các ngưỡng `data-max-fields`/`data-max-bytes` vẫn render từ hằng số server như trước (quy tắc 4) |
| Phần tử giữ chỗ của validation summary | Tag helper mới `TagHelpers/ValidationSummaryCspTagHelper.cs` (`Order = 1000`, chạy sau `ValidationSummaryTagHelper`). Nó chỉ thay đúng chuỗi `<li style="display:none"></li>` bằng `<li hidden></li>` và áp cho mọi `div[asp-validation-summary]`, kể cả trang mới về sau. jQuery Validation Unobtrusive vẫn dùng `ul` như cũ. Phần tử này không có trong kiểm kê 06/12/2026 (§1); test quét HTML phát hiện ra nó |
| Header | `SecurityHeaders.cs`: hằng số `ContentSecurityPolicy` bằng đúng chuỗi đích ở 4.1, hằng số `PermissionsPolicy` theo 4.3. Không có `Content-Security-Policy-Report-Only`, không có `report-uri` |
| Manifest | Phạm vi `TASK-036` của `scripts/make-manifest.ps1` (mặc định từ TASK-036) = phạm vi TASK-032 cộng mọi `*.js`, `*.css` dưới `wwwroot/js/` và `wwwroot/css/`, không gồm `wwwroot/lib/`. Chưa chuyển sang `git ls-files` theo ADR-001 |
| Test | Bộ quét HTML `InlineCodeScanner` và test HTTP CSP (`Task036CspHttpTests`), 33 test mới, hồi quy 673/673. Danh sách trang lấy từ assembly, nên trang mới chưa có trong bảng quét sẽ làm test FAIL |
| Không đổi | Logic server, dữ liệu, migration, thư viện, công thức và ngưỡng thống kê |

### 5.3 Vị trí thẻ `<script src>`: lệch chữ quy tắc 5, đã chấp nhận ngày 21/12/2026

Quy tắc 5 ghi nạp tệp JS "trong section `Scripts`". Khi thực hiện:

| Vị trí | Trang | Lý do |
|---|---|---|
| Trong `@section Scripts` | Dashboard, GRR/Results, ARR/Results, ARR/Worksheet | Trước đó các trang này vốn đặt script trong section |
| Tại đúng vị trí khối nội tuyến cũ | `StatusCode` | Giữ thứ tự thực thi như cũ |
| | `Reports/Preview` | Trang không dùng layout nên không có section |
| | `Studies/_StudyForm` | Là partial, không khai báo `@section` được |
| | `GRR/Worksheet` | Script nằm trong nhánh `else` của Razor, không đặt `@section` được |
| | `ARR/Import` | Giữ thứ tự so với jQuery, jQuery Validation và các trình xử lý `submit` |

Phần cốt lõi của quy tắc 5 vẫn đúng ở cả 9 trang: mã nằm trong tệp `wwwroot/js/pages/*.js` và được nạp bằng `<script src>` có `asp-append-version="true"`.
CSP chỉ xét nguồn của script, không xét vị trí, nên độ lệch này không ảnh hưởng tới mức bảo vệ.
Độ lệch được chấp nhận khi nghiệm thu TASK-036 ngày 21/12/2026. **Văn bản quy tắc 5 giữ nguyên.**

Hướng dẫn áp dụng cho trang mới (diễn giải quy tắc 5, không phải quyết định mới):

- Mặc định nạp script trong `@section Scripts`.
- Chỉ đặt `<script src>` tại chỗ khi trang là partial, trang không dùng layout, script nằm trong khối điều kiện không đặt được section, hoặc cần thứ tự thực thi cụ thể so với script khác.
- Khi đặt tại chỗ, ghi lý do trong comment Razor.

### 5.4 Lộ trình 4.2 khi thực hiện

Hai bước làm trên cùng một nhánh `task/TASK-036-csp-bo-unsafe-inline`, chia 4 commit:

1. `193068e`: refactor.
2. `12f1b5f`: bật CSP đích và `Permissions-Policy`.
3. `39ae772`: BUG-041, chỉ sửa test.
4. `18290f5`: phạm vi manifest.

Không có giai đoạn phát `Content-Security-Policy-Report-Only`. Thay vào đó, vi phạm được tìm bằng test quét HTML và lượt kiểm Edge trước khi gắn tag QC.
Không có bản nào "nửa chặt" lên Production, đúng ý 4.2. Trạng thái cuối không còn Report-Only, và có test khẳng định điều này.

### 5.5 Kết quả theo §9

| Tiêu chí | Kết quả |
|---|---|
| §9.1 | Đạt. QC: 32 phản hồi HTTP và 338 phản hồi qua Edge (trang, tệp tĩnh, tệp tĩnh 404, trang lỗi 400/404/405/413/500, `/healthz`, tải PDF/XLSX) đều mang CSP đúng nguyên chuỗi và có `Permissions-Policy` |
| §9.2 | Đạt. Developer quét 42 phản hồi HTML + trang 413 + trang Download 500; QC dùng bộ quét riêng trên 49 trang |
| §9.3 | Đạt trên Edge 159 headless. 0 `securitypolicyviolation`; biểu đồ vẽ được ở Dashboard 3/3, GR&R 1/1, AR&R 1/1; hộp xác nhận, nút In, nút Quay lại và các lớp chặn BUG-013/016 hoạt động; E2E 131/131 |
| §9.4 | Đạt. 673/673 PASS, 0 SKIP |

Chart.js 4.5.1 không chèn phần tử `<style>`: DOM trên Edge có 0 phần tử `<style>` ở mọi trang.
Thuộc tính `style` chỉ xuất hiện trên phần tử mà Chart.js (canvas) và `arr-results.js` (khung biểu đồ AR&R) đặt bằng CSSOM lúc chạy. CSP không chặn trường hợp này.

### 5.6 Lưu ý duy trì

- `ValidationSummaryCspTagHelper` so khớp đúng chuỗi phần tử giữ chỗ của ASP.NET Core. Nếu bản nâng cấp framework đổi chuỗi này (ADR-006), tag helper sẽ không thay được nữa và Edge sẽ báo vi phạm `style-src-attr`. Test quét trang bắt được trường hợp này (mutant M9/MQ4 đều bị bắt).
- Thêm tệp `wwwroot/js/**` hoặc `wwwroot/css/**` thì tệp tự nằm trong phạm vi manifest TASK-036. Tệp dưới `wwwroot/lib/` vẫn nằm ngoài phạm vi; nâng thư viện JS theo ADR-006.
- Trang mới của ADR-002/ADR-007 viết theo quy tắc 4.1 ngay từ đầu và phải được thêm vào bảng trang của test quét.

### 5.7 Stylesheet do máy chủ sinh: `/labels/print.css` (TASK-045, 27/12/2026)

Trang tem QR cần khổ giấy `@page` theo cấu hình `Qr:Label:*`, nên không viết cứng được trong tệp CSS tĩnh. Ứng dụng phục vụ khổ này qua `GET /labels/print.css` (ADR-007 §30.2).

- **CSP không được nới.** Chuỗi CSP ở 4.1 giữ nguyên. Stylesheet nạp bằng `<link rel="stylesheet">` từ cùng nguồn, nên hợp `style-src 'self'`. Không có `<style>`, thuộc tính `style`, nonce hay hash.
- **Không có đường chèn mã.** Nội dung chỉ gồm hai số kích thước lấy từ cấu hình đã kiểm lúc khởi động. Không nhận tham số từ yêu cầu, không chứa dữ liệu người dùng.
- Endpoint cần đăng nhập và trả 404 khi `Qr:Enabled=false`.
- QC-TASK-045 trên Edge 159: 0 vi phạm CSP, 0 mã nội tuyến trên trang tem. Trình duyệt khác: NOT VERIFIED.
- Đây là ngoại lệ cho giá trị **động dùng khi in** (`@page` không đặt được qua CSSOM của phần tử). Giá trị động khác vẫn theo quy tắc 3 ở 4.1.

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
  *Cập nhật 21/12/2026:* đã kiểm ở TASK-036 trên Edge 159 với CSP đích: 0 phần tử `<style>`, 0 vi phạm, biểu đồ vẽ được (§5.5). Điểm này còn NOT VERIFIED trên trình duyệt khác.
- Trình duyệt Chrome/Firefox chưa được kiểm. *(Vẫn đúng sau TASK-036.)*
- *Bổ sung 21/12/2026, theo phần NOT VERIFIED đã được chấp nhận khi nghiệm thu TASK-036:*
  - IIS thật: chưa kiểm IIS có thêm, ghi đè hay nhân đôi header hay không (TASK-033).
  - Edge có giao diện cùng hộp thoại in và máy in thật.
  - Nâng cấp tại chỗ khi trình duyệt còn giữ JS cũ trong cache.
  - Luồng thật sinh ra 403/429.

## 12. Nhật ký sửa đổi

| Ngày | Người sửa | Mục | Nội dung | Trạng thái |
|---|---|---|---|---|
| 06/12/2026 | solution-architect | Toàn bộ | Bản đề xuất | APPROVED 07/12/2026 |
| 21/12/2026 | solution-architect (TASK-040) | Đầu tài liệu, §1, §5, §11, §12 | Sửa số kiểm kê ở §1 cho khớp mã: 7 khối script (bản cũ ghi 9), 4 thuộc tính `style` (GRR/Worksheet có 3, bản cũ ghi 2). Bổ sung phần tử giữ chỗ do `asp-validation-summary="All"` sinh ra (3 chỗ) và việc Dashboard chèn JSON vào script. Ghi rõ CSP ở §1 là CSP trước TASK-036. Viết lại §5 theo mã đã nghiệm thu ở `18290f5`: 9 tệp JS, `report-preview.css`, `ValidationSummaryCspTagHelper`, phạm vi manifest TASK-036, vị trí `<script src>` của 5 trang lệch chữ quy tắc 5 (đã chấp nhận ngày 21/12/2026), lộ trình thực tế, kết quả §9. Ghi chú kết quả kiểm vào §11. **Không đổi quyết định §4, không đổi CSP đích, không đổi tiêu chí §9** | Ghi nhận 21/12/2026 theo lệnh Project Owner 16–17/12/2026 |
| 27/12/2026 | solution-architect | §5.7 (mới) | Ghi `/labels/print.css` của TASK-045: stylesheet cùng nguồn do máy chủ sinh, không nới CSP. Không đổi §4, không đổi CSP đích | Điều phối viên chấp nhận 27/12/2026 theo ủy quyền Project Owner |
