# Giám sát cơ bản MSA Statistical Analyzer

> **Trạng thái: bản chính thức — chờ Project Owner duyệt** (security-devops, TASK-033, 27/12/2026). ADR-004 §4.6.
> Công cụ giám sát của nhà máy (Zabbix, PRTG, SCOM…) chưa biết (**PO-T6**). Tới khi IT nối công cụ đó, hai script trong `scripts\deploy`
> ghi kết quả vào Windows Event Log để IT/quản trị đọc. Đã chạy thử trên máy phát triển (IIS Express); **trên máy chủ thật NOT VERIFIED**.

## 1. Cái cần theo dõi

| Mục | Nguồn | Ngưỡng cảnh báo | Script |
|---|---|---|---|
| M-01 Ứng dụng sống | `GET https://<tên DNS>/healthz` (ẩn danh, chỉ `Healthy` 200 / `Unhealthy` 503; kiểm mở CSDL và ghi thư mục log) | Khác 200 hai lần liên tiếp | `Test-MsaHealth.ps1` |
| M-02 Chứng chỉ HTTPS | Chứng chỉ máy chủ trả qua TLS | Còn < 30 ngày (WARN), hết hạn (FAIL) | `Test-MsaHealth.ps1` |
| M-03 Dung lượng ổ | Ổ CSDL, ổ log, ổ sao lưu | Trống < 20% | `Test-MsaHealth.ps1` |
| M-04 Tệp `-wal` | `D:\MSAData\msa-analyzer.db-wal` | > 500 MB (checkpoint 23:30 không chạy được, hoặc giao dịch đọc dài) | `Test-MsaHealth.ps1` |
| M-05 Tuổi bản sao | `E:\MSABackup\backup-log.txt` | Bản `OK` mới nhất > 4 giờ trong ca (RPO, PO-T3) | `Test-MsaHealth.ps1` |
| M-06 Lỗi ứng dụng | Event Log Application: `IIS AspNetCore Module V2`, `.NET Runtime` (1026 của `w3wp.exe`/`MSA.*`; 1000 của logger), `MSA.Monitor` | Có Error trong 60 phút | `Test-MsaHealth.ps1` |
| M-07 Tranh chấp CSDL | Log ứng dụng hôm nay | Có "Phát hiện nhiều tiến trình cùng dùng CSDL" hoặc "database is locked" | `Test-MsaHealth.ps1` |
| Sao lưu đạt | `backup-log.txt`, `.sha256`, `MSA.Backup verify` | Bản mới nhất > 24 giờ, SHA-256 lệch, `verify` khác 0, dòng `LOI` mới | `Test-MsaBackupStatus.ps1` (tác vụ `\MSA\Backup-Verify` 06:30) |
| Tác vụ sao lưu | `Microsoft-Windows-TaskScheduler/Operational` | Event 201 có `ResultCode` khác 0; 322; 329 | Công cụ giám sát (bật "Enable All Tasks History") |

## 2. Event Log nguồn `MSA.Monitor`

`Install-MsaIisServer.ps1` tạo nguồn (bước 7). Mã sự kiện:

| ID | Mức | Ý nghĩa |
|---|---|---|
| 3300 | Information | `Test-MsaBackupStatus` đạt |
| 3301 | Error | `Test-MsaBackupStatus` có FAIL (thông điệp liệt kê mục lỗi) |
| 3310 | Error | `Test-MsaHealth` có FAIL (hoặc có WARN khi chạy với `-WarnAsError`); thông điệp liệt kê mục FAIL/WARN |

Cho công cụ giám sát cảnh báo khi có 3301 hoặc 3310 trong nhật ký `Application`, nguồn `MSA.Monitor`.

## 3. Chạy định kỳ

```powershell
# Tác vụ do IT tạo (tài khoản đọc được D:\MSALogs, E:\MSABackup và Event Log), mỗi 15 phút:
powershell.exe -NoProfile -ExecutionPolicy Bypass -File D:\Apps\MSA\ops\Test-MsaHealth.ps1 -BaseUrl https://<tên DNS> `
  -DatabasePath D:\MSAData\msa-analyzer.db -LogDir D:\MSALogs -BackupDir E:\MSABackup -EventLogSource MSA.Monitor
```

- Mã thoát 0 khi không có FAIL (WARN không đổi mã, trừ khi `-WarnAsError`).
- Script chỉ đọc. Không cần quyền Administrator; tài khoản chạy cần đọc `E:\MSABackup\backup-log.txt` và `D:\MSALogs`.
- M-06 trên máy chủ dùng chung với ứng dụng .NET khác sẽ đếm cả sự kiện 1000 của các ứng dụng đó (sự kiện logger không ghi tên tiến trình). Máy chủ MSA nên chỉ chạy MSA.

## 4. Kết quả chạy thử TASK-033 (máy phát triển, 27/12/2026)

- Dương tính: M-01 200, M-02 chứng chỉ còn 1702 ngày, M-04 0 MB, M-05 0,1 giờ, M-07 0/0 → mã 0. M-03 WARN (ổ C: máy phát triển trống 1,6%, đúng).
  M-06 WARN: hàng chục Error `.NET Runtime` của tiến trình test khác trên máy phát triển (bộ lọc 1026 theo tên tiến trình bổ sung trong lượt này).
- Âm tính: dừng ứng dụng → M-01 FAIL (`curl: (7) … Could not connect`), M-02 FAIL → mã 1.
- `Test-MsaBackupStatus`: dương tính mã 0; sửa `.sha256` → FAIL; bản cũ hơn ngưỡng → FAIL; ghi đè 40 KB giữa tệp bản sao → SHA-256 lệch nhật ký và `verify` mã 1 → FAIL.
- Bằng chứng: `Report_progress\TASK-033\Test_Evidence\monitor\`, `backup\B6*`.

## 5. Chưa có / NOT VERIFIED

- Nối công cụ giám sát của IT (PO-T6), cảnh báo qua email/SMS.
- Ghi Event Log thật (máy phát triển không tạo nguồn `MSA.Monitor` vì cần Administrator; khi chưa có nguồn, script ghi WARN "Không ghi được Event Log" vào nhật ký của nó và vẫn trả mã thoát đúng).
- Giám sát từ máy khác trong LAN (`/healthz` qua tên DNS và tường lửa).
