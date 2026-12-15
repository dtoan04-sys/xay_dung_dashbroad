using Npgsql;
using NpgsqlTypes;

namespace ExamAnalytics.Import;

internal static class PostgreSqlImporter
{
    public static async Task<int> ImportAsync(NpgsqlDataSource dataSource, CsvImportData data)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var batch = new NpgsqlBatch(connection, transaction);

        foreach (var schoolClass in data.Classes.OrderBy(row => row.Code, StringComparer.Ordinal))
            Add(batch, UpsertClass, schoolClass.Code, schoolClass.Name, schoolClass.SchoolYear);

        foreach (var student in data.Students.OrderBy(row => row.Code, StringComparer.Ordinal))
            Add(batch, UpsertStudent, student.Code, student.ClassCode);

        foreach (var exam in data.Exams.OrderBy(row => row.Code, StringComparer.Ordinal))
            Add(batch, UpsertExam, exam.Code, exam.Name, exam.Type, exam.Subject, exam.MatrixGroup, exam.ExamDate);

        foreach (var assignment in data.ExamClasses.OrderBy(row => row.ExamCode, StringComparer.Ordinal)
                     .ThenBy(row => row.ClassCode, StringComparer.Ordinal))
            Add(batch, UpsertExamClass, assignment.ExamCode, assignment.ClassCode, assignment.ScheduledAt);

        foreach (var submission in data.Submissions.OrderBy(row => row.Code, StringComparer.Ordinal))
            Add(batch, UpsertSubmission, submission.Code, submission.ExamCode, submission.StudentCode,
                submission.ClassCode, submission.SubmittedAt, submission.Score, submission.Status);

        if (batch.BatchCommands.Count == 0)
            return 0;

        var changed = await batch.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
        return changed;
    }

    private static void Add(NpgsqlBatch batch, string sql, params object?[] values)
    {
        var command = new NpgsqlBatchCommand(sql);
        foreach (var value in values)
        {
            var parameter = value is null
                ? new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Numeric, Value = DBNull.Value }
                : new NpgsqlParameter { Value = value };
            command.Parameters.Add(parameter);
        }

        batch.BatchCommands.Add(command);
    }

    private const string UpsertClass = """
        INSERT INTO classes (class_code, class_name, school_year)
        VALUES ($1, $2, $3)
        ON CONFLICT (class_code) DO UPDATE SET
            class_name = EXCLUDED.class_name,
            school_year = EXCLUDED.school_year
        WHERE (classes.class_name, classes.school_year)
            IS DISTINCT FROM (EXCLUDED.class_name, EXCLUDED.school_year)
        """;

    private const string UpsertStudent = """
        INSERT INTO students (student_code, class_code)
        VALUES ($1, $2)
        ON CONFLICT (student_code) DO UPDATE SET
            class_code = EXCLUDED.class_code
        WHERE students.class_code IS DISTINCT FROM EXCLUDED.class_code
        """;

    private const string UpsertExam = """
        INSERT INTO exams (exam_code, exam_name, exam_type, subject, matrix_group, exam_date)
        VALUES ($1, $2, $3, $4, $5, $6)
        ON CONFLICT (exam_code) DO UPDATE SET
            exam_name = EXCLUDED.exam_name,
            exam_type = EXCLUDED.exam_type,
            subject = EXCLUDED.subject,
            matrix_group = EXCLUDED.matrix_group,
            exam_date = EXCLUDED.exam_date
        WHERE (exams.exam_name, exams.exam_type, exams.subject, exams.matrix_group, exams.exam_date)
            IS DISTINCT FROM (EXCLUDED.exam_name, EXCLUDED.exam_type, EXCLUDED.subject, EXCLUDED.matrix_group,
                EXCLUDED.exam_date)
        """;

    private const string UpsertExamClass = """
        INSERT INTO exam_classes (exam_code, class_code, scheduled_at)
        VALUES ($1, $2, $3)
        ON CONFLICT (exam_code, class_code) DO UPDATE SET
            scheduled_at = EXCLUDED.scheduled_at
        WHERE exam_classes.scheduled_at IS DISTINCT FROM EXCLUDED.scheduled_at
        """;

    private const string UpsertSubmission = """
        INSERT INTO submissions (submission_code, exam_code, student_code, class_code, submitted_at, score_10, status)
        VALUES ($1, $2, $3, $4, $5, $6, $7)
        ON CONFLICT (submission_code) DO UPDATE SET
            exam_code = EXCLUDED.exam_code,
            student_code = EXCLUDED.student_code,
            class_code = EXCLUDED.class_code,
            submitted_at = EXCLUDED.submitted_at,
            score_10 = EXCLUDED.score_10,
            status = EXCLUDED.status
        WHERE (submissions.exam_code, submissions.student_code, submissions.class_code,
               submissions.submitted_at, submissions.score_10, submissions.status)
            IS DISTINCT FROM (EXCLUDED.exam_code, EXCLUDED.student_code, EXCLUDED.class_code,
                EXCLUDED.submitted_at, EXCLUDED.score_10, EXCLUDED.status)
        """;
}
