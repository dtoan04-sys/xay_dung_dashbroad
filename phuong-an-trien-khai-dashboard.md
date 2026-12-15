# Phương án triển khai Dashboard phân tích kết quả kiểm tra

- **Công nghệ lựa chọn:** PostgreSQL, C# ASP.NET Core MVC, EF Core + Npgsql
- **Nguồn dữ liệu demo:** Câu hỏi Tin học 10 (`Ngan hang cau hoi - Ban day du`), giả lập 2 lớp, 60 học sinh, 6 bài kiểm tra (CSV theo cấu trúc các tab Google Sheets, bổ sung `DanhSachLop` và `ChiTietDe`).
- **Định hướng triển khai thật:** Chạy nội bộ trong hệ thống trường, sử dụng mã học sinh ẩn danh ổn định và loại bỏ thông tin định danh khỏi kho phân tích.

---

## Phân biệt: Đã biết từ nguồn vs. Giả định cần kiểm chứng

| Nhóm | Đã biết từ cấu trúc nguồn | Giả định cần kiểm chứng với thầy / file Word |
| --- | --- | --- |
| **Định danh đề & bài** | `Mã đề` định danh đề; `Mã bài` nối 1 lượt nộp (`KetQua`) với nhiều dòng trả lời (`BaiLam`). | Một `Mã đề` có thể gán cho nhiều lớp (tách bảng `exam_classes` để hỗ trợ 2 lớp làm chung 6 đề). Cần xác nhận thêm: 1 HS có được nộp lại cùng 1 `Mã đề` nhiều lần không. |
| **Câu hỏi & điểm tối đa** | `BaiLam` có `Câu`, `Dạng`, `Mức độ`, `Chủ đề`, `Nội dung câu`, `Đáp án đúng`, `Học sinh chọn`, `Điểm câu`, nhưng **chưa có `Mã câu` ổn định** và chưa có cột `Điểm tối đa của câu`. | Bản giả lập bổ sung `ChiTietDe` (`Mã đề`, `Mã câu`, `Thứ tự`, `Điểm tối đa`) để xác định câu được giao và phát hiện thiếu dòng trả lời trong `BaiLam`. Khi lên nguồn thật cần đối chiếu lại xem Apps Script có xuất được cấu hình này không. |
| **Chưa nộp, không hợp lệ & bỏ trống** | Google Sheets mẫu đã có tab `DanhSachLop`; `KetQua` ghi các lượt có nộp bài; `BaiLam` ghi các câu trong lượt nộp đó. | Dùng `DanhSachLop` để đếm riêng **chưa nộp** và **đã nộp nhưng không hợp lệ** (`status <> 'VALID'`). Với câu hỏi: **bỏ trống** thì có dòng trong `BaiLam` (`Học sinh chọn` rỗng, `Điểm câu = 0`); nếu câu có trong `ChiTietDe` mà thiếu dòng trong `BaiLam` (đối với đề cố định) thì coi là lỗi nhập liệu. |
| **Ma trận tương đương** | `DanhSachBai` có `Loại`, `Lớp`, `Mã NH`. | Để so sánh 3 bài liền kề cùng môn và **cùng ma trận tương đương** (ví dụ: các bài kiểm tra thường xuyên hệ số 1), cần thêm quy ước nhóm bài tương đương (ví dụ `MaNhomMaTran` hoặc quy ước theo `Môn` + `Loại`). |

---

## 1. Phương án triển khai

### Luồng dữ liệu tổng thể

```text
[Google Sheets / CSV (DanhSachLop, DanhSachBai, ChiTietDe, KetQua, BaiLam, NganHangCauHoi)]
        │  (1) Đọc & chuẩn hóa, kiểm tra kiểu dữ liệu
        ▼
[C# ETL Importer Service] ──► [Bảng Staging / Transaction PostgreSQL]
                                      │  (2) Upsert an toàn (Idempotent)
                                      ▼
                        [PostgreSQL Core Schema]
                                      │  (3) SQL Views / Truy vấn tổng hợp
                                      ▼
               [ASP.NET Core MVC + EF Core (Npgsql)]
                ├── Service tính Cảnh báo tụt điểm (C#)
                └── Controller truyền ViewModel ra Razor View + Chart.js
```

### Phân chia trách nhiệm

- **PostgreSQL:** Lưu trữ chuẩn hóa (3NF), đảm bảo toàn vẹn khóa ngoại, chống trùng lặp khi nhập lại CSV (`UNIQUE` constraints), và xử lý giao dịch (Transaction) để `KetQua` và `BaiLam` không bao giờ lệch nhau.
- **SQL (Views / Raw SQL qua Dapper hoặc EF Core `SqlQuery`):** Chịu trách nhiệm tổng hợp nặng trên tập dữ liệu lớn: gom nhóm phổ điểm `/10`, tính độ khó $p$, tính tương quan Pearson $r$ cho độ phân biệt.
- **C# (ASP.NET Core MVC):**
  - **ETL Service:** Đọc CSV, tách thông tin định danh (nếu có), sinh mã ẩn danh, validate dòng lỗi và ghi vào PostgreSQL trong 1 transaction.
  - **Analytics Service:** Chạy logic chuỗi thời gian cho **Cảnh báo tụt điểm** (vì logic cửa sổ trượt theo từng học sinh + giải thích lý do bằng text rất dễ viết, dễ unit test ở tầng C#).
- **Giao diện (Razor Views + Chart.js):** Lọc theo Lớp / Bài kiểm tra, vẽ biểu đồ cột phổ điểm, bảng phân tích câu hỏi có tô màu cảnh báo tương quan âm, và danh sách học sinh có dấu hiệu tụt điểm kèm biểu đồ đường lịch sử điểm.

### Thứ tự triển khai để sớm demo được Phổ điểm

1. **Bước 1:** Tạo schema PostgreSQL cốt lõi (`classes`, `students`, `exams`, `exam_classes`, `submissions`).
2. **Bước 2:** Sinh dữ liệu CSV giả lập cho 2 lớp, 60 học sinh, 6 bài (gồm `DanhSachLop`, `DanhSachBai`, `KetQua` để có điểm `/10`).
3. **Bước 3:** Viết C# Console/Service nhập CSV vào PostgreSQL + chạy SQL tính phổ điểm.
4. **Bước 4:** Dựng trang MVC đầu tiên hiển thị bộ lọc `Lớp / Bài kiểm tra` + biểu đồ phổ điểm Chart.js (mốc kiểm chứng đầu tiên với thầy).
5. **Bước 5:** Mở rộng dữ liệu `BaiLam`, `NganHangCauHoi`, bổ sung SQL phân tích câu hỏi và logic C# cảnh báo tụt điểm.

---

## 2. Thiết kế cơ sở dữ liệu (PostgreSQL)

### Sơ đồ ERD

```mermaid
erDiagram
    question_banks ||--o{ questions : "chứa"
    classes ||--o{ students : "gồm"
    exams ||--o{ exam_classes : "gán cho"
    classes ||--o{ exam_classes : "làm đề"
    question_banks ||--o{ exams : "tham chiếu"
    exams ||--o{ exam_questions : "cấu thành"
    questions ||--o{ exam_questions : "xuất hiện trong"
    exams ||--o{ submissions : "có lượt nộp"
    students ||--o{ submissions : "nộp bài"
    submissions ||--o{ submission_answers : "chi tiết"
    questions ||--o{ submission_answers : "được trả lời"

    question_banks {
        text bank_code PK
        text file_name
        text subject
        int grade_level
        int total_questions
    }
    questions {
        bigserial question_id PK
        text stable_question_code UK
        text bank_code FK
        text question_type
        text cognitive_level
        text topic
        text content_text
        text content_hash
        text correct_answer
    }
    classes {
        text class_code PK
        text class_name
        text school_year
    }
    students {
        text student_code PK
        text class_code FK
        boolean is_active
    }
    exams {
        text exam_code PK
        text exam_name
        text exam_type
        text subject
        text matrix_group
        text bank_code FK
        timestamptz exam_date
    }
    exam_classes {
        text exam_code PK, FK
        text class_code PK, FK
        timestamptz scheduled_at
    }
    exam_questions {
        text exam_code PK, FK
        bigint question_id PK, FK
        int question_order
        numeric max_score
    }
    submissions {
        text submission_code PK
        text exam_code FK
        text student_code FK
        text class_code FK
        timestamptz submitted_at
        numeric score_10
        text status
    }
    submission_answers {
        text submission_code PK, FK
        bigint question_id PK, FK
        int question_order_in_attempt
        text student_answer
        boolean is_blank
        numeric earned_score
    }
```

### Giải thích các bảng & cách xử lý `Mã câu` + `Điểm tối đa`

- **`question_banks` & `questions`:** Lưu ngân hàng câu hỏi và từng câu hỏi chuẩn hóa.
- **`exams` & `exam_classes`:** Tách quan hệ nhiều-nhiều giữa đề và lớp qua `exam_classes` để một `Mã đề` có thể dùng chung cho cả 2 lớp và lọc kết quả theo từng lớp.
- **`exam_questions`:** Nhập từ `ChiTietDe`, lưu **`question_order` (thứ tự câu trong đề)** và **`max_score` (điểm tối đa của câu theo từng đề)**. Nhờ tách bảng này, cùng một câu hỏi có thể dùng lại ở nhiều đề với thang điểm khác nhau mà không bị trùng lặp dữ liệu câu hỏi.
- **`classes` & `students`:** Nhập từ `DanhSachLop`, lưu danh sách lớp và mã học sinh ẩn danh (`student_code`, ví dụ sinh từ `SHA256(ma_hs_goc + salt)`). Có bảng `students` theo lớp mới tách bạch được **học sinh chưa nộp** và **lượt nộp không hợp lệ**.
- **`submissions` & `submission_answers`:** Lưu lượt nộp (`KetQua`) và chi tiết câu trả lời (`BaiLam`).

**Cách cấp `Mã câu` ổn định:**

- *Trong bộ giả lập:* Khi trích xuất file Word `Ngan hang cau hoi - Ban day du`, cấp mã theo quy tắc `TIN10_<ChuDe>_<SoThuTu>` (ví dụ `TIN10_CD1_001`) và lưu vào cả tab `NganHangCauHoi` lẫn `BaiLam`.
- *Khi nhập nguồn thật:* Nếu Apps Script chưa có cột `Mã câu`, đối chiếu tạm bằng `(Mã NH + SHA256(chuẩn hóa Nội dung câu + Dạng + Đáp án đúng))`. Tuy nhiên cách này sẽ gãy nếu giáo viên sửa câu chữ trong đề. **Trường cần bổ sung cho nguồn thật:** Yêu cầu Apps Script ghi thêm cột `Mã câu gốc` (ID dòng hoặc ID câu trong ngân hàng) vào cả tab `BaiLam` và lúc tạo đề.

### PostgreSQL DDL cho các bảng cốt lõi

```sql
CREATE TABLE question_banks (
    bank_code       VARCHAR(50) PRIMARY KEY,
    file_name       TEXT NOT NULL,
    subject         VARCHAR(100) NOT NULL,
    grade_level     SMALLINT NOT NULL,
    total_questions INT
);

CREATE TABLE questions (
    question_id          BIGSERIAL PRIMARY KEY,
    stable_question_code VARCHAR(80) UNIQUE NOT NULL,
    bank_code            VARCHAR(50) NOT NULL REFERENCES question_banks(bank_code),
    question_type        VARCHAR(30) NOT NULL, -- 'MCQ', 'TRUE_FALSE_PARTIAL'
    cognitive_level      VARCHAR(50),          -- 'NB', 'TH', 'VD', 'VDC'
    topic                TEXT,
    content_text         TEXT NOT NULL,
    content_hash         CHAR(64) NOT NULL,
    correct_answer       TEXT NOT NULL,
    UNIQUE (bank_code, content_hash)
);

CREATE TABLE classes (
    class_code  VARCHAR(30) PRIMARY KEY,
    class_name  VARCHAR(100) NOT NULL,
    school_year VARCHAR(20) NOT NULL
);

CREATE TABLE students (
    student_code VARCHAR(64) PRIMARY KEY, -- Đã ẩn danh (hash/surrogate)
    class_code   VARCHAR(30) NOT NULL REFERENCES classes(class_code),
    is_active    BOOLEAN NOT NULL DEFAULT TRUE
);

CREATE TABLE exams (
    exam_code    VARCHAR(50) PRIMARY KEY,
    exam_name    TEXT NOT NULL,
    exam_type    VARCHAR(50) NOT NULL,    -- '15P', '45P', 'HK'
    subject      VARCHAR(100) NOT NULL,
    matrix_group VARCHAR(50),             -- Nhóm đề có ma trận tương đương
    bank_code    VARCHAR(50) REFERENCES question_banks(bank_code),
    exam_date    TIMESTAMPTZ
);

CREATE TABLE exam_classes (
    exam_code    VARCHAR(50) NOT NULL REFERENCES exams(exam_code) ON DELETE CASCADE,
    class_code   VARCHAR(30) NOT NULL REFERENCES classes(class_code),
    scheduled_at TIMESTAMPTZ,
    PRIMARY KEY (exam_code, class_code)
);

CREATE TABLE exam_questions (
    exam_code      VARCHAR(50) NOT NULL REFERENCES exams(exam_code) ON DELETE CASCADE,
    question_id    BIGINT NOT NULL REFERENCES questions(question_id),
    question_order INT NOT NULL,
    max_score      NUMERIC(5,2) NOT NULL CHECK (max_score > 0),
    PRIMARY KEY (exam_code, question_id),
    UNIQUE (exam_code, question_order)
);

CREATE TABLE submissions (
    submission_code VARCHAR(64) PRIMARY KEY, -- Từ cột 'Mã bài'
    exam_code       VARCHAR(50) NOT NULL REFERENCES exams(exam_code),
    student_code    VARCHAR(64) NOT NULL REFERENCES students(student_code),
    class_code      VARCHAR(30) NOT NULL REFERENCES classes(class_code),
    submitted_at    TIMESTAMPTZ NOT NULL,
    score_10        NUMERIC(4,2) NOT NULL CHECK (score_10 >= 0 AND score_10 <= 10),
    status          VARCHAR(20) NOT NULL DEFAULT 'VALID', -- 'VALID', 'INVALID'
    UNIQUE (exam_code, student_code) -- Mỗi HS chỉ có 1 lượt hợp lệ chính thức cho 1 mã đề
);

CREATE TABLE submission_answers (
    submission_code           VARCHAR(64) NOT NULL REFERENCES submissions(submission_code) ON DELETE CASCADE,
    question_id               BIGINT NOT NULL REFERENCES questions(question_id),
    question_order_in_attempt INT NOT NULL,
    student_answer            TEXT,
    is_blank                  BOOLEAN NOT NULL DEFAULT FALSE,
    earned_score              NUMERIC(5,2) NOT NULL CHECK (earned_score >= 0),
    PRIMARY KEY (submission_code, question_id)
);
```

---

## 3. Quy trình ETL (CSV $\rightarrow$ PostgreSQL)

### Ánh xạ cột CSV sang PostgreSQL

- `DanhSachLop.csv` $\rightarrow$ `classes` (`Lớp`, `Năm học`) và `students` (`Mã HS` qua hàm băm/ẩn danh $\rightarrow$ `student_code`, `Lớp` $\rightarrow$ `class_code`).
- `DanhSachBai.csv` $\rightarrow$ `exams` (`Mã đề`, `Tên bài`, `Loại`, `Môn`, `Mã NH`) và `exam_classes` (`Mã đề`, `Lớp` — hỗ trợ 1 đề gán cho 1 hoặc nhiều lớp).
- `ChiTietDe.csv` $\rightarrow$ `exam_questions` (`Mã đề` $\rightarrow$ `exam_code`, `Mã câu` $\rightarrow$ `question_id`, `Thứ tự` $\rightarrow$ `question_order`, `Điểm tối đa` $\rightarrow$ `max_score`).
- `NganHangCauHoi.csv` $\rightarrow$ `question_banks`.
- `KetQua.csv` $\rightarrow$ `submissions` (`Mã bài` $\rightarrow$ `submission_code`, `Mã HS` qua hàm băm/ẩn danh $\rightarrow$ `student_code`, `Điểm (/10)` $\rightarrow$ `score_10`).
- `BaiLam.csv` $\rightarrow$ `questions` (tạo mới nếu chưa có) và `submission_answers` (`Mã bài`, `Mã câu`, `Học sinh chọn`, `Điểm câu`).

### Quy tắc làm sạch & xử lý dữ liệu lỗi

- **Chuẩn hóa số thực & thời gian:** Đổi dấu `,` sang `.` ở các cột điểm (`8,0` $\rightarrow$ `8.0`); parse `Thời gian nộp` về UTC (`TIMESTAMPTZ`).
- **Kiểm tra miền giá trị:** Nếu `Điểm (/10) < 0` hoặc `> 10`, hoặc `Điểm câu > max_score` (tra từ `ChiTietDe`): ghi nhận vào bảng log lỗi (`etl_errors`) và đánh dấu lượt nộp đó là `INVALID`.
- **Phân biệt bỏ trống vs thiếu dòng trả lời:** Nếu dòng có trong `BaiLam` nhưng `Học sinh chọn` rỗng/whitespace $\rightarrow$ `student_answer = NULL`, `is_blank = TRUE`, `earned_score = 0`. Nếu câu đã được cấu hình giao trong `ChiTietDe` (`exam_questions`) cho đề cố định mà thiếu dòng tương ứng trong `BaiLam` của một lượt nộp $\rightarrow$ ghi nhận lỗi nhập liệu (`etl_errors`) và đánh dấu lượt nộp `INVALID` thay vì âm thầm bỏ qua.

### Chống nhân đôi (Idempotency) & Chống lệch tổng/chi tiết

- **Chống nhân đôi khi chạy lại cùng bộ CSV:** Dùng `INSERT ... ON CONFLICT (...) DO UPDATE SET ...` (Upsert) trên các khóa chính tự nhiên (`exam_code`, `submission_code`, `(submission_code, question_id)`). Nhập lại nhiều lần vẫn giữ nguyên số lượng bản ghi.
- **Chống lệch giữa `KetQua` và `BaiLam` khi lỗi giữa chừng:**
  1. Bọc toàn bộ quá trình nhập 1 đợt (4 file CSV) trong **một Database Transaction duy nhất** (`BEGIN ... COMMIT`, lỗi ở bất kỳ dòng nào thì `ROLLBACK` toàn bộ).
  2. Trước khi `COMMIT`, chạy một câu kiểm tra chéo ngay trong transaction: đối chiếu `submissions.score_10` với điểm quy đổi từ `SUM(submission_answers.earned_score)` và kiểm tra mọi `submission_answers` đều có `submission_code` cha hợp lệ.

---

## 4. Truy vấn mẫu, mã giả C# và kiểm thử

### SQL 1: Tính Phổ điểm `/10` (xử lý mốc `10.0`, tách riêng chưa nộp và không hợp lệ)

```sql
WITH buckets AS (
    SELECT gs AS bucket_idx,
           CASE WHEN gs = 9 THEN '[9, 10]'
                ELSE '[' || gs || ', ' || (gs + 1) || ')'
           END AS bucket_label
    FROM generate_series(0, 9) AS gs
),
all_subs AS (
    SELECT s.submission_code, s.student_code, s.score_10, s.status,
           LEAST(FLOOR(s.score_10)::int, 9) AS bucket_idx
    FROM submissions s
    JOIN exam_classes ec ON ec.exam_code = s.exam_code AND ec.class_code = s.class_code
    WHERE s.exam_code = @exam_code
      AND s.class_code = @class_code
),
valid_subs AS (
    SELECT * FROM all_subs WHERE status = 'VALID'
),
roster_stats AS (
    SELECT
        (SELECT COUNT(*) FROM students st
         WHERE st.class_code = @class_code AND st.is_active = TRUE) AS total_students,
        (SELECT COUNT(*) FROM valid_subs) AS valid_count,
        (SELECT COUNT(*) FROM all_subs WHERE status <> 'VALID') AS invalid_count,
        (SELECT COUNT(DISTINCT student_code) FROM all_subs) AS submitted_student_count,
        (SELECT ROUND(AVG(score_10), 2) FROM valid_subs) AS avg_score
)
SELECT b.bucket_label,
       COUNT(v.submission_code) AS student_count,
       r.valid_count,
       r.invalid_count,
       (r.total_students - r.submitted_student_count) AS not_submitted_count,
       r.avg_score
FROM buckets b
LEFT JOIN valid_subs v ON b.bucket_idx = v.bucket_idx
CROSS JOIN roster_stats r
GROUP BY b.bucket_idx, b.bucket_label, r.valid_count, r.invalid_count, r.total_students, r.submitted_student_count, r.avg_score
ORDER BY b.bucket_idx;
```

### SQL 2: Phân tích câu hỏi (Độ khó & Độ phân biệt Pearson với tổng phần còn lại)

Công thức `AVG(sa.earned_score / eq.max_score)` dùng chung được cho cả câu nhị phân (`max_score = 1`, `earned_score` là `0` hoặc `1`) và câu có điểm từng phần.

```sql
WITH valid_answers AS (
    SELECT
        sa.submission_code,
        sa.question_id,
        sa.earned_score,
        eq.max_score,
        eq.question_order,
        SUM(sa.earned_score) OVER (PARTITION BY sa.submission_code) AS total_raw_score
    FROM submission_answers sa
    JOIN submissions s ON s.submission_code = sa.submission_code
    JOIN exam_questions eq ON eq.exam_code = s.exam_code AND eq.question_id = sa.question_id
    WHERE s.exam_code = @exam_code
      AND s.status = 'VALID'
),
item_with_rest AS (
    SELECT
        question_id,
        question_order,
        max_score,
        earned_score,
        (total_raw_score - earned_score) AS rest_score
    FROM valid_answers
)
SELECT
    i.question_order,
    q.stable_question_code,
    q.question_type,
    COUNT(*) AS sample_size,
    ROUND(AVG(i.earned_score / i.max_score), 4) AS difficulty_index,
    ROUND(CORR(i.earned_score, i.rest_score)::numeric, 4) AS discrimination_pearson,
    CASE
        WHEN COUNT(*) < 2 THEN 'IT_MAU'
        WHEN STDDEV_POP(i.earned_score) = 0 OR STDDEV_POP(i.rest_score) = 0 THEN 'KHONG_BIEN_THIEN'
        WHEN CORR(i.earned_score, i.rest_score) < 0 THEN 'CAN_XEM_LAI_AM'
        ELSE 'BINH_THUONG'
    END AS review_flag
FROM item_with_rest i
JOIN questions q ON q.question_id = i.question_id
GROUP BY i.question_id, i.question_order, q.stable_question_code, q.question_type
ORDER BY i.question_order;
```

### Mã giả C# cho Cảnh báo tụt điểm (tách trạng thái hiện tại và lịch sử cảnh báo)

```csharp
public EarlyWarningResult EvaluateStudentWarning(
    string studentCode,
    List<SubmissionPoint> orderedValidSubmissions) // Đã lọc cùng Môn & matrix_group, sắp theo thời gian tăng dần
{
    int consecutiveDrops = 0;
    bool isCurrentlyAlerting = false;
    string? currentReason = null;
    var triggeredExams = new List<string>();
    var historyLogs = new List<string>();

    for (int i = 0; i < orderedValidSubmissions.Count; i++)
    {
        var current = orderedValidSubmissions[i];
        if (i < 3)
        {
            historyLogs.Add($"{current.ExamCode}: {current.Score10:0.0} (Chưa đủ 3 bài trước đó)");
            continue;
        }

        // Trung bình 3 bài hợp lệ ngay trước đó
        decimal prev3Avg = (orderedValidSubmissions[i - 1].Score10
                          + orderedValidSubmissions[i - 2].Score10
                          + orderedValidSubmissions[i - 3].Score10) / 3m;

        decimal diff = current.Score10 - prev3Avg;
        if (diff <= -1.0m)
        {
            consecutiveDrops++;
            if (consecutiveDrops >= 2)
            {
                isCurrentlyAlerting = true;
                triggeredExams.Add(current.ExamCode);
                currentReason = $"Điểm thấp hơn >= 1.0 so với TB 3 bài trước ở {consecutiveDrops} lần liên tiếp (tại {current.ExamCode}: {current.Score10:0.0} vs TB {prev3Avg:0.00})";
            }
            historyLogs.Add($"{current.ExamCode}: {current.Score10:0.0} (Giảm {Math.Abs(diff):0.00} so với TB 3 bài trước = {prev3Avg:0.00} -> Lần {consecutiveDrops})");
        }
        else
        {
            consecutiveDrops = 0;
            isCurrentlyAlerting = false; // Thoát trạng thái cảnh báo hiện tại, nhưng vẫn giữ lịch sử triggeredExams
            currentReason = null;
            historyLogs.Add($"{current.ExamCode}: {current.Score10:0.0} (Bình thường, TB 3 bài trước = {prev3Avg:0.00})");
        }
    }

    return new EarlyWarningResult(
        IsCurrentlyAlerting: isCurrentlyAlerting,
        CurrentReason: currentReason,
        AlertHistoryExams: triggeredExams,
        Logs: historyLogs);
}
```

### Bộ dữ liệu nhỏ tính tay & các ca kiểm tra quan trọng

Giả sử đề `DE_01` có 3 câu (`Q1` nhị phân 1đ, `Q2` từng phần 2đ, `Q3` nhị phân 1đ; tổng gốc = 4đ) và lớp có 5 HS (`HS01..HS04` nộp bài, `HS05` vắng):

| Học sinh | Q1 (1đ) | Q2 (2đ) | Q3 (1đ) | Tổng gốc (/4) | Điểm (/10) | Ghi chú kiểm tra |
| --- | --- | --- | --- | --- | --- | --- |
| `HS01` | 1.0 | 2.0 | 1.0 | 4.0 | **10.00** | Điểm đúng 10 vào `[9, 10]` |
| `HS02` | 1.0 | 1.5 | 1.0 | 3.5 | 8.75 | Vào `[8, 9)` |
| `HS03` | 0.0 | 1.0 | 1.0 | 2.0 | 5.00 | Vào `[5, 6)` |
| `HS04` | 0.0 | 0.5 | 1.0 | 1.5 | 3.75 | Vào `[3, 4)` |
| `HS05` | - | - | - | - | - | Chưa nộp (`not_submitted_count = 1`) |

**Kết quả kỳ vọng (đã kiểm chứng tính tay trên dữ liệu mẫu; truy vấn SQL sẽ chạy thử trên PostgreSQL ở Mốc 1):**

- **Phổ điểm:** `valid_count = 4`, `invalid_count = 0`, `not_submitted_count = 1`, `avg_score = 6.88` (`27.5 / 4`).
- **Phân tích câu hỏi:**
  - `Q1` (nhị phân): $p = 0.50$; điểm phần còn lại = `[3.0, 2.5, 2.0, 1.5]` $\rightarrow r = 1.0 / \sqrt{1.25} \approx 0.8944$ (`BINH_THUONG`).
  - `Q2` (từng phần): $p = 0.625$; điểm phần còn lại = `[2.0, 2.0, 1.0, 1.0]` $\rightarrow r = 1.0 / \sqrt{1.25} \approx 0.8944$ (`BINH_THUONG`).
  - `Q3` (không biến thiên): $p = 1.00$; điểm mọi HS đều là `1.0` $\rightarrow$ `discrimination_pearson = NULL`, `review_flag = 'KHONG_BIEN_THIEN'`.
- **Cảnh báo tụt điểm (`8,0 → 8,0 → 8,0 → 6,8 → 6,3 → 8,0`):**
  - Bài 1–3: chưa đủ 3 bài trước $\rightarrow$ không cảnh báo.
  - Bài 4 (`6,8`): TB 3 bài trước = `8,0`, chênh `-1,2 <= -1,0` $\rightarrow$ `consecutiveDrops = 1` (chưa bật).
  - Bài 5 (`6,3`): TB 3 bài trước (`8,0; 8,0; 6,8`) = `7,6`, chênh `-1,3 <= -1,0` $\rightarrow$ `consecutiveDrops = 2` $\rightarrow$ **Bật cảnh báo tại bài 5** (`IsCurrentlyAlerting = true`, ghi `Bài 5` vào `AlertHistoryExams`).
  - Bài 6 (`8,0`): TB 3 bài trước (`8,0; 6,8; 6,3`) = `7,03`, chênh `+0,97 > -1,0` $\rightarrow$ `consecutiveDrops = 0`, **thoát cảnh báo hiện tại** (`IsCurrentlyAlerting = false`), nhưng `Bài 5` vẫn còn trong `AlertHistoryExams`.

---

## 5. Các mốc bàn giao & hướng dẫn Mốc 1

| Mốc | Nội dung chính | Đầu ra kiểm chứng được |
| --- | --- | --- |
| **Mốc 1 (Tuần 1–2)** | Chốt schema, dựng PostgreSQL, sinh CSV giả lập (60 HS, 2 lớp, 6 bài), viết ETL nhập CSV & chạy truy vấn Phổ điểm. | Chạy được bộ CSV giả lập vào DB không lỗi, chạy SQL Phổ điểm khớp số liệu tính tay. |
| **Mốc 2 (Tuần 3)** | Xây dựng ASP.NET Core MVC + EF Core/Npgsql cho màn hình Phổ điểm & Bộ lọc Lớp/Bài. | Demo web hiển thị biểu đồ phổ điểm, số lượt nộp, điểm TB, số vắng. |
| **Mốc 3 (Tuần 4)** | Triển khai màn hình Phân tích câu hỏi (độ khó, độ phân biệt Pearson, đánh dấu câu âm/không biến thiên). | Bảng phân tích câu hỏi chạy đúng trên 6 bài giả lập + pass các test case biên. |
| **Mốc 4 (Tuần 5)** | Triển khai Cảnh báo tụt điểm, bộ test kiểm chứng và tài liệu bàn giao/quy trình ẩn danh khi lên hệ thống thật. | Demo đầy đủ 3 chức năng + kịch bản kiểm thử tự động/tính tay. |

### Hướng dẫn chi tiết để hoàn thành Mốc 1

1. **Khởi tạo PostgreSQL:** Cài PostgreSQL (hoặc chạy Docker `postgres:16`), tạo database `exam_analytics` và chạy file DDL ở Mục 2.
2. **Tạo dự án ASP.NET Core MVC:** Chạy `dotnet new mvc -n ExamAnalyticsDashboard`, cài thêm gói `Npgsql.EntityFrameworkCore.PostgreSQL` và `CsvHelper`.
3. **Chuẩn bị CSV giả lập từ file Word:** Trích xuất khoảng 30–40 câu Tin học 10 ra `NganHangCauHoi.csv`, sinh danh sách 60 HS vào `DanhSachLop.csv`, sinh 6 bài vào `DanhSachBai.csv` và `ChiTietDe.csv` (mỗi bài gán cho cả 2 lớp qua `exam_classes`), rồi viết một hàm C# nhỏ sinh ngẫu nhiên (gài sẵn 3–4 HS có chuỗi `8,0 → 8,0 → 8,0 → 6,8 → 6,3 → 8,0`) ra `KetQua.csv` và `BaiLam.csv`.
4. **Chạy ETL & kiểm chứng:** Gọi hàm nhập CSV trong transaction, sau đó mở pgAdmin hoặc `psql` chạy **SQL 1 (Phổ điểm)** và **SQL 2 (Phân tích câu hỏi)** trên tập dữ liệu nhỏ tính tay ở Mục 4 để xác nhận kết quả khớp 100% trước khi làm giao diện.

---

## Đoạn trình bày ~1 phút báo cáo với thầy

> *"Thưa thầy, về dự án Dashboard phân tích kết quả kiểm tra, em đã khảo sát 4 tab dữ liệu từ Google Sheets và đề xuất phương án dùng **PostgreSQL** kết hợp **ASP.NET Core MVC (EF Core/Npgsql)**. Về cấu trúc dữ liệu, vì tab `BaiLam` hiện chưa có `Mã câu` ổn định và `Điểm tối đa` theo từng đề, em thiết kế thêm bảng trung gian `exam_questions` để quản lý thứ tự và điểm tối đa của từng câu theo đề, đồng thời đề xuất bổ sung mã câu gốc khi xuất từ Apps Script.*
>
> *Quy trình nhập CSV sẽ chạy trong một Transaction có cơ chế Upsert để nhập lại không bị trùng dữ liệu và không lệch giữa tổng điểm với chi tiết bài làm. Về mặt nghiệp vụ, phần Phân tích câu hỏi dùng công thức độ khó chuẩn hóa theo điểm tối đa và tương quan Pearson với tổng điểm các câu còn lại; Phổ điểm sẽ phân biệt rõ học sinh vắng và câu bỏ trống; còn Cảnh báo tụt điểm sẽ so sánh với trung bình 3 bài hợp lệ liền kề trước đó.*
>
> *Trong Mốc 1, em sẽ dựng CSDL, tạo bộ dữ liệu giả lập Tin học 10 gồm 2 lớp, 60 học sinh, 6 bài kiểm tra, và kiểm chứng trước các truy vấn phổ điểm bằng bộ test tính tay trước khi lên giao diện ạ."*
