using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace FanHud
{
    public partial class MainWindow : Window
    {
        readonly RgbBackend _rgb = new RgbBackend();
        readonly DisplayWatcher _display = new DisplayWatcher();
        readonly DispatcherTimer _timer;

        // 当前选择
        int _effect = 0;          // ledMode（-1 表示走 Wave 专用通路）
        uint _color = 0x00FF6600; // 00RRGGBB
        int _speed = 3;           // UI 0..4（下发时 ×2）
        int _bright = 3;          // UI 0..4（下发时 ×2）
        bool _busy;

        bool _followDisplay = true; // 「关屏灭灯」开关
        bool _displayOff;           // 显示器当前是否处于关闭状态

        // 效果表 —— 逐条对齐 GCC 的 LoadPatternBtn(rgbType=4) 与 Collection_8297.AdvnacedSetMode4：
        //   ledMode 2/3/5/6/7/10/22~32 在 AdvnacedSetMode4 里是空 case（什么都不发），一律不用。
        //   6/36/37 不在 switch 里，GCC 用 Apply(501)/502/503 专用通路下发给 MCU 的 Wava1/Wave2 波形，
        //   这里用 Wave 字段标记，走 SetWave()。
        sealed class EffectItem
        {
            public string Name;
            public int Mode;         // ledMode；Wave 型无效
            public RgbBackend.WaveKind Wave;
            public bool IsWave;
        }

        static RgbBackend.WaveKind W1 = RgbBackend.WaveKind.Wave1;
        static RgbBackend.WaveKind W2 = RgbBackend.WaveKind.Wave2;
        static RgbBackend.WaveKind WS = RgbBackend.WaveKind.SwWave;

        static readonly EffectItem[] Effects =
        {
            new EffectItem{ Name="静态", Mode=0 },
            new EffectItem{ Name="呼吸", Mode=1 },
            new EffectItem{ Name="闪烁", Mode=4 },
            new EffectItem{ Name="双闪", Mode=11 },
            new EffectItem{ Name="循环", Mode=9 },
            new EffectItem{ Name="波浪", IsWave=true, Wave=WS },   // set_sw_wave1  -> Apply(503)
            new EffectItem{ Name="波浪1", IsWave=true, Wave=W1 },  // set_wave1     -> Apply(501) -> MCU mode 9
            new EffectItem{ Name="波浪2", IsWave=true, Wave=W2 },  // set_wave2     -> Apply(502) -> MCU mode 10
            new EffectItem{ Name="数字波", Mode=34 },
            // 与 GCC 的 DigitalA~DigitalG 一一对应（12,13,14,16,17,18,19；GCC 跳过 15）
            // 12→StarSlide(101) 13→Meteor(102) 14→Shaking(103)
            // 16→Recover(105) 17→DoubleMeteor(106) 18→ColorStack(107) 19→ColorRain(109)
            new EffectItem{ Name="数字A", Mode=12 },
            new EffectItem{ Name="数字B", Mode=13 },
            new EffectItem{ Name="数字C", Mode=14 },
            new EffectItem{ Name="数字D", Mode=16 },
            new EffectItem{ Name="数字E", Mode=17 },
            new EffectItem{ Name="数字F", Mode=18 },
            new EffectItem{ Name="数字G", Mode=19 },
            new EffectItem{ Name="关闭", Mode=8 },
        };

        static readonly (string Name, uint Rgb)[] Colors =
        {
            ("红",   0x00FF0000),
            ("橙",   0x00FF6600),
            ("黄",   0x00FFD400),
            ("绿",   0x0000FF3C),
            ("青",   0x0000D3FF),
            ("蓝",   0x00003C9B),
            ("紫",   0x008A2BE2),
            ("粉",   0x00FF2D95),
            ("白",   0x00FFFFFF),
        };

        public MainWindow()
        {
            InitializeComponent();
            PositionTopRight();

            BuildEffectChips();
            BuildColorChips();

            _timer = new DispatcherTimer(DispatcherPriority.Background)
            { Interval = TimeSpan.FromSeconds(2) };
            _timer.Tick += (s, e) => RefreshStats();

            DragBar.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ButtonState == MouseButtonState.Pressed) DragMove();
            };

            Loaded += OnLoaded;
            Closed += (s, e) =>
            {
                _timer.Stop();
                try { _display.Dispose(); } catch { }
                _rgb.Free();
            };

            // 显示器电源状态：事件驱动，不开线程、不轮询（窗口句柄在 OnLoaded 里才可靠）
            _display.Changed += on =>
            {
                Dispatcher.BeginInvoke((Action)(() =>
                {
                    _displayOff = !on;
                    App.Boot("DisplayWatcher: " + (on ? "ON" : "OFF"));
                    if (_followDisplay) Apply();
                }));
            };
        }

        void PositionTopRight()
        {
            var wa = SystemParameters.WorkArea;
            Left = wa.Right - Width - 10;
            Top = wa.Top + 8;
        }

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            // 桌面挂件：非置顶（被普通窗口遮挡）+ 不进任务栏/Alt+Tab + 显示桌面后自动回来。
            DesktopHost.Attach(this);
            DesktopHost.KeepOnDesktop(this);
            App.Boot("DesktopHost.Attached = " + DesktopHost.Attached +
                     (DesktopHost.LastError == null ? "" : "  err=" + DesktopHost.LastError));

            // 入场
            Opacity = 0;
            var tt = new TranslateTransform(22, 0);
            Root.RenderTransform = tt;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease });
            tt.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(22, 0, TimeSpan.FromMilliseconds(360)) { EasingFunction = ease });

            RefreshStats();
            _timer.Start();

            // 显示器电源监听：必须等窗口句柄就绪后再注册
            if (!_display.Start(this))
                App.Boot("DisplayWatcher.Start FAILED: " + (_display.LastError ?? "?"));
            else
                App.Boot("DisplayWatcher.Started");

            // 后台初始化 RGB
            Task.Run(() =>
            {
                bool ok = _rgb.Init();
                Dispatcher.InvokeAsync(() =>
                {
                    if (ok)
                    {
                        ModelText.Text = _rgb.DeviceName + "  " + _rgb.ZoneCount + " 区";
                        Dot.Fill = (Brush)FindResource("BrAccent");
                        // 与 GCC 一致：打开就把当前选择下发一次（GCC 的 RestoreAdvLedEffect 行为）。
                        // 否则灯会停留在 MCU 上一次的状态，看起来「没生效」。
                        Apply();
                    }
                    else
                    {
                        ModelText.Text = IsAdmin() ? "RGB 不可用" : "需管理员权限";
                        Dot.Fill = (Brush)FindResource("BrWarn");
                        ShowToast(IsAdmin()
                            ? "RGB 初始化失败：" + (_rgb.LastError ?? "未知")
                            : "灯效控制需要管理员权限\n请右键以管理员身份运行");
                    }
                });
            });
        }

        static bool IsAdmin()
        {
            try
            {
                var id = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        // ---------- 动态生成按钮 ----------
        void BuildEffectChips()
        {
            for (int i = 0; i < Effects.Length; i++)
            {
                int idx = i;
                var b = new Button
                {
                    Content = Effects[i].Name,
                    Style = (Style)FindResource(idx == _effect ? "ChipOn" : "Chip"),
                    Tag = idx
                };
                b.Click += (s, e) =>
                {
                    _effect = idx;
                    foreach (Button t in EffectPanel.Children)
                        t.Style = (Style)FindResource((int)t.Tag == _effect ? "ChipOn" : "Chip");
                    Apply();
                };
                EffectPanel.Children.Add(b);
            }
        }

        void BuildColorChips()
        {
            foreach (var (name, rgb) in Colors)
            {
                var b = new Button
                {
                    Background = new SolidColorBrush(ToColor(rgb)),
                    Style = (Style)FindResource("Swatch"),
                    Tag = rgb,
                    ToolTip = name
                };
                b.Click += (s, e) =>
                {
                    _color = (uint)((Button)s).Tag;
                    Apply();
                };
                ColorPanel.Children.Add(b);
            }
        }

        static Color ToColor(uint rgb)
        {
            return Color.FromRgb((byte)((rgb >> 16) & 0xFF),
                                 (byte)((rgb >> 8) & 0xFF),
                                 (byte)(rgb & 0xFF));
        }

        // ---------- 应用 ----------
        // 快速「关屏→开屏」时，第二次调用可能撞上第一次还没下发完。
        // 直接 return 会让灯永久停在熄灭状态，所以改成「记一个待办，等这轮结束再补一次」。
        bool _applyPending;

        async void Apply()
        {
            if (_busy) { _applyPending = true; return; }
            _busy = true;
            try
            {
                do
                {
                    _applyPending = false;
                    bool dark = _followDisplay && _displayOff;

                    var fx = Effects[_effect];
                    uint clr = _color;
                    int sp = _speed * 2, bri = _bright * 2;   // GCC UI 0..4 → 字段 0,2,4,6,8

                    bool ok = await Task.Run(() =>
                        dark ? _rgb.SetAll(OffMode, 0x000000, 0, 0)   // 关屏期间：一律压成灭灯
                             : fx.IsWave ? _rgb.SetWave(fx.Wave)
                                         : _rgb.SetAll(fx.Mode, clr, sp, bri));
                    ShowToast(ok ? (dark ? "已关屏灭灯" : "已应用") : DescribeFail());
                } while (_applyPending);
            }
            finally { _busy = false; }
        }

        // 效果表里「关闭」的 ledMode
        const int OffMode = 8;

        string DescribeFail()
        {
            if (!IsAdmin()) return "需要管理员权限";
            if (!_rgb.Ready) return "RGB 未就绪：" + (_rgb.LastError ?? "未知");
            return "下发失败：" + (_rgb.LastError ?? "主板拒绝");
        }

        void FollowDisplay_Changed(object sender, RoutedEventArgs e)
        {
            _followDisplay = FollowDisplay.IsChecked == true;
            if (IsLoaded) Apply();
        }

        void BrightSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _bright = (int)e.NewValue;
            if (BrightText != null) BrightText.Text = _bright.ToString();
            if (IsLoaded) DebouncedApply();
        }

        void SpeedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _speed = (int)e.NewValue;
            if (SpeedText != null) SpeedText.Text = _speed.ToString();
            if (IsLoaded) DebouncedApply();
        }

        DispatcherTimer _debounce;
        void DebouncedApply()
        {
            if (_debounce == null)
            {
                _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
                _debounce.Tick += (s, e) => { _debounce.Stop(); Apply(); };
            }
            _debounce.Stop();
            _debounce.Start();
        }

        // ---------- 状态刷新 ----------
        async void RefreshStats()
        {
            var s = await Task.Run(() => Sampler.Read());
            if (s == null) return;

            // 顺手拿 nvidia-smi 的 display_active 当第二判据（本来就要跑这一趟，零额外开销）
            if (s.DisplayActive.HasValue) _display.FeedGpuState(s.DisplayActive.Value);

            TempVal.Text = double.IsNaN(s.Temp) ? "--" : Math.Round(s.Temp).ToString("0");
            FanVal.Text = s.FanPct >= 0 ? s.FanPct.ToString() : "--";
            PowerVal.Text = double.IsNaN(s.PowerW) ? "--" : s.PowerW.ToString("0.0");

            if (!double.IsNaN(s.Temp))
                TempVal.Foreground = s.Temp >= 80 ? (Brush)FindResource("BrHot")
                                   : s.Temp >= 65 ? (Brush)FindResource("BrWarn")
                                                  : (Brush)FindResource("BrText");
        }

        // ---------- Toast ----------
        void ShowToast(string text)
        {
            ToastText.Text = text;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease };
            fadeIn.Completed += (s, e) =>
            {
                var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(400))
                {
                    BeginTime = TimeSpan.FromMilliseconds(1500),
                    EasingFunction = ease
                };
                Toast.BeginAnimation(OpacityProperty, fadeOut);
            };
            Toast.BeginAnimation(OpacityProperty, fadeIn);
        }

        void CloseBtn_Click(object sender, RoutedEventArgs e)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var tt = Root.RenderTransform as TranslateTransform ?? new TranslateTransform();
            Root.RenderTransform = tt;
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
            fade.Completed += (s, ev) => Application.Current.Shutdown();
            BeginAnimation(OpacityProperty, fade);
            tt.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(0, 16, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        }
    }

    // ---------- GPU 采样（nvidia-smi） ----------
    internal class Sample
    {
        public double Temp = double.NaN;
        public double PowerW = double.NaN;
        public int FanPct = -1;
        /// <summary>display_active：Enabled=亮着，Disabled=DPMS 关屏。null = 没取到。</summary>
        public bool? DisplayActive;
    }

    internal static class Sampler
    {
        static readonly string NvSmi = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe");

        public static Sample Read()
        {
            var s = new Sample();
            try
            {
                if (!File.Exists(NvSmi)) return s;
                var psi = new ProcessStartInfo(NvSmi,
                    "--query-gpu=temperature.gpu,fan.speed,power.draw,display_active --format=csv,noheader,nounits")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (var p = Process.Start(psi))
                {
                    string line = p.StandardOutput.ReadLine();
                    p.WaitForExit(2000);
                    if (string.IsNullOrWhiteSpace(line)) return s;
                    var f = line.Split(',');
                    double d;
                    if (f.Length > 0 && double.TryParse(f[0].Trim(), NumberStyles.Float,
                            CultureInfo.InvariantCulture, out d)) s.Temp = d;
                    if (f.Length > 1)
                    {
                        int i;
                        if (int.TryParse(f[1].Trim(), out i)) s.FanPct = i;
                    }
                    if (f.Length > 2 && double.TryParse(f[2].Trim(), NumberStyles.Float,
                            CultureInfo.InvariantCulture, out d)) s.PowerW = d;
                    if (f.Length > 3)
                    {
                        string da = f[3].Trim();
                        if (da.Equals("Enabled", StringComparison.OrdinalIgnoreCase)) s.DisplayActive = true;
                        else if (da.Equals("Disabled", StringComparison.OrdinalIgnoreCase)) s.DisplayActive = false;
                    }
                }
            }
            catch { }
            return s;
        }
    }
}
