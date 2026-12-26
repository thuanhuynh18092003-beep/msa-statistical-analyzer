# Danh mục kiểm tra go-live MSA Statistical Analyzer

> **Trạng thái: bản chính thức — chờ Project Owner duyệt** (security-devops, TASK-033, 27/12/2026).
> Dùng cho staging trước, rồi Production. Mỗi dòng ghi người kiểm, ngày giờ và bằng chứng (đường dẫn log/ảnh). Chi tiết từng mục:
> [deployment.md](deployment.md) §10, [runbook-trien-khai.md](runbook-trien-khai.md). Mục có dấu ★ tương ứng ADR-004 §9.

Máy chủ: ______________ Tên DNS: ______________ Phiên bản (`release-info.txt`): ______________ SHA-256 gói: ______________

## A. Trước khi triển khai

- [ ] Thông tin nhà máy đã đủ ([thong-tin-can-nha-may.md](thong-tin-can-nha-may.md)): tên DNS, chứng chỉ CA nội bộ, tài khoản sao lưu, ổ sao lưu, NAS, công cụ giám sát.
- [ ] Gói build bằng `Build-MsaRelease.ps1` từ tag nghiệm thu: manifest khớp, build 0/0, test toàn bộ PASS (ghi số), 0 gói lỗ hổng, kiểm tĩnh 0 FAIL.
- [ ] `Install-MsaIisServer.ps1 -CheckOnly` 0 FAIL; WARN đã được IT xác nhận.
- [ ] `Install-MsaIisServer.ps1` chạy hai lần: lần 2 không đổi gì. `Test-MsaPublishPackage.ps1 -ApplicationHostConfig C:\Windows\System32\inetsrv\config\applicationHost.config -AppRoot D:\Apps\MSA …` 0 FAIL (gồm H-35..H-37).
- [ ] `icacls D:\Apps\MSA` và `icacls D:\Apps\MSA\releases\<phiên bản>`: không còn kế thừa từ ổ; chỉ Administrators, SYSTEM (F), `IIS AppPool\MSA` và tài khoản sao lưu (RX); không có `Users`, `Authenticated Users`, `Everyone` ([deployment.md](deployment.md) §7.3, BUG-070).
- [ ] Gói không có `.pdb` ở `releases\<phiên bản>` và `tools\MSA.Backup-<phiên bản>` (P-20).
- [ ] Biến `MSA_ADMIN_PASSWORD` không có ở cấp máy, người dùng, App Pool.

## B. Triển khai

- [ ] `Deploy-MsaRelease.ps1` mã 0; `deploy-log.txt` có dòng `deploy OK`; bản `predeploy` có trong `backup-log.txt`.
- [ ] Lần đầu: `create-admin` mã 0, dòng `CSDL:` đúng `D:\MSAData\msa-analyzer.db`; đăng nhập, đổi mật khẩu; có ≥ 2 Quản trị; `/Audit` có `System.AuthEnabled`.
- [ ] Log `D:\MSALogs\msa-yyyyMMdd.log` có dòng khởi động, đọc đúng tiếng Việt, **không** có "Chưa cấu hình DataProtection:KeysPath" hay "Chưa cấu hình Logging:File:Path" (nếu có: biến môi trường App Pool chưa áp).
- [ ] `D:\Apps\MSA\releases\<phiên bản>\App_Data` rỗng (có tệp → ứng dụng đang dùng CSDL mặc định trong gói, sai cấu hình).

## C. Sau triển khai (từ một máy khách trong LAN)

- [ ] ★5 Mở `https://<tên DNS>/` trên Edge và Chrome của máy khách: không cảnh báo chứng chỉ; `http://<tên DNS>/` chuyển sang HTTPS.
- [ ] ★5 `curl.exe -sS -D - -o NUL https://<tên DNS>/Account/Login`: `Strict-Transport-Security: max-age=86400`; cookie có `secure`; mỗi header bảo mật đúng một lần; CSP đúng chuỗi [deployment.md](deployment.md) §8.1; không có `Server`, `X-Powered-By`.
- [ ] ★6 `curl.exe -sS -o NUL -w "%{http_code}" -H "Host: evil.example" https://<tên DNS>/` → 400.
- [ ] ★7 `https://<tên DNS>/healthz` → `200 Healthy`; giám sát gọi mỗi phút.
- [ ] ★4 Đăng nhập Kỹ sư MSA, nhập tệp GR&R hợp lệ ~1,9 MB → xem trước được; tệp 9 MiB và 29 MB → trang 413 tiếng Việt; tệp 31 MB → lỗi IIS 413.1 (IIS 10; ADR-004 ghi 404.13 là mã của IIS cũ).
- [ ] ★10 Xuất PDF một báo cáo GR&R và AR&R: dấu tiếng Việt hiển thị đúng; XLSX mở được.
- [ ] DevTools: CSS/JS tải đủ, Console không có vi phạm CSP.
- [ ] ★3 Mở Worksheet, recycle App Pool `MSA`, bấm Lưu → lưu được (không 400 antiforgery, không bị đăng xuất).
- [ ] ★12 Recycle App Pool, **không** mở trang nào: trong ≤ 1 phút log có dòng khởi động ứng dụng (`preloadEnabled` + Application Initialization).
- [ ] ★11 App Pool nhàn rỗi: `MSA.Backup restore` bằng tài khoản sao lưu → mã 3, CSDL không đổi.

## D. Sao lưu và khôi phục

- [ ] `Register-MsaBackupTasks.ps1` đã tạo 5 tác vụ `\MSA\`; chạy tay `Backup-Intraday` → `LastTaskResult = 0`.
- [ ] ★8 Sau 7 ngày: đủ bản intraday/daily theo lịch, mỗi bản `integrity_check=ok`, có SHA-256 trong `backup-log.txt`; `Backup-Verify` mỗi sáng mã 0; bản sao được chép ra NAS (PO-T6).
- [ ] ★8 Diễn tập khôi phục trên máy/thư mục cô lập, ghi thời gian thật (RTO ≤ 1 giờ): ______ phút.
- [ ] ★9 Diễn tập rollback A (bản trước chạy trên CSDL đã migrate) trên staging.

## E. Mở cho người dùng

- [ ] Sau 2 tuần ổn định: `Hsts__MaxAgeDays=365`; nếu đã đóng cổng 80 hoặc kiểm xong chuyển hướng: `Cookies__SecurePolicy=Always` (chạy lại `Install-MsaIisServer.ps1` với tham số mới).
- [ ] Project Owner ký: ______________ Ngày: ______________
