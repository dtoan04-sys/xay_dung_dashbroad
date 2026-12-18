-- ============================================================================
-- EduLens SQLite Database Schema — Bộ trắc nghiệm 1.12.0
-- ============================================================================
-- Khớp trực tiếp với EF Core model (ExamAnalyticsDashboard/Models/Entities.cs
-- và ExamAnalyticsDashboard/Data/AppDbContext.cs) và 9 sheet dữ liệu thực tế
-- trong workbook "Bộ trắc nghiệm 1.12.0":
--   1. NganHangCauHoi  -> question_banks
--   2. NH_<MaNH> (ẩn)  -> bank_questions, bank_question_items
--   3. DacTa           -> specifications
--   4. MaTran          -> exam_matrices
--   5. DanhSachLop     -> classes, students (ẩn danh HMAC-SHA256, không lưu PII)
--   6. DanhSachBai     -> exams, exam_classes, exam_assignments
--   7. KetQua          -> submissions
--   8. BaiLam          -> submission_answers, submission_answer_items
--   9. BaiDangLam (ẩn) -> in_progress_sessions
--   +  Hệ thống        -> import_batches
--
-- NGUYÊN TẮC BẢO MẬT (PRIVACY BY DESIGN):
--   - KHÔNG lưu Họ và tên, Ngày sinh, hay Mã cá nhân dạng plaintext trong bất kỳ
--     bảng nào (students, submissions, in_progress_sessions).
--   - Chỉ lưu mã giả danh một chiều `student_pseudo_id` (HMAC-SHA256).
-- ============================================================================

PRAGMA foreign_keys = ON;

-- ----------------------------------------------------------------------------
-- 1. NGÂN HÀNG CÂU HỎI, ĐẶC TẢ & MA TRẬN
-- ----------------------------------------------------------------------------

-- Sheet: NganHangCauHoi
CREATE TABLE IF NOT EXISTS question_banks (
    bank_code        TEXT    NOT NULL PRIMARY KEY,
    file_name        TEXT    NOT NULL DEFAULT '',
    subject          TEXT    NOT NULL DEFAULT '',
    grade            TEXT    NOT NULL DEFAULT '',
    question_count   INTEGER NOT NULL DEFAULT 0,
    imported_at_text TEXT    NULL,
    data_sheet_name  TEXT    NOT NULL DEFAULT '',
    pending_images   TEXT    NULL
);

-- Sheet ẩn: NH_<MaNH> (ví dụ NH_NHF7XG)
-- question_index là chỉ số 0-based, khớp trực tiếp mảng q trong BaiDangLam.
CREATE TABLE IF NOT EXISTS bank_questions (
    id              INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    bank_code       TEXT    NOT NULL,
    question_index  INTEGER NOT NULL,
    question_number INTEGER NOT NULL,
    topic           TEXT    NOT NULL DEFAULT '',
    part_code       TEXT    NOT NULL DEFAULT '',
    question_type   TEXT    NOT NULL DEFAULT '',
    cognitive_level TEXT    NOT NULL DEFAULT '',
    stem            TEXT    NOT NULL DEFAULT '',
    options_json    TEXT    NULL,
    correct_answer  TEXT    NULL,
    explanation     TEXT    NULL,
    FOREIGN KEY (bank_code) REFERENCES question_banks (bank_code) ON DELETE CASCADE
);

CREATE UNIQUE INDEX IF NOT EXISTS ix_bank_questions_bank_index
    ON bank_questions (bank_code, question_index);

CREATE INDEX IF NOT EXISTS ix_bank_questions_bank_topic_level
    ON bank_questions (bank_code, topic, cognitive_level);

-- Các phương án A/B/C/D hoặc các ý Đúng/Sai a/b/c/d của câu hỏi trong ngân hàng
CREATE TABLE IF NOT EXISTS bank_question_items (
    id               INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    bank_question_id INTEGER NOT NULL,
    item_label       TEXT    NOT NULL DEFAULT '',
    item_text        TEXT    NOT NULL DEFAULT '',
    is_correct       INTEGER NOT NULL DEFAULT 0,
    FOREIGN KEY (bank_question_id) REFERENCES bank_questions (id) ON DELETE CASCADE
);

CREATE UNIQUE INDEX IF NOT EXISTS ix_bank_question_items_qid_label
    ON bank_question_items (bank_question_id, item_label);

-- Sheet: DacTa
CREATE TABLE IF NOT EXISTS specifications (
    id         INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    bank_code  TEXT    NOT NULL,
    topic      TEXT    NOT NULL DEFAULT '',
    chapter    TEXT    NULL,
    req_nb     TEXT    NULL,
    req_th     TEXT    NULL,
    req_vd     TEXT    NULL,
    competency TEXT    NULL,
    FOREIGN KEY (bank_code) REFERENCES question_banks (bank_code) ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS ix_specifications_bank_topic
    ON specifications (bank_code, topic);

-- Sheet: MaTran
CREATE TABLE IF NOT EXISTS exam_matrices (
    id            INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    matrix_name   TEXT    NOT NULL DEFAULT '',
    bank_code     TEXT    NULL,
    bank_name     TEXT    NULL,
    saved_at_text TEXT    NULL,
    matrix_json   TEXT    NULL,
    FOREIGN KEY (bank_code) REFERENCES question_banks (bank_code) ON DELETE SET NULL
);

CREATE INDEX IF NOT EXISTS ix_exam_matrices_bank_code
    ON exam_matrices (bank_code);

CREATE INDEX IF NOT EXISTS ix_exam_matrices_matrix_name
    ON exam_matrices (matrix_name);

-- ----------------------------------------------------------------------------
-- 2. LỚP HỌC & HỌC SINH ẨN DANH (Sheet: DanhSachLop)
-- ----------------------------------------------------------------------------

CREATE TABLE IF NOT EXISTS classes (
    class_code  TEXT NOT NULL PRIMARY KEY,
    class_name  TEXT NOT NULL DEFAULT '',
    school_year TEXT NOT NULL DEFAULT ''
);

-- KHÔNG lưu Họ và tên, Ngày sinh, Mã cá nhân plaintext.
CREATE TABLE IF NOT EXISTS students (
    student_pseudo_id TEXT    NOT NULL PRIMARY KEY,
    class_code        TEXT    NOT NULL DEFAULT '',
    is_active         INTEGER NOT NULL DEFAULT 1,
    student_order     INTEGER NULL,
    has_personal_code INTEGER NOT NULL DEFAULT 0
);

CREATE INDEX IF NOT EXISTS ix_students_class_code
    ON students (class_code);

-- ----------------------------------------------------------------------------
-- 3. ĐỀ KIỂM TRA & PHÂN CÔNG (Sheet: DanhSachBai)
-- ----------------------------------------------------------------------------

CREATE TABLE IF NOT EXISTS exams (
    exam_code                    TEXT    NOT NULL PRIMARY KEY,
    exam_name                    TEXT    NOT NULL DEFAULT '',
    exam_type                    TEXT    NOT NULL DEFAULT '',
    subject                      TEXT    NOT NULL DEFAULT '',
    equivalent_group             TEXT    NULL,
    max_score                    REAL    NOT NULL DEFAULT 10.0,
    exam_date                    TEXT    NULL,
    has_explicit_assignment_list INTEGER NOT NULL DEFAULT 0,
    -- Các cột mở rộng từ Bộ trắc nghiệm 1.12.0 (DanhSachBai)
    status                       TEXT    NULL,
    opened_at                    TEXT    NULL,
    closed_at                    TEXT    NULL,
    bank_code                    TEXT    NULL,
    bank_name                    TEXT    NULL,
    config_summary               TEXT    NULL,
    config_json                  TEXT    NULL,
    duration_minutes             INTEGER NULL,
    tf_scoring_mode              TEXT    NULL,
    max_away_count               INTEGER NULL,
    submitted_count_sheet        INTEGER NULL,
    created_at_text              TEXT    NULL
);

CREATE INDEX IF NOT EXISTS ix_exams_bank_code
    ON exams (bank_code);

CREATE TABLE IF NOT EXISTS exam_classes (
    exam_code    TEXT NOT NULL,
    class_code   TEXT NOT NULL,
    scheduled_at TEXT NULL,
    PRIMARY KEY (exam_code, class_code)
);

CREATE TABLE IF NOT EXISTS exam_assignments (
    exam_code         TEXT NOT NULL,
    student_pseudo_id TEXT NOT NULL,
    class_code        TEXT NOT NULL DEFAULT '',
    PRIMARY KEY (exam_code, student_pseudo_id)
);

-- ----------------------------------------------------------------------------
-- 4. KẾT QUẢ NỘP BÀI, CHI TIẾT CÂU TRẢ LỜI & PHIÊN ĐANG LÀM
-- ----------------------------------------------------------------------------

-- Sheet: KetQua (KHÔNG lưu Họ và tên plaintext)
CREATE TABLE IF NOT EXISTS submissions (
    submission_code        TEXT    NOT NULL PRIMARY KEY,
    exam_code              TEXT    NOT NULL DEFAULT '',
    student_pseudo_id      TEXT    NOT NULL DEFAULT '',
    class_code             TEXT    NOT NULL DEFAULT '',
    exam_version_code      TEXT    NOT NULL DEFAULT 'DEFAULT',
    submitted_at           TEXT    NOT NULL,
    raw_score              REAL    NULL,
    max_score              REAL    NOT NULL DEFAULT 10.0,
    score_10               REAL    NULL,
    status                 TEXT    NOT NULL DEFAULT 'VALID',
    invalid_reason         TEXT    NULL,
    is_official            INTEGER NOT NULL DEFAULT 1,
    -- Các cột mở rộng từ Bộ trắc nghiệm 1.12.0 (KetQua)
    total_questions        INTEGER NULL,
    correct_count          INTEGER NULL,
    wrong_or_partial_count INTEGER NULL,
    blank_count            INTEGER NULL,
    nb_summary             TEXT    NULL,
    th_summary             TEXT    NULL,
    vd_summary             TEXT    NULL,
    vdc_summary            TEXT    NULL,
    duration_minutes       INTEGER NULL,
    elapsed_text           TEXT    NULL,
    auto_submitted         INTEGER NULL,
    topics_summary         TEXT    NULL,
    evaluation_mode        TEXT    NULL,
    bank_name              TEXT    NULL,
    subject                TEXT    NULL,
    grade                  TEXT    NULL,
    exam_name              TEXT    NULL
);

CREATE INDEX IF NOT EXISTS ix_submissions_exam_class_student
    ON submissions (exam_code, class_code, student_pseudo_id);

CREATE INDEX IF NOT EXISTS ix_submissions_student_submitted_at
    ON submissions (student_pseudo_id, submitted_at);

-- Sheet: BaiLam
CREATE TABLE IF NOT EXISTS submission_answers (
    id                  INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    submission_code     TEXT    NOT NULL DEFAULT '',
    question_code       TEXT    NOT NULL DEFAULT '',
    question_version    TEXT    NOT NULL DEFAULT 'v1',
    exam_version_code   TEXT    NOT NULL DEFAULT 'DEFAULT',
    display_order       INTEGER NOT NULL DEFAULT 0,
    earned_score        REAL    NOT NULL DEFAULT 0.0,
    max_score           REAL    NOT NULL DEFAULT 1.0,
    is_blank            INTEGER NOT NULL DEFAULT 0,
    is_binary           INTEGER NOT NULL DEFAULT 1,
    -- Các cột mở rộng từ Bộ trắc nghiệm 1.12.0 (BaiLam)
    question_type       TEXT    NULL,
    cognitive_level     TEXT    NULL,
    topic               TEXT    NULL,
    question_content    TEXT    NULL,
    options_text        TEXT    NULL,
    correct_answer      TEXT    NULL,
    student_choice      TEXT    NULL,
    bank_question_index INTEGER NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS ix_submission_answers_sub_q_ver
    ON submission_answers (submission_code, question_code, question_version);

CREATE INDEX IF NOT EXISTS ix_submission_answers_examver_q_ver
    ON submission_answers (exam_version_code, question_code, question_version);

CREATE INDEX IF NOT EXISTS ix_submission_answers_bank_q_index
    ON submission_answers (bank_question_index);

-- Chi tiết từng ý a/b/c/d cho câu hỏi dạng "Đúng / Sai" trong sheet BaiLam
CREATE TABLE IF NOT EXISTS submission_answer_items (
    id                   INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    submission_answer_id INTEGER NOT NULL,
    item_label           TEXT    NOT NULL DEFAULT '',
    item_text            TEXT    NOT NULL DEFAULT '',
    expected_value       TEXT    NULL,
    student_value        TEXT    NULL,
    is_correct           INTEGER NULL,
    FOREIGN KEY (submission_answer_id) REFERENCES submission_answers (id) ON DELETE CASCADE
);

CREATE UNIQUE INDEX IF NOT EXISTS ix_submission_answer_items_aid_label
    ON submission_answer_items (submission_answer_id, item_label);

-- Sheet ẩn: BaiDangLam (KHÔNG lưu Họ và tên plaintext)
CREATE TABLE IF NOT EXISTS in_progress_sessions (
    session_key       TEXT    NOT NULL PRIMARY KEY,
    exam_code         TEXT    NOT NULL DEFAULT '',
    student_pseudo_id TEXT    NOT NULL DEFAULT '',
    class_code        TEXT    NOT NULL DEFAULT '',
    started_at        TEXT    NULL,
    last_saved_at     TEXT    NULL,
    status            TEXT    NULL,
    elapsed_ms        INTEGER NULL,
    duration_minutes  INTEGER NULL,
    answered_count    INTEGER NULL,
    total_questions   INTEGER NULL,
    submission_code   TEXT    NULL,
    allow_resume      TEXT    NULL,
    allow_until       TEXT    NULL,
    extra_minutes     INTEGER NULL,
    raw_state_json    TEXT    NULL
);

CREATE INDEX IF NOT EXISTS ix_in_progress_sessions_exam_class_student
    ON in_progress_sessions (exam_code, class_code, student_pseudo_id);

CREATE INDEX IF NOT EXISTS ix_in_progress_sessions_submission_code
    ON in_progress_sessions (submission_code);

-- ----------------------------------------------------------------------------
-- 5. LỊCH SỬ NHẬP DỮ LIỆU
-- ----------------------------------------------------------------------------

CREATE TABLE IF NOT EXISTS import_batches (
    id                      INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    file_name               TEXT    NOT NULL DEFAULT '',
    imported_at             TEXT    NOT NULL,
    classes_count           INTEGER NOT NULL DEFAULT 0,
    students_count          INTEGER NOT NULL DEFAULT 0,
    exams_count             INTEGER NOT NULL DEFAULT 0,
    submissions_count       INTEGER NOT NULL DEFAULT 0,
    answers_count           INTEGER NOT NULL DEFAULT 0,
    source_limitations      TEXT    NULL,
    -- Bộ đếm mở rộng cho Bộ trắc nghiệm 1.12.0
    banks_imported          INTEGER NOT NULL DEFAULT 0,
    bank_questions_imported INTEGER NOT NULL DEFAULT 0,
    specs_imported          INTEGER NOT NULL DEFAULT 0,
    matrices_imported       INTEGER NOT NULL DEFAULT 0,
    sessions_imported       INTEGER NOT NULL DEFAULT 0
);
