using System;
using System.Text;
using System.Runtime.InteropServices;

namespace FanHud
{
    /// <summary>
    /// 让第二个实例把已在运行的窗口提到前台，而不是默默退出。
    /// 桌面挂件被其他窗口盖住后，用户再双击快捷方式就能找回来。
    /// </summary>
    internal static class SingleInstance
    {
        const int SW_RESTORE = 9;

        delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        static extern int GetWindowText(IntPtr hWnd, StringBuilder s, int max);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        static extern int GetClassName(IntPtr hWnd, StringBuilder s, int max);

        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr hWnd, int cmd);

        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr hWnd);

        /// <summary>找到已有的 FanHud 窗口并提到前台。返回是否找到。</summary>
        internal static bool ActivateExisting()
        {
            IntPtr found = IntPtr.Zero;
            try
            {
                EnumWindows((h, l) =>
                {
                    if (!IsWindowVisible(h)) return true;
                    var cls = new StringBuilder(256);
                    GetClassName(h, cls, 256);
                    if (cls.ToString().IndexOf("HwndWrapper", StringComparison.OrdinalIgnoreCase) < 0)
                        return true;
                    var title = new StringBuilder(256);
                    GetWindowText(h, title, 256);
                    if (title.ToString() != "FanHud") return true;
                    found = h;
                    return false;
                }, IntPtr.Zero);

                if (found == IntPtr.Zero) return false;

                ShowWindow(found, SW_RESTORE);
                BringWindowToTop(found);
                SetForegroundWindow(found);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
