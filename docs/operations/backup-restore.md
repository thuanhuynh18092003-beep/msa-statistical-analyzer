# Sao lưu và khôi phục CSDL SQLite (BẢN NHÁP)

> security-devops, TASK-027, 05/12/2026. Chưa được duyệt. Quy trình đã diễn tập trên CSDL cô lập ở máy phát triển;
> **NOT VERIFIED** trên máy chủ nhà máy.
>
> Cập nhật 21/12/2026 (developer, TASK-032, chờ Independent QC): công cụ chính thức `tools\MSA.Backup` (ADR-004 §4.7, PO-T7) thay cho
> `sqlite3.exe`; lịch/giữ lại/RPO/RTO theo PO-T3 đã duyệt; mục 2–5 viết lại. Lịch Task Scheduler, NAS, giám sát: **NOT VERIFIED** (TASK-033).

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
| `MSA.Backup restore --backup <bản sao> --database <tệp .db>` | Khôi phục khi ứng dụng **đã dừng** (mục 5). |

- Mã thoát: **0** đạt; **1** bản sao/CSDL không hợp lệ; **2** sai tham số; **3** lỗi khi chạy (không thấy CSDL, CSDL đang mở khi khôi phục, lỗi I/O).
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
- Task Scheduler, tài khoản dịch vụ sao lưu riêng (đọc `D:\MSAData`, Modify `E:\MSABackup`), "Run whether user is logged on or not":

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

   Công cụ: đối chiếu SHA-256 với tệp `.sha256` (nếu có) → chép bản sao ra tệp tạm và kiểm tra → **từ chối nếu CSDL đích còn đang được mở**
   (ứng dụng chưa dừng; mã thoát 3, không đổi gì) → chuyển `msa-analyzer.db`, `-wal`, `-shm` hiện tại vào `D:\MSAData\_before_restore_<thời điểm>\`
   (**không xóa**) → đặt bản khôi phục vào chỗ, bật WAL, kiểm tra lại. Bản sao gốc không bị sửa.
4. Kiểm quyền NTFS của `D:\MSAData\msa-analyzer.db` cho `IIS AppPool\MSA` (tệp mới chép kế thừa quyền thư mục).
5. Khởi động ứng dụng (xóa `app_offline.htm`/khởi động App Pool). Nếu bản sao cũ hơn phiên bản ứng dụng, migration bổ sung tự chạy — xem log.
6. Kiểm tra chức năng: `/healthz` = `Healthy`, mở `/Studies`, `/Dashboard`, một trang Kết quả, xuất một báo cáo PDF, lưu thử một thay đổi.
7. Ghi biên bản: lý do, bản sao dùng (tên, SHA-256), khoảng dữ liệu bị mất (từ thời điểm sao lưu tới sự cố), thời gian khôi phục (so với RTO 1 giờ),
   người thực hiện. Thư mục `_before_restore_*` giữ tới khi xác nhận không cần.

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
