-- Chạy sau 001_schema.sql và 002_demo.sql. Sai kết quả sẽ phát sinh lỗi.
DO $$
DECLARE
    first_class record;
    second_class record;
    counts bigint[];
BEGIN
    SELECT * INTO STRICT first_class
    FROM get_score_distribution('DEMO-DE01', 'DEMO-10A1')
    WHERE bucket_index = 9;

    IF ROW(first_class.bucket_label, first_class.student_count, first_class.valid_count,
           first_class.invalid_count, first_class.not_submitted_count, first_class.average_score)
       IS DISTINCT FROM ROW('[9, 10]'::text, 1::bigint, 4::bigint, 1::bigint, 1::bigint, 6.88::numeric) THEN
        RAISE EXCEPTION 'Sai phổ điểm hoặc thống kê lớp 10A1: %', first_class;
    END IF;

    SELECT array_agg(student_count ORDER BY bucket_index) INTO counts
    FROM get_score_distribution('DEMO-DE01', 'DEMO-10A1');

    IF counts IS DISTINCT FROM ARRAY[0, 0, 0, 1, 0, 1, 0, 0, 1, 1]::bigint[] THEN
        RAISE EXCEPTION 'Sai số lượt theo khoảng điểm của lớp 10A1: %', counts;
    END IF;

    SELECT * INTO STRICT second_class
    FROM get_score_distribution('DEMO-DE01', 'DEMO-10A2')
    WHERE bucket_index = 0;

    IF ROW(second_class.student_count, second_class.valid_count, second_class.invalid_count,
           second_class.not_submitted_count, second_class.average_score)
       IS DISTINCT FROM ROW(1::bigint, 1::bigint, 0::bigint, 1::bigint, 0.00::numeric) THEN
        RAISE EXCEPTION 'Sai thống kê lớp 10A2 trên cùng đề: %', second_class;
    END IF;

    IF EXISTS (SELECT 1 FROM get_score_distribution('DEMO-DE01', 'DEMO-10A3')) THEN
        RAISE EXCEPTION 'Không được trả phổ điểm cho lớp chưa được gán đề';
    END IF;
END;
$$;

SELECT * FROM get_score_distribution('DEMO-DE01', 'DEMO-10A1');
