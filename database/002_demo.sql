-- Dữ liệu giả lập để chạy trên cơ sở dữ liệu demo.
BEGIN;

INSERT INTO classes (class_code, class_name, school_year)
VALUES ('DEMO-10A1', '10A1', '2026-2027'),
       ('DEMO-10A2', '10A2', '2026-2027')
ON CONFLICT (class_code) DO NOTHING;

INSERT INTO students (student_code, class_code)
VALUES ('DEMO-HS01', 'DEMO-10A1'),
       ('DEMO-HS02', 'DEMO-10A1'),
       ('DEMO-HS03', 'DEMO-10A1'),
       ('DEMO-HS04', 'DEMO-10A1'),
       ('DEMO-HS05', 'DEMO-10A1'),
       ('DEMO-HS06', 'DEMO-10A1'),
       ('DEMO-HS07', 'DEMO-10A2'),
       ('DEMO-HS08', 'DEMO-10A2')
ON CONFLICT (student_code) DO NOTHING;

INSERT INTO exams (exam_code, exam_name, exam_type, subject, matrix_group, exam_date)
VALUES ('DEMO-DE01', 'Kiểm tra Tin học 10', '15P', 'Tin học', 'TIN10-TX',
        '2026-12-14 08:00:00+07')
ON CONFLICT (exam_code) DO NOTHING;

INSERT INTO exam_classes (exam_code, class_code, scheduled_at)
VALUES ('DEMO-DE01', 'DEMO-10A1', '2026-12-14 08:00:00+07'),
       ('DEMO-DE01', 'DEMO-10A2', '2026-12-14 09:00:00+07')
ON CONFLICT (exam_code, class_code) DO NOTHING;

INSERT INTO submissions
    (submission_code, exam_code, student_code, class_code, submitted_at, score_10, status)
VALUES ('DEMO-B01', 'DEMO-DE01', 'DEMO-HS01', 'DEMO-10A1', '2026-12-14 08:10:00+07', 10.00, 'VALID'),
       ('DEMO-B02', 'DEMO-DE01', 'DEMO-HS02', 'DEMO-10A1', '2026-12-14 08:11:00+07',  8.75, 'VALID'),
       ('DEMO-B03', 'DEMO-DE01', 'DEMO-HS03', 'DEMO-10A1', '2026-12-14 08:12:00+07',  5.00, 'VALID'),
       ('DEMO-B04', 'DEMO-DE01', 'DEMO-HS04', 'DEMO-10A1', '2026-12-14 08:13:00+07',  3.75, 'VALID'),
       ('DEMO-B06', 'DEMO-DE01', 'DEMO-HS06', 'DEMO-10A1', '2026-12-14 08:14:00+07',  NULL, 'INVALID'),
       ('DEMO-B07', 'DEMO-DE01', 'DEMO-HS07', 'DEMO-10A2', '2026-12-14 09:11:00+07',  0.00, 'VALID')
ON CONFLICT (submission_code) DO NOTHING;

COMMIT;
