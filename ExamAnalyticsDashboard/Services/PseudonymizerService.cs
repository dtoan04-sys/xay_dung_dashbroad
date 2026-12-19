using System.Security.Cryptography;
using System.Text;

namespace ExamAnalyticsDashboard.Services;

public class PseudonymizerService
{
    private const string FingerprintDomainConstant = "EDULENS_KEY_FINGERPRINT_V1";

    private readonly object _keyLock = new();
    private readonly string _keyPath;
    private byte[] _secretKey = Array.Empty<byte>();

    public string KeyFingerprint { get; private set; } = "";
    public bool KeyWasNewlyCreated { get; private set; }
    public bool IsKeyUnreadable { get; private set; }

    public PseudonymizerService(AppStoragePaths paths)
    {
        _keyPath = paths.HmacKeyPath;
        InitializeKey();
    }

    public string ComputeFingerprint() => KeyFingerprint;

    /// <summary>
    /// Tạo mới khóa HMAC 32 byte, lưu bảo vệ bằng Windows DPAPI vào hmac.key và cập nhật dấu vân tay khóa.
    /// Chỉ gọi khi giáo viên chủ động thực hiện thay thế toàn bộ dữ liệu cũ (replaceExisting).
    /// </summary>
    public void RegenerateAndSaveKey()
    {
        var rawKey = RandomNumberGenerator.GetBytes(32);
        var bytesToWrite = ProtectKeyBytes(rawKey);
        var fingerprint = ComputeKeyFingerprint(rawKey);

        lock (_keyLock)
        {
            var dir = Path.GetDirectoryName(_keyPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            if (File.Exists(_keyPath))
            {
                var baseArchivePath = $"{_keyPath}.bak_{DateTime.Now:yyyyMMdd_HHmmss}";
                var archivePath = baseArchivePath;
                int counter = 1;
                while (File.Exists(archivePath))
                {
                    archivePath = $"{baseArchivePath}_{counter}";
                    counter++;
                }

                File.Move(_keyPath, archivePath);
            }

            File.WriteAllBytes(_keyPath, bytesToWrite);
            _secretKey = rawKey;
            IsKeyUnreadable = false;
            KeyWasNewlyCreated = false;
            KeyFingerprint = fingerprint;
        }
    }

    /// <summary>
    /// Giả danh hóa ổn định mã học sinh theo khóa cục bộ (HMAC-SHA256) bảo vệ bằng Windows DPAPI.
    /// Không lưu tên, email hay mã học sinh gốc vào SQLite hoặc nhật ký.
    /// </summary>
    public string PseudonymizeStudentCode(string rawStudentCode)
    {
        var normalized = rawStudentCode.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(normalized))
            return "";

        byte[] key;
        lock (_keyLock)
        {
            key = _secretKey;
        }

        using var hmac = new HMACSHA256(key);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(normalized));
        var shortHex = Convert.ToHexString(hash)[..12];
        return $"HS-{shortHex}";
    }

    private void InitializeKey()
    {
        if (File.Exists(_keyPath))
        {
            try
            {
                var protectedBytes = File.ReadAllBytes(_keyPath);
                if (protectedBytes.Length == 0)
                    throw new CryptographicException("Tệp khóa HMAC rỗng.");

                var rawKey = OperatingSystem.IsWindows()
                    ? ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser)
                    : protectedBytes;

                if (rawKey.Length == 0)
                    throw new CryptographicException("Khóa HMAC giải mã không hợp lệ.");

                _secretKey = rawKey;
                KeyWasNewlyCreated = false;
                IsKeyUnreadable = false;
                KeyFingerprint = ComputeKeyFingerprint(rawKey);
                return;
            }
            catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
            {
                // Tuyệt đối không ghi đè tệp hmac.key hiện có trên đĩa; dùng khóa tạm trong bộ nhớ để tránh làm sập ứng dụng.
                _secretKey = RandomNumberGenerator.GetBytes(32);
                KeyWasNewlyCreated = false;
                IsKeyUnreadable = true;
                KeyFingerprint = "";
                return;
            }
        }

        var newKey = RandomNumberGenerator.GetBytes(32);
        var bytesToWrite = ProtectKeyBytes(newKey);
        var dir = Path.GetDirectoryName(_keyPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        File.WriteAllBytes(_keyPath, bytesToWrite);
        _secretKey = newKey;
        KeyWasNewlyCreated = true;
        IsKeyUnreadable = false;
        KeyFingerprint = ComputeKeyFingerprint(newKey);
    }

    private static byte[] ProtectKeyBytes(byte[] rawKey)
    {
        return OperatingSystem.IsWindows()
            ? ProtectedData.Protect(rawKey, null, DataProtectionScope.CurrentUser)
            : rawKey;
    }

    private static string ComputeKeyFingerprint(byte[] key)
    {
        using var hmac = new HMACSHA256(key);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(FingerprintDomainConstant));
        return Convert.ToHexString(hash);
    }
}
