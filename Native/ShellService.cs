using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using NothingExplorer.Core.Interfaces;
using Vanara.PInvoke;

namespace NothingExplorer.Native;

/// <summary>
/// Provides crash-isolated Windows Shell operations: Smart OS Fallback for virtual namespaces
/// (Control Panel, shell:::, MTP/PTP devices), item launching, native Properties dialog,
/// and Recycle Bin / permanent deletion.
/// </summary>
public sealed class ShellService : IShellService, IDisposable
{
    private readonly StaWorkerExecutor _staExecutor;

    public ShellService()
    {
        _staExecutor = new StaWorkerExecutor(workerCount: 1, threadPrefix: "NothingShellOpsSTA");
    }

    public bool IsVirtualOrUnsupportedNamespace(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var trimmed = path.Trim();
        if (trimmed.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("::{", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith(@"\\?\usb#", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("::{", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    public bool TryOpenInNativeExplorer(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{path}\"",
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool OpenItem(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = fullPath,
                WorkingDirectory = Path.GetDirectoryName(fullPath) ?? string.Empty,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool ShowPropertiesDialog(string fullPath, IntPtr ownerHwnd)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return false;
        }

        try
        {
            var info = new Shell32.SHELLEXECUTEINFO
            {
                cbSize = Marshal.SizeOf<Shell32.SHELLEXECUTEINFO>(),
                lpVerb = "properties",
                lpFile = fullPath,
                hwnd = ownerHwnd,
                nShellExecuteShow = ShowWindowCommand.SW_SHOW,
                fMask = Shell32.ShellExecuteMaskFlags.SEE_MASK_INVOKEIDLIST
            };

            return Shell32.ShellExecuteEx(ref info);
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> DeleteItemsAsync(IReadOnlyList<string> paths, bool permanentDelete, IntPtr ownerHwnd)
    {
        if (paths.Count == 0)
        {
            return false;
        }

        var result = await _staExecutor.RunAsync(() =>
        {
            // Double-null-terminated string list required by SHFileOperation.
            var fromPaths = string.Join('\0', paths) + "\0\0";
            var pFromPtr = Marshal.StringToHGlobalUni(fromPaths);

            try
            {
                var flags = Shell32.FILEOP_FLAGS.FOF_WANTNUKEWARNING;
                if (!permanentDelete)
                {
                    flags |= Shell32.FILEOP_FLAGS.FOF_ALLOWUNDO;
                }

                var fileOp = new Shell32.SHFILEOPSTRUCT
                {
                    hwnd = ownerHwnd,
                    wFunc = Shell32.ShellFileOperation.FO_DELETE,
                    pFrom = pFromPtr,
                    fFlags = flags
                };

                var res = Shell32.SHFileOperation(ref fileOp);
                return res == 0 && !fileOp.fAnyOperationsAborted;
            }
            finally
            {
                Marshal.FreeHGlobal(pFromPtr);
            }
        }, timeout: TimeSpan.FromMinutes(2)).ConfigureAwait(false);

        return result;
    }

    public void Dispose()
    {
        _staExecutor.Dispose();
    }
}
