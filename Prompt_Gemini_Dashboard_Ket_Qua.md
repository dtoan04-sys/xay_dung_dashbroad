# Prompt cho Gemini — Dashboard phân tích kết quả kiểm tra

Em là sinh viên thực tập ngành Hệ thống thông tin. Hãy đóng vai người hướng dẫn kỹ thuật và giúp em lập phương án triển khai một dashboard phân tích kết quả kiểm tra cho giáo viên. Thầy giao em tự chọn cách làm và cần một bản demo có kết quả để kiểm chứng. Hãy trả lời bằng tiếng Việt, giải thích các quyết định đủ rõ để em có thể trình bày lại với thầy.

## Bối cảnh và phạm vi

- Phần mềm kiểm tra hiện tại viết bằng Google Apps Script và lưu dữ liệu vào Google Sheets. Em chọn **PostgreSQL** làm cơ sở dữ liệu phân tích, **C# với ASP.NET Core MVC** làm dashboard, và **EF Core với Npgsql** để truy cập cơ sở dữ liệu.
- Bản demo dùng câu hỏi Tin học 10 từ thư mục Word `Ngan hang cau hoi - Ban day du`. Tài liệu mẫu có câu nhiều lựa chọn, câu đúng/sai, đáp án, chủ đề và mức độ nhận thức. Em dự kiến giả lập **2 lớp, 60 học sinh, 6 bài kiểm tra** và giữ mã học sinh nhất quán qua các bài.
- Bản demo nhập CSV theo cấu trúc tương ứng với các tab Google Sheets. Khi triển khai thật, ứng dụng và PostgreSQL chạy trong hệ thống của trường. Dùng mã học sinh thay thế ổn định, bỏ thông tin định danh khỏi dữ liệu phân tích và giữ dữ liệu thật trong hệ thống trường.

## Cấu trúc nguồn đã khảo sát

| Tab | Các cột liên quan |
| --- | --- |
| `DanhSachBai` | `Mã đề`, `Tên bài`, `Loại`, `Lớp`, `Mã NH` |
| `KetQua` | `Mã bài`, `Mã đề`, `Mã HS`, `Lớp`, `Môn`, `Thời gian nộp`, `Điểm (/10)` |
| `BaiLam` | `Mã bài`, `Câu`, `Dạng`, `Mức độ`, `Chủ đề`, `Nội dung câu`, `Đáp án đúng`, `Học sinh chọn`, `Điểm câu` |
| `NganHangCauHoi` | `Mã NH`, `Tên file`, `Môn`, `Khối`, `Số câu`, `Trang dữ liệu` |

`Mã đề` nhận diện đề, còn `Mã bài` dùng để nối kết quả của một lượt nộp với các dòng trả lời. Tab `BaiLam` chưa thấy cột `Mã câu` ổn định. Hãy đề xuất cách cấp mã câu trong bộ giả lập và cách đối chiếu khi nhập nguồn thật. Nếu nguồn chưa đủ để đối chiếu chắc chắn, hãy nêu trường cần bổ sung. Xác định nơi lưu điểm tối đa của từng câu theo đề.

## Ba chức năng cần demo

1. **Phân tích câu hỏi.** Với câu chấm nhị phân (đúng hoặc sai), chỉ số độ khó là tỷ lệ làm đúng trên số lượt nộp hợp lệ được giao câu đó. Với câu có điểm từng phần, dùng điểm trung bình chia cho điểm tối đa của câu trong đề đang phân tích. Chỉ số càng cao thì câu càng dễ đối với nhóm làm bài. Tính độ phân biệt bằng tương quan Pearson giữa điểm của câu và tổng điểm gốc của các câu còn lại trong cùng đề. Hiển thị cỡ mẫu, đánh dấu tương quan âm để giáo viên xem lại, và xử lý trường hợp điểm không có biến thiên.
2. **Phổ điểm.** Lọc theo lớp và bài kiểm tra, vẽ số lượt nộp hợp lệ theo khoảng điểm `/10` và hiển thị số lượt nộp, điểm trung bình. Khi tổng hợp, phân biệt học sinh vắng, câu được giao nhưng bỏ trống và câu không được giao.
3. **Cảnh báo tụt điểm.** Với các bài cùng môn và có ma trận tương đương, so mỗi điểm mới với trung bình của 3 bài hợp lệ ngay trước đó. Bật cảnh báo khi điểm thấp hơn ít nhất 1 điểm ở 2 lần liên tiếp. Đây là ngưỡng thử nghiệm cho demo. Dashboard hiển thị lịch sử điểm và lý do kích hoạt. Dãy `8,0 → 8,0 → 8,0 → 6,8 → 6,3` cần kích hoạt cảnh báo ở bài thứ 5.

## Đầu ra em cần Gemini trả lời

1. **Phương án triển khai.** Tóm tắt luồng từ dữ liệu nguồn đến dashboard, nêu trách nhiệm của PostgreSQL, SQL, C# và giao diện. Đề xuất thứ tự làm sao cho sớm demo được phổ điểm.
2. **Thiết kế cơ sở dữ liệu.** Vẽ ERD bằng Mermaid, giải thích mỗi bảng đại diện cho gì, và đưa DDL PostgreSQL cho các bảng cốt lõi. Chỉ rõ khóa chính, khóa ngoại, ràng buộc chống trùng, và cách lưu thứ tự câu trong đề cùng mã câu ổn định.
3. **ETL.** Đề xuất ánh xạ cột CSV sang PostgreSQL, quy tắc xử lý dữ liệu thiếu hoặc không hợp lệ, và cơ chế nhập lại cùng một bộ CSV mà không nhân đôi dữ liệu. Giải thích cách bảo đảm kết quả tổng và chi tiết không lệch nhau nếu nhập lỗi giữa chừng.
4. **Truy vấn và kiểm thử.** Cho ví dụ SQL tính phổ điểm và phân tích câu hỏi, cùng mã giả C# cho cảnh báo. Đưa một bộ dữ liệu nhỏ tính tay được, kết quả kỳ vọng và các ca kiểm tra quan trọng, gồm điểm đúng 10, câu có điểm từng phần, câu không có biến thiên và học sinh chưa đủ lịch sử.
5. **Các mốc bàn giao.** Chia việc theo từng mốc có đầu ra kiểm chứng được. Hướng dẫn chi tiết mốc đầu tiên đến khi nhập dữ liệu giả lập và chạy được truy vấn phổ điểm. Kết thúc bằng đoạn trình bày khoảng một phút để em báo cáo với thầy.

Hãy phân biệt phần đã biết từ cấu trúc nguồn với các giả định cần kiểm chứng. Giới hạn mã ở DDL, truy vấn mẫu và phần minh họa cần cho mốc đầu tiên.
