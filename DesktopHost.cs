using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace FanHud
{
    /// <summary>
    /// 桌面挂件行为：
    ///   1) 不置顶（Topmost=False）—— 被普通窗口正常遮挡；
    ///   2) WS_EX_TOOLWINDOW —— 不进任务栏、不进 Alt+Tab；
    ///   3) 被「显示桌面」(Win+D) 最小化时自动恢复 —— 始终留在桌面上。
    ///
    /// 为什么不挂 WorkerW 壁纸层：
    ///   本机 Progman 直接持有 SHELLDLL_DefView，且 Wallpaper Engine 的
    ///   WPEDesktopDX11Window 在其内部，14 个 WorkerW 全是隐藏的 136x39 空窗口。
    ///   更根本的是，挂在壁纸层的窗口位于图标层之后，收不到鼠标点击 ——
    ///   而本工具的核心交互就是点按钮控制风扇灯效，所以不能用那条路。
    /// </summary>
    internal static class DesktopHost
    {
        const int GWL_EXSTYLE      = -20;
        const int WS_EX_TOOLWINDOW = 0x00000080;
        const int WS_EX_APPWINDOW  = 0x00040000;
        const int WS_EX_NOACTIVATE = 0x08000000;

        [DllImport("user32.dll")]
        static extern int GetWindowLong(IntPtr hWnd, int idx);

        [DllImport("user32.dll")]
        static extern int SetWindowLong(IntPtr hWnd, int idx, int val);

        /// <summary>样式是否设置成功（失败也不影响窗口正常显示）。</summary>
        internal static bool Attached { get; private set; }

        /// <summary>失败原因，供日志记录。</summary>
        internal static string LastError { get; private set; }

        internal static void Attach(Window w)
        {
            try
            {
                var src = PresentationSource.FromVisual(w) as HwndSource;
                if (src == null) { LastError = "无 HwndSource"; return; }
                IntPtr hwnd = src.Handle;

                int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
                // 工具窗口样式：不出现在任务栏与 Alt+Tab。
                // 必须保留可激活性，否则按钮点不了，所以显式清掉 NOACTIVATE。
                int want = (ex | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW & ~WS_EX_NOACTIVATE;
                if (want != ex) SetWindowLong(hwnd, GWL_EXSTYLE, want);

                Attached = true;
                LastError = null;
            }
            catch (Exception ex2)
            {
                LastError = ex2.GetType().Name + ": " + ex2.Message;
            }
        }

        /// <summary>
        /// 让窗口「只活在桌面上」：被 Win+D / 显示桌面最小化时自动恢复。
        /// 本工具没有最小化按钮，只有「显示桌面」会触发，不会误触发。
        /// </summary>
        internal static void KeepOnDesktop(Window w)
        {
            w.StateChanged += (s, e) =>
            {
                if (w.WindowState != WindowState.Minimized) return;
                w.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (w.WindowState != WindowState.Minimized) return;
                    w.WindowState = WindowState.Normal;
                }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            };
        }
    }
}
