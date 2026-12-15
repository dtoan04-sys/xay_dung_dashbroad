# Nạp CSV giả lập vào PostgreSQL và kiểm tra trong pgAdmin

Bộ demo gồm 2 lớp, 60 học sinh, 6 đề dùng chung cho hai lớp và 354 lượt nộp. Ba CSV nằm trong [`data/demo`](data/demo). Trình nhập C# dùng .NET 10 và Npgsql.

## 1. Tạo cơ sở dữ liệu trong pgAdmin

1. Mở **pgAdmin 4** và kết nối PostgreSQL. Nếu chưa đăng ký máy chủ, nhấp phải **Servers → Register → Server**. Ở thẻ **General**, đặt tên dễ nhớ. Ở thẻ **Connection**, nhập thông số tài khoản PostgreSQL. Với cài đặt mặc định trên máy cá nhân, các giá trị thường là `127.0.0.1`, cổng `5432`, database kết nối ban đầu `postgres` và username `postgres`. Dùng mật khẩu PostgreSQL của bạn. [Đăng ký máy chủ trong pgAdmin](https://www.pgadmin.org/docs/pgadmin4/latest/server_dialog.html)
2. Trong cây bên trái, nhấp phải **Databases → Create → Database** và đặt tên `exam_analytics`. Nếu database demo này đã tồn tại, mở database đó. [Tạo database trong pgAdmin](https://www.pgadmin.org/docs/pgadmin4/latest/database_dialog.html)
3. Nhấp phải `exam_analytics` → **Query Tool**. Mở [`database/001_schema.sql`](database/001_schema.sql) bằng nút **Open File**, rồi bấm **Execute** để chạy toàn bộ file. Chạy bước này một lần cho database mới. Sau đó có thể bấm **Refresh** dưới **Schemas → public → Tables** để thấy 5 bảng. [Query Tool của pgAdmin](https://www.pgadmin.org/docs/pgadmin4/latest/query_tool.html)

## 2. Nạp ba CSV bằng C#

Mở PowerShell, chuyển đến workspace và chạy đoạn sau. Chỉnh host, cổng, tên database và username cho khớp với kết nối trong pgAdmin. PowerShell sẽ yêu cầu mật khẩu riêng khi chạy. [Tham số kết nối của Npgsql](https://www.npgsql.org/doc/connection-string-parameters.html)

```powershell
Set-Location -LiteralPath 'E:\CNTT\THUC_TAP'

$env:EXAM_ANALYTICS_CONNECTION_STRING = 'Host=127.0.0.1;Port=5432;Database=exam_analytics;Username=postgres'
$postgresPassword = Read-Host 'Mật khẩu PostgreSQL' -AsSecureString
$env:PGPASSWORD = [System.Net.NetworkCredential]::new('', $postgresPassword).Password

try {
    dotnet run --project src/ExamAnalytics.Import -- data/demo
    if ($LASTEXITCODE -ne 0) { throw 'Lần nhập đầu thất bại.' }

    dotnet run --project src/ExamAnalytics.Import -- data/demo
    if ($LASTEXITCODE -ne 0) { throw 'Lần nhập lại thất bại.' }
} finally {
    Remove-Item -LiteralPath 'Env:\PGPASSWORD', 'Env:\EXAM_ANALYTICS_CONNECTION_STRING' -ErrorAction SilentlyContinue
    Remove-Variable -Name postgresPassword -ErrorAction SilentlyContinue
}
```

- Database mới sẽ báo **434 bản ghi thêm hoặc cập nhật** ở lần đầu. Con số gồm lớp, học sinh, đề, lượt gán đề và lượt nộp.
- Chạy lại cùng ba file sẽ báo **0 bản ghi thêm hoặc cập nhật**. PostgreSQL dùng khóa để nhận diện bản ghi đã có và chỉ cập nhật nếu nội dung thay đổi.
- Các CSV dùng UTF-8 và phân tách bằng dấu phẩy. Điểm như `"8,75"` có thể dùng dấu phẩy thập phân khi được đặt trong dấu ngoặc kép. Thời gian có múi giờ theo dạng `2026-11-02T08:00:00+07:00`. Lượt `INVALID` có thể để trống điểm.

## 3. Kiểm tra kết quả trong pgAdmin

Trong **Query Tool** của `exam_analytics`, mở [`database/004_verify_csv_demo.sql`](database/004_verify_csv_demo.sql). Chạy từng câu `SELECT` bằng cách chọn câu lệnh rồi bấm **Execute** để xem lần lượt ba kết quả.

| Truy vấn | Kết quả kỳ vọng |
| --- | --- |
| Đếm số dòng | 2 lớp, 60 học sinh, 6 đề, 12 lượt gán đề, 354 lượt nộp gồm 348 hợp lệ và 6 không hợp lệ |
| Tìm lượt nộp trùng theo mã đề và mã học sinh | 0 dòng |
| Phổ điểm đề `CSV-DE01` lớp `CSV-10A1` | 28 lượt hợp lệ, 1 lượt không hợp lệ, 1 học sinh chưa nộp, điểm trung bình 6,60 |

Bạn cũng có thể mở **Schemas → public → Tables → submissions**, nhấp phải và chọn **View/Edit Data → First 100 Rows** để xem trực tiếp. Script tạo schema chạy bằng pgAdmin, còn trình C# nạp ba file CSV vào cùng database mà pgAdmin đang mở.
