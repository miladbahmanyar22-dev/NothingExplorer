using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using NothingExplorer.Core.Models;
using Vanara.PInvoke;

namespace NothingExplorer.Native;

/// <summary>
/// Applies Windows 11 native rounded corners, dark/light DWM attributes, hairline border tint,
/// and proper maximized work-area bounds for borderless WindowChrome windows.
/// </summary>
public static class DwmWindowHelper
{
    private const int WM_GETMINMAXINFO = 0x0024;

    public static void ApplyNothingWindowChrome(
        Window window,
        bool isDarkMode,
        WindowBackdropMode backdropMode = WindowBackdropMode.SolidMatte)
    {
        var helper = new WindowInteropHelper(window);
        var hwnd = helper.Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            // Native Windows 11 rounded corners
            DwmApi.DwmSetWindowAttribute(
                hwnd,
                DwmApi.DWMWINDOWATTRIBUTE.DWMWA_WINDOW_CORNER_PREFERENCE,
                DwmApi.DWM_WINDOW_CORNER_PREFERENCE.DWMWCP_ROUND);

            // Immersive Dark Mode titlebar / system menu alignment
            DwmApi.DwmSetWindowAttribute(
                hwnd,
                DwmApi.DWMWINDOWATTRIBUTE.DWMWA_USE_IMMERSIVE_DARK_MODE,
                isDarkMode);

            // 1px hairline outer DWM border matching Nothing OS palette (COLORREF = 0x00BBGGRR)
            uint borderColor = isDarkMode ? 0x00262626u : 0x00DCDCDCu;
            DwmApi.DwmSetWindowAttribute(
                hwnd,
                DwmApi.DWMWINDOWATTRIBUTE.DWMWA_BORDER_COLOR,
                borderColor);

            // Windows 11 22H2+ Backdrop: 1 = DWMSBT_NONE (Solid Matte), 2 = DWMSBT_MAINWINDOW (Mica), 3 = DWMSBT_TRANSIENTWINDOW (Acrylic)
            int backdropType = backdropMode switch
            {
                WindowBackdropMode.Mica => 2,
                WindowBackdropMode.Acrylic => 3,
                _ => 1
            };

            DwmApi.DwmSetWindowAttribute(
                hwnd,
                DwmApi.DWMWINDOWATTRIBUTE.DWMWA_SYSTEMBACKDROP_TYPE,
                backdropType);
        }
        catch
        {
            // Gracefully ignore on older Windows 10 builds where certain DWM attributes are unavailable.
        }
    }

    public static void AttachMaximizeWorkAreaFix(Window window)
    {
        var source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
        source?.AddHook(WndProc);
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_GETMINMAXINFO)
        {
            WmGetMinMaxInfo(hwnd, lParam);
            handled = true;
        }

        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMinMaxInfo
    {
        public NativePoint PtReserved;
        public NativePoint PtMaxSize;
        public NativePoint PtMaxPosition;
        public NativePoint PtMinTrackSize;
        public NativePoint PtMaxTrackSize;
    }

    private static void WmGetMinMaxInfo(IntPtr hwnd, IntPtr lParam)
    {
        var mmi = Marshal.PtrToStructure<NativeMinMaxInfo>(lParam);
        var monitor = User32.MonitorFromWindow(hwnd, User32.MonitorFlags.MONITOR_DEFAULTTONEAREST);

        if (monitor != IntPtr.Zero)
        {
            var monitorInfo = new User32.MONITORINFO { cbSize = (uint)Marshal.SizeOf<User32.MONITORINFO>() };
            if (User32.GetMonitorInfo(monitor, ref monitorInfo))
            {
                var rcWork = monitorInfo.rcWork;
                var rcMonitor = monitorInfo.rcMonitor;

                mmi.PtMaxPosition.X = Math.Abs(rcWork.Left - rcMonitor.Left);
                mmi.PtMaxPosition.Y = Math.Abs(rcWork.Top - rcMonitor.Top);
                mmi.PtMaxSize.X = Math.Abs(rcWork.Right - rcWork.Left);
                mmi.PtMaxSize.Y = Math.Abs(rcWork.Bottom - rcWork.Top);
            }
        }

        Marshal.StructureToPtr(mmi, lParam, true);
    }
}
