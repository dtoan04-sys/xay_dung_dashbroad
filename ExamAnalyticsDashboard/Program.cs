using System.Diagnostics;
using System.Drawing;
using System.Net;
using System.Net.Sockets;
using System.Windows.Forms;
using ExamAnalyticsDashboard.Data;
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
            EnsureDatabaseSchemaUpToDate(storagePaths);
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

        try
        {
            RunDesktopShell(localUrl, storagePaths, app.Environment.IsDevelopment());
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

    private static void RunDesktopShell(string url, AppStoragePaths storagePaths, bool isDevelopment)
    {
        System.Windows.Forms.Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        System.Windows.Forms.Application.EnableVisualStyles();
        System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);

        using var form = new Form
        {
            Text = "EduLens — Phân tích kết quả kiểm tra",
            StartPosition = FormStartPosition.CenterScreen,
            Size = new Size(1360, 860),
            MinimumSize = new Size(1024, 680)
        };

        using var appIcon = Icon.ExtractAssociatedIcon(System.Windows.Forms.Application.ExecutablePath);
        if (appIcon is not null)
        {
            form.Icon = appIcon;
        }

        var webView = new WebView2
        {
            Dock = DockStyle.Fill
        };
        form.Controls.Add(webView);

        form.Shown += async (_, _) =>
        {
            try
            {
                var userDataFolder = Path.Combine(storagePaths.DataDirectory, "webview2");
                Directory.CreateDirectory(userDataFolder);

                var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: userDataFolder);
                await webView.EnsureCoreWebView2Async(environment);

                if (webView.CoreWebView2 is not null)
                {
                    webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
                    webView.CoreWebView2.Settings.AreDevToolsEnabled = isDevelopment;
                    webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
                    webView.CoreWebView2.Navigate(url);
                }
            }
            catch (WebView2RuntimeNotFoundException)
            {
                ShowBrowserFallback(form, webView, url,
                    "Không tìm thấy Microsoft Edge WebView2 Runtime trên máy tính này.");
            }
            catch (Exception ex)
            {
                ShowBrowserFallback(form, webView, url,
                    $"Không thể khởi tạo giao diện nhúng WebView2 ({ex.Message}).");
            }
        };

        System.Windows.Forms.Application.Run(form);
    }

    private static void ShowBrowserFallback(Form form, WebView2 webView, string url, string reason)
    {
        if (form.IsDisposed)
            return;

        form.Controls.Remove(webView);
        webView.Dispose();

        OpenInDefaultBrowser(url);

        MessageBox.Show(
            form,
            $"{reason}\n\nEduLens đã mở trong trình duyệt mặc định tại:\n{url}\n\nVui lòng giữ cửa sổ EduLens mở trong khi sử dụng.",
            "EduLens — Chế độ trình duyệt mặc định",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);

        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            Padding = new Padding(32),
            AutoScroll = true
        };

        var label = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(760, 0),
            Font = new Font("Segoe UI", 11F, FontStyle.Regular),
            Text = $"{reason}\n\nEduLens đang chạy cục bộ tại: {url}\nGiữ cửa sổ này mở khi làm việc trên trình duyệt, và đóng cửa sổ này để tắt máy chủ cục bộ."
        };

        var reopenButton = new Button
        {
            Text = "Mở lại trong trình duyệt mặc định",
            AutoSize = true,
            Margin = new Padding(0, 16, 0, 0),
            Padding = new Padding(12, 6, 12, 6)
        };
        reopenButton.Click += (_, _) => OpenInDefaultBrowser(url);

        panel.Controls.Add(label);
        panel.Controls.Add(reopenButton);
        form.Controls.Add(panel);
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

    private static void EnsureDatabaseSchemaUpToDate(AppStoragePaths storagePaths)
    {
        if (!File.Exists(storagePaths.DatabasePath))
            return;

        if (IsDatabaseSchemaV112Compatible(storagePaths.DatabasePath))
            return;

        SqliteConnection.ClearAllPools();

        Directory.CreateDirectory(storagePaths.BackupDirectory);
        var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var backupPath = Path.Combine(storagePaths.BackupDirectory, $"analytics_pre_v1_12_{timestamp}.db");
        File.Copy(storagePaths.DatabasePath, backupPath, overwrite: true);

        DeleteFileIfExists(storagePaths.DatabasePath);
        DeleteFileIfExists(storagePaths.DatabasePath + "-wal");
        DeleteFileIfExists(storagePaths.DatabasePath + "-shm");
    }

    private static bool IsDatabaseSchemaV112Compatible(string databasePath)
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
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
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

            foreach (var table in requiredTables)
            {
                if (!existingTables.Contains(table))
                    return false;
            }

            var columnCache = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (table, column) in requiredColumns)
            {
                if (!existingTables.Contains(table))
                    return false;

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
                    return false;
            }

            return true;
        }
        catch (SqliteException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static void DeleteFileIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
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
