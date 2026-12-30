using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace ExplorerBenchmark;

public static class NativeInputAndAutomation
{
    public const uint WM_CLOSE = 0x0010;
    public const ushort VK_CONTROL = 0x11;
    public const ushort VK_MENU = 0x12; // Alt
    public const ushort VK_RETURN = 0x0D;
    public const ushort VK_LEFT = 0x25;
    public const ushort VK_D = 0x44;
    public const ushort VK_F = 0x46;
    public const ushort VK_T = 0x54;

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    public static HashSet<IntPtr> GetVisibleExplorerWindowHandles()
    {
        var handles = new HashSet<IntPtr>();
        var sb = new StringBuilder(64);

        EnumWindows((hWnd, _) =>
        {
            if (IsWindowVisible(hWnd))
            {
                sb.Clear();
                if (GetClassName(hWnd, sb, sb.Capacity) > 0 &&
                    string.Equals(sb.ToString(), "CabinetWClass", StringComparison.Ordinal))
                {
                    handles.Add(hWnd);
                }
            }

            return true;
        }, IntPtr.Zero);

        return handles;
    }

    public static IntPtr WaitForNewExplorerHandle(HashSet<IntPtr> existingHandles, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            foreach (var h in GetVisibleExplorerWindowHandles())
            {
                if (!existingHandles.Contains(h))
                {
                    return h;
                }
            }

            Thread.Sleep(10);
        }

        return IntPtr.Zero;
    }

    public static AutomationElement? WaitForWindowByProcessId(int processId, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        var cond = new PropertyCondition(AutomationElement.ProcessIdProperty, processId);

        while (sw.Elapsed < timeout)
        {
            try
            {
                var win = AutomationElement.RootElement.FindFirst(TreeScope.Children, cond);
                if (win is not null && !win.Current.IsOffscreen)
                {
                    return win;
                }
            }
            catch
            {
                // Window still initializing.
            }

            Thread.Sleep(10);
        }

        return null;
    }

    /// <summary>
    /// Waits until the window's file list control (List / DataGrid) is visible, populated with items,
    /// and responsive to UI Automation queries.
    /// </summary>
    public static bool WaitForPopulatedFileList(AutomationElement window, string? expectedItemSubstring, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        var listCond = new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.List),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataGrid));
        var itemCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem);

        while (sw.Elapsed < timeout)
        {
            try
            {
                var lists = window.FindAll(TreeScope.Descendants, listCond);
                foreach (AutomationElement list in lists)
                {
                    if (list.Current.IsOffscreen) continue;

                    if (string.IsNullOrEmpty(expectedItemSubstring))
                    {
                        var firstItem = list.FindFirst(TreeScope.Children, itemCond);
                        if (firstItem is not null && !string.IsNullOrEmpty(firstItem.Current.Name))
                        {
                            return true;
                        }
                    }
                    else
                    {
                        var items = list.FindAll(TreeScope.Children, itemCond);
                        for (int i = 0; i < Math.Min(items.Count, 30); i++)
                        {
                            var name = items[i].Current.Name;
                            if (!string.IsNullOrEmpty(name) &&
                                name.Contains(expectedItemSubstring, StringComparison.OrdinalIgnoreCase))
                            {
                                return true;
                            }
                        }
                    }
                }
            }
            catch
            {
                // Element tree updating during navigation.
            }

            Thread.Sleep(15);
        }

        return false;
    }

    public static void SendChord(ushort modifierVk, ushort keyVk)
    {
        var inputs = new INPUT[]
        {
            MakeKeyInput(modifierVk, keyUp: false),
            MakeKeyInput(keyVk, keyUp: false),
            MakeKeyInput(keyVk, keyUp: true),
            MakeKeyInput(modifierVk, keyUp: true)
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    public static void SendKey(ushort keyVk)
    {
        var inputs = new INPUT[]
        {
            MakeKeyInput(keyVk, keyUp: false),
            MakeKeyInput(keyVk, keyUp: true)
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    public static void TypeText(string text)
    {
        var inputs = new List<INPUT>(text.Length * 2);
        foreach (var ch in text)
        {
            inputs.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE }
                }
            });
            inputs.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP }
                }
            });
        }

        SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
    }

    public static double GetTotalExplorerPrivateMb()
    {
        long total = 0;
        foreach (var p in Process.GetProcessesByName("explorer"))
        {
            try
            {
                p.Refresh();
                total += p.WorkingSet64;
            }
            catch { }
            finally
            {
                p.Dispose();
            }
        }

        return total / (1024.0 * 1024.0);
    }

    public static double GetProcessWorkingSetMb(Process proc)
    {
        proc.Refresh();
        return proc.WorkingSet64 / (1024.0 * 1024.0);
    }

    public static void CloseWindowGracefully(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero)
        {
            PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }
    }

    private static INPUT MakeKeyInput(ushort vk, bool keyUp)
    {
        return new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    dwFlags = keyUp ? KEYEVENTF_KEYUP : 0
                }
            }
        };
    }
}
