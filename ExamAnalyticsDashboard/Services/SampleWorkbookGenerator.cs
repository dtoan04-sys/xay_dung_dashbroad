using ClosedXML.Excel;

namespace ExamAnalyticsDashboard.Services;

public static class SampleWorkbookGenerator
{
    public static void GenerateTinHoc10Sample(string outputPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

        using var wb = new XLWorkbook();

        // 1. Tab DanhSachLop
        var wsLop = wb.Worksheets.Add("DanhSachLop");
        WriteRow(wsLop, 1, "MaLop", "TenLop", "NamHoc", "MaHS", "DangHoc");
        int r = 2;
        for (int i = 1; i <= 12; i++)
        {
            var hsCode = $"001{i:00}"; // Có số 0 ở đầu để kiểm chứng giữ nguyên định dạng văn bản
            wsLop.Cell(r, 1).Value = "10A1";
            wsLop.Cell(r, 2).Value = "Lớp 10A1";
            wsLop.Cell(r, 3).Value = "2025-2026";
            wsLop.Cell(r, 4).SetValue(XLCellValue.FromObject(hsCode));
            wsLop.Cell(r, 4).Style.NumberFormat.Format = "@";
            wsLop.Cell(r, 5).Value = 1;
            r++;
        }
        for (int i = 1; i <= 6; i++)
        {
            var hsCode = $"002{i:00}";
            wsLop.Cell(r, 1).Value = "10A2";
            wsLop.Cell(r, 2).Value = "Lớp 10A2";
            wsLop.Cell(r, 3).Value = "2025-2026";
            wsLop.Cell(r, 4).SetValue(XLCellValue.FromObject(hsCode));
            wsLop.Cell(r, 4).Style.NumberFormat.Format = "@";
            wsLop.Cell(r, 5).Value = 1;
            r++;
        }

        // 2. Tab DanhSachBai
        var wsBai = wb.Worksheets.Add("DanhSachBai");
        WriteRow(wsBai, 1, "MaDe", "TenDe", "Lop", "Mon", "NhomTuongDuong", "LoaiBai", "ThangDiem", "NgayThi");
        WriteRow(wsBai, 2, "TIN10-KT01", "Kiểm tra TX1 - Thông tin và xử lý", "10A1, 10A2", "Tin học 10", "TX-15P", "Thường xuyên", 10, "2026-09-10");
        WriteRow(wsBai, 3, "TIN10-KT02", "Kiểm tra TX2 - Biểu diễn dữ liệu", "10A1, 10A2", "Tin học 10", "TX-15P", "Thường xuyên", 10, "2026-09-24");
        WriteRow(wsBai, 4, "TIN10-KT03", "Kiểm tra TX3 - Mạng máy tính", "10A1, 10A2", "Tin học 10", "TX-15P", "Thường xuyên", 10, "2026-10-08");
        WriteRow(wsBai, 5, "TIN10-KT04", "Kiểm tra TX4 - Đạo đức số", "10A1, 10A2", "Tin học 10", "TX-15P", "Thường xuyên", 10, "2026-10-22");
        WriteRow(wsBai, 6, "TIN10-KT05", "Kiểm tra TX5 - Thiết kế đồ họa", "10A1, 10A2", "Tin học 10", "TX-15P", "Thường xuyên", 10, "2026-11-05");
        WriteRow(wsBai, 7, "TIN10-GK01", "Kiểm tra Giữa kỳ I", "10A1", "Tin học 10", "GIUA-KY", "Giữa kỳ", 20, "2026-10-29");

        // 3. Tab DanhSachGiaoBai (tường minh cho TIN10-KT05 lớp 10A1)
        var wsGiao = wb.Worksheets.Add("DanhSachGiaoBai");
        WriteRow(wsGiao, 1, "MaDe", "MaLop", "MaHS");
        r = 2;
        for (int i = 1; i <= 12; i++)
        {
            wsGiao.Cell(r, 1).Value = "TIN10-KT05";
            wsGiao.Cell(r, 2).Value = "10A1";
            wsGiao.Cell(r, 3).SetValue(XLCellValue.FromObject($"001{i:00}"));
            wsGiao.Cell(r, 3).Style.NumberFormat.Format = "@";
            r++;
        }

        // 4. Tab KetQua
        var wsKq = wb.Worksheets.Add("KetQua");
        WriteRow(wsKq, 1, "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "ThangDiem", "TrangThai", "LyDoKhoa", "ThoiDiemNop", "MaPhienBanDe", "LuotChinhThuc");

        // Lịch sử 5 bài TX-15P cho lớp 10A1 (HS 00101 có chuỗi đúng 8 -> 8 -> 8 -> 7 -> 6.5)
        var histories10A1 = new Dictionary<string, (double? Score, string Status, string Reason)[]>
        {
            ["00101"] = new (double?, string, string)[] { (8.0, "VALID", ""), (8.0, "VALID", ""), (8.0, "VALID", ""), (7.0, "VALID", ""), (6.5, "VALID", "") },
            ["00102"] = new (double?, string, string)[] { (8.0, "VALID", ""), (8.0, "VALID", ""), (8.0, "VALID", ""), (6.5, "VALID", ""), (8.0, "VALID", "") },
            ["00103"] = new (double?, string, string)[] { (7.5, "VALID", ""), (7.5, "VALID", ""), (7.5, "VALID", ""), (6.0, "VALID", ""), (5.5, "VALID", "") },
            ["00104"] = new (double?, string, string)[] { (4.0, "VALID", ""), (3.5, "VALID", ""), (4.5, "VALID", ""), (3.5, "VALID", ""), (0.0, "VALID", "") }, // 0 điểm hợp lệ!
            ["00105"] = new (double?, string, string)[] { (7.0, "VALID", ""), (7.5, "VALID", ""), (7.0, "VALID", ""), (7.0, "VALID", ""), (0.0, "LOCKED", "Rời màn hình thi quá 2 lần") }, // Bị khóa!
            ["00106"] = new (double?, string, string)[] { (6.5, "VALID", ""), (6.5, "VALID", ""), (7.0, "VALID", ""), (6.5, "VALID", ""), (0.0, "UNKNOWN", "") }, // Chưa xác định!
            ["00107"] = new (double?, string, string)[] { (9.0, "VALID", ""), (9.5, "VALID", ""), (9.0, "VALID", ""), (9.5, "VALID", ""), (9.5, "VALID", "") },
            ["00108"] = new (double?, string, string)[] { (8.5, "VALID", ""), (8.0, "VALID", ""), (8.5, "VALID", ""), (8.5, "VALID", ""), (9.0, "VALID", "") },
            ["00109"] = new (double?, string, string)[] { (7.0, "VALID", ""), (7.5, "VALID", ""), (7.0, "VALID", ""), (7.5, "VALID", ""), (7.5, "VALID", "") },
            ["00110"] = new (double?, string, string)[] { (6.0, "VALID", ""), (6.5, "VALID", ""), (6.0, "VALID", ""), (6.0, "VALID", ""), (6.5, "VALID", "") },
            ["00111"] = new (double?, string, string)[] { (5.0, "VALID", ""), (5.5, "VALID", ""), (5.0, "VALID", ""), (5.0, "VALID", ""), (5.0, "VALID", "") },
            // 00112: nộp 4 bài đầu, CHƯA NỘP bài TIN10-KT05!
            ["00112"] = new (double?, string, string)[] { (6.5, "VALID", ""), (7.0, "VALID", ""), (6.5, "VALID", ""), (6.5, "VALID", ""), (null, "MISSING", "") }
        };

        string[] txCodes = { "TIN10-KT01", "TIN10-KT02", "TIN10-KT03", "TIN10-KT04", "TIN10-KT05" };
        string[] txDates = { "2026-09-10 08:15", "2026-09-24 08:15", "2026-10-08 08:15", "2026-10-22 08:15", "2026-11-05 08:15" };

        r = 2;
        foreach (var kv in histories10A1)
        {
            for (int e = 0; e < 5; e++)
            {
                var item = kv.Value[e];
                if (item.Status == "MISSING") continue;

                var subCode = $"SUB-{txCodes[e]}-{kv.Key}";
                wsKq.Cell(r, 1).Value = subCode;
                wsKq.Cell(r, 2).Value = txCodes[e];
                wsKq.Cell(r, 3).Value = "10A1";
                wsKq.Cell(r, 4).SetValue(XLCellValue.FromObject(kv.Key));
                wsKq.Cell(r, 4).Style.NumberFormat.Format = "@";
                wsKq.Cell(r, 5).Value = item.Score!.Value;
                wsKq.Cell(r, 6).Value = 10;
                wsKq.Cell(r, 7).Value = item.Status;
                wsKq.Cell(r, 8).Value = item.Reason;
                wsKq.Cell(r, 9).Value = txDates[e];
                wsKq.Cell(r, 10).Value = "DE-A";
                wsKq.Cell(r, 11).Value = 1;
                r++;
            }
        }

        // Thêm bài Giữa kỳ (thang 20) cho 00101 để kiểm chứng quy đổi thang 10 & tách nhóm tương đương
        wsKq.Cell(r, 1).Value = "SUB-TIN10-GK01-00101";
        wsKq.Cell(r, 2).Value = "TIN10-GK01";
        wsKq.Cell(r, 3).Value = "10A1";
        wsKq.Cell(r, 4).SetValue(XLCellValue.FromObject("00101"));
        wsKq.Cell(r, 4).Style.NumberFormat.Format = "@";
        wsKq.Cell(r, 5).Value = 15; // 15/20 = 7.5/10
        wsKq.Cell(r, 6).Value = 20;
        wsKq.Cell(r, 7).Value = "VALID";
        wsKq.Cell(r, 8).Value = "";
        wsKq.Cell(r, 9).Value = "2026-10-29 09:00";
        wsKq.Cell(r, 10).Value = "DE-GK1";
        wsKq.Cell(r, 11).Value = 1;
        r++;

        // Thêm vài lượt lớp 10A2 cho TIN10-KT05
        double[] scores10A2 = { 9.0, 8.0, 7.5, 6.0, 5.5, 4.5 };
        for (int i = 0; i < scores10A2.Length; i++)
        {
            var hs = $"002{i + 1:00}";
            wsKq.Cell(r, 1).Value = $"SUB-TIN10-KT05-{hs}";
            wsKq.Cell(r, 2).Value = "TIN10-KT05";
            wsKq.Cell(r, 3).Value = "10A2";
            wsKq.Cell(r, 4).SetValue(XLCellValue.FromObject(hs));
            wsKq.Cell(r, 4).Style.NumberFormat.Format = "@";
            wsKq.Cell(r, 5).Value = scores10A2[i];
            wsKq.Cell(r, 6).Value = 10;
            wsKq.Cell(r, 7).Value = "VALID";
            wsKq.Cell(r, 8).Value = "";
            wsKq.Cell(r, 9).Value = "2026-11-05 09:30";
            wsKq.Cell(r, 10).Value = "DE-A";
            wsKq.Cell(r, 11).Value = 1;
            r++;
        }

        // 5. Tab BaiLam cho TIN10-KT05 (lớp 10A1, 9 lượt hợp lệ)
        // 6 câu hỏi tổng 10 điểm:
        // Q01 (1.0đ): Ai cũng đúng (p=1.00 -> Pearson không tính được do không có biến thiên)
        // Q02 (2.0đ): Câu phân biệt tốt (r > 0)
        // Q03 (2.0đ): Câu điểm từng phần (0, 0.5, 1.0, 1.5, 2.0), có HS bỏ trống
        // Q04 (2.0đ): Câu có Pearson ÂM (r < 0) - HS điểm cao làm sai, HS điểm thấp làm đúng!
        // Q05 (1.5đ): Câu trung bình, phân biệt tốt
        // Q06 (1.5đ): Câu khó, phân biệt tốt
        var wsBl = wb.Worksheets.Add("BaiLam");
        WriteRow(wsBl, 1, "MaLuotLam", "MaCau", "PhienBanCau", "MaPhienBanDe", "ViTri", "DiemDat", "DiemToiDa", "BoTrong");

        var itemScores = new Dictionary<string, (double Q1, double Q2, double Q3, bool Q3Blank, double Q4, double Q5, double Q6)>
        {
            // HS điểm cao (00107=9.5, 00108=9.0, 00102=8.0, 00109=7.5): làm đúng Q2, Q3, Q5, Q6 nhưng SAI Q4!
            ["SUB-TIN10-KT05-00107"] = (1.0, 2.0, 2.0, false, 0.0, 1.5, 1.5),
            ["SUB-TIN10-KT05-00108"] = (1.0, 2.0, 2.0, false, 0.0, 1.5, 1.5),
            ["SUB-TIN10-KT05-00102"] = (1.0, 2.0, 1.5, false, 0.0, 1.5, 1.5),
            ["SUB-TIN10-KT05-00109"] = (1.0, 2.0, 1.5, false, 0.0, 1.5, 0.0),
            // HS trung bình (00101=6.5, 00110=6.5)
            ["SUB-TIN10-KT05-00101"] = (1.0, 2.0, 1.0, false, 2.0, 0.0, 0.0),
            ["SUB-TIN10-KT05-00110"] = (1.0, 0.0, 1.0, false, 2.0, 1.5, 0.0),
            // HS điểm thấp (00103=5.5, 00111=5.0, 00104=0.0): làm sai Q2, Q5, Q6 nhưng ĐÚNG Q4 (trừ 00104 bỏ trống Q3)
            ["SUB-TIN10-KT05-00103"] = (1.0, 0.0, 0.5, false, 2.0, 0.0, 0.0),
            ["SUB-TIN10-KT05-00111"] = (1.0, 0.0, 0.0, true,  2.0, 0.0, 0.0),
            ["SUB-TIN10-KT05-00104"] = (1.0, 0.0, 0.0, true,  2.0, 0.0, 0.0)
        };

        r = 2;
        foreach (var kv in itemScores)
        {
            var s = kv.Value;
            WriteAnswer(wsBl, r++, kv.Key, "TIN10-Q01", "v1", "DE-A", 1, s.Q1, 1.0, false);
            WriteAnswer(wsBl, r++, kv.Key, "TIN10-Q02", "v1", "DE-A", 2, s.Q2, 2.0, false);
            WriteAnswer(wsBl, r++, kv.Key, "TIN10-Q03", "v1", "DE-A", 3, s.Q3, 2.0, s.Q3Blank);
            WriteAnswer(wsBl, r++, kv.Key, "TIN10-Q04", "v1", "DE-A", 4, s.Q4, 2.0, false);
            WriteAnswer(wsBl, r++, kv.Key, "TIN10-Q05", "v1", "DE-A", 5, s.Q5, 1.5, false);
            WriteAnswer(wsBl, r++, kv.Key, "TIN10-Q06", "v1", "DE-A", 6, s.Q6, 1.5, false);
        }

        foreach (var ws in wb.Worksheets)
            ws.Columns().AdjustToContents();

        wb.SaveAs(outputPath);
    }

    private static void WriteRow(IXLWorksheet ws, int row, params object[] values)
    {
        for (int i = 0; i < values.Length; i++)
            ws.Cell(row, i + 1).SetValue(XLCellValue.FromObject(values[i]));
    }

    private static void WriteAnswer(IXLWorksheet ws, int row, string subCode, string qCode, string qVer, string examVer, int order, double earned, double max, bool isBlank)
    {
        ws.Cell(row, 1).Value = subCode;
        ws.Cell(row, 2).Value = qCode;
        ws.Cell(row, 3).Value = qVer;
        ws.Cell(row, 4).Value = examVer;
        ws.Cell(row, 5).Value = order;
        ws.Cell(row, 6).Value = earned;
        ws.Cell(row, 7).Value = max;
        ws.Cell(row, 8).Value = isBlank ? 1 : 0;
    }
}
