using ExamAnalyticsDashboard.Data;
using ExamAnalyticsDashboard.Models;
using ExamAnalyticsDashboard.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ExamAnalyticsDashboard.Controllers;

public class DashboardController : Controller
{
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
        var vm = await _analytics.GetScoreDistributionAsync(examCode, classCode);
        return View(vm);
    }

    public async Task<IActionResult> ItemAnalysis(string? examCode, string? classCode, string? examVersion)
    {
        var vm = await _analytics.GetItemAnalysisAsync(examCode, classCode, examVersion);
        return View(vm);
    }

    public async Task<IActionResult> DropAlerts(string? subject, string? equivalentGroup, string? classCode)
    {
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
    public async Task<IActionResult> Import(IFormFile? excelFile)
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
            await using var stream = excelFile.OpenReadStream();
            result = await _importer.ImportWorkbookAsync(stream, excelFile.FileName);
        }

        var vm = await BuildImportPageViewModelAsync(result, null);
        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ImportSampleWorkbook()
    {
        var samplePath = GetSampleWorkbookPath();
        if (!System.IO.File.Exists(samplePath))
            SampleWorkbookGenerator.GenerateTinHoc10Sample(samplePath);

        await using var stream = System.IO.File.OpenRead(samplePath);
        var result = await _importer.ImportWorkbookAsync(stream, Path.GetFileName(samplePath));
        var vm = await BuildImportPageViewModelAsync(result, null);
        return View("Import", vm);
    }

    [HttpGet]
    public IActionResult DownloadSampleWorkbook()
    {
        var samplePath = GetSampleWorkbookPath();
        if (!System.IO.File.Exists(samplePath))
            SampleWorkbookGenerator.GenerateTinHoc10Sample(samplePath);

        var bytes = System.IO.File.ReadAllBytes(samplePath);
        return File(bytes,
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            "TinHoc10_Mau_Demo.xlsx");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult CreateBackup()
    {
        var path = _backup.CreateBackup();
        return RedirectToAction(nameof(Import), new
        {
            backupMessage = $"Đã tạo bản sao lưu SQLite thành công: {Path.GetFileName(path)}"
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult RestoreBackup(string backupFileName)
    {
        var ok = _backup.RestoreBackup(backupFileName);
        var msg = ok
            ? $"Đã khôi phục dữ liệu từ bản sao lưu '{Path.GetFileName(backupFileName)}'."
            : $"Không tìm thấy bản sao lưu '{Path.GetFileName(backupFileName)}'.";
        return RedirectToAction(nameof(Import), new { backupMessage = msg });
    }

    private string GetSampleWorkbookPath()
    {
        var sharedDataDir = Path.GetFullPath(Path.Combine(_env.ContentRootPath, "..", "data"));
        if (Directory.Exists(sharedDataDir))
            return Path.Combine(sharedDataDir, "TinHoc10_Mau_Demo.xlsx");
        return Path.Combine(_paths.DataDirectory, "TinHoc10_Mau_Demo.xlsx");
    }

    private async Task<ImportPageViewModel> BuildImportPageViewModelAsync(ExcelImportResult? result, string? backupMessage)
    {
        var samplePath = GetSampleWorkbookPath();
        return new ImportPageViewModel
        {
            Result = result,
            RecentBatches = await _db.ImportBatches
                .OrderByDescending(b => b.ImportedAt)
                .Take(8)
                .ToListAsync(),
            Backups = _backup.ListBackups()
                .Select(f => new BackupFileRow
                {
                    FileName = f.Name,
                    CreatedAt = f.LastWriteTime,
                    SizeBytes = f.Length
                })
                .ToList(),
            DataDirectory = _paths.DataDirectory,
            HasSampleWorkbook = System.IO.File.Exists(samplePath),
            SampleWorkbookPath = samplePath,
            BackupMessage = backupMessage
        };
    }
}
