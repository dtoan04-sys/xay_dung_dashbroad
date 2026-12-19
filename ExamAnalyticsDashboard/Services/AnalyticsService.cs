using System.Globalization;
using System.Text;
using ExamAnalyticsDashboard.Data;
using ExamAnalyticsDashboard.Models;
using Microsoft.EntityFrameworkCore;

namespace ExamAnalyticsDashboard.Services;

public class AnalyticsService
{
    private readonly AppDbContext _db;

    public AnalyticsService(AppDbContext db)
    {
        _db = db;
    }

    public async Task<DashboardViewModel> GetScoreDistributionAsync(string? examCode, string? classCode)
    {
        var vm = new DashboardViewModel
        {
            Exams = await _db.Exams
                .OrderBy(e => e.ExamDate)
                .ThenBy(e => e.ExamCode)
                .ToListAsync()
        };

        var requestedExam = examCode?.Trim();
        var selectedExam = string.IsNullOrEmpty(requestedExam)
            ? vm.Exams.LastOrDefault()
            : vm.Exams.Find(e => e.ExamCode.Equals(requestedExam, StringComparison.OrdinalIgnoreCase));

        if (selectedExam is null)
        {
            if (!string.IsNullOrEmpty(requestedExam))
                vm.FilterMessage = $"Không tìm thấy bài kiểm tra '{requestedExam}'. Hãy chọn một bài trong danh sách.";
            return vm;
        }

        vm.SelectedExam = selectedExam;
        vm.SelectedExamCode = selectedExam.ExamCode;

        vm.Classes = await (
            from ec in _db.ExamClasses
            join c in _db.Classes on ec.ClassCode equals c.ClassCode
            where ec.ExamCode == selectedExam.ExamCode
            orderby c.ClassCode
            select c
        ).ToListAsync();

        var requestedClass = classCode?.Trim();
        var selectedClass = string.IsNullOrEmpty(requestedClass)
            ? vm.Classes.FirstOrDefault()
            : vm.Classes.Find(c => c.ClassCode.Equals(requestedClass, StringComparison.OrdinalIgnoreCase));

        if (selectedClass is null)
        {
            vm.FilterMessage = vm.Classes.Count == 0
                ? $"Bài kiểm tra '{selectedExam.ExamCode}' chưa được gán cho lớp nào."
                : $"Lớp '{requestedClass}' chưa được gán cho bài kiểm tra '{selectedExam.ExamCode}'.";
            return vm;
        }

        vm.SelectedClassCode = selectedClass.ClassCode;

        // Mẫu số: danh sách học sinh được giao bài
        var assignedStudentIds = await _db.ExamAssignments
            .Where(a => a.ExamCode == selectedExam.ExamCode && a.ClassCode == selectedClass.ClassCode)
            .Select(a => a.StudentPseudoId)
            .Distinct()
            .ToListAsync();

        if (!selectedExam.HasExplicitAssignmentList)
        {
            vm.DataLimitations.Add("Nguồn chưa có tab 'DanhSachGiaoBai' riêng: số liệu 'Chưa nộp' đang đối chiếu theo danh sách học sinh đang học trong 'DanhSachLop' của lớp này.");
        }

        if (assignedStudentIds.Count == 0)
        {
            assignedStudentIds = await _db.Students
                .Where(s => s.ClassCode == selectedClass.ClassCode && s.IsActive)
                .Select(s => s.StudentPseudoId)
                .Distinct()
                .ToListAsync();
        }

        var officialSubs = await _db.Submissions
            .Where(s => s.ExamCode == selectedExam.ExamCode
                        && s.ClassCode == selectedClass.ClassCode
                        && s.IsOfficial)
            .ToListAsync();

        var assignedSet = assignedStudentIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var sub in officialSubs)
            assignedSet.Add(sub.StudentPseudoId);

        vm.AssignedCount = assignedSet.Count;

        var validSubs = officialSubs
            .Where(s => s.Status == SubmissionStatuses.Valid && s.Score10.HasValue)
            .ToList();

        var lockedOrInvalid = officialSubs
            .Where(s => s.Status is SubmissionStatuses.Locked or SubmissionStatuses.Invalid)
            .ToList();

        var unknownSubs = officialSubs
            .Where(s => s.Status == SubmissionStatuses.Unknown
                        || (s.Status == SubmissionStatuses.Valid && !s.Score10.HasValue)
                        || s.Status is not (SubmissionStatuses.Valid or SubmissionStatuses.Locked or SubmissionStatuses.Invalid))
            .ToList();

        var submittedStudentSet = officialSubs
            .Select(s => s.StudentPseudoId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        vm.ValidCount = validSubs.Count;
        vm.ValidZeroCount = validSubs.Count(s => Math.Abs(s.Score10!.Value) < 1e-9);
        vm.LockedOrInvalidCount = lockedOrInvalid.Count;
        vm.UnknownCount = unknownSubs.Count;
        vm.NotSubmittedCount = assignedSet.Count(id => !submittedStudentSet.Contains(id));

        if (vm.UnknownCount > 0)
        {
            vm.DataLimitations.Add($"Có {vm.UnknownCount} lượt thuộc nhóm 'Chưa xác định' do dữ liệu nguồn thiếu cột trạng thái, thiếu điểm hoặc không rõ nguyên nhân 0 điểm; các lượt này không đưa vào biểu đồ phổ điểm.");
        }

        if (validSubs.Count > 0)
        {
            var scores = validSubs.Select(s => s.Score10!.Value).OrderBy(x => x).ToList();
            vm.AverageScore = scores.Average();
            int mid = scores.Count / 2;
            vm.MedianScore = scores.Count % 2 == 1
                ? scores[mid]
                : (scores[mid - 1] + scores[mid]) / 2.0;
        }

        // 10 khoảng điểm: [0,1), [1,2), ..., [8,9), [9,10]
        var buckets = new List<ScoreBucketRow>();
        for (int i = 0; i < 10; i++)
        {
            string label = i < 9 ? $"[{i}, {i + 1})" : "[9, 10]";
            int count = validSubs.Count(s =>
            {
                double sc = s.Score10!.Value;
                return i < 9 ? (sc >= i && sc < i + 1) : (sc >= 9 && sc <= 10.0001);
            });
            buckets.Add(new ScoreBucketRow
            {
                BucketIndex = i,
                BucketLabel = label,
                StudentCount = count
            });
        }
        vm.Distribution = buckets;

        vm.NonValidSubmissions = lockedOrInvalid
            .Concat(unknownSubs)
            .Select(s =>
            {
                var effectiveStatus = s.Status is SubmissionStatuses.Locked or SubmissionStatuses.Invalid
                    ? s.Status
                    : SubmissionStatuses.Unknown;
                var defaultReason = s.Status == SubmissionStatuses.Valid && !s.Score10.HasValue
                    ? "Trạng thái hợp lệ nhưng thiếu điểm trong nguồn (cần rà soát)"
                    : "(Nguồn chưa ghi lý do)";

                return new SubmissionSummaryRow
                {
                    SubmissionCode = s.SubmissionCode,
                    StudentPseudoId = s.StudentPseudoId,
                    Status = effectiveStatus,
                    StatusLabel = effectiveStatus switch
                    {
                        SubmissionStatuses.Locked => "Bị khóa",
                        SubmissionStatuses.Invalid => "Không hợp lệ / Hủy",
                        _ => "Chưa xác định"
                    },
                    InvalidReason = string.IsNullOrWhiteSpace(s.InvalidReason)
                        ? defaultReason
                        : s.InvalidReason,
                    Score10 = s.Score10,
                    SubmittedAt = s.SubmittedAt
                };
            })
            .OrderBy(s => s.Status)
            .ThenBy(s => s.StudentPseudoId)
            .ToList();

        // Danh sách học sinh của lớp để giáo viên tra cứu điểm kém / bị khóa / chưa nộp (giả danh, đối chiếu bằng STT + Lớp)
        var studentOrderMap = await _db.Students
            .Where(s => s.ClassCode == selectedClass.ClassCode)
            .ToDictionaryAsync(s => s.StudentPseudoId, s => s.StudentOrder, StringComparer.OrdinalIgnoreCase);

        var officialByStudent = officialSubs
            .GroupBy(s => s.StudentPseudoId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var studentRows = new List<StudentScoreRow>(assignedSet.Count);
        foreach (var pseudoId in assignedSet)
        {
            studentOrderMap.TryGetValue(pseudoId, out var orderNo);
            if (officialByStudent.TryGetValue(pseudoId, out var sub))
            {
                var effectiveStatus = sub.Status switch
                {
                    SubmissionStatuses.Valid when sub.Score10.HasValue => SubmissionStatuses.Valid,
                    SubmissionStatuses.Locked => SubmissionStatuses.Locked,
                    SubmissionStatuses.Invalid => SubmissionStatuses.Invalid,
                    _ => SubmissionStatuses.Unknown
                };

                var statusLabel = effectiveStatus switch
                {
                    SubmissionStatuses.Valid when Math.Abs(sub.Score10!.Value) < 1e-9 => "Điểm 0 hợp lệ",
                    SubmissionStatuses.Valid => "Hợp lệ",
                    SubmissionStatuses.Locked => "Bị khóa",
                    SubmissionStatuses.Invalid => "Không hợp lệ / Hủy",
                    _ => "Chưa xác định"
                };

                var note = !string.IsNullOrWhiteSpace(sub.InvalidReason)
                    ? sub.InvalidReason
                    : (effectiveStatus == SubmissionStatuses.Valid && sub.Score10!.Value < 5.0
                        ? "Cần kèm thêm"
                        : (sub.Status == SubmissionStatuses.Valid && !sub.Score10.HasValue
                            ? "Trạng thái hợp lệ nhưng thiếu điểm trong nguồn (cần rà soát)"
                            : null));

                studentRows.Add(new StudentScoreRow
                {
                    StudentOrder = orderNo,
                    ClassCode = selectedClass.ClassCode,
                    StudentPseudoId = pseudoId,
                    Score10 = sub.Score10,
                    Status = effectiveStatus,
                    StatusLabel = statusLabel,
                    Note = note,
                    CorrectCount = sub.CorrectCount,
                    TotalQuestions = sub.TotalQuestions,
                    SubmittedAt = sub.SubmittedAt
                });
            }
            else
            {
                studentRows.Add(new StudentScoreRow
                {
                    StudentOrder = orderNo,
                    ClassCode = selectedClass.ClassCode,
                    StudentPseudoId = pseudoId,
                    Score10 = null,
                    Status = "NOT_SUBMITTED",
                    StatusLabel = "Chưa nộp",
                    Note = "Chưa có bài nộp trong nguồn",
                    SubmittedAt = null
                });
            }
        }

        vm.StudentRows = studentRows
            .OrderBy(r => r.Status == SubmissionStatuses.Valid ? 0 : (r.Status is SubmissionStatuses.Locked or SubmissionStatuses.Invalid ? 1 : 2))
            .ThenBy(r => r.Score10 ?? 999.0)
            .ThenBy(r => r.StudentOrder ?? int.MaxValue)
            .ThenBy(r => r.StudentPseudoId)
            .ToList();

        return vm;
    }

    public async Task<ItemAnalysisViewModel> GetItemAnalysisAsync(string? examCode, string? classCode, string? examVersion)
    {
        var vm = new ItemAnalysisViewModel
        {
            Exams = await _db.Exams
                .OrderBy(e => e.ExamDate)
                .ThenBy(e => e.ExamCode)
                .ToListAsync()
        };

        var requestedExam = examCode?.Trim();
        ExamEntity? selectedExam;
        if (string.IsNullOrEmpty(requestedExam))
        {
            var examCodesWithAnswers = await (
                from a in _db.SubmissionAnswers
                join s in _db.Submissions on a.SubmissionCode equals s.SubmissionCode
                select s.ExamCode
            ).Distinct().ToListAsync();

            selectedExam = vm.Exams.LastOrDefault(e =>
                examCodesWithAnswers.Contains(e.ExamCode, StringComparer.OrdinalIgnoreCase))
                ?? vm.Exams.LastOrDefault();
        }
        else
        {
            selectedExam = vm.Exams.Find(e => e.ExamCode.Equals(requestedExam, StringComparison.OrdinalIgnoreCase));
        }

        if (selectedExam is null)
            return vm;

        vm.SelectedExamCode = selectedExam.ExamCode;
        vm.Classes = await (
            from ec in _db.ExamClasses
            join c in _db.Classes on ec.ClassCode equals c.ClassCode
            where ec.ExamCode == selectedExam.ExamCode
            orderby c.ClassCode
            select c
        ).ToListAsync();

        vm.SelectedClassCode = string.IsNullOrWhiteSpace(classCode) ? null : classCode.Trim();

        var subQuery = _db.Submissions
            .Where(s => s.ExamCode == selectedExam.ExamCode
                        && s.Status == SubmissionStatuses.Valid
                        && s.IsOfficial);

        if (!string.IsNullOrEmpty(vm.SelectedClassCode))
            subQuery = subQuery.Where(s => s.ClassCode == vm.SelectedClassCode);

        var validSubs = await subQuery.ToListAsync();
        if (validSubs.Count == 0)
        {
            vm.FilterMessage = "Chưa có lượt nộp hợp lệ cho bộ lọc hiện tại.";
            return vm;
        }

        var subCodes = validSubs.Select(s => s.SubmissionCode).ToList();
        var allAnswers = await _db.SubmissionAnswers
            .Where(a => subCodes.Contains(a.SubmissionCode))
            .ToListAsync();

        if (allAnswers.Count == 0)
        {
            vm.DataLimitations.Add("Bài kiểm tra này chưa có dữ liệu chi tiết từng câu từ tab 'BaiLam'. Hãy bổ sung tab 'BaiLam' (mã lượt làm, mã câu, điểm đạt, điểm tối đa) vào file Excel nguồn.");
            return vm;
        }

        vm.ExamVersions = allAnswers
            .Select(a => a.ExamVersionCode)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(v => v)
            .ToList();

        var selectedVer = string.IsNullOrWhiteSpace(examVersion)
            ? (vm.ExamVersions.Count == 1 ? vm.ExamVersions[0] : null)
            : vm.ExamVersions.FirstOrDefault(v => v.Equals(examVersion.Trim(), StringComparison.OrdinalIgnoreCase));
        vm.SelectedExamVersion = selectedVer;

        var filteredAnswers = string.IsNullOrEmpty(selectedVer)
            ? allAnswers
            : allAnswers.Where(a => a.ExamVersionCode.Equals(selectedVer, StringComparison.OrdinalIgnoreCase)).ToList();

        if (vm.ExamVersions.Count > 1 && string.IsNullOrEmpty(selectedVer))
        {
            vm.DataLimitations.Add($"Đề này có {vm.ExamVersions.Count} phiên bản đề ({string.Join(", ", vm.ExamVersions)}). Tương quan Pearson được tính riêng trong từng phiên bản đề để đảm bảo cùng tập câu hỏi.");
        }

        // Nhóm theo từng phiên bản đề để tính tổng điểm các câu còn lại (item-rest)
        var answersByVersion = filteredAnswers.GroupBy(a => a.ExamVersionCode, StringComparer.OrdinalIgnoreCase);

        foreach (var verGroup in answersByVersion.OrderBy(g => g.Key))
        {
            var verAnswers = verGroup.ToList();
            var subTotals = verAnswers
                .GroupBy(a => a.SubmissionCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    g => g.Key,
                    g => new { Total = g.Sum(x => x.EarnedScore), Count = g.Count() },
                    StringComparer.OrdinalIgnoreCase);

            var questionGroups = verAnswers
                .GroupBy(a => new { a.QuestionCode, a.QuestionVersion })
                .OrderBy(g => g.Min(x => x.DisplayOrder))
                .ThenBy(g => g.Key.QuestionCode);

            foreach (var qg in questionGroups)
            {
                var rows = qg.ToList();
                int n = rows.Count;
                double maxQ = rows.Max(x => x.MaxScore);
                if (maxQ <= 0) maxQ = 1.0;

                bool isBinary = rows.All(x => Math.Abs(x.EarnedScore) < 1e-9 || Math.Abs(x.EarnedScore - x.MaxScore) < 1e-9);
                double difficulty = rows.Average(x => x.MaxScore > 0 ? x.EarnedScore / x.MaxScore : 0.0);

                // Item-rest Pearson correlation
                var pairs = new List<(double X, double Y)>();
                bool onlyOneQuestion = true;
                foreach (var ans in rows)
                {
                    if (subTotals.TryGetValue(ans.SubmissionCode, out var st) && st.Count > 1)
                    {
                        onlyOneQuestion = false;
                        double restScore = st.Total - ans.EarnedScore;
                        pairs.Add((ans.EarnedScore, restScore));
                    }
                }

                double? pearsonR = null;
                string? unavailableReason = null;

                if (onlyOneQuestion)
                {
                    unavailableReason = "Đề chỉ có 1 câu (không có phần còn lại)";
                }
                else if (pairs.Count < 3)
                {
                    unavailableReason = $"Thiếu cặp điểm để tính ổn định (n = {pairs.Count} < 3)";
                }
                else
                {
                    var (r, reason) = ComputePearson(pairs);
                    pearsonR = r;
                    unavailableReason = reason;
                }

                var questionContent = rows.Select(x => x.QuestionContent).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim();
                var questionOptions = rows.Select(x => x.OptionsText).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim();
                var correctAnswer = rows.Select(x => x.CorrectAnswer).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim();
                var cognitiveLevel = rows.Select(x => x.CognitiveLevel).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim();
                var topic = rows.Select(x => x.Topic).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim();
                var distractorStats = BuildDistractorStats(rows, correctAnswer);

                vm.Questions.Add(new QuestionAnalysisRow
                {
                    QuestionCode = qg.Key.QuestionCode,
                    QuestionVersion = qg.Key.QuestionVersion,
                    ExamVersionCode = verGroup.Key,
                    SampleDisplayOrder = rows.Min(x => x.DisplayOrder),
                    IsBinary = isBinary,
                    MaxScore = maxQ,
                    AttemptCount = n,
                    BlankCount = rows.Count(x => x.IsBlank),
                    DifficultyIndex = difficulty,
                    DifficultyLabel = difficulty >= 0.80 ? "Dễ" : (difficulty >= 0.40 ? "Trung bình" : "Khó"),
                    PearsonR = pearsonR,
                    PearsonN = pairs.Count,
                    PearsonUnavailableReason = unavailableReason,
                    DiscriminationLabel = GetDiscriminationLabel(pearsonR),
                    QuestionContent = questionContent,
                    QuestionOptions = questionOptions,
                    CorrectAnswer = correctAnswer,
                    CognitiveLevel = cognitiveLevel,
                    Topic = topic,
                    DistractorStats = distractorStats
                });
            }
        }

        var smallSampleQuestions = vm.Questions.Where(q => q.IsSmallSample).ToList();
        if (smallSampleQuestions.Count > 0)
        {
            int minN = smallSampleQuestions.Min(q => q.PearsonN);
            int maxN = smallSampleQuestions.Max(q => q.PearsonN);
            string nRange = minN == maxN ? $"n = {minN}" : $"n = {minN}–{maxN}";
            vm.DataLimitations.Add(
                $"Cỡ mẫu nhỏ ({nRange} < 20 trên {smallSampleQuestions.Count}/{vm.Questions.Count} câu hỏi): Hệ số tương quan Pearson r có phương sai (dao động) lớn khi n < 20, kết quả đánh giá độ phân biệt chỉ mang tính tham khảo.");
        }

        return vm;
    }

    public async Task<DropAlertViewModel> GetDropAlertsAsync(string? subject, string? equivalentGroup, string? classCode)
    {
        var allExams = await _db.Exams.ToListAsync();
        var vm = new DropAlertViewModel
        {
            Subjects = allExams
                .Select(e => e.Subject)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s)
                .ToList(),
            Classes = await _db.Classes.OrderBy(c => c.ClassCode).ToListAsync()
        };

        var examsWithoutGroup = allExams.Count(e => string.IsNullOrWhiteSpace(e.EquivalentGroup));
        if (examsWithoutGroup > 0)
        {
            vm.DataLimitations.Add($"Có {examsWithoutGroup} bài kiểm tra chưa gán 'Nhóm bài tương đương' trong DanhSachBai nên không được đưa vào chuỗi so sánh tụt điểm.");
        }

        vm.SelectedSubject = string.IsNullOrWhiteSpace(subject)
            ? vm.Subjects.FirstOrDefault()
            : vm.Subjects.FirstOrDefault(s => s.Equals(subject.Trim(), StringComparison.OrdinalIgnoreCase));

        if (string.IsNullOrEmpty(vm.SelectedSubject))
            return vm;

        vm.EquivalentGroups = allExams
            .Where(e => e.Subject.Equals(vm.SelectedSubject, StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(e.EquivalentGroup))
            .Select(e => e.EquivalentGroup!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g)
            .ToList();

        vm.SelectedEquivalentGroup = string.IsNullOrWhiteSpace(equivalentGroup)
            ? vm.EquivalentGroups.FirstOrDefault()
            : vm.EquivalentGroups.FirstOrDefault(g => g.Equals(equivalentGroup.Trim(), StringComparison.OrdinalIgnoreCase));

        vm.SelectedClassCode = string.IsNullOrWhiteSpace(classCode) ? null : classCode.Trim();

        if (string.IsNullOrEmpty(vm.SelectedEquivalentGroup))
        {
            vm.FilterMessage = $"Môn '{vm.SelectedSubject}' chưa có nhóm bài tương đương nào được xác nhận để theo dõi tụt điểm.";
            return vm;
        }

        var groupExams = allExams
            .Where(e => e.Subject.Equals(vm.SelectedSubject, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(e.EquivalentGroup, vm.SelectedEquivalentGroup, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.ExamDate ?? DateTime.MaxValue)
            .ThenBy(e => e.ExamCode)
            .ToList();

        var inferredFromType = groupExams.Count > 0 && groupExams.Any(e =>
            !string.IsNullOrWhiteSpace(e.ExamType)
            && string.Equals(e.EquivalentGroup?.Trim(), e.ExamType.Trim(), StringComparison.OrdinalIgnoreCase));

        var detectedScopes = groupExams
            .Select(e => DetectAssessmentScope(e.ExamName))
            .Where(s => s is not null)
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var hasMixedScopes = detectedScopes.Count >= 2;

        vm.IsInferredGroup = inferredFromType || hasMixedScopes;
        if (vm.IsInferredGroup)
        {
            var reasonDetail = (inferredFromType, hasMixedScopes) switch
            {
                (true, true) => $"Nhóm bài '{vm.SelectedEquivalentGroup}' được tự suy diễn từ cột 'Loại' và đang gộp chung nhiều phạm vi đánh giá khác nhau ({string.Join(", ", detectedScopes)})",
                (true, false) => $"Nhóm bài '{vm.SelectedEquivalentGroup}' được tự suy diễn từ cột 'Loại' (nguồn chưa có cột 'NhomTuongDuong' riêng)",
                _ => $"Nhóm bài '{vm.SelectedEquivalentGroup}' đang gộp chung nhiều phạm vi đánh giá khác nhau ({string.Join(", ", detectedScopes)}) theo tên bài (có thể do suy diễn từ cột 'Loại')"
            };
            vm.DataLimitations.Add(
                $"{reasonDetail}. Giáo viên cần xác minh tính tương đương về độ khó và phạm vi kiến thức giữa các bài trước khi kết luận học sinh tụt điểm thực chất.");
        }

        var examMap = groupExams.ToDictionary(e => e.ExamCode, StringComparer.OrdinalIgnoreCase);
        var examCodes = examMap.Keys.ToList();

        var subQuery = _db.Submissions
            .Where(s => examCodes.Contains(s.ExamCode) && s.IsOfficial);

        if (!string.IsNullOrEmpty(vm.SelectedClassCode))
            subQuery = subQuery.Where(s => s.ClassCode == vm.SelectedClassCode);

        var allSubs = await subQuery.ToListAsync();

        var studentOrderMap = (await _db.Students
            .Select(s => new { s.StudentPseudoId, s.StudentOrder })
            .ToListAsync())
            .GroupBy(s => s.StudentPseudoId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().StudentOrder, StringComparer.OrdinalIgnoreCase);

        var studentGroups = allSubs.GroupBy(s => s.StudentPseudoId, StringComparer.OrdinalIgnoreCase);

        foreach (var sg in studentGroups.OrderBy(g => g.Key))
        {
            var studentSubs = sg.ToList();
            var classOfStudent = studentSubs.Last().ClassCode;
            int excludedCount = studentSubs.Count(s => s.Status != SubmissionStatuses.Valid || !s.Score10.HasValue);

            var validOrdered = studentSubs
                .Where(s => s.Status == SubmissionStatuses.Valid && s.Score10.HasValue)
                .OrderBy(s => examMap[s.ExamCode].ExamDate ?? s.SubmittedAt)
                .ThenBy(s => s.SubmittedAt)
                .ThenBy(s => s.ExamCode)
                .ToList();

            var history = new List<DropComparisonStep>();
            int consecutiveDrops = 0;
            bool alertActiveNow = false;
            string triggerReason = "";

            for (int i = 0; i < validOrdered.Count; i++)
            {
                var sub = validOrdered[i];
                var ex = examMap[sub.ExamCode];
                double score10 = sub.Score10!.Value;

                var step = new DropComparisonStep
                {
                    ExamCode = sub.ExamCode,
                    ExamName = ex.ExamName,
                    ExamDate = ex.ExamDate ?? sub.SubmittedAt,
                    Score10 = score10
                };

                if (i >= 3)
                {
                    double b1 = validOrdered[i - 3].Score10!.Value;
                    double b2 = validOrdered[i - 2].Score10!.Value;
                    double b3 = validOrdered[i - 1].Score10!.Value;
                    double avg = (b1 + b2 + b3) / 3.0;
                    double drop = avg - score10; // So ngưỡng trước khi làm tròn hiển thị

                    step.BaselineScores = new[] { b1, b2, b3 };
                    step.BaselineAverage = avg;
                    step.DropAmount = drop;
                    step.IsDropAtLeastOnePoint = drop >= 1.0 - 1e-9;

                    if (step.IsDropAtLeastOnePoint)
                    {
                        consecutiveDrops++;
                        if (consecutiveDrops >= 2)
                        {
                            step.TriggeredAlertHere = true;
                        }
                    }
                    else
                    {
                        consecutiveDrops = 0;
                    }
                }

                history.Add(step);
            }

            alertActiveNow = consecutiveDrops >= 2;
            if (validOrdered.Count < 5)
            {
                triggerReason = $"Chưa đủ lịch sử (mới có {validOrdered.Count}/5 bài hợp lệ cùng nhóm tương đương).";
            }
            else if (alertActiveNow)
            {
                var last2 = history[^2];
                var last1 = history[^1];
                triggerReason = $"2 bài gần nhất liên tiếp thấp hơn mức nền ≥ 1,0 điểm: bài {last2.ExamCode} đạt {last2.Score10:0.00} đ (thấp hơn TB nền {last2.BaselineAverage:0.00} đ là {last2.DropAmount:0.00} đ) và bài {last1.ExamCode} đạt {last1.Score10:0.00} đ (thấp hơn TB nền {last1.BaselineAverage:0.00} đ là {last1.DropAmount:0.00} đ).";
            }
            else if (history.Any(h => h.TriggeredAlertHere))
            {
                triggerReason = "Đã từng bật cảnh báo ở bài trước nhưng bài gần nhất đã phục hồi (không còn thấp hơn mức nền ≥ 1,0 điểm).";
            }
            else
            {
                triggerReason = "Ổn định (chưa có 2 bài liên tiếp thấp hơn mức nền ≥ 1,0 điểm).";
            }

            studentOrderMap.TryGetValue(sg.Key, out var studentOrder);

            var row = new StudentDropAlertRow
            {
                StudentOrder = studentOrder,
                StudentPseudoId = sg.Key,
                ClassCode = classOfStudent,
                Subject = vm.SelectedSubject,
                EquivalentGroup = vm.SelectedEquivalentGroup,
                IsAlertActive = alertActiveNow,
                ValidExamCount = validOrdered.Count,
                ExcludedAttemptCount = excludedCount,
                TriggerReason = triggerReason,
                History = history
            };

            if (alertActiveNow)
                vm.Alerts.Add(row);
            vm.MonitoredStudents.Add(row);
        }

        vm.Alerts = vm.Alerts
            .OrderBy(x => x.ClassCode, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.StudentOrder ?? int.MaxValue)
            .ThenBy(x => x.StudentPseudoId)
            .ToList();

        vm.MonitoredStudents = vm.MonitoredStudents
            .OrderByDescending(x => x.IsAlertActive)
            .ThenByDescending(x => x.History.Any(h => h.TriggeredAlertHere))
            .ThenBy(x => x.StudentOrder ?? int.MaxValue)
            .ThenBy(x => x.StudentPseudoId)
            .ToList();

        return vm;
    }

    private static string GetDiscriminationLabel(double? pearsonR)
    {
        if (!pearsonR.HasValue)
            return "Chưa đủ dữ liệu";
        if (pearsonR.Value < 0)
            return "Nghịch đảo (r < 0 — cần rà soát)";
        if (pearsonR.Value < 0.2)
            return "Phân biệt yếu";
        if (pearsonR.Value < 0.3)
            return "Chấp nhận được";
        return "Phân biệt tốt";
    }

    private static List<DistractorStatRow> BuildDistractorStats(List<SubmissionAnswerEntity> rows, string? correctAnswer)
    {
        if (rows.Count == 0)
            return new List<DistractorStatRow>();

        // Nếu nguồn cũ không hề có cột lựa chọn và cũng không đánh dấu bỏ trống thì bỏ qua phân tích nhiễu
        if (!rows.Any(r => r.StudentChoice is not null || r.IsBlank))
            return new List<DistractorStatRow>();

        int totalGroupRows = rows.Count;
        var grouped = rows
            .Select(NormalizeDistractorOption)
            .GroupBy(opt => opt, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var label = g.First();
                int count = g.Count();
                return new DistractorStatRow
                {
                    OptionLabel = label,
                    Count = count,
                    Percentage = count * 100.0 / totalGroupRows,
                    IsCorrect = IsMatchingCorrectAnswer(label, correctAnswer)
                };
            })
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.OptionLabel.Equals("Bỏ trống", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(x => x.OptionLabel, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return grouped;
    }

    private static string NormalizeDistractorOption(SubmissionAnswerEntity row)
    {
        var raw = row.StudentChoice?.Trim();
        if (string.IsNullOrEmpty(raw))
            return "Bỏ trống";

        var stripped = raw.Trim('(', ')', ' ');
        if (stripped.Equals("chưa trả lời", StringComparison.OrdinalIgnoreCase)
            || stripped.Equals("chua tra loi", StringComparison.OrdinalIgnoreCase)
            || stripped.Equals("bỏ trống", StringComparison.OrdinalIgnoreCase)
            || stripped.Equals("bo trong", StringComparison.OrdinalIgnoreCase)
            || stripped.Equals("chưa chọn", StringComparison.OrdinalIgnoreCase)
            || stripped.Equals("chua chon", StringComparison.OrdinalIgnoreCase))
        {
            return "Bỏ trống";
        }

        return raw;
    }

    private static bool IsMatchingCorrectAnswer(string optionLabel, string? correctAnswer)
    {
        if (string.IsNullOrWhiteSpace(optionLabel)
            || optionLabel.Equals("Bỏ trống", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(correctAnswer))
        {
            return false;
        }

        var opt = NormalizeWhitespace(optionLabel);
        var ans = NormalizeWhitespace(correctAnswer);

        if (opt.Equals(ans, StringComparison.OrdinalIgnoreCase))
            return true;

        if (StartsWithOptionPrefix(ans, opt) || StartsWithOptionPrefix(opt, ans))
            return true;

        return false;
    }

    private static bool StartsWithOptionPrefix(string fullText, string candidateLabel)
    {
        if (candidateLabel.Length == 0 || candidateLabel.Length > 3 || !candidateLabel.All(char.IsLetterOrDigit))
            return false;

        if (!fullText.StartsWith(candidateLabel, StringComparison.OrdinalIgnoreCase))
            return false;

        if (fullText.Length == candidateLabel.Length)
            return true;

        char next = fullText[candidateLabel.Length];
        if (next is '.' or ')' or ':' or '-')
            return true;

        if (next == ' ' && fullText.Length > candidateLabel.Length + 1 && fullText[candidateLabel.Length + 1] is '-' or ':' or '.')
            return true;

        return false;
    }

    private static string NormalizeWhitespace(string value)
    {
        return string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string? DetectAssessmentScope(string? examName)
    {
        if (string.IsNullOrWhiteSpace(examName))
            return null;

        var norm = NormalizeVietnameseSearchText(examName);
        if (string.IsNullOrEmpty(norm))
            return null;

        if (norm.Contains("giua hoc ky") || norm.Contains("giua hoc ki")
            || norm.Contains("giua ky") || norm.Contains("giua ki")
            || norm.Contains("midterm"))
            return "Giữa kỳ";

        if (norm.Contains("cuoi hoc ky") || norm.Contains("cuoi hoc ki")
            || norm.Contains("cuoi ky") || norm.Contains("cuoi ki")
            || norm.Contains("cuoi nam") || norm.Contains("final"))
            return "Cuối kỳ";

        if (norm.Contains("thuong xuyen") || norm.Contains("15 phut"))
            return "Thường xuyên";

        if (norm.Contains("1 tiet") || norm.Contains("mot tiet"))
            return "1 tiết";

        var tokens = norm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var tok in tokens)
        {
            if (tok is "ktgk" or "gk" or "gk1" or "gk2" or "ghk" or "ghk1" or "ghk2")
                return "Giữa kỳ";
            if (tok is "ktck" or "ck" or "ck1" or "ck2" or "chk" or "chk1" or "chk2")
                return "Cuối kỳ";
            if (tok is "kttx" or "tx" or "15p" || (tok.StartsWith("tx") && tok.Length > 2 && tok[2..].All(char.IsDigit)))
                return "Thường xuyên";
        }

        return null;
    }

    private static string NormalizeVietnameseSearchText(string input)
    {
        var decomposed = input.Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        bool prevSpace = false;
        foreach (var ch in decomposed)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark)
                continue;

            if (ch is 'đ' or 'Đ')
            {
                sb.Append('d');
                prevSpace = false;
                continue;
            }

            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                prevSpace = false;
            }
            else if (!prevSpace && sb.Length > 0)
            {
                sb.Append(' ');
                prevSpace = true;
            }
        }
        return sb.ToString().Trim();
    }

    private static (double? R, string? Reason) ComputePearson(List<(double X, double Y)> pairs)
    {
        int n = pairs.Count;
        double meanX = pairs.Average(p => p.X);
        double meanY = pairs.Average(p => p.Y);

        double sumXY = 0, sumX2 = 0, sumY2 = 0;
        foreach (var (x, y) in pairs)
        {
            double dx = x - meanX;
            double dy = y - meanY;
            sumXY += dx * dy;
            sumX2 += dx * dx;
            sumY2 += dy * dy;
        }

        if (sumX2 <= 1e-12)
            return (null, "Không tính được: điểm câu không có biến thiên (tất cả HS đều đúng hoặc cùng điểm)");
        if (sumY2 <= 1e-12)
            return (null, "Không tính được: tổng điểm các câu còn lại không có biến thiên");

        double r = Math.Clamp(sumXY / Math.Sqrt(sumX2 * sumY2), -1.0, 1.0);
        return (r, null);
    }
}
