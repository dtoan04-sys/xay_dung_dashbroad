using ExamAnalytics.Import;
using Npgsql;

if (args is ["--help"])
{
    Console.WriteLine("Cách dùng: dotnet run --project src/ExamAnalytics.Import -- <thư mục CSV>");
    return 0;
}

if (args.Length != 1)
{
    Console.Error.WriteLine("Cần chỉ định một thư mục chứa DanhSachLop.csv, DanhSachBai.csv và KetQua.csv.");
    return 2;
}

var connectionString = Environment.GetEnvironmentVariable("EXAM_ANALYTICS_CONNECTION_STRING");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("Chưa đặt EXAM_ANALYTICS_CONNECTION_STRING.");
    return 2;
}

try
{
    var data = CsvImportData.Read(args[0]);
    await using var dataSource = NpgsqlDataSource.Create(connectionString);
    var changed = await PostgreSqlImporter.ImportAsync(dataSource, data);

    Console.WriteLine($"Đã đọc {data.Classes.Count} lớp, {data.Students.Count} học sinh, {data.Exams.Count} đề, " +
                      $"{data.ExamClasses.Count} lượt gán đề và {data.Submissions.Count} lượt nộp.");
    Console.WriteLine($"Số bản ghi thêm hoặc cập nhật: {changed}.");
    return 0;
}
catch (PostgresException error)
{
    Console.Error.WriteLine($"PostgreSQL từ chối đợt nhập ({error.SqlState}): {error.MessageText}");
    return 1;
}
catch (NpgsqlException error)
{
    Console.Error.WriteLine($"Lỗi kết nối hoặc ghi vào PostgreSQL: {error.Message}");
    return 1;
}
catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
{
    Console.Error.WriteLine($"Không thể nhập dữ liệu: {error.Message}");
    return 1;
}
