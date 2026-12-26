# Tài liệu vận hành — MSA Statistical Analyzer

> **Trạng thái: BẢN NHÁP** (security-devops, TASK-027, 05/12/2026). Chưa được Project Owner duyệt.
> Các mục đánh dấu **[Cần ADR]** phụ thuộc quyết định kiến trúc của `solution-architect` và Project Owner;
> không triển khai các mục đó trước khi ADR được duyệt.

| Tài liệu | Nội dung |
|---|---|
| [deployment.md](deployment.md) | Build/publish Release, cấu hình Production, content root và đường dẫn CSDL, phông PDF `Reports:FontPath`, phương án IIS/Docker, HTTPS, nhật ký, danh mục kiểm tra trước khi đưa lên máy chủ |
| [backup-restore.md](backup-restore.md) | Sao lưu SQLite ở chế độ WAL một cách an toàn, lịch và thời gian lưu giữ, kiểm tra bản sao, quy trình khôi phục và diễn tập khôi phục |
| [qr-printing-integration-notes.md](qr-printing-integration-notes.md) | (Đề xuất, TASK-038) Kết nối máy in tem QR, mạng và bảo mật tích hợp in, worker/hàng đợi, khóa `Printing:*`, ảnh hưởng sao lưu/khôi phục, kiểm thử không cần máy in, thông tin cần nhà máy cung cấp |

Bằng chứng kiểm thử cho các khuyến nghị trong thư mục này nằm tại
`D:\thuancoder\Report_progress\TASK-027\Security_Performance\` (báo cáo và `Test_Evidence\`).

## Những điều chưa được kiểm chứng (NOT VERIFIED)

- Chưa triển khai thử trên máy chủ nhà máy thật, IIS thật hay Docker thật.
- Chưa thử HTTPS với chứng chỉ thật, HSTS, reverse proxy, mạng LAN và nhiều máy khách thật.
- Chưa thử chạy dưới tài khoản dịch vụ (App Pool Identity / Windows Service) và quyền NTFS tương ứng.
- Quy trình sao lưu/khôi phục mới được diễn tập trên CSDL cô lập ở máy phát triển, chưa trên máy chủ.
