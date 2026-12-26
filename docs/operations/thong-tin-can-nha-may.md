# Thông tin nhà máy cần cung cấp trước khi triển khai MSA Statistical Analyzer

> **Trạng thái: bản chính thức — chờ Project Owner duyệt** (security-devops, TASK-033, 27/12/2026).
> Gom các câu hỏi còn mở của ADR-004 §10 (PO-T1, PO-T2, PO-T6) và ADR-007 Phần C (tên DNS cho tem QR). Project Owner/IT điền cột "Giá trị",
> security-devops chép vào `msa-<môi trường>.psd1` ([runbook-trien-khai.md](runbook-trien-khai.md) §1). Không ghi mật khẩu vào tài liệu này.

## 1. Máy chủ (PO-T1)

| # | Thông tin | Vì sao cần | Khuyến nghị | Giá trị |
|---|---|---|---|---|
| T1-1 | Máy chủ staging và Production: tên máy, Windows Server phiên bản | Script yêu cầu IIS 10 (`removeServerHeader`) | Windows Server 2019/2022, 4 nhân, 8 GB RAM | |
| T1-2 | IT đồng ý cài IIS (`Web-Server`, `Web-Filtering`, `Web-AppInit`) và ASP.NET Core 10 Hosting Bundle | Phương án A của ADR-004 (PO-T1: IIS in-process). Máy phát triển **không** cài được khi chưa có đồng ý, nên IIS thật NOT VERIFIED | Có | |
| T1-3 | Ổ dữ liệu cục bộ cho CSDL (`D:`), dung lượng | SQLite chỉ chạy trên ổ cục bộ NTFS | ≥ 50 GB trống | |
| T1-4 | Ổ vật lý khác cho sao lưu (`E:`), dung lượng | ADR-004 §4.7; bản sao ~ cỡ CSDL × (28 intraday + 14 + 8 + 12 + 5) | ≥ 70 × cỡ CSDL | |
| T1-5 | Người của IT được quyền Administrator trên máy chủ để chạy script | Mọi script dựng/triển khai cần Administrator | Một người chính, một dự phòng | |
| T1-6 | Cửa sổ bảo trì cho cập nhật | App Pool dừng ~15–20 s khi đổi phiên bản (đo trên IIS Express) | Ngoài ca hoặc giờ nghỉ | |

## 2. Tên DNS và chứng chỉ (PO-T2; ADR-007 Phần C)

| # | Thông tin | Vì sao cần | Khuyến nghị | Giá trị |
|---|---|---|---|---|
| T2-1 | Tên DNS nội bộ cố định, ví dụ `msa.<miền>` | `AllowedHosts`, binding IIS, chứng chỉ. **Cũng là gốc `Qr:PublicBaseUrl`**: URL in trên tem QR không đổi được sau khi đã in, nên tên phải cố định lâu dài (dùng alias CNAME, không dùng tên máy) | CNAME `msa` trỏ tới máy chủ | |
| T2-2 | Tên phụ người dùng có thể gõ (tên máy ngắn) | Mỗi tên phải nằm trong `AllowedHosts` và SAN chứng chỉ, nếu không trả 400 | Chỉ dùng T2-1 | |
| T2-3 | Nhà máy có CA nội bộ (AD CS)? Ai cấp chứng chỉ, mẫu chứng chỉ | ADR-004 §4.3: chứng chỉ CA nội bộ, không tự ký. Máy khách phải tin CA (GPO) | Có, mẫu Web Server, SAN = T2-1 (+ T2-2) | |
| T2-4 | CA có công bố CRL/OCSP truy cập được từ máy khách? | Diễn tập: Schannel (curl/Edge) báo "revocation status is unknown" khi CA không có CRL | Có CRL HTTP nội bộ | |
| T2-5 | Thời hạn chứng chỉ, người gia hạn | Giám sát M-02 cảnh báo trước 30 ngày | 1–2 năm | |
| T2-6 | Cổng 80 được mở để chuyển hướng sang 443? | Có 80: `HttpRedirectPort 80`; không: `0` và `Cookies__SecurePolicy=Always` | Mở 80 chỉ trong VLAN người dùng | |

## 3. Sao lưu, NAS, giám sát (PO-T6)

| # | Thông tin | Vì sao cần | Khuyến nghị | Giá trị |
|---|---|---|---|---|
| T6-1 | Tài khoản dịch vụ sao lưu (`MIEN\svc-…`), người giữ mật khẩu | Task Scheduler chạy "whether user is logged on or not"; quyền "Log on as a batch job"; Modify trên `D:\MSAData`, `E:\MSABackup` | Tài khoản riêng, không phải Administrator | |
| T6-2 | Thư mục NAS/chia sẻ được IT sao lưu để chép bản sao ra ngoài máy chủ | RPO khi mất cả máy chủ | Chép hằng ngày bản `daily` + `.sha256` + `backup-log.txt` | |
| T6-3 | Công cụ giám sát của IT (Zabbix, PRTG, SCOM…), ai nhận cảnh báo | Nối `/healthz`, Event Log `MSA.Monitor` 3301/3310, Task Scheduler ([monitoring.md](monitoring.md)) | Theo công cụ sẵn có | |
| T6-4 | Thời hạn giữ bản sao | ADR-004 §4.7 mặc định: intraday 7 ngày, daily 14, weekly 8, monthly 12, predeploy 5. Yêu cầu "giữ 1 tuần" của TASK-033 được hiểu là intraday 7 ngày | Giữ mặc định | |
| T6-5 | Antivirus trên máy chủ: loại trừ `D:\MSAData` khỏi quét theo thời gian thực? | Quét giữ tệp `-wal` làm chậm ghi, có thể làm `restore` lỗi (đã có hoàn tác) | Loại trừ `D:\MSAData`, `E:\MSABackup` | |

## 4. Người dùng và vận hành

| # | Thông tin | Vì sao cần | Giá trị |
|---|---|---|---|
| U-1 | Hai người giữ tài khoản Quản trị (tạo bằng `create-admin` lần đầu, người thứ hai tạo trên trang Quản trị) | ADR-002 §6: tối thiểu 2 Quản trị | |
| U-2 | Danh sách người dùng theo vai trò (Kỹ sư MSA, Nhập liệu, Người phê duyệt, Người xem) | Tạo tài khoản sau go-live | |
| U-3 | VLAN/subnet được truy cập ứng dụng | Tường lửa ([deployment.md](deployment.md) §9) | |
| U-4 | Số người dùng đồng thời dự kiến trong ca | So với PERF-05 (đã đo tới 50 VU cục bộ) | |

## 5. Sau khi có thông tin

1. security-devops điền `msa-staging.psd1`, chạy `Install-MsaIisServer.ps1 -CheckOnly` trên staging, gửi kết quả cho IT.
2. Chạy [go-live-checklist.md](go-live-checklist.md) trên staging (gồm các mục ADR-004 §9 còn NOT VERIFIED), rồi Production.
3. Khi có tên DNS cố định (T2-1): mở việc bật `Qr:Enabled` theo ADR-007 Phần C (TASK-047), không bật trước.
