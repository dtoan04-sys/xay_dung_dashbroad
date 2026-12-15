-- Kỳ vọng: 2 lớp, 60 học sinh, 6 đề, 12 lượt gán đề, 354 lượt nộp.
SELECT
    (SELECT count(*) FROM classes WHERE class_code LIKE 'CSV-%') AS classes,
    (SELECT count(*) FROM students WHERE student_code LIKE 'CSV-%') AS students,
    (SELECT count(*) FROM exams WHERE exam_code LIKE 'CSV-%') AS exams,
    (SELECT count(*) FROM exam_classes WHERE exam_code LIKE 'CSV-%') AS exam_classes,
    count(*) AS submissions,
    count(*) FILTER (WHERE status = 'VALID') AS valid_submissions,
    count(*) FILTER (WHERE status = 'INVALID') AS invalid_submissions
FROM submissions
WHERE submission_code LIKE 'CSV-%';

-- Kỳ vọng: 0 dòng.
SELECT exam_code, student_code, count(*) AS submission_count
FROM submissions
WHERE exam_code LIKE 'CSV-%'
GROUP BY exam_code, student_code
HAVING count(*) > 1;

-- Kỳ vọng: 28 lượt hợp lệ, 1 lượt lỗi, 1 học sinh chưa nộp, điểm trung bình 6.60.
SELECT * FROM get_score_distribution('CSV-DE01', 'CSV-10A1') ORDER BY bucket_index;
