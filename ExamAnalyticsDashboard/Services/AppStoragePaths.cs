namespace ExamAnalyticsDashboard.Services;

public class AppStoragePaths
{
    public string DataDirectory { get; }
    public string DatabasePath { get; }
    public string HmacKeyPath { get; }
    public string BackupDirectory { get; }
    public string ConnectionString { get; }

    public AppStoragePaths(IConfiguration configuration)
    {
        var configuredDir = configuration["Storage:DataDirectory"];
        DataDirectory = !string.IsNullOrWhiteSpace(configuredDir)
            ? Path.GetFullPath(configuredDir)
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ExamAnalyticsDashboard");

        Directory.CreateDirectory(DataDirectory);
        BackupDirectory = Path.Combine(DataDirectory, "backups");
        Directory.CreateDirectory(BackupDirectory);

        DatabasePath = Path.Combine(DataDirectory, "analytics.db");
        HmacKeyPath = Path.Combine(DataDirectory, "hmac.key");
        ConnectionString = $"Data Source={DatabasePath};Cache=Shared";
    }
}
