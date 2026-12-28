# Hướng dẫn sử dụng tem QR

Dành cho kỹ sư MSA, người phê duyệt và người quét tem tại xưởng.

> **Tình trạng (28/12/2026)**
>
> - Chức năng tem QR trên phần mềm đã nghiệm thu (TASK-044 đến TASK-046).
> - Chức năng tem QR **mặc định tắt**. Bạn chỉ thấy khối "Tem QR" khi quản trị đã bật (`Qr:Enabled`). Cách cấu hình: [deployment.md](../operations/deployment.md) mục 6.6.
> - **NOT VERIFIED (chưa kiểm chứng):** in trên máy in và giấy tem thật; quét bằng điện thoại hoặc máy quét thật; dùng trình duyệt khác Edge. Phần máy in và thiết bị quét thuộc TASK-047. Trước khi dùng thật, hãy in thử, đo và quét thử.

Tìm nhanh:

- [1. Ai làm được gì](#1-ai-làm-được-gì)
- [2. Điều kiện để có tem](#2-điều-kiện-để-có-tem)
- [3. Đề nghị phê duyệt](#3-đề-nghị-phê-duyệt)
- [4. Phê duyệt hoặc từ chối](#4-phê-duyệt-hoặc-từ-chối)
- [5. Mở tem và in](#5-mở-tem-và-in)
- [6. Quét tem và đọc kết quả](#6-quét-tem-và-đọc-kết-quả)
- [7. "Mở tem" hay "In lại"](#7-mở-tem-hay-in-lại)
- [8. Thu hồi](#8-thu-hồi)
- [9. Giới hạn số lần](#9-giới-hạn-số-lần)
- [10. Thông báo thường gặp](#10-thông-báo-thường-gặp)

## Các bước chính

1. Kỹ sư MSA chạy phân tích GR&R và **đề nghị** tem.
2. Người phê duyệt (người khác) **phê duyệt**. Hệ thống tạo tem.
3. Kỹ sư MSA hoặc người phê duyệt **mở tem và in**.
4. Dán tem. Ai có tài khoản cũng **quét và tra cứu** được.

Mọi thao tác với tem nằm ở khối **"Tem QR"**, gần cuối trang **Kết quả GR&R**. Để tới đó: mở bảng dữ liệu của nghiên cứu, bấm **Xem kết quả phân tích**. Muốn xem lần phân tích cũ: bấm **Lịch sử phân tích**, rồi **Xem kết quả**.

## 1. Ai làm được gì

| Việc | Kỹ sư MSA | Người phê duyệt | Nhập liệu | Người xem | Quản trị |
|---|:-:|:-:|:-:|:-:|:-:|
| Xem khối "Tem QR", quét và tra cứu tem | Có | Có | Có | Có | Có |
| Đề nghị phê duyệt; rút đề nghị của mình | Có | – | – | – | – |
| Phê duyệt, từ chối | – | Có | – | – | – |
| Mở tem, tải PDF, in lại | Có | Có | – | – | – |
| Thu hồi tem, thu hồi phê duyệt | – | Có | – | – | – |
| Xem Nhật ký kiểm toán | – | Có | – | – | Có |

- Vai trò của bạn hiện dưới tên, ở góc trên bên phải (trên màn hình rộng).
- Không thấy nút nghĩa là bạn không có quyền, hoặc trạng thái hiện tại không cho làm việc đó.
- **Quy tắc bốn mắt:** người phê duyệt phải khác người chạy phân tích **và** khác người đề nghị. Có cả hai vai trò cũng không tự phê duyệt được.

## 2. Điều kiện để có tem

Hệ thống tự kiểm. Xem dòng **Đánh giá** và **Mã quy tắc** trong khối "Tem QR".

Với cấu hình mặc định, cần đủ các điều kiện sau:

- Nghiên cứu là GR&R. AR&R chưa có tem.
- Phân loại là **Passed**.
- Nếu có LSL và USL hợp lệ: %Tolerance của Total GR&R nhỏ hơn 10 %. Nếu không có: vẫn tạo được tem, tem ghi %Tolerance là N/A.
- Ít nhất 10 mẫu, 2 người đo, 2 lần đo.
- Dữ liệu chưa thay đổi sau lần phân tích này.
- Nghiên cứu chưa lưu trữ.
- Lần phân tích dùng phiên bản thuật toán được phép.
- Hệ thống biết ai đã chạy phân tích.

Hệ thống so sánh bằng giá trị gốc, không dùng số đã làm tròn trên màn hình. Tiêu chí đầy đủ: [QR-PASS-CRITERIA](../statistical-methods/QR-PASS-CRITERIA-v1.0.md).

| Dòng "Đánh giá" | Nghĩa là |
|---|---|
| Đủ điều kiện tạo tem | Có thể đề nghị |
| Đủ điều kiện nếu được chấp nhận có điều kiện | Có thể đề nghị; người phê duyệt phải ghi lý do. Chỉ gặp khi quản trị cho phép tem có điều kiện (mặc định không cho) |
| Không đủ điều kiện | Không tạo được tem. Đọc lý do ở dòng "Mã quy tắc" |
| Không đánh giá được | Thiếu hoặc hỏng thông tin, hoặc chưa đủ căn cứ. Đọc lý do ở dòng "Mã quy tắc" |

Hệ thống kiểm lại các điều kiện này khi đề nghị, phê duyệt, in lại và **mỗi lần mở tem hoặc tải PDF**.

## 3. Đề nghị phê duyệt

Người làm: **Kỹ sư MSA**.

1. Mở trang **Kết quả GR&R** của lần phân tích cần tem.
2. Trong khối "Tem QR", xem dòng **Đánh giá**.
3. Bấm **Đề nghị phê duyệt tem QR**.
4. Kiểm tra thông báo "Đã gửi đề nghị phê duyệt tem QR." Trạng thái là **Chờ phê duyệt**.
5. Báo cho người phê duyệt. Màn hình này không có chức năng gửi thông báo.

Đề nghị nhầm: người đã đề nghị bấm **Rút đề nghị**. Sau đó có thể đề nghị lại.

## 4. Phê duyệt hoặc từ chối

Người làm: **Người phê duyệt**, khác người chạy phân tích và khác người đề nghị.

**Phê duyệt:**

1. Mở đúng trang **Kết quả GR&R** và xem kỹ kết quả.
2. Nếu có ô **Lý do chấp nhận có điều kiện**, nhập ít nhất 20 ký tự.
3. Bấm **Phê duyệt và tạo tem**.
4. Kiểm tra thông báo "Đã phê duyệt và tạo tem QR-…". Tem mới nằm trong bảng **Tem đã tạo**, trạng thái **Hiệu lực**.

**Từ chối:**

1. Nhập **Lý do từ chối**, ít nhất 10 ký tự.
2. Bấm **Từ chối**.

Kỹ sư MSA đọc lý do trong khối "Tem QR", xử lý, rồi có thể đề nghị lại.

**Cách đếm ký tự của lý do:** không tính khoảng trắng ở đầu và cuối; nhiều khoảng trắng liền nhau tính là một. Tối đa 500 ký tự.

## 5. Mở tem và in

Người làm: **Kỹ sư MSA** hoặc **Người phê duyệt**.

Có ba cách. Chọn **một** cách để không tốn lượt:

| Nút | Dùng khi |
|---|---|
| **Mở tem** | In ngay từ trình duyệt |
| **Tải PDF khổ tem** | In trên máy in tem, hoặc in sau |
| **Tải PDF A4** | Chỉ có máy in văn phòng: in lên giấy A4 rồi cắt |

Khổ tem mặc định là 50 × 30 mm. Quản trị có thể đặt khổ khác.

### 5.1 In bằng trình duyệt

1. Ở bảng **Tem đã tạo**, bấm **Mở tem** tại tem **Hiệu lực**.
2. Trên trang tem, bấm **In tem**.
3. Trong cửa sổ in, chọn:
   - đúng máy in và đúng khổ giấy tem;
   - tỉ lệ **100 %**, không chọn "Vừa trang";
   - **tắt** đầu trang và chân trang.
4. In thử một tem.
5. Đo tem. Kích thước phải đúng khổ tem đã đặt.
6. Quét thử mã QR trước khi dán.
7. Bấm **Về kết quả** để quay lại.

> **Không dùng nút Quay lại (Back) của trình duyệt để trở về trang tem.** Edge sẽ hỏi gửi lại biểu mẫu. Nếu bạn đồng ý gửi lại, đó là **một lần mở tem mới** và **tính vào giới hạn**. Tải lại trang (F5) cũng vậy.
>
> Khi đang ở trang tem, hãy dùng nút **Về kết quả**. Nếu lỡ gặp câu hỏi gửi lại, đừng gửi lại. Hãy mở lại bảng dữ liệu của nghiên cứu, rồi bấm **Xem kết quả phân tích**.

### 5.2 In từ PDF

1. Bấm **Tải PDF khổ tem** hoặc **Tải PDF A4**. Có thể bấm ngay ở bảng **Tem đã tạo**, không cần mở tem trước.
2. Mở tệp vừa tải. Tên tệp có dạng `tem-QR-20261227-0001-50x30mm.pdf` hoặc `tem-QR-20261227-0001-A4.pdf`.
3. In ở tỉ lệ **100 %** (hoặc "Kích thước thực"), không chọn "Vừa trang".
4. Đo tem và quét thử.
5. Với bản A4: tem ở góc trên bên trái. Cắt theo dấu cắt.

Trước khi in một tệp PDF đã lưu từ trước, hãy xem lại trạng thái tem. Tem có thể đã bị thay thế hoặc thu hồi, còn tệp cũ thì không tự đổi.

### 5.3 Chữ trên tem

Tem có mã QR và các dòng: MSA GR&R, kết luận (**ĐẠT** hoặc **ĐẠT CÓ ĐIỀU KIỆN**), mã nghiên cứu, số tem, Run, ngày phân tích, ngày phê duyệt, múi giờ, %GRR, ndc, %Tolerance. Quản trị có thể tắt ba dòng số liệu cuối.

- Mã nghiên cứu dài hơn 20 ký tự bị cắt trên tem. Mã đầy đủ có trên trang tra cứu.
- Tem không ghi tên người và không ghi hạn hiệu lực.

## 6. Quét tem và đọc kết quả

1. Quét mã QR. Thiết bị phải kết nối được tới máy chủ của ứng dụng.
2. Nếu chưa đăng nhập, hãy đăng nhập. Hệ thống tự đưa bạn về đúng tem.
3. So **số tem** và **mã nghiên cứu** trên màn hình với tem giấy.
4. Đọc **khung màu đầu tiên**. Đó là kết luận về tem.

**Chữ "ĐẠT" trên tem giấy không cho biết tem còn hiệu lực. Chỉ tin kết luận trên trang tra cứu.**

| Kết luận | Ý nghĩa | Việc cần làm |
|---|---|---|
| **Hợp lệ** | Tem đang có hiệu lực | Dùng tem |
| **Đã thu hồi** | Người phê duyệt đã hủy tem. Trang ghi thời điểm và lý do | Không dùng tem. Gỡ tem và báo người phụ trách MSA |
| **Đã thay thế bởi tem …** | Đã có tem mới thay tem này | Gỡ tem cũ. Bấm số tem mới để xem tem đó còn hợp lệ không |
| **Nghiên cứu đã lưu trữ** | Nghiên cứu đã đóng. Không mở, tải hay in lại tem được | Báo người phụ trách MSA để quyết định có gỡ tem không |
| **Kết quả lịch sử: dữ liệu của nghiên cứu đã thay đổi sau lần phân tích này. Nhãn không còn hiệu lực cho in mới.** | Tem thuộc kết quả cũ | Báo người phụ trách MSA để quyết định. Muốn có tem mới: phân tích lại, đề nghị và phê duyệt lại |
| **Không xác nhận được tem** | Hệ thống không đọc được đủ dữ liệu | Không dùng tem. Báo quản trị kiểm tra |
| **Không tìm thấy tem** | Không có tem nào ứng với mã này | Quét lại. Nếu vẫn vậy, không dùng tem và báo người phụ trách MSA |

- Có thể hiện nhiều khung cùng lúc. Khung đầu là kết luận chính, nhưng hãy đọc hết.
- "**Tem này chưa từng được mở để in.**" là ghi chú thêm. Nếu bạn đang cầm tem giấy mà thấy câu này, hãy báo người phụ trách MSA.
- "Hợp lệ" không cho biết có bao nhiêu bản giấy. Cột **Mở/tải** chỉ đếm số lần mở tem hoặc tải PDF, không đếm số lần in.
- Quy trình gỡ tem ngoài xưởng do nhà máy quy định.

Phía dưới còn có nội dung trên tem, kết quả GR&R, người chạy, người phê duyệt và các tem khác của cùng lần phân tích. Bấm **Xem kết quả đầy đủ** để mở trang Kết quả GR&R.

**Về giờ:** ngày phân tích và ngày phê duyệt dùng giờ của máy chủ, có ghi múi giờ, ví dụ `UTC+7`. Các thời điểm có chữ **UTC** là giờ quốc tế: cộng 7 giờ để ra giờ Việt Nam.

Khi quản trị tắt chức năng tem QR, các tem đã có vẫn tra cứu được.

## 7. "Mở tem" hay "In lại"

| Tình huống | Dùng nút | Kết quả |
|---|---|---|
| Kẹt giấy, in mờ, in sai tỉ lệ | **Mở tem** hoặc tải PDF | Vẫn là tem đó, cùng số tem, cùng mã |
| Cần thêm một bản giấy của cùng tem | **Mở tem** hoặc tải PDF | Vẫn là tem đó |
| Tem đã dán bị mất hoặc hỏng, muốn tem cũ hết hiệu lực | **In lại** | Tem **mới**, số mới, mã mới. Tem cũ thành **Đã thay thế** |

**Không chắc thì dùng "Mở tem".** "In lại" làm tem cũ hết hiệu lực và không hoàn tác được.

**Các bước in lại** (Kỹ sư MSA hoặc Người phê duyệt):

1. Tại tem **Hiệu lực**, bấm **In lại**.
2. Nhập **Lý do in lại**, ít nhất 10 ký tự.
3. Bấm **Tạo tem thay thế**.
4. Kiểm tra thông báo "Đã tạo tem … thay cho tem …. Hãy gỡ tem cũ."
5. Bấm **Mở tem** ở dòng tem **mới** để in. Bước 3 chỉ tạo tem, chưa in.
6. Gỡ tem giấy cũ và dán tem mới.

In lại không cần phê duyệt lần nữa. Ngày phê duyệt trên tem mới vẫn là ngày phê duyệt ban đầu. Ngày trong số tem cũng theo ngày đó.

## 8. Thu hồi

Người làm: **Người phê duyệt**. Thu hồi có hiệu lực ngay, không cần người thứ hai và **không hoàn tác được**.

| | **Thu hồi tem** | **Thu hồi phê duyệt** |
|---|---|---|
| Phạm vi | Một tem | Mọi tem của lần phê duyệt đó |
| Dùng khi | Chỉ một tem có vấn đề, ví dụ tem dán nhầm | Kết quả hoặc việc phê duyệt có vấn đề; hoặc cần làm lại tem từ đầu |
| Có tem mới bằng cách | Nếu không còn tem hiệu lực: thu hồi phê duyệt, rồi đề nghị và phê duyệt lại | Đề nghị và phê duyệt lại |

**Thu hồi một tem:**

1. Tại dòng của tem, bấm **Thu hồi tem**.
2. Nhập lý do, ít nhất 10 ký tự.
3. Bấm **Xác nhận thu hồi tem**.
4. Gỡ tem đã dán.

**Thu hồi phê duyệt:**

1. Trong khối "Tem QR", bấm **Thu hồi phê duyệt**.
2. Nhập lý do, ít nhất 10 ký tự.
3. Bấm **Xác nhận thu hồi phê duyệt**.
4. Gỡ mọi tem đã dán của lần phê duyệt đó.

Lưu ý:

- **Nếu chỉ muốn thay tem hỏng, hãy dùng "In lại", đừng thu hồi tem.** Thu hồi tem hiệu lực duy nhất thì không in lại được nữa.
- Vẫn thu hồi được khi nghiên cứu đã lưu trữ hoặc kết quả đã thành lịch sử.
- Thu hồi được cả tem **Đã thay thế**, vì tem giấy cũ có thể còn dán.
- Người quét tem đọc được lý do thu hồi. Hãy viết ngắn gọn, dễ hiểu.

## 9. Giới hạn số lần

Đây là mức mặc định. Quản trị có thể đổi.

| Việc | Giới hạn | Tính chung |
|---|---|---|
| Mở tem, tải PDF khổ tem, tải PDF A4 | 10 lần trong 60 phút cho mỗi người | Cả ba nút, mọi tem |
| In lại | 10 lần trong 60 phút cho mỗi người | Mọi tem |
| In lại | 3 lần trong 24 giờ cho mỗi lần phân tích | Mọi người |

- Tải lại trang tem, hoặc đồng ý gửi lại biểu mẫu, cũng là một lần mở.
- Mở tem rồi tải PDF là hai lần.
- Bấm **In tem** khi đang ở trang tem không tính thêm.
- Hết lượt in lại thì vẫn mở và tải được tem hiện tại, nếu còn lượt mở.
- Tra cứu tem không tính vào các giới hạn này.

Người phê duyệt và Quản trị xem lại được ai đã làm gì: vào **Nhật ký kiểm toán**, chọn hành động, ví dụ "Mở hoặc tải tem QR", "In lại tem QR (tem mới)", "Thu hồi tem QR", "Thu hồi phê duyệt tem QR", rồi bấm **Lọc**. Lý do in lại chỉ xem được ở đây.

## 10. Thông báo thường gặp

### Khi đề nghị và phê duyệt

| Thông báo hoặc hiện tượng | Cách xử lý |
|---|---|
| Không thấy khối "Tem QR" | Kiểm tra bạn đang ở trang Kết quả GR&R và đã có kết quả. Nếu đúng, chức năng có thể đang tắt: hỏi quản trị |
| "Kết quả này không đủ điều kiện để tạo tem QR." | Đọc lý do ngay bên dưới, rồi xem bảng "Lý do không đủ điều kiện" |
| "Người phê duyệt phải khác người chạy phân tích (bốn mắt)." | Nhờ người phê duyệt khác |
| "Người phê duyệt phải khác người đề nghị (bốn mắt)." | Nhờ người phê duyệt khác |
| "Bạn là người chạy phân tích hoặc người đề nghị nên không phê duyệt hay từ chối được đề nghị này (bốn mắt)." | Nhờ người phê duyệt khác |
| "Chỉ người đề nghị mới rút được đề nghị này." | Nhờ người đã đề nghị rút, hoặc nhờ người phê duyệt từ chối |
| "Lý do phải có ít nhất … ký tự." | Viết lý do rõ hơn rồi gửi lại. Nội dung đã gõ vẫn còn |
| "Dữ liệu hoặc trạng thái vừa thay đổi. Hãy tải lại trang." | Có người vừa thao tác. Mở lại trang Kết quả GR&R, xem trạng thái mới rồi mới làm tiếp |

### Lý do không đủ điều kiện

| Lý do | Cách xử lý |
|---|---|
| "Phân loại GR&R là Failed." | Không tạo được tem. Cải thiện hệ thống đo, đo và phân tích lại |
| "%Tolerance của Total GR&R lớn hơn 30 %." | Như trên. Kiểm tra cả LSL, USL đã nhập đúng chưa |
| "Kết quả chỉ chấp nhận có điều kiện …; cấu hình hiện hành không cho tạo tem có điều kiện." | Không tạo được tem với cấu hình hiện tại. Hỏi người phụ trách MSA |
| "Thiết kế nghiên cứu nhỏ hơn mức tối thiểu để tạo tem QR …" | Làm nghiên cứu có đủ số mẫu, người đo và lần đo |
| "Kết quả lịch sử: dữ liệu của nghiên cứu đã thay đổi sau lần phân tích này." | Phân tích lại, rồi đề nghị ở kết quả mới |
| "Nghiên cứu đã lưu trữ." | Không tạo được tem. Hỏi người phụ trách MSA |
| "Lần phân tích dùng phiên bản thuật toán hoặc đặc tả không được phép tạo tem QR. Hãy phân tích lại." | Phân tích lại, rồi đề nghị ở kết quả mới |
| "Lần phân tích này được tạo trước khi có đăng nhập nên không xác định được người chạy; …" | Phân tích lại với cùng dữ liệu sẽ trả về kết quả cũ, nên không giải quyết được. Hỏi người phụ trách MSA |
| "Dữ liệu của lần phân tích không toàn vẹn …" | Báo quản trị |

### Khi mở, in và in lại

| Thông báo hoặc hiện tượng | Cách xử lý |
|---|---|
| Edge hỏi gửi lại biểu mẫu | Đừng gửi lại. Mở lại trang Kết quả GR&R. Xem [mục 5.1](#51-in-bằng-trình-duyệt) |
| "Bạn đã mở hoặc tải tem 10 lần trong vòng một giờ, đạt giới hạn cho phép. Hãy chờ rồi thử lại." | Chờ. Lượt được trả lại dần, mỗi lượt sau 60 phút |
| "Bạn đã in lại tem 10 lần trong vòng một giờ, đạt giới hạn cho phép. Hãy chờ rồi thử lại." | Chờ như trên |
| "Lần phân tích này đã được in lại 3 lần trong 24 giờ, đạt giới hạn cho phép. In lại được tiếp từ … UTC. Tem hiện tại vẫn mở và tải được." | Cần thêm bản giấy thì dùng **Mở tem**. Cần tem mới thì chờ tới giờ đã ghi (giờ UTC, cộng 7 ra giờ Việt Nam) |
| "Không mở hoặc tải được tem này." hoặc "Không mở được tem này: …" | Đọc lý do đi kèm. Tem đã thu hồi, đã thay thế, hoặc kết quả không còn đủ điều kiện thì không mở được |
| "Không in lại được tem này." | Đọc lý do đi kèm. Chỉ in lại được từ tem đang hiệu lực |
| "Không còn tem nào hiệu lực. …" | Người phê duyệt thu hồi phê duyệt, rồi đề nghị và phê duyệt lại |
| "Tem này đã bị thu hồi trước đó." | Không cần thu hồi nữa. Kiểm tra tem giấy đã được gỡ chưa |
| "Chưa có phông TrueType để tạo PDF. Liên hệ quản trị hoặc dùng In tem trên trang tem." | Dùng **Mở tem** rồi **In tem**. Báo quản trị |
| Tem in ra sai kích thước | Kiểm tra khổ giấy và tỉ lệ 100 %. In lại từ máy in, không cần bấm nút "In lại" |
| Quét không được | Kiểm tra tem có mờ, rách hoặc sai kích thước không. Kiểm tra thiết bị có vào được máy chủ không. Nếu vẫn không được, báo quản trị |

### Thông báo chung

| Thông báo | Cách xử lý |
|---|---|
| "Không có quyền thực hiện thao tác này" | Tài khoản thiếu quyền. Liên hệ quản trị |
| "Phiên làm việc đã hết hạn hoặc biểu mẫu không hợp lệ" | Tải lại trang Kết quả GR&R, đăng nhập lại nếu được hỏi, rồi làm lại |
| "Hệ thống đang bận" | Chờ ít giây rồi thử lại |

Khi báo lỗi, hãy gửi kèm: số tem, mã nghiên cứu, thời điểm và nguyên văn thông báo.
