using ClosedXML.Excel;
using ExamAnalyticsDashboard.Data;
using ExamAnalyticsDashboard.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ExamAnalyticsDashboard.Tests.TestHelpers;

/// <summary>
/// Provides an isolated in-memory SQLite database (shared across multiple AppDbContext
/// instances for the lifetime of one test) plus an isolated temp directory for DPAPI HMAC keys.
/// </summary>
public sealed class TestDatabaseScope : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    public string TempDirectory { get; }
    public AppStoragePaths StoragePaths { get; }
    public PseudonymizerService Pseudonymizer { get; }

    public TestDatabaseScope()
    {
        TempDirectory = Path.Combine(
            Path.GetTempPath(),
            "edulens_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(TempDirectory);

        StoragePaths = new AppStoragePaths(TempDirectory);
        Pseudonymizer = new PseudonymizerService(StoragePaths);

        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options;

        using var db = CreateContext();
        db.Database.EnsureCreated();
    }

    public AppDbContext CreateContext() => new(_options);

    public ExcelImportService CreateImportService(AppDbContext db) => new(db, Pseudonymizer);

    public ExcelImportService CreateImportService(AppDbContext db, PseudonymizerService pseudonymizer)
        => new(db, pseudonymizer);

    public AnalyticsService CreateAnalyticsService(AppDbContext db) => new(db);

    public void Dispose()
    {
        _connection.Dispose();
        try
        {
            if (Directory.Exists(TempDirectory))
                Directory.Delete(TempDirectory, recursive: true);
        }
        catch
        {
            // Ignore transient temp cleanup issues on Windows
        }
    }
}

/// <summary>
/// Provides an isolated file-backed SQLite database (analytics.db + backups/ + hmac.key)
/// in a temporary directory for testing SqliteBackupService, AppLockService, and DPAPI key persistence.
/// </summary>
public sealed class FileDatabaseScope : IDisposable
{
    private readonly DbContextOptions<AppDbContext> _options;
    public string TempDirectory { get; }
    public AppStoragePaths StoragePaths { get; }

    public FileDatabaseScope()
    {
        TempDirectory = Path.Combine(
            Path.GetTempPath(),
            "edulens_file_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(TempDirectory);

        StoragePaths = new AppStoragePaths(TempDirectory);
        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(StoragePaths.ConnectionString)
            .Options;

        using var db = CreateContext();
        db.Database.EnsureCreated();
    }

    public AppDbContext CreateContext() => new(_options);

    public SqliteBackupService CreateBackupService() => new(StoragePaths);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(TempDirectory))
                Directory.Delete(TempDirectory, recursive: true);
        }
        catch
        {
            // Ignore transient temp cleanup issues on Windows
        }
    }
}

/// <summary>
/// Helper for constructing ClosedXML .xlsx workbooks in memory matching
/// the EduLens / Bộ trắc nghiệm 1.12.0 worksheet schemas.
/// </summary>
public sealed class TestWorkbookBuilder
{
    private readonly XLWorkbook _workbook = new();

    public TestWorkbookBuilder AddSheet(string name, string[] headers, IEnumerable<object?[]> rows)
    {
        var ws = _workbook.Worksheets.Add(name);
        for (int c = 0; c < headers.Length; c++)
        {
            ws.Cell(1, c + 1).Value = headers[c];
        }

        int r = 2;
        foreach (var row in rows)
        {
            for (int c = 0; c < row.Length; c++)
            {
                var val = row[c];
                if (val is null)
                    continue;

                var cell = ws.Cell(r, c + 1);
                if (val is string s)
                {
                    cell.SetValue(s);
                    cell.Style.NumberFormat.Format = "@";
                }
                else
                {
                    cell.SetValue(XLCellValue.FromObject(val));
                }
            }
            r++;
        }

        return this;
    }

    public MemoryStream ToMemoryStream()
    {
        var ms = new MemoryStream();
        _workbook.SaveAs(ms);
        _workbook.Dispose();
        ms.Position = 0;
        return ms;
    }
}
