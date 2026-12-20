# Triển khai MSA Statistical Analyzer (BẢN NHÁP)

> security-devops, TASK-027, 05/12/2026. Chưa được duyệt. Mục **[Cần ADR]** chưa được phép triển khai.
>
> Cập nhật 06/12/2026 (developer, DEV-FIX-027A, chờ Independent QC): mục 2, 4, 6, 8, 10 được chỉnh cho khớp thay đổi mã
> SP-03, SP-07, SP-09, SP-10, SP-14. Các phần khác giữ nguyên bản nháp của security-devops.

## 1. Nguyên tắc

1. **Chỉ triển khai bản `dotnet publish`.** Không chạy ứng dụng ở Production bằng `dotnet run` hoặc từ thư mục `src\`
   (xem mục 3 — quan sát O-1).
2. Mã nguồn được build từ một snapshot đã nghiệm thu (manifest SHA-256 khớp). Ghi SHA-256 của gói publish vào nhật ký triển khai.
3. Không sao chép `App_Data\` từ máy phát triển lên máy chủ; CSDL Production nằm ngoài thư mục ứng dụng (mục 4).
4. Không đặt `ASPNETCORE_ENVIRONMENT=Development` trên máy chủ (bật trang lỗi chi tiết và `DetailedErrors`).

## 2. Build và publish Release

Chạy trên máy build (PowerShell), tại thư mục gốc repo:

```powershell
dotnet --version                       # yêu cầu SDK 10.0.x; runtime máy chủ: ASP.NET Core 10.0.x
dotnet build -c Release                # phải 0 lỗi, 0 cảnh báo
dotnet test  -c Release                # toàn bộ hồi quy PASS, 0 SKIP
dotnet list package --vulnerable --include-transitive
dotnet publish .\src\MSA.Analyzer.Web -c Release -o .\artifacts\publish\MSA.Analyzer.Web
# Ghi lại SHA-256 của gói:
Get-ChildItem .\artifacts\publish\MSA.Analyzer.Web -Recurse -File |
  Get-FileHash -Algorithm SHA256 | ForEach-Object { "{0} {1}" -f $_.Hash, $_.Path } |
  Set-Content .\artifacts\publish-manifest.txt
```

Ghi chú về nội dung gói publish (từ DEV-FIX-027A, SP-14):

- **Không còn** `appsettings.Development.json` trong gói publish (csproj đặt `CopyToPublishDirectory=Never`).
  Nếu máy chủ còn tệp này từ lần triển khai cũ, xóa đi.
- **Không còn** tệp `.pdb` trong gói publish Release. Nhật ký lỗi vì vậy không có số dòng; build (`bin\Release`) vẫn giữ `.pdb` để chẩn đoán.
- Gói có `appsettings.Production.json` mặc định an toàn (EF Core `Warning`, `AllowedHosts` chỉ localhost). Cấu hình riêng của máy chủ
  đặt qua biến môi trường (mục 6) để lần cập nhật sau không ghi đè.
- `wwwroot\` trong gói publish có sẵn bản nén `.gz`/`.br` — điều kiện cần cho `MapStaticAssets` (mục 3).

## 3. Quan sát O-1: CSS/JS trả về 0 byte khi chạy Production chưa publish

**Hiện tượng:** chạy ứng dụng từ thư mục dự án ở Production (ví dụ `dotnet run` với `ASPNETCORE_ENVIRONMENT=Production`),
trình duyệt nhận `site.css`, `site.js`, Bootstrap, Chart.js với HTTP 200 nhưng `Content-Length: 0` → giao diện mất định dạng, biểu đồ không chạy.

**Nguyên nhân (đã tái hiện):**

- `Program.cs` dùng `app.MapStaticAssets()`. Lúc build, SDK sinh manifest
  `bin\<cấu hình>\net10.0\MSA.Analyzer.Web.staticwebassets.endpoints.json` khai báo mỗi tệp tĩnh có các biến thể nén
  (`Content-Encoding: gzip`/`br`). Các tệp nén khi build nằm ở `obj\<cấu hình>\net10.0\compressed\`, không nằm trong `wwwroot\`.
- Ở môi trường Development, ASP.NET Core tự bật "static web assets" (đọc `...staticwebassets.runtime.json`) nên tìm thấy tệp trong `obj\`.
  Ở Production thì không; web root chỉ là `src\MSA.Analyzer.Web\wwwroot\`, nơi không có `.gz`/`.br`.
- Trình duyệt luôn gửi `Accept-Encoding: gzip, deflate, br` → endpoint chọn biến thể nén → không có tệp vật lý → trả 200 rỗng.
  Yêu cầu không có `Accept-Encoding` (ví dụ `curl` mặc định) vẫn nhận đủ nội dung, nên lỗi dễ bị bỏ sót.
- Bản `dotnet publish` chép các tệp `.gz`/`.br` vào `wwwroot\` của gói → phục vụ đúng (đã đối chứng: `site.css` 15.501 B thường, 3.852 B gzip, 3.275 B br).

**Cách triển khai đúng:** luôn dùng gói `dotnet publish` (mục 2). Nếu cần thử cấu hình Production trên máy phát triển,
chạy tệp `.exe` trong thư mục publish, không dùng `dotnet run`.

## 4. Content root, thư mục làm việc và đường dẫn CSDL

Quan sát trước DEV-FIX-027A (đã tái hiện bởi security-devops): content root và đường dẫn CSDL tương đối phụ thuộc thư mục làm việc
→ ứng dụng không khởi động hoặc báo `SQLite Error 14` khi chạy từ thư mục khác.

Hành vi từ DEV-FIX-027A (SP-07):

- Content root = **thư mục chứa ứng dụng** (thư mục publish), không phụ thuộc thư mục làm việc. Khi chạy từ thư mục build của project
  (`bin\<cấu hình>\net10.0`, ví dụ `dotnet run`), content root là thư mục project `src\MSA.Analyzer.Web` như trước.
- Nếu chỉ định rõ `--contentRoot`, `ASPNETCORE_CONTENTROOT` hoặc `DOTNET_CONTENTROOT` thì giá trị đó được giữ nguyên.
- `Data Source` **tương đối** được giải theo content root. Mặc định vẫn là `App_Data\msa-analyzer.db` cạnh ứng dụng
  (máy phát triển: `src\MSA.Analyzer.Web\App_Data\msa-analyzer.db`), nên vị trí CSDL hiện có không đổi. Đường dẫn tuyệt đối giữ nguyên.

Khuyến nghị vận hành (vẫn áp dụng):

- Đặt chuỗi kết nối **tuyệt đối** cho Production qua biến môi trường (hoặc `appsettings.Production.json` trên máy chủ):

  ```text
  ConnectionStrings__AnalyzerDatabase = Data Source=D:\MSAData\msa-analyzer.db;Default Timeout=30
  ```

- Thư mục CSDL (ví dụ `D:\MSAData\`) nằm ngoài thư mục ứng dụng, để cập nhật phiên bản không chạm vào dữ liệu.
  Tài khoản chạy ứng dụng cần quyền Modify trên thư mục này (SQLite tạo `-wal`, `-shm` cạnh tệp `.db`).
- Thư mục làm việc không còn bắt buộc là thư mục publish; vẫn nên đặt "Start in" là thư mục publish cho Windows Service/Task Scheduler
  để nhật ký và tệp tạm nằm ở nơi dự kiến.

## 5. Phông chữ PDF tiếng Việt (`Reports:FontPath`)

- Nếu không cấu hình, ứng dụng tìm `%WINDIR%\Fonts\arial.ttf`, rồi DejaVuSans (Linux), Arial (macOS).
  Không tìm thấy phông → nút xuất PDF trả HTTP 503 với thông báo; Xem trước/In vẫn dùng được.
- Trên máy chủ Windows có Arial: không cần cấu hình. Trên Windows Server Core hoặc Docker Linux: cấu hình tường minh, ví dụ
  `Reports__FontPath=C:\MSAFonts\arial.ttf` hoặc `/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf`.
- Phông được đọc lúc khởi động; đổi phông phải khởi động lại ứng dụng. Kiểm tra giấy phép phông trước khi chép lên máy chủ.
- Đường dẫn này chỉ do quản trị đặt trong cấu hình, người dùng web không tác động được (không có rủi ro path traversal từ phía người dùng).

## 6. Cấu hình Production đề xuất

Từ DEV-FIX-027A, gói publish đã có `appsettings.Production.json` với giá trị mặc định an toàn:

```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning",
      "Microsoft.EntityFrameworkCore.Database.Command": "Warning",
      "Microsoft.EntityFrameworkCore": "Warning"
    }
  },
  "AllowedHosts": "localhost;127.0.0.1;[::1]"
}
```

Cấu hình riêng của máy chủ **đặt bằng biến môi trường** (IIS: `<environmentVariables>` trong `web.config` hoặc Configuration Editor;
Windows Service: biến môi trường của dịch vụ). Biến môi trường ưu tiên hơn tệp JSON và không bị ghi đè khi chép gói publish mới:

```text
ASPNETCORE_ENVIRONMENT            = Production
AllowedHosts                      = msa.nhamay.local;MSA-SRV01;localhost
ConnectionStrings__AnalyzerDatabase = Data Source=D:\MSAData\msa-analyzer.db;Default Timeout=30
Reports__FontPath                 = C:\Windows\Fonts\arial.ttf
```

- `AllowedHosts` (SP-10): danh sách tên máy chủ cách nhau bằng `;` (không ghi cổng). Mặc định chỉ chấp nhận `localhost`, `127.0.0.1`, `[::1]`:
  **người dùng truy cập bằng tên máy chủ hoặc IP LAN sẽ nhận HTTP 400 cho tới khi đặt biến `AllowedHosts`.** Ghi đủ mọi tên DNS/IP
  mà trình duyệt dùng để mở ứng dụng; không dùng `*` ở Production. Kiểm tra: `curl -H "Host: evil.example" http://<máy chủ>/Studies` phải trả 400.
- Nhật ký (SP-09): mức `Microsoft.EntityFrameworkCore.Database.Command` là `Warning` trong gói, nên không còn ghi mọi câu SQL
  (đo trước khi sửa: 203 MB nhật ký console trong khoảng 20 phút, 535.696 câu lệnh). Môi trường Development vẫn ghi SQL để chẩn đoán.
  Ứng dụng chưa có sink ghi tệp; trên IIS có thể bật `stdoutLogEnabled` tạm thời để chẩn đoán (nhớ tắt và dọn tệp). Nhật ký tập trung → [Cần ADR].
- Giới hạn yêu cầu và log từ chối (DEV-FIX-027B, BUG-014/BUG-016):
  - Trang Worksheet GR&R và Nhập AR&R: mỗi lần gửi tối đa 8 MiB (tệp GR&R ≤ 2 MB, AR&R ≤ 5 MiB, báo lỗi trên trang).
    Yêu cầu khai báo 8 MiB – 30.000.000 B được ứng dụng đọc bỏ (tối đa 30 giây) rồi trả trang 413 tiếng Việt; lớn hơn 30.000.000 B
    trả 413 ngay và máy khách có thể thấy lỗi kết nối (trần cứng). Worksheet GR&R tối đa 10.032 trường form (400 khi vượt).
  - Mỗi lần từ chối vì vượt giới hạn ghi một dòng `warn` của `MSA.Analyzer.Web.Hosting.RequestLimitLogger[2701]` dạng
    `Tu choi yeu cau vuot gioi han may chu: LimitKind=... Limit=... Method=... Path=... Handler=... ContentLength=... StudyId=... StatusCode=...`,
    không chứa nội dung form. Tối đa 30 dòng mỗi 60 giây; số dòng bị bỏ qua được báo ở `SuppressedSinceLast` của dòng kế tiếp.
  - IIS: giới hạn `requestFiltering/requestLimits@maxAllowedContentLength` mặc định là 30.000.000 B, bằng trần cứng ở trên; nếu
    hạ thấp hơn 8 MiB, IIS sẽ từ chối trước ứng dụng (trang lỗi IIS, không có trang tiếng Việt). Chưa kiểm trên IIS thật.
- Nếu vẫn muốn dùng tệp `appsettings.Production.json` riêng trên máy chủ, phải giữ lại các khóa `Logging` và `AllowedHosts` ở trên,
  và nhớ tệp này bị thay khi chép gói publish mới.
- Data Protection (cookie antiforgery, TempData): khóa hiện lưu trong hồ sơ người dùng. Với IIS App Pool không nạp hồ sơ,
  khóa có thể mất khi khởi động lại → người dùng gặp lỗi 400 khi gửi form đã mở trước đó. Bật "Load User Profile" cho App Pool
  hoặc cấu hình thư mục khóa cố định (giao `developer`, `PersistKeysToFileSystem`).

### 6.1 Ghi đồng thời: phân tích, cổng ghi và thời gian chờ SQLite (TASK-031, DEV-FIX-031A, ADR-003 §4.1–4.5)

Mọi khóa dưới đây đều có mặc định; chỉ đặt khi cần đổi. Giá trị sai (không phải số nguyên dương, `Enabled` không phải `true`/`false`)
làm ứng dụng **dừng khi khởi động**, thông báo nêu tên khóa — xem nhật ký khởi động.

| Khóa (biến môi trường) | Mặc định | Ý nghĩa |
|---|---|---|
| `Default Timeout=30` trong `ConnectionStrings__AnalyzerDatabase` | 30 s (đã có trong `appsettings.json` của gói) | Thời gian `Microsoft.Data.Sqlite` thử lại khi khóa ghi bị tác nhân **ngoài** cổng giữ (tiến trình thứ hai, công cụ sao lưu/checkpoint bên ngoài). Đặt chuỗi kết nối riêng cho máy chủ thì phải ghi lại `;Default Timeout=30`. Không đặt `PRAGMA busy_timeout`. |
| `Analysis__MaxConcurrent` | `max(2, số nhân CPU / 2)` | Số phân tích được tính đồng thời. Phân tích vượt mức xếp hàng. |
| `Analysis__QueueTimeoutSeconds` | `120` | Chờ chỗ tính tối đa; quá thì báo bận, không tạo run. Độc lập với thời gian chờ cổng ghi. |
| `Database__WriteGate__Enabled` | `true` | Cổng ghi FIFO trong tiến trình. `false` = công tắc rollback: trở lại hành vi TASK-031 (chỉ thử lại của SQLite), không đổi dữ liệu hay lược đồ. Khởi động lại ứng dụng để có hiệu lực. |
| `Database__WriteGate__TimeoutSeconds` | `15` | Chờ cổng ghi tối đa. Quá thì không ghi gì; người dùng nhận thông điệp bận (dưới), phát hành báo cáo trả HTTP 503 như TASK-026. |
| `Database__WriteGate__HoldWarningMilliseconds` | `1000` | Một giao dịch giữ cổng lâu hơn mức này → log `Warning` "Giữ cổng ghi … ms" kèm tên thao tác. |
| `Database__WriteGate__Guard` | theo môi trường: Production ghi log `Error`; Development/Testing ném lỗi | Bộ canh lệnh ghi ngoài cổng. Ở Production **không đặt** (giữ chế độ log, không chặn). |

Thông điệp bận mới (người dùng thấy trên trang, dữ liệu vừa nhập vẫn còn trên form):
"Hệ thống đang bận ghi dữ liệu của người dùng khác. Dữ liệu bạn nhập chưa được lưu. Hãy thử lại sau ít giây."
Yêu cầu bận không được trang nào xử lý trả **HTTP 503** kèm `Retry-After: 5` (không trả 500).

**Giả định một tiến trình (bắt buộc):** cổng là đối tượng trong bộ nhớ, chỉ đúng khi **đúng một tiến trình** ứng dụng ghi một tệp SQLite:
IIS in-process, Application Pool **Maximum Worker Processes = 1**, **Disable Overlapped Recycle = True**; Docker chỉ một replica (ADR-004).
Vi phạm thì dữ liệu vẫn đúng (khóa SQLite, kiểm token, chỉ mục duy nhất) nhưng đuôi trễ ghi quay lại như trước TASK-031.

Hai cảnh báo vận hành mới (logger `MSA.Analyzer.Infrastructure.Data.SqliteWriteGate`, mức `Warning`), nên đưa vào giám sát (ADR-004):

1. "Khóa ghi SQLite đang bị giữ bởi tác nhân ngoài cổng ghi (tiến trình khác, công cụ bên ngoài hoặc đường ghi lách cổng)" — sau khi có cổng,
   `BEGIN IMMEDIATE` còn chờ > 200 ms. Thường do công cụ sao lưu/checkpoint chạy trong giờ làm việc hoặc tiến trình thứ hai.
2. "Phát hiện nhiều tiến trình cùng dùng CSDL" — khi khởi động (và mỗi 30 s) ứng dụng ghi tệp dấu vết `<tên CSDL>.instance` cạnh tệp `.db`
   (PID, thời điểm khởi động, tên máy); thấy dấu vết của PID khác còn sống, cập nhật trong 60 s gần nhất thì cảnh báo. **Chỉ cảnh báo, không chặn khởi động**
   (overlapped recycle vài giây vẫn chạy). Tệp `.instance` không phải dữ liệu nghiệp vụ: không cần sao lưu, xóa được khi ứng dụng đã dừng.

Ngoài ra: "Hết thời gian chờ cổng ghi" (Warning, mỗi lần một yêu cầu bận) và lỗi bộ canh "Lệnh ghi chạy ngoài cổng ghi" (Error, lỗi lập trình — báo `developer`).
Lặp lại thường xuyên → điều kiện kích hoạt xem xét chuyển CSDL (ADR-003 §4.3).

## 7. Phương án lưu trữ ứng dụng **[Cần ADR]**

| Tiêu chí | IIS (Windows Server) | Docker (Linux container) |
|---|---|---|
| Hạ tầng sẵn có ở nhà máy | Thường có sẵn Windows Server | Cần Docker Engine và người vận hành |
| Phông PDF | Arial có sẵn | Phải cài DejaVu hoặc mount phông và đặt `Reports__FontPath` |
| CSDL SQLite | Tệp trên ổ cục bộ NTFS | Volume cục bộ; **không** đặt SQLite trên ổ mạng/SMB/NFS |
| HTTPS | Binding IIS + chứng chỉ nội bộ | Reverse proxy (IIS ARR/nginx) hoặc Kestrel + chứng chỉ |
| Gói cần có | ASP.NET Core 10 Hosting Bundle | Image `mcr.microsoft.com/dotnet/aspnet:10.0` |

Đề xuất sơ bộ: IIS in-process trên một máy chủ Windows, CSDL trên ổ cục bộ, một tiến trình (một App Pool, không web garden).
SQLite chỉ phù hợp **một máy chủ, một tiến trình**; nhiều máy chủ hoặc nhiều tiến trình ghi đồng thời cần ADR về CSDL.

Ghi chú IIS (khi ADR được duyệt): App Pool "No Managed Code"; tắt Overlapped Recycle hoặc chấp nhận gián đoạn ngắn khi recycle
(hai tiến trình cùng mở SQLite trong lúc chuyển giao); đặt Idle Time-out phù hợp ca làm việc.

## 8. HTTPS và header bảo mật

- Ứng dụng đã gọi `UseHttpsRedirection()` và `UseHsts()` (ngoài Development). Khi chạy chỉ HTTP, nhật ký cảnh báo
  "Failed to determine the https port for redirect" và không chuyển hướng. HSTS chỉ gửi qua HTTPS.
- Cần chứng chỉ do CA nội bộ của nhà máy cấp cho tên máy chủ trong `AllowedHosts`. **NOT VERIFIED:** chưa thử HTTPS thật.
- Từ DEV-FIX-027A (SP-03), ứng dụng tự phát các header sau cho mọi phản hồi (kể cả tệp tĩnh và trang lỗi):
  `Content-Security-Policy` (giá trị như bên dưới), `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`,
  `Referrer-Policy: same-origin`; Kestrel không phát `Server: Kestrel`. Phương thức ngoài GET/HEAD/POST (ví dụ TRACE) trả 405.
  **Không** thêm lại các header này ở IIS để tránh trùng lặp; trên IIS chỉ cần bỏ `X-Powered-By` và header `Server` của IIS
  (`<requestFiltering removeServerHeader="true" />`, chưa thử trên IIS thật).
- Mẫu IIS dưới đây chỉ còn dùng cho bản cũ trước DEV-FIX-027A (chưa thử trên IIS thật):

  ```xml
  <httpProtocol>
    <customHeaders>
      <add name="X-Content-Type-Options" value="nosniff" />
      <add name="X-Frame-Options" value="DENY" />
      <add name="Referrer-Policy" value="same-origin" />
      <add name="Content-Security-Policy" value="default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'" />
      <remove name="X-Powered-By" />
    </customHeaders>
  </httpProtocol>
  ```

  `'unsafe-inline'` là cần thiết tạm thời vì các trang có script nội tuyến; bỏ được sau khi `developer` chuyển script ra tệp hoặc dùng nonce.

## 9. Chưa có đăng nhập và phân quyền **[Cần ADR]**

Mọi người truy cập được địa chỉ ứng dụng đều có thể tạo, sửa, lưu trữ Study, nhập dữ liệu, chạy phân tích và tải báo cáo;
không có nhật ký kiểm toán theo người dùng. Trong khi chờ ADR:

- Chỉ mở cổng ứng dụng trong VLAN/subnet sản xuất cần dùng (tường lửa Windows hoặc ACL mạng).
- Không công bố ra Internet hoặc mạng khách.
- Có thể bật Windows Authentication ở IIS như biện pháp kiểm soát truy cập tạm thời. Đây là thay đổi kiến trúc, cần ADR trước.

## 10. Danh mục kiểm tra trước khi đưa lên máy chủ

- [ ] Snapshot nguồn khớp manifest đã nghiệm thu; build 0 lỗi/0 cảnh báo; test toàn bộ PASS, 0 SKIP.
- [ ] `dotnet list package --vulnerable --include-transitive` không có gói lỗ hổng.
- [ ] Gói là bản `dotnet publish`; có `wwwroot\**\*.gz`/`*.br`; đã ghi SHA-256 của gói.
- [ ] `ASPNETCORE_ENVIRONMENT=Production`; gói không có `appsettings.Development.json` và `.pdb` (xóa bản cũ còn sót trên máy chủ).
- [ ] Chuỗi kết nối tuyệt đối tới thư mục CSDL ngoài thư mục ứng dụng; tài khoản dịch vụ có quyền Modify. Chuỗi kết nối có `;Default Timeout=30`.
- [ ] Một tiến trình ghi CSDL: IIS Maximum Worker Processes = 1, Disable Overlapped Recycle = True (hoặc Docker một replica); không đặt `Database__WriteGate__Guard` (mục 6.1).
- [ ] Biến `AllowedHosts` liệt kê đủ tên máy chủ/IP người dùng dùng (mặc định chỉ localhost); Host lạ trả 400; nhật ký EF Core ở mức Warning.
- [ ] Phông PDF tồn tại (xuất thử một báo cáo PDF sau khi triển khai).
- [ ] Header bảo mật có mặt (kiểm bằng `curl -I`); HTTPS hoạt động nếu đã có chứng chỉ.
- [ ] Đã chạy sao lưu đầu tiên và diễn tập khôi phục ([backup-restore.md](backup-restore.md)).
- [ ] Kiểm tra trình duyệt: CSS/JS tải đủ (DevTools → Network, kích thước khác 0).
