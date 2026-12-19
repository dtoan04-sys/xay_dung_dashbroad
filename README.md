# EduLens — Ứng dụng Phân tích Kết quả Kiểm tra

**EduLens** là ứng dụng Windows Desktop chạy cục bộ **100% offline** (C# .NET 10 + WinForms WebView2 + SQLite), hỗ trợ giáo viên THPT phân tích kết quả kiểm tra xuất từ hệ thống **Bộ trắc nghiệm 1.12.0 (`.xlsx`)** mà không cần cài đặt máy chủ cơ sở dữ liệu hay gửi dữ liệu học sinh lên bên thứ ba.

EduLens hỗ trợ cấu trúc dữ liệu Excel của Bộ trắc nghiệm 1.12.0, bao gồm các sheet nghiệp vụ bắt buộc (`DanhSachLop`, `DanhSachBai`, `KetQua`), các sheet mở rộng (`BaiLam`, `NganHangCauHoi`, `DacTa`, `MaTran`, `BaiDangLam`, `DanhSachGiaoBai`) và ngân hàng câu hỏi động `NH_*`. Dữ liệu sau xử lý được tổ chức thành 15 bảng nghiệp vụ (cùng bảng siêu dữ liệu `app_metadata`) trong SQLite.

---

## Quyền riêng tư, Bảo mật & Mô hình mối đe dọa

- **Giả danh hóa (Pseudonymization — HMAC-SHA256 + Windows DPAPI):** Mã học sinh gốc được chuyển đổi một chiều ổn định thành mã giả danh (`HS-XXXXXXXXXXXX`) bằng `HMAC-SHA256` với khóa bí mật 256-bit cục bộ được bảo vệ qua **Windows DPAPI (`DataProtectionScope.CurrentUser`)** trước khi lưu vào SQLite. Họ tên, email và mã định danh gốc không được ghi vào cơ sở dữ liệu hay nhật ký ứng dụng.
- **Bảo vệ dấu vân tay khóa HMAC (`app_metadata`):** Hệ thống lưu dấu vân tay khóa `hmac_key_fingerprint` trong bảng `app_metadata`. Nếu tệp `hmac.key` bị thiếu, không giải mã được (ví dụ khi sao chép sang tài khoản Windows hoặc máy tính khác) hoặc không khớp với dấu vân tay của CSDL hiện có, ứng dụng sẽ **chặn nhập tăng dần** để tránh làm sai lệch mã giả danh học sinh; giáo viên cần khôi phục đúng `hmac.key` gốc hoặc chọn *"Thay thế toàn bộ dữ liệu cũ trước khi nhập"* để tạo khóa mới đồng bộ.
- **Làm sạch `raw_state_json` (sheet `BaiDangLam`):** Khi nhập trạng thái bài đang làm (`InProgressSessions`), dữ liệu `raw_state_json` không được lưu nguyên văn mà được lọc theo danh sách trắng (chỉ giữ các trường cấu trúc tiến độ làm bài như `q`, `ans`, `idx`, `step`, `time`, `left`, `savedAt`, `mode`), loại bỏ các trường định danh tiềm ẩn (như `name`, `hoTen`, `student`, `maHs`, `code`, `email`, `lop`); nếu chuỗi đầu vào không phải JSON hợp lệ sẽ được lưu là `null`.
- **Mô hình mối đe dọa & Định hướng Nghị định 13/2023/NĐ-CP:** Đây là cơ chế **giả danh hóa (Pseudonymization)** — không phải ẩn danh tuyệt đối không thể đảo ngược — nhằm giảm thiểu rủi ro lộ lọt thông tin định danh cá nhân trong quá trình phân tích cục bộ và **phù hợp định hướng Nghị định 13/2023/NĐ-CP**. Vì `Lớp` và `STT` được giữ lại để giáo viên tra cứu nhanh trên lớp, **bất kỳ ai đồng thời sở hữu tệp `DanhSachLop` gốc đều có thể tái định danh học sinh mà không cần `hmac.key`**. Do đó, `analytics.db` (cùng tài khoản Windows và tệp Excel nguồn) phải được giới hạn chặt chẽ trên máy tính giáo viên do nhà trường ủy quyền.
- **Xử lý tệp Excel tải lên:** Xử lý workbook trong bộ nhớ tại tầng nghiệp vụ và không chủ động lưu trữ lâu dài tệp Excel gốc sau khi nhập. *(Lưu ý kỹ thuật: tầng máy chủ HTTP cục bộ của ASP.NET Core có thể sử dụng bộ đệm tạm theo cơ chế tiêu chuẩn của nền tảng trong thời gian tiếp nhận tệp lớn.)*
- **Chạy cục bộ, Phòng chống truy cập chéo nguồn & Khóa ứng dụng:**
  - Chỉ lắng nghe trên địa chỉ loopback `127.0.0.1` với cấu hình `AllowedHosts` giới hạn nghiêm ngặt `127.0.0.1;localhost`, không truyền dữ liệu ra mạng.
  - Từ chối HTTP `403 Forbidden` đối với các yêu cầu thay đổi dữ liệu (`POST`/`PUT`/`DELETE`/`PATCH`) có header `Origin` không thuộc `127.0.0.1` hoặc `localhost`.
  - Gắn header `Cache-Control: no-store, no-cache, must-revalidate` và `Pragma: no-cache` cho các phản hồi trang/dữ liệu (không áp dụng cho tài nguyên tĩnh) nhằm ngăn WebView2 lưu đệm điểm số học sinh lên đĩa.
  - Tích hợp màn hình khóa bằng mã PIN (`PBKDF2-SHA256`, có cơ chế khóa tạm thời sau 5 lần nhập sai liên tiếp) để hạn chế xem trái phép trên máy dùng chung.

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
   - Tùy chọn *"Thay thế toàn bộ dữ liệu cũ trước khi nhập"* mặc định **không tích chọn** để tránh ghi đè nhầm; khi được chọn trên CSDL đã có dữ liệu, hệ thống tự tạo bản sao lưu trước khi thay thế và tự động hủy nhập để giữ nguyên dữ liệu cũ nếu sao lưu thất bại.
   - Kiểm tra chặt chẽ toàn vẹn dữ liệu: chặn trùng bài nộp chính thức giữa các lần nhập tăng dần, bảo vệ dấu vân tay khóa HMAC (`app_metadata`), hạ trạng thái bản ghi `VALID` thiếu điểm về `UNKNOWN`, chuẩn hóa định danh câu hỏi xáo đề theo hàm băm nội dung kết hợp **cả thân câu lẫn phương án** (kèm tự động tách mã và cảnh báo nếu vẫn trùng trong cùng một lượt làm), làm sạch `raw_state_json` khỏi thông tin định danh và giả danh hóa tự động bằng `HMAC-SHA256`.
5. **Sao lưu & Khôi phục (`Dashboard/Backup`)**
   - Tạo bản sao lưu cơ sở dữ liệu SQLite cục bộ, **tự động sao lưu trước khi thay thế dữ liệu** (`pre-replace`) và **tự động sao lưu an toàn trước khi khôi phục** (`analytics_pre_restore_*.db`).
   - Trước khi ghi đè CSDL đang chạy khi khôi phục, `RestoreBackup` kiểm tra tính toàn vẹn tệp sao lưu bằng `PRAGMA integrity_check` và xác minh sự tồn tại của 4 bảng cốt lõi chuẩn v1.12 (`students`, `exams`, `submissions`, `question_banks`); đồng thời ẩn các bản chụp chuyển đổi lược đồ cũ (`analytics_pre_v1_12_*.db`) khỏi danh sách khôi phục.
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
    - `analytics.db`: Cơ sở dữ liệu SQLite (15 bảng nghiệp vụ + bảng siêu dữ liệu `app_metadata`). **Giới hạn hiện tại:** tệp SQLite chưa mã hóa ở trạng thái nghỉ (*not encrypted at rest*); chỉ lưu mã giả danh chứ không lưu họ tên/email học sinh, nhưng vì vẫn lưu `Lớp` và `STT` nên cần giữ trên máy tính giáo viên do nhà trường ủy quyền.
    - `hmac.key`: Khóa bí mật `HMAC-SHA256` được bảo vệ bằng **Windows DPAPI** gắn liền với tài khoản người dùng Windows hiện tại (`CurrentUser`) — không thể giải mã trực tiếp nếu chép sang tài khoản Windows hoặc máy tính khác.
    - `backups/`: Các bản sao lưu SQLite cục bộ.
  - **Lộ trình bảo mật (Roadmap):** Mã hóa toàn bộ cơ sở dữ liệu ở trạng thái nghỉ với **SQLCipher** và bổ sung **sao lưu di động mã hóa bằng mật khẩu (encrypted portable backup)** để di chuyển dữ liệu an toàn giữa nhiều máy tính.

---

## Giới hạn đã biết (Known Limitations)

1. **CSDL SQLite và tệp sao lưu chưa mã hóa ở trạng thái nghỉ (*not encrypted at rest*):** Tệp `analytics.db` và các bản sao lưu trong `backups/` hiện chưa mã hóa toàn tệp (lộ trình phát triển: tích hợp **SQLCipher**). Dù không lưu họ tên/email học sinh, tệp vẫn giữ `Lớp` và `STT` nên cần lưu trên máy tính giáo viên do nhà trường ủy quyền.
2. **Bản sao lưu không đóng gói kèm `hmac.key`:** Tệp sao lưu SQLite chỉ lưu cơ sở dữ liệu, không đi kèm `hmac.key` vì khóa này được bảo vệ bởi **Windows DPAPI (`DataProtectionScope.CurrentUser`)** gắn với tài khoản người dùng Windows hiện tại. Khi chuyển sang máy tính hoặc tài khoản Windows khác không có `hmac.key` gốc, ứng dụng chặn nhập tăng dần để tránh lệch mã giả danh (cần chọn thay thế toàn bộ dữ liệu để tạo khóa mới đồng bộ).
3. **Ngưỡng cảnh báo tụt điểm là quy ước sư phạm:** Ngưỡng cảnh báo khi 2 bài liên tiếp thấp hơn $\ge 1{,}0$ điểm so với mức nền trung bình 3 bài liền trước là quy ước sư phạm trực quan, chưa chuẩn hóa **Z-score** theo độ khó tương đối giữa các đề kiểm tra trong lớp.
4. **Phạm vi đo lường giáo dục (Psychometrics):** Phiên bản hiện tại tính độ khó ($p$), độ phân biệt **Corrected Item-Total Pearson ($r$)** (tương quan từng câu với tổng điểm các câu còn lại) và phân bố lựa chọn (*distractor analysis*). Các chỉ số độ tin cậy toàn đề như **KR-20 / Cronbach's Alpha** nằm ngoài phạm vi thực tập hiện tại.
5. **Giới hạn của khóa ứng dụng bằng mã PIN:** Bộ đếm số lần nhập sai mã PIN và thời gian tạm khóa 15 giây được lưu trong **RAM** (tự đặt lại khi khởi động lại ứng dụng). Khóa PIN chỉ bảo vệ quyền truy cập giao diện ứng dụng trên máy tính dùng chung, không thay thế phân quyền truy cập tệp tin ở mức hệ điều hành.
6. **Phạm vi đánh giá thực nghiệm:** Ứng dụng chưa trải qua khảo sát thực địa chính thức với giáo viên bên ngoài; việc kiểm thử hiện được tiến hành trên dữ liệu mẫu/tổng hợp chuẩn Bộ trắc nghiệm 1.12.0 và bộ kiểm thử tự động xUnit.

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
├── ExamAnalyticsDashboard.Tests/    # Bộ kiểm thử tự động xUnit (Import, Psychometrics, DropAlerts, Security & Backup)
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

Dự án đi kèm bộ kiểm thử tự động **xUnit** tại `ExamAnalyticsDashboard.Tests` (chạy độc lập trên mọi máy, có bộ tạo workbook mẫu trong bộ nhớ khi chưa có tệp mẫu sẵn) kiểm chứng toàn diện:
- **Nhập Excel & Làm sạch dữ liệu:** điểm 0 hợp lệ vs bị khóa, số thập phân kiểu Việt Nam, chặn trùng bài nộp chính thức giữa các lần nhập tăng dần, hạ trạng thái `VALID` thiếu điểm về `UNKNOWN`, tách câu hỏi cùng thân khác phương án không có `MaCau` bằng hàm băm nội dung kết hợp phương án, làm sạch PII trong `InProgressSessions.RawStateJson`, và rollback giao dịch nguyên tử.
- **Đo lường giáo dục & Cảnh báo tụt điểm:** kiểm chứng bằng tay độ khó $p$, Corrected Item-Total Pearson $r$, cảnh báo cỡ mẫu nhỏ $n < 20$, phân bố lựa chọn *distractor stats*, và quy tắc cảnh báo tụt điểm theo mức nền trượt.
- **Bảo mật & Sao lưu/Khôi phục (`SecurityAndBackupTests`):** tính ổn định của `PseudonymizerService`, cơ chế chặn nhập tăng dần khi lệch/mất dấu vân tay khóa HMAC (`app_metadata`) và đồng bộ lại khi chọn thay thế toàn bộ, khóa PIN `AppLockService` (`PBKDF2-SHA256` + thời gian chờ khóa sau 5 lần nhập sai liên tiếp), tạo bản sao lưu an toàn `analytics_pre_restore_*.db` trước khi khôi phục, từ chối tệp sao lưu hỏng/không phải SQLite qua `PRAGMA integrity_check`, và lọc bỏ tệp chụp lược đồ cũ `analytics_pre_v1_12_*.db`.

```powershell
dotnet test ExamAnalyticsDashboard.Tests
```
