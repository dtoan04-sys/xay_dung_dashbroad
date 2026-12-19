using Microsoft.Data.Sqlite;

namespace ExamAnalyticsDashboard.Services;

public class SqliteBackupService
{
    private const string LegacyPreV112Prefix = "analytics_pre_v1_12_";
    private static readonly string[] RequiredV112Tables =
    [
        "students",
        "exams",
        "submissions",
        "question_banks"
    ];

    private readonly AppStoragePaths _paths;

    public SqliteBackupService(AppStoragePaths paths)
    {
        _paths = paths;
    }

    public string CreateBackup()
    {
        Directory.CreateDirectory(_paths.BackupDirectory);
        var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var backupFile = Path.Combine(_paths.BackupDirectory, $"analytics_backup_{timestamp}.db");
        if (File.Exists(backupFile))
        {
            backupFile = Path.Combine(_paths.BackupDirectory, $"analytics_backup_{timestamp}_{DateTime.Now:fff}.db");
        }

        var sourceCsb = new SqliteConnectionStringBuilder(_paths.ConnectionString)
        {
            Pooling = false,
            DefaultTimeout = 5
        };
        var destCsb = new SqliteConnectionStringBuilder
        {
            DataSource = backupFile,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        };

        using var source = new SqliteConnection(sourceCsb.ToString());
        using var destination = new SqliteConnection(destCsb.ToString());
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
            .Where(f => !f.Name.StartsWith(LegacyPreV112Prefix, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.LastWriteTime)
            .ToList();
    }

    public bool RestoreBackup(string backupFileName)
    {
        if (string.IsNullOrWhiteSpace(backupFileName))
            return false;

        var safeName = Path.GetFileName(backupFileName);
        if (string.IsNullOrWhiteSpace(safeName))
            return false;

        var backupPath = Path.Combine(_paths.BackupDirectory, safeName);
        if (!File.Exists(backupPath))
            return false;

        if (safeName.StartsWith(LegacyPreV112Prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Không thể khôi phục tệp sao lưu lược đồ cũ '{safeName}' (trước v1.12) vì không tương thích với phiên bản hiện tại.");
        }

        // Bước 1: Kiểm tra tính toàn vẹn SQLite và lược đồ v1.12 của tệp sao lưu TRƯỚC khi chạm vào CSDL đang chạy.
        ValidateBackupFile(backupPath, safeName);

        // Bước 2: Tự động tạo bản sao lưu an toàn của CSDL hiện tại trước khi khôi phục.
        SqliteConnection.ClearAllPools();
        if (File.Exists(_paths.DatabasePath))
        {
            CreatePreRestoreSafetyBackup();
        }

        // Bước 3: Khôi phục CSDL từ tệp sao lưu đã được kiểm tra.
        SqliteConnection.ClearAllPools();

        var restoreSourceCsb = new SqliteConnectionStringBuilder
        {
            DataSource = backupPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 5
        };
        var restoreDestCsb = new SqliteConnectionStringBuilder
        {
            DataSource = _paths.DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            DefaultTimeout = 5
        };

        using (var source = new SqliteConnection(restoreSourceCsb.ToString()))
        using (var destination = new SqliteConnection(restoreDestCsb.ToString()))
        {
            source.Open();
            destination.Open();
            source.BackupDatabase(destination);

            using var metaCmd = destination.CreateCommand();
            metaCmd.CommandText = "CREATE TABLE IF NOT EXISTS app_metadata (key TEXT PRIMARY KEY, value TEXT NOT NULL);";
            metaCmd.ExecuteNonQuery();
        }

        SqliteConnection.ClearAllPools();
        return true;
    }

    private static void ValidateBackupFile(string backupPath, string safeName)
    {
        var fileInfo = new FileInfo(backupPath);
        if (!fileInfo.Exists || fileInfo.Length == 0)
        {
            throw new InvalidOperationException(
                $"Tệp sao lưu '{safeName}' rỗng hoặc không hợp lệ. Cơ sở dữ liệu hiện tại vẫn được giữ nguyên.");
        }

        var validateCsb = new SqliteConnectionStringBuilder
        {
            DataSource = backupPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 5
        };

        try
        {
            using var conn = new SqliteConnection(validateCsb.ToString());
            conn.Open();

            var integrityRows = new List<string>();
            using (var checkCmd = conn.CreateCommand())
            {
                checkCmd.CommandText = "PRAGMA integrity_check;";
                using var reader = checkCmd.ExecuteReader();
                while (reader.Read())
                {
                    if (!reader.IsDBNull(0))
                        integrityRows.Add(reader.GetString(0));
                }
            }

            if (integrityRows.Count != 1 || !string.Equals(integrityRows[0], "ok", StringComparison.OrdinalIgnoreCase))
            {
                var detail = integrityRows.Count > 0 ? string.Join("; ", integrityRows.Take(3)) : "không nhận được kết quả 'ok'";
                throw new InvalidOperationException(
                    $"Tệp sao lưu '{safeName}' không vượt qua kiểm tra toàn vẹn SQLite ({detail}). Cơ sở dữ liệu hiện tại vẫn được giữ nguyên.");
            }

            var existingTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var tableCmd = conn.CreateCommand())
            {
                tableCmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
                using var reader = tableCmd.ExecuteReader();
                while (reader.Read())
                {
                    if (!reader.IsDBNull(0))
                        existingTables.Add(reader.GetString(0));
                }
            }

            var missingTables = RequiredV112Tables
                .Where(t => !existingTables.Contains(t))
                .ToList();

            if (missingTables.Count > 0)
            {
                throw new InvalidOperationException(
                    $"Tệp sao lưu '{safeName}' không có đầy đủ lược đồ chuẩn v1.12 (thiếu bảng: {string.Join(", ", missingTables)}). Cơ sở dữ liệu hiện tại vẫn được giữ nguyên.");
            }
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"Tệp sao lưu '{safeName}' bị hỏng hoặc không phải tệp cơ sở dữ liệu SQLite hợp lệ. Cơ sở dữ liệu hiện tại vẫn được giữ nguyên.",
                ex);
        }
    }

    private void CreatePreRestoreSafetyBackup()
    {
        Directory.CreateDirectory(_paths.BackupDirectory);
        var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var safetyPath = Path.Combine(_paths.BackupDirectory, $"analytics_pre_restore_{timestamp}.db");
        if (File.Exists(safetyPath))
        {
            safetyPath = Path.Combine(_paths.BackupDirectory, $"analytics_pre_restore_{timestamp}_{DateTime.Now:fff}.db");
        }

        var sourceCsb = new SqliteConnectionStringBuilder
        {
            DataSource = _paths.DatabasePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
            DefaultTimeout = 5
        };
        var destCsb = new SqliteConnectionStringBuilder
        {
            DataSource = safetyPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        };

        try
        {
            using var source = new SqliteConnection(sourceCsb.ToString());
            using var destination = new SqliteConnection(destCsb.ToString());
            source.Open();
            destination.Open();
            source.BackupDatabase(destination);
        }
        catch
        {
            try
            {
                if (File.Exists(safetyPath))
                    File.Delete(safetyPath);
            }
            catch
            {
                // Bỏ qua lỗi khi dọn tệp sao lưu dang dở
            }
            throw;
        }
    }
}
