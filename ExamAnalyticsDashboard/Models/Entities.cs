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
}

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
}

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
}
