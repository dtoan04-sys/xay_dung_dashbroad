using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using ExamAnalyticsDashboard.Data;
using ExamAnalyticsDashboard.Models;
using Microsoft.EntityFrameworkCore;

namespace ExamAnalyticsDashboard.Services;

public class ExcelImportService
{
    private readonly AppDbContext _db;
    private readonly PseudonymizerService _pseudonymizer;

    private const string HmacKeyFingerprintMetadataKey = "hmac_key_fingerprint";

    private static readonly Regex RxQuestionHeader = new(@"^Câu\s+(\d+)\.\s*(.*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex RxCognitiveTag = new(@"^\[([A-Za-z0-9]+)\]\s*(.*)$", RegexOptions.Compiled);
    private static readonly Regex RxMcOption = new(@"^(\*)?([A-D])\.\s*(.*)$", RegexOptions.Compiled);
    private static readonly Regex RxTfOption = new(@"^(\*)?([a-d])\)\s*(.*)$", RegexOptions.Compiled);
    private static readonly Regex RxTfAnswerPair = new(@"([a-dA-D])\)\s*(Đúng|Sai|Dung|True|False|Đ|S)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex RxTfLine = new(@"^([a-dA-D])\)\s*(.*)$", RegexOptions.Compiled);
    private static readonly Regex RxWhitespace = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex RxOptionLabelPrefix = new(@"^(?:\*)?(?:[A-Da-d])[\.\)]\s+(?=\S)", RegexOptions.Compiled);
    private static readonly Regex RxMcOptionLabelPrefix = new(@"^(?:\*)?[A-D]\.\s+(?=\S)", RegexOptions.Compiled);

    private static readonly HashSet<string> AllowedSessionStateKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "q", "ans", "idx", "step", "time", "left", "savedAt", "mode"
    };

    private static readonly HashSet<string> BlockedPiiJsonKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "name", "hoten", "fullname", "student", "studentname", "studentcode",
        "mahs", "mahocsinh", "code", "email", "lop", "classcode", "class",
        "phone", "sdt", "dob", "ngaysinh", "cccd", "cmnd"
    };

    private sealed record ExamScoringConfig(double McPts, double TfPts, double ShortPts);

    private sealed class ParsedBankQuestion
    {
        public BankQuestionEntity Question { get; init; } = null!;
        public List<BankQuestionItemEntity> Items { get; init; } = new();
    }

    public ExcelImportService(AppDbContext db, PseudonymizerService pseudonymizer)
    {
        _db = db;
        _pseudonymizer = pseudonymizer;
    }

    public async Task<ExcelImportResult> ImportWorkbookAsync(Stream excelStream, string fileName, bool replaceExisting = false)
    {
        var result = new ExcelImportResult { FileName = Path.GetFileName(fileName) };

        // Kiểm tra bảo vệ dấu vân tay khóa HMAC trước khi nhập tăng dần (không thay thế toàn bộ)
        if (!replaceExisting)
        {
            var keyGuardError = await ValidateHmacKeyForIncrementalImportAsync();
            if (keyGuardError is not null)
            {
                result.Success = false;
                result.Message = keyGuardError.Value.Summary;
                result.Errors.Add(keyGuardError.Value.Detail);
                return result;
            }
        }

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
            // Core sheets (required)
            var wsLop = FindWorksheet(workbook, "DanhSachLop", "Danh sach lop", "Classes");
            var wsBai = FindWorksheet(workbook, "DanhSachBai", "Danh sach bai", "Exams");
            var wsKetQua = FindWorksheet(workbook, "KetQua", "Ket qua", "Submissions");

            // Optional / Bộ trắc nghiệm 1.12.0 sheets
            var wsBaiLam = FindWorksheet(workbook, "BaiLam", "Bai lam", "Answers");
            var wsGiaoBai = FindWorksheet(workbook, "DanhSachGiaoBai", "Danh sach giao bai", "Assignments");
            var wsNganHang = FindWorksheet(workbook, "NganHangCauHoi", "Ngan hang cau hoi", "QuestionBanks");
            var wsDacTa = FindWorksheet(workbook, "DacTa", "Dac ta", "Specifications");
            var wsMaTran = FindWorksheet(workbook, "MaTran", "Ma tran", "ExamMatrices");
            var wsBaiDangLam = FindWorksheet(workbook, "BaiDangLam", "Bai dang lam", "InProgressSessions");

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

            // Nếu giáo viên chọn thay thế toàn bộ dữ liệu cũ trong khi hmac.key cũ không đọc được,
            // tạo mới và lưu khóa DPAPI hợp lệ TRƯỚC khi giả danh hóa dữ liệu mới.
            if (replaceExisting && _pseudonymizer.IsKeyUnreadable)
            {
                _pseudonymizer.RegenerateAndSaveKey();
            }

            if (wsBaiLam is null)
                result.SourceLimitations.Add("Workbook chưa có tab 'BaiLam': Chức năng Phân tích câu hỏi (độ khó, độ phân biệt Pearson) sẽ chưa có dữ liệu cho đợt nhập này.");
            if (wsGiaoBai is null)
                result.SourceLimitations.Add("Workbook chưa có tab 'DanhSachGiaoBai': Mẫu số 'Chưa nộp' đang dùng danh sách học sinh trong 'DanhSachLop' của lớp được giao bài.");

            var questionBanksToUpsert = new Dictionary<string, QuestionBankEntity>(StringComparer.OrdinalIgnoreCase);
            var parsedBankQuestionsByBank = new Dictionary<string, List<ParsedBankQuestion>>(StringComparer.OrdinalIgnoreCase);
            var specificationsToInsert = new List<SpecificationEntity>();
            var matricesToUpsert = new Dictionary<string, ExamMatrixEntity>(StringComparer.OrdinalIgnoreCase);
            var classesToUpsert = new Dictionary<string, ClassEntity>(StringComparer.OrdinalIgnoreCase);
            var studentsToUpsert = new Dictionary<string, StudentEntity>(StringComparer.OrdinalIgnoreCase);
            var examsToUpsert = new Dictionary<string, ExamEntity>(StringComparer.OrdinalIgnoreCase);
            var examClassesToUpsert = new Dictionary<string, ExamClassEntity>(StringComparer.OrdinalIgnoreCase);
            var assignmentsToUpsert = new Dictionary<string, ExamAssignmentEntity>(StringComparer.OrdinalIgnoreCase);
            var sessionsToUpsert = new Dictionary<string, InProgressSessionEntity>(StringComparer.OrdinalIgnoreCase);
            var submissionsToUpsert = new Dictionary<string, SubmissionEntity>(StringComparer.OrdinalIgnoreCase);
            var answersToUpsert = new Dictionary<string, SubmissionAnswerEntity>(StringComparer.OrdinalIgnoreCase);
            var answerItemsByAnswerKey = new Dictionary<string, List<SubmissionAnswerItemEntity>>(StringComparer.OrdinalIgnoreCase);

            // Auxiliary maps for cross-sheet enrichment
            var examScoringMap = new Dictionary<string, ExamScoringConfig>(StringComparer.OrdinalIgnoreCase);
            var sessionQuestionIndices = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);

            // 1. Parse NganHangCauHoi + hidden NH_<MaNH> sheets
            if (wsNganHang is not null)
                ParseNganHangCauHoi(wsNganHang, questionBanksToUpsert, result);

            ParseHiddenQuestionBankSheets(workbook, questionBanksToUpsert, parsedBankQuestionsByBank);

            // 2. Parse DacTa (nếu có)
            if (wsDacTa is not null)
                ParseDacTa(wsDacTa, questionBanksToUpsert, specificationsToInsert);

            // 3. Parse MaTran (nếu có)
            if (wsMaTran is not null)
                ParseMaTran(wsMaTran, questionBanksToUpsert, matricesToUpsert);

            // 4. Parse DanhSachLop (PRIVACY: pseudonymize Mã học sinh; ignore Họ và tên, Ngày sinh, plaintext Mã cá nhân)
            ParseDanhSachLop(wsLop!, classesToUpsert, studentsToUpsert, result);

            // 5. Parse DanhSachBai
            ParseDanhSachBai(wsBai!, questionBanksToUpsert, classesToUpsert, examsToUpsert, examClassesToUpsert, examScoringMap, result);

            // 6. Parse DanhSachGiaoBai (nếu có)
            if (wsGiaoBai is not null)
                ParseDanhSachGiaoBai(wsGiaoBai, examsToUpsert, assignmentsToUpsert, result);

            // 7. Parse BaiDangLam (nếu có; ẩn danh Mã HS và ánh xạ mảng q -> bank_question_index cho BaiLam)
            if (wsBaiDangLam is not null)
                ParseBaiDangLam(wsBaiDangLam, classesToUpsert, sessionsToUpsert, sessionQuestionIndices);

            // 8. Parse KetQua (PRIVACY: pseudonymize Mã HS; ignore Họ và tên)
            ParseKetQua(wsKetQua!, examsToUpsert, classesToUpsert, studentsToUpsert, submissionsToUpsert, result);

            // 9. Parse BaiLam (nếu có) + sub-items cho câu Đúng / Sai
            if (wsBaiLam is not null)
                ParseBaiLam(wsBaiLam, examsToUpsert, examScoringMap, sessionQuestionIndices, submissionsToUpsert, answersToUpsert, answerItemsByAnswerKey, result);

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

            // 10. Ghi nguyên tử trong 1 transaction SQLite
            await using var tx = await _db.Database.BeginTransactionAsync();
            var originalAutoDetect = _db.ChangeTracker.AutoDetectChangesEnabled;
            try
            {
                if (replaceExisting)
                {
                    await _db.SubmissionAnswerItems.ExecuteDeleteAsync();
                    await _db.SubmissionAnswers.ExecuteDeleteAsync();
                    await _db.Submissions.ExecuteDeleteAsync();
                    await _db.ExamAssignments.ExecuteDeleteAsync();
                    await _db.ExamClasses.ExecuteDeleteAsync();
                    await _db.InProgressSessions.ExecuteDeleteAsync();
                    await _db.ExamMatrices.ExecuteDeleteAsync();
                    await _db.Specifications.ExecuteDeleteAsync();
                    await _db.BankQuestionItems.ExecuteDeleteAsync();
                    await _db.BankQuestions.ExecuteDeleteAsync();
                    await _db.Exams.ExecuteDeleteAsync();
                    await _db.Students.ExecuteDeleteAsync();
                    await _db.Classes.ExecuteDeleteAsync();
                    await _db.QuestionBanks.ExecuteDeleteAsync();
                    _db.ChangeTracker.Clear();
                }
                else
                {
                    // Kiểm tra lại dấu vân tay khóa HMAC bên trong transaction trước khi ghi
                    var txKeyGuardError = await ValidateHmacKeyForIncrementalImportAsync();
                    if (txKeyGuardError is not null)
                    {
                        await tx.RollbackAsync();
                        result.Success = false;
                        result.Message = txKeyGuardError.Value.Summary;
                        result.Errors.Add(txKeyGuardError.Value.Detail);
                        return result;
                    }
                }

                if (!replaceExisting && submissionsToUpsert.Count > 0)
                {
                    // Kiểm tra xung đột lượt nộp chính thức với CSDL hiện có trước khi ghi (chống trùng lặp khi nhập tăng dần)
                    var incomingOfficials = submissionsToUpsert.Values
                        .Where(s => s.IsOfficial)
                        .ToList();

                    if (incomingOfficials.Count > 0)
                    {
                        var incomingExamCodes = incomingOfficials
                            .Select(s => s.ExamCode)
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToList();

                        var existingOfficials = await _db.Submissions
                            .AsNoTracking()
                            .Where(s => s.IsOfficial && incomingExamCodes.Contains(s.ExamCode))
                            .Select(s => new { s.ExamCode, s.StudentPseudoId, s.SubmissionCode })
                            .ToListAsync();

                        var existingOfficialMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                        foreach (var ex in existingOfficials)
                        {
                            var key = $"{ex.ExamCode}|{ex.StudentPseudoId}";
                            if (!existingOfficialMap.TryGetValue(key, out var list))
                            {
                                list = new List<string>();
                                existingOfficialMap[key] = list;
                            }
                            list.Add(ex.SubmissionCode);
                        }

                        foreach (var sub in incomingOfficials)
                        {
                            var key = $"{sub.ExamCode}|{sub.StudentPseudoId}";
                            if (!existingOfficialMap.TryGetValue(key, out var existingCodes))
                                continue;

                            var conflictingCodes = existingCodes
                                .Where(code => !string.Equals(code, sub.SubmissionCode, StringComparison.OrdinalIgnoreCase))
                                .ToList();

                            if (conflictingCodes.Count > 0)
                            {
                                var existingDesc = string.Join(", ", conflictingCodes);
                                result.Errors.Add(
                                    $"Trùng lượt nộp chính thức giữa file nhập và CSDL hiện có: Đề '{sub.ExamCode}', học sinh '{sub.StudentPseudoId}' đã có lượt chính thức '{existingDesc}' trong hệ thống nhưng file mới có lượt chính thức khác '{sub.SubmissionCode}'. Cách sửa: Tích chọn 'Thay thế dữ liệu cũ' khi nhập lại, hoặc xử lý trùng lặp trong file Excel (đặt cột LuotChinhThuc = 0 cho lượt làm lại).");
                            }
                        }

                        if (result.Errors.Count > 0)
                        {
                            await tx.RollbackAsync();
                            result.Success = false;
                            result.Message = $"Phát hiện {result.Errors.Count} xung đột lượt nộp chính thức với dữ liệu hiện có. Đã hủy toàn bộ đợt nhập để bảo toàn dữ liệu.";
                            return result;
                        }
                    }
                }

                // 10a. QuestionBanks
                foreach (var bank in questionBanksToUpsert.Values)
                {
                    var existing = await _db.QuestionBanks.FindAsync(bank.BankCode);
                    if (existing is null)
                    {
                        _db.QuestionBanks.Add(bank);
                    }
                    else
                    {
                        existing.FileName = bank.FileName;
                        existing.Subject = bank.Subject;
                        existing.Grade = bank.Grade;
                        existing.QuestionCount = bank.QuestionCount;
                        existing.ImportedAtText = bank.ImportedAtText;
                        existing.DataSheetName = bank.DataSheetName;
                        existing.PendingImages = bank.PendingImages;
                    }
                    result.QuestionBanksUpserted++;
                }

                if (questionBanksToUpsert.Count > 0)
                    await _db.SaveChangesAsync();

                // 10b. BankQuestions & BankQuestionItems (batch insert với AutoDetectChangesEnabled = false)
                if (parsedBankQuestionsByBank.Count > 0)
                {
                    var bankCodes = parsedBankQuestionsByBank.Keys.ToList();
                    var existingQIds = await _db.BankQuestions
                        .Where(q => bankCodes.Contains(q.BankCode))
                        .Select(q => q.Id)
                        .ToListAsync();

                    if (existingQIds.Count > 0)
                    {
                        await _db.BankQuestionItems
                            .Where(i => existingQIds.Contains(i.BankQuestionId))
                            .ExecuteDeleteAsync();
                        await _db.BankQuestions
                            .Where(q => bankCodes.Contains(q.BankCode))
                            .ExecuteDeleteAsync();
                    }

                    var allParsedQuestions = parsedBankQuestionsByBank.Values.SelectMany(list => list).ToList();
                    if (allParsedQuestions.Count > 0)
                    {
                        _db.ChangeTracker.AutoDetectChangesEnabled = false;
                        _db.BankQuestions.AddRange(allParsedQuestions.Select(p => p.Question));
                        await _db.SaveChangesAsync();
                        result.BankQuestionsUpserted = allParsedQuestions.Count;

                        var allBankItems = new List<BankQuestionItemEntity>(allParsedQuestions.Count * 4);
                        foreach (var pq in allParsedQuestions)
                        {
                            foreach (var item in pq.Items)
                            {
                                item.BankQuestionId = pq.Question.Id;
                                allBankItems.Add(item);
                            }
                        }

                        if (allBankItems.Count > 0)
                        {
                            _db.BankQuestionItems.AddRange(allBankItems);
                            await _db.SaveChangesAsync();
                            result.BankQuestionItemsUpserted = allBankItems.Count;
                        }

                        _db.ChangeTracker.AutoDetectChangesEnabled = originalAutoDetect;
                    }
                }

                // 10c. Specifications (DacTa)
                if (specificationsToInsert.Count > 0)
                {
                    var specBankCodes = specificationsToInsert.Select(s => s.BankCode).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    await _db.Specifications
                        .Where(s => specBankCodes.Contains(s.BankCode))
                        .ExecuteDeleteAsync();

                    _db.Specifications.AddRange(specificationsToInsert);
                    result.SpecificationsUpserted = specificationsToInsert.Count;
                }

                // 10d. ExamMatrices (MaTran)
                if (matricesToUpsert.Count > 0)
                {
                    var existingBankCodes = await _db.QuestionBanks
                        .Select(b => b.BankCode)
                        .ToHashSetAsync(StringComparer.OrdinalIgnoreCase);

                    var existingMatrices = await _db.ExamMatrices
                        .ToDictionaryAsync(m => m.MatrixName, StringComparer.OrdinalIgnoreCase);

                    foreach (var mat in matricesToUpsert.Values)
                    {
                        if (!string.IsNullOrWhiteSpace(mat.BankCode) && !existingBankCodes.Contains(mat.BankCode))
                            mat.BankCode = null;

                        if (existingMatrices.TryGetValue(mat.MatrixName, out var existing))
                        {
                            existing.BankCode = mat.BankCode;
                            existing.BankName = mat.BankName;
                            existing.SavedAtText = mat.SavedAtText;
                            existing.MatrixJson = mat.MatrixJson;
                        }
                        else
                        {
                            _db.ExamMatrices.Add(mat);
                        }
                        result.ExamMatricesUpserted++;
                    }
                }

                // 10e. Classes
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

                // 10f. Students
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
                        existing.StudentOrder = st.StudentOrder ?? existing.StudentOrder;
                        existing.HasPersonalCode = st.HasPersonalCode || existing.HasPersonalCode;
                    }
                    result.StudentsUpserted++;
                }

                // 10g. Exams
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
                        existing.Status = exam.Status;
                        existing.OpenedAt = exam.OpenedAt;
                        existing.ClosedAt = exam.ClosedAt;
                        existing.BankCode = exam.BankCode;
                        existing.BankName = exam.BankName;
                        existing.ConfigSummary = exam.ConfigSummary;
                        existing.ConfigJson = exam.ConfigJson;
                        existing.DurationMinutes = exam.DurationMinutes;
                        existing.TfScoringMode = exam.TfScoringMode;
                        existing.MaxAwayCount = exam.MaxAwayCount;
                        existing.SubmittedCountSheet = exam.SubmittedCountSheet;
                        existing.CreatedAtText = exam.CreatedAtText;
                    }
                    result.ExamsUpserted++;
                }

                // 10h. ExamClasses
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

                // 10i. ExamAssignments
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

                // 10j. InProgressSessions (BaiDangLam)
                foreach (var sess in sessionsToUpsert.Values)
                {
                    var existing = await _db.InProgressSessions.FindAsync(sess.SessionKey);
                    if (existing is null)
                    {
                        _db.InProgressSessions.Add(sess);
                    }
                    else
                    {
                        existing.ExamCode = sess.ExamCode;
                        existing.StudentPseudoId = sess.StudentPseudoId;
                        existing.ClassCode = sess.ClassCode;
                        existing.StartedAt = sess.StartedAt;
                        existing.LastSavedAt = sess.LastSavedAt;
                        existing.Status = sess.Status;
                        existing.ElapsedMs = sess.ElapsedMs;
                        existing.DurationMinutes = sess.DurationMinutes;
                        existing.AnsweredCount = sess.AnsweredCount;
                        existing.TotalQuestions = sess.TotalQuestions;
                        existing.SubmissionCode = sess.SubmissionCode;
                        existing.AllowResume = sess.AllowResume;
                        existing.AllowUntil = sess.AllowUntil;
                        existing.ExtraMinutes = sess.ExtraMinutes;
                        existing.RawStateJson = sess.RawStateJson;
                    }
                    result.InProgressSessionsUpserted++;
                }

                // 10k. Submissions (KetQua)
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
                        existing.TotalQuestions = sub.TotalQuestions;
                        existing.CorrectCount = sub.CorrectCount;
                        existing.WrongOrPartialCount = sub.WrongOrPartialCount;
                        existing.BlankCount = sub.BlankCount;
                        existing.NbSummary = sub.NbSummary;
                        existing.ThSummary = sub.ThSummary;
                        existing.VdSummary = sub.VdSummary;
                        existing.VdcSummary = sub.VdcSummary;
                        existing.DurationMinutes = sub.DurationMinutes;
                        existing.ElapsedText = sub.ElapsedText;
                        existing.AutoSubmitted = sub.AutoSubmitted;
                        existing.TopicsSummary = sub.TopicsSummary;
                        existing.EvaluationMode = sub.EvaluationMode;
                        existing.BankName = sub.BankName;
                        existing.Subject = sub.Subject;
                        existing.Grade = sub.Grade;
                        existing.ExamName = sub.ExamName;
                    }
                    result.SubmissionsUpserted++;
                    if (sub.Status is SubmissionStatuses.Locked or SubmissionStatuses.Invalid)
                        result.LockedOrInvalidCount++;
                    else if (sub.Status == SubmissionStatuses.Unknown)
                        result.UnknownStatusCount++;
                }

                // 10l. SubmissionAnswers (BaiLam) & SubmissionAnswerItems
                if (answersToUpsert.Count > 0)
                {
                    var subCodes = answersToUpsert.Values.Select(a => a.SubmissionCode).Distinct().ToList();
                    var existingAnswers = await _db.SubmissionAnswers
                        .Where(a => subCodes.Contains(a.SubmissionCode))
                        .ToDictionaryAsync(a => $"{a.SubmissionCode}|{a.QuestionCode}|{a.QuestionVersion}", StringComparer.OrdinalIgnoreCase);

                    var trackedAnswersByKey = new Dictionary<string, SubmissionAnswerEntity>(StringComparer.OrdinalIgnoreCase);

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
                            existing.QuestionType = kv.Value.QuestionType;
                            existing.CognitiveLevel = kv.Value.CognitiveLevel;
                            existing.Topic = kv.Value.Topic;
                            existing.QuestionContent = kv.Value.QuestionContent;
                            existing.OptionsText = kv.Value.OptionsText;
                            existing.CorrectAnswer = kv.Value.CorrectAnswer;
                            existing.StudentChoice = kv.Value.StudentChoice;
                            existing.BankQuestionIndex = kv.Value.BankQuestionIndex;
                            trackedAnswersByKey[kv.Key] = existing;
                        }
                        else
                        {
                            _db.SubmissionAnswers.Add(kv.Value);
                            trackedAnswersByKey[kv.Key] = kv.Value;
                        }
                        result.AnswersUpserted++;
                    }

                    // Lưu SubmissionAnswers trước để có Id cho SubmissionAnswerItems
                    await _db.SaveChangesAsync();

                    if (answerItemsByAnswerKey.Count > 0)
                    {
                        var answerIdsWithItems = answerItemsByAnswerKey.Keys
                            .Where(k => trackedAnswersByKey.ContainsKey(k))
                            .Select(k => trackedAnswersByKey[k].Id)
                            .Distinct()
                            .ToList();

                        if (answerIdsWithItems.Count > 0)
                        {
                            await _db.SubmissionAnswerItems
                                .Where(i => answerIdsWithItems.Contains(i.SubmissionAnswerId))
                                .ExecuteDeleteAsync();
                        }

                        var itemsToAdd = new List<SubmissionAnswerItemEntity>();
                        foreach (var kv in answerItemsByAnswerKey)
                        {
                            if (!trackedAnswersByKey.TryGetValue(kv.Key, out var ans))
                                continue;

                            foreach (var item in kv.Value)
                            {
                                item.SubmissionAnswerId = ans.Id;
                                itemsToAdd.Add(item);
                            }
                        }

                        if (itemsToAdd.Count > 0)
                        {
                            _db.SubmissionAnswerItems.AddRange(itemsToAdd);
                            result.AnswerItemsUpserted = itemsToAdd.Count;
                        }
                    }
                }

                // 10m. ImportBatch log
                _db.ImportBatches.Add(new ImportBatchEntity
                {
                    FileName = result.FileName,
                    ImportedAt = DateTime.Now,
                    ClassesCount = result.ClassesUpserted,
                    StudentsCount = result.StudentsUpserted,
                    ExamsCount = result.ExamsUpserted,
                    SubmissionsCount = result.SubmissionsUpserted,
                    AnswersCount = result.AnswersUpserted,
                    BanksImported = result.QuestionBanksUpserted,
                    BankQuestionsImported = result.BankQuestionsUpserted,
                    SpecsImported = result.SpecificationsUpserted,
                    MatricesImported = result.ExamMatricesUpserted,
                    SessionsImported = result.InProgressSessionsUpserted,
                    SourceLimitations = result.SourceLimitations.Count > 0
                        ? string.Join(" | ", result.SourceLimitations)
                        : null
                });

                // 10n. Lưu/cập nhật dấu vân tay khóa HMAC vào app_metadata
                if (!string.IsNullOrWhiteSpace(_pseudonymizer.KeyFingerprint))
                {
                    var existingMeta = await _db.AppMetadata.FindAsync(HmacKeyFingerprintMetadataKey);
                    if (existingMeta is null)
                    {
                        _db.AppMetadata.Add(new AppMetadataEntity
                        {
                            Key = HmacKeyFingerprintMetadataKey,
                            Value = _pseudonymizer.KeyFingerprint
                        });
                    }
                    else
                    {
                        existingMeta.Value = _pseudonymizer.KeyFingerprint;
                    }
                }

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
                result.Errors.Add(ex.InnerException?.Message ?? ex.Message);
                return result;
            }
            finally
            {
                _db.ChangeTracker.AutoDetectChangesEnabled = originalAutoDetect;
            }
        }
    }

    // =========================================================================
    // 1. NganHangCauHoi -> question_banks
    // =========================================================================

    private static void ParseNganHangCauHoi(
        IXLWorksheet ws,
        Dictionary<string, QuestionBankEntity> banks,
        ExcelImportResult result)
    {
        var headers = ReadHeaders(ws);
        var colBankCode = FindCol(headers, "manh", "bank_code", "manganhang");
        var colFileName = FindCol(headers, "tenfile", "file_name", "tennganhang");
        var colSubject = FindCol(headers, "mon", "monhoc", "subject");
        var colGrade = FindCol(headers, "khoi", "grade", "lopkhoi");
        var colCount = FindCol(headers, "socau", "question_count");
        var colImportedAt = FindCol(headers, "ngaynap", "imported_at", "ngaytao");
        var colSheetName = FindCol(headers, "trangdulieu", "data_sheet_name", "sheet");
        var colPendingImages = FindCol(headers, "hinhchove", "pending_images");

        if (colBankCode is null)
        {
            result.Warnings.Add($"Tab '{ws.Name}' thiếu cột 'Mã NH', bỏ qua đọc danh mục ngân hàng.");
            return;
        }

        var lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;
        for (int r = 2; r <= lastRow; r++)
        {
            if (ws.Row(r).IsEmpty()) continue;

            var bankCode = GetCellText(ws.Cell(r, colBankCode.Value));
            if (string.IsNullOrWhiteSpace(bankCode)) continue;

            var fileName = colFileName.HasValue ? GetCellText(ws.Cell(r, colFileName.Value)) : bankCode;
            var subject = colSubject.HasValue ? GetCellText(ws.Cell(r, colSubject.Value)) : "";
            var grade = colGrade.HasValue ? GetCellText(ws.Cell(r, colGrade.Value)) : "";
            var qCount = colCount.HasValue && TryParseInt(ws.Cell(r, colCount.Value), out var c) ? c : 0;
            var importedAtText = colImportedAt.HasValue ? GetCellText(ws.Cell(r, colImportedAt.Value)) : null;
            var sheetName = colSheetName.HasValue ? GetCellText(ws.Cell(r, colSheetName.Value)) : $"NH_{bankCode}";
            if (string.IsNullOrWhiteSpace(sheetName)) sheetName = $"NH_{bankCode}";
            var pendingImages = colPendingImages.HasValue ? GetCellText(ws.Cell(r, colPendingImages.Value)) : null;
            if (string.IsNullOrWhiteSpace(pendingImages)) pendingImages = null;
            if (string.IsNullOrWhiteSpace(importedAtText)) importedAtText = null;

            banks[bankCode] = new QuestionBankEntity
            {
                BankCode = bankCode,
                FileName = fileName,
                Subject = subject,
                Grade = grade,
                QuestionCount = qCount,
                ImportedAtText = importedAtText,
                DataSheetName = sheetName,
                PendingImages = pendingImages
            };
        }
    }

    // =========================================================================
    // 2. Hidden NH_<MaNH> sheets -> bank_questions & bank_question_items
    // =========================================================================

    private static void ParseHiddenQuestionBankSheets(
        XLWorkbook workbook,
        Dictionary<string, QuestionBankEntity> banks,
        Dictionary<string, List<ParsedBankQuestion>> parsedByBank)
    {
        var processedSheets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // First parse sheets referenced by NganHangCauHoi
        foreach (var bank in banks.Values.ToList())
        {
            var ws = workbook.Worksheets.FirstOrDefault(w =>
                         w.Name.Equals(bank.DataSheetName, StringComparison.OrdinalIgnoreCase))
                     ?? workbook.Worksheets.FirstOrDefault(w =>
                         w.Name.Equals($"NH_{bank.BankCode}", StringComparison.OrdinalIgnoreCase));

            if (ws is null) continue;
            processedSheets.Add(ws.Name);

            var parsed = ParseQuestionBankSheet(ws, bank);
            parsedByBank[bank.BankCode] = parsed;
            if (bank.QuestionCount <= 0 && parsed.Count > 0)
                bank.QuestionCount = parsed.Count;
        }

        // Also discover any standalone NH_<MaNH> sheets not listed in NganHangCauHoi
        foreach (var ws in workbook.Worksheets)
        {
            if (processedSheets.Contains(ws.Name)) continue;
            if (!ws.Name.StartsWith("NH_", StringComparison.OrdinalIgnoreCase) || ws.Name.Length <= 3)
                continue;

            var bankCode = ws.Name[3..].Trim();
            if (string.IsNullOrWhiteSpace(bankCode)) continue;

            if (!banks.TryGetValue(bankCode, out var bank))
            {
                bank = new QuestionBankEntity
                {
                    BankCode = bankCode,
                    FileName = ws.Name,
                    DataSheetName = ws.Name
                };
                banks[bankCode] = bank;
            }

            var parsed = ParseQuestionBankSheet(ws, bank);
            parsedByBank[bankCode] = parsed;
            if (bank.QuestionCount <= 0 && parsed.Count > 0)
                bank.QuestionCount = parsed.Count;
        }
    }

    private static List<ParsedBankQuestion> ParseQuestionBankSheet(IXLWorksheet ws, QuestionBankEntity bank)
    {
        var list = new List<ParsedBankQuestion>();
        var lastRow = ws.LastRowUsed()?.RowNumber() ?? 0;
        if (lastRow == 0) return list;

        string currentTopic = "";
        string currentPartCode = "I";
        string currentQuestionType = "Nhiều lựa chọn";

        BankQuestionEntity? activeQuestion = null;
        var activeStem = new StringBuilder();
        var activeExplanation = new StringBuilder();
        var activeItems = new List<BankQuestionItemEntity>();
        var activeItemLabels = new Dictionary<string, BankQuestionItemEntity>(StringComparer.OrdinalIgnoreCase);
        BankQuestionItemEntity? lastItem = null;
        bool inExplanation = false;

        void FinalizeActive()
        {
            if (activeQuestion is null) return;

            activeQuestion.Stem = activeStem.ToString().Trim();
            activeQuestion.Explanation = activeExplanation.Length > 0
                ? activeExplanation.ToString().Trim()
                : null;

            if (activeItems.Count > 0)
            {
                activeQuestion.OptionsJson = JsonSerializer.Serialize(
                    activeItems.Select(i => new { label = i.ItemLabel, text = i.ItemText, isCorrect = i.IsCorrect }));

                if (string.Equals(activeQuestion.PartCode, "II", StringComparison.OrdinalIgnoreCase))
                {
                    activeQuestion.CorrectAnswer = string.Join("   ",
                        activeItems.Select(i => $"{i.ItemLabel}) {(i.IsCorrect ? "Đúng" : "Sai")}"));
                }
                else if (string.IsNullOrWhiteSpace(activeQuestion.CorrectAnswer))
                {
                    var correctItems = activeItems.Where(i => i.IsCorrect).ToList();
                    if (correctItems.Count > 0)
                    {
                        activeQuestion.CorrectAnswer = string.Join(", ",
                            correctItems.Select(i => $"{i.ItemLabel}. {i.ItemText}"));
                    }
                }
            }

            list.Add(new ParsedBankQuestion
            {
                Question = activeQuestion,
                Items = activeItems
            });

            activeQuestion = null;
            activeStem.Clear();
            activeExplanation.Clear();
            activeItems = new List<BankQuestionItemEntity>();
            activeItemLabels.Clear();
            lastItem = null;
            inExplanation = false;
        }

        for (int r = 1; r <= lastRow; r++)
        {
            var raw = ws.Cell(r, 1).GetFormattedString();
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var line = raw.Trim();

            // Header metadata before questions
            if (activeQuestion is null)
            {
                if (line.StartsWith("Môn:", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(bank.Subject))
                {
                    bank.Subject = line[4..].Trim();
                    continue;
                }
                if (line.StartsWith("Khối:", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(bank.Grade))
                {
                    bank.Grade = line[5..].Trim();
                    continue;
                }
            }

            // Topic header: "Chủ đề: ..."
            if (line.StartsWith("Chủ đề:", StringComparison.OrdinalIgnoreCase))
            {
                FinalizeActive();
                currentTopic = line[7..].Trim();
                continue;
            }

            // Part header: "PHẦN I." / "PHẦN II." / "PHẦN III."
            if (line.StartsWith("PHẦN ", StringComparison.OrdinalIgnoreCase))
            {
                FinalizeActive();
                var normPart = NormalizeHeader(line);
                if (normPart.StartsWith("phaniii"))
                {
                    currentPartCode = "III";
                    currentQuestionType = "Trả lời ngắn";
                }
                else if (normPart.StartsWith("phanii"))
                {
                    currentPartCode = "II";
                    currentQuestionType = "Đúng / Sai";
                }
                else
                {
                    currentPartCode = "I";
                    currentQuestionType = "Nhiều lựa chọn";
                }
                continue;
            }

            // New question: "Câu N. [NB|TH|VD|VDC] ..."
            var qMatch = RxQuestionHeader.Match(line);
            if (qMatch.Success)
            {
                FinalizeActive();

                int qNumber = int.TryParse(qMatch.Groups[1].Value, out var n) ? n : list.Count + 1;
                var remainder = qMatch.Groups[2].Value.Trim();
                string cogLevel = "";

                var cogMatch = RxCognitiveTag.Match(remainder);
                if (cogMatch.Success)
                {
                    cogLevel = cogMatch.Groups[1].Value.Trim().ToUpperInvariant();
                    remainder = cogMatch.Groups[2].Value.Trim();
                }

                activeQuestion = new BankQuestionEntity
                {
                    BankCode = bank.BankCode,
                    QuestionIndex = list.Count, // 0-based index matching BaiDangLam.q
                    QuestionNumber = qNumber,
                    Topic = currentTopic,
                    PartCode = currentPartCode,
                    QuestionType = currentQuestionType,
                    CognitiveLevel = cogLevel
                };
                activeStem.Append(remainder);
                continue;
            }

            if (activeQuestion is null)
                continue;

            // Explanation: "Lời giải: ..."
            if (line.StartsWith("Lời giải:", StringComparison.OrdinalIgnoreCase))
            {
                inExplanation = true;
                var expText = line[9..].Trim();
                if (activeExplanation.Length > 0) activeExplanation.Append('\n');
                activeExplanation.Append(expText);
                continue;
            }

            if (inExplanation)
            {
                if (activeExplanation.Length > 0) activeExplanation.Append('\n');
                activeExplanation.Append(line);
                continue;
            }

            // Short-answer key for PHẦN III
            if (currentPartCode == "III" &&
                (line.StartsWith("Đáp án:", StringComparison.OrdinalIgnoreCase) ||
                 line.StartsWith("Key:", StringComparison.OrdinalIgnoreCase)))
            {
                var colonIdx = line.IndexOf(':');
                activeQuestion.CorrectAnswer = line[(colonIdx + 1)..].Trim();
                continue;
            }

            // MC option: A./B./C./D. with optional leading '*'
            if (currentPartCode == "I")
            {
                var mcMatch = RxMcOption.Match(line);
                if (mcMatch.Success)
                {
                    bool isCorrect = mcMatch.Groups[1].Value == "*";
                    string label = mcMatch.Groups[2].Value.ToUpperInvariant();
                    string text = mcMatch.Groups[3].Value.Trim();

                    if (activeItemLabels.TryGetValue(label, out var existingItem))
                    {
                        existingItem.ItemText = text;
                        existingItem.IsCorrect = isCorrect;
                        lastItem = existingItem;
                    }
                    else
                    {
                        var item = new BankQuestionItemEntity
                        {
                            ItemLabel = label,
                            ItemText = text,
                            IsCorrect = isCorrect
                        };
                        activeItems.Add(item);
                        activeItemLabels[label] = item;
                        lastItem = item;
                    }
                    continue;
                }
            }

            // TF sub-item: a)/b)/c)/d) with optional leading '*'
            if (currentPartCode == "II")
            {
                var tfMatch = RxTfOption.Match(line);
                if (tfMatch.Success)
                {
                    bool isCorrect = tfMatch.Groups[1].Value == "*";
                    string label = tfMatch.Groups[2].Value.ToLowerInvariant();
                    string text = tfMatch.Groups[3].Value.Trim();

                    if (activeItemLabels.TryGetValue(label, out var existingItem))
                    {
                        existingItem.ItemText = text;
                        existingItem.IsCorrect = isCorrect;
                        lastItem = existingItem;
                    }
                    else
                    {
                        var item = new BankQuestionItemEntity
                        {
                            ItemLabel = label,
                            ItemText = text,
                            IsCorrect = isCorrect
                        };
                        activeItems.Add(item);
                        activeItemLabels[label] = item;
                        lastItem = item;
                    }
                    continue;
                }
            }

            // Continuation line: belongs to last option if we've started options, otherwise to Stem
            if (lastItem is not null)
            {
                lastItem.ItemText = string.IsNullOrEmpty(lastItem.ItemText)
                    ? line
                    : $"{lastItem.ItemText}\n{line}";
            }
            else
            {
                if (activeStem.Length > 0) activeStem.Append('\n');
                activeStem.Append(line);
            }
        }

        FinalizeActive();
        return list;
    }

    // =========================================================================
    // 3. DacTa -> specifications
    // =========================================================================

    private static void ParseDacTa(
        IXLWorksheet ws,
        Dictionary<string, QuestionBankEntity> banks,
        List<SpecificationEntity> specs)
    {
        var headers = ReadHeaders(ws);
        var colBankCode = FindCol(headers, "manh", "bank_code");
        var colTopic = FindCol(headers, "chudenoidung", "chude", "topic");
        var colChapter = FindCol(headers, "chuong", "chapter");
        var colReqNb = FindCol(headers, "yeucaucandatbiet", "req_nb", "biet");
        var colReqTh = FindCol(headers, "yeucaucandathieu", "req_th", "hieu");
        var colReqVd = FindCol(headers, "yeucaucandatvandung", "req_vd", "vandung");
        var colComp = FindCol(headers, "nangluc", "competency");

        if (colBankCode is null || colTopic is null)
            return;

        var lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;
        for (int r = 2; r <= lastRow; r++)
        {
            if (ws.Row(r).IsEmpty()) continue;

            var bankCode = GetCellText(ws.Cell(r, colBankCode.Value));
            var topic = GetCellText(ws.Cell(r, colTopic.Value));
            if (string.IsNullOrWhiteSpace(bankCode) || string.IsNullOrWhiteSpace(topic))
                continue;

            // Ensure FK target exists in question_banks
            if (!banks.ContainsKey(bankCode))
            {
                banks[bankCode] = new QuestionBankEntity
                {
                    BankCode = bankCode,
                    FileName = bankCode,
                    DataSheetName = $"NH_{bankCode}"
                };
            }

            specs.Add(new SpecificationEntity
            {
                BankCode = bankCode,
                Topic = topic,
                Chapter = NullIfWhiteSpace(colChapter.HasValue ? GetCellText(ws.Cell(r, colChapter.Value)) : null),
                ReqNb = NullIfWhiteSpace(colReqNb.HasValue ? GetCellText(ws.Cell(r, colReqNb.Value)) : null),
                ReqTh = NullIfWhiteSpace(colReqTh.HasValue ? GetCellText(ws.Cell(r, colReqTh.Value)) : null),
                ReqVd = NullIfWhiteSpace(colReqVd.HasValue ? GetCellText(ws.Cell(r, colReqVd.Value)) : null),
                Competency = NullIfWhiteSpace(colComp.HasValue ? GetCellText(ws.Cell(r, colComp.Value)) : null)
            });
        }
    }

    // =========================================================================
    // 4. MaTran -> exam_matrices
    // =========================================================================

    private static void ParseMaTran(
        IXLWorksheet ws,
        Dictionary<string, QuestionBankEntity> banks,
        Dictionary<string, ExamMatrixEntity> matrices)
    {
        var headers = ReadHeaders(ws);
        var colName = FindCol(headers, "tenmatran", "matrix_name", "ten");
        var colBankCode = FindCol(headers, "manh", "bank_code");
        var colBankName = FindCol(headers, "nganhang", "bank_name");
        var colSavedAt = FindCol(headers, "ngayluu", "saved_at");
        var colJson = FindCol(headers, "dulieukhongsua", "dulieu", "matrix_json");

        if (colName is null)
            return;

        var lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;
        for (int r = 2; r <= lastRow; r++)
        {
            if (ws.Row(r).IsEmpty()) continue;

            var name = GetCellText(ws.Cell(r, colName.Value));
            if (string.IsNullOrWhiteSpace(name)) continue;

            var bankCode = NullIfWhiteSpace(colBankCode.HasValue ? GetCellText(ws.Cell(r, colBankCode.Value)) : null);
            var bankName = NullIfWhiteSpace(colBankName.HasValue ? GetCellText(ws.Cell(r, colBankName.Value)) : null);
            var savedAt = NullIfWhiteSpace(colSavedAt.HasValue ? GetCellText(ws.Cell(r, colSavedAt.Value)) : null);
            var json = NullIfWhiteSpace(colJson.HasValue ? GetCellText(ws.Cell(r, colJson.Value)) : null);

            if (bankCode is not null && !banks.ContainsKey(bankCode))
            {
                // Validated again against DB before save
            }

            matrices[name] = new ExamMatrixEntity
            {
                MatrixName = name,
                BankCode = bankCode,
                BankName = bankName,
                SavedAtText = savedAt,
                MatrixJson = json
            };
        }
    }

    // =========================================================================
    // 5. DanhSachLop -> classes & students (NO plaintext PII)
    // =========================================================================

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
        var colOrder = FindCol(headers, "stt", "thutu", "student_order");
        var colPersonalCode = FindCol(headers, "macanhan", "personal_code");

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

            var pseudoId = PseudonymizeRawStudentCode(rawStudentCode);
            var isActive = true;
            if (colActive.HasValue)
            {
                var activeText = NormalizeHeader(GetCellText(ws.Cell(r, colActive.Value)));
                if (activeText is "0" or "false" or "khong" or "nghi" or "inactive")
                    isActive = false;
            }

            int? studentOrder = null;
            if (colOrder.HasValue && TryParseInt(ws.Cell(r, colOrder.Value), out var ordVal))
                studentOrder = ordVal;

            // PRIVACY: chỉ lưu cờ boolean HasPersonalCode, tuyệt đối KHÔNG lưu mã cá nhân plaintext, họ tên hay ngày sinh
            bool hasPersonalCode = colPersonalCode.HasValue && !string.IsNullOrWhiteSpace(GetCellText(ws.Cell(r, colPersonalCode.Value)));

            students[pseudoId] = new StudentEntity
            {
                StudentPseudoId = pseudoId,
                ClassCode = classCode,
                IsActive = isActive,
                StudentOrder = studentOrder,
                HasPersonalCode = hasPersonalCode
            };
        }
    }

    // =========================================================================
    // 6. DanhSachBai -> exams & exam_classes
    // =========================================================================

    private static void ParseDanhSachBai(
        IXLWorksheet ws,
        Dictionary<string, QuestionBankEntity> banks,
        Dictionary<string, ClassEntity> classes,
        Dictionary<string, ExamEntity> exams,
        Dictionary<string, ExamClassEntity> examClasses,
        Dictionary<string, ExamScoringConfig> examScoringMap,
        ExcelImportResult result)
    {
        var headers = ReadHeaders(ws);
        var colExamCode = FindCol(headers, "made", "exam_code", "mabai", "mabaikiemtra");
        var colExamName = FindCol(headers, "tende", "tenbai", "exam_name", "tieude");
        var colClass = FindCol(headers, "lop", "malop", "class_code", "cacloap", "caclop");
        var colSubject = FindCol(headers, "mon", "monhoc", "subject");
        var colGroup = FindCol(headers, "nhomtuongduong", "nhombaituongduong", "equivalent_group", "matrix_group", "nhomde");
        var colExamType = FindCol(headers, "loaibai", "loai", "exam_type", "hinhthuc");
        var colMaxScore = FindCol(headers, "thangdiem", "diemtoida", "max_score");
        var colDate = FindCol(headers, "ngaythi", "ngaykiemtra", "exam_date", "ngaytao", "ngay");

        // Extended Bộ trắc nghiệm 1.12.0 columns
        var colStatus = FindCol(headers, "trangthai", "status");
        var colOpenedAt = FindCol(headers, "moluc", "opened_at");
        var colClosedAt = FindCol(headers, "dongluc", "closed_at");
        var colBankName = FindCol(headers, "nganhang", "bank_name");
        var colBankCode = FindCol(headers, "manh", "bank_code");
        var colConfigSummary = FindCol(headers, "tomtatcauhinh", "config_summary");
        var colSubmittedSheet = FindCol(headers, "sobainop", "submitted_count");
        var colConfigJson = FindCol(headers, "cauhinhkhongsua", "cauhinh", "config_json");

        if (colExamCode is null)
        {
            result.Errors.Add($"Tab '{ws.Name}' (dòng 1): Thiếu cột bắt buộc 'MaDe' (hoặc 'Mã đề'). Cách sửa: Thêm/đặt lại tên cột tiêu đề 'MaDe'.");
            return;
        }

        if (colGroup is null)
            result.SourceLimitations.Add("Tab 'DanhSachBai' dùng định dạng chuẩn 1.12.0 (không có cột 'NhomTuongDuong'): Hệ thống tự gom nhóm bài tương đương theo cột 'Loại' (ví dụ 'Kiểm tra lấy điểm').");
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

            var bankCode = NullIfWhiteSpace(colBankCode.HasValue ? GetCellText(ws.Cell(r, colBankCode.Value)) : null);
            var bankName = NullIfWhiteSpace(colBankName.HasValue ? GetCellText(ws.Cell(r, colBankName.Value)) : null);

            var subject = colSubject.HasValue ? GetCellText(ws.Cell(r, colSubject.Value)) : "";
            if (string.IsNullOrWhiteSpace(subject) && bankCode is not null && banks.TryGetValue(bankCode, out var linkedBank))
                subject = linkedBank.Subject;
            if (string.IsNullOrWhiteSpace(subject)) subject = "Chưa phân môn";

            var examType = colExamType.HasValue ? GetCellText(ws.Cell(r, colExamType.Value)) : "Kiểm tra";
            if (string.IsNullOrWhiteSpace(examType)) examType = "Kiểm tra";

            var group = NullIfWhiteSpace(colGroup.HasValue ? GetCellText(ws.Cell(r, colGroup.Value)) : null)
                        ?? examType;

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
            string? createdAtText = null;
            if (colDate.HasValue && !ws.Cell(r, colDate.Value).IsEmpty())
            {
                createdAtText = GetCellText(ws.Cell(r, colDate.Value));
                if (!TryParseDateTime(ws.Cell(r, colDate.Value), out var dt))
                {
                    result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Ngày kiểm tra '{createdAtText}' không đúng định dạng ngày. Cách sửa: Dùng định dạng yyyy-MM-dd hoặc dd/MM/yyyy.");
                    continue;
                }
                examDate = dt;
            }

            DateTime? openedAt = null;
            if (colOpenedAt.HasValue && !ws.Cell(r, colOpenedAt.Value).IsEmpty() &&
                TryParseDateTime(ws.Cell(r, colOpenedAt.Value), out var openDt))
                openedAt = openDt;

            DateTime? closedAt = null;
            if (colClosedAt.HasValue && !ws.Cell(r, colClosedAt.Value).IsEmpty() &&
                TryParseDateTime(ws.Cell(r, colClosedAt.Value), out var closeDt))
                closedAt = closeDt;

            int? submittedCountSheet = null;
            if (colSubmittedSheet.HasValue && TryParseInt(ws.Cell(r, colSubmittedSheet.Value), out var sc))
                submittedCountSheet = sc;

            var status = NullIfWhiteSpace(colStatus.HasValue ? GetCellText(ws.Cell(r, colStatus.Value)) : null);
            var configSummary = NullIfWhiteSpace(colConfigSummary.HasValue ? GetCellText(ws.Cell(r, colConfigSummary.Value)) : null);
            var configJson = NullIfWhiteSpace(colConfigJson.HasValue ? GetCellText(ws.Cell(r, colConfigJson.Value)) : null);

            int? durationMinutes = null;
            string? tfScoringMode = null;
            int? maxAwayCount = null;

            if (!string.IsNullOrWhiteSpace(configJson))
            {
                ParseExamConfigJson(configJson, examCode, out durationMinutes, out tfScoringMode, out maxAwayCount, examScoringMap);
            }

            exams[examCode] = new ExamEntity
            {
                ExamCode = examCode,
                ExamName = examName,
                ExamType = examType,
                Subject = subject,
                EquivalentGroup = group,
                MaxScore = maxScore,
                ExamDate = examDate,
                Status = status,
                OpenedAt = openedAt,
                ClosedAt = closedAt,
                BankCode = bankCode,
                BankName = bankName,
                ConfigSummary = configSummary,
                ConfigJson = configJson,
                DurationMinutes = durationMinutes,
                TfScoringMode = tfScoringMode,
                MaxAwayCount = maxAwayCount,
                SubmittedCountSheet = submittedCountSheet,
                CreatedAtText = createdAtText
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

    private static void ParseExamConfigJson(
        string configJson,
        string examCode,
        out int? durationMinutes,
        out string? tfScoringMode,
        out int? maxAwayCount,
        Dictionary<string, ExamScoringConfig> examScoringMap)
    {
        durationMinutes = null;
        tfScoringMode = null;
        maxAwayCount = null;

        try
        {
            using var doc = JsonDocument.Parse(configJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;

            if (root.TryGetProperty("minutes", out var mProp) && mProp.TryGetInt32(out var mins))
                durationMinutes = mins;

            if (root.TryGetProperty("tf", out var tfProp) && tfProp.ValueKind == JsonValueKind.String)
                tfScoringMode = tfProp.GetString();

            if (root.TryGetProperty("away", out var awayProp) && awayProp.TryGetInt32(out var away))
                maxAwayCount = away;

            if (root.TryGetProperty("pts", out var ptsProp) && ptsProp.ValueKind == JsonValueKind.Object)
            {
                double mc = ptsProp.TryGetProperty("mc", out var mcEl) && mcEl.TryGetDouble(out var v1) ? v1 : 0.25;
                double tf = ptsProp.TryGetProperty("tf", out var tfEl) && tfEl.TryGetDouble(out var v2) ? v2 : 1.0;
                double sh = ptsProp.TryGetProperty("short", out var shEl) && shEl.TryGetDouble(out var v3) ? v3 : 0.25;
                examScoringMap[examCode] = new ExamScoringConfig(mc, tf, sh);
            }
        }
        catch (JsonException)
        {
            // Keep raw ConfigJson even if malformed
        }
    }

    // =========================================================================
    // 7. DanhSachGiaoBai -> exam_assignments
    // =========================================================================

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
            var pseudoId = PseudonymizeRawStudentCode(rawStudent);
            assignments[$"{examCode}|{pseudoId}"] = new ExamAssignmentEntity
            {
                ExamCode = examCode,
                StudentPseudoId = pseudoId,
                ClassCode = classCode
            };
        }
    }

    // =========================================================================
    // 8. BaiDangLam -> in_progress_sessions (hidden sheet, NO plaintext PII)
    // =========================================================================

    private void ParseBaiDangLam(
        IXLWorksheet ws,
        Dictionary<string, ClassEntity> classes,
        Dictionary<string, InProgressSessionEntity> sessions,
        Dictionary<string, int[]> sessionQuestionIndices)
    {
        var headers = ReadHeaders(ws);
        var colExam = FindCol(headers, "made", "exam_code");
        var colStudent = FindCol(headers, "mahs", "mahocsinh", "student_code");
        var colClass = FindCol(headers, "lop", "malop", "class_code");
        var colStartedAt = FindCol(headers, "batdau", "started_at");
        var colLastSaved = FindCol(headers, "luulancuoi", "last_saved_at");
        var colStatus = FindCol(headers, "trangthai", "status");
        var colElapsedMs = FindCol(headers, "dadungms", "elapsed_ms");
        var colMinutes = FindCol(headers, "sophut", "duration_minutes");
        var colAnswered = FindCol(headers, "dalam", "answered_count");
        var colTotalQ = FindCol(headers, "socau", "total_questions");
        var colSubCode = FindCol(headers, "phien", "mabai", "submission_code");
        var colAllowResume = FindCol(headers, "chophep", "allow_resume");
        var colAllowUntil = FindCol(headers, "chophepden", "allow_until");
        var colExtraMin = FindCol(headers, "congphut", "extra_minutes");
        var colRawJson = FindCol(headers, "bailamdokhongsua", "bailamdo", "raw_state_json");

        if (colExam is null || colStudent is null)
            return;

        var lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;
        for (int r = 2; r <= lastRow; r++)
        {
            if (ws.Row(r).IsEmpty()) continue;

            var examCode = GetCellText(ws.Cell(r, colExam.Value));
            var rawStudent = GetCellText(ws.Cell(r, colStudent.Value));
            if (string.IsNullOrWhiteSpace(examCode) || string.IsNullOrWhiteSpace(rawStudent))
                continue;

            var classCode = colClass.HasValue ? GetCellText(ws.Cell(r, colClass.Value)) : "";
            var pseudoId = PseudonymizeRawStudentCode(rawStudent);

            if (!string.IsNullOrWhiteSpace(classCode) && !classes.ContainsKey(classCode))
            {
                classes[classCode] = new ClassEntity
                {
                    ClassCode = classCode,
                    ClassName = $"Lớp {classCode}",
                    SchoolYear = "2025-2026"
                };
            }

            // PRIVACY: dùng pseudoId trong SessionKey thay vì Khóa gốc chứa mã học sinh
            var sessionKey = $"{examCode}|{classCode}|{pseudoId}";
            var subCode = NullIfWhiteSpace(colSubCode.HasValue ? GetCellText(ws.Cell(r, colSubCode.Value)) : null);
            var rawStateJson = NullIfWhiteSpace(colRawJson.HasValue ? GetCellText(ws.Cell(r, colRawJson.Value)) : null);
            var sanitizedStateJson = SanitizeInProgressStateJson(rawStateJson);

            if (!string.IsNullOrWhiteSpace(subCode) && !string.IsNullOrWhiteSpace(sanitizedStateJson))
            {
                var qIndices = ExtractQuestionIndicesFromSessionJson(sanitizedStateJson);
                if (qIndices is { Length: > 0 })
                    sessionQuestionIndices[subCode] = qIndices;
            }

            DateTime? startedAt = colStartedAt.HasValue && TryParseDateTime(ws.Cell(r, colStartedAt.Value), out var sDt) ? sDt : null;
            DateTime? lastSavedAt = colLastSaved.HasValue && TryParseDateTime(ws.Cell(r, colLastSaved.Value), out var lDt) ? lDt : null;
            DateTime? allowUntil = colAllowUntil.HasValue && TryParseDateTime(ws.Cell(r, colAllowUntil.Value), out var aDt) ? aDt : null;

            long? elapsedMs = colElapsedMs.HasValue && TryParseLong(ws.Cell(r, colElapsedMs.Value), out var ems) ? ems : null;
            int? durationMin = colMinutes.HasValue && TryParseInt(ws.Cell(r, colMinutes.Value), out var dm) ? dm : null;
            int? answeredCount = colAnswered.HasValue && TryParseInt(ws.Cell(r, colAnswered.Value), out var ac) ? ac : null;
            int? totalQuestions = colTotalQ.HasValue && TryParseInt(ws.Cell(r, colTotalQ.Value), out var tq) ? tq : null;
            int? extraMinutes = colExtraMin.HasValue && TryParseInt(ws.Cell(r, colExtraMin.Value), out var em) ? em : null;

            sessions[sessionKey] = new InProgressSessionEntity
            {
                SessionKey = sessionKey,
                ExamCode = examCode,
                StudentPseudoId = pseudoId,
                ClassCode = classCode,
                StartedAt = startedAt,
                LastSavedAt = lastSavedAt,
                Status = NullIfWhiteSpace(colStatus.HasValue ? GetCellText(ws.Cell(r, colStatus.Value)) : null),
                ElapsedMs = elapsedMs,
                DurationMinutes = durationMin,
                AnsweredCount = answeredCount,
                TotalQuestions = totalQuestions,
                SubmissionCode = subCode,
                AllowResume = NullIfWhiteSpace(colAllowResume.HasValue ? GetCellText(ws.Cell(r, colAllowResume.Value)) : null),
                AllowUntil = allowUntil,
                ExtraMinutes = extraMinutes,
                RawStateJson = sanitizedStateJson
            };
        }
    }

    private static string? SanitizeInProgressStateJson(string? rawStateJson)
    {
        if (string.IsNullOrWhiteSpace(rawStateJson))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(rawStateJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            var keptProperties = new List<JsonProperty>();
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (!AllowedSessionStateKeys.Contains(prop.Name))
                    continue;
                if (prop.Value.ValueKind == JsonValueKind.Undefined)
                    continue;
                keptProperties.Add(prop);
            }

            if (keptProperties.Count == 0)
                return null;

            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                foreach (var prop in keptProperties)
                {
                    writer.WritePropertyName(prop.Name);
                    WriteSanitizedJsonElement(writer, prop.Value);
                }
                writer.WriteEndObject();
            }

            return Encoding.UTF8.GetString(buffer.ToArray());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void WriteSanitizedJsonElement(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var child in element.EnumerateObject())
                {
                    var normKey = NormalizeHeader(child.Name);
                    if (BlockedPiiJsonKeys.Contains(child.Name) || BlockedPiiJsonKeys.Contains(normKey))
                        continue;
                    writer.WritePropertyName(child.Name);
                    WriteSanitizedJsonElement(writer, child.Value);
                }
                writer.WriteEndObject();
                break;

            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteSanitizedJsonElement(writer, item);
                }
                writer.WriteEndArray();
                break;

            case JsonValueKind.String:
            case JsonValueKind.Number:
            case JsonValueKind.True:
            case JsonValueKind.False:
            case JsonValueKind.Null:
                element.WriteTo(writer);
                break;

            default:
                writer.WriteNullValue();
                break;
        }
    }

    private static int[]? ExtractQuestionIndicesFromSessionJson(string rawStateJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawStateJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!doc.RootElement.TryGetProperty("q", out var qProp) || qProp.ValueKind != JsonValueKind.Array)
                return null;

            var indices = new List<int>(qProp.GetArrayLength());
            foreach (var item in qProp.EnumerateArray())
            {
                if (item.TryGetInt32(out var idx))
                    indices.Add(idx);
            }
            return indices.ToArray();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // =========================================================================
    // 9. KetQua -> submissions (NO plaintext PII)
    // =========================================================================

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
        var colScore = FindCol(headers, "diem10", "diem", "diemchinhthuc", "score", "score_10", "diemso");
        var colMaxScore = FindCol(headers, "thangdiem", "diemtoida", "max_score");
        var colStatus = FindCol(headers, "trangthai", "status", "trangthailuot");
        var colReason = FindCol(headers, "lydokhoa", "lydo", "lydokhoahuy", "invalid_reason", "ghichu");
        var colSubmittedAt = FindCol(headers, "thoidiemnop", "thoigiannop", "submitted_at", "ngaynop", "timestamp");
        var colVersion = FindCol(headers, "maphienbande", "phienbande", "exam_version_code", "madecon");
        var colOfficial = FindCol(headers, "luotchinhthuc", "chinhthuc", "is_official");

        // Extended Bộ trắc nghiệm 1.12.0 columns
        var colTotalQ = FindCol(headers, "socau", "total_questions");
        var colCorrect = FindCol(headers, "dung", "correct_count");
        var colWrongOrPartial = FindCol(headers, "saimotphan", "wrong_or_partial_count");
        var colBlank = FindCol(headers, "botrong", "blank_count");
        var colNb = FindCol(headers, "nb", "nb_summary");
        var colTh = FindCol(headers, "th", "th_summary");
        var colVd = FindCol(headers, "vd", "vd_summary");
        var colVdc = FindCol(headers, "vdc", "vdc_summary");
        var colDuration = FindCol(headers, "thoigianlambaiphut", "duration_minutes");
        var colElapsed = FindCol(headers, "dalam", "elapsed_text");
        var colAutoSubmit = FindCol(headers, "hetgiotunop", "auto_submitted");
        var colTopics = FindCol(headers, "chude", "topics_summary");
        var colEvalMode = FindCol(headers, "cachdanhgia", "evaluation_mode");
        var colBankName = FindCol(headers, "nganhangcauhoi", "bank_name");
        var colSubject = FindCol(headers, "mon", "subject");
        var colGrade = FindCol(headers, "khoi", "grade");
        var colExamName = FindCol(headers, "tenbai", "tende", "exam_name");

        if (colSubCode is null || colExamCode is null || colStudent is null || colScore is null)
        {
            result.Errors.Add($"Tab '{ws.Name}' (dòng 1): Thiếu cột bắt buộc ('MaLuotLam'/'MaBai', 'MaDe', 'MaHS', 'Diem'/'Điểm (/10)'). Cách sửa: Kiểm tra hàng tiêu đề dòng 1 của tab KetQua.");
            return;
        }

        var missingStatusColumn = colStatus is null;
        if (missingStatusColumn && colEvalMode is null)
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

            var pseudoId = PseudonymizeRawStudentCode(rawStudent);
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
            var scoreCell = ws.Cell(r, colScore.Value);
            if (!scoreCell.IsEmpty() && (scoreCell.DataType == XLDataType.Number || !string.IsNullOrWhiteSpace(GetCellText(scoreCell))))
            {
                if (!TryParseDouble(scoreCell, out var parsedScore) || parsedScore < 0)
                {
                    result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Điểm '{GetCellText(scoreCell)}' không hợp lệ. Cách sửa: Nhập số không âm (dùng dấu chấm hoặc phẩy thập phân).");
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

            var reason = NullIfWhiteSpace(colReason.HasValue ? GetCellText(ws.Cell(r, colReason.Value)) : null);
            var evalMode = NullIfWhiteSpace(colEvalMode.HasValue ? GetCellText(ws.Cell(r, colEvalMode.Value)) : null);

            string status;
            if (missingStatusColumn)
            {
                var normEval = evalMode is not null ? NormalizeHeader(evalMode) : "";
                if (normEval.Contains("bikhoa") || normEval.Contains("khoa0diem"))
                {
                    status = SubmissionStatuses.Locked;
                    if (reason is null && evalMode is not null)
                    {
                        var idx = evalMode.IndexOf("BỊ KHÓA", StringComparison.OrdinalIgnoreCase);
                        reason = idx >= 0 ? evalMode[idx..].Trim() : evalMode;
                    }
                }
                else if (normEval.Contains("bihuy") || normEval.Contains("khonghople"))
                {
                    status = SubmissionStatuses.Invalid;
                    reason ??= evalMode;
                }
                else if (!string.IsNullOrWhiteSpace(reason))
                {
                    status = SubmissionStatuses.Locked;
                }
                else if (rawScore is null || Math.Abs(rawScore.Value) < 1e-9)
                {
                    status = SubmissionStatuses.Unknown;
                }
                else
                {
                    status = SubmissionStatuses.Valid;
                }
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

            // Bất biến: lượt VALID bắt buộc phải có điểm (kể cả 0); nếu trống điểm thì hạ xuống UNKNOWN để không vi phạm tổng phân vùng 4 nhóm
            if (status == SubmissionStatuses.Valid && !score10.HasValue)
            {
                status = SubmissionStatuses.Unknown;
                reason = "Trạng thái hợp lệ nhưng thiếu điểm trong nguồn (cần rà soát)";
                result.Warnings.Add(
                    $"Tab '{ws.Name}', dòng {r}: Lượt '{subCode}' (đề '{examCode}') có trạng thái hợp lệ (VALID) nhưng trống điểm; đã chuyển sang trạng thái 'Chưa xác định' (UNKNOWN) để rà soát.");
            }

            var subjectText = NullIfWhiteSpace(colSubject.HasValue ? GetCellText(ws.Cell(r, colSubject.Value)) : null);
            if (!string.IsNullOrWhiteSpace(subjectText) && exam.Subject == "Chưa phân môn")
                exam.Subject = subjectText;

            bool? autoSubmitted = null;
            if (colAutoSubmit.HasValue && !ws.Cell(r, colAutoSubmit.Value).IsEmpty())
            {
                var autoText = NormalizeHeader(GetCellText(ws.Cell(r, colAutoSubmit.Value)));
                if (autoText is "1" or "true" or "co" or "yes" or "x" or "tunop")
                    autoSubmitted = true;
                else if (autoText is "0" or "false" or "khong" or "no")
                    autoSubmitted = false;
            }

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
                IsOfficial = isOfficial,
                TotalQuestions = colTotalQ.HasValue && TryParseInt(ws.Cell(r, colTotalQ.Value), out var tq) ? tq : null,
                CorrectCount = colCorrect.HasValue && TryParseInt(ws.Cell(r, colCorrect.Value), out var cc) ? cc : null,
                WrongOrPartialCount = colWrongOrPartial.HasValue && TryParseInt(ws.Cell(r, colWrongOrPartial.Value), out var wp) ? wp : null,
                BlankCount = colBlank.HasValue && TryParseInt(ws.Cell(r, colBlank.Value), out var bc) ? bc : null,
                NbSummary = NullIfWhiteSpace(colNb.HasValue ? GetCellText(ws.Cell(r, colNb.Value)) : null),
                ThSummary = NullIfWhiteSpace(colTh.HasValue ? GetCellText(ws.Cell(r, colTh.Value)) : null),
                VdSummary = NullIfWhiteSpace(colVd.HasValue ? GetCellText(ws.Cell(r, colVd.Value)) : null),
                VdcSummary = NullIfWhiteSpace(colVdc.HasValue ? GetCellText(ws.Cell(r, colVdc.Value)) : null),
                DurationMinutes = colDuration.HasValue && TryParseInt(ws.Cell(r, colDuration.Value), out var dm) ? dm : null,
                ElapsedText = NullIfWhiteSpace(colElapsed.HasValue ? GetCellText(ws.Cell(r, colElapsed.Value)) : null),
                AutoSubmitted = autoSubmitted,
                TopicsSummary = NullIfWhiteSpace(colTopics.HasValue ? GetCellText(ws.Cell(r, colTopics.Value)) : null),
                EvaluationMode = evalMode,
                BankName = NullIfWhiteSpace(colBankName.HasValue ? GetCellText(ws.Cell(r, colBankName.Value)) : null),
                Subject = subjectText,
                Grade = NullIfWhiteSpace(colGrade.HasValue ? GetCellText(ws.Cell(r, colGrade.Value)) : null),
                ExamName = NullIfWhiteSpace(colExamName.HasValue ? GetCellText(ws.Cell(r, colExamName.Value)) : null)
            };
        }
    }

    // =========================================================================
    // 10. BaiLam -> submission_answers & submission_answer_items
    // =========================================================================

    private static void ParseBaiLam(
        IXLWorksheet ws,
        Dictionary<string, ExamEntity> exams,
        Dictionary<string, ExamScoringConfig> examScoringMap,
        Dictionary<string, int[]> sessionQuestionIndices,
        Dictionary<string, SubmissionEntity> submissions,
        Dictionary<string, SubmissionAnswerEntity> answers,
        Dictionary<string, List<SubmissionAnswerItemEntity>> answerItemsByKey,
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

        // Extended Bộ trắc nghiệm 1.12.0 columns
        var colQType = FindCol(headers, "dang", "dangcau", "question_type");
        var colCogLevel = FindCol(headers, "mucdo", "cognitive_level");
        var colTopic = FindCol(headers, "chude", "topic");
        var colContent = FindCol(headers, "noidungcau", "noidung", "question_content");
        var colOptions = FindCol(headers, "phuongancacy", "phuongan", "options_text");
        var colCorrectAns = FindCol(headers, "dapandung", "correct_answer");
        var colStudentChoice = FindCol(headers, "hocsinhchon", "student_choice");

        if (colSubCode is null || (colQCode is null && colOrder is null && colContent is null) || colEarned is null)
        {
            result.Errors.Add($"Tab '{ws.Name}' (dòng 1): Thiếu cột bắt buộc ('MaLuotLam'/'Mã bài', 'MaCau'/'Câu', 'DiemDat'/'Điểm câu'). Cách sửa: Kiểm tra lại tiêu đề dòng 1 của tab BaiLam.");
            return;
        }

        if (colMax is null && examScoringMap.Count == 0)
            result.SourceLimitations.Add("Tab 'BaiLam' chưa có cột 'DiemToiDa': Hệ thống tạm suy diễn điểm tối đa của mỗi câu theo dạng câu hoặc mặc định 1,0.");

        var usedPositionalFallbackExams = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var collisionCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var collisionMeta = new Dictionary<string, (string ExamCode, string BaseCode, string DisambiguatedCode)>(StringComparer.OrdinalIgnoreCase);
        var lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;
        for (int r = 2; r <= lastRow; r++)
        {
            if (ws.Row(r).IsEmpty()) continue;

            var subCode = GetCellText(ws.Cell(r, colSubCode.Value));
            if (string.IsNullOrWhiteSpace(subCode))
            {
                result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Thiếu Mã lượt làm / Mã bài.");
                continue;
            }

            if (!submissions.TryGetValue(subCode, out var submission))
            {
                result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Mã lượt làm '{subCode}' không tồn tại trong tab 'KetQua'. Cách sửa: Đối chiếu lại mã lượt làm giữa KetQua và BaiLam.");
                continue;
            }

            int order = 0;
            if (colOrder.HasValue && TryParseDouble(ws.Cell(r, colOrder.Value), out var ordD))
                order = (int)Math.Round(ordD);

            var content = NullIfWhiteSpace(colContent.HasValue ? GetCellText(ws.Cell(r, colContent.Value)) : null);
            var optionsText = NullIfWhiteSpace(colOptions.HasValue ? GetCellText(ws.Cell(r, colOptions.Value)) : null);
            var correctAns = NullIfWhiteSpace(colCorrectAns.HasValue ? GetCellText(ws.Cell(r, colCorrectAns.Value)) : null);

            // Map bank_question_index from BaiDangLam's "q" array if available
            int? bankQuestionIndex = null;
            if (order >= 1 &&
                sessionQuestionIndices.TryGetValue(subCode, out var qIndices) &&
                order <= qIndices.Length)
            {
                bankQuestionIndex = qIndices[order - 1];
            }

            var qCode = colQCode.HasValue ? GetCellText(ws.Cell(r, colQCode.Value)) : "";
            if (string.IsNullOrWhiteSpace(qCode))
            {
                exams.TryGetValue(submission.ExamCode, out var examRef);
                var prefix = !string.IsNullOrWhiteSpace(examRef?.BankCode)
                    ? examRef.BankCode!
                    : submission.ExamCode;

                if (bankQuestionIndex.HasValue)
                {
                    qCode = $"{prefix}-Q{bankQuestionIndex.Value + 1:D4}";
                }
                else if (!string.IsNullOrWhiteSpace(content))
                {
                    qCode = $"{submission.ExamCode}-Q{ComputeQuestionContentHash8(content, optionsText, correctAns)}";
                }
                else
                {
                    qCode = $"{submission.ExamCode}-C{order:D2}";
                    usedPositionalFallbackExams.Add(submission.ExamCode);
                }
            }

            if (!TryParseDouble(ws.Cell(r, colEarned.Value), out var earned) || earned < 0)
            {
                result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Điểm đạt '{GetCellText(ws.Cell(r, colEarned.Value))}' không hợp lệ.");
                continue;
            }

            var qType = NullIfWhiteSpace(colQType.HasValue ? GetCellText(ws.Cell(r, colQType.Value)) : null);
            var cogLevel = NullIfWhiteSpace(colCogLevel.HasValue ? GetCellText(ws.Cell(r, colCogLevel.Value)) : null);
            var topic = NullIfWhiteSpace(colTopic.HasValue ? GetCellText(ws.Cell(r, colTopic.Value)) : null);
            var studentChoice = NullIfWhiteSpace(colStudentChoice.HasValue ? GetCellText(ws.Cell(r, colStudentChoice.Value)) : null);

            double maxQ = 1.0;
            if (colMax.HasValue && !ws.Cell(r, colMax.Value).IsEmpty())
            {
                if (!TryParseDouble(ws.Cell(r, colMax.Value), out maxQ) || maxQ <= 0)
                {
                    result.Errors.Add($"Tab '{ws.Name}', dòng {r}: Điểm tối đa của câu '{GetCellText(ws.Cell(r, colMax.Value))}' phải lớn hơn 0.");
                    continue;
                }
            }
            else if (examScoringMap.TryGetValue(submission.ExamCode, out var pts))
            {
                var normType = qType is not null ? NormalizeHeader(qType) : "";
                if (normType.Contains("dungsai"))
                    maxQ = pts.TfPts;
                else if (normType.Contains("ngan"))
                    maxQ = pts.ShortPts;
                else
                    maxQ = pts.McPts;
            }
            else if (earned > maxQ)
            {
                maxQ = earned;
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

            bool isBlank = false;
            if (colBlank.HasValue && !ws.Cell(r, colBlank.Value).IsEmpty())
            {
                var bText = NormalizeHeader(GetCellText(ws.Cell(r, colBlank.Value)));
                isBlank = bText is "1" or "true" or "co" or "yes" or "botrong";
            }
            else if (colStudentChoice.HasValue)
            {
                var normChoice = studentChoice is not null ? NormalizeHeader(studentChoice) : "";
                isBlank = string.IsNullOrEmpty(normChoice)
                          || normChoice.Contains("chuatraloi")
                          || normChoice.Contains("botrong")
                          || normChoice.Contains("chuachon");
            }

            var isBinary = Math.Abs(earned) < 1e-9 || Math.Abs(earned - maxQ) < 1e-9;

            var baseQCode = qCode;
            var key = $"{subCode}|{qCode}|{qVer}";
            if (answers.TryGetValue(key, out var existingAns) &&
                (existingAns.DisplayOrder != order || order == 0))
            {
                int collisionIndex = 2;
                string candidateCode;
                string candidateKey;
                do
                {
                    candidateCode = $"{baseQCode}-D{collisionIndex}";
                    candidateKey = $"{subCode}|{candidateCode}|{qVer}";
                    collisionIndex++;
                } while (answers.ContainsKey(candidateKey));

                qCode = candidateCode;
                key = candidateKey;

                var warnKey = $"{submission.ExamCode}|{baseQCode}|{qCode}";
                collisionCounts[warnKey] = collisionCounts.GetValueOrDefault(warnKey) + 1;
                if (!collisionMeta.ContainsKey(warnKey))
                {
                    collisionMeta[warnKey] = (submission.ExamCode, baseQCode, qCode);
                }
            }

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
                IsBinary = isBinary,
                QuestionType = qType,
                CognitiveLevel = cogLevel,
                Topic = topic,
                QuestionContent = content,
                OptionsText = optionsText,
                CorrectAnswer = correctAns,
                StudentChoice = studentChoice,
                BankQuestionIndex = bankQuestionIndex
            };

            // Parse sub-items a/b/c/d for Đúng / Sai questions
            var normQType = qType is not null ? NormalizeHeader(qType) : "";
            if (normQType.Contains("dungsai"))
            {
                var subItems = ParseTrueFalseAnswerItems(optionsText, correctAns, studentChoice, isBlank);
                if (subItems.Count > 0)
                    answerItemsByKey[key] = subItems;
            }
        }

        foreach (var kv in collisionMeta)
        {
            var (examCode, baseCode, disambiguatedCode) = kv.Value;
            var affectedCount = collisionCounts[kv.Key];
            result.Warnings.Add(
                $"Tab '{ws.Name}': Đề '{examCode}' có câu hỏi trùng mã '{baseCode}' ở hai vị trí khác nhau trong cùng một lượt làm (gặp ở {affectedCount} lượt nộp); hệ thống đã tự tách mã thành '{disambiguatedCode}' để không ghi đè/mất câu hỏi.");
        }

        if (usedPositionalFallbackExams.Count > 0)
        {
            var examList = string.Join(", ", usedPositionalFallbackExams.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
            result.SourceLimitations.Add(
                $"Tab '{ws.Name}' thiếu cả 'MaCau', ánh xạ ngân hàng và 'Nội dung câu' (đề: {examList}): Hệ thống tạm gán mã câu theo vị trí hiển thị; nếu đề có trộn thứ tự câu hỏi, chỉ số độ khó và độ phân biệt (Pearson r) có thể bị ảnh hưởng.");
        }
    }

    private static string ComputeQuestionContentHash8(string questionContent, string? optionsText, string? correctAnswer)
    {
        var normalizedStem = NormalizeQuestionText(questionContent);
        var normalizedOptions = NormalizeOptionsForHash(optionsText);

        string payload;
        if (!string.IsNullOrEmpty(normalizedOptions))
        {
            payload = $"{normalizedStem}\u001F{normalizedOptions}";
        }
        else
        {
            var normalizedAnswer = NormalizeAnswerForHash(correctAnswer);
            payload = string.IsNullOrEmpty(normalizedAnswer)
                ? normalizedStem
                : $"{normalizedStem}\u001F{normalizedAnswer}";
        }

        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hashBytes, 0, 4);
    }

    private static string NormalizeQuestionText(string text)
    {
        return RxWhitespace.Replace(
            text.Trim().Normalize(NormalizationForm.FormC).ToLowerInvariant(),
            " ");
    }

    private static string NormalizeOptionsForHash(string? optionsText)
    {
        if (string.IsNullOrWhiteSpace(optionsText))
            return "";

        var rawLines = optionsText.Replace("\r\n", "\n").Split('\n');
        var normalizedLines = new List<string>(rawLines.Length);
        foreach (var rawLine in rawLines)
        {
            var trimmed = rawLine.Trim();
            if (string.IsNullOrEmpty(trimmed))
                continue;

            var stripped = RxOptionLabelPrefix.Replace(trimmed, "");
            var norm = NormalizeQuestionText(string.IsNullOrWhiteSpace(stripped) ? trimmed : stripped);
            if (!string.IsNullOrEmpty(norm))
                normalizedLines.Add(norm);
        }

        if (normalizedLines.Count == 0)
            return "";

        normalizedLines.Sort(StringComparer.Ordinal);
        return string.Join("\n", normalizedLines);
    }

    private static string NormalizeAnswerForHash(string? correctAnswer)
    {
        if (string.IsNullOrWhiteSpace(correctAnswer))
            return "";

        var trimmed = correctAnswer.Trim();
        var stripped = RxMcOptionLabelPrefix.Replace(trimmed, "");
        return NormalizeQuestionText(string.IsNullOrWhiteSpace(stripped) ? trimmed : stripped);
    }

    private async Task<(string Summary, string Detail)?> ValidateHmacKeyForIncrementalImportAsync()
    {
        if (_pseudonymizer.IsKeyUnreadable)
        {
            return (
                "Không thể giải mã tệp khóa ẩn danh 'hmac.key' hiện có.",
                "Tệp khóa ẩn danh 'hmac.key' bị hỏng hoặc được sao chép từ tài khoản Windows / máy tính khác nên không thể nhập tăng dần. Cách sửa: Khôi phục tệp 'hmac.key' gốc đúng tài khoản Windows đã tạo CSDL, hoặc tích chọn 'Thay thế toàn bộ dữ liệu cũ trước khi nhập' để tạo khóa mới sạch và đồng bộ lại dữ liệu."
            );
        }

        var hasExistingData = await _db.Students.AnyAsync() || await _db.Submissions.AnyAsync();
        if (!hasExistingData)
            return null;

        var storedMeta = await _db.AppMetadata
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.Key == HmacKeyFingerprintMetadataKey);
        var storedFingerprint = storedMeta?.Value?.Trim();

        if (string.IsNullOrEmpty(storedFingerprint))
        {
            if (_pseudonymizer.KeyWasNewlyCreated)
            {
                return (
                    "Tệp khóa ẩn danh 'hmac.key' bị thiếu và vừa được tạo mới, không khớp với CSDL hiện có.",
                    "CSDL hiện đã có dữ liệu học sinh giả danh nhưng tệp 'hmac.key' không tồn tại trước đó nên không thể nhập tăng dần (sẽ làm lệch mã giả danh của cùng một học sinh). Cách sửa: Khôi phục tệp 'hmac.key' gốc vào thư mục dữ liệu, hoặc tích chọn 'Thay thế toàn bộ dữ liệu cũ trước khi nhập' để tạo lại toàn bộ CSDL theo khóa mới."
                );
            }

            return null;
        }

        if (!string.Equals(storedFingerprint, _pseudonymizer.KeyFingerprint, StringComparison.OrdinalIgnoreCase))
        {
            return (
                "Khóa ẩn danh 'hmac.key' hiện tại không khớp với cơ sở dữ liệu đang mở.",
                "Dấu vân tay của tệp 'hmac.key' hiện tại khác với khóa đã dùng để giả danh học sinh trong CSDL hiện có. Nhập tăng dần sẽ gây lệch danh tính học sinh. Cách sửa: Khôi phục đúng tệp 'hmac.key' gốc, hoặc tích chọn 'Thay thế toàn bộ dữ liệu cũ trước khi nhập' để đồng bộ lại toàn bộ dữ liệu bằng khóa hiện tại."
            );
        }

        return null;
    }

    private static List<SubmissionAnswerItemEntity> ParseTrueFalseAnswerItems(
        string? optionsText,
        string? correctAnswer,
        string? studentChoice,
        bool isBlank)
    {
        var itemTexts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var orderedLabels = new List<string>();

        if (!string.IsNullOrWhiteSpace(optionsText))
        {
            var lines = optionsText.Replace("\r\n", "\n").Split('\n');
            string? currentLabel = null;
            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (string.IsNullOrEmpty(line)) continue;

                var m = RxTfLine.Match(line);
                if (m.Success)
                {
                    currentLabel = m.Groups[1].Value.ToLowerInvariant();
                    if (!itemTexts.ContainsKey(currentLabel))
                        orderedLabels.Add(currentLabel);
                    itemTexts[currentLabel] = m.Groups[2].Value.Trim();
                }
                else if (currentLabel is not null)
                {
                    itemTexts[currentLabel] = $"{itemTexts[currentLabel]}\n{line}";
                }
            }
        }

        var expectedMap = ParseTfValueMap(correctAnswer);
        var studentMap = isBlank ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) : ParseTfValueMap(studentChoice);

        foreach (var label in expectedMap.Keys)
        {
            if (!itemTexts.ContainsKey(label))
            {
                orderedLabels.Add(label);
                itemTexts[label] = "";
            }
        }

        var items = new List<SubmissionAnswerItemEntity>(orderedLabels.Count);
        foreach (var label in orderedLabels)
        {
            expectedMap.TryGetValue(label, out var expectedVal);
            studentMap.TryGetValue(label, out var studentVal);

            bool? isCorrect = null;
            if (!string.IsNullOrEmpty(expectedVal) && !string.IsNullOrEmpty(studentVal))
            {
                isCorrect = string.Equals(expectedVal, studentVal, StringComparison.OrdinalIgnoreCase);
            }

            items.Add(new SubmissionAnswerItemEntity
            {
                ItemLabel = label,
                ItemText = itemTexts[label],
                ExpectedValue = expectedVal,
                StudentValue = studentVal,
                IsCorrect = isCorrect
            });
        }

        return items;
    }

    private static Dictionary<string, string> ParseTfValueMap(string? raw)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw)) return map;

        foreach (Match m in RxTfAnswerPair.Matches(raw))
        {
            var label = m.Groups[1].Value.ToLowerInvariant();
            var valRaw = NormalizeHeader(m.Groups[2].Value);
            var canonical = valRaw is "dung" or "true" or "d" ? "Đúng" : "Sai";
            map[label] = canonical;
        }
        return map;
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    /// <summary>
    /// Chuẩn hóa mã học sinh từ dạng '10A1|HS_...' (KetQua / BaiDangLam) về 'HS_...'
    /// để trùng khớp 100% với DanhSachLop trước khi băm HMAC-SHA256.
    /// </summary>
    private string PseudonymizeRawStudentCode(string rawStudentCode)
    {
        var trimmed = rawStudentCode.Trim();
        var pipeIdx = trimmed.LastIndexOf('|');
        if (pipeIdx >= 0 && pipeIdx < trimmed.Length - 1)
        {
            trimmed = trimmed[(pipeIdx + 1)..].Trim();
        }
        return _pseudonymizer.PseudonymizeStudentCode(trimmed);
    }

    private static string? NullIfWhiteSpace(string? text)
        => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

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
            return double.IsFinite(value);
        }
        var text = cell.GetFormattedString().Trim().Replace(',', '.');
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }

    private static bool TryParseInt(IXLCell cell, out int value)
    {
        if (TryParseDouble(cell, out var d))
        {
            value = (int)Math.Round(d);
            return true;
        }
        value = 0;
        return false;
    }

    private static bool TryParseLong(IXLCell cell, out long value)
    {
        if (TryParseDouble(cell, out var d))
        {
            value = (long)Math.Round(d);
            return true;
        }
        value = 0;
        return false;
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
