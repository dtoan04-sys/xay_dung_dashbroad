using ExamAnalyticsDashboard.Models;
using ExamAnalyticsDashboard.Tests.TestHelpers;

namespace ExamAnalyticsDashboard.Tests;

public class AnalyticsServiceTests
{
    [Fact]
    public async Task ItemAnalysis_DifficultyIndex_HandCalculatedForBinaryAndPartialCredit()
    {
        using var scope = new TestDatabaseScope();
        using var db = scope.CreateContext();

        SeedBasicExam(db, "EX-DIFF", "10A1", 5);

        // 5 students:
        // Q-BIN-1   (max 1.00): 1, 1, 1, 0, 0         => p = 3 / 5 = 0.6000 (Trung bình, binary)
        // Q-BIN-2   (max 0.25): 0.25, 0.25, 0.25, 0.25, 0 => p = 4 / 5 = 0.8000 (Dễ, binary)
        // Q-TF-PART (max 1.00): 0, 0.1, 0.25, 0.5, 1.0 => p = 1.85 / 5 = 0.3700 (Khó, partial)
        // Q-PART-2  (max 2.00): 0, 0.5, 1.0, 1.5, 2.0  => p = 2.50 / 5 = 0.5000 (Trung bình, partial)
        double[] qBin1 = { 1.0, 1.0, 1.0, 0.0, 0.0 };
        double[] qBin2 = { 0.25, 0.25, 0.25, 0.25, 0.0 };
        double[] qTfPart = { 0.0, 0.1, 0.25, 0.5, 1.0 };
        double[] qPart2 = { 0.0, 0.5, 1.0, 1.5, 2.0 };

        for (int i = 0; i < 5; i++)
        {
            var subCode = $"SUB-EX-DIFF-{i + 1}";
            AddAnswer(db, subCode, "Q-BIN-1", 1, qBin1[i], 1.0);
            AddAnswer(db, subCode, "Q-BIN-2", 2, qBin2[i], 0.25);
            AddAnswer(db, subCode, "Q-TF-PART", 3, qTfPart[i], 1.0);
            AddAnswer(db, subCode, "Q-PART-2", 4, qPart2[i], 2.0);
        }
        await db.SaveChangesAsync();

        var vm = await scope.CreateAnalyticsService(db).GetItemAnalysisAsync("EX-DIFF", "10A1", null);
        Assert.Equal(4, vm.Questions.Count);

        var rBin1 = vm.Questions.Single(q => q.QuestionCode == "Q-BIN-1");
        Assert.True(rBin1.IsBinary);
        Assert.Equal(0.6000, rBin1.DifficultyIndex!.Value, 4);
        Assert.Equal("Trung bình", rBin1.DifficultyLabel);

        var rBin2 = vm.Questions.Single(q => q.QuestionCode == "Q-BIN-2");
        Assert.True(rBin2.IsBinary);
        Assert.Equal(0.8000, rBin2.DifficultyIndex!.Value, 4);
        Assert.Equal("Dễ", rBin2.DifficultyLabel);

        var rTf = vm.Questions.Single(q => q.QuestionCode == "Q-TF-PART");
        Assert.False(rTf.IsBinary);
        Assert.Equal(0.3700, rTf.DifficultyIndex!.Value, 4);
        Assert.Equal("Khó", rTf.DifficultyLabel);

        var rPart2 = vm.Questions.Single(q => q.QuestionCode == "Q-PART-2");
        Assert.False(rPart2.IsBinary);
        Assert.Equal(0.5000, rPart2.DifficultyIndex!.Value, 4);
        Assert.Equal("Trung bình", rPart2.DifficultyLabel);
    }

    [Fact]
    public async Task ItemAnalysis_CorrectedItemTotalPearson_HandCalculatedPositiveNegativeZeroVarianceAndSmallSample()
    {
        using var scope = new TestDatabaseScope();
        using var db = scope.CreateContext();

        SeedBasicExam(db, "EX-PEARSON", "10A1", 5);

        // 5 students across 4 items:
        // Q_ZERO   = [1, 1, 1, 1, 1] (zero variance -> PearsonR == null)
        // Q_ANCHOR = [0, 1, 2, 3, 4] (ability gradient)
        // Q_POS    = [0, 0, 1, 1, 1]
        // Q_NEG    = [1, 1, 0, 0, 0]
        // Totals T = [2, 3, 4, 5, 6]
        //
        // Hand calculation for Q_POS:
        //   Y = T - X = [2, 3, 3, 4, 5], meanX = 0.6, meanY = 3.4
        //   sumXY = 1.80, sumX2 = 1.20, sumY2 = 5.20
        //   r = 1.80 / sqrt(1.20 * 5.20) = 1.80 / sqrt(6.24) ≈ 0.72057669
        //   (Note: uncorrected Corr(X, T) would be 0.8660, proving item-rest subtraction!)
        //
        // Hand calculation for Q_NEG:
        //   Y = T - X = [1, 2, 4, 5, 6], meanX = 0.4, meanY = 3.6
        //   sumXY = -4.20, sumX2 = 1.20, sumY2 = 17.20
        //   r = -4.20 / sqrt(1.20 * 17.20) = -4.20 / sqrt(20.64) ≈ -0.92447345
        double[] qZero = { 1, 1, 1, 1, 1 };
        double[] qAnchor = { 0, 1, 2, 3, 4 };
        double[] qPos = { 0, 0, 1, 1, 1 };
        double[] qNeg = { 1, 1, 0, 0, 0 };

        for (int i = 0; i < 5; i++)
        {
            var subCode = $"SUB-EX-PEARSON-{i + 1}";
            AddAnswer(db, subCode, "Q_ZERO", 1, qZero[i], 1.0);
            AddAnswer(db, subCode, "Q_ANCHOR", 2, qAnchor[i], 4.0);
            AddAnswer(db, subCode, "Q_POS", 3, qPos[i], 1.0);
            AddAnswer(db, subCode, "Q_NEG", 4, qNeg[i], 1.0);
        }
        await db.SaveChangesAsync();

        var vm = await scope.CreateAnalyticsService(db).GetItemAnalysisAsync("EX-PEARSON", "10A1", null);

        // 1. Strong positive discrimination (corrected item-total r)
        var pos = vm.Questions.Single(q => q.QuestionCode == "Q_POS");
        double expectedPosR = 1.80 / Math.Sqrt(1.20 * 5.20);
        Assert.NotNull(pos.PearsonR);
        Assert.Equal(expectedPosR, pos.PearsonR!.Value, 4);
        Assert.True(pos.PearsonR > 0.3);
        Assert.False(pos.IsNegativeDiscrimination);
        Assert.Equal("Phân biệt tốt", pos.DiscriminationLabel);
        Assert.Equal(5, pos.PearsonN);
        Assert.True(pos.IsSmallSample);

        // 2. Negative discrimination
        var neg = vm.Questions.Single(q => q.QuestionCode == "Q_NEG");
        double expectedNegR = -4.20 / Math.Sqrt(1.20 * 17.20);
        Assert.NotNull(neg.PearsonR);
        Assert.Equal(expectedNegR, neg.PearsonR!.Value, 4);
        Assert.True(neg.PearsonR < 0);
        Assert.True(neg.IsNegativeDiscrimination);
        Assert.Contains("Nghịch đảo", neg.DiscriminationLabel);

        // 3. Zero-variance question -> PearsonR == null, reason populated
        var zero = vm.Questions.Single(q => q.QuestionCode == "Q_ZERO");
        Assert.Null(zero.PearsonR);
        Assert.False(string.IsNullOrWhiteSpace(zero.PearsonUnavailableReason));
        Assert.Equal("Chưa đủ dữ liệu", zero.DiscriminationLabel);
        Assert.False(zero.IsNegativeDiscrimination);

        // 4. Small sample reliability flag & DataLimitations warning (n = 5 < 20)
        Assert.Contains(vm.DataLimitations, msg =>
            msg.Contains("20") || msg.Contains("mẫu nhỏ", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ItemAnalysis_DiscriminationLabels_WeakAndAcceptableRanges()
    {
        using var scope = new TestDatabaseScope();
        using var db = scope.CreateContext();

        // Exam A: 10 students, 2 items (so T - X == Y directly)
        // Y = [0,1,2,3,4,5,6,7,8,9] (meanY = 4.5, sumY2 = 82.5)
        // X_weak = [0,1,0,1,0,1,0,1,0,1] (meanX = 0.5, sumX2 = 2.5, sumXY = 2.5)
        // r_weak = 2.5 / sqrt(2.5 * 82.5) = 1 / sqrt(33) ≈ 0.1741 -> "Phân biệt yếu"
        SeedBasicExam(db, "EX-WEAK", "10A1", 10);
        double[] xWeak = { 0, 1, 0, 1, 0, 1, 0, 1, 0, 1 };
        for (int i = 0; i < 10; i++)
        {
            var subCode = $"SUB-EX-WEAK-{i + 1}";
            AddAnswer(db, subCode, "Q_WEAK", 1, xWeak[i], 1.0);
            AddAnswer(db, subCode, "Q_BASE", 2, i, 9.0);
        }

        // Exam B: 10 students, 2 items
        // Y = [0,1,2,3,4,5,6,7,8,9]
        // X_acc = [0,0,1,1,0,1,0,1,0,1] (meanX = 0.5, sumX2 = 2.5, sumXY = 3.5)
        // r_acc = 3.5 / sqrt(2.5 * 82.5) ≈ 0.2437 -> "Chấp nhận được"
        SeedBasicExam(db, "EX-ACC", "10A1", 10);
        double[] xAcc = { 0, 0, 1, 1, 0, 1, 0, 1, 0, 1 };
        for (int i = 0; i < 10; i++)
        {
            var subCode = $"SUB-EX-ACC-{i + 1}";
            AddAnswer(db, subCode, "Q_ACC", 1, xAcc[i], 1.0);
            AddAnswer(db, subCode, "Q_BASE", 2, i, 9.0);
        }
        await db.SaveChangesAsync();

        var analytics = scope.CreateAnalyticsService(db);

        var weakVm = await analytics.GetItemAnalysisAsync("EX-WEAK", "10A1", null);
        var qWeak = weakVm.Questions.Single(q => q.QuestionCode == "Q_WEAK");
        Assert.Equal(2.5 / Math.Sqrt(2.5 * 82.5), qWeak.PearsonR!.Value, 4);
        Assert.Equal("Phân biệt yếu", qWeak.DiscriminationLabel);

        var accVm = await analytics.GetItemAnalysisAsync("EX-ACC", "10A1", null);
        var qAcc = accVm.Questions.Single(q => q.QuestionCode == "Q_ACC");
        Assert.Equal(3.5 / Math.Sqrt(2.5 * 82.5), qAcc.PearsonR!.Value, 4);
        Assert.Equal("Chấp nhận được", qAcc.DiscriminationLabel);
    }

    [Fact]
    public async Task ItemAnalysis_SampleSize20_IsSmallSampleFalseAndNoSmallSampleWarning()
    {
        using var scope = new TestDatabaseScope();
        using var db = scope.CreateContext();

        SeedBasicExam(db, "EX-N20", "10A1", 20);
        for (int i = 0; i < 20; i++)
        {
            var subCode = $"SUB-EX-N20-{i + 1}";
            AddAnswer(db, subCode, "Q1", 1, i >= 10 ? 1.0 : 0.0, 1.0);
            AddAnswer(db, subCode, "Q2", 2, i * 0.5, 10.0);
        }
        await db.SaveChangesAsync();

        var vm = await scope.CreateAnalyticsService(db).GetItemAnalysisAsync("EX-N20", "10A1", null);
        Assert.Equal(2, vm.Questions.Count);
        Assert.All(vm.Questions, q =>
        {
            Assert.Equal(20, q.PearsonN);
            Assert.False(q.IsSmallSample);
        });
        Assert.DoesNotContain(vm.DataLimitations, msg =>
            msg.Contains("n < 20", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("mẫu nhỏ", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ItemAnalysis_DistractorStats_ComputesCountsPercentagesCorrectFlagAndMetadata()
    {
        using var scope = new TestDatabaseScope();
        using var db = scope.CreateContext();

        SeedBasicExam(db, "EX-DIST", "10A1", 10);

        // 10 students on Q-MC:
        // 4 chose "B. HTTP" (correct -> 40%)
        // 3 chose "A. FTP"  (30%)
        // 2 chose "C. SMTP" (20%)
        // 1 blank (null / "(chưa trả lời)" -> "Bỏ trống", 10%)
        string?[] choices =
        {
            "B. HTTP", "B. HTTP", "B. HTTP", "B. HTTP",
            "A. FTP", "A. FTP", "A. FTP",
            "C. SMTP", "C. SMTP",
            null
        };

        for (int i = 0; i < 10; i++)
        {
            var subCode = $"SUB-EX-DIST-{i + 1}";
            var isCorrect = choices[i] == "B. HTTP";
            db.SubmissionAnswers.Add(new SubmissionAnswerEntity
            {
                SubmissionCode = subCode,
                QuestionCode = "Q-MC",
                QuestionVersion = "v1",
                ExamVersionCode = "DEFAULT",
                DisplayOrder = 1,
                EarnedScore = isCorrect ? 1.0 : 0.0,
                MaxScore = 1.0,
                IsBlank = choices[i] is null,
                IsBinary = true,
                QuestionContent = "Giao thức nào dùng để truyền tải siêu văn bản trên Web?",
                OptionsText = "A. FTP\nB. HTTP\nC. SMTP\nD. DNS",
                CorrectAnswer = "B. HTTP",
                StudentChoice = choices[i],
                CognitiveLevel = "NB",
                Topic = "Mạng máy tính"
            });
            // Add second item so item-rest correlation is well-defined
            AddAnswer(db, subCode, "Q-OTHER", 2, i >= 5 ? 1.0 : 0.0, 1.0);
        }
        await db.SaveChangesAsync();

        var vm = await scope.CreateAnalyticsService(db).GetItemAnalysisAsync("EX-DIST", "10A1", null);
        var q = vm.Questions.Single(x => x.QuestionCode == "Q-MC");

        Assert.Equal("Giao thức nào dùng để truyền tải siêu văn bản trên Web?", q.QuestionContent);
        Assert.Equal("A. FTP\nB. HTTP\nC. SMTP\nD. DNS", q.QuestionOptions);
        Assert.Equal("B. HTTP", q.CorrectAnswer);
        Assert.Equal("NB", q.CognitiveLevel);
        Assert.Equal("Mạng máy tính", q.Topic);

        Assert.Equal(4, q.DistractorStats.Count);
        Assert.Equal(new[] { 4, 3, 2, 1 }, q.DistractorStats.Select(d => d.Count).ToArray());
        Assert.Equal(10, q.DistractorStats.Sum(d => d.Count));
        Assert.Equal(100.0, q.DistractorStats.Sum(d => d.Percentage), 4);

        var correctStat = Assert.Single(q.DistractorStats, d => d.IsCorrect);
        Assert.Equal("B. HTTP", correctStat.OptionLabel);
        Assert.Equal(4, correctStat.Count);
        Assert.Equal(40.0, correctStat.Percentage, 4);

        var statA = q.DistractorStats.Single(d => d.OptionLabel == "A. FTP");
        Assert.Equal(3, statA.Count);
        Assert.Equal(30.0, statA.Percentage, 4);
        Assert.False(statA.IsCorrect);

        var statC = q.DistractorStats.Single(d => d.OptionLabel == "C. SMTP");
        Assert.Equal(2, statC.Count);
        Assert.Equal(20.0, statC.Percentage, 4);
        Assert.False(statC.IsCorrect);

        var blankStat = q.DistractorStats.Single(d => d.OptionLabel == "Bỏ trống");
        Assert.Equal(1, blankStat.Count);
        Assert.Equal(10.0, blankStat.Percentage, 4);
        Assert.False(blankStat.IsCorrect);
    }

    [Fact]
    public async Task DropAlerts_RollingBaselineTrigger_PopulatesStudentOrderAndAccurateLabelEvenWhenLatestTicksUp()
    {
        using var scope = new TestDatabaseScope();
        using var db = scope.CreateContext();

        db.Classes.Add(new ClassEntity { ClassCode = "10A1", ClassName = "Lớp 10A1", SchoolYear = "2025-2026" });
        db.Students.AddRange(
            new StudentEntity { StudentPseudoId = "HS-DROP", ClassCode = "10A1", StudentOrder = 7, IsActive = true },
            new StudentEntity { StudentPseudoId = "HS-STABLE", ClassCode = "10A1", StudentOrder = 12, IsActive = true },
            new StudentEntity { StudentPseudoId = "HS-RECOVER", ClassCode = "10A1", StudentOrder = 3, IsActive = true });

        // Explicit equivalent group ("TX-15P" != ExamType "Thường xuyên"), homogeneous names -> NOT inferred
        for (int e = 1; e <= 6; e++)
        {
            var code = $"TX0{e}";
            db.Exams.Add(new ExamEntity
            {
                ExamCode = code,
                ExamName = $"Kiểm tra thường xuyên {e}",
                ExamType = "Thường xuyên",
                Subject = "Tin học 10",
                EquivalentGroup = "TX-15P",
                MaxScore = 10.0,
                ExamDate = new DateTime(2026, 9, 1).AddDays(e * 7)
            });
            db.ExamClasses.Add(new ExamClassEntity { ExamCode = code, ClassCode = "10A1" });
        }

        // HS-DROP: [9.0, 9.0, 9.0, 5.0, 6.0]
        // Notice E5 (6.0) > E4 (5.0), yet BOTH are >= 1.0 below rolling 3-exam baseline:
        //   E4: baseline = (9+9+9)/3 = 9.00, drop = 4.00 >= 1.0
        //   E5: baseline = (9+9+5)/3 = 7.6667, drop = 1.6667 >= 1.0 -> ALERT ACTIVE!
        double[] dropScores = { 9.0, 9.0, 9.0, 5.0, 6.0 };
        for (int i = 0; i < dropScores.Length; i++)
        {
            AddSubmission(db, $"SUB-DROP-{i + 1}", $"TX0{i + 1}", "HS-DROP", "10A1", dropScores[i], SubmissionStatuses.Valid, new DateTime(2026, 9, 1).AddDays((i + 1) * 7));
        }

        // HS-STABLE: 5 valid [7.5, 7.5, 7.5, 7.5, 7.5] + 1 LOCKED attempt on TX06 (must be excluded)
        for (int i = 0; i < 5; i++)
        {
            AddSubmission(db, $"SUB-STAB-{i + 1}", $"TX0{i + 1}", "HS-STABLE", "10A1", 7.5, SubmissionStatuses.Valid, new DateTime(2026, 9, 1).AddDays((i + 1) * 7));
        }
        AddSubmission(db, "SUB-STAB-6", "TX06", "HS-STABLE", "10A1", 0.0, SubmissionStatuses.Locked, new DateTime(2026, 9, 1).AddDays(42));

        // HS-RECOVER: [9.0, 9.0, 9.0, 7.0, 6.5, 8.5] -> triggered on E5, recovered on E6
        double[] recScores = { 9.0, 9.0, 9.0, 7.0, 6.5, 8.5 };
        for (int i = 0; i < recScores.Length; i++)
        {
            AddSubmission(db, $"SUB-REC-{i + 1}", $"TX0{i + 1}", "HS-RECOVER", "10A1", recScores[i], SubmissionStatuses.Valid, new DateTime(2026, 9, 1).AddDays((i + 1) * 7));
        }

        await db.SaveChangesAsync();

        var vm = await scope.CreateAnalyticsService(db).GetDropAlertsAsync("Tin học 10", "TX-15P", "10A1");

        Assert.False(vm.IsInferredGroup);
        var alert = Assert.Single(vm.Alerts);
        Assert.Equal("HS-DROP", alert.StudentPseudoId);
        Assert.Equal(7, alert.StudentOrder);
        Assert.True(alert.IsAlertActive);
        Assert.Equal(5, alert.ValidExamCount);
        Assert.Contains("2 bài gần nhất liên tiếp thấp hơn mức nền", alert.TriggerReason);

        // Verify hand-calculated rolling baseline values
        var step4 = alert.History[3];
        Assert.Equal(9.0, step4.BaselineAverage!.Value, 4);
        Assert.Equal(4.0, step4.DropAmount!.Value, 4);
        Assert.True(step4.IsDropAtLeastOnePoint);
        Assert.False(step4.TriggeredAlertHere);

        var step5 = alert.History[4];
        Assert.Equal(23.0 / 3.0, step5.BaselineAverage!.Value, 4);
        Assert.Equal((23.0 / 3.0) - 6.0, step5.DropAmount!.Value, 4);
        Assert.True(step5.IsDropAtLeastOnePoint);
        Assert.True(step5.TriggeredAlertHere);

        // Verify StudentOrder populated on all MonitoredStudents and locked excluded count works
        Assert.Equal(3, vm.MonitoredStudents.Count);
        var stableRow = vm.MonitoredStudents.Single(r => r.StudentPseudoId == "HS-STABLE");
        Assert.Equal(12, stableRow.StudentOrder);
        Assert.False(stableRow.IsAlertActive);
        Assert.Equal(1, stableRow.ExcludedAttemptCount);

        var recoverRow = vm.MonitoredStudents.Single(r => r.StudentPseudoId == "HS-RECOVER");
        Assert.Equal(3, recoverRow.StudentOrder);
        Assert.False(recoverRow.IsAlertActive);
        Assert.Contains(recoverRow.History, h => h.TriggeredAlertHere);
    }

    [Fact]
    public async Task DropAlerts_InferredGroup_WhenEquivalentGroupMatchesExamType_SetsFlagAndWarning()
    {
        using var scope = new TestDatabaseScope();
        using var db = scope.CreateContext();

        db.Classes.Add(new ClassEntity { ClassCode = "10A1", ClassName = "Lớp 10A1", SchoolYear = "2025-2026" });
        db.Students.Add(new StudentEntity { StudentPseudoId = "HS-1", ClassCode = "10A1", StudentOrder = 1, IsActive = true });

        // EquivalentGroup == ExamType simulates 1.12.0 auto-inferred grouping from column 'Loại'
        for (int e = 1; e <= 5; e++)
        {
            db.Exams.Add(new ExamEntity
            {
                ExamCode = $"KT0{e}",
                ExamName = $"Bài kiểm tra {e}",
                ExamType = "Kiểm tra lấy điểm",
                Subject = "Tin học 10",
                EquivalentGroup = "Kiểm tra lấy điểm",
                MaxScore = 10.0,
                ExamDate = new DateTime(2026, 9, 1).AddDays(e * 7)
            });
            AddSubmission(db, $"SUB-{e}", $"KT0{e}", "HS-1", "10A1", 8.0, SubmissionStatuses.Valid, new DateTime(2026, 9, 1).AddDays(e * 7));
        }
        await db.SaveChangesAsync();

        var vm = await scope.CreateAnalyticsService(db).GetDropAlertsAsync("Tin học 10", "Kiểm tra lấy điểm", "10A1");
        Assert.True(vm.IsInferredGroup);
        Assert.NotEmpty(vm.DataLimitations);
    }

    [Fact]
    public async Task DropAlerts_InferredGroup_WhenExamNamesMixScopes_SetsFlagAndWarning()
    {
        using var scope = new TestDatabaseScope();
        using var db = scope.CreateContext();

        db.Classes.Add(new ClassEntity { ClassCode = "10A1", ClassName = "Lớp 10A1", SchoolYear = "2025-2026" });
        db.Students.Add(new StudentEntity { StudentPseudoId = "HS-1", ClassCode = "10A1", StudentOrder = 1, IsActive = true });

        // Distinct EquivalentGroup != ExamType, but exam names mix "thường xuyên" and "giữa kỳ"
        db.Exams.AddRange(
            new ExamEntity
            {
                ExamCode = "E1",
                ExamName = "Kiểm tra thường xuyên 1",
                ExamType = "Tự định nghĩa",
                Subject = "Tin học 10",
                EquivalentGroup = "NHOM-CHUNG",
                MaxScore = 10.0,
                ExamDate = new DateTime(2026, 9, 10)
            },
            new ExamEntity
            {
                ExamCode = "E2",
                ExamName = "Kiểm tra giữa kỳ I",
                ExamType = "Tự định nghĩa",
                Subject = "Tin học 10",
                EquivalentGroup = "NHOM-CHUNG",
                MaxScore = 10.0,
                ExamDate = new DateTime(2026, 10, 20)
            });
        AddSubmission(db, "S1", "E1", "HS-1", "10A1", 8.0, SubmissionStatuses.Valid, new DateTime(2026, 9, 10));
        AddSubmission(db, "S2", "E2", "HS-1", "10A1", 7.0, SubmissionStatuses.Valid, new DateTime(2026, 10, 20));
        await db.SaveChangesAsync();

        var vm = await scope.CreateAnalyticsService(db).GetDropAlertsAsync("Tin học 10", "NHOM-CHUNG", "10A1");
        Assert.True(vm.IsInferredGroup);
        Assert.NotEmpty(vm.DataLimitations);
    }

    [Fact]
    public async Task ScoreDistribution_LegacyValidSubmissionWithNullScore_TreatedAsUnknownAndPartitionInvariantHolds()
    {
        using var scope = new TestDatabaseScope();
        using var db = scope.CreateContext();

        db.Classes.Add(new ClassEntity { ClassCode = "10A1", ClassName = "Lớp 10A1", SchoolYear = "2025-2026" });
        db.Students.AddRange(
            new StudentEntity { StudentPseudoId = "HS-1", ClassCode = "10A1", StudentOrder = 1, IsActive = true },
            new StudentEntity { StudentPseudoId = "HS-2", ClassCode = "10A1", StudentOrder = 2, IsActive = true },
            new StudentEntity { StudentPseudoId = "HS-3", ClassCode = "10A1", StudentOrder = 3, IsActive = true });
        db.Exams.Add(new ExamEntity
        {
            ExamCode = "EX-LEG",
            ExamName = "Đề dữ liệu cũ",
            ExamType = "Thường xuyên",
            Subject = "Tin học 10",
            MaxScore = 10.0,
            ExamDate = new DateTime(2026, 10, 1)
        });
        db.ExamClasses.Add(new ExamClassEntity { ExamCode = "EX-LEG", ClassCode = "10A1" });

        // HS-1: Valid with score
        AddSubmission(db, "S-OK", "EX-LEG", "HS-1", "10A1", 8.0, SubmissionStatuses.Valid, new DateTime(2026, 10, 1));
        // HS-2: Legacy corrupt row — Status == VALID but Score10 == null
        db.Submissions.Add(new SubmissionEntity
        {
            SubmissionCode = "S-LEGACY-NULL",
            ExamCode = "EX-LEG",
            StudentPseudoId = "HS-2",
            ClassCode = "10A1",
            SubmittedAt = new DateTime(2026, 10, 1),
            RawScore = null,
            MaxScore = 10.0,
            Score10 = null,
            Status = SubmissionStatuses.Valid,
            IsOfficial = true
        });
        // HS-3: Not submitted
        await db.SaveChangesAsync();

        var vm = await scope.CreateAnalyticsService(db).GetScoreDistributionAsync("EX-LEG", "10A1");
        Assert.Equal(3, vm.AssignedCount);
        Assert.Equal(1, vm.ValidCount);
        Assert.Equal(0, vm.LockedOrInvalidCount);
        Assert.Equal(1, vm.UnknownCount);
        Assert.Equal(1, vm.NotSubmittedCount);
        Assert.Equal(vm.AssignedCount, vm.ValidCount + vm.LockedOrInvalidCount + vm.NotSubmittedCount + vm.UnknownCount);

        var legacyRow = Assert.Single(vm.StudentRows, r => r.StudentPseudoId == "HS-2");
        Assert.Equal(SubmissionStatuses.Unknown, legacyRow.Status);
        Assert.Equal("Chưa xác định", legacyRow.StatusLabel);
    }

    private static void SeedBasicExam(ExamAnalyticsDashboard.Data.AppDbContext db, string examCode, string classCode, int studentCount)
    {
        if (!db.Classes.Local.Any(c => c.ClassCode == classCode) && db.Classes.Find(classCode) is null)
        {
            db.Classes.Add(new ClassEntity
            {
                ClassCode = classCode,
                ClassName = $"Lớp {classCode}",
                SchoolYear = "2025-2026"
            });
        }

        db.Exams.Add(new ExamEntity
        {
            ExamCode = examCode,
            ExamName = $"Đề {examCode}",
            ExamType = "Thường xuyên",
            Subject = "Tin học 10",
            EquivalentGroup = "TX-15P",
            MaxScore = 10.0,
            ExamDate = new DateTime(2026, 10, 1)
        });
        db.ExamClasses.Add(new ExamClassEntity { ExamCode = examCode, ClassCode = classCode });

        for (int i = 1; i <= studentCount; i++)
        {
            var pseudoId = $"HS-{examCode}-{i:D2}";
            db.Students.Add(new StudentEntity
            {
                StudentPseudoId = pseudoId,
                ClassCode = classCode,
                StudentOrder = i,
                IsActive = true
            });
            db.Submissions.Add(new SubmissionEntity
            {
                SubmissionCode = $"SUB-{examCode}-{i}",
                ExamCode = examCode,
                StudentPseudoId = pseudoId,
                ClassCode = classCode,
                ExamVersionCode = "DEFAULT",
                SubmittedAt = new DateTime(2026, 10, 1, 8, 15, 0),
                RawScore = 5.0,
                MaxScore = 10.0,
                Score10 = 5.0,
                Status = SubmissionStatuses.Valid,
                IsOfficial = true
            });
        }
    }

    private static void AddAnswer(
        ExamAnalyticsDashboard.Data.AppDbContext db,
        string submissionCode,
        string questionCode,
        int displayOrder,
        double earnedScore,
        double maxScore)
    {
        db.SubmissionAnswers.Add(new SubmissionAnswerEntity
        {
            SubmissionCode = submissionCode,
            QuestionCode = questionCode,
            QuestionVersion = "v1",
            ExamVersionCode = "DEFAULT",
            DisplayOrder = displayOrder,
            EarnedScore = earnedScore,
            MaxScore = maxScore,
            IsBlank = false,
            IsBinary = Math.Abs(earnedScore) < 1e-9 || Math.Abs(earnedScore - maxScore) < 1e-9
        });
    }

    private static void AddSubmission(
        ExamAnalyticsDashboard.Data.AppDbContext db,
        string subCode,
        string examCode,
        string pseudoId,
        string classCode,
        double score10,
        string status,
        DateTime submittedAt)
    {
        db.Submissions.Add(new SubmissionEntity
        {
            SubmissionCode = subCode,
            ExamCode = examCode,
            StudentPseudoId = pseudoId,
            ClassCode = classCode,
            ExamVersionCode = "DEFAULT",
            SubmittedAt = submittedAt,
            RawScore = score10,
            MaxScore = 10.0,
            Score10 = score10,
            Status = status,
            IsOfficial = true
        });
    }
}
