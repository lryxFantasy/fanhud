using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace FanHud
{
    public partial class App : Application
    {
        static readonly string LogPath =
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fanhud.log");

        // 单实例锁：重复双击只保留第一个窗口，后启动的静默退出。
        static Mutex _single;

        internal static void Boot(string s)
        {
            try { File.AppendAllText(LogPath, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + s + "\r\n"); }
            catch { }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            Boot("=== App.OnStartup ===");
            DispatcherUnhandledException += OnUnhandled;
            AppDomain.CurrentDomain.UnhandledException += (s, a) =>
                Boot("AppDomain unhandled: " + a.ExceptionObject);

            bool created;
            _single = new Mutex(true, @"Local\FanHud.DesktopWidget", out created);
            if (!created)
            {
                // 已有实例：把它的窗口提到前台，然后本实例退出。
                // 挂件被其他窗口盖住时，重新双击快捷方式即可找回。
                bool ok = SingleInstance.ActivateExisting();
                Boot("已有实例在运行，置前=" + ok + "，退出");
                Shutdown(0);
                return;
            }

            try
            {
                base.OnStartup(e);
                Boot("base.OnStartup done");
            }
            catch (Exception ex)
            {
                Boot("OnStartup EX: " + ex);
                throw;
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { if (_single != null) _single.ReleaseMutex(); } catch { }
            base.OnExit(e);
        }

        void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Boot("Dispatcher EX: " + e.Exception);
            e.Handled = false;
        }
    }
}
