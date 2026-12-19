using System.Diagnostics;
using System.Drawing;
using System.Net;
using System.Net.Sockets;
using System.Windows.Forms;
using ExamAnalyticsDashboard.Data;
using ExamAnalyticsDashboard.Desktop;
using ExamAnalyticsDashboard.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace ExamAnalyticsDashboard;

public class Program
{
    private const int DefaultPort = 5196;

    [STAThread]
    public static void Main(string[] args)
    {
        var isWebOnlyEarly = args.Contains("--web", StringComparer.OrdinalIgnoreCase);
        if (!isWebOnlyEarly)
        {
            System.Windows.Forms.Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            System.Windows.Forms.Application.EnableVisualStyles();
            System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
        }

        var contentRoot = Directory.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot"))
            ? AppContext.BaseDirectory
            : Directory.GetCurrentDirectory();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = contentRoot,
            WebRootPath = Path.Combine(contentRoot, "wwwroot")
        });

        var demo = builder.Configuration.GetValue<bool>("DemoMode");
        if (demo)
        {
            builder.Configuration["Storage:DataDirectory"] = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EduLensDemo112");
        }

        var storagePaths = new AppStoragePaths(builder.Configuration["Storage:DataDirectory"]);
        builder.Services.AddSingleton(storagePaths);
        builder.Services.AddSingleton<PseudonymizerService>();
        builder.Services.AddSingleton<SqliteBackupService>();
        builder.Services.AddSingleton<AppLockService>();
        builder.Services.AddDbContext<AppDbContext>(options =>
            options.UseSqlite(storagePaths.ConnectionString));
        builder.Services.AddScoped<ExcelImportService>();
        builder.Services.AddScoped<AnalyticsService>();
        builder.Services.AddControllersWithViews();

        // Chỉ lắng nghe trên loopback (127.0.0.1) để đảm bảo an toàn trên máy giáo viên
        var configuredPort = DefaultPort;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")) &&
            string.IsNullOrWhiteSpace(builder.Configuration["urls"]))
        {
            configuredPort = ResolveAvailableLoopbackPort(DefaultPort);
            builder.WebHost.UseUrls($"http://127.0.0.1:{configuredPort}");
        }

        var app = builder.Build();

        // Kiểm tra nâng cấp lược đồ v1.12 an toàn & khởi tạo CSDL SQLite cục bộ
        if (!demo)
            EnsureDatabaseSchemaUpToDate(storagePaths, app.Logger);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Database.EnsureCreated();
            if (demo && !db.Exams.Any())
            {
                var sample = Path.Combine(app.Environment.ContentRootPath, "data", "TinHoc10_KiemThu_MoRong.xlsx");
                if (File.Exists(sample))
                {
                    using var stream = File.OpenRead(sample);
                    var importer = scope.ServiceProvider.GetRequiredService<ExcelImportService>();
                    var result = importer.ImportWorkbookAsync(stream, Path.GetFileName(sample)).GetAwaiter().GetResult();
                    if (!result.Success)
                        app.Logger.LogWarning("Không nạp được dữ liệu mẫu. {Reason}", result.Message);
                }
            }
        }

        if (!app.Environment.IsDevelopment())
        {
            app.UseExceptionHandler("/Home/Error");
        }

        // Middleware bảo vệ loopback Origin và ngăn trình duyệt/WebView2 lưu cache trang điểm học sinh
        app.Use(async (context, next) =>
        {
            var method = context.Request.Method;
            var isStateChanging =
                HttpMethods.IsPost(method) ||
                HttpMethods.IsPut(method) ||
                HttpMethods.IsDelete(method) ||
                HttpMethods.IsPatch(method);

            if (isStateChanging && context.Request.Headers.TryGetValue("Origin", out var originValues))
            {
                var originHeader = originValues.ToString().Trim();
                if (!string.IsNullOrEmpty(originHeader))
                {
                    var isAllowedOrigin =
                        Uri.TryCreate(originHeader, UriKind.Absolute, out var originUri) &&
                        (originUri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                         originUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) &&
                        (originUri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                         originUri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase));

                    if (!isAllowedOrigin)
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        return;
                    }
                }
            }

            var path = context.Request.Path;
            var isStaticPath =
                path.StartsWithSegments("/css", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWithSegments("/js", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWithSegments("/lib", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWithSegments("/app-icon.png", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWithSegments("/favicon.ico", StringComparison.OrdinalIgnoreCase);

            if (!isStaticPath)
            {
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
                    context.Response.Headers.Pragma = "no-cache";
                    return Task.CompletedTask;
                });
            }

            await next();
        });

        app.UseStaticFiles();
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path;
            var isBypass =
                path.StartsWithSegments("/Lock", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWithSegments("/css", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWithSegments("/js", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWithSegments("/lib", StringComparison.OrdinalIgnoreCase) ||
                path.Equals("/app-icon.png", StringComparison.OrdinalIgnoreCase) ||
                path.Equals("/favicon.ico", StringComparison.OrdinalIgnoreCase);

            if (!isBypass)
            {
                var appLockService = context.RequestServices.GetRequiredService<AppLockService>();
                if (appLockService.RequiresLockScreen(context))
                {
                    if (HttpMethods.IsGet(context.Request.Method))
                    {
                        var pathAndQuery = $"{context.Request.Path}{context.Request.QueryString}";
                        var redirectUrl = string.IsNullOrEmpty(pathAndQuery) || pathAndQuery == "/"
                            ? "/Lock"
                            : $"/Lock?returnUrl={Uri.EscapeDataString(pathAndQuery)}";
                        context.Response.Redirect(redirectUrl);
                    }
                    else
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    }
                    return;
                }
            }

            await next();
        });

        app.UseRouting();
        app.UseAuthorization();
        app.MapStaticAssets();

        app.MapControllerRoute(
            name: "default",
            pattern: "{controller=Dashboard}/{action=Index}/{id?}")
            .WithStaticAssets();

        app.StartAsync().GetAwaiter().GetResult();

        var localUrl = app.Urls.FirstOrDefault() ?? $"http://127.0.0.1:{configuredPort}";
        var isWebOnly = args.Contains("--web", StringComparer.OrdinalIgnoreCase);

        if (isWebOnly)
        {
            if (args.Contains("--open-browser", StringComparer.OrdinalIgnoreCase))
            {
                OpenInDefaultBrowser(localUrl);
            }

            app.WaitForShutdown();
            return;
        }

        var appLockService = app.Services.GetRequiredService<AppLockService>();
        try
        {
            RunDesktopShell(localUrl, storagePaths, app.Environment.IsDevelopment(), appLockService);
        }
        finally
        {
            try
            {
                app.StopAsync().GetAwaiter().GetResult();
            }
            catch
            {
                // Bỏ qua lỗi khi đóng Kestrel lúc thoát ứng dụng
            }
        }
    }

    private static void RunDesktopShell(
        string url,
        AppStoragePaths storagePaths,
        bool isDevelopment,
        AppLockService appLockService)
    {
        string OnQuickLockNavigate()
        {
            if (!appLockService.GetState().IsEnabled)
                return "/Lock/Settings";

            appLockService.LockAllSessions();
            return "/Lock";
        }

        using var form = new EduLensShellForm(url, storagePaths, isDevelopment, OpenInDefaultBrowser, OnQuickLockNavigate);
        System.Windows.Forms.Application.Run(form);
    }

    private static int ResolveAvailableLoopbackPort(int preferredPort)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, preferredPort);
            listener.Start();
            listener.Stop();
            return preferredPort;
        }
        catch (SocketException)
        {
            using var fallback = new TcpListener(IPAddress.Loopback, 0);
            fallback.Start();
            var port = ((IPEndPoint)fallback.LocalEndpoint).Port;
            fallback.Stop();
            return port;
        }
    }

    private enum SchemaCheckStatus
    {
        EmptyDatabase,
        Compatible,
        IncompatibleLegacy,
        TransientOrUnreadableError
    }

    public static void EnsureDatabaseSchemaUpToDate(AppStoragePaths storagePaths, ILogger? logger = null)
    {
        if (!File.Exists(storagePaths.DatabasePath))
            return;

        var checkStatus = CheckDatabaseSchemaV112(storagePaths.DatabasePath, logger);

        if (checkStatus == SchemaCheckStatus.EmptyDatabase)
            return;

        if (checkStatus == SchemaCheckStatus.TransientOrUnreadableError)
        {
            // Tuyệt đối KHÔNG xóa hoặc tạo lại CSDL khi gặp lỗi I/O tạm thời hoặc khóa tệp
            return;
        }

        if (checkStatus == SchemaCheckStatus.Compatible)
        {
            EnsureOfficialSubmissionUniqueIndex(storagePaths.DatabasePath, logger);
            EnsureAppMetadataTable(storagePaths.DatabasePath, logger);
            return;
        }

        // Chỉ sao lưu và khởi tạo lại khi SQLite mở sạch và xác nhận rõ ràng thiếu bảng/cột chuẩn v1.12
        Directory.CreateDirectory(storagePaths.BackupDirectory);
        var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var backupPath = Path.Combine(storagePaths.BackupDirectory, $"analytics_pre_v1_12_{timestamp}.db");

        var sourceCsb = new SqliteConnectionStringBuilder
        {
            DataSource = storagePaths.DatabasePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
            DefaultTimeout = 5
        };
        var destCsb = new SqliteConnectionStringBuilder
        {
            DataSource = backupPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        };

        try
        {
            using var source = new SqliteConnection(sourceCsb.ToString());
            source.Open();

            using (var walCmd = source.CreateCommand())
            {
                walCmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                walCmd.ExecuteNonQuery();
            }

            using var destination = new SqliteConnection(destCsb.ToString());
            destination.Open();
            source.BackupDatabase(destination);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            logger?.LogError(
                ex,
                "Không thể xả WAL và sao lưu CSDL lược đồ cũ tại {Path}; hủy thao tác khởi tạo lại để bảo toàn dữ liệu.",
                storagePaths.DatabasePath);
            TryDeleteFileIfExists(backupPath);
            return;
        }

        SqliteConnection.ClearAllPools();

        DeleteFileIfExists(storagePaths.DatabasePath);
        DeleteFileIfExists(storagePaths.DatabasePath + "-wal");
        DeleteFileIfExists(storagePaths.DatabasePath + "-shm");

        logger?.LogWarning(
            "Đã sao lưu nhất quán CSDL lược đồ cũ tới {BackupPath} và dọn tệp cũ để khởi tạo lại lược đồ chuẩn v1.12.",
            backupPath);
    }

    private static SchemaCheckStatus CheckDatabaseSchemaV112(string databasePath, ILogger? logger)
    {
        string[] requiredTables =
        [
            "question_banks",
            "bank_questions",
            "bank_question_items",
            "specifications",
            "exam_matrices",
            "in_progress_sessions",
            "submission_answer_items"
        ];

        (string Table, string Column)[] requiredColumns =
        [
            ("students", "student_order"),
            ("students", "has_personal_code"),
            ("exams", "bank_code"),
            ("submissions", "evaluation_mode"),
            ("submission_answers", "bank_question_index"),
            ("import_batches", "banks_imported")
        ];

        try
        {
            var csb = new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false,
                DefaultTimeout = 5
            };

            using var conn = new SqliteConnection(csb.ToString());
            conn.Open();

            var existingTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    if (!reader.IsDBNull(0))
                        existingTables.Add(reader.GetString(0));
                }
            }

            var userTableCount = existingTables.Count(t => !t.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase));
            if (userTableCount == 0)
                return SchemaCheckStatus.EmptyDatabase;

            foreach (var table in requiredTables)
            {
                if (!existingTables.Contains(table))
                    return SchemaCheckStatus.IncompatibleLegacy;
            }

            var columnCache = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (table, column) in requiredColumns)
            {
                if (!existingTables.Contains(table))
                    return SchemaCheckStatus.IncompatibleLegacy;

                if (!columnCache.TryGetValue(table, out var cols))
                {
                    cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = $"PRAGMA table_info(\"{table}\");";
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        if (!reader.IsDBNull(1))
                            cols.Add(reader.GetString(1));
                    }
                    columnCache[table] = cols;
                }

                if (!cols.Contains(column))
                    return SchemaCheckStatus.IncompatibleLegacy;
            }

            return SchemaCheckStatus.Compatible;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            logger?.LogError(
                ex,
                "Không thể mở hoặc kiểm tra lược đồ SQLite tại {Path} (có thể do tệp đang bị khóa hoặc lỗi I/O tạm thời). Giữ nguyên tệp CSDL hiện có.",
                databasePath);
            return SchemaCheckStatus.TransientOrUnreadableError;
        }
    }

    private static void EnsureOfficialSubmissionUniqueIndex(string databasePath, ILogger? logger)
    {
        try
        {
            var csb = new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false,
                DefaultTimeout = 5
            };

            using var conn = new SqliteConnection(csb.ToString());
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "CREATE UNIQUE INDEX IF NOT EXISTS ix_submissions_official_unique ON submissions (exam_code, student_pseudo_id) WHERE is_official = 1;";
            cmd.ExecuteNonQuery();
        }
        catch (SqliteException ex)
        {
            logger?.LogWarning(
                ex,
                "Không thể áp dụng chỉ mục duy nhất ix_submissions_official_unique trên CSDL hiện có (có thể tồn tại các bản ghi lượt nộp chính thức bị trùng từ phiên bản trước). Ứng dụng vẫn tiếp tục khởi động; hãy nhập lại với tùy chọn 'Thay thế dữ liệu cũ' để làm sạch dữ liệu.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning(
                ex,
                "Lỗi I/O tạm thời khi áp dụng chỉ mục ix_submissions_official_unique tại {Path}.",
                databasePath);
        }
    }

    private static void EnsureAppMetadataTable(string databasePath, ILogger? logger)
    {
        try
        {
            var csb = new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false,
                DefaultTimeout = 5
            };

            using var conn = new SqliteConnection(csb.ToString());
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "CREATE TABLE IF NOT EXISTS app_metadata (key TEXT PRIMARY KEY, value TEXT NOT NULL);";
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning(
                ex,
                "Không thể tạo bảng app_metadata trên CSDL hiện có tại {Path}.",
                databasePath);
        }
    }

    private static void DeleteFileIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static void TryDeleteFileIfExists(string path)
    {
        try
        {
            DeleteFileIfExists(path);
        }
        catch
        {
            // Bỏ qua lỗi khi dọn tệp sao lưu dang dở
        }
    }

    private static void OpenInDefaultBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Bỏ qua nếu môi trường không có trình duyệt mặc định
        }
    }
}
