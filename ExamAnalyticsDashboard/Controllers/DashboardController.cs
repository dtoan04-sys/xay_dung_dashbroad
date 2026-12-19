using ExamAnalyticsDashboard.Data;
using ExamAnalyticsDashboard.Models;
using ExamAnalyticsDashboard.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ExamAnalyticsDashboard.Controllers;

public class DashboardController : Controller
{
    private static readonly object SampleWorkbookLock = new();
    private readonly AppDbContext _db;
    private readonly AnalyticsService _analytics;
    private readonly ExcelImportService _importer;
    private readonly SqliteBackupService _backup;
    private readonly AppStoragePaths _paths;
    private readonly IWebHostEnvironment _env;

    public DashboardController(
        AppDbContext db,
        AnalyticsService analytics,
        ExcelImportService importer,
        SqliteBackupService backup,
        AppStoragePaths paths,
        IWebHostEnvironment env)
    {
        _db = db;
        _analytics = analytics;
        _importer = importer;
        _backup = backup;
        _paths = paths;
        _env = env;
    }

    public async Task<IActionResult> Index(string? examCode, string? classCode)
    {
        if (string.IsNullOrEmpty(examCode) && IsDemo)
            examCode = "TIN10-TEST-TX05";
        var vm = await _analytics.GetScoreDistributionAsync(examCode, classCode);
        return View(vm);
    }

    private bool IsDemo => HttpContext.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("DemoMode");

    public async Task<IActionResult> ItemAnalysis(string? examCode, string? classCode, string? examVersion)
    {
        if (string.IsNullOrEmpty(examCode) && IsDemo)
        {
            examCode = "TIN10-TEST-TX05";
            classCode ??= "10TEST1";
        }
        var vm = await _analytics.GetItemAnalysisAsync(examCode, classCode, examVersion);
        return View(vm);
    }

    public async Task<IActionResult> DropAlerts(string? subject, string? equivalentGroup, string? classCode)
    {
        if (string.IsNullOrEmpty(subject) && IsDemo)
        {
            subject = "Tin học 10";
            equivalentGroup = "TX-TEST";
            classCode ??= "10TEST1";
        }
        var vm = await _analytics.GetDropAlertsAsync(subject, equivalentGroup, classCode);
        return View(vm);
    }

    [HttpGet]
    public async Task<IActionResult> Import(string? backupMessage = null)
    {
        var vm = await BuildImportPageViewModelAsync(null, backupMessage);
        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(25 * 1024 * 1024)]
    public async Task<IActionResult> Import(IFormFile? excelFile, bool replaceExisting = false)
    {
        ExcelImportResult result;
        if (excelFile is null || excelFile.Length == 0)
        {
            result = new ExcelImportResult
            {
                Success = false,
                Message = "Vui lòng chọn một file Excel (.xlsx) được tải xuống từ Google Sheets."
            };
        }
        else if (!Path.GetExtension(excelFile.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            result = new ExcelImportResult
            {
                Success = false,
                Message = "Chỉ hỗ trợ định dạng .xlsx (Microsoft Excel). Hãy chọn Tệp → Tải xuống → Microsoft Excel (.xlsx) từ Google Sheets."
            };
        }
        else
        {
            string? autoBackupFileName = null;
            if (replaceExisting && System.IO.File.Exists(_paths.DatabasePath))
            {
                var dbInfo = new FileInfo(_paths.DatabasePath);
                var hasExistingData = dbInfo.Length > 0 &&
                    (await _db.Students.AnyAsync() || await _db.Exams.AnyAsync() || await _db.Submissions.AnyAsync());
                if (hasExistingData)
                {
                    try
                    {
                        var backupPath = _backup.CreateBackup();
                        autoBackupFileName = Path.GetFileName(backupPath);
                    }
                    catch (Exception ex)
                    {
                        result = new ExcelImportResult
                        {
                            FileName = Path.GetFileName(excelFile.FileName),
                            Success = false,
                            Message = $"Không thể tạo bản sao lưu tự động trước khi thay thế dữ liệu ({ex.Message}). Dữ liệu cũ vẫn được giữ nguyên."
                        };
                        return View(await BuildImportPageViewModelAsync(result, null));
                    }
                }
            }

            await using var stream = excelFile.OpenReadStream();
            result = await _importer.ImportWorkbookAsync(stream, excelFile.FileName, replaceExisting);

            if (result.Success && !string.IsNullOrWhiteSpace(autoBackupFileName))
            {
                result.Message = $"{result.Message} Hệ thống đã tự tạo bản sao lưu trước khi thay thế: {autoBackupFileName}.";
            }
        }

        var vm = await BuildImportPageViewModelAsync(result, null);
        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ImportSampleWorkbook()
    {
        var samplePath = EnsureSampleWorkbook();

        await using var stream = System.IO.File.OpenRead(samplePath);
        var result = await _importer.ImportWorkbookAsync(stream, Path.GetFileName(samplePath));
        var vm = await BuildImportPageViewModelAsync(result, null);
        return View("Import", vm);
    }

    [HttpGet]
    public IActionResult DownloadSampleWorkbook()
    {
        var samplePath = EnsureSampleWorkbook();

        var bytes = System.IO.File.ReadAllBytes(samplePath);
        return File(bytes,
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            Path.GetFileName(samplePath));
    }

    [HttpGet]
    public IActionResult Backup(string? backupMessage = null)
    {
        var backups = _backup.ListBackups()
            .Select(f => new BackupFileRow
            {
                FileName = f.Name,
                CreatedAt = f.LastWriteTime,
                SizeBytes = f.Length
            })
            .ToList();

        var dbFile = new FileInfo(_paths.DatabasePath);
        var vm = new BackupPageViewModel
        {
            DatabasePath = _paths.DatabasePath,
            DatabaseSizeBytes = dbFile.Exists ? dbFile.Length : 0,
            BackupDirectory = _paths.BackupDirectory,
            Backups = backups,
            LastBackupAt = backups.FirstOrDefault()?.CreatedAt,
            BackupMessage = backupMessage
        };

        return View(vm);
    }

    [HttpGet]
    public IActionResult DownloadBackup(string backupFileName)
    {
        if (string.IsNullOrWhiteSpace(backupFileName))
            return NotFound();

        var safeName = Path.GetFileName(backupFileName);
        if (string.IsNullOrWhiteSpace(safeName))
            return NotFound();

        var fullPath = Path.Combine(_paths.BackupDirectory, safeName);
        if (!System.IO.File.Exists(fullPath))
            return NotFound();

        return PhysicalFile(fullPath, "application/octet-stream", safeName);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult CreateBackup()
    {
        var path = _backup.CreateBackup();
        return RedirectToAction(nameof(Backup), new
        {
            backupMessage = $"Đã tạo bản sao lưu SQLite thành công: {Path.GetFileName(path)}"
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult RestoreBackup(string backupFileName)
    {
        string msg;
        try
        {
            var ok = _backup.RestoreBackup(backupFileName);
            msg = ok
                ? $"Đã khôi phục dữ liệu từ bản sao lưu '{Path.GetFileName(backupFileName)}' (hệ thống đã tự tạo bản sao lưu an toàn trước khi khôi phục)."
                : $"Không tìm thấy bản sao lưu '{Path.GetFileName(backupFileName)}'.";
        }
        catch (InvalidOperationException ex)
        {
            msg = $"Không tìm thấy hoặc không thể khôi phục bản sao lưu '{Path.GetFileName(backupFileName)}': {ex.Message}";
        }
        return RedirectToAction(nameof(Backup), new { backupMessage = msg });
    }

    private string GetSampleWorkbookPath()
    {
        const string extendedSample = "TinHoc10_KiemThu_MoRong.xlsx";
        var packagedSample = Path.Combine(_env.ContentRootPath, "data", extendedSample);
        if (System.IO.File.Exists(packagedSample))
            return packagedSample;

        var projectSample = Path.GetFullPath(Path.Combine(_env.ContentRootPath, "..", "data", extendedSample));
        if (System.IO.File.Exists(projectSample))
            return projectSample;

        return Path.Combine(_paths.DataDirectory, "TinHoc10_Mau_Demo_v2.xlsx");
    }

    private string EnsureSampleWorkbook()
    {
        var path = GetSampleWorkbookPath();
        lock (SampleWorkbookLock)
        {
            if (System.IO.File.Exists(path))
                return path;

            var temporaryPath = Path.Combine(_paths.DataDirectory, $"sample-{Guid.NewGuid():N}.xlsx");
            try
            {
                SampleWorkbookGenerator.GenerateTinHoc10Sample(temporaryPath);
                try
                {
                    System.IO.File.Move(temporaryPath, path);
                }
                catch (IOException) when (System.IO.File.Exists(path))
                {
                    // Một tiến trình khác đã ghi xong cùng bộ mẫu.
                }
            }
            finally
            {
                System.IO.File.Delete(temporaryPath);
            }
            return path;
        }
    }

    private async Task<ImportPageViewModel> BuildImportPageViewModelAsync(ExcelImportResult? result, string? backupMessage)
    {
        var samplePath = GetSampleWorkbookPath();
        List<BackupFileRow> backups;
        try
        {
            backups = _backup.ListBackups()
                .Select(f => new BackupFileRow
                {
                    FileName = f.Name,
                    CreatedAt = f.LastWriteTime,
                    SizeBytes = f.Length
                })
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            backups = new List<BackupFileRow>();
        }

        return new ImportPageViewModel
        {
            Result = result,
            RecentBatches = await _db.ImportBatches
                .OrderByDescending(b => b.ImportedAt)
                .Take(8)
                .ToListAsync(),
            Backups = backups,
            DataDirectory = _paths.DataDirectory,
            HasSampleWorkbook = System.IO.File.Exists(samplePath),
            SampleWorkbookPath = samplePath,
            BackupMessage = backupMessage
        };
    }
}
