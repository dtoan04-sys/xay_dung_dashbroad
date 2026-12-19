# EduLens — Ứng dụng Phân tích Kết quả Kiểm tra

**EduLens** là ứng dụng Windows Desktop chạy cục bộ **100% offline** (C# .NET 10 + WinForms WebView2 + SQLite), hỗ trợ giáo viên THPT phân tích kết quả kiểm tra xuất từ hệ thống **Bộ trắc nghiệm 1.12.0 (`.xlsx`)** mà không cần cài đặt máy chủ cơ sở dữ liệu hay gửi dữ liệu học sinh lên bên thứ ba.

EduLens hỗ trợ cấu trúc dữ liệu Excel của Bộ trắc nghiệm 1.12.0, bao gồm các sheet nghiệp vụ bắt buộc (`DanhSachLop`, `DanhSachBai`, `KetQua`), các sheet mở rộng (`BaiLam`, `NganHangCauHoi`, `DacTa`, `MaTran`, `BaiDangLam`, `DanhSachGiaoBai`) và ngân hàng câu hỏi động `NH_*`. Dữ liệu sau xử lý được tổ chức thành 15 bảng nghiệp vụ trong SQLite.

---

## Quyền riêng tư, Bảo mật & Mô hình mối đe dọa

- **Giả danh hóa (Pseudonymization — HMAC-SHA256 + Windows DPAPI):** Mã học sinh gốc được chuyển đổi một chiều ổn định thành mã giả danh (`HS-XXXXXXXXXXXX`) bằng `HMAC-SHA256` với khóa bí mật 256-bit cục bộ được bảo vệ qua **Windows DPAPI (`DataProtectionScope.CurrentUser`)** trước khi lưu vào SQLite. Họ tên, email và mã định danh gốc không được ghi vào cơ sở dữ liệu hay nhật ký ứng dụng.
- **Mô hình mối đe dọa & Tuân thủ Nghị định 13/2023/NĐ-CP:** Đây là cơ chế **giả danh hóa (Pseudonymization)** — không phải ẩn danh tuyệt đối không thể đảo ngược — nhằm giảm thiểu rủi ro lộ lọt thông tin định danh cá nhân trong quá trình phân tích cục bộ và phù hợp định hướng bảo vệ dữ liệu cá nhân học sinh theo **Nghị định 13/2023/NĐ-CP**. Giáo viên chỉ có thể đối chiếu lại tên học sinh bằng `STT + Lớp` trên bảng `DanhSachLop` gốc của lớp; do đó người dùng vẫn cần bảo vệ tài khoản Windows và tệp Excel nguồn trên máy cá nhân.
- **Xử lý tệp Excel tải lên:** Xử lý workbook trong bộ nhớ tại tầng nghiệp vụ và không chủ động lưu trữ lâu dài tệp Excel gốc sau khi nhập. *(Lưu ý kỹ thuật: tầng máy chủ HTTP cục bộ của ASP.NET Core có thể sử dụng bộ đệm tạm theo cơ chế tiêu chuẩn của nền tảng trong thời gian tiếp nhận tệp lớn.)*
- **Chạy cục bộ & Khóa ứng dụng:** Ứng dụng chỉ lắng nghe trên địa chỉ loopback `127.0.0.1`, không truyền dữ liệu ra mạng, và tích hợp màn hình khóa bằng mã PIN (`PBKDF2-SHA256`) để hạn chế xem trái phép trên máy dùng chung.

---

## Tính năng chính

1. **Phổ điểm & Tra cứu học sinh (`Dashboard/Index`)**
   - Thống kê điểm trung bình, trung vị và phân tách chặt chẽ 4 trạng thái (`Hợp lệ`, `Bị khóa / Hủy`, `Chưa nộp`, `Chưa xác định`) theo lớp và bài kiểm tra.
   - Biểu đồ phổ điểm dựng hoàn toàn offline với Chart.js đóng gói nội bộ.
   - Tra cứu kết quả học sinh với mã giả danh + `STT`, hỗ trợ lọc tách biệt `Bị khóa / Không hợp lệ`, `Chưa nộp bài`, `Chưa xác định`, điểm `< 5,0`, `< 3,5` và tìm nhanh theo STT/mã giả danh.
2. **Phân tích câu hỏi (`Dashboard/ItemAnalysis`)**
   - **Độ khó ($p$):** Tỷ lệ làm đúng (câu trắc nghiệm đơn) hoặc điểm trung bình trên điểm tối đa (câu Đúng/Sai nhiều ý, trả lời ngắn).
   - **Độ phân biệt ($r$):** Hệ số tương quan **Corrected Item-Total Pearson** $r = \text{Corr}(X_j, T - X_j)$ giữa điểm từng câu và tổng điểm các câu còn lại cùng phiên bản đề; phân loại tự động (`Phân biệt tốt`, `Chấp nhận được`, `Phân biệt yếu`, `Nghịch đảo (r < 0 — cần rà soát)`) và gắn cờ cảnh báo cỡ mẫu nhỏ ($n < 20$).
   - **Chi tiết câu hỏi & Phân bố lựa chọn (Distractor Analysis):** Mở rộng ngay từng dòng câu hỏi để xem chủ đề, mức độ nhận thức, nội dung đề, các phương án, đáp án đúng và biểu đồ thanh phân bố lựa chọn của học sinh.
3. **Cảnh báo tụt điểm (`Dashboard/DropAlerts`)**
   - Theo dõi tiến độ học sinh theo chuỗi bài kiểm tra trong cùng môn và nhóm bài tương đương.
   - Cảnh báo khi **2 bài gần nhất liên tiếp thấp hơn mức nền** (trung bình 3 bài hợp lệ liền trước) từ $\ge 1{,}0$ điểm, hiển thị rõ `STT` + `Lớp` + mã giả danh để giáo viên đối chiếu ngay với `DanhSachLop`, đồng thời cảnh báo khi nhóm bài được suy luận tự động từ cột `Loại`.
4. **Nhập Excel chuẩn Bộ trắc nghiệm 1.12.0 (`Dashboard/Import`)**
   - Hỗ trợ đầy đủ các sheet bắt buộc (`DanhSachLop`, `DanhSachBai`, `KetQua`), các sheet mở rộng (`BaiLam`, `NganHangCauHoi`, `DacTa`, `MaTran`, `BaiDangLam`, `DanhSachGiaoBai`) và các sheet ngân hàng động `NH_*`.
   - Kiểm tra chặt chẽ toàn vẹn dữ liệu (chặn trùng bài nộp chính thức giữa các lần nhập tăng dần, hạ trạng thái bản ghi `VALID` thiếu điểm về `UNKNOWN`, chuẩn hóa định danh câu hỏi xáo đề theo hàm băm nội dung khi thiếu `MaCau`) và tự động giả danh hóa bằng `HMAC-SHA256`.
5. **Sao lưu & Khôi phục (`Dashboard/Backup`)**
   - Tạo bản sao lưu cơ sở dữ liệu SQLite cục bộ và khôi phục an toàn ngay trong ứng dụng.
6. **Khóa ứng dụng bằng mã PIN kiểu Zalo PC (`Lock`)**
   - Thiết lập/đổi/tắt mã PIN bảo vệ dữ liệu trên máy dùng chung, băm khóa an toàn với `PBKDF2-SHA256`.

---

## Kiến trúc, Cơ sở dữ liệu & Portable vs Thư mục dữ liệu

- **Nền tảng:** C# / ASP.NET Core MVC (`.NET 10`, `net10.0-windows`), WinForms + Microsoft Edge WebView2 (tự động dự phòng mở trình duyệt mặc định nếu máy chưa có WebView2 Runtime).
- **Lược đồ SQLite (15 bảng nghiệp vụ):** [`database/sqlite_schema_bo_trac_nghiem_1_12.sql`](database/sqlite_schema_bo_trac_nghiem_1_12.sql)
- **Thư viện chính:** Entity Framework Core SQLite, ClosedXML, Chart.js (offline), Microsoft.Web.WebView2.
- **Phân biệt bản Portable và Thư mục dữ liệu cục bộ:**
  - **Thư mục thực thi (Portable app):** Chứa `EduLens.exe`, thư viện phụ thuộc và `wwwroot/` — có thể giải nén và chạy ở bất kỳ thư mục nào mà không cần cài đặt `.NET`.
  - **Thư mục dữ liệu mặc định:** Lưu riêng tại `%LocalAppData%\ExamAnalyticsDashboard` (có thể tùy chỉnh bằng biến môi trường `Storage__DataDirectory`), gồm:
    - `analytics.db`: Cơ sở dữ liệu SQLite 15 bảng. **Giới hạn hiện tại:** tệp SQLite chưa mã hóa ở trạng thái nghỉ (*not encrypted at rest*); chỉ lưu mã giả danh chứ không lưu họ tên/email học sinh.
    - `hmac.key`: Khóa bí mật `HMAC-SHA256` được bảo vệ bằng **Windows DPAPI** gắn liền với tài khoản người dùng Windows hiện tại (`CurrentUser`) — không thể giải mã trực tiếp nếu chép sang tài khoản Windows hoặc máy tính khác.
    - `backups/`: Các bản sao lưu SQLite cục bộ.
  - **Lộ trình bảo mật (Roadmap):** Mã hóa toàn bộ cơ sở dữ liệu ở trạng thái nghỉ với **SQLCipher** và bổ sung **sao lưu di động mã hóa bằng mật khẩu (encrypted portable backup)** để di chuyển dữ liệu an toàn giữa nhiều máy tính.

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
├── ExamAnalyticsDashboard.Tests/    # Bộ kiểm thử tự động xUnit (Import, Psychometrics, DropAlerts)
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

---

## Kiểm thử tự động (xUnit)

Dự án đi kèm bộ kiểm thử tự động **xUnit** tại `ExamAnalyticsDashboard.Tests` kiểm chứng cả luồng nhập Excel/làm sạch dữ liệu (điểm 0 hợp lệ vs bị khóa, số thập phân kiểu Việt Nam, chặn trùng bài nộp chính thức giữa các lần nhập tăng dần, hạ trạng thái `VALID` thiếu điểm về `UNKNOWN`, định danh câu hỏi xáo đề bằng hàm băm nội dung, rollback giao dịch nguyên tử) lẫn các công thức đo lường giáo dục kiểm chứng bằng tay (độ khó $p$, Corrected Item-Total Pearson $r$, cảnh báo cỡ mẫu nhỏ $n < 20$, phân bố lựa chọn *distractor stats*, và quy tắc cảnh báo tụt điểm theo mức nền trượt).

```powershell
dotnet test ExamAnalyticsDashboard.Tests
```
