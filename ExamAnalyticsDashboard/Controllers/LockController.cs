using ExamAnalyticsDashboard.Models;
using ExamAnalyticsDashboard.Services;
using Microsoft.AspNetCore.Mvc;

namespace ExamAnalyticsDashboard.Controllers;

public class LockController : Controller
{
    private readonly AppLockService _appLockService;

    public LockController(AppLockService appLockService)
    {
        _appLockService = appLockService;
    }

    [HttpGet]
    public IActionResult Index(string? returnUrl = null)
    {
        if (!_appLockService.RequiresLockScreen(HttpContext))
        {
            return RedirectToLocalOrRoot(returnUrl);
        }

        return View("Index", BuildLockScreenViewModel(returnUrl));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Unlock(string? passcode, string? returnUrl = null)
    {
        var result = _appLockService.TryUnlock(HttpContext, passcode ?? string.Empty);
        if (result.Success)
        {
            return RedirectToLocalOrRoot(returnUrl);
        }

        return View("Index", BuildLockScreenViewModel(
            returnUrl,
            errorMessage: result.ErrorMessage,
            retryAfterSeconds: result.RetryAfterSeconds));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Setup(
        string? displayName,
        string? passcode,
        string? confirmPasscode,
        string? returnUrl = null)
    {
        var result = _appLockService.SetupPasscode(
            HttpContext,
            displayName,
            passcode ?? string.Empty,
            confirmPasscode ?? string.Empty);

        if (result.Success)
        {
            return RedirectToLocalOrRoot(returnUrl);
        }

        return View("Index", BuildLockScreenViewModel(
            returnUrl,
            errorMessage: result.ErrorMessage,
            displayNameOverride: displayName));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Skip()
    {
        var result = _appLockService.SkipInitialSetup();
        if (!result.Success)
        {
            return RedirectToAction(nameof(Index));
        }

        return Redirect("/");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult LockNow()
    {
        _appLockService.LockNow(HttpContext);
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult QuickLock()
    {
        var state = _appLockService.GetState();
        if (!state.IsEnabled)
        {
            return RedirectToAction(nameof(Settings));
        }

        _appLockService.LockNow(HttpContext);
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public IActionResult Settings()
    {
        if (_appLockService.RequiresLockScreen(HttpContext))
        {
            return RedirectToAction(nameof(Index), new { returnUrl = "/Lock/Settings" });
        }

        var state = _appLockService.GetState();
        var vm = new LockSettingsViewModel
        {
            IsConfigured = state.IsConfigured,
            IsEnabled = state.IsEnabled,
            DisplayName = state.DisplayName,
            UpdatedAtUtc = state.UpdatedAtUtc,
            ConfigFilePath = _appLockService.ConfigFilePath,
            SuccessMessage = TempData["LockSuccess"] as string,
            ErrorMessage = TempData["LockError"] as string
        };

        return View("Settings", vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult UpdateSettings(
        string? actionType,
        string? displayName,
        string? currentPasscode,
        string? newPasscode,
        string? confirmPasscode)
    {
        if (_appLockService.RequiresLockScreen(HttpContext))
        {
            return RedirectToAction(nameof(Index), new { returnUrl = "/Lock/Settings" });
        }

        var normalizedAction = (actionType ?? string.Empty).Trim().ToLowerInvariant();
        var result = _appLockService.UpdateSettings(
            HttpContext,
            normalizedAction,
            displayName,
            currentPasscode,
            newPasscode,
            confirmPasscode);

        if (result.Success)
        {
            TempData["LockSuccess"] = normalizedAction switch
            {
                "enable" => "Đã bật khóa ứng dụng bằng mã khóa.",
                "change" => "Đã đổi mã khóa ứng dụng thành công.",
                "disable" => "Đã tắt khóa ứng dụng.",
                "profile" => "Đã cập nhật tên hiển thị trên màn hình khóa.",
                _ => "Đã cập nhật cài đặt khóa ứng dụng."
            };
        }
        else
        {
            TempData["LockError"] = result.ErrorMessage ?? "Không thể cập nhật cài đặt khóa ứng dụng.";
        }

        return RedirectToAction(nameof(Settings));
    }

    private LockScreenViewModel BuildLockScreenViewModel(
        string? returnUrl,
        string? errorMessage = null,
        int? retryAfterSeconds = null,
        string? displayNameOverride = null)
    {
        var state = _appLockService.GetState();
        return new LockScreenViewModel
        {
            IsConfigured = state.IsConfigured,
            IsEnabled = state.IsEnabled,
            DisplayName = !string.IsNullOrWhiteSpace(displayNameOverride)
                ? displayNameOverride.Trim()
                : state.DisplayName,
            ReturnUrl = Url.IsLocalUrl(returnUrl) ? returnUrl : null,
            ErrorMessage = errorMessage,
            RetryAfterSeconds = retryAfterSeconds,
            ConfigFilePath = _appLockService.ConfigFilePath
        };
    }

    private IActionResult RedirectToLocalOrRoot(string? returnUrl)
    {
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            return LocalRedirect(returnUrl);
        }

        return Redirect("/");
    }
}
