using System.Globalization;
using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace ExamAnalytics.Import;

internal sealed record SchoolClass(string Code, string Name, string SchoolYear);
internal sealed record Student(string Code, string ClassCode);
internal sealed record Exam(string Code, string Name, string Type, string Subject, string MatrixGroup, DateTimeOffset ExamDate);
internal sealed record ExamClass(string ExamCode, string ClassCode, DateTimeOffset ScheduledAt);
internal sealed record Submission(string Code, string ExamCode, string StudentCode, string ClassCode,
    DateTimeOffset SubmittedAt, decimal? Score, string Status);

internal sealed record CsvImportData(
    IReadOnlyCollection<SchoolClass> Classes,
    IReadOnlyCollection<Student> Students,
    IReadOnlyCollection<Exam> Exams,
    IReadOnlyCollection<ExamClass> ExamClasses,
    IReadOnlyCollection<Submission> Submissions)
{
    public static CsvImportData Read(string directory)
    {
        var classes = new Dictionary<string, SchoolClass>();
        var students = new Dictionary<string, Student>();
        var exams = new Dictionary<string, Exam>();
        var examClasses = new Dictionary<(string Exam, string Class), ExamClass>();
        var submissions = new Dictionary<string, Submission>();

        foreach (var row in ReadRows(directory, "DanhSachLop.csv", ["Lớp", "Tên lớp", "Năm học", "Mã học sinh"]))
        {
            var schoolClass = new SchoolClass(row.Required("Lớp"), row.Required("Tên lớp"), row.Required("Năm học"));
            var student = new Student(row.Required("Mã học sinh"), schoolClass.Code);
            AddRecord(classes, schoolClass.Code, schoolClass, row);
            AddRecord(students, student.Code, student, row);
        }

        foreach (var row in ReadRows(directory, "DanhSachBai.csv",
                     ["Mã đề", "Tên bài", "Loại", "Môn", "Nhóm ma trận", "Ngày thi", "Lớp", "Giờ làm"]))
        {
            var exam = new Exam(row.Required("Mã đề"), row.Required("Tên bài"), row.Required("Loại"),
                row.Required("Môn"), row.Required("Nhóm ma trận"), row.Timestamp("Ngày thi"));
            var assignment = new ExamClass(exam.Code, row.Required("Lớp"), row.Timestamp("Giờ làm"));
            if (!classes.ContainsKey(assignment.ClassCode))
                throw row.Error($"Lớp '{assignment.ClassCode}' thiếu trong DanhSachLop.csv.");

            AddRecord(exams, exam.Code, exam, row);
            AddRecord(examClasses, (exam.Code, assignment.ClassCode), assignment, row);
        }

        foreach (var row in ReadRows(directory, "KetQua.csv",
                     ["Mã bài", "Mã đề", "Mã HS", "Lớp", "Thời gian nộp", "Điểm (/10)", "Trạng thái"]))
        {
            var status = row.Required("Trạng thái");
            if (status is not ("VALID" or "INVALID"))
                throw row.Error("Trạng thái phải là VALID hoặc INVALID.");

            var submission = new Submission(row.Required("Mã bài"), row.Required("Mã đề"), row.Required("Mã HS"),
                row.Required("Lớp"), row.Timestamp("Thời gian nộp"), row.Score(status), status);

            if (!students.TryGetValue(submission.StudentCode, out var student) || student.ClassCode != submission.ClassCode)
                throw row.Error($"Học sinh '{submission.StudentCode}' không có trong danh sách lớp '{submission.ClassCode}'.");
            if (!examClasses.ContainsKey((submission.ExamCode, submission.ClassCode)))
                throw row.Error($"Đề '{submission.ExamCode}' chưa được gán cho lớp '{submission.ClassCode}'.");

            AddRecord(submissions, submission.Code, submission, row);
        }

        return new CsvImportData(classes.Values, students.Values, exams.Values, examClasses.Values, submissions.Values);
    }

    private static void AddRecord<TKey, TValue>(Dictionary<TKey, TValue> records, TKey key, TValue value, CsvRow row)
        where TKey : notnull
    {
        if (!records.TryAdd(key, value) && !EqualityComparer<TValue>.Default.Equals(records[key], value))
            throw row.Error($"Có hai dòng khai báo dữ liệu khác nhau cho mã '{key}'.");
    }

    private static IEnumerable<CsvRow> ReadRows(string directory, string fileName, string[] columns)
    {
        using var parser = new TextFieldParser(Path.Combine(directory, fileName), new UTF8Encoding(false, true))
        {
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = true
        };
        parser.SetDelimiters(",");

        var headers = ReadFields(parser, fileName);
        if (headers.Length != headers.Distinct(StringComparer.Ordinal).Count())
            throw new InvalidDataException($"{fileName}: có tên cột lặp lại.");

        var indices = headers.Select((name, index) => (name, index))
            .ToDictionary(header => header.name, header => header.index, StringComparer.Ordinal);
        foreach (var column in columns)
        {
            if (!indices.ContainsKey(column))
                throw new InvalidDataException($"{fileName}: thiếu cột '{column}'.");
        }

        while (!parser.EndOfData)
        {
            var line = parser.LineNumber;
            var fields = ReadFields(parser, fileName);
            var row = new CsvRow(fileName, line, indices, fields);
            if (fields.Length != headers.Length)
                throw row.Error($"Cần {headers.Length} trường, nhận được {fields.Length}.");

            yield return row;
        }
    }

    private static string[] ReadFields(TextFieldParser parser, string fileName)
    {
        try
        {
            return parser.ReadFields() ?? [];
        }
        catch (MalformedLineException error)
        {
            throw new InvalidDataException($"{fileName}, dòng {error.LineNumber}: cú pháp CSV không hợp lệ.", error);
        }
    }

    private sealed record CsvRow(string FileName, long Line, Dictionary<string, int> Indices, string[] Fields)
    {
        public InvalidDataException Error(string message) => new($"{FileName}, dòng {Line}: {message}");

        public string Required(string column)
        {
            var value = Fields[Indices[column]];
            return value.Length != 0 ? value : throw Error($"'{column}' không được để trống.");
        }

        public DateTimeOffset Timestamp(string column)
        {
            if (!DateTimeOffset.TryParseExact(Required(column), "yyyy-MM-dd'T'HH:mm:sszzz",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
                throw Error($"'{column}' phải có định dạng ISO kèm múi giờ, ví dụ 2026-11-02T08:00:00+07:00.");

            return value.ToUniversalTime();
        }

        public decimal? Score(string status)
        {
            var value = Fields[Indices["Điểm (/10)"]];
            if (status == "INVALID" && value.Length == 0)
                return null;

            if (!decimal.TryParse(value.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var score) || score < 0 || score > 10 || decimal.Round(score, 2) != score)
                throw Error("Điểm (/10) phải từ 0 đến 10, tối đa hai chữ số thập phân. Có thể để trống khi INVALID.");

            return score;
        }
    }
}
