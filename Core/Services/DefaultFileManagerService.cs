using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using NothingExplorer.Core.Interfaces;
using Vanara.PInvoke;

namespace NothingExplorer.Core.Services;

/// <summary>
/// Safe, reversible Windows Default File Manager integration:
/// - Writes user-level HKCU registry overrides (no Administrator rights required) for Folder and Directory open commands.
/// - Registers a clean WH_KEYBOARD_LL hook to intercept Win+E and open a new tab/window in Nothing Explorer.
/// - Provides 1-click Restore Windows Default that cleanly deletes all HKCU override keys and unhooks Win+E.
/// </summary>
public sealed class DefaultFileManagerService : IDefaultFileManagerService
{
    private const string FolderOpenKey = @"Software\Classes\Folder\shell\open";
    private const string DirectoryOpenKey = @"Software\Classes\Directory\shell\open";
    private const string StartupRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "NothingExplorer";
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int VK_E = 0x45;
    private const int VK_LWIN = 0x5B;
    private const int VK_RWIN = 0x5C;

    private readonly ISettingsService _settingsService;
    private User32.SafeHHOOK? _keyboardHook;
    private User32.HookProc? _hookDelegate;

    public event EventHandler? WinEPressed;

    public bool IsWinEHookActive => _keyboardHook is { IsInvalid: false };

    public bool IsRegisteredAsDefault
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey($@"{DirectoryOpenKey}\command");
                var val = key?.GetValue(null) as string;
                var exePath = Environment.ProcessPath;
                return !string.IsNullOrWhiteSpace(val) &&
                       !string.IsNullOrWhiteSpace(exePath) &&
                       val.Contains(exePath, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }

    public DefaultFileManagerService(ISettingsService settingsService)
    {
        _settingsService = settingsService;
        if (settingsService.Current.InterceptWinE && IsRegisteredAsDefault)
        {
            StartWinEHook();
        }
    }

    public bool IsStartWithWindowsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(StartupRunKey);
                var val = key?.GetValue(StartupValueName) as string;
                return !string.IsNullOrWhiteSpace(val);
            }
            catch
            {
                return false;
            }
        }
    }

    public bool SetStartWithWindows(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(StartupRunKey);
            if (enable)
            {
                var exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath)) return false;
                key.SetValue(StartupValueName, $"\"{exePath}\" --background", RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(StartupValueName, throwOnMissingValue: false);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool EnableAsDefaultFileManager()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath))
            {
                return false;
            }

            var command = $"\"{exePath}\" \"%1\"";

            WriteOpenCommand(FolderOpenKey, command);
            WriteOpenCommand(DirectoryOpenKey, command);

            StartWinEHook();
            _settingsService.Current.InterceptWinE = true;
            _settingsService.Save();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool RestoreWindowsDefault()
    {
        try
        {
            StopWinEHook();
            Registry.CurrentUser.DeleteSubKeyTree(FolderOpenKey, throwOnMissingSubKey: false);
            Registry.CurrentUser.DeleteSubKeyTree(DirectoryOpenKey, throwOnMissingSubKey: false);

            _settingsService.Current.InterceptWinE = false;
            _settingsService.Save();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void StartWinEHook()
    {
        if (IsWinEHookActive)
        {
            return;
        }

        try
        {
            _hookDelegate = HookCallback;
            using var currentProcess = Process.GetCurrentProcess();
            using var currentModule = currentProcess.MainModule;
            var hMod = Kernel32.GetModuleHandle(currentModule?.ModuleName);

            _keyboardHook = User32.SetWindowsHookEx(
                User32.HookType.WH_KEYBOARD_LL,
                _hookDelegate,
                hMod,
                0);
        }
        catch
        {
            // Ignore hook registration errors in restricted sandboxes.
        }
    }

    public void StopWinEHook()
    {
        if (_keyboardHook is not null)
        {
            _keyboardHook.Dispose();
            _keyboardHook = null;
        }

        _hookDelegate = null;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN))
        {
            var vkCode = Marshal.ReadInt32(lParam);
            if (vkCode == VK_E)
            {
                bool winDown = (User32.GetAsyncKeyState(VK_LWIN) & 0x8000) != 0 ||
                               (User32.GetAsyncKeyState(VK_RWIN) & 0x8000) != 0;

                if (winDown)
                {
                    WinEPressed?.Invoke(this, EventArgs.Empty);
                    return (IntPtr)1; // Suppress native Windows Explorer Win+E launch
                }
            }
        }

        return User32.CallNextHookEx(User32.HHOOK.NULL, nCode, wParam, lParam);
    }

    private static void WriteOpenCommand(string openKeyPath, string command)
    {
        using var cmdKey = Registry.CurrentUser.CreateSubKey($@"{openKeyPath}\command");
        cmdKey.SetValue(null, command, RegistryValueKind.String);
        // Empty DelegateExecute tells Windows Shell to execute our command instead of the default Explorer COM delegate.
        cmdKey.SetValue("DelegateExecute", string.Empty, RegistryValueKind.String);
    }

    public void Dispose()
    {
        StopWinEHook();
    }
}
