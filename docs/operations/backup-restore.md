# Sao lưu và khôi phục CSDL SQLite (BẢN NHÁP)

> security-devops, TASK-027, 05/12/2026. Chưa được duyệt. Quy trình đã diễn tập trên CSDL cô lập ở máy phát triển;
> **NOT VERIFIED** trên máy chủ nhà máy.

## 1. Vì sao không được sao chép tệp thô

Ứng dụng mở SQLite ở chế độ **WAL** (`PRAGMA journal_mode = 'wal'`). Một CSDL đang chạy gồm ba tệp:
`msa-analyzer.db`, `msa-analyzer.db-wal`, `msa-analyzer.db-shm`. Giao dịch đã commit có thể chỉ nằm trong `-wal` cho tới lần checkpoint.

- Chỉ chép tệp `.db` → có thể mất các giao dịch còn nằm trong `-wal`.
- Chép cả ba tệp trong lúc ứng dụng đang ghi → có thể được bộ tệp không nhất quán (hỏng).
- Lần diễn tập 05/12/2026 thấy `-wal` lớn tới 105 MB khi có tải. Lần chép thô thử nghiệm không mất dữ liệu
  vì WAL đã checkpoint trước khi chép; điều đó **không** chứng minh chép thô là an toàn.

Tham khảo: SQLite "How To Corrupt An SQLite Database File", mục 1.2 và 1.3; "SQLite Backup API"; lệnh `VACUUM INTO`.

## 2. Các cách sao lưu an toàn

| Cách | Khi nào dùng | Ghi chú |
|---|---|---|
| A. Sao lưu trực tuyến bằng Online Backup API | Ứng dụng vẫn chạy | Đã diễn tập: 167 MB trong 1,7 s khi có 5 người dùng ảo đang ghi, phía người dùng 0 lỗi |
| B. `VACUUM INTO 'đích.db'` | Ứng dụng vẫn chạy | Bản sao gọn (đã nén khoảng trống); cần SQLite ≥ 3.27 |
| C. Sao lưu nguội | Có thể dừng ứng dụng vài phút | Dừng ứng dụng → SQLite checkpoint khi đóng kết nối cuối → chép `.db` (và `-wal`/`-shm` nếu còn) → khởi động lại |

### A/B. Công cụ

Máy chủ cần một trong hai công cụ sau. Cài công cụ lên máy chủ phải được Project Owner chấp thuận:

1. `sqlite3.exe` (bản CLI chính thức từ sqlite.org, một tệp duy nhất):

   ```powershell
   $src = 'D:\MSAData\msa-analyzer.db'
   $dst = "E:\MSABackup\msa-analyzer_$(Get-Date -Format yyyyMMdd_HHmmss).db"
   & 'C:\Tools\sqlite3.exe' $src ".timeout 60000" ".backup '$dst'"      # cách A
   # hoặc: & 'C:\Tools\sqlite3.exe' $src ".timeout 60000" "VACUUM INTO '$dst'"   # cách B
   ```

2. Một công cụ .NET nhỏ dùng `Microsoft.Data.Sqlite` (`SqliteConnection.BackupDatabase`). Mã đã được dùng khi diễn tập nằm ở
   `D:\thuancoder\Report_progress\TASK-027\Security_Performance\Test_Evidence\harness\Program.cs` (lớp `Backup`).
   Nếu muốn đưa vào repo dưới dạng công cụ chính thức thì giao `developer`, trong phạm vi một TASK riêng.

### C. Sao lưu nguội trên IIS (khi phương án IIS được duyệt)

```powershell
# 1) Đưa ứng dụng ngoại tuyến: tạo app_offline.htm trong thư mục ứng dụng (ANCM sẽ dừng tiến trình)
Set-Content 'D:\Apps\MSA\app_offline.htm' '<h1>Đang bảo trì sao lưu, vui lòng quay lại sau vài phút.</h1>'
Start-Sleep -Seconds 15
# 2) Chép CSDL (cả -wal/-shm nếu còn sót)
$stamp = Get-Date -Format yyyyMMdd_HHmmss
New-Item -ItemType Directory "E:\MSABackup\$stamp" | Out-Null
Copy-Item 'D:\MSAData\msa-analyzer.db*' "E:\MSABackup\$stamp\"
# 3) Đưa ứng dụng trực tuyến lại
Remove-Item 'D:\Apps\MSA\app_offline.htm'
```

## 3. Lịch, nơi lưu và thời gian giữ (đề xuất, chờ Project Owner duyệt)

- Hằng ngày vào cuối ca (ví dụ 23:30) bằng Windows Task Scheduler, chạy dưới một tài khoản dịch vụ có quyền đọc thư mục CSDL và quyền ghi thư mục sao lưu.
- Thêm một bản sao lưu ngay trước mỗi lần triển khai phiên bản mới, vì migration chạy tự động khi ứng dụng khởi động.
- Giữ 14 bản hằng ngày, 8 bản hằng tuần, 12 bản hằng tháng.
- Lưu ở ổ vật lý khác ổ chứa CSDL, và đẩy thêm một bản ra ngoài máy chủ (NAS/thư mục chia sẻ được sao lưu của IT).
  Thư mục sao lưu chỉ cấp quyền cho quản trị: bản sao chứa toàn bộ dữ liệu đo.
- Mục tiêu đề xuất: RPO ≤ 24 giờ, RTO ≤ 1 giờ.

## 4. Kiểm tra mỗi bản sao lưu (bắt buộc)

Một bản sao chỉ được tính là hợp lệ khi qua đủ các bước sau:

```powershell
$b = 'E:\MSABackup\msa-analyzer_20261205_233102.db'
& 'C:\Tools\sqlite3.exe' $b "PRAGMA integrity_check;"                 # phải in: ok
& 'C:\Tools\sqlite3.exe' $b "SELECT COUNT(*) FROM pragma_foreign_key_check;"   # phải là 0
& 'C:\Tools\sqlite3.exe' $b "SELECT MAX(MigrationId) FROM __EFMigrationsHistory;"
& 'C:\Tools\sqlite3.exe' $b "SELECT COUNT(*) FROM AnalysisStudies; SELECT COUNT(*) FROM GrrAnalysisRuns; SELECT COUNT(*) FROM ArrAnalysisRuns;"
Get-FileHash $b -Algorithm SHA256                                      # ghi vào nhật ký sao lưu
```

Ghi nhật ký sao lưu gồm thời điểm, đường dẫn, kích thước, SHA-256, kết quả `integrity_check`, số Study và số lần phân tích.
Số dòng không được giảm bất thường so với bản trước, vì ứng dụng chỉ lưu trữ mềm.

## 5. Khôi phục

1. Xác định bản sao cần khôi phục và kiểm tra lại nó theo mục 4.
2. Dừng ứng dụng (`app_offline.htm` hoặc dừng App Pool/dịch vụ).
3. **Giữ lại CSDL hiện tại** (không xóa): đổi tên thư mục hoặc chép `msa-analyzer.db*` sang `D:\MSAData\_before_restore_<thời điểm>\`.
4. Xóa `msa-analyzer.db-wal` và `-shm` cũ khỏi thư mục CSDL. Nếu để lại, chúng có thể được áp lên bản khôi phục.
5. Chép bản sao vào `D:\MSAData\msa-analyzer.db`; kiểm quyền NTFS cho tài khoản dịch vụ.
6. Khởi động ứng dụng. Kiểm tra nhật ký khởi động: nếu bản sao cũ hơn phiên bản ứng dụng thì migration bổ sung sẽ chạy.
7. Kiểm tra chức năng: mở `/Studies`, `/Dashboard`, một trang Kết quả, xuất một báo cáo PDF.
8. Ghi biên bản: lý do, bản sao dùng, khoảng dữ liệu bị mất (từ thời điểm sao lưu tới sự cố), người thực hiện.

## 6. Diễn tập khôi phục

- Diễn tập hằng quý trên một máy hoặc thư mục cô lập, không bao giờ trên CSDL đang dùng.
  Chạy gói publish với `ConnectionStrings__AnalyzerDatabase` trỏ vào bản sao rồi làm bước 7 ở mục 5.
- Kết quả diễn tập ngày 05/12/2026 (máy phát triển, CSDL cô lập):
  - Sao lưu trực tuyến bằng Online Backup API trong lúc có tải ghi: 166.879.232 B, 1.687 ms.
    `integrity_check=ok`, `foreign_key_check` 0 dòng, 6 migration, 12.376 Study, 1.115.270 đánh giá AR&R.
  - Chạy bản publish trên bản sao: không phải migrate; `/Studies`, `/Dashboard`, Lịch sử GR&R, Worksheet AR&R đều trả 200;
    xuất PDF trả 200 (89.604 B).
  - Bằng chứng: `Test_Evidence\operations\OPS-backup-restore.txt`.
