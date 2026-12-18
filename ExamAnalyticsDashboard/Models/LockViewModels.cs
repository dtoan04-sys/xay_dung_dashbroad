namespace ExamAnalyticsDashboard.Models;

public class LockScreenViewModel
{
    public bool IsConfigured { get; set; }
    public bool IsEnabled { get; set; }
    public string DisplayName { get; set; } = "Giáo viên";
    public string? ReturnUrl { get; set; }
    public string? ErrorMessage { get; set; }
    public int? RetryAfterSeconds { get; set; }
    public string ConfigFilePath { get; set; } = string.Empty;
}

public class LockSettingsViewModel
{
    public bool IsConfigured { get; set; }
    public bool IsEnabled { get; set; }
    public string DisplayName { get; set; } = "Giáo viên";
    public DateTime? UpdatedAtUtc { get; set; }
    public string ConfigFilePath { get; set; } = string.Empty;
    public string? SuccessMessage { get; set; }
    public string? ErrorMessage { get; set; }
}
