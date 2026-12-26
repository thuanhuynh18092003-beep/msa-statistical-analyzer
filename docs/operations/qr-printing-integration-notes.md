# Ghi chú tích hợp in tem QR: kết nối máy in, mạng, bảo mật, vận hành (ĐỀ XUẤT)

> **Trạng thái: Đề xuất; phần in trực tiếp hoãn sang giai đoạn sau (xem mục "Cập nhật 26/12/2026" ngay dưới).** security-devops, TASK-038, 26/12/2026. Đây là đầu vào cho đặc tả `docs/specs/SPEC-QR-PRINT-v1.0.md` và bản chi tiết ADR-007
> (solution-architect). Tài liệu này không sửa ADR nào, không yêu cầu sửa mã ở lượt này. Chưa được Project Owner duyệt. Project Owner vắng mặt, nên những điểm thuộc
> nghiệp vụ nhà máy đánh dấu **[Chờ PO]**. Điều phối viên quyết theo ủy quyền: chọn mặc định an toàn, cấu hình được.
>
> Căn cứ: ADR-007 (hướng A: mô-đun trong solution này, outbox `PrintJobs`), ADR-002 (vai trò, quyền `qr.print`, kiểm toán, giới hạn tần suất),
> ADR-003 (SQLite một tiến trình, cổng ghi FIFO §4.5, cấm I/O mạng khi giữ cổng §4.5.5), ADR-004 (IIS in-process, App Pool `IIS AppPool\MSA`, HTTPS, giám sát, sao lưu),
> ADR-005 (CSP), [deployment.md](deployment.md), [backup-restore.md](backup-restore.md).
>
> **NOT VERIFIED (toàn bộ tài liệu):** chưa có model máy in thật, ngôn ngữ lệnh, kích thước tem, địa chỉ IP/VLAN, quy định tường lửa của nhà máy.
> Mọi giá trị dưới đây là **mặc định cấu hình được**. Hành vi trạng thái máy in (`~HS`, lệnh hỏi trạng thái TSPL…) mô tả theo tài liệu chung của hãng, chưa thử trên máy thật.

## Cập nhật 26/12/2026: bản đầu là tem web/PDF, chưa cần máy in hay mạng xưởng

Theo quyết định Project Owner 26/12/2026 (`SPEC-QR-PRINT` v1.1, ADR-007 Phần C):

- Bản đầu **không kết nối máy in**. Ứng dụng tạo tem trên web; người dùng in trang tem bằng trình duyệt hoặc tải PDF (khổ tem, A4) để in trên máy in bất kỳ ở máy trạm. Không có TCP 9100, không worker, không hàng đợi in, không khóa `Printing:*`.
- Vì vậy bản đầu **không cần**: máy in tem, VLAN/tường lửa máy in (N1–N9), cấu hình máy in, thư mục `D:\MSALabels`, `preloadEnabled` cho worker, quy trình tạm dừng hàng đợi sau khôi phục.
- Còn áp dụng cho bản đầu: K5 (QR chỉ chứa URL + mã tem ngẫu nhiên 128 bit), K6 (tra cứu cần đăng nhập), §2.3 (nội dung QR; khóa `Printing:Lookup:BaseUrl` đổi tên thành `Qr:PublicBaseUrl`), §2.6 T1. Sau khôi phục CSDL: tem tạo sau thời điểm sao lưu tra cứu ra "Không tìm thấy"; đối chiếu bằng log có cấu trúc (ADR-007 §29.4), bổ sung vào `backup-restore.md` §5 ở TASK-047.
- **Thông tin nhà máy cần trước khi dùng thật bản đầu: chỉ mục 11 (tên DNS cố định cho URL QR)**, kèm chứng chỉ CA nội bộ mà thiết bị quét tin được (cùng PO-T2 ADR-004). Nên có mục 4 (kích thước tem) và mục 10 (thiết bị quét) để kiểm ở TASK-047, nhưng không chặn phần mềm.
- 15 thông tin ở §4 (trừ mục 11) và toàn bộ K1–K4, K7–K10, §1, §2.1, §2.4, §2.5 (phần gửi/thử lại), §3 chỉ cần cho **giai đoạn sau** (in trực tiếp, TASK-048). Nội dung dưới đây giữ nguyên làm đầu vào cho giai đoạn đó.

## 0. Tóm tắt khuyến nghị

| # | Khuyến nghị | Mức |
|---|---|---|
| K1 | Kết nối mặc định: **raw TCP 9100**, ngôn ngữ **ZPL** (phổ biến nhất; nhiều máy TSC/Honeywell có chế độ giả lập ZPL). TSPL là phương án thứ hai, chọn theo cấu hình từng máy in | Mặc định |
| K2 | Dự phòng luôn có: chế độ **`File`**: sinh tệp tem (PDF xem/in tay và tệp lệnh `.zpl`) để người có quyền tải về, in tay. Chế độ `Disabled` là mặc định khi chưa cấu hình máy in | Bắt buộc |
| K3 | **Không** dùng Windows Print Spooler/driver trên máy chủ ứng dụng ở giai đoạn này. **Không** dùng gateway in thương mại nếu chưa có ADR | Mặc định |
| K4 | Raw 9100 không xác thực, không mã hóa. Bảo vệ bằng **mạng**: VLAN máy in riêng; tường lửa **chỉ cho IP máy chủ ứng dụng → IP máy in, TCP 9100**; chặn mọi máy trạm tới 9100 | Bắt buộc |
| K5 | Chống giả mạo bằng **tra cứu phía máy chủ**: QR chỉ chứa URL HTTPS nội bộ + mã tem ngẫu nhiên ≥ 128 bit. Dữ liệu có giá trị là dữ liệu trang tra cứu hiển thị, không phải chữ in trên tem | Bắt buộc |
| K6 | Trang tra cứu **mặc định cần đăng nhập** (`study.read`, theo FallbackPolicy ADR-002). Tra cứu ẩn danh trong LAN là tùy chọn **[Chờ PO]**, chỉ hiện trạng thái tối thiểu | Mặc định |
| K7 | Chống in lặp: tự động gửi **nhiều nhất một lần** (at-most-once). Chỉ thử lại tự động khi **chưa gửi byte nào**. Lỗi giữa chừng → trạng thái "Chưa rõ đã in", người có quyền xác nhận hoặc in lại có lý do | Bắt buộc |
| K8 | Địa chỉ máy in chỉ lấy từ **cấu hình máy chủ** (`Printing:Printers:*`), không bao giờ từ request hay CSDL do người dùng nhập (chống SSRF, dò cổng nội bộ) | Bắt buộc |
| K9 | Worker gửi lệnh in là `BackgroundService` **trong tiến trình IIS** (hướng A). Không tách dịch vụ Windows thứ hai ghi cùng tệp SQLite (vi phạm giả định ADR-003 §4.5.7) | Mặc định |
| K10 | Sau mỗi lần **khôi phục CSDL**, hàng đợi in **tạm dừng** cho tới khi người có quyền rà soát (tránh in lại lệnh cũ, tem mất bản ghi) | Bắt buộc |

## 1. Phương án kết nối máy in tem công nghiệp

### 1.1 So sánh

Bối cảnh máy chủ: Windows Server, IIS in-process, App Pool `IIS AppPool\MSA` (ApplicationPoolIdentity, không phải tài khoản người dùng), một tiến trình (ADR-004 §4.1).

| Phương án | Mô tả | Ưu | Nhược trên máy chủ IIS | Đánh giá |
|---|---|---|---|---|
| **P1. Raw TCP 9100 (AppSocket/JetDirect) + ZPL/TSPL/EPL** | Ứng dụng mở socket TCP tới `IP:9100`, ghi chuỗi lệnh ngôn ngữ máy in, đóng socket | Không cần driver, không cần Print Spooler, không phụ thuộc tài khoản Windows (`TcpClient` có sẵn trong .NET, **không thêm thư viện**). QR sinh bằng lệnh của máy in (ZPL `^BQ`, TSPL `QRCODE`), không cần thư viện QR ở đường in. Chạy được dưới ApplicationPoolIdentity. Kiểm thử dễ bằng máy in giả lập (§3.6) | **Không xác thực, không mã hóa** (§2.2). **Không có xác nhận "đã in"**: ghi xong socket chỉ có nghĩa máy in đã nhận byte. Trạng thái (hết tem, mở nắp, tạm dừng) chỉ hỏi được bằng lệnh riêng từng hãng (ZPL `~HS`, lệnh trạng thái TSPL), mức hỗ trợ tùy model **(NOT VERIFIED)**. Phải tự chống chèn lệnh vào dữ liệu (§2.4). Tiếng Việt có dấu trên tem cần phông Unicode trên máy in (ZPL `^CI28` + phông tải lên) | **Khuyến nghị mặc định** |
| P2. IPP/IPPS (cổng 631, IPP qua TLS) | Giao thức in chuẩn qua HTTP, hỗ trợ xác thực và TLS | Có mã hóa và xác thực; có trạng thái lệnh in chuẩn | Ít máy in tem công nghiệp hỗ trợ đầy đủ (tùy model, **NOT VERIFIED**). .NET không có máy khách IPP sẵn → thêm thư viện (cần ADR theo CLAUDE.md quy tắc 7). Thường vẫn phải gửi PDF/ảnh hoặc ZPL đóng gói, không bỏ được việc chọn ngôn ngữ tem | Chỉ chọn nếu nhà máy bắt buộc mã hóa đường truyền tới máy in **và** model hỗ trợ |
| P3. Windows Print Spooler + driver (ví dụ driver ZDesigner/TSC cài trên máy chủ) | Cài máy in trên máy chủ, ứng dụng in qua hàng đợi Windows (dữ liệu RAW bằng `winspool` `OpenPrinter`/`WritePrinter`, hoặc vẽ trang) | Hàng đợi, trạng thái và quản trị quen thuộc với IT; dùng được máy in văn phòng | Microsoft **không hỗ trợ** `System.Drawing.Printing` trong dịch vụ Windows và ASP.NET; `System.Drawing.Common` chỉ chạy trên Windows. Đường RAW cần P/Invoke `winspool.drv`. Phải cài và cập nhật driver trên máy chủ ứng dụng; máy in phải cài "cho mọi người dùng" để ApplicationPoolIdentity thấy. **Phải bật dịch vụ Print Spooler trên máy chủ**: bề mặt tấn công đã biết (họ lỗ hổng PrintNightmare); khuyến cáo chung là tắt Spooler trên máy chủ không cần in. Driver đổi phiên bản có thể đổi bố cục tem | **Không khuyến nghị** cho tem QR. Chỉ cân nhắc nếu nhà máy chỉ có máy in văn phòng **và** IT đồng ý bật Spooler (cần ADR) |
| P4. Gateway/phần mềm in trung gian (máy chủ in của IT, phần mềm thiết kế tem thương mại có API, print server của hãng) | Ứng dụng gửi yêu cầu (HTTPS + xác thực) tới gateway; gateway giữ driver/mẫu tem và gửi tới máy in | Tách driver và mẫu tem khỏi ứng dụng; một điểm quản lý nhiều máy in; có thể có xác thực và TLS giữa ứng dụng và gateway | Thêm hệ thống phải vận hành, thường có phí giấy phép; đổi luồng dữ liệu (ADR-007 lựa chọn B, cần ADR mới). Gateway vẫn thường dùng raw 9100 phía sau, nên rủi ro mạng ở §2 không mất đi | Chỉ khi nhà máy **đã có** gateway được IT quản lý. Ghi vào câu hỏi §4 |
| **P5. Dự phòng: tệp tem (`File`)** | Ứng dụng sinh tệp: PDF tem (xem trước và in tay từ trình duyệt/Adobe trên máy trạm cạnh máy in) và/hoặc tệp `.zpl` (gửi tay bằng công cụ của hãng) | Không cần mạng tới máy in; dùng được khi máy in hỏng, khi chưa có thông tin máy in, khi diễn tập. PDF dùng MigraDoc sẵn có | In tay: có thể in sai khổ/tỉ lệ (QR bị co → khó quét), in nhiều bản không kiểm soát được. Ảnh QR trong PDF cần thư viện sinh QR (ví dụ QRCoder, MIT, như ADR-007 §4.1 nêu; **cần ADR chi tiết**) | **Bắt buộc có** làm dự phòng; mỗi lần tải tệp tem là một sự kiện kiểm toán |

Ghi chú về ngôn ngữ lệnh:

- **ZPL** (Zebra; nhiều model TSC, Honeywell, Godex có chế độ giả lập): QR bằng `^BQN,2,<độ phóng>` với dữ liệu `^FDQA,<chuỗi>^FS` (mức sửa lỗi Q hoặc M). Đề xuất mặc định cho mẫu tem.
- **TSPL/TSPL2** (TSC): lệnh `QRCODE`. Mẫu tem khác ZPL hoàn toàn: nếu nhà máy có cả hai loại máy, phải có hai mẫu tem và hai bộ test.
- **EPL2** (Zebra đời cũ): nhiều model không có lệnh QR gốc. **Không** hỗ trợ EPL trong v1, trừ khi nhà máy chỉ có máy EPL (khi đó dùng `File`/PDF hoặc gửi ảnh, cần đánh giá riêng).
- **DPL/IPL/Fingerprint** (Honeywell/Datamax/Intermec): không hỗ trợ trong v1. Nếu máy có giả lập ZPL thì dùng ZPL.

### 1.2 Khuyến nghị mặc định và dự phòng

1. Giao thức `RawTcp`, ngôn ngữ `Zpl`, cổng 9100, mỗi máy in khai báo trong cấu hình (§3.4). TSPL là giá trị được hỗ trợ thứ hai của `Language`.
2. Mẫu tem là **mẫu cố định trong mã** (có test, theo Git), tham số hóa theo kích thước tem và DPI (203/300). Không cho người dùng tải mẫu ZPL tùy ý lên ứng dụng (mẫu ZPL có thể chứa lệnh đổi cấu hình máy in, §2.4).
3. Chữ trên tem: chỉ ASCII cho trường do máy in vẽ (mã tem, mã Study, ngày dạng `dd/MM/yyyy`). Nếu bắt buộc tiếng Việt có dấu trên tem: kiểm phông Unicode trên máy in thật, hoặc vẽ chữ thành ảnh. **[Chờ PO]** nội dung chữ trên tem; **NOT VERIFIED** trên máy thật.
4. Dự phòng `File` luôn bật được độc lập với `RawTcp`: khi một lệnh in hỏng hẳn (§3.2), người có quyền `qr.print` tải PDF tem để in tay; sự kiện được ghi kiểm toán.
5. Khi chưa có cấu hình máy in: `Printing:Mode = Disabled`. Lệnh in vẫn được ghi vào outbox (nếu đặc tả yêu cầu), không gửi đi; trang quản lý báo "Chưa cấu hình máy in".

## 2. Mạng và bảo mật

### 2.1 Phân đoạn mạng và tường lửa

| Quy tắc | Nội dung | Ghi chú |
|---|---|---|
| N1 | Máy in tem nằm trong **VLAN riêng** (VLAN thiết bị/OT hoặc VLAN máy in), không chung VLAN máy trạm văn phòng | **[Chờ nhà máy]** sơ đồ VLAN |
| N2 | Tường lửa giữa VLAN: **cho phép** `IP máy chủ ứng dụng → IP từng máy in, TCP 9100` (chiều đi, kết nối do máy chủ mở). Phản hồi trên cùng kết nối là traffic "established", không cần luật chiều về | Luật theo IP cụ thể, không theo dải |
| N3 | **Chặn** mọi máy trạm, điện thoại, máy khác tới TCP 9100 của máy in tem. Đây là biện pháp chống giả mạo chính: raw 9100 không xác thực, ai tới được cổng là in được tem có định dạng giống thật | Kiểm định kỳ bằng thử kết nối từ một máy trạm (phải bị chặn) |
| N4 | **Không mở cổng vào** máy chủ ứng dụng cho máy in. Máy in không cần gọi về máy chủ. Máy chủ ứng dụng chỉ mở 443 (và 80 chuyển hướng) cho người dùng như ADR-004 §4.3 | |
| N5 | Trang quản trị của máy in (HTTP/HTTPS, SNMP, FTP, Telnet, LPD, IPP nếu không dùng) chỉ truy cập được từ mạng quản trị của IT. Tắt dịch vụ không dùng trên máy in | Nhiều model xuất xưởng có mật khẩu quản trị mặc định và SNMP community mặc định: **đổi** khi lắp đặt |
| N6 | Máy in dùng **IP tĩnh** hoặc DHCP đặt trước. Cấu hình ứng dụng dùng IP (hoặc tên DNS do IT quản lý), không dò tìm máy in trên mạng | Đổi IP máy in = đổi cấu hình App Pool + khởi động lại ứng dụng |
| N7 | Tường lửa Windows trên máy chủ: chiều đi thường mở mặc định. Nếu IT chặn chiều đi, thêm luật cho `w3wp.exe` tới IP máy in, TCP 9100 | **NOT VERIFIED** chính sách của IT |
| N8 | Nếu IT bật chống giả mạo ở switch (DHCP snooping, Dynamic ARP Inspection, port security) trên VLAN máy in: giảm rủi ro nghe lén/sửa nội dung trên đường truyền (§2.2) | Đề nghị, không bắt buộc với ứng dụng |
| N9 | Chế độ `File` ghi ra thư mục cục bộ trên máy chủ (`D:\MSALabels\`, quyền Modify cho App Pool), **không** ghi trực tiếp ra thư mục chia sẻ mạng. ApplicationPoolIdentity truy cập mạng bằng tài khoản máy (`DOMAIN\MAYCHU$`), cấp quyền chia sẻ cho tài khoản máy là rộng hơn cần thiết | |

### 2.2 Xác thực, mã hóa, giả mạo và in trùng

- **Raw 9100 không có xác thực và không có mã hóa.** Một máy trong cùng đoạn mạng có thể: (a) gửi lệnh in tem giả có hình thức giống hệt; (b) nghe lén nội dung tem (nội dung tem không bí mật, xem §2.3);
  (c) khi giả mạo ARP, sửa nội dung trên đường đi; (d) gửi lệnh đổi cấu hình máy in (ZPL có lệnh cấu hình mạng, lưu cấu hình, tải tệp lên máy in).
  Giảm thiểu: N1–N3, N5, N8. Một số model hỗ trợ raw qua TLS hoặc IPPS: chỉ dùng được nếu model cụ thể hỗ trợ (**NOT VERIFIED**; câu hỏi §4).
- **Không tin chữ trên tem; tin trang tra cứu.** Mỗi tem có mã tem ngẫu nhiên (§2.3). Tem giả có mã tự bịa → tra cứu "Không tìm thấy". Tem giả chép mã của tem thật → tra cứu hiện đúng Study/run thật,
  người kiểm đối chiếu thiết bị trên tem với thiết bị trên trang tra cứu. Trang tra cứu hiện **số lần in** và **danh sách tem đã thay thế/thu hồi** của cùng run, nên tem cũ còn dán được phát hiện.
- **Chữ ký số trong QR (HMAC/khóa công khai): không cần ở v1.** Chỉ cần khi phải kiểm tem **không có mạng** (offline). Nếu sau này cần: khóa ký nằm trong khóa bí mật của máy chủ (không dùng khóa Data Protection, vì khóa DPAPI không khôi phục được trên máy khác, ADR-004 §4.4). **[Chờ PO]** có cần kiểm offline không.
- **In trùng** có ba nguồn: thử lại sau lỗi mạng giữa chừng, khôi phục CSDL cũ (§3.5), người dùng bấm in lại nhiều lần. Xử lý ở §2.5.
- Kiểm soát vật lý: cuộn tem trắng và máy in đặt ở khu vực có kiểm soát. Biện pháp mạng không chặn được người in tem giả bằng máy in khác ngoài hệ thống.

### 2.3 Nội dung QR

| Quy tắc | Nội dung |
|---|---|
| Q1 | QR chứa **một URL**: `https://<FQDN nội bộ>/q/<mã tem>`. Không chứa giá trị đo, %GRR, tên người đánh giá, tên người phân tích/phê duyệt, mật khẩu, token phiên |
| Q2 | Mã tem: **ngẫu nhiên từ bộ sinh số ngẫu nhiên mật mã** (`RandomNumberGenerator`), ≥ 128 bit, mã hóa base32 hoặc base64url (khoảng 22–26 ký tự). **Không** dùng `RunId`, khóa tự tăng hay số thứ tự làm mã tra cứu: số thứ tự đoán được (dò lần lượt), và sau khi khôi phục CSDL cũ, khóa tự tăng có thể cấp lại cho tem khác (§3.5) |
| Q3 | Nếu nhà máy cần **số tem đọc được bằng mắt** (ví dụ `QR-20261226-0042`): in thêm ở dạng chữ, **không** dùng làm khóa tra cứu, và không giả định duy nhất sau khôi phục |
| Q4 | FQDN trong QR phải nằm trong `AllowedHosts` và có chứng chỉ CA nội bộ (ADR-004 §4.3). Đổi tên máy chủ làm tem cũ hỏng: chọn tên DNS ổn định (alias), không dùng tên máy hay IP. URL gốc lấy từ cấu hình `Printing:Lookup:BaseUrl`, **không** lấy từ header `Host` của request |
| Q5 | Chữ in kèm trên tem (đề xuất tối thiểu): mã Study, kết luận ("Đạt" theo tiêu chí msa-statistician duyệt), ngày phê duyệt, hạn hiệu lực nếu có, số tem. **[Chờ PO]** danh sách cuối cùng. Tên người chỉ in nếu PO yêu cầu (dữ liệu cá nhân trên tem dán ở xưởng) |
| Q6 | Độ dài URL ngắn (< 80 ký tự) để dùng QR phiên bản nhỏ, mức sửa lỗi M hoặc Q, quét được trên tem nhỏ. Kích thước ô QR tối thiểu kiểm trên máy in thật (**NOT VERIFIED**) |

### 2.4 Chống chèn lệnh vào ngôn ngữ máy in

- ZPL dùng `^` và `~` làm tiền tố lệnh; TSPL dùng dấu ngoặc kép và xuống dòng làm ranh giới. Dữ liệu từ người dùng (mã Study, mô tả, tên thiết bị) chèn thẳng vào mẫu tem có thể kết thúc trường và chèn lệnh
  (đổi cấu hình mạng, lưu cấu hình vĩnh viễn, in hàng loạt bản sao).
- Yêu cầu cho developer (đưa vào đặc tả/ADR chi tiết):
  1. Mọi trường dữ liệu trong ZPL đi qua **`^FH`** (dữ liệu dạng hex) hoặc một bộ mã hóa thoát duy nhất có test; hoặc danh sách ký tự cho phép (ASCII in được, bỏ `^`, `~`, `\`, ký tự điều khiển) với giới hạn độ dài từng trường.
  2. Với TSPL: chuỗi trong ngoặc kép, bỏ `"` và ký tự điều khiển, giới hạn độ dài.
  3. Lệnh in luôn là **một tem, một bản** (`^PQ1`), số bản không lấy từ dữ liệu người dùng.
  4. Không có lệnh lưu cấu hình (`^JU`), lệnh mạng, lệnh tải tệp trong mẫu. Test khẳng định đầu ra không chứa các tiền tố lệnh này.
  5. Test với mã Study chứa `^XZ^XA`, `~JR`, xuống dòng, ký tự Unicode, chuỗi dài tối đa.

### 2.5 Chống in lặp, giới hạn tần suất, phân quyền, kiểm toán

**Mô hình gửi (outbox, ADR-007 §4.1):**

1. Sự kiện đủ điều kiện in (ví dụ phê duyệt run) ghi lệnh in vào `PrintJobs` **trong cùng giao dịch** với sự kiện đó, qua cổng ghi (ADR-003 §4.5).
2. Ràng buộc duy nhất: **một lệnh in lần đầu cho mỗi run** (ví dụ chỉ mục duy nhất trên `(RunId, Kind='Initial')`). Phê duyệt lặp/bấm hai lần không sinh lệnh thứ hai.
3. Worker nhận lệnh, **nhả cổng ghi**, rồi mới mở socket tới máy in (cấm I/O mạng khi giữ cổng, ADR-003 §4.5.5). Ghi kết quả lần gửi bằng một giao dịch ngắn khác.
4. Mỗi lần gửi ghi một dòng **chỉ thêm** (ví dụ `PrintJobAttempts`): thời điểm, máy in, kết quả, số byte đã gửi, phản hồi trạng thái, SHA-256 của chuỗi lệnh. Lược đồ cụ thể do solution-architect chốt.

**Trạng thái và thử lại (raw 9100 không xác nhận được "đã in", nên không thể bảo đảm đúng một lần; chọn nhiều nhất một lần cho tự động):**

| Tình huống | Trạng thái | Tự thử lại? |
|---|---|---|
| Hỏi trạng thái trước khi gửi báo hết tem/mở nắp/tạm dừng (nếu model hỗ trợ) | `Waiting` (lý do tiếng Việt) | Có, theo lịch §3.3. **Không** gửi vào máy in đang tạm dừng: máy in sẽ giữ lệnh và in ra sau, có thể sau nhiều giờ |
| Không kết nối được (từ chối, hết thời gian kết nối, không phân giải tên) | `Waiting` | Có: chưa có byte nào tới máy in |
| Đã gửi đủ byte, đóng kết nối bình thường | `Sent` (không phải "đã in thật") | Không |
| Lỗi **sau khi** đã gửi ít nhất một byte (mất kết nối, hết thời gian ghi) | **`Uncertain`** — "Chưa rõ đã in" | **Không.** Người có quyền `qr.print` chọn "Xác nhận đã in" hoặc "In lại" (lệnh mới, có lý do) |
| Hết số lần thử hoặc quá hạn chờ | `Failed` | Không; báo động (§3.3), dùng dự phòng `File` |
| Ứng dụng dừng/recycle khi lệnh đang ở `Sending` | Khởi động lại: chuyển `Uncertain` | Không |

**Giới hạn tần suất** (bổ sung chính sách vào bộ giới hạn hiện có của ADR-002 §4.7, không thêm gói):

| Chính sách | Giới hạn đề xuất (cấu hình được) |
|---|---|
| In lại/in thủ công | 10 lệnh/giờ/người; tối đa 3 lần in lại cho mỗi run trong 24 giờ; vượt → 429 tiếng Việt và cần Approver |
| In hàng loạt | Tối đa 50 tem/lệnh hàng loạt; mỗi tem vẫn là một lệnh riêng trong outbox **[Chờ PO]** có cần in hàng loạt không |
| Gửi tới máy in | Một kết nối mỗi lúc cho mỗi máy in; tuần tự theo thứ tự lệnh |
| Tra cứu `/q/{mã}` | Theo `global` hiện có khi cần đăng nhập. Nếu bật ẩn danh: 30 yêu cầu/phút/IP, phản hồi giống nhau về thời gian cho mã đúng và sai |
| Tải tệp tem (`File`) | 10 lần/giờ/người |

**Phân quyền (theo ma trận ADR-002 §4.3; quyền chi tiết do solution-architect chốt, **[Chờ PO]**):**

| Thao tác | Đề xuất |
|---|---|
| In lần đầu | Hệ thống tự kích hoạt sau sự kiện đủ điều kiện (ADR-002: sau phê duyệt). Không có nút "in lần đầu" cho người |
| In lại (cùng run, tem mới, mã tem mới) | `qr.print` (`MsaEngineer`, `Approver`), **bắt buộc lý do** (≥ 10 ký tự), kiểm ở máy chủ, có antiforgery |
| Xác nhận lệnh `Uncertain` đã in | `qr.print` |
| Thu hồi/hủy hiệu lực tem | Chỉ `Approver` (đề xuất tách khỏi `qr.print`), bắt buộc lý do; tem bị thu hồi tra cứu hiện "Đã thu hồi" kèm ngày |
| Tải tệp tem để in tay | `qr.print` |
| Tạm dừng/tiếp tục hàng đợi, xem hàng đợi | Đề xuất `Admin` + `Approver` (xem); tạm dừng/tiếp tục: `Admin` |
| Cấu hình máy in | **Không có giao diện.** Chỉ qua biến môi trường App Pool (K8) |
| Tra cứu | `study.read` (mọi vai trò) khi cần đăng nhập |

**Kiểm toán** (bảng `AuditEvents` hiện có, chỉ thêm; mã hành động đề xuất):
`Print.Enqueued`, `Print.Sent`, `Print.Waiting` (giới hạn tần suất ghi như sự kiện `Failed`), `Print.Uncertain`, `Print.Failed`, `Print.ConfirmedManually`, `Print.Reprint`, `Print.FileDownload`,
`Label.Revoke`, `PrintQueue.Pause`, `PrintQueue.Resume`, `Access.Denied` (đã có). `Details` ghi: mã máy in (theo cấu hình), mã tem, lý do, SHA-256 của chuỗi lệnh. **Không** ghi toàn bộ chuỗi ZPL, không ghi giá trị đo.
Tra cứu thành công không ghi kiểm toán (khối lượng lớn); tra cứu mã không tồn tại ghi log có giới hạn tần suất để phát hiện dò mã.

### 2.6 Trang tra cứu

| Lựa chọn | Mô tả | Đánh giá |
|---|---|---|
| **T1. Cần đăng nhập (mặc định)** | `/q/{mã}` nằm sau FallbackPolicy; chưa đăng nhập → trang đăng nhập rồi quay lại | Đúng ADR-002 "mặc định từ chối". Nhược: quét bằng điện thoại ở xưởng phải đăng nhập trên điện thoại (cookie 30 phút) |
| T2. Ẩn danh trong LAN, thông tin tối thiểu | Chỉ hiện: trạng thái tem (Hợp lệ / Đã thay thế / Đã thu hồi / Không tìm thấy), mã Study, kết luận, ngày phê duyệt, hạn hiệu lực. Không hiện giá trị đo, tên người, liên kết tới dữ liệu khác. Nút "Xem chi tiết" yêu cầu đăng nhập | Tiện cho kiểm tra nhanh. Rủi ro: ai trong LAN có mã tem đều xem được thông tin tối thiểu; cần giới hạn tần suất riêng, trang phải theo CSP ADR-005 |

Khuyến nghị: **T1**, có khóa cấu hình `Printing:Lookup:AllowAnonymous` (mặc định `false`) để chuyển T2 nếu PO quyết. **[Chờ PO]**
Dù chọn gì: trang tra cứu đọc dữ liệu từ CSDL tại thời điểm quét (không tin dữ liệu trong QR); run đã thành "Kết quả lịch sử" hoặc tem bị thu hồi phải hiện rõ (ADR-007 §2 câu 4); thông báo lỗi không lộ chi tiết;
điện thoại quét phải ở trong mạng nội bộ và tin chứng chỉ CA nội bộ (**NOT VERIFIED**: điện thoại cá nhân thường không có CA nội bộ, Wi-Fi xưởng có thể không vào được VLAN máy chủ).

## 3. Vận hành

### 3.1 Worker trong tiến trình IIS hay dịch vụ riêng

| | **W1. `BackgroundService` trong tiến trình IIS (khuyến nghị)** | W2. Dịch vụ Windows riêng trên cùng máy |
|---|---|---|
| SQLite và cổng ghi | Dùng chung cổng ghi FIFO và interceptor (ADR-003 §4.5.3); giữ giả định một tiến trình | **Tiến trình thứ hai ghi cùng tệp**: hai cổng độc lập, thử lại không công bằng, cảnh báo "Phát hiện nhiều tiến trình"; `MSA.Backup restore` phải dừng cả dịch vụ. Trái giả định ADR-003 §4.5.7 → cần ADR |
| Recycle App Pool | Trong lúc recycle không có worker; lệnh chờ trong outbox, không mất. Lệnh đang gửi dở → `Uncertain` khi khởi động lại | Không bị recycle ảnh hưởng |
| Khởi động | Worker chỉ chạy khi ứng dụng đã khởi động. **Cần** Start Mode AlwaysRunning (đã có, ADR-004) **và** `preloadEnabled=true` trên site + tính năng IIS Application Initialization, nếu không sau recycle hàng đợi đứng tới khi có người mở trang. `deployment.md` §7.2 hiện chưa có `preloadEnabled`: bổ sung khi làm TASK triển khai in | Tự khởi động theo dịch vụ |
| Vận hành | Một gói, một cấu hình, một log | Thêm gói, cấu hình, tài khoản dịch vụ, quyền NTFS |

Yêu cầu cho W1:

- Dừng êm: khi nhận tín hiệu dừng, worker không nhận lệnh mới; lệnh đang gửi chạy xong trong giới hạn thời gian (kết nối 5 s + ghi 10 s < thời gian dừng mặc định của host .NET 30 s < `shutdownTimeLimit` mặc định của IIS 90 s). **NOT VERIFIED** giá trị trên IIS thật.
- Mỗi máy in một luồng gửi tuần tự; lỗi một máy in không làm đứng máy in khác.
- Worker là đường ghi CSDL mới: phải đi qua `DbContext` có interceptor cổng ghi và cập nhật danh mục dây báo tĩnh (ADR-003 §4.5.8).
- Không gọi máy in trong request HTTP của người dùng (POST in lại chỉ ghi outbox rồi trả về ngay).

### 3.2 Thời gian chờ và thử lại

| Thiết lập | Mặc định | Ghi chú |
|---|---|---|
| Thời gian chờ kết nối | 5 s | |
| Thời gian chờ ghi | 10 s | Một tem ZPL thường vài KB |
| Thời gian chờ phản hồi trạng thái | 3 s | Chỉ khi `StatusQuery` bật và model hỗ trợ |
| Lịch thử lại (chỉ cho `Waiting`) | 30 s, 1 phút, 2 phút, 5 phút, rồi mỗi 10 phút | |
| Hạn chờ tối đa | 60 phút từ khi xếp hàng | Quá hạn → `Failed`. Không in tem "đạt" muộn hàng giờ ở nơi không còn người chờ |
| Lease nhận lệnh | 60 s | Lệnh `Sending` quá lease khi khởi động → `Uncertain` |

### 3.3 Giám sát và báo động

- Chỉ số: số lệnh `Waiting`, tuổi lệnh chờ lâu nhất, số `Uncertain`/`Failed` trong 24 giờ, máy in không kết nối được, hàng đợi đang tạm dừng.
- Log có cấu trúc (Serilog, ADR-004 §4.5) cho mỗi lần gửi; **Event Log mức Warning** khi: lệnh chờ quá 10 phút, có lệnh `Uncertain`/`Failed`, máy in không tới được 3 lần liên tiếp. IT bắt các mức này bằng công cụ giám sát sẵn có (ADR-004 §4.6).
- `/healthz` **không** chuyển `Unhealthy` vì máy in (máy in hết tem không có nghĩa ứng dụng hỏng). Nếu cần kiểm riêng: endpoint/tag sức khỏe riêng cho in, cùng quy tắc không lộ chi tiết.
- Trong ứng dụng: trang "Hàng đợi in" (quyền theo §2.5) và thông báo trên trang Study khi tem của run đang `Waiting`/`Uncertain`/`Failed`. Ai nhận báo khi máy in lỗi: **[Chờ PO]** (ADR-007 §2 câu 7).

### 3.4 Khóa cấu hình đề xuất `Printing:*`

Đặt bằng biến môi trường ở cấp App Pool (`Printing__Printers__LINE1__Host`…), như ADR-004 §4.1. Giá trị sai → lỗi khởi động nêu tên khóa (như `Analysis:*`, `Database:WriteGate:*`). Danh sách cuối do solution-architect/developer chốt.

| Khóa | Mặc định | Ràng buộc |
|---|---|---|
| `Printing:Mode` | `Disabled` | `Disabled` / `RawTcp` / `File` |
| `Printing:QueuePaused` | `false` | `true` → ghi outbox, không gửi (dùng khi bảo trì, sau khôi phục) |
| `Printing:DefaultPrinter` | (trống) | Phải là một khóa trong `Printing:Printers` khi `Mode=RawTcp` |
| `Printing:Printers:<id>:DisplayName` | | Tên hiển thị, ví dụ "Máy in tem phòng QC" |
| `Printing:Printers:<id>:Host` | | IPv4/IPv6 hoặc tên DNS. Không chấp nhận loopback/`0.0.0.0` ở Production; không lấy từ request |
| `Printing:Printers:<id>:Port` | `9100` | 1–65535 |
| `Printing:Printers:<id>:Language` | `Zpl` | `Zpl` / `Tspl` |
| `Printing:Printers:<id>:Dpi` | `203` | `203` / `300` / `600` |
| `Printing:Printers:<id>:LabelWidthMm`, `LabelHeightMm` | `50`, `30` | **[Chờ nhà máy]** |
| `Printing:Printers:<id>:StatusQuery` | `true` | `false` nếu model không trả lời lệnh trạng thái |
| `Printing:ConnectTimeoutSeconds` | `5` | 1–30 |
| `Printing:WriteTimeoutSeconds` | `10` | 1–60 |
| `Printing:StatusTimeoutSeconds` | `3` | 1–10 |
| `Printing:Retry:ScheduleSeconds` | `30,60,120,300,600` | |
| `Printing:Retry:MaxPendingMinutes` | `60` | |
| `Printing:Worker:PollIntervalSeconds` | `5` | |
| `Printing:Worker:LeaseSeconds` | `60` | |
| `Printing:Reprint:ReasonMinLength` | `10` | |
| `Printing:Reprint:MaxPerUserPerHour` | `10` | |
| `Printing:Reprint:MaxPerRunPerDay` | `3` | |
| `Printing:Lookup:BaseUrl` | (bắt buộc khi bật in) | `https://` + tên có trong `AllowedHosts`; không lấy từ `Host` request |
| `Printing:Lookup:AllowAnonymous` | `false` | **[Chờ PO]** |
| `Printing:File:OutputPath` | `D:\MSALabels` | Thư mục cục bộ, App Pool Modify; không phải chia sẻ mạng (N9) |

### 3.5 Sao lưu và khôi phục: ảnh hưởng tới hàng đợi

- `PrintJobs`, lần gửi và tem nằm trong cùng tệp SQLite nên được sao lưu cùng dữ liệu bằng `MSA.Backup` (Online Backup API). Không cần quy trình sao lưu riêng.
- **Khôi phục bản cũ gây ra hai rủi ro:**
  1. Lệnh ở `Waiting`/`Sending` trong bản sao lưu sẽ được gửi lại khi ứng dụng khởi động → **in lại tem đã in**.
  2. Tem in sau thời điểm sao lưu mất bản ghi → quét ra "Không tìm thấy", trông như tem giả. Mã tem ngẫu nhiên (Q2) bảo đảm không bị cấp lại cho tem khác; khóa tự tăng thì có thể trùng.
- Quy trình (bổ sung vào [backup-restore.md](backup-restore.md) §5 khi tính năng in được triển khai):
  1. Trước khi khởi động lại ứng dụng sau `restore`: đặt `Printing:QueuePaused=true` (K10). Đề xuất thêm: ứng dụng tự phát hiện CSDL vừa được khôi phục (ví dụ dấu mốc do `MSA.Backup restore` ghi) và tự tạm dừng hàng đợi; developer/architect đánh giá.
  2. Người có quyền rà soát lệnh `Waiting`/`Sending`/`Uncertain`: xác nhận đã in hoặc cho gửi.
  3. Đối chiếu tem in trong khoảng mất dữ liệu bằng **nhật ký in ngoài CSDL**: mỗi lần gửi ghi một dòng log có cấu trúc (mã tem, RunId, Study, thời điểm, SHA-256 lệnh) vào log tệp `D:\MSALogs` (không bị khôi phục đè). Tem có trong log nhưng không có trong CSDL → lập danh sách, Approver quyết thu hồi/in lại.
  4. Bỏ tạm dừng, ghi `PrintQueue.Resume` vào kiểm toán.
- Diễn tập khôi phục hằng quý (ADR-004 §4.7) thêm bước kiểm hàng đợi tạm dừng sau khôi phục, trên môi trường cô lập với máy in giả lập.

### 3.6 Kiểm thử không cần máy in thật

| Lớp | Cách làm |
|---|---|
| Mẫu tem | Test "golden file": chuỗi ZPL/TSPL sinh ra so byte với tệp mẫu đã duyệt; test chống chèn lệnh (§2.4 mục 5); test không có `^JU`, lệnh mạng, `^PQ` khác 1 |
| Máy in giả lập | `TcpListener` trên loopback, cổng ngẫu nhiên, trong test tích hợp (không thêm thư viện). Kịch bản: nhận đủ; từ chối kết nối; nhận kết nối nhưng không đọc (hết thời gian ghi); đóng giữa chừng sau N byte; trả lời trạng thái hết tem/tạm dừng/mở nắp; trả lời chậm; nhiều lệnh đồng thời |
| Trạng thái outbox | Khẳng định bảng chuyển trạng thái §2.5: `Waiting` chỉ khi 0 byte; lỗi sau byte đầu → `Uncertain`, không gửi lại; recycle giữa chừng → `Uncertain`; ràng buộc một lệnh lần đầu cho mỗi run; cổng ghi không bị giữ khi đang gọi mạng |
| Khôi phục | CSDL cô lập có lệnh `Waiting`, khôi phục, khởi động: không có byte nào tới máy in giả lập trước khi bỏ tạm dừng |
| Ảnh tem | Dựng PDF/PNG tem bằng đường `File` để xem trực quan; quét thử QR bằng điện thoại trên dữ liệu tổng hợp. Ảnh này **không** thay được bản in thật (phông, DPI, độ đậm của máy in) |
| Không được dùng | Dịch vụ dựng ảnh ZPL trực tuyến hoặc gửi dữ liệu ra Internet với dữ liệu thật. Không thử trên máy in đang dùng ở dây chuyền (CLAUDE.md, ranh giới security-devops) |
| Bắt buộc trước nghiệm thu tính năng | Thử trên **máy in thật** trong môi trường cô lập: in, quét QR bằng thiết bị của xưởng, hết tem, mở nắp, rút cáp mạng giữa lệnh, tắt máy in, kiểm tường lửa N2/N3 từ máy trạm. Hiện **NOT VERIFIED** |

## 4. Thông tin cần nhà máy cung cấp

| # | Thông tin | Dùng cho |
|---|---|---|
| 1 | Hãng, **model**, phiên bản firmware từng máy in tem | Ngôn ngữ lệnh, hỗ trợ lệnh trạng thái, TLS/IPPS |
| 2 | Ngôn ngữ lệnh đang bật (ZPL, TSPL, EPL, DPL…), có giả lập ZPL không | `Printing:Printers:<id>:Language` |
| 3 | Độ phân giải (203/300/600 dpi), kiểu in (nhiệt trực tiếp/truyền nhiệt), có dao cắt/bóc tem không | Mẫu tem, `Dpi` |
| 4 | **Kích thước tem** (rộng × cao mm), khe hở/vạch đen, loại vật liệu, cần chịu nhiệt/dầu/thời gian bao lâu | Mẫu tem, kích thước QR |
| 5 | **Số máy in**, vị trí (phòng QC, từng dây chuyền), máy nào in tem cho Study nào | Nhiều máy in, quy tắc chọn máy |
| 6 | **IP** (tĩnh/DHCP đặt trước), **VLAN**, có cổng 9100 bật không, có dịch vụ khác đang bật (web, FTP, SNMP, LPD, IPP) | Tường lửa N2–N5 |
| 7 | IP/VLAN máy chủ ứng dụng; chính sách tường lửa giữa VLAN; IT có cho luật `máy chủ → máy in TCP 9100` không; có chặn chiều đi trên máy chủ không | N2, N7 |
| 8 | Nhà máy đã có print server/gateway/phần mềm thiết kế tem nào được IT quản lý chưa | P4 |
| 9 | Có yêu cầu mã hóa/xác thực tới máy in không (chính sách an ninh, khách hàng, kiểm định) | P1 hay P2 |
| 10 | Thiết bị quét QR: máy quét cầm tay, điện thoại công ty, điện thoại cá nhân; có vào được mạng máy chủ và tin CA nội bộ không | Trang tra cứu T1/T2 |
| 11 | Tên DNS nội bộ cố định dùng trong QR (cùng PO-T2 của ADR-004) | `Printing:Lookup:BaseUrl` |
| 12 | Nội dung chữ trên tem, logo, có cần tiếng Việt có dấu, có in tên người không, có hạn hiệu lực/hạn hiệu chuẩn không | Mẫu tem, Q5, ADR-007 §2 câu 3 và 8 |
| 13 | Ai xử lý máy in lỗi (hết tem, kẹt), ai được báo, trong bao lâu | §3.3, ADR-007 §2 câu 7 |
| 14 | Có cần kiểm tem không cần mạng (offline) không | Chữ ký số trong QR (§2.2) |
| 15 | Một máy in mẫu (hoặc cho mượn) để thử ở môi trường cô lập trước nghiệm thu | §3.6 |

## 5. Rủi ro

| Rủi ro | Mức | Giảm thiểu |
|---|---|---|
| Ai trong LAN cũng in được tem giả qua 9100 | Cao | N1–N3 (chỉ máy chủ tới được 9100); tra cứu phía máy chủ với mã ngẫu nhiên (K5); kiểm soát cuộn tem |
| In trùng khi lỗi mạng giữa chừng hoặc recycle | Trung bình | At-most-once, `Uncertain` không tự gửi lại (K7) |
| In lại tem cũ hoặc mất bản ghi tem sau khôi phục CSDL | Trung bình | Tạm dừng hàng đợi sau khôi phục, nhật ký in ngoài CSDL, mã tem ngẫu nhiên (§3.5) |
| Chèn lệnh ZPL/TSPL qua dữ liệu Study | Trung bình | Mã hóa trường `^FH`/danh sách trắng, mẫu cố định, test (§2.4) |
| SSRF/dò cổng nếu địa chỉ máy in nhập từ giao diện | Trung bình | Địa chỉ chỉ từ cấu hình máy chủ (K8) |
| Hàng đợi đứng sau recycle khi chưa có request | Thấp–Trung bình | `preloadEnabled` + Application Initialization (§3.1) |
| Gửi vào máy in đang tạm dừng, tem ra muộn ở sai thời điểm | Thấp | Hỏi trạng thái trước khi gửi; hạn chờ 60 phút |
| Máy in thật khác giả lập (phông, DPI, lệnh trạng thái) | Trung bình | Thử trên máy in thật trước nghiệm thu (NOT VERIFIED) |
| Bật Print Spooler trên máy chủ nếu chọn P3 | Cao (nếu chọn) | Không chọn P3 (K3) |

## 6. Việc chuyển cho vai trò khác

- **solution-architect:** đưa K1–K10 vào `SPEC-QR-PRINT-v1.0.md` và ADR-007 chi tiết: lược đồ `PrintJobs`/lần gửi chỉ thêm, trạng thái `Uncertain`, quyền thu hồi tách khỏi `qr.print`, `Printing:*`,
  tự tạm dừng sau khôi phục, bổ sung `preloadEnabled`/Application Initialization vào ADR-004 hoặc `deployment.md`. Thư viện QR cho PDF (nếu dùng `File`) cần ghi vào ADR.
- **developer (khi có TASK triển khai):** §2.4, §3.1, §3.6.
- **qc-tester:** ma trận §3.6, kiểm tường lửa N3 trên môi trường thử.
- **security-devops (TASK triển khai):** cập nhật `deployment.md` (khóa `Printing:*`, luật tường lửa, thư mục `D:\MSALabels`) và `backup-restore.md` §5 khi tính năng có mã.
