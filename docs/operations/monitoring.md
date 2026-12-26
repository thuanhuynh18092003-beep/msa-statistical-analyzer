# Giám sát cơ bản MSA Statistical Analyzer

> **Trạng thái: bản chính thức — chờ Project Owner duyệt** (security-devops, TASK-033, 27/12/2026). ADR-004 §4.6.
> Công cụ giám sát của nhà máy (Zabbix, PRTG, SCOM…) chưa biết (**PO-T6**). Tới khi IT nối công cụ đó, hai script trong `scripts\deploy`
> ghi kết quả vào Windows Event Log để IT/quản trị đọc. Đã chạy thử trên máy phát triển (IIS Express); **trên máy chủ thật NOT VERIFIED**.
>
> Cập nhật 27/12/2026 (security-devops, DEV-FIX-069, chờ Independent QC): sửa BUG-069 — M-07 đọc log ở chế độ chia sẻ khi ứng dụng đang ghi,
> mỗi mục kiểm chạy riêng (lỗi một mục không dừng script); §1, §3, §4.

## 1. Cái cần theo dõi

| Mục | Nguồn | Ngưỡng cảnh báo | Script |
|---|---|---|---|
| M-01 Ứng dụng sống | `GET https://<tên DNS>/healthz` (ẩn danh, chỉ `Healthy` 200 / `Unhealthy` 503; kiểm mở CSDL và ghi thư mục log) | Khác 200 hai lần liên tiếp | `Test-MsaHealth.ps1` |
| M-02 Chứng chỉ HTTPS | Chứng chỉ máy chủ trả qua TLS | Còn < 30 ngày (WARN), hết hạn (FAIL) | `Test-MsaHealth.ps1` |
| M-03 Dung lượng ổ | Ổ CSDL, ổ log, ổ sao lưu | Trống < 20% | `Test-MsaHealth.ps1` |
| M-04 Tệp `-wal` | `D:\MSAData\msa-analyzer.db-wal` | > 500 MB (checkpoint 23:30 không chạy được, hoặc giao dịch đọc dài) | `Test-MsaHealth.ps1` |
| M-05 Tuổi bản sao | `E:\MSABackup\backup-log.txt` | Bản `OK` mới nhất > 4 giờ trong ca (RPO, PO-T3) | `Test-MsaHealth.ps1` |
| M-06 Lỗi ứng dụng | Event Log Application: `IIS AspNetCore Module V2`, `.NET Runtime` (1026 của `w3wp.exe`/`MSA.*`; 1000 của logger), `MSA.Monitor` | Có Error trong 60 phút | `Test-MsaHealth.ps1` |
| M-07 Tranh chấp CSDL | Log ứng dụng hôm nay: `msa-yyyyMMdd.log` và tệp xoay theo cỡ `msa-yyyyMMdd_NNN.log` (đọc chia sẻ, không chặn ứng dụng ghi) | Có "Phát hiện nhiều tiến trình cùng dùng CSDL" hoặc "database is locked"; không đọc được tệp → WARN | `Test-MsaHealth.ps1` |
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
- Mỗi mục M-01..M-07 chạy riêng (DEV-FIX-069): lỗi không lường trước của một mục thành kết quả của mục đó (M-01, M-02: FAIL; M-03..M-07: WARN),
  script luôn chạy tới dòng "Tổng", luôn thử ghi Event Log 3310 khi có FAIL và luôn trả mã thoát đúng. Trước DEV-FIX-069, `-LogDir` khi ứng dụng đang
  chạy làm script dừng với IOException (mã 1, không có "Tổng", không ghi Event Log) — BUG-069.
- Script chỉ đọc. Không cần quyền Administrator; tài khoản chạy cần đọc `E:\MSABackup\backup-log.txt` và `D:\MSALogs`.
- M-06 trên máy chủ dùng chung với ứng dụng .NET khác sẽ đếm cả sự kiện 1000 của các ứng dụng đó (sự kiện logger không ghi tên tiến trình). Máy chủ MSA nên chỉ chạy MSA.

## 4. Kết quả chạy thử TASK-033 (máy phát triển, 27/12/2026)

- Dương tính: M-01 200, M-02 chứng chỉ còn 1702 ngày, M-04 0 MB, M-05 0,1 giờ, M-07 0/0 → mã 0. M-03 WARN (ổ C: máy phát triển trống 1,6%, đúng).
  M-06 WARN: hàng chục Error `.NET Runtime` của tiến trình test khác trên máy phát triển (bộ lọc 1026 theo tên tiến trình bổ sung trong lượt này).
- Âm tính: dừng ứng dụng → M-01 FAIL (`curl: (7) … Could not connect`), M-02 FAIL → mã 1.
- `Test-MsaBackupStatus`: dương tính mã 0; sửa `.sha256` → FAIL; bản cũ hơn ngưỡng → FAIL; ghi đè 40 KB giữa tệp bản sao → SHA-256 lệch nhật ký và `verify` mã 1 → FAIL.
- Bằng chứng: `Report_progress\TASK-033\Test_Evidence\monitor\`, `backup\B6*`.

## 4a. Chạy lại sau DEV-FIX-069 (máy phát triển, 27/12/2026, ứng dụng Kestrel đang chạy và giữ log hôm nay mở ghi)

| Ca | Kết quả |
|---|---|
| Bản cũ (`6bb667e`), `-LogDir`, ứng dụng chạy | IOException ở M-07, không có "Tổng", mã 1 (tái hiện BUG-069) |
| Bản mới, cùng tham số khối `Monitor` (`-BaseUrl -DatabasePath -LogDir -BackupDir -EventLogSource MSA.Monitor`), 3 lượt | M-07 PASS "Log hôm nay (1 tệp): … 0, 0, 0", "Tổng: 0 FAIL, 2 WARN" (M-02 http, M-06 sự kiện của tiến trình khác trên máy dùng chung), mã 0 ×3 |
| Thêm tệp xoay `msa-yyyyMMdd_001.log` có "database is locked" | M-07 WARN (2 tệp, 1 lần), mã 0; thêm `-WarnAsError` → mã 1 và thử ghi Event Log |
| Tệp `_001` bị tiến trình khác khóa độc quyền | M-07 WARN "không đọc được: msa-…_001.log (…)", vẫn có "Tổng", mã 0 |
| Ứng dụng dừng | M-01 FAIL, M-07 PASS, "Tổng: 1 FAIL", thử ghi Event Log, mã 1 |
| Ứng dụng chạy từ gói chỉ Read & Execute (ACL DEV-FIX-069) | M-07 PASS, mã 0 |

Ghi Event Log thật: **NOT VERIFIED** (máy phát triển không có nguồn `MSA.Monitor`; script ghi WARN "Không ghi được Event Log: The source was not found…"
và giữ mã thoát). Bằng chứng: `Report_progress\TASK-033\DEV-FIX-069\Test_Evidence\monitor\`.

## 5. Chưa có / NOT VERIFIED

- Nối công cụ giám sát của IT (PO-T6), cảnh báo qua email/SMS.
- Ghi Event Log thật (máy phát triển không tạo nguồn `MSA.Monitor` vì cần Administrator; khi chưa có nguồn, script ghi WARN "Không ghi được Event Log" vào nhật ký của nó và vẫn trả mã thoát đúng).
- Giám sát từ máy khác trong LAN (`/healthz` qua tên DNS và tường lửa).
