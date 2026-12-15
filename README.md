# Exam Analytics Dashboard — Dashboard Phân Tích Kết Quả Kiểm Tra

Ứng dụng web cục bộ (**local-first**) giúp giáo viên phân tích kết quả bài kiểm tra trắc nghiệm mà không cần cài đặt máy chủ cơ sở dữ liệu hay gửi dữ liệu học sinh lên bên thứ ba.

> **Lưu ý về quyền riêng tư & dữ liệu:** Toàn bộ dữ liệu mẫu trong repository này là **100% dữ liệu giả lập (synthetic data)** phục vụ kiểm thử và trình diễn. Khi triển khai thực tế, ứng dụng chạy hoàn toàn cục bộ trên máy giáo viên (`127.0.0.1`), tự động ẩn danh mã học sinh bằng `HMAC-SHA256` trước khi lưu trữ, và không gửi dữ liệu ra ngoài.

---

## Tính năng cốt lõi

1. **Phổ điểm theo lớp và bài kiểm tra**
   - Thống kê điểm trung bình, số lượt nộp hợp lệ, lượt không hợp lệ / bị khóa và học sinh chưa nộp.
   - Biểu đồ phổ điểm chạy hoàn toàn offline (thư viện biểu đồ đóng gói nội bộ).
2. **Phân tích câu hỏi (Item Analysis)**
   - **Độ khó ($p$):** Tỷ lệ làm đúng (câu nhị phân) hoặc điểm trung bình trên điểm tối đa (câu có điểm từng phần).
   - **Độ phân biệt ($r$):** Tương quan Pearson giữa điểm từng câu và tổng điểm các câu còn lại; đánh dấu câu có tương quan âm và xử lý câu không có biến thiên.
3. **Cảnh báo sớm học sinh tụt điểm**
   - So sánh điểm mới với trung bình 3 bài hợp lệ liền trước trong cùng môn/nhóm đề tương đương.
   - Kích hoạt cảnh báo khi giảm từ 1 điểm trở lên trong 2 lần liên tiếp, kèm lịch sử điểm và lý do chi tiết.
4. **Nhập liệu 1 bước & Sao lưu cục bộ**
   - Giáo viên chỉ cần chọn **1 file Excel (`.xlsx`)** tải từ bảng tính kết quả thi để ETL tự làm sạch, ẩn danh và nạp vào SQLite.
   - Hỗ trợ tạo bộ dữ liệu mẫu để trải nghiệm ngay và sao lưu cơ sở dữ liệu SQLite cục bộ.

---

## Kiến trúc & Công nghệ

- **Backend & UI:** C# / ASP.NET Core MVC (.NET 10), Entity Framework Core
- **Cơ sở dữ liệu cục bộ:** SQLite (lưu tại `%LocalAppData%\ExamAnalyticsDashboard\analytics.db`, không cần cài DB server)
- **Bảo mật dữ liệu:** Chỉ lắng nghe trên `127.0.0.1`, ẩn danh mã học sinh bằng `HMAC-SHA256` với khóa cục bộ (`hmac.key`)
- **Cấu trúc thư mục chính:**
  - `ExamAnalyticsDashboard/` — Ứng dụng web MVC chính (SQLite, ETL Excel, 3 màn hình phân tích)
  - `src/ExamAnalytics.Import/` — Công cụ nhập CSV dòng lệnh (phiên bản PostgreSQL tham chiếu)
  - `database/` — Script SQL schema và dữ liệu giả lập tham chiếu
  - `data/demo/` — Bộ CSV giả lập sạch để kiểm thử

---

## Hướng dẫn chạy nhanh (Local)

Yêu cầu: [.NET 10 SDK](https://dotnet.microsoft.com/)

```powershell
# Cách 1: Chạy trực tiếp bằng script 1-click trên Windows
.\MO_DASHBOARD.bat

# Cách 2: Chạy qua dotnet CLI
dotnet run --project ExamAnalyticsDashboard -- --open-browser
```

Ứng dụng sẽ tự khởi tạo cơ sở dữ liệu SQLite cục bộ và mở trình duyệt tại `http://127.0.0.1:5196`.
