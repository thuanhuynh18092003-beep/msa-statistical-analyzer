# Tài liệu vận hành — MSA Statistical Analyzer

> **Trạng thái: bản chính thức — chờ Project Owner duyệt** (security-devops, TASK-033, 27/12/2026). Thay bản nháp TASK-027 (05/12/2026).
> Kiến trúc triển khai theo ADR-004 (APPROVED 07/12/2026): IIS in-process, một App Pool một tiến trình, SQLite trên ổ cục bộ, `MSA.Backup`.
> Thông tin nhà máy còn thiếu (PO-T1, PO-T2, PO-T6, tên DNS cho QR) ở [thong-tin-can-nha-may.md](thong-tin-can-nha-may.md).

| Tài liệu | Nội dung |
|---|---|
| [runbook-trien-khai.md](runbook-trien-khai.md) | Sổ tay từng bước bằng bộ script `scripts\deploy`: chuẩn bị máy chủ, build gói, dựng IIS, triển khai lần đầu (`create-admin`), cập nhật, rollback, sao lưu tự động, giám sát |
| [go-live-checklist.md](go-live-checklist.md) | Danh mục ký trước khi mở cho người dùng, gồm các mục ADR-004 §9 phải đo lại trên máy chủ thật |
| [deployment.md](deployment.md) | Giải thích chi tiết: build/publish, cấu hình Production và từng khóa, content root/CSDL, phông PDF, App Pool và `preloadEnabled`, NTFS, HTTPS và header, Host rỗng/sai dạng, danh mục kiểm tra, kết quả diễn tập TASK-033 (§10a) |
| [backup-restore.md](backup-restore.md) | Sao lưu SQLite ở chế độ WAL an toàn bằng `MSA.Backup`, lịch và thời gian giữ, tác vụ Task Scheduler, kiểm sao lưu hằng ngày, khôi phục, diễn tập và RTO đo được |
| [monitoring.md](monitoring.md) | Giám sát cơ bản: `/healthz`, chứng chỉ, ổ đĩa, WAL, tuổi bản sao, Event Log, log ứng dụng; nguồn Event Log `MSA.Monitor` |
| [thong-tin-can-nha-may.md](thong-tin-can-nha-may.md) | Thông tin nhà máy cần cung cấp: máy chủ, tên DNS và CA nội bộ, tài khoản sao lưu, NAS, công cụ giám sát |
| [qr-printing-integration-notes.md](qr-printing-integration-notes.md) | (TASK-038) Ghi chú tích hợp in tem QR. Bản đầu là tem web/PDF; `Qr:Enabled=false` tới khi có tên DNS cố định |
| [sca-thu-vien-js.md](sca-thu-vien-js.md) | (TASK-037) Quét thành phần JS bundle cục bộ |

## Trạng thái ADR-004 §9 (mục 3–12) sau TASK-033

| Mục | Cục bộ (máy phát triển, IIS Express/Kestrel) | Máy chủ thật |
|---|---|---|
| 3 Recycle khi form mở | Đạt (Kestrel khởi động lại tiến trình) | NOT VERIFIED |
| 4 Giới hạn 9 MiB / 29 MB / 31 MB, tệp 1,9 MB | Đạt (IIS Express in-process; 31 MB → IIS 413.1) | NOT VERIFIED |
| 5 HTTPS, HSTS, cookie `Secure` | Đạt một phần (CA diễn tập, curl/Node) | NOT VERIFIED (CA nội bộ, trình duyệt máy khác) |
| 6 `AllowedHosts` | Đạt | NOT VERIFIED |
| 7 `/healthz` 200/503 | Đạt một phần (503 khi khóa thư mục log; đổi tên CSDL đang mở không làm được trên Windows) | NOT VERIFIED |
| 8 Sao lưu 1 tuần, RTO | Đạt một phần (sao lưu trực tuyến, xoay vòng mô phỏng, XML tác vụ, RTO 38 s); không đăng ký tác vụ | NOT VERIFIED |
| 9 Rollback trên CSDL đã migrate | Đạt | NOT VERIFIED |
| 10 PDF tiếng Việt | Đạt (Arial nhúng, ToUnicode có chữ có dấu) | NOT VERIFIED |
| 11 restore khi pool nhàn rỗi; nhiều tiến trình | Đạt một phần (mã 3 khi ứng dụng chạy; Warning nhiều tiến trình) | NOT VERIFIED |
| 12 `preloadEnabled` | Đạt (IIS Express khởi động ứng dụng không cần request) | NOT VERIFIED |

Chi tiết số liệu: [deployment.md](deployment.md) §10a. Bằng chứng: `D:\thuancoder\Report_progress\TASK-033\Test_Evidence\`.

## Những điều chưa được kiểm chứng (NOT VERIFIED)

- IIS thật (W3SVC/WAS): máy phát triển không có IIS, không được cài khi chưa có đồng ý. Đặc biệt: WAS áp biến môi trường App Pool (IIS Express không áp).
- Chứng chỉ CA nội bộ, tên DNS thật, trình duyệt Edge/Chrome trên máy khác, mạng LAN, tường lửa.
- Danh tính `IIS AppPool\MSA`, tài khoản dịch vụ sao lưu, ACL dưới các danh tính đó.
- Task Scheduler chạy đủ lịch 1 tuần, chép ra NAS, công cụ giám sát của IT, ghi Event Log nguồn `MSA.Monitor`.
- PERF-05 qua LAN với nhiều máy khách.
