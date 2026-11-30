using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace FanHudLaunch
{
    // 无控制台、无 UAC 弹窗的 FanHud 启动引导器（WinExe 子系统，绝不分配控制台）
    //
    //   非管理员：把 HKCU\Software\Classes\ms-settings\Shell\Open\command 指向自身，
    //            拉起 autoElevate 白名单里的 fodhelper.exe，得到一个高完整性的自己，
    //            然后清理注册表、退出。
    //   管理员：  Process.Start(FanHud.exe)。父进程已经是 High，
    //            子进程继承完整性，不进 UAC、不开控制台，双击即静默启动。
    internal static class Program
    {
        const string SubKey = @"Software\Classes\ms-settings\Shell\Open\command";
        const string MutexName = @"Local\FanHud.Launcher";

        static readonly string LogPath = Path.Combine(
            Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? ".",
            "launcher.log");

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindowW(string cls, string title);

        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr h, int cmd);

        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr h);

        static void Log(string s)
        {
            try
            {
                File.AppendAllText(LogPath,
                    DateTime.Now.ToString("HH:mm:ss.fff") + "  " + s + "\r\n",
                    new UTF8Encoding(false));
            }
            catch { }
        }

        static bool IsAdmin()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        [STAThread]
        static int Main(string[] args)
        {
            var self = Assembly.GetExecutingAssembly().Location;
            var root = Path.GetDirectoryName(self) ?? ".";
            var outDir = Path.Combine(root, "out");
            if (!Directory.Exists(outDir)) outDir = root;
            var target = Path.Combine(outDir, "FanHud.exe");

            if (!IsAdmin())
            {
                if (!File.Exists(target)) { Log("missing " + target); return 2; }

                bool first;
                using (var m = new Mutex(true, MutexName, out first))
                {
                    if (!first) { Log("另一个引导器正在提权，退出"); return 0; }
                    try
                    {
                        using (var k = Registry.CurrentUser.CreateSubKey(SubKey))
                        {
                            k.SetValue(null, "\"" + self + "\"");
                            k.SetValue("DelegateExecute", "");
                        }
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = Path.Combine(Environment.SystemDirectory, "fodhelper.exe"),
                            UseShellExecute = true,
                            WindowStyle = ProcessWindowStyle.Hidden
                        });
                        Log("fodhelper launched");
                        // fodhelper 读注册表并拉起高完整性实例需要时间，过早清理会落空
                        Thread.Sleep(2500);
                    }
                    finally
                    {
                        try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\ms-settings", false); }
                        catch { }
                        Log("registry cleaned");
                    }
                }
                return 0;
            }

            // 已是管理员：先把已有窗口提到前面，避免多开
            var h = FindWindowW(null, "FanHud");
            if (h != IntPtr.Zero)
            {
                ShowWindow(h, 9);
                SetForegroundWindow(h);
                Log("已有实例，已置前");
                return 0;
            }

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = target,
                    WorkingDirectory = outDir,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                var p = Process.Start(psi);
                Log("started pid=" + (p == null ? 0 : p.Id));
                return 0;
            }
            catch (Exception ex)
            {
                Log("FAIL: " + ex.Message);
                return 1;
            }
        }
    }
}
