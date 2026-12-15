BEGIN;

CREATE TABLE classes (
    class_code  varchar(30) PRIMARY KEY,
    class_name  varchar(100) NOT NULL,
    school_year varchar(20) NOT NULL
);

CREATE TABLE students (
    student_code varchar(64) PRIMARY KEY,
    class_code   varchar(30) NOT NULL REFERENCES classes (class_code),
    is_active    boolean NOT NULL DEFAULT true,
    UNIQUE (student_code, class_code)
);

CREATE TABLE exams (
    exam_code    varchar(50) PRIMARY KEY,
    exam_name    text NOT NULL,
    exam_type    varchar(50) NOT NULL,
    subject      varchar(100) NOT NULL,
    matrix_group varchar(50),
    exam_date    timestamptz
);

CREATE TABLE exam_classes (
    exam_code    varchar(50) NOT NULL REFERENCES exams (exam_code),
    class_code   varchar(30) NOT NULL REFERENCES classes (class_code),
    scheduled_at timestamptz,
    PRIMARY KEY (exam_code, class_code)
);

CREATE TABLE submissions (
    submission_code varchar(64) PRIMARY KEY,
    exam_code       varchar(50) NOT NULL,
    student_code    varchar(64) NOT NULL,
    class_code      varchar(30) NOT NULL,
    submitted_at    timestamptz NOT NULL,
    score_10        numeric(4, 2) CHECK (score_10 BETWEEN 0 AND 10),
    status          varchar(20) NOT NULL DEFAULT 'VALID',
    FOREIGN KEY (exam_code, class_code) REFERENCES exam_classes (exam_code, class_code),
    FOREIGN KEY (student_code, class_code) REFERENCES students (student_code, class_code),
    UNIQUE (exam_code, student_code),
    CHECK (status IN ('VALID', 'INVALID')),
    CHECK (status <> 'VALID' OR score_10 IS NOT NULL)
);

CREATE FUNCTION get_score_distribution(p_exam_code text, p_class_code text)
RETURNS TABLE (
    bucket_index         integer,
    bucket_label         text,
    student_count        bigint,
    valid_count          bigint,
    invalid_count        bigint,
    not_submitted_count  bigint,
    average_score        numeric
)
LANGUAGE sql
STABLE
AS $$
    WITH exam_class AS (
        SELECT ec.exam_code, ec.class_code
        FROM exam_classes ec
        WHERE ec.exam_code = p_exam_code AND ec.class_code = p_class_code
    ),
    roster AS (
        SELECT s.submission_code, s.status, s.score_10
        FROM exam_class ec
        JOIN students st ON st.class_code = ec.class_code AND st.is_active
        LEFT JOIN submissions s ON s.exam_code = ec.exam_code
                               AND s.class_code = ec.class_code
                               AND s.student_code = st.student_code
    ),
    roster_stats AS (
        SELECT COUNT(*) FILTER (WHERE status = 'VALID') AS valid_count,
               COUNT(*) FILTER (WHERE status = 'INVALID') AS invalid_count,
               COUNT(*) FILTER (WHERE submission_code IS NULL) AS not_submitted_count,
               ROUND(AVG(score_10) FILTER (WHERE status = 'VALID'), 2) AS average_score
        FROM roster
    ),
    histogram AS (
        SELECT LEAST(FLOOR(score_10)::integer, 9) AS bucket_index,
               COUNT(*) AS student_count
        FROM roster
        WHERE status = 'VALID'
        GROUP BY LEAST(FLOOR(score_10)::integer, 9)
    )
    SELECT b.bucket_index,
           CASE WHEN b.bucket_index = 9 THEN '[9, 10]'
                ELSE format('[%s, %s)', b.bucket_index, b.bucket_index + 1)
           END AS bucket_label,
           COALESCE(h.student_count, 0),
           rs.valid_count,
           rs.invalid_count,
           rs.not_submitted_count,
           rs.average_score
    FROM exam_class
    CROSS JOIN generate_series(0, 9) AS b(bucket_index)
    CROSS JOIN roster_stats rs
    LEFT JOIN histogram h ON h.bucket_index = b.bucket_index
    ORDER BY b.bucket_index;
$$;

COMMIT;
