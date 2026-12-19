using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ExamAnalyticsDashboard.Services;

public sealed record AppLockState(
    bool IsConfigured,
    bool IsEnabled,
    string DisplayName,
    DateTime? UpdatedAtUtc);

public sealed record AppLockResult(
    bool Success,
    string? ErrorMessage = null,
    int? RetryAfterSeconds = null);

public class AppLockService
{
    public const string UnlockCookieName = "edulens_unlock";
    public const string DefaultDisplayName = "Giáo viên";

    private const int MinPasscodeLength = 4;
    private const int MaxDisplayNameLength = 60;
    private const int Pbkdf2Iterations = 100_000;
    private const int SaltLength = 16;
    private const int HashLength = 32;
    private const int MaxFailedAttempts = 5;
    private static readonly TimeSpan CooldownDuration = TimeSpan.FromSeconds(15);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly object _sync = new();
    private readonly string _configPath;
    private AppLockConfig _config;
    private string _sessionToken;
    private int _failedAttempts;
    private DateTime? _cooldownUntilUtc;

    public string ConfigFilePath => _configPath;

    public AppLockService(AppStoragePaths storagePaths)
    {
        Directory.CreateDirectory(storagePaths.DataDirectory);
        _configPath = Path.Combine(storagePaths.DataDirectory, "app_lock.json");
        _config = LoadConfigFromDisk(_configPath);
        _sessionToken = GenerateSessionToken();
    }

    public AppLockState GetState()
    {
        lock (_sync)
        {
            SyncWithDiskIfDeletedLocked();
            return new AppLockState(
                _config.IsConfigured,
                _config.IsEnabled,
                NormalizeDisplayName(_config.DisplayName),
                _config.UpdatedAtUtc);
        }
    }

    public bool RequiresLockScreen(HttpContext ctx)
    {
        lock (_sync)
        {
            SyncWithDiskIfDeletedLocked();

            if (!_config.IsConfigured)
                return true;

            if (!_config.IsEnabled)
                return false;

            if (!ctx.Request.Cookies.TryGetValue(UnlockCookieName, out var cookieToken) ||
                string.IsNullOrEmpty(cookieToken))
            {
                return true;
            }

            return !FixedTimeEqualsUtf8(cookieToken, _sessionToken);
        }
    }

    public AppLockResult SetupPasscode(
        HttpContext ctx,
        string? displayName,
        string passcode,
        string confirmPasscode)
    {
        lock (_sync)
        {
            SyncWithDiskIfDeletedLocked();

            if (_config.IsConfigured)
            {
                return new AppLockResult(
                    false,
                    "Mã khóa ứng dụng đã được thiết lập. Vui lòng thay đổi trong mục Khóa ứng dụng.");
            }

            var validationError = ValidateNewPasscode(passcode, confirmPasscode);
            if (validationError is not null)
                return new AppLockResult(false, validationError);

            var (saltBase64, hashBase64) = HashPasscode(passcode);
            _config = new AppLockConfig
            {
                IsConfigured = true,
                IsEnabled = true,
                DisplayName = NormalizeDisplayName(displayName),
                SaltBase64 = saltBase64,
                PasscodeHashBase64 = hashBase64,
                UpdatedAtUtc = DateTime.UtcNow
            };

            SaveConfigToDiskLocked();
            ResetRateLimitLocked();
            SetUnlockCookie(ctx, _sessionToken);

            return new AppLockResult(true);
        }
    }

    public AppLockResult SkipInitialSetup()
    {
        lock (_sync)
        {
            SyncWithDiskIfDeletedLocked();

            if (_config.IsConfigured)
            {
                return new AppLockResult(
                    false,
                    "Cấu hình khóa ứng dụng đã tồn tại.");
            }

            _config = new AppLockConfig
            {
                IsConfigured = true,
                IsEnabled = false,
                DisplayName = DefaultDisplayName,
                SaltBase64 = null,
                PasscodeHashBase64 = null,
                UpdatedAtUtc = DateTime.UtcNow
            };

            SaveConfigToDiskLocked();
            ResetRateLimitLocked();

            return new AppLockResult(true);
        }
    }

    public AppLockResult TryUnlock(HttpContext ctx, string passcode)
    {
        lock (_sync)
        {
            SyncWithDiskIfDeletedLocked();

            if (!_config.IsConfigured)
            {
                return new AppLockResult(
                    false,
                    "Chưa thiết lập mã khóa ứng dụng.");
            }

            if (!_config.IsEnabled)
            {
                SetUnlockCookie(ctx, _sessionToken);
                return new AppLockResult(true);
            }

            var nowUtc = DateTime.UtcNow;
            if (_cooldownUntilUtc.HasValue)
            {
                if (nowUtc < _cooldownUntilUtc.Value)
                {
                    var remainingSeconds = Math.Max(1, (int)Math.Ceiling((_cooldownUntilUtc.Value - nowUtc).TotalSeconds));
                    return new AppLockResult(
                        false,
                        $"Bạn đã nhập sai quá {MaxFailedAttempts} lần. Vui lòng thử lại sau {remainingSeconds} giây.",
                        remainingSeconds);
                }

                ResetRateLimitLocked();
            }

            if (VerifyPasscodeLocked(passcode))
            {
                ResetRateLimitLocked();
                SetUnlockCookie(ctx, _sessionToken);
                return new AppLockResult(true);
            }

            _failedAttempts++;
            if (_failedAttempts >= MaxFailedAttempts)
            {
                _cooldownUntilUtc = nowUtc.Add(CooldownDuration);
                var cooldownSeconds = (int)CooldownDuration.TotalSeconds;
                return new AppLockResult(
                    false,
                    $"Bạn đã nhập sai quá {MaxFailedAttempts} lần. Vui lòng thử lại sau {cooldownSeconds} giây.",
                    cooldownSeconds);
            }

            var remainingAttempts = MaxFailedAttempts - _failedAttempts;
            return new AppLockResult(
                false,
                $"Mã khóa không đúng. Còn {remainingAttempts} lần thử trước khi tạm khóa {(int)CooldownDuration.TotalSeconds} giây.");
        }
    }

    public void LockNow(HttpContext ctx)
    {
        lock (_sync)
        {
            _sessionToken = GenerateSessionToken();
            DeleteUnlockCookie(ctx);
        }
    }

    public void LockAllSessions()
    {
        lock (_sync)
        {
            _sessionToken = GenerateSessionToken();
        }
    }

    public AppLockResult UpdateSettings(
        HttpContext ctx,
        string actionType,
        string? displayName,
        string? currentPasscode,
        string? newPasscode,
        string? confirmPasscode)
    {
        var normalizedAction = (actionType ?? string.Empty).Trim().ToLowerInvariant();

        lock (_sync)
        {
            SyncWithDiskIfDeletedLocked();

            switch (normalizedAction)
            {
                case "profile":
                {
                    _config.IsConfigured = true;
                    _config.DisplayName = NormalizeDisplayName(displayName);
                    _config.UpdatedAtUtc = DateTime.UtcNow;
                    SaveConfigToDiskLocked();
                    return new AppLockResult(true);
                }

                case "enable":
                {
                    if (_config.IsEnabled)
                    {
                        return new AppLockResult(false, "Khóa ứng dụng đang được bật.");
                    }

                    var validationError = ValidateNewPasscode(newPasscode, confirmPasscode);
                    if (validationError is not null)
                        return new AppLockResult(false, validationError);

                    var (saltBase64, hashBase64) = HashPasscode(newPasscode!);
                    _config.IsConfigured = true;
                    _config.IsEnabled = true;
                    if (!string.IsNullOrWhiteSpace(displayName))
                        _config.DisplayName = NormalizeDisplayName(displayName);
                    _config.SaltBase64 = saltBase64;
                    _config.PasscodeHashBase64 = hashBase64;
                    _config.UpdatedAtUtc = DateTime.UtcNow;

                    SaveConfigToDiskLocked();
                    ResetRateLimitLocked();
                    SetUnlockCookie(ctx, _sessionToken);
                    return new AppLockResult(true);
                }

                case "change":
                {
                    if (!_config.IsEnabled)
                    {
                        return new AppLockResult(false, "Khóa ứng dụng đang tắt. Hãy bật khóa trước khi đổi mã.");
                    }

                    if (!VerifyPasscodeLocked(currentPasscode))
                    {
                        return new AppLockResult(false, "Mã khóa hiện tại không đúng.");
                    }

                    var validationError = ValidateNewPasscode(newPasscode, confirmPasscode);
                    if (validationError is not null)
                        return new AppLockResult(false, validationError);

                    var (saltBase64, hashBase64) = HashPasscode(newPasscode!);
                    _config.SaltBase64 = saltBase64;
                    _config.PasscodeHashBase64 = hashBase64;
                    _config.UpdatedAtUtc = DateTime.UtcNow;

                    SaveConfigToDiskLocked();
                    ResetRateLimitLocked();
                    _sessionToken = GenerateSessionToken();
                    SetUnlockCookie(ctx, _sessionToken);
                    return new AppLockResult(true);
                }

                case "disable":
                {
                    if (!_config.IsEnabled)
                    {
                        return new AppLockResult(false, "Khóa ứng dụng đang tắt.");
                    }

                    if (!VerifyPasscodeLocked(currentPasscode))
                    {
                        return new AppLockResult(false, "Mã khóa hiện tại không đúng.");
                    }

                    _config.IsConfigured = true;
                    _config.IsEnabled = false;
                    _config.SaltBase64 = null;
                    _config.PasscodeHashBase64 = null;
                    _config.UpdatedAtUtc = DateTime.UtcNow;

                    SaveConfigToDiskLocked();
                    ResetRateLimitLocked();
                    DeleteUnlockCookie(ctx);
                    return new AppLockResult(true);
                }

                default:
                    return new AppLockResult(false, "Thao tác không hợp lệ.");
            }
        }
    }

    private static string? ValidateNewPasscode(string? passcode, string? confirmPasscode)
    {
        if (string.IsNullOrEmpty(passcode) || passcode.Length < MinPasscodeLength)
        {
            return $"Mã khóa phải có ít nhất {MinPasscodeLength} ký tự.";
        }

        if (!string.Equals(passcode, confirmPasscode, StringComparison.Ordinal))
        {
            return "Xác nhận mã khóa không khớp.";
        }

        return null;
    }

    private static (string SaltBase64, string HashBase64) HashPasscode(string passcode)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltLength);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(passcode),
            salt,
            Pbkdf2Iterations,
            HashAlgorithmName.SHA256,
            HashLength);

        return (Convert.ToBase64String(salt), Convert.ToBase64String(hash));
    }

    private bool VerifyPasscodeLocked(string? passcode)
    {
        if (string.IsNullOrEmpty(passcode) ||
            string.IsNullOrEmpty(_config.SaltBase64) ||
            string.IsNullOrEmpty(_config.PasscodeHashBase64))
        {
            return false;
        }

        try
        {
            var salt = Convert.FromBase64String(_config.SaltBase64);
            var storedHash = Convert.FromBase64String(_config.PasscodeHashBase64);
            var computedHash = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(passcode),
                salt,
                Pbkdf2Iterations,
                HashAlgorithmName.SHA256,
                storedHash.Length);

            return CryptographicOperations.FixedTimeEquals(computedHash, storedHash);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private void SyncWithDiskIfDeletedLocked()
    {
        if (_config.IsConfigured && !File.Exists(_configPath))
        {
            _config = CreateDefaultConfig();
            ResetRateLimitLocked();
        }
    }

    private void ResetRateLimitLocked()
    {
        _failedAttempts = 0;
        _cooldownUntilUtc = null;
    }

    private void SaveConfigToDiskLocked()
    {
        var dir = Path.GetDirectoryName(_configPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPath = $"{_configPath}.{Guid.NewGuid():N}.tmp";
        var json = JsonSerializer.Serialize(_config, JsonOptions);
        File.WriteAllText(tempPath, json, Encoding.UTF8);
        File.Move(tempPath, _configPath, overwrite: true);
    }

    private static AppLockConfig LoadConfigFromDisk(string path)
    {
        if (!File.Exists(path))
            return CreateDefaultConfig();

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            var config = JsonSerializer.Deserialize<AppLockConfig>(json);
            if (config is null)
                return CreateDefaultConfig();

            config.DisplayName = NormalizeDisplayName(config.DisplayName);
            return config;
        }
        catch
        {
            return CreateDefaultConfig();
        }
    }

    private static AppLockConfig CreateDefaultConfig() => new()
    {
        IsConfigured = false,
        IsEnabled = false,
        DisplayName = DefaultDisplayName
    };

    private static string NormalizeDisplayName(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName))
            return DefaultDisplayName;

        var trimmed = displayName.Trim();
        return trimmed.Length > MaxDisplayNameLength
            ? trimmed[..MaxDisplayNameLength]
            : trimmed;
    }

    private static string GenerateSessionToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static bool FixedTimeEqualsUtf8(string a, string b)
    {
        var aBytes = Encoding.UTF8.GetBytes(a);
        var bBytes = Encoding.UTF8.GetBytes(b);
        return aBytes.Length == bBytes.Length &&
               CryptographicOperations.FixedTimeEquals(aBytes, bBytes);
    }

    private static void SetUnlockCookie(HttpContext ctx, string token)
    {
        ctx.Response.Cookies.Append(
            UnlockCookieName,
            token,
            new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                IsEssential = true,
                Path = "/"
            });
    }

    private static void DeleteUnlockCookie(HttpContext ctx)
    {
        ctx.Response.Cookies.Delete(
            UnlockCookieName,
            new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                IsEssential = true,
                Path = "/"
            });
    }

    private sealed class AppLockConfig
    {
        public bool IsConfigured { get; set; }
        public bool IsEnabled { get; set; }
        public string DisplayName { get; set; } = DefaultDisplayName;
        public string? SaltBase64 { get; set; }
        public string? PasscodeHashBase64 { get; set; }
        public DateTime? UpdatedAtUtc { get; set; }
    }
}
