using Microsoft.Data.Sqlite;

namespace ExamAnalyticsDashboard.Services;

public class SqliteBackupService
{
    private readonly AppStoragePaths _paths;

    public SqliteBackupService(AppStoragePaths paths)
    {
        _paths = paths;
    }

    public string CreateBackup()
    {
        var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var backupFile = Path.Combine(_paths.BackupDirectory, $"analytics_backup_{timestamp}.db");

        using var source = new SqliteConnection(_paths.ConnectionString);
        using var destination = new SqliteConnection($"Data Source={backupFile}");
        source.Open();
        destination.Open();
        source.BackupDatabase(destination);

        return backupFile;
    }

    public List<FileInfo> ListBackups()
    {
        var dir = new DirectoryInfo(_paths.BackupDirectory);
        if (!dir.Exists)
            return new List<FileInfo>();

        return dir.GetFiles("*.db")
            .OrderByDescending(f => f.LastWriteTime)
            .ToList();
    }

    public bool RestoreBackup(string backupFileName)
    {
        var safeName = Path.GetFileName(backupFileName);
        var backupPath = Path.Combine(_paths.BackupDirectory, safeName);
        if (!File.Exists(backupPath))
            return false;

        SqliteConnection.ClearAllPools();

        using var source = new SqliteConnection($"Data Source={backupPath}");
        using var destination = new SqliteConnection(_paths.ConnectionString);
        source.Open();
        destination.Open();
        source.BackupDatabase(destination);

        return true;
    }
}
