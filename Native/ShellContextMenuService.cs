using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using NothingExplorer.Core.Interfaces;
using Vanara.PInvoke;

namespace NothingExplorer.Native;

/// <summary>
/// Displays the native Windows Shell IContextMenu (supporting third-party shell extensions
/// such as 7-Zip, Git, PowerToys, etc.) inside an isolated dedicated STA thread with a
/// message-only Win32 host window for IContextMenu2/IContextMenu3 owner-draw forwarding
/// and strict exception trapping so faulty shell extensions cannot crash the main UI.
/// </summary>
public sealed class ShellContextMenuService : IShellContextMenuService
{
    private const uint CmdFirst = 1;
    private const uint CmdLast = 0x7FFF;

    private const uint WM_INITMENUPOPUP = 0x0117;
    private const uint WM_DRAWITEM = 0x002B;
    private const uint WM_MEASUREITEM = 0x002C;
    private const uint WM_MENUCHAR = 0x0120;

    public Task<bool> ShowContextMenuAsync(
        IReadOnlyList<string> paths,
        Point screenPoint,
        IntPtr ownerHwnd,
        CancellationToken cancellationToken = default)
    {
        if (paths.Count == 0 || cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(false);
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        // Dedicated per-invocation STA thread isolates third-party COM shell extensions completely.
        var staThread = new Thread(() =>
        {
            try
            {
                var invoked = ShowMenuOnIsolatedSta(paths, screenPoint, ownerHwnd);
                tcs.TrySetResult(invoked);
            }
            catch
            {
                // Trap any third-party shell extension crash/COM exception.
                tcs.TrySetResult(false);
            }
        })
        {
            Name = "NothingContextMenuSTA",
            IsBackground = true
        };

        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();

        return tcs.Task;
    }

    private static bool ShowMenuOnIsolatedSta(IReadOnlyList<string> paths, Point screenPoint, IntPtr ownerHwnd)
    {
        var validPaths = paths
            .Where(p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p)))
            .ToList();

        if (validPaths.Count == 0)
        {
            return false;
        }

        // All items in a shell IContextMenu invocation must share the same parent folder.
        var firstParent = Path.GetDirectoryName(validPaths[0].TrimEnd('\\'));
        if (string.IsNullOrEmpty(firstParent))
        {
            return false;
        }

        Shell32.IShellFolder? parentFolder = null;
        Shell32.IContextMenu? contextMenu = null;
        Shell32.IContextMenu2? contextMenu2 = null;
        Shell32.IContextMenu3? contextMenu3 = null;
        var childPidls = new List<IntPtr>();
        var fullPidls = new List<Shell32.PIDL>();

        try
        {
            foreach (var path in validPaths)
            {
                var hrParse = Shell32.SHParseDisplayName(path, IntPtr.Zero, out var pidl, 0, out _);
                if (hrParse.Failed || pidl.IsInvalid)
                {
                    continue;
                }

                fullPidls.Add(pidl);

                var hrBind = Shell32.SHBindToParent(
                    pidl,
                    typeof(Shell32.IShellFolder).GUID,
                    out var folderObj,
                    out var childPidl);

                if (hrBind.Succeeded && folderObj is Shell32.IShellFolder sf)
                {
                    if (parentFolder is null)
                    {
                        parentFolder = sf;
                    }
                    else
                    {
                        Marshal.ReleaseComObject(sf);
                    }

                    childPidls.Add(childPidl);
                }
            }

            if (parentFolder is null || childPidls.Count == 0)
            {
                return false;
            }

            var cmGuid = typeof(Shell32.IContextMenu).GUID;
            var pidlArray = childPidls.ToArray();
            var hrUi = parentFolder.GetUIObjectOf(
                ownerHwnd,
                (uint)pidlArray.Length,
                pidlArray,
                cmGuid,
                IntPtr.Zero,
                out var cmObj);

            if (hrUi.Failed || cmObj is not Shell32.IContextMenu cm)
            {
                return false;
            }

            contextMenu = cm;
            contextMenu2 = cm as Shell32.IContextMenu2;
            contextMenu3 = cm as Shell32.IContextMenu3;

            using var hMenu = User32.CreatePopupMenu();
            if (hMenu.IsNull)
            {
                return false;
            }

            var queryFlags = Shell32.CMF.CMF_NORMAL | Shell32.CMF.CMF_EXPLORE;
            if ((User32.GetKeyState((int)User32.VK.VK_SHIFT) & 0x8000) != 0)
            {
                queryFlags |= Shell32.CMF.CMF_EXTENDEDVERBS;
            }

            var hrQuery = contextMenu.QueryContextMenu(hMenu, 0, CmdFirst, CmdLast, queryFlags);
            if (hrQuery.Failed)
            {
                return false;
            }

            // Create a lightweight hidden Win32 window on this STA thread to host TrackPopupMenuEx
            // and forward owner-draw messages to IContextMenu2 / IContextMenu3.
            using var hostWindow = new ContextMenuMessageWindow(contextMenu2, contextMenu3);
            var hostHwnd = hostWindow.Handle != IntPtr.Zero ? hostWindow.Handle : ownerHwnd;

            User32.SetForegroundWindow(hostHwnd);

            var selectedCmd = User32.TrackPopupMenuEx(
                hMenu,
                User32.TrackPopupMenuFlags.TPM_RETURNCMD | User32.TrackPopupMenuFlags.TPM_RIGHTBUTTON,
                (int)Math.Round(screenPoint.X),
                (int)Math.Round(screenPoint.Y),
                hostHwnd);

            if (selectedCmd >= CmdFirst && selectedCmd <= CmdLast)
            {
                var invoke = new Shell32.CMINVOKECOMMANDINFOEX
                {
                    cbSize = (uint)Marshal.SizeOf<Shell32.CMINVOKECOMMANDINFOEX>(),
                    fMask = Shell32.CMIC.CMIC_MASK_UNICODE | Shell32.CMIC.CMIC_MASK_PTINVOKE,
                    hwnd = ownerHwnd,
                    lpVerb = new SafeResourceId((int)(selectedCmd - CmdFirst)),
                    lpVerbW = new SafeResourceId((int)(selectedCmd - CmdFirst)),
                    nShow = ShowWindowCommand.SW_SHOWNORMAL,
                    ptInvoke = new POINT((int)Math.Round(screenPoint.X), (int)Math.Round(screenPoint.Y))
                };

                var hrInvoke = contextMenu.InvokeCommand(invoke);
                return hrInvoke.Succeeded;
            }

            return false;
        }
        finally
        {
            if (contextMenu is not null) Marshal.ReleaseComObject(contextMenu);
            if (parentFolder is not null) Marshal.ReleaseComObject(parentFolder);
            foreach (var pidl in fullPidls) pidl.Dispose();
        }
    }

    private sealed class ContextMenuMessageWindow : IDisposable
    {
        private readonly Shell32.IContextMenu2? _cm2;
        private readonly Shell32.IContextMenu3? _cm3;
        private readonly User32.WindowProc _wndProcDelegate;
        private readonly string _className;
        private HWND _hwnd;

        public IntPtr Handle => _hwnd.DangerousGetHandle();

        public ContextMenuMessageWindow(Shell32.IContextMenu2? cm2, Shell32.IContextMenu3? cm3)
        {
            _cm2 = cm2;
            _cm3 = cm3;
            _wndProcDelegate = WndProc;
            _className = $"NothingShellCtxHost_{Guid.NewGuid():N}";

            var wc = new User32.WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<User32.WNDCLASSEX>(),
                lpfnWndProc = _wndProcDelegate,
                hInstance = Kernel32.GetModuleHandle(null),
                lpszClassName = _className
            };

            if (!User32.RegisterClassEx(wc).IsInvalid)
            {
                _hwnd = User32.CreateWindowEx(
                    0,
                    _className,
                    string.Empty,
                    0,
                    0, 0, 0, 0,
                    HWND.HWND_MESSAGE,
                    HMENU.NULL,
                    wc.hInstance,
                    IntPtr.Zero);
            }
        }

        private IntPtr WndProc(HWND hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (_cm3 is not null && msg == WM_MENUCHAR)
                {
                    if (_cm3.HandleMenuMsg2(msg, wParam, lParam, out var lResult).Succeeded)
                    {
                        return lResult;
                    }
                }
                else if (_cm2 is not null && msg is WM_INITMENUPOPUP or WM_DRAWITEM or WM_MEASUREITEM)
                {
                    if (_cm2.HandleMenuMsg(msg, wParam, lParam).Succeeded)
                    {
                        return IntPtr.Zero;
                    }
                }
            }
            catch
            {
                // Isolate owner-draw extension faults.
            }

            return User32.DefWindowProc(hwnd, msg, wParam, lParam);
        }

        public void Dispose()
        {
            if (!_hwnd.IsNull)
            {
                User32.DestroyWindow(_hwnd);
                _hwnd = HWND.NULL;
            }

            User32.UnregisterClass(_className, Kernel32.GetModuleHandle(null));
        }
    }
}
