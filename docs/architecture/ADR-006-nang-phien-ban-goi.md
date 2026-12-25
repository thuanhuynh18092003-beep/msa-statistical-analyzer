# ADR-006: Nâng phiên bản gói major và chính sách cập nhật gói

| Mục | Nội dung |
|---|---|
| Trạng thái | **APPROVED** (Project Owner, 07/12/2026, theo khuyến nghị). Bổ sung §4.4 (PDFsharp giữ 6.2.x MIT, lựa chọn P0–P4) và §4.5 (bản vá bắc cầu) ngày 25/12/2026: **Đề xuất — điều phối viên duyệt theo ủy quyền Project Owner**; chọn P1–P4 là quyết định của Project Owner |
| Ngày đề xuất | 06/12/2026 |
| Người đề xuất | solution-architect |
| Nguồn | SP-16; `Security_Performance\Test_Evidence\packages\outdated.txt`, `vulnerable.txt`, `deprecated.txt` (05/12/2026) |
| Liên quan | ADR-001 (mỗi lần nâng là một commit), ADR-005 (thư viện JS không được cần `unsafe-eval`), TASK-037 |
| Project Owner duyệt | 07/12/2026: APPROVED theo khuyến nghị. PO-P1: ở lại .NET 10 LTS, hoãn EF Core 11. PO-P2: cập nhật bản vá hằng tháng thành việc định kỳ (vẫn qua QC). PO-P3: xunit.v3 trước PDFsharp. |

## 1. Bối cảnh

Quét ngày 05/12/2026: **0 gói có lỗ hổng** ở cả 4 project. Có gói lỗi thời; `xunit` 2.9.3 bị đánh dấu Legacy.

| Gói (trực tiếp/bắc cầu) | Project | Hiện tại | Mới nhất | Loại thay đổi |
|---|---|---|---|---|
| `Microsoft.EntityFrameworkCore.Sqlite`, `.Design` | Infrastructure, Web | 10.0.15 | 11.0.0 | Major, **yêu cầu .NET 11** |
| `SQLitePCLRaw.*` (bắc cầu qua `Microsoft.Data.Sqlite`) | – | 2.1.13 | 3.0.5 | Major |
| `PDFsharp-MigraDoc` | Web | 6.2.3 | 6.5.0 | Minor trong major 6 |
| `DocumentFormat.OpenXml` (bắc cầu qua ClosedXML 0.105.1) | – | 3.1.1 | 3.5.1 | Minor |
| `SixLabors.Fonts` (bắc cầu qua ClosedXML) | – | 1.0.0 | 3.2.1 | Major |
| `System.Security.Cryptography.Pkcs` | Web | 10.0.15 | 11.0.0 | Theo runtime |
| `xunit` → `xunit.v3` | Tests | 2.9.3 (Legacy) | v3 | Gói mới, đổi API |
| `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk` | Tests | 3.1.4, 17.14.1 | 4.0.2, 18.12.0 | Major |
| `MathNet.Numerics` | Core | 5.0.0 | (không có bản mới trong quét) | – |
| JS cục bộ: jQuery 3.7.1, Bootstrap 5.3.3, Chart.js 4.5.1, jquery-validation 1.21.0, jquery-validation-unobtrusive 4.0.0 | Web | | Chưa quét SCA | |

Theo tài liệu của Microsoft, EF Core 11 cần .NET 11 SDK để build và .NET 11 runtime để chạy, không chạy trên .NET cũ hơn.
Ứng dụng đang dùng .NET 10 (LTS). Nâng EF Core 11 đồng nghĩa nâng toàn bộ runtime lên .NET 11 (STS).

## 2. Yêu cầu và ràng buộc

1. Không đổi kết quả thống kê, PDF/Excel hay dữ liệu khi nâng gói, trừ khi có đặc tả và chấp thuận.
2. Mỗi lần nâng có thể quay lại độc lập (ADR-001: một commit một nhóm gói).
3. Số test giữ nguyên hoặc tăng, 0 SKIP. Bộ mutation/E2E của QC tham chiếu tên test, nên đổi tên test phải báo trước.
4. Ưu tiên kênh hỗ trợ dài hạn cho ứng dụng nhà máy.

## 3. Các lựa chọn chính

| | **A. Ở lại .NET 10 LTS, nâng bản vá; nâng chọn lọc các gói không phụ thuộc runtime** | B. Lên .NET 11 + EF Core 11 ngay |
|---|---|---|
| Hỗ trợ | .NET 10 LTS tới khoảng 11/2028 theo chính sách công bố | .NET 11 STS; theo chính sách hiện hành thời hạn kết thúc gần với .NET 10, không dài hơn |
| Lợi ích | Ổn định, ít thay đổi | Tính năng EF mới (không có yêu cầu nghiệp vụ nào cần) |
| Rủi ro | Thấp | Đổi runtime, SDK, Hosting Bundle trên máy chủ, breaking changes EF, SQLitePCLRaw 3 |
| Công sức | Thấp | Trung bình–cao, cần hồi quy đầy đủ + triển khai lại hạ tầng |

## 4. Quyết định đề xuất

### 4.1 Lựa chọn A: ở lại .NET 10 LTS

- **Không** nâng EF Core 11 / .NET 11 ở giai đoạn này. Xem lại khi .NET 12 LTS phát hành (dự kiến 11/2027) hoặc khi có lỗ hổng chỉ được sửa ở bản mới.
- **Không** ép `SQLitePCLRaw` 3.x bằng tham chiếu trực tiếp. Để `Microsoft.Data.Sqlite` chọn phiên bản tương thích.
  Ngoại lệ: lỗ hổng SQLite native được công bố. Khi đó nâng bản vá `SQLitePCLRaw.bundle_e_sqlite3` trong dòng 2.1.x theo khuyến nghị của Microsoft, kèm hồi quy.
- **Không** tham chiếu trực tiếp `DocumentFormat.OpenXml` hoặc `SixLabors.Fonts` để vượt ClosedXML. Chỉ nâng khi nâng ClosedXML (ClosedXML ràng buộc dải phiên bản OpenXml), trừ khi có lỗ hổng.
- `System.Security.Cryptography.Pkcs` giữ dòng 10.0.x khớp runtime.

### 4.2 Thứ tự và phạm vi (mỗi dòng là một commit/nhóm, có thể duyệt riêng)

| # | Nhóm | Khi nào | Ai | Ghi chú rủi ro |
|---|---|---|---|---|
| 1 | Bản vá .NET 10.0.x + EF Core 10.0.x + `System.Security.Cryptography.Pkcs` 10.0.x | **Định kỳ hằng tháng** (sau Patch Tuesday) hoặc ngay khi có lỗ hổng | developer | Thấp. Cập nhật Hosting Bundle trên máy chủ cùng lúc (security-devops) |
| 2 | Quét SCA cho thư viện JS cục bộ (`npm audit` trên `package.json` tạm, hoặc OWASP Dependency-Check/retire.js chạy ngoài repo) | Một lần trong TASK-037, sau đó hằng quý | security-devops | Chỉ là quét. Kết quả quyết định có nâng JS hay không |
| 3 | `xunit` 2.9.3 → `xunit.v3`, `xunit.runner.visualstudio` 4.x, `Microsoft.NET.Test.Sdk` 18.x | Một TASK riêng, chỉ project test | developer | Đổi API test (`IAsyncLifetime` dùng `ValueTask`, namespace `ITestOutputHelper`, project test thành tệp thực thi). **Không** sửa mã sản phẩm |
| 4 | `PDFsharp-MigraDoc` 6.2.3 → 6.5.x (*25/12/2026: thực hiện 6.2.3 → 6.2.4; 6.5+ chỉ sau quyết định §4.4*) | Sau #3 | developer | Có thể đổi bố cục PDF, API font resolver. Cần đối chiếu PDF chuẩn (9.3). Từ 6.5.0 đổi giấy phép AGPL-3.0-only và kiểm giấy phép lúc chạy (§4.4) |
| 5 | ClosedXML (kéo theo OpenXml, SixLabors.Fonts) | Khi ClosedXML có bản mới ổn định | developer | Đọc/ghi XLSX: nhập GR&R/AR&R, xuất worksheet, báo cáo Excel, `XlsxPackageGuard` |
| 6 | Thư viện JS (Bootstrap 5.3.x, Chart.js 4.x, jQuery 3.x) | Sau ADR-005 (CSP), nếu SCA (#2) phát hiện vấn đề hoặc có bản vá | developer | Không nâng lên phiên bản cần `unsafe-eval`. Chart.js đổi bản có thể đổi hình biểu đồ |
| 7 | `MathNet.Numerics` | Chỉ khi có lý do (lỗ hổng/lỗi số học) | developer **+ msa-statistician** | Ảnh hưởng trực tiếp kết quả thống kê. Bắt buộc so bộ dữ liệu chuẩn và msa-statistician duyệt |
| 8 | .NET 11/EF Core 11, SQLitePCLRaw 3 | **Hoãn** (4.1) | – | ADR mới khi cần |

### 4.3 Chính sách quản lý gói (áp dụng cùng nhóm #1)

- **Central Package Management**: `Directory.Packages.props` ở gốc repo, phiên bản khai báo một nơi.
- **Lock file**: `RestorePackagesWithLockFile=true`, commit `packages.lock.json`; build Release dùng `--locked-mode`. Nhờ đó build tái lập được từ tag Git (ADR-001).
  `Directory.Packages.props` và `packages.lock.json` phải nằm trong phạm vi manifest.
- `Microsoft.EntityFrameworkCore.Design` chỉ dùng lúc thiết kế: giữ `PrivateAssets=all` và kiểm gói publish **không** chứa các DLL công cụ thiết kế
  (Roslyn `Microsoft.CodeAnalysis.*`, `Mono.TextTemplating`, `Humanizer`). Nếu có, loại khỏi publish để giảm bề mặt tấn công. security-devops kiểm trong TASK-037.
- Mỗi lần thay đổi gói: chạy `dotnet list package --vulnerable --include-transitive`, `--deprecated`, `--outdated`; lưu kết quả vào bằng chứng của TASK.
- Không thêm nguồn NuGet ngoài nuget.org khi chưa có quyết định.

### 4.4 PDFsharp-MigraDoc: giữ dòng 6.2.x (MIT) (bổ sung 25/12/2026; Đề xuất — điều phối viên duyệt theo ủy quyền Project Owner)

**Sự kiện (TASK-037 nhóm #4, `TASK-037_Development_Report.md`, bằng chứng `g4-pdfsharp\`):**
- Từ **6.5.0**, nuspec của `PDFsharp`/`PDFsharp-MigraDoc` ghi `license = AGPL-3.0-only`, `requireLicenseAcceptance = true`. Bản 6.2.3/6.2.4 ghi `MIT`.
- Bản 6.5.1 **kiểm giấy phép lúc chạy**: không có giấy phép hợp lệ thì tạo `PdfDocument` ném `PdfSharp.License.PdfSharpLicenseException` ("The loaded license is not valid."), 12/23 test Reporting FAIL. Tức là nâng gói mà không xử lý giấy phép sẽ làm **xuất PDF ngừng hoạt động**.
- TASK-037 dùng **6.2.4** (bản vá cuối dòng 6.2, bản cuối còn MIT). Test `PdfSharp_StaysOnMitLicensedLine6_2` khóa khai báo và lock file ở 6.2.x. Nghiệm thu 25/12/2026.

**Quyết định đề xuất:** giữ PDFsharp-MigraDoc **6.2.4** cho tới khi Project Owner chọn một hướng ở bảng dưới. Nhóm #4 của §4.2 đổi thành "6.2.x (MIT); 6.5+ chỉ sau quyết định §4.4".
Bản vá định kỳ nhóm #1 **không** được nâng PDFsharp. Mọi công cụ cập nhật gói tự động phải loại trừ PDFsharp.

**Các lựa chọn cho Project Owner** (quyết định pháp lý–kinh doanh, không gấp; solution-architect không đánh giá pháp lý):

| | Lựa chọn | Hệ quả kỹ thuật | Hệ quả pháp lý/kinh doanh | Công sức |
|---|---|---|---|---|
| **P0** | **Ở lại 6.2.4 (MIT)** — khuyến nghị hiện tại | Không đổi mã, PDF giữ nguyên byte bố cục. Không còn bản vá từ dòng 6.2 | Không nghĩa vụ mới | 0. Theo dõi lỗ hổng mỗi quý (§4.3) |
| P1 | Nâng 6.5+ theo **AGPL-3.0-only** | Phải cấu hình giấy phép AGPL theo cách thư viện yêu cầu để qua kiểm lúc chạy (**NOT VERIFIED**: cách làm cụ thể) | AGPL áp cho toàn bộ ứng dụng liên kết với thư viện. Điều 13 AGPL: người dùng tương tác qua mạng phải được cung cấp mã nguồn tương ứng. Cần bộ phận pháp chế xác nhận cho trường hợp dùng nội bộ nhà máy | Thấp (kỹ thuật), cao (pháp lý) |
| P2 | Nâng 6.5+ với **giấy phép thương mại** của nhà phát triển PDFsharp | Khóa giấy phép là cấu hình bí mật (biến môi trường cấp App Pool, không vào repo). Giấy phép hết hạn hoặc sai → xuất PDF ngừng (503); cần giám sát và thử trên staging trước mỗi lần gia hạn | Chi phí mua/gia hạn; điều khoản theo hợp đồng | Thấp–trung bình |
| P3 | **Đổi thư viện PDF** | Viết lại phần PDF của `ReportDocumentRenderer` và bộ giải phông; đổi `LayoutVersion`; dựng lại bộ báo cáo chuẩn (§9.3), QC so ảnh từng trang. Bản xem trước HTML và Excel không đổi | Phải kiểm giấy phép thư viện mới tại thời điểm chọn (nhiều thư viện PDF .NET dùng AGPL, giấy phép kép hoặc giấy phép cộng đồng theo ngưỡng doanh thu) | Cao; cần ADR mới |
| P4 | Tự duy trì bản sao mã nguồn 6.2.4 (MIT cho phép) | Tự vá lỗi/lỗ hổng; build thư viện trong repo hoặc nguồn NuGet nội bộ | Không nghĩa vụ mới | Trung bình, kéo dài |

Rủi ro của P0: không còn bản vá. Mức thấp vì ứng dụng chỉ **tạo** PDF từ dữ liệu của chính nó, không đọc hay phân tích PDF do người dùng tải lên. Nếu có lỗ hổng công bố cho dòng 6.2 thì chọn lại giữa P1–P4.
Điều kiện xem lại: lỗ hổng công bố cho PDFsharp 6.2.x; hoặc .NET 12 LTS (xem lại §4.1) mà 6.2.4 không tương thích; hoặc cần tính năng PDF chỉ có ở bản mới.

### 4.5 Bản vá của gói bắc cầu (bổ sung 25/12/2026, theo QS-2 của QC-TASK-037)

- Mặc định **không** ép phiên bản gói bắc cầu (giữ §4.1: để gói trực tiếp chọn). Bản vá bắc cầu (ví dụ Serilog 4.3.x, SixLabors.Fonts 1.0.x, System.Composition 9.0.x tại thời điểm TASK-037) đến khi nâng gói trực tiếp kéo theo nó.
- Chỉ ép (khai báo `PackageVersion` trực tiếp trong `Directory.Packages.props`, ghi lý do) khi: (a) `dotnet list package --vulnerable --include-transitive` báo lỗ hổng; hoặc (b) Microsoft/nhà phát triển khuyến nghị nâng bản vá đó. Ép thì bỏ ngay khi gói trực tiếp đã kéo bản đủ mới.
- Báo cáo nâng gói phải tách "gói trực tiếp" và "gói bắc cầu" khi viết "không còn bản vá".

## 5. Hệ quả

- Không thư viện mới. Thêm `Directory.Packages.props`, các `packages.lock.json`, sửa csproj (bỏ `Version=` sang CPM).
- xunit.v3 làm đổi cách chạy test (Microsoft.Testing.Platform hoặc VSTest qua runner 4.x). Lệnh `dotnet test -c Release` phải vẫn chạy được.
  QC cập nhật kịch bản mutation nếu cần.
- Máy chủ cần cập nhật Hosting Bundle 10.0.x định kỳ (ADR-004 §4.8).

## 6. Rủi ro và giảm thiểu

| Rủi ro | Mức | Giảm thiểu |
|---|---|---|
| Nâng gói làm đổi kết quả thống kê | Cao nếu xảy ra | Core chỉ phụ thuộc MathNet. MathNet không nâng nếu không có msa-statistician. Bộ dữ liệu chuẩn phải cho kết quả **trùng byte** payload |
| PDF/Excel thay đổi bố cục/nội dung | Trung bình | Báo cáo chuẩn (9.3) so văn bản trích xuất và giá trị ô; QC xem ảnh trang PDF |
| xunit.v3 làm mất/không phát hiện test | Trung bình | So danh sách tên test trước/sau (phải bằng nhau); số test bằng nhau; mutation mẫu của QC vẫn bị bắt |
| Ở lại .NET 10 quá lâu | Thấp | Xem lại ở mốc .NET 12 LTS; bản vá hằng tháng |
| Lock file gây khó khi nâng | Thấp | Cập nhật lock file trong cùng commit nâng gói |

## 7. Kế hoạch thực hiện

TASK-037 (developer, security-devops, qc-tester), các nhóm theo thứ tự 4.2. Mỗi nhóm là một DEV-FIX hoặc commit riêng, QC kiểm theo 9.
Nhóm #1 sau đó trở thành việc định kỳ, mỗi tháng một TASK nhỏ (hoặc gộp vào TASK đang mở nếu PO cho phép).

## 8. Rollback

`git revert` commit nâng gói (ADR-001) và triển khai lại gói phát hành trước. Không có thay đổi lược đồ CSDL, trừ khi bản EF mới sinh khác biệt mô hình.
Tiêu chí 9.5 chặn trường hợp này.

## 9. Tiêu chí kiểm chứng (cho mỗi nhóm nâng)

1. `dotnet build -c Release` 0 lỗi, 0 cảnh báo; `dotnet test -c Release` PASS, 0 SKIP, số test ≥ trước. Riêng xunit.v3: **danh sách tên test trước = sau**.
2. `dotnet list package --vulnerable --include-transitive`: 0.
3. Báo cáo chuẩn: 2 run GR&R + 2 run AR&R cố định (từ bộ dữ liệu chuẩn của `docs/statistical-methods`). Xuất PDF và Excel trước/sau:
   văn bản trích từ PDF và giá trị mọi ô Excel giống nhau (trừ siêu dữ liệu thời điểm tạo tệp). QC xem ảnh từng trang PDF.
4. Bộ tính: payload JSON của run chuẩn trùng byte trước/sau (`AlgorithmVersion` không đổi).
5. EF: không có migration mới phát sinh (`dotnet ef migrations has-pending-model-changes` báo không có).
6. E2E của QC PASS; hiệu năng PERF-01/02 không chậm hơn 20%.
7. Danh sách DLL trong gói publish trước/sau được ghi lại; không xuất hiện DLL công cụ thiết kế.

## 10. Giả định và câu hỏi cho Project Owner

- **PO-P1:** Ở lại .NET 10 LTS, hoãn EF Core 11? Khuyến nghị: **có**.
- **PO-P2:** Cho phép cập nhật bản vá hằng tháng thành việc định kỳ (TASK nhỏ, vẫn qua QC)? Khuyến nghị: **có**.
- **PO-P3:** Thứ tự 4.2: xunit.v3 trước PDFsharp? Khuyến nghị: **có** (chỉ ảnh hưởng test, cô lập rủi ro).

## 11. NOT VERIFIED

- Ngày kết thúc hỗ trợ của .NET 10/.NET 11 dựa trên chính sách công bố của Microsoft; kiểm lại khi lập TASK.
- Mức thay đổi bố cục PDF giữa PDFsharp 6.2.3 và 6.5.x chưa thử (TASK-037 dừng ở lỗi kiểm giấy phép lúc chạy, chưa so bố cục).
- (25/12/2026) Ý nghĩa pháp lý của AGPL-3.0-only cho ứng dụng nội bộ; cách cấu hình giấy phép AGPL/thương mại để qua kiểm lúc chạy của 6.5+; giá giấy phép thương mại.

## 12. Nhật ký sửa đổi

| Ngày | Người sửa | Mục | Nội dung | Loại | Căn cứ |
|---|---|---|---|---|---|
| 25/12/2026 | solution-architect | §4.2 nhóm #4, §4.4 (mới) | PDFsharp 6.5+ đổi sang AGPL-3.0-only và chặn tạo PDF lúc chạy; giữ 6.2.4 (MIT); lựa chọn P0–P4 cho Project Owner | Bổ sung, Đề xuất | TASK-037 Q1; `TASK-037_Nghiem_thu.md` |
| 25/12/2026 | solution-architect | §4.5 (mới) | Chính sách bản vá gói bắc cầu | Bổ sung, Đề xuất | QC-TASK-037 QS-2 |
- Gói publish hiện có chứa DLL của `EntityFrameworkCore.Design` hay không: chưa kiểm (thư mục `bin` có `Humanizer.dll`, `Mono.TextTemplating.dll`, Roslyn).

Nguồn: [EF Core 11 What's New (Microsoft Learn)](https://learn.microsoft.com/en-us/ef/core/what-is-new/ef-core-11.0/whatsnew).
