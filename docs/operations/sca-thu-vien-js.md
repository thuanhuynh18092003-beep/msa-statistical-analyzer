# Quét SCA thư viện JavaScript cục bộ (`wwwroot\lib`)

> developer, TASK-037 (ADR-006 §4.2 nhóm #2), 25/12/2026. Lặp lại **hằng quý** (ADR-006) và khi có cảnh báo bảo mật cho một thư viện bên dưới.
> Kết quả nâng/không nâng thư viện JS thuộc nhóm #6 của ADR-006 (TASK riêng, không nằm trong TASK-037).

## 1. Danh mục thư viện (25/12/2026)

| Thư viện | Thư mục | Phiên bản | Giấy phép | Trang dùng | Bản mới nhất trên npm (25/12/2026) |
|---|---|---|---|---|---|
| Bootstrap (bundle gồm Popper) | `lib\bootstrap` | 5.3.3 | MIT | `_Layout.cshtml` (mọi trang) | 5.3.9 |
| jQuery | `lib\jquery` | 3.7.1 | MIT | `_Layout.cshtml` | 4.1.0 (major mới) |
| jQuery Validation | `lib\jquery-validation` | 1.21.0 | MIT | `_ValidationScriptsPartial.cshtml` | 1.22.1 |
| jQuery Validation Unobtrusive | `lib\jquery-validation-unobtrusive` | 4.0.0 | MIT (tệp `LICENSE.txt`; npm ghi `https://aka.ms/jqueryunobtrusivelicense`) | `_ValidationScriptsPartial.cshtml` | 4.0.0 |
| Chart.js | `lib\chartjs` | 4.5.1 | MIT | Kết quả GR&R/AR&R, Dashboard, Xem trước báo cáo | 4.6.4 |
| Popper (trong `bootstrap.bundle*.js`) | – | theo Bootstrap 5.3.3 (`peerDependencies` `^2.11.8`) | MIT | như Bootstrap | 2.11.8 |

## 2. Kết quả quét 25/12/2026

| Công cụ | Cách chạy | Kết quả |
|---|---|---|
| `npm audit` (npm của Node 24.14.0) | `package.json` tạm **ngoài repo** ghi đúng phiên bản ở mục 1 (gồm `@popperjs/core` 2.11.8), `npm install --package-lock-only --ignore-scripts`, rồi `npm audit` | **0 lỗ hổng** (info/low/moderate/high/critical đều 0) |
| retire.js 6.1.3 (`jsrepository-v5.json`) | `npx retire --path <repo>\src\MSA.Analyzer.Web\wwwroot\lib --verbose` | Nhận diện đúng bootstrap 5.3.3, jquery 3.7.1, jquery-validation 1.21.0, chart.js 4.5.1 trên 15 tệp; **0 lỗ hổng** |
| Đối chiếu nguồn gốc | Tải tarball chính thức (`npm pack <gói>@<phiên bản>`), so SHA-256 từng tệp | Mọi tệp `.js`/`.css`/`.map` trùng byte với gói chính thức; một số tệp chỉ khác ký tự xuống dòng CRLF. Riêng `LICENSE` của Bootstrap và jQuery khác dòng bản quyền/dòng trống (bản cũ của template), giấy phép vẫn là MIT |

Kết luận: không có lỗ hổng đã biết, không cần nâng thư viện JS vì lý do bảo mật. Có bản vá Bootstrap 5.3.9, jQuery Validation 1.22.1 và Chart.js 4.6.4. Việc nâng các bản này
thuộc nhóm #6 ADR-006: không được cần `unsafe-eval` (ADR-005), và Chart.js đổi bản có thể làm đổi hình biểu đồ, nên phải kiểm lại E2E/CSP. jQuery 4.x là bản major mới, chưa xét.

## 3. Cách chạy lại (không cài gì vào repo)

```powershell
$work = Join-Path $env:TEMP "msa-sca-$(Get-Date -Format yyyyMMdd)"; New-Item -ItemType Directory $work | Out-Null; Set-Location $work
# package.json ghi đúng phiên bản trong wwwroot\lib (xem đầu mỗi tệp .js)
@{ name = 'msa-wwwroot-lib-sca'; version = '0.0.0'; private = $true; dependencies = [ordered]@{
    'bootstrap' = '5.3.3'; 'chart.js' = '4.5.1'; 'jquery' = '3.7.1'; 'jquery-validation' = '1.21.0'
    'jquery-validation-unobtrusive' = '4.0.0'; '@popperjs/core' = '2.11.8' } } |
  ConvertTo-Json | Set-Content -Encoding utf8 package.json
npm install --package-lock-only --ignore-scripts
npm audit --json > npm-audit.json
npx --yes retire --path D:\thuancoder\MSA.StatisticalAnalyzer\src\MSA.Analyzer.Web\wwwroot\lib --verbose --outputformat json --outputpath retire.json
```

Lưu `npm-audit.json`, `retire.json` vào bằng chứng của TASK. Nếu có lỗ hổng: ghi BUG, mở TASK theo nhóm #6 ADR-006.

Bằng chứng lần quét này: `Report_progress\TASK-037\Test_Evidence\sca-js\`.
