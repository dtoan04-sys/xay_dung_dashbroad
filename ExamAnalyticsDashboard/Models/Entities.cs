using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace ExamAnalyticsDashboard.Models;

public static class SubmissionStatuses
{
    public const string Valid = "VALID";
    public const string Locked = "LOCKED";
    public const string Invalid = "INVALID";
    public const string Unknown = "UNKNOWN";
}

// ============================================================================
// 1. Ngân hàng câu hỏi & Ma trận / Đặc tả (Bộ trắc nghiệm 1.12.0)
// ============================================================================

/// <summary>
/// Sheet NganHangCauHoi: danh mục các ngân hàng câu hỏi đã nạp.
/// </summary>
[Table("question_banks")]
public class QuestionBankEntity
{
    [Key]
    [Column("bank_code")]
    public string BankCode { get; set; } = "";

    [Column("file_name")]
    public string FileName { get; set; } = "";

    [Column("subject")]
    public string Subject { get; set; } = "";

    [Column("grade")]
    public string Grade { get; set; } = "";

    [Column("question_count")]
    public int QuestionCount { get; set; }

    [Column("imported_at_text")]
    public string? ImportedAtText { get; set; }

    [Column("data_sheet_name")]
    public string DataSheetName { get; set; } = "";

    [Column("pending_images")]
    public string? PendingImages { get; set; }
}

/// <summary>
/// Sheet ẩn NH_&lt;MaNH&gt;: từng câu hỏi trong ngân hàng, giữ nguyên question_index (0-based)
/// để khớp mảng q trong BaiDangLam.
/// </summary>
[Table("bank_questions")]
public class BankQuestionEntity
{
    [Key]
    [Column("id")]
    public long Id { get; set; }

    [Column("bank_code")]
    public string BankCode { get; set; } = "";

    [Column("question_index")]
    public int QuestionIndex { get; set; }

    [Column("question_number")]
    public int QuestionNumber { get; set; }

    [Column("topic")]
    public string Topic { get; set; } = "";

    [Column("part_code")]
    public string PartCode { get; set; } = "";

    [Column("question_type")]
    public string QuestionType { get; set; } = "";

    [Column("cognitive_level")]
    public string CognitiveLevel { get; set; } = "";

    [Column("stem")]
    public string Stem { get; set; } = "";

    [Column("options_json")]
    public string? OptionsJson { get; set; }

    [Column("correct_answer")]
    public string? CorrectAnswer { get; set; }

    [Column("explanation")]
    public string? Explanation { get; set; }
}

/// <summary>
/// Các phương án A/B/C/D hoặc các ý Đúng/Sai a/b/c/d của một câu hỏi trong ngân hàng.
/// </summary>
[Table("bank_question_items")]
public class BankQuestionItemEntity
{
    [Key]
    [Column("id")]
    public long Id { get; set; }

    [Column("bank_question_id")]
    public long BankQuestionId { get; set; }

    [Column("item_label")]
    public string ItemLabel { get; set; } = "";

    [Column("item_text")]
    public string ItemText { get; set; } = "";

    [Column("is_correct")]
    public bool IsCorrect { get; set; }
}

/// <summary>
/// Sheet DacTa: bảng đặc tả yêu cầu cần đạt theo chủ đề / chương.
/// </summary>
[Table("specifications")]
public class SpecificationEntity
{
    [Key]
    [Column("id")]
    public long Id { get; set; }

    [Column("bank_code")]
    public string BankCode { get; set; } = "";

    [Column("topic")]
    public string Topic { get; set; } = "";

    [Column("chapter")]
    public string? Chapter { get; set; }

    [Column("req_nb")]
    public string? ReqNb { get; set; }

    [Column("req_th")]
    public string? ReqTh { get; set; }

    [Column("req_vd")]
    public string? ReqVd { get; set; }

    [Column("competency")]
    public string? Competency { get; set; }
}

/// <summary>
/// Sheet MaTran: ma trận đề đã lưu.
/// </summary>
[Table("exam_matrices")]
public class ExamMatrixEntity
{
    [Key]
    [Column("id")]
    public long Id { get; set; }

    [Column("matrix_name")]
    public string MatrixName { get; set; } = "";

    [Column("bank_code")]
    public string? BankCode { get; set; }

    [Column("bank_name")]
    public string? BankName { get; set; }

    [Column("saved_at_text")]
    public string? SavedAtText { get; set; }

    [Column("matrix_json")]
    public string? MatrixJson { get; set; }
}

// ============================================================================
// 2. Lớp học & Học sinh ẩn danh (DanhSachLop — KHÔNG lưu PII plaintext)
// ============================================================================

[Table("classes")]
public class ClassEntity
{
    [Key]
    [Column("class_code")]
    public string ClassCode { get; set; } = "";

    [Column("class_name")]
    public string ClassName { get; set; } = "";

    [Column("school_year")]
    public string SchoolYear { get; set; } = "";
}

/// <summary>
/// Sheet DanhSachLop: chỉ lưu student_pseudo_id (HMAC-SHA256), KHÔNG lưu Họ và tên,
/// Ngày sinh hay Mã cá nhân dạng plaintext.
/// </summary>
[Table("students")]
public class StudentEntity
{
    [Key]
    [Column("student_pseudo_id")]
    public string StudentPseudoId { get; set; } = "";

    [Column("class_code")]
    public string ClassCode { get; set; } = "";

    [Column("is_active")]
    public bool IsActive { get; set; } = true;

    [Column("student_order")]
    public int? StudentOrder { get; set; }

    [Column("has_personal_code")]
    public bool HasPersonalCode { get; set; }
}

// ============================================================================
// 3. Đề kiểm tra & Phân công lớp/học sinh (DanhSachBai)
// ============================================================================

[Table("exams")]
public class ExamEntity
{
    [Key]
    [Column("exam_code")]
    public string ExamCode { get; set; } = "";

    [Column("exam_name")]
    public string ExamName { get; set; } = "";

    [Column("exam_type")]
    public string ExamType { get; set; } = "";

    [Column("subject")]
    public string Subject { get; set; } = "";

    [Column("equivalent_group")]
    public string? EquivalentGroup { get; set; }

    [Column("max_score")]
    public double MaxScore { get; set; } = 10.0;

    [Column("exam_date")]
    public DateTime? ExamDate { get; set; }

    [Column("has_explicit_assignment_list")]
    public bool HasExplicitAssignmentList { get; set; }

    // --- Các trường mở rộng từ Bộ trắc nghiệm 1.12.0 (DanhSachBai) ---

    [Column("status")]
    public string? Status { get; set; }

    [Column("opened_at")]
    public DateTime? OpenedAt { get; set; }

    [Column("closed_at")]
    public DateTime? ClosedAt { get; set; }

    [Column("bank_code")]
    public string? BankCode { get; set; }

    [Column("bank_name")]
    public string? BankName { get; set; }

    [Column("config_summary")]
    public string? ConfigSummary { get; set; }

    [Column("config_json")]
    public string? ConfigJson { get; set; }

    [Column("duration_minutes")]
    public int? DurationMinutes { get; set; }

    [Column("tf_scoring_mode")]
    public string? TfScoringMode { get; set; }

    [Column("max_away_count")]
    public int? MaxAwayCount { get; set; }

    [Column("submitted_count_sheet")]
    public int? SubmittedCountSheet { get; set; }

    [Column("created_at_text")]
    public string? CreatedAtText { get; set; }
}

[Table("exam_classes")]
public class ExamClassEntity
{
    [Column("exam_code")]
    public string ExamCode { get; set; } = "";

    [Column("class_code")]
    public string ClassCode { get; set; } = "";

    [Column("scheduled_at")]
    public DateTime? ScheduledAt { get; set; }
}

[Table("exam_assignments")]
public class ExamAssignmentEntity
{
    [Column("exam_code")]
    public string ExamCode { get; set; } = "";

    [Column("student_pseudo_id")]
    public string StudentPseudoId { get; set; } = "";

    [Column("class_code")]
    public string ClassCode { get; set; } = "";
}

// ============================================================================
// 4. Kết quả nộp bài, Chi tiết từng câu & Phiên đang làm (KetQua, BaiLam, BaiDangLam)
// ============================================================================

[Table("submissions")]
public class SubmissionEntity
{
    [Key]
    [Column("submission_code")]
    public string SubmissionCode { get; set; } = "";

    [Column("exam_code")]
    public string ExamCode { get; set; } = "";

    [Column("student_pseudo_id")]
    public string StudentPseudoId { get; set; } = "";

    [Column("class_code")]
    public string ClassCode { get; set; } = "";

    [Column("exam_version_code")]
    public string ExamVersionCode { get; set; } = "DEFAULT";

    [Column("submitted_at")]
    public DateTime SubmittedAt { get; set; }

    [Column("raw_score")]
    public double? RawScore { get; set; }

    [Column("max_score")]
    public double MaxScore { get; set; } = 10.0;

    [Column("score_10")]
    public double? Score10 { get; set; }

    [Column("status")]
    public string Status { get; set; } = SubmissionStatuses.Valid;

    [Column("invalid_reason")]
    public string? InvalidReason { get; set; }

    [Column("is_official")]
    public bool IsOfficial { get; set; } = true;

    // --- Các trường mở rộng từ Bộ trắc nghiệm 1.12.0 (KetQua) ---

    [Column("total_questions")]
    public int? TotalQuestions { get; set; }

    [Column("correct_count")]
    public int? CorrectCount { get; set; }

    [Column("wrong_or_partial_count")]
    public int? WrongOrPartialCount { get; set; }

    [Column("blank_count")]
    public int? BlankCount { get; set; }

    [Column("nb_summary")]
    public string? NbSummary { get; set; }

    [Column("th_summary")]
    public string? ThSummary { get; set; }

    [Column("vd_summary")]
    public string? VdSummary { get; set; }

    [Column("vdc_summary")]
    public string? VdcSummary { get; set; }

    [Column("duration_minutes")]
    public int? DurationMinutes { get; set; }

    [Column("elapsed_text")]
    public string? ElapsedText { get; set; }

    [Column("auto_submitted")]
    public bool? AutoSubmitted { get; set; }

    [Column("topics_summary")]
    public string? TopicsSummary { get; set; }

    [Column("evaluation_mode")]
    public string? EvaluationMode { get; set; }

    [Column("bank_name")]
    public string? BankName { get; set; }

    [Column("subject")]
    public string? Subject { get; set; }

    [Column("grade")]
    public string? Grade { get; set; }

    [Column("exam_name")]
    public string? ExamName { get; set; }
}

[Table("submission_answers")]
public class SubmissionAnswerEntity
{
    [Key]
    [Column("id")]
    public long Id { get; set; }

    [Column("submission_code")]
    public string SubmissionCode { get; set; } = "";

    [Column("question_code")]
    public string QuestionCode { get; set; } = "";

    [Column("question_version")]
    public string QuestionVersion { get; set; } = "v1";

    [Column("exam_version_code")]
    public string ExamVersionCode { get; set; } = "DEFAULT";

    [Column("display_order")]
    public int DisplayOrder { get; set; }

    [Column("earned_score")]
    public double EarnedScore { get; set; }

    [Column("max_score")]
    public double MaxScore { get; set; } = 1.0;

    [Column("is_blank")]
    public bool IsBlank { get; set; }

    [Column("is_binary")]
    public bool IsBinary { get; set; } = true;

    // --- Các trường mở rộng từ Bộ trắc nghiệm 1.12.0 (BaiLam) ---

    [Column("question_type")]
    public string? QuestionType { get; set; }

    [Column("cognitive_level")]
    public string? CognitiveLevel { get; set; }

    [Column("topic")]
    public string? Topic { get; set; }

    [Column("question_content")]
    public string? QuestionContent { get; set; }

    [Column("options_text")]
    public string? OptionsText { get; set; }

    [Column("correct_answer")]
    public string? CorrectAnswer { get; set; }

    [Column("student_choice")]
    public string? StudentChoice { get; set; }

    [Column("bank_question_index")]
    public int? BankQuestionIndex { get; set; }
}

/// <summary>
/// Chi tiết các ý a/b/c/d của câu hỏi dạng "Đúng / Sai" trong sheet BaiLam.
/// </summary>
[Table("submission_answer_items")]
public class SubmissionAnswerItemEntity
{
    [Key]
    [Column("id")]
    public long Id { get; set; }

    [Column("submission_answer_id")]
    public long SubmissionAnswerId { get; set; }

    [Column("item_label")]
    public string ItemLabel { get; set; } = "";

    [Column("item_text")]
    public string ItemText { get; set; } = "";

    [Column("expected_value")]
    public string? ExpectedValue { get; set; }

    [Column("student_value")]
    public string? StudentValue { get; set; }

    [Column("is_correct")]
    public bool? IsCorrect { get; set; }
}

/// <summary>
/// Sheet ẩn BaiDangLam: trạng thái phiên làm bài đang diễn ra hoặc bị khóa.
/// KHÔNG lưu Họ và tên plaintext; dùng student_pseudo_id (HMAC-SHA256).
/// </summary>
[Table("in_progress_sessions")]
public class InProgressSessionEntity
{
    [Key]
    [Column("session_key")]
    public string SessionKey { get; set; } = "";

    [Column("exam_code")]
    public string ExamCode { get; set; } = "";

    [Column("student_pseudo_id")]
    public string StudentPseudoId { get; set; } = "";

    [Column("class_code")]
    public string ClassCode { get; set; } = "";

    [Column("started_at")]
    public DateTime? StartedAt { get; set; }

    [Column("last_saved_at")]
    public DateTime? LastSavedAt { get; set; }

    [Column("status")]
    public string? Status { get; set; }

    [Column("elapsed_ms")]
    public long? ElapsedMs { get; set; }

    [Column("duration_minutes")]
    public int? DurationMinutes { get; set; }

    [Column("answered_count")]
    public int? AnsweredCount { get; set; }

    [Column("total_questions")]
    public int? TotalQuestions { get; set; }

    [Column("submission_code")]
    public string? SubmissionCode { get; set; }

    [Column("allow_resume")]
    public string? AllowResume { get; set; }

    [Column("allow_until")]
    public DateTime? AllowUntil { get; set; }

    [Column("extra_minutes")]
    public int? ExtraMinutes { get; set; }

    [Column("raw_state_json")]
    public string? RawStateJson { get; set; }
}

// ============================================================================
// 5. Lịch sử nhập dữ liệu (import_batches)
// ============================================================================

[Table("import_batches")]
public class ImportBatchEntity
{
    [Key]
    [Column("id")]
    public long Id { get; set; }

    [Column("file_name")]
    public string FileName { get; set; } = "";

    [Column("imported_at")]
    public DateTime ImportedAt { get; set; }

    [Column("classes_count")]
    public int ClassesCount { get; set; }

    [Column("students_count")]
    public int StudentsCount { get; set; }

    [Column("exams_count")]
    public int ExamsCount { get; set; }

    [Column("submissions_count")]
    public int SubmissionsCount { get; set; }

    [Column("answers_count")]
    public int AnswersCount { get; set; }

    [Column("source_limitations")]
    public string? SourceLimitations { get; set; }

    // --- Các bộ đếm mở rộng cho Bộ trắc nghiệm 1.12.0 ---

    [Column("banks_imported")]
    public int BanksImported { get; set; }

    [Column("bank_questions_imported")]
    public int BankQuestionsImported { get; set; }

    [Column("specs_imported")]
    public int SpecsImported { get; set; }

    [Column("matrices_imported")]
    public int MatricesImported { get; set; }

    [Column("sessions_imported")]
    public int SessionsImported { get; set; }
}

// ============================================================================
// 6. Siêu dữ liệu ứng dụng (app_metadata)
// ============================================================================

[Table("app_metadata")]
public class AppMetadataEntity
{
    [Key]
    [Column("key")]
    public string Key { get; set; } = "";

    [Column("value")]
    public string Value { get; set; } = "";
}
