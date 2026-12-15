using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using ExamAnalyticsDashboard.Data;
using ExamAnalyticsDashboard.Models;
using Microsoft.EntityFrameworkCore;

namespace ExamAnalyticsDashboard.Services;

public class ExcelImportService
{
    private readonly AppDbContext _db;
    private readonly PseudonymizerService _pseudonymizer;

    public ExcelImportService(AppDbContext db, PseudonymizerService pseudonymizer)
    {
        _db = db;
        _pseudonymizer = pseudonymizer;
    }

    public async Task<ExcelImportResult> ImportWorkbookAsync(Stream excelStream, string fileName)
    {
        var result = new ExcelImportResult { FileName = Path.GetFileName(fileName) };

        // Đọc toàn bộ vào RAM để không ghi file tạm chứa dữ liệu định danh xuống đĩa
        using var memory = new MemoryStream();
        await excelStream.CopyToAsync(memory);
        memory.Position = 0;

        XLWorkbook workbook;
        try
        {
            workbook = new XLWorkbook(memory);
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Message = "Không thể đọc file Excel (.xlsx). Hãy đảm bảo file được tải xuống đúng định dạng Microsoft Excel (.xlsx) từ Google Sheets.";
            result.Errors.Add($"Lỗi mở workbook: {ex.Message}");
            return result;
        }

        using (workbook)
        {
            var wsLop = FindWorksheet(workbook, "DanhSachLop", "Danh sach lop", "Classes");
            var wsBai = FindWorksheet(workbook, "DanhSachBai", "Danh sach bai", "Exams");
            var wsKetQua = FindWorksheet(workbook, "KetQua", "Ket qua", "Submissions");
            var wsBaiLam = FindWorksheet(workbook, "BaiLam", "Bai lam", "Answers");
            var wsGiaoBai = FindWorksheet(workbook, "DanhSachGiaoBai", "Danh sach giao bai", "Assignments");

            if (wsLop is null)
                result.Errors.Add("Thiếu tab bắt buộc 'DanhSachLop'. Cách sửa: Giữ nguyên tên tab DanhSachLop khi tải Excel từ Google Sheets.");
            if (wsBai is null)
                result.Errors.Add("Thiếu tab bắt buộc 'DanhSachBai'. Cách sửa: Giữ nguyên tên tab DanhSachBai khi tải Excel từ Google Sheets.");
            if (wsKetQua is null)
                result.Errors.Add("Thiếu tab bắt buộc 'KetQua'. Cách sửa: Giữ nguyên tên tab KetQua khi tải Excel từ Google Sheets.");

            if (result.Errors.Count > 0)
            {
                result.Success = false;
                result.Message = "Workbook thiếu các tab bắt buộc. Dữ liệu hiện có trong hệ thống vẫn được giữ nguyên.";
                return result;
            }

            if (wsBaiLam is null)
                result.SourceLimitations.Add("Workbook chưa có tab 'BaiLam': Chức năng Phân tích câu hỏi (độ khó, độ phân biệt Pearson) sẽ chưa có dữ liệu cho đợt nhập này.");
            if (wsGiaoBai is null)
                result.SourceLimitations.Add("Workbook chưa có tab 'DanhSachGiaoBai': Mẫu số 'Chưa nộp' đang dùng danh sách học sinh trong 'DanhSachLop' của lớp được giao bài.");

            var classesToUpsert = new Dictionary<string, ClassEntity>(StringComparer.OrdinalIgnoreCase);
            var studentsToUpsert = new Dictionary<string, StudentEntity>(StringComparer.OrdinalIgnoreCase);
            var examsToUpsert = new Dictionary<string, ExamEntity>(StringComparer.OrdinalIgnoreCase);
            var examClassesToUpsert = new Dictionary<string, ExamClassEntity>(StringComparer.OrdinalIgnoreCase);
            var assignmentsToUpsert = new Dictionary<string, ExamAssignmentEntity>(StringComparer.OrdinalIgnoreCase);
            var submissionsToUpsert = new Dictionary<string, SubmissionEntity>(StringComparer.OrdinalIgnoreCase);
            var answersToUpsert = new Dictionary<string, SubmissionAnswerEntity>(StringComparer.OrdinalIgnoreCase);

            // 1. Parse DanhSachLop
            ParseDanhSachLop(wsLop!, classesToUpsert, studentsToUpsert, result);

            // 2. Parse DanhSachBai
            ParseDanhSachBai(wsBai!, classesToUpsert, examsToUpsert, examClassesToUpsert, result);

            // 3. Parse DanhSachGiaoBai (nếu có)
            if (wsGiaoBai is not null)
                ParseDanhSachGiaoBai(wsGiaoBai, examsToUpsert, assignmentsToUpsert, result);

            // 4. Parse KetQua
            ParseKetQua(wsKetQua!, examsToUpsert, classesToUpsert, studentsToUpsert, submissionsToUpsert, result);

            // 5. Parse BaiLam (nếu có)
            if (wsBaiLam is not null)
                ParseBaiLam(wsBaiLam, submissionsToUpsert, answersToUpsert, result);

            if (result.Errors.Count > 0)
            {
                result.Success = false;
                result.Message = $"Phát hiện {result.Errors.Count} lỗi dữ liệu. Đã hủy toàn bộ đợt nhập để bảo toàn dữ liệu hiện có.";
                return result;
            }

            // Nếu không có DanhSachGiaoBai tường minh cho một đề, tự tạo danh sách giao bài theo lớp được gán
            foreach (var ec in examClassesToUpsert.Values)
            {
                if (examsToUpsert.TryGetValue(ec.ExamCode, out var exam) && !exam.HasExplicitAssignmentList)
                {
                    foreach (var st in studentsToUpsert.Values.Where(s => s.ClassCode.Equals(ec.ClassCode, StringComparison.OrdinalIgnoreCase) && s.IsActive))
                    {
                        var key = $"{ec.ExamCode}|{st.StudentPseudoId}";
                        assignmentsToUpsert.TryAdd(key, new ExamAssignmentEntity
                        {
                            ExamCode = ec.ExamCode,
                            StudentPseudoId = st.StudentPseudoId,
                            ClassCode = ec.ClassCode
                        });
                    }
                }
            }

            // 6. Ghi nguyên tử trong 1 transaction SQLite (upsert theo khóa ổn định, không tự xóa lịch sử cũ)
            await using var tx = await _db.Database.BeginTransactionAsync();
            try
            {
                foreach (var cls in classesToUpsert.Values)
                {
                    var existing = await _db.Classes.FindAsync(cls.ClassCode);
                    if (existing is null)
                    {
                        _db.Classes.Add(cls);
                    }
                    else
                    {
                        existing.ClassName = cls.ClassName;
                        existing.SchoolYear = cls.SchoolYear;
                    }
                    result.ClassesUpserted++;
                }

                foreach (var st in studentsToUpsert.Values)
                {
                    var existing = await _db.Students.FindAsync(st.StudentPseudoId);
                    if (existing is null)
                    {
                        _db.Students.Add(st);
                    }
                    else
                    {
                        existing.ClassCode = st.ClassCode;
                        existing.IsActive = st.IsActive;
                    }
                    result.StudentsUpserted++;
                }

                foreach (var exam in examsToUpsert.Values)
                {
                    var existing = await _db.Exams.FindAsync(exam.ExamCode);
                    if (existing is null)
                    {
                        _db.Exams.Add(exam);
                    }
                    else
                    {
                        existing.ExamName = exam.ExamName;
                        existing.ExamType = exam.ExamType;
                        existing.Subject = exam.Subject;
                        existing.EquivalentGroup = exam.EquivalentGroup;
                        existing.MaxScore = exam.MaxScore;
                        existing.ExamDate = exam.ExamDate;
                        existing.HasExplicitAssignmentList = exam.HasExplicitAssignmentList;
                    }
                    result.ExamsUpserted++;
                }

                foreach (var ec in examClassesToUpsert.Values)
                {
                    var existing = await _db.ExamClasses.FindAsync(ec.ExamCode, ec.ClassCode);
                    if (existing is null)
                    {
                        _db.ExamClasses.Add(ec);
                    }
                    else
                    {
                        existing.ScheduledAt = ec.ScheduledAt;
                    }
                    result.ExamClassesUpserted++;
                }

                foreach (var assign in assignmentsToUpsert.Values)
                {
                    var existing = await _db.ExamAssignments.FindAsync(assign.ExamCode, assign.StudentPseudoId);
                    if (existing is null)
                    {
                        _db.ExamAssignments.Add(assign);
                    }
                    else
                    {
                        existing.ClassCode = assign.ClassCode;
                    }
                    result.AssignmentsUpserted++;
                }

                foreach (var sub in submissionsToUpsert.Values)
                {
                    var existing = await _db.Submissions.FindAsync(sub.SubmissionCode);
                    if (existing is null)
                    {
                        _db.Submissions.Add(sub);
                    }
                    else
                    {
                        existing.ExamCode = sub.ExamCode;
                        existing.StudentPseudoId = sub.StudentPseudoId;
                        existing.ClassCode = sub.ClassCode;
                        existing.ExamVersionCode = sub.ExamVersionCode;
                        existing.SubmittedAt = sub.SubmittedAt;
                        existing.RawScore = sub.RawScore;
                        existing.MaxScore = sub.MaxScore;
                        existing.Score10 = sub.Score10;
                        existing.Status = sub.Status;
                        existing.InvalidReason = sub.InvalidReason;
                        existing.IsOfficial = sub.IsOfficial;
                    }
                    result.SubmissionsUpserted++;
                    if (sub.Status is SubmissionStatuses.Locked or SubmissionStatuses.Invalid)
                        result.LockedOrInvalidCount++;
                    else if (sub.Status == SubmissionStatuses.Unknown)
                        result.UnknownStatusCount++;
                }

                if (answersToUpsert.Count > 0)
                {
                    var subCodes = answersToUpsert.Values.Select(a => a.SubmissionCode).Distinct().ToList();
                    var existingAnswers = await _db.SubmissionAnswers
                        .Where(a => subCodes.Contains(a.SubmissionCode))
                        .ToDictionaryAsync(a => $"{a.SubmissionCode}|{a.QuestionCode}|{a.QuestionVersion}", StringComparer.OrdinalIgnoreCase);

                    foreach (var kv in answersToUpsert)
                    {
                        if (existingAnswers.TryGetValue(kv.Key, out var existing))
                        {
                            existing.ExamVersionCode = kv.Value.ExamVersionCode;
                            existing.DisplayOrder = kv.Value.DisplayOrder;
                            existing.EarnedScore = kv.Value.EarnedScore;
                            existing.MaxScore = kv.Value.MaxScore;
                            existing.IsBlank = kv.Value.IsBlank;
                            existing.IsBinary = kv.Value.IsBinary;
                        }
                        else
                        {
                            _db.SubmissionAnswers.Add(kv.Value);
                        }
                        result.AnswersUpserted++;
                    }
                }

                _db.ImportBatches.Add(new ImportBatchEntity
                {
                    FileName = result.FileName,
                    ImportedAt = DateTime.Now,
                    ClassesCount = result.ClassesUpserted,
                    StudentsCount = result.StudentsUpserted,
                    ExamsCount = result.ExamsUpserted,
                    SubmissionsCount = result.SubmissionsUpserted,
                    AnswersCount = result.AnswersUpserted,
                    SourceLimitations = result.SourceLimitations.Count > 0
                        ? string.Join(" | ", result.SourceLimitations)
                        : null
                });

                await _db.SaveChangesAsync();
                await tx.CommitAsync();

                result.Success = true;
                result.Message = $"Nhập thành công file '{result.FileName}' (đã giả danh hóa học sinh bằng HMAC cục bộ).";
                return result;
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                result.Success = false;
                result.Message = "Lỗi khi ghi dữ liệu vào SQLite. Giao dịch đã được hoàn tác toàn bộ.";
                result.Errors.Add(ex.Message);
                return result;
            }
        }
    }

    private void ParseDanhSachLop(
        IXLWorksheet ws,
        Dictionary<string, ClassEntity> classes,
        Dictionary<string, StudentEntity> students,
        ExcelImportResult result)
    {
        var headers = ReadHeaders(ws);
        var colClass = FindCol(headers, "malop", "class_code", "lop");
        var colClassName = FindCol(headers, "tenlop", "class_name");
        var colYear = FindCol(headers, "namhoc", "school_year");
        var colStudent = FindCol(headers, "mahs", "mahocsinh", "student_code", "ma_hs");
        var colActive = FindCol(headers, "danghoc", "is_active", "trangthai");

        if (colClass is null || colStudent is null)
        {
            result.Errors.Add($"Tab '{ws.Name}' (dòng 1): Thiếu cột bắt buộc 'MaLop' (hoặc 'Lớp') và 'MaHS' (hoặc 'Mã học sinh'). Cách sửa: Kiểm tra lại hàng tiêu đề ở dòng 1.");
            return;
        }

        var seenRawStudents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;
        for (int r = 2; r <= lastRow; r++)
        {
            if (ws.Row(r).IsEmpty()) continue;

            var classCode = GetCellText(ws.Cell(r, colClass.Value));
            var rawStudentCode = GetCellText(ws.Cell(r, colStudent.Value));

            if (string.IsNullOrWhiteSpace(classCode))
            {
                result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Thiếu mã lớp. Cách sửa: Điền mã lớp (ví dụ 10A1) hoặc xóa dòng trống.");
                continue;
            }
            if (string.IsNullOrWhiteSpace(rawStudentCode))
            {
                result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Thiếu mã học sinh. Cách sửa: Điền mã học sinh gốc (định dạng Văn bản để giữ số 0 đầu nếu có).");
                continue;
            }

            if (ws.Cell(r, colStudent.Value).DataType == XLDataType.Number && rawStudentCode.Length < 4)
            {
                result.Warnings.Add($"Tab '{ws.Name}', dòng {r}: Mã học sinh đang ở kiểu Số ({rawStudentCode}). Nếu mã gốc có số 0 ở đầu, hãy định dạng cột này là Văn bản (Plain text) trong Google Sheets.");
            }

            if (!seenRawStudents.Add($"{classCode}|{rawStudentCode}"))
            {
                result.Warnings.Add($"Tab '{ws.Name}', dòng {r}: Phát hiện học sinh trùng trong cùng lớp '{classCode}', hệ thống đã gộp theo mã giả danh.");
            }

            var className = colClassName.HasValue ? GetCellText(ws.Cell(r, colClassName.Value)) : "";
            var schoolYear = colYear.HasValue ? GetCellText(ws.Cell(r, colYear.Value)) : "2025-2026";
            if (string.IsNullOrWhiteSpace(className)) className = $"Lớp {classCode}";
            if (string.IsNullOrWhiteSpace(schoolYear)) schoolYear = "2025-2026";

            classes[classCode] = new ClassEntity
            {
                ClassCode = classCode,
                ClassName = className,
                SchoolYear = schoolYear
            };

            var pseudoId = _pseudonymizer.PseudonymizeStudentCode(rawStudentCode);
            var isActive = true;
            if (colActive.HasValue)
            {
                var activeText = NormalizeHeader(GetCellText(ws.Cell(r, colActive.Value)));
                if (activeText is "0" or "false" or "khong" or "nghi" or "inactive")
                    isActive = false;
            }

            students[pseudoId] = new StudentEntity
            {
                StudentPseudoId = pseudoId,
                ClassCode = classCode,
                IsActive = isActive
            };
        }
    }

    private void ParseDanhSachBai(
        IXLWorksheet ws,
        Dictionary<string, ClassEntity> classes,
        Dictionary<string, ExamEntity> exams,
        Dictionary<string, ExamClassEntity> examClasses,
        ExcelImportResult result)
    {
        var headers = ReadHeaders(ws);
        var colExamCode = FindCol(headers, "made", "exam_code", "mabai", "mabaikiemtra");
        var colExamName = FindCol(headers, "tende", "tenbai", "exam_name", "tieude");
        var colClass = FindCol(headers, "lop", "malop", "class_code", "cacloap", "caclop");
        var colSubject = FindCol(headers, "mon", "monhoc", "subject");
        var colGroup = FindCol(headers, "nhomtuongduong", "nhombaituongduong", "equivalent_group", "matrix_group", "nhomde");
        var colExamType = FindCol(headers, "loaibai", "exam_type", "hinhthuc");
        var colMaxScore = FindCol(headers, "thangdiem", "diemtoida", "max_score");
        var colDate = FindCol(headers, "ngaythi", "ngaykiemtra", "exam_date", "ngaytao", "ngay");

        if (colExamCode is null)
        {
            result.Errors.Add($"Tab '{ws.Name}' (dòng 1): Thiếu cột bắt buộc 'MaDe' (hoặc 'Mã đề'). Cách sửa: Thêm/đặt lại tên cột tiêu đề 'MaDe'.");
            return;
        }

        if (colGroup is null)
            result.SourceLimitations.Add("Tab 'DanhSachBai' chưa có cột 'NhomTuongDuong': Cảnh báo tụt điểm cần giáo viên xác nhận nhóm bài tương đương mới so sánh được.");
        if (colMaxScore is null)
            result.SourceLimitations.Add("Tab 'DanhSachBai' chưa có cột 'ThangDiem': Hệ thống tạm mặc định thang điểm 10.");

        var lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;
        for (int r = 2; r <= lastRow; r++)
        {
            if (ws.Row(r).IsEmpty()) continue;

            var examCode = GetCellText(ws.Cell(r, colExamCode.Value));
            if (string.IsNullOrWhiteSpace(examCode))
            {
                result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Thiếu mã đề. Cách sửa: Điền mã đề duy nhất.");
                continue;
            }

            var examName = colExamName.HasValue ? GetCellText(ws.Cell(r, colExamName.Value)) : examCode;
            if (string.IsNullOrWhiteSpace(examName)) examName = examCode;

            var subject = colSubject.HasValue ? GetCellText(ws.Cell(r, colSubject.Value)) : "";
            if (string.IsNullOrWhiteSpace(subject)) subject = "Chưa phân môn";

            var group = colGroup.HasValue ? GetCellText(ws.Cell(r, colGroup.Value)) : null;
            if (string.IsNullOrWhiteSpace(group)) group = null;

            var examType = colExamType.HasValue ? GetCellText(ws.Cell(r, colExamType.Value)) : "Kiểm tra";
            if (string.IsNullOrWhiteSpace(examType)) examType = "Kiểm tra";

            double maxScore = 10.0;
            if (colMaxScore.HasValue && !ws.Cell(r, colMaxScore.Value).IsEmpty())
            {
                if (!TryParseDouble(ws.Cell(r, colMaxScore.Value), out maxScore) || maxScore <= 0)
                {
                    result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Thang điểm '{GetCellText(ws.Cell(r, colMaxScore.Value))}' không hợp lệ. Cách sửa: Nhập số dương (ví dụ 10 hoặc 20).");
                    continue;
                }
            }

            DateTime? examDate = null;
            if (colDate.HasValue && !ws.Cell(r, colDate.Value).IsEmpty())
            {
                if (!TryParseDateTime(ws.Cell(r, colDate.Value), out var dt))
                {
                    result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Ngày kiểm tra '{GetCellText(ws.Cell(r, colDate.Value))}' không đúng định dạng ngày. Cách sửa: Dùng định dạng yyyy-MM-dd hoặc dd/MM/yyyy.");
                    continue;
                }
                examDate = dt;
            }

            exams[examCode] = new ExamEntity
            {
                ExamCode = examCode,
                ExamName = examName,
                ExamType = examType,
                Subject = subject,
                EquivalentGroup = group,
                MaxScore = maxScore,
                ExamDate = examDate
            };

            if (colClass.HasValue)
            {
                var rawClasses = GetCellText(ws.Cell(r, colClass.Value));
                var classCodes = rawClasses.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var clsCode in classCodes)
                {
                    if (!classes.ContainsKey(clsCode))
                    {
                        classes[clsCode] = new ClassEntity
                        {
                            ClassCode = clsCode,
                            ClassName = $"Lớp {clsCode}",
                            SchoolYear = "2025-2026"
                        };
                    }

                    var ecKey = $"{examCode}|{clsCode}";
                    examClasses[ecKey] = new ExamClassEntity
                    {
                        ExamCode = examCode,
                        ClassCode = clsCode,
                        ScheduledAt = examDate
                    };
                }
            }
        }
    }

    private void ParseDanhSachGiaoBai(
        IXLWorksheet ws,
        Dictionary<string, ExamEntity> exams,
        Dictionary<string, ExamAssignmentEntity> assignments,
        ExcelImportResult result)
    {
        var headers = ReadHeaders(ws);
        var colExam = FindCol(headers, "made", "exam_code");
        var colClass = FindCol(headers, "malop", "lop", "class_code");
        var colStudent = FindCol(headers, "mahs", "mahocsinh", "student_code");

        if (colExam is null || colStudent is null)
        {
            result.Errors.Add($"Tab '{ws.Name}' (dòng 1): Thiếu cột 'MaDe' hoặc 'MaHS'. Cách sửa: Bổ sung đủ hai cột này.");
            return;
        }

        var lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;
        for (int r = 2; r <= lastRow; r++)
        {
            if (ws.Row(r).IsEmpty()) continue;

            var examCode = GetCellText(ws.Cell(r, colExam.Value));
            var rawStudent = GetCellText(ws.Cell(r, colStudent.Value));
            var classCode = colClass.HasValue ? GetCellText(ws.Cell(r, colClass.Value)) : "";

            if (string.IsNullOrWhiteSpace(examCode) || string.IsNullOrWhiteSpace(rawStudent))
                continue;

            if (!exams.TryGetValue(examCode, out var exam))
            {
                result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Mã đề '{examCode}' không tồn tại trong tab 'DanhSachBai'. Cách sửa: Bổ sung đề vào 'DanhSachBai' hoặc sửa lại mã đề.");
                continue;
            }

            exam.HasExplicitAssignmentList = true;
            var pseudoId = _pseudonymizer.PseudonymizeStudentCode(rawStudent);
            assignments[$"{examCode}|{pseudoId}"] = new ExamAssignmentEntity
            {
                ExamCode = examCode,
                StudentPseudoId = pseudoId,
                ClassCode = classCode
            };
        }
    }

    private void ParseKetQua(
        IXLWorksheet ws,
        Dictionary<string, ExamEntity> exams,
        Dictionary<string, ClassEntity> classes,
        Dictionary<string, StudentEntity> students,
        Dictionary<string, SubmissionEntity> submissions,
        ExcelImportResult result)
    {
        var headers = ReadHeaders(ws);
        var colSubCode = FindCol(headers, "maluotlam", "mabai", "submission_code", "maluot");
        var colExamCode = FindCol(headers, "made", "exam_code");
        var colClassCode = FindCol(headers, "malop", "lop", "class_code");
        var colStudent = FindCol(headers, "mahs", "mahocsinh", "student_code");
        var colScore = FindCol(headers, "diem", "diemchinhthuc", "score", "score_10", "diemso");
        var colMaxScore = FindCol(headers, "thangdiem", "diemtoida", "max_score");
        var colStatus = FindCol(headers, "trangthai", "status", "trangthailuot");
        var colReason = FindCol(headers, "lydokhoa", "lydo", "lydokhoahuy", "invalid_reason", "ghichu");
        var colSubmittedAt = FindCol(headers, "thoidiemnop", "thoigiannop", "submitted_at", "ngaynop", "timestamp");
        var colVersion = FindCol(headers, "maphienbande", "phienbande", "exam_version_code", "madecon");
        var colOfficial = FindCol(headers, "luotchinhthuc", "chinhthuc", "is_official");

        if (colSubCode is null || colExamCode is null || colStudent is null || colScore is null)
        {
            result.Errors.Add($"Tab '{ws.Name}' (dòng 1): Thiếu cột bắt buộc ('MaLuotLam'/'MaBai', 'MaDe', 'MaHS', 'Diem'). Cách sửa: Kiểm tra hàng tiêu đề dòng 1 của tab KetQua.");
            return;
        }

        var missingStatusColumn = colStatus is null;
        if (missingStatusColumn)
            result.SourceLimitations.Add("Tab 'KetQua' chưa có cột 'TrangThai': Các lượt 0 điểm không rõ nguyên nhân được xếp vào nhóm 'Chưa xác định' thay vì tự suy đoán.");

        var seenSubCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var officialStudentExam = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;

        for (int r = 2; r <= lastRow; r++)
        {
            if (ws.Row(r).IsEmpty()) continue;

            var subCode = GetCellText(ws.Cell(r, colSubCode.Value));
            var examCode = GetCellText(ws.Cell(r, colExamCode.Value));
            var rawStudent = GetCellText(ws.Cell(r, colStudent.Value));

            if (string.IsNullOrWhiteSpace(subCode) || string.IsNullOrWhiteSpace(examCode) || string.IsNullOrWhiteSpace(rawStudent))
            {
                result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Thiếu Mã lượt làm, Mã đề hoặc Mã học sinh. Cách sửa: Điền đầy đủ hoặc xóa dòng trống.");
                continue;
            }

            if (!seenSubCodes.Add(subCode))
            {
                result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Trùng mã lượt làm '{subCode}'. Cách sửa: Đảm bảo mỗi lượt nộp có một mã duy nhất.");
                continue;
            }

            if (!exams.TryGetValue(examCode, out var exam))
            {
                result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Mã đề '{examCode}' không có trong tab 'DanhSachBai'. Cách sửa: Bổ sung đề '{examCode}' vào tab DanhSachBai.");
                continue;
            }

            var pseudoId = _pseudonymizer.PseudonymizeStudentCode(rawStudent);
            var classCode = colClassCode.HasValue ? GetCellText(ws.Cell(r, colClassCode.Value)) : "";
            if (string.IsNullOrWhiteSpace(classCode) && students.TryGetValue(pseudoId, out var stExisting))
                classCode = stExisting.ClassCode;

            if (string.IsNullOrWhiteSpace(classCode))
            {
                result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Không xác định được lớp của học sinh (thiếu cột MaLop và không có trong DanhSachLop). Cách sửa: Bổ sung học sinh vào DanhSachLop hoặc điền cột MaLop.");
                continue;
            }

            if (!classes.ContainsKey(classCode))
            {
                classes[classCode] = new ClassEntity { ClassCode = classCode, ClassName = $"Lớp {classCode}", SchoolYear = "2025-2026" };
            }

            double? rawScore = null;
            if (!ws.Cell(r, colScore.Value).IsEmpty())
            {
                if (!TryParseDouble(ws.Cell(r, colScore.Value), out var parsedScore) || parsedScore < 0)
                {
                    result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Điểm '{GetCellText(ws.Cell(r, colScore.Value))}' không hợp lệ. Cách sửa: Nhập số không âm (dùng dấu chấm hoặc phẩy thập phân).");
                    continue;
                }
                rawScore = parsedScore;
            }

            double maxScore = exam.MaxScore > 0 ? exam.MaxScore : 10.0;
            if (colMaxScore.HasValue && !ws.Cell(r, colMaxScore.Value).IsEmpty())
            {
                if (!TryParseDouble(ws.Cell(r, colMaxScore.Value), out maxScore) || maxScore <= 0)
                {
                    result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Thang điểm '{GetCellText(ws.Cell(r, colMaxScore.Value))}' không hợp lệ.");
                    continue;
                }
            }

            if (rawScore.HasValue && rawScore.Value > maxScore + 0.001)
            {
                result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Điểm ({rawScore.Value}) lớn hơn thang điểm ({maxScore}). Cách sửa: Kiểm tra lại cột Điểm hoặc Thang điểm.");
                continue;
            }

            DateTime submittedAt = exam.ExamDate ?? DateTime.Now;
            if (colSubmittedAt.HasValue && !ws.Cell(r, colSubmittedAt.Value).IsEmpty())
            {
                if (!TryParseDateTime(ws.Cell(r, colSubmittedAt.Value), out submittedAt))
                {
                    result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Thời điểm nộp '{GetCellText(ws.Cell(r, colSubmittedAt.Value))}' không hợp lệ. Cách sửa: Dùng định dạng yyyy-MM-dd HH:mm hoặc dd/MM/yyyy HH:mm.");
                    continue;
                }
            }

            var reason = colReason.HasValue ? GetCellText(ws.Cell(r, colReason.Value)) : null;
            if (string.IsNullOrWhiteSpace(reason)) reason = null;

            string status;
            if (missingStatusColumn)
            {
                if (!string.IsNullOrWhiteSpace(reason))
                    status = SubmissionStatuses.Locked;
                else if (rawScore is null || Math.Abs(rawScore.Value) < 1e-9)
                    status = SubmissionStatuses.Unknown;
                else
                    status = SubmissionStatuses.Valid;
            }
            else
            {
                var rawStatus = NormalizeHeader(GetCellText(ws.Cell(r, colStatus!.Value)));
                status = rawStatus switch
                {
                    "valid" or "hople" or "ok" or "danop" => SubmissionStatuses.Valid,
                    "locked" or "bikhoa" or "khoa" or "vipham" => SubmissionStatuses.Locked,
                    "invalid" or "khonghople" or "huy" or "bihuy" => SubmissionStatuses.Invalid,
                    "" or "unknown" or "chuaxacdinh" => SubmissionStatuses.Unknown,
                    _ => SubmissionStatuses.Unknown
                };
            }

            var isOfficial = true;
            if (colOfficial.HasValue && !ws.Cell(r, colOfficial.Value).IsEmpty())
            {
                var offText = NormalizeHeader(GetCellText(ws.Cell(r, colOfficial.Value)));
                if (offText is "0" or "false" or "khong" or "no" or "phu")
                    isOfficial = false;
            }

            if (isOfficial && !officialStudentExam.Add($"{examCode}|{pseudoId}"))
            {
                result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Cùng một học sinh có từ 2 lượt 'Chính thức' trở lên cho đề '{examCode}'. Cách sửa: Chốt duy nhất 1 lượt chính thức (cột LuotChinhThuc = 1, các lượt làm lại = 0).");
                continue;
            }

            var versionCode = colVersion.HasValue ? GetCellText(ws.Cell(r, colVersion.Value)) : "DEFAULT";
            if (string.IsNullOrWhiteSpace(versionCode)) versionCode = "DEFAULT";

            double? score10 = rawScore.HasValue ? (rawScore.Value / maxScore) * 10.0 : null;

            submissions[subCode] = new SubmissionEntity
            {
                SubmissionCode = subCode,
                ExamCode = examCode,
                StudentPseudoId = pseudoId,
                ClassCode = classCode,
                ExamVersionCode = versionCode,
                SubmittedAt = submittedAt,
                RawScore = rawScore,
                MaxScore = maxScore,
                Score10 = score10,
                Status = status,
                InvalidReason = reason,
                IsOfficial = isOfficial
            };
        }
    }

    private void ParseBaiLam(
        IXLWorksheet ws,
        Dictionary<string, SubmissionEntity> submissions,
        Dictionary<string, SubmissionAnswerEntity> answers,
        ExcelImportResult result)
    {
        var headers = ReadHeaders(ws);
        var colSubCode = FindCol(headers, "maluotlam", "mabai", "submission_code", "maluot");
        var colQCode = FindCol(headers, "macau", "macauhoi", "question_code");
        var colQVer = FindCol(headers, "phienbancau", "question_version", "vercau");
        var colExamVer = FindCol(headers, "maphienbande", "phienbande", "exam_version_code");
        var colOrder = FindCol(headers, "vitri", "cau", "thutu", "display_order");
        var colEarned = FindCol(headers, "diemdat", "diemcau", "earned_score", "diem");
        var colMax = FindCol(headers, "diemtoida", "max_score", "diemtoidaicau");
        var colBlank = FindCol(headers, "botrong", "is_blank", "chualam");

        if (colSubCode is null || colQCode is null || colEarned is null)
        {
            result.Errors.Add($"Tab '{ws.Name}' (dòng 1): Thiếu cột bắt buộc ('MaLuotLam'/'MaBai', 'MaCau', 'DiemDat'/'DiemCau'). Cách sửa: Kiểm tra lại tiêu đề dòng 1 của tab BaiLam.");
            return;
        }

        if (colMax is null)
            result.SourceLimitations.Add("Tab 'BaiLam' chưa có cột 'DiemToiDa': Hệ thống tạm suy diễn điểm tối đa của mỗi câu bằng điểm đạt cao nhất quan sát được (tối thiểu 1,0).");

        var lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;
        for (int r = 2; r <= lastRow; r++)
        {
            if (ws.Row(r).IsEmpty()) continue;

            var subCode = GetCellText(ws.Cell(r, colSubCode.Value));
            var qCode = GetCellText(ws.Cell(r, colQCode.Value));

            if (string.IsNullOrWhiteSpace(subCode) || string.IsNullOrWhiteSpace(qCode))
            {
                result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Thiếu Mã lượt làm hoặc Mã câu hỏi.");
                continue;
            }

            if (!submissions.TryGetValue(subCode, out var submission))
            {
                result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Mã lượt làm '{subCode}' không tồn tại trong tab 'KetQua'. Cách sửa: Đối chiếu lại mã lượt làm giữa KetQua và BaiLam.");
                continue;
            }

            if (!TryParseDouble(ws.Cell(r, colEarned.Value), out var earned) || earned < 0)
            {
                result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Điểm đạt '{GetCellText(ws.Cell(r, colEarned.Value))}' không hợp lệ.");
                continue;
            }

            double maxQ = 1.0;
            if (colMax.HasValue && !ws.Cell(r, colMax.Value).IsEmpty())
            {
                if (!TryParseDouble(ws.Cell(r, colMax.Value), out maxQ) || maxQ <= 0)
                {
                    result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Điểm tối đa của câu '{GetCellText(ws.Cell(r, colMax.Value))}' phải lớn hơn 0.");
                    continue;
                }
            }

            if (earned > maxQ + 0.001)
            {
                result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Điểm đạt ({earned}) lớn hơn điểm tối đa ({maxQ}) của câu '{qCode}'.");
                continue;
            }

            var qVer = colQVer.HasValue ? GetCellText(ws.Cell(r, colQVer.Value)) : "v1";
            if (string.IsNullOrWhiteSpace(qVer)) qVer = "v1";

            var examVer = colExamVer.HasValue ? GetCellText(ws.Cell(r, colExamVer.Value)) : submission.ExamVersionCode;
            if (string.IsNullOrWhiteSpace(examVer)) examVer = submission.ExamVersionCode;

            int order = 0;
            if (colOrder.HasValue && TryParseDouble(ws.Cell(r, colOrder.Value), out var ordD))
                order = (int)Math.Round(ordD);

            bool isBlank = false;
            if (colBlank.HasValue && !ws.Cell(r, colBlank.Value).IsEmpty())
            {
                var bText = NormalizeHeader(GetCellText(ws.Cell(r, colBlank.Value)));
                isBlank = bText is "1" or "true" or "co" or "yes" or "botrong";
            }

            var isBinary = Math.Abs(earned) < 1e-9 || Math.Abs(earned - maxQ) < 1e-9;

            var key = $"{subCode}|{qCode}|{qVer}";
            answers[key] = new SubmissionAnswerEntity
            {
                SubmissionCode = subCode,
                QuestionCode = qCode,
                QuestionVersion = qVer,
                ExamVersionCode = examVer,
                DisplayOrder = order,
                EarnedScore = earned,
                MaxScore = maxQ,
                IsBlank = isBlank,
                IsBinary = isBinary
            };
        }
    }

    private static IXLWorksheet? FindWorksheet(XLWorkbook wb, params string[] candidates)
    {
        var normalizedCandidates = candidates.Select(NormalizeHeader).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return wb.Worksheets.FirstOrDefault(ws => normalizedCandidates.Contains(NormalizeHeader(ws.Name)));
    }

    private static Dictionary<string, int> ReadHeaders(IXLWorksheet ws)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var lastCol = ws.Row(1).LastCellUsed()?.Address.ColumnNumber ?? 0;
        for (int c = 1; c <= lastCol; c++)
        {
            var norm = NormalizeHeader(ws.Cell(1, c).GetFormattedString());
            if (!string.IsNullOrEmpty(norm) && !map.ContainsKey(norm))
                map[norm] = c;
        }
        return map;
    }

    private static int? FindCol(Dictionary<string, int> headers, params string[] names)
    {
        foreach (var n in names)
        {
            var key = NormalizeHeader(n);
            if (headers.TryGetValue(key, out var col))
                return col;
        }
        return null;
    }

    private static string GetCellText(IXLCell cell)
    {
        if (cell.IsEmpty()) return "";
        return cell.GetFormattedString().Trim();
    }

    private static bool TryParseDouble(IXLCell cell, out double value)
    {
        if (cell.DataType == XLDataType.Number)
        {
            value = cell.GetDouble();
            return true;
        }
        var text = cell.GetFormattedString().Trim().Replace(',', '.');
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseDateTime(IXLCell cell, out DateTime value)
    {
        if (cell.DataType == XLDataType.DateTime)
        {
            value = cell.GetDateTime();
            return true;
        }
        var text = cell.GetFormattedString().Trim();
        string[] formats =
        {
            "yyyy-MM-dd", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss",
            "dd/MM/yyyy", "dd/MM/yyyy HH:mm", "dd/MM/yyyy HH:mm:ss",
            "d/M/yyyy", "d/M/yyyy H:mm", "M/d/yyyy", "M/d/yyyy H:mm"
        };
        if (DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out value))
            return true;
        return DateTime.TryParse(text, CultureInfo.GetCultureInfo("vi-VN"), DateTimeStyles.None, out value)
            || DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    }

    private static string NormalizeHeader(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "";
        var decomposed = input.Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            if (ch == 'đ') { sb.Append('d'); continue; }
            if (ch == 'Đ') { sb.Append('d'); continue; }
            if (char.IsLetterOrDigit(ch))
                sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }
}
