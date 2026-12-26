# ADR-004: Triển khai máy chủ nhà máy (lưu trữ ứng dụng, HTTPS, Data Protection, logging, giám sát, sao lưu, phát hành)

| Mục | Nội dung |
|---|---|
| Trạng thái | **APPROVED** (Project Owner, 07/12/2026, theo khuyến nghị). Bản sửa lỗi văn bản 21/12/2026 (§12, **không đổi quyết định**): **PROPOSED → đã ghi nhận 21/12/2026** (điều phối viên ghi thay Project Owner theo lệnh 17/12/2026, `TASK-027_Quyet_dinh_Project_Owner.md`). Bổ sung §4.7 (khôi phục) và §9 mục 11 ngày 21/12/2026: **PROPOSED → APPROVED 21/12/2026** (cùng bổ sung ADR-003 §4.5.10, IM-D1..IM-D5; điều phối viên ghi thay Project Owner theo lệnh 17/12/2026). Làm rõ §4.7 về chi tiết `e.Message` (25/12/2026, §12): **Đề xuất — điều phối viên duyệt theo ủy quyền Project Owner**, không đổi quyết định. Bổ sung 26/12/2026 (§4.1 `preloadEnabled`; §4.7 mục 7–9 lỗi mã 1 và che giá trị, BUG-060; §9 mục 12): **Đề xuất**. |
| Ngày đề xuất | 06/12/2026; sửa lỗi văn bản 21/12/2026 |
| Người đề xuất | solution-architect |
| Nguồn | SP-08, SP-09, SP-10, SP-15 (`TASK-027_Security_Performance_Report.md`); BUG-019; QC-RETEST-027B §9 (IIS/limits NOT VERIFIED); DEV-FIX-027B §3.3 (bảng giới hạn theo tầng); bản nháp `docs/operations/deployment.md`, `docs/operations/backup-restore.md`. Sửa lỗi 21/12/2026: SR-032-06, SR-032-10 (`Security_Review_TASK-032.md`); QC-RETEST-032 §3.6, §6 mục 3 |
| Liên quan | ADR-001 (tag phát hành), ADR-002 (cookie Secure, khóa Data Protection), ADR-003 (một tiến trình SQLite), ADR-006 (runtime), TASK-032, TASK-033 |
| Project Owner duyệt | 07/12/2026: APPROVED toàn bộ theo khuyến nghị. PO-T1: **IIS in-process** (không được thì Windows Service + Kestrel). PO-T2: dùng chứng chỉ **CA nội bộ**; tên DNS chưa cung cấp. PO-T3: **RPO ≤ 4 giờ trong ca, ≤ 24 giờ ngoài ca; RTO ≤ 1 giờ**. PO-T4: **có** thêm Serilog. PO-T5: giữ log **90 ngày**. PO-T6: thông tin, chưa cung cấp. PO-T7: **có** công cụ sao lưu .NET trong repo. |

## 1. Bối cảnh

- Chưa triển khai lên máy chủ thật. Mọi kiểm thử chạy trên máy phát triển, loopback, HTTP (NOT VERIFIED: IIS, Docker, HTTPS, LAN, tài khoản dịch vụ).
- Đã có (DEV-FIX-027A/027B): `appsettings.Production.json` an toàn (`AllowedHosts` chỉ localhost, EF Core log mức `Warning`), header bảo mật trong ứng dụng,
  content root theo thư mục ứng dụng, `Data Source` tương đối giải theo content root, gói publish không có `.pdb` và `appsettings.Development.json`.
- Giới hạn request trong ứng dụng: 8 MiB một lần gửi; 8 MiB–30.000.000 B được đọc bỏ tối đa 30 s rồi trả 413 tiếng Việt; > 30.000.000 B trả 413 ngay (trần cứng).
- `Program.cs` chưa cấu hình Data Protection (khóa nằm trong hồ sơ người dùng; IIS không nạp hồ sơ thì khóa có thể chỉ ở bộ nhớ → form lỗi 400 sau recycle, SP-15).
- Logging chỉ ra console. Khi stdout bị chuyển hướng ra tệp trên Windows, tiếng Việt có dấu bị hỏng mã (BUG-019, `Kh�ng th? nh�n b?n…`). Chưa có sink tệp, chưa xoay vòng, chưa giám sát.
- Sao lưu SQLite WAL đã diễn tập trên máy phát triển: Online Backup API 167 MB trong 1,7 s khi đang ghi, 0 lỗi; bản sao `integrity_check=ok`. Lịch/RPO/RTO mới là đề xuất.
- Phông PDF: tìm `Reports:FontPath`, rồi `%WINDIR%\Fonts\arial.ttf`, DejaVuSans (Linux); không có phông thì xuất PDF trả 503, xem trước/in vẫn dùng được.
- Migration chạy tự động khi ứng dụng khởi động.

## 2. Yêu cầu và ràng buộc

1. SQLite: **một máy chủ, một tiến trình**, CSDL trên ổ cục bộ (ADR-003).
2. HTTPS bắt buộc trước khi bật đăng nhập (ADR-002).
3. Nhật ký đọc được tiếng Việt, xoay vòng, không chứa dữ liệu đo/mật khẩu.
4. Cập nhật phiên bản không chạm dữ liệu; có sao lưu trước mỗi lần cập nhật; có đường quay lại.
5. Đội IT nhà máy vận hành được (ưu tiên công nghệ Windows quen thuộc).
6. Không thêm cấu hình bảo mật trùng lặp giữa IIS và ứng dụng (header đã do ứng dụng phát).

## 3. Các lựa chọn lưu trữ ứng dụng

| | **A. IIS in-process (ANCM)** | B. IIS out-of-process (reverse proxy → Kestrel) | C. Windows Service + Kestrel | D. Docker (Linux container) |
|---|---|---|---|---|
| Hạ tầng | Windows Server + ASP.NET Core 10 Hosting Bundle | Như A | Windows Server + ASP.NET Core Runtime | Docker Engine + người vận hành |
| HTTPS | Binding IIS, chứng chỉ trong kho Windows | Như A | Cấu hình Kestrel đọc chứng chỉ từ kho Windows | Reverse proxy hoặc Kestrel + tệp chứng chỉ |
| Windows Authentication (nếu ADR-002 chọn A) | Tích hợp sẵn | Có (chuyển token) | Negotiate trên Kestrel | Phức tạp (keytab) |
| Bảo trì/sao lưu nguội | `app_offline.htm` | `app_offline.htm` | Dừng/khởi động dịch vụ | Dừng container |
| Giới hạn request | IIS `requestFiltering` + `IISServerOptions` | IIS + Kestrel | Kestrel | Proxy + Kestrel |
| Giới hạn kết nối/tần suất tầng máy chủ | IIS (`maxConnections`, Dynamic IP Restrictions) | IIS + Kestrel | Kestrel `Limits` | Proxy |
| Rủi ro SQLite | Overlapped recycle tạo 2 tiến trình trong lúc chuyển giao → phải tắt | Như A | Không | Volume phải là ổ cục bộ |
| Phông PDF | Arial có sẵn | Arial có sẵn | Arial có sẵn | Phải cài DejaVu/mount phông |
| Thư viện mới | Không | Không | `Microsoft.Extensions.Hosting.WindowsServices` | Không (image chính thức) |
| Hiệu năng | Tốt nhất trên IIS | Thêm một chặng proxy | Tốt | Tốt |

## 4. Quyết định đề xuất

### 4.1 Lưu trữ: IIS in-process (A); dự phòng: Windows Service + Kestrel (C)

- Chọn A nếu máy chủ có/được phép cài IIS. **[PO-T1]** Nếu IT không cho IIS → C. Không chọn D ở giai đoạn này: thêm hạ tầng, phông, Kerberos phức tạp, không có lợi ích rõ cho một máy chủ.
- Cấu hình App Pool (bắt buộc với SQLite):

| Thiết lập | Giá trị |
|---|---|
| .NET CLR version | No Managed Code |
| Managed pipeline | Integrated |
| Maximum Worker Processes | **1** (không web garden) |
| Disable Overlapped Recycle | **True** (tránh hai tiến trình cùng mở SQLite) |
| Regular Time Interval (recycle định kỳ) | **0** (tắt). Nếu IT yêu cầu, đặt lịch cố định ngoài ca, ví dụ 03:00 |
| Idle Time-out | **0** (tắt): tránh khởi động nguội đầu ca, giữ bộ đệm xem trước |
| Load User Profile | True |
| Identity | ApplicationPoolIdentity (`IIS AppPool\MSA`) |
| Start Mode | AlwaysRunning |
| Site: Preload Enabled (bổ sung 26/12/2026, Đề xuất) | **True** (`applicationDefaults.preloadEnabled`), cùng tính năng Windows **IIS Application Initialization** (`Web-AppInit`) |

> **Bổ sung 26/12/2026 (TASK-038; Đề xuất — điều phối viên duyệt theo ủy quyền Project Owner).** `Start Mode = AlwaysRunning` chỉ khởi động **worker process** khi App Pool chạy/recycle; ANCM in-process chỉ nạp ứng dụng .NET khi có request đầu tiên, trừ khi site bật `preloadEnabled` và máy có Application Initialization. Từ khi có dịch vụ nền trong tiến trình (worker in QR, ADR-007 §18.3; về sau mọi `BackgroundService`), thiếu hai thiết lập này thì sau recycle (định kỳ 03:00 nếu IT đặt, đổi cấu hình, cập nhật) dịch vụ nền **đứng** tới khi có người mở trang. Hệ quả phụ có lợi: khởi động nguội (migration, nạp Data Protection) xảy ra trước người dùng đầu tiên.
>
> - Không đổi giả định một tiến trình (ADR-003 §4.5.7): preload không tạo tiến trình thứ hai; `Disable Overlapped Recycle = True` vẫn bắt buộc.
> - Áp dụng ngay được (vô hại khi chưa có worker). Bắt buộc trước khi bật in QR (`Printing:Mode ≠ Disabled`).
> - Không cần `<applicationInitialization>` trong `web.config` (không cần URL khởi động riêng); nếu IT muốn trang làm nóng thì chỉ dùng `/healthz` (ẩn danh, không ghi CSDL).
> - Việc cho security-devops: thêm dòng vào `deployment.md` §7.2 (bảng App Pool/site, lệnh mẫu: `Install-WindowsFeature Web-AppInit`; `appcmd set site "MSA" /applicationDefaults.preloadEnabled:true`) và mục kiểm tra §10. Kiểm trong TASK-033 (§9 mục 12).
> - NOT VERIFIED: hành vi trên IIS thật dưới ApplicationPoolIdentity; cú pháp lệnh theo phiên bản Windows Server của nhà máy.

- Thư mục (đề xuất):

| Đường dẫn | Nội dung | Quyền NTFS cho `IIS AppPool\MSA` |
|---|---|---|
| `D:\Apps\MSA\releases\<phiên bản>\` | Gói publish từng phiên bản | Read & Execute |
| `D:\Apps\MSA\current` | Site trỏ tới đây (junction tới phiên bản đang chạy) | Read & Execute |
| `D:\MSAData\` | `msa-analyzer.db`, `-wal`, `-shm` | Modify |
| `D:\MSAData\keys\` | Khóa Data Protection | Modify; chỉ App Pool + Administrators |
| `D:\MSALogs\` | Nhật ký ứng dụng | Modify |
| `E:\MSABackup\` (ổ vật lý khác) | Bản sao lưu | App Pool: không quyền; tài khoản sao lưu: Modify |

- Cấu hình riêng của máy chủ đặt bằng **biến môi trường ở cấp App Pool** (`applicationHost.config`, phần `environmentVariables` của App Pool `MSA`; lệnh `appcmd` mẫu ở `deployment.md` §6).
  **Không** đặt biến môi trường hay cấu hình riêng của máy chủ trong `web.config` của site: `web.config` nằm trong gói publish và bị thay mỗi lần chép gói (SR-032-06).
  Phương án C: biến môi trường của dịch vụ Windows. Gói mới vì vậy không ghi đè cấu hình máy chủ. *(Sửa 21/12/2026, §12.)*

### 4.2 Giới hạn request khớp giữa các tầng (IIS in-process)

| Tầng | Thiết lập | Giá trị | Lý do |
|---|---|---|---|
| IIS `requestFiltering/requestLimits` | `maxAllowedContentLength` | **30000000** (ghi tường minh trong `web.config`) | Bằng trần cứng của ứng dụng (`UploadLimits.MaxDrainBytes`). Nếu thấp hơn 8 MiB, IIS chặn trước và người dùng thấy trang lỗi IIS tiếng Anh |
| IIS `requestFiltering/requestLimits` | `maxQueryString`, `maxUrl` | Mặc định | |
| `IISServerOptions` | `MaxRequestBodySize` | 30000000 (mặc định) | `UploadRequestGuard` nâng từng request qua `IHttpMaxRequestBodySizeFeature`; không được thấp hơn trần đọc bỏ |
| Ứng dụng | `UploadLimits` | 8 MiB / đọc bỏ tới 30.000.000 B / 30 s | Không đổi |
| IIS `webLimits` | `minBytesPerSecond` | 240 (mặc định) | Cắt kết nối gửi quá chậm |
| IIS site `limits` | `maxConnections` | 500 (đề xuất, đo lại ở TASK-033) | Chặn tràn kết nối (ADR-002 §4.7) |
| IIS `requestFiltering` | `removeServerHeader` | true | Ẩn header Server của IIS. Không thêm header bảo mật ở IIS (ứng dụng đã phát) |

Request > 30.000.000 B sẽ nhận trang lỗi IIS (404.13), không phải trang 413 tiếng Việt. Chấp nhận được, vì trình duyệt đã chặn tệp > 2 MB/5 MiB trước khi gửi.
Có thể thêm trang lỗi tùy chỉnh của IIS cho 404.13 sau (tùy chọn).

Nếu chọn C (Kestrel trực tiếp): `KestrelServerOptions.Limits.MaxRequestBodySize` = 30000000 (mặc định), `MaxConcurrentConnections` = 500,
`MinRequestBodyDataRate` giữ mặc định (240 B/s, ân hạn 5 s), `RequestHeadersTimeout` 30 s.

**NOT VERIFIED (phải kiểm ở TASK-033):** hành vi `IHttpMaxRequestBodySizeFeature` nâng giới hạn từng request khi chạy in-process; đọc bỏ 29 MB qua IIS vẫn trả 413 tiếng Việt.

### 4.3 HTTPS, chứng chỉ, HSTS, AllowedHosts

- Tên truy cập: một tên DNS nội bộ cố định, ví dụ `msa.<miền-nội-bộ>`. Người dùng dùng tên này, không dùng IP. **[PO-T2]**
- Chứng chỉ: do **CA nội bộ** của nhà máy cấp (AD CS nếu có). SAN gồm FQDN và tên ngắn. Gốc CA được GPO phân phối tới máy khách.
  Nếu nhà máy không có CA: tạo một CA gốc riêng cho ứng dụng và cài thủ công lên máy khách (kém hơn; cần quy trình gia hạn). Không dùng chứng chỉ tự ký trực tiếp cho site.
- Binding: chỉ 443. Cổng 80 hoặc đóng, hoặc chỉ chuyển hướng sang 443. Ứng dụng giữ `UseHttpsRedirection()`; đặt `HTTPS_PORT=443` hoặc `https_port` để hết cảnh báo "Failed to determine the https port".
- HSTS: ứng dụng đã gọi `UseHsts()` (mặc định max-age 30 ngày, **không** `includeSubDomains`). Giữ **không** `includeSubDomains` và **không** preload,
  vì có thể làm hỏng các trang HTTP nội bộ khác cùng miền. Giai đoạn đầu max-age 1 ngày; sau 2 tuần ổn định nâng lên 365 ngày (cấu hình `AddHsts`).
- Cookie: khi có HTTPS, đặt `CookieSecurePolicy.Always` cho cookie antiforgery, TempData và cookie đăng nhập (ADR-002).
- `AllowedHosts`: biến môi trường liệt kê FQDN và tên ngắn (ví dụ `msa.nhamay.local;MSA-SRV01`). Không dùng `*`. Kiểm: `Host: evil.example` → 400.
- Gia hạn chứng chỉ: security-devops lập lịch nhắc trước 30 ngày; kiểm hạn chứng chỉ nằm trong giám sát (4.6).
- Nếu có reverse proxy phía trước (không khuyến nghị ở A): cấu hình `ForwardedHeaders` với `KnownProxies` cụ thể, để IP máy khách đúng cho giới hạn tần suất và kiểm toán (ADR-002).

### 4.4 Khóa Data Protection bền vững (SP-15)

Developer thêm vào `Program.cs` (TASK-032):

- `SetApplicationName("MSA.Analyzer")`: cố định, để đổi thư mục phát hành (`releases\<phiên bản>`) không làm mất hiệu lực khóa.
- `PersistKeysToFileSystem(<Thư mục khóa>)`; đường dẫn đọc từ cấu hình `DataProtection:KeysPath` (Production: `D:\MSAData\keys`). Development giữ mặc định.
- `ProtectKeysWithDpapi()` trên Windows: mã hóa khóa khi lưu. Thư mục khóa chỉ cấp quyền cho App Pool và Administrators.
- Thiếu cấu hình `KeysPath` ở Production thì ghi log `Warning` khi khởi động (không chặn khởi động).

Hệ quả: recycle/khởi động lại không làm lỗi form đang mở, không đăng xuất người dùng (sau ADR-002).
Khóa được DPAPI bảo vệ theo máy/tài khoản nên **không khôi phục được trên máy khác**. Điều này chấp nhận được: ứng dụng không mã hóa dữ liệu lưu trữ bằng Data Protection;
mất khóa chỉ làm người dùng phải đăng nhập lại và gửi lại form. Không cần sao lưu thư mục khóa.

### 4.5 Logging (hướng xử lý BUG-019)

**Bước 1 (BUG-019, không thêm thư viện):** đặt `Console.OutputEncoding = UTF8` (không BOM) ngay đầu `Program.cs`.
Khi stdout bị chuyển hướng (IIS `stdoutLogFile`, `> server.log`, dịch vụ), tiếng Việt được ghi UTF-8 đúng.
Thêm test: chạy tiến trình Production có chuyển hướng stdout, kích hoạt một log tiếng Việt, đọc tệp bằng UTF-8, so đúng chuỗi (QC đã đề nghị trong BUG-019).
IIS `stdoutLogEnabled` **chỉ** bật tạm khi chẩn đoán khởi động (không xoay vòng, tệp lớn dần).

**Bước 2 (sink tệp có xoay vòng, thư viện mới):** dùng **Serilog** (`Serilog.AspNetCore`, `Serilog.Sinks.File`), cấu hình qua `appsettings`:

| Thiết lập | Giá trị đề xuất |
|---|---|
| Đường dẫn | `D:\MSALogs\msa-.log` (cấu hình `Logging:File:Path`) |
| Mã hóa | UTF-8, không BOM |
| Xoay vòng | Hằng ngày + khi vượt 50 MB |
| Giữ lại | **90 ngày**: tệp log cũ hơn 90 ngày bị xóa; không giới hạn số tệp. **[PO-T5]** *(Sửa 21/12/2026, §12: bản trước ghi nhầm "90 tệp".)* |
| Mức | `Information` cho ứng dụng; `Warning` cho `Microsoft.AspNetCore` và EF Core (như `appsettings.Production.json` hiện có) |
| Trường bắt buộc | Thời điểm (UTC), mức, category, EventId, `CorrelationId` (= TraceIdentifier, "Mã yêu cầu" trên trang lỗi), `UserName` (sau ADR-002) |
| Không ghi | Giá trị đo, nội dung tệp, mật khẩu, cookie, token antiforgery |

- Giữ thêm **Windows Event Log** (provider mặc định của ASP.NET Core trên Windows, mức `Warning` trở lên) để công cụ giám sát của IT đọc được.
- Không tự viết logger tệp: thêm mã phải bảo trì, dễ sai khi xoay vòng/khóa tệp.
- Thay thế nếu PO không muốn thêm thư viện: chỉ bước 1 + Event Log. Nhược điểm: không có tệp xoay vòng để gửi cho người phân tích sự cố.
- Giới hạn tần suất 30 dòng/60 s của `RequestLimitLogger` (developer tự chọn) được chấp nhận làm mặc định. Đưa giá trị vào cấu hình khi làm bước 2.

### 4.6 Giám sát

- Endpoint `/healthz` (ẩn danh, chỉ trả `Healthy`/`Unhealthy`, không lộ chi tiết), dùng `AddHealthChecks()` có sẵn trong framework.
  Kiểm tra: mở được CSDL và chạy `SELECT 1`; thư mục log ghi được. Không thêm gói health check EF.
- IT giám sát bằng công cụ sẵn có (Zabbix, PRTG, SCOM… **[PO-T6]**):
  - `/healthz` mỗi phút;
  - dung lượng trống ổ `D:` và `E:` (cảnh báo khi < 20%);
  - kích thước `msa-analyzer.db-wal` (cảnh báo khi > 500 MB);
  - Event Log mức Error của ứng dụng;
  - kết quả tác vụ sao lưu (4.7);
  - hạn chứng chỉ (< 30 ngày).
- Theo dõi hằng tuần (security-devops): số dòng "database is locked" và thời gian xử lý ghi chậm trong log (điều kiện kích hoạt ADR-003 §4.3).

### 4.7 Sao lưu và khôi phục (đề xuất RPO/RTO, chờ Project Owner duyệt)

| Mục | Đề xuất |
|---|---|
| **RPO** | **≤ 4 giờ** trong ca sản xuất (06:00–22:00), ≤ 24 giờ ngoài ca. Phương án tiết kiệm hơn: chỉ sao lưu hằng đêm (RPO ≤ 24 giờ, như bản nháp). **[PO-T3]** |
| **RTO** | **≤ 1 giờ** (khôi phục bản sao gần nhất trên cùng máy chủ); ≤ 1 ngày làm việc nếu phải dựng máy chủ mới |
| Cách sao lưu | **Online Backup API** (không dừng ứng dụng). Đã diễn tập 167 MB/1,7 s |
| Công cụ | Công cụ console .NET nhỏ trong repo (`tools/MSA.Backup`, dùng `Microsoft.Data.Sqlite` có sẵn; developer viết trong TASK-032): sao lưu → `PRAGMA integrity_check` → `foreign_key_check` → đếm bảng chính → SHA-256 → ghi nhật ký sao lưu → xoay vòng bản cũ. Không cài `sqlite3.exe` lên máy chủ trừ khi PO đồng ý |
| Lịch (Task Scheduler, tài khoản dịch vụ sao lưu riêng) | 10:00, 14:00, 18:00, 22:00 và 23:30 hằng ngày; thêm một lần **ngay trước mỗi lần triển khai** |
| Giữ lại | Bản trong ngày: 7 ngày; hằng ngày (23:30): 14 bản; hằng tuần: 8 bản; hằng tháng: 12 bản; bản trước triển khai: 5 lần gần nhất |
| Nơi lưu | `E:\MSABackup\` (ổ vật lý khác) + sao chép hằng ngày ra NAS/thư mục được IT sao lưu, ngoài máy chủ |
| Bảo mật | Thư mục sao lưu chỉ Administrators và tài khoản sao lưu. Bản sao chứa toàn bộ dữ liệu đo và nhật ký kiểm toán |
| Sau sao lưu đêm | `PRAGMA wal_checkpoint(TRUNCATE)` (ADR-003 §4.2) |
| Kèm theo | Gói publish đang chạy (đã có trong `releases\`), bản ghi biến môi trường của máy chủ (tài liệu vận hành, không chứa bí mật) |
| Diễn tập khôi phục | Hằng quý trên máy/thư mục cô lập, theo `backup-restore.md` §5–6, có biên bản |
| Khôi phục an toàn | `MSA.Backup restore` từ chối khi ứng dụng còn chạy theo hai dấu hiệu: (a) còn handle mở tệp CSDL/`-wal`; (b) dấu vết `<tên CSDL>.instance` (ADR-003 §4.5.7(2), §4.5.10), được ghi **bất kể** công tắc cổng ghi. Lỗi giữa chừng thì hoàn tác; mọi lỗi báo tiếng Việt, không để lại tệp tạm `.restoring` (bổ sung 21/12/2026) |

Không đưa thư mục khóa Data Protection vào sao lưu (4.4). Thư mục `Report_progress*` (bằng chứng dự án) sao lưu riêng theo lịch của máy phát triển.

**Làm rõ "mọi lỗi báo tiếng Việt" (25/12/2026, TASK-039; Đề xuất — điều phối viên duyệt theo ủy quyền Project Owner).** Áp dụng cho `MSA.Backup` và mọi lệnh dòng lệnh của ứng dụng (`create-admin`, `recompute-study-status`):

1. Mỗi thông điệp lỗi có **câu chính tiếng Việt** nêu: thao tác nào hỏng, nguyên nhân đã nhận biết (nếu có), và việc người vận hành phải làm (ví dụ "kiểm quyền Modify của tài khoản sao lưu trên thư mục …"). Người không đọc tiếng Anh phải xử lý được chỉ bằng câu chính và mã thoát.
2. Được phép thêm **chi tiết chẩn đoán** sau câu chính, trong ngoặc hoặc sau dấu hai chấm: tên kiểu ngoại lệ, `e.Message` của .NET, mã lỗi SQLite. Phần này có thể là tiếng Anh hoặc theo ngôn ngữ của Windows. Nó dùng để báo `developer`/IT, không thay câu chính.
3. **Không** được chỉ in `e.Message` (hoặc stack trace) mà không có câu chính. **Không** in stack trace ra console trừ khi có cờ chẩn đoán tường minh.
4. Chi tiết không chứa bí mật: mật khẩu (kể cả `MSA_ADMIN_PASSWORD`), nội dung tệp, giá trị đo. Đường dẫn tệp được phép.
5. Thông điệp là một dòng trên stderr (ký tự xuống dòng trong `e.Message` thay bằng dấu cách), để log của Task Scheduler/dịch vụ đọc được.
6. Test khẳng định câu chính (tiền tố tiếng Việt và mã thoát), **không** khẳng định nội dung `e.Message`, vì nội dung đó đổi theo phiên bản .NET và ngôn ngữ hệ điều hành.

Mã hiện tại (`MSA.Backup`, DEV-FIX-040A; `AdminCommand` TASK-034) đã theo mục 1–2, nên làm rõ này **không** cần sửa mã. Mục 5 (thay xuống dòng) chưa kiểm: ghi vào lần sửa `MSA.Backup` kế tiếp (cùng BUG-045).

**Bổ sung 26/12/2026 (sau DEV-FIX-057; Đề xuất — điều phối viên duyệt theo ủy quyền Project Owner): lỗi không lường trước (mã 1) và việc che giá trị (BUG-060).**

7. **Lỗi mã 1** (ngoại lệ không thuộc nhóm đã phân loại) của `create-admin`, `recompute-study-status` và `MSA.Backup`: câu chính tiếng Việt chung nêu thao tác và việc phải làm (ví dụ "Lệnh recompute-study-status gặp lỗi không lường trước. Không có thay đổi nào được ghi. Gửi dòng này cho bộ phận phát triển."), rồi `(Chi tiết: <Kiểu>: <e.Message>)`. Chi tiết **phải đi qua cùng bộ che** với thông điệp cấu hình (`CommandHostFailure.Mask` hoặc tương đương dùng chung), không in nguyên văn. Hiện mã 1 của `AdminCommand`/`RecomputeStatusCommand` in `e.Message` nguyên văn (DEV-FIX-057 §6): chưa thấy lộ bí mật trong 46 ca QC, nhưng là khoảng trống của mục 4.
8. **Phân loại giá trị khi che.** (a) **Bí mật** (mật khẩu, `MSA_ADMIN_PASSWORD`, `Password=`/`Pwd=` trong chuỗi kết nối, giá trị của tham số có tên chứa `password`/`secret`/`key`): **không bao giờ** xuất hiện, dù đến từ dòng lệnh, biến môi trường hay tệp cấu hình. Đây là yêu cầu cứng, có test. (b) **Giá trị không bí mật** (đường dẫn, mức log, số): được phép xuất hiện trong phần "(Chi tiết: …)" (mục 4 đã cho phép đường dẫn); che chúng là nỗ lực tốt nhất, không bắt buộc. (c) **Tên khóa và câu quy tắc** trong câu chính **không bao giờ** bị che (H13 của BUG-060 là lỗi thật, dù S4).
9. Hướng xử lý BUG-060 theo mục 8: sửa phần (c) — chỉ thay giá trị ngoài phần `'khóa'`, hoặc che theo vị trí (đoạn trong nháy đơn sau `=`); **không** bắt buộc che giá trị không bí mật đến từ biến môi trường hay đường dẫn chuẩn hóa (S40, S51, S53). Quyết định (3) ngày 26/12/2026 ("che cả giá trị không bí mật") vì vậy áp cho **câu chính** do ứng dụng sinh; phần chi tiết .NET theo mục 8(b). security-devops/technical-writer sửa `deployment.md` §6.5.2 cho khớp ("Giá trị trong câu chính được thay bằng `'…'`; phần chi tiết có thể chứa đường dẫn hoặc giá trị không bí mật, không bao giờ chứa mật khẩu"). Mục 7 và 9 gộp vào lần sửa dòng lệnh kế tiếp (cùng BUG-060, QS-14), không mở DEV-FIX riêng.

### 4.8 Quy trình phát hành và rollback

1. **Chuẩn bị:** commit đã nghiệm thu có tag `accept/TASK-xxx` (ADR-001). Máy build: checkout sạch → `dotnet build -c Release` (0/0) → `dotnet test -c Release` (PASS, 0 SKIP)
   → `dotnet list package --vulnerable --include-transitive` (0) → `dotnet publish` → nén gói + `publish-manifest.txt` SHA-256 → tag `release/<yyyy.MM.dd>-<n>`.
2. **Trước triển khai:** thông báo người dùng; chạy sao lưu "trước triển khai" (4.7) và kiểm tra hợp lệ.
3. **Triển khai:** chép gói vào `releases\<phiên bản>\` → kiểm SHA-256 → đặt `app_offline.htm` vào `current` → đổi junction `current` sang phiên bản mới → xóa `app_offline.htm`.
   Migration bổ sung tự chạy khi khởi động. Kiểm log khởi động không có lỗi migration.
4. **Kiểm tra sau triển khai (≤ 15 phút):** danh mục ở `deployment.md` §10 (CSS/JS không rỗng, header, `/healthz`, mở `/Studies`, một trang Kết quả, xuất một PDF tiếng Việt, đăng nhập sau ADR-002).
5. **Ghi nhật ký triển khai:** phiên bản, tag, SHA-256 gói, bản sao lưu trước triển khai, người thực hiện, kết quả kiểm tra.

**Rollback:**
- Lỗi phát hiện trong kiểm tra sau triển khai, phiên bản mới **không có migration**: đổi junction về phiên bản trước. Mất ≤ 5 phút. Không mất dữ liệu.
- Phiên bản mới **có migration bổ sung**: phiên bản cũ thường vẫn chạy được trên lược đồ mới (cột/bảng thêm nullable, bản cũ không đọc tới). Đổi junction về bản cũ.
  Điều này phải được **diễn tập** trên bản sao CSDL trước mỗi lần phát hành có migration (TASK-033 làm lần đầu).
- Nếu bản cũ không chạy được trên lược đồ mới: khôi phục bản sao "trước triển khai" (`backup-restore.md` §5). Dữ liệu nhập sau thời điểm triển khai bị mất.
  Vì vậy quyết định rollback phải đưa ra trong khung kiểm tra sau triển khai, trước khi người dùng nhập dữ liệu thật.
- Giữ 3 phiên bản gần nhất trong `releases\`.

### 4.9 Phông tiếng Việt cho PDF

- Windows Server có Desktop Experience: đặt tường minh `Reports__FontPath=C:\Windows\Fonts\arial.ttf` (không dựa vào dò tìm). Arial phủ đủ dấu tiếng Việt.
- Windows Server Core hoặc máy không có Arial: dùng **DejaVu Sans** (giấy phép tự do, phủ tiếng Việt) chép vào `D:\Apps\MSA\fonts\` và trỏ `Reports__FontPath` tới đó.
- Kiểm tra giấy phép nhúng phông vào PDF trước khi dùng (security-devops ghi kết luận vào tài liệu vận hành).
- Kiểm tra sau mỗi lần triển khai: xuất một PDF có chuỗi "Phân tích hệ thống đo lường – Người vận hành" và đối chiếu bằng mắt + trích văn bản PDF.

## 5. Hệ quả

- Thư viện mới: `Serilog.AspNetCore`, `Serilog.Sinks.File` (bước 2 của 4.5). Với phương án C thêm `Microsoft.Extensions.Hosting.WindowsServices`.
- Mã (TASK-032, developer): `Console.OutputEncoding`, Data Protection, cấu hình HSTS, cookie Secure, `/healthz`, Serilog, `web.config` mẫu (giới hạn ở 4.2), công cụ `tools/MSA.Backup` + test.
- Vận hành (TASK-033, security-devops): dựng máy chủ thử theo ADR này, chứng chỉ, App Pool, quyền NTFS, Task Scheduler sao lưu, giám sát, diễn tập khôi phục và rollback; cập nhật `docs/operations/` từ "bản nháp" thành tài liệu chính thức.
- Người dùng truy cập qua `https://<tên DNS>`; phải có gốc CA nội bộ trên máy khách.

## 6. Rủi ro và giảm thiểu

| Rủi ro | Mức | Giảm thiểu |
|---|---|---|
| Overlapped recycle/hai tiến trình mở SQLite | Cao | 4.1 (Max Worker Processes = 1, Disable Overlapped Recycle = True); kiểm trong TASK-033 |
| IIS chặn trước ứng dụng với giới hạn khác | Trung bình | 4.2 ghi tường minh `maxAllowedContentLength=30000000`; test 9 MiB và 29 MB qua IIS |
| Mất khóa Data Protection sau recycle | Trung bình | 4.4 |
| HSTS `includeSubDomains` làm hỏng site nội bộ khác | Trung bình | Không bật `includeSubDomains`/preload |
| Chứng chỉ hết hạn → người dùng bị chặn | Trung bình | Giám sát hạn, nhắc trước 30 ngày |
| Sao lưu chạy nhưng bản sao hỏng/không ai kiểm | Trung bình | Công cụ sao lưu tự kiểm `integrity_check` + cảnh báo; diễn tập hằng quý |
| Migration tự chạy làm hỏng dữ liệu khi triển khai | Thấp | Migration chỉ bổ sung; sao lưu trước triển khai; diễn tập rollback |
| Log quá lớn làm đầy ổ | Thấp | Xoay vòng + giữ 90 ngày + giám sát dung lượng. Không có trần tổng dung lượng log (SR-032-11): dựa vào cảnh báo ổ < 20% (4.6). *(Sửa 21/12/2026, §12.)* |
| Log chứa dữ liệu cá nhân | Thấp | Quy tắc "không ghi" ở 4.5; thời hạn lưu |

## 7. Kế hoạch thực hiện

1. **TASK-029** (developer): bước 1 của 4.5 (BUG-019) cùng các BUG S4 khác. Có thể làm ngay khi PO duyệt riêng mục 4.5 bước 1.
2. **TASK-032** (developer): 4.3 (phần ứng dụng), 4.4, 4.5 bước 2, 4.6 (`/healthz`), 4.7 (công cụ sao lưu), `web.config` mẫu cho 4.2.
3. **TASK-033** (security-devops, qc-tester): dựng máy chủ thử (staging) theo 4.1–4.3, chạy sao lưu/khôi phục/rollback, đo hiệu năng và giới hạn tần suất qua LAN, E2E trên trình duyệt thật (Edge, Chrome) từ máy khác.
4. technical-writer: hướng dẫn vận hành (triển khai, sao lưu, khôi phục, gia hạn chứng chỉ, xử lý sự cố) từ `docs/operations/`.
5. Go-live Production chỉ sau khi TASK-033 đạt và ADR-002 (TASK-034/035) xong, trừ khi PO chấp nhận chạy thử có giới hạn mạng.

## 8. Rollback (của chính ADR này)

- Thay đổi mã ở TASK-032 đều quay về được bằng gói phát hành trước. Data Protection: nếu bỏ cấu hình bền vững, người dùng chỉ phải gửi lại form.
- Nếu IIS không phù hợp sau khi thử: chuyển sang C (Windows Service). Cùng gói publish, chỉ khác cách khởi chạy và cấu hình HTTPS ở Kestrel.

## 9. Tiêu chí kiểm chứng

1. BUG-019: log tiếng Việt khi stdout chuyển hướng ra tệp đọc đúng bằng UTF-8 (test tự động + QC retest RT theo BUG-019).
2. Tệp log Serilog: UTF-8 không BOM, xoay vòng theo ngày/kích thước (kiểm bằng cấu hình kích thước nhỏ trong test), không chứa `Measurements[` hay giá trị đo của kịch bản thử.
3. Recycle App Pool trong lúc form Worksheet đang mở → gửi form thành công (không 400 antiforgery).
4. Qua IIS staging: 9 MiB → 413 tiếng Việt; 29 MB → 413 tiếng Việt; 31 MB → lỗi IIS 404.13 (ghi nhận); tệp hợp lệ 1,9 MB → nhập được.
5. HTTPS: chứng chỉ hợp lệ trên Edge/Chrome của máy khác không có cảnh báo; HTTP chuyển hướng 443; header HSTS có mặt qua HTTPS; cookie có `Secure`.
6. `AllowedHosts`: tên DNS đúng → 200; `Host: evil.example` → 400.
7. `/healthz` trả 200 khi bình thường; trả 503 khi đổi tên tạm tệp CSDL hoặc khóa quyền ghi thư mục log (trên staging).
8. Sao lưu tự động chạy đúng lịch 1 tuần trên staging; mỗi bản `integrity_check=ok`, có SHA-256 trong nhật ký; diễn tập khôi phục đạt RTO ≤ 1 giờ (ghi thời gian thật).
9. Diễn tập rollback: bản trước chạy được trên bản sao CSDL sau migration của bản mới, hoặc ghi rõ là không chạy được và quy trình khôi phục được dùng thay.
10. PDF xuất trên máy chủ hiển thị đúng dấu tiếng Việt.
11. (Bổ sung 21/12/2026) Trên staging IIS: App Pool `MSA` (ApplicationPoolIdentity) chạy nhàn rỗi tới khi pool nhả handle; `MSA.Backup restore` chạy bằng tài khoản dịch vụ sao lưu → mã 3, CSDL không đổi. Lặp lại với `Database__WriteGate__Enabled=false`. Chạy thêm một bản ứng dụng bằng tài khoản khác trỏ cùng CSDL → Warning "Phát hiện nhiều tiến trình cùng dùng CSDL" ở tiến trình khởi động sau.

12. (Bổ sung 26/12/2026) Trên staging IIS: site có `preloadEnabled=true`, máy có Application Initialization; recycle App Pool rồi **không** gửi request nào: trong ≤ 1 phút log khởi động ứng dụng xuất hiện (và khi có in QR: worker chạy, ADR-007 AC-QR-37).

## 10. Giả định và câu hỏi cho Project Owner

Giả định: có một máy chủ Windows Server 2019+ trong LAN nhà máy, ổ dữ liệu cục bộ, IT hỗ trợ DNS và tường lửa.

- **PO-T1:** Máy chủ có IIS hoặc được phép cài IIS không? Khuyến nghị: **IIS in-process**; không được thì Windows Service.
- **PO-T2:** Tên DNS nội bộ cho ứng dụng; nhà máy có CA nội bộ (AD CS) không? Khuyến nghị: dùng CA nội bộ.
- **PO-T3:** RPO: chọn **≤ 4 giờ trong ca** (khuyến nghị, gần như không tốn tài nguyên) hay ≤ 24 giờ? RTO ≤ 1 giờ?
- **PO-T4:** Chấp thuận thêm Serilog (`Serilog.AspNetCore`, `Serilog.Sinks.File`)? Khuyến nghị: **có**.
- **PO-T5:** Thời hạn giữ log ứng dụng? Khuyến nghị: **90 ngày**.
- **PO-T6:** IT dùng công cụ giám sát nào; có NAS/thư mục được sao lưu để chép bản sao ra ngoài máy chủ không?
- **PO-T7:** Chấp thuận công cụ sao lưu .NET trong repo thay cho cài `sqlite3.exe`? Khuyến nghị: **có**.

## 11. NOT VERIFIED

- Toàn bộ hành vi trên IIS thật (in-process, giới hạn request, recycle, Load User Profile), HTTPS thật, LAN thật.
- `ProtectKeysWithDpapi` dưới ApplicationPoolIdentity.
- Thời gian sao lưu/khôi phục trên máy chủ thật với kích thước CSDL thật.
- Giấy phép nhúng phông Arial/DejaVu vào PDF chưa được kiểm về mặt pháp lý.

## 12. Nhật ký sửa đổi

| Ngày | Người sửa | Mục | Nội dung | Loại | Căn cứ |
|---|---|---|---|---|---|
| 07/12/2026 | Project Owner | Toàn bộ | APPROVED theo khuyến nghị (PO-T1..PO-T7) | Quyết định | Bảng trạng thái |
| 21/12/2026 | solution-architect | §4.5 bảng Serilog, dòng "Giữ lại" | "90 tệp (khoảng 3 tháng)" → "90 ngày: tệp log cũ hơn 90 ngày bị xóa; không giới hạn số tệp". Văn bản cũ mâu thuẫn với PO-T5 ("giữ log 90 ngày"). Mã TASK-032 đã làm đúng PO-T5 (`retainedFileTimeLimit` 90 ngày, `retainedFileCountLimit: null`), security-devops và QC đã kiểm xóa theo ngày | Sửa lỗi văn bản, không đổi quyết định | SR-032-10; QC-RETEST-032 §3.7 |
| 21/12/2026 | solution-architect | §6 dòng "Log quá lớn làm đầy ổ" | "giữ 90 tệp" → "giữ 90 ngày"; ghi rõ không có trần tổng dung lượng log, dựa vào giám sát ổ (4.6) | Sửa lỗi văn bản, không đổi quyết định | SR-032-10, SR-032-11 |
| 21/12/2026 | solution-architect | §4.1 gạch đầu dòng cuối | Bỏ phương án "biến môi trường trong `web.config`". Chỉ còn: biến môi trường cấp App Pool (`applicationHost.config`), hoặc biến môi trường của dịch vụ với phương án C. Lý do: `web.config` thuộc gói publish và bị thay mỗi lần chép gói; `deployment.md` §6, §7.1 và chú thích trong `web.config` mẫu đã theo cách này từ DEV-FIX-032A. Ý định gốc của §4.1 ("để gói mới không ghi đè") giữ nguyên | Sửa lỗi văn bản (bỏ một lựa chọn tự mâu thuẫn với chính mục tiêu của câu), không đổi quyết định | SR-032-06; QC-RETEST-032 §3.6, §6 mục 3 |
| 21/12/2026 | solution-architect | Bảng trạng thái, Nguồn, Ngày đề xuất | Ghi bản sửa lỗi văn bản và căn cứ | Ghi chú | |
| 21/12/2026 | solution-architect | §4.7, §9 mục 11 | Khôi phục an toàn dựa vào dấu vết tiến trình luôn được ghi (ADR-003 §4.5.10) | Bổ sung, PROPOSED | TASK-032 nghiệm thu "Việc mở chuyển tiếp" mục 3 |
| 25/12/2026 | solution-architect | §4.7 (đoạn "Làm rõ 'mọi lỗi báo tiếng Việt'") | Câu chính tiếng Việt bắt buộc; chi tiết `e.Message` .NET (có thể tiếng Anh) được phép trong ngoặc sau câu chính; không lộ bí mật; một dòng; test khẳng định câu chính | Làm rõ, không đổi quyết định; Đề xuất — điều phối viên duyệt theo ủy quyền Project Owner | Quyết định 21/12/2026 (DEV-FIX-040A Pending QC); `TASK-040_Nghiem_thu.md` mục 2 |
| 26/12/2026 | solution-architect | §4.1 (dòng Preload Enabled + ghi chú), §9 mục 12 | `preloadEnabled` + IIS Application Initialization cho dịch vụ nền trong tiến trình (worker in QR); việc cho security-devops ở `deployment.md` §7.2 | Bổ sung, Đề xuất | `qr-printing-integration-notes.md` §3.1, §6; TASK-038 |
| 26/12/2026 | solution-architect | §4.7 mục 7–9 | Lỗi mã 1 của lệnh một lần qua cùng bộ che; phân loại bí mật / không bí mật / tên khóa; hướng xử lý BUG-060 | Làm rõ, Đề xuất | DEV-FIX-057 §6; `DEV-FIX-057_Nghiem_thu.md` mục 3; BUG-060 |
| 21/12/2026 | developer (TASK-040) | Bảng trạng thái | Chép vào repo; ghi nhận bản sửa lỗi văn bản và APPROVED bổ sung §4.7/§9 mục 11 theo quyết định điều phối viên 21/12/2026 (lệnh Project Owner 17/12/2026) | Ghi chú | `TASK-027_Quyet_dinh_Project_Owner.md`, dòng 21/12/2026 mở TASK-040 |

Các sửa đổi ngày 21/12/2026 không đổi quyết định nào đã APPROVED, không đổi mã hay cấu hình mặc định, và không cần TASK phát triển. Developer chép tệp này vào `docs/architecture/` trong task kế tiếp. Manifest đổi vì tệp `.md` dưới `docs/` thuộc phạm vi manifest.
