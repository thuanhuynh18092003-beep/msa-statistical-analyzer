# Sổ tay triển khai MSA Statistical Analyzer trên IIS (staging và Production)

> **Trạng thái: bản chính thức — chờ Project Owner duyệt** (security-devops, TASK-033, 27/12/2026).
> Áp dụng ADR-004 (APPROVED 07/12/2026, bổ sung 21/12 và 26/12/2026), ADR-002, ADR-003. Script ở `scripts\deploy\` của repo.
> Đã diễn tập trên máy phát triển (IIS Express in-process + Kestrel, CSDL bản sao trong thư mục tạm). **IIS thật, máy chủ nhà máy,
> chứng chỉ CA nội bộ, Task Scheduler, NAS, mạng LAN: NOT VERIFIED** (xem mục 9).
>
> Cập nhật 27/12/2026 (security-devops, DEV-FIX-069, chờ Independent QC): mục 1 (nhật ký mặc định, P-18, H-35..H-37, P-19/P-20), mục 3 (Build dừng
> khi gói `MSA.Backup` còn `.pdb`), mục 4 (ACL `D:\Apps\MSA` bỏ kế thừa, BUG-070), mục 5 (triển khai đầu lỗi, QS-33-3), mục 6 (sao lưu trước khi đi tới
> bằng rollback, QS-33-4), mục 8 (`-LogDir`, BUG-069), mục 9.
>
> Cập nhật 27/12/2026 (security-devops, TASK-049, chờ Independent QC): mục 3 (hash `-ExpectedManifestSha256` theo đúng tag và phạm vi manifest,
> ADR-004 §4.10), mục 5 (Deploy kiểm `<AppRoot>\tools` trước và dọn thư mục tạm khi lỗi ở bước giải nén/kiểm gói, QS-R33-1).

Tài liệu liên quan: [deployment.md](deployment.md) (giải thích từng khóa cấu hình, App Pool, NTFS, HTTPS, header),
[backup-restore.md](backup-restore.md) (sao lưu, khôi phục), [go-live-checklist.md](go-live-checklist.md) (danh mục ký trước khi mở cho người dùng),
[monitoring.md](monitoring.md) (giám sát), [thong-tin-can-nha-may.md](thong-tin-can-nha-may.md) (thông tin nhà máy phải cung cấp trước).

## 1. Bộ script `scripts\deploy`

Mọi script chạy bằng Windows PowerShell 5.1, ghi nhật ký UTF-8 bằng tham số `-LogFile`, trả mã thoát 0 khi đạt. Nơi ghi khi **không** truyền `-LogFile` (QS-33-6):
`Deploy-MsaRelease.ps1`, `Invoke-MsaRollback.ps1` → `<AppRoot>\deploy-logs\`; `Install-MsaIisServer.ps1` → `%TEMP%\msa-install-<thời điểm>.log`;
`Build-MsaRelease.ps1` → `<OutputRoot>\<phiên bản>\build.log`; `Register-MsaBackupTasks.ps1` → `%TEMP%`; `Test-MsaPublishPackage.ps1`, `Test-MsaHealth.ps1`,
`Test-MsaBackupStatus.ps1` chỉ in ra console (và Event Log với `-EventLogSource`). Trên máy chủ nên luôn truyền `-LogFile` vào `D:\Apps\MSA\deploy-logs\`.
Các script thay đổi máy chủ hỗ trợ `-WhatIf` (in kế hoạch, không đổi gì) và chạy lại nhiều lần cho cùng kết quả.

| Script | Việc làm | Chạy ở đâu, quyền |
|---|---|---|
| `Build-MsaRelease.ps1` | Clone sạch tag → kiểm `git status` rỗng → manifest nguồn so với SHA-256 nghiệm thu → build Release 0 lỗi/0 cảnh báo → test toàn bộ (đếm từ .trx) → quét gói lỗ hổng → publish web + `MSA.Backup` → kiểm tĩnh gói → `publish-manifest.txt`, `release-info.txt` → `MSA-<phiên bản>.zip` + `.sha256` | Máy build có .NET SDK 10, Git. Người dùng thường |
| `Test-MsaPublishPackage.ps1` | Kiểm tĩnh gói (P-01..P-29: `web.config` ANCM V2 in-process, `stdoutLogEnabled=false`, `maxAllowedContentLength=30000000`, không `.pdb` ở gói web **và** gói `MSA.Backup` đi kèm (P-19/P-20, `-BackupPackagePath` hoặc tự tìm), không CSDL, có `.gz/.br`…), với `-ApplicationHostConfig` cấu hình IIS (H-01..H-34: App Pool, biến môi trường gồm `Hsts__MaxAgeDays`, `Qr__Enabled`, `preloadEnabled`, binding HTTPS, `maxConnections`, module AppInit/ANCM, header cấp máy chủ), với `-AppRoot` quyền NTFS (H-35..H-37: bỏ kế thừa, nhóm rộng và App Pool không ghi được gói) | Bất kỳ; đọc `applicationHost.config` cần Administrator |
| `Install-MsaIisServer.ps1` | Dựng máy chủ: kiểm trước P-00..P-18 (P-18: ACL hiện có) → thư mục + junction `current` → App Pool `MSA` → biến môi trường App Pool → NTFS bỏ kế thừa ở cả `<AppRoot>` ([deployment.md](deployment.md) §7.3) → site, `preloadEnabled`, binding, `maxConnections` → gắn chứng chỉ SNI (`netsh http add sslcert`) → nguồn Event Log `MSA.Monitor` → khởi động, kiểm tĩnh. `-CheckOnly` chỉ kiểm trước | Máy chủ, Administrator |
| `Deploy-MsaRelease.ps1` | Kiểm SHA-256 gói và từng tệp → `releases\<phiên bản>` → sao lưu `predeploy` (bắt buộc đạt) → dừng App Pool → đổi junction `current`, `tools\MSA.Backup` → (lần đầu) `create-admin` → khởi động → `/healthz` 200, ứng dụng ghi đúng CSDL, trang đăng nhập có đúng một CSP, tệp tĩnh nén → `deploy-log.txt` → giữ 3 bản | Máy chủ, Administrator |
| `Invoke-MsaRollback.ps1` | Quay về bản trước: (A) không khôi phục dữ liệu, hoặc (B) `-RestoreBackup <bản predeploy> -ConfirmDataLoss` | Máy chủ, Administrator |
| `Register-MsaBackupTasks.ps1` | Tạo 5 tác vụ Task Scheduler `\MSA\Backup-Intraday/Daily/Weekly/Monthly/Verify` từ XML (không chạy chồng, giới hạn 1 giờ, chạy bù khi lỡ giờ, quyền thấp nhất). `-ExportXmlPath` chỉ xuất XML để IT duyệt | Máy chủ, Administrator; cần mật khẩu tài khoản sao lưu |
| `Test-MsaBackupStatus.ps1` | Bản OK mới nhất trong `backup-log.txt` đủ mới, SHA-256 khớp nhật ký và `.sha256`, `MSA.Backup verify` đạt, không có dòng `LOI` gần đây. Ghi Event Log 3300 (đạt) / 3301 (lỗi) | Tác vụ `Backup-Verify` 06:30, tài khoản sao lưu |
| `Test-MsaHealth.ps1` | M-01 `/healthz`, M-02 hạn chứng chỉ, M-03 dung lượng ổ, M-04 cỡ `-wal`, M-05 tuổi bản sao, M-06 Event Log, M-07 log ứng dụng (đọc chia sẻ khi ứng dụng đang ghi, BUG-069). Mỗi mục lỗi riêng thành WARN/FAIL của mục đó, luôn tới dòng "Tổng". Event Log 3310 | Giám sát / IT, mỗi 5–15 phút |
| `msa-server.example.psd1` | Mẫu tham số cho bốn script trên. Chép thành `msa-<môi trường>.psd1`, điền theo [thong-tin-can-nha-may.md](thong-tin-can-nha-may.md). Không ghi mật khẩu vào tệp | — |

Đặt bộ script cùng tag đã triển khai vào `D:\Apps\MSA\ops\` (chỉ Administrators ghi được; tài khoản sao lưu đọc/chạy được — từ DEV-FIX-069 `Install-MsaIisServer.ps1`
bảo đảm điều này vì `ops` kế thừa ACL đã bỏ kế thừa của `D:\Apps\MSA`; trước đó `ops` có thể ghi được bởi `Authenticated Users` của gốc ổ, tức là mọi
người dùng đăng nhập máy chủ và App Pool có thể sửa script mà tác vụ sao lưu chạy).
Gói zip **không** chứa script vận hành: chép từ clone sạch của đúng tag đã build.

## 2. Chuẩn bị máy chủ (một lần, IT nhà máy)

1. Windows Server 2019 trở lên, ổ dữ liệu NTFS cục bộ (`D:`) và ổ sao lưu vật lý khác (`E:`). **Không** đặt CSDL trên ổ mạng.
2. Cài tính năng IIS (PowerShell Administrator). Đây là thay đổi hệ thống: chỉ IT thực hiện sau khi Project Owner/IT đồng ý.

   ```powershell
   Install-WindowsFeature Web-Server, Web-Filtering, Web-AppInit, Web-Mgmt-Console    # Web-AppInit: ADR-004 §4.1 (preloadEnabled)
   ```

3. Cài **ASP.NET Core 10 Hosting Bundle** đúng bản trong `release-info.txt` (TASK-037: 10.0.16) rồi `iisreset`. Kiểm:
   `Get-ChildItem 'C:\Program Files\dotnet\shared\Microsoft.AspNetCore.App'` có `10.0.x` và tệp
   `C:\Program Files\IIS\Asp.Net Core Module\V2\aspnetcorev2.dll` tồn tại.
4. Chứng chỉ máy chủ do CA nội bộ cấp cho tên DNS (PO-T2), nhập vào `LocalMachine\My` kèm khóa riêng; máy khách tin CA (GPO). Ghi thumbprint.
5. Tài khoản dịch vụ sao lưu (ví dụ `MIEN\svc-msa-backup`) có quyền "Log on as a batch job", không phải Administrator.
6. Tường lửa: mở 443 (và 80 nếu giữ chuyển hướng) chỉ cho VLAN người dùng ([deployment.md](deployment.md) §9). Không mở ra Internet.
7. Bản ghi DNS `msa.<miền>` → IP máy chủ (PO-T2). Tên này là gốc URL tra cứu tem QR về sau (ADR-007 Phần C), nên cố định, không đổi.

## 3. Build gói phát hành (máy build)

```powershell
cd <clone repo>\scripts\deploy
.\Build-MsaRelease.ps1 -Repository D:\git\MSA.StatisticalAnalyzer.git -Ref accept/<TASK> -Version 2027.01.05-1 `
   -WorkRoot D:\build -OutputRoot D:\releases -ExpectedManifestSha256 <SHA-256 manifest nghiệm thu>
```

- `-ExpectedManifestSha256` là hash trong hồ sơ nghiệm thu của **đúng tag** ở `-Ref`, theo phạm vi mặc định của `make-manifest.ps1` **trong tag đó**
  (TASK-049, ADR-004 §4.10; bảng ở [deployment.md](deployment.md) §2):
  - tag từ `accept/TASK-037` tới trước `accept/TASK-049` → hash "phạm vi TASK-037" (ví dụ `accept/TASK-033`: 427 tệp
    `A2BC72AB08F7CD6C6715F3301F1A0505B327D95C14E5F9580FCE2DBBA6DED3B9`);
  - tag từ `accept/TASK-049` → hash "phạm vi TASK-049" (gồm cả `scripts\`, `*.json` của test, `Fixtures\`, `.gitattributes`, `.gitignore`).
    Muốn đối chiếu tag mới với hash phạm vi TASK-037 thì thêm `-ManifestScope TASK-037`. Không truyền `-ManifestScope TASK-049` cho tag cũ
    (script trong tag cũ không có phạm vi này, Build dừng ở bước 2).
  - Lệch hash: Build dừng ở bước 2 ("Manifest lệch"), không có zip. Kiểm lại tag và hash trong hồ sơ, không thử phạm vi khác cho tới khi khớp.
- Kết quả đạt khi: manifest khớp, build 0/0, test `<tổng>/<tổng>` PASS, 0 không chạy, 0 gói lỗ hổng, kiểm tĩnh 0 FAIL. Thiếu một điều kiện → dừng, không có zip.
- Từ DEV-FIX-069, kiểm tĩnh quét `.pdb` ở cả gói `MSA.Backup` (BUG-072). Các tag tới `83cf76e` publish `MSA.Backup.pdb` nên **Build dừng ở bước 5**
  (diễn tập: `83cf76e`, manifest 388 tệp khớp, build 0/0, P-20 FAIL "thấy 1: …\MSA.Backup\MSA.Backup.pdb", không có zip). Gói phát hành đầu tiên phải dựng
  từ tag có DEV-FIX-067 (developer bỏ `.pdb` khỏi publish `MSA.Backup`).
- Chép `MSA-<phiên bản>.zip` và `.zip.sha256` sang máy chủ qua kênh nội bộ. `release-info.txt` trong zip ghi tag, commit, manifest nguồn, số test.
- Diễn tập TASK-033: `main` = `83cf76e` → 1209/1209 PASS; `accept/TASK-041` → 1191/1191 PASS; mỗi gói 326 tệp.

## 4. Dựng máy chủ IIS (lần đầu)

```powershell
cd D:\Apps\MSA\ops
$cfg = Import-PowerShellDataFile .\msa-production.psd1
$i = $cfg.Install
.\Install-MsaIisServer.ps1 @i -CheckOnly          # phải 0 FAIL. WARN P-14 (sao lưu cùng ổ CSDL) cần IT xác nhận
.\Install-MsaIisServer.ps1 @i -WhatIf             # đọc kế hoạch
.\Install-MsaIisServer.ps1 @i                     # chạy thật; chạy lại lần 2 phải không đổi gì
```

Script tạo App Pool đúng bảng [deployment.md](deployment.md) §7.2 (No Managed Code, 1 tiến trình, không chồng recycle, không recycle định kỳ,
Idle Time-out 0, Load User Profile, ApplicationPoolIdentity, AlwaysRunning), site có `preloadEnabled=true`, biến môi trường ở **App Pool**
(không ở `web.config`), gồm `Qr__Enabled=false` (ADR-007 Phần C: giữ tắt tới khi có tên DNS cố định). Site lúc này trỏ bản giữ chỗ
`releases\_placeholder` (chỉ có `app_offline.htm`).

Quyền NTFS (bước 4, DEV-FIX-069 BUG-070): `D:\Apps\MSA` và bốn thư mục dữ liệu/khóa/log/sao lưu đều **bỏ kế thừa** và chỉ có ACE theo
[deployment.md](deployment.md) §7.3. Máy chủ đã cài bằng bản script trước DEV-FIX-069: chạy lại `Install-MsaIisServer.ps1 @i` (P-18 ở `-CheckOnly` báo
"kế thừa ACL từ thư mục cha còn bật" cho `D:\Apps\MSA`; bước 4 sửa, lần chạy sau báo "ACL … đã đúng"). Kiểm: `icacls D:\Apps\MSA\releases\<phiên bản>`
không có `Users`, `Authenticated Users`, `Everyone`.

## 5. Triển khai lần đầu (CSDL mới hoặc CSDL bản cũ)

1. Nếu chuyển CSDL từ máy cũ: dừng ứng dụng cũ, sao lưu bằng `MSA.Backup backup --kind predeploy`, chép bản sao + `.sha256` sang máy chủ,
   `MSA.Backup restore --backup <bản sao> --database D:\MSAData\msa-analyzer.db`. Không chép tệp `.db` thô ([backup-restore.md](backup-restore.md) §1).
2. Triển khai và tạo Quản trị đầu tiên (mật khẩu hỏi trên console, không hiện, không ghi log; truyền cho `create-admin` qua stdin):

   ```powershell
   $d = $cfg.Deploy
   .\Deploy-MsaRelease.ps1 @d -PackageZip D:\Incoming\MSA-2027.01.05-1.zip -CreateAdminUserName quantri -CreateAdminDisplayName "Quản trị hệ thống"
   ```

   Mã 0 khi: SHA-256 khớp, 326 tệp khớp `publish-manifest.txt`, bản `predeploy` đạt, `create-admin` mã 0 (áp migration), `/healthz` 200,
   tệp `msa-analyzer.instance` cạnh CSDL vừa được ghi (ứng dụng dùng đúng CSDL), trang đăng nhập 200 với đúng một CSP.
3. Đăng nhập bằng `quantri` → đổi mật khẩu → tạo Quản trị thứ hai và tài khoản theo vai trò → `/Audit` có `System.AuthEnabled`.
4. Đăng ký sao lưu (mục 7), chạy giám sát (mục 8), làm [go-live-checklist.md](go-live-checklist.md).

**Chưa dựng máy chủ hoặc lỗi khi giải nén/kiểm gói (QS-R33-1, TASK-049).** Thiếu `<AppRoot>\releases` hoặc `<AppRoot>\tools` (chưa chạy
`Install-MsaIisServer.ps1`, mục 4) → Deploy dừng trước khi giải nén với thông báo "Thiếu thư mục …: máy chủ chưa được dựng bằng Install-MsaIisServer.ps1…",
mã khác 0, không tạo gì trong `releases\` hay `tools\`. Lỗi ở bước giải nén, kiểm `publish-manifest.txt`, kiểm tĩnh hoặc khi chuyển thư mục (trước khi
dừng ứng dụng) → Deploy dọn `releases\.incoming-<phiên bản>` và các thư mục `releases\<phiên bản>`, `tools\MSA.Backup-<phiên bản>` do chính lượt đó tạo,
nên chạy lại được với **cùng** `-Version` sau khi sửa nguyên nhân. `current`, CSDL và bản sao lưu không đổi ở cả hai trường hợp.

**Triển khai đầu lỗi (QS-33-3).** Lần đầu không có phiên bản trước để rollback: `Invoke-MsaRollback.ps1 -ToVersion _placeholder` bị từ chối (bản giữ chỗ
không có `MSA.Analyzer.Web.dll`), và từ DEV-FIX-069 Deploy in hướng dẫn này thay cho lệnh rollback. Làm tay (Administrator):

```powershell
& "$env:windir\System32\inetsrv\appcmd.exe" stop apppool /apppool.name:MSA
cmd /c rmdir D:\Apps\MSA\current                                      # chỉ gỡ junction, không xóa nội dung
cmd /c mklink /J D:\Apps\MSA\current D:\Apps\MSA\releases\_placeholder  # site về trang "Đang cài đặt"
& "$env:windir\System32\inetsrv\appcmd.exe" start apppool /apppool.name:MSA
```

Đọc log triển khai và `D:\MSALogs`, sửa nguyên nhân, triển khai lại với `-Version` mới (không ghi đè phiên bản đã có). Nếu đã có CSDL từ máy cũ và
có bản `predeploy` trong log, CSDL vẫn ở `D:\MSAData` (migration chỉ bổ sung); cần quay hẳn về dữ liệu cũ thì khôi phục bản đó theo
[backup-restore.md](backup-restore.md) §5.

> Diễn tập TASK-033: CSDL bản QC-TASK-022 (105 MB, 6 migration, 19 Study, 1.000.750 đánh giá AR&R) → triển khai `accept/TASK-041` có
> `create-admin`: 18 s, migration lên 13 (17 trigger), `integrity_check=ok`; kiểm chức năng hộp đen đạt (đăng nhập, đổi mật khẩu, Quản trị không tạo
> được Study (403), tạo Kỹ sư MSA, tạo Study, lưu, phân tích, xem trước, PDF có phông Arial, XLSX).

## 6. Cập nhật phiên bản và rollback

**Cập nhật:** như mục 5 bước 2, không có `-CreateAdmin*`. Không ghi đè phiên bản đã có (đổi tên phiên bản). Lỗi sau khi đổi junction → script in lệnh rollback.

**Rollback A — không khôi phục dữ liệu** (mặc định; migration chỉ bổ sung nên bản cũ chạy trên CSDL đã migrate):

```powershell
.\Invoke-MsaRollback.ps1 -AppRoot D:\Apps\MSA -DatabasePath D:\MSAData\msa-analyzer.db -HealthUrl https://msa.<miền>/healthz
# -ToVersion mặc định là bản "Previous" của lần triển khai gần nhất trong deploy-log.txt
```

**Rollback B — khôi phục bản `predeploy`** (dữ liệu nhập sau thời điểm triển khai **mất**; chỉ khi bản mới làm hỏng dữ liệu):

```powershell
.\Invoke-MsaRollback.ps1 -AppRoot D:\Apps\MSA -DatabasePath D:\MSAData\msa-analyzer.db -HealthUrl https://msa.<miền>/healthz `
   -ToVersion <bản trước> -RestoreBackup E:\MSABackup\msa-analyzer_predeploy_<thời điểm>.db -ConfirmDataLoss
```

Thiếu `-ConfirmDataLoss` → script từ chối, không đổi gì. Quay lại bản mới sau rollback: `Invoke-MsaRollback.ps1 -ToVersion <bản mới>`
(dùng được cho cả chiều đi tới; migration tự áp lại khi khởi động).

> **Trước khi đi tới bằng `Invoke-MsaRollback.ps1` (QS-33-4):** script rollback **không** tạo bản `predeploy` như Deploy. Sau rollback B, bước đi tới sẽ
> migrate lại CSDL, nên sao lưu trước (tài khoản có quyền Modify trên `D:\MSAData` và `E:\MSABackup`, ví dụ chạy tay tác vụ hoặc Administrator):
>
> ```powershell
> D:\Apps\MSA\tools\MSA.Backup\MSA.Backup.exe backup --database D:\MSAData\msa-analyzer.db --target E:\MSABackup --kind predeploy   # phải mã 0
> .\Invoke-MsaRollback.ps1 -AppRoot D:\Apps\MSA -DatabasePath D:\MSAData\msa-analyzer.db -HealthUrl https://msa.<miền>/healthz -ToVersion <bản mới>
> ```

> Diễn tập TASK-033 (IIS Express, CSDL bản sao): TASK-041 → `main` 83cf76e (migration TASK-042, 20 trigger) 14 s → rollback A về TASK-041
> trên CSDL đã migrate 13 s, kiểm chức năng đạt (ADR-004 §9 mục 9) → đi tới lại `main` 15 s → rollback B về TASK-041 với bản `predeploy`
> 14 s (khôi phục 5,3 s; số dòng về đúng trạng thái trước triển khai, 13 migration, 17 trigger, chế độ WAL giữ nguyên) → về lại `main` (migration
> áp lại). Mọi lượt: `integrity_check=ok`, kiểm chức năng đạt. Bằng chứng: `Report_progress\TASK-033\Test_Evidence\deploy\`, `smoke\`.

## 7. Sao lưu tự động

```powershell
$b = $cfg.Backup
.\Register-MsaBackupTasks.ps1 @b -ExportXmlPath D:\Apps\MSA\ops\tasks-xml   # IT duyệt XML trước
.\Register-MsaBackupTasks.ps1 @b -WhatIf
.\Register-MsaBackupTasks.ps1 @b                                            # hỏi mật khẩu tài khoản sao lưu
Start-ScheduledTask -TaskPath '\MSA\' -TaskName Backup-Intraday; Get-ScheduledTaskInfo -TaskPath '\MSA\' -TaskName Backup-Intraday   # LastTaskResult = 0
```

Lịch và số bản giữ: [backup-restore.md](backup-restore.md) §3. "Giữ 1 tuần" của yêu cầu TASK-033 được hiểu là bản trong ngày giữ 7 ngày; bản đêm
giữ 14, tuần 8, tháng 12 (mặc định ADR-004 §4.7). Project Owner đổi được bằng `IntradayKeepDays`/`DailyKeep`… trong `.psd1`.

## 8. Giám sát

`Test-MsaHealth.ps1` và `Test-MsaBackupStatus.ps1` ghi Event Log nguồn `MSA.Monitor`; IT nối công cụ giám sát (PO-T6) theo [monitoring.md](monitoring.md).
`-LogDir` (khối `Monitor` của `.psd1`) dùng được khi ứng dụng đang chạy từ DEV-FIX-069 (BUG-069: bản trước dừng với IOException, mã 1, không ghi Event Log).

## 9. Đã diễn tập và chưa kiểm (TASK-033, 27/12/2026)

| Hạng mục | Kết quả trên máy phát triển | Còn NOT VERIFIED |
|---|---|---|
| Build/đóng gói | 2 gói, test 1209/1209 và 1191/1191 PASS, 0 lỗ hổng | — |
| Install | `-CheckOnly` (5 FAIL đúng vì máy không có IIS), `-WhatIf` (không tạo gì), chạy thật với `appcmd` của IIS Express 3 lần: lần 2 không đổi một byte `applicationHost.config` | IIS thật: `netsh sslcert`, Event Log, ACL dưới `IIS AppPool\MSA`, `iisreset` |
| Biến môi trường App Pool | Kiểm tĩnh H-11..H-19 đạt | **IIS Express không áp `environmentVariables` của App Pool** cho ứng dụng in-process (quan sát 27/12/2026); diễn tập phải nạp biến vào tiến trình. Trên IIS thật (WAS áp biến) chưa kiểm |
| Deploy, rollback A/B, nâng cấp CSDL cũ | Đạt (mục 5, 6) | IIS thật |
| Sao lưu/khôi phục | Sao lưu trực tuyến khi có tải ghi 1,8 s (106 MB); khôi phục bị từ chối khi ứng dụng chạy (mã 3); RTO kỹ thuật 38 s | Lịch Task Scheduler 1 tuần, tài khoản dịch vụ, NAS |
| HTTPS, HSTS, AllowedHosts, giới hạn request, `/healthz` 503, preload | Đạt trên Kestrel (CA diễn tập) và IIS Express in-process (xem [deployment.md](deployment.md) §10a) | Chứng chỉ CA nội bộ, trình duyệt máy khác, recycle App Pool thật |
| PERF-05 | 10/25/50 VU 60 s qua IIS Express HTTPS: 0 lỗi; ghi p95 248/346/788 ms, max 391/801/1651 ms | LAN, nhiều máy khách, máy chủ thật |
| ACL bỏ kế thừa (DEV-FIX-069) | "Gốc ổ" mô phỏng có `Authenticated Users: Modify` kế thừa; tài khoản thử thay App Pool: trước sửa ghi được gói/`web.config`/`tools`/`ops`, sau sửa bị từ chối, dữ liệu/log/khóa vẫn ghi được; nâng cấp từ bản cũ, cài mới, chạy lại không đổi SDDL; `-WhatIf`/`-CheckOnly` không đổi SDDL và `applicationhost.config`; ứng dụng chạy từ gói chỉ RX với `App_Data` rỗng | `IIS AppPool\MSA` thật, ACL gốc ổ máy chủ nhà máy |
| Giám sát khi ứng dụng chạy (DEV-FIX-069) | `-LogDir` khi ứng dụng giữ log mở: 3/3 lượt mã 0 (bản cũ: IOException, mã 1); log xoay `_001`, khóa độc quyền, `-WarnAsError`, ứng dụng dừng: đúng thiết kế | Ghi Event Log 3310 thật (cần nguồn `MSA.Monitor`) |
| P-20 cả gói `MSA.Backup` (DEV-FIX-069) | Build `83cf76e` dừng ở P-20; Deploy gói còn `MSA.Backup.pdb` dừng trước khi đổi gì; gói bỏ `.pdb` → PASS | Build từ tag có DEV-FIX-067 |
