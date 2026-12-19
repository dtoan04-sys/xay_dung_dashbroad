using System.Text.Json;
using ExamAnalyticsDashboard.Models;
using ExamAnalyticsDashboard.Tests.TestHelpers;
using Microsoft.EntityFrameworkCore;

namespace ExamAnalyticsDashboard.Tests;

public class ExcelImportServiceTests
{
    private const string SampleWorkbookFileName = "DuLieuMau_Chuan1.12.0_5Lop_3Khoi_5De.xlsx";

    [Fact]
    public async Task Import_ValidZeroScore_PreservedAsValidCountAndValidZeroCount()
    {
        using var scope = new TestDatabaseScope();

        using var wbStream = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop",
                new[] { "MaLop", "TenLop", "NamHoc", "MaHS", "STT", "DangHoc" },
                new object?[][]
                {
                    new object?[] { "10A1", "Lớp 10A1", "2025-2026", "HS001", 1, 1 },
                    new object?[] { "10A1", "Lớp 10A1", "2025-2026", "HS002", 2, 1 },
                    new object?[] { "10A1", "Lớp 10A1", "2025-2026", "HS003", 3, 1 }
                })
            .AddSheet("DanhSachBai",
                new[] { "MaDe", "TenDe", "Lop", "Mon", "NhomTuongDuong", "LoaiBai", "ThangDiem", "NgayThi" },
                new object?[][]
                {
                    new object?[] { "KT01", "Kiểm tra TX1", "10A1", "Tin học 10", "TX-15P", "Thường xuyên", 10, "2026-10-01" }
                })
            .AddSheet("KetQua",
                new[] { "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "ThangDiem", "TrangThai", "LyDoKhoa", "ThoiDiemNop", "LuotChinhThuc" },
                new object?[][]
                {
                    new object?[] { "SUB-01", "KT01", "10A1", "HS001", 0.0, 10, "VALID", "", "2026-10-01 08:15", 1 },
                    new object?[] { "SUB-02", "KT01", "10A1", "HS002", 8.0, 10, "VALID", "", "2026-10-01 08:15", 1 }
                    // HS003 did not submit
                })
            .ToMemoryStream();

        using (var db = scope.CreateContext())
        {
            var importService = scope.CreateImportService(db);
            var result = await importService.ImportWorkbookAsync(wbStream, "valid_zero.xlsx", replaceExisting: true);
            Assert.True(result.Success, string.Join(" | ", result.Errors));
            Assert.Equal(2, result.SubmissionsUpserted);
            Assert.Equal(0, result.LockedOrInvalidCount);
            Assert.Equal(0, result.UnknownStatusCount);
        }

        using (var verifyDb = scope.CreateContext())
        {
            var analytics = scope.CreateAnalyticsService(verifyDb);
            var vm = await analytics.GetScoreDistributionAsync("KT01", "10A1");

            Assert.Equal(3, vm.AssignedCount);
            Assert.Equal(2, vm.ValidCount);
            Assert.Equal(1, vm.ValidZeroCount);
            Assert.Equal(0, vm.LockedOrInvalidCount);
            Assert.Equal(1, vm.NotSubmittedCount);
            Assert.Equal(0, vm.UnknownCount);
            Assert.Equal(vm.AssignedCount, vm.ValidCount + vm.LockedOrInvalidCount + vm.NotSubmittedCount + vm.UnknownCount);

            Assert.Equal(1, vm.Distribution[0].StudentCount); // [0, 1) includes valid zero
            Assert.Equal(1, vm.Distribution[8].StudentCount); // [8, 9) includes 8.0
            Assert.Equal(2, vm.Distribution.Sum(b => b.StudentCount));
            Assert.NotNull(vm.AverageScore);
            Assert.Equal(4.0, vm.AverageScore!.Value, 4);
        }
    }

    [Fact]
    public async Task Import_LockedZeroScore_In1_12_0_EvalMode_ClassifiedAsLockedAndExcludedFromDistribution()
    {
        using var scope = new TestDatabaseScope();

        // Bộ trắc nghiệm 1.12.0 KetQua format: no TrangThai column; uses Cách đánh giá containing "BỊ KHÓA 0 điểm"
        using var wbStream = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop",
                new[] { "Lớp", "STT", "Mã học sinh" },
                new object?[][]
                {
                    new object?[] { "10A1", 1, "HS001" },
                    new object?[] { "10A1", 2, "HS002" }
                })
            .AddSheet("DanhSachBai",
                new[] { "Mã đề", "Tên bài", "Lớp", "Môn", "Loại", "Ngày tạo" },
                new object?[][]
                {
                    new object?[] { "KT01", "Kiểm tra số 1", "10A1", "Tin học 10", "Kiểm tra lấy điểm", "2026-10-01" }
                })
            .AddSheet("KetQua",
                new[] { "Mã bài", "Mã đề", "Lớp", "Mã học sinh", "Điểm (/10)", "Cách đánh giá", "Thời điểm nộp" },
                new object?[][]
                {
                    new object?[] { "SUB-LOCK", "KT01", "10A1", "10A1|HS001", 0.0, "Kiểm tra - BỊ KHÓA 0 điểm (rời màn hình 3 lần)", "2026-10-01 08:10" },
                    new object?[] { "SUB-OK", "KT01", "10A1", "10A1|HS002", 7.5, "Kiểm tra lấy điểm", "2026-10-01 08:15" }
                })
            .ToMemoryStream();

        using (var db = scope.CreateContext())
        {
            var result = await scope.CreateImportService(db).ImportWorkbookAsync(wbStream, "locked_1120.xlsx");
            Assert.True(result.Success, string.Join(" | ", result.Errors));
            Assert.Equal(1, result.LockedOrInvalidCount);
        }

        using (var verifyDb = scope.CreateContext())
        {
            var lockedSub = await verifyDb.Submissions.SingleAsync(s => s.SubmissionCode == "SUB-LOCK");
            Assert.Equal(SubmissionStatuses.Locked, lockedSub.Status);
            Assert.False(string.IsNullOrWhiteSpace(lockedSub.InvalidReason));

            var vm = await scope.CreateAnalyticsService(verifyDb).GetScoreDistributionAsync("KT01", "10A1");
            Assert.Equal(2, vm.AssignedCount);
            Assert.Equal(1, vm.ValidCount);
            Assert.Equal(0, vm.ValidZeroCount);
            Assert.Equal(1, vm.LockedOrInvalidCount);
            Assert.Equal(0, vm.NotSubmittedCount);
            Assert.Equal(0, vm.UnknownCount);
            Assert.Equal(vm.AssignedCount, vm.ValidCount + vm.LockedOrInvalidCount + vm.NotSubmittedCount + vm.UnknownCount);

            // Locked zero MUST be excluded from [0, 1) bucket and from mean score
            Assert.Equal(0, vm.Distribution[0].StudentCount);
            Assert.Equal(1, vm.Distribution.Sum(b => b.StudentCount));
            Assert.Equal(7.5, vm.AverageScore!.Value, 4);
            Assert.Single(vm.NonValidSubmissions);
            Assert.Equal(SubmissionStatuses.Locked, vm.NonValidSubmissions[0].Status);
        }
    }

    [Fact]
    public async Task Import_LockedZeroScore_ExplicitStatus_ClassifiedAsLockedAndExcludedFromDistribution()
    {
        using var scope = new TestDatabaseScope();

        using var wbStream = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop",
                new[] { "MaLop", "MaHS", "STT" },
                new object?[][]
                {
                    new object?[] { "10A1", "HS001", 1 },
                    new object?[] { "10A1", "HS002", 2 }
                })
            .AddSheet("DanhSachBai",
                new[] { "MaDe", "TenDe", "Lop", "Mon", "ThangDiem", "NgayThi" },
                new object?[][]
                {
                    new object?[] { "KT01", "Kiểm tra TX1", "10A1", "Tin học 10", 10, "2026-10-01" }
                })
            .AddSheet("KetQua",
                new[] { "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "TrangThai", "LyDoKhoa" },
                new object?[][]
                {
                    new object?[] { "SUB-L1", "KT01", "10A1", "HS001", 0.0, "LOCKED", "BỊ KHÓA 0 điểm" },
                    new object?[] { "SUB-V1", "KT01", "10A1", "HS002", 9.0, "VALID", "" }
                })
            .ToMemoryStream();

        using (var db = scope.CreateContext())
        {
            var result = await scope.CreateImportService(db).ImportWorkbookAsync(wbStream, "locked_explicit.xlsx");
            Assert.True(result.Success, string.Join(" | ", result.Errors));
        }

        using (var verifyDb = scope.CreateContext())
        {
            var vm = await scope.CreateAnalyticsService(verifyDb).GetScoreDistributionAsync("KT01", "10A1");
            Assert.Equal(1, vm.ValidCount);
            Assert.Equal(0, vm.ValidZeroCount);
            Assert.Equal(1, vm.LockedOrInvalidCount);
            Assert.Equal(0, vm.Distribution[0].StudentCount);
            Assert.Equal(9.0, vm.AverageScore!.Value, 4);
        }
    }

    [Fact]
    public async Task Import_VietnameseDecimalScores_ParsedAccurately()
    {
        using var scope = new TestDatabaseScope();

        using var wbStream = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop",
                new[] { "MaLop", "MaHS" },
                new object?[][]
                {
                    new object?[] { "10A1", "HS001" },
                    new object?[] { "10A1", "HS002" }
                })
            .AddSheet("DanhSachBai",
                new[] { "MaDe", "TenDe", "Lop", "Mon", "ThangDiem", "NgayThi" },
                new object?[][]
                {
                    new object?[] { "KT01", "Kiểm tra thập phân", "10A1", "Tin học 10", 10, "2026-10-01" }
                })
            .AddSheet("KetQua",
                new[] { "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "ThangDiem", "TrangThai" },
                new object?[][]
                {
                    new object?[] { "SUB-1", "KT01", "10A1", "HS001", "0,25", "10", "VALID" },
                    new object?[] { "SUB-2", "KT01", "10A1", "HS002", "8,75", "10", "VALID" }
                })
            .AddSheet("BaiLam",
                new[] { "MaLuotLam", "MaCau", "ViTri", "DiemDat", "DiemToiDa" },
                new object?[][]
                {
                    new object?[] { "SUB-1", "Q1", 1, "0,25", "1,0" },
                    new object?[] { "SUB-2", "Q1", 1, "0,5", "1,0" }
                })
            .ToMemoryStream();

        using (var db = scope.CreateContext())
        {
            var result = await scope.CreateImportService(db).ImportWorkbookAsync(wbStream, "vn_decimal.xlsx");
            Assert.True(result.Success, string.Join(" | ", result.Errors));
        }

        using (var verifyDb = scope.CreateContext())
        {
            var sub1 = await verifyDb.Submissions.SingleAsync(s => s.SubmissionCode == "SUB-1");
            var sub2 = await verifyDb.Submissions.SingleAsync(s => s.SubmissionCode == "SUB-2");
            Assert.Equal(0.25, sub1.RawScore!.Value, 6);
            Assert.Equal(0.25, sub1.Score10!.Value, 6);
            Assert.Equal(8.75, sub2.RawScore!.Value, 6);
            Assert.Equal(8.75, sub2.Score10!.Value, 6);

            var ans1 = await verifyDb.SubmissionAnswers.SingleAsync(a => a.SubmissionCode == "SUB-1");
            var ans2 = await verifyDb.SubmissionAnswers.SingleAsync(a => a.SubmissionCode == "SUB-2");
            Assert.Equal(0.25, ans1.EarnedScore, 6);
            Assert.Equal(0.5, ans2.EarnedScore, 6);
        }
    }

    [Fact]
    public async Task Import_OutOfRangeScore_RejectedWithErrorAndFullRollback()
    {
        using var scope = new TestDatabaseScope();

        // Step 1: Seed valid baseline data
        using (var validStream = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop", new[] { "MaLop", "MaHS" }, new object?[][]
            {
                new object?[] { "10A1", "HS001" }
            })
            .AddSheet("DanhSachBai", new[] { "MaDe", "TenDe", "Lop", "Mon", "ThangDiem", "NgayThi" }, new object?[][]
            {
                new object?[] { "KT-BASE", "Đề gốc", "10A1", "Tin học 10", 10, "2026-09-01" }
            })
            .AddSheet("KetQua", new[] { "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "ThangDiem", "TrangThai" }, new object?[][]
            {
                new object?[] { "SUB-BASE", "KT-BASE", "10A1", "HS001", 8.0, 10, "VALID" }
            })
            .ToMemoryStream())
        {
            using var db = scope.CreateContext();
            var seedRes = await scope.CreateImportService(db).ImportWorkbookAsync(validStream, "base.xlsx");
            Assert.True(seedRes.Success, string.Join(" | ", seedRes.Errors));
        }

        // Step 2: Attempt to import invalid workbook with score 11 on scale 10
        using (var invalidStream = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop", new[] { "MaLop", "MaHS" }, new object?[][]
            {
                new object?[] { "10A1", "HS001" },
                new object?[] { "10A1", "HS002" }
            })
            .AddSheet("DanhSachBai", new[] { "MaDe", "TenDe", "Lop", "Mon", "ThangDiem", "NgayThi" }, new object?[][]
            {
                new object?[] { "KT-BAD", "Đề lỗi điểm", "10A1", "Tin học 10", 10, "2026-10-01" }
            })
            .AddSheet("KetQua", new[] { "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "ThangDiem", "TrangThai" }, new object?[][]
            {
                new object?[] { "SUB-OK2", "KT-BAD", "10A1", "HS001", 7.0, 10, "VALID" },
                new object?[] { "SUB-BAD", "KT-BAD", "10A1", "HS002", 11.0, 10, "VALID" }
            })
            .ToMemoryStream())
        {
            using var db = scope.CreateContext();
            var badRes = await scope.CreateImportService(db).ImportWorkbookAsync(invalidStream, "out_of_range.xlsx", replaceExisting: false);
            Assert.False(badRes.Success);
            Assert.NotEmpty(badRes.Errors);
            Assert.Contains(badRes.Errors, e => e.Contains("11") && e.Contains("10"));
        }

        // Step 3: Verify full rollback — only original baseline row exists
        using (var verifyDb = scope.CreateContext())
        {
            var exams = await verifyDb.Exams.ToListAsync();
            var subs = await verifyDb.Submissions.ToListAsync();
            Assert.Single(exams);
            Assert.Equal("KT-BASE", exams[0].ExamCode);
            Assert.Single(subs);
            Assert.Equal("SUB-BASE", subs[0].SubmissionCode);
        }
    }

    [Fact]
    public async Task Import_DuplicateOfficialSubmissionsInSameWorkbook_Rejected()
    {
        using var scope = new TestDatabaseScope();

        using var wbStream = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop", new[] { "MaLop", "MaHS" }, new object?[][]
            {
                new object?[] { "10A1", "HS001" }
            })
            .AddSheet("DanhSachBai", new[] { "MaDe", "TenDe", "Lop", "Mon", "ThangDiem", "NgayThi" }, new object?[][]
            {
                new object?[] { "KT01", "Kiểm tra 1", "10A1", "Tin học 10", 10, "2026-10-01" }
            })
            .AddSheet("KetQua", new[] { "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "TrangThai", "LuotChinhThuc" }, new object?[][]
            {
                new object?[] { "SUB-01", "KT01", "10A1", "HS001", 7.0, "VALID", 1 },
                new object?[] { "SUB-02", "KT01", "10A1", "HS001", 9.0, "VALID", 1 }
            })
            .ToMemoryStream();

        using (var db = scope.CreateContext())
        {
            var result = await scope.CreateImportService(db).ImportWorkbookAsync(wbStream, "dup_same_wb.xlsx");
            Assert.False(result.Success);
            Assert.NotEmpty(result.Errors);
            Assert.Contains(result.Errors, e => e.Contains("KT01") && e.Contains("Chính thức", StringComparison.OrdinalIgnoreCase));
        }

        using (var verifyDb = scope.CreateContext())
        {
            Assert.Equal(0, await verifyDb.Submissions.CountAsync());
        }
    }

    [Fact]
    public async Task Import_DuplicateOfficialSubmissionAcrossSequentialIncrementalImports_RejectedAndDbConsistent()
    {
        using var scope = new TestDatabaseScope();

        // First incremental import: HS001 submits SUB-001 (official = 1) for KT01
        using (var wb1 = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop", new[] { "MaLop", "MaHS" }, new object?[][]
            {
                new object?[] { "10A1", "HS001" },
                new object?[] { "10A1", "HS002" }
            })
            .AddSheet("DanhSachBai", new[] { "MaDe", "TenDe", "Lop", "Mon", "ThangDiem", "NgayThi" }, new object?[][]
            {
                new object?[] { "KT01", "Kiểm tra TX1", "10A1", "Tin học 10", 10, "2026-10-01" }
            })
            .AddSheet("KetQua", new[] { "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "TrangThai", "LuotChinhThuc" }, new object?[][]
            {
                new object?[] { "SUB-001", "KT01", "10A1", "HS001", 8.0, "VALID", 1 }
            })
            .ToMemoryStream())
        {
            using var db1 = scope.CreateContext();
            var res1 = await scope.CreateImportService(db1).ImportWorkbookAsync(wb1, "batch1.xlsx", replaceExisting: false);
            Assert.True(res1.Success, string.Join(" | ", res1.Errors));
        }

        // Second incremental import (replaceExisting: false):
        // Same (KT01, HS001) official submission with a DIFFERENT SubmissionCode (SUB-002),
        // plus another student HS002 (SUB-003) to verify atomic rollback of the whole second batch.
        using (var wb2 = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop", new[] { "MaLop", "MaHS" }, new object?[][]
            {
                new object?[] { "10A1", "HS001" },
                new object?[] { "10A1", "HS002" }
            })
            .AddSheet("DanhSachBai", new[] { "MaDe", "TenDe", "Lop", "Mon", "ThangDiem", "NgayThi" }, new object?[][]
            {
                new object?[] { "KT01", "Kiểm tra TX1", "10A1", "Tin học 10", 10, "2026-10-01" }
            })
            .AddSheet("KetQua", new[] { "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "TrangThai", "LuotChinhThuc" }, new object?[][]
            {
                new object?[] { "SUB-002", "KT01", "10A1", "HS001", 9.5, "VALID", 1 },
                new object?[] { "SUB-003", "KT01", "10A1", "HS002", 7.0, "VALID", 1 }
            })
            .ToMemoryStream())
        {
            using var db2 = scope.CreateContext();
            var res2 = await scope.CreateImportService(db2).ImportWorkbookAsync(wb2, "batch2_dup.xlsx", replaceExisting: false);
            Assert.False(res2.Success);
            Assert.NotEmpty(res2.Errors);
            Assert.Contains(res2.Errors, e => e.Contains("KT01", StringComparison.OrdinalIgnoreCase));
        }

        // Verify DB consistency: still ONLY SUB-001 (score 8.0), ValidCount == 1 (NOT inflated to 2!)
        using (var verifyDb = scope.CreateContext())
        {
            var subs = await verifyDb.Submissions.ToListAsync();
            Assert.Single(subs);
            Assert.Equal("SUB-001", subs[0].SubmissionCode);
            Assert.Equal(8.0, subs[0].Score10!.Value, 4);

            var vm = await scope.CreateAnalyticsService(verifyDb).GetScoreDistributionAsync("KT01", "10A1");
            Assert.Equal(2, vm.AssignedCount);
            Assert.Equal(1, vm.ValidCount);
            Assert.Equal(1, vm.NotSubmittedCount);
            Assert.Equal(0, vm.LockedOrInvalidCount);
            Assert.Equal(0, vm.UnknownCount);
            Assert.Equal(vm.AssignedCount, vm.ValidCount + vm.LockedOrInvalidCount + vm.NotSubmittedCount + vm.UnknownCount);
        }
    }

    [Fact]
    public async Task Import_SameSubmissionCodeAcrossSequentialIncrementalImports_AllowsIdempotentUpsert()
    {
        using var scope = new TestDatabaseScope();

        using (var wb1 = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop", new[] { "MaLop", "MaHS" }, new object?[][] { new object?[] { "10A1", "HS001" } })
            .AddSheet("DanhSachBai", new[] { "MaDe", "TenDe", "Lop", "Mon", "ThangDiem", "NgayThi" }, new object?[][]
            {
                new object?[] { "KT01", "Kiểm tra TX1", "10A1", "Tin học 10", 10, "2026-10-01" }
            })
            .AddSheet("KetQua", new[] { "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "TrangThai", "LuotChinhThuc" }, new object?[][]
            {
                new object?[] { "SUB-001", "KT01", "10A1", "HS001", 8.0, "VALID", 1 }
            })
            .ToMemoryStream())
        {
            using var db1 = scope.CreateContext();
            var res1 = await scope.CreateImportService(db1).ImportWorkbookAsync(wb1, "upsert1.xlsx", replaceExisting: false);
            Assert.True(res1.Success, string.Join(" | ", res1.Errors));
        }

        // Same SubmissionCode (SUB-001) re-imported with updated score -> idempotent upsert allowed
        using (var wb2 = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop", new[] { "MaLop", "MaHS" }, new object?[][] { new object?[] { "10A1", "HS001" } })
            .AddSheet("DanhSachBai", new[] { "MaDe", "TenDe", "Lop", "Mon", "ThangDiem", "NgayThi" }, new object?[][]
            {
                new object?[] { "KT01", "Kiểm tra TX1", "10A1", "Tin học 10", 10, "2026-10-01" }
            })
            .AddSheet("KetQua", new[] { "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "TrangThai", "LuotChinhThuc" }, new object?[][]
            {
                new object?[] { "SUB-001", "KT01", "10A1", "HS001", 8.5, "VALID", 1 }
            })
            .ToMemoryStream())
        {
            using var db2 = scope.CreateContext();
            var res2 = await scope.CreateImportService(db2).ImportWorkbookAsync(wb2, "upsert2.xlsx", replaceExisting: false);
            Assert.True(res2.Success, string.Join(" | ", res2.Errors));
        }

        using (var verifyDb = scope.CreateContext())
        {
            var subs = await verifyDb.Submissions.ToListAsync();
            Assert.Single(subs);
            Assert.Equal("SUB-001", subs[0].SubmissionCode);
            Assert.Equal(8.5, subs[0].Score10!.Value, 4);
        }
    }

    [Fact]
    public async Task DatabaseSchema_FilteredUniqueIndex_EnforcesOneOfficialSubmissionPerStudentExam()
    {
        using var scope = new TestDatabaseScope();
        using var db = scope.CreateContext();

        db.Submissions.Add(new SubmissionEntity
        {
            SubmissionCode = "S1",
            ExamCode = "EX1",
            StudentPseudoId = "HS-AAA",
            ClassCode = "10A1",
            SubmittedAt = DateTime.UtcNow,
            Score10 = 8.0,
            Status = SubmissionStatuses.Valid,
            IsOfficial = true
        });
        // Non-official retakes for the same (ExamCode, StudentPseudoId) MUST still be allowed
        db.Submissions.Add(new SubmissionEntity
        {
            SubmissionCode = "S1-RETAKE-1",
            ExamCode = "EX1",
            StudentPseudoId = "HS-AAA",
            ClassCode = "10A1",
            SubmittedAt = DateTime.UtcNow,
            Score10 = 6.0,
            Status = SubmissionStatuses.Valid,
            IsOfficial = false
        });
        db.Submissions.Add(new SubmissionEntity
        {
            SubmissionCode = "S1-RETAKE-2",
            ExamCode = "EX1",
            StudentPseudoId = "HS-AAA",
            ClassCode = "10A1",
            SubmittedAt = DateTime.UtcNow,
            Score10 = 7.0,
            Status = SubmissionStatuses.Valid,
            IsOfficial = false
        });
        await db.SaveChangesAsync();

        // Adding a SECOND official submission for the same (EX1, HS-AAA) MUST violate ix_submissions_official_unique
        db.Submissions.Add(new SubmissionEntity
        {
            SubmissionCode = "S2-OFFICIAL-DUP",
            ExamCode = "EX1",
            StudentPseudoId = "HS-AAA",
            ClassCode = "10A1",
            SubmittedAt = DateTime.UtcNow,
            Score10 = 9.0,
            Status = SubmissionStatuses.Valid,
            IsOfficial = true
        });

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Import_ValidStatusWithBlankScore_DowngradedToUnknownAndPartitionInvariantHolds()
    {
        using var scope = new TestDatabaseScope();

        using var wbStream = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop",
                new[] { "MaLop", "MaHS", "STT" },
                new object?[][]
                {
                    new object?[] { "10A1", "HS001", 1 },
                    new object?[] { "10A1", "HS002", 2 },
                    new object?[] { "10A1", "HS003", 3 },
                    new object?[] { "10A1", "HS004", 4 }
                })
            .AddSheet("DanhSachBai",
                new[] { "MaDe", "TenDe", "Lop", "Mon", "ThangDiem", "NgayThi" },
                new object?[][]
                {
                    new object?[] { "KT01", "Kiểm tra TX1", "10A1", "Tin học 10", 10, "2026-10-01" }
                })
            .AddSheet("KetQua",
                new[] { "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "TrangThai", "LyDoKhoa" },
                new object?[][]
                {
                    new object?[] { "SUB-VALID", "KT01", "10A1", "HS001", 8.5, "VALID", "" },
                    new object?[] { "SUB-BLANK", "KT01", "10A1", "HS002", null, "VALID", "" }, // VALID + blank score!
                    new object?[] { "SUB-LOCK", "KT01", "10A1", "HS003", 0.0, "LOCKED", "Vi phạm quy chế" }
                    // HS004 did not submit
                })
            .ToMemoryStream();

        using (var db = scope.CreateContext())
        {
            var result = await scope.CreateImportService(db).ImportWorkbookAsync(wbStream, "valid_blank_score.xlsx");
            Assert.True(result.Success, string.Join(" | ", result.Errors));
            Assert.Equal(1, result.UnknownStatusCount);
            Assert.NotEmpty(result.Warnings);
        }

        using (var verifyDb = scope.CreateContext())
        {
            var blankSub = await verifyDb.Submissions.SingleAsync(s => s.SubmissionCode == "SUB-BLANK");
            Assert.Equal(SubmissionStatuses.Unknown, blankSub.Status);
            Assert.Null(blankSub.Score10);
            Assert.False(string.IsNullOrWhiteSpace(blankSub.InvalidReason));

            var vm = await scope.CreateAnalyticsService(verifyDb).GetScoreDistributionAsync("KT01", "10A1");
            Assert.Equal(4, vm.AssignedCount);
            Assert.Equal(1, vm.ValidCount);
            Assert.Equal(1, vm.LockedOrInvalidCount);
            Assert.Equal(1, vm.NotSubmittedCount);
            Assert.Equal(1, vm.UnknownCount);
            Assert.Equal(vm.AssignedCount, vm.ValidCount + vm.LockedOrInvalidCount + vm.NotSubmittedCount + vm.UnknownCount);

            // Must NOT silently vanish from StudentRows
            Assert.Equal(4, vm.StudentRows.Count);
            var unknownRow = Assert.Single(vm.StudentRows, r => r.Status == SubmissionStatuses.Unknown);
            Assert.Null(unknownRow.Score10);
            Assert.Equal("Chưa xác định", unknownRow.StatusLabel);
        }
    }

    [Fact]
    public async Task Import_ShuffledExamWithoutMaCau_MapsIdenticalQuestionTextToSameContentHashQuestionCode()
    {
        using var scope = new TestDatabaseScope();

        const string stemAlphaA = "Giao thức nào dùng để truyền tải siêu văn bản trên Web?";
        const string stemAlphaB = "  Giao thức nào   dùng để truyền tải siêu văn bản trên web? "; // minor whitespace/casing variation
        const string stemBeta = "Bộ nhớ nào sẽ mất dữ liệu khi tắt nguồn máy tính?";

        // Notice BaiLam has NO MaCau column and workbook has NO BaiDangLam sheet
        using var wbStream = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop", new[] { "MaLop", "MaHS" }, new object?[][]
            {
                new object?[] { "10A1", "HS001" },
                new object?[] { "10A1", "HS002" },
                new object?[] { "10A1", "HS003" },
                new object?[] { "10A1", "HS004" }
            })
            .AddSheet("DanhSachBai", new[] { "MaDe", "TenDe", "Lop", "Mon", "ThangDiem", "NgayThi" }, new object?[][]
            {
                new object?[] { "KT-SHUF", "Đề trộn câu", "10A1", "Tin học 10", 10, "2026-10-01" }
            })
            .AddSheet("KetQua", new[] { "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "TrangThai" }, new object?[][]
            {
                new object?[] { "SUB-A", "KT-SHUF", "10A1", "HS001", 10.0, "VALID" },
                new object?[] { "SUB-B", "KT-SHUF", "10A1", "HS002", 5.0, "VALID" },
                new object?[] { "SUB-C", "KT-SHUF", "10A1", "HS003", 5.0, "VALID" },
                new object?[] { "SUB-D", "KT-SHUF", "10A1", "HS004", 0.0, "VALID" }
            })
            .AddSheet("BaiLam",
                new[] { "Mã bài", "Câu", "Nội dung câu", "Đáp án đúng", "Học sinh chọn", "Điểm câu", "DiemToiDa" },
                new object?[][]
                {
                    // Student A: Q1 = Alpha, Q2 = Beta
                    new object?[] { "SUB-A", 1, stemAlphaA, "A. HTTP", "A. HTTP", 1.0, 1.0 },
                    new object?[] { "SUB-A", 2, stemBeta, "B. RAM", "B. RAM", 1.0, 1.0 },
                    // Student B (shuffled!): Q1 = Beta, Q2 = Alpha (with whitespace/case diff)
                    new object?[] { "SUB-B", 1, stemBeta, "B. RAM", "C. ROM", 0.0, 1.0 },
                    new object?[] { "SUB-B", 2, stemAlphaB, "A. HTTP", "A. HTTP", 1.0, 1.0 },
                    // Student C: Q1 = Alpha, Q2 = Beta
                    new object?[] { "SUB-C", 1, stemAlphaA, "A. HTTP", "A. HTTP", 1.0, 1.0 },
                    new object?[] { "SUB-C", 2, stemBeta, "B. RAM", "C. ROM", 0.0, 1.0 },
                    // Student D (shuffled!): Q1 = Beta, Q2 = Alpha
                    new object?[] { "SUB-D", 1, stemBeta, "B. RAM", "C. ROM", 0.0, 1.0 },
                    new object?[] { "SUB-D", 2, stemAlphaA, "A. HTTP", "D. FTP", 0.0, 1.0 }
                })
            .ToMemoryStream();

        using (var db = scope.CreateContext())
        {
            var result = await scope.CreateImportService(db).ImportWorkbookAsync(wbStream, "shuffled_no_macau.xlsx");
            Assert.True(result.Success, string.Join(" | ", result.Errors));
            Assert.Equal(8, result.AnswersUpserted);
        }

        using (var verifyDb = scope.CreateContext())
        {
            var answers = await verifyDb.SubmissionAnswers.ToListAsync();
            Assert.Equal(8, answers.Count);

            var subAQ1 = answers.Single(a => a.SubmissionCode == "SUB-A" && a.DisplayOrder == 1);
            var subAQ2 = answers.Single(a => a.SubmissionCode == "SUB-A" && a.DisplayOrder == 2);
            var subBQ1 = answers.Single(a => a.SubmissionCode == "SUB-B" && a.DisplayOrder == 1);
            var subBQ2 = answers.Single(a => a.SubmissionCode == "SUB-B" && a.DisplayOrder == 2);

            // Identical stems at swapped positions MUST map to the EXACT SAME content-hash QuestionCode
            Assert.Equal(subAQ1.QuestionCode, subBQ2.QuestionCode);
            Assert.Equal(subAQ2.QuestionCode, subBQ1.QuestionCode);
            Assert.NotEqual(subAQ1.QuestionCode, subAQ2.QuestionCode);

            // Must NOT fall back to positional codes KT-SHUF-C01 / KT-SHUF-C02
            Assert.DoesNotContain("-C01", subAQ1.QuestionCode, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("-C02", subAQ2.QuestionCode, StringComparison.OrdinalIgnoreCase);

            // Analytics item analysis MUST see exactly 2 questions, each attempted by all 4 students
            var itemVm = await scope.CreateAnalyticsService(verifyDb).GetItemAnalysisAsync("KT-SHUF", null, null);
            Assert.Equal(2, itemVm.Questions.Count);
            Assert.All(itemVm.Questions, q => Assert.Equal(4, q.AttemptCount));

            var alphaRow = itemVm.Questions.Single(q => q.QuestionCode == subAQ1.QuestionCode);
            var betaRow = itemVm.Questions.Single(q => q.QuestionCode == subAQ2.QuestionCode);
            Assert.Equal(0.75, alphaRow.DifficultyIndex!.Value, 4); // 3/4 correct
            Assert.Equal(0.25, betaRow.DifficultyIndex!.Value, 4);  // 1/4 correct
        }
    }

    [Fact]
    public async Task Import_WithoutMaCauAndWithoutQuestionContent_FallsBackToPositionalWithLimitation()
    {
        using var scope = new TestDatabaseScope();

        using var wbStream = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop", new[] { "MaLop", "MaHS" }, new object?[][] { new object?[] { "10A1", "HS001" } })
            .AddSheet("DanhSachBai", new[] { "MaDe", "TenDe", "Lop", "Mon", "ThangDiem", "NgayThi" }, new object?[][]
            {
                new object?[] { "KT-POS", "Đề thiếu mã và nội dung", "10A1", "Tin học 10", 10, "2026-10-01" }
            })
            .AddSheet("KetQua", new[] { "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "TrangThai" }, new object?[][]
            {
                new object?[] { "SUB-1", "KT-POS", "10A1", "HS001", 10.0, "VALID" }
            })
            .AddSheet("BaiLam", new[] { "Mã bài", "Câu", "Điểm câu", "DiemToiDa" }, new object?[][]
            {
                new object?[] { "SUB-1", 1, 1.0, 1.0 }
            })
            .ToMemoryStream();

        using var db = scope.CreateContext();
        var result = await scope.CreateImportService(db).ImportWorkbookAsync(wbStream, "positional_fallback.xlsx");
        Assert.True(result.Success, string.Join(" | ", result.Errors));
        Assert.NotEmpty(result.SourceLimitations);
        Assert.Contains(result.SourceLimitations, s =>
            s.Contains("vị trí", StringComparison.OrdinalIgnoreCase) ||
            s.Contains("xáo trộn", StringComparison.OrdinalIgnoreCase) ||
            s.Contains("MaCau", StringComparison.OrdinalIgnoreCase));

        var ans = await db.SubmissionAnswers.SingleAsync();
        Assert.Equal("KT-POS-C01", ans.QuestionCode);
    }

    [Fact]
    public async Task Import_ReplaceExistingAtomicRollback_PreservesOriginalDbWhenSecondWorkbookInvalid()
    {
        using var scope = new TestDatabaseScope();

        // Step 1: Import valid original dataset
        using (var origStream = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop", new[] { "MaLop", "MaHS", "STT" }, new object?[][]
            {
                new object?[] { "10A1", "HS001", 1 },
                new object?[] { "10A1", "HS002", 2 },
                new object?[] { "10A1", "HS003", 3 }
            })
            .AddSheet("DanhSachBai", new[] { "MaDe", "TenDe", "Lop", "Mon", "ThangDiem", "NgayThi" }, new object?[][]
            {
                new object?[] { "KT-ORIG", "Đề ban đầu", "10A1", "Tin học 10", 10, "2026-09-15" }
            })
            .AddSheet("KetQua", new[] { "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "TrangThai" }, new object?[][]
            {
                new object?[] { "ORIG-1", "KT-ORIG", "10A1", "HS001", 8.0, "VALID" },
                new object?[] { "ORIG-2", "KT-ORIG", "10A1", "HS002", 7.5, "VALID" },
                new object?[] { "ORIG-3", "KT-ORIG", "10A1", "HS003", 9.0, "VALID" }
            })
            .ToMemoryStream())
        {
            using var db1 = scope.CreateContext();
            var res1 = await scope.CreateImportService(db1).ImportWorkbookAsync(origStream, "orig.xlsx", replaceExisting: true);
            Assert.True(res1.Success, string.Join(" | ", res1.Errors));
        }

        // Step 2a: replaceExisting: true with invalid score (15/10)
        using (var invalidScoreStream = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop", new[] { "MaLop", "MaHS" }, new object?[][] { new object?[] { "10A2", "HS999" } })
            .AddSheet("DanhSachBai", new[] { "MaDe", "TenDe", "Lop", "Mon", "ThangDiem", "NgayThi" }, new object?[][]
            {
                new object?[] { "KT-NEW-BAD", "Đề mới bị lỗi", "10A2", "Tin học 10", 10, "2026-10-15" }
            })
            .AddSheet("KetQua", new[] { "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "ThangDiem", "TrangThai" }, new object?[][]
            {
                new object?[] { "NEW-BAD-1", "KT-NEW-BAD", "10A2", "HS999", 15.0, 10, "VALID" }
            })
            .ToMemoryStream())
        {
            using var db2 = scope.CreateContext();
            var res2 = await scope.CreateImportService(db2).ImportWorkbookAsync(invalidScoreStream, "replace_bad.xlsx", replaceExisting: true);
            Assert.False(res2.Success);
            Assert.NotEmpty(res2.Errors);
        }

        // Step 2b: replaceExisting: true with missing required sheet (KetQua)
        using (var missingSheetStream = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop", new[] { "MaLop", "MaHS" }, new object?[][] { new object?[] { "10A2", "HS999" } })
            .AddSheet("DanhSachBai", new[] { "MaDe", "TenDe", "Lop", "Mon" }, new object?[][] { new object?[] { "KT-X", "Đề X", "10A2", "Tin" } })
            .ToMemoryStream())
        {
            using var db3 = scope.CreateContext();
            var res3 = await scope.CreateImportService(db3).ImportWorkbookAsync(missingSheetStream, "missing_sheet.xlsx", replaceExisting: true);
            Assert.False(res3.Success);
        }

        // Step 3: Verify ALL original DB rows remain completely intact
        using (var verifyDb = scope.CreateContext())
        {
            var exams = await verifyDb.Exams.ToListAsync();
            var students = await verifyDb.Students.ToListAsync();
            var submissions = await verifyDb.Submissions.OrderBy(s => s.SubmissionCode).ToListAsync();

            Assert.Single(exams);
            Assert.Equal("KT-ORIG", exams[0].ExamCode);
            Assert.Equal(3, students.Count);
            Assert.Equal(3, submissions.Count);
            Assert.Equal(new[] { "ORIG-1", "ORIG-2", "ORIG-3" }, submissions.Select(s => s.SubmissionCode).ToArray());
        }
    }

    [Fact]
    public async Task Import_SameStemDifferentOptionsWithoutMaCau_CreatesDistinctQuestionCodesAndAnalyzesBoth()
    {
        using var scope = new TestDatabaseScope();

        const string sharedStem = "Chọn biểu thức bằng 4.";
        const string optionsQ1 = "A. 2 + 2\nB. 1 + 1";
        const string optionsQ2 = "A. 3 + 3\nB. 2 × 2";

        // No MaCau column and no BaiDangLam sheet — must differentiate identical stems by options
        using var wbStream = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop", new[] { "MaLop", "MaHS", "STT" }, new object?[][]
            {
                new object?[] { "10A1", "HS001", 1 },
                new object?[] { "10A1", "HS002", 2 },
                new object?[] { "10A1", "HS003", 3 },
                new object?[] { "10A1", "HS004", 4 }
            })
            .AddSheet("DanhSachBai", new[] { "MaDe", "TenDe", "Lop", "Mon", "ThangDiem", "NgayThi" }, new object?[][]
            {
                new object?[] { "KT-STEM", "Đề trùng nội dung câu hỏi", "10A1", "Toán 10", 10, "2026-10-05" }
            })
            .AddSheet("KetQua", new[] { "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "TrangThai" }, new object?[][]
            {
                new object?[] { "SUB-1", "KT-STEM", "10A1", "HS001", 10.0, "VALID" },
                new object?[] { "SUB-2", "KT-STEM", "10A1", "HS002", 5.0, "VALID" },
                new object?[] { "SUB-3", "KT-STEM", "10A1", "HS003", 5.0, "VALID" },
                new object?[] { "SUB-4", "KT-STEM", "10A1", "HS004", 0.0, "VALID" }
            })
            .AddSheet("BaiLam",
                new[] { "Mã bài", "Câu", "Nội dung câu", "Phương án / Các ý", "Đáp án đúng", "Học sinh chọn", "Điểm câu", "DiemToiDa" },
                new object?[][]
                {
                    // SUB-1: Q1 at pos 1, Q2 at pos 2
                    new object?[] { "SUB-1", 1, sharedStem, optionsQ1, "A. 2 + 2", "A. 2 + 2", 1.0, 1.0 },
                    new object?[] { "SUB-1", 2, sharedStem, optionsQ2, "B. 2 × 2", "B. 2 × 2", 1.0, 1.0 },
                    // SUB-2 (shuffled positions): Q2 at pos 1, Q1 at pos 2
                    new object?[] { "SUB-2", 1, sharedStem, optionsQ2, "B. 2 × 2", "A. 3 + 3", 0.0, 1.0 },
                    new object?[] { "SUB-2", 2, sharedStem, optionsQ1, "A. 2 + 2", "A. 2 + 2", 1.0, 1.0 },
                    // SUB-3: Q1 at pos 1, Q2 at pos 2
                    new object?[] { "SUB-3", 1, sharedStem, optionsQ1, "A. 2 + 2", "A. 2 + 2", 1.0, 1.0 },
                    new object?[] { "SUB-3", 2, sharedStem, optionsQ2, "B. 2 × 2", "A. 3 + 3", 0.0, 1.0 },
                    // SUB-4 (shuffled positions): Q2 at pos 1, Q1 at pos 2
                    new object?[] { "SUB-4", 1, sharedStem, optionsQ2, "B. 2 × 2", "A. 3 + 3", 0.0, 1.0 },
                    new object?[] { "SUB-4", 2, sharedStem, optionsQ1, "A. 2 + 2", "B. 1 + 1", 0.0, 1.0 }
                })
            .ToMemoryStream();

        using (var db = scope.CreateContext())
        {
            var result = await scope.CreateImportService(db).ImportWorkbookAsync(wbStream, "same_stem_diff_options.xlsx");
            Assert.True(result.Success, string.Join(" | ", result.Errors));
            // 4 students x 2 questions = 8 rows; 0 overwritten!
            Assert.Equal(8, result.AnswersUpserted);
        }

        using (var verifyDb = scope.CreateContext())
        {
            var answers = await verifyDb.SubmissionAnswers.ToListAsync();
            Assert.Equal(8, answers.Count);

            var distinctCodes = answers.Select(a => a.QuestionCode).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            Assert.Equal(2, distinctCodes.Count);

            var sub1Pos1 = answers.Single(a => a.SubmissionCode == "SUB-1" && a.DisplayOrder == 1);
            var sub1Pos2 = answers.Single(a => a.SubmissionCode == "SUB-1" && a.DisplayOrder == 2);
            var sub2Pos1 = answers.Single(a => a.SubmissionCode == "SUB-2" && a.DisplayOrder == 1);
            var sub2Pos2 = answers.Single(a => a.SubmissionCode == "SUB-2" && a.DisplayOrder == 2);

            // Different options with identical stem -> MUST get 2 distinct QuestionCodes
            Assert.NotEqual(sub1Pos1.QuestionCode, sub1Pos2.QuestionCode);
            // Shuffled student with matching options -> MUST align to the same QuestionCode
            Assert.Equal(sub1Pos1.QuestionCode, sub2Pos2.QuestionCode);
            Assert.Equal(sub1Pos2.QuestionCode, sub2Pos1.QuestionCode);

            // Item analysis MUST return 2 distinct analyzed questions
            var itemVm = await scope.CreateAnalyticsService(verifyDb).GetItemAnalysisAsync("KT-STEM", "10A1", null);
            Assert.Equal(2, itemVm.Questions.Count);
            Assert.Equal(2, itemVm.Questions.Select(q => q.QuestionCode).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.All(itemVm.Questions, q => Assert.Equal(4, q.AttemptCount));

            var q1Row = itemVm.Questions.Single(q => q.QuestionCode == sub1Pos1.QuestionCode);
            var q2Row = itemVm.Questions.Single(q => q.QuestionCode == sub1Pos2.QuestionCode);
            Assert.Equal(0.75, q1Row.DifficultyIndex!.Value, 4); // 3/4 correct for A. 2 + 2
            Assert.Equal(0.25, q2Row.DifficultyIndex!.Value, 4); // 1/4 correct for B. 2 × 2
        }
    }

    [Fact]
    public async Task Import_IdenticalStemAndOptionsInSameSubmissionWithoutMaCau_DisambiguatesWithWarningAndZeroOverwrites()
    {
        using var scope = new TestDatabaseScope();

        const string identicalStem = "Chọn phương án đúng.";
        const string identicalOptions = "A. Đúng\nB. Sai";

        using var wbStream = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop", new[] { "MaLop", "MaHS", "STT" }, new object?[][]
            {
                new object?[] { "10A1", "HS001", 1 }
            })
            .AddSheet("DanhSachBai", new[] { "MaDe", "TenDe", "Lop", "Mon", "ThangDiem", "NgayThi" }, new object?[][]
            {
                new object?[] { "KT-COLLIDE", "Đề trùng hoàn toàn", "10A1", "Tin học 10", 10, "2026-10-05" }
            })
            .AddSheet("KetQua", new[] { "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "TrangThai" }, new object?[][]
            {
                new object?[] { "SUB-C1", "KT-COLLIDE", "10A1", "HS001", 5.0, "VALID" }
            })
            .AddSheet("BaiLam",
                new[] { "Mã bài", "Câu", "Nội dung câu", "Phương án / Các ý", "Đáp án đúng", "Học sinh chọn", "Điểm câu", "DiemToiDa" },
                new object?[][]
                {
                    new object?[] { "SUB-C1", 1, identicalStem, identicalOptions, "A. Đúng", "A. Đúng", 1.0, 1.0 },
                    new object?[] { "SUB-C1", 2, identicalStem, identicalOptions, "A. Đúng", "B. Sai", 0.0, 1.0 }
                })
            .ToMemoryStream();

        using (var db = scope.CreateContext())
        {
            var result = await scope.CreateImportService(db).ImportWorkbookAsync(wbStream, "identical_collision.xlsx");
            Assert.True(result.Success, string.Join(" | ", result.Errors));
            Assert.Equal(2, result.AnswersUpserted);
            Assert.NotEmpty(result.Warnings);
        }

        using (var verifyDb = scope.CreateContext())
        {
            var answers = await verifyDb.SubmissionAnswers.OrderBy(a => a.DisplayOrder).ToListAsync();
            Assert.Equal(2, answers.Count);
            Assert.NotEqual(answers[0].QuestionCode, answers[1].QuestionCode);
        }
    }

    [Fact]
    public async Task Import_ReimportSameSubmissionCodeAfterLegacyQuestionCodeFormat_ReplacesStaleAnswersWithoutDuplication()
    {
        using var scope = new TestDatabaseScope();

        const string sharedStem = "Chọn biểu thức bằng 4.";
        const string optionsQ1 = "A. 2 + 2\nB. 1 + 1";
        const string optionsQ2 = "A. 3 + 3\nB. 2 × 2";

        // Step 1: Seed baseline submission (SUB-UPG-1) and HMAC metadata via initial import without BaiLam
        using (var initialWb = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop", new[] { "MaLop", "MaHS", "STT" }, new object?[][]
            {
                new object?[] { "10A1", "HS001", 1 }
            })
            .AddSheet("DanhSachBai", new[] { "MaDe", "TenDe", "Lop", "Mon", "ThangDiem", "NgayThi" }, new object?[][]
            {
                new object?[] { "E1", "Đề nâng cấp mã câu", "10A1", "Toán 10", 10, "2026-10-05" }
            })
            .AddSheet("KetQua", new[] { "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "TrangThai" }, new object?[][]
            {
                new object?[] { "SUB-UPG-1", "E1", "10A1", "HS001", 7.5, "VALID" }
            })
            .ToMemoryStream())
        {
            using var seedDb = scope.CreateContext();
            var seedRes = await scope.CreateImportService(seedDb)
                .ImportWorkbookAsync(initialWb, "legacy_seed.xlsx", replaceExisting: false);
            Assert.True(seedRes.Success, string.Join(" | ", seedRes.Errors));
        }

        // Seed 2 legacy stem-only SubmissionAnswers rows (e.g. 8033f5c format) + a child answer item
        using (var legacyDb = scope.CreateContext())
        {
            var legacyAns1 = new SubmissionAnswerEntity
            {
                SubmissionCode = "SUB-UPG-1",
                QuestionCode = "E1-QLEGACY1",
                QuestionVersion = "v1",
                ExamVersionCode = "DEFAULT",
                DisplayOrder = 1,
                EarnedScore = 1.0,
                MaxScore = 1.0,
                IsBlank = false,
                IsBinary = true,
                QuestionContent = sharedStem
            };
            var legacyAns2 = new SubmissionAnswerEntity
            {
                SubmissionCode = "SUB-UPG-1",
                QuestionCode = "E1-QLEGACY2",
                QuestionVersion = "v1",
                ExamVersionCode = "DEFAULT",
                DisplayOrder = 2,
                EarnedScore = 1.0,
                MaxScore = 1.0,
                IsBlank = false,
                IsBinary = true,
                QuestionContent = sharedStem
            };
            legacyDb.SubmissionAnswers.AddRange(legacyAns1, legacyAns2);
            await legacyDb.SaveChangesAsync();

            legacyDb.SubmissionAnswerItems.Add(new SubmissionAnswerItemEntity
            {
                SubmissionAnswerId = legacyAns1.Id,
                ItemLabel = "a",
                ItemText = "Ý cũ",
                ExpectedValue = "Đúng",
                StudentValue = "Đúng",
                IsCorrect = true
            });
            await legacyDb.SaveChangesAsync();
        }

        // Step 2: Incrementally re-import (replaceExisting: false) the SAME SubmissionCode
        // with 2 questions whose v1.0 stem+options hashes differ from E1-QLEGACY1 / E1-QLEGACY2
        using (var reimportWb = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop", new[] { "MaLop", "MaHS", "STT" }, new object?[][]
            {
                new object?[] { "10A1", "HS001", 1 }
            })
            .AddSheet("DanhSachBai", new[] { "MaDe", "TenDe", "Lop", "Mon", "ThangDiem", "NgayThi" }, new object?[][]
            {
                new object?[] { "E1", "Đề nâng cấp mã câu", "10A1", "Toán 10", 10, "2026-10-05" }
            })
            .AddSheet("KetQua", new[] { "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "TrangThai" }, new object?[][]
            {
                new object?[] { "SUB-UPG-1", "E1", "10A1", "HS001", 7.5, "VALID" }
            })
            .AddSheet("BaiLam",
                new[] { "Mã bài", "Câu", "Nội dung câu", "Phương án / Các ý", "Đáp án đúng", "Học sinh chọn", "Điểm câu", "DiemToiDa" },
                new object?[][]
                {
                    new object?[] { "SUB-UPG-1", 1, sharedStem, optionsQ1, "A. 2 + 2", "A. 2 + 2", 1.0, 1.0 },
                    new object?[] { "SUB-UPG-1", 2, sharedStem, optionsQ2, "B. 2 × 2", "A. 3 + 3", 0.5, 1.0 }
                })
            .ToMemoryStream())
        {
            using var reimportDb = scope.CreateContext();
            var reimportRes = await scope.CreateImportService(reimportDb)
                .ImportWorkbookAsync(reimportWb, "v1_upgrade_reimport.xlsx", replaceExisting: false);
            Assert.True(reimportRes.Success, string.Join(" | ", reimportRes.Errors));
            Assert.Equal(2, reimportRes.AnswersUpserted);
        }

        // Step 3: Verify SQLite has STILL 2 SubmissionAnswers (NOT 4!), stale legacy items gone,
        // and GetItemAnalysisAsync shows exactly 2 questions with accurate score sum (1.5 / 2.0)
        using (var verifyDb = scope.CreateContext())
        {
            var answers = await verifyDb.SubmissionAnswers
                .Where(a => a.SubmissionCode == "SUB-UPG-1")
                .OrderBy(a => a.DisplayOrder)
                .ToListAsync();

            Assert.Equal(2, answers.Count);
            Assert.DoesNotContain(answers, a => a.QuestionCode == "E1-QLEGACY1");
            Assert.DoesNotContain(answers, a => a.QuestionCode == "E1-QLEGACY2");
            Assert.NotEqual(answers[0].QuestionCode, answers[1].QuestionCode);
            Assert.Equal(1.5, answers.Sum(a => a.EarnedScore), 4);
            Assert.Equal(2.0, answers.Sum(a => a.MaxScore), 4);
            Assert.Empty(await verifyDb.SubmissionAnswerItems.ToListAsync());

            var itemVm = await scope.CreateAnalyticsService(verifyDb).GetItemAnalysisAsync("E1", "10A1", null);
            Assert.Equal(2, itemVm.Questions.Count);
            Assert.DoesNotContain(itemVm.Questions, q => q.QuestionCode is "E1-QLEGACY1" or "E1-QLEGACY2");
            Assert.All(itemVm.Questions, q => Assert.Equal(1, q.AttemptCount));

            var totalMaxScore = itemVm.Questions.Sum(q => q.MaxScore);
            var totalEarnedScore = itemVm.Questions.Sum(q => q.DifficultyIndex!.Value * q.MaxScore);
            Assert.Equal(2.0, totalMaxScore, 4);
            Assert.Equal(1.5, totalEarnedScore, 4);
        }
    }

    [Fact]
    public async Task Import_InProgressSessions_RawStateJson_SanitizesPiiAndRetainsProgressFields()
    {
        using var scope = new TestDatabaseScope();

        const string rawJsonWithPii =
            """{"q":[0,1],"ans":[2,1],"name":"Nguyen Van A","maHs":"HS001","email":"a@school.vn"}""";
        const string malformedJson = "{broken json";

        using var wbStream = new TestWorkbookBuilder()
            .AddSheet("DanhSachLop", new[] { "MaLop", "MaHS", "STT" }, new object?[][]
            {
                new object?[] { "10A1", "HS001", 1 },
                new object?[] { "10A1", "HS002", 2 }
            })
            .AddSheet("DanhSachBai", new[] { "MaDe", "TenDe", "Lop", "Mon", "ThangDiem", "NgayThi" }, new object?[][]
            {
                new object?[] { "KT01", "Kiểm tra TX1", "10A1", "Tin học 10", 10, "2026-10-01" }
            })
            .AddSheet("KetQua", new[] { "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "TrangThai" }, new object?[][]
            {
                new object?[] { "SUB-01", "KT01", "10A1", "HS001", 8.0, "VALID" }
            })
            .AddSheet("BaiDangLam",
                new[] { "MaDe", "MaHS", "Lop", "Phien", "TrangThai", "BaiLamDoKhongSua" },
                new object?[][]
                {
                    new object?[] { "KT01", "HS001", "10A1", "SUB-01", "DA_NOP", rawJsonWithPii },
                    new object?[] { "KT01", "HS002", "10A1", "SUB-02", "DANG_LAM", malformedJson }
                })
            .ToMemoryStream();

        using (var db = scope.CreateContext())
        {
            var result = await scope.CreateImportService(db).ImportWorkbookAsync(wbStream, "baidanglam_pii.xlsx");
            Assert.True(result.Success, string.Join(" | ", result.Errors));
        }

        using (var verifyDb = scope.CreateContext())
        {
            var sessions = await verifyDb.InProgressSessions.ToListAsync();
            Assert.Equal(2, sessions.Count);

            var validSession = sessions.Single(s => s.SubmissionCode == "SUB-01");
            Assert.False(string.IsNullOrWhiteSpace(validSession.RawStateJson));

            // Must strip ALL plaintext PII
            Assert.DoesNotContain("Nguyen Van A", validSession.RawStateJson!, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("HS001", validSession.RawStateJson!, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("a@school.vn", validSession.RawStateJson!, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("HS001", validSession.SessionKey, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith("HS-", validSession.StudentPseudoId);

            // Must retain structural progress fields "q" and "ans"
            using var doc = JsonDocument.Parse(validSession.RawStateJson!);
            var root = doc.RootElement;
            Assert.True(root.TryGetProperty("q", out var qProp));
            Assert.Equal(new[] { 0, 1 }, qProp.EnumerateArray().Select(e => e.GetInt32()).ToArray());

            Assert.True(root.TryGetProperty("ans", out var ansProp));
            Assert.Equal(new[] { 2, 1 }, ansProp.EnumerateArray().Select(e => e.GetInt32()).ToArray());

            Assert.False(root.TryGetProperty("name", out _));
            Assert.False(root.TryGetProperty("maHs", out _));
            Assert.False(root.TryGetProperty("email", out _));

            // Malformed JSON row must be sanitized to null rather than stored raw
            var malformedSession = sessions.Single(s => s.SubmissionCode == "SUB-02");
            Assert.Null(malformedSession.RawStateJson);
        }
    }

    [Fact]
    public async Task Import_RealSampleWorkbook_1_12_0_SmokeTestAndFourWayPartitionInvariant()
    {
        var samplePath = TryFindSampleWorkbookPath();
        if (samplePath is not null)
        {
            await using var fs = File.OpenRead(samplePath);
            await AssertSampleWorkbookSmokeAndPartitionInvariantAsync(fs, Path.GetFileName(samplePath));
        }
        else
        {
            await using var fallbackStream = BuildEquivalentSampleWorkbookStream();
            await AssertSampleWorkbookSmokeAndPartitionInvariantAsync(fallbackStream, SampleWorkbookFileName);
        }
    }

    [Fact]
    public async Task Import_PortableInMemoryFallbackSampleWorkbook_5Classes3Grades5Exams_PassesSmokeAndPartitionInvariant()
    {
        // Always exercises the ClosedXML in-memory fallback workbook directly (guarantees CI/fresh-clone safety)
        await using var fallbackStream = BuildEquivalentSampleWorkbookStream();
        await AssertSampleWorkbookSmokeAndPartitionInvariantAsync(fallbackStream, SampleWorkbookFileName);
    }

    private static string? TryFindSampleWorkbookPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "output", SampleWorkbookFileName);
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        return null;
    }

    /// <summary>
    /// Builds an equivalent 1.12.0 workbook in memory (5 classes across 3 grades, 5 exams,
    /// 50 students, 240 submissions with valid/valid-zero/locked/not-submitted mixes)
    /// so smoke tests run genuinely on any machine without depending on gitignored output/.
    /// </summary>
    private static MemoryStream BuildEquivalentSampleWorkbookStream()
    {
        string[] classes = { "10A1", "10A2", "11A1", "11A2", "12A1" }; // 5 classes across 3 grades (10, 11, 12)
        string[] exams = { "KT01", "KT02", "KT03", "KT04", "KT05" };
        var allClassList = string.Join(", ", classes);

        var lopRows = new List<object?[]>();
        foreach (var cls in classes)
        {
            for (int stt = 1; stt <= 10; stt++)
            {
                lopRows.Add(new object?[] { cls, stt, $"{cls}_HS{stt:D2}" });
            }
        }

        var baiRows = new List<object?[]>();
        for (int e = 0; e < exams.Length; e++)
        {
            var examDate = new DateTime(2026, 9, 10).AddDays(e * 14).ToString("yyyy-MM-dd");
            baiRows.Add(new object?[]
            {
                exams[e],
                $"Kiểm tra số {e + 1}",
                allClassList,
                "Tin học",
                "Kiểm tra lấy điểm",
                examDate
            });
        }

        // 5 exams x 50 students = 250 pairs; omit 2 students per exam (10 total) => 240 submissions
        var kqRows = new List<object?[]>();
        var baiLamRows = new List<object?[]>();
        int subSeq = 1;
        for (int e = 0; e < exams.Length; e++)
        {
            var examCode = exams[e];
            var submitTime = new DateTime(2026, 9, 10, 8, 15, 0).AddDays(e * 14).ToString("yyyy-MM-dd HH:mm");

            for (int cIdx = 0; cIdx < classes.Length; cIdx++)
            {
                var cls = classes[cIdx];
                for (int stt = 1; stt <= 10; stt++)
                {
                    // Skip 2 students per exam -> 48 submissions/exam x 5 exams = 240 submissions
                    if (stt == 10 && (cIdx == 0 || cIdx == 4))
                        continue;

                    var studentCode = $"{cls}_HS{stt:D2}";
                    var subCode = $"SUB-{subSeq:D4}";
                    subSeq++;

                    double score;
                    string evalMode;
                    if (cIdx == 2 && stt == 9 && e == 0)
                    {
                        score = 0.0;
                        evalMode = "Kiểm tra - BỊ KHÓA 0 điểm (rời màn hình 3 lần)";
                    }
                    else if (cIdx == 1 && stt == 8 && e == 0)
                    {
                        score = 0.0; // Valid zero score
                        evalMode = "Kiểm tra lấy điểm";
                    }
                    else
                    {
                        score = Math.Round(4.5 + ((stt + cIdx + e) % 11) * 0.5, 2);
                        if (score > 10.0) score = 10.0;
                        evalMode = "Kiểm tra lấy điểm";
                    }

                    kqRows.Add(new object?[]
                    {
                        subCode,
                        examCode,
                        cls,
                        $"{cls}|{studentCode}",
                        score,
                        evalMode,
                        submitTime
                    });

                    // Populate BaiLam answers for KT01
                    if (e == 0)
                    {
                        var q1Earned = score >= 5.0 ? 0.5 : 0.0;
                        var q2Earned = score >= 7.0 ? 0.5 : 0.0;
                        baiLamRows.Add(new object?[] { subCode, 1, "Câu hỏi mẫu 1", "A. Đúng\nB. Sai", "A. Đúng", q1Earned > 0 ? "A. Đúng" : "B. Sai", q1Earned, 0.5 });
                        baiLamRows.Add(new object?[] { subCode, 2, "Câu hỏi mẫu 2", "A. HTTP\nB. FTP", "A. HTTP", q2Earned > 0 ? "A. HTTP" : "B. FTP", q2Earned, 0.5 });
                    }
                }
            }
        }

        return new TestWorkbookBuilder()
            .AddSheet("DanhSachLop", new[] { "Lớp", "STT", "Mã học sinh" }, lopRows)
            .AddSheet("DanhSachBai", new[] { "Mã đề", "Tên bài", "Lớp", "Môn", "Loại", "Ngày tạo" }, baiRows)
            .AddSheet("KetQua", new[] { "Mã bài", "Mã đề", "Lớp", "Mã học sinh", "Điểm (/10)", "Cách đánh giá", "Thời điểm nộp" }, kqRows)
            .AddSheet("BaiLam", new[] { "Mã bài", "Câu", "Nội dung câu", "Phương án / Các ý", "Đáp án đúng", "Học sinh chọn", "Điểm câu", "DiemToiDa" }, baiLamRows)
            .ToMemoryStream();
    }

    private static async Task AssertSampleWorkbookSmokeAndPartitionInvariantAsync(Stream workbookStream, string fileName)
    {
        using var scope = new TestDatabaseScope();

        using (var db = scope.CreateContext())
        {
            var result = await scope.CreateImportService(db)
                .ImportWorkbookAsync(workbookStream, fileName, replaceExisting: true);

            Assert.True(result.Success, string.Join(" | ", result.Errors));
        }

        using (var verifyDb = scope.CreateContext())
        {
            Assert.Equal(5, await verifyDb.Classes.CountAsync());
            Assert.Equal(5, await verifyDb.Exams.CountAsync());
            Assert.Equal(50, await verifyDb.Students.CountAsync());
            Assert.Equal(240, await verifyDb.Submissions.CountAsync());

            // Verify pseudonymization applied to all student rows
            var studentIds = await verifyDb.Students.Select(s => s.StudentPseudoId).ToListAsync();
            Assert.All(studentIds, id => Assert.StartsWith("HS-", id));

            // Verify 4-way partition invariant on EVERY exam/class pair
            var analytics = scope.CreateAnalyticsService(verifyDb);
            var examClasses = await verifyDb.ExamClasses
                .OrderBy(ec => ec.ExamCode)
                .ThenBy(ec => ec.ClassCode)
                .ToListAsync();

            Assert.NotEmpty(examClasses);
            foreach (var ec in examClasses)
            {
                var vm = await analytics.GetScoreDistributionAsync(ec.ExamCode, ec.ClassCode);
                Assert.True(vm.AssignedCount > 0, $"Expected assigned students for {ec.ExamCode}/{ec.ClassCode}");
                Assert.Equal(
                    vm.AssignedCount,
                    vm.ValidCount + vm.LockedOrInvalidCount + vm.NotSubmittedCount + vm.UnknownCount);
                Assert.Equal(vm.ValidCount, vm.Distribution.Sum(b => b.StudentCount));
                Assert.Equal(vm.AssignedCount, vm.StudentRows.Count);
            }
        }
    }
}
