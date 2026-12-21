# ADR-001: Quản lý source bằng Git và quan hệ với manifest SHA-256

| Mục | Nội dung |
|---|---|
| Trạng thái | **APPROVED** (Project Owner, 07/12/2026) |
| Ngày đề xuất | 06/12/2026 |
| Người đề xuất | solution-architect |
| Nguồn | CLAUDE.md "Khoảng trống cần ADR"; `TASK-027_Security_Performance_Report.md` §1 và §6; DEV-FIX-027A §2 (mở rộng phạm vi manifest) |
| Liên quan | ADR-004 (quy trình phát hành), ADR-006 (mỗi lần nâng gói là một commit), TASK-028 |
| Project Owner duyệt | 07/12/2026: APPROVED toàn bộ. PO-G1: nhà máy **có máy chủ Git nội bộ**, dùng làm remote. PO-G2: **có** dựng lịch sử từ snapshot TASK-025 và DEV-FIX-027A nếu bản sao khớp manifest. |

## 1. Bối cảnh

- `D:\thuancoder\MSA.StatisticalAnalyzer` **chưa phải Git repository**. Đã có `.gitignore` (loại `bin/`, `obj/`, `artifacts/`, `TestResults/`, `src/MSA.Analyzer.Web/App_Data/`, `*.db*`).
- Truy vết hiện dựa vào **source manifest SHA-256** do developer sinh bằng `make-manifest.ps1` (lưu trong `Report_progress\TASK-xxx\...\Test_Evidence\`).
  Mỗi lượt đối chiếu manifest đầu/cuối. Manifest gần nhất là DEV-FIX-027B: 162 tệp, SHA-256 tệp manifest `25C41D25…FEF8D`.
- Hạn chế của manifest:
  - Chỉ phủ `*.cs, *.cshtml, *.csproj, *.md, *.csv` dưới `src/tests/docs`, `appsettings*.json`, `launchSettings.json`, `site.css/js` và 2 LICENSE.
    *Ghi chú 21/12/2026 (TASK-040): phạm vi manifest mặc định nay là `TASK-036` của `scripts/make-manifest.ps1` — phạm vi TASK-032 (thêm `tools/**`, `web.config`, `*.slnx`) cộng `wwwroot/js/**` và `wwwroot/css/**` (`*.js`, `*.css`), trừ `wwwroot/lib/**`.*
    **Không phủ** thư viện JS cục bộ `wwwroot/lib/**` (jQuery, Bootstrap, Chart.js), `*.slnx`, `.gitignore`, `.config/dotnet-tools.json`, favicon.
    Vì vậy một thay đổi ở Chart.js hay tệp solution sẽ không bị phát hiện.
  - Không có lịch sử: không xem lại được thay đổi giữa hai lượt, không khôi phục được snapshot cũ nếu không có bản sao riêng
    (hiện chỉ có các thư mục `src-copy` rải rác của QC/developer).
  - Phát hiện lệch nhưng không cho biết lệch do ai, khi nào.
- Bằng chứng (báo cáo, `.trx`, ảnh, trace Playwright, workbook) nằm ngoài repo, ở `D:\thuancoder\Report_progress*`, và có dung lượng lớn.

## 2. Yêu cầu và ràng buộc

1. Mỗi lượt nghiệm thu phải gắn được với **một định danh source duy nhất, không sửa được** và tái tạo được (checkout lại → build lại → cùng manifest).
2. Không làm gián đoạn quy trình manifest đang dùng của developer/QC. Chuyển tiếp phải có giai đoạn chạy song song.
3. Không đưa vào repo: dữ liệu thật (`App_Data`, `*.db`), bí mật (chuỗi kết nối Production, chứng chỉ, khóa Data Protection), sản phẩm build, gói publish, bằng chứng nặng.
4. Byte của tệp sau khi checkout phải **giống hệt** byte đã băm trong manifest (nếu Git đổi ký tự xuống dòng thì manifest sẽ lệch).
5. Một máy phát triển Windows, nhiều vai trò (agent) dùng chung thư mục. Không cần quy trình nặng như GitFlow.

## 3. Các lựa chọn

### 3.1 Có dùng Git hay không

| Lựa chọn | Ưu | Nhược |
|---|---|---|
| A. Giữ nguyên, chỉ manifest | Không đổi gì | Không lịch sử, không rollback source, không phủ hết tệp |
| **B. Git cục bộ + remote nội bộ, giữ manifest song song** | Lịch sử, tag bất biến, diff, phủ mọi tệp được theo dõi, rollback source | Cần quy ước, cần một nơi lưu remote và sao lưu |
| C. Git trên dịch vụ đám mây (GitHub/Azure DevOps cloud) | Có sẵn PR, CI | Đưa mã nội bộ ra ngoài nhà máy; cần chính sách IT; phụ thuộc Internet |

### 3.2 Mô hình nhánh

| Lựa chọn | Ưu | Nhược |
|---|---|---|
| GitFlow (develop/release/hotfix) | Quen thuộc | Thừa cho một nhóm nhỏ, một sản phẩm, một môi trường |
| **Trunk-based đơn giản: `main` + nhánh ngắn theo TASK** | Đơn giản, khớp luồng TASK → QC → nghiệm thu | Cần kỷ luật: `main` chỉ nhận trạng thái đã nghiệm thu |

### 3.3 Định danh nghiệm thu

| Lựa chọn | Ưu | Nhược |
|---|---|---|
| Chỉ manifest SHA-256 | Đang dùng, SHA-256 | Không phủ hết tệp, không lịch sử |
| Chỉ commit/tag Git | Phủ hết tệp được theo dõi | Repo mặc định dùng SHA-1 (đã được gia cố chống va chạm nhưng không phải SHA-256); thay đổi thói quen ngay lập tức |
| **Tag Git + manifest SHA-256 sinh từ đúng tag đó** | Có cả hai: lịch sử + niêm phong SHA-256; chuyển tiếp êm | Thêm một bước sinh/so manifest khi tạo tag |

Repo định dạng SHA-256 của Git (`--object-format=sha256`) có tồn tại, nhưng một số máy chủ Git và công cụ chưa hỗ trợ đầy đủ. Không khuyến nghị.

## 4. Quyết định đề xuất

### 4.1 Đưa repo vào Git (lựa chọn B)

- Một repository duy nhất cho solution hiện tại, giữ nguyên cấu trúc thư mục: `src/`, `tests/`, `docs/`, `.config/`, `*.slnx`, `.gitignore`, `.gitattributes`, và thêm `scripts/`.
- `scripts/make-manifest.ps1`: đưa kịch bản sinh manifest vào repo (bản của DEV-FIX-027A, không đổi logic) để mọi vai trò dùng cùng một phiên bản.
- Remote: một repository trên máy chủ Git nội bộ nếu IT có (Gitea, GitLab CE, Azure DevOps Server). Nếu không có, dùng **bare repository trên ổ của máy chủ nội bộ**
  (ví dụ `\\<máy chủ>\git\msa-analyzer.git`), nằm trong phạm vi sao lưu của IT. Không dùng dịch vụ đám mây khi chưa có chính sách IT. **[Câu hỏi PO-G1]**

### 4.2 Giữ nguyên byte tệp: `.gitattributes`

Để manifest SHA-256 vẫn khớp sau checkout, lần nhập đầu **không chuẩn hóa xuống dòng**:

```gitattributes
# Giai đoạn chuyển tiếp: lưu nguyên byte, không đổi CRLF/LF, để manifest SHA-256 khớp sau checkout.
* -text
*.xlsx binary
*.png  binary
*.ttf  binary
```

Đặt thêm `git config core.autocrlf false` trên máy phát triển. Nếu sau này muốn chuẩn hóa xuống dòng, làm trong **một commit riêng**,
sinh manifest mới và để QC xác nhận lại (không gộp với thay đổi mã).

### 4.3 `.gitignore` bổ sung

Giữ các mục hiện có, thêm:

```gitignore
## Dữ liệu và bí mật: không bao giờ commit
**/App_Data/
*.db
*.db-shm
*.db-wal
*.sqlite*
appsettings.*.local.json
secrets.json
*.pfx
*.p12
*.key
*.pem
**/DataProtection-Keys/
.env

## Sản phẩm build, publish, test, nhật ký
publish/
*.trx
*.coverage
logs/
*.log
playwright-report/
test-results/
node_modules/
```

`appsettings.json` và `appsettings.Production.json` vẫn được commit vì chỉ chứa giá trị mặc định an toàn. Cấu hình riêng của máy chủ đặt bằng biến môi trường (ADR-004).
Kiểm tra trước commit đầu: tìm chuỗi `Password=`, `pwd=`, `BEGIN PRIVATE KEY`, tệp `.pfx` trong cây thư mục. Phải ra 0 kết quả.

### 4.4 Nhánh

| Nhánh | Mục đích | Quy tắc |
|---|---|---|
| `main` | Chỉ chứa các trạng thái **đã nghiệm thu** | Không commit trực tiếp. Chỉ fast-forward tới commit đã được QC kiểm và Project Owner nghiệm thu |
| `task/TASK-0xx-<mo-ta-ngan>` | Công việc của một TASK | Developer tạo từ `main`. Mỗi DEV-FIX là commit tiếp theo trên cùng nhánh |
| `docs/<mo-ta>` | Chỉ tài liệu (ADR, đặc tả, hướng dẫn) | Vai trò tài liệu tạo; merge vào `main` khi Project Owner duyệt tài liệu |

- Không rebase/squash commit **sau khi** đã giao QC: QC kiểm đúng commit nào thì commit đó được nghiệm thu. Nếu cần đưa `main` mới vào, rebase **trước** khi giao QC.
- Merge vào `main` bằng fast-forward (`git merge --ff-only`), để cây được nghiệm thu chính là cây trên `main`.

### 4.5 Quy ước commit

```text
<loại>(<mã>): <mô tả ngắn bằng tiếng Việt>

<thân: lý do, phạm vi, BUG/SP liên quan; "Không đổi công thức thống kê" nếu đúng>
```

- `<loại>`: `feat`, `fix`, `test`, `docs`, `refactor`, `build` (gói, csproj), `chore`, `ops` (cấu hình triển khai).
- `<mã>`: `TASK-028`, `BUG-017`, `DEV-FIX-029A`… Ví dụ: `fix(BUG-017): trả trang 404 tiếng Việt cho GET Worksheet với ID sai`.
- Một commit chỉ phục vụ một mục đích. Nâng gói tách commit riêng (ADR-006). Migration EF tách commit riêng, có ghi tên migration.

### 4.6 Tag và quan hệ với manifest

| Tag (annotated, không xóa, không dời) | Khi nào | Ai tạo |
|---|---|---|
| `qc/DEV-FIX-0xxx` hoặc `qc/TASK-0xx-rN` | Developer chuyển trạng thái `Pending Independent QC` | developer |
| `accept/TASK-0xx` | Project Owner ghi `Nghiệm thu` | Project Owner (hoặc người được giao, theo lệnh của Project Owner) |
| `release/<yyyy.MM.dd>-<n>` | Gói được triển khai lên máy chủ (ADR-004) | security-devops |

Nội dung tag annotated ghi: SHA-256 tệp manifest, số tệp manifest, số test (PASS/FAIL/SKIP), đường dẫn báo cáo.
Mỗi báo cáo Developer/QC ghi **cả** commit SHA (40 ký tự) **và** SHA-256 tệp manifest.

**Giai đoạn chuyển tiếp (ít nhất 2 lượt nghiệm thu):**

1. Manifest SHA-256 vẫn là căn cứ nghiệm thu chính. Commit/tag là thông tin bổ sung.
2. QC kiểm thêm: `git status --porcelain` rỗng (cây làm việc sạch), `git rev-parse HEAD` đúng commit được giao,
   và manifest sinh lại từ checkout của tag khớp manifest trong báo cáo.

**Sau chuyển tiếp** (Project Owner xác nhận):

1. Định danh nghiệm thu là `accept/TASK-0xx` + commit SHA.
2. Manifest SHA-256 **vẫn được sinh** và ghi trong tag làm niêm phong SHA-256. Mở rộng phạm vi manifest sang **mọi tệp được Git theo dõi**
   (`git ls-files`), gồm cả `wwwroot/lib/**`. Lần mở rộng này cần một lượt QC xác nhận riêng.
3. Baseline đầu mỗi lượt: `git status` sạch + `HEAD` = tag/commit được giao + manifest khớp. Lệch thì dừng, như quy tắc 1 của CLAUDE.md.

### 4.7 Lịch sử ban đầu

Thứ tự commit đầu, mỗi commit chỉ tạo khi bản sao source **khớp 100% manifest tương ứng**:

1. (Tùy chọn) Snapshot TASK-025 đã nghiệm thu (manifest DEV-FIX-009 `74C32FD1…E2DB`, 130 tệp), nếu tìm được bản sao khớp
   (ứng viên: `D:\thuancoder\Report_progress_QC\qc-task027\src-copy`). Tag `accept/TASK-025`.
2. (Tùy chọn) DEV-FIX-027A (`159FF064…8991`, 156 tệp). Ứng viên `D:\thuancoder\devfix027a-work\src-copy`. Tag `qc/DEV-FIX-027A`.
3. (Bắt buộc) Source hiện tại = DEV-FIX-027B (`25C41D25…FEF8D`, 162 tệp). Tag `qc/DEV-FIX-027B`. Nếu Project Owner nghiệm thu phần "E2E + gia cố HTTP"
   của TASK-027 thì thêm `accept/TASK-027` trên **cùng commit** (xem `TASK-027-remaining-plan.md`).
4. Commit tài liệu ADR (thư mục `docs/architecture/`) tách riêng, sau commit 3.

Bản sao nào không khớp manifest thì bỏ qua và ghi rõ trong báo cáo TASK-028. Không "sửa cho khớp".
Các tệp ngoài phạm vi manifest (`wwwroot/lib`, `.slnx`…) trong commit 1–2 lấy từ bản sao đó và ghi chú là chưa được manifest xác nhận.

### 4.8 Lưu trữ báo cáo và bằng chứng

- **Không** đưa `Report_progress`, `Report_progress_QC` vào repo mã: dung lượng lớn (trace Playwright, `.trx`, ảnh), nhiều tệp nhị phân, khác vòng đời với mã.
- Giữ nguyên vị trí hiện tại. Báo cáo tham chiếu commit SHA + tag. Thư mục báo cáo nằm trong phạm vi sao lưu (ADR-004).
- (Tùy chọn, sau) Repo Git riêng `msa-reports` chỉ chứa các tệp `.md` báo cáo/BUG để có lịch sử. Không chứa bằng chứng nhị phân hay workbook.

## 5. Hệ quả

- Thêm `.gitattributes`, cập nhật `.gitignore`, thêm `scripts/make-manifest.ps1`. Không thay đổi `src/`, `tests/`.
  Các tệp này nằm ngoài phạm vi manifest hiện tại, trừ `scripts/` nếu sau này mở rộng.
- Developer/QC thêm 2–3 lệnh Git vào bước baseline. Báo cáo có thêm trường commit SHA.
- Rollback source chỉ còn là `git checkout <tag>`, không phải tìm bản sao thủ công.
- Không thư viện mới. Cần Git for Windows trên máy phát triển và máy build.

## 6. Rủi ro và giảm thiểu

| Rủi ro | Mức | Giảm thiểu |
|---|---|---|
| Git đổi CRLF/LF làm manifest lệch hàng loạt | Cao nếu không xử lý | `* -text` + `core.autocrlf=false` (4.2). QC kiểm manifest sinh từ checkout sạch ở một thư mục khác |
| Lỡ commit bí mật hoặc CSDL | Cao | `.gitignore` (4.3), quét trước commit đầu; nếu lỡ commit thì coi bí mật đã lộ, đổi bí mật và viết lại lịch sử trước khi đẩy lên remote |
| Commit lên `main` khi chưa nghiệm thu | Trung bình | Quy tắc nhánh; nếu remote hỗ trợ, bật bảo vệ nhánh `main` |
| Remote nằm trên cùng máy với source, mất cả hai khi hỏng đĩa | Trung bình | Remote đặt trên máy chủ khác, nằm trong lịch sao lưu của IT |
| Nhiều vai trò dùng chung một cây làm việc, đổi nhánh của nhau | Trung bình | QC tiếp tục làm trên bản sao riêng (`git worktree` hoặc `git clone` vào thư mục QC) tại đúng tag `qc/...` |
| Hiểu nhầm commit SHA-1 là đủ, bỏ manifest | Thấp | 4.6: manifest SHA-256 vẫn giữ và ghi vào tag |

## 7. Kế hoạch thực hiện / chuyển đổi

TASK-028 (chi tiết trong `TASK-027-remaining-plan.md`):

1. security-devops: cài Git (nếu chưa có), chuẩn bị remote, viết `.gitattributes` và bổ sung `.gitignore`, quét bí mật.
2. developer: đưa `make-manifest.ps1` vào `scripts/`, xác minh các bản sao lịch sử (4.7), tạo commit/tag theo thứ tự, đẩy lên remote.
3. qc-tester: `git clone` sang thư mục mới, checkout từng tag, sinh manifest, so với manifest trong báo cáo (phải khớp 100%), kiểm `.gitignore` chặn được `App_Data`/`*.db`.
4. technical-writer (tùy chọn): một trang hướng dẫn ngắn "Quy trình Git cho từng vai trò" trong `docs/`.

## 8. Rollback

Git chỉ thêm thư mục `.git` và vài tệp cấu hình. Nếu Project Owner quyết định dừng: giữ remote làm lưu trữ, tiếp tục quy trình manifest như hiện nay.
Không ảnh hưởng mã, dữ liệu hay triển khai.

## 9. Tiêu chí kiểm chứng

1. Checkout sạch tag `qc/DEV-FIX-027B` ở thư mục mới → `make-manifest.ps1` → SHA-256 tệp manifest = `25C41D258A579FA7DA7D2CC8A0D7F156A7ABF0CB32EAC16636F820E7313FEF8D`, 162/162 tệp.
2. Mỗi tag tùy chọn (4.7) cũng khớp manifest tương ứng, hoặc được ghi là bị bỏ qua kèm lý do.
3. `git ls-files` không chứa tệp nào khớp `*.db*`, `App_Data`, `*.pfx`, `bin/`, `obj/`, `publish/`.
4. `dotnet build -c Release` và `dotnet test -c Release` trên checkout sạch: 0 lỗi, 0 cảnh báo; số test bằng số trong báo cáo DEV-FIX-027B (195 PASS, 0 SKIP).
5. Remote chứa đủ nhánh `main` và các tag. Clone lại từ remote cho kết quả như mục 1.

## 10. Giả định và câu hỏi cho Project Owner

- Giả định: chỉ một máy phát triển; chưa có CI server. CI/pipeline tự động là bước sau, do security-devops đề xuất.
- **PO-G1:** Nhà máy có máy chủ Git nội bộ không? Khuyến nghị: dùng nếu có; nếu không, bare repo trên máy chủ nội bộ có sao lưu.
- **PO-G2:** Có dựng lịch sử từ các snapshot cũ (4.7 bước 1–2) không? Khuyến nghị: **có**, nếu bản sao khớp manifest.
- **PO-G3:** Ai tạo tag `accept/...`? Khuyến nghị: Project Owner tự tạo, hoặc chỉ định developer tạo theo lệnh, ghi trong `TASK-xxx_Quyet_dinh_Project_Owner.md`.

## 11. NOT VERIFIED

- Chưa kiểm các bản sao `src-copy` cũ có khớp manifest DEV-FIX-009/027A không.
- Chưa kiểm hành vi `* -text` với mọi tệp hiện có (ví dụ tệp có BOM). Lý thuyết: Git lưu nguyên byte.
- Chưa có thông tin về máy chủ Git nội bộ.
