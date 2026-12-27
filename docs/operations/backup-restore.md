# Sao lưu và khôi phục CSDL SQLite

> **Trạng thái: bản chính thức — chờ Project Owner duyệt** (security-devops, TASK-033, 27/12/2026). Thay bản nháp TASK-027.
> TASK-033: tác vụ Task Scheduler tạo bằng `scripts\deploy\Register-MsaBackupTasks.ps1` (mục 3.1), kiểm sao lưu hằng ngày bằng
> `Test-MsaBackupStatus.ps1` (mục 3.2), khôi phục kèm quay phiên bản bằng `Invoke-MsaRollback.ps1` (mục 5.1), kết quả diễn tập và RTO đo được (mục 6).
> Máy chủ nhà máy, tài khoản dịch vụ, lịch chạy đủ 1 tuần, NAS: **NOT VERIFIED**.
>
> Lịch sử: security-devops, TASK-027, 05/12/2026 (bản nháp đầu, diễn tập trên CSDL cô lập ở máy phát triển).
>
> Cập nhật 21/12/2026 (developer, TASK-032, chờ Independent QC): công cụ chính thức `tools\MSA.Backup` (ADR-004 §4.7, PO-T7) thay cho
> `sqlite3.exe`; lịch/giữ lại/RPO/RTO theo PO-T3 đã duyệt; mục 2–5 viết lại. Lịch Task Scheduler, NAS, giám sát: **NOT VERIFIED** (TASK-033).
>
> Cập nhật 21/12/2026 (developer, DEV-FIX-032A, chờ Independent QC): `restore` nhận biết ứng dụng còn chạy qua tệp `<tên CSDL>.instance` (BUG-039),
> bắt buộc có `.sha256` (SR-032-04), hoàn tác khi lỗi giữa chừng (SR-032-05); quyền tài khoản sao lưu (SR-032-01); tác vụ Task Scheduler (SR-032-09).
>
> Cập nhật 21/12/2026 (developer, TASK-040, chờ Independent QC; ADR-003 §4.5.10, ADR-004 §4.7): ứng dụng ghi tệp `.instance` **bất kể** công tắc
> cổng ghi, nên dấu hiệu (b) của `restore` có cả khi `Database__WriteGate__Enabled=false` (bỏ lưu ý cũ ở mục 5); `restore` vào CSDL đích chỉ đọc
> hoặc không có quyền ghi báo lỗi tiếng Việt, không để lại `.restoring` (mục 5).
>
> Cập nhật 21/12/2026 (developer, DEV-FIX-040A, chờ Independent QC; BUG-042/043/044): khôi phục được từ bản sao mang thuộc tính chỉ đọc (chép từ
> CD/USB/NAS) — CSDL sau khôi phục không còn chỉ đọc; kiểm quyền ghi tệp CSDL và **thư mục** CSDL trước khi chép bản sao; mọi lỗi sau khi đã chuyển
> tệp đều hoàn tác; lỗi bất ngờ báo tiếng Việt, mã 3 (mục 2, 5).
>
> Cập nhật 27/12/2026 (solution-architect, sau khi nghiệm thu DEV-FIX-067; Đề xuất — điều phối viên duyệt theo ủy quyền Project Owner). Mục 5, theo BUG-045:
> - `restore` kiểm quyền xóa **trước khi chép** bản sao;
> - khi thiếu quyền xóa, có thể còn một tệp `.restoring` **0 byte** (không chứa dữ liệu) và công cụ báo rõ tệp này;
> - công cụ cảnh báo khi còn sót tệp tạm;
> - nguyên nhân lỗi quyền được tách rõ;
> - bỏ ghi chú "BUG-045 OPEN".
>
> Mục 5 bước 5: ứng dụng tự chuyển CSDL sang WAL khi khởi động (BUG-071).

## 1. Vì sao không được sao chép tệp thô

Ứng dụng mở SQLite ở chế độ **WAL** (`PRAGMA journal_mode = 'wal'`). Một CSDL đang chạy gồm ba tệp:
`msa-analyzer.db`, `msa-analyzer.db-wal`, `msa-analyzer.db-shm`. Giao dịch đã commit có thể chỉ nằm trong `-wal` cho tới lần checkpoint.

- Chỉ chép tệp `.db` → có thể mất các giao dịch còn nằm trong `-wal`.
- Chép cả ba tệp trong lúc ứng dụng đang ghi → có thể được bộ tệp không nhất quán (hỏng).
- Lần diễn tập 05/12/2026 thấy `-wal` lớn tới 105 MB khi có tải. Lần chép thô thử nghiệm không mất dữ liệu
  vì WAL đã checkpoint trước khi chép; điều đó **không** chứng minh chép thô là an toàn.

Tham khảo: SQLite "How To Corrupt An SQLite Database File", mục 1.2 và 1.3; "SQLite Backup API"; lệnh `VACUUM INTO`.

## 2. Công cụ `MSA.Backup` (TASK-032)

Công cụ console .NET trong repo (`tools\MSA.Backup`, chỉ dùng `Microsoft.Data.Sqlite` đã có trong solution). Publish riêng:

```powershell
dotnet publish .\tools\MSA.Backup -c Release -o .\artifacts\publish\MSA.Backup   # chép sang D:\Apps\MSA\tools\MSA.Backup\
```

| Lệnh | Việc làm |
|---|---|
| `MSA.Backup backup --database <tệp .db> --target <thư mục> [--kind intraday\|daily\|weekly\|monthly\|predeploy] [--keep N] [--checkpoint]` | Sao lưu **trực tuyến** (Online Backup API, một bước, ảnh nhất quán; ứng dụng vẫn ghi được nhờ WAL) → kiểm tra bản sao → SHA-256 → nhật ký → xoay vòng bản cũ **cùng loại**. `--checkpoint`: `PRAGMA wal_checkpoint(TRUNCATE)` trên nguồn sau khi bản sao đạt (bản đêm, ADR-003 §4.2). |
| `MSA.Backup verify --file <tệp>` | Kiểm tra một bản sao/CSDL, in SHA-256. |
| `MSA.Backup restore --backup <bản sao> --database <tệp .db> [--allow-missing-sha256]` | Khôi phục khi ứng dụng **đã dừng** (mục 5). Bắt buộc có tệp `<bản sao>.sha256` khớp; `--allow-missing-sha256` cho phép thiếu tệp đó (in `CẢNH BÁO`). |

- Mã thoát: **0** đạt; **1** bản sao/CSDL không hợp lệ; **2** sai tham số; **3** lỗi khi chạy (không thấy CSDL, ứng dụng còn chạy khi khôi phục,
  thiếu `.sha256`, lỗi I/O, thiếu quyền, lỗi không mong đợi — khi khôi phục lỗi giữa chừng công cụ đã hoàn tác, xem mục 5). Mã 2 chỉ dành cho
  lỗi gõ lệnh (kèm dòng "Chạy 'MSA.Backup --help'…"); lỗi phát sinh trong lúc chạy luôn là mã 3 (DEV-FIX-040A).
  Task Scheduler/giám sát coi mã khác 0 là lỗi.
- Nguồn mở ở chế độ `ReadWrite` không tạo tệp: đường dẫn CSDL sai thì báo lỗi, **không** tạo CSDL rỗng.
- Bản sao: `<thư mục>\msa-analyzer_<loại>_<yyyyMMdd_HHmmss>.db` (giờ địa phương), kèm `….db.sha256` (định dạng `HASH  tên-tệp`). Bản sao giữ chế độ WAL
  như CSDL gốc. Bản sao không đạt kiểm tra được đổi tên `….db.invalid` (giữ lại để điều tra), **không** xoay vòng lần đó.
- Kiểm tra mỗi bản sao (mục 4) chạy tự động; số dòng bảng chính giảm so với bản OK trước → in `CẢNH BÁO` (ứng dụng chỉ lưu trữ mềm) nhưng bản sao vẫn hợp lệ.
- Nhật ký `<thư mục>\backup-log.txt` (UTF-8, phân cách tab): thời điểm, `OK`/`LOI`, loại, tệp, kích thước, SHA-256, `integrity_check`,
  `foreign_key_check`, migration cuối, số dòng (`AnalysisStudies`, `GrrAnalysisRuns`, `ArrAnalysisRuns`, `ReportRecords`), thời gian (ms), ghi chú.
- Công cụ là tác nhân **ngoài cổng ghi** của ứng dụng: sao lưu chỉ đọc nên không chặn ghi; `--checkpoint` cần khóa ghi ngắn (ứng dụng có thể log
  Warning "tác nhân ngoài cổng ghi" nếu trùng lúc ghi — chấp nhận được cho lần chạy 23:30). Không dùng công cụ ngoài nào khác để **ghi** vào CSDL
  khi ứng dụng chạy ([deployment.md](deployment.md) §6.1).

`VACUUM INTO` và sao lưu nguội (dừng ứng dụng, chép `msa-analyzer.db*`) vẫn là phương án dự phòng; với sao lưu nguội trên IIS dùng `app_offline.htm`:

```powershell
Set-Content 'D:\Apps\MSA\current\app_offline.htm' '<h1>Đang bảo trì sao lưu, vui lòng quay lại sau vài phút.</h1>'
Start-Sleep -Seconds 15
$stamp = Get-Date -Format yyyyMMdd_HHmmss
New-Item -ItemType Directory "E:\MSABackup\cold_$stamp" | Out-Null
Copy-Item 'D:\MSAData\msa-analyzer.db*' "E:\MSABackup\cold_$stamp\"
Remove-Item 'D:\Apps\MSA\current\app_offline.htm'
```

## 3. Lịch, nơi lưu, thời gian giữ, RPO/RTO (PO-T3, ADR-004 §4.7)

- **RPO ≤ 4 giờ** trong ca (06:00–22:00), ≤ 24 giờ ngoài ca; **RTO ≤ 1 giờ** (khôi phục bản gần nhất trên cùng máy chủ).
- Task Scheduler, tài khoản dịch vụ sao lưu riêng, "Run whether user is logged on or not" (cách tạo: mục 3.1).
  **Tài khoản sao lưu cần Modify trên `D:\MSAData`**, không chỉ quyền đọc (DEV-FIX-032A, SR-032-01): SQLite ở chế độ WAL phải tạo/ghi `-wal`, `-shm`
  khi mở CSDL; `--checkpoint` cần khóa ghi; `restore` chuyển tệp trong thư mục đó. Chỉ có quyền đọc thì sao lưu thất bại
  `SQLite 14: unable to open database file` (mã thoát 3) mỗi khi ứng dụng dừng, và bước checkpoint 23:30 luôn lỗi. Cần thêm Modify `E:\MSABackup`.
  Lệnh `icacls`: [deployment.md](deployment.md) §7.3.

| Giờ | Lệnh | Giữ lại (mặc định của công cụ) |
|---|---|---|
| 10:00, 14:00, 18:00, 22:00 | `backup --kind intraday` | 7 ngày |
| 23:30 hằng ngày | `backup --kind daily --checkpoint` | 14 bản |
| 23:45 Chủ nhật | `backup --kind weekly` | 8 bản |
| 23:50 ngày 1 hằng tháng | `backup --kind monthly` | 12 bản |
| Ngay trước mỗi lần triển khai | `backup --kind predeploy` | 5 bản |

  Ví dụ action: `D:\Apps\MSA\tools\MSA.Backup\MSA.Backup.exe backup --database D:\MSAData\msa-analyzer.db --target E:\MSABackup --kind intraday`.
  Đổi số giữ lại bằng `--keep N` (với `intraday` là số ngày).
- Nơi lưu: `E:\MSABackup\` (ổ vật lý khác) + sao chép hằng ngày ra NAS/thư mục được IT sao lưu (**PO-T6 chưa có thông tin — NOT VERIFIED**).
  Thư mục sao lưu chỉ Administrators và tài khoản sao lưu: bản sao chứa toàn bộ dữ liệu đo. Không sao lưu thư mục khóa Data Protection.
- Giám sát (ADR-004 §4.6): mã thoát của tác vụ; dòng `LOI`/`CẢNH BÁO` mới trong `backup-log.txt`; tuổi của bản `OK` mới nhất (> 4 giờ trong ca → cảnh báo).
- Khi chép bản sao ra NAS, chép **kèm** tệp `….db.sha256` và `backup-log.txt` (đối chiếu chéo SHA-256; `restore` từ chối bản sao thiếu `.sha256`).

### 3.1 Tạo tác vụ Task Scheduler (DEV-FIX-032A, SR-032-09; **NOT VERIFIED** trên máy chủ thật)

**Cách chính (TASK-033):** `scripts\deploy\Register-MsaBackupTasks.ps1` tạo đủ 5 tác vụ dưới `\MSA\` từ XML, đúng các yêu cầu dưới đây:
`Backup-Intraday` (10:00, 14:00, 18:00, 22:00, giữ 7 ngày), `Backup-Daily` (23:30, `--checkpoint`, 14 bản), `Backup-Weekly` (23:45 Chủ nhật, 8 bản),
`Backup-Monthly` (23:50 ngày 1, 12 bản), `Backup-Verify` (06:30, `Test-MsaBackupStatus.ps1`, mục 3.2). Mỗi XML được kiểm bằng COM
`Schedule.Service` trước khi đăng ký; `-ExportXmlPath <thư mục>` chỉ xuất XML (IT duyệt), `-WhatIf` in kế hoạch, `-Unregister` gỡ.
Đường dẫn có dấu cách được đặt trong nháy kép. Mật khẩu tài khoản sao lưu chỉ hỏi lúc chạy (`Get-Credential`), không lưu.

```powershell
cd D:\Apps\MSA\ops
.\Register-MsaBackupTasks.ps1 -Account 'MIEN\svc-msa-backup' -BackupToolPath D:\Apps\MSA\tools\MSA.Backup\MSA.Backup.exe `
   -DatabasePath D:\MSAData\msa-analyzer.db -BackupDir E:\MSABackup -VerifyScriptPath D:\Apps\MSA\ops\Test-MsaBackupStatus.ps1
```

Diễn tập TASK-033: XML 5 tác vụ hợp lệ (`LogonType Password`, `RunLevel LeastPrivilege`, `MultipleInstancesPolicy IgnoreNew`,
`ExecutionTimeLimit PT1H`, `StartWhenAvailable`); `-WhatIf` in 4 dòng "What if"; **không đăng ký** trên máy phát triển (thay đổi hệ thống), số tác vụ
`\MSA\` trước và sau = 0. Cách tạo tay bằng `New-ScheduledTask*` bên dưới giữ để tham khảo.

Yêu cầu chung cho mọi tác vụ:

- Tài khoản dịch vụ sao lưu riêng (không dùng tài khoản cá nhân), có quyền **"Log on as a batch job"** (`secpol.msc` → Local Policies →
  User Rights Assignment), quyền NTFS theo [deployment.md](deployment.md) §7.3. Không cần "Run with highest privileges".
- "Run whether user is logged on or not"; "Start in" = thư mục công cụ `D:\Apps\MSA\tools\MSA.Backup`.
- **Không chạy chồng:** "If the task is already running: Do not start a new instance" (`MultipleInstances IgnoreNew`).
- **Giới hạn thời gian:** "Stop the task if it runs longer than: 1 hour" (`ExecutionTimeLimit` 1 giờ; một lần sao lưu thường vài giây).
- "Run task as soon as possible after a scheduled start is missed" (máy chủ khởi động lại đúng giờ chạy).

Ví dụ tác vụ trong ngày (PowerShell quyền Administrator; làm tương tự cho daily/weekly/monthly theo bảng trên):

```powershell
$tool   = 'D:\Apps\MSA\tools\MSA.Backup\MSA.Backup.exe'
$action = New-ScheduledTaskAction -Execute $tool -WorkingDirectory 'D:\Apps\MSA\tools\MSA.Backup' `
          -Argument 'backup --database D:\MSAData\msa-analyzer.db --target E:\MSABackup --kind intraday'
$triggers = '10:00','14:00','18:00','22:00' | ForEach-Object { New-ScheduledTaskTrigger -Daily -At $_ }
$settings = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Hours 1) `
            -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
$cred = Get-Credential 'MSA-SVC-BACKUP'
Register-ScheduledTask -TaskName 'MSA\Backup-Intraday' -Action $action -Trigger $triggers -Settings $settings `
  -User $cred.UserName -Password $cred.GetNetworkCredential().Password -RunLevel Limited
# Bản đêm: -Argument 'backup --database D:\MSAData\msa-analyzer.db --target E:\MSABackup --kind daily --checkpoint', trigger -Daily -At 23:30
Start-ScheduledTask -TaskName 'MSA\Backup-Intraday'; Get-ScheduledTaskInfo -TaskName 'MSA\Backup-Intraday'   # LastTaskResult phải là 0
```

**Giám sát mã thoát:** `Get-ScheduledTaskInfo … | Select LastRunTime, LastTaskResult` (0 = đạt; 1 = bản sao không hợp lệ; 2 = sai tham số;
3 = lỗi khi chạy; 267014 = bị dừng vì quá 1 giờ). Bật "Enable All Tasks History" trong Task Scheduler, rồi cho công cụ giám sát theo dõi nhật ký
`Microsoft-Windows-TaskScheduler/Operational`: Event ID **201** (Action completed) có trường `ResultCode` khác 0, ID **322** (không chạy vì tác vụ trước
còn chạy), ID **329** (bị dừng vì quá thời gian). Song song, cảnh báo khi `backup-log.txt` có dòng `LOI` mới hoặc bản `OK` mới nhất cũ hơn 4 giờ trong ca.

### 3.2 Kiểm sao lưu hằng ngày: `Test-MsaBackupStatus.ps1` (TASK-033)

Tác vụ `Backup-Verify` 06:30 (hoặc chạy tay) đọc `backup-log.txt`, lấy bản `OK` mới nhất và kiểm: tuổi ≤ `-MaxAgeHours` (mặc định 24), SHA-256 của tệp
khớp cả nhật ký và `.sha256`, `MSA.Backup verify` mã 0, không có dòng `LOI`/`CẢNH BÁO` trong `-LookbackHours`. Mã 0 đạt, 1 không đạt; với
`-EventLogSource MSA.Monitor` ghi Event Log 3300/3301 ([monitoring.md](monitoring.md)). Diễn tập: dương tính mã 0; sửa `.sha256`, đặt ngưỡng tuổi
0,001 giờ, ghi đè 40 KB giữa tệp bản sao → đều mã 1 với lý do đúng.

## 4. Kiểm tra mỗi bản sao (tự động trong `backup`, chạy tay bằng `verify`)

Một bản sao chỉ hợp lệ khi `PRAGMA integrity_check` = `ok` và `pragma_foreign_key_check` = 0 dòng. Công cụ còn in migration cuối và số dòng bảng chính:

```powershell
D:\Apps\MSA\tools\MSA.Backup\MSA.Backup.exe verify --file E:\MSABackup\msa-analyzer_daily_20261221_233000.db
# Kiểm tra: integrity_check=ok; foreign_key_check=0; migration=20261214142632_AddReportVersionHistory; AnalysisStudies=…
# KẾT QUẢ: HỢP LỆ
Get-Content E:\MSABackup\msa-analyzer_daily_20261221_233000.db.sha256    # đối chiếu SHA-256 in ra ở trên
```

Số dòng không được giảm bất thường so với bản trước, vì ứng dụng chỉ lưu trữ mềm.

## 5. Khôi phục

1. Chọn bản sao (thường là bản `OK` mới nhất trong `backup-log.txt`); `verify` lại nếu cần.
2. Dừng ứng dụng: đặt `app_offline.htm` vào `D:\Apps\MSA\current` hoặc dừng App Pool/dịch vụ. Chờ tới khi tiến trình thoát.
3. Chạy:

   ```powershell
   D:\Apps\MSA\tools\MSA.Backup\MSA.Backup.exe restore --backup E:\MSABackup\msa-analyzer_daily_20261221_233000.db --database D:\MSAData\msa-analyzer.db
   ```

   Công cụ (DEV-FIX-032A):
   - đối chiếu SHA-256 với tệp `<bản sao>.sha256`. **Thiếu tệp `.sha256` thì từ chối** (mã 3), vì không phân biệt được bản sao hỏng/bị sửa khi chép
     qua NAS. Chỉ khi đã tự đối chiếu SHA-256 của bản sao với dòng tương ứng trong `backup-log.txt` mới chạy lại với `--allow-missing-sha256`
     (công cụ in `CẢNH BÁO` kèm SHA-256 thực tế);
   - **trước khi chép**, kiểm quyền ghi tệp `msa-analyzer.db` (và `-wal`/`-shm`) và quyền tạo tệp trong thư mục `D:\MSAData` (xem gạch đầu dòng
     "từ chối nếu CSDL đích không ghi được" bên dưới) — thiếu quyền thì không chép gì (DEV-FIX-040A);
   - **kiểm quyền xóa** trong `D:\MSAData` trước khi chép (DEV-FIX-067, BUG-045). Công cụ tạo tệp tạm rỗng `msa-analyzer.db.restoring` (kiểm quyền tạo) rồi xóa ngay.
     Không xóa được (ACE Deny quyền xóa, thiếu Modify) thì công cụ dừng **trước khi chép bản sao**: mã 3, CSDL không đổi, thông điệp
     `Tài khoản đang chạy công cụ không có quyền xóa/thay tệp trong thư mục CSDL … nên không khôi phục được; chưa thay đổi gì. Cấp quyền Modify (gồm quyền xóa) …`.
     Khi đó có thể còn **một tệp `msa-analyzer.db.restoring` rỗng, 0 byte, không chứa dữ liệu**. Thông điệp nêu rõ tệp này:
     `Còn tệp tạm rỗng … (0 byte, không chứa dữ liệu) …: xóa tay sau khi cấp quyền.`
     Nếu tệp tạm bị trình quét virus giữ tạm (`IOException`), công cụ đi tiếp như trước;
   - chép bản sao ra tệp tạm `msa-analyzer.db.restoring` và kiểm tra (`integrity_check`, `foreign_key_check`). Bản sao mang thuộc tính **chỉ đọc**
     (chép từ CD/USB/NAS) vẫn dùng được: công cụ bỏ thuộc tính chỉ đọc của tệp tạm (bản sao gốc giữ nguyên), nên CSDL sau khôi phục ghi được
     (BUG-042);
   - **từ chối nếu ứng dụng còn chạy** (mã thoát 3, không đổi gì), theo hai dấu hiệu: (a) còn handle mở tệp CSDL/`-wal`; (b) tệp dấu vết tiến trình
     `D:\MSAData\msa-analyzer.instance` (ứng dụng ghi lúc khởi động và mỗi 30 s, ghi thêm `stopped=` khi dừng êm) cho thấy tiến trình ứng dụng
     trên máy này còn sống — **kể cả khi ứng dụng nhàn rỗi và pool kết nối đã nhả tệp CSDL** (BUG-039). Tiến trình ở máy khác: còn chạy nếu
     dấu vết cập nhật trong 120 s. Tệp `.instance` hỏng/không đọc được → từ chối; nếu chắc chắn ứng dụng đã dừng (ví dụ máy chủ vừa mất điện),
     đổi tên tệp `.instance` rồi chạy lại. Từ TASK-040 ứng dụng ghi tệp `.instance` **bất kể** `Database__WriteGate__Enabled` (kể cả khi tắt
     cổng ghi bằng công tắc rollback), nên dấu hiệu (b) luôn có. Ứng dụng không ghi được tệp này (quyền thư mục, antivirus) thì log Warning
     "Không ghi được tệp dấu vết tiến trình …" — khi thấy dòng đó, chỉ còn dấu hiệu (a): phải tự bảo đảm đã dừng ứng dụng (bước 2);
   - **từ chối nếu CSDL đích không ghi được** (mã 3, không đổi gì, không để lại `.restoring`): tệp `msa-analyzer.db` (hoặc `-wal`/`-shm`) có thuộc tính
     **chỉ đọc** — thường gặp khi chép tay CSDL từ đĩa CD/USB chỉ đọc — hoặc tài khoản chạy công cụ không có quyền ghi, kể cả khi quyền bị chặn ở
     **cấp thư mục** `D:\MSAData` (ACE Deny trên thư mục, kế thừa xuống tệp hoặc không — BUG-044). Thông báo nêu tên tệp CSDL hoặc thư mục và
     cách xử lý: bỏ thuộc tính chỉ đọc (`attrib -R "D:\MSAData\msa-analyzer.db"` hoặc Properties → bỏ chọn Read-only) hoặc cấp quyền Modify trên
     `D:\MSAData` cho tài khoản chạy công cụ (mục 2, `deployment.md` §7.3), rồi chạy lại. Nếu sau khi thay tệp mà CSDL vẫn không ghi được (nguồn
     chỉ đọc khác), công cụ **không** báo "Đã khôi phục" mà hoàn tác (gạch đầu dòng dưới) — tránh trường hợp ứng dụng dừng ngay khi khởi động với
     lỗi `attempt to write a readonly database`;
   - giữ khóa chặn trên tệp CSDL trong lúc chuyển tệp (ứng dụng không mở được CSDL cũ giữa chừng), chuyển `-wal`, `-shm` hiện tại vào
     `D:\MSAData\_before_restore_<thời điểm>\` (trùng giây thì thêm `_2`, `_3`…), rồi thay `msa-analyzer.db` bằng bản khôi phục trong một bước
     (`ReplaceFile`, CSDL cũ chuyển vào cùng thư mục giữ lại; **không xóa**, đường dẫn CSDL không có lúc nào vắng tệp) → bật WAL, kiểm tra lại.
     Bản sao gốc không bị sửa.
   - **lỗi giữa chừng** (ổ đầy, antivirus giữ tệp, thiếu quyền tạo `_before_restore_*`, kiểm tra sau khôi phục không đạt, CSDL sau khôi phục không
     ghi được, hoặc **bất kỳ** lỗi nào khác sau khi đã bắt đầu chuyển tệp — DEV-FIX-040A, BUG-043): công cụ **hoàn tác** — đưa CSDL cũ và
     `-wal`/`-shm` về đúng chỗ, xóa thư mục giữ lại nếu rỗng — rồi báo mã 3 với dòng "Đã hoàn tác: CSDL đích giữ nguyên…" (SR-032-05).
     Từ DEV-FIX-067 công cụ nêu đúng nguyên nhân của lỗi quyền:
     - không tạo được `_before_restore_*`: báo "không có quyền ghi … không tạo được tệp tạm/thư mục giữ lại";
     - không chuyển hay thay được tệp: báo "không có quyền xóa/thay tệp".
     Lỗi không mong đợi xảy ra trước khi đụng tới CSDL đích được báo "Lỗi không mong đợi khi chạy lệnh restore (<loại lỗi>: …)", mã 3, CSDL không đổi.
   - ở mọi đường thoát (thành công, từ chối, lỗi; TASK-040), công cụ xóa tệp tạm `msa-analyzer.db.restoring` cùng `-wal`/`-shm`/`-journal` của nó, kể cả khi bản sao mang thuộc tính
     chỉ đọc và kể cả tệp tạm chỉ đọc còn sót từ phiên bản công cụ trước DEV-FIX-040A. Tệp này là bản chép toàn bộ dữ liệu, không được nằm lại ngoài thư mục
     sao lưu có quyền chặt.
   - Nếu dọn xong mà vẫn còn tệp tạm (ví dụ tiến trình khác giữ handle không cho xóa), kết quả có thêm dòng
     `CẢNH BÁO: còn tệp tạm … (bản chép toàn bộ dữ liệu của bản sao) … xóa tay các tệp tạm này rồi mới khởi động lại ứng dụng (backup-restore.md §5).`
     Đồng thời câu "Có thể khởi động lại ứng dụng." đổi thành "Có thể khởi động lại ứng dụng sau khi xóa tay tệp tạm nêu dưới đây." (DEV-FIX-067, BUG-045).
     Tệp rỗng 0 byte ở bước kiểm quyền xóa được báo bằng câu riêng ở gạch đầu dòng trên, không dùng dòng `CẢNH BÁO` này.

   > **Mã thoát khác 0 thì KHÔNG khởi động ứng dụng ngay.** Đọc thông báo: có "Đã hoàn tác" thì CSDL cũ đã về chỗ, có thể khởi động lại để phục vụ
   > tiếp rồi xử lý nguyên nhân. Có "HOÀN TÁC CHƯA TRỌN" hoặc không chắc: kiểm `D:\MSAData` (phải có `msa-analyzer.db`), thư mục `_before_restore_*`
   > và tệp `*.restoring`; chép tay CSDL cũ về đúng tên trước khi khởi động. Nếu khởi động khi thiếu `msa-analyzer.db`, ứng dụng sẽ tạo CSDL **rỗng**
   > và người dùng bắt đầu ghi vào đó.
   > Thông báo có dòng `CẢNH BÁO: còn tệp tạm …` (bản chép đủ dữ liệu) hoặc `Còn tệp tạm rỗng …` (0 byte): xóa tay tệp đó bằng tài khoản Administrator
   > rồi mới khởi động ứng dụng.
4. Kiểm quyền NTFS của `D:\MSAData\msa-analyzer.db` cho `IIS AppPool\MSA` (tệp mới chép kế thừa quyền thư mục).
5. Khởi động ứng dụng (xóa `app_offline.htm`/khởi động App Pool). Nếu bản sao cũ hơn phiên bản ứng dụng, migration bổ sung tự chạy — xem log.
   CSDL chưa ở chế độ WAL (ví dụ bản dự phòng tạo bằng `VACUUM INTO`) được ứng dụng chuyển sang WAL khi khởi động, kèm một dòng log Information (DEV-FIX-067, BUG-071; [deployment.md](deployment.md) §6.5.1).
6. Kiểm tra chức năng: `/healthz` = `Healthy`, mở `/Studies`, `/Dashboard`, một trang Kết quả, xuất một báo cáo PDF, lưu thử một thay đổi.
7. Ghi biên bản: lý do, bản sao dùng (tên, SHA-256), khoảng dữ liệu bị mất (từ thời điểm sao lưu tới sự cố), thời gian khôi phục (so với RTO 1 giờ),
   người thực hiện. Thư mục `_before_restore_*` giữ tới khi xác nhận không cần.

- **BUG-045 (CLOSED ở DEV-FIX-067, 27/12/2026).** Khi thiếu quyền xóa trong `D:\MSAData`, công cụ không còn để lại bản chép dữ liệu `.restoring`; nhiều nhất còn một tệp rỗng 0 byte, và tệp này được báo.
  Bằng chứng: QC-DEV-FIX-067, ca C1/C2/C5 chỉ còn `.restoring` 0 B, trong khi bản trước còn 262.144 B.
  Vẫn kiểm sau mỗi lần khôi phục: `Get-ChildItem D:\MSAData -Filter *.restoring*`; có tệp thì xóa bằng tài khoản Administrator.
  `MSA.Backup` bản trước DEV-FIX-067 (ví dụ còn trong `tools\` của phiên bản cũ) vẫn giữ hành vi cũ, vì vậy khôi phục bằng bản công cụ mới nhất.
- Trên **IIS Express** (chỉ dùng cho diễn tập), đặt `app_offline.htm` làm `iisexpress.exe` tự thoát sau ~2 s (đã checkpoint WAL). Trên IIS thật, `app_offline.htm`
  chỉ dừng ứng dụng, worker process/App Pool vẫn còn (NOT VERIFIED); `Invoke-MsaRollback.ps1`/`Deploy-MsaRelease.ps1` dừng hẳn App Pool.

### 5.1 Khôi phục kèm quay phiên bản (TASK-033)

Khi phải khôi phục bản `predeploy` vì bản mới làm hỏng dữ liệu: `scripts\deploy\Invoke-MsaRollback.ps1 -RestoreBackup <bản sao> -ConfirmDataLoss -ToVersion <bản trước>`
làm bước 2–5 ở trên (dừng App Pool, `MSA.Backup restore` phải mã 0, đổi `current`, tạo `App_Data` rỗng (cách né BUG-067 cho bản cũ, xem [deployment.md](deployment.md) §7.3), khởi động, `/healthz` 200, kiểm ứng dụng ghi đúng CSDL)
và ghi `deploy-log.txt`. Thiếu `-ConfirmDataLoss` → từ chối, không đổi gì. Script **không** làm bước 4 (kiểm quyền NTFS của tệp CSDL sau khôi phục),
bước 6 (kiểm chức năng ngoài `/healthz`) và bước 7 (biên bản): ba bước này vẫn làm tay (QS-33-7). Xem [runbook-trien-khai.md](runbook-trien-khai.md) §6.

## 6. Diễn tập khôi phục

- Diễn tập hằng quý trên một máy hoặc thư mục cô lập, không bao giờ trên CSDL đang dùng.
  Chạy gói publish với `ConnectionStrings__AnalyzerDatabase` trỏ vào bản sao rồi làm bước 7 ở mục 5.
- Kết quả diễn tập ngày 05/12/2026 (máy phát triển, CSDL cô lập):
  - Sao lưu trực tuyến bằng Online Backup API trong lúc có tải ghi: 166.879.232 B, 1.687 ms.
    `integrity_check=ok`, `foreign_key_check` 0 dòng, 6 migration, 12.376 Study, 1.115.270 đánh giá AR&R.
  - Chạy bản publish trên bản sao: không phải migrate; `/Studies`, `/Dashboard`, Lịch sử GR&R, Worksheet AR&R đều trả 200;
    xuất PDF trả 200 (89.604 B).
  - Bằng chứng: `Test_Evidence\operations\OPS-backup-restore.txt`.
- Kiểm chứng tự động của TASK-032 (máy phát triển, CSDL tạm cô lập): test `BackupRestoreEndToEndTests` chạy `MSA.Backup` như tiến trình riêng
  trong lúc ứng dụng nhận ghi qua HTTP → bản sao `integrity_check=ok`; khôi phục bị từ chối khi ứng dụng còn chạy; sau khi dừng, khôi phục và chạy
  lại ứng dụng trên bản khôi phục (`/healthz`, `/Studies`, `/Dashboard`, tạo Study mới đều đạt). Số liệu đo thời gian: báo cáo TASK-032.

### 6.1 Diễn tập TASK-033 (27/12/2026, máy phát triển, IIS Express in-process HTTPS, bản `main` = `83cf76e`)

CSDL diễn tập: bản sao CSDL QC-TASK-022 đã nâng cấp qua `accept/TASK-041` lên `main` (14 migration, 20 trigger, ~106 MB, chế độ WAL như CSDL thật),
trong thư mục tạm. Bằng chứng: `Report_progress\TASK-033\Test_Evidence\backup\`.

| Bước | Kết quả |
|---|---|
| B1 Sao lưu trực tuyến `daily --checkpoint` khi đang ghi (Kỹ sư MSA lưu + phân tích mỗi 1 s) | Mã 0, 1.619 ms công cụ / 1.752 ms toàn lệnh, 106.078.208 B, `integrity_check=ok`, `foreign_key_check=0`; `-wal` 1,1 MB → 0 sau checkpoint; tải ghi 29 lưu + 29 phân tích, 0 lỗi, max 67 ms (không bị chặn) |
| B1a (lượt đầu) | Bộ tạo tải không giãn nhịp chạm giới hạn 300 yêu cầu/phút/người → 429; bản sao vẫn đạt (2.136 ms). Ghi nhận để biết giới hạn tần suất áp cả cho tải tự động |
| B2 `verify` | Mã 0, "KẾT QUẢ: HỢP LỆ", SHA-256 khớp `.sha256` |
| B3 `restore` khi ứng dụng chạy | Mã 3 "CSDL đang được mở bởi tiến trình khác … Dừng ứng dụng … rồi chạy lại", CSDL không đổi |
| B4 Khôi phục có đo giờ (dừng → `restore` → khởi động → `/healthz` → kiểm chức năng hộp đen) | `restore` mã 0 (gồm kiểm tra, giữ CSDL cũ trong `_before_restore_*`); `/healthz` 200 sau 24,8 s; kiểm chức năng đạt sau **38,1 s** (RTO kỹ thuật, mục tiêu ≤ 1 giờ). Dữ liệu sau thời điểm sao lưu mất đúng như dự kiến (131 → 112 run GR&R) |
| B5 Xoay vòng 1 tuần (tệp giả có dấu thời gian 10 ngày intraday × 4, 20 ngày daily) | Sau một lần `intraday --keep 7` và `daily --keep 14`: còn 25 intraday (6 ngày × 4 + bản mới), 14 daily, 0 `.sha256` mồ côi |
| B6 `Test-MsaBackupStatus.ps1` | Mục 3.2 |
| B7 XML tác vụ | Mục 3.1 |
| Rollback B (khôi phục `predeploy` + bản trước) | 14 s, khôi phục 5,3 s; số dòng, migration (13), trigger (17) về đúng trạng thái trước triển khai; chế độ WAL giữ nguyên ([runbook-trien-khai.md](runbook-trien-khai.md) §6) |

RTO đo trên máy phát triển với CSDL ~106 MB, không gồm thời gian quyết định khôi phục, tìm bản sao, chép từ NAS và kiểm bằng tay của người dùng.
Trên máy chủ thật đo lại theo [go-live-checklist.md](go-live-checklist.md) mục D.
