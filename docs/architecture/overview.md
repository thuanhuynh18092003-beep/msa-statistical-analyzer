# Architecture overview

MSA Statistical Analyzer uses a small layered ASP.NET Core architecture.

- `MSA.Analyzer.Web` owns Razor Pages, presentation concerns and application startup.
- `MSA.Analyzer.Core` owns statistical input models, result contracts and calculator interfaces.
- `MSA.Analyzer.Infrastructure` owns EF Core, SQLite, Excel integration and future repositories.
- `MSA.Analyzer.Tests` verifies Core behavior and will host later integration tests.

Phase 1 introduces `IStudyService` and `IDashboardService` contracts in Core with EF Core implementations in Infrastructure. Razor Page models depend only on these interfaces. Study writes use transactions, server-side validation and optimistic concurrency tokens.

Dependency direction is Web to Core and Infrastructure, Infrastructure to Core, and Tests to Core. Core has no dependency on presentation or persistence.

## Bất biến kiến trúc về dữ liệu và ghi CSDL

### A. Mọi thao tác ghi dữ liệu đầu vào phải đổi `ConcurrencyToken` trong cùng giao dịch

"Dữ liệu đầu vào" của một Study là mọi thứ bộ tính dùng để ra kết quả: số đo GR&R (`GrrObservation`), đánh giá AR&R (`ArrAssessment`), giá trị chuẩn AR&R (`ArrReference`),
cấu hình phân tích (`StudyConfiguration`) và cờ lưu trữ (`AnalysisStudy.IsArchived`).

**Bất biến:** bất kỳ lần `SaveChanges` nào thêm, sửa hoặc xóa dữ liệu đầu vào của một Study thì trong **cùng lần ghi đó** Study phải được tạo mới hoặc nhận `ConcurrencyToken` mới
(và tăng `DatasetVersion` khi đổi dữ liệu đo). Không có ngoại lệ, kể cả nhập tệp, sao chép Study, công cụ quản trị hay dịch vụ nền thêm sau này.

**Vì sao:** phân tích chạy ba pha (ADR-003 §4.1): đọc dữ liệu trong một giao dịch đọc trì hoãn, tính **ngoài** giao dịch, rồi ghi run trong giao dịch ngắn sau khi kiểm token,
`DatasetVersion`, `IsArchived` vẫn như lúc đọc. Kiểm "token không đổi" chỉ chứng minh "dữ liệu không đổi" khi bất biến này đúng.
Một đường ghi quên đổi token sẽ tạo run **gắn token hiện hành nhưng tính trên dữ liệu cũ** — vi phạm yêu cầu run là snapshot bất biến và không tự phát hiện được.

**Hệ quả bắt buộc:**
- Run lưu `SnapshotToken`; chỉ mục duy nhất `(StudyId, SnapshotToken, AlgorithmVersion)`: cùng snapshot chỉ có một run.
- Thao tác **không** đổi dữ liệu đầu vào thì **không** đổi token (ví dụ phát hành báo cáo TASK-026 chỉ đổi `Status`), để run hiện hành không bị coi là lịch sử.
- Pha ghi của phân tích không được bỏ bước đọc lại token/version/lưu trữ, kể cả khi đã có cổng ghi (phần B).

**Bảo vệ bằng test** (`tests/MSA.Analyzer.Tests/Task031/TokenInvariantTests.cs`):
- `EveryInputWritePath_RenewsConcurrencyToken_InSameSave`: một `SaveChangesInterceptor` kiểm từng đường ghi (lưu GR&R, lưu AR&R, nhập AR&R, sửa cấu hình, sửa mô tả, lưu trữ, tạo/nhân bản).
- `InputWriteSites_InSource_MatchReviewedCatalog`: dây báo quét `src`, đếm lời gọi ghi dữ liệu đầu vào theo từng tệp và so với danh mục đã review.

**Khi thêm đường ghi mới** (TASK bất kỳ): (1) đổi token trong cùng `SaveChanges`; (2) thêm ca vào test bất biến; (3) cập nhật danh mục dây báo kèm chú thích đường ghi;
(4) solution-architect review mục này. Bỏ bước nào thì dây báo đỏ — không được "sửa" test bằng cách chỉ tăng số đếm.

### A2. Token dữ liệu phân tích chỉ đổi khi dữ liệu phân tích đổi (TASK-039)

`ConcurrencyToken` vẫn đổi ở mọi lần ghi (phần A). Run lưu `SnapshotToken` = **token phân tích hiệu lực** `StudyTokens.Effective(study)`. Hiện hành/lịch sử là `SnapshotToken != Effective(study)`.
Token phân tích đổi khi và chỉ khi số đo, đánh giá/chuẩn, thuộc tính `StudyConfiguration` hoặc `Type` đổi. Sửa mô tả, lưu trữ, phân tích, phát hành báo cáo không đổi token phân tích.
Mọi phép gán token chỉ nằm trong `StudyTokens`. Bảo vệ: `Task039.AnalysisTokenInvariantTests`, dây báo `TokenAssignments_OnlyInStudyTokens`.
Thêm đường ghi mới: chọn `RenewAnalysisData` hoặc `RenewRowOnly`, thêm ca vào hai test bất biến, solution-architect review.

### B. Mọi giao dịch ghi đi qua cổng ghi FIFO trong tiến trình (ADR-003 §4.5)

SQLite chỉ cho một người ghi tại một thời điểm. Ứng dụng xếp hàng các giao dịch ghi trong bộ nhớ (`SqliteWriteGate`, Infrastructure) theo thứ tự đến,
gắn vào EF bằng interceptor nên mọi `BeginTransaction`/`SaveChanges` tự đi qua cổng. Giao dịch đọc trì hoãn không qua cổng và **phải chỉ đọc**.

**Quy tắc:**
- Trong giao dịch ghi (đang giữ cổng) chỉ làm việc CSDL: không tính thống kê, không dựng PDF/XLSX, không đọc/ghi tệp, không gọi mạng/máy in, không chờ khóa khác.
  Thứ tự khóa: limiter phân tích và khóa phát hành báo cáo theo Study luôn lấy **trước** cổng, không bao giờ lấy khi đang giữ cổng.
- Không mở giao dịch ghi lồng trên hai `DbContext`; mọi `DbContext` trỏ cùng tệp CSDL phải đăng ký interceptor cổng.
- Không dùng API ghi đồng bộ của EF; SQL ghi trực tiếp (`ExecuteSql*`, `ExecuteUpdate*`, `ExecuteDelete*`) phải nằm trong giao dịch EF.
- Cổng chỉ đúng khi **một tiến trình** ứng dụng ghi một tệp SQLite (ADR-004: IIS một worker process, tắt overlapped recycle; Docker một replica).
  Khóa SQLite, kiểm token và chỉ mục duy nhất vẫn là bảo đảm đúng đắn; cổng chỉ bảo đảm thứ tự công bằng.

**Bảo vệ:** bộ canh lệnh ghi (ném lỗi trong Development/Testing khi có lệnh ghi ngoài cổng), toàn bộ hồi quy chạy với bộ canh, dây báo tĩnh các lời gọi giao dịch/ghi,
test mọi kiểu `DbContext` có interceptor (ADR-003 §9.9–9.13).
