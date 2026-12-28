# Triển khai MSA Statistical Analyzer

> **Trạng thái: bản chính thức — chờ Project Owner duyệt** (security-devops, TASK-033, 27/12/2026). Thay bản nháp TASK-027.
> Phương án lưu trữ đã có ADR-004 (APPROVED 07/12/2026): IIS in-process, một App Pool một tiến trình; bỏ nhãn "Cần ADR" ở mục 7 và 9.
> TASK-033 thêm bộ script `scripts\deploy` và sổ tay [runbook-trien-khai.md](runbook-trien-khai.md), [go-live-checklist.md](go-live-checklist.md),
> [monitoring.md](monitoring.md), [thong-tin-can-nha-may.md](thong-tin-can-nha-may.md); §6.5.2 khớp ADR-004 §4.7 mục 9; §7.2 thêm `preloadEnabled`;
> §7.3 thêm `App_Data` rỗng (F-033-01); §8.3 mới (Host rỗng/sai dạng, QS-3/QS-4 của QC-TASK-039); §10 thêm mục; §10a kết quả diễn tập và
> đối chiếu ADR-004 §9. Phần cần máy chủ thật vẫn **NOT VERIFIED** (§10a).
>
> Cập nhật 27/12/2026 (security-devops, DEV-FIX-069, chờ Independent QC): §7.3 bỏ kế thừa ACL ở `D:\Apps\MSA` và đặt ACL tường minh
> (BUG-070), ghi rõ cách né tạm BUG-067 bỏ được khi nào; §10 thêm mục kiểm ACL gói (H-35..H-37) và `.pdb` ở cả gói `MSA.Backup` (BUG-072).
>
> Cập nhật 27/12/2026 (solution-architect, sau khi nghiệm thu DEV-FIX-067 và phần cục bộ TASK-033; Đề xuất — điều phối viên duyệt theo ủy quyền Project Owner):
> - §4, §7.3, §10: ứng dụng không cần quyền ghi thư mục gói (BUG-067);
> - §6.4, §8.3, §10: `Host:` rỗng và HTTP/1.0 không có Host nhận 400 (BUG-068);
> - §6.5.1: WAL tự đặt khi khởi động (BUG-071);
> - §6.5.2: che giá trị theo vị trí (BUG-060);
> - §6: IIS trả 413.1 cho yêu cầu > 30.000.000 B (F-033-06).
>
> Cập nhật 27/12/2026 (security-devops, TASK-049, chờ Independent QC): §2 thêm bảng phạm vi manifest theo tag (ADR-004 §4.10, phương án M2):
> hash cho `Build-MsaRelease.ps1 -ExpectedManifestSha256` phải là hash nghiệm thu của đúng tag và đúng phạm vi.
>
> Cập nhật 27/12/2026 (solution-architect, sau khi nghiệm thu TASK-045): §6.6 mới — khóa `Qr:Label:*`, tem QR dùng cổng khác 443, chữ nhỏ trên tem;
> §6 — `AllowedHosts` không có khoảng trắng thừa, ngoại lệ mục `tên:cổng`. Nội dung theo mã tại `main` = `e3d8b6b`.
>
> Cập nhật 28/12/2026 (solution-architect, sau khi nghiệm thu TASK-046): §6.6 — khóa `Qr:Reprint:*`, khóa lạ ở mọi độ sâu, bỏ hạn chế QS-45-1 đã sửa,
> dòng log để phát hiện dò mã tem. Nội dung theo mã tại `main` = `e429324`.
>
> Lịch sử: security-devops, TASK-027, 05/12/2026 (bản nháp đầu).
>
> Cập nhật 06/12/2026 (developer, DEV-FIX-027A, chờ Independent QC): mục 2, 4, 6, 8, 10 được chỉnh cho khớp thay đổi mã
> SP-03, SP-07, SP-09, SP-10, SP-14. Các phần khác giữ nguyên bản nháp của security-devops.
>
> Cập nhật 21/12/2026 (developer, TASK-032, chờ Independent QC): phần mã của ADR-004 — Data Protection bền vững (§6.2), log tệp Serilog (§6.3),
> `/healthz` (§6.4), HSTS/`https_port`/cookie Secure (§8), `web.config` mẫu (§2, §7.1), tệp tĩnh thiếu trả 404 (§3), khuyến cáo không ghi CSDL
> bằng công cụ ngoài (§6.1), danh mục kiểm tra (§10). Sao lưu/khôi phục bằng `tools/MSA.Backup`: [backup-restore.md](backup-restore.md).
> Phần cần hạ tầng thật (IIS, chứng chỉ CA nội bộ, NAS, giám sát) vẫn **NOT VERIFIED**, làm ở TASK-033.
>
> Cập nhật 21/12/2026 (solution-architect, TASK-040): §8 và §10 khớp TASK-036 (ADR-005, nghiệm thu 21/12/2026). Đã bỏ mẫu `customHeaders` IIS cũ
> có `'unsafe-inline'`. Tài liệu nay ghi CSP đích và `Permissions-Policy` mà ứng dụng phát, kèm yêu cầu không để IIS/proxy thêm, ghi đè hay nhân đôi header.
>
> Cập nhật 25/12/2026 (solution-architect, TASK-039; Đề xuất — điều phối viên duyệt theo ủy quyền Project Owner): §2 build/publish từ clone sạch của tag (QS-1 QC-TASK-037);
> §6.5 mới: đăng nhập (TASK-034/035) — khóa `Authentication:*`, `Cookies:SecurePolicy` cho cookie đăng nhập, `RateLimiting:*`, migration tự áp ở lần chạy đầu, lệnh `create-admin`;
> §9 ghi nhận đã có đăng nhập; §10 thêm mục kiểm. Nội dung mô tả theo mã tại `main` = `96ca0b3` (`accept/TASK-037`).
>
> Cập nhật 25/12/2026 (developer, DEV-FIX-039A sửa BUG-054, chờ Independent QC): §6.5.2 và §6.5.4 ghi thứ tự tham số của `create-admin` và
> `recompute-study-status`, các dạng bị từ chối mã 2, dòng `CSDL:` lệnh in ra và cú pháp đầy đủ một dòng cho bước `--apply`.

## 1. Nguyên tắc

1. **Chỉ triển khai bản `dotnet publish`.** Không chạy ứng dụng ở Production bằng `dotnet run` hoặc từ thư mục `src\`
   (xem mục 3 — quan sát O-1).
2. Mã nguồn được build từ một snapshot đã nghiệm thu (manifest SHA-256 khớp). Ghi SHA-256 của gói publish vào nhật ký triển khai.
3. Không sao chép `App_Data\` từ máy phát triển lên máy chủ; CSDL Production nằm ngoài thư mục ứng dụng (mục 4).
4. Không đặt `ASPNETCORE_ENVIRONMENT=Development` trên máy chủ (bật trang lỗi chi tiết và `DetailedErrors`).

## 2. Build và publish Release

**Luôn build từ clone sạch của tag đã nghiệm thu** (hoặc phát hành `release/…`), không build từ thư mục làm việc đã dùng để phát triển.
Lý do (QS-1 QC-TASK-037): khi `obj\` còn `project.assets.json` của lần restore trước, NuGet chạy restore "no-op" và **không** kiểm lại `packages.lock.json`;
lock file bị sửa (ví dụ `contentHash`, `resolved` của gói bắc cầu) không bị phát hiện. Từ clone sạch thì restore khóa dừng với NU1403/NU1107/NU1004.

```powershell
# Thư mục build tạm, chưa tồn tại. <tag> ví dụ accept/TASK-037; <remote> là repo Git nội bộ (ADR-001).
git clone --branch <tag> --depth 1 <remote> D:\Build\MSA-<tag-không-dấu-gạch-chéo>
Set-Location D:\Build\MSA-<tag-không-dấu-gạch-chéo>
git status --porcelain                 # phải rỗng
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\make-manifest.ps1 -Out D:\Build\source-manifest.txt
(Get-FileHash D:\Build\source-manifest.txt -Algorithm SHA256).Hash   # phải bằng snapshot SHA-256 ghi trong hồ sơ nghiệm thu (nguyên tắc 2, mục 1)
```

**Phạm vi manifest theo tag (TASK-049, ADR-004 §4.10).** Lệnh trên chạy `make-manifest.ps1` **của chính bản clone** với phạm vi mặc định của
bản đó, nên hash phải so với hash trong hồ sơ nghiệm thu của **đúng tag đang build**, không phải hash của tag khác hay của `main`:

| Tag | Phạm vi mặc định của `make-manifest.ps1` trong tag | Hash để so |
|---|---|---|
| Từ `accept/TASK-037` tới trước `accept/TASK-049` (ví dụ `accept/TASK-041`, `accept/TASK-043`, `accept/TASK-033`) | `TASK-037`: `*.cs`, `*.cshtml`, `*.csproj`, `*.md`, `*.csv` dưới `src\`, `tests\`, `docs\`, `tools\` + cấu hình, `wwwroot\js`, `wwwroot\css`, 2 LICENSE, `.slnx`, `Directory.Packages.props`, `dotnet-tools.json`, lock file | Hash "phạm vi TASK-037" của hồ sơ tag. Ví dụ `accept/TASK-033` (`a65cde0`): 427 tệp `A2BC72AB08F7CD6C6715F3301F1A0505B327D95C14E5F9580FCE2DBBA6DED3B9`; `accept/TASK-043` (`518771f`): 417 tệp `6BD521D52103C1CA5031B7B3C2CCC95B8A83CB1C3AC863B6BE957C9FC2FCB223` |
| Từ `accept/TASK-049` | `TASK-049` = `TASK-037` + **mọi tệp** dưới `scripts\` + mọi `*.json` dưới `tests\` và `tools\` + mọi tệp dưới thư mục `Fixtures\` trong `tests\` + `.gitattributes`, `.gitignore`, `global.json` (nếu có) | Hash "phạm vi TASK-049" của hồ sơ tag. Hồ sơ nghiệm thu TASK-049 ghi **hai** hash cho cùng commit (TASK-037 để nối chuỗi cũ, TASK-049 là baseline mới) |
| Trước `accept/TASK-037` | Phạm vi cũ (`TASK-036`, `TASK-032`, `DEV-FIX-027A`; trước TASK-028 chưa có script trong repo) | Hash của hồ sơ tag đó; chỉ dùng để diễn tập |

- Muốn so một tag mới với hash phạm vi cũ (ví dụ nối chuỗi baseline): thêm `-Scope TASK-037` vào lệnh trên (với `Build-MsaRelease.ps1`: `-ManifestScope TASK-037`).
  Bản `make-manifest.ps1` của tag cũ không biết `TASK-049` nên `-Scope TASK-049` trên tag cũ dừng ngay với lỗi tham số, không ra hash sai.
- Lệch hash là dừng (nguyên tắc 2). Không "sửa" bằng cách đổi phạm vi cho tới khi khớp: phạm vi phải là phạm vi ghi trong hồ sơ nghiệm thu.
- Mọi phạm vi cũ vẫn có trong `make-manifest.ps1` mới và sinh lại đúng byte các manifest lịch sử (đã kiểm ở TASK-049 trên 8 tag, từ `accept/TASK-025` tới `accept/TASK-033`).

Nếu buộc phải dùng lại một bản checkout: chạy `git clean -xfd` (xóa `bin\`, `obj\` và mọi tệp không theo dõi) và `git status --porcelain` rỗng trước khi build.
Không dùng `git clean` trong thư mục có dữ liệu thật (ví dụ `src\MSA.Analyzer.Web\App_Data` trên máy phát triển).

Sau đó chạy trên máy build (PowerShell), tại thư mục gốc của clone:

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

Ghi chú về quản lý gói (TASK-037, ADR-006 §4.3): phiên bản gói khai báo một nơi trong `Directory.Packages.props`; mỗi project có
`packages.lock.json` đã commit. Lệnh Release (`build`, `test`, `publish` với `-c Release`) khôi phục ở chế độ khóa: lock file lệch với khai báo
thì restore dừng với lỗi NU1004, không tự lấy phiên bản khác. Mỗi lần nâng bản vá nhóm #1 (ADR-006 §4.2; TASK-037: gói EF Core/Sqlite/Pkcs
10.0.16) cập nhật ASP.NET Core Hosting Bundle 10.0.x mới nhất trên máy chủ cùng lúc (security-devops).

Ghi chú về nội dung gói publish (từ DEV-FIX-027A, SP-14):

- **Không còn** `appsettings.Development.json` trong gói publish (csproj đặt `CopyToPublishDirectory=Never`).
  Nếu máy chủ còn tệp này từ lần triển khai cũ, xóa đi.
- **Không còn** tệp `.pdb` trong gói publish Release. Nhật ký lỗi vì vậy không có số dòng; build (`bin\Release`) vẫn giữ `.pdb` để chẩn đoán.
- Gói có `appsettings.Production.json` mặc định an toàn (EF Core `Warning`, `AllowedHosts` chỉ localhost). Cấu hình riêng của máy chủ
  đặt qua biến môi trường (mục 6) để lần cập nhật sau không ghi đè.
- `wwwroot\` trong gói publish có sẵn bản nén `.gz`/`.br` — điều kiện cần cho `MapStaticAssets` (mục 3).
- Từ TASK-032 gói có `web.config` mẫu cho IIS in-process (mục 7.1) và các tệp `Serilog*.dll` (log tệp, mục 6.3).
- Công cụ sao lưu là project riêng `tools\MSA.Backup` (không nằm trong gói web). Publish riêng:
  `dotnet publish .\tools\MSA.Backup -c Release -o .\artifacts\publish\MSA.Backup`.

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

**Từ TASK-032:** tệp tĩnh có trong manifest nhưng thiếu trong webroot (chép sót, xóa nhầm, thiếu biến thể `.gz`/`.br`, chạy Production chưa publish)
trả **HTTP 404** (trang 404 tiếng Việt) thay cho 200 rỗng, và ghi một dòng `Warning` cho mỗi tệp thiếu:
`warn: MSA.Analyzer.Web.Hosting.StaticAssetGuard … Thiếu tệp tĩnh trong webroot của bản triển khai: css/site.css.gz (đường dẫn /css/site.css)`.
Lưu ý: nếu chỉ thiếu bản nén, trình duyệt (luôn xin nén) nhận 404 cho tệp đó dù bản không nén còn — sửa bằng cách chép lại đủ gói publish.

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
- **Từ DEV-FIX-067 (BUG-067):** khi khởi động web hoặc chạy `create-admin`, ứng dụng chỉ tạo **thư mục chứa tệp CSDL**, giải từ chuỗi kết nối, và chỉ khi thư mục đó chưa có.
  - CSDL ở thư mục khác (ví dụ `D:\MSAData`): ứng dụng không tạo hay ghi gì trong thư mục gói, nên gói chỉ cần Read & Execute (mục 7.3). Chuỗi mặc định `App_Data/msa-analyzer.db` vẫn tạo `<content root>\App_Data`.
  - Không tạo được thư mục CSDL (thiếu quyền, hoặc có tệp trùng tên): ứng dụng **dừng, mã thoát 1**. Ứng dụng in một dòng tiếng Việt ra stderr và ghi log Critical (category `MSA.Analyzer.Web.Hosting.Deployment`):
    `Không tạo được thư mục CSDL <thư mục> (…) nên ứng dụng dừng; chưa mở hay tạo tệp CSDL. Tạo sẵn thư mục này và cấp quyền Modify cho tài khoản chạy ứng dụng, hoặc đặt biến môi trường ConnectionStrings__AnalyzerDatabase trỏ tới thư mục dữ liệu có quyền ghi (…)`.
    Trên IIS người dùng thấy lỗi 500.30 của ANCM; xem Event Log hoặc log tệp.
  - Thư mục CSDL **đã có nhưng không ghi được**: vẫn lỗi ở SQLite khi migrate, thông điệp tiếng Anh như trước (ngoài phạm vi BUG-067).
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

Cấu hình riêng của máy chủ **đặt bằng biến môi trường ở cấp App Pool** (`applicationHost.config`), **không** ghi vào `web.config` của site
vì tệp đó bị thay mỗi lần chép gói publish (DEV-FIX-032A, SR-032-06; mục 7.1). Windows Service + Kestrel (phương án C): biến môi trường của dịch vụ.
Biến môi trường ưu tiên hơn tệp JSON và không bị ghi đè khi chép gói publish mới. Ví dụ IIS 10 (chạy PowerShell quyền Administrator, App Pool tên `MSA`):

```powershell
$appcmd = "$env:windir\System32\inetsrv\appcmd.exe"
& $appcmd set config -section:system.applicationHost/applicationPools "/+[name='MSA'].environmentVariables.[name='ASPNETCORE_ENVIRONMENT',value='Production']" /commit:apphost
& $appcmd set config -section:system.applicationHost/applicationPools "/+[name='MSA'].environmentVariables.[name='ConnectionStrings__AnalyzerDatabase',value='Data Source=D:\MSAData\msa-analyzer.db;Default Timeout=30']" /commit:apphost
# … tương tự cho từng biến bên dưới. Sửa giá trị đã có: thay "/+" bằng "/" và chỉ rõ mục: "/[name='MSA'].environmentVariables.[name='AllowedHosts'].value:..."
& $appcmd list config -section:system.applicationHost/applicationPools   # kiểm lại; sau đó recycle App Pool
```

Có thể làm tương tự trong IIS Manager → Configuration Editor → `system.applicationHost/applicationPools` → chọn `MSA` → `environmentVariables`.

```text
ASPNETCORE_ENVIRONMENT            = Production
AllowedHosts                      = msa.nhamay.local;MSA-SRV01;localhost
ConnectionStrings__AnalyzerDatabase = Data Source=D:\MSAData\msa-analyzer.db;Default Timeout=30
Reports__FontPath                 = C:\Windows\Fonts\arial.ttf
DataProtection__KeysPath          = D:\MSAData\keys
Logging__File__Path               = D:\MSALogs\msa-.log
ASPNETCORE_HTTPS_PORT             = 443            (khi có binding HTTPS; IIS/ANCM thường tự đặt)
```

Khóa cấu hình mới của TASK-032 (đều có mặc định; giá trị sai làm ứng dụng **dừng khi khởi động**, thông điệp nêu tên khóa):

| Khóa (biến môi trường) | Mặc định | Ý nghĩa |
|---|---|---|
| `DataProtection__KeysPath` | (không) — khóa trong hồ sơ người dùng | Thư mục khóa Data Protection bền vững (mục 6.2). Production thiếu khóa này → `Warning` khi khởi động. |
| `DataProtection__ProtectKeysWithDpapi` | `true` | Trên Windows mã hóa khóa bằng DPAPI khi lưu. Chỉ đặt `false` khi có lý do (ví dụ đổi tài khoản dịch vụ). |
| `Logging__File__Path` | (không) — không ghi tệp | Mẫu tên tệp log Serilog, ví dụ `D:\MSALogs\msa-.log` → `msa-20261221.log`, `msa-20261221_001.log`… (mục 6.3). Production thiếu khóa này → `Warning`. |
| `Logging__File__FileSizeLimitBytes` | `52428800` (50 MB) | Vượt kích thước thì sang tệp mới trong ngày. |
| `Logging__File__RetainedDays` | `90` (PO-T5) | Tệp log cũ hơn số ngày này bị xóa khi mở tệp mới. |
| `Hsts__MaxAgeDays` | `1` | `max-age` của HSTS. Sau 2 tuần HTTPS ổn định nâng lên `365` (ADR-004 §4.3). |
| `Cookies__SecurePolicy` | `SameAsRequest` | Cookie antiforgery/TempData có `Secure` khi yêu cầu qua HTTPS. `Always`: luôn `Secure` — **chỉ đặt khi mọi truy cập đều qua HTTPS**; yêu cầu HTTP tới trang có form sẽ lỗi 500 (framework từ chối phát cookie không Secure). |
| `ASPNETCORE_HTTPS_PORT` (hoặc `https_port`) | tự dò từ địa chỉ HTTPS của Kestrel; IIS: ANCM đặt | Cổng dùng khi chuyển HTTP → HTTPS. Đặt rõ để hết cảnh báo "Failed to determine the https port". |

- `Cookies__SecurePolicy=Always` (ADR-004 §4.3, DEV-FIX-032A SR-032-08): khi site **chỉ** dùng HTTPS 443, sau khi đã xác nhận
  `http://<tên DNS>/Studies` chuyển sang `https://…` (307) và trang có form mở được qua HTTPS, đặt biến này ở cấp App Pool rồi recycle.
  Kiểm: DevTools → Application → Cookies: cookie antiforgery có `Secure`. Nếu còn binding HTTP phục vụ trực tiếp (không chuyển hướng) thì giữ `SameAsRequest`.
- `AllowedHosts` (SP-10): danh sách tên máy chủ cách nhau bằng `;`, không ghi cổng (ngoại lệ duy nhất: mục `tên:cổng` ghi **thêm** khi tem QR dùng cổng khác 443, mục 6.6)
  và **không có khoảng trắng** quanh `;`: `a.local; b.local` làm mọi yêu cầu tới `b.local` nhận 400, vì bộ lọc Host không cắt khoảng trắng. Mặc định chỉ chấp nhận `localhost`, `127.0.0.1`, `[::1]`:
  **người dùng truy cập bằng tên máy chủ hoặc IP LAN sẽ nhận HTTP 400 cho tới khi đặt biến `AllowedHosts`.** Ghi đủ mọi tên DNS/IP
  mà trình duyệt dùng để mở ứng dụng; không dùng `*` ở Production. Kiểm tra: `curl -H "Host: evil.example" http://<máy chủ>/Studies` phải trả 400.
  Từ TASK-039 (mục 3): Host lạ trả 400 với trang tĩnh tiếng Việt "Địa chỉ truy cập không hợp lệ" ("Máy chủ không phục vụ tên miền hoặc địa chỉ này.
  Hãy mở ứng dụng bằng địa chỉ do bộ phận IT cung cấp."), `Cache-Control: no-store` và đủ header của mục 8.1; trang không hiện lại Host đã gửi,
  không tải CSS/JS. Người dùng thấy trang này nghĩa là địa chỉ họ mở chưa có trong `AllowedHosts`. Quy tắc so khớp không đổi.
- Nhật ký (SP-09): mức `Microsoft.EntityFrameworkCore.Database.Command` là `Warning` trong gói, nên không còn ghi mọi câu SQL
  (đo trước khi sửa: 203 MB nhật ký console trong khoảng 20 phút, 535.696 câu lệnh). Môi trường Development vẫn ghi SQL để chẩn đoán.
  Từ TASK-032 có log tệp Serilog xoay vòng (mục 6.3). `stdoutLogEnabled` của IIS chỉ bật tạm khi chẩn đoán lỗi khởi động (nhớ tắt và dọn tệp).
- Giới hạn yêu cầu và log từ chối (DEV-FIX-027B, BUG-014/BUG-016):
  - Trang Worksheet GR&R và Nhập AR&R: mỗi lần gửi tối đa 8 MiB (tệp GR&R ≤ 2 MB, AR&R ≤ 5 MiB, báo lỗi trên trang).
    Yêu cầu khai báo 8 MiB – 30.000.000 B được ứng dụng đọc bỏ (tối đa 30 giây) rồi trả trang 413 tiếng Việt; lớn hơn 30.000.000 B
    trả 413 ngay và máy khách có thể thấy lỗi kết nối (trần cứng). Worksheet GR&R tối đa 10.032 trường form (400 khi vượt).
  - Mỗi lần từ chối vì vượt giới hạn ghi một dòng `warn` của `MSA.Analyzer.Web.Hosting.RequestLimitLogger[2701]` dạng
    `Tu choi yeu cau vuot gioi han may chu: LimitKind=... Limit=... Method=... Path=... Handler=... ContentLength=... StudyId=... StatusCode=...`,
    không chứa nội dung form. Tối đa 30 dòng mỗi 60 giây; số dòng bị bỏ qua được báo ở `SuppressedSinceLast` của dòng kế tiếp.
  - IIS: giới hạn `requestFiltering/requestLimits@maxAllowedContentLength` mặc định là 30.000.000 B, bằng trần cứng ở trên; nếu
    hạ thấp hơn 8 MiB, IIS sẽ từ chối trước ứng dụng (trang lỗi IIS, không có trang tiếng Việt). Yêu cầu lớn hơn 30.000.000 B bị IIS chặn trước
    ứng dụng, trả trang lỗi **413.1** "Request Entity Too Large". Kết quả đo trên IIS Express 10 in-process ở TASK-033 (F-033-06; ADR-004 §4.2, §9 mục 4; mục 10a). Chưa kiểm trên IIS thật.
- Nếu vẫn muốn dùng tệp `appsettings.Production.json` riêng trên máy chủ, phải giữ lại các khóa `Logging` và `AllowedHosts` ở trên,
  và nhớ tệp này bị thay khi chép gói publish mới.
- Data Protection (cookie antiforgery, TempData): xem mục 6.2 — đặt `DataProtection__KeysPath` để khóa không mất khi recycle/khởi động lại.

### 6.1 Ghi đồng thời: phân tích, cổng ghi và thời gian chờ SQLite (TASK-031, DEV-FIX-031A, ADR-003 §4.1–4.5)

Mọi khóa dưới đây đều có mặc định; chỉ đặt khi cần đổi. Giá trị sai (không phải số nguyên dương, `Enabled` không phải `true`/`false`)
làm ứng dụng **dừng khi khởi động**, thông báo nêu tên khóa — xem nhật ký khởi động.

| Khóa (biến môi trường) | Mặc định | Ý nghĩa |
|---|---|---|
| `Default Timeout=30` trong `ConnectionStrings__AnalyzerDatabase` | 30 s (đã có trong `appsettings.json` của gói) | Thời gian `Microsoft.Data.Sqlite` thử lại khi khóa ghi bị tác nhân **ngoài** cổng giữ (tiến trình thứ hai, công cụ sao lưu/checkpoint bên ngoài). Đặt chuỗi kết nối riêng cho máy chủ thì phải ghi lại `;Default Timeout=30`. Không đặt `PRAGMA busy_timeout`. |
| `Analysis__MaxConcurrent` | `max(2, số nhân CPU / 2)` | Số phân tích được tính đồng thời. Phân tích vượt mức xếp hàng. |
| `Analysis__QueueTimeoutSeconds` | `120` | Chờ chỗ tính tối đa; quá thì báo bận, không tạo run. Độc lập với thời gian chờ cổng ghi. |
| `Database__WriteGate__Enabled` | `true` | Cổng ghi FIFO trong tiến trình. `false` = công tắc rollback: trở lại hành vi TASK-031 (chỉ thử lại của SQLite), không đổi dữ liệu hay lược đồ. Khởi động lại ứng dụng để có hiệu lực. Từ TASK-040 công tắc này **không** ảnh hưởng tệp dấu vết `.instance` (vẫn ghi). |
| `Database__WriteGate__TimeoutSeconds` | `15` | Chờ cổng ghi tối đa. Quá thì không ghi gì; người dùng nhận thông điệp bận (dưới), phát hành báo cáo trả HTTP 503 như TASK-026. |
| `Database__WriteGate__HoldWarningMilliseconds` | `1000` | Một giao dịch giữ cổng lâu hơn mức này → log `Warning` "Giữ cổng ghi … ms" kèm tên thao tác. |
| `Database__WriteGate__Guard` | theo môi trường: Production ghi log `Error`; Development/Testing ném lỗi | Bộ canh lệnh ghi ngoài cổng. Ở Production **không đặt** (giữ chế độ log, không chặn). |

Thông điệp bận mới (người dùng thấy trên trang, dữ liệu vừa nhập vẫn còn trên form):
"Hệ thống đang bận ghi dữ liệu của người dùng khác. Dữ liệu bạn nhập chưa được lưu. Hãy thử lại sau ít giây."
Yêu cầu bận không được trang nào xử lý trả **HTTP 503** kèm `Retry-After: 5` (không trả 500).

**Giả định một tiến trình (bắt buộc):** cổng là đối tượng trong bộ nhớ, chỉ đúng khi **đúng một tiến trình** ứng dụng ghi một tệp SQLite:
IIS in-process, Application Pool **Maximum Worker Processes = 1**, **Disable Overlapped Recycle = True**; Docker chỉ một replica (ADR-004).
Vi phạm thì dữ liệu vẫn đúng (khóa SQLite, kiểm token, chỉ mục duy nhất) nhưng đuôi trễ ghi quay lại như trước TASK-031.

Các cảnh báo vận hành (logger `MSA.Analyzer.Infrastructure.Data.SqliteWriteGate`, mức `Warning`), nên đưa vào giám sát (ADR-004):

1. "Khóa ghi SQLite đang bị giữ bởi tác nhân ngoài cổng ghi (tiến trình khác, công cụ bên ngoài hoặc đường ghi lách cổng)" — sau khi có cổng,
   `BEGIN IMMEDIATE` còn chờ > 200 ms. Thường do công cụ sao lưu/checkpoint chạy trong giờ làm việc hoặc tiến trình thứ hai.
2. "Phát hiện nhiều tiến trình cùng dùng CSDL" — khi khởi động (và mỗi 30 s) ứng dụng ghi tệp dấu vết `<tên CSDL>.instance` cạnh tệp `.db`
   (PID, thời điểm khởi động, tên máy); thấy dấu vết của PID khác còn sống, cập nhật trong 60 s gần nhất thì cảnh báo. **Chỉ cảnh báo, không chặn khởi động**
   (overlapped recycle vài giây vẫn chạy). Tệp `.instance` không phải dữ liệu nghiệp vụ: không cần sao lưu, xóa được khi ứng dụng đã dừng.
   Từ TASK-040 (ADR-003 §4.5.10): tệp được ghi **bất kể** `Database__WriteGate__Enabled` (kể cả khi tắt cổng ghi), vì `MSA.Backup restore` dựa vào nó
   để từ chối khôi phục khi ứng dụng còn chạy ([backup-restore.md](backup-restore.md) §5). Tiến trình kia chạy bằng tài khoản khác (không đọc được thông
   tin tiến trình) được coi là còn sống → vẫn cảnh báo; nghi cảnh báo thừa thì kiểm `tasklist /fi "PID eq <pid>"` với PID trong thông điệp.
3. "Không ghi được tệp dấu vết tiến trình <đường dẫn>: MSA.Backup restore sẽ không nhận biết được ứng dụng đang chạy khi nhàn rỗi; cảnh báo nhiều
   tiến trình không hoạt động…" (TASK-040, L4) — tài khoản App Pool không ghi được tệp `.instance` cạnh tệp `.db` (quyền NTFS §7.3, antivirus, thư mục
   chỉ đọc). Ghi ngay khi khởi động, lặp tối đa 1 lần mỗi 10 phút; **không chặn khởi động**. Khi có dòng này, sửa quyền rồi khởi động lại; trong lúc đó
   phải tự bảo đảm đã dừng ứng dụng trước khi khôi phục.

Ngoài ra: "Hết thời gian chờ cổng ghi" (Warning, mỗi lần một yêu cầu bận) và lỗi bộ canh "Lệnh ghi chạy ngoài cổng ghi" (Error, lỗi lập trình — báo `developer`).
Lặp lại thường xuyên → điều kiện kích hoạt xem xét chuyển CSDL (ADR-003 §4.3).
Từ TASK-032 (BUG-038), cảnh báo "Hết thời gian chờ cổng ghi" nêu đúng thao tác đang giữ cổng, ví dụ
`… cổng đang được giữ 18872 ms bởi GrrWorksheetService.SaveAsync. Không ghi gì.` (trước đây luôn "(không rõ)").

**Khuyến cáo: không ghi trực tiếp vào CSDL bằng công cụ ngoài khi ứng dụng đang chạy** (DB Browser for SQLite, `sqlite3.exe`, script, Excel/ODBC…).
Cổng ghi chỉ xếp hàng các lệnh ghi **của ứng dụng**; công cụ ngoài giữ khóa ghi SQLite thì mọi thao tác lưu của người dùng phải chờ
(tới `Default Timeout` 30 s rồi báo bận), log Warning "tác nhân ngoài cổng ghi", và sửa tay có thể làm sai token đồng thời.
Các bảng chỉ thêm có trigger chặn ở CSDL (lệnh bị từ chối với thông điệp tiếng Việt): `AuditEvents`, `ReportRecords`/`ReportRecordContents`,
và từ TASK-041 hai bảng run `GrrAnalysisRuns`/`ArrAnalysisRuns` (chặn `UPDATE`, `DELETE`, `REPLACE`/`INSERT OR REPLACE`/UPSERT trùng khóa).
`AnalysisStudies` có trigger chặn chèn đè (`REPLACE` cùng Id từng xóa dây chuyền run và dữ liệu đo) và, từ TASK-042, trigger chặn
`UPDATE` đổi `Id`/rowid, chặn đổi `Code` sang mã của Study khác (kể cả khác hoa/thường; `UPDATE OR REPLACE` từng xóa Study kia cùng cấu hình
và dữ liệu đo) và **chặn `DELETE` Study** ở mọi cấu hình `foreign_keys` ("Nghiên cứu không được xóa; hãy dùng Lưu trữ trong ứng dụng.").
Sửa Study bằng `UPDATE` thường (đổi tên, mô tả, mã sang mã chưa dùng, lưu trữ) không bị chặn. Không có quy trình xóa Study: dữ liệu thử,
Study nhập nhầm thì **Lưu trữ** trong ứng dụng (lưu trữ mềm). Bảng con (`StudyConfigurations`, `GrrObservations`, `ArrAssessments`,
`ArrReferences`) không có trigger vì ứng dụng xóa/ghi lại các dòng này khi lưu bảng dữ liệu. Trigger không chống được người có quyền ghi tệp
(`DROP TRIGGER`): quyền NTFS ở mục 7.3. Cần sửa dữ liệu thì dừng ứng dụng, sao lưu trước
([backup-restore.md](backup-restore.md)), sửa trên bản sao đã kiểm, rồi khôi phục. Chỉ hai thao tác ngoài được phép khi ứng dụng chạy:
sao lưu trực tuyến bằng `tools\MSA.Backup` (chỉ đọc) và `--checkpoint` sau bản sao đêm (ADR-004 §4.7). Đọc chỉ-đọc để báo cáo thì mở
`Mode=ReadOnly` và không giữ giao dịch đọc lâu (chặn checkpoint, WAL lớn dần).

### 6.2 Khóa Data Protection bền vững (TASK-032, SP-15, ADR-004 §4.4)

- Ứng dụng luôn dùng tên ứng dụng cố định `MSA.Analyzer` (đổi thư mục phát hành không làm mất hiệu lực khóa). Lần đầu triển khai bản TASK-032,
  form đang mở từ bản cũ phải tải lại một lần.
- Đặt `DataProtection__KeysPath=D:\MSAData\keys`. Thư mục được tạo nếu chưa có; NTFS chỉ cấp Modify cho `IIS AppPool\MSA` và Administrators.
  Trên Windows khóa được mã hóa DPAPI (theo máy/tài khoản) → **không khôi phục được trên máy khác và không cần sao lưu thư mục khóa**;
  mất khóa chỉ làm người dùng phải gửi lại form (sau ADR-002: đăng nhập lại).
- Kiểm chứng trên máy phát triển (Kestrel, test `FormOpenedBeforeRestart_…`): mở Worksheet → khởi động lại ứng dụng cùng thư mục khóa → lưu thành công;
  thư mục khóa khác → 400. **NOT VERIFIED:** recycle App Pool thật, DPAPI dưới ApplicationPoolIdentity (TASK-033).
- **Bắt buộc `Load User Profile = True`** cho App Pool (mục 7.2, SR-032-02): DPAPI theo tài khoản cần hồ sơ người dùng của `IIS AppPool\MSA`.
  Để `False` thì tạo/giải mã khóa có thể lỗi → mọi POST có antiforgery bị từ chối (ứng dụng gần như không nhận dữ liệu).
- Quyền thư mục khóa: lệnh `icacls` ở mục 7.3 (ứng dụng tự tạo thư mục với ACL **kế thừa**, không tự siết quyền).

### 6.3 Log tệp Serilog (TASK-032, ADR-004 §4.5 bước 2, PO-T4, PO-T5)

- Gói: `Serilog.AspNetCore` 10.0.0, `Serilog.Sinks.File` 7.0.0 (Apache-2.0). Serilog là **thêm** một đích log: console (BUG-019) và
  Windows Event Log (mức Warning trở lên) giữ nguyên; mức log vẫn theo `Logging:LogLevel` (Production: `Microsoft.AspNetCore`, EF Core = Warning).
- Đặt `Logging__File__Path=D:\MSALogs\msa-.log`. Tệp UTF-8 **không BOM**, mỗi ngày một tệp `msa-yyyyMMdd.log`, vượt 50 MB thì `msa-yyyyMMdd_001.log`…;
  tệp cũ hơn 90 ngày bị xóa khi mở tệp mới (không giới hạn số tệp — giám sát dung lượng ổ theo ADR-004 §4.6).
- Định dạng dòng: `2026-12-21 03:12:45.123Z [WRN] <category> { Id: 2701, Name: "…" } CorrelationId=00-<trace>-<span>-00 <nội dung>`.
  `CorrelationId` trùng "Mã yêu cầu" trên trang lỗi; dùng để tìm log của một lỗi người dùng báo. Thời điểm là UTC.
- **Tên tệp theo ngày giờ địa phương của máy chủ, còn dấu thời gian trong dòng là UTC** (SR-032-12). Ví dụ máy chủ UTC+7: tệp `msa-20261221.log`
  chứa các dòng từ `2026-12-20 17:00Z` tới `2026-12-21 16:59Z`. Tìm sự cố lúc 06:30 sáng 21/12 giờ Việt Nam → mở `msa-20261221.log`, tìm `2026-12-20 23:30`.
- **Không giới hạn tổng dung lượng log** (SR-032-11): chỉ xóa theo tuổi (90 ngày) và tách tệp theo 50 MB, không giới hạn số tệp. Giám sát dung lượng
  ổ chứa `D:\MSALogs` (cảnh báo khi còn < 20%, ADR-004 §4.6).
- Chống chèn dòng log giả (DEV-FIX-032A, SR-032-03, CWE-117): mỗi sự kiện là **một** dòng bắt đầu bằng dấu thời gian; ký tự xuống dòng/điều khiển
  trong giá trị (ví dụ mã Study người dùng gõ) được ghi dạng `\r`, `\n`, `\uXXXX`. Ngoại lệ ghi ở các dòng sau, **thụt 4 dấu cách**. Công cụ đọc log
  coi dòng thụt đầu là phần tiếp của sự kiện phía trên.
- Ứng dụng không ghi giá trị đo, nội dung tệp, cookie hay token antiforgery (đã kiểm bằng test). Thư mục log chỉ cấp Modify cho App Pool (mục 7.3).

### 6.4 `/healthz` (TASK-032, ADR-004 §4.6)

- `GET`/`HEAD /healthz`, ẩn danh, trả `200 Healthy` hoặc `503 Unhealthy`, không lộ chi tiết, không lưu đệm. Phương thức khác: 405.
- Kiểm: mở được tệp CSDL hiện có ở chế độ chỉ đọc (không tạo tệp mới) và đọc lược đồ; thư mục log ghi được (nếu có `Logging__File__Path`).
- `AllowedHosts` và chuyển hướng HTTPS vẫn áp dụng: công cụ giám sát gọi `https://<tên DNS>/healthz` (Host đúng), mỗi phút.
  Từ DEV-FIX-067 (BUG-068, mục 8.3), yêu cầu có `Host:` rỗng hoặc HTTP/1.0 không có `Host` nhận **400**. Vì vậy giám sát, healthcheck của bộ cân bằng tải
  và script kiểm phải gửi `Host` là một tên có trong `AllowedHosts` và dùng HTTP/1.1. Gọi theo IP thì dùng `curl.exe --resolve <tên DNS>:443:<IP>`
  với URL theo tên, hoặc thêm IP đó vào `AllowedHosts`.
- Đã kiểm trên máy phát triển: 200 khi bình thường; 503 khi khóa quyền ghi thư mục log hoặc quyền đọc tệp CSDL, về 200 khi gỡ. **NOT VERIFIED:** trên staging (TASK-033).

### 6.5 Đăng nhập, nhật ký kiểm toán và lần chạy đầu bản có đăng nhập (TASK-034, TASK-035; ADR-002)

Từ `accept/TASK-034` mọi trang (trừ trang đăng nhập, `/healthz`, tệp tĩnh và trang lỗi) cần đăng nhập. Tài khoản là Identity cục bộ, lưu trong cùng tệp CSDL.
**CSDL mới hoặc CSDL nâng cấp từ bản cũ chưa có tài khoản nào: không ai đăng nhập được cho tới khi chạy `create-admin`.**

#### 6.5.1 Migration tự áp ở lần chạy đầu

Ứng dụng gọi `Database.MigrateAsync()` khi khởi động, **trước** khi nhận yêu cầu. Lệnh `create-admin` cũng làm bước này trước khi tạo tài khoản. Từ CSDL của bản trước TASK-034, lần chạy đầu áp theo thứ tự:

| Migration | Từ | Nội dung (chỉ bổ sung) |
|---|---|---|
| `20261221122641_AddIdentityAuthentication` | TASK-034 | Bảng Identity (người dùng, vai trò, claim…) |
| `20261224233123_AddAuditTrail` | TASK-035 | Bảng `AuditEvents` + trigger chặn UPDATE/DELETE; cột nullable `CreatedByUserId`/`UpdatedByUserId` (Study), `ExecutedByUserId` (run); ghi một sự kiện mốc `System.AuthEnabled` |
| `20261225103000_AuditEventsInsertGuard` | DEV-FIX-035A | Trigger chặn `REPLACE`/`INSERT OR REPLACE` ghi đè `AuditEvents` |
| `20261225150000_ReportVersionInsertGuard` | DEV-FIX-053 | Trigger chặn `REPLACE` ghi đè/xóa bản ghi và nội dung báo cáo đã phát hành |
| `20261225170000_AddAnalysisDataToken` | TASK-039 | Hai cột nullable `AnalysisDataToken`, `AnalysisDataTokenBase` trên `AnalysisStudies` (chỉ `ADD COLUMN`; dòng cũ để null, token hiệu lực = `ConcurrencyToken`). Không chỉ mục, không `UPDATE` dữ liệu, không đổi trigger |
| `20261226090000_AnalysisRunAppendOnlyGuard` | TASK-041 | Trigger chỉ thêm cho `GrrAnalysisRuns`/`ArrAnalysisRuns` (chặn UPDATE, DELETE, chèn trùng khóa); trigger chống chèn đè `AnalysisStudies` (trùng Id/rowid, trùng mã của Study khác); dựng lại `TR_AuditEvents_NoReplace` với điều kiện rowid `<> -1`. Không đổi bảng, cột, chỉ mục, dữ liệu |
| `20261226150000_AnalysisStudyDeleteAndKeyGuard` | TASK-042 | Ba trigger trên `AnalysisStudies`: `TR_AnalysisStudies_NoKeyChange` (chặn `UPDATE` đổi `Id`/rowid), `TR_AnalysisStudies_NoCodeClash` (chặn đổi `Code` sang mã của Study khác, thông điệp như chỉ mục UNIQUE), `TR_AnalysisStudies_NoDelete` (chặn `DELETE`). Không đổi bảng, cột, chỉ mục, khóa ngoại, dữ liệu. Sau migrate CSDL có đúng 20 trigger |

- **Bắt buộc** sao lưu `predeploy` ngay trước lần chạy đầu ([backup-restore.md](backup-restore.md); ADR-004 §4.8 bước 2). Migration không xóa hay sửa dữ liệu cũ, nhưng không có đường lùi bằng `Down` trên Production.
- Dữ liệu cũ có người thực hiện null, hiển thị "Không xác định (trước khi có đăng nhập)" (ADR-002 §4.6). Không backfill.
- Rollback (ADR-004 §4.8): bản cũ chạy được trên CSDL đã migrate vì các bảng/cột mới không bắt buộc. Nhưng **bản trước TASK-034 không có đăng nhập**: rollback về đó là mở ứng dụng cho mọi người trong mạng. Chỉ làm khi đã giới hạn mạng (mục 9), và ghi biên bản.
- Lỗi migration thì ứng dụng dừng khi khởi động (log khởi động/Event Log). Khi đó khôi phục bản `predeploy`, không sửa tay CSDL.
- **Chế độ WAL (DEV-FIX-067, BUG-071):** ngay sau migrate, ứng dụng web và `create-admin` đọc `PRAGMA journal_mode`.
  - CSDL ở chế độ khác (ví dụ `delete`, khi tạo bằng `VACUUM INTO` hoặc chép từ công cụ khác) được chuyển sang WAL. Ứng dụng ghi một dòng log Information: `CSDL <tệp> đang ở chế độ journal 'delete'; đã chuyển sang WAL (ADR-003). Dữ liệu không đổi.`
  - Đã là WAL thì không ghi gì.
  - Không chuyển được (tệp chỉ đọc, tiến trình khác giữ khóa): log Warning, **không chặn** khởi động.
  - `recompute-study-status` không đổi chế độ journal, vì chế độ xem trước không ghi gì.
  - `create-admin` chạy trên CSDL chưa ở WAL in thêm một dòng `info: …SqliteJournalMode[0]` ra stdout (QS-067-3, thông tin).

#### 6.5.2 Tạo tài khoản Quản trị đầu tiên: `create-admin`

Lệnh một lần, chạy trên máy chủ bằng chính gói đã publish. Nguồn: `src\MSA.Analyzer.Web\Hosting\AdminCommand.cs`.

```text
dotnet MSA.Analyzer.Web.dll create-admin --username <tên> [--display-name "<tên hiển thị>"]
```

- Không có `--display-name` thì tên hiển thị là "Quản trị hệ thống". Tham số lạ → mã 2.
- **Thứ tự tham số** (DEV-FIX-039A, BUG-054): tên lệnh `create-admin` phải là **đối số đầu tiên**; sau đó các tham số đặt theo thứ tự tùy ý.
  Mỗi tham số có giá trị viết `--tên "giá trị"` hoặc `--tên="giá trị"`. Lệnh **từ chối, mã 2, không mở hay tạo tệp CSDL nào** khi: tham số thiếu giá trị
  hoặc giá trị kế tiếp bắt đầu bằng `--` (ví dụ `--username --ConnectionStrings:AnalyzerDatabase "…"`), giá trị chuỗi kết nối trống,
  tham số lặp lại, đối số không có tiền tố `--`, hoặc tên lệnh không đứng đầu (ví dụ `--environment Production create-admin …`).
- **Dòng đầu tiên** lệnh in là tệp CSDL thật sẽ ghi, kèm nguồn: `CSDL: D:\MSAData\msa-analyzer.db (theo --ConnectionStrings:AnalyzerDatabase trên dòng lệnh)`
  hoặc `(theo cấu hình: biến môi trường ConnectionStrings__AnalyzerDatabase hoặc appsettings*.json; dòng lệnh không chỉ định)`.
  Câu kết quả cũng nêu tệp: "Đã tạo tài khoản Quản trị 'quantri' trong CSDL D:\MSAData\msa-analyzer.db (…)". **Đối chiếu đường dẫn này với CSDL định dùng**
  trước khi làm tiếp; sai thì nhờ Quản trị khác vô hiệu hóa tài khoản vừa tạo trên CSDL đó.
- **Cấu hình:** biến môi trường của App Pool **không** có trong cửa sổ PowerShell của quản trị. Phải truyền lại môi trường và chuỗi kết nối. Nếu không, lệnh dùng CSDL mặc định `App_Data\msa-analyzer.db` cạnh gói:
  - quản trị chạy lệnh có quyền ghi gói (Administrators): lệnh tạo và ghi CSDL mặc định trong gói;
  - tài khoản chỉ có Read & Execute trên gói: từ DEV-FIX-067 lệnh dừng với mã 1 và câu `Không tạo được thư mục CSDL …\App_Data …` (mục 4). Gặp câu này thì kiểm lại `--ConnectionStrings:AnalyzerDatabase`.
  Lệnh chấp nhận tham số cấu hình host dạng `--Khóa "giá trị"` hoặc `--Khóa="giá trị"`, **chỉ với các khóa trong danh sách trắng** dưới đây (DEV-FIX-055, BUG-055):

  | Nhóm | Khóa được chấp nhận (không phân biệt hoa thường) |
  |---|---|
  | Chuỗi kết nối | `--ConnectionStrings:AnalyzerDatabase` (khóa chuỗi kết nối **duy nhất** ứng dụng dùng) |
  | Host .NET | `--environment`, `--contentRoot`, `--urls`, `--webroot`, `--applicationName` (chỉ nhận đúng `MSA.Analyzer.Web`) |
  | Cổng ghi (mục 6.1) | `--Database:WriteGate:Enabled`, `--Database:WriteGate:TimeoutSeconds`, `--Database:WriteGate:HoldWarningMilliseconds`, `--Database:WriteGate:Guard` |
  | Data Protection (mục 6.2) | `--DataProtection:KeysPath`, `--DataProtection:ProtectKeysWithDpapi` |
  | Log (mục 6.3) | `--Logging:File:Path`, `--Logging:File:FileSizeLimitBytes`, `--Logging:File:RetainedDays`, `--Logging:LogLevel:<hạng mục>` (ví dụ `--Logging:LogLevel:Default`) |

  - Khóa **ngoài danh sách** → mã 2, **không mở, tạo hay ghi tệp nào**; thông điệp nêu khóa sai, khóa đúng (khi đoán được) và toàn bộ danh sách. Ví dụ:
    `--ConnectionString:AnalyzerDatabase` (thiếu `s`), `--ConnectionStrings:AnalyzerDB`, `"--ConnectionStrings:AnalyzerDatabase "` (khoảng trắng cuối khi chép lệnh),
    `--ConnectionStrings__AnalyzerDatabase` (dạng biến môi trường), khóa có đoạn rỗng (`--Database::Enabled`). Trước DEV-FIX-055 các khóa gõ sai này bị bỏ qua im lặng
    và lệnh ghi vào CSDL theo cấu hình môi trường.
  - **Môi trường** (DEV-FIX-057, BUG-057): chỉ `--environment <tên>` đổi môi trường của lệnh. `--ASPNETCORE_ENVIRONMENT` và `--DOTNET_ENVIRONMENT` trên dòng lệnh
    **không** có hiệu lực (.NET chỉ đọc hai tên này từ biến môi trường), nên bị từ chối: mã 2, không mở hay ghi tệp nào, thông điệp gợi ý dùng `--environment`
    hoặc đặt biến môi trường `ASPNETCORE_ENVIRONMENT` trước khi chạy. Trước DEV-FIX-057 hai khóa này được nhận im lặng và lệnh chạy theo môi trường cũ.
  - `--urls`, `--webroot` được nhận nhưng không có tác dụng với lệnh (lệnh không mở cổng, không phục vụ tệp). `--applicationName` khác `MSA.Analyzer.Web` → mã 2
    (trước DEV-FIX-057: ngoại lệ chưa bắt, BUG-059); lệnh không cần khóa này.
  - **Giá trị cấu hình sai** (DEV-FIX-057, BUG-059), từ dòng lệnh hoặc biến môi trường, ví dụ `--Database:WriteGate:Enabled abc`, `--Database:WriteGate:TimeoutSeconds 0`,
    `--Logging:File:FileSizeLimitBytes -1`, `--DataProtection:ProtectKeysWithDpapi abc`, `--contentRoot` trỏ tới thư mục không tồn tại → mã 2, **một dòng** trên stderr:
    `Không đọc được cấu hình cho lệnh <lệnh>: Cấu hình '<khóa>' = '…' không hợp lệ: <quy tắc>. Sửa khóa hoặc giá trị (…) rồi chạy lại. Chưa mở hay tạo tệp CSDL.`
    Không in stack trace, không tạo hay mở tệp CSDL. Nếu `DataProtection:KeysPath` có giá trị thì thư mục khóa có thể đã được tạo trước khi gặp giá trị sai ở khóa khác.
    Khởi động ứng dụng web với giá trị sai **không đổi**: vẫn dừng ngay khi khởi động, thông điệp nêu tên khóa (TASK-032).
  - **Thông điệp lỗi không in giá trị** (DEV-FIX-057, BUG-058; ADR-004 §4.7 mục 4): thông điệp lỗi dòng lệnh chỉ nêu tên tham số hoặc khóa (phần trước `=`), không in
    giá trị (mật khẩu, chuỗi kết nối). Đối số không có tiền tố `--` được nêu theo vị trí và độ dài, ví dụ
    `Tham số không hợp lệ: đối số thứ 6 không có tiền tố -- (17 ký tự, không in nội dung vì có thể là mật khẩu).`; đối số dạng `tên=giá trị` thì chỉ in `tên=…`.
    Từ DEV-FIX-067 (BUG-060, QS-14), giá trị được che **theo vị trí** (ADR-004 §4.7 mục 8–11, 14):
    - **Câu chính** do ứng dụng sinh: giá trị luôn hiện thành `'khóa' = '…'` hoặc `'khóa' (…)`. Tên khóa và câu quy tắc giữ nguyên, không bao giờ bị che một phần.
    - **Phần chi tiết .NET** (`(Chi tiết: <Kiểu>: …)`, sau câu chính), che theo thứ tự:
      1. Mọi đoạn trong nháy đơn thành `'…'`, trừ tên khóa được chấp nhận của lệnh, đường dẫn khóa đứng sau `at` và tên kiểu `System.*`.
         Ba loại này cũng bị che khi chứa mật khẩu đã biết hoặc dính liền phần khác của một giá trị (DEV-FIX-076).
      2. Ngoài nháy, các giá trị đã biết bị thay: giá trị trên dòng lệnh, giá trị biến môi trường của các khóa được chấp nhận, đường dẫn đầy đủ đã chuẩn hóa, `MSA_ADMIN_PASSWORD`, mật khẩu trong chuỗi kết nối.
      3. `Password=`/`Pwd=` luôn bị che.
    - **Thư mục hoặc tệp không có** (`DirectoryNotFoundException`, lỗi nạp tệp cấu hình): chỉ in `(Chi tiết: DirectoryNotFoundException: không in đường dẫn)` hoặc
      `(Chi tiết: FileNotFoundException: không in tên tệp)`. Câu chính đã nêu khóa cần kiểm.

    Vì vậy phần chi tiết thường **không còn** đường dẫn hay giá trị. Khi chẩn đoán, đối chiếu theo tên khóa trong câu chính. Phần chi tiết không bao giờ chứa mật khẩu.

    Quy tắc che áp cho cả lỗi mã 2 (cấu hình) và lỗi mã 1 (không lường trước) của `create-admin` và `recompute-study-status` (DEV-FIX-073, DEV-FIX-076).
    Văn bản lỗi SQLite trong nháy cũng bị che, chỉ còn mã số, ví dụ `SQLite Error 26: '…'`. Tra mã ở phần "Mã thoát" bên dưới.

    **Log EF Core** (DEV-FIX-076): hai lệnh này không in log `Microsoft.EntityFrameworkCore` ra console. Log khác của ứng dụng vẫn ra stdout.
    Log tệp (nếu cấu hình) và Windows Event Log vẫn nhận lỗi EF Core, **không qua bộ che**: xem lại nội dung trước khi gửi ra ngoài bộ phận IT.

    Ứng dụng **không** nhận mật khẩu trên dòng lệnh (`--password` → mã 2).
  - Khóa ứng dụng khác (`Authentication:*`, `RateLimiting:*`, `Kestrel:*`, `Reports:*`, `Hsts:*`, `Cookies:*`, `AllowedHosts`…) không ảnh hưởng tới lệnh nên không được nhận trên dòng lệnh của lệnh;
    nếu cần thì đặt qua biến môi trường.
  - **Ranh giới:** danh sách trắng chỉ áp cho lệnh một lần (`create-admin`, `recompute-study-status`). Khởi động ứng dụng web bình thường (không có tên lệnh) vẫn nhận mọi khóa cấu hình như trước.
  - **Giá trị tham số của lệnh được kiểm trước khi mở CSDL** (DEV-FIX-055, BUG-056): `--username` trống hoặc toàn khoảng trắng (`--username ""`, `--username=`),
    dài quá 50 ký tự, có ký tự ngoài chữ cái không dấu, chữ số và `- . _ @`; `--display-name` dài quá 100 ký tự → mã 2, không tạo hay áp migration tệp CSDL nào.
    `--display-name` trống thì dùng tên mặc định. Tên đăng nhập đã tồn tại chỉ kiểm được sau khi mở CSDL (mã 2, không tạo tài khoản).
  - **Mật khẩu được kiểm trước khi mở CSDL** (DEV-FIX-057, QS-10): sau khi in dòng `CSDL:` và lấy mật khẩu (biến môi trường, stdin hoặc hỏi trên console), lệnh kiểm
    mật khẩu theo chính sách Identity đã cấu hình (tối thiểu 10 ký tự, không trùng tên đăng nhập). Mật khẩu trống hoặc không đạt → mã 2, **không tạo, mở hay migrate
    tệp CSDL nào** (CSDL có sẵn giữ nguyên byte); dòng cuối "Mật khẩu không đạt chính sách: chưa tạo hay mở tệp CSDL nào, không tạo tài khoản.".
    Trước DEV-FIX-057, CSDL mới được tạo và migrate rồi mới báo lỗi.

  Ví dụ:

  ```powershell
  Set-Location D:\Apps\MSA\current
  dotnet .\MSA.Analyzer.Web.dll create-admin --username quantri --display-name "Quản trị hệ thống" `
    --environment Production `
    --ConnectionStrings:AnalyzerDatabase "Data Source=D:\MSAData\msa-analyzer.db;Default Timeout=30"
  ```

  Không cần truyền `DataProtection:KeysPath`, `Logging:File:Path` cho lệnh này.
- **Mật khẩu**, theo thứ tự ưu tiên:
  1. biến môi trường **dùng một lần** `MSA_ADMIN_PASSWORD` (đặt trong phiên PowerShell, xóa ngay sau lệnh: `Remove-Item Env:MSA_ADMIN_PASSWORD`); không đặt ở cấp App Pool hay hệ thống;
  2. không có biến: stdin được chuyển hướng thì đọc **một dòng**;
  3. còn lại: lệnh hỏi "Mật khẩu:" và "Nhập lại mật khẩu:" trên console, không hiện ký tự. Hai lần khác nhau → mã 2.

  Mật khẩu theo chính sách ADR-002 §4.5: tối thiểu 10 ký tự, không trùng tên đăng nhập. Không ghi mật khẩu vào script, lịch sử lệnh hay biên bản.
- **Mã thoát:**
  - `0`: đã tạo tài khoản.
  - `2`: tham số, giá trị cấu hình (DEV-FIX-057) hoặc mật khẩu không hợp lệ; mật khẩu nhập lại không khớp; tên đăng nhập đã tồn tại.
  - `1`, một trong hai trường hợp:
    - không tạo được thư mục CSDL: câu "Không tạo được thư mục CSDL …", giống khi khởi động web (mục 4; DEV-FIX-067);
    - lỗi không lường trước, gồm lỗi khi mở, migrate hay ghi CSDL (DEV-FIX-073, DEV-FIX-076): một dòng trên stderr, không stack trace,
      `Không tạo được tài khoản Quản trị (Chi tiết: <Kiểu>: <chi tiết đã che>).` Tệp CSDL là tệp ở dòng `CSDL:` trên stdout. Việc cần làm theo chi tiết:

      | Chi tiết | Nguyên nhân | Việc cần làm |
      |---|---|---|
      | `SQLite Error 5` | Tiến trình khác đang khóa CSDL | Dừng App Pool và công cụ khác đang mở tệp, rồi chạy lại |
      | `SQLite Error 8` | CSDL mở ở chế độ chỉ đọc | Bỏ `Mode=ReadOnly` trong chuỗi kết nối; kiểm quyền ghi trên tệp và thư mục |
      | `SQLite Error 11` | Tệp CSDL hỏng | Không sửa tay. Khôi phục theo [backup-restore.md](backup-restore.md) §5 |
      | `SQLite Error 14` | Không mở được tệp, ví dụ đường dẫn là thư mục | Kiểm đường dẫn và quyền |
      | `SQLite Error 26` | Tệp không phải CSDL SQLite | Kiểm đường dẫn |
      | `InvalidOperationException: You specified a password…` | Chuỗi kết nối có `Password=`; ứng dụng không hỗ trợ CSDL mã hóa | Bỏ `Password=` |
      | `DbUpdateException` | Mở được CSDL nhưng không ghi được tài khoản | Chạy lại với `--Logging:File:Path "<tệp log>"`, rồi gửi lỗi trong log cho bộ phận phát triển (log không qua bộ che) |
      | Khác | Chưa phân loại | Gửi nguyên dòng lỗi cho bộ phận phát triển |
- **Script:** `Deploy-MsaRelease.ps1 -CreateAdminUserName … [-CreateAdminDisplayName …]` chạy lệnh này đúng lúc (App Pool đã dừng, sau khi đổi `current`), truyền
  `--environment Production` và chuỗi kết nối, mật khẩu qua stdin (hỏi bằng `Read-Host -AsSecureString` hoặc tham số `SecureString`; không đặt
  `MSA_ADMIN_PASSWORD`, che trong nhật ký) ([runbook-trien-khai.md](runbook-trien-khai.md) §5). Diễn tập TASK-033: mã 0 sau 2,1 s trên CSDL 105 MB bản 6 migration.
- Thành công: lệnh in số Quản trị đang hoạt động. Còn một Quản trị thì in khuyến nghị tạo thêm ít nhất một tài khoản Quản trị (ADR-002 §6). Lệnh thoát ngay, không mở cổng HTTP.
- **Tài khoản phải đổi mật khẩu ở lần đăng nhập đầu.** Trước khi đổi, mọi thao tác POST ngoài trang đổi mật khẩu bị từ chối (403).
- Dùng lại khi quên mật khẩu Quản trị: tạo **thêm** một Quản trị với tên mới (lệnh không đặt lại mật khẩu của tài khoản có sẵn), đăng nhập, rồi xử lý tài khoản cũ trên trang Quản trị người dùng.
- Nên chạy khi App Pool đã dừng hoặc trước lần khởi động đầu (một tiến trình ghi CSDL, ADR-003 §4.5.7). Nếu ứng dụng đang chạy, dữ liệu vẫn đúng (khóa SQLite) nhưng đó là tiến trình thứ hai ghi cùng tệp.

Trình tự lần đầu đưa bản có đăng nhập lên máy chủ:

1. Sao lưu `predeploy` ([backup-restore.md](backup-restore.md)). 2. Chép gói, đổi `current` (ADR-004 §4.8), **App Pool vẫn dừng**.
3. Chạy `create-admin` như trên → mã 0 (lệnh áp migration của 6.5.1). 4. Khởi động App Pool, mở `https://<tên DNS>/` → trang đăng nhập.
5. Đăng nhập bằng tài khoản vừa tạo, đổi mật khẩu, tạo Quản trị thứ hai và tài khoản người dùng theo vai trò (hướng dẫn quản trị của technical-writer).
6. Mở `/Audit`: có sự kiện `System.AuthEnabled` và các sự kiện đăng nhập vừa rồi.

#### 6.5.3 Khóa cấu hình đăng nhập và giới hạn tần suất

Đều có mặc định; chỉ đặt khi cần đổi. Giá trị sai làm ứng dụng **dừng khi khởi động**, thông điệp nêu tên khóa.

| Khóa (biến môi trường) | Mặc định | Ý nghĩa |
|---|---|---|
| `Authentication__IdleTimeoutMinutes` | `30` | Hết hạn khi không thao tác (cookie trượt hạn). Số nguyên 1–1440. Không được lớn hơn hạn tuyệt đối |
| `Authentication__AbsoluteTimeoutHours` | `12` | Hết hạn tuyệt đối tính từ lúc đăng nhập bằng mật khẩu, dù có thao tác. Số nguyên 1–168 |
| `Cookies__SecurePolicy` | `SameAsRequest` | (mục 6) Từ TASK-034 áp cho **cả cookie đăng nhập**, cùng cookie antiforgery/TempData. Đặt `Always` khi chỉ dùng HTTPS |
| `RateLimiting__LoginPermitLimit` / `RateLimiting__LoginWindowSeconds` | `10` / `300` | POST đăng nhập: 10 lần / 5 phút / IP (ADR-002 §4.7) |
| `RateLimiting__UploadConcurrencyPerUser` / `RateLimiting__UploadPermitsPerMinute` | `1` / `20` | Xem trước tệp GR&R/AR&R |
| `RateLimiting__AnalysisConcurrencyPerUser` | `1` | Phân tích đồng thời mỗi người |
| `RateLimiting__GlobalPermitsPerMinute` | `300` | Trang Razor / phân vùng (người dùng hoặc IP); không tính tệp tĩnh, `/healthz`, trang lỗi (ADR-002 §4.7, ghi chú 25/12/2026) |
| `RateLimiting__DrainConcurrency` | `4` | Số yêu cầu được đọc bỏ thân cùng lúc toàn máy chủ |
| `Kestrel__Limits__MaxConcurrentConnections` | `500` | Chỉ khi chạy Kestrel (phương án C). IIS in-process dùng giới hạn của IIS |

- Không có khóa tắt đăng nhập hay tắt giới hạn tần suất.
- Khóa tài khoản (sai 5 lần → 15 phút), chính sách mật khẩu, chu kỳ kiểm security stamp 1 phút là **hằng số trong mã**, không cấu hình được.
- Cookie đăng nhập mã hóa bằng Data Protection: thiếu `DataProtection__KeysPath` (mục 6.2) thì mỗi lần recycle/khởi động lại mọi người bị đăng xuất.
- Hạn chế đã biết (ADR-002 §4.5, ghi chú 25/12/2026): đăng xuất xóa cookie trên trình duyệt nhưng không thu hồi phía máy chủ. Cần chấm dứt mọi phiên của một tài khoản ngay: Quản trị dùng "Vô hiệu hóa" hoặc "Đặt lại mật khẩu" (có hiệu lực ≤ 61 giây).

#### 6.5.4 Tính lại trạng thái Study cũ: `recompute-study-status` (TASK-039 mục 2, R2-11)

Lệnh một lần cho dữ liệu tạo **trước** DEV-FIX-027A (BUG-011): Study có cờ "lỗi thời" (`AnalysisOutdated = 1`) mà chưa có run cùng loại,
nên trang chi tiết Study hiện cảnh báo "Kết quả phân tích đã lỗi thời…" dù chưa từng phân tích. Lệnh **không** tự chạy khi khởi động. Nguồn: `src\MSA.Analyzer.Web\Hosting\RecomputeStatusCommand.cs`.

```text
dotnet MSA.Analyzer.Web.dll recompute-study-status --environment Production --ConnectionStrings:AnalyzerDatabase "<chuỗi kết nối>" [--apply] [--yes]
```

- Tham số cấu hình host như `create-admin` (mục 6.5.2): luôn truyền `--environment Production` và `--ConnectionStrings:AnalyzerDatabase "…"`.
  Lệnh dùng **cùng danh sách trắng khóa** của mục 6.5.2 (DEV-FIX-055, BUG-055); ngoài khóa host chỉ nhận hai cờ `--apply`, `--yes`.
  Khóa ngoài danh sách (ví dụ `--ConnectionString:AnalyzerDatabase`, `--ConnectionStrings:AnalyzerDB`, khóa có khoảng trắng đầu/cuối) → mã 2, không mở hay ghi tệp nào, kể cả khi có `--yes`.
- **Thứ tự tham số** (DEV-FIX-039A, BUG-054): tên lệnh `recompute-study-status` phải là **đối số đầu tiên**. Sau đó `--apply`, `--yes` và tham số cấu hình host
  đặt theo thứ tự tùy ý; cờ `--apply`/`--yes` không bao giờ được hiểu là giá trị của tham số khác và không làm mất chuỗi kết nối. Để dễ đối chiếu với biên bản,
  **nên viết như mẫu**: tham số host trước, `--apply` (và `--yes` nếu dùng) ở cuối. Lệnh **từ chối, mã 2, không mở hay tạo tệp nào** khi:
  `--ConnectionStrings:AnalyzerDatabase` thiếu giá trị (ví dụ `--ConnectionStrings:AnalyzerDatabase --apply`) hoặc giá trị trống; cờ có giá trị (`--apply=true`);
  tham số lặp lại (kể cả hai chuỗi kết nối); đối số không có tiền tố `--`; tên lệnh không đứng đầu (ví dụ `--apply recompute-study-status …`).
- **Dòng đầu tiên** lệnh in (cả xem trước lẫn `--apply`) là tệp CSDL thật sẽ đọc/ghi, kèm nguồn chuỗi kết nối:
  `CSDL: D:\MSAData\msa-analyzer.db (theo --ConnectionStrings:AnalyzerDatabase trên dòng lệnh)`; nếu dòng lệnh không có chuỗi kết nối thì
  `(theo cấu hình: biến môi trường ConnectionStrings__AnalyzerDatabase hoặc appsettings*.json; dòng lệnh không chỉ định)`.
  Câu hỏi xác nhận và câu kết quả cũng nêu tệp: "Sẽ tính lại trạng thái 5 Study trong CSDL D:\MSAData\msa-analyzer.db. Gõ CO để tiếp tục:",
  "Đã ghi vào CSDL D:\MSAData\msa-analyzer.db (…)". **Không gõ `CO` nếu đường dẫn khác tệp đã sao lưu ở bước 1.**
- **Mặc định là xem trước:** mở CSDL chỉ đọc, không ghi gì (kể cả không áp migration). In mỗi Study một dòng: mã, loại, trạng thái cũ → mới, cờ lỗi thời có → không; rồi dòng tổng kết.
  Study đã lưu trữ chỉ được đếm "bỏ qua (đã lưu trữ)". Study ở trạng thái "Đã phân tích"/"Đã báo cáo" mà không có run cùng loại được in là **bất thường** và không bị sửa: kiểm tra tay.
- `--apply`: ghi trong **một** giao dịch; mỗi Study đổi có một sự kiện `Study.StatusRecompute` (người thực hiện "system") trong nhật ký kiểm toán.
  Không đổi dữ liệu đo, run, báo cáo, token chống ghi đè, ngày cập nhật. Không có `--yes` thì lệnh hỏi "Gõ CO để tiếp tục"; trả lời khác → mã 2, không ghi.
- `--apply` **từ chối** (mã 2) khi ứng dụng còn chạy trên CSDL này (đọc tệp dấu vết `<tên CSDL>.instance`, cùng quy tắc với `MSA.Backup restore`, mục 6.1).
- CSDL chưa nâng cấp lên phiên bản này → mã 2, thông điệp "CSDL chưa được nâng cấp lên phiên bản này. Khởi động ứng dụng một lần (hoặc chạy create-admin) rồi chạy lại."
- **Mã thoát:** `0` thành công (kể cả không có gì để đổi); `2` tham số sai, giá trị cấu hình sai (DEV-FIX-057, mục 6.5.2), không có tệp CSDL, chưa nâng cấp, ứng dụng còn chạy, không xác nhận; `1` lỗi khác: một dòng `Không tính lại được trạng thái Study (Chi tiết: <Kiểu>: <chi tiết đã che>).`, tra mã SQLite ở bảng của mục 6.5.2.
- Chạy lại lần hai: 0 Study đổi (lũy đẳng).

Trình tự:

1. Sao lưu `predeploy` ([backup-restore.md](backup-restore.md)).
2. Xem trước (App Pool vẫn chạy được): `dotnet .\MSA.Analyzer.Web.dll recompute-study-status --environment Production --ConnectionStrings:AnalyzerDatabase "Data Source=D:\MSAData\msa-analyzer.db;Default Timeout=30"`.
   Lưu kết quả vào biên bản; kiểm dòng đầu `CSDL: D:\MSAData\msa-analyzer.db (theo --ConnectionStrings:AnalyzerDatabase trên dòng lệnh)` đúng tệp đã sao lưu ở bước 1;
   xem các dòng "bất thường".
3. Dừng App Pool `MSA` (hoặc đặt `app_offline.htm`) và chờ tiến trình thoát.
4. Chạy lại lệnh ở bước 2, thêm `--apply` ở **cuối** dòng lệnh:

   ```powershell
   dotnet .\MSA.Analyzer.Web.dll recompute-study-status --environment Production `
     --ConnectionStrings:AnalyzerDatabase "Data Source=D:\MSAData\msa-analyzer.db;Default Timeout=30" --apply
   ```

   Kiểm dòng `CSDL:` và đường dẫn trong câu "Sẽ tính lại trạng thái … Study trong CSDL …" trùng bước 2, rồi gõ `CO` → mã 0, số Study "đã đổi" khớp bước 2.
5. Khởi động App Pool, mở Dashboard và trang chi tiết các Study vừa đổi: trạng thái khớp bước 4, không còn cảnh báo "lỗi thời"; `/Audit` có sự kiện "Tính lại trạng thái nghiên cứu (công cụ)".

### 6.6 Tem QR: `Qr:Label:*`, `Qr:Reprint:*`, `AllowedHosts` và log dò mã (TASK-045, TASK-046; ADR-007 §29–§31)

Giữ `Qr__Enabled=false` (mặc định) tới khi có tên DNS cố định: địa chỉ đã in trên tem không sửa được. Đổi khóa nào dưới đây cũng phải khởi động lại ứng dụng.

| Khóa (biến môi trường) | Mặc định | Biên và ý nghĩa |
|---|---|---|
| `Qr__Label__WidthMm` | `50` | Chiều rộng tem, 30–150 mm |
| `Qr__Label__HeightMm` | `30` | Chiều cao tem, 20–100 mm |
| `Qr__Label__MarginMm` | `2` | Lề, 1–10 mm |
| `Qr__Label__IncludeMetrics` | `true` | `true`/`false`. `false`: tem không in %GRR, ndc, %Tolerance |
| `Qr__Label__RenderMaxPerUserPerHour` | `10` | Số lần mở trang tem hoặc tải PDF của một người trong 60 phút, số nguyên 1–1000. Vượt thì nhận HTTP 429 |
| `Qr__Reprint__ReasonMinLength` | `10` | Số ký tự tối thiểu của lý do in lại, số nguyên 1–500 |
| `Qr__Reprint__MaxPerUserPerHour` | `10` | Số lần in lại của một người trong 60 phút, số nguyên 1–1000. Vượt thì nhận HTTP 429 |
| `Qr__Reprint__MaxPerRunPerDay` | `3` | Số lần in lại của một lần phân tích trong 24 giờ gần nhất, số nguyên 1–1000. Vượt thì nhận HTTP 409 kèm thời điểm in lại được tiếp |

- Ba khóa kích thước viết dấu thập phân bằng **dấu chấm**, tối đa 2 chữ số lẻ (`62.5`, không phải `62,5`). Khóa để trống thì dùng mặc định.
- **Khi giá trị sai:** ứng dụng dừng khi khởi động, thông điệp nêu tên khóa và quy tắc, không in giá trị.
- **Khóa lạ hoặc viết sai tên** dưới `Qr__`, ở mọi độ sâu (ví dụ `Qr__Label__MarginMm__Zzz`), cũng làm ứng dụng không khởi động: `Cấu hình 'Qr:Label:MarginMm:Zzz' không được hỗ trợ (khóa lạ hoặc viết sai tên).`
  Nếu cả nhóm sai tên (`Qr__Zzz__A__B`), thông báo chỉ nêu `Qr:Zzz`; tìm mọi biến bắt đầu bằng `Qr__Zzz`.
- **Khi `Qr__Enabled=false`:** `Qr__Reprint__*`, `Qr__Approval__*` và `Qr__Criteria__*` vẫn được kiểm. Riêng `Qr__Label__*` chỉ được kiểm khi `Qr__Enabled=true`, nên lỗi gõ ở nhóm này có thể chỉ lộ ra lúc bật QR.
- **Tem quá nhỏ cho mã QR:** mỗi ô QR nhỏ hơn 0,5 mm thì ứng dụng cũng không khởi động. Tăng kích thước tem, giảm lề hoặc dùng tên máy chủ ngắn hơn. Ví dụ với tên máy chủ developer và QC đã thử, khổ 30 × 20,5 mm cần lề 1 mm.
- Đổi kích thước áp dụng cho mọi lần mở tem sau đó, kể cả tem đã tạo; nội dung tem không đổi.
- Tải PDF tem cần phông như PDF báo cáo (mục 5). Thiếu phông: HTTP 503, không ghi nhật ký mở tem; trang tem vẫn mở và in được.

**`AllowedHosts` khi bật QR.** Tên máy chủ của `Qr__PublicBaseUrl` phải có trong `AllowedHosts`; dấu `*` đứng riêng không được tính.

| `Qr__PublicBaseUrl` | `AllowedHosts` tối thiểu |
|---|---|
| `https://msa.nhamay.local` (cổng 443) | `msa.nhamay.local` |
| `https://msa.nhamay.local:8443` | `msa.nhamay.local;msa.nhamay.local:8443` |

- Với cổng khác 443, mục không cổng để yêu cầu không bị trả 400; mục `tên:cổng` chỉ xác nhận bạn cố ý dùng cổng đó. Thiếu một trong hai thì ứng dụng không khởi động. Mẫu `*.miền` dùng được cho mục không cổng, không dùng được cho mục `tên:cổng`.
- Mục có khoảng trắng thừa bị coi như không có (mục 6), nên ứng dụng cũng không khởi động nếu đó là mục cần thiết.

**Chữ nhỏ trên tem.** Khi khởi động, nếu chữ nhỏ nhất của tem mẫu dưới 1,2 mm, log có dòng `Warning` "Khổ tem hiện hành làm chữ trên tem nhỏ hơn 1,2 mm, có thể khó đọc…". Ứng dụng vẫn chạy. Ngưỡng 1,2 mm là tạm, sẽ chốt sau khi in thử trên máy thật.

Cảnh báo này **không** phát hiện mã Study dài toàn chữ rộng (QS-45-2). QC đo với mã gồm 20 chữ `W`: dòng mã Study còn **0,97 mm** ở khổ mặc định 50 × 30 mm và 0,43 mm ở khổ rộng 30 mm; ở khổ mặc định không có cảnh báo nào.
- Mã QR không bị ảnh hưởng; mã Study đầy đủ luôn xem được trên trang Kết quả.
- Đặt `Qr__Label__IncludeMetrics=false` **không** giúp trường hợp này (QC đo vẫn 0,97 mm), vì dòng mã bị giới hạn bởi bề ngang. Muốn chữ lớn hơn thì tăng chiều rộng tem hoặc đặt mã Study ngắn hơn. Tính theo mã nguồn, khổ 55 × 30 mm cho khoảng 1,2 mm với mã xấu nhất này; chưa đo.
- Trước khi chốt khổ tem, in thử một tem có mã Study dài nhất đang dùng.

**Phát hiện dò mã tem.** Mỗi lần có người đã đăng nhập tra cứu một mã không tồn tại (`/q/…`), log có một dòng `Warning` như sau (phần sau `CorrelationId`):

`Tra cuu tem khong thay: Code=… CodeLength=… User=… ClientIp=… SuppressedSinceLast=…`

Tìm trong log hôm nay (đổi `D:\MSALogs` nếu đặt thư mục khác):

```powershell
Select-String -Path "D:\MSALogs\msa-$(Get-Date -Format yyyyMMdd)*.log" -Pattern 'Tra cuu tem khong thay'
```

- **Đáng nghi:** nhiều mã khác nhau từ cùng `User` hoặc `ClientIp` trong vài phút, hoặc `SuppressedSinceLast` lớn hơn 0 (đã vượt 30 dòng trong 60 giây trên toàn máy chủ). Hỏi người dùng; nếu không giải thích được thì khóa tài khoản và báo người phụ trách MSA.
- **Thường vô hại:** một mã lặp lại vài lần. Nguyên nhân hay gặp là gõ sai, tem của máy chủ thử nghiệm, hoặc tem tạo sau bản sao lưu vừa khôi phục ([backup-restore.md](backup-restore.md) §5).
- Dòng log có tên đăng nhập và địa chỉ IP. Log tệp được giữ 90 ngày (`Logging:File:RetainedDays`). Vì ở mức `Warning`, dòng này cũng vào Windows Event Log, nơi thời gian giữ do cấu hình của Windows quyết định. Xem lại nội dung trước khi gửi log ra ngoài bộ phận IT (ADR-004 §4.5).
- `Test-MsaHealth.ps1` chưa đếm dòng này, nên phải tìm bằng tay.

**NOT VERIFIED:** máy in, máy quét và điện thoại thật; tỉ lệ in của driver; phông PDF khác Arial; IIS, HTTPS và DNS của nhà máy.

## 7. Phương án lưu trữ ứng dụng (ADR-004: IIS in-process)

> ADR-004 (APPROVED 07/12/2026, PO-T1) chọn **IIS in-process** trên một máy chủ Windows; không cho IIS thì Windows Service + Kestrel (phương án C).
> Docker không dùng ở giai đoạn này. Bảng so sánh dưới đây giữ lại để tham khảo. Dựng máy chủ bằng `scripts\deploy\Install-MsaIisServer.ps1`
> ([runbook-trien-khai.md](runbook-trien-khai.md) §4): script làm đúng các mục 7.1–7.3 và gắn chứng chỉ.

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

### 7.1 `web.config` mẫu (TASK-032, ADR-004 §4.1–4.2)

Gói publish có `web.config` (nguồn: `src\MSA.Analyzer.Web\web.config`): ANCM V2 `hostingModel="inprocess"`, `processPath="dotnet"`,
`arguments=".\MSA.Analyzer.Web.dll"`, `stdoutLogEnabled="false"`; `requestFiltering removeServerHeader="true"` với
`requestLimits maxAllowedContentLength="30000000"` (bằng trần cứng của ứng dụng); bỏ `X-Powered-By`. Không có header bảo mật (ứng dụng tự phát)
và không có biến môi trường (đặt ở cấp App Pool/`applicationHost.config`, vì `web.config` bị thay mỗi lần chép gói).
`removeServerHeader` cần IIS 10 trở lên. Kiểm tĩnh bằng `scripts\deploy\Test-MsaPublishPackage.ps1` (P-01..P-13; chạy tự động trong `Build-MsaRelease.ps1`
và `Deploy-MsaRelease.ps1`; kiểm âm tính TASK-033: sửa `stdoutLogEnabled="true"` và `maxAllowedContentLength="100000000"` → P-05, P-09 FAIL).
Đã chạy trên IIS Express 10 in-process (TASK-033): 31 MB bị Request Filtering chặn với **413.1** (IIS 10; ADR-004 §9 mục 4 ghi 404.13 là mã của IIS 7–8.5).
Yêu cầu từ máy cục bộ thấy trang "IIS 10.0 Detailed Error" có đường dẫn vật lý; giữ mặc định `httpErrors errorMode="DetailedLocalOnly"` để máy khác chỉ thấy trang ngắn.
**NOT VERIFIED:** IIS thật.
Nếu tạm bật `stdoutLogEnabled` để chẩn đoán: thư mục `releases\<phiên bản>` chỉ có Read & Execute, nên đặt `stdoutLogFile="D:\MSALogs\stdout"`
(App Pool có Modify) thay cho `.\logs\stdout`; chẩn đoán xong tắt lại và xóa tệp.

### 7.2 App Pool `MSA` (bắt buộc với SQLite; chép từ ADR-004 §4.1, DEV-FIX-032A SR-032-02)

| Thiết lập (IIS Manager → Application Pools → MSA → Advanced Settings) | Giá trị |
|---|---|
| .NET CLR version | No Managed Code |
| Managed pipeline | Integrated |
| Maximum Worker Processes | **1** (không web garden) |
| Disable Overlapped Recycle | **True** (tránh hai tiến trình cùng mở SQLite) |
| Regular Time Interval (recycle định kỳ) | **0** (tắt). Nếu IT yêu cầu, đặt lịch cố định ngoài ca, ví dụ 03:00 |
| Idle Time-out | **0** (tắt): tránh khởi động nguội đầu ca, giữ bộ đệm xem trước |
| **Load User Profile** | **True** — bắt buộc cho DPAPI của khóa Data Protection (mục 6.2) |
| Identity | ApplicationPoolIdentity (`IIS AppPool\MSA`) |
| Start Mode | AlwaysRunning |
| **Site: Preload Enabled** (ADR-004 §4.1, bổ sung 26/12/2026) | **True** (`applicationDefaults.preloadEnabled` của site và ứng dụng gốc), cùng tính năng **IIS Application Initialization** (`Web-AppInit`). `AlwaysRunning` chỉ khởi động worker process; thiếu preload thì ứng dụng .NET (và dịch vụ nền, ví dụ worker in QR sau này) chỉ chạy khi có request đầu tiên |

```powershell
Install-WindowsFeature Web-AppInit            # một lần, IT (Windows 10/11: Enable-WindowsOptionalFeature -Online -FeatureName IIS-ApplicationInit)
$appcmd = "$env:windir\System32\inetsrv\appcmd.exe"
& $appcmd set apppool MSA /managedRuntimeVersion:"" /managedPipelineMode:Integrated /processModel.maxProcesses:1 `
  /recycling.disallowOverlappingRotation:true /recycling.periodicRestart.time:00:00:00 /processModel.idleTimeout:00:00:00 `
  /processModel.loadUserProfile:true /processModel.identityType:ApplicationPoolIdentity /startMode:AlwaysRunning
& $appcmd set site "MSA" /applicationDefaults.preloadEnabled:true
& $appcmd list apppool MSA /text:*    # đối chiếu từng giá trị với bảng trên
& $appcmd list app "MSA/" /text:*     # preloadEnabled:true
```

`Install-MsaIisServer.ps1` làm các lệnh trên (lũy đẳng: chỉ đặt giá trị đang khác) và kiểm trước có `warmup.dll` (P-03). `Test-MsaPublishPackage.ps1
-ApplicationHostConfig` kiểm H-01..H-10, H-22 (`preloadEnabled` hiệu lực), H-30 (module Application Initialization).
Diễn tập TASK-033 trên IIS Express 10 (cùng lược đồ `applicationHost.config`): khởi động IIS Express, không gửi request nào → module Application
Initialization tự gửi `GET http://localhost:80/` và ứng dụng khởi động trong ~2,6 s (tệp `.instance` được ghi). **NOT VERIFIED:** recycle App Pool trên IIS thật (ADR-004 §9 mục 12).

> **Biến môi trường App Pool trên IIS Express (TASK-033):** IIS Express 10 **không** áp `applicationPools/add/environmentVariables` cho ứng dụng
> in-process (ứng dụng khởi động với cảnh báo "Chưa cấu hình DataProtection:KeysPath" và tạo CSDL mặc định trong `App_Data` của gói). Trên IIS thật,
> WAS áp các biến này (tài liệu IIS 10.0 bản 1709+) nhưng **NOT VERIFIED** trên máy chủ nhà máy. Vì vậy `Deploy-MsaRelease.ps1` sau khi khởi động kiểm
> tệp `<tên CSDL>.instance` cạnh CSDL cấu hình vừa được ghi và `App_Data` trong gói không có tệp; sai → mã 1 và gợi ý rollback.

### 7.3 Quyền NTFS (`icacls`, DEV-FIX-032A SR-032-07)

Ứng dụng và `MSA.Backup` tự tạo thư mục còn thiếu với ACL **kế thừa** từ thư mục cha, không tự siết quyền. Tạo sẵn thư mục và đặt quyền trước lần
khởi động đầu tiên (PowerShell quyền Administrator; thay `MSA-SVC-BACKUP` bằng tài khoản dịch vụ sao lưu thật, dạng `DOMAIN\tên` hoặc `.\tên`):

```powershell
New-Item -ItemType Directory -Force D:\MSAData, D:\MSAData\keys, D:\MSALogs, E:\MSABackup | Out-Null
# CSDL: App Pool và tài khoản sao lưu đều cần Modify (SQLite ở chế độ WAL phải tạo/ghi -wal, -shm; --checkpoint cần khóa ghi; restore chuyển tệp).
icacls D:\MSAData      /inheritance:r /grant "Administrators:(OI)(CI)F" "SYSTEM:(OI)(CI)F" "IIS AppPool\MSA:(OI)(CI)M" "MSA-SVC-BACKUP:(OI)(CI)M"
# Khóa Data Protection: chỉ App Pool + Administrators (bỏ kế thừa để tài khoản sao lưu không đọc được khóa).
icacls D:\MSAData\keys /inheritance:r /grant "Administrators:(OI)(CI)F" "SYSTEM:(OI)(CI)F" "IIS AppPool\MSA:(OI)(CI)M"
icacls D:\MSALogs      /inheritance:r /grant "Administrators:(OI)(CI)F" "SYSTEM:(OI)(CI)F" "IIS AppPool\MSA:(OI)(CI)M"
# Sao lưu: App Pool không có quyền; chỉ tài khoản sao lưu và Administrators (bản sao chứa toàn bộ dữ liệu đo).
icacls E:\MSABackup    /inheritance:r /grant "Administrators:(OI)(CI)F" "SYSTEM:(OI)(CI)F" "MSA-SVC-BACKUP:(OI)(CI)M"
# Gói ứng dụng, công cụ sao lưu, script vận hành (releases, tools, ops, deploy-logs): BỎ KẾ THỪA, App Pool và tài khoản sao lưu chỉ đọc/chạy.
# (DEV-FIX-069, BUG-070: chỉ /grant thêm RX là chưa đủ — gói vẫn kế thừa ACE của gốc ổ, xem ghi chú dưới.)
icacls D:\Apps\MSA     /inheritance:r /grant:r "Administrators:(OI)(CI)F" "SYSTEM:(OI)(CI)F" "IIS AppPool\MSA:(OI)(CI)RX" "MSA-SVC-BACKUP:(OI)(CI)RX"
# Gỡ ACE tường minh của nhóm rộng nếu có (lặp cho cả 5 thư mục; "không tìm thấy" là bình thường):
foreach ($g in '*S-1-5-32-545','*S-1-5-11','*S-1-1-0','*S-1-3-0','*S-1-5-32-568','*S-1-5-4') { icacls D:\Apps\MSA /remove:g $g }
icacls D:\Apps\MSA; icacls D:\Apps\MSA\releases\<phiên bản>; icacls D:\MSAData; icacls D:\MSAData\keys; icacls D:\MSALogs; icacls E:\MSABackup   # đối chiếu
```

- **Kế thừa ở `D:\Apps\MSA` (DEV-FIX-069, BUG-070).** ACL mặc định của gốc ổ dữ liệu thường cho `Authenticated Users: Modify` (máy phát triển: `D:\`
  có `NT AUTHORITY\Authenticated Users:(OI)(CI)(IO)(M)`) hoặc `Users` tạo tệp/thư mục (Windows Server). `IIS AppPool\MSA` là tài khoản ảo đã xác thực,
  thuộc `Authenticated Users`, `Users`, `IIS_IUSRS`, nên nếu chỉ thêm `RX` mà giữ kế thừa thì App Pool **vẫn ghi được** `releases\<phiên bản>`,
  `web.config`, `tools\MSA.Backup` và `ops\*.ps1` (script do tác vụ sao lưu chạy). Vì vậy `D:\Apps\MSA` cũng bỏ kế thừa như bốn thư mục còn lại.
  Sau khi đặt, mọi thư mục con hiện có nhận lại ACE kế thừa từ `D:\Apps\MSA` (ACE kế thừa cũ từ gốc ổ bị gỡ). Kết quả đúng của `icacls D:\Apps\MSA\releases\<phiên bản>`:
  chỉ `Administrators`, `SYSTEM` `(I)(OI)(CI)(F)` và `IIS AppPool\MSA`, tài khoản sao lưu `(I)(OI)(CI)(RX)`.
- `Install-MsaIisServer.ps1` bước 4 làm đúng các lệnh trên cho cả 5 thư mục, chỉ khi ACL hiện có khác mong muốn (so từng ACE; lần chạy lại không đổi gì,
  `-WhatIf`/`-CheckOnly` không đổi gì), rồi kiểm lại: còn kế thừa, thiếu ACE, nhóm rộng có ACE, hoặc App Pool/nhóm rộng ghi được `releases\*`/`tools\*`
  → mã 1. Tài khoản cụ thể khác có quyền ghi (ví dụ tài khoản triển khai IT tự thêm) chỉ báo WARN, không tự gỡ. Kiểm trước P-18 báo ACL hiện có;
  kiểm tĩnh sau cài `Test-MsaPublishPackage.ps1 -AppRoot D:\Apps\MSA` có H-35 (đã bỏ kế thừa), H-36 (nhóm rộng không ghi được), H-37 (App Pool chỉ RX
  trên `D:\Apps\MSA`, gói web, gói `MSA.Backup`).

- Tệp `-wal`/`-shm` do tài khoản sao lưu tạo kế thừa ACL của `D:\MSAData`, nên App Pool vẫn ghi được.
- Sau khi khôi phục (backup-restore.md §5), tệp CSDL mới kế thừa ACL thư mục; chạy lại `icacls D:\MSAData\msa-analyzer.db` để kiểm.
- **F-033-01 / BUG-067 (TASK-033; đã sửa ở DEV-FIX-067, nghiệm thu 27/12/2026): thư mục `App_Data` trong bản phát hành.**
  - **Bản từ DEV-FIX-067:** ứng dụng chỉ tạo thư mục chứa tệp CSDL (mục 4). Vì vậy gói chỉ Read & Execute chạy được **mà không cần** `App_Data` khi CSDL ở `D:\MSAData` (QC-RETEST-033: F2, D2).
  - **Bản trước DEV-FIX-067** (gói build từ commit không chứa `74df710`, ví dụ `83cf76e`, `accept/TASK-041`): phần mô tả dưới đây áp cho các bản này. Chúng luôn gọi `Directory.CreateDirectory(<content root>\App_Data)`
  khi khởi động, kể cả khi CSDL ở `D:\MSAData`. Với thư mục gói chỉ Read & Execute, bản cũ **dừng ngay**:
  `Unhandled exception. System.UnauthorizedAccessException: Access to the path '…\App_Data' is denied.` (diễn tập: ACE Deny "tạo thư mục con"
  trên bản sao gói). Tạo sẵn `App_Data` rỗng thì chạy bình thường (`/healthz` 200, CSDL/`-wal`/`.instance`/khóa nằm ở thư mục dữ liệu).
  `Deploy-MsaRelease.ps1` và `Invoke-MsaRollback.ps1` tạo sẵn thư mục này (quyền Administrator) trước khi khởi động; kiểm tĩnh P-29 cho phép
  `App_Data` rỗng, không cho có tệp. Đã đề nghị `developer` chỉ tạo `App_Data` khi CSDL thật sự nằm trong đó (báo cáo TASK-033; BUG-067,
  sửa ở DEV-FIX-067). **Cách né này là tạm** và không gây hại cho bản mới. DEV-FIX-067 đã vào `main` (`a65cde0`).
  **Điều kiện bỏ cách né:** mọi phiên bản còn giữ trong `releases\` để rollback (ADR-004 §4.8: 3 bản gần nhất) đều build từ commit chứa `74df710` (`accept/DEV-FIX-067`).
  Cách kiểm: tra nhật ký triển khai hoặc tag `release/…` của từng bản, rồi chạy `git merge-base --is-ancestor 74df710 <commit>` trên máy build; mã 0 là đạt.
  Khi đạt, security-devops:
  - bỏ dòng `New-Item … App_Data` trong `Deploy-MsaRelease.ps1` và `Invoke-MsaRollback.ps1`;
  - giữ P-29 và bước kiểm "App_Data có tệp" sau khởi động;
  - cập nhật mục này, §10 và [backup-restore.md](backup-restore.md) §5.1 (QS-R33-2).

  Chưa đạt thì không bỏ: rollback về bản cũ sẽ dừng ngay (QC-RETEST-033, O2).
  Diễn tập DEV-FIX-069: `D:\Apps\MSA` bỏ kế thừa, tài khoản chạy ứng dụng chỉ RX trên gói, `App_Data` rỗng tạo sẵn → `/healthz` 200, `App_Data` vẫn rỗng.
- `Install-MsaIisServer.ps1` đặt các ACL trên bằng SID (`*S-1-5-32-544` Administrators, `*S-1-5-18` SYSTEM) để chạy được trên Windows không phải tiếng Anh,
  `/inheritance:r` và `/grant:r` (lũy đẳng). Diễn tập trên máy phát triển với tài khoản người dùng thay `IIS AppPool\MSA` (`-AppPoolAccount`):
  lệnh `icacls` đạt. DEV-FIX-069 diễn tập thêm trên "gốc ổ" mô phỏng có `Authenticated Users: Modify` kế thừa: trước khi sửa, tài khoản thử (thay App Pool,
  token không quản trị) ghi được gói, `web.config`, `tools`, `ops`; sau khi sửa: 6/6 vị trí đó bị từ chối, `D:\MSAData`, `keys`, `D:\MSALogs` vẫn ghi được.
  **NOT VERIFIED** dưới danh tính `IIS AppPool\MSA` trên máy chủ thật (quyền hiệu lực: `AccessChk` hoặc thử ghi từ ứng dụng) và với ACL gốc ổ của máy chủ nhà máy.

## 8. HTTPS và header bảo mật

- Ứng dụng đã gọi `UseHttpsRedirection()` và `UseHsts()` (ngoài Development). Khi chạy chỉ HTTP, nhật ký cảnh báo
  "Failed to determine the https port for redirect" và không chuyển hướng. HSTS chỉ gửi qua HTTPS.
- Từ TASK-032 (ADR-004 §4.3): HSTS `max-age` theo `Hsts__MaxAgeDays` (mặc định 1 ngày = `max-age=86400`), **không** `includeSubDomains`,
  **không** `preload`; tên loopback (`localhost`, `127.0.0.1`, `[::1]`) không nhận HSTS. Cổng chuyển hướng lấy từ `ASPNETCORE_HTTPS_PORT`/`https_port`
  (ví dụ 443 → `https://msa.<miền>/…`), nếu không có thì tự dò địa chỉ HTTPS của Kestrel. Cookie antiforgery và TempData có `Secure` khi yêu cầu qua HTTPS
  (`Cookies__SecurePolicy`, mục 6). Mọi yêu cầu HTTP (kể cả PUT/DELETE, `/healthz`) được chuyển sang HTTPS trước khi xử lý.
- Đã kiểm trên máy phát triển với Kestrel + chứng chỉ tự ký trong test: HTTP → 307 `https://msa.test/…`, HSTS `max-age=86400` qua HTTPS,
  không có qua HTTP, cookie antiforgery có `secure; httponly`.
- Cần chứng chỉ do CA nội bộ của nhà máy cấp cho tên máy chủ trong `AllowedHosts`. **NOT VERIFIED:** chứng chỉ CA nội bộ, binding IIS, trình duyệt máy khác (TASK-033).

### 8.1 Header do ứng dụng phát

Ứng dụng tự phát các header dưới đây cho **mọi** phản hồi: trang, tệp tĩnh, tệp tĩnh 404, trang lỗi 400/404/405/413/500/503, `/healthz`, tải PDF/XLSX.
Nguồn là middleware `src\MSA.Analyzer.Web\Hosting\SecurityHeaders.cs`. Header được thêm lúc bắt đầu gửi phản hồi, nên trang lỗi cũng có.

| Header | Giá trị | Từ |
|---|---|---|
| `Content-Security-Policy` | Chuỗi CSP đích ở dưới | DEV-FIX-027A (SP-03). Từ TASK-036 (ADR-005) không còn `'unsafe-inline'` |
| `Permissions-Policy` | `camera=(), microphone=(), geolocation=(), payment=(), usb=()` | TASK-036 (ADR-005 §4.3) |
| `X-Content-Type-Options` | `nosniff` | DEV-FIX-027A |
| `X-Frame-Options` | `DENY` | DEV-FIX-027A |
| `Referrer-Policy` | `same-origin` | DEV-FIX-027A |
| `Strict-Transport-Security` | `max-age=86400` theo `Hsts__MaxAgeDays`, chỉ khi truy cập qua HTTPS | TASK-032 |
| `Server` | Không phát. Kestrel không gửi `Server: Kestrel`; IIS cần `removeServerHeader` (mục 7.1) | DEV-FIX-027A, TASK-032 |

`Content-Security-Policy`, nguyên chuỗi (hằng số `SecurityHeaders.ContentSecurityPolicy`, một dòng):

```text
default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self'; connect-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'
```

- Trang không còn script hay style nội tuyến. Mã giao diện nằm trong `wwwroot\js\site.js`, `wwwroot\js\pages\*.js`, `wwwroot\css\site.css` và `wwwroot\css\report-preview.css`.
  Thiếu một tệp trong số này trong gói (mục 3) thì chức năng của trang đó hỏng: lớp chặn phía trình duyệt, biểu đồ, hộp xác nhận, nút In.
- Ứng dụng không phát `Content-Security-Policy-Report-Only`, không có `report-uri` hay `report-to`, và không có endpoint nhận báo cáo vi phạm (ADR-005 §4.2).
- CSP và `Permissions-Policy` là **hằng số trong mã**. Không có biến môi trường hay khóa cấu hình nào để nới lỏng.
  Muốn quay lại CSP cũ thì triển khai lại gói phát hành trước (ADR-005 §8), không sửa header ở IIS.
- Phương thức ngoài GET/HEAD/POST (ví dụ TRACE) trả 405. Từ TASK-032 (BUG-037), header `Allow` của 405 liệt kê đúng phương thức của tài nguyên:
  - Trang có thao tác POST: `GET, HEAD, POST`.
  - Trang chỉ xem, tệp tĩnh, `/healthz`, URL không tồn tại: `GET, HEAD` (giống phản hồi 405 khi POST tới trang chỉ xem).

### 8.2 Không để IIS hoặc proxy thêm, ghi đè hay nhân đôi header

- **Không** khai báo lại các header ở mục 8.1 ở bất kỳ tầng nào phía trước ứng dụng:
  - `customHeaders` trong `web.config` của site;
  - `applicationHost.config` cấp máy chủ: cấu hình ở đây kế thừa xuống mọi site, nên phải kiểm cả cấp này;
  - IIS Manager → HTTP Response Headers;
  - URL Rewrite outbound rules;
  - reverse proxy (IIS ARR, nginx `add_header`) nếu dùng phương án Docker.
  
  Proxy chỉ chuyển tiếp nguyên header của ứng dụng.
- Trên IIS chỉ cần bỏ `X-Powered-By` (`<remove name="X-Powered-By" />`) và header `Server` của IIS (`<requestFiltering removeServerHeader="true" />`).
  `web.config` mẫu trong gói đã có đúng hai mục này và không có gì khác (mục 7.1).
- Lý do:
  - Một header khai báo ở hai nơi có thể đến trình duyệt thành hai dòng, hoặc một giá trị ghép bằng dấu phẩy. Cách IIS kết hợp với header của ứng dụng **NOT VERIFIED**.
  - Với CSP, trình duyệt áp **mọi** chính sách nhận được. Vì vậy một CSP thứ hai ở IIS không nới lỏng được, chỉ làm chặt thêm và có thể chặn tài nguyên hợp lệ.
  - Với các header khác, hành vi khi trùng không đồng nhất giữa các trình duyệt.
  - Ngoài ra không còn đối chiếu được với tiêu chí ADR-005 §9.1: mỗi phản hồi mang **đúng một** CSP, bằng đúng chuỗi ở mục 8.1.
- Mẫu `customHeaders` IIS cũ có CSP `'unsafe-inline'` (dùng cho bản trước DEV-FIX-027A) đã được **bỏ khỏi tài liệu này**.
  Nếu máy chủ nào đã chép mẫu đó vào `web.config` hoặc `applicationHost.config` thì xóa đi. Kiểm bằng PowerShell quyền Administrator, thay `<tên site>`:

  ```powershell
  $appcmd = "$env:windir\System32\inetsrv\appcmd.exe"
  & $appcmd list config -section:system.webServer/httpProtocol                 # cấp máy chủ: customHeaders không được có header của mục 8.1
  & $appcmd list config "<tên site>" -section:system.webServer/httpProtocol    # cấp site: chỉ có <remove name="X-Powered-By" />
  ```

- Kiểm sau triển khai. Trong PowerShell gọi `curl.exe`, vì `curl` trong Windows PowerShell 5.1 là bí danh của `Invoke-WebRequest`:

  ```powershell
  curl.exe -sS -D - -o NUL https://<tên DNS>/Studies
  curl.exe -sS -D - -o NUL -H "Accept-Encoding: gzip, br" https://<tên DNS>/css/site.css
  curl.exe -sS -D - -o NUL https://<tên DNS>/healthz
  ```

  Kết quả mong đợi ở cả ba phản hồi:
  - Mỗi header của mục 8.1 xuất hiện **đúng một lần**.
  - `Content-Security-Policy` bằng đúng chuỗi ở mục 8.1 và không chứa `unsafe-inline`.
  - Không có `Content-Security-Policy-Report-Only`, `X-Powered-By` hay `Server`.

  Trên trình duyệt, mở DevTools → Console ở Dashboard, Worksheet GR&R và Kết quả AR&R. Phải không có dòng vi phạm CSP ("Refused to …"), và biểu đồ phải vẽ được.
  Nếu có vi phạm thì báo `developer`, vì đó là lỗi mã hoặc gói thiếu tệp. **Không** nới CSP.
- **NOT VERIFIED:** IIS thật, reverse proxy, chứng chỉ thật (TASK-033); trình duyệt khác Edge (ADR-005 §11).

### 8.3 Host rỗng, sai dạng hoặc lặp (QS-3, QS-4 của QC-TASK-039; TASK-033; DEV-FIX-067)

**Bảng dưới là số đo của TASK-033, trước DEV-FIX-067.** Đo bằng yêu cầu HTTP/1.1 thô qua TLS (`drill\js\rawhost.mjs`; bằng chứng `Report_progress\TASK-033\Test_Evidence\https\C-06-07-*`).
Hành vi hiện hành của Kestrel ở bảng thứ hai, cuối mục.

| Yêu cầu | Kestrel trực tiếp (`AllowedHosts=msa-drill.test`) | IIS Express in-process (http.sys, binding có tên máy) |
|---|---|---|
| Host đúng | 200 | 200 |
| `Host:` rỗng (QS-3) | **200** (trang đăng nhập; `AllowEmptyHosts` mặc định của ASP.NET Core là true) | 400 của http.sys |
| Không có Host | 400 trần (Kestrel, thân rỗng) | 400 của http.sys |
| Hai header Host, Host có `<`, `"` hoặc ký tự điều khiển (QS-4) | 400 trần (Kestrel từ chối trước middleware, không có trang tiếng Việt) | 400 của http.sys |
| Host lạ `evil.example` | 400 trang tiếng Việt "Địa chỉ truy cập không hợp lệ" | 400 của http.sys (binding không khớp tên) |

- Trên IIS với binding theo tên DNS (`Install-MsaIisServer.ps1` luôn đặt tên), http.sys chặn mọi trường hợp trên trước khi tới ứng dụng: trang 400 tiếng Anh
  ngắn của Windows ("Bad Request - Invalid Hostname"), không lộ thông tin. Rủi ro QS-3/QS-4 chỉ còn ở phương án C (Kestrel trực tiếp).
- QS-3 (trước DEV-FIX-067) không cho truy cập gì thêm (vẫn phải đăng nhập; trình duyệt luôn gửi Host). QS-4: trang 400 trần của Kestrel chấp nhận được,
  vì chỉ máy khách viết tay mới gửi được (F-033-04, đã chấp nhận).
- **Từ DEV-FIX-067 (BUG-068, nghiệm thu 27/12/2026):** ứng dụng đặt `HostFilteringOptions.AllowEmptyHosts = false` ở **mọi môi trường**, kể cả Development.
  Hành vi hiện hành khi chạy Kestrel trực tiếp (phương án C, hoặc khi tầng trước cho qua):

  | Yêu cầu | Kestrel từ DEV-FIX-067 |
  |---|---|
  | Host đúng (kể cả `localhost:<cổng>`, `127.0.0.1` nếu có trong `AllowedHosts`) | 200 / 302, như trước |
  | `Host:` rỗng, toàn khoảng trắng hoặc tab (HTTP/1.1) | **400**, trang tĩnh tiếng Việt "Địa chỉ truy cập không hợp lệ", `Cache-Control: no-store`, đủ header mục 8.1, không có `Set-Cookie` |
  | HTTP/1.0 **không có** Host, hoặc có Host rỗng | **400**, trang tiếng Việt như trên. Trước DEV-FIX-067: được cho qua |
  | HTTP/1.1 không có Host; hai header Host; Host có `<`, `"` hoặc ký tự điều khiển | 400 trần của Kestrel (không đổi, QS-4) |
  | Host lạ | 400 trang tiếng Việt (không đổi) |

  Bằng chứng: QC-DEV-FIX-067 `b068\raw-*.tsv`, đo ở cả Production và Development.
- **Hệ quả vận hành:** mọi công cụ gọi ứng dụng phải gửi `Host:` là **một tên có trong `AllowedHosts`** và dùng HTTP/1.1 trở lên. Gồm:
  - giám sát `/healthz` (mục 6.4, [monitoring.md](monitoring.md) M-01);
  - healthcheck của bộ cân bằng tải hoặc reverse proxy;
  - script kiểm (`Test-MsaHealth.ps1` gửi Host theo `-BaseUrl`);
  - công cụ đo tải.

  Bộ kiểm HTTP/1.0 không gửi Host (một số healthcheck mặc định của bộ cân bằng tải) sẽ nhận 400 và báo nhầm ứng dụng "down". Khi đó cấu hình cho bộ kiểm gửi Host, hoặc chuyển sang HTTP/1.1.
  Gọi theo địa chỉ IP thì chọn một trong hai cách: thêm IP đó vào `AllowedHosts`, hoặc giữ URL theo tên DNS và trỏ tên tới IP bằng `curl.exe --resolve <tên>:443:<IP>`.
  Proxy phía trước (không khuyến nghị với phương án A) phải chuyển tiếp nguyên Host của máy khách.
- Trên IIS với binding theo tên, http.sys đã chặn các trường hợp này trước khi tới ứng dụng (bảng đầu mục). Vì vậy thay đổi chủ yếu có tác dụng ở phương án C.
- **NOT VERIFIED:** HTTP/2 với `:authority` rỗng; proxy chuyển tiếp Host rỗng; IIS thật; HTTP/1.0 đi qua http.sys.

## 9. Bản trước TASK-034: chưa có đăng nhập và phân quyền

> Cập nhật 25/12/2026: mục này chỉ còn đúng với các bản **trước** `accept/TASK-034`. ADR-002 đã APPROVED; đăng nhập, phân quyền (TASK-034) và nhật ký kiểm toán (TASK-035) đã nghiệm thu, xem mục 6.5.
> Giới hạn mạng bên dưới vẫn áp dụng cho tới go-live (ADR-002 PO-A7) và khi phải rollback về bản trước TASK-034.

Mọi người truy cập được địa chỉ ứng dụng đều có thể tạo, sửa, lưu trữ Study, nhập dữ liệu, chạy phân tích và tải báo cáo;
không có nhật ký kiểm toán theo người dùng. Trong khi chờ ADR:

- Chỉ mở cổng ứng dụng trong VLAN/subnet sản xuất cần dùng (tường lửa Windows hoặc ACL mạng).
- Không công bố ra Internet hoặc mạng khách.
- Có thể bật Windows Authentication ở IIS như biện pháp kiểm soát truy cập tạm thời. Đây là thay đổi kiến trúc, cần ADR trước.

## 10. Danh mục kiểm tra trước khi đưa lên máy chủ

- [ ] Snapshot nguồn khớp manifest đã nghiệm thu; build 0 lỗi/0 cảnh báo; test toàn bộ PASS, 0 SKIP.
- [ ] (TASK-037, QS-1) Build/publish từ **clone sạch** của tag (hoặc sau `git clean -xfd`), `git status --porcelain` rỗng (mục 2).
- [ ] (TASK-034/035) Bản có đăng nhập lần đầu: đã sao lưu `predeploy`; `create-admin` mã 0 với đúng chuỗi kết nối Production; đăng nhập được, đã đổi mật khẩu lần đầu; có ít nhất 2 Quản trị; `/Audit` có `System.AuthEnabled` (mục 6.5).
- [ ] (TASK-034) `MSA_ADMIN_PASSWORD` không còn trong biến môi trường máy, người dùng hay App Pool; `Authentication__*`, `RateLimiting__*` (nếu đặt) hợp lệ, log khởi động không có lỗi cấu hình.
- [ ] `dotnet list package --vulnerable --include-transitive` không có gói lỗ hổng.
- [ ] Gói là bản `dotnet publish`; có `wwwroot\**\*.gz`/`*.br`; đã ghi SHA-256 của gói.
- [ ] `ASPNETCORE_ENVIRONMENT=Production`; gói không có `appsettings.Development.json` và `.pdb` ở **cả** gói web và `tools\MSA.Backup-<phiên bản>` (P-20 quét cả hai từ DEV-FIX-069; xóa bản cũ còn sót trên máy chủ).
- [ ] Chuỗi kết nối tuyệt đối tới thư mục CSDL ngoài thư mục ứng dụng; tài khoản dịch vụ có quyền Modify. Chuỗi kết nối có `;Default Timeout=30`.
- [ ] Một tiến trình ghi CSDL: IIS Maximum Worker Processes = 1, Disable Overlapped Recycle = True (hoặc Docker một replica); không đặt `Database__WriteGate__Guard` (mục 6.1).
- [ ] (DEV-FIX-032A) App Pool đúng bảng mục 7.2, gồm **Load User Profile = True**, Idle Time-out = 0, Start Mode = AlwaysRunning.
- [ ] (DEV-FIX-032A) Quyền NTFS đặt theo mục 7.3 (`icacls` cho `D:\MSAData`, `D:\MSAData\keys`, `D:\MSALogs`, `E:\MSABackup`); biến môi trường ở cấp App Pool, không trong `web.config` (mục 6).
- [ ] (DEV-FIX-069) `D:\Apps\MSA` đã bỏ kế thừa: `icacls D:\Apps\MSA\releases\<phiên bản>` chỉ có Administrators, SYSTEM (F), `IIS AppPool\MSA` và tài khoản sao lưu (RX), không có `Users`/`Authenticated Users`/`Everyone`; `Test-MsaPublishPackage.ps1 -AppRoot D:\Apps\MSA` H-35..H-37 PASS.
- [ ] (DEV-FIX-032A) Chỉ dùng 443 và HTTP → HTTPS đã chạy: đặt `Cookies__SecurePolicy=Always`, recycle, kiểm cookie antiforgery có `Secure` (mục 6).
- [ ] Biến `AllowedHosts` liệt kê đủ tên máy chủ/IP người dùng dùng (mặc định chỉ localhost); Host lạ trả 400 (trang tiếng Việt "Địa chỉ truy cập không hợp lệ"); nhật ký EF Core ở mức Warning.
- [ ] Phông PDF tồn tại (xuất thử một báo cáo PDF sau khi triển khai).
- [ ] (TASK-036) Header bảo mật kiểm bằng `curl.exe` theo mục 8.2 (trang, tệp tĩnh, `/healthz`):
  - `Content-Security-Policy` bằng đúng chuỗi ở mục 8.1, không có `'unsafe-inline'`;
  - có `Permissions-Policy`, `X-Content-Type-Options`, `X-Frame-Options`, `Referrer-Policy`;
  - mỗi header **đúng một lần**, không có `Content-Security-Policy-Report-Only`.

  IIS ở cấp site và cấp máy chủ không có `customHeaders` nào ngoài `<remove name="X-Powered-By" />`. HTTPS hoạt động nếu đã có chứng chỉ.
- [ ] Đã chạy sao lưu đầu tiên và diễn tập khôi phục ([backup-restore.md](backup-restore.md)).
- [ ] Kiểm tra trình duyệt: CSS/JS tải đủ (DevTools → Network, kích thước khác 0, gồm `js/pages/*.js` và `css/report-preview.css`); Console không có vi phạm CSP ("Refused to …").
- [ ] (TASK-032) `DataProtection__KeysPath` và `Logging__File__Path` đã đặt; log khởi động **không** có Warning "Chưa cấu hình …"; thư mục khóa/log chỉ App Pool + Administrators.
- [ ] (TASK-032) `GET https://<tên DNS>/healthz` → `200 Healthy`; giám sát gọi mỗi phút.
- [ ] (DEV-FIX-067) Giám sát và healthcheck của bộ cân bằng tải (nếu có) gửi `Host` đúng một tên trong `AllowedHosts`, dùng HTTP/1.1 (mục 6.4, 8.3); thử `Host:` rỗng → 400 trang tiếng Việt.
- [ ] (TASK-032) Log tệp `msa-yyyyMMdd.log` có dòng khởi động, đọc đúng tiếng Việt; log không có dòng "Thiếu tệp tĩnh trong webroot".
- [ ] (TASK-032) Qua HTTPS: header `Strict-Transport-Security: max-age=86400` (sau 2 tuần ổn định đặt `Hsts__MaxAgeDays=365`); cookie antiforgery có `secure`.
- [ ] (TASK-032) `web.config` trong thư mục site là bản của gói (`maxAllowedContentLength=30000000`, `removeServerHeader`); biến môi trường đặt ở cấp App Pool.
- [ ] (TASK-032) Sao lưu "trước triển khai": `MSA.Backup backup --kind predeploy …` mã thoát 0 ([backup-restore.md](backup-restore.md) §2–3).
- [ ] Không có công cụ ngoài nào ghi trực tiếp vào CSDL khi ứng dụng chạy (mục 6.1).
- [ ] (TASK-033) Máy chủ có tính năng **Application Initialization** (`Web-AppInit`); site `MSA` có `preloadEnabled=true` (mục 7.2); recycle App Pool, không mở trang: log khởi động xuất hiện trong ≤ 1 phút.
- [ ] (TASK-033) `Install-MsaIisServer.ps1 -CheckOnly` 0 FAIL; chạy thật hai lần, lần 2 không đổi gì; `Test-MsaPublishPackage.ps1 -ApplicationHostConfig …` 0 FAIL.
- [ ] (TASK-033, DEV-FIX-067) `releases\<phiên bản>\App_Data` không có, hoặc có nhưng rỗng (không có tệp). Bản từ DEV-FIX-067 không cần thư mục này (mục 7.3).
  Log khởi động không có "Chưa cấu hình …" (biến môi trường App Pool đã áp) và không có dòng Critical "Không tạo được thư mục CSDL" (mục 4).
- [ ] (TASK-033) Tác vụ `\MSA\Backup-*` đã đăng ký, `Backup-Verify` mã 0; `Test-MsaHealth.ps1` mã 0 ([monitoring.md](monitoring.md)).
- [ ] (TASK-033) `Qr__Enabled=false` ở App Pool tới khi có tên DNS cố định (ADR-007 Phần C).
- [ ] (TASK-033) Danh mục đầy đủ có chỗ ký: [go-live-checklist.md](go-live-checklist.md).

## 10a. Diễn tập TASK-033 và đối chiếu ADR-004 §9 (27/12/2026)

Môi trường: máy phát triển Windows 11 Pro 10.0.26300, 12 nhân, **không có IIS** (W3SVC), không quyền Administrator. Thay thế: IIS Express 10
(ANCM V2 in-process, `applicationHost.config` riêng trong thư mục tạm, chứng chỉ phát triển của IIS Express đã gắn sẵn ở http.sys 44300–44399) và
Kestrel với chứng chỉ do CA diễn tập cấp (tệp PFX, **không** cài vào kho chứng chỉ; tên `msa-drill.test` qua `curl --resolve`, không sửa `hosts`).
CSDL: bản sao CSDL QC-TASK-022 (105 MB, 6 migration) trong thư mục tạm; không đụng `App_Data` thật. Gói: `main` = `83cf76e` và `accept/TASK-041`.

| ADR-004 §9 | Kết quả cục bộ | Cần máy chủ thật |
|---|---|---|
| 3. Recycle khi form đang mở → gửi form thành công | **Đạt cục bộ (Kestrel):** đăng nhập, mở form Tạo Study, dừng và khởi động lại tiến trình, POST token cũ → 302 tạo được; khóa Data Protection bảo vệ DPAPI, giữ nguyên tệp | Recycle App Pool IIS thật |
| 4. 9 MiB / 29 MB → 413 tiếng Việt; 31 MB → lỗi IIS; tệp hợp lệ 1,9 MB nhập được | **Đạt cục bộ (IIS Express in-process):** 9 MiB 413 tiếng Việt (424 ms), 29 MB 413 tiếng Việt (525 ms), 31 MB **413.1** của IIS (không phải 404.13), tệp 1.950.007 B → xem trước 10.000/10.000 dòng hợp lệ. Kestrel: 9 MiB, 29 MB, 31 MB đều 413 tiếng Việt | IIS thật từ máy khách |
| 5. HTTPS hợp lệ trên Edge/Chrome máy khác; HTTP → 443; HSTS; cookie `Secure` | **Đạt một phần:** chuỗi chứng chỉ CA diễn tập xác thực bằng curl (`--cacert`, cần `--ssl-no-revoke` vì CA không có CRL) và Node (TLS 1.3, `authorized=true`); HTTP → 307 HTTPS (Kestrel và IIS Express); `Strict-Transport-Security: max-age=86400` chỉ qua HTTPS; cookie `secure; samesite=strict; httponly`; mỗi header bảo mật đúng một lần | Chứng chỉ CA nội bộ, Edge/Chrome trên máy khác |
| 6. `AllowedHosts`: tên đúng 200, `evil.example` 400 | **Đạt cục bộ:** Kestrel `msa-drill.test` 200, `evil.example`/`127.0.0.1`/`localhost` 400 trang tiếng Việt; IIS Express: http.sys 400 (mục 8.3) | Tên DNS thật |
| 7. `/healthz` 200; 503 khi đổi tên CSDL hoặc khóa ghi thư mục log | **Đạt một phần:** 200 bình thường; Deny (W,AD) trên thư mục log → 503, gỡ → 200. Đổi tên CSDL khi ứng dụng chạy **không làm được** trên Windows (tệp đang mở, "Device or resource busy"); trường hợp thiếu tệp CSDL do test tự động TASK-032 phủ | Như cục bộ |
| 8. Sao lưu tự động 1 tuần; mỗi bản `integrity_check=ok`, SHA-256; RTO ≤ 1 giờ | **Đạt một phần:** sao lưu trực tuyến khi có tải ghi (29 lưu + 29 phân tích trong 30 s, 0 lỗi, ghi max 67 ms) 1,6–2,0 s cho 106 MB, `integrity_check=ok`, SHA-256 trong nhật ký; xoay vòng mô phỏng 10 ngày intraday + 20 ngày daily → còn 7 ngày / 14 bản, không còn `.sha256` mồ côi; XML 5 tác vụ hợp lệ (COM `Schedule.Service`), **không đăng ký**; RTO kỹ thuật **38 s** (dừng → khôi phục → khởi động → kiểm chức năng đạt) | Task Scheduler chạy đủ 1 tuần bằng tài khoản dịch vụ, NAS |
| 9. Rollback: bản trước chạy trên CSDL sau migration của bản mới | **Đạt cục bộ:** `accept/TASK-041` chạy trên CSDL đã migrate bởi `main` (14 migration, 20 trigger), kiểm chức năng đạt; rollback có khôi phục `predeploy` cũng đạt | IIS thật |
| 10. PDF trên máy chủ đúng dấu tiếng Việt | **Đạt cục bộ:** PDF nhúng phông Arial (tập con), bảng ToUnicode có 31 ký tự tiếng Việt có dấu (`đưảầậằếể…`) | Máy chủ thật, kiểm bằng mắt |
| (11) restore bị từ chối khi ứng dụng nhàn rỗi; cảnh báo nhiều tiến trình | **Đạt một phần:** `restore` khi ứng dụng chạy → mã 3 "CSDL đang được mở bởi tiến trình khác"; tiến trình thứ hai cùng CSDL → Warning "Phát hiện nhiều tiến trình cùng dùng CSDL" | ApplicationPoolIdentity, tài khoản sao lưu riêng, `Database__WriteGate__Enabled=false` |
| (12) `preloadEnabled`: recycle không request → log khởi động ≤ 1 phút | **Đạt cục bộ (IIS Express):** khởi động không có request → ứng dụng chạy sau ~2,6 s (Application Initialization gửi `GET /`) | Recycle App Pool IIS thật |

PERF-05 (ADR-003 §9 mục 2) qua IIS Express in-process HTTPS, máy khách cùng máy, 60 s mỗi mức, mọi VU chung tài khoản `drill.eng` (nới
`RateLimiting__GlobalPermitsPerMinute`, `RateLimiting__LoginPermitLimit`, `RateLimiting__AnalysisConcurrencyPerUser` cho phép đo):
10 VU 12.660 thao tác 0 lỗi, ghi p95 248 ms / max 391 ms; 25 VU 14.026 thao tác 0 lỗi, ghi p95 346 ms / max 801 ms (ngưỡng ≤ 1 s đạt);
50 VU 12.454 thao tác 0 lỗi, ghi p95 788 ms / max 1.651 ms (ngưỡng p95 ≤ 2 s, max ≤ 5 s đạt); 0 "database is locked". **NOT VERIFIED:** LAN, nhiều máy khách, máy chủ thật.
