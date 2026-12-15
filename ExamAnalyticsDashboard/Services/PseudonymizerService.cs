using System.Security.Cryptography;
using System.Text;

namespace ExamAnalyticsDashboard.Services;

public class PseudonymizerService
{
    private readonly byte[] _secretKey;

    public PseudonymizerService(AppStoragePaths paths)
    {
        _secretKey = LoadOrCreateKey(paths.HmacKeyPath);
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

        using var hmac = new HMACSHA256(_secretKey);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(normalized));
        var shortHex = Convert.ToHexString(hash)[..12];
        return $"HS-{shortHex}";
    }

    private static byte[] LoadOrCreateKey(string keyPath)
    {
        if (File.Exists(keyPath))
        {
            var protectedBytes = File.ReadAllBytes(keyPath);
            if (OperatingSystem.IsWindows())
            {
                return ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
            }
            return protectedBytes;
        }

        var rawKey = RandomNumberGenerator.GetBytes(32);
        var bytesToWrite = OperatingSystem.IsWindows()
            ? ProtectedData.Protect(rawKey, null, DataProtectionScope.CurrentUser)
            : rawKey;

        File.WriteAllBytes(keyPath, bytesToWrite);
        return rawKey;
    }
}
