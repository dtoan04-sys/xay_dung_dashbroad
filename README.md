# EduLens — Ứng dụng Phân tích Kết quả Kiểm tra

**EduLens** là ứng dụng Windows Desktop chạy cục bộ **100% offline** (C# .NET 10 + WinForms WebView2 + SQLite), hỗ trợ giáo viên THPT phân tích kết quả kiểm tra xuất từ hệ thống **Bộ trắc nghiệm 1.12.0 (`.xlsx`)** mà không cần cài đặt máy chủ cơ sở dữ liệu hay gửi dữ liệu học sinh lên bên thứ ba.

> **Quyền riêng tư & An toàn dữ liệu:** Ứng dụng chỉ lắng nghe trên `127.0.0.1` (loopback), tự động ẩn danh định danh học sinh bằng `HMAC-SHA256` với khóa cục bộ trước khi lưu trữ, hỗ trợ khóa màn hình bằng mã PIN (`PBKDF2-SHA256`), và không truyền dữ liệu ra mạng.

---

## Tính năng chính

1. **Phổ điểm (`Dashboard/Index`)**
   - Thống kê điểm trung bình, trung vị, số lượt nộp hợp lệ, lượt bị khóa/không hợp lệ và học sinh chưa nộp theo lớp và bài kiểm tra.
   - Biểu đồ phổ điểm dựng hoàn toàn offline với Chart.js đóng gói nội bộ.
2. **Phân tích câu hỏi (`Dashboard/ItemAnalysis`)**
   - **Độ khó ($p$):** Tỷ lệ làm đúng (câu trắc nghiệm đơn) hoặc điểm trung bình trên điểm tối đa (câu Đúng/Sai nhiều ý, trả lời ngắn).
   - **Độ phân biệt ($r$):** Hệ số tương quan Pearson giữa điểm từng câu và tổng điểm các câu còn lại; cảnh báo câu có tương quan âm hoặc không có biến thiên.
3. **Cảnh báo tụt điểm (`Dashboard/DropAlerts`)**
   - Theo dõi tiến độ học sinh theo chuỗi bài kiểm tra trong cùng môn/nhóm đề tương đương.
   - Phát hiện sớm học sinh giảm điểm liên tiếp so với mức nền trước đó, kèm lịch sử điểm chi tiết.
4. **Nhập Excel 9 sheet (`Dashboard/Import`)**
   - Nạp trực tiếp file `.xlsx` chuẩn **Bộ trắc nghiệm 1.12.0** gồm 9 sheet (danh sách lớp, ngân hàng câu hỏi, ma trận, bảng đặc tả, danh sách bài, kết quả, đáp án chi tiết, phiên đang làm...).
   - Tự động chuẩn hóa, kiểm tra lỗi dữ liệu và ẩn danh học sinh bằng `HMAC-SHA256`.
5. **Sao lưu & Khôi phục (`Dashboard/Backup`)**
   - Tạo bản sao lưu cơ sở dữ liệu SQLite cục bộ và khôi phục an toàn ngay trong ứng dụng.
6. **Khóa ứng dụng bằng mã PIN kiểu Zalo PC (`Lock`)**
   - Thiết lập/đổi/tắt mã PIN bảo vệ dữ liệu trên máy dùng chung, băm khóa an toàn với `PBKDF2-SHA256`.

---

## Kiến trúc & Cơ sở dữ liệu

- **Nền tảng:** C# / ASP.NET Core MVC (`.NET 10`, `net10.0-windows`), WinForms + Microsoft Edge WebView2 (tự động dự phòng mở trình duyệt mặc định nếu máy chưa có WebView2 Runtime).
- **Cơ sở dữ liệu SQLite (15 bảng):**
  - Lược đồ chuẩn: [`database/sqlite_schema_bo_trac_nghiem_1_12.sql`](database/sqlite_schema_bo_trac_nghiem_1_12.sql)
  - Lưu trữ cục bộ tại `%LocalAppData%\ExamAnalyticsDashboard\analytics.db` (và khóa ẩn danh tại `hmac.key`).
- **Thư viện chính:** Entity Framework Core SQLite, ClosedXML, Chart.js (offline), Microsoft.Web.WebView2.

---

## Cấu trúc thư mục

```text
.
├── ExamAnalyticsDashboard/          # Ứng dụng EduLens (.NET 10 WinForms WebView2 + ASP.NET Core MVC)
│   ├── Controllers/                 # DashboardController, LockController, HomeController
│   ├── Data/                        # AppDbContext (EF Core SQLite - 15 bảng)
│   ├── Models/                      # Entities, DashboardViewModel, LockViewModels, ErrorViewModel
│   ├── Services/                    # ExcelImportService, AnalyticsService, AppLockService,
│   │                                # PseudonymizerService, SqliteBackupService, AppStoragePaths, ...
│   ├── Views/                       # 5 màn hình Dashboard + màn hình khóa PIN + Layout
│   ├── wwwroot/                     # CSS, JS, icon và Chart.js cục bộ
│   ├── ExamAnalyticsDashboard.csproj
│   └── Program.cs
├── database/
│   └── sqlite_schema_bo_trac_nghiem_1_12.sql   # Lược đồ SQLite 15 bảng (chuẩn Bộ trắc nghiệm 1.12.0)
├── MO_DASHBOARD.bat                 # Script khởi chạy nhanh trên Windows
└── README.md
```

---

## Hướng dẫn chạy

Yêu cầu khi chạy từ mã nguồn: [.NET 10 SDK](https://dotnet.microsoft.com/) trên Windows.

```powershell
# Cách 1: Chạy trực tiếp bản đóng gói Windows Desktop (nếu đã build/publish)
.\EduLens.exe

# Cách 2: Chạy giao diện Desktop (WinForms WebView2) từ mã nguồn
dotnet run --project ExamAnalyticsDashboard

# Cách 3: Chạy chế độ Web cục bộ (không mở cửa sổ WinForms)
dotnet run --project ExamAnalyticsDashboard -- --web
# (Có thể thêm --open-browser để tự mở trình duyệt mặc định)
```

Hoặc chạy nhanh chế độ demo trên Windows bằng `MO_DASHBOARD.bat`. Ứng dụng mặc định lắng nghe cục bộ tại `http://127.0.0.1:5196`.
