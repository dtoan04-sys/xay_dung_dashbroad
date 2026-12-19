namespace ExamAnalyticsDashboard.Models;

public class ScoreBucketRow
{
    public int BucketIndex { get; set; }
    public string BucketLabel { get; set; } = "";
    public int StudentCount { get; set; }
}

public class DashboardViewModel
{
    public string? SelectedExamCode { get; set; }
    public string? SelectedClassCode { get; set; }

    public List<ExamEntity> Exams { get; set; } = new();
    public List<ClassEntity> Classes { get; set; } = new();
    public List<ScoreBucketRow> Distribution { get; set; } = new();

    public ExamEntity? SelectedExam { get; set; }
    public int AssignedCount { get; set; }
    public int ValidCount { get; set; }
    public int ValidZeroCount { get; set; }
    public int LockedOrInvalidCount { get; set; }
    public int NotSubmittedCount { get; set; }
    public int UnknownCount { get; set; }
    public double? AverageScore { get; set; }
    public double? MedianScore { get; set; }

    public List<StudentScoreRow> StudentRows { get; set; } = new();
    public List<SubmissionSummaryRow> NonValidSubmissions { get; set; } = new();
    public List<string> DataLimitations { get; set; } = new();
    public string? FilterMessage { get; set; }
    public string? ErrorMessage { get; set; }
}

public class StudentScoreRow
{
    public int? StudentOrder { get; set; }
    public string ClassCode { get; set; } = "";
    public string StudentPseudoId { get; set; } = "";
    public double? Score10 { get; set; }
    public string Status { get; set; } = "";
    public string StatusLabel { get; set; } = "";
    public string? Note { get; set; }
    public int? CorrectCount { get; set; }
    public int? TotalQuestions { get; set; }
    public DateTime? SubmittedAt { get; set; }
}

public class SubmissionSummaryRow
{
    public string SubmissionCode { get; set; } = "";
    public string StudentPseudoId { get; set; } = "";
    public string Status { get; set; } = "";
    public string StatusLabel { get; set; } = "";
    public string? InvalidReason { get; set; }
    public double? Score10 { get; set; }
    public DateTime SubmittedAt { get; set; }
}

public class ItemAnalysisViewModel
{
    public string? SelectedExamCode { get; set; }
    public string? SelectedClassCode { get; set; }
    public string? SelectedExamVersion { get; set; }

    public List<ExamEntity> Exams { get; set; } = new();
    public List<ClassEntity> Classes { get; set; } = new();
    public List<string> ExamVersions { get; set; } = new();

    public List<QuestionAnalysisRow> Questions { get; set; } = new();
    public List<string> DataLimitations { get; set; } = new();
    public string? FilterMessage { get; set; }
}

public class DistractorStatRow
{
    public string OptionLabel { get; set; } = "";
    public int Count { get; set; }
    public double Percentage { get; set; }
    public bool IsCorrect { get; set; }
}

public class QuestionAnalysisRow
{
    public string QuestionCode { get; set; } = "";
    public string QuestionVersion { get; set; } = "";
    public string ExamVersionCode { get; set; } = "";
    public int SampleDisplayOrder { get; set; }
    public bool IsBinary { get; set; }
    public double MaxScore { get; set; }
    public int AttemptCount { get; set; }
    public int BlankCount { get; set; }
    public double? DifficultyIndex { get; set; }
    public string DifficultyLabel { get; set; } = "";
    public double? PearsonR { get; set; }
    public int PearsonN { get; set; }
    public string? PearsonUnavailableReason { get; set; }
    public bool IsNegativeDiscrimination => PearsonR.HasValue && PearsonR.Value < 0;

    public string? QuestionContent { get; set; }
    public string? QuestionOptions { get; set; }
    public string? CorrectAnswer { get; set; }
    public string? CognitiveLevel { get; set; }
    public string? Topic { get; set; }
    public bool IsSmallSample => PearsonN > 0 && PearsonN < 20;
    public string DiscriminationLabel { get; set; } = "";
    public List<DistractorStatRow> DistractorStats { get; set; } = new();
}

public class DropAlertViewModel
{
    public string? SelectedSubject { get; set; }
    public string? SelectedEquivalentGroup { get; set; }
    public string? SelectedClassCode { get; set; }
    public bool IsInferredGroup { get; set; }

    public List<string> Subjects { get; set; } = new();
    public List<string> EquivalentGroups { get; set; } = new();
    public List<ClassEntity> Classes { get; set; } = new();

    public List<StudentDropAlertRow> Alerts { get; set; } = new();
    public List<StudentDropAlertRow> MonitoredStudents { get; set; } = new();
    public List<string> DataLimitations { get; set; } = new();
    public string? FilterMessage { get; set; }
}

public class StudentDropAlertRow
{
    public int? StudentOrder { get; set; }
    public string StudentPseudoId { get; set; } = "";
    public string ClassCode { get; set; } = "";
    public string Subject { get; set; } = "";
    public string EquivalentGroup { get; set; } = "";
    public bool IsAlertActive { get; set; }
    public int ValidExamCount { get; set; }
    public int ExcludedAttemptCount { get; set; }
    public string TriggerReason { get; set; } = "";
    public List<DropComparisonStep> History { get; set; } = new();
}

public class DropComparisonStep
{
    public string ExamCode { get; set; } = "";
    public string ExamName { get; set; } = "";
    public DateTime ExamDate { get; set; }
    public double Score10 { get; set; }
    public double[]? BaselineScores { get; set; }
    public double? BaselineAverage { get; set; }
    public double? DropAmount { get; set; }
    public bool IsDropAtLeastOnePoint { get; set; }
    public bool TriggeredAlertHere { get; set; }
}

public class ExcelImportResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = "";
    public string FileName { get; set; } = "";
    public int ClassesUpserted { get; set; }
    public int StudentsUpserted { get; set; }
    public int ExamsUpserted { get; set; }
    public int ExamClassesUpserted { get; set; }
    public int AssignmentsUpserted { get; set; }
    public int SubmissionsUpserted { get; set; }
    public int AnswersUpserted { get; set; }
    public int AnswerItemsUpserted { get; set; }
    public int QuestionBanksUpserted { get; set; }
    public int BankQuestionsUpserted { get; set; }
    public int BankQuestionItemsUpserted { get; set; }
    public int SpecificationsUpserted { get; set; }
    public int ExamMatricesUpserted { get; set; }
    public int InProgressSessionsUpserted { get; set; }
    public int LockedOrInvalidCount { get; set; }
    public int UnknownStatusCount { get; set; }
    public List<string> Errors { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public List<string> SourceLimitations { get; set; } = new();
}

public class ImportPageViewModel
{
    public ExcelImportResult? Result { get; set; }
    public List<ImportBatchEntity> RecentBatches { get; set; } = new();
    public List<BackupFileRow> Backups { get; set; } = new();
    public string DataDirectory { get; set; } = "";
    public bool HasSampleWorkbook { get; set; }
    public string SampleWorkbookPath { get; set; } = "";
    public string? BackupMessage { get; set; }
}

public class BackupFileRow
{
    public string FileName { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public long SizeBytes { get; set; }
}

public class BackupPageViewModel
{
    public string DatabasePath { get; set; } = "";
    public long DatabaseSizeBytes { get; set; }
    public string BackupDirectory { get; set; } = "";
    public List<BackupFileRow> Backups { get; set; } = new();
    public DateTime? LastBackupAt { get; set; }
    public string? BackupMessage { get; set; }
}
