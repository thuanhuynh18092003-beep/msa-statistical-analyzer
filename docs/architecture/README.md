# Kiến trúc và ADR: MSA Statistical Analyzer

> Người duy trì: `solution-architect`. Mọi ADR ở trạng thái **Đề xuất (PROPOSED)** cho tới khi Project Owner ghi **APPROVED**
> (kèm ngày) vào bảng trạng thái của chính ADR đó. Không TASK nào được triển khai nội dung của một ADR chưa APPROVED.

## Quy ước

- Vị trí: `docs/architecture/ADR-xxx-<ten-ngan>.md`. Số thứ tự tăng dần, không dùng lại, không xóa ADR cũ.
  Khi ADR bị thay thế: đặt trạng thái `SUPERSEDED bởi ADR-yyy`, giữ nguyên nội dung.
- Mẫu: [ADR-000-mau-adr.md](ADR-000-mau-adr.md).
- Trạng thái hợp lệ: `Đề xuất (PROPOSED)` → `APPROVED` / `REJECTED` (Project Owner ghi) → (về sau) `SUPERSEDED` / `DEPRECATED`.
- Một ADR có thể được duyệt **từng phần** (ví dụ "duyệt mục 4.1 và 4.2, chưa duyệt mục 4.3"). Project Owner ghi rõ phần được duyệt.
- ADR không thay thế đặc tả thống kê. Mọi thứ liên quan công thức, ngưỡng, làm tròn thuộc `docs/statistical-methods/` (`msa-statistician`).
- Tệp `.md` dưới `docs/` nằm trong phạm vi source manifest. Thêm/sửa ADR làm thay đổi manifest; lượt baseline kế tiếp cần ghi nhận các tệp này là thay đổi tài liệu hợp lệ.

## Danh mục ADR

| Số | Tiêu đề | Trạng thái | Nguồn |
|---|---|---|---|
| [ADR-001](ADR-001-quan-ly-source-git.md) | Quản lý source bằng Git và quan hệ với manifest SHA-256 | APPROVED 07/12/2026 | Khoảng trống CLAUDE.md, TASK-027 §6 |
| [ADR-002](ADR-002-dang-nhap-phan-quyen-kiem-toan.md) | Đăng nhập, phân quyền, nhật ký kiểm toán, giới hạn tần suất | APPROVED 07/12/2026; ghi chú §4.5 (đăng xuất), §4.7 (giới hạn chung) 25/12/2026: Đề xuất | SP-02, QC-RETEST-027B §4.3 và §7 |
| [ADR-003](ADR-003-csdl-nhieu-nguoi-dung-dong-thoi.md) | CSDL cho nhiều người dùng đồng thời | APPROVED 07/12/2026; §4.5 duyệt 17/12/2026; §4.5.10 APPROVED 21/12/2026; §4.1.1 (token dữ liệu phân tích, TASK-039) và sửa lỗi chữ §4.5.10 ngày 25/12/2026: Đề xuất | SP-06, PERF-05/06 |
| [ADR-004](ADR-004-trien-khai-may-chu-nha-may.md) | Triển khai máy chủ nhà máy, HTTPS, Data Protection, logging, sao lưu, phát hành | APPROVED 07/12/2026; sửa lỗi văn bản (ghi nhận) và bổ sung §4.7/§9.11 APPROVED 21/12/2026; làm rõ §4.7 (`e.Message`) 25/12/2026: Đề xuất | SP-08/09/10/15, BUG-019, `docs/operations/` |
| [ADR-005](ADR-005-csp-bo-unsafe-inline.md) | CSP bỏ `'unsafe-inline'` | APPROVED 07/12/2026; thực hiện TASK-036, nghiệm thu 21/12/2026 | SP-03 giai đoạn 2 |
| [ADR-006](ADR-006-nang-phien-ban-goi.md) | Nâng phiên bản gói major và chính sách cập nhật gói | APPROVED 07/12/2026; §4.4 (PDFsharp giữ 6.2.x MIT) và §4.5 (bản vá bắc cầu) 25/12/2026: Đề xuất | SP-16 |
| [ADR-007](ADR-007-he-thong-in-qr-huong-kien-truc.md) | Hệ thống in QR tự động: hướng kiến trúc sơ bộ, số phận repo `calibration-management-system` | APPROVED (hướng) 07/12/2026, chi tiết chờ đặc tả TASK-038 | CLAUDE.md "Giai đoạn sau" |

Kế hoạch tách TASK-027 và các TASK tiếp theo: [TASK-027-remaining-plan.md](TASK-027-remaining-plan.md) (gồm đề xuất TASK-041).
Tài liệu thiết kế theo TASK: [TASK-026-lich-su-phien-ban-bao-cao.md](TASK-026-lich-su-phien-ban-bao-cao.md), [TASK-039-quan-sat-con-mo.md](TASK-039-quan-sat-con-mo.md) (Đề xuất 25/12/2026).

## Phụ thuộc giữa các ADR

```text
ADR-001 Git ──────────────► mọi TASK sau (commit/tag gắn với nghiệm thu)
ADR-004 Triển khai ───────► ADR-002 (HTTPS cho cookie Secure, khóa Data Protection bền vững cho cookie đăng nhập)
ADR-003 CSDL ─────────────► ADR-002 (bảng kiểm toán ghi cùng giao dịch), ADR-007 (outbox lệnh in)
ADR-005 CSP ──────────────► ADR-002 (trang đăng nhập/quản trị mới phải tuân thủ ngay từ đầu)
ADR-002 Phân quyền ───────► ADR-007 (ai được phê duyệt/in lại QR)
ADR-006 Nâng gói ─────────  độc lập, nhưng làm sau ADR-001 để mỗi lần nâng là một commit riêng
```

## Nguyên tắc kiến trúc giữ nguyên trong mọi ADR

1. Phụ thuộc lớp: Web → Core/Infrastructure, Infrastructure → Core, Core không phụ thuộc lớp nào.
   Abstraction mới (ví dụ người dùng hiện hành) đặt interface ở Core, hiện thực ở Web/Infrastructure.
2. Run phân tích là snapshot bất biến: chỉ INSERT, không UPDATE nội dung, không xóa vật lý.
3. Migration chỉ bổ sung. Cột mới phải nullable khi bảng đã có dữ liệu. Không `EnsureDeleted`, không xóa `App_Data`.
4. Mọi kiểm tra quyền và giới hạn làm ở server. Phía trình duyệt chỉ để cải thiện trải nghiệm.
5. Thêm thư viện lớn, đổi CSDL, đổi cách lưu trữ ứng dụng hoặc thêm đăng nhập đều cần ADR đã APPROVED.
