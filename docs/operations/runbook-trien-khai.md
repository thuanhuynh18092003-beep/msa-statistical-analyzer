# Sổ tay triển khai MSA Statistical Analyzer trên IIS (staging và Production)

> **Trạng thái: bản chính thức — chờ Project Owner duyệt** (security-devops, TASK-033, 27/12/2026).
> Áp dụng ADR-004 (APPROVED 07/12/2026, bổ sung 21/12 và 26/12/2026), ADR-002, ADR-003. Script ở `scripts\deploy\` của repo.
> Đã diễn tập trên máy phát triển (IIS Express in-process + Kestrel, CSDL bản sao trong thư mục tạm). **IIS thật, máy chủ nhà máy,
> chứng chỉ CA nội bộ, Task Scheduler, NAS, mạng LAN: NOT VERIFIED** (xem mục 9).

Tài liệu liên quan: [deployment.md](deployment.md) (giải thích từng khóa cấu hình, App Pool, NTFS, HTTPS, header),
[backup-restore.md](backup-restore.md) (sao lưu, khôi phục), [go-live-checklist.md](go-live-checklist.md) (danh mục ký trước khi mở cho người dùng),
[monitoring.md](monitoring.md) (giám sát), [thong-tin-can-nha-may.md](thong-tin-can-nha-may.md) (thông tin nhà máy phải cung cấp trước).

## 1. Bộ script `scripts\deploy`

Mọi script chạy bằng Windows PowerShell 5.1, ghi nhật ký UTF-8 (tham số `-LogFile`, mặc định trong `<AppRoot>\deploy-logs\`), trả mã thoát 0 khi đạt.
Các script thay đổi máy chủ hỗ trợ `-WhatIf` (in kế hoạch, không đổi gì) và chạy lại nhiều lần cho cùng kết quả.

| Script | Việc làm | Chạy ở đâu, quyền |
|---|---|---|
| `Build-MsaRelease.ps1` | Clone sạch tag → kiểm `git status` rỗng → manifest nguồn so với SHA-256 nghiệm thu → build Release 0 lỗi/0 cảnh báo → test toàn bộ (đếm từ .trx) → quét gói lỗ hổng → publish web + `MSA.Backup` → kiểm tĩnh gói → `publish-manifest.txt`, `release-info.txt` → `MSA-<phiên bản>.zip` + `.sha256` | Máy build có .NET SDK 10, Git. Người dùng thường |
| `Test-MsaPublishPackage.ps1` | Kiểm tĩnh gói (P-01..P-29: `web.config` ANCM V2 in-process, `stdoutLogEnabled=false`, `maxAllowedContentLength=30000000`, không `.pdb`, không CSDL, có `.gz/.br`…) và, với `-ApplicationHostConfig`, cấu hình IIS (H-01..H-34: App Pool, biến môi trường, `preloadEnabled`, binding HTTPS, `maxConnections`, module AppInit/ANCM, header cấp máy chủ) | Bất kỳ; đọc `applicationHost.config` cần Administrator |
| `Install-MsaIisServer.ps1` | Dựng máy chủ: kiểm trước P-00..P-17 → thư mục + junction `current` → App Pool `MSA` → biến môi trường App Pool → NTFS (ADR-004 §7.3) → site, `preloadEnabled`, binding, `maxConnections` → gắn chứng chỉ SNI (`netsh http add sslcert`) → nguồn Event Log `MSA.Monitor` → khởi động, kiểm tĩnh. `-CheckOnly` chỉ kiểm trước | Máy chủ, Administrator |
| `Deploy-MsaRelease.ps1` | Kiểm SHA-256 gói và từng tệp → `releases\<phiên bản>` → sao lưu `predeploy` (bắt buộc đạt) → dừng App Pool → đổi junction `current`, `tools\MSA.Backup` → (lần đầu) `create-admin` → khởi động → `/healthz` 200, ứng dụng ghi đúng CSDL, trang đăng nhập có đúng một CSP, tệp tĩnh nén → `deploy-log.txt` → giữ 3 bản | Máy chủ, Administrator |
| `Invoke-MsaRollback.ps1` | Quay về bản trước: (A) không khôi phục dữ liệu, hoặc (B) `-RestoreBackup <bản predeploy> -ConfirmDataLoss` | Máy chủ, Administrator |
| `Register-MsaBackupTasks.ps1` | Tạo 5 tác vụ Task Scheduler `\MSA\Backup-Intraday/Daily/Weekly/Monthly/Verify` từ XML (không chạy chồng, giới hạn 1 giờ, chạy bù khi lỡ giờ, quyền thấp nhất). `-ExportXmlPath` chỉ xuất XML để IT duyệt | Máy chủ, Administrator; cần mật khẩu tài khoản sao lưu |
| `Test-MsaBackupStatus.ps1` | Bản OK mới nhất trong `backup-log.txt` đủ mới, SHA-256 khớp nhật ký và `.sha256`, `MSA.Backup verify` đạt, không có dòng `LOI` gần đây. Ghi Event Log 3300 (đạt) / 3301 (lỗi) | Tác vụ `Backup-Verify` 06:30, tài khoản sao lưu |
| `Test-MsaHealth.ps1` | M-01 `/healthz`, M-02 hạn chứng chỉ, M-03 dung lượng ổ, M-04 cỡ `-wal`, M-05 tuổi bản sao, M-06 Event Log, M-07 log ứng dụng. Event Log 3310 | Giám sát / IT, mỗi 5–15 phút |
| `msa-server.example.psd1` | Mẫu tham số cho bốn script trên. Chép thành `msa-<môi trường>.psd1`, điền theo [thong-tin-can-nha-may.md](thong-tin-can-nha-may.md). Không ghi mật khẩu vào tệp | — |

Đặt bộ script cùng tag đã triển khai vào `D:\Apps\MSA\ops\` (chỉ Administrators ghi được; tài khoản sao lưu đọc/chạy được).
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

- Kết quả đạt khi: manifest khớp, build 0/0, test `<tổng>/<tổng>` PASS, 0 không chạy, 0 gói lỗ hổng, kiểm tĩnh 0 FAIL. Thiếu một điều kiện → dừng, không có zip.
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
