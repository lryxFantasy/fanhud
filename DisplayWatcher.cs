using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace FanHud
{
    // 判断「显示器现在能不能看」= 亮着 且 插着。
    //
    // 为什么走这条路（2026-11-21 本机逐条实测，别再试别的）：
    //   · \\.\LCD + GetDevicePowerState    → 本机没有该设备接口，CreateFile err=2，不可用。
    //   · DDC/CI VCP 0xD6 (power)           → 关屏时仍报 1(On)；且屏一灭 DDC 通道整体断掉
    //                                         （后续全部调用返回 -1071241853），读到的值不可信。
    //   · EnumDisplayDevices / SM_CMONITORS → 关屏前后不变（只能判断"插着"，不能判断"亮着"）。
    //   · GUID_CONSOLE_DISPLAY_STATE        → 事件驱动、零轮询，实测 0=屏灭 / 1=屏亮。← 主判据
    //   · nvidia-smi display_active         → 实测跟随 DPMS（Enabled/Disabled），
    //                                         而 FanHud 本来每 2 秒就跑一次 nvidia-smi 取温度，
    //                                         顺手多带两个字段 = 零额外开销的兜底判据。← 副判据
    //   · WM_DISPLAYCHANGE                  → 拔线 / 显示器按电源键后 DP 链路断开时会来，
    //                                         用来重算"插着没"。
    //
    // 两个判据取「与」：任一说不亮就当灭灯（宁可多灭一次，也不留一屋子灯对着黑屏）。
    internal sealed class DisplayWatcher : IDisposable
    {
        const int WM_POWERBROADCAST = 0x0218;
        const int WM_DISPLAYCHANGE = 0x007E;
        const int PBT_POWERSETTINGCHANGE = 0x8013;
        const int SM_CMONITORS = 80;

        static readonly Guid GUID_CONSOLE_DISPLAY_STATE =
            new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid g, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UnregisterPowerSettingNotification(IntPtr hPowerNotify);

        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);

        HwndSource _src;
        IntPtr _notify;

        // 三个独立输入，任一为 false 就认为显示器不可用
        volatile bool _litByDpms = true;   // 系统电源通知
        volatile bool _litByNv = true;     // nvidia-smi display_active
        volatile bool _attached = true;    // SM_CMONITORS > 0

        /// <summary>可用状态变化：true = 亮着且插着，false = 灭了/拔了。</summary>
        public event Action<bool> Changed;

        public bool IsUsable { get { return _litByDpms && _litByNv && _attached; } }
        public bool IsAttached { get { return _attached; } }
        public string LastError { get; private set; }

        /// <summary>挂到 FanHud 自己的窗口上——它本来就收得到全部消息，不必另建窗口。</summary>
        public bool Start(Window owner)
        {
            if (_src != null) return true;
            try
            {
                var helper = new WindowInteropHelper(owner);
                if (helper.Handle == IntPtr.Zero) helper.EnsureHandle();
                _src = HwndSource.FromHwnd(helper.Handle);
                if (_src == null)
                {
                    LastError = "HwndSource.FromHwnd 返回 null";
                    return false;
                }
                _src.AddHook(WndProc);

                var g = GUID_CONSOLE_DISPLAY_STATE;
                _notify = RegisterPowerSettingNotification(helper.Handle, ref g, 0);
                if (_notify == IntPtr.Zero)
                {
                    LastError = "RegisterPowerSettingNotification err=" + Marshal.GetLastWin32Error();
                    TearDown();
                    return false;
                }

                _attached = GetSystemMetrics(SM_CMONITORS) > 0;
                return true;
            }
            catch (Exception e)
            {
                LastError = e.GetType().Name + ": " + e.Message;
                TearDown();
                return false;
            }
        }

        /// <summary>由 nvidia-smi 兜底核对喂进来（每 2 秒一次，跟温度采样同一趟）。</summary>
        public void FeedGpuState(bool lit)
        {
            bool before = IsUsable;
            _litByNv = lit;
            RaiseIfChanged(before);
        }

        void RaiseIfChanged(bool before)
        {
            if (before == IsUsable) return;
            var h = Changed;
            if (h != null) h(IsUsable);
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            try
            {
                if (msg == WM_POWERBROADCAST
                    && wParam.ToInt64() == PBT_POWERSETTINGCHANGE
                    && lParam != IntPtr.Zero)
                {
                    // POWERBROADCAST_SETTING { GUID PowerSetting;   // 偏移 0，16 字节
                    //                          DWORD DataLength;    // 偏移 16，4 字节
                    //                          BYTE  Data[1]; }     // 偏移 20
                    bool before = IsUsable;
                    _litByDpms = Marshal.ReadInt32(lParam, 20) != 0;
                    RaiseIfChanged(before);
                }
                else if (msg == WM_DISPLAYCHANGE)
                {
                    bool before = IsUsable;
                    _attached = GetSystemMetrics(SM_CMONITORS) > 0;
                    RaiseIfChanged(before);
                }
            }
            catch { }
            return IntPtr.Zero;
        }

        void TearDown()
        {
            if (_notify != IntPtr.Zero)
            {
                try { UnregisterPowerSettingNotification(_notify); } catch { }
                _notify = IntPtr.Zero;
            }
            if (_src != null)
            {
                try { _src.RemoveHook(WndProc); } catch { }
                _src = null;
            }
        }

        public void Dispose() { TearDown(); }
    }
}
