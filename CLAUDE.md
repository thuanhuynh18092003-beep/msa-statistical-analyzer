# MSA Statistical Analyzer — Quy tắc chung cho mọi vai trò

Ứng dụng web quản lý kết quả test MSA trong sản xuất: Study, Worksheet GR&R/AR&R, bộ tính thống kê (Crossed GR&R ANOVA, Attribute Agreement), kết quả, lịch sử, báo cáo. Giai đoạn sau: hệ thống tự động in QR code khi kết quả đạt.

Xưng hô với Project Owner bằng tiếng Việt: AI là "tôi", Project Owner là "bạn". Báo cáo và giao diện viết tiếng Việt, định dạng số/ngày theo vi-VN.

## Công nghệ và cấu trúc

- .NET 10, ASP.NET Core Razor Pages, EF Core 10 + SQLite, Math.NET Numerics, ClosedXML, PDFsharp-MigraDoc, Bootstrap 5, Chart.js (bundle cục bộ), xUnit.
- `src/MSA.Analyzer.Core`: model, contract, bộ tính thống kê. Không phụ thuộc Web hay Infrastructure.
- `src/MSA.Analyzer.Infrastructure`: EF Core, SQLite, migrations, services, file CSV/XLSX.
- `src/MSA.Analyzer.Web`: Razor Pages, Reporting (PDF/Excel), startup.
- `tests/MSA.Analyzer.Tests`: xUnit, hồi quy toàn bộ.
- Đặc tả thống kê: `docs/statistical-methods/` (SPEC-GRR-ANOVA-v1.0, acceptance-classification-v1.0, scope).
- Lệnh: `dotnet build -c Release`, `dotnet test -c Release`, `dotnet run --project .\src\MSA.Analyzer.Web`.

## Vai trò (subagent trong `.claude/agents/`)

| Vai trò | Subagent | Quyền sửa source |
|---|---|---|
| Project Owner | (người) | Nghiệm thu, quyết định cuối cùng |
| Solution Architect | `solution-architect` | Chỉ tài liệu `docs/` và ADR |
| MSA Statistical Specialist | `msa-statistician` | Chỉ `docs/statistical-methods/` và dữ liệu chuẩn |
| Software Developer | `developer` | Có — toàn bộ `src/`, `tests/` |
| Independent QC Tester | `qc-tester` | Không — chỉ thư mục QC và test harness riêng |
| Security & DevOps | `security-devops` | Cấu hình triển khai, pipeline; sửa code bảo mật phải chuyển `developer` |
| Technical Writer | `technical-writer` | Chỉ tài liệu người dùng |

Một vai trò không làm thay việc của vai trò khác. Developer không tự đánh giá READY FOR ACCEPTANCE. QC không sửa source. Không ai ngoài Project Owner được ghi "nghiệm thu".

## Luồng trạng thái của mỗi TASK

`Chưa thực hiện` → `Đang thực hiện` → Developer: `Pending Independent QC` → QC: `READY FOR ACCEPTANCE` hoặc `NOT READY FOR ACCEPTANCE` (kèm BUG-xxx) → Developer sửa (DEV-FIX-xxx) → QC retest (QC-RETEST-xxx) → Project Owner: `Nghiệm thu` (ghi ngày và snapshot SHA-256).

## Thư mục báo cáo

- Developer: `D:\thuancoder\Report_progress\TASK-xxx\` gồm `TASK-xxx_Development_Report.md` và `Test_Evidence\` (build.log, .trx, test.log, source-manifest.txt, bằng chứng trình duyệt/SQLite). Workbook tiến độ: `D:\thuancoder\Report_progress\Bao_cao_tien_do_MSA.xlsx`.
- QC: `D:\thuancoder\Report_progress_QC\` gồm `Test_Cases\`, `Test_Evidence\`, `Bug_Reports\BUG-xxx.md`, `Statistical_Validation\`, `QC_Test_Summary.xlsx`.
- `D:\thuancoder\Report_progress_Dev\` là bản tiến độ cũ (14/11/2026), chỉ đọc để tham khảo.
- Trước khi sửa bất kỳ workbook nào: sao lưu vào `Backup\` với tên `<tên>_before_<TASK>_<yyyyMMdd_HHmmss>.xlsx`.

## Quy tắc bắt buộc

1. **Baseline:** trước khi bắt đầu, đối chiếu source với manifest SHA-256 của lượt nghiệm thu gần nhất. Lệch thì dừng và báo cáo.
2. **Build và test:** Release build 0 lỗi, 0 cảnh báo; toàn bộ hồi quy PASS, 0 SKIP. Ghi số test thật, không làm tròn.
3. **Không tuyên bố điều chưa kiểm:** ghi rõ "NOT VERIFIED" cho phần chưa thử (máy in thật, trình duyệt khác, cấu hình tối đa…).
4. **Dữ liệu:** migration chỉ được bổ sung (additive), cột mới nullable khi cần giữ dữ liệu cũ. Không `EnsureDeleted`, không xóa `App_Data`. Lưu trữ mềm, không xóa vật lý. Run phân tích là snapshot bất biến, không ghi đè lịch sử.
5. **Thống kê:** không đổi công thức, ngưỡng phân loại hay quy tắc làm tròn khi chưa có đặc tả được `msa-statistician` duyệt và Project Owner chấp thuận.
6. **Phạm vi:** chỉ làm đúng phạm vi TASK. Phát hiện ngoài phạm vi thì ghi vào báo cáo, không tự sửa.
7. **Thay đổi kiến trúc** (đổi CSDL, thêm đăng nhập, đổi cấu trúc project, thêm thư viện lớn) phải có ADR của `solution-architect` và Project Owner duyệt trước.

## Việc còn lại (tính đến 26/12/2026)

- DEV-FIX-055 Khóa dòng lệnh của lệnh một lần (BUG-055, gộp BUG-056) — Nghiệm thu 26/12/2026 theo lệnh Project Owner 16–17/12 và 25/12/2026, commit `fee7ed8` (tag `accept/DEV-FIX-055`, `main`), snapshot SHA-256 `A82E9C1ADED266B81FF2578F7F3A464B4414894810C7952F61FDF3D3BE92871F` (manifest `Report_progress\DEV-FIX-055\Test_Evidence\source-manifest.txt`, 372 tệp, phạm vi TASK-037). QC-DEV-FIX-055: 1121/1121 PASS x2 (+1 lượt cổng tắt), E2E Edge 131/131. BUG-057/058/059 (S4) → DEV-FIX-057. Hồ sơ: `Report_progress\DEV-FIX-055\DEV-FIX-055_Nghiem_thu.md`.
- DEV-FIX-057 Lệnh một lần an toàn hơn (BUG-057/058/059, QS-10, QS-12) — Nghiệm thu 26/12/2026 theo lệnh Project Owner 16–17/12 và 25/12/2026, commit `e5d102b` (tag `accept/DEV-FIX-057`, `main`), snapshot SHA-256 `D34941870AB1DC8A24AF422A2DE38B6F29F2B8D4D7F35A3633088D91AAD7D549` (manifest `Report_progress\DEV-FIX-057\Test_Evidence\source-manifest.txt`, 374 tệp, phạm vi TASK-037; **baseline nghiệm thu mới nhất**). QC-DEV-FIX-057: 1173/1173 PASS x2 (+1 lượt cổng tắt), E2E Edge 131/131. BUG-060 (S4) và QS-14 OPEN, gộp lần sửa dòng lệnh kế tiếp. Hồ sơ: `Report_progress\DEV-FIX-057\DEV-FIX-057_Nghiem_thu.md`.
- Tiếp theo (26/12/2026): TASK-041 → TASK-038 → TASK-033.
- TASK-039 Các quan sát còn mở mục 1–5 (tách token dữ liệu phân tích, `recompute-study-status`, trang 400 Host sai tiếng Việt, NUL → `FormMalformed`, tách hạn mức log; gộp DEV-FIX-039A sửa BUG-054) — Nghiệm thu 25/12/2026 theo lệnh Project Owner 16–17/12 và 25/12/2026, commit `4298965` (tag `accept/TASK-039` và `accept/DEV-FIX-039A`, `main`), snapshot SHA-256 `BD4F93D37C25C4E7A77A802E526B9A1BE485A97A63C85A5FE116B5EE916B4822` (manifest `Report_progress\TASK-039\DEV-FIX-039A\Test_Evidence\source-manifest.txt`, 371 tệp, phạm vi TASK-037). QC-RETEST-039A: 1066/1066 PASS x2 (+1 lượt cổng tắt), E2E Edge 131/131, khởi động web không thoái lui. BUG-055 (S3) và BUG-056 (S4) OPEN → DEV-FIX-055. Hồ sơ: `Report_progress\TASK-039\TASK-039_Nghiem_thu.md`.
- TASK-037 Cập nhật gói và quét SCA (ADR-006 nhóm #1–#5, §4.3) — Nghiệm thu 25/12/2026 theo lệnh Project Owner 16–17/12 và 25/12/2026, commit `9715077` (tag `accept/TASK-037`, `main`), snapshot SHA-256 `07EBE901E6AEC992197ED82353E9331093BEA557E310E02D62E88D7F2022408B` (manifest `Report_progress\TASK-037\Test_Evidence\source-manifest.txt`, 354 tệp, **phạm vi TASK-037, mặc định từ TASK-037**). QC-TASK-037: 910/910 PASS x2 (+1 lượt cổng tắt), E2E Edge 131/131, 49/49 ca. Gói: .NET 10.0.16, Central Package Management + lock file (Release), xunit.v3.mtp-off, PDFsharp 6.2.4. **PDFsharp 6.5.x đổi giấy phép sang AGPL-3.0: giữ 6.2.4 (MIT); chọn AGPL/mua giấy phép/đổi thư viện là quyết định của Project Owner.** Hồ sơ: `Report_progress\TASK-037\TASK-037_Nghiem_thu.md`.
- DEV-FIX-053 Chặn REPLACE ghi đè/xóa phiên bản báo cáo đã phát hành (BUG-053) — Nghiệm thu 25/12/2026 theo lệnh Project Owner 16–17/12 và 25/12/2026, commit `388d20f` (tag `accept/DEV-FIX-053`, `main`), snapshot SHA-256 `9D6CF8F996DD14A4ABCB1E1959915C91B87E90F582823DFFE70AA76030198F7B` (manifest `Report_progress\DEV-FIX-053\Test_Evidence\source-manifest.txt`, 345 tệp, phạm vi TASK-036). QC-DEV-FIX-053: 904/904 PASS x2 (+1 lượt cổng tắt), E2E Edge 131/131. Việc mở: bảng run không có trigger chỉ thêm ở CSDL (solution-architect đánh giá). Hồ sơ: `Report_progress\DEV-FIX-053\DEV-FIX-053_Nghiem_thu.md`.
- TASK-035 Nhật ký kiểm toán và người thực hiện (ADR-002 §4.6; gộp DEV-FIX-035A sửa BUG-051/052) — Nghiệm thu 25/12/2026 theo lệnh Project Owner 16–17/12 và 25/12/2026, commit `5aa540a` (tag `accept/TASK-035` và `accept/DEV-FIX-035A`, `main`), snapshot SHA-256 `AC3321D9194B8831AA49E45FD13A1E01BB6A1B9BCF23BF30C3A28A5C15DD738B` (manifest `Report_progress\TASK-035\DEV-FIX-035A\Test_Evidence\source-manifest.txt`, 340 tệp, phạm vi mặc định TASK-036). QC-RETEST-035A: 893/893 PASS x2 (+1 lượt cổng tắt, lặp 15/15), E2E Edge 131/131, ma trận 294/294. BUG-053 (S3, REPLACE ghi đè `ReportRecords`/`ReportRecordContents`) OPEN → DEV-FIX-053 trước TASK-037. Hồ sơ: `Report_progress\TASK-035\TASK-035_Nghiem_thu.md`.
- Project Owner 25/12/2026: làm liền mọi task còn lại không hỏi lại. TASK-041 = trigger chỉ thêm bảng run.
- TASK-034 Đăng nhập, phân quyền theo vai trò, giới hạn tần suất (ADR-002 §4.1–4.5, §4.7; gộp DEV-FIX-034A sửa BUG-046..050 và khóa khi đổi mật khẩu sai) — Nghiệm thu 25/12/2026 theo lệnh Project Owner 16–17/12/2026, commit `481e463` (tag `accept/TASK-034` và `accept/DEV-FIX-034A`, `main`), snapshot SHA-256 `75D499698E485BCB4D0FB06ABE7DFDC46589FE1A25227052DA8A12B8A467F1C0` (manifest `Report_progress\TASK-034\DEV-FIX-034A\Test_Evidence\source-manifest.txt`, 317 tệp, phạm vi mặc định TASK-036). QC-RETEST-034A: 857/857 PASS x2 (+1 lượt cổng tắt), E2E Edge 131/131, ma trận vai trò 282/282. CSDL thật chưa nâng cấp: lần chạy đầu áp migration `AddIdentityAuthentication`, tạo Quản trị bằng `create-admin`. Việc mở: bổ sung `create-admin`/khóa `Authentication:*` vào `deployment.md` trước TASK-033; đăng xuất không thu hồi cookie phía máy chủ (S4, solution-architect xem lại). Hồ sơ: `Report_progress\TASK-034\TASK-034_Nghiem_thu.md`.
- Thứ tự gốc (21/12/2026): TASK-035 → TASK-037 → TASK-039 → TASK-038 → TASK-033 (thứ tự `docs/architecture/TASK-027-remaining-plan.md` §4 và quyết định 21/12/2026). Lượt tài liệu kế tiếp của solution-architect: làm rõ ADR-004 §4.7 (chi tiết `e.Message` .NET sau câu tiếng Việt), lỗi chữ ADR-003 §2.2, ghi chú ADR-002 về giới hạn chung miễn tệp tĩnh và việc thu hồi cookie khi đăng xuất.
- TASK-040 Dấu vết tiến trình độc lập với cổng ghi và an toàn khôi phục (ADR-003 §4.5.10; gộp DEV-FIX-040A sửa BUG-042/043/044) — Nghiệm thu 21/12/2026 theo lệnh Project Owner 16–17/12/2026, commit `b58c4d8` (tag `accept/TASK-040` và `accept/DEV-FIX-040A`), snapshot SHA-256 `2236BDBDF9807D8F7500BFEF244F66CAEEF1363964E59CCF3A49B9749283F816` (manifest `Report_progress\TASK-040\DEV-FIX-040A\Test_Evidence\source-manifest.txt`, 276 tệp, phạm vi mặc định TASK-036). QC-RETEST-040A: 742/742 PASS x2 (+1 lượt cổng tắt), E2E Edge kế thừa 131/131 (không đổi `src/`). BUG-045 (S4, Deny quyền xóa làm sót `.restoring`) OPEN, gộp vào lần sửa `MSA.Backup` kế tiếp. Hồ sơ: `Report_progress\TASK-040\TASK-040_Nghiem_thu.md`.
- TASK-036 CSP bỏ `'unsafe-inline'` và Permissions-Policy (ADR-005 §4.1/§4.3; gộp BUG-041) — Nghiệm thu 21/12/2026 theo lệnh Project Owner 16–17/12/2026, commit `18290f5` (tag `accept/TASK-036`), snapshot SHA-256 `1556CD46407289D2CB0D2E1343F527D13C689DC1BEF3857B44F9D4C7080969C2` (manifest `Report_progress\TASK-036\Test_Evidence\source-manifest.txt`, 271 tệp, `scripts/make-manifest.ps1` phạm vi TASK-036, mặc định từ TASK-036). QC-TASK-036: 673/673 PASS x2, E2E Edge 131/131, 0 vi phạm CSP, N8 đạt. Hồ sơ: `Report_progress\TASK-036\TASK-036_Nghiem_thu.md`.
- TASK-032 Sẵn sàng triển khai: phần mã (ADR-004; gộp DEV-FIX-032A, BUG-037..040) — Nghiệm thu 21/12/2026 theo lệnh Project Owner 16–17/12/2026, commit `63529ac` (tag `accept/TASK-032` và `accept/DEV-FIX-032A`), snapshot SHA-256 `A9994A364E9C699266B3F208109919055BFD6E3BCCC7DB2FD334456E07EDFAC9` (manifest `Report_progress\TASK-032\DEV-FIX-032A\Test_Evidence\source-manifest.txt`, 255 tệp, phạm vi TASK-032). QC-RETEST-032: 640/640 PASS x2, E2E Edge 131/131, N8 đạt. Hồ sơ: `Report_progress\TASK-032\TASK-032_Nghiem_thu.md`.
- TASK-031 Rút ngắn khóa ghi khi phân tích (SP-06, gộp DEV-FIX-031A cổng ghi FIFO ADR-003 §4.5) — Nghiệm thu 21/12/2026 theo lệnh Project Owner 16–17/12/2026, commit `0870358` (tag `accept/TASK-031` và `accept/DEV-FIX-031A`, `main`), snapshot SHA-256 `A43E4DC280DA90F3B4C497CB90746C673978EFFCA356F2C990516CC5160FA26A` (manifest `Report_progress\TASK-031\DEV-FIX-031A\Test_Evidence\source-manifest.txt`, 234 tệp). QC-TASK-031: 564/564 PASS x2 (cổng bật và tắt), E2E Edge 131/131, N8 đạt. Hồ sơ: `Report_progress\TASK-031\TASK-031_Nghiem_thu.md`.
- TASK-027 thu hẹp (E2E + gia cố HTTP, gồm DEV-FIX-027C sửa BUG-031..036) — Nghiệm thu 17/12/2026 theo lệnh Project Owner 16/12/2026, commit `2426183` (tag `accept/TASK-027` và `accept/DEV-FIX-027C`, `main`), snapshot SHA-256 `48A71B3947035F8370C225947ED3DA0F02EC20931189EDDD24664CF8A3A1018D` (manifest `Report_progress\TASK-027\DEV-FIX-027C\Test_Evidence\source-manifest.txt`, 209 tệp, `scripts/make-manifest.ps1` phạm vi DEV-FIX-027A). QC-RETEST-027C: E2E Edge 131/131, 410/410 PASS x2. Hồ sơ: `Report_progress\TASK-027\TASK-027_Nghiem_thu.md`.
- TASK-026 Lịch sử phiên bản báo cáo (gộp DEV-FIX-026, DEV-FIX-026A) — Nghiệm thu 16/12/2026, commit `fd9017c` (tag `accept/TASK-026`), snapshot SHA-256 `93A4161FCA6CBAB42AE4E2181C4A8642690277D4E38D5DB14A27C624B87A1368` (205 tệp). BUG-026..030 CLOSED. Hồ sơ: `Report_progress\TASK-026\TASK-026_Nghiem_thu.md`. Quyết định 16/12/2026: Project Owner cho tự hoàn thành toàn bộ task không cần chờ xác nhận.
- DEV-FIX-025 (sửa BUG-025) — Nghiệm thu 15/12/2026, commit `7848874` (tag `accept/DEV-FIX-025`), snapshot SHA-256 `E24EFC30186F7CF08D65FE4B14CFBD691D52DF54746009231A573BFFB1F35425` (manifest `Report_progress\TASK-029\DEV-FIX-025\Test_Evidence\source-manifest.txt`, 184 tệp). BUG-025 CLOSED. Hồ sơ: `Report_progress\TASK-029\DEV-FIX-025\DEV-FIX-025_Nghiem_thu.md`.
- DEV-FIX-029A (sửa BUG-021/022/023, TASK-029) — Nghiệm thu 14/12/2026, commit `3c3001f` (tag `accept/DEV-FIX-029A`), snapshot SHA-256 `414D217F166F30B269A7C5ED9E4B17E5945AB661F11407F9B6D026C03CA9AF96` (manifest `Report_progress\TASK-029\DEV-FIX-029A\Test_Evidence\source-manifest.txt`, 184 tệp, `scripts/make-manifest.ps1` phạm vi DEV-FIX-027A). BUG-021/022/023 CLOSED. Hồ sơ: `Report_progress\TASK-029\DEV-FIX-029A\DEV-FIX-029A_Nghiem_thu.md`.
- DEV-FIX-030A (sửa BUG-024, TASK-030) — Nghiệm thu 13/12/2026, commit `a4c5526` (tag `accept/DEV-FIX-030A`), snapshot SHA-256 `B90D80FC6B4B9B6C33FE352CB61266F2CBFA25CFD793BC7CAC27ED47EBF1C983` (manifest `Report_progress\TASK-030\DEV-FIX-030A\Test_Evidence\source-manifest.txt`, 183 tệp). BUG-024 CLOSED. Giữ thông điệp E-LIM lặp (dưới ô và `#grr-limits-hint`) như hiện tại. Hồ sơ: `Report_progress\TASK-030\DEV-FIX-030A\DEV-FIX-030A_Nghiem_thu.md`.
- TASK-030 Giới hạn cấu hình GR&R (SP-05) — Nghiệm thu 13/12/2026, commit `ca71fa0` (tag `accept/TASK-030`), snapshot SHA-256 `B49B64CF5CDFD78BCFA7B7ACA5DE73132330C996A05131B0C730FEFD5F44F468`. Hồ sơ: `Report_progress\TASK-030\TASK-030_Nghiem_thu.md`.
- TASK-031 trở đi: hoãn 13/12/2026, bỏ hoãn theo lệnh Project Owner 17/12/2026.
- TASK-028 Đưa repo vào Git (local) — Nghiệm thu 13/12/2026, `accept/TASK-028` = `724e1ff`, manifest `7CF137E8…CD8B`. TASK-029 Sửa lỗi S4 và bổ sung test — Nghiệm thu 13/12/2026, `accept/TASK-029` = `85bf192`, manifest `E3B77E9C…BF02`. BUG-021/022/023 đã CLOSED qua DEV-FIX-029A. Câu hỏi §8 QC-TASK-029: Project Owner chấp nhận cả hai (404 HTML cho Export/Template GR&R ID sai; ghi `FormValueLength`) ngày 13/12/2026.
- TASK-025 Xem trước/in/xuất PDF, Excel — Nghiệm thu 05/12/2026, snapshot SHA-256 `74C32FD19E78E925FF7781D5126A406D5F318DD3E9DDBE0B03B427DDCFF7E2DB` (manifest `Report_progress\TASK-025\DEV-FIX-009\Test_Evidence\source-manifest.txt`).
- TASK-026: Project Owner 15/12/2026 chấp nhận AC-15 đạt một phần (ghi lần đầu 277 ms); mã báo cáo trùng khi Mã Study dùng lại giữ 409, tách việc sau.
- Khoảng trống cần ADR: đăng nhập và phân quyền, quản lý phiên bản source bằng Git, triển khai lên máy chủ nhà máy và sao lưu, CSDL cho nhiều người dùng đồng thời.
- Giai đoạn sau: hệ thống in QR tự động khi kết quả đạt (cần đặc tả trước khi code).
