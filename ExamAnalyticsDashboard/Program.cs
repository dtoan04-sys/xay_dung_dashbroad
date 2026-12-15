using System.Diagnostics;
using ExamAnalyticsDashboard.Data;
using ExamAnalyticsDashboard.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var storagePaths = new AppStoragePaths(builder.Configuration);
builder.Services.AddSingleton(storagePaths);
builder.Services.AddSingleton<PseudonymizerService>();
builder.Services.AddSingleton<SqliteBackupService>();
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlite(storagePaths.ConnectionString));
builder.Services.AddScoped<ExcelImportService>();
builder.Services.AddScoped<AnalyticsService>();
builder.Services.AddControllersWithViews();

// Chỉ lắng nghe trên loopback (127.0.0.1) để đảm bảo an toàn trên máy giáo viên
if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
{
    builder.WebHost.UseUrls("http://127.0.0.1:5196");
}

var app = builder.Build();

// Khởi tạo CSDL SQLite cục bộ nếu chưa tồn tại
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.EnsureCreated();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
}

app.UseRouting();
app.UseAuthorization();
app.MapStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Dashboard}/{action=Index}/{id?}")
    .WithStaticAssets();

// Tự mở trình duyệt sau khi Kestrel sẵn sàng (khi chạy bằng shortcut / --open-browser)
if (args.Contains("--open-browser", StringComparer.OrdinalIgnoreCase))
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        var url = app.Urls.FirstOrDefault() ?? "http://127.0.0.1:5196";
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Bỏ qua nếu môi trường không có trình duyệt mặc định
        }
    });
}

app.Run();
